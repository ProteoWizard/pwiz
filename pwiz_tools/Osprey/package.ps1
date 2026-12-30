<#
.SYNOPSIS
    Package Osprey for redistribution: a self-contained, per-RID ZIP for each
    target platform and (optionally) a Windows Setup.exe installer.

.DESCRIPTION
    Produces the canonical Osprey redistributable artifacts described in
    ai/todos/active/TODO-20260627_osprey_redistribution.md:

      * For each RID, a `dotnet publish -c Release -f net10.0 -r <rid>
        --self-contained` is laid out under a single versioned top-level
        folder (Osprey.exe + runtime/dependency DLLs + Documentation/ +
        README + LICENSE) and zipped to `Osprey-<version>-<rid>.zip`. The
        single containing folder means multiple versions coexist when
        unzipped side by side, and extraction never explodes ~200 files into
        the user's download dir.

      * With -Setup, the win-x64 publish is additionally packaged into an
        Inno Setup installer (Osprey-Setup-<version>.exe): per-user or
        per-machine at the user's choice, optional PATH entry and Start Menu
        shortcuts, an Add/Remove-Programs entry, and a "version-specific"
        install option for keeping several versions side by side. See
        Installer/Setup.iss.

    Self-contained means ZERO system-.NET dependency: copy the folder to an
    HPC node and run it. net10.0 is the canonical distribution runtime.

    This script is standalone (build.ps1 / Osprey.sln are the dev+CI build;
    this is the redistribution step on top of them). It is NOT wired into
    Boost.Build / the ProteoWizard release -- Osprey ships as its own tool.

.PARAMETER Rid
    Runtime identifiers to package. Default: win-x64, linux-x64. linux-x64
    cross-builds fine from Windows (the binaries just can't be run here).

.PARAMETER Configuration
    Debug or Release. Default Release.

.PARAMETER OutputDir
    Where the .zip/.exe artifacts land. Default <scriptRoot>/dist (gitignored).
    The per-RID publish trees are staged under <OutputDir>/_staging.

.PARAMETER Setup
    Also build the win-x64 Setup.exe (requires Inno Setup 6, bootstrapped by
    scripts/installer/Ensure-InnoSetup.ps1 if absent, and that win-x64 is
    among -Rid). See Installer/Setup.iss.

.PARAMETER NoNetRuntime
    Also package a win-x64 Osprey without its own .NET runtime, which runs on a .NET 10
    installed on the computer or on the one Skyline brings: Osprey-NoNetRuntime-<version>-win-x64.zip
    and, with -Setup, Osprey-NoNetRuntime-Setup-<version>.exe, which refuses to install where
    .NET 10 is missing. Named as Skyline names its own (see scripts/misc/Publish-InstallerRelease.ps1).

.PARAMETER LinuxPackageDir
    A folder holding the one Osprey-<version>-linux-x64.zip that a Linux build of the same
    commit made (tcbuild.sh). It is checked and copied to -OutputDir beside the Windows
    packages, so that a release takes its Linux package from a Linux build: the vendor
    readers' native libraries follow the machine that builds, so a linux-x64 package built
    on Windows with -IAgreeToVendorLicenses would carry the Windows ones, which is refused.

.PARAMETER NoZip
    Skip the .zip step (e.g. -Setup -NoZip to produce only the installer).

.PARAMETER IncludePdb
    Keep *.pdb files in the package. Default: stripped (leaner release artifact).

.PARAMETER TestRelease
    Mark the Windows packages as a test build (-p:OspreyTestRelease=true): the installed copy
    looks for newer versions in the test subfolder of the release folder, where "Osprey -
    Release" publishes a test release, with no OSPREY_INSTALL_URL set. Never for a release.

.PARAMETER Sign
    Authenticode-sign Osprey.exe, the Setup.exe and its uninstaller with the University of
    Washington certificate in DigiCert KeyLocker, through scripts/misc/Sign-WithKeyLocker.ps1
    (which also verifies each signature). OFF by default. Needs -SignKeyAlias and -SignCertFile,
    and a machine with the KeyLocker tools and login (MacCoss TeamCity Agent 1). If signing fails
    this script HARD-FAILS rather than shipping an unsigned artifact that looks signed. Each file
    signed uses one KeyLocker signature (3 per package, and 3 more with -NoNetRuntime).

.PARAMETER SignKeyAlias
    With -Sign: the KeyLocker key alias.

.PARAMETER SignCertFile
    With -Sign: the public certificate (.crt) of that key.

.PARAMETER IAgreeToVendorLicenses
    Publish with the instrument vendor readers (-p:IAgreeToVendorLicenses=true), so the
    package reads .raw, .d, .wiff and the other vendor formats as well as mzML. Their SDKs
    are published beside Osprey.exe and their license terms (EULA.<Vendor>.txt) beside
    LICENSE, as the ProteoWizard installer ships them. Linux packages get the
    cross-platform readers only. Without it the package reads mzML only, which is what a
    user is told when they give it a vendor file.

.PARAMETER TeamCity
    Emit TeamCity service messages (progress + publishArtifacts) so a CI config
    can collect the artifacts.

.EXAMPLE
    # Local: both platform zips into dist/
    .\package.ps1

.EXAMPLE
    # Windows zip + Setup.exe only
    .\package.ps1 -Rid win-x64 -Setup

.EXAMPLE
    # CI
    .\package.ps1 -TeamCity -Setup
#>
#Requires -Version 7.0
param(
    [string[]]$Rid = @('win-x64','linux-x64'),
    [ValidateSet('Debug','Release')] [string]$Configuration = 'Release',
    [string]$OutputDir,
    [switch]$Setup,
    [switch]$NoNetRuntime,
    [string]$LinuxPackageDir,
    [switch]$NoZip,
    [switch]$IncludePdb,
    [switch]$TestRelease,
    [switch]$Sign,
    [string]$SignKeyAlias,
    [string]$SignCertFile,
    [switch]$IAgreeToVendorLicenses,
    [switch]$TeamCity
)

$ErrorActionPreference = 'Stop'
# OSPREYDEV_SIGN=1 used to turn signing on; honoring it silently as "unsigned" would ship
# unsigned packages to whoever still sets it
if ($env:OSPREYDEV_SIGN -and -not $Sign) {
    Write-Error "OSPREYDEV_SIGN no longer turns signing on: pass -Sign -SignKeyAlias <alias> -SignCertFile <crt>, or clear OSPREYDEV_SIGN"
    exit 2
}
if ($Sign -and -not ($SignKeyAlias -and $SignCertFile)) {
    Write-Error "-Sign needs -SignKeyAlias and -SignCertFile"
    exit 2
}
# pwsh -File hands "-Rid win-x64,linux-x64" over as one string
$Rid = @($Rid | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
if ($IAgreeToVendorLicenses -and $IsWindows -and ($Rid | Where-Object { $_ -notlike 'win-*' })) {
    Write-Error ("A $($Rid -join ', ') package with the vendor readers must be built on Linux: built here it would " +
        "carry the Windows vendor libraries. Pass -Rid win-x64, and -LinuxPackageDir for a package a Linux build made")
    exit 2
}
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$scriptRoot = Split-Path -Parent $PSCommandPath
$repoRoot   = (Resolve-Path (Join-Path $scriptRoot '..\..')).Path
$ospreyCsproj = Join-Path $scriptRoot 'Osprey\Osprey.csproj'
if (-not (Test-Path $ospreyCsproj)) {
    Write-Error "Osprey.csproj not found at $ospreyCsproj"
    exit 2
}

. (Join-Path $scriptRoot 'version.ps1')
$version = Get-OspreyVersion -RepoPath $scriptRoot
# The binaries of a modified tree report "<version> (<hash>-dirty)"; say what was modified.
$treeChanges = @(Get-OspreyTreeChanges -RepoPath $scriptRoot)
if ($treeChanges) {
    Write-Warning "Osprey --version will end in -dirty, because the source tree is not a clean commit:"
    $treeChanges | ForEach-Object { Write-Warning "  $_" }
}

if (-not $OutputDir) { $OutputDir = Join-Path $scriptRoot 'dist' }
# Absolute, because it is handed to ISCC, which resolves relative paths against the script.
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
$stagingRoot = Join-Path $OutputDir '_staging'

# --- TeamCity service-message helpers (mirror build.ps1) ----------------
function Format-TcMessage([string]$s) {
    if ($null -eq $s) { return '' }
    return $s.Replace('|', '||').Replace("'", "|'").Replace("`n", '|n').Replace("`r", '|r').Replace('[', '|[').Replace(']', '|]')
}
function Write-Progress-Tc([string]$msg) {
    if ($TeamCity) {
        Write-Host ("##teamcity[progressMessage '{0}']" -f (Format-TcMessage $msg))
    } else {
        Write-Host "==> $msg" -ForegroundColor Cyan
    }
}
function Publish-Artifact-Tc([string]$path) {
    if ($TeamCity) {
        Write-Host ("##teamcity[publishArtifacts '{0}']" -f (Format-TcMessage $path))
    }
}

# --- Signing (hard-fail when requested but failing) -----------------------
# The shared KeyLocker signing script, also used by the ProteoWizard installer
# (scripts/installer/build.ps1). Invoke-OspreySign signs in the stage; New-OspreySetup hands
# the same script to ISCC as its sign tool, so the Setup.exe and its uninstaller are signed as
# part of the compile.
$signScript = Join-Path $repoRoot 'scripts\misc\Sign-WithKeyLocker.ps1'

function Invoke-OspreySign {
    param([string]$Path)
    if (-not $Sign) { return }

    Write-Progress-Tc "Signing $(Split-Path -Leaf $Path)"
    # Out-Host keeps signtool's output out of the caller's return value
    & $signScript -Path $Path -KeyAlias $SignKeyAlias -CertFile $SignCertFile | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Signing failed (exit $LASTEXITCODE) for $Path"
        exit 3
    }
}

# Reports, not fails: an executable that later joins the package shows up here until it is
# either signed too or found to be third-party (the self-contained runtime's createdump.exe is
# Microsoft's, and signed)
function Write-UnsignedExecutables {
    param([string]$StageDir)
    Get-ChildItem $StageDir -Recurse -File -Filter *.exe |
        Where-Object { (Get-AuthenticodeSignature -LiteralPath $_.FullName).Status -ne 'Valid' } |
        ForEach-Object { Write-Host "    unsigned executable in the package: $($_.FullName.Substring($StageDir.Length + 1))" }
}

# --- Per-RID publish + stage --------------------------------------------
function New-OspreyStage {
    param([string]$Rid, [switch]$FrameworkDependent)

    # Named as the files are, so that the two forms unpack side by side
    $folderName = if ($FrameworkDependent) { "Osprey-NoNetRuntime-$version-$Rid" } else { "Osprey-$version-$Rid" }
    $runtimeText = if ($FrameworkDependent) { 'needs .NET 10 installed' } else { 'self-contained net10.0' }
    $stageDir = Join-Path $stagingRoot $folderName
    if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

    Write-Progress-Tc "Publishing $folderName ($Configuration, $runtimeText)"
    $publishArgs = @(
        'publish', $ospreyCsproj,
        '-c', $Configuration,
        '-f', 'net10.0',
        '-r', $Rid,
        '--self-contained', $(if ($FrameworkDependent) { 'false' } else { 'true' }),
        '-p:PublishSingleFile=false',
        '-p:Platform=x64',
        # Marks the copy as a released one, which tells its user of a newer version
        # (OspreyUpdate); a build from source does not
        '-p:OspreyPackage=true',
        # A test build looks for newer versions among the test releases
        "-p:OspreyTestRelease=$(if ($TestRelease) { 'true' } else { 'false' })",
        # No -p:Version: as in build.ps1, a global property would also stamp the shared
        # libraries (BiblioSpec.IO) with Osprey's version. Directory.Build.targets stamps
        # the Osprey projects with $version from the same version.ps1; checked below.
        '-o', $stageDir,
        '-v', 'minimal', '--nologo'
    )
    if ($IAgreeToVendorLicenses) {
        $publishArgs += '-p:IAgreeToVendorLicenses=true'
    }
    # Out-Host keeps publish output visible/logged without it leaking into this
    # function's return value (PowerShell returns the whole success stream).
    & dotnet @publishArgs | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Write-Error "dotnet publish failed for $Rid (exit $LASTEXITCODE)"
        exit $LASTEXITCODE
    }
    # The stamp target is ContinueOnError, so an unstamped publish still succeeds with the
    # 26.1.2.0 placeholder; refuse to package it under a dated name.
    $publishedVersion = [System.Reflection.AssemblyName]::GetAssemblyName((Join-Path $stageDir 'Osprey.dll')).Version.ToString()
    if ($publishedVersion -ne $version) {
        Write-Error "Published Osprey.dll is version $publishedVersion, expected $version; the version stamp in Directory.Build.targets did not run"
        exit 3
    }

    # The agreement reaches the vendor projects only as a property, and a publish that did not
    # receive it still succeeds, with every reader in its no-vendor-support mode. The Thermo
    # SDK is managed and cross-platform, so its absence from either RID means the vendor
    # readers were not built in.
    # The native SDKs follow a second property (NativeVendorsAvailable, agreement AND a Windows
    # target), so a Windows package is also checked for one of them: Bruker's timsdata.dll.
    if ($IAgreeToVendorLicenses) {
        $vendorSdks = @('ThermoFisher.CommonCore.RawFileReader.dll')
        if ($Rid -like 'win-*') {
            $vendorSdks += 'timsdata.dll'
        }
        foreach ($sdk in $vendorSdks) {
            if (-not (Test-Path (Join-Path $stageDir $sdk))) {
                Write-Error "Published $Rid without the vendor SDKs ($sdk is missing) although -IAgreeToVendorLicenses was given"
                exit 3
            }
        }
    }

    if (-not $IncludePdb) {
        Get-ChildItem -Path $stageDir -Filter *.pdb -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force
    }

    Add-OspreyDocs -StageDir $stageDir
    if ($IAgreeToVendorLicenses) {
        Add-VendorEulas -StageDir $stageDir
    }

    # The .NET runtime pack ships createdump readable but not executable for anyone except
    # its owner (744), so a crash under another account would write no dump. The ZIP keeps
    # the mode the file has here.
    $createDump = Join-Path $stageDir 'createdump'
    if (-not $IsWindows -and (Test-Path $createDump)) {
        & chmod 755 $createDump
    }

    # Sign the Windows exe inside the stage before zipping/Setup packaging.
    if ($Rid -like 'win-*') {
        Invoke-OspreySign -Path (Join-Path $stageDir 'Osprey.exe')
        if ($Sign) { Write-UnsignedExecutables -StageDir $stageDir }
    }

    return $stageDir
}

# --- Documentation + README + LICENSE -----------------------------------
function Add-OspreyDocs {
    param([string]$StageDir)

    $docOut = Join-Path $StageDir 'Documentation'
    New-Item -ItemType Directory -Force -Path $docOut | Out-Null

    $cmdHelp = Join-Path $scriptRoot 'Documentation\Help\en\CommandLine.html'
    $workflow = Join-Path $scriptRoot 'Osprey-workflow.html'
    Copy-Item $cmdHelp (Join-Path $docOut 'CommandLine.html') -Force
    Copy-Item $workflow (Join-Path $docOut 'Osprey-workflow.html') -Force

    # The in-repo CommandLine.html cross-links to the workflow page via a
    # raw.githack master URL (good for the website). In the offline bundle,
    # both files sit side by side, so retarget that link to the local copy so
    # the docs work with no network. Operates on the COPY, never the source.
    $staged = Join-Path $docOut 'CommandLine.html'
    $html = Get-Content $staged -Raw
    $html = [regex]::Replace($html, 'https?://raw\.githack\.com/ProteoWizard/pwiz/[^"'' ]*Osprey-workflow\.html', 'Osprey-workflow.html')
    Set-Content -Path $staged -Value $html -NoNewline -Encoding utf8

    # README.md ships, but docs/*.md does not, and the workflow page lands in
    # Documentation/ rather than beside the README. Retarget both link shapes on
    # the COPY so the bundled README has no dead links: docs/ links go to GitHub
    # (there is nothing local to point at), and the workflow link gets its
    # subdirectory. Same approach as the CommandLine.html retarget above.
    #
    # The docs URL deliberately points at master rather than this build's commit.
    # A commit URL would describe exactly the code in the ZIP, but it 404s for any
    # bundle built from an unpushed branch (every developer build), and a dead link
    # is worse than a slightly newer one. Revisit if bundles are ever produced only
    # from pushed release tags.
    #
    # Read and write with explicit encoding rather than Get-Content/Set-Content
    # defaults: the README is BOM-less UTF-8 containing em dashes, and the default
    # round-trip mangles them and prepends a BOM on Windows PowerShell 5.1. The
    # #Requires above should prevent that, but the file is data, so make the
    # handling of it explicit anyway.
    $readmeStaged = Join-Path $StageDir 'README.md'
    Copy-Item (Join-Path $scriptRoot 'README.md') $readmeStaged -Force
    $readme = [System.IO.File]::ReadAllText($readmeStaged, [System.Text.Encoding]::UTF8)
    $docsUrl = 'https://github.com/ProteoWizard/pwiz/blob/master/pwiz_tools/Osprey/docs/'
    $readme = [regex]::Replace($readme, '\]\(docs/([^)]+)\)', ('](' + $docsUrl + '$1)'))
    $readme = [regex]::Replace($readme, '\]\(Osprey-workflow\.html\)', '](Documentation/Osprey-workflow.html)')
    [System.IO.File]::WriteAllText($readmeStaged, $readme, (New-Object System.Text.UTF8Encoding $false))

    Copy-Item (Join-Path $repoRoot 'LICENSE') (Join-Path $StageDir 'LICENSE') -Force
}

# --- Vendor EULAs ---------------------------------------------------------
# A package published with the vendor SDKs carries their license terms beside LICENSE, as the
# ProteoWizard installer does (scripts/installer/build.ps1). Every EULA goes into every package:
# which SDKs a RID can use is the vendor projects' decision, and a superfluous license file is
# harmless where a missing one is not.
function Add-VendorEulas {
    param([string]$StageDir)
    $eulas = Get-ChildItem (Join-Path $repoRoot 'pwiz\data\vendor_readers') -Filter 'EULA.*.txt' -Recurse -File
    if (-not $eulas) {
        Write-Error "No vendor EULAs found under pwiz/data/vendor_readers"
        exit 3
    }
    $eulas | ForEach-Object { Copy-Item $_.FullName (Join-Path $StageDir $_.Name) -Force }
}

# --- Zip (single versioned top-level folder) ----------------------------
function New-OspreyZip {
    param([string]$StageDir)
    # The folder New-OspreyStage named: Osprey-[NoNetRuntime-]<version>-<rid>
    $zipPath = Join-Path $OutputDir "$(Split-Path -Leaf $StageDir).zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Write-Progress-Tc "Zipping $(Split-Path -Leaf $zipPath)"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    # includeBaseDirectory=$true -> the archive contains the single
    # "Osprey-<version>-<rid>/" folder, never root-exploded files.
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $StageDir, $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal, $true)
    Publish-Artifact-Tc $zipPath
    return $zipPath
}

# --- The Linux package of a Linux build ---------------------------------
# Checked for what a package built on Windows gets wrong: the version of another commit,
# Windows vendor libraries, and no permission to execute the program
function Copy-LinuxPackage {
    param([string]$SourceDir)
    $found = @(Get-ChildItem -LiteralPath $SourceDir -Filter 'Osprey-*-linux-x64.zip' -File -ErrorAction SilentlyContinue)
    $expectedName = "Osprey-$version-linux-x64.zip"
    if ($found.Count -ne 1 -or $found[0].Name -ne $expectedName) {
        Write-Error "Expected $expectedName alone in $SourceDir, found: $(($found | ForEach-Object Name) -join ', ')"
        exit 3
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($found[0].FullName)
    try {
        $program = $zip.GetEntry("Osprey-$version-linux-x64/Osprey")
        # Unix permissions are the high 16 bits; 0o111 is execute for anyone
        if (-not $program -or (($program.ExternalAttributes -shr 16) -band 0x49) -eq 0) {
            Write-Error "$expectedName has no executable Osprey: it was not built on Linux"
            exit 3
        }
        $windowsFiles = @($zip.Entries | Where-Object { $_.Name -in 'timsdata.dll', 'MassLynxRaw.dll', 'baf2sql_c.dll' -or $_.Name -like '*.exe' })
        if ($windowsFiles) {
            Write-Error "$expectedName carries Windows files: $(($windowsFiles | ForEach-Object Name) -join ', ')"
            exit 3
        }
        if ($IAgreeToVendorLicenses -and -not ($zip.Entries | Where-Object { $_.Name -eq 'libtimsdata.so' })) {
            Write-Error "$expectedName has no Linux vendor libraries (libtimsdata.so is missing)"
            exit 3
        }
    }
    finally { $zip.Dispose() }
    $zipPath = Join-Path $OutputDir $expectedName
    Copy-Item -LiteralPath $found[0].FullName -Destination $zipPath -Force
    Publish-Artifact-Tc $zipPath
    return $zipPath
}

# --- Setup.exe (delegates layout to Installer/Setup.iss) ----------------
function New-OspreySetup {
    param([string]$StageDir, [switch]$FrameworkDependent)

    $iss = Join-Path $scriptRoot 'Installer\Setup.iss'
    if (-not (Test-Path $iss)) {
        Write-Error "Installer/Setup.iss not found at $iss"
        exit 2
    }

    # Inno Setup 6 is a per-user install of ~10 MB; Ensure-InnoSetup.ps1 fetches it
    # when the machine lacks it and prints the ISCC.exe path either way.
    $ensure = Join-Path $repoRoot 'scripts\installer\Ensure-InnoSetup.ps1'
    $iscc = & pwsh -NoProfile -File $ensure -PassThru | Select-Object -Last 1
    if ($LASTEXITCODE -ne 0 -or -not $iscc -or -not (Test-Path $iscc)) {
        Write-Error "Inno Setup (ISCC.exe) is not available; cannot build the Setup.exe."
        exit 2
    }

    $baseName = if ($FrameworkDependent) { "Osprey-NoNetRuntime-Setup-$version" } else { "Osprey-Setup-$version" }
    $setupPath = Join-Path $OutputDir "$baseName.exe"
    if (Test-Path $setupPath) { Remove-Item $setupPath -Force }

    # Quiet, except when signing: /Q would hide the sign tool's output, which says why a
    # signing failed
    $isccArgs = @(if (-not $Sign) { '/Q' }) + @(
        "/DStagingDir=$StageDir",
        "/DOutputDir=$OutputDir",
        "/DOutputBaseFilename=$baseName",
        "/DMyAppVersion=$version"
    )
    if ($FrameworkDependent) { $isccArgs += '/DNoNetRuntime' }
    if ($Sign) {
        # Inno signs the uninstaller and the Setup.exe itself with a named sign tool.
        # $f is replaced by the (already quoted) file being signed, $q is a literal
        # quote and $$ a literal $.
        function Format-IsccQuoted([string]$text) { '$q' + $text.Replace('$', '$$') + '$q' }
        $signCommand = "pwsh.exe -NoProfile -ExecutionPolicy Bypass -File $(Format-IsccQuoted $signScript)" +
            " -KeyAlias $(Format-IsccQuoted $SignKeyAlias) -CertFile $(Format-IsccQuoted $SignCertFile) -Path `$f"
        $isccArgs += @('/DSignSetup', "/Sospreysign=$signCommand")
    }
    $isccArgs += $iss

    Write-Progress-Tc "Building $(Split-Path -Leaf $setupPath) (Inno Setup)"
    & $iscc @isccArgs | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Write-Error "ISCC failed (exit $LASTEXITCODE)"
        exit $LASTEXITCODE
    }

    Publish-Artifact-Tc $setupPath
    return $setupPath
}

# --- Main ---------------------------------------------------------------
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
New-Item -ItemType Directory -Force -Path $stagingRoot | Out-Null

Write-Host "Osprey package version $version" -ForegroundColor Green
Write-Host "  RIDs:       $($Rid -join ', ')" -ForegroundColor Green
Write-Host "  Output:     $OutputDir" -ForegroundColor Green
Write-Host "  Zip:        $(-not $NoZip)   Setup: $Setup   NoNetRuntime: $NoNetRuntime   Sign: $Sign" -ForegroundColor Green

$artifacts = @()
$winStage = $null
foreach ($r in $Rid) {
    $stage = New-OspreyStage -Rid $r
    if ($r -eq 'win-x64') { $winStage = $stage }
    if (-not $NoZip) {
        $artifacts += (New-OspreyZip -StageDir $stage)
    }
}

if ($LinuxPackageDir) {
    Write-Progress-Tc "Adding the Linux package from $LinuxPackageDir"
    $artifacts += (Copy-LinuxPackage -SourceDir $LinuxPackageDir)
}

$winLightStage = $null
if ($NoNetRuntime) {
    if (-not $winStage) {
        Write-Error "-NoNetRuntime requires win-x64 in -Rid (got: $($Rid -join ', '))"
        exit 2
    }
    $winLightStage = New-OspreyStage -Rid 'win-x64' -FrameworkDependent
    # A publish that kept the runtime would be the full package under the small name
    if (Test-Path (Join-Path $winLightStage 'coreclr.dll')) {
        Write-Error "The NoNetRuntime publish carries the .NET runtime (coreclr.dll is in $winLightStage)"
        exit 3
    }
    if (-not $NoZip) {
        $artifacts += (New-OspreyZip -StageDir $winLightStage)
    }
}

if ($Setup) {
    if (-not $winStage) {
        Write-Error "-Setup requires win-x64 in -Rid (got: $($Rid -join ', '))"
        exit 2
    }
    $artifacts += (New-OspreySetup -StageDir $winStage)
    if ($winLightStage) {
        $artifacts += (New-OspreySetup -StageDir $winLightStage -FrameworkDependent)
    }
}

Write-Host "`nArtifacts:" -ForegroundColor Green
foreach ($a in $artifacts) {
    $sizeMb = [math]::Round((Get-Item $a).Length / 1MB, 1)
    Write-Host ("  {0}  ({1} MB)" -f $a, $sizeMb) -ForegroundColor Green
}
exit 0

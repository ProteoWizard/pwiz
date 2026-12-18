<#
.SYNOPSIS
Build the pwiz-sharp installer (Inno Setup).

.DESCRIPTION
End-to-end packaging pipeline:
  1. build/VendorPinsGenerator — bake the current vendor SDK pins into
     VendorSdkPins.generated.cs (no-op if pins haven't changed).
  2. dotnet build pwiz_tools/MSConvertGUI/MsConvertGUI.csproj -c Release -p:Platform=x64
     (transitively builds MsConvert, vendor projects, etc.)
  3. Stage a filtered copy of the build output (strips vendor SDK DLLs +
     debug symbols + cross-platform runtimes + BCL localization satellites)
  4. Write the stage's executables again to look for the .NET 10 runtime in a dotnet\
     folder beside them, and for a machine-wide one without it; sign them; then copy the
     stage and add the runtime in dotnet\ (common/PrivateDotNetRuntime.ps1; the runtime
     zips are cached under scripts/installer/cache/)
  5. Compile installer/Setup.iss with Inno Setup's ISCC → installer/build/
     ProteoWizard-Setup.exe from that stage, and ProteoWizard-NoNetRuntime-Setup.exe
     from the stage without a runtime

The Inno installer asks the user "Install for me / Install for everyone" at
runtime — drops the dual-MSI complexity of the prior WiX build. ProteoWizard-Setup
needs no .NET on the machine and installs nothing machine-wide, so "for me" never
asks for administrator rights; it only copies files. It used to run Microsoft's
runtime installer when .NET 10 was missing, which is per-machine (UAC even for a
per-user install) and sits for minutes with nothing to show.

Signing (release builds only): with -SignKeyAlias and -SignCertFile, our own executables
are signed once and copied signed into the private-runtime stage, and ISCC signs each
uninstaller and Setup.exe as it compiles, all through scripts/misc/Sign-WithKeyLocker.ps1.
Each file signed uses one KeyLocker signature: four executables, plus an uninstaller and a
Setup.exe per installer (eight for the two default installers, ten with -WithVendorSdks).

.USAGE
    pwsh -File scripts/installer/build.ps1
    pwsh -File scripts/installer/build.ps1 -SkipBuild   # dotnet output is fresh
    pwsh -File scripts/installer/build.ps1 -AutomatedBuild -Variants NoNetRuntime `
        -SignKeyAlias <alias> -SignCertFile <crt>
#>

#requires -Version 7.0
param(
    [switch] $SkipBuild,
    # Also produce ProteoWizard-WithVendorSdks-Setup-<ver>.exe: the installer that carries
    # the runtime plus every Windows vendor SDK, pre-extracted into VendorSdkLoader's cache.
    # That variant never contacts raw.githubusercontent.com, which is what makes it usable
    # in an offline or containerised deployment (see ProteoWizard/container).
    [switch] $WithVendorSdks,
    # Which of the default installers to compile: Bundled (ProteoWizard-Setup, which carries
    # the .NET runtime) and/or NoNetRuntime (ProteoWizard-NoNetRuntime-Setup, which needs the
    # .NET 10 Desktop Runtime installed).
    [ValidateSet('Bundled', 'NoNetRuntime')]
    [string[]] $Variants = @('Bundled', 'NoNetRuntime'),
    # Stamp the assemblies "(automated build)", as build.bat --automated does for TeamCity.
    [switch] $AutomatedBuild,
    # The KeyLocker key alias and its public certificate (.crt); both or neither.
    [string] $SignKeyAlias,
    [string] $SignCertFile
)
$ErrorActionPreference = 'Stop'

$sign = [bool]($SignKeyAlias -or $SignCertFile)
if ($sign -and -not ($SignKeyAlias -and $SignCertFile)) {
    throw "-SignKeyAlias and -SignCertFile must be given together"
}

$installerDir = $PSScriptRoot
# Update-PrivateDotNetRuntimeAppHosts, Add-PrivateDotNetRuntime, Assert-PrivateDotNetRuntimeUsed
# and the pinned runtime version
. (Join-Path $installerDir "common/PrivateDotNetRuntime.ps1")
# Anchor every path off the repo root. Get-PwizSharpRoot uses sentinel
# discovery (pwiz/+pwiz_tools/+Pwiz.sln), so future tree restructures don't
# invalidate the paths below — only the discovery helper itself.
. (Join-Path $installerDir "../Get-PwizSharpRoot.ps1")
$pwizSharp       = $PwizSharpRoot
$msconvertGui    = Join-Path $pwizSharp "pwiz_tools/MSConvertGUI/MsConvertGUI.csproj"
$seems           = Join-Path $pwizSharp "pwiz_tools/SeeMS/SeeMS.csproj"
$msdiff          = Join-Path $pwizSharp "pwiz_tools/Commandline/MsDiff/src/MsDiff.csproj"
# x64, as build.bat, Skyline and Osprey build pwiz-sharp, so the installer packages the same tree
# the tests ran against (and reuses it instead of compiling a second copy).
$msconvertGuiOut = Join-Path $pwizSharp "pwiz_tools/MSConvertGUI/bin/x64/Release/net10.0-windows"
$seemsOut        = Join-Path $pwizSharp "pwiz_tools/SeeMS/bin/x64/Release/net10.0-windows"
$msconvertOut    = Join-Path $pwizSharp "pwiz_tools/Commandline/MsConvert/src/bin/x64/Release/net10.0"
$msdiffOut       = Join-Path $pwizSharp "pwiz_tools/Commandline/MsDiff/src/bin/x64/Release/net10.0"
$outDir         = Join-Path $installerDir "build"
$stagingDir     = Join-Path $outDir "stage"
# The stage plus the .NET runtime; ProteoWizard-Setup and the WithVendorSdks installer pack it
$privateStageDir = Join-Path $outDir "stage-privateruntime"
$needPrivateStage = $WithVendorSdks -or ('Bundled' -in $Variants)
$cacheDir       = Join-Path $installerDir "cache"

if (-not (Test-Path $outDir))   { New-Item -ItemType Directory $outDir   | Out-Null }
if (-not (Test-Path $cacheDir)) { New-Item -ItemType Directory $cacheDir | Out-Null }

# Read the vendor table from build/vendor-sdk-pins.json (single source of truth, shared
# with build/VendorPinsGenerator).
$pinsJson = Join-Path $pwizSharp "build/vendor-sdk-pins.json"
$vendorSdkPrefixes = (Get-Content -Raw $pinsJson | ConvertFrom-Json).vendors |
    ForEach-Object { $_.prefixes } | Sort-Object -Unique

# 1. Refresh vendor SDK pins.
#    --require-all-pins because step 3 strips every vendor SDK from the payload (it filters on
#    the very prefixes this table supplies), leaving the pinned URLs as the installed app's only
#    route to a vendor SDK. Without it an uncommitted archive just warns, the installer builds
#    green, and the missing vendor shows up as "Unable to load DLL '<x>'" on a user's machine.
Write-Host "==> VendorPinsGenerator" -ForegroundColor Cyan
$pinsGenProj = Join-Path $pwizSharp "build/VendorPinsGenerator/VendorPinsGenerator.csproj"
dotnet run --project $pinsGenProj -c Release -- $pwizSharp --require-all-pins
if ($LASTEXITCODE -ne 0) { throw "VendorPinsGenerator failed (exit $LASTEXITCODE)" }

# 2. Build MSConvertGUI + SeeMS Release. MSConvertGUI's chain produces
#    msconvert.exe + MSConvertGUI.exe + all Pwiz.* DLLs. SeeMS is a
#    separate WinExe target that produces seems.exe (plus its own copies
#    of the shared Pwiz.* DLLs which are identical so deduping is trivial at
#    staging time).
if (-not $SkipBuild) {
    Write-Host "`n==> dotnet build (Release)" -ForegroundColor Cyan
    $buildProps = @("-p:Platform=x64", "-p:IAgreeToVendorLicenses=true")
    if ($AutomatedBuild) { $buildProps += "-p:AutomatedBuild=true" }
    dotnet build $msconvertGui -c Release @buildProps --nologo
    if ($LASTEXITCODE -ne 0) { throw "MSConvertGUI build failed (exit $LASTEXITCODE)" }
    dotnet build $seems        -c Release @buildProps --nologo
    if ($LASTEXITCODE -ne 0) { throw "SeeMS build failed (exit $LASTEXITCODE)" }
    # Built on its own: msdiff is not in MSConvertGUI's or SeeMS's reference chain, so nothing
    # above produces it.
    dotnet build $msdiff       -c Release @buildProps --nologo
    if ($LASTEXITCODE -ne 0) { throw "MsDiff build failed (exit $LASTEXITCODE)" }
}

foreach ($exe in @("MSConvertGUI.exe", "msconvert.exe", "7za.exe")) {
    if (-not (Test-Path (Join-Path $msconvertGuiOut $exe))) {
        throw "expected $exe in $msconvertGuiOut but it's missing — did the build succeed?"
    }
}
if (-not (Test-Path (Join-Path $seemsOut "seems.exe"))) {
    throw "expected seems.exe in $seemsOut but it's missing — did the SeeMS build succeed?"
}
if (-not (Test-Path (Join-Path $msdiffOut "msdiff.exe"))) {
    throw "expected msdiff.exe in $msdiffOut but it's missing — did the MsDiff build succeed?"
}

# 3. Stage a filtered copy of the build output. We walk MSConvertGUI's bin
#    first, then SeeMS's bin — the second pass adds seems.exe + any
#    SeeMS-only deps (ZedGraph, MSGraph, DigitalRune.Windows.Docking) without
#    overwriting files MSConvertGUI already staged.
Write-Host "`n==> stage payload (strip vendor SDKs + debug symbols + i18n satellites)" -ForegroundColor Cyan
if (Test-Path $stagingDir) { Remove-Item $stagingDir -Recurse -Force }
New-Item -ItemType Directory $stagingDir -Force | Out-Null

function Should-Skip([string] $relName) {
    if ($relName -match '\.(pdb|xml)$') { return $true }
    if ($relName -match '^runtimes[\\/](?!win-x64[\\/]|win[\\/])') { return $true }
    # Non-Windows binaries. These projects publish for both RIDs, so their bin directories
    # carry Linux and macOS natives beside the Windows ones: the vendors' own .so files
    # (Waters libMassLynxRaw, Bruker libbaf2sql_c and libtimsdata), libhdf5's .so/.dylib set,
    # the Linux 7zz, and the extension-less Linux apphosts. In a Windows installer they are
    # dead weight -- 46 MB of a 97 MB payload -- and the three vendor ones are licensed SDK
    # binaries that this very filter exists to keep out of the artifact.
    #
    # The vendor-prefix check below cannot catch them even in principle: it is gated on
    # Windows extensions, and 'libtimsdata' does not begin with the 'timsdata' pin prefix
    # anyway. Extension-less entries are listed by name rather than skipped as a class,
    # because a data file without an extension would otherwise be dropped silently.
    if ($relName -match '\.(so|dylib|a)(\.\d+)*$') { return $true }
    if ((Split-Path -Leaf $relName) -in @('7zz', 'msconvert', 'msdiff')) { return $true }
    if ($relName -match '^(cs|de|es|fr|it|ja|ko|pl|pt-BR|ru|tr|zh-Hans|zh-Hant)[\\/]') { return $true }
    # Bruker's CompassXtract runtime (YEP / FID) is fetched to the vendor cache and then copied
    # next to the executable on first use, so a developer bin that has converted a YEP holds ~25 MB
    # of it. The DLLs are caught by the vendor prefixes below; these two are not, and the marker in
    # particular MUST NOT ship: it is what tells the installed app the payload is already in place,
    # so shipping it without the payload would disable the install-on-first-use it stands for.
    if ($relName -match '\.(installed|cxttmp)$') { return $true }
    # .manifest joins dll/exe in the prefix check because the CompassXtract SxS manifests are
    # vendor payload too. It is a prefix match, not a blanket rule, so the Microsoft.VC90.*
    # manifests we deliberately ship (see Bruker.csproj) are untouched.
    if ($relName -match '\.(dll|exe|manifest)$') {
        $leaf = Split-Path -Leaf $relName
        foreach ($p in $vendorSdkPrefixes) {
            if ($leaf -like "$p*") { return $true }
        }
    }
    return $false
}

function Stage-From([string] $source, [switch] $TopLevelOnly, [string] $DestRoot = $stagingDir) {
    $copied = 0; $bytesCopied = 0L; $bytesSkipped = 0L; $dups = 0
    $items = if ($TopLevelOnly) { Get-ChildItem $source -File } else { Get-ChildItem $source -Recurse -File }
    $items | ForEach-Object {
        $rel = $_.FullName.Substring($source.Length + 1)
        if (Should-Skip $rel) { $bytesSkipped += $_.Length; return }
        $dest = Join-Path $DestRoot $rel
        if (Test-Path $dest) { $dups++; return }
        $destDir = Split-Path -Parent $dest
        if (-not (Test-Path $destDir)) { New-Item -ItemType Directory $destDir -Force | Out-Null }
        Copy-Item $_.FullName $dest
        $copied++; $bytesCopied += $_.Length
    }
    Write-Host "    from $((Split-Path -Leaf (Split-Path -Parent $source))): $copied new ($([math]::Round($bytesCopied/1MB, 2)) MB), $dups dup, $([math]::Round($bytesSkipped/1MB, 1)) MB skipped"
}

function Build-Payload([string] $DestRoot) {
Stage-From $msconvertGuiOut -DestRoot $DestRoot
Stage-From $seemsOut -DestRoot $DestRoot
# msconvert's own bin, third: MSConvertGUI's chain builds msconvert.exe, but a referencing
# project only inherits the referenced project's assemblies, not every transitive package
# asset it resolved. MsConvert pulls five that MSConvertGUI does not -- notably
# System.Configuration.ConfigurationManager, which Agilent's MHDAC needs to read
# BaseDataAccess.dll.config. Staging the GUI alone shipped an msconvert.exe whose Agilent
# reader died at the first spectrum with "Could not load ... ConfigurationManager".
#
# Top level only: this bin also holds a nested win-x64/ RID tree that is a second copy of
# everything already staged above. Recursing it added 706 files / 238 MB and pushed the
# installer from 68 MB to 113 MB for five assemblies that all sit in the root.
Stage-From $msconvertOut -TopLevelOnly -DestRoot $DestRoot

# msdiff, likewise top-level only. Everything it needs is already staged by the three passes
# above, so in practice this contributes msdiff.exe and its two json sidecars - but it is the
# validation tool the container's vendor sweep shells out to, and an image without it reports
# every conversion as failed while the conversions themselves were fine.
Stage-From $msdiffOut -TopLevelOnly -DestRoot $DestRoot

# ...plus msconvert's wiff2/ subdirectory, which MSConvertGUI's bin also lacks. Wiff2LoadContext
# loads its Cecil-patched Unity.Abstractions and the SDK-matched System.Data.SQLite 1.0.109 from
# AppContext.BaseDirectory\wiff2; without it the wiff2 ALC initialises against the wrong
# dependency versions and the read fails later, reaching for SCIEX.Apis.Control.v1 through the
# default ALC (which no archive supplies). Named explicitly rather than recursing $msconvertOut:
# the only other subtree there is a win-x64/ RID copy of everything already staged.
$wiff2Src = Join-Path $msconvertOut "wiff2"
if (Test-Path $wiff2Src) {
    $wiff2Dest = Join-Path $DestRoot "wiff2"
    New-Item -ItemType Directory $wiff2Dest -Force | Out-Null
    $n = 0
    Get-ChildItem $wiff2Src -File | ForEach-Object {
        if (Should-Skip "wiff2\$($_.Name)") { return }
        Copy-Item $_.FullName (Join-Path $wiff2Dest $_.Name)
        $n++
    }
    Write-Host "    from wiff2/: $n files"
}

# Vendor EULAs, beside the binaries where the C++ installer put them. Every variant reads
# vendor files - the default ones fetch the SDKs on first use, the offline one carries them -
# so every variant ships the license terms.
$eulas = Get-ChildItem (Join-Path $pwizSharp "pwiz/data/vendor_readers") -Filter "EULA.*.txt" -Recurse -File
if (-not $eulas) { throw "No vendor EULAs found under pwiz/data/vendor_readers" }
$eulas | ForEach-Object { Copy-Item $_.FullName (Join-Path $DestRoot $_.Name) }
Write-Host "    vendor EULAs: $($eulas.Count) files"
}

Build-Payload $stagingDir

# The programs of ours in the payload: the ones pointed at the private runtime, and signed.
$ownExecutables = @("MSConvertGUI.exe", "msconvert.exe", "seems.exe", "msdiff.exe")

# 3a. Write every .NET executable in the stage again to look for its runtime in a dotnet\
#     folder beside it, and for a machine-wide runtime when there is none. Every installer
#     packs these same files; only ProteoWizard-Setup and the WithVendorSdks installer add
#     the folder (3b). Done before signing, because writing an executable again drops its
#     signature.
Write-Host "`n==> point the executables at a private .NET runtime" -ForegroundColor Cyan
$rewritten = Update-PrivateDotNetRuntimeAppHosts -StageDir $stagingDir -CacheDir $cacheDir -SdkProjectDir $pwizSharp
Write-Host "    rewritten: $($rewritten -join ', ')"
# One left as built would ignore the runtime folder and look only for a machine-wide runtime,
# and only a user without one would find out.
$notRewritten = $ownExecutables | Where-Object { $_ -notin $rewritten }
if ($notRewritten) {
    throw "Not pointed at the private runtime: $($notRewritten -join ', '). Each needs its .dll and .runtimeconfig.json beside it in the stage."
}

# 3b. Private-runtime stage: the stage plus the .NET runtime in dotnet\. The executables
#     would run on the build machine's .NET without it, so the host's own trace must say
#     msconvert ran on the runtime in the folder. Without a private stage, the rewritten
#     msconvert must still run. Both checks come before signing, so a failed build spends no
#     signatures.
if ($needPrivateStage) {
    Write-Host "`n==> private-runtime stage (.NET $PrivateDotNetRuntimeVersion)" -ForegroundColor Cyan
    if (Test-Path $privateStageDir) { Remove-Item $privateStageDir -Recurse -Force }
    Copy-Item $stagingDir $privateStageDir -Recurse
    Add-PrivateDotNetRuntime -StageDir $privateStageDir -CacheDir $cacheDir
    Write-Host "    runtime in $privateStageDir\$PrivateDotNetRuntimeFolder"
    Assert-PrivateDotNetRuntimeUsed -Exe (Join-Path $privateStageDir "msconvert.exe") -Arguments '--help' `
        -ExpectedOutput 'Usage: msconvert' -TraceFile (Join-Path $outDir "privateruntime-hosttrace.txt")
}
else {
    $output = & (Join-Path $stagingDir "msconvert.exe") --help 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or -not $output.Contains('Usage: msconvert')) {
        throw "The rewritten msconvert.exe --help failed (exit $LASTEXITCODE): $output"
    }
}

# 3c. Sign our own executables (signing builds only), once, in the stage, and copy them
#     signed into the private-runtime stage, so that every installer ships the same signed
#     files. Only the executables, to keep each release to a few KeyLocker signatures: our
#     own DLLs (Pwiz.*, and the assemblies behind these executables) are not signed yet, and
#     third-party files (7za.exe, NuGet DLLs, the .NET runtime, which Microsoft signed) are
#     left as their publishers shipped them.
$signScript = Join-Path $pwizSharp "scripts/misc/Sign-WithKeyLocker.ps1"
function Sign-StageExecutables([string] $stage) {
    Write-Host "`n==> sign our executables in $stage" -ForegroundColor Cyan
    $toSign = $ownExecutables | ForEach-Object {
        $path = Join-Path $stage $_
        if (-not (Test-Path $path)) { throw "expected $_ in $stage to sign it, but it is missing" }
        $path
    }
    & $signScript -Path $toSign -KeyAlias $SignKeyAlias -CertFile $SignCertFile
    if ($LASTEXITCODE -ne 0) { throw "Signing the executables in $stage failed (exit $LASTEXITCODE)" }
    # Report, not fail: an executable added to the payload later shows up here until it is
    # either added to the list above or found to be third-party
    Get-ChildItem $stage -Recurse -File -Filter *.exe |
        Where-Object { (Get-AuthenticodeSignature -LiteralPath $_.FullName).Status -ne 'Valid' } |
        ForEach-Object { Write-Host "    unsigned executable: $($_.FullName.Substring($stage.Length + 1))" }
}
if ($sign) {
    Sign-StageExecutables $stagingDir
    if ($needPrivateStage) {
        $ownExecutables | ForEach-Object { Copy-Item (Join-Path $stagingDir $_) (Join-Path $privateStageDir $_) -Force }
    }
}

# 3d. Vendor SDK cache (only for -WithVendorSdks).
#
#     Produces one <Vendor>-<Version> directory per Windows pin, laid out exactly as
#     VendorSdkLoader.EnsureExtracted would have produced it on first use, each with the
#     .ok marker that tells the loader not to download or extract. Mirrors that method
#     and FlattenVendorArchiveLayout: 7za with the archive password, then hoist
#     vendor_api/<Vendor>/** to the top level, dropping wrong-arch subtrees. Keep the two
#     in step — a layout the loader disagrees with fails as a silent re-download, not an
#     error. Verify-VendorCache below is the guard against exactly that drift.
$vendorCacheDir = Join-Path $outDir "vendor-cache"

function Build-VendorCache {
    $sevenZa = Join-Path $msconvertGuiOut "7za.exe"
    if (-not (Test-Path $sevenZa)) { throw "7za.exe not found at $sevenZa" }
    # Same fixed licence-agreement password the runtime loader uses.
    $pw = "i-agree-to-the-vendor-licenses"
    $repoRoot = $pwizSharp

    # Versions come from the pin table the generator just rewrote (step 1), so the cache
    # keys cannot disagree with the table the installed app resolves against.
    $pinsCs = Join-Path $pwizSharp "pwiz/data/vendor_readers/Common/VendorSdkPins.generated.cs"
    $pinsCsText = Get-Content -Raw $pinsCs
    $versions = @{}
    foreach ($m in [regex]::Matches($pinsCsText, 'Name:\s*"([^"]+)",\s*[\r\n]+\s*Version:\s*"([^"]+)"')) {
        $versions[$m.Groups[1].Value] = $m.Groups[2].Value
    }

    if (Test-Path $vendorCacheDir) { Remove-Item $vendorCacheDir -Recurse -Force }
    New-Item -ItemType Directory $vendorCacheDir -Force | Out-Null

    $vendors = (Get-Content -Raw $pinsJson | ConvertFrom-Json).vendors
    foreach ($v in $vendors) {
        # Windows installer: skip pins that exist only for a non-Windows runtime.
        if ($v.os -and $v.os -ne 'windows') {
            Write-Host "    skip $($v.name) (os=$($v.os))"
            continue
        }
        if (-not $versions.ContainsKey($v.name)) {
            throw "no Version for '$($v.name)' in $pinsCs — did VendorPinsGenerator run?"
        }
        $archive = Join-Path $repoRoot $v.path
        if (-not (Test-Path $archive)) { throw "vendor archive missing: $archive" }

        $dest = Join-Path $vendorCacheDir "$($v.name)-$($versions[$v.name])"
        New-Item -ItemType Directory $dest -Force | Out-Null
        & $sevenZa x -y "-p$pw" "-o$dest" $archive | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "7za failed extracting $archive (exit $LASTEXITCODE)" }

        # Flatten vendor_api/<Vendor>/** onto $dest, dropping x86/mips; first file wins.
        $nested = Join-Path $dest "vendor_api"
        if (Test-Path $nested) {
            foreach ($vendorDir in Get-ChildItem $nested -Directory) {
                foreach ($f in Get-ChildItem $vendorDir.FullName -Recurse -File) {
                    $rel = $f.FullName.Substring($vendorDir.FullName.Length + 1)
                    $first = ($rel -split '[\\/]')[0]
                    if ($first -ieq 'x86' -or $first -ieq 'mips') { continue }
                    $target = Join-Path $dest $f.Name
                    if (-not (Test-Path $target)) { Move-Item $f.FullName $target }
                }
            }
            # By this point every wanted file has been moved out and $nested holds only what the
            # flatten skipped on purpose: the x86/mips subtrees (18 files for Shimadzu, 8 for
            # Agilent, 3 for ABI; none for Waters or Thermo) and same-name duplicates. Deleting
            # it is tidying, not part of building the cache.
            #
            # Recursive delete is not reliable enough to bet the build on: on a TeamCity EC2
            # agent this threw "The directory is not empty" over a Waters tree holding two empty
            # directories, while the same commit and step passed on the MacCoss agent. Whatever
            # holds the handle for those milliseconds (the agents' checkout volume behaves unlike
            # local NTFS -- the same class of difference that makes std::filesystem::canonical
            # throw there), retrying clears it.
            #
            # A leftover is never fatal, whatever it contains. The runtime does exactly the same
            # flatten in VendorSdkLoader.FlattenVendorArchiveLayout, deletes $nested inside a
            # best-effort try/catch, and keys EnsureExtracted purely off the .ok marker -- so a
            # directory that survives here is invisible to the loader and costs no re-download.
            # Whether the flatten actually worked is asserted by Verify-VendorCache instead, on
            # the thing that matters: the DLLs are at the top level.
            for ($try = 1; $try -le 5 -and (Test-Path $nested); $try++) {
                Remove-Item $nested -Recurse -Force -ErrorAction SilentlyContinue
                if (Test-Path $nested) { Start-Sleep -Milliseconds (100 * $try) }
            }
            if (Test-Path $nested) {
                $left = @(Get-ChildItem $nested -Recurse -File -Force -ErrorAction SilentlyContinue)
                Write-Host ("      note: {0} vendor_api left behind ({1} skipped file(s)); harmless, the loader ignores it" -f
                            $v.name, $left.Count)
            }
        }

        # Overlay any assembly the build patched. Agilent's BaseCommon / BaseDataAccess are
        # Cecil-rewritten by Agilent.csproj to strip Delegate.BeginInvoke, which .NET 5+ removed;
        # the archive still holds the originals. Extracting straight from the archive therefore
        # caches an unpatched SDK, and Agilent dies on open with "MassSpecDataReader uses
        # delegate.BeginInvoke ... cannot open Agilent .d files" — but only for files that reach
        # the async metadata path, which is why a single-scan fixture does not catch it.
        foreach ($f in Get-ChildItem $dest -File -Filter *.dll) {
            $built = Join-Path $msconvertOut $f.Name
            if ((Test-Path $built) -and ((Get-Item $built).Length -ne $f.Length)) {
                Copy-Item $built $f.FullName -Force
                Write-Host "      overlaid build-patched $($f.Name)"
            }
        }

        # Vendor natives are loaded from this cache directory by full path, which resolves THEIR
        # imports from here rather than from the directory holding the executable, so the VC++
        # runtime they link has to be here too. App-local is enough only on a machine that
        # carries the redistributable.
        #
        # Every vendor, not just the ones known to need it. Shimadzu was the first found (its
        # natives return a structurally valid mzML with no spectra when MFC140 is missing, which
        # wine has no builtin for), and Agilent was the second: BaseTof.dll is mixed-mode and
        # imports MSVCR120/MSVCP120, failing on a clean agent with "The specified module could
        # not be found" - naming BaseTof, which is present, rather than the CRT, which is not.
        #
        # Deliberately the same prefix set VendorSdkLoader.StageNativeCrt uses at run time, so
        # the bundled cache and a downloaded one agree. Without this the two disagree exactly
        # where it is hardest to notice: the default installer would work and the offline one
        # would not.
        $crtStaged = 0
        foreach ($src in Get-ChildItem $msconvertOut -File -Filter *.dll) {
            if ($src.Name -notmatch '^(msvcr|msvcp|vcruntime|concrt|mfc)') { continue }
            Copy-Item $src.FullName (Join-Path $dest $src.Name) -Force
            $crtStaged++
        }
        Write-Host "      staged $crtStaged VC runtime DLLs beside the $($v.name) natives"

        Set-Content -Path (Join-Path $dest ".ok") -NoNewline `
            -Value "staged by scripts/installer/build.ps1 -WithVendorSdks from $($v.path)"
        $mb = [math]::Round((Get-ChildItem $dest -Recurse -File | Measure-Object Length -Sum).Sum / 1MB, 1)
        Write-Host "    $($v.name)-$($versions[$v.name]): $mb MB"
    }
}

function Verify-VendorCache {
    # A cache the loader disagrees with degrades to a silent re-download, so assert the
    # invariants that would actually cause it: the .ok marker EnsureExtracted keys off, and
    # DLLs at the top level where the resolvers look.
    #
    # A surviving vendor_api directory is NOT one of them, though it used to throw here. The
    # loader's own flatten deletes it inside a best-effort try/catch and never consults it
    # again, so its presence changes nothing at run time -- and asserting on it made the
    # tolerant retry in Build-VendorCache unreachable, turning a cosmetic leftover on one CI
    # agent into a failed installer build.
    $dirs = Get-ChildItem $vendorCacheDir -Directory
    if ($dirs.Count -eq 0) { throw "vendor cache is empty" }
    foreach ($d in $dirs) {
        if (-not (Test-Path (Join-Path $d.FullName ".ok"))) { throw "$($d.Name): no .ok marker" }
        if (-not (Get-ChildItem $d.FullName -File -Filter *.dll)) { throw "$($d.Name): no DLLs at top level" }
    }
    Write-Host "    verified $($dirs.Count) cache directories"
}

if ($WithVendorSdks) {
    Write-Host "`n==> vendor SDK cache (-WithVendorSdks)" -ForegroundColor Cyan
    Build-VendorCache
    Verify-VendorCache
}

# 4. ISCC compile.
$iscc = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
if (-not $iscc) {
    $candidates = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
    )
    $found = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $found) {
        throw "ISCC.exe not found. Install Inno Setup 6 (winget install JRSoftware.InnoSetup) and rerun."
    }
    $iscc = $found
} else {
    $iscc = $iscc.Source
}

# 5. Stamp a version: 4.0.YYDOY-gitsha.
#    Mirrors the cpp pwiz tagging convention (major 4 = the .NET-port lineage).
#       YYDOY  = two-digit year + three-digit day-of-year (e.g. 26140 = 2026-05-20)
#                of HEAD's committer date, as build/PwizVersion.targets computes it
#                for the assembly versions, so a rebuild of a past commit (e.g. for
#                the monthly release archive) is stamped with that commit's date.
#                Like that target, it reads %ci (%cs needs git 2.20) and falls back
#                to today's UTC date when git gives no date (no git, no history).
#                Sortable, ~5 chars, unambiguous across years, and zero-padded so
#                lexical sort matches chronological sort.
#       gitsha = first 7 chars of HEAD; --short defaults to 7. We strip the leading
#                `g` prefix that `git describe` would add — Inno's version field
#                accepts arbitrary text but starting with a letter trips some
#                Win32 version-info parsers.
#    Local "dev" builds with no git history fall back to 4.0.0-dev so direct
#    ISCC invocations still produce a versioned installer.
$gitSha = ""
$commitDate = ""
try {
    Push-Location $pwizSharp
    $gitSha = (git rev-parse --short=7 HEAD 2>$null).Trim()
    $commitDate = (git log -1 --format=%ci HEAD 2>$null).Trim()
} catch { }
finally { Pop-Location }
$versionDate = (Get-Date).ToUniversalTime()
if ($commitDate -match '^\d{4}-\d{2}-\d{2}') {
    $versionDate = [datetime]::ParseExact($commitDate.Substring(0, 10), 'yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
}
$yyDoy = "{0:00}{1:000}" -f ($versionDate.Year % 100), $versionDate.DayOfYear
if ([string]::IsNullOrWhiteSpace($gitSha)) {
    $appVersion = "4.0.0-dev"
} else {
    $appVersion = "4.0.$yyDoy-$gitSha"
}
Write-Host "`n==> Stamping version: $appVersion" -ForegroundColor Cyan

# 6. ISCC compile — produce both installer variants from one Setup.iss source.
#    Pass 1: /DPrivateRuntime, from the stage that carries the .NET 10 runtime.
#    Pass 2: /DNoNetRuntime, from the stage without one (aborts at install time if
#            .NET 10 isn't already present).
$iss = Join-Path $installerDir "Setup.iss"

# Signing builds name a sign tool for Setup.iss's SignTool directive; ISCC then signs the
# uninstaller and the Setup.exe. In the command, $f is the (quoted) file to sign, $q a
# literal quote and $$ a literal $.
$signIsccArgs = @()
if ($sign) {
    function Quote-ForIscc([string] $text) { '$q' + $text.Replace('$', '$$') + '$q' }
    $signCommand = "pwsh.exe -NoProfile -ExecutionPolicy Bypass -File $(Quote-ForIscc $signScript)" +
        " -KeyAlias $(Quote-ForIscc $SignKeyAlias) -CertFile $(Quote-ForIscc $SignCertFile) -Path `$f"
    $signIsccArgs = @("/DSignSetup", "/Spwizsign=$signCommand")
}

function Invoke-Iscc {
    param(
        [string] $OutputBaseFilename,
        [string[]] $ExtraDefines = @(),
        [string] $Staging = $stagingDir
    )
    Write-Host "`n==> ISCC compile: $OutputBaseFilename" -ForegroundColor Cyan
    # Quiet, except when signing: /Q would hide the sign tool's output, which says why a
    # signing failed
    $quiet = @(if (-not $sign) { "/Q" })
    $args = $quiet + @(
        "/DStagingDir=$Staging",
        "/DOutputDir=$outDir",
        "/DOutputBaseFilename=$OutputBaseFilename",
        "/DMyAppVersion=$appVersion"
    ) + $ExtraDefines + $signIsccArgs + @($iss)
    & $iscc @args
    if ($LASTEXITCODE -ne 0) { throw "ISCC compile failed for $OutputBaseFilename (exit $LASTEXITCODE)" }
}

# Version suffix on the filenames so multiple builds can coexist in one folder
# without overwriting each other (releases, nightlies, cherry-pick verifications,
# etc. all drop side-by-side into installer/build/ instead of clobbering the
# previous run's artifact).
$bundledName = "ProteoWizard-Setup-$appVersion"
$lightName   = "ProteoWizard-NoNetRuntime-Setup-$appVersion"
$reportNames = @()
if ('Bundled' -in $Variants) {
    Invoke-Iscc -OutputBaseFilename $bundledName -Staging $privateStageDir -ExtraDefines @("/DPrivateRuntime")
    $reportNames += $bundledName
}
if ('NoNetRuntime' -in $Variants) {
    Invoke-Iscc -OutputBaseFilename $lightName -ExtraDefines @("/DNoNetRuntime")
    $reportNames += $lightName
}

# Pass 3 (opt-in): the private runtime + the vendor SDK cache. Built on the stage that
# carries the runtime rather than the light one because its whole reason to exist is
# deployments that cannot reach the network, and those cannot fetch a .NET runtime either.
$vendorName = "ProteoWizard-WithVendorSdks-Setup-$appVersion"
if ($WithVendorSdks) {
    Invoke-Iscc -OutputBaseFilename $vendorName -Staging $privateStageDir `
        -ExtraDefines @("/DPrivateRuntime", "/DWithVendorSdks", "/DVendorCacheDir=$vendorCacheDir")
    $reportNames += $vendorName
}

# Write the resolved version next to the .exes so Installer.Tests can pin to it
# without re-deriving from the filename (the date+sha format is build.ps1's
# internal convention, not a public contract).
Set-Content -Path (Join-Path $outDir "installer-version.txt") -Value $appVersion -NoNewline

# 7. Report.
Write-Host ""
foreach ($base in $reportNames) {
    $setupPath = Join-Path $outDir "$base.exe"
    if (-not (Test-Path $setupPath)) {
        Write-Host "MISSING: $setupPath" -ForegroundColor Red
        continue
    }
    $size = [math]::Round((Get-Item $setupPath).Length / 1MB, 1)
    $hash = (Get-FileHash -Path $setupPath -Algorithm SHA256).Hash
    Write-Host "Setup:   $setupPath" -ForegroundColor Green
    Write-Host "Version: $appVersion"
    Write-Host "Size:    $size MB"
    Write-Host "SHA-256: $hash"
    Write-Host ""
}

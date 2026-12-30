<#
.SYNOPSIS
Build the Skyline / Skyline-daily installer (Inno Setup) from a .NET build of Skyline.

.DESCRIPTION
Packaging pipeline on top of the Skyline build (build.bat):
  1. Build Skyline.csproj x64 into an emptied bin\installer-build\<Config>, a folder
     Skyline is never run from, and read the channel (Skyline.exe or Skyline-daily.exe)
     and version off the exe.
  2. Stage a filtered copy: everything the build put next to Skyline except the
     NuGet doc-comment XML files, the non-Windows native runtimes and any stray
     RID-named publish folder.
  3. Read what this build is called and where it is published from the ProductName
     and InstallUrl application settings in the staged <channel>.dll.config, which
     Skyline's app.config put there. InstallUrl is a folder; in it, <ProductName>.json
     is the update manifest, the small JSON file Skyline's startup check reads to
     learn the published version, and <ProductName>-Setup-<version>.exe is that
     version's installer. Write the manifest and name the installer accordingly.
  4. Make a second stage with a private .NET runtime: the stage plus the pinned
     runtime from Microsoft's zips in a dotnet\ folder, and every .NET executable
     rewritten to look for the runtime there. Give each stage a cmd\ folder holding
     one executable, the command line under a name of the product's own (SkylineCmd,
     SkylineDailyCmd), which runs the SkylineCmd beside Skyline; the installer offers
     to put that folder on the PATH.
  5. Zip each stage, the installed tree under one folder, for running Skyline
     without installing it: <ProductName>-<version>.zip with the private runtime,
     holding the folder <ProductName>-<version>-win-x64, and
     <ProductName>-NoNetRuntime-<version>.zip without, holding the folder
     <ProductName>-NoNetRuntime-<version>-win-x64. The folder is named as in every
     other zip file of Skyline and Osprey, so that versions unzip side by side. Copy
     DownloadPage.html beside them as <ProductName>.html.
  6. Compile Setup.iss twice: <ProductName>-Setup-<version>.exe from the
     private-runtime stage, which needs no runtime on the machine and so never
     needs administrator rights, and <ProductName>-NoNetRuntime-Setup-<version>.exe,
     which only checks that the .NET 10 Desktop Runtime is installed.
  7. Record what was built in release-info.json (scripts\misc\Publish-InstallerRelease.ps1
     -Mode Describe), which is what a release is later checked against, and report.

The installer itself is described in Setup.iss. Test-Installer.ps1 exercises a built
installer end to end (silent install, SkylineCmd smoke, uninstall).

.PARAMETER Configuration
Which Skyline configuration to build and package. Release by default.

.PARAMETER OutputDir
Where the installers land. Default ..\..\bin\installer (gitignored).

.PARAMETER Official
A release build: the assemblies carry neither "(developer build)" nor "(automated build)"
(-p:OfficialBuild=true). Give build.bat --official for the build before this one, or the
projects Skyline references are all rebuilt here.

.PARAMETER TestName
A test build, to hand to someone without touching their Skyline: the product is called
<ProductName>-<TestName>, so it installs beside the real one and never replaces it, and its
InstallUrl is the test subfolder of the real one, so it is never offered a release as an
update. Not with -Official.

.PARAMETER Commit
The commit release-info.json records. Default: the checkout's HEAD.

.PARAMETER SignKeyAlias
The KeyLocker key alias to sign with; given together with -SignCertFile. Skyline's own
executables are then signed in both stages, before the zips and the installers are made
from them, and Inno signs each uninstaller and Setup.exe as it compiles, all through
scripts\misc\Sign-WithKeyLocker.ps1. Each file signed uses one KeyLocker signature: twelve
for a release (four executables in each stage, two uninstallers, two installers).
Unsigned when omitted.

.PARAMETER SignCertFile
The public certificate (.crt) of that key.

.PARAMETER LinuxPackageDir
A folder holding Skyline[-daily]-<version>-linux-x64.zip, the SkylineCmd package that
package-linux.sh makes on a Linux build of the same commit. It is checked (the version of
this build, an executable SkylineCmd, no Windows files) and copied beside the installers
under this build's product name, so that it is released with them. A Linux package is
never built here: BlibBuild, BlibFilter and the vendor libraries follow the build machine.

.USAGE
    pwsh -File pwiz_tools/Skyline/Executables/Installer/build.ps1
    pwsh -File pwiz_tools/Skyline/Executables/Installer/build.ps1 -Official `
        -SignKeyAlias <alias> -SignCertFile <crt>
#>
#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')] [string] $Configuration = 'Release',
    [string] $OutputDir,
    [switch] $Official,
    [ValidatePattern('^[A-Za-z0-9]*$')] [string] $TestName,
    [string] $Commit,
    [string] $SignKeyAlias,
    [string] $SignCertFile,
    [string] $LinuxPackageDir
)
$ErrorActionPreference = 'Stop'

if ($Official -and $TestName) { throw "-TestName makes a test build, which cannot be -Official" }
$sign = [bool]($SignKeyAlias -or $SignCertFile)
if ($sign -and -not ($SignKeyAlias -and $SignCertFile)) {
    throw "-SignKeyAlias and -SignCertFile must be given together"
}

$installerDir = $PSScriptRoot
$skylineDir   = (Resolve-Path (Join-Path $installerDir '..\..')).Path
$repoRoot     = (Resolve-Path (Join-Path $skylineDir '..\..')).Path
$pwizSharpInstaller = Join-Path $repoRoot 'scripts\installer'
if (-not $OutputDir) { $OutputDir = Join-Path $skylineDir 'bin\installer' }
# Absolute, because it is handed to ISCC, which resolves relative paths against the script.
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
$stagingDir = Join-Path $OutputDir 'stage'
$cacheDir   = Join-Path $pwizSharpInstaller 'cache'

# 1. Build Skyline into an emptied folder of its own, which Skyline is never run from, so
#    that nothing a run writes beside the exe can reach the installer: its user.config,
#    its logs, or the Tools folder of installed external tools and downloaded search
#    engines, some of which may not be redistributed. The referenced projects build into their usual outputs, incrementally.
$SkylineBinDir = Join-Path $skylineDir "bin\installer-build\$Configuration"
if (Test-Path $SkylineBinDir) { Remove-Item $SkylineBinDir -Recurse -Force }
Write-Host "==> dotnet build Skyline.csproj ($Configuration) into $SkylineBinDir" -ForegroundColor Cyan
$buildProps = @('-p:Platform=x64', '-p:IAgreeToVendorLicenses=true', "-p:SkylineOutDir=$SkylineBinDir")
if ($Official) { $buildProps += '-p:OfficialBuild=true' }
dotnet build (Join-Path $skylineDir 'Skyline.csproj') -c $Configuration @buildProps --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet build of Skyline.csproj failed." }

# The channel is whichever exe the build produced (MSBuildAssemblyName picks it).
$channelExe = @('Skyline-daily.exe', 'Skyline.exe') | Where-Object { Test-Path (Join-Path $SkylineBinDir $_) } | Select-Object -First 1
if (-not $channelExe) {
    throw "The build put neither Skyline-daily.exe nor Skyline.exe in $SkylineBinDir."
}
$appName = [System.IO.Path]::GetFileNameWithoutExtension($channelExe)
foreach ($required in @('SkylineCmd.exe', 'msconvert.exe', 'BlibBuild.exe')) {
    if (-not (Test-Path (Join-Path $SkylineBinDir $required))) {
        throw "$required is missing from $SkylineBinDir - the Skyline build is incomplete."
    }
}

# Version off the exe: FileVersion is the numeric YY.N.B.DDD that SkylineVersion.targets
# stamps, ProductVersion the informational one with the git hash and build kind.
$versionInfo = (Get-Item (Join-Path $SkylineBinDir $channelExe)).VersionInfo
$appVersion = $versionInfo.FileVersion.Trim()
$informationalVersion = $versionInfo.ProductVersion.Trim()
if ($appVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    throw "$channelExe has FileVersion '$appVersion', not the YY.N.B.DDD Skyline stamps; was it built from SkylineVersion.targets?"
}
Write-Host "==> $appName $appVersion ($informationalVersion) from $SkylineBinDir" -ForegroundColor Cyan
if ($Official -and $informationalVersion -match '\(.* build\)') {
    throw "$channelExe is stamped '$informationalVersion', not as a release build."
}

# Signs Skyline's own executables in a stage, so the zip and the installer made from it carry
# them signed: the application, SkylineCmd, its launcher in cmd\, and SkylineProcessRunner,
# which Windows names in a UAC prompt. The other executables we build (BlibBuild, msconvert, the method builders,
# ...) and our DLLs are not signed yet, to keep the signature count low, and third-party
# files (7za.exe, the .NET runtime, which Microsoft signed) are left as they came.
$signScript = Join-Path $repoRoot 'scripts\misc\Sign-WithKeyLocker.ps1'
function Sign-StageExecutables([string] $stageDir) {
    if (-not $sign) { return }
    Write-Host "`n==> sign Skyline's executables in $stageDir" -ForegroundColor Cyan
    $toSign = @($channelExe, 'SkylineCmd.exe', $cmdLauncher, 'SkylineProcessRunner.exe') | ForEach-Object {
        $path = Join-Path $stageDir $_
        if (-not (Test-Path $path)) { throw "expected $_ in $stageDir to sign it, but it is missing" }
        $path
    }
    & $signScript -Path $toSign -KeyAlias $SignKeyAlias -CertFile $SignCertFile
    if ($LASTEXITCODE -ne 0) { throw "Signing Skyline's executables failed (exit $LASTEXITCODE)" }
    # Report, not fail: what ships unsigned, so that a new executable is noticed.
    Get-ChildItem $stageDir -Recurse -File -Filter *.exe |
        Where-Object { (Get-AuthenticodeSignature -LiteralPath $_.FullName).Status -ne 'Valid' } |
        ForEach-Object { Write-Host "    unsigned executable: $($_.FullName.Substring($stageDir.Length + 1))" }
}

# 2. Stage a filtered copy. Everything Skyline builds next to itself ships - vendor
#    readers, BlibBuild, msconvert, Hardklor, the localized satellites - except:
#      <name>.xml       NuGet doc-comment file beside a <name>.dll / <name>.exe. Data XML
#                       with no such sibling (modifications.xml, which BlibBuild
#                       reads from its own directory) ships.
#      runtimes\<rid>   native packages' cross-platform copies; x64 Windows keeps win-x64 + win
#      <rid>\           a self-contained publish folder at the bin root (a stray
#                       `dotnet publish -r win-x64` of a referenced project, swept in by a
#                       Content glob); never part of a framework-dependent build
function Should-Skip([System.IO.FileInfo] $file, [string] $relName) {
    if ($relName -match '\.xml$') {
        $base = [System.IO.Path]::Combine($file.DirectoryName, [System.IO.Path]::GetFileNameWithoutExtension($file.Name))
        if ((Test-Path "$base.dll") -or (Test-Path "$base.exe")) { return $true }
    }
    if ($relName -match '^runtimes[\\/](?!win-x64[\\/]|win[\\/])') { return $true }
    if ($relName -match '^(win|linux|osx)-[^\\/]+[\\/]') { return $true }
    return $false
}

Write-Host "`n==> stage payload" -ForegroundColor Cyan
$binFiles = Get-ChildItem $SkylineBinDir -Recurse -File

# Tests and test harnesses never ship. Test projects build into their own output, and
# Stage-Tests.ps1 merges them with Skyline under bin\staging, so finding one here means
# a test project wrote into Skyline's output.
# Checked before copying, so such a build fails before a multi-GB copy. The names
# cover the harnesses and the test projects; the MSTest / test platform assemblies every
# test project brings along also catch a test project that is not in the list.
$testAssemblies = @('AutoQCTest', 'CommonTest', 'ExampleArgCollector', 'SharedBatchTest',
    'SkylineBatchTest', 'SkylineNightly', 'SkylineNightlyShim', 'SkylineTester', 'Test',
    'TestArgCollector', 'TestCommandLineInteractiveTool', 'TestConnected', 'TestData',
    'TestFunctional', 'TestHarness', 'TestInteractiveTool', 'TestPerf', 'TestRunner',
    'TestRunnerLib', 'TestTutorial', 'TestUtil')
$testPatterns = @('Microsoft.VisualStudio.TestPlatform.*', 'Microsoft.TestPlatform.*',
    'Microsoft.Testing.*', 'Microsoft.VisualStudio.CodeCoverage.*', 'testhost*')
$testFiles = $binFiles | Where-Object {
    $file = $_
    $file.Extension -in '.dll', '.exe' -and (
        $testAssemblies -contains ($file.BaseName -replace '\.resources$', '') -or
        ($testPatterns | Where-Object { $file.Name -like $_ }))
} | ForEach-Object { $_.FullName.Substring($SkylineBinDir.Length + 1) }
if ($testFiles) {
    throw "$SkylineBinDir contains test files, which must not ship. A test project built into the Skyline output:`n    $($testFiles -join "`n    ")"
}

if (Test-Path $stagingDir) { Remove-Item $stagingDir -Recurse -Force }
New-Item -ItemType Directory $stagingDir -Force | Out-Null
$copied = 0; $bytesCopied = 0L; $bytesSkipped = 0L
$binFiles | ForEach-Object {
    $rel = $_.FullName.Substring($SkylineBinDir.Length + 1)
    if (Should-Skip $_ $rel) { $bytesSkipped += $_.Length; return }
    $dest = Join-Path $stagingDir $rel
    $destDir = Split-Path -Parent $dest
    if (-not (Test-Path $destDir)) { New-Item -ItemType Directory $destDir -Force | Out-Null }
    Copy-Item $_.FullName $dest
    $copied++; $bytesCopied += $_.Length
}
# The document icons the file associations point at, from the Skyline project directory.
foreach ($ico in @('SkylineDoc.ico', 'SkylineData.ico', 'SkylineDocPointer.ico')) {
    Copy-Item (Join-Path $skylineDir $ico) $stagingDir
}
Write-Host "    $copied files ($([math]::Round($bytesCopied/1MB, 1)) MB), $([math]::Round($bytesSkipped/1MB, 1)) MB skipped"
foreach ($dataXml in @('modifications.xml')) {
    if (-not (Test-Path (Join-Path $stagingDir $dataXml))) { throw "$dataXml did not make it into the stage; BlibBuild needs it." }
}
if (Test-Path (Join-Path $stagingDir 'coreclr.dll')) {
    throw "The stage contains coreclr.dll: the build of Skyline was self-contained, not the framework-dependent build the installer expects."
}

# 3. Product name, install URL and update manifest. Skyline's app.config is where a
#    branch says what its build is called and where it is published, and the staged
#    config beside the exe carries those values to the installed Skyline, which reads
#    them: InstallUrl is a folder, and in it <ProductName>.json is the manifest and
#    <ProductName>-Setup-<version>.exe is that version's installer. An empty
#    ProductName means the channel. The manifest and the installer are named
#    from the same values, so the installed Skyline and the published files agree by
#    construction and nothing is renamed on upload.
Write-Host "`n==> product name and install URL (from the staged config)" -ForegroundColor Cyan
$configPath = Join-Path $stagingDir "$appName.dll.config"
[xml] $config = Get-Content $configPath
$settingsPath = '/configuration/applicationSettings/pwiz.Skyline.Properties.Settings/setting'
$urlNode = $config.SelectSingleNode("$settingsPath[@name='InstallUrl']/value")
$productNode = $config.SelectSingleNode("$settingsPath[@name='ProductName']/value")
if (-not $urlNode -or -not $productNode) {
    throw "InstallUrl and ProductName are not both in $configPath; the installed Skyline could not find its updates."
}
$productName = $productNode.InnerText
$installUrl = $urlNode.InnerText
if ($installUrl -notmatch '^https?://.+/$') {
    throw "InstallUrl '$installUrl' must be an http(s) folder URL ending in /."
}
if (-not $productName) { $productName = $appName }
if ($TestName) {
    # Written to the staged config, which both stages, both zips and both installers are made
    # from, so the installed test build is the one that reads them
    $productName = "$productName-$TestName"
    $installUrl += 'test/'
    $productNode.InnerText = $productName
    $urlNode.InnerText = $installUrl
    $config.Save($configPath)
    Write-Host "    test build: named and published apart from the release"
}
# Escaped as one path segment, the same as UpdateChecker and the download page do.
$manifestUrl = $installUrl + [uri]::EscapeDataString("$productName.json")
$installerUrl = $installUrl + [uri]::EscapeDataString("$productName-Setup-$appVersion.exe")
$lightInstallerUrl = $installUrl + [uri]::EscapeDataString("$productName-NoNetRuntime-Setup-$appVersion.exe")
$manifestPath = Join-Path $OutputDir "$productName.json"
if (-not (Test-Path $OutputDir)) { New-Item -ItemType Directory $OutputDir -Force | Out-Null }
Set-Content -Path $manifestPath -Value (@{ version = $appVersion } | ConvertTo-Json)
# The command line's name on the PATH: the product name without its punctuation, each part
# capitalized, then Cmd. SkylineCmd for Skyline, SkylineDailyCmd for Skyline-daily (as
# SkylineRunner and SkylineDailyRunner are named), and a name of its own for any other
# product, so that every product installed side by side can be on the PATH at once.
$cmdLauncherName = (($productName -split '[^A-Za-z0-9]+' | Where-Object { $_ } |
    ForEach-Object { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) }) -join '') + 'Cmd'
$cmdLauncher = "cmd\$cmdLauncherName.exe"
Write-Host "    product  $productName"
Write-Host "    command  $cmdLauncherName"
Write-Host "    folder   $installUrl"
Write-Host "    manifest $manifestPath"

# 4. Private-runtime stage: the stage plus the .NET runtime in a dotnet\ folder beside
#    Skyline, with every .NET executable written again to look there
#    (scripts\installer\common\PrivateDotNetRuntime.ps1, shared with the ProteoWizard
#    installer, which also pins the runtime version). Made before anything is signed,
#    because writing an executable again drops its signature.
. (Join-Path $pwizSharpInstaller 'common\PrivateDotNetRuntime.ps1')
Write-Host "`n==> private-runtime stage (.NET $PrivateDotNetRuntimeVersion)" -ForegroundColor Cyan
$privateStageDir = Join-Path $OutputDir 'stage-privateruntime'
if (Test-Path $privateStageDir) { Remove-Item $privateStageDir -Recurse -Force }
Copy-Item $stagingDir $privateStageDir -Recurse
$rewritten = Add-PrivateDotNetRuntime -StageDir $privateStageDir -CacheDir $cacheDir -SdkProjectDir $skylineDir
Write-Host "    runtime in $privateStageDir\$PrivateDotNetRuntimeFolder; looking there: $($rewritten -join ', ')"
# One left as built would still look for a machine-wide runtime, and only its user would
# find out.
$mustLookThere = @($channelExe, 'SkylineCmd.exe', 'SkylineProcessRunner.exe', 'msconvert.exe', 'BlibBuild.exe', 'BlibFilter.exe')
$notRewritten = $mustLookThere | Where-Object { $_ -notin $rewritten }
if ($notRewritten) {
    throw "Not pointed at the private runtime: $($notRewritten -join ', '). Each needs its .dll and .runtimeconfig.json beside it in the stage."
}
# A rewritten executable that still found the machine-wide runtime would fail only on a
# machine without one, so SkylineCmd must run and the host's own trace must say it used
# the private one.
Assert-PrivateDotNetRuntimeUsed -Exe (Join-Path $privateStageDir 'SkylineCmd.exe') -Arguments '--version' `
    -ExpectedOutput $appVersion -TraceFile (Join-Path $OutputDir 'privateruntime-hosttrace.txt')

# The command line for the PATH, in a folder of its own in each stage: the same SkylineCmd,
# started by an executable that is alone in its folder and named for the product. Each must
# run from where it is, the private stage's on the private runtime.
Write-Host "`n==> command line launcher ($cmdLauncher)" -ForegroundColor Cyan
foreach ($stage in @($stagingDir, $privateStageDir)) {
    Add-DotNetLauncher -StageDir $stage -CacheDir $cacheDir -SdkProjectDir $skylineDir `
        -AppAssembly 'SkylineCmd.dll' -Launcher $cmdLauncher
}
$launcherOutput = & (Join-Path $stagingDir $cmdLauncher) --version 2>&1 | Out-String
if ($LASTEXITCODE -ne 0 -or -not $launcherOutput.Contains($appVersion)) {
    throw "$cmdLauncher --version did not report $appVersion (exit $LASTEXITCODE): $launcherOutput"
}
Assert-PrivateDotNetRuntimeUsed -Exe (Join-Path $privateStageDir $cmdLauncher) -Arguments '--version' `
    -ExpectedOutput $appVersion -TraceFile (Join-Path $OutputDir 'privateruntime-hosttrace.txt')

# The private stage was copied from the plain one before either was signed, because writing
# an executable again from the template drops its signature. Both are complete now.
Sign-StageExecutables $privateStageDir
Sign-StageExecutables $stagingDir

# 5. Portable zips: the tree the installer puts in {app}, under one top-level folder
#    named for the product, the version and the platform, to extract and run <channel>.exe without installing (what the ClickOnce
#    "unplugged" zip offered), one with the private runtime and one that needs the
#    .NET 10 Desktop Runtime installed. No shortcuts, file associations or InstallDir
#    record, and Skyline's update check stays off outside a registered install folder.
Write-Host "`n==> portable zips" -ForegroundColor Cyan
function New-PortableZip([string] $stageDir, [string] $zipPath, [string] $folderName) {
    if (Test-Path $zipPath) { Remove-Item $zipPath }
    $zip = [System.IO.Compression.ZipFile]::Open($zipPath, 'Create')
    try {
        Get-ChildItem $stageDir -Recurse -File | ForEach-Object {
            $entry = "$folderName/" + $_.FullName.Substring($stageDir.Length + 1).Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $entry, 'Optimal') | Out-Null
        }
    }
    finally { $zip.Dispose() }
    Write-Host "    $zipPath"
}
# The download page links to all four files by these names.
$zipPath      = Join-Path $OutputDir "$productName-$appVersion.zip"
$lightZipPath = Join-Path $OutputDir "$productName-NoNetRuntime-$appVersion.zip"
New-PortableZip $privateStageDir $zipPath "$productName-$appVersion-win-x64"
New-PortableZip $stagingDir $lightZipPath "$productName-NoNetRuntime-$appVersion-win-x64"
# The download page works out the product from its own name and the version from the
# manifest beside it, so the same file serves every product and version unedited.
$downloadPagePath = Join-Path $OutputDir "$productName.html"
Copy-Item (Join-Path $installerDir 'DownloadPage.html') $downloadPagePath
Write-Host "    $downloadPagePath"

# 6. ISCC, bootstrapped by the shared Ensure-InnoSetup.ps1 when the machine lacks it.
$ensure = Join-Path $pwizSharpInstaller 'Ensure-InnoSetup.ps1'
$iscc = & pwsh -NoProfile -File $ensure -PassThru | Select-Object -Last 1
if ($LASTEXITCODE -ne 0 -or -not $iscc -or -not (Test-Path $iscc)) {
    throw "Inno Setup (ISCC.exe) is not available; cannot build the installer."
}

$iss = Join-Path $installerDir 'Setup.iss'
# Inno runs the sign tool on the uninstaller and on the Setup.exe. Its command line cannot
# carry double quotes, so they are written as Inno's $q, and $f is the file to sign.
$signIsccArgs = @()
if ($sign) {
    function Quote-ForIscc([string] $text) { '$q' + $text.Replace('$', '$$') + '$q' }
    $signCommand = "pwsh.exe -NoProfile -ExecutionPolicy Bypass -File $(Quote-ForIscc $signScript)" +
        " -KeyAlias $(Quote-ForIscc $SignKeyAlias) -CertFile $(Quote-ForIscc $SignCertFile) -Path `$f"
    $signIsccArgs = @('/DSignSetup', "/Sskylinesign=$signCommand")
}
function Invoke-Iscc {
    param(
        [string] $OutputBaseFilename,
        [string] $StageDir,
        [string[]] $ExtraDefines = @()
    )
    Write-Host "`n==> ISCC compile: $OutputBaseFilename" -ForegroundColor Cyan
    # Quiet, except when signing: /Q would hide the sign tool's output, which says why a
    # signing failed.
    $isccArgs = @()
    if (-not $sign) { $isccArgs += '/Q' }
    $isccArgs += @(
        "/DSkylineAppName=$appName",
        "/DProductName=$productName",
        "/DCmdLauncherName=$cmdLauncherName",
        "/DMyAppVersion=$appVersion",
        "/DMyAppInformationalVersion=$informationalVersion",
        "/DStagingDir=$StageDir",
        "/DOutputDir=$OutputDir",
        "/DOutputBaseFilename=$OutputBaseFilename"
    ) + $ExtraDefines + $signIsccArgs
    $isccArgs += $iss
    & $iscc @isccArgs
    if ($LASTEXITCODE -ne 0) { throw "ISCC compile failed for $OutputBaseFilename (exit $LASTEXITCODE)" }
}

# Named as UpdateChecker asks for them: an installation running on its private runtime
# downloads the first, one running on the machine's runtime the NoNetRuntime one.
$setupName      = "$productName-Setup-$appVersion"
$lightSetupName = "$productName-NoNetRuntime-Setup-$appVersion"
Invoke-Iscc -OutputBaseFilename $setupName -StageDir $privateStageDir
Invoke-Iscc -OutputBaseFilename $lightSetupName -StageDir $stagingDir -ExtraDefines @('/DNoNetRuntime')

# The SkylineCmd package of the Linux build of this commit, released with the installers.
# The build is named for its channel, never for a test: a test build renames the file, and
# the folder inside it keeps the channel's name.
if ($LinuxPackageDir) {
    $linuxSuffix = "-$appVersion-linux-x64"
    $linuxFound = @(Get-ChildItem -LiteralPath $LinuxPackageDir -Filter '*-linux-x64.zip' -File -ErrorAction SilentlyContinue)
    $linuxExpected = "$appName$linuxSuffix.zip"
    if ($linuxFound.Count -ne 1 -or $linuxFound[0].Name -ne $linuxExpected) {
        throw "Expected $linuxExpected alone in $LinuxPackageDir, found: $(($linuxFound | ForEach-Object Name) -join ', ')"
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $linuxZip = [System.IO.Compression.ZipFile]::OpenRead($linuxFound[0].FullName)
    try {
        # Unix permissions are the high 16 bits; 0x49 is execute for anyone
        foreach ($program in 'SkylineCmd', 'BlibBuild', 'BlibFilter') {
            $entry = $linuxZip.GetEntry("$appName$linuxSuffix/$program")
            if (-not $entry -or (($entry.ExternalAttributes -shr 16) -band 0x49) -eq 0) {
                throw "$linuxExpected has no executable ${program}: it was not built on Linux"
            }
        }
        $windowsFiles = @($linuxZip.Entries | Where-Object { $_.Name -in 'timsdata.dll', 'MassLynxRaw.dll', 'baf2sql_c.dll' -or $_.Name -like '*.exe' })
        if ($windowsFiles) { throw "$linuxExpected carries Windows files: $(($windowsFiles | ForEach-Object Name) -join ', ')" }
        if (-not ($linuxZip.Entries | Where-Object { $_.Name -eq 'libtimsdata.so' })) {
            throw "$linuxExpected has no Linux vendor libraries (libtimsdata.so is missing)"
        }
    }
    finally { $linuxZip.Dispose() }
    Copy-Item -LiteralPath $linuxFound[0].FullName -Destination (Join-Path $OutputDir "$productName$linuxSuffix.zip") -Force
    Write-Host "==> $productName$linuxSuffix.zip from $LinuxPackageDir" -ForegroundColor Cyan
}

# 7. Record what was built, and report.
#    Only a product named in letters, digits and hyphens can be released on TeamCity; a
#    private build under any other name is still built, without the record.
if ($productName -match '^[A-Za-z0-9-]+$') {
    if (-not $Commit) { $Commit = (git -C $repoRoot rev-parse HEAD).Trim() }
    & (Join-Path $repoRoot 'scripts\misc\Publish-InstallerRelease.ps1') -Mode Describe -Product $productName -Version $appVersion `
        -InstallerDir $OutputDir -InstallUrl $installUrl -Commit $Commit
    if ($LASTEXITCODE -ne 0) { throw "Recording the build in release-info.json failed (exit $LASTEXITCODE)" }
}
else { Write-Host "No release-info.json: '$productName' is not a name the TeamCity release takes (letters, digits, hyphens)." -ForegroundColor Yellow }
Write-Host ""
foreach ($base in @($setupName, $lightSetupName)) {
    $setupPath = Join-Path $OutputDir "$base.exe"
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
foreach ($path in @($zipPath, $lightZipPath)) {
    Write-Host "Zip:     $path" -ForegroundColor Green
    Write-Host "Size:    $([math]::Round((Get-Item $path).Length / 1MB, 1)) MB"
    Write-Host "SHA-256: $((Get-FileHash -Path $path -Algorithm SHA256).Hash)"
    Write-Host ""
}
Write-Host "Update manifest: $manifestPath" -ForegroundColor Green
Write-Host "To publish this version, upload:"
Write-Host "    $manifestPath"
Write-Host "        as $manifestUrl"
Write-Host "    $(Join-Path $OutputDir "$setupName.exe")"
Write-Host "        as $installerUrl"
Write-Host "    $(Join-Path $OutputDir "$lightSetupName.exe")"
Write-Host "        as $lightInstallerUrl"
Write-Host "and, for the download page, which links to both installers and both zips:"
Write-Host "    $zipPath"
Write-Host "    $lightZipPath"
Write-Host "    $downloadPagePath"
Write-Host "beside them."

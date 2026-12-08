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
     rewritten to look for the runtime there.
  5. Zip each stage, the installed tree under a <ProductName> folder, for running
     Skyline without installing it: <ProductName>-<version>.zip with the private
     runtime, <ProductName>-NoNetRuntime-<version>.zip without. Copy
     DownloadPage.html beside them as <ProductName>.html.
  6. Compile Setup.iss twice: <ProductName>-Setup-<version>.exe from the
     private-runtime stage, which needs no runtime on the machine and so never
     needs administrator rights, and <ProductName>-NoNetRuntime-Setup-<version>.exe,
     which only checks that the .NET 10 Desktop Runtime is installed.
  7. Report, including the two URLs to upload the manifest and the installer to.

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

.PARAMETER SignKeyAlias
The KeyLocker key alias to sign with; given together with -SignCertFile. Skyline's own
executables are then signed in both stages, before the zips and the installers are made
from them, and Inno signs each uninstaller and Setup.exe as it compiles, all through
scripts\misc\Sign-WithKeyLocker.ps1. Each file signed uses one KeyLocker signature: ten
for a release (three executables in each stage, two uninstallers, two installers).
Unsigned when omitted.

.PARAMETER SignCertFile
The public certificate (.crt) of that key.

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
    [string] $SignKeyAlias,
    [string] $SignCertFile
)
$ErrorActionPreference = 'Stop'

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
# them signed: the application, SkylineCmd, and SkylineProcessRunner, which Windows names in
# a UAC prompt. The other executables we build (BlibBuild, msconvert, the method builders,
# ...) and our DLLs are not signed yet, to keep the signature count low, and third-party
# files (7za.exe, the .NET runtime, which Microsoft signed) are left as they came.
$signScript = Join-Path $repoRoot 'scripts\misc\Sign-WithKeyLocker.ps1'
function Sign-StageExecutables([string] $stageDir) {
    if (-not $sign) { return }
    Write-Host "`n==> sign Skyline's executables in $stageDir" -ForegroundColor Cyan
    $toSign = @($channelExe, 'SkylineCmd.exe', 'SkylineProcessRunner.exe') | ForEach-Object {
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
    'TestFunctional', 'TestHarness', 'TestInteractiveTool', 'TestPerf', 'TestPortable', 'TestRunner',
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
# Escaped as one path segment, the same as UpdateChecker and the download page do.
$manifestUrl = $installUrl + [uri]::EscapeDataString("$productName.json")
$installerUrl = $installUrl + [uri]::EscapeDataString("$productName-Setup-$appVersion.exe")
$lightInstallerUrl = $installUrl + [uri]::EscapeDataString("$productName-NoNetRuntime-Setup-$appVersion.exe")
$manifestPath = Join-Path $OutputDir "$productName.json"
if (-not (Test-Path $OutputDir)) { New-Item -ItemType Directory $OutputDir -Force | Out-Null }
Set-Content -Path $manifestPath -Value (@{ version = $appVersion } | ConvertTo-Json)
Write-Host "    product  $productName"
Write-Host "    folder   $installUrl"
Write-Host "    manifest $manifestPath"

# 4. Private-runtime stage: the stage plus the .NET runtime in a dotnet\ folder beside
#    Skyline. The runtime is pinned, taken from Microsoft's zips (versions and SHA-512 from
#    https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json), never
#    from the build machine; a .NET security release is a reason to raise it and release.
#    The desktop runtime zip holds only Microsoft.WindowsDesktop.App; the base runtime zip
#    adds Microsoft.NETCore.App, host\fxr and dotnet.exe. The apphost pack supplies the
#    template the executables are rewritten from.
$privateRuntimeVersion = '10.0.15'
$privateRuntimeZips = @(
    @{ Url = "https://builds.dotnet.microsoft.com/dotnet/Runtime/$privateRuntimeVersion/dotnet-runtime-$privateRuntimeVersion-win-x64.zip"
       Sha512 = '06f0bedd59ae4ac722ada805a6d6bbf605bcdc790c71f59b7003878072902b5cde5dec8c40c0baa81192660d4748e9d79afdbdcb0c0ea9d6b821d0a044c4c6dd' },
    @{ Url = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/$privateRuntimeVersion/windowsdesktop-runtime-$privateRuntimeVersion-win-x64.zip"
       Sha512 = 'd82ee2e70f0c1ee7af3a908a944541993782aa80a3fd2b2e02a3fdf27edc81c0ad946f14a3fe34bae295f1b7a23f5d35a466239726e4457bb200de0344e077c4' }
)
$appHostPackZip = @{
    Url = "https://builds.dotnet.microsoft.com/dotnet/Runtime/$privateRuntimeVersion/dotnet-apphost-pack-$privateRuntimeVersion-win-x64.zip"
    Sha512 = '115446f6378dbfd97ab104555addcc9d7f1e0ecee00287612ef2dd38d6f57bbe192eca44ae2c6b894da4c26ec2379e9ef37a080a2a0e15fca68bd15c44d35059'
}

function Get-VerifiedDownload([hashtable] $download) {
    if (-not (Test-Path $cacheDir)) { New-Item -ItemType Directory $cacheDir -Force | Out-Null }
    $path = Join-Path $cacheDir ([uri] $download.Url).Segments[-1]
    if (-not (Test-Path $path)) {
        Write-Host "    downloading $($download.Url)"
        Invoke-WebRequest -Uri $download.Url -OutFile $path
    }
    $actual = (Get-FileHash -Path $path -Algorithm SHA512).Hash
    if ($actual -ne $download.Sha512) {
        throw "$path has SHA-512 $actual, not the pinned $($download.Sha512). Delete it to download it again."
    }
    return $path
}

# The subsystem field of the PE optional header: 2 is a Windows GUI program, 3 a console one.
function Test-WindowsGuiExe([string] $path) {
    $bytes = [System.IO.File]::ReadAllBytes($path)
    $peOffset = [BitConverter]::ToInt32($bytes, 0x3C)
    return [BitConverter]::ToUInt16($bytes, $peOffset + 0x5C) -eq 2
}

Write-Host "`n==> private-runtime stage (.NET $privateRuntimeVersion)" -ForegroundColor Cyan
Add-Type -AssemblyName System.IO.Compression.FileSystem
$privateStageDir = Join-Path $OutputDir 'stage-privateruntime'
if (Test-Path $privateStageDir) { Remove-Item $privateStageDir -Recurse -Force }
Copy-Item $stagingDir $privateStageDir -Recurse
$privateRuntimeDir = Join-Path $privateStageDir 'dotnet'
foreach ($download in $privateRuntimeZips) {
    [System.IO.Compression.ZipFile]::ExtractToDirectory((Get-VerifiedDownload $download), $privateRuntimeDir, $true)
}
$appHostTemplate = Join-Path $cacheDir "apphost-$privateRuntimeVersion.exe"
if (-not (Test-Path $appHostTemplate)) {
    $packZip = [System.IO.Compression.ZipFile]::OpenRead((Get-VerifiedDownload $appHostPackZip))
    try {
        $entry = $packZip.GetEntry("packs/Microsoft.NETCore.App.Host.win-x64/$privateRuntimeVersion/runtimes/win-x64/native/apphost.exe")
        if (-not $entry) { throw "The apphost pack has no apphost.exe for $privateRuntimeVersion." }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $appHostTemplate)
    }
    finally { $packZip.Dispose() }
}

# A built executable looks for a machine-wide runtime. The SDK writes one that looks in a
# folder relative to itself (AppHostDotNetSearch=AppRelative) only when publishing, so each
# framework-dependent executable is written again here from the template with HostWriter,
# the SDK's own apphost writer, taken from the SDK that built Skyline. It copies the icon
# and version resources from the executable's .dll, as the build did.
Push-Location $skylineDir
try { $sdkVersion = (dotnet --version).Trim() } finally { Pop-Location }
$sdkRoot = (dotnet --list-sdks | Where-Object { $_ -like "$sdkVersion *" } | Select-Object -First 1) -replace '^\S+ \[(.*)\]$', '$1'
$hostModelPath = Join-Path $sdkRoot "$sdkVersion\Microsoft.NET.HostModel.dll"
if (-not (Test-Path $hostModelPath)) { throw "Microsoft.NET.HostModel.dll is not in the .NET SDK $sdkVersion at $sdkRoot." }
$hostModel = [System.Reflection.Assembly]::LoadFrom($hostModelPath)
$hostWriter = $hostModel.GetType('Microsoft.NET.HostModel.AppHost.HostWriter', $true)
$searchOptionsType = $hostModel.GetType('Microsoft.NET.HostModel.AppHost.HostWriter+DotNetSearchOptions', $true)

$restamped = @()
Get-ChildItem $privateStageDir -Recurse -Filter '*.runtimeconfig.json' |
    Where-Object { -not $_.FullName.StartsWith($privateRuntimeDir + '\', [StringComparison]::OrdinalIgnoreCase) } |
    ForEach-Object {
        $baseName = $_.Name -replace '\.runtimeconfig\.json$', ''
        $exe = Join-Path $_.DirectoryName "$baseName.exe"
        $dll = Join-Path $_.DirectoryName "$baseName.dll"
        if (-not (Test-Path $exe) -or -not (Test-Path $dll)) { return }
        $runtimeOptions = (Get-Content $_.FullName -Raw | ConvertFrom-Json).runtimeOptions
        if (-not $runtimeOptions.framework -and -not $runtimeOptions.frameworks) { return }
        $searchOptions = [Activator]::CreateInstance($searchOptionsType)
        $searchOptions.Location = 'AppRelative'
        $searchOptions.AppRelativeDotNet = [System.IO.Path]::GetRelativePath($_.DirectoryName, $privateRuntimeDir)
        $isGui = Test-WindowsGuiExe $exe
        # appHostSourceFilePath, appHostDestinationFilePath, appBinaryFilePath,
        # windowsGraphicalUserInterface, assemblyToCopyResourcesFrom, enableMacOSCodeSign,
        # disableCetCompat, dotNetSearchOptions
        # Cast, because reflection takes no PowerShell-wrapped (PSObject) strings.
        $hostWriter.GetMethod('CreateAppHost').Invoke($null, [object[]] @(
            [string] $appHostTemplate, [string] $exe, [string] "$baseName.dll", [bool] $isGui,
            [string] $dll, $false, $false, $searchOptions)) | Out-Null
        $restamped += $exe.Substring($privateStageDir.Length + 1)
    }
if ($restamped.Count -eq 0) { throw "No .NET executable was found in $privateStageDir to point at the private runtime." }
Write-Host "    runtime in $privateRuntimeDir; looking there: $($restamped -join ', ')"

# A rewritten executable that still found the machine-wide runtime would fail only on a
# machine without one, so the host's own trace must say it used the private one.
$traceFile = Join-Path $OutputDir 'privateruntime-hosttrace.txt'
if (Test-Path $traceFile) { Remove-Item $traceFile }
$env:COREHOST_TRACE = '1'
$env:COREHOST_TRACEFILE = $traceFile
try { $traceOutput = & (Join-Path $privateStageDir 'SkylineCmd.exe') --version 2>&1 | Out-String }
finally { Remove-Item Env:COREHOST_TRACE, Env:COREHOST_TRACEFILE }
if ($LASTEXITCODE -ne 0) { throw "SkylineCmd --version in $privateStageDir exited with ${LASTEXITCODE}: $traceOutput" }
if (-not (Select-String -Path $traceFile -Pattern 'app-relative location' -SimpleMatch -Quiet)) {
    throw "SkylineCmd in $privateStageDir did not use its private runtime; see $traceFile."
}
Remove-Item $traceFile

# The private stage was copied from the plain one before either was signed, because writing
# an executable again from the template drops its signature. Both are complete now.
Sign-StageExecutables $privateStageDir
Sign-StageExecutables $stagingDir

# 5. Portable zips: the tree the installer puts in {app}, under a top-level <product>\
#    folder, to extract and run <channel>.exe without installing (what the ClickOnce
#    "unplugged" zip offered), one with the private runtime and one that needs the
#    .NET 10 Desktop Runtime installed. No shortcuts, file associations or InstallDir
#    record, and Skyline's update check stays off outside a registered install folder.
Write-Host "`n==> portable zips" -ForegroundColor Cyan
function New-PortableZip([string] $stageDir, [string] $zipPath) {
    if (Test-Path $zipPath) { Remove-Item $zipPath }
    $zip = [System.IO.Compression.ZipFile]::Open($zipPath, 'Create')
    try {
        Get-ChildItem $stageDir -Recurse -File | ForEach-Object {
            $entry = "$productName/" + $_.FullName.Substring($stageDir.Length + 1).Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $entry, 'Optimal') | Out-Null
        }
    }
    finally { $zip.Dispose() }
    Write-Host "    $zipPath"
}
# The download page links to all four files by these names.
$zipPath      = Join-Path $OutputDir "$productName-$appVersion.zip"
$lightZipPath = Join-Path $OutputDir "$productName-NoNetRuntime-$appVersion.zip"
New-PortableZip $privateStageDir $zipPath
New-PortableZip $stagingDir $lightZipPath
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

# 7. Report.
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

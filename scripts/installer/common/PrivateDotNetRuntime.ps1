<#
.SYNOPSIS
Functions that give an installer stage its own copy of the .NET runtime. Dot-source this file.

.DESCRIPTION
A framework-dependent application looks for a machine-wide .NET runtime, which Windows does
not include. Installing one takes Microsoft's runtime installer: per-machine, so it needs
administrator rights, and slow, with nothing to show while it runs. A stage prepared here
carries the runtime as plain files in a dotnet\ folder beside the application, and its
executables look there, so the installer made from it only copies files: no administrator
rights, nothing to wait for, and nothing already on the machine is needed or changed.

The Skyline installer does the same (pwiz_tools\Skyline\Executables\Installer\build.ps1).

    . (Join-Path $PSScriptRoot 'common\PrivateDotNetRuntime.ps1')
    Add-PrivateDotNetRuntime -StageDir $stage -CacheDir $cache -SdkProjectDir $repoRoot
    Assert-PrivateDotNetRuntimeUsed -Exe (Join-Path $stage 'msconvert.exe') -Arguments '--help' `
        -TraceFile (Join-Path $outDir 'privateruntime-hosttrace.txt')
#>

# The runtime is pinned and taken from Microsoft's zips (versions and SHA-512 from
# https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json), never from
# the build machine, so every build of a commit ships the same runtime. A .NET security
# release is a reason to raise it and release. The desktop runtime zip holds only
# Microsoft.WindowsDesktop.App; the base runtime zip adds Microsoft.NETCore.App, host\fxr and
# dotnet.exe. The apphost pack supplies the template the executables are written from.
$PrivateDotNetRuntimeVersion = '10.0.15'
$PrivateDotNetRuntimeZips = @(
    @{ Url = "https://builds.dotnet.microsoft.com/dotnet/Runtime/$PrivateDotNetRuntimeVersion/dotnet-runtime-$PrivateDotNetRuntimeVersion-win-x64.zip"
       Sha512 = '06f0bedd59ae4ac722ada805a6d6bbf605bcdc790c71f59b7003878072902b5cde5dec8c40c0baa81192660d4748e9d79afdbdcb0c0ea9d6b821d0a044c4c6dd' },
    @{ Url = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/$PrivateDotNetRuntimeVersion/windowsdesktop-runtime-$PrivateDotNetRuntimeVersion-win-x64.zip"
       Sha512 = 'd82ee2e70f0c1ee7af3a908a944541993782aa80a3fd2b2e02a3fdf27edc81c0ad946f14a3fe34bae295f1b7a23f5d35a466239726e4457bb200de0344e077c4' }
)
$PrivateDotNetAppHostPackZip = @{
    Url = "https://builds.dotnet.microsoft.com/dotnet/Runtime/$PrivateDotNetRuntimeVersion/dotnet-apphost-pack-$PrivateDotNetRuntimeVersion-win-x64.zip"
    Sha512 = '115446f6378dbfd97ab104555addcc9d7f1e0ecee00287612ef2dd38d6f57bbe192eca44ae2c6b894da4c26ec2379e9ef37a080a2a0e15fca68bd15c44d35059'
}

# The folder, beside the application, that the executables look in.
$PrivateDotNetRuntimeFolder = 'dotnet'

function Get-VerifiedDotNetDownload([hashtable] $Download, [string] $CacheDir) {
    if (-not (Test-Path $CacheDir)) { New-Item -ItemType Directory $CacheDir -Force | Out-Null }
    $path = Join-Path $CacheDir ([uri] $Download.Url).Segments[-1]
    if (-not (Test-Path $path)) {
        Write-Host "    downloading $($Download.Url)"
        Invoke-WebRequest -Uri $Download.Url -OutFile $path
    }
    $actual = (Get-FileHash -Path $path -Algorithm SHA512).Hash
    if ($actual -ne $Download.Sha512) {
        throw "$path has SHA-512 $actual, not the pinned $($Download.Sha512). Delete it to download it again."
    }
    return $path
}

# The subsystem field of the PE optional header: 2 is a Windows GUI program, 3 a console one.
function Test-WindowsGuiExe([string] $Path) {
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    $peOffset = [BitConverter]::ToInt32($bytes, 0x3C)
    return [BitConverter]::ToUInt16($bytes, $peOffset + 0x5C) -eq 2
}

<#
.SYNOPSIS
Puts the pinned .NET runtime in <StageDir>\dotnet and makes every framework-dependent
executable in the stage look for its runtime there. Returns the executables it rewrote,
relative to the stage. Call it before signing: a rewritten executable is a new file.

.PARAMETER SdkProjectDir
A folder under the repository's global.json, so that the .NET SDK asked for the apphost
writer is the one that built the stage.
#>
function Add-PrivateDotNetRuntime {
    param(
        [Parameter(Mandatory = $true)] [string] $StageDir,
        [Parameter(Mandatory = $true)] [string] $CacheDir,
        [Parameter(Mandatory = $true)] [string] $SdkProjectDir
    )
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $runtimeDir = Join-Path $StageDir $PrivateDotNetRuntimeFolder
    if (Test-Path $runtimeDir) { Remove-Item $runtimeDir -Recurse -Force }
    foreach ($download in $PrivateDotNetRuntimeZips) {
        [System.IO.Compression.ZipFile]::ExtractToDirectory((Get-VerifiedDotNetDownload $download $CacheDir), $runtimeDir, $true)
    }
    $appHostTemplate = Join-Path $CacheDir "apphost-$PrivateDotNetRuntimeVersion.exe"
    if (-not (Test-Path $appHostTemplate)) {
        $packZip = [System.IO.Compression.ZipFile]::OpenRead((Get-VerifiedDotNetDownload $PrivateDotNetAppHostPackZip $CacheDir))
        try {
            $entry = $packZip.GetEntry("packs/Microsoft.NETCore.App.Host.win-x64/$PrivateDotNetRuntimeVersion/runtimes/win-x64/native/apphost.exe")
            if (-not $entry) { throw "The apphost pack has no apphost.exe for $PrivateDotNetRuntimeVersion." }
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $appHostTemplate)
        }
        finally { $packZip.Dispose() }
    }

    # A built executable looks for a machine-wide runtime. The SDK writes one that looks in a
    # folder relative to itself (AppHostDotNetSearch=AppRelative) only when publishing, so each
    # framework-dependent executable is written again here from the template with HostWriter,
    # the SDK's own apphost writer. It copies the icon and version resources from the
    # executable's .dll, as the build did.
    Push-Location $SdkProjectDir
    try { $sdkVersion = (dotnet --version).Trim() } finally { Pop-Location }
    $sdkRoot = (dotnet --list-sdks | Where-Object { $_ -like "$sdkVersion *" } | Select-Object -First 1) -replace '^\S+ \[(.*)\]$', '$1'
    $hostModelPath = Join-Path $sdkRoot "$sdkVersion\Microsoft.NET.HostModel.dll"
    if (-not (Test-Path $hostModelPath)) { throw "Microsoft.NET.HostModel.dll is not in the .NET SDK $sdkVersion at $sdkRoot." }
    $hostModel = [System.Reflection.Assembly]::LoadFrom($hostModelPath)
    $hostWriter = $hostModel.GetType('Microsoft.NET.HostModel.AppHost.HostWriter', $true)
    $searchOptionsType = $hostModel.GetType('Microsoft.NET.HostModel.AppHost.HostWriter+DotNetSearchOptions', $true)

    $rewritten = @()
    Get-ChildItem $StageDir -Recurse -Filter '*.runtimeconfig.json' |
        Where-Object { -not $_.FullName.StartsWith($runtimeDir + '\', [StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object {
            $baseName = $_.Name -replace '\.runtimeconfig\.json$', ''
            $exe = Join-Path $_.DirectoryName "$baseName.exe"
            $dll = Join-Path $_.DirectoryName "$baseName.dll"
            if (-not (Test-Path $exe) -or -not (Test-Path $dll)) { return }
            $runtimeOptions = (Get-Content $_.FullName -Raw | ConvertFrom-Json).runtimeOptions
            if (-not $runtimeOptions.framework -and -not $runtimeOptions.frameworks) { return }
            $searchOptions = [Activator]::CreateInstance($searchOptionsType)
            $searchOptions.Location = 'AppRelative'
            $searchOptions.AppRelativeDotNet = [System.IO.Path]::GetRelativePath($_.DirectoryName, $runtimeDir)
            $isGui = Test-WindowsGuiExe $exe
            # appHostSourceFilePath, appHostDestinationFilePath, appBinaryFilePath,
            # windowsGraphicalUserInterface, assemblyToCopyResourcesFrom, enableMacOSCodeSign,
            # disableCetCompat, dotNetSearchOptions
            # Cast, because reflection takes no PowerShell-wrapped (PSObject) strings.
            $hostWriter.GetMethod('CreateAppHost').Invoke($null, [object[]] @(
                [string] $appHostTemplate, [string] $exe, [string] "$baseName.dll", [bool] $isGui,
                [string] $dll, $false, $false, $searchOptions)) | Out-Null
            $rewritten += $exe.Substring($StageDir.Length + 1)
        }
    if ($rewritten.Count -eq 0) { throw "No .NET executable was found in $StageDir to point at the private runtime." }
    return $rewritten
}

<#
.SYNOPSIS
Runs an executable from a private-runtime stage and throws unless the .NET host's own trace
says it used the runtime beside it. A rewritten executable that still found a machine-wide
runtime would fail only on a machine without one, which a build machine never is.
#>
function Assert-PrivateDotNetRuntimeUsed {
    param(
        [Parameter(Mandatory = $true)] [string] $Exe,
        [string[]] $Arguments = @(),
        [Parameter(Mandatory = $true)] [string] $TraceFile
    )
    if (Test-Path $TraceFile) { Remove-Item $TraceFile }
    $env:COREHOST_TRACE = '1'
    $env:COREHOST_TRACEFILE = $TraceFile
    try { & $Exe @Arguments 2>&1 | Out-Null }
    finally { Remove-Item Env:COREHOST_TRACE, Env:COREHOST_TRACEFILE }
    if (-not (Test-Path $TraceFile) -or
        -not (Select-String -Path $TraceFile -Pattern 'app-relative location' -SimpleMatch -Quiet)) {
        throw "$Exe did not use its private runtime; see $TraceFile."
    }
    Remove-Item $TraceFile
}

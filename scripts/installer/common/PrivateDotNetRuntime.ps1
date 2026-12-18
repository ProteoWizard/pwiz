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

The executables are written once, to look in that folder first and for a machine-wide
runtime when it is absent, so one signed copy of them serves both the installer that
carries the runtime and the one that does not. The folder is the only difference:

    . (Join-Path $PSScriptRoot 'common\PrivateDotNetRuntime.ps1')
    $rewritten = Update-PrivateDotNetRuntimeAppHosts -StageDir $stage -CacheDir $cache -SdkProjectDir $repoRoot
    # ... sign $stage ...
    Copy-Item $stage $privateStage -Recurse
    Add-PrivateDotNetRuntime -StageDir $privateStage -CacheDir $cache
    Assert-PrivateDotNetRuntimeUsed -Exe (Join-Path $privateStage 'msconvert.exe') -Arguments '--help' `
        -ExpectedOutput 'Usage: msconvert' -TraceFile (Join-Path $outDir 'privateruntime-hosttrace.txt')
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

# The folder, beside the application, that the executables look in, and the file in it that
# says an installer of ours put it there. Setup.iss removes the folder before an upgrade only
# when it holds the marker, so that an install pointed at a folder with someone else's
# dotnet directory in it (a portable SDK, or %ProgramFiles% itself) deletes nothing.
$PrivateDotNetRuntimeFolder = 'dotnet'
$PrivateDotNetRuntimeMarker = 'private-runtime.txt'

# Returns the cached download, fetching it when it is missing or does not match its pinned
# hash. A download lands under a temporary name and is renamed once the hash is right, so
# an interrupted one never leaves a file that fails every later build until someone deletes it.
function Get-VerifiedDotNetDownload([hashtable] $Download, [string] $CacheDir) {
    if (-not (Test-Path $CacheDir)) { New-Item -ItemType Directory $CacheDir -Force | Out-Null }
    $path = Join-Path $CacheDir ([uri] $Download.Url).Segments[-1]
    if ((Test-Path $path) -and (Get-FileHash -Path $path -Algorithm SHA512).Hash -eq $Download.Sha512) {
        return $path
    }
    $partial = "$path.partial"
    Write-Host "    downloading $($Download.Url)"
    Invoke-WebRequest -Uri $Download.Url -OutFile $partial
    $actual = (Get-FileHash -Path $partial -Algorithm SHA512).Hash
    if ($actual -ne $Download.Sha512) {
        Remove-Item $partial
        throw "$($Download.Url) has SHA-512 $actual, not the pinned $($Download.Sha512)."
    }
    Move-Item $partial $path -Force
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
Writes every framework-dependent executable in the stage again so that it looks for its
runtime in <StageDir>\dotnet first and, when that folder is absent, where a built executable
looks: DOTNET_ROOT, then the machine-wide install. Returns the executables it rewrote,
relative to the stage, for the caller to check against the ones it expects. Call it before
signing, since a rewritten executable is a new file, and before the stage is copied for the
installer that carries the runtime, so that both installers ship the same signed files.

.PARAMETER SdkProjectDir
A folder under the repository's global.json, so that the .NET SDK that writes the
executables is the one that built the stage.
#>
function Update-PrivateDotNetRuntimeAppHosts {
    param(
        [Parameter(Mandatory = $true)] [string] $StageDir,
        [Parameter(Mandatory = $true)] [string] $CacheDir,
        [Parameter(Mandatory = $true)] [string] $SdkProjectDir
    )
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    # The folder need not exist yet: only its path relative to each executable is written.
    $runtimeDir = Join-Path $StageDir $PrivateDotNetRuntimeFolder

    # The apphost template, taken out of the verified pack each time: it is small, and a
    # copy left in the cache by an interrupted build would otherwise never be checked again.
    $appHostTemplate = Join-Path $StageDir 'apphost-template.exe'
    $packZip = [System.IO.Compression.ZipFile]::OpenRead((Get-VerifiedDotNetDownload $PrivateDotNetAppHostPackZip $CacheDir))
    try {
        $entry = $packZip.GetEntry("packs/Microsoft.NETCore.App.Host.win-x64/$PrivateDotNetRuntimeVersion/runtimes/win-x64/native/apphost.exe")
        if (-not $entry) { throw "The apphost pack has no apphost.exe for $PrivateDotNetRuntimeVersion." }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $appHostTemplate, $true)
    }
    finally { $packZip.Dispose() }

    # Each framework-dependent executable is written again from the template, by the SDK's
    # own CreateAppHost task (RewriteAppHost.proj says why). A self-contained executable has
    # no framework reference in its runtimeconfig.json and is left alone.
    $rewriteProject = Join-Path $PSScriptRoot 'RewriteAppHost.proj'
    $rewritten = @()
    try {
        Get-ChildItem $StageDir -Recurse -Filter '*.runtimeconfig.json' |
            Where-Object { -not $_.FullName.StartsWith($runtimeDir + '\', [StringComparison]::OrdinalIgnoreCase) } |
            ForEach-Object {
                $baseName = $_.Name -replace '\.runtimeconfig\.json$', ''
                $exe = Join-Path $_.DirectoryName "$baseName.exe"
                $dll = Join-Path $_.DirectoryName "$baseName.dll"
                if (-not (Test-Path $exe) -or -not (Test-Path $dll)) { return }
                $runtimeOptions = (Get-Content $_.FullName -Raw | ConvertFrom-Json).runtimeOptions
                if (-not $runtimeOptions.framework -and -not $runtimeOptions.frameworks) { return }
                $isGui = Test-WindowsGuiExe $exe
                $relativeRuntime = [System.IO.Path]::GetRelativePath($_.DirectoryName, $runtimeDir)
                $newExe = "$exe.rewritten"
                Push-Location $SdkProjectDir
                try {
                    $output = dotnet msbuild $rewriteProject -t:RewriteAppHost -nologo -v:quiet `
                        "-p:AppHostTemplate=$appHostTemplate" "-p:AppHostDestination=$newExe" `
                        "-p:AppAssembly=$dll" "-p:AppRelativeDotNet=$relativeRuntime" "-p:WindowsGui=$isGui" 2>&1 | Out-String
                }
                finally { Pop-Location }
                if ($LASTEXITCODE -ne 0 -or -not (Test-Path $newExe)) {
                    throw "Writing $exe to look for its runtime in $relativeRuntime failed (exit $LASTEXITCODE): $output"
                }
                Move-Item $newExe $exe -Force
                $rewritten += $exe.Substring($StageDir.Length + 1)
            }
    }
    finally { Remove-Item $appHostTemplate -ErrorAction SilentlyContinue }
    if ($rewritten.Count -eq 0) { throw "No .NET executable was found in $StageDir to point at the private runtime." }
    return $rewritten
}

<#
.SYNOPSIS
Puts the pinned .NET runtime in <StageDir>\dotnet, with the marker that says an installer of
ours put it there. The stage's executables must already have been written by
Update-PrivateDotNetRuntimeAppHosts; this adds files and changes none.
#>
function Add-PrivateDotNetRuntime {
    param(
        [Parameter(Mandatory = $true)] [string] $StageDir,
        [Parameter(Mandatory = $true)] [string] $CacheDir
    )
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $runtimeDir = Join-Path $StageDir $PrivateDotNetRuntimeFolder
    if (Test-Path $runtimeDir) { Remove-Item $runtimeDir -Recurse -Force }
    foreach ($download in $PrivateDotNetRuntimeZips) {
        [System.IO.Compression.ZipFile]::ExtractToDirectory((Get-VerifiedDotNetDownload $download $CacheDir), $runtimeDir, $true)
    }
    Set-Content -Path (Join-Path $runtimeDir $PrivateDotNetRuntimeMarker) `
        -Value "The .NET $PrivateDotNetRuntimeVersion runtime this application runs on, installed with it."
}

<#
.SYNOPSIS
Runs an executable from a private-runtime stage and throws unless it ran, printed what it
should, and the .NET host's own trace says it used the runtime beside it.

.DESCRIPTION
This is the one check that the runtime folder is really used. The executables fall back to
a machine-wide runtime when the folder is absent, by design, so that the same signed files
serve the installer without a runtime. (A folder that exists is used even when incomplete,
and the program then fails to start.) The cost is that a packaging mistake
(the folder missing from the stage, or an executable not rewritten) no longer fails: it runs
on the build machine's .NET, and on every test machine's, and fails only for a user without
one, as "install .NET". The host writes 'app-relative location' to its trace only when it
took the runtime from the folder. The trace names the folder before the runtime starts, so
the exit code and output are what show the runtime in that folder is complete.
#>
function Assert-PrivateDotNetRuntimeUsed {
    param(
        [Parameter(Mandatory = $true)] [string] $Exe,
        [string[]] $Arguments = @(),
        [Parameter(Mandatory = $true)] [string] $ExpectedOutput,
        [Parameter(Mandatory = $true)] [string] $TraceFile
    )
    if (Test-Path $TraceFile) { Remove-Item $TraceFile }
    $env:COREHOST_TRACE = '1'
    $env:COREHOST_TRACEFILE = $TraceFile
    try { $output = & $Exe @Arguments 2>&1 | Out-String }
    finally { Remove-Item Env:COREHOST_TRACE, Env:COREHOST_TRACEFILE }
    if ($LASTEXITCODE -ne 0) { throw "$Exe $Arguments exited with ${LASTEXITCODE}: $output" }
    if (-not $output.Contains($ExpectedOutput)) { throw "$Exe $Arguments did not print '$ExpectedOutput': $output" }
    if (-not (Test-Path $TraceFile) -or
        -not (Select-String -Path $TraceFile -Pattern 'app-relative location' -SimpleMatch -Quiet)) {
        throw "$Exe did not use its private runtime; see $TraceFile."
    }
    Remove-Item $TraceFile
}

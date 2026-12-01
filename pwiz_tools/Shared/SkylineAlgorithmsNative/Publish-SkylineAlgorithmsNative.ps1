<#
.SYNOPSIS
    Publishes SkylineAlgorithmsNative with Native AOT as a native library plus its C header.

.DESCRIPTION
    Native AOT compiles for the operating system it runs on, so run this on Linux for the
    Linux .so (PowerShell 7 runs there too) and on Windows for the .dll.

    Output: <OutputDirectory>/SkylineAlgorithmsNative.{dll|so|dylib} and skyline_algorithms.h.
    On Windows this needs the Visual Studio C++ build tools (the native linker); on Linux,
    clang and zlib development files.

.PARAMETER Runtime
    The .NET runtime identifier, such as win-x64 or linux-x64. Defaults to this machine's.

.PARAMETER OutputDirectory
    Where the library goes. Defaults to bin/native/<Runtime> next to this script.

.EXAMPLE
    pwsh -File Publish-SkylineAlgorithmsNative.ps1 -Runtime linux-x64
#>
param(
    [string]$Runtime,
    [string]$OutputDirectory,
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

if (-not $Runtime) {
    $Runtime = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
}
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $PSScriptRoot "bin/native/$Runtime"
}

if ($IsWindows) {
    # Native AOT finds the linker through vcvarsall.bat, which in Visual Studio 18 runs
    # vswhere.exe by name; the installer does not put it on PATH
    $installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    if ((Test-Path (Join-Path $installer 'vswhere.exe')) -and -not (Get-Command vswhere.exe -ErrorAction Ignore)) {
        $env:PATH = "$installer;$env:PATH"
    }
}

$project = Join-Path $PSScriptRoot 'SkylineAlgorithmsNative.csproj'
& dotnet publish $project -c $Configuration -r $Runtime -o $OutputDirectory -nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Copy-Item (Join-Path $PSScriptRoot 'include/skyline_algorithms.h') $OutputDirectory -Force
Get-ChildItem $OutputDirectory -File | Where-Object { $_.Extension -in '.dll', '.so', '.dylib', '.h' } |
    ForEach-Object { '{0,12:N0}  {1}' -f $_.Length, $_.FullName }

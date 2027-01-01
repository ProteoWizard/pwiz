<#
.SYNOPSIS
    Builds Quasar and Osprey from this checkout and stages both in one folder for the pipeline.

.DESCRIPTION
    Builds Quasar (its build.ps1) and Osprey (dotnet msbuild of Osprey.sln) with the same
    configuration, then copies each
    program's output to <OutputDir>\quasar-osprey-<commit>-<configuration>-<readers>\Quasar and
    \Osprey (readers: vendor, or mzml without -IAgreeToVendorLicenses), with build.json recording
    the commit, the date and both versions. Run-QuasarOsprey.ps1 uses the newest staged folder by
    default. A staged folder is never overwritten: a running search may be using it.

.PARAMETER Configuration
    Debug or Release. Default Release.

.PARAMETER IAgreeToVendorLicenses
    Acknowledge the vendor SDK licenses, so both programs build ProteoWizard's real vendor readers
    and can read .raw files. Without it only mzML can be read.

.PARAMETER RunTests
    Also run Quasar's and Osprey's unit tests (Osprey's take several minutes).

.PARAMETER OutputDir
    Where the staged folders go. Default <Quasar folder>\dist (gitignored).

.EXAMPLE
    pwsh -File scripts\Build-QuasarOsprey.ps1 -IAgreeToVendorLicenses
#>
param(
    [ValidateSet('Debug','Release')] [string]$Configuration = 'Release',
    [switch]$IAgreeToVendorLicenses,
    [switch]$RunTests,
    [string]$OutputDir
)

$ErrorActionPreference = 'Stop'
$quasarRoot = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$ospreyRoot = Join-Path (Split-Path -Parent $quasarRoot) 'Osprey'
if (-not $OutputDir) {
    $OutputDir = Join-Path $quasarRoot 'dist'
}

function Invoke-Build([string]$script, [string]$name) {
    $buildArgs = @('-NoProfile', '-File', $script, '-Configuration', $Configuration)
    if ($IAgreeToVendorLicenses) {
        $buildArgs += '-IAgreeToVendorLicenses'
    }
    if (-not $RunTests) {
        $buildArgs += '-NoTests'
    }
    Write-Host "== Building $name ($Configuration)"
    & pwsh @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "$name build failed with exit code $LASTEXITCODE"
    }
}

Invoke-Build (Join-Path $quasarRoot 'build.ps1') 'Quasar'

# Osprey through dotnet msbuild: Osprey's own build.ps1 calls Visual Studio's MSBuild, and Visual
# Studio 2022's (17.x) cannot load the .NET 10 SDK.
Write-Host "== Building Osprey ($Configuration)"
$ospreyArgs = @((Join-Path $ospreyRoot 'Osprey.sln'), '/restore', "/p:Configuration=$Configuration", '/p:Platform=x64',
    '/nologo', '/verbosity:minimal')
if ($IAgreeToVendorLicenses) {
    $ospreyArgs += '/p:IAgreeToVendorLicenses=true'
}
& dotnet msbuild @ospreyArgs
if ($LASTEXITCODE -ne 0) {
    throw "Osprey build failed with exit code $LASTEXITCODE"
}
if ($RunTests) {
    Write-Host '== Testing Osprey'
    & dotnet test (Join-Path $ospreyRoot 'Osprey.Test' 'Osprey.Test.csproj') --no-build -c $Configuration -p:Platform=x64
    if ($LASTEXITCODE -ne 0) {
        throw "Osprey tests failed with exit code $LASTEXITCODE"
    }
}

$commit = (& git -C $quasarRoot rev-parse --short=10 HEAD).Trim()
$dirty = (& git -C $quasarRoot status --porcelain -- $quasarRoot $ospreyRoot)
if ($dirty) {
    $commit += '-dirty'
}
# The configuration and the readers are in the name, so another build of the same commit is staged
# beside the first rather than taken for it.
$readers = if ($IAgreeToVendorLicenses) { 'vendor' } else { 'mzml' }
$stage = Join-Path $OutputDir "quasar-osprey-$commit-$Configuration-$readers"
if (Test-Path $stage) {
    if ($commit.EndsWith('-dirty')) {
        $stage += '-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
    } else {
        Write-Host "Already staged: $stage"
        exit 0
    }
}

$quasarOut = Join-Path $quasarRoot "Quasar\bin\x64\$Configuration\net10.0"
$ospreyOut = Join-Path $ospreyRoot "Osprey\bin\x64\$Configuration\net10.0"
foreach ($dir in @($quasarOut, $ospreyOut)) {
    if (-not (Test-Path $dir)) {
        throw "Build output not found: $dir"
    }
}
New-Item -ItemType Directory -Force (Join-Path $stage 'Quasar') | Out-Null
New-Item -ItemType Directory -Force (Join-Path $stage 'Osprey') | Out-Null
# The runtime-specific publish folders (package.ps1) are not part of the build output.
Get-ChildItem $quasarOut | Where-Object { $_.Name -ne 'win-x64' } | Copy-Item -Destination (Join-Path $stage 'Quasar') -Recurse
Get-ChildItem $ospreyOut | Where-Object { $_.Name -ne 'win-x64' } | Copy-Item -Destination (Join-Path $stage 'Osprey') -Recurse

$quasarVersion = (& (Join-Path $stage 'Quasar\Quasar.exe') --version | Select-Object -First 1)
$ospreyVersion = (& (Join-Path $stage 'Osprey\Osprey.exe') --version | Select-Object -First 1)
[ordered]@{
    commit        = $commit
    built         = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
    configuration = $Configuration
    vendorReaders = [bool]$IAgreeToVendorLicenses
    quasar        = $quasarVersion
    osprey        = $ospreyVersion
} | ConvertTo-Json | Set-Content -Path (Join-Path $stage 'build.json') -Encoding utf8
Write-Host "Staged: $stage"
Write-Host "  $quasarVersion"
Write-Host "  $ospreyVersion"

<#
.SYNOPSIS
    Makes sure a .NET SDK matching global.json is installed, installing it when someone is
    present to approve the install.

.DESCRIPTION
    Shared by every build entry point that calls dotnet (build.bat, tcbuild.bat and the
    Skyline build.bat, tcbuild.bat and tc-perftests.bat), so they all report a missing SDK
    the same way.

    The check asks dotnet itself rather than re-implementing SDK resolution: `dotnet
    --version`, run from the directory holding global.json, fails exactly when no installed
    SDK satisfies global.json's version and rollForward policy.

    A Visual Studio update can remove a .NET SDK that was installed separately, and VS 2026
    does not offer the SDK global.json asks for as an installer component, so this is not a
    one-time setup problem. When no matching SDK is found:

      * Elevated, or a person at a visible console window: install the SDK for global.json's
        major version with winget (one UAC prompt when not elevated), then check again.
      * Otherwise (TeamCity, a SkylineTester nightly, a hidden console, or -NoInstall): do not
        install. An unattended UAC prompt is never answered, and a nightly would sit waiting
        on it until the scheduled task times out. Fail with the command to run instead.

    Exits 0 when a matching SDK is available, 1 otherwise.

.PARAMETER GlobalJsonDir
    Directory holding global.json. Defaults to the repository root (this script's parent).

.PARAMETER NoInstall
    Never install; only check and report.
#>
[CmdletBinding()]
param(
    [string] $GlobalJsonDir = (Split-Path -Parent $PSScriptRoot),
    [switch] $NoInstall
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Runs `dotnet --version` from the global.json directory and returns the resolved SDK version,
# or $null when no installed SDK satisfies global.json. The native error text is kept so it can
# be shown if the check still fails after an install.
function Get-ResolvedSdk {
    Push-Location $GlobalJsonDir
    try {
        $output = & dotnet --version 2>&1
        if ($LASTEXITCODE -eq 0) {
            return ($output | Select-Object -Last 1).ToString().Trim()
        }
        return $null
    }
    finally {
        Pop-Location
    }
}

function Get-InstalledSdks {
    return @(& dotnet --list-sdks 2>$null | ForEach-Object { ($_ -split '\s+')[0] })
}

function Test-Elevated {
    $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# True when a person can see this build's console and so can answer a UAC prompt. A console
# started with CREATE_NO_WINDOW, as SkylineTester starts build.bat, has no visible window.
# Windows Terminal hosts consoles through a pseudo-console whose window is never visible, so its
# session variable counts as attended too.
function Test-Attended {
    if ($env:TEAMCITY_VERSION) { return $false }
    if ($env:WT_SESSION) { return $true }
    Add-Type -Namespace PwizBuild -Name ConsoleWindow -MemberDefinition @'
[DllImport("kernel32.dll")] public static extern System.IntPtr GetConsoleWindow();
[DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr hWnd);
'@
    $hwnd = [PwizBuild.ConsoleWindow]::GetConsoleWindow()
    return ($hwnd -ne [IntPtr]::Zero) -and [PwizBuild.ConsoleWindow]::IsWindowVisible($hwnd)
}

function Get-SdkHelp([string] $wingetCommand) {
    return @(
        ''
        'To fix, run:'
        "    $wingetCommand"
        "or use the download link in Visual Studio's Setup assistant."
        "Do not edit global.json to match a newer SDK: the projects target .NET $major."
    )
}

# Frames the lines in rules of '=' so the message stands out in a plain log (tee, TeamCity),
# where color is lost, and colors it on a console.
function Write-Banner([string[]] $lines, [ConsoleColor] $color) {
    $rule = '=' * 88
    Write-Host ''
    Write-Host $rule -ForegroundColor $color
    foreach ($line in $lines) {
        Write-Host "  $line" -ForegroundColor $color
    }
    Write-Host $rule -ForegroundColor $color
    Write-Host ''
}

$globalJson = Join-Path $GlobalJsonDir 'global.json'
if (-not (Test-Path $globalJson)) {
    Write-Banner @("BUILD STOPPED: no global.json in $GlobalJsonDir") Red
    exit 1
}
$sdkSpec = (Get-Content $globalJson -Raw | ConvertFrom-Json).sdk
$requested = $sdkSpec.version
$rollForward = if ($sdkSpec.PSObject.Properties['rollForward']) { $sdkSpec.rollForward } else { 'latestPatch' }
$major = ($requested -split '\.')[0]
$wingetId = "Microsoft.DotNet.SDK.$major"
$wingetCommand = "winget install --id $wingetId --exact --source winget"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Banner (@(
        "BUILD STOPPED: dotnet IS NOT ON PATH"
        "This build needs the .NET $major SDK (global.json: $requested)."
    ) + (Get-SdkHelp $wingetCommand) + @(
        'After installing, open a new console window so PATH includes dotnet.'
    )) Red
    exit 1
}

$resolved = Get-ResolvedSdk
if ($resolved) {
    Write-Host ".NET SDK $resolved (global.json: $requested, rollForward: $rollForward)"
    exit 0
}

$installed = (Get-InstalledSdks) -join ', '
if (-not $installed) { $installed = 'none' }
$diagnosis = @(
    "global.json asks for $requested (rollForward $rollForward)."
    "Installed SDKs: $installed"
    'A Visual Studio update can remove a separately installed .NET SDK.'
)

$elevated = Test-Elevated
$attended = $elevated -or (Test-Attended)
$reason = $null
if ($NoInstall) {
    $reason = 'Not installing: -NoInstall was given.'
} elseif (-not $attended) {
    $reason = 'Not installing: no one is present to approve an install (TeamCity, nightly, or no visible console).'
} elseif (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    $reason = 'Cannot install automatically: winget is not available.'
}
if ($reason) {
    Write-Banner (@("BUILD STOPPED: .NET $major SDK MISSING") + $diagnosis + @($reason) + (Get-SdkHelp $wingetCommand)) Red
    exit 1
}

$approve = if ($elevated) { @() } else {
    @(
        ''
        '>>> APPROVE THE WINDOWS (UAC) PROMPT TO CONTINUE <<<'
        '    It may open behind other windows; check the taskbar.'
    )
}
Write-Banner (@(".NET $major SDK MISSING - INSTALLING IT NOW") + $diagnosis + $approve) Yellow
& winget install --id $wingetId --exact --source winget --accept-package-agreements --accept-source-agreements --disable-interactivity
$wingetExit = $LASTEXITCODE

$resolved = Get-ResolvedSdk
if ($resolved) {
    Write-Banner @(".NET SDK $resolved INSTALLED - continuing the build") Green
    exit 0
}

$installed = (Get-InstalledSdks) -join ', '
Write-Banner (@(
    "BUILD STOPPED: .NET $major SDK STILL MISSING after winget (exit code $wingetExit)"
    "Installed SDKs: $installed"
) + (Get-SdkHelp $wingetCommand)) Red
exit 1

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
# or $null when it fails. On failure dotnet's own message is left in $script:DotnetError, because
# not every failure is a missing SDK (an x86 dotnet earlier on PATH, a malformed global.json), and
# the banners show it so the real cause is not hidden.
function Get-ResolvedSdk {
    Push-Location $GlobalJsonDir
    try {
        $output = @(& dotnet --version 2>&1)
        $exitCode = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }
    # stdout arrives as strings, stderr as ErrorRecords; only stdout carries the version.
    $stdout = @($output | Where-Object { $_ -is [string] } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    if ($exitCode -eq 0) {
        $version = $stdout | Where-Object { $_ -match '^\d+\.\d+\.\d+' } | Select-Object -Last 1
        if ($version) { return $version }
    }
    # Drop the parts of dotnet's message the banner already covers or contradicts: the installed
    # SDK list, its "update global.json" advice, and the preamble about `--version` not being an
    # application. Matching English text only means a localized message is shown in full.
    $noise = @(
        '^\d+\.\d+\.\d+\S* \['
        '^The command could not be loaded'
        '^\* You intended to execute'
        "^The application '--version'"
        '^Installed SDKs:$'
        '^Install the \['
        '^Learn about SDK resolution'
        '^https://aka\.ms/dotnet/sdk-not-found'
    )
    $script:DotnetError = @($output | ForEach-Object { $_.ToString().Trim() } | Where-Object {
        $line = $_
        $line -and -not ($noise | Where-Object { $line -match $_ })
    })
    return $null
}

function Get-InstalledSdks {
    $sdks = (@(& dotnet --list-sdks 2>$null | ForEach-Object { ($_ -split '\s+')[0] })) -join ', '
    if (-not $sdks) { return 'none' }
    return $sdks
}

# dotnet's failure message, indented under a heading, for a banner.
function Get-DotnetErrorLines {
    if (-not $script:DotnetError) { return @() }
    return @('', 'dotnet reported:') + @($script:DotnetError | ForEach-Object { "    $_" })
}

function Test-Elevated {
    $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# True when a person can see this build's console and so can answer a UAC prompt. A console
# started with CREATE_NO_WINDOW, as SkylineTester starts build.bat, has no visible window.
# Windows Terminal hosts consoles through a pseudo-console whose window is never visible, so its
# session variable counts as attended too. WT_SESSION is inherited, so SkylineTester started from
# a Windows Terminal tab also counts; the UAC prompt then shows on the desktop of the person who
# started it, not in the hidden console. The TeamCity check is made by the caller, before the
# elevation shortcut.
function Test-Attended {
    if ($env:WT_SESSION) { return $true }
    Add-Type -Namespace PwizBuild -Name ConsoleWindow -MemberDefinition @'
[DllImport("kernel32.dll")] public static extern System.IntPtr GetConsoleWindow();
[DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr hWnd);
'@
    $hwnd = [PwizBuild.ConsoleWindow]::GetConsoleWindow()
    return ($hwnd -ne [IntPtr]::Zero) -and [PwizBuild.ConsoleWindow]::IsWindowVisible($hwnd)
}

# How to get a matching SDK. winget installs only the newest SDK of a major version, so when
# global.json would not accept that one, name the exact version to download instead.
function Get-SdkHelp {
    $fix = if ($wingetMatches) {
        @('To fix, run:', "    $wingetCommand")
    } else {
        @("To fix, install .NET SDK $requested (winget's newest .NET $major SDK does not satisfy rollForward '$rollForward'):",
          "    https://dotnet.microsoft.com/download/dotnet/$major.0")
    }
    return @('') + $fix + @(
        "or use the download link in Visual Studio's Setup assistant."
        "Do not edit global.json to match a newer SDK: the projects target .NET $major."
    )
}

# Frames the lines in rules of '=' so the message stands out in a plain log (tee, TeamCity),
# where color is lost, and colors it on a console.
# SkylineNightly reads three of these banners from the nightly log - "BUILD STOPPED: .NET <n> SDK
# MISSING", "... SDK STILL MISSING" and "BUILD STOPPED: dotnet IS NOT ON PATH" - and does not retry
# a run that stopped on one (pwiz_tools\Skyline\SkylineNightly\BuildFailure.cs). Change their wording
# there too.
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
$json = Get-Content $globalJson -Raw | ConvertFrom-Json
$sdkSpec = if ($json.PSObject.Properties['sdk']) { $json.sdk } else { $null }
if (-not $sdkSpec -or -not $sdkSpec.PSObject.Properties['version']) {
    Write-Banner @("BUILD STOPPED: $globalJson has no sdk.version") Red
    exit 1
}
$requested = $sdkSpec.version
$rollForward = if ($sdkSpec.PSObject.Properties['rollForward']) { $sdkSpec.rollForward } else { 'latestPatch' }
$major = ($requested -split '\.')[0]
$wingetId = "Microsoft.DotNet.SDK.$major"
$wingetCommand = "winget install --id $wingetId --exact --source winget"
# winget installs the newest release SDK of the major version, which satisfies global.json only
# when rollForward accepts a higher feature band and the requested version is not a preview.
$wingetMatches = ($rollForward -in @('feature', 'latestFeature', 'minor', 'latestMinor', 'major', 'latestMajor')) -and
    ($requested -notmatch '-')

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Banner (@(
        "BUILD STOPPED: dotnet IS NOT ON PATH"
        "This build needs the .NET $major SDK (global.json: $requested)."
    ) + (Get-SdkHelp) + @(
        'After installing, open a new console window so PATH includes dotnet.'
    )) Red
    exit 1
}

$resolved = Get-ResolvedSdk
if ($resolved) {
    Write-Host ".NET SDK $resolved (global.json: $requested, rollForward: $rollForward)"
    exit 0
}

$diagnosis = @(
    "global.json asks for $requested (rollForward $rollForward)."
    "Installed SDKs: $(Get-InstalledSdks)"
    'A Visual Studio update can remove a separately installed .NET SDK.'
) + (Get-DotnetErrorLines)

$elevated = Test-Elevated
$reason = $null
if ($NoInstall) {
    $reason = 'Not installing: -NoInstall was given.'
} elseif ($env:TEAMCITY_VERSION) {
    $reason = 'Not installing: TeamCity agents never install software from the build.'
} elseif (-not $wingetMatches) {
    $reason = "Not installing: winget's newest .NET $major SDK would not satisfy global.json."
} elseif (-not ($elevated -or (Test-Attended))) {
    $reason = 'Not installing: no one is present to approve an install (nightly, or no visible console).'
} elseif (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    $reason = 'Cannot install automatically: winget is not available.'
}
if ($reason) {
    Write-Banner (@("BUILD STOPPED: .NET $major SDK MISSING") + $diagnosis + @('', $reason) + (Get-SdkHelp)) Red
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

Write-Banner (@(
    "BUILD STOPPED: .NET $major SDK STILL MISSING after winget (exit code $wingetExit)"
    "Installed SDKs: $(Get-InstalledSdks)"
) + (Get-DotnetErrorLines) + (Get-SdkHelp)) Red
exit 1

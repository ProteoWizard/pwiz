<#
.SYNOPSIS
End-to-end test of a built Skyline / Skyline-daily installer: silent install, deployment
and registry checks, a SkylineCmd smoke, the command line on the PATH, silent uninstall,
cleanup checks.

.DESCRIPTION
The successor of the Jamfile's TestSkylineInstall / TestSkylineUninstall (which drove the
WiX .msi through msiexec). Fails with a non-zero exit code and a message at the first
check that does not hold.

Refuses to run when the installer's channel is already installed for the requested scope:
an Inno install with the same AppId upgrades in place, so the test would replace and then
remove a real installation. Uninstall it first.

File associations are left out of the install by default (/TASKS=""): the .sky / .skyd /
.skyp default values are shared with whatever else registered them on the machine, and the
test would take them over for its channel and then release them on uninstall, leaving a
developer's real registration undone. Pass -WithAssociations on a machine where that does
not matter (a CI agent) to have them installed and checked as well.

The install is made with the "addtopath" task, which adds <install folder>\cmd to the PATH
of the current user (the machine's with -AllUsers), and the uninstall must take it off
again. No other PATH entry is changed, and a process already running, this one included,
keeps the PATH it started with.

.PARAMETER SetupPath
The Setup.exe to test. Default: the newest <channel>-Setup-*.exe under ..\..\bin\installer
(the NoNetRuntime variant is excluded; it is the same payload without the private runtime
and needs the .NET 10 Desktop Runtime installed). When the install has a private runtime,
its SkylineCmd must run on it.

.PARAMETER AllUsers
Test a per-machine install. Requires an elevated shell; without one Setup would raise a
UAC prompt, so the script refuses instead.

.PARAMETER WithAssociations
Install and verify the file associations too (see above).

.PARAMETER SignCertFile
The public certificate (.crt) a release is signed with. With it, the installed Skyline
executables build.ps1 signs (the channel exe, SkylineCmd, its launcher, SkylineProcessRunner), the
uninstaller and the Setup.exe must each be validly signed by that certificate and
timestamped.

.USAGE
    pwsh -File pwiz_tools/Skyline/Executables/Installer/Test-Installer.ps1
    pwsh -File pwiz_tools/Skyline/Executables/Installer/Test-Installer.ps1 -SetupPath C:\path\Skyline-daily-Setup-26.1.1.245.exe
#>
#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $SetupPath,
    [switch] $AllUsers,
    [switch] $WithAssociations,
    [string] $SignCertFile
)
$ErrorActionPreference = 'Stop'

$installerDir = $PSScriptRoot
$skylineDir = (Resolve-Path (Join-Path $installerDir '..\..')).Path

# The AppIds from Setup.iss for the two channels, plus Inno's "_is1" uninstall-key suffix.
# Any other product name (build.ps1 -ProductName) is its own AppId.
$appIds = @{
    'Skyline'       = '{67DE971E-A042-4EF7-A93C-3F85D2A3D241}'
    'Skyline-daily' = '{C701F69C-B553-4E3E-90D0-5676DD615570}'
}
$uninstallRoot = 'Software\Microsoft\Windows\CurrentVersion\Uninstall'

function Fail([string] $message) {
    Write-Host "FAILED: $message" -ForegroundColor Red
    exit 1
}

function Test-Elevated {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    return ([Security.Principal.WindowsPrincipal] $identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# Registry access goes through the 64-bit view explicitly: Setup.iss installs in 64-bit
# mode, so its keys live there even if this script ran from a 32-bit host.
function Open-RegistryKey([string] $path) {
    $hive = if ($AllUsers) { [Microsoft.Win32.RegistryHive]::LocalMachine } else { [Microsoft.Win32.RegistryHive]::CurrentUser }
    $root = [Microsoft.Win32.RegistryKey]::OpenBaseKey($hive, [Microsoft.Win32.RegistryView]::Registry64)
    return $root.OpenSubKey($path)
}

function Get-RegistryValue([string] $path, [string] $name) {
    $key = Open-RegistryKey $path
    if ($null -eq $key) { return $null }
    try { return $key.GetValue($name) } finally { $key.Dispose() }
}

# The PATH Setup edits, as stored: unexpanded, the current user's or the machine's.
function Get-StoredPathEntries {
    $path = if ($AllUsers) { 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment' } else { 'Environment' }
    $key = Open-RegistryKey $path
    if ($null -eq $key) { return @() }
    try { $value = $key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
    finally { $key.Dispose() }
    return @("$value" -split ';' | Where-Object { $_ } | ForEach-Object { $_.TrimEnd('\') })
}

# ----- locate the installer, read channel + version off it -----

if (-not $SetupPath) {
    $buildDir = Join-Path $skylineDir 'bin\installer'
    $SetupPath = Get-ChildItem $buildDir -Filter 'Skyline*-Setup-*.exe' -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -notlike '*NoNetRuntime*' } |
        Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1 -ExpandProperty FullName
    if (-not $SetupPath) {
        Fail "No Skyline*-Setup-*.exe under $buildDir. Run build.ps1 first, or pass -SetupPath."
    }
}
$SetupPath = (Resolve-Path $SetupPath).Path

# Setup.iss stamps AppName (the product name) into ProductName and the numeric version
# into FileVersion.
$versionInfo = (Get-Item $SetupPath).VersionInfo
$appName = $versionInfo.ProductName.Trim()
$version = $versionInfo.FileVersion.Trim()
if (-not $appName) {
    Fail "$SetupPath reports no product name."
}
$appId = if ($appIds.ContainsKey($appName)) { $appIds[$appName] } else { $appName }
$uninstallKeyPath = "$uninstallRoot\${appId}_is1"
$scope = if ($AllUsers) { 'per-machine' } else { 'per-user' }
Write-Host "==> $appName $version, ${scope}: $SetupPath" -ForegroundColor Cyan

if ($AllUsers -and -not (Test-Elevated)) {
    Fail "-AllUsers needs an elevated shell (Setup would otherwise raise a UAC prompt)."
}
if ($null -ne (Get-RegistryValue $uninstallKeyPath 'InstallLocation')) {
    Fail ("$appName is already installed $scope at " + (Get-RegistryValue $uninstallKeyPath 'InstallLocation') +
          "; this test would upgrade it in place and then remove it. Uninstall it first.")
}

# ----- install -----

$tasks = if ($WithAssociations) { 'associate,addtopath' } else { 'addtopath' }
$log = Join-Path ([System.IO.Path]::GetTempPath()) "$appName-$version-install.log"
$installArgs = @(
    $(if ($AllUsers) { '/ALLUSERS' } else { '/CURRENTUSER' }),
    '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/TASKS=`"$tasks`"", "/LOG=`"$log`""
)
Write-Host "==> install: $($installArgs -join ' ')"
$proc = Start-Process -FilePath $SetupPath -ArgumentList $installArgs -Wait -PassThru
if ($proc.ExitCode -ne 0) {
    Fail "Setup exited with $($proc.ExitCode); see $log"
}

$failure = $null
try {
    # ----- deployment + registry -----
    $installDir = Get-RegistryValue $uninstallKeyPath 'InstallLocation'
    if (-not $installDir) { throw "Setup succeeded but the uninstall key $uninstallKeyPath has no InstallLocation." }
    $installDir = $installDir.TrimEnd('\')
    Write-Host "    installed to $installDir"

    $expectedDir = if ($AllUsers) { Join-Path $env:ProgramFiles $appName } else { Join-Path $env:LOCALAPPDATA "Programs\$appName" }
    if ($installDir -ne $expectedDir) { throw "Installed to $installDir, expected $expectedDir." }
    if ((Get-RegistryValue $uninstallKeyPath 'DisplayVersion') -ne $version) {
        throw "DisplayVersion is '$(Get-RegistryValue $uninstallKeyPath 'DisplayVersion')', expected $version."
    }

    # The channel exe is what runs, whatever the product is called.
    $channelExe = @('Skyline-daily.exe', 'Skyline.exe') | Where-Object { Test-Path (Join-Path $installDir $_) } | Select-Object -First 1
    if (-not $channelExe) { throw "Neither Skyline-daily.exe nor Skyline.exe is in the install." }
    $channelDll = [System.IO.Path]::ChangeExtension($channelExe, '.dll')
    # The channel's ProgIds, whatever the product is called; they drop the hyphen
    # (Skyline-daily -> SkylineDaily.Document.1), as a ProgId allows no punctuation but periods.
    $progId = $(if ($channelExe -eq 'Skyline-daily.exe') { 'SkylineDaily' } else { 'Skyline' }) + '.Document.1'
    foreach ($file in @($channelDll, 'SkylineCmd.exe', 'msconvert.exe', 'BlibBuild.exe', 'SkylineDoc.ico')) {
        if (-not (Test-Path (Join-Path $installDir $file))) { throw "Required file missing from the install: $file" }
    }

    $recordedDir = Get-RegistryValue "Software\MacCossLabUW\$appName" 'InstallDir'
    if (($recordedDir ?? '').TrimEnd('\') -ne $installDir) {
        throw "Software\MacCossLabUW\$appName\InstallDir is '$recordedDir', expected $installDir."
    }
    if ((Get-RegistryValue "Software\MacCossLabUW\$appName" 'Version') -ne $version) {
        throw "Software\MacCossLabUW\$appName\Version is not $version."
    }

    $programs = if ($AllUsers) { [Environment]::GetFolderPath('CommonPrograms') } else { [Environment]::GetFolderPath('Programs') }
    $shortcut = Join-Path $programs "MacCoss Lab, UW\$appName.lnk"
    if (-not (Test-Path $shortcut)) { throw "Start Menu shortcut missing: $shortcut" }

    if ($WithAssociations) {
        if ((Get-RegistryValue 'Software\Classes\.sky' '') -ne $progId) {
            throw ".sky is not associated with $progId."
        }
        $command = Get-RegistryValue "Software\Classes\$progId\shell\open\command" ''
        if ($command -ne "`"$installDir\$channelExe`" --opendoc `"%1`"") {
            throw "$progId open command is '$command'."
        }
    }

    # ----- smoke: the installed SkylineCmd runs on the installed runtime and reports its version -----
    #        An install with a private runtime must use it, which the host's trace reports.
    $cmd = Join-Path $installDir 'SkylineCmd.exe'
    $privateRuntime = Test-Path (Join-Path $installDir 'dotnet\host\fxr')
    $traceFile = Join-Path ([System.IO.Path]::GetTempPath()) "$appName-$version-hosttrace.txt"
    if ($privateRuntime) {
        $env:COREHOST_TRACE = '1'
        $env:COREHOST_TRACEFILE = $traceFile
    }
    try { $output = & $cmd --version 2>&1 | Out-String }
    finally { Remove-Item Env:COREHOST_TRACE, Env:COREHOST_TRACEFILE -ErrorAction SilentlyContinue }
    if ($LASTEXITCODE -ne 0) { throw "SkylineCmd --version exited with ${LASTEXITCODE}: $output" }
    if ($output -notlike "*$version*") { throw "SkylineCmd --version did not report ${version}: $output" }
    Write-Host "    SkylineCmd: $($output.Trim())"
    if ($privateRuntime) {
        if (-not (Select-String -Path $traceFile -Pattern 'app-relative location' -SimpleMatch -Quiet)) {
            throw "SkylineCmd did not run on the runtime in $installDir\dotnet; see $traceFile."
        }
        Remove-Item $traceFile
        Write-Host "    SkylineCmd ran on the private runtime in $installDir\dotnet"
    }

    # ----- the command line for the PATH: one executable alone in cmd\, named for the product
    #        as build.ps1 names it, which runs the same SkylineCmd, and its folder on the PATH -----
    $cmdDir = Join-Path $installDir 'cmd'
    $cmdLauncherName = (($appName -split '[^A-Za-z0-9]+' | Where-Object { $_ } |
        ForEach-Object { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) }) -join '') + 'Cmd'
    $inCmdDir = @(Get-ChildItem $cmdDir -ErrorAction SilentlyContinue | ForEach-Object Name)
    if ($inCmdDir.Count -ne 1 -or $inCmdDir[0] -ne "$cmdLauncherName.exe") {
        throw "$cmdDir should hold $cmdLauncherName.exe and nothing else, but holds: $($inCmdDir -join ', ')"
    }
    $launcher = Join-Path $cmdDir "$cmdLauncherName.exe"
    if ($privateRuntime) {
        $env:COREHOST_TRACE = '1'
        $env:COREHOST_TRACEFILE = $traceFile
    }
    # From another folder, as a command found on the PATH is run
    Push-Location ([System.IO.Path]::GetTempPath())
    try { $output = & $launcher --version 2>&1 | Out-String }
    finally {
        Pop-Location
        Remove-Item Env:COREHOST_TRACE, Env:COREHOST_TRACEFILE -ErrorAction SilentlyContinue
    }
    if ($LASTEXITCODE -ne 0) { throw "$cmdLauncherName --version exited with ${LASTEXITCODE}: $output" }
    if ($output -notlike "*$version*") { throw "$cmdLauncherName --version did not report ${version}: $output" }
    if ($privateRuntime) {
        if (-not (Select-String -Path $traceFile -Pattern 'app-relative location' -SimpleMatch -Quiet)) {
            throw "$cmdLauncherName did not run on the runtime in $installDir\dotnet; see $traceFile."
        }
        Remove-Item $traceFile
    }
    if ((Get-StoredPathEntries) -notcontains $cmdDir) { throw "$cmdDir is not on the PATH after an install with the addtopath task." }
    Write-Host "    $cmdLauncherName runs from $cmdDir, which is on the PATH"

    # ----- signatures (a release): valid, by the release certificate, and timestamped -----
    if ($SignCertFile) {
        # The constructor, not X509CertificateLoader: that needs .NET 9, and PowerShell 7.4 runs on .NET 8
        $expected = [Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path -LiteralPath $SignCertFile).Path).Thumbprint
        $uninstaller = (Get-RegistryValue $uninstallKeyPath 'UninstallString').Trim('"')
        $signed = @($channelExe, 'SkylineCmd.exe', "cmd\$cmdLauncherName.exe", 'SkylineProcessRunner.exe' | ForEach-Object { Join-Path $installDir $_ }) +
                  @($uninstaller, $SetupPath)
        $unsignedFiles = foreach ($file in $signed) {
            $signature = Get-AuthenticodeSignature -LiteralPath $file
            $leaf = Split-Path -Leaf $file
            if ($signature.Status -ne 'Valid') { "${leaf}: signature status $($signature.Status)" }
            elseif ($signature.SignerCertificate.Thumbprint -ne $expected) { "${leaf}: signed by $($signature.SignerCertificate.Thumbprint), not $expected" }
            elseif (-not $signature.TimeStamperCertificate) { "${leaf}: signed but not timestamped" }
            else { Write-Host "    signed: $leaf" }
        }
        if ($unsignedFiles) { throw "Not signed for release: $($unsignedFiles -join '; ')" }
    }

    # What a per-user Skyline writes beside itself: its settings, and downloads in Tools\.
    # The uninstall must remove them for the install directory check below to pass.
    if (-not $AllUsers) {
        Set-Content -Path (Join-Path $installDir 'user.config') -Value '<configuration />'
        $downloadDir = Join-Path $installDir 'Tools\libtorch-cuda-test.0.0.0'
        New-Item -ItemType Directory -Path $downloadDir | Out-Null
        Set-Content -Path (Join-Path $downloadDir 'libtorch-runtime.txt') -Value 'test'
    }
}
catch {
    $failure = $_.Exception.Message
}

# ----- uninstall (always, so a failed check does not leave the install behind) -----

$uninstallString = Get-RegistryValue $uninstallKeyPath 'UninstallString'
if ($uninstallString) {
    Write-Host "==> uninstall"
    $proc = Start-Process -FilePath $uninstallString.Trim('"') -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') -Wait -PassThru
    # Inno's uninstaller re-launches a copy of itself from %TEMP% and the parent exits at
    # once, so the uninstall key going away is the completion signal.
    $deadline = (Get-Date).AddMinutes(3)
    while ((Get-Date) -lt $deadline -and $null -ne (Get-RegistryValue $uninstallKeyPath 'UninstallString')) {
        Start-Sleep -Milliseconds 500
    }
}

if ($failure) { Fail $failure }

if ($null -ne (Get-RegistryValue $uninstallKeyPath 'UninstallString')) { Fail "The uninstall key is still present after uninstall." }
if (Test-Path $installDir) { Fail "The install directory is still present after uninstall: $installDir" }
if ($null -ne (Open-RegistryKey "Software\MacCossLabUW\$appName")) { Fail "Software\MacCossLabUW\$appName is still present after uninstall." }
if (Test-Path $shortcut) { Fail "The Start Menu shortcut is still present after uninstall: $shortcut" }
if ((Get-StoredPathEntries) -contains (Join-Path $installDir 'cmd')) { Fail "$installDir\cmd is still on the PATH after uninstall." }
if ($WithAssociations -and (Get-RegistryValue 'Software\Classes\.sky' '') -eq $progId) {
    Fail ".sky is still associated with $progId after uninstall."
}
if ($WithAssociations -and $null -ne (Open-RegistryKey "Software\Classes\$progId")) {
    Fail "$progId is still registered after uninstall."
}

Write-Host "PASSED: $appName $version $scope install, smoke and uninstall" -ForegroundColor Green
exit 0

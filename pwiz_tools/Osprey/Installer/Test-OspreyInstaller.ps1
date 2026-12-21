<#
.SYNOPSIS
    Installs an Osprey Setup.exe, checks the install, and uninstalls it.

.DESCRIPTION
    A silent per-user, version-specific install (/INSTALLTYPE=versioned) into a temporary
    folder, with every task off (no PATH entry, no Start Menu shortcuts), so it never touches
    an existing Osprey install or the user's environment. Checks:

      * the files land: Osprey.exe, the documentation, LICENSE, and the vendor EULAs when the
        package carries the vendor readers
      * the installed Osprey.exe runs and reports the installer's version (--version)
      * with -SignCertFile: Osprey.exe, the uninstaller and the Setup.exe are validly signed by
        that certificate and timestamped
      * the silent uninstall removes the install and its uninstall entry

    Exits non-zero, with a TeamCity buildProblem, on any failure.

.PARAMETER Setup
    The Osprey-Setup-<version>.exe to test, or a folder holding exactly one (package.ps1's dist).

.PARAMETER SignCertFile
    The public certificate (.crt) the installer is expected to be signed with. Omit for an
    unsigned build.

.PARAMETER ExpectVendorEulas
    Require the vendor EULAs (a package built with -IAgreeToVendorLicenses).

.EXAMPLE
    pwsh -File pwiz_tools/Osprey/Installer/Test-OspreyInstaller.ps1 -Setup pwiz_tools/Osprey/dist/Osprey-Setup-26.1.1.337.exe
#>
#Requires -Version 7.0
param(
    [Parameter(Mandatory = $true)] [string]$Setup,
    [string]$SignCertFile,
    [switch]$ExpectVendorEulas
)

$ErrorActionPreference = 'Stop'

# Installer/Setup.iss's AppBaseId; a version-specific install appends _<version>, and Inno _is1
$AppBaseId = '{8C03D3FA-EA86-4678-B6C4-E356E7EF1D68}'

function Write-BuildProblem([string]$message) {
    $escaped = $message -replace '\|', '||' -replace "'", "|'" -replace '\[', '|[' -replace '\]', '|]' -replace "`r", '|r' -replace "`n", '|n'
    Write-Host "##teamcity[buildProblem description='$escaped']"
    exit 1
}

$Setup = (Resolve-Path -LiteralPath $Setup).Path
if (Test-Path -LiteralPath $Setup -PathType Container) {
    $found = @(Get-ChildItem -LiteralPath $Setup -Filter 'Osprey-Setup-*.exe' -File)
    if ($found.Count -ne 1) {
        Write-BuildProblem "Expected one Osprey-Setup-*.exe in $Setup, found $($found.Count)"
    }
    $Setup = $found[0].FullName
}
if ((Split-Path -Leaf $Setup) -notmatch '^Osprey-Setup-(.+)\.exe$') {
    Write-BuildProblem "$Setup is not named Osprey-Setup-<version>.exe"
}
$version = $Matches[1]
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\${AppBaseId}_${version}_is1"
if (Test-Path $uninstallKey) {
    Write-BuildProblem "Osprey $version is already installed per-user as a version-specific install; uninstall it first"
}

$installDir = Join-Path ([System.IO.Path]::GetTempPath()) "osprey-installer-test-$([guid]::NewGuid().ToString('N'))"
$log = "$installDir.log"
$problems = [System.Collections.Generic.List[string]]::new()
# Everything from the install on is inside the try, so a failed or partial install is still
# uninstalled: on the persistent signing agent it would otherwise block every later run of
# the same version
try {
    Write-Host "Installing $(Split-Path -Leaf $Setup) into $installDir"
    $p = Start-Process -FilePath $Setup -Wait -PassThru -ArgumentList @(
        '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', '/INSTALLTYPE=versioned',
        ('/DIR="' + $installDir + '"'), '/TASKS=""', ('/LOG="' + $log + '"'))
    if ($p.ExitCode -ne 0) {
        $problems.Add("The installer exited with code $($p.ExitCode); see $log")
    }
    else {
        if (-not (Test-Path $uninstallKey)) {
            $problems.Add("The installer succeeded but registered no uninstall entry $uninstallKey")
        }

        # Files
        $required = @('Osprey.exe', 'LICENSE', 'README.md', 'Documentation\CommandLine.html', 'Documentation\Osprey-workflow.html')
        foreach ($file in $required) {
            if (-not (Test-Path (Join-Path $installDir $file))) { $problems.Add("Missing from the install: $file") }
        }
        if ($ExpectVendorEulas -and -not (Get-ChildItem $installDir -Filter 'EULA.*.txt')) {
            $problems.Add('The install carries no vendor EULAs (EULA.*.txt)')
        }

        # The installed program runs and is the installer's version
        $exe = Join-Path $installDir 'Osprey.exe'
        if (Test-Path $exe) {
            $output = (& $exe --version 2>&1 | Out-String).Trim()
            Write-Host "Osprey.exe --version: $output"
            if ($LASTEXITCODE -ne 0) {
                $problems.Add("Osprey.exe --version exited with code $LASTEXITCODE")
            } elseif ($output -notmatch [regex]::Escape($version)) {
                $problems.Add("Osprey.exe --version reported '$output', not version $version")
            }
        }

        # Signatures: valid, by the release certificate, and timestamped
        if ($SignCertFile) {
            # The constructor, not X509CertificateLoader: that needs .NET 9, and PowerShell 7.4 runs on .NET 8
            $expected = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path -LiteralPath $SignCertFile).Path).Thumbprint
            $uninstaller = if (Test-Path $uninstallKey) { (Get-ItemProperty $uninstallKey).UninstallString.Trim('"') } else { $null }
            foreach ($file in @($exe, $uninstaller, $Setup)) {
                if (-not $file -or -not (Test-Path -LiteralPath $file)) { continue }
                $signature = Get-AuthenticodeSignature -LiteralPath $file
                $leaf = Split-Path -Leaf $file
                if ($signature.Status -ne 'Valid') {
                    $problems.Add("${leaf}: signature status $($signature.Status)")
                } elseif ($signature.SignerCertificate.Thumbprint -ne $expected) {
                    $problems.Add("${leaf}: signed by certificate $($signature.SignerCertificate.Thumbprint), not $expected")
                } elseif (-not $signature.TimeStamperCertificate) {
                    $problems.Add("${leaf}: signed but not timestamped")
                } else {
                    Write-Host "Verified ${leaf}: signed by $($signature.SignerCertificate.Subject.Split(',')[0]), timestamped"
                }
            }
        }
    }
}
finally {
    # Uninstall whatever happened above. Inno's uninstaller relaunches itself from %TEMP% and the
    # first process exits at once, so wait for both the uninstall entry and the files to go: the
    # entry can be removed while files are still being deleted.
    if (Test-Path $uninstallKey) {
        $uninstaller = (Get-ItemProperty $uninstallKey).UninstallString.Trim('"')
        Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
        $deadline = (Get-Date).AddMinutes(3)
        while (((Test-Path $uninstallKey) -or (Test-Path (Join-Path $installDir 'Osprey.exe'))) -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 500
        }
    }
}

if (Test-Path $uninstallKey) {
    $problems.Add('The uninstaller did not remove the uninstall entry within 3 minutes')
}
if (Test-Path (Join-Path $installDir 'Osprey.exe')) {
    $problems.Add("The uninstaller left Osprey.exe in $installDir")
}
if ($problems.Count -eq 0) {
    # Keep the install log only when something failed, to read
    Remove-Item -LiteralPath $installDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $log -Force -ErrorAction SilentlyContinue
}
if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Host "  $_" }
    Write-BuildProblem ("Osprey installer test failed: " + ($problems -join '; '))
}
Write-Host "Osprey installer test passed: installed, ran, $(if ($SignCertFile) { 'signatures verified, ' })uninstalled"
exit 0

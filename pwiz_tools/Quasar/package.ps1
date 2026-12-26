<#
.SYNOPSIS
    Package Quasar as one self-contained executable per platform.

.DESCRIPTION
    Publishes Quasar.csproj for each runtime identifier as a single self-contained file:
    Quasar.exe holds Quasar, Quasar Search, Osprey's Percolator, the .NET runtime and the pwiz
    readers, with the vendor readers when -IAgreeToVendorLicenses is given. The single-file
    settings live in Quasar.csproj (they apply to a runtime-specific publish). The executable
    unpacks its bundle on first run, so the vendor readers find their native libraries as they
    would in a folder install.

    Each package is a folder <OutputDir>\Quasar-<version>-<rid>\ holding Quasar.exe (Quasar on
    Linux), the third-party notices and, with the vendor readers, the vendor EULAs. The script
    then runs the packaged executable on a small Thermo .raw from pwiz's vendor test data, so a
    package whose vendor readers cannot load fails here and not on a user's data: a candidate
    search of that run against one protein, with the Quasar Search test data's FASTA and
    configuration.

.PARAMETER Rid
    Runtime identifiers to package. Default win-x64. linux-x64 builds without the native vendor
    readers (only Thermo's managed reader works there).

.PARAMETER Configuration
    Debug or Release. Default Release.

.PARAMETER OutputDir
    Where the package folders go. Default <script folder>\dist (gitignored).

.PARAMETER IAgreeToVendorLicenses
    Build the vendor readers in, accepting their licenses (the EULA.*.txt files under
    pwiz\data\vendor_readers, copied into the package). Without it Quasar reads mzML only.

.PARAMETER IncludePdb
    Keep the .pdb beside the executable.

.EXAMPLE
    pwsh -File pwiz_tools/Quasar/package.ps1 -IAgreeToVendorLicenses
#>
param(
    [string[]]$Rid = @('win-x64'),
    [ValidateSet('Debug', 'Release')] [string]$Configuration = 'Release',
    [string]$OutputDir,
    [switch]$IAgreeToVendorLicenses,
    [switch]$IncludePdb
)

$ErrorActionPreference = 'Stop'
$scriptRoot = $PSScriptRoot
$repoRoot = (Resolve-Path (Join-Path $scriptRoot '..\..')).Path
$csproj = Join-Path $scriptRoot 'Quasar\Quasar.csproj'
if (-not $OutputDir) {
    $OutputDir = Join-Path $scriptRoot 'dist'
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

foreach ($r in $Rid) {
    $stage = Join-Path $OutputDir "Quasar-$r"
    if (Test-Path $stage) {
        Remove-Item $stage -Recurse -Force
    }

    Write-Host "Publishing Quasar for $r ($Configuration, self-contained single file)" -ForegroundColor Cyan
    $publishArgs = @('publish', $csproj, '-c', $Configuration, '-f', 'net10.0', '-r', $r,
        '-p:Platform=x64', '-o', $stage, '-v', 'minimal', '--nologo')
    if ($IAgreeToVendorLicenses) {
        $publishArgs += '-p:IAgreeToVendorLicenses=true'
    }
    & dotnet @publishArgs | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Publishing Quasar for $r failed (exit $LASTEXITCODE)"
        exit $LASTEXITCODE
    }

    $exeName = if ($r -like 'win-*') { 'Quasar.exe' } else { 'Quasar' }
    $exe = Join-Path $stage $exeName
    if (-not (Test-Path $exe)) {
        Write-Error "No $exeName in $stage"
        exit 3
    }
    if (-not $IncludePdb) {
        Get-ChildItem -Path $stage -Filter *.pdb -ErrorAction SilentlyContinue | Remove-Item -Force
    }
    # Anything else the publish left beside the executable means the bundle is not single-file.
    $extra = @(Get-ChildItem -Path $stage -File | Where-Object { $_.Name -ne $exeName -and $_.Extension -ne '.pdb' })
    if ($extra.Count -gt 0) {
        Write-Error ("The publish left files beside {0}: {1}" -f $exeName, (($extra | Select-Object -ExpandProperty Name) -join ', '))
        exit 3
    }

    Copy-Item (Join-Path $scriptRoot 'Quasar.Search\THIRD-PARTY-NOTICES.txt') (Join-Path $stage 'THIRD-PARTY-NOTICES.txt')
    if ($IAgreeToVendorLicenses) {
        Get-ChildItem (Join-Path $repoRoot 'pwiz\data\vendor_readers') -Filter 'EULA.*.txt' -Recurse -File |
            ForEach-Object { Copy-Item $_.FullName (Join-Path $stage $_.Name) -Force }
    }

    $version = & $exe --version
    if ($LASTEXITCODE -ne 0) {
        Write-Error "The packaged $exeName did not run (exit $LASTEXITCODE)"
        exit 3
    }

    # Smoke test the vendor readers from inside the bundle: a candidate search of a small Thermo .raw.
    if ($IAgreeToVendorLicenses -and $r -like 'win-*') {
        $raw = Join-Path $repoRoot 'pwiz\data\vendor_readers\Thermo\Reader_Thermo_Test.data\BSA-FT-HCD.raw'
        $testData = Join-Path $scriptRoot 'Quasar.Test\TestData\QuasarSearch'
        $smoke = Join-Path ([System.IO.Path]::GetTempPath()) ("quasar-package-smoke-" + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Force -Path $smoke | Out-Null
        try {
            # A DDA fragment of a few scans: too few to keep a candidate, so the check is the run
            # finishing, the reader's line reporting MS2 spectra read through the vendor SDK and the
            # candidate file written.
            $qsr = Join-Path $smoke 'smoke.qsr'
            $output = & $exe -i $raw -o $qsr -c (Join-Path $testData 'defaults.json') --fasta (Join-Path $testData 'Q99536.fasta') --threads 2 2>&1
            $exitCode = $LASTEXITCODE
            $readLine = @($output | Where-Object { "$_" -match 'Read \d+ MS1 and ([1-9]\d*) MS2 spectra' })
            if ($exitCode -ne 0 -or $readLine.Count -eq 0 -or -not (Test-Path $qsr)) {
                $output | Write-Host
                Write-Error "The packaged $exeName could not search $raw through the vendor reader (exit $exitCode)"
                exit 3
            }
        }
        finally {
            Remove-Item $smoke -Recurse -Force -ErrorAction SilentlyContinue
        }
        Write-Host "Vendor reader check passed on $(Split-Path -Leaf $raw)" -ForegroundColor Green
    }

    $named = Join-Path $OutputDir ("Quasar-{0}-{1}" -f ($version -replace '[^0-9.]', ''), $r)
    if (Test-Path $named) {
        Remove-Item $named -Recurse -Force
    }
    Move-Item $stage $named
    $size = (Get-Item (Join-Path $named $exeName)).Length / 1MB
    Write-Host ("Packaged {0}: {1} ({2:N0} MB)" -f $r, (Join-Path $named $exeName), $size) -ForegroundColor Green
}

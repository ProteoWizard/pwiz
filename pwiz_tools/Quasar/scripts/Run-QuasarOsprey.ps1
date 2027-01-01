<#
.SYNOPSIS
    Quasar on the library runs, then Osprey on every run with Quasar's candidates: one timed pipeline.

.DESCRIPTION
    1. Quasar searches the library runs (a gas-phase fractionation set, or a few representative runs)
       against the FASTA with the search configuration and writes <OutputDir>\quasar\candidates.qsr.
    2. Osprey predicts a library from the candidates, fine-tunes the prediction on its own search of
       the library runs (unless -NoTuning or -Model), and searches every run:
       <OutputDir>\osprey\osprey.blib (the result, for Skyline), osprey.predicted.blib (the library),
       osprey.model.zip (the tuned model).
    Each step's wall time goes to <OutputDir>\timing.tsv. Osprey checkpoints every phase, so a rerun
    resumes where it stopped; Quasar is skipped when its .qsr exists (delete it to search again).

.PARAMETER Runs
    The runs to search: .raw/.mzML files, folders of them, or a .txt list (one path per line).

.PARAMETER LibraryRuns
    The runs Quasar searches and Osprey tunes on, in the same forms as -Runs. Library runs that are
    not experiment runs (GPF) stay out of -Runs.

.PARAMETER Config
    Quasar's search configuration (Sage-style JSON); examples in scripts\configs.

.PARAMETER Fasta
    The FASTA, in place of the configuration's.

.PARAMETER OutputDir
    Where everything is written.

.PARAMETER CacheDir
    Osprey's spectra cache (about the size of each raw file). Default <OutputDir>\spectra-cache.

.PARAMETER Bin
    A folder staged by Build-QuasarOsprey.ps1 (holding Quasar\Quasar.exe and Osprey\Osprey.exe).
    Default: the newest under <Quasar folder>\dist. -QuasarExe and -OspreyExe override it.

.PARAMETER NoTuning
    Predict with the pretrained models; no fine-tuning.

.PARAMETER Model
    Predict with this tuned model (osprey.model.zip) instead of tuning.

.PARAMETER FragmentMz
    The fragment m/z range "low,high" for the predicted library (Osprey --lf-frag-mz-min/max), e.g.
    200,1960 from the MS2 scan range. Default Osprey's.

.PARAMETER OspreyArgs
    More Osprey arguments, appended as given.

.PARAMETER DryRun
    Print the commands without running anything.

.EXAMPLE
    pwsh -File scripts\Run-QuasarOsprey.ps1 -Runs D:\proj\RawFiles -LibraryRuns D:\proj\RawFiles\GPF `
        -Config scripts\configs\phospho-sty.json -Fasta D:\proj\human.fasta -OutputDir D:\proj\Quasar-Osprey `
        -FragmentMz 200,1960
#>
param(
    [Parameter(Mandatory)] [string[]]$Runs,
    [Parameter(Mandatory)] [string[]]$LibraryRuns,
    [Parameter(Mandatory)] [string]$Config,
    [string]$Fasta,
    [Parameter(Mandatory)] [string]$OutputDir,
    [string]$CacheDir,
    [string]$Bin,
    [string]$QuasarExe,
    [string]$OspreyExe,
    [int]$Threads = [Environment]::ProcessorCount,
    [switch]$NoTuning,
    [string]$Model,
    [ValidateSet('auto','hram','unit')] [string]$Resolution = 'auto',
    [string]$FragmentMz,
    [string[]]$OspreyArgs = @(),
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$quasarRoot = Split-Path -Parent (Split-Path -Parent $PSCommandPath)

function Get-RunFiles([string[]]$items, [string]$what) {
    $files = @()
    foreach ($item in $items) {
        if (Test-Path $item -PathType Container) {
            $files += Get-ChildItem $item -File | Where-Object { $_.Extension -in '.raw', '.mzML' } |
                Sort-Object Name | ForEach-Object FullName
        } elseif ($item -like '*.txt') {
            $files += Get-Content $item | Where-Object { $_.Trim() } | ForEach-Object { $_.Trim() }
        } elseif (Test-Path $item -PathType Leaf) {
            $files += (Resolve-Path $item).Path
        } else {
            throw "Not a run, folder or list: $item"
        }
    }
    if ($files.Count -eq 0) {
        throw "No $what found in $($items -join ', ')"
    }
    foreach ($file in $files) {
        if (-not (Test-Path $file)) {
            throw "Missing $($what): $file"
        }
    }
    return $files
}

function Write-Timing([string]$step, [datetime]$start, [int]$exitCode) {
    $end = Get-Date
    $timing = Join-Path $OutputDir 'timing.tsv'
    if (-not (Test-Path $timing)) {
        "step`tstart`tend`tseconds`texit" | Set-Content $timing -Encoding utf8
    }
    $seconds = [int]($end - $start).TotalSeconds
    "$step`t$($start.ToString('yyyy-MM-dd HH:mm:ss'))`t$($end.ToString('yyyy-MM-dd HH:mm:ss'))`t$seconds`t$exitCode" |
        Add-Content $timing -Encoding utf8
    Write-Host "== $step done: $seconds s, exit $exitCode"
}

function Invoke-Step([string]$step, [string]$exe, [string[]]$arguments, [string]$stdout, [string]$stderr) {
    Write-Host "== $step"
    Write-Host "$exe $($arguments -join ' ')"
    if ($DryRun) {
        return
    }
    $start = Get-Date
    & $exe @arguments > $stdout 2> $stderr
    $exitCode = $LASTEXITCODE
    Write-Timing $step $start $exitCode
    if ($exitCode -ne 0) {
        throw "$step failed with exit code $exitCode; see $stderr"
    }
}

# The programs: a staged build, or the given paths.
if (-not $QuasarExe -or -not $OspreyExe) {
    if (-not $Bin) {
        $Bin = Get-ChildItem (Join-Path $quasarRoot 'dist') -Directory -Filter 'quasar-osprey-*' -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
        if (-not $Bin) {
            throw 'No staged build: run scripts\Build-QuasarOsprey.ps1 first, or pass -Bin, -QuasarExe and -OspreyExe.'
        }
    }
    if (-not $QuasarExe) {
        $QuasarExe = Join-Path $Bin 'Quasar\Quasar.exe'
    }
    if (-not $OspreyExe) {
        $OspreyExe = Join-Path $Bin 'Osprey\Osprey.exe'
    }
}
foreach ($exe in @($QuasarExe, $OspreyExe)) {
    if (-not (Test-Path $exe)) {
        throw "Not found: $exe"
    }
}
if ($Model -and -not (Test-Path $Model)) {
    throw "Model not found: $Model"
}

$runFiles = Get-RunFiles $Runs 'runs'
$libraryFiles = Get-RunFiles $LibraryRuns 'library runs'
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
if (-not $CacheDir) {
    $CacheDir = Join-Path $OutputDir 'spectra-cache'
}
$quasarDir = Join-Path $OutputDir 'quasar'
$ospreyDir = Join-Path $OutputDir 'osprey'
$qsr = Join-Path $quasarDir 'candidates.qsr'
$runList = Join-Path $OutputDir 'runs.txt'
$libraryList = Join-Path $OutputDir 'library-runs.txt'
Write-Host "Quasar: $(& $QuasarExe --version | Select-Object -First 1)"
Write-Host "Osprey: $(& $OspreyExe --version | Select-Object -First 1)"
Write-Host "$($runFiles.Count) runs, $($libraryFiles.Count) library runs; output $OutputDir"
if (-not $DryRun) {
    foreach ($dir in @($OutputDir, $quasarDir, $ospreyDir, $CacheDir)) {
        New-Item -ItemType Directory -Force $dir | Out-Null
    }
    $runFiles | Set-Content $runList -Encoding utf8
    $libraryFiles | Set-Content $libraryList -Encoding utf8
    Copy-Item $Config (Join-Path $quasarDir 'search.json') -Force
}

# 1. Quasar: the library runs' candidates.
if (Test-Path $qsr) {
    Write-Host "== quasar: $qsr exists, skipped"
} else {
    $quasarArgs = @('-i') + $libraryFiles + @('-c', $Config, '-o', $qsr, '--threads', "$Threads")
    if ($Fasta) {
        $quasarArgs += @('--fasta', $Fasta)
    }
    Invoke-Step 'quasar' $QuasarExe $quasarArgs (Join-Path $quasarDir 'quasar.stdout.log') (Join-Path $quasarDir 'quasar.log')
}

# 2. Osprey: predict, fine-tune on the library runs, search every run.
$ospreyArgsAll = @('--input-list', $runList, '--precursors', $qsr,
    '-o', (Join-Path $ospreyDir 'osprey.blib'), '--output-dir', $ospreyDir, '--cache-dir', $CacheDir,
    '--rt-model', 'chronologer', '--resolution', $Resolution,
    '--run-fdr', '0.01', '--experiment-fdr', '0.01', '--protein-fdr', '0.01', '--threads', "$Threads", '--timestamp')
if ($Model) {
    $ospreyArgsAll += @('--model', $Model)
} elseif (-not $NoTuning) {
    # The lab's tuning rules (ai/scripts/CarafeSharp/Run-CarafeSharpWorkflow.ps1).
    $ospreyArgsAll += @('--training-input-list', $libraryList,
        '--cor', '0.8', '--n-ion-min', '2', '--c-ion-min', '2', '--nf', '4', '--min-n', '4', '--valid', '--tf', 'all')
}
if ($FragmentMz) {
    # A string, not [double[]]: pwsh -File hands "200,1960" over as one value.
    $range = $FragmentMz -split '[,\s]+' | Where-Object { $_ }
    $low = 0.0
    $high = 0.0
    if ($range.Count -ne 2 -or -not [double]::TryParse($range[0], [ref]$low) -or -not [double]::TryParse($range[1], [ref]$high) -or $low -ge $high) {
        throw "-FragmentMz takes two values, low,high: $FragmentMz"
    }
    $ospreyArgsAll += @('--lf-frag-mz-min', "$low", '--lf-frag-mz-max', "$high")
}
$ospreyArgsAll += $OspreyArgs
Invoke-Step 'osprey' $OspreyExe $ospreyArgsAll (Join-Path $ospreyDir 'osprey.stdout.log') (Join-Path $ospreyDir 'osprey.log')
if (-not $DryRun) {
    Write-Host "Result: $(Join-Path $ospreyDir 'osprey.blib'); timing: $(Join-Path $OutputDir 'timing.tsv')"
}

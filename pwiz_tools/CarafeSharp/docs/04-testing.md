# 04. Building and testing

How to build CarafeSharp on the CPU or CUDA, on Windows or Linux, where the test data comes from, and
what each test pass checks. Scripts: `build.ps1`, `build.sh` and `build.bat` in `pwiz_tools/CarafeSharp`.
The data packages are listed in `testdata.json`, which the tests and the packaging script both read.

---

## Building

| Platform | Command | Notes |
|---|---|---|
| Windows | `pwsh -File build.ps1` or `build.bat` | Needs PowerShell 7 and the .NET SDK that `global.json` names. |
| Linux, WSL2 | `./build.sh` | Installs what is missing without root: the SDK into `~/.dotnet` (through `scripts/ensure-dotnet.sh`) and PowerShell as a dotnet global tool. Under WSL2 it adds `/usr/lib/wsl/lib`, where the NVIDIA driver's CUDA libraries live, to the library path. Every argument passes through to `build.ps1`. |

`build.ps1` builds `CarafeSharp.sln` (Release, x64) and runs the tests. Its options:

| Option | Effect |
|---|---|
| `-Configuration Debug` | Debug build. |
| `-Torch cuda` | The CUDA 12.8 libtorch (about 4 GB of native files) instead of the CPU one; runs the `Cuda` test category. |
| `-NoTests`, `-NoBuild` | Build only, or test the existing build. |
| `-TestName <text>` | Run the tests whose name contains the text, whatever their category. |
| `-TestCategory <name>` | Run one category (`FullParity`, `Astral`, `Cuda`). |
| `-RequireData` | Fail when any test did not run (see "Test data"). |
| `-Coverage` | Run the tests under dotCover and print each assembly's statement coverage (Windows). |
| `-TeamCity` | TeamCity service messages; imports the test results and coverage. |

The CPU build writes to `bin` and `obj`, the CUDA build to `bin-cuda` and `obj-cuda`, so switching backends
does not recopy libtorch. `ai/scripts/CarafeSharp/Build-CarafeSharp.ps1` goes through `build.ps1` and adds
the CRLF fix and the ReSharper inspection.

The pretrained AlphaPeptDeep models (Carafe 2.2's own, pinned by SHA-256) are committed in
`models/alphapeptdeep-v1` and copied beside the executable, so a fresh clone needs no download. The lookup
order is in `models/alphapeptdeep-v1/README.md`.

## GPUs

CarafeSharp uses TorchSharp 0.106 with libtorch 2.10 built for CUDA 12.8. Its `torch_cuda` library holds
kernels for compute capabilities 7.0, 7.5, 8.0, 8.6, 9.0, 10.0 and 12.0, and no PTX:

| Runs | Does not run |
|---|---|
| Volta (7.0), Turing (7.5), Ampere (8.0, 8.6), Ada (8.9) and Orin (8.7) on the 8.6 kernels, Hopper (9.0), Blackwell (10.0, 12.0) | Maxwell and Pascal (5.x, 6.x); AMD, Intel and Apple GPUs |

- **Driver:** NVIDIA release 570 or later. No CUDA toolkit is needed.
- **Preflight:** `build.ps1 -Torch cuda` reads `nvidia-smi` before the 4 GB download. It stops if the
  first GPU (the one libtorch uses; `CUDA_VISIBLE_DEVICES` picks another) is older than compute 7.0 or the
  driver is older than 570, and says which.
- **Fallback:** at run time `--device gpu` falls back to the CPU, as Carafe does, and logs why.
- **Tested hardware:** a GeForce GTX 1650 (Turing, 7.5, 4 GB) and an RTX 4000 Ada (8.9, 20 GB) under Windows. `build.sh` and the test passes
  have not yet been verified on Linux or WSL2.

## Test data

The parity tests compare CarafeSharp with Carafe 2.2.0 reference runs, which are too large for the
repository. They come as zips with one top folder each:

| Package | Holds | Extracted | Tests |
|---|---|---|---|
| `carafesharp-testfiles-v1` | Stellar Carafe runs (libraries, predictions, digests, fine-tuned models), 12 stage-1 builds, small library references | 1.5 GB zip, 5.6 GB extracted | the parity script, `regression.ps1` |
| `carafesharp-testfiles-astral-v1` | the Astral Carafe run | 4.8 GB zip, 22 GB extracted | the parity script's `-Dataset Astral` |
| `carafesharp-export-v1` | Osprey's training export of the Stellar run, searching Carafe's starting library | 67 MB zip, 67 MB extracted | the parity script (masking) |
| `carafesharp-export-v2` | Osprey's training export of the Stellar run, searching CarafeSharp's Chronologer starting library | 60 MB zip, 60 MB extracted | `regression.ps1` |
| `carafesharp-export-astral-v2` | Osprey's training export of the Astral run, searching CarafeSharp's Chronologer starting library | 144 MB zip, 144 MB extracted | `regression.ps1 -Dataset Astral` |

The zips are in the PanoramaWeb perftests folder beside the Osprey test files,
<https://panoramaweb.org/_webdav/MacCoss/software/%40files/perftests/>, and anyone can download them.
`testdata.json` has each one's URL, size and SHA-256. The export packages hold format 2 exports of the
Stellar `_21` and Astral `_55` runs, each a search of a starting library built from its test-files package's
train FASTA and pairing manifest; each README records the commands:
- `carafesharp-export-v1`: Osprey #4708 read the .raw and searched Carafe's own starting library, whose
  AlphaPeptDeep RT plateaus at the end of the gradient: it found no precursor past 19.8 min (#4759). Masking
  parity compares it with Carafe's training on the same search.
- `carafesharp-export-v2` and `carafesharp-export-astral-v2`: Osprey (#4717's, built with the vendor reader) read
  the same .raw files and searched CarafeSharp's starting library, which predicts RT with the pretrained
  Chronologer, as the CarafeSharp workflow does (`Run-CarafeSharpWorkflow.ps1` stages 2 and 3). Its exports from
  the vendor-peak-picked mzML of `osprey-testfiles-mzML-v2` were the same record for record. Stellar: 27,424 precursors
  (v1 22,761), 2,015 of them past 20 min; Astral: 98,142 (v1 86,886), 4,212 past 20 min. The goldens
  fine-tune on them, so they test the end of the gradient.

The packages go in `<Downloads>/Perftests/`, where the Skyline and Osprey perf tests keep theirs:
- `<Downloads>` is `SKYLINE_DOWNLOAD_PATH` when it is set, else the user's Downloads folder.
- Or set `CARAFESHARP_TESTDATA` to the folder that holds the package folders.

**Fetching and verifying:** `build.ps1 -TestData Fetch` (or `ai/scripts/CarafeSharp/Build-CarafeSharp.ps1
-TestData Fetch`) downloads the packages the run reads that are not there yet, before it builds:
- By default the Stellar packages (`testfiles`, `export`, `regression-export`, the `testCategory`-less
  entries of `testdata.json`), plus `-TestCategory`'s (`Astral` adds `astral` and `astral-export`);
  `-TestDataPackage all`, or a comma-separated list of ids, picks others. The default test pass itself
  reads none of them.
- Each zip is checked against its size and SHA-256 in `testdata.json` and kept beside the packages. A zip
  already there is checked rather than downloaded again, and downloaded again only if it is wrong.
- It is extracted to a temporary folder that is renamed into place when complete, and its files are then
  checked against its `MANIFEST.sha256`. A package folder already there is left alone.

`-TestData Verify` checks every file of the packages against their `MANIFEST.sha256`, a zip kept beside
them against `testdata.json`, and the committed `pretrained_models.zip` and Chronologer files
(`models/chronologer-20220601193755`) against their pins; it reads every file, so the Astral package
takes a few minutes. Either fails on any problem and names it.
`./build.ps1 -NoBuild -NoTests -TestData Fetch` only fetches. You can also download a zip from the page
above and extract it there yourself.

This works from Visual Studio or ReSharper too, where no script sets variables.

**Committed subsets.** Each full-size parity comparison has a twin on a committed subset of its packages,
which runs in the default pass and so on every commit, with no download. The zips are in `CarafeSharp.Test/TestData`, each under 5 MB,
holding package folders laid out as the full packages are, each with its `MANIFEST.sha256`. A test opens one
with `TestData.UseSubset`, which makes it the data root and ignores the variables below. The scripts that cut
them, byte-identically, are in `ai/scripts/CarafeSharp/SubsetData` (its README has the rules).

| Zip | Size | Holds | Tests |
|---|---|---|---|
| `LibraryParitySubset.zip` | 3.4 MB | about 1,000 precursors of each of 5 reference runs (Stellar initial and new, nocut, trypsin, varmod), whole FASTA record groups with their rows, re-indexed fragments and trimmed .blibs | `TestLibraryParitySubset`, `TestPretrainedPredictionsMatchCarafeSubset` |
| `TrainingParitySubset.zip` | 4.0 MB | Carafe's training tables with intensities kept for the held-out spectra only, and 1/20 of the sequences of `carafesharp-export-v1` | `TestFineTuneMatchesCarafeSubset`, `TestMaskingAgreesWithCarafeSubset` |
| `Stage1Inputs.zip` | 1.9 MB | the stage-1 input FASTAs and the expected SHA-256 of each output: 3 signatures and 10 of the 12 builds | `TestSubsetFastaBuildsMatchCarafe` |
| `RegressionSubset.zip` | 4.2 MB | 1/15 of the peptide forms of the Stellar export (`carafesharp-export-v2`) and 1/500 of its pair groups | `TestRegressionSubset` (see "Regression") |

What stays download-only: prediction with Carafe's fine-tuned models (16 MB of weights, which do not
compress), the two builds that need the 14 MB mouse FASTA, the full fine-tune of
`CARAFESHARP_FINETUNE_FULL`, and the full-scale versions of every check, which the parity script runs
(see "Full-size parity").

**What the tests do with the data:**
- **Nothing present:** with no package and no variable set, a full-scale parity test run on its own
  (`-TestName`, or from Visual Studio) is Inconclusive. The default pass leaves them out.
- **Anything present:** once any data is there, a missing file fails, naming its path. So does a package
  folder without `MANIFEST.sha256`, the checksum list that is the zip's last entry; an extraction that
  stopped part way has none. An item a test reads with no data of its own fails too, as does a variable
  that names no path or a missing one.
- **`-RequireData`:** `dotnet test` reports Inconclusive as a pass, so `build.ps1 -RequireData` counts the
  outcomes and fails on any test that did not run.
- **Paths:** Carafe's own files (`.carafe.sig`, `parameter.txt`, logs) are packaged byte for byte and name
  paths on the machine that made them. The tests find each one's copy in the package: the copy that
  matches the longest part of the recorded path, never a file outside the package. Our own stage-1
  `command.txt` files use a `{DATA}/` prefix for the package's top folder.

Each item also has a variable that replaces the package's copies with folders of its own, several
separated by `;` (`:` on Linux):

| Variable | Replaces |
|---|---|
| `CARAFESHARP_CARAFE_REFERENCE` | pretrained-library runs |
| `CARAFESHARP_CARAFE_FINETUNED` | fine-tuned-library runs |
| `CARAFESHARP_LIBRARY_REFERENCES` | small library references |
| `CARAFESHARP_STAGE1_REFERENCE`, `CARAFESHARP_STAGE1_BUILDS` | stage-1 references and builds |
| `CARAFESHARP_OSPREY_TRAINING_EXPORT` | training exports |
| `CARAFESHARP_PRETRAINED_MODELS` | the pretrained archive |
| `CARAFESHARP_CHRONOLOGER_MODEL` | the Chronologer folder: a folder holding both pinned files (a set variable naming a missing folder fails rather than falling back) |

`ai/scripts/CarafeSharp/New-CarafeSharpTestData.ps1` builds the zips from `testdata.json`. A published
package is never republished under the same name, because extraction never overwrites; a change gets a
new version.

## Test passes

| Pass | Command | Tests | Time (i9-14900) |
|---|---|---|---|
| CPU | `build.ps1` | every test outside the `Cuda`, `Astral`, `Regression` and `FullParity` categories, none skipped or inconclusive, with no test data: the subset parity twins and `TestRegressionSubset` run | about 2 min |
| Full-size parity | `scripts/Compare-CarafeParity.ps1 [-Dataset Astral\|All]` | the `FullParity` category, 8 on the Stellar packages, or the `Astral` category, 4 on the Astral package (see "Full-size parity") | Stellar about 4 min, Astral about 4 min, after the fetch |
| CUDA | `build.ps1 -Torch cuda` | the `Cuda` category: pretrained predictions on the GPU against the CPU, and the subset fine-tuned twice on the GPU | about 2 min |
| Regression | `regression.ps1 [-Dataset Astral]` | the `Regression` category: a fine-tune and library against the golden (see "Regression") | Stellar 12 min, Astral about 36 min on the CPU |

- **CUDA:** the pass sets `CARAFESHARP_REQUIRE_CUDA=1`, so a GPU test that finds no usable GPU fails
  instead of passing untested. The GPU and CPU predictions agree within 3e-5 in intensity and 5e-5 in
  normalized RT, a few times what was measured. `TestRegressionSubsetRepeatsOnGpu` requires two GPU
  fine-tunes of the subset to be the same bytes (see "Reproducibility").

## Continuous integration

CarafeSharp has no TeamCity configuration of its own: Osprey's build it, since it trains the libraries Osprey
searches, and their scripts are in the repository (`pwiz_tools/Osprey`).
- **Every commit** (`tcbuild.bat`, Osprey Windows .NET; `tcbuild.sh`, Osprey Linux .NET): `build.ps1 -TeamCity`
  after Osprey's, with dotCover on Windows. No test data: the committed subsets and `TestRegressionSubset` run, and
  nothing is skipped. It adds about 1.5-2 min on TCA1 or Linux, and about 5 min on a slower
  Windows cloud agent. `scripts/misc/vcs_trigger_and_paths_config.py` routes `pwiz_tools/CarafeSharp` (and
  `Shared/Lib/Parquet`) changes to both configs.
- **Nightly** (`tctest.bat`, Osprey Windows .NET Perf/Regression, after Osprey's lanes): `tcregression.ps1` runs
  `build.ps1 -NoTests -TestData Fetch` for the packages `regression.ps1` reads, `regression.ps1 -Dataset Stellar`,
  and `regression.ps1 -Dataset StellarSubset` twice, whose models and training tables must be the same bytes (a
  rerun on the agent repeats). Its test data goes in `<Downloads>/Perftests/carafesharp`, not the default folder.
- **Not on TeamCity:** the full-size parity comparisons (see "Full-size parity").

## Full-size parity

The full-size comparisons with Carafe 2.2.0 are a developer-run check, not a test pass: no TeamCity
configuration runs them, as none runs Osprey's comparison with its Rust version. Run them after a change to
what they compare (peptidoforms, fragment m/z, library assembly, prediction, fine-tuning, the stage-1
FASTA builds, masking); their subset twins catch most regressions on every commit, and these confirm it on
every precursor of the reference runs.

```
pwsh -File scripts/Compare-CarafeParity.ps1                    # the 8 Stellar comparisons
pwsh -File scripts/Compare-CarafeParity.ps1 -Dataset All       # and the 4 Astral ones
pwsh -File scripts/Compare-CarafeParity.ps1 -NoBuild -TestName FineTune
pwsh -File scripts/Compare-CarafeParity.ps1 -Torch cuda        # the same on the GPU
```

The script fetches the packages the comparisons read (`build.ps1 -TestData Fetch`, so the zips are checked
against `testdata.json` and the files against each `MANIFEST.sha256`), builds, runs the `FullParity` category
(or `Astral`) with `-RequireData`, so a comparison that did not run fails, and prints each comparison's outcome,
time and failure message, then `OVERALL: PASS` or `FAIL` with exit code 0 or 1. Each dataset's results are
kept as `TestResults/CarafeParity-<Dataset>-<cpu|cuda>.trx`, and every report line names the backend.

**`-Torch cuda`** builds the CUDA libtorch (`build.ps1 -Torch cuda`, with its GPU and driver preflight) and
runs the same comparisons with `CARAFESHARP_REQUIRE_CUDA=1`, under which `TestData.ComparisonDeviceName` puts
every prediction and fine-tune on the GPU and fails a comparison whose GPU is not usable, rather than letting
it pass on the CPU. It is a passing gate that pins today's GPU behavior (`GpuParity.cs`):

- **Self-consistency, zero tolerance.** Each prediction comparison (predictions and predicted library, Stellar
  and Astral) predicts twice in-process and requires every RT and fragment value, and the library TSV, to be
  bit-identical; it also compares with the outputs the previous CUDA run saved in
  `TestResults/CarafeParity-Outputs-cuda-<GPU>-<driver>`, and saves them, once the comparison has passed, when
  there are none. Any difference fails. Delete the folder to re-baseline after a change meant to move the GPU
  outputs (turning TF32 off was one: a folder saved before it holds TF32 outputs).
- **The CPU limits, pinned only where a GPU residual remains.** Two values are beyond their CPU limits on the
  GPU (below); each has a GPU pin beside it in the test (measured value, date and GPU in the comment). It
  passes while it stays under the pin and fails beyond it, so the pin is a regression check of the GPU path.
  Every other value, MS2 included, is held to the CPU limit on the GPU too.
- **The delta is reported.** Each value a pin decided prints under its comparison, for example
  `GPU pinned: RT max|diff| 2.34E-006 rt_norm (CPU limit 2E-06; GPU pin 3E-06)`, and the summary reads
  `OVERALL: PASS (GPU pinned: RT differs from Carafe beyond the CPU limits by up to ...; see docs/04-testing.md)`.

**GPU parity.** Carafe 2.2.0 wrote the reference values on CUDA (torch 2.5.1), but neither backend reproduces
them bit for bit: libtorch versions and kernels round differently. CarafeSharp turns TF32 off on CUDA
(`TorchDevice.DisableTf32`, the equivalent of `torch.backends.cuda.matmul.allow_tf32 = False` and
`torch.backends.cudnn.allow_tf32 = False`), so the GPU computes in float32 as the CPU does and the two give
about the same library; `NVIDIA_TF32_OVERRIDE=0` is no longer needed. Fine-tuning on the GPU is in float32
too, with cuDNN restricted to its deterministic convolution algorithms (`TorchDevice.DeterministicCuDnn`, the
equivalent of `torch.backends.cudnn.deterministic = True`, which TorchSharp 0.106 lacks, so `LibTorchContext`
sets it in libtorch's own context). Without it, two float32 GPU fine-tunes of the same data gave different RT
models (`TestRegressionSubsetRepeatsOnGpu` failed 4 of 4 times, and 2 of 2 in the 2026-11-06 control); with
it they repeat byte for byte, and fine-tuning was no slower than with TF32 (see "Reproducibility").
Measured 2026-11-04 on an RTX 4000 Ada
(driver 596.71) and an i9-14900, libtorch 2.10.0, largest difference from Carafe over the reference folders:

| Comparison (CPU limit) | CPU | CUDA, TF32 off (CarafeSharp) | CUDA, TF32 on (libtorch's default, before) |
|---|---|---|---|
| Stellar predictions, MS2 (1.5e-5) | 6.3e-6 | 6.1e-6 | 6.1e-6 |
| Stellar predictions, RT in rt_norm (2e-6) | 2.4e-7 | 1.6e-6 | 1.0e-4 |
| Stellar predictions, iRT (5e-4) | 3.5e-5 | 2.7e-4 | 1.5e-2 |
| Stellar predicted library, TSV RT (0.011 min) | 0.01 | 0.01 | 0.77, `carafe_main_varmod`; 0.03-0.04 elsewhere |
| Stellar predicted library, .blib RT (1e-3 min) | 3.2e-4 | 7.4e-3, `carafe_main_varmod` (pin 9.3e-3); 9.4e-4 elsewhere | 0.76, `carafe_main_varmod`; 0.03-0.04 elsewhere |
| Astral predictions, MS2 (1.5e-5) | 2.6e-6 | 2.1e-6 | 2.1e-6 |
| Astral predictions, RT in rt_norm (2e-6) | 3.3e-7 | 2.3e-6 (pin 3e-6) | 1.3e-4 |
| Astral predictions, iRT (5e-4) | 4.9e-5 | 3.9e-4 | 2.1e-2 |
| Astral library, TSV RT (0.011 min) | 0.01 | 0.01 | 0.10 |

All 12 comparisons pass on CUDA, and every GPU prediction repeated bit for bit, in-process and across runs
(19 of 19 checks in each of six runs, which also matched the outputs of an earlier run under
`NVIDIA_TF32_OVERRIDE=0`). TF32, which libtorch enables by default for cuDNN convolutions and LSTMs on Ampere
and newer GPUs, rounds to a 10-bit mantissa and caused nearly all of the GPU's RT delta. Turning it off cost
nothing measurable on this RTX 4000 Ada: in a same-session A/B of this change against the build before it,
two runs each, TF32 off took 0.98 to 1.06 times the TF32 time per comparison (1.00 for both predicted
libraries, 0.99 and 1.00 for their GPU prediction; an earlier A/B with `NVIDIA_TF32_OVERRIDE=0` gave 0.91 to
1.05). Two residuals remain beyond the CPU limits and are pinned: Astral RT (2.3e-6 against 2e-6) and the `carafe_main_varmod` .blib RT (7.4e-3 min against 1e-3; the CPU's is 3.2e-4).
Both are float32 rounding, not a TF32 remnant: the GPU's float32 kernels add the same products in another
order than the CPU's, and the last bits differ. Neither changes a TSV value beyond its 0.01 min precision.

| Comparison (`FullParity`) | Checks | Subset twin, every commit |
|---|---|---|
| `TestPeptideFormsMatchCarafe` | peptidoforms and precursor m/z | `TestLibraryParitySubset` |
| `TestFragmentMzMatchesCarafe` | fragment m/z against Carafe's float32 values | `TestLibraryParitySubset` |
| `TestLibraryAssemblyMatchesCarafe` | library rows assembled from Carafe's own predictions | `TestLibraryParitySubset` |
| `TestPredictedLibraryMatchesCarafe` | the predicted library and .blib, end to end | `TestLibraryParitySubset` |
| `TestPredictionsMatchCarafe` | pretrained and fine-tuned MS2 and RT predictions | `TestPretrainedPredictionsMatchCarafeSubset` |
| `TestFineTuneMatchesCarafe` | fine-tuning on Carafe's training tables | `TestFineTuneMatchesCarafeSubset` |
| `TestFullFastaBuildsMatchCarafe` | the 12 stage-1 entrapment FASTA builds | `TestSubsetFastaBuildsMatchCarafe` |
| `TestMaskingAgreesWithCarafe` | Osprey export masking against Carafe's training | `TestMaskingAgreesWithCarafeSubset` |
| `TestPhosphoFineTuneMatchesCarafe` | fine-tuning the neutral-loss channels (below) | none; needs a Carafe 3 phospho run |
| `TestPhosphoPredictionMatchesCarafe` | predicting them (below) | none; needs a Carafe 3 phospho run |

The Stellar comparisons compare every precursor. The Astral run is ten times larger, so its two whole-set
checks compare one hash partition of the precursor keys, a sixteenth, the same on both sides.
`CARAFESHARP_FULL_PARITY=1` compares them all, at about 13 GB of memory.

## Phosphorylation mode against a Carafe phospho run

The comparisons above pin GENERAL mode against the Carafe 2.2.0 reference packages. Phosphorylation mode
is compared separately, against a whole Carafe 3 run of the lab's own data, because no packaged reference
predicts neutral-loss ions. Two tests read one folder, named by `CARAFESHARP_CARAFE_PHOSPHO`:

```
$env:CARAFESHARP_CARAFE_PHOSPHO = "<a Carafe -mode phosphorylation library folder>"
$env:CARAFESHARP_FINETUNE_FULL = "1"   # the fine-tune too; about 30 minutes on a CPU
pwsh -File ../../ai/scripts/CarafeSharp/Build-CarafeSharp.ps1 -RunTests -TestName TestPhospho
```

The reference measured below is the SEA-AD run made with Carafe 3.0.0.20261106
(`-mode phosphorylation -ptm_site_prob 0.75 -ptm_site_qvalue 0.01 -rt_backend rtfoundation -device cpu`,
NCE 27, instrument Astral). The variable takes several folders separated by `;`, and a GENERAL-mode
Carafe 3 run reads here too, which is what makes the control below possible.

**Both tests train and predict on Carafe's own training set**, which Carafe leaves in its library folder
(`psm_pdv.txt`, `fragment_intensity_df.tsv`, `fragment_intensity_valid.tsv`). That is deliberate. Carafe
trains from a DIA-NN report and drops phosphopeptides its site-localization filters reject; CarafeSharp
trains from Osprey's export and has not ported those filters, so a model fine-tuned from CarafeSharp's own
search would be a different model of a different training set, and a library difference could not be
attributed. Reading Carafe's tables holds the search, the PSMs, the matched intensities and the mask
fixed, so what is left to differ is the model and the prediction.

**`TestPhosphoFineTuneMatchesCarafe`** fine-tunes on those tables and compares with
`model_evaluation_metrics.json`. On the reference run, 31,376 training PSMs:

- the held-out split is exactly Carafe's - 856 spectra, all 73,608 fragment values equal to 1e-12, over
  all eight columns;
- the pretrained model, modloss branch unmasked, scores what Carafe reports for it to 2e-4:
  PCC 0.9562, COS 0.9591, SA 0.8174, SPC 0.8504, both sides;
- a full fine-tune reaches PCC 0.9764, COS 0.9777, SA 0.8653, SPC 0.8847 against Carafe's 0.9766, 0.9777,
  0.8652, 0.8841. Two independent fine-tunes differ in dropout and shuffling, so this is statistical:
  `FINETUNED_MS2_TOLERANCE` is 0.01 and the worst of the four is 0.0006.

**`TestPhosphoPredictionMatchesCarafe`** predicts from that run's own fine-tuned weights and compares with
the library it wrote, over all eight columns. It reports the worst value of each column, and of each kind
of precursor, because only a phosphopeptide has a neutral loss to predict and a wrong loss branch would
show up in that class alone. On the reference run, 4,086 precursors and 214,288 values:

| Class | Precursors | Lossless max | Lossless p99.9 | Loss max | Loss p99.9 |
|---|---|---|---|---|---|
| Without phospho | 2,293 | 5.75E-005 | 2.40E-005 | **0.000E+000** | 0.000E+000 |
| With phospho | 1,793 | 1.24E-004 | 3.33E-005 | 2.39E-004 | 3.05E-005 |

"Lossless" is the four ordinary columns (`b_z1`, `b_z2`, `y_z1`, `y_z2`); "loss" is the four that carry
the same fragment after H3PO4 leaves it. Three things to read from the table:

- **Every non-phosphopeptide's loss columns match Carafe exactly** - 61,404 values, difference zero, not
  within a tolerance. That is alphabase's importance gating holding against real Carafe output: only
  `Phospho@S` and `Phospho@T` carry a modloss mass, and where no loss reaches a position the column is a
  hard zero rather than the lossless m/z. It also means phosphorylation mode leaves a non-phosphopeptide's
  spectrum untouched, which is what makes the mode safe on a mixed library.
- **For phosphopeptides the loss columns are no worse than their own lossless ions**, 2.39E-004 against
  1.24E-004 at the maximum and indistinguishable at the 99.9th percentile. The comparison is within the
  same peptides on purpose: it holds the molecules fixed, so it measures the branch rather than the fact
  that phosphopeptides take a different path through the model.
- **Phosphopeptides differ about twice as much as the rest on LOSSLESS ions.** That is not the branch
  leaking into them: `ModelMs2Bert` computes the lossless output first and only concatenates the modloss
  output to it, so unmasking cannot change those four columns.

**Why the bound is looser than general mode's.** `CARAFE3_MS2_MAX_DIFF` is 5E-004 where `MS2_MAX_DIFF` is
1.5E-005. The difference is the Carafe build, not the neutral-loss branch, and the GENERAL-mode Carafe 3
run of the same data is the control that says so: 1.284E-004 over four columns with no loss branch in the
model at all, against the phospho run's 2.388E-004 over eight. The error is spread across every column -
the worst lossless column, 1.244E-004, is as large as most loss columns. CarafeSharp predicts through
libtorch 2.10 and Carafe through torch 2.5.1, whose CPU kernels round differently; the pinned Carafe 2.2.0
packages keep the tight bounds, which this does not touch.

**What is not compared, and why.** Retention time. The reference run used `-rt_backend rtfoundation`,
Carafe 3's RT foundation network, which CarafeSharp has no loader for and no equivalent of - its choices
are Chronologer and AlphaPeptDeep. That routine also splits its held-out rows differently (1009 rows where
`TrainingSplit` caps at 1000), so even the row sets would not line up. `ReadsSameRtRows` detects the
backend from the run's `parameter.txt`, skips the RT comparisons and logs the reason, rather than leaving
a reader to assume RT was covered.

**One caveat worth carrying.** The reference run's training set holds 176 phosphopeptide PSMs out of
31,376 - unenriched SEA-AD brain, which yields few confident phosphopeptides. The loss channels were
fine-tuned on that slice, so the fine-tuned agreement rests on less evidence than the precursor counts
above suggest. The prediction comparison does not depend on it.

## Regression

`regression.ps1` fine-tunes on the packaged Osprey training export and predicts the final library, so it
depends on CarafeSharp alone, and compares the run with a golden kept in `regression.data/<dataset>`. It is
the gate on training and prediction. Osprey's export feeding CarafeSharp end to end is checked on Osprey's
side (see "Osprey's export feeding CarafeSharp" below).

`-Dataset StellarSubset` is the isolated leg on the committed `RegressionSubset.zip`, with no test data: 1,831
of the Stellar export's 27,424 precursors (1,672 peptide forms, enough for the KDE alignment) and 438 pair
groups, 1,896 library precursors. It takes about a minute, and `TestRegressionSubset` runs it in-process on
every commit, with the arguments its golden records, against `regression.data/stellar-subset`.

```
pwsh -File regression.ps1                                   # CPU run, compared with the golden
pwsh -File regression.ps1 -NoBuild -ExtraArgs "--cor 0.7"    # a sensitivity check, which must fail
pwsh -File regression.ps1 -CompareRun <run folder>          # compare an existing run again
pwsh -File regression.ps1 -Export <x.training.parquet>      # fine-tune on another export instead
pwsh -File regression.ps1 -CreateGolden                     # from a clean tree; -Force to replace
```

**The run.** The inputs come from the test data packages, by the rules the tests use: the training
export from `carafesharp-export-v2`, and the library FASTA and pairing manifest from `carafesharp-testfiles`
(`stellar/carafe-osprey-entrapment`). To keep a CPU run short, the library is predicted from a subset of
whole pair groups: the groups whose `peptide_pair_index` is a multiple of 50, each with its target,
entrapment target, decoy and entrapment decoy. The subset manifest is exactly those groups' rows and the
subset FASTA those peptides' records: 4,378 groups and 17,512 records of the 875,484, so the library
has a DecoyPairs table as a full one does. `-Dataset Astral` takes the export from
`carafesharp-export-astral-v2` and the FASTA and manifest from `carafesharp-testfiles-astral-v1`
(`astral/Carafe-Osprey-entrapment`): 27,820 groups and 111,322 records. Carafe's digest repeats 39
sequences across records, which is why there are 45 more records than distinct sequences. CarafeSharp runs once, `--tf all` with the library arguments
of the workflow's stage 4-5, so fine-tuning and prediction happen in one call. The library is not
rebuilt with `--model-dir`, because `meta.json` carries Carafe's default `lf_frag_mz_max` of 1800 while
the workflow predicts with 1960. A CPU run takes 20 to 35 minutes; each gets its own folder under
`CARAFESHARP_REGRESSION_WORKDIR` (default `TestResults/regression`), holding `out/`, the log, the subset,
`regression-run.json` and the comparator's `regression-report.txt`.

**The comparator** is `RegressionTest` (category `Regression`, left out of the default pass). It reads
the run folder from `CARAFESHARP_REGRESSION_RUN`, which `regression.ps1` sets, and is Inconclusive
without it. The calibrated tolerances decide pass or fail, on every machine and device. They are each at
least three times the largest spread seen across GPU repeats, CPU against GPU and Windows against Linux
(Stellar and Astral 2026-09-27; the subset 2026-10-13, over 4, 8 and 16 torch threads, two GPU runs and
Linux, its held-out sets being a tenth of Stellar's):

| Check | Pass when (Stellar, Astral) | Pass when (subset) |
|---|---|---|
| Input SHA-256 (export, FASTA, pairing, subset) | identical; otherwise the golden is of other inputs | the same |
| `use_finetuned_for_prediction` | identical | the same |
| Pretrained held-out metrics | MS2 within 1e-5, RT 4e-5 | MS2 1e-5, RT 6e-5 |
| Fine-tuned held-out metrics | COS and PCC within 1.5e-3, SA 6e-3, SPC 5e-3, RT R2 1e-4, RT MAE 5e-4 | COS 2e-3, PCC 4e-3, SA 7e-3, SPC 1.5e-2, RT R2 5e-4, RT MAE 1.5e-3 |
| Library precursor count, DecoyPairs row count | within 1e-4 of the golden's (at least 2) | the same |
| Library peak count | within 1% | within 2% |
| DecoyPairs pairs | each is a target and the decoy of its pair group (or the entrapment target and entrapment decoy), of one charge | the same |
| DecoyPairs targets | every target paired, its decoy written (the library keeps its pairs whole) | the same |
| Sampled precursors | one-sided only with at most 3 fragments; the same precursor m/z | the same |
| Sampled spectral cosine | median 0.99925, p5 0.991, p1 0.975 or more | median 0.998, p5 0.985, p1 0.955 |
| Sampled RT difference (minutes) | median 0.03, p95 0.10, p99 0.16 or less | median 0.09, p95 0.3, p99 0.5 |

- **Exact comparisons** (SHA-256 of the four training tables and of `ms2.safetensors` and `rt.safetensors`,
  the held-out metrics as numbers, and the library's content hash and counts) gate what must repeat:
  - **the training tables** are the same bytes on every system and device ("Reproducibility"), so they must
    match the golden's on every run but one on another export (`-Export`);
  - **the models, metrics and library** repeat only with the same training arithmetic, so they must match on
    the golden's environment (system, device, processor and torch thread count), in a process of its own as
    `regression.ps1` runs CarafeSharp, and are reported as SAME or DIFFERS elsewhere. A rerun on the golden's
    machine that does not reproduce it fails. `TestRegressionSubset` fine-tunes in the test process, after
    other tests, where the MS2 model can sum in another order, so it gates the training tables only.
- **The library content hash** is over one line per precursor, sorted: modified sequence, charge,
  precursor m/z, RT, and the fragments in m/z order, with fragment m/z, intensity and RT rounded to 1e-6.
  It is read from the .blib with SQLite, never the file's bytes, which change with `createTime` on every
  write.
- **The DecoyPairs checks** place each precursor in its pair group by its I/L-normalized sequence, apart
  from `DecoyPairPlanner`. A peptide whose I/L twin is another member of its group (a shuffle that only
  swaps I and L) has more than one place in the manifest; the planner pairs such twins with themselves
  and skips them, and the check leaves them out and counts them. Likewise a target whose partner's
  sequence has another role in its group (Carafe's Astral digest gives some groups' decoy and
  entrapment decoy one sequence) is counted apart: the library holds that precursor once, and the
  planner pairs it once, in its other pair.
- **The sample** is the precursors whose FNV-1a key hash is 0 modulo the golden's modulus, stored with
  their spectra as `library_sample.tsv.gz` beside `golden.json`. The modulus is 10 for each started
  20,000 precursors of the golden's library (10 for Stellar's, 70 for Astral's), so a sample holds about
  2,000; golden.json records it, and a run is sampled at its golden's.

**`-CreateGolden`** refuses a working tree with changes, a GPU request that fell back to the CPU, a
fine-tuned MS2 model that does not beat the pretrained one on COS, PCC, SA and SPC or is not used for
prediction, and a DecoyPairs table that leaves out a target, or a library that lacks a target's decoy. With a golden
already there it compares the run with it, lists the `golden.json` values that change, and replaces it
only with `-Force`. The golden records its commit, device, processor, OS, libtorch thread count and the
inputs' SHA-256.

**The Stellar golden** is a CPU run (Intel i9-14900, Windows, 24 libtorch threads, 11 minutes) on
`carafesharp-export-v2`, made on 2026-10-13 (8e5458db95) when the alignment's reference became float64: 19,344
precursors, 335,838 peaks and 19,340 DecoyPairs rows, with a 1,923-precursor sample. Its training aligns the run's
minutes onto Chronologer's hydrophobic index (the KDE ridge on 24,972 peptide forms, 2.29-23.97 min) and fine-tunes
Chronologer on the aligned minutes (07-chronologer.md). Held-out metrics, pretrained to fine-tuned: MS2 COS 0.9665 to
0.9833 on 17,521 spectra; RT R2 0.9977 to 0.9990, median error 0.0063 to 0.0040 of the gradient. Its models are
byte-identical to a run of the commit before (the float64 reference moved the training targets in their last bits
only); the earlier golden (2026-10-03, 37477a43d4) was an i9-13900H's.

**The StellarSubset golden** is a CPU run on the same machine (1.3 minutes), made on 2026-10-13 (ea3997b2e4): 1,896
precursors, 31,690 peaks and 1,896 DecoyPairs rows, with a 200-precursor sample. Held-out metrics, pretrained to
fine-tuned: MS2 COS 0.9701 to 0.9820 on 90 spectra; RT R2 0.9971 to 0.9984 on 152 forms.

**The Astral golden** is a CPU run on the same machine (31 minutes, most of it the fine-tune on 43,216 MS2 spectra
and 86,699 RT peptide forms) on `carafesharp-export-astral-v2`, made on 2026-10-13 (4c2ad69c26): 123,391 precursors,
1,710,187 peaks and 123,382 DecoyPairs rows, with a 1,738-precursor sample at modulus 70. The run's map is the KDE
ridge on 86,699 forms, 2.16-23.80 min. Held-out metrics, pretrained to fine-tuned: MS2 COS 0.9792 to 0.9876; RT R2
0.9974 to 0.9989, median error 0.0064 to 0.0037. The earlier golden (2026-10-03, d781a0ae3d) was an i9-13900H's.

**What the v2 exports changed.** The goldens before them fine-tuned on the v1 exports, whose search of Carafe's
library stopped at 19.8 min, so their libraries extrapolated the end of the gradient. Scored against DIA-NN's
observed RT on each dataset's three runs (median minutes; order is the distance from an isotonic calibration of the
library RT, which a search that calibrates each run sees, and minutes the library's own, which a targeted assay sees):

| Observed RT | Stellar order, v1 / v2 | Stellar minutes, v1 / v2 | Astral order, v1 / v2 | Astral minutes, v1 / v2 |
|---|---|---|---|---|
| all | 0.063 / 0.061 | 0.094 / 0.088 | 0.084 / 0.081 | 0.104 / 0.102 |
| 20-22 min | 0.258 / 0.129 | 0.259 / 0.178 | 0.410 / 0.099 | 0.364 / 0.151 |
| after 22 min | 0.452 / 0.043 | 1.363 / 0.125 | 0.884 / 0.106 | 1.836 / 0.140 |

Earlier goldens: on 2026-09-30 (8dfe512b59) for the acquisition layer (01-model-spec.md), on 2026-10-01
(8362e74827) when the Astral library began writing its pairs whole, and on 2026-10-02 (3c3d40a502, 9f98c03903) when
Chronologer became the default RT model, all on the v1 exports.

**Osprey's export feeding CarafeSharp.** `regression.ps1 -Leg Chained` ran Osprey and then
CarafeSharp.exe on Osprey's committed Stellar subset. It retired when Osprey's one command gained
`--training-input`, which runs the same chain in one process: Osprey's
`SubsetPipelineTest.TestSubsetLibraryBuildTuned` (`pwiz_tools/Osprey/Osprey.Test`) runs it on every
commit, on the three runs of `StellarSubset.zip`, with the checks the leg made:
- an export per tuning run, each with at least 50 precursors and run q-values from the per-run second
  pass;
- the training tables are not empty, and hold no more PSMs than were exported;
- both models are written and every metric is finite;
- `meta.json` records each run, with a precursor window that holds the subset's (594.52 m/z);
- the model the run saved, given to `--model`, predicts the same spectra as the tuned run's library
  (m/z, retention time and fragments exactly, intensities within 1e-5);
- a further tuning of the saved model (`--model` with `--training-input`) names it as its base, by
  SHA-256.

The fine-tune there is cut to an epoch or two, so it judges the chain, not the models; this script's
golden does.

**Another export: `-Export`.** The run fine-tunes on the given file instead of the packaged export,
for example one Osprey wrote from the .raw on another platform. The export's SHA-256 is then reported
as information, and the calibrated tolerances decide. Osprey on Linux does not write a byte-identical
export. On the Stellar `_21` .raw its rows are the same 22,761 precursors in the same order, and the
evidence CarafeSharp's masking reads is identical. Five columns differ in the last digit: `score`
(17,998 rows), `mp_cosine`, `mp_overall`, `mp_residual_mad`, and the per-ion `polish_pos_resid_max`
(2 rows). That is consistent with the platforms' math libraries rounding differently; it was not traced
further. The footer's `library_hash` and `search_hash` also differ, because they cover each input
file's mtime.

**On Linux, from the .raw (2026-09-29).** Under WSL2 (Ubuntu 22.04, 10 CPUs), Osprey #4708 built with
the Thermo reader searched the Stellar `_21` .raw in 332 s, with the command that wrote the packaged
export; its export differs from the packaged one only as described above. CarafeSharp's regression then
ran on Linux's CPU twice, once on that export (`-Export`) and once on the packaged one, and both passed
against the Windows golden (fine-tuned COS +1.4e-4, sampled spectral cosine median 0.99995):
- the four training tables of both runs have the same content as the golden run's; they differed only
  in line endings, which the training-table hashes ignore (since 2026-10-13 every system writes `\n`);
- the two Linux runs' models and held-out metrics are byte-identical to each other, so the export's
  last-digit differences do not reach the fine-tune;
- the models differ from the Windows golden's as a CPU fine-tune on Linux and on Windows does.

On the GPU under WSL2 (the Linux libtorch CUDA 12.8 build, GTX 1650, driver 591.86), `build.sh -Torch
cuda` passes the `Cuda` test, and `regression.ps1 -Torch cuda` passes against the CPU golden: fine-tuned
COS -2.8e-5, sampled spectral cosine median 0.99981, fine-tune and library in 3.6 minutes.

**Sensitivity checks.** Each run changes one setting and must fail the golden's tolerances:

| Setting | Gated checks that fail | Exact comparisons (information) |
|---|---|---|
| `--cor 0.7` | the 8 MS2 held-out metrics (fine-tuned COS -6.1e-3 against a tolerance of 1.5e-3); library peaks +2.28% | 3 training tables, `ms2.safetensors` and the library content differ; the RT model and metrics are SAME |
| `--lf-top-n-frag 19` | library peaks -2.76% (tolerance 1%), the only gated check that fails | the library content differs; the models, metrics and training tables are SAME |

`--lf-top-n-frag 19` is caught by the peak count alone: every fragment it drops is a precursor's
weakest, so the sampled cosine stays inside its bounds (median 1.000000, p1 0.99598), and so do the
DecoyPairs checks. Its margin is the peak change against the 1% tolerance, 2.8 times over.

## Coverage

Statement coverage from `build.ps1 -Coverage`, with no test data (what CI sees; the pretrained archive
is bundled, so its tests run) and with the data (measured when the full-size parity tests were still in that
pass; they are now the `FullParity` category); and, merged with them, `regression.ps1`'s
isolated and (since retired) chained legs, measured by `ai/scripts/CarafeSharp/Measure-CumulativeCoverage.ps1`
(2026-10-12, before the committed subsets).

| Assembly | No data | With data | With the regression |
|---|---|---|---|
| CarafeSharp | 94.3% | 94.9% | 95.8% |
| CarafeSharp.Core | 96.0% | 96.0% | 96.3% |
| CarafeSharp.IO | 98.9% | 98.9% | 98.9% |
| CarafeSharp.Models | 97.4% | 97.7% | 97.7% |
| CarafeSharp.Proteome | 98.5% | 98.6% | 98.8% |
| CarafeSharp.Training | 97.8% | 97.8% | 97.8% |
| All (7,973 statements) | 97.7% | 97.8% | 98.0% |

The regression adds little coverage; its value is the real data.

Most of what is left is argument checks, `ToString` and the CUDA path, which a CPU run does not reach.

The no-data unit tests work on synthetic inputs built in the test:
- the masking rules at, above and below each threshold;
- a training export written as parquet;
- the fine-tune loop on random models: the loss falls, a checkpoint round-trips, and the seed is honored;
- a training run that predicts the final library, from the model it wrote and the training run's settings;
- blib annotations and DecoyPairs;
- command-line errors, and outputs left behind by a failed run;
- entrapment from a foreign proteome, and pairing reconciliation.

dotCover 2023.3.3 is pinned in `.config/dotnet-tools.json`, the version Osprey uses.

## Reproducibility

Measured on the subset (2026-10-13; the regression gates it, see "Regression"):

| What | Windows CPU | Linux CPU | GPU (RTX 4070) |
|---|---|---|---|
| Training tables | the same bytes on all three |  |  |
| Models, metrics, library, run to run | identical | identical | identical |
| Models against Windows CPU | — | differ | differ |

- **Training tables, everywhere.** The run alignment maps each run onto the pretrained Chronologer's
  hydrophobic index. Predicted in float32, that index differed in its last bits between the Windows and Linux
  libtorch builds, and by up to 5e-3 on a GPU whose cuDNN convolutions used TF32 (libtorch's default, which
  CarafeSharp now turns off; see "GPU parity"); enough on the GPU to
  move the KDE ridge and the RT targets by up to 0.4 s. The alignment's reference therefore predicts on the CPU in
  float64, rounded to float32 (`ChronologerModel.AlignmentReference`), which gives the same values everywhere.
  The tables are written with `\n` line ends on every system. The KDE's .NET `Math.Cos` still differs between
  Windows and Linux in its last bits (2 ulps at most); it has not moved a ridge.
- **CPU fine-tuning** repeats byte for byte on one system at one thread count. Another thread count, or Linux,
  sums in another order: the models differ slightly, within the tolerances.
- **GPU fine-tuning** repeats byte for byte since its dropout is seeded: TorchSharp's `manual_seed` leaves the
  CUDA generator unseeded, so `FineTuneRun` seeds it too (`cuda.manual_seed_all`). Its models differ from the
  CPU's, as its kernels do. Like prediction it is in float32 (TF32 off), and it repeats because cuDNN is held to
  its deterministic convolution algorithms while it trains (`TorchDevice.DeterministicCuDnn`; without them the
  float32 RT models differed on every run). `TestRegressionSubsetRepeatsOnGpu` checks it on Chronologer, the
  default RT model; the AlphaPeptDeep LSTM RT model (`-rt_model alphapeptdeep`), which the cuDNN setting does not
  cover, gave the same bytes in 6 of 6 runs too. On an RTX 4000 Ada (2026-11-06) the subset fine-tune took 32 s
  for Chronologer and 40-44 s for the LSTM, against
  36-38 s and 43-44 s with TF32, so the deterministic algorithms cost nothing measurable there.
- **Before the fine-tune:** digests, precursor sets and fragment m/z are identical across CPU and GPU,
  and between Windows and Linux on the CPU. Predicted intensities differ between devices by at most about 1e-5.

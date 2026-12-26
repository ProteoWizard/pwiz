# 20. Command-Line Reference (C#)

> Reference doc (cross-cutting). The option tables below mirror the build-generated
> help (`Osprey --help`, archived at `../Documentation/Help/en/CommandLine.html`),
> which is generated from `Osprey/OspreyCommandArgs.cs` so it never drifts from the
> binary. This doc adds curated **unit (Stellar)** and **HRAM (Astral)** examples and
> ties each option back to the algorithm docs.

Osprey reads DIA mzML files plus a spectral library and writes a BiblioSpecLite
(`.blib`) library of FDR-controlled results that imports directly into Skyline. It
runs as a standalone .NET 8 executable on Windows and Linux.

```
Osprey -i path/to/file ... -l path/to/file.blib|.tsv|.parquet -o path/to/file.blib [options]
Osprey -i path/to/file ... --fasta path/to/file.fasta -o path/to/file.blib [options]
```

The three required inputs are `-i`/`--input` (one or more mzML), a library - `-l`/`--library`
(a `.blib`, a DIA-NN TSV, or a DIA-NN 2.x library `.parquet`) or `--fasta` (a protein FASTA the library is predicted from, see
[Library build](#library-build)) - and `-o`/`--output` (the result `.blib`). Everything else
has a sensible default, including the resolution: `--resolution auto`, the default, measures
whether the data is unit resolution (an ion trap such as Stellar) or high resolution (Orbitrap,
Astral, TOF) and logs the measurement - see [Resolution detection](#resolution-detection).

A DIA-NN TSV is validated in full before any search: a value Osprey cannot read in any
column the library has (a fragment charge of `1.0` or `0`, an ion type other than
a/b/c/x/y/z, an unknown loss or decoy flag, an empty cell) or a modification with no known
mass refuses the library, listing each line and column to fix, as Skyline's transition
list import does. Nothing is guessed for a bad value.

A DIA-NN 2.x library `.parquet` is searched directly, with no conversion: a search's
`report-lib.parquet` (written with `--gen-spec-lib --out-lib report-lib.parquet`), or a
predicted library, which DIA-NN 2.7 writes as a binary `.speclib` and converts with
`diann --lib x.speclib --gen-spec-lib --out-lib x.parquet`. Osprey refuses a `.speclib` with
that command; its format is undocumented. The `.parquet` is read row by row into the same
library entries as a DIA-NN TSV of the same library (one row per fragment; `RT` is the
retention time a TSV's `NormalizedRetentionTime` gives, DIA-NN's library scale in a predicted
and an empirical library alike; `Modified.Sequence` carries UniMod ids such as `C(UniMod:4)`
and a leading `(UniMod:1)`), each value checked as a TSV's is, and it is kept as a derived
`.blib` the same way (`report-lib.parquet.blib`). `--decoys-in-library` takes the decoys its
`Decoy` column marks, as for a TSV. An empty library - DIA-NN writes one, with no rows, when
its search identifies nothing - loads as no entries and the search stops with the library
reported empty. The column reading is shared with BiblioSpec's DIA-NN import
(`BiblioSpec.IO`'s `DiannLibraryParquetReader`).

---

## Quick start

### Unit resolution (e.g. Stellar)

```bash
# Single file, precursor + peptide FDR at 1%
Osprey -i sample.mzML -l hela.tsv -o results.blib --resolution unit

# A replicate set, with protein-level FDR
Osprey -i rep1.mzML rep2.mzML rep3.mzML -l hela.blib -o results.blib \
       --resolution unit --protein-fdr 0.01

# Glob + keep derived artifacts and the spectra cache out of a read-only data dir
Osprey -i /data/stellar/*.mzML -l hela.tsv -o results.blib \
       --resolution unit --work-dir /scratch/osprey_run
```

Unit resolution has no usable MS1 features, so the two MS1 PIN features evaluate to
0.0 and the pick uses the Stellar-trained defaults where the learned pick is enabled
(see [06-peak-detection.md](06-peak-detection.md)). Fragment tolerance is forced to
`mz 0.5` at unit resolution regardless of `--fragment-tolerance`.

### HRAM (e.g. Astral)

```bash
# Single file at high resolution (10 ppm fragment tolerance is the default)
Osprey -i sample.mzML -l predicted.tsv -o results.blib --resolution hram

# A larger replicate set with protein FDR; score several files at once
Osprey -i /data/astral/*.mzML -l predicted.blib -o results.blib \
       --resolution hram --protein-fdr 0.01 --parallel-files

# Tighten the fragment tolerance to 8 ppm and write the model-diagnostics report
Osprey -i sample.mzML -l predicted.tsv -o results.blib \
       --resolution hram --fragment-tolerance 8 --model-diagnostics
```

HRAM turns on the MS1 precursor-coelution and isotope-cosine features and selects the
Astral-trained defaults for the learned pick. The examples above give `--resolution` to show the
mode; without it the same data measures as the same mode (next section).

### Resolution detection

`--resolution auto` (the default) decides between `unit` and `hram` from the first input's MS2
spectra, read from its `.spectra.bin` when one exists, else from the data file:

- **Statistic**: the gaps in m/z between adjacent centroids, pooled over the first MS2 spectra in
  acquisition order until 10,000 gaps (or 1,000 spectra) are collected; the decision reads the
  **1st percentile** of those gaps.
- **Threshold**: below **0.2 m/z** is `hram`, else `unit`. A unit-resolution analyzer does not
  separate peaks that close; a high-resolution one shows some in every DIA spectrum. On the
  regression data Stellar measures 0.44-0.45 m/z and Astral 0.03 m/z.
- **Cost**: about 50-130 spectra; tens of milliseconds from a cache, a fraction of a second from
  an mzML.
- **Log**: the `Resolution:` settings line is followed by the measurement, the threshold and the
  file it came from. The other inputs are measured too, and any that measures as the other mode
  is named in a warning; every input of one search is scored at the first input's mode, so
  search runs of different resolution separately (or give `--resolution`).
- **HPC**: nodes with spectra (PerFileScoring, PerFileRescoring) measure their own inputs; FDR
  nodes handed only scores files read the mode whose search settings match the hash stamped in
  the first scores file. Runs of one instrument therefore resolve the same mode on every node. A
  per-file node sees only its own run, so a cohort mixing resolutions scores each run at its own
  mode, and the FDR join refuses the scores files whose search settings differ: give
  `--resolution` to every node of such a chain. A detected and an explicit mode give the same
  search settings hash, so their artifacts are interchangeable.
- **Too few peaks** to decide (fewer than 100 gaps): the next input that decides is used; when
  none does, the search runs as `hram`, with a warning.

`--resolution hram` or `--resolution unit` skips the measurement. `--export-library` reads no
inputs, so it measures nothing and types fragments at `hram` unless `--resolution` is given.

### Useful extras

```bash
# Broaden the reconciliation pool (looser peptide gate for first-pass compaction)
Osprey -i *.mzML -l lib.tsv -o out.blib --resolution hram --reconciliation-compaction-fdr 0.05

# Razor shared-peptide rollup for protein inference
Osprey -i *.mzML -l lib.tsv -o out.blib --resolution hram --protein-fdr 0.01 --shared-peptides razor

# Trust decoys already in the library instead of generating reverse decoys
Osprey -i *.mzML -l lib_with_decoys.tsv -o out.blib --resolution hram --decoys-in-library

# Timestamped, memory- and disk-stamped log to a file (for perf visualization)
Osprey -i *.mzML -l lib.tsv -o out.blib --resolution hram --timestamp --memstamp --diskstamp --log-file run.log
```

---

## Options

Defaults and value lists are from `Osprey/OspreyCommandArgs.cs`; the parser accepts
`--name value` (space-separated), short aliases (`-i`), and a positional mzML fallback.

### General I/O

| Option | Value | Effect |
|--------|-------|--------|
| `-i`, `--input` | `path/to/file ...` | Mass spectrometry data files: mzML, or any format ProteoWizard reads, including instrument vendor files (.raw, .d, .wiff, .lcd). On Linux some vendor formats cannot be read. Variadic; also accepts positional paths. |
| `-l`, `--library` | `path/to/file.blib\|.tsv\|.parquet` | Spectral library — BiblioSpec `.blib`, DIA-NN TSV, or DIA-NN 2.x library `.parquet` (see the library inputs at the top of this page, [01-decoy-generation.md](01-decoy-generation.md), [14-intermediate-files.md](14-intermediate-files.md)). |
| `-o`, `--output` | `path/to/file.blib` | The search result, for Skyline (see [13-blib-output-schema.md](13-blib-output-schema.md)): an entry per precursor that passes FDR with the library spectrum it was searched with (the predicted one with `--fasta`), its best run's retention time and boundaries, its experiment-wide precursor q-value and PEP and peptide q-value, and a row per run it was detected in with that run's retention time, boundaries and q-value; its protein groups with their q-values. (`OSPREY_DIANN_REPORTS=1` also writes `<output>.protein_groups.tsv` and `<output>.stats.tsv`, the same results in the shape of DIA-NN's reports, for comparing the two tools.) |
| `--work-dir` | `path/to/folder` | Write derived artifacts **and** the spectra cache here, so the input data dir can be read-only. Default: beside the input. |
| `--output-dir` | `path/to/folder` | Directory for derived artifacts (overrides `--work-dir`). |
| `--cache-dir` | `path/to/folder` | Where Osprey keeps the files it builds once and reuses in later searches: each run's `.spectra.bin` (written with `--spectra-cache on` or `--task SpectraCache`) and, for a `.tsv` library, the `.blib` it is converted to (`hela.tsv.blib`). By default each goes beside the file it comes from, or under `--output-dir` / `--work-dir` when that folder is read-only. Give it to put them elsewhere (data and library on a read-only share, or one cache shared by several analyses). An HPC run whose `--output-dir` is away from the data should give every `--task` node the same one. |
| `--spectra-cache` | `on \| off` | Whether to write each data file's `.spectra.bin` the first time it is read (default: `off`). `off` writes none: scoring and the second-pass re-score each read the data file itself, through a reader that reads the files in input order ahead of the lanes that score them (`OSPREY_READ_THREADS` files at once, 1 by default), with no cache on disk (about 70% of an Astral `.raw`'s size). `on` is the opt-in: scoring writes each file's cache, and the re-score and any later search read it. Output is identical either way. On 12 Thermo Astral `.raw` files scored one at a time from a spinning disk, `off` took 48.4 min, against 49.0 min reading existing caches and 60.6 min for a first run that wrote them (on SSD, 46.6 min against 46.0 min reading existing caches); with 2-3 files in parallel, reading the data files was 7-10% slower than reading existing caches. On 8 SEA-AD Astral files as mzML, `off` took 35.1 min, against 42.3 min reading existing caches and 57.0 min for a first run that wrote them. A cache that already exists is read either way, `--task SpectraCache` always writes, and a demultiplexed run's `.demux.spectra.bin` is unaffected. On an HPC chain a `--task PerFileRescoring` node therefore needs the run's data file or its `.spectra.bin` ([15-hpc-scoring-split.md](15-hpc-scoring-split.md)). |
| `--export-library` | `path/to/file.blib` | Write the `-l` library to this path as a `.blib` and exit without searching: the same file a search caches for a `.tsv` library (`hela.tsv.blib`, through the same `LibraryBlibWriter`), with its decoys and pairing in its own `DecoyPairs` table (with `--decoys-in-library`, and `--decoy-pairing-manifest` for a `.tsv`), so it needs no manifest and searches back exactly as the original did. It differs from the cache only in recording its command line, carrying no validity hash, and prefixing decoy accessions. |

### Library build

One command goes from a protein FASTA and the runs to a `.blib`, the way DIA-NN's does from
`--fasta` and `--f`: the library is predicted in-process with CarafeSharp's models and then
searched by the same four stages, with no library-building step the user runs and no second
executable. Three modes, chosen by the options given, on top of the search of a given library:

| Mode | Command (shape) | What runs |
|---|---|---|
| search | `Osprey -i runs... -l library.blib -o out.blib` | the four stages |
| predict | `Osprey -i runs... --fasta proteome.fasta -o out.blib` | predict with the pretrained models (AlphaPeptDeep MS2, Chronologer RT), then the four stages |
| tune | `Osprey -i runs... --fasta proteome.fasta --training-input run2 -o out.blib` | predict with the pretrained models, search the tuning runs with the training export, fine-tune the models on it, predict again with the tuned models, then the four stages |
| saved model | `Osprey -i runs... --fasta proteome.fasta --model out.model.zip -o out2.blib` | as predict, with a model an earlier tuned run saved (any proteome) |
| candidates | `Osprey -i runs... --precursors gpf.qsr [--training-input run2] -o out.blib` | as predict or tune, with Quasar's candidate file in place of the FASTA digest: its targets and the decoys they competed against in Quasar are predicted as one paired library (`pwiz_tools/Quasar/docs/01-candidate-search.md`) |

Tuning is never inferred: without `--training-input` the pretrained models (or `--model`) predict
the library. A tuning run may be one of the `-i` runs (the lab's "search the middle file") or not
(held-out tuning); one that is not is searched for the tuning only, absent from the result's
`SpectrumSourceFiles` and recorded in its `LibMetadata` as `osprey.training_input`. `--model`
with `--training-input` tunes the saved model further.

A fourth entry point predicts and does not search: `--precursors` with `--task PredictLibrary`
predicts a library for exactly the precursors of a table, with no digest, and writes it as the
output `.blib` itself. Skyline's Build Library runs it (its Carafe source) with the document's
precursors, so the one download of Osprey serves both the wizard and the dialog.

| Option | Value | Effect |
|--------|-------|--------|
| `--fasta` | `path/to/file.fasta` | Predict the library from this proteome and search it, in place of `-l`. Refused together with `-l`, `--export-library` and `--decoy-pairing-manifest`. On a cluster each phase is a `--task` of its own (see "The library build on a cluster" below). |
| `--precursors` | `path/to/file.tsv\|.qsr` | With `--task PredictLibrary` and `-o`: predict a library for exactly the precursors of this tab-separated table (columns `sequence`, `mods`, `mod_sites`, `charge`, in alphabase's notation, as Skyline writes it) and write it as the output `.blib` itself, with Carafe's fragment rules and every precursor's CCS beside its 1/K0 (Skyline converts the CCS with each data file's calibration). No digest and no search: the pretrained models or `--model` predict, the **Library Prediction** options apply, and `--fasta`, the tuning and the entrapment options are refused. Never current: every run predicts. A Quasar candidate file (`.qsr`) instead is predicted and searched, with no `--task`: each target with the decoy it competed against in Quasar's search, as one paired library, without the CCS unless `--ccs` asks for it or the runs are timsTOF (the search does not read it yet). With `--training-input` the tuning runs are searched against its candidates other than entrapment, predicted with the pretrained models or `--model`, and the tuned models predict every candidate. Checkpointed and resumed as the FASTA's phases are. |
| `--training-input` | `path/to/file ...` | Tune the models on these runs before the library is predicted (variadic, as `-i`). Their training exports (`--training-export-max-q` and the other export options apply to them) fine-tune the MS2 and RT models; the tuned model is saved as `<out>.model.zip`. The options of the **Library Tuning** section apply. |
| `--training-input-list` | `path/to/file.txt` | A file of `--training-input` runs, one path per line (`#` comments ignored), as `--input-list` is for `-i`: a long run list can pass the Windows command-line limit and hides the other arguments. |
| `--model` | `path/to/file.model.zip` | Predict with this saved fine-tuned model instead of the pretrained models; with `--training-input`, start the tuning from it. Its training run's NCE, instrument and gradient length apply where the command line gives none. |
| `--device` | `auto \| gpu \| cpu` | Where the library is predicted. `auto` (the default) is the GPU when the computer has an NVIDIA GPU that can use the CUDA runtime and the runtime is installed (`--install-cuda-runtime`), else the CPU; `gpu` requires the GPU: a run that cannot use it fails before it starts, saying why (no NVIDIA GPU, a driver or GPU too old, or the runtime not installed, with the install command); `cpu` forces the CPU. The log names the device every library phase ran on. One build serves both: Osprey ships the CPU libtorch in `torch\cpu` beside the executable and loads the CUDA runtime from the `--torch-runtimes` folder when it is there. |
| `--torch-runtimes` | `path/to/folder` | The folder of installed libtorch runtimes, where `--install-cuda-runtime` installs the NVIDIA CUDA runtime and `--device` looks for it, each runtime in a folder of its own. Default: `Osprey\torch` under the user's local application data (`%LOCALAPPDATA%` on Windows, `~/.local/share` on Linux). Skyline passes its Tools folder, so one download serves its AlphaPeptDeep and Osprey; a cluster job names a shared folder. |
| `--install-cuda-runtime` | | Download the NVIDIA CUDA runtime from nuget.org (about 3 GB on Windows and 4 GB on Linux, more once installed; every package checked against the SHA-512 this build was tested with) into the `--torch-runtimes` folder and exit. Needs nothing else on the command line; a computer that cannot use the GPU still installs, with a note, so a cluster's login node can download for its GPU nodes. |
| `--entrapment` | `[<ratio>]` | Add an entrapment peptide to every target (or to this fraction of them, 0.1 to 1), shuffled from the target or, with `--entrapment-fasta`, drawn mass-matched from a foreign proteome, each with a decoy of its own. The pairing manifest FDRBench reads is written beside the working files. |
| `--entrapment-fasta` | `path/to/file.fasta` | With `--entrapment`: the foreign-species proteome to draw from. |
| `--entrapment-in-targets` | `<ratio>` | With `--entrapment`: also add, for this fraction of the targets, an entrapment peptide placed on a random target protein (its label, no `_p_target` suffix; only the manifest's `peptide_type` and the `.blib`'s `DecoyPairs.IsEntrapment` mark it), so the protein evidence a protein-aware step gives false targets reaches entrapment too. Added to `--entrapment`'s ratio: `--entrapment 0.1 --entrapment-in-targets 0.1` is 20% entrapment; together at most 1 and at least 0.1. Seeded on its own (20261101), so a build without it is unchanged. See `protein-shuffled-entrapment.md`. |

**The library-build parameters are CarafeSharp's.** The digest (`--enzyme`, `--miss-c`,
`--min-length`, `--max-length`, `--clip-n-m`, `--i2l`), the modifications (`--fix-mod`,
`--var-mod`, `--max-var`), the charges and precursor m/z window (`--min-pep-charge`,
`--max-pep-charge`, `--min-pep-mz`, `--max-pep-mz`), the fragments kept
(`--lf-frag-mz-min`, `--lf-frag-mz-max`, `--lf-top-n-frag`, `--lf-min-n-frag`,
`--lf-frag-n-min`), the acquisition the models predict for (`--nce`, `--ms-instrument`,
`--activation`, `--analyzer`, `--rt-max`, `--ccs`), the RT model (`--rt-model`) and the
pretrained archive (`--pretrained`) are CarafeSharp's declarations,
presented in Osprey's help as the sections **Library Digest** and **Library Prediction** under
Osprey's grammar, with CarafeSharp's text and defaults, except one: with timsTOF runs (a Bruker
`.d` holding `analysis.tdf`) among `-i` or `--training-input`, the libraries predict the CCS as
`--ccs` asks, without the option (not for a `--tf rt` or `ms2` tuned library, which predicts
none). The tuning options are likewise, in
**Library Tuning**: which models train (`--tf`), Carafe's rules for the ions trained on (`--cor`,
`--n-ion-min`, `--c-ion-min`, `--nf`, `--min-n`, `--valid`, `--no-masking`), the seed (`--seed`)
and the training runs' RT alignment (`--rt-align`, `--rt-select`, `--rt-reference`); any of them
without `--training-input` is refused. Their defaults are CarafeSharp's, which are Carafe's; the
lab's workflow script passes `--cor 0.8 --n-ion-min 2 --c-ion-min 2 --valid`. They are listed in the standard form
(`--miss-c 1`); for compatibility with Java Carafe's command lines, each is also accepted with
Carafe's underscores (`--miss_c 1`). Any of them without `--fasta` is refused rather than
ignored. What Osprey derives is not surfaced: CarafeSharp's `-db`, `-o`, `-lf_type`, the pairing
manifest and the model folder.

**What a run writes**, with `-o out.blib`:

```
out.blib                the result: what the search detected, with its sidecars, as for any search
out.predicted.blib      the predicted library the result was searched with (-l takes it next time)
out.model.zip           with --training-input: the tuned model (--model takes it next time)
out.predicted/          the library build's working files (with --entrapment, pairing.tsv for FDRBench)
  initial.blib          with --training-input: the library the tuning runs were searched with
  training/             the tuning runs' search: its artifacts, <stem>.training.parquet, training.blib
  model/                Carafe's model folder the tuning wrote, the library's input
  out.predicted.tsv     with --precursors x.qsr: the candidates as a precursor table, and
  out.predicted.unpaired.blib   their prediction before it is paired (initial.* likewise)
```

The two `.blib` files differ in what their spectra are: `out.blib` holds the precursors the
search detected, with their observed retention times, for Skyline; `out.predicted.blib` holds a
predicted spectrum for every precursor the search looked for, which is what makes it a library to
search again.

They land beside `out.blib`, or under `--output-dir` when it is given, as the run's other
artifacts do. The library carries the prediction's validity stamp and the command line that
made it (`LibMetadata`), and the search keys on the library file as it keys on any given
library. So a re-run of the same command line predicts nothing and searches nothing; a changed
digest or prediction option predicts the library again and the search follows; a changed `-i`
alone searches again against the current library. With tuning, each phase checkpoints the same
way - the training library, the tuning runs' search (its own artifacts, in `out.predicted/training/`;
a tuning run that is also an input is parsed once, from the shared spectra cache), the model and
the library - so a changed tuning option tunes again and predicts again without searching the
tuning runs again, `--entrapment` changes only the final library, and a run that died resumes
at the phase it died in.

**Decoys and pairing.** The digest is made in memory from the FASTA - its targets, their
decoys (reversed, C-terminus preserved, unique against every target, as CarafeSharp's
entrapment FASTA build makes them) and with `--entrapment` the entrapment peptides and theirs -
and the predicted library carries every pair in its `DecoyPairs` table. The search therefore
takes the library's decoys (`--decoys-in-library` is implied) and reads no manifest. Protein
accessions are the proteome's, `db|accession|entry` joined by `;` across a shared peptide's
proteins, with decoys prefixed `decoy_`.

Log lines: the prediction is a task like the four stages, with `[TASK] PredictLibrary:starting`
/ `:skipping (outputs valid)` / `:done (<s>s)` in the machine channel; with tuning,
`PredictTrainingLibrary`, the four stages of the tuning runs' search and `TrainModel` come first.
Each is also a `--task` of its own on a cluster (see "The library build on a cluster").

### Scoring & Tolerance

| Option | Value | Default | Effect |
|--------|-------|---------|--------|
| `--resolution` | `auto \| hram \| unit` | `auto` | How spectra are scored. `hram` (Orbitrap, Astral, TOF): fine bins, the MS1 precursor features, 10 ppm fragment and precursor tolerance. `unit` (ion traps such as Stellar): coarse bins, no MS1 features, 0.5 m/z fragment and 1.0 m/z precursor tolerance. Also selects the default pick model. `auto` measures which from the first input's MS2 peak spacing ([Resolution detection](#resolution-detection)). See [03-spectral-scoring.md](03-spectral-scoring.md), [06-peak-detection.md](06-peak-detection.md). |
| `--fragment-tolerance` | `<number>` | `10` ppm; `0.5` m/z at `unit` | Fragment m/z tolerance, in the `--fragment-unit` unit. |
| `--fragment-unit` | `ppm \| mz` | `ppm`; `mz` at `unit` | Unit for `--fragment-tolerance`. |
| `--no-prefilter` | — | prefilter on | Disable the coelution signal pre-filter (scores every candidate; ~30% slower). See [06-peak-detection.md](06-peak-detection.md). |
| `--demux` | `off \| auto` | `off` | Demultiplex overlapping-window (staggered) or MSX DIA with ProteoWizard's demultiplexer while the source is read, into `<stem>.demux.spectra.bin` (see [23-demultiplexing.md](23-demultiplexing.md)). `auto` reads a run that is not multiplexed as acquired. With `off`, a multiplexed run is searched as acquired, with a warning suggesting `--demux auto`. Give every task of an HPC chain the same value. Osprey-only. |

### FDR & Protein Inference

| Option | Value | Default | Effect |
|--------|-------|---------|--------|
| `--run-fdr` | `<threshold>` | `0.01` | Run-level FDR threshold (also the Percolator train/test FDR). See [07-fdr-control.md](07-fdr-control.md). |
| `--experiment-fdr` | `<threshold>` | `0.01` | Experiment-level FDR threshold. |
| `--reconciliation-compaction-fdr` | `<threshold>` | `0.01` | Peptide q-value gate for first-pass compaction; loosen (e.g. `0.05`) to broaden the reconciliation pool. See [10-cross-run-reconciliation.md](10-cross-run-reconciliation.md). |
| `--protein-fdr` | `<threshold>` | off → 0.01 gate | Enable protein-level FDR at this threshold (parsimony always runs regardless). See [08-protein-parsimony.md](08-protein-parsimony.md). |
| `--fdr-level` | `precursor \| peptide \| both` | `precursor` | Which q-value gates the reported output. (`protein` is not a valid value.) |
| `--protein-boost` | `best \| bonus \| off` | `best` | How a detection is boosted by the other detections of its protein. `best` trains the first pass with each candidate's best first-round score among the other peptides of its protein in the run; `bonus` leaves the model protein-blind and adds to each run's scores a bonus for the run's other confident detections on the candidate's protein ([07](07-fdr-control.md) step 3k); `off` boosts nothing. See [07](07-fdr-control.md); the removed `compact` value is in [12](12-second-pass-fdr.md). |
| `--protein-bonus` | `1`-`10` | `6` | How strongly `--protein-boost bonus` boosts. Each step adds 0.005 to the weight of the bonus (0.005 to 0.05). Higher values report more peptides of proteins with other evidence in the run and leave more of the remaining false detections on real proteins, approaching `best`; lower values stay closer to the protein-blind result. Given alone, it implies `--protein-boost bonus`; with `--protein-boost best` or `off`, a startup error. Outside 1-10 is a usage error. See [07](07-fdr-control.md) step 3k. |
| `--shared-peptides` | `all \| razor \| unique` | `all` | Shared-peptide handling for protein inference. See [08-protein-parsimony.md](08-protein-parsimony.md). |
| `--fdrbench` | `path/to/file.tsv` | off | Write an FDRBench-compatible input TSV (every reported target with the raw SVM score) for entrapment true-FDR. Level follows `--fdr-level`. See [fractional-entrapment.md](fractional-entrapment.md). |
| `--fdrbench-per-run` | — | off | With `--fdrbench`: one row per (precursor, run) using run-level q-values. |
| `--fdrbench-pass` | `1 \| 2 \| both` | `2` | With `--fdrbench`: which pass to emit (2 = reported second-pass survivors; 1 = full pre-compaction first-pass pool). |

### Decoys

| Option | Value | Effect |
|--------|-------|--------|
| `--decoys-in-library` | — | Trust decoys already in the library instead of generating reverse decoys (hard error if none recognised). See [01-decoy-generation.md](01-decoy-generation.md). |
| `--decoy-pairing-manifest` | `path/to/file.tsv` | FDRBench 5-column pairing manifest, used with `--decoys-in-library`. |
| `--strip-entrapment` | — | Leave the entrapment peptides, and the protein groups made only of them, out of the result (the `.blib` and the reports); the `--model-diagnostics` report still measures them. Default: they are reported like targets. |

### Training Export

| Option | Value | Default | Effect |
|--------|-------|---------|--------|
| `--keep-scores-parquet` | - | off | Also write each run's features - every scalar and feature column - beside its stub scores parquet: `<stem>.features.parquet` from the first pass (the Stages 1-4 checkpoint a later `--task FirstPass` re-trains the run's model from without re-scoring) and `<stem>.features-reconciled.parquet` from the second. Adds files and changes none; `--training-export` implies it. See [14](14-intermediate-files.md), section 3. |
| `--training-export` | - | off | Write `<stem>.training.parquet` per run: every target at run q <= `--training-export-max-q` with its full b/y ladder's observed intensities and per-ion interference evidence. Written by `PerFileRescoring`; adding it to a finished run writes only the exports and re-scores nothing. See [22-training-export.md](22-training-export.md). |
| `--training-export-max-q` | `<q>` | `--run-fdr` | With `--training-export`: the run precursor q-value a target must reach (second pass where `PerFileRescoring` wrote one, else first; [22](22-training-export.md)). |
| `--training-export-claimant-q` | `<q>` | 0.01 | With `--training-export`: the run q-value at which another target counts as a claimant of a shared peak. |
| `--training-export-xics` | - | off | With `--training-export`: also write each precursor's per-ion XIC matrix over its final peak. |

### Performance

| Option | Value | Default | Effect |
|--------|-------|---------|--------|
| `--parallel-files` | `[<N>]` | one at a time | Files scored concurrently (OUTER). No value = auto from free RAM + cores; `<N>` = exactly N. **Single-node** mode — do not use under an HPC scheduler that already fans out. |
| `--parallel-files-caching` | `[<N>]` | `--parallel-files` | Files whose spectra are cached concurrently (`--task SpectraCache`), overriding `--parallel-files` for that stage only. Same forms. A vendor decode is single-threaded (~20 MB/s per Thermo file), so this stage gains from far more lanes than scoring; `--threads` is not divided here. mzML parses still run one at a time, and a full run with `--spectra-cache on` caches inside scoring at the scoring count. |
| `--parallel-files-scoring` | `[<N>]` | `--parallel-files` | Files scored concurrently (`PerFileScoring`, Stages 1-4), overriding `--parallel-files` for that stage only. Same forms. |
| `--parallel-files-rescoring` | `[<N>]` | `--parallel-files` | Files re-scored concurrently (`PerFileRescoring`, Stage 6, and Stage 7's per-run fold), overriding `--parallel-files` for that stage only. Same forms. Its per-file working set is a fraction of scoring's. |
| `--threads` | `<integer>` | all cores | Per-file main-search threads (INNER), divided across the files a scoring or re-scoring stage runs concurrently. |

Each per-file stage resolves its own count, once, from its own flag, else `--parallel-files`, else
`OSPREY_MAX_PARALLEL_FILES` (not for caching), else one at a time, and logs a `File parallelism: N (...)` line naming
the argument that decided. First-pass FDR's lanes are separate (from `--threads` and free memory).
None of these counts enters a validity key or changes an output byte; one lane is the plain loop.

### Distributed / HPC

| Option | Value | Effect |
|--------|-------|--------|
| `--task` | `SpectraCache \| PredictTrainingLibrary \| TrainModel \| PredictLibrary \| PerFileScoring \| FirstPassFDR \| PerFileRescoring \| SecondPassFDR \| FirstPass \| TrainingExport \| ModelDiagnostics` | Run exactly one task (one node = one task). Omit for the whole pipeline. `SpectraCache` stages the `.spectra.bin` caches and needs no library; `TrainingExport` is `--training-export` with no `--task`: a selector, not a stage, that runs the whole pipeline with the export on, so a completed run writes only its missing exports; `ModelDiagnostics` regenerates only the `--model-diagnostics` report for a completed run. `FirstPass` (for local iteration on the per-run first-pass models) runs `PerFileScoring` then `FirstPassFDR` and stops where `FirstPassFDR` stops; an HPC chain never needs it (00, "In flight", item 5). With `--fasta`, `PredictTrainingLibrary`, `TrainModel` and `PredictLibrary` run the library build one phase at a time, and the four stages search the library it predicts (or, with `--training-search`, the tuning runs). EVERY search task takes `-i`/`--input-list` naming the data files; the parquets and sidecars are derived from their stems. See [15-hpc-scoring-split.md](15-hpc-scoring-split.md). |
| `--training-search` | — | With `--fasta` and `--training-input`: the stage `--task` selects is a stage of the tuning runs' search - over the `--training-input` runs, with `out.predicted/initial.blib`, into `out.predicted/training/`, writing the training exports `TrainModel` reads. The same four tasks for any number of tuning runs, one included. |
| `--task-files` | — | With `--task`: print the files the task reads and writes for this command line - one line each, `input` or `output`, the task and the path, tab-separated - and exit without running it. What a node must be given and what it hands on, from the task's own declarations, for a workflow manager or a harness that stages nodes. |

### Logging

| Option | Effect |
|--------|--------|
| `--timestamp` | Prefix each output line with `[yyyy/MM/dd HH:mm:ss]`. |
| `--memstamp` | Prefix each line with managed and process private bytes in MB, for monitoring memory use during long runs. |
| `--diskstamp` | Write a `[DISK]` line with the change in used space, since the run started, on the volume holding the run's per-file outputs (`--output-dir`, else the first input file's folder), and the volume's free space: at the start, every 5 minutes, at each `[TASK]` done and at the end. See [Log format](#log-format). |
| `--log-file <path>` | Write all output to a file instead of stderr. |
| `--perf-stats` | Emit the machine-channel lines (`[COUNT]`, `[TIMING]`, `[BENCH]`, `[STAGE-WALL]`, `[PATH]`, `[TRAIN]`); see [Log format](#log-format). |
| `--verbose` | Show implementer-grade detail (e.g. per-fold Percolator iterations). |

### Diagnostics & Info

| Option | Effect |
|--------|--------|
| `--model-diagnostics` | Write a self-contained interactive HTML report of the trained scoring model and FDR calibration. |
| `-h`, `--help` | Show help. Accepts a format: `[ascii\|unicode\|sections\|html\|<Section>]`. |
| `--help-env` | Show the `OSPREY_*` environment variables (developer switches), grouped by what they change. Accepts `ascii` or `unicode`. See [Environment variables](#environment-variables). |
| `-v`, `--version` | Show version. |
| `--check-for-updates` | Ask now whether a newer version of Osprey has been published, say which, and exit. |
| `--update` | Install the newer version when one has been published, and exit. See [Newer versions](#newer-versions). |
| `--update-notice <on\|off>` | Turn off, or back on, the notice of a newer version and the checks behind it, for this user, and exit. |

### Newer versions

A released copy of Osprey, from the installer or a zip file, tells of a newer version after a run:

```
Osprey 26.1.2.360 is available.
To upgrade from 26.1.2.355: Osprey --update
To turn off this notice: Osprey --update-notice=off
```

The run never waits for this. The notice reports what a small per-user record holds (`Osprey.update-check.json`, in `%LOCALAPPDATA%\Osprey` on Windows and `~/.local/share/Osprey` on Linux), and a background thread asks the release folder again when the answer is more than a day old, or after an hour when the last attempt got none. The notice goes to stderr and only when stderr is a terminal, so a script, a pipeline and a cluster job neither show it nor ask the server anything. A build from source never shows it. `--check-for-updates` asks at once from any copy.

Each of these must be the only argument on the command line, and is refused beside others. `--update` upgrades a copy the installer installed: it downloads the newer installer, checks it against the SHA-256 the release lists and that it is signed by the publisher that signed the running Osprey, and starts it. The installer then replaces the installation the way it was installed:

- An installation for one user is replaced in place. One for all users is replaced too: the installer asks Windows for administrator rights when the command was not run as an administrator.
- A version-specific installation is left as it is, and the newer version is installed beside it: in a folder named the same way when the folder is named for its version, and with the optional tasks (PATH entry, Start Menu shortcuts) chosen for the one running. Once the newer version is installed, the older one no longer tells of it.
- While another Osprey runs from the installation, `--update` refuses and names it: the installer would end that process to replace its files.
- A copy unpacked from a zip file, as every Linux copy is, cannot upgrade itself. `--update` and the notice give the address of the newer zip file instead.


### Log format

The log carries two kinds of line.

**Prose** is written for the person watching the run. It may be reworded in any change and
will be translated, so no script or test may key off it.

**Tagged lines** start with `[TAG]` and are the machine channel. Their text is ASCII, never
translated, and it is the only part of the log a script or test may read.

| Tag | Written when | Carries |
|-----|--------------|---------|
| `[TASK]` | always | a task's start, skip and finish: `[TASK] <Name>:starting` / `:skipping (outputs valid)` / `:done (<s>s)`. The names are the `--task` values. |
| `[COUNT]` | `--perf-stats` | a count, e.g. `[COUNT] library-fragments-released: released=N entries=M retained=K scope=rescore-gap-fill` |
| `[PATH]` | `--perf-stats` | which code route the run took, e.g. `[PATH] second-pass-join: per-run runs=3` |
| `[TIMING]`, `[STAGE-WALL]`, `[BENCH]` | `--perf-stats` | timings the perf tools read |
| `[TRAIN]` | `--perf-stats` | which population a model trained on |
| `[DISK]` | `--diskstamp` | `[DISK] used: +12.34 GB since start, 812.50 GB free on D:` - the used-space change (signed) and free space in GB (1024^3 bytes, two decimals; used + free is the volume size) on the volume holding the run's per-file outputs - `--output-dir`, else the first input file's folder; with no inputs, `--output-dir` or `-o`'s folder. The volume is the mount point the path is under (`/mnt/data`, not `/`) and comes last on the line, since it may contain spaces. Measured on the whole volume, so another process writing there shows up too, and a run whose outputs span several volumes is measured on the first. A probe that fails writes no line. |
| `[MEM <label>]` | `OSPREY_LOG_MEMORY` | a memory probe |

Prose that the user asked for with an option (`--model-diagnostics`, `--training-export`,
an `OSPREY_*` setting) may carry a category tag (`[MODEL-DIAGNOSTICS]`,
`[TRAIN-EXPORT]`, `[BISECT]`, ...). The tag labels the line and stays ASCII; the text after
it is prose. In a plain default run `[TASK]` is the only tag.

**Warnings and errors are prose, not tags.** They start with `Warning:` and `Error:`, as in
Skyline's command line, and are translated with the rest of the text. The exit code and the
error lines always agree, as they do in Skyline:

| Exit code | Meaning |
|-----------|---------|
| 0 | success; no `Error:` line was written |
| 1 | failure; at least one `Error:` line says why |
| 2 | an `Error:` line was written but the run otherwise completed |

A script deciding whether a run failed reads the exit code. A script scanning a log for
errors matches `Error:` in every shipped language (`Error:`, `エラー：`, `错误：`) at the
start of the message, after any `--timestamp`/`--memstamp` columns - the shared
`CommandStatusWriter.IsErrorLine` does exactly that. If Osprey ever finds the two
disagreeing it repairs them and writes a `[PATH] exit-reconciled` line, which
`regression.ps1` treats as a failure.

Rules for code and for consumers:

- **Read tagged lines only.** A script or test that matches prose is a defect in the consumer,
  not a reason to freeze the prose.
- **Keyed lines are `[TAG] key: value` or `[TAG] key: name=value ...`.** Numbers use the
  invariant culture with no group separators. Adding a key is free; renaming one means updating
  its consumers (`regression.ps1`, the `ai/scripts/Osprey` tools) in the same change.
- **Every tag comes from `LogTag`** (`Osprey.Core/LogTag.cs`), and the route and count keys
  come from `LogKey` in the same file. Code writes `log.LogInfo(LogTag.COUNT, format, args)`
  through an `IOspreyLog`: that overload formats with the invariant culture, so a tagged line
  reads `12.3s` under every UI language. `OspreyLog.Write` is the one place that decides whether
  the line is emitted.
  `CodeInspectionTest.TestLogTagsComeFromLogTag` fails on a tag written as a string literal.

---

### Localization

Osprey's prose - the log, `--help`, warnings and errors - comes from resource files and follows
the user's culture, as Skyline's does:

- One `.resx` per assembly that writes user text: `OspreyCoreResources`, `OspreyIOResources`,
  `OspreyScoringResources`, `OspreyFDRResources`, `OspreyTasksResources` and `OspreyResources`
  (the exe). Each project opts in to ReSharper's `LocalizableElement` inspection with a
  `<Project>.csproj.DotSettings`, so a plain string literal fails `Build-Osprey.ps1 -RunInspection`.
- Translations are Japanese (`.ja.resx`) and Chinese (`.zh-Hans.resx`) only, produced by
  Skyline's translation pipeline (`pwiz_tools/Skyline/Executables/DevTools/ResourcesOrganizer`),
  which scans every `.resx` under `pwiz_tools`.
- Text written for a PERSON uses the current culture: in fr-FR a count reads `1 234 567` and a
  fraction `12,5 %`. Text written for a PROGRAM uses the invariant culture: every output file
  (blib, TSV report, FDRBench input, parquet, JSON, the embedded validity stamps) and every tagged log line.
  A run under any culture writes byte-identical files.
- `@"..."` marks text that is deliberately NOT translated: tagged lines, file headings and keys,
  argument and environment variable names, internal-invariant exceptions, and diagnostics reached
  only through an `OSPREY_*` setting.
- `--culture <name>` (internal, not in `--help`, as in Skyline) runs Osprey under a named culture
  instead of the OS one, e.g. `--culture fr-FR` or `--culture ja`. The unit tests take the same
  choice from `OSPREYDEV_TEST_CULTURE` (`Build-Osprey.ps1 -RunTests -Culture ja-JP`); fr-FR and
  tr-TR are test cultures for number formatting, not translation targets.

## Distributed execution (HPC)

Run with no `--task` for the whole pipeline in one process. For distributed (HPC /
workflow-engine) execution the pipeline splits at its join / fan-out boundaries into
four single-task workers — **one node = one `--task`**:

```
PerFileScoring (split, per file) → FirstPassFDR (join, all files)
    → PerFileRescoring (split, per file) → SecondPassFDR (join, all files)
```

Pass the **same** `--library` and search options to every task; the parquet integrity
check rejects inputs whose search/library hash does not match.

```bash
# split 1 — one process per mzML (writes <stem>.scores.parquet, <stem>.calibration.json beside each input)
Osprey --task PerFileScoring   -i s1.mzML -l hela.tsv -o out.blib --resolution unit --protein-fdr 0.01

# join 1 — one process over ALL runs (pass a sorted list so order is deterministic)
Osprey --task FirstPassFDR     --input-list runs.txt -l hela.tsv -o out.blib --resolution unit --protein-fdr 0.01
#   writes beside each parquet: <stem>.1st-pass.fdr_scores.bin, <stem>.reconciliation.json

# split 2 — one process per file (parquet + its two sidecars co-located)
Osprey --task PerFileRescoring -i s1.mzML -l hela.tsv -o out.blib --resolution unit --protein-fdr 0.01
#   writes: <stem>.scores-reconciled.parquet

# join 2 — one process over ALL runs, reading their reconciled parquets (writes out.blib)
Osprey --task SecondPassFDR    --input-list runs.txt -l hela.tsv -o out.blib --resolution unit --protein-fdr 0.01
```

- Every task names its runs by their **data files**, and the data file itself need not
  still exist: a task after Stage 4 is accepted when the run's `.scores.parquet` (or its
  reconciled sibling) is on disk, which is the state a staged worker directory is in.
  `--input-scores`, which named parquets instead, has retired - it was a second way of
  saying what `--task` already says.
- FirstPassFDR reconciliation is **order-sensitive**, so pass a deterministically sorted
  list. `--input-list` (one path per line) is what a cohort past a few hundred runs needs:
  446 `-i` paths is ~87% of the Windows command-line limit.
- Rehydration sidecars must travel with their parquet into each worker's working
  directory. Let the scheduler fan out (one file per split process) rather than
  `--parallel-files`, which is the single-node multi-file mode.

### The library build on a cluster

The one command (`--fasta`) splits the same way, one node per task, every node given the same
command line and its own `--task`. Each task reads only what the tasks before it wrote, and each
checkpoint is the file it writes, as in one process:

```bash
ARGS="-i s1.mzML -i s2.mzML -i s3.mzML --fasta human.fasta -o out.blib --training-input s2.mzML --resolution unit"
Osprey --task PredictTrainingLibrary $ARGS          # out.predicted/initial.blib
# the tuning runs' search: the four stages with --training-search, per-file stages one node per tuning run
Osprey --task PerFileScoring   $ARGS --training-search   # (--training-input <one run> on each per-file node)
Osprey --task FirstPassFDR     $ARGS --training-search
Osprey --task PerFileRescoring $ARGS --training-search   # writes out.predicted/training/<stem>.training.parquet
Osprey --task SecondPassFDR    $ARGS --training-search
Osprey --task TrainModel       $ARGS                     # out.model.zip, out.predicted/model/
Osprey --task PredictLibrary   $ARGS                     # out.predicted.blib (refused before TrainModel has run)
# the output's search: the four stages against out.predicted.blib, as above
Osprey --task PerFileScoring   $ARGS                     # (-i <one run> on each per-file node)
...
```

The chain has one shape whatever the number of runs: with one tuning run (the lab's habit)
`FirstPassFDR` has no other run to reconcile against, and `PerFileRescoring` still re-scores the run's
multi-charge consensus and writes its half of the second pass. Without `--training-input` the build is
`PredictLibrary` and the four stages. The library phases
are single-node tasks (a GPU node, when there is one: `--device gpu`); the tuning runs' search and
the output's search share the spectra cache, so a tuning run that is also an input is parsed once
when both searches see the same `--cache-dir` (or `--work-dir`). `--task-files` prints any node's
inputs and outputs.

Full detail: [15-hpc-scoring-split.md](15-hpc-scoring-split.md).

---

## Environment variables

Env vars are the escape hatch for experimental / diagnostic behavior that is not on the
CLI. **`Osprey --help-env` prints the full catalog**, generated from the declarations, in five
groups: *behavior* (changes the reported results), *allowances* (relax a check that would stop
the run), *performance* (how, not what), *harness* (early exits and limits; incomplete output)
and *diagnostics* (extra files or log lines). The list cannot drift from the code:

- Every variable is an `EnvVar` declared beside the code that reads it, and its constructor
  requires the group and a description. The only read of the environment is `EnvVar.Value`
  (`Osprey.Core/EnvVar.cs`); `CodeInspectionTest.TestEnvironmentReadThroughEnvVar` fails on
  `Environment.GetEnvironmentVariable` anywhere else.
- Any other set `OSPREY_*` name is a startup ERROR, as an unknown argument is, and the message
  names the closest catalogued name (`OSPREY_PASS2_QVALUES` ... did you mean
  `OSPREY_PASS2_QVALUE`?). Osprey claims the `OSPREY_` prefix.
- A switch that lists its values refuses any other value at startup (`OSPREY_PASS2_QVALUE`,
  `OSPREY_FDR_MODEL`, `OSPREY_DETERMINISTIC_MATH`,
  `OSPREY_SERIAL_READ_SCOPE`, `OSPREY_STUB_IDENTITY`): a value typo would otherwise run the
  default arm under the name of the one asked for. A retired arm is refused the same way:
  `OSPREY_STUB_IDENTITY` lists only `1|2`, and `OSPREY_BLOCK_READ_MB` accepts only a positive
  size, so the removed `=0` arms stop the run rather than time the default under their name.
- The log names every set switch and its value on one `Environment switches:` line at startup,
  so a log records which arm it ran. A run that sets none logs nothing new.

The catalog text is developer text and is not translated. The ones most likely to matter:

| Variable | What it does | Doc |
|----------|--------------|-----|
| `OSPREY_PICK_LDA` / `OSPREY_PICK_LDA_MODEL` | Learned linear pick model, **on by default**; `OSPREY_PICK_LDA=0` restores the legacy product pick, and `OSPREY_PICK_LDA_MODEL` overrides the built-in with a JSON file | [06](06-peak-detection.md) |
| `OSPREY_PICK_DUMP_CANDIDATES` | Dump per-candidate pick terms for offline model training | [peak-model-training.md](peak-model-training.md) |
| `OSPREY_TRAIN_PICK_RUN` | First-pass training selection, **on by default**: each precursor is represented by one uniformly drawn run's best candidate peak. `OSPREY_TRAIN_PICK_RUN=0` restores the pre-26.1 cross-run maximum. C#-only — Rust still takes the maximum | [07](07-fdr-control.md) |
| `OSPREY_MAX_TRAIN_SIZE` | Cap on training rows (default 300000). Unchanged by the 26.1 selection flip: at matched FDP, 300K and 1M are indistinguishable | [07](07-fdr-control.md) |
| `OSPREY_FIRST_PASS_TRAIN_SIZE` / `OSPREY_FIRST_PASS_ROUND2_SIZE` | Rows each run's own first-pass model trains on: round 1 (default `OSPREY_MAX_TRAIN_SIZE`), and round 2 (default two thirds of round 1, at most the global round-2 size). Both change the model key | [00](00-pipeline-architecture.md), In flight, item 5 |
| `OSPREY_SVM_C_TOLERANCE` | First-pass SVM C selection: keep the most regularized C within this fraction of the best inner-CV count (default 0.01, in [0, 1); anything else is a startup ERROR). 0 is the strict maximum, the pre-#4703 rule; Rust uses the 1% default with no opt-out, so leave it unset for cross-implementation comparisons. Set the same value on every node of a relay chain | [07](07-fdr-control.md) |
| `OSPREY_PASS2_QVALUE` | Names the second-pass q-value mode: `transfer`, the only one. Any other value is a startup ERROR - `percolator`, `transfer-compete` and `protein-compact` were removed | [12](12-second-pass-fdr.md) |
| `OSPREY_FDR_MODEL` | First-pass classifier: unset / `svm` = linear SVM (**default**), `gbdt` = **experimental** gradient-boosted trees (C#-only). An unrecognized value is a startup ERROR. Replaced the removed `--fdr-method` | [07](07-fdr-control.md) |
| `OSPREY_GBT_*` | GBDT hyperparameters; apply only under `OSPREY_FDR_MODEL=gbdt` | [07](07-fdr-control.md) |
| `OSPREY_DETERMINISTIC_MATH` | Exp/Log in GBDT training: unset / `1` = managed fdlibm port, bit-identical on Windows and Linux (**default**); `0` = `System.Math`, which calls the OS C library and can differ in the last bit between OSes (an A/B arm for timing and for reproducing pre-switch models; keys the gbdt tasks). Anything else is a startup ERROR | [07](07-fdr-control.md) |
| `OSPREY_MS2_CAL_MEAN` | Calibrate MS2 m/z by one mean offset, as Rust does: no unit-resolution offset curve, and overrides `OSPREY_MS2_CAL_CURVE_PPM`. For cross-implementation parity runs | [04](04-calibration.md#ms2-mz-offset-curve-ms2offsetcurvecs) |
| `OSPREY_MS2_CAL_CURVE_PPM` | **Experimental, opt-in**: calibrate MS2 m/z of ppm searches by an m/z-dependent offset curve instead of the mean (+5.7% precursors on one ZenoTOF 8600 ZT Scan run). C#-only | [04](04-calibration.md#the-ppm-curve-experimental-osprey_ms2_cal_curve_ppm1) |
| `OSPREY_DIAGNOSTICS` | Turns on the bundle of cross-impl bisection dumps (was the `-d` / `--diagnostics` argument) | [18](18-peptide-trace.md) |
| `OSPREY_DUMP_*` / `OSPREY_DIAG_*` | Cross-impl bisection dumps, one at a time | [18](18-peptide-trace.md) |

`--help-env` is the full set; the algorithm docs describe each in context. None of them is
promoted to an argument by being listed: the two levels stay distinct, and these are not
user-facing knobs.

---

## Notes

- **Exit codes.** A failing run returns a non-zero process exit code, so a workflow
  engine can gate on it.
- **`--help` formats.** `Osprey --help html` writes the same reference as HTML;
  `Osprey --help <Section>` prints one group (e.g. `Osprey --help "FDR & Protein Inference"`).
- **Value validation.** Osprey's tokenizer does **not** reject values outside the listed
  set - an unrecognized `--fdr-level` value warns and falls back to the default rather than
  erroring. An unknown ARGUMENT is an error, and that includes the removed `--fdr-method`.
- **Option spelling.** Names are hyphenated (`--run-fdr`). An underscore in a typed name is
  read as a hyphen (`--run_fdr`), a rule that exists for the library-build options Carafe
  users have in scripts with Carafe's spelling; the help lists every option in the standard
  form.

## Divergences from the Rust CLI

The C# CLI is a redesign, not a flag-for-flag port; the output is unchanged. The
recurring differences (all in [DIVERGENCES.md](DIVERGENCES.md)):

- **HPC flags.** The Rust `--no-join` / `--join-at-pass` / `--join-only` family is
  replaced by the single `--task {PerFileScoring|FirstPassFDR|PerFileRescoring|SecondPassFDR}`
  selector. See [15-hpc-scoring-split.md](15-hpc-scoring-split.md).
- **No `--fdr-method`.** Rust's `--fdr-method {percolator|mokapot|simple}` has no C#
  counterpart and is rejected as an unknown argument (removed with no alias, #4543). The
  only choice left is the classifier inside the Percolator framework, and it moved to the
  `OSPREY_FDR_MODEL` environment variable (unset / `svm` = linear SVM, `gbdt` = the
  experimental C#-only trees). `simple` was deleted and Mokapot was never wired. A Rust
  command line that passes `--fdr-method percolator` must drop it. See
  [07-fdr-control.md](07-fdr-control.md).
- **`--fdr-level`.** No `protein` value (the enum is `precursor | peptide | both`);
  protein q-values are computed and reported but cannot gate the blib from the CLI.

# 01. Architecture: Quasar.exe, the Harness, and the One-Binary Target

> Pipeline stage: cross-cutting (all stages). Spec: [Pipeline overview](00-spec.md#pipeline-overview),
> [5a Streaming](00-spec.md#5a-what-to-port), [Data model and file formats](00-spec.md#data-model-and-file-formats).

Quasar is meant to be one program: raw file in, pseudo-spectra out as mzML, Quasar Searching
them in the same process, and Osprey's Percolator, reconciliation and the blib inside the same
binary ([spec Stage 5](00-spec.md#stage-5-quasar-search)). Today the work is split
in two. **Quasar.exe** runs Stages 1 to 4 of the spec and writes the pseudo-spectrum mzML and the
clusters sidecar. The **SageSharpPercolator harness prototype**, a scratch console program outside
this repository, runs everything after that: the Quasar Search, prediction, Osprey's raw-data
scores, per-run Percolator, the in-source fragment rule, cross-run reconciliation and the blib.
The harness is the reference implementation for the port; this document maps both halves, what
each step keeps in memory, and the shape the ported program is to take.

---

## The two halves today

### Quasar.exe (Stages 1 to 4)

| Project | Contents | Status |
|---|---|---|
| `Quasar` | `Program` (command line), `QuasarPipeline` (the run loop), `Rescoring/` (candidate rescoring, [13](13-candidate-rescoring.md#port-stage-1-rescoring-in-quasarexe)) | Quasar.exe |
| `Quasar.Core` | `Traces/` (`TraceBuilder`, `ElutionPeaks`, `TraceFile`), `Elution/` (EMG shape, fits, NNLS, noise model, ported from datum), `Clustering/` (`WindowClusterer`, `KnownTemplates`, `PrecursorFinder`), `Output/` (`PseudoSpectrum`, `PseudoSpectrumMzmlWriter`) | Quasar.exe |
| `Quasar.Features` | Hardklor, Kronik, the `.hk` file and peptide-like accounting, ported from Glimpse | Quasar.exe |
| `Quasar.IO` | `RunReader` (raw or mzML through ProteoWizard), `OspreyRunReader` (known precursors from an Osprey blib), `ClustersSidecarWriter`, `PwizEnvelopeModel` | Quasar.exe |
| `Quasar.Search` | The Sage port ([06](06-quasar-search.md)) | Built and tested; referenced by Quasar.exe but not called |
| `Quasar.Test` | 105 MSTest tests (core math, file I/O, pipeline, Quasar Search against Rust Sage) | Gate |

Quasar references `Osprey.Chromatography` (the CWT detector), `Osprey.IO` (blib reading and writing),
`Osprey.Scoring` (coelution scoring, for `--rescore`) and `Osprey.FDR` (Percolator, for `--rescore`) directly, and reads vendor files through pwiz-sharp.
`package.ps1 -IAgreeToVendorLicenses` publishes one self-contained `Quasar.exe` (win-x64, 154 MB on
2026-11-27) with the vendor readers, Quasar Search and Osprey.FDR; run alone in an empty folder it gave
output identical to the development build except for the recorded command line.

The command line (`Program.ParseSettings`):

```text
Quasar -i <raw|mzML> [-o <out>.quasar.mzML] [--windows a-b] [--threads n]
       [--features all|unassigned] [--osprey-blib <blib>]
       [--resolution auto|hram|unit] [--mz-tolerance <Th>] [--hardklor-correlation <c>]
       [--save-traces <dir>] [--traces-only]
       [--post-groups off|apex|coelution] [--precursor-copies on|off] ...
```

(`Quasar --help` lists every switch, including the template-group and post-group settings.)

| Option | Default | Effect |
|---|---|---|
| `--threads` | processor count | Windows clustered at once |
| `--windows` | all | Inclusive window index range, numbered in the full isolation scheme |
| `--features` | `all`, or `unassigned` when `--osprey-blib` is given | `unassigned` loads Osprey's run-level 1% precursors as known templates ([04](04-clustering.md#known-templates)) |
| `--resolution` | `auto` | `auto` picks unit resolution when Hardklor cannot search the MS2 analyzer ([02](02-reading-and-peak-shape.md#step-2-analyzer-and-resolution)) |
| `--mz-tolerance` | 0.2 Th | Unit-resolution linking tolerance |
| `--hardklor-correlation` | 0.98769 | Hardklor's envelope cosine ([03](03-hardklor-features-and-traces.md#step-1-hardklor-isotope-envelopes)) |
| `--post-groups` | `apex` (since 2026-11-29) | A group spectrum per cluster with partners whose apexes are within 1 FWHM, beside the clusters' own; `off` writes the clusters' spectra alone ([04](04-clustering.md#post-fit-groups-clustergrouper-apex-by-default)) |
| `--precursor-copies` | `off` (since 2026-11-29) | `off` lists each spectrum's candidates after its window precursor in the one mzML, for Quasar Search's `all_precursors`; `on` writes a copy per candidate to `<stem>.quasar.precursors.mzML` instead ([05](05-boundaries-areas-and-pseudo-spectra.md#precursor-candidates)) |
| `--rescore` | off | Candidate rescoring after the mzML is written, with a Quasar Search configuration: index-step candidates, label-symmetric pairs, a predicted library that grows across runs, Osprey's scoring at the candidates' bounds and its Percolator ([13](13-candidate-rescoring.md#port-stage-1-rescoring-in-quasarexe)); needs `--rescore-model` and `--rescore-osprey`, takes `--rescore-top-k`, `--rescore-cache`, `--rescore-fasta`, `--rescore-cache-seed`, `--rescore-calibration` |

Outputs, beside `-o` (default `<stem>.quasar.mzML` beside the input):

| File | One record per | Doc |
|---|---|---|
| `<stem>.quasar.mzML` | accepted cluster, and post-fit group; a precursor with only the isolation window, then the precursor candidates | [05](05-boundaries-areas-and-pseudo-spectra.md#the-pseudo-spectrum-mzml) |
| `<stem>.quasar.precursors.mzML` (with `--precursor-copies on`) | precursor candidate (a copy of its cluster or group per candidate); `<stem>.quasar.mzML` then lists no candidates | [05](05-boundaries-areas-and-pseudo-spectra.md#precursor-candidates) |
| `<stem>.quasar.clusters.parquet` | cluster member | [05](05-boundaries-areas-and-pseudo-spectra.md#the-clusters-parquet) |
| `<stem>.wNNN.traces.bin` (with `--save-traces`) | window's traces | [03](03-hardklor-features-and-traces.md) |
| `<stem>.rescore.tsv`, `<stem>.rescore.blib` (with `--rescore`) | scored library entry; passing target precursor | [13](13-candidate-rescoring.md#port-stage-1-rescoring-in-quasarexe) |
| `<cache>/quasar-library.<hash>.blib` and its `.delta-*.blib` (with `--rescore`) | predicted precursor (targets and decoys, `DecoyPairs`), shared by runs | [13](13-candidate-rescoring.md#port-stage-1-rescoring-in-quasarexe) |

### The SageSharpPercolator harness prototype (Stages 5 and 6)

The harness is a console program kept with the session notes, not in this repository. It
references the Release build of Quasar (Quasar Search, Osprey.FDR, pwiz-sharp, and `Quasar.Test`'s mzML
reader), `Osprey.Scoring`, `CarafeSharp.Models` and `CarafeSharp.Core`, and TorchSharp 0.106.0 with
the CPU libtorch 2.10.0. Its source files map one to one onto the steps to port:

| Step | Harness file | Doc |
|---|---|---|
| Quasar Search in process, per run; paired Percolator entries; tiered variant | `Program.cs`, `PsmTableBuilder.cs`, `CandidateTable.cs`, `DigestClassifier.cs` | [06](06-quasar-search.md), [09](09-percolator.md) |
| Predicted RT features | `RtFeatures.cs` | [07](07-prediction-rt-and-spectra.md) |
| Osprey raw-data scores at the cluster peak | `OspreyRawScores.cs`, `RawWindows.cs`, `TorchSetup.cs` | [08](08-raw-data-scores.md) |
| Per-run Percolator, run and experiment q | `OspreyScorePass.cs` | [09](09-percolator.md) |
| In-source fragment rule | `InSourceFragments.cs` | [10](10-in-source-fragments-and-blib.md) |
| Cross-run reconciliation | `Reconciliation.cs`, `ClusterTable.cs` | [11](11-consensus-and-reconciliation.md) |
| Blib export (per run, and reconciled) | `BlibExport.cs` | [10](10-in-source-fragments-and-blib.md) |

It reads Quasar's mzML per run (with `--precursor-copies on`, both files), the raw files, a Sage JSON configuration and the FASTA,
and writes per variant `<variant>.<scoring>.entries.tsv` (every entry with its features, score,
run and experiment q-values and PEP), `summary.txt`, and with reconciliation
`reconciled.entries.tsv`, `reconciled.counts.txt`, `<run>.peak-model.json` and the blibs. Its
recommended defaults are listed where each step is described. The one-file default output (`--precursor-copies off`)
is searched with a configuration that sets `all_precursors` (for example
`C:\temp\quasar-runs\multiprec\tryptic-wide-psms10-peaks500-allprec.json`) and the mzML itself as
`--candidates`, by a harness build that reads candidates from it (`bin-multiprec`); older builds and
configurations expect the two files (`--precursor-copies on`). Internal Osprey members it needs
are reached by reflection; the port needs them public (or `InternalsVisibleTo Quasar`):

- the q-value functions of `Osprey.FDR` (`PercolatorQValues` experiment precursor and peptide q,
  `ClampExperimentQToBestRunFlat`, `ComputePepWinnerMap`), called from `OspreyScorePass`;
- `SgWeightedSweep.ComputeCosineAtScan` in `Osprey.Scoring`;
- `OspreyBlibWriter`'s inner writer, for peak annotations.

`MedianPolishFragmentFits`' top-3 mean, median and good-fit count are reimplemented in the harness,
and the decoy text rule is copied from Quasar Search's reversal; the port should call the originals.

---

## What each step holds, reads and writes

Osprey's architecture rule applies to Quasar: nothing resident may grow as runs times entries
([Osprey 00](../../Osprey/docs/00-pipeline-architecture.md)). Quasar.exe processes one run; the
harness holds every run of an analysis at once, which is acceptable for a few runs and is the main
memory change the port has to make.

| Step | Held in memory | Reads | Writes | Status |
|---|---|---|---|---|
| Read ([02](02-reading-and-peak-shape.md)) | Every MS2 spectrum of the selected windows as `double[]` m/z and intensity, with its injection time and analyzer; the MS1 spectra for the precursor tiers | raw file or mzML | - | Quasar.exe |
| Peak shape ([02](02-reading-and-peak-shape.md)) | Six sampled windows' envelopes and traces, transiently | - | - | Quasar.exe |
| Per window ([03](03-hardklor-features-and-traces.md) to [05](05-boundaries-areas-and-pseudo-spectra.md)) | The window's scans with their envelopes, its traces (sparse), templates and fit layout; up to `--threads` windows at once | - | optional traces file; the window's row group of the clusters parquet | Quasar.exe |
| End of run | Every pseudo-spectrum, until the mzML is written | - | the mzML (two files with `--precursor-copies on`) | Quasar.exe |
| Search ([06](06-quasar-search.md)) | The fragment index (tryptic build peak 3.04 GB, full semi-tryptic 20.9 GB after the memory work) and the spectra | the mzML files, FASTA | - | Harness, to port |
| PSM table ([09](09-percolator.md)) | Every PSM's features and its peptide form; the database is released once the table is built | - | - | Harness, to port |
| Prediction ([07](07-prediction-rt-and-spectra.md)) | Chronologer and AlphaPeptDeep models; one prediction per peptide form (and charge for MS2) | model files | - | Harness, to port |
| Raw-data scores ([08](08-raw-data-scores.md)) | One pass's windows of raw spectra (four passes by default) and the predicted spectra | raw file (a header pass, then the passes) | - | Harness, to port |
| Percolator ([09](09-percolator.md)) | Feature rows per run; the trained per-run models | - | entries TSV | Harness, to port |
| Reconciliation ([11](11-consensus-and-reconciliation.md)) | One peak per run and precursor for every run, the consensus, every run's frozen peak model | the mzML files (cluster table), the raw files again for rescoring | `reconciled.entries.tsv`, `<run>.peak-model.json` | Harness, to port |
| Blib ([10](10-in-source-fragments-and-blib.md)) | The passing precursors' peaks | the raw files again | blib, `.precursors.tsv` | Harness, to port |

### Measured cost

| Run | Wall time | Peak memory | Source |
|---|---|---|---|
| Quasar.exe, Astral run 55, 8 threads, dense traces (r8, 2026-11-26) | 1,764 s | 40.4 GB working set | TODO, night of 2026-11-26 |
| Quasar.exe, same, sparse traces (r9) | 1,551 s | 19.2 GB | `C:\temp\quasar-runs\r9` |
| Quasar.exe, run 55, 16 threads, idle machine (cmp55, 2026-11-27) | 13.3 min | 22.7 GB | `C:\temp\quasar-runs\cmp55` |
| Quasar.exe, run 55, 16 threads, fixed run shape (2026-11-28; the per-template EMG refit 802.8 s back to back) | 446.0 s, 464.0 s on a rerun | not measured | `C:\temp\quasar-runs\groups\fixed`, `groups-default\default` |
| Harness, run 55, Quasar Search and Percolator without prediction (cmp55) | 2.6 min tryptic, 7.3 min semi-tryptic | 49 GB (semi-tryptic) | `C:\temp\quasar-runs\cmp55` |
| Harness, run 55 tryptic, search through the `+rt` scoring | 362 s | 10.4 GB working set | `C:\temp\quasar-runs\cmp55\sagesharp-rt\tryptic` |
| Harness, run 55 semi-tryptic, before the Quasar Search memory work | 662 s | 53.4 GB | `C:\temp\quasar-runs\cmp55\sagesharp-rt\semi` |
| Harness, three runs with reconciliation, human database, 8 threads (2026-11-28) | 19.2 min | 19.7 GB private | `C:\temp\quasar-runs\recon\full-dev6-t8\human` |
| Harness, three runs, entrapment database | 22.5-38.5 min | 23.7-25.9 GB private, 31 GB working set | `C:\temp\quasar-runs\recon\full*\entrap` |

After the Quasar Search memory work the three-run peak (about 20 GB private) is set by the later
stages (raw-data scores, Percolator, reconciliation), not by the search, so they are the next
memory target ([06](06-quasar-search.md#memory)).

---

## The one-binary target

**Status: Planned.** The spec's streaming design ([5a](00-spec.md#5a-what-to-port)): Quasar Search
builds its fragment index from the FASTA while Stages 1 and 2 run; windows are clustered in
parallel, and each accepted cluster's pseudo-spectrum goes onto a bounded queue
(`System.Threading.Channels`) that Quasar Search workers read. The mzML is still written from the same
queue for inspection and for comparison with Rust Sage, but off the critical path. This works
because Sage scores each spectrum independently; the steps that need every PSM (Sage's LDA and
RT model) are the ones not ported. Output must not depend on arrival order, so PSMs are sorted by
stable spectrum id before Percolator, and a streamed run must give the same PSMs as a run from the
written mzML. Percolator, reconciliation and the blib stay join steps after the stream ends.

### Planned HPC task split

The same four tasks as Osprey's ([Osprey 15](../../Osprey/docs/15-hpc-scoring-split.md)),
alternating fan-out and join. Every task writes its own file with a validity stamp, so a rerun
skips finished work.

| Task | Shape | Quasar work | Writes |
|---|---|---|---|
| Per-file scoring | fan-out, one run per node | Stages 1 to 5: clustering, Quasar Search, prediction, raw-data scores; the run's discovery model and peak-level model, trained and frozen | `<stem>.quasar.mzML`, `<stem>.quasar.clusters.parquet`, `<stem>.sage.parquet`, the two model files |
| `FirstPassFDR` | join | First-pass experiment q; the consensus RT and the passing sets | `<blib-stem>.1st-pass.consensus.json` |
| `PerFileRescoring` | fan-out | The run's plan (keep, move, gap fill), the rescore with its frozen peak model | `<stem>.reconciliation.json`, `<stem>.sage-reconciled.parquet` |
| `SecondPassFDR` | join | Run q per stratum, experiment q, protein FDR, the blib | `<output>.blib` |

The consensus and planning core of Osprey (`ConsensusRts`, `ReconciliationPlanner`,
`FrozenModelScorer`, `RunFirstPassModel`, `PercolatorEngine.ScoreRunWithOwnModel`,
`ProteinFdrEngine`) is public and works on in-memory `FdrEntry` lists; Osprey's per-run glue in
`Osprey.Tasks` is internal and parquet-shaped, so Quasar writes small adapters of its own. The
streaming forms (`ConsensusRts.Accumulator`, `StreamingFdr.CompeteOneFile` with
`FoldFileContribution`) keep the joins bounded for cohorts.

---

## Determinism

- **Quasar.exe.** Windows are clustered in parallel, but each window's result depends only on its
  own traces, and spectra are written sorted by window, then template id, then candidate order.
  Window 81's member pairs (109,430, hash 305795133743) were the identity check for the
  memory and speed changes that were meant to leave clustering unchanged.
- **Harness.** Base ids are assigned in spectrum (file) order and each spectrum's PSMs in rank
  order, so the Percolator input does not depend on thread timing; Quasar Search breaks score ties
  deterministically. Two things still change results:
  - the torch thread count of the MS2 prediction (`--threads`): 8 and 16 threads give cosine
    features differing by about 1e-6 relative, which moves the GBDT
    ([07](07-prediction-rt-and-spectra.md#torch-thread-count));
  - Osprey's process-wide environment variables (`OSPREY_FDR_SEED`, `OSPREY_MAX_TRAIN_SIZE`,
    `OSPREY_GBT_*`, `OSPREY_RECONCILIATION`), which the port should log or refuse
    ([09](09-percolator.md#seed-sensitivity)).

## Open items

1. Port the harness into Quasar (Quasar Search in process, Osprey.FDR, Osprey.Scoring, CarafeSharp)
   and make the internal Osprey members it uses public.
2. Stop holding every MS2 spectrum as `double[]`, and write the spec's `<stem>.traces.parquet`
   cache instead of the session-format traces file.
3. The streaming queue between clustering and search, and the four-task HPC split with validity
   stamps (the clusters parquet carries tool, version and command line, not yet a settings hash).
4. Replace the hand-built mzML writer with pwiz-sharp's `MSData` and `MSDataFile.Write`
   (indexed mzML), so all mass-spectrometry file I/O goes through ProteoWizard.
5. Version stamping (the package still carries the 26.1.1.0 placeholder).

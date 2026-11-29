# Quasar algorithm documentation

Deep-dive documentation of the algorithms in **Quasar**, the spectrum-centric companion to
[Osprey](../../Osprey/docs/README.md). Quasar turns the peptide-like MS2 signal of a DIA run into
deconvoluted, background-subtracted pseudo-spectra, one per co-eluting cluster, searches them with
**Quasar Search** (a C# port of Sage), controls FDR with Osprey's Percolator, reconciles peptides across
runs, and writes a blib of observed fragment areas that Skyline and Osprey can read.

The design and its rationale are in the spec, [00-spec.md](00-spec.md). These documents describe the
algorithms **as they work now**, stage by stage, with the real thresholds, defaults and code
locations, the measured evidence for each choice, and what is still open. Where the spec already
explains why a step exists, the documents link to it instead of repeating it.

## Pipeline overview

For each run, Quasar reads the raw file through ProteoWizard, measures the run's typical peak
shape, finds isotope envelopes in every MS2 scan with Hardklor and links them across scans with
Kronik into **Hardklor features**, which become **anchor traces**; every other centroid is linked
into a **centroid trace**. Within each isolation window, the anchors are grouped into shared
exponentially modified Gaussian (EMG) **templates**, every trace is fitted to the templates by
weighted non-negative least squares, and a likelihood-ratio test decides which traces are members
of which template's **cluster**. Each accepted cluster gets median-CWT boundaries, member areas
from the fit, and precursor candidates, and is written as one pseudo-spectrum to mzML, listing its
candidates after the isolation window; each cluster with co-eluting partners also leads a group
spectrum, the union of their members. Quasar Search searches the pseudo-spectra, every precursor of a
spectrum in one pass; CarafeSharp predicts each matched peptide's retention time and
fragment intensities; Osprey's raw-data scores are computed at the cluster's peak on the top 6
predicted fragments; and Osprey's gradient-boosted Percolator trains one model per run. Across
runs, Osprey's consensus RT and reconciliation planner keep, move or gap-fill each peptide in every
run, a second, peak-level model rescores the planned peaks, and q-values are recomputed over each
run's complete population before the blib is written.

```text
 raw file ──> 02 read, peak shape ──> 03 Hardklor features + traces ──> 04 templates + window fit
                                                                                │
              05 boundaries, areas, precursor candidates, pseudo-spectrum mzML <┘
                                   │
                                   v
              06 Quasar Search ──> 07 predicted RT and spectra ──> 08 raw-data scores
                                                                              │
              09 Percolator (per run, GBDT) <─────────────────────────────────┘
                                   │
                                   v
              10 in-source fragment rule ──> 11 consensus + reconciliation ──> 10 blib
```

## Status of each step

Each step in these documents carries one of these statuses:

| Status | Meaning |
|---|---|
| **Quasar.exe** | Implemented in the Quasar command-line program on `Skyline/work/20261126_quasar`. |
| **Harness, to port** | A working prototype in the SageSharpPercolator harness, a scratch console program outside this repository that runs Quasar Search, Percolator, the prediction features, reconciliation and the blib export against Quasar's output. It is the reference implementation for the port into Quasar. |
| **Planned** | Described in the spec, not yet written. |
| **In progress** | On a work branch, not merged; named where it appears. |

Today Quasar.exe covers Stages 1 to 4 of the spec (raw file to pseudo-spectrum mzML and the
clusters sidecar). Quasar Search is a project in the Quasar solution and is tested against Rust Sage,
but Quasar.exe does not call it yet; the search, FDR, reconciliation and blib run in the harness.
See [01-architecture](01-architecture.md).

## Ordered index

The documents are numbered in pipeline order: read them top to bottom and you follow a run from
the raw file to the reconciled blib.

| # | Doc | What it covers |
|---|-----|----------------|
| 00 | [spec](00-spec.md) | The design spec: goals, stages, file formats, milestones and decisions. |
| 01 | [architecture](01-architecture.md) | Quasar.exe against the harness today; the one-binary target; what each step holds in memory and reads or writes; the planned HPC task split. |
| 02 | [reading-and-peak-shape](02-reading-and-peak-shape.md) | Reading raw files through ProteoWizard, analyzer detection (HRAM against unit resolution), ion conversion, and the run's peak-shape measurement. |
| 03 | [hardklor-features-and-traces](03-hardklor-features-and-traces.md) | Hardklor isotope envelopes, Kronik linking into Hardklor features, anchor and centroid traces, the intensity floor, unit-resolution elution-peak anchors, and their cost. |
| 04 | [clustering](04-clustering.md) | Template-first clustering: anchor components, greedy grouping with the run's fixed peak shape, template groups, the NNLS window fit, the delta chi-square membership test, forward selection, the residual pass and acceptance; the diagnosis of split and absent peptides; rejected experiments; work in progress. |
| 05 | [boundaries-areas-and-pseudo-spectra](05-boundaries-areas-and-pseudo-spectra.md) | Median-CWT boundaries, member areas, precursor candidate tiers 1 to 3, the pseudo-spectrum mzML files and the clusters parquet. |
| 06 | [sagesharp](06-quasar-search.md) | The Sage port (bit-identical to Rust Sage), the database and fragment index, wide-window search, the PSM features, the memory work, and m/z (Th) tolerances for unit resolution. |
| 07 | [prediction-rt-and-spectra](07-prediction-rt-and-spectra.md) | CarafeSharp's Chronologer RT with the AlphaPeptDeep fallback, the cross-fitted per-run calibration, AlphaPeptDeep MS2 prediction, decoy symmetry, the device choice and torch thread-count reproducibility. |
| 08 | [raw-data-scores](08-raw-data-scores.md) | Osprey's XCorr, Savitzky-Golay scores, median polish and coelution at Quasar's cluster peak on the top 6 predicted fragments; single-feature AUCs and ablations. |
| 09 | [percolator](09-percolator.md) | Osprey.FDR's GBDT with one model per run, paired target-decoy competition, run and experiment q-values, the tiered variant against all ranks, entrapment, and the seed sensitivity. |
| 10 | [in-source-fragments-and-blib](10-in-source-fragments-and-blib.md) | The post-FDR in-source fragment rule, and the blib: a fixed predicted fragment set per precursor that never drops a fragment, its boundaries and areas. |
| 11 | [consensus-and-reconciliation](11-consensus-and-reconciliation.md) | Cross-run reconciliation: consensus RT, label-symmetric planning (keep, move, gap fill), the frozen peak-level model, pooled strata, experiment and protein FDR, why q is recomputed rather than transferred, and the three-run results. |
| 12 | [validation](12-validation.md) | Entrapment methodology, the coverage analysis against Osprey, and the run-55 and three-run comparisons with Osprey and DIA-Umpire. |
| 13 | [candidate-rescoring](13-candidate-rescoring.md) | Osprey's coelution scoring of every fragment-index candidate at its pseudo-spectrum's bounds (Harness, to port): label-symmetric pair selection, prediction, top-3 bounds, Osprey FDR, the run-55 results, its limits, lessons from MSFragger-DIA and the port plan. |

## Terminology

| Term | Meaning |
|---|---|
| Isotope envelope | One charge state's isotope peaks in one scan, as Hardklor finds them. |
| Hardklor feature | An isotope envelope persisting across scans: Hardklor's per-scan envelopes linked by Kronik. On HRAM data each becomes an anchor trace. |
| Anchor trace | A trace that can seed a template: a Hardklor feature on HRAM data, or a centroid trace holding an elution peak on unit-resolution data. |
| Centroid trace | The other MS2 centroids of a window, linked across scans; they join clusters but never seed them. |
| Template | One EMG elution shape shared by every member of a cluster. |
| Cluster | A template and the traces the window fit assigns to it; one pseudo-spectrum. |
| Run | One LC-MS/MS acquisition (one raw file). Code and file names say "file" or "stem". |

## Where things are

Documentation of the code lives here, beside it. How the team works on Quasar (machines, data
locations, run layouts, session notes and the progress log) lives in pwiz-ai:
`todos/active/TODO-20261126_quasar.md` holds every dated measurement these documents cite. Result
paths quoted under "Validation" are where those measurements were written.

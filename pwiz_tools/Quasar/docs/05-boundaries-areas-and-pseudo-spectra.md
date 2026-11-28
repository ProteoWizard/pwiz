# 05. Boundaries, Areas, Precursor Candidates and Pseudo-Spectra

> Pipeline stage: Stages 3e, 3f and 4. Spec: [3e](00-spec.md#3e-boundaries-and-areas),
> [3f](00-spec.md#3f-precursor-candidates), [Stage 4](00-spec.md#stage-4-pseudo-spectrum-mzml).
> Status: Quasar.exe, except where a step says otherwise.

Each accepted cluster ([04](04-clustering.md)) becomes one centroided MS2 **pseudo-spectrum**: its
members' areas at deconvoluted m/z, with the cluster's apex, median-CWT boundaries and EMG shape as
metadata. Clusters that have a precursor candidate are also written once per candidate to a second
mzML, so a search can use a narrow precursor tolerance; every cluster is in the first mzML,
searched with the isolation window as the precursor tolerance. A parquet sidecar keeps what mzML
cannot carry neatly: one row per member with its area, shared fraction and membership statistic.

---

## Inputs and outputs

| | What | Where |
|---|---|---|
| Reads | Each window's accepted clusters, its scan times, the MS1 scans (for tier 1) | `QuasarPipeline.Run` |
| Holds | Every pseudo-spectrum of the run (`ConcurrentBag`) until the end; the clusters parquet is streamed one row group per window | |
| Writes | `<stem>.quasar.mzML`, `<stem>.quasar.precursors.mzML`, `<stem>.quasar.clusters.parquet` | `PseudoSpectrumMzmlWriter`, `ClustersSidecarWriter` |

---

## Boundaries

`QuasarPipeline.Boundaries`. Each accepted cluster's boundaries come from Osprey's median CWT
consensus over its members ([Osprey 06](../../Osprey/docs/06-peak-detection.md#step-2-cwt-consensus-peak-detection)):

1. Take the template's 5% height crossings (left, right) and its half-height width (FWHM), and the
   scans from `left - span` to `right + span` (span = right - left).
2. If that range has at least 5 scans and the cluster at least 2 members, pass every member's trace
   over it, unchanged, to `CwtPeakDetector.DetectConsensusPeaks(xics, 0.0)`: the scale from the
   members' median FWHM (clamped to 2 to 20 scans), Mexican hat convolution, pointwise median across
   members, zero-crossing boundaries at plus and minus 2 sigma with the 5% valley guard.
3. Keep the consensus peak whose apex is closest to the template's mode, if it is within 0.5 FWHM
   of it.
4. Otherwise, the template's own 5% height crossings.

These boundaries go into the pseudo-spectrum (`start_rt`, `end_rt`) and the clusters parquet. The
blib does **not** use them: it measures each identified peptide's boundaries again on its own
predicted fragments ([10](10-in-source-fragments-and-blib.md)).

**Not implemented**: the spec passes a shared member's data minus the other clusters' fitted parts,
so a co-eluting peptide's share does not move the boundaries; Quasar.exe passes the raw member
trace.

## Areas

A member's area is its amplitude `a_k` from the final window fit ([04](04-clustering.md#step-3-the-final-window-fit-and-membership-3a-3b)):
the template has unit area on the minutes axis and traces are in ions, so the area is in
ions x minutes. Background is modeled by the fit's baseline and shared signal is split by the
fit, so these areas are background-subtracted and corrected for shared fragments. They are the
pseudo-spectrum's intensities.

**Not implemented**: the spec's robust-area check (the Consensus EMG integrator's median of y/g over
the points where the template is at least 5% of its peak, replacing the fitted area and flagging the
member when they disagree). `ConsensusEmgIntegrator` is ported and tested
(`EmgTest.TestConsensusEmgRejectsMinorityInterference`) but not called.

## Precursor candidates

Each accepted cluster gets precursor candidates from three tiers (`PrecursorFinder`,
`Quasar.Core/Clustering/PrecursorFinder.cs`). Unit-resolution runs get none.

### Tier 1: MS1

`PrecursorFinder.FromMs1`, driven by the cluster's template, not by MS1 envelopes:

1. Build MS1 centroid traces as in Stage 1 (10 ppm), over the m/z range that can hold an envelope
   reaching into the isolation window [low, high]: from `low - 2 x 1.0033548 / 2 - 0.01` to
   `high + 1.0033548 / 2 + 0.01` (`Ms1Range`).
2. Keep each MS1 trace whose highest point inside the template's segment is within `ApexTolerance`
   of the template's mode and which the template explains (the membership test of
   [04](04-clustering.md#membership-templatefitresultismember) on the MS1 scan axis).
3. Group the kept m/z into isotope series: for charge 2 to 4, a peak with its next isotope
   (`+ 1.0033548 / z`, within 10 ppm) kept and its previous one not is a monoisotopic peak.
4. It is a candidate when its monoisotopic peak or one of its next two isotopes lies in the
   isolation window (the window edge can clip the monoisotopic peak).

Finding MS1 envelopes first with Hardklor and Kronik matched few of Osprey's precursors (in window
81, 115 of 205 had an MS1 peak at the apex, 91 a Hardklor envelope, 9 a Kronik feature peaking
within 1.3 s), which is why tier 1 starts from the template.

### Tier 2: unfragmented precursor in MS2

`PrecursorFinder.UnfragmentedInMs2`: every anchor member of charge 2 or more whose monoisotopic m/z
at its own charge (or one of its next two isotopes) lies in the isolation window. Its pseudo-spectrum
copy leaves that member out of the fragment list.

**Not implemented**: the spec's checks that a tier 2 precursor is heavier than every fragment-like
member, that complementary b/y pairs sum to its mass and that expected neutral losses sit at the
right offsets.

### Tier 3: none

No candidate: the cluster is searched only from the first mzML, with the isolation window as the
precursor tolerance (wide-window mode, [06](06-sagesharp.md#wide-window-search)). **Planned**: a mass
proposed by complementary pairs (the QCorr idea, Venable et al., Anal Chem 2006), tried first with a
narrow tolerance; charge from 2 to 4 and never below the highest fragment charge plus one.

### How the search uses the tiers

**Status: Harness, to port.** The harness reads `<stem>.quasar.precursors.mzML` (`CandidateTable.cs`)
and marks a PSM **supported** when a candidate of its cluster has the same charge and

```text
| (candidate neutral mass - k x 1.0033548 - peptide mass) / peptide mass | <= 10 ppm
k in -1..+2 for tier 1, -1..+3 for tier 2; tier 1 first, then the smallest error
```

The peptide's mass decides, so a decoy is supported exactly as its target. Six features follow:
`support_ms1`, `support_ms2_only`, `support_none`, `support_ppm` (signed, 0 when none),
`cluster_has_candidate`, `cluster_candidates`. The **tiered** variant keeps rank 1 plus every lower
rank with support ([09](09-percolator.md#variants-best-tiered-chimeric)).

## The pseudo-spectrum mzML

`QuasarPipeline.ToPseudoSpectrum`, written by `PseudoSpectrumMzmlWriter`
(`Quasar.Core/Output/PseudoSpectrumMzmlWriter.cs`):

| Field | Value |
|---|---|
| `id` | `run=<stem> window=<n> cluster=<k>`; a candidate copy appends ` precursor=<m/z>/<z> tier=<t>` (the tier keeps it unique: a tier 2 precursor is usually also tier 1) |
| scan start time | the template's mode (the apex), minutes |
| isolation window | the DIA window's target and lower and upper offsets |
| selected ion | none in `<stem>.quasar.mzML`; in the precursors file, one: m/z, charge, userParam `quasar precursor tier` |
| peaks | every member (minus a tier 2 precursor member): an anchor at its singly charged monoisotopic m/z (its area is the whole envelope's, isotopes folded in), a centroid trace at its ion-weighted mean m/z; intensity = area. m/z 64-bit, intensity 32-bit float |
| userParams | `start_rt`, `end_rt` (boundaries), `emg_mu`, `emg_sigma`, `emg_tau`, `n_members`, `n_anchors`, `n_shared` |
| dataProcessing | deisotoping (MS:1000033), charge deconvolution (MS:1000034), Quasar (MS:1000799, custom unreleased software tool) with its version and command line |

Spectra are ordered by window, then template id, then candidate order. Rust Sage reads only a
spectrum's first precursor, which is why each candidate gets its own copy (spec Phase 1); the
spec's single spectrum with every candidate as a selected ion waits for SageSharp to read several.

The writer is a hand-built `XmlWriter`. **Planned**: pwiz-sharp's `MSData` and `MSDataFile.Write`
(indexed mzML), so all mass-spectrometry file I/O goes through ProteoWizard. The output opens in
pwiz-sharp (`FileIoPseudoSpectrumMzmlTest`, `MzmlWriterTest`).

## The clusters parquet

`ClustersSidecarWriter` (`Quasar.IO/ClustersSidecarWriter.cs`) writes `<stem>.quasar.clusters.parquet`
(the spec names it `<stem>.clusters.parquet`), one row per member of an accepted cluster and one
row group per window, as each window finishes:

| Column | Meaning |
|---|---|
| `window`, `cluster` | window index, template id |
| `spectrum_id` | the pseudo-spectrum's `id` |
| `trace_id`, `mz`, `charge`, `is_anchor` | the member trace |
| `area` | the member's amplitude (ions x minutes) |
| `shared_fraction` | its share of the trace's member amplitudes |
| `delta_chi_square` | its membership statistic |
| `apex_rt`, `start_rt`, `end_rt` | the cluster's apex and boundaries |

The footer carries `tool`, `version`, `command_line` and `quasar_clusters_format`. Not yet: the
settings hash of the validity stamp, the template id and EMG parameters per row (the spec's
`templates.parquet`), and the robust-area flag.

---

## Validation

| Measurement | Result | Source |
|---|---|---|
| Boundaries against Osprey, full run 55 (r5, July Osprey truth, 2026-11-26) | apex difference median 0.8 s; Quasar minus Osprey boundaries median 0.0 s at both ends, quartiles about one scan (1.1 s) | `C:\temp\quasar-runs\r5` |
| Candidates, full run 55 (r8, 2026-11-26) | 70,326 of 150,878 clusters (47%) have at least one candidate: 117,771 tier 1 and 3,180 tier 2 candidates; the rest are tier 3. Narrow plus wide search 43,010 peptides against 41,235 wide alone | `C:\temp\quasar-runs\r8\55` |
| Candidates, window 81 | 477 of 931 clusters get a candidate, matching 234 of Osprey's 619 precursors; tier 2 is rare on Astral (7 such anchors in the window) | TODO 2026-11-26 |
| Ceiling on tier 1 | 44% of Osprey's precursors in run 55 have no MS1 peak within 10 ppm at their apex (MS1 calibration +0.5 ppm, SD 1.4 ppm), so tier 1 cannot exceed about 56% | TODO 2026-11-26 |
| Passing PSMs by support (harness, window 81, tiered) | 119 MS1-supported, 0 MS2-only, 115 unsupported targets pass; decoys 0 / 0 / 1 | `C:\temp\quasar-runs\sagesharp-percolator\r55-w81-candidates` |
| Clusters parquet | 518 MB for run 55; round trip | `ClustersSidecarTest.TestClustersSidecarRoundTrip` |
| Duplicate ids in the precursors file | found by the tests on 2026-11-27; ids now end with ` tier=N` | `FileIoPseudoSpectrumMzmlTest` |

## Known limitations and open items

1. Areas are the fitted amplitudes only; the robust-area check is not wired in.
2. Boundaries use raw member traces, not traces minus other clusters' parts.
3. Tier 2 is not checked for consistency, and tier 3 gets no proposed mass.
4. A charge-4 MS1 isotope series of 3 or more peaks also yields a charge-2 candidate at the same
   monoisotopic m/z; a tier 2 spectrum's `n_anchors` counts the removed precursor member.
5. Each candidate is a separate spectrum; one spectrum with several selected ions waits for
   SageSharp to read them.
6. The mzML writer is hand-built; the clusters parquet has no settings hash yet.

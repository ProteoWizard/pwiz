# 05. Boundaries, Areas, Precursor Candidates and Pseudo-Spectra

> Pipeline stage: Stages 3e, 3f and 4. Spec: [3e](00-spec.md#3e-boundaries-and-areas),
> [3f](00-spec.md#3f-precursor-candidates), [Stage 4](00-spec.md#stage-4-pseudo-spectrum-mzml).
> Status: Quasar.exe, except where a step says otherwise.

Each accepted cluster ([04](04-clustering.md)) becomes one centroided MS2 **pseudo-spectrum**: its
members' areas at deconvoluted m/z, with the cluster's apex, median-CWT boundaries and EMG shape as
metadata. By default (since 2026-11-29) the spectrum lists its precursor candidates after a
precursor with only the isolation window, so Quasar Search searches the window (wide) and each
candidate (narrow) in one pass, and each cluster with co-eluting partners also leads a group spectrum
([04](04-clustering.md#post-fit-groups-clustergrouper-apex-by-default)). With `--precursor-copies on`
the clusters that have a candidate are written instead once per candidate to a second mzML, for a
search that reads only the first precursor. A parquet sidecar keeps what mzML
cannot carry neatly: one row per member with its area, shared fraction and membership statistic.

---

## Inputs and outputs

| | What | Where |
|---|---|---|
| Reads | Each window's accepted clusters, its scan times, the MS1 scans (for tier 1) | `QuasarPipeline.Run` |
| Holds | Every pseudo-spectrum of the run (`ConcurrentBag`) until the end; the clusters parquet is streamed one row group per window | |
| Writes | `<stem>.quasar.mzML`, `<stem>.quasar.clusters.parquet`; `<stem>.quasar.precursors.mzML` with `--precursor-copies on` | `PseudoSpectrumMzmlWriter`, `ClustersSidecarWriter` |

---

## Boundaries

`QuasarPipeline.Boundaries`. Each accepted cluster's boundaries come from Osprey's median CWT
consensus over its members ([Osprey 06](../../Osprey/docs/06-peak-detection.md#step-2-cwt-consensus-peak-detection)):

1. Take the template's 5% height crossings (left, right) and its half-height width (FWHM), and the
   scans from `left - span` to `right + span` (span = right - left).
2. If that range has at least 5 scans and the cluster at least 2 members, pass every member's trace
   (ion rates, so no scan's injection time moves the apex or the boundaries) over it, unchanged, to
   `CwtPeakDetector.DetectConsensusPeaks(xics, 0.0)`: the scale from the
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

A member's area comes from its amplitude `a_k` in the final window fit ([04](04-clustering.md#step-3-the-final-window-fit-and-membership-3a-3b)).
Since 2026-11-28 traces are ion rates (ions per second, [02](02-reading-and-peak-shape.md#step-3-ion-rates-and-exposures))
and the template has unit area on the minutes axis, so `a_k` is in ions/s x minutes. Every intensity
that leaves clustering is the member's **apex rate in ions per second**: `a_k` times the template's
height at its mode (`ClusterMember.ApexRate`, `Quasar.Core/Clustering/Cluster.cs`), in both mzML
files' peaks and the clusters parquet's `rate`. Members of one cluster share its template, so their
rates stand in the ratios of their amplitudes. A rate does not depend on the injection times of the
scans under the peak: automatic gain control holds each scan's total ions near a target, so a
fragment's ions per scan fall when a bright co-eluting peptide shortens the injection, while its rate
does not. Nothing is reported as ions: the ions a scan counts (rate x injection time) are few, and
they enter only the noise model. Before 2026-11-28 an intensity was ions per scan x minutes, so it
carried the injection times of the scans under the peak.

Background is modeled by the fit's baseline and shared signal is split by the fit, so these areas
are background-subtracted and corrected for shared fragments. A scan without an injection time
keeps its intensities as rates ([02](02-reading-and-peak-shape.md#step-3-ion-rates-and-exposures)),
so on such a run an area is intensity x seconds. The search does not depend on the scale: Quasar Search
has no absolute intensity threshold, and its scores are unchanged by a factor common to a
spectrum's peaks.

No other area or boundary code converts units: the boundaries are found on the member traces'
shapes, and the shared fraction is a ratio of amplitudes.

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
   [04](04-clustering.md#membership-templatefitresultismember) on the MS1 scan axis, weighted by the
   noise model with the MS1 scans' own exposures; MS1 traces are ion rates like MS2 traces).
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
copy (`--precursor-copies on`) leaves that member out of the fragment list; the one-file spectrum
keeps it.

**Not implemented**: the spec's checks that a tier 2 precursor is heavier than every fragment-like
member, that complementary b/y pairs sum to its mass and that expected neutral losses sit at the
right offsets.

### Tier 3: none

No candidate: the cluster is searched only with its window precursor, the isolation window as the
precursor tolerance (wide-window mode, [06](06-quasar-search.md#wide-window-search)). **Planned**: a mass
proposed by complementary pairs (the QCorr idea, Venable et al., Anal Chem 2006), tried first with a
narrow tolerance; charge from 2 to 4 and never below the highest fragment charge plus one.

### How the search uses the tiers

**Status: Harness, to port.** The harness reads the candidates the one-file `<stem>.quasar.mzML`
lists (the default; the mzML itself is passed as `--candidates`, with a configuration that sets
`all_precursors`, such as `C:\temp\quasar-runs\multiprec\tryptic-wide-psms10-peaks500-allprec.json`,
harness build `bin-multiprec`), or `<stem>.quasar.precursors.mzML` (`--precursor-copies on`;
`CandidateTable.cs`), only as a table (the candidates' narrow PSMs and the copies' peaks are not used),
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
| `id` | `run=<stem> window=<n> cluster=<k>` (`group=<lead cluster>` for a group spectrum); a candidate copy appends ` precursor=<m/z>/<z> tier=<t>` (the tier keeps it unique: a tier 2 precursor is usually also tier 1) |
| scan start time | the template's mode (the apex), minutes |
| isolation window | the DIA window's target and lower and upper offsets |
| selected ion | one per candidate precursor (m/z, charge, userParam `quasar precursor tier`) after the window precursor, which has none; with `--precursor-copies on`, none in `<stem>.quasar.mzML` and one in each copy of the precursors file |
| peaks | every member (minus a tier 2 precursor member): an anchor at its singly charged monoisotopic m/z (its rate is the whole envelope's, isotopes folded in), a centroid trace at its rate-weighted mean m/z; intensity = the member's apex rate in ions per second. m/z 64-bit, intensity 32-bit float |
| userParams | `start_rt`, `end_rt` (boundaries), `emg_mu`, `emg_sigma`, `emg_tau`, `n_members`, `n_anchors`, `n_shared` |
| dataProcessing | deisotoping (MS:1000033), charge deconvolution (MS:1000034), Quasar (MS:1000799, custom unreleased software tool) with its version and command line |

Spectra are ordered by window, then kind (clusters, then groups), then template id, then candidate
order. Rust Sage reads only a spectrum's first precursor, which is why each candidate first got its
own copy (spec Phase 1; now `--precursor-copies on`).

**One file (`--precursor-copies off`, the default since 2026-11-29).** Quasar Search can search every precursor of a
spectrum in one pass (`all_precursors`, [06](06-quasar-search.md#every-precursor-in-one-pass)), so
`--precursor-copies off` writes no `<stem>.quasar.precursors.mzML`: each cluster's (and group's)
spectrum in `<stem>.quasar.mzML` keeps its id and lists a precursor with only the isolation window
first (what a first-precursor reader such as Rust Sage searches, as before), then one precursor per
candidate, each with the isolation window and a selected ion (m/z, charge, `quasar precursor tier`),
tier 1 before tier 2. The spectrum keeps every member: a tier 2 copy leaves its precursor member out
of the peaks, the one-file spectrum cannot. `on` writes the copies as before. On run 55
the one file (823 MB) is the two files' content (658 + 706 MB) rearranged: every line but the command
line equals the main mzML with each copy's precursor element moved into its cluster's spectrum
(`C:\temp\quasar-runs\multiprec\compare-base1q-vs-converter.txt`; with post-fit groups 2,570 MB
against 1,924 + 4,732 MB). How Quasar Search uses it: [06](06-quasar-search.md#every-precursor-in-one-pass).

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
| `rate` | the member's apex rate in ions per second (`ClusterMember.ApexRate`; before 2026-11-28 the column was `area`, the amplitude in ions per scan x minutes) |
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
| Apex rates (2026-11-28) | a member's intensity is its amplitude times the template's height in every peak and sidecar row; on the synthetic Orbitrap and ion trap runs every fragment's apex rate is found within 10% | `PipelineHelpersTest`, `PipelineEndToEndTest` |
| Ion rates on full run 55 (2026-11-28) | identifications, entrapment and cluster composition against the per-scan ions they replaced | [04](04-clustering.md#ion-rates-on-run-55-2026-11-28) |

## Known limitations and open items

1. Areas are the fitted amplitudes only; the robust-area check is not wired in.
2. Boundaries use raw member traces, not traces minus other clusters' parts.
3. Tier 2 is not checked for consistency, and tier 3 gets no proposed mass.
4. A charge-4 MS1 isotope series of 3 or more peaks also yields a charge-2 candidate at the same
   monoisotopic m/z; a tier 2 spectrum's `n_anchors` counts the removed precursor member.
5. Each candidate is a separate spectrum; one spectrum with several selected ions waits for
   Quasar Search to read them.
6. The mzML writer is hand-built; the clusters parquet has no settings hash yet.

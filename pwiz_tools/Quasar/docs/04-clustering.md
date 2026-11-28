# 04. Template-First Clustering

> Pipeline stage: Stages 2c to 3d (anchor components, templates, window fit, membership, residual
> pass, acceptance). Spec: [Stage 2](00-spec.md#stage-2-elution-templates),
> [Stage 3](00-spec.md#stage-3-window-fit-and-clusters). Status: Quasar.exe, except where a step
> says otherwise.

Clustering decides which traces of a window belong to one co-eluting analyte. On the Astral HeLa
runs each 3 Th window is sampled about every 1.1 s, so a peak 2.5 s wide at half height has 2 to 3
points above half height in any one trace: too few to fit an elution model to each trace and then
compare the models. Quasar therefore works **template first**. Anchors are grouped into shared
**templates**, each the run's measured EMG peak shape placed at its anchors' apex between scans;
every trace in the window is then
fitted to the templates that overlap it by weighted non-negative least squares; and a
likelihood-ratio test under a counting-noise model decides membership. A template and its member
traces are a **cluster**, and each accepted cluster becomes one pseudo-spectrum
([05](05-boundaries-areas-and-pseudo-spectra.md)). Why templates come first is argued in the spec
([Stage 2](00-spec.md#stage-2-elution-templates)); this document describes the algorithm as built,
what it gets wrong, and what has been tried.

---

## Inputs and outputs

| | What | Where |
|---|---|---|
| Reads | The window's scan times and `Trace` list ([03](03-hardklor-features-and-traces.md)); the run's prior, cycle and noise model ([02](02-reading-and-peak-shape.md)); in `--features unassigned`, known shapes from Osprey | `QuasarPipeline.Run` |
| Holds | Dense copies of the anchor traces; the templates; per fit layout, each template's sampled density over its segment | `WindowClusterer`, `WindowClusterer.WindowLayout` |
| Produces | `WindowClusterResult`: every template (known ones included) and one `Cluster` per non-known template, accepted or not, with its members' amplitudes, delta chi-square and shared fractions; a timing profile for the log | `Quasar.Core/Clustering/WindowClusterer.cs`, `Cluster.cs`, `ElutionTemplate.cs` |
| Writes | Nothing directly; the pipeline writes the accepted clusters ([05](05-boundaries-areas-and-pseudo-spectra.md)) | |

`WindowClusterer.Run` does, per window:

```text
templates = known templates (if any)
for pass = 0 .. MaxResidualPasses (1):
    if templates exist: anchors <- residuals after the current templates' local fits   (3c)
    components <- anchor peaks a typical-shape template explains                       (2c)
    added      <- greedy grouping of components into templates (the run's shape)       (2d)
    pass > 0: drop added templates within ApexTolerance of an existing template's mode
    stop if none added
clusters <- final window fit of every trace, membership, acceptance                     (3a, 3b, 3d)
```

---

## The window fit and the membership test

The same fit is used everywhere a trace is tested against templates: to accept an anchor
component, to add or release a member during grouping, in the final fit, and for tier 1 precursor
candidates. It is described first.

### The fit (`TemplateFit.FitSampled`, `Quasar.Core/Elution/TemplateFit.cs`)

Over a segment of scans, the trace is modeled as a non-negative combination of fixed, unit-area
templates plus a baseline:

```text
y(t) = sum_k a_k T_k(t) + b0 (1 - u) + b1 u,     a_k >= 0, b0 >= 0, b1 >= 0,  u = (t - t_start) / span
```

The baseline is two non-negative ramps, so it is a straight line that is non-negative at both ends
of the segment. With the shapes fixed the problem is linear: weighted non-negative least squares,
solved by Lawson-Hanson (`NonNegativeLeastSquares`), with weights 1 / variance from the noise
model ([02](02-reading-and-peak-shape.md#step-5-the-noise-model)). It is solved twice: once weighted
by the observed values, then by the first fit's fitted values, so low points are not overweighted.
Because each template has unit area on the minutes axis, `a_k` is the trace's area in template k
(ions x minutes). This is the fixed-shape integrator of the datum design note, applied to every
template that overlaps a trace.

When the trace is a residual ([residual pass](#step-4-the-residual-pass-3c)), the signal already taken out of
it (`explained`) is not fitted but is added to every point's variance, so what is left is judged
against the noise of the whole signal, not against the near-zero noise a residual would imply.

### Membership (`TemplateFitResult.IsMember`)

For each tested template, `DeltaChiSquare[k]` is the rise in the weighted sum of squares when
template k is dropped and the rest refitted. A trace is a member of template k when:

| Condition | Default | Where |
|---|---|---|
| `a_k > 0` | | |
| `DeltaChiSquare[k] > threshold` | 9.55: with the amplitude constrained non-negative, the statistic under "no contribution" is a 50:50 mixture of 0 and chi-square with one degree of freedom, so 9.55 is p = 0.001 | `TemplateFit.DEFAULT_MEMBERSHIP_THRESHOLD` |
| At least N segment scans where template k is at or above 5% of its peak | 4 (3 on unit resolution) | `TemplateFit.MIN_SUPPORT_POINTS`, `SUPPORT_FRACTION` 0.05 |

### Segments and the layout (`WindowClusterer.Segment`, `WindowLayout`)

A template's **segment** is the scans where it is at least 5% of its peak, padded by 2 scans on
each side for the baseline (`SegmentPadding`). `WindowLayout` holds every template's segment,
samples each template's density once over its own segment and its overlapping neighbors' (the
shapes are fixed by then; evaluating the EMG's exponential and error function in every fit was most
of the final fit's cost), and indexes templates by segment start. A trace is fitted only to the
templates whose segment overlaps one of its non-zero runs and inside whose 5% support it has at
least 3 positive points (`MinMemberPoints`; 2 on unit resolution), so a short centroid trace costs
a few fits however many templates the window has.

### Forward selection (`WindowLayout.LocalFits`)

A trace's templates are chosen by forward selection, not all at once:

1. Fit each candidate template **alone** over its segment and rank the candidates by that delta
   chi-square (0 if its amplitude is 0). Every candidate is ranked, not only those that pass alone:
   a template's segment can hold a neighbor's peak that a fit alone does not model.
2. In rank order, fit the template beside those already selected (only those whose segments
   overlap it); keep it if it passes the membership test.
3. Refit each selected template against all the others selected, later ones included. These
   final fits give the amplitude, delta chi-square and membership that are reported.

Fitting every overlapping template together failed in dense windows: templates a scan or two apart
are nearly the same curve over a fragment's few points, so when one was dropped the other absorbed
its signal and neither passed. An optional Pearson pre-screen (`PrescreenCorrelation`) skips
candidates below a correlation with the template over its segment; it is off by default
(negative infinity).

---

## Step 1: Anchor components (2c)

`WindowClusterer.FindAnchorComponents`. For each anchor trace (or its residual, in a residual
pass):

1. Convolve with Osprey's Mexican hat at the run's scale, `CwtScaleScans` = sigma / cycle scans,
   kernel radius min(ceil(5 x scale), scans / 2) (`CwtPeakDetector.MexicanHatKernel`, `Convolve`).
2. Find peaks on the transform (`CwtPeakDetector.FindPeaks` with a minimum of 0).
3. For each peak, place the run's typical shape with its mode at the peak's scan, fit the trace to
   it alone over its segment, and keep the peak as a component if the membership test passes.

A component records its trace, the peak scan's time (`ApexTime`), a sub-scan apex from the vertex
of the parabola through the transform at the peak and its two neighbors, clamped to half a scan
(`SubScanApex`), and the fitted amplitude, which orders the seeding.

**Not implemented**: the spec's EMG dictionary decomposition of overlapping anchor peaks
(non-negative orthogonal matching pursuit over EMG atoms, at most 3 per segment). Overlapping peaks
on one anchor trace are separated only as far as the Mexican hat separates them.

## Step 2: Grouping anchors into templates (2d)

`WindowClusterer.GroupAnchors`, greedy and most intense first, as Kronik groups envelopes:

1. The most intense unused component seeds a group. Its template is the run's typical shape with
   its mode at the seed's sub-scan apex (`RefinedApex`).
2. Up to 5 rounds (`MaxGroupingRounds`):
   - **Add** (`AddExplainedComponents`): every unused component whose apex is within
     `ApexTolerance` (0.5 x the typical shape's FWHM) of the template's mode, most intense first and
     at most one per trace, joins if the template explains its trace (the membership test, one
     template).
   - With two or more members, **move** the template to the members' amplitude-weighted sub-scan
     apex (`AtPooledApex`), keeping the run's shape.
   - **Release** (`ReleaseUnexplained`): every member except the seed that the moved template no
     longer explains is freed for other groups.
   - Stop when a round adds nothing and releases nothing.
3. Repeat until every component is used. A seed with no partner still makes a template, with the
   run's typical shape; acceptance ([Step 5](#step-5-acceptance-3d)) decides whether its cluster is
   kept.

Every template has the same width and tail. At 2 to 3 points per FWHM in a window, a template
fitted to its own anchors gained nothing measurable and cost most of the clustering time (see
[the fixed run shape](#the-fixed-run-shape-2026-11-28)).

### The pooled EMG fit (`PooledEmgFit`, `Quasar.Core/Elution/PooledEmgFit.cs`)

Known templates ([below](#known-templates)) are fitted this way. For new templates it is off by
default: `--refit-templates` (`WindowClusterSettings.RefitTemplates`) restores the earlier grouping,
which starts the template at the seed's apex scan and refits it to all members after every round
that changes them. One EMG shape (mu, sigma, tau) is fitted to all members' points over the
template's segment, each member with its own non-negative amplitude and two-ramp baseline:

- **Variable projection.** Given the shape, each trace's amplitude and baseline are solved exactly
  by NNLS inside every evaluation; Levenberg-Marquardt searches only the three shape parameters
  (at most 60 iterations, relative convergence 1e-8).
- **Prior.** The run's `EmgShapePrior` adds two pseudo-observations, (ln sigma - ln sigma0) / 0.4
  and (ln tau - ln tau0) / 0.4, so a weak template is pulled toward the run's typical shape instead
  of collapsing to tau = 0, while a strong template's points outweigh it.
- **Robust loss.** One Huber reweighting pass (k = 1.345) after the first fit, with variances
  recomputed from the fitted values, so a member carrying an interference bump on a few points does
  not move the shape.
- A fit that fails (non-finite, or sigma or tau below 1e-9) returns null and the template keeps its
  previous shape.

### Template groups (`TemplateGrouper`, off by default)

`--template-groups` (`WindowClusterSettings.GroupTemplates`) joins the first pass's templates
before the window fit, so a column of the fit is a group, most often several anchors of one peptide.
Two templates (modes within a peak width) are joinable when one shared profile explains both
templates' anchor points about as well as their two profiles do: the likelihood-ratio statistic,
scaled by the pair's own overdispersion, stays below a threshold. The threshold is calibrated in each
window against pairs moved a peak width apart, at the 5% quantile of their statistics
(`GroupNullQuantile`) and never above the membership threshold, because at this sampling the
membership threshold alone left 57% of those shifted pairs joinable on windows 80 to 84. Groups form
by complete linkage over the joinable pairs, closest first, so templates shifted step by step do not
chain, and each group is the run's shape at its members' amplitude-weighted apex. A group's tier 1 precursor search covers each template it
was grouped from (`ElutionTemplate.Parts`), since a precursor peaks with its own anchors. Measured on
run 55 it added nothing and cost time ([below](#the-fixed-run-shape-2026-11-28)).

## Step 3: The final window fit and membership (3a, 3b)

`WindowClusterer.BuildClusters`: every trace in the window, anchor and centroid, goes through
forward selection against all templates (new and known). Each passing template gets the trace as a
member with:

- **amplitude** `a_k`, the member's area in that cluster;
- **delta chi-square**, its membership statistic;
- **shared fraction** `a_k / sum of the trace's member amplitudes`: a trace that is a member of two
  clusters is split between them by the fit itself, and its fraction says how.

Known templates take part in every fit but never become clusters, so the signal they explain,
including their share of fragments they share with other peptides, is taken out before new
clusters form.

## Step 4: The residual pass (3c)

`WindowClusterer.Residuals`, before pass 1: each anchor trace minus everything the current
templates' local fits explain, with the explained part kept for the variances. Components are
searched again on these residuals and grouped as in Step 2. Two rules keep the pass from inventing
templates: the explained signal counts toward each point's variance, and a new template whose mode
is within `ApexTolerance` of an existing template's mode is dropped (signal that close co-elutes
with that template and shares it; a near-copy would split its members). Centroid residuals do not
seed templates. One residual pass by default (`MaxResidualPasses` 1).

## Step 5: Acceptance (3d)

A cluster is accepted when it has at least 1 anchor member (`MinAnchors`) and at least 6 members
(`MinMembers`; 8 on unit resolution). Otherwise it is kept with its rejection reason
(`ClusterRejection.no_anchor_member` or `too_few_members`) and not written. There is no rule that
most members be unshared: shared members are already split by the fit, and chimeric clusters are
expected (the search scores them, [06](06-sagesharp.md)).

### Known templates

**Status: Quasar.exe (`--features unassigned` with `--osprey-blib`).** `OspreyRunReader` reads the
run's precursors at q <= 0.01 from the Osprey blib's `RetentionTimes` table (one row per precursor
and run, with that run's q and boundaries; `OspreyRunScores` and `OspreyPeakBoundaries` keep only
each precursor's best run), skipping library decoys listed in `DecoyPairs`. `KnownTemplates.Fit`
then makes one shape per precursor whose m/z is in the window:

1. Match each library fragment to traces within 10 ppm, and to anchor traces at the fragment's
   singly charged m/z for charge 2 (`MAX_ANCHOR_FRAGMENT_CHARGE`).
2. Keep the matched traces with at least 3 positive points inside Osprey's boundaries.
3. With two or more, fit one shape to them by the pooled fit, starting from the typical shape at
   Osprey's apex; otherwise, or if the fit fails, use the typical shape at Osprey's apex.

---

## Validation

| Measurement | Result | Source |
|---|---|---|
| datum parity of the EMG code | fit, consensus areas, height crossings and baseline match datum at 1e-9 relative | `EmgTest.TestEmgMatchesDatum` |
| NNLS | against brute force on 200 random problems | `WindowFitTest.TestNonNegativeLeastSquares` |
| Pooled fit, seed sweep (200 draws, 1.1 s sampling, FWHM about 4 s, apexes 78-519 ions, 2026-11-26) | shape error median 0.09 against 0.49 for single-trace EMG fits; single-trace tau ranged 0.001x to 1.6x the truth; at a quarter of the signal tau collapsed in 33 of 200 pooled fits without the prior and 0 of 200 with a prior 20% off the truth | `WindowFitTest.TestPooledFitDeterminesSparselySampledShape`; session `pooled-sweep` |
| Synthetic window | 3 peptides (two 6 s apart), a shared fragment split 11.6 / 10.6 against a true 12 / 10, a common ion in all three, 8 noise traces kept out, a known-template run | `WindowClusterTest.TestWindowClustering`, `CoreWindowClustererTest` |
| Residual-pass rules | 11 spurious templates on the synthetic window before the two rules, none after | `CoreWindowClustererTest.TestResidualPass` |
| Forward selection against the joint fit, Astral run 55 window 81 (5,063 templates in 1,210 scans; Osprey's 619 precursors at 1% as truth; 2026-11-26) | best cluster holds at least 3 of 20 library fragments: 58% to 91%; at least 6: 24% to 60%; at least 10: 7% to 24%; share of the fragments visible in traces 0.27 to 0.57; Rust Sage peptides from the window 159 to 342 | the cluster benchmark, TODO 2026-11-26 |
| Same, full run 55 (r4 to r5) | Rust Sage peptides at 1% spectrum and peptide q 21,556 to 41,235; 36,473 of them among Osprey's 79,422 in the run (July Osprey truth), apex difference median 0.8 s, boundaries Quasar minus Osprey median 0.0 s at both ends | `C:\temp\quasar-runs\r4`, `r5` (`compare-truth.*.tsv`) |
| Identification tracks completeness (window 81) | Sage finds 0% of precursors whose best cluster holds 0-2 library fragments, 10% at 3-5, 66% at 6-9, 88% at 10 or more | TODO 2026-11-26 |
| Residual pass on window 81 | the first pass kept 16 new templates (23 with forward selection), a second none | TODO 2026-11-26 |
| Clustering speed (3c9e6c55fc, 4053e7557f) | window 81 from about 10 min to about 55 s single-threaded; full run 55 about 40 min on 8 threads, then 13.3 min on 16 threads on an idle machine (cmp55) | TODO 2026-11-26, 2026-11-27 |
| Where the time goes (window 81, sparse traces) | clustering about 28 s single-threaded; grouping 17 s of it, of which the pooled refits are 16.2 s (7,878 refits, about 2 ms each: finite-difference Jacobian, 5 residual evaluations per iteration, NNLS per trace). The final fit: 206,768 traces, 1.36 million trace-template candidates, 10.6% ever selected, 2.86 million fits of about 9 points | TODO 2026-11-26, 2026-11-27 |

The full-run numbers r4, r5 and r8 predate the Astral analyzer fix and the new Osprey truth
([12](12-validation.md#which-numbers-predate-which-fixes)).

---

## Diagnosis: why Quasar misses peptides Osprey finds

On run 55, Osprey's precursors that the search misses nearly all have pseudo-spectra in the right
window and at the right time, but few hold enough of the peptide's fragments
([12](12-validation.md#coverage-against-osprey)): 89.9% of the misses are on the clustering side.
A trace-level diagnosis on windows 80 to 84 (2026-11-27 night; 3,897 Osprey precursors) sorted each
precursor by where its library fragments' traces went:

| Class | Osprey precursors | Reversed-sequence null |
|---|---|---|
| Covered (one cluster holds at least 6 fragments) | 40.8% | 0.5% |
| Split over two or more clusters | 19.5% | 4.7% |
| Rejected cluster | 0.0% | 0% |
| Unassigned (fragment traces join no cluster) | 31.2% | 28.1% |
| No traces | 8.4% | 66.7% |

**Splits are not one peptide's template split in two.** In 761 traced split cases, 68% had neither
holding template seeded by the peptide's own anchors and 3% had both; the second holder's ions are
never in the top cluster, because forward selection gives each trace to one template. 86% of
templates have a single anchor and keep the typical shape at that anchor's apex scan; the nearest
template to any template is a median 0.01 FWHM away (0.26 FWHM for accepted ones). A peptide's
fragments spread over near-collinear single-anchor templates of other co-eluting peptides. The
residual pass is not the cause (1 of 761). Across the whole run, 49.1% of identified peptides have
more than one pseudo-spectrum, and repeats in one window are a median 2.4 s apart, 77.7% within 1
FWHM; deamidation explains 3.0% of them. Reconciliation resolves duplicates across runs
([11](11-consensus-and-reconciliation.md)).

**Absences are weak traces.** Of 996 absent precursors, 78% have at least 6 library fragments as
traces inside Osprey's boundaries that join no cluster (time-shifted null 6%), and a template is
within 0.5 FWHM for 98% of them. Those traces peak at a median 4 ions against 13 for members: the
counting-noise limit of the membership test at p = 0.001, not the split mechanism.

**Cluster composition with the fixed shape** (full run 55, 2026-11-28; 151,861 clusters, Osprey's
118,771 precursors at 1%; a cluster holds a peptide when it matches at least 6 of its b and y ions
within 10 ppm and its apex is inside Osprey's boundaries; the reversed sequences are the null;
`cluster-composition.py`, `C:\temp\quasar-runs\groups-default\default\composition`):

| | Real | Reversed null |
|---|---|---|
| Clusters holding at least 1 Osprey peptide | 54,872 (36.1%) | 737 (0.5%) |
| Of those, holding 2 or more | 14,268 (26.0%); 13,597 (24.8%) on their own peaks | spurious second 1.3% |
| Precursors held by one cluster | 29,136 (24.5%) | 0.6% |
| Precursors split over 2 or more clusters | 17,485 (14.7%) | 0.0% |
| Precursors dispersed (6 or more ions only across clusters) | 31,394 (26.4%) | 6.5% |
| Precursors absent (fewer than 6 ions anywhere) | 40,188 (33.8%) | 92.5% |

A quarter of the clusters that hold an Osprey peptide hold two or more, and the second peptide
matches a median 0.75 as many ions as the first: co-eluting peptides of similar strength, not a
trace contaminant. Chimeric clusters are larger (median 97 peaks with one peptide, 131 with two, 159
with three). Of the precursors some cluster holds, 37.5% are split, 22.8% with the second cluster
holding at least 3 ions the best one lacks; the two clusters sit a median 1.7 s apart (87% within
2.5 s, about one FWHM), and a precursor's best cluster has a median 62% of the ions matched across
its clusters. Splits and chimeras are the same mechanism seen from two sides: near-coincident
templates divide one elution's traces between them. At 4 ions the chimeric share is 43% (null 5.8%),
but dispersal is at the null's level.

## Rejected experiments

Every change below raised coverage or counts in some form; none kept its added identifications
honest, or none helped. Unless noted, the yardstick is the tiered search with RT and Osprey's
raw-data scores, and entrapment of the added peptides ([09](09-percolator.md),
[12](12-validation.md)). Branch `Skyline/work/20261127_quasar_split` keeps the three coded options,
all off by default and not merged (e4c82a62c9, e818cf8e32, bd31a98792).

| Change | Result | Verdict |
|---|---|---|
| Joint fit of all overlapping templates (the first design) | most templates no members; see forward selection above | replaced |
| Position test (fit at the apex within a chi-square threshold of the template shifted by up to 1.5 FWHM) | with 2 to 3 points per FWHM it rejected true fragments; cut the share of precursors with at least 6 fragments in their best cluster to a fifth | dropped |
| Membership threshold 16 / 25 / 50 (window 81) | fewer identifications, purity barely better | 9.55 kept |
| Membership threshold 6.63 / 4 | +5% peptides, same Osprey overlap | 9.55 kept |
| `MIN_SUPPORT_POINTS` 3 (window 81) | 377 peptides against 392 | 4 kept |
| Seed exclusion by apex distance (1.28 s) | 649 templates, 135 peptides: a peptide elutes every ~2 s | dropped |
| Pre-fit template merge (windows 80-84) | covered 37.7%, unassigned 42.8%: loses weak fragments | dropped |
| Post-fit cluster merge, nearest stronger within the apex tolerance (`--merge-coeluting`) | covered 49.2%; tiered peptides 5,663 to 4,995 on windows 70-89, and 543 of the 690 lost were found in the same merged spectra at rank 2 or lower, which only a chimeric search could count | off |
| Shared membership for templates a trace cannot tell apart (`--share-indistinguishable`) | full run: 3,964 peptides added at 7.37% FDP (lower bound 3.68%) | off |
| Weak-trace rescue (`--rescue-unassigned`: an unassigned trace joins its best-alone template when its amplitude statistic and its Fisher-z shape correlation each pass one-sided p = 0.01) | full run: absent 28.1% to 23.5%, covered 40.9% to 43.9%; 1,996 peptides added at 8.42% FDP (lower 4.21%) | off |
| Chimeric search of all ranks, every row scored out of fold | the lower ranks it adds have 8.27% FDP ([09](09-percolator.md#tiered-against-all-ranks)) | tiered kept |
| Speed knobs on window 81 (2026-11-27, peptides / Osprey's / clusters with at least 6 fragments against HEAD 359 / 299 / 60%) | fixed shape 336 / 278 / 56% with grouping about 0.3 s; one refit at the end 312; no Huber pass 316; six width classes 326; convergence 1e-6 353 (clustering 28 s to 21 s; not applied); pre-screen r >= 0 357 / 298 with the final fit 23% faster (r >= 0.3: 336, r >= 0.5: 307). Cached template columns were output-identical with the final fit 15% faster and are the default | `PrescreenCorrelation` kept off; the fixed shape was adopted on the full-run result below |
| A measured run tail (2026-11-28): tau from the anchors' median half-height asymmetry instead of tau = sigma / 2, with the fixed shape | full run 55: 503.7 s; 35,082 human peptides at 1% (FDP 1.21%) against 36,247 for the fixed shape | dropped |

The per-round refits narrow a quarter of accepted templates below 0.82 times the typical width. On
window 81 dropping them cost identifications; on the full run, with lone anchors placed at their
sub-scan apex, it gained them (next section). A graph method (Leiden on the anchor co-elution graph)
remains the spec's alternative to greedy grouping.

## The fixed run shape (2026-11-28)

Mike's direction of 2026-11-28: (1) replace the per-template EMG refit, the slowest step and of
little value at 2 to 3 points per FWHM, with a faster elution shape; (2) group the Hardklor-feature
templates first, since most are fragments of the same peptide, by their whole elution, then recruit
weaker traces into each group (a group may hold more than one peptide when they co-elute exactly).

Full run 55, 16 threads, idle machine, back to back. Identifications are the tiered search with RT
and Osprey's raw-data scores at 1% ([09](09-percolator.md)); entrapment is the natural Arabidopsis
search, stripped peptides, r = 1 ([12](12-validation.md)):

| | Quasar wall time | Templates | Pseudo-spectra | Peptides at 1% | Entrapment search at 1% (FDP) | At 0.1% (FDP) |
|---|---|---|---|---|---|---|
| Per-template EMG refit (before) | 802.8 s | 520,726 | 148,323 | 37,327 | 35,374 (1.12%) | 34,516 (0.23%) |
| **Fixed run shape (default)** | **446.0 s** | 159,072 | 151,861 | **38,205** | 36,247 (1.38%) | 35,182 (0.22%) |
| Fixed shape + `--template-groups` | 532.0 s | | | 38,177 | 36,254 (1.27%) | 35,342 (0.24%) |

- **Why it is faster.** Thread time of the grouping pass fell from 3,486 s to 35 s and of the
  residual pass from 768 s to 2 s; the final fit from 3,677 s to 2,903 s; Hardklor and traces were
  unchanged (2,134 s to 2,202 s). With the run's shape kept, grouping one envelope at a time keeps far
  more anchors together, so templates fall 3.3x and almost all become accepted clusters: the fixed
  shape already does most of the grouping of direction (2).
- **Why the gain is honest.** The two runs swap thousands of borderline peptides both ways. At 1%
  the fixed shape adds 6,481 (FDP 6.11%) and loses 5,556 (FDP 5.26%); at 0.1% it adds 5,790 (0.76%)
  and loses 5,126 (0.94%). Similar FDP in both directions makes the net gain (+873 human peptides at
  1%, +666 at 0.1%) credible; judge clustering changes by added against lost, not added alone.
- **Template groups** add nothing at 1% and are 86 s slower; the 1,618 peptides they add over the
  fixed shape are at 11.1% FDP. Off by default.
- Coverage of Osprey's precursors (covered / split / absent): 40.9 / 23.2 / 28.1% before, 39.3 /
  26.4 / 26.0% with the fixed shape.

Results: `C:\temp\quasar-runs\groups\{base,fixed}`, `C:\temp\quasar-runs\groups2\{groups,measured}`
(`entrap-fdp-all.txt`). Weak-trace recruitment, the second half of direction (2), is not started.

## Known limitations and open items

1. Near-identical single-anchor templates split co-eluting peptides' fragments; every fix tried so
   far adds false identifications. The fixed shape reduced templates 3.3x; template groups on top
   of it added nothing.
2. Weak fragment traces (a few ions) fail membership at p = 0.001. Recruiting them into groups is
   the next step of the clustering direction.
3. With the fixed shape, the final window fit is about 56% of the remaining time and Hardklor about
   32%.
4. Not implemented from the spec: the EMG dictionary for overlapping anchor peaks (2c); the noise
   model measured from data (2b); the per-run variance scale.
5. **Known templates take unknown peptides' fragments.** Forward selection gives a trace to the
   template that fits it best, so a known template also takes the fragments of unknown peptides
   co-eluting with it. Whether known templates should explain only their own library fragments'
   traces, or the gain should be taken from `--features all`, is open. The window-81 comparison in
   the spec ([3a](00-spec.md#3a-the-window-fit)) was measured before the `OspreyRunReader` fix of
   2026-11-27 (every known template had been the next peptide's) and needs repeating.

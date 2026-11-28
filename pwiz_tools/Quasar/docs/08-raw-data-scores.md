# 08. Osprey's Raw-Data Scores at the Cluster Peak

> Pipeline stage: Stage 5c, item 5 (raw-data features). Spec: [5c](00-spec.md#5c-features-passed-to-percolator).
> Status: Harness, to port.

The pseudo-spectrum is what Quasar's clustering made of the signal; the raw scans are what the
instrument recorded. Osprey's raw-data scores read the raw chromatograms at the cluster's peak, so
they see all of a peptide's fragments even where the clustering split them across pseudo-spectra.
For each PSM, the harness takes the peptide's predicted spectrum ([07](07-prediction-rt-and-spectra.md#step-3-ms2-prediction))
and scores it against the raw MS2 scans of its isolation window with Osprey's own code: XCorr on the
apex scan, the Savitzky-Golay-weighted XCorr and cosine around it, the median-polish family and
Osprey's coelution family on the top 6 predicted fragments' XICs over the cluster's boundaries.
These are the strongest single features Quasar has, and they make the per-run model stable across
seeds ([09](09-percolator.md#seed-sensitivity)).

---

## Inputs and outputs

| | What | Where (harness) |
|---|---|---|
| Reads | The raw file (found from `--raw` or the mzML's `sourceFile`); each PSM's pseudo-spectrum RT and its cluster's `start_rt`/`end_rt`; the predicted spectra | `RawWindows.cs`, `InSourceFragments.ReadClusterBounds`, `OspreyRawScores.cs` |
| Holds | One pass's windows of raw spectra as Osprey spectra; the predicted `LibraryEntry` per form and charge | |
| Produces | 13 features per PSM (`OspreyRawScores.FeatureNames`); for reconciliation, the same features at any (apex, start, end) (`OspreyRawScores.ScorePeaks`, `RawPeak`) | |
| Writes | Nothing; the variant `<variant>[+rt]+osprey` is scored again by Percolator | |

## Reading the raw file in passes

`RawWindows` reads the raw file once without peaks (`GetMsLevel`, `GetPrecursors`) to map every
spectrum to Quasar's window scheme, then decodes only the windows of the current pass (four passes by
default, `--raw-passes`) into Osprey spectra. The MS2 prediction runs alongside the header pass and
the first window pass. The first version decoded the whole run each pass through Quasar's `RunReader`:
142 s and 22.5 GB peak private on run 55, against 82 s and 17.75 GB header-indexed, with identical
values.

## The features

| Feature | Computed on | Osprey code |
|---|---|---|
| `xcorr` | the raw scan nearest the pseudo-spectrum's RT (the cluster apex), HRAM bins | `SpectralScorer` (sparse path) ([Osprey 02](../../Osprey/docs/02-xcorr-scoring.md)) |
| `sg_weighted_xcorr`, `sg_weighted_cosine` | the apex scan and two on each side, weights [-3, 12, 17, 12, -3] / 35; a scan past the window's edge is skipped without renormalizing | `SgWeightedSweep`; the per-scan cosine `ComputeCosineAtScan` is internal and reached by reflection |
| `median_polish_cosine`, `median_polish_residual_ratio`, `median_polish_residual_correlation`, `median_polish_min_fragment_r2`, `mp_fragment_r2_top3_mean`, `mp_fragment_r2_median`, `mp_n_fragments_good_fit` | Tukey median polish of the fragment x scan XIC matrix of the top 6 predicted fragments over the cluster's scans, `start_rt` to `end_rt`; good fit = fragment R^2 at least 0.8 | `TopFragmentExtractor.ExtractTopNFragmentXics`, `TukeyMedianPolish.Compute`; the top-3 mean, median and good-fit count are reimplemented from the internal `MedianPolishFragmentFits` |
| `fragment_coelution_sum`, `fragment_coelution_max`, `n_coeluting_fragments` | the same XICs: sum and maximum of the fragment pairs' Pearson correlations over the cluster's scans (a pair with fewer than 3 scans skipped), and the count of fragments whose mean correlation with the others is above 0 | `CoelutionCalculators` |

Defaults when there is nothing to score are Osprey's: median polish with fewer than 3 scans or a
failed fit gives residual ratio 1 and 0 for the rest; coelution with fewer than two XICs gives 0;
the scan features give 0. `median_polish_residual_ratio` and `median_polish_residual_correlation`
are lower-is-better, as Osprey declares them.

**The fragment set is chosen by prediction only.** `--xic-fragments 6`: the top 6 fragments by
predicted intensity, every selected XIC kept even when it is all zero, never chosen by observed
signal. Dropping empty XICs would favor decoys. Osprey's own HRAM scoring uses 12
(`ScoringSettings.XicFragments`); 6 was chosen by entrapment (below), and the median-polish and
coelution families share the one set.

**The defaults:** the raw-data scores are on whenever the raw file is known (`--raw`, else the mzML's
`sourceFile` through `RawWindows.FindSourceRaw`); `--osprey-scores off` skips them and
`--osprey-ablation on` rescores without each group (xcorr, cosine, polish, coelution) for the
ablation.

## In reconciliation

`OspreyRawScores.ScorePeaks` scores any planned peak (kept, moved to another cluster, forced, or
gap-filled) on the precursor's own top 6 predicted fragments at the planned apex and boundaries, so
every peak gets features that exist identically whether it was found, moved or gap-filled
([11](11-consensus-and-reconciliation.md#step-3-the-peak-level-model)).

---

## Validation

All on Astral run 55, tryptic, the tiered variant with RT, per-run GBDT, 2026-11-27; peptides are
stripped peptides at 1% unless noted.

**Single-feature AUC** (target against decoy): `sg_weighted_cosine` 0.885, `median_polish_cosine`
0.880, `mp_fragment_r2_median` 0.877, `xcorr` 0.861, against 0.752 for Quasar Search's hyperscore.
Result: `C:\temp\quasar-runs\cmp55\sagesharp-osprey\tryptic\feature-auc.txt`.

**Identifications and entrapment** (human database for counts; human plus Arabidopsis entrapment
database for FDP, FDRBench combined / lower bound, [12](12-validation.md#entrapment-methodology)):

| Variant | Human search | Entrapment search: human peptides at q 0.01, FDP | at q 0.001, FDP |
|---|---|---|---|
| tiered+rt | 36,890 | 34,613, 1.26% / 0.63% | 27,584, 0.15% |
| + median polish on 12 fragments, scan features | 37,340 | 35,407, 1.17% / 0.59% | 34,142, 0.19% |
| + coelution on 6 | | 35,399, 1.20% | 34,398, 0.20% |
| + coelution on 9 | | 35,465, 1.43% | 34,409, 0.19% |
| + coelution on 12 | | 35,434, 1.27% | 34,408, 0.19% |
| polish and coelution sharing 6 (**default**) | 37,327 | 35,374, 1.12% | 34,516, 0.23% |
| polish and coelution sharing 9 | | 35,494, 1.52% | 34,475, 0.20% |

Sharing 6 had the lowest FDP at 1% and 0.5% and the most peptides at 0.1%; 9 and 12 added entrapment
hits. The gain from the raw-data scores is mostly at strict q: at 0.1%, 27,584 to 34,142 human
peptides (+24%). Results: `C:\temp\quasar-runs\cmp55\sagesharp-osprey\entrap-fdp.txt`,
`C:\temp\quasar-runs\cmp55\sagesharp-coelution\entrap-fdp.txt`; the final run 44,099 precursors,
39,814 peptides and 37,327 stripped at 1% and 36,165 stripped at 0.1% in
`C:\temp\quasar-runs\cmp55\sagesharp-final\tryptic`.

**Ablations** (polish on 12, without coelution): human search without xcorr 37,321, without the
cosine 37,340, without polish 37,252; entrapment at 1%: without xcorr 35,377 (1.25%), without the
cosine 35,366 (1.32%), without polish 35,266 (1.23%). No single group carries the gain; together they
lower the FDP and lift strict q.

**Cost:** the post-processor took 82 s on a shared machine, 48 s of it the MS2 prediction; per-run
Percolator with the features 48 to 84 s against 38 s without.

**Stability:** with these features the per-run GBDT's initial feature is `sg_weighted_cosine`, a
strong one, and the variant gives 37.2k to 37.4k stripped peptides across seeds, early-stopping
patience, tree depth and inner folds, where tiered+rt alone swings 7 to 10% with the seed
([09](09-percolator.md#seed-sensitivity); sweep in `C:\temp\quasar-runs\split\perc-sweep\sweep.log`).

## Known limitations and open items

1. Port into Quasar with a reference to `Osprey.Scoring`; make `SgWeightedSweep.ComputeCosineAtScan`
   and `MedianPolishFragmentFits` public instead of reflection and a reimplementation.
2. An alternative is Osprey's `CoelutionScorer.ScoreWindow` with `ScoringContext.BoundaryOverrides`,
   which scores every PIN feature at a given (apex, start, end) on a `LibraryEntry` whose fragments are
   the fixed predicted set; it needs forced integrations of at least 5 scans.
3. HRAM bins only; unit-resolution scoring is planned with Quasar Search's XCorr ([06](06-quasar-search.md#unit-resolution)).
4. The raw file is read again for the scores, for rescoring in reconciliation, and for the blib; the
   one-binary pipeline should read it once.
5. The torch thread count of the MS2 prediction changes the cosine features by about 1e-6
   ([07](07-prediction-rt-and-spectra.md#torch-thread-count)).

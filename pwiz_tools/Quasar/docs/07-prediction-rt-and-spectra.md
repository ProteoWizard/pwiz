# 07. Predicted Retention Time and Fragment Spectra

> Pipeline stage: Stage 5c (prediction features). Spec: [5c](00-spec.md#5c-features-passed-to-percolator),
> [6b](00-spec.md#6b-peptide-class-as-features-one-fdr). Status: Harness, to port.

A semi-tryptic search has many more candidates per spectrum than a tryptic one, and an RT and
fragment-intensity check is the best way to tell a correct semi-tryptic match from a chance one.
Prediction is always on: CarafeSharp predicts the retention time of every matched peptide form
(Chronologer, with AlphaPeptDeep for forms Chronologer cannot encode) and its MS2 spectrum
(AlphaPeptDeep), decoys included. The RT prediction becomes three Percolator features through a
per-run calibration fitted on the first pass's confident targets and cross-fitted, so a target
never gains from being one of its own calibration points. The MS2 prediction chooses the fragments
for Osprey's raw-data scores ([08](08-raw-data-scores.md)), the reconciliation's rescoring
([11](11-consensus-and-reconciliation.md)) and the blib ([10](10-in-source-fragments-and-blib.md)).

---

## Inputs and outputs

| | What | Where (harness) |
|---|---|---|
| Reads | Every distinct peptide form of every PSM (targets and decoys); the first-pass entries and their run q-values; CarafeSharp's pretrained models (`pwiz_tools/CarafeSharp/models/chronologer-20220601193755`, `models/alphapeptdeep-v1/pretrained_models.zip`) | `PsmTableBuilder.Forms`, `RtFeatures.cs`, `OspreyRawScores.cs` |
| Holds | One RT prediction per form; one predicted spectrum per form and charge (`LibraryEntry`); each run's RT maps | |
| Produces | The features `rt_abs_error`, `rt_error_z`, `rt_fallback`; per run an Osprey `RTCalibration` in Chronologer's space for the consensus | `RtFeatures.Compute`, `RtFeatures.Calibration` |
| Writes | The entries TSV gains `rt` and `rt_predicted` columns | |

---

## Peptide forms

`PsmTableBuilder.Forms` lists each distinct peptide form once, as CarafeSharp names it: residues, each
residue modification at its 1-based site, an N-terminal one at 0 and a C-terminal one at -1;
`Oxidation@M` and `Carbamidomethyl@C` directly, any other modification by mass and site from
CarafeSharp's modification table (a terminal entry, `Any_N-term` before `Protein_N-term`, for a
terminus). A decoy is a form of its own, with its modifications moved with its reversed residues.
Modifications with no name are left out of their form and counted.

## Step 1: RT prediction

`RtFeatures.Predict`: CarafeSharp's `RtPredictorLoader` with `DefaultRtModelType = chronologer`
predicts every form on the pretrained Chronologer, on the chosen device, with `--threads` torch
threads. Forms Chronologer cannot encode go to AlphaPeptDeep's pretrained RT model and are carried
onto Chronologer's scale through iRT; `rt_fallback` flags them.

## Step 2: The per-run calibration, cross-fitted

`RtFeatures.Compute`, per run:

1. **Fit points**: the run's first-pass confident targets: rank-1 PSMs whose run peptide q is at most
   1%, the best PSM per form ([09](09-percolator.md)).
2. **Map**: CarafeSharp's `RtMapFit`, the tiers Osprey calibrates RT with: a KDE ridge when there are
   at least 1,000 forms, else a robust LOESS, else a Theil-Sen line. It is fitted from observed
   minutes to Chronologer's scale, inverted, and extended past the ends.
3. **Cross-fitting** (`--rt-crossfit`, on): forms are split in two halves by their **target form**, so
   a target and its reversed decoy fall in the same half; each half's predictions come from the map
   fitted on the other half's confident targets.
4. **Local spread**: the fit points in up to 20 equal-count bins along predicted minutes (at least 50
   points per bin), a robust SD (1.4826 x MAD) per bin at the bin's median minutes, linear between
   bins and flat past the end ones, floored at 0.2 of the overall robust SD.

Features, appended to every PSM:

| Feature | Value |
|---|---|
| `rt_abs_error` | abs(observed apex - predicted minutes), in minutes |
| `rt_error_z` | `rt_abs_error` over the local spread at the predicted minutes |
| `rt_fallback` | 1 when AlphaPeptDeep predicted the form |
| `rt_sqrt_abs_error` | the SVM classifier only: a monotone transform the trees cannot use |

Every variant is then scored again by a second per-run Percolator as `<variant>+rt`.

**For the consensus** (`RtFeatures.Calibration`): the run's map fitted on all its confident points
(no cross-fitting: it maps detections, it is not a feature), sampled at 200 points over the whole
predicted range (`CALIBRATION_POINTS`), as an Osprey `RTCalibration.FromModelParams` with the local
spread as its absolute residuals. Chronologer's scale then plays the part of Osprey's library RT
([11](11-consensus-and-reconciliation.md#step-2-consensus-rt)). **Planned**: with an Osprey search
of the run, use Osprey's `<stem>.calibration.json` and consensus RT space instead
([Running with Osprey](00-spec.md#running-with-osprey)).

## Step 3: MS2 prediction

`OspreyRawScores.PredictLibrary`: AlphaPeptDeep's pretrained MS2 model (`Ms2Model.FromPretrained`),
one prediction per distinct form and charge, decoys included, in chunks of 16,384, with the
instrument `Astral` (AlphaPeptDeep groups it with the Lumos) and NCE 27 (`--ms2-instrument`,
`--ms2-nce`). The fragments kept are those a CarafeSharp library keeps: b and y ions of charge 1
and 2 with intensity above 0, m/z 200 to 1,800, ion number 2 or more, the 20 most intense, scaled to
the most intense. The prediction runs alongside the raw file's header pass and first window pass
([08](08-raw-data-scores.md)).

## Decoy symmetry

- **Decoys are predicted like any sequence**: their own reversed form gets its own RT and spectrum,
  so a decoy is scored exactly as a target would be at the same spectrum.
- **Cross-fitting halves by target form** keep a target and its decoy on the same map.
- **Gap fills carry the driver's predicted RT**: in reconciliation, a gap-filled decoy (or target)
  carries the RT predicted for the side that drove its pair, so the RT features cannot tell a gap-filled
  pair's two rows apart ([11](11-consensus-and-reconciliation.md#gap-fills)).
- **Fragment choice is by prediction only**: the raw-data scores and the blib take the top predicted
  fragments and never drop an empty one, since dropping by observed signal would favor decoys or
  targets.

## Device

`TorchSetup` chooses the device as Osprey's `--device` does, with CarafeSharp's runtime layout
(`LibTorchRuntimeLayout.targets`: the CPU libtorch in `torch\cpu` beside the executable, the CUDA
libtorch where Osprey installs it with `--install-cuda-runtime`, `%LOCALAPPDATA%\Osprey\torch`):

| `--device` | Behavior |
|---|---|
| `auto` (default) | CUDA when an NVIDIA device and driver libtorch can use are present and the CUDA runtime is installed; the CPU otherwise, with the reason logged |
| `cpu` | the CPU |
| `cuda` (or `gpu`) | CUDA, or an error before the search starts when it cannot be had, rather than a slow run on the CPU |

A process keeps the first libtorch it loads, so the choice is made once, before the first prediction.
The CUDA path is untested (the development machine has no NVIDIA GPU).

## Torch thread count

The predictions run with `--threads` torch threads (`torch.set_num_threads`). The thread count changes
results: on the three-run human search (2026-11-28), 8 and 16 threads gave `sg_weighted_cosine`
values differing on 28,978 rows (max relative 6e-6) and `median_polish_cosine` on 24,722 (1.4e-6),
which moved the GBDT and everything after it (pooled run counts within 0.1%: 58,413 / 58,566 / 58,175
precursors at 8 threads against 58,473 / 58,554 / 58,193 at 16). Quasar Search's search and the variants
without raw-data scores were byte-identical. For reproducible output the port must fix the torch
thread count, or make the prediction deterministic.

---

## Validation

| Measurement | Result | Source |
|---|---|---|
| Prediction cost, run 55 tryptic (2026-11-27) | 306,989 forms in 20.2 s, 2 by the AlphaPeptDeep fallback; calibration and features 0.65 s | `C:\temp\quasar-runs\cmp55\sagesharp-rt\tryptic` |
| RT accuracy, tryptic, on the 29,524 confident target forms, cross-fitted | KDE ridge on 14,713 and 14,811 forms; median abs error 8.9 s, 95th percentile 31.4 s, R^2 0.9777; median 0.0062 of the 23.8-min gradient (Osprey: 0.0069, R^2 0.9969) | same |
| Semi-tryptic | 524,170 forms in 35.2 s (4 fallback); on 32,892 confident forms median 9.8 s, 95th percentile 147.7 s, R^2 0.9223. By class: enzymatic median 8.8 s, 0.7% over 2 min; semi at the C-terminus 11.9 s, 4.7%; semi at the N-terminus 78.3 s, 41.0% over 2 min, mostly in-source fragments ([10](10-in-source-fragments-and-blib.md#the-in-source-fragment-rule)) | `C:\temp\quasar-runs\cmp55\sagesharp-rt\semi` |
| Cross-fitting | one map on all points: in-sample accuracy identical (8.9 s / 31.4 s / R^2 0.9777), stripped peptides best+rt 33,622, tiered+rt 36,886, chimeric+rt 48,035 against 33,660 / 36,890 / 48,212 cross-fitted: the map has little capacity to overfit; cross-fitting stays the default | `C:\temp\quasar-runs\cmp55\sagesharp-rt\tryptic-nocrossfit` |
| Effect on identifications, run 55 tryptic, stripped peptides at 1% (seed 42) | best 27,823 to 33,660; tiered 30,324 to 36,890; semi tiered 30,540 to 31,419 (Rust Sage LDA 38,340 tryptic, 31,490 semi) | `C:\temp\quasar-runs\cmp55\sagesharp-rt` |
| Entrapment, run 55 tryptic | tiered+rt 34,613 human peptides at 1.26% combined / 0.63% lower-bound FDP | `C:\temp\quasar-runs\cmp55\entrap\entrap-fdp.txt` |
| MS2 prediction cost | 48 s of the 82-s raw-score post-processor on run 55 | `C:\temp\quasar-runs\cmp55\sagesharp-osprey\tryptic` |
| Package size | torch adds about 282 MB to a single-file package (harness publish 366 MB, 123 MB compressed; `torch_cpu.dll` 265 MB); models not bundled (Chronologer 0.5 MB, AlphaPeptDeep 25.6 MB) | TODO 2026-11-27 |

**The RT feature's gain is partly seed noise.** The tiered gain (30,324 to 36,890, +21%) is at
Percolator seed 42; at seed 1 it is +1.2%, because the GBDT stalls early on some folds when the best
starting feature is weak ([09](09-percolator.md#seed-sensitivity)). With Osprey's raw-data scores
added, the model starts from `sg_weighted_cosine` and is stable; use that variant to judge RT.

## Known limitations and open items

1. Port `RtFeatures` and the MS2 prediction into Quasar, with a fixed torch thread count.
2. With an Osprey search, use Osprey's RT calibration and consensus space instead of the per-run
   Chronologer map.
3. CarafeSharp prediction features for modified peptides need a model for each modification
   (its diGly and acetyl-K models, for example); otherwise they are to be marked missing (0 plus an
   indicator, never NaN, since Osprey zeros non-finite features).
4. The CUDA path is untested.
5. Semi-N-terminal identifications far from their predicted RT are in-source fragments, which a
   target-decoy competition cannot control; they are removed after FDR by the rule in [10](10-in-source-fragments-and-blib.md).

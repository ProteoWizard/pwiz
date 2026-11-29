# 09. Percolator: One Model per Run, Paired Competition

> Pipeline stage: Stage 6a and 6b (first-pass FDR). Spec: [6a](00-spec.md#6a-percolator-adapter),
> [6b](00-spec.md#6b-peptide-class-as-features-one-fdr), [6c](00-spec.md#6c-checking-the-fdr).
> Status: Harness, to port. Osprey.FDR is used as it is, through public entry points plus internal
> q-value functions reached by reflection.

Quasar Search's PSMs are scored by Osprey's native Percolator, the same code Osprey uses for its own
first pass ([Osprey 07](../../Osprey/docs/07-fdr-control.md)): gradient-boosted trees (GBDT), one model
per run trained on that run's PSMs, out-of-fold scores, per-run Granholm calibration so scores from
different runs can be compared, and target-decoy competition between each target and its paired
reversed decoy. q-values are reported at two levels, run and experiment, each for precursors and
peptides. Peptide class (tryptic, semi-tryptic at either end, non-specific), modifications and the
precursor tier are features of one model and one competition, not separate FDR groups.

---

## Inputs and outputs

| | What | Where (harness) |
|---|---|---|
| Reads | Quasar Search's PSMs per run; the precursor candidates; the RT and raw-data features | `PsmTableBuilder.cs`, `CandidateTable.cs`, `RtFeatures.cs`, `OspreyRawScores.cs` |
| Holds | One `PercolatorEntry` per PSM with its feature vector; each run's trained model (`RunFirstPassModel`) | `OspreyScorePass.cs` |
| Produces | Per entry: calibrated score, run precursor and peptide q, experiment precursor and peptide q, PEP | `OspreyScorePass.ScorePerRun`, `ComputeQValues` |
| Writes | `<variant>.<scoring>.entries.tsv`, `summary.txt` | `FdrSummary.cs` |

---

## Step 1: Entries and pairing ids

`PsmTableBuilder` turns each PSM into a `PercolatorEntry` (one per PSM of the chosen variant):

- **Base id** = one per (target peptide form, charge), dense, assigned in spectrum order and the same
  in every run, since all runs share one database. A decoy shares its target's base id with the high
  bit set (`base | 0x80000000`), Osprey's `EntryId` convention (`LibraryEntry.DECOY_ID_BIT`). This is
  the pairing id the competition uses; the PSM's run, window, cluster and rank stay on the side.
- **Finding a decoy's target**: Quasar Search makes one decoy per target form and then sorts and merges
  the database, so a decoy's index says nothing about its target. Reversal is its own inverse and
  keeps the mass, so the target is the non-decoy form of the same mass that equals the reversed
  decoy. On run 55 and the small semi-tryptic FASTA, no decoy was left unpaired.
- **Class**: a decoy takes its target's digest class (from the protein context with Sage's own
  cleavage sites, `DigestClassifier.cs`), and its modifications move with its residues, so class
  alone cannot tell a target from a decoy (spec [6b](00-spec.md#6b-peptide-class-as-features-one-fdr)).
- `Features[0]` and `CoelutionSum` are the hyperscore: Osprey ranks a precursor's rows by them for its
  best-per-precursor training pick.

### Features

| Group | Features |
|---|---|
| Quasar Search (21) | `hyperscore`, `delta_next`, `delta_best`, `matched_peaks`, `longest_b`, `longest_y`, `longest_y_pct`, `matched_intensity_pct`, `fragment_error`, `abs_precursor_error`, `isotope_error`, `poisson`, `charge`, `peptide_len`, `missed_cleavages`, `rank`, `ln_scored_candidates`, `class_enzymatic`, `class_semi_nterm`, `class_semi_cterm`, `class_nonspecific` |
| Modifications | one count per variable modification (`mod_<name>`), `mod_count` |
| Precursor tier | `support_ms1`, `support_ms2_only`, `support_none`, `support_ppm`, `cluster_has_candidate`, `cluster_candidates` ([05](05-boundaries-areas-and-pseudo-spectra.md#how-the-search-uses-the-tiers)) |
| Predicted RT (`+rt`) | `rt_abs_error`, `rt_error_z`, `rt_fallback` ([07](07-prediction-rt-and-spectra.md)) |
| Raw data (`+osprey`) | 13 scores at the cluster peak ([08](08-raw-data-scores.md)) |

Non-finite values are replaced with 0 and counted. Osprey's `BestSingleFeature` (the initial direction
and the per-run safeguard) is higher-is-better only.

## Variants: best, tiered, chimeric

| Variant | Entries | Status |
|---|---|---|
| `best` | each pseudo-spectrum's rank-1 PSM (the spec's input) | comparison |
| **`tiered`** | rank 1, plus every lower rank whose mass a precursor candidate of the cluster supports | **default** |
| `chimeric` | every rank | invalid (below) |

Candidate rescoring ([13](13-candidate-rescoring.md), harness) scores every fragment-index candidate with Osprey's
coelution scoring at its pseudo-spectrum's bounds instead of these top-ranked PSMs.

## Step 2: One model per run

`OspreyScorePass.ScorePerRun` calls `PercolatorEngine.ScoreRunWithOwnModel` for each run: Osprey's
per-run first pass (`PerFileFirstPassModel`), with two-round training, out-of-fold scoring, the
best-single-feature safeguard (a model that does not beat the run's best single feature is replaced
by it), and per-file calibration that maps the lowest passing target to 0 and the median best decoy
to -1. The configuration is `OspreyConfig` with `ApplyResolutionMode(HRAM)`: GBDT, out-of-fold tree
scoring, `--protein-boost best` (the results here ran with protein-best **off**; it needs protein
groups and is unchecked against entrapment for Sage PSMs).

| GBDT setting (Osprey's defaults) | Value |
|---|---|
| Trees, depth | 200, 6 |
| Semi-supervised iterations | at most 30 |
| Outer folds, inner folds | 3, 5 |
| Early stopping | patience 2 on the inner held-out fold (`OSPREY_GBT_PATIENCE`) |
| Training FDR | 1% |
| Training rows | at most 300,000 (`OSPREY_MAX_TRAIN_SIZE`); round 2 on 200,000 |
| Seed | 42 (`OSPREY_FDR_SEED`) |

## Step 3: Run and experiment q-values

`OspreyScorePass.ComputeQValues` repeats Osprey's score pass with public pieces and calls its q-value
functions by reflection:

- **Run q**: per run, paired competition by base id, then precursor and peptide q-values (Osprey's
  conservative (D + 1) / T, made monotone). Osprey's peptide level competes best rows by base id, so a
  target and decoy whose best rows differ in charge do not meet; pairing across charges instead
  changed best from 28,725 to 28,728 peptides, so it is left as Osprey does it.
- **Experiment q**: each entry's best calibrated score across every run's rows, then the paired
  competition (`PercolatorQValues.ComputeExperimentPrecursorQvalues`,
  `ComputeExperimentPeptideQvalues`), floored by the entry's best run max(precursor q, peptide q)
  (`ClampExperimentQToBestRunFlat`), so a precursor passes only if its peptide passes too; PEP per
  winning entry and peptide (`ComputePepWinnerMap`).

**Competition when pairs are rare.** In Osprey's library every precursor is scored as a target and as
its decoy. A Quasar Search base id usually has one side only (run 55, best: 561 base ids with both, 63,077
target-only, 21,318 decoy-only), and each side counts as a winner: classic concatenated
target-decoy competition, with pairing where both exist.

### Why the per-run path, not Osprey's pooled call

The full `PercolatorTrainer.RunPercolator` path (not train-only) Granholm-calibrates only its
training rows and leaves every other row at the raw fold-mean margin, then competes both scales
together. That is harmless when every row trains (Osprey's tests); on run 55's chimeric variant
(601,000 rows, 300,000 training) it cost 14,000 peptides (26,944 against 41,128 with Osprey's
production score pass). Osprey's production never calls it that way. On a single window (2,000 to
3,000 training rows) even the production pooled pass mixes three fold models' raw margins on different
scales (0 peptides at 1% for window 81's chimeric variant), which the per-run calibration avoids.

## Tiered against all ranks

The chimeric variant (every rank of every pseudo-spectrum) is **not valid** as run under Osprey's
defaults, and the gain it seemed to show was an artifact:

1. Run 55's chimeric search has 385,000 precursors, beyond the 200,000-row round-2 cap; the rows not
   trained on are scored by the fold mean on another scale. Counts jumped (48,212 stripped peptides
   with RT against 36,890 tiered), and with entrapment the lower ranks it added over tiered+rt had
   9.5% combined / 4.7% lower-bound FDP.
2. With every row scored out of fold (`OSPREY_MAX_TRAIN_SIZE` and `OSPREY_GBT_PREFILTER_SIZE` set to
   1,000,000, all 385,501 rows trained in both rounds, 2026-11-28): chimeric+rt fell to 28,146 human
   peptides (from 48,212) and chimeric to 27,959 (from 34,021), against tiered+rt's unchanged 36,890;
   on the entrapment database the lower ranks chimeric+rt adds over tiered+rt are 2,952 peptides with
   122 entrapment hits, 8.27% combined / 4.13% lower-bound FDP.

So tiered stays: rank 1 plus only the lower ranks a precursor candidate supports. Results:
`C:\temp\quasar-runs\split\chim\base`.

## Seed sensitivity

Tiered and tiered+rt move 7 to 10% with `OSPREY_FDR_SEED`; tiered+rt+osprey moves less than 0.4%.

| Input, setting | tiered | tiered+rt | tiered+rt+osprey | tiered+rt fold iterations |
|---|---|---|---|---|
| seed 42, patience 2 (default) | 30,324 | 36,890 | 37,269 | 10 / 5 / 7 |
| seed 2 | 32,393 | 36,885 | 37,331 | 6 / 7 / 9 |
| seed 1 | 32,608 | 33,010 | 37,334 | 2 / 7 / 10 |
| seed 1, depth 3 | 30,262 | 32,968 | 37,308 | |
| seed 1, patience 5 | 32,528 | 36,956 | 37,368 | 8 / 11 / 13 |
| seed 1, 3 inner folds | 31,474 | 36,894 | 37,211 | 5 / 10 / 12 |

**Root cause** (2026-11-28): Osprey.FDR's GBDT early stopping. Each fold's semi-supervised loop stops
after 2 iterations without improvement (patience 2) on a small inner held-out fold (1 of 5 inner
folds, about 20% of the training rows), whose 1% target count is noisy. Some folds freeze at
iteration 1 or 2, still close to the positives seeded by the best initial feature
(`matched_peaks` for tiered+rt), and which folds freeze depends on the seed; out-of-fold scoring then
scores a third of the PSMs with a weak model. Tiered+rt is hurt most because it needs 5 to 10
iterations to learn RT. With Osprey's raw-data scores the initial feature is `sg_weighted_cosine`,
and the variant is stable. Patience 5 fixes the baseline (seed 1: 33,010 to 36,956, training progress
reaching the 67.4% of seed 42) but not every input (with the weak-trace rescue a fold still froze);
depth 3 does not. The first hypothesis, positives chosen from in-sample scores, is superseded.

Osprey itself is far less sensitive, because its starting features are strong: a single-run search of
run 55 gave 101,269 peptides at 1% by default, 100,724 at seed 1 (-0.5%) and 102,193 with patience 5
(+0.9%; would need an entrapment check before changing Osprey's default). Proposed for Osprey,
untested: a minimum number of iterations before early stopping, or positives chosen from out-of-fold
scores.

**Consequence for measurement:** judge Quasar changes by tiered+rt+osprey and entrapment, not by
tiered or tiered+rt. Results: `C:\temp\quasar-runs\split\perc-sweep\sweep.log`,
`C:\temp\quasar-runs\osprey-gbdt`.

---

## Validation

Astral run 55, tryptic, stripped peptides at 1%; entrapment by natural Arabidopsis at r = 1, FDRBench
combined / lower-bound FDP ([12](12-validation.md#entrapment-methodology)).

| Variant | Human search | Entrapment: human peptides, FDP | Source |
|---|---|---|---|
| Rust Sage, its own LDA | 38,340 | 34,401, 1.37% / 0.68% | `C:\temp\quasar-runs\cmp55\entrap\entrap-fdp.txt` |
| best+rt | 33,660 | 27,436, 1.33% / 0.67% | same |
| tiered+rt | 36,890 | 34,613, 1.26% / 0.63% | same |
| tiered+rt+osprey (shared 6) | 37,327 | 35,374, 1.12% | `C:\temp\quasar-runs\cmp55\sagesharp-coelution\entrap-fdp.txt` |

q tracks the entrapment FDP from 0.1% to 5% for both Quasar Search-plus-Percolator and Rust Sage:
tiered+rt is as honest as Sage's LDA and finds as many peptides. Rust Sage's LDA has a retention-time
feature; before the RT features were added, Quasar Search plus Percolator found 30,324 (tiered) against
Sage's 38,340.

Earlier comparisons (2026-11-27, run 55 best variant, before the candidate and RT features): GBDT
28,725 peptides, the linear SVM 31,927; chimeric GBDT 41,128, SVM 39,801 (all under the cap artifact
above). PEP summed over passing targets roughly equals the passing decoys (best 260 against 286), and
the decoy share past the cut rises toward 50% in five equal-count score bins (best: 21, 37, 44, 48,
49%). Result: `C:\temp\quasar-runs\sagesharp-percolator\r55`.

**Semi-tryptic class check** (1,500-protein FASTA, semi configuration): enzymatic target rows end in
K or R 100%; semi at the N-terminus 99.0% K/R (the rest protein C-termini); semi at the C-terminus
0.8%; no decoy with a class different from its target form's. Result:
`C:\temp\quasar-runs\sagesharp-percolator\semi-check`.

**Protein groups**: picked group FDR on run 55, 4,828 (tiered) and 5,424 with the final features;
three runs with reconciliation, 6,009 ([11](11-consensus-and-reconciliation.md)).

## Known limitations and open items

1. Port `OspreyScorePass`; production needs `InternalsVisibleTo Quasar` in Osprey.FDR or about six
   q-value methods made public.
2. The GBDT seed sensitivity on inputs whose best single feature is weak; fix in Osprey.FDR (a minimum
   iteration count, or out-of-fold positives), then check entrapment.
3. Process-wide Osprey environment variables (`OSPREY_FDR_SEED`, `OSPREY_MAX_TRAIN_SIZE`,
   `OSPREY_GBT_*`) change Quasar's results silently; the port should log or refuse them.
4. Protein-best training (`--protein-boost best`) is off; it needs protein groups and an entrapment
   check for Sage PSMs.
5. Per-class entrapment reporting (spec 6c) is not yet routine.
6. The in-source fragment rule runs after this competition ([10](10-in-source-fragments-and-blib.md)),
   because a decoy never has a co-eluting parent and as a feature it would separate targets from
   decoys by construction.

# 11. Consensus and Cross-Run Reconciliation

> Pipeline stage: Stage 6d (Osprey's Stages 5 to 7 applied to Quasar Search's output). Spec:
> [6d](00-spec.md#6d-cross-run-reconciliation). Status: Harness, to port (`Reconciliation.cs`,
> `ClusterTable.cs`; `--reconcile on`, which needs two or more runs, the tiered variant, per-run
> scoring, RT and the raw-data scores).

Quasar is spectrum-centric, so a peptide can be found by a different cluster in each run, or by no
cluster where its signal was weak. Reconciliation makes the runs agree, the way Osprey does it
([Osprey 10](../../Osprey/docs/10-cross-run-reconciliation.md)): the runs where a peptide passed
establish where it elutes, and every run then reports that peptide at that place, either at the peak
it already has, at another of its clusters, or as a forced integration or gap fill at the consensus
RT. A second, **peak-level** model, trained per run on features that exist for any peak, rescores
the planned peaks, and q-values are **recomputed** over each run's complete final population, never
transferred from the first pass. Decoys are reconciled exactly as targets are, driven by whichever
side of a pair passed: without that, gap fills are anti-conservative.

The step reuses Osprey's public core (`ConsensusRts`, `ReconciliationPlanner`, `FrozenModelScorer`,
`RunFirstPassModel`, `PercolatorEngine.ScoreRunWithOwnModel`, `ProteinFdrEngine`) on in-memory
`FdrEntry` lists; the per-run glue is Quasar's.

---

## Inputs and outputs

| | What | Where (harness) |
|---|---|---|
| Reads | Every run's first-pass entries (tiered+rt+osprey, per-run scoring) and PSM table; each run's RT map; the raw files; each run's accepted clusters and isolation ranges from its mzML | `Reconciliation.Input`, `ClusterTable.cs` |
| Holds | One peak per (run, entry id) for every run; the consensus and its leave-one-run-out variants; every run's frozen peak model | `Reconciliation` |
| Writes | `reconciled.entries.tsv` (every peak of every run: stratum, scores, q-values by method, features), `reconciled.counts.txt`, `<run>.peak-model.json`, and with `--reconciled-blib` the blib ([10](10-in-source-fragments-and-blib.md#the-blib)) | |

```text
first pass (per run, discovery model)                                    09
  -> one peak per (run, entry id)                                         Step 1
  -> consensus RT, label-symmetric drivers, leave-one-run-out variants    Step 2
  -> peak-level model per run, trained on its first-pass peaks, frozen    Step 3
  -> plan per run: keep | move to another cluster | forced; gap fills     Step 4
  -> rescore moved and gap-filled peaks with the frozen model             Step 5
  -> run q over each run's whole population, by stratum; experiment q;
     protein FDR                                                          Step 6
  -> reconciled blib                                                      10
```

---

## Step 1: One peak per run and precursor

The entry id is Quasar Search's base id per (target form, charge), dense and the same in every run, with
the high bit for the paired decoy ([09](09-percolator.md#step-1-entries-and-pairing-ids)). Each run gets
one peak per entry id: the precursor's best-scoring first-pass PSM, with its cluster's apex and
boundaries. The PSM's run, window, cluster and rank stay on the peak; the precursor's other PSMs in
the run become candidate peaks only through their clusters.

## Step 2: Consensus RT

`Reconciliation.BuildConsensus` feeds Osprey's `ConsensusRts.Accumulator` with every run's peaks as
`FdrEntry` rows:

- **q gate**: a detection counts when its run precursor q is at most 1% and its run peptide q is at most
  1% (protein rescue off: `proteinFdrThreshold` 0).
- **RT space**: each run's map from [07](07-prediction-rt-and-spectra.md#step-2-the-per-run-calibration-cross-fitted),
  as an `RTCalibration` over Chronologer's scale, so Chronologer's predicted value plays the part of
  Osprey's library RT. Each apex is mapped back to that space (`InversePredict`).
- **Weighted median**: Osprey's weights, max(1e-6, sigmoid(calibrated score)); `CoelutionSum` is set to 1
  so no detection is dropped by Osprey's coelution filter.
- Output per peptide (charge-agnostic): the consensus RT, the median peak width, the number of runs, and
  the within-peptide MAD when at least 3 runs detect it.

Calibration refit is off (Osprey's default too): plans use each run's first-pass map.

### Label-symmetric drivers

Every target-decoy pair is driven by one side (`DriverConsensus`):

1. If the **target** qualifies for the consensus in some run, the pair is driven by the target's
   consensus.
2. Otherwise, if the **decoy** qualifies (the decoy rows presented as targets to a second
   accumulator, with the same q gate), the pair is driven by the decoy's consensus.

The driver's record is copied under both the target's and the decoy's sequence (the symmetric
consensus), so the planner, which keys on (sequence, decoy flag), treats both sides alike. The passing
set used by the planner (`ReconciliationPlanner.CollectPassingBaseIds`, the minimum of the four
q-values at most 1%) includes passing decoys the same way.

For the peak model's RT feature, each run also gets a **leave-one-run-out** consensus over the other
runs, with the driver side already decided, so a run's own detection never vouches for itself.

**Why symmetric.** First-pass false positives are mostly one-run hits: on windows 78 to 84 of runs 49,
55 and 60, 20 of 25 passing entrapment peptides passed in a single run, against 702 of 2,664 human
ones. Gap filling carries a one-run hit to the other runs, where the same interference makes it pass
again (31 of 33 passing entrapment gap fills came from one-run precursors). If decoys that passed the
first pass are not carried the same way, the gap-fill stratum has no decoys that behave like its false
targets. The first version, which gap-filled decoys only beside target gap fills, measured 2.6 to 5.3%
entrapment FDP for gap fills at a reported 1%; after the change, 0.73 to 1.20% under the gap stratum's
own q (subset results below). Osprey gap-fills targets only, and its own docs measure 11.6% run-level
FDP for its gap fills at a reported 1% ([Osprey 12](../../Osprey/docs/12-second-pass-fdr.md)); the
same mechanism explains that figure.

## Step 3: The peak-level model

`Reconciliation.TrainPeakModels`: each run trains a second model with
`PercolatorEngine.ScoreRunWithOwnModel` on its first-pass peaks (targets and decoys, one per entry
id), on features that any peak has, found, moved or gap-filled:

| Group | Features |
|---|---|
| Raw-data scores | the 13 scores of [08](08-raw-data-scores.md) on the precursor's own top 6 predicted fragments, at the peak |
| RT | `neg_rt_consensus_error`: minus abs(apex - the leave-one-run-out consensus RT in this run), or the predicted RT when there is no such consensus; `neg_rt_predicted_error`: minus abs(apex - the predicted RT) |
| Peptide | `charge`, `peptide_len`, the four class flags, the modification flags, `mod_count` |

The first-pass discovery model cannot be reused: a gap-filled peak has no Quasar Search PSM, cluster or
precursor tier, and a pseudo-spectrum rebuilt from the peptide's own fragments is not the kind of
spectrum that model saw. The run's model and its calibration are frozen
(`FrozenModelScorer.TryCreate`, `RunFirstPassModel.Calibrate`) and written as `<run>.peak-model.json`
(there is no load path yet). **Frozen weights, not a retrain on the reconciled pool**: Osprey's
protein-compact work found frozen second-pass weights honest by entrapment and retrained ones
anti-conservative ([Osprey 12, Frozen vs. retrain](../../Osprey/docs/12-second-pass-fdr.md#frozen-vs-retrain)).

## Step 4: The plan

`Reconciliation.Plan`, per run, with Osprey's `ReconciliationPlanner.FilePlanner` over the symmetric
consensus and the passing set, no refined calibration, the run's map as the original calibration, and
`reconcileDecoys: true` (Osprey passes false in its default transfer mode):

1. A peak whose (sequence, decoy flag) is in the consensus and whose (base id, charge) passed is
   **kept** unless the planner moves it. Every other first-pass peak is **unplanned** and stays as it is.
2. `FilePlanner.SelectMoves` returns the peaks not at the expected RT: `expected = cal.Predict(consensus RT)`,
   with Osprey's tolerance from the global within-peptide MAD, capped by the calibration's spread
   ([Osprey 10, Step 4](../../Osprey/docs/10-cross-run-reconciliation.md#step-4-reconciliation-planning)).
3. For each move, the candidate peaks are the accepted clusters of the peak's window whose apex is within
   max(1 min, 3 x tolerance) of the expected RT (`ClusterTable.Near`), as `CwtCandidate`s with the
   cluster's apex and boundaries. `ReconcileMove.Resolve` then gives:
   - **moved to another cluster** (`UseCwtPeak`): the cluster whose apex is closest to the expected RT
     within the tolerance; the peak takes that cluster's apex and boundaries;
   - **forced integration**: none within tolerance; the peak is the expected RT plus and minus half the
     consensus median width, at least 5 scans (`FORCED_MIN_SCANS`), widened around the apex.

`--strict-moves on` lets a move to another cluster stand only when its peak-model score beats a forced
integration at the consensus RT and width; off by default (no FDP gain, below).

### Gap fills

For each passing pair whose **driver side has no peak in the run**, the driver is gap-filled at the
driver's consensus (expected RT and half the median width), in the window whose isolation range holds
the precursor m/z, and so is the other side unless it already has a peak there (which the plan placed).
**Both sides carry the driver's predicted RT**, so the RT features cannot tell the pair's two rows
apart. The decoy's form is Quasar Search's when it was seen, else the reversal rule (which matched 2,451 of
2,451 seen pairs). The harness identifies gap fills with this loop over the passing pairs, not with
Osprey's `GapFillTargetIdentifier` (which handles targets only).

## Step 5: Rescoring

`Reconciliation.Rescore`: moved and gap-filled peaks get their raw-data scores recomputed at the new
peak (the precursor's own top 6 predicted fragments; `OspreyRawScores.ScorePeaks`), their RT features
recomputed, and are scored by the run's frozen peak model and its calibration. **Kept and unplanned
peaks keep their out-of-fold peak-model score**: they were the model's training rows, and scoring them
with the frozen model would be in-sample and optimistic for GBDT.

## Step 6: Second-pass q-values

### Run q: one population, two strata

`OspreyScorePass.ComputeQValues` competes, per run, the run's **complete final population**: every kept,
unplanned, moved, forced and gap-filled peak, targets and their symmetrically reconciled decoys, scored
by the peak-level model (method **B**). The reported run q is then a **stratum q**
(`Reconciliation.AssignStratumQ`, `--strata pooled`, the default):

| Stratum | Peaks |
|---|---|
| kept | kept and unplanned |
| reconciled | moved to another cluster, forced, gap-filled |

Each stratum is competed on its own per run with Osprey's paired competition, so each at 1% keeps the
run at 1%. A pair's two rows in a run always share a stratum, the reconciled one when either row was
reconciled; this is valid because the stratum is defined by the target's absence (or move), and its
decoy inherits it. Moved peaks are too few for a stratum of their own (about 400 passing targets per
run). `--strata gap` keeps the earlier rule (gap fills against every other peak) for comparison.

### Experiment q and protein FDR

Experiment q comes from the same population: each entry's best calibrated peak-model score across runs,
the paired competition, floored by its best run q. Protein FDR is Osprey's second pass,
`ProteinFdrEngine.RunSecondPass`, over the peptides detected at that experiment q, with parsimony over
every target precursor's proteins and picked-protein FDR scored from the **first-pass** discovery scores
(every first-pass peak, decoys by base id; `LibraryProteinScores`, which needs dense base ids).

## Why q is recomputed, not transferred

A q-value belongs to the set of discoveries above a threshold, not to a score, so adding peaks changes
the table. Osprey's default second pass (`transfer`) looks a moved or gap-filled peak's score up in the
run's first-pass score-to-q table. That assumes the added peaks are exchangeable with the first-pass
population. Gap fills are not: they exist only where the precursor was not found, so they are enriched
for absent peptides. Measured on the three-run entrapment search (2026-11-28, seed 42), entrapment FDP
of gap-filled peaks at a reported 1%, stripped peptides:

| How gap fills get their run q | Run 49 | Run 55 | Run 60 |
|---|---|---|---|
| **A**: the first-pass peak model's score-to-q table, looked up (Osprey's `transfer`) | 2.23% | 2.76% | 2.59% |
| **B**, one competition over the whole population | 1.95% | 2.35% | 2.09% |
| **B**, gap fills as their own stratum | 1.16% | 1.37% | 0.96% |
| **B**, pooled reconciled stratum (default) | 1.15% | 1.41% | 1.02% |

About 13,250 to 13,850 gap-filled targets pass per run under the pooled q. Only a competition within the gap or reconciled
stratum holds them. A also has no pairing, so it lets about twice the decoys through (1,042 to 1,211
passing decoys per run against about 555 for B). Results:
`C:\temp\quasar-runs\recon\full\entrap\recon-entrap.txt` (gap strata) and
`recon-entrap-restratified.txt` (pooled).

---

## Results: three Astral runs

Runs 49, 55 and 60, 8 threads, seed 42, 2026-11-28. Human database for counts; human plus Arabidopsis
for entrapment ([12](12-validation.md#entrapment-methodology)).

**Counts at 1%** (human; `C:\temp\quasar-runs\recon\full\human\recon-summary.txt`):

| | Run 49 | Run 55 | Run 60 | Experiment |
|---|---|---|---|---|
| First pass, precursors / stripped peptides | 43,809 / 37,250 | 44,117 / 37,345 | 42,798 / 36,179 | 58,794 / 48,970 |
| Reconciled (pooled strata), precursors / stripped peptides | 58,413 / 48,672 | 58,566 / 48,791 | 58,175 / 48,476 | 58,980 / 48,969 |
| Osprey on the same raw files, precursors / peptides | 117,605 / 100,309 | 117,112 / 99,936 | 115,595 / 98,977 | 131,646 / 111,896 |

Reconciliation adds about a third more precursors per run (+33%; +31% stripped peptides) and changes
the experiment level little for replicates of one sample. Protein groups at 1%: 6,009. Reconciled
Quasar is about **49% of Osprey per run** (about 48,700 against 99,700 peptides) and **44% at the
experiment level** (48,970 against 111,896). Osprey's numbers: `C:\temp\quasar-runs\recon\osprey-reference.txt`.

**Entrapment** (pooled strata; FDRBench combined FDP at run q 1%, stripped peptides):

| Stratum | Run 49 | Run 55 | Run 60 |
|---|---|---|---|
| First pass, all | 35,358 at 1.40% | 35,396 at 1.41% | 34,407 at 1.59% |
| Reconciled, all | 46,207 at 1.40% | 46,268 at 1.39% | 45,850 at 1.47% |
| kept | 1.01% | 0.95% | 1.03% |
| gap fills | 1.15% | 1.41% | 1.02% |
| moved to another cluster (433 / 355 / 373 targets) | 2.73% | 1.12% | 4.71% |

Experiment level: 46,479 human peptides at 1.19% (first pass 46,537 at 1.35%). Protein groups 5,915.
The moved stratum is small (2 to 9 entrapment hits per run), so its per-run FDP is noise-bound; only the
pooled stratum q keeps it in check.

**Seed check** (`OSPREY_FDR_SEED=1`; `C:\temp\quasar-runs\recon\full-seed1`): human run precursors at 1%
58,450 / 58,521 / 58,465 (seed 42: 58,413 / 58,566 / 58,175), experiment 58,978 precursors and 48,999
peptides, 5,995 protein groups; at 0.1% the run counts move up to 2.8%. Entrapment at seed 1: gap fills
1.09 / 1.27 / 1.16%, reconciled stratum 1.17 / 1.26 / 1.21%, kept 0.93 / 0.90 / 1.09%, all 1.37 /
1.37 / 1.51%; experiment 46,498 at 1.24%. The peak models and the first pass start from
`sg_weighted_cosine` (41,000 to 43,000 targets at 1%) and converge in 4 to 10 iterations per fold at
both seeds, beating the best single feature by about 1,400 to 1,600 targets: no fold stalls
([09](09-percolator.md#seed-sensitivity)).

**Subset development** (windows 78 to 84 of the three runs; `C:\temp\quasar-runs\recon\subset`):
about 3,900 peaks per run; 2,793 consensus target peptides (772 in 1 run, 569 in 2, 1,452 in 3); per
run about 2,090 kept, 46 to 63 moved to another cluster, 670 to 716 gap-filled targets and 662 to 711
decoys. First version (decoys gap-filled only beside targets): gap-fill FDP 2.6 to 5.3%
(`entrap\recon-entrap.txt`); label-symmetric: 0.73 to 1.20% under the gap stratum q
(`entrap-sym\recon-entrap.txt`).

**Cost** (entrapment search): peaks, consensus and peak models 130 s; plan 1.5 s; rescoring 311 s
(97,204 peaks); FDR and entries 16 s; reconciled blib 334 s; the whole three-run search 38.5 min on a
shared machine, peak 23.7 GB private. The human search: 107 s, 1 s, 219 s, about 15 s and about 190 s;
32.7 min, 19.8 GB.

### Rejected variants

| Variant | Result | Verdict |
|---|---|---|
| **A**: transfer, each moved or gap-filled peak's run q looked up in the run's out-of-fold peak-model score-to-q table; experiment q the first pass's, floored by the best A run q | gap fills 2.2 to 2.8% FDP; about twice the passing decoys | rejected |
| **C**: the discovery model in the non-gap stratum (kept peaks their first-pass score; a moved peak its PSM's score on the new cluster), experiment q from each row's stratum q | experiment FDP 1.36% against B's 1.19%; most moved peaks have no PSM on their new cluster (145 of 174 on the subset), since targeted scoring would need the released database | rejected |
| **Strict moves** (`--strict-moves on`) | 393 of 920, 430 of 844 and 523 of 910 moves forced instead; the entrapment hits stay in the moved population (moved plus forced 441 / 6, 368 / 2, 383 / 9 targets / hits against 434 / 6, 357 / 2, 373 / 9), overall 1.40 / 1.38 / 1.46% unchanged: they are wrong identifications, not wrong peak choices | off (`C:\temp\quasar-runs\recon\full-strict\entrap`) |
| Full-population B without strata | gap fills 1.95 to 2.35% FDP | rejected |

## Port oracle

The pooled strata are in C# (`Reconciliation.AssignStratumQ`); a Python replica of Osprey's per-run
competition (`restratify.py`: paired, a target wins only when strictly higher, (D + 1) / T made
monotone) reproduces it on all 351,708 human and 369,642 entrapment rows to 5e-10, with the same 1%
call on every row. The harness's `--restratify <reconciled.entries.tsv>` mode reruns the C# on an
existing entries file without a search. Port `AssignStratumQ` as it is and keep this as its test oracle.

## Known limitations and open items

1. Port into Quasar and the HPC split ([01](01-architecture.md#planned-hpc-task-split)); the harness holds
   every run at once, against Osprey's memory contract, and should move to `ConsensusRts.Accumulator`
   and `StreamingFdr.CompeteOneFile` with `FoldFileContribution`.
2. Peak models are frozen in process only; `<run>.peak-model.json` is written but never loaded.
3. Gap fills and forced integrations integrate the planned boundaries; the spec's fixed-shape
   consensus-EMG fit for their areas (amplitudes only, a noise-floor area for an absent peptide) is not
   done.
4. Moved peaks mostly lack a PSM on their new cluster; scoring them with the discovery model would need
   targeted scoring against the released database.
5. The decoy text rule is replicated (it matched every seen pair); the port should call Quasar Search's
   decoy generator.
6. The moved stratum is small and noisy; watch it on more data.
7. With an Osprey search of the runs, the spec puts the consensus in Osprey's library RT space; the
   harness always uses Chronologer's.
8. The harness's own header comment says gap fills come from `GapFillTargetIdentifier.FileIdentifier`;
   the code uses its own loop over the passing pairs (above), which also covers decoy-driven pairs.

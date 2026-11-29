# 13. Candidate Rescoring: Osprey Scoring of the Index-Step Candidates

> Pipeline stage: Stage 6, between the search ([06](06-quasar-search.md)) and reconciliation
> ([11](11-consensus-and-reconciliation.md)); it would replace the top-1 first pass of
> [09](09-percolator.md). Spec: [Stage 6](00-spec.md#stage-6-fdr-with-ospreys-percolator-then-the-blib).
> Status: Stage 1 of the port implemented, off by default (`--rescore`, `Quasar/Rescoring/`, 2026-11-29;
> [Port, stage 1](#port-stage-1-rescoring-in-quasarexe)): one run, best-1 bounds. The prototype is a set of
> scratch scripts and a launcher that runs Osprey's own `Program.Main` (`C:\Dev\ai\.tmp\sessions\20261128-rescore`).

Quasar's first pass scores each pseudo-spectrum's rank-1 PSM, plus the lower ranks a precursor
candidate supports ([09](09-percolator.md#variants-best-tiered-chimeric)). That reads one peptide per
spectrum, so a peptide whose fragments were spread over other peptides' clusters, or that shares a
cluster with a stronger peptide, is rarely its spectrum's best match. Candidate rescoring keeps every
peptide the fragment-index step of Quasar Search proposes for any pseudo-spectrum, predicts its
spectrum and retention time, and scores it with Osprey's coelution scoring at the place the
pseudo-spectrum came from: the cluster's apex and median-CWT boundaries. Osprey's FDR then runs over
the scored targets and their paired decoys, once. On Astral run 55 this finds 60,102 human peptides at
1% with an entrapment FDP of 1.05% (combined), against 40,705 for the top-1 first pass on the same
pseudo-spectra (+48%).

---

## Why

**Dispersal and chimeric clusters.** The cluster composition analysis of run 55 (2026-11-28,
`C:\temp\quasar-runs\groups-default\default\composition\composition.txt`) found that 26% of clusters
holding an Osprey peptide hold two or more, and that of Osprey's precursors 24.5% sit in one
cluster, 14.7% are split between clusters, 26.4% are dispersed and 33.8% are absent. Dispersal, not
clean splits, is what costs identifications: dispersed precursors (31,394) were 21.8% identified,
cleanly split ones about 91%. A dispersed peptide's ions in other peptides' clusters sit on their own
peaks (only 5% are shared with the resident peptide,
`C:\temp\quasar-runs\groups-default\default\composition-typed\composition.txt`), so the evidence is
there; the top-1 search does not reach it. Searching every rank instead (the chimeric variant) is not
a fix: with every row scored out of fold its lower ranks run at 8 to 10% FDP
([09](09-percolator.md#tiered-against-all-ranks)).

**Mike's directions (2026-11-28).**

1. Err on keeping a peptide's fragments together, and handle chimeric spectra in scoring rather than
   in clustering. The post-fit group spectra ([04](04-clustering.md#post-fit-groups-clustergrouper-apex-by-default))
   follow from this: each cluster with co-eluting partners also leads a spectrum that is the union of
   their members.
2. Rescoring is Osprey's own scoring, in process, on a predicted library (spectra and RT) built only
   from the peptides that pass Quasar Search's fragment-index step, with decoys going through the same
   step.
3. Scoring stays local: a peptide is scored where a pseudo-spectrum proposed it, not searched over the
   whole run. Borrowing evidence across runs (a peptide found in one run placed in another) is
   reconciliation's job ([11](11-consensus-and-reconciliation.md)), not a peptide-centric search of each
   run. Osprey's normal RT search on the same candidate library is reported below as an upper bound,
   not as the design.

---

## Inputs and outputs

| | What | Where (prototype) |
|---|---|---|
| Reads | The pseudo-spectrum mzML (cluster and group spectra, with each spectrum's apex and boundaries); the Quasar Search database; the raw file; the tuned Osprey prediction model | `select_pairs.py`, `run-osprey.ps1` |
| Holds | Every index-step candidate (spectrum, form, label, hyperscore); the selected pairs with up to 3 candidate bounds each; the predicted library; one `FdrEntry` per library entry | harness `--all-candidates`, `select_pairs.py`, Osprey |
| Produces | Per library entry: Osprey's features at its chosen bounds, its calibrated score and run and experiment q-values | Osprey's first pass |
| Writes | `pairs.tsv`, `precursors.tsv`, `library.blib` (predicted, with `DecoyPairs`), Osprey's `osprey.blib`, `FDRBench-Input.tsv`, `results.txt` | `C:\temp\quasar-runs\rescore\<setting>` |

```text
pseudo-spectra (cluster + group)                                         04, 05
  -> every index-step candidate: Scorer.ScoreAllCandidates               Step 1
  -> pairs: target form + its Quasar decoy, when either is a candidate;
     up to 3 candidate bounds per pair, distinct apexes                   Step 2
  -> predicted spectra and RT for every target and decoy (tuned model)   Step 3
  -> Osprey coelution scoring at each bounds (BoundaryOverrides)         Step 4
  -> keep each entry's bounds with the highest coelution_sum             Step 5
  -> Osprey FDR (paired competition, run and experiment q)               Step 6
```

---

## Step 1: Index-step candidates

`Scorer.ScoreAllCandidates` (`Quasar.Search/Scoring.cs`, added 2026-11-28) returns, for one spectrum,
every candidate the fragment index passes, targets and decoys, ranked by hyperscore as
`ScoreStandard` ranks them but without the cut at `report_psms`. A candidate is one of the preliminary
hits worth a full hyperscore (the top max(50, 2 x `report_psms`) by matched fragments, or
`MaxPreliminaryHits`) that matches at least `min_matched_peaks` b and y peaks. In chimeric mode every
chimeric PSM is also one of these candidates, scored on the whole spectrum. With `all_precursors`
each precursor's candidates come in turn ([06](06-quasar-search.md#every-precursor-in-one-pass)).
The harness runs it with `--all-candidates on` (build `bin-cand`) and writes
`<stem>.candidates.tsv` and `<stem>.candidate-spectra.tsv`.

The prototype uses the **production gate**: at least 4 singly charged b or y ions in one
pseudo-spectrum (`max_fragment_charge` 1), the default preliminary cap, precursor charges as the
production search. On run 55 it is run over both kinds of pseudo-spectra:

| Pseudo-spectra | Spectra | Candidate forms (T + D) | Osprey peptides in own window and time | KEY |
|---|---|---|---|---|
| Clusters only (v1; `ionrate2`) | 150,263 | 447,098 + 384,579 | 49.9% | 39.0% |
| Clusters and post-fit groups (v2; `postgroup\nb1`) | 298,101 | 1,026,180 + 959,646 | 58.3% | 62.7% |

"Own window and time" counts Osprey's 101,269 peptides (single-run search of run 55 with the tuned
library) that are a target candidate of a pseudo-spectrum of their own isolation window whose apex is
inside Osprey's boundaries: the most that local scoring can find of what Osprey finds. KEY is the same
count for the 30,024 precursors the top-1 first pass misses that are dispersed or share a cluster.

### The gate grid

The gate decides the library, so it was measured before any rescoring (run 55, clusters only;
`C:\temp\quasar-runs\candidates\grid\grid.txt`, one folder per setting). "Chance" is how often the
database decoy of an Osprey peptide is a decoy candidate of the same pseudo-spectra: read every
ceiling as about that much above what chance gives.

| Setting | Library forms | Own window and time | KEY | Chance | Scoring |
|---|---|---|---|---|---|
| production (min 4, cap 50) | 0.83M | 49.9% | 39.0% | 0.9% | 11 s |
| cap 200 | 1.30M | 52.5% | 45.6% | 1.3% | 20 s |
| no cap | 1.80M | 53.7% | 48.9% | 1.9% | 137 s |
| min 3 | 2.34M | 55.7% | 52.1% | 1.4% | 13 s |
| min 3, cap 200 | 4.08M | 61.2% | 65.0% | 2.7% | 24 s |
| charge rule (2+ fragments, precursors 2 to 5) | 2.25M | 44.8% | 29.7% | 0.5% | 27 s |
| pooled (apex within 1 FWHM) | 1.74M | 55.7% | 58.4% | 1.4% | 34 s |
| production + pooled cap 200 (union) | 3.75M | 63.6% | 74.0% | 3.1% | 11 + 43 s |
| production + pooled no cap (union) | 7.20M | 72.6% | 88.0% | 11.7% | 11 + 520 s |

Pooling co-eluting spectra is the most library-efficient change, and the post-fit group spectra are
its in-Quasar form (at cap 200 the groups give 63.4% and 73.5% against the harness pooling's 63.6%
and 74.0%). The charge rule is worse under any cap: random 2+ matches crowd the preliminary cap (at
cap 50, 179,002 of the 366,653 production PSMs stop being candidates). The cap matters little at
min 4. Below rank 1 nearly half the candidates are decoys, which is why they need a scoring that can
tell them apart.

## Step 2: Pair-level, label-symmetric selection

`select_pairs.py`: a target form (modified peptide, charge) enters the library with its Quasar decoy
(first and last residues kept, the rest reversed, `Peptide.Reverse` in Quasar Search) when **either**
the target or that decoy is a candidate of some pseudo-spectrum. A pair whose decoy is itself a target
peptide is dropped (336 in v1, 536 in v2). The rule never looks at the label: a library that took
targets on their candidacy but decoys only as companions, or decoys only when they were candidates,
would let targets enter on evidence that decoys do not need, and the competition would favor them.

Each pair also gets its **candidate bounds**: the candidate PSMs of both members, best hyperscore
first (at most 8 spectra per form and label considered), keeping up to 3 whose apexes are more than
0.1 min apart (`--min-apex-gap`). Each bounds is that pseudo-spectrum's (apex, start, end) in minutes,
from the mzML. The target and the decoy of a pair get the same bounds.

| | v1 (clusters) | v2 (clusters and groups) |
|---|---|---|
| Pairs | 771,739 | 1,673,890 |
| Target-only / decoy-only / both | 387,160 / 324,641 / 59,938 | 714,780 / 648,246 / 311,400 |
| Pairs with 1 / 2 / 3 distinct-apex bounds | (1 only) | 1,041,049 / 383,956 / 248,885 |
| Selection report | `C:\temp\quasar-runs\rescore\prod\selection.txt` | `C:\temp\quasar-runs\rescore\v2-prod\selection.txt` |

## Step 3: Prediction with the tuned Osprey model

Every target and decoy is predicted with the same model: Osprey's tuned Astral model
(`C:\temp\quasar-runs\osprey-master\astral-tuned\osprey.model.zip`), through
`Osprey --task PredictLibrary --precursors precursors.tsv` with Chronologer RT and the 20 most
intense fragments between m/z 200 and 1,960 (`predict.sh`). The tuned library itself cannot be reused:
it covers only 34.6% of the v1 targets (no charge 4, no oxidized methionine, one missed cleavage) and
its decoys are Osprey's reversals (last residue kept), not Quasar's, so it is not label-symmetric with
Quasar's decoys. For the precursors it does cover, the fresh prediction gives the tuned library's
spectra and RT exactly (`C:\temp\quasar-runs\rescore\predtest`).

`pair_blib.py` then writes the predicted blib's `DecoyPairs` table from `pairs.tsv`, so Osprey's
`--decoys-in-library` pairs each Quasar decoy with its target; `delta_blib.py` reuses an earlier
library's predictions for the forms it already holds.

| | v1 | v2 |
|---|---|---|
| Library | 770,811 pairs, 1,541,622 precursors (592 pairs lost to missing predictions) | 1,672,463 pairs, 3,344,926 precursors |
| Predicted | all, 44.6 min on the CPU (MS2 1,732 s, CCS 763 s) | 1,804,107 new in 52 min; 1,542,197 reused from v1 |
| Log | `C:\temp\quasar-runs\rescore\prod\predict.log` | `C:\temp\quasar-runs\rescore\v2-prod` |

The precursor-table route always predicts CCS, which a DIA run without ion mobility never uses: about
30% of the v1 prediction time.

## Step 4: Osprey coelution scoring at each candidate's bounds

Osprey already scores a library entry at caller-supplied boundaries in its Stage 6 rescore:
`ScoringContext.BoundaryOverrides`, a map from `LibraryEntry.Id` to (apex, start, end), read by
`PeakDataExtractor.TryExtract` inside `ScoringPipeline.RunCoelutionScoring`
([Osprey 11](../../Osprey/docs/11-boundary-overrides.md)). An entry with bounds skips the
top-fragment prefilter and the CWT peak search; its XICs are taken over the bounds plus a margin
(max(0.2, width) minutes), a synthetic peak is built at the mapped apex and boundaries, and every
feature is computed by the same calculators as a first-pass peak
([Osprey 03](../../Osprey/docs/03-spectral-scoring.md#b1-pipeline-order)), so the scores are on
Osprey's own scale. Rescoring uses this path for the first-pass search itself: every entry is scored
at its pair's candidate bounds.

The prototype has no Osprey flag for this. `OspreyOverride.exe` (scratch C#, built at
`C:\temp\quasar-runs\_bin\osprey-override`) runs Osprey's `Program.Main` in process with Harmony
patches: a postfix on the `ScoringContext` constructor installs a `BoundaryOverrides` map for every
context, and a prefix on `PeakDataExtractor.TryExtract` registers each entry's bounds by its modified
sequence and charge. Everything else is Osprey as its command line runs one HRAM file
(`run-osprey.ps1`: `--resolution hram`, 20 ppm fragments, `--decoys-in-library`, `--run-fdr` and
`--experiment-fdr` 0.01 at precursor level, `--shared-peptides all`, `--protein-fdr` 0.01,
`--fdrbench`, 16 threads, the `osprey-master-85a758d0b0` build). In particular Osprey's own mass and
RT calibration runs on the candidate library as usual, so the RT features measure each entry's
distance from its calibrated predicted RT, and Osprey's two dedup passes (`DeduplicateDoubleCounting`,
`DeduplicatePairs`) run after scoring as usual. `--no-prefilter` only matters for an entry without
bounds; every entry had them.

## Step 5: Top-3 distinct-apex bounds, kept by coelution_sum

A pair's best-hyperscore spectrum is often not where the peptide elutes (see "What limits it"). With
`--top 3` the launcher patches `CoelutionScorer.ScoreCandidate` to score each entry once at each of
its pair's bounds, up to 3, and keep the `FdrEntry` with the highest `coelution_sum` (PIN feature 0,
Osprey's pre-classifier ranking score and the score its double-counting dedup keeps the stronger peak
by). The choice is label-blind: a target and its decoy choose among the same bounds by the same rule,
so neither side gets more chances than the other. Each precursor is still one library entry, so there
are no duplicate-precursor effects on the competition.

On v2, 1,264,807 entries were scored at several bounds; the kept bounds were the first (best
hyperscore) for 574,949, the second for 532,052 and the third for 157,806. Hyperscore and Osprey's
coelution disagree on the place more often than not.

## Step 6: Osprey FDR

Osprey's own FDR on the scored entries, as its command line runs a single file: the per-run first pass
with paired target-decoy competition by base id, run and experiment q-values at precursor and peptide
level, and protein FDR ([Osprey 07](../../Osprey/docs/07-fdr-control.md)). Counts below are stripped
peptides in Osprey's `osprey.blib` at 1%; entrapment counts come from `FDRBench-Input.tsv` with
natural Arabidopsis entrapment at r = 1 and are given as combined / lower-bound FDP
([12](12-validation.md#entrapment-methodology)). The entrapment runs repeat Steps 1 to 6 from a
candidate search of the human plus Arabidopsis database (`C:\temp\quasar-runs\rescore\entrap-cand`),
so the entrapment peptides enter the library only through the index step, as the targets do.

---

## Results on run 55

Astral run 55, stripped peptides at 1%. "Shared with Osprey" is of Osprey's 101,269 peptides
(`C:\temp\quasar-runs\cmp55\osprey\osprey.blib`); KEY is of the 30,024 missed dispersed and
shared-cluster precursors (`C:\temp\quasar-runs\candidates\grid\prod\ceiling.tsv`). Wall time and
peak working set are the human search's Osprey run (the entrapment runs shared the machine).

| Variant | Peptides at 1% (at 0.1%) | Shared with Osprey | KEY | Entrapment: human peptides at 1%, FDP | At 0.1% | Osprey wall, peak memory |
|---|---|---|---|---|---|---|
| Quasar top-1, clusters only (`ionrate2`, tiered+rt+osprey) | 37,018 | | | 34,959, 1.12% / 0.56% | 34,019, 0.14% | |
| Quasar top-1, clusters and groups (`nb1`) | 42,815 | | | 40,705, 1.11% / 0.56% | 38,935, 0.15% | |
| v1: rescoring, clusters only, best-1 bounds | 51,865 (49,975) | 48,866 (48.3%) | 10,560 (35.2%) | 50,174, 1.00% / 0.50% | 48,654, 0.21% | 7.1 min, 18.7 GB |
| v2: rescoring, clusters and groups, best-1 bounds | 59,669 (56,874) | 55,780 (55.1%) | 16,515 (55.0%) | 57,411, 1.01% / 0.50% | 55,395, 0.17% | 7.8 min, 34.5 GB |
| **v2: rescoring, clusters and groups, top-3 bounds** | **63,612 (60,858)** | **59,296 (58.6%)** | **18,568 (61.8%)** | **60,102, 1.05% / 0.52%** | **57,619, 0.18%** | **8.5 min, 34.8 GB** |
| Osprey normal RT search on the v1 candidate library (upper bound, not local) | 67,359 (61,768) | 60,925 (60.2%) | 15,313 (51.0%) | 60,989, 0.83% / 0.42% | 57,484, 0.10% | 11.8 min, 13.8 GB |

Sources: `C:\temp\quasar-runs\rescore\prod\results.txt` (v1 and Osprey normal),
`C:\temp\quasar-runs\rescore\v2-prod\override\results.txt` (v2 best-1),
`C:\temp\quasar-runs\rescore\v2-prod\results.txt` (all three rescoring variants),
`C:\temp\quasar-runs\rescore\entrap-prod\results.txt` (v1 and Osprey normal entrapment),
`C:\temp\quasar-runs\rescore\v2-entrap\results.txt` and `results-top3.txt` (v2 entrapment), and
`C:\temp\quasar-runs\postgroup\nb1\entrap-fdp.txt` (both Quasar top-1 rows); wall times in
`C:\temp\quasar-runs\rescore\timing.tsv`.

What the table shows:

- **Every rescoring variant is calibrated.** Combined entrapment FDP is 1.00 to 1.05% at q 0.01 and
  0.17 to 0.21% at q 0.001; the top-1 first pass is 1.11 to 1.12%.
- **Top-3 rescoring of the group spectra finds 48% more human peptides than the top-1 first pass on
  the same spectra** (60,102 against 40,705) and 72% more than the top-1 pass without groups. It keeps
  nearly everything top-1 finds: of the 37,018 peptides of the top-1 pass without groups it misses
  666, and the union is 64,278.
- **v1 to v2 (groups)** adds 10,216 peptides and loses 2,412; **best-1 to top-3** adds a net 3,943 more. Against
  v1, top-3 adds 12,611 and loses 864.
- **It reaches the index-step ceiling.** v2 top-3 shares 58.6% of Osprey's peptides against a ceiling of
  58.3% in own window and time, and finds 61.8% of the KEY precursors against a ceiling of 62.7%; v1
  found 48.3% and 35.2% against 49.9% and 39.0%. (Shared peptides can pass the ceiling slightly, since
  a stripped peptide counts as shared when any of its forms is found.) Better scoring of these
  candidates has little left to give; more must come from the candidates.
- **Osprey's normal search on the same candidate library finds more** (67,359 on the v1 library; 65,366
  on its tuned-space part, `C:\temp\quasar-runs\rescore\prod\tuned-normal\results.txt`), because it
  searches each entry over its RT tolerance instead of at the candidates' places. Its extra peptides
  come from that search, not from the candidates (below). Of the 6,434 peptides it finds that the
  full Osprey search does not, 4,760 are inside the tuned library's space and 1,135 are charge-4 only
  (`C:\temp\quasar-runs\rescore\prod\new-peptides.txt`).

**Run 49 confirmation (2026-11-29).** The v2 top-3 pipeline on run 49 (candidates of its 307,307
cluster and group spectra; 1.70M human pairs; 1.27M precursors predicted new, the rest reused from run
55) finds 64,147 peptides at 1% (run 55: 63,612) and, on the entrapment library, 60,446 human peptides
at 0.92% combined / 0.46% lower FDP (q 0.001: 58,283 at 0.16%). Best-1 gives 59,925 and 57,732 at 0.88%.
Run 49's top-1 first pass: 35,150 human peptides at 1.15% without groups, 40,810 at 1.12% with groups
(`C:\temp\quasar-runs\postgroup-confirm\49\entrap-fdp.txt`). Top-3 keeps all but 667 of the 37,161
peptides of run 49's default search. Results: `C:\temp\quasar-runs\rescore\run49`; human top-3 7.3 min
and 36.7 GB, entrapment 8.8 min and 47.3 GB.

---

## What limits it

**1. The index-step ceiling in own window and time.** Rescoring now recovers nearly every Osprey
peptide the production gate proposes in its own window and time (above), so the gate sets the result.
Loosening it raises the ceiling slowly and the library and chance level quickly (the gate grid): the
production pass plus pooled cap 200 reaches 63.6% of Osprey's peptides and 74.0% of KEY at 3.75M
forms (chance 3.1%); pooled without a cap reaches 72.6% and 88.0%, at 7.2M forms, 520 s of candidate
scoring and a chance level of 11.7%. Each step costs prediction time and memory in proportion to the
library (Step 3), and a looser gate admits more decoy-like candidates, which the entrapment check must
show the FDR still holds for. The union of the production and pooled cap-200 libraries on run 55 was
selected (2,793,345 pairs, 5.59M precursors, `C:\temp\quasar-runs\rescore\union\selection.txt`) but
not predicted or scored.

**2. Candidates proposed away from the elution.** Of the 20,330 precursors the v1 normal search finds
and v1 rescoring does not, 18,658 have the normal search's apex more than 0.5 min outside the chosen
pseudo-spectrum. Scoring every candidate spectrum of each pair, not just the best, would recover at
most 3,630 of the 20,330 (17.9%): 9,038 (44.5%) are targets that are candidates only away from their
elution, and 7,533 (37.1%) come from decoy-only pairs, whose target has no candidate spectrum at all
(`C:\temp\quasar-runs\rescore\prod\apex_vs_bounds.txt`, `multi_spectrum.txt`). Top-3 bounds and the
group spectra recover part of the first group; the rest needs a candidate near the elution, which a
peptide whose fragments are dispersed may not have in any spectrum. Within one run only a
peptide-centric search would find those, which is the direction not taken; across runs,
reconciliation places them at the consensus RT.

**3. Memory when every entry is held.** Osprey holds one `FdrEntry` per scored entry, with its library
fragments and reference-XIC slice, for the whole run. The override path gives every entry a peak (no
prefilter, no failed CWT search): v1 scored 1.54M entries against the normal search's 1.12M and
peaked at 18.7 GB against 13.8 GB; v2 (3.34M precursors) peaked at 34.5 to 34.8 GB, and the v2
entrapment runs (4.76M precursors) at 45.5 to 47.4 GB. A 64 GB machine cannot run two of these at
once. The in-process port must score per window and keep only what the FDR and reconciliation read
(Port plan).

---

## Lessons from MSFragger-DIA

MSFragger-DIA (Yu et al., Nat Commun 2023; notes in
`C:\Dev\ai\.tmp\sessions\20261126-quasar\paper\msfragger-dia-yu2023.md`) also searches DIA scans with
a fragment index, keeps a deep candidate list (128 per scan for wide windows) and rescores
candidates downstream. Three points bear on this design.

**Two-stage FDR overshoots.** MSFragger-DIA builds a library at 1% global peptide and protein FDR,
then quantifies with DIA-NN at a separate 1%. On their own entrapment test the pipeline reached 1.9%
protein FDP, against 1.2% for single-stage DIA-NN. Rescoring avoids the second stage: the index step is
a gate applied to targets and decoys alike (Step 2), not a q-value cut, and the only FDR is Osprey's
over the final scores, with the decoys carried through every step. The entrapment numbers above
(1.00 to 1.05%) are the check. The port must keep it that way: no Quasar Search q-value may gate the
rescoring library.

**Greedy peak assignment.** Within each scan MSFragger-DIA accepts the top peptide, removes its matched
peaks, rescores the rest of the list and stops when fewer than 4 peaks remain, so each peak is credited
to one peptide at most. The prototype does not: each candidate is scored on the raw XICs on its own,
and a secondary candidate that shares fragments with the primary can inherit its evidence. Two things
limit the risk: Osprey's `DeduplicateDoubleCounting` drops a same-class entry whose top 6 fragments
overlap another's by half or more within 5 spectra, keeping the higher `coelution_sum`; and the
composition analysis found a dispersed peptide's ions mostly on their own peaks (5% shared). Neither
has been measured on the rescoring output itself (open item 4).

**Apex agreement.** MSFragger-DIA gathers a candidate's fragments across scans by apex only: it drops
fragments whose apex is more than 0.1 min from the median apex, and vetoes a PSM whose precursor
feature disagrees (but not one with no precursor feature). Osprey's coelution scoring already measures
agreement more strictly, through the fragments' profile correlation at the chosen bounds; the 0.1 min
distinct-apex rule of Step 5 uses the same scale. Their other finding supports Step 3: replacing
empirical library spectra by predicted ones lowered their FDP.

---

## Port, stage 1: rescoring in Quasar.exe

**Status: Implemented, off by default** (`--rescore`, 2026-11-29; `Quasar/Rescoring/`). One run, in process, after
the pseudo-spectrum mzML is written:

```text
Quasar.exe -i run.raw --rescore search.json --rescore-model osprey.model.zip --rescore-osprey Osprey.exe
           [--rescore-cache <dir>] [--rescore-top-k 10|5,10,0] [--rescore-fasta <fasta>]
           [--rescore-cache-seed <blib>] [--rescore-calibration <osprey .calibration.json>]
```

| Step | Class | What it does |
|---|---|---|
| 1 | `CandidateSearch` | Builds the Quasar Search database from the configuration (its FASTA, or `--rescore-fasta`), converts each in-memory `PseudoSpectrum` into the `RawSpectrum` the written mzML reads back as (`SageMzml`: float m/z and intensity, the window precursor first), and runs `Scorer.ScoreAllCandidates` on every searchable spectrum. A spectrum's candidates enter the selection up to rank `--rescore-top-k` (default 10, 0 for all; targets and decoys ranked together by hyperscore, so the cap is label-blind). The best 8 hits per (form, charge, label) are kept. |
| 2 | `PairSelector` | `select_pairs.py`'s rule: a target form and its Quasar decoy (`PeptideForm.Reverse`, first and last residues kept) enter when either is a candidate; pairs whose decoy is a target peptide (I/L folded) or whose target has no protein are dropped. Bounds: the best-hyperscore candidate spectrum over both members (`start_rt`, `end_rt` and the apex of that pseudo-spectrum); target and decoy share them. |
| 3 | `PredictionCache`, `OspreyCliPredictor` | The predicted library is a BiblioSpec library that grows across runs, `<cache>/quasar-library.<model hash>.blib`, written with Osprey's `LibraryBlibWriter` and read with its `BlibLoader`: targets and decoys with the `DecoyPairs` table (Osprey doc 24), so Osprey's `LibraryLoader` and Skyline read it. A run looks its precursors up by form key (residues, modification masses to 2 decimals, charge), predicts only the missing ones and appends them. Prediction runs Osprey's command line as a subprocess (`--task PredictLibrary --precursors`, the tuned model, Chronologer RT, 20 fragments between m/z 200 and 1,960), as the prototype did: no public in-process prediction API exists. |
| 4 | `ResidentSpectra`, `RescoreCalibration` | The raw spectra come from the `RunData` Quasar already holds (read as Osprey reads a run), not from a second read. Calibration is built from Quasar's data (below). |
| 5 | `CandidateRescoring.Score` | Each isolation window in parallel: `CoelutionScorer.ScoreWindow` on the window's library entries with `ScoringContext.BoundaryOverrides` set to each entry's pair bounds, then that window's `DeduplicateDoubleCounting`, and each `FdrEntry` cut to the FDR features at once; `DeduplicatePairs` over the run. `RunCoelutionScoring` is not called: it scans the whole library once per window for its weights and per window again inside `ScoreWindow`. |
| 6 | `CandidateRescoring.Fdr` | `PercolatorEngine.ScoreRunWithOwnModel`, Osprey's per-run first pass (gbdt, protein-best column, out-of-fold scoring) with its run precursor and peptide q-values. One run: the experiment precursor q is max(run precursor q, run peptide q), the floor Osprey's `ClampExperimentQToBestRunFlat` sets, and the blib and the counts use it. |
| Out | | `<stem>.rescore.tsv` (every scored entry: label, peptide, charge, proteins, apex and bounds, coelution_sum, score, precursor, peptide and experiment q, best hyperscore, which member was a candidate) and `<stem>.rescore.blib` (targets at experiment q <= 0.01, each with its predicted fragments, apex and boundaries; written with `OspreyBlibWriter`). With several `--rescore-top-k` values each is rescored in turn and its outputs carry `.top<k>` or `.all`. |

**Calibration from Quasar's data.** Osprey's `Calibrator` is internal to Osprey.Tasks, so the calibration is
built from the candidates themselves: the pairs are competed on their best hyperscore (target against decoy,
label-symmetric), and the target winners at 1% q (at most 20,000, best first) give their predicted RT against the
apex of their best pseudo-spectrum for `RTCalibrator` (LOESS at Osprey's HRAM bandwidth 0.1, robust, 80% outlier
retention; a line below 200 points), and at that apex the ppm errors of their top 6 predicted fragments in the
nearest raw MS2 scan and of their M+0 in the nearest MS1 scan, as Osprey's calibrator collects them, for
`MzCalibration.CalculateMzCalibration`. The competition gates only the calibration, never the library.
`--rescore-calibration` scores with an Osprey `.calibration.json` instead, to compare with Osprey's own.

**CCS.** CCS is predicted only for a run with ion mobility (`RunData.HasIonMobility`: any spectrum with an
ion-mobility dimension, timsTOF). An entry without CCS (null `collisionalCrossSectionSqA`) is complete for a run
without ion mobility; for a run with it, it counts as missing, is predicted again with its CCS and replaces the
entry. The Osprey command line's precursor-table route predicts CCS whether asked or not (CarafeSharp
`LibraryGenerator`), so the subprocess still spends that time; Quasar only stores it when the run needs it.

**Concurrency.** Appends to the library are serialized by an exclusive lock file (`<library>.lock`, opened
without sharing, retried while another run holds it). Under the lock the library is read again, so entries another
run appended meanwhile are kept, the merged library is written to a temporary file and moved over the library.
Readers take no lock; the move retries while a reader has the file open, so a reader sees the old or the new
library, never a partial one.

### Stage 1 on run 55

Astral run 55, 16 threads, idle machine, Release build; Quasar's own 470 s (clustering, pseudo-spectra) come first.
The library was seeded from the prototype's predicted libraries (`--rescore-cache-seed`, the same model and
settings), so the runs below are warm; cold prediction is measured on 20 windows. Counts are stripped peptides at
experiment q <= 0.01; entrapment as FDRBench combined / lower FDP (r = 1). The selection reproduces the prototype's
exactly (298,101 spectra, 6,301,633 candidates, 1,026,180 + 959,646 forms, 1,673,890 pairs, 536 collisions; entrapment
2,382,895 pairs).

| Rank cap | Pairs | Entries scored | Human peptides (precursors) | Entrapment: human peptides, FDP | Scoring | FDR |
|---|---|---|---|---|---|---|
| all (the prototype's) | 1,673,890 | 3,286,986 | 59,621 (72,079) | 57,325, 1.01% / 0.51% | 99.5 s | 120.1 s |
| 10 (default) | 763,583 | 1,502,090 | 55,912 (67,330) | 53,015, 1.08% / 0.54% | 48.7 s | 100.3 s |
| 5 | 445,633 | 878,473 | 52,090 (62,509) | 49,164, 0.96% / 0.48% | 33.6 s | 99.3 s |
| Prototype v2 best-1 (Osprey's `Main` with Harmony) | 1,672,463 | 3,287,544 | 59,669 (72,077) | 57,411, 1.01% / 0.50% | 373.7 s (PerFileScoring, with calibration) | 32.6 s + model training inside PerFileScoring |

The port finds the prototype's result: 59,151 of the prototype's 59,669 peptides are shared (643 only in the port,
518 only in the prototype), and the entrapment FDP is the same. Sub-steps of the human run, all candidates:
candidates 57.9 s (database 11 s, `ScoreAllCandidates` on 298,101 spectra), selection 4.5 s, library 31.2 s (reading
the 3.35M-entry library 25.3 s, 1,363 new precursors predicted 4.0 s), raw spectra 0.9 s, calibration 1.5 s (20,000
points, RT MAD 0.074 min, MS2 SD 1.68 ppm), scoring 99.5 s wall (1,407 s CPU), FDR 120.1 s, output 13.0 s: 330 s, and
252 s at rank 10. Peak working set 52.1 GB, reached in the FDR on 3.3M rows (33.2 GB after scoring). Sources:
`C:\temp\quasar-runs\rescore-port\prod55` and `entrap55` (`quasar.stderr.log`, `results.txt`, `entrap-fdp.txt`),
`C:\temp\quasar-runs\rescore-port\timing.tsv`.

What the timings show:

- **Scoring at bounds is fast**: 0.42 ms of CPU per entry, 34 to 100 s wall for 0.9 to 3.3M entries. The FDR is now
  the largest cost and nearly fixed: Osprey's two-round gbdt first pass takes 74 s on 0.2M rows, about 100 s on 0.9 to
  1.5M and 120 to 139 s on 3.3 to 4.7M. The linear SVM (`OSPREY_FDR_MODEL=svm`, which Quasar honors as Osprey does) is
  no way out: 235 s on the 0.2M rows, with 4% fewer peptides (`C:\temp\quasar-runs\rescore-port\svm-w40`).
- **The rank cap trades peptides for library size**: rank 10 keeps 94% of the peptides with 46% of the library;
  rank 5 keeps 87% with 27%. The entrapment FDP holds at every cap.
- **Prediction, cold and warm** (20 windows, 40 to 59, rank 10, empty library, `cold-w40` and `warm-w40`): the cold
  run predicted 205,593 precursors in 147.3 s through Osprey's command line (1,400 per second, model load and the CCS it
  always predicts included) and wrote the library in 8.8 s; the warm run read them back in 1.6 s and predicted none
  (53 precursors the predictor returns nothing for are asked again each run, 1.3 s). Both found 9,848 peptides. At that
  rate the 1.5M precursors of run 55 at rank 10 take about 18 min cold and the 3.35M of all candidates about 40 min.
- **Reading the predicted library** costs 25 to 50 s per run (Osprey's `BlibLoader` reads every entry, 3.35M to
  5.7M), whatever the run needs.

---

## Port plan

### Osprey entry points

| Piece | Osprey type | Access |
|---|---|---|
| Score entries at given bounds | `ScoringPipeline.RunCoelutionScoring` (`Osprey.Scoring`) | public |
| Bounds map | `ScoringContext.BoundaryOverrides`, `ScoringContext.WithBoundaryOverrides` | public |
| Bounds supplied per window | `ScoringContext.BoundaryResolver` (`IWindowBoundaryResolver`: `CoelutionScorer` asks it for the bounds of each candidate it resolves, window by window) | public |
| Library entries, decoy id bit | `LibraryEntry`, `LibraryEntry.DECOY_ID_BIT` (`Osprey.Core`) | public |
| Scored entries | `FdrEntry` | public |
| Per-run first-pass model | `PercolatorEngine.ScoreRunWithOwnModel` (already used by [09](09-percolator.md)) | public |
| Mass and RT calibration of the run against the library | `Calibrator` (`Osprey.Tasks`) | internal |
| First-pass q-value functions | `PercolatorQValues` methods ([09](09-percolator.md#step-3-run-and-experiment-q-values)) | internal, reached by reflection in the harness |
| Several bounds per entry, best kept | none (the prototype patches the private `CoelutionScorer.ScoreCandidate`) | to add |

`RunCoelutionScoring` needs the run's `RTCalibration` and MS2 and MS1 `MzCalibrationResult`. In the
prototype Osprey's internal `Calibrator` makes them from the candidate library. The port can either
reach it (`InternalsVisibleTo Quasar` in `Osprey.Tasks`, as [09](09-percolator.md#known-limitations-and-open-items)
already needs for the q-value functions) or build them from Quasar's own first pass (the passing PSMs'
cluster apexes against predicted RT, [07](07-prediction-rt-and-spectra.md#step-2-the-per-run-calibration-cross-fitted)).
Reaching `Calibrator` first keeps the prototype as an exact oracle; a Quasar-built calibration is a
later change, to be judged by entrapment.

**Top-3 bounds.** Two ways without the Harmony patch:

1. Call `RunCoelutionScoring` once per bounds index (all entries at their first bounds, then the
   entries with a second, then a third) and keep each entry's highest `coelution_sum`. Public API only,
   but Osprey's dedup passes then run within each call, before the choice, whereas the prototype
   chose first and deduplicated after; the counts would need checking against the prototype.
2. Add a multi-bounds override to Osprey (bounds lists per entry id; `CoelutionScorer` scores each
   and keeps the best by `coelution_sum` before building the entry). Small, matches the prototype
   exactly, and useful to Osprey's own `UseCwtPeak` planning. Preferred.

### Per-window scoring

`RunCoelutionScoring` already works window by window (`Parallel.For` over isolation windows), but it
takes the whole library and returns every `FdrEntry` at once, which is where the 35 to 47 GB came from.
The port calls it per window, or per batch of windows, with that window's library subset and Osprey's
streaming `IWindowSpectraProvider`, and reduces each `FdrEntry` at once to what later steps read: entry
id, label, charge, the chosen bounds, the feature vector and `coelution_sum`. Library fragment lists and
reference XICs are dropped once a window is done; the blib re-derives what it needs (below). Quasar's
search already proceeds per window, so candidates, selection and scoring of one window can run before
the next window's candidates exist. Pair selection can be per window too: a pair's candidate spectra
come from the windows that hold its precursor m/z, the windows Osprey scores it in.

### Prediction cost and caching

Prediction is the largest cost: 44.6 min for 1.54M precursors and 52 min for 1.8M on 16 CPU threads.
In process:

- Do not predict CCS (about 30% of the v1 time).
- One cache of predictions per experiment, keyed by (modified sequence, charge) and the model: runs of
  one sample share most forms, and v2 reused 1.54M of its 3.34M precursors from v1. Predict the
  union of the runs' selected forms once, then score each run.
- The same cache serves the raw-data scores of the first pass ([08](08-raw-data-scores.md)),
  reconciliation's rescoring and the blib, which today re-predicts MS2 (111 s on run 55).
- One model. The harness's first pass predicts with pretrained AlphaPeptDeep and Chronologer
  ([07](07-prediction-rt-and-spectra.md)); rescoring used Osprey's tuned Astral model. The port should
  settle on one per instrument, with decoys predicted exactly as targets
  ([07](07-prediction-rt-and-spectra.md#decoy-symmetry)).
- The GPU path is untested ([07](07-prediction-rt-and-spectra.md#device)).

### Feeding reconciliation and the blib

- **Entry ids.** The prototype's library ids are Osprey's per library. The port uses Quasar Search's
  base id per (target form, charge), the same in every run, with the decoy bit for the paired decoy
  ([09](09-percolator.md#step-1-entries-and-pairing-ids)), so the cross-run competition and the
  consensus see one id per precursor.
- **Reconciliation input.** The rescored entries replace the top-1 first-pass entries as
  reconciliation's input ([11](11-consensus-and-reconciliation.md#step-1-one-peak-per-run-and-precursor)):
  one peak per run and entry id, at its chosen bounds, with run q-values from Osprey's competition. A
  pair's other candidate bounds are the natural "move to another cluster" choices of the plan; gap
  fills are unchanged.
- **Features.** The rescoring features are Osprey's raw-data scores at a peak, the same family as the
  peak-level model's ([11](11-consensus-and-reconciliation.md#step-3-the-peak-level-model)). Whether the
  first pass and the peak-level model can then share one feature set (and the kept peaks their
  first-pass scores) is open; frozen weights for the planned peaks stay the rule.
- **The blib.** Unchanged in rule ([10](10-in-source-fragments-and-blib.md#the-blib)): one fixed
  fragment set per precursor, the top predicted fragments (now from the prediction cache), with areas
  from the raw XICs inside the precursor's boundaries in the best run, which are now the chosen
  candidate bounds or the reconciled ones. No fragment is dropped for interference.

---

## Validation

The results table is the validation so far: one run (55), human and natural-entrapment searches for
each rescoring variant, and Osprey's normal search on the same library as the reference. Run 49 is in
progress (above). The prototype's checks:

| Check | Result | Where |
|---|---|---|
| Fresh prediction equals the tuned library | identical spectra and RT for the precursors the tuned library holds | `C:\temp\quasar-runs\rescore\predtest` |
| Every entry scored at Quasar bounds | the launcher reports entries with and without bounds at exit; small test (10,000 pairs) all at bounds | `C:\temp\quasar-runs\rescore\predtest3\override\osprey.stderr.log` |
| Small end-to-end test | 10,000 pairs: normal 1,050 precursors at 1%, override 806; 214 of the 267 normal-only have their apex more than 0.5 min outside the chosen bounds | `C:\temp\quasar-runs\rescore\predtest3` |

## Known limitations and open items

1. Port into Quasar: stage 1 done (one run, best-1 bounds, [Port, stage 1](#port-stage-1-rescoring-in-quasarexe)).
   Next: top-3 bounds, feeding reconciliation, the FDR cost, and the Osprey and CarafeSharp changes stage 1 works
   around (calibration and prediction are internal; `LibraryEntry` carries no CCS; `BlibLoader` reads whole libraries).
2. Add the multi-bounds override to Osprey, or check the per-bounds-call variant against the
   prototype.
3. Confirm on run 49 (in progress) and run 60, and with three-run reconciliation fed by the rescored
   entries.
4. Measure fragment sharing among passing entries at the same bounds (MSFragger-DIA's greedy
   assignment); if secondary candidates inherit the primary's evidence, add the assignment as a
   filter or a feature and check entrapment.
5. Loosen the gate (production plus pooled cap 200, already selected for run 55) once prediction is
   cached; judge by entrapment as well as by the ceiling.
6. One prediction model for the first pass, rescoring and the blib.
7. The decoy-only pairs (37% of the normal-only precursors in v1) are the price of label symmetry in
   local scoring; reconciliation, not a peptide-centric search, is where their targets can still be
   placed.
8. Unit-resolution (Stellar) data untried.

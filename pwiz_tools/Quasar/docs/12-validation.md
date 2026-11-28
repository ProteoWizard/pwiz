# 12. Validation

> Pipeline stage: cross-cutting. Spec: [6c](00-spec.md#6c-checking-the-fdr),
> [Validation and benchmarks](00-spec.md#validation-and-benchmarks).

Quasar's identifications are judged two ways. **Entrapment** asks whether the reported q-values are
honest: a foreign proteome is searched beside the human one, and every foreign identification is a
known false one. **Comparison with Osprey** on the same runs asks what Quasar finds and what it
misses: Osprey's peptide-centric search is the reference for what is in the data, and the coverage
analysis says, for each precursor Osprey finds and Quasar does not, whether the clustering or the
search lost it. This document states the methods once; the stage documents cite the results.

---

## Entrapment methodology

**The database.** The human FASTA (`uniprot_human_jan2025_yeastENO1_contam_ADpeps.fasta`) plus the
33,992 proteins of the *Arabidopsis thaliana* reference proteome UP000006548, a natural foreign
proteome rather than shuffled sequences. Over searchable tryptic peptides the entrapment-to-target
ratio is **r = 1.000**. Both proteomes are targets to the search; Quasar Search makes reversed decoys of
both, and the decoy competition never sees the species.

**The estimators** (FDRBench; [Osprey fractional-entrapment](../../Osprey/docs/fractional-entrapment.md)),
for N_T human and N_E Arabidopsis identifications passing a q threshold:

```text
combined FDP     = (1 + 1/r) x N_E / (N_T + N_E)
lower-bound FDP  = N_E / (r x (N_T + N_E))          at r = 1, combined = 2 x lower bound
```

Results are stated as "N_T human peptides at combined% / lower-bound%", for stripped peptides unless
noted. The combined estimate is read comparatively, as an upper estimate: a method is honest when it
stays near the reported q across thresholds, and two methods are compared at the same q.

**How it is used.**

- **Overall**: every variant of the search at q 0.1% to 5% ([09](09-percolator.md#validation)).
- **By added set**: a change that adds identifications (a clustering option, more ranks) is judged by
  the FDP of the peptides it **adds**, not the total, which can hide them ([04](04-clustering.md#rejected-experiments)).
- **By stratum**: reconciliation's kept, moved and gap-filled peaks separately at the run level, and
  the experiment level ([11](11-consensus-and-reconciliation.md#results-three-astral-runs)).
- **By peptide class** (spec 6c): planned as routine reporting.

**The first check used shuffled entrapment** (2026-11-26, r5 searched by Rust Sage against the Carafe
library's target peptides plus 1:1 shuffled partners): 35,378 peptides at 1% spectrum and peptide q,
268 of them entrapment, combined FDP 1.5% (shuffled entrapment overestimates, about 1.6 times in the
Osprey work). The 31,893 peptides Osprey also found in run 55 held 0 entrapment; the 3,485 Osprey did
not find held all 268, an FDP estimate of 15% (about 10% after the shuffle bias). The overall FDR on
chimeric pseudo-spectra was near nominal, but the "new" subset carried most of the errors: **report
the gain with its own FDR**. Result: `C:\temp\quasar-runs\entrap`.

## Osprey as the reference

**Run-level truth comes from the blib's `RetentionTimes` table**, one row per precursor and run with
that run's q and boundaries. `OspreyRunScores` and `OspreyPeakBoundaries` hold only each precursor's
best run: on run 55 that is 29,477 precursors against the 89,137 at 1% in the run (July build).
`OspreyRunReader` and the comparison scripts read `RetentionTimes`.

| Osprey truth | Run 49 | Run 55 | Run 60 | Experiment | Source |
|---|---|---|---|---|---|
| July build (26.1.1.197), peptides at run q 1% | 79,422 | 79,422 | 78,384 | | TODO 2026-11-26 |
| Master 85a758d0b0, CarafeSharp library fine-tuned on run 55 (CPU, 147.6 min), peptides at run q 1% | 100,309 | 99,936 | 98,977 | 111,896 (131,646 precursors) | `C:\temp\quasar-runs\osprey-master\astral-tuned\osprey.blib`, `C:\temp\quasar-runs\recon\osprey-reference.txt` |
| Same library, single-run search of run 55 (cmp55) | | 101,269 peptides, 118,771 precursors, 8,397 protein groups; 7.6 min, 26 GB | | | `C:\temp\quasar-runs\cmp55\osprey` |

(Runs 49 and 55 happen to have the same number of July peptides; the sets differ.) Stellar truth, the
same build tuned on run 21 with `hela-filtered.fasta`: 37,444 / 37,661 / 37,822 peptides in runs 20 /
21 / 22.

## Which numbers predate which fixes

Read older numbers with these in mind:

| Fix or change (date) | Numbers it affects |
|---|---|
| Astral analyzer read as `other` until 2026-11-27: Orbitrap Hardklor model and ion alpha 1 instead of 1.53 ([02](02-reading-and-peak-shape.md#step-2-analyzer-and-resolution)) | every Astral Quasar run of the night of 2026-11-26 (r4, r5, r8, r9, the window-81 benchmarks) |
| `OspreyRunReader` keyed entries by the 0-based loader index but looked up the 1-based `RefSpectraID`, so every known template was the next peptide's (fixed 2026-11-27) | the `--features unassigned` results of 2026-11-26, including the window-81 gain quoted in spec 3a (38 new peptides, 66 with the narrow search, against 75 / 92 in `--features all`) |
| New Osprey truth (2026-11-27) | recall against July truth (46% on r5) against new truth: run 55's tryptic wide plus narrow search 43,010 peptides, 41,185 also Osprey's (41.2%), 1,825 Quasar-only (5,180 against July truth) |
| Chimeric variant scored under the 200,000-row cap (until 2026-11-28) | every chimeric count before the all-rows-out-of-fold run, and the clustering comparisons made with it ([09](09-percolator.md#tiered-against-all-ranks)) |
| GBDT seed sensitivity (2026-11-28) | every tiered and tiered+rt comparison, including the RT feature's +21% ([09](09-percolator.md#seed-sensitivity)); use tiered+rt+osprey |

## Coverage against Osprey

**Method** (`osprey-coverage.py`, session script). For each Osprey precursor at run q 1% in run 55, find
the pseudo-spectra in its isolation window whose apex is inside Osprey's boundaries, and count the
precursor's b and y ions (ion index 2 on, charge 1 or 2) that each one holds within 10 ppm. A precursor
is **covered** when its best pseudo-spectrum holds at least 6, has **few fragments** when it has
pseudo-spectra but none holds 6, and has **no pseudo-spectrum** otherwise. The null is the peptide's
reversed sequence (C-terminal residue kept; same precursor m/z, window and time), matched the same way. Osprey's precursors whose peptide Quasar identified are the control.

| Quasar search | Osprey precursors Quasar missed | no pseudo-spectrum | few fragments | covered | Control (found): covered | Source |
|---|---|---|---|---|---|---|
| tiered, no RT (2026-11-27) | 73,509 | 0.6% | 85.7% | 13.7% (reversed null 0.1%) | 85.0% of 45,262 | `C:\temp\quasar-runs\cmp55\compare\coverage-final.txt` |
| tiered+rt | 61,058 | 0.7% | 89.9% | 9.5% (null 0.1%) | 74.1% of 57,713 | `C:\temp\quasar-runs\cmp55\compare\coverage-rt.txt` |

Of the missed precursors with pseudo-spectra (tiered), 13.8% have one holding at least 6 ions, about
30% hold 4 or 5 and about half hold 3 or fewer: their ions are split across neighboring pseudo-spectra
or absent. Of the few-fragment cases, 38.0% reach 6 ions only across all the pseudo-spectra inside the
boundaries, 12.8% only with the boundaries widened by half their width, and 49.2% nowhere. Of the
covered-but-missed, the search gave 46.1% no PSM, 44.9% a PSM in the best spectrum that did not pass,
and 8.9% a PSM elsewhere; with RT, 80.4% of the remaining covered misses got no PSM at all. So the
misses are mostly a clustering problem, about a fifth search sensitivity; the trace-level diagnosis is
in [04](04-clustering.md#diagnosis-why-quasar-misses-peptides-osprey-finds).

## Run 55: Quasar, DIA-Umpire and Osprey

Three pipelines on Astral run 55 (local raw copy, 16 threads, idle machine, High Performance power
plan, 2026-11-27): Quasar with Quasar Search and Percolator (tiered, RT, Osprey's raw-data scores with
coelution); DIA-Umpire's pseudo-spectra (C# msconvert, `--filter diaUmpire`, SWATH window type reading
the 167 windows from the data, MS1 10 ppm, MS2 20 ppm, charges 2 to 4) searched by Rust Sage at
DIA-Umpire's own precursors; and Osprey with the fine-tuned library. At 1%:

| Pipeline | Precursors | Peptides | Protein groups | Wall time |
|---|---|---|---|---|
| Quasar + Quasar Search + Percolator | 44,099 | 37,327 | 5,424 (picked group FDR) | 13.3 min + 2.6 min (search, Percolator without the later features) |
| DIA-Umpire + Sage | 21,857 | 18,961 | 2,973 (Sage) | 32.9 min (about 2 cores busy) + 0.5 min |
| Osprey | 118,771 | 101,269 | 8,397 | 7.6 min, plus a one-time 2-hour library tune on CPU |

Peptides found by all three 16,847; by Quasar and Osprey only 18,789; by Quasar alone 1,304; by Osprey
alone 64,186. Osprey finds 96% of Quasar's and of DIA-Umpire's peptides. Result:
`C:\temp\quasar-runs\cmp55\compare\three-way-final.txt`.

DIA-Umpire fits no elution model: B-spline-smoothed curves, precursor-fragment Pearson correlation
above 0.2 within 0.6 min of the precursor apex, rank caps, no splitting of shared intensity. At the
Astral's 2 to 3 points per FWHM that cannot separate co-eluters a scan apart, which is why Quasar keeps
its shape prior. On the semi-tryptic search (Rust Sage, class-specific q), DIA-Umpire gave 1,707
semi-tryptic peptides (1,224 not Osprey's) against Quasar's 3,330 (2,628). Results:
`C:\temp\quasar-runs\diaumpire`.

**What Osprey misses that Quasar finds** (run 55, new truth, tryptic Quasar search): 4,167 peptides.
77% are outside Osprey's library (63% semi-tryptic, 8.8% charge 4 only, 2.4% two missed cleavages, 2.3%
Met-oxidized only, 0.2% longer than 35 residues); 23% are tryptic within the library's limits (789 never
in the blib, 179 scored above 1%). Result: `C:\temp\quasar-runs\r8\55\osprey-missed-newtruth.tsv`.

## Three runs: Quasar and Osprey

With reconciliation ([11](11-consensus-and-reconciliation.md#results-three-astral-runs)), Quasar reports
about 48,700 stripped peptides per run at run q 1% (first pass about 37,000), at the first pass's
entrapment FDP, and 48,970 at the experiment level, with 6,009 protein groups. Osprey's three-run search
of the same raw files reports about 99,700 peptides per run and 111,896 at the experiment level, so
reconciled Quasar is about **49% of Osprey per run and 44% at the experiment level**.

## The positive control

`--features all` on runs Osprey has searched should re-find Osprey's tryptic identifications with
matching apexes and boundaries (spec Validation). Rust Sage on Quasar's pseudo-spectra at 1% spectrum
and peptide q (r8, 2026-11-26, July truth; predates the analyzer fix):

| Run | Osprey peptides | Sage wide | Both | Recall | Wide + narrow | Both | Recall |
|---|---|---|---|---|---|---|---|
| 49 | 79,422 | 40,083 | 35,567 | 44.8% | 41,636 | 36,745 | 46.3% |
| 55 | 79,422 | 41,235 | 36,473 | 45.9% | 43,010 | 37,830 | 47.6% |
| 60 | 78,384 | 39,753 | 35,513 | 45.3% | 41,449 | 36,797 | 46.9% |

Apex difference median 0.8 s and boundaries median 0.0 s in all three. Results:
`C:\temp\quasar-runs\r8\<run>\compare.txt`.

## Test suite

`Quasar.Test` holds 105 MSTest tests over the core math (EMG against datum at 1e-9, NNLS against brute
force, pooled fits, the window fit), file I/O (raw and mzML reading, the Osprey blib reader, the mzML
writer, the clusters parquet), the pipeline and command line on synthetic runs, and Quasar Search against
Rust Sage. Line coverage was 99% (8,454 of 8,582) on 2026-11-27. The harness has no unit tests; its
checks are the Python oracles beside it (`restratify.py`, the entrapment and summary scripts).

## Open items

1. Repeat the `--features unassigned` gain on the fixed reader, and decide whether known templates
   should explain only their own library fragments.
2. Rerun the positive control and the cluster benchmark on the fixed analyzer and the new truth.
3. Per-class entrapment as routine reporting; the protein-shuffled design for protein-aware steps
   ([Osprey protein-shuffled-entrapment](../../Osprey/docs/protein-shuffled-entrapment.md)) if Quasar
   adds one.
4. The Gain metric in Glimpse (an "Explained by Quasar" trace beside Peptide-like and Assigned), the
   closed loop into Osprey (spec Stage 7) and the held-out add-on check: **Planned**.
5. Stellar (unit resolution): no validated identification path yet ([06](06-quasar-search.md#unit-resolution)).

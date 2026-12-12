# 01. The candidate search: from raw files to a .qsr for Osprey

> Code: `Quasar/Candidates/` (`CandidateFinder`, `RawScanSearch`, `HyperscoreFilter`, `ScanRuns`,
> `PairSelector`, `PeptideForm`, `FastaDigest`, `PersistentPeaks`), `Quasar/Program.cs`; the file
> format is `Osprey.IO/QuasarCandidates.cs`, which Osprey reads.

Quasar shrinks a FASTA, with its enzyme and variable modifications, to the peptide forms that have
any chance of detection in a set of DIA runs, and writes them with their decoys as one candidate file
(`.qsr`). Osprey predicts a spectral library from that file, fine-tunes the prediction on its own
search of the training runs if asked, and searches every run. Quasar does no rescoring and no FDR of
its own: it is fast and light, and Osprey does everything after the shrink.

Why: Osprey searches a predicted library, and its cost grows with the library. A tryptic human search
is about 1.3 million peptide forms; semi-specific and phosphorylated searches are 10 to 160 times that
(see "Search-space sizes" below), too many to predict and search in every run. Quasar searches a few
runs (a gas-phase-fractionation set, or a few representative runs) and keeps what those runs show any
evidence of. A peptide the subset misses is lost from the final search; without the shrink, every
semi-specific and modified peptide is lost.

**Status.** This is a first effort at shrinking the search space in front of Osprey. The filter scores
with Sage's hyperscore, which fits this step best for now: it needs only the fragment index Quasar
already builds, and it is very fast. Other scores should still be tried (see "Open items"). If the
approach proves useful, it should become part of Osprey rather than stay a separate program.

---

## Commands

```
Quasar -i gpf1.raw gpf2.raw ... -c search.json -o gpf.qsr
Osprey -i run1.raw run2.raw ... --precursors gpf.qsr [--training-input gpf1.raw ...] -o osprey.blib
```

| Quasar argument | Default | |
|---|---|---|
| `-i`, `--input` | | Raw files or mzML. Several after one `-i`, or one `-i` each; each is searched in turn and the candidates merged. |
| `-c`, `--config` | | The search configuration, Sage-style JSON: FASTA, enzyme, modifications, tolerances, prefilter (examples in `scripts/configs`). |
| `-o`, `--output` | `<first input>.qsr` | The candidate file. |
| `--fasta` | the configuration's | The FASTA in place of the configuration's. |
| `--threads` | logical processors | |
| `--max-hits` | 128 | Preliminary hits fully scored per scan. |
| `--filter-q` | 0.7 | The per-charge hyperscore target-decoy q a candidate must pass. |
| `--specificity-split` | on for a semi-specific digest | Fully specific, C-terminus-only and N-terminus-only peptides each get their own preliminary hits and filter competition. |
| `--persistent-peaks` | 2/3 | Index only the peaks seen in k of some n consecutive scans of the window; `off` keeps every peak. |

`scripts/Run-QuasarOsprey.ps1` runs both commands with the lab's Osprey settings and times each step.

---

## The search, step by step

1. **Read** each run through ProteoWizard as Osprey reads it (vendor centroiding for raw files):
   MS2 scans grouped by isolation window (`Quasar.IO/RunReader.cs`).
2. **Process** every MS2 scan: its isolation window is its precursor (wide-window search), its peaks
   deisotoped, and with persistent peaks (default 2 of 3) only the peaks also seen in neighbouring
   scans of the same window are kept, then the top `max_peaks`.
3. **Digest** the FASTA with the configuration's enzyme and modifications into Quasar Search's
   database ([02](02-quasar-search.md)), with reversed decoys. With `prefilter`, the database is built
   and searched in chunks of proteins, so memory stays bounded for large search spaces; each scan
   keeps its best hits over the chunks.
4. **Index search**: each scan's top `--max-hits` preliminary hits from the fragment index are fully
   scored (hyperscore). For a fully tryptic digest the index holds y ions only (y3 and up) and a hit
   needs 3 of them before full scoring, unless the configuration sets `index_ion_kinds` or
   `min_preliminary_matched` (`RawScanSearch.ApplyTrypticIndexDefaults`).
5. **Filter**: a target-decoy competition on hyperscore, per precursor charge (and per specificity
   class with the split), keeps the PSMs with q at or below `--filter-q` (`HyperscoreFilter`).
6. **Runs of scans**: a form's candidate scans at most 2 scans apart are one run; each form keeps its
   best run (`ScanRuns`).
7. **Pairs**, label-blind (`PairSelector`): a target form enters with its decoy when either one is a
   candidate. The decoy keeps the first and last residues and reverses the rest with their
   modifications (PEPTIDEK becomes PEDITPEK). A pair whose decoy equals a target peptide (I and L
   folded) is dropped, and so is a target with no protein; proteins come from one pass over the FASTA
   digest (`FastaDigest`).
8. **Merge** the runs' pairs by target form: a target found in several runs keeps every protein and
   the most specific specificity class, which its decoy shares (`CandidateFinder.MergePairs`).
9. **Write** the `.qsr`.

Because the selection never looks at the label, a target and its decoy enter together, and Osprey's
target-decoy competition stays fair even though the library was cut down by the same data.

---

## The .qsr file

Parquet (Zstd), one row per precursor, read by `Osprey.IO/QuasarCandidates`:

| Column | |
|---|---|
| `pair` | 1-based pair number; a target and its decoy share it |
| `decoy` | |
| `entrapment` | true when every protein of the target starts with `ENTRAP_` (entrapment FASTAs) |
| `sequence` | residues |
| `mods`, `mod_sites` | alphabase names (`Phospho@S`) and 1-based sites, `;`-separated |
| `mod_masses` | the masses, `;`-separated |
| `charge` | |
| `proteins` | `;`-separated; a decoy's carry the `decoy_` prefix |
| `specificity` | full, c_term_only or n_term_only |
| `score_*` | open score columns (none yet; see "Open items") |

Footer keys: `quasar.format_version` (1), `quasar.decoy_prefix`, `quasar.entrapment_prefix`,
`quasar.sources` (the runs searched). Osprey refuses another format version.

**Why the decoys travel in the file.** Osprey's own decoy generator differs (it keeps only the
C-terminal residue and cycles on collisions with the library's targets), so it cannot regenerate
Quasar's decoys. Regenerating them would leave targets selected by the data and decoys not.

**Modifications Quasar can name**: carbamidomethyl, oxidation and phosphorylation, at whatever residue
the configuration puts them (`PeptideForm.TryGetAlphabaseMods`). A pair with any other modification is
left out and counted in the log, because the prediction could not name it either.

---

## In Osprey

`--precursors x.qsr` makes the library build two ordinary library-build tasks
(`Osprey/CandidateLibraryTask.cs`), so `--task`, `--task-files`, resume and the HPC split behave as for
a FASTA:

1. `PredictTrainingLibrary` (with `--training-input`): the non-entrapment candidates predicted with the
   pretrained models (or `--model`) into a paired library.
2. The training search of the training runs, then `TrainModel` (CarafeSharp fine-tuning).
3. `PredictLibrary`: every candidate predicted with the tuned models (or the pretrained ones without
   tuning) into the paired library the search uses.
4. The search of every run.

Each library phase writes the candidates it keeps as a precursor table (`out.predicted/<library>.tsv`),
predicts the table with CarafeSharp's `LibraryGenerator` (`PrecursorTablePath`, the same prediction
Skyline's Build Library runs) into `<library>.unpaired.blib`, reads it back and writes the paired
library, each target with the decoy the `.qsr` pairs it with (`QuasarCandidates.PairPredicted`).

The prediction leaves out the CCS (`PredictTableIonMobility = false`) unless `--ccs` asks for it or
the runs are timsTOF, where it is on by default. Skyline's table needs it; Osprey's search does not
read it yet, and it took a fifth of the prediction time (889 of 3,980 s for the
4.93M precursors of a phospho candidate file, on the CPU; re-timed without it, the tryptic q 0.9
arm below went from 2,192 to 1,735 s). The rest of the prediction takes as long
per precursor as a FASTA library's (MS2 0.52 ms, RT 0.07 ms). What remains is the rewrite from the unpaired prediction to the paired
library: 84-168 s for a tryptic candidate file, about 430 s for a phospho one.

---

## Measurements

All on the Astral HeLa runs 49, 55 and 60 (3 m/z DIA, 400-900), human FASTA, unless stated. The run
records are in pwiz-ai `todos/active/TODO-20261126_quasar.md`.

**Speed per Astral file** (16-20 threads): tryptic about 2.5 minutes (run 55: 1,040,778 pairs in
171 s, a 21.8 MB `.qsr`); semi-specific human 38-40 minutes; semi-specific human plus Arabidopsis
entrapment 88-97 minutes, peak memory 38-42 GB with the prefilter. The index is rebuilt for each
chunk of each file; building it once per chunk for all the runs of a set is an open item.

**Recall per file.** Of the peptides a three-run search finds in run 55 with a library made from all
three runs' candidates, run 55's own candidates hold 95.4% (tryptic) and 92.6% (semi-specific). The
misses (tryptic, 4,325 peptides):

| | Share | Charge 2/3/4+ | Median length | Median m/z | In the bottom area quartile |
|---|---|---|---|---|---|
| found | 95.4% | 73/26/2% | 12 | 623 | 24% |
| cut by the q filter | 2.7% | 21/68/11% | 18 | 712 | 67% |
| never produced by the index step | 1.9% | 91/9/0% | 9 | 528 | 42% |

Raising the cap on preliminary hits recovers the index misses; loosening the q recovers the cut ones
(run 55, tryptic; target rows of the `.qsr` and the share of the run's peptides held):

| q, hits per scan | Target rows | Held |
|---|---|---|
| 0.7, 128 (default) | 1.04M | 95.38% |
| 0.7, 256 | 1.07M | 95.14% |
| 0.7, 512 | 0.95M | 92.97% |
| 0.8, 128 | 1.31M | 96.68% |
| 0.9, 128 | 1.81M | 97.68% |
| 0.9, 512 | 2.17M | 99.46% |
| 1, 128 | 3.11M | 98.05% |
| 1, 512 | 4.15M | 99.91% |

A bigger cap at q 0.7 loses recall: the q is computed over every preliminary PSM, so more weak hits
raise the threshold. The three-run library had 1.59M pairs.

**Persistent peaks and the index gate.** Run 55, tryptic, q 0.9 with 512 hits; held is the share of
run 55's 116,723 precursors at 1% in the whole-FASTA Osprey search (below) that are among run 55's
target candidates; the cell also gives the candidate file's target precursors:

| Index, matches to score | 2 of 2 | 2 of 3 | 3 of 4 | 3 of 3 | 4 of 4 |
|---|---|---|---|---|---|
| y3+, at least 3 (default) | 97.6%, 1.28M | 97.7%, 1.29M | 97.2%, 1.26M | 95.9%, 1.19M | 89.9%, 0.98M |
| b3+ and y3+, at least 4 | 95.5%, 1.19M | 95.5%, 1.20M | 95.0%, 1.18M | 93.9%, 1.14M | 89.1%, 1.00M |
| y3+, at least 4 | 90.1%, 0.80M | 91.1%, 0.85M | 88.7%, 0.78M | 83.1%, 0.63M | 69.2%, 0.40M |

The defaults hold the most; 2 of 2 ties them with 1% fewer rows. Every stricter gate loses charge 3
first (94.6% held at the defaults, 89.7% with 4 b or y ions, 87.8% with 4 y ions). The b and y index
also takes 45 s in the index step against 30 s. The persistence filter itself costs 13-23 s (2 of 2
to 3 of 4) of a 70-110 s run.

**One file's candidates in Osprey.** A library from run 55 alone, searched in runs 49, 55 and 60:
tryptic 98,690 peptides against 103,516 with the three-run library (-4.7%); semi-specific 100,928
against 106,235 (-5.0%), with lower entrapment FDP in every specificity class. Tuning on run 55 from
the pretrained models gives the same result as the existing Astral-tuned model (98,690 vs 98,803
tryptic, 100,928 vs 100,008 semi), so the loss is the per-file recall above, not the model. Run 55
loses as much as the runs it did not select from.

**Entrapment** (human plus Arabidopsis, three-run semi-specific library, experiment level, 1%):
tryptic 0.71% combined FDP, N-terminus-only 1.86%, C-terminus-only 6.04% (5.4% with the
semi-specific entrapment-to-human ratio of 1.25). The C-terminus-only class is anti-conservative at
the experiment level; at 0.1% it is 1.04%.

**Quasar in front of Osprey, against the whole FASTA.** Runs 49, 55 and 60 searched with run 55's
candidates and with the FASTA, with the same settings (trypsin, 1 missed cleavage, length 7-35, charge
2-3, 400-900 m/z), the Astral-tuned model for every arm (no tuning in the run), CPU prediction, 20
threads. Detections are precursors and peptide sequences at 1% experiment-level precursor FDR.

| Arm | Target precursors searched | Precursors | Peptides | Quasar | Library prediction | Search |
|---|---|---|---|---|---|---|
| Tryptic, FASTA | 1,410,970 | 131,169 | 111,549 | | 1,926 s | 31.0 min |
| Tryptic, q 0.7, 128 hits | 719,977 | 119,072 | 104,663 (93.8%) | 132 s | 1,282 s | 24.2 min |
| Tryptic, q 0.9, 512 hits | 1,210,839 | 129,071 | 110,456 (99.0%) | 141 s | 1,735 s | 26.2 min |
| Phospho at most 1, FASTA | 4,165,448 | 126,768 | 107,107 | | 6,156 s | 66 min |
| Phospho at most 1, q 0.9, 512 hits | 2,282,526 | 122,106 | 105,041 (98.1%) | 203 s | 4,409 s | 37.2 min |

The q 0.9 tryptic arm was re-timed with the CCS left out (2,192 s with it; the same 110,456
peptides). The other candidate arms' prediction times still include the CCS, and all of them the
pairing rewrite (see "In Osprey"). For tryptic peptides, q 0.9 with 512 hits searches 86% of the
FASTA's precursors and saves 9% of the time from Quasar to results (3,446 against 3,786 s). The q 0.7 default
saves a fifth of the search time and a third of the prediction, and loses 6.2% of the peptides. Precursor by precursor (tryptic, q 0.7):

- 18,629 of the FASTA arm's detections were never candidates. 12,972 of them are 3+, which is 29% of
  the FASTA arm's 3+ detections, against 6.5% of its 2+. 7,221 are a peptide that was a candidate at
  another charge.
- 730 were candidates but not detected in the Quasar arm.
- 7,262 were detected in the Quasar arm only, from the smaller search's lower FDR threshold.

At q 0.9 with 512 hits these are 3,880, 2,932 and 4,714.

With phosphorylation (at most 1 site, q 0.9 with 512 hits) Quasar searches 55% of the FASTA's
precursors and the whole run takes 68% of the time (6,846 s against 10,120 s). It keeps 98.1% of the
peptides but 86% of the phosphorylated precursors (2,026 against 2,365): 8,641 of the FASTA arm's
detections were never candidates, 2,074 were candidates not detected, 6,053 were detected in the
Quasar arm only. The phosphopeptides are what the candidate filter loses most.

**Phosphorylation in unenriched tissue** (SEA-AD MTG pilot, 82 Astral runs; human, trypsin,
phospho on S, T and Y at most 1). Quasar searched the 5 GPF runs in 229 s and kept 1,857,437 target
precursors, of 4,828,889 in the whole FASTA. Osprey then predicted from them, tuned on the GPF runs
and searched every run. The comparison is Carafe and DIA-NN on the whole FASTA, run the lab's
standard way:

| | Quasar and Osprey | Carafe and DIA-NN |
|---|---|---|
| Library build | Quasar 229 s; prediction and tuning inside Osprey | msconvert 560 s, DIA-NN training search 3,604 s, Carafe 15,945 s |
| Search | 52,002 s, with the library prediction and tuning | 139,002 s, of which 6.6 h shared the machine with a Skyline import |
| Total | 14.5 h | 44.2 h |
| Precursors at 1% | 87,485 | 110,088 |
| Peptide sequences | 77,963 | 99,974 |
| Phospho precursors | 1,112 | 418 |
| Protein groups at 1% | 6,859 | 8,084 |

The counts are not defined identically: Osprey's are its experiment-level precursor FDR, DIA-NN's
its precursor matrix (1% precursor and protein-group q). DIA-NN finds 26% more precursors in this
cohort; the Quasar chain takes a third of the time and reports 2.7 times the phospho precursors.

**Search-space sizes** (human, trypsin, at most 1 missed cleavage, length 7-35; peptide forms, and those
in a 400-900 m/z precursor window; script ai/.tmp/sessions/20261129-rawport/space_size.py in pwiz-ai):

| Space | Forms | x tryptic | In 400-900 m/z |
|---|---|---|---|
| Tryptic | 1.34M | 1 | 1.08M |
| Semi-specific | 24.2M | 18 | 18.9M |
| Tryptic, phospho at most 1 | 4.83M | 3.6 | 3.33M |
| Tryptic, phospho at most 2 | 10.7M | 8 | 5.90M |
| Semi-specific, phospho at most 1 | 93.4M | 69 | 62.8M |
| Semi-specific, phospho at most 2 | 220M | 164 | 118M |

---

## Open items

- **A better filter than q over all preliminary PSMs**: a per-scan best-hit competition with a rank or
  score window, or a fixed budget per charge, so library size is controlled and does not shrink when
  the cap grows.
- **Score columns** in the `.qsr`: hyperscore and its gap to the next hit, matched fragments, longest
  b/y series, explained intensity, mean ppm error; the hyperscore q, so the library can be cut to any
  size later; and a per-run mass-error summary in the footer to start Osprey's calibration.
- **Run evidence** when merging runs (which runs, how often).
- **The defaults**: q 0.7 with 128 hits loses 6% of a tryptic search's peptides; q 0.9 with 512
  loses 1% but saves no time for tryptic searches. The choice should rest on the phospho and
  semi-specific comparisons with the whole FASTA.
- **Speed**: build each prefilter chunk's index once for all the runs of a set.
- **The paired library in one step**: have the prediction write the paired library, with the
  pairing, the decoy flags and proteins and the specificity, in place of reading back an unpaired
  one and rewriting it (84-430 s).
- **Modifications**: names beyond carbamidomethyl, oxidation and phospho; protein N-terminal
  modifications; Met excision in the digest.
- **Site localization** in Osprey, for modified peptides whose sites compete.
- **Other scores than hyperscore**: compare alternatives by the peptides they keep at the same
  library size and by their cost per scan. Hyperscore stays unless one keeps more at a similar speed.
- **Quasar inside Osprey**: if the filter proves useful, make it an Osprey stage before the library
  prediction, so one command runs from the FASTA to the results.

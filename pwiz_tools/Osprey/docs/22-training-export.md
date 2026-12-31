# 22. Training Export (C#)

> Pipeline stage: a product of Stage 6 (`PerFileRescoring`), written only under
> `--training-export`. No Rust counterpart: the product, its file and its schema are C#-only. This document is the contract a consumer reads - every
> column, blob, flag bit and footer key of `<stem>.training.parquet` is defined here, and
> `TrainingExportParquetTest` fails when the writer emits a column this document does not name.

The training export writes, for every run, the evidence a fragment-intensity or
retention-time model needs to train on Osprey's identifications: each confidently identified
target precursor, the observed intensities of its FULL b/y ladder (not just the library's
fragments), and per-ion interference evidence taken from Osprey's own final peak boundaries,
its own median-polish fit and its own view of which other identified precursors claim the same
peaks. Its first consumer is CarafeSharp, which then never has to read raw data: only Osprey
does.

Osprey decides nothing from this evidence. The consumer applies its own masking thresholds
(Carafe's correlation, skew and shared-peak rules, or new ones) to the columns below.

---

## Where it sits

| | |
|---|---|
| Written by | `PerFileRescoring` (`Osprey.Tasks/PerFileRescoreTask.cs`), through `Osprey.Tasks/TrainingExportWriter.cs`. A declared output of that task, not a stage: the pipeline stays four stages (P17 in [00](00-pipeline-architecture.md)) |
| Shape | per run, inside the fan-out: one run's artifacts at a time, and the spectra of the isolation windows in flight - one per worker thread, so up to `--threads` windows |
| Enabled | only with `--training-export` (or `--task TrainingExport`, the same request as a selector); never under `--task ModelDiagnostics`. On an HPC chain it is written by the `--task PerFileRescoring` nodes, and the `--task PerFileScoring` nodes need the flag too: it makes them write the reference XIC the export reads (a `PerFileRescoring` node given Stage 4 parquets without it stops with that message). The FDR `--task`s accept the flag, because a wrapper hands every node the same options, and ignore it, and the startup line says where the export is written |
| Reads | the run's `.scores-reconciled.parquet`, one q-value sidecar (below), `.calibration.json` and `.spectra.bin` (or, where the run has no cache, its data file); the run's data file for the instrument footer, when it is there; the library, and `<blib-stem>.1st-pass.retained_base_ids.bin` when it loads the library itself |
| Writes | `<stem>.training.parquet` per run, its validity stamp in its own footer (`osprey.validity`). Nothing else |

**Off means absent.** With the option off the export is not a declared output, so nothing is
written, stamped or logged, and every other artifact of the run is byte-identical to a run
without the feature. The option enters no other output's key.

**Why PerFileRescoring.** The export reads each run's calibrated spectra, reconciled boundaries
and run q-values, and `PerFileRescoring` is the task that streams exactly those for the run. An
export written there costs no second round of HPC nodes, no second staging and indexing of the
run's `.spectra.bin`, and no wait behind the final join; an appended stage cost all three (P17
lists why). It does decode each isolation window's spectra once more, one window per worker
thread, since the rescore's windows are released as it goes.

**Two routes, one file.** With the flag up front, each run's export is written as soon as that
run's reconciled parquet and per-run second pass have landed, while its spectra are in hand.
With the flag on an analysis that ran with it but is missing exports, `PerFileRescoring` takes
its export-only arm (`OnlyTrainingExportsOutstanding`): every other output of the task is
current, so it writes each missing export from the run's own artifacts and re-scores nothing. Every run the in-flight
route does not reach - one resumed as already re-scored, one with no re-scoring work - takes
the same from-disk route at the end of the task. Both routes read the reconciled parquet and
the q-value sidecar back from disk, so they write the same bytes. The one shortcut is the
library: when the process already holds it, the export uses it rather than loading the
derived `.blib` again. A load of its own retains fragments only for the base_ids in the retained
summary, as `--task SecondPassFDR` loads it: every row the export reads is a reconciled
survivor, so none loses its spectrum.

**What it checks before reading a run.** The reconciled parquet's footer, as
`--task SecondPassFDR` checks it (`ParquetScoreCache.ValidateScoresParquetGroup`): this build's
version, this search and library, and `osprey.reconciled`. A mismatch fails the run with the
file named. A file written by another build of Osprey is named as such. Adding the flag to an
analysis a different build ran does not reach that check by resume: every artifact's validity
stamp names the build that wrote it, and another build's artifacts are never current, so this
build re-runs the analysis rather than exporting from it. Add the flag with the build that ran
the analysis to export without re-running it.

**When one run's export fails.** The failure is recorded and the other runs still export. The
task then reports each failed run with its reason, sets exit code 1 and fails, so the analysis
stops before `SecondPassFDR` writes the blib. Every other output carries its stamp from the moment it lands, so a
re-run of the same command retries only the failed exports. An export that was asked for and
not written is a failed run, not a warning; a run that needs the blib regardless drops the flag.

**Added later, it re-scores.** The export reads each row's reference XIC from the reconciled
parquet, and nothing else does, so the scores parquets carry it only when the export is
requested: ~9% of a SEA-AD scoring parquet saved on every run that does not export (#5023).
The option therefore moves the `PerFileScoring` and `PerFileRescoring` keys, and adding
`--training-export` to a finished run's command line runs those two tasks again, writing the
reference XIC, while `FirstPassFDR` and `SecondPassFDR` report `skipping (outputs valid)`. Give
the flag up front when the export is wanted. Each run's export is byte-identical to the one
written with the flag up front either way, and the library is unchanged; a file reached without
the reference XIC is refused rather than exported (`ParquetScoreCache.LoadTrainingExportRows`,
`StreamReconciledScoresParquet`).

The key term works both ways: an analysis run with the export and then re-run in the same
directory without the flag also re-scores Stages 4 and 6, because its parquets are keyed on a
schema that run would not write. Keep the flag on the command line of a directory that was
exported, or remove the directory's parquets deliberately. Accepting a file that carries more
than the run needs would mean comparing keys by more than equality everywhere a stamp is
checked; for an opt-in product that has not been worth it.

---

## Command line

| Flag | Default | Meaning |
|---|---|---|
| `--training-export` | off | Write `<stem>.training.parquet` for every run |
| `--training-export-max-q <q>` | `--run-fdr` | Export targets whose run precursor q-value (see Which rows) is at most `q` |
| `--training-export-claimant-q <q>` | 0.01 | The run q-value at or below which another target counts as a CLAIMANT of shared peaks |
| `--training-export-xics` | off | Also write each precursor's full per-ion XIC matrix over its final peak |
| `--training-export-neutral-loss` | off | Also measure a phosphopeptide's H3PO4 loss ions (The neutral-loss slots) |
| `--task TrainingExport` | | The same request as `--training-export`, as a selector: the whole pipeline with the export on. It is not a stage, so on a finished analysis it writes only the missing exports |

The three settings are refused without the export (they would be silently inert), and a q
outside (0, 1] is refused.

---

## Which rows

One row per exported precursor per run, in ascending `entry_id` order:

- **Targets only.** Decoys are never exported.
- **Run q.** The precursor's run precursor q-value is at most `--training-export-max-q`. It is
  the **first-pass** run q from `<stem>.1st-pass.fdr_scores.bin` (`TrainingExportWriter.RunQPath`);
  the footer's `osprey.training_export.run_q_pass` records it as `1`. The first pass competes the
  whole run in one pool against every decoy - the undepleted, calibrated null a fine-tune should
  learn from. The second pass's run q is a different statistic: the first pass's, re-mapped for
  the peaks cross-run reconciliation moved, so it depends on the cohort the run was searched with
  (see [12-second-pass-fdr.md](12-second-pass-fdr.md)). Under the since-removed `protein-compact`
  second pass it was worse still: selecting on it left two of the
  three Stellar subset runs with no training rows at all (0 / 102 / 0 of 193 targets, against
  118 / 111 / 121 at 1% in the first pass), and the RT fine-tune with one test row. The export
  therefore reads a sidecar written before any re-scoring, so an export written while re-scoring
  and one written later from disk agree, and `SecondPassFDR`'s reported q-values are expected to
  differ from the ones the export selected by. A row whose apex reconciliation moved has no
  first-pass record at that apex; such rows are counted in a warning and cannot be selected.
- **No experiment-level values.** Experiment q-values and PEP exist only after `SecondPassFDR`,
  which runs after the export, and a per-run file is written once (P11). Join
  `<blib-stem>.2nd-pass.fdr_experiment.bin` by `entry_id` for them.
- **Not under transfer.** `OSPREY_PASS2_QVALUE=transfer` computes each run's q-values in
  `SecondPassFDR`, after the per-run export is written, so `--training-export` is refused at
  startup in that mode.
- **Entrapment is exported and marked.** `is_entrapment` / `peptide_kind` come from the
  library's protein accessions (`EntrapmentLibraryClassifier`: a `_p_target` accession is an
  entrapment peptide), so a consumer can exclude entrapment peptides from training while still
  using them to measure false discovery.
- **The final peak.** Apex scan, boundaries and features are the reconciled parquet's row - the
  Stage 6 answer.
- **Paired exactly, or refused.** A row joins its library entry by `entry_id`, and a row whose
  modified sequence or charge is not that entry's fails the run (the parquet was scored against
  another library). It joins its q-value record by (`entry_id`, apex RT), not `entry_id`
  alone: Stage 6 gap-fill can leave two rows of one `entry_id` in a run (one target scored in
  two overlapping windows, so two scans), and each takes its own peak's record. Every writer of
  a q-value sidecar records the row's own apex RT. Two records, or two rows, the key cannot
  separate fail the run rather than one silently replacing the other.

A run with nothing to export still gets a valid zero-row file with its footer (P13).

---

## File format

Apache Parquet, ZSTD, written through `SimpleFileSaver`
(`pwiz_tools/CarafeSharp/CarafeSharp.Contracts/TrainingExportParquet.cs`), in row groups of
20,000 rows. Scalar columns are plain parquet columns. Every per-ion array is a `byte[]` column
holding a **little-endian typed blob with no length prefix**, exactly the scores parquet's
convention (`ParquetBlobCodec`, beside it): the element count is `bytes / sizeof(element)`, and
an empty array is a NULL cell, never a zero-length blob.

The writer, the reader and the record (`TrainingRecord`, whose property names follow the
columns below) and the footer keys (`TrainingExportKeys`) are one assembly,
`CarafeSharp.Contracts`, that Osprey writes through and CarafeSharp reads through: a renamed
column or a format bump changes both tools or fails the build. The reader refuses a format
version it does not read, a missing column, and a row whose per-ion arrays hold neither
`4 * (L - 1)` nor `8 * (L - 1)` slots.

### Slot order

Every per-ion blob has `n_slots = 4 * (L - 1)` elements for a peptide of `L` residues, in
AlphaPeptDeep's order (`Osprey.Core/FragmentLadder.cs`):

```
slot = p * 4 + t      p = 0 .. L-2  (cleavage after residue p, 0-based)
t = 0  b ion, charge 1      position p holds b(p+1)
t = 1  b ion, charge 2
t = 2  y ion, charge 1      position p holds y(L-1-p)
t = 3  y ion, charge 2
```

So slot 0 is b1+, slot 2 is y(L-1)+, and the last slot is y1++. A slot is **applicable** when
its fragment charge is at most `min(precursor charge, 2)` and its m/z is defined (every residue
has a standard mass). A non-applicable slot is NaN in every float blob, 0 in every integer
blob, and has no flag bits.

m/z is `PeptideFragmentMass.CalculateFragmentMz` with the precursor's modifications - the same
residue masses and order of additions decoy generation and blib fragment typing use.
Modifications at one position add: an N-terminal modification and one of the first residue both
sit at position 0 (`(UniMod:1)M(UniMod:35)`), and every b ion carries both. `mod_positions` /
`mod_masses` list them separately. No fragment charge above 2 is on the ladder, and no neutral
loss but the one below.

### The neutral-loss slots

With `--training-export-neutral-loss`, a precursor carrying a phosphorylation is measured with
its H3PO4 loss ions too, in four more slots a position - AlphaPeptDeep's modloss columns, in
its order:

```
slot = p * 8 + t
t = 0 .. 3   the four above, unchanged
t = 4  b - H3PO4, charge 1
t = 5  b - H3PO4, charge 2
t = 6  y - H3PO4, charge 1
t = 7  y - H3PO4, charge 2
```

**The width is the record's, not the file's.** A peptide carrying no phosphorylation keeps
four slots in the same export, so only a phosphopeptide pays for the slots; read the width
back as `n_slots / (L - 1)` (`FragmentLadder.TypesPerPosition`), never from the option that
wrote the file.

A loss ion's m/z is its lossless ion less the H3PO4 of the **nearest phosphorylation at or
inside that end of the ion** - alphabase's `calc_modloss_mass` rule, so a prediction's columns
and these slots describe the same ion. A loss slot of an ion that reaches no phosphorylation
has no m/z and is not applicable, as a charge 2 slot of a 1+ precursor is. Only `Phospho@S`
and `Phospho@T` carry a loss: alphabase keeps none for `Phospho@Y`, and none for the other
modifications at its default importance level.

The loss slots change nothing about the four lossless ones. `TrainingEvidenceTest` pins every
lossless m/z, flag and apex intensity of a phosphopeptide equal between the two widths.

### Per-precursor columns

| Column | Type | Meaning |
|---|---|---|
| `entry_id` | uint32 | Osprey entry id (library precursor id; the high bit would mark a decoy) |
| `base_id` | uint32 | `entry_id & 0x7FFFFFFF` - shared by a target and its paired decoy |
| `is_decoy` | bool | Always false (decoys are not exported); kept so a consumer need not assume it |
| `is_entrapment` | bool | The library marks this peptide as entrapment (`_p_target` accession) |
| `peptide_kind` | string | `target` or `p_target` (FDRBench manifest spelling) |
| `sequence` | string | Stripped sequence |
| `modified_sequence` | string | The library's modified sequence |
| `mod_positions` | blob i32 | 0-based residue position of each modification |
| `mod_masses` | blob f64 | Mass delta of each modification, Da |
| `mod_unimod_ids` | blob i32 | UniMod id of each modification, -1 when the library did not give one |
| `charge` | uint8 | Precursor charge |
| `precursor_mz` | double | Library precursor m/z |
| `library_rt` | double | Library retention time (the library's own scale) |
| `protein_ids` | string, nullable | `;`-joined protein accessions as Osprey searched them - empty when the library lists none, NULL only when it has no list, as the scores parquet writes it |
| `file_name` | string | Run stem |
| `scan_number` | uint32 | 0-based spectrum index of the apex scan in the source file (not a vendor scan number) |
| `apex_rt` | double | Final apex retention time, minutes |
| `start_rt`, `end_rt` | double | Final peak boundaries, minutes (exact MS2 retention times of the first and last peak scan) |
| `n_peak_scans` | int32 | MS2 scans of this isolation window from `start_rt` to `end_rt` inclusive |
| `isolation_lower`, `isolation_upper` | double | Isolation window of the apex spectrum, m/z |
| `bounds_area` | double | Osprey's integrated area of the reference XIC over the peak |
| `coelution_sum` | double | Feature `fragment_coelution_sum` |
| `score` | double | SVM discriminant, from the q-value sidecar the export selected on (`run_q_pass`) |
| `run_precursor_q`, `run_peptide_q` | double | Run q-values, from the same sidecar |
| `apex_tic` | double | Sum of every peak intensity in the apex spectrum |
| `explained_intensity` | double | Feature `explained_intensity` |
| `n_slots` | int32 | `4 * (L - 1)`, or `8 * (L - 1)` with the neutral-loss slots |
| `n_ions_applicable` | int32 | Applicable slots |
| `n_ions_observed` | int32 | Applicable slots with a peak at the apex (`MATCHED_AT_APEX`) |
| `mp_fitted` | bool | Osprey's median polish produced a fit (false under 3 peak scans, as in the scorer) |
| `mp_converged`, `mp_iterations` | bool, int32 | The fit's convergence and iteration count |
| `mp_overall` | double | The fit's overall effect, ln intensity (NaN without a fit) |
| `mp_cosine` | double | Library cosine of the fit - Osprey's feature `median_polish_cosine`, recomputed |
| `mp_cosine_parity` | bool | `mp_cosine` equals the reconciled parquet's `median_polish_cosine` bit for bit |
| `mp_residual_mad` | double | Median absolute residual over the fit's finite cells, ln units (NaN without a fit) |
| `mp_n_core` | int32 | Fragments in the fit (the library's top 6 by relative intensity) |
| `mp_n_fragments_used` | int32 | Core fragments with at least one non-zero cell |
| `boundary_start_ratio_median` | double | Median over core ions of XIC(start scan) / XIC max |
| `boundary_end_ratio_median` | double | Median over core ions of XIC(end scan) / XIC max |
| `n_coeluting_claimants` | int32 | Claimants in this isolation window whose final `[start_rt, end_rt]` contains this apex |
| `n_same_apex_claimants` | int32 | Claimants whose apex is this same scan |

### Per-ion blobs (`n_slots` elements each)

| Column | Element | Meaning |
|---|---|---|
| `ion_mz` | f64 | Theoretical m/z of the slot (NaN when not applicable) |
| `ion_flags` | u8 | Bit set, below |
| `apex_intensity` | f32 | Intensity of the closest peak within the tolerance in the apex spectrum; 0 when none |
| `apex_mz_error` | f32 | Observed minus theoretical m/z of that peak, Th, after MS2 calibration; NaN when none |
| `library_rel_intensity` | f32 | The library's relative intensity for this ion; NaN when the library does not hold it |
| `n_finite_scans` | u16 | Peak scans with a non-zero intensity for this ion |
| `xic_start` | f32 | Intensity at the first peak scan (`start_rt`) - Carafe's skew rule input |
| `xic_end` | f32 | Intensity at the last peak scan (`end_rt`) |
| `xic_max` | f32 | Highest intensity over the peak scans |
| `corr_polish` | f32 | Pearson correlation of this ion's XIC with the fit's elution profile `exp(overall + col)` |
| `corr_reference` | f32 | Pearson correlation with the reconciled row's reference XIC (Osprey's most intense top-6 fragment), aligned by retention time |
| `polish_row_effect` | f32 | The ion's row effect projected on the fit, ln units |
| `polish_r2` | f32 | R^2 of the projected ion against the fit (sqrt-preprocessed, as `median_polish_min_fragment_r2`) |
| `polish_pos_resid_max` | f32 | Largest positive residual over the peak, ln units, floored at 0 |
| `polish_apex_residual` | f32 | Residual at the apex scan, ln units (NaN when the ion is 0 there) |
| `polish_outlier_z` | f32 | `polish_apex_residual / (1.4826 * mp_residual_mad)` - a robust z of the apex residual against the core's residual noise |
| `polish_apex_ratio` | f32 | Observed / fitted intensity at the apex (0 when unobserved there) |
| `polish_rel_intensity` | f32 | `exp(row_effect - max row_effect)` over the ladder - the fit's interference-resistant intensity, strongest ion = 1 |
| `shared_apex_n` | u8 | Claimants sharing this ion's apex peak (APEX scope), saturating at 255 |
| `shared_coelute_n` | u8 | Co-eluting claimants with an ion at this m/z (CO-ELUTION scope), saturating at 255 |
| `min_claimant_q` | f32 | Lowest run q among the claimants sharing this ion in either scope; NaN when none |

Every projection field is NaN without a fit, and NaN (with `polish_apex_ratio` 0) for an ion
never observed in the peak. `corr_polish` and `corr_reference` are NaN under three peak scans
and 0 when either series is constant.

### `ion_flags` bits

| Bit | Value | Name | Set when |
|---|---|---|---|
| 0 | 1 | `APPLICABLE` | The slot's charge is at most `min(precursor charge, 2)` and its m/z is defined |
| 1 | 2 | `IN_SCAN_RANGE` | `ion_mz` lies inside the m/z range this precursor's isolation window measured: the lowest to the highest peak m/z over that window's MS2 spectra in `.spectra.bin`, after calibration (`TrainingEvidenceWindow.ObservedMzRange`). Over a run's worth of spectra that is the scan range as the data shows it, a little inside the method's nominal limits; an ion outside it was not measured, so its absence is not a zero. A window with no peaks marks every applicable ion |
| 2 | 4 | `MATCHED_AT_APEX` | A peak was found within the tolerance in the apex spectrum |
| 3 | 8 | `CORE` | One of the library fragments Osprey's median polish was fit to |
| 4 | 16 | `LIBRARY_ANNOTATED` | The library states this ion's type for one of its fragments (b/y, ordinal, charge, no loss): a DIA-NN TSV library |
| 5 | 32 | `LIBRARY_MZ_MATCHED` | The library holds a fragment matched to this ion by m/z: every fragment of a .blib, which states no types, and any fragment a library leaves untyped |
| 6 | 64 | `BETTER_CLAIMANT_APEX` | An APEX-scope sharer has a lower run q (or an equal q and a higher score) |
| 7 | 128 | `BETTER_CLAIMANT_COELUTE` | A CO-ELUTION-scope sharer has a lower run q (or an equal q and a higher score) |

### Optional XIC matrix (`--training-export-xics`)

| Column | Element | Meaning |
|---|---|---|
| `xic_rts` | f64 | Retention time of each peak scan (`n_peak_scans`) |
| `xic_intensities` | f32 | Intensity of every slot at every peak scan, slot-major: `[slot * n_peak_scans + scan]`; NaN rows for non-applicable slots |

These let a consumer recompute any per-ion statistic with its own rule (Carafe smooths XICs
with a Savitzky-Golay filter; Osprey's XICs are unsmoothed - see Risks).

### Footer keys

| Key | Value |
|---|---|
| `osprey.training_export.format_version` | `4` (version 3 held only the four-slot ladder; version 1 carried experiment q-value and PEP columns; version 2 carried `ddc_neighbor_n` and the `osprey.ddc.*` keys) |
| `osprey.version`, `osprey.search_hash`, `osprey.library_hash` | As in the scores parquet |
| `osprey.file_name` | Run stem |
| `osprey.training_export.rows` | Rows written |
| `osprey.training_export.max_q`, `osprey.training_export.claimant_q` | The thresholds applied |
| `osprey.training_export.xics` | `true` / `false` |
| `osprey.training_export.slot_order` | The slot layout, in words |
| `osprey.training_export.run_q_pass` | `1`: the pass whose run q-values the rows were selected on, the first pass (see Which rows); `2` in exports written before that became the rule |
| `osprey.training_export.mp_cosine_parity` | `N/M`: rows whose `mp_cosine_parity` is true, of all rows. A row with no fit counts as a match (both cosines are the no-fit value) |
| `osprey.training_export.mp_cosine_parity_fitted` | `N/M`: the same over rows with a median-polish fit only - the count that tests the recomputation |
| `osprey.rt_min`, `osprey.rt_max` | First and last MS2 retention time of the run, minutes |
| `osprey.isolation_mz_min`, `osprey.isolation_mz_max` | Range of the run's isolation windows |
| `osprey.fragment_tolerance`, `osprey.fragment_tolerance_unit` | The MS2-calibrated tolerance every match above used (`ppm` or `Th`) |
| `osprey.ms2_calibration.calibrated`, `.mean`, `.sd`, `.unit` | The run's MS2 mass calibration |
| `osprey.ms2_scan_window` | `lower,upper`: the union of every isolation window's measured m/z range (`IN_SCAN_RANGE` uses each window's own), or empty when no window has peaks |
| `osprey.instrument_vendor`, `osprey.instrument_model` | From the run's data file (see Source metadata), or empty without it |
| `osprey.source_ms2_sampled` | MS2 spectra the three histograms below were counted over; `0` without the data file |
| `osprey.dissociation_methods`, `osprey.collision_energies` | JSON histograms (method or energy -> MS2 spectrum count) over the sampled spectra, or empty without the data file. The methods are pwiz's short names: `HCD` for beam-type CID, and `CID` for collision-induced dissociation, which on a Thermo instrument is resonance CID |
| `osprey.ms2_mass_analyzers` | JSON histogram (the mass analyzers of each sampled MS2 spectrum's scan configuration -> MS2 spectrum count), or empty without the data file. The key is pwiz's: the configuration's analyzers in component order, joined with `/`, such as a Stellar's `radial ejection linear ion trap` or an Astral's MS2 `quadrupole/asymmetric track lossless time-of-flight analyzer`. A Tribrid reads MS2 out in its Orbitrap or ion trap; a consumer such as CarafeSharp trains ion trap, Orbitrap and time-of-flight spectra as different analyzers |

Collision energy is exported as the file reports it, which differs by vendor (normalized for
Thermo, eV for Sciex, stepped HCD as several values), hence a histogram rather than a number.

---

## The evidence, and how each part is computed

All of it is `Osprey.Scoring/TrainingEvidence.cs`, per precursor, over one isolation window's
spectra as the scorer saw them: MS2-calibrated (`StreamingWindowSpectraProvider`) and sorted by
(retention time, scan). A precursor is placed in the window whose spectra hold its apex scan -
the window it was scored in.

**Tolerance.** One tolerance for every match: the MS2-calibrated fragment tolerance
(`MzCalibration.CalibratedTolerance`, 3 SD with a 0.05 Th / 1 ppm floor), the value the scorer
searched with. Peaks are matched to the CLOSEST m/z within it
(`TopFragmentExtractor.FindClosestPeakInWindow`), not the most intense.

**The peak** is every scan of the window from `start_rt` to `end_rt`; both are exact MS2
retention times, so the range is exact.

**Osprey's median polish, recomputed.** The core is the library's top six fragments by relative
intensity (`TopFragmentExtractor.ExtractFragmentXics` over the peak scans) and the fit is
`TukeyMedianPolish.Compute` with `TukeyMedianPolish.SCORING_MAX_ITERATIONS` and
`SCORING_TOLERANCE` (10, 0.01) - the inputs and the one definition of the arguments
`CoelutionScorer` uses. Its library cosine therefore reproduces the scored feature
`median_polish_cosine` bit for bit. That is the export's built-in consistency check: the task
logs `[TRAIN-EXPORT] <stem>: median polish cosine reproduced for N of M fitted precursors` per
run (the footer's `mp_cosine_parity_fitted`) and warns on any mismatch, and a mismatch
means the export is not looking at the peak Osprey scored. `TrainingEvidenceTest` checks the
parity against `CoelutionScorer` itself, scoring a synthetic window at fixed boundaries.

**Projection of every ladder ion.** For an ion with XIC `x[s]` over the peak and the fit's
`overall` and column effects `col[s]`:

```
row effect   r    = median over scans with x > 0 of  ln x[s] - overall - col[s]
residual     e[s] = ln x[s] - (overall + r + col[s])        (NaN where x = 0)
R^2          as TukeyMedianPolish.FragmentR2(overall, r, col, e)
pos max      max(0, max e)
apex         e[apex];  z = e[apex] / (1.4826 * mp_residual_mad);  ratio = x[apex] / exp(overall + r + col[apex])
relative     exp(r - max over the ladder of r)
```

For a core ion this reproduces its own row of the fit to within the fit's convergence
tolerance; for any other ion it asks how well the ion follows the elution profile the core
defined. The fit is robust (medians), so one interfered cell barely moves `r`, and that cell
shows as a large `e`, `z` and ratio.

**Correlations** are Pearson over the peak scans, of the raw linear intensities: against the fit's
profile (`corr_polish`) and against the reconciled row's reference XIC (`corr_reference`), the
latter aligned by exact retention time.

**Library mapping.** A library fragment annotated as b or y at charge 1 or 2 without a loss maps
to its slot directly (`FragmentLadder.SlotOf`); an unannotated one maps to the nearest applicable
slot within the tolerance. A .blib's fragments carry the types Osprey's typing gave them from m/z
at load ([13](13-blib-output-schema.md)), so they map to those slots, the ions the search
extracted them as, but are flagged `LIBRARY_MZ_MATCHED`: the type is Osprey's, not the library's.
The six core fragments carry `CORE` on their slots.

### Shared-peak evidence: two scopes

A **claimant** is another TARGET in the same run and isolation window with a run q (the pass
the rows were selected by) at most `--training-export-claimant-q`. The precursor itself, and other charge states of the
same modified sequence (which share every fragment by construction and do not compete), are
not claimants.

- **APEX scope - Carafe's semantics.** A claimant whose apex is this same scan and whose own
  ladder matched the very same peak of the apex spectrum this ion matched. Counted in
  `shared_apex_n`; `n_same_apex_claimants` counts such claimants per precursor.
- **CO-ELUTION scope - Osprey's semantics.** A claimant whose final `[start_rt, end_rt]`
  contains this precursor's apex and whose ladder has an applicable ion within the tolerance of
  this ion's m/z, whether or not a peak is there. Counted in `shared_coelute_n`;
  `n_coeluting_claimants` counts such claimants.

The `BETTER_CLAIMANT_*` bits say whether the ion's intensity is more likely the other
precursor's: some sharer in that scope has a lower run q (ties broken by the higher score).

---

## Source metadata

The instrument and fragmentation facts in the footer come from the run's data file, read only
when an export asks for them (`SpectrumFileReader.TryReadSourceMetadata`, into
`Osprey.IO/SourceRunMetadata.cs`): the instrument vendor and model, and the dissociation method,
collision energy and mass analyzers of the first 200 MS2 spectra
(`SourceRunMetadata.MAX_MS2_SPECTRA`) - enough to see every method, energy and analyzer of a DIA
cycle without reading the run. Nothing is cached and
nothing is read during the search, so a run whose `.spectra.bin` was built before the export
existed describes itself as well as a new one, and a search without the flag pays nothing.

Without the data file - an HPC node shipped only `.spectra.bin`, or a cohort whose sources were
deleted after staging - those keys are empty and the export warns, naming the file. Everything
else in the export comes from the spectra cache and is unaffected. The scan ranges are not
source metadata: they come from the spectra themselves (`IN_SCAN_RANGE` above).

---

## Resume and validity

Each run's parquet is a declared output of `PerFileRescoring` and its embedded stamp carries that task's
key plus the export's own terms (`PerFileRescoreTask.OutputValidityKey`):

| Term | Why |
|---|---|
| `trainexport=<format>;maxq=;claimq=;xics=` | The export's own format and settings |
| `recon=<identity>` | `<stem>.scores-reconciled.parquet`: the rows and their features |
| `runq=<pass>:<identity>` | The q-value sidecar the export selects on, and which pass it is (Which rows) |
| `calib=<identity>` | `<stem>.calibration.json`: the MS2 calibration the spectra and tolerance are corrected by |
| `spectra=<identity>` | `<stem>.spectra.bin` |

An identity is name, size and mtime (`SearchIdentity.FileIdentityTerm`), or `absent` for a
missing file. Only the q-value sidecar the export reads is in the key: when `SecondPassFDR`
writes `<stem>.2nd-pass.fdr_scores.bin` after the export (the no-model case above), that file is
not read, and a key that followed it would redo every export on the next resume.

None of these terms enters `PerFileRescoring`'s own key, which is what makes the flag free to
add later: every other output stays valid, and only the exports are outstanding. The key names
no cohort (P4) - no reconciliation hash beyond the one the task key already carries, no stem
list - so an HPC node handed any subset of runs computes the key a straight-through run does.

A rewritten input redoes that run's export and no other, and never re-scores. Resume is per run:
a run whose parquet carries a current stamp is skipped, a stale one is simply overwritten when its
run is recomputed, and each run's parquet carries its stamp from the commit that writes it, so a
killed export loses only the run in flight.

The stamp is provenance, not content: the reproducibility tests that compare two exports hash
each file with the stamp bytes blanked, because the key names its inputs' file identities
(name + size + mtime), which differ between two directories that wrote identical inputs at
different times.

### HPC relay

The export is written on the `PerFileRescoring` node, from files that node already has for the
rescore (Boundary 2 -> 3 in [00](00-pipeline-architecture.md)); it adds nothing to that relay
list. It writes `<stem>.training.parquet` beside the node's other outputs, and no task reads
it. Two notes:

- **The data file is optional.** Without it the instrument footer keys are empty and the node
  warns. Do not ship the mzML only for the footer; the relay rule against data files on a
  fan-out node still holds.
- **Relay with mtimes preserved** (`cp -p`, robocopy `/COPY:DAT`), as the library already
  requires: the keys follow each input's name, size and mtime, so a copy that stamps a new mtime
  redoes every export it touches.

---

## Risks for a consumer

- **Unit-resolution matches are permissive.** With a ~0.35 Th tolerance, about half of the
  ladder ions a peptide does not produce still find a peak at the apex. Use `corr_polish`,
  `polish_r2`, `n_finite_scans` and the library flags, not `MATCHED_AT_APEX` alone.
- **Osprey's XICs are unsmoothed and closest-peak.** Carafe takes the most intense peak within
  the tolerance and smooths with Savitzky-Golay, so its 0.8 correlation threshold may need
  retuning on these values; the XIC matrix allows recomputing with Carafe's own rule.
- **`polish_rel_intensity` is normalized to the ladder's largest row effect**, which can belong
  to an interfered ion. Renormalize over the ions you keep.
- **`polish_outlier_z` runs large.** Its scale is the core fit's median absolute residual, and
  the polish's own medians set many residuals to exactly zero, so a noise-level residual on a
  clean peak already reads as a z of 2 to 5 (core ions on the Stellar smoke run: 1st-99th
  percentile -5.4 to 4.1, against more than 100 for a six-fold spike in the unit test).
  Calibrate a threshold on the core ions' own distribution rather than reading it as a normal
  z.
- **Collision energy units are the vendor's.**

# 02. Training data and fragment masking

How CarafeSharp turns an Osprey search into MS2 and RT training rows, and how that compares
with Carafe. Code: `CarafeSharp.Training/OspreyMaskingPolicy.cs`, `OspreyTrainingSet.cs`,
`OspreyModificationMapper.cs`, `TrainingExportLocator.cs`, and `CarafeSharp/ModelTrainer.cs`.
Input: Osprey's `<stem>.training.parquet`, written by `osprey --training-export`; its schema is
in `pwiz_tools/Osprey/docs/22-training-export.md`.

Carafe reads the raw data itself. It matches fragments in the apex spectrum, extracts and smooths
XICs, refines the peak boundaries, and decides which ions to trust. CarafeSharp reads no spectra.
Osprey exports its evidence for every ladder ion, and CarafeSharp applies Carafe's rules to that
evidence.

---

## The fragment grid ("slots")

AlphaPeptDeep predicts, and trains on, a grid of `L - 1` cleavage positions by 4 ion types for a
peptide of length `L`. The types are b 1+, b 2+, y 1+ and y 2+. Position `p` holds `b(p+1)` and
`y(L-1-p)`, and a slot is `p * 4 + t`. Carafe's `fragment_intensity_df.tsv` and
`fragment_intensity_valid.tsv` hold one row per position with those four columns. Osprey's
per-ion blobs use the same order.

Each slot of a training spectrum has one of three states:

- **Matched and valid.** It trains on the observed intensity, relative to the top ion.
- **Unmatched and valid.** It trains toward 0; the model learns that the ion is absent.
- **Masked.** It is left out of the loss (valid count > 0).

---

## Carafe's rules

Carafe applies these in `AIGear.get_ms2_matches_diann`, which is its path for `-se Osprey` with
DIA data (maccoss/carafe origin/main 251ad30). The settings shown are those of the Osprey
workflow: `-cor 0.8 -n_ion_min 2 -c_ion_min 2 -lf_frag_n_min 2 -nf 4 -min_n 4 -valid -nm`.

### Per slot

The final value is a sum of increments. A slot is valid only when the sum is 0.

| Rule | Carafe | Slots |
|---|---|---|
| Shared peak | `ion_matrix = count - 1` from `scan2mz2count`, keyed by (apex scan, observed peak m/z). Every b/y match of every PSM whose apex is that scan counts, including two ions of the **same** PSM on one peak. | matched |
| Correlation | Pearson correlation of the 3-point-smoothed XIC with the "best ion" (weighted by apex intensity, skewed XICs excluded), over the refined boundaries. Masked below `-cor` (a value equal to the threshold passes). A PSM with fewer than 4 XICs or 3 scans fails for every ion. | matched |
| Boundary skew | With `M = max apex`, `Lmed = 1.5 * median(x[start])` and `Rmed = 1.5 * median(x[end])`, set `f = 0.10` when the ion's apex is at least `0.5 * M`, else `0.25`. The ion is skewed on a side when it is above both `Lmed` (or `Rmed`) and `f * apex` there. Skew on both sides masks it. | matched |
| m/z range | A theoretical m/z outside the MS2 scan window resets the slot to **valid, 0**; it is not masked. | any |
| Fragment charge | A charge 2 slot of a 1+ precursor has no m/z (alphabase writes 0) and stays **valid, 0**, in the loss and the metrics. | any |
| Intense low ordinal | b ions up to `-n_ion_min` and y ions up to `-c_ion_min` with intensity >= 0.5 x the top ion are masked unless correlation > 0.9 and skew <= 1. | matched |
| Ordinal floor | Ordinal below `-lf_frag_n_min` (b1 and y1, both charges) is always masked. | any |

Nothing else masks an unmatched slot. On the June Stellar data, the 31% of unmatched slots that
are masked are exactly the b1 and y1 slots, 4 per PSM.

### Per PSM, in order

1. Some ion of ordinal 2 or more is matched, and at least `-nf` ions are matched in total.
2. At least `-min_n` slots have an intensity and are valid.
3. With `-valid`, the top ion is valid. The top ion is the most intense matched ion of ordinal
   2 or more.

Intensities are divided by the top ion's intensity.

### RT rows

Carafe takes every loaded PSM, before the MS2 gates, and collapses them to one row per peptide
form, keeping the one with the minimum q-value. It sets `rt_norm = apex_rt / rt_max`, where
`rt_max` is the last MS2 retention time + 0.1 min. With several runs it is one normalizer for
all of them, the largest run's, or `-rt_max` when that is larger.

### Collision energy and instrument

Carafe trains each run at the collision energy its spectra record, else `-nce`, else 27. The
instrument is `-ms_instrument` when given, else Carafe's name for the run's instrument model
(`DIAMeta.get_ms_instrument`: Orbitrap Exploris 480 is Exploris, Q Exactive HF is QEHF,
TripleTOF 6600 is SciexTOF, and so on), else Eclipse. An unrecognized model, such as the
Stellar, trains as Eclipse, which peptdeep groups with the Stellar's Lumos family anyway.

---

## CarafeSharp on Osprey's evidence

`OspreyMaskingPolicy` applies the same rules in the same order. It reads this evidence:

| Carafe | Osprey evidence |
|---|---|
| Match within 0.4 Da, most accurate peak | `MATCHED_AT_APEX`, the closest peak within Osprey's MS2-calibrated tolerance (0.35 Th on Stellar) |
| Shared peak, other PSMs | `shared_apex_n > 0`: other targets at run q <= 0.01 whose apex is this scan and whose ladder matched this peak |
| Shared peak, same PSM | Two matched slots with the same observed m/z (`ion_mz + apex_mz_error`) |
| Correlation to the best ion | `corr_polish`: Pearson correlation with the median polish's elution profile, over Osprey's final peak |
| Skew inputs | `xic_start`, `xic_end` and `apex_intensity`, with Carafe's formula |
| Scan window | `IN_SCAN_RANGE`: the m/z range the precursor's isolation window measured, lowest to highest calibrated peak (format 2; format 1 used the declared window from `.run-info.json`) |
| `rt_max`, NCE, instrument, isolation range | Footer: `osprey.rt_max` + 0.1, the dominant `osprey.collision_energies`, `osprey.instrument_model` (its PSI-MS name), `osprey.isolation_mz_min/max` |
| No m/z for a slot | A slot without the `APPLICABLE` flag: a charge 2 slot of a 1+ precursor whose charge 1 slot is applicable stays valid; any other (a non-standard residue) is masked (`not_applicable`) |

The training set (`OspreyTrainingSet`) keeps targets at run precursor q <= `-fdr` and leaves out
entrapment peptides. It keeps one spectrum per precursor, from the run where the precursor
scored best, and one RT row per peptide form, the one with the lowest q.

### Known differences

- **Peak matching.** Osprey takes the closest peak within its calibrated tolerance; Carafe takes
  the closest within 0.4 Da.
  - **The principle.** CarafeSharp predicts the intensity the instrument will measure and Osprey
    will extract, because Osprey is what reads the library. So it trains on what Osprey extracted
    within its calibrated tolerance, whatever the instrument did to the peak (merged 2+ isotopes
    or centroiding at high m/z on a Stellar).
  - **Missing ions.** An ion with no peak inside that window trains as low or zero: it is not an
    m/z Osprey will use.
  - **Interference.** Only interference is masked, by the shared-peak and co-elution checks.
  - **Carafe's wider window** adds interference, and peaks Osprey never uses. 4% of Carafe's valid
    matches lie 0.31-0.39 Th off, outside Osprey's calibrated window (-0.399 to +0.303 Th on
    Stellar), and Carafe's correlation rule usually masks them.
  - **An A/B search (2026-09-28)** masked those edge ions the Carafe way. It changed the library but
    not the IDs: more weak fragments per precursor (+27% 2+ fragments on Stellar; 14.84 against
    13.78 on Astral). Experiment-level precursors at 1% FDR, A minus B, with 95% intervals over
    fine-tune seeds:
    - Stellar, 3 seeds each: -0.18% [-1.22%, +0.87%].
    - Astral, 2 and 3 seeds: -0.39% [-3.05%, +2.26%].

    Entrapment FDP stayed at 0.41-0.68% in every arm.
- **XICs.** Osprey's XICs are unsmoothed and closest-peak, over Osprey's own boundaries. Carafe
  smooths with 3 points over boundaries it refines itself. Carafe's smoothing lifts the
  correlation of weak ions, so where Carafe keeps an ion that CarafeSharp masks, the ion is
  usually weak (median 0.09 of the top ion).
- **The correlation reference.** It is the median polish's profile rather than Carafe's weighted
  best ion. On the June data, `corr_polish` agrees better than Osprey's reference XIC
  (`corr_reference`): 85.0% of slots against 83.5%.
- **Claimants.** They are confident targets only (run q <= 0.01). Carafe counts every PSM in the
  blib, which is the same set when Osprey writes only passing targets.

### Agreement with Carafe (June Stellar, file _21)

This compares Osprey re-run on the same search as Carafe's June fine-tune (Carafe's generic
library, `--decoys-in-library`, unit resolution) with Carafe's own `fragment_intensity_valid.tsv`:

| Measure | Value |
|---|---|
| Carafe's 14,806 training spectra present in the export | 14,146 |
| ...on the same apex scan | 97% |
| Slot agreement (valid vs masked) over those spectra | 85.0% |
| Spectra kept: CarafeSharp / Carafe / both | 15,345 / 14,806 / 12,404 |
| Correlation threshold 0.75 / 0.8 / 0.85 | 85.1% / 85.0% / 84.5% |
| Skew rule off | 85.1%, with 17,128 spectra kept |

Carafe's thresholds are therefore the defaults. `OspreyMaskingParityTest` checks that agreement
stays at or above 83%. It reads the export and Carafe reference packages (see 04-testing.md) or
`CARAFESHARP_OSPREY_TRAINING_EXPORT` and `CARAFESHARP_CARAFE_FINETUNED`.

On the format 2 export Osprey #4708 wrote from the same run's .raw (the published
`carafesharp-export-v1`), agreement is 85.0% over the 14,109 spectra both have, with 12,378
spectra kept by both.

### Modified peptides

A modified precursor trains like any other. Osprey's modifications map to alphabase names by
UniMod id or mass (Phospho on S, T and Y becomes `Phospho@S/T/Y`), and the models featurize them
by element composition (`TestPhosphoTrainingRows`). That is Carafe's `-mode general`, the default.
`-mode phosphorylation` differs in three ways:

- **The models.** peptdeep's phospho mode loads `phospho/rt_phos.pth` for RT and `generic/ccs.pth`
  for CCS, and CarafeSharp does the same. There is no phospho MS2 checkpoint: the pinned archive
  holds none, and `load_installed_models("phospho")` takes `generic/ms2.pth`, whose
  `ms2.pth.param.yaml` records `mask_modloss: false` and whose 21 `modloss_nn.*` tensors are
  trained. The phospho MS2 model IS the generic one, with its neutral-loss branch unmasked.
  (peptdeep's newer `load_phos_models()` wants an `ms2_phos.pth` the v1 archive does not have.)
- **The fragments.** The neutral-loss (H3PO4) channels are predicted instead of masked to zero, so
  the library carries loss ions: eight fragment m/z columns rather than four, written as
  `FragmentLossType` `H3PO4` in a TSV and a `-H3PO4` annotation suffix in a .blib. Only Phospho@S
  and Phospho@T carry a loss at alphabase's default importance level; Phospho@Y and Oxidation@M
  do not, and a peptide without one predicts the same library in either mode. That last point is
  measured, not assumed: against a Carafe 3 phospho run, all four loss columns of all 2,293
  non-phosphopeptide precursors matched Carafe exactly - 61,404 values, difference zero. See
  "Phosphorylation mode against a Carafe phospho run" in `04-testing.md`.
- **The filters.** Carafe drops phosphopeptides whose site localization probability is below
  `-ptm_site_prob` (0.75) or whose site q-value is above `-ptm_site_qvalue` (0.01), read from
  DIA-NN's PTM columns. Not ported: it needs site localization scores Osprey does not export yet.
  CarafeSharp no longer ignores them silently - a command line carrying either warns that every
  identified phosphopeptide is used instead. The gap is why the parity comparison in `04-testing.md`
  fine-tunes on Carafe's own training tables rather than on an Osprey search: Carafe applied these
  filters, so a model trained from CarafeSharp's own search would be a model of a different set of
  phosphopeptides, and a library difference could not be attributed to anything.

**pyro-Glu (Carafe ids 27 and 28)** is predicted and trained here, where Carafe 2.2.0 fails on it.
Carafe accepts `-varMod 28`, then passes `Gln->pyro-Glu@Q` to its Python step, a name alphabase does
not have (it raises KeyError); the same holds for `Glu->pyro-Glu@E`. CarafeSharp uses alphabase's names,
`Gln->pyro-Glu@Q^Any_N-term` and `Glu->pyro-Glu@E^Any_N-term`, on a peptide that starts with the
residue:
- its precursor and fragment m/z match Carafe's to the bit, and its predictions match Carafe's own
  Python given those names (`TestPyroGlu`, `TestPyroGluPrediction`);
- a .blib writes it on residue 1 (`Q[-17.02654910101]PEPTIDEK`), as Skyline does. Carafe's TSV
  notations have no place for it, so a TSV library with pyro-Glu is refused;
- a training export's pyro-Glu on the first residue maps to the same name.

---

## Options beyond Carafe

These are `OspreyMaskingSettings` fields. None of them is on the command line yet.

| Setting | Default | Effect |
|---|---|---|
| `OutOfRange` | `train_as_absent` (Carafe) | `masked` leaves ions outside the scan window out of the loss instead of training them as absent |
| `Correlation` | `polish` | `reference` uses Osprey's reference XIC |
| `MaskSharedCoelution` | off | Also masks ions a co-eluting confident precursor could explain (`shared_coelute_n`) |
| `SharedOnlyWhenBetterClaimant` | off | Masks a shared ion only when the other precursor is the better identification |
| `MaxPolishOutlierZ` | off | Masks an apex outlier against the median polish; calibrate it on core ions first (see 22-training-export.md) |
| `IntensitySource` | `apex` (Carafe) | `polish` trains on the polish's row effects |

# 06. Quasar Search

> Pipeline stage: Stage 5 (search). Spec: [Stage 5](00-spec.md#stage-5-quasar-search),
> [5a](00-spec.md#5a-what-to-port), [5b](00-spec.md#5b-search-settings-version-1-defaults).
> Status: the port is in the Quasar solution (`Quasar.Search`) and tested; running it on Quasar's
> output, with the precursor tiers, is Harness, to port.

Quasar Search, part of Quasar, was called SageSharp until 2026-11-28: so much of its scoring and
implementation has changed since the port that the Sage name no longer fits. It began as a C# port of
the core of [Sage](https://github.com/lazear/sage) (Michael Lazear, MIT):
FASTA digestion, modifications, the fragment index, the preliminary and full scoring, wide-window
and chimeric search, and reversed decoys. It produces the same peptides and PSM features as Rust
Sage, bit for bit, on the same input. What it leaves out is Sage's rescoring and FDR (its LDA,
retention-time model, q-values and PEP): Quasar hands the PSM features to Osprey's Percolator
instead ([09](09-percolator.md)). Being in process, Quasar Search can later search pseudo-spectra while
Quasar is still clustering ([01](01-architecture.md#the-one-binary-target)).

---

## Inputs and outputs

| | What | Where |
|---|---|---|
| Reads | A Sage JSON configuration (search keys only), the FASTA, the pseudo-spectrum mzML files | `SearchSettings`, `SageJson`, `Fasta`; the mzML reader is `Quasar.Test/SageMzml.cs` (pwiz-sharp `MSData`) |
| Holds | The `IndexedDatabase` (peptides and the fragment index), the processed spectra, the PSMs (`Feature`) | `Database.cs`, `Spectrum.cs`, `Scoring.cs` |
| Produces | Per spectrum, the top `report_psms` PSMs with Sage's features | `Scorer` |
| Writes | Nothing in production; the harness turns PSMs into Percolator entries in memory ([09](09-percolator.md)) | |

---

## The port

Ported from the maccoss fork of Sage at f55630c (about 5,400 lines; the MIT notice is kept in each
file and in `THIRD-PARTY-NOTICES.txt`):

| Sage module | Quasar Search file |
|---|---|
| mass, isotopes | `Mass.cs`, `Isotopes.cs` |
| fasta, enzyme | `Fasta.cs`, `Enzyme.cs` |
| modification, peptide | `Modification.cs`, `Peptide.cs` |
| ion_series, heap | `IonSeries.cs`, `Heap.cs` |
| spectrum | `Spectrum.cs` |
| database (fragment index) | `Database.cs`, `FragmentGenerator.cs`, `BinarySearch.cs`, `ParallelSort.cs` |
| scoring | `Scoring.cs` |
| sage-cli input (search keys) | `SearchSettings.cs`, `SageJson.cs` |
| Rust number formatting for golden comparisons | `RustFormat.cs` |

**Not ported, by design:** cloud I/O, LFQ and TMT quantification, Sage's LDA, retention-time
prediction, q-values, PEP and protein grouping (Sage's PEP code is already in Osprey's
`PepEstimator`). **Not ported yet:** Sage's low-memory prefilter loop.

**Deviations:** score ties break in a deterministic order (Rust Sage's sort is unstable, see
Validation), and spectra are read through pwiz-sharp.

**Additions:** an m/z (Th) fragment tolerance for unit-resolution data ([below](#unit-resolution)).

## The database and the fragment index

`DatabaseParameters.Build` (`Database.cs`), as Sage builds it:

1. **Digest** every FASTA protein (`Enzyme`): cleavage residues, a restriction residue, the
   C-terminal flag, missed cleavages, length and mass limits, and semi-enzymatic or non-specific
   digestion. Peptides are deduplicated across proteins, keeping every protein they occur in.
2. **Modify**: static modifications, then every combination of variable modifications up to
   `max_variable_mods` per peptide.
3. **Decoys** (`generate_decoys`): one reversed decoy per target form (`Peptide.Reverse`: the
   residues between the first and last are reversed, modifications move with their residues,
   terminal modifications stay). Reversal is its own inverse and keeps the mass.
4. **Sort** peptides by mass.
5. **Fragment index**: every peptide's b and y fragments from `min_ion_index` on, grouped in buckets
   of `bucket_size` consecutive peptides (rounded up to a power of 2), each bucket sorted by fragment
   m/z, with each bucket's lowest m/z kept for the binary search. A query finds the buckets whose
   fragments can match a peak, then the fragments within tolerance whose peptide's mass is in the
   precursor window.

## Scoring

`Scorer.Score` (`Scoring.cs`), per spectrum and thread-safe:

1. **Process the spectrum** (`SpectrumProcessor`): keep the `max_peaks` most intense peaks;
   deisotoping off (Quasar's anchors are already deconvoluted).
2. **Preliminary search**: for each peak, the fragment index returns the candidates matching it
   within the fragment tolerance and the precursor window; candidates are counted by matched peaks
   (`ScoredCandidates` is how many had at least one).
3. **Full scoring** of the best candidates: matched b and y peaks, the hyperscore (`SageHyperScore`,
   X!Tandem's ln((sum b + 1)(sum y + 1)) + ln(nb!) + ln(ny!); `OpenMSHyperScore` available), the
   Poisson log-probability of matching that many peaks by chance, the longest b and y runs, the
   matched intensity fraction, and the precursor and fragment mass errors. PSMs with fewer than
   `min_matched_peaks` matched peaks are not reported.
4. **Chimeric search** (`chimera`): report the best match, remove the peaks it matched, search again,
   up to `report_psms` PSMs per spectrum. `DeltaNext` and `DeltaBest` are hyperscore differences to
   the next and the best PSM.

### Wide-window search

With `wide_window`, the precursor tolerance is the spectrum's isolation window instead of
`precursor_tol`: for each precursor charge from `precursor_charge` low to high, the precursor mass is
the selected m/z times the charge and the tolerance is the isolation window times the charge
(plus and minus 2.4 Da when the spectrum has none). This is how every spectrum of
`<stem>.quasar.mzML` is searched through its first precursor, the isolation window. The harness reads
the precursor candidates (listed in the one-file `<stem>.quasar.mzML`, Quasar's default since
2026-11-29, or with `--precursor-copies on` in `<stem>.quasar.precursors.mzML`) only as a table for the
tiered variant's support ([05](05-boundaries-areas-and-pseudo-spectra.md#precursor-candidates)); it
does not use the candidates' narrow PSMs.

### Every precursor in one pass

**Added 2026-11-29 (not in Sage).** Sage searches only a spectrum's first precursor. With
`all_precursors` (`Scorer.AllPrecursors`) every precursor is searched, each as a copy of the
spectrum with that precursor alone would be: one with a known charge (and
`override_precursor_charge` off) at that charge only, within `candidate_precursor_tol`
(`precursor_tol` when not given) and never as a wide window; any other (the isolation window of
Quasar's one-file output) as Sage searches the first precursor, wide with `wide_window`. The peaks
are processed once; each precursor's preliminary hits are found, trimmed and ranked on their own,
so `Rank`, `DeltaNext`, `DeltaBest`, `ScoredCandidates`, `Poisson`, `ExpMass` and the precursor
errors are those of that precursor's search, and a candidate (peptide, charge, isotope error) that
several precursors match is fully scored once and shared (in chimeric mode, on the whole spectrum
only). Each PSM carries `Feature.PrecursorIndex`; `Precursor.Tier` holds Quasar's tier as read.

Quasar writes the one-file mzML by default (`--precursor-copies off`, since 2026-11-29), so its output
is searched with a configuration that sets `all_precursors`: the harness uses
`C:\temp\quasar-runs\multiprec\tryptic-wide-psms10-peaks500-allprec.json` with its `bin-multiprec`
build and the mzML itself as `--candidates`. `--precursor-copies on` restores the two files for a
search without it.

| Check | Result | Test |
|---|---|---|
| Union of the copies | on the 14 pseudo-spectra with the window plus 3 to 6 candidates each, the one-pass PSMs equal the window's wide search followed by each candidate copy's narrow search, every feature (all `Feature` properties but the PSM id) and in order, for chimeric, standard and all-candidate scoring and both prefilters; the window alone equals the search without the switch | `QuasarSearchScorerTest.TestAllPrecursorsIsTheUnionOfCopies` |
| Single precursor | every golden, reference and port test unchanged | `QuasarSearch*Test` |
| Run 55, pseudo-spectra without groups (2026-11-29) | one pass over the one-file mzML (150,263 spectra, 134,898 candidates): 425,999 PSMs, the two-file searches' 366,467 (window, wide) + 59,532 (copies, narrow); all 425,999 the same precursor, rank, peptide, charge and label, 424,992 the same in every feature; the other 1,007 are tier 2 candidates' and differ only in matched intensity %, because the one-file spectrum keeps the unfragmented precursor member that a tier 2 copy leaves out of its peaks | `C:\temp\quasar-runs\multiprec\compare-base-dumps.txt` |
| Run 55, post-fit groups apex (2026-11-29) | 298,101 spectra, 525,529 candidates: one pass 3,089,505 PSMs against 1,627,823 + 1,461,699 = 3,089,522; every window and tier 1 PSM identical in every feature (3,064,256 rows); all differences are tier 2 candidates' (25,249 against 25,266 rows, 62 and 79 of them other PSMs: in group spectra the missing member changes the chimeric search) | `C:\temp\quasar-runs\multiprec\compare-nb1-dumps.txt` |

The cost, on a machine shared with other searches (so wall times are rough): pseudo-spectra without groups,
one pass 13.8 s reading and 21.6 s searching (5.9 GB peak) against 9.6 + 7.1 s and 18.1 + 3.3 s
(6.1 GB); post-fit groups, 34.7 s and 225.6 s (9.6 GB peak) against 30.5 + 49.8 s and 155.3 +
47.1 s (14.7 GB). The one-file mzML is 823 MB against 658 + 706 MB, and 2,570 MB against 1,924 +
4,732 MB (`C:\temp\quasar-runs\multiprec\dump-*\run.log`). The harness's tiered variant searches the
window only, so with `all_precursors` it keeps precursor 0's PSMs: on the pseudo-spectra without groups its
tables (tiered, +rt, +rt+osprey) are then identical, row and feature, to the two-file run's, and so
are the peptides at 1%: without groups 32,223 / 38,659 / 39,613 in both; post-fit groups
37,527 / 43,953 / 45,863 in both (`C:\temp\quasar-runs\multiprec\compare-base-entries-full.txt`,
`compare-nb1-entries.txt`, `search-base-*\run.log`, `search-nb1-onefile\run.log` against
`C:\temp\quasar-runs\postgroup\nb1\search.log`). Back to back on the pseudo-spectra without groups the whole
harness run took 9.3 min one-file against 9.2 min two-file (peak working set 21.0 and 21.2 GB). The narrow PSMs it drops are 59,532,
25,159 of them a (peptide, charge) the window's PSMs of the spectrum lack (15,914 at rank 1): what a
variant that uses them could add.

Merging the precursors' preliminary hits into one list before the trim (one entry per candidate,
its best preliminary score) was not done: it changes which candidates survive the trim and every
rank-dependent feature, so the PSMs would no longer be the copies' union, and the tiered features
could not be built to match the two-file search.

### PSM features

`Feature` carries Sage's PSM features without the FDR, RT and protein-group fields: rank, label
(target 1, decoy -1), experimental and calculated mass, charge, retention time, precursor error in
ppm (isotope error removed), isotope error, the intensity-weighted mean fragment ppm error,
hyperscore, `DeltaNext`, `DeltaBest`, matched peaks, longest b and y and the longest y as a
percentage, missed cleavages, matched intensity percentage, scored candidates, Poisson, and the
matched fragments when annotated. With an m/z tolerance, `FragmentMzError` and `PrecursorMzError`
(in Th) replace the ppm errors. How these become Percolator features is in [09](09-percolator.md#features).

## Search settings used for the results

The run-55 and three-run results used a tryptic configuration (`tryptic-wide-psms10-peaks500.json`):

| Setting | Value |
|---|---|
| Enzyme | cleave after K and R, not before P; 2 missed cleavages; length 7 to 50; peptide mass 500 to 5,000 |
| Ions | b and y from ion index 2; fragment charge at most 1 (`max_fragment_charge`) |
| Modifications | static carbamidomethyl C (+57.021464); variable oxidized M (+15.9949), at most 2 per peptide |
| Decoys | generated, reversed (`rev_`) |
| Precursor | wide window; charges 2 to 4; isotope errors 0 |
| Fragment tolerance | plus or minus 10 ppm |
| Spectra | deisotoping off; at least 6 peaks; the 500 most intense kept; at least 4 matched peaks |
| PSMs | chimeric, 10 per spectrum (`report_psms`) |

The semi-tryptic configuration (`semi-mc1-len30-wide-psms10-peaks500.json`) has 1 missed cleavage and
length 7 to 30: with the tryptic limits, Rust Sage's semi-tryptic index passed 38 GB before writing
its first log line (2026-11-27).

Settings tried on window 81 (2026-11-26; baseline 392 peptides with 10 PSMs and 500 peaks):
`report_psms` 2 to 10 and `max_peaks` 150 to 500 add about 10% peptides, because pseudo-spectra are
chimeric (identified peptides explain a median 18% of a spectrum's intensity, up to 5 identifications
per spectrum); `max_fragment_charge` 2 gave 308; `min_matched_peaks` 3 gave 355.

## Memory

**Status: in the Quasar solution (3d57e53bb2, 6263fcb003, 2026-11-28).** The first port's database
build peaked at about twice Rust's memory. The changes, all output-identical:

- two-pass, bucketed fragment generation (no second fragment array);
- a collection that returns memory to the OS before the fragment array is allocated;
- a record-based digest (allocation 7.0 GB to 3.3 GB; it also removed `Enum.CompareTo` boxing);
- one shared modification array per length for unmodified peptides (46% of tryptic peptides share
  one; 168 to 147 bytes per tryptic peptide);
- an in-place parallel quicksort and packed-key primitive sorts (fragment index CPU 123 s to 67 s);
- the search locality fix of 6263fcb003 (the first commit allocated residues apart from peptides and
  searched 2 to 3% slower).

Fragments are 8 bytes each, as in Rust; the full semi-tryptic database is 12.44 GiB of fragments and
about 8.0 GiB of peptides.

| Search (run 55) | Before | After | Rust Sage |
|---|---|---|---|
| Tryptic database build peak | 6.6-7.0 GB | 3.04 GB | 3.37 GB |
| Tryptic whole run, spectra read first | - | 3.97 GB | 4.04-4.05 GB |
| Full semi-tryptic build peak / whole run | 52.9 GB (whole) | 20.87 / 23.75 GB | 24.4-24.8 GB (whole) |
| Harness, three runs, after the database build (human, 8 threads) | 7.67 GB private | 3.40 GB | |

Results: `C:\temp\quasar-runs\sagesharp-mem` (`summary.tsv`); the three-run figures from
`C:\temp\quasar-runs\recon\full-dev6-t8\human`.

## Unit resolution

**Status: the m/z tolerance is in Quasar Search; unit-resolution scoring is Planned.** Unit-resolution
errors do not scale with m/z, so tolerances are in Th. `"fragment_tol": {"mz": [lo, hi]}` compares
fragments as m/z at the fragment's charge (peak charge times searched charge), not as neutral masses:
Sage's Da tolerance compares neutral masses, which halves the window in m/z for a 2+ fragment. The
fragment-index query widens its neutral-mass window by that charge, full scoring uses
`SpectrumProcessor.SelectMostIntensePeakMz` (identical to Da for singly charged peaks), and the PSM
reports `fragment_mz_error` and `precursor_mz_error` in place of the ppm errors. An `"mz"` precursor
tolerance is rejected.

**Planned** (spec [Unit resolution data](00-spec.md#unit-resolution-data-stellar)): match candidates
within 0.5 Th and rank and score them by XCorr on Comet's unit bins, 1.0005079 Th wide with offset
0.4 (Osprey's `BinConfig` and `SpectralScorer`), with Osprey's other spectrum scores as features.
Rust Sage on Stellar run 21's pseudo-spectra (r11, 2026-11-27): with the Astral settings its LDA
failed (0 at 1%; 468,500 target against 450,752 decoy PSMs); the best of a sweep, 10 PSMs and 50
peaks, gave 4,281 peptides, 4,183 of them Osprey's (11.1% of Osprey's 37,661 in the run). Sage was
not designed for unit resolution.

---

## Validation

| Check | Result | Source |
|---|---|---|
| Sage's own Rust tests | 77 Rust `#[test]`s ported as 10 MSTest methods | `QuasarSearchPortTest` |
| Golden values from the Rust CLI (`--annotate-matches`) | 5 cases (Sage's test spectrum and Quasar pseudo-spectra), exact float equality on every feature and matched fragment | `QuasarSearchGoldenTest` |
| References and settings | | `QuasarSearchReferenceTest`, `QuasarSearchDatabaseReferenceTest`, `QuasarSearchDatabaseBuildTest`, `QuasarSearchScorerTest`, `QuasarSearchSettingsTest`, `QuasarSearchMzToleranceTest` |
| Coverage (dotCover, 2026-11-27) | 99.6% of Quasar Search | session coverage files |
| End to end, Astral window 81 pseudo-spectra, tryptic (2026-11-27) | 3,895 PSMs (752 spectra) in both; all 23 shared columns identical on every row; database 7,019,460 peptides and 257,936,496 fragments in both; build 11.2 s against Rust's 6.7 s, search 408 ms against 410 ms | `C:\temp\quasar-runs\sagesharp-e2e` |
| Full run 55, tryptic, after the memory work | equal to Rust on all 21 columns for all 391,904 PSMs; byte-identical before and after | `C:\temp\quasar-runs\sagesharp-mem` |
| Full run 55, semi-tryptic | equal to Rust on all 584,731 PSMs except 246 `semi_enzymatic` values, Rust's unstable-sort tie-break | `C:\temp\quasar-runs\sagesharp-mem` |
| Bugs the tests found (2026-11-27) | OpenMS hyperscore `log1p` precision; `IterChunks(0)` looped forever; `RustFormat` wrote `+NaN` | the Quasar Search tests |
| Run 55 in the harness (16 threads) | database 12.9 s, file read 4.5 s, search 20.3 s for 150,878 pseudo-spectra and 601,239 PSMs | `C:\temp\quasar-runs\sagesharp-percolator\r55` |

The spec asked for golden-value tests on the building blocks and an end-to-end comparison reported
but not gated; the end-to-end comparisons are identical, so Quasar Search can stand in for Rust Sage in
every Phase 1 comparison.

## Known limitations and open items

1. Quasar.exe does not call Quasar Search; the harness runs it in process. Port it with the streaming
   queue of the one-binary target.
2. The mzML reader lives in `Quasar.Test/SageMzml.cs`; move it to `Quasar.IO`. The harness's reader
   allocates 2.9 GB for 0.13 GB of spectra, the remaining gap to Sage's memory order.
3. Several selected ions per spectrum have not been tried; each candidate is a separate spectrum.
4. Sage's low-memory prefilter loop is not ported; the semi-tryptic and non-specific space with PTMs
   is limited by memory (23.75 GB for the semi-tryptic search above).
5. Not built: PTM site localization (site isoforms, localization probability, false localization
   rate), unit-resolution XCorr scoring, a full peptide-list golden test.

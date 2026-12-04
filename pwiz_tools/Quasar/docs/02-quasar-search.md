# 02. Quasar Search

> Used by: the candidate search ([01](01-candidate-search.md)), which builds Quasar Search's database
> and fragment index over the FASTA digest and scores every raw MS2 scan with it.

Quasar Search is a C# port of the core of [Sage](https://github.com/lazear/sage) (Michael Lazear,
MIT): FASTA digestion, modifications, the fragment index, the preliminary and full scoring,
wide-window and chimeric search, and reversed decoys. It produces the same peptides and PSM features
as Rust Sage, bit for bit, on the same input. What it leaves out is Sage's rescoring and FDR (its
LDA, retention-time model, q-values and PEP): Quasar needs only the hyperscore, for its candidate
filter, and Osprey does the scoring and FDR.

The validation below used deconvoluted pseudo-spectra from an Astral HeLa run; a slice of them is the
test data in `Quasar.Test/TestData/QuasarSearch`.

---

## Inputs and outputs

| | What | Where |
|---|---|---|
| Reads | A Sage JSON configuration (search keys only), the FASTA, the spectra (raw scans in production; mzML in the tests) | `SearchSettings`, `SageJson`, `Fasta`; the mzML reader is `Quasar.Test/SageMzml.cs` (pwiz-sharp `MSData`) |
| Holds | The `IndexedDatabase` (peptides and the fragment index), the processed spectra, the PSMs (`Feature`) | `Database.cs`, `Spectrum.cs`, `Scoring.cs` |
| Produces | Per spectrum, the top `report_psms` PSMs with Sage's features | `Scorer` |
| Writes | Nothing: the candidate search keeps each scan's PSMs passing the hyperscore filter | |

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

1. **Process the spectrum** (`SpectrumProcessor`): keep the `max_peaks` most intense peaks, and
   deisotope when `deisotope` is set (the candidate search always deisotopes its raw scans).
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
(plus and minus 2.4 Da when the spectrum has none). This is how the candidate search scores raw DIA
scans: each scan's isolation window is its precursor.

### Every precursor in one pass

**Not in Sage.** Sage searches only a spectrum's first precursor. With
`all_precursors` (`Scorer.AllPrecursors`) every precursor is searched, each as a copy of the
spectrum with that precursor alone would be: one with a known charge (and
`override_precursor_charge` off) at that charge only, within `candidate_precursor_tol`
(`precursor_tol` when not given) and never as a wide window; any other (an isolation window) as Sage
searches the first precursor, wide with `wide_window`. The peaks are processed once; each
precursor's preliminary hits are found, trimmed and ranked on their own, so `Rank`, `DeltaNext`,
`DeltaBest`, `ScoredCandidates`, `Poisson`, `ExpMass` and the precursor errors are those of that
precursor's search, and a candidate (peptide, charge, isotope error) that several precursors match
is fully scored once and shared (in chimeric mode, on the whole spectrum only). Each PSM carries
`Feature.PrecursorIndex`. The candidate search does not set `all_precursors`: a raw DIA scan has one
precursor, its isolation window.

| Check | Result | Test |
|---|---|---|
| Union of the copies | on the 14 pseudo-spectra with the window plus 3 to 6 candidates each, the one-pass PSMs equal the window's wide search followed by each candidate copy's narrow search, every feature (all `Feature` properties but the PSM id) and in order, for chimeric, standard and all-candidate scoring and both prefilters; the window alone equals the search without the switch | `QuasarSearchScorerTest.TestAllPrecursorsIsTheUnionOfCopies` |
| Single precursor | every golden, reference and port test unchanged | `QuasarSearch*Test` |

### PSM features

`Feature` carries Sage's PSM features without the FDR, RT and protein-group fields: rank, label
(target 1, decoy -1), experimental and calculated mass, charge, retention time, precursor error in
ppm (isotope error removed), isotope error, the intensity-weighted mean fragment ppm error,
hyperscore, `DeltaNext`, `DeltaBest`, matched peaks, longest b and y and the longest y as a
percentage, missed cleavages, matched intensity percentage, scored candidates, Poisson, and the
matched fragments when annotated. With an m/z tolerance, `FragmentMzError` and `PrecursorMzError`
(in Th) replace the ppm errors. The candidate search uses only the hyperscore.

## Search settings used for the validation

The comparisons with Rust Sage used a tryptic configuration (`tryptic-wide-psms10-peaks500.json`):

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
its first log line.

The settings Quasar's candidate search uses are in [01](01-candidate-search.md).

## Memory

The database build uses about the same memory as Rust Sage's. A straight port peaked at about twice
Rust's memory; these changes, all output-identical, closed the gap:

- two-pass, bucketed fragment generation (no second fragment array);
- a collection that returns memory to the OS before the fragment array is allocated;
- a record-based digest (allocation 7.0 GB to 3.3 GB; it also removed `Enum.CompareTo` boxing);
- one shared modification array per length for unmodified peptides (46% of tryptic peptides share
  one; 168 to 147 bytes per tryptic peptide);
- an in-place parallel quicksort and packed-key primitive sorts (fragment index CPU 123 s to 67 s);
- residues allocated with their peptides, for search locality (allocated apart, the search was 2 to
  3% slower).

Fragments are 8 bytes each, as in Rust; the full semi-tryptic database is 12.44 GiB of fragments and
about 8.0 GiB of peptides.

| Search (Astral run 55) | Straight port | Now | Rust Sage |
|---|---|---|---|
| Tryptic database build peak | 6.6-7.0 GB | 3.04 GB | 3.37 GB |
| Tryptic whole run, spectra read first | - | 3.97 GB | 4.04-4.05 GB |
| Full semi-tryptic build peak / whole run | 52.9 GB (whole) | 20.87 / 23.75 GB | 24.4-24.8 GB (whole) |

Results: `C:\temp\quasar-runs\sagesharp-mem` (`summary.tsv`).

## Unit resolution

**Status: the m/z tolerance is in Quasar Search; unit-resolution scoring is planned.** Unit-resolution
errors do not scale with m/z, so tolerances are in Th. `"fragment_tol": {"mz": [lo, hi]}` compares
fragments as m/z at the fragment's charge (peak charge times searched charge), not as neutral masses:
Sage's Da tolerance compares neutral masses, which halves the window in m/z for a 2+ fragment. The
fragment-index query widens its neutral-mass window by that charge, full scoring uses
`SpectrumProcessor.SelectMostIntensePeakMz` (identical to Da for singly charged peaks), and the PSM
reports `fragment_mz_error` and `precursor_mz_error` in place of the ppm errors. An `"mz"` precursor
tolerance is rejected.

**Planned:** match candidates within 0.5 Th and rank and score them by XCorr on Comet's unit bins,
1.0005079 Th wide with offset 0.4 (Osprey's `BinConfig` and `SpectralScorer`). The hyperscore was not
designed for unit resolution.

---

## Validation

| Check | Result | Source |
|---|---|---|
| Sage's own Rust tests | 77 Rust `#[test]`s ported as 10 MSTest methods | `QuasarSearchPortTest` |
| Golden values from the Rust CLI (`--annotate-matches`) | 5 cases (Sage's test spectrum and Quasar pseudo-spectra), exact float equality on every feature and matched fragment | `QuasarSearchGoldenTest` |
| References and settings | | `QuasarSearchReferenceTest`, `QuasarSearchDatabaseReferenceTest`, `QuasarSearchDatabaseBuildTest`, `QuasarSearchScorerTest`, `QuasarSearchSettingsTest`, `QuasarSearchMzToleranceTest` |
| Coverage (dotCover) | 99.6% of Quasar Search | |
| End to end, Astral window 81 pseudo-spectra, tryptic | 3,895 PSMs (752 spectra) in both; all 23 shared columns identical on every row; database 7,019,460 peptides and 257,936,496 fragments in both; build 11.2 s against Rust's 6.7 s, search 408 ms against 410 ms | `C:\temp\quasar-runs\sagesharp-e2e` |
| Full run 55, tryptic | equal to Rust on all 21 columns for all 391,904 PSMs | `C:\temp\quasar-runs\sagesharp-mem` |
| Full run 55, semi-tryptic | equal to Rust on all 584,731 PSMs except 246 `semi_enzymatic` values, Rust's unstable-sort tie-break | `C:\temp\quasar-runs\sagesharp-mem` |

The end-to-end comparisons are reported, not gated by a test; the golden-value tests gate the
building blocks.

## Known limitations and open items

1. The mzML reader used by the tests and the Rust comparisons lives in `Quasar.Test/SageMzml.cs`;
   Quasar itself reads runs through `Quasar.IO`.
2. Sage's low-memory prefilter loop is not ported into Quasar Search. The candidate search bounds
   memory its own way, building and searching the database in chunks of proteins
   ([01](01-candidate-search.md)).
3. Not built: PTM site localization (site isoforms, localization probability, false localization
   rate), unit-resolution XCorr scoring, a full peptide-list golden test.

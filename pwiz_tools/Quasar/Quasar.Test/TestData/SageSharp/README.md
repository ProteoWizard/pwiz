# Rust Sage reference output

Expected results for `SageSharpGoldenTest.TestSageGoldenSearches`, made once with Rust Sage's CLI
(the maccoss fork of https://github.com/lazear/sage at commit f55630c, version 0.15.0-beta.2,
`target/release/sage.exe`). The tests never run Sage.

## Inputs

- `LQSRPAAPPAPGPGQLTLR.mzML`, `Q99536.fasta`, `sage-test.json`: Sage's own test data
  (`tests/` in the Sage repository; MIT License, Copyright (c) 2022 Michael Lazear). One spectrum
  with a charge-3 selected ion; the configuration deisotopes and tries isotope errors -1 to 3.
- `quasar-slice.mzML`: 14 pseudo-spectra of a Quasar run (Astral HeLa, isolation window 81,
  `head3.quasar.mzML`), copied verbatim and re-indexed: the 4 best target PSMs of a full Sage
  search, 4 mid-range ones, the 2 best decoys, the 2 worst PSMs and 2 charge-4 PSMs. They carry an
  isolation window and no selected ion, so the precursor m/z is the window target.
- `quasar-slice.fasta`: the 100 proteins (UniProt human, January 2025) that any PSM of those
  spectra, at any rank, came from. `nonspecific.fasta`: the 12 proteins of the three best PSMs.
- `tryptic-wide.json`: the configuration of the full Quasar search (tryptic, 2 missed cleavages,
  7 to 50 residues, carbamidomethyl C, oxidized M, wide window, chimeric, 10 PSMs per spectrum,
  500 peaks). `semi-wide.json`: semi-tryptic, 1 missed cleavage, up to 30 residues.
  `nonspecific-wide.json`: non-specific, 7 to 25 residues, not chimeric, 5 PSMs, fragment charges
  up to the precursor charge. `tryptic-narrow-iso.json`: not wide window (charges 2 to 4 with a
  1.6 Da tolerance), isotope errors -1 to 3, and variable pyro-Glu (^Q) and protein N-terminal
  acetyl. The FASTA is given on the command line, not in the configuration.

## Runs

    sage.exe <case>.json -f <fasta> -o <dir> --annotate-matches --disable-telemetry-i-dont-want-to-improve-sage <mzML>

for the cases sage-test, tryptic-wide, semi-wide, tryptic-narrow-iso and nonspecific-wide.

## Files

- `<case>.golden.tsv`: a first line `# peptides=N fragments=M` with the database size Sage logged,
  then Sage's `results.sage.tsv` columns up to the features (no q-values), one row per PSM, sorted
  by spectrum id and rank. Sage writes shortest round-trip numbers, so parsing them gives Sage's
  exact f32 and f64 values, and the test compares them exactly.
- `<case>.fragments.tsv`: Sage's `matched_fragments.sage.tsv`, keyed by spectrum id and rank
  instead of Sage's run-dependent psm_id, in Sage's order within each PSM.

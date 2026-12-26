# Rust Sage reference output

Expected results for `QuasarSearchGoldenTest.TestSageGoldenSearches`, made once with Rust Sage's CLI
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
- `openms-override.json` (Sage's test spectrum): the OpenMS hyperscore, every charge 2 to 4 tried
  over the spectrum's known 3+, isotope errors -1 to 1, a 600 Da precursor tolerance (so many
  candidates and tied scores), fragments up to 2+, ion types a, b, c, x, y, z and z_radical,
  named modifications, max_combinations, 8 PSMs and at least 2 matched peaks.
- `da-chimera.json`: a 0.02 Da fragment tolerance, no deisotoping and 1+ fragments, so the test
  also runs it as the same m/z (Th) tolerance and expects Sage's PSMs; 1 variable modification
  of M (named) or the peptide C-terminus, at least 6 matched peaks, 3 chimeric PSMs.
- `prefilter.json` and `prefilter-low-memory.json`: Sage's database prefilter on chunks of 30 and
  25 proteins, without and with its low-memory mode.
- `defaults.json`: only what Sage requires, for its defaults.

## Runs

    sage.exe <case>.json -f <fasta> -o <dir> --annotate-matches --disable-telemetry-i-dont-want-to-improve-sage <mzML>

for the cases sage-test, tryptic-wide, semi-wide, tryptic-narrow-iso, nonspecific-wide,
openms-override, da-chimera, prefilter and prefilter-low-memory, and for defaults on Sage's test
spectrum and FASTA.

## Files

- `<case>.golden.tsv`: a first line `# peptides=N fragments=M` with the database size Sage logged,
  then Sage's `results.sage.tsv` columns up to the features (no q-values), one row per PSM, sorted
  by spectrum id and rank. Sage writes shortest round-trip numbers, so parsing them gives Sage's
  exact f32 and f64 values, and the test compares them exactly.
- `<case>.fragments.tsv`: Sage's `matched_fragments.sage.tsv`, keyed by spectrum id and rank
  instead of Sage's run-dependent psm_id, in Sage's order within each PSM.
- For the prefilter cases the first line also has `prefiltered=a,b,...`: the peptides Sage logged
  keeping from each FASTA chunk ("found N pre-filtered peptides for fasta chunk i").
- `resolved-settings.json`: the `results.json` Sage wrote for each case (the resolved settings),
  without the keys Quasar Search does not read and with `database.fasta` set to `none`.

## Values from sage-core

`sageref.rs` is a small Rust program built against Sage's library crate (`sage-core` at the same
commit, `crates/sage`, with `serde_json`); it prints what the Quasar Search reference tests compare
with. Most of its sections print text that the tests hold as literals (number formatting,
tolerances, masses, FASTA parsing, specificities, digests); three write files here:

- `hyperscore.tsv` (`sageref hyperscore`): both hyperscore flavors for 15 edge cases and 1000
  seeded random inputs, as bit patterns, with Rust's f32 `ln_1p` and the f64 `ln_1p` rounded to
  f32. Rust's f32 `ln_1p` is the C runtime's `log1pf` (the Windows UCRT here), which is not
  always correctly rounded, so for the OpenMS hyperscore the file also has the score with the
  f64 form, which Quasar Search computes.
- `pagesearch.tsv` (`sageref pagesearch Q99536.fasta`): a database of Sage's test protein with 16
  fragments per bucket, queried at its middle peptide's mass with five precursor and fragment
  tolerances; for each fragment mass the candidate range and every fragment found.
- `terminal-mods.peptides.tsv` (`sageref database`): every peptide of a small database built
  with two configurations of terminal modifications (with and without a residue, static and
  variable), in Sage's order.

# 01. Decoy Generation (C#)

> Pipeline stage: Stage 1 (Library preparation). C# port of Rust docs/01-decoy-generation.md. Corresponds to Rust osprey decoy generation (`osprey-scoring` `DecoyGenerator`, `osprey-core` library-decoy marking/pairing, `osprey-io` pairing manifest).

Osprey builds a target/decoy library for FDR control using the target-decoy
competition approach. Decoys are either **generated** by Osprey from the target
library (enzyme-aware sequence reversal with a cycling fallback; `--decoy-method swap`
first exchanges the 2nd and penultimate residues) or **supplied**
by the input library (DIA-NN / EncyclopeDIA / Carafe output) and marked + paired
in a post-load step. This stage runs inside `PerFileScoringTask` immediately
after the library is loaded and before any scoring.

> Code references below name a **file and symbol**, never a line number. Line numbers
> in this document were wrong within one PR of being written, and a confidently wrong
> pointer costs more than no pointer at all.

The relevant C# types:

- `Osprey.Scoring/DecoyGenerator.cs` — `DecoyGenerator`, `Enzyme` enum, reversal /
  cycling / fragment recalculation.
- `Osprey.Core/LibraryEntry.cs` — `LibraryEntry`, `DECOY_ID_BIT`,
  `LooksLikeLibraryDecoy`.
- `Osprey.IO/LibraryDecoyMarker.cs` — `ApplyLibraryDecoyMarking` (prefix / column marking).
- `Osprey.Core/LibraryDecoyPairing.cs` — `PairLibraryDecoysByComposition` (composition fallback).
- `Osprey.IO/DecoyPairingManifest.cs` — FDRBench manifest pairing + protein-ID substitution.
- `Osprey.IO/LibraryLoader.cs` — marking + pairing, INSIDE the load (issue #4650).
- `Osprey.Tasks/PerFileScoringTask.cs` — the dispatch that ties it all together.

## Dispatch: generate vs. mark-and-pair

`PerFileScoringTask.LoadLibraryAndBuildDecoys` (`Osprey.Tasks/PerFileScoringTask.cs`)
chooses one of three paths after `LibraryLoader.Load`:

```
librarySuppliesDecoys = config.LibrarySuppliesDecoys   // DecoysInLibrary || DecoyMethod == FromLibrary
```

1. **`--task SecondPassFDR` (`config.ExpectReconciledInput`)** — decoys are not
   rebuilt; the reconciled Parquet already carries both target and decoy FDR rows.
   `decoys = new List<LibraryEntry>()` (`PerFileScoringTask.cs`). Skipping the
   rebuild saves ~45s on Astral 1-file.
2. **Generated decoys (default)** — `!librarySuppliesDecoys`:
   `DecoyGenerator.GenerateAllWithCollisionDetection(...)` is called and the target
   list is replaced with the collision-filtered `validTargets`
   (`PerFileScoringTask.cs`).
3. **Library-supplied decoys** — nothing to dispatch: marking and pairing already ran
   INSIDE `LibraryLoader.Load`, ahead of the derived library's write (issue #4650), so the
   library arrives finished and the target count below already reflects marking. A pairing
   failure surfaces as the loader's `out error`, which the caller reports with
   `ExitCode = 1` exactly as it did when it owned the work.

`DecoyMethod.FromLibrary` is treated as a synonym for `DecoysInLibrary = true`
(`OspreyConfig.LibrarySuppliesDecoys`, the rule's one definition, which the load, scoring
and the argument checks all read); it historically fell through to
Reverse generation, which was a bug.

Generated and supplied decoys are concatenated onto the (valid) targets into
`fullLibrary` (`PerFileScoringTask.cs`), then indexed by `Id` into
`libraryById` (`PerFileScoringTask.cs`).

## Generated decoys

### Residue swap (`--decoy-method swap`)

`config.DecoyMethod` (`--decoy-method`, default `swap` for generated decoys) selects the
first construction tried. Under `Swap`,
`DecoyGenerator.Candidates` (`Osprey.Scoring/DecoyGenerator.cs`) first yields the target with one pair of residues exchanged, the pairs taken in the order
of `SwapPositions`: (1, n-2), (2, n-2), (1, n-3), (2, n-3), 0-based, so the 2nd and
penultimate residues first. Both termini stay in place, the composition and so the
precursor m/z are the target's, and modifications move with their residues.
`SwapSequence` returns no candidate for a pair of identical residues or of I and L, whose
exchange would change no ion. `ACDEFGHK` becomes `AHDEFGCK`.

These are the positions DIA-NN changes, but DIA-NN mutates the two residues rather than
exchanging them. A mutation changes the precursor m/z; measured on SEA-AD (82 files,
generated decoys, protein boost off), mutated decoys read 3.57% entrapment FDP at q 1%,
reversed 2.34% and swapped 1.38%, with 2.5% more precursors at a measured FDP of 1% than
reversed. With Carafe-predicted spectra, swapped and reversed
decoys measured the same (0.86% and 0.85%), with 0.4% more detections for swap.

**Why swap is the default for generated decoys, and reverse for predicted ones.** A
generated decoy keeps its target's fragment intensities and only moves the fragment m/z, so
its spectrum is realistic only as far as the decoy still resembles the target. Comparing a
target's intensities, ion for ion, with Carafe's own prediction for its decoy sequence
(SEA-AD library, about 77,000 precursor pairs): a swap leaves 83% of residues in place and
a median cosine of 0.94 (10th percentile 0.55); a reversal leaves 18% and a median of 0.45
(10th percentile 0.03). A reversed generated decoy is therefore an easier competitor than a
real false match, and the reported q is optimistic. On 8 SEA-AD files (protein boost off)
that is 2.19% entrapment FDP at q 1% reversed against 1.46% swapped with Arabidopsis
entrapment, and 1.93% against 1.23% with shuffled entrapment; swap keeps 2.1% more
precursors at a measured FDP of 1% under both, and about half the entrapment protein
groups at protein q 1%. The same reasoning says a predicted decoy has nothing for a swap
to fix: with library decoys predicted by Carafe, reversed and swapped read 1.17% and 1.03%
(Arabidopsis) and 0.84% and 0.85% (shuffled), and swap passed 1.3 to 3.2% fewer protein
groups with the same entrapment. So a `--fasta` library build reverses its decoys unless
`--decoy-method swap` is given (`OspreyConfig.LibraryBuildDecoyMethod`).

An inward swap leaves 6 of the 2(n-1) b/y ions in place, the first swap 4, so on peptides
shorter than 9 residues the inward swaps fail the fragment-overlap gate (below) and a
rejected first swap falls through to the reversal. On SEA-AD 98.75% of the generated
decoys were swaps, 1.0% reversals and 0.2% cycles.

With `--fasta`, the same setting reaches the library build: CarafeSharp's digest makes
the decoys with the same rule (`EntrapmentFastaSettings.SwapDecoys`), they are predicted
like the targets, and the search reads them from the library. A library that supplies its
own decoys (`--decoys-in-library`) refuses `--decoy-method`.

### Enzyme-aware sequence reversal

`DecoyGenerator.ReverseSequence` (`Osprey.Scoring/DecoyGenerator.cs`) reverses
a peptide while preserving one terminal residue so tryptic specificity survives:

- **C-terminus-preserving enzymes** (`Enzyme.Trypsin`, `Enzyme.LysC`,
  `Enzyme.Unspecific`; `EnzymeExtensions.PreservesCTerminus`, `DecoyGenerator.cs`):
  positions `0..len-2` are reversed and position `len-1` is held fixed
  (`DecoyGenerator.cs`). `PEPTIDEK` → `EDITPEPK` (K stays at C-terminus).
- **N-terminus-preserving enzymes** (`Enzyme.LysN`, `Enzyme.AspN`): position 0 is
  held fixed and `1..len-1` are reversed (`DecoyGenerator.cs`).
- Sequences of length ≤ 2 are returned unchanged with an identity position mapping
  (`DecoyGenerator.cs`).

`ReverseSequence` returns a `positionMapping` array where
`positionMapping[newPos] = oldPos`, used to remap modifications and fragment masses.

There is a `DecoyGenerator.DetectEnzyme` helper (`DecoyGenerator.cs`) that
infers the enzyme from the C-terminal residue (K/R → Trypsin, else N-terminal
K → LysN, D → AspN, else Unspecific). **Note:** the batch path
`GenerateAllWithCollisionDetection` does **not** call it — each worker constructs
`new DecoyGenerator()` (`DecoyGenerator.cs`), which defaults to `Enzyme.Trypsin`
(C-terminus preserved). So the production decoy path treats every peptide as
C-terminus-preserving regardless of its actual terminal residue. This is fine for
tryptic reference libraries (Stellar/Astral) and is the behavior the cross-impl
byte-parity gate locks in.

### Collision detection and cycling fallback

`DecoyGenerator.GenerateAllWithCollisionDetection`
(`Osprey.Scoring/DecoyGenerator.cs`) mirrors the Rust
`generate_all_with_collision_detection` and implements the pyXcorrDIA multi-strategy
approach:

1. Build a `HashSet<string>` (ordinal) of all non-decoy target **stripped**
   sequences for collision detection (`DecoyGenerator.cs`).
2. Generate decoys in parallel with `Parallel.For` (matches Rust `par_iter`;
   `DecoyGenerator.cs`). Targets that are already decoys or have no fragments
   are skipped (`kind = 0`, `DecoyGenerator.cs`).
3. **Candidates in order** (`DecoyGenerator.Candidates`): under `Swap` the swaps
   above, then the reversal, then cycle lengths `1..min(len, 10)` via
   `CycleSequence(seq, cycleLength, ...)`. The first candidate that differs from the
   original, collides with no target (I/L-normalized) and passes
   `IsCandidateAcceptable` is taken, and its `DecoyKind` (`Swapped`, `Reversed`,
   `Cycled`) is counted. Under `Reverse` the swaps are skipped.
4. **Exclude**: if no candidate qualifies, drop the target from the analysis
   (`DecoyGenerator.cs`).

Results are collected sequentially to preserve order (`DecoyGenerator.cs`),
so `validTargets` and `decoys` stay index-aligned and deterministic. Counters track
swapped / reversed / cycled / excluded / skipped; the summary is logged as
`Generated N decoys from M targets (K excluded due to collisions)` followed by
`Decoy constructions: S swapped, R reversed, C cycled` (`DecoyGenerator.cs`).

`CycleSequence` (`DecoyGenerator.cs`) rotates the internal residues by
`cycleLength % middleLen` while preserving the same terminus as reversal
(`DecoyGenerator.cs`), producing e.g. `PEPTIDEK` → `EPTIDEPK` (shift 1, K
fixed).

The instance method `DecoyGenerator.Generate` (`DecoyGenerator.cs`) is a
simpler single-entry API: it takes the first candidate that differs from the original
(cycling by 1 when none does), but does **not** check it against the target database or
the fragment-overlap gate. The
production pipeline uses the batch `GenerateAllWithCollisionDetection`, not
`Generate`.

### Fragment m/z recalculation

Because a swap or reversal moves residues, fragment m/z values must be recomputed.
`RecalculateFragments` walks the target's fragments, with the decoy's own remapped
modification list (the one the decoy entry carries), and:

- **b-ion and y-ion**: ion type and ordinal are carried through unchanged, and only
  the m/z is recomputed for the permuted sequence. A target y7 yields a decoy y7.
- **Any other `IonType`** (A/C/X/Z/Precursor/Internal/Immonium/Unknown from
  `Osprey.Core/FragmentAnnotation.cs`) is copied verbatim with its original m/z and
  annotation. The Rust doc only discusses b/y; the C# code preserves non-b/y
  fragments unchanged.
- Ordinals outside `1..seqLen` are dropped.

The annotation carries over the original **charge** and **neutral loss** (loss code +
custom mass) from the target fragment, with one exception. An H3PO4 loss whose decoy ion spans no
phosphorylation, because the permutation moved the site out of it, becomes the ion's H2O loss:
that is the composition the loss leaves (H3PO4 less the HPO3 of the phosphorylation), where taking
H3PO4 from an ion without it would put the decoy at a mass no peptide fragment has.

**This replaced a b ↔ y swap** that sent target b_k to decoy y_{n-k} and carried the
copied intensity along with the relabel. Fragment intensity is dominated by ion TYPE,
not by which residues an ion spans - y ions are systematically more intense than b
ions - so the swap inverted the decoy spectrum's intensity structure relative to any
real peptide. The decoys were easy to beat, the target-decoy null was not a null, and
the reported q-values were far too optimistic. Entrapment-measured true FDP at a
claimed 1% q was 10.9% on Stellar and 7.6% on Astral with the swap, against 1.5% and
2.0% without (library-decoy reference: 1.9%). Skyline, OpenSWATH, DIA-NN, EncyclopeDIA
and SpectraST all map the intensity to the same ion; none of them swaps.

### The fragment-overlap gate on candidate sequences

A permutation that merely differs from the target and collides with no other target is
not automatically a usable decoy. If the candidate's theoretical b/y ladder nearly
coincides with the target's, the decoy cannot lose the target/decoy competition on
fragment evidence, so it is not an honest null. `IsCandidateAcceptable` rejects a
candidate whose ladder overlaps its target's by more than `MAX_FRAGMENT_OVERLAP` = 0.4
of the candidate's rungs, within a fixed `LADDER_MATCH_TOLERANCE` = 0.02 Da window;
the cycling fallback then supplies another candidate.

- **0.4 is EncyclopeDIA's threshold** (`PeptideUtils.getSmartDecoy` rejects above it
  and reshuffles), and it is only their number if measured over their statistic, so
  the comparison uses the FULL ladder including the two rungs that are invariant under
  any C-terminus-preserving permutation (y1, and b_{n-1}, whose prefix multiset never
  changes). Those two always match and put a structural `1/(n-1)` floor under the
  ratio, which is why `LibraryValidation.ValidatePeptideLength` enforces a 6-residue
  minimum at load: the worst case is then 1/5 = 0.2 against a 0.4 budget.
- **The window is deliberately NOT the run's fragment tolerance.** The decoy set must
  be a pure function of the library; keying it to the search tolerance would make the
  same library produce different decoys under `unit` vs `hram`, and a fixed window
  lets Rust apply the identical rule without plumbing config into `DecoyGenerator`.
- **Computed from the stripped sequences only** - no modifications, no loaded fragment
  lists. Modifications shift both ladders alike so they cannot change whether the two
  coincide, and excluding them keeps the lean (`OmitFragments`) library path
  bit-identical to a full load.
- **`TheoreticalLadder` uses prefix sums for b and SUFFIX sums for y**, so only ions
  actually spanning an unknown residue are dropped. Deriving y as `total - prefix`
  poisons every y ion the moment any residue is unknown, and a LEADING unknown empties
  the ladder outright - which the caller reads as "accept", silently switching the gate
  off for exactly the peptides that need it. Selenocysteine (U) and the ambiguity codes
  B/Z/X/J/O are absent from `STANDARD_AA_MASSES` and do occur in UniProt-derived
  libraries.

Measured effect at library scale is nil - on the order of 1e-4 of peptides excluded,
entrapment FDP unchanged within noise. It is kept for robustness at SMALL library
scale, where palindromes, low-complexity runs and isobaric I/L permutations are a far
larger fraction.

`CalculateFragmentMz` (`Osprey.Core/PeptideFragmentMass.cs`) computes masses from first
principles against the `STANDARD_AA_MASSES` monoisotopic table with
`PROTON_MASS = 1.007276` and `H2O_MASS = 18.010565`, all in the same file, so anything
else that needs a peptide's b/y m/z shares one set of residue masses with `DecoyGenerator`:

- b-ion: sum of residues `[0, ordinal)` + proton.
- y-ion: sum of residues `[seqLen-ordinal, seqLen)` + H2O + proton.
- Per-residue modification mass deltas are added by new position via `modMasses`
  (`PeptideFragmentMass.ModMassesByPosition`). Modifications that land on one residue ADD: an
  N-terminal acetyl and an oxidized first methionine both sit at position 0 in both library
  loaders, so every decoy ion spanning that residue carries both masses, as every target ion
  spanning it does. Until this was fixed the map kept only the last of the two, putting those
  decoy ions 42 Da off. (Both travel with the residue, so the N-terminal modification lands
  on an internal decoy residue - the same in Rust, and a separate question from this sum.)
  No validity-key term marks the fix, and none is needed: every artifact's embedded stamp
  records the build that wrote it, and a different build is never current, so a directory
  scored before the fix is re-scored when resumed by a build that has it - unless
  OSPREY_VERSION_OVERRIDE pins the old version, which keeps the old decoys. Only a library
  with two modifications on one residue is affected.
- Neutral loss is subtracted when present.
- Final m/z: `(mass + (charge-1)*proton) / charge`.

This matches the Rust `calculate_fragment_mz` pseudocode step for step, including
the constants.

### Modification remapping

`RemapModifications` (`DecoyGenerator.cs`) builds a reverse map `old_pos -> new_pos` from
the position mapping and moves each modification to its new position, copying
`Position`, `UnimodId`, `MassDelta`, `Name` (`DecoyGenerator.cs`). Mods whose
original position isn't in the mapping are dropped. Because the amino-acid
composition and the modification set are unchanged (only positions move), the
**precursor m/z is conserved** — the decoy `LibraryEntry` is constructed with the
target's `PrecursorMz` and `Charge` verbatim (`DecoyGenerator.cs`), so decoys
compete fairly with targets at the precursor level.

### Decoy identity stamped on generated decoys

`BuildDecoyFromSequence` (`DecoyGenerator.cs`) constructs each decoy with:

- `Id = target.Id | 0x80000000u` — high bit set (`DecoyGenerator.cs`). The
  constant is `LibraryEntry.DECOY_ID_BIT = 0x80000000u`
  (`Osprey.Core/LibraryEntry.cs`); `base_id = Id & 0x7FFFFFFF` recovers the
  paired target.
- `IsDecoy = true` (`DecoyGenerator.cs`).
- `ModifiedSequence = "DECOY_" + target.ModifiedSequence` (`DecoyGenerator.cs`).
- Each protein accession prefixed `"DECOY_"` (`DecoyGenerator.cs`).
- Gene names, RT, and `RtCalibrated` copied from the target
  (`DecoyGenerator.cs`).

For Osprey-generated decoys the target/decoy pairing is exact by construction (the
decoy inherits the target's `base_id`).

## Library-supplied decoys

When `DecoysInLibrary` is set, Osprey runs three post-load steps: marking, pairing
(manifest + composition), and (with a manifest) protein-ID substitution.

### Step 1: decoy marking

`LibraryDecoyMarker.ApplyLibraryDecoyMarking`
(`Osprey.IO/LibraryDecoyMarker.cs`, called from
`LibraryLoader.TryFinishSuppliedDecoys` at `Osprey.IO/LibraryLoader.cs`) marks
decoys from two OR'd signals:

- **DIA-NN `Decoy` column**: the TSV loader sets `IsDecoy` at load time
  (`Osprey.IO/DiannTsvLoader.cs`). `ParseDecoyFlag`
  (`DiannTsvLoader.cs`) accepts `1`, `true`, `yes`, `y`, `t` as decoy and `0`,
  `false`, `no`, `n`, `f` as target, case-insensitively (ASCII-only lowering to match
  Rust `to_ascii_lowercase`); anything else, empty included, is an invalid row and the
  loader refuses the library (Rust reads it as a target). Entries already flagged
  by the loader just get `DECOY_ID_BIT` canonicalized onto their `Id` and count in
  `MarkingStats.NViaColumn` (`LibraryDecoyMarker.cs`).
- **Protein-accession prefix scan**: `LibraryEntry.LooksLikeLibraryDecoy`
  (`Osprey.Core/LibraryEntry.cs`) returns true if any protein accession starts
  (case-insensitively) with a configured prefix; matches get `IsDecoy = true` +
  `DECOY_ID_BIT` and count in `MarkingStats.NViaPrefix`
  (`LibraryDecoyMarker.cs`).

Marking is idempotent (`LibraryDecoyMarker.cs`). The log breaks the count down:
`Library-decoy mode: N flagged (X via Decoy column, Y via protein-accession prefix)`
(`PerFileScoringTask.cs`).

### Step 2: target-decoy pairing (a blib's own table; for a TSV, manifest + composition fallback)

`LibraryLoader.TryFinishSuppliedDecoys` (`Osprey.IO/LibraryLoader.cs`) pairs each decoy
with a target
so their `base_id`s match — required for SVM competition, LDA calibration, and CV
fold grouping (see 07-fdr-control.md, 16-determinism.md).

A **`.blib` pairs from its `DecoyPairs` table** and nothing else (`Osprey.IO/BlibDecoyPairs.cs`,
decisions of 2026-10-15 and 2026-10-17; see [24](24-library-contract.md), "Osprey, pairing a
blib's decoys"): the table's `IsDecoy` is authoritative over the accession prefixes, each decoy
row's `TargetRefSpectraID` names its target at one charge, and `PairingID` (the manifest's
`peptide_pair_index`) becomes the entry's `PairingId`, which pairs an entrapment peptide with
its original target for the diagnostics and the FDRBench output - so a blib needs no manifest.
A blib searched with its own decoys but without the table is refused at load. The rows are read
by RefSpectra id before the deduplicator renumbers the entries and carried by entry object into
the pairing. The two stages below are the **TSV** library's, which has no table to carry its
pairing; after them `PairingIds.Assign` gives every entry its pairing id - from the table's rows
for a blib, from the manifest for a TSV (the Met-clip reconciliation that
`EntrapmentPairing.Build` used to redo per task lives there now), a standalone index for a
peptide in neither - and the library cache keeps it. Every entry has one; an entrapment peptide
whose id no original target shares is the orphan `EntrapmentPairing.Build` excludes from the
FDRBench input and the diagnostics. A library searched with generated decoys takes the same
id assignment (its table, or the manifest given with it), so an entrapment library's pairing
ids do not depend on where its decoys come from; the manifest's rewrite of accessions and decoy
marks (`ApplyToLibrary`) stays the supplied-decoy route's, as before. An entrapment library
(`_p_target` accessions) that brings neither a table nor a manifest is refused at load: its
paired FDP and FDRBench output would be guesses, and the message names what to supply.

First, a **hard guard**: if there are no library decoys at all,
the load returns that fault as `error` and the caller exits with code 1
(`LibraryLoader.cs`, reported at `PerFileScoringTask.cs`).
This "no decoys" check runs **before** manifest application, matching Rust
v26.6.0 (`bcd7249`); the comment notes a manifest can therefore not rescue a load
where the prefix scan misses every decoy (`LibraryLoader.cs`).

- **Stage 2a — manifest-based** (when `--decoy-pairing-manifest` is set):
  `DecoyPairingManifest.FromTsv` (`Osprey.IO/DecoyPairingManifest.cs`) parses an
  FDRBench 5-column TSV (`sequence`, `decoy`, `proteins`, `peptide_type`,
  `peptide_pair_index`); required columns are `sequence`/`peptide_type`/
  `peptide_pair_index` (`proteins` optional; `DecoyPairingManifest.cs`).
  `ApplyToLibrary` (`DecoyPairingManifest.cs`) buckets entries by
  `(pair_index, partition, charge, is_target_side)` where partition 0 =
  target↔decoy and 1 = p_target↔p_decoy (`DecoyPairingManifest.cs`), sorts
  each bucket by `(Sequence, Id)` and zips target/decoy 1:1
  (`DecoyPairingManifest.cs`). The manifest is **authoritative for
  classification**: any entry whose sequence appears as `decoy`/`p_decoy` gets
  `IsDecoy = true` + `DECOY_ID_BIT` even if the prefix scan missed it (the Carafe
  prefix-stripping failure mode; `DecoyPairingManifest.cs`, counted in
  `NNewlyMarkedDecoy`). Paired decoys get `Id = targetId | DECOY_ID_BIT`
  (`DecoyPairingManifest.cs`). Manifest read failure errors out with
  exit code 1 (`LibraryLoader.cs`).
- **Stage 2b — composition fallback** (always runs):
  `LibraryDecoyPairing.PairLibraryDecoysByComposition`
  (`Osprey.Core/LibraryDecoyPairing.cs`, called at `LibraryLoader.cs`)
  indexes unclaimed targets by `(stripped_accession, charge, sorted_AA_composition)`
  (`LibraryDecoyPairing.cs`), strips a configured decoy prefix from each
  decoy accession (`StripDecoyPrefix`, `LibraryDecoyPairing.cs`), and matches
  the first unclaimed target with the same key. Determinism: buckets and the decoy
  scan order are sorted by `(Sequence, Id)`; a decoy's accessions are sorted
  ordinally and the first unclaimed target match wins
  (`LibraryDecoyPairing.cs`). Paired decoys get
  `Id = targetId | DECOY_ID_BIT` (`LibraryDecoyPairing.cs`). This recovers
  any decoy that preserves AA composition (reversal, Carafe randomized shuffles).

The chained pass shares a `PairingState` (`Osprey.Core/LibraryDecoyPairing.cs`)
of `ClaimedTargets` / `PairedDecoys` so the composition pass never re-claims a
manifest-paired target (`LibraryLoader.cs`).

### Pairing gate (min fraction)

The breakdown is logged as
`Library-decoy pairing: paired A/B decoys (P%); manifest=M, composition=C; U unpaired decoys, V unpaired targets`
(`LibraryLoader.cs`). A load served from the derived `.blib` pairs from its `DecoyPairs`
table and reports that table's line. If `PairingStats.PairedFraction <
config.DecoyPairMinFraction` (default **0.80**), Osprey logs an error and exits with
code 1 rather than run with broken competition (`LibraryLoader.cs`).
`PairedFraction` returns 1.0 when there are no decoys
(`Osprey.Core/LibraryDecoyPairing.cs`).

### Step 3: protein-ID substitution from the manifest

When the manifest's `proteins` column is non-empty and disagrees with the library's
stored `ProteinIds`, `ApplyToLibrary` replaces `entry.ProteinIds` with the
manifest's clean source-protein list (`DecoyPairingManifest.cs`,
applied), counted in `NProteinsReplaced` and logged as
`manifest replaced protein_ids on N library entries`
(`LibraryLoader.cs`). This restores correct protein parsimony /
picked-protein FDR (see 08-protein-parsimony.md) for Carafe libraries that stamp a
per-peptide `_pepNNNNN` suffix into `ProteinID`. Empty / `-` proteins column is a
no-op — the library wins (`DecoyPairingManifest.cs`).

## Flags and switches

All flags parsed in `Osprey/OspreyCommandArgs.cs`; defaults in
`Osprey.Core/OspreyConfig.cs`.

| Flag / config | Default | Effect on this stage |
|---|---|---|
| `--decoys-in-library` (`config.DecoysInLibrary`) | off (`false`) | Trust decoys already in the library instead of generating them; runs mark + pair. Sets the flag to true (`OspreyCommandArgs.cs`). Hard error if no decoys are recognized. |
| `--decoy-method reverse\|swap` (`config.DecoyMethod`) | `swap` for generated decoys (`OspreyConfig.DEFAULT_DECOY_METHOD`), `reverse` for a `--fasta` build (`DEFAULT_LIBRARY_BUILD_DECOY_METHOD`) | Enum `{Reverse, FromLibrary, Swap}` (`OspreyConfig.cs`). Chooses the construction for generated decoys and, with `--fasta`, for the decoys the library build predicts (`LibraryBuildDecoyMethod`). Refused with `--decoys-in-library` (`Program.ValidateArgs`). `FromLibrary` is treated as a synonym for `DecoysInLibrary` (`OspreyConfig.LibrarySuppliesDecoys`) and has no command-line value. |
| `config.DecoyPrefixes` | `["DECOY_", "rev_", "decoy_"]` (`OspreyConfig.cs`) | Case-insensitive protein-accession prefixes used by marking and by composition-fallback stripping. No CLI flag; config-file only. |
| `config.DecoyPairMinFraction` | `0.80` (`OspreyConfig.cs`) | Minimum fraction of decoys that must pair with a target in library-decoy mode; below it Osprey errors out. Config-file only. |
| `--decoy-pairing-manifest <manifest.tsv>` (`config.DecoyPairingManifestPath`) | unset (`null`) | FDRBench 5-column manifest for authoritative pairing + classification + protein-ID substitution (`OspreyCommandArgs.cs`). Requires `--decoys-in-library`; setting it without that flag is rejected during validation (`OspreyCommandArgs.cs`). |

Generation is not otherwise flag-gated: with none of the above set, Osprey
generates swap decoys, falling back to the reversal and then the cycles (the default path). No decoy
env vars are read by this stage. Fragment tolerance / resolution flags
(`--resolution`, `--fragment-tolerance`) affect scoring, not decoy construction.

## Divergences from the Rust documentation

- **[INTENTIONAL-CSHARP-DESIGN] Swap decoys, and no `Shuffle`** — The Rust
  "Configuration" section lists `decoy_method: Shuffle`, which neither implementation
  ever built; the C# enum dropped it with the addition of `Swap`, an option Rust does not
  have, and the default for generated decoys. With `--decoy-method reverse`, generated-decoy
  output is what Rust's is. Severity: info.

- **[INTENTIONAL-CSHARP-DESIGN] Batch generation always uses Trypsin, not
  per-peptide enzyme detection** — The Rust doc presents a 4-enzyme table
  (Trypsin/Lys-C/Lys-N/Asp-N) and enzyme-aware terminal preservation. The C#
  `DetectEnzyme` helper exists (`DecoyGenerator.cs`) but the production batch
  path constructs `new DecoyGenerator()` per worker, defaulting to `Enzyme.Trypsin`
  / C-terminus preservation, and never calls `DetectEnzyme`
  (`DecoyGenerator.cs`). Every peptide is reversed as if C-terminus-preserving.
  Correct for tryptic reference libraries and locked in by the byte-parity gate;
  the Rust batch generator is expected to do the same. Severity: info.

- **[INTENTIONAL-CSHARP-DESIGN] Non-b/y fragments preserved verbatim on reversal** —
  The Rust doc's ion-swap discussion covers only b↔y. C# `RecalculateFragments`
  copies A/C/X/Z/Precursor/Internal/Immonium/Unknown fragments through with their
  original m/z rather than recomputing (`DecoyGenerator.cs`). For standard
  b/y DIA-NN libraries this is a no-op. Severity: info.

- **[INTENTIONAL-CSHARP-DESIGN] Native managed pairing infrastructure** — The
  library-decoy marking (`LibraryDecoyMarker`), composition pairing
  (`LibraryDecoyPairing`), and FDRBench manifest reader (`DecoyPairingManifest`) are
  pure managed C# with deterministic `(Sequence, Id)` sorting, replacing the Rust
  crate equivalents (`osprey_core::types`, `osprey_io::pairing`). Behavior and the
  logged breakdown match the Rust doc's "Library-supplied decoys" section (marking,
  hybrid pairing, protein substitution, the 80% min-fraction gate). Severity: info.

Everything else in the Rust doc — enzyme-aware reversal preserving the cleavage
terminus, the position mapping, first-principles b/y mass recalculation with
`PROTON = 1.007276` / `H2O = 18.010565`, modification remapping, precursor-mass
conservation, `is_decoy` + `DECOY_ID_BIT (0x80000000)` + `DECOY_` prefixes on
protein accessions and modified sequence, collision detection via (swap →) reversal →
cycling (lengths 1..10) → exclusion, the DIA-NN `Decoy`-column parsing rules, and
the manifest/composition hybrid pairing with the `decoy_pair_min_fraction` hard
gate — is implemented in the C# code as described and verified at the cited
`file:line` locations. See 07-fdr-control.md for how paired `base_id`s feed
target-decoy competition, 08-protein-parsimony.md for the protein-ID substitution
payoff, and 16-determinism.md for the deterministic sort guarantees.

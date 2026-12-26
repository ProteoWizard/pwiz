# Quasar

Quasar shrinks a FASTA, with its enzyme and variable modifications, to the peptides with any chance of
detection in a set of DIA runs, and writes them with their decoys as one candidate file (`.qsr`) for
Osprey. Osprey predicts a library from it, fine-tunes the prediction on the training runs if asked,
and searches every run. It is what lets Osprey take search spaces 10 to 100 times a tryptic one
(semi-specific peptides, phosphorylation): Quasar searches a few runs, such as a gas-phase
fractionation set, and keeps only what they show evidence of.

Quasar is a first effort at this. It filters on Sage's hyperscore, which is very fast and fits this
step best for now; other scores are still to be tried. If the approach proves useful, it should become
part of Osprey.

```
Quasar -i gpf1.raw gpf2.raw ... -c search.json -o gpf.qsr
Osprey -i run1.raw run2.raw ... --precursors gpf.qsr --training-input gpf1.raw ... -o osprey.blib
```

How it works, the file format and the measurements: [docs/01-candidate-search.md](docs/01-candidate-search.md).

## Layout

| Project | Contents |
|---|---|
| `Quasar` | The command line (`Program.cs`) and the candidate search (`Candidates/`) |
| `Quasar.IO` | Run reading through ProteoWizard, as Osprey reads runs |
| `Quasar.Search` | Quasar Search, a C# port of Sage's digestion, fragment index and scoring ([docs/02-quasar-search.md](docs/02-quasar-search.md)) |
| `Quasar.Test` | MSTest unit tests |
| `scripts` | Building Quasar and Osprey together, the two-command pipeline, example search configurations |
| `docs` | The documents listed in [docs/README.md](docs/README.md) |

The `.qsr` reader and writer live in Osprey (`Osprey.IO/QuasarCandidates.cs`), which Quasar references.

## Building

```
build.bat                               Release build and tests
build.bat -IAgreeToVendorLicenses       the same, with the vendor readers, so .raw files can be read
build.bat -Configuration Debug -NoTests
```

`build.ps1` uses `dotnet msbuild` and `dotnet test`; every project is plain `net10.0`. Warnings are
errors in Quasar's projects.

To build Quasar and Osprey together and stage both in one folder for the pipeline:

```
pwsh -File scripts\Build-QuasarOsprey.ps1 -IAgreeToVendorLicenses
```

## Running the pipeline

```
pwsh -File scripts\Run-QuasarOsprey.ps1 -Runs <folder or list of runs> -LibraryRuns <GPF folder or runs> `
     -Config scripts\configs\tryptic.json -Fasta <fasta> -OutputDir <folder>
```

It writes the run lists, runs Quasar on the library runs, then Osprey on every run with the `.qsr`,
fine-tuned on the library runs (`-NoTuning` to skip), and records each step's wall time in
`timing.tsv`. `-DryRun` prints the commands without running them.

## Test data

The development data is Osprey's HeLa regression set: three Astral runs
(`Ast-2024-12-05_HeLa_3mzDIA_6mIIT_400-900_{49,55,60}`) and three Stellar runs
(`Ste-2024-12-02_HeLa_4mz_sDIA_400-900_{20,21,22}`), searched against
`uniprot_human_jan2025_yeastENO1_contam_ADpeps.fasta`.

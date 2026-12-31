# 08. Command line

> Reference doc. The option tables are in the build-generated help (`CarafeSharp -h`,
> archived at `../Documentation/Help/en/CommandLine.html`), which is generated from the
> declarations in `CarafeSharp.Proteome/CarafeCommandLine.cs` and the argument text in
> `CarafeCommandArgUsage.resx`, so it never drifts from the binary. This doc covers what the
> help cannot: the grammar, the modes, and how CarafeSharp's command line relates to Carafe's.

CarafeSharp takes Carafe's own command lines. The reason is parity: CarafeSharp is a
cross-implementation port of [Carafe](https://github.com/maccoss/carafe) 2.2.0, and the parity
tests feed it the exact command lines of recorded Carafe runs (`CarafeReferenceRun` reads the
`Command line:` of a run's `parameter.txt`). Every Carafe 2.2.0 option is therefore declared,
whether or not these modes read it.

```
CarafeSharp --build-entrapment-fasta path/to/file.fasta --db path/to/file.fasta [options]
CarafeSharp --reconcile-manifest path/to/file.tsv --manifest path/to/file.tsv --predicted-library path/to/file.tsv|.blib
CarafeSharp --db path/to/file.fasta --o path/to/folder [options]   (library prediction)
CarafeSharp --i path/to/file.blib --ms <runs> --o path/to/folder [--db path/to/file.fasta] [options]   (training)
CarafeSharp --i path/to/file.training.parquet|path/to/folder [--ms <runs>] --o path/to/folder [--db path/to/file.fasta] [options]
CarafeSharp --model-info path/to/file.model.zip
CarafeSharp -h [ascii|unicode|sections|html|<Section>]
```

The help and this doc spell options the standard pwiz_tools way, `--name` with hyphens between
words (`--lf-type`, `--miss-c`), as Osprey's help does (cross-tool consistency within pwiz).
Carafe's own spelling is accepted for every option - its single dash and its underscores
(`-lf_type`, `--miss_c`) - so a recorded Carafe run's command line is accepted whole (cross-impl
compatibility with Noble-Lab/Carafe), and the help ends with a paragraph saying so. The words of a
name stay Carafe's (`miss-c`, not `missed-cleavages`), because they are the names a Carafe user
knows; Carafe's camel-case names are hyphenated the same way (`--min-length`, `--fix-mod`,
`--i2l`), and its spelling (`-minLength`, `-fixMod`, `-I2L`) is accepted. The rule is one grammar
setting (`NameSeparatorsEquivalent` on the shared `CommandLineGrammar`: an underscore, a hyphen and
a lower-to-upper case boundary are one separator, and case is ignored), not an alias per option.

---

## Grammar

The parser is the shared one in `pwiz_tools/Shared/CommonUtil/CommandLine`
(`CommandLineParser<TContext>`), which Skyline and Osprey parse with too. What differs per tool
is the grammar it installs (`CommandLineGrammar`), never the parser. CarafeSharp's:

| Rule | CarafeSharp (Carafe's grammar) | For comparison: Osprey | Skyline |
|---|---|---|---|
| Option spelling | `--name` as shown; Carafe's `-name` accepted for every option | `--name`, short aliases `-x` | `--name` only |
| An underscore in a name | reads as a hyphen (`-miss_c` is `--miss-c`) | the same | a different name |
| Value | `--name value` or `--name=value` | `--name value` or `--name=value` | `--name=value` only |
| A dash-prefixed next token | a value unless it names a declared option (`-seed -5`, `-mode -`) | always the next option (`-o -l x` fails fast) | never a value |
| Repeated option | the first value wins | the last value wins | the last value wins |
| Unknown option | error: `Unrecognized option: -x` | error | error |
| A bare word | ignored, as Carafe ignores it | an input file if it exists, else reported | ignored |
| A flag given a value (`-fast=true`) | error | error | error |
| A value outside the declared list | the settings decide, with Carafe's message | the handler decides | error |

Both helps end the same way: a paragraph on the other forms the parser accepts (Osprey:
`--name=value` and a bare input file; CarafeSharp: `--name=value` and Carafe's single dash).

`-h` is Carafe's help flag and Osprey's; `-help` and `--help` are the same declaration. Its
optional value picks the form: `ascii` or `unicode` (default) tables, `sections` (the section
names), `html` (the page archived under `Documentation/Help`), or a section name for that
section alone.

A usage error prints the message and `Run CarafeSharp --help for the options.`, with exit code 1.
The messages the settings raise name options as the help spells them (`--db`, `--rt-reference`),
through each declaration's `ArgumentText`, whatever spelling the user typed. The parser's own
errors - an unknown option, a missing value - quote the token as it was typed (`-db requires a
value`), since they are about that token.

## Modes

The mode is decided from the options given, in Carafe's order of precedence:

| Given | Mode | Runs |
|---|---|---|
| nothing, or `-h` | help | prints the usage |
| `--build-entrapment-fasta` | entrapment FASTA build | `EntrapmentFastaBuilder`: digest `--db`, add decoys and entrapment, write the pairing manifest of `--manifest` |
| `--model-info` | model info | describes a saved `.model.zip` |
| `--reconcile-manifest` | manifest reconciliation | `PairingManifestReconciler` against `--predicted-library` |
| `--ms`, or `--i` naming training exports, without `--model-dir` | training | `ModelTrainer` on Osprey's `.training.parquet` exports, then the library of `--db` with the fine-tuned models when `--db` is given |
| `--db` | library prediction | `LibraryGenerator` with the pretrained models, a `--model-dir` folder or a saved `--model` |

Carafe trains only with `--ms`. CarafeSharp also trains on Osprey's training exports named by
`--i` directly (one file, a comma-separated list, or a folder), which Carafe could never have
read; `--i` with a `.blib` and no `--ms` is library prediction, as in Carafe.

## Carafe options CarafeSharp does not read

The help's last section lists them. Each is accepted so a Carafe command line runs unchanged:

- XIC extraction (`--itol`, `--itolu`, `--sg`, `--min-mz`, `--rf`, `--rf-rt-win`, `--rt-win-offset`):
  reported and ignored; the fragment matches, XICs and peak boundaries come from Osprey's
  training export (`pwiz_tools/Osprey/docs/22-training-export.md`).
- Diagnostic files (`--ez`, `--xic`, `--export-mgf`, `--skyline`): reported and ignored.
- Checked for the one value supported: `--se Osprey`, `--ai-version v2`, `--na 0`;
  `--lf-format parquet` and `--lf-type mzSpecLib` are refused.
- `--mode`: `general` (the default) and `phosphorylation`; Carafe's other modes are refused by
  name. `phosphorylation` runs the MS2 model's neutral-loss branch, so the library carries the
  H3PO4 loss ions of phosphopeptides, and a pretrained AlphaPeptDeep RT model is peptdeep's
  `phospho/rt_phos.pth`. See `02-masking.md`.
- Not ported, refused: `--print-ptm`, `--build-koina-library`, `--mod2mass`, `--user-var-mods`,
  and for training `--cs`, `--use-all-peaks`, `--y1`.
- Silently ignored, as Carafe ignores them in these modes: `--ptm-site-prob`,
  `--ptm-site-qvalue`, `--data-type`, `--koina-url`, `--koina-ms2-model`, `--koina-rt-model`,
  `--nce-ms`, `--python`, `--verbose`, `--nm`, `--torch-compile`.

## CarafeSharp's own options

Beyond Carafe's: `--pretrained`, `--model`, `--model-info`, `--activation`, `--analyzer`,
`--rt-model`, `--rt-align`, `--rt-select` and `--rt-reference`, and the output options every mode
reads, `--log-file`, `--timestamp` and `--memstamp` (Osprey's `--log-file`, `--timestamp` and
`--memstamp`). Their semantics are in
`01-model-spec.md`, `06-saved-models.md` and `07-chronologer.md`; the help has the one-line
version of each.

The entrapment FASTA build has one option of its own, `--entrapment-in-targets <ratio>` (with
`--entrapment`). Carafe puts every entrapment peptide on an entrapment protein of its own (the
`_p_target` accession), which no protein-aware scoring step can ever count as detected, so such
a step is invisible to the entrapment estimate. This option adds, for that fraction of the
targets, an entrapment peptide placed on a target protein drawn uniformly from the proteins in
the library: `--entrapment-ratio 0.1 --entrapment-in-targets 0.1` is 20% entrapment, half of it
on target proteins (the two together at most 1.0 and at least 0.1). The targets that carry
entrapment are drawn as before from the total ratio, so a build without the option is
byte-identical to Carafe's; which of them go on a target protein, and which protein, is a seeded
draw of its own (default seed 20261101). The peptide and its decoy carry that protein's label
without the suffix, its FASTA header advances that protein's `_pepNNNNN` counter, and only the
manifest's `peptide_type` (`p_target`) marks it as entrapment. The FASTA and manifest formats
do not change. The design and what it found are in
`pwiz_tools/Osprey/docs/protein-shuffled-entrapment.md`.

## The same declarations on Osprey's command line

Osprey's one command (`osprey --fasta proteome.fasta ...`, `pwiz_tools/Osprey/docs/20-command-line.md`,
"Library build") presents the library-build options as two sections of its own help, **Library
Digest** and **Library Prediction**, under Osprey's grammar. They are these declarations, not
copies: `CarafeCommandLine.HostedDigestArguments` and `HostedPredictionArguments` name the ones a
host surfaces, Osprey declares each again for its own parser from the declaration (the shared
`Argument<TContext>` copy constructor), records what it is given through `Record`, and after its
parse calls `InterpretHostedLibrary` with the values it derives itself (the FASTA, a `.blib`
output, the saved model, the device), which reads them as `Interpret` does and returns the
`LibrarySettings`. Their help text is this tool's (`GetDescription`). What Osprey derives, and
training, are not surfaced; Osprey's own `--model` and `--device` stand for CarafeSharp's.

## Adding or changing an option

1. Declare it in `CarafeCommandLine.cs` with `Value`, `Choice` or `Flag`, hyphenated, and put it
   in a group; if a host should present it, add it to the hosted list of its section.
2. Add its usage text to `CarafeCommandArgUsage.resx` under `_<name>` (an underscore for each
   hyphen), naming other options in the standard form.
3. Read it in `Interpret` (or the settings method of its mode) through `Has` / `TryGet`, by its
   declaration, and name it in any message through its `ArgumentText`.
4. Run `CarafeSharp.Test`: `CommandArgsTest` fails on an option that is undeclared, ungrouped
   or undescribed, and regenerates `Documentation/Help/en/CommandLine.html` for you to commit.
   Osprey's `OspreyCommandArgsTests` regenerates its pages, which hold the hosted sections.

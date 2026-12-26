# 15. HPC Scoring Split (the four --task workers) (C#)

> Pipeline stage: Cross-cutting (orchestration). C# port of Rust docs/18-hpc-scoring-split.md. Corresponds to Rust osprey `--no-join` / `--join-at-pass` HPC scoring split.

For large experiments (hundreds to thousands of mzML files) the Osprey pipeline can be split into phases that scale very differently. The embarrassingly-parallel per-file phases (Stages 1-4 scoring, Stage 6 rescore) can fan out across N HPC nodes; the single-process join phases (Stage 5 first-pass FDR + reconciliation planning, Stages 7-8 second-pass FDR) run once on a head node and require all-file evidence.

The C# port implements this split as **four pipeline tasks** driven by a single `--task <Name>` CLI selector, rather than the Rust doc's `--no-join` / `--join-at-pass` / `--join-only` flag family. Each task is a subclass of `OspreyTask` (`Osprey.Tasks/OspreyTask.cs`), and the orchestration model is a per-task membership predicate walked by a driver loop (`Osprey/AnalysisPipeline.cs:99-112`) rather than a contiguous `[start..stop]` stage window.

> **This document owns operations**: CLI flags, the membership truth table, how a task names its runs and in what order, footer-hash validation, and concurrency. *Why* the split has this shape - the scope of each artifact, which task may read what, and the exact file list a node must be shipped at each boundary - is owned by [00-pipeline-architecture.md](00-pipeline-architecture.md), and the byte formats by [14-intermediate-files.md](14-intermediate-files.md). Read 00 before changing what any task writes.

> **In flight** - this document describes `--task PerFileRescoring` as rehydrating `FirstPassFdrTask` and reading an all-runs `CompactedEntries` buffer (the membership truth table below, and the Stage 6 section). That is what the branch `Skyline/work/20260901_osprey_firstpass_resume` replaces with a per-run hydrate, so both statements change when it lands. **Deviations from the target architecture are tracked in one place - 00's `## In flight` section - not per document**; this note exists so a reader of 15 alone knows to look there.

## The task set (CLI name = `OspreyTask.Name`)

There is one task set, `OspreyTasks.Create()` (`Osprey.Tasks/OspreyTasks.cs`), holding two explicit lists. `All` is every `--task` value, in `--help` order; the `--task` value list (`OspreyCommandArgs.ARG_TASK`) and the name lookup behind `--task` (`Program.ResolveTask`, a case-insensitive match on `OspreyTask.Name`) derive from it. `Pipeline` is the canonical stages in execution order, and it is the pipeline that says which tasks are its stages - a task does not declare that of itself. Each task's `Name` is its class's `TASK_NAME` constant, and that one spelling is the CLI value, the `[TASK]` log token and the `task=` field of every artifact's embedded validity stamp. There is no enum: the former `HpcTask` and the `ResolveTask` / `TaskCliName` mapping between its members and the names went when the set became authoritative.

| Pipeline stage | CLI `--task` name | `OspreyTask` subclass | In `Pipeline`? |
|---|---|---|---|
| Stage 1 alone (data staging, *ahead* of the pipeline) | `SpectraCache` | `SpectraCacheTask` | no - runs alone |
| Stages 1-4 per-file scoring | `PerFileScoring` | `PerFileScoringTask` | yes |
| Stage 5 first-pass FDR | `FirstPassFDR` | `FirstPassFdrTask` | yes |
| Stage 6 per-file rescore | `PerFileRescoring` | `PerFileRescoreTask` | yes |
| Stages 7-8 second-pass FDR | `SecondPassFDR` | `SecondPassFdrTask` | yes |
| Render over a completed analysis | `ModelDiagnostics` | `ModelDiagnosticsTask` | no - runs the canonical stages |
| Ask for the training export | `TrainingExport` | `TrainingExportTask` | no - runs the canonical stages |

- `SpectraCache`, `ModelDiagnostics` and `TrainingExport` are **not pipeline stages**: each is reachable only by naming it in `--task`, and none belongs in an HPC relay plan. What each runs when selected is declared in the set (`OspreyTasks.PipelineFor`): `SpectraCache` a one-task pipeline of its own, `ModelDiagnostics` and `TrainingExport` the canonical stages. Under `ModelDiagnostics` those stages rehydrate from their stamps and fold the report with every other write suppressed. Under `TrainingExport` the export is on, so a finished analysis skips every stage but `PerFileRescoring`, which writes only the missing exports (the export is its declared output, P17). `ModelDiagnosticsTask` and `TrainingExportTask` are therefore never in a pipeline list, and their `Run` / `Rehydrate` are unreachable (they throw); what each owns is the name, what it consumes, and the flags the selection implies. See 00-pipeline-architecture.md, "Three selectable tasks that are not pipeline tasks".
- The residual spelling to read carefully is `PerFileRescoring` (the name) vs `PerFileRescoreTask` (the class); everything else differs only in the `Fdr`/`FDR` casing, which follows this codebase's own type convention (`FdrEntry`, `FdrController`) rather than the all-caps `pwiz.Osprey.FDR` namespace.
- **Adding a stage** is one class deriving from `OspreyTask` (its `TASK_NAME`, its overrides) plus its place in the two lists of `OspreyTasks.Create()`; a selector-only task additionally declares there which pipeline it runs. Nothing in `Program`, `OspreyCommandArgs` or `ScoringTaskShared` switches on a task name; `PipelineMembershipTest` goes red until the new task has its rows (and a subclass missing from the set fails its reflection guard), and the `--task` help prose (`OspreyCommandArgs`) describes the tasks that are not stages by name and wants a sentence for a new one; [20-command-line.md](20-command-line.md)'s `--task` row lists the values. A second pipeline - selectable by a future `--pipeline <name>` - would be another ordered list declared beside `Pipeline`.

## Orchestration model: `--task` + one membership rule

Instead of Rust's `--no-join` / `--join-at-pass=N` / `--join-only` flags, the C# entry point takes an optional `--task <Name>`, resolves it to the task instance, and hands it - with the pipeline it runs - to `OspreyConfig.SelectTask`, which stores both as `SelectedTask` / `Pipeline` and lets the task set whatever behavior flag its selection implies (`OspreyTask.ApplySelection`):

```
FirstPassFdrTask     -> config.StopAfterStage5 = true          (the flag's only setter)
SecondPassFdrTask    -> config.ExpectReconciledInput = true
ModelDiagnosticsTask -> config.ModelDiagnostics = config.DiagnosticsOnly = true
TrainingExportTask   -> config.TrainingExport.Enabled = true   (what --training-export sets)
(the other three set nothing)
```

Those are *behavior* flags - `StopAfterStage5` is read by the first-pass task's own arms (planning ends the run, no survivor loader is built), `ExpectReconciledInput` by the strict reconciled-footer gate that lives below the task library - not membership flags. The former `NoJoin` flag, which both per-file workers set and every stage's own `IsIncluded` predicate combined with the other two, is gone: it encoded one fan-out and one join over a pipeline that has two of each, and now that the selection is the task instance it was a lossy re-encoding of "which task was selected".

**Membership is one rule**, `OspreyConfig.Includes(stage)`, over the selection and its pipeline: every stage when nothing is selected; the selected stage alone when the selection is a stage of the pipeline it runs (an HPC node: one node = one task; the stages before it materialize on demand from their artifacts on disk); every stage when the selection is not a stage of the pipeline it runs (a selector that runs all of it - the diagnostics render). The driver loop (`Osprey/AnalysisPipeline.cs`):

1. Skips any stage `config.Includes` does not (excluded stages lazy-rehydrate their state on demand if a downstream stage reaches for it).
2. Skips any included stage whose declared `Outputs` all carry an embedded validity stamp current for this task, build and key (`ctx.CanRehydrate`; a missing output has no stamp).
3. Otherwise runs the stage via `RunTask`, which measures wall time and marks the task materialized. The driver writes nothing: each output carries its stamp from the commit that wrote it.

Cross-task state flows through a typed byproduct registry (`PipelineContext.Get<T>()` / `Publish<T>()`), not constructor arguments. A `ctx.Get<T>()` cache miss lazily materializes the producing task through its `Rehydrate` (disk-load) path — this is what lets a worker that starts mid-pipeline pull the upstream state from the boundary files on disk.

**What a task states about itself** is deliberately small (`ISelectableTask` in `Osprey.Core`; the config lives in Core, below the task library, so the contract sits where both the exe and the tasks can see it, and Core still names no task): its `Name`; `IsPerFileWorker` (a fan-out worker, one run at a time, no join and no experiment-wide product - the Stage 1-4 stop boundary in `PerFileScoringTask.FinalizeAndCheck` and the diagnostics product guard read it); `HydratesPerRun` (consumes the per-run survivor loader and nothing else, so it takes the bounded Stage 6 route - `ScoringTaskShared.CanHydratePerRun`); and the three selection calls `ApplySelection`, `ValidateSelection` (what it requires; `ValidateArgs` asks the task) and `DescribeOutput` (what it writes; the startup echo asks the task). Both facts default to false on `OspreyTask` (fail closed). **Where a task sits is the pipeline's fact**: `ScoringTaskShared.StartsAfterPerFileScoring` ("is the selected stage after `PerFileScoringTask` in its pipeline"), `ReadsReconciledScores` ("after `PerFileRescoreTask`") and `RunsStage7Join` ("is `SecondPassFdrTask` included in this run") are answered from the ordered `config.Pipeline` and the selection by `ScoringTaskShared.SelectedStageIsAfter<T>` / `Includes<T>`, never by a task describing its position. Pinned by `PipelineMembershipTest.TestSelectedTaskFacts`:

| Selection | `IsPerFileWorker` | `HydratesPerRun` | starts after scoring | reads reconciled | runs Stage 7 join |
|---|---|---|---|---|---|
| `SpectraCache` | yes | - | - | - | - |
| `PerFileScoring` | yes | - | - | - | - |
| `FirstPassFDR` | - | - | yes | - | - |
| `PerFileRescoring` | yes | yes | yes | - | - |
| `SecondPassFDR` | - | - | yes | yes | yes |
| `ModelDiagnostics` | - | yes | - | - | yes |
| `TrainingExport` | - | yes | - | - | yes |
| *(no `--task`)* | | | - | - | yes |

### Membership truth table

The exact per-stage membership per mode is pinned by `PipelineMembershipTest.TestIncludesMembershipTable`, with each row's config built by `TaskConfigs.ForTask` - i.e. through the same `SelectTask` the CLI goes through, carrying the pipeline the selection was resolved against:

| Mode | `PerFileScoring` | `FirstPassFDR` | `PerFileRescoring` | `SecondPassFDR` |
|---|---|---|---|---|
| straight-through (no `--task`, `-i mzML`) | run | run | run | run |
| `--task PerFileScoring` | run | – | – | – |
| `--task FirstPassFDR` | rehydrate | run | – | – |
| `--task PerFileRescoring` | rehydrate | rehydrate | run | – |
| `--task SecondPassFDR` | rehydrate | (skipped) | rehydrate | run |
| `--task ModelDiagnostics` (not a stage of the pipeline it runs) | run | run | run | run |
| `--task TrainingExport` (not a stage of the pipeline it runs) | run | run | run | run |

("rehydrate" = excluded from the driver loop but lazily materialized on demand from disk; "–" = never touched.) `--task ModelDiagnostics` sets neither stop boundary and is a member of every stage, like the straight-through run, suppressing artifact WRITES rather than membership. It is listed here because a truth-table row claiming otherwise stood in this file and in a unit test. `--task TrainingExport` is the same shape: every stage is a member, and the resume scan decides what runs - on a finished analysis only `PerFileRescoring`'s export-only arm. `--task SpectraCache` has no row: it walks a one-task pipeline of its own, in which it is the selection and so included.
## Stage 1-4 — Per-file scoring (`--task PerFileScoring`)

`PerFileScoringTask` (`Osprey.Tasks/PerFileScoringTask.cs`). Load the library + generate/pair decoys (`LoadLibraryAndDecoys`, `:695`), then score every input mzML (`Run`, `:173-421`). Each file's parse → RT/mass calibration → coelution scoring writes:

- `<stem>.scores.parquet` — the per-file PIN-feature / fragment / CWT-candidate cache (`ParquetScoreCache.GetScoresPath`).
- `<stem>.calibration.json` — RT + MS1/MS2 mass calibration (`CalibrationIO.CalibrationPathForInput`).
- `<stem>.spectra.bin` — the decoded-spectrum cache, with `--spectra-cache on` only (the default, `off`, writes none, and Stage 6 reads the data file again). No *join* reads it, but Stage 6 rescore does, and it is what lets a search run at all once the input has been deleted (see 14-intermediate-files.md).

The parquet footer is stamped once against the unmutated outer config (`:226-232`) with `osprey.version`, `osprey.search_hash`, `osprey.library_hash`, and `osprey.reconciled = "false"`, plus the `osprey.validity` stamp that resume reads (14-intermediate-files.md section 8). Under `--task PerFileScoring` (a per-file worker is the selection) the task stops after writing the parquets and returns false with `ExitCode = 0` (`FinalizeAndCheck`, `:649-658`) - Stage 5+ is skipped, no blib is written. `--output` is accepted but not used (`PerFileScoringTask.DescribeOutput` names the real per-file parquet output in the startup echo instead of warning).

Under `--task PerFileScoring` the task is included because it is the selection (`OspreyConfig.Includes`), and nothing before it is skipped because nothing precedes it: `ScoringTaskShared.StartsAfterPerFileScoring` is false. The cross `ValidateArgs` used to reject here - `--task PerFileScoring --input-scores` - cannot be typed any more, which is the point of retiring the second seam rather than teaching a third predicate about it.

`ProcessFile` always writes the parquet regardless of task, matching Rust's end-to-end behavior (every later stage reads it). Stage 6 planning also reads the run's spectra (its `.spectra.bin`, or the data file), from which it computes the CWT candidates of the rows it would move (#5024).

## Stage 5 — First-pass FDR (`--task FirstPassFDR`)

`FirstPassFdrTask` (`Osprey.Tasks/FirstPassFdrTask.cs`). Requires all per-file caches. `Run` (`:183-408`):

1. Reads the pre-compaction shared entry buffer (`ctx.Get<ScoredEntries>()`, `:203`).
2. Runs first-pass Percolator SVM FDR (`RunFdr` / `RunFirstPassProjection`, `:269-286`) with per-file PIN features streamed back on demand from each `.scores.parquet` (`loadFileFeatures`, `:244-249`).
3. Runs first-pass picked-protein FDR on the full pre-compaction pool (`RunFirstPassProteinFdrStreaming`) — unconditional, not gated on `--protein-fdr` (see 07-fdr-control.md, 08-protein-parsimony.md).
4. Persists the per-file `<stem>.1st-pass.fdr_scores.bin` sidecars **before** compaction, so every stub carries its q-values (written by the score pass's sink, then patched with the protein q-values).
5. Compacts each file's stub list to the passing base_ids (`CompactFirstPass`, `:367`, `:657-720`): keep a base_id if `RunPeptideQvalue ≤ ReconciliationCompactionFdr` OR `RunProteinQvalue ≤ EffectiveProteinFdr`.
6. The cross-run half of Stage 6 **planning** (`PlanStage6` -> `Stage6Planner.Plan`): ONE pass over every run's survivors (`ScanFiles`: multi-charge target count, consensus accumulator, the two passing sets, the join-wide base_id set), then the cross-run consensus RTs (`BuildConsensus`). It writes two analysis-wide files: `<blib-stem>.1st-pass.consensus.json` (`WriteStage6Consensus`; the consensus plus the two passing sets) and `<blib-stem>.1st-pass.retained_base_ids.bin` (`WriteRetainedBaseIdSummary`; the join-wide base_ids of every run's survivors). It writes no `<stem>.reconciliation.json`: the per-run half (refit, action plan, gap-fill targets) runs in PerFileRescoring.

The per-run planning used to be a second pass here. On the 446-run CHS cohort it was ~42 minutes (2,533 s) of per-run work held in the one join every HPC run waits for; it now runs on the rescore nodes.

The boundary to Stage 6 is thus `<stem>.1st-pass.fdr_scores.bin` per run, plus the analysis-wide consensus file and retained base_id summary. The summary lets a single-run Stage 6 worker compact against the join-wide set without surveying every run. See 00-pipeline-architecture.md (Boundary 2 -> 3) for the full relay list and 14-intermediate-files.md section 5a for the consensus file.

Under `--task FirstPassFDR` (`config.StopAfterStage5`), `PlanStage6` writes both files and returns true with `ExitCode = 0` before Stage 6 rescore. `FirstPassFdrTask.ValidateSelection` requires `--input` with 2+ runs and `Reconciliation.Enabled = true`: the Stage 5 -> Stage 6 boundary is only meaningful for multi-file fan-back-in.

## Stage 6 — Per-file rescore (`--task PerFileRescoring`)

`PerFileRescoreTask` (`Osprey.Tasks/PerFileRescoreTask.cs`). Consumes the Stage 5 boundary (each run's `.1st-pass.fdr_scores.bin`, the consensus file and the retained base_id summary) + the per-file parquet. It first plans each run: `CreateRunPlanner` builds one `RunReconciliationPlanner` per task from `<blib-stem>.1st-pass.consensus.json`, and inside each run's hydrate (`RescoreHydration.HydrateOneRun`, through its `planRun` callback) `PlanAndWriteRun` refits the run's calibration, plans its actions and gap-fill targets, and saves the plan as `<stem>.reconciliation.json` under this task's stamp, before the rescore. It then re-scores each file against the consensus + reconciliation boundaries, runs the gap-fill two-pass, and writes a **reconciled** parquet. `Run` reads the post-FirstPassFDR buffer (`ctx.Get<CompactedEntries>()`; demanding it materializes `FirstPassFdrTask`), self-gates on planning state (`didPlan`, or the per-run plan made in the run's own hydrate, and no 2nd-pass sidecar already present), then calls `ExecuteRescore`.

`ExecuteRescore` runs the per-file loop `RescoreOneFile` (`:644-813`), which for each file with work: builds `boundary_overrides` keyed by entry_id + the subset library, loads the run's spectra (`LoadSpectraForRescore`): streamed from `.spectra.bin` when the run has one, and otherwise, with the default `--spectra-cache off`, read again from the data file. A rescore node therefore needs the run's data file or a `.spectra.bin` (from a `--task PerFileScoring` node run with `--spectra-cache on`, or from `--task SpectraCache`); with neither - or, under `--spectra-cache on`, with an absent, stale or wrong-version cache, for which there is **no** mzML fallback - it fails here with the cache error. It then reloads mass calibrations, picks the refined RT calibration (falling back to first-pass), re-scores via `ScoringPipeline.RunCoelutionScoring`, overlays the rescored entries in place, runs gap-fill, and writes the reconciled parquet. Rescore runs the files **in parallel** under its own resolved count, `RunPlan.RescoringFileParallelism` (`--parallel-files-rescoring`, else `--parallel-files`).

Reconciled output goes to a **separate** `<stem>.scores-reconciled.parquet` sibling, leaving the Stage 4 `<stem>.scores.parquet` intact (`ParquetScoreCache.GetReconciledScoresPath`; `WriteReconciledAndStamp`, `:944-987`). Its footer carries `osprey.reconciled = "true"` plus `osprey.reconciliation_hash` (`Osprey.Tasks/ReconciledParquetWriter.cs:198-205`). This differs from the Rust doc, which says Stage 6 "rewrites each `<stem>.scores.parquet`" in place (see Divergences).

With `--training-export` this task also writes `<stem>.training.parquet` per run ([22-training-export.md](22-training-export.md)): while the run's spectra are in hand, after its per-run second pass, or - when the flag is added to a finished analysis and the exports are all this task has outstanding - from the run's own artifacts, re-scoring nothing (`OnlyTrainingExportsOutstanding`). A failed export is reported and the other runs still export; the task then fails, so `SecondPassFDR` does not write the blib, and a re-run retries only the failed exports.

Under `--task PerFileRescoring` the membership rule includes only this stage (the selection is a stage of the pipeline it runs, so it runs alone; the input KIND used to tell the two per-file workers apart, and now the selection itself does); `PerFileScoringTask` and `FirstPassFdrTask` lazy-rehydrate the upstream state from the boundary files via `ctx.Demand`. The worker is the canonical driver, not a path of its own - the hand-rolled worker was collapsed into it, and the `RescoreWorker` alias that survived that collapse with no callers was removed. `ValidateSelection` requires `--input` (the run this worker rescores, whose parquet and sidecars derive from its stem) plus `--library` + `--output`.

## Stages 7-8 — Second-pass FDR (`--task SecondPassFDR`)

`SecondPassFdrTask` (`Osprey.Tasks/SecondPassFdrTask.cs`). The terminal aggregator. `Run` (`:115-235`):

1. Second-pass FDR, via `Pass2FdrSidecar.ComputeAndPersist`, which folds every run's `<stem>.2nd-pass.fdr_scores.bin` - written by `PerFileRescoring`'s pass-2 worker for every run, in every pass-2 mode (#4665) - into the analysis-wide experiment scope and puts the second-pass q-values onto the stubs. It writes no per-run file.
2. Second-pass protein FDR — always runs (parsimony + picked-protein at `config.RunFdr`), `RunProteinFdr` (`:249-273`).
3. Re-clamp experiment q to best run q (`ExperimentQFloors`, over `PercolatorEngine.AccumulateExperimentQFloors` / `ApplyExperimentQFloors`).
4. Write the BiblioSpecLite `.blib` (`WriteBlibOutput`, `:299-370`; see 13-blib-output-schema.md).

Under `--task SecondPassFDR` (`config.ExpectReconciledInput`), `Rehydrate` (`:317-455`) hydrates from the reconciled parquets + sidecars **without** materializing `FirstPassFdrTask` (which would wrongly re-run Stage 5 Percolator on the reconciled parquets), applies its own compaction, and lets `SecondPassFdrTask.Run` do 2nd-pass FDR + protein FDR + blib. The strict reconciled-input gate asserts every run's reconciled parquet carries `osprey.reconciled = "true"` (`ParquetScoreCache.ValidateScoresParquetGroup`). `ValidateSelection` (the base default) requires `--input` plus `--library` + `--output`.

`SecondPassFdrTask.Rehydrate` returns `true` as a no-op (`:113`): nothing consumes SecondPassFDR's state in-memory, so it is never demanded.

## Full pipeline (default)

With no `--task`, all four tasks run in one process (`straight-through` row of the truth table): output is identical to running the four workers in sequence over the same files. A run whose per-file artifacts are already on disk resumes to whichever stage is outstanding - the validity stamps embedded in its artifacts decide that, not the input kind.

The row that used to sit beside it, `--input-scores` with no `--task` (a single-node full run started from parquets), retired with the flag. It was the same run: the pipeline resumes from whatever is current in the output directory either way.

## How a task names its runs, and ordering

Every task takes `-i` / `--input-list`, naming the **data files**, and derives each run's parquet and sidecars from the input stem plus `--output-dir`. The data file need not still exist: `Program.Main`'s input check accepts a run whose `.spectra.bin` is on disk (delete-the-sources-after-caching), and also one whose `.scores.parquet` - or its reconciled sibling - is on disk, which is the state a staged worker directory is in.

- **The TASK picks the parquet, not the directory.** `ScoringTaskShared.ScoresPathsForInputs` resolves each input through `ReadsReconciledScores`: `SecondPassFDR` reads `<stem>.scores-reconciled.parquet`, `FirstPassFDR` and `PerFileRescoring` read `<stem>.scores.parquet`. That is also what each node is shipped (Boundary 3 -> 4), so on a correct node only one of the two is present - which is exactly why this must not be decided by looking. The rule was "reconciled wins per stem", inherited from `--input-scores`' directory form; it is right only while the stages run in order, and a `--task FirstPassFDR` re-run over a completed directory would take the survivor subset as its first-pass population.
- **Order is the caller's.** FirstPassFDR reconciliation is order-sensitive, so a chain must pass a deterministically sorted list. `--input-scores` used to sort a globbed directory Ordinal on the caller's behalf; naming the runs explicitly means an orchestrator states the order rather than inheriting it from a directory listing, and a stray parquet in that directory can no longer change the cohort.
- `--input-list` takes one path per line (blank lines and `#` comments ignored) and composes with `-i`. It is what a cohort past a few hundred runs needs: 446 `-i` paths measured ~28,600 characters against a 32,767 limit.

**Why the flag went.** The pipeline is a set of BASENAMES. Every per-run artifact is
`<stem>.<suffix>` and every per-run map is keyed on the stem, so naming the runs names
everything they own. `--input-scores` named that same set with a different extension - it was
redundant by construction, not merely superseded, and the two spellings could disagree about
which runs the cohort contained.

It also named an input KIND - "you handed me parquets" - which is how the Rust pipeline said *Stage 1-4 is done*. The C# port says that with `--task` plus the per-run artifacts' embedded validity stamps, and two seams answering one question is what let `--task ModelDiagnostics` (a C#-era signal, while its inputs were mzML stems, a Rust-era one) join the pipeline and demand state a diagnostics fold never publishes. The clearest evidence it was a round trip: the pipeline's first act was `RescoreHydration.SyntheticInputFromParquet`, rebuilding a synthetic `<stem>.mzML` that does not exist, purely so the sidecar path helpers could work.

## Parquet footer hash validation

The `FirstPassFDR` and `SecondPassFDR` steps are only safe if every input parquet was scored with the same library, search parameters, and a compatible binary version. `ParquetScoreCache.ValidateScoresParquetGroup` (`Osprey.IO/ParquetScoreCache.cs:1256-1308`) validates each parquet's footer before any work, delegating to `CheckParquetMetadata` (`:1190-1248`):

| Metadata key | Covers | Failure mode |
|---|---|---|
| `osprey.version` | binary year/feature/patch/daily | hard-fail on any mismatch (`:1210-1227`) |
| `osprey.search_hash` | search parameters (`config.Identity.SearchParameterHash()`) | mismatch → named error (`:1231-1236`) |
| `osprey.library_hash` | library identity (`config.Identity.LibraryIdentityHash()`) | mismatch → named error (`:1240-1245`) |
| `osprey.reconciled` | whether already reconciled | `--task SecondPassFDR` requires `"true"` (`:1292-1305`) |
| `osprey.reconciliation_hash` | reconciliation params + sorted file set | written on reconciled parquets (`ReconciledParquetWriter.cs:195-204`) |

On mismatch the run aborts before any FDR/reconciliation work, naming the offending file and which hash mismatched - mirroring the Rust doc's abort-early contract. This runs at the start of `--task FirstPassFDR` load (`PerFileScoringTask.LoadJoinOnlyScores`, `:1003-1006`). The same-task-resume skip is enforced separately by the validity stamp each artifact carries inside itself (task, build version and `OspreyTask.ValidityKey`; see 14-intermediate-files.md section 8), and per-file rescore-resume by `PerFileResumeDriver.IsCurrent` over every output of the run (`TryResumeRescoredFile`, `Pass2ArtifactsCurrent`).

## Persistent files per input

**Moved.** The authoritative list of what each task writes and reads - including the
experiment-wide artifacts this section never covered, and which of them must be relayed to
every node - is the sidecar file contract in
[00-pipeline-architecture.md](00-pipeline-architecture.md). It is verified row by row against
the path-building code; the table that used to sit here had drifted (it attributed
`<stem>.2nd-pass.fdr_scores.bin` to Stage 7, when `PerFileRescoring`'s pass-2 worker writes it
for every run).

Per-run notes worth keeping alongside the contract:

- The Stage 6 rescore needs the run's spectra: `<stem>.spectra.bin`, streamed per window, where
  the run has one, else the data file, read again (the default, `--spectra-cache off`, writes
  no cache). A node with neither fails. The cache is the only spectrum source once the input
  has been deleted.
- `<stem>.1st-pass.fdr_scores.bin` is mandatory for a Stage 6 worker, as is the analysis-wide
  `<blib-stem>.1st-pass.consensus.json`. The worker writes `<stem>.reconciliation.json` itself
  (the run's plan, under the stamp of its reconciled parquet); it is not shipped to the rescore
  node, but it is shipped on from there to `SecondPassFDR`, which fails without it.
- Ship `<stem>.calibration.json` to `FirstPassFDR`, `PerFileRescoring` and `SecondPassFDR`. The first pass
  needs the RT calibration for the cross-run consensus. The rescore uses the isolation
  windows for the gap-fill m/z filter. When loading scores, both tasks fail if the file
  is missing, unreadable or lacks a calibration outcome. The rescore checks before
  planning, even when no peaks move. Tasks skipped because their outputs are current
  do not recheck inputs. `SecondPassFDR` reads the mass calibrations for the extraction
  parameters it writes to the `.blib`, and fails if a run's file is missing or unreadable.

See 00 for the relay checklist per boundary and 14-intermediate-files.md for the full cache
formats.

## Cross-implementation compatibility and bisection dumps

The parquet cache is shared with Rust Osprey at each pipeline seam. The `reconciliation.json` plan no longer byte-matches Rust's v3 envelope: the C# v4 file adds the validity stamp and drops four fields. A cross-impl comparison parses both and drops `osprey_validity`, `file_stems`, `first_pass_base_ids`, `library_hash`, `search_hash` and `format_version` before comparing (14-intermediate-files.md section 5). Cross-impl parity is validated via env-var-gated diagnostic dumps routed through `ctx.Diagnostics` (`Osprey.Diagnostics/IOspreyDiagnostics.cs`). The C# port exposes the Stage 5/6 dumps the Rust doc lists, including `OSPREY_DUMP_STANDARDIZER`, `OSPREY_DUMP_SUBSAMPLE`, `OSPREY_DUMP_SVM_WEIGHTS`, `OSPREY_DUMP_CALIBRATION`, `OSPREY_DUMP_PROTEIN_FDR`, `OSPREY_DUMP_CONSENSUS`, `OSPREY_DUMP_INV_PREDICT`, and `OSPREY_DUMP_MP_INPUTS`. Each has an `_ONLY` companion that exits after writing. **`OSPREY_DUMP_PREDICT_RT` is declared but its scoring-hotspot call site is disabled** in the C# port for performance (`PerFileRescoreTask.cs:715-726`; see Divergences and 18-peptide-trace.md). The first-pass Percolator dump (`OSPREY_DUMP_PERCOLATOR` / `OSPREY_PERCOLATOR_ONLY`, `cs_stage5_percolator.tsv`) was removed on 2026-10-10 with the resident first pass it read; setting either name now fails at startup. The Stage 6 multicharge, reconciliation, and rescored dumps (`OSPREY_DUMP_MULTICHARGE`, `OSPREY_DUMP_RECONCILIATION`, `OSPREY_DUMP_RESCORED`, each with its `_ONLY` gate; `cs_stage6_multicharge.tsv`, `cs_stage6_reconciliation.tsv`, `cs_stage6_rescored.tsv`) were removed on 2026-10-11 because each held or pulled every run's entries at once (O(files x entries)) only to serve a diagnostic; they are Rust-only now, so a cross-impl harness must set them only for the Rust process. The Stage 6 refit dumps (`OSPREY_DUMP_REFIT`, `OSPREY_DUMP_LOESS_FIT`, with `OSPREY_REFIT_ONLY` and `OSPREY_LOESS_FIT_ONLY`; `cs_stage6_refit.tsv`, `cs_stage6_loess_fit.tsv`) were removed on 2026-10-16 for the same reason: each wrote every run's refit at once, and the refit now runs per run in PerFileRescoring. Each run's refit is in its own `<stem>.reconciliation.json` as `refined_rt_calibration`. Setting any of these names now fails at startup like any unknown `OSPREY_*` name.

## Safe concurrent writes

Every cache writer stages through a `SimpleFileSaver` temp file that is a **sibling in the same
directory** as its destination, then promotes it with an in-volume rename - not a local temp
plus a cross-volume copy-and-verify, which is the Rust pattern this port replaced. A mid-write
process kill on a NAS/CIFS mount therefore leaves either the previous content or no file, never
a corrupt cache a downstream stage must reject. See principle P8 in
[00-pipeline-architecture.md](00-pipeline-architecture.md), and 16-determinism.md.

## Flags and switches

| Flag / field | Default | Effect on this stage |
|---|---|---|
| `--task {PerFileScoring\|FirstPassFDR\|PerFileRescoring\|SecondPassFDR}` | none (full pipeline in one process) | Selects one HPC worker: the selected stage is the only one the driver includes (`OspreyConfig.Includes`), and the task sets whatever behavior flag its selection implies (`StopAfterStage5`, `ExpectReconciledInput`; `OspreyTask.ApplySelection`). Resolved case-insensitively against the task list (`ResolveTask`). |
| `-i/--input <file...>` | none | Required by every task and the default full pipeline (each task's `ValidateSelection`); `FirstPassFDR` requires 2+ runs. The joins and the rescore worker are named by their data files too, whose parquets and sidecars derive from the stem. |
| `-l/--library`, `-o/--output` | none | Required by `FirstPassFDR`, `PerFileRescoring`, and `SecondPassFDR`. `--output` is accepted-but-unused by `--task PerFileScoring` (writes per-file parquets, not a blib). |
| `--reconciliation-compaction-fdr <v>` | 0.01 | Peptide-q gate for Stage 5 compaction (`FirstPassFdrTask.cs:689`). |
| `--protein-fdr <v>` | 0.01 (machinery always runs) | Protein-rescue gate for compaction (`EffectiveProteinFdr`, `FirstPassFdrTask.cs:693`) and the SecondPassFDR passing-group count. |
| `Reconciliation.Enabled` (config) | true | Gates the cross-run half of Stage 6 planning in FirstPassFDR (`PlanStage6`, which writes the consensus file), PerFileRescoring's read of the consensus file (`PerFileRescoreTask.CreateRunPlanner`), and the `--task FirstPassFDR` requirement (`FirstPassFdrTask.ValidateSelection`). |
| `--parallel-files [N]` | sequential (off) | OUTER parallelism: number of input files cached, scored and rescored at once. Each stage resolves its own count (`RunPlan.ScoringFileParallelism`, `RunPlan.RescoringFileParallelism`), and `--parallel-files-caching` / `-scoring` / `-rescoring` override this one for their stage. Auto when the flag is given with no value. |
| `--threads <count>` | all cores | INNER per-file main-search thread budget, divided across concurrently running files. |
| `--work-dir` / `--output-dir` / `--cache-dir` | input file's own dir | Redirect where per-file artifacts (parquet, spectra, calibration, sidecars) are written (`ArtifactPaths`, `Program.cs:135-136`). |
| `OSPREY_MAX_PARALLEL_FILES` (env) | unset | Back-compat cap on the resolved concurrent-file count (`FileParallelismResolver`). |
| `OSPREY_DUMP_*` / `OSPREY_*_ONLY` (env) | unset | Env-var-gated cross-impl bisection dumps (see above); `_ONLY` exits after writing. Zero overhead when unset. |
| Retired: `--no-join`, `--join-only`, `--join-at-pass=N`, `--parquet-compression` | — | Not recognized by the C# CLI; any such token fails fast in `ParseArgs` (`Program.cs:83-85`). |

## Divergences from the Rust documentation

- **[INTENTIONAL-CSHARP-DESIGN] CLI surface is `--task <Name>`, not `--no-join` / `--join-at-pass` / `--join-only`** - Rust doc says the HPC split is orchestrated by `--join-at-pass=<N>` with `--no-join` / `--join-only` modifiers; C# retired those flags and uses a single `--task {PerFileScoring|FirstPassFDR|PerFileRescoring|SecondPassFDR}` selector; membership is one rule over the selection and its pipeline (`OspreyConfig.Includes`), and the selected task sets the behavior flag it implies (`StopAfterStage5`, `ExpectReconciledInput`; `OspreyTask.ApplySelection`). The unrecognized Rust flags fail fast. Evidence: `Osprey/Program.cs` (`Main`, `ResolveTask`), the `ApplySelection` overrides in `Osprey.Tasks`, `Osprey/OspreyCommandArgs.cs` (`ARG_TASK`). Severity: major.

- **[INTENTIONAL-CSHARP-DESIGN] One name per task, describing the FDR pass** - The CLI name, the task class, the `[TASK]` log token, and the `task=` field of the embedded validity stamp are all one string per task (`OspreyTask.Name`), describing the FDR pass rather than the join topology. Two of them used to describe the topology instead (`FirstJoinTask`/`FirstPassFDR` and `MergeNodeTask`/`SecondPassFDR`), which cost a reader a mapping table and once produced a resume leg that keyed off the class names, matched zero sidecars, and passed green having resumed nothing; issue #4535 renamed them. The `HpcTask` enum that stood beside the names, and the `ResolveTask` / `TaskCliName` switches that mapped between them, went when the task list became the one authority: `--task` is now a lookup in `OspreyTasks.Create().All` by `Name`. The residual spelling is `PerFileRescoring` (the name) vs `PerFileRescoreTask` (the class), plus the `Fdr`/`FDR` casing that follows this codebase's type convention (`FdrEntry`, `FdrController`) rather than the all-caps `pwiz.Osprey.FDR` namespace. Evidence: `Osprey.Tasks/OspreyTasks.cs`, `ResolveTask` in `Osprey/Program.cs`. Severity: info.

- **[INTENTIONAL-CSHARP-DESIGN] Stage 6 writes a separate `.scores-reconciled.parquet`, not an in-place rewrite** - Rust doc says Stage 6 "rewrites each `<stem>.scores.parquet`" with reconciled scores; C# writes a separate `<stem>.scores-reconciled.parquet` sibling and leaves the Stage 4 parquet intact (crash-safety: a partial Stage 6 crash cannot half-rewrite the Stage 4 output). Which of the two a run is read from is decided by the task (`ScoringTaskShared.ReadsReconciledScores`). Evidence: `Osprey.Tasks/PerFileRescoreTask.cs`, `Osprey.Tasks/ScoringTaskShared.ScoresPathsForInputs`. Severity: minor.

- **[INTENTIONAL-CSHARP-DESIGN] Orchestration is membership-predicate + lazy-rehydrate, not a stage window** - Rust doc frames each mode as "run stages X through Y, load the rest from disk"; C# implements a fixed four-stage canonical pipeline where one membership rule over the selection (`OspreyConfig.Includes`) decides participation and excluded/valid stages lazy-rehydrate their state on demand through the typed byproduct registry. Behavior/outputs match the Rust modes (pinned by the membership truth table). Evidence: `Osprey/AnalysisPipeline.cs` (`Run`), `Osprey.Core/OspreyConfig.cs` (`Includes`), `Osprey.Test/PipelineMembershipTest.cs`. Severity: info.

- **[INTENTIONAL-CSHARP-DESIGN] No `--parquet-compression` flag; C# writes ZSTD** - Rust doc documents `--parquet-compression snappy` on the scoring step for OspreySharp interop (Parquet.Net 3.x Snappy-only). The C# port has no such flag; its `ParquetScoreCache` writer uses `CompressionMethod.Zstd` unconditionally and reading auto-dispatches on per-column-chunk metadata. Cross-impl ZSTD/Snappy read compatibility is tracked as follow-up. Evidence: `Osprey.IO/ParquetScoreCache.cs:270,462`, `Osprey.Tasks/PerFileScoringTask.cs:1481`. Severity: minor.

- **[FLAG-GATED] `OSPREY_DUMP_PREDICT_RT` is declared but disabled** - Rust doc lists `OSPREY_DUMP_PREDICT_RT` among the Stage 6 worker bisection dumps; the C# interface declares `DumpPredictRt`, but its per-file call site in the rescore loop is commented out as a scoring hotspot, so the dump produces nothing today. Evidence: `Osprey.Diagnostics/IOspreyDiagnostics.cs:80`, `Osprey.Tasks/PerFileRescoreTask.cs:715-726`. Severity: minor.

- **[STALE-RUST-DOC] Stage 4 parquet footer omits `osprey.reconciliation_hash`** - Rust doc's hash table lists `osprey.reconciliation_hash` as parquet footer metadata generally; in C# the Stage 4 `.scores.parquet` footer carries only `version` / `search_hash` / `library_hash` / `reconciled = "false"`, and `reconciliation_hash` is written **only** on the Stage 6 reconciled parquet. This matches the semantic intent (the hash is meaningful only post-reconciliation) but the field is not present on every parquet. Evidence: `Osprey.Tasks/PerFileScoringTask.cs:226-232` vs `Osprey.Tasks/ReconciledParquetWriter.cs:198-205`. Severity: info.

Verified as matching the Rust doc: the four-phase split (per-file scoring / FirstPassFDR / per-file rescore / SecondPassFDR) and which stages run vs load-from-disk in each mode; the per-run first-pass sidecar (`<stem>.1st-pass.fdr_scores.bin`) at the Stage 5 -> Stage 6 boundary; the SHA-256 footer-hash validation (version / search_hash / library_hash / reconciled) aborting early with a file-named error; the `--task SecondPassFDR` strict `reconciled = "true"` gate; the per-task input requirements (`Program.ValidateArgs`); the copy-and-verify safe-write pattern; and the env-var-gated cross-impl bisection dumps.

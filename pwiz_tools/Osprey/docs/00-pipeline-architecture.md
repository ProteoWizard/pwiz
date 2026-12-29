# 00. Pipeline Architecture and the Sidecar File Contract (C#)

> Pipeline stage: Cross-cutting (all stages). Unlike docs 01-20 this document has no
> Rust counterpart and no "Divergences" section: it states the architecture the C#
> pipeline is built to, which the port established rather than inherited.

Osprey is designed to search a 500-run experiment on a 64 GB machine, and to split
that same search across an HPC cluster at any batch size from one run per node to the
whole cohort in one process, with identical output. Neither property comes from an
algorithm. Both come from a small set of rules about **what a task may hold in memory**
and **what a task may write to disk** - rules that are invisible in any single stage
document because every stage obeys them.

This document states those rules once. It covers the shape of the pipeline (four tasks
over seven stages, alternating fan-out and join), the two tiers of sidecar file
(per-run and experiment-wide) and what each tier is for, and the write and resume
discipline that lets a run be interrupted, moved, adopted or distributed without ever
producing a subtly wrong answer.

Start here before changing what any task reads, writes, or keeps.

For the per-stage algorithms, see the ordered index in [README.md](README.md).

---

## Scope of this document

Three documents divide the file-and-orchestration subject between them. Each owns its
layer, and none repeats another:

| Doc | Owns | Answers |
|---|---|---|
| **00** (this doc) | Scope, contract, principles, relay | Which file, whose, when, and who may read it |
| [14-intermediate-files](14-intermediate-files.md) | Bytes | Headers, versions, schemas, hashing, invalidation mechanics |
| [15-hpc-scoring-split](15-hpc-scoring-split.md) | Operations | CLI flags, how a task names its runs and in what order, orchestration recipes |

If you are asking "what does this file's header look like?", you want 14. "How do I
launch the third worker?" is 15. "Is this task allowed to read that file?" is here.

**How we work on Osprey** - test gates, datasets, machine paths, environment
variables, run layout - is not documentation of the code and lives in `ai/docs`,
outside this repository's `docs/` tree.

---

## Runs and files

Throughout this document a **run** is one MS data file: one mzML or one vendor raw
file, one LC-MS/MS acquisition. It is the unit the pipeline fans out over.

The code spells this concept `file`, because a run arrives as a file and is keyed by
its file stem. The two fan-out tasks are `PerFileScoring` and `PerFileRescoring` in the
CLI and in the `task=` field of every artifact's validity stamp - each task's `Name`, the one spelling; the
class names differ (`FirstPassFdrTask`, `PerFileRescoreTask`, `SecondPassFdrTask`), so a
name copied from a class will not match a filename. Stage 6's canonical name is
"Per-file rescore".
**Proper names are quoted as they are spelled** -
tasks, types, paths, stage names - and this document says **run** everywhere else,
because "per-run versus experiment-wide" is the distinction that carries the
architecture and "per-file" invites confusion with the dozen other files in play. The
`--model-diagnostics` report and the workflow diagram's role labels use the same
convention.

One run, one stem, one set of per-run sidecars. A cohort of 500 runs is 500 stems.

---

## Scale targets and the deployment model

### 500 runs on 64 GB

The binding constraint on a large Osprey search is **memory, not wall clock**. A
cohort that does not fit fails; a cohort that fits but is slow still finishes. So the
target is stated as a resident-memory ceiling at a cohort size, and every design
question below resolves in favour of bounding memory.

The concrete target is a 500-run experiment completing on a 64 GB machine. That number
sets the whole architecture: at 500 runs, any structure that allocates per run times
per library entry is fatal, and no amount of available RAM changes that - it is a
scaling shape, not a constant factor.

### Three execution modes, one output

The same pipeline runs three ways, and all three must produce identical output:

| Mode | Shape | What it is for |
|---|---|---|
| **Single process** | All four tasks in one process, no `--task` | Ordinary searches; the default |
| **HPC split** | One `--task` per node, any batch size | Cohorts too large or too slow for one machine |
| **Resumed** | Re-invoke the same command line | A crashed, killed, or deliberately staged run |

These are not three code paths. They are the same four tasks with different subsets
included in the driver loop, reading the same sidecar files from disk. A single-process
run writes every file an HPC run writes, which is what makes the HPC mode testable without
a cluster.

**`regression.ps1` mode 3 is the enforcement of this section and of the relay checklist at
the end of this document**, not an anecdote about it: it runs the split as separate
processes, stages the files the checklist names, and compares the split run's products
against the straight-through run's. Read what it actually asserts before relying on it: the
per-run FDR sidecars and the `.blib` are compared at the run tolerance, and only
`*.fdr_experiment.bin` byte for byte. It does **not** open the reconciled parquets, so a
Stage 6 content change can leave mode 3 green. A relay obligation mode 3 does not stage is
an obligation nothing is checking - and `<blib-stem>.1st-pass.model-diagnostics.json` is
currently one of those.

Its one blind spot is worth stating, because it has already hidden a defect: a phase-3 node
is handed **one** run, and at N=1 a correct per-run implementation and an all-runs one
produce identical bytes, so the mode stayed green while the per-run path was not running at
all. **Where a contract cannot be distinguished by output at N=1, the gate must assert the
path** - a marker line the run emits, checked as a string - rather than trusting the bytes
to reveal it.

### What "bounded" means

Bounded means the peak resident set does not grow with the number of runs. Concretely,
a structure is admissible when its size is:

- **O(library)** - one entry per library precursor. Fixed by the library, not the cohort.
- **O(entries in one run)** - the working set of a single run, held only while that run
  is being processed.
- **O(distinct entries)** - one entry per distinct library precursor surviving across the
  whole experiment. Grows with library and discovery depth, not with run count.

And inadmissible when it is:

- **O(runs x entries)** - a per-run collection of per-entry data, all resident at once.

That last shape is the single failure mode this architecture exists to prevent. It
appears innocently: a dictionary keyed by file name whose values are per-entry lists, a
map built once "for convenience" outside a per-run loop, a join that materialises every
run's rows to compute a summary over them. At 3 runs it is invisible. At 500 it is the
whole 64 GB.

### Visited is not resident

Those three shapes describe what is **resident**. A separate question is how many runs a
computation **visits**, and conflating the two leaves no vocabulary for the shape that
does most of the work in the joins: a **fold over a stream** - visit every run in turn,
hold one at a time, and accumulate a bounded summary.

That is a third shape, and it is why a join is not automatically expensive. Every
genuinely whole-experiment computation named in this document is one of these folds: the
best-of-runs experiment-q floor, protein parsimony, the pre-blib q re-clamp. The code says
so where it matters - "both maps are O(distinct) ... nothing here needs a whole-run view" -
and `StreamingFdr.StreamingFirstPassQ` is the worked example, pinned against its resident
twin by a test.

`SecondPassFDR` is the largest one, and it is worth reading as the cautionary case as well
as the worked one, because for a long time every step in it *was* a fold and the stage still
held the pool. The fragment release, the pass-2 competition, protein parsimony, the
experiment-q re-clamp and all three `.blib` gates each reduce to `O(distinct)` and each
visits every run - but the stage was **handed** every run's survivors before the first of
them started, by the `--task SecondPassFDR` merge, so nothing they did could bring the peak down.
At 446 CHS runs that load reached 68.0 GB and was killed at run 381 with 0.34 GB free,
having computed nothing. **A fold does not bound anything unless its SOURCE is per-run
too**: the runs are now rebuilt one at a time from their own
`.scores-reconciled.parquet` and 1st-pass sidecar, folded, and dropped.

Two consequences of that shape are worth stating, because they are what a reader will
otherwise trip over. A stage that revisits its runs pays the rebuild once per pass, so
wall-clock trades against memory here exactly as the "memory, not wall clock" target says it
should. And a fact one pass computes and a later pass reads - the second-pass sidecar
overlay, the experiment-q floor - cannot be left stamped on entries that no longer exist, so
it is re-applied to each run as that run is rebuilt (`RescoredEntries.AddPostMaterialize`),
in the order the stage computed it.

Read the vocabulary this way:

| | Visits | Holds |
|---|---|---|
| Fan-out iteration | one run | one run |
| Fold over a stream | every run | a bounded summary |
| Resident whole-experiment structure | every run | every run - **inadmissible** |

The distinction matters because "it stays in the join" and "it may be resident" are
different permissions, and the gap between them is where an all-runs pre-pass can grow
without violating any rule stated in terms of fan-out versus join alone.


---

## The task graph

### Four tasks over seven stages

The pipeline is a fixed, four-element list, always in this order
(`OspreyTasks.Pipeline`). It alternates fan-out and join:

| Task | Stages | Shape | Nodes | May hold resident |
|---|---|---|---|---|
| `PerFileScoring` | 1-4 | fan-out (split 1) | 1..N | library + one run |
| `FirstPassFDR` | 5 | **join** (barrier 1) | 1 | O(distinct entries) |
| `PerFileRescoring` | 6 | fan-out (split 2) | 1..N | baseline + one run |
| `SecondPassFDR` | 7 | **join** (barrier 2) | 1 | O(distinct entries) |

Stages 1-4 are library preparation, mzML processing, calibration, and the main
first-pass search that computes the 21 PIN features. Stage 5 is first-pass FDR plus the
cross-run half of Stage 6 planning - the consensus every run's plan is made from. Stage 6
is each run's plan (calibration refit, reconciliation actions, gap-fill targets), then its
rescore and gap-fill. Stage 7 is second-pass FDR, protein FDR, and the `.blib` write. The stage-to-document map is in
[README.md](README.md); the task-name-to-class map is in
[15-hpc-scoring-split](15-hpc-scoring-split.md).

A fan-out task's node count is free. One node per run, five runs per node, or all 500
in one process are the same computation, and the pipeline does not know which it is
doing. That freedom is the point of the whole design, and every principle in the next
section exists to preserve it.

### Three selectable tasks that are not pipeline tasks

The task set (`OspreyTasks.Create()`) lists seven selectable tasks, but only the four above are
pipeline stages. The canonical pipeline (`OspreyTasks.Pipeline`, an explicit ordered list
the set declares beside `All`) contains those four and nothing else; the other three
are reachable only by naming them in `--task`, and none of them participates in a run that
does not:

- **`--task SpectraCache`** builds each input's `.spectra.bin` and stops. It is the
  data-staging step *ahead* of the pipeline, not a node within it, which is why it needs
  no `--library` and publishes no byproducts - caching depends only on the input file.
  It exists because staging a cohort would otherwise mean running all of Stages 1-4 and
  paying for calibration, scoring and a parquet write that staging does not need. The
  caches it writes are byte-for-byte what a full run with `--spectra-cache on` would have
  written.
- **`--task ModelDiagnostics`** renders the `--model-diagnostics` HTML from a completed
  analysis's own diagnostics products. It **processes nothing**: no pool is constructed,
  no Percolator runs, and no artifact but the page is written. It exists so that judging
  a diagnostics change on a large cohort does not mean re-running the search - seven hours
  on the 82-run SEA-AD set - or accepting a page written by an older build.

  Three states, and the first two are the reason it is a state machine rather than a
  write: with no completed first pass it **aborts** (the `.1st-pass.model.json` precedent
  below, not the `fdr_experiment.bin` one that continues into a wrong answer); with a first
  pass but no second it renders the first-pass page and says so **in the page**, because an
  absent pass-2 section is otherwise indistinguishable from a complete report of a run that
  found nothing in pass 2; with both, it renders both.

  Suppressing the writes was never the same as suppressing the work. Before the diagnostics
  products were retained, this task fell through to the ordinary pipeline with
  `DiagnosticsOnly` merely silencing its writers, so it still built the whole-run survivor
  pool - asking a 446-run analysis to describe itself cost what running it did, and met the
  same memory wall.

  It does not skip stages: it selects the whole pipeline, and each stage folds its own half
  from its own artifacts: `FirstPassFDR` takes `FoldDiagnosticsOnly` and `SecondPassFDR`
  takes `FoldPass2DiagnosticsOnly`, each when its diagnostics product is all it has
  outstanding (`OnlyDiagnosticsProductOutstanding`).
- **`--task TrainingExport`** asks for the per-run training export
  ([22-training-export](22-training-export.md)), and means exactly what `--training-export`
  without `--task` means. The export is a declared output of `PerFileRescoring`, not a stage,
  so the selector selects the whole pipeline with the export on and sets no stop boundary.
  On an analysis that ran without the export, `PerFileScoring` and `PerFileRescoring` run
  again, because the reference XIC the export reads is written into their parquets only when
  the export is requested (#5023, the exception to P17 rule 2), and `FirstPassFDR` and
  `SecondPassFDR` report `skipping (outputs valid)`. On one that ran with it and is missing only
  exports, `PerFileRescoring` takes its export-only arm (`OnlyTrainingExportsOutstanding`),
  which writes each missing export from the run's own artifacts and re-scores nothing. On an
  unfinished analysis the analysis runs, and each run's export is written while its spectra
  are in hand. `--task ModelDiagnostics` never
  writes one: a diagnostics-only render writes nothing but its report.

  Like `ModelDiagnostics`, it is admitted to the per-run survivor loader (`HydratesPerRun`), so
  walking a finished cohort reads one run at a time. (A task that declined it once fell to the
  all-runs bundle; that route was removed on 2026-10-12, and such a task is now refused.) Under
  any other `--task` the
  flag is accepted, because an HPC wrapper hands every node the same options, and it is inert
  except on the `PerFileRescoring` leg; the startup line says where the export is written.

All three follow the four pipeline members in `All`. None is a fan-out node, and none
belongs in an HPC relay plan: the training export's relay is `PerFileRescoring`'s, because
that is the node that writes it.

### A workflow above the pipeline: the one-command library build

`--fasta` (the one command from a protein FASTA to a `.blib`, [20-command-line](20-command-line.md),
"Library build") does not add a stage. The pipeline stays the fixed four-element list above; what
runs before it is a **workflow** (`LibraryBuildWorkflow`, in the executable): a sequence of phases,
each a CarafeSharp task run in-process through the shared `PipelineDriver`, or an Osprey analysis
over a derived config. With the pretrained models or a saved one the phases are two -
`PredictLibrary` (CarafeSharp's task, over a digest of the FASTA made in memory, decoys and
entrapment included) and the search - and the second takes the first's product,
`<out>.predicted.blib`, as its `-l`. With `--training-input` three come first:
`PredictTrainingLibrary` (the same task, entrapment-free, into `<out>.predicted/initial.blib`), the
tuning runs' search (an Osprey analysis over a derived config: the tuning runs, the initial
library, `--training-export`, and `<out>.predicted/training/` as its `--output-dir`), and
`TrainModel` (CarafeSharp's `TrainTask` on the exports, writing the model folder
`<out>.predicted/model/` and `<out>.model.zip`); the final `PredictLibrary` then predicts from
that folder, as CarafeSharp's own training does right after the fine-tune.

The two analyses run in one process, so each gets its own task set (`OspreyTasks.Create()`): a
task instance carries what one analysis hands between its stages (`PerFileRescoring`'s survivor
plan, which `SecondPassFDR` rebuilds against), and the output's search must not inherit the tuning
search's. The tuning search's artifacts are named by run like any analysis's, so they live in
their own `--output-dir`; the spectra cache, which depends only on the input file, is shared.

The phase boundary is a file, like every task boundary here (P10): the library carries the
prediction task's validity stamp inside itself, so a re-run skips the prediction when its FASTA,
settings and models are unchanged, and the search keys on the library file by name, size and
mtime as it keys on any library, so a re-predicted library re-runs the search and a changed `-i`
alone does not re-predict. Nothing passes between the phases in memory, and no peptide FASTA,
pairing manifest or TSV sits between them. The library phases' log lines are the pipeline's
(`[TASK] PredictLibrary:starting` and the rest), so a log reader sees one run. The library phases
are single-node tasks, each a `--task` of its own on a cluster (`--task PredictTrainingLibrary`,
`TrainModel`, `PredictLibrary`); the two analyses are addressed by their stages, the tuning runs'
with `--training-search`, and a stage node derives its analysis from the one command line
exactly as the workflow does in one process (`LibraryBuildWorkflow.StageConfig`). Each task's
files are what it declares (`--task-files` prints them), and a phase's checkpoint is the file it
writes, so a node needs only what the tasks before it wrote.

### Scatter and barrier: what a join may hold

A join is the expensive part of the pipeline and the only place a whole-experiment
structure is permitted at all. The two joins exist because two questions genuinely
cannot be answered one run at a time:

- **`FirstPassFDR`** trains one SVM over all runs' evidence and computes
  experiment-wide q-values, then plans reconciliation - which requires knowing where
  every other run found the same precursor.
- **`SecondPassFDR`** competes precursors experiment-wide, runs protein parsimony and
  picked-protein FDR, and writes the single `.blib`.

Everything else is per-run work and belongs in a fan-out task. When a join grows a new
responsibility, that is the signal to ask whether the work decomposes - not to add
another dictionary keyed by file name. A join is the bottleneck of an HPC run by
construction: it is the one node everything waits for, and the one node that cannot be
made smaller by adding hardware.

### The per-run loop, and where the memory goes

This is the shape every fan-out task has, and the reason batch size is free. Taking
`PerFileRescoring` on one node handed a batch of runs `{r1 .. rk}`:

```
    load once, before the loop            RESIDENT BASELINE
      library + entry-id index              O(library)
      experiment-wide sidecars              O(distinct entries)
    ..................................................  <- floor: never freed,
                                                           never grows with k or N

    for each run r in the batch:          PER-RUN WORKING SET
        load   r.scores.parquet               |
        load   r.1st-pass.model.json          |
        load   r.calibration.json             |  O(entries in r)
        load   r.spectra.bin, or r's data file|
              ---- plan r ----                |  (CWT candidates of the rows it
        write  r.reconciliation.json          |   would move, from r's windows)
              ---- rescore r ----             |
        write  r.scores-reconciled.parquet    |
        free   everything loaded for r        v
    end for

    peak resident = baseline + max over r of (working set of r)
                  = O(library) + O(entries in one run)
```

Read the last line carefully: **k does not appear, and neither does N**. That identity
is the contract. A node handed one run and a node handed a hundred have the same peak,
so the orchestrator may batch however it likes, and a cohort that fits at 3 runs fits
at 500.

A run's spectra come from its `.spectra.bin`, streamed a window at a time, when one exists.
With the default `--spectra-cache off` and no cache on disk they are read from the data file
in full, and the re-score's reader may hold one more file's spectra ahead of the lane
(`OSPREY_RESCORE_READ_AHEAD`, default 1). That is a fixed number of runs' spectra, so k and N
still do not appear.

The identity holds only while both halves hold: the baseline must be bounded by the
library rather than the cohort, and the per-run working set must actually be freed at
the end of each iteration. A single collection that accumulates across iterations -
even one holding just a few values per entry - converts the sum into O(runs x entries)
and silently reintroduces the wall.

> **In flight** - `PerFileRescoring`'s baseline does not yet meet this contract:
> `RescorePassInputs` still carries several maps keyed by file name whose values are
> per-entry (consensus targets, reconciliation targets, per-run calibrations, gap-fill
> targets), and the task is entered with a materialised all-runs entry list. Reducing
> the baseline to the bounded set above is the target shape in
> ai/todos/active/TODO-20260901_osprey_stage5_reload_materialization.md.

### Phase boundaries inside a task

A task is not the unit of persistence. `FirstPassFDR` alone passes through model
training, a scoring pass over every run, the experiment-wide barrier, protein FDR, and
the cross-run consensus for Stage 6 planning - and it writes its products at the end of the phase
that computes them, not at the end of the task.

This matters for two reasons. It bounds crash exposure to a single in-flight file
regardless of how large the cohort is, and it is what makes a phase's output available
to a downstream task that starts mid-pipeline. A task that persisted only at its own
end would force a resumed run to redo every phase it had already completed.

---

## Principles

Eighteen rules, in four groups. The first group makes the pipeline decomposable, the
second bounds its memory, the third makes its files trustworthy, and the fourth makes
an interrupted run resumable. Each is stated as a rule with the reason it exists,
because a rule whose reason is not recorded gets optimised away.

### Decomposition: what makes HPC possible

**P1. Every durable artifact is either per-run or experiment-wide.** There is no third
tier, and an artifact that fits neither is a design error rather than a special case.
Scope is a statement about *content* - whose data is in the file - and it is what the
memory model in P5 and P6 is built on.

**Scope decides the name, with no exceptions: experiment-wide content is written ONCE, as
`<blib-stem>.<ext>`, and never under a run stem.** A `<stem>.<ext>` file whose bytes are
the same for every run is a defect, however small the payload. The orchestrator ships one
analysis-named file to every node that needs it, as it already does for
`<blib-stem>.1st-pass.fdr_experiment.bin`; a copy per run buys a fan-out node nothing it
could not get from that one file, and it costs disk, relay volume and a directory that
reads as N times more output than the analysis produced.

This used to be a sanctioned exception, and the cost is why it is not one now. The frozen
first-pass model and the protein-compact stratum were written beside every run so a node
could find them "by the one derivation it already knows". On the 82-run SEA-AD cohort that
was 82 identical copies of each, 790 MB of them stratum (about 4 GB at 446 runs). They became
`<blib-stem>.1st-pass.model.json` and `<blib-stem>.1st-pass.stratum.json`, and neither is
written now: each run trains its own model, and the stratum went with the protein-compact
second pass.
`SubsetPipelineTest` enforces the whole-file form of the rule: after a straight-through
multi-run analysis no `<stem>.*` suffix may be byte-identical across every run.

That test cannot see the subtler shape, so it falls to review: **a per-run artifact
carrying an analysis-wide payload.** `<stem>.reconciliation.json` did this - every one of
its N copies restated the same join-wide `first_pass_base_ids` array, which at 446 runs is
2.79 GB of pure duplication inside 10.7 GB of envelopes that a fan-out worker then had to
parse to rebuild a union it could have been handed. Whatever the size, the payload belongs
in one experiment-wide artifact and the fan-out reads that instead. This is the P6 startup
rule seen from the writer's side.

**P2. A per-run iteration reads only its own run's artifacts plus experiment-wide
summaries written by an earlier phase, and builds nothing spanning runs.** This is the
rule that makes batch size free. An iteration that reaches for a second run's file has
made the node's correctness depend on which runs it was handed, and the orchestrator
can no longer split the cohort arbitrarily.

**P3. Work goes in the fan-out tasks; a join holds O(distinct), never O(runs x
entries).** The joins are the bottleneck - one node, no horizontal scaling - so work
placed there is paid at full cost by every cohort. Moving work into a `PerFile*` task
makes it scale with the cluster; leaving it in a join makes it scale with nothing.

Two corollaries make P3 checkable from a directory listing:

- **Per-file tasks write every per-run artifact; join tasks write only experiment-wide
  ones.** A `<stem>.*` file written by `FirstPassFDR` or `SecondPassFDR` is per-run work
  done in the join. The audit against today's code: both conform. `FirstPassFDR` used to
  write each run's `<stem>.1st-pass.fdr_scores.bin` and `<stem>.1st-pass.protein_best.bin`;
  with per-run first-pass models (In flight, item 5) `PerFileScoring` writes the run's
  first-pass scores into its stub `<stem>.scores.parquet` and the join writes neither.
- **A join reads a fixed-size, mergeable summary from each run, and holds O(library).**
  What a run hands the join must combine in any order and any batching: a maximum
  per precursor, a score histogram, per-protein maxima and counts, and a fixed-size RT
  summary. An exact median is not mergeable and must not be part of the contract. At
  5,000 runs this is what keeps the join's input from being the cohort's rows.

**P4. A per-run artifact's validity key must not name the cohort.** `PerFileScoring`'s
key is the base key - search parameters, library identity, and the peak-pick arm - and
deliberately omits the file set, because a run's Stage 1-4 scores do not depend on which
other runs are being searched.
Were the cohort in that key, scoring one run per node would stamp a different key than
the join expects, and every artifact would invalidate on rebatching - the HPC split
would be defeated by its own bookkeeping. Contrast `ReconciliationParameterHash`, which
*does* fold in the sorted file stems, correctly: reconciliation output genuinely depends
on the cohort.

### The two tiers: where the memory model lives

**P5. The experiment-wide artifacts are the memory baseline of a fan-out task.** They
are loaded once before the per-run loop and held for its whole duration, so their
combined size is the floor under the task's resident set. This is the reason
experiment-wide artifacts must be *summaries* - O(library) or O(distinct entries) - and
never a concatenation of per-run data. An experiment-wide file that grows with the
cohort puts the cohort in the floor.

**P6. Per-run artifacts are loaded and freed inside one iteration, and the task's startup
is independent of batch size in wall clock as well as memory.** Nothing a run's processing
allocates may outlive its iteration, so the peak is `baseline + max(one run)`, independent
of batch size and of cohort size - the identity in the figure above, and the property the
64 GB target rests on.

That identity alone is not the whole requirement, because it constrains only the *peak*. A
worker that opens all 446 `reconciliation.json` envelopes to build a union, then frees them
before the loop starts, never exceeds the peak and has still done O(runs) work before
rescoring its first run. That is not hypothetical: it shipped, as 8m42s and 17.2 GB of
startup on an 86-run plate - work the rescore loop then discarded and redid. So the rule is
both terms: **no fan-out task may have a loading phase whose cost grows with the number of
runs it was handed.** Where such a task needs a cohort-wide fact, an earlier phase computes
it once and writes it (P12) and the fan-out reads that bounded summary - it never conducts
its own survey of the batch.

**P7. Persist at phase end, not task end.** Crash exposure is one in-flight file no
matter how large the cohort, and a downstream task starting mid-pipeline finds each
phase's product already on disk.

**Killing the process is a SUPPORTED OPERATION, not an accident to be survived.** A
500-file search runs for a day or more, on a machine its owner needs for other things.
They must be able to stop it whenever they like, for any reason, without knowing which
moment is safe and without losing more than the file in flight. "Do not interrupt between
X and Y" is not a constraint this pipeline may impose, because nobody could honour it -
and a user who believes stopping is risky will instead not run the analysis at all.

That guarantee holds only if **a file's outputs become valid TOGETHER**. Where one file
has several products, a resume must not be able to read one of them as done and another as
outstanding, because a kill lands between the two writes eventually - and at 446 files it
lands there roughly once per run.

This is not hypothetical. On 2026-09-04 a native fault killed a 446-file run between a
run's reconciled-parquet write and its 2nd-pass sidecar write. The resume then counted that
file as outstanding (the cohort count reads the sidecar) and skipped it as complete (the
per-file check read the parquet's stamp) four log lines later: 448 "skipping (outputs
valid)" lines, zero re-scores, and a .blib silently missing a run. Two notions of "done"
is the defect, so the fix is one predicate, not a second check.

That predicate is now per input file and covers ALL of that file's outputs, each judged by
the validity stamp it carries inside itself (P9): `PerFileScoring` is done for a file when
its `.calibration.json`, `.scores.parquet` stub and `.1st-pass.model.json` are all current,
`PerFileRescoring` when its reconciled stub - which carries the run's 2nd-pass answer - is
current and its `.reconciliation.json` carries that stub's own stamp. That holds
for EVERY run, including one Stage 6 had no work for: the pass-2 worker answers every run in
every mode (#4665), so there is no run whose answer Stage 7 owes. Stage 7 folds an answer only
when it carries the stamp of the parquet beside it, and refuses the run otherwise, so an answer
left under another key is never folded. A kill between two writes leaves one output stale or
missing, so the file reads as not done and is recomputed. Outputs becoming valid together
therefore holds by construction, not by the order the writer happens to use (P14).
`FirstPassFDR` keeps progressive per-file completion the same way: each per-file product
carries its stamp from the moment it lands, so a stopped five-hour `FirstPassFDR` resumes
in proportion to the files it had finished.

The test for this is `TestSubsetRescoreResume` in `SubsetPipelineTest` (formerly
`regression.ps1` mode 9), which cuts ONLY the later product and asserts the file is
re-scored. Note why the partial-rescore case before it (formerly mode 8) could not catch it: it
amputates BOTH products, which puts the two checks back into agreement - an interruption
test has to leave the state an interruption actually leaves, not a tidier one.

### Write discipline: what makes a file trustworthy

**P8. Every durable artifact commits through `SimpleFileSaver`, so presence proves
completeness.** The writer stages into a sibling temp file in the same directory and
promotes it with an in-volume rename; a crash mid-write leaves the previous content or
no file, never a half-written one. Every consumer in the pipeline relies on this: a
file that exists is a file that is whole, so no reader needs a completeness check, a
length prefix, or a two-phase protocol. The claim is checkable rather than aspirational -
[14-intermediate-files](14-intermediate-files.md) enumerates the call sites, and a new
durable artifact that does not appear there is a defect.

**"Durable artifact" is not narrowed to what the pipeline reads back.** The Stage-7
reports `<output>.protein_groups.tsv` and `<output>.stats.tsv` (under `OSPREY_DIANN_REPORTS`) commit
through `SimpleFileSaver` via `OspreyReportWriter.WriteTsv`, so a kill during Stage 7 leaves the
previous run's report or none, never a half-written one. Because nothing downstream reads
them and the blib has not been written yet when they run, a report that cannot be written
- the previous run's copy still open in Excel is the common case, which makes the
commit's replace throw - is logged as a warning naming the path and skipped, not turned
into a pipeline failure. Most `OSPREY_DIAGNOSTICS` dumps
(`OspreyFileDiagnostics`'s one-shot dumps, `FdrDiagnostics.WriteCutoffs`,
`PercolatorDiagnosticsDump`, `PickCandidateDump`, `PeakDataExtractor`'s search-XIC dump)
commit the same way: nothing in the pipeline reads any of them back, but a bisection
session - a human or a Claude session doing cross-impl debugging, since that is who
actually opens these files - trusts presence to mean "this run wrote something," same as
every other artifact, and a truncated dump that LOOKS complete is worse than a missing
one - the exact hazard P8 exists to close, just for a file a reader interprets instead of
a downstream task consumes.

**A second class of exemption, alongside `--log-file` below: dumps whose whole value is
showing how far processing got before a crash.** `FdrDiagnostics.CoAssignRowDump`'s row
stream and `OspreyFileDiagnostics`'s four held-open streams (`cs_stage6_mp_inputs.tsv`,
`cs_stage6_predict_rt.tsv` - unreachable today, no live caller - `cs_stage6_cwt_path.tsv`,
`cs_stage6_calibration.tsv`) write directly to their final path, not through `SimpleFileSaver`.
Each streams rows across a long loop - a multi-file cohort walk, a per-scan rescore loop -
specifically so a bisection session can see whatever got through before an exception
ended it; discarding that on a throw, `SimpleFileSaver`'s whole point for a downstream reader,
would throw away the one thing these dumps exist to preserve. A session that turned on
the dump's own env var and hit a crash should not also need to know a second flag
(`KeepFailedWrites`, below) exists to recover what was written - these dumps just leave it
at their documented name unconditionally. `CoAssignRowDump` additionally needs to claim a
unique sequence number per rebuild (a directory can hold both a straight-through Stage 7
run and a later `--task ModelDiagnostics` regeneration), which `FileMode.CreateNew` on the
real path gives it directly - no separate reservation step, unlike the workaround
`SimpleFileSaver`'s deferred-existence-until-`Commit` would otherwise require. The four
`OspreyFileDiagnostics` streams still register `CloseAll` against process exit, but only
to flush each writer's OS-buffered tail before `Environment.Exit` returns - not to commit
anything, since the rows are already at their final path as they are written.

This differs from `PeakDataExtractor`'s search-XIC dump, which DOES commit through
`SimpleFileSaver` despite also accumulating across calls: two independent call sites write the
same `cs_search_xic_entry_<id>.txt` for one candidate, so the hazard there is a
lost-update race between writers, not a crash discarding partial rows - the
read-existing/write-whole/commit pattern under `DiagnosticFileLock` is what keeps one
writer's update from clobbering the other's, and gated call volume keeps the re-read cost
small. A concurrent-writer hazard is answered by atomicity even when nothing downstream
reads the file; a want-partial-progress hazard is answered by NOT wrapping it in
atomicity. Same "nothing downstream reads this" starting point, opposite conclusion,
because the failure being guarded against is different.

**One exemption is structural rather than a gap: the `--log-file` stream**
(`CommandStatusWriter` over `config.LogFilePath` in `Program.cs`). It is written
incrementally for the life of the run specifically so it can be tailed while the run is
still going - `ai/CLAUDE.md` directs sessions to use it for exactly that. `SimpleFileSaver`'s
model makes the real path invisible until `Commit()` at the very end, which would break
live tailing and leave nothing at all after a crash, the opposite of what a log is for.
`ArtifactPaths.ProbeWritable`'s zero-byte, self-deleting writability check is not a
content write in the first place, so the P8 contract does not apply to it.

For forensic inspection of what an ARTIFACT-shaped write got through before an exception
abandoned it - without weakening the guarantee for every normal reader - set
`OspreyEnvironment.KeepFailedWrites` (`OSPREY_KEEP_FAILED_WRITES`): `SimpleFileSaver.Dispose()`
leaves an uncommitted temp in place instead of deleting it. It never touches the real
path, so presence still proves completeness there; only a developer who knows to look
for the temp sees the partial write. It has no effect on the log-shaped dumps above, which
need no such flag because they never wrapped the write in `SimpleFileSaver` to begin with.
[14-intermediate-files](14-intermediate-files.md) enumerates every writer.

**P9. A validity key answers set inclusion, not completeness.** This follows from P8
and is the most easily confused point in the design. Because atomic placement already
guarantees the bytes are whole, the key never asks "did the writer finish?" - it asks
only **"was this computed under the same software version, library, parameters and file
set as the run now asking?"** Those are orthogonal questions with orthogonal mechanisms:
existence answers completeness, the stamp answers membership.

The answer to the second question is a validity stamp - (task, Osprey version, key) - that
every durable artifact carries **inside itself**, written in the same `SimpleFileSaver` commit as
its content. So the stamp cannot outlive its artifact, cannot drift from it, and cannot be
re-certified onto a stale file by a later process: replacing the content replaces the stamp,
and a file that exists has exactly the stamp its writer gave it. `PerFileResumeDriver.IsCurrent`
and `PipelineContext.CanRehydrate` both read that embedded stamp; a file without one (a
foreign file, or one from before stamps moved inside) is never current. The stamp used to be
a separate `<output>.<TaskName>.osprey.task` file beside each artifact, which could outlive
its output, so every check had to test existence and the key separately, and the driver
re-stamped every declared output that merely existed after a task returned.

**P10. A question one phase asks about another phase's work is answered by an artifact,
never by process state.** Under an HPC split the phases are separate processes, so any
signal held in memory is simply absent on the next node - and a task that infers from
its own emptiness infers wrongly. This is why every artifact's embedded stamp records the
producing task's name: a later phase asks "who wrote this?" of the artifact itself, by
reading its stamp alone (a parquet footer entry, a JSON head, a binary trailer). This rule
was learned from a defect. Stage 7 once decided whether the Stage 6
worker had run by reading a pipeline byproduct the worker published in memory; correct in
one process, and in an HPC chain - where the two are separate processes - nothing
published in Stage 6 reaches Stage 7, so it concluded no worker had run and rewrote every
sidecar with survivors only: 332,269 records where the straight-through route produced
407,624, on artifacts whose whole purpose is to be route-independent. An in-memory signal
cannot answer a question about a file that outlives the process.

The corollary governs the byproduct registry, which is how tasks pass state in-process.
Tasks do not take each other's output as constructor arguments; they `Publish` typed
byproducts and `Get` them, and a `Get` that misses lazily materialises the producing task
through its `Rehydrate` (disk-load) path. That is what lets a worker starting mid-pipeline
pull upstream state from the boundary files - but it also means one `Get` can materialise
several tasks in a chain, and that the in-process route can quietly stop resembling the
distributed one. So: **every byproduct that crosses a task boundary must have a disk
counterpart, and the in-process path should read the same artifact the distributed path
does.** Otherwise the two shapes drift, because the distributed route is forced to write
files while the in-process route just reaches backwards through a cache - and a change that
stops producing something in memory will not have stopped the consumers that rebuild it
for themselves.

**P11. Artifacts are write-once: a new column means a new file, never a revisit.** A
phase writes its product once and no later phase reopens it. Reconciled scores go to
`<stem>.scores-reconciled.parquet` rather than overwriting `<stem>.scores.parquet`,
which is what lets Stage 6 rerun without destroying its own input and lets two arms
share one Stage 1-4 result.

Write-once is fully achieved today. The per-file sidecars were once written and then
revisited - `PatchProteinQvalues` rewrote every first-pass sidecar after protein FDR, and
`PatchExperimentValues` every second-pass sidecar after the experiment competition -
because the experiment-scope columns were the only ones not knowable when a run's records
were written. Issue #4486 moved those columns into the experiment-wide sidecar and deleted
all three patch paths, so a per-file sidecar is now written exactly once on each pass and
no later stage reopens it.

**P12. A column lives in the file written by the phase that computes it.** The
corollary of P11 that decides where a *new* column goes. Adding a column to an existing
file means either revisiting it (forbidden) or delaying its writer until the later value
is known (which breaks P7).

**P13. Never conditionally write an output artifact.** A phase that has nothing to say
writes the header-only or zero-record file rather than skipping the write. Otherwise
absence is ambiguous - "nothing to report" and "this phase never ran" look identical on
disk - and P8's guarantee that presence proves completeness has no counterpart for
absence.

**P14. When a phase writes several files for one run, "done" is one predicate over all of
them.** `SimpleFileSaver` makes each individual write atomic; it says nothing about a *set* of
writes. This used to be answered by an ordering discipline - the file whose presence gates
downstream reuse lands last - and the
2026-09-04 incident (P7) showed how easily a second reader asking about a different file
defeats it. Correctness now rests on the per-file predicate instead: a run is done only
when every output in its set carries a current stamp - for a set written by one task run, the
SAME stamp (P7, P9) - so an interruption anywhere
in the set leaves a file the next phase recomputes, whatever order the writes landed in.
Writers may keep their order; nothing relies on it.

### Resume and relocation

**P15. Resume is a forward scan, and identity is path-independent.** The driver walks
the stages in order, reusing each output whose embedded stamp is current and recomputing
the rest. Invalidation is by key rather than by cascade, and the asymmetry in the cost of
getting a key wrong is what every key component in the codebase is arguing about: an
over-inclusive key costs an unnecessary recompute, while an under-inclusive one silently
reuses an artifact computed under different settings and reports it as the new result.
Erring toward more key is therefore always the safe direction, and "I cannot tell"
resolves to re-run.

Identity is also mostly free of paths: the library hash uses file name, size and mtime
with the directory excluded, and the reconciliation hash names sorted file *stems*. Two
user-supplied paths do reach it, both noted below. A completed run can therefore be moved, copied, or hard-linked into a new
output directory and still be recognised as valid - the property external tooling relies
on to adopt a prior run's Stage 1-4 artifacts instead of recomputing them for hours.

**There is no exception, and `--decoy-pairing-manifest` used to be one.** Its path went into
`SearchParameterHash` verbatim and unnormalised - the only path anywhere in artifact identity,
and so the only reason a move invalidated: relocate a cohort searched with a pairing manifest
and every artifact invalidated, because the manifest was named from somewhere else now. Worse,
the invalidation ran the wrong way round. EDITING a manifest in place changed neither its path
nor the hash, so every scored parquet went on reading valid against a file that no longer said
what it said - and the manifest decides decoy classification, target/decoy pairing and the
protein accessions protein FDR runs on, which makes that a stale FDR answer rather than a stale
cache. The manifest is now identified the way the library is, by file **name + size + mtime**
(`SearchIdentity.DecoyPairingManifestTerm`), so moving one is free and editing one invalidates.
Nothing left in artifact identity is a path. Anything that adds one back removes relocatability
for every run, not just entrapment ones.

**P16. A report is a DERIVED VIEW over the artifacts, never an output only its producing
phase can make.** Everything the diagnostics report says about a pass is a reduction over
that pass's own durable artifacts, so the report must be derivable from those artifacts
ALONE, after the fact, without re-running the analysis that produced them. Concretely, this
has to work and has to stay working:

> Run an analysis WITHOUT `--model-diagnostics` - the streamlined run. Later, re-run the
> same analysis WITH `--model-diagnostics`. The ONLY work performed is producing the
> diagnostics artifacts and the HTML. No primary analysis re-runs, and **the report is
> complete** - identical to the one the flag would have produced first time.

This is the ordinary resume model (P15) applied to the diagnostics products: they are
declared outputs like any other, so on a completed run they are the only outstanding ones
and the forward scan produces just them. It is not a special mode, and it should not need a
special task.

**The corollary that is easy to miss: diagnostics work belongs in the FDR tasks, never in
the fan-out tasks.** A fan-out task writes the per-run artifacts; the FDR task reduces them
into the report. A diagnostic captured only in a fan-out task's memory is LOST to the
pay-later path by construction, because that path's entire premise is that the fan-out does
not re-run. The failure is silent and it degrades rather than fails: the artifact is on
disk, nothing reads it back, and the page renders without that view and says nothing. A
report that is quietly missing a panel is worse than one that is slow, because the reader
cannot tell absence from emptiness.

The completeness half of the requirement is therefore as binding as the no-re-analysis half.
"It produced a report" is not the test; "it produced the SAME report" is.

A pass task may fold its own half opportunistically while the data is already in hand, and
should: it is free there. But that is an OPTIMIZATION, not the definition, and it must never
become the only route. When a report can only be produced by the phase that computed the
numbers, three costs follow:

* **Asking for the report costs a re-analysis.** The request is a reduction over files that
  are already on disk, but it is priced as the phase that produced them. A cohort that
  finished without the flag then pays hours to be described.
* **The report inherits the memory shape of the phase, not of the reduction.** A view over
  sidecars is O(distinct) by construction; a report welded to a phase inherits whatever that
  phase holds resident. That is how a page of summary statistics can put a cohort out of
  reach on a fixed-memory box - the report's own footprint is not the binding constraint,
  the phase it is attached to is.
* **The report cannot be regenerated after a format or presentation change.** The page's
  evolution becomes gated on compute nobody should have to spend, so it stops evolving.

Because each half is a reduction over its OWN pass's sidecars, the two passes are
independently derivable and must be independently derivable - a missing pass-1 product is
not a reason to refuse the pass-2 half, or the reverse.

The test that proves P16 has two halves, and neither alone is sufficient:

* **No analysis ran.** A re-analysis produces the right report too, silently and slowly, so
  the artifact cannot distinguish them - assert the marker line naming the path taken, and
  hold the memory band to the reduction's O(distinct) shape rather than the phase's. Note
  that a compliant fold still READS every run's artifacts; "no analysis" means no
  recomputation, not no I/O, so wall clock separates a fold from a join only by a factor.
* **The report is complete.** Byte-compare it against the report the same analysis produces
  when the flag is passed up front. Any view that is present in one and absent in the other
  is a diagnostic that some phase is holding privately.

**P17. An optional product is a declared output of the existing task that already holds its
inputs, never a stage of its own.** P16 is this rule for the diagnostics report. The training
export (`--training-export`, [22-training-export](22-training-export.md)) is the second
instance, and the one that made the rule worth stating. The export reads each run's calibrated
spectra, reconciled boundaries and run q-values, which is exactly what `PerFileRescoring`
streams for that run. So `<stem>.training.parquet` is one of `PerFileRescoring`'s declared
outputs when the flag is given, and the pipeline stays four stages.

The export's first draft was an optional fifth stage: a fan-out appended after `SecondPassFDR`.
Every cost of that shape comes from the stage being new, not from anything the export does:

* **Another round of nodes.** An HPC orchestrator (NextFlow, a SLURM chain) schedules a
  fan-out as its own scatter. Each run's library, parquet and `.spectra.bin` are then staged
  and loaded a second time, on nodes that exist only to re-read what that run's
  `PerFileRescoring` node already had in memory.
* **It serializes behind the last join.** A stage after `SecondPassFDR` cannot start until the
  whole cohort's final FDR is done. A product that depends only on one run's Stage 6 output
  then waits for every run's Stage 7.
* **It adds a concept.** An optional stage needs membership rules that no other stage needs:
  which selections include it, when it is stamped, whether it is logged. Each rule is a place
  where "absent" can be mistaken for "done".
* **It changes the shape the rest of this document assumes.** Fan, join, fan, join is what
  the relay checklist, the memory bands and the HPC split are written against. A fifth stage
  is a new boundary each of them has to learn.

The rule, stated so the next optional product lands in the right place:

1. **Find the task that already holds the product's inputs.** A per-run product built from
   per-run inputs belongs to a fan-out; a reduction across runs belongs to a join.
2. **Declare the product as that task's output only when it is asked for.** The flag then
   moves no other key: adding it to a finished analysis leaves every other output valid, and
   the forward scan (P15) finds only the product outstanding.

   **One deliberate exception: the training export's reference XIC.** The export reads each
   row's reference XIC from the reconciled parquet, and nothing else does. Carried on every
   run, it was ~9% of a SEA-AD scoring parquet, written in Stage 4, read back and rewritten in
   Stage 6, for an opt-in product few runs ask for. So both scores parquets carry it only when
   the export is requested, and the flag moves the `PerFileScoring` and `PerFileRescoring` keys
   (`ParquetScoreCache.ReferenceXicValidityKeySuffix`): adding the export to an analysis that
   ran without it re-scores Stages 4 and 6, and the FDR tasks still skip (#5023). The trade is
   a re-score on the rare late request against bytes saved on every run. The next optional
   product should not take the exception by precedent: it needs the same measurement.
3. **Give that task an arm for "only my optional product is outstanding".** The arm writes the
   product from the task's own durable artifacts and redoes none of the task's work:
   `FirstPassFdrTask.FoldDiagnosticsOnly`, `SecondPassFdrTask.FoldPass2DiagnosticsOnly`, and
   `PerFileRescoreTask`'s export-only arm (`OnlyTrainingExportsOutstanding`).
4. **Key the product on what it reads.** Its key is the task key, which no option of the
   product enters, plus the product's own settings and the identities of the artifacts it
   reads (`OspreyTask.OutputValidityKey`). Changing one of those redoes the product and never
   the analysis.
5. **If a `--task` for the product is wanted, make it a selector, never a stage.**
   `--task ModelDiagnostics` and `--task TrainingExport` both select the whole pipeline and
   let each stage decide what is outstanding.

**This refines P16's corollary rather than contradicting it.** The corollary says diagnostics
work belongs in the FDR tasks, never in the fan-out tasks. That is rule 1 applied to the
report: the report reduces across runs, and the tasks that hold every run's evidence are the
joins. The training export reduces one run, and the task that holds one run's spectra is a
fan-out. What the corollary forbids is the same in both cases: a product whose only source is
a phase's memory.

The export is built so that it has no such source. Written in flight, it still reads the
reconciled parquet and the q-value sidecar back from disk. The spectra and calibration it uses
are the contents of that run's `.spectra.bin` (or, with no cache, its data file read again)
and `.calibration.json`. So the export-only arm,
writing later from those artifacts, writes the same file. P16's two-part test applies
unchanged for the export-only arm: it must re-score nothing, and its parquet must be
byte-identical to the one written with the flag up front. The flag added to an analysis that
ran without it re-scores (rule 2's exception) and still writes the same bytes.

**P18. A cache is rebuilt from its source, never upgraded or imported in place; a renamed
cache format removes its predecessor.** A cache (`.spectra.bin`, the derived
`<library-leaf>.blib`) exists to save a re-read of something the run still has, and its
validity is a hash of that source plus the reader's term. When the format changes, the old file
fails that check and the source is read again - a `.spectra.bin` after a schema change is
rebuilt from the raw file, and fails without it, rather than converted. That is the whole
mechanism, and there is no second one: no "read the old format for one release" path, no
converter, no honouring of a predecessor that happens to be valid. Such a path is a second
reader of the same data, with its own bugs, whose output is trusted exactly as much as the
first's for the one release in which it saves a user one re-parse. When a cache format
changes NAME rather than version (the derived `.blib` replaced the `.libcache`), a version
bump no longer retires the old file, so the new format's writer does what an overwrite would
have done: once the new file is in place it deletes the old one at exactly the path the old
writer used, logs the file, and touches nothing else - no sweep. The derived library did this
wrong first (a `.libcache` was read first "for one release"), which is why the rule is here.

---

## The sidecar file contract

This is the authoritative list of what the pipeline writes, who may read it, and what
must travel with what. Every row was verified against the path-building code named in
its prose; where this table and a stage document disagree, this table is the one that
was checked.

### Reading the table

Two axes classify every artifact, and both matter:

- **Scope** - per-run or experiment-wide (P1). Content, not naming.
- **Kind** - **product** or **cache**. A product is a phase's output and the only copy
  of what it says; a cache is derivable again from a source that still exists. Products
  go to `--output-dir`, caches to `--work-dir`. The distinction is not academic: a
  cache may be deleted to reclaim disk, and a product may not.

The **Relay** column is the HPC instruction: what an orchestrator must place on a node
before that node's task can run. "with the run" means the file travels alongside its own
run's other artifacts to whichever node processes that run. "every node" means every
node running that task needs a copy, whatever batch it was handed.

| File | Scope / kind | Written by | Read by | Relay |
|---|---|---|---|---|
| `<library-leaf>.blib` (derived library; a `.tsv` source only) | experiment cache | library load, any task | all tasks | ship it, or rebuild locally - it is the finished library in the transfer format, validated by its own `osprey.library_hash` row (P18: a `.libcache` left by the reload cache it replaced is deleted, never read) |
| `<stem>.spectra.bin` | per-run cache | `PerFileScoring` (Stage 2) with `--spectra-cache on` only (the default, `off`, writes none), or `--task SpectraCache` (always) | `PerFileScoring`, `PerFileRescoring`, when it exists; otherwise each reads the data file | with the run, where one was written; otherwise the run's data file |
| `<stem>.demux.spectra.bin` | per-run cache, `--demux auto` on a multiplexed run only | `PerFileScoring` (Stage 2), or `--task SpectraCache`, read demultiplexed from the source | `PerFileScoring`, `PerFileRescoring`, which search it in place of `.spectra.bin` | with the run; it alone suffices while its descriptor matches, and it can be rebuilt only from the source, so keep the source to absorb a demux settings change |
| `<stem>.calibration.json` | per-run product | `PerFileScoring` (Stage 3) | `PerFileScoring`, `FirstPassFDR`, `PerFileRescoring`, `SecondPassFDR` (the extraction parameters in the `.blib`) | with the run, to every leg |
| `<stem>.scores.parquet`, stub | per-run product: scalar columns, `fragment_coelution_sum` and the run's own calibrated `score`, `run_precursor_q`, `run_peptide_q` and (`--protein-boost best`) `protein_best`, no identity or other feature columns; footer `osprey.feature_columns=stub`; stamped with the model key. The run's only first-pass scores file: its first-pass records, read by `FdrScoresSidecar.ReadRecords` / `TryRead` / `Pass1Available` | `PerFileScoring` (Stage 4, after the run's own model is trained) | `FirstPassFDR` (the reduce, which refuses a run without it); `PerFileRescoring` | with the run |
| `<stem>.features.parquet` (`--keep-scores-parquet`, or `--training-export`, which implies it) | per-run product: the full scores layout, every scalar and feature column, checkpointed before the model is trained; stamped with the feature key | `PerFileScoring` (Stage 4) | `PerFileScoring` itself, to re-train a run's model after a model-setting change without re-extracting (`--task FirstPass`); `PerFileRescoring`, for the unmoved rows of `<stem>.features-reconciled.parquet` when feature writing is on | only with feature writing on |
| `<stem>.1st-pass.model.json`, per run | per-run product: the run's own model, calibration map and protein-best floor, and the feature that scores the run when the model safeguard fell back; stamped with the model key | `PerFileScoring` (Stage 4) | `PerFileRescoring`, which scores the run's moved rows with it; `FirstPassFDR` (its stamp only, the run's completeness) | with the run |
| `<stem>.features-reconciled.parquet` (feature writing on) | per-run product: the full layout of the run's second-pass rows, the reconciled counterpart of `<stem>.features.parquet` (`<stem>.scores-reconciled.parquet` is a stub) | `PerFileRescoring` (Stage 6) | the training export | not needed by `SecondPassFDR` |
| `<stem>.reconciliation.json` | per-run product | `PerFileRescoring` (the run's Stage 6 plan, written just before it is rescored) | `SecondPassFDR` (its stamp only, the run's completeness) | with the run, from the rescore node to `SecondPassFDR` |
| `<blib-stem>.1st-pass.consensus.json` | experiment product | `FirstPassFDR` (end of the consensus pass) | `PerFileRescoring` (every run's plan) | **every node** running `PerFileRescoring` |
| `<blib-stem>.1st-pass.fdr_experiment.bin` | experiment product | `FirstPassFDR` | `PerFileRescoring`, `SecondPassFDR`, `PerFileScoring` (rehydrate) | **every node** |
| `<blib-stem>.1st-pass.retained_base_ids.bin` | experiment product | `FirstPassFDR` (end of the consensus pass) | `PerFileRescoring`, `SecondPassFDR`, `FirstPassFDR` and `PerFileScoring` (resume) | **every node** |
| `<stem>.scores-reconciled.parquet`, stub | per-run product, written for **every** run: the stub layout (scalars, `score`, run q-values, `protein_best`) carrying the run's whole second-pass answer - its second-pass records, which the pass-2 readers of `FdrScoresSidecar` read | `PerFileRescoring` (Stage 6) | `SecondPassFDR` - the join's only row source, one parquet per run; and `PerFileRescoring` itself on its per-run resume arm and for its training export | with the run |
| `<stem>.training.parquet` | per-run product (`--training-export`) | `PerFileRescoring` (Stage 6), in flight or on its export-only arm | terminal: the consumer that trains on it (CarafeSharp) | n/a |
| `<stem>.fragment-mass-errors.json` | per-run product (`--model-diagnostics`) | `PerFileRescoring` (Stage 6), in flight or on its optional-products arm | the report render (`SecondPassFDR`, `--task ModelDiagnostics`), when present and stamped for this analysis | **every node** rendering the report - the JSON alone |
| `<blib-stem>.2nd-pass.fdr_experiment.bin` | experiment product | `SecondPassFDR` | `SecondPassFDR` on a resume | n/a |
| `<blib-stem>.2nd-pass.protein-entrapment.json` | experiment product, written for **every** run whose library has entrapment proteins (removed otherwise) | `SecondPassFDR` (after protein FDR) | `--task ModelDiagnostics` and the pay-later report: the pass-2 protein-group entrapment card, the one diagnostics input made from the protein FDR result, which nothing else stores | n/a |
| `<blib-stem>.1st-pass.model-diagnostics.json` | experiment product (`--model-diagnostics`) | `FirstPassFDR` (pass 1) | `SecondPassFDR`, `--task ModelDiagnostics` | **every node** running `SecondPassFDR` |
| `<blib-stem>.2nd-pass.model-diagnostics.json` | experiment product (`--model-diagnostics`) | `SecondPassFDR` (pass 2) | `--task ModelDiagnostics` | n/a |
| `<blib-stem>.model-diagnostics.html` | experiment **cache** (`--model-diagnostics`) | the render step, at the end of whichever phase or task last wrote a diagnostics JSON | terminal | n/a |
| `<output>.blib` | experiment product (terminal) | `SecondPassFDR` | Skyline | n/a |

No row lists a validity record, because none is a separate file. Every product above
carries its own validity stamp inside itself (see "Validity stamps live inside the artifact"
below), and the two caches validate themselves: `.spectra.bin` from its header as it always
has, the derived `<library-leaf>.blib` from its `LibMetadata` row `osprey.library_hash`, the
library's composition hash plus the blib reader's term. A node that has the artifact has its
stamp; there is nothing else to stage.

Nothing else is part of this contract. The `--fdrbench` pairing manifests and the
peptide-trace dumps are side channels: no task reads them, nothing relays them, and
removing one changes no result. Do not add a pipeline dependency on any of them.

The `--model-diagnostics` artifacts are **not** in that category, which is easy to assume
from the flag name. `.1st-pass.model-diagnostics.json` is a real cross-task, cross-process
hand-off - `FirstPassFDR` writes the fully-built pass-1 data model to it because the pass-1
pool and trained model are gone by the time `SecondPassFDR` runs, and `SecondPassFDR` reads
it to render one page with both passes. An HPC orchestrator that omits it from the
`SecondPassFDR` node loses the pass-1 half of the report.

**The two JSONs are products; the HTML is a cache.** Each pass writes its own file when
that pass ends and never revisits the other's (P11/P12), so the pass qualifier in the name
is part of the contract: `.1st-pass.` is whole as soon as `FirstPassFDR` finishes, and the absence
of `.2nd-pass.` means the second pass has not run rather than that it had nothing to say
(P13). The page is a pure projection of whichever JSONs exist, so it is the one artifact
here that is always overwritten - re-rendering cannot lose information, which is exactly
what a cache is and a product is not.

That leaves one thing unresolved, and it is recorded here rather than glossed: the page is
**still** a declared output of `SecondPassFdrTask`. A declared output's presence is evidence
its task completed, so "the HTML is always re-rendered" and "the HTML's presence means
`SecondPassFDR` finished" cannot both hold indefinitely. The resolution is to declare
`.2nd-pass.model-diagnostics.json` in its place - completion judged by the product, not by
the view - and it is not done yet.

`.1st-pass.model-diagnostics.json` used to be a single `.model-diagnostics.data.json` that
`SecondPassFDR` **deleted once consumed**. That one line is why a finished run could not
re-render its own report, and why `--task ModelDiagnostics` re-ran the pipeline to rebuild
what it had just discarded - materialising the survivor pool to describe a cohort it was
only being asked to report on. Retaining and splitting it is what makes that task a render.

### Rows that are not what they look like

**`<stem>.spectra.bin` is a cache until it is not.** It is rebuildable by re-parsing the
source, which makes it a cache. But the supported way to halve a large cohort's disk is
to stage the raw data, build the caches, and delete the sources - and after that this
file is the only copy of the run, and deleting it loses the run. Prune spectra caches
only where the source is still on disk.

**A run's second-pass records have one writer.** They live in its
reconciled stub `<stem>.scores-reconciled.parquet` (until per-run first-pass models, in
`<stem>.2nd-pass.fdr_scores.bin`, which is no longer written). `PerFileRescoring`'s pass-2
per-run worker writes them for every run - a run Stage 6 had no work for as well as one it
re-scored (#4665).
It is stamped with the worker's *own* task and key - the artifact belongs to the task that
produced it, so it must be invalidated by whatever invalidates that task. Stamping
`SecondPassFDR`'s key at production time would leave a file that outlives the inputs it was
computed from, which is the one staleness a resume cannot detect by looking. `SecondPassFDR`
used to write it too - for `transfer`, for a run the worker had not answered, and from the pool
when nothing was re-scored - and writes no per-run file now.

`SecondPassFDR` checks that every run's stub is the worker's current answer before it folds
any (`Pass2FdrSidecar.RequireWorkerAnswers`), and refuses the run otherwise. The test is
whether the embedded stamp names `PerFileRescoring` and this build's version and matches the
stamp of the run's plan beside it (`Pass2FdrSidecar.HasWorkerStamp`) - never a
re-derivation of that task's key, which it deliberately does not compare. The stamp already
says who wrote the binary, which is the whole point of stamping it. Recomputing the producer's
key from the consumer's process was tried and failed exactly where it mattered:
`PerFileRescoreTask.ValidityKey` folds in a per-leg flag, so a `--task SecondPassFDR`
process and a `--task PerFileRescoring` process compute *different* keys for the same
task; in an HPC chain the check said "not valid", Stage 7 concluded no worker had run, and
it rewrote every sidecar. **One task cannot reconstruct another task's key from a
different leg, and must not try.** Staleness is still covered, by the task that owns it: if
the worker's inputs changed, `PerFileRescoring`'s own validity fails, the driver re-runs
it, and it rewrites the binary - and with it the stamp, in the same commit. A stamp that
survives is one whose producer was legitimately skipped as already done.

**`<stem>.calibration.json` is read by the join before the rescore, not just the rescore.**
Besides RT calibration for Stage 6, it carries the isolation-scheme windows that give the
gap-fill m/z filter its per-run coverage, and `FirstPassFDR` plans the cross-run consensus
from its RT calibration. When loading staged scores, `FirstPassFDR` and `PerFileRescoring`
stop if a run's file is missing or unreadable. The file must record the calibration
outcome. An unsuccessful fit is valid. A successful fit requires the RT model.
`SecondPassFDR` consumes the completed plan, and reads the file only for its mass calibrations:
the `.blib` records the m/z window each run's chromatograms were extracted with
([13-blib-output-schema](13-blib-output-schema.md)). It checks every run's file before the join.

**A per-run plan is a per-run product, and nothing cross-run rides in it.** Each run's
`<stem>.reconciliation.json` holds that run's actions, gap-fill targets and refined
calibration, written by `PerFileRescoring` the moment it plans the run and under the stamp
the run's reconciled parquet will carry, so the plan is part of the run's "done" predicate
(P14). Everything a plan reads from outside its run - the consensus retention times and the
two sets of precursors that passed somewhere in the experiment - is computed once by
`FirstPassFDR` and written once, as `<blib-stem>.1st-pass.consensus.json`. The plans used to
be made in `FirstPassFDR` too, a second pass over every run in the one node every HPC run
waits for: 42 minutes of it on the 446-run CHS cohort, for work that reads one run at a
time.

**Validity stamps live inside the artifact, one per artifact.** Each durable product
carries one stamp, `osprey-validity/1;task=<Task>;version=<OspreyVersion.Current>;key=<validity key>`,
written in the same `SimpleFileSaver` commit as its content: a parquet footer entry, the first
property of a JSON document, the opening comment of the HTML report, a row of the blib's
metadata table, or a trailer after a binary sidecar's records (the bytes are
[14-intermediate-files](14-intermediate-files.md), section 8). Reuse requires the stamp to
be current - same task, same build, same key (`ArtifactStamp.IsCurrent`) - and a missing
file has no stamp, so one read answers both P8's question and P9's. The stamp cannot
outlive its output or be written over a stale one, which is what the separate
`<output>.<TaskName>.osprey.task` file it replaced could do. Old directories holding only
those files read as stale and recompute; they were written by another build anyway.

### Where blib-named experiment-wide artifacts live

This rule governs every experiment-wide artifact: `fdr_experiment.bin` for both passes,
`retained_base_ids.bin` and `consensus.json`.

A blib-named artifact takes its **name** from the output blib and its **directory**
from the same resolution the per-run sidecars use - `ArtifactPaths.ResolveOutputDir` off
any input or scores-parquet path of the analysis. Both halves are deliberate, and
getting either wrong breaks the HPC chain rather than the single-process run:

- The **name** must come from the blib because the blib is what names the analysis, and
  two analyses sharing an output directory must not collide.
- The **directory** must not come from the blib, because the blib's directory is not
  stable across phases. Every distributed `--task` invocation runs in its own working
  directory with the same relative `-o output.blib`, so a file placed beside the blib is
  written by one phase into a directory the next phase never looks in.

That is not a hypothetical failure. The first version of this resolution did place the
file beside the blib, and the HPC leg of the regression gate caught it: the second phase
wrote its first-pass experiment sidecar into its own phase directory, and the third
phase looked beside its own blib and found nothing.

### Artifacts that must relay together

The experiment-wide artifacts answer questions a node cannot answer alone, and shipping a
node its runs without them produces a node that either fails fast or - worse - proceeds on a
default:

- `<blib-stem>.1st-pass.fdr_experiment.bin` carries the experiment-scope q-values every
  downstream pass reads. A `PerFileRescoring` or `SecondPassFDR` node without it cannot
  reconstruct them, because they are a function of all runs.
- `<blib-stem>.1st-pass.consensus.json` and `<blib-stem>.1st-pass.retained_base_ids.bin`
  carry what every run's plan is made from (Boundary 2 -> 3 below).

Ship them to every node running either task. **Their failure behaviour differs, and not
every case fails safely:**

- A missing `<blib-stem>.1st-pass.fdr_experiment.bin` stops the second pass
  (`Pass2FdrSidecar.RequireTransferExperimentSidecar`; see
  [12-second-pass-fdr](12-second-pass-fdr.md), "Fail-fast"), and a missing consensus or
  retained summary stops `PerFileRescoring`. That is the behaviour to copy.
- An unreadable `<blib-stem>.1st-pass.fdr_experiment.bin` does **not** abort. First-pass
  compaction logs `[ERROR] First-pass compaction: failed to read the experiment-scope FDR
  sidecar`, sets a non-zero exit code, and **the run continues** - with a different
  retained set, finishing success-shaped hours later. On a large cohort that is a wrong
  answer that looks like a right one.

So this is not a hazard the orchestrator can be trusted to avoid; a task handed an
incomplete relay must refuse to proceed, and the second case does not yet. Treat the
current behaviour as a defect to fix, not a contract to preserve - and until it is fixed,
check the exit code, because the log line is the only other signal.


## Directory resolution

Every artifact path is resolved through `ArtifactPaths`, so redirection applies uniformly
rather than one writer at a time. Two process-wide settings decide where things land,
both defaulting to "beside the input file":

| Setting | Sets | Holds |
|---|---|---|
| `--output-dir` | `ArtifactPaths.OutputDir` | products: scores parquet, calibration JSON, FDR sidecars, reconciliation JSON |
| `--cache-dir` | `ArtifactPaths.CacheDir` | caches: `.spectra.bin`, the derived `<library-leaf>.blib` |
| `--work-dir` | both | the single-flag form |

This is the product/cache split from the contract table made operational. `ResolveOutputDir`
returns `OutputDir` when set and the input's own directory otherwise. `ResolveCacheDir`
prefers an explicit `CacheDir`, falls back to the data file's own directory when that is
writable - probed once and memoized - and otherwise to `OutputDir`. A cache is
settings-independent, which is what lets several analyses share one `--cache-dir` and
reuse a single parse of the raw data.

Reaching for the input file's directory rather than a resolved one is the recurring bug
in this area: it works in a single-process run, where they coincide, and diverges the
moment anyone passes `--output-dir`.

### Identity does not name the directory

Every hash that decides artifact reuse excludes paths, with one exception noted at the end
of this section. `LibraryIdentityHash`
takes the library's file *name*, size and mtime and drops the directory, so the same
library identifies identically across implementations, operating systems, and node-local
versus shared mounts - drive-letter case, slash direction, and relative-versus-absolute
spelling all stop mattering. `ReconciliationParameterHash` names sorted, deduplicated file
*stems* rather than paths, for the same reason and with the ordering removed too, so the
hash cannot depend on the order files were passed on the command line.

The consequence is that **a completed run is relocatable**. Its artifacts can be moved,
copied, or hard-linked into a new output directory and remain valid, because their
identity does not record where they used to be. External tooling relies on this to adopt a
prior run's expensive Stage 1-4 output instead of recomputing it - see
`ai/docs/osprey-run-layout.md` for the runner parameter that does so. That relocatability
is a property of the hashes, and any change that folds a directory into one of them
removes it for every run.

**Two user-supplied paths reach artifact identity, and both defeat relocation for the
runs that use them.** `--decoy-pairing-manifest` enters `SearchParameterHash` verbatim and
unnormalised - the user's own spelling, relative or absolute. `OSPREY_PICK_LDA_MODEL`
enters the *base* key through the peak-pick suffix, so it is inherited by all four tasks:
moving, renaming, or per-node-mounting that model JSON invalidates every artifact's
validity stamp in the tree and silently stops `-LinkFrom` adoption. A cohort using either therefore
*does* invalidate when it moves, which is why relocating such a dataset needs a junction
restoring the original path rather than a re-run. Everything else in this section holds
regardless, and adding a third path to a hash would narrow it further.

A warm resume across builds is a separate matter, and the answer is that it does not
happen: **a version change always invalidates.** Every artifact's stamp records
`OspreyVersion.Current` (`YEAR.ORDINAL.BRANCH.DOY`), and `ArtifactStamp.IsCurrent` requires
it to equal this build's, so re-invoking yesterday's command line against yesterday's output
directory with a new build recomputes everything that build would write. This closes a gap:
the `.osprey.task` file the stamp replaced recorded `version` as provenance and never compared
it, so a key match alone reused every task across a build with different scoring - the
under-inclusive outcome P15 calls the dangerous direction. `OSPREY_VERSION_OVERRIDE` pins
the version and is the deliberate developer escape hatch for reusing artifacts across builds.

---

## Validity and resume

### What the key is made of, and why it decides correctness

Each task composes its own key: a base of search parameters, library identity and the
peak-pick arm, plus per-task additions. A key may fold in a per-leg term, and then a
`SecondPassFDR` process and a `PerFileRescoring` process compute different keys for the
same task - the asymmetry the who-wrote-it rule above (task and version, not key) exists
to work around. (The library-fragment release term was the one that did, until its
`OSPREY_RELEASE_LIBRARY_FRAGMENTS=0` opt-out was retired.)
**The exact composition, and the defect each component was added to prevent, is
invalidation mechanics and lives in [14-intermediate-files](14-intermediate-files.md).**

What belongs here is why that list matters: correctness under resume rests entirely on
those keys being exhaustive, because nothing cascades. Read the list in 14 as the worked
example of P15's asymmetry - every entry was added after an under-inclusive key reused
something it should not have, and none would have cost more than a recompute if it had
turned out to be unnecessary.

The build stamp is likewise 14's: reuse requires an exact match on all four components of
`YEAR.ORDINAL.BRANCH.DOY`, because a cache from another build may carry different scoring.
On the resume path a mismatch makes the artifact stale and it is recomputed; where a scores
parquet's footer is checked directly (`ParquetScoreCache.ValidateScoresParquetGroup`) it is
a hard failure rather than a warning.

### Resume is a forward scan

The driver walks the four tasks in order and, for each one that is included, skips it when
every declared output carries an embedded stamp current for that output's key
(`PipelineContext.CanRehydrate`; a missing output has no stamp). Otherwise it runs the
task, and each output carries its stamp from the moment it lands - the driver itself writes
nothing. An output's key is its task's key (`OspreyTask.OutputValidityKey`),
except for an optional product that keys on more (P17). Today that is only the training
export: each run's export adds the export settings and the identities of that run's inputs
to `PerFileRescoring`'s key.

Two details are easy to get wrong:

- **Skipping is per task, on that task's own key.** There is no cascade that invalidates
  downstream artifacts when an upstream task re-runs. This is safe because the pipeline is
  deterministic: a task re-run under an unchanged key writes the same bytes, so a
  downstream artifact stamped with a matching key is still describing the right input.
  Correctness therefore rests entirely on keys being exhaustive, which is why the table
  above exists.
- **Nothing is cleared before a recompute, and nothing is stamped after it.** A stale
  artifact is simply overwritten, and a crash mid-write leaves the previous file or none
  (P8) - either way a file whose stamp is not current. Because the driver never writes, it
  cannot re-certify a stale file. The separate `.osprey.task` files did need both steps: the
  driver stamped every declared output that merely existed after a task returned, so each
  task had to delete stale records before recomputing, at a granularity that differed by task
  (the joins at the start of `Run`, the fan-out tasks per run, so as not to wipe the per-run
  records their within-task skip relied on). All of that is gone with the files.

A task that deliberately returns "stop here" at an HPC boundary leaves its outputs exactly
as resumable as one that continues: the stamp went into each output as it was written, so
there is no post-task step for an early exit to skip.

### Per-run guards inside a stage

A stage that has already processed some of its runs resumes per run, not only per task.
The rule for those guards is the one that is easy to get wrong:

> A per-run resume arm must leave the state a fresh run would have left. Skipping the
> work is not the same as producing its result.

`PerFileRescoring` is the worked example. Its per-run guard finds a valid reconciled
parquet and skips re-scoring - but a downstream `SecondPassFDR` in the same process reads
apex and boundary values straight off the in-memory entries, so a guard that only skipped
would leave first-pass retention times in the buffer and ship them in the final `.blib`.
The guard therefore overlays the reconciled values back onto the in-memory entries and
re-sorts them, reproducing the fresh end state in place.

The memory contract applies to the resume arm too. That overlay re-inflates every entry
from the reconciled parquet, so the skip path once rooted the same per-entry arrays the
rescore path does, across every resumed run - reintroducing the O(runs) growth term the
rescore path had already been fixed to avoid. It now releases that payload immediately,
leaving exactly the buffer shape a fresh rescore leaves. A resume path is not exempt from
P6 just because it did no work.

---

## HPC relay checklist

What an orchestrator must place on a node before its task can run. Per-run files travel
with the run they are named for; experiment-wide files go to every node running that
task, whatever batch it was handed.

The general rule, if you remember nothing else: **a fan-out node needs its own runs'
files plus every experiment-wide artifact produced so far.** The checklists below are
that rule made explicit at each boundary.

Four things hold at every boundary and are not repeated in each list:

- **The library, and the `--decoy-pairing-manifest` if the search used one**, go to every
  node of every task. The manifest's path must match the one the search hash was computed
  from, or every artifact on that node invalidates.
- **A fan-out node shipped `<stem>.spectra.bin` gets no data file at all.** Osprey tolerates
  an absent source once the cache exists - the source fingerprint check treats "absent" as
  the documented resume case - so shipping the real mzML would move gigabytes per run to a
  worker that will not read them. Do **not** substitute a 0-byte stub: an empty file makes
  the mzML path reachable, so a cache that is rejected for any reason (version bump,
  truncated footer) is silently replaced by parsing an empty file, and the run finishes
  success-shaped with zero spectra. With the file simply absent, a rejected cache fails
  loudly. A search writes no `.spectra.bin` by default (`--spectra-cache off`), so the cache
  a fan-out node is shipped comes from `--task SpectraCache`, or from a `PerFileScoring`
  node run with `--spectra-cache on`. Without one, the node needs the data file itself -
  a `PerFileRescoring` node as well as a `PerFileScoring` one - and a `PerFileRescoring`
  node given neither fails with the cache error.
- **Pass `--cache-dir` on any `--task` leg whose `--output-dir` differs from the data
  directory.** Such a leg has no raw input path to resolve `.spectra.bin` from, so without
  it the cache is not found and the run fails for want of it (or, where the data file is
  there, reads that again).

- **There are no stamp files to ship.** Every artifact carries its validity stamp inside
  itself, which is how the receiving node learns who produced the file and whether it may
  be reused (P10), so a node needs only the artifacts themselves.
- **Preserve mtime when copying the library.** `LibraryIdentityHash` is file name + size
  + mtime, so a copy tool that stamps a fresh timestamp gives the library a new identity
  and invalidates every artifact on the receiving node - a multi-hour recompute reported
  as a stale cache. Use `robocopy /COPY:DAT`, `rsync -t`, or whatever preserves mtime on
  the cluster.

### Boundary 1 -> 2: `PerFileScoring` to `FirstPassFDR`

The join needs every run's first-pass output, since the experiment-wide q-values are a
function of all runs:

- `<stem>.scores.parquet` (the stub) for **every** run in the cohort
- `<stem>.1st-pass.model.json` for **every** run: the reduce reads only its stamp, with the
  stub's, to know the run's first pass is complete, and refuses every run it is not given
- `<stem>.calibration.json` for **every** run. It also carries the run's row of the report's
  calibration view (`model_diagnostics`), written on every run because only Stage 3 holds the
  calibration matches it is binned from
- the library, and `-i` naming the runs whose parquets it reads

Stage each `.calibration.json` alongside the scores even when the node has no spectra.
Omitting a run's RT calibration can change the cross-run consensus. The join names the
file and exits with a nonzero status if it cannot load it.

When scoring is part of the requested pipeline, a missing calibration makes that run's
scoring outputs incomplete, so scoring can regenerate them. Both full and partial
resume load the calibration for each reused run from the same path the writer used
(`run.1.calibration.json` for `run.1.mzML`). When `FirstPassFDR` or `PerFileRescoring`
needs the run, an unreadable calibration stops the load even if its stamp is current.
A task skipped because its outputs are current does not recheck its inputs.

`<stem>.spectra.bin` does not need to travel - the join reads parquets, not spectra. Leave
any caches on the scoring nodes unless the raw data was deleted after staging, in which
case they are the data and must be preserved.

### Boundary 2 -> 3: `FirstPassFDR` to `PerFileRescoring`

Each rescore node needs its own runs' artifacts plus the experiment-wide set:

Per run, for each run in the node's batch:
- `<stem>.scores.parquet` - the stub: the run's first-pass records and protein-best column
- `<stem>.1st-pass.model.json` - the run's own frozen model and calibration map, which its
  moved rows are scored with
- `<stem>.features.parquet`, with feature writing on (`--keep-scores-parquet`, or
  `--training-export`) only - read for the unmoved rows of `<stem>.features-reconciled.parquet`
- `<stem>.calibration.json` - required before planning, even if no peaks move
- `<stem>.spectra.bin`, with no data file beside it, or the run's data file where no cache
  was written (the default, `--spectra-cache off`) - read by planning as well as the
  rescore: the CWT peak candidates a run's plan re-picks from are not stored in the scores
  parquet but computed from the run's spectra, with its first-pass calibration, for the rows
  the plan would move (#5024)

No `<stem>.reconciliation.json`: the node plans each of its runs from the consensus below
and writes the run's plan itself.

Experiment-wide, to **every** node:
- `<blib-stem>.1st-pass.fdr_experiment.bin`
- `<blib-stem>.1st-pass.consensus.json` - the cross-run consensus every run's plan is made
  from. Its absence is fatal: planning a run without it would write a plan with no
  reconciliation in it.
- `<blib-stem>.1st-pass.retained_base_ids.bin` - the join-wide compaction set, written when
  the consensus pass ends. It is what makes this list one a single-run node can actually run
  on: without it a node would have to survey every run to rebuild the set, which is the
  O(runs) pre-pass P6 forbids. Its absence is FATAL rather than silently
  rebuilt, deliberately - see `ScoringTaskShared.ReadRetainedBaseIds`. Stage 7's
  library-fragment release reads the same file (#4650); it used to fold every run's final
  pool to rebuild the set instead, which is the identical O(runs) pre-pass in different
  clothes - 11 minutes and a 41.5 GB peak on the 446-run CHS cohort of issue #4650, for the
  625,620 base_ids already sitting on disk in that run's 2,502,512-byte summary

There is no analysis-wide model: each run's own `<stem>.1st-pass.model.json` travels with it.

This is the boundary where a missing experiment-wide file does the most damage, because
the node can often proceed without it and produce a plausible wrong answer rather than
failing. Ship the experiment-wide artifacts together or none of them.

With `--training-export`, this node also writes each run's `<stem>.training.parquet` (P17), and
needs nothing more to do it. The export's instrument and collision-energy footer keys come
from the run's data file when that file is on the node. Without it those keys are empty and
the node warns; the rule above against shipping the data file still holds. Each export also
keys on the identities of its run's `.spectra.bin`, `.calibration.json` and
`.scores.parquet` (the file its first-pass records are read from), so relay those with mtimes preserved, as for the library. A copy
with a fresh mtime is a new input, and the node redoes that run's export.

### Boundary 3 -> 4: `PerFileRescoring` to `SecondPassFDR`

The final join needs every run's reconciled output:

Per run, for **every** run in the cohort:
- `<stem>.scores-reconciled.parquet` - the stub carrying the run's second-pass records: the
  pass-2 worker's answer, which this task folds and never recomputes
- `<stem>.reconciliation.json` - written by the rescore node, read here for the gap-fill
  entry ids on the Stage-7 fold. Part of the worker's answer: a run whose plan is missing or
  carries another stamp than its reconciled parquet is refused, like a missing reconciled stub
- `<stem>.calibration.json` - the run's mass calibrations, for the extraction parameters the
  `.blib` records. A missing or unreadable one stops the task before the join

Experiment-wide:
- `<blib-stem>.1st-pass.fdr_experiment.bin`
- `<blib-stem>.1st-pass.retained_base_ids.bin`
- `<blib-stem>.1st-pass.model-diagnostics.json`, when `--model-diagnostics` is on - the
  pass-1 half of the report exists nowhere else by this point
- `<stem>.fragment-mass-errors.json` for every run, when `--model-diagnostics` is on - the
  report's fragment mass-error view, a few kilobytes per run. The JSON is all a rendering node
  needs: the render only reads the summaries, and shows one whose stamp says PerFileRescoring
  wrote it in this summary format for this search, library and run FDR - the terms the
  configuration alone decides. The rest of its key, the identities of the run's
  `.calibration.json` and `.spectra.bin`, is checked only where the summary would be measured: a
  node without those two files (a `--task ModelDiagnostics` node shipped the summaries) never
  measures and keeps what it was given, and a node with them re-measures a summary whose inputs
  were rewritten. A node not shipped the summaries renders the page without the view and says so
  in the view itself

A `SecondPassFDR` node rebuilds each run from these artifacts one at a time and drops it, so
it needs every run's files present but never holds more than one run's rows. The relay list
is therefore the whole cohort's, as it always was; what changed is the node's peak, not its
inputs. The run log says which shape it took - under `--perf-stats`, the route line
`[PATH] second-pass-join: per-run runs=N` - and that line is the evidence, because a resident
pool and a fold produce identical output and differ only in a memory profile.

**One parquet per run, and it is the reconciled one.** `<stem>.scores.parquet` is not an
input to this boundary in any form - not as a fallback, not for a run Stage 6 did no work on.
Stage 6 writes a reconciled parquet for *every* run (P13; `WriteUnchangedReconciled` covers
the no-work run), so a missing one means the write never landed and the run is not finished.
Substituting the Stage 4 file would put 1st-pass boundaries and no gap-fill rows into the
blib for that run from a process that exits 0, which is exactly the ambiguity P13 exists to
remove - so every consumer here **fails** on absence instead. The rule survived one earlier
round as "read the reconciled parquet, Stage 4's only as the per-file fallback"; the fallback
half is retired, and the code carries no path to it.

Not needed: any run's first-pass records (its `<stem>.scores.parquet`). Establishing that is
what issues #4486 and #4665 were for - an orchestrator hands a `SecondPassFDR` node the
per-run second-pass artifacts and the analysis-wide experiment sidecar, and nothing per-run
from the first pass. The one exception is `OSPREY_PASS2_VERIFY_WORKER`, a test instrument.
Under the q-value transfer it recomputes each run's answer, one run at a time, from what the
worker computed it from - the run's `<stem>.1st-pass.model.json`, its
`<stem>.features-reconciled.parquet` and its stub `<stem>.scores.parquet` - and asserts the
reconciled stub against it bit for bit: every re-scored row (a gap-fill, whose score_index
lies past the stub's rows, or a row whose peak differs from its stub row) must carry the run
model's calibrated score of its features, every other row its first-pass score (or, where a
rescore target landed on its first-pass peak bit for bit and the files cannot tell it from an
unmoved row, the run model's score of those same features), and every row
the run q-values the transfer gives those scores (`Pass2FdrSidecar.VerifyTransferFile`).
`SecondPassFdrTask.Inputs` declares those three files only while it is on, and a run that asks
for it without `--keep-scores-parquet`, the only writer of the features, is refused at startup.
`OSPREY_PASS2_QVALUE=transfer` used to be a second: it built each run's score-to-run-q table
here, from every run's copy, and it now does that in the rescore worker.

The worker's stamp is not optional bookkeeping here. It travels inside the reconciled stub's
footer, so it arrives whenever the file does; but a stub that reaches this node without a
stamp naming `PerFileRescoring` and this build - written by another build, say - or whose
plan does not match its stamp is not a current answer, and `SecondPassFDR` stops and names the runs, because it has nothing to
recompute them with (P10).


---

## In flight

**This section is the single list of known deviations from the architecture above**, for
every document in this set. Docs 12, 14 and 15 point here rather than keeping their own,
because a per-document in-flight note is how 15 fell out of step with 00 in the first
place. Items are being settled on branch `Skyline/work/20260901_osprey_firstpass_resume`
and its companion TODOs; each is marked at the point it applies above, so clearing them
after that work merges is a single edit.

The contract above states the **target** in every case. Where today's code does not meet it,
the text says so rather than describing the current shape as though it were the design.

1. **Protein-q split of the experiment-scope FDR sidecar.** This is a P7 and P12 item, not
   a write-once one: `<blib-stem>.1st-pass.fdr_experiment.bin` is written once and never
   mutated, but it is written *late* - after protein FDR - so pass 2's experiment-scope
   product sits in an in-memory accumulator across the whole protein-FDR phase and is lost
   if that phase dies. The target splits it into two immutable files joined on entry_id at
   read time, each written by the phase that computes it: pass 2 writes precursor q,
   peptide q, PEP and aggregate score when pass 2 ends; protein FDR writes protein q when
   protein FDR ends. See "The protein-q split, and the rule behind it" in
   `ai/todos/active/TODO-20260901_osprey_firstpassfdr_resume.md`.

2. ~~**Two experiment-wide artifacts arrive with the fan-out fix.**~~ **LANDED** in
   [#4633](https://github.com/ProteoWizard/pwiz/pull/4633) (`c4921f3d6c`, 2026-09-06).
   `<blib-stem>.1st-pass.retained_base_ids.bin` and the stratum file are both
   written by `FirstPassFDR` at the end of the phase that computes them, and both are now
   carried in the Boundary 2 -> 3 and 3 -> 4 lists above. The count of experiment-wide
   artifacts that must relay together is four.

3. **The bounded-loop shape of `PerFileRescoring`.** The task is still entered with a
   materialised all-runs entry list, and its baseline still carries maps keyed by run whose
   values are per-entry - the `O(runs x entries)` shape P5 and P6 forbid. See "THE TARGET
   SHAPE for --task PerFileRescoring" and its violation table (items 6 and 7,
   `perFileEntries` and `reconciliationActions`) in
   `ai/todos/active/TODO-20260901_osprey_stage5_reload_materialization.md`.

4. ~~**Retiring the resident survivor handoff.**~~ **DONE** 2026-10-10.
   `OSPREY_STAGE6_STREAM_SURVIVORS=0` selected the resident path, where Stage 5's all-runs
   survivor buffer stayed live across the whole Stage 6 rescore instead of being refilled
   one run at a time from each run's `.scores.parquet` and first-pass sidecar. It was removed
   with its `compacted-entries-buffer` token; setting the name now fails at startup. No final
   A/B could be banked: by then the resident arm aborted in Stage 7 on every dataset (an
   experiment-fold scope violation), a breakage nothing saw because no gate ran the arm. The
   committed golden is the oracle. The count check
   the resident reload used to make - compaction's reported survivor count against what the
   rebuild produces - moved into `FirstPassSurvivorLoader`, which sums each run's first load.

   **Stage 7 had the same sibling switch and no longer does.** `OSPREY_STAGE7_STREAM=0`
   selected the resident second-pass join, where `RescoredEntries` held every run's survivors
   instead of rebuilding one run at a time through `StreamFiles`. It was removed on
   2026-09-10 once its A/B was banked - the resident arm passed the whole regression against
   the committed golden at 1e-9 and produced a byte-identical diagnostics report - and
   `ResidentPaths.KNOWN_UNFIXED` shrank from 5 to 4 with it. Setting the name now fails at
   startup. The streamed fold is the only arm an operator can select - the configurations
   that still take the resident fold are named below and do so by their own declaration -
   so "both arms produce identical bytes" is history rather than a standing requirement,
   and the golden is what answers "did streaming change results?" from here on.

   Its removal was earned by first making it a real A/B, which it had not been.
   `CanStreamStage7Join` opened on `!config.ExpectReconciledInput`, a flag only
   `--task SecondPassFDR` sets, so on a straight-through run the switch changed nothing -
   while `SecondPassFdrTask.ValidityKey` appended `;stage7stream=0` regardless, forcing a
   full Stage 7 re-run for a setting that could not change the arm. That term is now the
   question it stood in for: does every run have a `.scores-reconciled.parquet` on disk in
   the survivor-subset shape (`ScoringTaskShared.AllReconciledParquetsCurrent`). Asked of
   the disk, it is route-independent - a straight-through run's Stage 6 has just written
   those parquets - so the cold run, both resume arms and the `--task SecondPassFDR` merge
   all fold run by run.

   The per-run source is not one implementation reached four ways: each arm hands the fold
   the per-file half of the whole-run loop it would otherwise have run
   (`PerFileRescoreTask.BuildRunPerRunSource` / `BuildResumePerRunSource` /
   `BuildStage7PerRunSource`), so run-at-a-time is the same work in the same order as
   all-runs-at-once. That is why the arms are required to produce identical bytes, and why
   an arm is a call-shape change rather than a second algorithm.

   Every pass-2 mode streams. The last that could not was `OSPREY_PASS2_QVALUE=transfer`,
   whose per-file half ran over the whole pool in Stage 7, so
   `ScoringTaskShared.Stage7StreamAdmittedBeforeRescore` declined it on
   `!OspreyEnvironment.Pass2ProteinCompact`; #4665 moved `TransferOneFile` into
   `Pass2PerFileWorker` and the term went with it. The last route into the resident fold,
   `OSPREY_FDR_PROJECTION=0`, was removed on 2026-10-10 with its `projection-off` token, which
   left `ResidentPaths.KNOWN_UNFIXED` empty. The resident fold itself was deleted on 2026-10-11:
   a `--task SecondPassFDR` directory that cannot be folded run by run is refused before any run
   is loaded, and `SecondPassFdrTask.RequireStreamedJoin` fails any other route that arrives
   without a per-run source. On 2026-10-12 the last whole-run builds went too - the one behind
   `RescoredEntries.Value`, which now refuses, the all-runs reconciliation bundle and the
   resident first-pass projection - and with them the token list: `ResidentPaths` and
   `OSPREY_ALLOW_UNFIXED_RESIDENT` no longer exist, and the variable is refused at startup like
   any other unknown `OSPREY_*` name.

   Because nothing in the output distinguishes the arms, the shape that ran is asserted from
   the route line `[PATH] second-pass-join: per-run` rather than inferred -
   `regression.ps1` demands it per leg (the cold run, both resumes, and mode 3's phase 4),
   scoped to the configurations that can actually stream.

5. **Per-run first-pass models - THE first pass.** Every run trains, scores and calibrates its
   own first-pass model in the fan-out, for HRAM and unit resolution alike; the pooled model
   (`FirstPassFDR` training one model from every run's full feature parquet) is retired, with
   `OSPREY_PER_FILE_FDR`. The four file-to-file tasks stay: `PerFileScoring` trains, scores and
   calibrates each run's own model; `FirstPassFDR` is a reduce over the runs' calibrated scores
   with no feature loads, no training and no file lanes; `PerFileRescoring` rescores with the
   run's own frozen model; and `--task FirstPass` (`PerFileScoring` + `FirstPassFDR`) is a
   composite for local iteration only.
   - `PerFileScoring` trains the run's own two-round model (gbdt, the run's own protein-best
     column) from the run's features in memory, after extraction, scores every row out of
     fold, and calibrates it: run precursor q at 1% maps to 0, the median best decoy to -1.
     Its training size is `OSPREY_FIRST_PASS_TRAIN_SIZE` (round 1; round 2 takes two thirds of
     it unless `OSPREY_FIRST_PASS_ROUND2_SIZE` names its own); both change the model key.
   - **The calibration fallback.** A run with no target passing at q 1% anchors 0 on its
     highest-scoring decoy instead (`best-decoy`; the median best decoy still maps to -1). A run
     with no decoys, or none above the median, cannot be calibrated: it is `excluded`, mapped
     order-preserving into a score range below every calibrated run's (about -1e6), so its rows
     win no experiment entry another run has, and its run q-values are unchanged. Each run logs
     `[COUNT] First-pass per-file model [<run>]: calibration anchor <name>`, an excluded run a
     warning, and the timing summary the counts of each. The fallback moves only the experiment
     competition, never a run's own q-values.
   - **The model safeguard** (Percolator's check of its learned direction against its best
     initial one). Before calibrating, each run counts its targets passing run precursor q 1%
     under the model's out-of-fold scores and under each of its FDR features alone, by the same
     competition and conservative q, choosing the best feature by the rule that picks the folds'
     initial direction (`PercolatorTrainer.BestSingleFeature`: higher is better, lowest index on
     a tie). When that feature passes strictly more, the run is scored with the feature instead,
     calibrated the same way (including the `best-decoy` fallback), and its
     `<stem>.1st-pass.model.json` records `FallbackFeature` (index) and `FallbackFeatureName`, so
     `PerFileRescoring` (`RunModelScorer`) scores the run's moved rows with the same feature.
     Each run logs `[COUNT] First-pass per-file model [<run>]: safeguard: model passes N
     target(s) at run q 0.01, best single feature <name> passes M; scored with ...`, and the
     timing summary counts the runs scored by a feature. It matters only for small runs: a run
     of a few hundred detectable precursors passes nothing at q 1% once one out-of-fold decoy
     ranks among its top ~100 targets, which zeroed whole runs of the shifted 3-run Stellar
     subset; no run of the regression datasets falls back. The safeguard is keyed
     (`PercolatorEngine.RUN_MODEL_SAFEGUARD_KEY_TERM`, `;runsafeguard=1`) on the model key and on
     `FirstPassFDR`, `PerFileRescoring` and `SecondPassFDR`, so outputs written before it are not
     adopted.
   - It writes **one** scores file per run: `<stem>.scores.parquet` as a **stub** - the scalar
     columns and `fragment_coelution_sum`, plus `score`, `run_precursor_q` and
     `run_peptide_q`, and no other feature column and no identity columns (readers take
     peptide, charge and decoy from the library by entry_id). Its footer carries
     `osprey.feature_columns=stub`, and it is stamped with the **model key**: the task key plus
     the gbdt model terms plus `;parquet=stubscores`. No `<stem>.1st-pass.fdr_scores.bin` is
     written; the score-file readers (`FdrScoresSidecar.ReadRecords` / `TryRead` /
     `Pass1Available`) read the stub's score columns.
   - With `--keep-scores-parquet` (or `--training-export`, which implies it) it also writes
     `<stem>.features.parquet`, the full former scores layout (every scalar and feature
     column), checkpointed before the model is trained and stamped with the **feature key**
     (the task key alone). Two keys decide the run's validity: a model-setting change re-trains
     the run from its current checkpoint without re-extracting, and a feature change
     re-extracts.
   - `PerFileScoring` also writes each run's `<stem>.1st-pass.model.json`: the final round's
     model (trees or weights per fold, and the standardizer), its calibration map (threshold
     and denominator; the identity when the run could not be calibrated) and, under
     `--protein-boost best`, the floor of its protein-best column, whose per-row values are a
     `protein_best` column of the stub. It carries the model key. There is no analysis-wide
     `<blib-stem>.1st-pass.model.json`.
   - `FirstPassFDR` is the reduce. It requires every run's own current scores and refuses the
     run otherwise; it trains nothing, loads no features, and writes no per-run file, which
     brings it into line with P3's first corollary.
   - `--task FirstPass` runs `PerFileScoring` then `FirstPassFDR` and stops where
     `FirstPassFDR` stops. Its use is local iteration on the model:
     `Run-SeaAd.ps1 -Task FirstPass -LinkFrom <run with checkpoints>` links only each run's
     `.calibration.json` and `.features.parquet` (the Stages 1-4 checkpoint), so
     `PerFileScoring` re-trains every model from its checkpoint and `FirstPassFDR` reduces.
     An HPC chain never needs it.
   - Pass 2: `PerFileRescoring` scores every row it re-scored - moved, gap-filled, CWT, each
     holding its features in memory - with the run's own frozen model, appending the row's
     protein-best value (the floor for an entry the run had no row for), and puts the score
     through the run's calibration map; the features are not kept. An unmoved row carries its
     first-pass score from the stub. `<stem>.scores-reconciled.parquet` takes the stub layout
     (scalars, `score`, run q-values, `protein_best`) and carries the run's whole second-pass
     answer: the transfer runs on the survivors in memory before the write - an unmoved row
     matches its first-pass record bit for bit and keeps its q-values, a moved row is re-mapped
     through the run's own score-to-q table - and every row is written with its pass-2 score
     and run q-values. No `<stem>.2nd-pass.fdr_scores.bin` is written; its readers read the
     reconciled stub, as the first pass's read the stub. With feature writing on the second
     pass's features go to `<stem>.features-reconciled.parquet`, streamed from
     `<stem>.features.parquet`, which is then a required input: `PerFileRescoring` stops at its
     start without it. The training export reads the features files.
     The transfer is the pass-2 mode at every resolution. The DIA-NN reports of `OSPREY_DIANN_REPORTS` are
     derived reports (P16) and are not declared outputs.

   Measured on SEA-AD (82 runs, three at a time on a 30-thread box), against the pooled model:
   98,280 precursors at true FDP 1% against 97,120; the first pass 15,455 s against 14,992 s,
   with `FirstPassFDR` 894 s against 4,337 s; and about 264 MB on disk per run (one file)
   against about 2,184 MB (the 2,026 MB full parquet plus the 158 MB binary).

   The protein-compact second pass, which per-run models had refused, was removed in a
   follow-up, with its stratum, its per-run competition decoys and the stratified competition
   ([12](12-second-pass-fdr.md), "Removed modes").

   **Still to do:** the Model tab of the diagnostics
   report per run; and `--task SecondPass` (`PerFileRescoring` + `SecondPassFDR`).

6. **Whether the 500-run / 64 GB target is met.** It is not yet, and which stage binds is
   itself moving as each is fixed. The two TODOs above carry the current measurements;
   deliberately not restated here, because a number in a contract document is stale the
   week after it is written.

---

## Cross-references

**By stage** - the algorithm deep dives, numbered by pipeline execution order:

| Stage | Docs |
|---|---|
| 1-2 library and mzML | [01-decoy-generation](01-decoy-generation.md) |
| 3 calibration | [04-calibration](04-calibration.md), [05-rt-alignment](05-rt-alignment.md) |
| 4 first-pass search | [02-xcorr-scoring](02-xcorr-scoring.md), [03-spectral-scoring](03-spectral-scoring.md), [06-peak-detection](06-peak-detection.md), [17-vectorization](17-vectorization.md) |
| 5 first-pass FDR | [07-fdr-control](07-fdr-control.md), [08-protein-parsimony](08-protein-parsimony.md), [09-multi-charge-consensus](09-multi-charge-consensus.md), [10-cross-run-reconciliation](10-cross-run-reconciliation.md) |
| 6 rescore | [10-cross-run-reconciliation](10-cross-run-reconciliation.md), [11-boundary-overrides](11-boundary-overrides.md) |
| 7 second-pass FDR and output | [12-second-pass-fdr](12-second-pass-fdr.md), [13-blib-output-schema](13-blib-output-schema.md) |

**By subject** - the documents this one shares a boundary with:

- [14-intermediate-files](14-intermediate-files.md) - the byte formats of every artifact in
  the contract table.
- [15-hpc-scoring-split](15-hpc-scoring-split.md) - the CLI and orchestration mechanics for
  running the split described here.
- [16-determinism](16-determinism.md) - why a task re-run under an unchanged key writes the
  same bytes, which is the property resume correctness rests on.
- [19-testing](19-testing.md) - the gates that hold this contract, including the regression
  mode that asserts a per-node reconciled parquet is byte-identical to the straight-through
  one.
- [20-command-line](20-command-line.md) - every flag, including `--task`, `--work-dir`,
  `--output-dir` and `--cache-dir`.

**How we work on Osprey** - not documentation of the code, and deliberately outside this
tree - lives in `ai/docs`: the test gates and datasets, the run layout and machine paths,
the environment-variable reference, and the workflow scripts that adopt a prior run's
artifacts rather than recomputing them.

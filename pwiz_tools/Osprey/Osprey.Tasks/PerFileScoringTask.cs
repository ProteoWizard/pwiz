/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5) <noreply .at. anthropic.com>
 *
 * Based on osprey (https://github.com/MacCossLab/osprey)
 *   by Michael J. MacCoss, MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using pwiz.Common.Pipeline;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Chromatography;
using pwiz.Osprey.Core;
using pwiz.Osprey.FDR;
using pwiz.Osprey.FDR.ModelDiagnostics;
using pwiz.Osprey.IO;
using pwiz.Osprey.Scoring;
using pwiz.Osprey.Tasks.ModelDiagnostics;

namespace pwiz.Osprey.Tasks
{
    /// <summary>
    /// Per-file first-pass scoring phase: load the spectral library
    /// and generate decoys (Stage 1), then for each input mzML run
    /// the parse + RT calibration + main-search scoring pipeline
    /// (Stages 2-4) to produce a per-file
    /// <c>.scores.parquet</c>. The HPC "first per-file fan-out"
    /// boundary in the <c>Osprey-workflow.html</c> view -- each input
    /// file's Stage 1-4 work is independent of every other file's,
    /// so an HPC scheduler can fan this task out across N nodes and
    /// SecondPassFDR only needs the resulting parquet sidecars.
    ///
    /// Phase A scope: this task is a thin orchestration wrapper that
    /// delegates to AnalysisPipeline's existing private (now
    /// <c>internal</c>) methods (LoadLibrary,
    /// ProcessFile) plus the --task FirstPassFDR / --task SecondPassFDR input
    /// loading paths that share the same per-file collection layout.
    /// The inline Stage 1-4 block from <c>AnalysisPipeline.Run</c>
    /// moved here verbatim; the only changes are LogInfo / LogWarning
    /// / LogError -> ctx.LogInfo etc. and a return-false / set
    /// ctx.ExitCode flow for the early-exit paths the original block
    /// had as <c>return 0</c> / <c>return 1</c>.
    ///
    /// Outputs (FullLibrary, LibraryById, PerFileEntries,
    /// PerFileCalibrations, PerFileIsolationMz, PerFileParquetPaths) are exposed
    /// as instance properties for FirstPassFdrTask + downstream tasks to
    /// consume after this one completes successfully.
    /// </summary>
    internal sealed class PerFileScoringTask : OspreyTask
    {
        // Progress segments one input file's work is divided into for the
        // --parallel-files "[i] p%" aggregate line: read spectra, calibrate RT/mass,
        // score, write the features checkpoint, train the run's own first-pass model, write
        // the stub scores parquet. ProcessFile advances them through
        // MultiProgressReporter.BeginSegment at each phase boundary; off the parallel
        // path those calls are no-ops. Weighted by time: on a SEA-AD file calibration takes
        // ~27 s, coelution scoring ~320 s and the run's model ~160 s. With equal
        // quarters one visible percent of scoring took 4% of its windows, and 27 CHS
        // files sat at 50% together for 287 s.
        private static readonly int[] PROCESS_FILE_SEGMENT_WEIGHTS = { 2, 6, 60, 4, 24, 4 };

        // The segments a run trained again from its features checkpoint opens directly: it is
        // not read, calibrated or scored again.
        private const int SEGMENT_TRAIN = 4;
        private const int SEGMENT_WRITE = 5;

        /// <summary>
        /// This task's name, as a constant so the CLI selector, the validity stamp another
        /// task looks for, and the tests all spell it from here rather than duplicating it.
        /// </summary>
        public const string TASK_NAME = OspreyTaskNames.PER_FILE_SCORING;

        // The key term of a stub scores parquet,
        // with its layout version: 2 names the score column "score" and adds protein_best.
        private const string STUB_PARQUET_KEY_TERM = @";parquet=stubscores2";

        /// <summary>
        /// The largest share of generated decoys that may have no fragment of their own before
        /// the library is refused. A well-annotated library has essentially none; a share this
        /// large means the annotations or fragment numbers are missing, and even 1% of a
        /// million-precursor library is 10,000 targets with no real decoy competition.
        /// </summary>
        public const double MAX_UNUSABLE_DECOY_FRACTION = 0.01;

        public override string Name => TASK_NAME;

        /// <summary>
        /// The Stage 1-4 fan-out worker: each input produces a <c>{stem}.scores.parquet</c>
        /// next to it, no FDR, no blib.
        /// </summary>
        public override bool IsPerFileWorker => true;

        /// <summary>
        /// mzML in, per-file <c>.scores.parquet</c> out: a library, but no <c>--output</c>,
        /// which is accepted and not used.
        /// </summary>
        public override string ValidateSelection(OspreyConfig config)
        {
            if (!config.HasInputFiles)
                return RequiresError(OspreyArgNames.Text(OspreyArgNames.INPUT, @"<mzML...>"));
            if (config.LibrarySource == null)
                return RequiresError(OspreyArgNames.Text(OspreyArgNames.LIBRARY));
            return null;
        }

        /// <summary>
        /// The real output rather than the ignored <c>--output</c> blib path.
        /// </summary>
        public override string DescribeOutput(OspreyConfig config)
        {
            return DescribePerInputOutput(config, ParquetScoreCache.GetScoresPath, ParquetScoreCache.EXT_SCORES,
                config.OutputDir);
        }

        // Stage 1-4 byproducts this task publishes for downstream consumers to
        // pull by type. ScoredEntries is the first milestone of the shared
        // mutable entry buffer (FirstPassFDR and PerFileRescore publish the later
        // CompactedEntries / RescoredEntries milestones of the same backing
        // list); see PipelineByproducts.cs.
        public override IEnumerable<Type> Publishes => new[]
        {
            typeof(FullLibrary), typeof(LibraryById), typeof(PerFileCalibrations),
            typeof(PerFileCalibrationDiagnostics),
            typeof(PerFileIsolationMz), typeof(PerFileParquetPaths),
            typeof(ScoredEntries), typeof(SequencePool),
            // Must be declared, not just published: PipelineContext builds its
            // producer registry from this list, so an undeclared byproduct cannot be
            // lazily materialized and ctx.Get<T> throws UnknownByproductException on a
            // cache miss. Without this entry FdrProjections only resolves because
            // FirstPassFdrTask happens to read ScoredEntries first, which materializes
            // this task and co-publishes both -- an ordering coupling, not a contract.
            typeof(FdrProjections)
        };

        // Outputs reached by downstream tasks through ctx.Demand<PerFileScoringTask>().
        // Defaults are non-null empty collections so callers querying
        // outputs from a not-yet-run task never NPE on the accessor.
        private List<LibraryEntry> _fullLibrary = new List<LibraryEntry>();
        private Dictionary<uint, LibraryEntry> _libraryById = new Dictionary<uint, LibraryEntry>();

        // The validity stamp every per-file output of this run embeds (the parquet in its footer,
        // the calibration JSON as its first property). Set once in Run, before any file is scored.
        private ArtifactStamp _outputStamp;
        // The stamp of each run's own first-pass scores, and the
        // protein membership their column is computed from, built once for every file. Null
        // when the arm is off.
        private ArtifactStamp _ownModelStamp;
        private string _ownModelKey;
        private Lazy<ProteinBestRequest> _ownModelProteinBest;
        private Lazy<ProteinBonusRequest> _ownModelProteinBonus;
        // The ONE pool the run's sidecar readers canonicalize through, held here rather than
        // built per loader so the instance this task's own stub loads use is the instance it
        // publishes. Two pools over the same library would not share a single string.
        private SequencePool _sequencePool = new SequencePool(new Dictionary<uint, LibraryEntry>());
        private List<KeyValuePair<string, List<FdrEntry>>> _perFileEntries
            = new List<KeyValuePair<string, List<FdrEntry>>>();
        private ConcurrentDictionary<string, RTCalibration> _perFileCalibrations
            = new ConcurrentDictionary<string, RTCalibration>();
        // Per-file CAL-view calibration diagnostics for the --model-diagnostics HTML
        // report, keyed by file name in input order (mirrors _perFileCalibrations).
        // Empty on a normal run: only populated on the compute path when
        // config.ModelDiagnostics is on (every run saves the rows to disk regardless).
        // Published as PerFileCalibrationDiagnostics.
        private ConcurrentDictionary<string, ModelDiagnosticsData.CalFileRow> _perFileCalibrationDiagnostics
            = new ConcurrentDictionary<string, ModelDiagnosticsData.CalFileRow>();
        // The per-run mass-error unit ("ppm" / "Th") for the CAL view, recorded from the
        // first calibrated file (identical across files in a run). Null until then;
        // published on PerFileCalibrationDiagnostics. Volatile: written under the parallel
        // per-file fan-out, read once at publish.
        private volatile string _calibrationMassUnit;
        private ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>> _perFileIsolationMz
            = new ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>>();
        private Dictionary<string, string> _perFileParquetPaths
            = new Dictionary<string, string>();
        // The backing fields above are built and mutated ONLY inside this task
        // (during Run / hydration) and published once in FinalizeAndCheck as the
        // FullLibrary / LibraryById / PerFileCalibrations / PerFileParquetPaths /
        // ScoredEntries byproducts; downstream tasks pull them by
        // type via ctx.Get<T>() rather than through producer-typed getters.
        //
        // _perFileEntries stays a live, mutable, shared
        // List<KeyValuePair<string, List<FdrEntry>>>: FirstPassFDR compacts it and
        // PerFileRescore overlays it in place on this one instance (the no-copy
        // hand-off is load-bearing at Astral scale). Its three in-place
        // milestones are the ScoredEntries / CompactedEntries / RescoredEntries
        // byproduct types -- see PipelineByproducts.cs.
        //
        // The FullLibrary byproduct wraps List<LibraryEntry> rather than
        // IReadOnlyList: tightening it would cascade through RunCoelutionScoring /
        // RunFdr / ProteinFdr signatures, out of proportion to the value.

        // Phase B resume surface: the library and every input mzML are
        // read; per-file .scores.parquet + .calibration.json are written.
        // ValidityKey is the default - the search and library hashes, plus
        // the peak-pick arm the base key carries - and the recorded features.
        // The pick belongs to THIS stage - it chooses which candidate peak each
        // precursor's row describes - so a re-run under a different pick model
        // must not adopt these parquets.
        //
        // The data file is declared as the input it is, and a node that holds only its
        // <stem>.spectra.bin satisfies it: the cache stands in for an absent source (doc 00,
        // "HPC relay checklist"), so a harness ships the cache in its place.
        public override IEnumerable<string> Inputs(PipelineContext ctx)
        {
            foreach (string libraryInput in ScoringTaskShared.LibraryInputs(ctx.Config))
                yield return libraryInput;
            if (ctx.Config.InputFiles != null)
                foreach (var input in ctx.Config.InputFiles)
                    yield return input;
        }

        /// <summary>
        /// The default key and the recorded-feature term: the scores parquet holds a column for
        /// each recorded feature only, so a run that needs a feature these scores lack (a wider
        /// mask, or OSPREY_RECORD_ALL_FEATURES=1) must score again rather than adopt them. Empty
        /// under the default mask (<see cref="PinFeatureSelection.RecordedFeaturesValidityKeySuffix"/>).
        /// </summary>
        public override string ValidityKey(PipelineContext ctx)
        {
            return base.ValidityKey(ctx) + PinFeatureMask.For(ctx.Config).RecordedFeaturesValidityKeySuffix()
                // Whether the parquets carry the reference XIC, which only the training export reads.
                + ParquetScoreCache.ReferenceXicValidityKeySuffix(ctx.Config);
        }


        /// <summary>
        /// The key of a run's own first-pass scores: this task's key, which covers the features,
        /// plus every setting that changes the model trained on them. Like the parquet's key it
        /// names no cohort (doc 00, P4), so a run's scores survive rebatching.
        /// </summary>
        public string OwnModelValidityKey(PipelineContext ctx)
        {
            return ValidityKey(ctx) + ModelKeyTerms(ctx.Config);
        }

        /// <summary>
        /// The settings that change a run's own first-pass model, as the terms FirstPassFDR keys
        /// the global model with: the training sample, the FDR features and the classifier, and the
        /// safeguard that can score a run with a single feature in its model's place. Not
        /// the cohort or the second-pass terms, which the run's model does not depend on.
        /// </summary>
        private static string ModelKeyTerms(OspreyConfig config)
        {
            return OspreyEnvironment.TrainSampleValidityKeySuffix()
                   + PinFeatureMask.For(config).ValidityKeySuffix()
                   + PercolatorEngine.RUN_MODEL_SAFEGUARD_KEY_TERM
                   + PercolatorEngine.GbdtValidityKeySuffix(config);
        }

        public override IEnumerable<string> Outputs(PipelineContext ctx)
        {
            if (ctx.Config.InputFiles == null) yield break;
            foreach (var input in ctx.Config.InputFiles)
            {
                foreach (var output in OutputsForInput(input, ctx.Config))
                    yield return output;
            }
        }

        /// <summary>
        /// The scores parquet is a stub that holds the run's
        /// own first-pass scores, so it carries the model key - this task's key plus every setting
        /// that changes the model - and <see cref="STUB_PARQUET_KEY_TERM"/>, which no run that needs
        /// the features ever expects. The calibration and the features checkpoint carry the task
        /// key: a model change re-trains a run from its current checkpoint, and a feature change
        /// scores the run again.
        /// </summary>
        public override string OutputValidityKey(PipelineContext ctx, string taskKey, string output)
        {
            if (output.EndsWith(ParquetScoreCache.EXT_SCORES, StringComparison.Ordinal))
                return taskKey + ModelKeyTerms(ctx.Config) + STUB_PARQUET_KEY_TERM;
            // The run's own model file holds what the model settings trained.
            if (output.EndsWith(FirstPassModelIO.EXT_MODEL, StringComparison.Ordinal))
                return taskKey + ModelKeyTerms(ctx.Config);
            return taskKey;
        }

        /// <summary>
        /// Whether a run's own first-pass scores are on disk and current for this analysis: its
        /// stub scores parquet, under the model key, and the model file its second pass scores
        /// moved rows with. What <c>FirstPassFDR</c> asks of every run before it reduces them.
        /// </summary>
        public bool OwnScoresCurrent(string inputFile, PipelineContext ctx)
        {
            string scoresPath = ParquetScoreCache.GetScoresPath(inputFile);
            string modelKey = OwnModelValidityKey(ctx);
            return ArtifactValidity.IsCurrent(scoresPath, Name, modelKey + STUB_PARQUET_KEY_TERM) &&
                   ParquetScoreCache.HasScores(scoresPath) &&
                   ArtifactValidity.IsCurrent(FirstPassModelIO.RunModelPathFor(inputFile), Name, modelKey);
        }

        /// <summary>
        /// Whether this run writes each run's features checkpoint (<c>&lt;stem&gt;.features.parquet</c>),
        /// and PerFileRescoring its second-pass counterpart: with <c>--keep-scores-parquet</c>, which
        /// lets <c>--task FirstPass</c> train the models again from it without scoring the runs
        /// again, and with the training export, which reads its rows from the features files.
        /// </summary>
        public static bool WritesFeaturesCheckpoint(OspreyConfig config)
        {
            return config.KeepScoresParquet || (config.TrainingExport.Enabled && !config.DiagnosticsOnly);
        }

        /// <summary>The outputs this task writes for one input file.</summary>
        private static IEnumerable<string> OutputsForInput(string input, OspreyConfig config)
        {
            yield return CalibrationIO.CalibrationPathForInput(input, ArtifactPaths.ResolveOutputDir(input));
            yield return ParquetScoreCache.GetScoresPath(input);
            // The run's own first-pass model, which its second pass scores moved rows with.
            yield return FirstPassModelIO.RunModelPathFor(input);
            if (WritesFeaturesCheckpoint(config))
                yield return ParquetScoreCache.GetFeaturesPath(input);
        }

        public override bool Run(PipelineContext ctx)
        {
            // Compute path (Stages 1-4): load the library and score every
            // input mzML from spectra. The worker-mode disk-load counterpart
            // (--input-scores) lives in Rehydrate; the driver reaches this task
            // here only in the non---input-scores modes (where computing from
            // spectra is right), and a worker-mode consumer materializes it via
            // ctx.Demand, which routes to Rehydrate.
            var config = ctx.Config;

            // Stage 1: Load library + generate/pair decoys, then build the
            // full target+decoy library and its by-id lookup.
            if (!LoadLibraryAndDecoys(config, out var fullLibrary, ctx))
                return false;

            // Stage 2-4: Per-file calibration + coelution scoring
            // Process files in parallel when multiple files are provided.
            var perFileEntries = new List<KeyValuePair<string, List<FdrEntry>>>();
            // Per-file RT calibration handles harvested by ProcessFile so
            // Stage 6 reconciliation has the live RTCalibration objects.
            var perFileCalibrations = new ConcurrentDictionary<string, RTCalibration>();
            // Per-file isolation-window m/z intervals harvested alongside the
            // calibration so Stage 6 gap-fill filters candidates by isolation
            // coverage (essential for GPF datasets with disjoint m/z ranges).
            var perFileIsolationMz = new ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>>();
            // fileName -> .scores.parquet path, populated below so the later stages
            // can find each file's scores.
            var perFileParquetPaths = new Dictionary<string, string>();
            // Decouple scoring from FirstPassFDR (issue #4355): during the scoring
            // loop below we record ONLY each scored file's name, in original
            // input order (by fileIdx -- the parallel branch re-collects by
            // input index, the sequential branch appends in that same order),
            // and defer materializing its FdrEntry stubs
            // until after the loop -- reloading them from the just-written
            // .scores.parquet. Retaining every file's stub buffer while the
            // ~20 GB per-file scoring transient is live is what OOMs a large
            // straight-through run; deferring holds the scoring peak to
            // library + one file's transient (flat in file count).
            var scoredFileNames = new List<string>();

            int nFiles = config.InputFiles.Count;

            // Pre-compute the parquet footer metadata ONCE, against the
            // unmutated outer config. ProcessFile clones the config per
            // file and mutates FragmentTolerance during MS2 calibration,
            // so reading config.Identity.SearchParameterHash() inside ProcessFile
            // would produce a hash that the --input-scores validator would
            // not recognize. Built unconditionally because the later stages
            // read the per-file .scores.parquet from disk -- matches Rust's
            // end-to-end behavior, which always writes the parquet sidecar
            // regardless of --task PerFileScoring.
            string validityKey = ValidityKey(ctx);
            _outputStamp = OspreyVersion.Stamp(Name, validityKey);
            var parquetFooterMetadata = ParquetScoreCache.WithStamp(new Dictionary<string, string>
            {
                { @"osprey.version", OspreyVersion.Current },
                { @"osprey.search_hash", config.Identity.SearchParameterHash() },
                { @"osprey.library_hash", config.Identity.LibraryIdentityHash() },
                { ParquetScoreCache.META_RECONCILED, @"false" },
                { ParquetScoreCache.META_XIC_FRAGMENTS, ParquetScoreCache.XicFragmentsText(config.Scoring.XicFragments) },
            }, _outputStamp);
            _ownModelKey = OwnModelValidityKey(ctx);
            _ownModelStamp = OspreyVersion.Stamp(Name, _ownModelKey);
            _ownModelProteinBest = new Lazy<ProteinBestRequest>(
                () => FirstPassFdrTask.BuildProteinBestRequest(config, fullLibrary, null));
            _ownModelProteinBonus = new Lazy<ProteinBonusRequest>(
                () => FirstPassFdrTask.BuildProteinBonusRequest(config, fullLibrary));

            // Resolve how many input files score concurrently for this invocation
            // (--parallel-files-scoring, else --parallel-files, the OSPREY_MAX_PARALLEL_FILES
            // back-compat cap, free RAM, and core count) in the one shared place. Stored on the
            // per-run RunPlan (driver-owned run state), not on the parsed
            // OspreyConfig; ProcessFile reads it to divide the inner main-search
            // thread budget and avoid oversubscription.
            int effectiveParallelism = ResolveFileParallelism(config, FileStage.Scoring, nFiles, ctx.LogInfo);
            ctx.RunPlan.ScoringFileParallelism = effectiveParallelism;

            // A scoped profile (Profile-Osprey.ps1 -ScopeToMainSearch) collects from here to
            // the end of the per-file loop: every file's spectra load, calibration, scoring and
            // parquet write, but not the library load and decoy generation above, which a
            // process pays once however many files it scores. A no-op without a profiler.
            ProfilerHooks.StartMeasure();
            var swAllFiles = Stopwatch.StartNew();
            // Unless the run writes spectra caches, read the files that have none ahead of the lanes
            // that score them.
            ScoringTaskShared.StartPrefetch(config.InputFiles, effectiveParallelism, ctx);
            try
            {
                if (nFiles == 1)
                {
                    // Single file: process directly (no parallel overhead)
                    string inputFile = config.InputFiles[0];
                    string fileName = Path.GetFileNameWithoutExtension(inputFile);
                    var fileResult = ScoreOrLoadForFile(
                        inputFile, fileName, 0, 1,
                        fullLibrary, config, parquetFooterMetadata,
                        perFileCalibrations, perFileIsolationMz, validityKey, ctx);
                    if (fileResult != null)
                        scoredFileNames.Add(fileName);
                    // Single-file scoring memory boundary. The pre-GC line's working_set
                    // peak is the in-scoring high-water mark (the ~tens-of-GB envelope one
                    // file's Stage 1-4 needs); the forced-GC line is the PERSISTENT set that
                    // survives -- the two together separate transient scoring buffers from
                    // genuinely retained structure ("why does one file need so much, and
                    // what is actually held"). When a dotMemory session is attached
                    // (Profile-Osprey.ps1 -MemoryProfile) the forced-GC probe also captures a
                    // retention snapshot here. Zero cost when OSPREY_LOG_MEMORY is unset; the
                    // multi-file batch never takes this single-file branch.
                    ProfilerHooks.LogMemoryStatsIfEnabled(ctx, @"single file scored (pre-GC)");
                    ProfilerHooks.LogManagedHeapAfterGcIfEnabled(ctx, @"perfile-scored-live",
                        string.Format(@"(post-GC, after scoring {0})", fileName));
                }
                else if (effectiveParallelism == 1)
                {
                    // Strictly sequential: one file at a time (the default, or an
                    // explicit --parallel-files 1 / OSPREY_MAX_PARALLEL_FILES=1).
                    // Matches the memory envelope of the single-file path while
                    // still sharing the library load -- the safe choice for 3-file
                    // Astral runs that would OOM in parallel.
                    for (int fileIdx = 0; fileIdx < config.InputFiles.Count; fileIdx++)
                    {
                        string inputFile = config.InputFiles[fileIdx];
                        string fileName = Path.GetFileNameWithoutExtension(inputFile);
                        var fileResult = ScoreOrLoadForFile(
                            inputFile, fileName, fileIdx, config.InputFiles.Count,
                            fullLibrary, config, parquetFooterMetadata,
                            perFileCalibrations, perFileIsolationMz, validityKey, ctx);
                        if (fileResult != null)
                            scoredFileNames.Add(fileName);
                        ProfilerHooks.LogMemoryStatsIfEnabled(ctx,
                            string.Format(@"scored file {0}/{1}", fileIdx + 1, config.InputFiles.Count));
                    }
                }
                else
                {
                    // Multiple files in parallel, bounded by the resolved
                    // concurrent-file count (see ResolveFileParallelism), handed out one at a
                    // time in input order so a lane that finishes takes the next file.
                    var fileResults = new ConcurrentDictionary<int, string>();
                    // Legend mapping each aggregate-line slot to its input file, printed once
                    // before the concurrent "[i] p%" line starts -- mirrors Skyline's numbered
                    // file list above its multi-file import progress, so a reader can tell which
                    // file each [i] is. Uses the same [i] token as the aggregate line.
                    ctx.LogInfo(string.Format(OspreyTasksResources.PerFileScoringTask_Run_Scoring__0__files_in_parallel_, config.InputFiles.Count));
                    for (int legendIdx = 0; legendIdx < config.InputFiles.Count; legendIdx++)
                        ctx.LogInfo(TextUtil.GetIndentation(1) + string.Format(@"{0}. {1}", legendIdx + 1, config.InputFiles[legendIdx]));

                    // Collapse the concurrent per-file progress onto a single throttled
                    // "[i] p%" aggregate line, and buffer each file's narrative so its
                    // block flushes contiguously on completion rather than interleaving
                    // with the other files' lines. Each file is one BeginFile scope; the
                    // PROCESS_FILE_SEGMENT_WEIGHTS phases inside ProcessFile drive its percent.
                    var multi = new MultiProgressReporter();
                    OrderedFileLanes.For(config.InputFiles.Count, effectiveParallelism, fileIdx =>
                    {
                        string inputFile = config.InputFiles[fileIdx];
                        string fileName = Path.GetFileNameWithoutExtension(inputFile);
                        using (multi.BeginFile(fileIdx, PROCESS_FILE_SEGMENT_WEIGHTS))
                        {
                            var fileResult = ScoreOrLoadForFile(
                                inputFile, fileName, fileIdx, config.InputFiles.Count,
                                fullLibrary, config, parquetFooterMetadata,
                                perFileCalibrations, perFileIsolationMz, validityKey, ctx);
                            if (fileResult != null)
                                fileResults[fileIdx] = fileName;
                        }
                    });
                    // Collect in original order
                    for (int i = 0; i < config.InputFiles.Count; i++)
                    {
                        if (fileResults.TryGetValue(i, out string scoredName))
                            scoredFileNames.Add(scoredName);
                    }
                }
            }
            finally
            {
                ScoringTaskShared.EndPrefetch(ctx);
            }
            swAllFiles.Stop();
            ProfilerHooks.SaveAndStopMeasure();
            ctx.LogInfo(LogTag.TIMING, @"All files processed: {0:F1}s",
                swAllFiles.Elapsed.TotalSeconds);

            // Populate perFileParquetPaths from config.InputFiles so the later
            // stages can locate each file's freshly-written .scores.parquet.
            // ProcessFile always writes the parquet (parquetFooterMetadata is
            // non-null).
            foreach (string inputFile in config.InputFiles)
            {
                string fileName = Path.GetFileNameWithoutExtension(inputFile);
                perFileParquetPaths[fileName] = ParquetScoreCache.GetScoresPath(inputFile);
            }

            // Now that every per-file scoring transient has been released, hand FirstPassFDR
            // the counts-only projection it streams from (issue #4355). The live per-file
            // RTCalibration objects in perFileCalibrations are NOT reloaded: they are not
            // stored in .scores.parquet, so they must stay the live objects harvested during
            // scoring.
            //
            // The lean path is the only one: the resident fat-stub load that stood beside it
            // was removed with OSPREY_FDR_PROJECTION (2026-10-10). A reconciled-input config
            // could not take it, but Program.cs rejects --task
            // SecondPassFDR combined with --input, so under --task SecondPassFDR this task is
            // excluded by the membership rule and Run is never entered on that config.
            AssertLeanProjection(ctx.Config);

            // Issue #4397: rematerializing every file's FdrEntry stubs here cost
            // ~53 GB on an 82-file Astral run (191M x ~280 B) purely so FirstPassFDR
            // could convert them into 32 B FdrProjection rows and drop them. No FdrEntry is
            // ever allocated. Counts-only (issue #4355 struct-shrink S3, Stage B): the
            // projection carries per-file row counts only (no 32 B rows) because the
            // 1st-pass streaming score path re-reads every row's identity + features from
            // parquet, so the resident FdrProjection[] buffer that grew O(files) is never
            // allocated.
            // FOOTER COUNTS, not a scan. A counts-only projection is (file names, row
            // counts) and nothing else, so streaming every row through a builder whose
            // AddRow discards all five fields to arrive at those counts was 1.34 billion
            // rows of work for 446 numbers Parquet already declares in its footer.
            var leanNames = new List<string>(scoredFileNames.Count);
            var leanCounts = new List<int>(scoredFileNames.Count);
            foreach (string fileName in scoredFileNames)
            {
                string parquetPath = perFileParquetPaths[fileName];
                // A scored file always has a parquet here; the sole exception is the
                // OSPREY_EXIT_AFTER_CALIBRATION bench short-circuit, which returns an empty
                // result without writing one. Skip that case so the run still stops cleanly
                // at the "no scored entries" gate below rather than throwing on a missing file.
                if (!File.Exists(parquetPath))
                    continue;
                leanNames.Add(fileName);
                leanCounts.Add(RowCountAsInt(
                    ParquetScoreCache.ProbeResumeSchemaAndRows(parquetPath).RowCount,
                    parquetPath));
                // Keep the per-file key and ordering so ScoredEntries consumers and
                // the file-count guard below still see one entry per scored file;
                // the stub lists themselves stay empty on this path.
                perFileEntries.Add(new KeyValuePair<string, List<FdrEntry>>(
                    fileName, new List<FdrEntry>()));
            }
            // No ProgressReporter here now. It existed because reading 82 files' rows ran
            // minutes silent; a footer open per file is fast enough that a bar would be
            // noise. If a cohort ever makes THIS visible, the bar comes back - but measure
            // first, because a bar over work that should not exist is what hid the scan.
            var projections = FdrProjectionSet.CountsOnly(leanNames, leanCounts);
            // long: this is a COHORT total (1,342,686,095 at 446 files) and an int wraps past
            // ~505 files on the 4.2 M-per-file shape, and a wrapped negative passes
            // FinalizeAndCheck's "totalScored == 0" guard untouched.
            long totalScored = projections.TotalRows;

            ctx.LogInfo(string.Empty);
            LogScoringSummary(ctx, totalScored, nFiles, true);

            return FinalizeAndCheck(ctx, perFileEntries, perFileCalibrations,
                perFileIsolationMz, perFileParquetPaths, nFiles, totalScored, projections);
        }

        public override bool Rehydrate(PipelineContext ctx)
        {
            // Without --input-scores there are no worker-supplied per-file
            // scores to load. A Demand still reaches this task here on a
            // straight-through resume: the driver skipped its Run because its
            // own .scores.parquet outputs were already valid on disk
            // (CanRehydrate), and a downstream task is the first to touch its
            // state. Load those valid parquets straight from disk (never
            // compute) so Rehydrate stays pure -- Run is outer-loop-only. The
            // worker-mode join-only disk-load below applies only to the tasks that
            // start after Stage 4. That used to be asked as "were parquets supplied";
            // one seam now answers it, and it is the task.
            // The fold-only leg joins the in-pipeline one here. It owes no analysis, so it needs
            // neither the pre-compaction pool nor the reconciliation bundle the disk-load path
            // below adopts for SecondPassFDR - which does not run on it. All its report streams
            // from is the per-file keys and parquet paths, and this lean load is what produces
            // them; it is also the route the whole pipeline takes when it reaches this task with
            // every output current, so the two entry points fold the same way. Without this,
            // `--task FirstPassFDR --model-diagnostics` built the ALL-RUNS bundle, O(files x
            // entries), to render a page that reads none of it.
            if (!ScoringTaskShared.StartsAfterPerFileScoring(ctx.Config) ||
                FirstPassFdrTask.WillOnlyFoldDiagnostics(ctx))
            {
                return RehydrateFromOwnOutputs(ctx);
            }

            // Disk-load path for a node that starts after Stage 4: the
            // per-file Stage 2-4 scores already exist on disk, so load the
            // FdrEntry stubs + PIN features straight from the parquets
            // (Stage 1 library still loads -- Stage 5+ needs it) instead of
            // recomputing them from spectra, then adopt any reconciliation
            // bundle that SecondPassFDR will read. The compute-from-spectra
            // counterpart is Run.
            var config = ctx.Config;

            // Stage 1: library + decoys (needed by Stage 5+ even though the
            // per-file scores are loaded rather than computed).
            if (!LoadLibraryAndDecoys(config, out _, ctx))
                return false;

            var perFileEntries = new List<KeyValuePair<string, List<FdrEntry>>>();
            var perFileCalibrations = new ConcurrentDictionary<string, RTCalibration>();
            // Rehydrated from calibration.json's isolation_scheme by
            // LoadJoinOnlyScores (SecondPassFDR has no mzML to extract from).
            var perFileIsolationMz = new ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>>();
            // fileName -> .scores.parquet path; LoadJoinOnlyScores already
            // knows each input parquet path and fills this in.
            var perFileParquetPaths = new Dictionary<string, string>();

            int nFiles = config.InputFiles.Count;

            // No reconciliation bundle is adopted here, whatever sidecars a previous run left.
            // A FirstPassFDR in this pipeline trains first-pass Percolator itself, so a --task
            // FirstPassFDR re-run over a finished directory takes the same lean load as the HPC
            // node that runs it first; it once took every run's first-pass candidates and built
            // the all-runs bundle from them, which nothing then read. Every other task that
            // starts here consumes runs one at a time.
            var swAllFiles = Stopwatch.StartNew();
            var projections = LoadJoinOnlyScores(config, perFileEntries, perFileParquetPaths,
                perFileCalibrations, perFileIsolationMz,
                out bool hydrationFailed, out bool loadsPerRun, ctx);
            swAllFiles.Stop();
            if (hydrationFailed)
                return false;  // Error already logged and ExitCode set by the hydrate.
            ctx.LogInfo(LogTag.TIMING, @"All files processed: {0:F1}s",
                swAllFiles.Elapsed.TotalSeconds);

            // long: the total is ~4.2 M per file and overflows an int past ~505 files. Null on
            // the per-run arms, which read each run later, one at a time, and leave an empty
            // list per run here: there is no total to report, and a sum of those lists is not
            // zero scored peaks - it tripped the empty-score warning on every rescore worker
            // and SecondPassFDR node.
            long? totalScored = loadsPerRun ? null : projections.TotalRows;

            if (totalScored.HasValue)
            {
                ctx.LogInfo(string.Empty);
                LogScoringSummary(ctx, totalScored.Value, nFiles, false);
            }

            return FinalizeAndCheck(ctx, perFileEntries, perFileCalibrations,
                perFileIsolationMz, perFileParquetPaths, nFiles, totalScored, projections);
        }

        /// <summary>
        /// Pure load-from-own-outputs rehydrate for a straight-through resume:
        /// the driver skipped this task's <see cref="Run"/> because its per-file
        /// <c>.scores.parquet</c> outputs were already valid on disk
        /// (<see cref="PipelineContext.CanRehydrate"/>), and a downstream task is
        /// the first to touch its state. Load the library and each file's stubs +
        /// PIN features + calibration straight from those valid parquets -- the
        /// same disk-load <see cref="ScoreOrLoadForFile"/> takes on its fast-skip
        /// arm, but with no <see cref="ProcessFile"/> compute fallback, so a lazy
        /// Demand never triggers scoring (Run stays outer-loop-only). Produces
        /// the identical post-Stage-4 state Run leaves on a resume: the same
        /// byproducts publish through the
        /// shared <see cref="FinalizeAndCheck"/> tail. Because CanRehydrate gated
        /// the outputs as valid, a load failure here is a genuine fault (not a
        /// "fall back to rescore" case) and stops the pipeline.
        /// </summary>
        private bool RehydrateFromOwnOutputs(PipelineContext ctx)
        {
            var config = ctx.Config;

            // Stage 1: library + decoys (needed by Stage 5+ even though the
            // per-file scores are loaded rather than computed).
            if (!LoadLibraryAndDecoys(config, out _, ctx))
                return false;

            var perFileEntries = new List<KeyValuePair<string, List<FdrEntry>>>();
            var perFileCalibrations = new ConcurrentDictionary<string, RTCalibration>();
            // Rehydrated per file from calibration.json's isolation_scheme by
            // LoadCalibrationAndIsolation (this pure-load path never re-extracts
            // isolation windows from mzML).
            var perFileIsolationMz = new ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>>();
            var perFileParquetPaths = new Dictionary<string, string>();

            int nFiles = config.InputFiles?.Count ?? 0;

            // Lean on resume too (#4400): a pure straight-through resume (all files
            // skipped) used to rematerialize the full fat FdrEntry stub buffer + PIN
            // features here -- ~53 GB across 82 files, the exact cost #4400 removed for
            // the Run path - because this path had no lean branch. Mirror Run: publish the
            // counts-only projection from each parquet's footer. FirstPassFDR consumes the
            // projection set identically whether Run or this path produced it.
            //
            // --model-diagnostics is NOT a trigger, on a full resume or any other (#4505).
            // It used to be: with every 1st-pass sidecar already on disk FirstPassFDR skips its
            // score pass, so the streaming accumulator was never fed and the report fell back
            // to a batch report over the RESIDENT entries. FirstPassFDR now folds the report
            // itself, one run at a time, off the same PRE-compaction rows (FoldDiagnosticsOnly),
            // so the report emits from this lean load at any file count.
            // No eager projection on this arm at all: it publishes a factory instead, so
            // there is nothing to declare and nothing to test for null.
            // Captured for the DEFERRED projection build, and for the footer-only row total that
            // replaces the scan the lean branch used to perform. Both are O(files) in COUNT and
            // O(1) in bytes per file - a file name and its row count.
            //
            // The COUNT rides along on the schema probe each file already opens, which is the
            // whole reason the projection needs no scan: the deferred build below is
            // counts-only, and a counts-only projection IS these two lists.
            var deferredScanNames = new List<string>();
            var deferredScanCounts = new List<int>();
            long leanRowCount = 0;
            Func<FdrProjectionSet> deferredProjections = null;

            var swAllFiles = Stopwatch.StartNew();
            if (config.InputFiles != null)
            {
                // Counts-only (issue #4355 struct-shrink S3, Stage B): the resume lean path builds
                // only per-file row counts; the 1st-pass streaming score path re-reads identity +
                // features from parquet, so no resident FdrProjection[] buffer is allocated.
                // Same predicate as the --input-scores loader, not a re-derivation of it (#4486).
                // Not reachable with ExpectReconciledInput today (Run routes a post-Stage-4 task
                // away from Rehydrate), and the resident load that config would have needed was
                // removed with OSPREY_FDR_PROJECTION (2026-10-10), so it is asserted rather than
                // served. Placed inside the InputFiles block because with no input files nothing
                // loads and an assert here would only produce a false positive.
                AssertLeanProjection(config);

                // Per-file progress so this all-files load is not a silent multi-minute
                // stall on a large resume (the phase that looked hung on the 82-file run).
                ctx.LogInfo(LogTag.PATH, LogKey.Format(LogKey.ROUTE_SCORED_ENTRIES, @"lean files={0}",
                    config.InputFiles.Count));
                bool loaded = ProgressReporter.TryRun(
                    CountText.Format(config.InputFiles.Count, OspreyTasksResources.PerFileScoringTask_RehydrateFromOwnOutputs_Reading_first_pass_results_for_1_file,
                        OspreyTasksResources.PerFileScoringTask_RehydrateFromOwnOutputs_Reading_first_pass_results_for__0__files),
                    config.InputFiles.Count, loadProgress =>
                {
                    int fileIdx = 0;
                    // Sequential in InputFiles order to match Run's "collect in original
                    // order" -- downstream FirstPassFDR iterates perFileEntries.
                    foreach (string inputFile in config.InputFiles)
                    {
                        string fileName = Path.GetFileNameWithoutExtension(inputFile);
                        string scoresPath = ParquetScoreCache.GetScoresPath(inputFile);
                        // Lean path: calibration + isolation still load (cheap); nothing
                        // streams into a projection here any more and no fat stub or
                        // feature vector is allocated. This arm's projection is built from
                        // the footer counts collected below, so the invariant that holds it
                        // together is TestFooterRowCountMatchesScan - NOT
                        // TestFdrProjectionBuilderMatchesBuildFromEntries, which covers the
                        // builder path this arm no longer takes.
                        // Fail-fast corruption guard: streaming scalars never loads
                        // features, so check the feature schema up front via a footer-only
                        // probe (no feature memory). A foreign/truncated parquet missing
                        // the feature schema stops the run here rather than surfacing at
                        // a murkier point downstream. NOT applied to Run's fresh-compute
                        // lean path (#4400), whose parquets this same run just wrote.
                        var probe = ParquetScoreCache.ProbeResumeSchemaAndRows(scoresPath);
                        if (!probe.HasPinFeatures)
                        {
                            ctx.LogError(TextUtil.GetIndentation(1) + string.Format(
                                OspreyTasksResources.PerFileScoringTask_RehydrateFromOwnOutputs___Resuming___0__has_no_feature_columns__so_it_is_not_a_valid_Osprey_scores_file__Delete_,
                                scoresPath));
                            ctx.ExitCode = 1;
                            return false;
                        }
                        LoadCalibrationAndIsolation(scoresPath, fileName, perFileCalibrations, perFileIsolationMz, ctx);
                        // The SCAN does not happen here any more. It used to stream every row
                        // of every parquet into the projection builder, and on the path that
                        // reaches this code - a resume - the only consumer of that projection
                        // (FirstPassFdrTask.Run) has usually been skipped because its outputs
                        // are already valid. Measured on the 446-file CHS cohort:
                        // 1,342,686,095 rows, 9m46s, discarded. That is a pre-processing pass
                        // over all runs inside a task that must not have one.
                        //
                        // What survives here is only what a LATER consumer cannot get for
                        // itself: this run's calibration and isolation windows, and its row
                        // count - and the count comes from the footer, not a scan. The
                        // projection is published as a factory (see the CountsOnly build
                        // below) and costs nothing unless something asks for it.
                        //
                        // A validation goes with that, and it is a deliberate trade: this
                        // was the last thing to DECODE a scores parquet's column data
                        // before Stage 6 on the all-sidecars-current shortcut. A parquet
                        // deleted or made undecodable after this footer read is now first
                        // noticed in Stage 6, hours later, rather than here.
                        // The row count rides along on the schema probe above - the footer
                        // was already open, so it is free. No second read, and no scan.
                        //
                        // Kept PER FILE, not just summed, because that is the whole of what
                        // the deferred build produces: a counts-only projection is exactly
                        // (file names, row counts).
                        //
                        // Declared NumRows is what a scan reaches for any file this build can
                        // read, but NOT unconditionally: ReadFdrStubScalars SKIPS a row group
                        // whose entry_id or is_decoy column comes back null
                        // (ParquetScoreCache.cs, "if (entryIdCol == null || isDecoyCol ==
                        // null) continue"), which is all-or-nothing per file because the
                        // lookup is over the file-level schema. Such a file would scan to 0
                        // rows while its footer declares N - and the probe above does not
                        // catch it, because it tests PIN_FEATURE_NAMES[0], not entry_id.
                        // Before the scan went, both numbers came off the same reader and
                        // could not diverge; now they can, and the divergence surfaces late,
                        // as an inconsistent-row-count fault at the END of the Stage 5 score
                        // pass rather than as the missing column it actually is.
                        deferredScanNames.Add(fileName);
                        deferredScanCounts.Add(RowCountAsInt(probe.RowCount, scoresPath));
                        leanRowCount += probe.RowCount;
                        // Empty stub list on the lean path (mirrors Run), so the file-
                        // count guard + ScoredEntries consumers still see one entry per
                        // scored file.
                        perFileEntries.Add(new KeyValuePair<string, List<FdrEntry>>(fileName, new List<FdrEntry>()));
                        perFileParquetPaths[fileName] = scoresPath;
                        loadProgress.Report(++fileIdx);
                    }
                    return true;
                });
                if (!loaded)
                    return false;
                // The projection is built from the FOOTER COUNTS collected above, and there is no
                // scan on any path - deferred or not.
                //
                // It used to stream every row of every parquet through a counts-only builder,
                // whose AddRow discards all five fields and increments a counter. At 446 files
                // that read 1,342,686,095 rows - entry_id, charge, is_decoy, coelution_sum and a
                // STRING modified_sequence, decoded row group by row group - to produce 446 file
                // names and 446 counts, then threw every value away. Measured at 618 s and
                // ~5.7 GB of allocation on the run that DOES ask for it (446-run CHS,
                // 2026-09-09), immediately before first-pass FDR re-read the same columns from
                // the same files to do the actual work.
                //
                // Deferring it made that cost CONDITIONAL - a rescore worker skips
                // FirstPassFdrTask.Run and so never paid it - which is why the 9m46s the
                // resume-startup work removed and the 618 s seen here are the same scan seen
                // from the two sides of that condition. The count was always free: Parquet's
                // footer declares NumRows, ProbeResumeSchemaAndRows returns it from the open
                // this loop already performs for the PIN-schema check, and a counts-only
                // projection is nothing but those counts paired with their file names.
                //
                // Kept as a factory rather than built here so a consumer that never asks still
                // allocates nothing, and so the shape stays the same as RescoredEntries'.
                var scanNames = deferredScanNames;
                var scanCounts = deferredScanCounts;
                deferredProjections = () => FdrProjectionSet.CountsOnly(scanNames, scanCounts);
            }
            swAllFiles.Stop();
            ctx.LogInfo(LogTag.TIMING, @"All files processed: {0:F1}s",
                swAllFiles.Elapsed.TotalSeconds);

            // long, not int: the total is a footer sum over the whole cohort and hit
            // 1,342,686,095 at 446 files - two thirds of int.MaxValue, and cohorts keep growing.
            // From the parquet footers, NOT from perFileEntries: this load deliberately adds an
            // EMPTY list per file, so summing those reports zero and trips the "No scored
            // entries found" guard on a perfectly good resume.
            long totalScored = leanRowCount;

            ctx.LogInfo(string.Empty);
            LogScoringSummary(ctx, totalScored, nFiles, false);

            return FinalizeAndCheck(ctx, perFileEntries, perFileCalibrations,
                perFileIsolationMz, perFileParquetPaths, nFiles, totalScored, null,
                deferredProjections);
        }

        /// <summary>
        /// The first-pass scoring summary, as prose for the person watching and as the count
        /// <c>Get-MemoryReport.ps1</c> reads. <paramref name="scoredHere"/> is true on the scoring
        /// path, where some files may still be kept from an earlier run (each says so on its own
        /// line), so the scoring sentence does not claim every peak was scored now; false when
        /// this process only loaded an earlier run's intermediate files.
        /// </summary>
        private static void LogScoringSummary(PipelineContext ctx, long totalScored, int nFiles, bool scoredHere)
        {
            string format;
            if (scoredHere)
            {
                format = nFiles == 1
                    ? OspreyTasksResources.PerFileScoringTask_LogScoringSummary_First_pass_scoring_complete___0__precursor_candidate_peaks_in_1_file_
                    : OspreyTasksResources.PerFileScoringTask_LogScoringSummary_First_pass_scoring_complete___0__precursor_candidate_peaks_across__1__files_;
            }
            else
            {
                format = nFiles == 1
                    ? OspreyTasksResources.PerFileScoringTask_LogScoringSummary_Loaded__0__first_pass_precursor_candidate_peaks_from_1_file_
                    : OspreyTasksResources.PerFileScoringTask_LogScoringSummary_Loaded__0__first_pass_precursor_candidate_peaks_from__1__files_;
            }
            ctx.LogInfo(string.Format(format, totalScored, nFiles));
            ctx.LogInfo(LogTag.COUNT, LogKey.Format(LogKey.COUNT_SCORED_CANDIDATES, @"total={0} files={1}",
                totalScored, nFiles));
        }

        /// <summary>
        /// Shared tail for <see cref="Run"/> and <see cref="Rehydrate"/>:
        /// surface the per-file outputs for downstream tasks (before any
        /// early-exit, so a partial-success caller still sees the populated
        /// collections), then apply the two success-but-stop boundaries --
        /// an empty score set (cannot run FDR) and a per-file worker selection (Stage
        /// 1-4 only, no join in this process). Returns <c>true</c> to continue the pipeline, or
        /// <c>false</c> with <see cref="PipelineContext.ExitCode"/> = 0 at
        /// either boundary.
        /// </summary>
        private bool FinalizeAndCheck(PipelineContext ctx,
            List<KeyValuePair<string, List<FdrEntry>>> perFileEntries,
            ConcurrentDictionary<string, RTCalibration> perFileCalibrations,
            ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>> perFileIsolationMz,
            Dictionary<string, string> perFileParquetPaths,
            int nFiles, long? totalScored, FdrProjectionSet projections = null,
            Func<FdrProjectionSet> deferredProjections = null)
        {
            _perFileEntries = perFileEntries;
            _perFileCalibrations = perFileCalibrations;
            _perFileIsolationMz = perFileIsolationMz;
            _perFileParquetPaths = perFileParquetPaths;

            // Publish the Stage 1-4 byproducts once, in the shared Run/Rehydrate
            // tail, BEFORE the success-but-stop early exits below -- so a
            // downstream consumer pulling them by type (ctx.Get<T>) sees the
            // same values regardless of which path materialized this task, even
            // when this task then stops the pipeline. Because those stops keep
            // ExitCode == 0, a lazy Demand that drove this Rehydrate still gets
            // the published state and PipelineContext.DemandByType's
            // failure-throw (which fires only on a false return WITH ExitCode != 0)
            // correctly treats them as benign.
            ctx.Publish(new FullLibrary(_fullLibrary));
            ctx.Publish(new LibraryById(_libraryById));
            // Published next to the library it is seeded from: every stub reader that
            // canonicalizes a sidecar ModifiedSequence has to reach THIS pool, or it will
            // build a second set of instances beside the library's rather than share them.
            // The published instance is the FIELD, not a fresh wrapper - this task loads
            // stubs of its own before publishing, and those have to share the same pool.
            ctx.Publish(_sequencePool);
            ctx.Publish(new PerFileCalibrations(_perFileCalibrations));
            // CAL-view per-file diagnostics for --model-diagnostics. Harvested directly
            // onto the instance field by ProcessFile (compute path only), so it is
            // published from the field rather than a Finalize local. Empty on a normal
            // run and on the rehydrate/resume paths (no calibration matches to shape) -
            // FirstPassFdrTask reads it only under config.ModelDiagnostics and reads any run
            // missing here from its .calibration.json.
            ctx.Publish(new PerFileCalibrationDiagnostics(_perFileCalibrationDiagnostics, _calibrationMassUnit));
            ctx.Publish(new PerFileIsolationMz(_perFileIsolationMz));
            ctx.Publish(new PerFileParquetPaths(_perFileParquetPaths));
            ctx.Publish(new ScoredEntries(_perFileEntries));
            // Lean first-pass rows (issue #4397). Null on the --input-scores stub-loading paths,
            // which publish stubs above; FirstPassFdrTask falls back to ScoredEntries
            // whenever this is null. A --model-diagnostics resume publishes a NON-null
            // projection since #4505 - it no longer needs resident entries, because
            // FirstPassFDR's rehydrate streams the report off its own per-file load.
            // Deferred when the caller handed a factory instead of a built set (see
            // FdrProjections); the eager form stays for the paths that genuinely built one.
            ctx.Publish(deferredProjections != null
                ? new FdrProjections(deferredProjections)
                : new FdrProjections(projections));

            // A null total is a per-run load, which has not read the rows yet: not empty.
            if (perFileEntries.Count == 0 || totalScored == 0)
            {
                ctx.LogWarning(OspreyTasksResources.PerFileScoringTask_FinalizeAndCheck_No_precursor_candidates_were_scored__so_FDR_control_cannot_run_);
                ctx.ExitCode = 0;
                return false;
            }

            // A per-file worker stops here: nothing after Stage 1-4 joins in this process.
            // For --task PerFileScoring the per-file `.scores.parquet` files are now on disk
            // and a separate `--task FirstPassFDR` invocation (typically on a SecondPassFDR
            // node) will pick them up and run Stage 5+. The rescore worker reaches this tail
            // through its disk-load rehydrate, having loaded Stage 1-4 state rather than
            // scored it, and stops the same way; the message says which happened. The
            // messages speak in task names, the vocabulary the CLI and its help use; the
            // stage numbers are the developer docs' and never reach an operator.
            if (ctx.Config.SelectedTask?.IsPerFileWorker == true)
            {
                // The scores file and its peak count were named when it was written; this
                // line says what happens next. A rescore worker loading its run's scores says
                // nothing here - its own summary follows.
                if (ReferenceEquals(ctx.Config.SelectedTask, this))
                {
                    ctx.LogInfo(string.Format(
                        OspreyTasksResources.PerFileScoringTask_FinalizeAndCheck___task__0__complete__FDR_and_the__blib_are_left_to_the_next_task___1___,
                        OspreyArgNames.TaskText(Name), FirstPassFdrTask.TASK_NAME, LibrarySource.EXT_BLIB));
                }
                ctx.ExitCode = 0;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Resolve one stage's concurrent-file count for this invocation via the
        /// shared <see cref="FileParallelismResolver"/> -- the single owner of the
        /// precedence between the stage's own flag, <c>--parallel-files</c>, the
        /// <c>OSPREY_MAX_PARALLEL_FILES</c> back-compat cap, free RAM, and the core
        /// count. Every per-file stage resolves through here (caching and re-scoring
        /// too), so a stage's count can never be derived differently from another's.
        /// The memory probe and per-file footprint estimate are evaluated
        /// lazily (auto mode only), so the common sequential / explicit paths do no
        /// I/O. <paramref name="log"/> is null where the count is resolved without the
        /// stage doing its per-file work (a rehydrate), so no decision line is emitted.
        ///
        /// The <c>OSPREY_MAX_PARALLEL_FILES</c> cap does not apply to caching: it predates
        /// caching on lanes and was sized for scoring's memory, and harnesses that set it to
        /// match scoring (Test-PerfGate) must not find staging turned parallel by it.
        /// </summary>
        internal static int ResolveFileParallelism(OspreyConfig config, FileStage stage, int nFiles,
            Action<string> log)
        {
            var request = config.GetFileParallelism(stage, out string argName);
            bool caching = stage == FileStage.Caching;
            int envCap = caching ? 0 : OspreyEnvironment.MaxParallelFiles;
            return FileParallelismResolver.Resolve(
                request, nFiles, envCap,
                caching ? Environment.ProcessorCount : config.NThreads,
                SystemMemory.AvailablePhysicalBytes,
                () => EstimateInputBytes(config.InputFiles),
                log, argName,
                caching ? 1 : FileParallelismResolver.MIN_THREADS_PER_FILE);
        }

        /// <summary>
        /// The per-file footprint estimate auto mode budgets RAM with: each input's size,
        /// or, for an input whose source is gone or empty, its spectra cache's (the
        /// demultiplexed one when it has one) - wherever <see cref="ArtifactPaths"/> puts
        /// caches for this run, including a separate <c>--cache-dir</c>.
        /// </summary>
        internal static long EstimateInputBytes(IEnumerable<string> inputFiles)
        {
            return FileParallelismResolver.EstimatePerFileBytes(inputFiles, DemuxCache.GetLargestCachePath);
        }

        /// <summary>
        /// Stage 1: load the spectral library, then either accept
        /// library-supplied decoys (marking + target pairing) or generate
        /// decoys from the targets, and assemble the full target+decoy
        /// library plus its by-id lookup. Sets the <see cref="_fullLibrary"/>
        /// / <see cref="_libraryById"/> output fields and returns the full
        /// library via <paramref name="fullLibrary"/>. Returns false (with
        /// <see cref="PipelineContext.ExitCode"/> set) on an empty load,
        /// missing library decoys, an unreadable pairing manifest, or a
        /// pairing fraction below the configured threshold.
        /// </summary>
        internal bool LoadLibraryAndDecoys(OspreyConfig config, out List<LibraryEntry> fullLibrary, PipelineContext ctx)
        {
            fullLibrary = null;

            // A StopAfterStage5 worker (--task FirstPassFDR) reads only the six
            // identity scalars per library entry (the FDR stages never touch
            // fragments), so skip retaining the fragment peaks -- ~3.2 GB at
            // SEA-AD scale of otherwise-resident dead weight. Gate strictly on
            // StopAfterStage5: a straight-through run (or any run that later
            // writes the .blib) still needs the fragments. Decoy generation and
            // the fragment diagnostic below are told about the omission so they
            // stay byte-identical (see LibraryLoadOptions / DecoyGenerator). Not under --task
            // FirstPass, which also stops after Stage 5 but scores the runs' spectra in this
            // process first, and scoring needs every fragment.
            bool omitFragments = config.StopAfterStage5 && !ScoringTaskShared.Includes<PerFileScoringTask>(config);
            var loadOptions = new LibraryLoadOptions { OmitFragments = omitFragments };

            // --task SecondPassFDR knows its retained set BEFORE the library is read, so it can
            // skip the spectra it would otherwise load and release moments later (issue #4650).
            // This is only addressable because the cache now holds a FINISHED library: while
            // pairing ran after the load, a cached decoy's Id was a parse-order id and a set of
            // final base_ids could not name it. Now the ids in the cache are the ids everything
            // downstream uses, and a target's paired decoy shares its base_id, so retaining one
            // retains both.
            //
            // ONLY this leg. It is the one where the set is already on disk AND nothing between
            // here and the blib write reads a fragment: DecoyGenerator is skipped outright
            // below, and the supplied-decoy arm is finished inside the load. --task
            // PerFileRescoring also has the set but DOES generate decoys, and DecoyGenerator's
            // fragment-count gate excludes a target whose spectrum is gone.
            //
            // Null when the summary cannot be read, which leaves a full load and Stage 7's
            // release to drop the same set afterwards. The run is correct either way, so this
            // stays a startup optimisation rather than a second thing that can fail the leg.
            if (config.ExpectReconciledInput)
                loadOptions.RetainFragmentsFor = ScoringTaskShared.ReadRetainedBaseIds(config, out _);

            var swLibrary = Stopwatch.StartNew();
            // Load AND finish: marking and pairing a supplied-decoy library moved inside the
            // loader (issue #4650) so the derived library holds the finished library rather than a
            // half-built one the caller completes. The pairing faults still stop the run
            // here, with the same messages and the same exit code - they arrive as `loadError`
            // instead of being raised in this method.
            var library = LibraryLoader.Load(config, loadOptions, ctx, ctx.LogWarning,
                out string loadError);
            if (loadError != null)
            {
                ctx.LogError(loadError);
                ctx.ExitCode = 1;
                return false;
            }
            if (library == null || library.Count == 0)
            {
                ctx.LogError(OspreyTasksResources.PerFileScoringTask_LoadLibraryAndDecoys_The_spectral_library_is_empty_after_loading_);
                ctx.ExitCode = 1;
                return false;
            }

            // Measurement harness (OSPREY_LIBRARY_LOAD_ONLY), before decoys so the number is the
            // LOAD and nothing else. See OspreyEnvironment.LibraryLoadOnly.
            if (OspreyEnvironment.LibraryLoadOnly)
            {
                ctx.LogInfo(LogTag.LIB_LOAD, string.Format(
                    @"{0} library precursors in {1:F2}s (task={2}, omitFragments={3}, retainSet={4})",
                    library.Count, swLibrary.Elapsed.TotalSeconds, config.SelectedTask?.Name,
                    loadOptions.OmitFragments,
                    loadOptions.RetainFragmentsFor == null
                        ? @"none"
                        : loadOptions.RetainFragmentsFor.Count.ToString(CultureInfo.InvariantCulture)));
                OspreyDiagnosticsLog.ExitAfterDump(@"OSPREY_LIBRARY_LOAD_ONLY");
            }

            // Decoys: either supplied by the library (DIA-NN / EncyclopeDIA output with rev_ /
            // DECOY_ prefixes) or generated by Osprey from the targets; which one is
            // OspreyConfig.LibrarySuppliesDecoys, the rule's one definition.
            //
            // The supplied-decoy half is DONE by now: marking and pairing are inside the load
            // (issue #4650), so the count below already reflects post-marking state, as it did
            // when marking ran here.
            bool librarySuppliesDecoys = config.LibrarySuppliesDecoys;

            int nLibraryTargets = 0;
            foreach (var entry in library)
            {
                if (!entry.IsDecoy)
                    nLibraryTargets++;
            }
            double libLoadSec = swLibrary.Elapsed.TotalSeconds;
            ctx.LogInfo(LogTag.COUNT, @"Library targets loaded: {0}", nLibraryTargets);

            List<LibraryEntry> decoys;
            // Every task builds the decoys, SecondPassFDR included: its runs' reconciled stubs
            // carry no peptide column, so a decoy row's peptide comes from its library entry.
            // A library that supplies its own decoys is its own arm, because that arm is not only
            // about decoys:
            // TryPairSuppliedDecoys is the sole caller of DecoyPairingManifest.ApplyToLibrary,
            // which rewrites ProteinIds from the manifest's clean accessions. Testing
            // ExpectReconciledInput first made this arm unreachable in SecondPassFDR - the one
            // phase that writes the blib - so a distributed run with --decoy-pairing-manifest
            // emitted the library's per-peptide "sp|P12345_pep00001|GENE" accessions instead of
            // the clean ones, and computed protein parsimony and picked-protein FDR on them.
            // Straight-through and resume never hit it, which is why only the HPC chain diverged.
            // Rust gates on library_supplies_decoys alone and was always correct here, so this
            // restores cross-impl parity rather than changing behavior away from it.
            if (librarySuppliesDecoys)
            {
                // Nothing to do: the loader marked and paired these, and applied the manifest's
                // accessions, before it wrote the cache. Kept as an explicit arm so the three
                // decoy shapes still read as three arms rather than two and a fall-through.
                decoys = new List<LibraryEntry>();
            }
            else
            {
                // GenerateAllWithCollisionDetection interns the freshly-minted
                // decoy strings ("DECOY_"+accession / modified sequence) through
                // its own pool and logs the collapse summary; no post-pass
                // interning is needed here.
                decoys = DecoyGenerator.GenerateAllWithCollisionDetection(
                    library, config, ctx.LogInfo, omitFragments, out List<LibraryEntry> validTargets);
                library = validTargets;
                // A decoy's fragments are recomputed from the target's b/y ion annotations; a
                // fragment of unknown type is copied verbatim and one with no usable fragment
                // number is dropped. A decoy left with no fragment of its own - a .blib whose
                // peaks are not b or y ions within the fragment tolerance, or a TSV whose fragment
                // types or numbers are missing - scores exactly like its target or not at all, so
                // its target has no real decoy competition.
                // Only checkable where fragments were loaded; the first task of every run loads
                // them, so a bad library stops before any work.
                if (!omitFragments && loadOptions.RetainFragmentsFor == null &&
                    !CheckDecoysUsable(library, decoys, config, ctx))
                {
                    ctx.ExitCode = 1;
                    return false;
                }
            }
            swLibrary.Stop();
            double totalSec = swLibrary.Elapsed.TotalSeconds;
            ctx.LogInfo(LogTag.TIMING, @"Library loading + decoys: {0:F1}s (load: {1:F1}s, decoys: {2:F1}s)",
                totalSec, libLoadSec, totalSec - libLoadSec);

            ctx.LogInfo(LogTag.COUNT, @"Library decoys generated: {0}", decoys.Count);

            fullLibrary = new List<LibraryEntry>(library.Count + decoys.Count);
            fullLibrary.AddRange(library);
            fullLibrary.AddRange(decoys);

            // Counted over the full library, not the two lists: a library that supplies its own
            // decoys carries them in `library` with nothing in `decoys`.
            int nFullDecoys = fullLibrary.Count(e => e.IsDecoy);
            if (nFullDecoys == 0 && config.ExpectReconciledInput)
            {
                ctx.LogInfo(string.Format(
                    OspreyTasksResources.PerFileScoringTask_LoadLibraryAndDecoys_Full_library___0__target_precursor_candidates__second_pass_FDR_does_not_need_the_decoys_,
                    fullLibrary.Count));
            }
            else
            {
                ctx.LogInfo(string.Format(OspreyTasksResources.PerFileScoringTask_LoadLibraryAndDecoys_Full_library___0__precursor_candidates___1__targets____2__decoys_,
                    fullLibrary.Count, fullLibrary.Count - nFullDecoys, nFullDecoys));
            }
            ctx.LogInfo(LogTag.COUNT, @"Full library: {0} ({1} targets + {2} decoys)",
                fullLibrary.Count, library.Count, decoys.Count);

            // Count entries with few fragments (diagnostic for entry count
            // parity). Skipped whenever the load was LEAN, in either of the two ways it can be.
            // Under OmitFragments no entry carries an array, so every count reads 0 and the line
            // would misreport the whole library as sub-3-fragment. Under a retain set most
            // entries hold a RELEASED spectrum, so the count is both meaningless AND fatal -
            // reading it is what the released state exists to refuse (issue #4650).
            //
            // The guard said `!omitFragments` while that was the only lean mode, which is the
            // same all-or-nothing assumption DecoyGenerator's fragment-count gate makes. Any
            // future site that walks Fragments over the WHOLE library owes the same widening.
            if (!omitFragments && loadOptions.RetainFragmentsFor == null)
            {
                int nZeroFrag = 0, nOneFrag = 0, nTwoFrag = 0;
                foreach (var entry in fullLibrary)
                {
                    int fc = entry.Fragments != null ? entry.Fragments.Count : 0;
                    if (fc == 0)
                        nZeroFrag++;
                    else if (fc == 1)
                        nOneFrag++;
                    else if (fc == 2)
                        nTwoFrag++;
                }
                if (nZeroFrag + nOneFrag + nTwoFrag > 0)
                    ctx.LogInfo(LogTag.COUNT, @"Entries with <3 fragments: {0} (0={1}, 1={2}, 2={3})",
                        nZeroFrag + nOneFrag + nTwoFrag, nZeroFrag, nOneFrag, nTwoFrag);
            }

            // Build library lookup by ID for fast access
            var libraryById = new Dictionary<uint, LibraryEntry>(fullLibrary.Count);
            foreach (var entry in fullLibrary)
                libraryById[entry.Id] = entry;

            _fullLibrary = fullLibrary;
            _libraryById = libraryById;
            _sequencePool = new SequencePool(libraryById);

            // Diagnostic: the true resident-library managed heap. The working set
            // at this point still holds the one-time TSV/cache read buffers and freed
            // load garbage, so the settled managed heap is the clean resident number.
            // Collect/WaitForPendingFinalizers/Collect settles finalizable objects,
            // then GetTotalMemory(false) reads the result WITHOUT forcing a further
            // collection. Zero-cost when OSPREY_LOG_MEMORY is off - which includes the value "0",
            // the form the dataset runners write; see OspreyEnvironment.LogMemory.
            if (OspreyEnvironment.LogMemory)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long managedBytes = GC.GetTotalMemory(false);
                ctx.LogInfo(LogTag.Mem(@"library-resident"), @"managed_heap={0:F2} GB ({1} library precursors)",
                    managedBytes / (1024.0 * 1024.0 * 1024.0), fullLibrary.Count);
            }

            return true;
        }

        /// <summary>
        /// True when at least one target carries a b or y fragment - the only annotations
        /// <see cref="DecoyGenerator"/> can recompute for a permuted sequence.
        /// </summary>
        /// <summary>
        /// Warn when any generated decoy has no fragment of its own - none, or only m/z values
        /// copied from its target - and refuse the library when more than
        /// <see cref="MAX_UNUSABLE_DECOY_FRACTION"/> of them do: that many means the library
        /// itself is missing b/y annotations or fragment numbers, not a few stray entries.
        /// </summary>
        private static bool CheckDecoysUsable(List<LibraryEntry> targets, List<LibraryEntry> decoys,
            OspreyConfig config, PipelineContext ctx)
        {
            if (decoys.Count == 0)
                return true;
            var targetById = new Dictionary<uint, LibraryEntry>(targets.Count);
            foreach (var target in targets)
                targetById[target.Id] = target;
            int nUnusable = 0;
            foreach (var decoy in decoys)
            {
                targetById.TryGetValue(decoy.Id & ~LibraryEntry.DECOY_ID_BIT, out var target);
                if (!HasOwnFragment(decoy, target))
                    nUnusable++;
            }
            if (nUnusable == 0)
                return true;
            double fraction = nUnusable / (double)decoys.Count;
            string library = config.LibrarySource?.Path;
            if (fraction > MAX_UNUSABLE_DECOY_FRACTION)
            {
                // Every library's peaks are typed from m/z, a .tsv's as a .blib's, so what the
                // library lacks is peaks within the fragment tolerance of the peptide's b and y
                // ions, not annotations.
                ctx.LogError(string.Format(
                    OspreyTasksResources.PerFileScoringTask_CheckDecoysUsable_Too_few_peaks_of_the_library__3__are_b_or_y_ions_within_the_fragment_tolerance,
                    nUnusable, decoys.Count, fraction, library, MAX_UNUSABLE_DECOY_FRACTION,
                    OspreyArgNames.Text(OspreyArgNames.DECOYS_IN_LIBRARY),
                    config.FragmentTolerance.Tolerance, config.FragmentTolerance.Unit.GetLocalizedString(),
                    OspreyArgNames.Text(OspreyArgNames.FRAGMENT_TOLERANCE), OspreyArgNames.Text(OspreyArgNames.RESOLUTION)));
                return false;
            }
            ctx.LogWarning(string.Format(
                OspreyTasksResources.PerFileScoringTask_CheckDecoysUsable_Decoys_with_no_fragment_distinct_from_their_target___0__of__1____2____generated_,
                nUnusable, decoys.Count, fraction, library));
            return true;
        }

        /// <summary>
        /// Whether <paramref name="decoy"/> has at least one fragment m/z its target does not.
        /// </summary>
        private static bool HasOwnFragment(LibraryEntry decoy, LibraryEntry target)
        {
            if (decoy.Fragments == null || decoy.Fragments.Count == 0)
                return false;
            if (target?.Fragments == null)
                return true;
            var targetMzs = new HashSet<double>(target.Fragments.Select(f => f.Mz));
            return decoy.Fragments.Any(f => !targetMzs.Contains(f.Mz));
        }

        /// <summary>
        /// The disk load for a task that starts after Stage 4: each run's
        /// <c>.scores.parquet</c>, derived from its input stem, read as footer row counts
        /// (or, on the per-run arms, not read at all until its run comes up), plus a
        /// best-effort calibration-JSON load per file for Stage 6 reconciliation.
        /// Validates the parquet group's
        /// hashes against the current library/search params first (throws
        /// <see cref="InvalidDataException"/> on mismatch). Populates
        /// <paramref name="perFileEntries"/>, <paramref name="perFileParquetPaths"/>,
        /// and <paramref name="perFileCalibrations"/>.
        /// <paramref name="hydrationFailed"/> is set when a --task SecondPassFDR directory
        /// cannot be folded run by run: the refusal is already logged and
        /// <see cref="PipelineContext.ExitCode"/> set, so the caller only has to stop.
        /// </summary>
        private FdrProjectionSet LoadJoinOnlyScores(
            OspreyConfig config,
            List<KeyValuePair<string, List<FdrEntry>>> perFileEntries,
            Dictionary<string, string> perFileParquetPaths,
            ConcurrentDictionary<string, RTCalibration> perFileCalibrations,
            ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>> perFileIsolationMz,
            out bool hydrationFailed,
            out bool loadsPerRun,
            PipelineContext ctx)
        {
            hydrationFailed = false;
            loadsPerRun = false;
            // Each run's parquet, derived from its input stem: the reconciled sibling where
            // Stage 6 wrote one, else the Stage 4 file. This list used to arrive ready-made
            // on --input-scores, and the pipeline's first act was to convert it BACK into
            // input stems so the sidecar helpers could work.
            var scoresPaths = ScoringTaskShared.ScoresPathsForInputs(config);
            // --task FirstPassFDR: load per-file FdrEntry stubs directly from
            // each run's .scores.parquet, derived from its input stem. Skips the
            // per-file Stage 2-4 scoring (Stage 1 library load already ran
            // in Run). Also loads a best-effort calibration JSON sibling
            // per file (the loop below) for Stage 6 reconciliation, like
            // the Rust impl.
            // Guard: hash check against current --library and search params.
            // Aborts with a clear, file-named error if the operator points
            // SecondPassFDR at parquets from a different scoring run.
            string validationError = ParquetScoreCache.ValidateScoresParquetGroup(
                scoresPaths, config, OspreyVersion.Current);
            if (validationError != null)
                throw new InvalidDataException(validationError);

            ctx.LogInfo(scoresPaths.Count == 1
                ? OspreyTasksResources.PerFileScoringTask_LoadJoinOnlyScores_Loading_first_pass_scores_for_1_file
                : string.Format(OspreyTasksResources.PerFileScoringTask_LoadJoinOnlyScores_Loading_first_pass_scores_for__0__files, scoresPaths.Count));
            // Two lists, not a Builder: the lean arm's projection is counts-only, which IS
            // (file names, row counts). Same reason as the resume arm.
            var joinLeanNames = new List<string>();
            var joinLeanCounts = new List<int>();

            // The per-run rescore hydrates each run inside its own iteration, so building ANY
            // all-runs structure here is work whose product that loop overwrites. Publish the
            // run names, their parquet paths and their calibrations - the run-count-independent
            // state the loop indexes by - and stop.
            //
            // This is the fan-out contract stated as code: entering PerFileRescoring must cost
            // the same whether the process was handed 1 run or 446, because an HPC node holding
            // one run cannot pay for the other 445 and must still produce identical output.
            // The SAME early return for the reconciled-input merge, whose consumer is Stage 7's
            // fold rather than the rescore loop (issue #4486). Both legs want exactly this: the
            // run names, their parquet paths and their calibrations, and no rows. What differs
            // is only which downstream loop refills a run and drops it - so the predicate is a
            // sibling rather than a widening of the one above, and the log line names the
            // consumer so a reader of the run log can tell which leg took this path.
            bool perRunRescore = ScoringTaskShared.CanHydratePerRun(config);
            bool perRunJoin = !perRunRescore && ScoringTaskShared.CanStreamStage7Join(config);
            // --task SecondPassFDR that cannot fold run by run is a directory Stage 7 cannot
            // read, so it is refused here, naming what is missing, before any run is loaded. It
            // once fell through to the all-runs load below, and then failed in Stage 7 on the
            // same missing or older-build file, with a stack trace.
            if (config.ExpectReconciledInput && !perRunRescore && !perRunJoin)
            {
                ctx.LogError(ScoringTaskShared.UnstreamableJoinError(config));
                ctx.ExitCode = 1;
                hydrationFailed = true;
                return null;
            }
            if (perRunRescore || perRunJoin)
            {
                loadsPerRun = true;
                LoadJoinOnlyPerRunNames(config, perFileEntries, perFileParquetPaths,
                    perFileCalibrations, perFileIsolationMz,
                    perRunJoin ? OspreyTasksResources.PerFileScoringTask_LoadJoinOnlyScores_Second_pass_FDR : OspreyTasksResources.PerFileScoringTask_LoadJoinOnlyScores_Re_scoring, ctx);
                if (ctx.Diagnostics?.CalibrationOnly ?? false)
                    OspreyDiagnosticsLog.ExitAfterDump(@"OSPREY_CALIBRATION_ONLY");
                return null;
            }

            // Every other task reaching here takes the lean counts-only load: one EMPTY entry list
            // per run, with each run's rows read later from its own parquet. The reconciled-input
            // merge cannot reach it - the refusal and the per-run arms above return for every
            // --task SecondPassFDR. Two other loads once sat here, the resident stubs-only loop
            // and the reconciliation-bundle hydrate, and neither had a route left that finished.

            // One heading with a percent in place of a line per file: at cohort scale the
            // per-file lines were most of the log. The file names stay behind --verbose.
            ProgressReporter.Run(CountText.Format(scoresPaths.Count,
                    OspreyTasksResources.PerFileScoringTask_LoadJoinOnlyScores_Loading_FDR_values_from_intermediate_files_for_1_file,
                    OspreyTasksResources.PerFileScoringTask_LoadJoinOnlyScores_Loading_FDR_values_from_intermediate_files_for__0__files),
                scoresPaths.Count, loadProgress =>
            {
                for (int fileIdx = 0; fileIdx < scoresPaths.Count; fileIdx++)
                {
                    string parquetPath = scoresPaths[fileIdx];
                    // The input's own stem, not one recovered from the parquet name. The
                    // recovery existed because the parquet was all this path was given; it had
                    // to strip ".scores" or ".scores-reconciled" to get back to a key that
                    // matches the rest of the pipeline, and a naive trailing strip left the
                    // bogus key "<stem>.reconciled".
                    string fileName = Path.GetFileNameWithoutExtension(
                        config.InputFiles[fileIdx]) ?? string.Empty;
                    ctx.LogVerbose(string.Format(OspreyTasksResources.PerFileScoringTask_LoadJoinOnlyScores_Loading_file__0___1____2___from__3__,
                        fileIdx + 1, scoresPaths.Count, fileName, parquetPath));
                    // Lean: no fat FdrEntry stub or 21-float feature vector is ever allocated,
                    // and no column data is read at all.
                    // Fail-fast corruption guard: this branch never loads features, so check
                    // the feature schema up front via a footer-only probe (no feature memory).
                    // A SecondPassFDR node pointed at a foreign/truncated parquet missing the
                    // feature schema stops here rather than surfacing downstream. The
                    // scores-group hash check above (ValidateScoresParquetGroup) catches a
                    // wrong-library parquet; this catches a same-library corrupt one.
                    // FOOTER COUNT, and nothing else. This branch produced a counts-only
                    // projection, so the scan that used to sit here read every row of the file
                    // to arrive at a number the footer declares - the same 1.34-billion-row
                    // waste the resume path carried, on the node that can least afford it.
                    //
                    // It also read that footer TWICE and used neither count: HasPinFeatureColumns
                    // above opened the file for the schema, a CWT-row probe opened it again
                    // for NumRows, and the resulting hint was handed to BeginFile - which
                    // returns before touching capacityHint in counts-only mode, because there is
                    // no row list to pre-size. ProbeResumeSchemaAndRows answers both in one open.
                    var probe = ParquetScoreCache.ProbeResumeSchemaAndRows(parquetPath);
                    if (!probe.HasPinFeatures)
                    {
                        throw new InvalidDataException(string.Format(
                            OspreyTasksResources.PerFileScoringTask_LoadJoinOnlyScores___input_scores___0__is_missing_the_feature_columns__so_it_is_not_a_valid_Osprey_scores_,
                            parquetPath));
                    }
                    joinLeanNames.Add(fileName);
                    joinLeanCounts.Add(RowCountAsInt(probe.RowCount, parquetPath));
                    perFileEntries.Add(new KeyValuePair<string, List<FdrEntry>>(fileName, new List<FdrEntry>()));
                    perFileParquetPaths[fileName] = parquetPath;
                    LoadJoinOnlyCalibration(fileName, parquetPath, perFileCalibrations,
                        perFileIsolationMz, ctx);
                    loadProgress.Report(fileIdx + 1);
                }
            }, intervalSeconds: ProgressReporter.IO_INTERVAL_SECONDS);
            if (ctx.Diagnostics?.CalibrationOnly ?? false)
                OspreyDiagnosticsLog.ExitAfterDump(@"OSPREY_CALIBRATION_ONLY");
            return FdrProjectionSet.CountsOnly(joinLeanNames, joinLeanCounts);
        }

        /// <summary>
        /// Publish the run-count-independent state the per-run rescore loop indexes by: one
        /// EMPTY entry list per run (keyed by stem, in input order), each run's parquet path,
        /// and its best-effort calibration sibling. No parquet rows are read.
        ///
        /// <para>The empty lists are the shared backing store the loop refills and drains one
        /// run at a time - the same list OBJECTS the <c>ScoredEntries</c> / <c>CompactedEntries</c>
        /// milestones wrap, which is why they are created here rather than by the loop. Contents
        /// are transient; identity is not.</para>
        ///
        /// <para>The calibration read stays here because it is the run's own JSON sibling and is
        /// the FALLBACK when a run's envelope carries no refined calibration.</para>
        ///
        /// <para><b>It is the one term on this path that still grows with run count</b>, and it
        /// is left here knowingly rather than overlooked. <c>PerFileCalibrations</c> retains one
        /// <see cref="RTCalibration"/> per run, each holding the anchor arrays
        /// (<c>AbsResiduals</c>, <c>FittedRts</c>, <c>LibraryRts</c>) - on the CHS cohort a
        /// run's refined calibration is ~2 MB, so 446 runs is order-1 GB. Small enough to be
        /// invisible at plate scale and NOT O(1), so it must be measured at 446 rather than
        /// assumed: the mistake this whole change exists to correct was reading a single-point
        /// measurement as a slope. Moving it inside the iteration is the fix if the measurement
        /// says it matters.</para>
        /// </summary>
        private static void LoadJoinOnlyPerRunNames(
            OspreyConfig config,
            List<KeyValuePair<string, List<FdrEntry>>> perFileEntries,
            Dictionary<string, string> perFileParquetPaths,
            ConcurrentDictionary<string, RTCalibration> perFileCalibrations,
            ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>> perFileIsolationMz,
            string consumer,
            PipelineContext ctx)
        {
            var scoresPaths = ScoringTaskShared.ScoresPathsForInputs(config);
            ctx.LogVerbose(CountText.Format(scoresPaths.Count,
                OspreyTasksResources.PerFileScoringTask_LoadJoinOnlyPerRunNames__1__loads_the_file_on_its_own_,
                OspreyTasksResources.PerFileScoringTask_LoadJoinOnlyPerRunNames__1__loads_one_file_at_a_time___0__files__,
                consumer));
            for (int i = 0; i < scoresPaths.Count; i++)
            {
                string parquetPath = scoresPaths[i];
                string fileName = Path.GetFileNameWithoutExtension(
                    config.InputFiles[i]) ?? string.Empty;
                perFileEntries.Add(new KeyValuePair<string, List<FdrEntry>>(fileName, new List<FdrEntry>()));
                perFileParquetPaths[fileName] = parquetPath;
                LoadJoinOnlyCalibration(fileName, parquetPath, perFileCalibrations,
                    perFileIsolationMz, ctx);
            }
        }

        /// <summary>
        /// Best-effort per-file calibration JSON load for Stage 6 reconciliation: the refined
        /// RT calibration plus the isolation-window coverage the gap-fill m/z filter needs.
        /// Mirrors osprey/src/pipeline.rs:2573-2588. A read failure is logged and swallowed -
        /// a SecondPassFDR node with no calibration sibling still runs, with the filter disabled for
        /// that file.
        /// </summary>
        private static void LoadJoinOnlyCalibration(
            string fileName,
            string parquetPath,
            ConcurrentDictionary<string, RTCalibration> perFileCalibrations,
            ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>> perFileIsolationMz,
            PipelineContext ctx)
        {
            try
            {
                string parquetDir = Path.GetDirectoryName(Path.GetFullPath(parquetPath));
                if (parquetDir != null)
                {
                    // fileName is the bare input stem (the scores / reconciled-scores suffix
                    // was stripped by SyntheticInputFromParquet), so combining it with
                    // parquetDir yields the same input-stem path ProcessFile passes to
                    // CalibrationPathForInput.
                    string calStemPath = Path.Combine(parquetDir, fileName);
                    string calPath = CalibrationIO.CalibrationPathForInput(calStemPath, parquetDir);
                    if (File.Exists(calPath))
                    {
                        var calParams = CalibrationIO.LoadCalibration(calPath);
                        if (calParams.RtCalibration != null && calParams.RtCalibration.ModelParams != null)
                        {
                            var mp = calParams.RtCalibration.ModelParams;
                            if (ctx.Diagnostics?.DumpCalibration ?? false)
                            {
                                ctx.Diagnostics?.WriteStage6CalibrationDump(
                                    fileName, mp.LibraryRts, mp.FittedRts);
                            }
                            var rtCal = RTCalibration.FromModelParams(
                                mp.LibraryRts, mp.FittedRts, mp.AbsResiduals,
                                calParams.RtCalibration.ResidualSD);
                            perFileCalibrations[fileName] = rtCal;
                        }

                        // Isolation-window coverage for the gap-fill m/z filter -- read
                        // independent of RT calibration from the isolation_scheme block, so
                        // a SecondPassFDR node with no mzML still gets per-file coverage. Mirrors
                        // Rust's isolation_intervals_from_cal (pipeline.rs).
                        var isoIntervals = IsolationIntervalsFromWindows(
                            calParams.Metadata?.IsolationScheme?.Windows);
                        if (isoIntervals != null)
                            perFileIsolationMz[fileName] = isoIntervals;
                    }
                }
            }
            catch (Exception ex)
            {
                ctx.LogWarning(TextUtil.GetIndentation(1) + string.Format(OspreyTasksResources.PerFileScoringTask_LoadJoinOnlyCalibration___Failed_to_load_calibration_for__0____1_, fileName, ex.Message));
            }
        }

        /// <summary>
        /// Convert calibration.json isolation-scheme windows (<c>[center, width]</c>
        /// pairs) into the half-open <c>[Lo, Hi)</c> gap-fill m/z intervals
        /// (<c>center +/- width/2</c>) the Stage 6 filter consumes. Ports Rust's
        /// <c>isolation_intervals_from_cal</c> (osprey/src/pipeline.rs). Returns
        /// <c>null</c> when no windows are present so the caller records nothing
        /// for that file (an absent entry disables the filter there, as intended).
        /// </summary>
        private static IReadOnlyList<(double Lo, double Hi)> IsolationIntervalsFromWindows(double[][] windows)
        {
            if (windows == null || windows.Length == 0)
                return null;
            var intervals = new List<(double Lo, double Hi)>(windows.Length);
            foreach (var w in windows)
            {
                if (w == null || w.Length < 2)
                    continue;
                double half = w[1] / 2.0;
                intervals.Add((w[0] - half, w[0] + half));
            }
            return intervals.Count > 0 ? intervals : null;
        }

        /// <summary>
        /// Phase B per-file resume: if every output this task writes for the file - the
        /// <c>.scores.parquet</c> and the <c>.calibration.json</c> - carries a current validity
        /// stamp (<see cref="IsFileCurrent"/>), load the stubs + PIN features + best-effort
        /// calibration from disk and skip <see cref="ProcessFile"/>. Otherwise run
        /// <see cref="ProcessFile"/>, whose writes embed this run's stamp. Nothing is cleared
        /// first: each output commits atomically with its own stamp, so a crash between the two
        /// writes leaves one output stale or missing and the file is rescored on resume.
        ///
        /// Returns the per-file <see cref="FdrEntry"/> list (from the
        /// disk load or <see cref="ProcessFile"/>), or <c>null</c> on
        /// <see cref="ProcessFile"/> failure.
        /// </summary>
        private List<FdrEntry> ScoreOrLoadForFile(
            string inputFile,
            string fileName,
            int fileIdx,
            int totalFiles,
            List<LibraryEntry> fullLibrary,
            OspreyConfig config,
            Dictionary<string, string> parquetFooterMetadata,
            ConcurrentDictionary<string, RTCalibration> perFileCalibrations,
            ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>> perFileIsolationMz,
            string validityKey,
            PipelineContext ctx)
        {
            string scoresPath = ParquetScoreCache.GetScoresPath(inputFile);
            if (IsFileCurrent(inputFile, validityKey, ctx) && StubServesThisRun(scoresPath, ctx))
            {
                var loaded = TryLoadStubsAndCalibration(scoresPath, fileName, perFileCalibrations, perFileIsolationMz, ctx);
                if (loaded != null)
                {
                    ctx.LogInfo(string.Format(
                        OspreyTasksResources.PerFileScoringTask_ScoreOrLoadForFile_File__0___1____2__was_already_scored__keeping_it_,
                        fileIdx + 1, totalFiles, fileName));
                    ScoringTaskShared.ReleasePrefetched(inputFile, ctx);
                    return loaded;
                }
                // load failed -- fall through and rescore the file.
            }
            if (_ownModelStamp != null)
            {
                var reused = TryBonusFromUnboostedRun(inputFile, fileName, fileIdx, totalFiles, fullLibrary,
                                 parquetFooterMetadata, perFileCalibrations, perFileIsolationMz, validityKey, ctx) ??
                             TryRetrainFromFeatures(inputFile, fileName, fileIdx, totalFiles, parquetFooterMetadata,
                                 perFileCalibrations, perFileIsolationMz, validityKey, ctx);
                if (reused != null)
                {
                    // Reused from saved results: its spectra are not read.
                    ScoringTaskShared.ReleasePrefetched(inputFile, ctx);
                    return reused;
                }
            }

            ctx.LogInfo(string.Format(OspreyTasksResources.PerFileScoringTask_ScoreOrLoadForFile_Scoring_file__0___1____2_,
                fileIdx + 1, totalFiles, inputFile));
            ctx.LogInfo(LogTag.PATH, LogKey.Format(LogKey.ROUTE_SCORE_FILE, @"{0}/{1}", fileIdx + 1, totalFiles));
            try
            {
                return ProcessFile(inputFile, fileName, fullLibrary, config, parquetFooterMetadata, perFileCalibrations, perFileIsolationMz, ctx);
            }
            finally
            {
                ScoringTaskShared.ReleasePrefetched(inputFile, ctx);
            }
        }

        /// <summary>
        /// Under the protein bonus, when the run's stub and model were written by a run with no
        /// bonus and otherwise the same settings: the bonus is added after the model and the model
        /// never sees it, so the stored model is this run's model and its stored scores are the
        /// calibrated scores the bonus applies to. The bonus is applied to them and the stub and
        /// model written again, without scoring the run or training its model. Null when the run
        /// has no bonus or no such stub and model.
        /// </summary>
        private List<FdrEntry> TryBonusFromUnboostedRun(string inputFile, string fileName, int fileIdx, int totalFiles,
            List<LibraryEntry> fullLibrary, Dictionary<string, string> parquetFooterMetadata,
            ConcurrentDictionary<string, RTCalibration> perFileCalibrations,
            ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>> perFileIsolationMz,
            string validityKey, PipelineContext ctx)
        {
            var proteinBonus = _ownModelProteinBonus.Value;
            if (proteinBonus == null)
                return null;
            var unboostedConfig = ctx.Config.ShallowClone();
            unboostedConfig.ProteinBoost = ProteinBoost.off;
            string unboostedKey = ValidityKey(ctx) + ModelKeyTerms(unboostedConfig);
            string scoresPath = ParquetScoreCache.GetScoresPath(inputFile);
            string modelPath = FirstPassModelIO.RunModelPathFor(inputFile);
            string calibrationPath = CalibrationIO.CalibrationPathForInput(inputFile, ArtifactPaths.ResolveOutputDir(inputFile));
            if (!ArtifactValidity.IsCurrent(calibrationPath, Name, validityKey) ||
                !ArtifactValidity.IsCurrent(scoresPath, Name, unboostedKey + STUB_PARQUET_KEY_TERM) ||
                !ArtifactValidity.IsCurrent(modelPath, Name, unboostedKey))
            {
                return null;
            }
            var featureMask = PinFeatureMask.For(ctx.Config);
            var runModel = FirstPassModelIO.LoadRunModel(modelPath, featureMask);
            if (runModel == null)
                return null;
            // Log text for developers, not displayed in the default output
            ctx.LogInfo(string.Format(@"File {0}/{1}: {2} - adding the protein bonus to the scores of its model in {3}",
                fileIdx + 1, totalFiles, fileName, scoresPath));
            MultiProgressReporter.Current?.BeginSegment();
            var entries = ParquetScoreCache.LoadFdrStubsFromParquet(scoresPath, null, null,
                ScoringTaskShared.StubIdentityFor(fullLibrary));
            // The score rows are the same rows of the same file in the same order, so a mismatch is
            // a defect and stops the run. They carry the score, which the candidate rows do not. The
            // stub writes fragment_coelution_sum from each row's feature vector, so each row gets a
            // vector holding only that feature.
            var stubRows = new List<ParquetScoreCache.StubScoreRow>(entries.Count);
            ParquetScoreCache.ReadStubScoreRows(scoresPath, null, stubRows.Add, out _);
            if (stubRows.Count != entries.Count)
                throw RowMismatch(fileName, scoresPath, entries.Count);
            var scores = new double[entries.Count];
            for (int r = 0; r < entries.Count; r++)
            {
                var entry = entries[r];
                var stubRow = stubRows[r];
                if (stubRow.EntryId != entry.EntryId)
                    throw RowMismatch(fileName, scoresPath, entries.Count);
                scores[r] = stubRow.Score;
                entry.Features = new double[featureMask.VectorLength];
                entry.Features[0] = entry.CoelutionSum;
            }
            var ids = entries.Select(e => e.EntryId).ToArray();
            var labels = entries.Select(e => e.IsDecoy).ToArray();
            var seqs = entries.Select(e => e.ModifiedSequence ?? string.Empty).ToArray();
            MultiProgressReporter.Current?.BeginSegment(SEGMENT_TRAIN);
            scores = PercolatorEngine.ApplyProteinBonus(fileName, ids, labels, seqs, scores, proteinBonus, ctx.Config.RunFdr, ctx,
                ref runModel, out double[] runPrecursorQ, out double[] runPeptideQ);
            for (int r = 0; r < entries.Count; r++)
            {
                entries[r].Score = scores[r];
                entries[r].RunPrecursorQvalue = runPrecursorQ[r];
                entries[r].RunPeptideQvalue = runPeptideQ[r];
            }
            if (!FirstPassModelIO.SaveRunModel(modelPath, runModel, _ownModelStamp))
            {
                // Exception text for internal diagnostics, not displayed to user
                throw new InvalidOperationException(string.Format(
                    @"{0}: the run's own first-pass model could not be written to {1}.", fileName, modelPath));
            }
            MultiProgressReporter.Current?.BeginSegment(SEGMENT_WRITE);
            WriteStubScores(entries, inputFile, fileName, parquetFooterMetadata, featureMask,
                ProteinBestRunValues.FromRows(ids, runModel.ProteinBonusColumn, 0), ctx);
            LoadCalibrationAndIsolation(scoresPath, fileName, perFileCalibrations, perFileIsolationMz, ctx);
            // The lean path keeps no rows; the caller needs only a scored file.
            return new List<FdrEntry>();
        }

        private static InvalidOperationException RowMismatch(string fileName, string scoresPath, int rowCount)
        {
            // Exception text for internal diagnostics, not displayed to user
            return new InvalidOperationException(string.Format(
                @"{0}: the score rows of {1} do not match its {2} candidate rows.", fileName, scoresPath, rowCount));
        }

        /// <summary>
        /// When the run's stub is not current but its features
        /// checkpoint and calibration are: the model settings changed and the features did not, so
        /// the run's own model is trained again from the checkpoint and its stub written again,
        /// without scoring the run. This is the iteration loop of <c>--task FirstPass</c> over a
        /// directory that links each run's checkpoint. Null when there is no current checkpoint.
        /// </summary>
        private List<FdrEntry> TryRetrainFromFeatures(string inputFile, string fileName, int fileIdx, int totalFiles,
            Dictionary<string, string> parquetFooterMetadata,
            ConcurrentDictionary<string, RTCalibration> perFileCalibrations,
            ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>> perFileIsolationMz,
            string validityKey, PipelineContext ctx)
        {
            string featuresPath = ParquetScoreCache.GetFeaturesPath(inputFile);
            string calibrationPath = CalibrationIO.CalibrationPathForInput(inputFile, ArtifactPaths.ResolveOutputDir(inputFile));
            if (!ArtifactValidity.IsCurrent(featuresPath, Name, validityKey) ||
                !ArtifactValidity.IsCurrent(calibrationPath, Name, validityKey))
            {
                return null;
            }
            // Log text for developers, not displayed in the default output
            ctx.LogInfo(string.Format(@"File {0}/{1}: {2} - training its first-pass model again from {3}",
                fileIdx + 1, totalFiles, fileName, featuresPath));
            var featureMask = PinFeatureMask.For(ctx.Config);
            // The checkpoint read stands in for the read segment; the rest of the file's slices
            // before the model are banked, since the run is not calibrated or scored again.
            MultiProgressReporter.Current?.BeginSegment();
            var entries = ParquetScoreCache.LoadFullFdrEntries(featuresPath, featureMask);
            MultiProgressReporter.Current?.BeginSegment(SEGMENT_TRAIN);
            var proteinBest = TrainOwnModelFromEntries(entries, inputFile, fileName, featureMask, ctx);
            MultiProgressReporter.Current?.BeginSegment(SEGMENT_WRITE);
            WriteStubScores(entries, inputFile, fileName, parquetFooterMetadata, featureMask, proteinBest, ctx);
            string scoresPath = ParquetScoreCache.GetScoresPath(inputFile);
            LoadCalibrationAndIsolation(scoresPath, fileName, perFileCalibrations, perFileIsolationMz, ctx);
            // The lean path keeps no rows; the caller needs only a scored file.
            return new List<FdrEntry>();
        }

        /// <summary>
        /// The run's stub scores parquet: the scalar columns and the run's own first-pass scores,
        /// which <paramref name="entries"/> carry, and its protein-best column when the model has
        /// one, under the model key. A first-pass score file an earlier run left beside it is
        /// removed first: its readers prefer it to the stub.
        /// </summary>
        private void WriteStubScores(List<FdrEntry> entries, string inputFile, string fileName,
            Dictionary<string, string> parquetFooterMetadata, PinFeatureSelection featureMask,
            ProteinBestRunValues proteinBest, PipelineContext ctx)
        {
            FileEx.SafeDelete(FdrScoresSidecar.Pass1Path(inputFile));
            string scoresPath = ParquetScoreCache.GetScoresPath(inputFile);
            var swParquet = Stopwatch.StartNew();
            ParquetScoreCache.WriteScoresParquet(scoresPath, entries, StubFooterMetadata(parquetFooterMetadata),
                _libraryById, fileName, false, featureMask.StubColumnsOnly(), true,
                proteinBest != null ? proteinBest.ValueFor : null);
            ctx.LogInfo(string.Format(
                OspreyTasksResources.PerFileScoringTask_ProcessFile_Wrote__0__precursor_candidate_peaks_to__1____2_s_,
                entries.Count, scoresPath, swParquet.Elapsed.TotalSeconds));
        }

        /// <summary>
        /// The run's own first-pass model from its entries and
        /// their features - freshly scored, or read back from the run's features checkpoint.
        /// Each entry's row is its
        /// <see cref="FdrEntry.ParquetIndex"/>, its row in the parquet, and each value is what the
        /// parquet holds for it (a non-finite feature is 0 there, as here), so the model is the
        /// one a reader of a full parquet would train. The scores land on the entries, for the
        /// stub write that follows to carry; the model, its calibration map and protein-best floor
        /// go to the run's model file (<see cref="FirstPassModelIO.RunModelPathFor"/>), which its
        /// second pass scores moved rows with. Returns the run's protein-best column by entry_id,
        /// for the stub, or null when the model has none.
        ///
        /// <para>The entries give up their heavy arrays here: each row's features are copied for
        /// the model and the entry's <see cref="FdrEntry.Features"/> and reference XIC are dropped
        /// as they are, so the run trains with one copy of its features rather than two. Whatever
        /// is to be written from those arrays (the features checkpoint) is written before this is
        /// called; the stub that follows needs only the entry's scalars (issue #4355: the entries
        /// then have the stub shape a parquet load gives them).</para>
        /// </summary>
        private ProteinBestRunValues TrainOwnModelFromEntries(List<FdrEntry> entries, string inputFile, string fileName,
            PinFeatureSelection featureMask, PipelineContext ctx)
        {
            var swModel = Stopwatch.StartNew();
            IDisposable memoryPhase = null;
            MemoryPhases.Next(ref memoryPhase, ctx, @"model rows " + fileName);
            int n = entries.Count;
            var byRow = new FdrEntry[n];
            foreach (var entry in entries)
            {
                if (!entry.ParquetIndex.HasValue)
                {
                    // Exception text for internal diagnostics, not displayed to user
                    throw new InvalidOperationException(string.Format(
                        @"{0}: entry_id {1} reached its first-pass model with no parquet row.", fileName, entry.EntryId));
                }
                byRow[entry.ParquetIndex.Value] = entry;
            }
            int[] fdrIndices = featureMask.FdrFeatureIndices;
            var rows = new OwnModelRows { FeatureRows = new List<double[]>(n) };
            foreach (var entry in byRow)
            {
                // A row scored under this selection usually is the model's vector already (the
                // recorded features are the ones the classifier uses), and the entry gives it up
                // below, so the model takes the row itself and nothing is copied.
                double[] features;
                int[] slots = featureMask.SlotsOf(entry.Features);
                if (slots == null)
                {
                    // Exception text for internal diagnostics, not displayed to user
                    throw new InvalidOperationException(string.Format(
                        @"{0}: entry_id {1} reached its first-pass model with no features.", fileName, entry.EntryId));
                }
                if (featureMask.RowsAreFdrVectors && entry.Features.Length == fdrIndices.Length)
                {
                    features = entry.Features;
                    for (int i = 0; i < features.Length; i++)
                        features[i] = FiniteOrZero(features[i]);
                }
                else
                {
                    features = new double[fdrIndices.Length];
                    for (int i = 0; i < fdrIndices.Length; i++)
                        features[i] = FiniteOrZero(entry.Features[slots[fdrIndices[i]]]);
                }
                double coelutionSum = FiniteOrZero(entry.Features[0]);
                rows.Add(entry.EntryId, entry.Charge, entry.IsDecoy, coelutionSum, entry.ModifiedSequence ?? string.Empty);
                rows.FeatureRows.Add(features);
                entry.Features = null;
                entry.ReferenceXicRts = null;
                entry.ReferenceXicIntensities = null;
            }
            MemoryPhases.End(ref memoryPhase);
            // What the model starts from, with the scoring phase released: the library, the
            // entries as stubs, the model's rows and whatever the reader holds of the next file.
            ProfilerHooks.CaptureRetentionSnapshot(@"perfile-model-start");
            double[] scores = ScoreWithOwnModel(rows, fileName, ctx, out double[] runPrecursorQ, out double[] runPeptideQ,
                out var runModel);
            for (int r = 0; r < n; r++)
            {
                byRow[r].Score = scores[r];
                byRow[r].RunPrecursorQvalue = runPrecursorQ[r];
                byRow[r].RunPeptideQvalue = runPeptideQ[r];
            }
            // Log text for developers, not displayed in the default output
            ctx.LogInfo(LogTag.TIMING, @"{0}: own first-pass model over {1} rows, for its stub scores parquet ({2:F1}s)",
                fileName, n, swModel.Elapsed.TotalSeconds);
            if (runModel == null)
                return null;
            string modelPath = FirstPassModelIO.RunModelPathFor(inputFile);
            if (!FirstPassModelIO.SaveRunModel(modelPath, runModel, OspreyVersion.Stamp(Name, _ownModelKey)))
            {
                // Exception text for internal diagnostics, not displayed to user
                throw new InvalidOperationException(string.Format(
                    @"{0}: the run's own first-pass model could not be written to {1}.", fileName, modelPath));
            }
            // The stub's one protein column: the protein-best value, or under the bonus each entry's
            // bonus, which an entry the run had no row for reads as 0.
            if (runModel.ScoresProteinBonus)
                return ProteinBestRunValues.FromRows(rows.EntryIds, runModel.ProteinBonusColumn, 0);
            return runModel.ProteinBestColumn != null
                ? ProteinBestRunValues.FromRows(rows.EntryIds, runModel.ProteinBestColumn, runModel.ProteinBestFloor)
                : null;
        }

        /// <summary>
        /// The footer metadata of a stub parquet: the run's, marked as a stub and stamped with the
        /// model key and the stub term - it holds the run's own scores, and a run that needs the
        /// features must never take it for a full parquet.
        /// </summary>
        private Dictionary<string, string> StubFooterMetadata(Dictionary<string, string> metadata)
        {
            var stub = ParquetScoreCache.WithStamp(metadata,
                OspreyVersion.Stamp(Name, _ownModelKey + STUB_PARQUET_KEY_TERM));
            stub[ParquetScoreCache.META_FEATURE_COLUMNS] = ParquetScoreCache.FEATURE_COLUMNS_STUB;
            return stub;
        }

        /// <summary>
        /// Whether a current scores parquet can be kept for this run. A full one always can. A stub
        /// holds no features: its key (the model key) is current only for a run under the
        /// own-model arm, and it serves that run when it carries the scores that key vouches for.
        /// </summary>
        private bool StubServesThisRun(string scoresPath, PipelineContext ctx)
        {
            if (!ParquetScoreCache.IsStubScoresParquet(scoresPath))
                return true;
            bool serves = _ownModelStamp != null && ParquetScoreCache.HasScores(scoresPath);
            if (!serves)
            {
                // Log text for developers, not displayed in the default output
                ctx.LogInfo(LogTag.PATH, string.Format(@"not current: {0} (a stub parquet without first-pass scores)", scoresPath));
            }
            return serves;
        }

        /// <summary>
        /// The run's own model over <paramref name="rows"/>: every row's calibrated score and the
        /// two run q-values. The model takes the RUN's configuration, not a file's copy:
        /// <c>ProcessFile</c>'s copy has its threads already divided between the concurrent files,
        /// and the model divides them itself by the same count.
        /// </summary>
        private double[] ScoreWithOwnModel(OwnModelRows rows, string fileName, PipelineContext ctx,
            out double[] runPrecursorQ, out double[] runPeptideQ, out RunFirstPassModel runModel)
        {
            var config = ctx.Config;
            return PercolatorEngine.ScoreRunWithOwnModel(fileName, rows.EntryIds, rows.Charges, rows.IsDecoys,
                rows.CoelutionSums, rows.Peptides, rows.FeatureRows, config, ScoringTaskShared.FdrFeatureInfos(config),
                _ownModelProteinBest.Value, _ownModelProteinBonus.Value, ctx.RunPlan.ScoringFileParallelism, ctx,
                out runPrecursorQ, out runPeptideQ, out runModel);
        }

        private static double FiniteOrZero(double v)
        {
            return double.IsNaN(v) || double.IsInfinity(v) ? 0.0 : v;
        }

        /// <summary>One run's rows for its own model, in parquet row order.</summary>
        private sealed class OwnModelRows
        {
            public readonly List<uint> EntryIds = new List<uint>();
            public readonly List<byte> Charges = new List<byte>();
            public readonly List<bool> IsDecoys = new List<bool>();
            public readonly List<double> CoelutionSums = new List<double>();
            public readonly List<string> Peptides = new List<string>();
            public List<double[]> FeatureRows;

            public void Add(uint entryId, byte charge, bool isDecoy, double coelutionSum, string peptide)
            {
                EntryIds.Add(entryId);
                Charges.Add(charge);
                IsDecoys.Add(isDecoy);
                CoelutionSums.Add(coelutionSum);
                Peptides.Add(peptide);
            }
        }

        /// <summary>
        /// Whether every output this task writes for <paramref name="inputFile"/> carries a
        /// stamp current for this task and <paramref name="validityKey"/>: the one predicate for
        /// "this file is already scored", so the file's outputs are valid together or not at all.
        /// </summary>
        private bool IsFileCurrent(string inputFile, string validityKey, PipelineContext ctx)
        {
            foreach (var output in OutputsForInput(inputFile, ctx.Config))
            {
                string outputKey = OutputValidityKey(ctx, validityKey, output);
                if (!ArtifactValidity.IsCurrent(output, Name, outputKey))
                {
                    LogWhyNotCurrent(output, outputKey, ctx);
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// For an output that exists but is not current, a [PATH] line naming what differs: the
        /// task, the version, or the first term of the key. A refused cache otherwise looks exactly
        /// like a missing one, and the work it costs is the whole extraction of the file.
        /// </summary>
        private void LogWhyNotCurrent(string output, string validityKey, PipelineContext ctx)
        {
            var stamp = ArtifactValidity.ReadStamp(output);
            if (stamp == null)
                return;
            string reason;
            if (!string.Equals(stamp.Task, Name, StringComparison.Ordinal))
                reason = string.Format(@"task {0}", stamp.Task);
            else if (!string.Equals(stamp.Version, OspreyVersion.Current, StringComparison.Ordinal))
                reason = string.Format(@"version {0}, this build {1}", stamp.Version, OspreyVersion.Current);
            else
                reason = FirstKeyDifference(stamp.Key ?? string.Empty, validityKey);
            // Log text for developers, not displayed in the default output
            ctx.LogInfo(LogTag.PATH, string.Format(@"not current: {0} ({1})", output, reason));
        }

        private static string FirstKeyDifference(string stored, string current)
        {
            string[] storedTerms = stored.Split(';');
            string[] currentTerms = current.Split(';');
            int n = Math.Max(storedTerms.Length, currentTerms.Length);
            for (int i = 0; i < n; i++)
            {
                string a = i < storedTerms.Length ? storedTerms[i] : @"(none)";
                string b = i < currentTerms.Length ? currentTerms[i] : @"(none)";
                if (!string.Equals(a, b, StringComparison.Ordinal))
                    return string.Format(@"key term {0}: stored '{1}', this run '{2}'", i + 1, a, b);
            }
            return @"key equal";
        }

        /// <summary>
        /// The <c>--input-files</c> loads (<see cref="Run"/> and
        /// <see cref="RehydrateFromOwnOutputs"/>) have only the lean projection path; the
        /// resident fat-stub load that served a config which may not go lean was removed with
        /// <c>OSPREY_FDR_PROJECTION</c>. The one such config, <c>ExpectReconciledInput</c>,
        /// does not reach either load, so arriving here with it is a routing defect.
        /// </summary>
        private static void AssertLeanProjection(OspreyConfig config)
        {
            if (config.ExpectReconciledInput)
            {
                throw new InvalidOperationException(string.Format(
                    @"A reconciled-input ({0}) configuration reached the per-file scoring load, which has no resident first-pass pool to serve it.",
                    OspreyArgNames.TaskText(OspreyTaskNames.SECOND_PASS_FDR)));
            }
        }

        /// <summary>
        /// One file's declared row count as the <c>int</c> a counts-only projection holds, or a
        /// hard failure naming the file.
        ///
        /// <para>Refuses rather than casting, but note which quantity is actually close to the
        /// edge. A single run reaching 2.1 billion rows is remote - 446-file CHS averages
        /// ~3.0 M per file, so this has ~700x headroom. The COHORT total is the tight one:
        /// 1,342,686,095 across 446 files is already 62% of <c>int.MaxValue</c>, and the
        /// comment beside <c>totalScored</c> puts the wrap at ~505 files for the 4.2 M-per-file
        /// shape. That is why the totals here are <c>long</c>. This guard exists so the
        /// narrowing that feeds them is stated rather than silent, NOT because it is the
        /// likely failure.</para>
        /// </summary>
        private static int RowCountAsInt(long rowCount, string scoresPath)
        {
            if (rowCount < 0 || rowCount > int.MaxValue)
            {
                throw new InvalidDataException(string.Format(
                    OspreyTasksResources.PerFileScoringTask_RowCountAsInt__0__holds__1__rows__more_than_this_version_of_Osprey_can_process___2___,
                    scoresPath, rowCount, int.MaxValue));
            }
            return (int)rowCount;
        }

        /// <summary>
        /// Load a resumed file's RT calibration + gap-fill isolation m/z coverage from its
        /// sibling <c>calibration.json</c> into the shared maps, so a cached-calibration
        /// file gets the same filter input a fresh ProcessFile computes (mirrors Rust's
        /// isolation_intervals_from_cal). Independent of the stub/projection load, so both
        /// <see cref="TryLoadStubsAndCalibration"/> and the lean resume path reuse it.
        /// A failure is logged and swallowed -- calibration is an enrichment, not a gate.
        /// </summary>
        private static void LoadCalibrationAndIsolation(
            string scoresPath,
            string fileName,
            ConcurrentDictionary<string, RTCalibration> perFileCalibrations,
            ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>> perFileIsolationMz,
            PipelineContext ctx)
        {
            try
            {
                string parquetDir = Path.GetDirectoryName(Path.GetFullPath(scoresPath));
                if (parquetDir != null)
                {
                    string calStemPath = Path.Combine(parquetDir, fileName);
                    string calPath = CalibrationIO.CalibrationPathForInput(calStemPath, parquetDir);
                    if (File.Exists(calPath))
                    {
                        var calParams = CalibrationIO.LoadCalibration(calPath);
                        if (calParams.RtCalibration != null && calParams.RtCalibration.ModelParams != null)
                        {
                            var mp = calParams.RtCalibration.ModelParams;
                            var rtCal = RTCalibration.FromModelParams(
                                mp.LibraryRts, mp.FittedRts, mp.AbsResiduals,
                                calParams.RtCalibration.ResidualSD);
                            perFileCalibrations[fileName] = rtCal;
                        }

                        // Rehydrate the gap-fill m/z coverage from the isolation_scheme
                        // block too (independent of RT cal), so a resumed / cached-
                        // calibration file gets the same filter input a fresh ProcessFile
                        // computes. Mirrors Rust's isolation_intervals_from_cal (pipeline.rs).
                        var isoIntervals = IsolationIntervalsFromWindows(
                            calParams.Metadata?.IsolationScheme?.Windows);
                        if (isoIntervals != null)
                            perFileIsolationMz[fileName] = isoIntervals;
                    }
                }
            }
            catch (Exception ex)
            {
                ctx.LogWarning(TextUtil.GetIndentation(1) + string.Format(OspreyTasksResources.PerFileScoringTask_LoadCalibrationAndIsolation___Failed_to_load_calibration_for__0____1_, fileName, ex.Message));
            }
        }

        /// <summary>
        /// Best-effort load of one file's stubs + PIN features from a
        /// <c>.scores.parquet</c> plus the calibration sibling. Returns
        /// the stub list on success or <c>null</c> on a stub/feature read
        /// failure, which the caller (<see cref="ScoreOrLoadForFile"/>) answers by
        /// rescoring the file, so a failure logs a "will rescore" warning. No sequence
        /// pool: the result is one file's own scoring output on its way to that file's
        /// parquet, so pooling it would canonicalize strings nothing holds afterwards.
        /// </summary>
        private static List<FdrEntry> TryLoadStubsAndCalibration(
            string scoresPath,
            string fileName,
            ConcurrentDictionary<string, RTCalibration> perFileCalibrations,
            ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>> perFileIsolationMz,
            PipelineContext ctx)
        {
            List<FdrEntry> stubs;
            try
            {
                // A stub carries no feature vectors to check, and the caller has already found it
                // serves this run. Its rows are not loaded: the lean path keeps none of them, and a
                // stub's peptides come only from the library.
                if (ParquetScoreCache.IsStubScoresParquet(scoresPath))
                {
                    LoadCalibrationAndIsolation(scoresPath, fileName, perFileCalibrations, perFileIsolationMz, ctx);
                    return new List<FdrEntry>();
                }
                stubs = ParquetScoreCache.LoadFdrStubsFromParquet(scoresPath, null, null);
                var features = ParquetScoreCache.LoadPinFeaturesFromParquet(scoresPath, PinFeatureMask.For(ctx.Config));
                if (features.Count != stubs.Count)
                {
                    ctx.LogWarning(TextUtil.GetIndentation(1) + string.Format(
                        OspreyTasksResources.PerFileScoringTask_TryLoadStubsAndCalibration___Resuming___0__has__1__precursor_candidate_peaks_but__2__feature_rows__scoring_it_again_,
                        scoresPath, stubs.Count, features.Count));
                    return null;
                }
                for (int j = 0; j < stubs.Count; j++)
                    stubs[j].Features = features[j];
            }
            catch (Exception ex)
            {
                ctx.LogWarning(TextUtil.GetIndentation(1) + string.Format(
                    OspreyTasksResources.PerFileScoringTask_TryLoadStubsAndCalibration___Resuming__failed_to_load__0____1___scoring_it_again_,
                    scoresPath, ex.Message));
                return null;
            }

            LoadCalibrationAndIsolation(scoresPath, fileName, perFileCalibrations, perFileIsolationMz, ctx);
            return stubs;
        }

        /// <summary>
        /// Process a single mzML file: load spectra, calibrate RT, score coelution.
        /// </summary>
        private List<FdrEntry> ProcessFile(
            string inputFile, string fileName,
            List<LibraryEntry> fullLibrary, OspreyConfig config,
            Dictionary<string, string> parquetFooterMetadata,
            ConcurrentDictionary<string, RTCalibration> perFileCalibrationsOut,
            ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>> perFileIsolationMzOut,
            PipelineContext ctx)
        {
            if (inputFile == null)
                throw new ArgumentNullException(nameof(inputFile));

            // Per-file shallow clone so MS2 calibration's mutation of
            // FragmentTolerance (and any future per-file overrides) does
            // not leak between parallel ProcessFile() calls. Without this
            // the shared OspreyConfig.FragmentTolerance gets clobbered
            // by whichever calibration completes second, causing
            // ~1000-2000 entries per file to score with the wrong
            // (foreign-file-calibrated) tolerance under -MaxParallelFiles>1.
            config = config.ShallowClone();

            // Divide the inner main-search thread budget across concurrent
            // files so total demand stays near core count. With 3 files x
            // 32 threads on a 32-core box, the prior 96-way oversubscription
            // produced 45-95s wall-time variance on Stellar; a fair share
            // (10 threads each) holds the run near steady-state.
            if (ctx.RunPlan.ScoringFileParallelism > 1)
            {
                int perFileThreads = Math.Max(1, config.NThreads / ctx.RunPlan.ScoringFileParallelism);
                ctx.LogInfo(LogTag.BENCH, @"Per-file thread cap: {0} ({1} total / {2} files in parallel)",
                    perFileThreads, config.NThreads, ctx.RunPlan.ScoringFileParallelism);
                config.NThreads = perFileThreads;
            }

            // The scoring phase, in a method of its own so that what it holds - the run's spectra
            // index and MS1, the calibration, the scorer's context - is out of scope before the
            // run's model trains. Only the scored entries come back.
            var scoredEntries = ScoreSpectra(inputFile, fileName, fullLibrary, config,
                perFileCalibrationsOut, perFileIsolationMzOut, ctx);
            if (scoredEntries == null || OspreyEnvironment.ExitAfterCalibration)
                return scoredEntries;
            // The reader's account of this file's spectra closes here rather than when the lane
            // is done with the file: nothing after this point reads them. The lane's hold on the
            // file stays until then, which is what keeps the reader within its budget.
            ScoringTaskShared.ReleasePrefetchedSpectra(inputFile, ctx);
            // What the reader holds of the files after this one, which the model phase inherits.
            if (OspreyEnvironment.LogMemory && ctx.RunPlan.Prefetcher != null)
            {
                ctx.LogInfo(LogTag.Mem(@"read-ahead"), @"{0:F2} GB of spectra peaks resident for the files after {1}",
                    ctx.RunPlan.Prefetcher.ResidentBytes / (1024.0 * 1024.0 * 1024.0), fileName);
            }

            // Retention snapshot at the in-scoring PEAK -- this is the moment the memory
            // work targets. Here scoredEntries still hold every heavy per-entry array
            // (Features / ReferenceXic*) and the library is still resident, but the resident MS2 is
            // gone on the streaming path (dropped above), which is the reduction this
            // snapshot exists to confirm. Those per-entry arrays are dropped a few lines
            // below, as the run's model takes its rows (TrainOwnModelFromEntries), so the later
            // perfile-model-start and perfile-scored-live probes capture only the post-release
            // floor and CANNOT show them -- a forced-GC snapshot never captures unreferenced objects.
            // Deliberately a direct SnapshotReady-gated capture (NOT via a forced-GC [MEM]
            // boundary): a no-op on the batch (no profiler attached), fires only under
            // Profile-Osprey.ps1 -MemoryProfile, and dotMemory forces its own GC so the
            // captured live set is the true retained peak (arrays are live here, so kept).
            ProfilerHooks.CaptureRetentionSnapshot(@"perfile-scoring-peak");

            // Persist the full FdrEntry results (with features) to
            // {stem}.scores.parquet so (a) Stage 5 and 6 can reload each file's
            // rows, and (b) a subsequent --task FirstPassFDR
            // invocation can pick them up without re-running Stages 1-4.
            // Same path convention as Rust (`scores_path_for_input`).
            // Snappy-compressed; cross-impl ZSTD/Snappy compatibility tracked
            // as a Phase 4 follow-up. The metadata dictionary is precomputed
            // in Run() against the original (un-mutated) outer config - see
            // Run() for why. Skipped only in --task FirstPassFDR mode (no Stages 1-4
            // ran here, so there is nothing fresh to persist).
            // Segments 4-6 (features checkpoint, the run's own model, stub write): the parquet
            // build/write reporters in ParquetScoreCache feed the writes, and the training its
            // own reporter (PerFileFirstPassModel).
            MultiProgressReporter.Current?.BeginSegment();
            if (parquetFooterMetadata != null)
            {
                // Each step below as its own memory phase (OSPREY_LOG_MEMORY): what it starts
                // from and what it adds, apart from what scoring left behind.
                IDisposable memoryPhase = null;
                // Reuse the entry-id -> LibraryEntry map Run() built once
                // before the per-file fan-out (WriteScoresParquet needs
                // it to pull sequence / precursor_mz / protein_ids from
                // the library since FdrEntry doesn't carry these).
                var featureMask = PinFeatureMask.For(config);
                // The features checkpoint first, when it is kept - everything Stages 1-4
                // produced, before the run's own model - then the model, on the rows the stub
                // will hold, then the stub that carries its scores.
                if (WritesFeaturesCheckpoint(config))
                {
                    MemoryPhases.Next(ref memoryPhase, ctx, @"features checkpoint " + fileName);
                    string featuresPath = ParquetScoreCache.GetFeaturesPath(inputFile);
                    var swFeatures = Stopwatch.StartNew();
                    ParquetScoreCache.WriteScoresParquet(featuresPath, scoredEntries, parquetFooterMetadata,
                        _libraryById, fileName, ParquetScoreCache.WritesReferenceXic(config), featureMask);
                    ctx.LogInfo(string.Format(
                        OspreyTasksResources.PerFileScoringTask_ProcessFile_Wrote__0__precursor_candidate_peaks_to__1____2_s_,
                        scoredEntries.Count, featuresPath, swFeatures.Elapsed.TotalSeconds));
                }
                int[] rowOrder = ParquetScoreCache.RowOrder(scoredEntries);
                for (int row = 0; row < rowOrder.Length; row++)
                    scoredEntries[rowOrder[row]].ParquetIndex = (uint)row;
                MultiProgressReporter.Current?.BeginSegment(SEGMENT_TRAIN);
                MemoryPhases.End(ref memoryPhase);
                var proteinBest = TrainOwnModelFromEntries(scoredEntries, inputFile, fileName, featureMask, ctx);
                MultiProgressReporter.Current?.BeginSegment(SEGMENT_WRITE);
                MemoryPhases.Next(ref memoryPhase, ctx, @"stub write " + fileName);
                WriteStubScores(scoredEntries, inputFile, fileName, parquetFooterMetadata, featureMask, proteinBest, ctx);
                MemoryPhases.End(ref memoryPhase);
                // The entries are stubs from here (issue #4355): the model took their features
                // and dropped the reference XIC (TrainOwnModelFromEntries), which is the shape
                // LoadFdrStubsFromParquet produces. All N files' entries are held at once for
                // FirstPassFDR, where those arrays would dominate.
            }

            return scoredEntries;
        }

        /// <summary>
        /// The scoring phase of one file: its spectra, its calibration, the coelution scoring and
        /// the two dedup passes. Returns the scored entries, each with its features and reference
        /// XIC; null when the file has no spectra, and an empty list under
        /// <c>OSPREY_EXIT_AFTER_CALIBRATION</c>. Everything else the phase held is unreferenced
        /// when it returns. Extracted from <see cref="ProcessFile"/> as pure code motion.
        /// </summary>
        private List<FdrEntry> ScoreSpectra(
            string inputFile, string fileName,
            List<LibraryEntry> fullLibrary, OspreyConfig config,
            ConcurrentDictionary<string, RTCalibration> perFileCalibrationsOut,
            ConcurrentDictionary<string, IReadOnlyList<(double Lo, double Hi)>> perFileIsolationMzOut,
            PipelineContext ctx)
        {
            IDisposable memoryPhase = null;
            MemoryPhases.Next(ref memoryPhase, ctx, @"read and calibrate " + fileName);
            var context = new ScoringContext(config, fileName);

            // Per-candidate rank-term capture (OSPREY_PICK_DUMP_CANDIDATES): attach a
            // thread-safe collector the scorer appends to under the per-window Parallel.For.
            // Flushed once below, after scoring, to a per-file TSV. Null (zero overhead) when
            // the flag is unset.
            if (OspreyEnvironment.PickDumpCandidates)
                context.PickDump = new PickCandidateDump();

            // Load the per-file spectra as a STREAMING index over the .spectra.bin cache,
            // never materializing the full ~6 GB MS2 List<Spectrum>: Stages 1-4 (calibration
            // + scoring) stream each isolation window on demand. Segment 1/4 (read): the
            // mzML/cache read reporter inside EnsureSpectraCache feeds this file's first
            // progress slice under --parallel-files.
            MultiProgressReporter.Current?.BeginSegment();
            var swParse = Stopwatch.StartNew();
            SpectraWindowIndex windowIndex = ScoringTaskShared.EnsureSpectraCache(
                inputFile, ctx.RunPlan.ScoringFileParallelism > 1, out int unsortedCount, ctx);
            swParse.Stop();

            long inputBytes = 0;
            try
            {
                if (File.Exists(inputFile))
                    inputBytes = new FileInfo(inputFile).Length;
            }
            catch
            {
                inputBytes = 0;
            }

            double parseSeconds = swParse.Elapsed.TotalSeconds;
            if (inputBytes > 0 && parseSeconds > 0.001)
            {
                double mbPerSec = (inputBytes / 1024.0 / 1024.0) / parseSeconds;
                ctx.LogInfo(LogTag.TIMING, @"mzML parsing: {0:F1}s ({1:F1} MB/s)",
                    parseSeconds, mbPerSec);
            }
            else
            {
                ctx.LogInfo(LogTag.TIMING, @"mzML parsing: {0:F1}s", parseSeconds);
            }

            if (windowIndex == null || windowIndex.Ms2Count == 0)
            {
                ctx.LogWarning(string.Format(OspreyTasksResources.PerFileScoringTask_ProcessFile_No_spectra_found_in__0_, inputFile));
                MemoryPhases.End(ref memoryPhase);
                return null;
            }

            // MS1 and the isolation windows come straight from the streaming index (copies of
            // its own small lists); the full MS2 list is never materialized here.
            var ms1Spectra = windowIndex.Ms1Spectra.ToList();
            var isolationWindows = windowIndex.IsolationWindows.ToList();
            ctx.LogInfo(string.Format(
                OspreyTasksResources.PerFileScoringTask_ProcessFile_Loaded__0__MS1_and__1__MS_MS_spectra_with__2__unique_isolation_windows_3_,
                ms1Spectra.Count, windowIndex.Ms2Count, isolationWindows.Count,
                unsortedCount > 0
                    ? @" " + string.Format(OspreyTasksResources.PerFileScoringTask_ProcessFile____0__spectra_had_unsorted_peaks_and_were_sorted__use___verbose_for_detail_, unsortedCount,
                        OspreyArgNames.Text(OspreyArgNames.VERBOSE))
                    : string.Empty));
            ctx.LogInfo(LogTag.COUNT, @"mzML spectra loaded [{0}]: {1} MS2 + {2} MS1",
                fileName, windowIndex.Ms2Count, ms1Spectra.Count);
            ctx.LogInfo(LogTag.COUNT, @"Isolation windows [{0}]: {1}",
                fileName, isolationWindows.Count);

            // Resolve the per-file calibration (load a cached/Rust JSON or
            // compute via Calibrator) and persist the calibration JSON.
            // Segment 2/4 (calibrate): the calibration scoring passes report into it
            // (Calibrator, one sub-range per pass).
            MultiProgressReporter.Current?.BeginSegment();
            RTCalibration rtCalibration = ResolveCalibration(
                inputFile, fileName, fullLibrary, windowIndex, ms1Spectra, isolationWindows,
                context, config, out MzCalibrationResult ms2Cal, out MzCalibrationResult ms1Cal,
                out ModelDiagnosticsData.CalFileRow calDiagnostics, ctx);

            // Harvest the CAL-view per-file diagnostics for this process's --model-diagnostics
            // HTML report. Non-null on every compute path, and always saved beside the
            // calibration (ResolveCalibration); held in memory only when this process writes
            // the report, which otherwise reads them back from disk. FirstPassFdrTask assembles
            // these into ModelDiagnosticsData.Cal. Keyed by file name in input order, mirroring
            // the per-file calibration harvest below. The ConcurrentDictionary field tolerates
            // the parallel per-file fan-out.
            if (calDiagnostics != null && config.ModelDiagnostics)
            {
                _perFileCalibrationDiagnostics[fileName] = calDiagnostics;
                // Record the per-run mass-error unit from the mass calibration (the
                // CalFileRow does not carry it -- it is a per-run scalar). ms1 is
                // authoritative; ms2 covers an uncalibrated ms1 that defaulted its unit.
                if (_calibrationMassUnit == null)
                    _calibrationMassUnit = !string.IsNullOrEmpty(ms1Cal?.Unit) ? ms1Cal.Unit : ms2Cal?.Unit;
            }

            // Calibration-phase memory boundary (companion to the perfile-scoring-peak
            // capture below). The [MEM] line's working_set peak is the calibration
            // high-water mark before scoring pushes it higher; its managed_heap is taken
            // WITHOUT a forced GC, so the transient per-window float[][] XCorr caches the
            // calibration scoring builds and releases per isolation window -- not yet
            // collected here -- are still counted, sizing the calibration peak.
            // The paired retention snapshot forces its own GC first (dotMemory), so it
            // captures the post-calibration FLOOR that scoring inherits (library + spectra)
            // rather than the transient cache. Both are no-ops off a profiling run
            // (OSPREY_LOG_MEMORY unset / no dotMemory attached), so the batch and the
            // regression golden are unaffected; the per-file fan-out reaches this per file.
            ProfilerHooks.LogMemoryStatsIfEnabled(ctx, @"post-calibration");
            ProfilerHooks.CaptureRetentionSnapshot(@"post-calibration");

            // Optional early exit after Stage 3 (calibration only, no main search).
            // Used for Stage 1-3 perf benchmarking and walking up to the main
            // search incrementally without paying the Stage 4 cost.
            if (OspreyEnvironment.ExitAfterCalibration)
            {
                ctx.LogInfo(LogTag.BENCH, @"OSPREY_EXIT_AFTER_CALIBRATION set - exiting after Stage 3 (calibration done)");
                MemoryPhases.End(ref memoryPhase);
                return new List<FdrEntry>();
            }

            // Surface the per-file calibration to Stage 6 reconciliation
            // (multi-file runs only). Threaded calls share a
            // ConcurrentDictionary; null on single-file paths that don't
            // need cross-file consensus.
            if (perFileCalibrationsOut != null && rtCalibration != null)
                perFileCalibrationsOut[fileName] = rtCalibration;

            // Surface the per-file isolation-window m/z coverage alongside the
            // calibration so Stage 6 gap-fill can filter candidates to the m/z
            // ranges this file actually isolated (center +/- width/2). Matches
            // Rust pipeline.rs:4248-4255 / reconciliation.rs; inert for a single
            // sDIA window covering the whole range.
            if (perFileIsolationMzOut != null && isolationWindows.Count > 0)
                perFileIsolationMzOut[fileName] = isolationWindows
                    .Select(w => (w.Center - w.Width / 2.0, w.Center + w.Width / 2.0))
                    .ToList();

            // Run coelution scoring, then drop double-counted features and
            // deduplicate target/decoy pairs per base_id. Extracted to
            // ScoreAndDeduplicate so ProcessFile reads as a sequencer.
            // Segment 3/4 (score): the inner isolation-window Parallel.For reporter
            // in ScoringPipeline feeds this slice -- the long phase that shows the
            // bulk of a file's motion on the aggregate line.
            MultiProgressReporter.Current?.BeginSegment();
            MemoryPhases.Next(ref memoryPhase, ctx, @"score " + fileName);

            // Scoring streams each isolation window's peaks from the same index built at load
            // (Stage 3 calibration used it too), so the full MS2 list is never resident.
            IWindowSpectraProvider spectraProvider =
                new StreamingWindowSpectraProvider(windowIndex, ms2Cal);
            // Scoring takes each window once and last, so a resident window is handed over and
            // freed as it is scored rather than held until the file is done.
            windowIndex.ReleaseWindowsAsLoaded();

            var scoredEntries = ScoreAndDeduplicate(
                fullLibrary, spectraProvider, ms1Spectra, isolationWindows,
                rtCalibration, ms2Cal, ms1Cal, context, config, fileName, ctx);
            MemoryPhases.End(ref memoryPhase);

            // Per-candidate rank-term dump (OSPREY_PICK_DUMP_CANDIDATES): the parallel per-window
            // scoring above accumulated one row per CWT candidate into context.PickDump; write it
            // out now, once, next to the other per-file artifacts. No-op when the flag is unset.
            if (context.PickDump != null)
            {
                string pickPath = Path.Combine(
                    ArtifactPaths.ResolveOutputDir(inputFile),
                    fileName + @".pick_candidates.tsv");
                context.PickDump.Flush(pickPath);
                ctx.LogInfo(string.Format(@"Wrote per-candidate pick dump to {0}", pickPath));
            }

            return scoredEntries;
        }

        /// <summary>
        /// Run coelution scoring across the isolation windows, then apply the two
        /// dedup passes -- double-counting removal (different precursors latched
        /// onto one chromatographic feature) and target/decoy pair-dedup per
        /// base_id. Extracted from <see cref="ProcessFile"/> as pure code motion;
        /// the parity-locked scoring + dedup cores are invoked whole.
        /// </summary>
        private List<FdrEntry> ScoreAndDeduplicate(
            List<LibraryEntry> fullLibrary,
            IWindowSpectraProvider spectraProvider, List<MS1Spectrum> ms1Spectra,
            List<IsolationWindow> isolationWindows,
            RTCalibration rtCalibration,
            MzCalibrationResult ms2Cal, MzCalibrationResult ms1Cal,
            ScoringContext context, OspreyConfig config,
            string fileName, PipelineContext ctx)
        {
            // Run coelution scoring across all isolation windows from the caller's
            // window-spectra source (streaming per window, or the resident fallback).
            // Stage-4 scores a file once; then only DeduplicateDoubleCounting touches
            // the spectra, and it needs only the MS2 RTs the provider carries.
            var swScoring = Stopwatch.StartNew();
            var scoredEntries = ScoringTaskShared.Pipeline(ctx).RunCoelutionScoring(
                fullLibrary, spectraProvider, ms1Spectra,
                isolationWindows, rtCalibration,
                ms2Cal, ms1Cal,
                context);
            swScoring.Stop();
            double scoringSeconds = swScoring.Elapsed.TotalSeconds;
            double ratePerSec = scoringSeconds > 0.001
                ? scoredEntries.Count / scoringSeconds
                : 0.0;
            ctx.LogInfo(LogTag.TIMING, @"Coelution scoring: {0:F1}s ({1} candidates, {2:F0} cand/s)",
                scoringSeconds, scoredEntries.Count, ratePerSec);

            // Distinct candidates, not rows: with overlapping isolation windows ScoreWindow scores
            // a candidate once per window, and the duplicates are only removed below. Counting rows
            // would let the "N of M" line claim more candidates than the library holds.
            var scoredIds = new HashSet<uint>();
            int nScoredTargets = 0, nScoredDecoys = 0;
            foreach (var entry in scoredEntries)
            {
                if (!scoredIds.Add(entry.EntryId))
                    continue;
                if (entry.IsDecoy)
                    nScoredDecoys++;
                else
                    nScoredTargets++;
            }
            ctx.LogInfo(string.Format(
                OspreyTasksResources.PerFileScoringTask_ScoreAndDeduplicate_Scored_peaks_for__0__of__1__precursor_candidates___2__targets___3__decoys__in__4_,
                scoredIds.Count,
                fullLibrary.Count,
                nScoredTargets,
                nScoredDecoys,
                fileName));

            // Drop double-counted entries (different precursors that latch
            // onto the same chromatographic feature within an isolation
            // window). Mirrors osprey/crates/osprey/src/pipeline.rs at the
            // same call site, between scoring and pair-deduplication.
            scoredEntries = ScoringTaskShared.Pipeline(ctx).DeduplicateDoubleCounting(
                scoredEntries, fullLibrary, spectraProvider.Ms2RetentionTimes, ms2Cal,
                isolationWindows, config);
            nScoredTargets = scoredEntries.Count(e => !e.IsDecoy);
            nScoredDecoys = scoredEntries.Count(e => e.IsDecoy);
            ctx.LogInfo(LogTag.COUNT, @"Coelution scored [{0}]: {1} peaks ({2} targets, {3} decoys)",
                fileName, scoredEntries.Count, nScoredTargets, nScoredDecoys);

            // Deduplicate: keep best target and best decoy per base_id
            int nBeforeDedup = scoredEntries.Count;
            scoredEntries = ScoringTaskShared.Pipeline(ctx).DeduplicatePairs(scoredEntries);
            int nAfterDedup = scoredEntries.Count;
            ctx.LogInfo(LogTag.COUNT, @"Deduplication [{0}]: {1} -> {2} ({3} removed)",
                fileName, nBeforeDedup, nAfterDedup, nBeforeDedup - nAfterDedup);

            return scoredEntries;
        }

        /// <summary>
        /// Resolve the per-file RT/MS1/MS2 calibration: compute it via
        /// <see cref="Calibrator"/>, then persist the full calibration JSON
        /// next to the input. Returns the RT calibration (null
        /// when disabled / not computed); <paramref name="ms2Cal"/> and
        /// <paramref name="ms1Cal"/> receive the mass calibrations (Uncalibrated
        /// when none). Extracted from ProcessFile (pure code motion).
        /// </summary>
        private RTCalibration ResolveCalibration(
            string inputFile, string fileName,
            List<LibraryEntry> fullLibrary, SpectraWindowIndex windowIndex,
            List<MS1Spectrum> ms1Spectra,
            List<IsolationWindow> isolationWindows,
            ScoringContext context, OspreyConfig config,
            out MzCalibrationResult ms2Cal, out MzCalibrationResult ms1Cal,
            out ModelDiagnosticsData.CalFileRow calDiagnostics,
            PipelineContext ctx)
        {
            RTCalibration rtCalibration = null;
            ms2Cal = MzCalibrationResult.Uncalibrated();
            ms1Cal = MzCalibrationResult.Uncalibrated();
            // CAL-view per-file diagnostics for --model-diagnostics; null when calibration
            // is off and on a normal run.
            calDiagnostics = null;
            // The wide pre-calibration RT tolerance (the "before" number in the
            // console calibration summary). Set by the compute path below; stays 0
            // when calibration is off (no summary emitted then).
            double calInitialRtTolerance = 0.0;
            // Total matches scored during pass 1 of calibration; threaded
            // into CalibrationMetadata.NumSampledPrecursors to match Rust's
            // accumulated_matches.len() (Stellar Single: 192289). Stays 0
            // when calibration is off.
            int numSampledPrecursorsForMetadata = 0;

            if (config.RtCalibration.Enabled)
            {
                var swCal = Stopwatch.StartNew();
                rtCalibration = new Calibrator(ctx).RunCalibration(
                    fullLibrary, windowIndex, ms1Spectra, context,
                    out ms1Cal, out ms2Cal, out numSampledPrecursorsForMetadata,
                    out calInitialRtTolerance, out calDiagnostics);
                swCal.Stop();
                int nPoints = rtCalibration != null ? rtCalibration.Stats().NPoints : 0;
                ctx.LogInfo(LogTag.TIMING, @"RT calibration: {0:F1}s ({1} calibration points)",
                    swCal.Elapsed.TotalSeconds, nPoints);

                // Curated calibration summary on the DEFAULT console (issue #4364):
                // the RT window before vs. after, the final search-window half-width
                // (and how fast/usable that makes the search), and the MS1/MS2 mass
                // corrections + applied tolerances. The detailed per-pass lines stay
                // at --verbose inside the Calibrator.
                EmitCalibrationSummary(ctx, config, fileName,
                    rtCalibration, ms1Cal, ms2Cal, calInitialRtTolerance);
            }

            // Dump 11 calibration summary scalars (MS1/MS2 mean/sd/count/
            // tolerance + RT n_points/r_squared/residual_sd) so the final
            // calibration state can be diff'd against Rust's cal JSON.
            ctx.Diagnostics?.WriteCalibrationSummary(rtCalibration, ms1Cal, ms2Cal);

            // Save the full calibration state to {inputStem}.calibration.json
            // in the same directory as the mzML input. Same schema as Rust,
            // so either tool can read the other's. Enables HPC "compute cal
            // once, reuse on another node".
            try
            {
                var calParams = new CalibrationParams
                {
                    Metadata = new CalibrationMetadata
                    {
                        CalibrationSuccessful = rtCalibration != null,
                        // Match Rust's CalibrationMetadata field semantics
                        // (osprey/src/pipeline.rs:1144-1145):
                        //   num_confident_peptides = LOESS points used by the
                        //     fit actually saved (post-S/N filter)
                        //   num_sampled_precursors = total matches scored
                        //     during sampling (pre any q-value / S/N filter)
                        NumConfidentPeptides = rtCalibration != null
                            ? rtCalibration.Stats().NPoints
                            : 0,
                        NumSampledPrecursors = numSampledPrecursorsForMetadata,
                        Timestamp = DateTime.UtcNow.ToString(@"o"),
                        // DIA isolation scheme (from the first MS2 cycle) so an HPC
                        // SecondPassFDR node with no mzML can rehydrate the gap-fill m/z
                        // filter's per-file coverage. Mirrors Rust's
                        // CalibrationMetadata.isolation_scheme (pipeline.rs).
                        IsolationScheme = BuildIsolationScheme(isolationWindows)
                    },
                    Ms1Calibration = MzCalibrationJson.FromResult(ms1Cal),
                    Ms2Calibration = MzCalibrationJson.FromResult(ms2Cal),
                    // Persist the final RT search-window half-width too (issue #4364)
                    // so the JSON records the value the console highlights; pass the
                    // config's RT-tolerance clamps used at scoring time.
                    RtCalibration = RTCalibrationJson.FromRTCalibration(rtCalibration,
                        config.RtCalibration.MinRtTolerance, config.RtCalibration.MaxRtTolerance,
                        config.RtCalibration.MinCalibrationPoints),
                    SecondPassRt = null,
                    // The calibration view's row for this run. Only this phase holds the matches it
                    // is binned from, so a report built by any later process - a resume, an HPC
                    // join, --model-diagnostics added afterwards - reads it from here (P16).
                    ModelDiagnostics = ModelDiagnosticsReport.CalibrationDiagnosticsToJson(calDiagnostics,
                        !string.IsNullOrEmpty(ms1Cal?.Unit) ? ms1Cal.Unit : ms2Cal?.Unit)
                };
                // ArtifactPaths.ResolveOutputDir routes the calibration JSON to
                // the configured output dir (or the input's own directory by
                // default), matching where the resume-existence check looks.
                string calPath = CalibrationIO.CalibrationPathForInput(inputFile, ArtifactPaths.ResolveOutputDir(inputFile));
                CalibrationIO.SaveCalibration(calParams, calPath, _outputStamp);
                ctx.LogInfo(string.Format(OspreyTasksResources.PerFileScoringTask_ResolveCalibration_Saved_calibration_to__0_, calPath));
            }
            catch (Exception ex)
            {
                ctx.LogWarning(string.Format(OspreyTasksResources.PerFileScoringTask_ResolveCalibration_Failed_to_save_the_calibration_file___0_, ex.Message));
            }

            return rtCalibration;
        }

        /// <summary>
        /// Build the DIA <see cref="IsolationSchemeJson"/> block persisted in
        /// calibration.json from a file's isolation windows, so an HPC
        /// SecondPassFDR node (which has no mzML) can rehydrate the gap-fill m/z filter's
        /// coverage. Windows are stored as <c>[center, width]</c> pairs; the scalar
        /// summary fields (num_windows / mz_min / mz_max / typical_width /
        /// uniform_width) mirror Rust's IsolationScheme (osprey/src/pipeline.rs
        /// extract_isolation_scheme). Returns <c>null</c> for an empty window list
        /// so the metadata omits the block (matching Rust's <c>Option::None</c>).
        /// </summary>
        private static IsolationSchemeJson BuildIsolationScheme(List<IsolationWindow> isolationWindows)
        {
            if (isolationWindows == null || isolationWindows.Count == 0)
                return null;
            var windows = new double[isolationWindows.Count][];
            double widthSum = 0.0;
            for (int i = 0; i < isolationWindows.Count; i++)
            {
                var w = isolationWindows[i];
                windows[i] = new[] { w.Center, w.Width };
                widthSum += w.Width;
            }
            double typicalWidth = widthSum / isolationWindows.Count;
            bool uniformWidth = true;
            for (int i = 0; i < isolationWindows.Count; i++)
            {
                if (Math.Abs(isolationWindows[i].Width - typicalWidth) >= 0.5)
                {
                    uniformWidth = false;
                    break;
                }
            }
            // SpectraWindowIndex sorts its windows by center, so first/last are min/max
            // -- matches Rust's mz_min/mz_max taken from the sorted window list.
            return new IsolationSchemeJson
            {
                NumWindows = isolationWindows.Count,
                MzMin = isolationWindows[0].Center,
                MzMax = isolationWindows[isolationWindows.Count - 1].Center,
                TypicalWidth = typicalWidth,
                UniformWidth = uniformWidth,
                Windows = windows,
            };
        }

        /// <summary>
        /// Emit the curated per-file calibration summary on the DEFAULT console
        /// (issue #4364). One compact block flagging the RT window before vs. after
        /// calibration (initial wide tolerance -> final search-window half-width),
        /// a fit-quality number (MAD / residual SD / R^2 / n), and the MS1/MS2
        /// systematic mass corrections with their applied tolerance windows and
        /// units. This is Mike's "is the AI library usable / how fast will the
        /// search be" sanity check. The detailed per-pass lines stay at --verbose
        /// inside the Calibrator; this promotes only the summary. Numeric values are
        /// formatted with the current culture, like the rest of the log.
        /// Called only on the compute path (a loaded cal JSON is silent).
        /// </summary>
        private static void EmitCalibrationSummary(
            PipelineContext ctx, OspreyConfig config, string fileName,
            RTCalibration rtCalibration,
            MzCalibrationResult ms1Cal, MzCalibrationResult ms2Cal,
            double initialRtTolerance)
        {
            ctx.LogInfo(string.Format(OspreyTasksResources.PerFileScoringTask_EmitCalibrationSummary_Calibration_summary___0___, fileName));

            if (rtCalibration == null)
            {
                ctx.LogInfo(TextUtil.GetIndentation(1) + OspreyTasksResources.PerFileScoringTask_EmitCalibrationSummary___RT__calibration_failed___using_fallback_RT_tolerance);
            }
            else
            {
                var stats = rtCalibration.Stats();
                double rawTolerance = RTCalibration.SearchWindowRaw(stats.MAD);
                double finalTolerance = RTCalibration.SearchWindowHalfWidth(
                    stats.MAD, stats.NPoints,
                    config.RtCalibration.MinRtTolerance, config.RtCalibration.MaxRtTolerance,
                    config.RtCalibration.MinCalibrationPoints);
                string beforeStr = initialRtTolerance.ToString(@"F2", CultureInfo.CurrentCulture);
                string rawStr = rawTolerance.ToString(@"F2", CultureInfo.CurrentCulture);
                string finalStr = finalTolerance.ToString(@"F2", CultureInfo.CurrentCulture);
                string rtToleranceLine;
                if (double.IsNaN(finalTolerance))
                {
                    // Degenerate calibration (e.g. NaN MAD): no usable spread to report.
                    rtToleranceLine = TextUtil.GetIndentation(1) + string.Format(
                        OspreyTasksResources.PerFileScoringTask_EmitCalibrationSummary___RT_tolerance______0__min_before____undetermined_after_calibration__no_usable_RT_spread_,
                        beforeStr);
                }
                else if (rawStr == finalStr)
                {
                    // In range, or a clamp too small to show at this precision: a single
                    // value is unambiguous, so skip the computed-vs-clamp call-out.
                    rtToleranceLine = TextUtil.GetIndentation(1) + string.Format(
                        OspreyTasksResources.PerFileScoringTask_EmitCalibrationSummary___RT_tolerance______0__min_before________1__min_after_calibration,
                        beforeStr, finalStr);
                }
                else if (finalTolerance > rawTolerance)
                {
                    // The computed 3*MAD*1.4826 was tighter than the floor: show the
                    // computed tolerance and the floor actually in use.
                    rtToleranceLine = TextUtil.GetIndentation(1) + string.Format(
                        OspreyTasksResources.PerFileScoringTask_EmitCalibrationSummary___RT_tolerance______0__min_before________1__min_computed__3_MAD_1_4826___using_____2__min_,
                        beforeStr, rawStr, finalStr);
                }
                else
                {
                    // finalTolerance < rawTolerance: the computed value exceeded the
                    // ceiling, so show the computed tolerance and the cap in use.
                    rtToleranceLine = TextUtil.GetIndentation(1) + string.Format(
                        OspreyTasksResources.PerFileScoringTask_EmitCalibrationSummary___RT_tolerance______0__min_before________1__min_computed__3_MAD_1_4826___capped_at_____2__,
                        beforeStr, rawStr, finalStr);
                }
                ctx.LogInfo(rtToleranceLine);
                ctx.LogInfo(TextUtil.GetIndentation(1) + string.Format(
                    OspreyTasksResources.PerFileScoringTask_EmitCalibrationSummary___RT_fit__MAD__0__min__residual_SD__1__min__R_2__2___n__3__points,
                    stats.MAD, stats.ResidualSD, stats.RSquared, stats.NPoints));
            }

            EmitMassCalibrationLine(ctx, @"MS1", OspreyTasksResources.PerFileScoringTask_EmitCalibrationSummary_precursor, ms1Cal);
            EmitMassCalibrationLine(ctx, @"MS2", OspreyTasksResources.PerFileScoringTask_EmitCalibrationSummary_fragment, ms2Cal);
        }

        /// <summary>
        /// One console line for an MS1/MS2 mass calibration in the summary block:
        /// systematic correction (mean offset), SD, and the applied tolerance window
        /// (|mean| + 3*SD), all in the calibration's unit. Reports "not calibrated"
        /// when the level had no usable errors.
        /// </summary>
        private static void EmitMassCalibrationLine(
            PipelineContext ctx, string level, string matchNoun, MzCalibrationResult cal)
        {
            if (cal == null || !cal.Calibrated)
            {
                ctx.LogInfo(TextUtil.GetIndentation(1) + string.Format(OspreyTasksResources.PerFileScoringTask_EmitMassCalibrationLine____0__mass__not_calibrated, level));
                return;
            }
            double tolerance = cal.AdjustedTolerance ?? (Math.Abs(cal.Mean) + 3.0 * cal.SD);
            ctx.LogInfo(TextUtil.GetIndentation(1) + string.Format(
                OspreyTasksResources.PerFileScoringTask_EmitMassCalibrationLine____0__mass__correction__1___2___SD__3___2___tolerance_____4___2___n__5___6__matches_,
                level, cal.Mean, MzCalibration.GetUnitText(cal.Unit), cal.SD, tolerance, cal.Count, matchNoun));
        }

    }
}

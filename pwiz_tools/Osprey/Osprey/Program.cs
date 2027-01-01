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
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using pwiz.CarafeSharp.Contracts;
using pwiz.CarafeSharp.Proteome;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Core;
using pwiz.Osprey.IO;
using pwiz.Osprey.Tasks;
using pwiz.Osprey.Tasks.ModelDiagnostics;

namespace pwiz.Osprey
{
    /// <summary>
    /// Command-line entry point for Osprey.
    /// Parses CLI arguments and launches the analysis pipeline.
    /// Port of osprey/src/main.rs.
    /// </summary>
    static class Program
    {
        // The logical osprey version (stamped into the blib + score caches and
        // used for cache-compat) is OspreyVersion.Current in Osprey.Core,
        // derived from the build version (Skyline YEAR.ORDINAL.BRANCH.DOY scheme).
        //
        // Known limitation: the --decoys-in-library reconciliation path (pairing
        // library-supplied decoys by base_id rather than stripping a DECOY_ prefix
        // in consensus-RT + reconciliation planning) is not yet ported. Reverse-
        // decoy mode (Stellar, DecoysInLibrary=false) is unaffected; datasets run
        // with --decoys-in-library are.

        // All user-visible output funnels through one CommandStatusWriter so the
        // --timestamp / --memstamp / --log-file options (added in later commits) apply
        // uniformly. Defaults to stderr; --version / --help stay on stdout.
        private static CommandStatusWriter _out = new CommandStatusWriter(Console.Error);

        // Exit codes, as Skyline's command line defines them.
        internal const int EXIT_CODE_SUCCESS = 0;
        internal const int EXIT_CODE_FAILURE_TO_START = 1;
        internal const int EXIT_CODE_RAN_WITH_ERRORS = 2;


        // The caller's writer (stderr from Main), kept after a --log-file swap replaces _out,
        // so an error reported before the swap still counts when the exit code is reconciled.
        private static CommandStatusWriter _consoleOut = _out;

        static int Main(string[] args)
        {
            // Japanese and Chinese text written to a console in a code page that cannot hold it
            // (the OEM code page of an English-locale Windows, or Shift-JIS / GBK where the reader
            // expects UTF-8, as in "--help html > help.html") arrives as '?' or mojibake. As in
            // SkylineCmd's EncodingManager, switch the console to UTF-8 for the run and put it back.
            Encoding startEncoding = UsesTranslatedText(args) ? SwitchConsoleEncoding(new UTF8Encoding(false)) : null;
            _updateNotice = OspreyUpdate.BeginNotice();
            try
            {
                int exitCode = RunCommand(args, new CommandStatusWriter(Console.Error));
                WriteUpdateNotice();
                return exitCode;
            }
            finally
            {
                if (startEncoding != null)
                    SwitchConsoleEncoding(startEncoding);
            }
        }

        // What to write the notice of a newer version with: for a released copy run at a
        // terminal from Main, so never for a script, a cluster job or an in-process test
        private static CommandLineUpdate _updateNotice;

        /// <summary>
        /// Writes the notice of a newer version, when there is one to give, last of all so
        /// that it is what the user is left looking at. To the error stream itself, not the
        /// run's log: it is about the program, not the run.
        /// </summary>
        internal static void WriteUpdateNotice()
        {
            try
            {
                _updateNotice?.WriteNotice(Console.Error);
            }
            catch (Exception)
            {
                // Telling of a newer version is a courtesy that must never cost a run
            }
            _updateNotice = null;
        }

        /// <summary>
        /// True when this run may write Japanese or Chinese: an explicit <c>--culture</c> (SkylineCmd's
        /// rule), or a UI language Osprey ships translations for.
        /// </summary>
        private static bool UsesTranslatedText(string[] args)
        {
            try
            {
                if (OspreyCommandArgs.FindValue(args, OspreyCommandArgs.ARG_INTERNAL_CULTURE) != null)
                    return true;
            }
            catch (Exception)
            {
                // A malformed --culture is reported by RunCommand; decide from the UI language.
            }
            string language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return language == @"ja" || language == @"zh";
        }

        /// <summary>
        /// Sets the console output encoding, returning the one it replaced, or null when there is
        /// no console to change (output redirected by a host that refuses it).
        /// </summary>
        private static Encoding SwitchConsoleEncoding(Encoding encoding)
        {
            try
            {
                Encoding previous = Console.OutputEncoding;
                Console.OutputEncoding = encoding;
                return previous;
            }
            catch (IOException)
            {
                return null;
            }
            catch (PlatformNotSupportedException)
            {
                return null;
            }
        }

        /// <summary>
        /// Run one command line in this process, writing to <paramref name="consoleOut"/>, and
        /// return the exit code - Skyline's <c>CommandLineRunner.RunCommand</c>. Tests call it so
        /// a failing command line can be debugged in place instead of in a child process.
        /// </summary>
        internal static int RunCommand(string[] args, CommandStatusWriter consoleOut)
        {
            _out = _consoleOut = consoleOut;
            // Before parsing, so a warning OspreyCommandArgs raises while parsing reaches the
            // caller's writer too; the --log-file swap later re-points it.
            CommandOutput.Out = _out;
            // One command line is one run, however many a test runs in this process: nothing
            // keyed by library entry id may carry over, since the next run's library reuses them.
            FdrScoresSidecar.BeginRun();
            // Before anything is written, so every line - a parse error included - is in the
            // requested culture. A test runs a command line in process, so the scope also puts
            // the caller's culture back.
            using (CreateCultureScope(args, out string cultureError))
            {
                try
                {
                    if (cultureError != null)
                    {
                        LogError(cultureError);
                        return ReconcileExitCode(EXIT_CODE_FAILURE_TO_START);
                    }
                    return ReconcileExitCode(Run(args));
                }
                finally
                {
                    // A --log-file swap replaced _out; flush and close that writer, never the caller's.
                    if (!ReferenceEquals(_out, _consoleOut))
                    {
                        _out.Flush();
                        _out.Dispose();
                    }
                }
            }
        }

        /// <summary>
        /// A scope for the culture named by <c>--culture</c>, or null when there is none. A name
        /// .NET does not know, or no name at all, also gives null, with <paramref name="error"/>
        /// set to the message (.NET's own, already localized, for an unknown name), and the run
        /// stops there.
        /// </summary>
        internal static CultureScope CreateCultureScope(string[] args, out string error)
        {
            error = null;
            try
            {
                string cultureName = OspreyCommandArgs.FindValue(args, OspreyCommandArgs.ARG_INTERNAL_CULTURE);
                return cultureName == null ? null : new CultureScope(CultureInfo.GetCultureInfo(cultureName));
            }
            catch (ArgumentException ex)
            {
                // A CultureNotFoundException (a name .NET does not know), or --culture with no value.
                error = ex.Message;
                return null;
            }
        }

        /// <summary>
        /// Make the exit code and the log agree, as Skyline's <c>CommandLine.Run</c> does: an
        /// "Error:" line under a success code becomes <see cref="EXIT_CODE_RAN_WITH_ERRORS"/>,
        /// and a failure code with no "Error:" line gets one. Either case also writes a
        /// <c>[PATH] exit-reconciled</c> line, because it means some code path reported an error
        /// without failing, or failed without saying why - which the regression gate fails on.
        /// </summary>
        private static int ReconcileExitCode(int exitCode)
        {
            bool errorReported = _consoleOut.IsErrorReported || _out.IsErrorReported;
            var agreement = GetExitAgreement(exitCode, errorReported);
            if (agreement.Mismatch != null)
                LogInfo(LogTag.PATH, LogKey.Format(LogKey.ROUTE_EXIT_RECONCILED, agreement.Mismatch));
            if (agreement.NeedsErrorLine)
                LogError(OspreyResources.Program_ReconcileExitCode_Failure_occurred__Exiting___);
            return agreement.ExitCode;
        }

        /// <summary>
        /// The decision behind <see cref="ReconcileExitCode"/>, free of process state so it can be
        /// tested: the exit code to return, whether an "Error:" line must still be written, and the
        /// mismatch that forced either (null when the code and the log already agree).
        /// </summary>
        internal static (int ExitCode, bool NeedsErrorLine, string Mismatch) GetExitAgreement(
            int exitCode, bool errorReported)
        {
            if (exitCode == EXIT_CODE_SUCCESS && errorReported)
                return (EXIT_CODE_RAN_WITH_ERRORS, false, @"error-with-success");
            if (exitCode != EXIT_CODE_SUCCESS && !errorReported)
                return (exitCode, true, @"failure-without-error");
            return (exitCode, false, null);
        }

        private static int Run(string[] args)
        {
            // Route OspreyDiagnostics dump messages through the same logging
            // channel as the rest of the pipeline so bisection logs appear
            // alongside normal output.
            OspreyDiagnosticsLog.Log = OspreyLog.Out;

            if (args.Length == 0)
            {
                // No args is a usage error, so the prompt goes to stderr (_out wraps
                // Console.Error); an explicit --help instead writes to stdout (see
                // OspreyCommandArgs.PrintUsage).
                OspreyCommandArgs.PrintUsage(null, _out);
                LogError(OspreyResources.Program_Run_No_arguments_were_given__see_the_usage_above_);
                return EXIT_CODE_FAILURE_TO_START;
            }

            IDisposable trainingSearchScope = null;
            try
            {
                // Scan args for the HPC task selector up front so error
                // messages name the task before any other argument is parsed. A single
                // `--task <Name>` runs exactly one pipeline stage (HPC: one
                // node = one task) - the selected stage is the only one the driver
                // includes (OspreyConfig.Includes) - and the task sets whatever behavior
                // flag its selection implies. Default (no --task) runs the full
                // straight-through pipeline. Any unrecognized flag (including
                // the retired --no-join / --join-only / --join-at-pass) fails
                // fast in ParseArgs. FindValue reads the argument the way the parser does,
                // so the two cannot disagree about what selected the task.
                string taskName;
                try
                {
                    taskName = OspreyCommandArgs.FindValue(args, OspreyCommandArgs.ARG_TASK);
                }
                catch (ArgumentException ex)
                {
                    LogError(ex.Message);
                    return EXIT_CODE_FAILURE_TO_START;
                }

                // The one task set for this run. The selection is looked up in it and the
                // pipeline comes from it, so the two hold the same instances and a stage
                // can ask whether it IS the selection by reference.
                var tasks = OspreyTasks.Create();
                OspreyTask selectedTask = null;
                // The one command's library phases are tasks of its workflow, not of the pipeline:
                // a phase selects no stage, and the workflow runs it alone.
                string libraryPhase = taskName != null ? LibraryBuildConfig.FindPhase(taskName) : null;
                if (taskName != null && libraryPhase == null)
                {
                    string taskErr = ResolveTask(taskName, tasks, out selectedTask);
                    if (taskErr != null)
                    {
                        LogError(taskErr);
                        return EXIT_CODE_FAILURE_TO_START;
                    }
                }

                OspreyConfig config;
                LibraryBuildSettings librarySettings;
                try
                {
                    config = OspreyCommandArgs.ParseArgs(args, out librarySettings);
                    // A command about a newer version of Osprey is the whole command line, and
                    // refused beside other arguments rather than run without them
                    if (config.UpdateCommand.HasValue)
                    {
                        if (config.UpdateCommandNotAlone != null)
                        {
                            CommandLineUpdate.WriteNotAlone(_out, config.UpdateCommandNotAlone, config.UpdateCommandOtherArguments);
                            return EXIT_CODE_FAILURE_TO_START;
                        }
                        // What it says is the answer, so no notice of the same thing after it
                        _updateNotice = null;
                        return OspreyUpdate.RunCommand(config.UpdateCommand.Value, _out);
                    }
                    // --install-cuda-runtime is a command of its own: the download, then exit, with
                    // no inputs, no output and no search to validate - but with --log-file honoured,
                    // since a cluster's login node keeps the record there.
                    if (config.LibraryBuild.InstallCudaRuntime)
                    {
                        if (!OpenOutput(config))
                            return EXIT_CODE_FAILURE_TO_START;
                        CommandOutput.Out = _out;
                        return new OspreyTorchRuntimes(config.LibraryBuild).Install();
                    }
                    CanonicalizeOutputPaths(config);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is FileNotFoundException || ex is InvalidDataException ||
                                           ex is NotSupportedException)
                {
                    // A usage error, not a failure: the parser threw it to name the argument,
                    // so the message IS the diagnosis, and a type name plus a stack through
                    // the parser would only bury it. Reported the way the ValidateArgs errors
                    // below are. Anything else the parser throws is a defect and falls through
                    // to the sink at the bottom of Main with its frames intact.
                    //
                    // These are what the parser raises ON PURPOSE (NotSupportedException is
                    // CarafeSharp's refusal of an unported option among the library-build ones),
                    // and the list is deliberately narrower than it reads: FileNotFoundException, not
                    // IOException, because --input-list throws the former for the missing-file
                    // case a user can fix, while File.ReadAllLines can throw a sharing or
                    // device IOException that is NOT a usage error and needs its type, inner
                    // exception and stack. Numeric values reach ParseInt / ParseDouble, which
                    // convert FormatException into an ArgumentException naming the flag, so
                    // no parse failure needs an entry of its own here.
                    LogError(ex.Message);
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // --task selects one task and, with it, the pipeline it runs - the canonical
                // stages, or a selector's own list (OspreyTasks.PipelineFor). Membership is
                // one rule over the two (OspreyConfig.Includes); the task sets whatever
                // behavior flag its selection implies (OspreyTask.ApplySelection) - a stop
                // boundary, the reconciled-footer gate, the report flag the diagnostics
                // selector stands for. All of it derives from --task and from nothing else,
                // which is what let the input KIND retire: it was the OTHER seam saying the
                // same thing.
                var pipeline = tasks.PipelineFor(selectedTask);
                config.SelectTask(selectedTask, pipeline);
                config.LibraryBuild.Phase = libraryPhase;

                // Apply the output / cache directory overrides process-wide so
                // every per-file artifact path helper (scores parquet, spectra
                // cache, calibration JSON, FDR / reconciliation sidecars) writes
                // to the configured location. Null leaves the historical behavior
                // (each artifact in its input file's own directory).
                ArtifactPaths.OutputDir = config.OutputDir;
                ArtifactPaths.CacheDir = config.CacheDir;

                string err = ValidateArgs(config, out var analysis);
                if (err != null)
                {
                    LogError(err);
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // A stage node of the one command (--fasta with a stage --task) runs the analysis the
                // workflow derives: the output's search, or with --training-search the tuning runs'
                // search, which writes into a folder of its own and reads the output's spectra cache.
                if (!ReferenceEquals(analysis, config))
                {
                    if (config.LibraryBuild.TrainingSearch)
                        trainingSearchScope = LibraryBuildWorkflow.EnterTrainingSearch(analysis, !config.PrintTaskFiles);
                    config = analysis;
                }

                // --task-files describes the task and runs nothing, so it is answered here: before
                // --log-file takes the output (the list is what the caller reads), before any
                // directory is created and before anything is checked on disk - a node's files are
                // what a harness asks about before the node has them.
                if (config.PrintTaskFiles)
                {
                    // Refused as the run is, below: a list for a mode the run will not start
                    // under would have a harness stage files for nodes that then abort.
                    if (OspreyEnvironment.Pass2QValueUnrecognized)
                    {
                        LogError(Pass2QValueUnrecognizedMessage());
                        return EXIT_CODE_FAILURE_TO_START;
                    }
                    return PrintTaskFiles(config, pipeline, librarySettings);
                }

                // --device gpu is a requirement, not a wish: a run that cannot predict on the GPU fails
                // here, before anything is written, saying what to do - a slow run on the CPU would
                // need troubleshooting instead. A stage node of the chain predicts nothing and is not
                // asked; a library phase node is.
                if (config.LibraryBuild.Enabled && config.SelectedTask == null)
                {
                    string gpuErr = new OspreyTorchRuntimes(config.LibraryBuild).CheckGpu(config.LibraryBuild.Device);
                    if (gpuErr != null)
                    {
                        LogError(string.Format(OspreyResources.Program_Run__0__asks_for_the_GPU__but__1_,
                            OspreyCommandArgs.ARG_DEVICE.ArgumentText + @" " + OspreyTorchRuntimes.DEVICE_GPU, gpuErr));
                        return EXIT_CODE_FAILURE_TO_START;
                    }
                }

                // Apply per-line output decoration and optional log-file redirection now
                // that args have validated (an invalid command line stays on stderr and
                // creates no file). All logging funnels through _out (see Log* methods).
                if (!OpenOutput(config))
                    return EXIT_CODE_FAILURE_TO_START;

                // Point the Core output seam at _out: below-exe layers (FDR, IO) and LogInfo emit
                // through the same CommandStatusWriter (stamps + --log-file). Whether a tagged
                // line is written at all is decided where it is emitted (OspreyLog.Write), which
                // reads PerfStats here.
                OspreyOutput.PerfStats = config.PerfStats;
                OspreyOutput.Verbose = config.Verbose;
                // The shared atomic writer reads no OSPREY_* variable itself; the host hands it the
                // forensic switch here, before the first durable write.
                SimpleFileSaver.KeepFailedWrites = OspreyEnvironment.KeepFailedWrites;
                CommandOutput.Out = _out;

                // Create the configured directories only after args validate, so
                // an invalid command line surfaces the validation message instead
                // of a Directory.CreateDirectory side effect / generic error.
                if (!string.IsNullOrEmpty(config.OutputDir))
                    Directory.CreateDirectory(config.OutputDir);
                if (!string.IsNullOrEmpty(config.CacheDir))
                    Directory.CreateDirectory(config.CacheDir);
                // --task PerFileScoring ignores --output (it writes per-file
                // .scores.parquet, not a blib), but that is expected single-task /
                // HPC-worker behavior -- wrapper scripts routinely pass a placeholder
                // --output -- so it is NOT warned about. The settings block below
                // reports the real per-file parquet output for this task instead.

                // --export-library reads the library and nothing else, so it is settled before the
                // inputs are checked: a reused search command line may name inputs that moved.
                if (!string.IsNullOrEmpty(config.ExportLibraryBlib))
                {
                    if (!File.Exists(config.LibrarySource.Path))
                    {
                        LogError(string.Format(OspreyResources.Program_Run_Library_file_not_found___0_, config.LibrarySource.Path));
                        return EXIT_CODE_FAILURE_TO_START;
                    }
                    LogInfo(string.Format(OspreyResources.Program_Run_Osprey_v_0_, OspreyVersion.DisplayVersion));
                    LogInfo(string.Format(OspreyResources.Program_Run_Command___0_, string.Join(@" ", args)));
                    return RunExportLibrary(config);
                }

                // Validate input files exist on disk. EVERY run reaches this now: a task
                // that starts after Stage 4 used to be handed parquets and skipped the
                // check entirely, and it is handed the same data-file names as every other
                // task instead.
                int cacheOnlyInputs = 0;
                int artifactOnlyInputs = 0;
                // A library phase reads none of them: the predictions read the FASTA and the models,
                // the tuning the tuning runs' exports.
                foreach (string inputFile in config.LibraryBuild.Phase == null ? config.InputFiles : new List<string>())
                {
                    // A directory counts as present. Several vendor formats ARE
                    // directories (Agilent .d, Bruker .d, Waters .raw), so testing
                    // File.Exists alone rejected every one of them here, before any
                    // reader was consulted, on builds with and without the vendor
                    // reader. It also blocked reusing a raw-derived .spectra.bin,
                    // which must work on a build that cannot read the raw itself.
                    if (File.Exists(inputFile) || Directory.Exists(inputFile))
                        continue;
                    // An absent source is fine once its cache is built: Stage 1 is
                    // the only stage that reads a source, and SpectraCache already
                    // treats a missing one as "trust the cache". That makes
                    // delete-the-sources-after-caching a supported way to halve the
                    // disk a large cohort needs.
                    // With --demux auto, so is its demultiplexed cache, but only while its
                    // descriptor matches. Without the source it cannot be rebuilt, and the
                    // .spectra.bin of a multiplexed run cannot stand in for it, so that case is
                    // reported here, at start-up, rather than searched as acquired. So is a
                    // refused demultiplexed cache with no .spectra.bin at all.
                    var demuxRejection = DemuxCache.Check(inputFile, config);
                    if (demuxRejection == SpectraCacheRejection.None)
                    {
                        cacheOnlyInputs++;
                        continue;
                    }
                    bool unrebuildableDemuxCache = demuxRejection != SpectraCacheRejection.Absent &&
                                                   !File.Exists(SpectraCache.GetCachePath(inputFile));
                    if (unrebuildableDemuxCache || DemuxCache.IsDemultiplexedRun(inputFile, config))
                    {
                        LogError(string.Format(
                            OspreyResources.Program_Run_Input_file_not_found__and_its_demultiplexed_spectra_cache_cannot_stand_in_for_it___0____1____It_can_be_rebuilt_only_from_the_source_file__restore_it_,
                            inputFile, SpectraCacheException.Describe(demuxRejection)));
                        return EXIT_CODE_FAILURE_TO_START;
                    }
                    if (File.Exists(SpectraCache.GetCachePath(inputFile)))
                    {
                        cacheOnlyInputs++;
                        continue;
                    }
                    // ...and so is an absent source with no cache, once its SCORES exist.
                    // A join node is shipped parquets and sidecars and nothing else - that
                    // is the whole point of the split - so demanding the data file back
                    // would refuse the configuration the HPC chain is built on. This is
                    // what --input-scores used to say by naming a different input KIND;
                    // said here it is one input kind and one question about it.
                    // ...and only for a task that STARTS AFTER Stage 4. A scores parquet
                    // stands an input in because such a task never opens the data file; it
                    // stands in for nothing at all for --task SpectraCache or PerFileScoring,
                    // whose whole product is decoded FROM that file. Without this term a
                    // mistyped or moved input on those tasks proceeds on a leftover parquet
                    // and logs that the run will be read from its scores parquet, "which is
                    // what a task after Stage 4 needs" - false for exactly the two tasks that
                    // could reach it. The old `if (!fromInputScores)` wrapper could not reach
                    // them structurally; nothing re-established that scoping when it went.
                    //
                    // EITHER parquet, named. WHICH one a task reads is that task's question
                    // (ScoringTaskShared.ReadsReconciledScores) and this runs before dispatch:
                    // a FirstPassFDR node is shipped <stem>.scores.parquet, a SecondPassFDR
                    // node only <stem>.scores-reconciled.parquet.
                    if (ScoringTaskShared.StartsAfterPerFileScoring(config) &&
                        (File.Exists(ParquetScoreCache.GetScoresPath(inputFile)) ||
                         File.Exists(ParquetScoreCache.GetReconciledScoresPath(inputFile))))
                    {
                        artifactOnlyInputs++;
                        continue;
                    }
                    LogError(string.Format(
                        OspreyResources.Program_Run_Input_file_not_found__and_no_spectra_cache_or_intermediate_file_exists_to_stand_in_for_it_, inputFile));
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // Announced, not silent: a run whose sources are gone cannot rebuild a
                // cache that turns out to be wrong, so the log is the only provenance.
                if (cacheOnlyInputs > 0)
                {
                    LogInfo(CountText.Format(cacheOnlyInputs, config.InputFiles.Count == 1
                            ? OspreyResources.Program_Run_The_input_file_is_not_present_but_has_a_spectra_cache__reading_it_from_the_cache_
                            : OspreyResources.Program_Run_1_of__1__input_files_is_not_present_but_has_a_spectra_cache__reading_it_from_the_cache_,
                        OspreyResources.Program_Run__0__of__1__input_files_are_not_present_but_have_a_spectra_cache__reading_those_from_the_,
                        config.InputFiles.Count));
                    LogInfo(LogTag.PATH, LogKey.Format(LogKey.ROUTE_INPUT_SOURCE, @"spectra-cache {0}/{1}",
                        cacheOnlyInputs, config.InputFiles.Count));
                }
                if (artifactOnlyInputs > 0)
                {
                    LogInfo(CountText.Format(artifactOnlyInputs, config.InputFiles.Count == 1
                            ? OspreyResources.Program_Run_The_input_file_is_not_present__using_the_intermediate_scores_file_written_for_it_
                            : OspreyResources.Program_Run_1_of__1__input_files_is_not_present__using_the_intermediate_scores_file_written_for_it_,
                        OspreyResources.Program_Run__0__of__1__input_files_are_not_present__using_the_intermediate_scores_file_written_for_,
                        config.InputFiles.Count));
                    LogInfo(LogTag.PATH, LogKey.Format(LogKey.ROUTE_INPUT_SOURCE, @"scores-parquet {0}/{1}",
                        artifactOnlyInputs, config.InputFiles.Count));
                }
                if (config.LibrarySource != null && !File.Exists(config.LibrarySource.Path))
                {
                    LogError(string.Format(OspreyResources.Program_Run_Library_file_not_found___0_, config.LibrarySource.Path));
                    return EXIT_CODE_FAILURE_TO_START;
                }

                // --resolution auto: measured here, before anything reads the resolution (the
                // settings lines below, the search settings hash, scoring), and applied through the
                // same ApplyResolutionMode an explicit value takes, so the two configure identical
                // searches. A library phase reads no input and scores nothing, so measures nothing.
                bool resolutionDetected = config.DetectResolution && config.LibraryBuild.Phase == null;
                ResolutionDetection resolutionDetection = null;
                if (resolutionDetected)
                {
                    resolutionDetection = ResolutionDetector.Detect(config);
                    config.ApplyResolutionMode(resolutionDetection?.Mode ?? ResolutionMode.HRAM);
                }

                // Log startup info
                LogInfo(string.Format(OspreyResources.Program_Run_Osprey_v_0_, OspreyVersion.DisplayVersion));
                LogInfo(string.Format(OspreyResources.Program_Run_Command___0_, string.Join(@" ", args)));
                LogInfo(string.Format(OspreyResources.Program_Run_Input_files___0_, config.InputFiles.Count));
                if (BuildsLibrary(config))
                {
                    // The one command: the library is predicted before the search, so the banner
                    // names what it is predicted from and where it will be.
                    LogInfo(string.Format(OspreyResources.Program_Run_Library__predicted_from__0__with__1_,
                        config.LibraryBuild.PrecursorTablePath ?? config.LibraryBuild.FastaPath,
                        config.LibraryBuild.ModelPath != null
                            ? string.Format(OspreyResources.Program_Run_the_saved_model__0_, config.LibraryBuild.ModelPath)
                            : OspreyResources.Program_Run_the_pretrained_models));
                    // A precursor table's prediction alone has no working folder: the Output line
                    // names its library. With the tuning, the folder holds the training library and the model.
                    if (config.LibraryBuild.PrecursorTablePath == null || config.LibraryBuild.Tuning)
                    {
                        LogInfo(string.Format(OspreyResources.Program_Run_Library_build___0___working_files_in__1_,
                            config.LibraryBuild.PrecursorTablePath != null
                                ? LibraryBuildWorkflow.TableLibraryPath(config)
                                : LibraryBuildWorkflow.LibraryPath(config),
                            LibraryBuildWorkflow.WorkDirectory(config)));
                    }
                    if (config.LibraryBuild.Tuning)
                    {
                        LogInfo(string.Format(OspreyResources.Program_Run_Tuning__the_models_are_tuned_on__0__first__and_saved_as__1_,
                            string.Join(@", ", config.LibraryBuild.TrainingInputs.Select(Path.GetFileName)), LibraryBuildWorkflow.ModelPath(config)));
                    }
                }
                else
                {
                    LogInfo(string.Format(OspreyResources.Program_Run_Library___0____1__,
                        config.LibrarySource?.Path ?? OspreyResources.Program_Run__none_,
                        config.LibrarySource?.Format.GetLocalizedString() ?? @"?"));
                }
                // A --task run executes one HPC stage rather than the full pipeline;
                // name it so the log says which single task ran (no --task = full
                // pipeline, no line). A selector that is not a stage of the pipeline it
                // runs (ModelDiagnostics, TrainingExport) runs every stage the analysis
                // still needs, and says so. The Name is the canonical spelling, whatever
                // case the operator typed.
                if (config.SelectedTask != null)
                {
                    LogInfo(string.Format(config.Pipeline.Contains(config.SelectedTask)
                        ? OspreyResources.Program_Run_Task___0___single_task_run_
                        : OspreyResources.Program_Run_Task___0___runs_every_stage_the_analysis_still_needs_,
                        config.SelectedTask.Name));
                }
                else if (config.LibraryBuild.Phase != null)
                {
                    LogInfo(string.Format(OspreyResources.Program_Run_Task___0___single_task_run_, config.LibraryBuild.Phase));
                }
                // A task that writes something other than the blib - per-file parquets,
                // per-file spectra caches, the diagnostics report alone - names its real
                // output, so the log does not read as if the --output blib were being
                // rebuilt. SecondPassFDR writes the blib, and TrainingExport is the full run with
                // the export on, whose parquets the training export line names; every other
                // selectable task describes its own output.
                LogInfo(string.Format(OspreyResources.Program_Run_Output___0_,
                    config.LibraryBuild.Phase != null
                        ? LibraryBuildWorkflow.PhaseOutput(config)
                        : config.SelectedTask?.DescribeOutput(config) ?? config.OutputBlib));
                LogResolution(config, resolutionDetected, resolutionDetection);
                LogInfo(OspreyEnvironment.DescribeSearchSettings(config));
                LogInfo(string.Format(OspreyResources.Program_Run_Fragment_tolerance___0___1_,
                    config.FragmentTolerance.Tolerance,
                    config.FragmentTolerance.Unit.GetLocalizedString()));
                LogInfo(string.Format(OspreyResources.Program_Run_Run_FDR___0_, config.RunFdr));
                LogInfo(string.Format(OspreyResources.Program_Run_Experiment_FDR___0_, config.ExperimentFdr));
                // Named only when on: with the option off the run, its log included, is the
                // run it was before the option existed.
                string trainingExport = DescribeTrainingExport(config);
                if (trainingExport != null)
                    LogInfo(trainingExport);
                // Named only when a DIAGNOSTIC switch is set: output is identical either way, so the
                // log is the only record of which arm a timing run measured.
                string windowReads = OspreyEnvironment.DescribeWindowReads();
                if (windowReads != null)
                    LogInfo(windowReads);
                string scanMajorSwitches = OspreyEnvironment.DescribeScanMajorSwitches();
                if (scanMajorSwitches != null)
                    LogInfo(scanMajorSwitches);
                // Always printed, on or off: the default changed, so a log that did not name it could
                // not tell which first pass trained, and a warm resume skips the stage that would.
                LogInfo(OspreyEnvironment.DescribeProteinBest(config));
                string proteinBonus = OspreyEnvironment.DescribeProteinBonus(config);
                if (proteinBonus != null)
                    LogInfo(proteinBonus);
                // OSPREY_FDR_MODEL: abort on an unrecognized value, do not fall back. A run that
                // asked for trees and trained the linear SVM is the #4491 defect, and its output
                // reads exactly like a tree result. The classifier is named only when it is the
                // trees, so the linear SVM's log is unchanged; here rather than at Stage 5
                // for the same reason as the aggregation line above.
                if (OspreyEnvironment.FdrModelError != null)
                {
                    LogError(OspreyEnvironment.FdrModelError);
                    return 1;
                }
                string fdrModelLine = OspreyEnvironment.DescribeFdrModel(config.FdrClassifier);
                if (fdrModelLine != null)
                    LogInfo(fdrModelLine);
                // Abort, do not fall back. A run that asked for a mode it did not get would
                // report q-values the caller never requested, under whatever output name the
                // caller chose - and 'percolator' was removed, so existing sweep scripts still
                // pass it. Checked here rather than at SecondPassFDR so it costs seconds
                // instead of a full Stage 1-5.
                if (OspreyEnvironment.Pass2QValueUnrecognized)
                {
                    LogError(Pass2QValueUnrecognizedMessage());
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // Abort for the same reason: a tolerance that does not parse would train under
                // the default rule and key its directories as the default, so a parity arm
                // (OSPREY_SVM_C_TOLERANCE=0) would report the default arm's numbers under its
                // own name. Checked here so a mistyped value costs seconds, not Stages 1-4.
                if (OspreyEnvironment.SvmCSelectionToleranceUnrecognized)
                {
                    LogError(string.Format(
                        @"OSPREY_SVM_C_TOLERANCE must be a number in [0, 1) such as '0.01', not '{0}'. " +
                        @"Unset it for the default ({1}); 0 selects the strict maximum the Rust implementation uses.",
                        OspreyEnvironment.SvmCSelectionToleranceSetting,
                        OspreyEnvironment.DEFAULT_SVM_C_SELECTION_TOLERANCE.ToString(CultureInfo.InvariantCulture)));
                    return 1;
                }
                // Abort for the same reason: an unparseable or out-of-range training q-value
                // would train under the default and key its directories as the default.
                if (OspreyEnvironment.FdrTrainFdrUnrecognized)
                {
                    LogError(string.Format(
                        @"OSPREY_FDR_TRAIN_FDR must be a number in (0, 1] such as '0.05', not '{0}'. " +
                        @"Unset it for the default (the run FDR).", OspreyEnvironment.FdrTrainFdrSetting));
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // Abort for the same reason: an unparseable round-2 q cut would train on the fixed
                // row count and key its directories as such.
                if (OspreyEnvironment.GbtPrefilterQUnrecognized)
                {
                    LogError(string.Format(
                        @"OSPREY_GBT_PREFILTER_Q must be a number in (0, 1] such as '0.1', not '{0}'. " +
                        @"Unset it for the fixed OSPREY_GBT_PREFILTER_SIZE row count.", OspreyEnvironment.GbtPrefilterQSetting));
                    return EXIT_CODE_FAILURE_TO_START;
                }
                if (OspreyEnvironment.GbtPrefilterLocalFdrUnrecognized)
                {
                    LogError(string.Format(
                        @"OSPREY_GBT_PREFILTER_LFDR must be a number in (0, 1] such as '0.9', not '{0}', " +
                        @"and cannot be set together with OSPREY_GBT_PREFILTER_Q.", OspreyEnvironment.GbtPrefilterLocalFdrSetting));
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // Abort for the same reason: without a size (or --protein-boost best's default one) there is no round 2, so the switches
                // would do nothing while the run kept the one-round baseline's key.
                if (OspreyEnvironment.PrefilterSwitchesWithoutSize(OspreyEnvironment.GbtPrefilterQSetting,
                        OspreyEnvironment.GbtPrefilterLocalFdrSetting, OspreyEnvironment.GbtPrefilterSample,
                        OspreyEnvironment.PrefilterSizeFor(config.ProteinBest)))
                {
                    LogError(string.Format(@"OSPREY_GBT_PREFILTER_Q, OSPREY_GBT_PREFILTER_LFDR and OSPREY_GBT_PREFILTER_SAMPLE shape round 2 " +
                             @"of the two-round training and need it on: {0}, or OSPREY_GBT_PREFILTER_SIZE (the row cap) above 0.",
                             OspreyArgNames.Text(OspreyArgNames.PROTEIN_BOOST, ProteinBoost.best.ToString())));
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // Abort for the same reason: the mask is resolved when the FDR stage first loads
                // features, so a mistyped name would otherwise surface only after Stages 1-4.
                string unknownMaskedFeature = PinFeatureMask.UnknownFeatureName();
                if (unknownMaskedFeature != null)
                {
                    LogError(string.Format(
                        OspreyResources.Program_Run__0__names_an_unknown_feature___1____Use_PIN_feature_names_separated_by_commas__or___2___to_mask_nothing_,
                        @"OSPREY_FEATURE_MASK", unknownMaskedFeature, OspreyEnvironment.FEATURE_MASK_NONE));
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // The efficient and default feature sets are hand-kept lists of names, resolved when the FDR
                // stage first loads features: a stale name would otherwise surface only after Stages 1-4.
                string invalidNamedSet = PinFeatureMask.UnknownNamedSetFeature();
                if (invalidNamedSet != null)
                {
                    LogError(invalidNamedSet);
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // Always printed: the default set depends on the resolution, and a warm resume skips
                // the FDR stage that would show which features trained.
                var featureSelection = PinFeatureMask.For(config);
                LogInfo(featureSelection.DescribeFeatures());
                // A masked feature is absent from the classifier's vectors, so a mask with nothing
                // left would hand it vectors of no features at all.
                if (featureSelection.FdrFeatureIndices.Length == 0)
                {
                    LogError(@"OSPREY_FEATURE_MASK masks every PIN feature, which leaves the FDR classifier nothing to train on.");
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // Abort for the same reason: the transfer's verifier re-scores each run's moved rows
                // from their saved features, so without them it would fail at SecondPassFDR.
                string verifyErr = VerifyWorkerError(config);
                if (verifyErr != null)
                {
                    LogError(verifyErr);
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // Not an error: OSPREY_FEATURE_MASK=none is the same request on any data, but say what it did not get.
                if (featureSelection.LeavesUnavailableFeaturesUnmasked())
                {
                    LogInfo(@"OSPREY_FEATURE_MASK leaves HRAM-only features unmasked; at unit resolution they are not computed or used: " +
                            string.Join(@", ", PinFeatureMask.HRAM_ONLY_FAMILIES));
                }
                // Abort for the same reason: a mistyped value would train with the default arm
                // and key its directories as the default, so a System.Math timing or parity arm
                // would report the deterministic arm's numbers under its own name.
                if (OspreyEnvironment.DeterministicMathUnrecognized)
                {
                    LogError(string.Format(
                        @"OSPREY_DETERMINISTIC_MATH must be '0' (System.Math Exp/Log) or '1' (the default, " +
                        @"platform-independent fdlibm Exp/Log), not '{0}'. Unset it for the default.",
                        OspreyEnvironment.DeterministicMathSetting));
                    return EXIT_CODE_FAILURE_TO_START;
                }
                if (!OspreyEnvironment.UseDeterministicMath)
                {
                    LogInfo(@"Exp/Log: System.Math (OSPREY_DETERMINISTIC_MATH=0) - gbdt training is not " +
                            @"bit-identical across operating systems");
                }
                if (!string.IsNullOrEmpty(OspreyEnvironment.SvmCSelectionToleranceSetting))
                {
                    LogInfo(string.Format(@"First-pass SVM C selection: OSPREY_SVM_C_TOLERANCE = {0}",
                        OspreyEnvironment.SvmCSelectionTolerance.ToString(CultureInfo.InvariantCulture)));
                }
                // An OSPREY_* variable this build does not read is refused, as an unrecognized
                // argument is (EnvVarUsage.Catalog). Silence was the bad outcome for every kind of
                // name this catches: a retired switch (OSPREY_STAGE7_STREAM, OSPREY_FDR_PROJECTION and
                // the rest) would have the default arm's numbers filed under the arm it used to
                // select; a Rust-only dump left in a bisection shell would produce a run with no dump;
                // and a misspelling would change nothing while its caller believed it had. Checked at
                // startup, so it costs seconds rather than Stages 1-5. An error, not a warning, since
                // #4825; the message names the closest catalogued name.
                string unrecognizedVariables = EnvVarUsage.DescribeUnrecognizedVariables(OspreyCommandArgs.ARG_HELP_ENV.ArgumentText);
                if (unrecognizedVariables != null)
                {
                    LogError(unrecognizedVariables);
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // Every other switch with listed values: a value it does not list would run the
                // default arm under the name of the one asked for. The switches above give their own
                // fuller message first.
                var valueErrors = EnvVarCatalog.ValueErrors(EnvVarUsage.Catalog);
                if (valueErrors.Count > 0)
                {
                    foreach (string valueError in valueErrors)
                        LogError(valueError);
                    return EXIT_CODE_FAILURE_TO_START;
                }
                // Provenance: every switch that is set, so a log names its arm without inference.
                string setVariables = EnvVarUsage.DescribeSetVariables();
                if (setVariables != null)
                    LogInfo(setVariables);
                LogInfo(string.Format(OspreyResources.Program_Run_Protein_FDR___0_, config.EffectiveProteinFdr));
                LogInfo(string.Format(OspreyResources.Program_Run_Threads___0_, config.NThreads));
                // Machine twin of the banner: the liveness anchor a route assertion needs before
                // it can trust an absence.
                LogInfo(LogTag.PATH, LogKey.Format(LogKey.ROUTE_STARTUP, @"threads={0}", config.NThreads));
                // --diskstamp: the start line, then a timer line every few minutes until the try block
                // ends and disposal writes the end line (before RunCommand closes a --log-file writer).
                using var diskStamper = StartDiskStamper(config);
                LogInfo(string.Empty);

                // --task ModelDiagnostics is a RENDER over completed analysis state, not a run.
                // Settled before the pipeline is built, because the whole point is that most
                // invocations never build one.
                if (config.DiagnosticsOnly)
                {
                    int diagnosticsExit = RunModelDiagnosticsTask(config);
                    if (diagnosticsExit >= 0)
                        return diagnosticsExit;
                }

                // The one command (--fasta): the library is predicted first, then the same
                // pipeline searches it. Dispatched through a class of its own, so a run that
                // searches a given library compiles no method that reaches the predictor and
                // never loads its native runtime.
                TaskBudget.Reset();
                try
                {
                    if (BuildsLibrary(config))
                        return new LibraryBuildWorkflow(config, librarySettings).Run(pipeline);

                    // Single entry point. The rescore worker (--task
                    // PerFileRescoring) includes only PerFileRescoreTask
                    // (OspreyConfig.Includes); PerFileScoring's lazy-rehydrate (via
                    // ctx.Demand) populates the upstream state from the boundary files
                    // on disk.
                    return new AnalysisPipeline().Run(config, pipeline);
                }
                catch (TaskBudgetSpentException stop)
                {
                    // OSPREY_STOP_AFTER_TASKS: every task run so far committed its outputs, and
                    // the next run of the same command line resumes after the last.
                    LogInfo(LogTag.TASK, @"stop:after {0} ({1}; {2})", stop.TasksRun, stop.TaskName, @"OSPREY_STOP_AFTER_TASKS");
                    return EXIT_CODE_SUCCESS;
                }
            }
            catch (Exception ex)
            {
                // As in AnalysisPipeline.Run: a user-actionable failure is its message, and a
                // defect is the whole exception, so an empty message or a wrapper's
                // InnerException cannot hide the cause. Usage errors do not reach here; the
                // parser's catch above reports them as the one-line messages they are.
                LogError(DescribeFailure(ex, OspreyResources.Program_Run_Fatal_error___0_));
                return EXIT_CODE_FAILURE_TO_START;
            }
            finally
            {
                trainingSearchScope?.Dispose();
            }
        }

        /// <summary>
        /// <c>--task-files</c>: the files the selected task reads and writes for this command line,
        /// one line each - <c>input</c> or <c>output</c>, the task, the path - as the task declares
        /// them (<see cref="pwiz.Common.Pipeline.PipelineTask.Inputs"/>, <see cref="pwiz.Common.Pipeline.PipelineTask.Outputs"/>). A stage of
        /// the pipeline is one task; a selector that runs several (<c>ModelDiagnostics</c>,
        /// <c>TrainingExport</c>) lists each stage it includes; a library phase of the one command is
        /// its CarafeSharp task. The declarations read the configuration and nothing on disk, so a
        /// harness asks before it stages the node.
        /// </summary>
        /// <summary>
        /// The startup error for an OSPREY_PASS2_QVALUE that is not a mode. Why 'percolator',
        /// 'transfer-compete' and 'protein-compact' were removed, with the entrapment numbers, is in
        /// docs/12-second-pass-fdr.md and on <see cref="OspreyEnvironment.Pass2QValueOverride"/>.
        /// </summary>
        private static string Pass2QValueUnrecognizedMessage()
        {
            return string.Format(
                @"OSPREY_PASS2_QVALUE='{1}' is not recognized. Use '{0}', or unset it for the same. " +
                @"The 'percolator', 'transfer-compete' and 'protein-compact' modes were removed.",
                OspreyEnvironment.PASS2_QVALUE_TRANSFER,
                OspreyEnvironment.Pass2QValueSetting);
        }

        private static int PrintTaskFiles(OspreyConfig config, IReadOnlyList<OspreyTask> pipeline, LibraryBuildSettings librarySettings)
        {
            void Print(string kind, string task, IEnumerable<string> paths)
            {
                foreach (string path in paths.Where(path => !string.IsNullOrEmpty(path)))
                    LogInfo(kind + '\t' + task + '\t' + Path.GetFullPath(path));
            }
            try
            {
                string phase = config.LibraryBuild.Phase;
                if (phase != null)
                {
                    new LibraryBuildWorkflow(config, librarySettings).PhaseFiles(phase, out var inputs, out var outputs);
                    Print(@"input", phase, inputs);
                    Print(@"output", phase, outputs);
                    return EXIT_CODE_SUCCESS;
                }
                var ctx = new PipelineContext(config, pipeline, LogInfo, LogWarning, LogError);
                foreach (var task in pipeline.Where(config.Includes))
                {
                    Print(@"input", task.Name, task.Inputs(ctx));
                    Print(@"output", task.Name, task.Outputs(ctx));
                }
                return EXIT_CODE_SUCCESS;
            }
            catch (Exception ex)
            {
                LogError(DescribeFailure(ex, OspreyResources.Program_Run_Fatal_error___0_));
                return EXIT_CODE_FAILURE_TO_START;
            }
        }

        /// <summary>
        /// The Error: text for an exception that reached a top-level sink, following Skyline:
        /// an exception whose message is written for the user (file not found, access denied,
        /// a damaged or incompatible file - see <see cref="CommonExceptionUtil.IsProgrammingDefect"/>)
        /// is reported as that message alone; a programming defect is reported whole, type and
        /// stack included, through <paramref name="defectFormat"/>, so it can be fixed. A user
        /// exception with no message is treated as a defect: there is nothing else to show.
        /// </summary>
        internal static string DescribeFailure(Exception ex, string defectFormat)
        {
            var reported = CommonExceptionUtil.UnwrapUserException(ex);
            if (!CommonExceptionUtil.IsProgrammingDefect(reported) && !string.IsNullOrEmpty(reported.Message))
                return reported.Message;
            return string.Format(defectFormat, ex);
        }

        /// <summary>
        /// <c>--export-library</c>: load the library as a search would - deduplicated, and with
        /// supplied decoys marked when the command line says the library has them - and write it
        /// as a .blib (<see cref="LibraryBlibWriter"/>). No search runs.
        /// </summary>
        private static int RunExportLibrary(OspreyConfig config)
        {
            var library = LibraryLoader.Load(config, LibraryLoadOptions.Default, OspreyLog.Out, LogWarning,
                out string loadError);
            if (loadError != null)
            {
                LogError(loadError);
                return EXIT_CODE_FAILURE_TO_START;
            }
            if (library == null || library.Count == 0)
            {
                LogError(OspreyTasksResources.PerFileScoringTask_LoadLibraryAndDecoys_The_spectral_library_is_empty_after_loading_);
                return EXIT_CODE_FAILURE_TO_START;
            }
            string path = Path.GetFullPath(config.ExportLibraryBlib);
            int written;
            try
            {
                written = LibraryBlibWriter.Write(path, library, config.LibrarySource.Path, config.NThreads,
                    config.DecoyPrefixes, config.CommandLine);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Data.Common.DbException)
            {
                // A locked or unwritable output is the user's to fix: the message the search output
                // gives for the same condition, not a stack trace. Only file writing happens here, so
                // a database failure is the file, not a defect in the schema.
                throw new BlibOutputException(path, ex);
            }
            LogInfo(CountText.Format(written,
                OspreyResources.Program_RunExportLibrary_Saved_1_library_precursor_to__1_,
                OspreyResources.Program_RunExportLibrary_Saved__0_N0__library_precursors_to__1_,
                path));
            return EXIT_CODE_SUCCESS;
        }

        /// <summary>
        /// <c>--task ModelDiagnostics</c>: produce the report from COMPLETED analysis state and
        /// never re-run the analysis. Returns the process exit code when the task is finished,
        /// or -1 to fall through to the pipeline when a diagnostics product still has to be
        /// folded.
        ///
        /// <para>The three states are the developer's contract. No first-pass state is an ERROR
        /// rather than a partial page; every product present is a re-render, in seconds; and a
        /// missing product is FOLDED by the pass that owns it. It used to REFUSE that third
        /// case and name the command the operator should run instead, which made the report an
        /// output only its producing phase could make - the thing P16 forbids.</para>
        ///
        /// <para>Falling through is not the old behavior returning. The task used to reach
        /// <see cref="AnalysisPipeline"/> and execute Stages 1-7 with every write suppressed by
        /// <see cref="OspreyConfig.DiagnosticsOnly"/>; suppressing the WRITES does not suppress
        /// the WORK, so asking a 446-run analysis to describe itself cost as much as running it
        /// and met the same memory wall. What changed is the other end: both FDR tasks now
        /// recognise "the diagnostics product is my only outstanding output" and fold it from
        /// their own completed artifacts, so the pipeline this falls into runs two bounded
        /// folds and skips everything else on its validity stamps. That is P15's ordinary
        /// resume applied to the diagnostics outputs, which is what P16 says this should have
        /// been all along - not a special mode, and not a special task.</para>
        /// </summary>
        private static int RunModelDiagnosticsTask(OspreyConfig config)
        {
            // Nothing to describe. An ERROR rather than an empty page, and the doc-00 precedent
            // for a missing relay input: fail with the reason, do not continue into a wrong
            // answer that looks like a right one.
            if (!ModelDiagnosticsReport.HasCompletedFirstPass(config))
            {
                LogError(string.Format(OspreyResources.Program_RunModelDiagnosticsTask__0___there_is_no_completed_first_pass_to_describe__no_first_pass_intermediate_file_for_,
                    ModelDiagnosticsTaskText, FirstPassFdrTask.TASK_NAME));
                return EXIT_CODE_FAILURE_TO_START;
            }
            // Everything this analysis can have is on disk: a pure render, seconds, no pipeline.
            if (ModelDiagnosticsReport.AllProductsCurrent(config))
            {
                if (ModelDiagnosticsReport.TryRenderFromProducts(config, OspreyLog.Out))
                    return EXIT_CODE_SUCCESS;
                LogError(string.Format(OspreyResources.Program_RunModelDiagnosticsTask__0___the_saved_model_diagnostics_data_for_this_analysis_could_not_be_read__so_the_report_,
                    ModelDiagnosticsTaskText));
                return EXIT_CODE_FAILURE_TO_START;
            }

            // A product is outstanding, so the report needs a fold through the pipeline - which
            // reads the analysis's intermediate files, and those are current only for the build
            // that wrote them. Under another build every stage would recompute for hours under a
            // command that writes nothing but the report, so refuse and name the override.
            string analysisVersion = ModelDiagnosticsReport.FirstPassVersion(config);
            if (analysisVersion != null &&
                !string.Equals(analysisVersion, OspreyVersion.Current, StringComparison.Ordinal))
            {
                LogError(string.Format(OspreyResources.Program_RunModelDiagnosticsTask__0___this_analysis_was_written_by_Osprey__1__and_this_build_is__2___so_building_the_missing_,
                    ModelDiagnosticsTaskText, analysisVersion, OspreyVersion.Current, OspreyVersion.ENV_OVERRIDE));
                return EXIT_CODE_FAILURE_TO_START;
            }

            // A product is outstanding. Say so before the pipeline banner, because the next
            // thing the log shows is task machinery and an operator needs to know it is a fold
            // rather than the re-analysis this task used to refuse to start.
            LogInfo(string.Format(OspreyResources.Program_RunModelDiagnosticsTask__0___building_the_report_from_the_completed_analysis__Nothing_is_re_run_and_no_other_,
                ModelDiagnosticsTaskText));
            return -1;
        }

        /// <summary>The command-line text that selects this task, which its messages start with.</summary>
        internal static string ModelDiagnosticsTaskText
        {
            get { return OspreyCommandArgs.ARG_TASK + ModelDiagnosticsTask.TASK_NAME; }
        }

        /// <summary>
        /// Parse command-line arguments into an OspreyConfig. Thin facade over the
        /// declarative OspreyCommandArgs model (built on the PortableUtil framework). Kept
        /// here with the original signature so existing tests calling Program.ParseArgs work.
        /// </summary>
        internal static OspreyConfig ParseArgs(string[] args)
        {
            return OspreyCommandArgs.ParseArgs(args);
        }

        /// <summary>
        /// Resolve a <c>--task &lt;Name&gt;</c> selector (case-insensitive, matched
        /// against each task's stable <c>Name</c>) to the task instance in
        /// <paramref name="tasks"/> that bears it. One node = one task on HPC. The caller
        /// hands the instance and the pipeline it runs to <see cref="OspreyConfig.SelectTask"/>,
        /// and the same instance then appears in that pipeline.
        ///
        /// Returns null on success, or an error message string listing every valid name
        /// for an unknown one. Internal so Osprey.Test can exercise it.
        /// </summary>
        internal static string ResolveTask(string taskName, OspreyTasks tasks, out OspreyTask task)
        {
            task = tasks.FindByName(taskName);
            if (task != null)
                return null;
            return string.Format(OspreyResources.Program_ResolveTask__0___unknown_task___1____Valid_tasks___2__,
                OspreyCommandArgs.ARG_TASK.ArgumentText, taskName, string.Join(@", ", OspreyCommandArgs.ARG_TASK.Values));
        }

        /// <summary>
        /// Validate the parsed config against the selected
        /// <see cref="OspreyConfig.SelectedTask"/> (or the default full pipeline
        /// when none was given). Every task takes the SAME input kind now - the data
        /// files, named with <c>-i</c> or <c>--input-list</c> - so what is validated is
        /// presence and count, not kind. The cross this used to reject
        /// (<c>--task PerFileScoring --input-scores</c>) cannot be expressed any more,
        /// which is the point of retiring the second seam rather than teaching a third
        /// predicate about it. What each task requires is the task's own answer
        /// (<see cref="ISelectableTask.ValidateSelection"/>), so there is no per-task
        /// switch here to keep in step with the task list. Returns null on success or an
        /// error message string on failure. Does not log warnings (those stay in
        /// <see cref="Main"/>). Internal so Osprey.Test can exercise it.
        /// </summary>
        internal static string ValidateArgs(OspreyConfig config)
        {
            return ValidateArgs(config, out _);
        }

        /// <summary>
        /// <see cref="ValidateArgs(OspreyConfig)"/>, with the configuration the run then executes:
        /// <paramref name="config"/> itself, except for a stage task of the one command, which runs
        /// the analysis the workflow derives (<see cref="LibraryBuildWorkflow.StageConfig"/>) and is
        /// validated as that analysis.
        /// </summary>
        internal static string ValidateArgs(OspreyConfig config, out OspreyConfig analysis)
        {
            analysis = config;
            // The one command's own rules first: with --fasta the library is built, so a given
            // library, an export of one and a pairing manifest are all refused, and a
            // library-build option without --fasta changes nothing and is refused too, rather
            // than silently ignored.
            string buildErr = LibraryBuildError(config);
            if (buildErr != null)
                return buildErr;
            // Checked before the one command stages its search, which then reads the decoys its
            // own build predicted (with this method).
            if (config.DecoyMethodGiven && config.LibrarySuppliesDecoys)
            {
                return string.Format(OspreyResources.Program_ValidateArgs__0__does_not_apply_with__1___the_library_supplies_the_decoys_,
                    OspreyCommandArgs.ARG_DECOY_METHOD.ArgumentText, OspreyCommandArgs.ARG_DECOYS_IN_LIBRARY.ArgumentText);
            }
            if (config.PrintTaskFiles && config.SelectedTask == null && config.LibraryBuild.Phase == null)
            {
                return string.Format(OspreyResources.Program_LibraryBuildError__0__needs__1__,
                    OspreyCommandArgs.ARG_TASK_FILES.ArgumentText, OspreyCommandArgs.ARG_TASK.ArgumentText);
            }
            if (config.LibraryBuild.Phase != null)
            {
                // A library phase writes beside the output and reads no input file.
                if (string.IsNullOrEmpty(config.OutputBlib))
                    return string.Format(OspreyResources.Program_ValidateArgs_No_output_path_specified__Use__0_, OspreyCommandArgs.UsageOutput);
                return null;
            }
            if (config.LibraryBuild.Enabled && config.SelectedTask != null)
            {
                // Every file of the one command is named after the output.
                if (string.IsNullOrEmpty(config.OutputBlib))
                    return string.Format(OspreyResources.Program_ValidateArgs_No_output_path_specified__Use__0_, OspreyCommandArgs.UsageOutput);
                analysis = config = LibraryBuildWorkflow.StageConfig(config);
            }

            // --export-library converts the library and exits: it needs the library and nothing
            // else, whatever else the command line holds, so nothing below may refuse it.
            if (!string.IsNullOrEmpty(config.ExportLibraryBlib))
            {
                if (config.LibrarySource == null)
                    return string.Format(OspreyResources.Program_ValidateArgs_No_spectral_library_specified__Use__0_, OspreyCommandArgs.UsageLibrary);
                if (string.IsNullOrWhiteSpace(config.ExportLibraryBlib))
                {
                    return string.Format(OspreyResources.Program_ValidateArgs_No_path_given_for__0__,
                        OspreyCommandArgs.ARG_EXPORT_LIBRARY.ArgumentText);
                }
                // The loader has closed the library by the time the export replaces its output,
                // so the same path would silently overwrite the library with the export.
                if (PathComparison.IsSamePath(config.ExportLibraryBlib, config.LibrarySource.Path))
                {
                    return string.Format(OspreyResources.Program_ValidateArgs_The__0__path_is_the_library_it_reads___1_,
                        OspreyCommandArgs.ARG_EXPORT_LIBRARY.ArgumentText, config.LibrarySource.Path);
                }
                return null;
            }

            // The search replaces its output blib at the end, after the library was read, so the
            // library's own path would silently replace the library with this run's results.
            if (config.LibrarySource != null && !string.IsNullOrWhiteSpace(config.OutputBlib) &&
                PathComparison.IsSamePath(config.OutputBlib, config.LibrarySource.Path))
            {
                return string.Format(OspreyResources.Program_ValidateArgs_The__0__path_is_the_library_the_search_reads___1_,
                    OspreyCommandArgs.ARG_OUTPUT.ArgumentText, config.LibrarySource.Path);
            }

            bool hasInputFiles = config.HasInputFiles;

            string proteinBestErr = OspreyEnvironment.ValidateProteinBestSettings(config);
            if (proteinBestErr != null)
                return proteinBestErr;
            string proteinBonusErr = OspreyEnvironment.ValidateProteinBonusSettings(config);
            if (proteinBonusErr != null)
                return proteinBonusErr;

            // Every run is keyed on its input STEM - the per-file artifacts are
            // <stem>.<suffix>, and every per-run map in the pipeline is keyed the same way -
            // so two inputs sharing a stem are two runs the pipeline cannot tell apart. It is
            // not exotic: --input-list makes it routine at cohort scale, where the same
            // acquisition name recurs under different directories.
            //
            // Refused here rather than surviving to be discovered downstream, where it takes
            // two shapes and neither says what happened. Without --output-dir the join appends
            // two rows under one key while the parquet map keeps only the second, and
            // CurrentReconciledPaths dies with "An item with the same key has already been
            // added" mid-Stage-6/7. WITH --output-dir it is worse and silent: both stems
            // resolve into the same directory, so the two runs share one .scores.parquet and
            // one .scores-reconciled.parquet, each overwriting the other, with no error at all.
            // The retired --input-scores form made stems unique by construction.
            if (hasInputFiles)
            {
                string dupErr = DuplicateInputStemError(config.InputFiles);
                if (dupErr != null)
                    return dupErr;
            }

            string exportErr = TrainingExportError(config.TrainingExport, config.LibraryBuild.Tuning);
            if (exportErr != null)
                return exportErr;

            // A --task run: the task states what it needs, naming itself in the message.
            if (config.SelectedTask != null)
                return config.SelectedTask.ValidateSelection(config);

            // No --task: the full pipeline. A cold run scores from Stage 1; a resume over a
            // directory that already holds each run's artifacts skips to whichever stage is
            // outstanding, which the artifacts' embedded validity stamps decide - not the input kind.
            // A precursor table tuned on runs searches the tuning runs alone and predicts the table:
            // it has no output search, so no inputs.
            bool predictsTable = config.LibraryBuild.PrecursorTablePath != null &&
                                 !QuasarCandidates.IsCandidateFile(config.LibraryBuild.PrecursorTablePath);
            if (!hasInputFiles && !predictsTable)
                return string.Format(OspreyResources.Program_ValidateArgs_No_input_files_specified__Use__0_, OspreyCommandArgs.UsageInput);
            if (config.LibrarySource == null && !config.LibraryBuild.Enabled)
            {
                return string.Format(OspreyResources.Program_ValidateArgs_No_spectral_library_specified__Use__0_,
                    string.Format(OspreyResources.Program_ValidateArgs__0__or__1_, OspreyCommandArgs.UsageLibrary, OspreyCommandArgs.UsageFasta));
            }
            if (string.IsNullOrEmpty(config.OutputBlib))
                return string.Format(OspreyResources.Program_ValidateArgs_No_output_path_specified__Use__0_, OspreyCommandArgs.UsageOutput);
            return null;
        }

        /// <summary>
        /// The run predicts its library before searching it: the one command whole, or one of its
        /// library phases. A stage task of it searches what the phases predicted, as any search does.
        /// </summary>
        private static bool BuildsLibrary(OspreyConfig config)
        {
            return config.LibraryBuild.Enabled && config.SelectedTask == null;
        }

        /// <summary>
        /// The one command's rules (<see cref="LibraryBuildConfig"/>): null when they hold, else the
        /// error. The files the build reads are checked here, before any work, as the inputs and the
        /// library are below.
        /// </summary>
        private static string LibraryBuildError(OspreyConfig config)
        {
            var build = config.LibraryBuild;
            if (!build.Enabled)
            {
                if (build.Phase != null)
                {
                    return string.Format(OspreyResources.Program_LibraryBuildError__0__can_be_used_only_with__1__,
                        OspreyArgNames.TaskText(build.Phase), OspreyCommandArgs.ARG_FASTA.ArgumentText);
                }
                if (build.OptionsWithoutFasta.Count > 0)
                {
                    return string.Format(OspreyResources.Program_LibraryBuildError__0__can_be_used_only_with__1__,
                        string.Join(@", ", build.OptionsWithoutFasta), OspreyCommandArgs.ARG_FASTA.ArgumentText);
                }
                return null;
            }
            string fastaArg = OspreyCommandArgs.ARG_FASTA.ArgumentText;
            if (build.PrecursorTablePath != null)
            {
                // A precursor table is predicted, never searched: on its own it is the PredictLibrary
                // phase alone, and with the tuning runs a FASTA names the training library they are
                // searched against, after which the tuned models predict the table. Nothing of the
                // output library's entrapment applies to it, and without the FASTA nothing digests.
                string precursorsArg = OspreyCommandArgs.ARG_PRECURSORS.ArgumentText;
                // Quasar's candidate file (.qsr) is the exception: its own training library, and
                // searched, with the decoys and entrapment flags it carries.
                bool candidates = QuasarCandidates.IsCandidateFile(build.PrecursorTablePath);
                if (build.FastaPath != null && (!build.Tuning || candidates))
                {
                    return string.Format(OspreyResources.Program_LibraryBuildError__0__and__1__both_name_what_to_predict__give_one_or_the_other_,
                        fastaArg, precursorsArg);
                }
                if (!build.Tuning && !candidates && build.Phase != LibraryBuildConfig.PREDICT_LIBRARY)
                {
                    return string.Format(OspreyResources.Program_LibraryBuildError__0__needs__1__,
                        precursorsArg, OspreyArgNames.TaskText(LibraryBuildConfig.PREDICT_LIBRARY));
                }
                // Nothing of the table is searched: not the inputs, not with entrapment, not as a
                // stage of a search
                var notWithTable = new List<string>();
                if (config.InputFiles.Count > 0 && !candidates)
                    notWithTable.Add(OspreyCommandArgs.ARG_INPUT.ShortArgumentText);
                if (build.Entrapment)
                    notWithTable.Add(OspreyCommandArgs.ARG_ENTRAPMENT.ArgumentText);
                if (build.EntrapmentFastaPath != null)
                    notWithTable.Add(OspreyCommandArgs.ARG_ENTRAPMENT_FASTA.ArgumentText);
                if (build.TrainingSearch && !candidates)
                    notWithTable.Add(OspreyCommandArgs.ARG_TRAINING_SEARCH.ArgumentText);
                if (notWithTable.Count > 0)
                {
                    return string.Format(OspreyResources.Program_LibraryBuildError__0__predicts_a_library_and_searches_nothing__so__1__cannot_be_given_with_it_,
                        precursorsArg, string.Join(@", ", notWithTable));
                }
                // The tuning runs and the digest options need the FASTA they describe
                var fastaOnly = new List<string>();
                if (build.Tuning && build.FastaPath == null && !candidates)
                    fastaOnly.Add(OspreyCommandArgs.ARG_TRAINING_INPUT.ArgumentText);
                fastaOnly.AddRange(build.DigestOptionsWithPrecursors);
                if (fastaOnly.Count > 0)
                {
                    return string.Format(OspreyResources.Program_LibraryBuildError__0__can_be_used_only_with__1__,
                        string.Join(@", ", fastaOnly), fastaArg);
                }
                if (build.FastaPath == null)
                    fastaArg = precursorsArg;
            }
            if (config.LibrarySource != null)
            {
                return string.Format(OspreyResources.Program_LibraryBuildError__0__builds_the_library_and__1__names_one__give_one_or_the_other_,
                    fastaArg, OspreyCommandArgs.ARG_LIBRARY.ShortArgumentText);
            }
            if (!string.IsNullOrEmpty(config.ExportLibraryBlib))
            {
                return string.Format(OspreyResources.Program_LibraryBuildError__0__builds_the_library_and__1__names_one__give_one_or_the_other_,
                    fastaArg, OspreyCommandArgs.ARG_EXPORT_LIBRARY.ArgumentText);
            }
            if (!string.IsNullOrEmpty(config.DecoyPairingManifestPath))
            {
                return string.Format(OspreyResources.Program_LibraryBuildError__0__is_not_read_with__1___the_library_it_builds_carries_its_pairing_,
                    OspreyCommandArgs.ARG_DECOY_PAIRING_MANIFEST.ArgumentText, fastaArg);
            }
            // --training-search makes a stage task a stage of the tuning runs' search, so it needs a
            // stage. The chain is the same four tasks whatever the number of tuning runs, one included.
            if (build.TrainingSearch && (config.SelectedTask == null || !config.Pipeline.Contains(config.SelectedTask)))
            {
                return string.Format(OspreyResources.Program_LibraryBuildError__0__makes_a_stage_task_a_stage_of_the_tuning_runs__search__give_it_with__1__and_one_of__2__,
                    OspreyCommandArgs.ARG_TRAINING_SEARCH.ArgumentText, OspreyCommandArgs.ARG_TASK.ArgumentText,
                    string.Join(@", ", config.Pipeline.Select(t => t.Name)));
            }
            // The training library and the tuning exist only with the tuning runs.
            if (!build.Tuning && (build.Phase == LibraryBuildConfig.PREDICT_TRAINING_LIBRARY || build.Phase == LibraryBuildConfig.TRAIN_MODEL))
            {
                return string.Format(OspreyResources.Program_LibraryBuildError__0__can_be_used_only_with__1__,
                    OspreyArgNames.TaskText(build.Phase), OspreyCommandArgs.ARG_TRAINING_INPUT.ArgumentText);
            }
            // The files are checked where they are read: the whole command, the predictions (the
            // FASTA, the saved model; the final one the foreign FASTA too) and the tuning (the saved
            // model). A stage node, the tuning runs' search and a --task-files query read none of
            // them, and a node is given only what its task reads.
            bool whole = config.SelectedTask == null && build.Phase == null;
            bool predicts = !config.PrintTaskFiles && (whole || build.Phase == LibraryBuildConfig.PREDICT_TRAINING_LIBRARY ||
                                                       build.Phase == LibraryBuildConfig.PREDICT_LIBRARY);
            bool tunes = !config.PrintTaskFiles && (whole || build.Phase == LibraryBuildConfig.TRAIN_MODEL);
            bool predictsOutputLibrary = !config.PrintTaskFiles && (whole || build.Phase == LibraryBuildConfig.PREDICT_LIBRARY);
            if (predicts && build.FastaPath != null && !File.Exists(build.FastaPath))
                return string.Format(OspreyResources.Program_LibraryBuildError_FASTA_file_not_found___0_, build.FastaPath);
            if (predicts && build.PrecursorTablePath != null && !File.Exists(build.PrecursorTablePath))
                return string.Format(OspreyResources.Program_LibraryBuildError_Precursor_table_not_found___0_, build.PrecursorTablePath);
            if ((predicts || tunes) && build.ModelPath != null && !File.Exists(build.ModelPath))
                return string.Format(OspreyResources.Program_LibraryBuildError_Model_file_not_found___0_, build.ModelPath);
            if (build.EntrapmentFastaPath != null)
            {
                if (!build.Entrapment)
                {
                    return string.Format(OspreyResources.Program_LibraryBuildError__0__needs__1__,
                        OspreyCommandArgs.ARG_ENTRAPMENT_FASTA.ArgumentText, OspreyCommandArgs.ARG_ENTRAPMENT.ArgumentText);
                }
                if (predictsOutputLibrary && !File.Exists(build.EntrapmentFastaPath))
                    return string.Format(OspreyResources.Program_LibraryBuildError_FASTA_file_not_found___0_, build.EntrapmentFastaPath);
            }
            if (build.EntrapmentInTargetsRatio.HasValue)
            {
                if (!build.Entrapment)
                {
                    return string.Format(OspreyResources.Program_LibraryBuildError__0__needs__1__,
                        OspreyCommandArgs.ARG_ENTRAPMENT_IN_TARGETS.ArgumentText, OspreyCommandArgs.ARG_ENTRAPMENT.ArgumentText);
                }
                if (!(build.EntrapmentInTargetsRatio.Value >= 0 && build.EntrapmentInTargetsRatio.Value <= 1))
                {
                    return string.Format(OspreyResources.Program_LibraryBuildError__0__must_be_in___1____2__,
                        OspreyCommandArgs.ARG_ENTRAPMENT_IN_TARGETS.ArgumentText, 0, 1);
                }
            }
            // The limits on the entrapment ratio apply to the total: --entrapment's ratio plus the
            // entrapment placed on target proteins, when any is asked for.
            if (build.EntrapmentRatio.HasValue || build.EntrapmentInTargetsRatio.HasValue)
            {
                double ratio = build.EntrapmentRatio ?? 1.0;
                double total = ratio + (build.EntrapmentInTargetsRatio ?? 0.0);
                if (ratio < 0 || !(total >= EntrapmentFastaSettings.MIN_ENTRAPMENT_RATIO && total <= 1))
                {
                    var ratioArgs = new List<string> { OspreyCommandArgs.ARG_ENTRAPMENT.ArgumentText };
                    if (ratio >= 0 && build.EntrapmentInTargetsRatio.HasValue)
                        ratioArgs.Add(OspreyCommandArgs.ARG_ENTRAPMENT_IN_TARGETS.ArgumentText);
                    return string.Format(OspreyResources.Program_LibraryBuildError__0__must_be_in___1____2__,
                        string.Join(@", ", ratioArgs), EntrapmentFastaSettings.MIN_ENTRAPMENT_RATIO, 1);
                }
            }
            // The tuning writes <out>.model.zip, so tuning from it would overwrite its own input,
            // and a re-run would tune again from the last result instead of finding it current.
            if (build.Tuning && build.ModelPath != null && !string.IsNullOrEmpty(config.OutputBlib) &&
                PathComparison.IsSamePath(build.ModelPath, LibraryBuildWorkflow.ModelPath(config)))
            {
                return string.Format(OspreyResources.Program_LibraryBuildError__0__names_the_model_this_run_writes___1___Copy_it__or_choose_another__2__,
                    OspreyCommandArgs.ARG_MODEL.ArgumentText, build.ModelPath, OspreyCommandArgs.ARG_OUTPUT.ShortArgumentText);
            }
            if (build.OptionsWithoutTrainingInput.Count > 0)
            {
                return string.Format(OspreyResources.Program_LibraryBuildError__0__can_be_used_only_with__1__,
                    string.Join(@", ", build.OptionsWithoutTrainingInput), OspreyCommandArgs.ARG_TRAINING_INPUT.ArgumentText);
            }
            if (build.Tuning)
            {
                // A tuning run that is also an input is checked with the inputs, where a spectra
                // cache may stand in for it; one searched for the tuning only is read here (a file,
                // or a folder-format run such as a Bruker .d). A task of the one command reads them
                // as its analysis reads its inputs, if at all: a node is given only what its task reads.
                var heldOut = build.TrainingInputs.Where(run => !config.InputFiles.Any(input => PathComparison.IsSamePath(input, run))).ToList();
                bool runsWhole = config.SelectedTask == null && build.Phase == null;
                foreach (string run in runsWhole ? heldOut : new List<string>())
                {
                    if (!File.Exists(run) && !Directory.Exists(run))
                        return string.Format(OspreyResources.Program_LibraryBuildError_Training_input_file_not_found___0_, run);
                }
                // The two analyses share the spectra cache, which is named by stem, so a tuning run
                // must not share its stem with another tuning run or with an input.
                string dupErr = DuplicateInputStemError(config.InputFiles.Concat(heldOut).ToList());
                if (dupErr == null)
                    dupErr = DuplicateInputStemError(build.TrainingInputs);
                if (dupErr != null)
                    return dupErr;
            }
            return null;
        }

        /// <summary>
        /// The resolution settings line and, when it was detected, the evidence: the measurement
        /// and the threshold it was compared with, or the scores file it was read from, and every
        /// input whose own spectra measure as the other resolution.
        /// </summary>
        private static void LogResolution(OspreyConfig config, bool detected, ResolutionDetection detection)
        {
            LogInfo(string.Format(OspreyResources.Program_Run_Resolution___0_, config.ResolutionMode.GetLocalizedString()));
            if (!detected)
            {
                // A library phase scores nothing, so an auto resolution there is never resolved.
                LogInfo(LogTag.PATH, LogKey.Format(LogKey.ROUTE_RESOLUTION, config.DetectResolution ? @"unused" : @"explicit"));
                return;
            }
            string choose = OspreyCommandArgs.ARG_RESOLUTION.ArgumentText + @" " +
                            OspreyCommandArgs.RESOLUTION_HRAM + @"|" + OspreyCommandArgs.RESOLUTION_UNIT;
            string modeText = config.ResolutionMode.GetLocalizedString();
            if (detection?.Mode == null)
            {
                var measurement = detection?.Measurement;
                LogWarning(measurement == null
                    ? string.Format(OspreyResources.Program_LogResolution_No_spectra_or_scores_file_of_the_inputs_shows_the_resolution__searching_at__0___Give__1__to_choose_it_yourself_,
                        modeText, choose)
                    : string.Format(OspreyResources.Program_LogResolution_The_MS2_spectra_of__0__hold_too_few_peaks_to_measure_the_resolution___1__adjacent_peaks_in__2__spectra___searching_at__3___Give__4__to_choose_it_yourself_,
                        detection.InputFile, measurement.SpacingCount, measurement.SpectrumCount, modeText, choose));
                LogInfo(LogTag.PATH, LogKey.Format(LogKey.ROUTE_RESOLUTION, @"undecided"));
                return;
            }
            if (detection.Measurement == null)
            {
                LogInfo(string.Format(OspreyResources.Program_LogResolution_Read_from_the_search_settings_recorded_in__0___since_no_spectra_of_the_inputs_are_at_hand_to_measure__Give__1__to_choose_it_yourself_,
                    detection.ScoresPath, choose));
                LogInfo(LogTag.PATH, LogKey.Format(LogKey.ROUTE_RESOLUTION, @"scores-file"));
                return;
            }
            var evidence = detection.Measurement;
            LogInfo(string.Format(config.ResolutionMode == ResolutionMode.HRAM
                    ? OspreyResources.Program_LogResolution_Measured_from_the_first__0__MS2_spectra_of__1____2__of_adjacent_peaks_are_within__3__m_z_of_each_other__closer_than_the__4__m_z_a_unit_resolution_analyzer_separates__Give__5__to_choose_it_yourself_
                    : OspreyResources.Program_LogResolution_Measured_from_the_first__0__MS2_spectra_of__1___the_closest__2__of_adjacent_peaks_are__3__m_z_apart__no_closer_than__4__m_z__as_at_unit_resolution__Give__5__to_choose_it_yourself_,
                evidence.SpectrumCount, detection.InputFile, ResolutionDetector.SPACING_QUANTILE.ToString(@"0.#%"),
                evidence.SpacingQuantile, ResolutionDetector.HRAM_MAX_SPACING, choose));
            LogInfo(LogTag.PATH, LogKey.Format(LogKey.ROUTE_RESOLUTION, @"spectra {0}", config.ResolutionMode));
            foreach (var disagreement in detection.Disagreements)
            {
                LogWarning(string.Format(OspreyResources.Program_LogResolution__0__measures_as__1____2__m_z___unlike__3___it_is_searched_at__4__with_the_other_inputs__Search_runs_of_different_resolution_separately_,
                    disagreement.Key, disagreement.Value.Mode.GetLocalizedString(), disagreement.Value.SpacingQuantile,
                    detection.InputFile, modeText));
            }
        }

        /// <summary>
        /// The startup line naming the training export, or null when <c>--training-export</c>
        /// is off. The export is a product of PerFileRescoring, so it is described only where
        /// that task runs - a straight-through run, <c>--task PerFileRescoring</c> or
        /// <c>--task TrainingExport</c> - by the same membership rule the driver applies.
        /// </summary>
        internal static string DescribeTrainingExport(OspreyConfig config)
        {
            if (!config.TrainingExport.Enabled)
                return null;
            if (!ScoringTaskShared.Includes<PerFileRescoreTask>(config) || config.DiagnosticsOnly)
            {
                return string.Format(OspreyResources.Program_DescribeTrainingExport_Training_export__not_written_by_this_run___0__writes_it_under__1___2___1___3__or_a_run_without__1__, OspreyCommandArgs.ARG_TRAINING_EXPORT.ArgumentText,
                    OspreyCommandArgs.ARG_TASK.ArgumentText, TrainingExportTask.TASK_NAME, PerFileRescoreTask.TASK_NAME);
            }
            return string.Format(OspreyResources.Program_DescribeTrainingExport_Training_export___0__per_run__run_q_____1___claimant_q_____2___XICs__3__,
                @"<stem>" + TrainingExportParquet.EXT, config.TrainingExport.EffectiveMaxQ(config.RunFdr),
                config.TrainingExport.EffectiveClaimantQ,
                config.TrainingExport.WriteXics ? OspreyResources.Program_DescribeTrainingExport_on : OspreyResources.Program_DescribeTrainingExport_off);
        }

        /// <summary>
        /// Why OSPREY_PASS2_VERIFY_WORKER cannot run, or null when it can or is off. Under the
        /// q-value transfer it re-scores each run's moved rows from their second-pass features
        /// (<c>Pass2FdrSidecar.VerifyTransferFile</c>), which are saved only with
        /// <c>--keep-scores-parquet</c>; a run that goes on to SecondPassFDR without them would
        /// fail there, after every other stage.
        /// </summary>
        internal static string VerifyWorkerError(OspreyConfig config)
        {
            if (!OspreyEnvironment.Pass2VerifyWorker ||
                !ScoringTaskShared.RunsStage7Join(config) || PerFileScoringTask.WritesFeaturesCheckpoint(config))
            {
                return null;
            }
            return string.Format(
                OspreyResources.Program_VerifyWorkerError__0__checks_the_second_pass_against_the_features_it_was_scored_from__which_are_saved_with__1___Add__1__or_unset__0__,
                @"OSPREY_PASS2_VERIFY_WORKER", OspreyCommandArgs.ARG_KEEP_SCORES_PARQUET.ArgumentText);
        }

        /// <summary>
        /// The training-export settings are refused rather than ignored when they cannot apply:
        /// given without <c>--training-export</c> (or <c>--task TrainingExport</c>) they would
        /// change nothing, and a q threshold outside (0, 1] selects nothing or everything.
        /// </summary>
        private static string TrainingExportError(TrainingExportConfig export, bool tuning)
        {
            // The one command's tuning search writes the export, so its settings apply there.
            if (export.HasSettingsWithoutExport && !tuning)
            {
                return string.Format(OspreyResources.Program_TrainingExportError__0____1__and__2__apply_only_with__3__,
                    OspreyCommandArgs.ARG_TRAINING_EXPORT_MAX_Q.ArgumentText,
                    OspreyCommandArgs.ARG_TRAINING_EXPORT_CLAIMANT_Q.ArgumentText,
                    OspreyCommandArgs.ARG_TRAINING_EXPORT_XICS.ArgumentText,
                    OspreyCommandArgs.ARG_TRAINING_EXPORT.ArgumentText);
            }
            if (export.MaxQ.HasValue && !(export.MaxQ.Value > 0 && export.MaxQ.Value <= 1))
                return string.Format(OspreyResources.Program_TrainingExportError__0__must_be_in__0__1__, OspreyCommandArgs.ARG_TRAINING_EXPORT_MAX_Q.ArgumentText);
            if (export.ClaimantQ.HasValue && !(export.ClaimantQ.Value > 0 && export.ClaimantQ.Value <= 1))
                return string.Format(OspreyResources.Program_TrainingExportError__0__must_be_in__0__1__, OspreyCommandArgs.ARG_TRAINING_EXPORT_CLAIMANT_Q.ArgumentText);
            // No pass-2 mode is refused here any more. OSPREY_PASS2_QVALUE=transfer was, while it
            // computed every run's second-pass q in SecondPassFDR after the export was written;
            // its per-run half runs in PerFileRescoring now (#4665), before the export.
            return null;
        }

        /// <summary>
        /// An error naming every input stem that appears more than once, with the paths that
        /// collide, or null when all stems are distinct. Ordinal comparison, matching the
        /// per-run maps this protects.
        /// </summary>
        private static string DuplicateInputStemError(IReadOnlyList<string> inputFiles)
        {
            var byStem = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string input in inputFiles)
            {
                string stem = Path.GetFileNameWithoutExtension(input) ?? string.Empty;
                if (!byStem.TryGetValue(stem, out var paths))
                {
                    paths = new List<string>();
                    byStem[stem] = paths;
                }
                paths.Add(input);
            }
            var collisions = byStem.Where(kv => kv.Value.Count > 1).ToList();
            if (collisions.Count == 0)
                return null;
            var sb = new StringBuilder();
            sb.AppendFormat(
                collisions.Count == 1
                    ? OspreyResources.Program_DuplicateInputStemError_1_input_file_name_appears_more_than_once_
                    : OspreyResources.Program_DuplicateInputStemError__0__input_file_names_appear_more_than_once_, collisions.Count);
            sb.Append(' ').Append(OspreyResources.Program_DuplicateInputStemError_Every_file_Osprey_writes_for_an_input_is_named_after_the_input_without_its_extension__so_);
            foreach (var kv in collisions)
                sb.Append('\n').AppendFormat(@"  '{0}': {1}", kv.Key, string.Join(@", ", kv.Value));
            return sb.ToString();
        }

        /// <summary>
        /// Applies the per-line stamps to the output and, with <c>--log-file</c>, redirects it to the
        /// file. False, with the error logged, when the file cannot be opened.
        /// </summary>
        private static bool OpenOutput(OspreyConfig config)
        {
            _out.IsTimeStamped = config.IsTimeStamped;
            _out.IsMemStamped = config.IsMemStamped;
            if (string.IsNullOrEmpty(config.LogFilePath))
                return true;
            try
            {
                _out = new CommandStatusWriter(new StreamWriter(config.LogFilePath))
                {
                    IsTimeStamped = config.IsTimeStamped,
                    IsMemStamped = config.IsMemStamped
                };
                return true;
            }
            catch (Exception ex)
            {
                LogError(string.Format(OspreyResources.Program_Run_Failed_to_open_log_file__0____1_, config.LogFilePath, ex.Message));
                return false;
            }
        }

        internal static void LogInfo(string message)
        {
            CommandOutput.Out.WriteLine(message);
        }

        internal static void LogInfo(LogTag tag, string text)
        {
            OspreyLog.Out.LogInfo(tag, text);
        }

        /// <summary>A tagged line formatted with the invariant culture (see <see cref="OspreyLog"/>).</summary>
        internal static void LogInfo(LogTag tag, string format, params object[] args)
        {
            OspreyLog.Out.LogInfo(tag, format, args);
        }

        internal static void LogWarning(string message)
        {
            // Through CommandOutput.Out (not _out directly) so a warning emitted
            // while a file runs in a MultiProgressReporter per-file scope
            // (--parallel-files) lands in that file's buffered block, in context,
            // instead of interleaving with the live "[i] p%" aggregate line. Off
            // the parallel path CommandOutput.Out is the same CommandStatusWriter,
            // so the output is unchanged.
            //
            // "Warning:" / "Error:" rather than a [TAG]: these lines are written for the
            // user, not for a tool, and follow Skyline's command-line convention (translated
            // with the rest of the text; CommandStatusWriter recognizes "Error:" in every
            // language Skyline ships).
            CommandOutput.Out.WriteLine(WarningPrefix + @" " + message);
        }

        internal static void LogError(string message)
        {
            // Errors go straight to the process writer (NOT the per-file buffer):
            // surface immediately rather than waiting for the file's block to flush
            // on completion, so a failing run reports the cause right away.
            _out.WriteLine(ErrorPrefix + @" " + message);
        }

        /// <summary>
        /// The "Warning:" a warning line starts with, in the current UI language. Read at each
        /// call, never cached, because tests switch the language in process.
        /// </summary>
        internal static string WarningPrefix
        {
            get { return OspreyResources.Program_LogWarning_Warning_; }
        }

        /// <summary>
        /// The "Error:" an error line starts with, in the current UI language. Every translation
        /// must be one <see cref="CommandStatusWriter.ERROR_PREFIXES"/> lists, or the exit code
        /// stops agreeing with the log.
        /// </summary>
        internal static string ErrorPrefix
        {
            get { return OspreyResources.Program_LogError_Error_; }
        }

        /// <summary>
        /// Make the paths Osprey builds artifact paths FROM absolute, with the platform
        /// separator: --output-dir, --cache-dir (both set by --work-dir) and -o. Given as
        /// D:/runs/x, a work directory was joined with '\' into D:/runs/x\file.spectra.bin in
        /// every artifact path and every log line that names one. The input and library paths
        /// stay as typed: they are echoed back to the user, and the input names are written
        /// into the blib. No hash or resume stamp reads a directory, so this changes no cache
        /// decision (<see cref="SearchIdentity"/> hashes file names only).
        /// </summary>
        private static void CanonicalizeOutputPaths(OspreyConfig config)
        {
            config.OutputDir = FullPathOrEmpty(config.OutputDir);
            config.CacheDir = FullPathOrEmpty(config.CacheDir);
            config.OutputBlib = FullPathOrEmpty(config.OutputBlib);
        }

        /// <summary>
        /// The <c>--diskstamp</c> stamper for this run, or null when it was not asked for. It writes to
        /// <see cref="_out"/> itself, not <see cref="CommandOutput.Out"/>: the timer thread must not
        /// land in whatever per-file block is open on another thread. <see cref="_out"/> is the
        /// writer the pipeline's lines end up in too, and a <see cref="CommandStatusWriter"/>
        /// synchronizes its sink, so the timer's lines and the pipeline's serialize on one lock.
        /// </summary>
        private static DiskStamper StartDiskStamper(OspreyConfig config)
        {
            if (!config.IsDiskStamped)
                return null;
            return DiskStamper.Start(GetDiskStampDirectory(config, ArtifactPaths.ResolveOutputDir),
                OspreyLog.FromDelegate(line => _out.WriteLine(line)));
        }

        /// <summary>
        /// The directory whose volume <c>--diskstamp</c> measures: where the run writes its per-file
        /// artifacts (the scores parquets and sidecars), as <paramref name="resolveOutputDir"/>
        /// (<see cref="ArtifactPaths.ResolveOutputDir"/>) resolves it for the first input -
        /// <c>--output-dir</c> when given, else that input's own folder. With no inputs (a library
        /// phase), <c>--output-dir</c>, else the folder of <c>-o</c>, else the current directory
        /// (empty). One volume only: a run that spreads its artifacts over several is measured on
        /// the first.
        /// </summary>
        internal static string GetDiskStampDirectory(OspreyConfig config, Func<string, string> resolveOutputDir)
        {
            if (config.InputFiles.Count > 0)
                return resolveOutputDir(config.InputFiles[0]);
            if (!string.IsNullOrEmpty(config.OutputDir))
                return config.OutputDir;
            return string.IsNullOrEmpty(config.OutputBlib) ? string.Empty : Path.GetDirectoryName(config.OutputBlib);
        }

        private static string FullPathOrEmpty(string path)
        {
            return string.IsNullOrEmpty(path) ? path : Path.GetFullPath(path);
        }
    }
}

/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 * AI assistance: Codex (GPT-6) <noreply .at. openai.com>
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
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Parquet;
using Parquet.Schema;
using pwiz.BiblioSpec.IO;
using pwiz.CarafeSharp.Contracts;
using pwiz.Common.Pipeline;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Chromatography;
using pwiz.Osprey.Core;
using pwiz.Osprey.FDR.ModelDiagnostics;
using pwiz.Osprey.IO;
using pwiz.Osprey.Tasks;
using pwiz.Osprey.Tasks.ModelDiagnostics;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// Runs the whole Osprey pipeline in-process on a small rectangle of real Stellar DIA data
    /// (<c>TestData\StellarSubset.zip</c>: one isolation window, 7 min of three runs, and a
    /// 358-precursor library; see its README.txt), in the manner of the regression's legs, which
    /// otherwise need the 4.5 GB Stellar download and minutes per leg. Each run takes seconds.
    ///
    /// <para>This is where checks of pipeline BEHAVIOR belong: caching, resume, task boundaries,
    /// sidecar contracts, route markers, which files a run writes. They are valid on any data,
    /// so they run here on every commit rather than as legs of <c>regression.ps1</c>, which keeps
    /// the results at real-data scale (issue #4728). The legs here follow the regression's modes:
    /// straight-through (mode 1), warm re-run with every task cached (mode 4), resume after
    /// invalidating the join (mode 2), second-pass rehydrate (mode 5), and the four-task HPC
    /// chain across process-like boundaries (mode 3, on both subsets), each re-run compared to
    /// the straight-through library at 1e-9 and the chain's FDR sidecars too. The data is not a scientific
    /// gate - the regression stays that - so the counts asserted are loose floors that catch a
    /// pipeline stopping early or detecting nothing.</para>
    ///
    /// <para>Assertions read only untranslated text: exit codes, library contents, file names and
    /// the [TASK] / [PATH] / [COUNT] lines --perf-stats writes.</para>
    /// </summary>
    [TestClass]
    public partial class SubsetPipelineTest
    {
        private const string DATA_ZIP = @"StellarSubset.zip";
        private const string ASTRAL_ZIP = @"AstralSubset.zip";
        private const string ASTRAL_LIBRARY_FILE = @"astral-subset-library.tsv";
        private const string LIBRARY_FILE = @"stellar-subset-library.tsv";
        private const string MANIFEST_FILE = @"manifest.tsv";
        private const string LIBDECOY_FILE = @"stellar-subset-libdecoy.tsv";
        private const string LIBDECOY_PAIRING_FILE = @"stellar-subset-libdecoy-pairing.tsv";
        private const string BLIB_FILE = @"output.blib";
        private const string FDR_FILE_LANES = @"OSPREY_FDR_FILE_LANES";
        private const string DIANN_REPORTS = @"OSPREY_DIANN_REPORTS";
        private const string PASS2_QVALUE = @"OSPREY_PASS2_QVALUE";
        private const string MZML_EXTENSION = SpectrumFileReader.EXT_MZML;
        private const string SPECTRA_CACHE_EXTENSION = SpectraCache.EXT;
        private const double TOLERANCE = 1e-9;

        // Floors well under what the data gives: about 162 precursors reported with the default
        // swap decoys. (With reversed decoys it was 177: 169 of the 178 the full 3-file run
        // detected in this rectangle, 8 of the 180 it did not.)
        private const int MIN_PRECURSORS = 140;
        private const double MIN_RECOVERED_FRACTION = 0.8;
        private const double MAX_NEWLY_DETECTED_FRACTION = 0.15;
        // The library-decoy variant reports about 150.
        private const int MIN_LIBDECOY_PRECURSORS = 100;
        // The Astral subset reports about 180 (144 with reversed decoys).
        private const int MIN_ASTRAL_PRECURSORS = 120;
        // A .blib of the subset library reports within a few precursors of the .tsv it came from
        // (the .blib stores intensities as float and its peaks are typed from m/z).
        private const double MIN_BLIB_LIBRARY_FRACTION = 0.9;
        // The Astral subset recovered about 141 of the 203 its full run detected (69%) with
        // reversed decoys.
        private const double MIN_ASTRAL_RECOVERED_FRACTION = 0.6;

        private static readonly string[] RUN_NAMES =
        {
            @"Ste-2024-12-02_HeLa_4mz_sDIA_400-900_20",
            @"Ste-2024-12-02_HeLa_4mz_sDIA_400-900_21",
            @"Ste-2024-12-02_HeLa_4mz_sDIA_400-900_22"
        };

        private static readonly string[] ASTRAL_RUN_NAMES =
        {
            @"Ast-2024-12-05_HeLa_3mzDIA_6mIIT_400-900_49",
            @"Ast-2024-12-05_HeLa_3mzDIA_6mIIT_400-900_55"
        };

        private static readonly string[] ALL_TASKS =
        {
            PerFileScoringTask.TASK_NAME, FirstPassFdrTask.TASK_NAME, PerFileRescoreTask.TASK_NAME,
            SecondPassFdrTask.TASK_NAME
        };

        // The tasks a search-level key change reaches: every task after the per-file scoring.
        private static readonly string[] KEYED_TASKS =
        {
            FirstPassFdrTask.TASK_NAME, PerFileRescoreTask.TASK_NAME, SecondPassFdrTask.TASK_NAME
        };

        private string _testDir;
        private string _dataDir;

        // The legs search the Stellar subset at unit resolution, and the test reads the parquets and
        // models they write: it must read them with the features those runs used, the unit-resolution
        // default set.
        private static PinFeatureSelection UnitFeatures => PinFeatureMask.For(ResolutionMode.UnitResolution, null);

        [TestInitialize]
        public void ExtractData()
        {
            _testDir = Path.Combine(Path.GetTempPath(), @"osprey-subset-" + Guid.NewGuid().ToString(@"N"));
            _dataDir = Path.Combine(_testDir, @"data");
            ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, @"TestData", DATA_ZIP), _dataDir);
        }

        [TestCleanup]
        public void DeleteTestDir()
        {
            if (Directory.Exists(_testDir))
                Directory.Delete(_testDir, true);
        }

        /// <summary>
        /// Straight-through, then the three in-place re-runs the regression makes of the same
        /// directory: warm (nothing invalidated), resume (join invalidated) and rehydrate (only
        /// the second pass invalidated). Each must produce the straight-through library. Then the
        /// same directory re-run under a changed validity key and as another build, where every
        /// task the change reaches must recompute rather than adopt what is on disk. Last, the
        /// same directory searched with one of its runs, a key change that leaves that run with
        /// no Stage 6 work, which must report a clean directory's library.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetStraightThroughAndReruns()
        {
            string straightDir = CreateDir(@"straight");
            string blib = Path.Combine(straightDir, BLIB_FILE);

            // Mode 1: straight-through. The second-pass worker verifier needs the features the
            // run saves only with --keep-scores-parquet, so it runs on the straight legs of the HPC
            // chains (AssertHpcChainMatchesStraight), not here. It writes the spectra caches, which
            // the resume below runs from with no mzML; a cache that exists is read whatever the
            // setting, so the re-runs do not repeat it.
            string straightLog = RunAnalysis(straightDir, DataInputs(), Verifier(false),
                OspreyCommandArgs.ARG_SPECTRA_CACHE.ArgumentText, OspreyArgNames.VALUE_ON);
            string log = straightLog;
            ValidateStraightThrough(straightDir, log);
            AssertFirstPassExperimentTotal(straightDir, log, DataInputs().Count());
            // The DIA-NN-shaped reports are written only under OSPREY_DIANN_REPORTS.
            Assert.IsFalse(File.Exists(Path.Combine(straightDir, OutputArtifact(OspreyReportWriter.EXT_PROTEIN_GROUPS))));
            Assert.IsFalse(File.Exists(Path.Combine(straightDir, OutputArtifact(OspreyReportWriter.EXT_STATS))));
            string coldBlib = Path.Combine(straightDir, @"output_cold.blib");
            File.Copy(blib, coldBlib);
            byte[] coldHash = HashFile(blib);
            // The library's finished form is kept in the work directory as a derived .blib, the
            // library's transfer format, in place of the .libcache, which is never written.
            string derivedLibrary = Path.Combine(straightDir, LIBRARY_FILE + LibraryLoader.DERIVED_LIBRARY_EXT);
            Assert.IsTrue(File.Exists(derivedLibrary), @"no derived library at " + derivedLibrary);
            Assert.IsFalse(File.Exists(Path.Combine(straightDir, LIBRARY_FILE + LibraryLoader.RETIRED_CACHE_EXT)), @"a .libcache was written");
            int libraryPrecursors = BlibComparer.CountRows(derivedLibrary, @"RefSpectra");
            AssertHasLine(log, string.Format(OspreyIOResources.LibraryLoader_Load_Saved_the_derived_library___0__precursors__to___1__,
                libraryPrecursors, derivedLibrary));
            Assert.IsNotNull(BlibMetadata.Read(derivedLibrary, OspreyBlibWriter.KEY_LIBRARY_HASH), @"the derived library carries no validity hash");
            byte[] derivedHash = HashFile(derivedLibrary);

            // Mode 4: the identical command again. Every task must report a cache hit, nothing
            // may be re-scored from spectra, and the library must not be rewritten.
            log = RunAnalysis(straightDir, DataInputs(), Verifier(false));
            AssertTasks(log, ALL_TASKS, Array.Empty<string>());
            AssertNoRecompute(log);
            CollectionAssert.AreEqual(coldHash, HashFile(blib), @"warm re-run rewrote the library");

            // Mode 2: invalidate the join and the library, and resume from the spectra caches
            // alone - the inputs are named in the work directory, where no mzML exists. The
            // first task to run reads the library from the derived .blib, which it does not
            // rewrite.
            // The join's own product is the experiment sidecar: each run's first-pass scores live
            // in its stub, which PerFileScoring owns.
            File.Delete(Path.Combine(straightDir, OutputArtifact(@"." + FdrScoresSidecar.LABEL_FIRST_PASS + FdrExperimentSidecar.EXT)));
            DeleteSecondPassOutputs(blib);
            log = RunAnalysis(straightDir, RunNames(straightDir, MZML_EXTENSION), Verifier(false));
            AssertTasks(log, new[] { PerFileScoringTask.TASK_NAME, PerFileRescoreTask.TASK_NAME },
                new[] { FirstPassFdrTask.TASK_NAME, SecondPassFdrTask.TASK_NAME });
            AssertNoRecompute(log);
            AssertHasLine(log, PathLine(LogKey.ROUTE_INPUT_SOURCE, @"spectra-cache"));
            AssertHasLine(log, string.Format(OspreyIOResources.LibraryLoader_Load_Loaded__0__library_precursors_from_the_derived_library___1__,
                libraryPrecursors, derivedLibrary));
            CollectionAssert.AreEqual(derivedHash, HashFile(derivedLibrary), @"the resume rewrote the derived library");
            AssertBlibsEqual(coldBlib, blib);

            // Mode 5: invalidate only the second pass, so its bundle is rebuilt from the first
            // pass's own sidecars.
            DeleteSecondPassOutputs(blib);
            log = RunAnalysis(straightDir, DataInputs(), Verifier(false));
            AssertTasks(log,
                new[] { PerFileScoringTask.TASK_NAME, FirstPassFdrTask.TASK_NAME, PerFileRescoreTask.TASK_NAME },
                new[] { SecondPassFdrTask.TASK_NAME });
            AssertNoRecompute(log);
            Assert.IsTrue(HasLine(log, PathLine(LogKey.ROUTE_FIRST_PASS_FDR, @"own-bundle-stream")) ||
                          HasLine(log, PathLine(LogKey.ROUTE_FIRST_PASS_FDR, @"survivor-loader-only")),
                @"rehydrate did not enter the first pass's own-bundle loader" + Environment.NewLine + log);
            AssertBlibsEqual(coldBlib, blib);
            // The rehydrate is the run an operator reaches for after running out of memory, so it
            // must keep both savings: Stage 7 folds one run at a time, and the library fragments
            // are released, against the summary the straight-through run wrote (#4650).
            AssertStreamedJoin(log);
            AssertFragmentRelease(log, straightLog);

            // --task FirstPassFDR over the finished directory, with its retained summary deleted
            // so the task owes an output. The cross-run reconciliation files the finished run left
            // beside each parquet once sent it down the resident route: every run's first-pass
            // candidates, plus an all-runs reconciliation bundle the training never reads. That
            // route is gone; the re-run must take the lean load and rebuild the same summary.
            Assert.AreEqual(RUN_NAMES.Length, Directory.GetFiles(straightDir, @"*" + ReconciliationFile.EXT).Length,
                @"no cross-run reconciliation files to tempt the resident route");
            string summary = Path.Combine(straightDir,
                OutputArtifact(@"." + FdrScoresSidecar.LABEL_FIRST_PASS + RetainedBaseIdSidecar.EXT));
            byte[] summaryHash = HashFile(summary);
            File.Delete(summary);
            log = RunAnalysis(straightDir, RunNames(straightDir, MZML_EXTENSION), Verifier(false),
                OspreyCommandArgs.ARG_TASK.ArgumentText, FirstPassFdrTask.TASK_NAME);
            CollectionAssert.AreEqual(summaryHash, HashFile(summary), @"the re-run wrote a different retained summary");

            AssertKeyChangeRecomputes(straightDir, coldBlib);
            AssertOtherBuildRecomputes(straightDir, coldBlib);
            // Last, because it leaves the directory holding a one-run analysis.
            AssertShrinkingWorkSetRecomputes(straightDir, straightLog);
        }

        /// <summary>
        /// The four-task HPC chain, each phase in its own directory holding only the files the
        /// previous phase shipped, as separate computers would run it. The chain's library and
        /// every FDR sidecar it wrote must equal the straight-through run's. Under both pass-2
        /// modes: the transfer's per-file half runs on the phase-3 workers like the default's
        /// (#4665), so phase 4 is shipped no first-pass file in either.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetHpcTaskChain()
        {
            var data = new Subset(_dataDir, LIBRARY_FILE, @"unit", RUN_NAMES);
            AssertHpcChainMatchesStraight(data);
            AssertHpcChainMatchesStraight(new Subset(_dataDir, LIBRARY_FILE, @"unit", RUN_NAMES,
                OspreyEnvironment.PASS2_QVALUE_TRANSFER), OspreyEnvironment.PASS2_QVALUE_TRANSFER + @"-");
            AssertVerifierNeedsFeatures(data);
            AssertVerifierCatchesCorruptAnswer(data, Path.Combine(_testDir, @"straight"));
        }

        /// <summary>
        /// FirstPassFDR needs every run's calibration file for the cross-run consensus.
        /// A readable file that records an unsuccessful fit is still a valid input.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestFirstPassFdrRequiresCalibration()
        {
            string workDir = CreateDir(@"first-pass-calibration");
            string run = RUN_NAMES[1] + @".replicate";
            string input = Path.Combine(workDir, run + MZML_EXTENSION);
            File.Copy(Path.Combine(_dataDir, RUN_NAMES[1] + MZML_EXTENSION), input);
            var inputs = new[] { input };
            RunAnalysis(workDir, inputs, Verifier(false),
                OspreyCommandArgs.ARG_TASK.ArgumentText, PerFileScoringTask.TASK_NAME);

            string path = Path.Combine(workDir, run + CalibrationIO.EXT);
            string consensus = Path.Combine(workDir, OutputArtifact(Stage6ConsensusFile.EXT));
            var args = new[] { OspreyCommandArgs.ARG_TASK.ArgumentText, FirstPassFdrTask.TASK_NAME };
            var stamp = ArtifactStamp.TryReadJsonHead(path);
            Assert.IsNotNull(stamp, path);
            File.Delete(path);
            AssertCalibrationRejected(workDir, inputs, args, path, consensus);
            File.WriteAllText(path, string.Empty);
            AssertCalibrationRejected(workDir, inputs, args, path, consensus);
            File.WriteAllText(path, @"{");
            AssertCalibrationRejected(workDir, inputs, args, path, consensus);
            File.WriteAllText(path, @"{}");
            AssertCalibrationRejected(workDir, inputs, args, path, consensus);
            File.WriteAllText(path, @"{""metadata"":{}}");
            AssertCalibrationRejected(workDir, inputs, args, path, consensus);

            var calibration = CalibrationParams.Uncalibrated();
            calibration.Metadata.CalibrationSuccessful = true;
            CalibrationIO.SaveCalibration(calibration, path, stamp);
            AssertCalibrationRejected(workDir, inputs, args, path, consensus);

            CalibrationIO.SaveCalibration(CalibrationParams.Uncalibrated(), path, stamp);
            RunAnalysis(workDir, inputs, Verifier(false), args);
            Assert.IsTrue(File.Exists(consensus), consensus);
        }

        /// <summary>
        /// An already scored run supplies the same calibration on full and partial resume.
        /// All three stems would collapse to "run" if the extension were stripped twice.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestFirstPassResumeWithDottedNames()
        {
            string workDir = CreateDir(@"dotted-names");
            var inputs = RUN_NAMES.Select((run, i) =>
            {
                string input = Path.Combine(workDir, @"run." + i + MZML_EXTENSION);
                File.Copy(Path.Combine(_dataDir, run + MZML_EXTENSION), input);
                return input;
            }).ToArray();
            var args = new[] { OspreyCommandArgs.ARG_TASK.ArgumentText, FirstPassTask.TASK_NAME };
            RunAnalysis(workDir, inputs, Verifier(false), args);
            string consensus = Path.Combine(workDir, OutputArtifact(Stage6ConsensusFile.EXT));
            byte[] expected = HashFile(consensus);

            // Rebuild the consensus from the three cached runs.
            File.Delete(consensus);
            string log = RunAnalysis(workDir, inputs, Verifier(false), args);
            AssertTasks(log, new[] { PerFileScoringTask.TASK_NAME }, new[] { FirstPassFdrTask.TASK_NAME });
            CollectionAssert.AreEqual(expected, HashFile(consensus), log);

            // One missing calibration makes scoring recompute that run and reuse the others.
            File.Delete(consensus);
            File.Delete(CalibrationIO.CalibrationPathForInput(inputs[0], workDir));
            log = RunAnalysis(workDir, inputs, Verifier(false), args);
            AssertTasks(log, Array.Empty<string>(), new[] { PerFileScoringTask.TASK_NAME, FirstPassFdrTask.TASK_NAME });
            Assert.AreEqual(1, SplitLines(log).Count(line => line.Contains(PathLine(LogKey.ROUTE_SCORE_FILE, string.Empty))), log);
            CollectionAssert.AreEqual(expected, HashFile(consensus), log);

            // A current stamp can survive damage to the model. Neither resume path
            // should silently drop this run's calibration or treat it as a bad parquet.
            File.Delete(consensus);
            string path = CalibrationIO.CalibrationPathForInput(inputs[0], workDir);
            var stamp = ArtifactStamp.TryReadJsonHead(path);
            Assert.IsNotNull(stamp, path);
            var calibration = CalibrationParams.Uncalibrated();
            calibration.Metadata.CalibrationSuccessful = true;
            CalibrationIO.SaveCalibration(calibration, path, stamp);
            AssertCalibrationRejected(workDir, inputs, args, path, consensus);
            File.Delete(CalibrationIO.CalibrationPathForInput(inputs[1], workDir));
            AssertCalibrationRejected(workDir, inputs, args, path, consensus);
        }

        /// <summary>
        /// A single run has no cross-run moves. Require its calibration before planning,
        /// even when the worker will never reload the mass calibration to move a peak.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestPerFileRescoringRequiresCalibration()
        {
            string workDir = CreateDir(@"rescore-calibration");
            string run = RUN_NAMES[1];
            var inputs = RunNames(_dataDir, MZML_EXTENSION, run).ToArray();
            RunAnalysis(workDir, inputs, Verifier(false),
                OspreyCommandArgs.ARG_TASK.ArgumentText, FirstPassTask.TASK_NAME);
            string path = Path.Combine(workDir, run + CalibrationIO.EXT);
            string plan = Path.Combine(workDir, run + ReconciliationFile.EXT);
            string scores = Path.Combine(workDir, run + ParquetScoreCache.EXT_SCORES_RECONCILED);
            var args = new[] { OspreyCommandArgs.ARG_TASK.ArgumentText, PerFileRescoreTask.TASK_NAME };
            byte[] original = File.ReadAllBytes(path);
            File.Delete(path);
            AssertCalibrationRejected(workDir, inputs, args, path, plan, scores);
            File.WriteAllText(path, @"{");
            AssertCalibrationRejected(workDir, inputs, args, path, plan, scores);
            File.WriteAllText(path, @"{""metadata"":{}}");
            AssertCalibrationRejected(workDir, inputs, args, path, plan, scores);
            File.WriteAllBytes(path, original);
            RunAnalysis(workDir, inputs, Verifier(false), args);
            Assert.IsTrue(File.Exists(plan), plan);
            Assert.IsTrue(File.Exists(scores), scores);
        }

        /// <summary>
        /// The library records each run's extraction parameters, so the task that writes it needs
        /// every run's calibration.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSecondPassFdrRequiresCalibration()
        {
            string workDir = CreateDir(@"second-pass-calibration");
            var inputs = RunNames(_dataDir, MZML_EXTENSION, RUN_NAMES).ToArray();
            RunAnalysis(workDir, inputs, Verifier(false));
            string path = CalibrationIO.CalibrationPathForInput(inputs[0], workDir);
            string blib = Path.Combine(workDir, BLIB_FILE);
            var args = new[] { OspreyCommandArgs.ARG_TASK.ArgumentText, SecondPassFdrTask.TASK_NAME };
            File.Delete(blib);
            File.Delete(path);
            AssertCalibrationRejected(workDir, inputs, args, path, blib);
            File.WriteAllText(path, @"{");
            AssertCalibrationRejected(workDir, inputs, args, path, blib);
        }

        /// <summary>
        /// A failure to write a diagnostic dump must leave the calibration available to
        /// the join. A directory at the dump path blocks the write on every platform.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestCalibrationDumpFailure()
        {
            string workDir = CreateDir(@"calibration-dump");
            var inputs = RunNames(_dataDir, MZML_EXTENSION, RUN_NAMES).ToArray();
            RunAnalysis(workDir, inputs, Verifier(false),
                OspreyCommandArgs.ARG_TASK.ArgumentText, FirstPassTask.TASK_NAME);
            string consensus = Path.Combine(workDir, OutputArtifact(Stage6ConsensusFile.EXT));
            byte[] expected = HashFile(consensus);
            File.Delete(consensus);

            const string dump = @"cs_stage6_calibration.tsv";
            Directory.CreateDirectory(Path.Combine(workDir, dump));
            var variables = new Dictionary<string, string>(Verifier(false)) { [@"OSPREY_DUMP_CALIBRATION"] = @"1" };
            string savedDirectory = Directory.GetCurrentDirectory();
            try
            {
                Directory.SetCurrentDirectory(workDir);
                string log = RunAnalysis(workDir, inputs, variables,
                    OspreyCommandArgs.ARG_TASK.ArgumentText, FirstPassFdrTask.TASK_NAME);
                StringAssert.Contains(log, dump);
                CollectionAssert.AreEqual(expected, HashFile(consensus), log);
            }
            finally
            {
                Directory.SetCurrentDirectory(savedDirectory);
            }
        }

        private void AssertCalibrationRejected(string workDir, IEnumerable<string> inputs, string[] args,
            string path, params string[] outputs)
        {
            string log = RunAnalysisExpecting(workDir, inputs, LIBRARY_FILE, Verifier(false),
                Program.EXIT_CODE_FAILURE_TO_START, args);
            StringAssert.Contains(SplitLines(log).Single(CommandStatusWriter.IsErrorLine), Path.GetFileName(path));
            foreach (string output in outputs)
                Assert.IsFalse(File.Exists(output), output);
        }

        /// <summary>
        /// The second-pass worker verifier re-scores each run's moved rows from the features
        /// --keep-scores-parquet saves, so a search that asks for it without them is refused
        /// before any work.
        /// </summary>
        private void AssertVerifierNeedsFeatures(Subset data)
        {
            string workDir = CreateDir(@"verify-without-features");
            string log = RunOspreyExpecting(data.AnalysisArgs(workDir), data.Variables(true),
                Program.EXIT_CODE_FAILURE_TO_START);
            StringAssert.Contains(log, string.Format(
                OspreyResources.Program_VerifyWorkerError__0__checks_the_second_pass_against_the_features_it_was_scored_from__which_are_saved_with__1___Add__1__or_unset__0__,
                @"OSPREY_PASS2_VERIFY_WORKER", OspreyCommandArgs.ARG_KEEP_SCORES_PARQUET.ArgumentText));
            Assert.IsFalse(log.Contains(TaskLine(PerFileScoringTask.TASK_NAME, @"starting")), log);
        }

        /// <summary>
        /// A reconciled stub whose second-pass score differs from what its run's worker computed
        /// is caught by the verifier, which names the file and the entry. Only SecondPassFDR runs
        /// again: the stub keeps its stamp, so the rescore still adopts it.
        /// </summary>
        private void AssertVerifierCatchesCorruptAnswer(Subset data, string straightDir)
        {
            string run = data.Runs[0];
            string reconciled = Path.Combine(straightDir, run + ParquetScoreCache.EXT_SCORES_RECONCILED);
            uint corruptedEntryId = OffsetFirstValue(reconciled, @"score", 1.0);
            DeleteSecondPassOutputs(Path.Combine(straightDir, BLIB_FILE));
            string output;
            int exitCode;
            using (EnvVar.OverrideVariables(data.Variables(true)))
            {
                exitCode = InProcessOsprey.Run(data.AnalysisArgs(straightDir)
                    .Concat(new[] { OspreyCommandArgs.ARG_KEEP_SCORES_PARQUET.ArgumentText }).ToArray(), out output);
            }
            Assert.AreNotEqual(Program.EXIT_CODE_SUCCESS, exitCode, output);
            AssertHasLine(output, PathLine(LogKey.ROUTE_SECOND_PASS_FOLD, @"verify=on runs=" + data.Runs.Length));
            StringAssert.Contains(output, reconciled);
            StringAssert.Contains(output, string.Format(CultureInfo.InvariantCulture, @" {0} ", corruptedEntryId));
            Assert.IsFalse(File.Exists(Path.Combine(straightDir, BLIB_FILE)), output);
        }

        /// <summary>
        /// Rewrite the parquet at <paramref name="path"/> with <paramref name="offset"/> added to the
        /// first row's <paramref name="column"/>, keeping every other value and the footer metadata
        /// (the validity stamp among it). Returns the first row's entry_id.
        /// </summary>
        private static uint OffsetFirstValue(string path, string column, double offset)
        {
            var source = new MemoryStream(File.ReadAllBytes(path));
            uint firstEntryId;
            var reader = ParquetReader.CreateAsync(source).GetAwaiter().GetResult();
            try
            {
                using var output = new FileStream(path, FileMode.Create, FileAccess.Write);
                var fields = reader.Schema.GetDataFields();
                var writer = ParquetWriter.CreateAsync(reader.Schema, output).GetAwaiter().GetResult();
                writer.CustomMetadata = reader.CustomMetadata;
                firstEntryId = 0;
                for (int g = 0; g < reader.RowGroupCount; g++)
                {
                    using (var groupReader = reader.OpenRowGroupReader(g))
                    using (var group = writer.CreateRowGroup())
                    {
                        int rows = checked((int)groupReader.RowCount);
                        foreach (var field in fields)
                        {
                            if (field.ClrType == typeof(double))
                            {
                                var values = ReadValues<double>(groupReader, field, rows);
                                if (g == 0 && field.Name == column)
                                    values[0] += offset;
                                group.WriteAsync(field, new ReadOnlyMemory<double>(values)).GetAwaiter().GetResult();
                            }
                            else if (field.ClrType == typeof(uint))
                            {
                                var values = ReadValues<uint>(groupReader, field, rows);
                                if (g == 0 && field.Name == @"entry_id")
                                    firstEntryId = values[0];
                                group.WriteAsync(field, new ReadOnlyMemory<uint>(values)).GetAwaiter().GetResult();
                            }
                            else if (field.ClrType == typeof(byte))
                            {
                                group.WriteAsync(field, new ReadOnlyMemory<byte>(ReadValues<byte>(groupReader, field, rows)))
                                    .GetAwaiter().GetResult();
                            }
                            else if (field.ClrType == typeof(bool))
                            {
                                group.WriteAsync(field, new ReadOnlyMemory<bool>(ReadValues<bool>(groupReader, field, rows)))
                                    .GetAwaiter().GetResult();
                            }
                            else
                            {
                                Assert.Fail(@"no rewrite for column " + field.Name);
                            }
                        }
                    }
                }
                // Writes the footer
                writer.DisposeAsync().GetAwaiter().GetResult();
            }
            finally
            {
                reader.DisposeAsync().GetAwaiter().GetResult();
            }
            return firstEntryId;
        }

        private static T[] ReadValues<T>(ParquetRowGroupReader groupReader, DataField field, int rows) where T : struct
        {
            var values = new T[rows];
            groupReader.ReadAsync(field, values.AsMemory()).GetAwaiter().GetResult();
            return values;
        }

        /// <summary>
        /// The same chain over ONE run: no task refuses a single input, the empty consensus leaves
        /// PerFileRescoring no plan for the run, and the result is the one-run straight-through
        /// search's - so the chain has one shape whatever the run count.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetHpcTaskChainOneRun()
        {
            AssertHpcChainMatchesStraight(new Subset(_dataDir, LIBRARY_FILE, @"unit", new[] { RUN_NAMES[1] }), @"onerun-");
        }

        /// <summary>
        /// The same chain on the Astral subset: high-resolution scoring on both sides of every
        /// task boundary.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestAstralSubsetHpcTaskChain()
        {
            AssertHpcChainMatchesStraight(new Subset(ExtractAstral(), ASTRAL_LIBRARY_FILE, @"hram", ASTRAL_RUN_NAMES));
        }

        /// <summary>
        /// <c>--resolution auto</c>, the default (#4893). The Stellar subset measures as unit
        /// resolution and the Astral subset as high resolution, each well away from the threshold,
        /// and a run measures the same from its spectra cache as from its mzML. Then the one-run
        /// Stellar chain without <c>--resolution</c>: PerFileScoring measures the mzML,
        /// PerFileRescoring the spectra cache, and the two FDR nodes, handed only scores files,
        /// read the resolution the scores were written under. Every node reaches unit resolution,
        /// and the library is the one an explicit <c>--resolution unit</c> search writes.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetResolutionDetection()
        {
            string run = RUN_NAMES[1];
            var stellar = AssertMeasures(Path.Combine(_dataDir, run + MZML_EXTENSION), ResolutionMode.UnitResolution);
            AssertMeasures(Path.Combine(ExtractAstral(), ASTRAL_RUN_NAMES[0] + MZML_EXTENSION), ResolutionMode.HRAM);

            var logs = new Dictionary<string, string>();
            // With --spectra-cache on, so the chain ships the PerFileScoring node's cache to the
            // rescore node in place of the mzML.
            var detected = new Subset(_dataDir, LIBRARY_FILE, null, new[] { run },
                moreArgs: new[] { OspreyCommandArgs.ARG_SPECTRA_CACHE.ArgumentText, OspreyArgNames.VALUE_ON });
            AssertHpcChainMatchesStraight(detected, @"detect-", logs);
            string measuredUnit = string.Format(CultureInfo.InvariantCulture, @"spectra {0}", ResolutionMode.UnitResolution);
            foreach (string measuring in new[] { @"straight", PerFileScoringTask.TASK_NAME, PerFileRescoreTask.TASK_NAME })
                AssertHasLine(logs[measuring], PathLine(LogKey.ROUTE_RESOLUTION, measuredUnit));
            foreach (string reading in new[] { FirstPassFdrTask.TASK_NAME, SecondPassFdrTask.TASK_NAME })
                AssertHasLine(logs[reading], PathLine(LogKey.ROUTE_RESOLUTION, @"scores-file"));

            // The PerFileScoring node wrote the run's spectra cache, which measures exactly as the mzML did.
            string cache = Path.Combine(_testDir, @"detect-phase1_" + run, run + SPECTRA_CACHE_EXTENSION);
            var fromCache = new ResolutionMeasurement();
            Assert.IsTrue(SpectraCache.VisitMs2Spectra(cache, null, fromCache.Add));
            Assert.AreEqual(stellar.SpectrumCount, fromCache.SpectrumCount);
            Assert.AreEqual(stellar.SpacingQuantile, fromCache.SpacingQuantile);

            // The same search with --resolution unit writes the same library.
            var explicitUnit = new Subset(_dataDir, LIBRARY_FILE, OspreyCommandArgs.RESOLUTION_UNIT, detected.Runs);
            string explicitDir = CreateDir(@"explicit-straight");
            string explicitLog = RunOsprey(explicitUnit.AnalysisArgs(explicitDir), explicitUnit.Variables(false));
            AssertHasLine(explicitLog, PathLine(LogKey.ROUTE_RESOLUTION, @"explicit"));
            AssertBlibsEqual(Path.Combine(explicitDir, BLIB_FILE), Path.Combine(_testDir, @"detect-straight", BLIB_FILE));
        }

        /// <summary>
        /// The StellarLibDecoy / StellarGenDecoyEntrap legs: a library that supplies its own
        /// decoys and carries shuffled entrapment peptides, searched with its pairing manifest,
        /// the model diagnostics report and FDRBench input for both passes. The manifest places
        /// half the entrapment on real target proteins (the protein-aware audit), whose class
        /// only the manifest records: the run must still treat it as entrapment, in the FDP
        /// views' placement split and the pairing manifest written for FDRBench, and the
        /// result keeps it. Then the report again from the finished analysis alone, with
        /// <c>--task ModelDiagnostics</c>. Last, the same search with <c>--strip-entrapment</c>,
        /// whose library and reports leave every entrapment peptide and entrapment-only
        /// protein group out.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetLibraryDecoysAndReports()
        {
            string workDir = CreateDir(@"libdecoy");
            string bench = Path.Combine(workDir, @"bench.tsv");
            string manifest = WriteEntrapmentOnTargetManifest(Path.Combine(_dataDir, LIBDECOY_PAIRING_FILE),
                Path.Combine(workDir, LIBDECOY_PAIRING_FILE), out var onTargetSequences);
            var entrapmentSequences = new HashSet<string>(DecoyPairingManifest.FromTsv(manifest).Kinds()
                .Where(kv => kv.Value == PeptideKind.PTarget).Select(kv => kv.Key), StringComparer.Ordinal);
            var args = new[]
            {
                OspreyCommandArgs.ARG_DECOYS_IN_LIBRARY.ArgumentText,
                OspreyCommandArgs.ARG_DECOY_PAIRING_MANIFEST.ArgumentText, manifest,
                OspreyCommandArgs.ARG_MODEL_DIAGNOSTICS.ArgumentText,
                OspreyCommandArgs.ARG_FDRBENCH.ArgumentText, bench,
                OspreyCommandArgs.ARG_FDRBENCH_PASS.ArgumentText, @"both"
            }.Concat(EntrapmentPassesArgs()).ToArray();
            RunAnalysis(workDir, DataInputs(), LIBDECOY_FILE, WithDiannReports(Verifier(false)), args);
            string blib = Path.Combine(workDir, BLIB_FILE);
            Assert.IsTrue(BlibComparer.CountRows(blib, @"RefSpectra") >= MIN_LIBDECOY_PRECURSORS);
            // No decoy reaches the library, but entrapment peptides compete as targets and reach
            // it. On this subset only entrapment on a target protein does, riding that protein's
            // evidence through the protein gate: no entrapment-only protein group passes, so the
            // entrapment accession never reaches the library's Proteins table either way.
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"Proteins", @"accession LIKE 'decoy_%'"));
            // Decoy proteins win units of this library's competition, so the group PEPs are fitted and
            // reach the library: not all at the 1.0 a PEP that never reached the row would leave.
            Assert.IsTrue(BlibComparer.CountWhere(blib, @"Proteins", @"Pep < 1") > 0, @"no protein group PEP below 1");
            Assert.IsTrue(CountEntrapmentPrecursors(blib, entrapmentSequences) > 0, @"no entrapment precursor in the library");
            string proteinGroups = Path.Combine(workDir, OutputArtifact(OspreyReportWriter.EXT_PROTEIN_GROUPS));
            CountEntrapmentGroups(proteinGroups, entrapmentSequences, out int reportedEntrapmentPeptides);
            Assert.IsTrue(reportedEntrapmentPeptides > 0, @"no entrapment peptide in the protein-group report");
            foreach (string pass in new[] { @"pass1", @"pass2" })
                AssertHasRows(Path.ChangeExtension(bench, pass + @".tsv"));
            // The pairing manifest written for FDRBench labels the entrapment on target proteins
            // as entrapment, which nothing in its accessions does.
            AssertFdrBenchManifestKinds(Path.ChangeExtension(bench, @"pass1.tsv") + FdrBenchInputWriter.EXT_PAIRING, onTargetSequences);
            // The protein-group and summary reports, under OSPREY_DIANN_REPORTS, are named from
            // the output library.
            AssertHasRows(proteinGroups);
            AssertHasRows(Path.Combine(workDir, OutputArtifact(OspreyReportWriter.EXT_STATS)));
            string diagnosticsReport = Path.Combine(workDir, OutputArtifact(ModelDiagnosticsReport.EXT_HTML));
            AssertHasRows(diagnosticsReport);
            string pass1Product = Path.Combine(workDir, OutputArtifact(ModelDiagnosticsReport.EXT_PASS1));
            // Each run trains its own first-pass model, which collects no training-set analysis
            // (a report per run nobody reads), so the pass-1 product carries none.
            var trainingSet = JObject.Parse(File.ReadAllText(pass1Product))[@"trainingSet"];
            Assert.IsTrue(trainingSet == null || trainingSet.Type == JTokenType.Null, pass1Product + @": " + trainingSet);
            AssertPlacementSplit(pass1Product);
            AssertProteinEntrapmentView(Path.Combine(workDir, OutputArtifact(ModelDiagnosticsReport.EXT_PASS2)));
            AssertFragmentMassErrors(workDir, diagnosticsReport);
            // With the optional reports on (diagnostics, FDRBench), still nothing replicated.
            AssertNoReplicatedPerRunOutputs(workDir, RUN_NAMES);

            // Mode 2 with the report on: a resume that re-runs the first pass (its experiment sidecar
            // deleted) rewrites its q-values bit-identically, which must leave the fragment
            // mass-error summaries current, so PerFileRescoring still skips.
            File.Delete(Path.Combine(workDir, OutputArtifact(@"." + FdrScoresSidecar.LABEL_FIRST_PASS + FdrExperimentSidecar.EXT)));
            DeleteSecondPassOutputs(blib);
            string resumeLog = RunAnalysis(workDir, DataInputs(), LIBDECOY_FILE, Verifier(false), args);
            AssertTasks(resumeLog, new[] { PerFileScoringTask.TASK_NAME, PerFileRescoreTask.TASK_NAME },
                new[] { FirstPassFdrTask.TASK_NAME, SecondPassFdrTask.TASK_NAME });

            // The report alone, from what the analysis left: every analysis task is cached.
            File.Delete(diagnosticsReport);
            string log = RunAnalysis(workDir, DataInputs(), LIBDECOY_FILE, Verifier(false),
                args.Concat(new[] { OspreyCommandArgs.ARG_TASK.ArgumentText, ModelDiagnosticsTask.TASK_NAME }).ToArray());
            AssertNoRecompute(log);
            AssertHasRows(diagnosticsReport);

            // The same search leaving the entrapment out of the result: no entrapment precursor
            // or protein in the library, whichever protein it sits on, and no entrapment peptide
            // or entrapment-only group in the reports, while the targets are reported as before.
            string stripDir = CreateDir(@"libdecoy-strip");
            RunAnalysis(stripDir, DataInputs(), LIBDECOY_FILE, WithDiannReports(Verifier(false)), new[]
            {
                OspreyCommandArgs.ARG_DECOYS_IN_LIBRARY.ArgumentText,
                OspreyCommandArgs.ARG_DECOY_PAIRING_MANIFEST.ArgumentText, manifest,
                OspreyCommandArgs.ARG_STRIP_ENTRAPMENT.ArgumentText
            }.Concat(EntrapmentPassesArgs()).ToArray());
            string strippedBlib = Path.Combine(stripDir, BLIB_FILE);
            var targetKeys = ReadPrecursorKeys(blib).Where(key => !entrapmentSequences.Contains(key.Split('|')[0])).ToList();
            CollectionAssert.AreEquivalent(targetKeys, ReadPrecursorKeys(strippedBlib).ToList(), @"the targets reported differ");
            Assert.AreEqual(0, CountEntrapmentPrecursors(strippedBlib, entrapmentSequences));
            Assert.AreEqual(0, CountEntrapmentProteins(strippedBlib));
            string strippedGroups = Path.Combine(stripDir, OutputArtifact(OspreyReportWriter.EXT_PROTEIN_GROUPS));
            Assert.AreEqual(0, CountEntrapmentGroups(strippedGroups, entrapmentSequences, out int strippedPeptides));
            Assert.AreEqual(0, strippedPeptides, @"entrapment peptides listed in the protein-group report");
            AssertHasRows(Path.Combine(stripDir, OutputArtifact(OspreyReportWriter.EXT_STATS)));
        }

        /// <summary>
        /// The feature set under which an entrapment precursor passes on the library-decoy subset, for
        /// the legs that check how entrapment is reported. A few hundred precursors at 1% FDR pass
        /// zero or one entrapment precursor; under the default set none passes, under the core set one
        /// does, with the MS2 m/z offset curve as with the mean, so these legs pin the set rather than
        /// depend on that count.
        /// </summary>
        private static string[] EntrapmentPassesArgs()
        {
            return FeatureSetArgs(OspreyFeatureSet.core);
        }

        /// <summary>RefSpectra rows of <paramref name="blib"/> whose sequence is one of <paramref name="entrapmentSequences"/>.</summary>
        private static int CountEntrapmentPrecursors(string blib, HashSet<string> entrapmentSequences)
        {
            return ReadPrecursorKeys(blib).Count(key => entrapmentSequences.Contains(key.Split('|')[0]));
        }

        /// <summary>Proteins rows of <paramref name="blib"/> carrying the entrapment accession marker.</summary>
        private static int CountEntrapmentProteins(string blib)
        {
            return BlibComparer.CountWhere(blib, @"Proteins", @"instr(accession, '_p_target') > 0");
        }

        /// <summary>
        /// Rows of the protein-group report at <paramref name="path"/> made only of entrapment
        /// accessions; <paramref name="entrapmentPeptides"/> receives the number of grouping
        /// peptides, over every row, whose sequence is one of <paramref name="entrapmentSequences"/>.
        /// </summary>
        private static int CountEntrapmentGroups(string path, HashSet<string> entrapmentSequences, out int entrapmentPeptides)
        {
            int groups = 0;
            entrapmentPeptides = 0;
            foreach (string line in File.ReadLines(path).Skip(1))
            {
                var fields = line.Split('\t');
                if (fields[0].Split(';').All(accession => EntrapmentLibraryClassifier.IsEntrapment(new[] { accession })))
                    groups++;
                entrapmentPeptides += fields[6].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Count(peptide => entrapmentSequences.Contains(DiannTsvLoader.StripModifications(peptide)));
            }
            return groups;
        }

        /// <summary>
        /// The pairing manifest Osprey wrote for FDRBench at <paramref name="path"/> calls every
        /// peptide of <paramref name="onTargetSequences"/> it lists entrapment (p_target), and
        /// lists some of them.
        /// </summary>
        private static void AssertFdrBenchManifestKinds(string path, HashSet<string> onTargetSequences)
        {
            var kinds = DecoyPairingManifest.FromTsv(path).Kinds().Where(kv => onTargetSequences.Contains(kv.Key)).ToList();
            Assert.IsTrue(kinds.Count > 0, @"no entrapment on a target protein in " + path);
            foreach (var kv in kinds)
                Assert.AreEqual(PeptideKind.PTarget, kv.Value, kv.Key);
        }

        /// <summary>
        /// Every FDP view of the first-pass diagnostics product at <paramref name="path"/> splits
        /// its entrapment by protein placement, with entrapment on target proteins accepted by
        /// the last threshold and the two halves summing to the entrapment accepted.
        /// </summary>
        private static void AssertPlacementSplit(string path)
        {
            var views = Token(JObject.Parse(File.ReadAllText(path)), @"fdpViews");
            Assert.IsTrue(views.Any(), @"no FDP view in " + path);
            foreach (var view in views)
            {
                string label = (string)Token(view, @"label");
                Assert.IsTrue((bool)Token(view, @"hasPlacementSplit"), label);
                var accepted = Token(view, @"nEntrapmentAccepted").Select(n => (int)n).ToArray();
                var onTarget = Token(view, @"nEntrapmentOnTargetProteins").Select(n => (int)n).ToArray();
                var onOwn = Token(view, @"nEntrapmentOnEntrapmentProteins").Select(n => (int)n).ToArray();
                Assert.AreEqual(accepted.Length, onTarget.Length, label);
                Assert.AreEqual(accepted.Length, onOwn.Length, label);
                for (int i = 0; i < accepted.Length; i++)
                    Assert.AreEqual(accepted[i], onTarget[i] + onOwn[i], label);
                Assert.IsTrue(onTarget.Last() > 0, label + @": no entrapment on a target protein accepted");
                Assert.IsTrue(onOwn.Last() > 0, label + @": no entrapment on its own protein accepted");
                Assert.IsTrue((double)Token(view, @"ratioOnTargetProteins") > 0, label);
                Assert.IsTrue((double)Token(view, @"ratioOnEntrapmentProteins") > 0, label);
                // The library's host proteins were recorded, so the coverage-weighted estimate is
                // there: at every threshold no lower than the fraction of the list that is
                // accepted entrapment, and no higher than the target-protein half read plainly
                // plus the accepted entrapment of the other half.
                var weighted = Token(view, @"coverageWeighted").Select(n => (double)n).ToArray();
                var weightSum = Token(view, @"coverageWeightOnTargetProteins").Select(n => (double)n).ToArray();
                var targets = Token(view, @"nTargetAccepted").Select(n => (int)n).ToArray();
                Assert.AreEqual(accepted.Length, weighted.Length, label);
                for (int i = 0; i < accepted.Length; i++)
                {
                    Assert.IsTrue(weightSum[i] >= 0 && weightSum[i] <= onTarget[i] + 1e-9, label);
                    Assert.IsTrue(weighted[i] >= (double)accepted[i] / (targets[i] + accepted[i]) - 1e-12, label);
                }
                Assert.IsTrue(weightSum.Last() < onTarget.Last(),
                    label + @": no accepted target on any host protein of an accepted entrapment hit");
            }
        }

        /// <summary>
        /// The second-pass diagnostics product at <paramref name="path"/> carries the protein-group
        /// entrapment view, swept over the reported groups against the library's entrapment proteins.
        /// </summary>
        private static void AssertProteinEntrapmentView(string path)
        {
            var view = Token(JObject.Parse(File.ReadAllText(path)), @"proteinEntrapment");
            Assert.IsTrue(view.HasValues, @"proteinEntrapment null in " + path);
            Assert.IsTrue((int)Token(view, @"nLibraryEntrapmentProteins") > 0, path);
            Assert.IsTrue((int)Token(view, @"nLibraryTargetProteins") > 0, path);
            int points = Token(view, @"q").Count();
            Assert.IsTrue(points > 0, path);
            Assert.AreEqual(points, Token(view, @"combined").Count(), path);
            Assert.AreEqual(points, Token(view, @"nEntrapmentGroups").Count(), path);
        }

        /// <summary>The property <paramref name="key"/> of <paramref name="parent"/>, which must be there.</summary>
        private static JToken Token(JToken parent, string key)
        {
            var value = parent[key];
            Assert.IsNotNull(value, key + @" missing");
            return value;
        }

        /// <summary>
        /// Interrupted second-pass rescoring (regression mode 8; mode 9, a crash between a run's two
        /// products, has no shape now that the reconciled stub is its only one), on the library-decoy
        /// search with the diagnostics report. The last run's rescore is cut and the same command run
        /// again: it must re-score that run and only that run, say so, and finish to the
        /// uninterrupted library.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetRescoreResume()
        {
            string workDir = CreateDir(@"rescore-resume");
            // With the spectra caches written: the resumed command names its inputs in the work
            // directory, where there is no mzML to read again.
            var args = LibDecoyDiagnosticsArgs()
                .Concat(new[] { OspreyCommandArgs.ARG_SPECTRA_CACHE.ArgumentText, OspreyArgNames.VALUE_ON }).ToArray();
            RunAnalysis(workDir, DataInputs(), LIBDECOY_FILE, Verifier(false), args);
            string blib = Path.Combine(workDir, BLIB_FILE);
            string uninterruptedBlib = Path.Combine(workDir, @"output_uninterrupted.blib");
            File.Copy(blib, uninterruptedBlib);
            string cutRun = RUN_NAMES[RUN_NAMES.Length - 1];

            // Mode 8: a rescore that stopped before the last run - its product does not exist.
            // Once, any current second-pass file read as "the rescore is finished", and the
            // remaining runs carried first-pass q-values into the library.
            CutRescore(workDir, cutRun);
            DeleteSecondPassOutputs(blib);
            string log = RunAnalysis(workDir, RunNames(workDir, MZML_EXTENSION), LIBDECOY_FILE, Verifier(false), args);
            Assert.AreEqual(RUN_NAMES.Length, Directory.GetFiles(workDir, @"*" + ParquetScoreCache.EXT_SCORES_RECONCILED).Length,
                @"the rescore did not finish the cohort" + Environment.NewLine + log);
            AssertHasLine(log, PathLine(LogKey.ROUTE_RESCORE_RESUME, string.Empty));
            AssertRescoredOnly(log, 1);
            AssertBlibsEqual(uninterruptedBlib, blib);

            // A fragment mass-error summary that fails while its run re-scores - a directory holds
            // its path, so it cannot be written - is reported once, not measured again from disk by
            // the same run, and does not fail the analysis.
            CutRescore(workDir, cutRun);
            DeleteSecondPassOutputs(blib);
            string summaryPath = Path.Combine(workDir, cutRun + FragmentMassErrorWriter.EXT);
            File.Delete(summaryPath);
            Directory.CreateDirectory(summaryPath);
            log = RunAnalysis(workDir, RunNames(workDir, MZML_EXTENSION), LIBDECOY_FILE, Verifier(false), args);
            AssertRescoredOnly(log, 1);
            string failure = string.Format(
                OspreyTasksResources.PerFileRescoreTask_WriteFragmentMassErrors_The_fragment_mass_error_summary_failed_for__0____1_,
                Path.Combine(workDir, cutRun + MZML_EXTENSION), string.Empty);
            Assert.AreEqual(1, SplitLines(log).Count(line => line.Contains(failure)),
                @"the failed fragment mass-error summary was not reported exactly once" + Environment.NewLine + log);
            AssertBlibsEqual(uninterruptedBlib, blib);
            Directory.Delete(summaryPath);
        }

        /// <summary>
        /// The model diagnostics report from a completed analysis without re-running it (the
        /// regression's modes 5, 7 and 11 on its library-decoy dataset). A rehydrated second pass
        /// re-emits the same report; <c>--task ModelDiagnostics</c> rewrites only the report; and
        /// with its products deleted the report is folded from the sidecars - the same report,
        /// with no analysis run - from every entry point that can produce it.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetDiagnosticsWithoutReanalysis()
        {
            string workDir = CreateDir(@"diagnostics");
            var args = LibDecoyDiagnosticsArgs();
            string RunDiagnostics(string taskName, int exitCode = Program.EXIT_CODE_SUCCESS)
            {
                var taskArgs = taskName == null ? args : args.Concat(new[] { OspreyCommandArgs.ARG_TASK.ArgumentText, taskName });
                return RunOspreyExpecting(InputArgs(DataInputs()).Concat(new[]
                {
                    OspreyCommandArgs.ARG_LIBRARY.ArgumentText, Path.Combine(_dataDir, LIBDECOY_FILE),
                    OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(workDir, BLIB_FILE),
                    OspreyCommandArgs.ARG_WORK_DIR.ArgumentText, workDir
                }).Concat(CommonArgs()).Concat(taskArgs).ToArray(), Verifier(false), exitCode);
            }

            RunDiagnostics(null);
            string blib = Path.Combine(workDir, BLIB_FILE);
            string pass1 = Path.Combine(workDir, OutputArtifact(ModelDiagnosticsReport.EXT_PASS1));
            string pass2 = Path.Combine(workDir, OutputArtifact(ModelDiagnosticsReport.EXT_PASS2));
            string report = Path.Combine(workDir, OutputArtifact(ModelDiagnosticsReport.EXT_HTML));
            string referenceDir = CreateDir(@"diagnostics-reference");
            foreach (string product in new[] { pass1, pass2, report, blib })
            {
                Assert.IsTrue(File.Exists(product), @"the analysis wrote no " + product);
                File.Copy(product, Path.Combine(referenceDir, Path.GetFileName(product)));
            }
            string ReferenceOf(string product) => Path.Combine(referenceDir, Path.GetFileName(product));
            AssertRunCutoffSeries(pass1, DataInputs().Count());

            // Mode 5: the rehydrated second pass re-emits the pass-2 product and the report,
            // unchanged. Deleted first: a product left in place would be adopted as current and
            // compared against itself.
            DeleteSecondPassOutputs(blib);
            DeleteDiagnosticsProducts(workDir, pass2, report);
            string log = RunDiagnostics(null);
            AssertNoRecompute(log);
            CollectionAssert.AreEqual(File.ReadAllBytes(ReferenceOf(pass2)), File.ReadAllBytes(pass2),
                @"the rehydrated second pass wrote a different pass-2 diagnostics product");

            // Mode 7: regenerating the report rewrites the report and nothing else.
            // Backdated first, or the rewrite can be invisible: NTFS stamps a write from the coarse
            // system tick (up to ~15.6 ms), the regeneration takes a few milliseconds, and the page
            // is byte-identical by design - so the previous write and this one could share a size
            // AND a timestamp, and the fingerprint would report that nothing changed.
            File.SetLastWriteTimeUtc(report, File.GetLastWriteTimeUtc(report).AddHours(-1));
            var before = FingerprintDir(workDir);
            log = RunDiagnostics(ModelDiagnosticsTask.TASK_NAME);
            var regenerated = ChangedFiles(before, workDir);
            CollectionAssert.AreEqual(new[] { Path.GetFileName(report) }, regenerated,
                @"regeneration changed something other than the report: " + string.Join(@", ", regenerated) +
                Environment.NewLine + log);
            CollectionAssert.AreEqual(File.ReadAllBytes(ReferenceOf(report)), File.ReadAllBytes(report),
                @"the regenerated report differs from the one the analysis wrote");

            // Mode 11: with both products deleted, asking for the report folds it from the
            // sidecars. Re-running the analysis would produce the right report too, which is
            // why the fold markers and the absence of analysis are what is asserted.
            string[] noAnalysis = NoAnalysisLines();
            string foldPass1 = PathLine(LogKey.ROUTE_MODEL_DIAGNOSTICS, @"fold-pass1");
            string foldPass2 = PathLine(LogKey.ROUTE_MODEL_DIAGNOSTICS, @"fold-pass2");
            DeleteDiagnosticsProducts(workDir, pass1, pass2);
            before = FingerprintDir(workDir);
            log = RunDiagnostics(ModelDiagnosticsTask.TASK_NAME);
            AssertLogShape(log, new[] { foldPass1, foldPass2, PathLine(LogKey.ROUTE_FIRST_PASS_FDR, @"survivor-loader-only") },
                noAnalysis);
            CollectionAssert.AreEqual(File.ReadAllBytes(ReferenceOf(pass2)), File.ReadAllBytes(pass2),
                @"the folded pass-2 product is not the same report");
            AssertSameFirstPassProduct(ReferenceOf(pass1), pass1);
            foreach (string changed in ChangedFiles(before, workDir))
            {
                Assert.IsTrue(changed == Path.GetFileName(pass1) || changed == Path.GetFileName(pass2) ||
                              changed == Path.GetFileName(report),
                    @"the pay-later fold touched an artifact other than the report: " + changed);
            }

            // Every other entry point. The whole pipeline with the products present runs nothing.
            log = RunDiagnostics(null);
            AssertLogShape(log, Array.Empty<string>(), noAnalysis);
            AssertTasks(log, ALL_TASKS, Array.Empty<string>());
            // The whole pipeline with them absent folds both.
            DeleteDiagnosticsProducts(workDir, pass1, pass2);
            log = RunDiagnostics(null);
            AssertLogShape(log, new[] { foldPass1, foldPass2 }, noAnalysis);
            AssertTasks(log, new[] { PerFileScoringTask.TASK_NAME, PerFileRescoreTask.TASK_NAME }, Array.Empty<string>());
            Assert.IsTrue(File.Exists(pass1) && File.Exists(pass2), @"the whole pipeline folded nothing");
            // --task FirstPassFDR folds pass 1.
            DeleteDiagnosticsProducts(workDir, pass1, pass2);
            log = RunDiagnostics(FirstPassFdrTask.TASK_NAME);
            AssertLogShape(log, new[] { foldPass1 }, noAnalysis);
            Assert.IsTrue(File.Exists(pass1), OspreyArgNames.TaskText(FirstPassFdrTask.TASK_NAME) + @" folded nothing");
            // --task SecondPassFDR with no pass-1 product refuses rather than half-producing.
            DeleteDiagnosticsProducts(workDir, pass1, pass2);
            log = RunDiagnostics(SecondPassFdrTask.TASK_NAME, Program.EXIT_CODE_FAILURE_TO_START);
            AssertLogShape(log, new[] { PathLine(LogKey.ROUTE_MODEL_DIAGNOSTICS, @"refused-no-pass1") }, noAnalysis);
            Assert.IsFalse(File.Exists(pass2), @"a pass-2 product exists after a refusal");
            // --task SecondPassFDR with only the pass-2 product missing folds it.
            File.Copy(ReferenceOf(pass1), pass1);
            log = RunDiagnostics(SecondPassFdrTask.TASK_NAME);
            AssertLogShape(log, new[] { foldPass2 }, noAnalysis);
            Assert.IsTrue(File.Exists(pass2), OspreyArgNames.TaskText(SecondPassFdrTask.TASK_NAME) + @" folded nothing");

            // --task SecondPassFDR owing the real second pass, on a node that was not shipped the
            // pass-1 product - the bed an orchestrator builds without the optional relay. The
            // second pass runs and only the report's pass-1 half is missing. It once died before
            // loading a run: FirstPassFDR, which this process does not run, was asked whether it
            // would "only fold its report", said yes, and sent the per-file scoring load down the
            // fold route, which refuses a reconciled-input node.
            DeleteSecondPassOutputs(blib);
            DeleteDiagnosticsProducts(workDir, pass1, pass2);
            log = RunDiagnostics(SecondPassFdrTask.TASK_NAME);
            AssertHasLine(log, PathLine(LogKey.ROUTE_SECOND_PASS_JOIN, @"per-run"));
            AssertBlibsEqual(ReferenceOf(blib), blib);
            Assert.IsFalse(File.Exists(pass1), OspreyArgNames.TaskText(SecondPassFdrTask.TASK_NAME) +
                @" wrote the pass-1 product, which only FirstPassFDR owns");
        }

        /// <summary>
        /// The per-run co-assignment boundary is a series in the diagnostics product, one value per
        /// input run, rather than a log line per run (issue #4672).
        /// </summary>
        private static void AssertRunCutoffSeries(string pass1Product, int nRuns)
        {
            var coAssignment = JObject.Parse(File.ReadAllText(pass1Product))[@"coAssignment"];
            Assert.IsNotNull(coAssignment, @"the pass-1 product has no peak co-assignment panel");
            var runNames = coAssignment[@"runNames"]?.ToObject<string[]>();
            var runCutoffs = coAssignment[@"runCutoffs"]?.ToObject<double[]>();
            Assert.IsNotNull(runNames, @"the co-assignment panel names no runs");
            Assert.IsNotNull(runCutoffs, @"the co-assignment panel has no per-run boundaries");
            Assert.AreEqual(nRuns, runNames.Length, @"one run name per input");
            Assert.AreEqual(nRuns, runCutoffs.Length, @"one boundary per run");
            // Not every run: each run's own first-pass model on this ~1,400-row library-decoy subset
            // passes no target at run q 1% in runs _20 and _21 (51 and 75 targets rank above
            // their first decoy, and the run q has a floor of 1 / that count), so only run _22
            // (128 at 1%) is sure to have a boundary. The pooled model gave all three one.
            Assert.IsTrue(runCutoffs.Any(c => !double.IsNaN(c)), @"no subset run accepts precursors, so none has a boundary");
        }

        /// <summary>
        /// The report paid for later: an analysis run WITHOUT --model-diagnostics stores enough to
        /// produce, with no analysis re-run, the same report an analysis run with the flag wrote
        /// (doc 00, P16). Both <c>--task ModelDiagnostics</c> and the original command line with the
        /// flag added must reproduce every view - calibration, model, feature histograms - not
        /// only the ones the second pass happens to keep.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetDiagnosticsAddedLater()
        {
            string referenceDir = CreateDir(@"diagnostics-with-flag");
            string workDir = CreateDir(@"diagnostics-added-later");
            var withFlag = LibDecoyDiagnosticsArgs();
            var withoutFlag = withFlag.Where(arg => arg != OspreyCommandArgs.ARG_MODEL_DIAGNOSTICS.ArgumentText).ToArray();
            Assert.AreEqual(withFlag.Length - 1, withoutFlag.Length);
            string RunIn(string dir, IEnumerable<string> args, string taskName = null)
            {
                var taskArgs = taskName == null ? args : args.Concat(new[] { OspreyCommandArgs.ARG_TASK.ArgumentText, taskName });
                return RunOspreyExpecting(InputArgs(DataInputs()).Concat(new[]
                {
                    OspreyCommandArgs.ARG_LIBRARY.ArgumentText, Path.Combine(_dataDir, LIBDECOY_FILE),
                    OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(dir, BLIB_FILE),
                    OspreyCommandArgs.ARG_WORK_DIR.ArgumentText, dir
                }).Concat(CommonArgs()).Concat(taskArgs).ToArray(), Verifier(false), Program.EXIT_CODE_SUCCESS);
            }
            string[] products =
            {
                OutputArtifact(ModelDiagnosticsReport.EXT_PASS1),
                OutputArtifact(ModelDiagnosticsReport.EXT_PASS2)
            };
            string pass1 = Path.Combine(workDir, products[0]);
            string pass2 = Path.Combine(workDir, products[1]);
            void AssertSameAsWithFlag(string entryPoint)
            {
                AssertSameFirstPassProduct(Path.Combine(referenceDir, products[0]), pass1);
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(referenceDir, products[1])), File.ReadAllBytes(pass2),
                    entryPoint + @" wrote a different pass-2 diagnostics product than the analysis run with the flag");
            }

            RunIn(referenceDir, withFlag);
            RunIn(workDir, withoutFlag);
            AssertBlibsEqual(Path.Combine(referenceDir, BLIB_FILE), Path.Combine(workDir, BLIB_FILE));
            // The diagnostics measure the spectra after every score is written, so no score moves:
            // both passes' per-run q-value sidecars are the same with the flag and without it.
            foreach (var pass in new[] { FdrScoresSidecar.Pass.FirstPass, FdrScoresSidecar.Pass.SecondPass })
                AssertFdrSidecarsEqual(referenceDir, workDir, pass, RUN_NAMES);
            foreach (string product in products)
                Assert.IsFalse(File.Exists(Path.Combine(workDir, product)), @"the analysis without the flag wrote " + product);
            Assert.AreEqual(0, Directory.GetFiles(workDir, @"*" + FragmentMassErrorWriter.EXT).Length,
                @"the analysis without the flag wrote fragment mass-error summaries");

            // --task ModelDiagnostics folds both products from what the analysis stored.
            string log = RunIn(workDir, withFlag, ModelDiagnosticsTask.TASK_NAME);
            AssertNoRecompute(log);
            AssertLogShape(log, Array.Empty<string>(), NoAnalysisLines());
            AssertSameAsWithFlag(OspreyArgNames.TaskText(ModelDiagnosticsTask.TASK_NAME));
            // The per-run fragment mass-error summaries, written from the runs' artifacts, are the
            // ones the analysis wrote while re-scoring with the flag given up front.
            AssertSameFragmentMassErrors(referenceDir, workDir);

            // The original command line with the flag added, products absent, folds them too.
            DeleteDiagnosticsProducts(workDir, pass1, pass2);
            log = RunIn(workDir, withFlag);
            AssertNoRecompute(log);
            AssertLogShape(log, Array.Empty<string>(), NoAnalysisLines());
            AssertSameAsWithFlag(@"the whole pipeline");

            // And run again with them present, it runs nothing and changes nothing.
            var before = FingerprintDir(workDir);
            log = RunIn(workDir, withFlag);
            AssertTasks(log, ALL_TASKS, Array.Empty<string>());
            CollectionAssert.AreEqual(Array.Empty<string>(), ChangedFiles(before, workDir),
                @"a complete analysis with its report present changed files" + Environment.NewLine + log);
        }

        /// <summary>
        /// Options that must not change the answer - the cross-implementation dumps, an input list
        /// instead of -i - against a plain straight-through run, and the alternative FDR methods
        /// and levels, which must at least complete and report precursors.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetOptionVariants()
        {
            string baseDir = CreateDir(@"sequential");
            // Explicitly one file at a time: OSPREY_MAX_PARALLEL_FILES is read at class load, so an
            // exported value would otherwise make this baseline parallel too. First-pass FDR takes
            // its lane count from threads and memory instead, so it is pinned to one lane as well.
            string baseLog = RunAnalysis(baseDir, DataInputs(), FdrLanes(1),
                OspreyCommandArgs.ARG_PARALLEL_FILES.ArgumentText, @"1");
            string baseBlib = Path.Combine(baseDir, BLIB_FILE);
            // The default writes no spectra cache: each input is read in full by a reader running
            // ahead of the lanes, scored from memory, and read again for the re-score.
            StringAssert.Contains(baseLog, @"Read ahead: peak");
            Assert.AreEqual(0, Directory.GetFiles(baseDir, @"*" + SPECTRA_CACHE_EXTENSION).Length,
                @"the default wrote a spectra cache");

            // --spectra-cache on writes each run's cache while scoring, re-scores from it without the
            // read-ahead reader, and gives the same answer.
            string cachedDir = CreateDir(@"spectra-cache-on");
            string cachedLog = RunAnalysis(cachedDir, DataInputs(), FdrLanes(1),
                OspreyCommandArgs.ARG_PARALLEL_FILES.ArgumentText, @"1",
                OspreyCommandArgs.ARG_SPECTRA_CACHE.ArgumentText, OspreyArgNames.VALUE_ON);
            StringAssert.DoesNotMatch(cachedLog, new Regex(@"Read ahead: peak"));
            Assert.AreEqual(RUN_NAMES.Length, Directory.GetFiles(cachedDir, @"*" + SPECTRA_CACHE_EXTENSION).Length,
                OspreyCommandArgs.ARG_SPECTRA_CACHE.ArgumentText + @" on did not write a spectra cache per run");
            AssertBlibsEqual(baseBlib, Path.Combine(cachedDir, BLIB_FILE));

            // Files scored and re-scored concurrently must give the sequential answer. The subset's
            // three runs reach the second-pass worker together, so a race there shows every time
            // (a shared FrozenModelScorer scratch buffer mixed the files' features). First-pass FDR
            // gets a lane per file whatever the machine, so its lanes are compared here too.
            string parallelDir = CreateDir(@"parallel-files");
            RunAnalysis(parallelDir, DataInputs(), FdrLanes(RUN_NAMES.Length),
                OspreyCommandArgs.ARG_PARALLEL_FILES.ArgumentText, RUN_NAMES.Length.ToString(CultureInfo.InvariantCulture));
            AssertBlibsEqual(baseBlib, Path.Combine(parallelDir, BLIB_FILE));
            // Planning computes its CWT candidates on the rescore's file lanes, so the parallel
            // runs must plan exactly what the sequential ones did.
            foreach (string run in RUN_NAMES)
                AssertSameReconciliationActions(baseDir, parallelDir, run);
            AssertCwtCandidatesComputed(baseDir, RUN_NAMES);

            // Each per-file stage resolves its own count: scoring and re-scoring on different lane
            // counts, over a shared --parallel-files they both override, still give the sequential
            // answer, and each stage's decision line names the flag that set it.
            string stagesDir = CreateDir(@"parallel-files-stages");
            int rescoringLanes = RUN_NAMES.Length - 1;
            string stagesLog = RunAnalysis(stagesDir, DataInputs(), FdrLanes(1),
                OspreyCommandArgs.ARG_PARALLEL_FILES.ArgumentText, @"1",
                OspreyCommandArgs.ARG_PARALLEL_FILES_SCORING.ArgumentText, RUN_NAMES.Length.ToString(CultureInfo.InvariantCulture),
                OspreyCommandArgs.ARG_PARALLEL_FILES_RESCORING.ArgumentText, rescoringLanes.ToString(CultureInfo.InvariantCulture));
            AssertBlibsEqual(baseBlib, Path.Combine(stagesDir, BLIB_FILE));
            StringAssert.Contains(stagesLog, ExplicitParallelismLine(RUN_NAMES.Length, OspreyArgNames.PARALLEL_FILES_SCORING));
            StringAssert.Contains(stagesLog, ExplicitParallelismLine(rescoringLanes, OspreyArgNames.PARALLEL_FILES_RESCORING));

            // --spectra-cache off given explicitly, with each window freed as it is scored, gives
            // the same answer and writes no cache - on one lane with no read-ahead (the default), on
            // one lane and on a lane per file reading a file ahead, and on one lane with a budget of a
            // file and a half, where the reader must wait part-way through a file for scoring to free
            // windows.
            foreach (var (lanes, ahead) in new[] { (1, 0.0), (1, 1.0), (RUN_NAMES.Length, 1.0), (1, 0.5) })
            {
                string noCacheDir = CreateDir(string.Format(CultureInfo.InvariantCulture, @"no-spectra-cache-{0}-{1}", lanes, ahead));
                double savedAhead = OspreyEnvironment.ReadAhead;
                OspreyEnvironment.ReadAhead = ahead;
                string noCacheLog;
                try
                {
                    noCacheLog = RunAnalysis(noCacheDir, DataInputs(), FdrLanes(1),
                        OspreyCommandArgs.ARG_PARALLEL_FILES.ArgumentText, lanes.ToString(CultureInfo.InvariantCulture),
                        OspreyCommandArgs.ARG_SPECTRA_CACHE.ArgumentText, OspreyArgNames.VALUE_OFF);
                }
                finally
                {
                    OspreyEnvironment.ReadAhead = savedAhead;
                }
                StringAssert.Contains(noCacheLog, @"Read ahead: peak");
                AssertBlibsEqual(baseBlib, Path.Combine(noCacheDir, BLIB_FILE));
                Assert.AreEqual(0, Directory.GetFiles(noCacheDir, @"*" + SPECTRA_CACHE_EXTENSION).Length,
                    OspreyCommandArgs.ARG_SPECTRA_CACHE.ArgumentText + @" off wrote a spectra cache");
            }

            // OSPREY_DIAGNOSTICS writes its dumps to the current directory.
            string diagnosticsDir = CreateDir(@"diagnostics");
            // It also sets every OSPREY_DUMP_* variable in the process environment, which would turn
            // the dumps on for every later command line in this test host, so restore them.
            var diagnosticsOn = new Dictionary<string, string>(Verifier(false))
            {
                [OspreyEnvironment.DIAGNOSTICS] = @"1"
            };
            string savedDirectory = Directory.GetCurrentDirectory();
            var savedVariables = SnapshotOspreyVariables();
            try
            {
                Directory.SetCurrentDirectory(diagnosticsDir);
                RunAnalysis(diagnosticsDir, DataInputs(), diagnosticsOn);
            }
            finally
            {
                Directory.SetCurrentDirectory(savedDirectory);
                RestoreOspreyVariables(savedVariables);
            }
            Assert.AreNotEqual(0, Directory.GetFiles(diagnosticsDir, @"cs_*").Length, @"no diagnostic dumps written");
            AssertBlibsEqual(baseBlib, Path.Combine(diagnosticsDir, BLIB_FILE));

            // --input-list, with a log file and every line decoration.
            string listDir = CreateDir(@"input-list");
            string inputList = Path.Combine(listDir, @"inputs.txt");
            File.WriteAllLines(inputList, new[] { @"# the three runs" }.Concat(DataInputs()));
            string logFile = Path.Combine(listDir, @"osprey.log");
            RunOsprey(new[]
            {
                OspreyCommandArgs.ARG_INPUT_LIST.ArgumentText, inputList,
                OspreyCommandArgs.ARG_LIBRARY.ArgumentText, Path.Combine(_dataDir, LIBRARY_FILE),
                OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(listDir, BLIB_FILE),
                OspreyCommandArgs.ARG_WORK_DIR.ArgumentText, listDir,
                OspreyCommandArgs.ARG_LOG_FILE.ArgumentText, logFile,
                OspreyCommandArgs.ARG_TIMESTAMP.ArgumentText, OspreyCommandArgs.ARG_MEMSTAMP.ArgumentText,
                OspreyCommandArgs.ARG_VERBOSE.ArgumentText
            }.Concat(CommonArgs()).ToArray(), Verifier(false));
            AssertHasRows(logFile);
            AssertBlibsEqual(baseBlib, Path.Combine(listDir, BLIB_FILE));

            foreach (var variant in new[]
                     {
                         new[] { OspreyCommandArgs.ARG_FDR_LEVEL.ArgumentText, @"peptide" },
                         new[] { OspreyCommandArgs.ARG_FDR_LEVEL.ArgumentText, @"protein" },
                         new[] { OspreyCommandArgs.ARG_SHARED_PEPTIDES.ArgumentText, @"razor" },
                         new[] { OspreyCommandArgs.ARG_SHARED_PEPTIDES.ArgumentText, @"unique" },
                         new[] { OspreyCommandArgs.ARG_NO_PREFILTER.ArgumentText }
                     })
            {
                string variantDir = CreateDir(string.Join(@"-", variant).TrimStart('-'));
                RunAnalysis(variantDir, DataInputs(), Verifier(false), variant);
                Assert.IsTrue(BlibComparer.CountRows(Path.Combine(variantDir, BLIB_FILE), @"RefSpectra") > 0,
                    string.Join(@" ", variant) + @" reported no precursors");
            }

            // The gradient-boosted trees in place of the linear SVM (OSPREY_FDR_MODEL=gbdt). The
            // variable is read once at class load, so an override cannot reach it; set the value it
            // parses to.
            string gbdtDir = CreateDir(@"fdr-model-gbdt");
            var savedFdrModel = OspreyEnvironment.FdrModel;
            try
            {
                OspreyEnvironment.FdrModel = FdrClassifier.Gbdt;
                RunAnalysis(gbdtDir, DataInputs(), Verifier(false));
            }
            finally
            {
                OspreyEnvironment.FdrModel = savedFdrModel;
            }
            Assert.IsTrue(BlibComparer.CountRows(Path.Combine(gbdtDir, BLIB_FILE), @"RefSpectra") > 0, @"gbdt reported no precursors");

            // The post-classifier protein bonus: each run's scores gain it in its first pass, and its
            // second pass adds the same bonus to the rows it re-scores. --protein-bonus alone turns it
            // on and reaches the output: level 8 is weight 0.04, and the library records both.
            string bonusDir = CreateDir(@"protein-boost-bonus");
            RunAnalysis(bonusDir, DataInputs(), Verifier(false),
                OspreyCommandArgs.ARG_PROTEIN_BONUS.ArgumentText, @"8");
            string bonusBlib = Path.Combine(bonusDir, BLIB_FILE);
            Assert.AreEqual(@"level=8;weight=0.04;set_q=0.05", BlibMetadata.Read(bonusBlib, OspreyBlibWriter.KEY_PROTEIN_BONUS));
            Assert.IsNull(BlibMetadata.Read(bonusBlib, OspreyBlibWriter.KEY_PROTEIN_BEST), @"the bonus is not the protein-best column");
            Assert.IsTrue(BlibComparer.CountRows(bonusBlib, @"RefSpectra") > 0, @"bonus reported no precursors");

            // The bonus is added after each run's model, so a bonus run over a finished run without
            // any protein boost keeps every run's model and scores: no run is scored or trained
            // again, and the library is the one the bonus run above reported.
            string bonusFromOffDir = CreateDir(@"protein-boost-bonus-from-off");
            RunAnalysis(bonusFromOffDir, DataInputs(), Verifier(false),
                OspreyCommandArgs.ARG_PROTEIN_BOOST.ArgumentText, ProteinBoost.off.ToString());
            string bonusFromOffLog = RunAnalysis(bonusFromOffDir, DataInputs(), Verifier(false),
                OspreyCommandArgs.ARG_PROTEIN_BONUS.ArgumentText, @"8");
            Assert.IsFalse(HasLine(bonusFromOffLog, PathLine(LogKey.ROUTE_SCORE_FILE, string.Empty)), bonusFromOffLog);
            StringAssert.DoesNotMatch(bonusFromOffLog, new Regex(@"training its first-pass model again"));
            Assert.AreEqual(RUN_NAMES.Length,
                Regex.Matches(bonusFromOffLog, @"adding the protein bonus to the scores of its model").Count, bonusFromOffLog);
            foreach (string run in RUN_NAMES)
            {
                foreach (string ext in new[] { ParquetScoreCache.EXT_SCORES, FirstPassModelIO.EXT_MODEL })
                {
                    CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(bonusDir, run + ext)),
                        File.ReadAllBytes(Path.Combine(bonusFromOffDir, run + ext)),
                        @"the bonus over a run without it wrote other bits: " + run + ext);
                }
            }
            AssertBlibsEqual(bonusBlib, Path.Combine(bonusFromOffDir, BLIB_FILE));

            // FDRBench input with one row per precursor and run.
            string benchDir = CreateDir(@"fdrbench-per-run");
            string bench = Path.Combine(benchDir, @"bench.tsv");
            RunAnalysis(benchDir, DataInputs(), Verifier(false), OspreyCommandArgs.ARG_FDRBENCH.ArgumentText, bench,
                OspreyCommandArgs.ARG_FDRBENCH_PER_RUN.ArgumentText);
            AssertHasRows(bench);

            // Calibration from a sample of the library, as on a full-size library: sampled
            // below the 178 detected precursors, so the ladder must widen the sample to fit.
            string sampledDir = CreateDir(@"calibration-sample");
            string sampledLog = RunAnalysis(sampledDir, DataInputs(), new Dictionary<string, string>
            {
                { @"OSPREY_PASS2_VERIFY_WORKER", string.Empty },
                { @"OSPREY_CAL_SAMPLE_SIZE", @"100" }
            });
            Assert.IsTrue(CalibrationMatchesScored(sampledLog) < CalibrationMatchesScored(baseLog),
                @"the calibration sample was not smaller than the whole library");
            Assert.IsTrue(BlibComparer.CountRows(Path.Combine(sampledDir, BLIB_FILE), @"RefSpectra") > 0,
                @"sampled calibration reported no precursors");

            // The spectra-cache task alone writes one cache per run and nothing downstream, even with
            // --spectra-cache off, since the cache is all it is for. Pinned to one lane, so the lane
            // comparison below always has a sequential baseline.
            string cacheDir = CreateDir(@"spectra-cache");
            RunAnalysis(cacheDir, DataInputs(), Verifier(false), OspreyCommandArgs.ARG_TASK.ArgumentText,
                SpectraCacheTask.TASK_NAME, OspreyCommandArgs.ARG_PARALLEL_FILES_CACHING.ArgumentText, @"1",
                OspreyCommandArgs.ARG_SPECTRA_CACHE.ArgumentText, OspreyArgNames.VALUE_OFF);
            Assert.AreEqual(RUN_NAMES.Length, Directory.GetFiles(cacheDir, @"*" + SPECTRA_CACHE_EXTENSION).Length);
            Assert.IsFalse(File.Exists(Path.Combine(cacheDir, BLIB_FILE)));
            // The task writes each cache exactly as the search above wrote it while scoring.
            foreach (string run in RUN_NAMES)
            {
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(cacheDir, run + SPECTRA_CACHE_EXTENSION)),
                    File.ReadAllBytes(Path.Combine(cachedDir, run + SPECTRA_CACHE_EXTENSION)),
                    @"the search's cache differs from the one the spectra-cache task wrote: " + run);
            }

            // With --parallel-files the runs cache on lanes at once, and every cache is
            // byte-identical to the one-lane result: a file's cache depends only on its input.
            string laneCacheDir = CreateDir(@"spectra-cache-lanes");
            string laneLog = RunAnalysis(laneCacheDir, DataInputs(), Verifier(false), OspreyCommandArgs.ARG_TASK.ArgumentText,
                SpectraCacheTask.TASK_NAME, OspreyCommandArgs.ARG_PARALLEL_FILES.ArgumentText,
                RUN_NAMES.Length.ToString(CultureInfo.InvariantCulture));
            StringAssert.Contains(laneLog, string.Format(OspreyTasksResources.SpectraCacheTask_Run_Caching__0__files___1__at_a_time_,
                RUN_NAMES.Length, RUN_NAMES.Length));
            foreach (string run in RUN_NAMES)
            {
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(cacheDir, run + SPECTRA_CACHE_EXTENSION)),
                    File.ReadAllBytes(Path.Combine(laneCacheDir, run + SPECTRA_CACHE_EXTENSION)),
                    @"a cache built on a lane differs from the one-lane cache: " + run);
            }
        }

        /// <summary>
        /// The Astral leg: high-resolution data (<c>TestData\AstralSubset.zip</c>, one 3 m/z
        /// window x 3 min of two runs), which runs the HRAM paths - MS1 isotope scoring, ppm
        /// tolerances - that unit-resolution data never reaches. Straight-through, then the same
        /// search with the two files scored concurrently, which must give the same library.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestAstralSubsetHram()
        {
            string dataDir = ExtractAstral();
            var inputs = ASTRAL_RUN_NAMES.Select(run => Path.Combine(dataDir, run + MZML_EXTENSION)).ToArray();

            string[] AstralArgs(string workDir, params string[] extraArgs)
            {
                return InputArgs(inputs).Concat(new[]
                {
                    OspreyCommandArgs.ARG_LIBRARY.ArgumentText, Path.Combine(dataDir, ASTRAL_LIBRARY_FILE),
                    OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(workDir, BLIB_FILE),
                    OspreyCommandArgs.ARG_WORK_DIR.ArgumentText, workDir,
                    OspreyCommandArgs.ARG_RESOLUTION.ArgumentText, @"hram",
                    OspreyCommandArgs.ARG_PROTEIN_FDR.ArgumentText, @"0.01",
                    OspreyCommandArgs.ARG_THREADS.ArgumentText, @"4",
                    OspreyCommandArgs.ARG_PERF_STATS.ArgumentText
                }).Concat(extraArgs).ToArray();
            }

            string straightDir = CreateDir(@"astral");
            string log = RunOsprey(AstralArgs(straightDir), Verifier(false));
            AssertTasks(log, Array.Empty<string>(), ALL_TASKS);
            string blib = Path.Combine(straightDir, BLIB_FILE);
            int precursors = BlibComparer.CountRows(blib, @"RefSpectra");
            Assert.IsTrue(precursors >= MIN_ASTRAL_PRECURSORS, string.Format(@"{0} precursors reported", precursors));
            AssertRetentionTimeRows(blib, precursors, ASTRAL_RUN_NAMES.Length);
            AssertRecoversFullRun(Path.Combine(dataDir, MANIFEST_FILE), blib, MIN_ASTRAL_RECOVERED_FRACTION);
            VerifyExtractionParameters(inputs, straightDir, true);

            string parallelDir = CreateDir(@"astral-parallel");
            RunOsprey(AstralArgs(parallelDir, OspreyCommandArgs.ARG_PARALLEL_FILES.ArgumentText,
                ASTRAL_RUN_NAMES.Length.ToString(CultureInfo.InvariantCulture)), Verifier(false));
            AssertBlibsEqual(blib, Path.Combine(parallelDir, BLIB_FILE));
            AssertCwtCandidatesComputed(straightDir, ASTRAL_RUN_NAMES);
        }

        /// <summary>
        /// Libraries whose fragment type columns are missing or wrong. Osprey types every peak
        /// from m/z, a .tsv's as a .blib's, and the columns are a report against that typing, so
        /// a library with no fragment number column and one that labels real b and y peaks as
        /// a ions both search at full depth, with every decoy built from its own typed
        /// fragments. A fragment number the library HAS but states as 0 is not "missing": the
        /// loader refuses the library, naming the lines.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetUnusableDecoys()
        {
            // No fragment number column: every stated type is an ion without a number, outside
            // the model and reported as such, and the search runs on the typing alone.
            string noNumbers = WriteLibraryWithoutColumn(@"no-fragment-numbers.tsv", @"FragmentNumber");
            string noNumbersDir = CreateDir(@"no-fragment-numbers");
            string noNumbersLog = RunOsprey(InputArgs(DataInputs()).Concat(new[]
            {
                OspreyCommandArgs.ARG_LIBRARY.ArgumentText, noNumbers,
                OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(noNumbersDir, BLIB_FILE),
                OspreyCommandArgs.ARG_WORK_DIR.ArgumentText, noNumbersDir
            }).Concat(CommonArgs()).ToArray(), Verifier(false));
            Assert.AreEqual(0, SplitLines(noNumbersLog).Count(CommandStatusWriter.IsErrorLine), noNumbersLog);
            int noNumbersPeaks = CountLibraryPeaks(noNumbers, _ => true);
            StringAssert.Contains(noNumbersLog, string.Format(
                OspreyIOResources.FragmentTypeCheck_Summary_Fragment_types_in__0___Osprey_s_computed_types_agree_with__1_N0__of__2_N0__peaks,
                Path.GetFileName(noNumbers), 0, 0, 0, noNumbersPeaks, 0));
            int noNumbersPrecursors = BlibComparer.CountRows(Path.Combine(noNumbersDir, BLIB_FILE), @"RefSpectra");
            Assert.IsTrue(noNumbersPrecursors > 0, string.Format(@"{0} precursors reported", noNumbersPrecursors));

            // Two precursors whose fragment numbers read 0: the library is invalid, and the load
            // refuses it with every one of their lines counted.
            var strayPeptides = new HashSet<string>(File.ReadLines(Path.Combine(_dataDir, LIBRARY_FILE))
                .Skip(1).Select(line => line.Split('\t')[0]).Distinct().Take(2));
            string zeroNumbers = WriteLibraryWithCell(@"zero-fragment-numbers.tsv", strayPeptides.Contains,
                @"FragmentNumber", @"0");
            int strayLines = File.ReadLines(Path.Combine(_dataDir, LIBRARY_FILE))
                .Skip(1).Count(line => strayPeptides.Contains(line.Split('\t')[0]));
            string output = RunExpectingRefusal(@"zero-fragment-numbers", zeroNumbers);
            StringAssert.Contains(output, string.Format(
                OspreyIOResources.DiannTsvLoader_ToException__0__library_lines_have_errors__Fix_the_library_and_load_it_again_, strayLines));

            // Two precursors whose real b and y peaks are labeled a ions: reported as stated types
            // outside the model, and typed from m/z regardless, so the search is the same search.
            string strays = WriteLibraryWithCell(@"two-stray.tsv", strayPeptides.Contains, @"FragmentType", @"a");
            string strayDir = CreateDir(@"two-stray");
            string log = RunOsprey(InputArgs(DataInputs()).Concat(new[]
            {
                OspreyCommandArgs.ARG_LIBRARY.ArgumentText, strays,
                OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(strayDir, BLIB_FILE),
                OspreyCommandArgs.ARG_WORK_DIR.ArgumentText, strayDir
            }).Concat(CommonArgs()).ToArray(), Verifier(false));
            // Every stray peak is reported outside the model, every other peak is typed as the library
            // states it or as the other ion of an isobaric pair, and none is an ion Osprey disagrees with.
            int strayPeaks = CountLibraryPeaks(strays, strayPeptides.Contains);
            int otherPeaks = CountLibraryPeaks(strays, peptide => !strayPeptides.Contains(peptide));
            var strayCheck = new DiannTsvLoader(FragmentToleranceConfig.UnitResolution(0.5));
            strayCheck.Load(strays);
            Assert.AreEqual(strayPeaks, strayCheck.TypeCheck.Outside);
            Assert.AreEqual(otherPeaks, strayCheck.TypeCheck.StatedPrimary);
            Assert.AreEqual(0, strayCheck.TypeCheck.Differ);
            StringAssert.Contains(log, strayCheck.TypeCheck.Summary(Path.GetFileName(strays)));
            Assert.IsFalse(log.Contains(OspreyTasksResources.PerFileScoringTask_CheckDecoysUsable_Decoys_with_no_fragment_distinct_from_their_target___0__of__1____2____generated_.Split('{')[0]), log);
            Assert.AreEqual(noNumbersPrecursors, BlibComparer.CountRows(Path.Combine(strayDir, BLIB_FILE), @"RefSpectra"));
        }

        /// <summary>
        /// A search that detects nothing fails with one Error: line naming the threshold nothing
        /// passed, and writes no .blib, whichever pass comes up empty. A conservative q-value is
        /// never 0, so a threshold of 0 passes nothing.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetNothingPasses()
        {
            string library = Path.Combine(_dataDir, LIBRARY_FILE);

            // Nothing passes the first pass: the run stops at the compaction gate, before the
            // second pass spends any time.
            string firstPassDir = CreateDir(@"nothing-first-pass");
            string firstPassLog = RunOspreyExpecting(SearchArgs(firstPassDir, library,
                    OspreyCommandArgs.ARG_RUN_FDR.ArgumentText, @"0",
                    OspreyCommandArgs.ARG_EXPERIMENT_FDR.ArgumentText, @"0",
                    OspreyCommandArgs.ARG_RECONCILIATION_COMPACTION_FDR.ArgumentText, @"0",
                    OspreyCommandArgs.ARG_PROTEIN_FDR.ArgumentText, @"0"),
                Verifier(false), Program.EXIT_CODE_FAILURE_TO_START);
            StringAssert.Contains(firstPassLog, string.Format(
                OspreyTasksResources.FirstPassFdrTask_CompactFromSidecars_No_precursor_passed_the_first_pass_against__0___none_has_a_run_level_peptide_q_value_at_or_below__1_,
                library, 0.0, OspreyCommandArgs.ARG_RECONCILIATION_COMPACTION_FDR.ArgumentText,
                0.0, OspreyCommandArgs.ARG_PROTEIN_FDR.ArgumentText));
            Assert.IsFalse(firstPassLog.Contains(TaskLine(PerFileRescoreTask.TASK_NAME, @"starting")), firstPassLog);
            Assert.IsFalse(File.Exists(Path.Combine(firstPassDir, BLIB_FILE)));

            // The first pass keeps its candidates and nothing passes the reported set. An earlier
            // run's .blib at the output name is removed, so nothing reads it as this run's.
            string secondPassDir = CreateDir(@"nothing-second-pass");
            File.WriteAllText(Path.Combine(secondPassDir, BLIB_FILE), string.Empty);
            string secondPassLog = RunOspreyExpecting(SearchArgs(secondPassDir, library,
                    OspreyCommandArgs.ARG_EXPERIMENT_FDR.ArgumentText, @"0"),
                Verifier(false), Program.EXIT_CODE_FAILURE_TO_START);
            StringAssert.Contains(secondPassLog, string.Format(
                OspreyTasksResources.SecondPassFdrTask_WriteBlibOutput_No_precursor_passed_the_second_pass_against__0___none_has_an_experiment_level_q_value_at_or_below__1_,
                library, 0.0, OspreyCommandArgs.ARG_EXPERIMENT_FDR.ArgumentText, LibrarySource.EXT_BLIB));
            Assert.IsFalse(File.Exists(Path.Combine(secondPassDir, BLIB_FILE)));
        }

        /// <summary>A search of every subset run against <paramref name="library"/>, writing into
        /// <paramref name="workDir"/>, with <paramref name="extraArgs"/> after the common ones.</summary>
        private string[] SearchArgs(string workDir, string library, params string[] extraArgs)
        {
            return InputArgs(DataInputs()).Concat(new[]
            {
                OspreyCommandArgs.ARG_LIBRARY.ArgumentText, library,
                OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(workDir, BLIB_FILE),
                OspreyCommandArgs.ARG_WORK_DIR.ArgumentText, workDir
            }).Concat(CommonArgs()).Concat(extraArgs).ToArray();
        }

        /// <summary>
        /// Every reported precursor has a RetentionTimes row for at least one run and at most
        /// one per run. Not one per run: a precursor passes the experiment on its best runs,
        /// and a run with no acceptable peak writes no observation (the Stellar golden has
        /// 93,758 rows for 31,253 precursors over 3 runs, one short of three each).
        /// </summary>
        private static void AssertRetentionTimeRows(string blib, int precursors, int runs)
        {
            int rows = BlibComparer.CountRows(blib, @"RetentionTimes");
            Assert.IsTrue(rows >= precursors && rows <= precursors * runs,
                string.Format(@"{0} RetentionTimes rows for {1} precursors over {2} runs", rows, precursors, runs));
        }

        /// <summary>
        /// Search the subset with <paramref name="library"/>, which must be refused before any work:
        /// the exit code for a failure to start, exactly one error line, no exception type, and no
        /// line saying the exit code had to be reconciled with the log.
        /// </summary>
        private string RunExpectingRefusal(string dirName, string library)
        {
            string workDir = CreateDir(dirName);
            var args = InputArgs(DataInputs().Take(1)).Concat(new[]
            {
                OspreyCommandArgs.ARG_LIBRARY.ArgumentText, library,
                OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(workDir, BLIB_FILE),
                OspreyCommandArgs.ARG_WORK_DIR.ArgumentText, workDir
            }).Concat(CommonArgs()).ToArray();
            string output;
            int exitCode;
            using (EnvVar.OverrideVariables(Verifier(false)))
            {
                exitCode = InProcessOsprey.Run(args, out output);
            }
            Assert.AreEqual(Program.EXIT_CODE_FAILURE_TO_START, exitCode, output);
            Assert.AreEqual(1, SplitLines(output).Count(CommandStatusWriter.IsErrorLine), output);
            Assert.IsFalse(output.Contains(typeof(Exception).Namespace + @"."), output);
            Assert.IsFalse(HasLine(output, PathLine(LogKey.ROUTE_EXIT_RECONCILED, string.Empty)), output);
            return output;
        }

        /// <summary>
        /// The distinct precursors (modified peptide, charge) in a DIA-NN style .tsv library.
        /// </summary>
        private static int CountLibraryPrecursors(string library)
        {
            var lines = File.ReadLines(library).ToList();
            int charge = Array.IndexOf(lines[0].Split('\t'), @"PrecursorCharge");
            return lines.Skip(1).Select(line => line.Split('\t'))
                .Select(fields => fields[0] + @"|" + fields[charge]).Distinct().Count();
        }

        /// <summary>
        /// A copy of the subset library with column <paramref name="columnName"/> set to
        /// <paramref name="value"/> on every row of the precursors <paramref name="select"/>
        /// selects by modified peptide.
        /// </summary>
        private string WriteLibraryWithCell(string fileName, Func<string, bool> select, string columnName, string value)
        {
            return WriteLibraryCopy(fileName, columnName, (fields, column) =>
            {
                if (!select(fields[0]))
                    return fields;
                fields[column] = value;
                return fields;
            });
        }

        /// <summary>
        /// The peaks of the precursors <paramref name="peptideFilter"/> admits in a .tsv library
        /// as the loader counts them: one per (modified peptide, charge, m/z), since rows at one
        /// m/z of one precursor load as one peak.
        /// </summary>
        private static int CountLibraryPeaks(string path, Func<string, bool> peptideFilter)
        {
            var lines = File.ReadAllLines(path);
            var header = lines[0].Split('\t');
            int peptide = Array.IndexOf(header, @"ModifiedPeptide");
            int charge = Array.IndexOf(header, @"PrecursorCharge");
            int mz = Array.IndexOf(header, @"FragmentMz");
            Assert.IsTrue(peptide >= 0 && charge >= 0 && mz >= 0, lines[0]);
            return lines.Skip(1).Select(line => line.Split('\t'))
                .Where(fields => peptideFilter(fields[peptide]))
                .Select(fields => (fields[peptide], fields[charge], fields[mz]))
                .Distinct().Count();
        }

        /// <summary>A copy of the subset library without column <paramref name="columnName"/>.</summary>
        private string WriteLibraryWithoutColumn(string fileName, string columnName)
        {
            return WriteLibraryCopy(fileName, columnName,
                (fields, column) => fields.Where((_, i) => i != column).ToArray(), true);
        }

        /// <summary>
        /// A copy of the subset library with each data row passed through
        /// <paramref name="rewrite"/> (given the index of <paramref name="columnName"/>), and the
        /// header too when <paramref name="rewriteHeader"/>.
        /// </summary>
        private string WriteLibraryCopy(string fileName, string columnName,
            Func<string[], int, string[]> rewrite, bool rewriteHeader = false)
        {
            var lines = File.ReadAllLines(Path.Combine(_dataDir, LIBRARY_FILE));
            int column = Array.IndexOf(lines[0].Split('\t'), columnName);
            Assert.AreNotEqual(-1, column);
            for (int i = rewriteHeader ? 0 : 1; i < lines.Length; i++)
                lines[i] = string.Join('\t', rewrite(lines[i].Split('\t'), column));
            string path = Path.Combine(_testDir, fileName);
            File.WriteAllLines(path, lines);
            return path;
        }

        /// <summary>
        /// The calibration matches scored in the first run's first calibration pass, from the
        /// [COUNT] line --perf-stats writes.
        /// </summary>
        private static int CalibrationMatchesScored(string log)
        {
            var match = Regex.Match(log, @"Calibration pass 1 matches scored \[[^\]]*\]: (\d+)");
            Assert.IsTrue(match.Success, @"no calibration match count in the log");
            return int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The decision line a per-file stage logs when <paramref name="argName"/> set its count to
        /// <paramref name="lanes"/> over the subset's runs.
        /// </summary>
        private static string ExplicitParallelismLine(int lanes, string argName)
        {
            return string.Format(
                OspreyCoreResources.FileParallelismResolver_Resolve_File_parallelism___0___explicit___parallel_files___1__files_,
                lanes, RUN_NAMES.Length, OspreyArgNames.Text(argName));
        }

        /// <summary>
        /// Every OSPREY_* variable in the process environment, to restore after a command line that
        /// sets some.
        /// </summary>
        private static Dictionary<string, string> SnapshotOspreyVariables()
        {
            return Environment.GetEnvironmentVariables().Keys.Cast<string>()
                .Where(name => name.StartsWith(@"OSPREY_", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(name => name, Environment.GetEnvironmentVariable);
        }

        private static void RestoreOspreyVariables(Dictionary<string, string> saved)
        {
            foreach (string name in SnapshotOspreyVariables().Keys.Where(name => !saved.ContainsKey(name)))
                Environment.SetEnvironmentVariable(name, null);
            foreach (var pair in saved)
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
        }

        /// <summary>
        /// The BLIB libraries Osprey writes, searched as libraries. <c>--export-library</c> writes the
        /// subset library as a .blib with no <c>RefSpectraPeakAnnotations</c> rows, as BiblioSpec
        /// writes one; Osprey types every peak from m/z, so searching it builds real decoys and
        /// reports what the .tsv search does. The output .blib of that search searches back with
        /// decoys of its own.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetBlibLibrary()
        {
            string tsvDir = CreateDir(@"tsv-library");
            RunAnalysis(tsvDir, DataInputs(), Verifier(false));
            string tsvOutput = Path.Combine(tsvDir, BLIB_FILE);
            // Peaks stored in m/z order, as BiblioSpec stores them, whatever the library order.
            foreach (var spectrum in new BlibLoader(FragmentToleranceConfig.UnitResolution(0.5)).Load(tsvOutput))
            {
                for (int i = 1; i < spectrum.Fragments.Count; i++)
                    Assert.IsTrue(spectrum.Fragments[i - 1].Mz <= spectrum.Fragments[i].Mz, spectrum.ModifiedSequence);
            }

            string library = Path.Combine(_dataDir, LIBRARY_FILE);
            string exported = Path.Combine(_testDir, @"subset-library.blib");
            // A reused search command line: the export reads only the library, so an input that
            // has moved does not refuse it.
            string log = RunOsprey(new[]
            {
                OspreyCommandArgs.ARG_LIBRARY.ArgumentText, library,
                OspreyCommandArgs.ARG_EXPORT_LIBRARY.ArgumentText, exported,
                OspreyCommandArgs.ARG_INPUT.ShortArgumentText, Path.Combine(_testDir, @"moved.mzML")
            }, Verifier(false));
            int libraryPrecursors = CountLibraryPrecursors(library);
            StringAssert.Contains(log, CountText.Format(libraryPrecursors,
                OspreyResources.Program_RunExportLibrary_Saved_1_library_precursor_to__1_,
                OspreyResources.Program_RunExportLibrary_Saved__0_N0__library_precursors_to__1_,
                exported));
            Assert.AreEqual(libraryPrecursors, BlibComparer.CountRows(exported, @"RefSpectra"));
            Assert.AreEqual(0, BlibComparer.CountWhere(exported, @"RefSpectraPeakAnnotations", @"1"));
            AssertExportOverLibraryRefused(library);

            // Osprey's own typing explains every type the subset library states: each is the ion
            // Osprey chooses for the peak, or one of an isobaric pair within the tolerance that the
            // library chose (YDSIDSYLSK's b8^2 where the lower-charge preference gives b4), never
            // an ion Osprey does not agree could have produced the peak.
            var tsvLoader = new DiannTsvLoader(FragmentToleranceConfig.UnitResolution(0.5));
            tsvLoader.Load(library);
            Assert.AreEqual(0, tsvLoader.TypeCheck.Differ, string.Join(Environment.NewLine, tsvLoader.TypeCheck.Examples));

            // So searching the .blib, which states no types, reports what the .tsv search does.
            string blibDir = CreateDir(@"blib-library");
            RunAnalysis(blibDir, DataInputs(), exported, Verifier(false));
            AssertSameSearch(tsvOutput, Path.Combine(blibDir, BLIB_FILE));

            string backDir = CreateDir(@"output-blib-library");
            RunAnalysis(backDir, DataInputs(), tsvOutput, Verifier(false));
            int tsvPrecursors = BlibComparer.CountRows(tsvOutput, @"RefSpectra");
            int backPrecursors = BlibComparer.CountRows(Path.Combine(backDir, BLIB_FILE), @"RefSpectra");
            Assert.IsTrue(backPrecursors >= MIN_BLIB_LIBRARY_FRACTION * tsvPrecursors,
                string.Format(@"{0} precursors from the output .blib, {1} in it", backPrecursors, tsvPrecursors));
        }

        /// <summary>
        /// An export onto the library it reads is refused before anything is written, and the
        /// library is left as it was.
        /// </summary>
        private static void AssertExportOverLibraryRefused(string library)
        {
            byte[] before = HashFile(library);
            string output;
            int exitCode;
            using (EnvVar.OverrideVariables(Verifier(false)))
            {
                exitCode = InProcessOsprey.Run(new[]
                {
                    OspreyCommandArgs.ARG_LIBRARY.ArgumentText, library,
                    OspreyCommandArgs.ARG_EXPORT_LIBRARY.ArgumentText, library
                }, out output);
            }
            Assert.AreEqual(Program.EXIT_CODE_FAILURE_TO_START, exitCode, output);
            StringAssert.Contains(output, string.Format(OspreyResources.Program_ValidateArgs_The__0__path_is_the_library_it_reads___1_,
                OspreyCommandArgs.ARG_EXPORT_LIBRARY.ArgumentText, library));
            CollectionAssert.AreEqual(before, HashFile(library));
        }

        /// <summary>
        /// Two searches of one library in different formats report the same thing: every table,
        /// peaks included, agrees at <see cref="TOLERANCE"/> but the library each names as its
        /// source.
        /// </summary>
        private static void AssertSameSearch(string expectedBlib, string actualBlib)
        {
            var differences = BlibComparer.Compare(expectedBlib, actualBlib, TOLERANCE, @"SpectrumSourceFiles");
            Assert.AreEqual(0, differences.Count, string.Join(Environment.NewLine, differences.Take(20)));
        }

        /// <summary>
        /// No re-scored peak has a zero apex under a peak with area. A first-pass apex is the
        /// reference XIC's maximum within the peak, so a zero apex there means a zero area; a
        /// re-scored peak whose apex stayed at the consensus scan could read 0 at that scan while
        /// the rest of the peak had signal - a row the model never trains on, which a model that
        /// weights peak_apex scores far out of range (before the fix, run _20 of the subset re-scored
        /// YQFSLSSTEK and a decoy that way). Read from the second-pass features parquets, which only a
        /// run with <c>--keep-scores-parquet</c> writes (TestSubsetFeatureSets).
        /// </summary>
        private void AssertNoZeroApexUnderArea(string workDir)
        {
            int apex = Array.IndexOf(ParquetScoreCache.PIN_FEATURE_NAMES, @"peak_apex");
            int area = Array.IndexOf(ParquetScoreCache.PIN_FEATURE_NAMES, @"peak_area");
            foreach (string input in DataInputs())
            {
                string reconciledName = Path.GetFileName(ParquetScoreCache.GetReconciledFeaturesPath(input));
                Assert.IsNotNull(reconciledName);
                string reconciled = Path.Combine(workDir, reconciledName);
                Assert.IsTrue(File.Exists(reconciled), reconciled);
                var rows = ParquetScoreCache.LoadFullFdrEntries(reconciled, UnitFeatures);
                var zeroApex = rows.Where(e => e.Features[apex] == 0 && e.Features[area] > 0)
                    .Select(e => string.Format(@"{0}{1} (entry {2})", e.ModifiedSequence, e.IsDecoy ? @" decoy" : string.Empty, e.EntryId))
                    .ToList();
                Assert.AreEqual(0, zeroApex.Count, Path.GetFileName(reconciled) + @": " + string.Join(@", ", zeroApex));
            }
        }

        private void ValidateStraightThrough(string workDir, string log)
        {
            AssertTasks(log, Array.Empty<string>(), ALL_TASKS);
            AssertHasLine(log, PathLine(LogKey.ROUTE_SECOND_PASS_JOIN, @"per-run"));
            // The transfer is the default second pass at every resolution.
            AssertHasLine(log, PathLine(LogKey.ROUTE_PASS2_QVALUE, OspreyEnvironment.PASS2_QVALUE_TRANSFER));
            // The library-fragment release ran at both of its points (issue #4532).
            foreach (string scope in new[] { LogKey.SCOPE_RESCORE_GAP_FILL, LogKey.SCOPE_RETAINED_SUMMARY })
            {
                Assert.IsTrue(log.Contains(LogKey.COUNT_LIBRARY_FRAGMENTS_RELEASED + @": ") &&
                              log.Contains(@"scope=" + scope), @"no library-fragment release for " + scope);
            }
            // Every run wrote its second-pass answer into its reconciled stub, and no separate
            // second-pass FDR sidecar.
            Assert.AreEqual(RUN_NAMES.Length, Directory.GetFiles(workDir, @"*" + ParquetScoreCache.EXT_SCORES_RECONCILED)
                .Count(ParquetScoreCache.HasScores));
            Assert.AreEqual(0, Directory.GetFiles(workDir, @"*." + FdrScoresSidecar.LABEL_SECOND_PASS + FdrScoresSidecar.EXT).Length);

            string blib = Path.Combine(workDir, BLIB_FILE);
            int precursors = BlibComparer.CountRows(blib, @"RefSpectra");
            Assert.IsTrue(precursors >= MIN_PRECURSORS, string.Format(@"{0} precursors reported", precursors));
            Assert.AreEqual(RUN_NAMES.Length, BlibComparer.CountRows(blib, @"SpectrumSourceFiles"));
            AssertRetentionTimeRows(blib, precursors, RUN_NAMES.Length);
            Assert.IsTrue(BlibComparer.CountRows(blib, @"Proteins") > 0);
            // The library carries how it was made: the run's command line and its version.
            StringAssert.StartsWith(BlibMetadata.Read(blib, OspreyBlibWriter.KEY_COMMAND), @"Osprey ");
            Assert.AreEqual(OspreyVersion.Current, BlibMetadata.Read(blib, OspreyBlibWriter.KEY_VERSION));
            // The experiment-level q-values: one per spectrum and one per protein group, and a
            // peptide's value is the same on every charge state.
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"RefSpectra", @"PrecursorQValue IS NULL"));
            // The precursor q-value is the one in score.
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"RefSpectra", @"PrecursorQValue <> score"));
            // The precursor PEP is a probability, and the reported precursors are not all at the
            // default of 1.0 a PEP that never reached the entry would leave.
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"RefSpectra", @"PrecursorPep IS NULL"));
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"RefSpectra", @"PrecursorPep < 0 OR PrecursorPep > 1"));
            Assert.IsTrue(BlibComparer.CountWhere(blib, @"RefSpectra", @"PrecursorPep < 1") > 0);
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"RefSpectra", @"PeptideQValue IS NULL"));
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"RefSpectra", @"peptideModSeq IN (" +
                @"SELECT peptideModSeq FROM RefSpectra GROUP BY peptideModSeq HAVING COUNT(DISTINCT PeptideQValue) > 1)"));
            // The peptide and protein-group PEPs: probabilities, one per peptide and per group, and
            // not all at the 1.0 a PEP that never reached the row would leave.
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"RefSpectra", @"PeptidePep IS NULL"));
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"RefSpectra", @"PeptidePep < 0 OR PeptidePep > 1"));
            Assert.IsTrue(BlibComparer.CountWhere(blib, @"RefSpectra", @"PeptidePep < 1") > 0);
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"RefSpectra", @"peptideModSeq IN (" +
                @"SELECT peptideModSeq FROM RefSpectra GROUP BY peptideModSeq HAVING COUNT(DISTINCT PeptidePep) > 1)"));
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"Proteins", @"QValue IS NULL"));
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"Proteins", @"Pep IS NULL"));
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"Proteins", @"Pep < 0 OR Pep > 1"));
            // That a group PEP reaches the library is checked on the library-decoy subset: here every one
            // of the subset's protein units is won by its target, and with no decoy winner the PEP
            // fit is 1.0 everywhere.
            // Every protein group row is linked to a spectrum.
            Assert.AreEqual(0, BlibComparer.CountWhere(blib, @"Proteins",
                @"id NOT IN (SELECT ProteinID FROM RefSpectraProteins)"));

            AssertRecoversFullRun(Path.Combine(_dataDir, MANIFEST_FILE), blib, MIN_RECOVERED_FRACTION);
            AssertNoReplicatedPerRunOutputs(workDir, RUN_NAMES);
        }

        /// <summary>
        /// No <c>&lt;stem&gt;.&lt;ext&gt;</c> output holds the same bytes for every run. Content
        /// that is the same for every run is experiment-wide, and belongs in one
        /// <c>&lt;blib-stem&gt;.&lt;ext&gt;</c> file an orchestrator ships to every node - not in
        /// a copy per run, which on an 82-run cohort was 82 copies of the first-pass model and
        /// 790 MB of another analysis-wide file. This sees whole files only; a replicated payload
        /// inside an otherwise per-run file needs a reviewer.
        /// </summary>
        private static void AssertNoReplicatedPerRunOutputs(string workDir, IReadOnlyList<string> runs)
        {
            Assert.IsTrue(runs.Count >= 2, @"replication is only visible across two or more runs");
            var hashesBySuffix = new Dictionary<string, List<string>>();
            foreach (string path in Directory.GetFiles(workDir))
            {
                string name = Path.GetFileName(path);
                string run = runs.FirstOrDefault(r => name.StartsWith(r + @".", StringComparison.Ordinal));
                if (run == null)
                    continue;
                string suffix = name.Substring(run.Length);
                if (!hashesBySuffix.TryGetValue(suffix, out var hashes))
                    hashesBySuffix.Add(suffix, hashes = new List<string>());
                hashes.Add(Convert.ToBase64String(HashFile(path)));
            }
            Assert.IsTrue(hashesBySuffix.Count > 0, @"no per-run outputs found in " + workDir);
            var replicated = hashesBySuffix
                .Where(kvp => kvp.Value.Count == runs.Count && kvp.Value.Distinct().Count() == 1)
                .Select(kvp => @"<stem>" + kvp.Key)
                .ToList();
            Assert.AreEqual(0, replicated.Count,
                @"identical in every run, so experiment-wide and owed a <blib-stem> name: " + string.Join(@", ", replicated));
        }

        /// <summary>
        /// The reported precursors are mostly the ones the full 3-file regression run detected in
        /// this rectangle, and few of the ones it did not.
        /// </summary>
        private static void AssertRecoversFullRun(string manifestPath, string blib, double minRecoveredFraction)
        {
            var manifest = ReadManifest(manifestPath);
            var reported = new HashSet<string>(ReadPrecursorKeys(blib));
            int detected = manifest.Count(p => p.Value);
            int recovered = manifest.Count(p => p.Value && reported.Contains(p.Key));
            int newlyDetected = manifest.Count(p => !p.Value && reported.Contains(p.Key));
            Assert.IsTrue(recovered >= minRecoveredFraction * detected,
                string.Format(@"recovered {0} of {1} full-run detections", recovered, detected));
            Assert.IsTrue(newlyDetected <= MAX_NEWLY_DETECTED_FRACTION * (manifest.Count - detected),
                string.Format(@"{0} precursors the full run did not detect were reported", newlyDetected));
            Assert.AreEqual(0, reported.Count(key => !manifest.ContainsKey(key)),
                @"a reported precursor is not in the library");
        }

        /// <summary>
        /// Run <paramref name="data"/> straight through, then as the four-task chain, and assert
        /// the chain reproduced the straight run's library and FDR sidecars.
        /// </summary>
        /// <param name="data">The subset and pass-2 mode.</param>
        /// <param name="dirPrefix">Prefixes every directory, so two chains in one test do not
        /// share any.</param>
        /// <param name="logs">When given, receives the straight run's log under
        /// <c>straight</c> and each task's last log under its task name.</param>
        private void AssertHpcChainMatchesStraight(Subset data, string dirPrefix = @"",
            IDictionary<string, string> logs = null)
        {
            logs ??= new Dictionary<string, string>();
            // The straight run verifies the second pass's worker answers and the chain folds them
            // unverified, so the two legs cover different second-pass paths. The verifier re-scores
            // each run's moved rows from the features --keep-scores-parquet saves, so the straight
            // run keeps them and the chain, as a cohort run would, does not.
            string straightDir = CreateDir(dirPrefix + @"straight");
            string straightLog = RunOsprey(data.AnalysisArgs(straightDir)
                .Concat(new[] { OspreyCommandArgs.ARG_KEEP_SCORES_PARQUET.ArgumentText }).ToArray(), data.Variables(true));
            logs[@"straight"] = straightLog;
            string straightBlib = Path.Combine(straightDir, BLIB_FILE);

            // Phase 1, one worker per run: score it from its mzML.
            foreach (string run in data.Runs)
            {
                string phaseDir = CreateDir(dirPrefix + @"phase1_" + run);
                File.Copy(Path.Combine(data.DataDir, run + MZML_EXTENSION), Path.Combine(phaseDir, run + MZML_EXTENSION));
                logs[PerFileScoringTask.TASK_NAME] = RunTask(data, phaseDir, PerFileScoringTask.TASK_NAME, run);
            }

            // Phase 2, one node over every run: first-pass FDR from the scores and calibrations.
            string phase2Dir = CreateDir(dirPrefix + @"phase2");
            foreach (string run in data.Runs)
            {
                // The run's stub and its own model, which the reduce checks with the stub.
                ShipFiles(dirPrefix + @"phase1_" + run, phase2Dir, run + ParquetScoreCache.EXT_SCORES, run + CalibrationIO.EXT,
                    run + FirstPassModelIO.EXT_MODEL);
            }
            logs[FirstPassFdrTask.TASK_NAME] = RunTask(data, phase2Dir, FirstPassFdrTask.TASK_NAME, data.Runs);

            // Phase 3, one worker per run: rescore with the first pass's answer.
            foreach (string run in data.Runs)
            {
                string phaseDir = CreateDir(dirPrefix + @"phase3_" + run);
                // The run's stub holds its first-pass records and protein-best column, and its own
                // model scores the rows the rescore moves.
                ShipFiles(dirPrefix + @"phase1_" + run, phaseDir, run + ParquetScoreCache.EXT_SCORES,
                    run + CalibrationIO.EXT, run + FirstPassModelIO.EXT_MODEL);
                // The run's spectra: its cache where the scoring node wrote one (--spectra-cache on),
                // else its data file, which the rescore reads again.
                ShipFilesIfPresent(dirPrefix + @"phase1_" + run, phaseDir, run + SPECTRA_CACHE_EXTENSION);
                if (!File.Exists(Path.Combine(phaseDir, run + SPECTRA_CACHE_EXTENSION)))
                    File.Copy(Path.Combine(data.DataDir, run + MZML_EXTENSION), Path.Combine(phaseDir, run + MZML_EXTENSION));
                // No reconciliation.json: the worker plans its run from the consensus and writes
                // the run's plan itself.
                ShipFiles(dirPrefix + @"phase2", phaseDir,
                    OutputArtifact(@"." + FdrScoresSidecar.LABEL_FIRST_PASS + RetainedBaseIdSidecar.EXT),
                    OutputArtifact(Stage6ConsensusFile.EXT));
                ShipFilesIfPresent(dirPrefix + @"phase2", phaseDir,
                    ExperimentSidecarName(FdrScoresSidecar.Pass.FirstPass), OutputArtifact(ModelDiagnosticsReport.EXT_PASS1));
                string log = RunTask(data, phaseDir, PerFileRescoreTask.TASK_NAME, run);
                logs[PerFileRescoreTask.TASK_NAME] = log;
                AssertHasLine(log, PathLine(LogKey.ROUTE_RESCORE_HYDRATE, @"per-run"));
                // The worker computed its run's CWT candidates from the spectra cache and the
                // calibration file it was shipped, and must plan what the straight run planned.
                AssertSameReconciliationActions(straightDir, phaseDir, run);
            }

            // Phase 4, one node over every run: second-pass FDR and the library.
            string phase4Dir = CreateDir(dirPrefix + @"phase4");
            foreach (string run in data.Runs)
            {
                string phase3 = dirPrefix + @"phase3_" + run;
                ShipFiles(phase3, phase4Dir, run + ParquetScoreCache.EXT_SCORES_RECONCILED, run + ReconciliationFile.EXT);
                ShipFiles(dirPrefix + @"phase1_" + run, phase4Dir, run + CalibrationIO.EXT);
                // Every run's second-pass answer is its reconciled stub, shipped above, and nothing
                // from its first pass: a SecondPassFDR node needs no per-run 1st-pass file.
            }
            ShipFiles(dirPrefix + @"phase2", phase4Dir, OutputArtifact(@"." + FdrScoresSidecar.LABEL_FIRST_PASS + RetainedBaseIdSidecar.EXT));
            ShipFilesIfPresent(dirPrefix + @"phase2", phase4Dir, ExperimentSidecarName(FdrScoresSidecar.Pass.FirstPass),
                OutputArtifact(ModelDiagnosticsReport.EXT_PASS1));
            string phase4Log = RunTask(data, phase4Dir, SecondPassFdrTask.TASK_NAME, data.Runs);
            logs[SecondPassFdrTask.TASK_NAME] = phase4Log;
            AssertHasLine(phase4Log, PathLine(LogKey.ROUTE_SECOND_PASS_JOIN, @"per-run"));
            // Every run's per-file worker answer was folded - SecondPassFDR refuses to start
            // otherwise, so the fold line is the evidence it ran - and only the straight run
            // verified them.
            AssertFoldSplit(data, straightLog, phase4Log);

            AssertBlibsEqual(straightBlib, Path.Combine(phase4Dir, BLIB_FILE));
            // The library carries no per-entry score or protein q-value, so a route that writes
            // different values into every sidecar still produces the same library (#4553). The
            // first-pass sidecars are compared where the phase-3 workers read them.
            foreach (string run in data.Runs)
            {
                AssertFdrSidecarsEqual(straightDir, Path.Combine(_testDir, dirPrefix + @"phase3_" + run),
                    FdrScoresSidecar.Pass.FirstPass, run);
            }
            AssertFdrSidecarsEqual(straightDir, phase4Dir, FdrScoresSidecar.Pass.SecondPass, data.Runs);
            // One experiment-scope sidecar per pass, written in entry_id order by both routes, so
            // the files must be byte-identical.
            AssertFilesEqual(straightDir, phase2Dir, ExperimentSidecarName(FdrScoresSidecar.Pass.FirstPass));
            AssertFilesEqual(straightDir, phase4Dir, ExperimentSidecarName(FdrScoresSidecar.Pass.SecondPass));
        }

        /// <summary>
        /// The second pass's fold line in the HPC chain: phase 4 folded every run's answer, and
        /// only the straight leg verified them - if the variable stopped reaching a run, both
        /// legs would take the same path and every comparison would still pass.
        /// </summary>
        private static void AssertFoldSplit(Subset data, string straightLog, string phase4Log)
        {
            var fold = new Regex(Regex.Escape(PathLine(LogKey.ROUTE_SECOND_PASS_FOLD, string.Empty)) +
                                 @"verify=\w+ runs=" + data.Runs.Length + @"\b");
            Assert.IsTrue(fold.IsMatch(phase4Log), @"second pass did not fold every worker answer" +
                                                   Environment.NewLine + phase4Log);
            string verified = PathLine(LogKey.ROUTE_SECOND_PASS_FOLD, @"verify=on ");
            AssertHasLine(straightLog, verified);
            // Every run verified, and with more than one run - one run alone has no Stage 6 work -
            // the re-scored rows were among them: a verifier that took every row for unmoved would
            // check only the copies.
            var runsVerified = Regex.Matches(straightLog, @"Second-pass worker verified for \S+: \d+ rows, (\d+) re-scored");
            Assert.AreEqual(data.Runs.Length, runsVerified.Count, straightLog);
            if (data.Runs.Length > 1)
            {
                Assert.IsTrue(runsVerified.Sum(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)) > 0,
                    @"the verifier re-scored no row" + Environment.NewLine + straightLog);
            }
            Assert.IsFalse(HasLine(phase4Log, verified), @"the chain verified its worker answers" +
                                                         Environment.NewLine + phase4Log);
        }

        /// <summary>
        /// Run the straight-through analysis the regression runs on Stellar, with every derived
        /// artifact and cache in <paramref name="workDir"/>, and return what it wrote.
        /// </summary>
        private string RunAnalysis(string workDir, IEnumerable<string> inputs,
            IReadOnlyDictionary<string, string> variables, params string[] extraArgs)
        {
            return RunAnalysis(workDir, inputs, LIBRARY_FILE, variables, extraArgs);
        }

        /// <summary>
        /// The same, searching the library <paramref name="libraryFile"/> from the test data.
        /// </summary>
        private string RunAnalysis(string workDir, IEnumerable<string> inputs, string libraryFile,
            IReadOnlyDictionary<string, string> variables, params string[] extraArgs)
        {
            return RunAnalysisExpecting(workDir, inputs, libraryFile, variables, Program.EXIT_CODE_SUCCESS, extraArgs);
        }

        /// <summary>
        /// The same, exiting with <paramref name="expectedExitCode"/> - a designed refusal when
        /// it is not success, with one "Error:" line and no stack trace.
        /// </summary>
        private string RunAnalysisExpecting(string workDir, IEnumerable<string> inputs, string libraryFile,
            IReadOnlyDictionary<string, string> variables, int expectedExitCode, params string[] extraArgs)
        {
            var args = InputArgs(inputs).Concat(new[]
            {
                OspreyCommandArgs.ARG_LIBRARY.ArgumentText, Path.Combine(_dataDir, libraryFile),
                OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(workDir, BLIB_FILE),
                OspreyCommandArgs.ARG_WORK_DIR.ArgumentText, workDir
            }).Concat(CommonArgs()).Concat(extraArgs);
            return RunOspreyExpecting(args.ToArray(), variables, expectedExitCode);
        }

        /// <summary>
        /// Run one HPC task in <paramref name="phaseDir"/>, which holds everything the task reads
        /// except the library, the way a worker node receives its inputs: no --work-dir, inputs
        /// and output named in the phase directory.
        /// </summary>
        private static string RunTask(Subset data, string phaseDir, string taskName, params string[] runs)
        {
            string library = Path.Combine(phaseDir, data.LibraryFile);
            File.Copy(Path.Combine(data.DataDir, data.LibraryFile), library);
            var args = new[] { OspreyCommandArgs.ARG_TASK.ArgumentText, taskName }
                .Concat(InputArgs(RunNames(phaseDir, MZML_EXTENSION, runs)))
                .Concat(new[]
                {
                    OspreyCommandArgs.ARG_LIBRARY.ArgumentText, library,
                    OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(phaseDir, BLIB_FILE)
                }).Concat(CommonArgs(data.Resolution)).Concat(data.MoreArgs);
            return RunOsprey(args.ToArray(), data.Variables(false));
        }

        /// <summary>
        /// Run a command line that must succeed, as the regression's exit check has it: exit 0, no
        /// "Error:" line, and no line saying the exit code had to be reconciled with the log.
        /// </summary>
        private static string RunOsprey(string[] args, IReadOnlyDictionary<string, string> variables)
        {
            return RunOspreyExpecting(args, variables, Program.EXIT_CODE_SUCCESS);
        }

        /// <summary>
        /// Run a command line that must exit with <paramref name="expectedExitCode"/>: on success
        /// with no "Error:" line, and either way without reconciling the exit code with the log.
        /// </summary>
        private static string RunOspreyExpecting(string[] args, IReadOnlyDictionary<string, string> variables,
            int expectedExitCode)
        {
            string output;
            int exitCode;
            using (EnvVar.OverrideVariables(variables))
            {
                exitCode = InProcessOsprey.Run(args, out output);
            }
            string message = string.Format(@"Command line: {0}{1}Output:{1}{2}",
                string.Join(@" ", args), Environment.NewLine, output);
            Assert.AreEqual(expectedExitCode, exitCode, message);
            // Success has no Error: line; a designed refusal has exactly one and no exception,
            // which is what distinguishes it from a crash with the same exit code.
            int expectedErrors = expectedExitCode == Program.EXIT_CODE_SUCCESS ? 0 : 1;
            Assert.AreEqual(expectedErrors, SplitLines(output).Count(CommandStatusWriter.IsErrorLine), message);
            Assert.IsFalse(output.Contains(typeof(Exception).Namespace + @"."), message);
            Assert.IsFalse(HasLine(output, PathLine(LogKey.ROUTE_EXIT_RECONCILED, string.Empty)), message);
            return output;
        }

        private static IEnumerable<string> CommonArgs()
        {
            return CommonArgs(@"unit");
        }

        /// <summary>The arguments every leg gives; a null <paramref name="resolution"/> leaves it to be measured.</summary>
        private static IEnumerable<string> CommonArgs(string resolution)
        {
            var args = new[]
            {
                OspreyCommandArgs.ARG_PROTEIN_FDR.ArgumentText, @"0.01",
                OspreyCommandArgs.ARG_THREADS.ArgumentText, @"4",
                OspreyCommandArgs.ARG_PERF_STATS.ArgumentText
            };
            return resolution == null ? args : new[] { OspreyCommandArgs.ARG_RESOLUTION.ArgumentText, resolution }.Concat(args);
        }

        private static IEnumerable<string> InputArgs(IEnumerable<string> inputs)
        {
            return inputs.SelectMany(input => new[] { OspreyCommandArgs.ARG_INPUT.ArgumentText, input });
        }

        /// <summary>
        /// The second-pass worker verifier, set or blanked, with the switches that change which
        /// route a run takes blanked too, so a value exported in the developer's shell cannot
        /// change what a leg runs. A resident-pool allowance in particular would admit, silently,
        /// the O(files) paths these legs exist to keep out.
        /// </summary>
        private static IReadOnlyDictionary<string, string> Verifier(bool on)
        {
            return new Dictionary<string, string>
            {
                { @"OSPREY_PASS2_VERIFY_WORKER", on ? @"1" : string.Empty },
                { @"OSPREY_PASS2_QVALUE", string.Empty },
                { FDR_FILE_LANES, string.Empty },
                { DIANN_REPORTS, string.Empty }
            };
        }

        /// <summary><paramref name="variables"/> with the DIA-NN-shaped reports switched on.</summary>
        private static IReadOnlyDictionary<string, string> WithDiannReports(IReadOnlyDictionary<string, string> variables)
        {
            var on = new Dictionary<string, string>();
            foreach (var kvp in variables)
                on[kvp.Key] = kvp.Value;
            on[DIANN_REPORTS] = @"1";
            return on;
        }

        /// <summary>
        /// The two directories' plans for <paramref name="run"/> hold the same reconciliation
        /// actions: the same peaks re-picked at the same CWT candidates, and the same boundaries
        /// imputed.
        /// </summary>
        private static void AssertSameReconciliationActions(string expectedDir, string actualDir, string run)
        {
            var expected = ReconciliationFile.Load(Path.Combine(expectedDir, run + ReconciliationFile.EXT));
            var actual = ReconciliationFile.Load(Path.Combine(actualDir, run + ReconciliationFile.EXT));
            Assert.AreEqual(JsonConvert.SerializeObject(expected.UseCwtPeakActions),
                JsonConvert.SerializeObject(actual.UseCwtPeakActions), run + @": the peaks re-picked differ");
            Assert.AreEqual(JsonConvert.SerializeObject(expected.ForcedIntegrationActions),
                JsonConvert.SerializeObject(actual.ForcedIntegrationActions), run + @": the boundaries imputed differ");
        }

        /// <summary>
        /// Stage 6 planned from CWT candidates it computed, not stored ones (#5024): no
        /// <c>.scores.parquet</c> carries a <c>cwt_candidates</c> column, and the plans still
        /// re-pick peaks at candidates - candidates that were never computed would leave every
        /// moved peak an imputed boundary.
        /// </summary>
        private static void AssertCwtCandidatesComputed(string workDir, IEnumerable<string> runs)
        {
            int rePicked = 0;
            foreach (string run in runs)
            {
                string scores = Path.Combine(workDir, run + ParquetScoreCache.EXT_SCORES);
                Assert.IsFalse(ParquetScoreCache.HasColumn(scores, @"cwt_candidates"), scores + @" stores CWT candidates");
                var plan = ReconciliationFile.Load(Path.Combine(workDir, run + ReconciliationFile.EXT));
                rePicked += plan.UseCwtPeakActions?.Count ?? 0;
            }
            Assert.IsTrue(rePicked > 0, @"no peak was re-picked at a CWT candidate in " + workDir);
        }

        /// <summary>
        /// <see cref="Verifier"/> off, with first-pass FDR forced to <paramref name="lanes"/> file
        /// lanes instead of the count the machine's threads and memory would choose.
        /// </summary>
        private static IReadOnlyDictionary<string, string> FdrLanes(int lanes)
        {
            return new Dictionary<string, string>(Verifier(false))
            {
                [FDR_FILE_LANES] = lanes.ToString(CultureInfo.InvariantCulture)
            };
        }

        private string[] LibDecoyDiagnosticsArgs()
        {
            return new[]
            {
                OspreyCommandArgs.ARG_DECOYS_IN_LIBRARY.ArgumentText,
                OspreyCommandArgs.ARG_DECOY_PAIRING_MANIFEST.ArgumentText, Path.Combine(_dataDir, LIBDECOY_PAIRING_FILE),
                OspreyCommandArgs.ARG_MODEL_DIAGNOSTICS.ArgumentText
            };
        }

        private IEnumerable<string> DataInputs()
        {
            return RunNames(_dataDir, MZML_EXTENSION);
        }

        private static IEnumerable<string> RunNames(string dir, string extension, params string[] runs)
        {
            return (runs.Length > 0 ? runs : RUN_NAMES).Select(run => Path.Combine(dir, run + extension));
        }

        private string ExtractAstral()
        {
            string dataDir = Path.Combine(_testDir, @"astral-data");
            ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, @"TestData", ASTRAL_ZIP), dataDir);
            return dataDir;
        }

        /// <summary>
        /// The measurement of a run's mzML, which must decide <paramref name="expected"/> with the
        /// threshold well away: the measured spacing at least half again above it for unit
        /// resolution, at most half of it for high resolution.
        /// </summary>
        private static ResolutionMeasurement AssertMeasures(string mzml, ResolutionMode expected)
        {
            var measurement = new ResolutionMeasurement();
            SpectrumFileReader.VisitMs2Spectra(mzml, measurement.Add);
            Assert.IsTrue(measurement.IsDecided, mzml);
            Assert.AreEqual(expected, measurement.Mode, mzml);
            double ratio = measurement.SpacingQuantile / ResolutionDetector.HRAM_MAX_SPACING;
            Assert.IsTrue(expected == ResolutionMode.HRAM ? ratio < 0.5 : ratio > 1.5,
                string.Format(CultureInfo.InvariantCulture, @"{0}: spacing {1} m/z", mzml, measurement.SpacingQuantile));
            return measurement;
        }

        private string CreateDir(string name)
        {
            return Directory.CreateDirectory(Path.Combine(_testDir, name)).FullName;
        }

        private void ShipFiles(string fromDir, string toDir, params string[] fileNames)
        {
            foreach (string fileName in fileNames)
                File.Copy(Path.Combine(_testDir, fromDir, fileName), Path.Combine(toDir, fileName));
        }

        private void ShipFilesIfPresent(string fromDir, string toDir, params string[] fileNames)
        {
            ShipFiles(fromDir, toDir, fileNames.Where(f => File.Exists(Path.Combine(_testDir, fromDir, f))).ToArray());
        }

        private static void DeleteSecondPassOutputs(string blib)
        {
            Assert.AreEqual(SecondPassFdrTask.TASK_NAME, ArtifactValidity.ReadStamp(blib)?.Task,
                @"no second-pass outputs to invalidate");
            File.Delete(blib);
        }

        /// <summary>
        /// Delete <paramref name="run"/>'s second-pass product, its reconciled stub, which carries
        /// the run's second-pass answer: a rescore that never reached the run.
        /// </summary>
        private static void CutRescore(string workDir, string run)
        {
            string path = Path.Combine(workDir, run + ParquetScoreCache.EXT_SCORES_RECONCILED);
            Assert.IsTrue(File.Exists(path), @"no rescore product to cut: " + path);
            File.Delete(path);
        }

        /// <summary>
        /// Stage 7 folded the survivors run by run: the per-run source was published. The output
        /// is the same either way.
        /// </summary>
        private static void AssertStreamedJoin(string log)
        {
            AssertHasLine(log, PathLine(LogKey.ROUTE_SECOND_PASS_JOIN, @"per-run"));
        }

        /// <summary>
        /// The library-fragment release ran and freed spectra when Stage 6 re-scored, and Stage 7's
        /// release read the retained summary written in <paramref name="summaryLog"/> rather than
        /// rebuilding it (#4650): the same count, Stage 6 retaining no more than it, and nothing
        /// left for Stage 7 to release in the process where Stage 6 already did. The release does
        /// not change the output, so only these counts can show it happened.
        /// </summary>
        private static void AssertFragmentRelease(string log, string summaryLog)
        {
            var rescore = ReadRelease(log, LogKey.SCOPE_RESCORE_GAP_FILL);
            var summary = ReadRelease(log, LogKey.SCOPE_RETAINED_SUMMARY);
            var written = Regex.Match(summaryLog, Regex.Escape(@"[" + LogTag.COUNT + @"] " + LogKey.COUNT_RETAINED_SUMMARY_WRITTEN + @": base-ids=") + @"(\d+)");
            Assert.IsTrue(written.Success, @"no retained summary written" + Environment.NewLine + summaryLog);
            int summaryCount = int.Parse(written.Groups[1].Value, CultureInfo.InvariantCulture);
            Assert.IsTrue(rescore.Released > 0, @"the Stage 6 release freed nothing" + Environment.NewLine + log);
            Assert.AreEqual(summaryCount, summary.Retained, @"Stage 7 did not retain the summary's base_ids");
            Assert.IsTrue(rescore.Retained <= summaryCount, @"Stage 6 retained more than the summary");
            Assert.AreEqual(0, summary.Released, @"Stage 7 released what Stage 6 already had");
        }

        private static (int Released, int Retained) ReadRelease(string log, string scope)
        {
            var match = Regex.Match(log, Regex.Escape(@"[" + LogTag.COUNT + @"] " + LogKey.COUNT_LIBRARY_FRAGMENTS_RELEASED + @": released=") +
                                         @"(\d+) entries=\d+ retained=(\d+) scope=" + Regex.Escape(scope) + @"\b");
            Assert.IsTrue(match.Success, @"no library-fragment release for scope " + scope + Environment.NewLine + log);
            return (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Delete the diagnostics products and any sidecar written beside them.
        /// </summary>
        private static void DeleteDiagnosticsProducts(string dir, params string[] products)
        {
            foreach (string product in products)
            {
                foreach (string file in Directory.GetFiles(dir, Path.GetFileName(product) + @"*"))
                    File.Delete(file);
            }
        }

        /// <summary>
        /// Log lines any one of which means the analysis ran rather than only its report.
        /// </summary>
        private static string[] NoAnalysisLines()
        {
            return new[]
            {
                PathLine(LogKey.ROUTE_RESCORE_FILE, string.Empty),
                PathLine(LogKey.ROUTE_SCORED_ENTRIES, @"resident"),
                @"[" + LogTag.STAGE_WALL + @"] second-pass-fdr",
                PathLine(LogKey.ROUTE_PROTEIN_FDR, string.Empty)
            };
        }

        /// <summary>
        /// The pass-1 product folded later equals the one written with the analysis in every view;
        /// only its generation time may differ.
        /// </summary>
        private static void AssertSameFirstPassProduct(string expectedPath, string actualPath)
        {
            // No view is exempt (doc 00, P16). Exempting the calibration view once is how every
            // resume shipping a report with no calibration view passed this test, and exempting the
            // model and feature views hid the same gap for them.
            JObject Comparable(string path)
            {
                var json = JObject.Parse(File.ReadAllText(path));
                json.Remove(@"generatedUtc");
                return json;
            }
            var expected = Comparable(expectedPath);
            var actual = Comparable(actualPath);
            var differing = expected.Properties().Select(p => p.Name).Union(actual.Properties().Select(p => p.Name))
                .Where(name => !JToken.DeepEquals(expected[name], actual[name])).ToArray();
            Assert.AreEqual(0, differing.Length,
                @"the folded pass-1 product differs in: " + string.Join(@", ", differing));
        }

        /// <summary>
        /// Every line in <paramref name="required"/> appears in the log and none in
        /// <paramref name="forbidden"/> does.
        /// </summary>
        private static void AssertLogShape(string log, IEnumerable<string> required, IEnumerable<string> forbidden)
        {
            foreach (string line in required)
                AssertHasLine(log, line);
            foreach (string line in forbidden)
                Assert.IsFalse(HasLine(log, line), @"the analysis ran: " + line + Environment.NewLine + log);
        }

        /// <summary>
        /// Size and last-write time of every file in <paramref name="dir"/>, by name.
        /// </summary>
        private static Dictionary<string, string> FingerprintDir(string dir)
        {
            return Directory.GetFiles(dir).Select(f => new FileInfo(f)).ToDictionary(f => f.Name,
                f => f.Length.ToString(CultureInfo.InvariantCulture) + @":" + f.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// The names of files added, changed or removed since <paramref name="before"/>, sorted.
        /// </summary>
        private static string[] ChangedFiles(Dictionary<string, string> before, string dir)
        {
            var after = FingerprintDir(dir);
            return after.Where(p => !before.TryGetValue(p.Key, out string value) || value != p.Value).Select(p => p.Key)
                .Concat(before.Keys.Where(name => !after.ContainsKey(name)))
                .OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }

        /// <summary>
        /// Exactly <paramref name="count"/> runs were re-scored from spectra.
        /// </summary>
        /// <summary>
        /// The resume re-scored <paramref name="count"/> runs and adopted the rest. Read from the
        /// resume's own line, not from the runs' re-score lines: a run with no Stage 6 work logs
        /// none, and each run's own first-pass model leaves this library-decoy subset only run
        /// _22 passing at 1%, so no run has cross-run work.
        /// </summary>
        private static void AssertRescoredOnly(string log, int count)
        {
            AssertHasLine(log, PathLine(LogKey.ROUTE_RESCORE_RESUME,
                string.Format(@"adopted={0} rescore={1}", RUN_NAMES.Length - count, count)));
        }

        /// <summary>
        /// How many runs Stage 6 re-scored from spectra: the runs with consensus, reconciliation
        /// or gap-fill work. A run without any is written unchanged and logs no such line.
        /// </summary>
        private static int CountRescoredRuns(string log)
        {
            return SplitLines(log).Count(line =>
                line.StartsWith(PathLine(LogKey.ROUTE_RESCORE_FILE, string.Empty), StringComparison.Ordinal));
        }

        private static void DeleteFiles(string dir, string pattern)
        {
            var files = Directory.GetFiles(dir, pattern);
            Assert.AreNotEqual(0, files.Length, @"nothing to invalidate matched " + pattern);
            foreach (string file in files)
                File.Delete(file);
        }

        /// <summary>
        /// A validity-key change in one output directory (#4764): a run under another
        /// experiment FDR, which keys every task after the first (the consensus FirstPassFDR
        /// writes holds the reconciliation set it selects) but not the runs' own first-pass
        /// models, must recompute those tasks rather than adopt their outputs, and a run back
        /// under the default must recompute them again and report the straight-through library,
        /// never a mix of the two settings' files.
        /// </summary>
        private void AssertKeyChangeRecomputes(string workDir, string expectedBlib)
        {
            string log = RunAnalysis(workDir, DataInputs(), Verifier(false),
                OspreyCommandArgs.ARG_EXPERIMENT_FDR.ArgumentText, @"0.05");
            AssertTasks(log, new[] { PerFileScoringTask.TASK_NAME }, KEYED_TASKS);
            Assert.IsFalse(OtherBuildWarning(null, null, null).IsMatch(log), log);

            log = RunAnalysis(workDir, DataInputs(), Verifier(false));
            AssertTasks(log, new[] { PerFileScoringTask.TASK_NAME }, KEYED_TASKS);
            AssertBlibsEqual(expectedBlib, Path.Combine(workDir, BLIB_FILE));
        }

        /// <summary>
        /// A validity-key change in one output directory that SHRINKS the Stage 6 work set (#4601):
        /// the same directory searched again with one of its runs, which keys every task after the
        /// first on the new input set and leaves that run with no cross-run reconciliation (and,
        /// on this subset, no multi-charge consensus target of its own), so it has no Stage 6 work
        /// where the full analysis re-scored it. Its reconciled parquet from the full analysis
        /// must not survive: it is rewritten under the new key, the library equals a clean
        /// directory's one-run library, and a warm re-run then adopts everything and changes
        /// nothing - the third run in the directory, where an adopted stale file would stick.
        /// </summary>
        private void AssertShrinkingWorkSetRecomputes(string workDir, string fullLog)
        {
            string run = RUN_NAMES[0];
            var oneRun = RunNames(_dataDir, MZML_EXTENSION, run).ToArray();
            string blib = Path.Combine(workDir, BLIB_FILE);
            string reconciled = Path.Combine(workDir, run + ParquetScoreCache.EXT_SCORES_RECONCILED);
            Assert.IsTrue(Enumerable.Range(1, RUN_NAMES.Length).Any(fileNum => HasLine(fullLog, string.Format(
                    OspreyTasksResources.PerFileRescoreTask_TryAssembleRescoreTargets_Re_scoring_file__0___1____2_,
                    fileNum, RUN_NAMES.Length, run))),
                run + @" had no Stage 6 work in the full analysis, so there is none to lose" + Environment.NewLine + fullLog);
            var fullStamp = ParquetScoreCache.ReadStamp(reconciled);
            Assert.IsNotNull(fullStamp, reconciled);

            string log = RunAnalysis(workDir, oneRun, Verifier(false));
            AssertTasks(log, new[] { PerFileScoringTask.TASK_NAME }, KEYED_TASKS);
            Assert.AreEqual(0, CountRescoredRuns(log),
                run + @" searched alone still has Stage 6 work, so this is no longer the no-work case" + Environment.NewLine + log);
            var shrunkStamp = ParquetScoreCache.ReadStamp(reconciled);
            Assert.IsNotNull(shrunkStamp, reconciled);
            Assert.AreNotEqual(fullStamp.Key, shrunkStamp.Key, @"the full analysis's reconciled parquet survived the key change");

            string cleanDir = CreateDir(@"onerun-clean");
            RunAnalysis(cleanDir, oneRun, Verifier(false));
            AssertBlibsEqual(Path.Combine(cleanDir, BLIB_FILE), blib);

            byte[] shrunkHash = HashFile(blib);
            log = RunAnalysis(workDir, oneRun, Verifier(false));
            AssertTasks(log, ALL_TASKS, Array.Empty<string>());
            AssertNoRecompute(log);
            CollectionAssert.AreEqual(shrunkHash, HashFile(blib), @"warm re-run rewrote the library");
        }

        /// <summary>
        /// Artifacts another build wrote (#4764, #4373). Every task recomputes rather than adopting
        /// them, and says so naming both versions; a run pinned to that build's version with
        /// OSPREY_VERSION_OVERRIDE - what a resume from another day's run does to reuse it -
        /// adopts them all; and an unpinned run recomputes again and reports the straight-through
        /// library.
        /// </summary>
        private void AssertOtherBuildRecomputes(string workDir, string expectedBlib)
        {
            const string otherBuild = @"1.0.0.1";
            string thisBuild = OspreyVersion.Current;
            Assert.AreNotEqual(otherBuild, thisBuild);
            string blib = Path.Combine(workDir, BLIB_FILE);
            var pinned = WithVariable(Verifier(false), OspreyVersion.ENV_OVERRIDE, otherBuild);

            string log = RunAnalysis(workDir, DataInputs(), pinned);
            AssertTasks(log, Array.Empty<string>(), ALL_TASKS);
            AssertOtherBuildWarnings(log, thisBuild, otherBuild);
            Assert.AreEqual(otherBuild, BlibMetadata.Read(blib, OspreyBlibWriter.KEY_VERSION));

            log = RunAnalysis(workDir, DataInputs(), pinned);
            AssertTasks(log, ALL_TASKS, Array.Empty<string>());
            AssertNoRecompute(log);

            log = RunAnalysis(workDir, DataInputs(), Verifier(false));
            AssertTasks(log, Array.Empty<string>(), ALL_TASKS);
            AssertOtherBuildWarnings(log, otherBuild, thisBuild);
            AssertBlibsEqual(expectedBlib, blib);
        }

        /// <summary>
        /// Every task warned that its outputs were written by <paramref name="writtenBy"/>, not
        /// <paramref name="thisBuild"/>, before recomputing them.
        /// </summary>
        private static void AssertOtherBuildWarnings(string log, string writtenBy, string thisBuild)
        {
            foreach (string task in ALL_TASKS)
            {
                Assert.IsTrue(OtherBuildWarning(task, writtenBy, thisBuild).IsMatch(log),
                    task + @" did not warn about another build's outputs" + Environment.NewLine + log);
            }
        }

        /// <summary>
        /// The driver's warning about outputs another build wrote, with any file counts; a null
        /// argument matches any value.
        /// </summary>
        private static Regex OtherBuildWarning(string task, string writtenBy, string thisBuild)
        {
            const string count = "\u0001";
            const string any = "\u0002";
            string text = string.Format(
                OspreyResources.AnalysisPipeline_WarnOtherBuildOutputs__0____1__of_its__2__output_files_were_written_by_Osprey__3__,
                task ?? any, count, count, writtenBy ?? any, thisBuild ?? any, OspreyVersion.ENV_OVERRIDE);
            return new Regex(Regex.Escape(text).Replace(count, @"\d+").Replace(any, @"\S+"));
        }

        /// <summary><paramref name="variables"/> with <paramref name="name"/> set to <paramref name="value"/>.</summary>
        private static IReadOnlyDictionary<string, string> WithVariable(IReadOnlyDictionary<string, string> variables,
            string name, string value)
        {
            var result = variables.ToDictionary(kv => kv.Key, kv => kv.Value);
            result[name] = value;
            return result;
        }

        /// <summary>
        /// Each task in <paramref name="skipped"/> reported its outputs valid and each in
        /// <paramref name="ran"/> started; none of either set went unmentioned.
        /// </summary>
        private static void AssertTasks(string log, IEnumerable<string> skipped, IEnumerable<string> ran)
        {
            foreach (string task in skipped)
            {
                Assert.IsTrue(HasLine(log, TaskLine(task, @"skipping")), task + @" did not skip" + Environment.NewLine + log);
                Assert.IsFalse(HasLine(log, TaskLine(task, @"starting")), task + @" ran" + Environment.NewLine + log);
            }
            foreach (string task in ran)
                Assert.IsTrue(HasLine(log, TaskLine(task, @"starting")), task + @" did not run" + Environment.NewLine + log);
        }

        /// <summary>
        /// Nothing was scored or re-scored from spectra.
        /// </summary>
        private static void AssertNoRecompute(string log)
        {
            Assert.IsFalse(HasLine(log, PathLine(LogKey.ROUTE_SCORE_FILE, string.Empty)), log);
            Assert.IsFalse(HasLine(log, PathLine(LogKey.ROUTE_RESCORE_FILE, string.Empty)), log);
        }

        /// <summary>
        /// Every run has a fragment mass-error summary, every run that measured precursors measured
        /// something in each intensity class, and the report carries them as its mass-error view.
        /// Not every run measures: the summary is of the run's passing precursors, and each run's
        /// own first-pass model on the library-decoy subset passes none in runs _20 and _21 (51
        /// and 75 targets rank above their first decoy, under the 100 a 1% run q needs).
        /// </summary>
        private static void AssertFragmentMassErrors(string workDir, string report)
        {
            int measured = 0;
            foreach (string run in RUN_NAMES)
            {
                string path = Path.Combine(workDir, run + FragmentMassErrorWriter.EXT);
                var summary = FragmentMassErrorWriter.ReadRun(path);
                Assert.IsNotNull(summary, @"no fragment mass-error summary " + path);
                if (summary.Precursors == 0)
                    continue;
                measured++;
                Assert.AreEqual(ModelDiagnosticsData.MASS_ERROR_CLASSES.Length, summary.Classes.Count, path);
                foreach (var massErrorClass in summary.Classes)
                    Assert.IsTrue(massErrorClass.Total > 0, path + @" " + massErrorClass.Name);
                Assert.IsTrue(summary.HalfWidth > summary.SearchTolerance, path);
                Assert.IsFalse(double.IsNaN(summary.Classes.Last().Sd), path);
            }
            Assert.AreNotEqual(0, measured, @"no run measured a fragment mass error");
            string html = File.ReadAllText(report);
            Assert.IsTrue(html.Contains(@"""fragmentMassErrors"":{""files"":[{"), @"the report has no fragment mass-error view");
        }

        /// <summary>
        /// The two directories' per-run fragment mass-error summaries hold the same content; only
        /// the embedded stamp, which names each directory's own input files, may differ.
        /// </summary>
        private static void AssertSameFragmentMassErrors(string expectedDir, string actualDir)
        {
            foreach (string run in RUN_NAMES)
            {
                string expectedPath = Path.Combine(expectedDir, run + FragmentMassErrorWriter.EXT);
                string actualPath = Path.Combine(actualDir, run + FragmentMassErrorWriter.EXT);
                Assert.IsTrue(File.Exists(actualPath), @"no fragment mass-error summary " + actualPath);
                JObject Content(string path)
                {
                    var json = JObject.Parse(File.ReadAllText(path));
                    json.Remove(ArtifactStamp.JSON_PROPERTY);
                    return json;
                }
                Assert.IsTrue(JToken.DeepEquals(Content(expectedPath), Content(actualPath)),
                    @"the fragment mass-error summary written later differs: " + actualPath);
            }
        }

        private static void AssertBlibsEqual(string expectedBlib, string actualBlib)
        {
            var differences = BlibComparer.Compare(expectedBlib, actualBlib, TOLERANCE);
            Assert.AreEqual(0, differences.Count, string.Join(Environment.NewLine, differences.Take(20)));
        }

        /// <summary>
        /// Each run's FDR score sidecar for <paramref name="pass"/> in <paramref name="actualDir"/>
        /// holds the same records as the straight-through run's, matched by entry_id, every value
        /// within <see cref="TOLERANCE"/>.
        /// </summary>
        private static void AssertFdrSidecarsEqual(string expectedDir, string actualDir,
            FdrScoresSidecar.Pass pass, params string[] runs)
        {
            foreach (string run in runs)
            {
                string fileName = PassArtifact(run, pass, FdrScoresSidecar.EXT);
                var expected = ReadFdrSidecar(Path.Combine(expectedDir, fileName), pass);
                var actual = ReadFdrSidecar(Path.Combine(actualDir, fileName), pass);
                // Agreeing on no records is not agreement.
                Assert.AreNotEqual(0, expected.Count, fileName + @" has no records");
                Assert.AreEqual(expected.Count, actual.Count, fileName + @" record count");
                foreach (var e in expected.Values)
                {
                    Assert.IsTrue(actual.TryGetValue(e.EntryId, out var a),
                        string.Format(@"{0}: entry {1} missing", fileName, e.EntryId));
                    string message = string.Format(@"{0}: entry {1}", fileName, e.EntryId);
                    Assert.AreEqual(e.Score, a.Score, TOLERANCE, message + @" score");
                    Assert.AreEqual(e.RunPrecursorQvalue, a.RunPrecursorQvalue, TOLERANCE, message + @" precursor q");
                    Assert.AreEqual(e.RunPeptideQvalue, a.RunPeptideQvalue, TOLERANCE, message + @" peptide q");
                    Assert.AreEqual(e.ApexRt, a.ApexRt, TOLERANCE, message + @" apex RT");
                }
            }
        }

        /// <summary>
        /// A sidecar's records by entry_id, which must be unique: a repeat would let the last
        /// record hide a difference in an earlier one.
        /// </summary>
        private static Dictionary<uint, FdrScoreRecord> ReadFdrSidecar(string path, FdrScoresSidecar.Pass pass)
        {
            // Collected before asserting, because the reader reports any exception its callback
            // throws as an unreadable file.
            var records = new List<FdrScoreRecord>();
            Assert.IsTrue(FdrScoresSidecar.ReadRecords(path, pass, records.Add), @"unreadable " + path);
            var byEntryId = new Dictionary<uint, FdrScoreRecord>();
            foreach (var record in records)
            {
                Assert.IsFalse(byEntryId.ContainsKey(record.EntryId),
                    string.Format(@"{0}: entry {1} repeated", path, record.EntryId));
                byEntryId.Add(record.EntryId, record);
            }
            return byEntryId;
        }

        private static string ExperimentSidecarName(FdrScoresSidecar.Pass pass)
        {
            return OutputArtifact(@"." + FdrScoresSidecar.PassLabel(pass) + FdrExperimentSidecar.EXT);
        }

        /// <summary>
        /// An analysis-wide artifact, named from the output library as the product names it.
        /// </summary>
        private static string OutputArtifact(string extension)
        {
            return Path.GetFileNameWithoutExtension(BLIB_FILE) + extension;
        }

        /// <summary>
        /// A per-run artifact of one pass, e.g. the run's second-pass FDR scores.
        /// </summary>
        private static string PassArtifact(string run, FdrScoresSidecar.Pass pass, string extension)
        {
            return run + @"." + FdrScoresSidecar.PassLabel(pass) + extension;
        }

        private static void AssertFilesEqual(string expectedDir, string actualDir, string fileName)
        {
            string expected = Path.Combine(expectedDir, fileName);
            string actual = Path.Combine(actualDir, fileName);
            Assert.IsTrue(File.Exists(expected), @"missing " + expected);
            Assert.IsTrue(File.Exists(actual), @"missing " + actual);
            CollectionAssert.AreEqual(File.ReadAllBytes(expected), File.ReadAllBytes(actual),
                fileName + @" differs between routes");
        }

        /// <summary>
        /// The file exists and has content past its first line.
        /// </summary>
        private static void AssertHasRows(string path)
        {
            Assert.IsTrue(File.Exists(path), @"missing " + path);
            Assert.IsTrue(File.ReadLines(path).Skip(1).Any(), @"no rows in " + path);
        }

        /// <summary>
        /// The first-pass total under the per-file run-level counts counts each target precursor
        /// once, at experiment level, as the first-pass experiment intermediate file records it:
        /// not the sum of the per-file counts, which counts a precursor once per file it passes in
        /// (issue #4463).
        /// </summary>
        private static void AssertFirstPassExperimentTotal(string dir, string log, int nFiles)
        {
            string pattern = @"*." + FdrScoresSidecar.PassLabel(FdrScoresSidecar.Pass.FirstPass) + FdrExperimentSidecar.EXT;
            string path = Directory.GetFiles(dir, pattern, SearchOption.AllDirectories).Single();
            var config = new OspreyConfig();
            var targets = FdrExperimentSidecar.ReadMap(path, FdrScoresSidecar.Pass.FirstPass).Values
                .Where(record => !record.IsDecoy).ToList();
            int passing = targets.Count(record => record.EffectiveExperimentQvalue(config.FdrLevel) <= config.ExperimentFdr);
            Assert.IsTrue(passing > 0, path);
            AssertHasLine(log, string.Format(
                OspreyTasksResources.FirstPassFdrTask_LogExperimentLevelTotal_Across__0__files___1__of__2__target_precursors_at__3__experiment_level__4__FDR,
                nFiles, passing, targets.Count, config.ExperimentFdr, config.FdrLevel.GetLocalizedString()));
        }

        private static void AssertHasLine(string log, string text)
        {
            Assert.IsTrue(HasLine(log, text), @"missing " + text + Environment.NewLine + log);
        }

        private static bool HasLine(string log, string text)
        {
            return log.IndexOf(text, StringComparison.Ordinal) >= 0;
        }

        private static string PathLine(string key, string value)
        {
            return @"[" + LogTag.PATH + @"] " + key + @": " + value;
        }

        private static string TaskLine(string task, string state)
        {
            return @"[" + LogTag.TASK + @"] " + task + @":" + state;
        }

        private static IEnumerable<string> SplitLines(string text)
        {
            return text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        }

        private static byte[] HashFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
            {
                return sha.ComputeHash(stream);
            }
        }

        /// <summary>
        /// The hash of an artifact's bytes with its embedded validity stamp blanked: the content
        /// every route must reproduce byte for byte, without the provenance record, whose key can
        /// legitimately differ - a training export's key names its inputs' file identities, and
        /// two analyses in two directories wrote those inputs at different times. The stamp keeps
        /// its length (the identity terms are fixed-width hashes), so everything else in the file
        /// is still compared at the same offsets.
        /// </summary>
        private static byte[] HashArtifactContent(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            var stamp = ArtifactValidity.ReadStamp(path);
            Assert.IsNotNull(stamp, path + @" carries no validity stamp");
            byte[] stampBytes = Encoding.UTF8.GetBytes(stamp.ToString());
            int at = IndexOf(bytes, stampBytes);
            Assert.IsTrue(at >= 0, path + @": the stamp is not stored verbatim");
            Array.Clear(bytes, at, stampBytes.Length);
            using (var sha = SHA256.Create())
            {
                return sha.ComputeHash(bytes);
            }
        }

        private static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = haystack.Length - needle.Length; i >= 0; i--)
            {
                int j = 0;
                while (j < needle.Length && haystack[i + j] == needle[j])
                    j++;
                if (j == needle.Length)
                    return i;
            }
            return -1;
        }

        /// <summary>
        /// The library's precursors as "SEQUENCE|charge" keys, with whether the full 3-file run
        /// detected each one.
        /// </summary>
        private static Dictionary<string, bool> ReadManifest(string manifestPath)
        {
            var manifest = new Dictionary<string, bool>();
            foreach (string line in File.ReadLines(manifestPath).Skip(1))
            {
                var fields = line.Split('\t');
                manifest[PrecursorKey(DiannTsvLoader.StripModifications(fields[0]), fields[1])] = fields[2] == @"1";
            }
            return manifest;
        }

        private static IEnumerable<string> ReadPrecursorKeys(string blib)
        {
            using (var conn = new SqliteConnection(
                       @"Data Source=" + blib + @";Mode=ReadOnly;Pooling=False;"))
            {
                conn.Open();
                using (var cmd = new SqliteCommand(
                           @"SELECT peptideSeq, precursorCharge FROM RefSpectra", conn))
                using (var reader = cmd.ExecuteReader())
                {
                    var keys = new List<string>();
                    while (reader.Read())
                    {
                        keys.Add(PrecursorKey(reader.GetString(0),
                            reader.GetInt32(1).ToString(CultureInfo.InvariantCulture)));
                    }
                    return keys;
                }
            }
        }

        private static string PrecursorKey(string sequence, string charge)
        {
            return sequence + @"|" + charge;
        }

        /// <summary>
        /// One extracted subset: where its files are, the library to search, the resolution its
        /// data needs and its runs.
        /// </summary>
        private sealed class Subset
        {
            public Subset(string dataDir, string libraryFile, string resolution, string[] runs,
                string pass2Mode = null, IReadOnlyDictionary<string, string> moreVariables = null, string[] moreArgs = null)
            {
                DataDir = dataDir;
                LibraryFile = libraryFile;
                Resolution = resolution;
                Runs = runs;
                Pass2Mode = pass2Mode;
                MoreVariables = moreVariables;
                MoreArgs = moreArgs ?? Array.Empty<string>();
            }

            public string DataDir { get; }
            public string LibraryFile { get; }
            public string Resolution { get; }
            public string[] Runs { get; }

            /// <summary>The OSPREY_PASS2_QVALUE every phase runs under, or null for the default.</summary>
            public string Pass2Mode { get; }

            /// <summary>Further variables every phase runs under (an experimental arm), or null.</summary>
            public IReadOnlyDictionary<string, string> MoreVariables { get; }

            /// <summary>Further arguments every phase runs with (a setting the arm asks for), or none.</summary>
            public string[] MoreArgs { get; }

            /// <summary>
            /// <see cref="Verifier"/>, with this subset's pass-2 mode set on every phase - a chain
            /// whose phases disagreed on it would compare two analyses, not two routes.
            /// </summary>
            public IReadOnlyDictionary<string, string> Variables(bool verify)
            {
                var variables = Verifier(verify).ToDictionary(kv => kv.Key, kv => kv.Value);
                if (MoreVariables != null)
                {
                    foreach (var kv in MoreVariables)
                        variables[kv.Key] = kv.Value;
                }
                if (Pass2Mode != null)
                    variables[@"OSPREY_PASS2_QVALUE"] = Pass2Mode;
                return variables;
            }

            /// <summary>
            /// The straight-through analysis of every run, with every derived artifact and cache
            /// in <paramref name="workDir"/>.
            /// </summary>
            public string[] AnalysisArgs(string workDir)
            {
                return InputArgs(RunNames(DataDir, MZML_EXTENSION, Runs)).Concat(new[]
                {
                    OspreyCommandArgs.ARG_LIBRARY.ArgumentText, Path.Combine(DataDir, LibraryFile),
                    OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(workDir, BLIB_FILE),
                    OspreyCommandArgs.ARG_WORK_DIR.ArgumentText, workDir
                }).Concat(CommonArgs(Resolution)).Concat(MoreArgs).ToArray();
            }
        }
    }
}

/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.CarafeSharp.Models;
using pwiz.CarafeSharp.Proteome;
using pwiz.CarafeSharp.Training;

namespace pwiz.CarafeSharp.Test
{
    /// <summary>
    /// Fine-tunes on the training data of a Carafe fine-tuning folder (Carafe's
    /// <c>osprey_new_library</c>: <c>psm_pdv.txt</c>, the fragment tables, <c>rt_train_data.tsv</c>,
    /// and its results <c>model_evaluation_metrics.json</c>, <c>rt_test.tsv</c>,
    /// <c>test_true_intensity.tsv</c>) and compares with Carafe:
    /// <list type="bullet">
    /// <item>the held-out RT and MS2 rows are exactly Carafe's;</item>
    /// <item>the pretrained models score exactly as Carafe reports on them;</item>
    /// <item>with <c>CARAFESHARP_FINETUNE_FULL=1</c>, a full fine-tune reaches Carafe's
    /// fine-tuned scores within a small tolerance (dropout noise differs between runs, so this
    /// is statistical, not exact). That takes tens of minutes on a CPU.</item>
    /// </list>
    /// The training rows are featurized with the NCE and instrument each run was trained with,
    /// from its meta.json and parameter.txt. <see cref="TestData"/> finds the folders
    /// (<c>CARAFESHARP_CARAFE_FINETUNED</c>). The subset test runs the first two checks on the
    /// committed <c>TrainingParitySubset.zip</c>, whose training tables keep every row but
    /// intensities only of the held-out spectra, so it never fine-tunes.
    /// </summary>
    [TestClass]
    public class CarafeFineTuneParityTest
    {
        public const string FULL_RUN_VARIABLE = @"CARAFESHARP_FINETUNE_FULL";

        /// <summary>
        /// Carafe library folders of a <c>-mode phosphorylation</c> run, whose training tables carry
        /// the four H3PO4 loss columns beside the four lossless ones. They are whole Carafe runs of
        /// the lab's own data, far too large for the test package, so only this variable names them.
        /// </summary>
        public const string PHOSPHO_REFERENCE_VARIABLE = @"CARAFESHARP_CARAFE_PHOSPHO";

        private const string METRICS_FILE = @"model_evaluation_metrics.json";
        private const string RT_TEST_FILE = @"rt_test.tsv";
        private const string MS2_TEST_FILE = @"test_true_intensity.tsv";

        /// <summary>The committed subset of the first fine-tuning folder and the training export.</summary>
        public const string SUBSET_ZIP = @"TrainingParitySubset.zip";

        private const double PRETRAINED_METRIC_TOLERANCE = 2e-4;
        private const double FINETUNED_MS2_TOLERANCE = 0.01;
        private const double FINETUNED_RT_R2_TOLERANCE = 0.005;

        public TestContext TestContext { get; set; }

        [TestMethod, TestCategory(TestData.FULL_PARITY_CATEGORY)]
        public void TestFineTuneMatchesCarafe()
        {
            CompareFineTunes(TestData.FineTunedLibraries);
        }

        [TestMethod]
        public void TestFineTuneMatchesCarafeSubset()
        {
            using (TestData.UseSubset(TestContext, SUBSET_ZIP))
                CompareFineTunes(TestData.FineTunedLibraries);
        }

        [TestMethod, TestCategory(TestData.ASTRAL_CATEGORY)]
        public void TestAstralFineTuneMatchesCarafe()
        {
            CompareFineTunes(TestData.AstralFineTunedLibraries);
        }

        private void CompareFineTunes(TestData.Item item)
        {
            TestData.InconclusiveUnlessAvailable(item);
            var folders = item.Resolve();
            foreach (string folder in folders)
            {
                TestData.RequireFiles(folder, CarafeTrainingDirectory.PSM_FILE, CarafeModelDirectory.META_FILE, METRICS_FILE,
                    RT_TEST_FILE, MS2_TEST_FILE);
            }
            var pretrained = PretrainedModels.Open();
            foreach (string folder in folders)
                CompareFineTune(pretrained, folder);
        }

        /// <summary>
        /// The same comparison over a phosphorylation-mode run: CarafeSharp fine-tunes on the
        /// training set Carafe itself trained on - the same search, the same PSMs, the same matched
        /// intensities, the same mask - so what is left to differ is the model and the prediction.
        /// Carafe applies site-localization filters CarafeSharp has not ported, so training it from
        /// its own search instead would compare two different training sets.
        /// </summary>
        [TestMethod, TestCategory(TestData.FULL_PARITY_CATEGORY)]
        public void TestPhosphoFineTuneMatchesCarafe()
        {
            string value = Environment.GetEnvironmentVariable(PHOSPHO_REFERENCE_VARIABLE);
            if (string.IsNullOrEmpty(value))
                Assert.Inconclusive(@"Set {0} to a Carafe -mode phosphorylation library folder.", PHOSPHO_REFERENCE_VARIABLE);
            var folders = value.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(Path.GetFullPath).ToArray();
            foreach (string folder in folders)
            {
                TestData.RequireFiles(folder, CarafeTrainingDirectory.PSM_FILE, CarafeModelDirectory.META_FILE, METRICS_FILE,
                    RT_TEST_FILE, MS2_TEST_FILE);
            }
            var pretrained = PretrainedModels.Open();
            foreach (string folder in folders)
                CompareFineTune(pretrained, folder, ReadsSameRtRows(folder));
        }

        /// <summary>
        /// True where the run's retention times can be compared at all. Carafe 3 trains RT through
        /// whichever network <c>-rt_backend</c> names, and <c>rtfoundation</c> is a different
        /// network with a different held-out split - measured on the lab's phosphorylation run,
        /// 1009 rows where this split gives 997, because that routine does not take the 1000-row
        /// cap. CarafeSharp has no such model, so there is nothing to compare, and comparing the
        /// MS2 half is the point of a phosphorylation run anyway.
        /// </summary>
        private bool ReadsSameRtRows(string folder)
        {
            string parameters = Path.Combine(folder, CarafeReferenceRun.PARAMETERS_FILE);
            if (!File.Exists(parameters))
                return true;
            var text = File.ReadAllText(parameters);
            int at = text.IndexOf(@"-rt_backend", StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                return true;
            string backend = text.Substring(at + @"-rt_backend".Length).TrimStart().Split(' ', '\r', '\n')[0];
            bool same = backend.Length == 0 || string.Equals(backend, @"alphart", StringComparison.OrdinalIgnoreCase);
            if (!same)
                TestContext.WriteLine(@"-rt_backend {0}: RT is not compared, CarafeSharp has no such model", backend);
            return same;
        }

        private void CompareFineTune(PretrainedModels pretrained, string folder, bool compareRt = true)
        {
            // The NCE and instrument Carafe passed ai.py (carafe_log.txt): the run's own from meta.json,
            // and Carafe's default instrument for a run it does not recognize.
            var settings = CarafeReferenceRun.Open(folder).Settings;
            TestContext.WriteLine(@"{0}: NCE {1}, instrument {2}", folder, settings.Nce, settings.Instrument);
            using (var carafeMetrics = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, METRICS_FILE))))
            {
                var ms2Rows = CarafeTrainingDirectory.ReadMs2(folder, settings.Nce, settings.Instrument);
                var rtRows = CarafeTrainingDirectory.ReadRt(folder);
                var rtTest = compareRt ? CheckRtSplit(folder, rtRows) : null;
                var ms2Test = CheckMs2Split(folder, ms2Rows);
                // A phosphorylation-mode folder's tables carry eight columns, and its loss channels
                // are trained, so the model it is compared with must run its modloss branch too.
                bool maskModloss = ms2Rows.Count == 0 ||
                                   ms2Rows[0].FragmentTypes == PeptdeepConstants.NUM_NON_MODLOSS_FRAG_TYPES;
                TestContext.WriteLine(@"Fragment columns: {0}, modloss branch {1}",
                    ms2Rows.Count == 0 ? 0 : ms2Rows[0].FragmentTypes, maskModloss ? @"masked" : @"trained");
                CheckPretrainedScores(pretrained, carafeMetrics.RootElement, rtTest, ms2Test, maskModloss);
                // Nothing below trains RT when its rows were not Carafe's.

                // A subset has intensities only for the held-out spectra, nothing to train on.
                if (!TestData.IsSubset && Environment.GetEnvironmentVariable(FULL_RUN_VARIABLE) == @"1")
                    CheckFullFineTune(pretrained, carafeMetrics.RootElement, rtRows, ms2Rows, maskModloss, compareRt);
            }
        }

        private IReadOnlyList<RtTrainingExample> CheckRtSplit(string folder, IReadOnlyList<RtTrainingExample> rows)
        {
            int testCount = TrainingSplit.TestCount(rows.Count);
            var forms = RtMetrics.CollapseByForm(rows);
            var (_, test) = TrainingSplit.Split(forms.Select(f => f.Peptide.Sequence).ToArray(),
                forms.Select(f => f.Peptide.ModsText).ToArray(), rows.Count - testCount, testCount);
            var ours = test.Select(i => Key(forms[i])).ToArray();
            var theirs = ReadRtTestKeys(Path.Combine(folder, RT_TEST_FILE));
            TestContext.WriteLine(@"RT test rows: ours {0}, Carafe {1}", ours.Length, theirs.Length);
            CollectionAssert.AreEquivalent(theirs, ours, @"RT held-out rows differ from Carafe's");
            return test.Select(i => forms[i]).ToArray();
        }

        private IReadOnlyList<Ms2TrainingExample> CheckMs2Split(string folder, IReadOnlyList<Ms2TrainingExample> rows)
        {
            int testCount = TrainingSplit.TestCount(rows.Count);
            var (_, test) = TrainingSplit.Split(rows.Select(r => r.Sequence).ToArray(),
                rows.Select(r => r.Precursor.Peptide.ModsText).ToArray(), rows.Count - testCount, testCount);
            var testRows = test.Select(i => rows[i]).ToArray();
            // Carafe writes the observed intensities of its test spectra in test-set order.
            var theirs = ReadFragmentValues(Path.Combine(folder, MS2_TEST_FILE));
            var ours = testRows.SelectMany(r => r.Intensities).ToArray();
            TestContext.WriteLine(@"MS2 test spectra: {0}, fragment values ours {1}, Carafe {2}", testRows.Length, ours.Length, theirs.Length);
            Assert.AreEqual(theirs.Length, ours.Length, @"MS2 held-out spectra differ from Carafe's");
            for (int i = 0; i < ours.Length; i++)
                Assert.AreEqual(theirs[i], ours[i], 1e-12, @"MS2 held-out spectra differ from Carafe's at value " + i);
            return testRows;
        }

        private void CheckPretrainedScores(PretrainedModels pretrained, JsonElement carafe,
            IReadOnlyList<RtTrainingExample> rtTest, IReadOnlyList<Ms2TrainingExample> ms2Test, bool maskModloss)
        {
            // A run whose RT rows are not Carafe's passes none here: see ReadsSameRtRows.
            if (rtTest != null)
            {
                using (var rt = RtModel.FromPretrained(pretrained, TestData.ComparisonDevice))
                {
                    var score = RtMetrics.Evaluate(rt, rtTest);
                    var expected = carafe.GetProperty(@"rt").GetProperty(@"pretrained");
                    TestContext.WriteLine(@"RT pretrained: ours {0}; Carafe R2 {1:F6}, median |error| {2:F6}", score,
                        expected.GetProperty(@"r2").GetDouble(), expected.GetProperty(@"mae_normalized").GetDouble());
                    Assert.AreEqual(expected.GetProperty(@"r2").GetDouble(), score.R2, PRETRAINED_METRIC_TOLERANCE);
                    Assert.AreEqual(expected.GetProperty(@"mae_normalized").GetDouble(), score.MedianAbsoluteError, PRETRAINED_METRIC_TOLERANCE);
                }
            }
            using (var ms2 = Ms2Model.FromPretrained(pretrained, TestData.ComparisonDevice, maskModloss))
            {
                var score = Ms2Metrics.Evaluate(ms2, ms2Test);
                var expected = carafe.GetProperty(@"ms2").GetProperty(@"pretrained");
                TestContext.WriteLine(@"MS2 pretrained: ours {0}; Carafe {1}", score, Describe(expected));
                AssertMs2(expected, score, PRETRAINED_METRIC_TOLERANCE);
            }
        }

        private void CheckFullFineTune(PretrainedModels pretrained, JsonElement carafe,
            IReadOnlyList<RtTrainingExample> rtRows, IReadOnlyList<Ms2TrainingExample> ms2Rows, bool maskModloss, bool compareRt)
        {
            string output = Path.Combine(Path.GetTempPath(), @"CarafeSharpFineTune_" + Guid.NewGuid().ToString(@"N"));
            try
            {
                var options = new FineTuneOptions { Device = TestData.ComparisonDevice, MaskModloss = maskModloss };
                var result = FineTuneRun.Run(rtRows, ms2Rows, pretrained, options, output, TestContext.WriteLine);
                var expectedRt = carafe.GetProperty(@"rt").GetProperty(@"finetuned");
                var expectedMs2 = carafe.GetProperty(@"ms2").GetProperty(@"finetuned");
                TestContext.WriteLine(@"RT fine-tuned: ours {0} in {1:F0} s; Carafe R2 {2:F6}{3}", result.RtFineTuned,
                    result.RtElapsed.TotalSeconds, expectedRt.GetProperty(@"r2").GetDouble(),
                    compareRt ? string.Empty : @" (a different RT network, not compared)");
                TestContext.WriteLine(@"MS2 fine-tuned: ours {0} in {1:F0} s; Carafe {2}", result.Ms2FineTuned,
                    result.Ms2Elapsed.TotalSeconds, Describe(expectedMs2));
                if (compareRt)
                    Assert.AreEqual(expectedRt.GetProperty(@"r2").GetDouble(), result.RtFineTuned.R2, FINETUNED_RT_R2_TOLERANCE);
                AssertMs2(expectedMs2, result.Ms2FineTuned, FINETUNED_MS2_TOLERANCE);
                Assert.IsTrue(result.UseFineTunedMs2);
                Assert.IsTrue(File.Exists(Path.Combine(output, FineTuneRun.MS2_MODEL_FILE)));
                // The saved weights reload and predict as the trained model did.
                using (var reloaded = Ms2Model.FromSafetensors(Path.Combine(output, FineTuneRun.MS2_MODEL_FILE), TestData.ComparisonDevice))
                    Assert.AreEqual(result.Ms2FineTuned.Cos, Ms2Metrics.Evaluate(reloaded, CheckMs2SplitQuiet(ms2Rows)).Cos, 1e-6);
            }
            finally
            {
                if (Directory.Exists(output))
                    Directory.Delete(output, true);
            }
        }

        private static IReadOnlyList<Ms2TrainingExample> CheckMs2SplitQuiet(IReadOnlyList<Ms2TrainingExample> rows)
        {
            int testCount = TrainingSplit.TestCount(rows.Count);
            var (_, test) = TrainingSplit.Split(rows.Select(r => r.Sequence).ToArray(),
                rows.Select(r => r.Precursor.Peptide.ModsText).ToArray(), rows.Count - testCount, testCount);
            return test.Select(i => rows[i]).ToArray();
        }

        private static void AssertMs2(JsonElement expected, Ms2MetricSummary actual, double tolerance)
        {
            Assert.AreEqual(expected.GetProperty(@"pcc").GetDouble(), actual.Pcc, tolerance, @"PCC");
            Assert.AreEqual(expected.GetProperty(@"cos").GetDouble(), actual.Cos, tolerance, @"COS");
            Assert.AreEqual(expected.GetProperty(@"sa").GetDouble(), actual.Sa, tolerance, @"SA");
            Assert.AreEqual(expected.GetProperty(@"spc").GetDouble(), actual.Spc, tolerance, @"SPC");
        }

        private static string Describe(JsonElement metrics)
        {
            return string.Format(CultureInfo.InvariantCulture, @"PCC {0:F4}, COS {1:F4}, SA {2:F4}, SPC {3:F4}",
                metrics.GetProperty(@"pcc").GetDouble(), metrics.GetProperty(@"cos").GetDouble(),
                metrics.GetProperty(@"sa").GetDouble(), metrics.GetProperty(@"spc").GetDouble());
        }

        private static string Key(RtTrainingExample example)
        {
            return example.Peptide.Sequence + @"|" + example.Peptide.ModsText + @"|" + example.Peptide.ModSitesText;
        }

        private static string[] ReadRtTestKeys(string path)
        {
            var lines = File.ReadAllLines(path);
            var header = lines[0].Split('\t').ToList();
            int sequence = header.IndexOf(@"sequence"), mods = header.IndexOf(@"mods"), sites = header.IndexOf(@"mod_sites");
            return lines.Skip(1).Where(l => l.Length > 0).Select(l => l.Split('\t'))
                .Select(f => f[sequence] + @"|" + (mods < f.Length ? f[mods] : string.Empty) + @"|" + (sites < f.Length ? f[sites] : string.Empty))
                .ToArray();
        }

        /// <summary>
        /// Every value of a Carafe fragment table, row by row. The width is the header's, because a
        /// phosphorylation-mode run writes the four H3PO4 loss columns beside the lossless four.
        /// </summary>
        private static double[] ReadFragmentValues(string path)
        {
            var lines = File.ReadAllLines(path);
            int columns = lines.Length == 0 ? Ms2TrainingExample.FRAGMENT_TYPES : lines[0].Split('\t').Length;
            return lines.Skip(1).Where(l => l.Length > 0)
                .SelectMany(l => l.Split('\t').Take(columns))
                .Select(v => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
        }
    }
}

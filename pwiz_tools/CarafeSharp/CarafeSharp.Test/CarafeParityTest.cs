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
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.CarafeSharp.Core;
using pwiz.CarafeSharp.IO;
using pwiz.CarafeSharp.Models;

namespace pwiz.CarafeSharp.Test
{
    /// <summary>
    /// Compares CarafeSharp's predictions with the ones Carafe itself wrote for the same
    /// precursors, from Carafe library-generation output folders: the <c>0_ms2_df</c> input
    /// frame (sequence, mods, charge, NCE, instrument, fragment row range) and the
    /// <c>0_ms2_pred</c> and <c>0_rt_pred</c> outputs of Carafe's Python.
    ///
    /// Two kinds of folder (<see cref="TestData"/> finds them): libraries predicted with the
    /// generic pretrained models (Carafe's <c>osprey_initial_library</c>,
    /// <c>CARAFESHARP_CARAFE_REFERENCE</c>), and libraries predicted after fine-tuning
    /// (<c>osprey_new_library</c>, which also holds the fine-tuned <c>ms2_model.pt</c> and
    /// <c>rt_model.pt</c>, <c>CARAFESHARP_CARAFE_FINETUNED</c>).
    /// </summary>
    [TestClass]
    public class CarafeParityTest
    {
        private const string MS2_FRAME_FILE = @"0_ms2_df.parquet";
        private const string MS2_PREDICTION_FILE = @"0_ms2_pred.parquet";
        private const string RT_PREDICTION_FILE = @"0_rt_pred.parquet";
        private const string MS2_MODEL_FILE = @"ms2_model.pt";
        private const string RT_MODEL_FILE = @"rt_model.pt";

        /// <summary>Precursors compared per folder, spread evenly over the file.</summary>
        private const int SAMPLE_SIZE = 4000;

        // Measured against Carafe 2.2.0 (torch 2.5.1 on CUDA) from libtorch 2.10.0 on the CPU:
        // MS2 max 2.6e-6, 99.9th percentile 8.9e-7; RT 2.4e-7; iRT 3.5e-5. Limits allow ~5x.
        private const double MS2_MAX_DIFF = 1.5e-5;

        /// <summary>
        /// What a Carafe 3 run agrees to, which is looser than the pinned Carafe 2.2.0 references.
        /// Measured on the SEA-AD data, 2026-12-31: its GENERAL-mode run differs by 1.284E-004 and
        /// its phosphorylation run by 2.388E-004, where the 2.2.0 references meet 1.5E-005. The
        /// general-mode run is the control, and it says the neutral-loss branch is not the cause:
        /// the loss columns differ no more than the lossless ones (worst lossless 1.244E-004,
        /// worst loss 2.388E-004, over eight columns instead of four). CarafeSharp predicts
        /// through libtorch 2.10 and Carafe through torch 2.5.1, whose CPU kernels round
        /// differently. These bounds are for a comparison with a Carafe 3 run only; the pinned
        /// references keep the tight ones.
        /// </summary>
        private const double CARAFE3_MS2_MAX_DIFF = 5e-4;
        private const double CARAFE3_MS2_P999_DIFF = 5e-5;
        private const double MS2_P999_DIFF = 5e-6;
        private const double RT_MAX_DIFF = 2e-6;
        private const double IRT_MAX_DIFF = 5e-4;

        // GPU limits (GpuParity), per dataset: the CPU limits, except where a measured GPU residual remains.
        // Measured 2026-11-04 on an RTX 4000 Ada (driver 596.71), libtorch 2.10.0 CUDA, TF32 off (TorchDevice),
        // largest |diff| from Carafe over the folders: Stellar RT 1.55e-6, iRT 2.7e-4; Astral RT 2.34e-6, iRT 3.9e-4;
        // MS2 at most 6.1e-6 (99.9th pct 9.5e-7). Only Astral RT is beyond its CPU limit, pinned at about 1.25x: the
        // GPU's float32 kernels accumulate in another order than the CPU's. With TF32 on, RT was 1.0e-4 to 1.3e-4.
        private static readonly GpuPins STELLAR_GPU = new GpuPins(RT_MAX_DIFF, IRT_MAX_DIFF);
        private static readonly GpuPins ASTRAL_GPU = new GpuPins(3e-6, IRT_MAX_DIFF);

        public TestContext TestContext { get; set; }

        [TestMethod, TestCategory(TestData.FULL_PARITY_CATEGORY)]
        public void TestPredictionsMatchCarafe()
        {
            ComparePredictions(TestData.PretrainedLibraries, TestData.FineTunedLibraries, STELLAR_GPU);
        }

        /// <summary>
        /// The pretrained comparison on the committed subset, with no download. The subset keeps no
        /// fine-tuned models, so the fine-tuned comparison needs the full package.
        /// </summary>
        [TestMethod]
        public void TestPretrainedPredictionsMatchCarafeSubset()
        {
            using (TestData.UseSubset(TestContext, LibraryParityTest.SUBSET_ZIP))
                ComparePredictions(TestData.PretrainedLibraries, null, STELLAR_GPU);
        }

        [TestMethod, TestCategory(TestData.ASTRAL_CATEGORY)]
        public void TestAstralPredictionsMatchCarafe()
        {
            ComparePredictions(TestData.AstralPretrainedLibraries, TestData.AstralFineTunedLibraries, ASTRAL_GPU);
        }

        /// <summary>Compares the pretrained folders, and the fine-tuned ones unless <paramref name="finetunedItem"/> is null.</summary>
        private void ComparePredictions(TestData.Item pretrainedItem, TestData.Item finetunedItem, GpuPins gpuPins)
        {
            TestData.InconclusiveUnlessAvailable(new[] { pretrainedItem, finetunedItem }.Where(i => i != null).ToArray());
            var pretrainedDirs = pretrainedItem.Resolve();
            var finetunedDirs = finetunedItem != null ? finetunedItem.Resolve() : Array.Empty<string>();
            foreach (string folder in pretrainedDirs)
                TestData.RequireFiles(folder, MS2_FRAME_FILE, MS2_PREDICTION_FILE, RT_PREDICTION_FILE);
            foreach (string folder in finetunedDirs)
                TestData.RequireFiles(folder, MS2_FRAME_FILE, MS2_PREDICTION_FILE, RT_PREDICTION_FILE, MS2_MODEL_FILE, RT_MODEL_FILE);

            var device = TestData.ComparisonDevice;
            TestContext.WriteLine(@"Predicting on {0}", device);
            GpuParity.DiscardPendingSaves();
            if (pretrainedDirs.Count > 0)
            {
                var pretrained = PretrainedModels.Open();
                using (var ms2 = Ms2Model.FromPretrained(pretrained, device))
                using (var rt = RtModel.FromPretrained(pretrained, device))
                {
                    foreach (string folder in pretrainedDirs)
                        CompareFolder(@"pretrained " + folder, folder, ms2, rt, true, gpuPins);
                }
            }
            foreach (string folder in finetunedDirs)
            {
                // Carafe uses its fine-tuned MS2 model only when it beats the pretrained one on
                // all four test metrics; these reference folders record that it did.
                using (var ms2 = Ms2Model.FromPthFile(Path.Combine(folder, MS2_MODEL_FILE), device))
                using (var rt = RtModel.FromPthFile(Path.Combine(folder, RT_MODEL_FILE), device))
                    CompareFolder(@"fine-tuned " + folder, folder, ms2, rt, false, gpuPins);
            }
            GpuParity.SavePending(TestContext);
        }

        /// <summary>The four lossless fragment columns every Carafe run writes.</summary>
        private static readonly string[] LOSSLESS_COLUMNS =
            PeptdeepConstants.CHARGED_FRAG_TYPES.Take(PeptdeepConstants.NUM_NON_MODLOSS_FRAG_TYPES).ToArray();

        /// <summary>
        /// The library a Carafe <c>-mode phosphorylation</c> run predicted, against CarafeSharp
        /// predicting from that run's own fine-tuned weights: the same model, the same peptide forms
        /// and the same NCE and instrument, over all eight columns. With the training comparison in
        /// <see cref="CarafeFineTuneParityTest.TestPhosphoFineTuneMatchesCarafe"/>, this closes the
        /// loop - the model CarafeSharp trains matches Carafe's, and what it predicts from one does
        /// too, so the libraries are the same library.
        /// RT is not compared: the run's model is Carafe's RT foundation network, which CarafeSharp
        /// has no loader for and no equivalent of.
        /// </summary>
        [TestMethod, TestCategory(TestData.FULL_PARITY_CATEGORY)]
        public void TestPhosphoPredictionMatchesCarafe()
        {
            string value = Environment.GetEnvironmentVariable(CarafeFineTuneParityTest.PHOSPHO_REFERENCE_VARIABLE);
            if (string.IsNullOrEmpty(value))
            {
                Assert.Inconclusive(@"Set {0} to a Carafe -mode phosphorylation library folder.",
                    CarafeFineTuneParityTest.PHOSPHO_REFERENCE_VARIABLE);
            }
            var folders = value.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(Path.GetFullPath).ToArray();
            foreach (string folder in folders)
                TestData.RequireFiles(folder, MS2_FRAME_FILE, MS2_PREDICTION_FILE, MS2_MODEL_FILE);
            var device = TestData.ComparisonDevice;
            TestContext.WriteLine(@"Predicting on {0}", device);
            GpuParity.DiscardPendingSaves();
            foreach (string folder in folders)
            {
                // The run's own width: a general-mode Carafe 3 run reads here too, as the control
                // that says whether a difference is the neutral-loss branch or the Carafe version.
                string predictionPath = Path.Combine(folder, MS2_PREDICTION_FILE);
                var names = ParquetColumns.ReadColumnNames(predictionPath);
                var columnNames = names.Contains(PeptdeepConstants.CHARGED_FRAG_TYPES[PeptdeepConstants.NUM_NON_MODLOSS_FRAG_TYPES])
                    ? PeptdeepConstants.CHARGED_FRAG_TYPES
                    : LOSSLESS_COLUMNS;
                TestContext.WriteLine(@"{0}: {1} fragment columns", folder, columnNames.Length);
                using (var ms2 = Ms2Model.FromPthFile(Path.Combine(folder, MS2_MODEL_FILE), device,
                           columnNames.Length == PeptdeepConstants.NUM_NON_MODLOSS_FRAG_TYPES))
                {
                    var frame = ParquetColumns.Read(Path.Combine(folder, MS2_FRAME_FILE),
                        @"sequence", @"charge", @"mods", @"mod_sites", @"instrument", @"nce", @"frag_start_idx");
                    var predicted = ParquetColumns.Read(predictionPath, columnNames);
                    CompareMs2(@"phospho " + folder, GpuParity.Key(folder, @"ms2-phospho"), ms2, frame, predicted, columnNames,
                        CARAFE3_MS2_MAX_DIFF, CARAFE3_MS2_P999_DIFF);
                }
            }
            GpuParity.SavePending(TestContext);
        }

        private void CompareFolder(string label, string folder, Ms2Model ms2, RtModel rt, bool compareIrt, GpuPins gpuPins)
        {
            var frame = ParquetColumns.Read(Path.Combine(folder, MS2_FRAME_FILE),
                @"sequence", @"charge", @"mods", @"mod_sites", @"instrument", @"nce", @"frag_start_idx");
            var predicted = ParquetColumns.Read(Path.Combine(folder, MS2_PREDICTION_FILE),
                @"b_z1", @"b_z2", @"y_z1", @"y_z2");
            CompareMs2(label, GpuParity.Key(folder, @"ms2"), ms2, frame, predicted, LOSSLESS_COLUMNS);
            CompareRt(label, GpuParity.Key(folder, @"rt"), rt, Path.Combine(folder, RT_PREDICTION_FILE), compareIrt, gpuPins);
        }

        private void CompareMs2(string label, string key, Ms2Model model, ParquetColumns frame, ParquetColumns predicted,
            string[] columnNames, double maxDiff = MS2_MAX_DIFF, double p999Diff = MS2_P999_DIFF)
        {
            int[] rows = SampleRows(frame.RowCount);
            string[] sequences = frame.Get<string>(@"sequence");
            int[] charges = frame.Get<int>(@"charge");
            string[] mods = frame.Get<string>(@"mods");
            string[] sites = frame.Get<string>(@"mod_sites");
            string[] instruments = frame.Get<string>(@"instrument");
            double[] nces = frame.Get<double>(@"nce");
            long[] starts = frame.Get<long>(@"frag_start_idx");
            var columns = columnNames.Select(c => predicted.Get<float>(c)).ToArray();

            var requests = rows.Select(r => new Ms2Request(
                new PrecursorForm(PeptideForm.FromAlphabase(sequences[r], mods[r], sites[r]), charges[r]),
                nces[r], instruments[r])).ToArray();
            var ours = model.Predict(requests);
            if (GpuParity.IsGpu)
                GpuParity.AssertRepeatable(TestContext, label + @" MS2", key, Flatten(ours, columns.Length), Flatten(model.Predict(requests), columns.Length));

            var differences = new List<double>();
            // The worst value of each column on its own, so a comparison that only the neutral-loss
            // columns fail is told apart from one the whole model fails.
            var columnMax = new double[columns.Length];
            // And each kind of precursor on its own: only a phosphopeptide has a neutral loss to
            // predict, so a loss branch that is wrong shows up in that class alone. The other class
            // is every precursor without a phospho, Carbamidomethyl ones included - not "unmodified".
            var byClass = new[] { new ClassDifferences(@"without phospho"), new ClassDifferences(@"with phospho") };
            int cutoffFlips = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                var prediction = ours[i];
                var precursorClass = byClass[IsPhospho(mods[rows[i]]) ? 1 : 0];
                precursorClass.Precursors++;
                for (int row = 0; row < prediction.RowCount; row++)
                {
                    for (int col = 0; col < columns.Length; col++)
                    {
                        float theirs = columns[col][starts[rows[i]] + row];
                        float mine = prediction.Get(row, col);
                        columnMax[col] = Math.Max(columnMax[col], Math.Abs(theirs - mine));
                        precursorClass.Add(col, columnNames.Length, Math.Abs(theirs - mine));
                        // A value within rounding of the 1e-4 cutoff can land on either side of it.
                        if ((theirs == 0) != (mine == 0) && Math.Max(theirs, mine) < 2 * PeptdeepConstants.MIN_INTENSITY)
                        {
                            cutoffFlips++;
                            continue;
                        }
                        differences.Add(Math.Abs(theirs - mine));
                    }
                }
            }
            differences.Sort();
            double max = differences[differences.Count - 1];
            double p999 = differences[(int)(differences.Count * 0.999)];
            TestContext.WriteLine(@"{0} MS2: {1} precursors, {2} fragment values, max |diff| {3:E3}, 99.9th pct {4:E3}, cutoff flips {5}",
                label, rows.Length, differences.Count, max, p999, cutoffFlips);
            TestContext.WriteLine(@"{0} MS2 by column: {1}", label,
                string.Join(@", ", columnNames.Select((c, i) => string.Format(@"{0} {1:E3}", c, columnMax[i]))));
            foreach (var precursorClass in byClass)
                TestContext.WriteLine(@"{0} MS2 {1}", label, precursorClass);
            Assert.IsTrue(max < maxDiff, label + @" MS2 max |diff| " + max);
            Assert.IsTrue(p999 < p999Diff, label + @" MS2 99.9th percentile |diff| " + p999);
            Assert.IsTrue(cutoffFlips <= differences.Count / 10000, label + @" MS2 cutoff flips " + cutoffFlips);
        }

        private void CompareRt(string label, string key, RtModel model, string rtPath, bool compareIrt, GpuPins gpuPins)
        {
            var reference = ParquetColumns.Read(rtPath, @"sequence", @"mods", @"mod_sites", @"rt_pred", @"irt_pred");
            int[] rows = SampleRows(reference.RowCount);
            string[] sequences = reference.Get<string>(@"sequence");
            string[] mods = reference.Get<string>(@"mods");
            string[] sites = reference.Get<string>(@"mod_sites");
            double[] rtPred = reference.Get<double>(@"rt_pred");
            double[] irtPred = reference.Get<double>(@"irt_pred");
            var peptides = rows.Select(r => PeptideForm.FromAlphabase(sequences[r], mods[r], sites[r])).ToArray();
            double[] ours = model.Predict(peptides);
            if (GpuParity.IsGpu)
                GpuParity.AssertRepeatable(TestContext, label + @" RT", key, ours, model.Predict(peptides));
            var irt = model.FitIrtCalibration();
            double maxRt = 0, maxIrt = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                maxRt = Math.Max(maxRt, Math.Abs(ours[i] - rtPred[rows[i]]));
                maxIrt = Math.Max(maxIrt, Math.Abs(ours[i] * irt.Slope + irt.Intercept - irtPred[rows[i]]));
            }
            TestContext.WriteLine(@"{0} RT: {1} peptides, max |diff| rt_norm {2:E3}, iRT {3:E3}", label, rows.Length, maxRt, maxIrt);
            GpuParity.AssertBelow(TestContext, label, @"RT", maxRt, RT_MAX_DIFF, gpuPins.Rt, @"rt_norm");
            if (compareIrt)
                GpuParity.AssertBelow(TestContext, label, @"iRT", maxIrt, IRT_MAX_DIFF, gpuPins.Irt);
        }

        /// <summary>
        /// True where the precursor carries a phosphorylation, the only modification of Carafe's
        /// whose fragments have a neutral loss to predict.
        /// </summary>
        private static bool IsPhospho(string mods)
        {
            return mods != null && mods.IndexOf(@"Phospho", StringComparison.Ordinal) >= 0;
        }

        /// <summary>One kind of precursor's worst and typical disagreement, lossless and loss apart.</summary>
        private sealed class ClassDifferences
        {
            private readonly List<double> _lossless = new List<double>();
            private readonly List<double> _loss = new List<double>();

            public ClassDifferences(string name)
            {
                Name = name;
            }

            public string Name { get; }

            public int Precursors { get; set; }

            public void Add(int column, int columnCount, double difference)
            {
                bool loss = columnCount > PeptdeepConstants.NUM_NON_MODLOSS_FRAG_TYPES &&
                            column >= PeptdeepConstants.NUM_NON_MODLOSS_FRAG_TYPES;
                (loss ? _loss : _lossless).Add(difference);
            }

            public override string ToString()
            {
                return string.Format(@"{0}: {1} precursors, lossless {2}{3}", Name, Precursors, Describe(_lossless),
                    _loss.Count == 0 ? string.Empty : @", loss " + Describe(_loss));
            }

            private static string Describe(IReadOnlyCollection<double> values)
            {
                if (values.Count == 0)
                    return @"none";
                var sorted = values.OrderBy(v => v).ToArray();
                double p999 = sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * 0.999))];
                return string.Format(@"{0} values, max {1:E3}, 99.9th pct {2:E3}", sorted.Length, sorted[sorted.Length - 1], p999);
            }
        }

        private static int[] SampleRows(int count)
        {
            int step = Math.Max(1, count / SAMPLE_SIZE);
            return Enumerable.Range(0, count / step).Select(i => i * step).ToArray();
        }

        /// <summary>Every predicted value, in order, for the bit-for-bit repeat check.</summary>
        private static double[] Flatten(IEnumerable<Ms2Prediction> predictions, int columns)
        {
            var values = new List<double>();
            foreach (var prediction in predictions)
            {
                for (int row = 0; row < prediction.RowCount; row++)
                {
                    for (int col = 0; col < columns; col++)
                        values.Add(prediction.Get(row, col));
                }
            }
            return values.ToArray();
        }

        /// <summary>The pinned GPU limits of one dataset's prediction comparisons (<see cref="GpuParity"/>).</summary>
        private sealed class GpuPins
        {
            public GpuPins(double rt, double irt)
            {
                Rt = rt;
                Irt = irt;
            }

            public double Rt { get; }
            public double Irt { get; }
        }
    }
}

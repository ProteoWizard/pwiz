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
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.CarafeSharp.Core;
using pwiz.CarafeSharp.IO;
using pwiz.CarafeSharp.Models;
using pwiz.CarafeSharp.Training;
using static TorchSharp.torch;

namespace pwiz.CarafeSharp.Test
{
    /// <summary>
    /// Fine-tunes Chronologer on the retention times a Carafe run measured, and scores it against the
    /// same held-out peptides Carafe scored its own RT model on. Both predictions are then compared
    /// with the observed retention time, which is what makes this a fair reading rather than a
    /// difference between two models with no truth to judge them by.
    ///
    /// Carafe's <c>rt_train_data.tsv</c> is the whole pool it split internally, so the rows of
    /// <c>rt_test.tsv</c> are in it and are removed here; training on them would score Chronologer on
    /// peptides it had already seen while Carafe's numbers are held out.
    ///
    /// A diagnostic, not a gate: it needs a Carafe run, and it writes a table to compare outside the
    /// test pass. It runs only when <see cref="OUTPUT_VARIABLE"/> names a file to write.
    /// </summary>
    [TestClass]
    public class ChronologerRtFineTuneTest
    {
        public const string OUTPUT_VARIABLE = @"CARAFESHARP_RT_FINETUNE_OUT";

        /// <summary>Where to write the fine-tuned model's predictions of the run's own library, to compare with Carafe's.</summary>
        public const string PREDICTION_VARIABLE = @"CARAFESHARP_RT_PREDICT_OUT";

        private const string TEST_FILE = @"rt_test.tsv";
        private const string TRAIN_FILE = @"rt_train_data.tsv";
        private const string PREDICTION_FILE = @"0_rt_pred.parquet";
        private const int SAMPLE_STEP = 8;

        public TestContext TestContext { get; set; }

        [TestMethod]
        public void TestFineTunedChronologerAgainstCarafe()
        {
            string output = Environment.GetEnvironmentVariable(OUTPUT_VARIABLE);
            if (string.IsNullOrEmpty(output))
                Assert.Inconclusive(@"Set {0} to the file to write.", OUTPUT_VARIABLE);
            string value = Environment.GetEnvironmentVariable(CarafeFineTuneParityTest.PHOSPHO_REFERENCE_VARIABLE);
            if (string.IsNullOrEmpty(value))
                Assert.Inconclusive(@"Set {0} to a Carafe library folder.", CarafeFineTuneParityTest.PHOSPHO_REFERENCE_VARIABLE);
            string folder = Path.GetFullPath(value.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)[0]);

            var test = ReadTestRows(Path.Combine(folder, TEST_FILE));
            var held = new HashSet<string>(test.Select(r => Key(r.Peptide)));
            var pool = CarafeTrainingDirectory.ReadRt(folder);
            var train = pool.Where(r => !held.Contains(Key(r.Peptide))).ToArray();
            TestContext.WriteLine(@"{0}: pool {1}, held out {2}, training on {3}", folder, pool.Count, test.Count, train.Length);
            Assert.AreNotEqual(0, train.Length);

            manual_seed(5);
            var files = ChronologerFiles.Open();
            using (var model = ChronologerModel.FromFiles(files, TestData.ComparisonDevice))
            {
                // The production path: fit the hydrophobic index to normalized RT, rescale, then train.
                var trainPeptides = train.Select(r => r.Peptide).ToArray();
                var (slope, intercept) = FitLine(model.Predict(trainPeptides), train.Select(r => r.RtNorm).ToArray());
                TestContext.WriteLine(@"hydrophobic index to normalized RT: {0:R} * hi + {1:R}", slope, intercept);
                model.RescaleToNormalizedRt(slope, intercept);

                var testRows = test.Select(r => new RtTrainingExample(r.Peptide, r.RtNorm)).ToArray();
                var before = RtMetrics.Evaluate(p => model.Predict(p), testRows);
                var encodedTrain = ChronologerTrainingExample.Encode(model, train);
                var encodedTest = ChronologerTrainingExample.Encode(model, testRows);
                var settings = FineTuneSettings.RtDefaults();
                var history = ModelFineTuner.TrainChronologer(model, encodedTrain, encodedTest, settings,
                    settings.BatchSize, new NumpyRandomState(5), m => TestContext.WriteLine(m));
                TestContext.WriteLine(@"loss {0:R} -> {1:R} over {2} epochs",
                    history.First().TrainLoss, history.Last().TrainLoss, history.Count);

                var after = RtMetrics.Evaluate(p => model.Predict(p), testRows);
                TestContext.WriteLine(@"CarafeSharp Chronologer on the held-out rows: R2 {0:F4} -> {1:F4}, median |error| {2:R} -> {3:R} (normalized RT)",
                    before.R2, after.R2, before.MedianAbsoluteError, after.MedianAbsoluteError);

                double[] ours = model.Predict(test.Select(r => r.Peptide).ToArray());
                using (var writer = new StreamWriter(output))
                {
                    writer.NewLine = "\n";
                    writer.WriteLine(string.Join("\t", @"sequence", @"mods", @"phospho", @"observed_rt", @"observed_rt_norm",
                        @"carafe_rt_norm", @"chronologer_rt_norm"));
                    for (int i = 0; i < test.Count; i++)
                    {
                        var row = test[i];
                        writer.WriteLine(string.Join("\t", row.Sequence, row.Mods, row.Mods.Contains(@"Phospho") ? 1 : 0,
                            row.Rt.ToString(@"R", CultureInfo.InvariantCulture),
                            row.RtNorm.ToString(@"R", CultureInfo.InvariantCulture),
                            row.CarafeRtNorm.ToString(@"R", CultureInfo.InvariantCulture),
                            ours[i].ToString(@"R", CultureInfo.InvariantCulture)));
                    }
                }
                TestContext.WriteLine(@"Wrote {0}", output);

                string predictions = Environment.GetEnvironmentVariable(PREDICTION_VARIABLE);
                if (!string.IsNullOrEmpty(predictions))
                    WritePredictions(model, folder, predictions);
            }
        }

        /// <summary>
        /// The rows of Carafe's RT test table, each as its whole list of fields. A row can span more
        /// than one line: the table carries its <c>_aa_indices</c> as the text numpy prints, and numpy
        /// wraps a long array over several lines, splitting that field and the row with it. Lines are
        /// joined until a row is whole, the broken field's halves back together.
        /// </summary>
        private static IEnumerable<string[]> LogicalRows(IEnumerable<string> lines, int columns)
        {
            List<string> pending = null;
            foreach (string line in lines)
            {
                var fields = line.Split('\t');
                if (pending == null)
                    pending = fields.ToList();
                else
                {
                    pending[pending.Count - 1] += @" " + fields[0];
                    pending.AddRange(fields.Skip(1));
                }
                if (pending.Count < columns)
                    continue;
                yield return pending.ToArray();
                pending = null;
            }
            Assert.IsNull(pending, @"the table ends in an unfinished row");
        }

        /// <summary>
        /// The fine-tuned model's retention times for the forms the run predicted a library for, in
        /// minutes beside Carafe's own, so the two can be compared without fitting anything: the model
        /// predicts the normalized retention time its training table used, and that table's own
        /// <c>rt</c> and <c>rt_norm</c> give the minutes it stands for. Carafe's column is already
        /// minutes. Every <see cref="SAMPLE_STEP"/>th form, which is thousands of them.
        /// </summary>
        private void WritePredictions(ChronologerModel model, string folder, string path)
        {
            double scale = ReadRtScale(Path.Combine(folder, TRAIN_FILE));
            var table = ParquetColumns.Read(Path.Combine(folder, PREDICTION_FILE),
                @"sequence", @"mods", @"mod_sites", @"rt_pred");
            string[] sequences = table.Get<string>(@"sequence");
            string[] mods = table.Get<string>(@"mods");
            string[] sites = table.Get<string>(@"mod_sites");
            double[] carafe = table.Get<double>(@"rt_pred");
            var rows = Enumerable.Range(0, table.RowCount).Where(i => i % SAMPLE_STEP == 0).ToArray();
            var forms = rows.Select(i => PeptideForm.FromAlphabase(sequences[i], mods[i], sites[i])).ToArray();
            double[] ours = model.Predict(forms);
            TestContext.WriteLine(@"{0} of {1} forms, normalized RT x {2:R} minutes", forms.Length, table.RowCount, scale);
            using (var writer = new StreamWriter(path))
            {
                writer.NewLine = "\n";
                writer.WriteLine(string.Join("\t", @"sequence", @"mods", @"phospho", @"carafe_rt", @"chronologer_rt"));
                for (int i = 0; i < rows.Length; i++)
                {
                    string mod = mods[rows[i]] ?? string.Empty;
                    writer.WriteLine(string.Join("\t", sequences[rows[i]], mod, mod.Contains(@"Phospho") ? 1 : 0,
                        carafe[rows[i]].ToString(@"R", CultureInfo.InvariantCulture),
                        (ours[i] * scale).ToString(@"R", CultureInfo.InvariantCulture)));
                }
            }
            TestContext.WriteLine(@"Wrote {0}", path);
        }

        /// <summary>The minutes one unit of a training table's normalized retention time stands for.</summary>
        private static double ReadRtScale(string path)
        {
            var lines = File.ReadAllLines(path);
            var header = lines[0].Split('\t');
            int rt = Array.IndexOf(header, @"rt"), rtNorm = Array.IndexOf(header, @"rt_norm");
            Assert.IsTrue(rt >= 0 && rtNorm >= 0, @"rt and rt_norm are not both columns of " + path);
            foreach (string line in lines.Skip(1).Where(l => l.Length > 0))
            {
                var fields = line.Split('\t');
                double norm = double.Parse(fields[rtNorm], NumberStyles.Float, CultureInfo.InvariantCulture);
                if (norm > 0)
                    return double.Parse(fields[rt], NumberStyles.Float, CultureInfo.InvariantCulture) / norm;
            }
            throw new InvalidDataException(@"No positive rt_norm in " + path);
        }

        /// <summary>The least-squares line from x to y, as the fine-tuning run fits it.</summary>
        private static (double Slope, double Intercept) FitLine(IReadOnlyList<double> x, IReadOnlyList<double> y)
        {
            double meanX = x.Average(), meanY = y.Average();
            double sxy = 0, sxx = 0;
            for (int i = 0; i < x.Count; i++)
            {
                double dx = x[i] - meanX;
                sxy += dx * (y[i] - meanY);
                sxx += dx * dx;
            }
            return (sxy / sxx, meanY - sxy / sxx * meanX);
        }

        private static string Key(PeptideForm form)
        {
            return form.ToString();
        }

        /// <summary>A row of Carafe's held-out RT table: the peptide, what was measured, and what Carafe predicted.</summary>
        private sealed class TestRow
        {
            public PeptideForm Peptide;
            public string Sequence;
            public string Mods;
            public double Rt;
            public double RtNorm;
            public double CarafeRtNorm;
        }

        private static IReadOnlyList<TestRow> ReadTestRows(string path)
        {
            var lines = File.ReadAllLines(path);
            var header = lines[0].Split('\t');
            int Column(string name)
            {
                int index = Array.IndexOf(header, name);
                Assert.AreNotEqual(-1, index, name + @" is not a column of " + path);
                return index;
            }
            int sequence = Column(@"sequence"), mods = Column(@"mods"), sites = Column(@"mod_sites"),
                rt = Column(@"rt"), rtNorm = Column(@"rt_norm"), pred = Column(@"rt_pred");
            var rows = new List<TestRow>();
            foreach (var fields in LogicalRows(lines.Skip(1).Where(l => l.Length > 0), header.Length))
            {
                rows.Add(new TestRow
                {
                    Peptide = PeptideForm.FromAlphabase(fields[sequence], fields[mods], fields[sites]),
                    Sequence = fields[sequence],
                    Mods = fields[mods],
                    Rt = double.Parse(fields[rt], NumberStyles.Float, CultureInfo.InvariantCulture),
                    RtNorm = double.Parse(fields[rtNorm], NumberStyles.Float, CultureInfo.InvariantCulture),
                    CarafeRtNorm = double.Parse(fields[pred], NumberStyles.Float, CultureInfo.InvariantCulture),
                });
            }
            return rows;
        }
    }
}

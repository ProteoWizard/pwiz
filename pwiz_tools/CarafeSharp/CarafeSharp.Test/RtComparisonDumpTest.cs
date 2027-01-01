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
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.CarafeSharp.Core;
using pwiz.CarafeSharp.IO;
using pwiz.CarafeSharp.Models;

namespace pwiz.CarafeSharp.Test
{
    /// <summary>
    /// Writes the retention times Carafe and CarafeSharp predict for the same peptide forms, so the
    /// two models can be compared outside the test pass. Carafe's come from a run's
    /// <c>0_rt_pred.parquet</c>; CarafeSharp's are Chronologer's, on its own hydrophobic index and on
    /// the iRT scale its calibration puts that index on.
    ///
    /// This is a diagnostic, not a gate: the two models are unrelated networks trained on different
    /// data, so there is no value to assert. It runs only when
    /// <see cref="OUTPUT_VARIABLE"/> names a file to write.
    /// </summary>
    [TestClass]
    public class RtComparisonDumpTest
    {
        public const string OUTPUT_VARIABLE = @"CARAFESHARP_RT_DUMP_OUT";

        private const string RT_PREDICTION_FILE = @"0_rt_pred.parquet";
        private const int SAMPLE_STEP = 8;

        public TestContext TestContext { get; set; }

        [TestMethod]
        public void TestWriteRtComparison()
        {
            string output = Environment.GetEnvironmentVariable(OUTPUT_VARIABLE);
            if (string.IsNullOrEmpty(output))
                Assert.Inconclusive(@"Set {0} to the file to write.", OUTPUT_VARIABLE);
            string value = Environment.GetEnvironmentVariable(CarafeFineTuneParityTest.PHOSPHO_REFERENCE_VARIABLE);
            if (string.IsNullOrEmpty(value))
                Assert.Inconclusive(@"Set {0} to a Carafe library folder.", CarafeFineTuneParityTest.PHOSPHO_REFERENCE_VARIABLE);
            string folder = Path.GetFullPath(value.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)[0]);

            var table = ParquetColumns.Read(Path.Combine(folder, RT_PREDICTION_FILE),
                @"sequence", @"mods", @"mod_sites", @"rt_pred", @"irt_pred");
            string[] sequences = table.Get<string>(@"sequence");
            string[] mods = table.Get<string>(@"mods");
            string[] sites = table.Get<string>(@"mod_sites");
            double[] rtPred = table.Get<double>(@"rt_pred");
            double[] irtPred = table.Get<double>(@"irt_pred");
            var rows = Enumerable.Range(0, table.RowCount).Where(i => i % SAMPLE_STEP == 0).ToArray();
            var forms = rows.Select(i => PeptideForm.FromAlphabase(sequences[i], mods[i], sites[i])).ToArray();
            TestContext.WriteLine(@"{0}: {1} of {2} forms", folder, forms.Length, table.RowCount);

            var pretrained = PretrainedModels.Open();
            using (var predictor = new ChronologerRtPredictor(ChronologerModel.FromFiles(ChronologerFiles.Open(), TestData.ComparisonDevice),
                       RtModel.FromPretrained(pretrained, TestData.ComparisonDevice)))
            {
                double[] ours = predictor.Predict(forms);
                var irt = predictor.FitIrtCalibration();
                TestContext.WriteLine(@"Chronologer fallbacks: {0}; iRT slope {1:F4}, intercept {2:F4}",
                    predictor.FallbackCount, irt.Slope, irt.Intercept);
                using (var writer = new StreamWriter(output))
                {
                    writer.NewLine = "\n";
                    writer.WriteLine(string.Join("\t", @"sequence", @"mods", @"phospho", @"carafe_rt", @"carafe_irt",
                        @"chronologer_hi", @"chronologer_irt"));
                    for (int i = 0; i < rows.Length; i++)
                    {
                        int row = rows[i];
                        writer.WriteLine(string.Join("\t", sequences[row], mods[row] ?? string.Empty,
                            (mods[row] ?? string.Empty).Contains(@"Phospho") ? 1 : 0,
                            rtPred[row].ToString(@"R", CultureInfo.InvariantCulture),
                            irtPred[row].ToString(@"R", CultureInfo.InvariantCulture),
                            ours[i].ToString(@"R", CultureInfo.InvariantCulture),
                            (ours[i] * irt.Slope + irt.Intercept).ToString(@"R", CultureInfo.InvariantCulture)));
                    }
                }
                TestContext.WriteLine(@"Wrote {0}", output);
            }
        }
    }
}

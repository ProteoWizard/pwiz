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

using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Features.Data;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The ion conversion (Hsu et al. 2025, Table 1): alpha for every instrument and analyzer the
    /// table holds, NaN for a pair it does not, and ions per unit of intensity as injection time /
    /// 1000 / alpha, NaN without an injection time.
    /// </summary>
    [TestClass]
    public class FileIoIonCalibrationTest
    {
        [TestMethod]
        public void TestIonCalibration()
        {
            AssertTable();
            AssertUnknownPairs();
            AssertIonsPerIntensity();
        }

        /// <summary>Every row of the table, matched ignoring case and surrounding spaces.</summary>
        private static void AssertTable()
        {
            Assert.AreEqual(0.97, IonCalibration.Alpha(@"Stellar", MassAnalyzer.ion_trap));
            Assert.AreEqual(1.53, IonCalibration.Alpha(@"Orbitrap Astral", MassAnalyzer.astral));
            Assert.AreEqual(10.62, IonCalibration.Alpha(@"Orbitrap Astral", MassAnalyzer.orbitrap));
            Assert.AreEqual(1.31, IonCalibration.Alpha(@"Orbitrap Astral Zoom", MassAnalyzer.astral));
            Assert.AreEqual(10.30, IonCalibration.Alpha(@"Orbitrap Astral Zoom", MassAnalyzer.orbitrap));
            Assert.AreEqual(10.95, IonCalibration.Alpha(@"Orbitrap Exploris 480", MassAnalyzer.orbitrap));
            Assert.AreEqual(9.40, IonCalibration.Alpha(@"Orbitrap Ascend", MassAnalyzer.orbitrap));
            Assert.AreEqual(0.98, IonCalibration.Alpha(@"Orbitrap Ascend", MassAnalyzer.ion_trap));
            Assert.AreEqual(15.44, IonCalibration.Alpha(@"Orbitrap Fusion Lumos", MassAnalyzer.orbitrap));
            Assert.AreEqual(1.09, IonCalibration.Alpha(@"Orbitrap Fusion Lumos", MassAnalyzer.ion_trap));

            // The model as a file may spell it: other case, padded.
            Assert.AreEqual(0.97, IonCalibration.Alpha(@"  STELLAR ", MassAnalyzer.ion_trap));
            Assert.AreEqual(1.53, IonCalibration.Alpha(@"orbitrap astral", MassAnalyzer.astral));
        }

        /// <summary>An instrument the table lacks, an analyzer the instrument lacks, or no model: NaN.</summary>
        private static void AssertUnknownPairs()
        {
            Assert.IsTrue(double.IsNaN(IonCalibration.Alpha(@"Q Exactive HF", MassAnalyzer.orbitrap)));
            Assert.IsTrue(double.IsNaN(IonCalibration.Alpha(@"Stellar", MassAnalyzer.orbitrap)));
            Assert.IsTrue(double.IsNaN(IonCalibration.Alpha(@"Orbitrap Astral", MassAnalyzer.ion_trap)));
            Assert.IsTrue(double.IsNaN(IonCalibration.Alpha(@"Orbitrap Astral", MassAnalyzer.unknown)));
            Assert.IsTrue(double.IsNaN(IonCalibration.Alpha(@"Orbitrap Astral", MassAnalyzer.other)));
            // A prefix of a model is not the model: "Orbitrap" alone matches no row.
            Assert.IsTrue(double.IsNaN(IonCalibration.Alpha(@"Orbitrap", MassAnalyzer.orbitrap)));
            Assert.IsTrue(double.IsNaN(IonCalibration.Alpha(null, MassAnalyzer.ion_trap)));
            Assert.IsTrue(double.IsNaN(IonCalibration.Alpha(string.Empty, MassAnalyzer.ion_trap)));
            Assert.IsTrue(double.IsNaN(IonCalibration.Alpha(@"   ", MassAnalyzer.ion_trap)));
        }

        /// <summary>Injection time (ms) / 1000 / alpha; an unusable alpha counts as 1, a missing injection time gives NaN.</summary>
        private static void AssertIonsPerIntensity()
        {
            const double tolerance = 1e-12;
            Assert.AreEqual(25.0 / 1000.0 / 0.97, IonCalibration.IonsPerIntensity(25f, 0.97), tolerance);
            Assert.AreEqual(3.5 / 1000.0 / 10.62, IonCalibration.IonsPerIntensity(3.5f, 10.62), tolerance);
            // As the pipeline uses it: a Stellar ion trap scan of 50 ms.
            Assert.AreEqual(50.0 / 1000.0 / 0.97,
                IonCalibration.IonsPerIntensity(50f, IonCalibration.Alpha(@"Stellar", MassAnalyzer.ion_trap)), tolerance);

            // No alpha for the instrument: Skyline's uncalibrated ions, intensity x injection time / 1000.
            Assert.AreEqual(0.025, IonCalibration.IonsPerIntensity(25f, double.NaN), tolerance);
            Assert.AreEqual(0.025, IonCalibration.IonsPerIntensity(25f, 0.0), tolerance);
            Assert.AreEqual(0.025, IonCalibration.IonsPerIntensity(25f, -2.0), tolerance);
            Assert.AreEqual(0.025, IonCalibration.IonsPerIntensity(25f, double.PositiveInfinity), tolerance);

            // No injection time: no ion count is guessed.
            Assert.IsTrue(double.IsNaN(IonCalibration.IonsPerIntensity(float.NaN, 0.97)));
            Assert.IsTrue(double.IsNaN(IonCalibration.IonsPerIntensity(0f, 0.97)));
            Assert.IsTrue(double.IsNaN(IonCalibration.IonsPerIntensity(-1f, 0.97)));
        }
    }
}

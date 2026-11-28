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
    /// table holds, NaN for a pair it does not, and the conversion to ion rates: 1 / alpha ions per
    /// second per unit of intensity, with the injection time in seconds as the scan's exposure, and
    /// intensities kept as they are (rate per intensity 1, exposure 1) without an injection time.
    /// </summary>
    [TestClass]
    public class FileIoIonCalibrationTest
    {
        [TestMethod]
        public void TestIonCalibration()
        {
            AssertTable();
            AssertUnknownPairs();
            AssertConversion();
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

        /// <summary>
        /// Rate per intensity 1 / alpha and exposure injection time (ms) / 1000, whose product is
        /// Glimpse's ions per intensity; an unusable alpha counts as 1, a missing injection time gives
        /// (1, 1), today's no-injection-time behavior: the intensity itself, exposure 1.
        /// </summary>
        private static void AssertConversion()
        {
            const double tolerance = 1e-12;
            AssertConversion(1.0 / 0.97, 0.025, IonCalibration.Conversion(25f, 0.97), tolerance);
            AssertConversion(1.0 / 10.62, 0.0035, IonCalibration.Conversion(3.5f, 10.62), tolerance);
            // As the pipeline uses it: a Stellar ion trap scan of 50 ms. Rate times exposure is the
            // ion count Glimpse gives, intensity x injection time / 1000 / alpha.
            var stellar = IonCalibration.Conversion(50f, IonCalibration.Alpha(@"Stellar", MassAnalyzer.ion_trap));
            AssertConversion(1.0 / 0.97, 0.05, stellar, tolerance);
            Assert.AreEqual(50.0 / 1000.0 / 0.97, stellar.RatePerIntensity * stellar.Exposure, tolerance);

            // No alpha for the instrument: Skyline's uncalibrated ions, intensity x injection time / 1000.
            foreach (double unusable in new[] { double.NaN, 0.0, -2.0, double.PositiveInfinity })
                AssertConversion(1.0, 0.025, IonCalibration.Conversion(25f, unusable), tolerance);

            // No injection time: the intensities are used as they are, with exposure 1, whatever alpha is.
            foreach (float missing in new[] { float.NaN, 0f, -1f })
            {
                AssertConversion(1.0, 1.0, IonCalibration.Conversion(missing, 0.97), 0.0);
                AssertConversion(1.0, 1.0, IonCalibration.Conversion(missing, double.NaN), 0.0);
            }
        }

        private static void AssertConversion(double ratePerIntensity, double exposure,
            (double RatePerIntensity, double Exposure) actual, double tolerance)
        {
            Assert.AreEqual(ratePerIntensity, actual.RatePerIntensity, tolerance);
            Assert.AreEqual(exposure, actual.Exposure, tolerance);
        }
    }
}

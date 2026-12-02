/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.SkylineAlgorithms.Chromatograms;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// The RelEx ratio of two chromatograms (<see cref="IonCurrentRatioCalculator"/>), on
    /// simulated peaks with a known ratio.
    /// </summary>
    [TestClass]
    public class IonCurrentRatioTest : AbstractUnitTest
    {
        private const double RATIO = 2.4;

        [TestMethod]
        public void TestChromatogramCorrelationReciprocal()
        {
            var random = new Random(1);
            var reference = Enumerable.Range(0, 30).Select(i => 1000.0 * i + 500 * random.NextDouble()).ToArray();
            var sample = reference.Select(x => RATIO * x + 2000 + 1000 * random.NextDouble()).ToArray();
            var forward = ChromatogramCorrelation.Fit(reference, sample);
            var backward = ChromatogramCorrelation.Fit(sample, reference);
            Assert.AreEqual(RATIO, forward.Slope, 0.01);
            Assert.AreEqual(1 / forward.Slope, backward.Slope, 1e-12);
            Assert.AreEqual(forward.CorrelationCoefficient, backward.CorrelationCoefficient, 1e-12);
        }

        [TestMethod]
        public void TestIonCurrentRatioOfPeak()
        {
            var reference = Peak(50, 0);
            var sample = Peak(50, 0).Select(value => RATIO * value).ToArray();
            AddBackgroundAndNoise(reference, 2);
            AddBackgroundAndNoise(sample, 3);
            var result = new IonCurrentRatioCalculator().Calculate(sample, reference);
            Assert.IsTrue(result.PeakStart < 50 && 50 < result.PeakEnd);
            Assert.AreEqual(RATIO, result.Ratio.Value, RATIO * 0.03);
            Assert.IsTrue(result.Correlation.CorrelationCoefficient > 0.99);
        }

        [TestMethod]
        public void TestIonCurrentRatioShift()
        {
            // The reference elutes two points before the sample
            var reference = Peak(48, 0);
            var sample = Peak(50, 0).Select(value => RATIO * value).ToArray();
            var unshifted = new IonCurrentRatioCalculator().Calculate(sample, reference);
            var shifted = new IonCurrentRatioCalculator { MaxShift = 4 }.Calculate(sample, reference);
            Assert.AreEqual(-2, shifted.Shift);
            Assert.AreEqual(RATIO, shifted.Ratio.Value, 1e-6);
            Assert.IsTrue(shifted.Correlation.CorrelationCoefficient > unshifted.Correlation.CorrelationCoefficient);
        }

        private static double[] Peak(double apex, double background)
        {
            return Enumerable.Range(0, 100)
                .Select(i => background + 1e6 * Math.Exp(-Math.Pow((i - apex) / 3.0, 2) / 2)).ToArray();
        }

        private static void AddBackgroundAndNoise(double[] values, int seed)
        {
            var random = new Random(seed);
            for (int i = 0; i < values.Length; i++)
            {
                values[i] += 50000 + 20000 * random.NextDouble();
            }
        }
    }
}

/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2022 University of Washington - Seattle, WA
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
using System.Linq;
using MathNet.Numerics.Statistics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model.Results;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    [TestClass]
    public class PeakShapeStatisticsTest : AbstractUnitTest
    {
        private const double epsilon = .00001;
        [TestMethod]
        public void TestPeakShapeQuadrilateral()
        {
            var times = new[] {0, 1, 7.0/3};
            var intensities = new double[] {1, 3, 0};
            var stats = PeakShapeStatistics.Calculate(times, intensities);
            Assert.AreEqual(4, stats.Area, epsilon);
            Assert.AreEqual(1, stats.MedianTime, epsilon);
            VerifyStatisticsBySampling(times, intensities);
        }

        [TestMethod]
        public void TestPeakShapeOneTriangle()
        {
            var times = new double[] {0, 1, 2};
            var intensities = new double[] {0, 1, 0};
            var stats = PeakShapeStatistics.Calculate(times, intensities);
            Assert.AreEqual(1.0, stats.Area, epsilon);
            Assert.AreEqual(1.0, stats.MeanTime, epsilon);
            Assert.AreEqual(1.0, stats.MedianTime, epsilon);
            Assert.AreEqual(1 / Math.Sqrt(6), stats.StdDevTime, epsilon);
            VerifyStatisticsBySampling(times, intensities);
        }

        [TestMethod]
        public void TestPeakShapeThreeTriangles()
        {
            var times = new double[] {0, 1, 2, 5, 6, 7, 15, 16, 17};
            var intensities = new double[] { 0, 1, 0, 0, 1, 0, 0, 1, 0};
            var stats = PeakShapeStatistics.Calculate(times, intensities);
            Assert.AreEqual(3, stats.Area, epsilon);
            Assert.AreEqual(6, stats.MedianTime, epsilon);
            Assert.AreEqual(23.0/3, stats.MeanTime, epsilon);
            VerifyStatisticsBySampling(times, intensities);
        }

        [TestMethod]
        public void TestPeakShapeRectangle()
        {
            var times = new double[] {0, 1};
            var intensities = new double[] {1, 1};
            var stats = PeakShapeStatistics.Calculate(times, intensities);
            Assert.AreEqual(1.0, stats.Area, epsilon);
            Assert.AreEqual(.5, stats.MeanTime);
            Assert.AreEqual(.5, stats.MedianTime);
            Assert.AreEqual(1/ Math.Sqrt(12), stats.StdDevTime, epsilon);
            VerifyStatisticsBySampling(times, intensities);
        }

        [TestMethod]
        public void TestPeakShapeRectangle2()
        {
            var times = new double[] { 1, 2 };
            var intensities = new double[] { 1, 1 };
            var stats = PeakShapeStatistics.Calculate(times, intensities);
            Assert.AreEqual(1.0, stats.Area);
            Assert.AreEqual(1.5, stats.MeanTime);
            Assert.AreEqual(1.5, stats.MedianTime);
            Assert.AreEqual(1/Math.Sqrt(12), stats.StdDevTime, epsilon);
            VerifyStatisticsBySampling(times, intensities);
        }

        [TestMethod]
        public void TestPeakShapeSmallGaussian()
        {
            var times = new double[] {0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10};
            var intensities = new[]
            {
                0.00876415, 0.026995483, 0.064758798, 0.120985362, 0.176032663, 0.19947114, 0.176032663, 0.120985362,
                0.064758798, 0.026995483, 0.00876415
            };
            var stats = PeakShapeStatistics.Calculate(times, intensities);
            Assert.AreEqual(1.0, stats.Area, .15);
            Assert.AreEqual(2.0, stats.StdDevTime, .1);
            VerifyStatisticsBySampling(times, intensities);
        }

        [TestMethod]
        public void TestPeakShapeBigGaussian()
        {
            var times = Enumerable.Range(0, 121).Select(i => (double) i).ToArray();
            var normal = new MathNet.Numerics.Distributions.Normal(60, 20);
            var intensities = times.Select(t => normal.Density(t)).ToArray();
            var stats = PeakShapeStatistics.Calculate(times, intensities);
            // 99.7% of the area is supposed to be within 3 standard deviations of the mean
            Assert.AreEqual(.997, stats.Area, .001);

            Assert.AreEqual(20.0, stats.StdDevTime, .5);
            VerifyStatisticsBySampling(times, intensities);
        }

        [TestMethod]
        public void TestSkewness()
        {
            var times = new double[] {0, 1};
            var intensities = new double[] {0, 1};
            var stats = PeakShapeStatistics.Calculate(times, intensities);
            var samples = Enumerable.Range(0, 10001).SelectMany(i => Enumerable.Repeat(i / 10000.0, i));
            var runningStatistics = new RunningStatistics(samples);

            Assert.AreEqual(runningStatistics.Mean, stats.MeanTime, .001);
            Assert.AreEqual(runningStatistics.StandardDeviation, stats.StdDevTime, .001);
            Assert.AreEqual(runningStatistics.Skewness, stats.Skewness, .001);
            Assert.AreEqual(runningStatistics.Kurtosis, stats.Kurtosis, .001);

            VerifyStatisticsBySampling(times, intensities);
        }

        /// <summary>
        /// MedianPeakShape computes Pearson correlations over float spans; the result must be
        /// bit-for-bit what MathNet's Pearson returns for the same values as doubles, so that peak
        /// scores do not change.
        /// </summary>
        [TestMethod]
        public void TestMedianPeakShapeCorrelation()
        {
            var random = new Random(5083);
            var times = Enumerable.Range(0, 60).Select(i => i * 0.05f).ToArray();
            // Noisy Gaussian peaks with differing heights, offsets and widths, through the same
            // path as peak scoring: a median peak shape, then each chromatogram's correlation to it
            var chromatograms = Enumerable.Range(0, 8).Select(iChrom =>
            {
                double height = 1000 * (1 + random.NextDouble() * 50);
                double apex = 1.4 + random.NextDouble() * 0.2;
                double width = 0.1 + random.NextDouble() * 0.1;
                var intensities = times.Select(t =>
                    (float)(height * Math.Exp(-Math.Pow((t - apex) / width, 2) / 2) + random.NextDouble() * height / 20));
                return new TimeIntensities(times, intensities, null, null);
            }).ToList();
            var medianPeakShape = MedianPeakShape.GetMedianPeakShape(1.0f, 2.0f, chromatograms);
            foreach (var chromatogram in chromatograms)
            {
                double expected = Correlation.Pearson(medianPeakShape.Intensities.Select(i => (double)i),
                    chromatogram.GetInterpolatedIntensities(medianPeakShape.Times).Select(i => (double)i));
                AssertSameBits(expected, medianPeakShape.GetCorrelation(chromatogram));
            }

            // A large mean with low variance, random values, a constant series (NaN), one point and none
            var largeMean = Enumerable.Range(0, 100).Select(i => (float)(1e7 + random.NextDouble())).ToArray();
            var randomValues = Enumerable.Range(0, 100).Select(i => (float)(random.NextDouble() * 1e5)).ToArray();
            var constant = Enumerable.Repeat(3.5f, 100).ToArray();
            VerifyPearson(largeMean, randomValues);
            VerifyPearson(randomValues, Enumerable.Reverse(largeMean).ToArray());
            VerifyPearson(constant, randomValues);
            VerifyPearson(new[] { 2f }, new[] { 7f });
            VerifyPearson(new float[0], new float[0]);
        }

        private static void VerifyPearson(float[] dataA, float[] dataB)
        {
            double expected = Correlation.Pearson(dataA.Select(v => (double)v), dataB.Select(v => (double)v));
            AssertSameBits(expected, MedianPeakShape.PearsonCorrelation(dataA, dataB));
        }

        private static void AssertSameBits(double expected, double actual)
        {
            if (double.IsNaN(expected))
                Assert.IsTrue(double.IsNaN(actual), @"Expected NaN but got {0}", actual);
            else
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(actual),
                    @"Expected {0:R} but got {1:R}", expected, actual);
        }

        private void VerifyStatisticsBySampling(IList<double> times, IList<double> intensities)
        {
            var peakShapeStatistics = PeakShapeStatistics.Calculate(times, intensities);
            var runningStatistics = GetRunningStatisticsBySampling(times, intensities);
            Assert.AreEqual(runningStatistics.Mean, peakShapeStatistics.MeanTime, .01);
            Assert.AreEqual(runningStatistics.StandardDeviation, peakShapeStatistics.StdDevTime, .01);
            Assert.AreEqual(runningStatistics.Skewness, peakShapeStatistics.Skewness, .01);
            Assert.AreEqual(runningStatistics.Kurtosis, peakShapeStatistics.Kurtosis, .01);
        }

        private RunningStatistics GetRunningStatisticsBySampling(IList<double> times, IList<double> intensities)
        {
            var maxIntensity = intensities.Max();
            var timeIntensities = new TimeIntensities(times.Select(t => (float) t), intensities.Select(i => (float) i),
                null, null);
            const int nTimes = 1000;
            var samples = Enumerable.Range(0, nTimes).SelectMany(i =>
            {
                var time = (times[0] + i * (times[times.Count - 1] - times[0]) / nTimes);
                var interpolatedTimeIntensities = timeIntensities.InterpolateTime((float) time);
                var intensity = interpolatedTimeIntensities.Intensities[interpolatedTimeIntensities.IndexOfNearestTime((float) time)];
                int count = (int) Math.Round(intensity * 100 / maxIntensity);
                return Enumerable.Repeat(time, count);
            });

            return new RunningStatistics(samples);
        }
    }
}

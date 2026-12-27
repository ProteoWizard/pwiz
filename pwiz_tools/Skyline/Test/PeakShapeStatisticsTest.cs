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
using pwiz.Common.Collections;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.Skyline.Model.Util;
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
        /// The median peak shape, its Pearson correlations and the points across a peak are computed
        /// over float spans; each must be bit-for-bit what a straightforward reference computation
        /// returns, so that peak scores do not change.
        /// </summary>
        [TestMethod]
        public void TestChromPeakCalculationsMatchReference()
        {
            var random = new Random(5083);
            var times = Enumerable.Range(0, 60).Select(i => i * 0.05f).ToArray();
            // Noisy Gaussian peaks with differing heights, offsets and widths, through the same
            // path as peak scoring: a median peak shape, then each chromatogram's correlation to it
            var chromatograms = Enumerable.Range(0, 8).Select(iChrom =>
                MakeNoisyPeak(random, times, 1.4, 0.1)).ToList();
            var medianPeakShape = MedianPeakShape.GetMedianPeakShape(1.0f, 2.0f, chromatograms);
            foreach (var chromatogram in chromatograms)
            {
                var times1 = chromatogram.Times.ToArray();
                var intensities1 = chromatogram.Intensities.ToArray();
                double expected = Correlation.Pearson(medianPeakShape.Intensities.Select(i => (double)i),
                    medianPeakShape.Times.Select(t => (double)ReferenceInterpolate(times1, intensities1, t)));
                AssertSameBits(expected, medianPeakShape.GetCorrelation(chromatogram));
            }

            // Median peak shapes: an even and an odd number of chromatograms on irregular time grids,
            // including a repeated time and a chromatogram with no intensity in the range, which is left
            // out of the median, a range reaching past the data, and no usable chromatograms at all
            var irregularChromatograms = Enumerable.Range(0, 7).Select(iChrom =>
            {
                var irregularTimes = new List<float>();
                float time = (float)(random.NextDouble() * 0.05);
                while (time < 3)
                {
                    irregularTimes.Add(time);
                    if (random.Next(20) == 0)
                        irregularTimes.Add(time);
                    time += (float)(0.01 + random.NextDouble() * 0.06);
                }
                return MakeNoisyPeak(random, irregularTimes.ToArray(), 1.3, 0.2);
            }).ToList();
            irregularChromatograms.Add(new TimeIntensities(times, new float[times.Length], null, null));
            VerifyMedianPeakShape(1.0f, 2.0f, chromatograms);
            VerifyMedianPeakShape(1.1f, 1.9f, irregularChromatograms);
            VerifyMedianPeakShape(1.1f, 1.9f, irregularChromatograms.Take(6).ToList());
            VerifyMedianPeakShape(2.5f, 3.5f, irregularChromatograms);
            VerifyMedianPeakShape(1.0f, 2.0f, irregularChromatograms.Skip(7).ToList());

            // Points across a peak: sorted raw times with repeats, with boundaries on, between and
            // outside the raw times, and with the start after the end
            for (int iTrial = 0; iTrial < 200; iTrial++)
            {
                var rawTimes = new float[random.Next(1, 40)];
                for (int i = 0; i < rawTimes.Length; i++)
                    rawTimes[i] = random.Next(30) * 0.1f;
                Array.Sort(rawTimes);
                float startTime = PickBoundary(random, rawTimes);
                float endTime = PickBoundary(random, rawTimes);
                Assert.AreEqual(ReferencePointsAcross(rawTimes, startTime, endTime),
                    ChromPeak.CountPointsAcross(rawTimes, startTime, endTime),
                    @"Raw times {0}, start {1}, end {2}", string.Join(@",", rawTimes), startTime, endTime);
            }
            Assert.AreEqual(ReferencePointsAcross(new float[0], 1, 2), ChromPeak.CountPointsAcross(new float[0], 1, 2));

            // Peak shape statistics: irregular times, zeros, flat tops, all-zero peaks, one and two points,
            // and peaks too wide for the stack, directly and through a chromatogram with a background level
            for (int iPeak = 0; iPeak < 300; iPeak++)
            {
                int count = iPeak % 50 == 0 ? random.Next(257, 400) : random.Next(1, 60);
                var peakTimes = new float[count];
                var peakIntensities = new float[count];
                float peakTime = (float)(random.NextDouble() * 10);
                int shape = random.Next(4);
                for (int i = 0; i < count; i++)
                {
                    peakTimes[i] = peakTime;
                    peakTime += (float)(0.01 + random.NextDouble() * 0.05);
                    peakIntensities[i] = shape == 0 ? 0
                        : shape == 1 ? 500
                        : random.Next(5) == 0 ? 0
                        : (float)(random.NextDouble() * 1e5);
                }
                VerifyPeakShapeStatistics(peakTimes.Select(t => (double)t).ToList(),
                    peakIntensities.Select(v => (double)v).ToList(),
                    PeakShapeStatistics.Calculate(peakTimes.Select(t => (double)t).ToArray(),
                        peakIntensities.Select(v => (double)v).ToArray()));

                var timeIntensities = new TimeIntensities(peakTimes, peakIntensities, null, null);
                int startIndex = random.Next(count);
                int endIndex = startIndex + random.Next(count - startIndex);
                float backgroundLevel = random.Next(3) == 0 ? 0 : (float)(random.NextDouble() * 5e4);
                var expectedTimes = new List<double>();
                var expectedIntensities = new List<double>();
                for (int i = startIndex; i <= endIndex; i++)
                {
                    expectedTimes.Add(peakTimes[i]);
                    expectedIntensities.Add(Math.Max(0, peakIntensities[i] - backgroundLevel));
                }
                VerifyPeakShapeStatistics(expectedTimes, expectedIntensities,
                    PeakShapeStatistics.CalculateFromTimeIntensities(timeIntensities, startIndex, endIndex, backgroundLevel));
            }
            Assert.IsNull(PeakShapeStatistics.CalculateFromTimeIntensities(
                new TimeIntensities(times, new float[times.Length], null, null), 5, 4, 0));

            // Signal to noise medians: chromatograms short enough for the noise range to cover them,
            // which share one sort across many peaks, and long enough for it to be clipped, with
            // repeated values and zeros, empty and overlapping peaks, and peaks reaching the last point
            for (int iChrom = 0; iChrom < 60; iChrom++)
            {
                int length = iChrom % 3 == 0 ? random.Next(1000, 1300) : random.Next(1, 300);
                bool coarse = random.Next(2) == 0;
                var intensities = Enumerable.Range(0, length).Select(i =>
                    coarse ? random.Next(20) * 10f : (float)(random.NextDouble() * 1e4)).ToArray();
                var intensityList = ImmutableList.ValueOf(intensities);
                for (int iPeak = 0; iPeak < 30; iPeak++)
                {
                    int peakStart = random.Next(length + 1);
                    int peakEnd = random.Next(10) == 0
                        ? random.Next(peakStart + 1)
                        : Math.Min(length, peakStart + random.Next(80));
                    double expected = ReferenceNoiseMedian(intensities, peakStart, peakEnd);
                    int noiseStart = Math.Max(peakStart - 500, 0);
                    int noiseEnd = Math.Min(peakEnd + 500, length);
                    // The shared sort for an ImmutableList, and the general path for an array
                    AssertSameBits(expected, AbstractNextGenSignalNoiseCalc.GetNoiseMedian(intensityList,
                        peakStart, peakEnd, noiseStart, noiseEnd));
                    AssertSameBits(expected, AbstractNextGenSignalNoiseCalc.GetNoiseMedian(intensities,
                        peakStart, peakEnd, noiseStart, noiseEnd));
                }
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

        private static TimeIntensities MakeNoisyPeak(Random random, float[] times, double apexMin, double widthMin)
        {
            double height = 1000 * (1 + random.NextDouble() * 50);
            double apex = apexMin + random.NextDouble() * 0.2;
            double width = widthMin + random.NextDouble() * 0.1;
            var intensities = times.Select(t =>
                (float)(height * Math.Exp(-Math.Pow((t - apex) / width, 2) / 2) + random.NextDouble() * height / 20));
            return new TimeIntensities(times, intensities, null, null);
        }

        /// <summary>
        /// Checks the median peak shape against the original formulation: normalized intensities as
        /// doubles, a full sort for each median, and an independent interpolation
        /// </summary>
        private static void VerifyMedianPeakShape(float startTime, float endTime, IList<TimeIntensities> chromatograms)
        {
            const int numPoints = 100;
            var expectedTimes = Enumerable.Range(0, numPoints)
                .Select(i => startTime + (endTime - startTime) * i / (numPoints - 1)).ToArray();
            var columns = new List<double[]>();
            foreach (var chromatogram in chromatograms)
            {
                var times = chromatogram.Times.ToArray();
                var intensities = chromatogram.Intensities.ToArray();
                float normalizationFactor = ReferenceMaxIntensityInRange(times, intensities, startTime, endTime);
                if (normalizationFactor > 0)
                {
                    columns.Add(expectedTimes.Select(t =>
                        (double)(ReferenceInterpolate(times, intensities, t) / normalizationFactor)).ToArray());
                }
            }
            var expectedIntensities = new float[numPoints];
            if (columns.Count > 0)
            {
                for (int iTime = 0; iTime < numPoints; iTime++)
                {
                    var sorted = columns.Select(column => column[iTime]).OrderBy(value => value).ToArray();
                    expectedIntensities[iTime] = (sorted.Length & 1) == 1
                        ? (float)sorted[sorted.Length / 2]
                        : (float)((sorted[sorted.Length / 2] + sorted[sorted.Length / 2 - 1]) / 2);
                }
            }

            var actual = MedianPeakShape.GetMedianPeakShape(startTime, endTime, chromatograms);
            Assert.AreEqual(numPoints, actual.Times.Count);
            Assert.AreEqual(numPoints, actual.Intensities.Count);
            for (int i = 0; i < numPoints; i++)
            {
                AssertSameBits(expectedTimes[i], actual.Times[i]);
                AssertSameBits(expectedIntensities[i], actual.Intensities[i]);
            }
        }

        /// <summary>
        /// Linear interpolation between the first time at or after the time sought and the one before it
        /// </summary>
        private static float ReferenceInterpolate(float[] times, float[] intensities, float time)
        {
            if (times.Length == 0)
                return 0;
            if (time <= times[0])
                return intensities[0];
            if (time >= times[times.Length - 1])
                return intensities[times.Length - 1];
            int index = Array.FindIndex(times, t => t >= time);
            if (times[index] == time)
                return intensities[index];
            double intensity1 = intensities[index - 1];
            double intensity2 = intensities[index];
            double time1 = times[index - 1];
            double time2 = times[index];
            return (float)((intensity2 * (time - time1) + intensity1 * (time2 - time)) / (time2 - time1));
        }

        private static float ReferenceMaxIntensityInRange(float[] times, float[] intensities, float startTime, float endTime)
        {
            float max = Math.Max(ReferenceInterpolate(times, intensities, startTime),
                ReferenceInterpolate(times, intensities, endTime));
            for (int i = 0; i < times.Length; i++)
            {
                if (startTime <= times[i] && times[i] <= endTime)
                    max = Math.Max(max, intensities[i]);
            }
            return max;
        }

        private static float PickBoundary(Random random, float[] rawTimes)
        {
            switch (random.Next(3))
            {
                case 0:
                    return rawTimes[random.Next(rawTimes.Length)];
                case 1:
                    return random.Next(30) * 0.1f + 0.05f;
                default:
                    return random.Next(-5, 40) * 0.1f;
            }
        }

        /// <summary>
        /// Points across a peak as the ChromPeak constructor originally computed them
        /// </summary>
        private static int ReferencePointsAcross(IList<float> rawTimes, float startTime, float endTime)
        {
            int startIndex = CollectionUtil.BinarySearch(rawTimes, startTime);
            if (startIndex < 0)
                startIndex = ~startIndex;
            int endIndex = CollectionUtil.BinarySearch(rawTimes, endTime);
            if (endIndex < 0)
                endIndex = ~endIndex - 1;
            return endIndex - startIndex + 1;
        }

        private static void VerifyPeakShapeStatistics(List<double> times, List<double> intensities,
            PeakShapeStatistics actual)
        {
            var expected = ReferencePeakShapeStatistics(times, intensities);
            if (expected == null)
            {
                Assert.IsNull(actual);
                return;
            }
            Assert.IsNotNull(actual);
            AssertSameBits(expected[0], actual.Area);
            AssertSameBits(expected[1], actual.MeanTime);
            AssertSameBits(expected[2], actual.MedianTime);
            AssertSameBits(expected[3], actual.StdDevTime);
            AssertSameBits(expected[4], actual.Skewness);
            AssertSameBits(expected[5], actual.Kurtosis);
        }

        /// <summary>
        /// Area, mean time, median time, standard deviation, skewness and kurtosis as
        /// PeakShapeStatistics.Calculate originally computed them, with a separate loop for each
        /// moment raising both ends of every segment to its power
        /// </summary>
        private static double[] ReferencePeakShapeStatistics(IList<double> times, IList<double> intensities)
        {
            int count = times.Count;
            if (count == 0)
                return null;
            if (count == 1)
                return new[] { 0, times[0], times[0], double.NaN, 0, 0 };
            double totalArea = 0;
            double totalTimeTimesArea = 0;
            for (int i = 0; i < count - 1; i++)
            {
                var time1 = times[i];
                var time2 = times[i + 1];
                var width = time2 - time1;
                var intensity1 = intensities[i];
                var intensity2 = intensities[i + 1];
                var area = (intensity1 + intensity2) * width / 2;
                if (area <= 0)
                    continue;
                var slope = (intensity2 - intensity1) / width;
                var meanTimeThisSlice = time1 + (intensity1 / 2 + slope * width / 3) * width * width / area;
                totalTimeTimesArea += meanTimeThisSlice * area;
                totalArea += area;
            }
            var meanTime = totalTimeTimesArea / totalArea;
            double medianTime = ReferenceTimeWithAccumulatedArea(times, intensities, totalArea / 2);
            double stdDev = Math.Sqrt(ReferenceMomentTotal(times, intensities, meanTime, 3, 12) / totalArea);
            double skewness = ReferenceMomentTotal(times, intensities, meanTime, 4, 20) / Math.Pow(stdDev, 3) / totalArea;
            double kurtosis = ReferenceMomentTotal(times, intensities, meanTime, 5, 30) / Math.Pow(stdDev, 4) / totalArea - 3;
            return new[] { totalArea, meanTime, medianTime, stdDev, skewness, kurtosis };
        }

        private static double ReferenceTimeWithAccumulatedArea(IList<double> times, IList<double> intensities, double targetArea)
        {
            if (targetArea <= 0)
                return times[0];
            double accumulatedArea = 0;
            for (int i = 0; i < times.Count - 1; i++)
            {
                var time1 = times[i];
                var time2 = times[i + 1];
                var intensity1 = intensities[i];
                var intensity2 = intensities[i + 1];
                var width = time2 - time1;
                var area = (intensity1 + intensity2) * width / 2;
                if (accumulatedArea + area >= targetArea)
                {
                    var midArea = targetArea - accumulatedArea;
                    double slope = (intensity2 - intensity1) / width;
                    if (slope == 0)
                    {
                        var fraction = midArea / area;
                        return time1 * (1 - fraction) + time2 * fraction;
                    }
                    var x = (-intensity1 + Math.Sqrt(intensity1 * intensity1 + 2 * slope * midArea)) / slope;
                    return time1 + x;
                }
                accumulatedArea += area;
            }
            return double.NaN;
        }

        /// <summary>
        /// One of the original per-moment loops: power 3, 4 or 5 with divisor 12, 20 or 30, whose
        /// coefficients are power, power + 1, and power + 1 again for the intensity term
        /// </summary>
        private static double ReferenceMomentTotal(IList<double> times, IList<double> intensities, double mean,
            int power, int divisor)
        {
            double total = 0;
            for (int i = 0; i < times.Count - 1; i++)
            {
                var time1 = times[i];
                var time2 = times[i + 1];
                var intensity1 = intensities[i];
                var intensity2 = intensities[i + 1];
                var width = time2 - time1;
                var slope = (intensity2 - intensity1) / width;
                var lowerIntegral = Math.Pow(time1 - mean, power) *
                    (slope * (power * time1 + mean - (power + 1) * time1) + (power + 1) * intensity1) / divisor;
                var upperIntegral = Math.Pow(time2 - mean, power) *
                    (slope * (power * time2 + mean - (power + 1) * time1) + (power + 1) * intensity1) / divisor;
                total += upperIntegral - lowerIntegral;
            }
            return total;
        }

        /// <summary>
        /// The noise median as the signal to noise score originally computed it: the intensities within
        /// 500 points before the peak start and from the peak end to 500 points after it, as doubles
        /// </summary>
        private static double ReferenceNoiseMedian(float[] intensities, int peakStart, int peakEnd)
        {
            const int halfRange = 500;
            int startNoiseCalc = Math.Max(peakStart - halfRange, 0);
            int endNoiseCalc = Math.Min(peakEnd + halfRange, intensities.Length);
            var noise = new List<double>();
            for (int i = startNoiseCalc; i < peakStart; i++)
                noise.Add(intensities[i]);
            for (int i = peakEnd; i < endNoiseCalc; i++)
                noise.Add(intensities[i]);
            if (noise.Count == 0)
                return double.NaN;
            return noise.QNthItem(noise.Count / 2);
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

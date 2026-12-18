/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Mythos 5.2) <noreply .at. anthropic.com>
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
using pwiz.Algorithms;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Results.Algorithms;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Tests of Skyline's own algorithms as implementations of the pluggable algorithm contract.
    /// </summary>
    [TestClass]
    public class PluggableAlgorithmTest : AbstractUnitTest
    {
        /// <summary>
        /// Verifies that the built-in integrator of the contract measures a peak exactly as
        /// <see cref="PeakIntegrator.IntegratePeak"/> does.
        /// </summary>
        [TestMethod]
        public void TestDefaultPeakIntegrationAlgorithm()
        {
            var algorithm = DefaultPeakIntegrationAlgorithm.INSTANCE;
            Assert.AreEqual(ChromatogramSampling.shared_uniform_grid, algorithm.Sampling);
            Assert.IsTrue(algorithm.HandlesBackground);
            var integrator = algorithm.CreateIntegrator(new Dictionary<string, string>());

            var timeIntensitiesList = new[] { 0, 1, 2 }.Select(MakeTimeIntensities).ToList();
            var chromatograms = timeIntensitiesList.Select((timeIntensities, i) =>
                AlgorithmAdapters.ToChromatogram(timeIntensities, ChromSource.fragment, 500 + i)).ToList();
            var precursor = new PrecursorChromatograms(@"precursor", 400, 2, @"light", false, chromatograms);
            var peptide = new PeptideChromatograms(@"peptide", @"PEPTIDE", new[] { precursor }, PeakContext.EMPTY);
            var times = timeIntensitiesList[0].Times;

            // Boundaries on and between points, including the ends of the chromatogram
            var boundsList = new[]
            {
                new TimeRange(times[40], times[80]),
                new TimeRange(times[52], times[70]),
                new TimeRange(times[40] + 0.004, times[80] - 0.003),
                new TimeRange(times[0], times[60]),
                new TimeRange(times[55], times[times.Count - 1]),
                new TimeRange(times[100], times[140]),
                new TimeRange(times[10], times[12]),
                new TimeRange(times[145], times[times.Count - 1])
            };
            int truncatedCount = 0;
            foreach (var bounds in boundsList)
            {
                var measurements = integrator.Integrate(new PeakIntegrationInput(peptide, 0,
                    new PrecursorPeak(bounds, (bounds.StartTime + bounds.EndTime) / 2)));
                Assert.AreEqual(chromatograms.Count, measurements.Count);
                for (int i = 0; i < measurements.Count; i++)
                {
                    var measurement = measurements[i];
                    var chromPeak = new PeakIntegrator(timeIntensitiesList[i]).IntegratePeak((float)bounds.StartTime,
                        (float)bounds.EndTime, ChromPeak.FlagValues.time_normalized);
                    Assert.IsTrue(measurement.IsQuantifiable);
                    AssertClose(chromPeak.Area, AlgorithmAdapters.ToChromPeakArea(measurement.Area));
                    AssertClose(chromPeak.BackgroundArea, AlgorithmAdapters.ToChromPeakArea(measurement.BackgroundArea));
                    Assert.AreEqual(chromPeak.Height, (float)measurement.Height);
                    Assert.AreEqual(chromPeak.RetentionTime, (float)measurement.ApexTime);
                    AssertClose(chromPeak.Fwhm, (float)measurement.Fwhm);
                    Assert.AreEqual(chromPeak.IsFwhmDegenerate, (measurement.Flags & PeakFlags.fwhm_degenerate) != 0);
                    bool truncated = (measurement.Flags & PeakFlags.truncated) != 0;
                    Assert.AreEqual(chromPeak.IsTruncated, truncated);
                    if (truncated)
                        truncatedCount++;
                }
            }
            Assert.AreNotEqual(0, truncatedCount);

            // Boundaries that fall on the same point give no peak
            var emptyBounds = new TimeRange(times[30], times[30] + 0.001);
            Assert.IsTrue(new PeakIntegrator(timeIntensitiesList[0]).IntegratePeak((float)emptyBounds.StartTime,
                (float)emptyBounds.EndTime, ChromPeak.FlagValues.time_normalized).IsEmpty);
            foreach (var measurement in integrator.Integrate(new PeakIntegrationInput(peptide, 0,
                         new PrecursorPeak(emptyBounds, emptyBounds.StartTime))))
            {
                Assert.IsFalse(measurement.IsQuantifiable);
            }
        }

        [TestMethod]
        public void TestBuiltInAlgorithmLibrary()
        {
            var library = BuiltInAlgorithmLibrary.INSTANCE;
            Assert.AreEqual(AlgorithmContract.MAJOR, library.ContractMajorVersion);
            var algorithms = library.GetAlgorithms().ToList();
            Assert.AreNotEqual(0, algorithms.Count);
            CollectionAssert.Contains(algorithms, DefaultPeakIntegrationAlgorithm.INSTANCE);
            // Names are stored in documents, so they must be unique and free of whitespace
            Assert.AreEqual(algorithms.Count, algorithms.Select(algorithm => algorithm.Name).Distinct().Count());
            foreach (var algorithm in algorithms)
            {
                Assert.IsFalse(string.IsNullOrEmpty(algorithm.Name));
                Assert.IsFalse(algorithm.Name.Any(char.IsWhiteSpace));
                Assert.IsFalse(string.IsNullOrEmpty(algorithm.DisplayName));
                Assert.IsNotNull(algorithm.Parameters);
            }
        }

        [TestMethod]
        public void TestAlgorithmAdapters()
        {
            var timeIntensities = MakeTimeIntensities(0);
            var chromatogram = AlgorithmAdapters.ToChromatogram(timeIntensities, ChromSource.ms1, 432.1);
            Assert.AreEqual(ChromatogramSource.ms1, chromatogram.Source);
            Assert.AreEqual(timeIntensities.NumPoints, chromatogram.PointCount);
            // The points are shared, not copied
            Assert.AreSame(timeIntensities.Times, chromatogram.Times);
            Assert.AreSame(timeIntensities.Intensities, chromatogram.Intensities);
            foreach (ChromSource chromSource in Enum.GetValues(typeof(ChromSource)))
            {
                Assert.AreEqual(chromSource.ToString(), AlgorithmAdapters.ToChromatogramSource(chromSource).ToString());
            }

            var times = timeIntensities.Times;
            for (float time = times[0] - 0.05f; time < times[times.Count - 1] + 0.05f; time += 0.0037f)
            {
                Assert.AreEqual(timeIntensities.IndexOfNearestTime(time),
                    AlgorithmAdapters.IndexOfNearestTime(times, time));
            }
            Assert.AreEqual(120f, AlgorithmAdapters.ToChromPeakArea(2));
        }

        /// <summary>
        /// Verifies that a score name which Skyline does not recognize, as a chromatogram cache
        /// written with a plug-in score would have, keeps its place in the list of scores.
        /// </summary>
        [TestMethod]
        public void TestUnknownScoreNames()
        {
            const string unknownName = @"SomeLibrary/some_score";
            var knownCalculator = PeakFeatureCalculator.Calculators.OfType<DetailedPeakFeatureCalculator>().First();
            var featureNames = new FeatureNames(new[] { knownCalculator.FullyQualifiedName, unknownName });
            Assert.IsNull(FeatureNames.CalculatorFromTypeName(unknownName));
            Assert.IsNull(FeatureNames.CalculatorFromTypeName(null));
            var calculators = new DetailedFeatureCalculators(featureNames.AsDetailedCalculators());
            Assert.AreEqual(2, calculators.Count);
            CollectionAssert.AreEqual(featureNames.ToList(), calculators.FeatureNames.ToList());
            Assert.IsInstanceOfType(calculators[0], knownCalculator.GetType());
            Assert.IsInstanceOfType(calculators[1], typeof(UnknownPeakFeatureCalculator));
            Assert.AreEqual(unknownName, calculators[1].FullyQualifiedName);
            Assert.AreEqual(unknownName, calculators[1].Name);
            Assert.IsTrue(float.IsNaN(calculators[1].Calculate(null, null)));

            // A stored value of an unknown score is shown under its name
            var featureScores = new FeatureScores(featureNames, new[] { float.NaN, 1.5f });
            StringAssert.Contains(featureScores.ToString(), unknownName);

            // A scoring model identifies its scores by name, and cannot use a score that is not there
            var featureCalculator = new FeatureCalculator(knownCalculator.FullyQualifiedName, 1);
            Assert.AreEqual(knownCalculator.FullyQualifiedName,
                PeakFeatureCalculator.GetCalculator(featureCalculator.Name).FullyQualifiedName);
            // A calculator class that is not among the standard calculators can still be named
            Assert.IsInstanceOfType(PeakFeatureCalculator.GetCalculator(typeof(MQuestShapeCalc).FullName),
                typeof(MQuestShapeCalc));
            AssertEx.ThrowsException<InvalidDataException>(() => PeakFeatureCalculator.GetCalculator(typeof(double).FullName));
            AssertEx.ThrowsException<InvalidDataException>(() => PeakFeatureCalculator.GetCalculator(unknownName),
                string.Format(ScoringResources.PeakFeatureCalculator_GetCalculator_The_peak_score___0___is_not_available_,
                    unknownName));
        }

        /// <summary>
        /// Makes a chromatogram on an evenly spaced grid with two peaks, a third cut off at the end, a sloping
        /// background and
        /// some repeatable noise.
        /// </summary>
        private static TimeIntensities MakeTimeIntensities(int seed)
        {
            const int pointCount = 160;
            var random = new Random(seed);
            var times = Enumerable.Range(0, pointCount).Select(i => 10 + i * 0.02f).ToArray();
            var intensities = new float[pointCount];
            for (int i = 0; i < pointCount; i++)
            {
                double mainPeak = (1000 + 400 * seed) * Math.Exp(-Math.Pow((i - 60) / 5.0, 2) / 2);
                double smallPeak = 300 * Math.Exp(-Math.Pow((i - 120) / 4.0, 2) / 2);
                // A peak cut off by the end of the chromatogram
                double edgePeak = 500 * Math.Exp(-Math.Pow((i - (pointCount - 1)) / 4.0, 2) / 2);
                double background = 20 + 0.5 * i;
                intensities[i] = (float)(mainPeak + smallPeak + edgePeak + background + 10 * random.NextDouble());
            }
            return new TimeIntensities(times, intensities, null, null);
        }

        private static void AssertClose(float expected, float actual)
        {
            Assert.AreEqual(expected, actual, Math.Abs(expected) * 1e-6);
        }
    }
}

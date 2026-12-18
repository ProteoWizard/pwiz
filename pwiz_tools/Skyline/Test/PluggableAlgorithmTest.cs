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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Algorithms;
using pwiz.Algorithms.Example;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Results.Algorithms;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.SkylineTest.MSstats.Normalization;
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
        /// Verifies that the peak integration algorithm named by the document settings is the one
        /// that measures a peak, and that it is given all of the transitions together.
        /// </summary>
        [TestMethod]
        public void TestPeakIntegrationAlgorithmSetting()
        {
            // The setting is saved in the document
            var reference = new AlgorithmReference(TestAlgorithmLibrary.NAME, TotalAreaAlgorithm.NAME,
                new[] { new KeyValuePair<string, string>(TotalAreaAlgorithm.PARAM_SCALE, @"2") });
            var integration = new TransitionIntegration().ChangeIntegrateAll(true).ChangePeakIntegrator(reference);
            AssertEx.Serializable(integration, Assert.AreEqual, false);
            AssertEx.Serializable(integration.ChangeSynchronizedIntegration(@"Condition", false, new[] { @"a", @"b" }),
                Assert.AreEqual, false);
            AssertEx.Serializable(new TransitionIntegration().ChangePeakIntegrator(
                new AlgorithmReference(BuiltInAlgorithmLibrary.NAME, DefaultPeakIntegrationAlgorithm.NAME)), Assert.AreEqual, false);
            Assert.AreNotEqual(integration, integration.ChangePeakIntegrator(null));
            Assert.AreEqual(reference, new AlgorithmReference(reference.Library, reference.Algorithm, reference.Parameters));
            Assert.AreNotEqual(reference, new AlgorithmReference(reference.Library, reference.Algorithm));

            // An algorithm that is not installed is reported by name
            var settings = SrmSettingsList.GetDefault();
            settings = settings.ChangeTransitionSettings(
                settings.TransitionSettings.ChangeIntegration(integration));
            AssertEx.ThrowsException<InvalidDataException>(() => AlgorithmIntegration.Create(settings, null, null),
                string.Format(
                    ResultsResources.AlgorithmRegistry_GetAlgorithm_The_algorithm___0___from___1___is_not_available__Install_the_tool_that_provides_it_,
                    reference.Algorithm, reference.Library));
            Assert.IsNull(AlgorithmIntegration.Create(SrmSettingsList.GetDefault(), null, null));
            // A document with the setting is valid against the document schema
            AssertEx.Serializable(new SrmDocument(settings));

            AlgorithmRegistry.Register(new TestAlgorithmLibrary());
            try
            {
                var algorithmIntegration = AlgorithmIntegration.Create(settings, null, null);
                Assert.IsNotNull(algorithmIntegration);
                var timeIntensitiesList = new[] { 0, 1, 2 }.Select(MakeTimeIntensities).ToList();
                var times = timeIntensitiesList[0].Times;
                float startTime = times[40];
                float endTime = times[80];
                var peakGroupIntegrator = new PeakGroupIntegrator(FullScanAcquisitionMethod.None, null, algorithmIntegration);
                var peakIntegrators = timeIntensitiesList.Select(timeIntensities =>
                        new PeakIntegrator(peakGroupIntegrator, ChromSource.fragment, null, timeIntensities, null))
                    .ToList();
                peakIntegrators.ForEach(peakGroupIntegrator.AddPeakIntegrator);
                int integrateCount = TotalAreaAlgorithm.IntegrateCount;
                for (int i = 0; i < peakIntegrators.Count; i++)
                {
                    var chromPeak = peakIntegrators[i].IntegratePeak(startTime, endTime, 0);
                    // The area is twice the area under the points because of the parameter value.
                    double expectedArea = 2 * GetTotalArea(timeIntensitiesList[i], 40, 80);
                    Assert.AreEqual(expectedArea * AlgorithmAdapters.AREA_UNITS_PER_MINUTE, chromPeak.Area, expectedArea * 1e-4);
                    Assert.AreEqual(0f, chromPeak.BackgroundArea);
                    Assert.AreEqual(startTime, chromPeak.StartTime);
                    Assert.AreEqual(endTime, chromPeak.EndTime);
                    Assert.AreEqual(times[60], chromPeak.RetentionTime);
                    Assert.AreEqual(timeIntensitiesList[i].Intensities[60], chromPeak.Height);
                    Assert.AreEqual((short)41, chromPeak.PointsAcross);
                    Assert.IsTrue((chromPeak.Flags & ChromPeak.FlagValues.has_peak_shape) != 0);

                    // The same peak measured by Skyline has background taken away
                    var defaultPeak = new PeakIntegrator(timeIntensitiesList[i]).IntegratePeak(startTime, endTime,
                        ChromPeak.FlagValues.time_normalized);
                    Assert.AreNotEqual(0f, defaultPeak.BackgroundArea);
                    Assert.IsTrue(defaultPeak.Area < chromPeak.Area);
                }
                // All of the transitions were measured in one call to the algorithm
                Assert.AreEqual(integrateCount + 1, TotalAreaAlgorithm.IntegrateCount);
                Assert.AreEqual(peakIntegrators.Count, TotalAreaAlgorithm.LastTransitionCount);

                // A peak which the algorithm cannot measure is an empty peak
                Assert.IsTrue(peakIntegrators[0].IntegratePeak(times[10], times[10] + 0.001f, 0).IsEmpty);
            }
            finally
            {
                Assert.IsTrue(AlgorithmRegistry.Unregister(TestAlgorithmLibrary.NAME));
            }
            Assert.IsNull(AlgorithmRegistry.FindAlgorithm<IPeakIntegrationAlgorithm>(TestAlgorithmLibrary.NAME,
                TotalAreaAlgorithm.NAME));
            Assert.IsFalse(AlgorithmRegistry.Unregister(BuiltInAlgorithmLibrary.NAME));
        }

        /// <summary>
        /// Tests the integration which takes away the baseline of a background method, with a
        /// peak whose area can be worked out by hand.
        /// </summary>
        [TestMethod]
        public void TestBaselinePeakIntegrationAlgorithm()
        {
            // A triangle 1000 high from 4 to 6 minutes on top of a level signal of 100
            var times = Enumerable.Range(0, 101).Select(i => i * 0.1f).ToArray();
            var intensities = times.Select(time => 100 + 1000 * Math.Max(0f, 1 - Math.Abs(time - 5))).ToArray();
            var chromatogram = new Chromatogram(times, intensities, ChromatogramSource.fragment, 600);
            var peptide = new PeptideChromatograms(@"PEPTIDER", @"PEPTIDER",
                new[] { new PrecursorChromatograms(@"PEPTIDER++", 500, 2, @"light", false, new[] { chromatogram, chromatogram }) }, PeakContext.EMPTY);
            var integrator = BaselinePeakIntegrationAlgorithm.INSTANCE.CreateIntegrator(new Dictionary<string, string>());
            Assert.IsFalse(BaselinePeakIntegrationAlgorithm.INSTANCE.HandlesBackground);
            var baseline = times.Select(time => 100f).ToArray();
            const double tolerance = 0.01;

            // The first transition has a baseline and the second has no background
            var precursorPeak = new PrecursorPeak(new TimeRange(4, 6), 5);
            var measurements = integrator.Integrate(new PeakIntegrationInput(peptide, 0, precursorPeak, new[] { baseline, null }));
            Assert.AreEqual(2, measurements.Count);
            Assert.AreEqual(1000, measurements[0].Area, tolerance);
            Assert.AreEqual(200, measurements[0].BackgroundArea, tolerance);
            Assert.AreEqual(1000, measurements[0].Height, tolerance);
            Assert.AreEqual(5, measurements[0].ApexTime, 1e-5);
            Assert.AreEqual(1, measurements[0].Fwhm, 1e-4);
            Assert.AreEqual(PeakFlags.none, measurements[0].Flags);
            Assert.AreEqual(1200, measurements[1].Area, tolerance);
            Assert.AreEqual(0, measurements[1].BackgroundArea);
            Assert.AreEqual(1100, measurements[1].Height, tolerance);

            // Boundaries between points are used as they are: each end loses a triangle 0.05 wide and 50 high
            measurements = integrator.Integrate(new PeakIntegrationInput(peptide, 0,
                new PrecursorPeak(new TimeRange(4.05, 5.95), 5), new[] { baseline, baseline }));
            Assert.AreEqual(1000 - 2 * 0.5 * 0.05 * 50, measurements[0].Area, tolerance);
            Assert.AreEqual(190, measurements[0].BackgroundArea, tolerance);
            Assert.AreEqual(1, measurements[0].Fwhm, 1e-4);

            // With no baselines at all there is no background
            measurements = integrator.Integrate(new PeakIntegrationInput(peptide, 0, precursorPeak));
            Assert.AreEqual(1200, measurements[0].Area, tolerance);
            Assert.AreEqual(0, measurements[0].BackgroundArea);

            // A baseline above the signal takes away all of the signal and no more
            var highBaseline = times.Select(time => 5000f).ToArray();
            measurements = integrator.Integrate(new PeakIntegrationInput(peptide, 0, precursorPeak, new[] { highBaseline, null }));
            Assert.IsTrue(measurements[0].IsQuantifiable);
            Assert.AreEqual(0, measurements[0].Area, tolerance);
            Assert.AreEqual(1200, measurements[0].BackgroundArea, tolerance);

            // A peak which ends at the same time it starts, or is outside the chromatogram, has no measurement
            Assert.IsFalse(integrator.Integrate(new PeakIntegrationInput(peptide, 0,
                new PrecursorPeak(new TimeRange(5, 5), 5)))[0].IsQuantifiable);
            Assert.IsFalse(integrator.Integrate(new PeakIntegrationInput(peptide, 0,
                new PrecursorPeak(new TimeRange(20, 21), 20.5)))[0].IsQuantifiable);

            // Half of the peak at the end of the chromatogram is truncated
            var truncatedChromatogram = new Chromatogram(times.Take(51).ToArray(), intensities.Take(51).ToArray(),
                ChromatogramSource.fragment, 600);
            var truncatedPeptide = new PeptideChromatograms(@"PEPTIDER", @"PEPTIDER",
                new[] { new PrecursorChromatograms(@"PEPTIDER++", 500, 2, @"light", false, new[] { truncatedChromatogram }) }, PeakContext.EMPTY);
            measurements = integrator.Integrate(new PeakIntegrationInput(truncatedPeptide, 0, precursorPeak,
                new[] { baseline.Take(51).ToArray() }));
            Assert.AreEqual(500, measurements[0].Area, tolerance);
            Assert.AreEqual(PeakFlags.truncated | PeakFlags.fwhm_degenerate, measurements[0].Flags);

            // A baseline moves to other times along straight lines, and is level beyond its ends
            CollectionAssert.AreEqual(new[] { 10f, 10f, 15f, 20f, 25f, 30f, 30f },
                AlgorithmIntegration.ResampleBaseline(new[] { 1f, 2f, 3f }, new[] { 10f, 20f, 30f },
                    new[] { 0f, 1f, 1.5f, 2f, 2.5f, 3f, 4f }));
        }

        /// <summary>
        /// Tests that a background method named in the settings decides the background of a peak.
        /// </summary>
        [TestMethod]
        public void TestBackgroundAlgorithmSetting()
        {
            var reference = new AlgorithmReference(TestAlgorithmLibrary.NAME, LevelBackgroundAlgorithm.NAME,
                new[] { new KeyValuePair<string, string>(LevelBackgroundAlgorithm.PARAM_LEVEL, @"25") });
            var integration = new TransitionIntegration().ChangeBackgroundEstimator(reference);
            AssertEx.Serializable(integration, Assert.AreEqual, false);
            Assert.AreNotEqual(integration, new TransitionIntegration());
            var settings = SrmSettingsList.GetDefault();
            settings = settings.ChangeTransitionSettings(settings.TransitionSettings.ChangeIntegration(integration));
            AssertEx.Serializable(new SrmDocument(settings));
            AssertEx.ThrowsException<InvalidDataException>(() => AlgorithmIntegration.Create(settings, null, null),
                string.Format(
                    ResultsResources.AlgorithmRegistry_GetAlgorithm_The_algorithm___0___from___1___is_not_available__Install_the_tool_that_provides_it_,
                    reference.Algorithm, reference.Library));

            AlgorithmRegistry.Register(new TestAlgorithmLibrary());
            try
            {
                var timeIntensities = MakeTimeIntensities(0);
                var times = timeIntensities.Times;
                float startTime = times[40];
                float endTime = times[80];
                double totalArea = GetTotalArea(timeIntensities, 40, 80);
                double backgroundArea = 25.0 * (endTime - startTime);

                // A background method on its own: the area under the points less the level background
                var chromPeak = IntegratePeak(settings, timeIntensities, startTime, endTime);
                Assert.AreEqual((totalArea - backgroundArea) * AlgorithmAdapters.AREA_UNITS_PER_MINUTE, chromPeak.Area,
                    totalArea * 1e-2);
                Assert.AreEqual(backgroundArea * AlgorithmAdapters.AREA_UNITS_PER_MINUTE, chromPeak.BackgroundArea,
                    backgroundArea * 1e-3);
                Assert.AreEqual(timeIntensities.Intensities[60] - 25, chromPeak.Height, 1e-3);
                Assert.AreEqual(times[60], chromPeak.RetentionTime);

                // With the default value of the parameter
                var defaultSettings = settings.ChangeTransitionSettings(settings.TransitionSettings.ChangeIntegration(
                    integration.ChangeBackgroundEstimator(new AlgorithmReference(reference.Library, reference.Algorithm))));
                chromPeak = IntegratePeak(defaultSettings, timeIntensities, startTime, endTime);
                Assert.AreEqual(10.0 * (endTime - startTime) * AlgorithmAdapters.AREA_UNITS_PER_MINUTE,
                    chromPeak.BackgroundArea, backgroundArea * 1e-3);

                // An integration method which deals with background itself is not affected
                var ownBackgroundSettings = settings.ChangeTransitionSettings(settings.TransitionSettings.ChangeIntegration(
                    integration.ChangePeakIntegrator(new AlgorithmReference(TestAlgorithmLibrary.NAME, TotalAreaAlgorithm.NAME))));
                chromPeak = IntegratePeak(ownBackgroundSettings, timeIntensities, startTime, endTime);
                Assert.AreEqual(totalArea * AlgorithmAdapters.AREA_UNITS_PER_MINUTE, chromPeak.Area, totalArea * 1e-2);
                Assert.AreEqual(0f, chromPeak.BackgroundArea);

                // An estimator which returns the wrong number of values is reported
                var badSettings = settings.ChangeTransitionSettings(settings.TransitionSettings.ChangeIntegration(
                    integration.ChangeBackgroundEstimator(new AlgorithmReference(reference.Library, reference.Algorithm,
                        new[] { new KeyValuePair<string, string>(LevelBackgroundAlgorithm.PARAM_LEVEL, @"-1") }))));
                AssertEx.ThrowsException<InvalidDataException>(
                    () => IntegratePeak(badSettings, timeIntensities, startTime, endTime),
                    string.Format(
                        ResultsResources.AlgorithmIntegration_EstimateBaseline_The_background_algorithm___0___returned__1__values_for_a_chromatogram_with__2__points_,
                        LevelBackgroundAlgorithm.NAME, 1, timeIntensities.NumPoints));
            }
            finally
            {
                Assert.IsTrue(AlgorithmRegistry.Unregister(TestAlgorithmLibrary.NAME));
            }
        }

        /// <summary>
        /// Tests loading an algorithm library from an assembly which is not part of Skyline, and
        /// measuring a peak with one of its algorithms.
        /// </summary>
        [TestMethod]
        public void TestAlgorithmLibraryLoader()
        {
            // The library is loaded from a copy of the assembly in a folder of its own, as a
            // library which a user installed would be
            TestContext.EnsureTestResultsDir();
            string libraryFolder = TestContext.GetTestResultsPath(@"AlgorithmLibrary");
            Directory.CreateDirectory(libraryFolder);
            string sourcePath = typeof(ExampleAlgorithmLibrary).Assembly.Location;
            string assemblyPath = Path.Combine(libraryFolder, Path.GetFileName(sourcePath));
            File.Copy(sourcePath, assemblyPath, true);

            Assert.IsNull(AlgorithmRegistry.FindAlgorithm<IBackgroundAlgorithm>(ExampleAlgorithmLibrary.NAME,
                LinearBackgroundAlgorithm.NAME));
            var library = AlgorithmLibraryLoader.Load(assemblyPath);
            try
            {
                Assert.AreEqual(ExampleAlgorithmLibrary.NAME, library.Name);
                // The library came from the copy, so its types are not the ones this test was compiled with
                Assert.AreNotSame(typeof(ExampleAlgorithmLibrary), library.GetType());
                Assert.AreEqual(typeof(ExampleAlgorithmLibrary).FullName, library.GetType().FullName);
                CollectionAssert.Contains(AlgorithmRegistry.Libraries.ToList(), library);
                var backgroundAlgorithm = AlgorithmRegistry.FindAlgorithm<IBackgroundAlgorithm>(
                    ExampleAlgorithmLibrary.NAME, LinearBackgroundAlgorithm.NAME);
                Assert.IsNotNull(backgroundAlgorithm);
                Assert.IsNotNull(AlgorithmRegistry.FindAlgorithm<IPeakDetectionAlgorithm>(
                    ExampleAlgorithmLibrary.NAME, HighestPointPeakDetectionAlgorithm.NAME));
                // The file is not in use, so the library can be updated or removed while Skyline is running
                File.Delete(assemblyPath);

                // Measure a peak with the background of the library: a line between the boundaries
                var settings = SrmSettingsList.GetDefault();
                settings = settings.ChangeTransitionSettings(settings.TransitionSettings.ChangeIntegration(
                    settings.TransitionSettings.Integration.ChangeBackgroundEstimator(
                        new AlgorithmReference(ExampleAlgorithmLibrary.NAME, LinearBackgroundAlgorithm.NAME))));
                var timeIntensities = MakeTimeIntensities(0);
                float startTime = timeIntensities.Times[40];
                float endTime = timeIntensities.Times[80];
                var chromPeak = IntegratePeak(settings, timeIntensities, startTime, endTime);
                double totalArea = GetTotalArea(timeIntensities, 40, 80);
                double backgroundArea = (timeIntensities.Intensities[40] + timeIntensities.Intensities[80]) / 2.0 *
                                        (endTime - startTime);
                // The background is a little less than the area under the line, because it is never more than the signal
                double tolerance = backgroundArea * AlgorithmAdapters.AREA_UNITS_PER_MINUTE * 0.01;
                Assert.AreEqual(backgroundArea * AlgorithmAdapters.AREA_UNITS_PER_MINUTE, chromPeak.BackgroundArea, tolerance);
                Assert.AreEqual((totalArea - backgroundArea) * AlgorithmAdapters.AREA_UNITS_PER_MINUTE, chromPeak.Area, tolerance);
            }
            finally
            {
                Assert.IsTrue(AlgorithmRegistry.Unregister(ExampleAlgorithmLibrary.NAME));
            }

            // A file which is not an assembly, and an assembly which is not an algorithm library
            string textPath = Path.Combine(libraryFolder, @"NotAnAssembly.dll");
            File.WriteAllText(textPath, @"text");
            AssertEx.ThrowsException<InvalidDataException>(() => AlgorithmLibraryLoader.Load(textPath),
                string.Format(ResultsResources.AlgorithmLibraryLoader_Load_Failed_to_load_the_algorithm_library___0___,
                    textPath));
            string contractPath = Path.Combine(libraryFolder, @"NotALibrary.dll");
            File.Copy(typeof(IAlgorithmLibrary).Assembly.Location, contractPath, true);
            AssertEx.ThrowsException<InvalidDataException>(() => AlgorithmLibraryLoader.Load(contractPath),
                string.Format(ResultsResources.AlgorithmLibraryLoader_Load_The_file___0___is_not_an_algorithm_library_,
                    contractPath));
            string missingPath = Path.Combine(libraryFolder, @"Missing.dll");
            AssertEx.ThrowsException<InvalidDataException>(() => AlgorithmLibraryLoader.Load(missingPath),
                string.Format(ResultsResources.AlgorithmLibraryLoader_Load_Failed_to_load_the_algorithm_library___0___,
                    missingPath));
        }

        /// <summary>
        /// Tests normalization by an algorithm from an algorithm library: the abundances the
        /// algorithm is given, and the normalized values which come back through the two places
        /// where Skyline normalizes.
        /// </summary>
        [TestMethod]
        public void TestAlgorithmNormalization()
        {
            SrmDocument document;
            using (var stream = typeof(MsStatsNormalizationTest).Assembly.GetManifestResourceStream(
                       typeof(MsStatsNormalizationTest), @"BrudererSubset.sky"))
            {
                document = (SrmDocument)new XmlSerializer(typeof(SrmDocument)).Deserialize(stream);
            }
            var reference = new AlgorithmReference(ExampleAlgorithmLibrary.NAME, MedianCenteringNormalizationAlgorithm.NAME);
            var method = new NormalizationMethod.Algorithm(reference);
            // The method is saved by a name which says which algorithm it is
            var methodFromName = NormalizationMethod.FromName(method.Name) as NormalizationMethod.Algorithm;
            Assert.IsNotNull(methodFromName);
            Assert.AreEqual(method, methodFromName);
            Assert.AreEqual(reference, methodFromName.Reference);
            var quantification = document.Settings.PeptideSettings.Quantification.ChangeNormalizationMethod(method);
            var quantificationDocument = document.ChangeSettings(document.Settings.ChangePeptideSettings(
                document.Settings.PeptideSettings.ChangeAbsoluteQuantification(quantification)));
            // The setting is saved in a document, and is valid against the document schema
            var defaultSettings = SrmSettingsList.GetDefault();
            AssertEx.Serializable(new SrmDocument(defaultSettings.ChangePeptideSettings(
                defaultSettings.PeptideSettings.ChangeAbsoluteQuantification(quantification))));

            var firstPeptide = document.Molecules.First();
            var firstTransitionGroup = firstPeptide.TransitionGroups.First();
            var firstChromInfo = firstTransitionGroup.Results[0].First();

            // While the library is not loaded there are no normalized values, and the reason is known
            CollectionAssert.DoesNotContain(NormalizationMethod.ListNormalizationMethods(document).ToList(), method);
            Assert.IsNull(new NormalizedValueCalculator(document).GetTransitionGroupValue(method, firstPeptide,
                firstTransitionGroup, 0, firstChromInfo));
            Assert.AreEqual(string.Format(
                    ResultsResources.AlgorithmRegistry_GetAlgorithm_The_algorithm___0___from___1___is_not_available__Install_the_tool_that_provides_it_,
                    reference.Algorithm, reference.Library),
                NormalizationData.GetNormalizationData(document, false, null).GetAlgorithmNormalization(reference).ErrorMessage);

            AlgorithmRegistry.Register(new ExampleAlgorithmLibrary());
            try
            {
                // The algorithms of a library which is loaded are offered with the other normalization methods
                CollectionAssert.Contains(NormalizationMethod.ListNormalizationMethods(document).ToList(), method);
                Assert.AreEqual(new MedianCenteringNormalizationAlgorithm().DisplayName, method.Label);

                var normalizationData = NormalizationData.GetNormalizationData(document, false, null);
                var normalization = normalizationData.GetAlgorithmNormalization(reference);
                Assert.IsNull(normalization.ErrorMessage);
                Assert.AreSame(normalization, normalizationData.GetAlgorithmNormalization(reference));

                // One row for each peptide and one column for each result file
                var matrix = normalization.Matrix;
                Assert.AreEqual(AbundanceLevel.peptide, matrix.Level);
                Assert.AreEqual(document.MoleculeCount, matrix.FeatureCount);
                var sampleIndexes = new Dictionary<Tuple<int, int>, int>();
                var chromatogramSets = document.Settings.MeasuredResults.Chromatograms;
                for (int replicateIndex = 0; replicateIndex < chromatogramSets.Count; replicateIndex++)
                {
                    foreach (var fileInfo in chromatogramSets[replicateIndex].MSDataFileInfos)
                    {
                        Assert.AreEqual(chromatogramSets[replicateIndex].Name, matrix.Samples[sampleIndexes.Count].Name);
                        sampleIndexes.Add(Tuple.Create(replicateIndex, fileInfo.FileId.GlobalIndex), sampleIndexes.Count);
                    }
                }
                Assert.AreEqual(sampleIndexes.Count, matrix.SampleCount);
                Assert.IsTrue(matrix.SampleCount > 1);

                // After normalization every sample has the same median
                var normalizedValues = normalization.Result.NormalizedLog2Values;
                var medians = Enumerable.Range(0, matrix.SampleCount).Select(sampleIndex => GetMedian(
                    Enumerable.Range(0, matrix.FeatureCount).Select(featureIndex => normalizedValues[featureIndex, sampleIndex])
                        .Where(value => !double.IsNaN(value)))).ToList();
                foreach (double median in medians)
                {
                    Assert.AreEqual(medians[0], median, 1e-9);
                }
                // which they did not have before
                var shifts = normalization.Result.SampleDiagnostics[MedianCenteringNormalizationAlgorithm.DIAGNOSTIC_SHIFT];
                Assert.IsTrue(shifts.Max() - shifts.Min() > 1e-3);

                // The normalized area of each precursor is its area multiplied by the factor for the peptide and file
                var calculator = new NormalizedValueCalculator(document, normalizationData);
                int valueCount = 0;
                foreach (var peptideDocNode in document.Molecules)
                {
                    foreach (var transitionGroup in peptideDocNode.TransitionGroups)
                    {
                        for (int replicateIndex = 0; replicateIndex < chromatogramSets.Count; replicateIndex++)
                        {
                            foreach (var chromInfo in transitionGroup.Results[replicateIndex])
                            {
                                double? adjustment = normalization.GetLog2Adjustment(peptideDocNode, replicateIndex, chromInfo.FileId);
                                double? normalizedArea = calculator.GetTransitionGroupValue(method, peptideDocNode,
                                    transitionGroup, replicateIndex, chromInfo);
                                if (!adjustment.HasValue || !chromInfo.Area.HasValue)
                                {
                                    Assert.IsNull(normalizedArea);
                                    continue;
                                }
                                Assert.AreEqual(shifts[sampleIndexes[Tuple.Create(replicateIndex, chromInfo.FileId.GlobalIndex)]],
                                    adjustment.Value, 1e-9);
                                Assert.IsNotNull(normalizedArea);
                                double expectedArea = chromInfo.Area.Value * Math.Pow(2, adjustment.Value);
                                Assert.AreEqual(expectedArea, normalizedArea.Value, expectedArea * 1e-6);
                                valueCount++;
                            }
                        }
                    }
                }
                Assert.AreNotEqual(0, valueCount);
                // A whole result file has no one normalization factor
                Assert.IsTrue(calculator.TryGetDenominator(method, 0, firstChromInfo.FileId, out double? fileDenominator));
                Assert.IsNull(fileDenominator);

                // The abundance of a peptide when the method is the one in the quantification settings
                var peptideGroupDocNode = quantificationDocument.MoleculeGroups.First();
                var quantifiedPeptide = peptideGroupDocNode.Molecules.First();
                var normalizedQuantifier = PeptideQuantifier.GetPeptideQuantifier(
                    NormalizationData.LazyNormalizationData(quantificationDocument), quantificationDocument.Settings,
                    peptideGroupDocNode.PeptideGroup, quantifiedPeptide);
                var rawSettings = quantificationDocument.Settings.ChangePeptideSettings(
                    quantificationDocument.Settings.PeptideSettings.ChangeAbsoluteQuantification(
                        quantification.ChangeNormalizationMethod(NormalizationMethod.NONE)));
                var rawQuantifier = PeptideQuantifier.GetPeptideQuantifier(
                    NormalizationData.LazyNormalizationData(quantificationDocument), rawSettings,
                    peptideGroupDocNode.PeptideGroup, quantifiedPeptide);
                double? normalizedAbundance = normalizedQuantifier.SumQuantities(
                    normalizedQuantifier.GetTransitionIntensities(quantificationDocument.Settings, 0, false).Values);
                double? rawAbundance = rawQuantifier.SumQuantities(
                    rawQuantifier.GetTransitionIntensities(quantificationDocument.Settings, 0, false).Values);
                Assert.IsNotNull(normalizedAbundance);
                Assert.IsNotNull(rawAbundance);
                double? peptideAdjustment = normalization.GetLog2Adjustment(quantifiedPeptide, 0,
                    chromatogramSets[0].MSDataFileInfos[0].FileId);
                Assert.IsNotNull(peptideAdjustment);
                Assert.AreEqual(rawAbundance.Value * Math.Pow(2, peptideAdjustment.Value), normalizedAbundance.Value,
                    normalizedAbundance.Value * 1e-6);
            }
            finally
            {
                Assert.IsTrue(AlgorithmRegistry.Unregister(ExampleAlgorithmLibrary.NAME));
            }
        }

        private static double GetMedian(IEnumerable<double> values)
        {
            var sortedValues = values.OrderBy(value => value).ToList();
            Assert.AreNotEqual(0, sortedValues.Count);
            return sortedValues.Count % 2 == 1
                ? sortedValues[sortedValues.Count / 2]
                : (sortedValues[sortedValues.Count / 2 - 1] + sortedValues[sortedValues.Count / 2]) / 2;
        }

        private static ChromPeak IntegratePeak(SrmSettings settings, TimeIntensities timeIntensities, float startTime,
            float endTime)
        {
            var algorithmIntegration = AlgorithmIntegration.Create(settings, null, null);
            Assert.IsNotNull(algorithmIntegration);
            var peakGroupIntegrator = new PeakGroupIntegrator(FullScanAcquisitionMethod.None, null, algorithmIntegration);
            var peakIntegrator = new PeakIntegrator(peakGroupIntegrator, ChromSource.fragment, null, timeIntensities, null);
            peakGroupIntegrator.AddPeakIntegrator(peakIntegrator);
            return peakIntegrator.IntegratePeak(startTime, endTime, 0);
        }

        private static double GetTotalArea(TimeIntensities timeIntensities, int startIndex, int endIndex)
        {
            double area = 0;
            for (int i = startIndex; i < endIndex; i++)
            {
                area += (timeIntensities.Intensities[i] + timeIntensities.Intensities[i + 1]) / 2.0 *
                        (timeIntensities.Times[i + 1] - timeIntensities.Times[i]);
            }
            return area;
        }

        private class TestAlgorithmLibrary : IAlgorithmLibrary
        {
            public const string NAME = "PluggableAlgorithmTest";
            public string Name { get { return NAME; } }
            public string DisplayName { get { return NAME; } }
            public string Version { get { return @"1.0"; } }
            public int ContractMajorVersion { get { return AlgorithmContract.MAJOR; } }

            public IEnumerable<IAlgorithm> GetAlgorithms()
            {
                yield return new TotalAreaAlgorithm();
                yield return new LevelBackgroundAlgorithm();
            }
        }

        /// <summary>
        /// A background which is the same everywhere: the value of a parameter. A negative
        /// value makes the estimator return a baseline of the wrong length.
        /// </summary>
        private class LevelBackgroundAlgorithm : IBackgroundAlgorithm
        {
            public const string NAME = "level";
            public const string PARAM_LEVEL = "level";

            public string Name { get { return NAME; } }
            public string DisplayName { get { return NAME; } }
            public string Description { get { return null; } }

            public IReadOnlyList<AlgorithmParameter> Parameters
            {
                get
                {
                    return new[]
                    {
                        new AlgorithmParameter(PARAM_LEVEL, PARAM_LEVEL, AlgorithmParameterType.number, null, @"10")
                    };
                }
            }

            public ChromatogramSampling Sampling { get { return ChromatogramSampling.shared_uniform_grid; } }

            public IBackgroundEstimator CreateEstimator(IReadOnlyDictionary<string, string> parameters)
            {
                return new Estimator(float.Parse(parameters[PARAM_LEVEL], CultureInfo.InvariantCulture));
            }

            private class Estimator : IBackgroundEstimator
            {
                private readonly float _level;

                public Estimator(float level)
                {
                    _level = level;
                }

                public float[] EstimateBaseline(Chromatogram chromatogram, TimeRange bounds)
                {
                    if (_level < 0)
                        return new float[1];
                    return chromatogram.Times.Select(time => _level).ToArray();
                }
            }
        }

        /// <summary>
        /// Integration with no background: the area under the points between the boundaries,
        /// multiplied by a parameter.
        /// </summary>
        private class TotalAreaAlgorithm : IPeakIntegrationAlgorithm
        {
            public const string NAME = "total_area";
            public const string PARAM_SCALE = "scale";
            public static int IntegrateCount;
            public static int LastTransitionCount;

            public string Name { get { return NAME; } }
            public string DisplayName { get { return NAME; } }
            public string Description { get { return null; } }

            public IReadOnlyList<AlgorithmParameter> Parameters
            {
                get
                {
                    return new[]
                    {
                        new AlgorithmParameter(PARAM_SCALE, PARAM_SCALE, AlgorithmParameterType.number, null, @"1", null, false)
                    };
                }
            }

            public ChromatogramSampling Sampling { get { return ChromatogramSampling.as_acquired; } }
            public bool HandlesBackground { get { return true; } }
            public IReadOnlyList<PeakValueInfo> Values { get { return Array.Empty<PeakValueInfo>(); } }

            public IPeakIntegrator CreateIntegrator(IReadOnlyDictionary<string, string> parameters)
            {
                return new Integrator(double.Parse(parameters[PARAM_SCALE], CultureInfo.InvariantCulture));
            }

            private class Integrator : IPeakIntegrator
            {
                private readonly double _scale;

                public Integrator(double scale)
                {
                    _scale = scale;
                }

                public IReadOnlyList<PeakMeasurement> Integrate(PeakIntegrationInput input)
                {
                    IntegrateCount++;
                    LastTransitionCount = input.Precursor.Chromatograms.Count;
                    return input.Precursor.Chromatograms.Select((chromatogram, i) =>
                        IntegrateChromatogram(chromatogram, input.Peak.GetTransitionBounds(i))).ToList();
                }

                private PeakMeasurement IntegrateChromatogram(Chromatogram chromatogram, TimeRange bounds)
                {
                    var indexes = Enumerable.Range(0, chromatogram.PointCount)
                        .Where(i => bounds.Contains(chromatogram.Times[i])).ToList();
                    if (indexes.Count < 2)
                        return PeakMeasurement.NOT_QUANTIFIABLE;
                    double area = 0;
                    for (int i = indexes[0]; i < indexes[indexes.Count - 1]; i++)
                    {
                        area += (chromatogram.Intensities[i] + chromatogram.Intensities[i + 1]) / 2.0 *
                                (chromatogram.Times[i + 1] - chromatogram.Times[i]);
                    }
                    int apexIndex = indexes.OrderByDescending(i => chromatogram.Intensities[i]).First();
                    return new PeakMeasurement(area * _scale, 0, chromatogram.Intensities[apexIndex],
                        chromatogram.Times[apexIndex], bounds.Width);
                }
            }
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

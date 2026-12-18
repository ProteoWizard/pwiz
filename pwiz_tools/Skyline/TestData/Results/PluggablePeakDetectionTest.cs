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
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;
using pwiz.Algorithms;
using pwiz.Algorithms.Example;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Results.Algorithms;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestData.Results
{
    /// <summary>
    /// Imports results with a peak detection algorithm from a library other than Skyline's own,
    /// and verifies that the peaks in the document are the ones the algorithm found.
    /// </summary>
    [TestClass]
    public class PluggablePeakDetectionTest : AbstractUnitTestEx
    {
        private const string ZIP_FILE = @"TestData\Results\AsymDIA.zip";

        [TestMethod]
        public void TestPluggablePeakDetection()
        {
            TestFilesDir = new TestFilesDir(TestContext, ZIP_FILE);
            string docPath = TestFilesDir.GetTestPath("Asym_DIA.sky");
            FileEx.SafeDelete(ChromatogramCache.FinalPathForName(docPath, null));
            SrmDocument doc = ResultsUtil.DeserializeDocument(docPath);
            AssertEx.IsDocumentState(doc, null, 1, 1, 2, 4);
            string rawPath = TestFilesDir.GetTestPath("Asym_DIA_data.mzML");
            var measuredResults = new MeasuredResults(new[] { new ChromatogramSet("Single", new[] { rawPath }) });

            AlgorithmRegistry.Register(new TestLibrary());
            try
            {
                using var docContainer = new ResultsTestDocumentContainer(doc, docPath);
                // Import with Skyline's own peak finding
                var docDefault = docContainer.ChangeMeasuredResults(measuredResults, 1, 1, 1, 2, 2);
                Assert.AreEqual(0, ApexWindowDetector.DetectCount);
                var defaultChromInfos = docDefault.MoleculeTransitionGroups
                    .Select(nodeGroup => nodeGroup.Results[0][0]).ToList();
                Assert.IsTrue(docContainer.SetDocument(doc, docDefault, false));
                FileEx.SafeDelete(TestFilesDir.GetTestPath("Asym_DIA.skyd"));

                // Import with the test algorithm, which puts the peak a fixed distance to either
                // side of the highest point
                var docDetector = doc.ChangeSettings(doc.Settings.ChangeTransitionSettings(
                    doc.Settings.TransitionSettings.ChangeIntegration(
                        doc.Settings.TransitionSettings.Integration.ChangePeakDetector(
                            new AlgorithmReference(TestLibrary.NAME, ApexWindowDetector.NAME)))));
                AssertEx.Serializable(docDetector);
                Assert.IsTrue(docContainer.SetDocument(docDetector, doc, false));
                var docResults = docContainer.ChangeMeasuredResults(measuredResults, 1, 1, 1, 2, 2);
                Assert.AreEqual(1, ApexWindowDetector.DetectCount);
                // The algorithm was given both precursors of the peptide at once
                Assert.AreEqual(2, ApexWindowDetector.LastPrecursorCount);
                Assert.AreEqual(AcquisitionType.dia, ApexWindowDetector.LastContext.Acquisition);

                var chromInfos = docResults.MoleculeTransitionGroups.Select(nodeGroup => nodeGroup.Results[0][0]).ToList();
                Assert.AreEqual(2, chromInfos.Count);
                const double timeTolerance = 0.02;
                for (int i = 0; i < chromInfos.Count; i++)
                {
                    var chromInfo = chromInfos[i];
                    Assert.IsNotNull(chromInfo.StartRetentionTime);
                    Assert.IsNotNull(chromInfo.EndRetentionTime);
                    Assert.IsNotNull(chromInfo.Area);
                    // The best peak is the candidate around the apex, with exactly the width that
                    // the algorithm gave it, which Skyline's own peak finding does not produce
                    Assert.AreEqual(ApexWindowDetector.LastApexTime - ApexWindowDetector.HALF_WIDTH,
                        chromInfo.StartRetentionTime.Value, timeTolerance);
                    Assert.AreEqual(ApexWindowDetector.LastApexTime + ApexWindowDetector.HALF_WIDTH,
                        chromInfo.EndRetentionTime.Value, timeTolerance);
                    double defaultWidth = defaultChromInfos[i].EndRetentionTime.Value -
                                          defaultChromInfos[i].StartRetentionTime.Value;
                    Assert.AreNotEqual(2 * ApexWindowDetector.HALF_WIDTH, defaultWidth, 2 * timeTolerance);
                    // Both peaks are at the same place
                    Assert.IsTrue(defaultChromInfos[i].StartRetentionTime < ApexWindowDetector.LastApexTime &&
                                  ApexWindowDetector.LastApexTime < defaultChromInfos[i].EndRetentionTime);
                }

                // Import again with a peak score from the library choosing the best peak. The
                // score prefers the earliest peak, so the candidate at the start of the
                // chromatograms wins over the one around the apex.
                Assert.IsTrue(docContainer.SetDocument(doc, docResults, false));
                FileEx.SafeDelete(TestFilesDir.GetTestPath("Asym_DIA.skyd"));
                var scorerReference = new AlgorithmReference(TestLibrary.NAME, EarlyPeakScore.NAME);
                var docScorer = doc.ChangeSettings(doc.Settings.ChangeTransitionSettings(
                    doc.Settings.TransitionSettings.ChangeIntegration(
                        doc.Settings.TransitionSettings.Integration
                            .ChangePeakDetector(new AlgorithmReference(TestLibrary.NAME, ApexWindowDetector.NAME_ALL))
                            .ChangePeakScorer(scorerReference))));
                AssertEx.Serializable(docScorer);
                Assert.IsTrue(docContainer.SetDocument(docScorer, doc, false));
                int scoreCount = EarlyPeakScore.ScoreCount;
                var docScored = docContainer.ChangeMeasuredResults(measuredResults, 1, 1, 1, 2, 2);
                // Each of the two candidates was scored
                Assert.AreEqual(scoreCount + 2, EarlyPeakScore.ScoreCount);
                Assert.AreEqual(2, EarlyPeakScore.LastPrecursorCount);
                foreach (var nodeGroup in docScored.MoleculeTransitionGroups)
                {
                    var chromInfo = nodeGroup.Results[0][0];
                    Assert.IsNotNull(chromInfo.StartRetentionTime);
                    Assert.AreEqual(ApexWindowDetector.LastStartTime, chromInfo.StartRetentionTime.Value, timeTolerance);
                    Assert.AreEqual(ApexWindowDetector.LastStartTime + ApexWindowDetector.HALF_WIDTH,
                        chromInfo.EndRetentionTime.Value, timeTolerance);
                }

                // The score can be found by the name that would be saved in a scoring model
                string scoreName = AlgorithmPeakFeatureCalculator.MakeName(TestLibrary.NAME, EarlyPeakScore.NAME);
                var calculator = FeatureNames.CalculatorFromTypeName(scoreName);
                Assert.IsNotNull(calculator);
                Assert.AreEqual(scoreName, calculator.FullyQualifiedName);
                Assert.IsTrue(calculator.IsReversedScore);
                Assert.AreSame(calculator, PeakFeatureCalculator.GetCalculator(scoreName));
            }
            finally
            {
                AlgorithmRegistry.Unregister(TestLibrary.NAME);
            }
            Assert.IsNull(FeatureNames.CalculatorFromTypeName(
                AlgorithmPeakFeatureCalculator.MakeName(TestLibrary.NAME, EarlyPeakScore.NAME)));
        }

        /// <summary>
        /// Loads an algorithm library and sets the algorithms of a document from the command
        /// line, and imports results with them.
        /// </summary>
        [TestMethod]
        public void TestPluggableAlgorithmCommandLine()
        {
            TestFilesDir = new TestFilesDir(TestContext, ZIP_FILE);
            string docPath = TestFilesDir.GetTestPath("Asym_DIA.sky");
            string outPath = TestFilesDir.GetTestPath("Asym_DIA_out.sky");
            string rawPath = TestFilesDir.GetTestPath("Asym_DIA_data.mzML");
            string libraryFolder = TestFilesDir.GetTestPath("AlgorithmLibrary");
            Directory.CreateDirectory(libraryFolder);
            string sourcePath = typeof(ExampleAlgorithmLibrary).Assembly.Location;
            string assemblyPath = Path.Combine(libraryFolder, Path.GetFileName(sourcePath));
            File.Copy(sourcePath, assemblyPath, true);
            const string width = "0.6";
            string detectorName = ExampleAlgorithmLibrary.NAME + AlgorithmReference.NAME_SEPARATOR +
                                  HighestPointPeakDetectionAlgorithm.NAME;
            string backgroundName = ExampleAlgorithmLibrary.NAME + AlgorithmReference.NAME_SEPARATOR +
                                    LinearBackgroundAlgorithm.NAME;
            try
            {
                RunCommand(true, "--in=" + docPath,
                    "--algorithm-library=" + assemblyPath,
                    "--peak-detector=" + detectorName + AlgorithmReference.PARAMETER_SEPARATOR +
                    HighestPointPeakDetectionAlgorithm.PARAM_WIDTH + AlgorithmReference.VALUE_SEPARATOR + width,
                    "--background-estimator=" + backgroundName,
                    "--import-file=" + rawPath,
                    "--out=" + outPath);
                var doc = ResultsUtil.DeserializeDocument(outPath);
                var integration = doc.Settings.TransitionSettings.Integration;
                var detectorReference = new AlgorithmReference(ExampleAlgorithmLibrary.NAME,
                    HighestPointPeakDetectionAlgorithm.NAME,
                    new[] { new KeyValuePair<string, string>(HighestPointPeakDetectionAlgorithm.PARAM_WIDTH, width) });
                Assert.AreEqual(detectorReference, integration.PeakDetector);
                Assert.AreEqual(detectorReference, AlgorithmReference.Parse(detectorReference.ToParsableString()));
                Assert.AreEqual(new AlgorithmReference(ExampleAlgorithmLibrary.NAME, LinearBackgroundAlgorithm.NAME),
                    integration.BackgroundEstimator);
                Assert.IsNull(integration.PeakScorer);
                Assert.IsNull(integration.PeakIntegrator);
                Assert.AreEqual(2, doc.MoleculeTransitionGroupCount);
                foreach (var nodeGroup in doc.MoleculeTransitionGroups)
                {
                    // The peak has the width which the detector was told to give it
                    var chromInfo = nodeGroup.Results[0][0];
                    Assert.IsNotNull(chromInfo.StartRetentionTime);
                    Assert.AreEqual(0.6, chromInfo.EndRetentionTime.Value - chromInfo.StartRetentionTime.Value, 0.04);
                    Assert.IsNotNull(chromInfo.Area);
                }

                // Text which does not name an algorithm
                const string nonsense = "nonsense";
                CheckRunCommandOutputContains(string.Format(
                        DocSettingsResources.AlgorithmReference_Parse___0___does_not_name_an_algorithm__Use_the_form_library_algorithm_name_value_,
                        nonsense),
                    RunCommand(false, "--in=" + outPath, "--peak-detector=" + nonsense));
                // An algorithm of the wrong kind
                CheckRunCommandOutputContains(string.Format(
                        ResultsResources.AlgorithmRegistry_GetAlgorithm_The_algorithm___0___from___1___is_not_available__Install_the_tool_that_provides_it_,
                        LinearBackgroundAlgorithm.NAME, ExampleAlgorithmLibrary.NAME),
                    RunCommand(false, "--in=" + outPath, "--peak-detector=" + backgroundName));
                // A parameter which the algorithm does not have
                const string badParameter = "bogus";
                CheckRunCommandOutputContains(string.Format(
                        ResultsResources.AlgorithmRegistry_ValidateReference_The_algorithm___0___has_no_parameter_named___1___,
                        HighestPointPeakDetectionAlgorithm.NAME, badParameter),
                    RunCommand(false, "--in=" + outPath, "--peak-detector=" + detectorName +
                                                         AlgorithmReference.PARAMETER_SEPARATOR + badParameter +
                                                         AlgorithmReference.VALUE_SEPARATOR + "1"));
                // A file which is not an algorithm library
                CheckRunCommandOutputContains(string.Format(
                        ResultsResources.AlgorithmLibraryLoader_Load_Failed_to_load_the_algorithm_library___0___, rawPath),
                    RunCommand(false, "--in=" + outPath, "--algorithm-library=" + rawPath));

                // Back to what Skyline does on its own
                RunCommand(true, "--in=" + outPath,
                    "--peak-detector=" + CommandArgs.ARG_VALUE_ALGORITHM_DEFAULT,
                    "--background-estimator=" + CommandArgs.ARG_VALUE_ALGORITHM_DEFAULT,
                    "--save");
                doc = ResultsUtil.DeserializeDocument(outPath);
                Assert.AreEqual(new TransitionIntegration().ChangeIntegrateAll(
                        doc.Settings.TransitionSettings.Integration.IsIntegrateAll),
                    doc.Settings.TransitionSettings.Integration);
            }
            finally
            {
                AlgorithmRegistry.Unregister(ExampleAlgorithmLibrary.NAME);
            }
        }

        private class TestLibrary : IAlgorithmLibrary
        {
            public const string NAME = "PluggablePeakDetectionTest";
            public string Name { get { return NAME; } }
            public string DisplayName { get { return NAME; } }
            public string Version { get { return @"1.0"; } }
            public int ContractMajorVersion { get { return AlgorithmContract.MAJOR; } }

            public IEnumerable<IAlgorithm> GetAlgorithms()
            {
                yield return new ApexWindowDetector(ApexWindowDetector.NAME, false);
                yield return new ApexWindowDetector(ApexWindowDetector.NAME_ALL, true);
                yield return new EarlyPeakScore();
            }
        }

        /// <summary>
        /// A score which is the retention time of the peak, where lower is better.
        /// </summary>
        private class EarlyPeakScore : IPeakScoreAlgorithm, IPeakScorer
        {
            public const string NAME = "early_peak";
            public static int ScoreCount;
            public static int LastPrecursorCount;

            public string Name { get { return NAME; } }
            public string DisplayName { get { return NAME; } }
            public string Description { get { return null; } }
            public IReadOnlyList<AlgorithmParameter> Parameters { get { return Array.Empty<AlgorithmParameter>(); } }
            public ChromatogramSampling Sampling { get { return ChromatogramSampling.shared_uniform_grid; } }
            public bool IsHigherBetter { get { return false; } }
            public bool UsesStandards { get { return false; } }
            public bool UsesMs1 { get { return false; } }

            public IPeakScorer CreateScorer(IReadOnlyDictionary<string, string> parameters)
            {
                return this;
            }

            public float Score(PeakScoringInput input)
            {
                ScoreCount++;
                LastPrecursorCount = input.Peptide.Precursors.Count;
                Assert.AreEqual(input.Peptide.Precursors.Count, input.Candidate.PrecursorPeaks.Count);
                Assert.AreEqual(input.Peptide.Precursors.Count, input.Measurements.Count);
                return (float)input.Candidate.PrecursorPeaks.First(precursorPeak => precursorPeak != null).ApexTime;
            }
        }

        /// <summary>
        /// Proposes two candidates: a peak of fixed width around the highest point of the summed
        /// chromatograms, for every precursor, and a peak at the start of the chromatograms for
        /// the first precursor only.
        /// </summary>
        private class ApexWindowDetector : IPeakDetectionAlgorithm, IPeakDetector
        {
            public const string NAME = "apex_window";
            public const string NAME_ALL = "apex_window_all";
            public const double HALF_WIDTH = 0.3;
            public static int DetectCount;
            public static int LastPrecursorCount;
            public static double LastApexTime;
            public static double LastStartTime;
            public static PeakContext LastContext;
            private readonly bool _startPeakForAll;

            public ApexWindowDetector(string name, bool startPeakForAll)
            {
                Name = name;
                _startPeakForAll = startPeakForAll;
            }

            public string Name { get; }
            public string DisplayName { get { return NAME; } }
            public string Description { get { return null; } }
            public IReadOnlyList<AlgorithmParameter> Parameters { get { return Array.Empty<AlgorithmParameter>(); } }
            public ChromatogramSampling Sampling { get { return ChromatogramSampling.shared_uniform_grid; } }

            public IPeakDetector CreateDetector(IReadOnlyDictionary<string, string> parameters)
            {
                return this;
            }

            public IReadOnlyList<PeakCandidate> DetectPeaks(PeptideChromatograms peptide, int maxCandidates)
            {
                DetectCount++;
                LastPrecursorCount = peptide.Precursors.Count;
                LastContext = peptide.Context;
                double apexTime = 0;
                double apexIntensity = double.MinValue;
                var allChromatograms = peptide.Precursors.SelectMany(precursor => precursor.Chromatograms).ToList();
                var times = allChromatograms[0].Times;
                for (int i = 0; i < times.Count; i++)
                {
                    double time = times[i];
                    double total = allChromatograms.Where(chromatogram => chromatogram.PointCount == times.Count)
                        .Sum(chromatogram => (double)chromatogram.Intensities[i]);
                    if (total > apexIntensity)
                    {
                        apexIntensity = total;
                        apexTime = time;
                    }
                }
                LastApexTime = apexTime;
                LastStartTime = times[0];
                var apexPeak = new PrecursorPeak(new TimeRange(apexTime - HALF_WIDTH, apexTime + HALF_WIDTH), apexTime);
                var startPeak = new PrecursorPeak(new TimeRange(times[0], times[0] + HALF_WIDTH), times[0]);
                return new[]
                {
                    new PeakCandidate(peptide.Precursors.Select(precursor => apexPeak).ToList()),
                    new PeakCandidate(peptide.Precursors.Select((precursor, i) => i == 0 || _startPeakForAll ? startPeak : null).ToList())
                };
            }
        }
    }
}

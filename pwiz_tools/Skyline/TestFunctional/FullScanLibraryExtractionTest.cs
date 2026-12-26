/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using pwiz.BiblioSpec.IO;
using pwiz.MSGraph;
using pwiz.Skyline.FileUI;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Hibernate;
using pwiz.Skyline.Model.Results;
using pwiz.SkylineTestUtil;
using ZedGraph;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Tests that the .skyd file remembers the windows that chromatograms were extracted from when
    /// they came from a spectral library, and that the full-scan graph shows those windows.
    /// </summary>
    [TestClass]
    public class FullScanLibraryExtractionTest : AbstractFunctionalTestEx
    {
        private const string DATA_FILE_NAME = "Dora_10152022_DIA_HeLa_100pct_A02_27";
        // The windows of the file move with retention time, and are wide enough to have several centroids in them
        private const double OFFSET_PPM_PER_MINUTE = 1;
        private const double TOLERANCE_PPM = 500;
        // One precursor has its own window, but only for MS1
        private const double PRECURSOR_OFFSET_PPM = -25;
        private const double PRECURSOR_TOLERANCE_PPM = 400;

        private double _precursorMz;

        [TestMethod]
        public void TestFullScanLibraryExtraction()
        {
            TestFilesZip = @"TestFunctional\ExplicitMissingPeakBoundsTest.zip";
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            string docPath = TestFilesDir.GetTestPath("ExplicitMissingPeakBoundsTest.sky");
            File.WriteAllText(docPath, File.ReadAllText(docPath).Replace("<transition_full_scan ",
                "<transition_full_scan use_library_extraction_parameters=\"true\" "));
            AddParameters(TestFilesDir.GetTestPath("DiaNN_search_1_percent_FDR.blib"));
            RunUI(() => SkylineWindow.OpenFile(docPath));
            WaitForDocumentLoaded();
            ImportResultsFile(TestFilesDir.GetTestPath(DATA_FILE_NAME + ".mzML"));
            WaitForDocumentLoaded();
            VerifyExtractionSettings();
            VerifyFullScanGraph(false);
            RunUI(() => SkylineWindow.SetShowCalibratedMz(true));
            VerifyFullScanGraph(true);

            var manageResultsDlg = ShowDialog<ManageResultsDlg>(SkylineWindow.ManageResults);
            var rescoreResultsDlg = ShowDialog<RescoreResultsDlg>(manageResultsDlg.Rescore);
            OkDialog(rescoreResultsDlg, () => rescoreResultsDlg.Rescore(false));
            WaitForDocumentLoaded();
            VerifyExtractionSettings();

            manageResultsDlg = ShowDialog<ManageResultsDlg>(SkylineWindow.ManageResults);
            RunDlg<MinimizeResultsDlg>(manageResultsDlg.MinimizeResults, minimizeResultsDlg =>
            {
                minimizeResultsDlg.SetNoiseLimit(true, 0.5);
                minimizeResultsDlg.MinimizeToFile(TestFilesDir.GetTestPath("Minimized.sky"));
            });
            WaitForClosedForm(manageResultsDlg);
            WaitForDocumentLoaded();
            VerifyExtractionSettings();
        }

        private void AddParameters(string blibPath)
        {
            long fileId;
            long refSpectraId;
            using (var reader = new BlibReader(blibPath))
            {
                fileId = reader.ReadSourceFiles().Single(file => file.FileName == DATA_FILE_NAME).Id;
                var spectrum = reader.ReadSpectra(false).First();
                refSpectraId = spectrum.Id;
                _precursorMz = spectrum.PrecursorMz;
            }
            var retentionTimes = new[] { 0.0, 60 };
            using var writer = BlibWriter.Open(blibPath, true);
            writer.DropIndexes();
            writer.AddParameterSet(new BlibParameterSet(new ExtractionParameters
            {
                Centroided = true, Extractor = ExtractionParameters.EXTRACTOR_CLOSEST_CENTROID,
                RetentionTimes = retentionTimes,
                Windows = retentionTimes.Select(time => CreateWindow(time * OFFSET_PPM_PER_MINUTE, TOLERANCE_PPM)).ToArray()
            }) { SpectrumSourceId = fileId });
            writer.AddParameterSet(new BlibParameterSet(new ExtractionParameters
            {
                Centroided = true, Extractor = ExtractionParameters.EXTRACTOR_BASE_PEAK,
                Windows = new[] { CreateWindow(PRECURSOR_OFFSET_PPM, PRECURSOR_TOLERANCE_PPM) }
            }) { SpectrumSourceId = fileId, RefSpectraId = refSpectraId, MsLevel = 1 });
            writer.Complete();
        }

        private static ExtractionParameters.ExtractionWindow CreateWindow(double offsetPpm, double tolerancePpm)
        {
            return new ExtractionParameters.ExtractionWindow { MzOffsetPpm = offsetPpm, MzTolerancePpm = tolerancePpm };
        }

        private bool HasOwnSettings(TransitionGroupDocNode nodeGroup, TransitionDocNode nodeTran)
        {
            return nodeTran.IsMs1 && Math.Abs(nodeGroup.PrecursorMz - _precursorMz) < .001;
        }

        private ExtractionRange GetExpectedRange(TransitionGroupDocNode nodeGroup, TransitionDocNode nodeTran, double retentionTime)
        {
            bool hasOwnSettings = HasOwnSettings(nodeGroup, nodeTran);
            double offsetPpm = hasOwnSettings ? PRECURSOR_OFFSET_PPM : retentionTime * OFFSET_PPM_PER_MINUTE;
            double tolerancePpm = hasOwnSettings ? PRECURSOR_TOLERANCE_PPM : TOLERANCE_PPM;
            // The offset is in parts per million of the observed m/z
            double observedMz = nodeTran.Mz / (1 - offsetPpm / 1E6);
            return new ExtractionRange(observedMz, 2 * observedMz * tolerancePpm / 1E6);
        }

        /// <summary>
        /// Where the full-scan graph should display the range. Calibrated m/z values are centered on the
        /// m/z of the transition.
        /// </summary>
        private ExtractionRange GetExpectedDisplayedRange(TransitionGroupDocNode nodeGroup, TransitionDocNode nodeTran, double retentionTime, bool calibrated)
        {
            if (!calibrated)
                return GetExpectedRange(nodeGroup, nodeTran, retentionTime);
            double tolerancePpm = HasOwnSettings(nodeGroup, nodeTran) ? PRECURSOR_TOLERANCE_PPM : TOLERANCE_PPM;
            return new ExtractionRange(nodeTran.Mz, 2 * nodeTran.Mz * tolerancePpm / 1E6);
        }

        /// <summary>Verifies what the .skyd file says about every chromatogram.</summary>
        private void VerifyExtractionSettings()
        {
            var document = SkylineWindow.Document;
            float tolerance = (float)document.Settings.TransitionSettings.Instrument.MzMatchTolerance;
            var countsByOwnSettings = new Dictionary<bool, int> { { false, 0 }, { true, 0 } };
            foreach (var nodePep in document.Molecules)
            {
                foreach (var nodeGroup in nodePep.TransitionGroups)
                {
                    Assert.IsTrue(document.MeasuredResults.TryLoadChromatogram(0, nodePep, nodeGroup, tolerance, out var groupInfos));
                    var groupInfo = groupInfos.Single();
                    // Only the precursor with its own settings needs to have any stored with its chromatograms
                    Assert.AreEqual(nodeGroup.Transitions.Any(nodeTran => HasOwnSettings(nodeGroup, nodeTran)),
                        ((RawTimeIntensities)groupInfo.TimeIntensitiesGroup).ExtractionInfo != null);
                    foreach (var nodeTran in nodeGroup.Transitions)
                    {
                        var settings = groupInfo.GetTransitionInfo(nodeTran, tolerance, TransformChrom.raw).ExtractionSettings;
                        bool hasOwnSettings = HasOwnSettings(nodeGroup, nodeTran);
                        Assert.AreEqual(hasOwnSettings ? ChromExtractor.base_peak : ChromExtractor.closest_centroid, settings.Extractor);
                        foreach (double retentionTime in new[] { 0.0, 33, 60 })
                        {
                            var expectedRange = GetExpectedRange(nodeGroup, nodeTran, retentionTime);
                            var range = settings.GetObservedRange(nodeTran.Mz, retentionTime);
                            Assert.AreEqual(expectedRange.Center, range.Center, 1E-6);
                            Assert.AreEqual(expectedRange.Width, range.Width, 1E-6);
                        }
                        countsByOwnSettings[hasOwnSettings]++;
                    }
                }
            }
            Assert.IsFalse(countsByOwnSettings.ContainsValue(0));
        }

        /// <summary>
        /// Verifies that the full-scan graph draws a box around the m/z values that were extracted from the
        /// scan for each transition, with the name of the transition in the middle.
        /// </summary>
        private void VerifyFullScanGraph(bool calibrated)
        {
            var document = SkylineWindow.Document;
            var extractorsWithChoice = new HashSet<ChromExtractor>();
            foreach (var nodePep in document.Molecules)
            {
                foreach (var nodeGroup in nodePep.TransitionGroups)
                {
                    RunUI(() => SkylineWindow.SelectedPath = new IdentityPath(
                        document.MoleculeGroups.First(group => group.FindNodeIndex(nodePep.Id) >= 0).Id, nodePep.Id, nodeGroup.Id));
                    WaitForGraphs();
                    foreach (var transitions in nodeGroup.Transitions.GroupBy(nodeTran => nodeTran.IsMs1))
                    {
                        float tolerance = (float)document.Settings.TransitionSettings.Instrument.MzMatchTolerance;
                        Assert.IsTrue(document.MeasuredResults.TryLoadChromatogram(0, nodePep, nodeGroup, tolerance, out var groupInfos));
                        var times = groupInfos.Single().GetTransitionInfo(transitions.First(), tolerance, TransformChrom.raw).TimeIntensities.Times;
                        foreach (float time in new[] { times[2], times[times.Count - 3] })
                        {
                            RunUI(() => Assert.IsTrue(SkylineWindow.GetGraphChrom(DATA_FILE_NAME).ShowFullScan(time, transitions.First().Id)));
                            WaitForConditionUI(() => true == SkylineWindow.GraphFullScan?.IsLoaded);
                            WaitForGraphs();
                            RunUI(() =>
                            {
                                Assert.IsTrue(SkylineWindow.GraphFullScan.HasMzCalibration);
                                SkylineWindow.GraphFullScan.SetZoom(true);
                                VerifyExtractionBoxes(transitions.Select(nodeTran => GetExpectedDisplayedRange(nodeGroup, nodeTran, time, calibrated)).ToArray());
                                int transitionIndex = 0;
                                foreach (var nodeTran in transitions)
                                {
                                    var extractor = HasOwnSettings(nodeGroup, nodeTran) ? ChromExtractor.base_peak : ChromExtractor.closest_centroid;
                                    if (VerifyHighlightedPeak(transitionIndex++, GetExpectedDisplayedRange(nodeGroup, nodeTran, time, calibrated), extractor))
                                        extractorsWithChoice.Add(extractor);
                                }
                            });
                            foreach (var nodeTran in transitions)
                            {
                                RunUI(() => Assert.IsTrue(SkylineWindow.GetGraphChrom(DATA_FILE_NAME).ShowFullScan(time, nodeTran.Id)));
                                WaitForConditionUI(() => SkylineWindow.GraphFullScan.IsLoaded);
                                WaitForGraphs();
                                RunUI(() => VerifyProperties(GetExpectedDisplayedRange(nodeGroup, nodeTran, time, calibrated)));
                            }
                        }
                    }
                }
            }
            CollectionAssert.AreEquivalent(new[] { ChromExtractor.base_peak, ChromExtractor.closest_centroid }, extractorsWithChoice.ToArray());
        }

        /// <summary>
        /// Verifies that only the centroid whose intensity is in the chromatogram has the color of the
        /// transition. Returns true if there were others in the window.
        /// </summary>
        private static bool VerifyHighlightedPeak(int transitionIndex, ExtractionRange range, ChromExtractor extractor)
        {
            // There is a curve for each transition, and then one for the rest of the points
            var curves = SkylineWindow.GraphFullScan.ZedGraphControl.GraphPane.CurveList.Select(curve => ((MSPointList)curve.Points).FullList).ToArray();
            var pointsInRange = curves.SelectMany(points => points).Where(point => range.Contains(point.X)).ToArray();
            var expected = extractor == ChromExtractor.base_peak
                ? pointsInRange.OrderByDescending(point => point.Y).FirstOrDefault()
                : pointsInRange.OrderBy(point => Math.Abs(point.X - range.Center)).FirstOrDefault();
            Assert.AreEqual(expected?.X, curves[transitionIndex].SingleOrDefault()?.X);
            return pointsInRange.Length > 1;
        }

        /// <summary>
        /// Verifies that the property sheet describes the window of the transition whose chromatogram was clicked.
        /// </summary>
        private static void VerifyProperties(ExtractionRange expectedRange)
        {
            var properties = (FullScanProperties)SkylineWindow.GraphFullScan.MsGraphExtension.PropertiesSheet.SelectedObject;
            Assert.AreEqual(expectedRange.Center.ToString(Formats.Mz), properties.ExtractionWindowTargetMz);
            Assert.AreEqual(expectedRange.Width.ToString(Formats.Mz), properties.ExtractionWindowWidth);
        }

        private static void VerifyExtractionBoxes(ExtractionRange[] expectedRanges)
        {
            var graphObjects = SkylineWindow.GraphFullScan.ZedGraphControl.GraphPane.GraphObjList;
            var boxes = graphObjects.OfType<BoxObj>().OrderBy(box => box.Location.X).ToArray();
            var labelMzs = graphObjects.OfType<TextObj>().Where(label => label.Tag is int).Select(label => label.Location.X).OrderBy(mz => mz).ToArray();
            Assert.AreEqual(expectedRanges.Length, boxes.Length);
            Assert.AreEqual(expectedRanges.Length, labelMzs.Length);
            int index = 0;
            foreach (var range in expectedRanges.OrderBy(range => range.Center))
            {
                // The retention time of the chromatogram is less precise than that of the scan
                Assert.AreEqual(range.Center, boxes[index].Location.X + boxes[index].Location.Width / 2, 1E-5);
                Assert.AreEqual(range.Width, boxes[index].Location.Width, 1E-6);
                Assert.AreEqual(range.Center, labelMzs[index], 1E-5);
                index++;
            }
        }
    }
}

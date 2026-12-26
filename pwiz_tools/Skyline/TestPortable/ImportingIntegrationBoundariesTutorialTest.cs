/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Importing Integration Boundaries tutorial, through <see cref="ISkylineApp"/> alone, so it runs against every
    /// user interface: the peaks OpenSWATH picked imported into a document with the same run, with File > Import > Peak
    /// Boundaries. The tutorial has no data of its own to download, so this is the data of PeakBoundaryCompareTest, which
    /// its screenshots show.
    /// </summary>
    [TestClass]
    public class ImportingIntegrationBoundariesTutorialTest : AbstractTutorialAppTest
    {
        private const string MAIN_WINDOW = "SkylineWindow";
        private const int SECONDS_PER_MINUTE = 60;
        private const int WINDOW_WIDTH = 1200, WINDOW_HEIGHT = 700;
        // A peak starts and ends at points of its chromatograms, so it may differ from the file by the time between two
        private const double TOLERANCE_MINUTES = 0.06;

        [TestMethod]
        public void TestImportingIntegrationBoundariesTutorialPortable()
        {
            TutorialName = "ImportingIntegrationBoundaries";
            TestFilesZipPaths = new[] { @"TestFunctional\PeakBoundaryCompareTest.zip" };
            RunSkylineAppTest();
        }

        // True for the file with decimal commas
        private static bool IsInternational
        {
            get { return TextUtil.CsvSeparator != TextUtil.SEPARATOR_CSV; }
        }

        private string PeakBoundariesPath
        {
            get { return TestFilesDirs[0].GetTestPath(IsInternational ? "OpenSwathPeaks_intl.csv" : "OpenSwathPeaks.csv"); }
        }

        protected override void DoTest()
        {
            App.OpenDocument(TestFilesDirs[0].GetTestPath("AQUA4_Human_picked_napedro2_short.sky"));
            WaitForDocumentLoaded();
            var expectedBoundaries = ReadPeakBoundaries();
            Assert.AreNotEqual(0, CountDifferentPeaks(App.Document, expectedBoundaries));

            var document = App.Document;
            var openDialog = Opened(App.ClickMainMenuItem("File > Import > Peak Boundaries..."), "Dialog:");
            Completed(openDialog.SetValue("File name", PeakBoundariesPath));
            openDialog.DismissWithAcceptButton();
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the peak boundaries in the document");
            WaitForDocumentLoaded();
            Assert.AreEqual(0, CountDifferentPeaks(App.Document, expectedBoundaries));

            ShowPeak(expectedBoundaries);
        }

        // The start and end in minutes of the peak of each peptide
        private Dictionary<string, Tuple<double, double>> ReadPeakBoundaries()
        {
            var reader = new DsvFileReader(PeakBoundariesPath, TextUtil.SEPARATOR_TSV);
            var boundaries = new Dictionary<string, Tuple<double, double>>();
            while (reader.ReadLine() != null)
            {
                boundaries.Add(reader.GetFieldByName("PeptideModifiedSequence"),
                    Tuple.Create(ParseMinutes(reader.GetFieldByName("leftwidth")), ParseMinutes(reader.GetFieldByName("rightwidth"))));
            }
            return boundaries;
        }

        // The file's decimal separator, which may not be the one of the user's settings
        private static double ParseMinutes(string seconds)
        {
            return double.Parse(IsInternational ? seconds.Replace(',', '.') : seconds, CultureInfo.InvariantCulture) / SECONDS_PER_MINUTE;
        }

        private static int CountDifferentPeaks(SrmDocument document, Dictionary<string, Tuple<double, double>> expectedBoundaries)
        {
            int different = 0, compared = 0;
            foreach (var peptide in document.Peptides.Where(peptide => !peptide.IsDecoy))
            {
                if (!expectedBoundaries.TryGetValue(peptide.ModifiedTarget.Sequence, out var expected))
                    continue;
                foreach (var group in peptide.TransitionGroups)
                {
                    var chromatogramRange = GetChromatogramRange(document, peptide, group);
                    foreach (var chromInfo in group.ChromInfos)
                    {
                        compared++;
                        if (!IsExpectedPeak(expected, chromatogramRange, chromInfo))
                            different++;
                    }
                }
            }
            Assert.AreEqual(expectedBoundaries.Count, compared);
            return different;
        }

        // The first and last times of the chromatograms of a precursor
        private static Tuple<double, double> GetChromatogramRange(SrmDocument document, PeptideDocNode peptide, TransitionGroupDocNode group)
        {
            float tolerance = (float) document.Settings.TransitionSettings.Instrument.MzMatchTolerance;
            Assert.IsTrue(document.MeasuredResults.TryLoadChromatogram(0, peptide, group, tolerance, out var chromatograms));
            var times = chromatograms[0].GetTransitionInfo(0, TransformChrom.raw).Times;
            return Tuple.Create((double) times.First(), (double) times.Last());
        }

        // Some peaks in the file reach past the chromatograms, which end them, and some are outside, which leaves no peak
        private static bool IsExpectedPeak(Tuple<double, double> expected, Tuple<double, double> range, TransitionGroupChromInfo chromInfo)
        {
            if (expected.Item2 < range.Item1 || expected.Item1 > range.Item2)
                return !chromInfo.StartRetentionTime.HasValue;
            return IsNear(Math.Max(expected.Item1, range.Item1), chromInfo.StartRetentionTime) &&
                   IsNear(Math.Min(expected.Item2, range.Item2), chromInfo.EndRetentionTime);
        }

        private static bool IsNear(double expected, float? actual)
        {
            return actual.HasValue && Math.Abs(expected - actual.Value) <= TOLERANCE_MINUTES;
        }

        // The imported peak of a peptide in the chromatogram graph
        private void ShowPeak(Dictionary<string, Tuple<double, double>> expectedBoundaries)
        {
            if (!IsTakingScreenshots)
                return;
            int index = App.Document.Peptides.ToList().FindIndex(peptide => peptide.ModifiedTarget.Sequence == expectedBoundaries.Keys.First());
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, index);
            Completed(App.ClickMainMenuItem("View > Chromatogram"));
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            TakeScreenshot(App.OpenWindows.First(window => window.FormId.StartsWith(MAIN_WINDOW)), 1, WINDOW_WIDTH, WINDOW_HEIGHT);
            TakeCoverScreenshot();
        }
    }
}

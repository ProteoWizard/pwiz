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
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.IonMobility;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestPortable;
using pwiz.SkylineTestUtil;

// A perf test, as DriftTimePredictorTutorialTest is: its 5 GB of data are downloaded and the test run only when
// perf tests are, which the namespace says
namespace TestPerf
{
    /// <summary>
    /// The Ion Mobility Spectrum Filtering tutorial, as TestPerf's DriftTimePredictorTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone, so it runs against every user interface: two runs with ion mobility imported
    /// without filtering, the spectra behind their chromatograms, an ion mobility library measured from the run of the
    /// simple mixture, and the run of the complex one imported again, filtered by that library and by the retention
    /// times measured. The checks of documents saved by old versions of Skyline are left out, since they are not part
    /// of the tutorial.
    /// </summary>
    [TestClass]
    public class ImsFilteringTutorialTest : AbstractTutorialAppTest
    {
        private const string LIST_BOX = "ListBox";
        private const string CHROMATOGRAM_GRAPH = "GraphChromatogram";
        private const string IMPORT_PROGRESS_WINDOW = "AllChromatogramsGraph";
        private const string BSA_NAME = "BSA_Frag_100nM_18May15_Fir_15-04-02";
        private const string YEAST_NAME = "Yeast_0pt1ug_BSA_100nM_18May15_Fir_15-04-01";
        private const string DATA_FILE_EXTENSION = ".d";
        private const string LIBRARY_NAME = "BSA";
        private const string NOTE = "Lost in yeast samples";
        private const string FULL_SCAN_TAB = "Full-Scan";
        private const string ION_MOBILITY_TAB = "Ion Mobility";
        private const string ZOOM = "Zoom to Selection";
        private const string SUMMED_SPECTRUM = "Show Summed Spectrum";
        private const int RESOLVING_POWER = 50;
        private const int RETENTION_TIME_FILTER_MINUTES = 3;
        private const int IMPORT_WAIT_MILLIS = 60 * 60 * 1000;
        private const int WIDE_WIDTH = 1547, NARROW_WIDTH = 1350;

        [TestMethod]
        public void TestImsFilteringTutorialPortable()
        {
            TutorialName = "IMSFiltering";
            const string dataRoot = @"http://skyline.ms/tutorials/data-drift/";
            TestFilesZipPaths = new[]
            {
                @"http://skyline.ms/tutorials/IMSFiltering.zip",
                dataRoot + BSA_NAME + DATA_FILE_EXTENSION + ".zip",
                dataRoot + YEAST_NAME + DATA_FILE_EXTENSION + ".zip",
            };
            TestFilesZipExtractHere = new[] { false, true, true };
            // The runs are kept where their zips are, as the original keeps them
            TestFilesPersistent = new[] { BSA_NAME + DATA_FILE_EXTENSION, YEAST_NAME + DATA_FILE_EXTENSION };
            RunSkylineAppTest();
        }

        private IUiWindow MainWindow => App.MainWindow;

        private string GetTestPath(string relativePath)
        {
            return TestFilesDirs[0].GetTestPath(Path.Combine("IMSFiltering", relativePath));
        }

        private static string Format(IFormattable value)
        {
            return value.ToString(null, CultureInfo.CurrentCulture);
        }

        protected override void DoTest()
        {
            App.OpenDocument(GetTestPath("BSA-Training.sky"));
            WaitForDocumentLoaded();
            AssertEx.IsDocumentState(App.Document, null, 1, 34, 38, 404);
            TakeScreenshot(MainWindow, 1, 880, 560);

            ReviewFullScanSettings();
            ImportWithoutFiltering();
            ReviewChromatograms();
            ReviewSpectra();
            RemoveYeastReplicate();
            ChangeIonMobilitySettings();
            ReviewPrediction();
            ImportWithFiltering();
            VerifyIonMobilities();
            ReviewFilteredResults();
            ReimportBsa();
        }

        private void ReviewFullScanSettings()
        {
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton(FULL_SCAN_TAB));
            TakeScreenshot(transitionSettings, 2);
            Assert.AreEqual(FullScanPrecursorIsotopes.Count.GetLocalizedString(), transitionSettings.GetValue("Isotope peaks included"));
            Assert.AreEqual(TransitionFullScan.MassAnalyzerToString(FullScanMassAnalyzerType.tof), transitionSettings.GetValue("Precursor mass analyzer"));
            Assert.AreEqual(TransitionFullScan.MassAnalyzerToString(FullScanMassAnalyzerType.tof), transitionSettings.GetValue("Product mass analyzer"));
            Assert.AreEqual(IsolationScheme.SpecialHandlingType.ALL_IONS, transitionSettings.GetValue("Isolation scheme"));
            Completed(transitionSettings.DismissWithCancelButton());
        }

        // Import the Results Data: both runs, without decoys, over their whole gradients
        private void ImportWithoutFiltering()
        {
            var askDecoys = Opened(App.ClickMainMenuItem("File > Import > Results..."), "MultiButtonMsgDlg");
            var importResults = OpenedNext(askDecoys.ClickButton("No"), "ImportResultsDlg");
            TakeScreenshot(importResults, 3);
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            ChooseRuns(openDataSource, BSA_NAME, YEAST_NAME);
            TakeScreenshot(openDataSource, 4);
            // The progress window holds still at the progress the WinForms test shows, so the screenshot is the same
            // whatever the timing of the import
            if (IsTakingScreenshots)
            {
                App.FreezeImportProgress(new ImportProgressFreeze(35, "00:01:10", 1.2e7f,
                    new Dictionary<string, int> { { "BSA_Frag_100nM_18", 44 }, { "Yeast_0pt1ug_BSA_1", 28 } }));
            }
            openDataSource.ClickButton("Open");
            if (IsTakingScreenshots)
            {
                try
                {
                    WaitForCondition(() => App.IsImportProgressFrozen, message: @"Expecting the import progress to hold still");
                    TakeScreenshot(FindWindow(IMPORT_PROGRESS_WINDOW), 5);
                }
                finally
                {
                    App.ReleaseImportProgress();
                }
            }
            WaitForReplicates(BSA_NAME, YEAST_NAME);
        }

        private void ChooseRuns(IUiWindow openDataSource, params string[] names)
        {
            Completed(openDataSource.SetValue("Source name", TestFilesDirs.Last().PersistentFilesDir));
            Completed(openDataSource.ClickButton("Open"));
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(names.Select(name => name + DATA_FILE_EXTENSION))));
        }

        private void WaitForReplicates(params string[] names)
        {
            WaitForCondition(() => App.Document.Settings.HasResults &&
                                   App.Document.Settings.MeasuredResults.Chromatograms.Count == names.Length,
                message: @"Expecting the replicates " + string.Join(@", ", names));
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            CollectionAssert.AreEqual(names, chromatograms.Select(chromatogram => chromatogram.Name).ToList());
            Assert.IsTrue(chromatograms.All(chromatogram => chromatogram.IsLoaded));
        }

        private int ReplicateIndex(string replicate)
        {
            return App.Document.Settings.MeasuredResults.Chromatograms.ToList().FindIndex(chromatograms => chromatograms.Name == replicate);
        }

        private IUiWindow ShowChromatogram(string replicate)
        {
            App.SelectedResultsIndex = ReplicateIndex(replicate);
            if (UiName != UI_WINFORMS)
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
            string formId = CHROMATOGRAM_GRAPH + ":" + replicate;
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId == formId), message: @"Expecting " + formId);
            return App.GetWindow(formId);
        }

        private void TakeChromatogramsScreenshot(int number)
        {
            TakeScreenshot(new[] { BSA_NAME, YEAST_NAME }, ShowChromatogram, number, 1075, 600);
        }

        // Reviewing the Extracted Ion Chromatograms: the two runs beside each other, and the peptide the yeast lost
        private void ReviewChromatograms()
        {
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            Completed(App.ClickMainMenuItem("View > Transitions > Split Graph"));
            FindTarget("FKDLGEEHFK");
            AssertPeptideSelected("FKDLGEEHFK");
            TakeChromatogramsScreenshot(6);
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > None"));
            TakeChromatogramsScreenshot(7);
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));

            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Replicate Comparison")));
            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(peakAreas.ClickMenuItem(null, "Normalized To > " + NormalizeOption.TOTAL.Caption));
            Completed(peakAreas.ClickMenuItem(null, "Legend"));
            if (IsTakingScreenshots)
            {
                var chromatogram = ShowChromatogram(BSA_NAME);
                var retentionTimes = RetentionTimesGraph;
                Completed(retentionTimes.DockBeside(chromatogram.FormId, "Right"));
                Completed(peakAreas.DockBeside(retentionTimes.FormId, "Bottom"));
            }
            TakeScreenshot(MainWindow, 8, WIDE_WIDTH, 855);

            FindTarget("TCVADESHAGCEK");
            var note = Opened(App.ClickMainMenuItem("Edit > Edit Note"), "EditNoteDlg");
            Completed(note.SetValue("Note", NOTE));
            TakeScreenshot(note, 9);
            Completed(note.DismissWithAcceptButton());
            Assert.AreEqual(NOTE, App.Document.FindNode(App.SelectedPath).Annotations.Note);

            FindTarget("NECFLSHKDDSPDLPK");
            AssertPeptideSelected("NECFLSHKDDSPDLPK");
            ShowChromatogram(YEAST_NAME);
            TakeScreenshot(MainWindow, 10, NARROW_WIDTH, 855);
        }

        private IUiWindow RetentionTimesGraph => App.OpenWindows.Single(window => window.FormId.StartsWith("GraphSummary:Retention Times"));

        private IUiWindow ShowFullScan(string replicate, bool precursors, double time)
        {
            ShowChromatogram(replicate);
            return ShowFullScan(time, MostIntenseTransition(precursors));
        }

        // Understanding Ion Mobility Separation: the spectra under the peaks, as heat maps of m/z and ion mobility
        private void ReviewSpectra()
        {
            const double precursorTime = 41.06, productTime = 41.02, yeastTime = 41.48;
            TakeScreenshot(ShowChromatogram(BSA_NAME), 11, 640, 500);
            var fullScan = ShowFullScan(BSA_NAME, true, precursorTime);
            SetPressed(fullScan, ZOOM, true);
            SetPressed(fullScan, SUMMED_SPECTRUM, true);
            TakeScreenshot(fullScan, 12, 700, 500);
            SetPressed(fullScan, SUMMED_SPECTRUM, false);
            TakeScreenshot(fullScan, 13, 700, 500);
            SetPressed(fullScan, ZOOM, false);
            TakeScreenshot(fullScan, 14, 700, 500);

            SetPressed(fullScan, ZOOM, true);
            fullScan = ShowFullScan(BSA_NAME, false, productTime);
            TakeScreenshot(fullScan, 15, 700, 500);
            SetPressed(fullScan, ZOOM, false);
            TakeScreenshot(fullScan, 16, 700, 500);

            fullScan = ShowFullScan(YEAST_NAME, false, yeastTime);
            TakeScreenshot(fullScan, 17, 700, 500);
        }

        private void RemoveYeastReplicate()
        {
            var manageResults = Opened(App.ClickMainMenuItem("Edit > Manage Results..."), "ManageResultsDlg");
            Completed(manageResults.SetValue(LIST_BOX, YEAST_NAME));
            Completed(manageResults.ClickButton("Remove"));
            Completed(manageResults.DismissWithAcceptButton());
            WaitForReplicates(BSA_NAME);
            App.SaveDocument(App.DocumentFilePath);
        }

        // The ion mobilities the BSA run measured, in a library the transition settings filter by, and extraction
        // near the predicted retention times
        private void ChangeIonMobilitySettings()
        {
            var document = App.Document;
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton(ION_MOBILITY_TAB));
            Completed(transitionSettings.SetValue("Window type", "Resolving power"));
            Completed(transitionSettings.SetValue("Resolving power", Format(RESOLVING_POWER)));
            TakeScreenshot(transitionSettings, 18);

            var library = Opened(transitionSettings.SetValue("Ion mobility library", @"<Add...>"), "EditIonMobilityLibraryDlg");
            Completed(library.SetValue("Name", LIBRARY_NAME));
            string libraryPath = GetTestPath(LIBRARY_NAME + IonMobilityDb.EXT);
            var saveDialog = Opened(library.ClickButton("Create..."), "Dialog");
            Completed(saveDialog.SetValue("File name", libraryPath));
            Completed(saveDialog.DismissWithAcceptButton());
            WaitForCondition(() => File.Exists(libraryPath), message: @"Expecting " + libraryPath);
            Completed(library.SetValue("Offset ion mobility values for high energy spectra", true.ToString()));
            Completed(library.ClickButton("Use Results"));
            // The spectra of every peak are read again
            WaitForCondition(() =>
            {
                var message = App.OpenWindows.FirstOrDefault(window => window.FormId.StartsWith("MessageDlg:"));
                Assert.IsNull(message, message?.GetFormInfo().DetailedMessage);
                return Rows(library).Length > 0;
            }, 2 * 60 * 1000, @"Expecting the ion mobilities");
            // An ion mobility for every precursor
            Assert.AreEqual(document.MoleculeTransitionGroupCount, Rows(library).Length);
            TakeScreenshot(library, 19);
            Completed(library.DismissWithAcceptButton());
            Assert.AreEqual(LIBRARY_NAME, transitionSettings.GetValue("Ion mobility library"));
            TakeScreenshot(transitionSettings, 20);

            Completed(transitionSettings.ClickButton(FULL_SCAN_TAB));
            // In WinForms the radio button has no text, and "Use only scans within" names the one box of minutes it enables
            Completed(transitionSettings.SetValue(UiName == UI_WINFORMS ? "RadioButton[1]" : "Use only scans near predicted RT, within", true.ToString()));
            Completed(transitionSettings.SetValue(UiName == UI_WINFORMS ? "Use only scans within" : "minutes of predicted RT", Format(RETENTION_TIME_FILTER_MINUTES)));
            TakeScreenshot(transitionSettings, 21);
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition settings to change");
            WaitForDocumentLoaded();

            var settings = App.Document.Settings.TransitionSettings;
            Assert.AreEqual(LIBRARY_NAME, settings.IonMobilityFiltering.IonMobilityLibrary.Name);
            Assert.AreEqual(RESOLVING_POWER, settings.IonMobilityFiltering.FilterWindowWidthCalculator.ResolvingPower);
            Assert.AreEqual(RetentionTimeFilterType.scheduling_windows, settings.FullScan.RetentionTimeFilterType);
            Assert.AreEqual(RETENTION_TIME_FILTER_MINUTES, settings.FullScan.RetentionTimeFilterLength);
        }

        private void ReviewPrediction()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Prediction"));
            TakeScreenshot(peptideSettings, 22);
            Assert.IsTrue(bool.Parse(peptideSettings.GetValue("Use measured retention times when present")));
            Assert.AreEqual(Format(6), peptideSettings.GetValue("Time window"));
            Completed(peptideSettings.DismissWithCancelButton());
        }

        private void ImportWithFiltering()
        {
            var chooseReplicates = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ChooseSchedulingReplicatesDlg");
            Completed(chooseReplicates.SetValue("Select / deselect all", true.ToString()));
            TakeScreenshot(chooseReplicates, 23);
            var importResults = OpenedNext(chooseReplicates.ClickButton("OK"), "ImportResultsDlg");
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            ChooseRuns(openDataSource, YEAST_NAME);
            openDataSource.ClickButton("Open");
            WaitForReplicates(BSA_NAME, YEAST_NAME);
            Assert.IsTrue(App.Document.Settings.MeasuredResults.Chromatograms[0].UseForRetentionTimeFilter);
        }

        // As the original: the ion mobilities the yeast run was filtered by, and the BSA run, imported before, was not.
        // For each of the first precursors, the ion mobility in MS1, that of the fragments, and the width of the window.
        private static readonly double[][] EXPECTED_ION_MOBILITIES =
        {
            new[] {26.47, 26.3, 1.06},
            new[] {25.65, 25.65, 1.03},
            new[] {28.75, 28.75, 1.15},
            new[] {28.26, 28.1, 1.13},
            new[] {22.87, 22.87, 0.91},
            new[] {27.77, 27.77, 1.11},
            new[] {24.51, 24.51, 0.98},
            new[] {29.41, 29.24, 1.18},
            new[] {22.22, 22.22, 0.89},
            new[] {25.81, 25.81, 1.03},
            new[] {23.04, 22.55, 0.92},
            new[] {23.36, 23.36, 0.93},
            new[] {27.77, 27.28, 1.11},
            new[] {28.92, 28.43, 1.16},
            new[] {29.41, 27.61, 1.18},
            new[] {24.02, 23.85, 0.96},
            new[] {27.61, 26.63, 1.1},
            new[] {25, 24.83, 1},
            new[] {30.39, 30.39, 1.22},
        };

        private void VerifyIonMobilities()
        {
            const double tolerance = 0.006;
            var precursors = App.Document.MoleculeTransitionGroups.ToList();
            for (int i = 0; i < EXPECTED_ION_MOBILITIES.Length; i++)
            {
                string message = precursors[i].TransitionGroup.ToString();
                var unfiltered = precursors[i].Results[0].First().IonMobilityInfo;
                Assert.IsNull(unfiltered.IonMobilityMS1, message);
                var filtered = precursors[i].Results[1].First().IonMobilityInfo;
                Assert.AreEqual(EXPECTED_ION_MOBILITIES[i][0], filtered.IonMobilityMS1.Value, tolerance, message);
                Assert.AreEqual(EXPECTED_ION_MOBILITIES[i][1], filtered.IonMobilityFragment.Value, tolerance, message);
                Assert.AreEqual(EXPECTED_ION_MOBILITIES[i][2], filtered.IonMobilityWindow.Value, tolerance, message);
            }
        }

        private void ReviewFilteredResults()
        {
            const double yeastTime = 42.20;
            FindTarget("NECFLSHKDDSPDLPK");
            var chromatogram = ShowChromatogram(YEAST_NAME);
            Completed(chromatogram.ZoomGraphX(39.8, 44.2));
            TakeScreenshot(MainWindow, 24, NARROW_WIDTH, 855);
            var fullScan = ShowFullScan(YEAST_NAME, false, yeastTime);
            SetPressed(fullScan, ZOOM, true);
            TakeScreenshot(fullScan, 25, 671, 332);

            FindTarget("FKDLGEEHFK");
            Completed(App.ClickMainMenuItem("View > Transitions > Products"));
            Completed(ShowPeakAreaReplicateComparison().ClickMenuItem(null, "Legend"));
            TakeScreenshot(MainWindow, 26, WIDE_WIDTH, 689);
        }

        // The BSA run imported again, filtered as the yeast run was
        private void ReimportBsa()
        {
            var manageResults = Opened(App.ClickMainMenuItem("Edit > Manage Results..."), "ManageResultsDlg");
            Completed(manageResults.SetValue(LIST_BOX, BSA_NAME));
            Completed(manageResults.ClickButton("Re-import"));
            var document = App.Document;
            Completed(manageResults.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the import to start");
            WaitForReplicates(BSA_NAME, YEAST_NAME);
            Assert.IsTrue(App.Document.MoleculeTransitionGroups.First().Results[0].First().IonMobilityInfo.IonMobilityMS1.HasValue);
        }
    }
}

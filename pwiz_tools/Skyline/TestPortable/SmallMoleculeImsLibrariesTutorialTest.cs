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
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestPortable;
using pwiz.SkylineTestUtil;

// A perf test, as SmallMolLibrariesTutorialTest is: its 2 GB of data are downloaded and the test run only when perf
// tests are, which the namespace says
namespace TestPerf
{
    /// <summary>
    /// The Small Molecule Multidimensional Spectral Libraries tutorial, as TestPerf's SmallMolLibrariesTutorialTest
    /// walks it, through <see cref="ISkylineApp"/> alone, so it runs against every user interface: the lipids of a
    /// spectral library made the targets, two runs with ion mobility imported without filtering, the spectra behind
    /// their chromatograms, and the runs imported again, filtered by the ion mobilities the library has.
    /// </summary>
    [TestClass]
    public class SmallMoleculeImsLibrariesTutorialTest : AbstractTutorialAppTest
    {
        private const string LIST_BOX = "ListBox";
        private const string LIBRARY_LIST = "Libraries";
        private const string CHROMATOGRAM_GRAPH = "GraphChromatogram";
        private const string IMPORT_PROGRESS_WINDOW = "AllChromatogramsGraph";
        private const string DATA_FOLDER = "SmallMoleculeLibraries";
        private const string FLIES_F = "Flies_Ctrl_F_A_018_Neg";
        private const string FLIES_M = "Flies_Ctrl_M_A_001_Neg";
        private const string FEMALE = "F_A_018";
        private const string MALE = "M_A_001";
        private const string DATA_FILE_EXTENSION = ".d";
        private const string LIBRARY_NAME = "Drosophila Lipids";
        private const string ZOOM = "Zoom to Selection";
        private const string SUMMED_SPECTRUM = "Show Summed Spectrum";
        private const string MOLECULE = "PE(16:1_18:3)";
        private const int RESOLVING_POWER = 20000;
        private const int ION_MOBILITY_RESOLVING_POWER = 50;
        private const int IMPORT_WAIT_MILLIS = 60 * 60 * 1000;

        [TestMethod]
        public void TestSmallMoleculeImsLibrariesTutorialPortable()
        {
            TutorialName = "SmallMoleculeIMSLibraries";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/SmallMoleculeLibraries.zip" };
            // The runs are kept where the zip is, as the original keeps them
            TestFilesPersistent = new[] { FLIES_M + DATA_FILE_EXTENSION, FLIES_F + DATA_FILE_EXTENSION };
            RunSkylineAppTest();
        }

        private IUiWindow MainWindow => App.MainWindow;

        private string GetTestPath(string relativePath)
        {
            return TestFilesDirs[0].GetTestPath(Path.Combine(DATA_FOLDER, relativePath));
        }

        private static string Format(IFormattable value)
        {
            return value.ToString(null, CultureInfo.CurrentCulture);
        }

        protected override void DoTest()
        {
            App.NewDocument();
            App.ModeUI = SrmDocument.DOCUMENT_TYPE.small_molecules;

            ChangeTransitionSettings();
            AddLibrary();
            AddLibraryMolecules();
            App.SaveDocument(GetTestPath("Tutorial.sky"));
            ImportWithoutFiltering();
            ReviewChromatograms();
            ReviewSpectra();
            App.SaveDocument(GetTestPath("Drosophila_Lipids_Neg_IMS_Filtered.sky"));
            FilterByLibraryIonMobilities();
            ReimportResults();
        }

        // Negative ion mode, and high resolution scans of all ions, alternately at low and high energy
        private void ChangeTransitionSettings()
        {
            var document = App.Document;
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Filter"));
            Completed(transitionSettings.SetValue("Precursor adducts", "[M-H], [M+HCOO], [M+CH3COO]"));
            Completed(transitionSettings.SetValue("Fragment adducts", "[M-]"));
            Completed(transitionSettings.SetValue("Ion types", "f, p"));
            TakeScreenshot(transitionSettings, 1);
            Completed(transitionSettings.ClickButton("Full-Scan"));
            // The product analyzer first: while MS1 filtering is off, its resolving power is the one field of that name
            Completed(transitionSettings.SetValue("Acquisition method", FullScanAcquisitionMethod.DIA.Label));
            Completed(transitionSettings.SetValue("Isolation scheme", IsolationScheme.SpecialHandlingType.ALL_IONS));
            Completed(transitionSettings.SetValue("Product mass analyzer", TransitionFullScan.MassAnalyzerToString(FullScanMassAnalyzerType.tof)));
            Completed(transitionSettings.SetValue("Resolving power", Format(RESOLVING_POWER)));
            Completed(transitionSettings.SetValue("Isotope peaks included", FullScanPrecursorIsotopes.Count.GetLocalizedString()));
            Completed(transitionSettings.SetValue("Precursor mass analyzer", TransitionFullScan.MassAnalyzerToString(FullScanMassAnalyzerType.tof)));
            Completed(transitionSettings.SetValue("Resolving power", Format(RESOLVING_POWER)));
            Completed(transitionSettings.SetValue("Use high-selectivity extraction", true.ToString()));
            TakeScreenshot(transitionSettings, 2);
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition settings to change");

            var fullScan = App.Document.Settings.TransitionSettings.FullScan;
            Assert.AreEqual(FullScanMassAnalyzerType.tof, fullScan.PrecursorMassAnalyzer);
            Assert.AreEqual(RESOLVING_POWER, fullScan.PrecursorRes);
            Assert.AreEqual(FullScanMassAnalyzerType.tof, fullScan.ProductMassAnalyzer);
            Assert.AreEqual(RESOLVING_POWER, fullScan.ProductRes);
            Assert.IsTrue(fullScan.UseSelectiveExtraction);
            Assert.IsTrue(fullScan.IsolationScheme.IsAllIons);
        }

        private void AddLibrary()
        {
            var moleculeSettings = Opened(App.ClickMainMenuItem("Settings > Molecule Settings..."), "PeptideSettingsUI");
            Completed(moleculeSettings.ClickButton("Library"));
            var editList = Opened(moleculeSettings.ClickButton("Edit list..."), "EditListDlg");
            var editLibrary = Opened(editList.ClickButton("Add..."), "EditLibraryDlg");
            Completed(editLibrary.SetValue("Name", LIBRARY_NAME));
            Completed(editLibrary.SetValue("Path", GetTestPath("Drosophila_Lipids_Neg.blib")));
            Completed(editLibrary.DismissWithAcceptButton());
            Completed(editList.DismissWithAcceptButton());
            Completed(moleculeSettings.CheckItem(LIBRARY_LIST, LIBRARY_NAME, true));
            TakeScreenshot(moleculeSettings, 3);
            Completed(moleculeSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded();
            Assert.AreEqual(LIBRARY_NAME, App.Document.Settings.PeptideSettings.Libraries.LibrarySpecs.Single().Name);
        }

        private void AddLibraryMolecules()
        {
            var explorer = Shown(() => App.ClickMainMenuItem("View > Libraries > Library Explorer"), "ViewLibraryDlg");
            TakeScreenshot(explorer, 4, 775, 463);
            var document = App.Document;
            var confirm = OpenedNext(explorer.ClickButton("Add All..."), "MultiButtonMsgDlg");
            Completed(confirm.DismissWithButton("Add All"));
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the library's molecules added");
            Completed(explorer.DismissWithCancelButton());
            WaitForDocumentLoaded();
            AssertEx.IsDocumentState(App.Document, null, 1, 34, 38, 246);
            TakeScreenshot(MainWindow, 5, 951, 607);
        }

        private void ImportWithoutFiltering()
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            TakeScreenshot(importResults, 6);
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", Path.Combine(TestFilesDirs[0].PersistentFilesDir, DATA_FOLDER)));
            Completed(openDataSource.ClickButton("Open"));
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(FLIES_F + DATA_FILE_EXTENSION, FLIES_M + DATA_FILE_EXTENSION)));
            TakeScreenshot(openDataSource, 7);
            var importResultsName = OpenedNext(openDataSource.ClickButton("Open"), "ImportResultsNameDlg");
            // The progress window holds still at the progress the WinForms test shows, so the screenshot is the same
            // whatever the timing of the import
            if (IsTakingScreenshots)
            {
                App.FreezeImportProgress(new ImportProgressFreeze(33, "00:00:35", 2.5e6f,
                    new Dictionary<string, int> { { FLIES_F, 44 }, { FLIES_M, 40 } }));
            }
            importResultsName.DismissWithAcceptButton();
            if (IsTakingScreenshots)
            {
                try
                {
                    WaitForCondition(() => App.IsImportProgressFrozen, message: @"Expecting the import progress to hold still");
                    TakeScreenshot(FindWindow(IMPORT_PROGRESS_WINDOW), 8);
                }
                finally
                {
                    App.ReleaseImportProgress();
                }
            }
            WaitForCondition(() => App.Document.Settings.HasResults, message: @"Expecting the import to start");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            CollectionAssert.AreEqual(new[] { FEMALE, MALE },
                App.Document.Settings.MeasuredResults.Chromatograms.Select(chromatogram => chromatogram.Name).ToList());
            // Extracted from every ion mobility
            Assert.IsTrue(App.Document.MoleculeTransitionGroups.All(nodeGroup => nodeGroup.Results.All(result =>
                result.All(chromInfo => !chromInfo.IonMobilityInfo.IonMobilityMS1.HasValue))));
        }

        private IUiWindow ShowChromatogram(string replicate)
        {
            App.SelectedResultsIndex = App.Document.Settings.MeasuredResults.Chromatograms.ToList()
                .FindIndex(chromatograms => chromatograms.Name == replicate);
            if (UiName != UI_WINFORMS)
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
            string formId = CHROMATOGRAM_GRAPH + ":" + replicate;
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId == formId), message: @"Expecting " + formId);
            return App.GetWindow(formId);
        }

        // The time range Best Peak shows, in minutes or in widths of the peak
        private void ChangeBestPeakTimeRange(double timeRange, bool peakWidthRelative)
        {
            var properties = Opened(ShowChromatogram(FEMALE).ClickMenuItem(null, "Properties..."), "ChromChartPropertyDlg");
            Completed(properties.SetValue("Peak width relative", peakWidthRelative.ToString()));
            Completed(properties.SetValue("Best peak time range", Format(timeRange)));
            Completed(properties.DismissWithAcceptButton());
        }

        // Reviewing the Extracted Ion Chromatograms: fragments many lipids share make chromatograms with many peaks
        private void ReviewChromatograms()
        {
            Completed(App.ClickMainMenuItem("View > Transitions > Split Graph"));
            FindTarget("PC(16:0_18:1)");
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            ChangeBestPeakTimeRange(7, false);
            TakeScreenshot(new[] { FEMALE, MALE }, ShowChromatogram, 9, 1100, 600);

            if (!IsTakingScreenshots)
                return;
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.TransitionGroups, 0);
            Completed(App.ClickMainMenuItem("View > Library Match"));
            var libraryMatch = FindWindow("GraphSpectrum");
            Completed(libraryMatch.ZoomGraphX(100, 400));
            TakeScreenshot(libraryMatch, 10, 600, 400);
            var chromatogram = ShowChromatogram(FEMALE);
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Replicate Comparison")));
            var retentionTimes = App.OpenWindows.Single(window => window.FormId.StartsWith("GraphSummary:Retention Times"));
            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(retentionTimes.DockBeside(chromatogram.FormId, "Right"));
            Completed(peakAreas.DockBeside(retentionTimes.FormId, "Left"));
            TakeScreenshot(MainWindow, 11, 1310, 786);
        }

        // Understanding and Utilizing the IMS Separation: the spectra under the peaks of a lipid and of its fragments
        private void ReviewSpectra()
        {
            const double precursorTime = 14.81, productTime = 14.83;
            ChangeBestPeakTimeRange(3.4, true);
            FindTarget(MOLECULE);
            TakeScreenshot(ShowChromatogram(FEMALE), 12, 640, 500);
            var fullScan = ShowFullScan(precursorTime, MostIntenseTransition(true));
            SetPressed(fullScan, SUMMED_SPECTRUM, true);
            SetPressed(fullScan, ZOOM, true);
            TakeScreenshot(fullScan, 13, 700, 500);
            SetPressed(fullScan, SUMMED_SPECTRUM, false);
            TakeScreenshot(fullScan, 14, 700, 500);
            SetPressed(fullScan, ZOOM, false);
            TakeScreenshot(fullScan, 15, 700, 500);
            SetPressed(fullScan, ZOOM, true);
            fullScan = ShowFullScan(productTime, MostIntenseTransition(false));
            TakeScreenshot(fullScan, 16, 700, 500);
            SetPressed(fullScan, ZOOM, false);
            TakeScreenshot(fullScan, 17, 700, 500);
        }

        private void FilterByLibraryIonMobilities()
        {
            var document = App.Document;
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Ion Mobility"));
            Completed(transitionSettings.SetValue("Use spectral library ion mobility values when present", true.ToString()));
            Completed(transitionSettings.SetValue("Window type", "Resolving power"));
            Completed(transitionSettings.SetValue("Resolving power", Format(ION_MOBILITY_RESOLVING_POWER)));
            TakeScreenshot(transitionSettings, 18);
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition settings to change");
            var filtering = App.Document.Settings.TransitionSettings.IonMobilityFiltering;
            Assert.IsTrue(filtering.UseSpectralLibraryIonMobilityValues);
            Assert.AreEqual(ION_MOBILITY_RESOLVING_POWER, filtering.FilterWindowWidthCalculator.ResolvingPower);
        }

        private void ReimportResults()
        {
            const double precursorTime = 14.807;
            var manageResults = Opened(App.ClickMainMenuItem("Edit > Manage Results..."), "ManageResultsDlg");
            Completed(manageResults.SetValue(LIST_BOX, TextUtil.LineSeparate(FEMALE, MALE)));
            Completed(manageResults.ClickButton("Re-import"));
            var document = App.Document;
            Completed(manageResults.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the re-import to start");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            // Extracted from the ion mobilities near those of the library
            var precursors = App.Document.MoleculeTransitionGroups.ToList();
            var withoutIonMobility = precursors.Where(nodeGroup => nodeGroup.Results.Any(result =>
                result.IsEmpty || result.Any(chromInfo => !chromInfo.IonMobilityInfo.IonMobilityMS1.HasValue))).ToList();
            Assert.AreEqual(0, withoutIonMobility.Count, @"{0} of {1} precursors without ion mobility: {2}", withoutIonMobility.Count,
                precursors.Count, string.Join(@", ", withoutIonMobility.Take(10).Select(nodeGroup => nodeGroup + (nodeGroup.Results.Any(result => result.IsEmpty) ? @"(no peak)" : string.Empty))));

            FindTarget(MOLECULE);
            ShowChromatogram(FEMALE);
            var fullScan = ShowFullScan(precursorTime, MostIntenseTransition(true));
            SetPressed(fullScan, ZOOM, true);
            TakeScreenshot(fullScan, 19, 700, 500);
        }
    }
}

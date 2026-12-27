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

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestPortable;
using pwiz.SkylineTestUtil;

// Not with the other portable tests: a search takes as long as TestPerf's tests, which are only run when
// perf tests are, which the namespace says
namespace TestPerf
{
    /// <summary>
    /// The DDA Search tutorial, as TestPerf's DdaTutorialTest walks it, through <see cref="ISkylineApp"/> alone, with
    /// the engine the tutorial uses, MS Amanda: the Run Peptide Search wizard searching SILAC labeled runs, building the
    /// library, adding the proteins and extracting chromatograms. One run is searched, or all three for screenshots.
    /// Saving the settings as a preset is left out.
    /// </summary>
    [TestClass]
    public class DdaSearchTutorialTest : AbstractSearchTutorialTest
    {
        private const string FOLDER = "DdaSearchMs1Filtering";
        private const string HEAVY_K = "Label:13C(6)15N(2) (C-term K)";
        private const string HEAVY_R = "Label:13C(6)15N(4) (C-term R)";
        private const string CARBAMIDOMETHYL_C = "Carbamidomethyl (C)";
        private const string FIRST_PROTEIN = "Assigned to first protein";
        private const string PEPTIDE = "TGEGFLCVFAINNTK";
        private const int WINDOW_WIDTH = 1137, WINDOW_HEIGHT = 714;
        private static readonly string[] SEARCH_FILES =
        {
            "QE_140221_01_UPS1_100fmolspiked.mz5",
            "QE_140221_02_UPS1_300fmolspiked.mz5",
            "QE_140221_03_UPS1_600fmolspiked.mz5"
        };

        [TestMethod, NoParallelTesting(TestExclusionReason.RESOURCE_INTENSIVE)]
        public void TestDdaSearchTutorialPortable()
        {
            TutorialName = "DDASearch";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/DdaSearchMs1Filtering.zip" };
            TestFilesPersistent = SEARCH_FILES;
            RunSkylineAppTest();
        }

        // The search converts the files for its engine, and writes its results beside the converted ones
        protected override void CleanupPersistentDir()
        {
            DirectoryEx.SafeDelete(Path.Combine(Path.GetDirectoryName(GetTestPath(SEARCH_FILES[0]))!, MsconvertDdaConverter.OUTPUT_SUBDIRECTORY));
        }

        private string GetTestPath(string fileName) => TestFilesDirs[0].GetTestPath(Path.Combine(FOLDER, fileName));

        private int FileCount => IsTakingScreenshots ? SEARCH_FILES.Length : 1;

        protected override void DoTest()
        {
            PrepareDocument();
            var wizard = Opened(App.ClickMainMenuItem("File > Search > Run Peptide Search..."), WIZARD);
            ChooseFiles(wizard);
            ChooseFasta(wizard);
            ChooseModifications(wizard);
            ChooseSearchSettings(wizard);
            RunSearch(wizard, "Searching", 12);
            WaitForDocumentLoaded(SEARCH_WAIT_MILLIS);
            VerifyResults();
            ArrangeWindow();
        }

        // Getting Started: a document without an internal standard
        private void PrepareDocument()
        {
            App.NewDocument();
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Modifications"));
            Completed(peptideSettings.SetValue("Internal standard type", "none"));
            TakeScreenshot(peptideSettings, 1);
            Completed(peptideSettings.DismissWithAcceptButton());
            App.SaveDocument(GetTestPath("DdaSearchMS1FilteringTutorial.sky"));
        }

        private void ChooseFiles(IUiWindow wizard)
        {
            TakeScreenshot(wizard, 2);
            var openDataSource = Opened(wizard.ClickButton("Add Files..."), "OpenDataSourceDialog");
            // The files which persist are not in the test's own folder
            Completed(openDataSource.SetValue("Source name", Path.GetDirectoryName(GetTestPath(SEARCH_FILES[0]))));
            Completed(openDataSource.ClickButton("Open"));
            var files = SEARCH_FILES.Take(FileCount).ToArray();
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(files)));
            Completed(openDataSource.DismissWithAcceptButton());
            WaitForCondition(() => IsEnabled(wizard, NEXT), message: @"Expecting the files to search");
            TakeScreenshot(wizard, 3);
            if (FileCount == 1)
            {
                Completed(wizard.ClickButton(NEXT));
                return;
            }
            var nameDlg = Shown(() => wizard.ClickButton(NEXT), "ImportResultsNameDlg");
            TakeScreenshot(nameDlg, 4);
            Completed(nameDlg.DismissWithAcceptButton());
        }

        private void ChooseFasta(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Select FASTA to Search", "FASTA file"), message: @"Expecting the FASTA page");
            Completed(wizard.SetValue("Max missed cleavages", 0.ToString(CultureInfo.CurrentCulture)));
            var fastaDialog = Opened(wizard.ClickButton("Browse..."), "Dialog");
            Completed(fastaDialog.SetValue("File name", GetTestPath("2014_01_HUMAN_UPS.fasta")));
            Completed(fastaDialog.DismissWithAcceptButton());
            TakeScreenshot(wizard, 5);
            Completed(wizard.ClickButton(NEXT));
        }

        // The SILAC labels and the oxidation, added to the settings lists from the page
        private void ChooseModifications(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Add Modifications", "Select / deselect all"), message: @"Expecting the modifications page");
            TakeScreenshot(wizard, 6);
            var editHeavyMods = EditModifications(wizard, "Edit heavy modifications...");
            AddModification(editHeavyMods, HEAVY_K, 7);
            AddModification(editHeavyMods, HEAVY_R, 8);
            Completed(editHeavyMods.DismissWithAcceptButton());
            var editStructuralMods = EditModifications(wizard, "Edit structural modifications...");
            AddModification(editStructuralMods, OXIDATION_M, null);
            Completed(editStructuralMods.DismissWithAcceptButton());
            var items = wizard.GetOptions(MODIFICATIONS_LIST);
            foreach (var modification in new[] { CARBAMIDOMETHYL_C, OXIDATION_M, HEAVY_K, HEAVY_R })
                Completed(wizard.CheckItem(MODIFICATIONS_LIST, items.Single(item => item.StartsWith(modification + @" = ")), true));
            TakeScreenshot(wizard, 9);
            Completed(wizard.ClickButton(NEXT));
        }

        private void ChooseSearchSettings(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Search Settings", "MS1 tolerance"), message: @"Expecting the search settings page");
            Completed(wizard.SetValue("MS1 tolerance", 5.ToString(CultureInfo.CurrentCulture)));
            Completed(wizard.SetValue(ToleranceUnit(wizard, 1), "ppm"));
            Completed(wizard.SetValue("MS2 tolerance", 10.ToString(CultureInfo.CurrentCulture)));
            Completed(wizard.SetValue(ToleranceUnit(wizard, 2), "ppm"));
            TakeScreenshot(wizard, 10);

            LeaveSearchSettings(wizard, "Configure Protein Import Settings", "Shared peptides are");
            Completed(wizard.SetValue(UiName == UI_WINFORMS ? ListsOffering(wizard, FIRST_PROTEIN).First() : "Shared peptides are", FIRST_PROTEIN));
            Completed(wizard.ClickButton(NEXT));

            WaitForCondition(() => IsOnPage(wizard, "Configure Full-Scan Chromatogram Extraction", "Isotope peaks included"),
                message: @"Expecting the full-scan settings page");
            Completed(wizard.SetValue("Mass accuracy", 20.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(wizard, 11);
        }

        private void VerifyResults()
        {
            var document = App.Document;
            var settings = document.Settings;
            Assert.AreEqual(FileCount, settings.MeasuredResults.Chromatograms.Count);
            Assert.IsTrue(settings.HasDocumentLibrary);
            Assert.AreEqual(FullScanMassAnalyzerType.centroided, settings.TransitionSettings.FullScan.PrecursorMassAnalyzer);
            Assert.AreEqual(20, settings.TransitionSettings.FullScan.PrecursorRes);
            var modifications = settings.PeptideSettings.Modifications;
            CollectionAssert.AreEquivalent(new[] { CARBAMIDOMETHYL_C, OXIDATION_M }, modifications.StaticModifications.Select(mod => mod.Name).ToArray());
            CollectionAssert.AreEquivalent(new[] { HEAVY_K, HEAVY_R }, modifications.AllHeavyModifications.Select(mod => mod.Name).ToArray());
            // Every peptide is a protein's, and some were found with each label
            Assert.IsTrue(document.PeptideGroups.All(nodePepGroup => nodePepGroup.IsProtein));
            Assert.IsTrue(document.PeptideTransitionGroups.Any(nodeGroup => nodeGroup.IsLight));
            Assert.IsTrue(document.PeptideTransitionGroups.Any(nodeGroup => !nodeGroup.IsLight));
            // Shared peptides are only the first protein's
            Assert.AreEqual(document.PeptideCount, document.Peptides.Select(nodePep => nodePep.ModifiedTarget).Distinct().Count());
            // Most of what was identified is measured
            int peakCount = document.PeptideTransitionGroups.Count(nodeGroup => nodeGroup.Results[0].Any(chromInfo => chromInfo.Area > 0));
            Assert.IsTrue(peakCount > document.PeptideTransitionGroupCount * 0.9, @"{0} of {1} precursors have a peak", peakCount, document.PeptideTransitionGroupCount);
        }

        // Configuring Skyline to View the Imported Data
        private void ArrangeWindow()
        {
            if (!IsTakingScreenshots)
                return;
            var document = App.Document;
            var nodeProtein = document.PeptideGroups.First(node => node.Peptides.Any(nodePep => nodePep.Peptide.Sequence == PEPTIDE));
            var nodePeptide = nodeProtein.Peptides.First(nodePep => nodePep.Peptide.Sequence == PEPTIDE);
            App.SelectedPath = new IdentityPath(nodeProtein.Id, nodePeptide.Id, nodePeptide.TransitionGroups.First().Id);
            var chromatogram = ShowReplicateChromatogram(document.Settings.MeasuredResults.Chromatograms[0].Name);
            Completed(App.ClickMainMenuItem("View > Library Match"));
            var libraryMatch = App.OpenWindows.Single(window => window.FormId.Contains("Library Match"));
            Completed(libraryMatch.DockBeside(chromatogram.FormId, "Right"));
            Completed(ShowReplicateChromatogram(document.Settings.MeasuredResults.Chromatograms[0].Name).ClickMenuItem(null, "Peptide ID Times > Aligned"));
            TakeScreenshot(App.MainWindow, 14, WINDOW_WIDTH, WINDOW_HEIGHT);

            var peakAreas = ShowPeakAreaReplicateComparison();
            WaitForCondition(() => peakAreas.GetGraphPanes().First().Curves.Any(), message: @"Expecting the peak areas");
            TakeScreenshot(peakAreas, 15);
            Completed(peakAreas.DockBeside(libraryMatch.FormId, "Bottom"));
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            Completed(App.ClickMainMenuItem("View > Arrange Graphs > Column"));
            Completed(ShowReplicateChromatogram(document.Settings.MeasuredResults.Chromatograms[0].Name).ClickMenuItem(null, "Legend"));
            TakeScreenshot(App.MainWindow, 16, WINDOW_WIDTH, WINDOW_HEIGHT);
            TakeCoverScreenshot();
        }
    }
}

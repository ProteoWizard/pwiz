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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;

// Not with the other portable tests: a search takes as long as TestPerf's tests, which are only run when
// perf tests are, which the namespace says
namespace TestPerf
{
    /// <summary>
    /// The Library-Free DIA/SWATH tutorial, as TestPerf's DiaUmpireTutorialTest walks it, through <see cref="ISkylineApp"/>
    /// alone, with the engine the tutorial uses, MS Amanda: the Run Peptide Search wizard making pseudo-DDA spectra of two
    /// DIA runs with DIA-Umpire, searching them, calibrating the library to the iRT standard and extracting the
    /// chromatograms of a few target proteins, then the review of the peaks, mass errors and retention times. What MS
    /// Amanda identifies differs a little from run to run, so the counts are only checked to be about right.
    /// </summary>
    [TestClass]
    public class DiaUmpireTutorialTest : AbstractSearchTutorialTest
    {
        private const string ROOT_NAME = "DIA-TTOF";
        private const string ISOLATION_SCHEME = "ETH TTOF (64 variable)";
        private const int ISOLATION_WINDOW_COUNT = 64;
        private const string SEPARATE_FASTA = "Import target proteins from a separate FASTA";
        private const string IMPORT_PROGRESS_WINDOW = "AllChromatogramsGraph";
        private const string EXAMPLE_PROTEIN = "sp|P63284|CLPB_ECOLI";
        private const string EXAMPLE_PEPTIDE = "TDINQALNR";
        private const double FULL_SCAN_TIME = 23.02;
        private static readonly string[] DIA_FILES = { "collinsb_I180316_001_SW-A.mzML", "collinsb_I180316_002_SW-B.mzML" };

        [TestMethod, NoParallelTesting(TestExclusionReason.RESOURCE_INTENSIVE)]
        public void TestDiaTtofDiaUmpireTutorialPortable()
        {
            TutorialName = "DIA-Umpire-TTOF";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/DIA-TTOF.zip" };
            TestFilesPersistent = new[] { Path.Combine(ROOT_NAME, "DDA_search"), Path.Combine(ROOT_NAME, "DIA") };
            RunSkylineAppTest();
        }

        // DIA-Umpire and the engines write their results beside the files searched, where other tests would find them
        protected override void CleanupPersistentDir()
        {
            string diaFolder = GetTestPath("DIA");
            if (!Directory.Exists(diaFolder))
                return;
            foreach (var pattern in new[] { "*-diaumpire*", "crux.*" })
            {
                foreach (var file in Directory.GetFiles(diaFolder, pattern))
                    FileEx.SafeDelete(file);
            }
            DirectoryEx.SafeDelete(Path.Combine(diaFolder, "crux-output"));
        }

        private string GetTestPath(string relativePath) => TestFilesDirs[0].GetTestPath(Path.Combine(ROOT_NAME, relativePath));

        private static string Format(IFormattable value) => value.ToString(null, CultureInfo.CurrentCulture);

        protected override void DoTest()
        {
            App.NewDocument();
            var saveSettings = Opened(App.ClickMainMenuItem("Settings > Default"), "MultiButtonMsgDlg");
            Completed(saveSettings.DismissWithButton("No"));
            Completed(App.ClickMainMenuItem("Settings > Integrate All"));
            App.SaveDocument(TestFilesDirs[0].GetTestPath("DIA-TTOF-tutorial.sky"));

            var wizard = Opened(App.ClickMainMenuItem("File > Search > Run Peptide Search..."), WIZARD);
            ChooseSearchFiles(wizard);
            ChooseFasta(wizard);
            ChooseModifications(wizard);
            ChooseSearchSettings(wizard);
            ChooseTargets(wizard);
            ChooseTransitionSettings(wizard);
            ChooseFullScanSettings(wizard);
            Search(wizard);
            VerifyResults();
            ReviewPeaks();
            ReviewFullScan();
            ReviewMassErrors();
            ReviewRetentionTimes();
        }

        private void ChooseSearchFiles(IUiWindow wizard)
        {
            TakeScreenshot(wizard, 1);
            ChooseFiles(Opened(wizard.ClickButton("Add Files..."), "OpenDataSourceDialog"), DIA_FILES);
            Completed(wizard.ClickButton("DIA"));
            WaitForCondition(() => IsEnabled(wizard, NEXT), message: @"Expecting the files to search");
            TakeScreenshot(wizard, 2);
            var nameDlg = Shown(() => wizard.ClickButton(NEXT), "ImportResultsNameDlg");
            TakeScreenshot(nameDlg, 3);
            Completed(nameDlg.DismissWithAcceptButton());
        }

        private void ChooseFiles(IUiWindow openDataSource, params string[] names)
        {
            Completed(openDataSource.SetValue("Source name", GetTestPath("DIA")));
            Completed(openDataSource.ClickButton("Open"));
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(names)));
            Completed(openDataSource.DismissWithAcceptButton());
        }

        private void ChooseFasta(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Select FASTA to Search", "FASTA file"), message: @"Expecting the FASTA page");
            TakeScreenshot(wizard, 4);
            Assert.AreEqual(Format(0), wizard.GetValue("Max missed cleavages"));
            BrowseForFasta(wizard, Path.Combine("DDA_search", "nodecoys_3mixed_human_yeast_ecoli_20140403_iRT.fasta"));
            Completed(wizard.SetValue("iRT standard peptides", IrtStandard.BIOGNOSYS_11.Name));
            TakeScreenshot(wizard, 5);
            Completed(wizard.ClickButton(NEXT));
        }

        private void BrowseForFasta(IUiWindow wizard, string relativePath)
        {
            var fastaDialog = Opened(wizard.ClickButton("Browse..."), "Dialog");
            Completed(fastaDialog.SetValue("File name", GetTestPath(relativePath)));
            Completed(fastaDialog.DismissWithAcceptButton());
        }

        private void ChooseModifications(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Add Modifications", "Select / deselect all"), message: @"Expecting the modifications page");
            var editModifications = EditModifications(wizard, "Edit structural modifications...");
            AddModification(editModifications, OXIDATION_M, null);
            Completed(editModifications.DismissWithAcceptButton());
            foreach (var modification in wizard.GetOptions(MODIFICATIONS_LIST))
                Completed(wizard.CheckItem(MODIFICATIONS_LIST, modification, true));
            TakeScreenshot(wizard, 6);
            Completed(wizard.ClickButton(NEXT));
        }

        private void ChooseSearchSettings(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Search Settings", "MS1 tolerance"), message: @"Expecting the search settings page");
            Completed(wizard.SetValue("Search engine", "MSAmanda"));
            Completed(wizard.SetValue("MS1 tolerance", Format(30)));
            Completed(wizard.SetValue(ToleranceUnit(wizard, 1), "ppm"));
            Completed(wizard.SetValue("MS2 tolerance", Format(40)));
            Completed(wizard.SetValue(ToleranceUnit(wizard, 2), "ppm"));
            Completed(wizard.SetValue("Max q-value", Format(0.05)));
            TakeScreenshot(wizard, 7);
            LeaveSearchSettings(wizard, "DIA Workflow", "Instrument preset");

            Assert.AreEqual(true.ToString(), wizard.GetValue("Run DIA files through DIA-Umpire"));
            Completed(wizard.SetValue("Instrument preset", "TripleTOF"));
            Completed(wizard.SetValue("Estimate background", true.ToString()));
            TakeScreenshot(wizard, 8);
            Completed(wizard.ClickButton(NEXT));
        }

        // The proteins to measure are fewer than those searched
        private void ChooseTargets(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Configure Protein Import Settings", SEPARATE_FASTA), message: @"Expecting the protein import page");
            Completed(wizard.SetValue(SEPARATE_FASTA, true.ToString()));
            BrowseForFasta(wizard, Path.Combine("DIA", "target_protein_sequences.fasta"));
            Completed(wizard.ClickButton(NEXT));
        }

        private void ChooseTransitionSettings(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Configure Transition Settings", "Product ions from"), message: @"Expecting the transition settings page");
            Completed(wizard.SetValue("Use DIA precursor window for exclusion", false.ToString()));
            Completed(wizard.SetValue("Precursor charges", "2, 3, 4"));
            Completed(wizard.SetValue("Ion types", "y, b"));
            Assert.AreEqual(Format(0.05), wizard.GetValue("Ion match tolerance"));
            Assert.AreEqual(Format(6), wizard.GetValue("Pick"));
            TakeScreenshot(wizard, 9);
            Completed(wizard.ClickButton(NEXT));
        }

        private void ChooseFullScanSettings(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Configure Full-Scan Chromatogram Extraction", "Isotope peaks included"),
                message: @"Expecting the full-scan settings page");
            Assert.AreEqual(TransitionFullScan.MassAnalyzerToString(FullScanMassAnalyzerType.centroided), wizard.GetValue("Product mass analyzer"));
            Completed(wizard.SetValue("Mass Accuracy", Format(20)));
            var isolationScheme = Opened(wizard.SetValue("Isolation scheme", "<Add...>"), "EditIsolationSchemeDlg");
            Completed(isolationScheme.SetValue("Name", ISOLATION_SCHEME));
            Completed(isolationScheme.ClickButton("Prespecified isolation windows"));
            ChooseFiles(Opened(isolationScheme.ClickButton("Import..."), "OpenDataSourceDialog"), DIA_FILES[0]);
            WaitForCondition(() => Rows(isolationScheme).Length == ISOLATION_WINDOW_COUNT, message: @"Expecting the isolation windows of the file");
            Assert.AreEqual(true.ToString(), isolationScheme.GetValue("Specify Margin"));
            TakeScreenshot(isolationScheme, 10);
            var windowsGraph = Shown(() => isolationScheme.ClickButton("Graph..."), "DiaIsolationWindowsGraphForm");
            TakeScreenshot(windowsGraph, 11);
            Completed(windowsGraph.DismissWithCancelButton());
            Completed(isolationScheme.DismissWithAcceptButton());
            TakeScreenshot(wizard, 12);
        }

        private void Search(IUiWindow wizard)
        {
            if (IsTakingScreenshots)
            {
                App.FreezeImportProgress(new ImportProgressFreeze(39, "00:00:22", 1e4f, new Dictionary<string, int>
                {
                    { "collinsb_I180316_001", 40 }, { "collinsb_I180316_002", 41 },
                }));
            }
            try
            {
                RunSearch(wizard, "%", 13);
                if (IsTakingScreenshots)
                {
                    WaitForCondition(() => App.IsImportProgressFrozen, message: @"Expecting the import progress to hold still");
                    TakeScreenshot(FindWindow(IMPORT_PROGRESS_WINDOW), 15);
                }
            }
            finally
            {
                if (IsTakingScreenshots)
                    App.ReleaseImportProgress();
            }
            WaitForDocumentLoaded(SEARCH_WAIT_MILLIS);
            if (App.OpenWindows.Any(window => window.FormId.StartsWith(IMPORT_PROGRESS_WINDOW + ":")))
                Completed(FindWindow(IMPORT_PROGRESS_WINDOW).DismissWithCancelButton());
        }

        private void VerifyResults()
        {
            var document = App.Document;
            var settings = document.Settings;
            Assert.AreEqual(DIA_FILES.Length, settings.MeasuredResults.Chromatograms.Count);
            Assert.IsTrue(settings.HasDocumentLibrary);
            Assert.AreEqual(ISOLATION_SCHEME, settings.TransitionSettings.FullScan.IsolationScheme.Name);
            // The standard, and most of the thirteen target proteins, not the thousands searched
            Assert.AreEqual(IrtStandard.BIOGNOSYS_11.Peptides.Count, document.PeptideGroups.First().PeptideCount);
            AssertInRange(document.PeptideGroupCount, 8, 14, @"proteins");
            AssertInRange(document.PeptideCount, 80, 200, @"peptides");
            Assert.IsTrue(document.PeptideTransitions.All(nodeTran => !nodeTran.IsMs1));
            AssertInRange(settings.PeptideSettings.Libraries.Libraries[0].LibraryDetails.UniquePeptideCount, 8000, 25000, @"library peptides");
            var predictor = settings.PeptideSettings.Prediction.RetentionTime;
            Assert.IsInstanceOfType(predictor?.Calculator, typeof(RCalcIrt));
        }

        private static void AssertInRange(int count, int min, int max, string name)
        {
            Assert.IsTrue(min <= count && count <= max, @"Expecting {0} to {1} {2}, not {3}", min, max, name, count);
        }

        private void ReviewPeaks()
        {
            if (UiName != UI_WINFORMS)
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
            var arrangeGraphs = Opened(App.ClickMainMenuItem("View > Arrange Graphs > Grouped..."), "ArrangeGraphsGroupedDlg");
            Completed(arrangeGraphs.SetValue("Group panes", Format(2)));
            Completed(arrangeGraphs.SetValue("Distribute graphs among groups", true.ToString()));
            Completed(arrangeGraphs.SetValue("Display", "Row"));
            Completed(arrangeGraphs.SetValue("Sort order", "Document"));
            Completed(arrangeGraphs.DismissWithAcceptButton());
            App.SaveDocument(App.DocumentFilePath);

            FindTarget(EXAMPLE_PROTEIN);
            Assert.AreEqual(EXAMPLE_PROTEIN, ((PeptideGroupDocNode)App.Document.FindNode(App.SelectedPath)).Name);
            ShowPeakAreaReplicateComparison();
            Completed(App.ClickMainMenuItem("View > Retention Times > Replicate Comparison"));
            TakeScreenshot(App.MainWindow, 18, 1226, 900);
            FindTarget(EXAMPLE_PEPTIDE);
            AssertPeptideSelected(EXAMPLE_PEPTIDE);
            TakeScreenshot(App.MainWindow, 19, 1226, 900);
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            TakeCoverScreenshot();
        }

        private void ReviewFullScan()
        {
            // The transitions of one precursor, which are what the spectra are of
            var peptidePath = App.SelectedPath;
            App.SelectedPath = new IdentityPath(peptidePath, ((PeptideDocNode)App.Document.FindNode(peptidePath)).TransitionGroups.First().Id);
            var chromatogram = ShowReplicateChromatogram(App.Document.Settings.MeasuredResults.Chromatograms[0].Name);
            TakeScreenshot(chromatogram, 20, 485, 322);
            App.ShowFullScan(FULL_SCAN_TIME, null);
            var fullScan = FindWindow("GraphFullScan");
            SetPressed(fullScan, "Zoom to Selection", true);
            Assert.IsTrue(fullScan.GetGraphPanes().Any(pane => pane.Curves.Count > 0));
            TakeScreenshot(fullScan, 21, 725, 454);
            SetPressed(fullScan, "Zoom to Selection", false);
            TakeScreenshot(fullScan, 22, 725, 454);
            Completed(fullScan.DismissWithCancelButton());
        }

        private IUiWindow FindSummaryGraph(string name) =>
            App.OpenWindows.Single(window => window.FormId.StartsWith(@"GraphSummary:") && window.FormId.Contains(name));

        private void ReviewMassErrors()
        {
            Completed(App.ClickMainMenuItem("View > Mass Errors > Histogram"));
            var massErrors = FindSummaryGraph(@"Mass Error");
            // The mean and the standard deviation
            WaitForCondition(() => massErrors.GetGraphPanes().Single().Labels.Any(label => Regex.Matches(label, @"\d+[.,]\d+").Count == 2),
                message: @"Expecting the mass errors");
            TakeScreenshot(massErrors, 23, 632, 456);
            Completed(massErrors.DismissWithCancelButton());
        }

        private void ReviewRetentionTimes()
        {
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Regression", "Score To Run")));
            IUiWindow Regression() => FindSummaryGraph(@"Score To Run");
            WaitForCondition(() => Regression().GetGraphPanes().Single().Curves.Any(curve => curve.X.Count >= IrtStandard.BIOGNOSYS_11.Peptides.Count),
                LOAD_WAIT_MILLIS, @"Expecting the regression");
            TakeScreenshot(Regression(), 24, 728, 527);
            Completed(Regression().ClickMenuItem(null, "Plot > Residuals"));
            TakeScreenshot(Regression(), 25, 728, 527);
            Completed(Regression().ClickMenuItem(null, "Plot > Correlation"));
            Completed(Regression().DismissWithCancelButton());
        }
    }
}

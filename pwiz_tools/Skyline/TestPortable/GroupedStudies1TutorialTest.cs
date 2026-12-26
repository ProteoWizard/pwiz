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
using pwiz.Common.DataBinding;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Grouped Studies tutorial, as TestTutorial's GroupedStudies1TutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone, so it runs against every user interface. Importing results and
    /// the peak editing that follows are left out: after the first look at the document, the test opens
    /// the finished document the tutorial ships, as its Review Statistics section does, and walks the
    /// reports, the peak areas graph and the group comparison on it. Steps that only take screenshots
    /// are left out. In Auto-Screenshot mode, the steps it shares with the tutorial save their screenshots,
    /// numbered as the tutorial numbers them. The method is not named TestGroupedStudies1Tutorial because
    /// TestRunner requires test names to be unique.
    /// </summary>
    [TestClass]
    public class GroupedStudies1TutorialTest : AbstractTutorialAppTest
    {
        private const string TRUNCATED_PRECURSORS = "Truncated Precursors";
        private const string MISSING_PEAKS = "Missing Peaks";
        private const string SUBJECT_ID = "SubjectId";
        private const string BIO_REPLICATE = "BioReplicate";
        private const string CONDITION = "Condition";
        private const string MISSING_DATA = "MissingData";
        private const string HEALTHY = "Healthy";
        private const string DISEASED = "Diseased";
        private const string COMPARISON_NAME = "Healthy v. Diseased";
        private const string IDENTITY_ANNOTATION = "Identity annotation (for technical replicates)";
        private const string KEPT_PEPTIDE = "VVLSGSDATLAYSAFK";
        // Precursor results with a truncated peak when the tutorial first lists them, with all the runs imported and
        // with the fewer runs of a quicker test, and in the finished document, and the peptides the finished document
        // marks as missing data
        private const int FIRST_TRUNCATED_ROW_COUNT = 129, QUICK_TRUNCATED_ROW_COUNT = 86;
        private const int TRUNCATED_ROW_COUNT = 163;
        private const int MISSING_DATA_PEPTIDE_COUNT = 33;
        // The subjects whose runs the WinForms test imports when it takes no screenshots
        private static readonly string[] QUICK_IMPORT_SUBJECTS = { "D_103", "D_108", "D_138", "D_196", "H_146", "H_148", "H_159", "H_162" };
        // The list of files in the data source dialog, a ListView in WinForms Skyline
        private const string LIST_BOX = "ListBox";
        private const string IMPORT_PROGRESS_WINDOW = "AllChromatogramsGraph";
        private const string RETENTION_TIMES_GRAPH = "GraphSummary:Retention Times";
        private const string CHROMATOGRAM_GRAPH = "GraphChromatogram";
        // The sizes of the WinForms screenshots of the graphs, which the layouts the WinForms test restores give them
        private const int RT_WIDTH = 883, RT_HEIGHT = 400;
        private const int AREA_WIDTH = 812, AREA_HEIGHT = 339;
        private const int CHROM_WIDTH = 507, CHROM_HEIGHT = 351;
        private const int NARROW_CHROM_WIDTH = 374;
        private const int NO_PEAK_CHROM_WIDTH = 366, NO_PEAK_CHROM_HEIGHT = 339;
        private const int SHORT_AREA_HEIGHT = 315;
        private const int CONDITION_WIDTH = 272, WIDE_CONDITION_WIDTH = 322;
        private const string ANNOTATION_LIST = "CheckedListBox";
        private const string TARGETS_FORM = "SequenceTreeForm:Targets";
        private const string MAIN_WINDOW = "SkylineWindow";
        private const int STATUS_COUNTS_WIDTH = 256, STATUS_COUNTS_HEIGHT = 23;
        private const int MAXIMIZED_WIDTH = 1906, MAXIMIZED_HEIGHT = 1025;
        private const int DOCKING_WIDTH = 1500, DOCKING_HEIGHT = 1000;
        private const int TARGETS_CLIP_WIDTH = 288, TARGETS_CLIP_HEIGHT = 60;
        // The second checked list in Document Settings, on the Group Comparisons tab
        private const string GROUP_COMPARISON_LIST = "CheckedListBox";
        private const int PEPTIDE_AREAS_WIDTH = 491, PEPTIDE_AREAS_HEIGHT = 404;
        private const string PEPTIDE_AREAS_GRAPH = "GraphSummary:Peak Areas - Peptide Comparison";
        private const int FIND_RESULTS_WIDTH = 595, FIND_RESULTS_HEIGHT = 305;
        private const string FIND_RESULTS = "FindResultsForm";
        private const string ALSO_SEARCH_FOR = "Also search for";
        private const string SHOW_ADVANCED = "Show Advanced >>";
        private const string TRUNCATED_PEAKS = "Truncated peaks";
        private const int IMPORT_WAIT_MILLIS = 10 * 60 * 1000;

        [TestMethod]
        public void TestGroupedStudies1TutorialPortable()
        {
            TutorialName = "GroupedStudies";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/GroupedStudies1Mzml.zip" };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath)
        {
            return TestFilesDirs[0].GetTestPath(Path.Combine("GroupedStudies1Mzml", relativePath));
        }

        protected override void DoTest()
        {
            App.OpenDocument(GetTestPath(@"Heart Failure\raw\Rat_plasma.sky"));
            WaitForDocumentLoaded();
            AssertEx.IsDocumentState(App.Document, null, 49, 137, 137, 789);
            ShowDocumentCounts();
            SortPrecursorsByLibrary();
            ImportResults();
            ExploreTopPeptides();
            ExploreGlobalStandards();
            ExploreBottomPeptides();
            OpenFinishedDocument();
            ShowPoorRunToRunCorrelation();
            ReviewAnnotations();
            PasteReplicateAnnotations();
            MarkMissingData();
            ShowMissingDataTargets();
            AddMissingPeaksReport();
            ReviewMissingPeaks();
            ShowPeakAreasByCondition();
            CompareGroups();
            ChangeComparisonSettings();
            DeletePeptides();
            if (IsTakingScreenshots)
            {
                SelectPeptide(0);
                ShowRetentionTimes();
                TakeCoverScreenshot();
            }
        }

        // The whole window, maximized, with the graphs the tutorial has arranged showing the first peptide
        private void ShowMainWindow()
        {
            var peakAreas = ShowPeakAreaReplicateComparison();
            var retentionTimes = ShowRetentionTimes();
            SelectPeptide(0);
            if (UiName != UI_WINFORMS)
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
            // The graphs dealt among three panes, as the tutorial arranges its chromatograms
            var arrangeGraphs = Opened(App.ClickMainMenuItem("View > Arrange Graphs > Grouped..."), "ArrangeGraphsGroupedDlg");
            Completed(arrangeGraphs.SetValue("Group panes", 3.ToString(CultureInfo.CurrentCulture)));
            Completed(arrangeGraphs.SetValue("Distribute graphs among groups", true.ToString()));
            Completed(arrangeGraphs.SetValue("Display", "Tiled"));
            Completed(arrangeGraphs.SetValue("Sort order", "Document"));
            TakeScreenshot(arrangeGraphs, 7);
            Completed(arrangeGraphs.DismissWithAcceptButton());
            if (IsTakingScreenshots)
            {
                var mainWindow = App.OpenWindows.First(window => window.FormId.StartsWith(MAIN_WINDOW));
                TakeScreenshot(mainWindow, 8, MAXIMIZED_WIDTH, MAXIMIZED_HEIGHT);
            }
            if (IsTakingScreenshots)
            {
                // The summary graphs along the bottom of the window, as the tutorial docks them
                var window = App.OpenWindows.First(w => w.FormId.StartsWith(MAIN_WINDOW));
                Completed(retentionTimes.DockAtEdge("Bottom"));
                TakeScreenshot(window, 4, DOCKING_WIDTH, DOCKING_HEIGHT);
                Completed(peakAreas.DockBeside(retentionTimes.FormId, "Right"));
                TakeScreenshot(window, 5, DOCKING_WIDTH, DOCKING_HEIGHT);
            }
        }

        // The status bar's counts with the first protein selected, as the document opens in WinForms Skyline
        private void ShowDocumentCounts()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.MoleculeGroups, 0);
            if (IsTakingScreenshots)
            {
                var mainWindow = App.OpenWindows.First(window => window.FormId.StartsWith(MAIN_WINDOW));
                TakeCornerScreenshot(mainWindow, 1, STATUS_COUNTS_WIDTH, STATUS_COUNTS_HEIGHT);
            }
        }

        private void SortPrecursorsByLibrary()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem("Reports", Resources.SkylineViewContext_GetDocumentGridRowSources_Precursors));
            Completed(DocumentGrid.ClickMenuItem(ColumnCaptions.LibraryName, "Sort Descending"));
            int libraryColumn = ColumnIndex(DocumentGrid, ColumnCaptions.LibraryName);
            var rows = Rows(DocumentGrid);
            Assert.AreEqual(137, rows.Length);
            Assert.AreEqual("Rat (NIST) (Rat_plasma2)", rows[48][libraryColumn]);
            Assert.AreEqual("Rat (GPM) (Rat_plasma2)", rows[49][libraryColumn]);
            Assert.AreEqual(string.Empty, rows[80][libraryColumn]);
            TakeScreenshot(DocumentGrid, 2);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        private void ImportResults()
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            // The files dialog starts in the folder of the document, where the tutorial keeps the runs
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            var runs = openDataSource.GetOptions(LIST_BOX).Where(name => name.EndsWith(".mzML")).ToList();
            Assert.AreEqual(42, runs.Count);
            // As the WinForms test, all the runs only for screenshots, and fewer, to be quicker, otherwise
            if (!IsAutoScreenshotMode)
                runs = runs.Where(run => QUICK_IMPORT_SUBJECTS.Any(subject => run.StartsWith(subject + "_REP"))).ToList();
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            // The progress window holds still once the first file has loaded, at the progress the WinForms
            // test shows, so the screenshot is the same whatever the timing of the import
            if (IsTakingScreenshots)
            {
                App.FreezeImportProgress(new ImportProgressFreeze(5, "00:00:06", 1.65e7f,
                    new Dictionary<string, int> { { "D_102_REP1", 72 }, { "D_102_REP2", 71 }, { "D_102_REP3", 72 } }));
            }
            var result = openDataSource.ClickButton("Open");
            // The progress of the import shows in a window of its own
            if (!result.Completed)
                Assert.IsTrue(result.FormId.StartsWith(IMPORT_PROGRESS_WINDOW + ":"), result.FormId);
            if (IsTakingScreenshots)
            {
                try
                {
                    WaitForCondition(() => App.IsImportProgressFrozen, message: @"Expecting the import progress to hold still");
                    TakeScreenshot(FindWindow(IMPORT_PROGRESS_WINDOW), 3);
                }
                finally
                {
                    App.ReleaseImportProgress();
                }
            }
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            CollectionAssert.AreEqual(runs.Select(Path.GetFileNameWithoutExtension).ToList(),
                chromatograms.Select(chromatogram => chromatogram.Name).ToList());
            Assert.IsTrue(chromatograms.All(chromatogram => chromatogram.IsLoaded));
            App.SaveDocument(App.DocumentFilePath);
        }

        // As the WinForms test's ExploreTopPeptides: the summary graphs and the chromatograms of the first
        // peptides of the document just imported
        private void ExploreTopPeptides()
        {
            ShowMainWindow();
            var retentionTimes = ShowRetentionTimes();
            SelectPeptide(0);
            TakeScreenshot(retentionTimes, 9, RT_WIDTH, RT_HEIGHT);
            Completed(App.ClickMainMenuItem("Edit > Delete"));
            Assert.AreEqual(136, App.Document.MoleculeCount);
            SelectPeptide(0);
            TakeScreenshot(retentionTimes, 10, RT_WIDTH, RT_HEIGHT);

            var peakAreas = ShowPeakAreaReplicateComparison();
            TakeScreenshot(peakAreas, 11, AREA_WIDTH, AREA_HEIGHT);
            Completed(peakAreas.ClickMenuItem(null, "Normalized To > " + NormalizeOption.TOTAL.Caption));
            TakeScreenshot(peakAreas, 12, AREA_WIDTH, AREA_HEIGHT);

            TakeChromatogramScreenshot("D_103_REP3", 13);
            ChangePeak("D_103_REP3", 30.11, 30.43);
            TakeChromatogramScreenshot("H_162_REP1", 14);
            ChangePeak("D_108_REP2", 30.11, 30.5);

            FindTruncatedPeaks();
            AddTruncatedPrecursorsReport();

            // The Find form remembers Truncated peaks, which would find a precursor before the peptide
            var find = Shown(() => App.ClickMainMenuItem("Edit > Find..."), "FindNodeDlg");
            Completed(find.CheckItem(ALSO_SEARCH_FOR, TRUNCATED_PEAKS, false));
            Completed(find.SetValue("Find what", "DFATVYVDAVK"));
            Completed(find.ClickButton("Find Next"));
            Completed(find.DismissWithButton("Close"));
            AssertPeptideSelected("DFATVYVDAVK");
            TakeChromatogramScreenshot("D_196_REP3", 20);

            SelectPeptide(1);
            ActivateReplicate("D_196_REP3");
            AssertPeptideSelected("LGGEEVSVACK");
            TakeScreenshot(ShowRetentionTimes(), 21, RT_WIDTH, RT_HEIGHT);
            Completed(ShowPeakAreaReplicateComparison().ClickMenuItem(null, "Normalized To > " + NormalizeOption.NONE.Caption));
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 22, AREA_WIDTH, AREA_HEIGHT);

            Completed(ShowPeakAreaReplicateComparison().ClickMenuItem(null, "Normalized To > " + NormalizeOption.TOTAL.Caption));
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            TakeChromatogramScreenshot("D_172_REP2", 23);
            TakeChromatogramScreenshot("D_138_REP1", 24);
            SelectPeptide(2);
            TakeChromatogramScreenshot("D_154_REP1", 25);
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 26, AREA_WIDTH, AREA_HEIGHT);

            SelectPeptide(3);
            AssertPeptideSelected("GSYNLQDLLAQAK");
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > None"));
            TakeChromatogramScreenshot("D_103_REP1", 27);
            TakeChromatogramScreenshot("D_103_REP3", 28);
            ActivateReplicate("H_148_REP1");
            ChangePeak("D_103_REP3", null, null);
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 29, AREA_WIDTH, AREA_HEIGHT);
            foreach (var replicate in new[] { "D_108_REP2", "H_146_REP2", "H_159_REP2", "H_162_REP3" })
                ChangePeak(replicate, null, null);
            TakeChromatogramScreenshot("H_148_REP2", 30);
            foreach (var replicate in new[] { "H_148_REP2", "H_159_REP3", "H_160_REP2", "H_161_REP3", "H_162_REP2" })
                ChangePeak(replicate, 31.8, 32.2);
            ActivateReplicate("H_162_REP3");
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 31, AREA_WIDTH, AREA_HEIGHT);
            ActivateReplicate("D_103_REP3");
            TakeScreenshot(ShowRetentionTimes(), 32, RT_WIDTH, RT_HEIGHT);

            SelectPeptide(4);
            Completed(App.ClickMainMenuItem("Edit > Delete"));
            SelectPeptide(4);
            AssertPeptideSelected("TSDQIHFFFAK");
            TakeScreenshot(ShowRetentionTimes(), 33, RT_WIDTH, RT_HEIGHT);
            Completed(ShowRetentionTimes().ClickMenuItem(null, "Order > Acquired Time"));
            TakeScreenshot(ShowRetentionTimes(), 34, RT_WIDTH, RT_HEIGHT);

            SelectPeptide(7);
            ChangePeak("D_108_REP2", 26.8, 27.4);
            TakeChromatogramScreenshot("D_108_REP2", 35, NARROW_CHROM_WIDTH);
            TakeChromatogramScreenshot("H_162_REP3", 36, NARROW_CHROM_WIDTH);

            FindTarget("FGLYSDQMR");
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 37, AREA_WIDTH, AREA_HEIGHT);
            Completed(App.ClickMainMenuItem("Edit > Delete"));
        }

        private void ExploreGlobalStandards()
        {
            SetIntegrateAll();
            int peptideCount = App.Document.MoleculeCount;
            SetNormalization(NormalizeOption.TOTAL);
            SelectPeptide(peptideCount - 1);
            AssertPeptideSelected("AFGLSSPR");
            SelectPeptide(peptideCount - 2);
            AssertPeptideSelected(KEPT_PEPTIDE);
            TakeScreenshot(ShowRetentionTimes(), 38, RT_WIDTH, RT_HEIGHT);
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 39, AREA_WIDTH, AREA_HEIGHT);
            SelectPeptide(peptideCount - 3);
            AssertPeptideSelected("HLNGFSVPR");
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 40, AREA_WIDTH, AREA_HEIGHT);

            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            TakeChromatogramScreenshot("H_159_REP2", 41);

            // A protein, then everything, shows a summed chromatogram for each of its peptides
            SetNormalization(NormalizeOption.NONE);
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.MoleculeGroups, App.Document.MoleculeGroupCount - 1);
            TakeChromatogramScreenshot("D_102_REP1", 42, zoomTo: (12, 29));
            Completed(App.ClickMainMenuItem("Edit > Select All"));
            TakeChromatogramScreenshot("D_102_REP1", 43, zoomTo: (10, 45));

            var peptideAreas = ShowGraph(TreePath("View", "Peak Areas", "Peptide Comparison"), PEPTIDE_AREAS_GRAPH);
            Completed(peptideAreas.ClickMenuItem(null, "Order > Retention Time"));
            // Avalonia Skyline's Peptide Comparison always shows a precursor's total
            if (UiName == UI_WINFORMS)
                Completed(peptideAreas.ClickMenuItem(null, "Transitions > Total"));
            Completed(peptideAreas.ClickMenuItem(null, "CV Values"));
            SelectPeptide(peptideCount - 3);
            // The first 15 peptides: WinForms Skyline numbers them from 1, Avalonia from 0
            if (UiName == UI_WINFORMS)
                Completed(peptideAreas.ZoomGraphX(0, 15.5));
            else
                Completed(peptideAreas.ZoomGraphX(-0.5, 14.5));
            TakeScreenshot(peptideAreas, 44, PEPTIDE_AREAS_WIDTH, PEPTIDE_AREAS_HEIGHT);
            Completed(peptideAreas.ClickMenuItem(null, "CV Values"));

            FindTarget("LGPLVEQGR");
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 45, AREA_WIDTH, SHORT_AREA_HEIGHT);
            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(peakAreas.ClickMenuItem(null, "Transitions > All"));
            SetNormalization(NormalizeOption.TOTAL);
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 46, AREA_WIDTH, SHORT_AREA_HEIGHT);
        }

        private void ExploreBottomPeptides()
        {
            SetIntegrateAll();
            int peptideCount = App.Document.MoleculeCount;
            SelectPeptide(peptideCount - 4);
            AssertPeptideSelected("DVFSQQADLSR");
            int i = SelectPeptidesUpUntil("IFSQQADLSR");
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > None"));
            TakeChromatogramScreenshot("H_146_REP1", 47);
            TakeScreenshot(ShowRetentionTimes(), 48, RT_WIDTH, RT_HEIGHT);
            TakeChromatogramsScreenshot(new[] { "H_161_REP1", "H_148_REP2", "D_102_REP3" }, 49, 1151, (13.2, 15.8));

            SelectPeptide(i);
            i = SelectPeptidesUpUntil("MLSGFIPLKPTVK");
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 50, AREA_WIDTH, AREA_HEIGHT);
            TakeChromatogramScreenshot("D_138_REP1", 51, 551, 369);
            SetNormalization(NormalizeOption.NONE);
            TakeChromatogramsScreenshot(new[] { "H_148_REP1", "H_148_REP2", "H_148_REP3" }, 52, 1147);
            TakeScreenshot(ShowRetentionTimes(), 53, RT_WIDTH, RT_HEIGHT);
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 54, AREA_WIDTH, AREA_HEIGHT);
            // As the WinForms test, only with all the data imported
            if (ActivateReplicate("D_154_REP3"))
            {
                TakeChromatogramScreenshot("D_154_REP3", 55);
                ChangePeak("D_154_REP3", 23, 23.5);
            }

            SetNormalization(NormalizeOption.TOTAL);
            SelectPeptidesUpUntil("GMYESLPVVAVK");
            Completed(App.ClickMainMenuItem("Edit > Delete"));
            i = SelectPeptidesUpUntil("ETGLMAFTNLK");
            TakeChromatogramScreenshot("D_103_REP1", 56);

            SelectPeptide(i);
            SelectPeptidesUpUntil("YANVIAYDHSR");
            AssertLowDotProducts(0.6);
            i = SelectPeptidesUpUntil("TDEDVPSGPPR");
            AssertLowDotProducts(0.35);
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 57, AREA_WIDTH, AREA_HEIGHT);
            TakeChromatogramScreenshot("D_196_REP1", 58);

            SelectPeptidesUpUntil("SPQGLGASTAEISAR");
            if (ActivateReplicate("D_154_REP1"))
                ChangePeak("D_154_REP1", 17.2, 17.65);
            SelectPeptidesUpUntil("CSSLLWAGAAWLR");
            ActivateReplicate("D_154_REP1");
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 59, AREA_WIDTH, AREA_HEIGHT);
            Completed(ShowPeakAreaReplicateComparison().ClickMenuItem(null, "Order > Document"));
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 60, AREA_WIDTH, AREA_HEIGHT);
            TakeScreenshot(ShowRetentionTimes(), 61, RT_WIDTH, RT_HEIGHT);
            TakeChromatogramScreenshot("D_102_REP3", 62, NO_PEAK_CHROM_WIDTH, NO_PEAK_CHROM_HEIGHT);
            TakeChromatogramScreenshot("D_108_REP1", 63, NO_PEAK_CHROM_WIDTH, NO_PEAK_CHROM_HEIGHT);
            // Opening the finished document next asks to save the changes otherwise
            App.SaveDocument(App.DocumentFilePath);
        }

        // The finished document's peak areas for CSSLLWAGAAWLR, not normalized, in acquisition order
        private void ShowPoorRunToRunCorrelation()
        {
            FindTarget("CSSLLWAGAAWLR");
            AssertPeptideSelected("CSSLLWAGAAWLR");
            ActivateReplicate("D_154_REP1");
            SetNormalization(NormalizeOption.NONE);
            Completed(ShowPeakAreaReplicateComparison().ClickMenuItem(null, "Order > Acquired Time"));
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 64, AREA_WIDTH, AREA_HEIGHT);
            SetNormalization(NormalizeOption.TOTAL);
        }

        // Settings > Integrate All, unless the document integrates all already
        private void SetIntegrateAll()
        {
            if (!App.Document.Settings.TransitionSettings.Integration.IsIntegrateAll)
                Completed(App.ClickMainMenuItem("Settings > Integrate All"));
            Assert.IsTrue(App.Document.Settings.TransitionSettings.Integration.IsIntegrateAll);
        }

        private void SetNormalization(NormalizeOption normalizeOption)
        {
            Completed(ShowPeakAreaReplicateComparison().ClickMenuItem(null, "Normalized To > " + normalizeOption.Caption));
        }

        // Selects the peptides before the selected one, one at a time, up to the one with this sequence, as the
        // WinForms test does, and returns its index
        private int SelectPeptidesUpUntil(string sequence)
        {
            var peptides = App.Document.Molecules.ToList();
            int i = peptides.FindIndex(peptide => ReferenceEquals(peptide.Id, App.SelectedPath.GetPathTo((int)SrmDocument.Level.Molecules).Child));
            Assert.IsTrue(i >= 0, @"Expecting a selected peptide");
            do
            {
                Assert.IsTrue(--i >= 0, @"No peptide {0} before the selected one", sequence);
                SelectPeptide(i);
            }
            while (peptides[i].Peptide.Sequence != sequence);
            return i;
        }

        // Every replicate of the selected peptide's first precursor matches the library poorly
        private void AssertLowDotProducts(double dotProduct)
        {
            var peptide = (PeptideDocNode)App.Document.FindNode(App.SelectedPath);
            foreach (var chromInfo in peptide.TransitionGroups.First().ChromInfos)
            {
                Assert.IsTrue(chromInfo.LibraryDotProduct <= dotProduct,
                    @"Found dotp {0} greater than {1}", chromInfo.LibraryDotProduct, dotProduct);
            }
        }

        // Edit > Find... for the truncated peaks, as the WinForms test does, and Find All for the Find Results view
        private void FindTruncatedPeaks()
        {
            var find = Shown(() => App.ClickMainMenuItem("Edit > Find..."), "FindNodeDlg");
            Completed(find.SetValue("Find what", string.Empty));
            if (find.GetControls().Any(control => control.Path?.Text == SHOW_ADVANCED))
                Completed(find.ClickButton(SHOW_ADVANCED));
            Completed(find.CheckItem(ALSO_SEARCH_FOR, TRUNCATED_PEAKS, true));
            TakeScreenshot(find, 15);
            Completed(find.ClickButton("Find All"));
            Completed(find.DismissWithButton("Close"));
            var findResults = FindWindow(FIND_RESULTS);
            var matches = findResults.GetOptions(LIST_BOX);
            Assert.AreNotEqual(0, matches.Length);
            Completed(findResults.SetValue(LIST_BOX, matches[0]));
            TakeScreenshot(findResults, 16, FIND_RESULTS_WIDTH, FIND_RESULTS_HEIGHT);
        }

        private IUiWindow ShowRetentionTimes()
        {
            return ShowGraph(TreePath("View", "Retention Times", "Replicate Comparison"), RETENTION_TIMES_GRAPH);
        }

        // As the WinForms test's ChangePeakBounds, which drags across the chromatogram graph, and RemovePeak, which
        // the graph's menu does: the selected peptide's peak in a replicate the import included, from start to end,
        // or none
        private void ChangePeak(string replicate, double? startTime, double? endTime)
        {
            var document = App.Document;
            var chromatograms = document.Settings.MeasuredResults.Chromatograms.FirstOrDefault(c => c.Name == replicate);
            if (chromatograms == null)
                return;
            var peptidePath = App.SelectedPath;
            var peptide = (PeptideDocNode)document.FindNode(peptidePath);
            var groupPath = new IdentityPath(peptidePath, peptide.TransitionGroups.First().Id);
            var filePath = chromatograms.MSDataFilePaths.First();
            bool remove = !startTime.HasValue;
            if (UiName != UI_WINFORMS)
            {
                // In the chromatogram graph of the replicate, as the tutorial has the reader do it
                int shownReplicate = App.SelectedResultsIndex;
                ActivateReplicate(replicate);
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
                var chromatogramGraph = App.GetWindow(CHROMATOGRAM_GRAPH + ":" + replicate);
                Completed(remove
                    ? chromatogramGraph.ClickMenuItem(null, "Remove Peak")
                    : chromatogramGraph.DragGraphXAxis(startTime.Value, endTime.Value));
                App.SelectedResultsIndex = shownReplicate;
                return;
            }
            App.ModifyDocument(remove ? @"Remove peak" : @"Change peak",
                doc => doc.ChangePeak(groupPath, replicate, filePath, null, startTime, endTime, UserSet.TRUE, null, false),
                docPair => remove
                    ? AuditLogEntry.CreateSimpleEntry(MessageType.removed_peak_from, docPair.OldDocumentType,
                        AuditLogEntry.GetNodeName(docPair.OldDoc, docPair.OldDoc.FindNode(groupPath)), replicate)
                    : AuditLogEntry.CreateSimpleEntry(MessageType.changed_peak_bounds, docPair.OldDocumentType));
        }

        // Shows a replicate's chromatograms, when the import included it, and takes their screenshot
        private void TakeChromatogramScreenshot(string replicate, int number, int width = CHROM_WIDTH,
            int height = CHROM_HEIGHT, (double Min, double Max)? zoomTo = null)
        {
            var chromatogram = ShowChromatogram(replicate, zoomTo);
            if (chromatogram != null)
                TakeScreenshot(chromatogram, number, width, height);
        }

        // The replicates' chromatograms side by side, as the WinForms test docks a graph for each, all zoomed alike
        private void TakeChromatogramsScreenshot(string[] replicates, int number, int width, (double Min, double Max)? zoomTo = null)
        {
            const int height = 384;
            if (replicates.All(ActivateReplicate))
                TakeScreenshot(replicates, replicate => ShowChromatogram(replicate, zoomTo), number, width, height);
        }

        // Shows a replicate's chromatograms, when the import included it, zoomed to a range of retention times
        private IUiWindow ShowChromatogram(string replicate, (double Min, double Max)? zoomTo)
        {
            if (!ActivateReplicate(replicate))
                return null;
            // Skyline shows a graph for each replicate once the document has results; Avalonia's View menu also
            // brings forward the graph of the replicate chosen
            if (UiName != UI_WINFORMS)
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
            string formId = CHROMATOGRAM_GRAPH + ":" + replicate;
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId == formId), message: @"Expecting " + formId);
            var chromatogram = App.GetWindow(formId);
            if (zoomTo.HasValue)
                Completed(chromatogram.ZoomGraphX(zoomTo.Value.Min, zoomTo.Value.Max));
            return chromatogram;
        }

        // The graph a menu item shows, or brings forward
        private IUiWindow ShowGraph(string menuPath, string formIdPrefix)
        {
            Completed(App.ClickMainMenuItem(menuPath));
            var windows = App.OpenWindows.Where(window => window.FormId.StartsWith(formIdPrefix)).ToList();
            Assert.AreEqual(1, windows.Count, @"Expecting one {0} among {1}", formIdPrefix,
                string.Join(@", ", App.OpenWindows.Select(window => window.FormId)));
            return windows[0];
        }

        // Selects the peptide at this index in the document, as the WinForms test's SelectNode
        private void SelectPeptide(int index)
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, index);
        }

        // Shows a replicate, as clicking its chromatogram graph's tab, when the import included it
        private bool ActivateReplicate(string name)
        {
            int index = App.Document.Settings.MeasuredResults.Chromatograms.ToList().FindIndex(chromatograms => chromatograms.Name == name);
            if (index < 0)
                return false;
            App.SelectedResultsIndex = index;
            return true;
        }

        private void OpenFinishedDocument()
        {
            var openDialog = Opened(App.ClickMainMenuItem("File > Open..."), "Dialog:");
            Completed(openDialog.SetValue("File name", GetTestPath(@"Heart Failure\Rat_plasma.sky.zip")));
            Completed(openDialog.DismissWithAcceptButton());
            string extractedPath = GetTestPath(@"Heart Failure\Rat_plasma\Rat_plasma.sky");
            WaitForCondition(() => Equals(extractedPath, App.DocumentFilePath), message: @"Expecting " + extractedPath);
            WaitForDocumentLoaded();
            AssertEx.IsDocumentState(App.Document, null, 48, 125, 125, 721);
            Assert.AreEqual(42, App.Document.Settings.MeasuredResults.Chromatograms.Count);
        }

        private void ReviewAnnotations()
        {
            var documentSettings = Opened(App.ClickMainMenuItem("Settings > Document Settings"), "DocumentSettingsDlg");
            Completed(documentSettings.ClickButton("Annotations"));
            var annotationNames = new[] { SUBJECT_ID, BIO_REPLICATE, CONDITION, MISSING_DATA };
            Assert.AreEqual(TabSeparate(annotationNames), TabSeparate(documentSettings.GetOptions(ANNOTATION_LIST)));
            // The finished document uses every annotation, so each is checked
            Assert.AreEqual(TextUtil.LineSeparate(annotationNames), documentSettings.GetValue(ANNOTATION_LIST));

            // The tutorial's steps that define the annotations: all but the first are removed from the list and defined
            // again as the finished document defines them, so the form, which leaves the document as it is on Cancel,
            // shows each step with the annotations the tutorial's reader has by then
            var annotationDefs = App.Document.Settings.DataSettings.AnnotationDefs;
            TakeAnnotationScreenshot(documentSettings, SUBJECT_ID, 65);
            var editList = Opened(documentSettings.ClickButton("Edit List..."), "EditListDlg");
            foreach (var name in new[] { BIO_REPLICATE, CONDITION, MISSING_DATA })
            {
                Completed(editList.SetValue("ListBox", name));
                Completed(editList.ClickButton("Remove"));
            }
            Completed(editList.DismissWithAcceptButton());
            Assert.AreEqual(SUBJECT_ID, TabSeparate(documentSettings.GetOptions(ANNOTATION_LIST)));
            Completed(documentSettings.CheckItem(ANNOTATION_LIST, SUBJECT_ID, true));
            TakeScreenshot(documentSettings, 66);
            DefineAnnotation(documentSettings, annotationDefs.Single(def => def.Name == BIO_REPLICATE), 68);
            DefineAnnotation(documentSettings, annotationDefs.Single(def => def.Name == CONDITION), 69);
            foreach (var name in new[] { BIO_REPLICATE, CONDITION })
                Completed(documentSettings.CheckItem(ANNOTATION_LIST, name, true));
            TakeScreenshot(documentSettings, 70);
            DefineAnnotation(documentSettings, annotationDefs.Single(def => def.Name == MISSING_DATA), 74);
            Completed(documentSettings.CheckItem(ANNOTATION_LIST, MISSING_DATA, true));
            Assert.AreEqual(TabSeparate(annotationNames), TabSeparate(documentSettings.GetOptions(ANNOTATION_LIST)));
            Assert.AreEqual(TextUtil.LineSeparate(annotationNames), documentSettings.GetValue(ANNOTATION_LIST));
            TakeScreenshot(documentSettings, 75);
            Completed(documentSettings.DismissWithCancelButton());

            var condition = annotationDefs.Single(def => def.Name == CONDITION);
            CollectionAssert.AreEqual(new[] { HEALTHY, DISEASED }, condition.Items.ToArray());
            var missingData = annotationDefs.Single(def => def.Name == MISSING_DATA);
            Assert.AreEqual(AnnotationDef.AnnotationType.true_false, missingData.Type);
            CollectionAssert.AreEqual(new[] { AnnotationDef.AnnotationTarget.peptide }, missingData.AnnotationTargets.ToArray());
        }

        // Defines an annotation as the document defines it, with the Add button of Document Settings
        private void DefineAnnotation(IUiWindow documentSettings, AnnotationDef annotationDef, int number)
        {
            var defineAnnotation = Opened(documentSettings.ClickButton("Add..."), "DefineAnnotationDlg");
            Completed(defineAnnotation.SetValue("Name", annotationDef.Name));
            Completed(defineAnnotation.SetValue("Type", ListPropertyType.GetAnnotationTypeName(annotationDef.Type)));
            if (annotationDef.Type == AnnotationDef.AnnotationType.value_list)
                Completed(defineAnnotation.SetValue("Values", TextUtil.LineSeparate(annotationDef.Items)));
            foreach (var target in annotationDef.AnnotationTargets)
                Completed(defineAnnotation.CheckItem("Applies to", AnnotationDef.AnnotationTargetPluralName(target), true));
            TakeScreenshot(defineAnnotation, number);
            Completed(defineAnnotation.DismissWithAcceptButton());
        }

        // An annotation's definition in Define Annotation, opened from Edit List as the tutorial's Edit button does
        private void TakeAnnotationScreenshot(IUiWindow documentSettings, string annotationName, int number)
        {
            var editList = Opened(documentSettings.ClickButton("Edit List..."), "EditListDlg");
            Completed(editList.SetValue("ListBox", annotationName));
            var defineAnnotation = Opened(editList.ClickButton("Edit..."), "DefineAnnotationDlg");
            TakeScreenshot(defineAnnotation, number);
            Completed(defineAnnotation.DismissWithCancelButton());
            Completed(editList.DismissWithCancelButton());
        }

        private void PasteReplicateAnnotations()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem("Reports", Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates));
            int subjectIdColumn = ColumnIndex(DocumentGrid, SUBJECT_ID);
            Assert.AreEqual(BIO_REPLICATE, Header(DocumentGrid)[subjectIdColumn + 1]);
            Assert.AreEqual(CONDITION, Header(DocumentGrid)[subjectIdColumn + 2]);
            // The finished document already has the annotations the tutorial pastes, so they are cleared first
            App.ModifyDocument(@"Clear replicate annotations", doc =>
            {
                var measuredResults = doc.Settings.MeasuredResults;
                return doc.ChangeMeasuredResults(measuredResults.ChangeChromatograms(measuredResults.Chromatograms
                    .Select(chromatogramSet => chromatogramSet.ChangeAnnotations(Annotations.EMPTY)).ToList()));
            }, docPair => AuditLogEntry.CreateSimpleEntry(MessageType.cleared_document_grid, docPair.OldDocumentType,
                3 * docPair.OldDoc.Settings.MeasuredResults.Chromatograms.Count));
            Assert.IsTrue(Rows(DocumentGrid).All(row => row.Skip(subjectIdColumn).Take(3).All(string.IsNullOrEmpty)));
            TakeScreenshot(DocumentGrid, 71);
            string text = ExcelTestUtil.GetExcelFileText(GetTestPath(@"Heart Failure\raw\Annotations.xlsx"), "Sheet1", 3, true);
            var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual(42, lines.Length);
            Completed(DocumentGrid.SetCurrentCellAddress(null, subjectIdColumn, 0));
            TakeScreenshot(DocumentGrid, 72);
            Completed(DocumentGrid.SetGridText(null, text));
            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            var rows = Rows(DocumentGrid);
            Assert.AreEqual(lines.Length, chromatograms.Count);
            Assert.AreEqual(lines.Length, rows.Length);
            for (int i = 0; i < lines.Length; i++)
            {
                var annotations = chromatograms[i].Annotations;
                Assert.AreEqual(lines[i], TabSeparate(annotations.GetAnnotation(SUBJECT_ID),
                    annotations.GetAnnotation(BIO_REPLICATE), annotations.GetAnnotation(CONDITION)), chromatograms[i].Name);
                Assert.AreEqual(lines[i], TabSeparate(rows[i].Skip(subjectIdColumn).Take(3).ToArray()));
            }
            TakeScreenshot(DocumentGrid, 73);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        private void AddTruncatedPrecursorsReport()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem("Reports", Resources.SkylineViewContext_GetDocumentGridRowSources_Precursors));
            var viewEditor = Opened(DocumentGrid.ClickMenuItem("Reports", "Customize Report..."), "ViewEditor");
            Completed(viewEditor.SetValue("Report Name", TRUNCATED_PRECURSORS));
            var columns = viewEditor.GetOptions("ListBox");
            Completed(viewEditor.SetValue("ListBox", TextUtil.LineSeparate(columns.Skip(2))));
            Completed(viewEditor.ClickButton("Remove"));
            Completed(viewEditor.CheckItem("TreeView", ColumnCaptions.Replicates, true));
            string countTruncatedPath = TreePath(ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors,
                ColumnCaptions.PrecursorResults, ColumnCaptions.CountTruncated);
            Completed(viewEditor.CheckItem("TreeView", countTruncatedPath, true));
            Assert.AreEqual(TabSeparate(ColumnCaptions.Precursor, ColumnCaptions.Replicate, ColumnCaptions.CountTruncated, ColumnCaptions.Peptide),
                TabSeparate(viewEditor.GetOptions("ListBox")));
            TakeScreenshot(viewEditor, 17);
            Completed(viewEditor.ClickButton("Filter"));
            Completed(viewEditor.SetValue("TreeView", countTruncatedPath));
            Completed(viewEditor.ClickButton("Add >>"));
            Completed(viewEditor.SetCurrentCellAddress(null, 1, 0));
            Completed(viewEditor.SetGridText(null, FilterOperations.OP_IS_GREATER_THAN.DisplayName));
            Completed(viewEditor.SetCurrentCellAddress(null, 2, 0));
            Completed(viewEditor.SetGridText(null, 0.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(viewEditor, 18);
            Completed(viewEditor.DismissWithAcceptButton());
            Assert.IsTrue(DocumentGrid.FormId.EndsWith(": " + TRUNCATED_PRECURSORS), DocumentGrid.FormId);
            int expectedRowCount = IsAutoScreenshotMode ? FIRST_TRUNCATED_ROW_COUNT : QUICK_TRUNCATED_ROW_COUNT;
            Assert.AreEqual(expectedRowCount, Rows(DocumentGrid).Length);
            Completed(DocumentGrid.ClickMenuItem(ColumnCaptions.CountTruncated, "Sort Descending"));
            TakeScreenshot(DocumentGrid, 19);
            AssertSortedByCountTruncated(expectedRowCount);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        // Every row of the Document Grid has a truncated peak, the rows with the most first
        private void AssertSortedByCountTruncated(int expectedRowCount)
        {
            int countTruncatedColumn = ColumnIndex(DocumentGrid, ColumnCaptions.CountTruncated);
            var counts = Rows(DocumentGrid).Select(row => int.Parse(row[countTruncatedColumn], CultureInfo.CurrentCulture)).ToList();
            Assert.AreEqual(expectedRowCount, counts.Count);
            Assert.IsTrue(counts.All(count => count > 0));
            CollectionAssert.AreEqual(counts.OrderByDescending(count => count).ToList(), counts);
        }

        private void MarkMissingData()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem("Reports", TRUNCATED_PRECURSORS));
            Assert.IsTrue(DocumentGrid.FormId.EndsWith(": " + TRUNCATED_PRECURSORS), DocumentGrid.FormId);
            var viewEditor = Opened(DocumentGrid.ClickMenuItem("Reports", "Edit Report..."), "ViewEditor");
            Completed(viewEditor.CheckItem("TreeView", TreePath(ColumnCaptions.Proteins, ColumnCaptions.Peptides, MISSING_DATA), true));
            TakeScreenshot(viewEditor, 76);
            Completed(viewEditor.DismissWithAcceptButton());
            Completed(DocumentGrid.ClickMenuItem(ColumnCaptions.CountTruncated, "Sort Descending"));
            AssertSortedByCountTruncated(TRUNCATED_ROW_COUNT);
            int missingDataColumn = ColumnIndex(DocumentGrid, MISSING_DATA);
            int rowCount = Rows(DocumentGrid).Length;
            // The finished document marks every peptide with a truncated peak as missing data, which the tutorial's
            // reader has yet to do, so the marks are cleared first. The peptides marked for a missing peak keep theirs.
            Assert.AreEqual(MISSING_DATA_PEPTIDE_COUNT, MissingDataPeptideCount());
            Completed(DocumentGrid.SetCurrentCellAddress(null, missingDataColumn, 0));
            Completed(DocumentGrid.SetGridText(null, TextUtil.LineSeparate(Enumerable.Repeat(@"FALSE", rowCount))));
            int unmarkedCount = MissingDataPeptideCount();
            Assert.IsTrue(unmarkedCount < MISSING_DATA_PEPTIDE_COUNT - 1, @"{0} peptides still marked", unmarkedCount);
            TakeScreenshot(DocumentGrid, 77);
            // The first row's check marks every row of its peptide
            Completed(DocumentGrid.SetCurrentCellAddress(null, missingDataColumn, 0));
            Completed(DocumentGrid.SetGridText(null, @"TRUE"));
            Assert.AreEqual(unmarkedCount + 1, MissingDataPeptideCount());
            TakeScreenshot(DocumentGrid, 78);
            Completed(DocumentGrid.SetCurrentCellAddress(null, missingDataColumn, 0));
            Completed(DocumentGrid.SetGridText(null, TextUtil.LineSeparate(Enumerable.Repeat(@"TRUE", rowCount))));
            Assert.AreEqual(MISSING_DATA_PEPTIDE_COUNT, MissingDataPeptideCount());
            Assert.AreEqual(1, Rows(DocumentGrid).Select(row => row[missingDataColumn]).Distinct().Count());
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        // The first protein's peptides, which the tree marks as annotated with MissingData
        private void ShowMissingDataTargets()
        {
            const string proteinName = "NP_036870";
            int proteinIndex = App.Document.MoleculeGroups.ToList().FindIndex(protein => protein.Name == proteinName);
            Assert.IsTrue(proteinIndex >= 0, @"No protein {0}", proteinName);
            // Scrolled down first, the tree scrolls back up to the protein to show it at the top, as the WinForms
            // test does, expanded to show its first peptide
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.MoleculeGroups, App.Document.MoleculeGroupCount - 1);
            var proteinPath = App.Document.GetPathTo((int)SrmDocument.Level.MoleculeGroups, proteinIndex);
            var protein = (PeptideGroupDocNode)App.Document.FindNode(proteinPath);
            App.SelectedPath = new IdentityPath(proteinPath, protein.Molecules.First().Id);
            App.SelectedPath = proteinPath;
            Assert.IsTrue(protein.Molecules.Take(2).All(peptide => !peptide.Annotations.IsEmpty));
            if (IsTakingScreenshots)
                TakeTopLeftScreenshot(App.GetWindow(TARGETS_FORM), 79, TARGETS_CLIP_WIDTH, TARGETS_CLIP_HEIGHT);
        }

        private void AddMissingPeaksReport()
        {
            var exportReport = Opened(App.ClickMainMenuItem("File > Export > Report..."), "ExportLiveReportDlg");
            var manageReports = Opened(exportReport.ClickButton("Edit list..."), "ManageViewsForm");
            Completed(manageReports.SetValue("ListBox", TRUNCATED_PRECURSORS));
            Completed(manageReports.ClickButton("Copy..."));
            var viewEditor = Opened(manageReports.ClickMenuItem("Copy...", "Open Report Editor..."), "ViewEditor");
            Completed(viewEditor.SetValue("Report Name", MISSING_PEAKS));
            Completed(viewEditor.SetValue("ListBox", TextUtil.LineSeparate(ColumnCaptions.Precursor, ColumnCaptions.CountTruncated)));
            Completed(viewEditor.ClickButton("Remove"));
            Assert.AreEqual(TabSeparate(ColumnCaptions.Replicate, ColumnCaptions.Peptide, MISSING_DATA), TabSeparate(viewEditor.GetOptions("ListBox")));
            Completed(viewEditor.SetValue("Pivot Replicate Name", true.ToString()));
            TakeScreenshot(viewEditor, 80);
            Completed(viewEditor.ClickButton("Filter"));
            var filter = Rows(viewEditor).Single();
            Assert.AreEqual(ColumnCaptions.CountTruncated, filter[0]);
            Assert.AreEqual(FilterOperations.OP_IS_GREATER_THAN.DisplayName, filter[1]);
            Completed(viewEditor.SetCurrentCellAddress(null, 0, 0));
            Completed(viewEditor.ClickButton("Delete"));
            Assert.AreEqual(0, Rows(viewEditor).Length);
            Completed(viewEditor.SetValue("TreeView", TreePath(ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors,
                ColumnCaptions.PrecursorResults, ColumnCaptions.TotalArea)));
            Completed(viewEditor.ClickButton("Add >>"));
            Completed(viewEditor.SetCurrentCellAddress(null, 1, 0));
            Completed(viewEditor.SetGridText(null, FilterOperations.OP_IS_BLANK.DisplayName));
            TakeScreenshot(viewEditor, 81);
            Completed(viewEditor.DismissWithAcceptButton());
            CollectionAssert.Contains(manageReports.GetOptions("ListBox"), MISSING_PEAKS);
            Completed(manageReports.DismissWithAcceptButton());
            Completed(exportReport.DismissWithCancelButton());
        }

        private void ReviewMissingPeaks()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem("Reports", MISSING_PEAKS));
            Assert.IsTrue(DocumentGrid.FormId.EndsWith(": " + MISSING_PEAKS), DocumentGrid.FormId);
            var header = Header(DocumentGrid);
            Assert.AreEqual(ColumnCaptions.Peptide, header[0]);
            Assert.AreEqual(MISSING_DATA, header[1]);
            // A column per replicate with a peak missing
            Assert.AreEqual(TextUtil.SpaceSeparate("D_102_REP1", ColumnCaptions.Replicate), header[2]);
            int rowCount = Rows(DocumentGrid).Length;
            Assert.AreEqual(10, rowCount);
            TakeScreenshot(DocumentGrid, 82);

            // Unmarking and marking again the last two peptides, as the tutorial does to look at them
            string lastTwo = TextUtil.LineSeparate(@"FALSE", @"FALSE");
            Completed(DocumentGrid.SetCurrentCellAddress(null, 1, rowCount - 2));
            Completed(DocumentGrid.SetGridText(null, lastTwo));
            Assert.AreEqual(MISSING_DATA_PEPTIDE_COUNT - 2, MissingDataPeptideCount());
            Completed(DocumentGrid.SetCurrentCellAddress(null, 1, rowCount - 2));
            Completed(DocumentGrid.SetGridText(null, TextUtil.LineSeparate(@"TRUE", @"TRUE")));
            Assert.AreEqual(MISSING_DATA_PEPTIDE_COUNT, MissingDataPeptideCount());
            Assert.AreEqual(rowCount, Rows(DocumentGrid).Length);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        private void ShowPeakAreasByCondition()
        {
            FindTarget("DVFSQQADLSR");
            AssertPeptideSelected("DVFSQQADLSR");
            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(peakAreas.ClickMenuItem(null, "Transitions > Total"));
            Completed(peakAreas.ClickMenuItem(null, "Normalized To > " + NormalizeOption.GLOBAL_STANDARDS.Caption));
            Completed(peakAreas.ClickMenuItem(null, "Group By > " + SUBJECT_ID));
            Completed(peakAreas.ClickMenuItem(null, "CV Values"));
            Assert.AreEqual(TransitionDisplay.Total.ToPersistedString(), Settings.Default.ShowTransitionGraphs);
            Assert.AreEqual(NormalizeOption.GLOBAL_STANDARDS, Settings.Default.AreaNormalizeOption);
            Assert.AreEqual(AnnotationDef.GetColumnName(SUBJECT_ID), Settings.Default.GroupByReplicateAnnotation);
            Assert.IsTrue(Settings.Default.ShowPeptideCV);
            TakeScreenshot(peakAreas, 83, AREA_WIDTH, AREA_HEIGHT);
            Completed(peakAreas.ClickMenuItem(null, "Group By > " + CONDITION));
            Completed(peakAreas.ClickMenuItem(null, "CV Values"));
            Assert.AreEqual(AnnotationDef.GetColumnName(CONDITION), Settings.Default.GroupByReplicateAnnotation);
            Assert.IsFalse(Settings.Default.ShowPeptideCV);
            int number = 84;
            foreach (var peptide in new[] { "IAELFSDLEER", "FSISTDYSLK", "EVLPELGIK", "SVVDIGLIK" })
                TakeConditionScreenshot(peptide, number++, CONDITION_WIDTH);
            // WinForms widens the graph for the longer peptides that follow
            foreach (var peptide in new[] { "LQTEGDGIYTLNSEK", "CSSLLWAGAAWLR", "NLGVVVAPHALR" })
                TakeConditionScreenshot(peptide, number++, WIDE_CONDITION_WIDTH);
            peakAreas = ShowPeakAreaReplicateComparison();
            Completed(peakAreas.DismissWithCancelButton());
        }

        private void TakeConditionScreenshot(string peptide, int number, int width)
        {
            FindTarget(peptide);
            AssertPeptideSelected(peptide);
            TakeScreenshot(ShowPeakAreaReplicateComparison(), number, width, AREA_HEIGHT - 3);
        }

        private void CompareGroups()
        {
            var editGroupComparison = Opened(App.ClickMainMenuItem("View > Live Reports > Group Comparisons > Add..."), "EditGroupComparisonDlg");
            Completed(editGroupComparison.SetValue("Control group annotation", CONDITION));
            Completed(editGroupComparison.SetValue("Control group value", HEALTHY));
            Completed(editGroupComparison.SetValue("Value to compare against", DISEASED));
            Completed(editGroupComparison.SetValue(IDENTITY_ANNOTATION, SUBJECT_ID));
            Completed(editGroupComparison.SetValue("Normalization method", NormalizeOption.GLOBAL_STANDARDS.ToString()));
            Completed(editGroupComparison.SetValue("Confidence level", 99.ToString(CultureInfo.CurrentCulture)));
            Completed(editGroupComparison.ClickButton("Protein"));
            Completed(editGroupComparison.SetValue("Name", COMPARISON_NAME));
            TakeScreenshot(editGroupComparison, 91);
            Completed(editGroupComparison.DismissWithAcceptButton());
            var groupComparisonDef = App.Document.Settings.DataSettings.GroupComparisonDefs.Single();
            Assert.AreEqual(COMPARISON_NAME, groupComparisonDef.Name);
            Assert.AreEqual(CONDITION, groupComparisonDef.ControlAnnotation);
            Assert.AreEqual(HEALTHY, groupComparisonDef.ControlValue);
            Assert.AreEqual(DISEASED, groupComparisonDef.CaseValue);
            Assert.AreEqual(SUBJECT_ID, groupComparisonDef.IdentityAnnotation);
            Assert.AreEqual(NormalizeOption.GLOBAL_STANDARDS, groupComparisonDef.NormalizationMethod);
            Assert.AreEqual(0.99, groupComparisonDef.ConfidenceLevel, 1e-9);
            Assert.IsTrue(groupComparisonDef.PerProtein);

            // The document's group comparison, checked in Document Settings
            var documentSettings = Opened(App.ClickMainMenuItem("Settings > Document Settings"), "DocumentSettingsDlg");
            Completed(documentSettings.ClickButton("Group Comparisons"));
            Assert.AreEqual(COMPARISON_NAME, documentSettings.GetValue(GROUP_COMPARISON_LIST));
            TakeScreenshot(documentSettings, 92);
            Completed(documentSettings.DismissWithCancelButton());

            Completed(App.ClickMainMenuItem("View > Live Reports > Group Comparisons > " + COMPARISON_NAME));
            var grid = FindWindow("FoldChangeGrid");
            Assert.AreEqual(48, Rows(grid).Length);
            TakeScreenshot(grid, 93);
            Completed(grid.ClickButton("Bar Graph"));
            TakeScreenshot(FindWindow("FoldChangeBarGraph"), 94);
            Completed(grid.ClickMenuItem(ColumnCaptions.FoldChangeResult, "Sort Ascending"));
            Assert.AreEqual(48, Rows(grid).Length);
            FilterAdjustedPValue(grid, FilterOperations.OP_IS_LESS_THAN);
            Assert.AreEqual(11, Rows(grid).Length);
            TakeScreenshot(FindWindow("FoldChangeBarGraph"), 95);
        }

        private void ChangeComparisonSettings()
        {
            var grid = FindWindow("FoldChangeGrid");
            var settings = Shown(() => grid.ClickButton("Settings"), "EditGroupComparisonDlg");
            Completed(settings.SetValue(IDENTITY_ANNOTATION, string.Empty));
            Assert.IsTrue(string.IsNullOrEmpty(App.Document.Settings.DataSettings.GroupComparisonDefs.Single().IdentityAnnotation));
            Assert.AreEqual(37, Rows(grid).Length);
            Completed(settings.SetValue(IDENTITY_ANNOTATION, SUBJECT_ID));
            Assert.AreEqual(11, Rows(grid).Length);
            App.SaveDocument(Path.Combine(Path.GetDirectoryName(App.DocumentFilePath) ?? string.Empty, "Rat_plasma_diff.sky"));
            Completed(settings.ClickButton("Peptide"));
            Assert.IsFalse(App.Document.Settings.DataSettings.GroupComparisonDefs.Single().PerProtein);
            FilterAdjustedPValue(grid, FilterOperations.OP_IS_GREATER_THAN);
            Assert.AreEqual(92, Rows(grid).Length);
            TakeScreenshot(FindWindow("FoldChangeBarGraph"), 96);
            Completed(settings.DismissWithCancelButton());
            Assert.IsFalse(App.OpenWindows.Any(window => window.FormId.StartsWith("EditGroupComparisonDlg:")));
        }

        private void DeletePeptides()
        {
            // The bar graph may cover the grid, as Avalonia shows both as tabs of one pane
            Completed(App.ClickMainMenuItem("View > Live Reports > Group Comparisons > " + COMPARISON_NAME));
            var grid = FindWindow("FoldChangeGrid");
            int peptideColumn = ColumnIndex(grid, ColumnCaptions.Peptide);
            var rows = Rows(grid);
            int keep = rows.ToList().FindIndex(row => row[peptideColumn] == KEPT_PEPTIDE);
            Assert.AreNotEqual(-1, keep);
            int peptidesBefore = App.Document.MoleculeCount;
            // The row clicked first is a few before the one left out, so the grid scrolls to show both
            int first = keep > 0 ? Math.Max(keep - 4, 0) : 1;
            Completed(grid.SelectGridRows(null, Enumerable.Range(0, rows.Length).Where(i => i != keep).OrderBy(i => i != first).ToArray()));
            TakeScreenshot(grid, 97);
            // Each user interface has its own kind of alert, so any window the click opens is the confirmation
            var confirm = Opened(grid.ClickButton("Delete"), string.Empty);
            TakeScreenshot(confirm, 98);
            Completed(confirm.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.MoleculeCount != peptidesBefore, message: @"Expecting the peptides to be deleted");
            Assert.AreEqual(peptidesBefore - rows.Length + 1, App.Document.MoleculeCount);
            Assert.IsTrue(App.Document.Molecules.Any(molecule => molecule.Target.Sequence == KEPT_PEPTIDE));
            Assert.AreEqual(1, Rows(grid).Length);
            Completed(FindWindow("FoldChangeBarGraph").DismissWithCancelButton());
            Completed(grid.DismissWithCancelButton());
        }

        private void FilterAdjustedPValue(IUiWindow grid, IFilterOperation filterOperation)
        {
            var quickFilter = Opened(grid.ClickMenuItem(ColumnCaptions.AdjustedPValue, "Filter..."), "QuickFilterForm");
            Completed(quickFilter.SetValue("Filter type", filterOperation.DisplayName));
            Completed(quickFilter.SetValue("TextBox[0]", 0.01.ToString(CultureInfo.CurrentCulture)));
            Completed(quickFilter.DismissWithAcceptButton());
        }

        private int MissingDataPeptideCount()
        {
            return App.Document.Molecules.Count(molecule => molecule.Annotations.GetAnnotation(MISSING_DATA) != null);
        }

        private static int ColumnIndex(IUiWindow window, string caption)
        {
            var header = Header(window);
            int column = Array.IndexOf(header, caption);
            Assert.AreNotEqual(-1, column, @"No column {0} among {1}", caption, TabSeparate(header));
            return column;
        }
    }
}

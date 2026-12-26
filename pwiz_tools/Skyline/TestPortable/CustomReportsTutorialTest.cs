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
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.DataBinding;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Custom Reports tutorial, as TestTutorial's CustomReportsTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone, so it runs against every user interface. Steps that only take
    /// screenshots are left out. The method is not named TestCustomReportsTutorial because TestRunner
    /// requires test names to be unique.
    /// </summary>
    [TestClass]
    public class CustomReportsTutorialTest : AbstractTutorialAppTest
    {
        private const string OVERVIEW = "Overview";
        private const string STUDY_7 = "Study 7";
        private const string SUMMARY_STATISTICS = "Summary Statistics";
        private const string NEW_RESULTS_GRID_VIEW = "NewResultsGridView";
        private const string TAILING = "Tailing";
        private const string LOW_SIGNAL = "Low signal";
        // The sizes of the WinForms screenshots of the report editor and the report preview
        private const int VIEW_EDITOR_WIDTH = 624, VIEW_EDITOR_HEIGHT = 449, VIEW_EDITOR_TALL = 593, VIEW_EDITOR_TALLER = 620;
        private const int PREVIEW_WIDTH = 774, PREVIEW_HEIGHT = 413;
        private const int GRID_WIDTH = 734, GRID_HEIGHT = 332, AREA_WIDTH = 584, AREA_HEIGHT = 432;
        private const int LAYOUT_WIDTH = 1100, LAYOUT_HEIGHT = 700;
        private const int RESULTS_GRID_WIDTH = 524, RESULTS_GRID_HEIGHT = 164, MAIN_WIDTH = 736, MAIN_HEIGHT = 546;

        [TestMethod]
        public void TestCustomReportsTutorialPortable()
        {
            TutorialName = "CustomReports";
            TestFilesZipPaths = new[] { "https://skyline.ms/tutorials/CustomReports.zip" };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath)
        {
            return TestFilesDirs[0].GetTestPath(Path.Combine("CustomReports", relativePath));
        }

        private string OverviewSkyrPath => GetTestPath("Overview.skyr");

        protected override void DoTest()
        {
            App.OpenDocument(GetTestPath("Study7_example.sky"));
            WaitForDocumentLoaded();
            ShowDataOverview();
            CreateSimpleReport();
            ExportReportData();
            ShareReport();
            RemoveReport();
            ImportReport();
            ModifyReport();
            ImportSummaryStatistics();
            FilterSummaryStatistics();
            ShowPeakAreas();
            AddReplicateNote();
            CustomizeResultsGrid();
            DefineTailingAnnotation();
            AddTailingColumn();
        }

        private void ShowDataOverview()
        {
            FindTarget("HGFLPR");
            AssertPeptideSelected("HGFLPR");
            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(peakAreas.DismissWithCancelButton());
            Assert.IsFalse(App.OpenWindows.Any(window => window.FormId == peakAreas.FormId));
        }

        private void CreateSimpleReport()
        {
            var exportReport = OpenExportReport();
            TakeScreenshot(exportReport, 1);
            var manageReports = Opened(exportReport.ClickButton("Edit list..."), "ManageViewsForm");
            var viewEditor = Opened(manageReports.ClickButton("Add..."), "ViewEditor");
            Completed(viewEditor.SetValue("Report Name", OVERVIEW));
            TakeScreenshot(viewEditor, 2, VIEW_EDITOR_WIDTH, VIEW_EDITOR_HEIGHT);
            CheckColumn(viewEditor, ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.PeptideSequence);
            TakeScreenshot(viewEditor, 3, VIEW_EDITOR_WIDTH, VIEW_EDITOR_TALL);
            CheckColumn(viewEditor, ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.IsotopeLabelType);
            CheckColumn(viewEditor, ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors,
                ColumnCaptions.PrecursorResults, ColumnCaptions.BestRetentionTime);
            CheckColumn(viewEditor, ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors,
                ColumnCaptions.PrecursorResults, ColumnCaptions.TotalArea);
            Assert.AreEqual(4, viewEditor.GetOptions("ListBox").Length);
            Completed(viewEditor.SetValue("Pivot Replicate Name", true.ToString()));
            TakeScreenshot(viewEditor, 4, VIEW_EDITOR_WIDTH, VIEW_EDITOR_TALL);

            var preview = Opened(viewEditor.ClickButton("Preview..."), "DocumentGridForm");
            AssertRowsAndColumns(preview, 20, 58);
            TakeScreenshot(preview, 5, PREVIEW_WIDTH, PREVIEW_HEIGHT);
            Completed(preview.DismissWithCancelButton());

            Completed(viewEditor.DismissWithAcceptButton());
            CollectionAssert.Contains(manageReports.GetOptions("ListBox"), OVERVIEW);
            TakeScreenshot(manageReports, 6);
            Completed(manageReports.DismissWithAcceptButton());
            TakeScreenshot(exportReport, 7);
            Completed(exportReport.DismissWithCancelButton());
        }

        private void ExportReportData()
        {
            var exportReport = OpenExportReport();
            Completed(exportReport.SetValue("Report", MainReport(OVERVIEW)));
            var saveDialog = Opened(exportReport.ClickButton("Export"), "Dialog:");
            string csvPath = GetTestPath("Overview_Study7_example.csv");
            Completed(saveDialog.SetValue("File name", csvPath));
            Completed(saveDialog.DismissWithAcceptButton());
            // Export Report closes once it has written the file
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId.StartsWith("ExportLiveReportDlg:")),
                message: @"Expecting Export Report to close");
            var lines = File.ReadAllLines(csvPath);
            Assert.AreEqual(21, lines.Length);
            Assert.AreEqual(58, lines[0].Split(TextUtil.SEPARATOR_CSV).Length);
        }

        private void ShareReport()
        {
            var exportReport = OpenExportReport();
            var manageReports = Opened(exportReport.ClickButton("Edit list..."), "ManageViewsForm");
            TakeScreenshot(manageReports, 8);
            Completed(manageReports.SetValue("ListBox", OVERVIEW));
            var saveDialog = Opened(manageReports.ClickButton("Share..."), "Dialog:");
            Completed(saveDialog.SetValue("File name", OverviewSkyrPath));
            Completed(saveDialog.DismissWithAcceptButton());
            StringAssert.Contains(File.ReadAllText(OverviewSkyrPath), OVERVIEW);
            Completed(manageReports.DismissWithAcceptButton());
            Completed(exportReport.DismissWithCancelButton());
        }

        private void RemoveReport()
        {
            var exportReport = OpenExportReport();
            var manageReports = Opened(exportReport.ClickButton("Edit list..."), "ManageViewsForm");
            Completed(manageReports.SetValue("ListBox", OVERVIEW));
            TakeScreenshot(manageReports, 9);
            // Each user interface has its own kind of alert, so any window the click opens is the confirmation
            var confirm = Opened(manageReports.ClickButton("Remove..."), string.Empty);
            Completed(confirm.DismissWithAcceptButton());
            CollectionAssert.DoesNotContain(manageReports.GetOptions("ListBox"), OVERVIEW);
            Completed(manageReports.DismissWithAcceptButton());
            TakeScreenshot(exportReport, 10);
            Completed(exportReport.DismissWithCancelButton());
        }

        private void ImportReport()
        {
            var exportReport = OpenExportReport();
            var manageReports = Opened(exportReport.ClickButton("Edit list..."), "ManageViewsForm");
            var openDialog = Opened(manageReports.ClickButton("Import..."), "Dialog:");
            Completed(openDialog.SetValue("File name", OverviewSkyrPath));
            Completed(openDialog.DismissWithAcceptButton());
            CollectionAssert.Contains(manageReports.GetOptions("ListBox"), OVERVIEW);
            Completed(manageReports.DismissWithAcceptButton());
            Completed(exportReport.SetValue("Report", MainReport(OVERVIEW)));
            var preview = Shown(() => exportReport.ClickButton("Preview..."), "DocumentGridForm");
            AssertRowsAndColumns(preview, 20, 58);
            Completed(preview.DismissWithCancelButton());
            Completed(exportReport.DismissWithCancelButton());
        }

        private void ModifyReport()
        {
            var exportReport = OpenExportReport();
            var manageReports = Opened(exportReport.ClickButton("Edit list..."), "ManageViewsForm");
            Completed(manageReports.SetValue("ListBox", OVERVIEW));
            Completed(manageReports.ClickButton("Copy..."));
            var viewEditor = Opened(manageReports.ClickMenuItem("Copy...", "Open Report Editor..."), "ViewEditor");
            Assert.AreEqual(4, viewEditor.GetOptions("ListBox").Length);
            TakeScreenshot(viewEditor, 11, VIEW_EDITOR_WIDTH, VIEW_EDITOR_HEIGHT);
            Completed(viewEditor.SetValue("Report Name", STUDY_7));
            var columns = new[]
            {
                new[] { ColumnCaptions.Replicates, ColumnCaptions.Files, ColumnCaptions.FileName },
                new[] { ColumnCaptions.Replicates, ColumnCaptions.Files, ColumnCaptions.SampleName },
                new[] { ColumnCaptions.Replicates, ColumnCaptions.ReplicateName },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.ProteinName },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.AverageMeasuredRetentionTime },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.PeptideResults, ColumnCaptions.PeptideRetentionTime },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.PeptideResults, ColumnCaptions.RatioToStandard },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.PrecursorCharge },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.PrecursorMz },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.Transitions, ColumnCaptions.ProductCharge },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.Transitions, ColumnCaptions.ProductMz },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.Transitions, ColumnCaptions.FragmentIon },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.PrecursorResults, ColumnCaptions.MaxFwhm },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.PrecursorResults, ColumnCaptions.MinStartTime },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.PrecursorResults, ColumnCaptions.MaxEndTime },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.Transitions, ColumnCaptions.TransitionResults, ColumnCaptions.RetentionTime },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.Transitions, ColumnCaptions.TransitionResults, ColumnCaptions.Fwhm },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.Transitions, ColumnCaptions.TransitionResults, ColumnCaptions.StartTime },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.Transitions, ColumnCaptions.TransitionResults, ColumnCaptions.EndTime },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.Transitions, ColumnCaptions.TransitionResults, ColumnCaptions.Area },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.Transitions, ColumnCaptions.TransitionResults, ColumnCaptions.Height },
                new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.Transitions, ColumnCaptions.TransitionResults, ColumnCaptions.UserSetPeak },
            };
            foreach (var column in columns)
                CheckColumn(viewEditor, column);
            Assert.AreEqual(4 + columns.Length, viewEditor.GetOptions("ListBox").Length);
            Completed(viewEditor.SetValue("Pivot Replicate Name", false.ToString()));
            TakeScreenshot(viewEditor, 12, VIEW_EDITOR_WIDTH, VIEW_EDITOR_TALLER);

            var preview = Opened(viewEditor.ClickButton("Preview..."), "DocumentGridForm");
            int columnCount = Header(preview).Length;
            int rowCount = Rows(preview).Length;
            Completed(preview.DismissWithCancelButton());

            Completed(viewEditor.SetValue("Pivot Isotope Label", true.ToString()));
            preview = Opened(viewEditor.ClickButton("Preview..."), "DocumentGridForm");
            var header = Header(preview);
            Assert.IsTrue(header.Length > columnCount, @"{0} columns pivoted on isotope label, {1} before", header.Length, columnCount);
            Assert.AreEqual(rowCount / 2, Rows(preview).Length);
            int lightHeightColumn = Array.IndexOf(header, TextUtil.SpaceSeparate(IsotopeLabelType.light.Name, ColumnCaptions.Height));
            Assert.AreNotEqual(-1, lightHeightColumn, TabSeparate(header));
            // Scrolled right to where the light columns end and the heavy ones start
            if (IsTakingScreenshots)
                Completed(preview.SetCurrentCellAddress(null, Math.Min(lightHeightColumn + 4, header.Length - 1), 0));
            TakeScreenshot(preview, 13, PREVIEW_WIDTH, PREVIEW_HEIGHT);
            Completed(preview.DismissWithCancelButton());

            Completed(viewEditor.SetValue("ListBox", ColumnCaptions.IsotopeLabelType));
            Completed(viewEditor.ClickButton("Remove"));
            CollectionAssert.DoesNotContain(viewEditor.GetOptions("ListBox"), ColumnCaptions.IsotopeLabelType);
            Completed(viewEditor.DismissWithAcceptButton());
            CollectionAssert.Contains(manageReports.GetOptions("ListBox"), STUDY_7);
            Completed(manageReports.DismissWithAcceptButton());
            TakeScreenshot(exportReport, 14);
            Completed(exportReport.DismissWithCancelButton());
        }

        private void ImportSummaryStatistics()
        {
            App.OpenDocument(GetTestPath("study9pilot.sky"));
            WaitForDocumentLoaded();
            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            var manageReports = Opened(DocumentGrid.ClickMenuItem("Reports", "Manage Reports..."), "ManageViewsForm");
            var openDialog = Opened(manageReports.ClickButton("Import..."), "Dialog:");
            Completed(openDialog.SetValue("File name", GetTestPath("Summary_stats.skyr")));
            Completed(openDialog.DismissWithAcceptButton());
            CollectionAssert.Contains(manageReports.GetOptions("ListBox"), SUMMARY_STATISTICS);
            TakeScreenshot(manageReports, 15);
            Completed(manageReports.DismissWithAcceptButton());
            TakeMenuScreenshot(DocumentGrid, "Reports", SUMMARY_STATISTICS, 16, GRID_WIDTH, GRID_HEIGHT);
            Completed(DocumentGrid.ClickMenuItem("Reports", SUMMARY_STATISTICS));
            Assert.IsTrue(DocumentGrid.FormId.EndsWith(": " + SUMMARY_STATISTICS), DocumentGrid.FormId);
            TakeScreenshot(DocumentGrid, 17, GRID_WIDTH, GRID_HEIGHT);
        }

        private void FilterSummaryStatistics()
        {
            int rowCount = Rows(DocumentGrid).Length;
            var viewEditor = Opened(DocumentGrid.ClickMenuItem("Reports", "Edit Report..."), "ViewEditor");
            Assert.AreEqual(11, viewEditor.GetOptions("ListBox").Length);
            CollectionAssert.Contains(viewEditor.GetOptions("ListBox"), ColumnCaptions.CvTotalArea);
            Completed(viewEditor.SetValue("ListBox", ColumnCaptions.CvTotalArea));
            TakeScreenshot(viewEditor, 18, VIEW_EDITOR_WIDTH, VIEW_EDITOR_HEIGHT);
            string cvTotalAreaPath = TreePath(ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors,
                ColumnCaptions.PrecursorResultsSummary, ColumnCaptions.TotalArea, ColumnCaptions.CvTotalArea);
            Completed(viewEditor.ClickButton("Filter"));
            Completed(viewEditor.SetValue("TreeView", cvTotalAreaPath));
            Completed(viewEditor.ClickButton("Add >>"));
            Completed(viewEditor.SetCurrentCellAddress(null, 1, 0));
            Completed(viewEditor.SetGridText(null, FilterOperations.OP_IS_GREATER_THAN.DisplayName));
            Completed(viewEditor.SetCurrentCellAddress(null, 2, 0));
            Completed(viewEditor.SetGridText(null, 0.2.ToString(CultureInfo.CurrentCulture)));
            var filter = Rows(viewEditor)[0];
            Assert.AreEqual(FilterOperations.OP_IS_GREATER_THAN.DisplayName, filter[1]);
            Assert.AreEqual(0.2.ToString(CultureInfo.CurrentCulture), filter[2]);
            TakeScreenshot(viewEditor, 19, VIEW_EDITOR_WIDTH, VIEW_EDITOR_HEIGHT);
            Completed(viewEditor.DismissWithAcceptButton());
            int filteredCount = Rows(DocumentGrid).Length;
            TakeScreenshot(DocumentGrid, 20, GRID_WIDTH, GRID_HEIGHT);
            Assert.IsTrue(0 < filteredCount && filteredCount < rowCount, @"{0} rows of {1} have a CV over 0.2", filteredCount, rowCount);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        private void ShowPeakAreas()
        {
            FindTarget("INDISHTQSVSAK");
            AssertPeptideSelected("INDISHTQSVSAK");
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 21, AREA_WIDTH, AREA_HEIGHT);
        }

        private void AddReplicateNote()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Results Grid"));
            var peptidePath = App.SelectedPath;
            var peptide = (PeptideDocNode)App.Document.FindNode(peptidePath);
            var precursorPath = new IdentityPath(peptidePath, peptide.TransitionGroups.First().TransitionGroup);
            App.SelectedPath = precursorPath;
            var resultsGrid = FindWindow("LiveResultsGrid");
            int noteColumn = Array.IndexOf(Header(resultsGrid), ColumnCaptions.PrecursorReplicateNote);
            if (IsTakingScreenshots)
            {
                var mainWindow = App.OpenWindows.First(window => window.FormId.StartsWith("SkylineWindow"));
                TakeScreenshot(mainWindow, 22, LAYOUT_WIDTH, LAYOUT_HEIGHT);
                Completed(resultsGrid.DockAtEdge("Bottom"));
                Completed(FindWindow("GraphSummary").DockAtEdge("Right"));
                Header(resultsGrid);
                TakeScreenshot(mainWindow, 23, LAYOUT_WIDTH, LAYOUT_HEIGHT);
                TakeCoverScreenshot();
            }
            Assert.AreNotEqual(-1, noteColumn, TabSeparate(Header(resultsGrid)));
            Completed(resultsGrid.SetCurrentCellAddress(null, noteColumn, 0));
            Completed(resultsGrid.SetGridText(null, LOW_SIGNAL));
            // A click on another row commits the edit
            Completed(resultsGrid.SetCurrentCellAddress(null, noteColumn, 1));
            var precursor = (TransitionGroupDocNode)App.Document.FindNode(precursorPath);
            Assert.AreEqual(LOW_SIGNAL, precursor.Results[0].Single().Annotations.Note);
            Assert.AreEqual(LOW_SIGNAL, Rows(resultsGrid)[0][noteColumn]);
            App.SelectedResultsIndex = 1;
            Assert.AreEqual(1, App.SelectedResultsIndex);
            TakeScreenshot(FindWindow("LiveResultsGrid"), 24, RESULTS_GRID_WIDTH, RESULTS_GRID_HEIGHT);
        }

        private void CustomizeResultsGrid()
        {
            var resultsGrid = FindWindow("LiveResultsGrid");
            var viewEditor = Opened(resultsGrid.ClickMenuItem("Reports", "Customize Report..."), "ViewEditor");
            Completed(viewEditor.SetValue("Report Name", NEW_RESULTS_GRID_VIEW));
            foreach (var caption in new[]
                     {
                         ColumnCaptions.MinStartTime, ColumnCaptions.MaxEndTime, ColumnCaptions.LibraryDotProduct,
                         ColumnCaptions.TotalBackground, ColumnCaptions.TotalAreaRatio
                     })
            {
                CollectionAssert.Contains(viewEditor.GetOptions("ListBox"), caption);
                Completed(viewEditor.SetValue("ListBox", caption));
                Completed(viewEditor.ClickButton("Remove"));
                CollectionAssert.DoesNotContain(viewEditor.GetOptions("ListBox"), caption);
            }
            Completed(viewEditor.DismissWithAcceptButton());
            resultsGrid = FindWindow("LiveResultsGrid");
            CollectionAssert.DoesNotContain(Header(resultsGrid), ColumnCaptions.MinStartTime);
            CollectionAssert.Contains(Header(resultsGrid), ColumnCaptions.PrecursorReplicateNote);
        }

        private void DefineTailingAnnotation()
        {
            var documentSettings = Opened(App.ClickMainMenuItem("Settings > Document Settings"), "DocumentSettingsDlg");
            Completed(documentSettings.ClickButton("Annotations"));
            var editList = Opened(documentSettings.ClickButton("Edit List..."), "EditListDlg");
            var defineAnnotation = Opened(editList.ClickButton("Add..."), "DefineAnnotationDlg");
            Completed(defineAnnotation.SetValue("Name", TAILING));
            Completed(defineAnnotation.SetValue("Type", ListPropertyType.GetAnnotationTypeName(AnnotationDef.AnnotationType.true_false)));
            Completed(defineAnnotation.CheckItem("Applies to",
                AnnotationDef.AnnotationTargetPluralName(AnnotationDef.AnnotationTarget.precursor_result), true));
            TakeScreenshot(defineAnnotation, 25);
            Completed(defineAnnotation.DismissWithAcceptButton());
            Completed(editList.DismissWithAcceptButton());
            Completed(documentSettings.CheckItem("CheckedListBox", TAILING, true));
            TakeScreenshot(documentSettings, 26);
            Completed(documentSettings.DismissWithAcceptButton());

            var tailing = App.Document.Settings.DataSettings.AnnotationDefs.Single(def => def.Name == TAILING);
            Assert.AreEqual(AnnotationDef.AnnotationType.true_false, tailing.Type);
            CollectionAssert.AreEqual(new[] { AnnotationDef.AnnotationTarget.precursor_result }, tailing.AnnotationTargets.ToArray());
        }

        private void AddTailingColumn()
        {
            string precursorText = 564.7746.ToString(CultureInfo.CurrentCulture) + "++";
            FindTarget(precursorText);
            var precursor = App.Document.FindNode(App.SelectedPath) as TransitionGroupDocNode;
            Assert.IsNotNull(precursor, App.SelectedPath.ToString());
            Assert.AreEqual(564.7746, precursor.PrecursorMz.Value, 0.00005);

            var resultsGrid = FindWindow("LiveResultsGrid");
            var viewEditor = Opened(resultsGrid.ClickMenuItem("Reports", "Edit Report..."), "ViewEditor");
            Assert.AreEqual(NEW_RESULTS_GRID_VIEW, viewEditor.GetValue("Report Name"));
            Completed(viewEditor.SetValue("ListBox", viewEditor.GetOptions("ListBox")[2]));
            Completed(viewEditor.CheckItem("TreeView", TAILING, true));
            TakeScreenshot(viewEditor, 27, VIEW_EDITOR_WIDTH, VIEW_EDITOR_HEIGHT);
            Completed(viewEditor.DismissWithAcceptButton());
            CollectionAssert.Contains(Header(FindWindow("LiveResultsGrid")), TAILING);
            if (IsTakingScreenshots)
                TakeScreenshot(App.OpenWindows.First(window => window.FormId.StartsWith("SkylineWindow")), 28, MAIN_WIDTH, MAIN_HEIGHT);
        }

        private IUiWindow OpenExportReport()
        {
            return Opened(App.ClickMainMenuItem("File > Export > Report..."), "ExportLiveReportDlg");
        }

        private void CheckColumn(IUiWindow viewEditor, params string[] captions)
        {
            Completed(viewEditor.CheckItem("TreeView", TreePath(captions), true));
        }

        private static string MainReport(string name)
        {
            return TreePath(PersistedViews.MainGroup.Label, name);
        }

        private static void AssertRowsAndColumns(IUiWindow grid, int expectedRows, int expectedColumns)
        {
            Assert.AreEqual(expectedRows, Rows(grid).Length);
            Assert.AreEqual(expectedColumns, Header(grid).Length);
        }
    }
}

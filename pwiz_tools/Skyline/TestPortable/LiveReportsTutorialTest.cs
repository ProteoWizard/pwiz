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
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Hibernate;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Ui;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineTestUtil;
using SkylineTool;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Live Reports tutorial, as TestTutorial's LiveReportsTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone, so it runs against every user interface. Steps that only take
    /// screenshots are left out. The method is not named TestLiveReportsTutorial because TestRunner
    /// requires test names to be unique.
    /// </summary>
    [TestClass]
    public class LiveReportsTutorialTest : AbstractSkylineAppTest
    {
        private const string GROUP_COMPARISON_NAME = "Peptide Group Comparison";
        private const string PEPTIDE_AREAS = "Peptide Areas";
        private const string REPLICATE_ABUNDANCES = "Replicate Abundances";

        [TestMethod]
        public void TestLiveReportsTutorialPortable()
        {
            TestFilesZipPaths = new[]
            {
                "https://skyline.ms/tutorials/LiveReports.zip",
                @"TestTutorial\LiveReportsViews.zip"
            };

            using (new TestTimeProvider(new DateTime(2025, 1, 1, 10, 10, 0, DateTimeKind.Local)))
            using (new AuditLogList.IgnoreTestChecksScope())
                RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath)
        {
            return TestFilesDirs[0].GetTestPath(relativePath);
        }

        protected override void DoTest()
        {
            App.OpenDocument(GetTestPath("Rat_plasma.sky"));
            WaitForDocumentLoaded();
            EnableAuditLog();
            ShowProteinsAndReplicates();
            DefineAnnotations();
            DefineRules();
            DefineSamplesList();
            PasteSamples();
            LookUpSubjectId();
            CustomizePeptideAreas();
            PivotReplicates();
            AddNormalizedArea();
            FormatTotalArea();
            NavigateFromGrid();
            AddNormalizedAreaFields();
            PivotDocumentWide();
            PivotOnSubjectId();
            NormalizeToGlobalStandards();
            FilterStandardType();
            CompareGroups();
            SaveReportsInDocument();
            ShowAuditLogSummary();
            ShowExportReport();
            CloseWindows();
        }

        private void EnableAuditLog()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Audit Log"));
            var auditLog = FindWindow("AuditLogForm");
            Assert.IsFalse(App.Document.Settings.DataSettings.AuditLogging);
            Completed(auditLog.SetValue("Enable audit logging", true.ToString()));
            Assert.IsTrue(App.Document.Settings.DataSettings.AuditLogging);
            // Its title names the view it shows, which it may have only once there is a log
            Completed(FindWindow("AuditLogForm").DismissWithCancelButton());
        }

        private void ShowProteinsAndReplicates()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem("Reports", Resources.SkylineViewContext_GetDocumentGridRowSources_Proteins));
            Assert.IsTrue(DocumentGrid.FormId.EndsWith(": " + Resources.SkylineViewContext_GetDocumentGridRowSources_Proteins), DocumentGrid.FormId);
            Completed(DocumentGrid.SetCurrentCellAddress(null, 0, 3));
            Assert.AreEqual(App.Document.GetPathTo((int)SrmDocument.Level.MoleculeGroups, 3), App.SelectedPath);
            Completed(DocumentGrid.ClickMenuItem("Reports", Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates));
        }

        private void DefineAnnotations()
        {
            var documentSettings = Opened(App.ClickMainMenuItem("Settings > Document Settings"), "DocumentSettingsDlg");
            Completed(documentSettings.ClickButton("Annotations"));
            var defineAnnotation = Opened(documentSettings.ClickButton("Add..."), "DefineAnnotationDlg");
            Completed(defineAnnotation.SetValue("Name", "Cohort"));
            Completed(defineAnnotation.SetValue("Type", ListPropertyType.GetAnnotationTypeName(AnnotationDef.AnnotationType.value_list)));
            Completed(defineAnnotation.SetValue("Values", TextUtil.LineSeparate("Healthy", "Diseased")));
            Completed(defineAnnotation.CheckItem("Applies to", AnnotationDef.AnnotationTargetPluralName(AnnotationDef.AnnotationTarget.replicate), true));
            Completed(defineAnnotation.DismissWithAcceptButton());
            defineAnnotation = Opened(documentSettings.ClickButton("Add..."), "DefineAnnotationDlg");
            Completed(defineAnnotation.SetValue("Name", "SubjectID"));
            Completed(defineAnnotation.SetValue("Type", ListPropertyType.GetAnnotationTypeName(AnnotationDef.AnnotationType.text)));
            Completed(defineAnnotation.CheckItem("Applies to", AnnotationDef.AnnotationTargetPluralName(AnnotationDef.AnnotationTarget.replicate), true));
            Completed(defineAnnotation.DismissWithAcceptButton());
            Completed(documentSettings.DismissWithAcceptButton());

            var annotationDefs = App.Document.Settings.DataSettings.AnnotationDefs;
            var cohort = annotationDefs.Single(def => def.Name == "Cohort");
            Assert.AreEqual(AnnotationDef.AnnotationType.value_list, cohort.Type);
            CollectionAssert.AreEqual(new[] { "Healthy", "Diseased" }, cohort.Items.ToArray());
            Assert.IsTrue(cohort.AnnotationTargets.Contains(AnnotationDef.AnnotationTarget.replicate));
            var subjectId = annotationDefs.Single(def => def.Name == "SubjectID");
            Assert.AreEqual(AnnotationDef.AnnotationType.text, subjectId.Type);
            Assert.IsTrue(subjectId.AnnotationTargets.Contains(AnnotationDef.AnnotationTarget.replicate));
            CollectionAssert.Contains(Header(DocumentGrid), "Cohort");
        }

        private void DefineRules()
        {
            var documentSettings = Opened(App.ClickMainMenuItem("Settings > Document Settings"), "DocumentSettingsDlg");
            Completed(documentSettings.ClickButton("Result Files"));
            var ruleSetEditor = Opened(documentSettings.ClickButton("Add..."), "MetadataRuleSetEditor");
            AddRule(ruleSetEditor, 0, "D", "Diseased", "Cohort");
            AddRule(ruleSetEditor, 1, "H", "Healthy", "Cohort");
            AddRule(ruleSetEditor, 2, "(.)_(...)", "$1$2", "SubjectID");
            Completed(ruleSetEditor.SetValue("Name", "Cohort and SubjectID"));
            Completed(ruleSetEditor.DismissWithButton("OK"));
            Completed(documentSettings.DismissWithAcceptButton());

            var ruleSet = App.Document.Settings.DataSettings.MetadataRuleSets.Single();
            Assert.AreEqual("Cohort and SubjectID", ruleSet.Name);
            Assert.AreEqual(3, ruleSet.Rules.Count);
            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            Assert.AreNotEqual(0, chromatograms.Count);
            foreach (var chromatogramSet in chromatograms)
            {
                string name = chromatogramSet.Name;
                Assert.AreEqual(name.StartsWith("D") ? "Diseased" : "Healthy", chromatogramSet.Annotations.GetAnnotation("Cohort"), name);
                Assert.AreEqual(name.Substring(0, 1) + name.Substring(2, 3), chromatogramSet.Annotations.GetAnnotation("SubjectID"), name);
            }
        }

        private void AddRule(IUiWindow ruleSetEditor, int row, string pattern, string replacement, string annotationName)
        {
            Completed(ruleSetEditor.SetCurrentCellAddress("Rules", 0, row));
            var ruleEditor = Opened(ruleSetEditor.ClickButton("..."), "MetadataRuleEditor");
            string target = ruleEditor.GetOptions("Target").Single(option => option.EndsWith(annotationName));
            Completed(ruleEditor.SetValue("Pattern (regular expression)", pattern));
            Completed(ruleEditor.SetValue("Replacement", replacement));
            Completed(ruleEditor.SetValue("Target", target));
            Completed(ruleEditor.DismissWithButton("OK"));
        }

        private void DefineSamplesList()
        {
            var documentSettings = Opened(App.ClickMainMenuItem("Settings > Document Settings"), "DocumentSettingsDlg");
            Completed(documentSettings.ClickButton("Lists"));
            var listDesigner = Opened(documentSettings.ClickButton("Add..."), "ListDesigner");
            Completed(listDesigner.SetValue("List name", "Samples"));
            string text = ListPropertyType.GetAnnotationTypeName(AnnotationDef.AnnotationType.text);
            string number = ListPropertyType.GetAnnotationTypeName(AnnotationDef.AnnotationType.number);
            Completed(listDesigner.SetCurrentCellAddress(null, 0, 0));
            Completed(listDesigner.SetGridText(null, TextUtil.LineSeparate(
                TabSeparate("SubjectID", text),
                TabSeparate("Sex", text),
                TabSeparate("Weight", number),
                TabSeparate("Name", text))));
            Completed(listDesigner.SetCurrentCellAddress(null, 0, 4));
            Completed(listDesigner.SetValue("ID property", "SubjectID"));
            Completed(listDesigner.SetValue("Display property", "Name"));
            Completed(listDesigner.DismissWithButton("Save"));
            Completed(documentSettings.DismissWithAcceptButton());

            var listData = App.Document.Settings.DataSettings.Lists.FirstOrDefault();
            Assert.IsNotNull(listData);
            Assert.AreEqual("SubjectID", listData.ListDef.IdProperty);
            Assert.AreEqual("Name", listData.ListDef.DisplayProperty);
            Assert.AreEqual("SubjectID,Sex,Weight,Name", string.Join(",", listData.ListDef.Properties.Select(p => p.Name)));
        }

        private void PasteSamples()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Lists > Samples"));
            var listGrid = FindWindow("ListGridForm");
            var sampleInfoTsvLines = File.ReadAllLines(GetTestPath("SampleInfo.txt")).Skip(1).ToList();
            Assert.AreEqual(14, sampleInfoTsvLines.Count);
            Completed(listGrid.SetCurrentCellAddress(null, 0, 0));
            Completed(listGrid.SetGridText(null, TextUtil.LineSeparate(sampleInfoTsvLines)));
            // A click on another row commits the last one pasted, as in the List Designer
            Completed(listGrid.SetCurrentCellAddress(null, 0, 0));
            Assert.AreEqual(14, App.Document.Settings.DataSettings.FindList("Samples").RowCount);
            Assert.AreEqual(14, Rows(listGrid).Length);
        }

        private void LookUpSubjectId()
        {
            var documentSettings = Opened(App.ClickMainMenuItem("Settings > Document Settings"), "DocumentSettingsDlg");
            Completed(documentSettings.ClickButton("Annotations"));
            var editList = Opened(documentSettings.ClickButton("Edit List..."), "EditListDlg");
            Completed(editList.SetValue("ListBox", "SubjectID"));
            var defineAnnotation = Opened(editList.ClickButton("Edit..."), "DefineAnnotationDlg");
            Completed(defineAnnotation.SetValue("Type", new ListPropertyType(AnnotationDef.AnnotationType.text, "Samples").Label));
            Completed(defineAnnotation.DismissWithAcceptButton());
            Completed(editList.DismissWithAcceptButton());
            Completed(documentSettings.DismissWithAcceptButton());
            Assert.AreEqual("Samples", App.Document.Settings.DataSettings.AnnotationDefs.Single(def => def.Name == "SubjectID").Lookup);
            Completed(DocumentGrid.ClickMenuItem("Reports", Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates));
            CollectionAssert.Contains(Header(DocumentGrid), "SubjectID");
        }

        private void CustomizePeptideAreas()
        {
            Completed(DocumentGrid.ClickMenuItem("Reports", Resources.SkylineViewContext_GetDocumentGridRowSources_Peptides));
            var viewEditor = Opened(DocumentGrid.ClickMenuItem("Reports", "Customize Report..."), "ViewEditor");
            var columns = viewEditor.GetOptions("ListBox");
            Completed(viewEditor.SetValue("ListBox", TextUtil.LineSeparate(columns.Skip(4))));
            Completed(viewEditor.ClickButton("Remove"));
            Completed(viewEditor.SetValue("ListBox", ColumnCaptions.StandardType));
            Completed(viewEditor.CheckItem("TreeView", TreePath(ColumnCaptions.Proteins, ColumnCaptions.Peptides,
                ColumnCaptions.Precursors, ColumnCaptions.PrecursorResults, ColumnCaptions.TotalArea), true));
            Completed(viewEditor.SetValue("ListBox", ColumnCaptions.StandardType));
            Completed(viewEditor.ClickButton("Up"));
            Completed(viewEditor.SetValue("ListBox", ColumnCaptions.TotalArea));
            Completed(viewEditor.CheckItem("TreeView", ColumnCaptions.Replicates, true));
            Completed(viewEditor.SetValue("Report Name", PEPTIDE_AREAS));
            Completed(viewEditor.DismissWithAcceptButton());
            Assert.AreEqual(TabSeparate(ColumnCaptions.Peptide, ColumnCaptions.Protein, ColumnCaptions.PeptideModifiedSequence,
                ColumnCaptions.StandardType, ColumnCaptions.Replicate, ColumnCaptions.TotalArea), TabSeparate(Header(DocumentGrid)));
            Assert.IsTrue(DocumentGrid.FormId.EndsWith(": " + PEPTIDE_AREAS), DocumentGrid.FormId);
        }

        private void PivotReplicates()
        {
            var viewEditor = Opened(DocumentGrid.ClickMenuItem("Reports", "Edit Report..."), "ViewEditor");
            Assert.AreEqual(PEPTIDE_AREAS, viewEditor.GetValue("Report Name"));
            Completed(viewEditor.ClickButton("Pivot Replicate Name"));
            Completed(viewEditor.DismissWithAcceptButton());
            CollectionAssert.Contains(Header(DocumentGrid), TextUtil.SpaceSeparate("D_102_REP2", ColumnCaptions.TotalArea));
            Assert.AreEqual("D_102_REP2", Rows(DocumentGrid, REPLICATE_PIVOT_GRID)[0][2]);
            Completed(DocumentGrid.SetCurrentCellAddress(null, 0, 0));
            AssertPeptideSelected(Rows(DocumentGrid)[0][0]);
        }

        private string _normalizedAreaPath;

        private void AddNormalizedArea()
        {
            var viewEditor = Opened(DocumentGrid.ClickMenuItem("Reports", "Edit Report..."), "ViewEditor");
            // The Find Column window is not modal: WinForms reports the click complete, Avalonia the window it opened
            viewEditor.ClickButton("Find Column");
            var findColumn = FindWindow("FindColumnDlg");
            Completed(findColumn.SetValue("Find what", ColumnCaptions.NormalizedArea));
            Completed(findColumn.ClickButton("Find Next"));
            Completed(findColumn.DismissWithCancelButton());
            _normalizedAreaPath = viewEditor.GetValue("TreeView");
            Assert.IsTrue(_normalizedAreaPath.EndsWith(ColumnCaptions.NormalizedArea), _normalizedAreaPath);
            Completed(viewEditor.CheckItem("TreeView", _normalizedAreaPath, true));
            Completed(viewEditor.DismissWithAcceptButton());
            CollectionAssert.Contains(Header(DocumentGrid), TextUtil.SpaceSeparate("D_102_REP2", ColumnCaptions.NormalizedArea));
        }

        private void FormatTotalArea()
        {
            string caption = TextUtil.SpaceSeparate("D_102_REP1", ColumnCaptions.TotalArea);
            int column = Array.IndexOf(Header(DocumentGrid), caption);
            Assert.AreNotEqual(-1, column, caption);
            double totalArea = double.Parse(Rows(DocumentGrid)[0][column], CultureInfo.CurrentCulture);
            var chooseFormat = Opened(DocumentGrid.ClickMenuItem(caption, "Number Format..."), "ChooseFormatDlg");
            Completed(chooseFormat.SetValue("Custom format string", FormatSuggestion.Scientific.FormatString));
            Completed(chooseFormat.DismissWithAcceptButton());
            Assert.AreEqual(totalArea.ToString(FormatSuggestion.Scientific.FormatString, CultureInfo.CurrentCulture), Rows(DocumentGrid)[0][column]);
        }

        private void NavigateFromGrid()
        {
            Completed(DocumentGrid.SetCurrentCellAddress(null, 0, 9));
            AssertPeptideSelected("TGTNLMDFLSR");
            Completed(DocumentGrid.SetCurrentCellAddress(REPLICATE_PIVOT_GRID, 2, 0));
            Assert.AreEqual("D_102_REP2", App.Document.Settings.MeasuredResults.Chromatograms[App.SelectedResultsIndex].Name);
        }

        private void AddNormalizedAreaFields()
        {
            var viewEditor = Opened(DocumentGrid.ClickMenuItem("Reports", "Edit Report..."), "ViewEditor");
            Completed(viewEditor.SetValue("TreeView", _normalizedAreaPath));
            var children = viewEditor.GetOptions("TreeView");
            Assert.AreNotEqual(0, children.Length);
            foreach (var child in children)
                Completed(viewEditor.CheckItem("TreeView", TreePath(_normalizedAreaPath, child), true));
            Completed(viewEditor.DismissWithAcceptButton());
            var header = Header(DocumentGrid);
            foreach (var child in children)
                CollectionAssert.Contains(header, TextUtil.SpaceSeparate("D_102_REP2", child));

            viewEditor = Opened(DocumentGrid.ClickMenuItem("Reports", "Edit Report..."), "ViewEditor");
            Completed(viewEditor.ClickButton("Pivot Replicate Name"));
            Completed(viewEditor.DismissWithAcceptButton());
            CollectionAssert.Contains(Header(DocumentGrid), ColumnCaptions.Replicate);
        }

        private void PivotDocumentWide()
        {
            var pivotEditor = Opened(DocumentGrid.ClickMenuItem("Group/Total", "New Pivot..."), "PivotEditor");
            Completed(pivotEditor.SetValue("ListBox", TextUtil.LineSeparate(ColumnCaptions.NormalizedAreaRaw, ColumnCaptions.NormalizedAreaStrict)));
            Completed(pivotEditor.SetValue("ComboBox", AggregateOperation.Mean.Label));
            Completed(pivotEditor.ClickButton("Add Value >>"));
            Completed(pivotEditor.DismissWithAcceptButton());
            Assert.AreEqual(TabSeparate(
                AggregateCaption(AggregateOperation.Mean, ColumnCaptions.NormalizedAreaRaw),
                AggregateCaption(AggregateOperation.Mean, ColumnCaptions.NormalizedAreaStrict)), TabSeparate(Header(DocumentGrid)));
            Assert.AreEqual(1, Rows(DocumentGrid).Length);

            Completed(DocumentGrid.ClickMenuItem("Group/Total", "Transforms > No Transforms"));
            CollectionAssert.Contains(Header(DocumentGrid), ColumnCaptions.NormalizedAreaRaw);
            Completed(DocumentGrid.SetCurrentCellAddress(null, 0, 0));
        }

        private string _captionDrizzleNormalizedArea;

        private void PivotOnSubjectId()
        {
            var viewEditor = Opened(DocumentGrid.ClickMenuItem("Reports", "Edit Report..."), "ViewEditor");
            Completed(viewEditor.CheckItem("TreeView", TreePath(ColumnCaptions.Replicates, "SubjectID"), true));
            Completed(viewEditor.DismissWithAcceptButton());
            CollectionAssert.Contains(Header(DocumentGrid), "SubjectID");

            var pivotEditor = Opened(DocumentGrid.ClickMenuItem("Group/Total", "New Pivot..."), "PivotEditor");
            Completed(pivotEditor.SetValue("ListBox", ColumnCaptions.Peptide));
            Completed(pivotEditor.ClickButton("Add Row Header >>"));
            Completed(pivotEditor.SetValue("ListBox", "SubjectID"));
            Completed(pivotEditor.ClickButton("Add Column Header >>"));
            Completed(pivotEditor.SetValue("ListBox", ColumnCaptions.NormalizedAreaRaw));
            Completed(pivotEditor.SetValue("ComboBox", AggregateOperation.Cv.Label));
            Completed(pivotEditor.ClickButton("Add Value >>"));
            Completed(pivotEditor.DismissWithAcceptButton());

            _captionDrizzleNormalizedArea = TextUtil.SpaceSeparate("Drizzle", AggregateCaption(AggregateOperation.Cv, ColumnCaptions.NormalizedAreaRaw));
            CollectionAssert.Contains(Header(DocumentGrid), _captionDrizzleNormalizedArea);
            Completed(DocumentGrid.ClickMenuItem(_captionDrizzleNormalizedArea, "Sort Ascending"));
            Completed(DocumentGrid.SetCurrentCellAddress(null, 0, 0));
            AssertPeptideSelected("SVVDIGLIK");
            Completed(DocumentGrid.ClickMenuItem(_captionDrizzleNormalizedArea, "Sort Descending"));
            Completed(DocumentGrid.SetCurrentCellAddress(null, 0, 0));
            AssertPeptideSelected("AGSWQITMK");
        }

        private void NormalizeToGlobalStandards()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Quantification"));
            Completed(peptideSettings.SetValue("Normalization method", NormalizationMethod.GLOBAL_STANDARDS.Label));
            Completed(peptideSettings.DismissWithAcceptButton());
            Assert.AreEqual(NormalizationMethod.GLOBAL_STANDARDS, App.Document.Settings.PeptideSettings.Quantification.NormalizationMethod);

            Completed(DocumentGrid.ClickMenuItem(_captionDrizzleNormalizedArea, "Sort Ascending"));
            int column = Array.IndexOf(Header(DocumentGrid), _captionDrizzleNormalizedArea);
            Assert.AreNotEqual(-1, column, _captionDrizzleNormalizedArea);
            Assert.AreEqual(0.0.ToString(Formats.CV, CultureInfo.CurrentCulture), Rows(DocumentGrid)[0][column]);
        }

        private void FilterStandardType()
        {
            int rowCount = Rows(DocumentGrid).Length;
            var viewEditor = Opened(DocumentGrid.ClickMenuItem("Reports", "Edit Report..."), "ViewEditor");
            Completed(viewEditor.ClickButton("Filter"));
            Completed(viewEditor.SetValue("TreeView", TreePath(ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.StandardType)));
            Completed(viewEditor.ClickButton("Add >>"));
            Completed(viewEditor.SetCurrentCellAddress(null, 1, 0));
            Completed(viewEditor.SetGridText(null, FilterOperations.OP_IS_BLANK.DisplayName));
            Assert.AreEqual(FilterOperations.OP_IS_BLANK.DisplayName, Rows(viewEditor)[0][1]);
            Completed(viewEditor.DismissWithAcceptButton());
            int filteredCount = Rows(DocumentGrid).Length;
            Assert.IsTrue(filteredCount < rowCount, @"{0} rows of {1} have no standard type", filteredCount, rowCount);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        private void CompareGroups()
        {
            var editGroupComparison = Opened(App.ClickMainMenuItem("View > Live Reports > Group Comparisons > Add..."), "EditGroupComparisonDlg");
            Completed(editGroupComparison.SetValue("Control group annotation", "Cohort"));
            Completed(editGroupComparison.SetValue("Control group value", "Healthy"));
            Completed(editGroupComparison.SetValue("Value to compare against", "Diseased"));
            Completed(editGroupComparison.SetValue("Identity annotation (for technical replicates)", "SubjectID"));
            Completed(editGroupComparison.SetValue("Normalization method", string.Format(
                QuantificationStrings.SkylineWindow_MakeNormalizeToMenuItem_Default___0__, NormalizationMethod.GLOBAL_STANDARDS)));
            Completed(editGroupComparison.SetValue("Name", GROUP_COMPARISON_NAME));
            Completed(editGroupComparison.DismissWithAcceptButton());
            var groupComparisonDef = App.Document.Settings.DataSettings.GroupComparisonDefs.Single();
            Assert.AreEqual(GROUP_COMPARISON_NAME, groupComparisonDef.Name);
            Assert.AreEqual("Cohort", groupComparisonDef.ControlAnnotation);
            Assert.AreEqual("Healthy", groupComparisonDef.ControlValue);
            Assert.AreEqual("Diseased", groupComparisonDef.CaseValue);
            Assert.AreEqual("SubjectID", groupComparisonDef.IdentityAnnotation);
            Assert.AreEqual(NormalizeOption.DEFAULT, groupComparisonDef.NormalizationMethod);

            Completed(App.ClickMainMenuItem("View > Live Reports > Group Comparisons > " + GROUP_COMPARISON_NAME));
            var groupComparisonGrid = FindWindow("FoldChangeGrid");
            Completed(groupComparisonGrid.ClickButton("Bar Graph"));
            Completed(groupComparisonGrid.ClickMenuItem(ColumnCaptions.FoldChangeResult, "Sort Ascending"));
            Completed(groupComparisonGrid.SetCurrentCellAddress(null, 1, 0));
            AssertPeptideSelected("WWGQEITELAQGPGR");

            int rowCount = Rows(groupComparisonGrid).Length;
            var quickFilter = Opened(groupComparisonGrid.ClickMenuItem(ColumnCaptions.AdjustedPValue, "Filter..."), "QuickFilterForm");
            Completed(quickFilter.SetValue("Filter type", FilterOperations.OP_IS_LESS_THAN.DisplayName));
            Completed(quickFilter.SetValue("TextBox[0]", 0.05.ToString(CultureInfo.CurrentCulture)));
            Completed(quickFilter.DismissWithAcceptButton());
            int filteredCount = Rows(groupComparisonGrid).Length;
            Assert.IsTrue(0 < filteredCount && filteredCount < rowCount, @"{0} rows of {1} have p < 0.05", filteredCount, rowCount);
            Completed(FindWindow("FoldChangeBarGraph").DismissWithCancelButton());
            Assert.IsFalse(App.OpenWindows.Any(window => window.FormId.StartsWith("FoldChangeBarGraph:")));

            var viewEditor = Opened(groupComparisonGrid.ClickMenuItem("Reports", "Customize Report..."), "ViewEditor");
            Completed(viewEditor.SetValue("Report Name", REPLICATE_ABUNDANCES));
            Completed(viewEditor.CheckItem("TreeView", TreePath(ColumnCaptions.ReplicateAbundances, ColumnCaptions.Abundance), true));
            Completed(viewEditor.DismissWithAcceptButton());
            groupComparisonGrid = FindWindow("FoldChangeGrid");
            Assert.IsTrue(Header(groupComparisonGrid).Any(caption => caption.EndsWith(ColumnCaptions.Abundance)),
                TextUtil.SpaceSeparate(Header(groupComparisonGrid)));

            Completed(groupComparisonGrid.ClickMenuItem("Cluster", "Show Heat Map"));
            var heatMap = FindWindow("HeatMapGraph");
            WaitForCondition(() => App.GetWindow(heatMap.FormId).GetFormInfo().HasGraph, message: @"Expecting a heat map");
        }

        private void SaveReportsInDocument()
        {
            var documentSettings = Opened(App.ClickMainMenuItem("Settings > Document Settings"), "DocumentSettingsDlg");
            Completed(documentSettings.ClickButton("Reports"));
            Completed(documentSettings.CheckItem("CheckedListBox", PEPTIDE_AREAS, true));
            Completed(documentSettings.CheckItem("CheckedListBox", REPLICATE_ABUNDANCES, true));
            Completed(documentSettings.DismissWithAcceptButton());
            var viewNames = App.Document.Settings.DataSettings.ViewSpecList.ViewSpecs.Select(viewSpec => viewSpec.Name).ToList();
            CollectionAssert.Contains(viewNames, PEPTIDE_AREAS);
            CollectionAssert.Contains(viewNames, REPLICATE_ABUNDANCES);
        }

        private void ShowAuditLogSummary()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Audit Log"));
            Assert.AreNotEqual(0, Rows(FindWindow("AuditLogForm")).Length);
            Completed(FindWindow("AuditLogForm").ClickMenuItem("Reports", AuditLogStrings.AuditLogForm_MakeAuditLogForm_Summary));
            var auditLog = FindWindow("AuditLogForm");
            Assert.IsTrue(auditLog.FormId.EndsWith(": " + AuditLogStrings.AuditLogForm_MakeAuditLogForm_Summary), auditLog.FormId);
            Assert.AreNotEqual(0, Rows(auditLog).Length);
        }

        private void ShowExportReport()
        {
            var exportReport = Opened(App.ClickMainMenuItem("File > Export > Report..."), "ExportLiveReportDlg");
            string peptideAreas = TreePath(PersistedViews.MainGroup.Label, PEPTIDE_AREAS);
            Completed(exportReport.SetValue("Report", peptideAreas));
            Assert.AreEqual(peptideAreas, exportReport.GetValue("Report"));
            Completed(exportReport.DismissWithCancelButton());
        }

        private void CloseWindows()
        {
            foreach (var typeName in new[] { "AuditLogForm", "ListGridForm", "HeatMapGraph", "FoldChangeGrid" })
                Completed(FindWindow(typeName).DismissWithCancelButton());
        }

        private const string REPLICATE_PIVOT_GRID = "replicatePivotDataGridView";

        // The Document Grid's title names its report, so it is found again each time it is used
        private IUiWindow DocumentGrid => FindWindow("DocumentGridForm");

        private IUiWindow FindWindow(string typeName)
        {
            var windows = App.OpenWindows.Where(window => window.FormId.StartsWith(typeName + ":")).ToList();
            Assert.AreEqual(1, windows.Count, @"Expecting one {0} among {1}", typeName,
                string.Join(@", ", App.OpenWindows.Select(window => window.FormId)));
            return windows[0];
        }

        private IUiWindow Opened(ActionResult result, string typeName)
        {
            Assert.IsFalse(result.Completed, @"Expecting {0} to open: {1}", typeName, result.Message);
            Assert.IsTrue(result.FormId.StartsWith(typeName), result.FormId);
            return App.GetWindow(result.FormId);
        }

        private static void Completed(ActionResult result)
        {
            Assert.IsTrue(result.Completed, @"{0} is in the way: {1}", result.FormId, result.Message);
        }

        private static string TabSeparate(params string[] values)
        {
            return string.Join(TextUtil.SEPARATOR_TSV.ToString(), values);
        }

        private static string TreePath(params string[] texts)
        {
            return string.Join(@" > ", texts);
        }

        private static string AggregateCaption(AggregateOperation aggregateOperation, string caption)
        {
            return aggregateOperation.QualifyColumnCaption(new ColumnCaption(caption))
                .GetCaption(SkylineDataSchema.GetLocalizedSchemaLocalizer());
        }

        // A grid's text as Copy All gives it: when replicates are pivoted, a band of lines above a blank one
        // names the replicate of each column, and the column captions follow the blank line
        private static string[][] Lines(IUiWindow window, string gridId)
        {
            var lines = window.GetGridText(gridId).Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0)
                lines.RemoveAt(lines.Count - 1);
            int blankLine = lines.IndexOf(string.Empty);
            return lines.Skip(blankLine + 1).Select(line => line.Split('\t')).ToArray();
        }

        private static string[] Header(IUiWindow window, string gridId = null)
        {
            return Lines(window, gridId)[0];
        }

        private static string[][] Rows(IUiWindow window, string gridId = null)
        {
            return Lines(window, gridId).Skip(1).ToArray();
        }

        private void AssertPeptideSelected(string expectedSequence)
        {
            var selectedPath = App.SelectedPath;
            Assert.IsInstanceOfType(selectedPath.Child, typeof(pwiz.Skyline.Model.Peptide));
            Assert.AreEqual(expectedSequence, ((pwiz.Skyline.Model.Peptide)selectedPath.Child).Sequence);
        }
    }
}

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
using pwiz.Common.SystemUtil.Caching;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;
using SkylineTool;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Advanced Peak Picking Models tutorial, as TestTutorial's PeakPickingTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone, on the tutorial's mzML files: decoys added, the runs imported, the
    /// retention time regression's points and calculator, an mProphet model trained, its feature scores
    /// enabled and disabled and trained again, the targets missing a score found and changed, the peaks
    /// reintegrated with the model, the q values exported in a report, and the DIA document re-scored and
    /// given a model of its own. No verb reads a graph's points or a cell's read-only state, so the point
    /// counts are checked against the snapshot the regression graph draws, and a cell is shown to be one the
    /// user can change by changing it. The window layouts the WinForms test restores are left out. The method is
    /// not named TestPeakPickingTutorial because TestRunner requires test names to be unique.
    /// </summary>
    [TestClass]
    public class PeakPickingTutorialTest : AbstractTutorialAppTest
    {
        private const string LIST_BOX = "ListBox";
        private const string MZML = ".mzML";
        private const int IMPORT_WAIT_MILLIS = 15 * 60 * 1000;
        private const string PEAK_SCORING_MODEL = "Peak scoring model";
        private const string IRT_CALCULATOR = "iRT_SRMAtlas_20121202_noLGG";
        private const string PEPTIDE_HIGHLIGHT = "LPDGNGIELCR";
        private const string SCREENSHOT_REPLICATE = "006_StC-DosR_B2";
        private const double INTERFERENCE_MZ = 622.3086;
        private const string MODEL_SRM = "test1";
        private const string MODEL_DIA = "testDIA";
        private const string ENABLED = "Enabled";
        private const string WEIGHT = "Weight";
        private const string PERCENT_CONTRIBUTION = "Percentage Contribution";

        private static readonly string[] IMPORT_FILES =
        {
            "olgas_S130501_006_StC-DosR_B2",
            "olgas_S130501_007_StC-DosR_C2",
            "olgas_S130501_008_StC-DosR_A4",
            "olgas_S130501_009_StC-DosR_B4",
            "olgas_S130501_010_StC-DosR_C4",
        };

        // The weights of the SRM model as the DIA document shows them, and of the DIA model, from the WinForms test
        private static readonly string[] EXPECTED_COEFFICIENTS =
        {
            "-0.1095|-0.7689|1.9147|0.9647|0.0265|0.1822|0.2229| null |0.5529|6.5433|-0.0357|0.5285|0.6585| null | null | null | null | null ",
            "0.2900| null | null |5.9841|-0.0624|0.6681|0.7968| null | null | null | null | null | null | null | null | null | null | null ",
        };

        [TestMethod]
        public void TestPeakPickingTutorialPortable()
        {
            TutorialName = "PeakPicking";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/PeakPickingMzml_2.zip" };
            RunSkylineAppTest();
        }

        private IUiWindow MainWindow => App.MainWindow;

        private string GetTestPath(string relativePath)
        {
            return TestFilesDirs[0].GetTestPath(Path.Combine(@"PeakPickingMzml", relativePath));
        }

        protected override void DoTest()
        {
            Settings.Default.PeakScoringModelList = Settings.Default.PeakScoringModelList.ChangeClear();

            AddDecoys();
            ImportResults();
            ReviewRetentionTimePoints();
            TrainModel();
            ReviewMissingScores();
            TrainModelWithLibraryScores();
            TrainModelWithSecondBestPeaks();
            ReintegrateAll();
            ReintegrateWithCutoff();
            ReviewMProphetFeatures();
            ExportQValues();
            RescoreDiaResults();
            ApplySrmModelToDia();
            TrainDiaModel();
        }

        // Adding Decoys to a Document, p. 2: 29 decoys, each a target's sequence reversed
        private void AddDecoys()
        {
            App.OpenDocument(GetTestPath(@"SRMCourse_DosR-hDP__20130501-tutorial-empty.sky"));
            WaitForDocumentLoaded();
            Assert.IsFalse(App.Document.Molecules.Any(peptide => peptide.IsDecoy));
            var generateDecoys = Opened(App.ClickMainMenuItem("Refine > Add Decoys..."), "GenerateDecoysDlg");
            Completed(generateDecoys.SetValue("Decoy generation method", DecoyGeneration.REVERSE_SEQUENCE));
            Completed(generateDecoys.SetValue("Number of decoy peptides", 29.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(generateDecoys, 1);
            Completed(generateDecoys.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.Molecules.Any(peptide => peptide.IsDecoy), message: @"Expecting decoys");
            Assert.AreEqual(29, App.Document.Molecules.Count(peptide => peptide.IsDecoy));
            // The first decoy protein is selected
            var decoyGroup = App.Document.MoleculeGroups.First(group => group.IsDecoy);
            Assert.AreEqual(decoyGroup.PeptideGroup, App.SelectedPath.Child);
            TakeScreenshot(App.GetWindow(TargetsFormId), 2, 297, 444);
        }

        // Importing Data, p. 4: the five runs, each a replicate, named without the start they share but its last 0
        private void ImportResults()
        {
            App.OpenDocument(GetTestPath(@"SRMCourse_DosR-hDP__20130501-tutorial-empty-decoys.sky"));
            WaitForDocumentLoaded();
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            Completed(importResults.SetValue("Add single-injection replicates in files", true.ToString()));
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", GetTestPath(string.Empty)));
            Completed(openDataSource.ClickButton("Open"));
            var runs = IMPORT_FILES.Select(name => name + MZML).ToList();
            CollectionAssert.IsSubsetOf(runs, openDataSource.GetOptions(LIST_BOX));
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            var importResultsName = OpenedNext(openDataSource.ClickButton("Open"), "ImportResultsNameDlg");
            TakeScreenshot(importResultsName, 3);
            string prefix = importResultsName.GetValue("Common prefix");
            Completed(importResultsName.SetValue("Common prefix", prefix.Substring(0, prefix.Length - 1)));
            importResultsName.DismissWithAcceptButton();
            WaitForCondition(() => App.Document.Settings.HasResults &&
                                   App.Document.Settings.MeasuredResults.Chromatograms.Count == IMPORT_FILES.Length,
                IMPORT_WAIT_MILLIS, @"Expecting a replicate for each run");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            CollectionAssert.AreEqual(IMPORT_FILES.Select(name => name.Substring(@"olgas_S130501_".Length)).ToArray(),
                App.Document.Settings.MeasuredResults.Chromatograms.Select(chromatograms => chromatograms.Name).ToArray());
            // The default scoring now picks this peak right, which the tutorial says it gets wrong
            AssertRetentionTime(71, 18.0);

            SelectPrecursor(71);
            ShowReplicateChromatogram(SCREENSHOT_REPLICATE);
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            TakeScreenshot(MainWindow, 4, 1086, 650);
            TakeCoverScreenshot();
        }

        private void SelectPrecursor(int precursorIndex)
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.TransitionGroups, precursorIndex);
        }

        private void AssertRetentionTime(int precursorIndex, double expectedTime)
        {
            var precursor = App.Document.MoleculeTransitionGroups.ElementAt(precursorIndex);
            Assert.AreEqual(PEPTIDE_HIGHLIGHT, precursor.TransitionGroup.Peptide.Sequence);
            var chromInfo = precursor.ChromInfos.First();
            Assert.IsNotNull(chromInfo.RetentionTime);
            Assert.AreEqual(expectedTime, chromInfo.RetentionTime.Value, 0.1);
        }

        // Points of the retention time regression, as the WinForms test checks them: the targets, the iRT
        // standards and the decoys, against the tutorial's iRT calculator
        private void ReviewRetentionTimePoints()
        {
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Regression", "Score To Run")));
            WaitForCondition(() => App.OpenWindows.Any(IsRegressionGraph), message: @"Expecting the regression graph");
            var regression = App.OpenWindows.Single(IsRegressionGraph);
            Completed(regression.ClickMenuItem(null, "Plot > Correlation"));
            Completed(regression.ClickMenuItem(null, TreePath("Calculator", IRT_CALCULATOR)));
            Assert.AreEqual(IRT_CALCULATOR, Settings.Default.RtCalculatorOption.DisplayName);
            const int numDecoys = 30;
            var document = App.Document;
            CheckPointsTypeRT(regression, "Targets", PointsTypeRT.targets, document.PeptideCount - numDecoys);
            CheckPointsTypeRT(regression, "Standards", PointsTypeRT.standards, document.GetRetentionTimeStandards().Count);
            CheckPointsTypeRT(regression, "Decoys", PointsTypeRT.decoys, numDecoys);
        }

        private static bool IsRegressionGraph(IUiWindow window)
        {
            return window.FormId.StartsWith(@"GraphSummary:") && window.FormId.Contains(@"Score To Run");
        }

        // The points of the regression the graph shows, computed as both user interfaces compute them to draw it
        private void CheckPointsTypeRT(IUiWindow regression, string menuItem, PointsTypeRT pointsType, int expectedPoints)
        {
            Completed(regression.ClickMenuItem(null, TreePath("Points", menuItem)));
            Assert.AreEqual(pointsType.ToString(), Settings.Default.RTPointsType);
            var settings = new RetentionTimeRegressionSettings(App.Document, App.SelectedResultsIndex, -1, false,
                Settings.Default.RTResidualRThreshold, Settings.Default.RTRefinePeptides, pointsType,
                RegressionMethodRT.linear, Settings.Default.RtCalculatorOption, false);
            var snapshot = RetentionTimeRegressionGraphData.ComputeSnapshot(settings,
                new ProductionMonitor(System.Threading.CancellationToken.None, _ => { }));
            var statistics = snapshot.StatisticsRefined ?? snapshot.StatisticsAll;
            Assert.IsNotNull(statistics, @"No regression of {0}: replicate {1}, calculator {2}, {3} points",
                menuItem, App.SelectedResultsIndex, Settings.Default.RTCalculatorName, snapshot.AllPoints.Count);
            Assert.AreEqual(expectedPoints, statistics.ListRetentionTimes.Count, menuItem);
        }

        // Training a Peak Scoring Model, p. 8: a new model trained on the decoys, its scores reviewed, and the
        // targets missing the retention time difference score found
        private void TrainModel()
        {
            var reintegrate = Opened(App.ClickMainMenuItem("Refine > Reintegrate..."), "ReintegrateDlg");
            TakeScreenshot(reintegrate, 5);
            var editModel = Opened(reintegrate.SetValue(PEAK_SCORING_MODEL, @"<Add...>"), "EditPeakScoringModelDlg");
            Completed(editModel.ClickButton("Train Model"));
            TakeScreenshot(editModel, 6);
            Completed(editModel.ClickButton("P Values"));
            TakeScreenshot(editModel, 7);
            Completed(editModel.ClickButton("Q Values"));
            TakeScreenshot(editModel, 8);
            Completed(editModel.ClickButton("Model Scores"));
            var rows = Rows(editModel);
            Assert.AreEqual(18, rows.Length);
            Assert.AreEqual(0.5893, PercentContributions(editModel)[3] ?? 0, 0.005);
            AssertDisabledScores(editModel, 2, 7, 8, 9, 10, 11, 13, 14, 15, 16, 17);

            // The library dot product feature score, on the Feature Scores tab, is missing for some targets
            Completed(editModel.ClickButton("Feature Scores"));
            Completed(editModel.SetCurrentCellAddress(null, 1, 2));
            TakeScreenshot(editModel, 9);
            Completed(editModel.ClickButton("Find Unknown Peptides"));
            Completed(editModel.SetValue("Name", MODEL_SRM));
            Completed(editModel.DismissWithAcceptButton());
            Completed(reintegrate.DismissWithCancelButton());
            Assert.IsTrue(Settings.Default.PeakScoringModelList.Any(model => model.Name == MODEL_SRM));
        }

        // p. 11: the six targets the score is missing for, the middle four made QC peptides and the first and last
        // deleted
        private void ReviewMissingScores()
        {
            var missingPeptides = new[]
            {
                "LGGNEQVTR", "IPVDSIYSPVLK", "YFNDGDIVEGTIVK", "DFDSLGTLR", "GGYAGMLVGSVGETVAQLAR", "GGYAGMLVGSVGETVAQLAR",
            };
            var isDecoys = new[] { false, false, false, false, false, true };
            var findResults = FindWindow("FindResultsForm");
            TakeScreenshot(findResults, 10);
            var items = findResults.GetOptions(LIST_BOX);
            Assert.AreEqual(missingPeptides.Length, items.Length, string.Join(@", ", items));
            for (int i = 0; i < items.Length; i++)
                StringAssert.Contains(items[i], missingPeptides[i]);

            var document = App.Document;
            var paths = missingPeptides.Select((sequence, i) => PeptidePath(document, sequence, isDecoys[i])).ToList();
            for (int i = 1; i < 5; i++)
            {
                App.SelectedPath = paths[i];
                AssertPeptideSelected(missingPeptides[i]);
                Completed(App.GetWindow(TargetsFormId).ClickMenuItem("Targets", "Set Standard Type > QC"));
                var peptide = (PeptideDocNode)App.Document.FindNode(paths[i]);
                Assert.AreEqual(StandardType.QC, peptide.GlobalStandardType, missingPeptides[i]);
            }
            foreach (int i in new[] { 0, 5 })
            {
                int peptideCount = App.Document.PeptideCount;
                App.SelectedPath = paths[i];
                AssertPeptideSelected(missingPeptides[i]);
                Completed(App.ClickMainMenuItem("Edit > Delete"));
                Assert.AreEqual(peptideCount - 1, App.Document.PeptideCount);
            }
        }

        private static IdentityPath PeptidePath(SrmDocument document, string sequence, bool isDecoy)
        {
            int index = document.Molecules.ToList().FindIndex(peptide => peptide.IsDecoy == isDecoy &&
                                                                       peptide.Peptide.Sequence == sequence);
            Assert.IsTrue(index >= 0, sequence);
            return document.GetPathTo((int)SrmDocument.Level.Molecules, index);
        }

        private string TargetsFormId => App.OpenWindows.First(window => window.FormId.StartsWith(@"SequenceTreeForm")).FormId;

        // p. 13: the model edited from the list, with the library scores, which the QC peptides no longer lack,
        // enabled and the model trained again
        private void TrainModelWithLibraryScores()
        {
            var reintegrate = Opened(App.ClickMainMenuItem("Refine > Reintegrate..."), "ReintegrateDlg");
            var editList = Opened(reintegrate.SetValue(PEAK_SCORING_MODEL, @"<Edit list...>"), "EditListDlg");
            Completed(editList.SetValue(LIST_BOX, MODEL_SRM));
            var editModel = Opened(editList.ClickButton("Edit..."), "EditPeakScoringModelDlg");
            foreach (int row in new[] { 2, 8, 9, 10, 11 })
            {
                Assert.AreEqual(false.ToString(), Rows(editModel)[row][0], @"Row " + row);
                SetEnabled(editModel, row, true);
            }
            Completed(editModel.ClickButton("Train Model"));
            TakeScreenshot(editModel, 11);
            Completed(editModel.ClickButton("Q Values"));
            TakeScreenshot(editModel, 12);
            Completed(editModel.DismissWithAcceptButton());

            // p. 15: second best peaks used too, without the two scores the tutorial disables
            editModel = Opened(ReopenModel(editList), "EditPeakScoringModelDlg");
            Assert.AreEqual(false.ToString(), editModel.GetValue("Use second best peaks"));
            Assert.AreEqual(true.ToString(), editModel.GetValue("Use decoys"));
            var rows = Rows(editModel);
            var contributions = PercentContributions(editModel);
            Assert.AreEqual(true.ToString(), rows[4][0]);
            Assert.IsTrue(contributions[4] < 0);
            Assert.AreEqual(true.ToString(), rows[2][0]);
            Assert.IsTrue(contributions[2] > 0);
            _editList = editList;
            _reintegrate = reintegrate;
            _editModel = editModel;
        }

        private IUiWindow _reintegrate, _editList, _editModel;

        private ActionResult ReopenModel(IUiWindow editList)
        {
            Completed(editList.SetValue(LIST_BOX, MODEL_SRM));
            return editList.ClickButton("Edit...");
        }

        private void TrainModelWithSecondBestPeaks()
        {
            var editModel = _editModel;
            Completed(editModel.SetValue("Use second best peaks", true.ToString()));
            SetEnabled(editModel, 4, false);
            SetEnabled(editModel, 2, false);
            Completed(editModel.ClickButton("Train Model"));
            TakeScreenshot(editModel, 13);
            // The enabled check box of a score training left out can still be changed
            bool enabled = bool.Parse(Rows(editModel)[6][0]);
            SetEnabled(editModel, 6, !enabled);
            Completed(editModel.DismissWithCancelButton());
            Completed(_editList.DismissWithAcceptButton());
        }

        // Applying the model, p. 17: every peak picked again by the model, overwriting manual integration
        private void ReintegrateAll()
        {
            var reintegrate = _reintegrate;
            var document = App.Document;
            Completed(reintegrate.SetValue(PEAK_SCORING_MODEL, MODEL_SRM));
            Completed(reintegrate.SetValue("Integrate all peaks", true.ToString()));
            Completed(reintegrate.SetValue("Overwrite manual integration", true.ToString()));
            TakeScreenshot(reintegrate, 14);
            Completed(reintegrate.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the peaks reintegrated");
            Assert.AreEqual(MODEL_SRM, App.Document.Settings.PeptideSettings.Integration.PeakScoringModel.Name);
            // One target fewer comes before it, the first of the missing peptides deleted
            AssertRetentionTime(70, 18.0);
            SelectPrecursor(70);
            TakeScreenshot(ShowReplicateChromatogram(SCREENSHOT_REPLICATE), 15, 375, 418);
        }

        // p. 18: only the peaks with a q value under 0.001 kept
        private void ReintegrateWithCutoff()
        {
            var document = App.Document;
            var reintegrate = Opened(App.ClickMainMenuItem("Refine > Reintegrate..."), "ReintegrateDlg");
            Completed(reintegrate.SetValue("Only integrate significant q values", true.ToString()));
            Completed(reintegrate.SetValue("Q value cutoff", 0.001.ToString(CultureInfo.CurrentCulture)));
            Completed(reintegrate.SetValue("Overwrite manual integration", true.ToString()));
            Completed(reintegrate.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the peaks reintegrated");
            TakeScreenshot(App.GetWindow(TargetsFormId), 16, 302, 160);
            TakeScreenshot(ShowReplicateChromatogram(SCREENSHOT_REPLICATE), 17, 375, 418);

            // The precursor with interference on one of its transitions
            var interference = App.Document.MoleculeTransitionGroups.ToList();
            SelectPrecursor(interference.FindIndex(nodeGroup => Math.Abs(nodeGroup.PrecursorMz - INTERFERENCE_MZ) < 0.0001));
            var chromatogram = ShowReplicateChromatogram(SCREENSHOT_REPLICATE);
            Completed(chromatogram.ZoomGraphX(17.5, 18.4));
            TakeScreenshot(MainWindow, 18, 849, 546);
        }

        // Exporting mProphet features, p. 21: the dialog shown with the best peaks only checked, and cancelled
        private void ReviewMProphetFeatures()
        {
            var mProphetFeatures = Opened(App.ClickMainMenuItem("File > Export > mProphet Features..."), "MProphetFeaturesDlg");
            Completed(mProphetFeatures.SetValue("Best scoring peaks only", true.ToString()));
            TakeScreenshot(mProphetFeatures, 19);
            Completed(mProphetFeatures.DismissWithCancelButton());
        }

        // p. 22: the Peptide RT Results report, with the q values of the precursor results, exported. The WinForms
        // test adds the legacy annotation_QValue column by its property path, which the column tree does not show
        // for this document; the tree shows the same value as the precursor results' Detection Q Value.
        private void ExportQValues()
        {
            string qvalueHeader = ColumnCaptions.DetectionQValue;
            string reportName = Resources.ReportSpecList_GetDefaults_Peptide_RT_Results;
            var exportReport = Opened(App.ClickMainMenuItem("File > Export > Report..."), "ExportLiveReportDlg");
            var manageReports = Opened(exportReport.ClickButton("Edit list..."), "ManageViewsForm");
            Completed(manageReports.SetValue(LIST_BOX, reportName));
            TakeScreenshot(manageReports, 20);
            var viewEditor = Opened(manageReports.ClickButton("Edit..."), "ViewEditor");
            TakeScreenshot(viewEditor, 21);
            Completed(viewEditor.CheckItem("TreeView", TreePath(ColumnCaptions.Proteins, ColumnCaptions.Peptides,
                ColumnCaptions.Precursors, ColumnCaptions.PrecursorResults, qvalueHeader), true));
            TakeScreenshot(viewEditor, 22);
            Completed(viewEditor.DismissWithAcceptButton());
            Completed(manageReports.DismissWithAcceptButton());

            Completed(exportReport.SetValue("Report", TreePath(PersistedViews.MainGroup.Label, reportName)));
            var saveDialog = Opened(exportReport.ClickButton("Export"), "Dialog:");
            string pathReport = GetTestPath(@"qValues_Exported_report.csv");
            Completed(saveDialog.SetValue("File name", pathReport));
            Completed(saveDialog.DismissWithAcceptButton());
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId.StartsWith("ExportLiveReportDlg:")),
                message: @"Expecting Export Report to close");

            var lines = File.ReadAllLines(pathReport);
            var fieldHeaders = lines[0].Split(TextUtil.CsvSeparator);
            const int qvalueColumnIndex = 6;
            Assert.AreEqual(qvalueColumnIndex + 1, fieldHeaders.Length);
            Assert.AreEqual(qvalueHeader, fieldHeaders[qvalueColumnIndex]);
            int qvalueCount = lines.Skip(1).Count(line =>
                double.TryParse(line.Split(TextUtil.CsvSeparator)[qvalueColumnIndex], out _));
            // 29 peptides, 5 replicates, 2 label types
            Assert.AreEqual(290, qvalueCount);
        }

        // Re-scoring DIA data, p. 25: the OpenSWATH gold standard document's peaks found and scored again
        private void RescoreDiaResults()
        {
            App.OpenDocument(GetTestPath(@"AQUA4_Human_picked_napedro2-mod2.sky"));
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            var manageResults = Opened(App.ClickMainMenuItem("Edit > Manage Results..."), "ManageResultsDlg");
            TakeScreenshot(manageResults, 23);
            var rescoreResults = Opened(manageResults.ClickButton("Re-score..."), "RescoreResultsDlg");
            TakeScreenshot(rescoreResults, 24);
            rescoreResults.ClickButton("Re-score in place");
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId.StartsWith("RescoreResultsDlg:") ||
                                                                  window.FormId.StartsWith("ManageResultsDlg:")),
                message: @"Expecting Re-score Results and Manage Results to close");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
        }

        // p. 26: the SRM model shows its weights against the DIA data, which has no decoys to give contributions
        private void ApplySrmModelToDia()
        {
            _reintegrate = Opened(App.ClickMainMenuItem("Refine > Reintegrate..."), "ReintegrateDlg");
            var editList = Opened(_reintegrate.SetValue(PEAK_SCORING_MODEL, @"<Edit list...>"), "EditListDlg");
            var editModel = Opened(ReopenModel(editList), "EditPeakScoringModelDlg");
            TakeScreenshot(editModel, 25);
            ValidateCoefficients(editModel, 0);
            Assert.IsTrue(PercentContributions(editModel).All(contribution => contribution == null));
            AssertDisabledScores(editModel, 1, 2, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17);
            Completed(editModel.DismissWithCancelButton());
            Completed(editList.DismissWithCancelButton());
        }

        // p. 27: a model of the DIA data's own, trained on second best peaks, and its peaks reintegrated
        private void TrainDiaModel()
        {
            var reintegrate = _reintegrate;
            var editModel = Opened(reintegrate.SetValue(PEAK_SCORING_MODEL, @"<Add...>"), "EditPeakScoringModelDlg");
            Completed(editModel.SetValue("Use decoys", false.ToString()));
            Completed(editModel.SetValue("Use second best peaks", true.ToString()));
            Completed(editModel.ClickButton("Train Model"));
            ValidateCoefficients(editModel, 1);
            TakeScreenshot(editModel, 26);
            Completed(editModel.ClickButton("Feature Scores"));
            Completed(editModel.SetCurrentCellAddress(null, 1, 2));
            Completed(editModel.ClickButton("Find Unknown Peptides"));
            Completed(editModel.SetValue("Name", MODEL_DIA));
            Completed(editModel.DismissWithAcceptButton());

            var document = App.Document;
            Completed(reintegrate.SetValue("Integrate all peaks", true.ToString()));
            Completed(reintegrate.SetValue("Overwrite manual integration", true.ToString()));
            Completed(reintegrate.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the peaks reintegrated");
            Assert.AreEqual(MODEL_DIA, App.Document.Settings.PeptideSettings.Integration.PeakScoringModel.Name,
                string.Join(@", ", App.OpenWindows.Select(window => window.FormId)));
            Assert.AreEqual(34, FindWindow("FindResultsForm").GetOptions(LIST_BOX).Length);
        }

        // Checks or unchecks the Enabled box of a score, and sees the box take the change, which it only does
        // when the score is one the user can enable
        private static void SetEnabled(IUiWindow editModel, int row, bool enabled)
        {
            Completed(editModel.SetCurrentCellAddress(null, 0, row));
            Completed(editModel.SetGridText(null, enabled.ToString()));
            Assert.AreEqual(enabled.ToString(), Rows(editModel)[row][0], @"Row " + row);
        }

        private static int ColumnIndex(IUiWindow editModel, string header)
        {
            int index = Array.IndexOf(Header(editModel), header);
            Assert.IsTrue(index >= 0, header);
            return index;
        }

        // The contributions the grid shows, as fractions, null where it shows none
        private static double?[] PercentContributions(IUiWindow editModel)
        {
            int column = ColumnIndex(editModel, PERCENT_CONTRIBUTION);
            return Rows(editModel).Select(row =>
            {
                string text = row[column].Trim().TrimEnd('%');
                return text.Length == 0 ? (double?)null : double.Parse(text, CultureInfo.CurrentCulture) / 100;
            }).ToArray();
        }

        private static void AssertDisabledScores(IUiWindow editModel, params int[] disabledScoreIndices)
        {
            int column = ColumnIndex(editModel, ENABLED);
            var rows = Rows(editModel);
            var actual = Enumerable.Range(0, rows.Length).Where(i => !bool.Parse(rows[i][column]));
            Assert.AreEqual(string.Join(@", ", disabledScoreIndices.OrderBy(i => i)), string.Join(@", ", actual));
        }

        // The weights the grid shows, to four places as the WinForms test writes them
        private static void ValidateCoefficients(IUiWindow editModel, int coeffIndex)
        {
            int column = ColumnIndex(editModel, WEIGHT);
            string coefficients = string.Join(@"|", Rows(editModel).Select(row => row[column].Length == 0
                ? @" null "
                : double.Parse(row[column], NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture)
                    .ToString(@"F04", CultureInfo.InvariantCulture)));
            AssertEx.AreEqualLines(EXPECTED_COEFFICIENTS[coeffIndex], coefficients);
        }
    }
}

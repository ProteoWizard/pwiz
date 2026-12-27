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
using pwiz.Common.SystemUtil.Caching;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Find;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The iRT Retention Time Prediction tutorial, as TestTutorial's IrtTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone, on the tutorial's mzML files, up to the regression of the calibrated
    /// calculator (p. 2-9): the standard document's two runs imported, an iRT calculator created and its standard
    /// calibrated from the results, the iRT values pasted from their definition, and the regression of each
    /// replicate against it. The calculator is added through the predictor's editor, Add in its calculator list,
    /// rather than the Prediction tab's Calculator button, which has no text for a user, or a test, to find it by;
    /// the predictor named for the calculator that button makes is made there too. The regression is checked against
    /// the snapshot the regression graph draws, its outliers in the graph. No verb reads the peak the chromatogram
    /// graph marks, so the peaks are checked against the document's results. The method is not named TestIrtTutorial because
    /// TestRunner requires test names to be unique.
    /// </summary>
    [TestClass]
    public class IrtTutorialTest : AbstractTutorialAppTest
    {
        private const string LIST_BOX = "ListBox";
        // The legend's name for the points a regression leaves out
        private const string OUTLIERS = "Outliers";
        private const string MZML = ".mzML";
        private const int IMPORT_WAIT_MILLIS = 5 * 60 * 1000;
        private const string IRT_CALC_NAME = "iRT-C18";
        private const string IRT_PREDICTOR_NAME = "iRT-C18";
        private const string STANDARD_NAME = "Biognosys (30 min cal)";
        private const string GRID_STANDARD = "gridViewStandard";
        private const string GRID_LIBRARY = "gridViewLibrary";
        private const string FIND_RESULTS = "FindResultsForm";
        private const string ALSO_SEARCH_FOR = "Also search for";
        private const string SHOW_ADVANCED = "Show Advanced >>";
        private const string UNSCHED_HUMAN1_FILEROOT = "A_D110907_SiRT_HELA_11_nsMRM_150selected_1_30min-5-35";
        private const string UNSCHED_HUMAN2_FILEROOT = "A_D110907_SiRT_HELA_11_nsMRM_150selected_2_30min-5-35";
        private const string UNSCHED_90MIN_FILEROOT = "A_D110913_SiRT_HELA_11_nsMRM_150selected_90min-5-40_TRID2215_01";
        private const string SCHED_90MIN_FILEROOT = "A_D110913_SiRT_HELA_11_sMRM_150selected_90min-5-40_SIMPLE";
        private const int PEPTIDE_COUNT = 11, TRANSITION_COUNT = 33;
        // The iRT values grids show, which is all a user, or a test, can read of them
        private const double DISPLAY_TOLERANCE = 0.005;

        [TestMethod]
        public void TestIrtTutorialPortable()
        {
            TutorialName = "iRT";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/iRTMzml.zip" };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath)
        {
            return TestFilesDirs[0].GetTestPath(Path.Combine(@"iRTMzml", relativePath));
        }

        protected override void DoTest()
        {
            ImportCalibrationRuns();
            var listTimes = CheckPeakTimes();
            CreateCalculator(listTimes);
            CheckRegressions();
            CreateHumanDocument();
            EditPredictor();
            ExportCalibrationLists();
            ImportHumanCalibrationRuns();
            FindUnintegratedTransitions();
            AddHumanIrtValues();
            Recalibrate90MinuteGradient();
            CompareSchedulingWindows();
            ExportScheduledList();
            ImportScheduledRun();
            ReviewPredictedPeak();
            AddLibraryIrtValues();
            InspectYeastDocument();
            AddYeastResults();
        }

        // Load raw files for iRT calculator calibration, p. 2: the standard document's two runs, each a replicate
        // named for the end of its name, the five last characters of the suffix the runs share kept
        private void ImportCalibrationRuns()
        {
            App.OpenDocument(GetTestPath("iRT-C18 Standard.sky"));
            WaitForDocumentLoaded();
            App.SaveDocument(GetTestPath("iRT-C18 Calibrate.sky"));

            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            Completed(importResults.SetValue("Add single-injection replicates in files", true.ToString()));
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", GetTestPath(string.Empty)));
            Completed(openDataSource.ClickButton("Open"));
            var runs = new[] { UNSCHED_HUMAN1_FILEROOT + MZML, UNSCHED_HUMAN2_FILEROOT + MZML };
            CollectionAssert.IsSubsetOf(runs, openDataSource.GetOptions(LIST_BOX));
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            var importResultsName = OpenedNext(openDataSource.ClickButton("Open"), "ImportResultsNameDlg");
            TakeScreenshot(importResultsName, 1);
            string suffix = importResultsName.GetValue("Common suffix");
            Completed(importResultsName.SetValue("Common suffix", suffix.Substring(suffix.Length - 5)));
            importResultsName.DismissWithAcceptButton();
            WaitForCondition(() => App.Document.Settings.HasResults &&
                                   App.Document.Settings.MeasuredResults.Chromatograms.Count == 2,
                IMPORT_WAIT_MILLIS, @"Expecting a replicate for each run");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);

            var document = App.Document;
            string unschedHuman1Name = UNSCHED_HUMAN1_FILEROOT.Substring(41, 7);
            string unschedHuman2Name = UNSCHED_HUMAN2_FILEROOT.Substring(41, 7);
            CollectionAssert.AreEqual(new[] { unschedHuman1Name, unschedHuman2Name },
                document.Settings.MeasuredResults.Chromatograms.Select(chromatograms => chromatograms.Name).ToArray());
            AssertEx.IsDocumentState(document, null, 1, PEPTIDE_COUNT, PEPTIDE_COUNT, TRANSITION_COUNT);
            AssertResult.IsDocumentResultsState(document, unschedHuman1Name, PEPTIDE_COUNT, PEPTIDE_COUNT, 0, TRANSITION_COUNT, 0);
            AssertResult.IsDocumentResultsState(document, unschedHuman2Name, PEPTIDE_COUNT, PEPTIDE_COUNT, 0, TRANSITION_COUNT, 0);
        }

        // The peaks of the two runs, p. 3-5: the first peptide's best peaks at 11.3 and 11.2 minutes, and each
        // peptide's two peaks within 0.2 minutes of each other. The WinForms test reads the times from the
        // chromatogram graph's best peak markers; these are the times of the peaks the markers mark.
        private List<double> CheckPeakTimes()
        {
            var document = App.Document;
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Peptide Comparison")));
            TakeScreenshot(App.OpenWindows.Single(window => window.FormId.StartsWith(@"GraphSummary:Retention Times")), 2, 582, 400);
            Completed(App.OpenWindows.Single(window => window.FormId.StartsWith(@"GraphSummary:Retention Times")).DismissWithCancelButton());
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Replicate Comparison")));
            App.SelectedPath = document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            TakeScreenshot(App.MainWindow, 3, 1086, 650);
            // As the WinForms test's GraphSummary.CurveCount and Categories: 3 curves, over the 2 replicates
            var rtCurves = App.OpenWindows.Single(window => window.FormId.StartsWith(@"GraphSummary:Retention Times"))
                .GetGraphPanes().SelectMany(pane => pane.Curves).ToList();
            Assert.AreEqual(3, rtCurves.Count, string.Join(@", ", rtCurves.Select(curve => curve.Label)));
            foreach (var curve in rtCurves)
                Assert.AreEqual(2, curve.X.Count, curve.Label);
            var firstTimes = PeakTimes(document.Peptides.First());
            Assert.AreEqual(11.3, firstTimes[0], 0.05);
            Assert.AreEqual(11.2, firstTimes[1], 0.05);

            var listTimes = new List<double>();
            foreach (var nodePep in document.Peptides)
            {
                var times = PeakTimes(nodePep);
                Assert.AreEqual(2, times.Length);
                Assert.AreEqual(times[0], times[1], 0.2, nodePep.Peptide.Sequence);
                listTimes.Add((times[0] + times[1]) / 2);
            }
            return listTimes;
        }

        // The time of the peak of each replicate, as the chromatogram graph marks it the best peak
        private static double[] PeakTimes(PeptideDocNode nodePep)
        {
            var nodeGroup = nodePep.TransitionGroups.Single();
            return Enumerable.Range(0, nodeGroup.Results.Count)
                .Select(i => (double)nodeGroup.Results[i].Single(chromInfo => chromInfo.OptimizationStep == 0).RetentionTime.Value)
                .ToArray();
        }

        // Calibrate a calculator, p. 6-8: a new iRT calculator with a new database, its standard calibrated from
        // the results with the second and last peptides by retention time fixed at 0 and 100, then its iRT values
        // replaced with those of the iRT-C18 definition
        private void CreateCalculator(List<double> listTimes)
        {
            string irtCalcPath = GetTestPath(IRT_CALC_NAME + IrtDb.EXT);
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Prediction"));
            var editRT = Opened(peptideSettings.SetValue("Retention time predictor", @"<Add...>"), "EditRTDlg");
            var editIrtCalc = Opened(editRT.SetValue("Calculator", @"<Add...>"), "EditIrtCalcDlg");
            Completed(editIrtCalc.SetValue("Name", IRT_CALC_NAME));
            var createDb = Opened(editIrtCalc.ClickButton("Create..."), "Dialog:");
            Completed(createDb.SetValue("File name", irtCalcPath));
            Completed(createDb.DismissWithAcceptButton());
            WaitForCondition(() => File.Exists(irtCalcPath), message: @"Expecting " + irtCalcPath);
            Assert.AreEqual(irtCalcPath, editIrtCalc.GetValue("iRT database"));

            var calibrate = Opened(editIrtCalc.ClickButton("Calibrate..."), "CalibrateIrtDlg");
            Completed(calibrate.SetValue("Name", STANDARD_NAME));
            Completed(calibrate.ClickButton("Use Results"));
            var calibrationRows = Rows(calibrate);
            Assert.AreEqual(PEPTIDE_COUNT, calibrationRows.Length);
            // The fixed points are chosen among the peptides in order of retention time
            var minPeptides = calibrate.GetOptions("Min fixed peptide");
            Assert.AreEqual(PEPTIDE_COUNT, minPeptides.Length);
            Completed(calibrate.SetValue("Min fixed peptide", minPeptides[1]));
            Completed(calibrate.SetValue("Max fixed peptide", calibrate.GetOptions("Max fixed peptide")[10]));
            calibrationRows = Rows(calibrate);
            int timeColumn = ColumnIndex(calibrate, null, "Retention time (min)");
            for (int i = 0; i < PEPTIDE_COUNT; i++)
                Assert.AreEqual(listTimes[i], ParseDouble(calibrationRows[i][timeColumn]), 0.2);
            TakeScreenshot(calibrate, 4);
            Completed(calibrate.DismissWithAcceptButton());

            // Check iRT values and update to defined values, p. 7-8
            string irtDefText = ExcelTestUtil.GetExcelFileText(GetTestPath("iRT definition.xlsx"), "iRT-C18", 2, true);
            var standardIrts = StandardIrts(editIrtCalc);
            Assert.AreEqual(PEPTIDE_COUNT, standardIrts.Length);
            Assert.AreEqual(0, standardIrts[1], DISPLAY_TOLERANCE);
            Assert.AreEqual(100, standardIrts[10], DISPLAY_TOLERANCE);
            CheckIrtStandardPeptides(standardIrts, irtDefText, 6);
            TakeScreenshot(editIrtCalc, 5);

            Completed(editIrtCalc.SetCurrentCellAddress(GRID_STANDARD, 0, 0));
            Completed(editIrtCalc.SetGridText(GRID_STANDARD, irtDefText));
            standardIrts = StandardIrts(editIrtCalc);
            Assert.AreEqual(PEPTIDE_COUNT, standardIrts.Length);
            Assert.AreEqual(0, standardIrts[1], DISPLAY_TOLERANCE);
            Assert.AreEqual(100, standardIrts[10], DISPLAY_TOLERANCE);
            CheckIrtStandardPeptides(standardIrts, irtDefText, DISPLAY_TOLERANCE);
            Completed(editIrtCalc.DismissWithAcceptButton());

            // The predictor the Calculator button would make, named for the calculator, with Skyline's window
            Completed(editRT.SetValue("Name", IRT_PREDICTOR_NAME));
            Assert.AreEqual(IRT_CALC_NAME, editRT.GetValue("Calculator"));
            Assert.AreEqual(true.ToString(), editRT.GetValue("Auto-calculate regression"));
            Completed(editRT.SetValue("Time window", ImportPeptideSearch.DEFAULT_RT_WINDOW.ToString(CultureInfo.CurrentCulture)));
            Completed(editRT.DismissWithAcceptButton());
            Assert.AreEqual(IRT_PREDICTOR_NAME, peptideSettings.GetValue("Retention time predictor"));
            Completed(peptideSettings.DismissWithAcceptButton());

            var prediction = App.Document.Settings.PeptideSettings.Prediction.RetentionTime;
            Assert.IsNotNull(prediction);
            Assert.AreEqual(IRT_PREDICTOR_NAME, prediction.Name);
            Assert.AreEqual(IRT_CALC_NAME, prediction.Calculator.Name);
            // The values saved, exactly as the WinForms test checks them in the calculator's editor
            var savedStandards = IrtDb.GetIrtDb(irtCalcPath).ReadPeptides().Where(peptide => peptide.Standard).ToArray();
            Assert.AreEqual(PEPTIDE_COUNT, savedStandards.Length);
            Assert.AreEqual(0, savedStandards[1].Irt, 0.001);
            Assert.AreEqual(100, savedStandards[10].Irt, 0.005);
            CheckIrtStandardPeptides(savedStandards.Select(peptide => peptide.Irt).ToArray(), irtDefText, 0.00001);
            CollectionAssert.AreEqual(DefinitionTargets(irtDefText), savedStandards.Select(peptide => peptide.ModifiedTarget.Sequence).ToArray());
        }

        // The iRT values of the standards grid, in its order
        private static double[] StandardIrts(IUiWindow editIrtCalc)
        {
            int irtColumn = ColumnIndex(editIrtCalc, GRID_STANDARD, "iRT Value");
            return Rows(editIrtCalc, GRID_STANDARD).Where(row => row.Length > irtColumn && row[0].Length > 0)
                .Select(row => ParseDouble(row[irtColumn])).ToArray();
        }

        private static int ColumnIndex(IUiWindow window, string gridId, string header)
        {
            int column = Header(window, gridId).ToList().IndexOf(header);
            Assert.IsTrue(column >= 0, @"No column {0} in {1}", header, string.Join(@", ", Header(window, gridId)));
            return column;
        }

        private static double ParseDouble(string text)
        {
            return double.Parse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture);
        }

        // As the WinForms test's CheckIrtStandardPeptides: each value within the threshold of its definition, in order
        private static void CheckIrtStandardPeptides(double[] irts, string irtDefText, double threshold)
        {
            var definitions = irtDefText.Split(new[] { "\r\n", "\n" }, System.StringSplitOptions.RemoveEmptyEntries)
                .Select(line => double.Parse(line.Split(TextUtil.SEPARATOR_TSV)[1], CultureInfo.CurrentCulture)).ToArray();
            for (int i = 0; i < definitions.Length; i++)
                Assert.AreEqual(irts[i], definitions[i], threshold);
        }

        private static string[] DefinitionTargets(string irtDefText)
        {
            return irtDefText.Split(new[] { "\r\n", "\n" }, System.StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(TextUtil.SEPARATOR_TSV)[0]).ToArray();
        }

        // Inspect RT regression graph, p. 9: the regression of the replicates' average, then each replicate's
        private void CheckRegressions()
        {
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Regression", "Score To Run")));
            WaitForCondition(() => App.OpenWindows.Any(IsRegressionGraph), message: @"Expecting the regression graph");
            TakeScreenshot(App.OpenWindows.Single(IsRegressionGraph), 6, 612, 402);
            VerifyRTRegression(-1, 0.15, 15.09, 0.9991);
            App.SelectedResultsIndex = 0;
            VerifyRTRegression(0, 0.15, 15.15, 0.9991);
            App.SelectedResultsIndex = 1;
            VerifyRTRegression(1, 0.15, 15.04, 0.9991);
            App.SaveDocument(GetTestPath("iRT-C18 Calibrate.sky"));
        }

        // Create a document containing human and standard peptides, p. 10: the standard document added after the
        // first protein of the human one, with File > Import > Document; p. 11: its heavy precursors removed
        private void CreateHumanDocument()
        {
            App.OpenDocument(GetTestPath("iRT Human.sky"));
            WaitForDocumentLoaded();
            App.SelectedPath = new IdentityPath(App.Document.MoleculeGroups.First().Id);
            var openDialog = Opened(App.ClickMainMenuItem("File > Import > Document..."), "Dialog:");
            Completed(openDialog.SetValue("File name", GetTestPath("iRT-C18 Standard.sky")));
            Completed(openDialog.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.PeptideTransitionCount == 1231, message: @"Expecting the standard document's targets");
            WaitForDocumentLoaded();
            var selected = App.Document.FindNode(App.SelectedPath) as PeptideGroupDocNode;
            Assert.IsNotNull(selected, App.SelectedPath.ToString());
            Assert.AreEqual("iRT-C18 Standard Peptides", selected.Name);
            TakeScreenshot(App.OpenWindows.First(window => window.FormId.StartsWith(@"SequenceTreeForm")), 7, 294, 451);
            App.SaveDocument(GetTestPath("iRT Human+Standard.sky"));
            App.SaveDocument(GetTestPath("iRT Human+Standard Calibrate.sky"));

            var refine = Opened(App.ClickMainMenuItem("Refine > Advanced..."), "RefineDlg");
            Completed(refine.SetValue("Remove label type", IsotopeLabelType.HEAVY_NAME));
            Completed(refine.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.PeptideTransitionCount != 1231, message: @"Expecting the heavy precursors removed");
            Assert.AreEqual(632, App.Document.PeptideTransitionCount);
        }

        // Create auto-calculate regression RT predictor, p. 11: the iRT-C18 predictor, auto-calculated, in a 5 minute window
        private void EditPredictor()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Prediction"));
            Completed(peptideSettings.SetValue("Retention time predictor", IRT_PREDICTOR_NAME));
            var editRT = Opened(peptideSettings.SetValue("Retention time predictor", @"<Edit current...>"), "EditRTDlg");
            Assert.AreEqual(IRT_PREDICTOR_NAME, editRT.GetValue("Name"));
            Assert.AreEqual(IRT_CALC_NAME, editRT.GetValue("Calculator"));
            Completed(editRT.SetValue("Auto-calculate regression", true.ToString()));
            Completed(editRT.SetValue("Time window", 5.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(editRT, 8);
            Completed(editRT.DismissWithAcceptButton());
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.Settings.PeptideSettings.Prediction.RetentionTime?.Name == IRT_PREDICTOR_NAME,
                message: @"Expecting the predictor in the document");
            WaitForDocumentLoaded();
            var predictor = App.Document.Settings.PeptideSettings.Prediction.RetentionTime;
            Assert.IsTrue(predictor.IsAutoCalculated);
            Assert.AreEqual(5, predictor.TimeWindow);
            Assert.AreEqual(IRT_CALC_NAME, predictor.Calculator.Name);
        }

        // Export unscheduled transition list, p. 12: lists of at most 335 transitions, proteins ignored
        private void ExportCalibrationLists()
        {
            const string calibrateBasename = "iRT Human+Standard Calibrate";
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Multiple methods", true.ToString()));
            Completed(exportDlg.SetValue("Ignore proteins", true.ToString()));
            Completed(exportDlg.SetValue("Max transitions per sample injection", 335.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(exportDlg, 9);
            string lastPath = GetTestPath(calibrateBasename + "_0002.csv");
            var saveDialog = OpenedNext(exportDlg.ClickButton("OK"), "Dialog");
            Completed(saveDialog.SetValue("File name", GetTestPath(calibrateBasename + TextUtil.EXT_CSV)));
            Completed(saveDialog.DismissWithAcceptButton());
            WaitForCondition(() => File.Exists(lastPath), message: @"Expecting " + lastPath);
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId == exportDlg.FormId),
                message: @"Expecting the export dialog to close");
            Assert.AreEqual(332, File.ReadAllLines(GetTestPath(calibrateBasename + "_0001.csv")).Length);
            Assert.AreEqual(333, File.ReadAllLines(lastPath).Length);
        }

        // Import human peptide calibration results, p. 13: both runs in one replicate, the regression against the
        // calculator, which has values for the standard peptides alone
        private void ImportHumanCalibrationRuns()
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            Completed(importResults.SetValue("Add one new replicate", true.ToString()));
            Completed(importResults.SetValue("Name", Resources.ImportResultsDlg_DefaultNewName_Default_Name));
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", GetTestPath(string.Empty)));
            Completed(openDataSource.ClickButton("Open"));
            var runs = new[] { UNSCHED_HUMAN1_FILEROOT + MZML, UNSCHED_HUMAN2_FILEROOT + MZML };
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            openDataSource.ClickButton("Open");
            WaitForCondition(() => App.Document.Settings.HasResults &&
                                   App.Document.Settings.MeasuredResults.Chromatograms.Sum(chromatograms => chromatograms.FileCount) == 2,
                IMPORT_WAIT_MILLIS, @"Expecting both runs in one replicate");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            Assert.AreEqual(Resources.ImportResultsDlg_DefaultNewName_Default_Name,
                App.Document.Settings.MeasuredResults.Chromatograms.Single().Name);

            var regression = App.OpenWindows.Single(IsRegressionGraph);
            Completed(regression.ClickMenuItem(null, TreePath("Calculator", IRT_CALC_NAME)));
            TakeRegressionScreenshot(regression, 10, 612, 426);
            VerifyRTRegression(-1, 0.15, 15.09, 0.9991);
            Assert.AreEqual(11, App.Document.PeptideCount - OutlierCount(regression));
        }

        // Find all unintegrated transitions, p. 14-15: 6 of them, each without a peak; then Integrate All
        private void FindUnintegratedTransitions()
        {
            var find = Shown(() => App.ClickMainMenuItem("Edit > Find..."), "FindNodeDlg");
            Completed(find.SetValue("Find what", string.Empty));
            if (find.GetControls().Any(control => control.Path?.Text == SHOW_ADVANCED))
                Completed(find.ClickButton(SHOW_ADVANCED));
            Completed(find.CheckItem(ALSO_SEARCH_FOR, FindResources.UnintegratedTransitionFinder_DisplayName_Unintegrated_transitions, true));
            TakeScreenshot(find, 11);
            Completed(find.ClickButton("Find All"));
            Completed(find.DismissWithButton("Close"));
            var findResults = FindWindow(FIND_RESULTS);
            var matches = findResults.GetOptions(LIST_BOX);
            Assert.AreEqual(6, matches.Length);
            TakeScreenshot(findResults, 12);

            Completed(App.ClickMainMenuItem("View > Transitions > All"));
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));

            // Review peaks with missing transitions, p. 16: Enter on each match goes to its transition, which has
            // no peak in the replicate shown
            Assert.AreEqual(matches.Length, matches.Distinct().Count(), string.Join(@" | ", matches));
            for (int i = 0; i < matches.Length; i++)
            {
                Completed(findResults.SetValue(LIST_BOX, matches[i]));
                Completed(findResults.SendKeyStroke(LIST_BOX, @"Enter"));
                var document = App.Document;
                var transitionPath = App.SelectedPath;
                var transition = document.FindNode(transitionPath) as TransitionDocNode;
                Assert.IsNotNull(transition, @"Expecting a transition selected for " + matches[i]);
                Assert.AreEqual((float?)0, transition.GetPeakCountRatio(App.SelectedResultsIndex,
                    document.Settings.TransitionSettings.Integration.IsIntegrateAll), matches[i]);
                // The first and second of the examples the tutorial shows
                if (i == 1 || i == 2)
                    TakeChromatogramScreenshot(12 + i, 376, 320);
                if (i == 3)
                {
                    // New peak picking picks the correct peak
                    var precursor = (TransitionGroupDocNode)document.FindNode(transitionPath.Parent);
                    var bestPeak = precursor.Results[App.SelectedResultsIndex].Single().RetentionTime;
                    Assert.IsNotNull(bestPeak);
                    Assert.AreEqual(19.8, bestPeak.Value, 0.05);
                }
            }

            Assert.IsFalse(App.Document.Settings.TransitionSettings.Integration.IsIntegrateAll);
            Completed(App.ClickMainMenuItem("Settings > Integrate All"));
            Assert.IsTrue(App.Document.Settings.TransitionSettings.Integration.IsIntegrateAll);
            findResults.DismissWithCancelButton();
            WaitForDocumentLoaded();
        }

        // Calculate new iRT values for human peptides, p. 18: Add Results in the calculator the regression graph
        // uses, 148 new peptides from both runs, the standards not recalibrated to them; p. 19: the regression with them
        private void AddHumanIrtValues()
        {
            var regression = App.OpenWindows.Single(IsRegressionGraph);
            var editIrtCalc = Opened(regression.ClickMenuItem(null, TreePath("Calculator", "Edit Current...")), "EditIrtCalcDlg");
            Assert.AreEqual(0, Rows(editIrtCalc, GRID_LIBRARY).Length);
            Completed(editIrtCalc.ClickButton("Add..."));
            var addPeptides = Opened(editIrtCalc.ClickMenuItem("Add...", "Add Results..."), "AddIrtPeptidesDlg");
            TakeScreenshot(addPeptides, 15);
            // As the WinForms test's PeptidesCount, RunsConvertedCount and RunsFailedCount, as the dialog tells them
            var texts = addPeptides.GetTexts();
            AssertTextShown(texts, @"148 new peptides will be added");
            AssertTextShown(texts, @"2 runs were successfully converted");
            Assert.IsFalse(texts.Any(text => text.Contains(@"not converted")), string.Join(@" | ", texts));
            var runs = Rows(addPeptides, "dataGridView");
            Assert.AreEqual(2, runs.Length);
            foreach (var run in runs)
                Assert.AreEqual(Resources.AddIrtPeptidesDlg_AddIrtPeptidesDlg_Success, run.Last());
            var recalibrate = OpenedNext(addPeptides.DismissWithAcceptButton(), "MultiButtonMsgDlg");
            // No, as the WinForms test's Btn1Click answers it: the second of Yes, No and Cancel
            Completed(recalibrate.DismissWithButton("No"));
            Assert.AreEqual(148, Rows(editIrtCalc, GRID_LIBRARY).Length);
            TakeScreenshot(editIrtCalc, 16);
            var docBefore = App.Document;
            Completed(editIrtCalc.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(docBefore, App.Document), message: @"Expecting the predictor's calculator updated");
            WaitForDocumentLoaded();

            Assert.AreEqual(148, IrtDb.GetIrtDb(GetTestPath(IRT_CALC_NAME + IrtDb.EXT)).ReadPeptides().Count(peptide => !peptide.Standard));
            TakeRegressionScreenshot(regression, 17, 612, 426);
            VerifyRTRegression(-1, 0.15, 15.09, 0.99985);
            Assert.AreEqual(0, OutlierCount(regression));
            App.SaveDocument(GetTestPath("iRT Human+Standard Calibrate.sky"));
        }

        // Recalibrate method to 90-minute gradient, p. 20: the human document with its standards, NSAQ... deleted,
        // the predictor using measured times in a 5 minute window; p. 19: the unscheduled 90-minute run imported,
        // its regression against the calculator, all but the standards outliers
        private void Recalibrate90MinuteGradient()
        {
            App.OpenDocument(GetTestPath("iRT Human+Standard.sky"));
            WaitForDocumentLoaded();
            var find = Shown(() => App.ClickMainMenuItem("Edit > Find..."), "FindNodeDlg");
            // The Find form remembers Unintegrated transitions from p. 14, which would find a transition first
            Completed(find.CheckItem(ALSO_SEARCH_FOR, FindResources.UnintegratedTransitionFinder_DisplayName_Unintegrated_transitions, false));
            Completed(find.SetValue("Find what", "NSAQ"));
            Completed(find.ClickButton("Find Next"));
            Completed(find.DismissWithButton("Close"));
            var selected = App.Document.FindNode(App.SelectedPath) as PeptideDocNode;
            Assert.IsNotNull(selected, App.SelectedPath.ToString());
            StringAssert.StartsWith(selected.Peptide.Sequence, "NSAQ");
            int peptideCount = App.Document.PeptideCount;
            Completed(App.ClickMainMenuItem("Edit > Delete"));
            Assert.AreEqual(peptideCount - 1, App.Document.PeptideCount);

            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Prediction"));
            Completed(peptideSettings.SetValue("Retention time predictor", IRT_PREDICTOR_NAME));
            Completed(peptideSettings.SetValue("Use measured retention times when present", true.ToString()));
            Completed(peptideSettings.SetValue("Time window", 5.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(peptideSettings, 18);
            Completed(peptideSettings.DismissWithAcceptButton());
            var prediction = App.Document.Settings.PeptideSettings.Prediction;
            Assert.AreEqual(IRT_PREDICTOR_NAME, prediction.RetentionTime?.Name);
            Assert.IsTrue(prediction.UseMeasuredRTs);
            Assert.AreEqual(5, prediction.MeasuredRTWindow);

            ImportSingleRun(UNSCHED_90MIN_FILEROOT);
            var regression = ShowRegressionGraph();
            VerifyRTRegression(-1, 0.40, 24.77, 0.9998);
            Assert.AreEqual(147, OutlierCount(regression));
            TakeRegressionScreenshot(regression, 19, 612, 426);
        }

        // Check scheduling graph, p. 20: the transitions measured at once with windows of 2, 5 and 10 minutes
        private void CompareSchedulingWindows()
        {
            Completed(App.ClickMainMenuItem("View > Retention Times > Scheduling"));
            var scheduling = App.OpenWindows.Single(window => window.FormId.StartsWith(@"GraphSummary:") && window.FormId.Contains(@"Scheduling"));
            var windows = new[] { 2, 5, 10 };
            var properties = Opened(scheduling.ClickMenuItem(null, "Properties..."), "SchedulingGraphPropertyDlg");
            Completed(properties.SetValue("Time windows", string.Join(@",", windows)));
            Completed(properties.DismissWithAcceptButton());
            WaitForCondition(() => scheduling.GetGraphPanes().Single().Curves.Count == windows.Length,
                message: @"Expecting a curve for each time window");
            TakeScreenshot(scheduling, 20, 612, 402);
            Completed(scheduling.DismissWithCancelButton());
        }

        private void TakeChromatogramScreenshot(int number, int width, int height)
        {
            var replicateName = App.Document.Settings.MeasuredResults.Chromatograms[App.SelectedResultsIndex].Name;
            TakeScreenshot(ShowReplicateChromatogram(replicateName), number, width, height);
        }

        // Export new 90-minute scheduled transition list, p. 22: one scheduled list of at most 265 concurrent transitions
        private void ExportScheduledList()
        {
            const string scheduledBasename = "iRT Human+Standard";
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Multiple methods", true.ToString()));
            Completed(exportDlg.SetValue("Method type", ExportMethodType.Scheduled.GetLocalizedString()));
            Completed(exportDlg.SetValue("Max concurrent transitions", 265.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(exportDlg, 21);
            string firstPath = GetTestPath(scheduledBasename + "_0001.csv");
            var saveDialog = OpenedNext(exportDlg.ClickButton("OK"), "Dialog");
            Completed(saveDialog.SetValue("File name", GetTestPath(scheduledBasename + TextUtil.EXT_CSV)));
            Completed(saveDialog.DismissWithAcceptButton());
            WaitForCondition(() => File.Exists(firstPath), message: @"Expecting " + firstPath);
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId == exportDlg.FormId),
                message: @"Expecting the export dialog to close");
            Assert.AreEqual(1223, File.ReadAllLines(firstPath).Length);
            Assert.IsFalse(File.Exists(GetTestPath(scheduledBasename + "_0002.csv")));
        }

        // Import scheduled data, p. 23: the unscheduled run removed, the scheduled one imported; p. 24: its regression,
        // then with a threshold of 0.998; p. 25: the 2 outliers it leaves out removed, and the residuals shown
        private void ImportScheduledRun()
        {
            var manageResults = Opened(App.ClickMainMenuItem("Edit > Manage Results..."), "ManageResultsDlg");
            Completed(manageResults.ClickButton("Remove All"));
            Completed(manageResults.DismissWithAcceptButton());
            WaitForCondition(() => !App.Document.Settings.HasResults, message: @"Expecting the replicates removed");
            App.SaveDocument(GetTestPath("iRT Human+Standard.sky"));
            ImportSingleRun(SCHED_90MIN_FILEROOT);

            var regression = ShowRegressionGraph();
            VerifyRTRegression(-1, 0.358, 25.920, 0.91606);
            TakeRegressionScreenshot(regression, 22, 612, 402);
            Assert.AreEqual(0, OutlierCount(regression));

            var threshold = Opened(regression.ClickMenuItem(null, "Set Threshold..."), "RegressionRTThresholdDlg");
            Completed(threshold.SetValue("Threshold", 0.998.ToString(CultureInfo.CurrentCulture)));
            Completed(threshold.DismissWithAcceptButton());
            Assert.AreEqual(2, OutlierCount(regression));
            VerifyRTRegression(-1, 0.393, 24.85, 0.9989);
            TakeRegressionScreenshot(regression, 23, 612, 402);

            int peptideCount = App.Document.PeptideCount;
            Completed(regression.ClickMenuItem(null, "Remove Outliers"));
            Assert.AreEqual(peptideCount - 2, App.Document.PeptideCount);
            Completed(regression.ClickMenuItem(null, "Plot > Residuals"));
            VerifyRTRegression(-1, 0.393, 24.85, 0.9989);
            Assert.AreEqual(0, OutlierCount(regression));
            TakeRegressionScreenshot(regression, 24, 612, 402);
            Completed(regression.ClickMenuItem(null, "Plot > Correlation"));
        }

        // Review a peak and its predicted retention time, p. 26: DATNVGDEGGFAPNILENK's best peak at 47.3 minutes,
        // predicted at 47.6. The WinForms test reads both from the chromatogram graph; no verb reads the peak the
        // graph marks, so the peak is the document's, and the prediction is the one the graph draws, of the
        // document's predictor for the peptide in the run.
        private void ReviewPredictedPeak()
        {
            FindTarget("DATNVG");
            var document = App.Document;
            var nodePep = document.FindNode(App.SelectedPath) as PeptideDocNode;
            Assert.IsNotNull(nodePep, App.SelectedPath.ToString());
            var bestPeak = nodePep.TransitionGroups.First().Results[0].Single().RetentionTime;
            Assert.IsNotNull(bestPeak);
            Assert.AreEqual(47.3, bestPeak.Value, 0.05);
            var settings = document.Settings;
            var modSeq = settings.GetModifiedSequence(nodePep.SourceUnmodifiedTarget, IsotopeLabelType.light, nodePep.ExplicitMods);
            var fileId = settings.MeasuredResults.Chromatograms[0].MSDataFileInfos[0].FileId;
            var predictedRT = settings.PeptideSettings.Prediction.RetentionTime.GetRetentionTime(modSeq, fileId);
            Assert.IsTrue(predictedRT.HasValue);
            Assert.AreEqual(47.6, predictedRT.Value, 0.05);
            TakeChromatogramScreenshot(25, 428, 497);
        }

        // Import retention times from a spectral library, p. 31: the yeast library's peptides added to the calculator,
        // 558 new, its one run converted, 3 already there from peaks kept, the standards not recalibrated: 706 in all
        private void AddLibraryIrtValues()
        {
            var regression = ShowRegressionGraph();
            var editIrtCalc = Opened(regression.ClickMenuItem(null, TreePath("Calculator", "Edit Current...")), "EditIrtCalcDlg");
            // The 148 human peptides of p. 18
            Assert.AreEqual(148, Rows(editIrtCalc, GRID_LIBRARY).Length);
            Completed(editIrtCalc.ClickButton("Add..."));
            var addLibrary = Opened(editIrtCalc.ClickMenuItem("Add...", "Add Spectral Library..."), "AddIrtSpectralLibrary");
            Completed(addLibrary.SetValue("A spectral library file", true.ToString()));
            Completed(addLibrary.SetValue("File path", GetTestPath(Path.Combine("Yeast+Standard", "Yeast_iRT_C18_0_00001.blib"))));
            TakeScreenshot(addLibrary, 26);
            var addPeptides = OpenedNext(addLibrary.DismissWithAcceptButton(), "AddIrtPeptidesDlg");
            // As the WinForms test's PeptidesCount, RunsConvertedCount and KeepPeptidesCount, as the dialog tells them
            var texts = addPeptides.GetTexts();
            AssertTextShown(texts, @"558 new peptides will be added");
            // Libraries now convert through internal alignment to single RT scale
            AssertTextShown(texts, @"1 run was successfully converted");
            AssertTextShown(texts, @"3 peptide iRT values calculated from chromatogram peaks will be kept");
            TakeScreenshot(addPeptides, 27);
            var recalibrate = OpenedNext(addPeptides.DismissWithAcceptButton(), "MultiButtonMsgDlg");
            Completed(recalibrate.DismissWithButton("No"));
            Assert.AreEqual(706, Rows(editIrtCalc, GRID_LIBRARY).Length);
            CommitIrtCalc(editIrtCalc);
        }

        // Inspect MS1 filtered Skyline file created from library DDA data, p. 32: the yeast document's regression
        // against the calculator, and its first peptide's best peaks in the two runs. The WinForms test also checks
        // the times of the MS/MS IDs the chromatogram graphs mark, which no verb reads.
        private void InspectYeastDocument()
        {
            App.OpenDocument(GetTestPath(Path.Combine("Yeast+Standard", "Yeast+Standard (refined) - 2min.sky")));
            WaitForDocumentLoaded();
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            var regression = ShowRegressionGraph();
            VerifyRTRegression(-1, 0.3, 19.37, 0.9998);
            var nodePep = App.Document.Molecules.First();
            Assert.AreEqual(37.6, BestPeakTime(nodePep, "Velos_2011_1110_RJ_16"), 0.05);
            Assert.AreEqual(37.4, BestPeakTime(nodePep, "Velos_2011_1110_RJ_14"), 0.05);
            TakeScreenshot(App.MainWindow, 28, 1236, 653);
            TakeCoverScreenshot();
        }

        private double BestPeakTime(PeptideDocNode nodePep, string replicateName)
        {
            Assert.IsTrue(App.Document.Settings.MeasuredResults.TryGetChromatogramSet(replicateName, out _, out int replicateIndex), replicateName);
            var retentionTime = nodePep.TransitionGroups.First().Results[replicateIndex].Single().RetentionTime;
            Assert.IsNotNull(retentionTime, replicateName);
            return retentionTime.Value;
        }

        // Add results and verify add dialog counts, p. 33: the yeast document's two runs, no new peptides, 558 values
        // from MS/MS scans replaced with values from peaks, 3 already there; the standards not recalibrated
        private void AddYeastResults()
        {
            var regression = ShowRegressionGraph();
            var editIrtCalc = Opened(regression.ClickMenuItem(null, TreePath("Calculator", "Edit Current...")), "EditIrtCalcDlg");
            // The 706 peptides of p. 31
            Assert.AreEqual(706, Rows(editIrtCalc, GRID_LIBRARY).Length);
            Completed(editIrtCalc.ClickButton("Add..."));
            var addPeptides = Opened(editIrtCalc.ClickMenuItem("Add...", "Add Results..."), "AddIrtPeptidesDlg");
            // As the WinForms test's PeptidesCount, RunsConvertedCount, OverwritePeptidesCount and ExistingPeptidesCount
            var texts = addPeptides.GetTexts();
            AssertTextShown(texts, @"No new peptides will be added");
            AssertTextShown(texts, @"2 runs were successfully converted");
            AssertTextShown(texts, @"558 peptide iRT values calculated from MS/MS scans will be replaced");
            AssertTextShown(texts, @"3 peptides already have values in the library");
            TakeScreenshot(addPeptides, 29);
            var recalibrate = OpenedNext(addPeptides.DismissWithAcceptButton(), "MultiButtonMsgDlg");
            Completed(recalibrate.DismissWithButton("No"));
            // As the WinForms test, OK alone: the yeast document's predictor does not change with the calculator
            Completed(editIrtCalc.DismissWithAcceptButton());
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId == editIrtCalc.FormId),
                message: @"Expecting the calculator's editor to close");
            // No new peptides: the database still has the 706 of p. 31
            Assert.AreEqual(706, IrtDb.GetIrtDb(GetTestPath(IRT_CALC_NAME + IrtDb.EXT)).ReadPeptides().Count(peptide => !peptide.Standard));
            App.SaveDocument(GetTestPath(Path.Combine("Yeast+Standard", "Yeast+Standard (refined) - 2min.sky")));
        }

        // As the WinForms test's CommitIrtCalcChange: OK in the calculator's editor, which updates the document's predictor
        private void CommitIrtCalc(IUiWindow editIrtCalc)
        {
            var docBefore = App.Document;
            Completed(editIrtCalc.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(docBefore, App.Document), message: @"Expecting the predictor's calculator updated");
            WaitForDocumentLoaded();
        }

        // A run imported as a new replicate named for it, as the WinForms test's ImportNewResults of one file
        private void ImportSingleRun(string fileRoot)
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            Completed(importResults.SetValue("Add single-injection replicates in files", true.ToString()));
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", GetTestPath(string.Empty)));
            Completed(openDataSource.ClickButton("Open"));
            Completed(openDataSource.SetValue(LIST_BOX, fileRoot + MZML));
            openDataSource.ClickButton("Open");
            WaitForCondition(() => App.Document.Settings.HasResults &&
                                   App.Document.Settings.MeasuredResults.Chromatograms.Any(chromatograms => chromatograms.Name == fileRoot),
                IMPORT_WAIT_MILLIS, @"Expecting a replicate for " + fileRoot);
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
        }

        // View > Retention Times > Regression > Score To Run, shown or brought forward
        private IUiWindow ShowRegressionGraph()
        {
            if (!App.OpenWindows.Any(IsRegressionGraph))
                Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Regression", "Score To Run")));
            WaitForCondition(() => App.OpenWindows.Any(IsRegressionGraph), message: @"Expecting the regression graph");
            return App.OpenWindows.Single(IsRegressionGraph);
        }

        // The graphs of runs just imported open in front of it
        private void TakeRegressionScreenshot(IUiWindow regression, int number, int width, int height)
        {
            if (IsTakingScreenshots)
                Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Regression", "Score To Run")));
            TakeScreenshot(regression, number, width, height);
        }

        private static void AssertTextShown(IList<string> texts, string expected)
        {
            Assert.IsTrue(texts.Any(text => text.Contains(expected)), @"Expecting ""{0}"" among: {1}", expected, string.Join(@" | ", texts));
        }

        // As the WinForms test's RTGraphController.Outliers: the points the regression graph draws as its outliers,
        // which it leaves out of the legend when there are none
        private static int OutlierCount(IUiWindow regression)
        {
            return regression.GetGraphPanes().Single().CurvesLabeled(OUTLIERS).Sum(curve => curve.X.Count);
        }

        private static bool IsRegressionGraph(IUiWindow window)
        {
            return window.FormId.StartsWith(@"GraphSummary:") && window.FormId.Contains(@"Score To Run");
        }

        // As the WinForms test's VerifyRTRegression, of the regression the graph computes to draw it, for a replicate
        // or, with -1, the average of the replicates
        private void VerifyRTRegression(int replicateIndex, double slope, double intercept, double r)
        {
            var settings = new RetentionTimeRegressionSettings(App.Document, replicateIndex, -1, false,
                Settings.Default.RTResidualRThreshold, Settings.Default.RTRefinePeptides, PointsTypeRT.targets,
                RegressionMethodRT.linear, Settings.Default.RtCalculatorOption, false);
            var snapshot = RetentionTimeRegressionGraphData.ComputeSnapshot(settings,
                new ProductionMonitor(System.Threading.CancellationToken.None, _ => { }));
            // The refined regression, which is the one through all the points when refinement leaves none out
            var regression = snapshot.RegressionRefined ?? snapshot.RegressionAll;
            var statistics = snapshot.StatisticsRefined ?? snapshot.StatisticsAll;
            Assert.IsNotNull(regression, @"No regression of replicate {0}, calculator {1}, {2} points",
                replicateIndex, Settings.Default.RTCalculatorName, snapshot.AllPoints.Count);
            var regressionRT = (RegressionLineElement)regression.Conversion;
            Assert.AreEqual(slope, regressionRT.Slope, 0.005);
            Assert.AreEqual(intercept, regressionRT.Intercept, 0.005);
            Assert.AreEqual(r, statistics.R, 0.00005);
        }
    }
}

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
using SkylineTool;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Small Molecule Method Development and Collision Energy Optimization tutorial, as TestTutorial's
    /// SmallMolMethodDevCEOptTutorialTest walks it, through <see cref="ISkylineApp"/> alone: the pasted transition
    /// list, the Waters settings, the unscheduled runs renamed for their gradients, the scheduled transition list
    /// from the 5 minute run, the scheduled runs renamed as calibration standards, the quantification settings
    /// and calibration curve, the collision energy optimization lists and their replicate, and the list exported
    /// with the best collision energies. The Waters method export, which needs MassLynx, is left out. The method is not named
    /// TestSmallMolMethodDevCEOptTutorial because TestRunner requires test names to be unique.
    /// </summary>
    [TestClass]
    public class SmallMolMethodDevCEOptTutorialTest : AbstractTutorialAppTest
    {
        private const string COLLISION_ENERGY = "Collision energy";
        private const string WATERS_XEVO = "Waters Xevo";
        private const string CE_OPTIMIZATION = "CE Optimization";
        private const string QUANT_UNITS = "ratio to heavy";
        // The list of files in the data source dialog, and of replicates in Manage Results, ListViews in WinForms
        private const string LIST_BOX = "ListBox";
        private const string MZML = ".mzML";
        private const int IMPORT_WAIT_MILLIS = 10 * 60 * 1000;
        private const int SMALL_WIDTH = 736, SMALL_HEIGHT = 546;
        private const int WINDOW_WIDTH = 1040, WINDOW_HEIGHT = 603;
        private const int LARGE_WIDTH = 1586, LARGE_HEIGHT = 953;

        private static readonly string[] GRADIENT_NAMES = { "2 min", "5 min" };
        private static readonly string[] STANDARD_NAMES = { "1:1_1", "1:1_2", "2:1_2", "1:2_2" };
        private static readonly double[] STANDARD_CONCENTRATIONS = { 1, 1, 2, 0.5 };

        [TestMethod]
        public void TestSmallMolMethodDevCEOptTutorialPortable()
        {
            TutorialName = "SmallMoleculeMethodDevCEOpt";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/SmallMolMethodCE_mzML.zip" };
            RunSkylineAppTest();
        }

        private IUiWindow MainWindow => App.OpenWindows.First(window => window.FormId.StartsWith(@"SkylineWindow"));

        private string DataFolder => Path.Combine(TestFilesDirs[0].FullPath, @"SmallMolMethodCE_mzML");

        private string GetTestPath(string fileName) => Path.Combine(DataFolder, fileName);

        // The box of the Insert Transition List form, which says how to paste into it
        private string TransitionListText => UiName == UI_WINFORMS ? "TextBox" : "Press Ctrl-V to paste here.";

        private IList<ChromatogramSet> Chromatograms => App.Document.Settings.HasResults
            ? (IList<ChromatogramSet>)App.Document.Settings.MeasuredResults.Chromatograms
            : new ChromatogramSet[0];

        private string[] ReplicateNames => Chromatograms.Select(chromatogramSet => chromatogramSet.Name).ToArray();

        protected override void DoTest()
        {
            App.NewDocument();
            App.ModeUI = SrmDocument.DOCUMENT_TYPE.small_molecules;
            InsertTransitionList();
            ChangeTransitionSettings();
            App.SaveDocument(GetTestPath(@"EnergyMet.sky"));
            ReviewTransitionListExport();
            ImportUnscheduledReplicates();
            RenameGradientReplicates();
            SetTimeWindow();
            ExportScheduledList();
            ImportScheduledReplicates();
            RenameStandardReplicates();
            SetStandardConcentrations();
            ChangeQuantificationSettings();
            ShowCalibrationCurve();
            ChangeCollisionEnergySteps();
            ExportOptimizationLists();
            ImportOptimizationReplicate();
            VerifyOptimizationSteps();
            ExportOptimizedList();
        }

        // Inserting a Transition List, p. 5: the transition list, with its column headers, pasted
        private void InsertTransitionList()
        {
            var document = App.Document;
            string transitionList = File.ReadAllText(GetTestPath(@"Energy_TransitionList.csv"))
                .Replace(',', TextUtil.CsvSeparator);
            var insertDialog = Opened(App.ClickMainMenuItem("Edit > Insert > Transition List..."), "InsertTransitionListDlg");
            var columnSelect = OpenedNext(insertDialog.SetValue(TransitionListText, transitionList), "ImportTransitionListColumnSelectDlg");
            TakeScreenshot(columnSelect, 1);
            Completed(columnSelect.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition list to be inserted");

            var docTargets = App.Document;
            AssertEx.IsDocumentState(docTargets, null, 3, 18, 36, 36);
            Assert.IsFalse(docTargets.MoleculeTransitions.Any(transition => transition.Transition.IsPrecursor()));
            TakeScreenshot(MainWindow, 2, SMALL_WIDTH, SMALL_HEIGHT);
        }

        // p. 6: the Waters collision energy, and molecules that lose a proton
        private void ChangeTransitionSettings()
        {
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Prediction"));
            Completed(transitionSettings.SetValue(COLLISION_ENERGY, WATERS_XEVO));
            TakeScreenshot(transitionSettings, 3);
            Completed(transitionSettings.ClickButton("Filter"));
            Completed(transitionSettings.SetValue("Precursor adducts", Adduct.M_MINUS.AdductFormula));
            Completed(transitionSettings.SetValue("Fragment adducts", Adduct.M_MINUS.AdductFormula));
            TakeScreenshot(transitionSettings, 4);
            Completed(transitionSettings.DismissWithAcceptButton());

            var settings = App.Document.Settings.TransitionSettings;
            Assert.AreEqual(WATERS_XEVO, settings.Prediction.CollisionEnergy.Name);
            CollectionAssert.AreEqual(new[] { Adduct.M_MINUS }, settings.Filter.SmallMoleculePrecursorAdducts.ToArray());
            CollectionAssert.AreEqual(new[] { Adduct.M_MINUS }, settings.Filter.SmallMoleculeFragmentAdducts.ToArray());
            CollectionAssert.AreEqual(new[] { IonType.custom }, settings.Filter.SmallMoleculeIonTypes.ToArray());
        }

        // Exporting a Transition List, p. 7: the 2 minute method for the Waters instrument, looked at and cancelled.
        // The method export before it needs MassLynx, which the tutorial says to skip without.
        private void ReviewTransitionListExport()
        {
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Instrument type", ExportInstrumentType.WATERS));
            Completed(exportDlg.SetValue("Method type", ExportMethodType.Standard.GetLocalizedString()));
            Completed(exportDlg.SetValue("Run duration (min)", 2.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(exportDlg, 6);
            Completed(exportDlg.DismissWithCancelButton());
        }

        /// <summary>
        /// Opens the runs of a folder of the data in File > Import > Results, each run its own replicate, and
        /// returns the name dialog that offers to shorten their names.
        /// </summary>
        private IUiWindow ImportReplicatePerRun(string folder, int runCount, bool isFirst)
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            Completed(importResults.SetValue("Add single-injection replicates in files", true.ToString()));
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", GetTestPath(folder)));
            Completed(openDataSource.ClickButton("Open"));
            var runs = openDataSource.GetOptions(LIST_BOX).Where(name => name.EndsWith(MZML)).ToList();
            Assert.AreEqual(runCount, runs.Count);
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            if (isFirst)
                TakeScreenshot(openDataSource, 7);
            return OpenedNext(openDataSource.ClickButton("Open"), "ImportResultsNameDlg");
        }

        private void WaitForImport(int fileCount)
        {
            WaitForCondition(() => App.Document.Settings.HasResults &&
                                   Chromatograms.Sum(chromatogramSet => chromatogramSet.FileCount) == fileCount,
                IMPORT_WAIT_MILLIS, @"Expecting " + fileCount + @" files of results");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
        }

        // Importing Data, p. 8: the runs of the 2 and 5 minute gradients, named by what their file names do not share
        private void ImportUnscheduledReplicates()
        {
            var importResultsName = ImportReplicatePerRun(@"Unscheduled", 2, true);
            Completed(importResultsName.SetValue("Remove", true.ToString()));
            TakeScreenshot(importResultsName, 8);
            importResultsName.DismissWithAcceptButton();
            WaitForImport(2);
            CollectionAssert.AreEqual(new[] { @"1", @"2" }, ReplicateNames);
            var document = App.Document;
            foreach (var chromatogramSet in Chromatograms)
                AssertResult.IsDocumentResultsState(document, chromatogramSet.Name, 18, 18, 18, 18, 18);
            SelectMoleculeList();
            if (IsTakingScreenshots)
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
            TakeScreenshot(MainWindow, 9, SMALL_WIDTH, SMALL_HEIGHT);
        }

        private void SelectMoleculeList()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.MoleculeGroups, 0);
        }

        // Comparing Peak Areas and Resolution, p. 11: the two gradients beside the summary graphs, then both zoomed in
        // on the same minute
        private void CompareGradients()
        {
            if (!IsTakingScreenshots)
                return;
            TakeScreenshot(MainWindow, 11, SMALL_WIDTH, SMALL_HEIGHT);
            var chromatogram = App.OpenWindows.First(window => window.FormId.StartsWith(@"GraphChromatogram:"));
            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Replicate Comparison")));
            Completed(peakAreas.DockBeside(chromatogram.FormId, "Right"));
            Completed(RetentionTimes.DockBeside(peakAreas.FormId, "Bottom"));
            Completed(App.ClickMainMenuItem("View > Arrange Graphs > Tiled"));
            TakeScreenshot(MainWindow, 12, WINDOW_WIDTH, WINDOW_HEIGHT);
            foreach (var graph in App.OpenWindows.Where(window => window.FormId.StartsWith(@"GraphChromatogram:")).ToList())
                Completed(graph.ZoomGraphX(0.8, 1.8));
            TakeScreenshot(MainWindow, 13, WINDOW_WIDTH, WINDOW_HEIGHT);
        }

        private IUiWindow RetentionTimes => App.OpenWindows.Single(window => window.FormId.StartsWith(@"GraphSummary:Retention Times"));

        /// <summary>
        /// Renames replicates in Edit > Manage Results, each of <paramref name="renames"/> an old name and its new
        /// one, after removing those named in <paramref name="removed"/>, and waits for the document to change.
        /// </summary>
        private void ManageReplicates(IEnumerable<string> removed, IEnumerable<KeyValuePair<string, string>> renames,
            Action<IUiWindow> onRemoving = null, Action<IUiWindow> onRenaming = null, Action<IUiWindow> onRenamed = null)
        {
            var document = App.Document;
            var manageResults = Opened(App.ClickMainMenuItem("Edit > Manage Results..."), "ManageResultsDlg");
            foreach (var name in removed)
            {
                Completed(manageResults.SetValue(LIST_BOX, name));
                onRemoving?.Invoke(manageResults);
                Completed(manageResults.ClickButton("Remove"));
            }
            foreach (var rename in renames)
            {
                Completed(manageResults.SetValue(LIST_BOX, rename.Key));
                var renameDlg = Opened(manageResults.ClickButton("Rename..."), "RenameResultDlg");
                Completed(renameDlg.SetValue("Name", rename.Value));
                onRenaming?.Invoke(renameDlg);
                onRenaming = null;
                Completed(renameDlg.DismissWithAcceptButton());
            }
            onRenamed?.Invoke(manageResults);
            Completed(manageResults.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the replicates to change");
        }

        // p. 9: the replicates named for the gradient of each run
        private void RenameGradientReplicates()
        {
            ManageReplicates(new string[0], ReplicateNames.Zip(GRADIENT_NAMES, (oldName, newName) => new KeyValuePair<string, string>(oldName, newName)),
                onRenaming: renameDlg => TakeScreenshot(renameDlg, 10));
            CollectionAssert.AreEqual(GRADIENT_NAMES, ReplicateNames);
            CompareGradients();
        }

        // Creating a Scheduled Transition List, p. 11: a window of 1 minute around each measured retention time
        private void SetTimeWindow()
        {
            var moleculeSettings = Opened(App.ClickMainMenuItem("Settings > Molecule Settings..."), "PeptideSettingsUI");
            Completed(moleculeSettings.ClickButton("Prediction"));
            Completed(moleculeSettings.SetValue("Time window", 1.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(moleculeSettings, 14);
            Completed(moleculeSettings.DismissWithAcceptButton());
            var prediction = App.Document.Settings.PeptideSettings.Prediction;
            Assert.IsTrue(prediction.UseMeasuredRTs);
            Assert.AreEqual(1, prediction.MeasuredRTWindow);
        }

        /// <summary>
        /// Chooses the file of the save dialog an export dialog opens, and waits for the export dialog to close,
        /// which it does once it has written its lists.
        /// </summary>
        private void SaveExport(IUiWindow dialog, IUiWindow exportDlg, string path)
        {
            var saveDialog = OpenedNext(dialog.DismissWithAcceptButton(), "Dialog");
            Completed(saveDialog.SetValue("File name", path));
            Completed(saveDialog.DismissWithAcceptButton());
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId == exportDlg.FormId),
                message: @"Expecting the export dialog to close");
        }

        // A transition list's lines, the header and a line for each transition of the document
        private void AssertTransitionList(string path)
        {
            Assert.IsTrue(File.Exists(path), path);
            Assert.AreEqual(App.Document.MoleculeTransitionCount + 1, File.ReadAllLines(path).Length, path);
        }

        // p. 12: the scheduled list for the Waters instrument, timed by the 5 minute run
        private void ExportScheduledList()
        {
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Instrument type", ExportInstrumentType.WATERS));
            Completed(exportDlg.SetValue("Single method", true.ToString()));
            Completed(exportDlg.SetValue("Method type", ExportMethodType.Scheduled.GetLocalizedString()));
            Completed(exportDlg.SetValue("Optimizing", ExportOptimize.NONE));
            TakeScreenshot(exportDlg, 15);
            var schedulingOptions = Opened(exportDlg.ClickButton("OK"), "SchedulingOptionsDlg");
            Completed(schedulingOptions.SetValue("Use values from a single data set", true.ToString()));
            Completed(schedulingOptions.SetValue("Replicate", GRADIENT_NAMES[1]));
            TakeScreenshot(schedulingOptions, 16);
            string path = GetTestPath(@"EnergyMet_5minutes_scheduled.csv");
            SaveExport(schedulingOptions, exportDlg, path);
            AssertTransitionList(path);
        }

        // Importing the scheduled runs, p. 13: the three runs, keeping the names of their files
        private void ImportScheduledReplicates()
        {
            var importResultsName = ImportReplicatePerRun(@"Scheduled", 3, false);
            Completed(importResultsName.SetValue("Do not remove", true.ToString()));
            TakeScreenshot(importResultsName, 17);
            importResultsName.DismissWithAcceptButton();
            WaitForImport(5);
            Assert.AreEqual(5, Chromatograms.Count);
        }

        // p. 14: the 2 minute replicate removed, and the others named for the ratios of their standards
        private void RenameStandardReplicates()
        {
            var oldNames = ReplicateNames.Skip(1).ToArray();
            ManageReplicates(new[] { GRADIENT_NAMES[0] },
                oldNames.Zip(STANDARD_NAMES, (oldName, newName) => new KeyValuePair<string, string>(oldName, newName)),
                manageResults => TakeScreenshot(manageResults, 18), null, manageResults => TakeScreenshot(manageResults, 19));
            CollectionAssert.AreEqual(STANDARD_NAMES, ReplicateNames);
            // The first molecule has its light and heavy precursors, whose ratio the standards calibrate
            Assert.AreEqual(2, App.Document.Molecules.First().TransitionGroupCount);
            if (!IsTakingScreenshots)
                return;
            Completed(App.ClickMainMenuItem("View > Arrange Graphs > Tabbed"));
            ShowReplicateChromatogram(STANDARD_NAMES[0]);
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > None"));
            // The transitions of both precursors of Acetyl-CoA in view
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Transitions, 0);
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Transitions, 1);
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            TakeScreenshot(MainWindow, 20, WINDOW_WIDTH, WINDOW_HEIGHT);
        }

        // Assessing Linearity, p. 16: every replicate a standard, with the concentration of its ratio
        private void SetStandardConcentrations()
        {
            var document = App.Document;
            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem("Reports", Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates));
            WaitForCondition(() => DocumentGrid.FormId.EndsWith(@": " + Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates),
                message: @"Expecting the Replicates report");
            var header = Header(DocumentGrid);
            int replicateColumn = System.Array.IndexOf(header, ColumnCaptions.Replicate);
            int sampleTypeColumn = System.Array.IndexOf(header, ColumnCaptions.SampleType);
            Assert.AreEqual(sampleTypeColumn + 1, System.Array.IndexOf(header, ColumnCaptions.AnalyteConcentration));
            CollectionAssert.AreEqual(STANDARD_NAMES, Rows(DocumentGrid).Select(row => row[replicateColumn]).ToArray());
            Completed(DocumentGrid.SetCurrentCellAddress(null, sampleTypeColumn, 0));
            Completed(DocumentGrid.SetGridText(null, TextUtil.LineSeparate(STANDARD_CONCENTRATIONS.Select(concentration =>
                TabSeparate(SampleType.STANDARD.ToString(), concentration.ToString(CultureInfo.CurrentCulture))))));
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the sample types to change");
            TakeScreenshot(DocumentGrid, 21, 420, 222);
            Completed(DocumentGrid.DismissWithCancelButton());

            var chromatograms = Chromatograms;
            for (int i = 0; i < chromatograms.Count; i++)
            {
                Assert.AreEqual(SampleType.STANDARD, chromatograms[i].SampleType, chromatograms[i].Name);
                Assert.AreEqual(STANDARD_CONCENTRATIONS[i], chromatograms[i].AnalyteConcentration, chromatograms[i].Name);
            }
        }

        // p. 17: a linear fit of the ratios to the heavy molecules
        private void ChangeQuantificationSettings()
        {
            NormalizationMethod normalizationMethod = new NormalizationMethod.RatioToLabel(IsotopeLabelType.heavy);
            var moleculeSettings = Opened(App.ClickMainMenuItem("Settings > Molecule Settings..."), "PeptideSettingsUI");
            Completed(moleculeSettings.ClickButton("Quantification"));
            Completed(moleculeSettings.SetValue("Regression fit", RegressionFit.LINEAR.ToString()));
            Completed(moleculeSettings.SetValue("Normalization method", normalizationMethod.ToString()));
            Completed(moleculeSettings.SetValue("Units", QUANT_UNITS));
            TakeScreenshot(moleculeSettings, 22);
            Completed(moleculeSettings.DismissWithAcceptButton());

            var quantification = App.Document.Settings.PeptideSettings.Quantification;
            Assert.AreEqual(RegressionFit.LINEAR, quantification.RegressionFit);
            Assert.AreEqual(normalizationMethod, quantification.NormalizationMethod);
            Assert.AreEqual(QUANT_UNITS, quantification.Units);
        }

        // p. 18: the calibration curve of the first molecule
        private void ShowCalibrationCurve()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            Completed(App.ClickMainMenuItem("View > Calibration Curve"));
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(@"CalibrationForm")),
                message: @"Expecting the calibration curve");
            var graphData = CalibrationGraphData.Create(App.Document, App.SelectedPath, App.SelectedResultsIndex,
                Settings.Default.CalibrationCurveOptions);
            Assert.IsNull(graphData.Error, graphData.Error);
            var calibration = FindWindow("CalibrationForm");
            TakeScreenshot(calibration, 23, 549, 432);
            if (IsTakingScreenshots)
                Completed(calibration.DismissWithCancelButton());
        }

        // Collision Energy Optimization, p. 19: steps of 2 volts, 5 each side of the predicted collision energy, and
        // the optimized values of each transition used when there are some
        private void ChangeCollisionEnergySteps()
        {
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Prediction"));
            var editCE = Opened(transitionSettings.SetValue(COLLISION_ENERGY, @"<Edit current...>"), "EditCEDlg");
            Completed(editCE.SetValue("Step size", 2.ToString(CultureInfo.CurrentCulture)));
            Completed(editCE.SetValue("Step count", 5.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(editCE, 24);
            Completed(editCE.DismissWithAcceptButton());
            Completed(transitionSettings.SetValue("Use optimization values when present", true.ToString()));
            Completed(transitionSettings.SetValue("Optimize by", OptimizedMethodType.Transition.GetLocalizedString()));
            TakeScreenshot(transitionSettings, 25);
            Completed(transitionSettings.DismissWithAcceptButton());

            var prediction = App.Document.Settings.TransitionSettings.Prediction;
            Assert.AreEqual(WATERS_XEVO, prediction.CollisionEnergy.Name);
            Assert.AreEqual(2, prediction.CollisionEnergy.StepSize);
            Assert.AreEqual(5, prediction.CollisionEnergy.StepCount);
            Assert.AreEqual(OptimizedMethodType.Transition, prediction.OptimizedMethodType);
        }

        // p. 20: the scheduled lists, at most 100 transitions each, every transition at its 11 collision energies
        private void ExportOptimizationLists()
        {
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Instrument type", ExportInstrumentType.WATERS));
            Completed(exportDlg.SetValue("Multiple methods", true.ToString()));
            // The small molecule interface calls the proteins molecule lists
            string ignoreProteins = Helpers.PeptideToMoleculeTextMapper.Translate("Ignore proteins", SrmDocument.DOCUMENT_TYPE.small_molecules);
            Completed(exportDlg.SetValue(ignoreProteins, true.ToString()));
            Completed(exportDlg.SetValue("Method type", ExportMethodType.Scheduled.GetLocalizedString()));
            // A scheduled method limits the transitions measured at once
            Completed(exportDlg.SetValue("Max concurrent transitions", 100.ToString(CultureInfo.CurrentCulture)));
            Completed(exportDlg.SetValue("Optimizing", ExportOptimize.CE));
            TakeScreenshot(exportDlg, 26);
            var schedulingOptions = Opened(exportDlg.ClickButton("OK"), "SchedulingOptionsDlg");
            Completed(schedulingOptions.SetValue("Use values from a single data set", true.ToString()));
            Completed(schedulingOptions.SetValue("Replicate", STANDARD_NAMES.Last()));
            TakeScreenshot(schedulingOptions, 27);
            SaveExport(schedulingOptions, exportDlg, GetTestPath(@"EnergyMet_5minutes_ceopt.csv"));
            AssertOptimizationLists(Directory.GetFiles(DataFolder, @"EnergyMet_5minutes_ceopt_*.csv"));
            App.SaveDocument(GetTestPath(@"EnergyMet.sky"));
        }

        /// <summary>
        /// The lists hold every transition of the document, each at no more than the 11 collision energies of
        /// its steps and none of them zero or less, which Skyline leaves out of an optimization list. The WinForms
        /// test checks nothing of what it exports.
        /// </summary>
        private void AssertOptimizationLists(IList<string> lists)
        {
            Assert.AreNotEqual(0, lists.Count);
            var transitions = new Dictionary<string, int>();
            foreach (var path in lists)
            {
                var lines = File.ReadAllLines(path);
                var header = lines[0].Split(TextUtil.SEPARATOR_CSV);
                int nameColumn = System.Array.IndexOf(header, @"compound.name");
                int labelColumn = System.Array.IndexOf(header, @"label_type");
                // The product m/z of each step differs in its last decimal place, so a transition is known by its ion
                int ionColumn = System.Array.IndexOf(header, @"ion_name");
                int ceColumn = System.Array.IndexOf(header, @"collision_energy");
                Assert.IsTrue(nameColumn >= 0 && labelColumn >= 0 && ionColumn >= 0 && ceColumn >= 0, path);
                foreach (var columns in lines.Skip(1).Select(line => line.Split(TextUtil.SEPARATOR_CSV)))
                {
                    Assert.IsTrue(double.Parse(columns[ceColumn], CultureInfo.InvariantCulture) > 0, path);
                    string transition = string.Join(@"/", columns[nameColumn], columns[labelColumn], columns[ionColumn]);
                    transitions[transition] = transitions.TryGetValue(transition, out int count) ? count + 1 : 1;
                }
            }
            Assert.AreEqual(App.Document.MoleculeTransitionCount, transitions.Count);
            Assert.IsTrue(transitions.Values.All(count => count <= 11));
        }

        // Importing the optimization runs, p. 21: the five runs as one replicate, acquired to optimize collision energy
        private void ImportOptimizationReplicate()
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            Completed(importResults.SetValue("Add one new replicate", true.ToString()));
            Completed(importResults.SetValue("Name", CE_OPTIMIZATION));
            Completed(importResults.SetValue("Optimizing", ExportOptimize.CE));
            TakeScreenshot(importResults, 28);
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", GetTestPath(CE_OPTIMIZATION)));
            Completed(openDataSource.ClickButton("Open"));
            var runs = openDataSource.GetOptions(LIST_BOX).Where(name => name.EndsWith(MZML)).ToList();
            Assert.AreEqual(5, runs.Count);
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            TakeScreenshot(openDataSource, 29);
            openDataSource.ClickButton("Open");
            WaitForImport(4 + 5);

            var chromatograms = Chromatograms;
            Assert.AreEqual(CE_OPTIMIZATION, chromatograms.Last().Name);
            Assert.IsInstanceOfType(chromatograms.Last().OptimizationFunction, typeof(CollisionEnergyRegression));
            if (IsTakingScreenshots)
                ShowReplicateChromatogram(CE_OPTIMIZATION);
            TakeScreenshot(MainWindow, 30, WINDOW_WIDTH, WINDOW_HEIGHT);
            Completed(App.ClickMainMenuItem("View > Transitions > Single"));
            Assert.AreEqual(TransitionDisplay.Single.ToPersistedString(), Settings.Default.ShowTransitionGraphs);
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            ShowPeakAreaReplicateComparison();
            if (!IsTakingScreenshots)
                return;
            Completed(RetentionTimes.DismissWithCancelButton());
            Completed(App.ClickMainMenuItem("View > Transitions > Split Graph"));
            TakeScreenshot(MainWindow, 31, LARGE_WIDTH, LARGE_HEIGHT);
            Completed(ShowPeakAreaReplicateComparison().ClickMenuItem(null, "Legend"));
            TakeScreenshot(MainWindow, 32, LARGE_WIDTH, LARGE_HEIGHT);
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 6);
            TakeScreenshot(MainWindow, 33, LARGE_WIDTH, LARGE_HEIGHT);
            TakeCoverScreenshot();
            // As the graphs are to be read
            Completed(ShowPeakAreaReplicateComparison().ClickMenuItem(null, "Legend"));
            Completed(App.ClickMainMenuItem("View > Transitions > Split Graph"));
        }

        // p. 22: the step with the largest peak of a precursor's transition, which for some molecules is not the
        // predicted collision energy, as the WinForms test's TestAsymmetricOptimization reads it from the graphs
        private void VerifyOptimizationSteps()
        {
            AssertBestStep(SrmDocument.Level.TransitionGroups, 1, 0.95, 0);
            AssertBestStep(SrmDocument.Level.TransitionGroups, 2, 0.99, 2);
            AssertBestStep(SrmDocument.Level.Transitions, 2, 0.99, 2);
            // Pentose-P, p. 23
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 6);
        }

        // As the WinForms test's TestSelectedAsymOpt: a curve per optimization step in the optimization replicate's
        // chromatogram graph and in the Peak Areas graph, named alike; the tallest chromatogram of each step goes with
        // the step's peak area in the optimization replicate, and both peak at the expected step
        private void AssertBestStep(SrmDocument.Level level, int index, double expectedMinCorr, int expectedStep)
        {
            App.SelectedPath = App.Document.GetPathTo((int)level, index);
            var chromCurves = LegendCurves(OptimizationChromatogramGraph());
            Assert.AreEqual(11, chromCurves.Count, CurveLabels(chromCurves));
            var areaCurves = LegendCurves(ShowPeakAreaReplicateComparison());
            Assert.AreEqual(chromCurves.Count, areaCurves.Count, CurveLabels(areaCurves));
            var chromIntensities = new List<double>();
            var areaIntensities = new List<double>();
            for (int i = 0; i < chromCurves.Count; i++)
            {
                Assert.AreEqual(chromCurves[i].Label, areaCurves[i].Label);
                chromIntensities.Add(ToIntensities(chromCurves[i].Y).Max());
                areaIntensities.Add(ToIntensities(areaCurves[i].Y).Last());
            }
            var statChrom = new Statistics(chromIntensities);
            var statArea = new Statistics(areaIntensities);
            double corr = statChrom.R(statArea);
            Assert.IsTrue(corr >= expectedMinCorr, @"Correlation between chromatogram and area intensities {0} expected to be >= {1}: {2}",
                corr, expectedMinCorr, string.Join(@", ", chromCurves.Select((curve, i) =>
                    string.Format(CultureInfo.CurrentCulture, @"{0} {1:F0}/{2:F0}", curve.Label, chromIntensities[i], areaIntensities[i]))));
            Assert.AreEqual(expectedStep, areaIntensities.IndexOf(statArea.Max()) - 5);
            Assert.AreEqual(expectedStep, chromIntensities.IndexOf(statChrom.Max()) - 5);
        }

        // The curves of a graph's first pane its legend names, as the WinForms test's CurveList holds them: the
        // chromatogram graph also draws curves the legend leaves out
        private static IList<GraphCurveInfo> LegendCurves(IUiWindow graph)
        {
            return graph.GetGraphPanes().First().Curves.Where(curve => curve.Label.Length > 0).ToList();
        }

        private static string CurveLabels(IEnumerable<GraphCurveInfo> curves)
        {
            return string.Join(@", ", curves.Select(curve => curve.Label));
        }

        // As the WinForms test's ToIntensities: no value is 0, and a curve with no points one 0
        private static IEnumerable<double> ToIntensities(IList<double> values)
        {
            if (values.Count == 0)
                return new[] { 0.0 };
            return values.Select(value => double.IsNaN(value) || value == double.MaxValue ? 0 : value);
        }

        // The chromatogram graph of the optimization replicate, the last the WinForms test reads, shown or brought
        // forward from View > Chromatograms
        private IUiWindow OptimizationChromatogramGraph()
        {
            Completed(App.ClickMainMenuItem(TreePath("View", "Chromatograms", CE_OPTIMIZATION)));
            var graphs = App.OpenWindows.Where(window => window.FormId.StartsWith(@"GraphChromatogram:") &&
                                                         window.FormId.EndsWith(CE_OPTIMIZATION)).ToList();
            Assert.AreEqual(1, graphs.Count, @"Expecting one chromatogram graph of {0} among {1}", CE_OPTIMIZATION,
                string.Join(@", ", App.OpenWindows.Select(window => window.FormId)));
            return graphs[0];
        }

        // Exporting the final list, p. 24: one scheduled list with the best collision energy of each transition
        private void ExportOptimizedList()
        {
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Instrument type", ExportInstrumentType.WATERS));
            Completed(exportDlg.SetValue("Single method", true.ToString()));
            Completed(exportDlg.SetValue("Method type", ExportMethodType.Scheduled.GetLocalizedString()));
            Completed(exportDlg.SetValue("Optimizing", ExportOptimize.NONE));
            TakeScreenshot(exportDlg, 34);
            var schedulingOptions = Opened(exportDlg.ClickButton("OK"), "SchedulingOptionsDlg");
            Completed(schedulingOptions.SetValue("Use values from a single data set", true.ToString()));
            Completed(schedulingOptions.SetValue("Replicate", CE_OPTIMIZATION));
            TakeScreenshot(schedulingOptions, 35);
            string path = GetTestPath(@"EnergyMet_5minutes_optimal.csv");
            SaveExport(schedulingOptions, exportDlg, path);
            AssertTransitionList(path);
        }
    }
}

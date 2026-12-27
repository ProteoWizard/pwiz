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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;
using SkylineTool;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Collision Energy Optimization tutorial, as TestTutorial's CEOptimizationTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone: the Thermo equation looked at in the collision energy list, the unscheduled
    /// transition list and its replicate, the optimization transition lists, the optimization replicate, the
    /// peptides removed, a new equation made from the results and its regression graph, and the list exported with
    /// the optimized values. The window layouts the WinForms test restores are left out. The method is not named
    /// TestCEOptimizationTutorial because TestRunner requires test names to be unique.
    /// </summary>
    [TestClass]
    public class CEOptimizationTutorialTest : AbstractTutorialAppTest
    {
        private const string UNSCHEDULED = "Unscheduled";
        private const string OPTIMIZE_CE = "Optimize CE";
        private const string NEW_EQUATION = "Thermo Vantage Tutorial";
        private const string COLLISION_ENERGY = "Collision energy";
        // The list of files in the data source dialog, a ListView in WinForms Skyline
        private const string LIST_BOX = "ListBox";
        private const int IMPORT_WAIT_MILLIS = 15 * 60 * 1000;

        [TestMethod]
        public void TestCEOptimizationTutorialPortable()
        {
            TutorialName = "OptimizeCE";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/OptimizeCEMzml.zip" };
            RunSkylineAppTest();
        }

        private IUiWindow MainWindow => App.OpenWindows.First(window => window.FormId.StartsWith(@"SkylineWindow"));

        private string DataFolder =>Path.Combine(TestFilesDirs[0].FullPath, @"OptimizeCEMzml");

        private string GetTestPath(string fileName) => Path.Combine(DataFolder, fileName);

        protected override void DoTest()
        {
            App.OpenDocument(GetTestPath(@"CE_Vantage_15mTorr.sky"));
            WaitForDocumentLoaded();
            ReviewThermoEquation();
            ExportUnscheduledList();
            ImportUnscheduledReplicate();
            ExportOptimizationLists();
            ImportOptimizationReplicate();
            RemovePeptides();
            CreateEquationFromResults();
            ExportOptimizedList();
        }

        // Deriving a New Linear Equation, p. 2: the Thermo equation in the collision energy list, left as it is
        private void ReviewThermoEquation()
        {
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Prediction"));
            var editList = Opened(transitionSettings.SetValue(COLLISION_ENERGY, @"<Edit list...>"), "EditListDlg");
            Completed(editList.SetValue(LIST_BOX, @"Thermo"));
            var editCE = Opened(editList.ClickButton("Edit..."), "EditCEDlg");
            TakeScreenshot(editCE, 1);
            AssertRegressionLines(editCE, new ChargeRegressionLine(2, 0.034, 3.314), new ChargeRegressionLine(3, 0.044, 3.314));
            Completed(editCE.DismissWithAcceptButton());
            Completed(editList.DismissWithCancelButton());
            Completed(transitionSettings.DismissWithCancelButton());
        }

        // The equation lines the editor's grid shows, as numbers, so that they do not depend on how either user
        // interface formats them
        private static void AssertRegressionLines(IUiWindow editCE, params ChargeRegressionLine[] expected)
        {
            var actual = Rows(editCE).Where(row => row.Any(cell => cell.Length > 0)).Select(row => new ChargeRegressionLine(
                int.Parse(row[0], CultureInfo.CurrentCulture),
                double.Parse(row[1], CultureInfo.CurrentCulture),
                double.Parse(row[2], CultureInfo.CurrentCulture))).ToArray();
            CollectionAssert.AreEqual(expected, actual);
        }

        // Measuring Retention Times for Method Scheduling, p. 3: one unscheduled transition list
        private void ExportUnscheduledList()
        {
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Instrument type", ExportInstrumentType.THERMO));
            Completed(exportDlg.SetValue("Single method", true.ToString()));
            Completed(exportDlg.SetValue("Optimizing", ExportOptimize.NONE));
            Completed(exportDlg.SetValue("Method type", ExportMethodType.Standard.GetLocalizedString()));
            TakeScreenshot(exportDlg, 2);
            string path = GetTestPath(@"CE_Vantage_15mTorr_unscheduled.csv");
            ExportTo(exportDlg, path, path);
            AssertTransitionList(path, 120, 6);
        }

        // Saves the transition lists the export dialog makes, the last at lastPath, and waits for the dialog to close
        private void ExportTo(IUiWindow exportDlg, string path, string lastPath)
        {
            var saveDialog = OpenedNext(exportDlg.ClickButton("OK"), "Dialog");
            Completed(saveDialog.SetValue("File name", path));
            Completed(saveDialog.DismissWithAcceptButton());
            WaitForCondition(() => File.Exists(lastPath), message: @"Expecting " + lastPath);
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId == exportDlg.FormId),
                message: @"Expecting the export dialog to close");
        }

        // A transition list's lines, and its columns, each line ending with a comma
        private static void AssertTransitionList(string path, int lineCount, int columnCount)
        {
            var lines = File.ReadAllLines(path);
            Assert.AreEqual(lineCount, lines.Length, path);
            Assert.AreEqual(columnCount + 1, lines[0].Split(TextUtil.SEPARATOR_CSV).Length, path);
        }

        // p. 3: the unscheduled run imported as one new replicate
        private void ImportUnscheduledReplicate()
        {
            ImportRuns(UNSCHEDULED, null, new[] { @"CE_Vantage_15mTorr_unscheduled.mzML" });
            WaitForImport(1);
            var document = App.Document;
            Assert.AreEqual(@"7/27/30/120", DocumentCounts);
            var chromatograms = document.Settings.MeasuredResults.Chromatograms;
            Assert.AreEqual(1, chromatograms.Count);
            Assert.AreEqual(UNSCHEDULED, chromatograms[0].Name);
            Assert.IsNull(chromatograms[0].OptimizationFunction);
            App.SelectedPath = document.GetPathTo((int)SrmDocument.Level.MoleculeGroups, 0);
            TakeScreenshot(MainWindow, 3);
        }

        private string DocumentCounts
        {
            get
            {
                var document = App.Document;
                return string.Join(@"/", document.MoleculeGroupCount, document.MoleculeCount,
                    document.MoleculeTransitionGroupCount, document.MoleculeTransitionCount);
            }
        }

        /// <summary>
        /// Imports <paramref name="runs"/> from the data folder as one new replicate named <paramref name="name"/>,
        /// optimizing <paramref name="optimizing"/> when it is not null.
        /// </summary>
        private void ImportRuns(string name, string optimizing, IList<string> runs)
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            Completed(importResults.SetValue("Add one new replicate", true.ToString()));
            Completed(importResults.SetValue("Name", name));
            if (optimizing != null)
                Completed(importResults.SetValue("Optimizing", optimizing));
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", DataFolder));
            Completed(openDataSource.ClickButton("Open"));
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            openDataSource.ClickButton("Open");
        }

        private void WaitForImport(int fileCount)
        {
            WaitForCondition(() => App.Document.Settings.HasResults &&
                                   App.Document.Settings.MeasuredResults.Chromatograms
                                       .Sum(chromatograms => chromatograms.FileCount) == fileCount,
                IMPORT_WAIT_MILLIS, @"Expecting " + fileCount + @" files of results");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
        }

        // Creating Optimization Methods, p. 5: the scheduled method in lists of at most 110 transitions, each
        // precursor at 11 collision energies
        private void ExportOptimizationLists()
        {
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Instrument type", ExportInstrumentType.THERMO));
            Completed(exportDlg.SetValue("Multiple methods", true.ToString()));
            Completed(exportDlg.SetValue("Max transitions per sample injection", 110.ToString(CultureInfo.CurrentCulture)));
            Completed(exportDlg.SetValue("Ignore proteins", true.ToString()));
            Completed(exportDlg.SetValue("Optimizing", ExportOptimize.CE));
            Completed(exportDlg.SetValue("Method type", ExportMethodType.Scheduled.GetLocalizedString()));
            TakeScreenshot(exportDlg, 4);
            var lineCounts = new[] { 220, 220, 264, 308, 308 };
            ExportTo(exportDlg, GetTestPath(@"CE_Vantage_15mTorr.csv"), OptimizationListPath(lineCounts.Length));
            for (int i = 0; i < lineCounts.Length; i++)
                AssertTransitionList(OptimizationListPath(i + 1), lineCounts[i], 9);
            Assert.IsFalse(File.Exists(OptimizationListPath(lineCounts.Length + 1)));
            AssertCollisionEnergyCount(OptimizationListPath(1), 11);
        }

        private string OptimizationListPath(int index) =>
            GetTestPath(string.Format(CultureInfo.InvariantCulture, @"CE_Vantage_15mTorr_{0:D4}.csv", index));

        // Each precursor of a list, its first column, has the given number of collision energies, its third
        private static void AssertCollisionEnergyCount(string path, int count)
        {
            foreach (var precursor in File.ReadAllLines(path).Select(line => line.Split(TextUtil.SEPARATOR_CSV))
                         .GroupBy(columns => columns[0]))
            {
                Assert.AreEqual(count, precursor.Select(columns => columns[2]).Distinct().Count(), precursor.Key);
            }
        }

        // Analyze Optimization Data, p. 7: the five optimization runs imported as one replicate optimizing
        // collision energy, and the single transition of a peptide shown at each of its collision energies
        private void ImportOptimizationReplicate()
        {
            var runs = Enumerable.Range(1, 5)
                .Select(i => string.Format(CultureInfo.InvariantCulture, @"CE_Vantage_15mTorr_{0:D4}.mzML", i)).ToList();
            ImportRuns(OPTIMIZE_CE, ExportOptimize.CE, runs);
            WaitForImport(6);
            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            Assert.AreEqual(2, chromatograms.Count);
            Assert.AreEqual(OPTIMIZE_CE, chromatograms[1].Name);
            Assert.IsInstanceOfType(chromatograms[1].OptimizationFunction, typeof(CollisionEnergyRegression));

            Completed(App.ClickMainMenuItem("View > Transitions > Single"));
            Assert.AreEqual(TransitionDisplay.Single.ToPersistedString(), Settings.Default.ShowTransitionGraphs);
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            ShowPeakAreaReplicateComparison();
            SelectPeptide(@"IHGFDLAAINLQR");
            var peptide = (PeptideDocNode)App.Document.FindNode(App.SelectedPath);
            // Each transition has a peak at each of the 11 collision energies of the optimization replicate
            var transition = peptide.TransitionGroups.First().Transitions.First();
            Assert.AreEqual(11, transition.Results[1].Count(chromInfo => chromInfo.Area > 0));
            TakeScreenshot(MainWindow, 5);
            TakeCoverScreenshot();
        }

        private void SelectPeptide(string sequence)
        {
            var document = App.Document;
            int index = document.Molecules.ToList().FindIndex(peptide => peptide.Peptide.Sequence == sequence);
            Assert.IsTrue(index >= 0, sequence);
            App.SelectedPath = document.GetPathTo((int)SrmDocument.Level.Molecules, index);
            AssertPeptideSelected(sequence);
        }

        private void DeletePeptide(string sequence)
        {
            SelectPeptide(sequence);
            int peptideCount = App.Document.MoleculeCount;
            Completed(App.ClickMainMenuItem("Edit > Delete"));
            Assert.AreEqual(peptideCount - 1, App.Document.MoleculeCount);
        }

        // p. 8: the peptides with too little signal, or interference, removed, IDALNENK first shown normalized to
        // the total of its transitions
        private void RemovePeptides()
        {
            DeletePeptide(@"EGIHAQQK");
            SelectPeptide(@"IDALNENK");
            Completed(ShowPeakAreaReplicateComparison().ClickMenuItem(null, "Normalized To > " + NormalizeOption.TOTAL.Caption));
            Assert.AreEqual(NormalizeOption.TOTAL, Settings.Default.AreaNormalizeOption);
            TakeScreenshot(MainWindow, 6);
            DeletePeptide(@"IDALNENK");
            DeletePeptide(@"LICDNTHITK");
        }

        // Creating a New Equation for CE, p. 9: an equation made from the optimization replicate, with its graphs
        private void CreateEquationFromResults()
        {
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Prediction"));
            var editList = Opened(transitionSettings.SetValue(COLLISION_ENERGY, @"<Edit list...>"), "EditListDlg");
            var editCE = Opened(editList.ClickButton("Add..."), "EditCEDlg");
            Completed(editCE.SetValue("Name", NEW_EQUATION));
            Completed(editCE.ClickButton("Use Results"));
            var expected = new[] { new ChargeRegressionLine(2, 0.0305, 2.5061), new ChargeRegressionLine(3, 0.0397, 1.4217) };
            AssertRegressionLines(editCE, expected);
            var graph = Opened(editCE.ClickButton("Show Graph..."), "GraphRegression");
            TakeScreenshot(graph, 7);
            Completed(graph.DismissWithButton("Close"));
            Completed(editCE.DismissWithAcceptButton());
            Completed(editList.DismissWithAcceptButton());
            Completed(transitionSettings.DismissWithAcceptButton());

            var equation = Settings.Default.GetCollisionEnergyByName(NEW_EQUATION);
            Assert.IsNotNull(equation);
            CollectionAssert.AreEqual(expected, equation.Conversions);
        }

        // Optimizing Each Transition, p. 10: the optimized collision energy of each transition, in one list
        private void ExportOptimizedList()
        {
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Prediction"));
            Completed(transitionSettings.SetValue("Use optimization values when present", true.ToString()));
            Completed(transitionSettings.SetValue("Optimize by", OptimizedMethodType.Transition.GetLocalizedString()));
            Completed(transitionSettings.DismissWithAcceptButton());
            Assert.AreEqual(OptimizedMethodType.Transition, App.Document.Settings.TransitionSettings.Prediction.OptimizedMethodType);

            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Single method", true.ToString()));
            string path = GetTestPath(@"CE_Vantage_15mTorr_optimized.csv");
            ExportTo(exportDlg, path, path);
            AssertTransitionList(path, 108, 9);

            string documentPath = GetTestPath(@"CE_Vantage_15mTorr.sky");
            App.SaveDocument(documentPath);
            Assert.AreEqual(documentPath, App.DocumentFilePath);
        }
    }
}

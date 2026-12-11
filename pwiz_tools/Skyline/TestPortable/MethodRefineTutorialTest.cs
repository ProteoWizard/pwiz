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
using pwiz.Skyline.Ui;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineTestUtil;
using SkylineTool;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Targeted Method Refinement tutorial, as TestTutorial's MethodRefinementTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone: the unrefined method exported as many transition lists, the replicates removed
    /// with Manage Results, the 39 runs imported as one replicate in two steps, the retention time regression with
    /// its threshold, residuals and Create Regression, the transitions picked by hand, Refine > Advanced on the
    /// results, the multi-injection replicates, the unscheduled and scheduled transition lists, the measured
    /// retention time window, and the scheduled replicates. The multi-injection replicates are imported as one new
    /// replicate for each folder, which makes the same document as Add multi-injection replicates in directories,
    /// whose folder browser neither user interface can drive. The window layouts the WinForms test restores and its
    /// graph assertions are left out. The method is not named TestMethodRefinementTutorial because TestRunner
    /// requires test names to be unique.
    /// </summary>
    [TestClass]
    public class MethodRefineTutorialTest : AbstractTutorialAppTest
    {
        private const string UNREFINED = "Unrefined";
        // The list of files in the data source dialog, a ListView in WinForms Skyline
        private const string LIST_BOX = "ListBox";
        private const string MZML = ".mzML";
        private const int IMPORT_WAIT_MILLIS = 15 * 60 * 1000;
        private static readonly string[] UNSCHEDULED_FOLDERS = { "Unscheduled01", "Unscheduled02" };

        [TestMethod]
        public void TestMethodRefineTutorialPortable()
        {
            TutorialName = "MethodRefine";
            TestFilesZipPaths = new[]
            {
                @"https://skyline.ms/tutorials/MethodRefineSupplementMzml.zip",
                @"https://skyline.ms/tutorials/MethodRefineMzml.zip",
            };
            RunSkylineAppTest();
        }

        // The folder of the document and its runs
        private string DataFolder => Path.Combine(TestFilesDirs[1].FullPath, @"MethodRefineMzml");

        // The folder of the 39 runs of the unrefined method
        private string SupplementFolder => Path.Combine(TestFilesDirs[0].FullPath, @"MethodRefineSupplementMzml");

        private string DocumentPath => Path.Combine(DataFolder, @"WormUnrefined.sky");

        protected override void DoTest()
        {
            OpenDocument();
            ExportUnrefinedMethods();
            RemoveAllReplicates();
            ImportUnrefinedRuns();
            ReviewRetentionTimeRegression();
            FindMissingData();
            PickTransitions();
            RefineAutomatically();
            ImportMultiInjectionReplicates();
            ExportUnscheduledMethods();
            ChangeTimeWindow();
            ExportScheduledMethod();
            ImportScheduledReplicates();
        }

        // Proteins, peptides, precursors and transitions in the document, as one text, so that an assertion
        // shows them all
        private string DocumentCounts
        {
            get
            {
                var document = App.Document;
                return string.Join(@"/", document.MoleculeGroupCount, document.MoleculeCount,
                    document.MoleculeTransitionGroupCount, document.MoleculeTransitionCount);
            }
        }

        // Results Data, p. 3
        private void OpenDocument()
        {
            App.OpenDocument(DocumentPath);
            WaitForDocumentLoaded();
            Assert.AreEqual(@"YLGAYLLATLGGNASPSAQDVLK", App.Document.Molecules.First().Peptide.Sequence);
            Assert.IsTrue(App.Document.Settings.HasResults);
        }

        // Unrefined Methods, p. 4: the method split into lists of at most 59 transitions
        private void ExportUnrefinedMethods()
        {
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Multiple methods", true.ToString()));
            Completed(exportDlg.SetValue("Max transitions per sample injection", 59.ToString(CultureInfo.CurrentCulture)));
            Completed(exportDlg.SetValue("Method type", ExportMethodType.Standard.GetLocalizedString()));
            ExportTo(exportDlg, Path.Combine(DataFolder, @"worm"), Path.Combine(DataFolder, @"worm_0039.csv"));
            for (int i = 1; i <= 39; i++)
            {
                string path = Path.Combine(DataFolder, string.Format(CultureInfo.InvariantCulture, @"worm_{0:D4}.csv", i));
                Assert.IsTrue(File.Exists(path), path);
            }
            Assert.IsFalse(File.Exists(Path.Combine(DataFolder, @"worm_0040.csv")));
        }

        // Saves the transition lists the export dialog makes, the last at lastPath, and waits for the dialog to close
        private void ExportTo(IUiWindow exportDlg, string path, string lastPath)
        {
            var saveDialog = OpenedNext(exportDlg.ClickButton("OK"), "Dialog");
            ChooseSavePath(exportDlg, saveDialog, path, lastPath);
        }

        private void ChooseSavePath(IUiWindow exportDlg, IUiWindow saveDialog, string path, string lastPath)
        {
            Completed(saveDialog.SetValue("File name", path));
            Completed(saveDialog.DismissWithAcceptButton());
            WaitForCondition(() => File.Exists(lastPath), message: @"Expecting " + lastPath);
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId == exportDlg.FormId),
                message: @"Expecting the export dialog to close");
        }

        // Importing Multiple Injection Data, p. 4: the replicates removed with Edit > Manage Results
        private void RemoveAllReplicates()
        {
            var manageResults = Opened(App.ClickMainMenuItem("Edit > Manage Results..."), "ManageResultsDlg");
            Completed(manageResults.ClickButton("Remove All"));
            Completed(manageResults.DismissWithAcceptButton());
            WaitForCondition(() => !App.Document.Settings.HasResults, message: @"Expecting the replicates removed");
            App.SaveDocument(DocumentPath);
        }

        // p. 4: the first 15 runs imported as a new replicate, and the other 24 added to it
        private void ImportUnrefinedRuns()
        {
            var runs = ImportRuns(dialog => Completed(dialog.SetValue("Add one new replicate", true.ToString())),
                dialog => Completed(dialog.SetValue("Name", UNREFINED)), SupplementFolder, names => names.Take(15));
            Assert.AreEqual(15, runs.Count);
            WaitForImport(15);

            runs = ImportRuns(dialog => Completed(dialog.SetValue("Add files to an existing replicate", true.ToString())),
                dialog => Assert.AreEqual(UNREFINED, dialog.GetValue("Name")), SupplementFolder, names => names.Skip(15));
            Assert.AreEqual(24, runs.Count);
            WaitForImport(39);

            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            Assert.AreEqual(1, chromatograms.Count);
            Assert.AreEqual(UNREFINED, chromatograms[0].Name);
            Assert.AreEqual(39, chromatograms[0].MSDataFilePaths.Count());
        }

        /// <summary>
        /// Imports the runs <paramref name="chooseRuns"/> picks from <paramref name="folder"/>, as the Import Results
        /// dialog is set up by <paramref name="chooseHow"/> and <paramref name="chooseName"/>. Gives the runs chosen.
        /// </summary>
        private IList<string> ImportRuns(System.Action<IUiWindow> chooseHow, System.Action<IUiWindow> chooseName,
            string folder, System.Func<IEnumerable<string>, IEnumerable<string>> chooseRuns)
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            chooseHow(importResults);
            chooseName(importResults);
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            OpenFolder(openDataSource, folder);
            var runs = chooseRuns(openDataSource.GetOptions(LIST_BOX).Where(name => name.EndsWith(MZML))).ToList();
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            openDataSource.ClickButton("Open");
            return runs;
        }

        // Shows a folder in the data source dialog, as typing its path in the name box and opening it does
        private static void OpenFolder(IUiWindow openDataSource, string folder)
        {
            Completed(openDataSource.SetValue("Source name", folder));
            Completed(openDataSource.ClickButton("Open"));
        }

        private void WaitForImport(int fileCount)
        {
            WaitForCondition(() => App.Document.Settings.HasResults &&
                                   App.Document.Settings.MeasuredResults.Chromatograms
                                       .Sum(chromatograms => chromatograms.FileCount) == fileCount,
                IMPORT_WAIT_MILLIS, @"Expecting " + fileCount + @" files of results");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
        }

        // Simple Manual Refinement, p. 6: the first peptide deleted, and the retention time regression of the
        // others, refined to r 0.95, shown as residuals and made the document's predictor
        private void ReviewRetentionTimeRegression()
        {
            int peptideCount = App.Document.MoleculeCount;
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            AssertPeptideSelected(@"YLGAYLLATLGGNASPSAQDVLK");
            Completed(App.ClickMainMenuItem("Edit > Delete"));
            Assert.AreEqual(peptideCount - 1, App.Document.MoleculeCount);
            Assert.AreEqual(@"VLEAGGLDCDMENANSVVDALK", App.Document.Molecules.First().Peptide.Sequence);

            var regression = ShowRegressionGraph();
            var threshold = Opened(regression.ClickMenuItem(null, "Set Threshold..."), "RegressionRTThresholdDlg");
            Completed(threshold.SetValue("Threshold", 0.95.ToString(CultureInfo.CurrentCulture)));
            Completed(threshold.DismissWithAcceptButton());
            Completed(regression.ClickMenuItem(null, "Plot > Residuals"));
            Completed(regression.ClickMenuItem(null, "Plot > Correlation"));

            var editRT = Opened(ClickWhenEnabled(regression, "Create Regression..."), "EditRTDlg");
            Completed(editRT.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.Settings.PeptideSettings.Prediction.RetentionTime != null,
                message: @"Expecting the regression to be the document's predictor");
            var predictor = App.Document.Settings.PeptideSettings.Prediction.RetentionTime;
            Assert.AreEqual(146, predictor.PeptideTimes.Count);
            Assert.AreEqual(15.76, predictor.TimeWindow, 0.05);
        }

        /// <summary>
        /// Clicks an item of the graph's menu once it is enabled. The graph computes its regression in the
        /// background and offers Create Regression only when it has one, as a user sees once the graph updates.
        /// </summary>
        private static ActionResult ClickWhenEnabled(IUiWindow graph, string menuPath)
        {
            ActionResult result = null;
            WaitForCondition(() =>
            {
                try
                {
                    result = graph.ClickMenuItem(null, menuPath);
                    return true;
                }
                catch (Exception e) when (e.Message.Contains(@"disabled"))
                {
                    return false;
                }
            }, message: @"Expecting " + menuPath + @" to be enabled");
            return result;
        }

        // View > Retention Times > Regression > Score To Run, shown or brought forward
        private IUiWindow ShowRegressionGraph()
        {
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Regression", "Score To Run")));
            WaitForCondition(() => App.OpenWindows.Any(IsRegressionGraph), message: @"Expecting the regression graph");
            return App.OpenWindows.Single(IsRegressionGraph);
        }

        private static bool IsRegressionGraph(IUiWindow window)
        {
            return window.FormId.StartsWith(@"GraphSummary:") && window.FormId.Contains(@"Score To Run");
        }

        // Missing Data, p. 10: a peptide with no peak, and one with a peak in one of its two runs
        private void FindMissingData()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 163);
            AssertPeptideSelected(@"YLAEVASEDR");
            var peptide = (PeptideDocNode)App.Document.FindNode(App.SelectedPath);
            Assert.IsNull(peptide.GetPeakCountRatio(0));
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 157);
            AssertPeptideSelected(@"VTVVDDQSVILK");
        }

        // Picking Measurable Peptides and Transitions, p. 12: the first two peptides, whose library dot products
        // are low, deleted; then the transitions of the next three that do not rank in the top 3 of the run, or,
        // for the third, are not y11, y13 or y14, deleted one by one
        private void PickTransitions()
        {
            foreach (double dotpExpected in new[] { 0.57, 0.53 })
            {
                var firstPeptide = App.Document.Molecules.First();
                float? dotp = firstPeptide.TransitionGroups.First().GetLibraryDotProduct(0);
                Assert.IsTrue(dotp.HasValue, firstPeptide.Peptide.Sequence);
                Assert.AreEqual(dotpExpected, Math.Round(dotp.Value, 2));
                App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
                Completed(App.ClickMainMenuItem("Edit > Delete"));
            }

            var document = App.Document;
            var paths = new List<IdentityPath>();
            var peptides = document.Molecules.Take(3).ToList();
            for (int i = 0; i < peptides.Count; i++)
            {
                var peptidePath = document.GetPathTo((int)SrmDocument.Level.Molecules, i);
                var precursor = peptides[i].TransitionGroups.First();
                var precursorPath = new IdentityPath(peptidePath, precursor.TransitionGroup);
                foreach (var transition in precursor.Transitions)
                {
                    bool keep = i < 2
                        ? transition.GetPeakRank(0) is int rank && rank <= 3
                        : new[] { @"y11", @"y13", @"y14" }.Contains(transition.FragmentIonName);
                    if (!keep)
                        paths.Add(new IdentityPath(precursorPath, transition.Transition));
                }
            }
            foreach (var path in paths)
            {
                App.SelectedPath = path;
                Completed(App.ClickMainMenuItem("Edit > Delete"));
            }
            Assert.IsTrue(App.Document.Molecules.Take(3).All(peptide => peptide.TransitionGroups.First().TransitionCount == 3));
        }

        // Automated Refinement, p. 16: Refine > Advanced on the results, once with the tutorial's loose settings and
        // once with its stricter ones, each undone
        private void RefineAutomatically()
        {
            Refine(3, true, 0.95, 0.8);
            Assert.AreEqual(80, App.Document.MoleculeCount);
            Assert.AreEqual(240, App.Document.MoleculeTransitionCount);
            App.UndoRedo(-1);

            Refine(6, false, 0.90, 0.712);
            Assert.AreEqual(127, App.Document.MoleculeCount);
            App.UndoRedo(-1);
        }

        private void Refine(int maxPeakRank, bool preferLarger, double rValue, double dotp)
        {
            var document = App.Document;
            var refineDlg = Opened(App.ClickMainMenuItem("Refine > Advanced..."), "RefineDlg");
            Completed(refineDlg.ClickButton("Results"));
            Completed(refineDlg.SetValue("Max transition peak rank", maxPeakRank.ToString(CultureInfo.CurrentCulture)));
            if (preferLarger)
                Completed(refineDlg.SetValue("Prefer larger product ions", true.ToString()));
            Completed(refineDlg.SetValue("Remove nodes missing results", true.ToString()));
            Completed(refineDlg.SetValue("Target r value for linear regression", rValue.ToString(CultureInfo.CurrentCulture)));
            Completed(refineDlg.SetValue("Min dotp", dotp.ToString(CultureInfo.CurrentCulture)));
            Completed(refineDlg.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the document refined");
        }

        // Scheduling for Efficient Acquisition, p. 17: the unrefined replicate removed, and the two runs of each
        // folder imported as a replicate named for the folder; the peptides missing from them removed
        private void ImportMultiInjectionReplicates()
        {
            RemoveAllReplicates();
            int fileCount = 0;
            foreach (var folder in UNSCHEDULED_FOLDERS)
            {
                var runs = ImportRuns(dialog => Completed(dialog.SetValue("Add one new replicate", true.ToString())),
                    dialog => Completed(dialog.SetValue("Name", folder)), Path.Combine(DataFolder, folder), names => names);
                Assert.AreEqual(2, runs.Count);
                fileCount += runs.Count;
                WaitForImport(fileCount);
            }
            CollectionAssert.AreEqual(UNSCHEDULED_FOLDERS,
                App.Document.Settings.MeasuredResults.Chromatograms.Select(chromatograms => chromatograms.Name).ToArray());

            Completed(App.ClickMainMenuItem("Refine > Remove Missing Results"));
            Assert.AreEqual(86, App.Document.MoleculeCount);
            Assert.AreEqual(255, App.Document.MoleculeTransitionCount);
            ShowRegressionGraph();
        }

        // Measuring Retention Times, p. 20: the refined method in lists of at most 130 transitions
        private void ExportUnscheduledMethods()
        {
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Multiple methods", true.ToString()));
            Completed(exportDlg.SetValue("Max transitions per sample injection", 130.ToString(CultureInfo.CurrentCulture)));
            ExportTo(exportDlg, Path.Combine(DataFolder, @"unscheduled"), Path.Combine(DataFolder, @"unscheduled_0001.csv"));
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Scheduling")));
        }

        // Creating a Scheduled Transition List, p. 22: a 4 minute window around each measured retention time
        private void ChangeTimeWindow()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Prediction"));
            Completed(peptideSettings.SetValue("Use measured retention times when present", true.ToString()));
            Completed(peptideSettings.SetValue("Time window", 4.ToString(CultureInfo.CurrentCulture)));
            Completed(peptideSettings.DismissWithAcceptButton());
            var prediction = App.Document.Settings.PeptideSettings.Prediction;
            Assert.IsTrue(prediction.UseMeasuredRTs);
            Assert.AreEqual(4, prediction.MeasuredRTWindow);
        }

        // p. 22: one scheduled list, from the average retention times of the two replicates
        private void ExportScheduledMethod()
        {
            string path = Path.Combine(DataFolder, @"scheduled.csv");
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Single method", true.ToString()));
            Completed(exportDlg.SetValue("Method type", ExportMethodType.Scheduled.GetLocalizedString()));
            var schedulingOptions = Opened(exportDlg.ClickButton("OK"), "SchedulingOptionsDlg");
            Completed(schedulingOptions.SetValue("Use retention time average", true.ToString()));
            var saveDialog = OpenedNext(schedulingOptions.DismissWithAcceptButton(), "Dialog");
            ChooseSavePath(exportDlg, saveDialog, path, path);
            // A line for each transition, after the header WinForms Skyline may write
            Assert.IsTrue(File.ReadAllLines(path).Length >= App.Document.MoleculeTransitionCount);
        }

        // Reviewing Multi-Replicate Data, p. 25: the five scheduled runs, each a replicate, with "Scheduled_"
        // removed from their names
        private void ImportScheduledReplicates()
        {
            RemoveAllReplicates();
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            Completed(importResults.SetValue("Add single-injection replicates in files", true.ToString()));
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            OpenFolder(openDataSource, DataFolder);
            var runs = openDataSource.GetOptions(LIST_BOX).Where(name => name.EndsWith(MZML)).ToList();
            Assert.AreEqual(5, runs.Count);
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            var importResultsName = OpenedNext(openDataSource.ClickButton("Open"), "ImportResultsNameDlg");
            Completed(importResultsName.SetValue("Common prefix", @"Scheduled_"));
            importResultsName.DismissWithAcceptButton();
            WaitForImport(5);
            CollectionAssert.AreEqual(new[] { @"REP01", @"REP02", @"REP03", @"REP04", @"REP05" },
                App.Document.Settings.MeasuredResults.Chromatograms.Select(chromatograms => chromatograms.Name).ToArray());

            Completed(App.ClickMainMenuItem("Refine > Remove Missing Results"));
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Replicate Comparison")));
            ShowPeakAreaReplicateComparison();
            App.SaveDocument(DocumentPath);
        }
    }
}

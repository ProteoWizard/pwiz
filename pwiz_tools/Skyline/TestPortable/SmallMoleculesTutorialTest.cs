/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Ui;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineTestUtil;
using SkylineTool;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Small Molecule Targets tutorial, as TestTutorial's SmallMoleculesTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone, so it runs against every user interface. In Auto-Screenshot mode, its
    /// steps save their screenshots, numbered as the tutorial numbers them. The method is not named
    /// TestSmallMoleculesTutorial because TestRunner requires test names to be unique.
    /// </summary>
    [TestClass]
    public class SmallMoleculesTutorialTest : AbstractTutorialAppTest
    {
        private const string MAIN_WINDOW = "SkylineWindow";
        // The list of files in the data source dialog, a ListView in WinForms Skyline
        private const string LIST_BOX = "ListBox";
        private const string DATA_FILE_EXTENSION = ".mzML";
        private const int RUN_COUNT = 18;
        // The sizes of the WinForms screenshots of the main window
        private const int WINDOW_WIDTH = 943, WINDOW_HEIGHT = 647;
        private const string CHROMATOGRAM_GRAPH = "GraphChromatogram:";
        private const int IMPORT_WAIT_MILLIS = 10 * 60 * 1000;

        [TestMethod]
        public void TestSmallMoleculesTutorialPortable()
        {
            TutorialName = "SmallMolecule";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/SmallMoleculeMzml_3_6.zip" };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath)
        {
            return TestFilesDirs[0].GetTestPath(Path.Combine("SmallMoleculeMzml", relativePath));
        }

        private IUiWindow MainWindow
        {
            get { return App.OpenWindows.First(window => window.FormId.StartsWith(MAIN_WINDOW)); }
        }

        protected override void DoTest()
        {
            App.NewDocument();
            App.ModeUI = SrmDocument.DOCUMENT_TYPE.small_molecules;
            Assert.AreEqual(SrmDocument.DOCUMENT_TYPE.small_molecules, App.ModeUI);

            InsertTransitionList();
            ImportResults();
            ShowGraphs();
        }

        // Inserting a Transition List
        private void InsertTransitionList()
        {
            var document = App.Document;
            var insertDialog = Opened(App.ClickMainMenuItem("Edit > Insert > Transition List..."), "InsertTransitionListDlg");
            TakeScreenshot(insertDialog, 1);
            // The list is pasted, and the columns Skyline found in it show
            string transitionList = File.ReadAllText(GetTestPath("SMTutorial_TransitionList.csv"));
            var columnSelect = OpenedNext(insertDialog.SetValue(TRANSITION_LIST_TEXT, transitionList), "ImportTransitionListColumnSelectDlg");
            Completed(columnSelect.SetValue("Molecules", true.ToString()));
            // The column headed "Label" says which precursors are heavy
            Completed(columnSelect.SetValue(LABEL_COLUMN_TYPE, Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Label_Type));
            TakeScreenshot(columnSelect, 2);
            Completed(columnSelect.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition list to be inserted");

            var docTargets = App.Document;
            AssertEx.IsDocumentState(docTargets, null, 6, 12, 19, 21);
            Assert.IsFalse(docTargets.MoleculeTransitions.Any(transition => transition.Transition.IsPrecursor()));
            Assert.AreEqual(SrmDocument.DOCUMENT_TYPE.small_molecules, docTargets.DocumentType);
            TakeScreenshot(MainWindow, 3, WINDOW_WIDTH, WINDOW_HEIGHT);
            App.SaveDocument(GetTestPath("Amino Acid Metabolism.sky"));
        }

        // The form a gesture leads to when it closes its own form: the gesture may be over before the next form shows
        private IUiWindow OpenedNext(ActionResult result, string typeName)
        {
            if (!result.Completed)
                return Opened(result, typeName);
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(typeName + ":")),
                message: @"Expecting " + typeName + @" to open");
            return FindWindow(typeName);
        }

        // The drop-down list of the tenth column, which Avalonia Skyline names by the column's header, "Label"
        private string LABEL_COLUMN_TYPE
        {
            get { return UiName == UI_WINFORMS ? "LiteDropDownList[9]" : "Label"; }
        }

        // The box of the Insert Transition List form, which says how to paste into it
        private string TRANSITION_LIST_TEXT
        {
            get { return UiName == UI_WINFORMS ? "TextBox" : "Press Ctrl-V to paste here."; }
        }

        // Importing mass spectrometer runs
        private void ImportResults()
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            // The files dialog starts in the folder of the document, where the tutorial keeps the runs
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            var runs = openDataSource.GetOptions(LIST_BOX).Where(name => name.EndsWith(DATA_FILE_EXTENSION)).ToList();
            Assert.AreEqual(RUN_COUNT, runs.Count);
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            TakeScreenshot(openDataSource, 4);
            // The names of the runs start alike, which Skyline offers to remove from the names of the replicates
            var importResultsName = OpenedNext(openDataSource.ClickButton("Open"), "ImportResultsNameDlg");
            Completed(importResultsName.SetValue("Do not remove", true.ToString()));
            var result = importResultsName.DismissWithAcceptButton();
            // The progress of the import shows in a window of its own
            if (!result.Completed)
                Assert.IsTrue(result.FormId.StartsWith("AllChromatogramsGraph:"), result.FormId);
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);

            var docResults = App.Document;
            var chromatograms = docResults.Settings.MeasuredResults.Chromatograms;
            CollectionAssert.AreEqual(runs.Select(Path.GetFileNameWithoutExtension).ToList(),
                chromatograms.Select(chromatogram => chromatogram.Name).ToList());
            // transition groups, heavy transition groups, transitions, heavy transitions
            var expectedTransCount = new Dictionary<string, int[]>
            {
                {"ID15656_01_WAA263_3976_020415", new[] {12, 7, 13, 8}},
                {"ID15658_01_WAA263_3976_020415", new[] {12, 6, 13, 7}},
                {"ID15659_01_WAA263_3976_020415", new[] {12, 7, 13, 8}},
                {"ID15661_01_WAA263_3976_020415", new[] {12, 7, 13, 8}},
                {"ID15662_01_WAA263_3976_020415", new[] {12, 7, 13, 8}},
                {"ID15663_01_WAA263_3976_020415", new[] {11, 7, 12, 8}},
                {"ID15664_01_WAA263_3976_020415", new[] {11, 6, 12, 7}},
                {"ID15739_01_WAA263_3976_020415", new[] {10, 6, 10, 7}},
                {"ID15740_01_WAA263_3976_020415", new[] {12, 6, 12, 7}},
                {"ID15740_02_WAA263_3976_020415", new[] {11, 5, 11, 6}},
                {"ID15740_04_WAA263_3976_020415", new[] {12, 6, 12, 7}},
                {"ID15741_01_WAA263_3976_020415", new[] {12, 7, 13, 8}},
                {"ID15741_02_WAA263_3976_020415", new[] {12, 6, 13, 7}}
            };
            string message = string.Empty;
            foreach (var chromatogramSet in chromatograms)
            {
                if (!expectedTransCount.TryGetValue(chromatogramSet.Name, out var transitions))
                    transitions = new[] { 12, 7, 13, 8 }; // Most have this value
                try
                {
                    AssertResult.IsDocumentResultsState(docResults, chromatogramSet.Name, 12, transitions[0], transitions[1], transitions[2], transitions[3]);
                }
                catch (Exception x)
                {
                    message = TextUtil.LineSeparate(message, x.Message);
                }
            }
            Assert.IsTrue(string.IsNullOrEmpty(message), message);
        }

        // The chromatograms of every molecule at once, then the summary graphs above those of one molecule
        private void ShowGraphs()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.MoleculeGroups, 0);
            if (!IsTakingScreenshots)
                return;
            Completed(App.ClickMainMenuItem("View > Chromatogram"));
            TakeScreenshot(MainWindow, 5, WINDOW_WIDTH, WINDOW_HEIGHT);

            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Replicate Comparison")));
            var retentionTimes = App.OpenWindows.Single(window => window.FormId.StartsWith("GraphSummary:Retention Times"));
            // The summary graphs side by side above the chromatograms, as the tutorial arranges them
            var chromatogram = App.OpenWindows.Single(window => window.FormId.StartsWith(CHROMATOGRAM_GRAPH));
            Completed(peakAreas.DockBeside(chromatogram.FormId, "Top"));
            Completed(retentionTimes.DockBeside(peakAreas.FormId, "Right"));
            // Methionine
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            TakeScreenshot(MainWindow, 6, WINDOW_WIDTH, WINDOW_HEIGHT);
            TakeCoverScreenshot();
        }
    }
}

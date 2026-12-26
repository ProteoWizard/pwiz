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
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Importing Assay Libraries tutorial, through <see cref="ISkylineApp"/> alone, so it runs against every user
    /// interface: an assay library without its column of bare peptide sequences inserted as a transition list, an iRT
    /// calculator created for its iRT values with the standards of a second list, a spectral library created of its
    /// intensities, and what the document, the Library Explorer and the calculator have of them afterwards. The
    /// screenshots are numbered as the Avalonia tutorial numbers them, which shows the form that identifies the columns
    /// of the list and the WinForms tutorial does not.
    /// </summary>
    [TestClass]
    public class ImportingAssayLibrariesTutorialTest : AbstractTutorialAppTest
    {
        private const string MAIN_WINDOW = "SkylineWindow";
        private const string MESSAGE = "MultiButtonMsgDlg";
        private const string COLUMN_SELECT = "ImportTransitionListColumnSelectDlg";
        private const string LIBRARY_MATCH = "GraphSpectrum";
        private const string GRID_STANDARD = "gridViewStandard";
        private const string GRID_LIBRARY = "gridViewLibrary";
        private const string PREDICTOR = "Retention time predictor";
        private const string EDIT_CURRENT = "<Edit current...>";
        private const string BARE_SEQUENCE_COLUMN = "PeptideSequence";
        private const string CALCULATOR_NAME = "New Calculator";
        private const string LIBRARY_NAME = "AQUA4_Human_Blank-assay";
        private const string FIRST_PEPTIDE = "ADSTGTLVITDPTR";
        private const int EXPERIMENT_PEPTIDES = 345, STANDARD_PEPTIDES = 10;
        private const int WINDOW_WIDTH = 1200, WINDOW_HEIGHT = 700;

        [TestMethod]
        public void TestImportingAssayLibrariesTutorialPortable()
        {
            TutorialName = "ImportingAssayLibraries";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/ImportingAssayLibraries.zip" };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath)
        {
            return TestFilesDirs[0].GetTestPath(Path.Combine("ImportingAssayLibraries", relativePath));
        }

        private IUiWindow MainWindow
        {
            get { return App.OpenWindows.First(window => window.FormId.StartsWith(MAIN_WINDOW)); }
        }

        // The box of the Insert Transition List form, which says how to paste into it
        private string TransitionListText
        {
            get { return UiName == UI_WINFORMS ? "TextBox" : "Press Ctrl-V to paste here."; }
        }

        protected override void DoTest()
        {
            App.OpenDocument(GetTestPath("AQUA4_Human_Blank.sky"));
            WaitForDocumentLoaded();
            Assert.AreEqual(0, App.Document.MoleculeCount);

            ImportAssayLibrary();
            VerifyDocument();
            ShowLibraryMatch();
            ExploreLibrary();
            VerifyCalculator();
        }

        // Pasting or Importing the Assay Library
        private void ImportAssayLibrary()
        {
            var insertDialog = Opened(App.ClickMainMenuItem("Edit > Insert > Transition List..."), "InsertTransitionListDlg");
            var columnSelect = OpenedNext(insertDialog.SetValue(TransitionListText, ReadExperimentLibrary()), COLUMN_SELECT);
            TakeScreenshot(columnSelect, 1);

            var offerIrts = OpenedNext(columnSelect.DismissWithAcceptButton(), MESSAGE);
            AssertMessage(Resources.SkylineWindow_ImportMassList_The_transition_list_appears_to_contain_iRT_values__but_the_document_does_not_have_an_iRT_calculator___Create_a_new_calculator_and_add_these_iRT_values_, offerIrts);
            TakeScreenshot(offerIrts, 2);

            var createCalculator = OpenedNext(offerIrts.DismissWithButton(CreateButton), "CreateIrtCalculatorDlg");
            Completed(createCalculator.SetValue("Name", CALCULATOR_NAME));
            Completed(createCalculator.SetValue("Create new iRT calculator from separate transition list", true.ToString()));
            Completed(createCalculator.SetValue("Transition list", GetTestPath("IrtStandardAssayLibrary.tsv")));
            Completed(createCalculator.SetValue("iRT database", GetTestPath("NewIrtDatabase.irtdb")));
            TakeScreenshot(createCalculator, 3);

            // The standards have two a2 ions, which the document's transition settings leave out, so their list is shown
            // for the user to check, and then the two transitions with errors, which are skipped
            var standardsColumnSelect = Opened(createCalculator.DismissWithAcceptButton(), COLUMN_SELECT);
            var errors = Opened(standardsColumnSelect.DismissWithAcceptButton(), "ImportTransitionListErrorDlg");
            TakeScreenshot(errors, 4);
            var offerLibrary = OpenedNext(errors.DismissWithAcceptButton(), MESSAGE);
            AssertMessage(Resources.SkylineWindow_ImportMassList_The_transition_list_appears_to_contain_spectral_library_intensities___Create_a_document_library_from_these_intensities_, offerLibrary);
            TakeScreenshot(offerLibrary, 5);
            offerLibrary.DismissWithButton(CreateButton);
            WaitForCondition(() => App.Document.MoleculeCount > 0, message: @"Expecting the assay library in the document");
            WaitForDocumentLoaded();
        }

        private static string CreateButton
        {
            get { return SkylineResources.SkylineWindow_ImportMassList__Create___.Replace(@"&", string.Empty); }
        }

        private static void AssertMessage(string expected, IUiWindow message)
        {
            var texts = message.GetTexts();
            Assert.IsTrue(texts.Contains(expected), TextUtil.LineSeparate(texts));
        }

        // The experiment's assay library without the column the tutorial deletes in Excel
        private string ReadExperimentLibrary()
        {
            var rows = File.ReadAllLines(GetTestPath("ExperimentAssayLibrary.tsv"))
                .Select(line => line.Split(TextUtil.SEPARATOR_TSV).ToList()).ToList();
            int column = rows[0].IndexOf(BARE_SEQUENCE_COLUMN);
            Assert.AreNotEqual(-1, column);
            foreach (var row in rows)
                row.RemoveAt(column);
            return TextUtil.LineSeparate(rows.Select(row => TabSeparate(row.ToArray())));
        }

        // Every peptide of both lists, with an iRT value and the library's intensities for its transitions
        private void VerifyDocument()
        {
            var document = App.Document;
            Assert.AreEqual(EXPERIMENT_PEPTIDES + STANDARD_PEPTIDES, document.PeptideCount);

            var calculator = document.Settings.PeptideSettings.Prediction.RetentionTime.Calculator as RCalcIrt;
            Assert.IsNotNull(calculator);
            Assert.AreEqual(CALCULATOR_NAME, calculator.Name);
            Assert.AreEqual(STANDARD_PEPTIDES, calculator.GetStandardPeptides().Count());
            foreach (var peptide in document.Peptides)
                Assert.IsNotNull(calculator.ScoreSequence(peptide.ModifiedTarget), peptide.ModifiedTarget.ToString());

            var libraries = document.Settings.PeptideSettings.Libraries;
            Assert.AreEqual(1, libraries.LibrarySpecs.Count);
            Assert.AreEqual(LIBRARY_NAME, libraries.LibrarySpecs[0].Name);
            Assert.AreEqual(GetTestPath(LIBRARY_NAME + BiblioSpecLiteSpec.EXT), libraries.LibrarySpecs[0].FilePath);
            Assert.AreEqual(EXPERIMENT_PEPTIDES + STANDARD_PEPTIDES, libraries.Libraries[0].SpectrumCount);
            Assert.IsTrue(document.PeptideTransitions.All(transition => transition.HasLibInfo));
            if (IsTakingScreenshots)
            {
                App.SelectedPath = document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
                TakeScreenshot(MainWindow, 6, WINDOW_WIDTH, WINDOW_HEIGHT);
            }
        }

        // The library spectrum of the first peptide, with the peaks y7 to y10
        private void ShowLibraryMatch()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            AssertPeptideSelected(FIRST_PEPTIDE);
            var transitions = App.Document.Peptides.First().TransitionGroups.Single().Transitions;
            CollectionAssert.AreEquivalent(new[] { "y7", "y8", "y9", "y10" },
                transitions.Select(transition => transition.FragmentIonName).ToArray());
            if (!IsTakingScreenshots)
                return;
            Completed(App.ClickMainMenuItem("View > Library Match"));
            var libraryMatch = App.OpenWindows.Single(window => window.FormId.StartsWith(LIBRARY_MATCH));
            TakeScreenshot(libraryMatch, 7, 700, 420);
            TakeCoverScreenshot();
        }

        private void ExploreLibrary()
        {
            var explorer = Shown(() => App.ClickMainMenuItem("View > Libraries > Library Explorer"), "ViewLibraryDlg");
            Completed(explorer.DismissWithCancelButton());
        }

        // The standards and the peptides of the experiment in the new calculator
        private void VerifyCalculator()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Prediction"));
            Assert.AreEqual(CALCULATOR_NAME, peptideSettings.GetValue(PREDICTOR));
            var editPredictor = Opened(peptideSettings.SetValue(PREDICTOR, EDIT_CURRENT), "EditRTDlg");
            var editCalculator = Opened(editPredictor.SetValue("Calculator", EDIT_CURRENT), "EditIrtCalcDlg");
            Assert.AreEqual(STANDARD_PEPTIDES, Rows(editCalculator, GRID_STANDARD).Length);
            Assert.AreEqual(EXPERIMENT_PEPTIDES, Rows(editCalculator, GRID_LIBRARY).Length);
            TakeScreenshot(editCalculator, 8);
            Completed(editCalculator.DismissWithCancelButton());
            Completed(editPredictor.DismissWithCancelButton());
            Completed(peptideSettings.DismissWithCancelButton());
        }
    }
}

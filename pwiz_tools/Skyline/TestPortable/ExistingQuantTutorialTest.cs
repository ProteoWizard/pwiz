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

using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Ui;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Existing and Quantitative Experiments tutorial, as TestTutorial's ExistingExperimentsTutorialTest walks
    /// it, through <see cref="ISkylineApp"/> alone. The MRMer part: the library, the background proteome, the heavy
    /// modifications, the transition list inserted with its peptides associated with the proteins of the proteome,
    /// the results imported, the interfering transitions made non-quantitative with the Targets tree's right-click
    /// menu and that taken back, and the peak integrated by hand. The method is not named
    /// TestExistingExperimentsTutorial because TestRunner requires test names to be unique.
    /// </summary>
    [TestClass]
    public class ExistingQuantTutorialTest : AbstractTutorialAppTest
    {
        private const string YEAST_MINI = "Yeast_mini";
        private const string HEAVY_R = "Label:13C(6)15N(4) (C-term R)";
        private const string HEAVY_K = "Label:13C(6)15N(2) (C-term K)";
        private const string HEAVY_R_13C = "Label:13C(6) (C-term R)";
        private const string LABEL_13C = "Label:13C";
        private static readonly string[] STUDY7_REPLICATES = { "A_01", "A_02", "C_03", "C_04" };
        private const string LIBRARY_LIST = "Libraries";
        private const string ISOTOPE_LIST = "Isotope modifications";
        private const string MRMER_REPLICATE = "silac_1_to_4";
        private const string TARGETS_FORM = "SequenceTreeForm";
        private const string CHROMATOGRAM_GRAPH = "GraphChromatogram";
        // The list of files in the data source dialog, a ListView in WinForms Skyline
        private const string LIST_BOX = "ListBox";
        private const int IMPORT_WAIT_MILLIS = 10 * 60 * 1000;
        // The ratios are checked to this, as the WinForms test checks them
        private const double RATIO_TOLERANCE = 0.005;

        [TestMethod]
        public void TestExistingQuantTutorialPortable()
        {
            TutorialName = "ExistingQuant";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/ExistingQuantMzml.zip" };
            RunSkylineAppTest();
        }

        // The "Edit list..." button of the isotope modifications, the second of the two on the Modifications tab
        private string EditIsotopeList
        {
            get { return UiName == UI_WINFORMS ? "Button[1]" : "btnEditHeavyMods"; }
        }

        // The box of the Insert Transition List form, which says how to paste into it
        private string TransitionListText => UiName == UI_WINFORMS ? "TextBox" : "Press Ctrl-V to paste here.";

        private string GetTestPath(string relativePath) =>
            Path.Combine(TestFilesDirs[0].FullPath, @"ExistingQuantMzml", relativePath);

        protected override void DoTest()
        {
            App.NewDocument();
            PrepareMrmerDocument();
            InsertMrmerTransitionList();
            ImportMrmerResults();
            RemoveInterferingTransitions();
            AdjustPeakBoundaries();
            PrepareStudy7Document();
            InsertStudy7TransitionList();
            // Adjusting Modifications Manually, p. 19
            AdjustModifications("AGLCQTFVYGGCR", true, 'V', 747.348);
            AdjustModifications("IVGGWECEK", true, 'V', 541.763);
            AdjustModifications("YEVQGEVFTKPQLWP", false, 'L', 913.974);
            App.SaveDocument(GetTestPath(@"Study 7\Study7.sky"));
            ImportStudy7Results();
            InspectPeakIntegration();
            // Data Inspection with Peak Areas View, p. 29, shows graphs, which this test does not read
            SetStudy7Concentrations();
            OpenStudy7Ii();
        }

        // The replicates' concentrations and sample types in the Document Grid, p. 31: the first two blanks, the other
        // two standards of 175
        private void SetStudy7Concentrations()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem("Reports", Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates));
            Assert.AreEqual(STUDY7_REPLICATES.Length, Rows(DocumentGrid).Length);
            int GridColumn(string caption)
            {
                int column = System.Array.IndexOf(Header(DocumentGrid), caption);
                Assert.AreNotEqual(-1, column, caption);
                return column;
            }
            var sampleTypes = new[] { SampleType.BLANK, SampleType.BLANK, SampleType.STANDARD, SampleType.STANDARD };
            var concentrations = new[] { 0.0, 0.0, 175.0, 175.0 };
            Completed(DocumentGrid.SetCurrentCellAddress(null, GridColumn("Sample Type"), 0));
            Completed(DocumentGrid.SetGridText(null, TextUtil.LineSeparate(sampleTypes.Select(sampleType => sampleType.ToString()))));
            Completed(DocumentGrid.SetCurrentCellAddress(null, GridColumn("Analyte Concentration"), 0));
            Completed(DocumentGrid.SetGridText(null, TextUtil.LineSeparate(concentrations.Select(concentration => concentration.ToString(CultureInfo.CurrentCulture)))));
            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            for (int i = 0; i < chromatograms.Count; i++)
            {
                Assert.AreEqual(sampleTypes[i], chromatograms[i].SampleType, chromatograms[i].Name);
                Assert.AreEqual(concentrations[i], chromatograms[i].AnalyteConcentration, chromatograms[i].Name);
            }
            TakeScreenshot(DocumentGrid, 31);
            Completed(DocumentGrid.DismissWithCancelButton());
            App.SaveDocument(GetTestPath(@"Study 7\Study7.sky"));
        }

        // Further Exploration, p. 33: the document of the whole study, whose graphs the tutorial goes on to look at
        private void OpenStudy7Ii()
        {
            App.OpenDocument(GetTestPath(@"Study 7\Study II\Study 7ii (site 52).sky"));
            WaitForCondition(() => App.Document.Settings.HasResults && App.Document.Settings.MeasuredResults.IsLoaded,
                IMPORT_WAIT_MILLIS, @"Expecting the results of Study 7ii to load");
            foreach (var sequence in new[] { "LSEPAELTDAVK", "INDISHTQSVSAK" })
                Assert.IsTrue(App.Document.Peptides.Any(peptide => peptide.Peptide.Sequence == sequence), sequence);
        }

        // Importing Data from a Multiple Sample WIFF file, p. 23, from the mzML files of its samples: the four runs,
        // named without the start all their names share
        private void ImportStudy7Results()
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", GetTestPath(@"Study 7")));
            Completed(openDataSource.ClickButton("Open"));
            var runs = openDataSource.GetOptions(LIST_BOX).Where(name => name.EndsWith(".mzML")).ToList();
            Assert.AreEqual(STUDY7_REPLICATES.Length, runs.Count);
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            var importResultsName = OpenedNext(openDataSource.ClickButton("Open"), "ImportResultsNameDlg");
            TakeScreenshot(importResultsName, 22);
            importResultsName.DismissWithAcceptButton();
            WaitForCondition(() => App.Document.Settings.HasResults, message: @"Expecting the import to start");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            CollectionAssert.AreEqual(STUDY7_REPLICATES, chromatograms.Select(chromatogram => chromatogram.Name).ToArray());
            Assert.IsTrue(chromatograms.All(chromatogram => chromatogram.IsLoaded));
        }

        // Inspecting and Adjusting Peak Integration, p. 24: YEVQGEVFTKPQLWP deleted, the heavy precursor of
        // IVGGWECEK found by a wider method match tolerance, and every peptide's peaks once all are integrated
        private void InspectPeakIntegration()
        {
            FindTarget("YEVQGEVFTKPQLWP");
            Completed(App.ClickMainMenuItem("Edit > Delete"));
            Assert.IsFalse(App.Document.Peptides.Any(peptide => peptide.Peptide.Sequence == "YEVQGEVFTKPQLWP"));

            FindTarget("IVGGWECEK");
            var peptidePath = App.SelectedPath;
            TransitionGroupDocNode SecondPrecursor() => (TransitionGroupDocNode)((PeptideDocNode)App.Document.FindNode(peptidePath)).Children[1];
            Assert.AreEqual(PeakState.peak_blank, PrecursorPeakState(App.Document, SecondPrecursor(), App.SelectedResultsIndex));

            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Instrument"));
            Completed(transitionSettings.SetValue("Method match tolerance m/z", 0.065.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            Assert.AreEqual(0.065, App.Document.Settings.TransitionSettings.Instrument.MzMatchTolerance);
            Assert.AreEqual(PeakState.peak, PrecursorPeakState(App.Document, SecondPrecursor(), App.SelectedResultsIndex));

            Completed(App.ClickMainMenuItem("Settings > Integrate All"));
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            var document = App.Document;
            Assert.IsTrue(document.Settings.TransitionSettings.Integration.IsIntegrateAll);
            int resultsIndex = App.SelectedResultsIndex;
            foreach (var peptide in document.Peptides)
            {
                string sequence = peptide.Peptide.Sequence;
                var peakState = PeptidePeakState(document, peptide, resultsIndex);
                if (sequence != null && (sequence.StartsWith("YLA") || sequence.StartsWith("YEV")))
                    Assert.AreEqual(PeakState.keep, peakState, @"Expected keep icon for the peptide " + sequence);
                else if (sequence != null)
                    Assert.AreEqual(PeakState.peak, peakState, @"Expected peak icon for the peptide " + sequence);
                else
                    Assert.AreEqual(PeakState.peak_blank, peakState, @"Expected peak_blank icon for the custom ion " + peptide.ModifiedTarget);
            }
        }

        // A peptide's heavy arginine moved from its C-terminus to one of its amino acids, as 13C alone, in Edit >
        // Modify Peptide, and the precursor that gives picked with Pick Children
        private void AdjustModifications(string peptideSeq, bool removeCTerminalMod, char aa13C, double expectedPrecursorMz)
        {
            FindTarget(peptideSeq);
            var editPepMods = Opened(App.ClickMainMenuItem("Edit > Modify Peptide..."), "EditPepModsDlg");
            // The rows all read alike, so a combo box is picked out by its place: in reading order, each amino
            // acid has its structural one, then its heavy one
            string HeavyCombo(int indexAA) => string.Format(CultureInfo.InvariantCulture, "{0}[{1}]",
                UiName == UI_WINFORMS ? "LiteDropDownList" : "ComboBox", 2 * indexAA + 1);
            if (removeCTerminalMod)
                Completed(editPepMods.SetValue(HeavyCombo(peptideSeq.Length - 1), string.Empty));
            string label13C = HeavyCombo(peptideSeq.IndexOf(aa13C));
            if (editPepMods.GetOptions(label13C).Contains(LABEL_13C))
                Completed(editPepMods.SetValue(label13C, LABEL_13C));
            else
            {
                var editMod = Opened(editPepMods.SetValue(label13C, @"<Add...>"), "EditStaticModDlg");
                Completed(editMod.SetValue("Name", LABEL_13C));
                Completed(editMod.SetValue("13C", true.ToString()));
                TakeScreenshot(editMod, 20);
                Completed(editMod.DismissWithAcceptButton());
                Assert.AreEqual(LABEL_13C, editPepMods.GetValue(label13C));
                TakeScreenshot(editPepMods, 21);
            }
            var document = App.Document;
            Completed(editPepMods.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the modifications to change");

            var nodePep = App.Document.Peptides.Single(peptide => peptide.Peptide.Sequence == peptideSeq);
            var heavyMods = nodePep.ExplicitMods.GetModifications(IsotopeLabelType.heavy);
            var mod13C = heavyMods.Single(mod => mod.IndexAA == peptideSeq.IndexOf(aa13C)).Modification;
            Assert.AreEqual(LABEL_13C, mod13C.Name);
            Assert.AreEqual(LabelAtoms.C13, mod13C.LabelAtoms);
            if (removeCTerminalMod)
                Assert.IsFalse(heavyMods.Any(mod => mod.IndexAA == peptideSeq.Length - 1));

            // As the original: among the precursors the peptide could have is one with the m/z the tutorial expects,
            // which the pick adds
            var pickList = Shown(() => App.GetWindow(TargetsFormId).ClickMenuItem("Targets", "Pick Children"), "PopupPickList");
            string mzText = expectedPrecursorMz.ToString(CultureInfo.CurrentCulture);
            string choice = pickList.GetOptions(string.Empty).Single(option => option.Contains(mzText));
            Completed(pickList.CheckItem(string.Empty, choice, true));
            document = App.Document;
            Completed(pickList.ClickButton("OK"));
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the precursor to be picked");
            nodePep = App.Document.Peptides.Single(peptide => peptide.Peptide.Sequence == peptideSeq);
            Assert.IsTrue(nodePep.TransitionGroups.Any(group => group.PrecursorMz.Value.ToString(CultureInfo.CurrentCulture).Contains(mzText)),
                string.Format(@"Expecting a precursor of m/z {0} for {1}", mzText, peptideSeq));
        }

        // Preparing a Document to Accept the Study 7 Transition List, p. 18: heavy arginine labeled with 13C alone
        // and heavy lysine, without the library and the background proteome
        private void PrepareStudy7Document()
        {
            App.NewDocument();
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Modifications"));
            var editMods = Opened(peptideSettings.ClickButton(EditIsotopeList), "EditListDlg");
            var editMod = Opened(editMods.ClickButton("Add..."), "EditStaticModDlg");
            Completed(editMod.SetValue("Name", HEAVY_R_13C));
            Completed(editMod.DismissWithAcceptButton());
            Completed(editMods.DismissWithAcceptButton());
            Completed(peptideSettings.CheckItem(ISOTOPE_LIST, HEAVY_R_13C, true));
            Completed(peptideSettings.CheckItem(ISOTOPE_LIST, HEAVY_K, true));
            Completed(peptideSettings.CheckItem(ISOTOPE_LIST, HEAVY_R, false));
            Completed(peptideSettings.ClickButton("Library"));
            Completed(peptideSettings.CheckItem(LIBRARY_LIST, YEAST_MINI, false));
            Completed(peptideSettings.ClickButton("Digestion"));
            Completed(peptideSettings.SetValue("Background proteome", Resources.SettingsList_ELEMENT_NONE_None));
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded();

            var settings = App.Document.Settings.PeptideSettings;
            CollectionAssert.AreEquivalent(new[] { HEAVY_R_13C, HEAVY_K },
                settings.Modifications.GetModifications(IsotopeLabelType.heavy).Select(mod => mod.Name).ToArray());
            var heavyR = settings.Modifications.GetModifications(IsotopeLabelType.heavy).Single(mod => mod.Name == HEAVY_R_13C);
            Assert.AreEqual("R", heavyR.AAs);
            Assert.AreEqual(ModTerminus.C, heavyR.Terminus);
            Assert.AreEqual(LabelAtoms.C13, heavyR.LabelAtoms);
            Assert.IsFalse(settings.Libraries.HasLibraries);
            Assert.IsTrue(settings.BackgroundProteome.IsNone);
        }

        // Pasting a Transition List into the Document, p. 19: the Simple sheet is refused for a product m/z past the
        // instrument's range, then inserted once the range goes to 1800 m/z. The tutorial pastes into the Targets
        // tree; Edit > Insert > Transition List takes the same text to the same column selection.
        private void InsertStudy7TransitionList()
        {
            string text = ExcelTestUtil.GetExcelFileText(GetTestPath(@"Study 7\Study7 transition list.xls"), "Simple", 6, false);
            var document = App.Document;
            var insertDialog = Opened(App.ClickMainMenuItem("Edit > Insert > Transition List..."), "InsertTransitionListDlg");
            var columnSelect = OpenedNext(insertDialog.SetValue(TransitionListText, text), "ImportTransitionListColumnSelectDlg");
            var errorDialog = Opened(columnSelect.ClickButton("OK"), "ImportTransitionListErrorDlg");
            AssertEx.AreComparableStrings(TextUtil.SpaceSeparate(
                    Resources.MassListRowReader_CalcTransitionExplanations_The_product_m_z__0__is_out_of_range_for_the_instrument_settings__in_the_peptide_sequence__1_,
                    Resources.MassListRowReader_CalcPrecursorExplanations_Check_the_Instrument_tab_in_the_Transition_Settings),
                Rows(errorDialog)[0][0], 2);
            TakeScreenshot(errorDialog, 18);
            // The error acknowledged, and the import declined
            Completed(errorDialog.DismissWithCancelButton());
            Completed(columnSelect.DismissWithCancelButton());
            Assert.AreSame(document, App.Document);

            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Instrument"));
            Completed(transitionSettings.SetValue("Max m/z", 1800.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.DismissWithAcceptButton());
            Assert.AreEqual(1800, App.Document.Settings.TransitionSettings.Instrument.MaxMz);

            document = App.Document;
            insertDialog = Opened(App.ClickMainMenuItem("Edit > Insert > Transition List..."), "InsertTransitionListDlg");
            columnSelect = OpenedNext(insertDialog.SetValue(TransitionListText, text), "ImportTransitionListColumnSelectDlg");
            Completed(columnSelect.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition list to be inserted");
            WaitForDocumentLoaded();
            // The peptides whose modifications the tutorial goes on to adjust
            var sequences = App.Document.Peptides.Select(peptide => peptide.Peptide.Sequence).ToList();
            foreach (var sequence in new[] { "AGLCQTFVYGGCR", "IVGGWECEK", "YEVQGEVFTKPQLWP" })
                Assert.IsTrue(sequences.Contains(sequence), sequence);
        }

        // Preparing a Document to Accept a Transition List, p. 2: the library, the background proteome and the
        // heavy modifications
        private void PrepareMrmerDocument()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Library"));
            var editList = Opened(peptideSettings.ClickButton("Edit list..."), "EditListDlg");
            var editLibrary = Opened(editList.ClickButton("Add..."), "EditLibraryDlg");
            Completed(editLibrary.SetValue("Name", YEAST_MINI));
            Completed(editLibrary.SetValue("Path", GetTestPath(@"MRMer\Yeast_MRMer_min.blib")));
            Completed(editLibrary.DismissWithAcceptButton());
            Completed(editList.DismissWithAcceptButton());
            Completed(peptideSettings.CheckItem(LIBRARY_LIST, YEAST_MINI, true));
            TakeScreenshot(peptideSettings, 2);

            Completed(peptideSettings.ClickButton("Digestion"));
            var buildProteome = Opened(peptideSettings.SetValue("Background proteome", @"<Add...>"), "BuildBackgroundProteomeDlg");
            Completed(buildProteome.SetValue("Name", YEAST_MINI));
            Completed(buildProteome.SetValue("Proteome file", GetTestPath(@"MRMer\Yeast_MRMer_mini.protdb")));
            Completed(buildProteome.DismissWithAcceptButton());
            Assert.AreEqual(YEAST_MINI, peptideSettings.GetValue("Background proteome"));
            TakeScreenshot(peptideSettings, 3);

            Completed(peptideSettings.ClickButton("Modifications"));
            foreach (var heavyMod in new[] { HEAVY_K, HEAVY_R })
            {
                var editMods = Opened(peptideSettings.ClickButton(EditIsotopeList), "EditListDlg");
                var editMod = Opened(editMods.ClickButton("Add..."), "EditStaticModDlg");
                // The name is that of a Unimod modification, which fills in the rest
                Completed(editMod.SetValue("Name", heavyMod));
                Completed(editMod.DismissWithAcceptButton());
                Completed(editMods.DismissWithAcceptButton());
            }
            Completed(peptideSettings.CheckItem(ISOTOPE_LIST, HEAVY_K, true));
            Completed(peptideSettings.CheckItem(ISOTOPE_LIST, HEAVY_R, true));
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded();
            WaitForBackgroundProteomeLoaderCompleted();

            var settings = App.Document.Settings.PeptideSettings;
            Assert.AreEqual(YEAST_MINI, settings.Libraries.LibrarySpecs.Single().Name);
            Assert.AreEqual(YEAST_MINI, settings.BackgroundProteome.Name);
            var heavyMods = settings.Modifications.GetModifications(IsotopeLabelType.heavy);
            CollectionAssert.AreEquivalent(new[] { HEAVY_K, HEAVY_R }, heavyMods.Select(mod => mod.Name).ToArray());
            foreach (var mod in heavyMods)
            {
                Assert.AreEqual(ModTerminus.C, mod.Terminus);
                Assert.AreEqual(LabelAtoms.C13 | LabelAtoms.N15, mod.LabelAtoms);
            }
        }

        // Inserting a Transition List With Associated Proteins, p. 6: the Fixed sheet of the list, with the proteins
        // of the background proteome put in front of its peptides
        private void InsertMrmerTransitionList()
        {
            var document = App.Document;
            string text = ExcelTestUtil.GetExcelFileText(GetTestPath(@"MRMer\silac_1_to_4.xls"), "Fixed", 3, false);
            var insertDialog = Opened(App.ClickMainMenuItem("Edit > Insert > Transition List..."), "InsertTransitionListDlg");
            var columnSelect = OpenedNext(insertDialog.SetValue(TransitionListText, text), "ImportTransitionListColumnSelectDlg");
            Assert.IsTrue(bool.Parse(columnSelect.GetValue("Associate proteins")), @"Expecting proteins to be associated");
            TakeScreenshot(columnSelect, 5);
            Completed(columnSelect.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition list to be inserted");
            WaitForDocumentLoaded();

            var docTargets = App.Document;
            AssertEx.IsDocumentState(docTargets, null, 24, 44, 88, 296);
            Assert.IsTrue(docTargets.Children.All(child => child.Id is FastaSequence),
                string.Format(@"Found {0} proteins without FASTA information", docTargets.Children.Count(child => !(child.Id is FastaSequence))));

            FindTarget("LWDVAT");
            var peptide = (PeptideDocNode)App.Document.FindNode(App.SelectedPath);
            Assert.IsTrue(peptide.HasChildType(IsotopeLabelType.heavy));
        }

        // Importing Data, p. 10: the document saved and its one run imported, with a peak in some of the transitions
        // of ETFPILVEEK and none in its third light one
        private void ImportMrmerResults()
        {
            App.SaveDocument(GetTestPath(@"MRMer\MRMer.sky"));
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            Completed(importResults.SetValue("Add one new replicate", true.ToString()));
            Completed(importResults.SetValue("Name", MRMER_REPLICATE));
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", GetTestPath(@"MRMer")));
            Completed(openDataSource.ClickButton("Open"));
            Completed(openDataSource.SetValue(LIST_BOX, MRMER_REPLICATE + ".mzXML"));
            openDataSource.ClickButton("Open");
            WaitForCondition(() => App.Document.Settings.HasResults &&
                                   App.Document.Settings.MeasuredResults.Chromatograms.Sum(chromatograms => chromatograms.FileCount) == 1,
                IMPORT_WAIT_MILLIS, @"Expecting the results of " + MRMER_REPLICATE);
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);

            FindTarget("ETFP");
            var document = App.Document;
            var peptide = (PeptideDocNode)document.FindNode(App.SelectedPath);
            Assert.IsTrue(peptide.ModifiedSequence.Contains("ETFPILVEEK"), peptide.ModifiedSequence);
            Assert.IsTrue(peptide.HasResults);
            Assert.AreEqual(PeakState.keep, PeptidePeakState(document, peptide));
            var transition = (TransitionDocNode)((TransitionGroupDocNode)peptide.Children[0]).Children[2];
            Assert.AreEqual(PeakState.no_peak, TransitionPeakState(document, transition));
        }

        // Removing a Transition with Interference, p. 13: the light y4 and y3 of the precursor at 504.2664 and their
        // heavy ones made non-quantitative in the Targets tree's right-click menu, which changes the ratio to heavy
        private void RemoveInterferingTransitions()
        {
            FindTarget(string.Format(CultureInfo.CurrentCulture, "{0:F04}", 504.2664));
            var document = App.Document;
            var transitionPath = App.SelectedPath;
            var groupPath = transitionPath.Parent;
            var peptidePath = groupPath.Parent;
            var peptide = (PeptideDocNode)document.FindNode(peptidePath);
            var lightGroup = (TransitionGroupDocNode)document.FindNode(groupPath);
            var heavyGroup = (TransitionGroupDocNode)peptide.Children[1];
            VerifyPrecursorRatio(document, peptide, lightGroup, 0.31);

            var lightY4 = (TransitionDocNode)document.FindNode(transitionPath);
            var lightY3 = NextTransition(lightGroup, lightY4);
            var heavyY4 = (TransitionDocNode)heavyGroup.Children[1];
            var heavyY3 = NextTransition(heavyGroup, heavyY4);
            VerifyTransitionRatio(document, peptide, lightGroup, lightY4, "y4", 0.37);
            VerifyTransitionRatio(document, peptide, lightGroup, lightY3, "y3", 0.59);
            VerifyTransitionRatio(document, peptide, heavyGroup, heavyY4, "y4", null);
            VerifyTransitionRatio(document, peptide, heavyGroup, heavyY3, "y3", null);

            var heavyGroupPath = new IdentityPath(peptidePath, heavyGroup.Id);
            App.SelectedPaths = new[]
            {
                transitionPath,
                new IdentityPath(groupPath, lightY3.Id),
                new IdentityPath(heavyGroupPath, heavyY4.Id),
                new IdentityPath(heavyGroupPath, heavyY3.Id),
            };
            Completed(App.GetWindow(TargetsFormId).ClickMenuItem("Targets", "Quantitative"));
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transitions to be made non-quantitative");

            var docNonQuant = App.Document;
            var peptideNonQuant = (PeptideDocNode)docNonQuant.FindNode(peptidePath);
            var groupNonQuant = (TransitionGroupDocNode)docNonQuant.FindNode(groupPath);
            VerifyPrecursorRatio(docNonQuant, peptideNonQuant, groupNonQuant, 0.24);
        }

        // Adjusting Peak Boundaries to Exclude Interference, p. 15: the change taken back, and the peak of ETFPILVEEK
        // integrated from 29.8 to 30.4 minutes
        private void AdjustPeakBoundaries()
        {
            App.UndoRedo(-1);
            FindTarget("ETFP");
            var document = App.Document;
            var peptidePath = App.SelectedPath;
            var peptide = (PeptideDocNode)document.FindNode(peptidePath);
            var group = (TransitionGroupDocNode)peptide.Children[0];
            VerifyPrecursorRatio(document, peptide, group, 0.31);

            const double peakStart = 29.8;
            const double peakEnd = 30.4;
            var groupPath = new IdentityPath(peptidePath, group.Id);
            App.SelectedResultsIndex = 0;
            App.SelectedPath = groupPath;
            if (UiName != UI_WINFORMS)
            {
                // WinForms Skyline shows a graph for each replicate once the document has results; Avalonia's
                // View > Chromatogram shows the graph of the replicate chosen, where the peak is dragged out
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
                string chromatogramFormId = CHROMATOGRAM_GRAPH + ":" + MRMER_REPLICATE;
                WaitForCondition(() => App.OpenWindows.Any(window => window.FormId == chromatogramFormId),
                    message: @"Expecting " + chromatogramFormId);
                Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
                Completed(FindWindow(CHROMATOGRAM_GRAPH).DragGraphXAxis(peakStart, peakEnd));
            }
            else
            {
                // As the WinForms test, which changes the peak as the graph does when the peak is dragged out
                var filePath = document.Settings.MeasuredResults.Chromatograms[0].MSDataFilePaths.First();
                App.ModifyDocument(@"Change peak",
                    doc => doc.ChangePeak(groupPath, MRMER_REPLICATE, filePath, null, peakStart, peakEnd, UserSet.TRUE, null, false),
                    docPair => AuditLogEntry.CreateSimpleEntry(MessageType.changed_peak_bounds_of, docPair.OldDocumentType,
                        AuditLogEntry.GetNodeName(docPair.OldDoc, docPair.OldDoc.FindNode(groupPath))));
            }
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the peak to change");
            var groupChanged = (TransitionGroupDocNode)App.Document.FindNode(groupPath);
            var chromInfo = groupChanged.Results[0][0];
            Assert.AreEqual(peakStart, chromInfo.StartRetentionTime.Value, 0.05);
            Assert.AreEqual(peakEnd, chromInfo.EndRetentionTime.Value, 0.05);
            foreach (var transition in groupChanged.Transitions)
                Assert.IsTrue(transition.HasResults);

            FindTarget("YVDP");
            var docYvdp = App.Document;
            var yvdp = (PeptideDocNode)docYvdp.FindNode(App.SelectedPath);
            var yvdpTransition = (TransitionDocNode)((TransitionGroupDocNode)yvdp.Children[0]).Children[2];
            Assert.AreEqual(PeakState.peak_blank, TransitionPeakState(docYvdp, yvdpTransition));
            App.SaveDocument(GetTestPath(@"MRMer\MRMer.sky"));
        }

        private string TargetsFormId => App.OpenWindows.First(window => window.FormId.StartsWith(TARGETS_FORM)).FormId;

        private static TransitionDocNode NextTransition(TransitionGroupDocNode group, TransitionDocNode transition)
        {
            var transitions = group.Transitions.ToList();
            return transitions[transitions.IndexOf(transition) + 1];
        }

        // As the WinForms test's VerifyPrecursorRatio: the ratio to heavy of the first replicate
        private static void VerifyPrecursorRatio(SrmDocument document, PeptideDocNode peptide, TransitionGroupDocNode group, double expected)
        {
            var calculator = new NormalizedValueCalculator(document);
            var ratio = calculator.GetTransitionGroupValue(calculator.GetFirstRatioNormalizationMethod(), peptide, group, 0, group.Results[0][0]);
            Assert.IsTrue(ratio.HasValue);
            Assert.AreEqual(expected, ratio.Value, RATIO_TOLERANCE);
        }

        // As the WinForms test's VerifyTransitionRatio: the ion, and its ratio to heavy, or none for a heavy one
        private static void VerifyTransitionRatio(SrmDocument document, PeptideDocNode peptide, TransitionGroupDocNode group,
            TransitionDocNode transition, string ionName, double? expected)
        {
            Assert.AreEqual(ionName, transition.FragmentIonName);
            var calculator = new NormalizedValueCalculator(document);
            var ratio = calculator.GetTransitionValue(calculator.GetFirstRatioNormalizationMethod(), peptide, group, transition, 0,
                transition.Results[0][0]);
            if (expected.HasValue)
                Assert.AreEqual(expected.Value, ratio.Value, RATIO_TOLERANCE);
            else
                Assert.IsFalse(ratio.HasValue);
        }

        // The peak icons the Targets tree shows, as SequenceTree.StateImageId names them
        private enum PeakState { peak, keep, no_peak, peak_blank }

        // As PeptideTreeNode.GetPeakImageIndex, for the replicate the tree shows (the first, unless given)
        private static PeakState PeptidePeakState(SrmDocument document, PeptideDocNode peptide, int resultsIndex = 0)
        {
            Assert.IsTrue(document.Settings.HasResults);
            return RatioPeakState(peptide.HasResults ? peptide.GetPeakCountRatio(resultsIndex) : null);
        }

        // As TransitionGroupTreeNode.GetPeakImageIndex, for the replicate the tree shows
        private static PeakState PrecursorPeakState(SrmDocument document, TransitionGroupDocNode precursor, int resultsIndex)
        {
            Assert.IsTrue(document.Settings.HasResults);
            return RatioPeakState(precursor.HasResults ? precursor.GetPeakCountRatio(resultsIndex) : null);
        }

        private static PeakState RatioPeakState(float? ratio)
        {
            if (ratio == null)
                return PeakState.peak_blank;
            if (ratio < 0.5)
                return PeakState.no_peak;
            return ratio < 1.0 ? PeakState.keep : PeakState.peak;
        }

        // As TransitionTreeNode.GetPeakImageIndex, for the first replicate
        private static PeakState TransitionPeakState(SrmDocument document, TransitionDocNode transition)
        {
            var settings = document.Settings;
            Assert.IsTrue(settings.HasResults);
            float? ratio = transition.HasResults ? transition.GetPeakCountRatio(0, settings.TransitionSettings.Integration.IsIntegrateAll) : null;
            if (ratio == null)
                return PeakState.peak_blank;
            if (ratio == 0)
                return PeakState.no_peak;
            return ratio < 1.0 ? PeakState.keep : PeakState.peak;
        }
    }
}

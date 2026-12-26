/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

using SkylineTool;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Properties;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Spectral Library Explorer tutorial as TestTutorial's LibraryExplorerTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone: a library filtered and its spectra annotated, its modifications matched by
    /// adding them to the document, its peptides added one at a time, neutral losses, and a whole library added with
    /// its peptides associated with the proteins of a background proteome in an older format, which is upgraded.
    /// </summary>
    [TestClass]
    public class LibraryExplorerTutorialTest : AbstractTutorialAppTest
    {
        private const string LIBRARY_15N = "Experiment 15N";
        private const string LIBRARY_PHOSPHO = "Human Phospho";
        private const string LIBRARY_LIST = "Libraries";
        private const string PEPTIDE_LIST = "Peptide";
        private const string FILTER = "Filter";
        private const string STRUCTURAL_LIST = "Structural modifications";
        private const string ISOTOPE_LIST = "Isotope modifications";
        private const string PYRO_GLU = "Gln->pyro-Glu (N-term Q)";
        private const string LABEL_15N = "Label:15N";
        private const string PHOSPHO = "Phospho (ST)";
        private const int EXPLORER_WIDTH = 775, EXPLORER_HEIGHT = 463;
        private const int GRAPH_WIDTH = 590;

        [TestMethod]
        public void TestLibraryExplorerTutorialPortable()
        {
            TutorialName = "LibraryExplorer";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/LibraryExplorer.zip" };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath)
        {
            return Path.Combine(TestFilesDirs[0].FullPath, @"LibraryExplorer", relativePath);
        }

        // The Edit list... button next to the structural modifications, and the one next to the isotope modifications
        private string EditStructuralList => UiName == UI_WINFORMS ? "Button[0]" : "btnEditStaticMods";
        private string EditIsotopeList => UiName == UI_WINFORMS ? "Button[1]" : "btnEditHeavyMods";

        protected override void DoTest()
        {
            App.NewDocument();
            AddLibrary15N();
            var explorer = ExploreLibrary15N();
            MatchModifications(explorer);
            AddLibraryPeptides(explorer);
            var phosphoExplorer = ExploreLibraryPhospho();
            ShowNeutralLosses(phosphoExplorer);
            AddAllPeptides(phosphoExplorer);
        }

        private IUiWindow OpenPeptideSettings(string tab)
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton(tab));
            return peptideSettings;
        }

        private void AddLibrary(IUiWindow peptideSettings, string name, string fileName)
        {
            var editList = Opened(peptideSettings.ClickButton("Edit list..."), "EditListDlg");
            var editLibrary = Opened(editList.ClickButton("Add..."), "EditLibraryDlg");
            Completed(editLibrary.SetValue("Name", name));
            Completed(editLibrary.SetValue("Path", GetTestPath(fileName)));
            Completed(editLibrary.DismissWithAcceptButton());
            Completed(editList.DismissWithAcceptButton());
            Completed(peptideSettings.CheckItem(LIBRARY_LIST, name, true));
        }

        // Exploring a Library, p. 1
        private void AddLibrary15N()
        {
            var peptideSettings = OpenPeptideSettings("Library");
            AddLibrary(peptideSettings, LIBRARY_15N, @"labeled_15N.blib");
            TakeScreenshot(peptideSettings, 1);
            Completed(peptideSettings.ClickButton("Modifications"));
            Completed(peptideSettings.CheckItem(STRUCTURAL_LIST, StaticModList.DEFAULT_NAME, true));
            TakeScreenshot(peptideSettings, 2);
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded();
            Assert.AreEqual(LIBRARY_15N, App.Document.Settings.PeptideSettings.Libraries.LibrarySpecs.Single().Name);
        }

        // The Add Modifications form, which a library with modifications not in the settings opens with, canceled
        private IUiWindow CancelAddModifications(ActionResult result)
        {
            var addModifications = OpenedNext(result, "AddModificationsDlg");
            Completed(addModifications.DismissWithCancelButton());
            var explorer = FindWindow("ViewLibraryDlg");
            WaitForCondition(() => explorer.GetOptions(PEPTIDE_LIST).Length > 0, message: @"Expecting the library's peptides");
            return explorer;
        }

        private IUiWindow ExploreLibrary15N()
        {
            var explorer = CancelAddModifications(App.ClickMainMenuItem("View > Libraries > Library Explorer"));
            Assert.AreEqual(43, explorer.GetOptions(PEPTIDE_LIST).Length);
            TakeScreenshot(explorer, 3, EXPLORER_WIDTH, EXPLORER_HEIGHT);

            FilterPeptides(explorer, "Q", 7);
            TakeScreenshot(explorer, 4, EXPLORER_WIDTH, EXPLORER_HEIGHT);

            FilterPeptides(explorer, "I", 1);
            Assert.AreEqual(11, GetLabels(explorer).Length);
            Completed(explorer.ClickButton("B-ions"));
            Completed(explorer.ClickButton("Charge 2 ions"));
            Assert.IsTrue(Settings.Default.ShowBIons);
            Assert.IsTrue(Settings.Default.ShowCharge2);
            Assert.AreEqual(35, GetLabels(explorer).Length);
            Completed(explorer.ClickMenuItem(null, "Observed m/z Values"));
            Assert.IsTrue(Settings.Default.ShowObservedMz);
            TakeScreenshot(explorer, 5, EXPLORER_WIDTH, EXPLORER_HEIGHT);

            FilterPeptides(explorer, string.Empty, 43);
            return explorer;
        }

        private static void FilterPeptides(IUiWindow explorer, string filter, int expectedCount)
        {
            Completed(explorer.SetValue(FILTER, filter));
            Assert.AreEqual(expectedCount, explorer.GetOptions(PEPTIDE_LIST).Length, filter);
        }

        // Matching Modifications, p. 7
        private void MatchModifications(IUiWindow explorer)
        {
            var peptideSettings = OpenPeptideSettings("Modifications");
            var editMods = Opened(peptideSettings.ClickButton(EditStructuralList), "EditListDlg");
            var editMod = Opened(editMods.ClickButton("Add..."), "EditStaticModDlg");
            // The name is that of a Unimod modification, which fills in the rest
            Completed(editMod.SetValue("Name", PYRO_GLU));
            Completed(editMod.SetValue("Variable", true.ToString()));
            TakeScreenshot(editMod, 6);
            Completed(editMod.DismissWithAcceptButton());
            Completed(editMods.DismissWithAcceptButton());
            Completed(peptideSettings.CheckItem(STRUCTURAL_LIST, PYRO_GLU, true));

            editMods = Opened(peptideSettings.ClickButton(EditIsotopeList), "EditListDlg");
            editMod = Opened(editMods.ClickButton("Add..."), "EditStaticModDlg");
            Completed(editMod.SetValue("Name", LABEL_15N));
            TakeScreenshot(editMod, 7);
            Completed(editMod.DismissWithAcceptButton());
            Completed(editMods.DismissWithAcceptButton());
            Completed(peptideSettings.CheckItem(ISOTOPE_LIST, LABEL_15N, true));
            TakeScreenshot(peptideSettings, 8);
            Completed(peptideSettings.DismissWithAcceptButton());

            var modifications = App.Document.Settings.PeptideSettings.Modifications;
            CollectionAssert.AreEquivalent(new[] { StaticModList.DEFAULT_NAME, PYRO_GLU }, modifications.StaticModifications.Select(mod => mod.Name).ToList());
            Assert.AreEqual(LABEL_15N, modifications.AllHeavyModifications.Single().Name);
            // The peptides beginning with Q, which the tutorial scrolls to
            FilterPeptides(explorer, "Q", 7);
            TakeScreenshot(explorer, 9, EXPLORER_WIDTH, EXPLORER_HEIGHT);
            FilterPeptides(explorer, string.Empty, 43);
        }

        private void AddPeptide(IUiWindow explorer, string filter, int expectedCount, bool missedCleavage, Action<IUiWindow> showFilterDlg = null)
        {
            FilterPeptides(explorer, filter, expectedCount);
            var document = App.Document;
            var result = explorer.ClickButton("Add");
            if (missedCleavage)
            {
                var filterDlg = Opened(result, "FilterMatchedPeptidesDlg");
                Completed(filterDlg.SetValue("Include all peptides", true.ToString()));
                showFilterDlg?.Invoke(filterDlg);
                Completed(filterDlg.DismissWithAcceptButton());
            }
            else
            {
                Completed(result);
            }
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting " + filter + @" added");
        }

        // Adding Library Peptides to the Document, p. 11
        private void AddLibraryPeptides(IUiWindow explorer)
        {
            const string peptide1 = "AEVNGLAAQGKYEGSGEDGGAAAQSLYIANHAY";
            const string peptide2 = "DNAGAATEEFIK";
            const string peptide3 = "DNAGAATEEFIKR";
            AddPeptide(explorer, peptide1, 1, true, filterDlg => TakeScreenshot(filterDlg, 10));
            Assert.AreEqual(peptide1, App.Document.Peptides.Single().Peptide.Sequence);

            AddPeptide(explorer, peptide2 + "++", 2, false);
            CollectionAssert.AreEqual(new[] { peptide1, peptide2 }, App.Document.Peptides.Select(nodePep => nodePep.Peptide.Sequence).ToList());
            Completed(App.ClickMainMenuItem("Edit > Expand All > Peptides"));
            WaitForDocumentLoaded();
            if (IsTakingScreenshots)
                Completed(App.ClickMainMenuItem("View > Library Match"));
            TakeScreenshot(App.MainWindow, 11, 918, 553);

            AddPeptide(explorer, peptide3 + "++", 2, true);
            CollectionAssert.AreEqual(new[] { peptide1, peptide2, peptide3 }, App.Document.Peptides.Select(nodePep => nodePep.Peptide.Sequence).ToList());
            Assert.AreEqual(2, App.Document.Peptides.Last().Children.Count);

            // Another charge of a peptide in the document is added to that peptide
            AddPeptide(explorer, peptide3 + "+++", 1, true);
            Assert.AreEqual(3, App.Document.PeptideCount);
            Assert.AreEqual(4, App.Document.Peptides.Last().Children.Count);

            Completed(explorer.DismissWithCancelButton());
            WaitForDocumentLoaded();
            App.SaveDocument(GetTestPath(@"15N_library_peptides.sky"));
            App.NewDocument();
        }

        // Neutral Losses, p. 13
        private IUiWindow ExploreLibraryPhospho()
        {
            var peptideSettings = OpenPeptideSettings("Modifications");
            foreach (var name in new[] { PYRO_GLU, LABEL_15N })
                Completed(peptideSettings.CheckItem(name == LABEL_15N ? ISOTOPE_LIST : STRUCTURAL_LIST, name, false));
            TakeScreenshot(peptideSettings, 12);
            Completed(peptideSettings.ClickButton("Library"));
            Completed(peptideSettings.CheckItem(LIBRARY_LIST, LIBRARY_15N, false));
            AddLibrary(peptideSettings, LIBRARY_PHOSPHO, @"phospho.blib");
            TakeScreenshot(peptideSettings, 13);
            var saveChanges = Opened(peptideSettings.ClickButton("Explore..."), "MultiButtonMsgDlg");
            TakeScreenshot(saveChanges, 14);
            var explorer = CancelAddModifications(saveChanges.DismissWithButton("Yes"));
            WaitForDocumentLoaded();
            var settings = App.Document.Settings.PeptideSettings;
            Assert.AreEqual(LIBRARY_PHOSPHO, settings.Libraries.LibrarySpecs.Single().Name);
            Assert.AreEqual(1, settings.Modifications.StaticModifications.Count);
            Assert.IsFalse(settings.Modifications.AllHeavyModifications.Any());

            FilterPeptides(explorer, "AISS", 2);
            TakeSpectrumScreenshots(explorer, 15);
            return explorer;
        }

        // The spectra of the two peptides listed
        private void TakeSpectrumScreenshots(IUiWindow explorer, int firstNumber)
        {
            var peptides = explorer.GetOptions(PEPTIDE_LIST);
            for (int i = 0; i < peptides.Length; i++)
            {
                Completed(explorer.SetValue(PEPTIDE_LIST, peptides[i]));
                TakeScreenshot(explorer, firstNumber + i, GRAPH_WIDTH + 185, EXPLORER_HEIGHT);
            }
        }

        private void ShowNeutralLosses(IUiWindow explorer)
        {
            var lossText = Math.Round(-new FragmentLoss("H3PO4").MonoisotopicMass, 1).ToString(CultureInfo.CurrentCulture);
            VerifyIonLabels(explorer, lossText, new[] { 15, 18 }, new[] { 0, 0 });

            var peptideSettings = OpenPeptideSettings("Modifications");
            var editMods = Opened(peptideSettings.ClickButton(EditStructuralList), "EditListDlg");
            var editMod = Opened(editMods.ClickButton("Add..."), "EditStaticModDlg");
            Completed(editMod.SetValue("Name", "Phospho"));
            Completed(editMod.SetValue("Name", PHOSPHO));
            Completed(editMod.SetValue("Amino acid", "S, T"));
            Completed(editMod.SetValue("Variable", true.ToString()));
            Completed(editMod.SetValue("Chemical formula", "HO3P"));
            var losses = editMod.GetOptions("Losses");
            Assert.AreEqual(1, losses.Length);
            var editLoss = Opened(editMod.ClickButton("Add neutral loss"), "EditFragmentLossDlg");
            Completed(editLoss.SetValue("Loss chemical formula", "H2O"));
            Completed(editLoss.DismissWithAcceptButton());
            Assert.AreEqual(2, editMod.GetOptions("Losses").Length);
            Completed(editMod.ClickButton("Delete neutral loss"));
            CollectionAssert.AreEqual(losses, editMod.GetOptions("Losses"));
            TakeScreenshot(editMod, 17);
            Completed(editMod.DismissWithAcceptButton());
            Completed(editMods.DismissWithAcceptButton());
            Completed(peptideSettings.CheckItem(STRUCTURAL_LIST, PHOSPHO, true));
            Completed(peptideSettings.DismissWithAcceptButton());
            Assert.AreEqual(2, App.Document.Settings.PeptideSettings.Modifications.StaticModifications.Count);

            // The peptides now match the settings, and their fragments with the loss are labeled
            VerifyIonLabels(explorer, lossText, new[] { 27, 33 }, new[] { 12, 15 });
            Completed(explorer.ClickMenuItem(null, "Precursor"));
            Assert.IsTrue(Settings.Default.ShowPrecursorIon);
            VerifyIonLabels(explorer, lossText, new[] { 28, 35 }, new[] { 13, 16 });
            Assert.IsTrue(GetLabels(explorer).Any(label => label.Contains(IonType.precursor.GetLocalizedString() + @" " + lossText)));
            TakeSpectrumScreenshots(explorer, 18);
        }

        // How many ions of the spectrum of each peptide listed are labeled, and how many of them have a neutral loss
        private static void VerifyIonLabels(IUiWindow explorer, string lossText, int[] labelCounts, int[] lossCounts)
        {
            var peptides = explorer.GetOptions(PEPTIDE_LIST);
            Assert.AreEqual(labelCounts.Length, peptides.Length);
            for (int i = 0; i < peptides.Length; i++)
            {
                Completed(explorer.SetValue(PEPTIDE_LIST, peptides[i]));
                var labels = GetLabels(explorer);
                Assert.AreEqual(labelCounts[i], labels.Length, peptides[i]);
                Assert.AreEqual(lossCounts[i], labels.Count(label => label.Contains(lossText)), peptides[i]);
            }
        }

        private static string[] GetLabels(IUiWindow explorer)
        {
            return explorer.GetGraphPanes().Single().Labels.ToArray();
        }

        // Matching Library Peptides to Proteins, p. 18
        private void AddAllPeptides(IUiWindow explorer)
        {
            const string proteomeName = "Human (mini)";
            var peptideSettings = OpenPeptideSettings("Digestion");
            var buildProteome = Opened(peptideSettings.SetValue("Background proteome", @"<Add...>"), "BuildBackgroundProteomeDlg");
            Completed(buildProteome.SetValue("Proteome file", GetTestPath(@"human.protdb")));
            Completed(buildProteome.SetValue("Name", proteomeName));
            TakeScreenshot(buildProteome, 20);
            Completed(buildProteome.DismissWithAcceptButton());
            Completed(peptideSettings.SetValue("Max missed cleavages", 2.ToString(CultureInfo.CurrentCulture)));
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForBackgroundProteomeLoaderCompleted();
            WaitForDocumentLoaded();

            // A page of the library's peptides
            FilterPeptides(explorer, string.Empty, 100);
            Completed(explorer.SetValue("Associate proteins", true.ToString()));
            var document = App.Document;
            var upgrade = OpenedNext(explorer.ClickButton("Add All..."), UiName == UI_WINFORMS ? "AlertDlg" : "MultiButtonMsgDlg");
            var filterDlg = OpenedNext(upgrade.DismissWithButton("Yes"), "FilterMatchedPeptidesDlg");
            Completed(filterDlg.SetValue("Add to only the first matching protein", true.ToString()));
            Completed(filterDlg.SetValue("Add to a peptide list", true.ToString()));
            Completed(filterDlg.SetValue("Include all peptides", true.ToString()));
            var questions = string.Join(Environment.NewLine, filterDlg.GetTexts());
            foreach (int count in new[] { 163, 2, 176 })
                StringAssert.Contains(questions, count.ToString(CultureInfo.CurrentCulture) + @" peptides");
            TakeScreenshot(filterDlg, 21);
            var confirm = OpenedNext(filterDlg.DismissWithAcceptButton(), "MultiButtonMsgDlg");
            TakeScreenshot(confirm, 22);
            Completed(confirm.DismissWithButton("Add All"));
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the library's peptides added");
            Completed(explorer.DismissWithCancelButton());
            WaitForDocumentLoaded();
            AssertEx.IsDocumentState(App.Document, null, 250, 346, 347, 1041);
            TakeScreenshot(App.MainWindow, 23, 1200, 800);
            TakeCoverScreenshot();
        }
    }
}

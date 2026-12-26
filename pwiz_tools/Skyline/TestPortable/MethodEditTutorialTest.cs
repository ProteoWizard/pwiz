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
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The parts of the Targeted Method Editing tutorial that every user interface has, as TestTutorial's
    /// MethodEditTutorialTest walks them, through <see cref="ISkylineApp"/> alone: the public spectral library
    /// added to the libraries with the Library tab's Edit list, the Digestion tab, the proteins of a FASTA file
    /// added with File > Import > FASTA, keeping the proteins with no peptides, the transition settings, the
    /// peptides per protein limited by their rank in the library, Refine > Remove Empty Proteins, the background
    /// proteome built from a FASTA file, a protein list and a peptide list added with Edit > Insert,
    /// Refine > Advanced, and Edit > Unique Peptides. The library the tutorial builds from search results is left
    /// out, so the FASTA proteins are picked by the public library alone. The method is not named
    /// TestMethodEditTutorial because TestRunner requires test names to be unique.
    /// </summary>
    [TestClass]
    public class MethodEditTutorialTest : AbstractTutorialAppTest
    {
        private const string YEAST_GPM = "Yeast (GPM)";
        private const string LIBRARY_LIST = "Libraries";
        private const string YEAST = "Yeast";
        private const int PROTEOME_WAIT_MILLIS = 120 * 1000;

        [TestMethod]
        public void TestMethodEditTutorialPortable()
        {
            TutorialName = "MethodEdit";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/MethodEdit.zip" };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath)
        {
            return Path.Combine(TestFilesDirs[0].FullPath, @"MethodEdit", relativePath);
        }

        protected override void DoTest()
        {
            App.NewDocument();
            AddPublicLibrary();
            BuildBackgroundProteome();
            ImportFasta();
            ChangeTransitionSettings();
            LimitPeptidesPerProtein();
            RemoveEmptyProteins();
            InsertProteinList();
            InsertPeptideList();
            RefineMinTransitions();
            CheckPeptideUniqueness();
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

        // Using a Public Spectral Library, p. 9: the GPM library added to the libraries and checked, with the
        // digestion as a new document has it
        private void AddPublicLibrary()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Digestion"));
            Assert.AreEqual(0.ToString(CultureInfo.CurrentCulture), peptideSettings.GetValue("Max missed cleavages"));
            Completed(peptideSettings.ClickButton("Library"));
            var editList = Opened(peptideSettings.ClickButton("Edit list..."), "EditListDlg");
            var editLibrary = Opened(editList.ClickButton("Add..."), "EditLibraryDlg");
            Completed(editLibrary.SetValue("Name", YEAST_GPM));
            Completed(editLibrary.SetValue("Path", GetTestPath(@"Library\yeast_cmp_20.hlf")));
            Completed(editLibrary.DismissWithAcceptButton());
            Completed(editList.DismissWithAcceptButton());
            Completed(peptideSettings.CheckItem(LIBRARY_LIST, YEAST_GPM, true));
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded();

            var libraries = App.Document.Settings.PeptideSettings.Libraries;
            Assert.AreEqual(1, libraries.LibrarySpecs.Count);
            Assert.AreEqual(YEAST_GPM, libraries.LibrarySpecs[0].Name);
            Assert.IsInstanceOfType(libraries.LibrarySpecs[0], typeof(XHunterLibSpec));
            Assert.AreEqual(PeptidePick.library, libraries.Pick);
            Assert.IsTrue(libraries.IsLoaded);
        }

        // Creating a Background Proteome File, p. 3: an empty proteome file made with Create..., and the proteins of
        // the yeast FASTA file added to it, 61 of them repeated sequences
        private void BuildBackgroundProteome()
        {
            string proteomePath = GetTestPath(@"FASTA\Yeast.protdb");
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Digestion"));
            var buildProteome = Opened(peptideSettings.SetValue("Background proteome", @"<Add...>"), "BuildBackgroundProteomeDlg");
            Completed(buildProteome.SetValue("Name", YEAST));
            var createDialog = Opened(buildProteome.ClickButton("Create..."), "Dialog:");
            Completed(createDialog.SetValue("File name", proteomePath));
            Completed(createDialog.DismissWithAcceptButton());
            WaitForCondition(() => proteomePath == buildProteome.GetValue("Proteome file"), message: @"Expecting " + proteomePath);
            var addDialog = Opened(buildProteome.ClickButton("Add File..."), "Dialog:");
            Completed(addDialog.SetValue("File name", GetTestPath(@"FASTA\sgd_yeast.fasta")));
            // The message may show before the click is over, as in WinForms, or after it
            var added = addDialog.DismissWithAcceptButton();
            Assert.IsTrue(added.Completed || added.FormId.StartsWith(@"MessageDlg:"), added.FormId);
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(@"MessageDlg:")), PROTEOME_WAIT_MILLIS,
                @"Expecting the repeated sequences message");
            var repeatsDlg = FindWindow("MessageDlg");
            // The form's detail is cut short, so its first sentence, with the count, is compared
            string repeatsMessage = string.Format(Resources.BuildBackgroundProteomeDlg_AddFastaFile_The_added_file_included__0__repeated_protein_sequences__Their_names_were_added_as_aliases_to_ensure_the_protein_list_contains_only_one_copy_of_each_sequence_, 61);
            StringAssert.Contains(repeatsDlg.GetFormInfo().DetailedMessage, repeatsMessage.Substring(0, repeatsMessage.IndexOf('.') + 1));
            Completed(repeatsDlg.DismissWithAcceptButton());
            CollectionAssert.AreEqual(new[] { @"sgd_yeast.fasta" }, buildProteome.GetOptions("FASTA files"));
            Completed(buildProteome.DismissWithAcceptButton());
            Assert.AreEqual(YEAST, peptideSettings.GetValue("Background proteome"));
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForBackgroundProteomeLoaderCompleted(PROTEOME_WAIT_MILLIS);
            WaitForDocumentLoaded();

            var backgroundProteome = App.Document.Settings.PeptideSettings.BackgroundProteome;
            Assert.AreEqual(YEAST, backgroundProteome.Name);
            Assert.AreEqual(proteomePath, backgroundProteome.DatabasePath);
        }

        // Pasting FASTA Sequences, p. 5: the tutorial pastes the file's text, which File > Import > FASTA reads
        // the same way; the proteins with no peptides in the library are kept
        private void ImportFasta()
        {
            var openDialog = Opened(App.ClickMainMenuItem("File > Import > FASTA..."), "Dialog:");
            Completed(openDialog.SetValue("File name", GetTestPath(@"FASTA\Fasta.txt")));
            var emptyProteins = OpenedNext(openDialog.DismissWithAcceptButton(), "EmptyProteinsDlg");
            Completed(emptyProteins.DismissWithButton("Keep"));
            WaitForCondition(() => App.Document.MoleculeGroupCount > 0, message: @"Expecting the FASTA proteins");
            WaitForDocumentLoaded();

            var document = App.Document;
            Assert.AreEqual(35, document.MoleculeGroupCount);
            Assert.AreEqual(161, document.MoleculeCount);
            Assert.AreEqual(161, document.MoleculeTransitionGroupCount);
            Assert.AreEqual(481, document.MoleculeTransitionCount);
        }

        // Transition Settings, p. 7: precursors of charge 2 and 3, singly charged b and y ions, and the 5 most
        // intense of them in the library spectrum
        private void ChangeTransitionSettings()
        {
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Filter"));
            Completed(transitionSettings.SetValue("Precursor charges", @"2, 3"));
            Completed(transitionSettings.SetValue("Ion charges", 1.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Ion types", @"y, b"));
            Completed(transitionSettings.ClickButton("Library"));
            Completed(transitionSettings.SetValue("product ions", 5.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded();

            var settings = App.Document.Settings.TransitionSettings;
            CollectionAssert.AreEqual(new[] { Adduct.DOUBLY_PROTONATED, Adduct.TRIPLY_PROTONATED }, settings.Filter.PeptidePrecursorCharges.ToArray());
            CollectionAssert.AreEqual(new[] { Adduct.SINGLY_PROTONATED }, settings.Filter.PeptideProductCharges.ToArray());
            CollectionAssert.AreEqual(new[] { IonType.y, IonType.b }, settings.Filter.PeptideIonTypes.ToArray());
            Assert.AreEqual(5, settings.Libraries.IonCount);
            Assert.AreEqual(@"35/180/216/1036", DocumentCounts);
        }

        // Limiting Peptides per Protein, p. 11: the peptides ranked by their expect scores in the library, at
        // most 3 for each protein
        private void LimitPeptidesPerProtein()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Library"));
            Completed(peptideSettings.SetValue("Rank peptides by", XHunterLibSpec.PEP_RANK_EXPECT.Label));
            Completed(peptideSettings.SetValue("Limit peptides per protein", true.ToString()));
            Completed(peptideSettings.SetValue("Peptides", 3.ToString(CultureInfo.CurrentCulture)));
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded();

            var document = App.Document;
            var libraries = document.Settings.PeptideSettings.Libraries;
            Assert.AreEqual(XHunterLibSpec.PEP_RANK_EXPECT, libraries.RankId);
            Assert.AreEqual(3, libraries.PeptideCount);
            Assert.AreEqual(@"35/47/47/223", DocumentCounts);
            Assert.IsTrue(document.MoleculeGroups.All(protein => protein.MoleculeCount <= 3));
        }

        // Limiting Peptides per Protein, p. 11: the proteins left with no peptides removed
        private void RemoveEmptyProteins()
        {
            Completed(App.ClickMainMenuItem("Refine > Remove Empty Proteins"));
            Assert.AreEqual(@"19/47/47/223", DocumentCounts);
            Assert.IsTrue(App.Document.MoleculeGroups.All(protein => protein.MoleculeCount > 0));
        }

        // Inserting a Protein List, p. 11: proteins named alone, their sequences found in the background proteome,
        // added after the last protein; then the proteins with no peptides removed
        private void InsertProteinList()
        {
            int proteinCount = App.Document.MoleculeGroupCount;
            App.SelectedPath = new IdentityPath(App.Document.MoleculeGroups.Last().PeptideGroup);
            var pasteDlg = Opened(App.ClickMainMenuItem("Edit > Insert > Proteins..."), "PasteDlg");
            Completed(pasteDlg.SetCurrentCellAddress(null, 0, 0));
            Completed(pasteDlg.SetGridText(null, File.ReadAllText(GetTestPath(@"FASTA\Protein list.txt"))));
            Completed(pasteDlg.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.MoleculeGroupCount > proteinCount, message: @"Expecting the proteins");
            WaitForDocumentLoaded();
            Assert.AreEqual(@"36/58/58/278", DocumentCounts);

            Completed(App.ClickMainMenuItem("Refine > Remove Empty Proteins"));
            Assert.AreEqual(@"24/58/58/278", DocumentCounts);
        }

        // Inserting a Peptide List, p. 13: the peptides listed added in front of the first protein
        private void InsertPeptideList()
        {
            int peptideCount = App.Document.MoleculeCount;
            App.SelectedPath = new IdentityPath(App.Document.MoleculeGroups.First().PeptideGroup);
            var pasteDlg = Opened(App.ClickMainMenuItem("Edit > Insert > Peptides..."), "PasteDlg");
            Completed(pasteDlg.SetCurrentCellAddress(null, 0, 0));
            Completed(pasteDlg.SetGridText(null, File.ReadAllText(GetTestPath(@"FASTA\Peptide List.txt"))));
            Completed(pasteDlg.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.MoleculeCount > peptideCount, message: @"Expecting the peptides");
            WaitForDocumentLoaded();
            Assert.AreEqual(@"25/70/70/338", DocumentCounts);
        }

        // Simple Refinement, p. 16: the precursors with fewer than 5 transitions removed
        private void RefineMinTransitions()
        {
            var refineDlg = Opened(App.ClickMainMenuItem("Refine > Advanced..."), "RefineDlg");
            Completed(refineDlg.SetValue("Min transitions per precursor", 5.ToString(CultureInfo.CurrentCulture)));
            Completed(refineDlg.DismissWithAcceptButton());
            Assert.AreEqual(@"25/64/64/320", DocumentCounts);
            Assert.IsTrue(App.Document.MoleculeTransitionGroups.All(precursor => precursor.TransitionCount >= 5));
        }

        // Checking Peptide Uniqueness, p. 18: the one peptide of the second to last protein is found in other
        // proteins of the background proteome, 5 of them; OK with it still included leaves the document as it was,
        // and the protein is deleted
        private void CheckPeptideUniqueness()
        {
            var document = App.Document;
            var protein = document.MoleculeGroups.ElementAt(document.MoleculeGroupCount - 2);
            App.SelectedPath = new IdentityPath(protein.PeptideGroup);
            var uniquePeptides = Opened(App.ClickMainMenuItem("Edit > Unique Peptides..."), "UniquePeptidesDlg");
            WaitForCondition(() => Rows(uniquePeptides).Length == 1, PROTEOME_WAIT_MILLIS, @"Expecting the peptide's row");
            Assert.AreEqual(7, Header(uniquePeptides).Length);
            Completed(uniquePeptides.DismissWithAcceptButton());
            Assert.AreSame(document, App.Document);
            Completed(App.ClickMainMenuItem("Edit > Delete"));
            WaitForCondition(() => App.Document.MoleculeGroupCount < document.MoleculeGroupCount, message: @"Expecting the protein deleted");
            Assert.AreEqual(@"24/63/63/315", DocumentCounts);
        }
    }
}

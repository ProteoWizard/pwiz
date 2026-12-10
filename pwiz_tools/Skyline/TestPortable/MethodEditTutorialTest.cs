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
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The parts of the Targeted Method Editing tutorial that every user interface has, as TestTutorial's
    /// MethodEditTutorialTest walks them, through <see cref="ISkylineApp"/> alone: the public spectral library
    /// added to the libraries with the Library tab's Edit list, the Digestion tab, the proteins of a FASTA file
    /// added with File > Import > FASTA, keeping the proteins with no peptides, and the peptides per protein
    /// limited by their rank in the library. The library the tutorial builds from search results, and the
    /// background proteome it builds, are left out, so the FASTA proteins are picked by the public library
    /// alone. The method is not named TestMethodEditTutorial because TestRunner requires test names to be
    /// unique.
    /// </summary>
    [TestClass]
    public class MethodEditTutorialTest : AbstractTutorialAppTest
    {
        private const string YEAST_GPM = "Yeast (GPM)";
        private const string LIBRARY_LIST = "Libraries";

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
            ImportFasta();
            LimitPeptidesPerProtein();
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
            Assert.AreEqual(35, document.MoleculeGroupCount);
            Assert.AreEqual(45, document.MoleculeCount);
            Assert.AreEqual(45, document.MoleculeTransitionGroupCount);
            Assert.AreEqual(135, document.MoleculeTransitionCount);
            Assert.IsTrue(document.MoleculeGroups.All(protein => protein.MoleculeCount <= 3));
        }
    }
}

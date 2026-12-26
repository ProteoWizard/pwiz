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

using pwiz.SkylineTestUtil;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Targeted Method Editing tutorial, as TestTutorial's MethodEditTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone. The FASTA file and the peptide list the tutorial pastes are read with
    /// File > Import > FASTA.
    /// </summary>
    [TestClass]
    public class MethodEditTutorialTest : AbstractTutorialAppTest
    {
        private const string YEAST_ATLAS = "Yeast (Atlas)";
        private const string YEAST_GPM = "Yeast (GPM)";
        private const string TARGETS = "Targets";
        private const string PRIMARY_PEPTIDES = "Primary Peptides";
        private const string PROTEIN_YBL087C = "YBL087C";
        private const string SCIEX = "SCIEX";
        private const string LIBRARY_LIST = "Libraries";
        private const string YEAST = "Yeast";
        private const int PROTEOME_WAIT_MILLIS = 120 * 1000;

        [TestMethod]
        public void TestMethodEditTutorialPortable()
        {
            TutorialName = "MethodEdit";
            TestFilesZipPaths = new[]
            {
                @"https://skyline.ms/tutorials/MethodEdit.zip",
                @"TestTutorial\MethodEditCSVs.zip"
            };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath)
        {
            return Path.Combine(TestFilesDirs[0].FullPath, @"MethodEdit", relativePath);
        }

        protected override void DoTest()
        {
            App.NewDocument();
            GivePeptideInformation();
            ImportFasta();
            ChangeTransitionSettings();
            AddPublicLibrary();
            LimitPeptidesPerProtein();
            RemoveEmptyProteins();
            InsertProteinList();
            AddPeptideList();
            InsertPeptideList();
            FindPoorMatch();
            RefineMinTransitions();
            CheckPeptideUniqueness();
            CompleteTargets();
            PickPeptide();
            PickTransitions();
            DragProtein();
            ShowDataTips();
            ExportTransitionLists();
        }

        private IUiWindow TargetsForm => App.OpenWindows.First(window => window.FormId.StartsWith(@"SequenceTreeForm"));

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

        // Creating a MS/MS Spectral Library, p. 1, and Creating a Background Proteome File, p. 3, in one visit to the
        // Peptide Settings
        private void GivePeptideInformation()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            BuildLibrary(peptideSettings);
            TakeScreenshot(peptideSettings, 1);
            BuildBackgroundProteome(peptideSettings);
            TakeScreenshot(peptideSettings, 3);
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForBackgroundProteomeLoaderCompleted(PROTEOME_WAIT_MILLIS);
            WaitForDocumentLoaded();

            var settings = App.Document.Settings.PeptideSettings;
            Assert.AreEqual(YEAST, settings.BackgroundProteome.Name);
            Assert.AreEqual(ProteomePath, settings.BackgroundProteome.DatabasePath);
            Assert.AreEqual(YEAST_ATLAS, settings.Libraries.LibrarySpecs.Single().Name);
        }

        private void BuildLibrary(IUiWindow peptideSettings)
        {
            Completed(peptideSettings.ClickButton("Library"));
            var buildLibrary = Opened(peptideSettings.ClickButton("Build..."), "BuildLibraryDlg");
            Completed(buildLibrary.SetValue("Name", YEAST_ATLAS));
            Completed(buildLibrary.SetValue("Output path", GetTestPath(@"Library\" + YEAST_ATLAS + BiblioSpecLiteSpec.EXT)));
            Completed(buildLibrary.ClickButton("Next >"));
            var addFiles = Opened(buildLibrary.ClickButton("Add Files..."), "Dialog:");
            Completed(addFiles.SetValue("File name", GetTestPath(@"Yeast_atlas\interact-prob.pep.xml")));
            Completed(addFiles.DismissWithAcceptButton());
            // The threshold shows once the file's score type is read
            WaitForCondition(() => Rows(buildLibrary).Count(row => double.TryParse(row[2], out _)) == 1, PROTEOME_WAIT_MILLIS,
                @"Expecting the score type of the search results");
            Completed(buildLibrary.SetCurrentCellAddress(null, 2, 0));
            Completed(buildLibrary.SetGridText(null, 0.95.ToString(CultureInfo.CurrentCulture)));
            Completed(buildLibrary.ClickButton("Finish"));
            WaitForCondition(() => peptideSettings.GetOptions(LIBRARY_LIST).Contains(YEAST_ATLAS), PROTEOME_WAIT_MILLIS,
                @"Expecting the library to be built");
            Completed(peptideSettings.CheckItem(LIBRARY_LIST, YEAST_ATLAS, true));
        }

        private string ProteomePath => GetTestPath(@"FASTA\Yeast.protdb");

        // Creating a Background Proteome File, p. 3: an empty proteome file made with Create..., and the proteins of
        // the yeast FASTA file added to it, 61 of them repeated sequences
        private void BuildBackgroundProteome(IUiWindow peptideSettings)
        {
            string proteomePath = ProteomePath;
            Completed(peptideSettings.ClickButton("Digestion"));
            Assert.AreEqual(0.ToString(CultureInfo.CurrentCulture), peptideSettings.GetValue("Max missed cleavages"));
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
            TakeScreenshot(buildProteome, 2);
            Completed(buildProteome.DismissWithAcceptButton());
            Assert.AreEqual(YEAST, peptideSettings.GetValue("Background proteome"));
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

            Assert.AreEqual(@"35/25/25/75", DocumentCounts);
            Assert.AreEqual(3, GetPeptide(RANKED_PEPTIDE).TransitionCount);
            if (IsTakingScreenshots)
                Completed(App.ClickMainMenuItem("View > Library Match"));
            var protein = App.Document.MoleculeGroups.ElementAt(3);
            var peptide = protein.Molecules.First();
            var precursor = peptide.TransitionGroups.First();
            App.SelectedPath = new IdentityPath(protein.PeptideGroup, peptide.Peptide);
            TakeScreenshot(App.MainWindow, 4, 1021, 504);
            if (IsTakingScreenshots)
            {
                Settings.Default.ShowBIons = true;
                App.SelectedPath = new IdentityPath(protein.PeptideGroup, peptide.Peptide, precursor.TransitionGroup, precursor.Transitions.ElementAt(1).Transition);
                TakeScreenshot(App.MainWindow, 5, 1021, 504);
            }
        }

        private const string RANKED_PEPTIDE = "VDIIANDQGNR";

        private PeptideDocNode GetPeptide(string sequence) => App.Document.Peptides.First(peptide => peptide.Peptide.Sequence == sequence);

        // Transition Settings, p. 7: precursors of charge 2 and 3, singly charged b and y ions, and the 5 most
        // intense of them in the library spectrum
        private void ChangeTransitionSettings()
        {
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Filter"));
            Completed(transitionSettings.SetValue("Precursor charges", @"2, 3"));
            Completed(transitionSettings.SetValue("Ion charges", 1.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Ion types", @"y, b"));
            TakeScreenshot(transitionSettings, 6);
            Completed(transitionSettings.ClickButton("Library"));
            Completed(transitionSettings.SetValue("product ions", 5.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(transitionSettings, 7);
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded();

            var settings = App.Document.Settings.TransitionSettings;
            CollectionAssert.AreEqual(new[] { Adduct.DOUBLY_PROTONATED, Adduct.TRIPLY_PROTONATED }, settings.Filter.PeptidePrecursorCharges.ToArray());
            CollectionAssert.AreEqual(new[] { Adduct.SINGLY_PROTONATED }, settings.Filter.PeptideProductCharges.ToArray());
            CollectionAssert.AreEqual(new[] { IonType.y, IonType.b }, settings.Filter.PeptideIonTypes.ToArray());
            Assert.AreEqual(5, settings.Libraries.IonCount);
            Assert.AreEqual(@"35/28/31/155", DocumentCounts);
            Assert.AreEqual(5, GetPeptide(RANKED_PEPTIDE).TransitionCount);
            TakeTopLeftScreenshot(TargetsForm, 8, 262, 366);
        }

        // Using a Public Spectral Library, p. 9: the GPM library added to the one built, and both checked
        private void AddPublicLibrary()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Library"));
            var editList = Opened(peptideSettings.ClickButton("Edit list..."), "EditListDlg");
            var editLibrary = Opened(editList.ClickButton("Add..."), "EditLibraryDlg");
            Completed(editLibrary.SetValue("Name", YEAST_GPM));
            Completed(editLibrary.SetValue("Path", GetTestPath(@"Library\yeast_cmp_20.hlf")));
            Completed(editLibrary.DismissWithAcceptButton());
            Completed(editList.DismissWithAcceptButton());
            Completed(peptideSettings.CheckItem(LIBRARY_LIST, YEAST_GPM, true));
            TakeScreenshot(peptideSettings, 9);
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded();

            var libraries = App.Document.Settings.PeptideSettings.Libraries;
            CollectionAssert.AreEqual(new[] { YEAST_ATLAS, YEAST_GPM }, libraries.LibrarySpecs.Select(spec => spec.Name).ToArray());
            Assert.IsInstanceOfType(libraries.LibrarySpecs[1], typeof(XHunterLibSpec));
            Assert.AreEqual(PeptidePick.library, libraries.Pick);
            Assert.IsTrue(libraries.IsLoaded);
            Assert.AreEqual(@"35/182/219/1058", DocumentCounts);
        }

        // Limiting Peptides per Protein, p. 11: the peptides ranked by their expect scores in the library, at
        // most 3 for each protein
        private void LimitPeptidesPerProtein()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Library"));
            Completed(peptideSettings.CheckItem(LIBRARY_LIST, YEAST_ATLAS, false));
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
            TakeScreenshot(pasteDlg, 10, 807, 550);
            Completed(pasteDlg.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.MoleculeGroupCount > proteinCount, message: @"Expecting the proteins");
            WaitForDocumentLoaded();
            Assert.AreEqual(@"36/58/58/278", DocumentCounts);

            Completed(App.ClickMainMenuItem("Refine > Remove Empty Proteins"));
            Assert.AreEqual(@"24/58/58/278", DocumentCounts);
        }

        // Inserting a Peptide List, p. 13: the peptides listed added to one new list in front of the first protein, which
        // gets a name of its own by typing it, and both changes undone
        private void AddPeptideList()
        {
            var document = App.Document;
            App.SelectedPath = new IdentityPath(document.MoleculeGroups.First().PeptideGroup);
            string listPath = GetTestPath(@"FASTA\Peptide List.fasta");
            File.WriteAllText(listPath, TextUtil.LineSeparate(@">>peptides1", File.ReadAllText(GetTestPath(@"FASTA\Peptide List.txt"))));
            var openDialog = Opened(App.ClickMainMenuItem("File > Import > FASTA..."), "Dialog:");
            Completed(openDialog.SetValue("File name", listPath));
            Completed(openDialog.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.MoleculeGroupCount > document.MoleculeGroupCount, message: @"Expecting the peptide list");
            WaitForDocumentLoaded();
            Assert.AreEqual(@"25/70/70/338", DocumentCounts);
            var list = App.Document.MoleculeGroups.First();
            Assert.IsTrue(list.IsPeptideList);

            App.SelectedPath = new IdentityPath(list.PeptideGroup);
            var targets = TargetsForm;
            Completed(targets.SendText(TARGETS, PRIMARY_PEPTIDES));
            Completed(targets.SendKeyStroke(TARGETS, "Enter"));
            Assert.AreEqual(PRIMARY_PEPTIDES, App.Document.MoleculeGroups.First().Name);
            FindTarget("TLTAQSMQNSTQSAPNK");
            TakeScreenshot(App.MainWindow, 11, 1021, 504);
            App.UndoRedo(-2);
            WaitForDocumentLoaded();
            Assert.AreEqual(@"24/58/58/278", DocumentCounts);
        }

        // Inserting a Peptide List, p. 13: the peptides listed added to proteins of their own,
        // found in the background proteome, in front of the first protein
        private void InsertPeptideList()
        {
            int peptideCount = App.Document.MoleculeCount;
            App.SelectedPath = new IdentityPath(App.Document.MoleculeGroups.First().PeptideGroup);
            var pasteDlg = Opened(App.ClickMainMenuItem("Edit > Insert > Peptides..."), "PasteDlg");
            Completed(pasteDlg.SetCurrentCellAddress(null, 0, 0));
            Completed(pasteDlg.SetGridText(null, File.ReadAllText(GetTestPath(@"FASTA\Peptide List.txt"))));
            TakeScreenshot(pasteDlg, 12, 807, 430);
            Completed(pasteDlg.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.MoleculeCount > peptideCount, message: @"Expecting the peptides");
            WaitForDocumentLoaded();
            Assert.AreEqual(@"35/70/70/338", DocumentCounts);
        }

        // Simple Refinement, p. 16: a peptide whose library spectrum has 1 matching y-ion and 1 matching b-ion
        private void FindPoorMatch()
        {
            FindTarget("IPEE");
            var peptide = (PeptideDocNode)App.Document.FindNode(App.SelectedPath.GetPathTo((int)SrmDocument.Level.Molecules));
            StringAssert.Contains(peptide.Peptide.Sequence, "IPEE");
            if (IsTakingScreenshots)
                TakeScreenshot(App.OpenWindows.Single(window => window.FormId.Contains("Library Match")), 13, 412, 383);
        }

        // Simple Refinement, p. 16: the precursors with fewer than 5 transitions removed
        private void RefineMinTransitions()
        {
            var refineDlg = Opened(App.ClickMainMenuItem("Refine > Advanced..."), "RefineDlg");
            Completed(refineDlg.SetValue("Min transitions per precursor", 5.ToString(CultureInfo.CurrentCulture)));
            Completed(refineDlg.DismissWithAcceptButton());
            Assert.AreEqual(@"35/64/64/320", DocumentCounts);
            TakeCornerScreenshot(App.MainWindow, 14, 274, 23);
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
            TakeScreenshot(uniquePeptides, 15, 705, 285);
            Completed(uniquePeptides.DismissWithAcceptButton());
            Assert.AreSame(document, App.Document);
            Completed(App.ClickMainMenuItem("Edit > Delete"));
            WaitForCondition(() => App.Document.MoleculeGroupCount < document.MoleculeGroupCount, message: @"Expecting the protein deleted");
            Assert.AreEqual(@"34/63/63/315", DocumentCounts);
        }

        // Direct Document Editing, p. 20: a protein added by typing a part of its name, another by a part of its
        // description, and one more peptide of that one by the start of its sequence, each completed from the
        // background proteome
        private void CompleteTargets()
        {
            CompleteTarget("ybl087", 16);
            Assert.AreEqual(PROTEIN_YBL087C, App.Document.MoleculeGroups.Last().Name);
            CompleteTarget("eft2", 17);
            Assert.AreEqual("YDR385W", App.Document.MoleculeGroups.Last().Name);
            var peptides = App.Document.MoleculeGroups.Last().Molecules.Select(peptide => peptide.Peptide.Sequence).ToArray();
            CompleteTarget("IQGP", null);
            var protein = App.Document.MoleculeGroups.Last();
            Assert.AreEqual("YDR385W", protein.Name);
            string added = protein.Molecules.Select(peptide => peptide.Peptide.Sequence).Except(peptides).Single();
            Assert.AreEqual("IQGPNYVPGK", added);
            Assert.AreEqual("K.AYLPVNESFGFTGELR.Q [770, 785]", protein.Molecules.Last().Peptide.ToString());
            TakeTopLeftScreenshot(TargetsForm, 18, 311, 165);
        }

        // Types on the blank element at the end of the targets, and adds the first of the matches offered
        private void CompleteTarget(string text, int? screenshotNumber)
        {
            const string completionForm = "StatementCompletionForm";
            WaitForDocumentLoaded();
            var document = App.Document;
            var targets = TargetsForm;
            Completed(targets.SendKeyStroke(TARGETS, "End"));
            targets.SendText(TARGETS, text);
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(completionForm)), message: @"Expecting matches for " + text);
            targets.SendKeyStroke(TARGETS, "Down");
            if (screenshotNumber.HasValue)
                TakeScreenshot(FindWindow(completionForm), screenshotNumber.Value);
            targets.SendKeyStroke(TARGETS, "Enter");
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting " + text + @" added");
            WaitForDocumentLoaded();
        }

        private IUiWindow ShowPickList(IdentityPath path)
        {
            App.SelectedPath = path;
            return Shown(() => TargetsForm.ClickMenuItem(TARGETS, "Pick Children"), "PopupPickList");
        }

        private void PickChildren(IUiWindow pickList)
        {
            var document = App.Document;
            Completed(pickList.ClickButton("OK"));
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the picked children");
        }

        // Pop-up Pick-Lists, p. 21: a peptide the settings do not pick added to a protein
        private void PickPeptide()
        {
            var protein = App.Document.PeptideGroups.Single(group => group.Name == PROTEIN_YBL087C);
            var pickList = ShowPickList(new IdentityPath(protein.PeptideGroup));
            Assert.AreEqual(protein.MoleculeCount, pickList.GetOptions(string.Empty).Length);
            Completed(pickList.ClickButton("Filter"));
            var choices = pickList.GetOptions(string.Empty);
            Assert.IsTrue(choices.Length > protein.MoleculeCount);
            Completed(pickList.CheckItem(string.Empty, choices[8], true));
            TakeScreenshot(pickList, 19);
            PickChildren(pickList);
            WaitForDocumentLoaded();
            Assert.AreEqual(@"36/71/71/355", DocumentCounts);
        }

        // Pop-up Pick-Lists, p. 21: a precursor's 2 y-ions replaced by 2 doubly charged b-ions, found by their text
        private void PickTransitions()
        {
            var protein = App.Document.PeptideGroups.Single(group => group.Name == PROTEIN_YBL087C);
            var peptide = protein.Peptides.First();
            var precursor = peptide.TransitionGroups.First();
            var precursorPath = new IdentityPath(protein.PeptideGroup, peptide.Peptide, precursor.TransitionGroup);
            var pickList = ShowPickList(precursorPath);
            foreach (var yIon in pickList.GetOptions(string.Empty).Where(choice => choice.Contains("[y")).Take(2).ToArray())
                Completed(pickList.CheckItem(string.Empty, yIon, false));
            Completed(pickList.ClickButton("Filter"));
            // WinForms shows the field when its button is clicked
            if (UiName == UI_WINFORMS)
                Completed(pickList.ClickButton("Find (Ctrl + F)"));
            Completed(pickList.SetValue(UiName == UI_WINFORMS ? "TextBox" : "Find", "b ++"));
            var choices = pickList.GetOptions(string.Empty);
            Assert.IsTrue(choices.Length > 6 && choices.All(choice => choice.Contains("b") && choice.Contains("++")), TextUtil.LineSeparate(choices));
            foreach (int i in new[] { 4, 6 })
                Completed(pickList.CheckItem(string.Empty, choices[i], true));
            TakeScreenshot(pickList, 20);
            PickChildren(pickList);
            Assert.AreEqual(@"36/71/71/355", DocumentCounts);
            var picked = (TransitionGroupDocNode)App.Document.FindNode(precursorPath);
            CollectionAssert.AreEqual(new[] { 5, 7 }, picked.Transitions.Select(transition => transition.Transition)
                .Where(transition => transition.IonType == IonType.b && transition.Charge == 2).Select(transition => transition.Ordinal).OrderBy(ordinal => ordinal).ToArray());
        }

        // Drag and Drop, p. 23: the second protein moved before the first
        private void DragProtein()
        {
            if (UiName == UI_WINFORMS)
                return;
            var proteins = App.Document.MoleculeGroups.Select(protein => protein.Name).ToList();
            Completed(TargetsForm.DragTarget(App.Document.GetPathTo(0, 1), App.Document.GetPathTo(0, 0)));
            CollectionAssert.AreEqual(new[] { proteins[1], proteins[0] }.Concat(proteins.Skip(2)).ToArray(),
                App.Document.MoleculeGroups.Select(protein => protein.Name).ToArray());
        }

        // Bigger Picture, p. 22: the tips of a protein and of a precursor, one of whose transitions is selected
        private void ShowDataTips()
        {
            var protein = App.Document.PeptideGroups.Single(group => group.Name == PROTEIN_YBL087C);
            var peptide = protein.Peptides.First();
            var precursor = peptide.TransitionGroups.First();
            var selected = precursor.Transitions.First(transition => transition.Transition.IonType == IonType.b && transition.Transition.Ordinal == 5);
            App.SelectedPath = new IdentityPath(protein.PeptideGroup, peptide.Peptide, precursor.TransitionGroup, selected.Transition);
            TakeTargetTipScreenshot(new IdentityPath(protein.PeptideGroup), 21);
            TakeTargetTipScreenshot(new IdentityPath(protein.PeptideGroup, peptide.Peptide, precursor.TransitionGroup), 22);
        }

        // Preparing to Measure, p. 25: transition lists for a SCIEX instrument, at most 75 transitions in each
        private void ExportTransitionLists()
        {
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Prediction"));
            Completed(transitionSettings.SetValue("Collision energy", SCIEX));
            Completed(transitionSettings.SetValue("Declustering potential", SCIEX));
            Completed(transitionSettings.ClickButton("Instrument"));
            Completed(transitionSettings.SetValue("Max m/z", 1800.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded();
            App.SaveDocument(GetTestPath("MethodEdit Tutorial.sky"));

            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Instrument type", ExportInstrumentType.ABI));
            Completed(exportDlg.SetValue("Multiple methods", true.ToString()));
            Completed(exportDlg.SetValue("Ignore proteins", true.ToString()));
            Completed(exportDlg.SetValue("Max transitions per sample injection", 75.ToString(CultureInfo.CurrentCulture)));
            Completed(exportDlg.SetValue("Optimizing", ExportOptimize.NONE));
            Completed(exportDlg.SetValue("Method type", ExportMethodType.Standard.GetLocalizedString()));
            TakeScreenshot(exportDlg, 23);
            const string baseName = "Yeast_list";
            const int listCount = 5;
            string ListName(int index) => string.Format(CultureInfo.InvariantCulture, @"{0}_{1:D4}.csv", baseName, index);
            var saveDialog = OpenedNext(exportDlg.ClickButton("OK"), "Dialog");
            Completed(saveDialog.SetValue("File name", GetTestPath(baseName + ".csv")));
            Completed(saveDialog.DismissWithAcceptButton());
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId == exportDlg.FormId), message: @"Expecting the export dialog to close");
            Assert.IsFalse(File.Exists(GetTestPath(ListName(listCount + 1))));
            // The lists expected are of the proteins in the order drag and drop gives them, which WinForms does not do here,
            // so the transitions of all the lists are compared, in the order of their names
            string AllTransitions(Func<string, string> getPath) => TextUtil.LineSeparate(Enumerable.Range(1, listCount)
                .SelectMany(index => File.ReadAllLines(getPath(ListName(index)))).OrderBy(line => line.Split(',')[3], StringComparer.Ordinal));
            AssertEx.FieldsEqual(AllTransitions(TestFilesDirs[1].GetTestPath), AllTransitions(GetTestPath), 6, null, true);
        }
    }
}

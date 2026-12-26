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
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Properties;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The MS1 Full-Scan Filtering tutorial, as TestTutorial's Ms1FullScanFilteringTutorial walks it, through
    /// <see cref="ISkylineApp"/> alone, with the mzML files: the Import Peptide Search wizard building the document
    /// library from the two runs' search results, importing those runs with the phosphorylation and oxidation
    /// modifications, MS1 filtering on a TOF, and the proteins of a FASTA file digested with 2 missed cleavages and
    /// associated with the peptides; then the results, two peaks integrated by hand with the isotope dot-product and
    /// mass error the original checks, the measured retention times for scheduling and a Refine > Advanced that
    /// changes nothing. In between, as the original: the library's peptides in the Library Explorer, the alignment of
    /// the runs' retention times, peaks picked by their labels in the chromatogram graphs, isotope peaks added with
    /// the transition pick list and undone, MS1 scans, library spectra, and the results cache made smaller with
    /// Minimize Results. The text of each label of the graphs and the AB SCIEX method export are left out.
    /// The method is not named TestMs1Tutorial because TestRunner requires test names to be unique.
    /// </summary>
    [TestClass]
    public class Ms1FullScanFilteringTutorialTest : AbstractTutorialAppTest
    {
        private const string WIZARD = "ImportPeptideSearchDlg";
        private const string ASSOCIATE_PROTEINS = "AssociateProteinsDlg";
        private const string MODIFICATIONS_LIST = "CheckedListBox";
        private const string NEXT = "Next >";
        private const string FINISH = "Finish";
        private const string DOCUMENT_NAME = "Ms1FilterTutorial";
        private const string SEARCH_EXT = ".group.xml";
        private static readonly string[] SEARCH_FILES = { "100803_0001_MCF7_TiB_L", "100803_0005b_MCF7_TiTip3" };
        private const string COMMON_PREFIX = "100803_000";
        private const string MINIMIZED_NAME = "Ms1FilteringTutorial-2min";
        private const string SPECTRUM = "Spectrum";
        private const int TIB_L = 0;
        private const int TIP3 = 1;
        private const int WINDOW_WIDTH = 1146, WINDOW_HEIGHT = 785;
        private const int GRAPH_WIDTH = 307, GRAPH_HEIGHT = 315;
        private const int SCAN_WIDTH = 582, SCAN_HEIGHT = 375;
        private const int MINIMIZE_WAIT_MILLIS = 60 * 1000;
        private const string PEPTIDE_LIST = "Peptide";
        private const int PEPTIDE_SSK = 8;
        private const string PEPTIDE_YGP = "YGPADVEDTTGSGATDSKDDDDIDLFGSDDEEESEEAKR";
        private const int LIBRARY_WAIT_MILLIS = 5 * 60 * 1000;
        private const int FASTA_WAIT_MILLIS = 60 * 1000;
        private const int IMPORT_WAIT_MILLIS = 8 * 60 * 1000;

        [TestMethod]
        public void TestMs1FullScanFilteringTutorialPortable()
        {
            TutorialName = "MS1Filtering";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/MS1FilteringMzml-22_2.zip" };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath) =>
            Path.Combine(TestFilesDirs[0].FullPath, @"Ms1FilteringMzml", relativePath);

        protected override void DoTest()
        {
            // A new document has the default settings the original sets, as the test starts from default settings
            App.NewDocument();
            App.SaveDocument(GetTestPath(DOCUMENT_NAME + SrmDocument.EXT));
            ImportPeptideSearch();
            VerifyResults();
            ExploreLibrary();
            ArrangeWindow();
            AlignRetentionTimes();
            AdjustPeaks();
            PickPeaks();
            ShowMs1Scans();
            ReviewPeptides();
            ZoomAndMatchSpectra();
            MinimizeResults();
            UseMeasuredRetentionTimes();
            RefineWithoutChange();
        }

        // Peptide Search, p. 3-9: the library from both runs' search results, the runs, the modifications, MS1
        // filtering on a TOF and the FASTA's proteins associated with the peptides
        private void ImportPeptideSearch()
        {
            var wizard = Opened(App.ClickMainMenuItem("File > Import > Peptide Search..."), WIZARD);
            TakeScreenshot(wizard, 1);
            foreach (var searchFile in SEARCH_FILES)
            {
                string searchPath = GetTestPath(searchFile + SEARCH_EXT);
                Assert.IsTrue(File.Exists(searchPath), string.Format(@"File {0} does not exist.", searchPath));
                var openDialog = Opened(wizard.ClickButton("Add Files..."), "Dialog");
                Completed(openDialog.SetValue("File name", searchPath));
                Completed(openDialog.DismissWithAcceptButton());
            }
            // Next is enabled once each file's score type has been read
            WaitForCondition(() => IsEnabled(wizard, NEXT), LIBRARY_WAIT_MILLIS, @"Expecting the score types to be read");
            TakeScreenshot(wizard, 2);
            wizard.ClickButton(NEXT);
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(@"MessageDlg:")), LIBRARY_WAIT_MILLIS,
                @"Expecting the library build message");
            var ambiguousDlg = FindWindow("MessageDlg");
            StringAssert.Contains(ambiguousDlg.GetFormInfo().DetailedMessage,
                Resources.BiblioSpecLiteBuilder_AmbiguousMatches_The_library_built_successfully__Spectra_matching_the_following_peptides_had_multiple_ambiguous_peptide_matches_and_were_excluded_);
            Completed(ambiguousDlg.DismissWithAcceptButton());

            string docLibPath = BiblioSpecLiteSpec.GetLibraryFileName(App.DocumentFilePath);
            Assert.IsTrue(File.Exists(docLibPath) && File.Exists(BiblioSpecLiteSpec.GetRedundantName(docLibPath)));
            var librarySettings = App.Document.Settings.PeptideSettings.Libraries;
            Assert.IsTrue(librarySettings.HasDocumentLibrary);
            // The original reads the spectra only when the file count is wrong, to say what went wrong
            WaitForCondition(() => App.Document.Settings.PeptideSettings.Libraries.IsLoaded, message: @"Expecting the library to load");
            Assert.AreEqual(SEARCH_FILES.Length, App.Document.Settings.PeptideSettings.Libraries.Libraries[0].FileCount);

            // Extract Chromatograms: both runs found beside the search results, named without their common prefix
            WaitForCondition(() => IsOnPage(wizard, "Extract Chromatograms", "Results files found"), message: @"Expecting the chromatograms page");
            TakeScreenshot(wizard, 3);
            var nameDlg = Shown(() => wizard.ClickButton(NEXT), "ImportResultsNameDlg");
            Assert.AreEqual(COMMON_PREFIX, nameDlg.GetValue("Common prefix"));
            TakeScreenshot(nameDlg, 4);
            Completed(nameDlg.DismissWithAcceptButton());

            // Add Modifications: the phosphorylations and the oxidation the search found
            WaitForCondition(() => IsOnPage(wizard, "Add Modifications", "Select / deselect all"), message: @"Expecting the modifications page");
            // Each item shows the modification's name, then its residues and mass
            var modificationItems = wizard.GetOptions(MODIFICATIONS_LIST);
            foreach (var modification in new[] { "Phospho (ST)", "Phospho (Y)", "Oxidation (M)" })
            {
                string item = modificationItems.Single(text => text.StartsWith(modification + @" = "));
                Completed(wizard.CheckItem(MODIFICATIONS_LIST, item, true));
            }
            TakeScreenshot(wizard, 5);
            Completed(wizard.ClickButton(NEXT));

            // Configure MS1 Full-Scan Settings: charges 2 to 4, on a TOF with resolving power 10,000
            WaitForCondition(() => IsOnPage(wizard, "Configure Full-Scan Settings", "Isotope peaks included"), message: @"Expecting the full-scan settings page");
            Completed(wizard.SetValue("Precursor charges", @"2, 3, 4"));
            Completed(wizard.SetValue("Precursor mass analyzer", TransitionFullScan.TOF));
            Completed(wizard.SetValue("Resolving power", (10 * 1000).ToString(CultureInfo.CurrentCulture)));
            Assert.AreEqual(FullScanPrecursorIsotopes.Count.GetLocalizedString(), wizard.GetValue("Isotope peaks included"));
            Assert.AreEqual(3.ToString(CultureInfo.CurrentCulture), wizard.GetValue("Peaks"));
            TakeScreenshot(wizard, 6);
            Completed(wizard.ClickButton(NEXT));

            // Import FASTA, the last page: trypsin, 2 missed cleavages, the 11 proteins
            // Required, since the document has no peptides of its own
            WaitForCondition(() => IsOnPage(wizard, "Import FASTA (required)", "FASTA file"), message: @"Expecting the FASTA page");
            Assert.AreEqual("Trypsin [KR | P]", wizard.GetValue("Enzyme"));
            Completed(wizard.SetValue("Max missed cleavages", 2.ToString(CultureInfo.CurrentCulture)));
            var fastaDialog = Opened(wizard.ClickButton("Browse..."), "Dialog");
            Completed(fastaDialog.SetValue("File name", GetTestPath("11_proteins.fasta")));
            Completed(fastaDialog.DismissWithAcceptButton());
            TakeScreenshot(wizard, 7);

            // Associate Proteins: the counts once the association is computed
            var document = App.Document;
            wizard.ClickButton(FINISH);
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(ASSOCIATE_PROTEINS + ":")), FASTA_WAIT_MILLIS,
                @"Expecting the Associate Proteins form");
            var associateProteins = FindWindow(ASSOCIATE_PROTEINS);
            WaitForCondition(() => IsEnabled(associateProteins, "OK"), FASTA_WAIT_MILLIS, @"Expecting the protein association");
            // The original's NewTargetsFinal counts, as the dialog's status line gives them
            var texts = associateProteins.GetTexts();
            Assert.IsTrue(texts.Contains(@"11 proteins, 50 peptides, 51 precursors, 153 transitions"), string.Join(@" | ", texts));
            TakeScreenshot(associateProteins, 8);
            // The progress window holds still at the progress the WinForms test shows
            if (IsTakingScreenshots)
            {
                App.FreezeImportProgress(new ImportProgressFreeze(90, "00:00:02", 6.05e3f,
                    new Dictionary<string, int> { { SEARCH_FILES[TIB_L], 85 }, { SEARCH_FILES[TIP3], 95 } }));
            }
            // OK starts the import, whose progress window may already show
            var finished = associateProteins.DismissWithAcceptButton();
            Assert.IsTrue(finished.Completed || finished.FormId.StartsWith(@"AllChromatogramsGraph:"),
                @"{0} is in the way: {1}", finished.FormId, finished.Message);
            WaitForCondition(() => !ReferenceEquals(document, App.Document) && App.Document.Settings.HasResults,
                message: @"Expecting the import to start");
            WaitForCondition(() => App.OpenWindows.All(window => !window.FormId.StartsWith(WIZARD + ":")),
                message: @"Expecting the wizard to close");
            if (IsTakingScreenshots)
            {
                try
                {
                    WaitForCondition(() => App.IsImportProgressFrozen, IMPORT_WAIT_MILLIS, @"Expecting the import progress to hold still");
                    TakeScreenshot(FindWindow("AllChromatogramsGraph"), 9);
                }
                finally
                {
                    App.ReleaseImportProgress();
                }
            }
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
        }

        // p. 10: the library's peptides, whose modifications are not all among the settings
        private void ExploreLibrary()
        {
            var addModifications = OpenedNext(App.ClickMainMenuItem("View > Libraries > Library Explorer"), "AddModificationsDlg");
            Assert.AreEqual(13, addModifications.GetOptions(MODIFICATIONS_LIST).Length);
            TakeScreenshot(addModifications, 10);
            Completed(addModifications.DismissWithCancelButton());
            var explorer = FindWindow("ViewLibraryDlg");
            WaitForCondition(() => explorer.GetOptions(PEPTIDE_LIST).Length > 1, message: @"Expecting the library's peptides");
            TakeScreenshot(explorer, 11, 821, 468);
            // The first peptide's spectrum is from TiTip3
            var peptides = explorer.GetOptions(PEPTIDE_LIST);
            Completed(explorer.SetValue(PEPTIDE_LIST, peptides[0]));
            var firstSpectrum = GetIntensities(explorer);
            Completed(explorer.SetValue(PEPTIDE_LIST, peptides[1]));
            CollectionAssert.AreNotEqual(firstSpectrum, GetIntensities(explorer));
            Completed(explorer.DismissWithCancelButton());
        }

        private static double[] GetIntensities(IUiWindow window) =>
            window.GetGraphPanes().First().Curves.SelectMany(curve => curve.Y).ToArray();

        private IUiWindow LibraryMatch => App.OpenWindows.Single(window => window.FormId.Contains("Library Match"));

        private string TargetsFormId => App.OpenWindows.First(window => window.FormId.StartsWith(@"SequenceTreeForm")).FormId;

        // p. 11-14: the graphs of the first peptide, the peak areas with their dot-products, and both runs' chromatograms
        private void ArrangeWindow()
        {
            SelectPeptide(0);
            Completed(App.ClickMainMenuItem("Edit > Expand All > Precursors"));
            if (IsTakingScreenshots)
            {
                var chromatogram = ShowReplicateChromatogram(ReplicateNames[TIB_L]);
                Completed(App.ClickMainMenuItem("View > Library Match"));
                Completed(LibraryMatch.DockBeside(chromatogram.FormId, "Right"));
                TakeScreenshot(App.MainWindow, 12, WINDOW_WIDTH, WINDOW_HEIGHT);
                Completed(LibraryMatch.DismissWithCancelButton());
            }
            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(peakAreas.ClickMenuItem(null, "Show Dot Product > Labels"));
            // The three isotope peaks, and what the isotope distribution predicts
            WaitForCondition(() => peakAreas.GetGraphPanes().Single().Curves.Count >= 3, message: @"Expecting the peak areas");
            TakeMenuScreenshot(peakAreas, null, "Show Dot Product > Labels", 13, 460, 600);
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            if (!IsTakingScreenshots)
                return;
            var graph = ShowReplicateChromatogram(ReplicateNames[TIB_L]);
            Completed(ShowPeakAreaReplicateComparison().DockBeside(graph.FormId, "Right"));
            Completed(App.ClickMainMenuItem("View > Arrange Graphs > Tiled"));
            Completed(ShowReplicateChromatogram(ReplicateNames[TIB_L]).ClickMenuItem(null, "Legend"));
            TakeScreenshot(App.MainWindow, 14, WINDOW_WIDTH, WINDOW_HEIGHT);
            Completed(ShowPeakAreaReplicateComparison().DismissWithCancelButton());
        }

        // p. 15-17: a peak integrated where the peptide was identified in the other run, whose times are aligned to
        // this run's by a linear regression
        private void AlignRetentionTimes()
        {
            Completed(App.ClickMainMenuItem("Edit > Collapse All > Peptides"));
            Completed(ShowReplicateChromatogram(ReplicateNames[TIB_L]).ClickMenuItem(null, "Peptide ID Times > Aligned"));
            ChangePeakBounds(TIB_L, 3, 38.79, 39.385);
            TakeScreenshot(ReplicateNames, ShowReplicateChromatogram, 15, 458, 683, 2);

            var alignmentForm = Shown(() => App.ClickMainMenuItem("View > Retention Times > Alignment"), "AlignmentForm");
            var runs = alignmentForm.GetOptions("Align replicates against");
            CollectionAssert.AreEqual(SEARCH_FILES, runs);
            Completed(alignmentForm.SetValue("Align replicates against", runs[TIB_L]));
            string[] row = null;
            WaitForCondition(() =>
            {
                row = Rows(alignmentForm).SingleOrDefault();
                return row != null && row.Contains(SEARCH_FILES[TIP3]) && alignmentForm.GetGraphPanes().Single().Curves.Count > 1;
            }, message: @"Expecting the alignment");
            var header = Header(alignmentForm);
            Assert.AreEqual(header.Length, row.Length, @"{0} for {1}", string.Join(@"|", row), string.Join(@"|", header));
            double GetNumber(string column)
            {
                int index = System.Array.IndexOf(header, column);
                Assert.AreNotEqual(-1, index, @"{0} is not among {1}", column, string.Join(@"|", header));
                return double.Parse(row[index], CultureInfo.CurrentCulture);
            }
            // Outliers are left out until the correlation is .99
            Assert.IsTrue(GetNumber("R") >= 0.99, string.Join(@"|", row));
            // WinForms has this column too, but does not show it
            if (UiName != UI_WINFORMS)
                Assert.IsTrue(GetNumber("Unrefined R") <= GetNumber("R"), string.Join(@"|", row));
            Assert.IsTrue(GetNumber("# Points") > GetNumber("# Outliers"), string.Join(@"|", row));
            TakeScreenshot(alignmentForm, 16, 646, 554);
            Completed(alignmentForm.DismissWithCancelButton());
            TakeCornerScreenshot(App.MainWindow, 17, 375, 34);
        }

        // p. 10-11: the targets and the runs' peaks, and the settings the wizard pages showed
        private void VerifyResults()
        {
            var document = App.Document;
            AssertEx.IsDocumentState(document, null, 11, 50, 51, 153);
            foreach (var replicate in ReplicateNames)
                AssertResult.IsDocumentResultsState(document, replicate, 50, 51, 0, 153, 0);
            Assert.IsFalse(document.PeptideGroups.Any(nodePepGroup => nodePepGroup.IsDecoy));

            // As the original reads them on the wizard's pages
            var fullScan = document.Settings.TransitionSettings.FullScan;
            Assert.AreEqual(FullScanPrecursorIsotopes.Count, fullScan.PrecursorIsotopes);
            Assert.AreEqual(3, fullScan.PrecursorIsotopeFilter);
            Assert.AreEqual(FullScanMassAnalyzerType.tof, fullScan.PrecursorMassAnalyzer);
            Assert.AreEqual(10 * 1000, fullScan.PrecursorRes);
            Assert.AreEqual(RetentionTimeFilterType.ms2_ids, fullScan.RetentionTimeFilterType);
            Assert.AreEqual(5, fullScan.RetentionTimeFilterLength);
            CollectionAssert.AreEqual(new[] { 2, 3, 4 },
                document.Settings.TransitionSettings.Filter.PeptidePrecursorCharges.Select(adduct => adduct.AdductCharge).ToArray());
            Assert.AreEqual(2, document.Settings.PeptideSettings.DigestSettings.MaxMissedCleavages);
        }

        // As the original's GetFileNameWithoutExtension: the replicates are named for the runs without the prefix
        private static string[] ReplicateNames =>
            SEARCH_FILES.Select(name => name.Substring(COMMON_PREFIX.Length)).ToArray();

        // p. 13-17: the peptide found, and its peak in TiB_L moved,
        // with the isotope dot-product and mass error the original checks before and after
        private void AdjustPeaks()
        {
            const string sequence = "SSKASLGSLEGEAEAEASSPK";
            FindTarget(sequence);
            int pepIndex = App.Document.Peptides.ToList().FindIndex(nodePep => nodePep.Peptide.Sequence.Contains(sequence));
            Assert.AreEqual(PEPTIDE_SSK, pepIndex);
            if (IsTakingScreenshots)
            {
                var chromatogram = ShowReplicateChromatogram(ReplicateNames[TIP3]);
                Completed(chromatogram.ClickMenuItem(null, "Legend"));
                TakeCoverScreenshot();
                TakeGraphScreenshots(18);
                chromatogram = ShowReplicateChromatogram(ReplicateNames[TIB_L]);
                Completed(chromatogram.ZoomGraphX(31.8, 42.2));
                TakeScreenshot(chromatogram, 20, GRAPH_WIDTH, GRAPH_HEIGHT);
            }
            Assert.AreEqual(App.Document.GetPathTo((int)SrmDocument.Level.Molecules, pepIndex), App.SelectedPath);

            Assert.AreEqual(0.87, GetTransitionGroupChromInfo(TIB_L, pepIndex).IsotopeDotProduct ?? -1, .005);
            Assert.AreEqual(-10.8, GetTransitionChromInfo(TIB_L, pepIndex, 0).MassError ?? -1, .05);

            ChangePeakBounds(TIB_L, pepIndex, 36.5, 38.0);

            Assert.AreEqual(0.9, GetTransitionGroupChromInfo(TIB_L, pepIndex).IsotopeDotProduct ?? -1, .005);
            Assert.AreEqual(-9.4, GetTransitionChromInfo(TIB_L, pepIndex, 0).MassError ?? -1, .05);
        }

        private void SelectPeptide(int pepIndex)
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, pepIndex);
        }

        // Both runs' chromatograms of the peptide selected, as the tutorial compares them
        private void TakeGraphScreenshots(int firstNumber)
        {
            if (!IsTakingScreenshots)
                return;
            TakeScreenshot(ShowReplicateChromatogram(ReplicateNames[TIP3]), firstNumber, GRAPH_WIDTH, GRAPH_HEIGHT);
            TakeScreenshot(ShowReplicateChromatogram(ReplicateNames[TIB_L]), firstNumber + 1, GRAPH_WIDTH, GRAPH_HEIGHT);
        }

        private void ChangeDocument(System.Action change)
        {
            var document = App.Document;
            change();
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the document to change");
            WaitForDocumentLoaded();
        }

        private void Undo(int count)
        {
            for (int i = 0; i < count; i++)
                ChangeDocument(() => App.UndoRedo(-1));
        }

        // Clicks the label of a peak in each run's chromatograms, and checks that the peak integrated is there
        private void PickPeakBoth(int pepIndex, double timeTibL, double timeTiTip3)
        {
            foreach (int chromIndex in new[] { TIB_L, TIP3 })
            {
                double time = chromIndex == TIB_L ? timeTibL : timeTiTip3;
                ChangeDocument(() => Completed(ShowReplicateChromatogram(ReplicateNames[chromIndex]).ClickPeakLabel(time)));
                Assert.AreEqual(time, GetTransitionChromInfo(chromIndex, pepIndex, 0).RetentionTime, 0.05);
            }
        }

        // Checks the first isotope peaks from M up on the pick list of a peptide's precursor, with its filter off
        private void PickIsotopePeaks(int pepIndex, int count, bool takeScreenshots = false)
        {
            var nodeGroup = App.Document.Peptides.ElementAt(pepIndex).TransitionGroups.First();
            App.SelectedPath = new IdentityPath(App.Document.GetPathTo((int)SrmDocument.Level.Molecules, pepIndex), nodeGroup.Id);
            var pickList = Shown(() => App.GetWindow(TargetsFormId).ClickMenuItem("Targets", "Pick Children"), "PopupPickList");
            // The filter stays as it was left the last time
            if (Settings.Default.FilterTransitions)
            {
                Assert.AreEqual(3, pickList.GetOptions(string.Empty).Length);
                if (takeScreenshots)
                    TakeScreenshot(pickList, 22);
                Completed(pickList.ClickButton("Filter"));
            }
            Assert.IsFalse(Settings.Default.FilterTransitions);
            if (takeScreenshots)
                TakeScreenshot(pickList, 23);
            // The first choice is M-1
            foreach (var choice in pickList.GetOptions(string.Empty).Skip(1).Take(count))
                Completed(pickList.CheckItem(string.Empty, choice, true));
            ChangeDocument(() => Completed(pickList.ClickButton("OK")));
            var transitions = App.Document.Peptides.ElementAt(pepIndex).TransitionGroups.First().Transitions.ToArray();
            CollectionAssert.AreEqual(Enumerable.Range(0, count).ToArray(),
                transitions.Select(nodeTran => nodeTran.Transition.MassIndex).ToArray());
        }

        // p. 18-21: the later peaks integrated in both runs, then the earlier ones, with more isotope peaks to tell which
        // is the peptide's
        private void PickPeaks()
        {
            PickPeakBoth(PEPTIDE_SSK, 40.471, 40.813);
            if (IsTakingScreenshots)
                TakePeakAreaScreenshot(21, 337, 346);
            PickIsotopePeaks(PEPTIDE_SSK, 5, true);
            PickPeakBoth(PEPTIDE_SSK, 36.993, 37.390);
            if (IsTakingScreenshots)
            {
                var chromatogram = ShowReplicateChromatogram(ReplicateNames[TIP3]);
                Completed(chromatogram.ZoomGraphX(32.4, 42.2));
                TakeScreenshot(chromatogram, 24, 456, 415);
            }
            Undo(5);
            Assert.AreEqual(3, App.Document.Peptides.ElementAt(PEPTIDE_SSK).TransitionGroups.First().TransitionCount);
        }

        private void TakePeakAreaScreenshot(int number, int width, int height)
        {
            var peakAreas = ShowPeakAreaReplicateComparison();
            TakeScreenshot(peakAreas, number, width, height);
            Completed(peakAreas.DismissWithCancelButton());
        }

        // p. 22-23: the MS1 scans at the two peaks
        private void ShowMs1Scans()
        {
            SelectPeptide(PEPTIDE_SSK);
            App.SelectedResultsIndex = TIP3;
            foreach (var scan in new[] { (Time: 37.32, Number: 25), (Time: 33.19, Number: 26) })
            {
                var fullScan = ShowFullScan(scan.Time, MostIntenseTransition(true));
                TakeScreenshot(fullScan, scan.Number, SCAN_WIDTH, SCAN_HEIGHT);
            }
            Completed(FindWindow("GraphFullScan").DismissWithCancelButton());
        }

        // p. 24-30: peptides whose peaks more isotope peaks help to judge
        private void ReviewPeptides()
        {
            FindTarget("ASLGSLEGEAEAEASSPKGK");
            const int pepIndex = 10;
            Assert.AreEqual(App.Document.GetPathTo((int)SrmDocument.Level.Molecules, pepIndex), App.SelectedPath);
            TakeGraphScreenshots(27);
            PickIsotopePeaks(pepIndex, 5);
            ChangePeakBounds(TIP3, pepIndex, 37.35, 38.08);
            if (IsTakingScreenshots)
            {
                var chromatogram = ShowReplicateChromatogram(ReplicateNames[TIP3]);
                Completed(chromatogram.ZoomGraphX(36.65, 39.11));
                TakeScreenshot(chromatogram, 29, GRAPH_WIDTH, GRAPH_HEIGHT);
            }
            Undo(2);

            FindTarget("AEGEWEDQEALDYFSDKESGK");
            TakeGraphScreenshots(30);
            PickIsotopePeaks(SelectedPeptideIndex, 6);
            TakeGraphScreenshots(32);

            FindTarget("ALVEFESNPEETREPGSPPSVQR");
            TakeGraphScreenshots(34);

            FindTarget(PEPTIDE_YGP);
            if (IsTakingScreenshots)
                TakePeakAreaScreenshot(36, 362, 339);
            PickIsotopePeaks(SelectedPeptideIndex, 8);
            if (IsTakingScreenshots)
                TakePeakAreaScreenshot(37, 362, 339);
        }

        private int SelectedPeptideIndex
        {
            get
            {
                var molecule = App.SelectedPath.GetIdentity((int)SrmDocument.Level.Molecules);
                return App.Document.Peptides.ToList().FindIndex(nodePep => ReferenceEquals(nodePep.Id, molecule));
            }
        }

        // p. 31-34: both runs zoomed together, a scan at the peak, and the library spectra each run identified the
        // peptide with
        private void ZoomAndMatchSpectra()
        {
            if (IsTakingScreenshots)
            {
                var chromatogram = ShowReplicateChromatogram(ReplicateNames[TIP3]);
                Completed(chromatogram.ClickMenuItem(null, "Synchronize Zooming"));
                Completed(chromatogram.ClickMenuItem(null, "Auto-scale Y-axis"));
                Completed(chromatogram.ClickMenuItem(null, "Legend"));
                Completed(chromatogram.ZoomGraphX(36.5, 39.5));
                TakeScreenshot(ReplicateNames, ShowReplicateChromatogram, 38, 458, 611, 2);
                chromatogram = ShowReplicateChromatogram(ReplicateNames[TIP3]);
                Completed(chromatogram.ClickMenuItem(null, "Synchronize Zooming"));
                Completed(chromatogram.ClickMenuItem(null, "Auto-scale Y-axis"));
                Completed(chromatogram.ClickMenuItem(null, "Legend"));
            }
            App.SelectedResultsIndex = TIP3;
            var fullScan = ShowFullScan(37.5, MostIntenseTransition(true));
            TakeScreenshot(fullScan, 39, SCAN_WIDTH, SCAN_HEIGHT);
            Completed(FindWindow("GraphFullScan").DismissWithCancelButton());

            // The panel WinForms docks at the right is too narrow for its toolbar to show the list of spectra
            if (UiName != UI_WINFORMS)
                ShowIdentifyingSpectra();

            FindTarget("DQVANSAFVER");
            TakeGraphScreenshots(42);
        }

        private void ShowIdentifyingSpectra()
        {
            Completed(App.ClickMainMenuItem("View > Library Match"));
            foreach (var spectrum in new[] { (Replicate: TIP3, Time: 37.61, Number: 40), (Replicate: TIB_L, Time: 37.03, Number: 41) })
            {
                string time = spectrum.Time.ToString(@"0.00", CultureInfo.CurrentCulture);
                string item = LibraryMatch.GetOptions(SPECTRUM)
                    .Single(text => text.StartsWith(ReplicateNames[spectrum.Replicate]) && text.Contains(time));
                Completed(LibraryMatch.SetValue(SPECTRUM, item));
                Assert.AreEqual(item, LibraryMatch.GetValue(SPECTRUM));
                TakeScreenshot(LibraryMatch, spectrum.Number, 918, 330);
            }
            Completed(LibraryMatch.DismissWithCancelButton());
        }

        // p. 35: the document saved under a new name, and its results cache without the chromatograms it does not use
        // or anything more than 2 minutes from a peak
        private void MinimizeResults()
        {
            string minimizedPath = GetTestPath(MINIMIZED_NAME + SrmDocument.EXT);
            App.SaveDocument(minimizedPath);
            WaitForDocumentLoaded();
            string cachePath = Path.ChangeExtension(minimizedPath, ChromatogramCache.EXT);
            long originalSize = new FileInfo(cachePath).Length;

            var manageResults = Opened(App.ClickMainMenuItem("Edit > Manage Results..."), "ManageResultsDlg");
            var minimizeResults = Opened(manageResults.ClickButton("Minimize..."), "MinimizeResultsDlg");
            Completed(minimizeResults.SetValue("Limit noise to", true.ToString()));
            Completed(minimizeResults.SetValue(UiName == UI_WINFORMS ? "TextBox" : "Noise time range", 2.ToString(CultureInfo.CurrentCulture)));
            if (UiName == UI_WINFORMS)
            {
                // WinForms reads the time when the focus leaves it or the limit is turned on
                Completed(minimizeResults.SetValue("Limit noise to", false.ToString()));
                Completed(minimizeResults.SetValue("Limit noise to", true.ToString()));
            }
            string savings = null;
            WaitForCondition(() =>
            {
                savings = minimizeResults.GetTexts().SingleOrDefault(text => text.StartsWith("After minimizing"));
                return savings != null;
            }, MINIMIZE_WAIT_MILLIS, @"Expecting the space savings");
            int percent = int.Parse(Regex.Match(savings, @"\d+").Value);
            Assert.AreEqual(36, percent, 1, savings);
            TakeScreenshot(minimizeResults, 44);
            var document = App.Document;
            minimizeResults.ClickButton("Minimize in place");
            WaitForCondition(() => App.OpenWindows.All(window => !window.FormId.StartsWith(@"ManageResultsDlg:")),
                MINIMIZE_WAIT_MILLIS, @"Expecting the results to be minimized");
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the minimized results to load");
            WaitForDocumentLoaded();
            // The savings shown are of the chromatograms alone, and the cache also holds peaks and scan times
            AssertEx.IsLessThan(new FileInfo(cachePath).Length, originalSize);
        }

        private TransitionGroupChromInfo GetTransitionGroupChromInfo(int chromIndex, int pepIndex)
        {
            var nodePep = App.Document.Peptides.ElementAt(pepIndex);
            return nodePep.TransitionGroups.First().ChromInfos.ToArray()[chromIndex];
        }

        private TransitionChromInfo GetTransitionChromInfo(int chromIndex, int pepIndex, int transIndex)
        {
            var nodePep = App.Document.Peptides.ElementAt(pepIndex);
            var nodeTran = nodePep.TransitionGroups.First().Transitions.ElementAt(transIndex);
            return nodeTran.ChromInfos.ToArray()[chromIndex];
        }

        // As the original's ChangePeakBounds, a drag across the replicate's chromatogram graph beneath its axis
        private void ChangePeakBounds(int chromIndex, int pepIndex, double startTime, double endTime)
        {
            var document = App.Document;
            var peptidePath = document.GetPathTo((int)SrmDocument.Level.Molecules, pepIndex);
            App.SelectedPath = peptidePath;
            var chromatograms = document.Settings.MeasuredResults.Chromatograms[chromIndex];
            if (UiName != UI_WINFORMS)
            {
                App.SelectedResultsIndex = chromIndex;
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
                Completed(App.GetWindow(@"GraphChromatogram:" + chromatograms.Name).DragGraphXAxis(startTime, endTime));
            }
            else
            {
                var groupPath = new IdentityPath(peptidePath, document.Peptides.ElementAt(pepIndex).TransitionGroups.First().Id);
                App.ModifyDocument(@"Change peak",
                    doc => doc.ChangePeak(groupPath, chromatograms.Name, chromatograms.MSDataFilePaths.First(), null,
                        startTime, endTime, UserSet.TRUE, null, false),
                    docPair => AuditLogEntry.CreateSimpleEntry(MessageType.changed_peak_bounds, docPair.OldDocumentType));
            }
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the peak to change");
            WaitForDocumentLoaded();
        }

        // Inclusion list method export, p. 24: measured retention times in a 10 minute window
        private void UseMeasuredRetentionTimes()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Prediction"));
            Completed(peptideSettings.SetValue("Use measured retention times when present", true.ToString()));
            Completed(peptideSettings.SetValue("Time window", 10.ToString(CultureInfo.CurrentCulture)));
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded();
            var prediction = App.Document.Settings.PeptideSettings.Prediction;
            Assert.IsTrue(prediction.UseMeasuredRTs);
            Assert.AreEqual(10, prediction.MeasuredRTWindow);
        }

        // As the original, before it exports a scheduled method: proteins with at least 1 peptide and transitions
        // found in at least a tenth of the runs leave every target, so the document does not change
        private void RefineWithoutChange()
        {
            var document = App.Document;
            var refineDlg = Opened(App.ClickMainMenuItem("Refine > Advanced..."), "RefineDlg");
            Completed(refineDlg.SetValue("Min peptides per protein", 1.ToString(CultureInfo.CurrentCulture)));
            Completed(refineDlg.ClickButton("Results"));
            Completed(refineDlg.SetValue("Min peak found ratio", 0.1.ToString(CultureInfo.CurrentCulture)));
            Completed(refineDlg.DismissWithAcceptButton());
            WaitForCondition(() => App.OpenWindows.All(window => !window.FormId.StartsWith(@"RefineDlg:")),
                message: @"Expecting the refine form to close");
            Assert.AreSame(document, App.Document);
            App.SaveDocument(App.DocumentFilePath);
        }
    }
}

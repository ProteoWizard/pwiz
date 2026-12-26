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
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Ui;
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
    /// changes nothing. The Library Explorer, the graphs' peak labels, picking peaks and transitions in the graphs,
    /// Minimize Results and the AB SCIEX method export are left out.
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
        private const int TIB_L = 0;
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
            AdjustPeaks();
            UseMeasuredRetentionTimes();
            RefineWithoutChange();
        }

        // Peptide Search, p. 3-9: the library from both runs' search results, the runs, the modifications, MS1
        // filtering on a TOF and the FASTA's proteins associated with the peptides
        private void ImportPeptideSearch()
        {
            var wizard = Opened(App.ClickMainMenuItem("File > Import > Peptide Search..."), WIZARD);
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
            var nameDlg = Shown(() => wizard.ClickButton(NEXT), "ImportResultsNameDlg");
            Assert.AreEqual(COMMON_PREFIX, nameDlg.GetValue("Common prefix"));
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
            Completed(wizard.ClickButton(NEXT));

            // Configure MS1 Full-Scan Settings: charges 2 to 4, on a TOF with resolving power 10,000
            WaitForCondition(() => IsOnPage(wizard, "Configure Full-Scan Settings", "Isotope peaks included"), message: @"Expecting the full-scan settings page");
            Completed(wizard.SetValue("Precursor charges", @"2, 3, 4"));
            Completed(wizard.SetValue("Precursor mass analyzer", TransitionFullScan.TOF));
            Completed(wizard.SetValue("Resolving power", (10 * 1000).ToString(CultureInfo.CurrentCulture)));
            Assert.AreEqual(FullScanPrecursorIsotopes.Count.GetLocalizedString(), wizard.GetValue("Isotope peaks included"));
            Assert.AreEqual(3.ToString(CultureInfo.CurrentCulture), wizard.GetValue("Peaks"));
            Completed(wizard.ClickButton(NEXT));

            // Import FASTA, the last page: trypsin, 2 missed cleavages, the 11 proteins
            // Required, since the document has no peptides of its own
            WaitForCondition(() => IsOnPage(wizard, "Import FASTA (required)", "FASTA file"), message: @"Expecting the FASTA page");
            Assert.AreEqual("Trypsin [KR | P]", wizard.GetValue("Enzyme"));
            Completed(wizard.SetValue("Max missed cleavages", 2.ToString(CultureInfo.CurrentCulture)));
            var fastaDialog = Opened(wizard.ClickButton("Browse..."), "Dialog");
            Completed(fastaDialog.SetValue("File name", GetTestPath("11_proteins.fasta")));
            Completed(fastaDialog.DismissWithAcceptButton());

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
            // OK starts the import, whose progress window may already show
            var finished = associateProteins.DismissWithAcceptButton();
            Assert.IsTrue(finished.Completed || finished.FormId.StartsWith(@"AllChromatogramsGraph:"),
                @"{0} is in the way: {1}", finished.FormId, finished.Message);
            WaitForCondition(() => !ReferenceEquals(document, App.Document) && App.Document.Settings.HasResults,
                message: @"Expecting the import to start");
            WaitForCondition(() => App.OpenWindows.All(window => !window.FormId.StartsWith(WIZARD + ":")),
                message: @"Expecting the wizard to close");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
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

        // p. 13-17: the 4th peptide's peak in TiB_L moved, then the peptide found, and its peak in TiB_L moved too,
        // with the isotope dot-product and mass error the original checks before and after
        private void AdjustPeaks()
        {
            ChangePeakBounds(TIB_L, 3, 38.79, 39.385);

            const string sequence = "SSKASLGSLEGEAEAEASSPK";
            FindTarget(sequence);
            int pepIndex = App.Document.Peptides.ToList().FindIndex(nodePep => nodePep.Peptide.Sequence.Contains(sequence));
            Assert.AreEqual(8, pepIndex);
            Assert.AreEqual(App.Document.GetPathTo((int)SrmDocument.Level.Molecules, pepIndex), App.SelectedPath);

            Assert.AreEqual(0.87, GetTransitionGroupChromInfo(TIB_L, pepIndex).IsotopeDotProduct ?? -1, .005);
            Assert.AreEqual(-10.8, GetTransitionChromInfo(TIB_L, pepIndex, 0).MassError ?? -1, .05);

            ChangePeakBounds(TIB_L, pepIndex, 36.5, 38.0);

            Assert.AreEqual(0.9, GetTransitionGroupChromInfo(TIB_L, pepIndex).IsotopeDotProduct ?? -1, .005);
            Assert.AreEqual(-9.4, GetTransitionChromInfo(TIB_L, pepIndex, 0).MassError ?? -1, .05);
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

        private static string ControlText(SkylineTool.ControlInfo control) =>
            // Without the access key marker, an ampersand in WinForms and an underscore in Avalonia
            (control.Path?.Text ?? string.Empty).Replace(@"&", string.Empty).Replace(@"_", string.Empty).TrimEnd(':');

        private static bool HasControl(IUiWindow window, string text) =>
            window.GetControls().Any(control => ControlText(control) == text);

        // Which page of the wizard shows: WinForms Skyline lists the page as one control named by the page's title,
        // and Avalonia Skyline lists the page's own controls, so there a control only that page has shows it
        private bool IsOnPage(IUiWindow wizard, string title, string avaloniaControl) =>
            HasControl(wizard, UiName == UI_WINFORMS ? title : avaloniaControl);

        private static bool IsEnabled(IUiWindow window, string text) =>
            window.GetControls().Any(control => ControlText(control) == text && control.Enabled);
    }
}

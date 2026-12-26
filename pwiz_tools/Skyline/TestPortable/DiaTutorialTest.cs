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
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Data Independent Acquisition tutorial, as TestTutorial's DiaTutorialTest walks it without the raw files,
    /// through <see cref="ISkylineApp"/> alone: DIA full-scan filtering with centroided analyzers, the isolation scheme
    /// of 20 windows from 500 to 900 m/z calculated with optimized placement, the isolation list exported for a
    /// Thermo Q Exactive, and the Import Peptide Search wizard building the library from the DDA search results,
    /// going on without results files and associating the FASTA's proteins with the peptides; then, in the imported
    /// document the tutorial supplies, the peaks of two peptides integrated by hand in both replicates. The window
    /// layouts, the mass error histogram's statistics, the peak area graph's axes, the full-scan spectra and the
    /// screenshots are left out. The method is not named TestDiaTutorial because TestRunner requires test names to be
    /// unique.
    /// </summary>
    [TestClass]
    public class DiaTutorialTest : AbstractTutorialAppTest
    {
        private const string WIZARD = "ImportPeptideSearchDlg";
        private const string ASSOCIATE_PROTEINS = "AssociateProteinsDlg";
        private const string MODIFICATIONS_LIST = "CheckedListBox";
        private const string NEXT = "Next >";
        private const string FINISH = "Finish";
        private const string DIA_TUTORIAL_CHECKPOINT = "DIA-tutorial.sky";
        private const string DIA_IMPORTED_CHECKPOINT = "DIA-tutorial-imported.sky";
        private const string ISOLATION_SCHEME_NAME = "500 to 900 by 20";
        private const string MASS_ACCURACY = "Mass Accuracy";
        private const int PPM = 20;
        private const int LIBRARY_WAIT_MILLIS = 5 * 60 * 1000;
        private const int FASTA_WAIT_MILLIS = 60 * 1000;

        [TestMethod]
        public void TestDiaTutorialPortable()
        {
            TutorialName = "DIA";
            // The small version of the tutorial's data, without the raw files, as the original runs by default
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/DIALibrary-20_2.zip" };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath) =>
            Path.Combine(TestFilesDirs[0].FullPath, @"DIALibrary-20_2", relativePath);

        protected override void DoTest()
        {
            App.NewDocument();
            ChangeFullScanSettings();
            ExportIsolationList();
            App.SaveDocument(GetTestPath(DIA_TUTORIAL_CHECKPOINT));
            ImportPeptideSearch();
            IntegratePeaks();
        }

        // Transition Settings, Full-Scan tab: DIA with both analyzers centroided at 20 ppm, and the isolation scheme
        // of 20 windows from 500 to 900 m/z, calculated with the windows placed optimally
        private void ChangeFullScanSettings()
        {
            var document = App.Document;
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Full-Scan"));
            Completed(transitionSettings.SetValue("Acquisition method", FullScanAcquisitionMethod.DIA.Label));
            // The product analyzer first: while MS1 filtering is off, its mass accuracy is the one field of that name
            // a user can type in, and once MS1 filtering is on, the precursor's comes first
            Completed(transitionSettings.SetValue("Product mass analyzer", TransitionFullScan.CENTROIDED));
            Completed(transitionSettings.SetValue(MASS_ACCURACY, PPM.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Isotope peaks included", FullScanPrecursorIsotopes.Count.GetLocalizedString()));
            Completed(transitionSettings.SetValue("Precursor mass analyzer", TransitionFullScan.CENTROIDED));
            Completed(transitionSettings.SetValue(MASS_ACCURACY, PPM.ToString(CultureInfo.CurrentCulture)));

            var isolationScheme = Opened(transitionSettings.SetValue("Isolation scheme", @"<Add...>"), "EditIsolationSchemeDlg");
            Completed(isolationScheme.ClickButton("Prespecified isolation windows"));
            var calculate = Opened(isolationScheme.ClickButton("Calculate..."), "CalculateIsolationSchemeDlg");
            Completed(calculate.SetValue("Window width", 20.ToString(CultureInfo.CurrentCulture)));
            Completed(calculate.SetValue("Start m/z", 500.ToString(CultureInfo.CurrentCulture)));
            Completed(calculate.SetValue("End m/z", 900.ToString(CultureInfo.CurrentCulture)));
            Completed(calculate.SetValue("Optimize window placement", true.ToString()));
            Completed(calculate.DismissWithAcceptButton());
            var graph = Opened(isolationScheme.ClickButton("Graph..."), "DiaIsolationWindowsGraphForm");
            Completed(graph.DismissWithButton("Close"));
            Completed(isolationScheme.SetValue("Name", ISOLATION_SCHEME_NAME));
            Completed(isolationScheme.DismissWithAcceptButton());
            Assert.AreEqual(ISOLATION_SCHEME_NAME, transitionSettings.GetValue("Isolation scheme"));
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition settings to change");

            var fullScan = App.Document.Settings.TransitionSettings.FullScan;
            Assert.AreEqual(FullScanAcquisitionMethod.DIA, fullScan.AcquisitionMethod);
            Assert.AreEqual(FullScanPrecursorIsotopes.Count, fullScan.PrecursorIsotopes);
            Assert.AreEqual(FullScanMassAnalyzerType.centroided, fullScan.PrecursorMassAnalyzer);
            Assert.AreEqual(PPM, fullScan.PrecursorRes);
            Assert.AreEqual(FullScanMassAnalyzerType.centroided, fullScan.ProductMassAnalyzer);
            Assert.AreEqual(PPM, fullScan.ProductRes);
            var scheme = fullScan.IsolationScheme;
            Assert.IsNotNull(scheme);
            Assert.AreEqual(ISOLATION_SCHEME_NAME, scheme.Name);
            Assert.IsFalse(scheme.FromResults);
            Assert.AreEqual(20, scheme.PrespecifiedIsolationWindows.Count);
        }

        // Export the isolation list for a Thermo Q Exactive
        private void ExportIsolationList()
        {
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Isolation List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Instrument type", ExportInstrumentType.THERMO_Q_EXACTIVE));
            string path = GetTestPath(@"DIA_tutorial_isolation_list.csv");
            var saveDialog = OpenedNext(exportDlg.ClickButton("OK"), "Dialog");
            Completed(saveDialog.SetValue("File name", path));
            Completed(saveDialog.DismissWithAcceptButton());
            WaitForCondition(() => File.Exists(path), message: @"Expecting " + path);
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId == exportDlg.FormId),
                message: @"Expecting the export dialog to close");
        }

        // Import Peptide Search: the library from the DDA run's search results for the DIA workflow, no results
        // files, the oxidation the search found, the transition and full-scan settings as they are, and the
        // FASTA's proteins associated with the peptides
        private void ImportPeptideSearch()
        {
            var wizard = Opened(App.ClickMainMenuItem("File > Import > Peptide Search..."), WIZARD);
            string searchPath = GetTestPath(@"interact-20130311_DDA_Pit01.pep.xml");
            Assert.IsTrue(File.Exists(searchPath), string.Format(@"File {0} does not exist.", searchPath));
            var openDialog = Opened(wizard.ClickButton("Add Files..."), "Dialog");
            Completed(openDialog.SetValue("File name", searchPath));
            Completed(openDialog.DismissWithAcceptButton());
            Completed(wizard.ClickButton("DIA"));
            // Next is enabled once the file's score type has been read
            WaitForCondition(() => IsEnabled(wizard, NEXT), LIBRARY_WAIT_MILLIS, @"Expecting the score types to be read");
            var document = App.Document;
            Completed(wizard.ClickButton(NEXT));

            // Extract Chromatograms: with no results files, going on makes a template document, once the user agrees
            WaitForCondition(() => IsOnPage(wizard, "Extract Chromatograms", "Results files"), LIBRARY_WAIT_MILLIS,
                @"Expecting the chromatograms page");
            Assert.IsTrue(App.Document.Settings.PeptideSettings.Libraries.HasDocumentLibrary);
            Assert.AreNotSame(document, App.Document);
            var noFilesMessage = OpenedNext(wizard.ClickButton(NEXT), "MultiButtonMsgDlg");
            Completed(noFilesMessage.DismissWithAcceptButton());

            // Add Modifications: the oxidation the search found, left unchecked as the original leaves it
            WaitForCondition(() => IsOnPage(wizard, "Add Modifications", "Select / deselect all"), message: @"Expecting the modifications page");
            // Each item shows the modification's name, then its residues and mass
            var modificationItems = wizard.GetOptions(MODIFICATIONS_LIST);
            Assert.AreEqual(1, modificationItems.Length, string.Join(@" | ", modificationItems));
            StringAssert.StartsWith(modificationItems[0], @"Oxidation (M) = ");
            Completed(wizard.ClickButton(NEXT));

            WaitForCondition(() => IsOnPage(wizard, "Configure Transition Settings", "Product ions from"), message: @"Expecting the transition settings page");
            Completed(wizard.ClickButton(NEXT));

            WaitForCondition(() => IsOnPage(wizard, "Configure Full-Scan Settings", "Isotope peaks included"), message: @"Expecting the full-scan settings page");
            Completed(wizard.ClickButton(NEXT));

            // Import FASTA, without decoys, which the page offers none of by default
            WaitForCondition(() => IsOnPage(wizard, "Import FASTA (required)", "FASTA file"), message: @"Expecting the FASTA page");
            var fastaDialog = Opened(wizard.ClickButton("Browse..."), "Dialog");
            Completed(fastaDialog.SetValue("File name", GetTestPath(@"pituitary_database.fasta")));
            Completed(fastaDialog.DismissWithAcceptButton());

            // Associate Proteins: the counts once the association is computed
            wizard.ClickButton(FINISH);
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(ASSOCIATE_PROTEINS + ":")), FASTA_WAIT_MILLIS,
                @"Expecting the Associate Proteins form");
            var associateProteins = FindWindow(ASSOCIATE_PROTEINS);
            WaitForCondition(() => IsEnabled(associateProteins, "OK"), FASTA_WAIT_MILLIS, @"Expecting the protein association");
            // The original's NewTargetsFinal counts, as the dialog's status line gives them, in its order: proteins,
            // peptides, precursors and transitions
            var texts = associateProteins.GetTexts();
            Assert.IsTrue(texts.Any(text => HasCounts(text, 6, 21, 25, 225)), string.Join(@" | ", texts));
            Completed(associateProteins.DismissWithAcceptButton());
            WaitForCondition(() => App.OpenWindows.All(window => !window.FormId.StartsWith(WIZARD + ":")),
                message: @"Expecting the wizard to close");
            WaitForCondition(() => App.Document.PeptideGroupCount == 6, message: @"Expecting the 6 proteins");
            WaitForDocumentLoaded(10 * 60 * 1000);
            AssertEx.IsDocumentState(App.Document, null, 6, 21, 25, 225);
            Assert.IsFalse(App.Document.Settings.HasResults);
            App.SaveDocument(App.DocumentFilePath);
        }

        // Whether the text's numbers are these, in this order
        private static bool HasCounts(string text, params int[] counts)
        {
            var numbers = Regex.Matches(text, @"\d+").Cast<Match>().Select(match => match.Value).ToArray();
            return numbers.SequenceEqual(counts.Select(count => count.ToString(CultureInfo.InvariantCulture)));
        }

        // In the imported document the tutorial supplies, the first peptide's peak integrated by hand in both runs,
        // then NYGLLYCFR's
        private void IntegratePeaks()
        {
            App.OpenDocument(GetTestPath(DIA_IMPORTED_CHECKPOINT));
            WaitForDocumentLoaded();
            Assert.AreEqual(2, App.Document.Settings.MeasuredResults.Chromatograms.Count);

            ChangePeakBounds(@"Pit01", 0, 45.3, 46.3);
            ChangePeakBounds(@"Pit02", 0, 45.4, 46.4);

            FindTarget(@"NYGLLYCFR");
            int pepIndex = App.Document.Peptides.ToList().FindIndex(nodePep => nodePep.Peptide.Sequence == @"NYGLLYCFR");
            Assert.IsTrue(pepIndex >= 0);
            AssertPeptideSelected(@"NYGLLYCFR");
            ChangePeakBounds(@"Pit01", pepIndex, 65.36, 66.7);
            ChangePeakBounds(@"Pit02", pepIndex, 64.89, 66.2);
        }

        // As the original's ChangePeakBounds, a drag across the replicate's chromatogram graph beneath its axis; the
        // peptide's first precursor then has its peak between those times
        private void ChangePeakBounds(string replicateName, int pepIndex, double startTime, double endTime)
        {
            var document = App.Document;
            var chromatogramSets = document.Settings.MeasuredResults.Chromatograms;
            int chromIndex = chromatogramSets.ToList().FindIndex(chromatograms => chromatograms.Name.EndsWith(replicateName));
            Assert.IsTrue(chromIndex >= 0, replicateName);
            var chromatogramSet = chromatogramSets[chromIndex];
            var peptidePath = document.GetPathTo((int)SrmDocument.Level.Molecules, pepIndex);
            var nodePep = document.Peptides.ElementAt(pepIndex);
            App.SelectedPath = peptidePath;
            if (UiName != UI_WINFORMS)
            {
                App.SelectedResultsIndex = chromIndex;
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
                Completed(App.GetWindow(@"GraphChromatogram:" + chromatogramSet.Name).DragGraphXAxis(startTime, endTime));
            }
            else
            {
                var groupPath = new IdentityPath(peptidePath, nodePep.TransitionGroups.First().Id);
                App.ModifyDocument(@"Change peak",
                    doc => doc.ChangePeak(groupPath, chromatogramSet.Name, chromatogramSet.MSDataFilePaths.First(), null,
                        startTime, endTime, UserSet.TRUE, null, false),
                    docPair => AuditLogEntry.CreateSimpleEntry(MessageType.changed_peak_bounds, docPair.OldDocumentType));
            }
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the peak to change");
            WaitForDocumentLoaded();

            var chromInfo = App.Document.Peptides.ElementAt(pepIndex).TransitionGroups.First().ChromInfos.ToArray()[chromIndex];
            Assert.AreEqual(startTime, chromInfo.StartRetentionTime ?? -1, 0.1);
            Assert.AreEqual(endTime, chromInfo.EndRetentionTime ?? -1, 0.1);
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

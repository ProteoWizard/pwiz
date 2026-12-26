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

using pwiz.Skyline.Model.Util.Extensions;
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
    /// document the tutorial supplies, the mass errors and the peaks of two peptides integrated by hand in both
    /// replicates. As in the original, taking screenshots uses the large version of the data, which has the raw files:
    /// they are imported instead of opening the document supplied, and the scans behind the chromatograms are shown. The
    /// window layouts and the peak area graph's axes are left out. The method is not named TestDiaTutorial because TestRunner requires test names to be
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
        private const string PIT01 = "Pit01", PIT02 = "Pit02";
        private static readonly string[] DIA_FILES = { "20130311_DIA_" + PIT01, "20130311_DIA_" + PIT02 };
        private const int PPM = 20;
        private const int WINDOW_WIDTH = 1236, WINDOW_HEIGHT = 693;
        private const int SCAN_WIDTH = 600, SCAN_HEIGHT = 291;
        private const int IMPORT_WAIT_MILLIS = 30 * 60 * 1000;
        private const int LIBRARY_WAIT_MILLIS = 5 * 60 * 1000;
        private const int FASTA_WAIT_MILLIS = 60 * 1000;

        [TestMethod]
        public void TestDiaTutorialPortable()
        {
            TutorialName = "DIA";
            // The small version of the tutorial's data is without the raw files, as the original runs by default
            TestFilesZipPaths = new[] { string.Format(@"https://skyline.ms/tutorials/{0}.zip", DataFolder) };
            TestFilesPersistent = DIA_FILES;
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath) =>
            TestFilesDirs[0].GetTestPath(Path.Combine(DataFolder, relativePath));

        private string DataFolder => IsTakingScreenshots ? "DIA-20_2" : "DIALibrary-20_2";

        protected override void DoTest()
        {
            App.NewDocument();
            ChangeFullScanSettings();
            ExportIsolationList();
            App.SaveDocument(GetTestPath(DIA_TUTORIAL_CHECKPOINT));
            ImportPeptideSearch();
            ReviewMassErrors();
            IntegratePeaks();
            if (IsTakingScreenshots)
                ReviewFullScans();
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
            TakeScreenshot(transitionSettings, 1);

            var isolationScheme = Opened(transitionSettings.SetValue("Isolation scheme", @"<Add...>"), "EditIsolationSchemeDlg");
            TakeScreenshot(isolationScheme, 2);
            Completed(isolationScheme.ClickButton("Prespecified isolation windows"));
            var calculate = Opened(isolationScheme.ClickButton("Calculate..."), "CalculateIsolationSchemeDlg");
            Completed(calculate.SetValue("Window width", 20.ToString(CultureInfo.CurrentCulture)));
            Completed(calculate.SetValue("Start m/z", 500.ToString(CultureInfo.CurrentCulture)));
            Completed(calculate.SetValue("End m/z", 900.ToString(CultureInfo.CurrentCulture)));
            Completed(calculate.SetValue("Optimize window placement", true.ToString()));
            TakeScreenshot(calculate, 3);
            Completed(calculate.DismissWithAcceptButton());
            TakeScreenshot(isolationScheme, 4);
            var graph = Opened(isolationScheme.ClickButton("Graph..."), "DiaIsolationWindowsGraphForm");
            TakeScreenshot(graph, 5);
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
            TakeScreenshot(exportDlg, 6);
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
            TakeScreenshot(wizard, 7);
            string searchPath = GetTestPath(@"interact-20130311_DDA_Pit01.pep.xml");
            Assert.IsTrue(File.Exists(searchPath), string.Format(@"File {0} does not exist.", searchPath));
            var openDialog = Opened(wizard.ClickButton("Add Files..."), "Dialog");
            Completed(openDialog.SetValue("File name", searchPath));
            Completed(openDialog.DismissWithAcceptButton());
            Completed(wizard.ClickButton("DIA"));
            // Next is enabled once the file's score type has been read
            WaitForCondition(() => IsEnabled(wizard, NEXT), LIBRARY_WAIT_MILLIS, @"Expecting the score types to be read");
            TakeScreenshot(wizard, 8);
            var document = App.Document;
            Completed(wizard.ClickButton(NEXT));

            // Extract Chromatograms: with no results files, going on makes a template document, once the user agrees
            WaitForCondition(() => IsOnPage(wizard, "Extract Chromatograms", "Results files"), LIBRARY_WAIT_MILLIS,
                @"Expecting the chromatograms page");
            Assert.IsTrue(App.Document.Settings.PeptideSettings.Libraries.HasDocumentLibrary);
            Assert.AreNotSame(document, App.Document);
            if (IsTakingScreenshots)
            {
                ChooseResultsFiles(wizard);
            }
            else
            {
                var noFilesMessage = OpenedNext(wizard.ClickButton(NEXT), "MultiButtonMsgDlg");
                Completed(noFilesMessage.DismissWithAcceptButton());
            }

            // Add Modifications: the oxidation the search found, left unchecked as the original leaves it
            WaitForCondition(() => IsOnPage(wizard, "Add Modifications", "Select / deselect all"), message: @"Expecting the modifications page");
            // Each item shows the modification's name, then its residues and mass
            var modificationItems = wizard.GetOptions(MODIFICATIONS_LIST);
            Assert.AreEqual(1, modificationItems.Length, string.Join(@" | ", modificationItems));
            StringAssert.StartsWith(modificationItems[0], @"Oxidation (M) = ");
            Completed(wizard.ClickButton(NEXT));

            WaitForCondition(() => IsOnPage(wizard, "Configure Transition Settings", "Product ions from"), message: @"Expecting the transition settings page");
            TakeScreenshot(wizard, 12);
            Completed(wizard.ClickButton(NEXT));

            WaitForCondition(() => IsOnPage(wizard, "Configure Full-Scan Settings", "Isotope peaks included"), message: @"Expecting the full-scan settings page");
            TakeScreenshot(wizard, 13);
            Completed(wizard.ClickButton(NEXT));

            // Import FASTA, without decoys, which the page offers none of by default
            WaitForCondition(() => IsOnPage(wizard, "Import FASTA (required)", "FASTA file"), message: @"Expecting the FASTA page");
            var fastaDialog = Opened(wizard.ClickButton("Browse..."), "Dialog");
            Completed(fastaDialog.SetValue("File name", GetTestPath(@"pituitary_database.fasta")));
            Completed(fastaDialog.DismissWithAcceptButton());
            TakeScreenshot(wizard, 14);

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
            TakeScreenshot(associateProteins, 15);
            // OK starts the import when there are results files, whose progress window may already show
            var finished = associateProteins.DismissWithAcceptButton();
            Assert.IsTrue(finished.Completed || finished.FormId.StartsWith(@"AllChromatogramsGraph:"),
                @"{0} is in the way: {1}", finished.FormId, finished.Message);
            WaitForCondition(() => App.OpenWindows.All(window => !window.FormId.StartsWith(WIZARD + ":")),
                message: @"Expecting the wizard to close");
            WaitForCondition(() => App.Document.PeptideGroupCount == 6, message: @"Expecting the 6 proteins");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            AssertEx.IsDocumentState(App.Document, null, 6, 21, 25, 225);
            Assert.AreEqual(IsTakingScreenshots, App.Document.Settings.HasResults);
            if (IsTakingScreenshots)
            {
                Completed(App.ClickMainMenuItem("Edit > Expand All > Precursors"));
                TakeTopLeftScreenshot(App.OpenWindows.First(window => window.FormId.StartsWith(@"SequenceTreeForm")), 16, 325, 591);
                App.SaveDocument(GetTestPath(DIA_IMPORTED_CHECKPOINT));
            }
            App.SaveDocument(App.DocumentFilePath);
        }

        // The two runs, with what their names share left out but for the sample
        private void ChooseResultsFiles(IUiWindow wizard)
        {
            var openDataSource = Opened(wizard.ClickButton("Browse..."), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", Path.Combine(TestFilesDirs[0].PersistentFilesDir, DataFolder)));
            Completed(openDataSource.ClickButton("Open"));
            var files = openDataSource.GetOptions("ListBox");
            Completed(openDataSource.SetValue("ListBox", TextUtil.LineSeparate(DIA_FILES.Select(name =>
                files.Single(file => file.StartsWith(name))))));
            TakeScreenshot(openDataSource, 9);
            Completed(openDataSource.ClickButton("Open"));
            WaitForCondition(() => IsEnabled(wizard, NEXT), message: @"Expecting the results files");
            TakeScreenshot(wizard, 10);
            var nameDlg = OpenedNext(wizard.ClickButton(NEXT), "ImportResultsNameDlg");
            const string prefix = "20130311_DIA_";
            StringAssert.StartsWith(nameDlg.GetValue("Common prefix"), prefix);
            Completed(nameDlg.SetValue("Common prefix", prefix));
            TakeScreenshot(nameDlg, 11);
            Completed(nameDlg.DismissWithAcceptButton());
        }

        private string GetReplicateName(string sample) =>
            App.Document.Settings.MeasuredResults.Chromatograms.Single(chromatograms => chromatograms.Name.EndsWith(sample)).Name;

        private void ToggleLegend()
        {
            Completed(ShowReplicateChromatogram(GetReplicateName(PIT01)).ClickMenuItem(null, "Legend"));
        }

        // Exploring DIA Results: the graphs of the first peptide, then the mass errors of all of the transitions and of
        // the precursors, with the mean and standard deviation the original checks
        private void ReviewMassErrors()
        {
            App.OpenDocument(GetTestPath(DIA_IMPORTED_CHECKPOINT));
            WaitForDocumentLoaded();
            Assert.AreEqual(2, App.Document.Settings.MeasuredResults.Chromatograms.Count);
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            Completed(App.ClickMainMenuItem("Edit > Collapse All > Peptides"));
            // Dot products are offered where the peak areas have something to compare with, as those of the products do. With
            // the graph split in two, WinForms would offer those of the half under the mouse
            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(App.ClickMainMenuItem("View > Transitions > Products"));
            WaitForCondition(() => peakAreas.GetGraphPanes().Any(pane => pane.Curves.Any()), message: @"Expecting the peak areas");
            Completed(peakAreas.ClickMenuItem(null, "Show Dot Product > Labels"));
            Completed(App.ClickMainMenuItem("View > Transitions > All"));
            Completed(App.ClickMainMenuItem("View > Transitions > Split Graph"));
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            if (IsTakingScreenshots)
            {
                var chromatogram = ShowReplicateChromatogram(GetReplicateName(PIT01));
                Completed(ShowPeakAreaReplicateComparison().DockBeside(chromatogram.FormId, "Right"));
                Completed(App.ClickMainMenuItem("View > Arrange Graphs > Row"));
                ToggleLegend();
                TakeScreenshot(App.MainWindow, 17, WINDOW_WIDTH, WINDOW_HEIGHT);
            }

            Completed(App.ClickMainMenuItem("View > Mass Errors > Histogram"));
            Completed(MassErrors.ClickMenuItem(null, "Transitions > All"));
            AssertMassErrors(2.7, 3.3);
            TakeScreenshot(MassErrors, 18, 600, 400);
            Completed(MassErrors.ClickMenuItem(null, "Transitions > Precursors"));
            AssertMassErrors(2.9, 2.1);
            Completed(MassErrors.DismissWithCancelButton());
        }

        private IUiWindow MassErrors => App.OpenWindows.Single(window =>
            window.FormId.StartsWith("GraphSummary:") && window.FormId.Contains("Mass Errors"));

        // The mean and standard deviation the histogram shows, to the one decimal place it shows them to
        private void AssertMassErrors(double mean, double standardDeviation)
        {
            var expected = new[] { mean, standardDeviation };
            bool IsExpected(string text)
            {
                var numbers = Regex.Matches(text, @"-?\d+[.,]\d+").Cast<Match>()
                    .Select(match => double.Parse(match.Value, CultureInfo.CurrentCulture)).ToArray();
                return numbers.Length == expected.Length &&
                       numbers.Zip(expected, (actual, value) => System.Math.Abs(actual - value)).All(difference => difference <= 0.101);
            }
            var labels = MassErrors.GetGraphPanes().Single().Labels;
            Assert.IsTrue(labels.Any(IsExpected), @"Expecting {0} among {1}", string.Join(@", ", expected), string.Join(@" | ", labels));
        }

        // In the imported document the tutorial supplies, the first peptide's peak integrated by hand in both runs,
        // then NYGLLYCFR's
        private void IntegratePeaks()
        {
            ChangePeakBounds(PIT01, 0, 45.3, 46.3);
            ChangePeakBounds(PIT02, 0, 45.4, 46.4);
            if (IsTakingScreenshots)
            {
                Completed(ShowReplicateChromatogram(GetReplicateName(PIT01)).ClickMenuItem(null, "Peptide ID Times > From Other Runs"));
                TakeScreenshot(App.MainWindow, 19, WINDOW_WIDTH, WINDOW_HEIGHT);

                ToggleLegend();
                App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 1);
                TakeScreenshot(ShowReplicateChromatogram(GetReplicateName(PIT01)), 20, 552, 600);

                ToggleLegend();
                App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.TransitionGroups, 1);
                TakeScreenshot(App.MainWindow, 21, WINDOW_WIDTH, WINDOW_HEIGHT);

                App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Transitions, 22);
                Completed(App.ClickMainMenuItem("View > Transitions > Products"));
                TakeScreenshot(ShowReplicateChromatogram(GetReplicateName(PIT01)), 22, 293, 328);
                TakeScreenshot(ShowReplicateChromatogram(GetReplicateName(PIT02)), 23, 292, 328);
                Completed(App.ClickMainMenuItem("View > Transitions > All"));
                ShowReplicateChromatogram(GetReplicateName(PIT01));
            }

            FindTarget(@"NYGLLYCFR");
            int pepIndex = App.Document.Peptides.ToList().FindIndex(nodePep => nodePep.Peptide.Sequence == @"NYGLLYCFR");
            Assert.IsTrue(pepIndex >= 0);
            AssertPeptideSelected(@"NYGLLYCFR");
            ChangePeakBounds(PIT01, pepIndex, 65.36, 66.7);
            ChangePeakBounds(PIT02, pepIndex, 64.89, 66.2);
            if (IsTakingScreenshots)
            {
                ShowReplicateChromatogram(GetReplicateName(PIT01));
                TakeScreenshot(App.MainWindow, 24, WINDOW_WIDTH, WINDOW_HEIGHT);
                App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.TransitionGroups, 13);
                TakeScreenshot(App.MainWindow, 25, WINDOW_WIDTH, WINDOW_HEIGHT);
            }
        }

        // Understanding Extracted Chromatograms: the scans at an interfering peak and at two forms of one fragment, and
        // three scans in a row where interference moves the targeted peak out of the extraction window
        private void ReviewFullScans()
        {
            App.SelectedResultsIndex = App.Document.Settings.MeasuredResults.Chromatograms.IndexOf(chrom => chrom.Name.EndsWith(PIT01));
            TakeScreenshot(ShowFullScan(70.19, GetTransition(IonType.precursor, 1, 1)), 26, SCAN_WIDTH, SCAN_HEIGHT);
            TakeScreenshot(ShowFullScan(70.79, GetTransition(IonType.y, 10, 1)), 27, SCAN_WIDTH, SCAN_HEIGHT);
            TakeScreenshot(ShowFullScan(70.79, GetTransition(IonType.y, 10, 2)), 28, SCAN_WIDTH, SCAN_HEIGHT);

            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 2);
            AssertPeptideSelected("ELVYETVR");
            App.SelectedResultsIndex = App.Document.Settings.MeasuredResults.Chromatograms.IndexOf(chrom => chrom.Name.EndsWith(PIT02));
            var precursor = MostIntenseTransition(true);
            int number = 29;
            foreach (double time in new[] { 41.67, 41.68, 41.7 })
            {
                var fullScan = ShowFullScan(time, precursor);
                Completed(fullScan.ZoomGraphX(504, 506));
                TakeScreenshot(fullScan, number++, SCAN_WIDTH, 276);
            }
            TakeCoverScreenshot();
        }

        // The transition of the selected precursor for an ion: a fragment by its ordinal and charge, or a precursor's
        // isotope peak
        private IdentityPath GetTransition(IonType ionType, int ordinalOrMassIndex, int charge)
        {
            var groupPath = App.SelectedPath.GetPathTo((int)SrmDocument.Level.TransitionGroups);
            var nodeGroup = (TransitionGroupDocNode)App.Document.FindNode(groupPath);
            var nodeTran = nodeGroup.Transitions.Single(node => node.Transition.IonType == ionType &&
                (ionType == IonType.precursor
                    ? node.Transition.MassIndex == ordinalOrMassIndex
                    : node.Transition.Ordinal == ordinalOrMassIndex && node.Transition.Charge == charge));
            return new IdentityPath(groupPath, nodeTran.Id);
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
    }
}

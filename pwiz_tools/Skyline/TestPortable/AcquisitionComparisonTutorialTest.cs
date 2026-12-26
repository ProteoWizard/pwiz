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
using SkylineTool;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineTestPortable;
using pwiz.SkylineTestUtil;

// Not with the other portable tests: this imports as much data as TestPerf's tests, which are only run when
// perf tests are, which the namespace says
namespace TestPerf
{
    /// <summary>
    /// The Acquisition Comparison tutorial, as TestPerf's AcquisitionComparisonTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone: the same peptides measured with PRM, DIA and DDA. The library predicted with
    /// Koina, which needs its server, is left out, as the original does except when it takes screenshots.
    /// </summary>
    [TestClass]
    public class AcquisitionComparisonTutorialTest : AbstractTutorialAppTest
    {
        private const string ROOT_DIR = "AcquisitionComparisonMzml";
        private const string PRM_DATA_DIR = "1_PRM";
        private const string DIA_DATA_DIR = "2_DIA";
        private const string DDA_DATA_DIR = "3_DDA";
        private const string PROCAL_LIBRARY = "PROCAL";
        private const string WIZARD = "ImportPeptideSearchDlg";
        private const string ASSOCIATE_PROTEINS = "AssociateProteinsDlg";
        private const string NEXT = "Next >";
        private const string FINISH = "Finish";
        private const string EXT_MZML = ".mzML";
        private const string LIST_BOX = "ListBox";
        private const string CHECKED_LIST = "CheckedListBox";
        private const int REPLICATE_COUNT = 4;
        private const int WINDOW_WIDTH = 1456, WINDOW_HEIGHT = 880;
        private const int LOAD_WAIT_MILLIS = 5 * 60 * 1000;
        private const int IMPORT_WAIT_MILLIS = 15 * 60 * 1000;

        [TestMethod, NoParallelTesting(TestExclusionReason.RESOURCE_INTENSIVE)]
        public void TestAcquisitionComparisonTutorialPortable()
        {
            TutorialName = "AcquisitionComparison";
            TestFilesZipPaths = new[] { @"http://skyline.ms/tutorials/AcquisitionComparisonMzml.zip" };
            TestFilesPersistent = new[] { ".mzML", ".tsv", ".speclib", "mqpar.xml", "msms.txt" };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath) => TestFilesDirs[0].GetTestPath(Path.Combine(ROOT_DIR, relativePath));

        private static string Format(IFormattable value) => value.ToString(null, CultureInfo.CurrentCulture);

        private static string Centroided => TransitionFullScan.MassAnalyzerToString(FullScanMassAnalyzerType.centroided);

        private IUiWindow TargetsForm => App.OpenWindows.First(window => window.FormId.StartsWith(@"SequenceTreeForm"));

        protected override void DoTest()
        {
            App.NewDocument();
            PrepareTargets();
            App.SaveDocument(GetTestPath("Tutorial_Libraries.sky"));
            ProcessPrmData();
            ProcessDiaData();
            ProcessDdaData();
        }

        // Loading Libraries and Inserting FASTA sequences: the peptides' library, the peptides, and their transitions
        private void PrepareTargets()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Library"));
            var editList = Opened(peptideSettings.ClickButton("Edit list..."), "EditListDlg");
            var editLibrary = Opened(editList.ClickButton("Add..."), "EditLibraryDlg");
            Completed(editLibrary.SetValue("Name", PROCAL_LIBRARY));
            Completed(editLibrary.SetValue("Path", GetTestPath(Path.Combine(PRM_DATA_DIR, PROCAL_LIBRARY + BiblioSpecLiteSpec.EXT))));
            Completed(editLibrary.DismissWithAcceptButton());
            Completed(editList.DismissWithAcceptButton());
            Completed(peptideSettings.CheckItem(CHECKED_LIST, PROCAL_LIBRARY, true));
            TakeScreenshot(peptideSettings, 1);
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForDocumentLoaded(LOAD_WAIT_MILLIS);

            var explorer = Shown(() => App.ClickMainMenuItem("View > Libraries > Library Explorer"), "ViewLibraryDlg");
            WaitForCondition(() => explorer.GetGraphPanes().First().Curves.Any(), message: @"Expecting the library's spectra");
            TakeScreenshot(explorer, 2, 1010, 611);
            Completed(explorer.DismissWithCancelButton());

            var openDialog = Opened(App.ClickMainMenuItem("File > Import > FASTA..."), "Dialog:");
            Completed(openDialog.SetValue("File name", GetTestPath(Path.Combine(PRM_DATA_DIR, "PROCAL.FASTA"))));
            Completed(openDialog.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.PeptideCount > 0, message: @"Expecting the peptides");
            WaitForDocumentLoaded();
            var firstPeptide = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            App.SelectedPath = firstPeptide;
            if (IsTakingScreenshots)
            {
                Completed(App.ClickMainMenuItem("View > Library Match"));
                var libraryMatch = App.OpenWindows.Single(window => window.FormId.Contains("Library Match"));
                TakeScreenshot(App.MainWindow, 3, 926, 610);
                Completed(libraryMatch.ClickMenuItem(null, "Ion Types > B"));
                Completed(App.ClickMainMenuItem("Edit > Expand All > Precursors"));
                TakeTopLeftScreenshot(TargetsForm, 4, 262, 306);
            }
            ChangeTransitionSettings();
            TakeTopLeftScreenshot(TargetsForm, 9, 262, 306);
        }

        private void ChangeTransitionSettings()
        {
            var document = App.Document;
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Filter"));
            Assert.AreEqual(Format(2), transitionSettings.GetValue("Precursor charges"));
            Assert.AreEqual(Format(1), transitionSettings.GetValue("Ion charges"));
            Completed(transitionSettings.SetValue("Ion types", "y, b, p"));
            Completed(transitionSettings.SetValue("From", TransitionFilter.StartFragmentFinder.ION_2.Label));
            Completed(transitionSettings.SetValue("To", TransitionFilter.EndFragmentFinder.LAST_ION.Label));
            foreach (var ion in transitionSettings.GetOptions("Special ions"))
                Completed(transitionSettings.CheckItem("Special ions", ion, false));
            TakeScreenshot(transitionSettings, 5);

            Completed(transitionSettings.ClickButton("Library"));
            Assert.AreEqual(Format(0.5), transitionSettings.GetValue("Ion match tolerance"));
            Completed(transitionSettings.SetValue("product ions", Format(6)));
            Completed(transitionSettings.SetValue("minimum product ions", Format(6)));
            Completed(transitionSettings.SetValue("From filtered product ions", true.ToString()));
            TakeScreenshot(transitionSettings, 6);

            Completed(transitionSettings.ClickButton("Instrument"));
            Completed(transitionSettings.SetValue("Min m/z", Format(350)));
            TakeScreenshot(transitionSettings, 7);

            Completed(transitionSettings.ClickButton("Full-Scan"));
            Completed(transitionSettings.SetValue("Isotope peaks included", FullScanPrecursorIsotopes.Count.GetLocalizedString()));
            Completed(transitionSettings.SetValue("Precursor mass analyzer", Centroided));
            Assert.AreEqual(Format(10), transitionSettings.GetValue("Mass Accuracy"));
            TakeScreenshot(transitionSettings, 8);
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition settings to change");
            WaitForDocumentLoaded();

            var settings = App.Document.Settings.TransitionSettings;
            Assert.AreEqual(6, settings.Libraries.IonCount);
            Assert.AreEqual(6, settings.Libraries.MinIonCount);
            Assert.AreEqual(350, settings.Instrument.MinMz);
            Assert.AreEqual(FullScanMassAnalyzerType.centroided, settings.FullScan.PrecursorMassAnalyzer);
            // Three isotope peaks and the six most intense product ions of the library spectrum
            Assert.AreEqual(9, App.Document.PeptideTransitionGroups.First().TransitionCount);
        }

        // PRM data analysis
        private void ProcessPrmData()
        {
            App.SaveDocument(GetTestPath("Tutorial_PRM.sky"));
            var document = App.Document;
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Full-Scan"));
            Completed(transitionSettings.SetValue("Acquisition method", FullScanAcquisitionMethod.PRM.Label));
            Completed(transitionSettings.SetValue("Product mass analyzer", Centroided));
            Completed(transitionSettings.SetValue("Include all matching scans", true.ToString()));
            TakeScreenshot(transitionSettings, 18);
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition settings to change");
            var fullScan = App.Document.Settings.TransitionSettings.FullScan;
            Assert.AreEqual(FullScanAcquisitionMethod.PRM, fullScan.AcquisitionMethod);
            Assert.AreEqual(FullScanMassAnalyzerType.centroided, fullScan.ProductMassAnalyzer);
            Assert.AreEqual(10, fullScan.ProductRes);
            Assert.AreEqual(RetentionTimeFilterType.none, fullScan.RetentionTimeFilterType);

            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            TakeScreenshot(importResults, 19);
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            ChooseAllFiles(openDataSource, PRM_DATA_DIR);
            KeepPrefix(openDataSource.ClickButton("Open"));
            WaitForImport("PRM");

            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            Completed(App.ClickMainMenuItem("View > Transitions > Split Graph"));
            if (IsTakingScreenshots)
            {
                var chromatogram = ShowReplicateChromatogram("PRM_100fmol");
                Completed(chromatogram.ClickMenuItem(null, "Legend"));
                var peakAreas = ShowPeakAreaReplicateComparison();
                Completed(peakAreas.ClickMenuItem(null, "Legend"));
                Completed(peakAreas.DockBeside(chromatogram.FormId, "Right"));
                Completed(App.ClickMainMenuItem("View > Retention Times > Replicate Comparison"));
                var retentionTimes = App.OpenWindows.Single(window => window.FormId.Contains("Retention Times - Replicate Comparison"));
                Completed(retentionTimes.ClickMenuItem(null, "Legend"));
                Completed(retentionTimes.DockBeside(peakAreas.FormId, "Bottom"));
                Completed(App.ClickMainMenuItem("View > Arrange Graphs > Tiled"));
                Completed(ShowReplicateChromatogram("PRM_100fmol").ClickMenuItem(null, "Synchronize Zooming"));
                TakeScreenshot(App.MainWindow, 20, WINDOW_WIDTH, WINDOW_HEIGHT);
                TakeCoverScreenshot();
            }
            App.SaveDocument(App.DocumentFilePath);
        }

        private void ChooseAllFiles(IUiWindow openDataSource, string folder)
        {
            // The files which persist are not in the test's own folder
            string anyFile = Path.Combine(folder, folder.Substring(folder.IndexOf('_') + 1) + "_1fmol" + EXT_MZML);
            Completed(openDataSource.SetValue("Source name", Path.GetDirectoryName(GetTestPath(anyFile))));
            Completed(openDataSource.ClickButton("Open"));
            var files = openDataSource.GetOptions(LIST_BOX).Where(file => file.EndsWith(EXT_MZML)).ToArray();
            Assert.AreEqual(REPLICATE_COUNT, files.Length);
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(files)));
        }

        // The replicates keep the part of their names they share
        private void KeepPrefix(ActionResult result)
        {
            var nameDlg = OpenedNext(result, "ImportResultsNameDlg");
            Completed(nameDlg.ClickButton("Do not remove"));
            // The import may show its window as the dialog closes
            nameDlg.DismissWithAcceptButton();
        }

        private void WaitForImport(string prefix)
        {
            WaitForCondition(() => App.Document.Settings.HasResults, LOAD_WAIT_MILLIS, @"Expecting the import to start");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            var names = App.Document.Settings.MeasuredResults.Chromatograms.Select(chromatograms => chromatograms.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(new[] { "_01fmol", "_100fmol", "_10fmol", "_1fmol" }.Select(name => prefix + name)
                .OrderBy(name => name, StringComparer.Ordinal).ToArray(), names);
        }

        private IUiWindow StartWizard(string documentName, string workflow, string searchFile, double scoreThreshold, int number)
        {
            App.NewDocument();
            App.SaveDocument(GetTestPath(documentName + SrmDocument.EXT));
            var wizard = Opened(App.ClickMainMenuItem("File > Import > Peptide Search..."), WIZARD);
            var addFiles = Opened(wizard.ClickButton("Add Files..."), "Dialog");
            Completed(addFiles.SetValue("File name", GetTestPath(searchFile)));
            Completed(addFiles.DismissWithAcceptButton());
            Completed(wizard.ClickButton(workflow));
            WaitForCondition(() => IsEnabled(wizard, NEXT), LOAD_WAIT_MILLIS, @"Expecting the score types to be read");
            Assert.AreEqual(scoreThreshold, double.Parse(Rows(wizard).Single()[2], CultureInfo.CurrentCulture));
            Assert.AreEqual(false.ToString(), wizard.GetValue("Include ambiguous matches"));
            TakeScreenshot(wizard, number);
            return wizard;
        }

        // DIA Data Analysis, from a DIA-NN search
        private void ProcessDiaData()
        {
            var wizard = StartWizard("Tutorial_DIA", "DIA", Path.Combine(DIA_DATA_DIR, "DIA_PROCAL.tsv.speclib"), 0.01, 21);
            wizard.ClickButton(NEXT);
            // The library has peak boundaries, so its own runs are the ones to import, as for DDA
            WaitForCondition(() => IsOnPage(wizard, "Extract Chromatograms", "Results files found"), LOAD_WAIT_MILLIS, @"Expecting the chromatograms page");
            WaitForCondition(() => IsEnabled(wizard, NEXT), message: @"Expecting the results files");
            TakeScreenshot(wizard, 22);
            KeepPrefix(wizard.ClickButton(NEXT));
            WaitForCondition(() => IsOnPage(wizard, "Add Modifications", "Select / deselect all"), message: @"Expecting the modifications page");
            Completed(wizard.ClickButton(NEXT));

            WaitForCondition(() => IsOnPage(wizard, "Configure Transition Settings", "Product ions from"), message: @"Expecting the transition settings page");
            Completed(wizard.SetValue("Use DIA precursor window for exclusion", false.ToString()));
            Completed(wizard.SetValue("Precursor charges", "2, 3"));
            Completed(wizard.SetValue("Min m/z", Format(350)));
            Completed(wizard.SetValue("Product ions from", TransitionFilter.StartFragmentFinder.ION_2.Label));
            Completed(wizard.SetValue(UiName == UI_WINFORMS ? "product ions" : "min product ions", Format(3)));
            Assert.AreEqual(Format(2000), wizard.GetValue("Max m/z"));
            Assert.AreEqual(TransitionFilter.EndFragmentFinder.LAST_ION.Label, wizard.GetValue("Product ions to"));
            Assert.AreEqual(Format(6), wizard.GetValue("Pick"));
            Assert.AreEqual(Format(0.05), wizard.GetValue("Ion match tolerance"));
            TakeScreenshot(wizard, 23);
            Completed(wizard.ClickButton(NEXT));

            WaitForCondition(() => IsOnPage(wizard, "Configure Full-Scan Settings", "Isotope peaks included"), message: @"Expecting the full-scan settings page");
            Completed(wizard.SetValue("Isotope peaks included", FullScanPrecursorIsotopes.Count.GetLocalizedString()));
            Completed(wizard.SetValue("Precursor mass analyzer", Centroided));
            Assert.AreEqual(Centroided, wizard.GetValue("Product mass analyzer"));
            var isolationScheme = Opened(wizard.SetValue("Isolation scheme", "<Add...>"), "EditIsolationSchemeDlg");
            Completed(isolationScheme.SetValue("Name", "DIA_40windows"));
            Completed(isolationScheme.ClickButton("Use results data isolation targets"));
            Completed(isolationScheme.DismissWithAcceptButton());
            TakeScreenshot(wizard, 24);
            Completed(wizard.ClickButton(NEXT));

            ChooseFasta(wizard);
            Completed(wizard.SetValue("Decoy generation method", DecoyGeneration.SHUFFLE_SEQUENCE));
            Assert.AreEqual(false.ToString(), wizard.GetValue("Automatically train mProphet model"));
            TakeScreenshot(wizard, 25);
            AssociateProteins(wizard, 26, 2, 80, 90, 780);
            WaitForImport("DIA");
            ReviewResults("DIA", 5, 27);
        }

        private void ChooseFasta(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Import FASTA (required)", "FASTA file"), message: @"Expecting the FASTA page");
            Assert.AreEqual("Trypsin [KR | P]", wizard.GetValue("Enzyme"));
            Assert.AreEqual(Format(0), wizard.GetValue("Max missed cleavages"));
            var fastaDialog = Opened(wizard.ClickButton("Browse..."), "Dialog");
            Completed(fastaDialog.SetValue("File name", GetTestPath(Path.Combine(PRM_DATA_DIR, "PROCAL.fasta"))));
            Completed(fastaDialog.DismissWithAcceptButton());
        }

        private void AssociateProteins(IUiWindow wizard, int number, params int[] targetCounts)
        {
            wizard.ClickButton(FINISH);
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(ASSOCIATE_PROTEINS + ":")), LOAD_WAIT_MILLIS,
                @"Expecting the Associate Proteins form");
            var associateProteins = FindWindow(ASSOCIATE_PROTEINS);
            WaitForCondition(() => IsEnabled(associateProteins, "OK"), LOAD_WAIT_MILLIS, @"Expecting the protein association");
            var texts = associateProteins.GetTexts();
            Assert.IsTrue(texts.Any(text => HasCounts(text, targetCounts)), string.Join(@" | ", texts));
            TakeScreenshot(associateProteins, number);
            associateProteins.DismissWithAcceptButton();
        }

        // The chromatograms with the times the search identified the peptide
        private void ReviewResults(string prefix, int precursorIndex, int number)
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.TransitionGroups, precursorIndex);
            Assert.AreEqual("ISLGEHEGGGK", ((pwiz.Skyline.Model.Peptide)App.SelectedPath.GetIdentity((int)SrmDocument.Level.Molecules)).Sequence);
            if (IsTakingScreenshots)
            {
                ShowReplicateChromatogram(prefix + "_100fmol");
                Completed(App.ClickMainMenuItem("View > Arrange Graphs > Tiled"));
                TakeScreenshot(App.MainWindow, number, WINDOW_WIDTH, WINDOW_HEIGHT);
                TakeMenuScreenshot(ShowReplicateChromatogram(prefix + "_01fmol"), null, "Peptide ID Times > Matching", number + 1, 646, 620);
            }
            App.SaveDocument(App.DocumentFilePath);
        }

        // DDA Data Analysis, from a MaxQuant search
        private void ProcessDdaData()
        {
            var wizard = StartWizard("Tutorial_DDA", "DDA with MS1 filtering", Path.Combine(DDA_DATA_DIR, "msms.txt"), 0.05, 29);
            wizard.ClickButton(NEXT);
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(@"MessageDlg:")), LOAD_WAIT_MILLIS,
                @"Expecting the library build message");
            var ambiguousDlg = FindWindow("MessageDlg");
            StringAssert.Contains(ambiguousDlg.GetFormInfo().DetailedMessage,
                Resources.BiblioSpecLiteBuilder_AmbiguousMatches_The_library_built_successfully__Spectra_matching_the_following_peptides_had_multiple_ambiguous_peptide_matches_and_were_excluded_);
            Completed(ambiguousDlg.DismissWithAcceptButton());
            // Found because the library's spectra were read from them
            WaitForCondition(() => IsOnPage(wizard, "Extract Chromatograms", "Results files found"), LOAD_WAIT_MILLIS, @"Expecting the chromatograms page");
            WaitForCondition(() => IsEnabled(wizard, NEXT), message: @"Expecting the results files");
            TakeScreenshot(wizard, 30);
            KeepPrefix(wizard.ClickButton(NEXT));
            WaitForCondition(() => IsOnPage(wizard, "Add Modifications", "Select / deselect all"), message: @"Expecting the modifications page");
            TakeScreenshot(wizard, 31);
            Completed(wizard.ClickButton(NEXT));

            WaitForCondition(() => IsOnPage(wizard, "Configure Full-Scan Settings", "Isotope peaks included"), message: @"Expecting the full-scan settings page");
            Completed(wizard.SetValue("Precursor charges", "2, 3"));
            Assert.AreEqual(FullScanPrecursorIsotopes.Count.GetLocalizedString(), wizard.GetValue("Isotope peaks included"));
            Assert.AreEqual(Format(3), wizard.GetValue("Peaks"));
            Assert.AreEqual(Centroided, wizard.GetValue("Precursor mass analyzer"));
            Assert.AreEqual(Format(10), wizard.GetValue("Mass Accuracy"));
            TakeScreenshot(wizard, 32);
            Completed(wizard.ClickButton(NEXT));

            ChooseFasta(wizard);
            TakeScreenshot(wizard, 33);
            AssociateProteins(wizard, 34, 1, 40, 44, 132);
            WaitForImport("DDA");
            ReviewResults("DDA", 7, 35);
        }
    }
}

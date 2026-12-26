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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Lists;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineTestPortable;
using pwiz.SkylineTestUtil;

namespace TestPerf // This would be in TestTutorials if it did not involve a 1.5 GB download
{
    /// <summary>
    /// The Parallel Reaction Monitoring With an Orbitrap tutorial, as TestPerf's OrbiPrmTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone: a library built from the search of the heavy peptides, the isolation lists, the
    /// samples quantified against the heavy peptides and calibrated by their amounts, and the conditions compared. The
    /// method has another name because test names must be unique.
    /// </summary>
    [TestClass]
    public class OrbiPrmTutorialTest : AbstractTutorialAppTest
    {
        private const string ROOT_DIR = "PRM-OrbiRaw";
        private const string LIBRARY_DIR = "Heavy Library";
        private const string SAMPLES_DIR = @"PRM data\Samples";
        private const string STANDARDS_DIR = @"PRM data\Standards";
        private const string STANDARD_NAME = "heavy-PRM";
        private const string RAW_EXTENSION = ".raw";
        private static readonly string[] CONDITIONS = { "G1", "G2M", "S" };
        private static readonly string[] SAMPLE_NAMES = CONDITIONS
            .SelectMany(condition => Enumerable.Range(1, 3).Select(i => condition + "_rep" + i)).ToArray();

        private const string HEAVY_LIBRARY = "heavy";
        private const string SHOTGUN_LIBRARY = "shotgun";
        private const string HEAVY_K = "Label:13C(6)15N(2) (C-term K)";
        private const string HEAVY_R = "Label:13C(6)15N(4) (C-term R)";
        private const string QUANT_UNITS = "fmol";
        private const string CONDITION = "Condition";
        private const string BIO_REPLICATE = "BioReplicate";
        private const string REPORT_QUANT = "PRM-Quant";

        private const string PROTEOME_NAME = "mouse-proteome";
        private const string LIBRARY_LIST = "Libraries";
        private const string ISOTOPE_LIST = "Isotope modifications";
        // The lists of forms with one list, a ListView, a ListBox or a CheckedListBox in WinForms Skyline
        private const string LIST_BOX = "ListBox";
        private const string CHECKED_LIST = "CheckedListBox";
        private const string TARGETS_FORM = "SequenceTreeForm";
        private const string CHROMATOGRAM_GRAPH = "GraphChromatogram";
        private const int LOAD_WAIT_MILLIS = 10 * 60 * 1000;

        private const int MAIN_WIDTH = 1262, MAIN_HEIGHT = 833;
        private const int GRID_WIDTH = 858, GRID_HEIGHT = 344;
        private const int FOLD_CHANGE_WIDTH = 367, FOLD_CHANGE_HEIGHT = 432;

        [TestMethod]
        public void TestOrbiPrmTutorialPortable()
        {
            TutorialName = "PRMOrbitrap";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/PRM-OrbiRaw.zip" };
            TestFilesPersistent = new[] { @"heavy-01.mzXML", @"heavy-01.pep.xml", @"heavy-02.mzXML", @"heavy-02.pep.xml", STANDARD_NAME + RAW_EXTENSION }
                .Concat(SAMPLE_NAMES.Select(name => name + RAW_EXTENSION)).ToArray();
            RunSkylineAppTest();
        }

        private IUiWindow MainWindow => App.MainWindow;

        // The "Edit list..." button of the isotope modifications, the second of the two on the Modifications tab
        private string EditIsotopeList => UiName == UI_WINFORMS ? "Button[1]" : "btnEditHeavyMods";

        private string GetTestPath(string relativePath) =>
            Path.Combine(TestFilesDirs[0].FullPath, ROOT_DIR, relativePath);

        private static string Format(double value) => value.ToString(CultureInfo.CurrentCulture);

        protected override void DoTest()
        {
            App.NewDocument();
            Completed(App.ClickMainMenuItem("Settings > Integrate All"));
            ChangePeptideSettings();
            ChangeTransitionSettings();
            InsertPeptideList();
            ExportIsolationList(ExportMethodType.Standard, "PRM_precursor_list.csv", 16);
            ImportStandard();
            CompareSchedulingWindows();
            ExportIsolationList(ExportMethodType.Scheduled, "PRM_precursor_list_scheduled.csv", 20);
            RemoveAndAddLightPrecursors();
            ImportSamples();
            ShowSamples();
            RefineTransitions();
            RemoveInterferingTransition();
            CalibrateWithInternalStandard();
            AnnotateReplicates();
            GroupByCondition();
            CompareGroups();
            ExportResultsReport();
        }

        private void ChangePeptideSettings()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Digestion"));
            Completed(peptideSettings.SetValue("Max missed cleavages", 1.ToString(CultureInfo.CurrentCulture)));
            BuildBackgroundProteome(peptideSettings);
            Completed(peptideSettings.SetValue("Enforce peptide uniqueness by", "Proteins"));
            TakeScreenshot(peptideSettings, 3);

            Completed(peptideSettings.ClickButton("Prediction"));
            Completed(peptideSettings.SetValue("Use measured retention times when present", true.ToString()));
            Completed(peptideSettings.SetValue("Time window", 5.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(peptideSettings, 4);

            Completed(peptideSettings.ClickButton("Filter"));
            Completed(peptideSettings.SetValue("Min length", 7.ToString(CultureInfo.CurrentCulture)));
            Completed(peptideSettings.SetValue("Max length", 26.ToString(CultureInfo.CurrentCulture)));
            Completed(peptideSettings.SetValue("Exclude N-terminal AAs", 0.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(peptideSettings, 5);

            Completed(peptideSettings.ClickButton("Library"));
            BuildHeavyLibrary(peptideSettings);
            AddShotgunLibrary(peptideSettings);
            foreach (var library in new[] { SHOTGUN_LIBRARY, HEAVY_LIBRARY })
                Completed(peptideSettings.CheckItem(LIBRARY_LIST, library, true));
            TakeScreenshot(peptideSettings, 6);

            Completed(peptideSettings.ClickButton("Modifications"));
            foreach (var heavyMod in new[] { HEAVY_K, HEAVY_R })
            {
                var editMods = Opened(peptideSettings.ClickButton(EditIsotopeList), "EditListDlg");
                var editMod = Opened(editMods.ClickButton("Add..."), "EditStaticModDlg");
                // The name is that of a Unimod modification, which fills in the rest
                Completed(editMod.SetValue("Name", heavyMod));
                Completed(editMod.DismissWithAcceptButton());
                Completed(editMods.DismissWithAcceptButton());
                Completed(peptideSettings.CheckItem(ISOTOPE_LIST, heavyMod, true));
            }
            TakeScreenshot(peptideSettings, 7);

            Completed(peptideSettings.ClickButton("Quantification"));
            Completed(peptideSettings.SetValue("Normalization method", NormalizationMethod.FromIsotopeLabelTypeName(IsotopeLabelType.HEAVY_NAME).ToString()));
            Completed(peptideSettings.SetValue("MS level", 2.ToString(CultureInfo.CurrentCulture)));
            Completed(peptideSettings.SetValue("Units", QUANT_UNITS));
            TakeScreenshot(peptideSettings, 8);
            Completed(peptideSettings.DismissWithAcceptButton());
            WaitForBackgroundProteomeLoaderCompleted(LOAD_WAIT_MILLIS);
            WaitForDocumentLoaded(LOAD_WAIT_MILLIS);

            var settings = App.Document.Settings.PeptideSettings;
            Assert.AreEqual(1, settings.DigestSettings.MaxMissedCleavages);
            Assert.AreEqual(PROTEOME_NAME, settings.BackgroundProteome.Name);
            Assert.AreEqual(PeptideFilter.PeptideUniquenessConstraint.protein, settings.Filter.PeptideUniqueness);
            Assert.AreEqual(5, settings.Prediction.MeasuredRTWindow);
            Assert.AreEqual(7, settings.Filter.MinPeptideLength);
            Assert.AreEqual(26, settings.Filter.MaxPeptideLength);
            Assert.AreEqual(0, settings.Filter.ExcludeNTermAAs);
            CollectionAssert.AreEqual(new[] { SHOTGUN_LIBRARY, HEAVY_LIBRARY }, settings.Libraries.LibrarySpecs.Select(spec => spec.Name).ToArray());
            CollectionAssert.AreEquivalent(new[] { HEAVY_K, HEAVY_R },
                settings.Modifications.GetModifications(IsotopeLabelType.heavy).Select(mod => mod.Name).ToArray());
            Assert.AreEqual(2, settings.Quantification.MsLevel);
            Assert.AreEqual(QUANT_UNITS, settings.Quantification.Units);
        }

        private void BuildBackgroundProteome(IUiWindow peptideSettings)
        {
            string proteomePath = GetTestPath(PROTEOME_NAME + ".protdb");
            var buildProteome = Opened(peptideSettings.SetValue("Background proteome", @"<Add...>"), "BuildBackgroundProteomeDlg");
            Completed(buildProteome.SetValue("Name", PROTEOME_NAME));
            var createDialog = Opened(buildProteome.ClickButton("Create..."), "Dialog:");
            Completed(createDialog.SetValue("File name", proteomePath));
            Completed(createDialog.DismissWithAcceptButton());
            WaitForCondition(() => proteomePath == buildProteome.GetValue("Proteome file"), message: @"Expecting " + proteomePath);
            var addDialog = Opened(buildProteome.ClickButton("Add File..."), "Dialog:");
            Completed(addDialog.SetValue("File name", GetTestPath(@"uniprot-mouse.fasta")));
            // The message about repeated sequences may show before the click is over, as in WinForms, or after it
            addDialog.DismissWithAcceptButton();
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(@"MessageDlg:")), LOAD_WAIT_MILLIS,
                @"Expecting the repeated sequences message");
            var repeatsDlg = FindWindow("MessageDlg");
            TakeScreenshot(repeatsDlg, 2);
            Completed(repeatsDlg.DismissWithAcceptButton());
            Completed(buildProteome.DismissWithAcceptButton());
            Assert.AreEqual(PROTEOME_NAME, peptideSettings.GetValue("Background proteome"));
        }

        // The library of the heavy peptides, built from the peptide search results of two runs
        private void BuildHeavyLibrary(IUiWindow peptideSettings)
        {
            var buildLibrary = Opened(peptideSettings.ClickButton("Build..."), "BuildLibraryDlg");
            Completed(buildLibrary.SetValue("Name", HEAVY_LIBRARY));
            Completed(buildLibrary.SetValue("Output path", GetTestPath(HEAVY_LIBRARY + ".blib")));
            Completed(buildLibrary.ClickButton("Next >"));
            var addFiles = Opened(buildLibrary.ClickButton("Add Files..."), "Dialog:");
            Completed(addFiles.SetValue("File name", string.Join(@" ", new[] { "heavy-01.pep.xml", "heavy-02.pep.xml" }
                .Select(name => GetPersistentPath(Path.Combine(ROOT_DIR, LIBRARY_DIR, name)).Quote()))));
            Completed(addFiles.DismissWithAcceptButton());
            // The file, its score type, which takes a moment to read, and its threshold
            WaitForCondition(() => Rows(buildLibrary).Count(row => double.TryParse(row[2], out _)) == 2, LOAD_WAIT_MILLIS,
                @"Expecting the score types of the search results");
            Completed(buildLibrary.SetCurrentCellAddress(null, 2, 0));
            Completed(buildLibrary.SetGridText(null, Format(0.1)));
            Assert.AreEqual(TextUtil.LineSeparate(Format(0.1), Format(0.1)), TextUtil.LineSeparate(Rows(buildLibrary).Select(row => row[2])));
            Completed(buildLibrary.ClickButton("Finish"));
            WaitForCondition(() => peptideSettings.GetOptions(LIBRARY_LIST).Contains(HEAVY_LIBRARY), LOAD_WAIT_MILLIS,
                @"Expecting the library to be built");
        }

        private void AddShotgunLibrary(IUiWindow peptideSettings)
        {
            var editList = Opened(peptideSettings.ClickButton("Edit list..."), "EditListDlg");
            var editLibrary = Opened(editList.ClickButton("Add..."), "EditLibraryDlg");
            Completed(editLibrary.SetValue("Name", SHOTGUN_LIBRARY));
            Completed(editLibrary.SetValue("Path", GetTestPath(@"Shotgun Library\shotgun.blib")));
            Completed(editLibrary.DismissWithAcceptButton());
            Completed(editList.SetValue(LIST_BOX, SHOTGUN_LIBRARY));
            Completed(editList.ClickButton("Up"));
            Completed(editList.DismissWithAcceptButton());
            CollectionAssert.AreEqual(new[] { SHOTGUN_LIBRARY, HEAVY_LIBRARY }, peptideSettings.GetOptions(LIBRARY_LIST).ToArray());
        }

        private void ChangeTransitionSettings()
        {
            var document = App.Document;
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Prediction"));
            TakeScreenshot(transitionSettings, 9);

            Completed(transitionSettings.ClickButton("Filter"));
            Completed(transitionSettings.SetValue("Precursor charges", "2, 3"));
            Completed(transitionSettings.SetValue("Ion charges", "1, 2"));
            Completed(transitionSettings.SetValue("Ion types", "y, b"));
            Completed(transitionSettings.SetValue("From", Resources.TransitionFilter_FragmentStartFinders_ion_1));
            Completed(transitionSettings.SetValue("To", Resources.TransitionFilter_FragmentEndFinders_last_ion));
            foreach (var ion in transitionSettings.GetOptions("Special ions"))
                Completed(transitionSettings.CheckItem("Special ions", ion, false));
            Completed(transitionSettings.SetValue("Precursor m/z exclusion window", 5.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(transitionSettings, 10);

            Completed(transitionSettings.ClickButton("Library"));
            Completed(transitionSettings.SetValue("Ion match tolerance", Format(0.05)));
            Completed(transitionSettings.SetValue("product ions", 10.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("minimum product ions", 3.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("From filtered product ions", true.ToString()));
            TakeScreenshot(transitionSettings, 11);

            Completed(transitionSettings.ClickButton("Instrument"));
            Completed(transitionSettings.SetValue("Min m/z", 340.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Max m/z", 1200.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(transitionSettings, 12);

            Completed(transitionSettings.ClickButton("Full-Scan"));
            Completed(transitionSettings.SetValue("Acquisition method", FullScanAcquisitionMethod.PRM.Label));
            Completed(transitionSettings.SetValue("Product mass analyzer", TransitionFullScan.MassAnalyzerToString(FullScanMassAnalyzerType.centroided)));
            Completed(transitionSettings.SetValue("Mass Accuracy", 10.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Include all matching scans", true.ToString()));
            TakeScreenshot(transitionSettings, 13);
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition settings to change");

            var settings = App.Document.Settings.TransitionSettings;
            Assert.AreEqual(0, settings.Filter.MeasuredIons.Count);
            Assert.AreEqual(TransitionLibraryPick.filter, settings.Libraries.Pick);
            Assert.AreEqual(10, settings.Libraries.IonCount);
            Assert.AreEqual(3, settings.Libraries.MinIonCount);
            Assert.AreEqual(FullScanAcquisitionMethod.PRM, settings.FullScan.AcquisitionMethod);
            Assert.AreEqual(FullScanMassAnalyzerType.centroided, settings.FullScan.ProductMassAnalyzer);
            Assert.AreEqual(RetentionTimeFilterType.none, settings.FullScan.RetentionTimeFilterType);
        }

        private void InsertPeptideList()
        {
            WaitForBackgroundProteomeLoaderCompleted();
            // The header line, then the modified sequence in the third column
            var peptides = File.ReadAllLines(GetTestPath(@"target_peptides.csv")).Skip(1).Select(line => line.ParseCsvFields()[2]);
            var pasteDlg = Opened(App.ClickMainMenuItem("Edit > Insert > Peptides..."), "PasteDlg");
            Completed(pasteDlg.SetCurrentCellAddress(null, 0, 0));
            Completed(pasteDlg.SetGridText(null, TextUtil.LineSeparate(peptides)));
            TakeScreenshot(pasteDlg, 14);
            Completed(pasteDlg.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.MoleculeCount > 0, message: @"Expecting the peptides");
            WaitForDocumentLoaded(LOAD_WAIT_MILLIS);
            AssertEx.IsDocumentState(App.Document, null, 19, 31, 106, 882);

            Completed(App.ClickMainMenuItem("Edit > Expand All > Precursors"));
            SelectTarget(SrmDocument.Level.Molecules, 0);
            TakeScreenshot(MainWindow, 15, 1086, 650);
            App.SaveDocument(GetTestPath("PRM_Proteome.sky"));
        }

        private void SelectTarget(SrmDocument.Level level, int index)
        {
            App.SelectedPath = App.Document.GetPathTo((int)level, index);
        }

        private void ExportIsolationList(ExportMethodType methodType, string fileName, int number)
        {
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Isolation List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Instrument type", ExportInstrumentType.THERMO_FUSION));
            Completed(exportDlg.SetValue("Method type", methodType.GetLocalizedString()));
            TakeScreenshot(exportDlg, number);
            string path = GetTestPath(fileName);
            var saveDialog = OpenedNext(exportDlg.ClickButton("OK"), "Dialog");
            Completed(saveDialog.SetValue("File name", path));
            Completed(saveDialog.DismissWithAcceptButton());
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId == exportDlg.FormId),
                message: @"Expecting the export dialog to close");
            // A line for each precursor after the header
            Assert.AreEqual(App.Document.PeptideTransitionGroupCount + 1, File.ReadAllLines(path).Length);
        }

        private void ImportResults(string folder, string[] names, int? number)
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            if (number.HasValue)
                TakeScreenshot(importResults, number.Value);
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", GetPersistentPath(Path.Combine(ROOT_DIR, folder))));
            Completed(openDataSource.ClickButton("Open"));
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(names.Select(name => name + RAW_EXTENSION))));
            openDataSource.ClickButton("Open");
            WaitForCondition(() => App.Document.Settings.HasResults && App.Document.Settings.MeasuredResults.Chromatograms.Count == names.Length,
                LOAD_WAIT_MILLIS, @"Expecting the results of " + string.Join(@", ", names));
            WaitForDocumentLoaded(LOAD_WAIT_MILLIS);
            CollectionAssert.AreEqual(names, App.Document.Settings.MeasuredResults.Chromatograms.Select(chromatograms => chromatograms.Name).ToArray());
        }

        // The run of the heavy peptides alone, which leaves the precursors it measured
        private void ImportStandard()
        {
            ImportResults(STANDARDS_DIR, new[] { STANDARD_NAME }, 17);
            Completed(App.ClickMainMenuItem("Refine > Remove Missing Results"));
            AssertEx.IsDocumentState(App.Document, null, 19, 31, 62, 518);
            ShowPeakAreaReplicateComparison();
            Completed(App.ClickMainMenuItem("View > Retention Times > Replicate Comparison"));
            if (UiName != UI_WINFORMS)
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
            SelectTarget(SrmDocument.Level.Molecules, 0);
            TakeScreenshot(MainWindow, 18, 1086, 783);
            Completed(App.ClickMainMenuItem("Edit > Collapse All > Peptides"));
            App.SaveDocument(GetTestPath("PRM_Scheduled.sky"));
        }

        private void CompareSchedulingWindows()
        {
            Completed(App.ClickMainMenuItem("View > Retention Times > Scheduling"));
            IUiWindow Scheduling() => App.OpenWindows.Single(window => window.FormId.StartsWith(@"GraphSummary:") && window.FormId.Contains(@"Scheduling"));
            var properties = Opened(Scheduling().ClickMenuItem(null, "Properties..."), "SchedulingGraphPropertyDlg");
            var windows = new[] { 1, 2, 5, 10 };
            Completed(properties.SetValue("Time windows", string.Join(@",", windows)));
            Completed(properties.DismissWithAcceptButton());
            WaitForCondition(() => Scheduling().GetGraphPanes().Single().Curves.Count == windows.Length, message: @"Expecting a curve for each time window");
            // The wider the window, the more precursors are measured at once. The document's own window is drawn first.
            var counts = Scheduling().GetGraphPanes().Single().Curves
                .OrderBy(curve => int.Parse(Regex.Match(curve.Label, @"\d+").Value, CultureInfo.InvariantCulture))
                .Select(curve => curve.Y.Max()).ToArray();
            CollectionAssert.AreEqual(counts.OrderBy(count => count).ToArray(), counts);
            Assert.IsTrue(counts[0] < counts[windows.Length - 1]);
            TakeScreenshot(Scheduling(), 19, 561, 384);
            Completed(Scheduling().DismissWithCancelButton());
        }

        // The tip that the light precursors can be removed, and added again, both of which Undo takes back
        private void RemoveAndAddLightPrecursors()
        {
            App.SaveDocument(App.DocumentFilePath);
            Assert.AreEqual(62, App.Document.PeptideTransitionGroupCount);
            RefineLightPrecursors(false, 31);
            RefineLightPrecursors(true, 62);
            App.UndoRedo(-1);
            Assert.AreEqual(31, App.Document.PeptideTransitionGroupCount);
            App.UndoRedo(-1);
            Assert.AreEqual(62, App.Document.PeptideTransitionGroupCount);
        }

        private void RefineLightPrecursors(bool add, int expectedCount)
        {
            var refineDlg = Opened(App.ClickMainMenuItem("Refine > Advanced..."), "RefineDlg");
            if (add)
                Completed(refineDlg.SetValue("Add", true.ToString()));
            Completed(refineDlg.SetValue(add ? "Add label type" : "Remove label type", IsotopeLabelType.LIGHT_NAME));
            Completed(refineDlg.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.PeptideTransitionGroupCount == expectedCount,
                message: string.Format(@"Expecting {0} precursors", expectedCount));
        }

        private void ImportSamples()
        {
            var manageResults = Opened(App.ClickMainMenuItem("Edit > Manage Results..."), "ManageResultsDlg");
            Completed(manageResults.ClickButton("Remove All"));
            Completed(manageResults.DismissWithAcceptButton());
            WaitForCondition(() => !App.Document.Settings.HasResults, message: @"Expecting the results to be removed");
            App.SaveDocument(App.DocumentFilePath);
            ImportResults(SAMPLES_DIR, SAMPLE_NAMES, null);
        }

        // The runs of each condition in a pane, by its three replicates in tabs
        private void ShowSamples()
        {
            if (UiName != UI_WINFORMS)
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
            Completed(App.ClickMainMenuItem("View > Arrange Graphs > Tiled"));
            var arrangeGraphs = Opened(App.ClickMainMenuItem("View > Arrange Graphs > Grouped..."), "ArrangeGraphsGroupedDlg");
            Completed(arrangeGraphs.SetValue("Group panes", 3.ToString(CultureInfo.CurrentCulture)));
            Completed(arrangeGraphs.SetValue("Distribute graphs among groups", true.ToString()));
            Completed(arrangeGraphs.SetValue("Display", "Row"));
            Completed(arrangeGraphs.SetValue("Sort order", "Document"));
            Completed(arrangeGraphs.DismissWithAcceptButton());
            SelectTarget(SrmDocument.Level.Molecules, 0);
            TakeScreenshot(MainWindow, 21, MAIN_WIDTH, MAIN_HEIGHT);

            var chromatogram = App.OpenWindows.First(window => window.FormId.StartsWith(CHROMATOGRAM_GRAPH));
            Completed(chromatogram.ClickMenuItem(null, "Legend"));
            Completed(ShowPeakAreaReplicateComparison().ClickMenuItem(null, "Legend"));
            Completed(App.ClickMainMenuItem("View > Transitions > Split Graph"));
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            TakeScreenshot(MainWindow, 22, MAIN_WIDTH, MAIN_HEIGHT);
            TakeCoverScreenshot();

            NormalizeAreas(NormalizeOption.TOTAL);
            Completed(App.ClickMainMenuItem("Edit > Expand All > Peptides"));
            SelectTarget(SrmDocument.Level.TransitionGroups, 0);
            TakeScreenshot(MainWindow, 23, MAIN_WIDTH, MAIN_HEIGHT);
        }

        private void NormalizeAreas(NormalizeOption normalizeOption)
        {
            Completed(ShowPeakAreaReplicateComparison().ClickMenuItem(null, "Normalized To > " + normalizeOption.Caption));
        }

        private void RefineTransitions()
        {
            int transitionCount = App.Document.MoleculeTransitionCount;
            var targets = App.OpenWindows.First(window => window.FormId.StartsWith(TARGETS_FORM));
            var pickList = Shown(() => targets.ClickMenuItem("Targets", "Pick Children"), "PopupPickList");
            var picked = pickList.GetOptions(string.Empty);
            Assert.AreEqual(8, picked.Length);
            foreach (int index in new[] { 0, 1, 7 })
                Completed(pickList.CheckItem(string.Empty, picked[index], false));
            TakeScreenshot(pickList, 24);
            Completed(pickList.ClickButton("OK"));
            // The three transitions of the light precursor, and those of the heavy one, which are kept the same
            WaitForCondition(() => App.Document.MoleculeTransitionCount != transitionCount, message: @"Expecting the picked transitions");
            Assert.AreEqual(transitionCount - 6, App.Document.MoleculeTransitionCount);

            var document = App.Document;
            var refineDlg = Opened(App.ClickMainMenuItem("Refine > Advanced..."), "RefineDlg");
            Completed(refineDlg.ClickButton("Results"));
            Completed(refineDlg.SetValue("Min peak found ratio", Format(0.5)));
            Completed(refineDlg.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the document refined");
            AssertEx.IsDocumentState(App.Document, null, 19, 31, 62, 379);
            App.SaveDocument(GetTestPath("PRM_Picked.sky"));
        }

        private void RemoveInterferingTransition()
        {
            const string peptide = "EAGNINQSLLTLGR";
            FindTarget(peptide);
            AssertPeptideSelected(peptide);
            var peptidePath = App.SelectedPath.GetPathTo((int)SrmDocument.Level.Molecules);
            NormalizeAreas(NormalizeOption.FromIsotopeLabelType(IsotopeLabelType.heavy));
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 25, 700, 640);
            NormalizeAreas(NormalizeOption.NONE);
            int transitionCount = App.Document.MoleculeTransitionCount;
            var nodeGroup = ((PeptideDocNode)App.Document.FindNode(peptidePath)).TransitionGroups.First();
            App.SelectedPath = new IdentityPath(new IdentityPath(peptidePath, nodeGroup.TransitionGroup), nodeGroup.Transitions.ElementAt(6).Id);
            Completed(App.ClickMainMenuItem("Edit > Delete"));
            // Of the light precursor and of the heavy one
            Assert.AreEqual(transitionCount - 2, App.Document.MoleculeTransitionCount);
            App.SaveDocument(GetTestPath("PRM_Refined.sky"));
        }

        private void ShowDocumentGridReport(string reportName, int rowCount, int columnCount)
        {
            if (!App.OpenWindows.Any(window => window.FormId.StartsWith(@"DocumentGridForm:")))
                Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem("Reports", reportName));
            Assert.AreEqual(rowCount, Rows(DocumentGrid).Length);
            Assert.AreEqual(columnCount, Header(DocumentGrid).Length, TabSeparate(Header(DocumentGrid)));
        }

        private string[] GetColumn(string caption)
        {
            int column = GetColumnIndex(DocumentGrid, caption);
            return Rows(DocumentGrid).Select(row => row[column]).ToArray();
        }

        private int GetColumnIndex(IUiWindow window, string caption)
        {
            var header = Header(window);
            int column = Array.IndexOf(header, caption);
            Assert.AreNotEqual(-1, column, @"No column {0} among {1}", caption, TabSeparate(header));
            return column;
        }

        private void PasteColumn(string caption, IEnumerable<string> values)
        {
            Completed(DocumentGrid.SetCurrentCellAddress(null, GetColumnIndex(DocumentGrid, caption), 0));
            Completed(DocumentGrid.SetGridText(null, TextUtil.LineSeparate(values)));
        }

        private void CalibrateWithInternalStandard()
        {
            string ratioResults = Resources.ReportSpecList_GetDefaults_Peptide_Ratio_Results;
            ShowDocumentGridReport(ratioResults, 279, 7);
            string normalizedArea = string.Format(QuantificationStrings.QuantificationResult_ToString_Normalized_Area___0_, string.Empty);
            foreach (var quantification in GetColumn(ColumnCaptions.Quantification))
                StringAssert.Contains(quantification, normalizedArea);
            TakeScreenshot(DocumentGrid, 26, GRID_WIDTH, GRID_HEIGHT);

            ShowDocumentGridReport(Resources.Resources_ReportSpecList_GetDefaults_Peptide_Quantification, 31, 9);
            // The amount of each heavy peptide, in Appendix 1 of the tutorial
            var concentrations = new[]
            {
                10, 10, 10, 20, 10, 10, 10, 2, 2, 2, 100, 20, 10, 20, 10, 20, 20, 10, 10, 10, 2, 20, 20, 100, 20, 10, 10, 20, 10, 100, 10,
            };
            PasteColumn(ColumnCaptions.InternalStandardConcentration, concentrations.Select(value => value.ToString(CultureInfo.CurrentCulture)));
            CollectionAssert.AreEqual(concentrations.Select(value => (double?)value).ToArray(),
                App.Document.Molecules.Select(molecule => molecule.InternalStandardConcentration).ToArray());
            TakeScreenshot(DocumentGrid, 27, GRID_WIDTH, GRID_HEIGHT);

            ShowDocumentGridReport(ratioResults, 279, 7);
            foreach (var quantification in GetColumn(ColumnCaptions.Quantification))
                StringAssert.Contains(quantification, QUANT_UNITS);
            TakeScreenshot(DocumentGrid, 28, GRID_WIDTH, GRID_HEIGHT);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        private void AnnotateReplicates()
        {
            var documentSettings = Opened(App.ClickMainMenuItem("Settings > Document Settings"), "DocumentSettingsDlg");
            Completed(documentSettings.ClickButton("Annotations"));
            DefineReplicateAnnotation(documentSettings, CONDITION, AnnotationDef.AnnotationType.value_list, 29);
            DefineReplicateAnnotation(documentSettings, BIO_REPLICATE, AnnotationDef.AnnotationType.number, 30);
            foreach (var name in new[] { CONDITION, BIO_REPLICATE })
                Completed(documentSettings.CheckItem(CHECKED_LIST, name, true));
            TakeScreenshot(documentSettings, 31);
            Completed(documentSettings.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.Settings.DataSettings.AnnotationDefs.Count == 2, message: @"Expecting the annotations");

            ShowDocumentGridReport(Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates, SAMPLE_NAMES.Length, 5);
            PasteColumn(BIO_REPLICATE, Enumerable.Range(0, SAMPLE_NAMES.Length).Select(i => i.ToString(CultureInfo.CurrentCulture)));
            PasteColumn(CONDITION, SAMPLE_NAMES.Select(GetCondition));
            foreach (var chromatogramSet in App.Document.Settings.MeasuredResults.Chromatograms)
                Assert.AreEqual(GetCondition(chromatogramSet.Name), chromatogramSet.Annotations.GetAnnotation(CONDITION));
            TakeScreenshot(DocumentGrid, 32, 554, 300);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        private static string GetCondition(string sampleName) => sampleName.Substring(0, sampleName.IndexOf('_'));

        private void DefineReplicateAnnotation(IUiWindow documentSettings, string name, AnnotationDef.AnnotationType type, int number)
        {
            var defineAnnotation = Opened(documentSettings.ClickButton("Add..."), "DefineAnnotationDlg");
            Completed(defineAnnotation.SetValue("Name", name));
            Completed(defineAnnotation.SetValue("Type", ListPropertyType.GetAnnotationTypeName(type)));
            if (type == AnnotationDef.AnnotationType.value_list)
                Completed(defineAnnotation.SetValue("Values", TextUtil.LineSeparate(CONDITIONS)));
            Completed(defineAnnotation.CheckItem("Applies to", AnnotationDef.AnnotationTargetPluralName(AnnotationDef.AnnotationTarget.replicate), true));
            TakeScreenshot(defineAnnotation, number);
            Completed(defineAnnotation.DismissWithAcceptButton());
        }

        private void GroupByCondition()
        {
            Completed(App.ClickMainMenuItem("View > Transitions > Split Graph"));
            SelectTarget(SrmDocument.Level.Molecules, 0);
            Completed(ShowPeakAreaReplicateComparison().ClickMenuItem(null, "Group By > " + CONDITION));
            TakeScreenshot(ShowPeakAreaReplicateComparison(), 33, 339, 366);
            Completed(App.ClickMainMenuItem("View > Retention Times > Replicate Comparison"));
            var retentionTimes = App.OpenWindows.Single(window => window.FormId.StartsWith(@"GraphSummary:") && window.FormId.Contains(@"Retention Times"));
            TakeScreenshot(retentionTimes, 34, 339, 366);
            App.SaveDocument(GetTestPath("PRM_Annotated.sky"));
        }

        // The fold change of each protein, as the WinForms test has them
        private static readonly float[] G2M_VS_G1 =
        {
            1.39317822f, 4.608368f, 4.943386f, 22.3320484f, 15.2787361f, 9.21476f, 6.45845842f, 2.899078f, 1.79695535f,
            2.031291f, 3.80708241f, 6.77203751f, 6.023097f, 4.32763624f, 1.62340987f, 1.63163662f, 6.36888456f,
            2.99105954f, 2.07597923f
        };

        private static readonly float[] S_VS_G1 =
        {
            1.0682888f, 1.59095418f, 2.26486182f, 8.523212f, 4.90076971f, 3.23356247f, 2.37735367f, 1.53841f,
            1.01328349f, 1.41797793f, 1.648648f, 2.85256171f, 2.864974f, 1.62072313f, 0.7086786f, 0.9771881f,
            1.9611131f, 1.810476f, 1.18064868f
        };

        private void CompareGroups()
        {
            var documentSettings = Opened(App.ClickMainMenuItem("Settings > Document Settings"), "DocumentSettingsDlg");
            Completed(documentSettings.ClickButton("Group Comparisons"));
            var comparisons = new[] { "G2M", "S" };
            for (int i = 0; i < comparisons.Length; i++)
            {
                var editGroupComparison = Opened(documentSettings.ClickButton("Add..."), "EditGroupComparisonDlg");
                Completed(editGroupComparison.SetValue("Name", GetComparisonName(comparisons[i])));
                Completed(editGroupComparison.SetValue("Control group annotation", CONDITION));
                Completed(editGroupComparison.SetValue("Control group value", CONDITIONS[0]));
                Completed(editGroupComparison.SetValue("Value to compare against", comparisons[i]));
                Completed(editGroupComparison.SetValue("Identity annotation (for technical replicates)", BIO_REPLICATE));
                Completed(editGroupComparison.SetValue("Normalization method", NormalizeOption.FromIsotopeLabelType(IsotopeLabelType.heavy).ToString()));
                Completed(editGroupComparison.SetValue("Confidence level", 95.ToString(CultureInfo.CurrentCulture)));
                Completed(editGroupComparison.ClickButton("Protein"));
                TakeScreenshot(editGroupComparison, 35 + i);
                Completed(editGroupComparison.DismissWithAcceptButton());
            }
            TakeScreenshot(documentSettings, 37);
            Completed(documentSettings.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.Settings.DataSettings.GroupComparisonDefs.Count == comparisons.Length, message: @"Expecting the group comparisons");
            for (int i = 0; i < comparisons.Length; i++)
            {
                var groupComparisonDef = App.Document.Settings.DataSettings.GroupComparisonDefs[i];
                Assert.AreEqual(GetComparisonName(comparisons[i]), groupComparisonDef.Name);
                Assert.AreEqual(CONDITION, groupComparisonDef.ControlAnnotation);
                Assert.AreEqual(CONDITIONS[0], groupComparisonDef.ControlValue);
                Assert.AreEqual(comparisons[i], groupComparisonDef.CaseValue);
                Assert.AreEqual(BIO_REPLICATE, groupComparisonDef.IdentityAnnotation);
                Assert.IsTrue(groupComparisonDef.PerProtein);
            }

            VerifyFoldChanges(comparisons[0], G2M_VS_G1, 38);
            VerifyFoldChanges(comparisons[1], S_VS_G1, 39);

            var grid = ShowGroupComparison(comparisons[0]);
            Completed(grid.ClickButton("Bar Graph"));
            var barGraph = FindWindow("FoldChangeBarGraph");
            WaitForCondition(() => barGraph.GetGraphPanes().Any(pane => pane.Curves.Count > 0), message: @"Expecting the bars of the graph");
            Assert.AreEqual(G2M_VS_G1.Length, barGraph.GetGraphPanes().Single().Curves.First().Y.Count);
            TakeScreenshot(barGraph, 40, 530, 629);
            Completed(grid.ClickMenuItem(ColumnCaptions.FoldChangeResult, "Sort Ascending"));
            TakeScreenshot(barGraph, 41, 777, 565);
            Completed(barGraph.DismissWithCancelButton());
            Completed(FindWindow("FoldChangeGrid").DismissWithCancelButton());
            App.SaveDocument(GetTestPath("PRM_ttest.sky"));
        }

        private static string GetComparisonName(string condition) => condition + "-vs-" + CONDITIONS[0];

        private IUiWindow ShowGroupComparison(string condition)
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Group Comparisons > " + GetComparisonName(condition)));
            return FindWindow("FoldChangeGrid");
        }

        private void VerifyFoldChanges(string condition, float[] expected, int number)
        {
            var grid = ShowGroupComparison(condition);
            int foldChangeColumn = GetColumnIndex(grid, ColumnCaptions.FoldChangeResult);
            var foldChanges = Rows(grid).Select(row => row[foldChangeColumn]).ToArray();
            Assert.AreEqual(expected.Length, foldChanges.Length);
            for (int i = 0; i < expected.Length; i++)
            {
                // As "1.39 (95% CI:1.21 to 1.6)"
                string foldChange = foldChanges[i].Split(' ')[0];
                Assert.AreEqual(expected[i], double.Parse(foldChange, CultureInfo.CurrentCulture), 0.0051, foldChanges[i]);
            }
            TakeScreenshot(grid, number, FOLD_CHANGE_WIDTH, FOLD_CHANGE_HEIGHT);
            Completed(grid.DismissWithCancelButton());
        }

        private void ExportResultsReport()
        {
            var exportReport = Opened(App.ClickMainMenuItem("File > Export > Report..."), "ExportLiveReportDlg");
            var manageReports = Opened(exportReport.ClickButton("Edit list..."), "ManageViewsForm");
            var viewEditor = Opened(manageReports.ClickButton("Add..."), "ViewEditor");
            Completed(viewEditor.SetValue("Report Name", REPORT_QUANT));
            string peptidePath = TreePath(ColumnCaptions.Proteins, ColumnCaptions.Peptides);
            foreach (var column in new[]
                     {
                         TreePath(ColumnCaptions.Proteins, ColumnCaptions.ProteinName),
                         TreePath(peptidePath, ColumnCaptions.PeptideModifiedSequence),
                         TreePath(peptidePath, ColumnCaptions.PeptideResults, ColumnCaptions.RatioToStandard),
                         TreePath(peptidePath, ColumnCaptions.PeptideResults, ColumnCaptions.Quantification, ColumnCaptions.CalculatedConcentration),
                     })
            {
                Completed(viewEditor.CheckItem("TreeView", column, true));
            }
            Assert.AreEqual(4, viewEditor.GetOptions(LIST_BOX).Length);
            Completed(viewEditor.SetValue("Pivot Replicate Name", true.ToString()));
            TakeScreenshot(viewEditor, 42);
            var preview = Opened(viewEditor.ClickButton("Preview..."), "DocumentGridForm");
            Assert.AreEqual(31, Rows(preview).Length);
            // The protein, the peptide, and two values for each replicate
            Assert.AreEqual(2 + 2 * SAMPLE_NAMES.Length, Header(preview).Length);
            Completed(preview.DismissWithCancelButton());
            Completed(viewEditor.DismissWithAcceptButton());
            Completed(manageReports.DismissWithAcceptButton());
            Completed(exportReport.SetValue("Report", TreePath(PersistedViews.MainGroup.Label, REPORT_QUANT)));
            string path = GetTestPath(REPORT_QUANT + ".csv");
            var saveDialog = Opened(exportReport.ClickButton("Export"), "Dialog:");
            Completed(saveDialog.SetValue("File name", path));
            Completed(saveDialog.DismissWithAcceptButton());
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId.StartsWith("ExportLiveReportDlg:")),
                message: @"Expecting Export Report to close");
            Assert.AreEqual(31 + 1, File.ReadAllLines(path).Length);
        }
    }
}

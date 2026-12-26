/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Absolute Quantification tutorial, as TestTutorial's AbsoluteQuantTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone, so it runs against every user interface: the transition settings,
    /// the heavy lysine modification, the inserted peptide, the exported transition list, the imported
    /// standards and sample, the quantification settings, the concentrations of the standards in the
    /// Document Grid, and the calibration curve. The window layouts the WinForms test restores are left
    /// out. In Auto-Screenshot mode, the steps it shares with the tutorial save their screenshots, numbered
    /// as the tutorial numbers them. The method is not named TestAbsoluteQuantTutorial because TestRunner
    /// requires test names to be unique.
    /// </summary>
    [TestClass]
    public class AbsoluteQuantTutorialTest : AbstractTutorialAppTest
    {
        private const string HEAVY_K = "Label:13C(6)15N(2) (C-term K)";
        private const string PEPTIDE = "IEAIPQIDK";
        private const string PROTEIN = "GST-tag";
        private const string SAMPLE_REPLICATE = "FOXN1-GST";
        private const string QUANT_UNITS = "fmol/ul";
        private const string COLLISION_ENERGY = "Thermo TSQ Vantage";
        private const string TRANSITION_LIST_FILE = "Quant_Abs_Thermo_TSQ_Vantage.csv";
        // The list of files in the data source dialog, a ListView in WinForms Skyline
        private const string LIST_BOX = "ListBox";
        private const string ISOTOPE_LIST = "Isotope modifications";
        private const string SAMPLE_TYPE = "Sample Type";
        private const string ANALYTE_CONCENTRATION = "Analyte Concentration";
        private const string MAIN_WINDOW = "SkylineWindow";
        private const string CHROMATOGRAM_GRAPH = "GraphChromatogram";
        private const string RETENTION_TIMES_GRAPH = "GraphSummary:Retention Times";
        private const string CALIBRATION_FORM = "CalibrationForm";
        private const int IMPORT_WAIT_MILLIS = 10 * 60 * 1000;
        private static readonly double[] CONCENTRATIONS = { 40, 12.5, 5, 2.5, 1, .5, .25, .1 };

        [TestMethod]
        public void TestAbsoluteQuantTutorialPortable()
        {
            TutorialName = "AbsoluteQuant";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/AbsoluteQuantMzml.zip" };
            RunSkylineAppTest();
        }

        // The "Edit list..." button of the isotope modifications, the second of the two on the Modifications tab
        private string EditIsotopeList
        {
            get { return UiName == UI_WINFORMS ? "Button[1]" : "btnEditHeavyMods"; }
        }

        private IUiWindow MainWindow => App.OpenWindows.First(window => window.FormId.StartsWith(MAIN_WINDOW));

        // The folder of the tutorial's runs, where the document is saved
        private string DataFolder
        {
            get
            {
                return Path.GetDirectoryName(Directory.GetFiles(TestFilesDirs[0].FullPath, "*.mzML", SearchOption.AllDirectories).First());
            }
        }

        protected override void DoTest()
        {
            App.NewDocument();
            ChangeTransitionSettings();
            AddHeavyModification();
            InsertPeptide();
            App.SaveDocument(Path.Combine(DataFolder, "test_file.sky"));
            ShowTargets();
            ExportTransitionList();
            ImportStandards();
            ImportSample();
            ExploreSample();
            ChangeQuantificationSettings();
            SetConcentrations();
            ShowCalibrationCurve();
        }

        // Generating a Transition List, p. 4: the Prediction and Filter tabs of the transition settings
        private void ChangeTransitionSettings()
        {
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Prediction"));
            Completed(transitionSettings.SetValue("Precursor mass", MassType.Monoisotopic.GetLocalizedString()));
            Completed(transitionSettings.SetValue("Product ion mass", MassType.Monoisotopic.GetLocalizedString()));
            Completed(transitionSettings.SetValue("Collision energy", COLLISION_ENERGY));
            Completed(transitionSettings.SetValue("Declustering potential", Resources.SettingsList_ELEMENT_NONE_None));
            TakeScreenshot(transitionSettings, 1);

            Completed(transitionSettings.ClickButton("Filter"));
            Completed(transitionSettings.SetValue("Precursor charges", 2.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Ion charges", 1.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Ion types", IonType.y.ToString()));
            Completed(transitionSettings.SetValue("From", Resources.TransitionFilter_FragmentStartFinders_ion_3));
            Completed(transitionSettings.SetValue("To", Resources.TransitionFilter_FragmentEndFinders_last_ion_minus_1));
            Completed(transitionSettings.SetValue("Special ions", string.Empty));
            TakeScreenshot(transitionSettings, 2);
            Completed(transitionSettings.DismissWithAcceptButton());

            var settings = App.Document.Settings.TransitionSettings;
            Assert.AreEqual(MassType.Monoisotopic, settings.Prediction.PrecursorMassType);
            Assert.AreEqual(MassType.Monoisotopic, settings.Prediction.FragmentMassType);
            Assert.AreEqual(COLLISION_ENERGY, settings.Prediction.CollisionEnergy.Name);
            Assert.IsNull(settings.Prediction.DeclusteringPotential);
            CollectionAssert.AreEqual(new[] { Adduct.DOUBLY_PROTONATED }, settings.Filter.PeptidePrecursorCharges.ToArray());
            CollectionAssert.AreEqual(new[] { Adduct.SINGLY_PROTONATED }, settings.Filter.PeptideProductCharges.ToArray());
            CollectionAssert.AreEqual(new[] { IonType.y }, settings.Filter.PeptideIonTypes.ToArray());
            Assert.AreEqual(Resources.TransitionFilter_FragmentStartFinders_ion_3, settings.Filter.FragmentRangeFirst.Label);
            Assert.AreEqual(Resources.TransitionFilter_FragmentEndFinders_last_ion_minus_1, settings.Filter.FragmentRangeLast.Label);
            Assert.AreEqual(0, settings.Filter.MeasuredIons.Count);
        }

        // p. 6: the heavy lysine modification, added to the isotope modifications and checked
        private void AddHeavyModification()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Modifications"));
            var editList = Opened(peptideSettings.ClickButton(EditIsotopeList), "EditListDlg");
            var editMod = Opened(editList.ClickButton("Add..."), "EditStaticModDlg");
            // The name is that of a Unimod modification, which fills in the rest
            Completed(editMod.SetValue("Name", HEAVY_K));
            TakeScreenshot(editMod, 3);
            Completed(editMod.DismissWithAcceptButton());
            Completed(editList.DismissWithAcceptButton());
            Completed(peptideSettings.CheckItem(ISOTOPE_LIST, HEAVY_K, true));
            TakeScreenshot(peptideSettings, 4);
            Completed(peptideSettings.DismissWithAcceptButton());

            var heavyMods = App.Document.Settings.PeptideSettings.Modifications.GetModifications(IsotopeLabelType.heavy);
            Assert.AreEqual(1, heavyMods.Count);
            Assert.AreEqual(HEAVY_K, heavyMods[0].Name);
            Assert.AreEqual("K", heavyMods[0].AAs);
            Assert.AreEqual(ModTerminus.C, heavyMods[0].Terminus);
            Assert.AreEqual(LabelAtoms.C13 | LabelAtoms.N15, heavyMods[0].LabelAtoms);
        }

        // p. 7: Edit > Insert > Peptides, with the peptide and the name of its protein
        private void InsertPeptide()
        {
            var pasteDlg = Opened(App.ClickMainMenuItem("Edit > Insert > Peptides..."), "PasteDlg");
            Completed(pasteDlg.SetCurrentCellAddress(null, 0, 0));
            Completed(pasteDlg.SetGridText(null, TabSeparate(PEPTIDE, PROTEIN)));
            TakeScreenshot(pasteDlg, 5, 700, 210);
            Completed(pasteDlg.DismissWithAcceptButton());

            var document = App.Document;
            Assert.AreEqual(1, document.MoleculeGroupCount);
            Assert.AreEqual(1, document.MoleculeCount);
            Assert.AreEqual(2, document.MoleculeTransitionGroupCount);
            Assert.AreEqual(10, document.MoleculeTransitionCount);
            Assert.AreEqual(PROTEIN, document.MoleculeGroups.First().Name);
            Assert.AreEqual(PEPTIDE, document.Molecules.First().Peptide.Sequence);
        }

        // p. 8: the precursors and transitions of the peptide, in the Targets view
        private void ShowTargets()
        {
            if (!IsTakingScreenshots)
                return;
            Completed(App.ClickMainMenuItem("Edit > Expand All > Precursors"));
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.MoleculeGroups, 0);
            TakeScreenshot(MainWindow, 6, 840, 410);
        }

        // p. 8: File > Export > Transition List, one list for a Thermo instrument
        private void ExportTransitionList()
        {
            string path = Path.Combine(DataFolder, TRANSITION_LIST_FILE);
            var exportDlg = Opened(App.ClickMainMenuItem("File > Export > Transition List..."), "ExportMethodDlg");
            Completed(exportDlg.SetValue("Instrument type", ExportInstrumentType.THERMO));
            Completed(exportDlg.SetValue("Optimizing", ExportOptimize.NONE));
            Completed(exportDlg.SetValue("Method type", ExportMethodType.Standard.GetLocalizedString()));
            TakeScreenshot(exportDlg, 7);
            var saveDialog = Opened(exportDlg.ClickButton("OK"), "Dialog:");
            Completed(saveDialog.SetValue("File name", path));
            Completed(saveDialog.DismissWithAcceptButton());
            WaitForCondition(() => File.Exists(path), message: @"Expecting " + path);
            WaitForCondition(() => !App.OpenWindows.Any(window => window.FormId.StartsWith("ExportMethodDlg")),
                message: @"Expecting the export dialog to close");
            // A line for each transition
            Assert.AreEqual(App.Document.MoleculeTransitionCount, File.ReadAllLines(path).Length);
        }

        // p. 10: the runs of the standards, which are all the runs but the first, each a replicate
        private void ImportStandards()
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            TakeScreenshot(importResults, 8);
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            var runs = openDataSource.GetOptions(LIST_BOX).Where(name => name.EndsWith(".mzML")).ToList();
            Assert.AreEqual(CONCENTRATIONS.Length + 1, runs.Count);
            Assert.AreEqual(SAMPLE_REPLICATE, Path.GetFileNameWithoutExtension(runs[0]));
            var standards = runs.Skip(1).ToList();
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(standards)));
            TakeScreenshot(openDataSource, 9);
            // The names of the runs start alike, which Skyline offers to remove from the names of the replicates
            var importResultsName = OpenedNext(openDataSource.ClickButton("Open"), "ImportResultsNameDlg");
            Completed(importResultsName.SetValue("Do not remove", true.ToString()));
            importResultsName.DismissWithAcceptButton();
            WaitForCondition(() => App.Document.Settings.HasResults, message: @"Expecting the import to start");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            CollectionAssert.AreEqual(standards.Select(Path.GetFileNameWithoutExtension).ToList(),
                chromatograms.Select(chromatogram => chromatogram.Name).ToList());
            Assert.IsTrue(chromatograms.All(chromatogram => chromatogram.IsLoaded));
            // WinForms Skyline tiles a chromatogram graph for each replicate, each zoomed to its peak. Avalonia has
            // one graph, which shows the replicate chosen, so the screenshot shows it for each replicate in turn.
            if (IsTakingScreenshots)
            {
                Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
                App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
                TakeScreenshot(chromatograms.Select(chromatogram => chromatogram.Name).ToList(), ShowChromatogram, 10, 1000, 620, 2);
            }
        }

        // Analyzing SRM Data from FOXN1-GST Sample, p. 14: the run of the sample, a replicate of its name
        private void ImportSample()
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            string run = openDataSource.GetOptions(LIST_BOX).First(name => name.EndsWith(".mzML"));
            Completed(openDataSource.SetValue(LIST_BOX, run));
            openDataSource.ClickButton("Open");
            WaitForCondition(() => App.Document.Settings.MeasuredResults.Chromatograms.Count == CONCENTRATIONS.Length + 1,
                message: @"Expecting the sample replicate");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            Assert.AreEqual(SAMPLE_REPLICATE, chromatograms.Last().Name);
            Assert.IsTrue(chromatograms.All(chromatogram => chromatogram.IsLoaded));
            App.SaveDocument(App.DocumentFilePath);
        }

        // p. 15: the peak areas and retention times of the replicates, and the chromatograms of the sample,
        // for the light precursor, the heavy one, and the peptide with its areas as ratios to heavy
        private void ExploreSample()
        {
            if (!App.Document.Settings.TransitionSettings.Integration.IsIntegrateAll)
                Completed(App.ClickMainMenuItem("Settings > Integrate All"));
            Assert.IsTrue(App.Document.Settings.TransitionSettings.Integration.IsIntegrateAll);
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Replicate Comparison")));
            var retentionTimes = App.OpenWindows.Single(window => window.FormId.StartsWith(RETENTION_TIMES_GRAPH));
            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(peakAreas.ClickMenuItem(null, "Normalized To > " + NormalizeOption.TOTAL.Caption));

            int sampleIndex = App.Document.Settings.MeasuredResults.Chromatograms.Count - 1;
            var chromatogram = ShowChromatogram(SAMPLE_REPLICATE);
            // The chromatograms, the retention times and the peak areas side by side, as the tutorial arranges them
            if (IsTakingScreenshots)
            {
                Completed(retentionTimes.DockBeside(chromatogram.FormId, "Right"));
                Completed(peakAreas.DockBeside(retentionTimes.FormId, "Right"));
            }

            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.TransitionGroups, 0);
            Assert.AreEqual(sampleIndex, App.SelectedResultsIndex);
            TakeScreenshot(MainWindow, 11, 1470, 656);
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.TransitionGroups, 1);
            TakeScreenshot(MainWindow, 12, 1470, 656);
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            Completed(peakAreas.ClickMenuItem(null, "Normalized To > " + NormalizeOption.FromIsotopeLabelType(IsotopeLabelType.heavy).Caption));
            TakeScreenshot(MainWindow, 13, 1470, 656);

            // Both precursors have a peak in every replicate
            var peptide = App.Document.Molecules.First();
            foreach (var transitionGroup in peptide.TransitionGroups)
            {
                Assert.AreEqual(CONCENTRATIONS.Length + 1, transitionGroup.Results.Count);
                Assert.IsTrue(transitionGroup.Results.All(chromInfos => chromInfos.Any(chromInfo => chromInfo.Area > 0)));
            }
        }

        // Shows the chromatograms of a replicate. Skyline shows a graph for each replicate once the document has
        // results; Avalonia's View > Chromatogram also brings forward the graph of the replicate chosen.
        private IUiWindow ShowChromatogram(string replicate)
        {
            App.SelectedResultsIndex = App.Document.Settings.MeasuredResults.Chromatograms.ToList()
                .FindIndex(chromatograms => chromatograms.Name == replicate);
            if (UiName != UI_WINFORMS)
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
            string formId = CHROMATOGRAM_GRAPH + ":" + replicate;
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId == formId), message: @"Expecting " + formId);
            return App.GetWindow(formId);
        }

        // Generating a Calibration Curve, p. 19: a linear fit of the ratios to heavy, in fmol/ul
        private void ChangeQuantificationSettings()
        {
            NormalizationMethod normalizationMethod = new NormalizationMethod.RatioToLabel(IsotopeLabelType.heavy);
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Quantification"));
            Completed(peptideSettings.SetValue("Regression fit", RegressionFit.LINEAR.ToString()));
            Completed(peptideSettings.SetValue("Normalization method", normalizationMethod.ToString()));
            Completed(peptideSettings.SetValue("Units", QUANT_UNITS));
            TakeScreenshot(peptideSettings, 14);
            Completed(peptideSettings.DismissWithAcceptButton());

            var quantification = App.Document.Settings.PeptideSettings.Quantification;
            Assert.AreEqual(RegressionFit.LINEAR, quantification.RegressionFit);
            Assert.AreEqual(normalizationMethod, quantification.NormalizationMethod);
            Assert.AreEqual(QUANT_UNITS, quantification.Units);
        }

        // p. 20: the replicates of the standards, with their concentrations, in the Document Grid
        private void SetConcentrations()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem("Reports", Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates));
            int sampleTypeColumn = ColumnIndex(DocumentGrid, SAMPLE_TYPE);
            int concentrationColumn = ColumnIndex(DocumentGrid, ANALYTE_CONCENTRATION);
            Completed(DocumentGrid.SetCurrentCellAddress(null, sampleTypeColumn, 0));
            Completed(DocumentGrid.SetGridText(null, TextUtil.LineSeparate(CONCENTRATIONS.Select(concentration => SampleType.STANDARD.ToString()))));
            Completed(DocumentGrid.SetCurrentCellAddress(null, concentrationColumn, 0));
            Completed(DocumentGrid.SetGridText(null, TextUtil.LineSeparate(CONCENTRATIONS.Select(concentration => concentration.ToString(CultureInfo.CurrentCulture)))));

            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            for (int i = 0; i < CONCENTRATIONS.Length; i++)
            {
                Assert.AreEqual(SampleType.STANDARD, chromatograms[i].SampleType, chromatograms[i].Name);
                Assert.AreEqual(CONCENTRATIONS[i], chromatograms[i].AnalyteConcentration, chromatograms[i].Name);
            }
            Assert.AreEqual(SampleType.UNKNOWN, chromatograms.Last().SampleType);
            TakeScreenshot(DocumentGrid, 15, 370, 315);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        // p. 21: the calibration curve of the peptide
        private void ShowCalibrationCurve()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            Completed(App.ClickMainMenuItem("View > Calibration Curve"));
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(CALIBRATION_FORM)),
                message: @"Expecting " + CALIBRATION_FORM);
            var calibrationForm = App.OpenWindows.First(window => window.FormId.StartsWith(CALIBRATION_FORM));
            TakeScreenshot(calibrationForm, 16, 565, 450);
            if (IsTakingScreenshots)
            {
                // The calibration curve beside the summary graphs, one above the other, for the cover
                var retentionTimes = App.OpenWindows.Single(window => window.FormId.StartsWith(RETENTION_TIMES_GRAPH));
                Completed(ShowPeakAreaReplicateComparison().DockBeside(retentionTimes.FormId, "Bottom"));
                TakeCoverScreenshot();
            }
        }

        private static int ColumnIndex(IUiWindow window, string caption)
        {
            int column = System.Array.IndexOf(Header(window), caption);
            Assert.AreNotEqual(-1, column, caption);
            return column;
        }
    }
}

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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestPortable;
using pwiz.SkylineTestUtil;

// A perf test, as TestPerf's HiResMetabolomicsTutorialTest is: its 2 GB of data are downloaded and the test run
// only when perf tests are, which the namespace says
namespace TestPerf
{
    /// <summary>
    /// The High Resolution Metabolomics tutorial, as TestPerf's HiResMetabolomicsTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone, so it runs against every user interface: the transition settings for
    /// precursors of [M+H] measured at high resolution, the transition list pasted with a column the tutorial has
    /// Skyline ignore and the document's settings left to choose the transitions, the surrogate standard, the
    /// runs imported, the quantification settings, the sample types and the molecules' own quantification in the
    /// Document Grid, and the calibration curve. The window layouts and cover shot of the WinForms test are left
    /// out. The class is not named HiResMetabolomicsTutorialTest, which TestPerf's test is named in this same
    /// namespace, nor the method TestHiResMetabolomicsTutorial, because TestRunner requires test names to be unique.
    /// </summary>
    [TestClass]
    public class HiResMetabolomicsPortableTest : AbstractTutorialAppTest
    {
        private const string TARGETS_FORM = "SequenceTreeForm";
        private const string CALIBRATION_FORM = "CalibrationForm";
        private const string REPORTS = "Reports";
        // The list of files in the data source dialog, a ListView in WinForms Skyline
        private const string LIST_BOX = "ListBox";
        private const string DATA_FOLDER = "HiResMetabolomics_mzML";
        private const string DATA_FILE_EXTENSION = ".mzML";
        private const string TRANSITION_LIST = "PUFA_TransitionList.csv";
        private const string DOCUMENT_NAME = "FattyAcids_demo.sky";
        private const string QUANT_UNITS = "uM";
        // The column of the transition list that holds the precursor charges, which the tutorial has Skyline ignore
        private const int PRECURSOR_CHARGE_COLUMN = 4;
        // The molecule the tutorial makes the surrogate standard
        private const int SURROGATE_STANDARD_INDEX = 3;
        private const int ISOTOPE_PEAKS = 2;
        private const int RESOLVING_POWER = 70000, RESOLVING_POWER_MZ = 200;
        private const int REPLICATE_COUNT = 16;
        private const int IMPORT_WAIT_MILLIS = 30 * 60 * 1000;
        private const int WINDOW_WIDTH = 943;
        private const int WINDOW_HEIGHT = 647;
        // As the original: the normalization method the second molecule gets is the seventh of the grid's drop-down
        // list, which starts with an empty choice
        private const int INDEX_OF_HEAVY_DHA = 6;
        // The concentration multipliers of the molecules, in the order of the document
        private static readonly double[] CONCENTRATION_MULTIPLIERS = { 2838.0, 54.0, 984.0, 118.0 };

        [TestMethod]
        public void TestHiResMetabolomicsTutorialPortable()
        {
            TutorialName = "HiResMetabolomics";
            // The runs are kept where the zip is, as the original keeps its Waters runs, so that they are not
            // extracted again each time
            TestFilesPersistent = new[] { DATA_FILE_EXTENSION };
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/HiResMetabolomics2_mzML.zip" };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath)
        {
            return TestFilesDirs[0].GetTestPath(Path.Combine(DATA_FOLDER, relativePath));
        }

        // The box of the Insert Transition List form, which says how to paste into it
        private string TransitionListText
        {
            get { return UiName == UI_WINFORMS ? "TextBox" : "Press Ctrl-V to paste here."; }
        }

        private static IList<ChromatogramSet> Chromatograms(SrmDocument document)
        {
            return document.Settings.HasResults
                ? (IList<ChromatogramSet>)document.Settings.MeasuredResults.Chromatograms
                : new ChromatogramSet[0];
        }

        protected override void DoTest()
        {
            App.NewDocument();
            App.ModeUI = SrmDocument.DOCUMENT_TYPE.small_molecules;
            Assert.AreEqual(SrmDocument.DOCUMENT_TYPE.small_molecules, App.ModeUI);

            ChangeTransitionSettings();
            InsertTransitionList();
            SetSurrogateStandard();
            App.SaveDocument(GetTestPath(DOCUMENT_NAME));
            ImportResults();
            VerifyResults();
            ShowGraphs();
            ChangeQuantificationSettings();
            SetSampleTypes();
            SetMoleculeQuantification();
            ShowCalibrationCurve();
        }

        // Setting up the Transition Settings, p. 4: precursors of [M+H] alone, with their first two isotope peaks
        // extracted at the resolving power of an Orbitrap
        private void ChangeTransitionSettings()
        {
            var document = App.Document;
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Filter"));
            Completed(transitionSettings.SetValue("Precursor adducts", Adduct.M_PLUS_H.AdductFormula));
            Completed(transitionSettings.SetValue("Fragment adducts", Adduct.M_PLUS.AdductFormula));
            Completed(transitionSettings.SetValue("Ion types", TransitionFilter.PRECURSOR_ION_CHAR));
            Completed(transitionSettings.SetValue("Auto-select all matching transitions", true.ToString()));
            TakeScreenshot(transitionSettings, 1);
            Completed(transitionSettings.ClickButton("Prediction"));
            Completed(transitionSettings.SetValue("Product ion mass", MassType.Monoisotopic.GetLocalizedString()));

            Completed(transitionSettings.ClickButton("Full-Scan"));
            Completed(transitionSettings.SetValue("Isotope peaks included", FullScanPrecursorIsotopes.Count.GetLocalizedString()));
            Completed(transitionSettings.SetValue("Precursor mass analyzer", TransitionFullScan.ORBITRAP));
            Completed(transitionSettings.SetValue("Peaks", ISOTOPE_PEAKS.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Resolving power", RESOLVING_POWER.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("At", RESOLVING_POWER_MZ.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Include all matching scans", true.ToString()));
            TakeScreenshot(transitionSettings, 2);
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition settings to change");

            var settings = App.Document.Settings.TransitionSettings;
            CollectionAssert.AreEqual(new[] { Adduct.M_PLUS_H }, settings.Filter.SmallMoleculePrecursorAdducts.ToArray());
            CollectionAssert.AreEqual(new[] { Adduct.M_PLUS }, settings.Filter.SmallMoleculeFragmentAdducts.ToArray());
            CollectionAssert.AreEqual(new[] { IonType.precursor }, settings.Filter.SmallMoleculeIonTypes.ToArray());
            Assert.IsTrue(settings.Filter.AutoSelect);
            Assert.AreEqual(MassType.Monoisotopic, settings.Prediction.FragmentMassType);
            var fullScan = settings.FullScan;
            Assert.AreEqual(FullScanPrecursorIsotopes.Count, fullScan.PrecursorIsotopes);
            Assert.AreEqual(ISOTOPE_PEAKS, fullScan.PrecursorIsotopeFilter);
            Assert.AreEqual(FullScanMassAnalyzerType.orbitrap, fullScan.PrecursorMassAnalyzer);
            Assert.AreEqual(RESOLVING_POWER, fullScan.PrecursorRes);
            Assert.AreEqual(RESOLVING_POWER_MZ, fullScan.PrecursorResMz);
            Assert.AreEqual(RetentionTimeFilterType.none, fullScan.RetentionTimeFilterType);
        }

        // Importing the transition list, p. 5: Check For Errors finds the precursor charges in the way of the
        // adducts, so that column is ignored, and once it is inserted the document's settings choose the
        // transitions, its precursors and their isotope peaks
        private void InsertTransitionList()
        {
            var document = App.Document;
            string text = GetCsvFileText(GetTestPath(TRANSITION_LIST));
            var insertDialog = Opened(App.ClickMainMenuItem("Edit > Insert > Transition List..."), "InsertTransitionListDlg");
            TakeScreenshot(insertDialog, 3);
            var columnSelect = OpenedNext(insertDialog.SetValue(TransitionListText, text), "ImportTransitionListColumnSelectDlg");
            Completed(columnSelect.SetValue("Molecules", true.ToString()));
            TakeScreenshot(columnSelect, 4);

            var errorDialog = Opened(columnSelect.ClickButton("Check For Errors"), "ImportTransitionListErrorDlg");
            TakeScreenshot(errorDialog, 5);
            Completed(errorDialog.DismissWithAcceptButton());
            Completed(columnSelect.SetValue(ColumnTypeList(text, PRECURSOR_CHARGE_COLUMN), TransitionListColumnType.IgnoreColumnName));
            TakeScreenshot(columnSelect, 6);

            var autoSelect = OpenedNext(columnSelect.DismissWithAcceptButton(), "MultiButtonMsgDlg");
            TakeScreenshot(autoSelect, 7);
            Completed(autoSelect.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition list to be inserted");

            var docTargets = App.Document;
            AssertEx.IsDocumentState(docTargets, null, 1, 4, 7, 14);
            Assert.IsFalse(docTargets.MoleculeTransitions.Any(transition => !transition.Transition.IsPrecursor()));
            Completed(App.ClickMainMenuItem("Edit > Expand All > Precursors"));
            TakeScreenshot(App.MainWindow, 8, WINDOW_WIDTH, WINDOW_HEIGHT);
        }

        // As AbstractFunctionalTest.GetCsvFileText: the file's text, with the list separator and decimal
        // separator of the culture
        private static string GetCsvFileText(string filePath)
        {
            if (TextUtil.CsvSeparator == TextUtil.SEPARATOR_CSV)
                return File.ReadAllText(filePath);
            var sb = new StringBuilder();
            string decimalSep = CultureInfo.InvariantCulture.NumberFormat.NumberDecimalSeparator;
            string decimalIntl = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
            foreach (var line in File.ReadLines(filePath))
            {
                string[] fields = line.ParseDsvFields(TextUtil.SEPARATOR_CSV);
                for (int i = 0; i < fields.Length; i++)
                {
                    if (double.TryParse(fields[i], NumberStyles.Number, CultureInfo.InvariantCulture, out _))
                        fields[i] = fields[i].Replace(decimalSep, decimalIntl);
                }
                sb.AppendLine(fields.ToCsvLine());
            }
            return sb.ToString();
        }

        // The drop-down list of a column of the transition list. WinForms Skyline numbers the lists, Avalonia
        // labels each with the column's header.
        private string ColumnTypeList(string text, int column)
        {
            if (UiName == UI_WINFORMS)
                return string.Format(CultureInfo.InvariantCulture, "LiteDropDownList[{0}]", column);
            string header = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
            return header.ParseDsvFields(TextUtil.CsvSeparator)[column];
        }

        // p. 7: the fourth molecule made the surrogate standard, in the Targets tree's right-click menu
        private void SetSurrogateStandard()
        {
            var document = App.Document;
            var moleculePath = document.GetPathTo((int)SrmDocument.Level.Molecules, SURROGATE_STANDARD_INDEX);
            App.SelectedPath = moleculePath;
            TakeMenuScreenshot(App.MainWindow, "Targets", TreePath("Set Standard Type", "Surrogate Standard"), 9, WINDOW_WIDTH, WINDOW_HEIGHT);
            Completed(App.GetWindow(TargetsFormId).ClickMenuItem("Targets", TreePath("Set Standard Type", "Surrogate Standard")));
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the standard type to change");

            var molecules = App.Document.Molecules.ToList();
            for (int i = 0; i < molecules.Count; i++)
            {
                Assert.AreEqual(i == SURROGATE_STANDARD_INDEX ? StandardType.SURROGATE_STANDARD : null,
                    molecules[i].GlobalStandardType, molecules[i].ModifiedTarget.ToString());
            }
        }

        private string TargetsFormId => App.OpenWindows.First(window => window.FormId.StartsWith(TARGETS_FORM)).FormId;

        // Importing Results, p. 8: every run in the tutorial's folder, each a replicate
        private void ImportResults()
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", Path.Combine(TestFilesDirs[0].PersistentFilesDir, DATA_FOLDER)));
            Completed(openDataSource.ClickButton("Open"));
            var runs = openDataSource.GetOptions(LIST_BOX).Where(name => name.EndsWith(DATA_FILE_EXTENSION)).ToList();
            Assert.AreEqual(REPLICATE_COUNT, runs.Count);
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            TakeScreenshot(openDataSource, 10);
            openDataSource.ClickButton("Open");
            WaitForCondition(() => Chromatograms(App.Document).Count == runs.Count, message: @"Expecting a replicate for each run");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);

            var chromatograms = Chromatograms(App.Document);
            CollectionAssert.AreEquivalent(runs.Select(Path.GetFileNameWithoutExtension).ToList(),
                chromatograms.Select(chromatogram => chromatogram.Name).ToList());
            Assert.IsTrue(chromatograms.All(chromatogram => chromatogram.IsLoaded));
        }

        // As the original: every replicate has a peak for the four molecules, for each of their four light
        // precursors and three heavy ones, and eight light and six heavy transitions, but one, missing a light one
        private void VerifyResults()
        {
            var docResults = App.Document;
            // peptides, transition groups, heavy transition groups, transitions, heavy transitions
            var expectedTransCount = new Dictionary<string, int[]>
            {
                {"default", new[] {4, 4, 3, 8, 6}}, // Most have these values
                {"ID31609_01_E749_4745_091517", new[] {4, 4, 3, 7, 6}},
            };
            string message = string.Empty;
            foreach (var chromatogramSet in Chromatograms(docResults))
            {
                if (!expectedTransCount.TryGetValue(chromatogramSet.Name, out var transitions))
                    transitions = expectedTransCount["default"];
                try
                {
                    AssertResult.IsDocumentResultsState(docResults, chromatogramSet.Name, transitions[0], transitions[1],
                        transitions[2], transitions[3], transitions[4]);
                }
                catch (Exception x)
                {
                    message = TextUtil.LineSeparate(message, x.Message);
                }
            }
            Assert.IsTrue(string.IsNullOrEmpty(message), message);
        }

        // p. 10: the chromatograms of the molecules, then the summary graphs above them and the Document Grid beside them
        private void ShowGraphs()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.MoleculeGroups, 0);
            if (!IsTakingScreenshots)
                return;
            Completed(App.ClickMainMenuItem("View > Chromatogram"));
            TakeScreenshot(App.MainWindow, 11, WINDOW_WIDTH, WINDOW_HEIGHT);

            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Replicate Comparison")));
            var retentionTimes = App.OpenWindows.Single(window => window.FormId.StartsWith("GraphSummary:Retention Times"));
            var chromatogram = App.OpenWindows.Single(window => window.FormId.StartsWith("GraphChromatogram:"));
            Completed(peakAreas.DockBeside(chromatogram.FormId, "Top"));
            Completed(retentionTimes.DockBeside(peakAreas.FormId, "Right"));
            ShowDocumentGrid(Resources.PersistedViews_GetDefaults_Molecule_Quantification);
            Completed(DocumentGrid.DockBeside(chromatogram.FormId, "Right"));
            TakeScreenshot(App.MainWindow, 12, WINDOW_WIDTH, WINDOW_HEIGHT);
        }

        // Molecule Settings, p. 12: a line through zero of the ratios to heavy, unweighted, of all MS levels, in uM
        private void ChangeQuantificationSettings()
        {
            NormalizationMethod normalizationMethod = new NormalizationMethod.RatioToLabel(IsotopeLabelType.heavy);
            var moleculeSettings = Opened(App.ClickMainMenuItem("Settings > Molecule Settings..."), "PeptideSettingsUI");
            Completed(moleculeSettings.ClickButton("Quantification"));
            Completed(moleculeSettings.SetValue("Regression fit", RegressionFit.LINEAR_THROUGH_ZERO.ToString()));
            Completed(moleculeSettings.SetValue("Normalization method", normalizationMethod.ToString()));
            Completed(moleculeSettings.SetValue("Regression weighting", RegressionWeighting.NONE.ToString()));
            Completed(moleculeSettings.SetValue("Units", QUANT_UNITS));
            TakeScreenshot(moleculeSettings, 13);
            Completed(moleculeSettings.DismissWithAcceptButton());

            var quantification = App.Document.Settings.PeptideSettings.Quantification;
            Assert.AreEqual(RegressionFit.LINEAR_THROUGH_ZERO, quantification.RegressionFit);
            Assert.AreEqual(normalizationMethod, quantification.NormalizationMethod);
            Assert.AreEqual(RegressionWeighting.NONE, quantification.RegressionWeighting);
            // All MS levels, as the original chooses, which a new document has
            Assert.IsNull(quantification.MsLevel);
            Assert.AreEqual(QUANT_UNITS, quantification.Units);
        }

        // Shows the Document Grid, or brings it forward, with one of its reports
        private void ShowDocumentGrid(string reportName)
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem(REPORTS, reportName));
            WaitForCondition(() => DocumentGrid.FormId.EndsWith(@": " + reportName), message: @"Expecting the report " + reportName);
        }

        // p. 13: in the Replicates report, the NIST runs are standards of concentration 1 and the GW runs quality
        // controls; the others stay unknowns
        private void SetSampleTypes()
        {
            ShowDocumentGrid(Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates);
            int replicateColumn = ColumnIndex(DocumentGrid, ColumnCaptions.Replicate);
            int sampleTypeColumn = ColumnIndex(DocumentGrid, ColumnCaptions.SampleType);
            Assert.AreEqual(sampleTypeColumn + 1, ColumnIndex(DocumentGrid, ColumnCaptions.AnalyteConcentration));
            var replicateNames = Rows(DocumentGrid).Select(row => row[replicateColumn]).ToList();
            Assert.AreEqual(REPLICATE_COUNT, replicateNames.Count);
            for (int row = 0; row < replicateNames.Count; row++)
            {
                var sampleType = ExpectedSampleType(replicateNames[row]);
                if (Equals(sampleType, SampleType.UNKNOWN))
                    continue;
                Completed(DocumentGrid.SetCurrentCellAddress(null, sampleTypeColumn, row));
                Completed(DocumentGrid.SetGridText(null, Equals(sampleType, SampleType.STANDARD)
                    ? TabSeparate(sampleType.ToString(), 1.0.ToString(CultureInfo.CurrentCulture))
                    : sampleType.ToString()));
            }

            TakeScreenshot(DocumentGrid, 14, 420, 520);
            foreach (var chromatogramSet in Chromatograms(App.Document))
            {
                var sampleType = ExpectedSampleType(chromatogramSet.Name);
                Assert.AreEqual(sampleType, chromatogramSet.SampleType, chromatogramSet.Name);
                Assert.AreEqual(Equals(sampleType, SampleType.STANDARD) ? 1.0 : (double?)null,
                    chromatogramSet.AnalyteConcentration, chromatogramSet.Name);
            }
        }

        private static SampleType ExpectedSampleType(string replicateName)
        {
            if (replicateName.StartsWith("NIST"))
                return SampleType.STANDARD;
            if (replicateName.StartsWith("GW"))
                return SampleType.QC;
            return SampleType.UNKNOWN;
        }

        // p. 14: in the Molecule Quantification report, the concentration multiplier of each molecule, and the
        // second normalized to its surrogate standard, the heavy DHA
        private void SetMoleculeQuantification()
        {
            ShowDocumentGrid(Resources.PersistedViews_GetDefaults_Molecule_Quantification);
            int normalizationColumn = ColumnIndex(DocumentGrid, ColumnCaptions.NormalizationMethod);
            int multiplierColumn = ColumnIndex(DocumentGrid, ColumnCaptions.ConcentrationMultiplier);
            Assert.AreEqual(CONCENTRATION_MULTIPLIERS.Length, Rows(DocumentGrid).Length);
            var ratioToSurrogateHeavyDha = NormalizationMethod.ListMoleculeNormalizationMethods(App.Document)[INDEX_OF_HEAVY_DHA - 1];
            for (int row = 0; row < CONCENTRATION_MULTIPLIERS.Length; row++)
            {
                Completed(DocumentGrid.SetCurrentCellAddress(null, multiplierColumn, row));
                Completed(DocumentGrid.SetGridText(null, CONCENTRATION_MULTIPLIERS[row].ToString(CultureInfo.CurrentCulture)));
            }
            Completed(DocumentGrid.SetCurrentCellAddress(null, normalizationColumn, 1));
            Completed(DocumentGrid.SetGridText(null, ratioToSurrogateHeavyDha.ToString()));

            var molecules = App.Document.Molecules.ToList();
            for (int i = 0; i < molecules.Count; i++)
            {
                Assert.AreEqual(CONCENTRATION_MULTIPLIERS[i], molecules[i].ConcentrationMultiplier, molecules[i].ModifiedTarget.ToString());
                Assert.AreEqual(i == 1 ? ratioToSurrogateHeavyDha : null, molecules[i].NormalizationMethod, molecules[i].ModifiedTarget.ToString());
            }
            TakeScreenshot(DocumentGrid, 15, 749, 216);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        // p. 15: the calibration curve of the first molecule
        private void ShowCalibrationCurve()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            Completed(App.ClickMainMenuItem("View > Calibration Curve"));
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(CALIBRATION_FORM)),
                message: @"Expecting " + CALIBRATION_FORM);
            var graphData = CalibrationGraphData.Create(App.Document, App.SelectedPath, App.SelectedResultsIndex,
                Settings.Default.CalibrationCurveOptions);
            Assert.IsNull(graphData.Error, graphData.Error);
            TakeScreenshot(FindWindow(CALIBRATION_FORM), 16, 584, 432);
            TakeCoverScreenshot();
        }

        private static int ColumnIndex(IUiWindow window, string caption)
        {
            int column = Array.IndexOf(Header(window), caption);
            Assert.AreNotEqual(-1, column, caption);
            return column;
        }
    }
}

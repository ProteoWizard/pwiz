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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding.Entities;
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
    /// The Small Molecule Quantification tutorial, as TestTutorial's SmallMoleculesQuantificationTutorialTest
    /// walks it, through <see cref="ISkylineApp"/> alone, so it runs against every user interface: the pasted
    /// transition list with the meaning of each column chosen, the transition settings, the runs imported in
    /// two passes, the peaks of the double blanks integrated by hand, the quantification settings, the sample
    /// types and concentrations in the Document Grid, the calibration curve, the standards left out of it, and
    /// the Molecule Ratio Results report. The window layouts the WinForms test restores are left out. In
    /// Auto-Screenshot mode, its steps save their screenshots, numbered as the tutorial numbers them. The
    /// method is not named TestSmallMoleculesQuantificationTutorial because TestRunner requires test names to
    /// be unique.
    /// </summary>
    [TestClass]
    public class SmallMoleculesQuantificationTutorialTest : AbstractTutorialAppTest
    {
        private const string MAIN_WINDOW = "SkylineWindow";
        private const string CHROMATOGRAM_GRAPH = "GraphChromatogram";
        private const string RETENTION_TIMES_GRAPH = "GraphSummary:Retention Times";
        private const string CALIBRATION_FORM = "CalibrationForm";
        private const string REPORTS = "Reports";
        // The list of files in the data source dialog, a ListView in WinForms Skyline
        private const string LIST_BOX = "ListBox";
        private const string DATA_FILE_EXTENSION = ".mzML";
        private const string DOCUMENT_NAME = "SMQuant_v1.sky";
        private const string COLLISION_ENERGY = "Waters Xevo";
        private const string QUANT_UNITS = "uM";
        private const string CUSTOM_VIEW = "Replicates_custom_quant";
        private const string FIRST_REPLICATE_OF_TABLE = "Blank_01";
        private const string DOUBLE_BLANK_PREFIX = "DoubleBlank";
        private const int MIN_MZ = 50, MAX_MZ = 1500;
        private const double MZ_MATCH_TOLERANCE = 0.02;
        private const double EXPLICIT_RETENTION_TIME = 2.7;
        private const double PEAK_START = 2.65, PEAK_END = 2.75, PEAK_TOLERANCE = 0.05;
        // The replicates of the first import: the blanks, standards and quality controls, and the last unknowns
        private const int FIRST_PASS_REPLICATE_COUNT = 47;
        private const int IMPORT_WAIT_MILLIS = 10 * 60 * 1000;
        // The sizes of the WinForms screenshots
        private const int WINDOW_WIDTH = 943, WINDOW_HEIGHT = 647;
        private const int GRID_WIDTH = 584, GRID_HEIGHT = 849;
        private const int CALIBRATION_WIDTH = 582, CALIBRATION_HEIGHT = 400;

        // What the name of a run has when it is imported first: a blank, a standard, a quality control, or
        // one of the last unknowns
        private static readonly string[] FIRST_PASS_MATCHES =
        {
            "Blank", "Cal", "QC",
            "80_", "81_", "82_", "83_", "84_", "85_", "86_", "87_", "88_", "89_", "90_",
            "91_", "92_", "93_", "94_", "95_", "96_"
        };

        // The concentration of the standards and quality controls whose names start with each of these
        private static readonly KeyValuePair<string, double>[] CONCENTRATIONS =
        {
            new KeyValuePair<string, double>("Cal_1_", 10),
            new KeyValuePair<string, double>("Cal_2_", 20),
            new KeyValuePair<string, double>("Cal_3_", 100),
            new KeyValuePair<string, double>("Cal_4_", 200),
            new KeyValuePair<string, double>("Cal_5_", 400),
            new KeyValuePair<string, double>("Cal_6_", 600),
            new KeyValuePair<string, double>("Cal_7_", 800),
            new KeyValuePair<string, double>("QC_High_", 589),
            new KeyValuePair<string, double>("QC_Low_", 121),
            new KeyValuePair<string, double>("QC_Mid_", 346)
        };

        private static readonly string[] EXCLUDED_STANDARDS = { "Cal_5_01", "Cal_5_02" };

        [TestMethod]
        public void TestSmallMoleculesQuantificationTutorialPortable()
        {
            TutorialName = "SmallMoleculeQuantification";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/SmallMoleculeQuantification_mzML.zip" };
            RunSkylineAppTest();
        }

        private IUiWindow MainWindow
        {
            get { return App.OpenWindows.First(window => window.FormId.StartsWith(MAIN_WINDOW)); }
        }

        // The folder of the tutorial's runs, where the document is saved
        private string DataFolder
        {
            get
            {
                return Path.GetDirectoryName(Directory.GetFiles(TestFilesDirs[0].FullPath, "*" + DATA_FILE_EXTENSION, SearchOption.AllDirectories).First());
            }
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

            InsertTransitionList();
            ChangeTransitionSettings();
            App.SaveDocument(Path.Combine(DataFolder, DOCUMENT_NAME));
            ImportReplicates(true);
            VerifyFirstPassResults();
            ShowGraphs();
            AdjustPeakIntegration();
            ChangeQuantificationSettings();
            SetSampleTypes();
            ShowCalibrationCurve(17);
            AddQuantificationColumns();
            ExcludeStandards();
            ShowCalibrationCurve(19);
            ImportReplicates(false);
            ShowMoleculeRatioResults();
            ShowLogCalibrationCurve();
        }

        // Importing a Small Molecule Transition List into a Skyline Document, p. 2: the two transitions, pasted
        // without column headers, and what each of their columns means
        private void InsertTransitionList()
        {
            var document = App.Document;
            var insertDialog = Opened(App.ClickMainMenuItem("Edit > Insert > Transition List..."), "InsertTransitionListDlg");
            TakeScreenshot(insertDialog, 1);
            string transitionList = "DrugX,Drug,light,283.04,1,129.96,1,26,16,2.7\r\nDrugX,Drug,heavy,286.04,1,133.00,1,26,16,2.7\r\n";
            transitionList = transitionList.Replace(',', TextUtil.CsvSeparator)
                .Replace(".", CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator);
            var columnSelect = OpenedNext(insertDialog.SetValue(TransitionListText, transitionList), "ImportTransitionListColumnSelectDlg");
            Completed(columnSelect.SetValue("Molecules", true.ToString()));
            TakeScreenshot(columnSelect, 2);
            var columnTypes = new[]
            {
                Resources.ImportTransitionListColumnSelectDlg_ComboChanged_Molecule_List_Name,
                Resources.ImportTransitionListColumnSelectDlg_ComboChanged_Molecule_Name,
                Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Label_Type,
                Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Precursor_m_z,
                Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Precursor_Charge,
                Resources.ImportTransitionListColumnSelectDlg_PopulateComboBoxes_Product_m_z,
                Resources.PasteDlg_UpdateMoleculeType_Product_Charge,
                Resources.PasteDlg_UpdateMoleculeType_Cone_Voltage,
                Resources.PasteDlg_UpdateMoleculeType_Explicit_Collision_Energy,
                Resources.PasteDlg_UpdateMoleculeType_Explicit_Retention_Time
            };
            for (int i = 0; i < columnTypes.Length; i++)
            {
                Completed(columnSelect.SetValue(ColumnTypeList(i), columnTypes[i]));
            }
            TakeScreenshot(columnSelect, 3);
            Completed(columnSelect.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition list to be inserted");

            var docTargets = App.Document;
            AssertEx.IsDocumentState(docTargets, null, 1, 1, 2, 2);
            Assert.IsFalse(docTargets.MoleculeTransitions.Any(transition => transition.Transition.IsPrecursor()));
            Assert.AreEqual(SrmDocument.DOCUMENT_TYPE.small_molecules, docTargets.DocumentType);
            var molecule = docTargets.Molecules.First();
            Assert.IsNotNull(molecule.ExplicitRetentionTime);
            Assert.AreEqual(EXPLICIT_RETENTION_TIME, molecule.ExplicitRetentionTime.RetentionTime);
            CollectionAssert.AreEqual(new[] { IsotopeLabelType.light, IsotopeLabelType.heavy },
                molecule.TransitionGroups.Select(group => group.LabelType).ToArray());

            // p. 4: the precursors and transitions of the molecule, in the Targets view
            if (IsTakingScreenshots)
            {
                Completed(App.ClickMainMenuItem("Edit > Expand All > Precursors"));
                App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
                TakeScreenshot(MainWindow, 4, WINDOW_WIDTH, WINDOW_HEIGHT);
            }
        }

        // The drop-down list of a column of the transition list. The list has no column headers, so Avalonia
        // Skyline names each list by the header it gives the column, "Column 1" and on.
        private string ColumnTypeList(int column)
        {
            return UiName == UI_WINFORMS
                ? string.Format(CultureInfo.InvariantCulture, "LiteDropDownList[{0}]", column)
                : string.Format(CultureInfo.CurrentCulture, "Column {0}", column + 1);
        }

        // Transition Settings, p. 5: the collision energy of the instrument with the optimization values of the
        // transition list, the adducts of the molecules, and the range of m/z the instrument measures
        private void ChangeTransitionSettings()
        {
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Prediction"));
            Completed(transitionSettings.SetValue("Precursor mass", MassType.Monoisotopic.GetLocalizedString()));
            Completed(transitionSettings.SetValue("Product ion mass", MassType.Monoisotopic.GetLocalizedString()));
            Completed(transitionSettings.SetValue("Collision energy", COLLISION_ENERGY));
            Completed(transitionSettings.SetValue("Declustering potential", Resources.SettingsList_ELEMENT_NONE_None));
            Completed(transitionSettings.SetValue("Optimization library", Resources.SettingsList_ELEMENT_NONE_None));
            Completed(transitionSettings.SetValue("Compensation voltage", Resources.SettingsList_ELEMENT_NONE_None));
            Completed(transitionSettings.SetValue("Use optimization values when present", true.ToString()));
            Completed(transitionSettings.SetValue("Optimize by", OptimizedMethodType.Transition.GetLocalizedString()));
            TakeScreenshot(transitionSettings, 5);

            Completed(transitionSettings.ClickButton("Filter"));
            Completed(transitionSettings.SetValue("Precursor adducts", Adduct.M_PLUS_H.AdductFormula));
            Completed(transitionSettings.SetValue("Fragment adducts", Adduct.M_PLUS.AdductFormula));
            Completed(transitionSettings.SetValue("Auto-select all matching transitions", true.ToString()));
            TakeScreenshot(transitionSettings, 6);

            Completed(transitionSettings.ClickButton("Instrument"));
            Completed(transitionSettings.SetValue("Min m/z", MIN_MZ.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Max m/z", MAX_MZ.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Method match tolerance m/z", MZ_MATCH_TOLERANCE.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Min time", string.Empty));
            Completed(transitionSettings.SetValue("Max time", string.Empty));
            TakeScreenshot(transitionSettings, 7);
            Completed(transitionSettings.DismissWithAcceptButton());

            var settings = App.Document.Settings.TransitionSettings;
            Assert.AreEqual(MassType.Monoisotopic, settings.Prediction.PrecursorMassType);
            Assert.AreEqual(MassType.Monoisotopic, settings.Prediction.FragmentMassType);
            Assert.AreEqual(COLLISION_ENERGY, settings.Prediction.CollisionEnergy.Name);
            Assert.IsNull(settings.Prediction.DeclusteringPotential);
            Assert.AreEqual(OptimizedMethodType.Transition, settings.Prediction.OptimizedMethodType);
            CollectionAssert.AreEqual(new[] { Adduct.M_PLUS_H }, settings.Filter.SmallMoleculePrecursorAdducts.ToArray());
            CollectionAssert.AreEqual(new[] { Adduct.M_PLUS }, settings.Filter.SmallMoleculeFragmentAdducts.ToArray());
            CollectionAssert.AreEqual(new[] { IonType.custom }, settings.Filter.SmallMoleculeIonTypes.ToArray());
            Assert.IsTrue(settings.Filter.AutoSelect);
            Assert.AreEqual(MIN_MZ, settings.Instrument.MinMz);
            Assert.AreEqual(MAX_MZ, settings.Instrument.MaxMz);
            Assert.AreEqual(MZ_MATCH_TOLERANCE, settings.Instrument.MzMatchTolerance);
            Assert.IsNull(settings.Instrument.MinTime);
            Assert.IsNull(settings.Instrument.MaxTime);
        }

        // Importing Mass Spectrometer Runs, p. 8: the runs of the blanks, standards, quality controls and the
        // last unknowns in the first pass, and the rest of the runs in the second, each a replicate
        private void ImportReplicates(bool firstPass)
        {
            int countBefore = Chromatograms(App.Document).Count;
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            if (firstPass)
                TakeScreenshot(importResults, 8);
            // The files dialog starts in the folder of the document, where the tutorial keeps the runs
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            var runs = openDataSource.GetOptions(LIST_BOX)
                .Where(name => name.EndsWith(DATA_FILE_EXTENSION) && FIRST_PASS_MATCHES.Any(name.Contains) == firstPass).ToList();
            Assert.AreNotEqual(0, runs.Count);
            if (firstPass)
                Assert.AreEqual(FIRST_PASS_REPLICATE_COUNT, runs.Count);
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            if (firstPass)
                TakeScreenshot(openDataSource, 9);
            openDataSource.ClickButton("Open");
            int expectedCount = countBefore + runs.Count;
            WaitForCondition(() =>
            {
                KeepReplicateNames();
                return Chromatograms(App.Document).Count == expectedCount;
            }, message: @"Expecting a replicate for each run");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);

            var chromatograms = Chromatograms(App.Document);
            CollectionAssert.AreEqual(runs.Select(Path.GetFileNameWithoutExtension).ToList(),
                chromatograms.Skip(countBefore).Select(chromatogram => chromatogram.Name).ToList());
            Assert.IsTrue(chromatograms.All(chromatogram => chromatogram.IsLoaded));
        }

        // When the names of the runs start or end alike, Skyline offers to remove what they share from the names
        // of the replicates, which keep the names of the runs
        private void KeepReplicateNames()
        {
            var nameDlg = App.OpenWindows.FirstOrDefault(window => window.FormId.StartsWith("ImportResultsNameDlg"));
            if (nameDlg == null)
                return;
            Completed(nameDlg.SetValue("Do not remove", true.ToString()));
            nameDlg.DismissWithAcceptButton();
        }

        // The molecule has a peak for its heavy precursor in every replicate of the first pass, and one for
        // its light precursor in all but the blanks
        private void VerifyFirstPassResults()
        {
            var docResults = App.Document;
            // peptide count, transition groups, heavy transition groups, transitions, heavy transitions
            var expectedTransCount = new Dictionary<string, int[]>
            {
                {"Blank_01", new[] {1, 0, 1, 0, 1}},
                {"DoubleBlank1", new[] {1, 0, 1, 0, 1}},
                {"DoubleBlank2", new[] {1, 0, 1, 0, 1}},
                {"DoubleBlank3", new[] {1, 0, 1, 0, 1}}
            };
            string message = string.Empty;
            foreach (var chromatogramSet in Chromatograms(docResults))
            {
                if (!expectedTransCount.TryGetValue(chromatogramSet.Name, out var transitions))
                    transitions = new[] { 1, 1, 1, 1, 1 }; // Most have this value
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

        // p. 10: the chromatograms of the molecule, then the summary graphs side by side above them
        private void ShowGraphs()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            if (!IsTakingScreenshots)
                return;
            Completed(App.ClickMainMenuItem("View > Chromatogram"));
            TakeScreenshot(MainWindow, 10, WINDOW_WIDTH, WINDOW_HEIGHT);

            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Replicate Comparison")));
            var retentionTimes = App.OpenWindows.Single(window => window.FormId.StartsWith(RETENTION_TIMES_GRAPH));
            var chromatogram = App.OpenWindows.Single(window => window.FormId.StartsWith(CHROMATOGRAM_GRAPH + ":"));
            Completed(peakAreas.DockBeside(chromatogram.FormId, "Top"));
            Completed(retentionTimes.DockBeside(peakAreas.FormId, "Right"));
            TakeScreenshot(MainWindow, 11, WINDOW_WIDTH, WINDOW_HEIGHT);
        }

        // Checking Peak Integration, p. 11: the double blanks have no peak at the retention time of the
        // transition list, so each gets its peak between the same two times around it
        private void AdjustPeakIntegration()
        {
            var doubleBlanks = Chromatograms(App.Document).Select(chromatogram => chromatogram.Name)
                .Where(name => name.StartsWith(DOUBLE_BLANK_PREFIX)).ToList();
            Assert.AreEqual(3, doubleBlanks.Count);
            ShowChromatogram(doubleBlanks[0]);
            TakeScreenshot(MainWindow, 12, WINDOW_WIDTH, WINDOW_HEIGHT);
            // The first of them last, so that it is the replicate shown
            foreach (var replicateName in doubleBlanks.Skip(1).Concat(doubleBlanks.Take(1)))
            {
                ChangePeakBounds(replicateName);
            }
            TakeScreenshot(MainWindow, 13, WINDOW_WIDTH, WINDOW_HEIGHT);
        }

        // Shows the chromatograms of a replicate. WinForms Skyline shows a graph for each replicate once the
        // document has results, Avalonia one that follows the replicate chosen, which its View menu shows or
        // brings forward.
        private IUiWindow ShowChromatogram(string replicateName)
        {
            App.SelectedResultsIndex = ReplicateIndex(replicateName);
            if (UiName != UI_WINFORMS)
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
            string formId = CHROMATOGRAM_GRAPH + ":" + replicateName;
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId == formId), message: @"Expecting " + formId);
            return App.GetWindow(formId);
        }

        private int ReplicateIndex(string replicateName)
        {
            int index = Chromatograms(App.Document).ToList().FindIndex(chromatogram => chromatogram.Name == replicateName);
            Assert.AreNotEqual(-1, index, replicateName);
            return index;
        }

        // Adjusting Peak Integration, p. 12: the peak of both precursors of the molecule in a replicate,
        // integrated between two times
        private void ChangePeakBounds(string replicateName)
        {
            var document = App.Document;
            int replicateIndex = ReplicateIndex(replicateName);
            var chromatogram = ShowChromatogram(replicateName);
            if (UiName != UI_WINFORMS)
            {
                // A drag beneath the retention time axis, as the tutorial has the reader do it
                Completed(chromatogram.DragGraphXAxis(PEAK_START, PEAK_END));
            }
            else
            {
                var filePath = Chromatograms(document)[replicateIndex].MSDataFilePaths.First();
                var groupPaths = Enumerable.Range(0, document.MoleculeTransitionGroupCount)
                    .Select(i => document.GetPathTo((int)SrmDocument.Level.TransitionGroups, i)).ToList();
                App.ModifyDocument(@"Change peak",
                    doc => groupPaths.Aggregate(doc, (current, groupPath) => current.ChangePeak(groupPath, replicateName, filePath,
                        null, PEAK_START, PEAK_END, UserSet.TRUE, null, false)),
                    docPair => AuditLogEntry.CreateSimpleEntry(MessageType.changed_peak_bounds, docPair.OldDocumentType,
                        AuditLogEntry.GetNodeName(docPair.OldDoc, docPair.OldDoc.FindNode(groupPaths[0]))));
            }
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the peak of " + replicateName + @" to change");

            var chromInfo = App.Document.MoleculeTransitionGroups.First().Results[replicateIndex].First();
            Assert.IsNotNull(chromInfo.StartRetentionTime, replicateName);
            Assert.IsNotNull(chromInfo.EndRetentionTime, replicateName);
            Assert.AreEqual(PEAK_START, chromInfo.StartRetentionTime.Value, PEAK_TOLERANCE, replicateName);
            Assert.AreEqual(PEAK_END, chromInfo.EndRetentionTime.Value, PEAK_TOLERANCE, replicateName);
        }

        // Preparing for Quantitation, p. 13: a linear fit of the ratios to heavy, weighted by 1/(x*x), in uM
        private void ChangeQuantificationSettings()
        {
            NormalizationMethod normalizationMethod = new NormalizationMethod.RatioToLabel(IsotopeLabelType.heavy);
            var moleculeSettings = Opened(App.ClickMainMenuItem("Settings > Molecule Settings..."), "PeptideSettingsUI");
            Completed(moleculeSettings.ClickButton("Quantification"));
            Completed(moleculeSettings.SetValue("Regression fit", RegressionFit.LINEAR.ToString()));
            Completed(moleculeSettings.SetValue("Normalization method", normalizationMethod.ToString()));
            Completed(moleculeSettings.SetValue("Regression weighting", RegressionWeighting.ONE_OVER_X_SQUARED.ToString()));
            Completed(moleculeSettings.SetValue("Units", QUANT_UNITS));
            TakeScreenshot(moleculeSettings, 14);
            Completed(moleculeSettings.DismissWithAcceptButton());

            var quantification = App.Document.Settings.PeptideSettings.Quantification;
            Assert.AreEqual(RegressionFit.LINEAR, quantification.RegressionFit);
            Assert.AreEqual(normalizationMethod, quantification.NormalizationMethod);
            Assert.AreEqual(RegressionWeighting.ONE_OVER_X_SQUARED, quantification.RegressionWeighting);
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

        // Declaring Sample Types for Calibration Curve Display, p. 14: the replicates in the Document Grid,
        // sorted by name, with the sample type and concentration of each one from the first blank on pasted
        // as one block
        private void SetSampleTypes()
        {
            ShowDocumentGrid(Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates);
            TakeScreenshot(DocumentGrid, 15, GRID_WIDTH, 432);
            Completed(DocumentGrid.ClickMenuItem(ColumnCaptions.Replicate, "Sort Ascending"));
            int replicateColumn = ColumnIndex(DocumentGrid, ColumnCaptions.Replicate);
            int sampleTypeColumn = ColumnIndex(DocumentGrid, ColumnCaptions.SampleType);
            Assert.AreEqual(sampleTypeColumn + 1, ColumnIndex(DocumentGrid, ColumnCaptions.AnalyteConcentration));
            var replicateNames = Rows(DocumentGrid).Select(row => row[replicateColumn]).ToList();
            Assert.AreEqual(Chromatograms(App.Document).Count, replicateNames.Count);
            int firstRow = replicateNames.IndexOf(FIRST_REPLICATE_OF_TABLE);
            Assert.AreNotEqual(-1, firstRow, FIRST_REPLICATE_OF_TABLE);
            Completed(DocumentGrid.SetCurrentCellAddress(null, sampleTypeColumn, firstRow));
            Completed(DocumentGrid.SetGridText(null, TextUtil.LineSeparate(replicateNames.Skip(firstRow).Select(name =>
                TabSeparate(ExpectedSampleType(name).ToString(),
                    ExpectedConcentration(name)?.ToString(CultureInfo.CurrentCulture) ?? string.Empty)))));

            foreach (var chromatogramSet in Chromatograms(App.Document))
            {
                Assert.AreEqual(ExpectedSampleType(chromatogramSet.Name), chromatogramSet.SampleType, chromatogramSet.Name);
                Assert.AreEqual(ExpectedConcentration(chromatogramSet.Name), chromatogramSet.AnalyteConcentration, chromatogramSet.Name);
            }
            // A click on a cell with nothing to choose from, so that no list of sample types shows over the grid
            Completed(DocumentGrid.SetCurrentCellAddress(null, sampleTypeColumn + 1, firstRow));
            TakeScreenshot(DocumentGrid, 16, GRID_WIDTH, GRID_HEIGHT);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        // The sample type the tutorial gives a replicate. A pooled sample, named "SPQC", is an unknown.
        private static SampleType ExpectedSampleType(string replicateName)
        {
            if (replicateName.StartsWith(DOUBLE_BLANK_PREFIX))
                return SampleType.DOUBLE_BLANK;
            if (replicateName.StartsWith("Blank"))
                return SampleType.BLANK;
            if (replicateName.StartsWith("QC"))
                return SampleType.QC;
            if (replicateName.StartsWith("Cal"))
                return SampleType.STANDARD;
            return SampleType.UNKNOWN;
        }

        private static double? ExpectedConcentration(string replicateName)
        {
            foreach (var concentration in CONCENTRATIONS)
            {
                if (replicateName.StartsWith(concentration.Key))
                    return concentration.Value;
            }
            return null;
        }

        private IUiWindow CalibrationForm
        {
            get { return App.OpenWindows.First(window => window.FormId.StartsWith(CALIBRATION_FORM)); }
        }

        // Inspecting the Calibration Curve, p. 17: the calibration curve of the molecule, shown or brought
        // forward, with the first double blank as the replicate chosen
        private void ShowCalibrationCurve(int screenshot)
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            App.SelectedResultsIndex = ReplicateIndex(Chromatograms(App.Document)
                .First(chromatogram => chromatogram.Name.StartsWith(DOUBLE_BLANK_PREFIX)).Name);
            Completed(App.ClickMainMenuItem("View > Calibration Curve"));
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(CALIBRATION_FORM)),
                message: @"Expecting " + CALIBRATION_FORM);
            var graphData = CalibrationGraphData.Create(App.Document, App.SelectedPath, App.SelectedResultsIndex,
                Settings.Default.CalibrationCurveOptions);
            Assert.IsNull(graphData.Error, graphData.Error);
            TakeScreenshot(CalibrationForm, screenshot, CALIBRATION_WIDTH, CALIBRATION_HEIGHT);
        }

        // p. 17: a report of the user's own, the Replicates report with the accuracy of each replicate and
        // whether it is left out of the calibration, the first of the two columns found with Find Column
        private void AddQuantificationColumns()
        {
            ShowDocumentGrid(Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates);
            var viewEditor = Opened(DocumentGrid.ClickMenuItem(REPORTS, "Customize Report..."), "ViewEditor");
            // The Find Column window is not modal: WinForms reports the click complete, Avalonia the window it opened
            viewEditor.ClickButton("Find Column");
            var findColumn = FindWindow("FindColumnDlg");
            Completed(findColumn.SetValue("Find what", ColumnCaptions.Accuracy));
            Completed(findColumn.ClickButton("Find Next"));
            Completed(findColumn.DismissWithCancelButton());
            string accuracyPath = viewEditor.GetValue("TreeView");
            string quantificationAccuracy = TreePath(ColumnCaptions.Quantification, ColumnCaptions.Accuracy);
            Assert.IsTrue(accuracyPath.EndsWith(quantificationAccuracy), accuracyPath);
            Completed(viewEditor.CheckItem("TreeView", accuracyPath, true));
            // Exclude From Calibration is a column of the molecule's results, as Quantification is
            string excludePath = accuracyPath.Substring(0, accuracyPath.Length - quantificationAccuracy.Length) +
                                 ColumnCaptions.ExcludeFromCalibration;
            Completed(viewEditor.CheckItem("TreeView", excludePath, true));
            Completed(viewEditor.SetValue("Report Name", CUSTOM_VIEW));
            Completed(viewEditor.DismissWithAcceptButton());
            WaitForCondition(() => DocumentGrid.FormId.EndsWith(@": " + CUSTOM_VIEW), message: @"Expecting the report " + CUSTOM_VIEW);

            var header = Header(DocumentGrid);
            CollectionAssert.Contains(header, ColumnCaptions.Accuracy);
            CollectionAssert.Contains(header, ColumnCaptions.ExcludeFromCalibration);
            Assert.AreEqual(Chromatograms(App.Document).Count, Rows(DocumentGrid).Length);
            TakeScreenshot(DocumentGrid, 18, GRID_WIDTH, GRID_HEIGHT);
        }

        // p. 18: the two replicates of the standard whose accuracy is poorest, left out of the calibration
        // with the check box of each in the Document Grid
        private void ExcludeStandards()
        {
            int replicateColumn = ColumnIndex(DocumentGrid, ColumnCaptions.Replicate);
            int excludeColumn = ColumnIndex(DocumentGrid, ColumnCaptions.ExcludeFromCalibration);
            foreach (var replicateName in EXCLUDED_STANDARDS)
            {
                int replicateIndex = ReplicateIndex(replicateName);
                int row = Rows(DocumentGrid).Select(cells => cells[replicateColumn]).ToList().IndexOf(replicateName);
                Assert.AreNotEqual(-1, row, replicateName);
                Completed(DocumentGrid.SetCurrentCellAddress(null, excludeColumn, row));
                Completed(DocumentGrid.SetGridText(null, true.ToString()));
                WaitForCondition(() => App.Document.Molecules.First().IsExcludeFromCalibration(replicateIndex),
                    message: @"Expecting " + replicateName + @" to be excluded");
            }
            var molecule = App.Document.Molecules.First();
            var chromatograms = Chromatograms(App.Document);
            for (int i = 0; i < chromatograms.Count; i++)
            {
                Assert.AreEqual(EXCLUDED_STANDARDS.Contains(chromatograms[i].Name), molecule.IsExcludeFromCalibration(i), chromatograms[i].Name);
            }
        }

        // p. 19: the ratios and concentrations of every replicate, in the Molecule Ratio Results report,
        // sorted by replicate
        private void ShowMoleculeRatioResults()
        {
            ShowDocumentGrid(Resources.PersistedViews_GetDefaults_Molecule_Ratio_Results);
            Completed(DocumentGrid.ClickMenuItem(ColumnCaptions.Replicate, "Sort Ascending"));
            int replicateColumn = ColumnIndex(DocumentGrid, ColumnCaptions.Replicate);
            var replicateNames = Rows(DocumentGrid).Select(row => row[replicateColumn]).ToList();
            CollectionAssert.AreEquivalent(Chromatograms(App.Document).Select(chromatogram => chromatogram.Name).ToList(), replicateNames);
            TakeScreenshot(DocumentGrid, 20, 764, GRID_HEIGHT);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        // p. 20: the calibration curve with both axes logarithmic, which spreads the samples of low concentration
        private void ShowLogCalibrationCurve()
        {
            Completed(App.ClickMainMenuItem("View > Calibration Curve"));
            Completed(CalibrationForm.ClickMenuItem(null, "Log X Axis"));
            Completed(CalibrationForm.ClickMenuItem(null, "Log Y Axis"));
            WaitForCondition(() => Settings.Default.CalibrationCurveOptions.LogXAxis && Settings.Default.CalibrationCurveOptions.LogYAxis,
                message: @"Expecting logarithmic axes");
            TakeScreenshot(CalibrationForm, 21, CALIBRATION_WIDTH, CALIBRATION_HEIGHT);
            if (IsTakingScreenshots)
            {
                // The calibration curve beside the chromatograms, for the cover
                var chromatogram = App.OpenWindows.Single(window => window.FormId.StartsWith(CHROMATOGRAM_GRAPH + ":"));
                Completed(CalibrationForm.DockBeside(chromatogram.FormId, "Right"));
                TakeCoverScreenshot();
            }
        }

        private static int ColumnIndex(IUiWindow window, string caption)
        {
            int column = Array.IndexOf(Header(window), caption);
            Assert.AreNotEqual(-1, column, caption);
            return column;
        }
    }
}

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
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Ui;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineTestUtil;
using CalibrationCurveMetrics = pwiz.Skyline.Model.Databinding.Entities.CalibrationCurveMetrics;
using ColumnCaptions = pwiz.Skyline.Model.Databinding.Entities.ColumnCaptions;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The Audit Logging tutorial, as TestTutorial's AuditLogTutorialTest walks it, through
    /// <see cref="ISkylineApp"/> alone, so it runs against every user interface: the audit log as settings
    /// change, the lists of changes to undo and redo, the inserted peptide and the imported runs with the
    /// extra information their entries carry, the concentrations pasted into the Document Grid, a peak
    /// integrated by hand and the reason for it, the standards left out of the calibration curve, and the
    /// views of the audit log. Uploading the document to Panorama is left out. In Auto-Screenshot mode, the
    /// steps it shares with the tutorial save their screenshots, numbered as the tutorial numbers them. The
    /// method is not named TestAuditLogTutorial because TestRunner requires test names to be unique.
    /// </summary>
    [TestClass]
    public class AuditLogTutorialTest : AbstractTutorialAppTest
    {
        private const string HEAVY_K = "Label:13C(6)15N(2) (C-term K)";
        private const string PEPTIDE = "IEAIPQIDK";
        private const string PROTEIN = "GST-tag";
        private const string SAMPLE_REPLICATE = "FOXN1-GST";
        private const string STANDARD_PREFIX = "Standard_";
        private const string QUANT_UNITS = "fmol/ul";
        private const string DOCUMENT_NAME = "AuditLogTutorial.sky";
        private const string PEAK_REASON = "Changed peak integration as instructed by the tutorial";
        private const string EXCLUDE_REASON = "Excluded standard below LOD";
        private const string CUSTOM_VIEW = "Custom Columns";
        // The list of files in the data source dialog, a ListView in WinForms Skyline
        private const string LIST_BOX = "ListBox";
        private const string ISOTOPE_LIST = "Isotope modifications";
        private const string MAIN_WINDOW = "SkylineWindow";
        private const string TARGETS_FORM = "SequenceTreeForm";
        private const string AUDIT_LOG_FORM = "AuditLogForm";
        private const string EXTRA_INFO_FORM = "AuditLogExtraInfoForm";
        private const string CHROMATOGRAM_GRAPH = "GraphChromatogram";
        private const string CALIBRATION_FORM = "CalibrationForm";
        private const string REPORTS = "Reports";
        // The column of the audit log's messages, after the time, and the image of a message that shows its
        // extra information
        private const int MESSAGE_COLUMN = 1;
        private const int EXTRA_INFO_IMAGE = 0;
        private const int IMPORT_WAIT_MILLIS = 10 * 60 * 1000;
        private const int AUDIT_LOG_WIDTH = 782, AUDIT_LOG_HEIGHT = 354;
        private const int UNDO_LIST_WIDTH = 790, UNDO_LIST_HEIGHT = 131;
        // The version of Skyline the tutorial's screenshots show in the audit log
        // The user the tutorial's screenshots show in the audit log
        private const string TUTORIAL_USER = @"LAB\user";
        private const string SKYLINE_VERSION_TEXT = "25.1.0.237-519d29babc (64-Bit)";
        private const double PEAK_START = 20.65, PEAK_END = 21.15, PEAK_TOLERANCE = 0.05;
        private static readonly double[] CONCENTRATIONS = { 40, 12.5, 5, 2.5, 1, .5, .25, .1 };
        private static readonly int[] EXCLUDED_STANDARDS = { 5, 6, 7, 8 };

        [TestMethod]
        public void TestAuditLogTutorialPortable()
        {
            TutorialName = "AuditLog";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/AuditLogMzml.zip" };
            var versionProvider = AuditLogEntry.VersionProvider;
            AuditLogEntry.VersionProvider = new TutorialVersionProvider();
            string user = AuditLogEntry._user;
            AuditLogEntry._user = TUTORIAL_USER;
            // The audit log names the files imported without the folder the test put them in
            AuditLogEntry.ConvertPathsToFileNames = true;
            try
            {
                using (new TestTimeProvider())
                using (new AuditLogList.IgnoreTestChecksScope())
                {
                    RunSkylineAppTest();
                }
            }
            finally
            {
                AuditLogEntry.VersionProvider = versionProvider;
                AuditLogEntry._user = user;
                AuditLogEntry.ConvertPathsToFileNames = false;
            }
        }

        // The "Edit list..." button of the isotope modifications, the second of the two on the Modifications tab
        private string EditIsotopeList
        {
            get { return UiName == UI_WINFORMS ? "Button[1]" : "btnEditHeavyMods"; }
        }

        private IUiWindow MainWindow => App.OpenWindows.First(window => window.FormId.StartsWith(MAIN_WINDOW));

        private IUiWindow CalibrationForm => App.OpenWindows.First(window => window.FormId.StartsWith(CALIBRATION_FORM));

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
            var auditLog = ShowAuditLog();
            if (!App.Document.Settings.DataSettings.AuditLogging)
                Completed(auditLog.SetValue("Enable audit logging", true.ToString()));
            Assert.IsTrue(App.Document.Settings.DataSettings.AuditLogging);
            TakeScreenshot(auditLog, 1, AUDIT_LOG_WIDTH, AUDIT_LOG_HEIGHT);

            ChangeTransitionSettings();
            AddHeavyModification();
            TakeScreenshot(FindWindow(AUDIT_LOG_FORM), 2, AUDIT_LOG_WIDTH, AUDIT_LOG_HEIGHT);
            CloseAuditLog();
            UndoAndRedo();

            InsertPeptide();
            ShowAuditLog();
            TakeScreenshot(FindWindow(AUDIT_LOG_FORM), 7, AUDIT_LOG_WIDTH + 20, AUDIT_LOG_HEIGHT);
            ShowLastExtraInfo(8);
            App.SaveDocument(Path.Combine(DataFolder, DOCUMENT_NAME));

            ImportResults();
            TakeScreenshot(FindWindow(AUDIT_LOG_FORM), 9, AUDIT_LOG_WIDTH + 20, AUDIT_LOG_HEIGHT);
            ShowLastExtraInfo(10);

            ChangeQuantificationSettings();
            TakeScreenshot(FindWindow(AUDIT_LOG_FORM), 11, AUDIT_LOG_WIDTH + 20, AUDIT_LOG_HEIGHT);
            CloseAuditLog();

            SetConcentrations();
            ShowAuditLog();
            TakeScreenshot(FindWindow(AUDIT_LOG_FORM), 13, AUDIT_LOG_WIDTH + 20, AUDIT_LOG_HEIGHT);
            ShowLastExtraInfo(14);
            CloseAuditLog();

            ChangePeakBounds();
            ExplainPeakBounds();
            ExcludeStandards();
            ExplainExclusions();
            ShowUndoRedoView();
            TakeCover();
            CustomizeView();
            App.SaveDocument(App.DocumentFilePath);
        }

        // Shows the audit log, which has its title once it has bound its report
        private IUiWindow ShowAuditLog()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Audit Log"));
            WaitForCondition(() => !FindWindow(AUDIT_LOG_FORM).FormId.EndsWith(@":" + AUDIT_LOG_FORM),
                message: @"Expecting the audit log to show its report");
            return FindWindow(AUDIT_LOG_FORM);
        }

        private void CloseAuditLog()
        {
            Completed(FindWindow(AUDIT_LOG_FORM).DismissWithCancelButton());
        }

        // Configuring Settings for Inserting a New Peptide, p. 3: the Filter tab of the transition settings
        private void ChangeTransitionSettings()
        {
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Filter"));
            Completed(transitionSettings.SetValue("From", Resources.TransitionFilter_FragmentStartFinders_ion_3));
            Completed(transitionSettings.SetValue("To", Resources.TransitionFilter_FragmentEndFinders_last_ion_minus_1));
            Completed(transitionSettings.DismissWithAcceptButton());

            var filter = App.Document.Settings.TransitionSettings.Filter;
            Assert.AreEqual(Resources.TransitionFilter_FragmentStartFinders_ion_3, filter.FragmentRangeFirst.Label);
            Assert.AreEqual(Resources.TransitionFilter_FragmentEndFinders_last_ion_minus_1, filter.FragmentRangeLast.Label);
        }

        // p. 3: the heavy lysine modification, added to the isotope modifications and checked
        private void AddHeavyModification()
        {
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Modifications"));
            var editList = Opened(peptideSettings.ClickButton(EditIsotopeList), "EditListDlg");
            var editMod = Opened(editList.ClickButton("Add..."), "EditStaticModDlg");
            // The name is that of a Unimod modification, which fills in the rest
            Completed(editMod.SetValue("Name", HEAVY_K));
            Completed(editMod.DismissWithAcceptButton());
            Completed(editList.DismissWithAcceptButton());
            Completed(peptideSettings.CheckItem(ISOTOPE_LIST, HEAVY_K, true));
            Completed(peptideSettings.DismissWithAcceptButton());
            Assert.AreEqual(1, HeavyModificationCount);
        }

        private int HeavyModificationCount
        {
            get { return App.Document.Settings.PeptideSettings.Modifications.GetModifications(IsotopeLabelType.heavy).Count; }
        }

        // p. 4: the changes the Undo button lists, the newest first, one of them taken back and made again
        private void UndoAndRedo()
        {
            var undo = App.UndoDescriptions.ToList();
            Assert.IsTrue(undo.Count >= 2, string.Join(Environment.NewLine, undo));
            Assert.IsTrue(undo[0].Contains(HEAVY_K), undo[0]);
            TakeTopLeftMenuScreenshot(MainWindow, "Undo", undo[0], 3, UNDO_LIST_WIDTH, UNDO_LIST_HEIGHT);

            App.UndoRedo(-1);
            Assert.AreEqual(0, HeavyModificationCount);
            Assert.AreEqual(undo.Count - 1, App.UndoDescriptions.Count);
            var redo = App.RedoDescriptions.ToList();
            Assert.AreEqual(undo[0], redo[0]);
            TakeTopLeftMenuScreenshot(MainWindow, "Redo", redo[0], 4, UNDO_LIST_WIDTH, UNDO_LIST_HEIGHT);

            App.UndoRedo(1);
            Assert.AreEqual(1, HeavyModificationCount);
            CollectionAssert.AreEqual(undo, App.UndoDescriptions.ToList());
        }

        // Inserting a Peptide Sequence, p. 5: Edit > Insert > Peptides, with the peptide and the name of its protein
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

            // WinForms Skyline expands the precursors of the peptide from its Edit menu
            if (UiName != UI_WINFORMS)
                Completed(App.ClickMainMenuItem("View > Expand All"));
            TakeScreenshot(FindWindow(TARGETS_FORM), 6, 245, 281);
        }

        // The extra information of the newest entry of the audit log, which its message shows an image to open
        private void ShowLastExtraInfo(int screenshot)
        {
            var auditLog = FindWindow(AUDIT_LOG_FORM);
            Assert.AreNotEqual(0, Rows(auditLog).Length);
            var extraInfo = Opened(auditLog.ClickCellImage(null, MESSAGE_COLUMN, 0, EXTRA_INFO_IMAGE), EXTRA_INFO_FORM);
            TakeScreenshot(extraInfo, screenshot);
            Completed(extraInfo.DismissWithAcceptButton());
        }

        // Importing RAW Files into Skyline, p. 7: every run of the tutorial, each a replicate
        private void ImportResults()
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            var runs = openDataSource.GetOptions(LIST_BOX).Where(name => name.EndsWith(".mzML")).ToList();
            Assert.AreEqual(CONCENTRATIONS.Length + 1, runs.Count);
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(runs)));
            var result = openDataSource.ClickButton("Open");
            // Skyline offers to remove what the names of the runs share from the names of the replicates
            if (!result.Completed && result.FormId.StartsWith("ImportResultsNameDlg"))
            {
                var nameDlg = App.GetWindow(result.FormId);
                Completed(nameDlg.SetValue("Do not remove", true.ToString()));
                nameDlg.DismissWithAcceptButton();
            }
            WaitForCondition(() => App.Document.Settings.HasResults &&
                                   App.Document.Settings.MeasuredResults.Chromatograms.Count == runs.Count,
                message: @"Expecting a replicate for each run");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            CollectionAssert.AreEqual(runs.Select(Path.GetFileNameWithoutExtension).ToList(),
                chromatograms.Select(chromatogram => chromatogram.Name).ToList());
            Assert.AreEqual(SAMPLE_REPLICATE, chromatograms[0].Name);
            Assert.IsTrue(chromatograms.All(chromatogram => chromatogram.IsLoaded));
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
        }

        // Peptide Quantification Settings, p. 9: a linear fit of the ratios to heavy, in fmol/ul
        private void ChangeQuantificationSettings()
        {
            NormalizationMethod normalizationMethod = new NormalizationMethod.RatioToLabel(IsotopeLabelType.heavy);
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Quantification"));
            Completed(peptideSettings.SetValue("Regression fit", RegressionFit.LINEAR.ToString()));
            Completed(peptideSettings.SetValue("Normalization method", normalizationMethod.ToString()));
            Completed(peptideSettings.SetValue("Units", QUANT_UNITS));
            Completed(peptideSettings.DismissWithAcceptButton());

            var quantification = App.Document.Settings.PeptideSettings.Quantification;
            Assert.AreEqual(RegressionFit.LINEAR, quantification.RegressionFit);
            Assert.AreEqual(normalizationMethod, quantification.NormalizationMethod);
            Assert.AreEqual(QUANT_UNITS, quantification.Units);
        }

        // p. 10: the sample type and concentration of each standard, pasted as one block into the replicates
        // of the Document Grid, beneath the sample's row
        private void SetConcentrations()
        {
            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem(REPORTS, Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates));
            int sampleTypeColumn = ColumnIndex(DocumentGrid, ColumnCaptions.SampleType);
            Assert.AreEqual(sampleTypeColumn + 1, ColumnIndex(DocumentGrid, ColumnCaptions.AnalyteConcentration));
            Completed(DocumentGrid.SetCurrentCellAddress(null, sampleTypeColumn, 1));
            Completed(DocumentGrid.SetGridText(null, TextUtil.LineSeparate(CONCENTRATIONS.Select(concentration =>
                TabSeparate(QuantificationStrings.SampleType_STANDARD_Standard, concentration.ToString(CultureInfo.CurrentCulture))))));

            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            Assert.AreEqual(SampleType.UNKNOWN, chromatograms[0].SampleType);
            for (int i = 0; i < CONCENTRATIONS.Length; i++)
            {
                Assert.AreEqual(SampleType.STANDARD, chromatograms[i + 1].SampleType, chromatograms[i + 1].Name);
                Assert.AreEqual(CONCENTRATIONS[i], chromatograms[i + 1].AnalyteConcentration, chromatograms[i + 1].Name);
            }
            TakeScreenshot(DocumentGrid, 12, 370, 315);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        // Changing Peak Integration, p. 12: the heavy precursor's peak in the sample, integrated by hand
        private void ChangePeakBounds()
        {
            var document = App.Document;
            var groupPath = document.GetPathTo((int)SrmDocument.Level.TransitionGroups, 1);
            var chromatograms = document.Settings.MeasuredResults.Chromatograms[0];
            Assert.AreEqual(SAMPLE_REPLICATE, chromatograms.Name);
            App.SelectedResultsIndex = 0;
            App.SelectedPath = groupPath;
            if (UiName != UI_WINFORMS)
            {
                // WinForms Skyline shows a graph for each replicate once the document has results; Avalonia's
                // View > Chromatogram shows the graph of the replicate chosen, where the peak is dragged out as
                // the tutorial has the reader do it
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
                string chromatogramFormId = CHROMATOGRAM_GRAPH + ":" + SAMPLE_REPLICATE;
                WaitForCondition(() => App.OpenWindows.Any(window => window.FormId == chromatogramFormId),
                    message: @"Expecting " + chromatogramFormId);
                Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
                TakeScreenshot(MainWindow, 15, 936, 527);
                Completed(FindWindow(CHROMATOGRAM_GRAPH).DragGraphXAxis(PEAK_START, PEAK_END));
            }
            else
            {
                var filePath = chromatograms.MSDataFilePaths.First();
                App.ModifyDocument(@"Change peak",
                    doc => doc.ChangePeak(groupPath, SAMPLE_REPLICATE, filePath, null, PEAK_START, PEAK_END, UserSet.TRUE, null, false),
                    docPair => AuditLogEntry.CreateSimpleEntry(MessageType.changed_peak_bounds_of, docPair.OldDocumentType,
                        AuditLogEntry.GetNodeName(docPair.OldDoc, docPair.OldDoc.FindNode(groupPath))));
            }
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the peak to change");

            var chromInfo = App.Document.MoleculeTransitionGroups.ElementAt(1).Results[0].First();
            Assert.IsNotNull(chromInfo.StartRetentionTime);
            Assert.IsNotNull(chromInfo.EndRetentionTime);
            Assert.AreEqual(PEAK_START, chromInfo.StartRetentionTime.Value, PEAK_TOLERANCE);
            Assert.AreEqual(PEAK_END, chromInfo.EndRetentionTime.Value, PEAK_TOLERANCE);
        }

        // p. 13: the reason for the change of the peak, typed into the Reason column of its entry
        private void ExplainPeakBounds()
        {
            var auditLog = ShowAuditLog();
            TakeScreenshot(auditLog, 16, 836, 192);
            SetReason(0, PEAK_REASON);
            Assert.AreEqual(1, ReasonCount(PEAK_REASON));
            TakeScreenshot(FindWindow(AUDIT_LOG_FORM), 17, 991, 192);
        }

        // Types a reason into a row of the audit log, which changes the document's entry of that row
        private void SetReason(int row, string reason)
        {
            var auditLog = FindWindow(AUDIT_LOG_FORM);
            int count = ReasonCount(reason);
            Completed(auditLog.SetCurrentCellAddress(null, ColumnIndex(auditLog, ColumnCaptions.Reason), row));
            Completed(auditLog.SetGridText(null, reason));
            WaitForCondition(() => ReasonCount(reason) == count + 1, message: @"Expecting the reason " + reason);
        }

        private int ReasonCount(string reason)
        {
            return App.Document.AuditLog.AuditLogEntries.Enumerate().Count(entry => entry.Reason == reason);
        }

        // Viewing the Calibration Curve, p. 15: the curve of the peptide, then without the four standards of
        // the lowest concentrations
        private void ExcludeStandards()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            Completed(App.ClickMainMenuItem("View > Calibration Curve"));
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(CALIBRATION_FORM)),
                message: @"Expecting " + CALIBRATION_FORM);
            VerifyCalibrationCurve(5.4065E-1, -2.9539E-1, 0.999);
            Completed(CalibrationForm.ZoomGraphX(-1, 21));
            TakeScreenshot(CalibrationForm, 18, 584, 432);

            var chromatograms = App.Document.Settings.MeasuredResults.Chromatograms;
            foreach (int standard in EXCLUDED_STANDARDS)
            {
                string replicateName = STANDARD_PREFIX + standard;
                int replicateIndex = chromatograms.IndexOf(chromatogram => chromatogram.Name == replicateName);
                Assert.AreNotEqual(-1, replicateIndex, replicateName);
                App.SelectedResultsIndex = replicateIndex;
                if (UiName != UI_WINFORMS)
                {
                    // The menu of the graph leaves out the standard of the replicate chosen
                    Completed(CalibrationForm.ClickMenuItem(null, QuantificationStrings.CalibrationForm_MakeExcludeStandardMenuItem_Exclude_Standard));
                }
                else
                {
                    // WinForms Skyline offers the item for the point under the mouse
                    var exclusion = CalibrationExclusion.Create(App.Document, App.SelectedPath, replicateIndex);
                    Assert.IsNotNull(exclusion, replicateName);
                    App.ModifyDocument(exclusion.MenuItemText, exclusion.ChangeDocument, exclusion.CreateEntry);
                }
                WaitForCondition(() => App.Document.Molecules.First().IsExcludeFromCalibration(replicateIndex),
                    message: @"Expecting " + replicateName + @" to be excluded");
            }
            VerifyCalibrationCurve(5.52E-1, -6.3678E-1, 1);
            Completed(CalibrationForm.DismissWithCancelButton());
            TakeScreenshot(FindWindow(AUDIT_LOG_FORM), 19, 991, 192);
        }

        // The equation and fit the calibration curve shows in its corner
        private void VerifyCalibrationCurve(double slope, double intercept, double rSquared)
        {
            var graphData = CalibrationGraphData.Create(App.Document, App.SelectedPath, App.SelectedResultsIndex,
                Settings.Default.CalibrationCurveOptions);
            Assert.IsTrue(graphData.LabelLines.Count >= 2, string.Join(Environment.NewLine, graphData.LabelLines));
            Assert.AreEqual(CalibrationCurveMetrics.Format(slope, intercept), graphData.LabelLines[0]);
            Assert.AreEqual(CalibrationCurveMetrics.RSquaredDisplayText(rSquared), graphData.LabelLines[1]);
        }

        // p. 17: the same reason for each of the four exclusions, the newest entries of the log
        private void ExplainExclusions()
        {
            for (int row = 0; row < EXCLUDED_STANDARDS.Length; row++)
            {
                // A row is changed once it shows the entry it is meant for: the grid fills as the log changes
                string replicateName = STANDARD_PREFIX + EXCLUDED_STANDARDS[EXCLUDED_STANDARDS.Length - 1 - row];
                int entryRow = row;
                WaitForCondition(() =>
                {
                    var rows = Rows(FindWindow(AUDIT_LOG_FORM));
                    return rows.Length > entryRow && rows[entryRow][MESSAGE_COLUMN].Contains(replicateName);
                }, message: @"Expecting the entry of " + replicateName + @" in row " + entryRow);
                SetReason(row, EXCLUDE_REASON);
            }
            Assert.AreEqual(EXCLUDED_STANDARDS.Length, ReasonCount(EXCLUDE_REASON));
        }

        // Audit Log Views, p. 18: the view with a row for each change, as the Undo button lists them
        private void ShowUndoRedoView()
        {
            var auditLog = FindWindow(AUDIT_LOG_FORM);
            TakeMenuScreenshot(auditLog, REPORTS, AuditLogStrings.AuditLogForm_MakeAuditLogForm_All_Info, 20, 503, 215);
            Completed(auditLog.ClickMenuItem(REPORTS, AuditLogStrings.AuditLogForm_MakeAuditLogForm_Undo_Redo));
            WaitForView(AuditLogStrings.AuditLogForm_MakeAuditLogForm_Undo_Redo);
            auditLog = FindWindow(AUDIT_LOG_FORM);
            var rows = Rows(auditLog);
            Assert.AreEqual(App.Document.AuditLog.AuditLogEntries.Count, rows.Length);
            Assert.IsTrue(rows[0][MESSAGE_COLUMN].Contains(STANDARD_PREFIX + EXCLUDED_STANDARDS.Last()), rows[0][MESSAGE_COLUMN]);
            TakeScreenshot(auditLog, 21, 926, 326);
        }

        // The tutorial's cover: the chromatograms of the sample, the calibration curve beside them, and the
        // audit log beneath
        private void TakeCover()
        {
            if (!IsTakingScreenshots)
                return;
            App.SelectedResultsIndex = 0;
            Completed(App.ClickMainMenuItem("View > Calibration Curve"));
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(CALIBRATION_FORM)),
                message: @"Expecting " + CALIBRATION_FORM);
            string chromatogramFormId = FindWindow(CHROMATOGRAM_GRAPH).FormId;
            Completed(CalibrationForm.DockBeside(chromatogramFormId, "Right"));
            Completed(FindWindow(AUDIT_LOG_FORM).DockBeside(chromatogramFormId, "Bottom"));
            TakeCoverScreenshot();
            Completed(CalibrationForm.DismissWithCancelButton());
        }

        // p. 19: a view of the user's own, with the version of Skyline and the user of each change
        private void CustomizeView()
        {
            var viewEditor = Opened(FindWindow(AUDIT_LOG_FORM).ClickMenuItem(REPORTS, "Customize Report..."), "ViewEditor");
            Completed(viewEditor.SetValue("Report Name", CUSTOM_VIEW));
            Completed(viewEditor.CheckItem("TreeView", ColumnCaptions.SkylineVersion, true));
            Completed(viewEditor.CheckItem("TreeView", ColumnCaptions.User, true));
            TakeScreenshot(viewEditor, 22);
            Completed(viewEditor.DismissWithAcceptButton());
            WaitForView(CUSTOM_VIEW);
            var auditLog = FindWindow(AUDIT_LOG_FORM);
            var header = Header(auditLog);
            CollectionAssert.Contains(header, ColumnCaptions.SkylineVersion);
            CollectionAssert.Contains(header, ColumnCaptions.User);
            TakeScreenshot(auditLog, 23, 1140, 336);
        }

        // The audit log is titled with the view it shows
        private void WaitForView(string viewName)
        {
            WaitForCondition(() => FindWindow(AUDIT_LOG_FORM).FormId.EndsWith(@": " + viewName),
                message: @"Expecting the audit log to show " + viewName);
        }

        private static int ColumnIndex(IUiWindow window, string caption)
        {
            int column = Array.IndexOf(Header(window), caption);
            Assert.AreNotEqual(-1, column, caption);
            return column;
        }

        private class TutorialVersionProvider : AuditLogEntry.IVersionProvider
        {
            public string Version
            {
                get { return SKYLINE_VERSION_TEXT; }
            }
        }
    }
}

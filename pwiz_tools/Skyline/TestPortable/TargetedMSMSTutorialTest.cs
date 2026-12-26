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

using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Databinding.Entities;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkylineTool;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The PRM (Targeted MS/MS) tutorial, as TestTutorial's TargetedMSMSTutorialTest walks it, through <see cref="ISkylineApp"/>
    /// alone, with the mzML files: the full-scan settings for PRM on an ion trap, the precursor ion picked for every
    /// precursor, the report of the precursors, the Import Peptide Search wizard building the document library from
    /// the Percolator results filtered for the document's peptides and importing the two runs it finds, and the
    /// chromatograms, library spectra and peak areas of the results; then the high resolution document, whose first
    /// import fails for want of full-scan settings, and its dilution series. The Thermo method export, which the
    /// original expects to fail, is left out.
    /// The method is not named TestTargetedMSMSTutorial because TestRunner requires test names to be unique.
    /// </summary>
    [TestClass]
    public class TargetedMSMSTutorialTest : AbstractTutorialAppTest
    {
        private const string TARGETS_FORM = "SequenceTreeForm";
        private const string WIZARD = "ImportPeptideSearchDlg";
        private const string NEXT = "Next >";
        private const string FINISH = "Finish";
        private const string LOW_RES_PREFIX = "klc_20100329v_Protea_Peptide_Curve_";
        private const string LOW_RES_SUFFIX = "_uL_tech1";
        private static readonly string[] LOW_RES_REPLICATES = { "20fmol", "80fmol" };
        private const string LIST_BOX = "ListBox";
        private const string SPECTRUM = "Spectrum";
        private const string PEPTIDE_SEARCHED = "LVNELTEFAK";
        private const string FIVE_RUN_DOCUMENT = "BSA_Protea_label_free_20100323_meth3_long_all.sky";
        private static readonly string[] HIGH_RES_REPLICATES =
            { "1-BSA-50amol", "2-BSA-100amol", "3-BSA-1fmol", "4-BSA-10fmol", "5-BSA-100fmol", "6-BSA-500fmol" };
        // The high resolution runs are centroided at this many parts per million
        private const int PPM = 20;
        private const int ISOTOPE_PEAKS = 3;
        // The dot-products the original reads from its peak area graphs, to this precision
        private const double DOT_PRODUCT_TOLERANCE = 0.05;
        private const int GRAPH_WIDTH = 582, GRAPH_HEIGHT = 400;
        private const int HIGH_RES_WIDTH = 1350, HIGH_RES_HEIGHT = 923;
        private const int LIBRARY_WAIT_MILLIS = 5 * 60 * 1000;
        private const int IMPORT_WAIT_MILLIS = 15 * 60 * 1000;

        [TestMethod]
        public void TestTargetedMSMSTutorialPortable()
        {
            TutorialName = "PRM";
            TestFilesZipPaths = new[]
            {
                @"http://skyline.ms/tutorials/TargetedMSMSMzml_2.zip",
                @"TestTutorial\TargetedMSMS_2_Extras.zip"
            };
            RunSkylineAppTest();
        }

        private string GetTestPath(string relativePath) =>
            Path.Combine(TestFilesDirs[0].FullPath, @"TargetedMSMSMzml", relativePath);

        private string TargetsFormId => App.OpenWindows.First(window => window.FormId.StartsWith(TARGETS_FORM)).FormId;

        // The radio button and minutes of "Use only scans within ... minutes of MS/MS IDs": in WinForms Skyline the
        // radio buttons have no text and both boxes of minutes follow "Use only scans within", so there they are
        // named by their place in tab order, the first of the three radio buttons and the first of the two boxes
        private string TimeAroundMs2Ids => UiName == UI_WINFORMS ? "RadioButton[0]" : "Use only scans near MS/MS IDs, within";
        private string TimeAroundMs2IdsMinutes => UiName == UI_WINFORMS ? "TextBox[3]" : "minutes of MS/MS IDs";

        protected override void DoTest()
        {
            App.OpenDocument(GetTestPath(@"Low Res\BSA_Protea_label_free_meth3.sky"));
            WaitForDocumentLoaded();
            AssertEx.IsDocumentState(App.Document, null, 3, 9, 10, 78);
            TakeScreenshot(App.MainWindow, 1, 806, 547);
            ChangeFullScanSettings();
            PickPrecursorIons();
            PreviewPrecursorReport();
            ImportLowResPeptideSearch();
            VerifyLowResResults();
            ReviewLowResResults();
            App.SaveDocument(App.DocumentFilePath);

            App.OpenDocument(GetTestPath(@"TOF\BSA_Agilent.sky"));
            WaitForDocumentLoaded();
            AssertEx.IsDocumentState(App.Document, null, 1, 5, 5, 30);
            ImportWithoutFullScanSettings();
            ChangeHighResFullScanSettings();
            ImportHighResRuns();
            ReviewHighResResults();
            App.SaveDocument(App.DocumentFilePath);
        }

        private IUiWindow LibraryMatch => App.OpenWindows.Single(window => window.FormId.Contains("Library Match"));

        // Configure Document for Thermo raw files, p. 4-6: MS1 and MS/MS filtering on an ion trap for PRM, around the
        // MS/MS IDs, and the library's ions matched within the extraction window
        private void ChangeFullScanSettings()
        {
            var document = App.Document;
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Full-Scan"));
            TakeScreenshot(transitionSettings, 2);
            Completed(transitionSettings.SetValue("Isotope peaks included", FullScanPrecursorIsotopes.Count.GetLocalizedString()));
            Completed(transitionSettings.SetValue("Precursor mass analyzer", TransitionFullScan.QIT));
            Completed(transitionSettings.SetValue("Acquisition method", FullScanAcquisitionMethod.PRM.Label));
            TakeScreenshot(transitionSettings, 3);
            Completed(transitionSettings.SetValue(TimeAroundMs2Ids, true.ToString()));
            Completed(transitionSettings.SetValue(TimeAroundMs2IdsMinutes, 2.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.ClickButton("Library"));
            Completed(transitionSettings.SetValue("Ion match tolerance", 0.7.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(transitionSettings, 4);
            Completed(transitionSettings.ClickButton("Filter"));
            TakeScreenshot(transitionSettings, 5);
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition settings to change");

            // The original checks on the Filter tab that "p" was added to the ion types; these are those ion types
            var settings = App.Document.Settings.TransitionSettings;
            Assert.AreEqual(FullScanPrecursorIsotopes.Count, settings.FullScan.PrecursorIsotopes);
            Assert.AreEqual(FullScanMassAnalyzerType.qit, settings.FullScan.PrecursorMassAnalyzer);
            Assert.AreEqual(FullScanAcquisitionMethod.PRM, settings.FullScan.AcquisitionMethod);
            Assert.AreEqual(RetentionTimeFilterType.ms2_ids, settings.FullScan.RetentionTimeFilterType);
            Assert.AreEqual(2, settings.FullScan.RetentionTimeFilterLength);
            Assert.AreEqual(0.7, settings.Libraries.IonMatchMzTolerance.Value);
            Assert.IsTrue(ArrayUtil.ContainsAll(new[] { IonType.y, IonType.b, IonType.precursor }, settings.Filter.PeptideIonTypes));
            Assert.IsTrue(ArrayUtil.ContainsAll(new[] { IonType.custom, IonType.precursor }, settings.Filter.SmallMoleculeIonTypes));
        }

        // p. 7: on each precursor's pick list, its precursor ion, the first choice, checked
        private void PickPrecursorIons()
        {
            var groupPaths = (from nodeMoleculeGroup in App.Document.MoleculeGroups
                from nodeMolecule in nodeMoleculeGroup.Molecules
                from nodeGroup in nodeMolecule.TransitionGroups
                select new IdentityPath(nodeMoleculeGroup.Id, nodeMolecule.Id, nodeGroup.Id)).ToList();
            Assert.AreEqual(10, groupPaths.Count);
            foreach (var groupPath in groupPaths)
            {
                App.SelectedPath = groupPath;
                var pickList = Shown(() => App.GetWindow(TargetsFormId).ClickMenuItem("Targets", "Pick Children"), "PopupPickList");
                string first = pickList.GetOptions(string.Empty).First();
                Assert.IsTrue(first.Contains(IonType.precursor.GetLocalizedString()), first);
                Completed(pickList.CheckItem(string.Empty, first, true));
                if (Equals(groupPath, groupPaths[0]))
                    TakeScreenshot(pickList, 6);
                var document = App.Document;
                Completed(pickList.ClickButton("OK"));
                WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the precursor ion to be picked");
            }
            WaitForDocumentLoaded();
            foreach (var nodeGroup in App.Document.MoleculeTransitionGroups)
                Assert.AreEqual(IonType.precursor, nodeGroup.Transitions.First().Transition.IonType);
        }

        // p. 12-14: a report of each precursor's m/z, for setting up the method by hand
        private void PreviewPrecursorReport()
        {
            var exportReport = Opened(App.ClickMainMenuItem("File > Export > Report..."), "ExportLiveReportDlg");
            var manageReports = Opened(exportReport.ClickButton("Edit list..."), "ManageViewsForm");
            var viewEditor = Opened(manageReports.ClickButton("Add..."), "ViewEditor");
            foreach (var column in new[]
                     {
                         new[] { ColumnCaptions.Proteins, ColumnCaptions.ProteinName },
                         new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.ModifiedSequence },
                         new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.PrecursorCharge },
                         new[] { ColumnCaptions.Proteins, ColumnCaptions.Peptides, ColumnCaptions.Precursors, ColumnCaptions.PrecursorMz },
                     })
            {
                Completed(viewEditor.CheckItem("TreeView", TreePath(column), true));
            }
            TakeScreenshot(viewEditor, 9, 624, 449);
            var preview = Opened(viewEditor.ClickButton("Preview..."), "DocumentGridForm");
            Completed(preview.ClickMenuItem(ColumnCaptions.PrecursorMz, "Sort Ascending"));
            int mzColumn = Array.IndexOf(Header(preview), ColumnCaptions.PrecursorMz);
            var precursorMzs = Rows(preview).Select(row => double.Parse(row[mzColumn], CultureInfo.CurrentCulture)).ToArray();
            CollectionAssert.AreEqual(App.Document.MoleculeTransitionGroups.Select(nodeGroup => nodeGroup.PrecursorMz.Value)
                .OrderBy(mz => mz).Select(mz => Math.Round(mz, 3)).ToArray(), precursorMzs.Select(mz => Math.Round(mz, 3)).ToArray());
            TakeScreenshot(preview, 10, 446, 323);
            Completed(preview.DismissWithCancelButton());
            Completed(viewEditor.DismissWithCancelButton());
            Completed(manageReports.DismissWithCancelButton());
            Completed(exportReport.DismissWithCancelButton());
        }

        // Import Full-Scan Data, p. 15-19: the library built from the two runs' Percolator results, filtered for the
        // document's peptides; the runs found beside the document, named without what their names share; the
        // pages of settings already made passed, but for the product ions' m/z range set back
        private void ImportLowResPeptideSearch()
        {
            var wizard = Opened(App.ClickMainMenuItem("File > Import > Peptide Search..."), WIZARD);
            Completed(wizard.SetValue("PRM", true.ToString()));
            TakeScreenshot(wizard, 11);
            foreach (var replicate in LOW_RES_REPLICATES)
            {
                var openDialog = Opened(wizard.ClickButton("Add Files..."), "Dialog");
                Completed(openDialog.SetValue("File name", GetTestPath(@"Low Res\search\" + LOW_RES_PREFIX + replicate +
                                                                       LOW_RES_SUFFIX + BiblioSpecLiteBuilder.EXT_PERCOLATOR)));
                Completed(openDialog.DismissWithAcceptButton());
            }
            Completed(wizard.SetValue("Filter for document peptides", true.ToString()));
            // Next is enabled once each file's score type has been read
            WaitForCondition(() => IsEnabled(wizard, NEXT), LIBRARY_WAIT_MILLIS, @"Expecting the score types to be read");
            TakeScreenshot(wizard, 12);
            wizard.ClickButton(NEXT);
            // As the original: the library builds, and a message about it shows
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(@"MessageDlg:")), LIBRARY_WAIT_MILLIS,
                @"Expecting the library build message");
            Completed(FindWindow("MessageDlg").DismissWithAcceptButton());
            string docLibPath = BiblioSpecLiteSpec.GetLibraryFileName(App.DocumentFilePath);
            Assert.IsTrue(File.Exists(docLibPath) && File.Exists(BiblioSpecLiteSpec.GetRedundantName(docLibPath)));
            Assert.IsTrue(App.Document.Settings.PeptideSettings.Libraries.HasDocumentLibrary);

            // Extract Chromatograms: both runs found, and their common prefix and suffix offered for removal
            WaitForCondition(() => IsOnPage(wizard, "Extract Chromatograms", "Results files found"), message: @"Expecting the chromatograms page");
            TakeScreenshot(wizard, 13);
            var nameDlg = Shown(() => wizard.ClickButton(NEXT), "ImportResultsNameDlg");
            Assert.AreEqual(LOW_RES_PREFIX, nameDlg.GetValue("Common prefix"));
            Assert.AreEqual(LOW_RES_SUFFIX, nameDlg.GetValue("Common suffix"));
            TakeScreenshot(nameDlg, 14);
            Completed(nameDlg.DismissWithAcceptButton());

            // Add Modifications: none to add
            WaitForCondition(() => IsOnPage(wizard, "Add Modifications", "Select / deselect all"), message: @"Expecting the modifications page");
            Completed(wizard.ClickButton(NEXT));

            // Configure Transition Settings: the product ions' m/z range the wizard changed set back
            WaitForCondition(() => IsOnPage(wizard, "Configure Transition Settings", "Max m/z"), message: @"Expecting the transition settings page");
            Completed(wizard.SetValue("Min m/z", 50.ToString(CultureInfo.CurrentCulture)));
            Completed(wizard.SetValue("Max m/z", 1500.ToString(CultureInfo.CurrentCulture)));
            Completed(wizard.ClickButton(NEXT));

            // Configure Full-Scan Settings, the last page, since the FASTA page is skipped for a filtered library
            WaitForCondition(() => IsOnPage(wizard, "Configure Full-Scan Settings", "Acquisition method"), message: @"Expecting the full-scan settings page");
            var document = App.Document;
            // The progress window holds still at the progress the WinForms test shows
            if (IsTakingScreenshots)
            {
                App.FreezeImportProgress(new ImportProgressFreeze(32, "00:00:01", 2.14e7f,
                    new Dictionary<string, int> { { "20fmol_uL_tech1", 34 }, { "80fmol_uL_tech1", 31 } }));
            }
            wizard.ClickButton(FINISH);
            WaitForCondition(() => !ReferenceEquals(document, App.Document) && App.Document.Settings.HasResults,
                message: @"Expecting the import to start");
            WaitForCondition(() => App.OpenWindows.All(window => !window.FormId.StartsWith(WIZARD + ":")),
                message: @"Expecting the wizard to close");
            if (IsTakingScreenshots)
            {
                try
                {
                    WaitForCondition(() => App.IsImportProgressFrozen, IMPORT_WAIT_MILLIS, @"Expecting the import progress to hold still");
                    TakeScreenshot(FindWindow("AllChromatogramsGraph"), 15);
                }
                finally
                {
                    App.ReleaseImportProgress();
                }
            }
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
        }

        // Inspecting the data, p. 20-23: in each replicate, every peptide and precursor with a peak and the
        // transitions with peaks the original counts; each precursor's library dot-product at least 0.9; and the
        // ranks of the peaks among the transitions of their level, as the original reads them in the Document Grid
        private void VerifyLowResResults()
        {
            var document = App.Document;
            var chromatograms = document.Settings.MeasuredResults.Chromatograms;
            CollectionAssert.AreEqual(LOW_RES_REPLICATES, chromatograms.Select(chromatogram => chromatogram.Name).ToArray());
            AssertResult.IsDocumentResultsState(document, LOW_RES_REPLICATES[0], 9, 10, 0, 88, 0);
            AssertResult.IsDocumentResultsState(document, LOW_RES_REPLICATES[1], 9, 10, 0, 86, 0);

            foreach (var nodeGroup in document.MoleculeTransitionGroups)
            {
                double dotp = nodeGroup.Results[0][0].LibraryDotProduct ?? 0;
                Assert.IsTrue(Math.Round(dotp, 2) >= 0.9, string.Format(@"Library dot-product {0} found below 0.9", dotp));
            }

            // As ValidatePeakRanks(1, 176, true): one row for each transition in each replicate
            const int precursorCount = 1;
            int rows = 0;
            foreach (var nodeTran in document.MoleculeTransitions)
            {
                for (int i = 0; i < chromatograms.Count; i++)
                {
                    rows++;
                    // As the grid's PeakRank and PeakRankByLevel: none for an empty peak
                    var chromInfo = nodeTran.Results[i].First();
                    int? peakRank = chromInfo.IsEmpty ? (int?)null : chromInfo.Rank;
                    int? peakRankByLevel = chromInfo.IsEmpty ? (int?)null : chromInfo.RankByLevel;
                    if (nodeTran.Transition.IonType == IonType.precursor)
                    {
                        if (peakRank < 3)
                            Assert.AreEqual(peakRank, peakRankByLevel);
                        else
                            Assert.IsTrue(peakRankByLevel <= peakRank);
                    }
                    else if (!peakRankByLevel.HasValue)
                        Assert.IsNull(peakRank);
                    else if (peakRankByLevel > 2)
                        Assert.AreEqual(peakRank - precursorCount, peakRankByLevel);
                    else
                    {
                        Assert.IsTrue(peakRankByLevel >= peakRank - precursorCount,
                            string.Format(@"Expected {0} >= {1}", peakRankByLevel, peakRank - precursorCount));
                    }
                }
            }
            Assert.AreEqual(176, rows);
        }

        // Reviewing the Data, p. 20-27: the chromatograms and library spectra of one peptide, and the peak areas of the
        // others
        private void ReviewLowResResults()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            AssertPeptideSelected(PEPTIDE_SEARCHED);
            VerifyBestPeakTime(0, 46.8);
            VerifyBestPeakTime(1, 46.8);
            VerifyDotProducts(false, 0.99, 0.98);
            // The windows are arranged as the tutorial says to only for the Avalonia tutorial
            if (UiName != UI_WINFORMS)
                ShowLibrarySpectra();

            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(App.ClickMainMenuItem("View > Transitions > Products"));
            Completed(peakAreas.ClickMenuItem(null, "Show Dot Product > Labels"));
            WaitForCurveCount(peakAreas, 6);
            TakeScreenshot(peakAreas, 19, GRAPH_WIDTH, GRAPH_HEIGHT);
            if (IsTakingScreenshots)
            {
                // The whole calibration curve, from a document of its own
                App.SaveDocument(App.DocumentFilePath);
                App.OpenDocument(TestFilesDirs[1].GetTestPath(FIVE_RUN_DOCUMENT));
                WaitForDocumentLoaded();
                App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
                AssertPeptideSelected(PEPTIDE_SEARCHED);
                peakAreas = ShowPeakAreaReplicateComparison();
                Completed(peakAreas.ClickMenuItem(null, "Order > Acquired Time"));
                TakeScreenshot(peakAreas, 20, GRAPH_WIDTH, GRAPH_HEIGHT);
                Completed(peakAreas.ClickMenuItem(null, "Order > Document"));
                App.OpenDocument(GetTestPath(@"Low Res\BSA_Protea_label_free_meth3.sky"));
                WaitForDocumentLoaded();
                peakAreas = ShowPeakAreaReplicateComparison();
            }

            Completed(App.ClickMainMenuItem("View > Transitions > All"));
            FindTarget("DRVYIHPF");
            AssertPeptideSelected("DRVYIHPF");
            WaitForCurveCount(peakAreas, 8);
            TakeScreenshot(peakAreas, 21, 520, 599);
            if (IsTakingScreenshots)
            {
                var chromatogram = ShowReplicateChromatogram(LOW_RES_REPLICATES[0]);
                Completed(peakAreas.DockBeside(chromatogram.FormId, "Right"));
                Completed(App.ClickMainMenuItem("View > Arrange Graphs > Tiled"));
                TakeCoverScreenshot();
            }
            Completed(App.ClickMainMenuItem("View > Transitions > Split Graph"));
            TakeScreenshot(new[] { LOW_RES_REPLICATES[1], LOW_RES_REPLICATES[0] }, ShowReplicateChromatogram, 22, 759, 631);
            Completed(App.ClickMainMenuItem("View > Transitions > Split Graph"));

            Completed(App.ClickMainMenuItem("View > Transitions > Products"));
            Completed(peakAreas.ClickMenuItem(null, "Normalized To > " + NormalizeOption.TOTAL.Caption));
            Completed(peakAreas.ClickMenuItem(null, "Show Dot Product > None"));
            var phosphorylated = App.Document.Molecules.Last(nodePep => nodePep.Peptide.Sequence == "IKNLQSLDPSH");
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, App.Document.Molecules.ToList().IndexOf(phosphorylated));
            WaitForCurveCount(peakAreas, 9);
            TakeScreenshot(peakAreas, 23, 520, 599);
            FindTarget("HLVDEPQNLIK");
            AssertPeptideSelected("HLVDEPQNLIK");
            WaitForCurveCount(peakAreas, 7);
            TakeScreenshot(peakAreas, 24, 520, 599);
            Completed(peakAreas.ClickMenuItem(null, "Normalized To > " + NormalizeOption.NONE.Caption));
        }

        // p. 20-21: the chromatograms with the time of each spectrum that identified the peptide, and the spectra themselves,
        // the best and one far from the peak, which is mostly noise
        private void ShowLibrarySpectra()
        {
            var chromatogram = ShowReplicateChromatogram(LOW_RES_REPLICATES[0]);
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > None"));
            Completed(App.ClickMainMenuItem("View > Library Match"));
            Completed(LibraryMatch.DockBeside(chromatogram.FormId, "Right"));
            Completed(App.ClickMainMenuItem("View > Arrange Graphs > Tiled"));
            Completed(App.ClickMainMenuItem("Edit > Collapse All > Precursors"));
            TakeScreenshot(App.MainWindow, 16, 1036, 562);
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            TakeScreenshot(LOW_RES_REPLICATES, ShowReplicateChromatogram, 17, 520, 445);

            // The best spectrum of the library, then those of each replicate
            var spectra = LibraryMatch.GetOptions(SPECTRUM);
            Assert.AreEqual(Path.GetFileNameWithoutExtension(App.DocumentFilePath), spectra[0]);
            Assert.AreEqual(spectra[0], LibraryMatch.GetValue(SPECTRUM));
            string bestTitle = LibraryMatch.GetGraphPanes().Single().Title;
            var bestIntensities = LibraryMatch.GetGraphPanes().Single().Curves.SelectMany(curve => curve.Y).ToArray();
            string noisySpectrum = spectra.Last(spectrum => spectrum.StartsWith(LOW_RES_REPLICATES[0]));
            Completed(LibraryMatch.SetValue(SPECTRUM, noisySpectrum));
            var noisyPane = LibraryMatch.GetGraphPanes().Single();
            Assert.AreEqual(bestTitle, noisyPane.Title);
            CollectionAssert.AreNotEqual(bestIntensities, noisyPane.Curves.SelectMany(curve => curve.Y).ToArray());
            TakeScreenshot(LibraryMatch, 18, 511, 445);
            Completed(LibraryMatch.SetValue(SPECTRUM, spectra[0]));

            Completed(LibraryMatch.DismissWithCancelButton());
            Completed(App.GetWindow(chromatogram.FormId).ClickMenuItem(null, "Peptide ID Times > None"));
        }

        private void WaitForCurveCount(IUiWindow graph, int count)
        {
            string[] GetLabels() => graph.GetGraphPanes().SelectMany(pane => pane.Curves).Select(curve => curve.Label).ToArray();
            WaitForCondition(() => GetLabels().Length == count, message: string.Format(@"Expecting {0} curves instead of {1}", count, string.Join(@" | ", GetLabels())));
        }

        // The selected peptide's precursor, the only one it has
        private TransitionGroupDocNode SelectedPrecursor =>
            ((PeptideDocNode)App.Document.FindNode(App.SelectedPath)).TransitionGroups.Single();

        private void VerifyBestPeakTime(int replicateIndex, double time)
        {
            var bestPeak = SelectedPrecursor.Transitions.Select(nodeTran => nodeTran.Results[replicateIndex].First()).First(chromInfo => chromInfo.Rank == 1);
            Assert.AreEqual(time, bestPeak.RetentionTime, 0.05);
        }

        private void VerifyDotProducts(bool isotope, params double[] expected)
        {
            var actual = SelectedPrecursor.Results.Select(chromInfos => chromInfos.First())
                .Select(chromInfo => (isotope ? chromInfo.IsotopeDotProduct : chromInfo.LibraryDotProduct) ?? 0).ToArray();
            Assert.AreEqual(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++)
                Assert.AreEqual(expected[i], actual[i], DOT_PRODUCT_TOLERANCE, @"Dot-product {0}", i);
        }

        // Configuring a Skyline Document for High-Resolution PRM, p. 28: a document set up for SRM cannot import the runs,
        // and says what to change
        private void ImportWithoutFullScanSettings()
        {
            var document = App.Document;
            string replicate = HIGH_RES_REPLICATES.Last();
            if (IsTakingScreenshots)
            {
                App.FreezeImportProgress(new ImportProgressFreeze(0, "00:00:01", null, null)
                {
                    ErrorTime = new DateTime(2026, 1, 1, 12, 35, 0),
                    ErrorFolder = GetTestPath(@"TOF")
                });
            }
            StartImport(replicate);
            const string importWindowType = "AllChromatogramsGraph";
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(importWindowType + ":")),
                message: @"Expecting the import window");
            var importWindow = FindWindow(importWindowType);
            WaitForCondition(() => HasControl(importWindow, "Close"), IMPORT_WAIT_MILLIS, @"Expecting the import to end");
            TakeScreenshot(importWindow, 25);
            if (IsTakingScreenshots)
                App.ReleaseImportProgress();
            Completed(importWindow.DismissWithButton("Close"));
            Assert.AreEqual(0, App.Document.MoleculeTransitions.Count(nodeTran => nodeTran.HasResults && nodeTran.Results.Any(result => !result.IsEmpty)));
            App.UndoRedo(-1);
            Assert.IsFalse(App.Document.Settings.HasResults);
            Assert.AreEqual(document.MoleculeTransitionCount, App.Document.MoleculeTransitionCount);
        }

        private void StartImport(params string[] replicates)
        {
            var importResults = Opened(App.ClickMainMenuItem("File > Import > Results..."), "ImportResultsDlg");
            Completed(importResults.SetValue("Add single-injection replicates in files", true.ToString()));
            var openDataSource = Opened(importResults.ClickButton("OK"), "OpenDataSourceDialog");
            Completed(openDataSource.SetValue("Source name", GetTestPath(@"TOF")));
            Completed(openDataSource.ClickButton("Open"));
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(replicates.Select(name => name + @".mzML"))));
            openDataSource.ClickButton("Open");
        }

        // p. 29-31: MS1 and MS/MS filtering of centroided spectra, which adds three isotope peaks to each precursor
        private void ChangeHighResFullScanSettings()
        {
            var document = App.Document;
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Full-Scan"));
            // The product analyzer first: while MS1 filtering is off, its mass accuracy is the one field of that name
            // a user can type in, and once MS1 filtering is on, the precursor's comes first
            Completed(transitionSettings.SetValue("Acquisition method", FullScanAcquisitionMethod.PRM.Label));
            Completed(transitionSettings.SetValue("Product mass analyzer", TransitionFullScan.CENTROIDED));
            Completed(transitionSettings.SetValue("Mass Accuracy", PPM.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Isotope peaks included", FullScanPrecursorIsotopes.Count.GetLocalizedString()));
            Completed(transitionSettings.SetValue("Precursor mass analyzer", TransitionFullScan.CENTROIDED));
            Completed(transitionSettings.SetValue("Mass Accuracy", PPM.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.SetValue("Peaks", ISOTOPE_PEAKS.ToString(CultureInfo.CurrentCulture)));
            TakeScreenshot(transitionSettings, 26);
            Completed(transitionSettings.SetValue("Include all matching scans", true.ToString()));
            Completed(transitionSettings.DismissWithAcceptButton());
            WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the transition settings to change");

            var settings = App.Document.Settings.TransitionSettings;
            Assert.AreEqual(FullScanPrecursorIsotopes.Count, settings.FullScan.PrecursorIsotopes);
            Assert.AreEqual(FullScanMassAnalyzerType.centroided, settings.FullScan.PrecursorMassAnalyzer);
            Assert.AreEqual(PPM, settings.FullScan.PrecursorRes);
            Assert.AreEqual(FullScanAcquisitionMethod.PRM, settings.FullScan.AcquisitionMethod);
            Assert.AreEqual(FullScanMassAnalyzerType.centroided, settings.FullScan.ProductMassAnalyzer);
            Assert.AreEqual(PPM, settings.FullScan.ProductRes);
            Assert.AreEqual(RetentionTimeFilterType.none, settings.FullScan.RetentionTimeFilterType);
            Assert.IsTrue(ArrayUtil.ContainsAll(new[] { IonType.y, IonType.b, IonType.precursor }, settings.Filter.PeptideIonTypes));
            AssertEx.IsDocumentState(App.Document, null, 1, 5, 5, 30 + 5 * ISOTOPE_PEAKS);
            foreach (var nodeGroup in App.Document.MoleculeTransitionGroups)
            {
                CollectionAssert.AreEqual(Enumerable.Range(0, nodeGroup.TransitionCount).Select(i => i < ISOTOPE_PEAKS).ToArray(),
                    nodeGroup.Transitions.Select(nodeTran => nodeTran.Transition.IonType == IonType.precursor).ToArray());
            }
            Completed(App.ClickMainMenuItem("Edit > Expand All > Precursors"));
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            TakeTopLeftScreenshot(App.GetWindow(TargetsFormId), 27, 291, 264);
        }

        // Importing and Inspecting High-Resolution Full-Scan Data, p. 32
        private void ImportHighResRuns()
        {
            StartImport(HIGH_RES_REPLICATES);
            WaitForCondition(() => App.Document.Settings.HasResults && App.Document.Settings.MeasuredResults.Chromatograms.Count == HIGH_RES_REPLICATES.Length,
                IMPORT_WAIT_MILLIS, @"Expecting the results of the 6 runs");
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            CollectionAssert.AreEqual(HIGH_RES_REPLICATES,
                App.Document.Settings.MeasuredResults.Chromatograms.Select(chromatograms => chromatograms.Name).ToArray());
        }

        // p. 33-37: the peaks and peak areas of the dilution series, from the product ions and from the precursor's isotopes
        private void ReviewHighResResults()
        {
            App.SelectedPath = App.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
            AssertPeptideSelected(PEPTIDE_SEARCHED);
            var peakTimes = new[] { 13.6, 13.6, 13.6, 13.6, 13.5, 13.3 };
            for (int i = 0; i < peakTimes.Length; i++)
                VerifyBestPeakTime(i, peakTimes[i]);
            VerifyDotProducts(false, 0.87, 0.67, 0.91, 0.90, 0.90, 0.90);
            VerifyDotProducts(true, 0.99, 0.52, 0.98, 1.00, 1.00, 1.00);

            string highest = HIGH_RES_REPLICATES.Last();
            Completed(App.ClickMainMenuItem("Edit > Collapse All > Precursors"));
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > None"));
            Completed(App.ClickMainMenuItem("View > Transitions > Products"));
            if (IsTakingScreenshots)
            {
                ShowReplicateChromatogram(highest);
                Completed(App.ClickMainMenuItem("View > Arrange Graphs > Tiled"));
                TakeScreenshot(App.MainWindow, 28, HIGH_RES_WIDTH, HIGH_RES_HEIGHT);
                TakeTopLeftScreenshot(App.GetWindow(TargetsFormId), 29, 269, 264);
            }
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            TakeScreenshot(HIGH_RES_REPLICATES, ShowReplicateChromatogram, 30, 1075, 821, 2);

            var peakAreas = ShowPeakAreaReplicateComparison();
            Completed(peakAreas.ClickMenuItem(null, "Log Scale"));
            Completed(peakAreas.ClickMenuItem(null, "Show Dot Product > Labels"));
            WaitForCurveCount(peakAreas, 6);
            TakeScreenshot(peakAreas, 31, GRAPH_WIDTH, GRAPH_HEIGHT);
            // The runs were acquired in the order of their names
            var areasInDocumentOrder = PeakAreasInOrder(peakAreas);
            Completed(peakAreas.ClickMenuItem(null, "Order > Acquired Time"));
            CollectionAssert.AreEqual(areasInDocumentOrder, PeakAreasInOrder(peakAreas));
            Completed(peakAreas.ClickMenuItem(null, "Order > Document"));

            Completed(App.ClickMainMenuItem("View > Transitions > All"));
            WaitForCurveCount(peakAreas, 6 + ISOTOPE_PEAKS);
            if (IsTakingScreenshots)
                TakeScreenshot(ShowReplicateChromatogram(highest), 32, 668, 410);

            Completed(App.ClickMainMenuItem("View > Transitions > Precursors"));
            WaitForCurveCount(peakAreas, ISOTOPE_PEAKS);
            if (IsTakingScreenshots)
            {
                Completed(ShowPeakAreaReplicateComparison().DismissWithCancelButton());
                ShowReplicateChromatogram(highest);
                TakeScreenshot(App.MainWindow, 33, HIGH_RES_WIDTH, HIGH_RES_HEIGHT);
                TakeScreenshot(ShowPeakAreaReplicateComparison(), 34, GRAPH_WIDTH, GRAPH_HEIGHT);
            }
        }

        // The areas of each curve, in the order the graph shows the replicates
        private static string[] PeakAreasInOrder(IUiWindow peakAreas) =>
            peakAreas.GetGraphPanes().SelectMany(pane => pane.Curves).Select(curve => string.Join(@" ", curve.Y)).ToArray();
    }
}

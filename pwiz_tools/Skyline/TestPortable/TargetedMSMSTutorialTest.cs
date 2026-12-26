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
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// The PRM (Targeted MS/MS) tutorial, as TestTutorial's TargetedMSMSTutorialTest walks its low resolution part,
    /// through <see cref="ISkylineApp"/> alone, with the mzML files: the full-scan settings for PRM on an ion
    /// trap, the precursor ion picked for every precursor, the Import Peptide Search wizard building the document
    /// library from the Percolator results filtered for the document's peptides and importing the two runs it
    /// finds, then the results checked as the original checks them where they follow from the document. The
    /// Thermo method export (which the original expects to fail), the report preview and the graphs are left out.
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
        private const int LIBRARY_WAIT_MILLIS = 5 * 60 * 1000;
        private const int IMPORT_WAIT_MILLIS = 15 * 60 * 1000;

        [TestMethod]
        public void TestTargetedMSMSTutorialPortable()
        {
            TutorialName = "PRM";
            TestFilesZipPaths = new[] { @"http://skyline.ms/tutorials/TargetedMSMSMzml_2.zip" };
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
            ChangeFullScanSettings();
            PickPrecursorIons();
            ImportLowResPeptideSearch();
            VerifyLowResResults();
        }

        // Configure Document for Thermo raw files, p. 4-6: MS1 and MS/MS filtering on an ion trap for PRM, around the
        // MS/MS IDs, and the library's ions matched within the extraction window
        private void ChangeFullScanSettings()
        {
            var document = App.Document;
            var transitionSettings = Opened(App.ClickMainMenuItem("Settings > Transition Settings..."), "TransitionSettingsUI");
            Completed(transitionSettings.ClickButton("Full-Scan"));
            Completed(transitionSettings.SetValue("Isotope peaks included", FullScanPrecursorIsotopes.Count.GetLocalizedString()));
            Completed(transitionSettings.SetValue("Precursor mass analyzer", TransitionFullScan.QIT));
            Completed(transitionSettings.SetValue("Acquisition method", FullScanAcquisitionMethod.PRM.Label));
            Completed(transitionSettings.SetValue(TimeAroundMs2Ids, true.ToString()));
            Completed(transitionSettings.SetValue(TimeAroundMs2IdsMinutes, 2.ToString(CultureInfo.CurrentCulture)));
            Completed(transitionSettings.ClickButton("Library"));
            Completed(transitionSettings.SetValue("Ion match tolerance", 0.7.ToString(CultureInfo.CurrentCulture)));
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
                var document = App.Document;
                Completed(pickList.ClickButton("OK"));
                WaitForCondition(() => !ReferenceEquals(document, App.Document), message: @"Expecting the precursor ion to be picked");
            }
            WaitForDocumentLoaded();
            foreach (var nodeGroup in App.Document.MoleculeTransitionGroups)
                Assert.AreEqual(IonType.precursor, nodeGroup.Transitions.First().Transition.IonType);
        }

        // Import Full-Scan Data, p. 15-19: the library built from the two runs' Percolator results, filtered for the
        // document's peptides; the runs found beside the document, named without what their names share; the
        // pages of settings already made passed, but for the product ions' m/z range set back
        private void ImportLowResPeptideSearch()
        {
            var wizard = Opened(App.ClickMainMenuItem("File > Import > Peptide Search..."), WIZARD);
            Completed(wizard.SetValue("PRM", true.ToString()));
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
            var nameDlg = Shown(() => wizard.ClickButton(NEXT), "ImportResultsNameDlg");
            Assert.AreEqual(LOW_RES_PREFIX, nameDlg.GetValue("Common prefix"));
            Assert.AreEqual(LOW_RES_SUFFIX, nameDlg.GetValue("Common suffix"));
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
            wizard.ClickButton(FINISH);
            WaitForCondition(() => !ReferenceEquals(document, App.Document) && App.Document.Settings.HasResults,
                message: @"Expecting the import to start");
            WaitForCondition(() => App.OpenWindows.All(window => !window.FormId.StartsWith(WIZARD + ":")),
                message: @"Expecting the wizard to close");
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

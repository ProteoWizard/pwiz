/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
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
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.FileUI;
using pwiz.Skyline.FileUI.PeptideSearch;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.SettingsUI;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Osprey in Run Peptide Search, end to end on Osprey's Stellar subset: three sDIA mzML files and
    /// a synthetic protein FASTA whose records are the subset library's tryptic peptides, so Osprey
    /// predicts a small library from the FASTA with Carafe and searches it in a minute or two. The
    /// library Osprey writes becomes the document library, and the run imports the runs. A second
    /// run on the same document then searches the library the first run predicted, in place of
    /// predicting one, replacing the document library with the user's consent.
    /// </summary>
    [TestClass]
    public class OspreySearchTest : AbstractFunctionalTestEx
    {
        /// <summary>
        /// Names a local Osprey.exe to test against, for a developer's loop; without it the test
        /// looks for an Osprey build beside the Skyline source and then downloads the pinned package.
        /// </summary>
        public const string ENV_OSPREY_EXE = OspreyTestUtil.ENV_OSPREY_EXE;

        /// <summary>
        /// Osprey names the library it predicts from the FASTA after the output, in the working
        /// folder: &lt;output stem&gt;.predicted.blib.
        /// </summary>
        private const string PREDICTED_LIBRARY_SUFFIX = @".predicted";

        private const string WIZARD_LOG_FIRST_RUN = @"OspreySearchControlLog.txt";
        private const string WIZARD_LOG_SECOND_RUN = @"OspreySearchControlLog-rerun.txt";

        /// <summary>How long <see cref="RunSearch"/> waits for Osprey on the subset; a perf test on full runs passes its own.</summary>
        public const int SEARCH_TIMEOUT_MILLIS = 15 * 60 * 1000;

        [TestMethod,
         NoParallelTesting(TestExclusionReason.RESOURCE_INTENSIVE)]
        public void TestOspreySearch()
        {
            TestFilesZip = @"TestFunctional\OspreySearchTest.zip";
            RunFunctionalTest();
        }

        /// <summary>The settings the test gives in the Additional Settings grid: a flag of every search, and a prediction's collision energy.</summary>
        private const string ADDITIONAL_FLAG = @"verbose";
        private const string ADDITIONAL_NCE = @"nce";
        private const string ADDITIONAL_NCE_VALUE = @"30";

        /// <summary>The wizard preset the test saves in the first run and applies in the second.</summary>
        private const string PRESET_NAME = @"Night preset";
        private const double PRESET_CHANGED_RUN_FDR = 0.05;

        protected override void DoTest()
        {
            string ospreyExe = OspreyTestUtil.EnsureOsprey(TestContext);
            // The additional settings start at Osprey's defaults, whatever an earlier wizard on this machine left
            Settings.Default.OspreyAdditionalSettings = null;
            OspreyProperties.ClearCache();
            bool savedWarnOnPresetChange = Settings.Default.WarnOnPresetChange;
            try
            {
                Settings.Default.WarnOnPresetChange = false; // Presets change on later pages here
                RunOspreySearches(ospreyExe);
            }
            finally
            {
                Settings.Default.WarnOnPresetChange = savedWarnOnPresetChange;
                var preset = Settings.Default.SearchSettingsPresets.FirstOrDefault(p => p.Name == PRESET_NAME);
                if (preset != null)
                    Settings.Default.SearchSettingsPresets = Settings.Default.SearchSettingsPresets.ChangeRemove(preset);
            }
        }

        private void RunOspreySearches(string ospreyExe)
        {
            VerifyLatestBuildOnTeamCity();
            PrepareDocument(TestFilesDir.GetTestPath("OspreySearchTest.sky"));

            string fastaFilepath = TestFilesDir.GetTestPath("stellar-subset-proteins.fasta");
            string[] diaFilePaths = Directory.GetFiles(TestFilesDir.FullPath, "*.mzML").OrderBy(p => p).ToArray();
            AssertEx.AreEqual(3, diaFilePaths.Length);
            string docBlibPath = BiblioSpecLiteSpec.GetLibraryFileName(SkylineWindow.DocumentFilePath);
            string workDir = OspreyHelpers.GetWorkDirectory(SkylineWindow.DocumentFilePath);

            var dlg = OpenWizardOnSearchSettingsPage(diaFilePaths, fastaFilepath);
            VerifyInstallGate(dlg);
            OspreyTestUtil.RegisterOsprey(ospreyExe);

            // The first run: the library is predicted from the FASTA, with entrapment peptides
            SetAdditionalSettings(dlg, true);
            SaveAndReapplyPreset(dlg);
            AdvanceToDiaWorkflowPage(dlg);
            RunUI(() => AssertEx.IsTrue(dlg.ConverterSettingsControl.PredictLibrary));
            VerifyEntrapmentChoice(dlg);
            var engine = RunSearch(dlg, docBlibPath, workDir, TestFilesDir.GetTestPath(WIZARD_LOG_FIRST_RUN));
            VerifyCommandLine(engine.RunConfig, fastaFilepath, diaFilePaths, null);
            var additionalSettings = dlg.SearchSettingsControl.OspreySettingsControl.AdditionalSettings;
            FinishImport(dlg, diaFilePaths, docBlibPath);
            VerifyAuditLogSettings(additionalSettings, true);

            // The second run, on the document the first one made: Osprey searches the library
            // it predicted in the first run, and the run replaces the document library.
            string predictedLibraryPath = Path.Combine(workDir,
                Path.GetFileNameWithoutExtension(SkylineWindow.DocumentFilePath) + PREDICTED_LIBRARY_SUFFIX + BiblioSpecLiteSpec.EXT);
            AssertEx.FileExists(predictedLibraryPath, @"the first run did not leave its predicted library in the working folder");
            var libraryBefore = GetDocumentLibrary();

            var rerunDlg = OpenWizardOnSearchSettingsPage(diaFilePaths, fastaFilepath);
            VerifyPresetPersisted(rerunDlg);
            AdvanceToDiaWorkflowPage(rerunDlg);
            RunUI(() =>
            {
                rerunDlg.ConverterSettingsControl.PredictLibrary = false;
                // The document library is replaced by the run, so it is refused as the library to search
                rerunDlg.ConverterSettingsControl.ExistingLibraryPath = docBlibPath;
            });
            var refusal = ShowDialog<MessageDlg>(() => rerunDlg.ClickNextButton());
            AssertEx.AreEqual(string.Format(
                PeptideSearchResources.RunPeptideSearchDlg_ValidateExistingLibraryPath_The_library__0__cannot_be_searched__the_run_replaces_it_with_the_library_Osprey_writes_,
                docBlibPath), refusal.Message);
            OkDialog(refusal, refusal.OkDialog);
            // So is the library Osprey writes, which a search deletes before it starts
            RunUI(() => rerunDlg.ConverterSettingsControl.ExistingLibraryPath = engine.OutputPath);
            refusal = ShowDialog<MessageDlg>(() => rerunDlg.ClickNextButton());
            AssertEx.AreEqual(string.Format(
                PeptideSearchResources.RunPeptideSearchDlg_ValidateExistingLibraryPath_The_library__0__cannot_be_searched__the_run_replaces_it_with_the_library_Osprey_writes_,
                engine.OutputPath), refusal.Message);
            OkDialog(refusal, refusal.OkDialog);
            RunUI(() =>
            {
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.converter_settings_page, rerunDlg.CurrentPage);
                rerunDlg.ConverterSettingsControl.ExistingLibraryPath = predictedLibraryPath;
                // Back on the search settings page, the Additional Settings grid shows the settings of a
                // search of an existing library
                AssertEx.IsTrue(rerunDlg.ClickBackButton());
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.dda_search_settings_page, rerunDlg.CurrentPage);
            });
            SetAdditionalSettings(rerunDlg, false);
            engine = RunSearch(rerunDlg, docBlibPath, workDir, TestFilesDir.GetTestPath(WIZARD_LOG_SECOND_RUN));
            VerifyCommandLine(engine.RunConfig, fastaFilepath, diaFilePaths, predictedLibraryPath);
            additionalSettings = rerunDlg.SearchSettingsControl.OspreySettingsControl.AdditionalSettings;
            FinishImport(rerunDlg, diaFilePaths, docBlibPath);
            VerifyAuditLogSettings(additionalSettings, false);

            // The document reads the library Osprey wrote, not the one it loaded before the run
            AssertEx.IsFalse(ReferenceEquals(libraryBefore, GetDocumentLibrary()),
                @"the document still holds the library object loaded before the overwrite");

            // A preset for another engine chosen on the Library Model page leaves it nothing to ask, and
            // Next goes on to the pages after it for that engine
            var presetDlg = OpenWizardOnSearchSettingsPage(diaFilePaths, fastaFilepath);
            AdvanceToDiaWorkflowPage(presetDlg);
            RunUI(() =>
            {
                AssertEx.IsTrue(presetDlg.ClickNextButton());
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.library_model_page, presetDlg.CurrentPage);
                presetDlg.SelectedPresetName = DiannHelpers.PRESET_ORBITRAP;
                AssertEx.AreEqual(SearchEngine.DIANN, presetDlg.SearchSettingsControl.SelectedSearchEngine);
                AssertEx.IsTrue(presetDlg.ClickNextButton());
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.protein_import_page, presetDlg.CurrentPage);
            });
            OkDialog(presetDlg, presetDlg.ClickCancelButton);
        }

        /// <summary>
        /// Opens Run Peptide Search from the Osprey Search menu item, set up to search DIA spectra with
        /// Osprey, adds <paramref name="diaFilePaths"/>, accepts the shortened replicate names, sets the
        /// FASTA, keeps the document's modifications (Carbamidomethyl C) and moves to the search settings
        /// page, which shows Osprey's settings, set for the Stellar subset's unit resolution and, when
        /// <paramref name="fdr"/> is given, with every FDR at it.
        /// </summary>
        public static RunPeptideSearchDlg OpenWizardOnSearchSettingsPage(string[] diaFilePaths, string fastaFilepath, double? fdr = null)
        {
            var dlg = ShowDialog<RunPeptideSearchDlg>(SkylineWindow.ShowOspreySearchDlg);
            RunUI(() =>
            {
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.spectra_page, dlg.CurrentPage);
                AssertEx.AreEqual(PeptideSearchWizardDlg.Workflow.dia, dlg.BuildPepSearchLibControl.WorkflowType);
                dlg.BuildPepSearchLibControl.InputFileType = PeptideSearchWizardDlg.InputFile.dia_raw;
                dlg.BuildPepSearchLibControl.DdaSearchDataSources = diaFilePaths
                    .Select(p => (MsDataFileUri) new MsDataFilePath(p)).ToArray();
            });
            // Files that share a common prefix and suffix get the offer to shorten the names
            if (diaFilePaths.Length > 1)
            {
                var removePrefix = ShowDialog<ImportResultsNameDlg>(() => dlg.ClickNextButton());
                OkDialog(removePrefix, removePrefix.YesDialog);
            }
            else
            {
                RunUI(() => AssertEx.IsTrue(dlg.ClickNextButton()));
            }
            RunUI(() =>
            {
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.import_fasta_page, dlg.CurrentPage);
                dlg.ImportFastaControl.SetFastaContent(fastaFilepath);
                AssertEx.IsTrue(dlg.ClickNextButton());
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.match_modifications_page, dlg.CurrentPage);
                AssertEx.AreEqualDeep(new[] { @"Carbamidomethyl (C)" },
                    dlg.MatchModificationsControl.CheckedModificationNames.ToArray());
                AssertEx.IsTrue(dlg.ClickNextButton());
                // The Osprey Search menu item chose Osprey among every engine for DIA spectra
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.dda_search_settings_page, dlg.CurrentPage);
                AssertEx.AreEqual(SearchEngine.Osprey, dlg.SearchSettingsControl.SelectedSearchEngine);
                AssertEx.IsTrue(dlg.SearchSettingsControl.SearchEngineChoices.Contains(SearchEngine.MSFragger) &&
                                dlg.SearchSettingsControl.SearchEngineChoices.Contains(SearchEngine.DIANN));
                var ospreySettings = dlg.SearchSettingsControl.OspreySettingsControl;
                AssertEx.IsTrue(ospreySettings.Visible);
                ospreySettings.IsHighResolution = false;
                AssertEx.IsFalse(ospreySettings.IsFragmentTolerancePpm);
                ospreySettings.Threads = Environment.ProcessorCount;
                if (fdr.HasValue)
                    ospreySettings.RunFdr = ospreySettings.ExperimentFdr = ospreySettings.ProteinFdr = fdr.Value;
            });
            return dlg;
        }

        /// <summary>
        /// The DIA Workflow page's entrapment choice for a predicted library: off to begin with, and the
        /// percentages it reveals at the user's last values, 10% and 10% to begin with. A percentage out
        /// of range, or a total below what CarafeSharp builds, is refused and keeps the page; the search
        /// goes on with the starting values, which <see cref="VerifyCommandLine"/> finds on the command line.
        /// </summary>
        private static void VerifyEntrapmentChoice(RunPeptideSearchDlg dlg)
        {
            var workflowPage = dlg.ConverterSettingsControl;
            RunUI(() =>
            {
                AssertEx.IsFalse(workflowPage.AddEntrapment);
                AssertEx.IsFalse(workflowPage.PredictsEntrapment);
                workflowPage.AddEntrapment = true;
                AssertEx.AreEqual(ENTRAPMENT_PERCENT, workflowPage.EntrapmentPercent);
                AssertEx.AreEqual(ENTRAPMENT_PERCENT, workflowPage.EntrapmentInTargetsPercent);
                // An existing library gets no entrapment, whatever the box says
                workflowPage.PredictLibrary = false;
                AssertEx.IsFalse(workflowPage.PredictsEntrapment);
                workflowPage.PredictLibrary = true;
                AssertEx.IsTrue(workflowPage.PredictsEntrapment);
                workflowPage.EntrapmentPercent = EntrapmentPercentControls.MAX_PERCENT + 50;
            });
            // Out of range: the box refuses it, and the page stays
            var refusal = ShowDialog<MessageDlg>(() => dlg.ClickNextButton());
            OkDialog(refusal, refusal.OkDialog);
            RunUI(() =>
            {
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.converter_settings_page, dlg.CurrentPage);
                workflowPage.EntrapmentPercent = EntrapmentPercentControls.MIN_TOTAL_PERCENT / 2;
                workflowPage.EntrapmentInTargetsPercent = 0;
            });
            // Together below the floor: refused as a pair
            refusal = ShowDialog<MessageDlg>(() => dlg.ClickNextButton());
            AssertEx.AreEqual(string.Format(SettingsUIResources.EntrapmentPercentControls_Validate_The_entrapment_percentages_together_must_be_at_least__0___and_at_most__1___,
                EntrapmentPercentControls.MIN_TOTAL_PERCENT, EntrapmentPercentControls.MAX_PERCENT), refusal.Message);
            OkDialog(refusal, refusal.OkDialog);
            RunUI(() =>
            {
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.converter_settings_page, dlg.CurrentPage);
                workflowPage.EntrapmentPercent = workflowPage.EntrapmentInTargetsPercent = ENTRAPMENT_PERCENT;
            });
        }

        /// <summary>The percentage of the targets each kind of entrapment is added for: the starting value of both boxes.</summary>
        private const double ENTRAPMENT_PERCENT = 10;

        /// <summary>
        /// From the search settings page to the DIA Workflow page, which for Osprey asks for the library
        /// it searches: one it predicts from the FASTA, to begin with.
        /// </summary>
        public static void AdvanceToDiaWorkflowPage(RunPeptideSearchDlg dlg)
        {
            RunUI(() =>
            {
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.dda_search_settings_page, dlg.CurrentPage);
                AssertEx.IsTrue(dlg.ClickNextButton());
                AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.converter_settings_page, dlg.CurrentPage);
                AssertEx.AreEqual(SearchEngine.Osprey, dlg.ConverterSettingsControl.Engine);
                AssertEx.IsFalse(dlg.ConverterSettingsControl.UseDiaUmpire);
                // Osprey supplies the peak boundaries and q-values, so no decoys and no mProphet model
                AssertEx.IsTrue(string.IsNullOrEmpty(dlg.ImportFastaControl.DecoyGenerationMethod));
                AssertEx.IsFalse(dlg.ImportFastaControl.AutoTrain);
            });
        }

        /// <summary>Clicks Next until <paramref name="page"/> shows; every page on the way must let it.</summary>
        public static void NextToPage(RunPeptideSearchDlg dlg, PeptideSearchWizardDlg.Pages page)
        {
            while (dlg.CurrentPage != page)
                AssertEx.IsTrue(dlg.ClickNextButton(), dlg.CurrentPage.ToString());
        }

        /// <summary>
        /// The import's audit log entry records the Osprey search's settings: the page's settings under
        /// their names, and the additional settings the run changed, each as the setting renders itself.
        /// Only the settings in the run's scopes are recorded: the flag is a search setting and is there
        /// for both runs; the collision energy is a library setting, so a search of an existing library
        /// (<paramref name="predictsLibrary"/> false) leaves it out though its value is kept.
        /// </summary>
        private static void VerifyAuditLogSettings(OspreyAdditionalSettings settings, bool predictsLibrary)
        {
            var entry = SkylineWindow.Document.AuditLog.AuditLogEntries;
            AssertEx.AreEqual(MessageType.imported_peptide_search, entry.UndoRedo.Type);
            string allInfo = TextUtil.LineSeparate(entry.AllInfo.Select(message => message.ToString()));
            AssertEx.Contains(allInfo, PropertyNames.ImportPeptideSearchSettings_OspreySearchSettings,
                PropertyNames.OspreySearchSettings_RunFdr, PropertyNames.OspreySearchSettings_NonDefaultAdditionalSettings,
                settings.Settings[ADDITIONAL_FLAG].AuditLogText);
            string nceText = settings.Settings[ADDITIONAL_NCE].AuditLogText;
            if (predictsLibrary)
                AssertEx.Contains(allInfo, nceText);
            else
                AssertEx.DoesNotContain(allInfo, nceText);
        }

        /// <summary>
        /// The Additional Settings grid from the search settings page: the settings of the search the
        /// pages configured, each under its label from the installed Osprey, in the category of its help
        /// section. For a predicted library (<paramref name="predictsLibrary"/>) the prediction's settings
        /// are among them and the flag and the collision energy are set; for an existing library they are
        /// not, and the flag is found still set from the first run, the collision energy kept but out of
        /// scope. A value the argument does not take is refused with its reason, and Cancel puts back the
        /// values the grid opened with.
        /// </summary>
        private static void SetAdditionalSettings(RunPeptideSearchDlg dlg, bool predictsLibrary)
        {
            var control = dlg.SearchSettingsControl.OspreySettingsControl;
            var settings = control.AdditionalSettings;
            string flagLabel = settings.Properties.Find(ADDITIONAL_FLAG).Label;
            string nceLabel = settings.Properties.Find(ADDITIONAL_NCE).Label;
            var grid = ShowDialog<OspreySettingsGridDlg>(control.ShowAdditionalSettings);
            RunUI(() =>
            {
                var labels = grid.Labels.ToArray();
                AssertEx.IsTrue(labels.Contains(flagLabel));
                AssertEx.AreEqual(!predictsLibrary, grid.GetValue(flagLabel));
                AssertEx.AreEqual(predictsLibrary, labels.Contains(nceLabel));
                // The form-bound settings are the page's, not the grid's
                AssertEx.IsFalse(labels.Contains(settings.Properties.Find(@"threads").Label));
                // The rows are grouped under their help sections' titles
                var categories = grid.Categories.ToArray();
                AssertEx.IsTrue(categories.Contains(settings.Properties.Find(ADDITIONAL_FLAG).Group));
                if (predictsLibrary)
                {
                    AssertEx.IsTrue(categories.Contains(settings.Properties.Find(ADDITIONAL_NCE).Group));
                    grid.SetValue(flagLabel, true.ToString());
                    grid.SetValue(nceLabel, ADDITIONAL_NCE_VALUE);
                    // The refusal of a value the argument does not take, as the grid gives it
                    AssertEx.ThrowsException<ArgumentException>(() => grid.SetValue(nceLabel, @"hot"),
                        x => AssertEx.Contains(x.Message, nceLabel));
                    AssertEx.ThrowsException<ArgumentOutOfRangeException>(() => grid.SetValue(nceLabel, @"-1"),
                        x => AssertEx.Contains(x.Message, nceLabel));
                    AssertEx.AreEqual(ADDITIONAL_NCE_VALUE, grid.GetValue(nceLabel));
                }
            });
            OkDialog(grid, grid.OkDialog);
            AssertEx.AreEqual(true, settings.Settings[ADDITIONAL_FLAG].Value);
            AssertEx.AreEqual(ADDITIONAL_NCE_VALUE, settings.Settings[ADDITIONAL_NCE].Value);
            // Cancel puts back the values the grid opened with
            var gridToCancel = ShowDialog<OspreySettingsGridDlg>(control.ShowAdditionalSettings);
            RunUI(() =>
            {
                gridToCancel.SetValue(flagLabel, false.ToString());
                AssertEx.AreEqual(false, settings.Settings[ADDITIONAL_FLAG].Value);
            });
            OkDialog(gridToCancel, gridToCancel.CancelDialog);
            AssertEx.AreEqual(true, settings.Settings[ADDITIONAL_FLAG].Value);
        }

        /// <summary>
        /// The wizard preset keeps Osprey's settings, the additional settings included, with the FASTA,
        /// enzyme and modifications; choosing the preset again after the values change brings them back.
        /// </summary>
        private static void SaveAndReapplyPreset(RunPeptideSearchDlg dlg)
        {
            var control = dlg.SearchSettingsControl.OspreySettingsControl;
            var settings = control.AdditionalSettings;
            RunUI(() =>
            {
                AssertEx.AreEqual(OspreySearchSettingsControl.DEFAULT_FDR, control.RunFdr);
                dlg.SaveSettingsPreset(PRESET_NAME);
                var preset = Settings.Default.SearchSettingsPresets.First(p => p.Name == PRESET_NAME);
                AssertEx.AreEqual(SearchEngine.Osprey, preset.SearchEngine);
                AssertEx.AreEqual(SearchWorkflowType.dia, preset.Workflow);
                Assert.IsNotNull(preset.OspreySettings);
                AssertEx.AreEqual(OspreySearchSettingsControl.DEFAULT_FDR, preset.OspreySettings.RunFdr);
                AssertEx.IsFalse(preset.OspreySettings.IsHighResolution);
                AssertEx.Contains(preset.OspreySettings.AdditionalSettingsXml, ADDITIONAL_FLAG, ADDITIONAL_NCE);

                // Change the page, then choose the preset again: its values return
                control.RunFdr = PRESET_CHANGED_RUN_FDR;
                settings.Settings[ADDITIONAL_FLAG].Value = false;
                dlg.SelectedPresetName = null;
                dlg.SelectedPresetName = PRESET_NAME;
                AssertEx.AreEqual(OspreySearchSettingsControl.DEFAULT_FDR, control.RunFdr);
                AssertEx.IsFalse(control.IsHighResolution);
                AssertEx.AreEqual(true, settings.Settings[ADDITIONAL_FLAG].Value);
                AssertEx.AreEqual(ADDITIONAL_NCE_VALUE, settings.Settings[ADDITIONAL_NCE].Value);
            });
        }

        /// <summary>
        /// The preset saved in the first run is listed in the second, and choosing it on the search
        /// settings page brings its Osprey settings back to the new page.
        /// </summary>
        private static void VerifyPresetPersisted(RunPeptideSearchDlg dlg)
        {
            var control = dlg.SearchSettingsControl.OspreySettingsControl;
            RunUI(() =>
            {
                AssertEx.IsTrue(dlg.PresetNames.Contains(PRESET_NAME));
                control.RunFdr = PRESET_CHANGED_RUN_FDR;
                dlg.SelectedPresetName = PRESET_NAME;
                AssertEx.AreEqual(PRESET_NAME, dlg.SelectedPresetName);
                AssertEx.AreEqual(SearchEngine.Osprey, dlg.SearchSettingsControl.SelectedSearchEngine);
                AssertEx.AreEqual(OspreySearchSettingsControl.DEFAULT_FDR, control.RunFdr);
                AssertEx.AreEqual(true, control.AdditionalSettings.Settings[ADDITIONAL_FLAG].Value);
            });
        }

        /// <summary>
        /// The command line the run used: the one command from the FASTA with the document's digest
        /// settings, or from <paramref name="existingLibraryPath"/> with no library-build options at all,
        /// and Osprey's library in its working folder as the output either way; the additional settings
        /// after the page's, the prediction's only with a predicted library, and the entrapment ratios
        /// (<see cref="VerifyEntrapmentChoice"/>) only with a predicted library too.
        /// </summary>
        private void VerifyCommandLine(OspreyConfig config, string fastaFilepath, string[] diaFilePaths, string existingLibraryPath)
        {
            string commandLine = OspreyHelpers.BuildCommandLine(config);
            AssertEx.Contains(commandLine, OspreyHelpers.ARG_PREFIX + ADDITIONAL_FLAG + @" ");
            AssertEx.AreEqual(existingLibraryPath == null,
                commandLine.Contains(OspreyHelpers.ARG_PREFIX + ADDITIONAL_NCE + @" " + ADDITIONAL_NCE_VALUE + @" "));
            string entrapmentRatio = (ENTRAPMENT_PERCENT / 100).ToString(CultureInfo.InvariantCulture);
            AssertEx.AreEqual(existingLibraryPath == null, commandLine.Contains(OspreyHelpers.ARG_ENTRAPMENT + @" " + entrapmentRatio + @" "));
            AssertEx.AreEqual(existingLibraryPath == null, commandLine.Contains(OspreyHelpers.ARG_ENTRAPMENT_IN_TARGETS + @" " + entrapmentRatio + @" "));
            if (existingLibraryPath == null)
            {
                AssertEx.AreEqual(ENTRAPMENT_PERCENT / 100, config.EntrapmentRatio);
                AssertEx.AreEqual(ENTRAPMENT_PERCENT / 100, config.EntrapmentInTargetsRatio);
                AssertEx.Contains(commandLine, OspreyHelpers.ARG_FASTA + @" " + fastaFilepath.Quote());
                // A test's Tools folder has no CUDA runtime, so Use GPU starts unchecked
                AssertEx.Contains(commandLine, OspreyHelpers.ARG_DEVICE + @" " + OspreyHelpers.DEVICE_CPU);
                AssertEx.Contains(commandLine, @"--fix-mod 1 ");  // Carafe's Carbamidomethyl of C
                AssertEx.Contains(commandLine, @"--var-mod 0 ");  // Carafe's spelling of none
                AssertEx.Contains(commandLine, @"--enzyme 1 ");   // Carafe's Trypsin, matched on behavior
                AssertEx.Contains(commandLine, @"--min-pep-charge 2 ", @"--max-pep-charge 3 "); // The DIA transition settings for a default document
                AssertEx.Contains(commandLine, OspreyHelpers.ARG_CULTURE + @" " + CultureInfo.CurrentUICulture.Name); // Osprey writes in Skyline's language
                AssertEx.Contains(commandLine, OspreyHelpers.ARG_TIMESTAMP); // The log on disk is stamped; the run page strips the stamps
                AssertEx.IsFalse(commandLine.Contains(OspreyHelpers.ARG_LIBRARY + @" "));
            }
            else
            {
                AssertEx.Contains(commandLine, OspreyHelpers.ARG_LIBRARY + @" " + existingLibraryPath.Quote());
                // The predicted library pairs its decoys with their targets, so Osprey searches with them.
                AssertEx.Contains(commandLine, OspreyHelpers.ARG_DECOYS_IN_LIBRARY);
                AssertEx.IsFalse(commandLine.Contains(OspreyHelpers.ARG_FASTA + @" "));
                AssertEx.IsFalse(commandLine.Contains(OspreyHelpers.ARG_DEVICE + @" "));
                AssertEx.IsFalse(commandLine.Contains(@"--enzyme "));
            }
            string docPath = SkylineWindow.DocumentFilePath;
            string ospreyOutputPath = Path.Combine(OspreyHelpers.GetWorkDirectory(docPath),
                Path.GetFileName(BiblioSpecLiteSpec.GetLibraryFileName(docPath)));
            AssertEx.Contains(commandLine, OspreyHelpers.ARG_OUTPUT + @" " + ospreyOutputPath.Quote());
            AssertEx.Contains(commandLine, OspreyHelpers.ARG_RESOLUTION + @" " + OspreyHelpers.RESOLUTION_UNIT);
            AssertEx.Contains(commandLine, OspreyHelpers.ARG_FRAGMENT_UNIT + @" " + OspreyHelpers.FRAGMENT_UNIT_MZ);
            foreach (var path in diaFilePaths)
                AssertEx.Contains(commandLine, path.Quote());
        }

        /// <summary>
        /// From any page before it through the pages that remain (the Library Model page at its choices,
        /// protein import, transition and full-scan settings) to Run, and waits for the run. When the document library exists already (a re-run), Run asks before
        /// replacing it, with no choice to add to it. The progress bar must have moved, which is the "NN%"
        /// lines of Osprey's progress reporter parsing through ProcessRunner. The run page's log is saved to
        /// <paramref name="logPath"/> whether the run succeeds or not. Returns the engine that searched.
        /// </summary>
        public static OspreySearchEngine RunSearch(RunPeptideSearchDlg dlg, string docBlibPath, string workDir, string logPath,
            int searchTimeoutMillis = SEARCH_TIMEOUT_MILLIS)
        {
            // An earlier search's console log rolls aside under its own last write before this one starts
            string stdoutLogPath = Path.Combine(workDir, OspreyHelpers.STDOUT_LOG_NAME);
            DateTime? previousLogWritten = File.Exists(stdoutLogPath) ? File.GetLastWriteTime(stdoutLogPath) : null;
            OspreySearchEngine engine = null;
            RunUI(() =>
            {
                NextToPage(dlg, PeptideSearchWizardDlg.Pages.full_scan_settings_page);
                engine = (OspreySearchEngine) dlg.BuildPepSearchLibControl.ImportPeptideSearch.SearchEngine;
                dlg.FullScanSettingsControl.IsolationSchemeName = PropertiesResources.IsolationSchemeList_GetDefaults_Results_only;
            });
            if (File.Exists(docBlibPath) && SkylineWindow.Document.Settings.HasDocumentLibrary)
            {
                var overwritePrompt = ShowDialog<MultiButtonMsgDlg>(() => dlg.ClickNextButton());
                AssertEx.AreEqual(string.Format(
                    PeptideSearchResources.OspreySearchDlg_StartSearch_The_document_library__0__already_exists__Overwrite_it_with_the_results_of_this_search_,
                    docBlibPath), overwritePrompt.Message);
                OkDialog(overwritePrompt, overwritePrompt.ClickOk); // The Overwrite button
            }
            else
            {
                SkylineWindow.BeginInvoke(() => dlg.ClickNextButton());
            }
            int maxPercent = 0;
            try
            {
                WaitForConditionUI(searchTimeoutMillis, () =>
                {
                    maxPercent = Math.Max(maxPercent, dlg.SearchControl.PercentComplete);
                    return dlg.RunSucceeded.HasValue;
                });
                RunUI(() => AssertEx.IsTrue(dlg.RunSucceeded.Value, dlg.SearchControl.LogText));
            }
            finally
            {
                File.WriteAllText(logPath, dlg.SearchControl.LogText);
            }
            AssertEx.IsTrue(maxPercent > 0, @"Osprey's progress lines did not advance the progress bar");

            // Osprey wrote its library in its working folder, and the run made it the document library
            AssertEx.FileExists(engine.OutputPath);
            AssertEx.FileExists(docBlibPath);
            // The run page's Open Log button opens the console output teed to the working folder
            AssertEx.FileExists(stdoutLogPath);
            RunUI(() =>
            {
                AssertEx.IsTrue(dlg.SearchControl.CanOpenLog);
                AssertEx.AreEqual(stdoutLogPath, dlg.SearchControl.LogFilePath);
            });
            if (previousLogWritten.HasValue)
                AssertEx.FileExists(FileTimeEx.GetTimeStampedPath(stdoutLogPath, previousLogWritten.Value));
            return engine;
        }

        /// <summary>
        /// Finish: the run has made the document library and is importing the runs; the wizard closes
        /// and the import completes. Ends with the document saved, so another run can start from it.
        /// The chromatogram import gets <paramref name="importTimeoutMillis"/>, which a perf test on
        /// full-size runs raises.
        /// </summary>
        public static void FinishImport(RunPeptideSearchDlg dlg, string[] diaFilePaths, string docBlibPath,
            int importTimeoutMillis = WAIT_TIME)
        {
            OkDialog(dlg, () => dlg.ClickNextButton());
            WaitForDocumentLoaded(importTimeoutMillis);

            var doc = SkylineWindow.Document;
            AssertEx.IsTrue(doc.PeptideCount > 0, @"no peptides matched the Osprey library");
            AssertEx.IsTrue(doc.Settings.HasResults);
            AssertEx.AreEqual(diaFilePaths.Length, doc.Settings.MeasuredResults.Chromatograms.Count);
            VerifyDocumentLibrary(docBlibPath);
            RunUI(() => SkylineWindow.SaveDocument());
        }

        /// <summary>
        /// The document has exactly one document library, at <paramref name="docBlibPath"/>, and
        /// the Library object it holds is the one the library manager loaded from that file.
        /// </summary>
        private static void VerifyDocumentLibrary(string docBlibPath)
        {
            var libraries = SkylineWindow.Document.Settings.PeptideSettings.Libraries;
            var docLibSpecs = libraries.LibrarySpecs.Where(s => s.IsDocumentLibrary).ToArray();
            AssertEx.AreEqual(1, docLibSpecs.Length, @"expected exactly one document library");
            AssertEx.AreEqual(docBlibPath, docLibSpecs[0].FilePath);
            var docLib = GetDocumentLibrary();
            Assert.IsNotNull(docLib, @"the document library is not loaded");
            AssertEx.IsTrue(ReferenceEquals(docLib, SkylineWindow.LibraryManager.TryGetLibrary(docLibSpecs[0])),
                @"the document's library object is not the one the library manager holds for its file");
        }

        public static Library GetDocumentLibrary()
        {
            var libraries = SkylineWindow.Document.Settings.PeptideSettings.Libraries;
            return libraries.TryGetDocumentLibrary(out var docLib) ? docLib : null;
        }

        /// <summary>A new document with the default settings, saved at <paramref name="documentPath"/>.</summary>
        public static void PrepareDocument(string documentPath)
        {
            RunUI(SkylineWindow.NewDocument);
            // The default settings, charge 2 only: the run predicts the library for the charges the DIA
            // transition settings page sets (2 and 3), since that page comes before the run, and with
            // charge 2 alone too few of the Stellar subset's precursors are in its isolation window to
            // pass the FDR.
            RunUI(() => SkylineWindow.ModifyDocument("Set default settings",
                doc => doc.ChangeSettings(SrmSettingsList.GetDefault())));
            RunUI(() => SkylineWindow.SaveDocument(documentPath));
        }

        /// <summary>
        /// The install gate: with Osprey registered at a path that does not exist, leaving the search
        /// settings page, which chose Osprey, offers to download the package the release's manifest
        /// lists, naming its version and size, and canceling stays on the page. The release folder
        /// is a test's own, so the gate is checked with or without a network. The package is then
        /// installed from that folder: checked against the manifest, unpacked in the Tools folder
        /// in place of an older package, and registered.
        /// </summary>
        private void VerifyInstallGate(RunPeptideSearchDlg dlg)
        {
            const string bogusPath = @"C:\__osprey_not_installed__\Osprey.exe";
            // A test build of Skyline downloads the Osprey test release, unless the variable says where from
            const string skylineFolder = @"https://skyline.example.org/installers/";
            const string namedFolder = @"https://osprey.example.org/installers/";
            Assert.AreEqual(OspreyPackage.INSTALL_URL, OspreyPackage.GetInstallUrl(null, skylineFolder));
            Assert.AreEqual(OspreyPackage.INSTALL_URL + OspreyPackage.TEST_FOLDER,
                OspreyPackage.GetInstallUrl(string.Empty, skylineFolder + OspreyPackage.TEST_FOLDER));
            Assert.AreEqual(namedFolder, OspreyPackage.GetInstallUrl(namedFolder, skylineFolder + OspreyPackage.TEST_FOLDER));
            var version = new Version(OspreyHelpers.OSPREY_VERSION);
            var checker = new TestPackageChecker(TestFilesDir.GetTestPath(@"OspreyRelease"), version);
            var createCheckerBefore = OspreyPackage.CreateChecker;
            string toolsDir = ToolDescriptionHelpers.GetToolsDirectory();
            string packageDir = Path.Combine(toolsDir, OspreyPackage.GetFolderName(version));
            string olderDir = Path.Combine(toolsDir, OspreyPackage.GetFolderName(new Version(1, 0, 0, 0)));
            // The package with its own runtime that an earlier Skyline downloaded and registered
            string earlierDir = Path.Combine(toolsDir, @"Osprey-1.0.0.0-" + OspreyPackage.PLATFORM);
            string earlierExe = Path.Combine(earlierDir, OspreyHelpers.OSPREY_EXE);
            OspreyPackage.CreateChecker = () => checker;
            try
            {
                OspreyTestUtil.RegisterOsprey(bogusPath);
                var downloadPrompt = ShowDialog<MultiButtonMsgDlg>(() => dlg.ClickNextButton());
                AssertEx.AreEqual(string.Format(
                    SkylineResources.SkylineWindow_EnsureOspreyInstalled_Osprey__0__is_not_installed__Skyline_can_download_it__about__1__MB__to_its_Tools_folder_,
                    PublishedRelease.GetVersionText(version, TestPackageChecker.COMMIT, true), TestPackageChecker.SIZE_MB), downloadPrompt.Message);
                OkDialog(downloadPrompt, downloadPrompt.BtnCancelClick);
                RunUI(() => AssertEx.AreEqual(PeptideSearchWizardDlg.Pages.dda_search_settings_page, dlg.CurrentPage));

                // A file other than the one the manifest lists is not unpacked
                checker.PublishedSha256 = new string('0', 64);
                var unpublished = OspreyPackage.Find(null);
                AssertEx.AreEqual(checker.ZipName, unpublished.ZipName);
                AssertEx.IsFalse(unpublished.IsInstalled);
                AssertEx.ThrowsException<IOException>(() => unpublished.Install(new SilentProgressMonitor()));
                AssertEx.IsFalse(Directory.Exists(packageDir));

                // The listed file is, in place of an older package, and is the Osprey Skyline runs
                checker.PublishedSha256 = null;
                var package = OspreyPackage.Find(version);
                Directory.CreateDirectory(olderDir);
                Directory.CreateDirectory(earlierDir);
                File.WriteAllText(earlierExe, string.Empty);
                RunUI(() =>
                {
                    OspreyHelpers.RegisterPackage(earlierExe);
                    package.Install(new SilentProgressMonitor());
                });
                AssertEx.IsTrue(package.IsInstalled);
                AssertEx.FileExists(package.ToolPath);
                AssertEx.IsFalse(Directory.Exists(olderDir));
                AssertEx.IsFalse(Directory.Exists(earlierDir));
                // Nothing of the download is left beside the package
                AssertEx.AreEqual(0, Directory.GetDirectories(toolsDir, @"~*").Length);
                AssertEx.AreEqual(package.ToolPath, OspreyHelpers.OspreyBinary);
                AssertEx.IsTrue(OspreyPackage.IsPackagePath(package.ToolPath));
                AssertEx.IsFalse(OspreyPackage.IsPackagePath(bogusPath));

                // A release the manifest does not list is not found
                AssertEx.ThrowsException<IOException>(() => OspreyPackage.Find(new Version(1, 0, 0, 0)));
            }
            finally
            {
                OspreyPackage.CreateChecker = createCheckerBefore;
                if (Directory.Exists(packageDir))
                    Directory.Delete(packageDir, true);
                if (Directory.Exists(olderDir))
                    Directory.Delete(olderDir, true);
                if (Directory.Exists(earlierDir))
                    Directory.Delete(earlierDir, true);
            }
        }

        /// <summary>
        /// A release folder with one Osprey release in it: a manifest that lists the package
        /// without a .NET runtime, and that package, a zip file of one folder with a stand-in
        /// Osprey.exe.
        /// </summary>
        private class TestPackageChecker : PublishedVersionChecker
        {
            public const string COMMIT = "0123456789abcdef0123456789abcdef01234567";
            public const int SIZE_MB = 137;
            private const string INSTALL_URL = "https://osprey.test/installers/";
            private const long SIZE_BYTES = 136500000;

            private readonly string _folder;
            private readonly Version _version;

            public TestPackageChecker(string folder, Version version)
                : base(OspreyPackage.PRODUCT_NAME, INSTALL_URL, null)
            {
                _folder = folder;
                _version = version;
                NoNetRuntime = true;
                Directory.CreateDirectory(folder);
                string stageDir = Path.Combine(folder, @"stage");
                string programDir = Path.Combine(stageDir, OspreyPackage.GetFolderName(version));
                Directory.CreateDirectory(programDir);
                File.WriteAllText(Path.Combine(programDir, OspreyHelpers.OSPREY_EXE), ZipName);
                System.IO.Compression.ZipFile.CreateFromDirectory(stageDir, ZipPath);
            }

            public string ZipName
            {
                get
                {
                    return OspreyPackage.PRODUCT_NAME + NO_NET_RUNTIME_INFIX + @"-" + _version + @"-" + OspreyPackage.PLATFORM + @".zip";
                }
            }

            /// <summary>
            /// The SHA-256 the manifest gives the package, or null for the one it has.
            /// </summary>
            public string PublishedSha256 { get; set; }

            private string ZipPath { get { return Path.Combine(_folder, ZipName); } }

            protected override string DownloadManifestText()
            {
                string sha256;
                using (var stream = File.OpenRead(ZipPath))
                {
                    sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
                }
                // The package with a runtime is listed first, as a release does, and is not the one taken
                return string.Format(CultureInfo.InvariantCulture,
                    @"{{ ""format"": 1, ""product"": ""{0}"", ""version"": ""{1}"", ""commit"": ""{2}"", ""releases"": [ " +
                    @"{{ ""version"": ""{1}"", ""commit"": ""{2}"", ""files"": [ " +
                    @"{{ ""name"": ""{0}-{1}-{3}.zip"", ""kind"": ""zip"", ""platform"": ""{3}"" }}, " +
                    @"{{ ""name"": ""{4}"", ""kind"": ""zip"", ""platform"": ""{3}"", ""runtime"": ""none"", ""size"": {5}, ""sha256"": ""{6}"" }} ] }} ] }}",
                    OspreyPackage.PRODUCT_NAME, _version, COMMIT, OspreyPackage.PLATFORM, ZipName, SIZE_BYTES, PublishedSha256 ?? sha256);
            }

            public override string DownloadPublishedFile(IProgressMonitor progressMonitor, string fileName)
            {
                AssertEx.AreEqual(ZipName, fileName);
                // Under its own name, which is how the manifest lists it
                string downloaded = Path.Combine(Directory.CreateDirectory(Path.Combine(_folder, @"downloaded")).FullName, fileName);
                File.Copy(ZipPath, downloaded, true);
                return downloaded;
            }
        }

        /// <summary>
        /// The TeamCity resolution is checked on every run, whichever Osprey the test then uses: the
        /// latest successful build names a versioned win-x64 zip and its artifact URL answers a HEAD
        /// request, without downloading the package. Nothing is checked when TeamCity does not
        /// answer, which the console then says.
        /// </summary>
        private static void VerifyLatestBuildOnTeamCity()
        {
            FileDownloadInfo downloadInfo;
            try
            {
                downloadInfo = OspreyHelpers.GetLatestBuildDownloadInfo();
            }
            catch (NetworkRequestException x) when (OspreyPackageTestUtil.IsServerUnavailable(x))
            {
                Console.WriteLine(@"# TeamCity did not answer, so the Osprey build tests download was not checked: " + x.Message);
                return;
            }
            AssertEx.IsTrue(downloadInfo.Filename.StartsWith(@"Osprey-") && downloadInfo.Filename.EndsWith(@"-win-x64"),
                @"unexpected Osprey package name " + downloadInfo.Filename);
            AssertEx.AreEqual(Path.Combine(ToolDescriptionHelpers.GetToolsDirectory(), downloadInfo.Filename, OspreyHelpers.OSPREY_EXE),
                downloadInfo.ToolPath);
            using var client = new HttpClientWithProgress();
            AssertEx.IsTrue(client.Head(downloadInfo.DownloadUrl), @"no artifact at " + downloadInfo.DownloadUrl);
        }
    }
}

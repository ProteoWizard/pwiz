/*
 * Original author: Matt Chambers <matt.chambers42 .at. gmail.com>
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
using System.Windows.Forms;
using System.Xml.Serialization;
using pwiz.BiblioSpec;
using pwiz.Common.Chemistry;
using pwiz.Common.Controls;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.EditUI;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.SettingsUI;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.FileUI.PeptideSearch
{
    /// <summary>
    /// Runs a peptide search on spectrum files (or feature detection on them), builds a spectral
    /// library from the results and imports chromatograms for what was found.
    /// </summary>
    public class RunPeptideSearchDlg : PeptideSearchWizardDlg
    {
        private SettingsListComboDriver<SearchSettingsPreset> _settingsPresetDriver;
        private SearchSettingsPreset _lastAppliedPreset;
        private SearchSettingsPreset _modificationsPagePreset; // The preset whose modifications the modifications page has checked
        private bool _suppressPresetWarning;
        private bool _restoringPresetSelection;

        private List<KeyValuePair<string, MsDataFileUri[]>> _namedResults; // The results to import, decided before the run
        private string _searchFastaPath; // The FASTA the run in progress searches
        // Where the user chose to save the FASTA to search, by the path it would otherwise have
        private readonly Dictionary<string, string> _renamedSearchFastaPaths = new Dictionary<string, string>();
        private string _runSearchFingerprint; // The search inputs of the run in progress
        private string _searchFingerprint; // The search inputs of the last search that succeeded
        private string[] _searchResultFilenames; // The result files of that search
        private bool _overwriteDocumentLibrary; // Replace the document library rather than add to it
        private bool _runCompleted;

        // True from the start of the run until it finishes or fails: the search and the steps after it stream
        // progress into the SearchControl's log text box (which has its own Cancel button, not a LongWaitDlg).
        private bool _runRunning;

        public RunPeptideSearchDlg(SkylineWindow skylineWindow, LibraryManager libraryManager, Workflow? workflowType)
            : base(skylineWindow, libraryManager, true, workflowType)
        {
            ConverterSettingsControl = new ConverterSettingsControl(this, ImportPeptideSearch, () => FullScanSettingsControl);
            WizardPages.AddPageControl(ConverterSettingsControl, converterSettingsPage, 18, 50);

            var isFeatureDetection = workflowType is Workflow.feature_detection;

            SearchSettingsControl = new SearchSettingsControl(this, ImportPeptideSearch);
            // The title panel is already scaled, so pass its bottom back in 96-DPI pixels
            WizardPages.AddPageControl(SearchSettingsControl, ddaSearchSettingsPage, 18,
                isFeatureDetection ? DpiUtil.ScaleToLogical(this, buildSpectralLibraryTitlePanel.Bottom) : 50);

            if (!isFeatureDetection)
            {
                // How the proteins are imported after the search, apart from the FASTA the search needs
                var proteinImportPage = AddWizardTabPage(Pages.protein_import_page, @"proteinImportPage",
                    PeptideSearchResources.RunPeptideSearchDlg_RunPeptideSearchDlg_Configure_Protein_Import_Settings, Pages.converter_settings_page);
                var proteinImportOptions = new UserControl { Name = @"proteinImportOptions" };
                WizardPages.AddPageControl(proteinImportOptions, proteinImportPage, 2, 60);
                ImportFastaControl.MoveProteinImportOptionsTo(proteinImportOptions);
                // Which matches the library keeps, for the proteins the run imports
                ImportFastaControl.ShowIncludeAmbiguousMatches(BuildPepSearchLibControl.TakeIncludeAmbiguousMatches(),
                    () => BuildPepSearchLibControl.OffersIncludeAmbiguousMatches);
            }

            if (!isFeatureDetection)
            {
                // The model Osprey predicts its library with, when it predicts one
                var libraryModelPage = AddWizardTabPage(Pages.library_model_page, @"libraryModelPage",
                    PeptideSearchResources.RunPeptideSearchDlg_RunPeptideSearchDlg_Library_Model, Pages.converter_settings_page);
                LibraryModelControl = new OspreyLibraryModelControl
                {
                    SearchedFiles = () => BuildPepSearchLibControl.DdaSearchDataSources.Select(f => f.GetFilePath()).ToList(),
                    DocumentFilePath = DocumentFilePath
                };
                WizardPages.AddPageControl(LibraryModelControl, libraryModelPage, 18, 50);
            }

            if (isFeatureDetection)
            {
                SearchControl = new HardklorSearchControl(ImportPeptideSearch);
            }
            else
            {
                SearchControl = new DDASearchControl(ImportPeptideSearch);
            }
            WizardPages.AddPageControl(SearchControl, ddaSearchPage, isFeatureDetection ? 3 : 18, 50);
            if (isFeatureDetection)
            {
                SearchControl.SetProgressBarDisplayStyle(ProgressBarDisplayText.CustomText);
            }

            // Initialize settings preset controls at the bottom-left of the dialog
            if (!isFeatureDetection)
            {
                InitSettingsPresetControls();
            }
            else
            {
                lblSettingsPreset.Visible = false;
                cbSettingsPreset.Visible = false;
                btnSavePreset.Visible = false;
            }

            if (workflowType.HasValue)
            {
                if (isFeatureDetection)
                {
                    Text = PeptideSearchResources.ImportPeptideSearchDlg_ImportPeptideSearchDlg_Feature_Detection;
                    lblDDASearch.Text = PeptideSearchResources.ImportPeptideSearchDlg_ImportPeptideSearchDlg_Feature_Detection; // Was "DDA Search"
                    // Set some defaults
                    SearchSettingsControl.HardklorSignalToNoise = Settings.Default.FeatureFindingSignalToNoise;
                    SearchSettingsControl.HardklorMinIdotP = Settings.Default.FeatureFindingMinIdotP;
                    SearchSettingsControl.HardklorMinIntensityPPM = Settings.Default.FeatureFindingMinIntensityPPM;
                }

                BuildPepSearchLibControl.ForceWorkflow(workflowType.Value);

                if (isFeatureDetection)
                {
                    Height = BuildPepSearchLibControl.Bottom;
                }
            }

            label14.Text = PeptideSearchResources.BuildPeptideSearchLibraryControl_btnAddFile_Click_Select_Files_to_Search; // Was "Spectral Library"
            label19.Text = PeptideSearchResources.ImportPeptideSearchDlg_ConfigureFullScanChromatogramExtraction;

            var spectraPage = new WizardPage(Pages.spectra_page, () => true, LeaveSpectraPage,
                () => MakeFullScanSettingsControl(WorkflowType)); // reset UI to default
            var fullScanPage = new WizardPage(Pages.full_scan_settings_page, () => true, LeaveFullScanSettingsPage,
                ReturnToFullScanSettingsPage);
            var searchSettingsPage = new WizardPage(Pages.dda_search_settings_page, () => true, LeaveSearchSettingsPage,
                () => btnNext.Enabled = true);
            var runPage = new WizardPage(Pages.dda_search_page, () => true, () => _runCompleted, null, StartRun);
            if (isFeatureDetection)
            {
                // Hardklor's settings come from the full-scan settings, so they come first
                SetWizardPages(new[] { spectraPage, fullScanPage, searchSettingsPage, runPage });
            }
            else
            {
                // Everything the search needs comes first, then how its results become the document
                SetWizardPages(new[]
                {
                    spectraPage,
                    new WizardPage(Pages.import_fasta_page, () => true, LeaveFastaPage),
                    new WizardPage(Pages.match_modifications_page, () => true, LeaveModsPage,
                        ReturnToModificationsPage, EnterModificationsPage),
                    searchSettingsPage,
                    // How the engine chosen searches the DIA spectra; DIA-NN has nothing to ask there
                    new WizardPage(Pages.converter_settings_page, () => WorkflowType == Workflow.dia, LeaveConverterSettingsPage)
                        { IsShown = () => SearchSettingsControl.SelectedSearchEngine != SearchEngine.DIANN },
                    // The model Osprey predicts its library with, when that page chose a predicted library
                    new WizardPage(Pages.library_model_page, () => WorkflowType == Workflow.dia, LeaveLibraryModelPage,
                        null, EnterLibraryModelPage) { IsShown = () => OspreyPredictsLibrary },
                    new WizardPage(Pages.protein_import_page, () => true, LeaveProteinImportPage),
                    new WizardPage(Pages.transition_settings_page, () => !IsDdaWorkflow, LeaveTransitionSettingsPage,
                        () => RestoreDocumentBeforePage(Pages.transition_settings_page)),
                    fullScanPage,
                    runPage
                });
                // The iRT standard's peptides are added to the FASTA searched
                ImportFastaControl.ShowIrtStandardOptions(BuildPepSearchLibControl.IrtStandardPanel);
            }
        }

        public ConverterSettingsControl ConverterSettingsControl { get; }
        public SearchSettingsControl SearchSettingsControl { get; }

        /// <summary>
        /// The Library Model page: the model Osprey predicts its library with, and the runs a new model
        /// is fine-tuned on. Null in feature detection.
        /// </summary>
        public OspreyLibraryModelControl LibraryModelControl { get; }

        /// <summary>True when Osprey searches the DIA spectra.</summary>
        private bool IsOspreySearch => WorkflowType == Workflow.dia && !IsFeatureDetectionWorkflow &&
                                       SearchSettingsControl.SelectedSearchEngine == SearchEngine.Osprey;

        /// <summary>True when Osprey searches the DIA spectra with a library it predicts from the FASTA.</summary>
        private bool OspreyPredictsLibrary => IsOspreySearch && ConverterSettingsControl.PredictLibrary;
        public SearchControl SearchControl { get; }

        /// <summary>
        /// Sets the wizard up to search DIA spectra directly with <paramref name="searchEngine"/>,
        /// which the user can still change.
        /// </summary>
        public void PreselectDirectDiaSearch(SearchEngine searchEngine)
        {
            BuildPepSearchLibControl.WorkflowType = Workflow.dia;
            SearchSettingsControl.PreferEngine(searchEngine);
        }

        /// <summary>
        /// True once the run has finished and its document has been applied to Skyline.
        /// </summary>
        public bool IsRunCompleted => _runCompleted;

        /// <summary>
        /// Null while a run is in progress or none has started; otherwise whether the last run succeeded.
        /// </summary>
        public bool? RunSucceeded { get; private set; }

        /// <summary>
        /// What the steps after the search did, once a run has succeeded.
        /// </summary>
        public RunPeptideSearchPipeline.Result LastRunResult { get; private set; }

        /// <summary>
        /// Testing support: called when a search succeeds. Returning false stops the run as if the
        /// search had failed, so a test can go back and repeat a search that came up short.
        /// </summary>
        public Func<bool> AcceptSearchResults { get; set; }

        // Osprey's settings are recorded as OspreySearchSettings
        protected override SearchSettingsControl.DdaSearchSettings DdaSearchSettings =>
            ImportPeptideSearch.IsDDASearch && !IsFeatureDetectionWorkflow && !IsOspreySearch ? SearchSettingsControl.SearchSettings : null;

        protected override ConverterSettingsControl.DdaConverterSettings DdaConverterSettings => ConverterSettingsControl.ConverterSettings;

        protected override BuildPeptideSearchLibraryControl.BuildPeptideSearchLibrarySettings BuildLibrarySettings
        {
            get
            {
                var scoreType = IsFeatureDetectionWorkflow ? ScoreType.HardklorIdotp : ScoreType.GenericQValue;
                var files = ImportPeptideSearch.SearchFilenames?.Select(f =>
                    new BuildLibraryGridView.File(f, scoreType, SearchSettingsControl.CutoffScore));
                var control = BuildPepSearchLibControl;
                return new BuildPeptideSearchLibraryControl.BuildPeptideSearchLibrarySettings(files, control.IrtStandards,
                    control.IncludeAmbiguousMatches, control.FilterForDocumentPeptides, control.WorkflowType,
                    control.InputFileType, ModeUI);
            }
        }

        // ILongWaitForm: the one long operation the wizard drives in its own progress display, rather than in a
        // LongWaitDlg the connector's watchdog already rides through, is the run on the last page.
        public override bool IsBusy => _runRunning;

        #region Pages

        private bool LeaveSpectraPage()
        {
            ImportPeptideSearch.IsDDASearch = !IsFeatureDetectionWorkflow;
            ImportPeptideSearch.IsDIASearch = WorkflowType == Workflow.dia;
            ImportFastaControl.IsDDASearch = !IsFeatureDetectionWorkflow;
            ImportFastaControl.IsImportingResults = true;
            if (!IsFeatureDetectionWorkflow)
            {
                ImportFastaControl.ShowProteinAssociationOptions();
                // The run page searches the spectra of the workflow chosen
                lblDDASearch.Text = WorkflowType == Workflow.dia
                    ? PeptideSearchResources.RunPeptideSearchDlg_LeaveSpectraPage_DIA_Search
                    : PeptideSearchResources.RunPeptideSearchDlg_LeaveSpectraPage_DDA_Search;
            }

            PrepareFollowingPages(TakePresetForModificationsPage());

            ImportPeptideSearch.SpectrumSourceFiles.Clear();

            // Set SpectrumSourceFiles from the files to search and offer to remove a common prefix
            var uniqueNames = Helpers.EnsureUniqueNames(BuildPepSearchLibControl.DdaSearchDataSources.Select(s => s.GetFileName()).ToList());
            for (var i = 0; i < BuildPepSearchLibControl.DdaSearchDataSources.Length; i++)
            {
                var source = BuildPepSearchLibControl.DdaSearchDataSources[i];
                ImportPeptideSearch.SpectrumSourceFiles.Add(uniqueNames[i],
                        new ImportPeptideSearch.FoundResultsFilePossibilities(uniqueNames[i]) {ExactMatch = source.ToString()});
            }

            ShowRemovePrefixDialog();
            return true;
        }

        private void ReturnToModificationsPage()
        {
            RestoreDocumentBeforePage(Pages.match_modifications_page);
            EnterModificationsPage();
        }

        /// <summary>
        /// Checks the modifications of a preset applied since the page last checked them, on the FASTA
        /// page before it or on a page after it.
        /// </summary>
        private void EnterModificationsPage()
        {
            var preset = TakePresetForModificationsPage();
            if (preset != null)
                MatchModificationsControl.Initialize(Document, preset);
        }

        /// <summary>
        /// The applied preset, when the modifications page has not yet checked its modifications;
        /// otherwise null, so the page keeps what the user checked.
        /// </summary>
        private SearchSettingsPreset TakePresetForModificationsPage()
        {
            if (ReferenceEquals(_lastAppliedPreset, _modificationsPagePreset))
                return null;
            _modificationsPagePreset = _lastAppliedPreset;
            return _lastAppliedPreset;
        }

        // The search needs its FASTA, as the title says
        protected override string FastaPageTitle => PeptideSearchResources.RunPeptideSearchDlg_FastaPageTitle_Select_FASTA_to_Search;

        // Decoys and an mProphet model are left to the document after the run
        protected override bool OffersDecoyGeneration => false;

        private bool LeaveFastaPage()
        {
            if (!File.Exists(ImportFastaControl.FastaFile))
            {
                MessageDlg.Show(this, PeptideSearchResources.ImportPeptideSearchDlg_NextPage_FastFileMissing_DDASearch);
                return false;
            }
            return true;
        }

        private bool LeaveModsPage()
        {
            if (!LeaveModificationsPage())
                return false;
            if (WorkflowType == Workflow.dia)
                ConverterSettingsControl.InitializeProtocol(ConverterSettingsControl.Protocol.dia_umpire);
            // The search settings page next offers the engines of the workflow
            SearchSettingsControl.InitializeControls();
            return true;
        }

        private bool LeaveProteinImportPage()
        {
            return ImportFastaControl.QValueFilterControls.TryGetFilter(this, out _);
        }

        private bool LeaveConverterSettingsPage()
        {
            if (IsOspreySearch && !ValidateOspreySearch())
                return false;
            return UpdateSearchedSpectra();
        }

        /// <summary>
        /// What an Osprey search needs from the DIA Workflow page and the pages before it: an existing
        /// library it can search, or a FASTA, enzyme, modifications and entrapment percentages it can
        /// predict one from; runs of different file names, since Osprey keeps one spectra cache per name;
        /// and Osprey installed. Checked as the DIA Workflow page is left, and again at Run, since a
        /// preset can choose Osprey on a later page.
        /// </summary>
        private bool ValidateOspreySearch()
        {
            if (!ConverterSettingsControl.PredictLibrary)
            {
                if (!ValidateExistingLibraryPath())
                    return false;
            }
            else if (!ValidateOspreyPrediction() || !ConverterSettingsControl.ValidateEntrapment(this))
            {
                return false;
            }
            if (!OspreyLibraryModelControl.ValidateNoStemClash(this,
                    BuildPepSearchLibControl.DdaSearchDataSources.Select(f => f.GetFilePath())))
                return false;
            return OspreyInstaller.EnsureInstalled(this);
        }

        /// <summary>
        /// An existing library for Osprey must be a file in a format its <c>-l</c> reads (.blib or .tsv),
        /// and neither the library Osprey writes, which a search deletes before it starts, nor the
        /// document library, which the run replaces with it.
        /// </summary>
        private bool ValidateExistingLibraryPath()
        {
            string path = ConverterSettingsControl.ExistingLibraryPath;
            if (!EditLibraryDlg.ValidateLibraryPath(this, path))
                return false;
            if (!PathEx.HasExtension(path, BiblioSpecLiteSpec.EXT) && !PathEx.HasExtension(path, BiblioSpecLiteBuilder.EXT_TSV))
            {
                MessageDlg.Show(this, string.Format(
                    PeptideSearchResources.OspreySearchDlg_ValidateExistingLibraryPath_Osprey_searches__0__and__1__libraries__not__2__,
                    BiblioSpecLiteSpec.EXT, BiblioSpecLiteBuilder.EXT_TSV, path));
                return false;
            }
            string docBlibPath = BiblioSpecLiteSpec.GetLibraryFileName(DocumentFilePath);
            string ospreyOutputPath = new OspreySearchEngine(DocumentFilePath).OutputPath;
            if (new[] { docBlibPath, ospreyOutputPath }.Any(written =>
                    string.Equals(Path.GetFullPath(path), Path.GetFullPath(written), StringComparison.OrdinalIgnoreCase)))
            {
                MessageDlg.Show(this, string.Format(
                    PeptideSearchResources.RunPeptideSearchDlg_ValidateExistingLibraryPath_The_library__0__cannot_be_searched__the_run_replaces_it_with_the_library_Osprey_writes_,
                    path));
                return false;
            }
            return true;
        }

        private bool _libraryModelPageEntered; // Its Use GPU checkbox shows the saved choice once entered

        private void EnterLibraryModelPage()
        {
            _libraryModelPageEntered = true;
            // The files to search may have changed since the list was last filled
            LibraryModelControl.SyncSearchedTuningFiles();
            // Only now, so the NVIDIA driver is not loaded for a search that predicts nothing
            LibraryModelControl.UpdateUseGpu();
        }

        /// <summary>
        /// The page's own checks (a saved model must open; a fine-tune needs runs that exist, with no two
        /// of the same file name), and when the document already has a fine-tuned model that a new one
        /// would replace, the user agrees to that or stays on the page.
        /// </summary>
        private bool LeaveLibraryModelPage()
        {
            // A preset chosen on the page can leave it nothing to ask
            if (!OspreyPredictsLibrary)
                return true;
            if (!LibraryModelControl.ValidatePage())
                return false;
            if (LibraryModelControl.UseExistingModel)
                return true;
            string documentModelPath = OspreyHelpers.GetDocumentModelPath(DocumentFilePath);
            var engine = new OspreySearchEngine(DocumentFilePath);
            if (!OspreyLibraryModelControl.ValidateTuningModel(this, LibraryModelControl.Model, documentModelPath,
                    OspreyHelpers.GetTunedModelPath(engine.OutputPath, engine.WorkDirectory)))
            {
                return false;
            }
            if (!OspreyLibraryModelControl.ValidateTrainingType(this, LibraryModelControl.Model, GetOspreyConfig().AdditionalSettings))
                return false;
            if (File.Exists(documentModelPath))
            {
                var choice = MultiButtonMsgDlg.Show(this, string.Format(
                    PeptideSearchResources.OspreySearchDlg_ValidateLibraryModelPage_The_document_s_fine_tuned_model__0__already_exists__Continuing_will_overwrite_it_with_the_model_this_search_fine_tunes_,
                    documentModelPath), MessageBoxButtons.OKCancel);
                if (choice != DialogResult.OK)
                    return false;
            }
            return true;
        }

        /// <summary>
        /// The Osprey search as the pages set it up: the runs, the FASTA, the library source, the model,
        /// the settings page, and the peptide length, charges and variable modifications the library is
        /// predicted for, from the document as the transition settings page left it. The engine adds the
        /// enzyme, the modifications and the output when it runs.
        /// </summary>
        public OspreyConfig GetOspreyConfig()
        {
            var peptideSettings = Document.Settings.PeptideSettings;
            var charges = Document.Settings.TransitionSettings.Filter.PeptidePrecursorCharges
                .Select(a => a.AdductCharge).ToList();
            bool predictsLibrary = ConverterSettingsControl.PredictLibrary;
            string libraryPath = predictsLibrary ? null : ConverterSettingsControl.ExistingLibraryPath;
            // The model predicted with as it is, or the one a fine-tune starts from
            var model = predictsLibrary ? LibraryModelControl.Model : null;
            var config = new OspreyConfig
            {
                DataFiles = BuildPepSearchLibControl.DdaSearchDataSources.Select(f => f.GetFilePath()).ToList(),
                FastaPath = ImportFastaControl.FastaFile,
                LibraryPath = libraryPath,
                DecoysInLibrary = !predictsLibrary && OspreyHelpers.LibraryHasDecoyPairs(libraryPath),
                EntrapmentRatio = ConverterSettingsControl.PredictsEntrapment
                    ? EntrapmentPercentControls.ToRatio(ConverterSettingsControl.EntrapmentPercent)
                    : null,
                EntrapmentInTargetsRatio = ConverterSettingsControl.PredictsEntrapment
                    ? EntrapmentPercentControls.ToRatio(ConverterSettingsControl.EntrapmentInTargetsPercent)
                    : null,
                ModelPath = model != null && !model.IsDefault ? model.FilePath : null,
                TrainingInputs = predictsLibrary && !LibraryModelControl.UseExistingModel ? LibraryModelControl.TuningFiles : new List<string>(),
                TorchRuntimesDirectory = LibraryModelControl.TorchRuntimes.RuntimesDirectory,
                Device = LibraryModelControl.UseGpu ? OspreyHelpers.DEVICE_GPU : OspreyHelpers.DEVICE_CPU,
                MinPeptideLength = peptideSettings.Filter.MinPeptideLength,
                MaxPeptideLength = peptideSettings.Filter.MaxPeptideLength,
                MinCharge = charges.Count > 0 ? charges.Min() : 2,
                MaxCharge = charges.Count > 0 ? charges.Max() : 3,
                MaxVariableMods = peptideSettings.Modifications.MaxVariableMods,
                CultureName = CultureInfo.CurrentUICulture.Name
            };
            SearchSettingsControl.OspreySettingsControl.ApplyTo(config);
            return config;
        }

        /// <summary>
        /// Sets which spectra the engine searches, as the DIA Workflow page set it up for the engine, and
        /// makes the engine again when that changed what it searches (MSFragger with or without DIA-Umpire),
        /// saving the search settings into it. False when those settings no longer validate.
        /// </summary>
        private bool UpdateSearchedSpectra()
        {
            ImportPeptideSearch.IsGpfData = ConverterSettingsControl.IsGpf;
            ImportPeptideSearch.IsDIASearch = WorkflowType == Workflow.dia && !ConverterSettingsControl.UseDiaUmpire;
            // The audit log records gas phase fractionation from the results control, which shows no
            // check box for it here
            if (ImportResultsControl is ImportResultsDIAControl diaResultsControl)
                diaResultsControl.IsGpf = ConverterSettingsControl.IsGpf;
            return !SearchSettingsControl.UpdateEngineForSpectra() || SearchSettingsControl.SaveAllSettings(!IsAutomatedTest);
        }

        private bool LeaveSearchSettingsPage()
        {
            if (!SearchSettingsControl.SaveAllSettings(!IsAutomatedTest))
                return false;
            // The DIA Workflow page shows the settings of the engine chosen
            if (WorkflowType == Workflow.dia)
            {
                ConverterSettingsControl.ShowSettingsFor(SearchSettingsControl.SelectedSearchEngine, SearchSettingsControl.SelectedSearchEngineName);
                if (!UpdateSearchedSpectra())
                    return false;
            }
            // Feature detection's last page before the run
            return !IsFeatureDetectionWorkflow || PrepareRun();
        }

        protected override bool LeaveFullScanSettingsPage()
        {
            if (!base.LeaveFullScanSettingsPage())
                return false;
            if (IsFeatureDetectionWorkflow)
            {
                SearchSettingsControl.UpdateControls(); // Feature Finding controls depend on FullScan settings
                return true;
            }
            // The last page before the run
            return PrepareRun();
        }

        #endregion

        #region Run

        /// <summary>
        /// Asks everything the run still needs to know before it starts, so that nothing stops it
        /// once it is running. False keeps the user on the page.
        /// </summary>
        private bool PrepareRun()
        {
            if (!IsFeatureDetectionWorkflow)
            {
                // A preset chosen after the search settings page may have made its engine anew
                if (!SearchSettingsControl.SaveAllSettings(!IsAutomatedTest))
                    return false;
            }
            if (IsOspreySearch && !ValidateOspreySearch())
                return false;
            // A preset chosen after the Library Model page may have changed the training type
            if (IsOspreySearch && OspreyPredictsLibrary && !LibraryModelControl.UseExistingModel &&
                !OspreyLibraryModelControl.ValidateTrainingType(this, LibraryModelControl.Model, GetOspreyConfig().AdditionalSettings))
            {
                return false;
            }

            // DIA-Umpire splits the spectra by the isolation windows of the full-scan settings
            if (WorkflowType == Workflow.dia && ConverterSettingsControl.UseDiaUmpire &&
                (FullScanSettingsControl.IsolationScheme?.PrespecifiedIsolationWindows.Count ?? 0) == 0)
            {
                MessageDlg.Show(this, PeptideSearchResources.ImportPeptideSearchDlg_NextPage_No_isolation_windows_are_configured__);
                return false;
            }

            _namedResults = GetNamedResultsWithLockMass();
            if (_namedResults == null)
                return false;

            if (!PrepareSearchFasta())
                return false;

            // Asked last, once nothing else can keep the user on the page
            return AskOverwriteDocumentLibrary();
        }

        /// <summary>
        /// Osprey predicts its library with Carafe, which knows only some enzymes and modifications.
        /// </summary>
        private bool ValidateOspreyPrediction()
        {
            if (!OspreyHelpers.GetCarafeEnzymeIndex(ImportFastaControl.Enzyme).HasValue)
            {
                MessageDlg.Show(this, string.Format(
                    PeptideSearchResources.OspreySearchDlg_ValidateCurrentPage_Osprey_cannot_predict_a_library_for_the_enzyme__0___Choose_an_enzyme_with_a_standard_cleavage_rule_,
                    ImportFastaControl.Enzyme?.Name));
                return false;
            }
            var unsupported = ((OspreySearchEngine) ImportPeptideSearch.SearchEngine).GetUnsupportedModifications();
            if (unsupported.Count > 0)
            {
                MessageDlg.Show(this, TextUtil.LineSeparate(
                    PeptideSearchResources.OspreySearchDlg_ValidateCurrentPage_Osprey_cannot_predict_a_library_with_these_modifications_,
                    TextUtil.LineSeparate(unsupported.Select(m => m.Name))));
                return false;
            }
            return true;
        }

        /// <summary>
        /// When the document already has its library, asks whether the run replaces it or adds to it;
        /// a search that writes its own library (Osprey) can only replace it. False when the user cancels.
        /// </summary>
        private bool AskOverwriteDocumentLibrary()
        {
            _overwriteDocumentLibrary = false;
            if (IsFeatureDetectionWorkflow)
                return true; // Detected features go into a library of their own
            var docBlibPath = BiblioSpecLiteSpec.GetLibraryFileName(DocumentFilePath);
            if (!Document.Settings.HasDocumentLibrary || !File.Exists(docBlibPath))
                return true;

            if (ImportPeptideSearch.SearchEngine.SearchResultIsLibrary)
            {
                var overwrite = MultiButtonMsgDlg.Show(this,
                    string.Format(PeptideSearchResources.OspreySearchDlg_StartSearch_The_document_library__0__already_exists__Overwrite_it_with_the_results_of_this_search_, docBlibPath),
                    PeptideSearchResources.DiannSearchDlg_ImportDiannLibrary_Overwrite);
                if (overwrite != DialogResult.OK)
                    return false;
                _overwriteDocumentLibrary = true;
                return true;
            }

            var choice = MultiButtonMsgDlg.Show(this,
                string.Format(PeptideSearchResources.RunPeptideSearchDlg_PrepareRun_A_spectral_library_already_exists_at___0___Overwrite_it__or_append_the_new_results_to_it_, docBlibPath),
                PeptideSearchResources.DiannSearchDlg_ImportDiannLibrary_Overwrite,
                PeptideSearchResources.DiannSearchDlg_ImportDiannLibrary_Append,
                true);
            if (choice == DialogResult.Cancel)
                return false;
            _overwriteDocumentLibrary = choice == DialogResult.Yes;
            return true;
        }

        /// <summary>
        /// Runs the search, then the steps after it, then applies the result to the document, all
        /// without asking the user anything. A search whose inputs have not changed since it last
        /// succeeded is not run again.
        /// </summary>
        private void StartRun()
        {
            _runRunning = true;
            RunSucceeded = null;
            btnNext.Enabled = false;
            btnCancel.Enabled = false;
            btnBack.Enabled = false;
            // A preset would change the engine and the inputs the run is using
            cbSettingsPreset.Enabled = false;
            btnSavePreset.Enabled = false;

            try
            {
                if (ImportPeptideSearch.SearchEngine is OspreySearchEngine ospreySearchEngine)
                {
                    if (OspreyPredictsLibrary && _libraryModelPageEntered)
                        LibraryModelControl.SaveUseGpuSetting();
                    ospreySearchEngine.Config = GetOspreyConfig();
                    OspreySearchSettings = new OspreySearchSettings(ospreySearchEngine.Config);
                }
                else
                {
                    OspreySearchSettings = null;
                }
                ImportFastaControl.UpdateDigestSettings();
                ImportPeptideSearch.DdaConverter = WorkflowType == Workflow.dia && ConverterSettingsControl.UseDiaUmpire
                    ? ConverterSettingsControl.GetDiaUmpireConverter()
                    : null;
                // Leaving the last page made the FASTA to search, except for feature detection, which needs none
                if (IsFeatureDetectionWorkflow)
                    _searchFastaPath = ImportFastaControl.FastaFile;
                ImportPeptideSearch.PrepareSearch(Document, BuildPepSearchLibControl.DdaSearchDataSources, _searchFastaPath,
                    CreateConverter);
                _runSearchFingerprint = GetSearchFingerprint();
            }
            catch (Exception x)
            {
                RunFailed(x);
                return;
            }

            if (_runSearchFingerprint == _searchFingerprint && _searchResultFilenames != null && _searchResultFilenames.All(File.Exists))
            {
                SearchControl.AddLogLine(PeptideSearchResources.RunPeptideSearchDlg_StartRun_The_search_settings_and_files_have_not_changed_since_the_last_search__using_its_results_);
                RunAfterSearch();
                return;
            }

            _searchFingerprint = null;
            _searchResultFilenames = null;
            SearchControl.SearchFinished -= SearchControlSearchFinished;
            SearchControl.SearchFinished -= SearchControlSearchStepFinished;
            if (ImportPeptideSearch.RemainingStepsInSearch > 1)
            {
                SearchControl.SearchFinished += SearchControlSearchStepFinished; // Two step search, e.g. Hardklor then Bullseye
            }
            else
            {
                SearchControl.SearchFinished += SearchControlSearchFinished;
            }
            SearchControl.RunSearch();
        }

        /// <summary>
        /// Makes the FASTA the search reads: the FASTA page's FASTA, with the peptides of the iRT standard
        /// chosen there that it lacks, so the search finds the peptides the library is calibrated with.
        /// Written beside the document, with a progress bar since a FASTA may be gigabytes, and asking
        /// before it replaces a file Skyline did not write. False when the user cancels.
        /// </summary>
        private bool PrepareSearchFasta()
        {
            string fastaPath = ImportFastaControl.FastaFile;
            _searchFastaPath = fastaPath;
            if (IsFeatureDetectionWorkflow || string.IsNullOrEmpty(fastaPath))
                return true;

            var standard = BuildPepSearchLibControl.IrtStandards;
            string defaultPath = Path.Combine(Path.GetDirectoryName(DocumentFilePath) ?? string.Empty,
                Path.GetFileNameWithoutExtension(fastaPath) + IRT_FASTA_SUFFIX + Path.GetExtension(fastaPath));
            string searchFastaPath = _renamedSearchFastaPaths.TryGetValue(defaultPath, out var renamedPath) ? renamedPath : defaultPath;
            byte[] entries = null;
            var searchFastaFile = RunPeptideSearchPipeline.SearchFastaFile.none;
            if (!PerformSearchFastaWork(monitor =>
                {
                    entries = RunPeptideSearchPipeline.GetSearchFastaEntries(fastaPath, standard, monitor);
                    if (entries != null)
                        searchFastaFile = RunPeptideSearchPipeline.GetSearchFastaFile(searchFastaPath, fastaPath, entries, monitor);
                }))
            {
                return false;
            }
            if (entries == null)
                return true; // The FASTA holds the standard's peptides already

            string writePath = searchFastaPath;
            if (searchFastaFile == RunPeptideSearchPipeline.SearchFastaFile.other)
            {
                writePath = AskSearchFastaPath(searchFastaPath, fastaPath);
                if (writePath == null)
                    return false;
                if (writePath != defaultPath)
                    _renamedSearchFastaPaths[defaultPath] = writePath;
            }
            if (searchFastaFile != RunPeptideSearchPipeline.SearchFastaFile.current &&
                !PerformSearchFastaWork(monitor => RunPeptideSearchPipeline.WriteSearchFasta(fastaPath, entries, writePath, monitor)))
            {
                return false;
            }
            _searchFastaPath = writePath;
            return true;
        }

        /// <summary>
        /// Works on the FASTA to search with a progress bar the user can cancel. False when the user
        /// cancels or the work fails, which is reported.
        /// </summary>
        private bool PerformSearchFastaWork(Action<IProgressMonitor> work)
        {
            using (var longWait = new LongWaitDlg())
            {
                longWait.Text = PeptideSearchResources.RunPeptideSearchDlg_PerformSearchFastaWork_Preparing_the_FASTA_to_search;
                try
                {
                    var status = longWait.PerformWork(this, 800, work);
                    if (status.IsCanceled)
                        return false;
                    if (status.IsError)
                    {
                        MessageDlg.ShowWithException(this, status.ErrorException.Message, status.ErrorException);
                        return false;
                    }
                }
                catch (Exception x)
                {
                    MessageDlg.ShowWithException(this, x.Message, x);
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Where to write the FASTA to search, when <paramref name="searchFastaPath"/> is a file Skyline did
        /// not write: there, replacing it, or under a name the user saves it as. Null when the user cancels.
        /// </summary>
        private string AskSearchFastaPath(string searchFastaPath, string fastaPath)
        {
            using (var dlg = new MultiButtonMsgDlg(
                       string.Format(PeptideSearchResources.RunPeptideSearchDlg_AskSearchFastaPath_The_file__0__already_exists__and_Skyline_did_not_write_it_, searchFastaPath),
                       PeptideSearchResources.RunPeptideSearchDlg_AskSearchFastaPath_Overwrite,
                       PeptideSearchResources.RunPeptideSearchDlg_AskSearchFastaPath_Rename, true))
            {
                switch (dlg.ShowDialog(this))
                {
                    case DialogResult.Yes:
                        return searchFastaPath;
                    case DialogResult.No:
                        break;
                    default:
                        return null;
                }
            }

            using (var saveDlg = new SaveFileDialog())
            {
                saveDlg.InitialDirectory = Path.GetDirectoryName(searchFastaPath);
                saveDlg.FileName = Path.GetFileName(searchFastaPath);
                saveDlg.OverwritePrompt = true;
                saveDlg.Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter(PeptideSearchResources.OspreyFastaControl_BrowseFasta_FASTA_files,
                    @".fasta", @".fa", @".faa"));
                if (saveDlg.ShowDialog(this) != DialogResult.OK)
                    return null;
                if (string.Equals(Path.GetFullPath(saveDlg.FileName), Path.GetFullPath(fastaPath), StringComparison.OrdinalIgnoreCase))
                {
                    MessageDlg.Show(this, string.Format(PeptideSearchResources.RunPeptideSearchDlg_AskSearchFastaPath_The_FASTA_to_search_cannot_replace__0___which_it_is_made_from_,
                        fastaPath));
                    return null;
                }
                return saveDlg.FileName;
            }
        }

        private const string IRT_FASTA_SUFFIX = @"-irt";

        private AbstractDdaConverter CreateConverter()
        {
            if (IsFeatureDetectionWorkflow)
                return ConverterSettingsControl.GetHardklorConverter();
            if (ImportPeptideSearch.IsDIASearch)
                return ConverterSettingsControl.GetDiaConverter();
            return ConverterSettingsControl.GetDdaConverter();
        }

        private void SearchControlSearchStepFinished(bool success)
        {
            if (success)
            {
                if (ImportPeptideSearch.RemainingStepsInSearch <= 1)
                {
                    SearchControl.SearchFinished -= SearchControlSearchStepFinished;
                    SearchControl.SearchFinished += SearchControlSearchFinished;
                    SearchControlSearchFinished(true);
                }
            }
            else
            {
                SearchControl.SearchFinished -= SearchControlSearchStepFinished;
                SearchControlSearchFinished(false);
            }
        }

        private void SearchControlSearchFinished(bool success)
        {
            SearchControl.SearchFinished -= SearchControlSearchFinished;
            if (!success || AcceptSearchResults?.Invoke() == false)
            {
                RunFinished(false);
                return;
            }

            _searchFingerprint = _runSearchFingerprint;
            // Distinct, since some engines write one result file for all the spectrum files. Kept for a
            // rerun that skips the search: the next PrepareSearch resets the engine to the unconverted files.
            var searchEngine = ImportPeptideSearch.SearchEngine;
            _searchResultFilenames = searchEngine.SpectrumFileNames
                .Select(f => searchEngine.GetSearchResultFilepath(f)).Distinct().ToArray();
            RunAfterSearch();
        }

        /// <summary>
        /// Builds the library from the search results, then adds the proteins (or the detected
        /// features), on a background thread that reports into the run page.
        /// </summary>
        private void RunAfterSearch()
        {
            ImportPeptideSearch.SearchFilenames = _searchResultFilenames;
            ImportPeptideSearch.CutoffScore = SearchSettingsControl.CutoffScore;

            var pipeline = new RunPeptideSearchPipeline(ImportPeptideSearch, LibraryManager, new RunPeptideSearchPipeline.Options
            {
                IsFeatureDetection = IsFeatureDetectionWorkflow,
                CutoffScore = SearchSettingsControl.CutoffScore,
                IncludeAmbiguousMatches = BuildPepSearchLibControl.IncludeAmbiguousMatches,
                OverwriteDocumentLibrary = _overwriteDocumentLibrary,
                SearchResultIsLibrary = ImportPeptideSearch.SearchEngine.SearchResultIsLibrary,
                IrtStandard = BuildPepSearchLibControl.IrtStandards,
                CirtPeptideCount = BuildPepSearchLibControl.CirtPeptideCount,
                RecalibrateIrtStandard = BuildPepSearchLibControl.RecalibrateIrtStandard,
                FastaPath = ImportFastaControl.FastaFile,
                FastaTargetsPath = ImportFastaControl.FastaImportTargetsFile,
                InsertPath = ImportFastaControl.InsertPath,
                QValueFilter = ImportFastaControl.QValueFilterControls.Filter,
                ParsimonySettings = ImportFastaControl.ParsimonySettings,
                RequirePrecursorTransition = ImportFastaControl.RequirePrecursorTransition
            });
            var document = Document;
            var documentPath = DocumentFilePath;
            // Protein association regroups every document peptide
            if (!IsFeatureDetectionWorkflow && document.PeptideGroups.Any(nodeGroup => nodeGroup.IsProtein))
                SearchControl.AddLogLine(EditUIResources.AssociateProteinsDlg_OnShown_Existing_protein_associations_will_be_discarded_);
            RunPeptideSearchPipeline.Result result = null;
            SearchControl.RunAfterSearch((monitor, cancellationToken) => result = pipeline.Run(document, documentPath, monitor, cancellationToken),
                success =>
                {
                    if (!success)
                    {
                        ReleaseLibrary(pipeline);
                        RunFinished(false);
                        return;
                    }
                    try
                    {
                        ApplyResult(result, pipeline);
                    }
                    catch (Exception x)
                    {
                        ReleaseLibrary(pipeline); // Does nothing once Skyline has the document with the new library
                        RunFailed(x);
                    }
                });
        }

        private void ReleaseLibrary(RunPeptideSearchPipeline pipeline)
        {
            var restoreError = pipeline.ReleaseLibrary();
            if (restoreError != null)
                SearchControl.AddLogLine(restoreError);
        }

        /// <summary>
        /// Commits the run's document to Skyline as one change and starts importing the results,
        /// then writes a summary of what was done into the run page's log.
        /// </summary>
        private void ApplyResult(RunPeptideSearchPipeline.Result result, RunPeptideSearchPipeline pipeline)
        {
            LastRunResult = result;
            if (IsFeatureDetectionWorkflow)
                Settings.Default.SpectralLibraryList = Settings.Default.SpectralLibraryList.ChangeAdd(result.LibrarySpec); // Won't displace the current document library
            else
                Settings.Default.SpectralLibraryList = Settings.Default.SpectralLibraryList.ChangeInsert(0, result.LibrarySpec);

            var docNew = result.Document;
            if (result.RetentionTimePredictor != null)
                ImportPeptideSearch.SaveRetentionTimePredictor(result.RetentionTimePredictor);

            var proteinAssociation = result.ProteinAssociation?.ProteinAssociation;
            if (proteinAssociation != null)
            {
                ImportFastaControl.AssociateProteinsSettings = new AssociateProteinsSettings(proteinAssociation, null, null);
                if (ImportFastaControl.ParsimonySettings.GeneLevelParsimony)
                    Settings.Default.ShowPeptidesDisplayMode = ProteinMetadataManager.ProteinDisplayMode.ByGene.ToString();
            }

            SetDocument(docNew, Document);
            if (IsFeatureDetectionWorkflow && !result.NoFeaturesDetected)
            {
                // Update UI for new content type
                GetModeUIHelper().ModeUI = Document.HasPeptides
                    ? SrmDocument.DOCUMENT_TYPE.mixed
                    : SrmDocument.DOCUMENT_TYPE.small_molecules;
            }

            ImportResults(SkylineResources.SkylineWindow_ShowRunPeptideSearchDlg_Run_Peptide_Search, _namedResults);
            // Only now does Skyline's document use the new library: until then a failure puts the old one back
            pipeline.KeepLibrary();
            string tunedModelWarning = (ImportPeptideSearch.SearchEngine as OspreySearchEngine)?.TunedModelWarning;
            ImportPeptideSearch.SearchEngine.Dispose();

            AddSummary(result);
            RunFinished(true);
            if (tunedModelWarning != null)
                MessageDlg.Show(this, tunedModelWarning);
        }

        private void AddSummary(RunPeptideSearchPipeline.Result result)
        {
            if (!string.IsNullOrEmpty(result.AmbiguousMatchesMessage))
                SearchControl.AddLogLine(result.AmbiguousMatchesMessage);
            SearchControl.AddLogLine(string.Format(PeptideSearchResources.RunPeptideSearchDlg_AddSummary_Built_the_spectral_library__0__,
                result.LibrarySpec.Name));
            if (result.IrtStandardChosen)
            {
                SearchControl.AddLogLine(string.Format(PeptideSearchResources.RunPeptideSearchDlg_AddSummary_Several_known_iRT_standards_matched_the_library__used__0___which_has_the_most_peptides_,
                    result.IrtStandard.Name));
            }
            if (result.IrtPeptideCount > 0)
            {
                // A standard made from library peptides (CiRT, or Auto with no known standard) has no name to show
                if (Equals(result.IrtStandard.Name, XmlNamedElement.NAME_INTERNAL))
                {
                    SearchControl.AddLogLine(string.Format(PeptideSearchResources.RunPeptideSearchDlg_AddSummary_Calibrated__0__library_peptides_to__1__standard_peptides_chosen_from_the_library_,
                        result.IrtPeptideCount, result.IrtStandard.Peptides.Count));
                }
                else
                {
                    SearchControl.AddLogLine(string.Format(PeptideSearchResources.RunPeptideSearchDlg_AddSummary_Calibrated__0__library_peptides_to_the_iRT_standard__1__,
                        result.IrtPeptideCount, result.IrtStandard.Name));
                }
            }
            if (result.NoFeaturesDetected)
                SearchControl.AddLogLine(PeptideSearchResources.ImportPeptideSearchDlg_AddDetectedFeaturesToDocument_No_features_detected);

            var mappingResults = result.ProteinAssociation?.ProteinAssociation?.FinalResults;
            if (mappingResults != null)
            {
                SearchControl.AddLogLine(string.Format(PeptideSearchResources.RunPeptideSearchDlg_AddSummary_Proteins___0__mapped___1__unmapped___2__in_the_document_,
                    mappingResults.ProteinsMapped, mappingResults.ProteinsUnmapped, mappingResults.FinalProteinCount));
                SearchControl.AddLogLine(string.Format(PeptideSearchResources.RunPeptideSearchDlg_AddSummary_Peptides___0__mapped___1__unmapped___2__in_the_document_,
                    mappingResults.PeptidesMapped, mappingResults.PeptidesUnmapped, mappingResults.FinalPeptideCount));
            }

            var document = Document;
            // Explains a protein count below the one mapped above
            var documentCountsFormat = result.ProteinAssociation?.IrtStandardProteinsRemoved > 0
                ? PeptideSearchResources.RunPeptideSearchDlg_AddSummary_After_dropping_proteins_in_the_iRT_standard__the_document_has__0__proteins___1__peptides___2__precursors_and__3__transitions_
                : PeptideSearchResources.RunPeptideSearchDlg_AddSummary_The_document_has__0__proteins___1__peptides___2__precursors_and__3__transitions_;
            SearchControl.AddLogLine(string.Format(documentCountsFormat,
                document.MoleculeGroupCount, document.MoleculeCount, document.MoleculeTransitionGroupCount, document.MoleculeTransitionCount));
            SearchControl.AddLogLine(_namedResults.Count == 1
                ? PeptideSearchResources.RunPeptideSearchDlg_AddSummary_Extracting_chromatograms_from_1_file_
                : string.Format(PeptideSearchResources.RunPeptideSearchDlg_AddSummary_Extracting_chromatograms_from__0__files_, _namedResults.Count));
            SearchControl.AddLogLine(PeptideSearchResources.RunPeptideSearchDlg_AddSummary_Click_Finish_to_close_this_wizard_);
        }

        private void RunFailed(Exception x)
        {
            SearchControl.AddLogLine(x.Message);
            ExceptionUtilUI.DisplayOrReportException(this, x);
            RunFinished(false);
        }

        private void RunFinished(bool success)
        {
            _runRunning = false;
            _runCompleted = success;
            RunSucceeded = success;
            btnNext.Enabled = success;
            // Once the document is applied there is nothing to go back to
            btnBack.Enabled = !success;
            btnCancel.Enabled = !success;
            cbSettingsPreset.Enabled = !success;
            UpdateButtons();
        }

        protected override void Finish()
        {
            // The run has already applied its document to Skyline
            CloseWizard(DialogResult.OK);
        }

        /// <summary>
        /// Everything the search reads, so a search can be skipped when the user runs again with the
        /// same inputs (e.g. after going back to change the chromatogram extraction settings).
        /// </summary>
        private string GetSearchFingerprint()
        {
            var settings = Document.Settings.PeptideSettings;
            var fastaFile = ImportFastaControl.FastaFile;
            var parts = new List<object>
            {
                WorkflowType,
                string.Join(@",", BuildPepSearchLibControl.DdaSearchDataSources.Select(f => f.ToString())),
                fastaFile,
                File.Exists(fastaFile) ? File.GetLastWriteTimeUtc(fastaFile).Ticks : 0,
                // With the iRT standard's peptides it lacks, written only when they change
                _searchFastaPath,
                File.Exists(_searchFastaPath) ? File.GetLastWriteTimeUtc(_searchFastaPath).Ticks : 0,
                // Definitions, not just names, which an edit can keep. The hash codes are of their values,
                // and the fingerprint is only compared within this wizard.
                settings.Enzyme.Name, settings.Enzyme.GetHashCode(),
                settings.DigestSettings.MaxMissedCleavages,
                string.Join(@",", settings.Modifications.StaticModifications.Concat(settings.Modifications.AllHeavyModifications)
                    .Select(mod => mod.Name + @":" + mod.GetHashCode())),
                ConverterSettingsControl.UseDiaUmpire,
                ConverterSettingsControl.IsGpf,
            };
            if (WorkflowType == Workflow.dia)
            {
                // The DIA converters read these from the full-scan page, which comes after the search settings
                var spectrumFilter = FullScanSettingsControl.FullScan.SpectrumClassFilter;
                parts.Add(GetIsolationSchemeXml(FullScanSettingsControl.IsolationScheme));
                parts.Add(spectrumFilter.IsEmpty ? string.Empty : spectrumFilter.ToFilterString());
            }
            if (ConverterSettingsControl.UseDiaUmpire)
            {
                parts.AddRange(new object[]
                {
                    ConverterSettingsControl.InstrumentPreset, ConverterSettingsControl.EstimateBackground,
                    SearchSettingsPreset.SerializeAdditionalSettings(ConverterSettingsControl.AdditionalSettings)
                });
            }
            if (IsFeatureDetectionWorkflow)
            {
                var hardklor = ImportPeptideSearch.SettingsHardklor;
                parts.AddRange(new object[]
                {
                    hardklor.Instrument, hardklor.Resolution, hardklor.MinIdotP, hardklor.SignalToNoise,
                    string.Join(@",", hardklor.Charges), hardklor.MinIntensityPPM, hardklor.RetentionTimeTolerance
                });
            }
            else if (ImportPeptideSearch.SearchEngine is OspreySearchEngine ospreySearchEngine)
            {
                // The command line, and the files it names that can change in place
                var config = ospreySearchEngine.GetRunConfig();
                parts.Add(OspreyHelpers.BuildCommandLine(config));
                parts.AddRange(config.TrainingInputs.Append(config.LibraryPath).Append(config.ModelPath)
                    .Select(f => f != null && File.Exists(f) ? File.GetLastWriteTimeUtc(f).Ticks : 0).Cast<object>());
            }
            else
            {
                parts.AddRange(new object[]
                {
                    SearchSettingsControl.SelectedSearchEngine,
                    SearchSettingsControl.PrecursorTolerance, SearchSettingsControl.FragmentTolerance,
                    SearchSettingsControl.FragmentIons, SearchSettingsControl.Ms2Analyzer,
                    SearchSettingsControl.MaxVariableMods, SearchSettingsControl.CutoffScore,
                    SearchSettingsPreset.SerializeAdditionalSettings(ImportPeptideSearch.SearchEngine?.AdditionalSettings)
                });
            }
            return string.Join(@"|", parts.Select(p => Convert.ToString(p, CultureInfo.InvariantCulture)));
        }

        private static string GetIsolationSchemeXml(IsolationScheme isolationScheme)
        {
            if (isolationScheme == null)
                return string.Empty;
            using var writer = new StringWriter(CultureInfo.InvariantCulture);
            new XmlSerializer(typeof(IsolationScheme)).Serialize(writer, isolationScheme);
            return writer.ToString();
        }

        #endregion

        protected override void UpdateButtons()
        {
            base.UpdateButtons();

            if (NextPageInWorkflow == Pages.dda_search_page)
                btnNext.Text = PeptideSearchResources.RunPeptideSearchDlg_UpdateButtons_Run;

            // Enable save button only once search settings have been configured
            if (btnSavePreset.Visible)
                btnSavePreset.Enabled = IsAtOrAfterPage(Pages.dda_search_settings_page) && !_runRunning;
        }

        protected override void BeforeImportResults()
        {
            UpdateFullScanSettingsForFeatureDetection(); // Tweak full scan filter values if needed
        }

        protected override void OnWizardClosing()
        {
            // Cancel and dispose DDA SearchEngine
            SearchControl?.Cancel();
            ImportPeptideSearch.SearchEngine?.Dispose();
        }

        // In feature detection, the MS1 resolution values we solicit from the user are for Hardklor's peak finding
        // purposes. This function translates those settings to be give the same tolerance sense to Skyline's chromatogram
        // extraction logic.
        private void UpdateFullScanSettingsForFeatureDetection()
        {
            if (!IsFeatureDetectionWorkflow)
            {
                return; // No need
            }

            var precursorRes = TransitionSettings.FullScan.PrecursorRes ?? 0;
            if (Equals(TransitionSettings.FullScan.PrecursorMassAnalyzer, FullScanMassAnalyzerType.qit))
            {
                precursorRes = precursorRes / 5000.0; // per Hardklor source code CHardklor2::CalcFWHM(double mz, double res, int iType)
            }
            var newFullScanSettings = Document.Settings.TransitionSettings.FullScan.ChangePrecursorResolution(
                TransitionSettings.FullScan.PrecursorMassAnalyzer, precursorRes,
                TransitionSettings.FullScan.PrecursorMassAnalyzer == FullScanMassAnalyzerType.orbitrap ||
                TransitionSettings.FullScan.PrecursorMassAnalyzer == FullScanMassAnalyzerType.ft_icr ?
                    FullScanSettingsControl.HARDKLOR_PRECURSOR_RES_MZ : null);
            var newTransitionSettings = Document.Settings.TransitionSettings.ChangeFullScan(newFullScanSettings);
            var docNew = Document.ChangeSettings(Document.Settings.ChangeTransitionSettings(newTransitionSettings));
            SetDocument(docNew, Document);
        }

        #region Settings Preset

        private void InitSettingsPresetControls()
        {
            _settingsPresetDriver = new SettingsListComboDriver<SearchSettingsPreset>(
                cbSettingsPreset,
                Settings.Default.SearchSettingsPresets,
                true);
            LoadPresetList(null);

            cbSettingsPreset.SelectedIndexChanged += cbSettingsPreset_SelectedIndexChanged;
            btnSavePreset.Click += btnSavePreset_Click;
            btnSavePreset.Enabled = false; // Enable once search settings page is reached
        }

        private static void EnsureDefaultPresets()
        {
            var presets = Settings.Default.SearchSettingsPresets;
            foreach (var defaultPreset in presets.GetDefaults())
            {
                if (!presets.Any(p => p.Name == defaultPreset.Name))
                    presets = presets.ChangeInsert(0, defaultPreset);
            }

            // Move in the presets the DIA-NN Search wizard saved, now that DIA-NN searches run here
            var diannPresets = Settings.Default.DiannSearchSettingsPresets;
            var diannDefaultNames = diannPresets.GetDefaults().Select(p => p.Name).ToHashSet();
            var savedDiannPresets = diannPresets.Where(p => !diannDefaultNames.Contains(p.Name)).ToList();
            foreach (var preset in savedDiannPresets)
            {
                // A preset of another engine may have the same name
                var presetsSoFar = presets;
                var name = Helpers.GetUniqueName(preset.Name, n => !presetsSoFar.Any(p => p.Name == n));
                presets = presets.ChangeAdd(name == preset.Name ? preset : (SearchSettingsPreset) preset.ChangeName(name));
                diannPresets = diannPresets.ChangeRemove(preset);
            }
            if (!ReferenceEquals(presets, Settings.Default.SearchSettingsPresets))
                Settings.Default.SearchSettingsPresets = presets;
            if (!ReferenceEquals(diannPresets, Settings.Default.DiannSearchSettingsPresets))
                Settings.Default.DiannSearchSettingsPresets = diannPresets;
        }

        private void LoadPresetList(string selectedName)
        {
            EnsureDefaultPresets();
            _suppressPresetWarning = true;
            try
            {
                _settingsPresetDriver.LoadList(selectedName);
            }
            finally
            {
                _suppressPresetWarning = false;
            }
        }

        private void cbSettingsPreset_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_settingsPresetDriver.SelectedIndexChangedEvent(sender, e))
            {
                LoadPresetList(_settingsPresetDriver.SelectedItem?.Name);
                return;
            }
            if (_restoringPresetSelection)
                return; // Showing the preset already applied, not applying one

            var preset = _settingsPresetDriver.SelectedItem;
            if (preset != null)
            {
                // Warn when changing preset on a page other than the first
                if (CurrentPage != Pages.spectra_page && !WarnAndConfirmPresetChange())
                {
                    RestorePresetSelection();
                    return;
                }
                ApplyPreset(preset);
            }
        }

        /// <summary>
        /// Shows the preset last applied again, after the user chose one that was not applied.
        /// </summary>
        private void RestorePresetSelection()
        {
            _restoringPresetSelection = true;
            try
            {
                LoadPresetList(_lastAppliedPreset?.Name);
            }
            finally
            {
                _restoringPresetSelection = false;
            }
        }

        private bool WarnAndConfirmPresetChange()
        {
            if (!Settings.Default.WarnOnPresetChange || _suppressPresetWarning)
                return true;

            using (var dlg = new WarnOnPresetChangeDlg())
            {
                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return false;

                if (dlg.DontShowAgain)
                    Settings.Default.WarnOnPresetChange = false;

                return true;
            }
        }

        /// <summary>
        /// Called by SearchSettingsControl when a params file is imported as a preset.
        /// </summary>
        public void AddImportedPreset(SearchSettingsPreset preset)
        {
            Settings.Default.SearchSettingsPresets = Settings.Default.SearchSettingsPresets.ChangeAdd(preset);
            LoadPresetList(preset.Name);
            ApplyPreset(preset);
        }

        private void ApplyPreset(SearchSettingsPreset preset)
        {
            // Checked before the preset changes anything. DIA-NN takes ppm tolerances only. The pages after
            // the first were set up for the workflow chosen there, which only the first page can change.
            string rejection = null;
            if (preset.SearchEngine == SearchEngine.DIANN &&
                (preset.PrecursorToleranceValue > 0 && preset.PrecursorToleranceUnit != MzTolerance.Units.ppm ||
                 preset.FragmentToleranceValue > 0 && preset.FragmentToleranceUnit != MzTolerance.Units.ppm))
            {
                rejection = PeptideSearchResources.SearchSettingsControl_ApplySearchSettingsPreset_DiaNN_requires_ppm_tolerances_;
            }
            else if (CurrentPage != Pages.spectra_page && preset.Workflow.HasValue && (Workflow) preset.Workflow.Value != WorkflowType)
            {
                rejection = PeptideSearchResources.RunPeptideSearchDlg_ApplyPreset_The_preset__0__is_for_a_different_workflow__Go_back_to_the_first_page_to_apply_it_;
            }
            if (rejection != null)
            {
                MessageDlg.Show(this, string.Format(rejection, preset.Name));
                RestorePresetSelection();
                return;
            }

            _lastAppliedPreset = preset;

            // The DIA Workflow page first, since MSFragger's engine is made for the spectra it chooses
            if (preset.DiaWorkflow != null)
                ConverterSettingsControl.ApplyDiaWorkflowPreset(preset.DiaWorkflow, preset.SearchEngine);

            // Apply search engine settings
            SearchSettingsControl?.ApplySearchSettingsPreset(preset);

            // On or past the DIA Workflow page, it shows the settings of the engine the preset chose
            if (WorkflowType == Workflow.dia && IsPageApplicable(Pages.converter_settings_page) &&
                IsAtOrAfterPage(Pages.converter_settings_page))
            {
                ConverterSettingsControl.ShowSettingsFor(SearchSettingsControl.SelectedSearchEngine, SearchSettingsControl.SelectedSearchEngineName);
                UpdateSearchedSpectra();
            }

            // Apply FASTA settings.
            //   null  -> preset doesn't touch FASTA (legacy preset without the attribute)
            //   ""    -> preset explicitly cleared FASTA
            //   path  -> preset specifies a FASTA to load
            if (preset.FastaFilePath == string.Empty)
                ImportFastaControl.ClearFastaContent();
            else if (!string.IsNullOrEmpty(preset.FastaFilePath))
                ImportFastaControl.SetFastaContent(preset.FastaFilePath, true);
            if (!string.IsNullOrEmpty(preset.EnzymeName))
            {
                var enzyme = Settings.Default.GetEnzymeByName(preset.EnzymeName);
                if (enzyme != null && enzyme.Name == preset.EnzymeName)
                    ImportFastaControl.Enzyme = enzyme;
                else
                {
                    // Enzyme not in current list; look it up from defaults
                    var defaultEnzyme = new EnzymeList().GetDefaults(0)
                        .FirstOrDefault(e => e.Name == preset.EnzymeName);
                    if (defaultEnzyme != null)
                    {
                        if (!Settings.Default.EnzymeList.ContainsKey(preset.EnzymeName))
                            Settings.Default.EnzymeList = Settings.Default.EnzymeList.ChangeAdd(defaultEnzyme);
                        ImportFastaControl.Enzyme = defaultEnzyme;
                    }
                }
            }
            ImportFastaControl.MaxMissedCleavages = preset.MaxMissedCleavages;

            // Apply modification settings immediately if we're on the mods page, otherwise the next time it is set up
            _modificationsPagePreset = null;
            if (CurrentPage == Pages.match_modifications_page)
                MatchModificationsControl.Initialize(Document, TakePresetForModificationsPage());

            // Apply workflow and IRT settings (a null workflow means the default, but only on the first
            // page: later, e.g. for a params file imported on the search settings page, it means no change)
            if (CurrentPage == Pages.spectra_page)
            {
                BuildPepSearchLibControl.WorkflowType = preset.Workflow.HasValue
                    ? (Workflow)preset.Workflow.Value
                    : Workflow.dda;
            }
            if (!string.IsNullOrEmpty(preset.IrtStandardName))
            {
                var irtStandard = IrtStandard.ALL.FirstOrDefault(s => s.Name == preset.IrtStandardName);
                if (irtStandard != null)
                    BuildPepSearchLibControl.IrtStandards = irtStandard;
            }
            else
            {
                BuildPepSearchLibControl.IrtStandards = IrtStandard.EMPTY;
            }
        }

        private void btnSavePreset_Click(object sender, EventArgs e)
        {
            var currentPreset = _settingsPresetDriver.SelectedItem;
            var isDefault = currentPreset != null &&
                            Settings.Default.SearchSettingsPresets.GetDefaults(0).Any(d => d.Name == currentPreset.Name);
            var suggestedName = currentPreset != null && !isDefault
                ? currentPreset.Name
                : SearchSettingsControl != null
                    ? $@"{SearchSettingsControl.SelectedSearchEngine} - "
                    : string.Empty;

            string name;
            using (var dlg = new PresetNameDlg(suggestedName))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return;
                name = dlg.PresetName;
            }

            if (string.IsNullOrWhiteSpace(name))
                return;

            var existingPreset = Settings.Default.SearchSettingsPresets.FirstOrDefault(w => w.Name == name);
            if (existingPreset != null)
            {
                var result = MessageDlg.Show(this,
                    string.Format(PeptideSearchResources.SearchSettingsControl_OverwriteSettingsPreset_A_settings_preset_named__0__already_exists__Do_you_want_to_replace_it_, name),
                    false, MessageBoxButtons.YesNo);
                if (result != DialogResult.Yes)
                    return;
                Settings.Default.SearchSettingsPresets = Settings.Default.SearchSettingsPresets.ChangeRemove(existingPreset);
            }

            var preset = BuildPresetFromCurrentSettings(name);
            Settings.Default.SearchSettingsPresets = Settings.Default.SearchSettingsPresets.ChangeAdd(preset);
            LoadPresetList(name);
        }

        private static MzTolerance GetToleranceSafe(Func<MzTolerance> getter)
        {
            try { return getter() ?? new MzTolerance(0, MzTolerance.Units.ppm); }
            catch (FormatException) { return new MzTolerance(0, MzTolerance.Units.ppm); }
        }

        private SearchSettingsPreset BuildPresetFromCurrentSettings(string name)
        {
            // Determine mod state based on context:
            // - The mods page is set up and shows the applied preset's mods (or no preset is applied):
            //   read directly from the listbox, which keeps what the user checked
            // - A preset applied since the mods page was set up: use the preset's mods, which the
            //   mods page checks the next time it is set up
            // - Otherwise: use document mods (reflects last UpdateModificationSettings)
            IEnumerable<StaticMod> structuralMods;
            IEnumerable<StaticMod> heavyMods;
            if (CurrentPage == Pages.match_modifications_page ||
                (MatchModificationsControl.MatchedModifications.Any() && ReferenceEquals(_lastAppliedPreset, _modificationsPagePreset)))
            {
                var checkedModNames = MatchModificationsControl?.CheckedModificationNames?.ToList() ?? new List<string>();
                structuralMods = checkedModNames
                    .Select(modName => Settings.Default.StaticModList.FirstOrDefault(m => m.Name == modName))
                    .Where(m => m != null);
                heavyMods = checkedModNames
                    .Select(modName => Settings.Default.HeavyModList.FirstOrDefault(m => m.Name == modName))
                    .Where(m => m != null);
            }
            else if (_lastAppliedPreset != null && _lastAppliedPreset.HasExplicitModifications)
            {
                structuralMods = _lastAppliedPreset.StructuralModifications;
                heavyMods = _lastAppliedPreset.HeavyModifications;
            }
            else
            {
                var docMods = Document.Settings.PeptideSettings.Modifications;
                structuralMods = docMods.StaticModifications;
                heavyMods = docMods.AllHeavyModifications;
            }

            return new SearchSettingsPreset(
                name,
                SearchSettingsControl?.SelectedSearchEngine ?? SearchEngine.MSAmanda,
                GetToleranceSafe(() => SearchSettingsControl?.PrecursorTolerance),
                GetToleranceSafe(() => SearchSettingsControl?.FragmentTolerance),
                SearchSettingsControl?.MaxVariableMods ?? 2,
                SearchSettingsControl?.FragmentIons,
                SearchSettingsControl?.Ms2Analyzer,
                SearchSettingsControl?.CutoffScore ?? 0.01,
                SearchSettingsPreset.SerializeAdditionalSettings(ImportPeptideSearch.SearchEngine?.AdditionalSettings),
                ImportFastaControl?.FastaFile,
                ImportFastaControl?.Enzyme?.Name,
                ImportFastaControl?.MaxMissedCleavages ?? 0,
                structuralModifications: structuralMods,
                heavyModifications: heavyMods,
                workflowType: (SearchWorkflowType)BuildPepSearchLibControl.WorkflowType,
                irtStandardName: BuildPepSearchLibControl.IrtStandards?.Name,
                hasExplicitModifications: true)
                .ChangeDiaWorkflow(GetDiaWorkflowPreset())
                .ChangeOspreySettings(SearchSettingsControl?.SelectedSearchEngine == SearchEngine.Osprey
                    ? SearchSettingsControl.OspreySettingsControl?.BuildPreset(name)
                    : null);
        }

        /// <summary>
        /// The DIA Workflow page, for a DIA search whose engine can go through DIA-Umpire; null otherwise.
        /// </summary>
        private DiaWorkflowPreset GetDiaWorkflowPreset()
        {
            var engine = SearchSettingsControl?.SelectedSearchEngine;
            if (WorkflowType != Workflow.dia || !engine.HasValue || ConverterSettingsControl.SearchesDiaDirectly(engine.Value))
                return null;
            return ConverterSettingsControl.GetDiaWorkflowPreset(engine.Value);
        }

        // Test helpers
        public bool SettingsPresetVisible => cbSettingsPreset?.Visible ?? false;

        public void SelectEditList()
        {
            for (int i = 0; i < cbSettingsPreset.Items.Count; i++)
            {
                if (cbSettingsPreset.Items[i].ToString() ==
                    Resources.SettingsListComboDriver_Edit_list)
                {
                    cbSettingsPreset.SelectedIndex = i;
                    return;
                }
            }
        }

        public string SelectedPresetName
        {
            get => _settingsPresetDriver?.SelectedItem?.Name;
            set
            {
                if (_settingsPresetDriver == null)
                    return;
                for (int i = 0; i < cbSettingsPreset.Items.Count; i++)
                {
                    if (cbSettingsPreset.Items[i].ToString() == value)
                    {
                        cbSettingsPreset.SelectedIndex = i;
                        return;
                    }
                }
                if (string.IsNullOrEmpty(value))
                    _settingsPresetDriver.LoadList(null);
            }
        }

        public IEnumerable<string> PresetNames => Settings.Default.SearchSettingsPresets.Select(w => w.Name);

        public void SaveSettingsPreset(string name)
        {
            var existingPreset = Settings.Default.SearchSettingsPresets.FirstOrDefault(w => w.Name == name);
            if (existingPreset != null)
                Settings.Default.SearchSettingsPresets = Settings.Default.SearchSettingsPresets.ChangeRemove(existingPreset);

            var preset = BuildPresetFromCurrentSettings(name);
            Settings.Default.SearchSettingsPresets = Settings.Default.SearchSettingsPresets.ChangeAdd(preset);
            LoadPresetList(name);
        }

        public void ImportSettingsPreset(string filePath, string presetName)
        {
            var existingPreset = Settings.Default.SearchSettingsPresets.FirstOrDefault(w => w.Name == presetName);
            if (existingPreset != null)
                Settings.Default.SearchSettingsPresets = Settings.Default.SearchSettingsPresets.ChangeRemove(existingPreset);

            var preset = SearchSettingsParamsFileParser.ImportFromFile(filePath, presetName);
            Settings.Default.SearchSettingsPresets = Settings.Default.SearchSettingsPresets.ChangeAdd(preset);
            LoadPresetList(presetName);
            ApplyPreset(preset);
        }

        public SearchSettingsPreset LastAppliedPreset => _lastAppliedPreset;

        #endregion
    }
}

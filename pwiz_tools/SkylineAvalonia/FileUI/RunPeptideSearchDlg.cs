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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Pwiz.Gui.Dialogs;
using pwiz.BiblioSpec;
using pwiz.Common.Chemistry;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Menus;
using pwiz.SkylineAvalonia.SettingsUI;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// File > Search > Run Peptide Search, as Skyline's RunPeptideSearchDlg: the files to search, the FASTA to search, the
/// modifications, the engine and its settings, for DIA spectra how the engine searches them, how the proteins are
/// imported, and the transition (DIA) and full-scan settings, then the run. The run searches, builds the document
/// library from what it found, adds the proteins and starts importing the results, without asking anything. Back
/// returns to a page before it, and a search whose inputs did not change is not run again. File > Search > Feature
/// Detection is the same wizard with Hardklor finding the features of MS1 spectra, which needs only the files and the
/// settings. The search's settings can be saved as a preset, to choose again. Osprey, which is not released, is not here.
/// </summary>
internal sealed class RunPeptideSearchDlg : PeptideSearchWizardDlg
{
    public enum Pages
    {
        spectra_page, import_fasta_page, match_modifications_page, dda_search_settings_page, converter_settings_page, protein_import_page,
        transition_settings_page, full_scan_settings_page, dda_search_page
    }

    private const string RUN_TEXT = "Run";
    private const string IRT_FASTA_SUFFIX = @"-irt";
    private const string ESTIMATE_BACKGROUND = @"EstimateBG";
    private static readonly SearchEngine[] DDA_SEARCH_ENGINES = { SearchEngine.MSAmanda, SearchEngine.MSGFPlus, SearchEngine.MSFragger, SearchEngine.Comet, SearchEngine.Tide };
    // DIA-NN searches DIA spectra itself, MSFragger does unless DIA-Umpire is asked for, and the rest search what DIA-Umpire makes of them
    private static readonly SearchEngine[] DIA_SEARCH_ENGINES = DDA_SEARCH_ENGINES.Append(SearchEngine.DIANN).ToArray();
    // The pages of feature detection, whose search settings depend on the full-scan settings
    private static readonly Pages[] FEATURE_DETECTION_PAGES = { Pages.spectra_page, Pages.full_scan_settings_page, Pages.dda_search_settings_page, Pages.dda_search_page };

    private const string EDIT_LIST = "<Edit list...>";
    private readonly ComboBox _presets = new() { Name = "cbSettingsPreset", Width = 150, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _savePreset = new() { Content = "_Save...", IsEnabled = false };
    private SearchSettingsPreset? _lastAppliedPreset;
    private bool _loadingPresets;

    private readonly Button _back = new() { Content = "< Back", MinWidth = 80, IsEnabled = false };
    private readonly Dictionary<Pages, Control> _pages = new();
    // The document as each page before the current one found it, which Back returns to
    private readonly Stack<SrmDocument> _documentsBefore = new();

    private readonly bool _isFeatureDetection;

    // Files to search page
    private readonly RadioButton _workflowDda = new() { Content = "DDA with MS1 filtering", GroupName = "Workflow", IsChecked = true };
    private readonly RadioButton _workflowDia = new() { Content = "DIA", GroupName = "Workflow" };
    private Workflow? _settingsWorkflow; // What the settings pages were made for
    private readonly ListBox _searchFilesList = new() { Height = 220, MinWidth = 440, SelectionMode = SelectionMode.Multiple };
    private MsDataFileUri[] _searchFiles = Array.Empty<MsDataFileUri>();
    private List<ImportPeptideSearch.FoundResultsFile> _resultsFiles = new();

    // FASTA page
    private readonly TextBox _fastaFile = new() { MinWidth = 420 };
    private readonly ComboBox _irtStandards = new() { MinWidth = 220 };

    // Modifications page
    private readonly CheckedListBox _modifications = new() { Height = 220, MinWidth = 520 };
    private List<TypedMod> _listedMods = new();

    // Search settings page
    private SearchEngine[] _searchEngines = DDA_SEARCH_ENGINES;
    private MsFraggerSearchEngine.DataType _engineDataType; // The spectra an MSFragger engine was made for
    private readonly ComboBox _searchEngine = new() { MinWidth = 160 };
    private readonly TextBox _ms1Tolerance = new() { Width = 80 };
    private readonly ComboBox _ms1ToleranceUnit = new() { MinWidth = 80 };
    private readonly TextBox _ms2Tolerance = new() { Width = 80 };
    private readonly ComboBox _ms2ToleranceUnit = new() { MinWidth = 80 };
    private readonly ComboBox _fragmentIons = new() { MinWidth = 160 };
    private readonly ComboBox _ms2Analyzer = new() { MinWidth = 160 };
    private readonly ComboBox _maxVariableMods = new() { MinWidth = 60, ItemsSource = Enumerable.Range(0, 11).ToList() };
    private readonly TextBlock _cutoffLabel = new();
    private readonly TextBox _cutoffScore = new() { Width = 80 };
    private readonly Button _additionalSettings = new() { Content = "A_dditional Settings..." };
    private readonly TextBlock _blurb = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 560 };

    // DIA workflow page
    private readonly TextBlock _diaDescription = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _useDiaUmpire = new() { Content = "Run DIA files through DIA-Umpire" };
    private readonly CheckBox _gasPhaseFractionation = new() { Content = "_Gas phase fractionation" };
    private readonly ComboBox _instrumentPreset = new() { MinWidth = 160, ItemsSource = Enum.GetValues<DiaUmpire.Config.InstrumentPreset>(), SelectedIndex = 0 };
    private readonly CheckBox _estimateBackground = new() { Content = "_Estimate background" };
    private readonly Button _diaUmpireAdditionalSettings = new() { Content = "A_dditional Settings..." };
    private readonly StackPanel _diaUmpireSettings = new() { Spacing = 8 };
    private bool _msFraggerUsesDiaUmpire; // MSFragger's choice, while another engine has the box checked
    // DIA-Umpire's settings which are not the instrument's defaults
    private Dictionary<string, AbstractDdaSearchEngine.Setting> _changedDiaUmpireSettings = new();

    // Feature detection's search settings page
    private readonly ComboBox _hardklorAnalyzer = new()
    {
        MinWidth = 120, ItemsSource = TransitionFullScan.MASS_ANALYZERS.Skip(1).ToList(), Name = "comboPrecursorAnalyzerType",
    };
    private readonly TextBlock _hardklorResLabel = new();
    private readonly TextBox _hardklorRes = new() { Width = 90 };
    private readonly TextBox _minIdotP = new() { Width = 80 };
    private readonly TextBox _signalToNoise = new() { Width = 80 };
    private readonly TextBox _minIntensityPpm = new() { Width = 80 };

    // Protein import page
    private ProteinAssociationOptionsControl? _proteinOptions;
    private readonly CheckBox _includeAmbiguousMatches = new() { Content = "Include ambiguous matches" };

    // Search page
    private readonly TextBox _log = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Name = "txtSearchProgress" };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Height = 16 };
    private readonly Button _cancelSearch = new() { Content = "Cancel Search", IsEnabled = false };
    private readonly CheckBox _showTimestamps = new() { Content = "Show timestamps" };
    private readonly List<(DateTime Time, string Text)> _logLines = new();
    private CancellationTokenSource? _cancellation; // Set while the run is in progress
    private bool _runCompleted;
    private string? _searchFastaPath;
    private bool _overwriteDocumentLibrary;
    private string? _searchFingerprint; // What the last search which succeeded read
    private string[]? _searchResultFilenames;

    public RunPeptideSearchDlg(MainWindow mainWindow, ResultsMemoryDocumentContainer container, string documentPath,
        bool isFeatureDetection = false, SearchEngine? directDiaSearchEngine = null)
        : base(mainWindow, container, documentPath, isFeatureDetection ? "Feature Detection" : "Run Peptide Search")
    {
        _isFeatureDetection = isFeatureDetection;
        _importPeptideSearch.IsFeatureDetection = isFeatureDetection;
        _importPeptideSearch.IsDDASearch = !isFeatureDetection;
        _workflowDia.IsChecked = directDiaSearchEngine.HasValue;
        _back.Click += (_, _) => PreviousPage();
        _buttons.Children.Insert(0, _back);
        if (!isFeatureDetection)
        {
            _buttons.Children.Insert(0, new TextBlock { Text = "Preset:", VerticalAlignment = VerticalAlignment.Center });
            _buttons.Children.Insert(1, _presets);
            _savePreset.Margin = new Thickness(0, 0, 20, 0);
            _buttons.Children.Insert(2, _savePreset);
            LoadPresets(null);
            _presets.SelectionChanged += async (_, _) => await ChoosePreset();
            _savePreset.Click += async (_, _) => await SavePreset();
        }
        _irtStandards.ItemsSource = Settings.Default.IrtStandardList.ToList();
        _irtStandards.SelectedItem = Settings.Default.IrtStandardList.FirstOrDefault(standard => standard.IsEmpty);

        // The first engine's name, before any is chosen
        _searchEngine.SelectionChanged += (_, _) => InitializeEngine();
        _maxVariableMods.SelectedItem = _document.Settings.PeptideSettings.Modifications.MaxVariableMods;
        if (isFeatureDetection)
            InitializeFeatureDetection();
        else
            LoadEngineChoices(directDiaSearchEngine);
        // As SearchSettingsControl.txtMS1Tolerance_LostFocus
        _ms1Tolerance.LostFocus += (_, _) => GuessUnit(_ms1Tolerance, _ms1ToleranceUnit);
        _ms2Tolerance.LostFocus += (_, _) => GuessUnit(_ms2Tolerance, _ms2ToleranceUnit);
        _additionalSettings.Click += (_, _) => _ = new KeyValueGridDlg("Additional Settings", _importPeptideSearch.SearchEngine.AdditionalSettings.Values).ShowDialog(this);

        _useDiaUmpire.IsCheckedChanged += (_, _) =>
        {
            // Only MSFragger offers the choice
            if (SelectedSearchEngine == SearchEngine.MSFragger)
                _msFraggerUsesDiaUmpire = _useDiaUmpire.IsChecked == true;
            UpdateConverterControls();
        };
        _diaUmpireAdditionalSettings.Click += async (_, _) => await ShowDiaUmpireSettings();
        _hardklorAnalyzer.SelectionChanged += (_, _) => UpdateHardklorResolution();

        _cancelSearch.Click += (_, _) => _cancellation?.Cancel();
        _showTimestamps.IsCheckedChanged += (_, _) => ShowLog();
        Closing += ConfirmCancelRun;
        Closed += (_, _) => _importPeptideSearch.SearchEngine?.Dispose();
        ShowPage(Pages.spectra_page);
    }

    public Pages CurrentPage { get; private set; }

    protected override Workflow WorkflowType => _isFeatureDetection ? Workflow.feature_detection : _workflowDia.IsChecked == true ? Workflow.dia : Workflow.dda;

    private bool IsDia => WorkflowType == Workflow.dia;

    /// <summary>The pages of the workflow chosen, in order.</summary>
    private List<Pages> WizardPages => _isFeatureDetection ? FEATURE_DETECTION_PAGES.ToList() : Enum.GetValues<Pages>().Where(IsPageShown).ToList();

    private bool IsPageShown(Pages page) => page switch
    {
        // DIA-NN has nothing to ask about how it searches DIA spectra
        Pages.converter_settings_page => IsDia && SelectedSearchEngine != SearchEngine.DIANN,
        Pages.transition_settings_page => IsDia,
        _ => true,
    };

    private Pages GetPage(int offset) => WizardPages[WizardPages.IndexOf(CurrentPage) + offset];

    private SearchEngine SelectedSearchEngine => _isFeatureDetection ? SearchEngine.Hardklor : _searchEngines[Math.Max(0, _searchEngine.SelectedIndex)];

    private static string EngineDisplayName(SearchEngine engine) => engine switch
    {
        SearchEngine.MSAmanda => "MS Amanda",
        SearchEngine.MSGFPlus => "MS-GF+",
        SearchEngine.DIANN => "DIA-NN",
        _ => engine.ToString(),
    };

    #region Pages

    private void ShowPage(Pages page)
    {
        CurrentPage = page;
        var content = GetPageContent(page);
        _pageTitle.Text = page switch
        {
            Pages.spectra_page => "Select Files to Search",
            Pages.import_fasta_page => "Select FASTA to Search",
            Pages.match_modifications_page => "Add Modifications",
            Pages.dda_search_settings_page => "Search Settings",
            Pages.converter_settings_page => "DIA Workflow",
            Pages.protein_import_page => "Configure Protein Import Settings",
            Pages.transition_settings_page => "Configure Transition Settings",
            Pages.full_scan_settings_page => "Configure Full-Scan Chromatogram Extraction",
            _ => _isFeatureDetection ? "Feature Detection" : IsDia ? "DIA Search" : "DDA Search",
        };
        if (page == Pages.converter_settings_page)
            UpdateConverterControls();
        if (page == Pages.dda_search_settings_page && _isFeatureDetection)
            UpdateHardklorAnalyzer();
        _pageHost.Content = content;
        UpdateButtons();
    }

    private Control GetPageContent(Pages page)
    {
        if (!_pages.TryGetValue(page, out var content))
        {
            content = _pages[page] = page switch
            {
                Pages.spectra_page => CreateSpectraPage(),
                Pages.import_fasta_page => CreateFastaPage(),
                Pages.match_modifications_page => CreateModificationsPage(),
                Pages.dda_search_settings_page => _isFeatureDetection ? CreateFeatureDetectionPage() : CreateSearchSettingsPage(),
                Pages.converter_settings_page => CreateConverterSettingsPage(),
                Pages.transition_settings_page => CreateTransitionSettingsPage(),
                Pages.protein_import_page => CreateProteinImportPage(),
                Pages.full_scan_settings_page => CreateFullScanPage(),
                _ => CreateSearchPage(),
            };
        }
        return content;
    }

    private void UpdateButtons()
    {
        bool running = _cancellation != null;
        _presets.IsEnabled = !running && !_runCompleted;
        _savePreset.IsEnabled = _presets.IsEnabled && CurrentPage >= Pages.dda_search_settings_page;
        _next.Content = CurrentPage == Pages.dda_search_page ? FINISH_TEXT : GetPage(1) == Pages.dda_search_page ? RUN_TEXT : NEXT_TEXT;
        _next.IsEnabled = CurrentPage switch
        {
            Pages.spectra_page => _searchFiles.Length > 0,
            Pages.dda_search_page => _runCompleted,
            _ => true,
        };
        // Once the document has the results there is nothing to go back to
        _back.IsEnabled = CurrentPage != Pages.spectra_page && !running && !_runCompleted;
        _cancelSearch.IsEnabled = running;
        _progress.IsVisible = running || _runCompleted;
    }

    private void PreviousPage()
    {
        _document = _documentsBefore.Pop();
        ShowPage(GetPage(-1));
    }

    private void ShowNextPage(SrmDocument documentBefore)
    {
        _documentsBefore.Push(documentBefore);
        ShowPage(GetPage(1));
    }

    protected override async void NextPage()
    {
        if (CurrentPage == Pages.dda_search_page)
        {
            Close();
            return;
        }
        var documentBefore = _document;
        _next.IsEnabled = false;
        try
        {
            if (await LeavePage())
            {
                ShowNextPage(documentBefore);
                if (CurrentPage == Pages.dda_search_page)
                    await Run();
                return;
            }
        }
        catch (Exception x)
        {
            _ = MessageDlg.Show(this, x.Message);
        }
        // Still on the page, so with the document it began with
        _document = documentBefore;
        UpdateButtons();
    }

    /// <summary>Takes the page's choices; false keeps the user on the page, having said why.</summary>
    private async Task<bool> LeavePage()
    {
        switch (CurrentPage)
        {
            case Pages.spectra_page:
                await NameResultsFiles();
                InitializeSettingsPages();
                return true;
            case Pages.import_fasta_page:
                if (!File.Exists(FastaPath))
                    return ShowError("A FASTA file is required for the search.", _fastaFile);
                _document = UpdateDigestSettings(_document);
                return true;
            case Pages.match_modifications_page:
                UpdateModificationSettings();
                return true;
            case Pages.dda_search_settings_page:
                return _isFeatureDetection ? SaveFeatureDetectionSettings() : await SaveSearchSettings();
            case Pages.converter_settings_page:
                return await SaveConverterSettings();
            case Pages.transition_settings_page:
                return UpdateTransitionSettings();
            case Pages.protein_import_page:
                return _proteinOptions!.GetSettings(this) != null;
            case Pages.full_scan_settings_page:
                if (_isFeatureDetection)
                    return UpdateFullScanSettings();
                // The modifications may have changed since the search settings page gave them to the engine
                SetEngineModifications();
                return UpdateFullScanSettings() && HasIsolationWindows() && await PrepareSearchFasta() && await AskOverwriteDocumentLibrary();
            default:
                return false;
        }
    }

    #endregion

    #region Settings presets

    /// <summary>As RunPeptideSearchDlg.LoadPresetList: the saved presets, always with Skyline's own among them.</summary>
    private void LoadPresets(string? selected)
    {
        var presets = Settings.Default.SearchSettingsPresets;
        foreach (var defaultPreset in presets.GetDefaults().Where(preset => !presets.ContainsKey(preset.Name)).Reverse().ToList())
            presets = presets.ChangeInsert(0, defaultPreset);
        Settings.Default.SearchSettingsPresets = presets;
        _loadingPresets = true;
        try
        {
            _presets.ItemsSource = presets.Select(preset => preset.Name).Append(EDIT_LIST).ToList();
            _presets.SelectedItem = selected;
        }
        finally
        {
            _loadingPresets = false;
        }
    }

    private async Task ChoosePreset()
    {
        if (_loadingPresets || _presets.SelectedItem is not string name)
            return;
        if (name == EDIT_LIST)
        {
            var list = Settings.Default.SearchSettingsPresets;
            var dlg = new EditListDlg<SettingsListBase<SearchSettingsPreset>, SearchSettingsPreset>(list);
            if (await dlg.ShowDialog<IReadOnlyList<SearchSettingsPreset>?>(this) is { } presets)
                Settings.Default.SearchSettingsPresets = new SearchSettingsPresetList().ChangeAddRange(presets);
            LoadPresets(_lastAppliedPreset?.Name);
            return;
        }
        if (CurrentPage != Pages.spectra_page && Settings.Default.WarnOnPresetChange && !await MultiButtonMsgDlg.ShowOkCancel(this,
                "Changing the preset will replace the settings chosen on every page of this wizard. Do you want to continue?"))
            LoadPresets(_lastAppliedPreset?.Name);
        else
            await ApplyPreset(Settings.Default.SearchSettingsPresets[name]);
    }

    /// <summary>As RunPeptideSearchDlg.ApplyPreset: sets every page as the preset has it, unless it is not for this search.</summary>
    private async Task ApplyPreset(SearchSettingsPreset preset)
    {
        string? rejection = null;
        if (!DIA_SEARCH_ENGINES.Contains(preset.SearchEngine))
            rejection = "The preset {0} is for a search engine which is not offered here.";
        else if (preset.SearchEngine == SearchEngine.DIANN && (preset.PrecursorToleranceValue > 0 && preset.PrecursorToleranceUnit != MzTolerance.Units.ppm ||
                                                              preset.FragmentToleranceValue > 0 && preset.FragmentToleranceUnit != MzTolerance.Units.ppm))
            rejection = "DIA-NN requires ppm tolerances, so the preset {0} cannot be applied.";
        else if (CurrentPage != Pages.spectra_page && preset.Workflow is { } workflow && (Workflow)workflow != WorkflowType)
            rejection = "The preset {0} is for a different workflow. Go back to the first page to apply it.";
        if (rejection != null)
        {
            await MessageDlg.Show(this, string.Format(CultureInfo.CurrentCulture, rejection, preset.Name));
            LoadPresets(_lastAppliedPreset?.Name);
            return;
        }
        _lastAppliedPreset = preset;
        if (CurrentPage == Pages.spectra_page)
        {
            _workflowDia.IsChecked = preset.Workflow == SearchWorkflowType.dia;
            _workflowDda.IsChecked = _workflowDia.IsChecked != true;
        }
        // Before the engine, since MSFragger's is made for the spectra it searches
        if (preset.DiaWorkflow != null)
            ApplyDiaWorkflow(preset.DiaWorkflow, preset.SearchEngine);
        ApplySearchSettings(preset);
        if (CurrentPage == Pages.converter_settings_page)
            UpdateConverterControls();
        ApplyDigestSettings(preset);
        ApplyModifications(preset);
        _irtStandards.SelectedItem = Settings.Default.IrtStandardList.FirstOrDefault(standard => standard.Name == preset.IrtStandardName) ??
                                     Settings.Default.IrtStandardList.FirstOrDefault(standard => standard.IsEmpty);
        // Its engine may have a page which the one before did not, or lack one
        UpdateButtons();
    }

    // As SearchSettingsControl.ApplyPresetSettings
    private void ApplySearchSettings(SearchSettingsPreset preset)
    {
        LoadEngineChoices(null);
        int index = Array.IndexOf(_searchEngines, preset.SearchEngine);
        if (index < 0)
            return;
        if (index != _searchEngine.SelectedIndex)
            _searchEngine.SelectedIndex = index;
        else
            InitializeEngine();
        var engine = _importPeptideSearch.SearchEngine;
        ApplyTolerance(_ms1Tolerance, _ms1ToleranceUnit, engine.PrecursorIonToleranceUnitTypes, preset.PrecursorTolerance);
        if (_ms2Tolerance.IsEnabled)
            ApplyTolerance(_ms2Tolerance, _ms2ToleranceUnit, engine.FragmentIonToleranceUnitTypes, preset.FragmentTolerance);
        _maxVariableMods.SelectedItem = preset.MaxVariableMods;
        if (engine.FragmentIons.Contains(preset.FragmentIons))
            _fragmentIons.SelectedItem = preset.FragmentIons;
        if (engine.Ms2Analyzers.Contains(preset.Ms2Analyzer))
            _ms2Analyzer.SelectedItem = preset.Ms2Analyzer;
        CutoffScore = preset.CutoffScore;
        preset.ApplyAdditionalSettings(engine);
    }

    // A tolerance of zero leaves the choice to the user, or to DIA-NN
    private void ApplyTolerance(TextBox textBox, ComboBox unit, AbstractDdaSearchEngine.MzToleranceUnits[] units, MzTolerance tolerance)
    {
        textBox.Text = tolerance.Value > 0 || SelectedSearchEngine == SearchEngine.DIANN ? tolerance.Value.ToString(CultureInfo.CurrentCulture) : string.Empty;
        int index = units.IndexOf(choice => choice.Unit == tolerance.Unit);
        if (index >= 0)
            unit.SelectedIndex = index;
    }

    // As ConverterSettingsControl.ApplyDiaWorkflowPreset
    private void ApplyDiaWorkflow(DiaWorkflowPreset preset, SearchEngine engine)
    {
        _gasPhaseFractionation.IsChecked = preset.IsGpf;
        if (engine == SearchEngine.MSFragger)
            _msFraggerUsesDiaUmpire = preset.UseDiaUmpire;
        if (!preset.UseDiaUmpire)
            return;
        _instrumentPreset.SelectedIndex = (int)preset.InstrumentPreset;
        _estimateBackground.IsChecked = preset.EstimateBackground;
        var settings = DiaUmpireDdaConverter.GetDefaultSettings(preset.InstrumentPreset);
        _changedDiaUmpireSettings.Clear();
        foreach (var changedSetting in preset.DiaUmpireSettings)
        {
            if (changedSetting.Key == null || !settings.TryGetValue(changedSetting.Key, out var setting))
                continue;
            try
            {
                setting.Value = SearchSettingsPreset.ParseSettingValue(changedSetting.Value, setting.DefaultValue);
            }
            catch (ArgumentException)
            {
                continue; // Not a value DIA-Umpire takes
            }
            if (!setting.IsDefault)
                _changedDiaUmpireSettings[changedSetting.Key] = setting;
        }
    }

    private void ApplyDigestSettings(SearchSettingsPreset preset)
    {
        GetPageContent(Pages.import_fasta_page);
        // A preset without a FASTA file leaves the one chosen, unless it was saved with none
        if (preset.FastaFilePath != null)
            _fastaFile.Text = preset.FastaFilePath;
        _maxMissedCleavages.SelectedItem = preset.MaxMissedCleavages;
        if (string.IsNullOrEmpty(preset.EnzymeName))
            return;
        var enzyme = Settings.Default.EnzymeList.FirstOrDefault(e => e.Name == preset.EnzymeName);
        if (enzyme == null)
        {
            enzyme = new EnzymeList().GetDefaults(0).FirstOrDefault(e => e.Name == preset.EnzymeName);
            if (enzyme == null)
                return;
            Settings.Default.EnzymeList = Settings.Default.EnzymeList.ChangeAdd(enzyme);
        }
        if (!_enzyme.Items.Contains(enzyme.GetKey()))
            _enzyme.ItemsSource = _enzyme.Items.OfType<string>().Append(enzyme.GetKey()).ToList();
        _enzyme.SelectedItem = enzyme.GetKey();
    }

    // As MatchModificationsControl.Initialize with a preset: checks the preset's, or leaves those checked when it lists none
    private void ApplyModifications(SearchSettingsPreset preset)
    {
        GetPageContent(Pages.match_modifications_page);
        if (!preset.HasExplicitModifications)
            return;
        foreach (var mod in preset.StructuralModifications.Where(mod => !Settings.Default.StaticModList.ContainsKey(mod.Name)))
            Settings.Default.StaticModList = Settings.Default.StaticModList.ChangeAdd(mod);
        foreach (var mod in preset.HeavyModifications.Where(mod => !Settings.Default.HeavyModList.ContainsKey(mod.Name)))
            Settings.Default.HeavyModList = Settings.Default.HeavyModList.ChangeAdd(mod);
        FillModifications(preset.StructuralModifications.Select(mod => new TypedMod(Settings.Default.StaticModList[mod.Name], false))
            .Concat(preset.HeavyModifications.Select(mod => new TypedMod(Settings.Default.HeavyModList[mod.Name], true))));
    }

    private async Task SavePreset()
    {
        // Skyline's own presets are not suggested to be replaced
        var selected = _presets.SelectedItem as string;
        bool isDefault = selected != null && Settings.Default.SearchSettingsPresets.GetDefaults(0).Any(preset => preset.Name == selected);
        string suggestedName = selected != null && !isDefault ? selected : EngineDisplayName(SelectedSearchEngine) + @" - ";
        var name = (await new PresetNameDlg(suggestedName).ShowDialog<string?>(this))?.Trim();
        if (string.IsNullOrEmpty(name) || !await ConfirmReplacePreset(name))
            return;
        Settings.Default.SearchSettingsPresets = ReplacePreset(CreatePreset(name));
        LoadPresets(name);
    }

    private async Task<bool> ConfirmReplacePreset(string name)
    {
        return !Settings.Default.SearchSettingsPresets.ContainsKey(name) || await MultiButtonMsgDlg.ShowYesNo(this, string.Format(CultureInfo.CurrentCulture,
            "A settings preset named '{0}' already exists. Do you want to replace it?", name));
    }

    private static SearchSettingsPresetList ReplacePreset(SearchSettingsPreset preset)
    {
        var presets = Settings.Default.SearchSettingsPresets;
        if (presets.ContainsKey(preset.Name))
            presets = presets.ChangeRemove(presets[preset.Name]);
        return presets.ChangeAdd(preset);
    }

    // As RunPeptideSearchDlg.BuildPresetFromCurrentSettings
    private SearchSettingsPreset CreatePreset(string name)
    {
        var engine = _importPeptideSearch.SearchEngine;
        double.TryParse(_ms1Tolerance.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double ms1Tolerance);
        double.TryParse(_ms2Tolerance.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double ms2Tolerance);
        var checkedMods = CheckedMods.ToList();
        var preset = new SearchSettingsPreset(name, SelectedSearchEngine,
            GetTolerance(ms1Tolerance, _ms1ToleranceUnit, engine.PrecursorIonToleranceUnitTypes, MzTolerance.Units.ppm),
            GetTolerance(ms2Tolerance, _ms2ToleranceUnit, engine.FragmentIonToleranceUnitTypes, MzTolerance.Units.ppm),
            _maxVariableMods.SelectedItem as int? ?? 0, _fragmentIons.SelectedItem as string, _ms2Analyzer.SelectedItem as string, CutoffScore,
            SearchSettingsPreset.SerializeAdditionalSettings(engine.AdditionalSettings), FastaPath, _enzyme.SelectedItem is string enzymeKey
                ? Settings.Default.EnzymeList.FirstOrDefault(enzyme => enzyme.GetKey() == enzymeKey)?.Name : null,
            _maxMissedCleavages.SelectedItem as int? ?? 0,
            structuralModifications: checkedMods.Where(mod => !mod.IsHeavy).Select(mod => mod.Mod),
            heavyModifications: checkedMods.Where(mod => mod.IsHeavy).Select(mod => mod.Mod),
            workflowType: (SearchWorkflowType)WorkflowType, irtStandardName: IrtStandard.Name, hasExplicitModifications: true);
        if (!IsDia || SelectedSearchEngine == SearchEngine.DIANN)
            return preset;
        return preset.ChangeDiaWorkflow(new DiaWorkflowPreset(UseDiaUmpire, _gasPhaseFractionation.IsChecked == true, InstrumentPreset,
            _estimateBackground.IsChecked == true, _changedDiaUmpireSettings.Values.Select(setting => new KeyValuePair<string, string>(setting.Name,
                Convert.ToString(setting.Value, CultureInfo.InvariantCulture)!))));
    }

    /// <summary>As SearchSettingsControl.btnImportSettings_Click: a preset from an engine's own settings file.</summary>
    private async Task ImportSettings()
    {
        var path = await FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Title = "Import settings from params file",
            Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter("Params files", @".params", @".cfg")),
        });
        if (path == null)
            return;
        try
        {
            var preset = SearchSettingsParamsFileParser.ImportFromFile(path, Path.GetFileNameWithoutExtension(path));
            if (!await ConfirmReplacePreset(preset.Name))
                return;
            Settings.Default.SearchSettingsPresets = ReplacePreset(preset);
            LoadPresets(preset.Name);
            await ApplyPreset(preset);
        }
        catch (Exception x)
        {
            await MessageDlg.Show(this, TextUtil.LineSeparate("Failed to import settings from params file.", x.Message));
        }
    }

    #endregion

    #region Files to search page

    private Control CreateSpectraPage()
    {
        var addFiles = new Button { Content = "_Add Files...", HorizontalAlignment = HorizontalAlignment.Stretch };
        addFiles.Click += (_, _) => AddFiles();
        var removeFiles = new Button { Content = "_Remove Files", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false };
        removeFiles.Click += (_, _) =>
        {
            var selected = _searchFilesList.Selection.SelectedIndexes.ToHashSet();
            SetSearchFiles(_searchFiles.Where((_, i) => !selected.Contains(i)).ToArray());
        };
        _searchFilesList.SelectionChanged += (_, _) => removeFiles.IsEnabled = _searchFilesList.SelectedItems?.Count > 0;
        var buttons = new StackPanel { Spacing = 6 };
        buttons.Children.Add(addFiles);
        buttons.Children.Add(removeFiles);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(_searchFilesList);
        row.Children.Add(buttons);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        panel.Children.Add(Field("Files to search:", row));
        if (!_isFeatureDetection)
        {
            var workflows = new StackPanel { Spacing = 2 };
            workflows.Children.Add(_workflowDda);
            workflows.Children.Add(_workflowDia);
            panel.Children.Add(Field("Workflow", workflows));
        }
        return panel;
    }

    /// <summary>
    /// The engines and the settings pages for the workflow chosen on the first page, begun again only when it changed.
    /// </summary>
    private void InitializeSettingsPages()
    {
        if (_settingsWorkflow == WorkflowType)
            return;
        _settingsWorkflow = WorkflowType;
        foreach (var page in new[] { Pages.transition_settings_page, Pages.full_scan_settings_page, Pages.protein_import_page })
        {
            if (_pages.Remove(page, out var content))
                Detach(content);
        }
        if (!_isFeatureDetection)
            LoadEngineChoices(null);
        InitializeTransitionSettings();
        InitializeFullScanSettings();
    }

    /// <summary>Takes the controls out of a page, so that a new page can have them.</summary>
    private static void Detach(Control control)
    {
        if (control is not Panel panel)
            return;
        foreach (var child in panel.Children)
            Detach(child);
        panel.Children.Clear();
    }

    private void AddFiles()
    {
        new OpenDataSourceDialog(Path.GetDirectoryName(_documentPath)) { Title = "Select Files to Search" }
            .ShowDialog<MsDataFileUri[]?>(this).ContinueWith(task =>
            {
                if (task.Result is { Length: > 0 } dataSources)
                    SetSearchFiles(_searchFiles.Union(dataSources).ToArray());
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void SetSearchFiles(MsDataFileUri[] files)
    {
        _searchFiles = files;
        _searchFilesList.ItemsSource = files.Select(file => file.GetFileName()).ToList();
        UpdateButtons();
    }

    // As RunPeptideSearchDlg.LeaveSpectraPage: the replicates are named after the files
    private async Task NameResultsFiles()
    {
        var names = Helpers.EnsureUniqueNames(_searchFiles.Select(file => file.GetFileNameWithoutExtension()).ToList());
        var rename = await AskRemovePrefix(names.ToArray());
        _resultsFiles = names.Select((name, i) => new ImportPeptideSearch.FoundResultsFile(rename == null ? name : rename(name), _searchFiles[i].ToString())).ToList();
    }

    #endregion

    #region FASTA page

    private string FastaPath => _fastaFile.Text?.Trim() ?? string.Empty;

    private IrtStandard IrtStandard => _irtStandards.SelectedItem as IrtStandard ?? IrtStandard.EMPTY;

    private Control CreateFastaPage()
    {
        var browse = new Button { Content = "Browse..." };
        browse.Click += (_, _) => FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions { Title = "Open FASTA" })
            .ContinueWith(task =>
            {
                if (task.Result is { } path)
                    _fastaFile.Text = path;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(_fastaFile);
        row.Children.Add(browse);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        panel.Children.Add(CreateDigestFields());
        panel.Children.Add(Field("FASTA file:", row));
        panel.Children.Add(Field("iRT standard peptides:", _irtStandards));
        return panel;
    }

    /// <summary>
    /// As RunPeptideSearchDlg.PrepareSearchFasta: the FASTA the engine reads, with the iRT standard's peptides it lacks
    /// so that the search finds them, written beside the document. A file there which Skyline did not write is replaced
    /// only when the user agrees.
    /// </summary>
    private async Task<bool> PrepareSearchFasta()
    {
        string fastaPath = _searchFastaPath = FastaPath;
        var standard = IrtStandard;
        if (standard.IsEmpty)
            return true;
        string searchFastaPath = Path.Combine(Path.GetDirectoryName(_documentPath) ?? string.Empty,
            Path.GetFileNameWithoutExtension(fastaPath) + IRT_FASTA_SUFFIX + Path.GetExtension(fastaPath));
        byte[]? entries = null;
        var existing = RunPeptideSearchPipeline.SearchFastaFile.none;
        if (!await PerformWork("Preparing the FASTA to search", monitor =>
            {
                entries = RunPeptideSearchPipeline.GetSearchFastaEntries(fastaPath, standard, monitor);
                if (entries != null)
                    existing = RunPeptideSearchPipeline.GetSearchFastaFile(searchFastaPath, fastaPath, entries, monitor);
            }))
            return false;
        if (entries == null)
            return true;
        if (existing == RunPeptideSearchPipeline.SearchFastaFile.other && !await MultiButtonMsgDlg.ShowOkCancel(this,
                string.Format(CultureInfo.CurrentCulture, "The file {0} already exists, and Skyline did not write it.", searchFastaPath), "&Overwrite"))
            return false;
        if (existing != RunPeptideSearchPipeline.SearchFastaFile.current && !await PerformWork("Preparing the FASTA to search",
                monitor => RunPeptideSearchPipeline.WriteSearchFasta(fastaPath, entries, searchFastaPath, monitor)))
            return false;
        _searchFastaPath = searchFastaPath;
        return true;
    }

    private Task<bool> PerformWork(string title, Action<IProgressMonitor> work)
    {
        return LongWaitDlg.PerformWork(this, title, title, broker => new ProgressWaitBroker(work).PerformWork(broker));
    }

    #endregion

    #region Modifications page

    /// <summary>A modification of the settings lists, which may be of the same name as one of the other type.</summary>
    private sealed record TypedMod(StaticMod Mod, bool IsHeavy)
    {
        // As MatchModificationsControl.ListBoxModification.ToString
        public override string ToString()
        {
            double modMass = AbstractModificationMatcher.GetDefaultModMass(Mod.AAs?.FirstOrDefault() ?? '\0', Mod);
            string type = IsHeavy ? "(isotopic label)" : Mod.IsVariable ? "(variable)" : "(fixed)";
            return string.Format(pwiz.Skyline.Properties.Resources.AbstractModificationMatcherFoundMatches__0__equals__1__, Mod.Name,
                Mod.AAs + @"[" + Math.Round(modMass, 1) + @"] " + type);
        }
    }

    private Control CreateModificationsPage()
    {
        _importPeptideSearch.InitializeModifications(_document);
        var modifications = _document.Settings.PeptideSettings.Modifications;
        FillModifications(modifications.StaticModifications.Select(mod => new TypedMod(mod, false))
            .Concat(modifications.AllHeavyModifications.Select(mod => new TypedMod(mod, true))));

        var editStructural = new MenuItem { Header = "Edit _structural modifications..." };
        editStructural.Click += (_, _) => EditModifications(false);
        var editHeavy = new MenuItem { Header = "Edit _heavy modifications..." };
        editHeavy.Click += (_, _) => EditModifications(true);
        var editMenu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        editMenu.Items.Add(editStructural);
        editMenu.Items.Add(editHeavy);
        var selectAll = new CheckBox { Content = "Select / deselect _all" };
        selectAll.IsCheckedChanged += (_, _) =>
            _modifications.SetCheckedTexts(selectAll.IsChecked == true ? _modifications.Texts.ToHashSet() : new HashSet<string>());

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = "Specify all modifications you want to include in the search:", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_modifications);
        panel.Children.Add(selectAll);
        panel.Children.Add(new Button { Content = "_Edit modifications", Flyout = editMenu });
        return panel;
    }

    private IEnumerable<TypedMod> CheckedMods => _modifications.CheckedIndices.Select(i => _listedMods[i]);

    private void FillModifications(IEnumerable<TypedMod> checkedMods)
    {
        var checkedTexts = checkedMods.Select(mod => mod.ToString()).ToHashSet();
        _listedMods = Settings.Default.StaticModList.Select(mod => new TypedMod(mod, false))
            .Concat(Settings.Default.HeavyModList.Distinct().Select(mod => new TypedMod(mod, true))).ToList();
        _modifications.SetItems(_listedMods.Select(mod => mod.ToString()), checkedTexts);
    }

    private void EditModifications(bool heavy)
    {
        SettingsList<StaticMod> list = heavy ? Settings.Default.HeavyModList : Settings.Default.StaticModList;
        var dlg = new EditListDlg<SettingsListBase<StaticMod>, StaticMod>(list)
        {
            ItemEditor = (owner, mod, existing) => new EditStaticModDlg(mod, existing, heavy).ShowDialog<StaticMod?>(owner),
            CopyItemFunc = list.CopyItem,
        };
        dlg.ShowDialog<IReadOnlyList<StaticMod>?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } listNew)
                return;
            var listChanged = list.ChangeItemsWith(items =>
            {
                items.Clear();
                items.AddRange(listNew);
            });
            var checkedMods = CheckedMods.ToList();
            if (heavy)
                Settings.Default.HeavyModList = (HeavyModList)listChanged;
            else
                Settings.Default.StaticModList = (StaticModList)listChanged;
            FillModifications(checkedMods);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // As MatchModificationsControl.AddCheckedModifications for a search: the document has just the modifications checked
    private void UpdateModificationSettings()
    {
        var checkedMods = CheckedMods.ToList();
        var modifications = _document.Settings.PeptideSettings.Modifications;
        var firstHeavyType = modifications.GetHeavyModificationTypes().FirstOrDefault();
        var newMods = modifications.ChangeStaticModifications(checkedMods.Where(mod => !mod.IsHeavy).Select(mod => mod.Mod).ToList())
            .ChangeModifications(firstHeavyType, checkedMods.Where(mod => mod.IsHeavy).Select(mod => mod.Mod).ToList());
        _document = _document.ChangeSettings(_importPeptideSearch.AddModifications(_document, newMods));
    }

    #endregion

    #region Search settings page

    private Control CreateSearchSettingsPage()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        panel.Children.Add(Field("Search engine:", _searchEngine));
        panel.Children.Add(_blurb);
        panel.Children.Add(Row(Field("MS1 tolerance:", _ms1Tolerance), Field("MS1 tolerance unit:", _ms1ToleranceUnit)));
        panel.Children.Add(Row(Field("MS2 tolerance:", _ms2Tolerance), Field("MS2 tolerance unit:", _ms2ToleranceUnit)));
        panel.Children.Add(Row(Field("Fragment ions:", _fragmentIons), Field("MS2 analyzer:", _ms2Analyzer)));
        panel.Children.Add(Row(Field("Max variable mods:", _maxVariableMods), Field(_cutoffLabel, _cutoffScore)));
        var importSettings = new Button { Content = "_Import Settings..." };
        importSettings.Click += async (_, _) => await ImportSettings();
        var settingsButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        settingsButtons.Children.Add(_additionalSettings);
        settingsButtons.Children.Add(importSettings);
        panel.Children.Add(settingsButtons);
        return panel;
    }

    /// <summary>
    /// As SearchSettingsControl.LoadEngineChoices: the engines of the workflow, keeping the one chosen when the workflow
    /// has it. DIA spectra are searched by MSFragger unless the user chooses otherwise.
    /// </summary>
    private void LoadEngineChoices(SearchEngine? preferredEngine)
    {
        var engines = IsDia ? DIA_SEARCH_ENGINES : DDA_SEARCH_ENGINES;
        bool sameEngines = _importPeptideSearch.SearchEngine != null && ReferenceEquals(engines, _searchEngines);
        if (sameEngines && preferredEngine == null)
            return;
        var current = _importPeptideSearch.SearchEngine == null || IsDia ? null : (SearchEngine?)SelectedSearchEngine;
        var engine = preferredEngine ?? (current is { } chosen && engines.Contains(chosen) ? chosen : IsDia ? SearchEngine.MSFragger : engines[0]);
        _searchEngine.SelectedIndex = -1;
        _searchEngines = engines;
        _searchEngine.ItemsSource = engines.Select(EngineDisplayName).ToList();
        _searchEngine.SelectedIndex = Array.IndexOf(engines, engine);
    }

    /// <summary>What MSFragger searches, as the first page and the DIA workflow page have it.</summary>
    private MsFraggerSearchEngine.DataType MsFraggerDataType => !IsDia || _msFraggerUsesDiaUmpire ? MsFraggerSearchEngine.DataType.dda
        : _gasPhaseFractionation.IsChecked == true ? MsFraggerSearchEngine.DataType.dia_gpf : MsFraggerSearchEngine.DataType.dia;

    // As SearchSettingsControl.InitializeEngine
    private void InitializeEngine()
    {
        if (_searchEngine.SelectedIndex < 0)
            return;
        _importPeptideSearch.SearchEngine?.Dispose();
        _engineDataType = MsFraggerDataType;
        AbstractDdaSearchEngine engine = SelectedSearchEngine switch
        {
            SearchEngine.MSAmanda => new MSAmandaSearchWrapper(),
            SearchEngine.MSGFPlus => new MsgfPlusSearchEngine(),
            SearchEngine.MSFragger => new MsFraggerSearchEngine(_engineDataType),
            SearchEngine.DIANN => new DiannSearchEngine(Path.GetDirectoryName(_documentPath)),
            SearchEngine.Comet => new CometSearchEngine(CutoffScore),
            _ => new TideSearchEngine(CutoffScore),
        };
        _importPeptideSearch.SearchEngine = engine;
        _importPeptideSearch.RemainingStepsInSearch = 1;
        LoadToleranceUnits(_ms1ToleranceUnit, _ms1Tolerance, engine.PrecursorIonToleranceUnitTypes);
        LoadToleranceUnits(_ms2ToleranceUnit, _ms2Tolerance, engine.FragmentIonToleranceUnitTypes);
        _fragmentIons.ItemsSource = engine.FragmentIons;
        _fragmentIons.SelectedIndex = 0;
        _ms2Analyzer.ItemsSource = engine.Ms2Analyzers;
        _ms2Analyzer.SelectedIndex = 0;
        _cutoffLabel.Text = engine.CutoffScoreLabel + @":";
        CutoffScore = BiblioSpecLiteBuilder.GetDefaultScoreThreshold(engine.CutoffScoreName) ?? engine.DefaultCutoffScore;
        engine.SetCutoffScore(CutoffScore);
        _blurb.Text = engine.SearchEngineBlurb;
        _blurb.IsVisible = !string.IsNullOrEmpty(engine.SearchEngineBlurb);
        _additionalSettings.IsEnabled = engine.AdditionalSettings != null;
        // Comet takes its fragment tolerance from the MS2 analyzer
        bool comet = SelectedSearchEngine == SearchEngine.Comet;
        _ms2Tolerance.IsEnabled = _ms2ToleranceUnit.IsEnabled = !comet;
        if (comet)
            _ms2Tolerance.Text = string.Empty;
        // DIA-NN chooses its mass accuracies itself when they are 0, which means nothing to the others
        bool diann = SelectedSearchEngine == SearchEngine.DIANN;
        foreach (var tolerance in new[] { _ms1Tolerance, _ms2Tolerance })
        {
            if (diann && string.IsNullOrEmpty(tolerance.Text))
                tolerance.Text = 0.ToString(CultureInfo.CurrentCulture);
            else if (!diann && double.TryParse(tolerance.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) && value == 0)
                tolerance.Text = string.Empty;
        }
    }

    /// <summary>
    /// As SearchSettingsControl.UpdateEngineForSpectra: an MSFragger engine is made for the spectra it searches, so it is
    /// made again when the DIA workflow page changed them, keeping the settings the user changed.
    /// </summary>
    private void UpdateEngineForSpectra()
    {
        if (SelectedSearchEngine != SearchEngine.MSFragger || _engineDataType == MsFraggerDataType)
            return;
        string? cutoff = _cutoffScore.Text;
        var fragmentIons = _fragmentIons.SelectedItem;
        var ms2Analyzer = _ms2Analyzer.SelectedItem;
        var changedSettings = _importPeptideSearch.SearchEngine.AdditionalSettings.Values.Where(setting => !setting.IsDefault).ToList();
        InitializeEngine();
        _cutoffScore.Text = cutoff;
        _fragmentIons.SelectedItem = fragmentIons;
        _ms2Analyzer.SelectedItem = ms2Analyzer;
        foreach (var changed in changedSettings)
        {
            if (!_importPeptideSearch.SearchEngine.AdditionalSettings.TryGetValue(changed.Name, out var setting))
                continue;
            try
            {
                setting.Value = changed.Value;
            }
            catch (ArgumentException)
            {
                // Out of range for the spectra the engine is now made for, so its default stays
            }
        }
    }

    private double CutoffScore
    {
        get => double.TryParse(_cutoffScore.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double cutoff) ? cutoff : 0;
        set => _cutoffScore.Text = value.ToString(CultureInfo.CurrentCulture);
    }

    // As SearchSettingsControl.LoadMassUnitEntries: a tolerance in a unit the engine does not take means nothing in the ones it does
    private static void LoadToleranceUnits(ComboBox comboBox, TextBox tolerance, AbstractDdaSearchEngine.MzToleranceUnits[] units)
    {
        var selected = comboBox.SelectedItem as string;
        var names = units.Select(unit => unit.Name).ToList();
        comboBox.ItemsSource = names;
        int index = selected == null ? -1 : names.IndexOf(selected);
        if (selected != null && index < 0)
            tolerance.Text = string.Empty;
        comboBox.SelectedIndex = index < 0 && names.Count == 1 ? 0 : index;
    }

    private static void GuessUnit(TextBox tolerance, ComboBox unit)
    {
        if (unit.SelectedItem == null && double.TryParse(tolerance.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value))
            unit.SelectedIndex = value <= 3 ? 0 : 1;
    }

    private static MzTolerance GetTolerance(double value, ComboBox unit, AbstractDdaSearchEngine.MzToleranceUnits[] units, MzTolerance.Units defaultUnit)
    {
        int index = unit.SelectedIndex;
        return new MzTolerance(value, index >= 0 && index < units.Length ? units[index].Unit : defaultUnit);
    }

    /// <summary>As SearchSettingsControl.SaveAllSettings: gives the engine its settings, and downloads it when it is not installed.</summary>
    private async Task<bool> SaveSearchSettings()
    {
        var engine = _importPeptideSearch.SearchEngine;
        if (!TryParseDouble(_ms1Tolerance, "MS1 tolerance", 0, 100, out double ms1Tolerance))
            return false;
        double ms2Tolerance = 0;
        if (_ms2Tolerance.IsEnabled && !TryParseDouble(_ms2Tolerance, "MS2 tolerance", 0, 100, out ms2Tolerance))
            return false;
        if (!TryParseDouble(_cutoffScore, engine.CutoffScoreLabel, double.MinValue, double.MaxValue, out double cutoffScore))
            return false;
        engine.SetPrecursorMassTolerance(GetTolerance(ms1Tolerance, _ms1ToleranceUnit, engine.PrecursorIonToleranceUnitTypes, MzTolerance.Units.ppm));
        if (_ms2Tolerance.IsEnabled)
            engine.SetFragmentIonMassTolerance(GetTolerance(ms2Tolerance, _ms2ToleranceUnit, engine.FragmentIonToleranceUnitTypes, MzTolerance.Units.mz));
        engine.SetFragmentIons(_fragmentIons.SelectedItem as string);
        engine.SetMs2Analyzer(_ms2Analyzer.SelectedItem as string);
        engine.SetCutoffScore(cutoffScore);
        SetEngineModifications();
        return await DownloadEngine();
    }

    private void SetEngineModifications()
    {
        var modifications = _document.Settings.PeptideSettings.Modifications;
        var engine = _importPeptideSearch.SearchEngine;
        engine.SetModifications(engine.SearchesIsotopeLabels
            ? modifications.StaticModifications.Union(modifications.AllHeavyModifications)
            : modifications.StaticModifications, _maxVariableMods.SelectedItem as int? ?? modifications.MaxVariableMods);
    }

    // As SearchSettingsControl.EnsureRequiredFilesDownloaded and SimpleFileDownloaderDlg.Show
    private async Task<bool> DownloadEngine()
    {
        Task EditSearchTools() => ToolsMenu.EditSearchTools(this, FileDialogs);
        if (SelectedSearchEngine == SearchEngine.DIANN)
            return await DiannDownloadDlg.EnsureInstalled(this, EditSearchTools);
        var requiredFiles = SelectedSearchEngine switch
        {
            SearchEngine.MSFragger => MsFraggerSearchEngine.FilesToDownload,
            SearchEngine.MSAmanda => MSAmandaSearchWrapper.FilesToDownload,
            SearchEngine.MSGFPlus => MsgfPlusSearchEngine.FilesToDownload,
            SearchEngine.Comet => CometSearchEngine.FilesToDownload,
            _ => TideSearchEngine.FilesToDownload,
        };
        var missingTool = SimpleFileDownloader.SearchToolsConfiguredButMissing(requiredFiles).FirstOrDefault();
        if (missingTool != null)
        {
            await MessageDlg.Show(this, string.Format(CultureInfo.CurrentCulture, "The search tool {0} was not found.", missingTool.Path));
            await EditSearchTools();
            return false;
        }
        if (SelectedSearchEngine == SearchEngine.MSFragger && !SimpleFileDownloader.FileAlreadyDownloaded(MsFraggerSearchEngine.MsFraggerDownloadInfo) &&
            !await new MsFraggerDownloadDlg().ShowDialog<bool>(this))
            return false;
        var filesToDownload = SimpleFileDownloader.FilesNotAlreadyDownloaded(requiredFiles).ToList();
        if (filesToDownload.Count == 0)
            return true;
        var urls = filesToDownload.Select(file => file.DownloadUrl.ToString()).Distinct().ToList();
        string message = urls.Count == 1
            ? "The following file is required. Do you want to download it?"
            : "The following files are required. Do you want to download them?";
        if (!await MultiButtonMsgDlg.ShowYesNo(this, TextUtil.LineSeparate(urls.Prepend(string.Empty).Prepend(message))))
            return false;
        return await PerformWork(string.Format(CultureInfo.CurrentCulture, "Download {0}", _searchEngine.SelectedItem),
                   monitor => SimpleFileDownloader.DownloadRequiredFiles(filesToDownload, monitor)) &&
               !SimpleFileDownloader.FilesNotAlreadyDownloaded(filesToDownload).Any();
    }

    #endregion

    #region DIA workflow page

    /// <summary>
    /// As Skyline's ConverterSettingsControl: whether DIA-Umpire makes the pseudo-DDA spectra an engine searches, with its
    /// settings, or MSFragger searches the DIA spectra, which may be gas phase fractions.
    /// </summary>
    private Control CreateConverterSettingsPage()
    {
        _diaUmpireSettings.Children.Add(new TextBlock
        {
            Text = "DIA-Umpire converts DIA spectra into pseudo-DDA spectra. Skyline builds a library by searching the DDA spectra but performs quantitation on the original DIA spectra.",
            TextWrapping = TextWrapping.Wrap, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left,
        });
        _diaUmpireSettings.Children.Add(Field("Instrument preset:", _instrumentPreset));
        _diaUmpireSettings.Children.Add(_estimateBackground);
        _diaUmpireSettings.Children.Add(_diaUmpireAdditionalSettings);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 10 };
        panel.Children.Add(_diaDescription);
        panel.Children.Add(_useDiaUmpire);
        panel.Children.Add(_gasPhaseFractionation);
        panel.Children.Add(_diaUmpireSettings);
        return panel;
    }

    /// <summary>
    /// Always for an engine which searches only DDA spectra, never for DIA-NN, and for MSFragger when the user chooses it.
    /// </summary>
    private bool UseDiaUmpire => IsDia && SelectedSearchEngine switch
    {
        SearchEngine.DIANN => false,
        SearchEngine.MSFragger => _msFraggerUsesDiaUmpire,
        _ => true,
    };

    // As ConverterSettingsControl.UpdateEngineControls
    private void UpdateConverterControls()
    {
        bool msFragger = SelectedSearchEngine == SearchEngine.MSFragger;
        _diaDescription.Text = msFragger
            ? "MSFragger searches the DIA spectra directly, or the pseudo-DDA spectra DIA-Umpire converts them into."
            : string.Format(CultureInfo.CurrentCulture, "{0} searches DDA spectra, so DIA-Umpire converts the DIA spectra into pseudo-DDA spectra for it.",
                EngineDisplayName(SelectedSearchEngine));
        _useDiaUmpire.IsChecked = UseDiaUmpire;
        _useDiaUmpire.IsEnabled = msFragger;
        _gasPhaseFractionation.IsVisible = msFragger && !UseDiaUmpire;
        _diaUmpireSettings.IsVisible = UseDiaUmpire;
    }

    private DiaUmpire.Config.InstrumentPreset InstrumentPreset => (DiaUmpire.Config.InstrumentPreset)Math.Max(0, _instrumentPreset.SelectedIndex);

    /// <summary>DIA-Umpire's settings as the page has them.</summary>
    private Dictionary<string, AbstractDdaSearchEngine.Setting> GetDiaUmpireSettings()
    {
        var settings = DiaUmpireDdaConverter.GetDefaultSettings(InstrumentPreset);
        foreach (var changed in _changedDiaUmpireSettings.Values)
            settings[changed.Name].Value = changed.Value;
        settings[ESTIMATE_BACKGROUND].Value = _estimateBackground.IsChecked == true;
        return settings;
    }

    private async Task ShowDiaUmpireSettings()
    {
        var settings = GetDiaUmpireSettings();
        await new KeyValueGridDlg("Additional Settings", settings.Values).ShowDialog(this);
        _estimateBackground.IsChecked = (bool)settings[ESTIMATE_BACKGROUND].Value;
        _changedDiaUmpireSettings = settings.Values.Where(setting => !setting.IsDefault && setting.Name != ESTIMATE_BACKGROUND)
            .ToDictionary(setting => setting.Name);
    }

    /// <summary>As RunPeptideSearchDlg.UpdateSearchedSpectra: the engine for the spectra it searches, with the search settings.</summary>
    private async Task<bool> SaveConverterSettings()
    {
        UpdateEngineForSpectra();
        return await SaveSearchSettings();
    }

    private bool HasIsolationWindows()
    {
        return !UseDiaUmpire || _document.Settings.TransitionSettings.FullScan.IsolationScheme?.PrespecifiedIsolationWindows.Count > 0 ||
               ShowError("No isolation windows are configured, but are required for deconvoluting DIA raw files by DIA-Umpire in preparation for DDA search. Configure the isolation scheme.", _isolationScheme);
    }

    private DiaUmpireDdaConverter CreateDiaUmpireConverter()
    {
        var config = DiaUmpire.Config.GetDefaultsForInstrument(InstrumentPreset);
        foreach (var setting in GetDiaUmpireSettings().Values.Where(setting => !setting.IsDefault))
            config.Parameters[setting.Name] = setting.Value;
        return new DiaUmpireDdaConverter(_importPeptideSearch, _document.Settings.TransitionSettings.FullScan.IsolationScheme, config);
    }

    #endregion

    #region Feature detection's search settings page

    private void InitializeFeatureDetection()
    {
        _importPeptideSearch.SearchEngine = new HardklorSearchEngine(_importPeptideSearch);
        _minIdotP.Text = Settings.Default.FeatureFindingMinIdotP.ToString(CultureInfo.CurrentCulture);
        _signalToNoise.Text = Settings.Default.FeatureFindingSignalToNoise.ToString(CultureInfo.CurrentCulture);
        _minIntensityPpm.Text = Settings.Default.FeatureFindingMinIntensityPPM.ToString(CultureInfo.CurrentCulture);
    }

    // As SearchSettingsControl for feature detection
    private Control CreateFeatureDetectionPage()
    {
        _blurb.Text = _importPeptideSearch.SearchEngine.SearchEngineBlurb;
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        panel.Children.Add(Row(Field("Precursor mass analyzer:", _hardklorAnalyzer), Field(_hardklorResLabel, _hardklorRes)));
        panel.Children.Add(Field("Min isotope dot product:", _minIdotP));
        panel.Children.Add(Field("Min signal to noise:", _signalToNoise));
        panel.Children.Add(Field("Min intensity proportion:", _minIntensityPpm));
        _blurb.Margin = new Thickness(0, 12, 0, 0);
        _blurb.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(_blurb);
        return panel;
    }

    /// <summary>
    /// As SearchSettingsControl.UpdateControls: Hardklor needs the instrument the spectra came from, which the full-scan
    /// settings tell unless they are for centroided spectra.
    /// </summary>
    private void UpdateHardklorAnalyzer()
    {
        var fullScan = _document.Settings.TransitionSettings.FullScan;
        bool centroided = fullScan.PrecursorMassAnalyzer == FullScanMassAnalyzerType.centroided;
        _hardklorAnalyzer.IsEnabled = _hardklorRes.IsEnabled = centroided;
        if (!centroided)
        {
            _hardklorAnalyzer.SelectedItem = TransitionFullScan.MassAnalyzerToString(fullScan.PrecursorMassAnalyzer);
            _hardklorRes.Text = fullScan.PrecursorRes?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        }
        else if (_hardklorAnalyzer.SelectedItem == null)
        {
            _hardklorAnalyzer.SelectedItem = TransitionFullScan.MassAnalyzerToString(FullScanMassAnalyzerType.orbitrap);
        }
    }

    private void UpdateHardklorResolution()
    {
        var analyzer = TransitionFullScan.ParseMassAnalyzer(_hardklorAnalyzer.SelectedItem as string);
        _hardklorResLabel.Text = ResolutionLabel(analyzer);
        _hardklorRes.Text = DefaultResolution(analyzer)?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
    }

    private bool SaveFeatureDetectionSettings()
    {
        if (!TryParseDouble(_hardklorRes, (_hardklorResLabel.Text ?? string.Empty).TrimEnd(':'), double.Epsilon, double.MaxValue, out double resolution) ||
            !TryParseDouble(_minIdotP, "Min isotope dot product", 0, 1, out double minIdotP) ||
            !TryParseDouble(_signalToNoise, "Min signal to noise", 0, 10, out double signalToNoise) ||
            !TryParseDouble(_minIntensityPpm, "Min intensity proportion", 0, 100, out double minIntensityPpm))
            return false;
        var transitionSettings = _document.Settings.TransitionSettings;
        var charges = transitionSettings.Filter.PeptidePrecursorCharges.Select(adduct => adduct.AdductCharge).Distinct().ToArray();
        _importPeptideSearch.SettingsHardklor = new ImportPeptideSearch.HardklorSettings(
            TransitionFullScan.ParseMassAnalyzer(_hardklorAnalyzer.SelectedItem as string), resolution, minIdotP, signalToNoise, charges,
            minIntensityPpm, transitionSettings.FullScan.RetentionTimeFilterLength);
        CutoffScore = minIdotP;
        SetEngineModifications();
        BiblioSpecLiteBuilder.SetDefaultScoreThreshold(_importPeptideSearch.SearchEngine.CutoffScoreName, minIdotP);
        Settings.Default.FeatureFindingMinIdotP = minIdotP;
        Settings.Default.FeatureFindingSignalToNoise = signalToNoise;
        Settings.Default.FeatureFindingMinIntensityPPM = minIntensityPpm;
        return true;
    }

    /// <summary>
    /// As RunPeptideSearchDlg.UpdateFullScanSettingsForFeatureDetection: the resolution the user gave is Hardklor's, at
    /// 400 m/z, which this gives the same meaning in chromatogram extraction.
    /// </summary>
    private static SrmDocument ChangeFeatureDetectionResolution(SrmDocument document)
    {
        var transitionSettings = document.Settings.TransitionSettings;
        var fullScan = transitionSettings.FullScan;
        double resolution = fullScan.PrecursorRes ?? 0;
        if (fullScan.PrecursorMassAnalyzer == FullScanMassAnalyzerType.qit)
            resolution /= 5000; // As Hardklor's CHardklor2::CalcFWHM
        return document.ChangeSettings(document.Settings.ChangeTransitionSettings(transitionSettings.ChangeFullScan(
            fullScan.ChangePrecursorResolution(fullScan.PrecursorMassAnalyzer, resolution, DefaultResolutionMz(fullScan.PrecursorMassAnalyzer)))));
    }

    #endregion

    #region Protein import page

    private Control CreateProteinImportPage()
    {
        _proteinOptions = new ProteinAssociationOptionsControl(_document.Settings.PeptideSettings.ProteinAssociationSettings, true);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 10 };
        panel.Children.Add(_proteinOptions);
        // DIA searches do not write ambiguous matches
        if (!IsDia)
            panel.Children.Add(_includeAmbiguousMatches);
        return panel;
    }

    #endregion

    #region Search page

    private Control CreateSearchPage()
    {
        var bottom = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(_cancelSearch, PanelDock.Right);
        DockPanel.SetDock(_showTimestamps, PanelDock.Right);
        _showTimestamps.Margin = _cancelSearch.Margin = new Thickness(8, 0, 0, 0);
        bottom.Children.Add(_cancelSearch);
        bottom.Children.Add(_showTimestamps);
        bottom.Children.Add(_progress);
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        panel.Children.Add(bottom);
        panel.Children.Add(_log);
        return panel;
    }

    private void AddLogLine(string message)
    {
        // As SearchControl.UpdateSearchEngineProgress: neither a line shown a moment ago nor a bare percent
        if (string.IsNullOrEmpty(message) || _logLines.TakeLast(10).Any(line => line.Text == message) ||
            message.EndsWith('%') && double.TryParse(message.AsSpan(0, message.Length - 1), out _))
            return;
        _logLines.Add((DateTime.Now, message));
        _log.Text += (_logLines.Count > 1 ? Environment.NewLine : string.Empty) + LogText(_logLines.Count - 1);
        _log.CaretIndex = _log.Text.Length;
    }

    private string LogText(int line)
    {
        var (time, text) = _logLines[line];
        return _showTimestamps.IsChecked == true ? $@"[{time.ToString(@"yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture)}]  {text}" : text;
    }

    private void ShowLog()
    {
        _log.Text = TextUtil.LineSeparate(Enumerable.Range(0, _logLines.Count).Select(LogText));
        _log.CaretIndex = _log.Text.Length;
    }

    private void ShowProgress(IProgressStatus status)
    {
        if (status.IsError)
        {
            AddLogLine(status.ErrorException.Message);
            return;
        }
        int percent = status.SegmentCount > 0
            ? status.Segment * 100 / status.SegmentCount + status.ZoomedPercentComplete / status.SegmentCount
            : status.PercentComplete;
        _progress.IsIndeterminate = status.PercentComplete < 0;
        _progress.Value = Math.Clamp(percent, 0, 100);
        AddLogLine(string.IsNullOrEmpty(status.WarningMessage) ? status.Message : status.WarningMessage);
    }

    /// <summary>Shows the progress of the run's thread in the page, and cancels it with the page's button.</summary>
    private sealed class RunProgressMonitor : IProgressMonitorWithCancellationToken
    {
        private readonly RunPeptideSearchDlg _dlg;
        private IProgressStatus? _lastStatus;

        public RunProgressMonitor(RunPeptideSearchDlg dlg, CancellationToken cancellationToken)
        {
            _dlg = dlg;
            CancellationToken = cancellationToken;
        }

        public CancellationToken CancellationToken { get; }
        public bool IsCanceled => CancellationToken.IsCancellationRequested;
        public bool HasUI => true;

        public UpdateProgressResponse UpdateProgress(IProgressStatus status)
        {
            // An engine reports the same status for each spectrum it reads
            var last = _lastStatus;
            if (last == null || last.Message != status.Message || last.PercentComplete != status.PercentComplete ||
                last.Segment != status.Segment || last.WarningMessage != status.WarningMessage || last.State != status.State)
            {
                _lastStatus = status;
                Dispatcher.UIThread.Post(() => _dlg.ShowProgress(status));
            }
            return IsCanceled ? UpdateProgressResponse.cancel : UpdateProgressResponse.normal;
        }
    }

    /// <summary>
    /// As RunPeptideSearchDlg.AskOverwriteDocumentLibrary: whether the run's library replaces the document's or is added
    /// to it; false when the user cancels.
    /// </summary>
    private async Task<bool> AskOverwriteDocumentLibrary()
    {
        _overwriteDocumentLibrary = false;
        string libraryPath = BiblioSpecLiteSpec.GetLibraryFileName(_documentPath);
        if (!_document.Settings.HasDocumentLibrary || !File.Exists(libraryPath))
            return true;
        var choice = await MultiButtonMsgDlg.ShowYesNoCancel(this, TextUtil.LineSeparate("A spectral library already exists at:", libraryPath,
            "Overwrite it, or append the new results to it?"), "&Overwrite", "&Append");
        _overwriteDocumentLibrary = choice == MessageResult.Yes;
        return choice is MessageResult.Yes or MessageResult.No;
    }

    /// <summary>
    /// As RunPeptideSearchDlg.StartRun: the search, the library and the proteins on another thread, and then the document
    /// becomes the open one, with the files searched imported as its results.
    /// </summary>
    private async Task Run()
    {
        var cancellation = _cancellation = new CancellationTokenSource();
        _logLines.Clear();
        _log.Text = string.Empty;
        UpdateButtons();
        var monitor = new RunProgressMonitor(this, cancellation.Token);
        var pipeline = new RunPeptideSearchPipeline(_importPeptideSearch, _container.LibraryManager, new RunPeptideSearchPipeline.Options
        {
            CutoffScore = CutoffScore,
            IsFeatureDetection = _isFeatureDetection,
            IncludeAmbiguousMatches = !IsDia && _includeAmbiguousMatches.IsChecked == true,
            OverwriteDocumentLibrary = _overwriteDocumentLibrary,
            SearchResultIsLibrary = _importPeptideSearch.SearchEngine.SearchResultIsLibrary,
            IrtStandard = IrtStandard,
            FastaPath = FastaPath,
            ParsimonySettings = _proteinOptions?.GetSettings(this),
        });
        var document = _document;
        try
        {
            _importPeptideSearch.IsDIASearch = IsDia && !UseDiaUmpire;
            _importPeptideSearch.IsGpfData = _importPeptideSearch.IsDIASearch && SelectedSearchEngine == SearchEngine.MSFragger &&
                                             _gasPhaseFractionation.IsChecked == true;
            _importPeptideSearch.DdaConverter = UseDiaUmpire ? CreateDiaUmpireConverter() : null;
            _importPeptideSearch.PrepareSearch(document, _searchFiles, _searchFastaPath, CreateConverter);
            string fingerprint = GetSearchFingerprint();
            if (fingerprint == _searchFingerprint && _searchResultFilenames?.All(File.Exists) == true)
            {
                AddLogLine("The search settings and files have not changed since the last search; using its results.");
            }
            else
            {
                _searchFingerprint = null;
                _searchResultFilenames = await Task.Run(() => Search(monitor, cancellation));
                if (_searchResultFilenames == null)
                {
                    AddLogLine(cancellation.IsCancellationRequested ? "Search canceled." : "Search failed.");
                    return;
                }
                _searchFingerprint = fingerprint;
                AddLogLine("Search done.");
            }
            _importPeptideSearch.SearchFilenames = _searchResultFilenames;
            _importPeptideSearch.CutoffScore = CutoffScore;
            if (!_isFeatureDetection && document.PeptideGroups.Any(nodeGroup => nodeGroup.IsProtein))
                AddLogLine("Existing protein associations will be discarded.");
            var result = await Task.Run(() => pipeline.Run(document, _documentPath, monitor, cancellation.Token));
            cancellation.Token.ThrowIfCancellationRequested();
            ApplyResult(result);
            pipeline.KeepLibrary();
            _runCompleted = true;
            _progress.IsIndeterminate = false;
            _progress.Value = 100;
            AddSummary(result);
        }
        catch (Exception x)
        {
            if (pipeline.ReleaseLibrary() is { } restoreError)
                AddLogLine(restoreError);
            // A step which wraps a cancel in an error of its own is still a cancel
            if (cancellation.IsCancellationRequested)
            {
                AddLogLine("Search canceled.");
                return;
            }
            AddLogLine(x.Message);
            _ = MessageDlg.Show(this, x.Message);
        }
        finally
        {
            _cancellation = null;
            UpdateButtons();
        }
    }

    /// <summary>
    /// As DDASearchControl.RunSearchAsync: converts the files when the engine cannot read them, then searches them. Gives
    /// the files the engine wrote, or null when it failed or was canceled.
    /// </summary>
    private string[]? Search(IProgressMonitor monitor, CancellationTokenSource cancellation)
    {
        var engine = _importPeptideSearch.SearchEngine;
        if (engine is HardklorSearchEngine featureFinder)
            return FindFeatures(featureFinder, monitor, cancellation);
        void ReportProgress(object sender, IProgressStatus status) => monitor.UpdateProgress(status);
        engine.SearchProgressChanged += ReportProgress;
        try
        {
            int filesCount = engine.SpectrumFileNames.Length;
            IProgressStatus status = new ProgressStatus().ChangeSegments(0, filesCount);
            if (_importPeptideSearch.DdaConverter != null)
            {
                status = status.ChangeSegments(0, filesCount * 2);
                if (!_importPeptideSearch.DdaConverter.Run(monitor, status) || cancellation.IsCancellationRequested)
                    return null;
                status = status.ChangeMessage("Starting search...").ChangeSegments(filesCount, filesCount * 2);
                monitor.UpdateProgress(status);
            }
            if (!engine.Run(cancellation, status) || cancellation.IsCancellationRequested)
                return null;
            // Some engines write one file for all the spectrum files
            return engine.SpectrumFileNames.Select(engine.GetSearchResultFilepath).Distinct().ToArray();
        }
        finally
        {
            engine.SearchProgressChanged -= ReportProgress;
        }
    }

    private AbstractDdaConverter CreateConverter()
    {
        if (_isFeatureDetection)
            return new HardklorDdaConverter(_importPeptideSearch);
        return _importPeptideSearch.IsDIASearch
            ? new DiaConverter(_importPeptideSearch, _document.Settings.TransitionSettings.FullScan.SpectrumFilter)
            : new MsconvertDdaConverter(_importPeptideSearch);
    }

    /// <summary>
    /// As HardklorSearchControl.RunSearch: converts, searches and aligns the files, several at once. Gives the files
    /// written, or null when it failed or was canceled.
    /// </summary>
    private string[]? FindFeatures(HardklorSearchEngine featureFinder, IProgressMonitor monitor, CancellationTokenSource cancellation)
    {
        // Where Hardklor's settings are written
        Settings.Default.ActiveDirectory = Path.GetDirectoryName(_documentPath);
        featureFinder.SetCancelToken(cancellation);
        // For each file its conversion, Hardklor, Bullseye and preparing its alignment; then aligning the files and combining their features
        var steps = new FeatureDetectionMonitor(monitor, featureFinder.SpectrumFileNames.Length * 4 + 2);
        try
        {
            featureFinder.Generate(new FileMonitor(monitor), steps, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        return cancellation.IsCancellationRequested
            ? null
            : featureFinder.SpectrumFileNames.Select(featureFinder.GetSearchResultFilepath).Distinct().ToArray();
    }

    /// <summary>Counts each message of feature detection as a step.</summary>
    private sealed class FeatureDetectionMonitor(IProgressMonitor monitor, int stepCount) : IProgressMonitor
    {
        private readonly object _lock = new();
        private IProgressStatus _status = new ProgressStatus();
        private int _step;

        public bool IsCanceled => monitor.IsCanceled;
        public bool HasUI => true;

        public UpdateProgressResponse UpdateProgress(IProgressStatus status)
        {
            lock (_lock)
            {
                _status = _status.ChangeMessage(status.Message).ChangePercentComplete(Math.Min(100, 100 * _step++ / stepCount));
                return monitor.UpdateProgress(_status);
            }
        }
    }

    /// <summary>Takes the progress of single files, of which there is too much to show, and shows only their errors.</summary>
    private sealed class FileMonitor(IProgressMonitor monitor) : IProgressMonitor
    {
        public bool IsCanceled => monitor.IsCanceled;
        public bool HasUI => true;

        public UpdateProgressResponse UpdateProgress(IProgressStatus status)
        {
            if (status.ErrorException != null)
                monitor.UpdateProgress(status);
            return IsCanceled || status.IsCanceled ? UpdateProgressResponse.cancel : UpdateProgressResponse.normal;
        }
    }

    /// <summary>What the search reads, as RunPeptideSearchDlg.GetSearchFingerprint, to tell whether running it again would differ.</summary>
    private string GetSearchFingerprint()
    {
        var settings = _document.Settings.PeptideSettings;
        var parts = new List<object?>
        {
            WorkflowType, SelectedSearchEngine, FastaPath, GetLastWriteTicks(FastaPath), _searchFastaPath, GetLastWriteTicks(_searchFastaPath),
            settings.Enzyme.Name, settings.Enzyme.GetHashCode(), settings.DigestSettings.MaxMissedCleavages,
            _ms1Tolerance.Text, _ms1ToleranceUnit.SelectedItem, _ms2Tolerance.Text, _ms2ToleranceUnit.SelectedItem,
            _fragmentIons.SelectedItem, _ms2Analyzer.SelectedItem, _maxVariableMods.SelectedItem, CutoffScore,
            SearchSettingsPreset.SerializeAdditionalSettings(_importPeptideSearch.SearchEngine.AdditionalSettings),
        };
        if (IsDia)
        {
            var fullScan = _document.Settings.TransitionSettings.FullScan;
            parts.AddRange(new object?[] { UseDiaUmpire, _gasPhaseFractionation.IsChecked, fullScan.IsolationScheme?.GetHashCode(), fullScan.SpectrumClassFilter });
            if (UseDiaUmpire)
            {
                parts.Add(InstrumentPreset);
                parts.Add(SearchSettingsPreset.SerializeAdditionalSettings(GetDiaUmpireSettings()));
            }
        }
        if (_importPeptideSearch.SettingsHardklor is { } hardklor)
        {
            parts.AddRange(new object[]
            {
                hardklor.Instrument, hardklor.Resolution, hardklor.MinIdotP, hardklor.SignalToNoise, string.Join(@",", hardklor.Charges),
                hardklor.MinIntensityPPM, hardklor.RetentionTimeTolerance,
            });
        }
        parts.AddRange(_searchFiles);
        parts.AddRange(settings.Modifications.StaticModifications.Concat(settings.Modifications.AllHeavyModifications)
            .Select(mod => mod.Name + @":" + mod.GetHashCode()));
        return string.Join(@"|", parts.Select(part => Convert.ToString(part, CultureInfo.InvariantCulture)));
    }

    private static long GetLastWriteTicks(string? path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;

    private void ApplyResult(RunPeptideSearchPipeline.Result result)
    {
        var libraries = Settings.Default.SpectralLibraryList;
        // The library of detected features does not take the place of the document library
        Settings.Default.SpectralLibraryList = _isFeatureDetection ? libraries.ChangeAdd(result.LibrarySpec) : libraries.ChangeInsert(0, result.LibrarySpec);
        if (result.RetentionTimePredictor != null)
            ImportPeptideSearch.SaveRetentionTimePredictor(result.RetentionTimePredictor);
        var namedResults = ImportPeptideSearch.EnsureUniqueNames(_resultsFiles)
            .Select(file => new KeyValuePair<string, MsDataFileUri[]>(file.Name, new[] { MsDataFileUri.Parse(file.Path) })).ToList();
        var document = _isFeatureDetection ? ChangeFeatureDetectionResolution(result.Document) : result.Document;
        _mainWindow.DocumentWindow.ModifyDocument("Run Peptide Search",
            _ => ResultsImport.AddResults(document, _documentPath, namedResults, ExportOptimize.NONE, false),
            AuditLogEntry.SettingsLogFunction);
        _document = document;
        if (_isFeatureDetection && !result.NoFeaturesDetected)
            _mainWindow.SetModeUI(document.HasPeptides ? SrmDocument.DOCUMENT_TYPE.mixed : SrmDocument.DOCUMENT_TYPE.small_molecules);
    }

    // As RunPeptideSearchDlg.AddSummary
    private void AddSummary(RunPeptideSearchPipeline.Result result)
    {
        void Add(string format, params object[] args) => AddLogLine(string.Format(CultureInfo.CurrentCulture, format, args));
        if (!string.IsNullOrEmpty(result.AmbiguousMatchesMessage))
            AddLogLine(result.AmbiguousMatchesMessage);
        Add("Built the spectral library {0}.", result.LibrarySpec.Name);
        if (result.IrtStandardChosen)
            Add("Several known iRT standards matched the library; used {0}, which has the most peptides.", result.IrtStandard.Name);
        if (result.IrtPeptideCount > 0)
        {
            if (Equals(result.IrtStandard.Name, XmlNamedElement.NAME_INTERNAL))
                Add("Calibrated {0} library peptides to {1} standard peptides chosen from the library.", result.IrtPeptideCount, result.IrtStandard.Peptides.Count);
            else
                Add("Calibrated {0} library peptides to the iRT standard {1}.", result.IrtPeptideCount, result.IrtStandard.Name);
        }
        if (result.NoFeaturesDetected)
            AddLogLine("No features were detected. Check your settings and try again.");
        if (result.ProteinAssociation?.ProteinAssociation?.FinalResults is { } mapping)
        {
            Add("Proteins: {0} mapped, {1} unmapped, {2} in the document.", mapping.ProteinsMapped, mapping.ProteinsUnmapped, mapping.FinalProteinCount);
            Add("Peptides: {0} mapped, {1} unmapped, {2} in the document.", mapping.PeptidesMapped, mapping.PeptidesUnmapped, mapping.FinalPeptideCount);
        }
        var document = result.Document;
        Add(result.ProteinAssociation?.IrtStandardProteinsRemoved > 0
                ? "After dropping proteins in the iRT standard, the document has {0} proteins, {1} peptides, {2} precursors and {3} transitions."
                : "The document has {0} proteins, {1} peptides, {2} precursors and {3} transitions.",
            document.MoleculeGroupCount, document.MoleculeCount, document.MoleculeTransitionGroupCount, document.MoleculeTransitionCount);
        if (_resultsFiles.Count == 1)
            AddLogLine("Extracting chromatograms from 1 file.");
        else
            Add("Extracting chromatograms from {0} files.", _resultsFiles.Count);
        AddLogLine("Click Finish to close this wizard.");
    }

    // As SearchControl.CanWizardClose
    private async void ConfirmCancelRun(object? sender, WindowClosingEventArgs e)
    {
        if (_cancellation is not { } cancellation)
            return;
        e.Cancel = true;
        if (await MultiButtonMsgDlg.ShowYesNo(this, "Cannot close wizard while the search is running. Do you want to cancel the search?"))
            cancellation.Cancel();
    }

    #endregion
}

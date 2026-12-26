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
using pwiz.SkylineAvalonia.SettingsUI;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// File > Search > Run Peptide Search, as Skyline's RunPeptideSearchDlg for DDA spectra: the files to search, the FASTA
/// to search, the modifications, the engine and its settings, how the proteins are imported and the full-scan settings,
/// then the run. The run searches, builds the document library from what it found, adds the proteins and starts
/// importing the results, without asking anything. Back returns to a page before it, and a search whose inputs did not
/// change is not run again. DIA searches, MSFragger (which has a license to agree to) and settings presets are not here yet.
/// </summary>
internal sealed class RunPeptideSearchDlg : PeptideSearchWizardDlg
{
    public enum Pages { spectra_page, import_fasta_page, match_modifications_page, dda_search_settings_page, protein_import_page, full_scan_settings_page, dda_search_page }

    private const string RUN_TEXT = "Run";
    private const string IRT_FASTA_SUFFIX = @"-irt";
    private static readonly SearchEngine[] DDA_SEARCH_ENGINES = { SearchEngine.MSAmanda, SearchEngine.MSGFPlus, SearchEngine.Comet, SearchEngine.Tide };

    private readonly Button _back = new() { Content = "< Back", MinWidth = 80, IsEnabled = false };
    private readonly Dictionary<Pages, Control> _pages = new();
    // The document as each page before the current one found it, which Back returns to
    private readonly Stack<SrmDocument> _documentsBefore = new();

    // Files to search page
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

    public RunPeptideSearchDlg(MainWindow mainWindow, ResultsMemoryDocumentContainer container, string documentPath)
        : base(mainWindow, container, documentPath, "Run Peptide Search")
    {
        _importPeptideSearch.IsDDASearch = true;
        _back.Click += (_, _) => PreviousPage();
        _buttons.Children.Insert(0, _back);
        _irtStandards.ItemsSource = Settings.Default.IrtStandardList.ToList();
        _irtStandards.SelectedItem = Settings.Default.IrtStandardList.FirstOrDefault(standard => standard.IsEmpty);

        // The first engine's name, before any is chosen
        _searchEngine.ItemsSource = DDA_SEARCH_ENGINES.Select(EngineDisplayName).ToList();
        _searchEngine.SelectionChanged += (_, _) => InitializeEngine();
        _maxVariableMods.SelectedItem = _document.Settings.PeptideSettings.Modifications.MaxVariableMods;
        _searchEngine.SelectedIndex = 0;
        // As SearchSettingsControl.txtMS1Tolerance_LostFocus
        _ms1Tolerance.LostFocus += (_, _) => GuessUnit(_ms1Tolerance, _ms1ToleranceUnit);
        _ms2Tolerance.LostFocus += (_, _) => GuessUnit(_ms2Tolerance, _ms2ToleranceUnit);
        _additionalSettings.Click += (_, _) => _ = new KeyValueGridDlg("Additional Settings", _importPeptideSearch.SearchEngine.AdditionalSettings.Values).ShowDialog(this);

        _cancelSearch.Click += (_, _) => _cancellation?.Cancel();
        _showTimestamps.IsCheckedChanged += (_, _) => ShowLog();
        Closing += ConfirmCancelRun;
        Closed += (_, _) => _importPeptideSearch.SearchEngine?.Dispose();
        ShowPage(Pages.spectra_page);
    }

    public Pages CurrentPage { get; private set; }

    protected override Workflow WorkflowType => Workflow.dda;

    private SearchEngine SelectedSearchEngine => DDA_SEARCH_ENGINES[Math.Max(0, _searchEngine.SelectedIndex)];

    private static string EngineDisplayName(SearchEngine engine) => engine switch
    {
        SearchEngine.MSAmanda => "MS Amanda",
        SearchEngine.MSGFPlus => "MS-GF+",
        _ => engine.ToString(),
    };

    #region Pages

    private void ShowPage(Pages page)
    {
        CurrentPage = page;
        if (!_pages.TryGetValue(page, out var content))
        {
            content = _pages[page] = page switch
            {
                Pages.spectra_page => CreateSpectraPage(),
                Pages.import_fasta_page => CreateFastaPage(),
                Pages.match_modifications_page => CreateModificationsPage(),
                Pages.dda_search_settings_page => CreateSearchSettingsPage(),
                Pages.protein_import_page => CreateProteinImportPage(),
                Pages.full_scan_settings_page => CreateFullScanSettingsPage(),
                _ => CreateSearchPage(),
            };
        }
        _pageTitle.Text = page switch
        {
            Pages.spectra_page => "Select Files to Search",
            Pages.import_fasta_page => "Select FASTA to Search",
            Pages.match_modifications_page => "Add Modifications",
            Pages.dda_search_settings_page => "Search Settings",
            Pages.protein_import_page => "Configure Protein Import Settings",
            Pages.full_scan_settings_page => "Configure Full-Scan Chromatogram Extraction",
            _ => "DDA Search",
        };
        _pageHost.Content = content;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool running = _cancellation != null;
        _next.Content = CurrentPage switch
        {
            Pages.dda_search_page => FINISH_TEXT,
            Pages.full_scan_settings_page => RUN_TEXT,
            _ => NEXT_TEXT,
        };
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
        ShowPage(CurrentPage - 1);
    }

    private void ShowNextPage(SrmDocument documentBefore)
    {
        _documentsBefore.Push(documentBefore);
        ShowPage(CurrentPage + 1);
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
                return true;
            case Pages.import_fasta_page:
                if (!File.Exists(FastaPath))
                    return ShowError("A FASTA file is required for the DDA search.", _fastaFile);
                _document = UpdateDigestSettings(_document);
                return true;
            case Pages.match_modifications_page:
                UpdateModificationSettings();
                return true;
            case Pages.dda_search_settings_page:
                return await SaveSearchSettings();
            case Pages.protein_import_page:
                return _proteinOptions!.GetSettings(this) != null;
            case Pages.full_scan_settings_page:
                // The modifications may have changed since the search settings page gave them to the engine
                SetEngineModifications();
                return UpdateFullScanSettings() && await PrepareSearchFasta() && await AskOverwriteDocumentLibrary();
            default:
                return false;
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
        return panel;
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
        _additionalSettings.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(_additionalSettings);
        return panel;
    }

    // As SearchSettingsControl.InitializeEngine
    private void InitializeEngine()
    {
        _importPeptideSearch.SearchEngine?.Dispose();
        AbstractDdaSearchEngine engine = SelectedSearchEngine switch
        {
            SearchEngine.MSAmanda => new MSAmandaSearchWrapper(),
            SearchEngine.MSGFPlus => new MsgfPlusSearchEngine(),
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
        var requiredFiles = SelectedSearchEngine switch
        {
            SearchEngine.MSAmanda => MSAmandaSearchWrapper.FilesToDownload,
            SearchEngine.MSGFPlus => MsgfPlusSearchEngine.FilesToDownload,
            SearchEngine.Comet => CometSearchEngine.FilesToDownload,
            _ => TideSearchEngine.FilesToDownload,
        };
        var missingTool = SimpleFileDownloader.SearchToolsConfiguredButMissing(requiredFiles).FirstOrDefault();
        if (missingTool != null)
            return ShowError(string.Format(CultureInfo.CurrentCulture, "The search tool {0} was not found.", missingTool.Path), _searchEngine);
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

    #region Protein import and full-scan settings pages

    private Control CreateProteinImportPage()
    {
        _proteinOptions = new ProteinAssociationOptionsControl(_document.Settings.PeptideSettings.ProteinAssociationSettings, true);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 10 };
        panel.Children.Add(_proteinOptions);
        panel.Children.Add(_includeAmbiguousMatches);
        return panel;
    }

    private Control CreateFullScanSettingsPage()
    {
        InitializeFullScanSettings();
        return CreateFullScanPage();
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
            IncludeAmbiguousMatches = _includeAmbiguousMatches.IsChecked == true,
            OverwriteDocumentLibrary = _overwriteDocumentLibrary,
            SearchResultIsLibrary = _importPeptideSearch.SearchEngine.SearchResultIsLibrary,
            IrtStandard = IrtStandard,
            FastaPath = FastaPath,
            ParsimonySettings = _proteinOptions!.GetSettings(this),
        });
        var document = _document;
        try
        {
            _importPeptideSearch.DdaConverter = null;
            _importPeptideSearch.PrepareSearch(document, _searchFiles, _searchFastaPath, () => new MsconvertDdaConverter(_importPeptideSearch));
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
            if (document.PeptideGroups.Any(nodeGroup => nodeGroup.IsProtein))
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

    /// <summary>What the search reads, as RunPeptideSearchDlg.GetSearchFingerprint, to tell whether running it again would differ.</summary>
    private string GetSearchFingerprint()
    {
        var settings = _document.Settings.PeptideSettings;
        var parts = new List<object?>
        {
            SelectedSearchEngine, FastaPath, File.GetLastWriteTimeUtc(FastaPath).Ticks,
            _searchFastaPath, File.GetLastWriteTimeUtc(_searchFastaPath!).Ticks,
            settings.Enzyme.Name, settings.Enzyme.GetHashCode(), settings.DigestSettings.MaxMissedCleavages,
            _ms1Tolerance.Text, _ms1ToleranceUnit.SelectedItem, _ms2Tolerance.Text, _ms2ToleranceUnit.SelectedItem,
            _fragmentIons.SelectedItem, _ms2Analyzer.SelectedItem, _maxVariableMods.SelectedItem, CutoffScore,
            SearchSettingsPreset.SerializeAdditionalSettings(_importPeptideSearch.SearchEngine.AdditionalSettings),
        };
        parts.AddRange(_searchFiles);
        parts.AddRange(settings.Modifications.StaticModifications.Concat(settings.Modifications.AllHeavyModifications)
            .Select(mod => mod.Name + @":" + mod.GetHashCode()));
        return string.Join(@"|", parts.Select(part => Convert.ToString(part, CultureInfo.InvariantCulture)));
    }

    private void ApplyResult(RunPeptideSearchPipeline.Result result)
    {
        Settings.Default.SpectralLibraryList = Settings.Default.SpectralLibraryList.ChangeInsert(0, result.LibrarySpec);
        if (result.RetentionTimePredictor != null)
            ImportPeptideSearch.SaveRetentionTimePredictor(result.RetentionTimePredictor);
        var namedResults = ImportPeptideSearch.EnsureUniqueNames(_resultsFiles)
            .Select(file => new KeyValuePair<string, MsDataFileUri[]>(file.Name, new[] { MsDataFileUri.Parse(file.Path) })).ToList();
        _mainWindow.DocumentWindow.ModifyDocument("Run Peptide Search",
            _ => ResultsImport.AddResults(result.Document, _documentPath, namedResults, ExportOptimize.NONE, false),
            AuditLogEntry.SettingsLogFunction);
        _document = result.Document;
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

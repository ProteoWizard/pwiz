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

using pwiz.Skyline.Model.Irt;
using pwiz.SkylineAvalonia.SettingsUI;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.BiblioSpec;
using pwiz.Common.Chemistry;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// File > Import > Peptide Search, as Skyline's ImportPeptideSearchDlg for peptide search results: the document
/// library built from the search files, the results files the library's spectra came from found beside the
/// document (for DIA, the runs the user chooses), the modifications the search used, the transition settings, the
/// full-scan settings and, unless the library is filtered for the document's peptides, a FASTA file of proteins.
/// Finish imports the results files into replicates. Each page shows alone, and Next takes the page's choices into the wizard's copy of the
/// document, as Skyline's wizard keeps a stack of them; the library is added to the open document as soon as it
/// is built, as Skyline adds it, with iRT values when the user chooses an iRT standard. An existing library
/// can be used instead of building one. <see cref="RunPeptideSearchDlg"/> runs a search itself.
/// </summary>
internal sealed class ImportPeptideSearchDlg : PeptideSearchWizardDlg
{
    public enum Pages { spectra_page, chromatograms_page, match_modifications_page, transition_settings_page, full_scan_settings_page, import_fasta_page }

    private readonly HashSet<Pages> _pagesToSkip = new();

    // Spectral library page
    private readonly RadioButton _workflowDda = new() { Content = "DDA with MS1 filtering", GroupName = "Workflow", IsChecked = true };
    private readonly RadioButton _workflowPrm = new() { Content = "PRM", GroupName = "Workflow" };
    private readonly RadioButton _workflowDia = new() { Content = "DIA", GroupName = "Workflow" };
    private readonly RadioButton _newLibrary = new() { Content = "_Build", GroupName = "Library", IsChecked = true };
    private readonly RadioButton _existingLibrary = new() { Content = "_Use existing", GroupName = "Library" };
    private readonly TextBox _libraryPath = new() { MinWidth = 420 };
    private readonly StackPanel _newLibraryPanel = new() { Spacing = 6 };
    private readonly StackPanel _existingLibraryPanel = new() { Spacing = 6, IsVisible = false };
    private SearchedFiles? _searchedFiles;
    private readonly BuildLibraryGridView _searchFiles = new() { Height = 160, MinWidth = 520 };
    private readonly ComboBox _irtStandards = new() { MinWidth = 220 };
    private readonly CheckBox _filterForDocumentPeptides = new() { Content = "Filter for document peptides" };
    private readonly CheckBox _includeAmbiguousMatches = new() { Content = "Include ambiguous matches" };

    // Chromatograms page
    private readonly ListBox _resultsFilesFound = new() { Height = 140, MinWidth = 520 };
    private readonly ListBox _resultsFilesMissing = new() { Height = 80, MinWidth = 520 };
    private readonly StackPanel _missingPanel = new() { Spacing = 6 };
    private readonly CheckBox _excludeSourceFiles = new() { Name = "cbExcludeSourceFiles", Content = "Exclude spectrum source files" };
    private List<ImportPeptideSearch.FoundResultsFile> _foundResultsFiles = new();
    private readonly ComboBox _simultaneousFiles = new() { MinWidth = 140, ItemsSource = new[] { "One at a time", "Several", "Many" } };
    private readonly CheckBox _autoRetry = new() { Content = "Retry after import failure" };
    // For DIA, as Skyline's ImportResultsDIAControl: runs the user chooses
    private bool _chooseResultsFiles;
    // Whether the search results have peak boundaries, which leave no peaks for decoys to help choose
    private bool _hasPeakBoundaries;
    private readonly ListBox _resultsFiles = new() { Height = 200, MinWidth = 520, SelectionMode = SelectionMode.Multiple };
    private readonly CheckBox _gpf = new() { Content = "Gas phase fractionation" };

    // Modifications page
    private readonly CheckedListBox _modifications = new() { Height = 140, MinWidth = 520 };
    private readonly ListBox _unmatched = new() { Height = 80, MinWidth = 520 };
    private List<StaticMod> _matchedMods = new();

    // FASTA page
    private readonly TextBox _fastaFile = new() { MinWidth = 420 };
    private readonly ComboBox _decoyMethod = new()
    {
        MinWidth = 180, ItemsSource = new[] { string.Empty, DecoyGeneration.SHUFFLE_SEQUENCE, DecoyGeneration.REVERSE_SEQUENCE }, SelectedIndex = 0,
    };
    private readonly SettingsUI.GlobalQValueFilterPanel _qValueFilter = new();
    private readonly TextBox _numDecoys = new() { Width = 60, IsEnabled = false, Text = 1.ToString(CultureInfo.CurrentCulture) };
    private readonly CheckBox _autoTrain = new() { Content = "Automatically train mProphet model", IsEnabled = false };

    public ImportPeptideSearchDlg(MainWindow mainWindow, ResultsMemoryDocumentContainer container, string documentPath,
        Workflow workflow = Workflow.dda)
        : base(mainWindow, container, documentPath, "Import Peptide Search")
    {
        _excludeSourceFiles.IsCheckedChanged += (_, _) => UpdateFoundResultsFiles();
        _workflowPrm.IsChecked = workflow == Workflow.prm;
        _workflowDia.IsChecked = workflow == Workflow.dia;
        _workflowDda.IsChecked = workflow == Workflow.dda;
        _searchFiles.FilesChanged += (_, _) => UpdateSpectraPageReady();
        Closed += (_, _) => _searchFiles.Cancel();
        _irtStandards.ItemsSource = Settings.Default.IrtStandardList.ToList();
        _irtStandards.SelectedItem = Settings.Default.IrtStandardList.FirstOrDefault(standard => standard.IsEmpty);
        _decoyMethod.SelectionChanged += (_, _) => UpdateDecoyMethod();
        _autoTrain.IsCheckedChanged += (_, _) => CheckAutoTrain();
        _simultaneousFiles.SelectedIndex = Math.Clamp(Settings.Default.ImportResultsSimultaneousFiles, 0, 2);
        _autoRetry.IsChecked = Settings.Default.ImportResultsDoAutoRetry;
        _existingLibrary.IsCheckedChanged += (_, _) =>
        {
            _existingLibraryPanel.IsVisible = UseExistingLibrary;
            _newLibraryPanel.IsVisible = !UseExistingLibrary;
            UpdateSpectraPageReady();
        };
        _libraryPath.TextChanged += (_, _) => UpdateSpectraPageReady();
        ShowPage(Pages.spectra_page);
    }

    /// <summary>What a search already run read and made: its library, its files, and how it digested its FASTA file.</summary>
    public sealed record SearchedFiles(string LibraryPath, IReadOnlyList<ImportPeptideSearch.FoundResultsFile> ResultsFiles,
        string FastaPath, string? EnzymeName, int MaxMissedCleavages);

    /// <summary>The wizard for what a DIA search made, beginning with the files to extract chromatograms from.</summary>
    public ImportPeptideSearchDlg(MainWindow mainWindow, ResultsMemoryDocumentContainer container, string documentPath, SearchedFiles searchedFiles)
        : this(mainWindow, container, documentPath, Workflow.dia)
    {
        _searchedFiles = searchedFiles;
        _existingLibrary.IsChecked = true;
        _libraryPath.Text = searchedFiles.LibraryPath;
        _fastaFile.Text = searchedFiles.FastaPath;
        Opened += async (_, _) => await AddExistingLibrary();
    }

    private bool UseExistingLibrary => _existingLibrary.IsChecked == true;

    private void UpdateSpectraPageReady()
    {
        if (CurrentPage == Pages.spectra_page)
            _next.IsEnabled = IsSpectraPageReady;
    }

    public Pages CurrentPage { get; private set; }

    protected override Workflow WorkflowType => _workflowPrm.IsChecked == true ? Workflow.prm
        : _workflowDia.IsChecked == true ? Workflow.dia : Workflow.dda;

    // As ImportPeptideSearchDlg.FastaOptional: the FASTA page shows only when not filtering for the document's
    // peptides, and a document without peptides needs the FASTA's
    private bool FastaOptional => _document.PeptideCount > 0;

    private Pages LastPage => Enum.GetValues<Pages>().Last(page => !_pagesToSkip.Contains(page));

    private void ShowPage(Pages page)
    {
        CurrentPage = page;
        (string title, Control content) = page switch
        {
            Pages.spectra_page => ("Build Spectral Library", CreateSpectraPage()),
            Pages.chromatograms_page => ("Extract Chromatograms", CreateChromatogramsPage()),
            Pages.match_modifications_page => ("Add Modifications", CreateModificationsPage()),
            Pages.transition_settings_page => ("Configure Transition Settings", CreateTransitionSettingsPage()),
            Pages.full_scan_settings_page => ("Configure Full-Scan Settings", CreateFullScanPage()),
            _ => (FastaOptional ? "Import FASTA (optional)" : "Import FASTA (required)", CreateFastaPage()),
        };
        _pageTitle.Text = title;
        _pageHost.Content = content;
        _next.Content = page == LastPage ? FINISH_TEXT : NEXT_TEXT;
        _next.IsEnabled = page != Pages.spectra_page || IsSpectraPageReady;
    }

    private void ShowNextPage()
    {
        var next = Enum.GetValues<Pages>().First(page => page > CurrentPage && !_pagesToSkip.Contains(page));
        ShowPage(next);
    }

    protected override void NextPage()
    {
        switch (CurrentPage)
        {
            case Pages.spectra_page:
                if (UseExistingLibrary)
                    _ = AddExistingLibrary();
                else
                    BuildPeptideSearchLibrary();
                return;
            case Pages.chromatograms_page:
                _importPeptideSearch.IsGpfData = _chooseResultsFiles && _gpf.IsChecked == true;
                ConfirmResultsFilesThen(ShowRemovePrefixDialog);
                return;
            case Pages.match_modifications_page:
                UpdateModificationSettings();
                break;
            case Pages.transition_settings_page:
                if (!UpdateTransitionSettings())
                    return;
                break;
            case Pages.full_scan_settings_page:
                if (!UpdateFullScanSettings())
                    return;
                break;
        }
        if (CurrentPage == LastPage)
            _ = WizardFinish();
        else
            ShowNextPage();
    }

    #region Spectral library page

    private Control CreateSpectraPage()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = "Workflow:" });
        var workflows = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(8, 0, 0, 0) };
        workflows.Children.Add(_workflowDda);
        workflows.Children.Add(_workflowPrm);
        workflows.Children.Add(_workflowDia);
        panel.Children.Add(workflows);
        var libraries = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(8, 0, 0, 0) };
        libraries.Children.Add(_newLibrary);
        libraries.Children.Add(_existingLibrary);
        panel.Children.Add(new TextBlock { Text = "Spectral library:" });
        panel.Children.Add(libraries);
        var browse = new Button { Content = "Browse..." };
        browse.Click += async (_, _) =>
        {
            if (await EditLibraryDlg.AskLibraryPath(this, FileDialogs) is { } path)
                _libraryPath.Text = path;
        };
        var libraryRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        libraryRow.Children.Add(_libraryPath);
        libraryRow.Children.Add(browse);
        _existingLibraryPanel.Children.Add(Field("Path:", libraryRow));
        panel.Children.Add(_existingLibraryPanel);
        panel.Children.Add(_newLibraryPanel);
        _newLibraryPanel.Children.Add(new TextBlock { Text = "Result files:", Margin = new Thickness(0, 6, 0, 0) });
        _newLibraryPanel.Children.Add(_searchFiles);
        var addFiles = new Button { Content = "Add Files..." };
        addFiles.Click += (_, _) => AddFiles();
        var removeFiles = new Button { Content = "Remove Files" };
        removeFiles.Click += (_, _) => _searchFiles.RemoveFile();
        var fileButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        fileButtons.Children.Add(addFiles);
        fileButtons.Children.Add(removeFiles);
        _newLibraryPanel.Children.Add(fileButtons);
        _newLibraryPanel.Children.Add(Field("iRT standard peptides:", _irtStandards));
        _newLibraryPanel.Children.Add(_includeAmbiguousMatches);
        panel.Children.Add(_filterForDocumentPeptides);
        return panel;
    }

    /// <summary>As BuildPeptideSearchLibraryControl.IsReady: a library, or files, each with its score type and threshold.</summary>
    private bool IsSpectraPageReady => UseExistingLibrary ? !string.IsNullOrWhiteSpace(_libraryPath.Text) : _searchFiles.IsReady;

    /// <summary>
    /// As BuildPeptideSearchLibraryControl.AddExistingLibrary: the library joins the settings lists and the open document,
    /// with a retention time predictor for its iRT values when the user wants one, and the pages that follow are set up for it.
    /// </summary>
    private async Task AddExistingLibrary()
    {
        string libraryPath = (_libraryPath.Text ?? string.Empty).Trim();
        if (EditLibraryDlg.GetLibraryPathError(libraryPath) is { } error)
        {
            _libraryPath.Focus();
            await MessageDlg.Show(this, error);
            return;
        }
        _next.IsEnabled = false;
        try
        {
            var document = _mainWindow.Document!;
            var librarySpecs = document.Settings.PeptideSettings.Libraries.LibrarySpecs;
            var spec = librarySpecs.FirstOrDefault(existing => existing.FilePath == libraryPath);
            if (spec == null && Equals(Path.GetFullPath(libraryPath), Path.GetFullPath(BiblioSpecLiteSpec.GetLibraryFileName(_documentPath))))
            {
                spec = new BiblioSpecLiteSpec(Path.GetFileNameWithoutExtension(_documentPath), libraryPath).ChangeDocumentLibrary(true);
                Settings.Default.SpectralLibraryList = Settings.Default.SpectralLibraryList.ChangeInsert(0, spec);
            }
            spec ??= Settings.Default.SpectralLibraryList.FirstOrDefault(existing => existing.FilePath == libraryPath);
            if (spec == null)
            {
                var existingNames = Settings.Default.SpectralLibraryList.Select(existing => existing.Name)
                    .Concat(librarySpecs.Select(existing => existing.Name)).ToHashSet();
                spec = LibrarySpec.CreateFromPath(Helpers.GetUniqueName(Path.GetFileNameWithoutExtension(libraryPath), existingNames), libraryPath);
                if (spec == null)
                {
                    await MessageDlg.Show(this, string.Format(CultureInfo.CurrentCulture, "The file {0} is not a supported spectral library file format.", libraryPath));
                    return;
                }
                Settings.Default.SpectralLibraryList = Settings.Default.SpectralLibraryList.ChangeValue(spec);
            }
            bool loaded = false;
            if (!await LongWaitDlg.PerformWork(this, "Loading Library", "Loading Library", broker => new ProgressWaitBroker(monitor =>
                    loaded = _importPeptideSearch.LoadPeptideSearchLibrary(_container.LibraryManager, spec, monitor)).PerformWork(broker)))
                return;
            if (!loaded)
            {
                await MessageDlg.Show(this, string.Format(CultureInfo.CurrentCulture, "An error occurred attempting to import the {0} library.", spec.Name));
                return;
            }
            if (!librarySpecs.Contains(spec))
            {
                var docNew = _importPeptideSearch.AddDocumentSpectralLibrary(document, spec);
                if (docNew == null)
                    return;
                if (LibraryIrts.HasIrts(_importPeptideSearch.DocLib) && await MultiButtonMsgDlg.ShowYesNo(this,
                        "This library contains iRT values. Do you want to create a retention time predictor with these values?"))
                {
                    docNew = ImportPeptideSearch.AddRetentionTimePredictor(docNew, spec);
                }
                _mainWindow.DocumentWindow.ModifyDocument("Add spectral library", _ => docNew, AuditLogEntry.SettingsLogFunction);
            }
            _document = _mainWindow.Document!;
            InitializeLaterPages();
            ShowNextPage();
        }
        catch (Exception x)
        {
            await MessageDlg.Show(this, x.Message);
        }
        finally
        {
            _next.IsEnabled = CurrentPage != Pages.spectra_page || IsSpectraPageReady;
        }
    }

    /// <summary>As BuildPeptideSearchLibraryControl's Add Files.</summary>
    private async void AddFiles()
    {
        var paths = await FileDialogs.ShowOpenFilesDialog(this, new FileDialogOptions
        {
            Title = "Add Input Files",
            Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter("Matched Peptides", LibraryInputFiles.Extensions)),
        });
        await _searchFiles.AddFiles(paths);
    }

    /// <summary>
    /// As BuildPeptideSearchLibraryControl.BuildPeptideSearchLibrary and ImportPeptideSearchDlg.NextPage for the
    /// spectra page: BlibBuild builds the document library beside the document, on another thread, with the
    /// progress in the status bar; the library joins the settings lists and the open document, as one change;
    /// then the pages that follow are set up for it.
    /// </summary>
    private async void BuildPeptideSearchLibrary()
    {
        var thresholdsByFile = await _searchFiles.GetThresholds(this);
        if (thresholdsByFile == null)
            return;
        _importPeptideSearch.SearchFilenames = _searchFiles.FilePaths.ToArray();
        BiblioSpecLiteBuilder builder;
        try
        {
            builder = _importPeptideSearch.GetLibBuilder(_document, _documentPath, _includeAmbiguousMatches.IsChecked == true);
        }
        catch (Exception x)
        {
            _ = MessageDlg.Show(this, x.Message);
            return;
        }
        builder.ScoreThresholdsByFile = thresholdsByFile;
        ImportPeptideSearch.ClosePeptideSearchLibraryStreams(_document);
        _next.IsEnabled = false;
        var monitor = new MainWindow.StatusBarProgressMonitor(_mainWindow);
        var libraryManager = _container.LibraryManager;
        _ = Task.Run(() =>
        {
            var buildState = new LibraryManager.BuildState(null, null);
            if (!libraryManager.BuildLibraryBackground(_container, builder, monitor, buildState))
                return false;
            var docLibSpec = builder.LibrarySpec.ChangeDocumentLibrary(true);
            return _importPeptideSearch.LoadPeptideSearchLibrary(libraryManager, docLibSpec, monitor);
        }).ContinueWith(task =>
        {
            if (task.Exception != null || !task.Result)
            {
                _next.IsEnabled = true;
                string message = string.Format(CultureInfo.CurrentCulture, "Failed to build the library {0}.",
                    Path.GetFileName(BiblioSpecLiteSpec.GetLibraryFileName(_documentPath)));
                if (task.Exception != null)
                    message = TextUtil.LineSeparate(message, task.Exception.GetBaseException().Message);
                _ = MessageDlg.Show(this, message);
                return;
            }
            AddLibrary(builder);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As BuildPeptideSearchLibraryControl.BuildPeptideSearchLibrary once the library is built: iRT values for the
    /// standard chosen are added to it, and the library, with a retention time predictor for them, to the document.
    /// </summary>
    private async void AddLibrary(BiblioSpecLiteBuilder builder)
    {
        try
        {
            var docLibSpec = builder.LibrarySpec.ChangeDocumentLibrary(true);
            Settings.Default.SpectralLibraryList = Settings.Default.SpectralLibraryList.ChangeInsert(0, docLibSpec);
            IrtStandard? irtStandard = null;
            if (_irtStandards.SelectedItem is IrtStandard { IsEmpty: false } standardChosen)
                irtStandard = await LibraryIrts.AddIrts(this, _importPeptideSearch.DocLib, docLibSpec, standardChosen);
            var docNew = _importPeptideSearch.AddDocumentSpectralLibrary(_mainWindow.Document!, docLibSpec);
            if (irtStandard != null)
                docNew = ImportPeptideSearch.AddRetentionTimePredictor(docNew, docLibSpec);
            _mainWindow.DocumentWindow.ModifyDocument("Add document spectral library", _ => docNew,
                AuditLogEntry.SettingsLogFunction);
            _document = _mainWindow.Document!;
            _importPeptideSearch.IrtStandard = irtStandard;
            if (!string.IsNullOrEmpty(builder.AmbiguousMatchesMessage))
                await MessageDlg.Show(this, builder.AmbiguousMatchesMessage);
            InitializeLaterPages();
            ShowNextPage();
        }
        catch (Exception x)
        {
            await MessageDlg.Show(this, x.Message);
        }
        finally
        {
            _next.IsEnabled = CurrentPage != Pages.spectra_page || IsSpectraPageReady;
        }
    }

    /// <summary>As ImportPeptideSearchDlg.NextPage once the library is built: what the later pages start with.</summary>
    private void InitializeLaterPages()
    {
        _importPeptideSearch.SpectrumSourceFiles.Clear();
        _importPeptideSearch.InitializeSpectrumSourceFiles(_document);
        _importPeptideSearch.UpdateSpectrumSourceFilesFromDirs(
            _importPeptideSearch.GetDirsToSearch(Path.GetDirectoryName(_documentPath)), false, null);
        _foundResultsFiles = _importPeptideSearch.GetFoundResultsFiles(ExcludeSourceFiles).ToList();
        // As ImportPeptideSearchDlg.NextPage: for DIA the results are runs the user chooses, not the runs the library's
        // spectra came from, unless the search results are peak boundaries or the library's spectra are DIA
        _hasPeakBoundaries = !UseExistingLibrary && _searchFiles.FilePaths.All(path => path.EndsWith(BiblioSpecLiteBuilder.EXT_TSV));
        bool librarySpectraDia = _importPeptideSearch.DocLib.LibraryDetails.DataFiles.All(dataFile =>
            dataFile.WorkflowType == pwiz.Skyline.Model.Lib.WorkflowType.DIA);
        _chooseResultsFiles = WorkflowType == Workflow.dia && !_hasPeakBoundaries && !librarySpectraDia;
        if (_searchedFiles != null)
            _foundResultsFiles = _searchedFiles.ResultsFiles.ToList();
        else if (_chooseResultsFiles)
            _foundResultsFiles.Clear();

        _importPeptideSearch.InitializeModifications(_document);
        _importPeptideSearch.UpdateModificationMatches(_document);
        _matchedMods = _importPeptideSearch.GetMatchedMods().ToList();

        InitializeTransitionSettings();
        InitializeFullScanSettings();

        _pagesToSkip.Clear();
        if (_filterForDocumentPeptides.IsChecked == true)
            _pagesToSkip.Add(Pages.import_fasta_page);
        if (IsDdaWorkflow)
            _pagesToSkip.Add(Pages.transition_settings_page);
        // The search's own library has no modifications the document lacks
        if (_searchedFiles != null)
            _pagesToSkip.Add(Pages.match_modifications_page);
    }

    #endregion

    #region Chromatograms page

    /// <summary>
    /// As Skyline's ImportResultsControl: the results files found for the library's spectra and those still missing;
    /// or, for DIA, as ImportResultsDIAControl: the results files the user chooses with Browse... and removes with
    /// Remove, and whether they are gas phase fractions. Both also choose how many files import at once and whether
    /// an import that fails is retried.
    /// </summary>
    private Control CreateChromatogramsPage()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        if (_chooseResultsFiles)
        {
            panel.Children.Add(new TextBlock { Text = "Results files:" });
            UpdateResultsFiles();
            panel.Children.Add(_resultsFiles);
            panel.Children.Add(_gpf);
            var browse = new Button { Content = "Browse...", MinWidth = 80 };
            browse.Click += (_, _) => BrowseResultsFiles();
            var remove = new Button { Content = "Remove", MinWidth = 80 };
            remove.Click += (_, _) => RemoveResultsFiles();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            buttons.Children.Add(browse);
            buttons.Children.Add(remove);
            panel.Children.Add(buttons);
            AddImportOptions(panel);
            return panel;
        }
        panel.Children.Add(new TextBlock { Text = "Results files found:" });
        panel.Children.Add(_resultsFilesFound);
        _missingPanel.Children.Clear();
        _missingPanel.Children.Add(new TextBlock { Text = "Missing results files:" });
        _missingPanel.Children.Add(_resultsFilesMissing);
        panel.Children.Add(_missingPanel);
        // The files a search was of are the results
        if (_searchedFiles == null)
        {
            var browse = new Button { Content = "Browse...", MinWidth = 80 };
            browse.Click += async (_, _) => await BrowseMissingResultsFiles();
            var find = new Button { Content = "Find...", MinWidth = 80 };
            find.Click += async (_, _) => await FindMissingResultsFiles();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            buttons.Children.Add(browse);
            buttons.Children.Add(find);
            _missingPanel.Children.Add(buttons);
            panel.Children.Add(_excludeSourceFiles);
        }
        ShowFoundResultsFiles();
        AddImportOptions(panel);
        return panel;
    }

    // As ImportResultsControl.UpdateResultsFilesUI
    private void ShowFoundResultsFiles()
    {
        _resultsFilesFound.ItemsSource = _foundResultsFiles.Select(file => file.Path).ToList();
        var missing = _importPeptideSearch.GetMissingResultsFiles(ExcludeSourceFiles).ToList();
        _resultsFilesMissing.ItemsSource = missing;
        _missingPanel.IsVisible = missing.Count > 0;
        _excludeSourceFiles.IsVisible = _importPeptideSearch.SpectrumSourceFiles.Values.Any(file => file.HasExactMatch);
    }

    private bool ExcludeSourceFiles => _excludeSourceFiles.IsChecked == true;

    private void UpdateFoundResultsFiles()
    {
        _foundResultsFiles = _importPeptideSearch.GetFoundResultsFiles(ExcludeSourceFiles).ToList();
        ShowFoundResultsFiles();
    }

    /// <summary>As ImportResultsControl.browseToResultsFileButton_Click: the files chosen are the missing ones of the same names.</summary>
    private async Task BrowseMissingResultsFiles()
    {
        var chosen = new List<ImportPeptideSearch.FoundResultsFile>();
        await BrowseResultsFiles(chosen);
        foreach (var file in chosen)
            _importPeptideSearch.TryMatch(file.Path, true);
        if (chosen.Count > 0)
            UpdateFoundResultsFiles();
    }

    /// <summary>As ImportResultsControl.findResultsFilesButton_Click: looks for the files in a folder and the folders in it.</summary>
    private async Task FindMissingResultsFiles()
    {
        if (await FileDialogs.ShowFolderDialog(this, "Results Directory", Path.GetDirectoryName(Path.GetDirectoryName(_documentPath))) is not { } folder)
            return;
        try
        {
            await LongWaitDlg.PerformWork(this, "Searching for Results Files", string.Empty, broker =>
                _importPeptideSearch.UpdateSpectrumSourceFilesFromDirs(new[] { folder }.Concat(ImportPeptideSearch.GetSubdirectories(folder)), true, broker));
        }
        catch (Exception x)
        {
            await MessageDlg.Show(this, "An error occurred attempting to find results files." + Environment.NewLine + x.Message);
        }
        UpdateFoundResultsFiles();
        if (_importPeptideSearch.GetMissingResultsFiles(ExcludeSourceFiles).Any())
            await MessageDlg.Show(this, "Could not find all the missing results files.");
    }

    private void AddImportOptions(Panel panel)
    {
        panel.Children.Add(Field("Files to import simultaneously:", _simultaneousFiles));
        panel.Children.Add(_autoRetry);
    }

    private async void BrowseResultsFiles()
    {
        await BrowseResultsFiles(_foundResultsFiles);
        UpdateResultsFiles();
    }

    /// <summary>The results files selected in the list leave it.</summary>
    private void RemoveResultsFiles()
    {
        foreach (int index in _resultsFiles.Selection.SelectedIndexes.OrderByDescending(index => index).ToList())
            _foundResultsFiles.RemoveAt(index);
        UpdateResultsFiles();
    }

    private void UpdateResultsFiles()
    {
        _resultsFiles.ItemsSource = _foundResultsFiles.Select(file => file.Name).ToList();
    }

    /// <summary>
    /// As ImportPeptideSearchDlg.NextPage on the chromatograms page: with no results files, does
    /// <paramref name="action"/> only once the user agrees to make a template document without results.
    /// </summary>
    private void ConfirmResultsFilesThen(Action action)
    {
        if (_foundResultsFiles.Count > 0)
        {
            action();
            return;
        }
        MultiButtonMsgDlg.ShowYesNo(this, "No results files were specified. Are you sure you want to continue? Continuing will create a template document with no imported results.")
            .ContinueWith(task =>
            {
                if (task.Result)
                    action();
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As ImportPeptideSearchDlg.ShowRemovePrefixDialog: when the replicate names the files give share a prefix or
    /// a suffix, whether to remove it, in an <see cref="ImportResultsNameDlg"/>; then the next page.
    /// </summary>
    private void ShowRemovePrefixDialog()
    {
        AskRemovePrefix(_foundResultsFiles.Select(file => Path.GetFileNameWithoutExtension(file.Name)).ToArray()).ContinueWith(task =>
        {
            if (task.Result is { } rename)
            {
                _foundResultsFiles = _foundResultsFiles.Select(file => new ImportPeptideSearch.FoundResultsFile(
                    rename(Path.GetFileNameWithoutExtension(file.Name)), file.Path)).ToList();
            }
            ShowNextPage();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    #endregion

    #region Modifications page

    private Control CreateModificationsPage()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        panel.Children.Add(new TextBlock
        {
            Text = "The imported search results appear to contain the modifications listed below. Please select the ones you wish to add to the document:",
            TextWrapping = TextWrapping.Wrap,
        });
        _modifications.SetItems(_matchedMods.Select(ModificationText), new HashSet<string>());
        panel.Children.Add(_modifications);
        // As MatchModificationsControl.cbSelectAll_CheckedChanged
        var selectAll = new CheckBox { Content = "Select / deselect _all" };
        selectAll.IsCheckedChanged += (_, _) =>
            _modifications.SetCheckedTexts(selectAll.IsChecked == true ? _modifications.Texts.ToHashSet() : new HashSet<string>());
        panel.Children.Add(selectAll);
        var unmatched = _importPeptideSearch.GetUnmatchedSequences();
        if (unmatched != null && unmatched.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = "The following modifications could not be interpreted." });
            _unmatched.ItemsSource = unmatched;
            panel.Children.Add(_unmatched);
        }
        return panel;
    }

    /// <summary>
    /// As MatchModificationsControl.ListBoxModification.ToString for a search result's modification: its name,
    /// then its residues and mass, as "Phospho (ST) = ST[80]".
    /// </summary>
    private static string ModificationText(StaticMod mod)
    {
        char aa = mod.AAs?.FirstOrDefault() ?? '\0';
        double modMass = AbstractModificationMatcher.GetDefaultModMass(aa, mod);
        string residues = mod.AAs + @"[" + Math.Round(modMass, 1) + @"]";
        return string.Format(pwiz.Skyline.Properties.Resources.AbstractModificationMatcherFoundMatches__0__equals__1__, mod.Name, residues);
    }

    /// <summary>As MatchModificationsControl.AddCheckedModifications for search results: only adds what is checked.</summary>
    private void UpdateModificationSettings()
    {
        var checkedTexts = _modifications.CheckedTexts.ToHashSet();
        if (checkedTexts.Count == 0)
            return;
        var checkedMods = _matchedMods.Where(mod => checkedTexts.Contains(ModificationText(mod))).ToList();
        var structuralMods = _importPeptideSearch.MatcherPepMods.StaticModifications
            .Where(mod => checkedMods.Any(checkedMod => mod.Equivalent(checkedMod))).ToList();
        var heavyMods = _importPeptideSearch.MatcherHeavyMods
            .Where(mod => checkedMods.Any(checkedMod => mod.Equivalent(checkedMod))).ToList();
        var modifications = _document.Settings.PeptideSettings.Modifications;
        var firstHeavyType = modifications.GetHeavyModificationTypes().FirstOrDefault();
        var newMods = modifications.ChangeStaticModifications(structuralMods).ChangeModifications(firstHeavyType, heavyMods);
        var newSettings = _importPeptideSearch.AddModifications(_document, newMods);
        _document = _document.ChangeSettings(newSettings);
        _document.Settings.UpdateDefaultModifications(true, true);
    }

    #endregion

    #region FASTA page

    private Control CreateFastaPage()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        var browse = new Button { Content = "Browse..." };
        browse.Click += (_, _) => FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions { Title = "Import FASTA" })
            .ContinueWith(task =>
            {
                if (task.Result is { } path)
                    _fastaFile.Text = path;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(_fastaFile);
        row.Children.Add(browse);

        panel.Children.Add(CreateDigestFields());
        if (_searchedFiles != null)
        {
            _enzyme.SelectedItem = _searchedFiles.EnzymeName;
            _maxMissedCleavages.SelectedItem = _searchedFiles.MaxMissedCleavages;
        }
        panel.Children.Add(Field("FASTA file:", row));
        if (OffersDecoys)
        {
            panel.Children.Add(Row(Field("Decoy generation method:", _decoyMethod), Field("Decoys per target:", _numDecoys)));
            panel.Children.Add(_autoTrain);
        }
        _qValueFilter.Levels = _document.Settings.PeptideSettings.Libraries.Libraries.Append(_importPeptideSearch.DocLib).Where(library => library != null)
            .SelectMany(library => library.GlobalQValueLevels).Distinct().OrderBy(level => level).ToList();
        panel.Children.Add(_qValueFilter);
        return panel;
    }

    private bool OffersDecoys => WorkflowType == Workflow.dia && !_hasPeakBoundaries;

    private string DecoyMethod => OffersDecoys ? _decoyMethod.SelectedItem as string ?? string.Empty : string.Empty;

    // As ImportFastaControl.cbDecoyMethod_SelectedIndexChanged
    private void UpdateDecoyMethod()
    {
        bool decoys = !string.IsNullOrEmpty(DecoyMethod);
        _numDecoys.IsEnabled = _autoTrain.IsEnabled = decoys;
        if (!decoys)
            _autoTrain.IsChecked = false;
    }

    // As ImportFastaControl.cbAutoTrain_CheckedChanged
    private void CheckAutoTrain()
    {
        if (_autoTrain.IsChecked != true || _foundResultsFiles.Count > 0)
            return;
        _autoTrain.IsChecked = false;
        _ = MessageDlg.Show(this, "Cannot automatically train mProphet model since no results files are being imported. Continue without automatically training an mProphet model, or go back and add at least one results file.");
    }

    // As ImportFastaControl.ValidateDecoySettings
    private bool TryGetDecoysPerTarget(out double decoysPerTarget)
    {
        decoysPerTarget = 0;
        if (string.IsNullOrEmpty(DecoyMethod))
            return true;
        if (!double.TryParse(_numDecoys.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out decoysPerTarget) || decoysPerTarget <= 0)
            return ShowError(pwiz.Skyline.Properties.Resources.ImportFastaControl_ImportFasta_Please_enter_a_valid_number_of_decoys_per_target_greater_than_0_, _numDecoys);
        if (Equals(DecoyMethod, DecoyGeneration.REVERSE_SEQUENCE) && decoysPerTarget > 1)
            return ShowError(pwiz.Skyline.Properties.Resources.ImportFastaControl_ImportFasta_A_maximum_of_one_decoy_per_target_may_be_generated_when_using_reversed_decoys_, _numDecoys);
        return true;
    }

    #endregion

    /// <summary>
    /// As ImportPeptideSearchDlg.WizardFinish: the wizard's document, with the FASTA file's proteins when one is
    /// given, becomes the open one with the results files added as replicates, as one change; the results load
    /// in the background, as File > Import > Results loads them.
    /// </summary>
    private async Task WizardFinish()
    {
        Settings.Default.ImportResultsSimultaneousFiles = _simultaneousFiles.SelectedIndex;
        Settings.Default.ImportResultsDoAutoRetry = _autoRetry.IsChecked == true;
        var namedResults = await ImportResultsLockMassDlg.ChooseLockMass(this, _document, ImportPeptideSearch.EnsureUniqueNames(_foundResultsFiles)
            .Select(file => new KeyValuePair<string, MsDataFileUri[]>(file.Name, new MsDataFileUri[] { new MsDataFilePath(file.Path) }))
            .ToList());
        if (namedResults == null)
            return;
        string? fastaPath = _pagesToSkip.Contains(Pages.import_fasta_page) || string.IsNullOrWhiteSpace(_fastaFile.Text) ? null : _fastaFile.Text;
        // As ImportFastaControl.ImportFasta without FASTA content: a document without peptides needs the FASTA's
        if (fastaPath == null && !_pagesToSkip.Contains(Pages.import_fasta_page) && _document.PeptideCount == 0)
        {
            ShowError(TextUtil.LineSeparate("The document does not contain any peptides.",
                "Please import FASTA to add peptides to the document."), _fastaFile);
            return;
        }
        if (!TryGetDecoysPerTarget(out double decoysPerTarget) || !_qValueFilter.TryGetFilter(this, out var qValueFilter))
            return;
        string decoyMethod = DecoyMethod;
        bool autoTrain = _autoTrain.IsChecked == true;
        var irtStandard = _importPeptideSearch.IrtStandard;
        var document = fastaPath != null ? UpdateDigestSettings(_document) : _document;
        _next.IsEnabled = false;
        var monitor = new MainWindow.StatusBarProgressMonitor(_mainWindow);
        _ = Task.Run(() =>
        {
            if (fastaPath == null)
                return document;
            var docFasta = ImportPeptideSearch.PrepareImportFasta(document);
            docFasta = ImportPeptideSearch.ImportFasta(docFasta, fastaPath, irtStandard, monitor, null, out _, out _, out var newPeptideGroups);
            return qValueFilter == null ? docFasta : qValueFilter.FilterDocument(docFasta, newPeptideGroups);
        }).ContinueWith(task =>
        {
            _next.IsEnabled = true;
            if (task.Exception != null)
            {
                _ = MessageDlg.Show(this, task.Exception.GetBaseException().Message);
                return;
            }
            var docNew = task.Result;
            if (fastaPath == null)
            {
                AddResults(docNew, namedResults);
                return;
            }
            // As ImportFastaControl.ImportFasta: no proteins is an error, else the peptides are associated with them
            if (!docNew.PeptideGroups.Any(nodePepGroup => nodePepGroup.IsProtein))
            {
                _ = MessageDlg.Show(this, "Importing the FASTA did not create any target proteins.");
                return;
            }
            new AssociateProteinsDlg(docNew, fastaPath, irtStandard, decoyMethod, decoysPerTarget).ShowDialog<SrmDocument?>(this).ContinueWith(associateTask =>
            {
                if (associateTask.Result is not { } docAssociated)
                    return;
                var docTrain = ImportPeptideSearch.ChangeAutoTrain(docAssociated, autoTrain);
                if (docTrain == null)
                    _ = MessageDlg.Show(this, ModelResources.ImportPeptideSearch_Cannot_automatically_train_mProphet_model_without_decoys__but_decoy_options_resulted_in_no_decoys_being_generated__Please_increase_number_of_decoys_per_target__or_disable_automatic_training_of_mProphet_model_);
                else
                    AddResults(docTrain, namedResults);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The document becomes the open one with the results files added as replicates, as one change.</summary>
    private void AddResults(SrmDocument docNew, IList<KeyValuePair<string, MsDataFileUri[]>> namedResults)
    {
        _mainWindow.DocumentWindow.ModifyDocument("Import results",
            _ => namedResults.Count > 0
                ? ResultsImport.AddResults(docNew, _documentPath, namedResults, ExportOptimize.NONE, false)
                : docNew,
            AuditLogEntry.SettingsLogFunction);
        Close(true);
    }
}

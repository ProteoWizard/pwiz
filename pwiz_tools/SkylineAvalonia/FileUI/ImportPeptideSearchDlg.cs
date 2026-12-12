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
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// File > Import > Peptide Search, as Skyline's ImportPeptideSearchDlg for peptide search results: the document
/// library built from the search files, the results files the library's spectra came from found beside the
/// document (for DIA, the runs the user chooses), the modifications the search used, the transition settings, the
/// full-scan settings and, unless the library is filtered for the document's peptides, a FASTA file of proteins. Finish imports the results files
/// into replicates. Each page shows alone, and Next takes the page's choices into the wizard's copy of the
/// document, as Skyline's wizard keeps a stack of them; the library is added to the open document as soon as it
/// is built, as Skyline adds it. An existing library, a search Skyline runs itself (DDA search, DIA-NN, Osprey),
/// iRT standards, decoys and the protein association options are not here yet.
/// </summary>
internal sealed class ImportPeptideSearchDlg : Window
{
    public enum Pages { spectra_page, chromatograms_page, match_modifications_page, transition_settings_page, full_scan_settings_page, import_fasta_page }

    public enum Workflow { dda, prm, dia }

    private readonly MainWindow _mainWindow;
    private readonly ResultsMemoryDocumentContainer _container;
    private readonly string _documentPath;
    private readonly ImportPeptideSearch _importPeptideSearch = new();
    // The wizard's copy of the document, changed by each page's Next
    private SrmDocument _document;
    private readonly HashSet<Pages> _pagesToSkip = new();

    private readonly ContentControl _pageHost = new();
    private readonly TextBlock _pageTitle = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new Thickness(12, 10, 12, 4) };
    private readonly Button _next = new() { Content = NEXT_TEXT, MinWidth = 80, IsDefault = true };
    private const string NEXT_TEXT = "Next >";
    private const string FINISH_TEXT = "Finish";

    // Spectral library page
    private readonly RadioButton _workflowDda = new() { Content = "DDA with MS1 filtering", GroupName = "Workflow", IsChecked = true };
    private readonly RadioButton _workflowPrm = new() { Content = "PRM", GroupName = "Workflow" };
    private readonly RadioButton _workflowDia = new() { Content = "DIA", GroupName = "Workflow" };
    private readonly ListBox _searchFiles = new() { Height = 160, MinWidth = 520 };
    private readonly CheckBox _filterForDocumentPeptides = new() { Content = "Filter for document peptides" };
    private readonly CheckBox _includeAmbiguousMatches = new() { Content = "Include ambiguous matches" };
    private readonly List<SearchFile> _files = new();

    // Chromatograms page
    private readonly ListBox _resultsFilesFound = new() { Height = 140, MinWidth = 520 };
    private readonly ListBox _resultsFilesMissing = new() { Height = 80, MinWidth = 520 };
    private List<ImportPeptideSearch.FoundResultsFile> _foundResultsFiles = new();
    private readonly ComboBox _simultaneousFiles = new() { MinWidth = 140, ItemsSource = new[] { "One at a time", "Several", "Many" } };
    private readonly CheckBox _autoRetry = new() { Content = "Retry after import failure" };
    // For DIA, as Skyline's ImportResultsDIAControl: runs the user chooses
    private bool _chooseResultsFiles;
    private readonly ListBox _resultsFiles = new() { Height = 200, MinWidth = 520, SelectionMode = SelectionMode.Multiple };
    private readonly CheckBox _gpf = new() { Content = "Gas phase fractionation" };

    // Modifications page
    private readonly CheckedListBox _modifications = new() { Height = 140, MinWidth = 520 };
    private readonly ListBox _unmatched = new() { Height = 80, MinWidth = 520 };
    private List<StaticMod> _matchedMods = new();

    // Transition settings page
    private readonly TextBox _precursorCharges = new() { Width = 120 };
    private readonly TextBox _ionCharges = new() { Width = 120 };
    private readonly TextBox _ionTypes = new() { Width = 120 };
    private readonly ComboBox _rangeFrom = new() { MinWidth = 160 };
    private readonly ComboBox _rangeTo = new() { MinWidth = 160 };
    private readonly TextBox _tolerance = new() { Width = 80 };
    private readonly ComboBox _toleranceUnits = new() { MinWidth = 80 };
    private readonly TextBox _ionCount = new() { Width = 60 };
    private readonly TextBox _minIonCount = new() { Width = 60 };
    private readonly TextBox _minMz = new() { Width = 80 };
    private readonly TextBox _maxMz = new() { Width = 80 };

    // Full-scan settings page
    private readonly TextBox _fullScanPrecursorCharges = new() { Width = 120 };
    private readonly ComboBox _precursorIsotopes = new() { MinWidth = 120 };
    private readonly TextBox _precursorIsotopeFilter = new() { Width = 60 };
    private readonly ComboBox _precursorAnalyzer = new() { MinWidth = 120 };
    private readonly TextBlock _precursorResLabel = new() { Text = "Resolving power:" };
    private readonly TextBox _precursorRes = new() { Width = 90 };
    private readonly ComboBox _acquisitionMethod = new() { MinWidth = 120 };
    private readonly ComboBox _productAnalyzer = new() { MinWidth = 120 };
    private readonly RadioButton _keepAllTime = new() { Content = "Include all matching scans", GroupName = "RetentionTime" };
    private readonly RadioButton _timeAroundMs2Ids = new() { Content = "Use only scans near MS/MS IDs, within", GroupName = "RetentionTime" };
    private readonly TextBox _timeAroundMs2IdsText = new() { Width = 50 };

    // FASTA page
    private readonly TextBox _fastaFile = new() { MinWidth = 420 };
    private readonly ComboBox _enzyme = new() { MinWidth = 220 };
    private readonly ComboBox _maxMissedCleavages = new() { MinWidth = 60 };

    public ImportPeptideSearchDlg(MainWindow mainWindow, ResultsMemoryDocumentContainer container, string documentPath)
    {
        _mainWindow = mainWindow;
        _container = container;
        _documentPath = documentPath;
        _document = mainWindow.Document!;
        Title = "Import Peptide Search";
        Width = 620;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _next.Click += (_, _) => NextPage();
        _precursorAnalyzer.SelectionChanged += (_, _) => UpdatePrecursorAnalyzerType();
        _simultaneousFiles.SelectedIndex = Math.Clamp(Settings.Default.ImportResultsSimultaneousFiles, 0, 2);
        _autoRetry.IsChecked = Settings.Default.ImportResultsDoAutoRetry;
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(_next);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(_pageTitle, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(_pageTitle);
        panel.Children.Add(buttons);
        panel.Children.Add(_pageHost);
        Content = panel;

        Closed += (_, _) => ImportPeptideSearch.ClosePeptideSearchLibraryStreams(_document);
        ShowPage(Pages.spectra_page);
    }

    public FileDialogs FileDialogs { get; set; } = new();

    public Pages CurrentPage { get; private set; }

    private Workflow WorkflowType => _workflowPrm.IsChecked == true ? Workflow.prm
        : _workflowDia.IsChecked == true ? Workflow.dia : Workflow.dda;

    private bool IsDdaWorkflow => WorkflowType == Workflow.dda;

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

    private void NextPage()
    {
        switch (CurrentPage)
        {
            case Pages.spectra_page:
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
            WizardFinish();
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
        panel.Children.Add(new TextBlock { Text = "Result files:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_searchFiles);
        var addFiles = new Button { Content = "Add Files..." };
        addFiles.Click += (_, _) => AddFiles();
        var removeFiles = new Button { Content = "Remove Files" };
        removeFiles.Click += (_, _) => RemoveFiles();
        var fileButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        fileButtons.Children.Add(addFiles);
        fileButtons.Children.Add(removeFiles);
        panel.Children.Add(fileButtons);
        panel.Children.Add(_includeAmbiguousMatches);
        panel.Children.Add(_filterForDocumentPeptides);
        return panel;
    }

    /// <summary>As BuildLibraryGridView.IsReady: files, each with its score type and threshold.</summary>
    private bool IsSpectraPageReady => _files.Count > 0 && _files.All(file => file.ScoreType != null && file.Error == null);

    /// <summary>As BuildPeptideSearchLibraryControl's Add Files: one file each time, which is added to the list.</summary>
    private void AddFiles()
    {
        FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Title = "Add Input Files",
            Filter = "All Files (*.*)|*.*",
        }).ContinueWith(task =>
        {
            if (task.Result is not { } path)
                return;
            AddSearchFiles(new[] { path });
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void AddSearchFiles(IEnumerable<string> paths)
    {
        var added = paths.Where(path => _files.All(file => file.FilePath != path)).Select(path => new SearchFile(path)).ToList();
        if (added.Count == 0)
            return;
        _files.AddRange(added);
        UpdateSearchFiles();
        DetectScoreTypes(added);
    }

    private void RemoveFiles()
    {
        if (_searchFiles.SelectedIndex < 0)
            return;
        _files.RemoveAt(_searchFiles.SelectedIndex);
        UpdateSearchFiles();
    }

    private void UpdateSearchFiles()
    {
        _searchFiles.ItemsSource = _files.Select(file => file.ToString()).ToList();
        if (CurrentPage == Pages.spectra_page)
            _next.IsEnabled = IsSpectraPageReady;
    }

    /// <summary>
    /// As BuildLibraryGridView's score-type detection: BlibBuild reads each file's score types on another thread,
    /// and each file gets the threshold last used for its score type, or the score type's default.
    /// </summary>
    private void DetectScoreTypes(IList<SearchFile> files)
    {
        var paths = files.Select(file => file.FilePath).ToArray();
        Task.Run(() =>
        {
            IProgressStatus status = new ProgressStatus();
            var results = new BlibBuild(null, paths).GetScoreTypes(new SilentProgressMonitor(), ref status, out _);
            // BlibBuild names each file by the end of its path
            var byFile = new Dictionary<string, ScoreTypesResult>();
            if (results != null)
            {
                var filesByLength = paths.OrderByDescending(path => path.Length).ToArray();
                foreach (var pair in results)
                    byFile[filesByLength.First(path => path.EndsWith(pair.Key))] = pair.Value;
            }
            return byFile;
        }).ContinueWith(task =>
        {
            foreach (var file in files)
            {
                if (task.Exception != null)
                    file.Error = task.Exception.GetBaseException().Message;
                else if (!task.Result.TryGetValue(file.FilePath, out var result) || result.NumScoreTypes == 0)
                    file.Error = "No score types were found.";
                else if (result.HasError)
                    file.Error = string.Join(Environment.NewLine, result.Errors);
                else
                {
                    var scoreType = result.ScoreTypes[0];
                    file.ScoreType = scoreType;
                    file.ScoreThreshold = scoreType.CanSet
                        ? BiblioSpecLiteBuilder.GetDefaultScoreThreshold(scoreType.NameInvariant, scoreType.DefaultValue)
                        : scoreType.DefaultValue;
                }
            }
            UpdateSearchFiles();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As BuildPeptideSearchLibraryControl.BuildPeptideSearchLibrary and ImportPeptideSearchDlg.NextPage for the
    /// spectra page: BlibBuild builds the document library beside the document, on another thread, with the
    /// progress in the status bar; the library joins the settings lists and the open document, as one change;
    /// then the pages that follow are set up for it.
    /// </summary>
    private void BuildPeptideSearchLibrary()
    {
        _importPeptideSearch.SearchFilenames = _files.Select(file => file.FilePath).ToArray();
        var thresholdsByFile = _files.ToDictionary(file => file.FilePath, file => file.ScoreThreshold.GetValueOrDefault());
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
        Task.Run(() =>
        {
            var buildState = new LibraryManager.BuildState(null, null);
            if (!libraryManager.BuildLibraryBackground(_container, builder, monitor, buildState))
                return false;
            var docLibSpec = builder.LibrarySpec.ChangeDocumentLibrary(true);
            return _importPeptideSearch.LoadPeptideSearchLibrary(libraryManager, docLibSpec, monitor);
        }).ContinueWith(task =>
        {
            _next.IsEnabled = true;
            if (task.Exception != null || !task.Result)
            {
                string message = string.Format(CultureInfo.CurrentCulture, "Failed to build the library {0}.",
                    Path.GetFileName(BiblioSpecLiteSpec.GetLibraryFileName(_documentPath)));
                if (task.Exception != null)
                    message = TextUtil.LineSeparate(message, task.Exception.GetBaseException().Message);
                _ = MessageDlg.Show(this, message);
                return;
            }
            var docLibSpec = builder.LibrarySpec.ChangeDocumentLibrary(true);
            Settings.Default.SpectralLibraryList = Settings.Default.SpectralLibraryList.ChangeInsert(0, docLibSpec);
            var docNew = _importPeptideSearch.AddDocumentSpectralLibrary(_mainWindow.Document!, docLibSpec);
            _mainWindow.DocumentWindow.ModifyDocument("Add document spectral library", _ => docNew,
                AuditLogEntry.SettingsLogFunction);
            _document = _mainWindow.Document!;
            InitializeLaterPages();
            if (!string.IsNullOrEmpty(builder.AmbiguousMatchesMessage))
                MessageDlg.Show(this, builder.AmbiguousMatchesMessage).ContinueWith(_ => ShowNextPage(), TaskScheduler.FromCurrentSynchronizationContext());
            else
                ShowNextPage();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>As ImportPeptideSearchDlg.NextPage once the library is built: what the later pages start with.</summary>
    private void InitializeLaterPages()
    {
        _importPeptideSearch.SpectrumSourceFiles.Clear();
        _importPeptideSearch.InitializeSpectrumSourceFiles(_document);
        _importPeptideSearch.UpdateSpectrumSourceFilesFromDirs(
            _importPeptideSearch.GetDirsToSearch(Path.GetDirectoryName(_documentPath)), false, null);
        _foundResultsFiles = _importPeptideSearch.GetFoundResultsFiles().ToList();
        // As ImportPeptideSearchDlg.NextPage: for DIA the results are runs the user chooses, not the runs the library's
        // spectra came from, unless the search results are peak boundaries or the library's spectra are DIA
        bool hasPeakBoundaries = _files.All(file => file.FilePath.EndsWith(BiblioSpecLiteBuilder.EXT_TSV));
        bool librarySpectraDia = _importPeptideSearch.DocLib.LibraryDetails.DataFiles.All(dataFile =>
            dataFile.WorkflowType == pwiz.Skyline.Model.Lib.WorkflowType.DIA);
        _chooseResultsFiles = WorkflowType == Workflow.dia && !hasPeakBoundaries && !librarySpectraDia;
        if (_chooseResultsFiles)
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
        _resultsFilesFound.ItemsSource = _foundResultsFiles.Select(file => file.Path).ToList();
        panel.Children.Add(_resultsFilesFound);
        var missing = _importPeptideSearch.GetMissingResultsFiles().ToList();
        if (missing.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = "Missing results files:" });
            _resultsFilesMissing.ItemsSource = missing;
            panel.Children.Add(_resultsFilesMissing);
        }
        AddImportOptions(panel);
        return panel;
    }

    private void AddImportOptions(Panel panel)
    {
        panel.Children.Add(Field("Files to import simultaneously:", _simultaneousFiles));
        panel.Children.Add(_autoRetry);
    }

    /// <summary>
    /// As ImportResultsDIAControl.Browse: the results files chosen in an <see cref="OpenDataSourceDialog"/>, starting
    /// in the document's folder, join the list, each named by its file name without the extension, unless the list
    /// already has it.
    /// </summary>
    private void BrowseResultsFiles()
    {
        new OpenDataSourceDialog(Path.GetDirectoryName(_documentPath)) { Title = "Browse for Results Files" }
            .ShowDialog<MsDataFileUri[]?>(this).ContinueWith(task =>
            {
                var dataSources = task.Result;
                if (dataSources == null || dataSources.Length == 0)
                    return;
                var paths = _foundResultsFiles.Select(file => file.Path).ToHashSet();
                foreach (var dataSource in dataSources.Where(dataSource => !paths.Contains(dataSource.ToString())))
                {
                    _foundResultsFiles.Add(new ImportPeptideSearch.FoundResultsFile(
                        dataSource.GetFileNameWithoutExtension(), dataSource.ToString()));
                }
                UpdateResultsFiles();
            }, TaskScheduler.FromCurrentSynchronizationContext());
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
        if (_foundResultsFiles.Count <= 1)
        {
            ShowNextPage();
            return;
        }
        var resultNames = _foundResultsFiles.Select(file => Path.GetFileNameWithoutExtension(file.Name)).ToArray();
        string prefix = ResultsImport.GetCommonPrefix(resultNames);
        string suffix = ResultsImport.GetCommonSuffix(resultNames);
        if (prefix.Length == 0 && suffix.Length == 0)
        {
            ShowNextPage();
            return;
        }
        new ImportResultsNameDlg(prefix, suffix, resultNames).ShowDialog<Func<string, string>?>(this).ContinueWith(task =>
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

    #region Transition settings page

    /// <summary>
    /// As TransitionSettingsControl.Initialize for the PRM and DIA workflows: document defaults replaced by ones
    /// that suit them, and library picking always filtered.
    /// </summary>
    private void InitializeTransitionSettings()
    {
        var settings = _document.Settings.TransitionSettings;
        if (WorkflowType != Workflow.dda)
        {
            var defSettings = SrmSettingsList.GetDefault().TransitionSettings;
            var defFilter = defSettings.Filter;
            if (Equals(settings.Filter, defFilter) ||
                Equals(settings.Filter, defFilter
                    .ChangePeptideIonTypes(defFilter.PeptideIonTypes.Union(new[] { IonType.precursor }).ToArray())
                    .ChangeSmallMoleculeIonTypes(defFilter.SmallMoleculeIonTypes.Union(new[] { IonType.precursor }).ToArray())
                    .ChangeExclusionUseDIAWindow(defFilter.ExclusionUseDIAWindow || WorkflowType == Workflow.dia)))
            {
                settings = settings.ChangeFilter(settings.Filter
                    .ChangePeptidePrecursorCharges(new[] { Adduct.DOUBLY_PROTONATED, Adduct.TRIPLY_PROTONATED })
                    .ChangePeptideProductCharges(new[] { Adduct.SINGLY_PROTONATED, Adduct.DOUBLY_PROTONATED })
                    .ChangePeptideIonTypes(new[] { IonType.y, IonType.b, IonType.precursor })
                    .ChangeFragmentRangeFirstName(TransitionFilter.StartFragmentFinder.ION_3.GetKey())
                    .ChangeFragmentRangeLastName(TransitionFilter.EndFragmentFinder.LAST_ION.GetKey())
                    .ChangeMeasuredIons(Array.Empty<MeasuredIon>()));
            }
            else if (settings.Libraries.Pick == TransitionLibraryPick.all)
            {
                settings = settings.ChangeFilter(settings.Filter
                    .ChangeFragmentRangeFirstName(TransitionFilter.StartFragmentFinder.ION_1.GetKey())
                    .ChangeFragmentRangeLastName(TransitionFilter.EndFragmentFinder.LAST_ION.GetKey())
                    .ChangeMeasuredIons(Array.Empty<MeasuredIon>())
                    .ChangeExclusionUseDIAWindow(false));
            }
            var libraries = settings.Libraries.ChangePick(TransitionLibraryPick.filter);
            var defLibraries = defSettings.Libraries;
            if (Equals(libraries.IonMatchMzTolerance, defLibraries.IonMatchMzTolerance))
                libraries = libraries.ChangeIonMatchMzTolerance(new MzTolerance(0.05));
            if (libraries.IonCount == defLibraries.IonCount)
                libraries = libraries.ChangeIonCount(6);
            if (libraries.MinIonCount == defLibraries.MinIonCount)
                libraries = libraries.ChangeMinIonCount(Math.Min(6, libraries.IonCount));
            settings = settings.ChangeLibraries(libraries);
            var instrument = settings.Instrument;
            var defInstrument = defSettings.Instrument;
            if (instrument.MinMz == defInstrument.MinMz)
                instrument = instrument.ChangeMinMz(50);
            if (instrument.MaxMz == defInstrument.MaxMz)
                instrument = instrument.ChangeMaxMz(2000);
            settings = settings.ChangeInstrument(instrument);
        }
        SetTransitionFields(settings);
    }

    // As TransitionSettingsControl.SetFields
    private void SetTransitionFields(TransitionSettings settings)
    {
        var culture = CultureInfo.CurrentCulture;
        _precursorCharges.Text = string.Join(@", ", settings.Filter.PeptidePrecursorCharges.Select(adduct => adduct.ToString()));
        _ionCharges.Text = string.Join(@", ", settings.Filter.PeptideProductCharges.Select(adduct => adduct.ToString()));
        _ionTypes.Text = TransitionFilter.ToStringIonTypes(settings.Filter.PeptideIonTypes, true);
        _toleranceUnits.ItemsSource = new[] { "m/z", "ppm" };
        _toleranceUnits.SelectedIndex = (int)settings.Libraries.IonMatchMzTolerance.Unit;
        _tolerance.Text = settings.Libraries.IonMatchMzTolerance.Value.ToString(culture);
        _minIonCount.Text = settings.Libraries.MinIonCount != 0 ? settings.Libraries.MinIonCount.ToString(culture) : string.Empty;
        _ionCount.Text = settings.Libraries.IonCount.ToString(culture);
        _rangeFrom.ItemsSource = TransitionFilter.GetStartFragmentFinderLabels().ToList();
        _rangeTo.ItemsSource = TransitionFilter.GetEndFragmentFinderLabels().ToList();
        if (settings.Libraries.Pick == TransitionLibraryPick.all)
        {
            _rangeFrom.SelectedIndex = 0;
            _rangeTo.SelectedIndex = 0;
        }
        else
        {
            _rangeFrom.SelectedItem = settings.Filter.FragmentRangeFirst.Label;
            _rangeTo.SelectedItem = settings.Filter.FragmentRangeLast.Label;
        }
        _minMz.Text = settings.Instrument.MinMz.ToString(culture);
        _maxMz.Text = settings.Instrument.MaxMz.ToString(culture);
    }

    private Control CreateTransitionSettingsPage()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        panel.Children.Add(Row(Field("Precursor charges:", _precursorCharges), Field("Ion charges:", _ionCharges),
            Field("Ion types:", _ionTypes)));
        panel.Children.Add(Row(Field("Product ions from:", _rangeFrom), Field("Product ions to:", _rangeTo)));
        panel.Children.Add(Row(Field("Min m/z:", _minMz), Field("Max m/z:", _maxMz)));
        panel.Children.Add(Row(Field("Ion match tolerance:", _tolerance), Field("Ion match tolerance unit:", _toleranceUnits)));
        panel.Children.Add(Row(Field("Pick:", _ionCount), Field("min product ions", _minIonCount)));
        return panel;
    }

    /// <summary>As TransitionSettingsControl.GetTransitionSettings and ImportPeptideSearchDlg.UpdateTransitionSettings.</summary>
    private bool UpdateTransitionSettings()
    {
        var settings = _document.Settings.TransitionSettings;
        var precursorCharges = ParseCharges(_precursorCharges, TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE);
        if (precursorCharges == null)
            return false;
        var productCharges = ParseCharges(_ionCharges, Transition.MIN_PRODUCT_CHARGE, Transition.MAX_PRODUCT_CHARGE);
        if (productCharges == null)
            return false;
        var ionTypes = TransitionFilter.ParseTypes(_ionTypes.Text ?? string.Empty, Array.Empty<IonType>()).Distinct().ToArray();
        if (ionTypes.Length == 0)
            return ShowError("Ion types must contain a comma separated list of ion types a, b, c, x, y, z and p (for precursor).", _ionTypes);
        var measuredIons = settings.Libraries.Pick == TransitionLibraryPick.all ? new List<MeasuredIon>() : settings.Filter.MeasuredIons.ToList();
        var filter = new TransitionFilter(precursorCharges, productCharges, ionTypes,
            settings.Filter.SmallMoleculePrecursorAdducts, settings.Filter.SmallMoleculeFragmentAdducts, settings.Filter.SmallMoleculeIonTypes,
            TransitionFilter.GetStartFragmentNameFromLabel(_rangeFrom.SelectedItem as string ?? settings.Filter.FragmentRangeFirst.Label),
            TransitionFilter.GetEndFragmentNameFromLabel(_rangeTo.SelectedItem as string ?? settings.Filter.FragmentRangeLast.Label),
            measuredIons, settings.Filter.PrecursorMzWindow, WorkflowType == Workflow.dia && settings.Filter.ExclusionUseDIAWindow,
            settings.Filter.AutoSelect);
        Helpers.AssignIfEquals(ref filter, settings.Filter);

        var units = (MzTolerance.Units)Math.Max(0, _toleranceUnits.SelectedIndex);
        if (!TryParseDouble(_tolerance, "Ion match tolerance", TransitionLibraries.MIN_MATCH_TOLERANCE,
                TransitionLibraries.GetMaxMatchTolerance(units), out double tolerance))
            return false;
        int minIonCount = 0;
        if (!string.IsNullOrEmpty(_minIonCount.Text) &&
            !TryParseInt(_minIonCount, "Min product ions", 0, TransitionLibraries.MAX_ION_COUNT, out minIonCount))
            return false;
        if (!TryParseInt(_ionCount, "Product ions", TransitionLibraries.MIN_ION_COUNT, TransitionLibraries.MAX_ION_COUNT, out int ionCount))
            return false;
        if (minIonCount > ionCount)
        {
            return ShowError(string.Format(CultureInfo.CurrentCulture,
                "Library ion count value {0} must not be less than min ion count value {1}.", ionCount, minIonCount), _ionCount);
        }
        if (!TryParseInt(_minMz, "Min m/z", TransitionInstrument.MIN_MEASUREABLE_MZ, TransitionInstrument.MAX_MEASURABLE_MZ, out int minMz) ||
            !TryParseInt(_maxMz, "Max m/z", TransitionInstrument.MIN_MEASUREABLE_MZ, TransitionInstrument.MAX_MEASURABLE_MZ, out int maxMz))
            return false;
        if (minMz > maxMz)
        {
            return ShowError(string.Format(CultureInfo.CurrentCulture,
                "Max m/z {0} must not be less than min m/z {1}.", maxMz, minMz), _maxMz);
        }
        var instrument = new TransitionInstrument(minMz, maxMz, settings.Instrument.IsDynamicMin,
            settings.Instrument.MzMatchTolerance, settings.Instrument.MaxTransitions,
            settings.Instrument.MaxInclusions, settings.Instrument.MinTime, settings.Instrument.MaxTime);
        Helpers.AssignIfEquals(ref instrument, settings.Instrument);
        var libraries = new TransitionLibraries(new MzTolerance(tolerance, units), minIonCount, ionCount, TransitionLibraryPick.filter);
        Helpers.AssignIfEquals(ref libraries, settings.Libraries);
        var settingsNew = new TransitionSettings(settings.Prediction, filter, libraries, settings.Integration, instrument,
            settings.FullScan, settings.IonMobilityFiltering);
        Helpers.AssignIfEquals(ref settingsNew, settings);
        if (!ReferenceEquals(settingsNew, settings))
            _document = _document.ChangeSettings(_document.Settings.ChangeTransitionSettings(settingsNew));
        if (!settingsNew.Filter.PeptideIonTypes.Contains(IonType.precursor))
            _precursorIsotopes.SelectedItem = FullScanPrecursorIsotopes.None.GetLocalizedString();
        return true;
    }

    private Adduct[]? ParseCharges(TextBox textBox, int min, int max)
    {
        var adducts = ArrayUtil.Parse(textBox.Text ?? string.Empty, Adduct.FromStringAssumeProtonated, TextUtil.SEPARATOR_CSV, Array.Empty<Adduct>());
        if (adducts.Length > 0 && adducts.All(adduct => TransitionFilter.IsChargeInRange(adduct, min, max, true)))
            return adducts.Distinct().ToArray();
        ShowError(string.Format(CultureInfo.CurrentCulture,
            "Charges must contain a comma separated list of integers describing charge states between {0} and {1}.", min, max), textBox);
        return null;
    }

    #endregion

    #region Full-scan settings page

    /// <summary>
    /// As FullScanSettingsControl.ModifyOptionsForImportPeptideSearchWizard: isotope peaks counted, scans near
    /// the MS/MS IDs, and for PRM and DIA the acquisition method of the workflow with products measured as
    /// precursors are.
    /// </summary>
    private void InitializeFullScanSettings()
    {
        var fullScan = _document.Settings.TransitionSettings.FullScan;
        _precursorIsotopes.ItemsSource = new[]
        {
            FullScanPrecursorIsotopes.None.GetLocalizedString(),
            FullScanPrecursorIsotopes.Count.GetLocalizedString(),
            FullScanPrecursorIsotopes.Percent.GetLocalizedString(),
        };
        _precursorAnalyzer.ItemsSource = TransitionFullScan.MASS_ANALYZERS;
        _productAnalyzer.ItemsSource = TransitionFullScan.MASS_ANALYZERS;
        _acquisitionMethod.ItemsSource = FullScanAcquisitionMethod.AVAILABLE.Select(method => method.Label).ToList();
        _fullScanPrecursorCharges.Text = string.Join(@", ",
            _document.Settings.TransitionSettings.Filter.PeptidePrecursorCharges.Select(adduct => adduct.ToString()));
        _precursorIsotopes.SelectedItem = FullScanPrecursorIsotopes.Count.GetLocalizedString();
        // As FullScanSettingsControl.comboPrecursorIsotopes_SelectedIndexChanged when the wizard selects Count: the
        // document's values when it counts isotope peaks already, otherwise 3 peaks on the product analyzer, or
        // centroided when MS/MS filtering is off
        if (fullScan.PrecursorIsotopes == FullScanPrecursorIsotopes.Count)
        {
            _precursorIsotopeFilter.Text = fullScan.PrecursorIsotopeFilter?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
            _precursorAnalyzer.SelectedItem = TransitionFullScan.MassAnalyzerToString(fullScan.PrecursorMassAnalyzer);
        }
        else
        {
            _precursorIsotopeFilter.Text = TransitionFullScan.DEFAULT_ISOTOPE_COUNT.ToString(CultureInfo.CurrentCulture);
            _precursorAnalyzer.SelectedItem = TransitionFullScan.MassAnalyzerToString(
                fullScan.PrecursorMassAnalyzer != FullScanMassAnalyzerType.none ? fullScan.PrecursorMassAnalyzer
                : fullScan.AcquisitionMethod != FullScanAcquisitionMethod.None ? fullScan.ProductMassAnalyzer
                : FullScanMassAnalyzerType.centroided);
        }
        UpdatePrecursorAnalyzerType();
        _timeAroundMs2Ids.IsChecked = true;
        _timeAroundMs2IdsText.Text = (fullScan.RetentionTimeFilterType == RetentionTimeFilterType.ms2_ids
            ? fullScan.RetentionTimeFilterLength
            : TransitionFullScan.DEFAULT_TIME_AROUND_MS2_IDS).ToString(CultureInfo.CurrentCulture);
        var acquisitionMethod = WorkflowType switch
        {
            Workflow.prm => FullScanAcquisitionMethod.PRM,
            Workflow.dia => FullScanAcquisitionMethod.DIA,
            _ => fullScan.AcquisitionMethod == FullScanAcquisitionMethod.DDA ? FullScanAcquisitionMethod.DDA : FullScanAcquisitionMethod.None,
        };
        _acquisitionMethod.SelectedItem = acquisitionMethod.Label;
        _productAnalyzer.SelectedItem = WorkflowType != Workflow.dda
            ? _precursorAnalyzer.SelectedItem
            : TransitionFullScan.MassAnalyzerToString(fullScan.ProductMassAnalyzer);
    }

    /// <summary>
    /// As FullScanSettingsControl.UpdatePrecursorAnalyzerType and SetAnalyzerType: the resolution of the analyzer
    /// chosen, the document's when it is the document's analyzer, else its default; a QIT counts one peak only.
    /// </summary>
    private void UpdatePrecursorAnalyzerType()
    {
        var fullScan = _document.Settings.TransitionSettings.FullScan;
        var analyzer = TransitionFullScan.ParseMassAnalyzer(_precursorAnalyzer.SelectedItem as string);
        if (analyzer == FullScanMassAnalyzerType.none)
        {
            _precursorRes.Text = string.Empty;
            return;
        }
        double? res = analyzer == fullScan.PrecursorMassAnalyzer && fullScan.PrecursorRes.HasValue
            ? fullScan.PrecursorRes
            : analyzer == FullScanMassAnalyzerType.centroided
                ? TransitionFullScan.DEFAULT_CENTROIDED_PPM
                : TransitionFullScan.DEFAULT_RES_VALUES[(int)analyzer];
        _precursorRes.Text = res?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        _precursorResLabel.Text = analyzer == FullScanMassAnalyzerType.centroided ? "Mass Accuracy:"
            : analyzer == FullScanMassAnalyzerType.qit ? "Resolution:" : "Resolving power:";
        if (analyzer == FullScanMassAnalyzerType.qit)
            _precursorIsotopeFilter.Text = 1.ToString(CultureInfo.CurrentCulture);
    }

    private Control CreateFullScanPage()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        if (IsDdaWorkflow)
            panel.Children.Add(Field("Precursor charges:", _fullScanPrecursorCharges));
        panel.Children.Add(new TextBlock { Text = "MS1 filtering", FontWeight = FontWeight.SemiBold });
        panel.Children.Add(Row(Field("Isotope peaks included:", _precursorIsotopes), Field("Precursor mass analyzer:", _precursorAnalyzer)));
        panel.Children.Add(Row(Field("Peaks:", _precursorIsotopeFilter), Field(_precursorResLabel, _precursorRes)));
        if (!IsDdaWorkflow)
        {
            panel.Children.Add(new TextBlock { Text = "MS/MS filtering", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
            panel.Children.Add(Row(Field("Acquisition method:", _acquisitionMethod), Field("Product mass analyzer:", _productAnalyzer)));
        }
        panel.Children.Add(new TextBlock { Text = "Retention time filtering", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        panel.Children.Add(_keepAllTime);
        var timeAround = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        timeAround.Children.Add(_timeAroundMs2Ids);
        timeAround.Children.Add(new TextBlock { Text = "minutes of MS/MS IDs", VerticalAlignment = VerticalAlignment.Center });
        timeAround.Children.Add(_timeAroundMs2IdsText);
        panel.Children.Add(timeAround);
        return panel;
    }

    /// <summary>
    /// As ImportPeptideSearchDlg.UpdateFullScanSettings: MS1 filtering is needed for DDA, and for PRM and DIA
    /// either it or MS/MS filtering; DDA picks the precursors too, and transitions are always picked automatically.
    /// </summary>
    private bool UpdateFullScanSettings()
    {
        var transitionSettings = _document.Settings.TransitionSettings;
        var fullScanOld = transitionSettings.FullScan;
        var precursorIsotopes = FullScanPrecursorIsotopesExtension.GetEnum(_precursorIsotopes.SelectedItem as string, FullScanPrecursorIsotopes.None);
        var precursorAnalyzer = TransitionFullScan.ParseMassAnalyzer(_precursorAnalyzer.SelectedItem as string);
        var productAnalyzer = TransitionFullScan.ParseMassAnalyzer(_productAnalyzer.SelectedItem as string);
        int iMethod = FullScanAcquisitionMethod.AVAILABLE.IndexOf(method => Equals(method.Label, _acquisitionMethod.SelectedItem as string));
        var acquisitionMethod = iMethod >= 0 ? FullScanAcquisitionMethod.AVAILABLE[iMethod] : FullScanAcquisitionMethod.None;
        if (IsDdaWorkflow && acquisitionMethod != FullScanAcquisitionMethod.DDA)
            acquisitionMethod = FullScanAcquisitionMethod.None;
        var precursorMassType = transitionSettings.Prediction.PrecursorMassType;
        if (precursorIsotopes == FullScanPrecursorIsotopes.None)
        {
            if (IsDdaWorkflow)
                return ShowError("Full-scan MS1 filtering must be enabled in order to import a peptide search.", _precursorIsotopes);
            if (acquisitionMethod == FullScanAcquisitionMethod.None)
                return ShowError("Full-scan MS1 or MS/MS filtering must be enabled in order to import a peptide search.", _precursorIsotopes);
        }
        else if (precursorAnalyzer != FullScanMassAnalyzerType.qit)
        {
            precursorMassType = MassType.Monoisotopic;
        }

        // As FullScanSettingsControl.ValidateFullScanSettings for the MS1 fields the wizard shows
        double? isotopeFilter = null;
        double? precursorRes = null;
        if (precursorIsotopes != FullScanPrecursorIsotopes.None)
        {
            bool count = precursorIsotopes == FullScanPrecursorIsotopes.Count;
            if (!TryParseDouble(_precursorIsotopeFilter, count ? "Peaks" : "Min % of base peak",
                    count ? TransitionFullScan.MIN_ISOTOPE_COUNT : TransitionFullScan.MIN_ISOTOPE_PERCENT,
                    count ? TransitionFullScan.MAX_ISOTOPE_COUNT : TransitionFullScan.MAX_ISOTOPE_PERCENT, out double filterValue))
                return false;
            isotopeFilter = filterValue;
            if (!TryParseDouble(_precursorRes, (_precursorResLabel.Text ?? string.Empty).TrimEnd(':'), double.Epsilon,
                    double.MaxValue, out double res))
                return false;
            precursorRes = res;
        }
        Adduct[]? precursorCharges = null;
        if (IsDdaWorkflow)
        {
            precursorCharges = ParseCharges(_fullScanPrecursorCharges, TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE);
            if (precursorCharges == null)
                return false;
        }

        TransitionFullScan fullScan;
        try
        {
            fullScan = fullScanOld;
            if (precursorIsotopes != fullScan.PrecursorIsotopes || isotopeFilter != fullScan.PrecursorIsotopeFilter)
            {
                // The wizard does not show isotope labeling enrichment: the default one for high resolution analyzers
                var enrichments = fullScan.IsotopeEnrichments;
                if (enrichments == null && precursorIsotopes != FullScanPrecursorIsotopes.None && precursorAnalyzer != FullScanMassAnalyzerType.qit)
                    enrichments = IsotopeEnrichmentsList.GetDefault();
                fullScan = fullScan.ChangePrecursorIsotopes(precursorIsotopes, isotopeFilter, enrichments);
            }
            if (precursorIsotopes != FullScanPrecursorIsotopes.None &&
                (precursorAnalyzer != fullScan.PrecursorMassAnalyzer || precursorRes != fullScan.PrecursorRes))
            {
                double? resMz = precursorAnalyzer == fullScan.PrecursorMassAnalyzer && fullScan.PrecursorResMz.HasValue
                    ? fullScan.PrecursorResMz
                    : DefaultResolutionMz(precursorAnalyzer);
                fullScan = fullScan.ChangePrecursorResolution(precursorAnalyzer, precursorRes, resMz);
            }
            if (acquisitionMethod != fullScan.AcquisitionMethod)
                fullScan = fullScan.ChangeAcquisitionMethod(acquisitionMethod, fullScan.IsolationScheme);
            if (acquisitionMethod != FullScanAcquisitionMethod.None && productAnalyzer != fullScan.ProductMassAnalyzer)
                fullScan = fullScan.ChangeProductResolution(productAnalyzer, DefaultResolution(productAnalyzer), DefaultResolutionMz(productAnalyzer));
            if (_keepAllTime.IsChecked == true)
            {
                if (fullScan.RetentionTimeFilterType != RetentionTimeFilterType.none)
                    fullScan = fullScan.ChangeRetentionTimeFilter(RetentionTimeFilterType.none, fullScan.RetentionTimeFilterLength);
            }
            else
            {
                if (!TryParseDouble(_timeAroundMs2IdsText, "Minutes", 0, double.MaxValue, out double minutes))
                    return false;
                if (fullScan.RetentionTimeFilterType != RetentionTimeFilterType.ms2_ids || fullScan.RetentionTimeFilterLength != minutes)
                    fullScan = fullScan.ChangeRetentionTimeFilter(RetentionTimeFilterType.ms2_ids, minutes);
            }
        }
        catch (InvalidDataException x)
        {
            return ShowError(x.Message, _precursorAnalyzer);
        }

        var filter = transitionSettings.Filter;
        if (precursorCharges != null)
            filter = filter.ChangePeptidePrecursorCharges(precursorCharges);
        var libraries = transitionSettings.Libraries;
        if (IsDdaWorkflow)
        {
            if (acquisitionMethod == FullScanAcquisitionMethod.None)
            {
                filter = filter.ChangePeptideIonTypes(new[] { IonType.precursor });
                if (libraries.MinIonCount > 0)
                    libraries = libraries.ChangeMinIonCount(0);
            }
            else if (!filter.PeptideIonTypes.Contains(IonType.precursor))
            {
                filter = filter.ChangePeptideIonTypes(filter.PeptideIonTypes.Append(IonType.precursor).ToList());
            }
        }
        if (!filter.AutoSelect)
            filter = filter.ChangeAutoSelect(true);
        Helpers.AssignIfEquals(ref filter, transitionSettings.Filter);
        Helpers.AssignIfEquals(ref fullScan, fullScanOld);
        var prediction = transitionSettings.Prediction.ChangePrecursorMassType(precursorMassType);
        Helpers.AssignIfEquals(ref prediction, transitionSettings.Prediction);
        var settingsNew = new TransitionSettings(prediction, filter, libraries, transitionSettings.Integration,
            transitionSettings.Instrument, fullScan, transitionSettings.IonMobilityFiltering);
        Helpers.AssignIfEquals(ref settingsNew, transitionSettings);
        if (!ReferenceEquals(settingsNew, transitionSettings))
            _document = _document.ChangeSettings(_document.Settings.ChangeTransitionSettings(settingsNew));
        return true;
    }

    private static double? DefaultResolution(FullScanMassAnalyzerType analyzer) =>
        analyzer == FullScanMassAnalyzerType.none ? null : TransitionFullScan.DEFAULT_RES_VALUES[(int)analyzer];

    private static double? DefaultResolutionMz(FullScanMassAnalyzerType analyzer) =>
        analyzer == FullScanMassAnalyzerType.orbitrap || analyzer == FullScanMassAnalyzerType.ft_icr ? TransitionFullScan.DEFAULT_RES_MZ : null;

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

        // As ImportFastaControl: the enzyme and missed cleavages the FASTA is digested with
        var peptideSettings = _document.Settings.PeptideSettings;
        var enzymeNames = Settings.Default.EnzymeList.Select(enzyme => enzyme.GetKey()).ToList();
        if (!enzymeNames.Contains(peptideSettings.Enzyme.GetKey()))
            enzymeNames.Insert(0, peptideSettings.Enzyme.GetKey());
        _enzyme.ItemsSource = enzymeNames;
        _enzyme.SelectedItem = peptideSettings.Enzyme.GetKey();
        _maxMissedCleavages.ItemsSource = Enumerable.Range(DigestSettings.MIN_MISSED_CLEAVAGES,
            DigestSettings.MAX_MISSED_CLEAVAGES - DigestSettings.MIN_MISSED_CLEAVAGES + 1).ToList();
        _maxMissedCleavages.SelectedItem = peptideSettings.DigestSettings.MaxMissedCleavages;

        panel.Children.Add(Row(Field("Enzyme:", _enzyme), Field("Max missed cleavages:", _maxMissedCleavages)));
        panel.Children.Add(Field("FASTA file:", row));
        return panel;
    }

    /// <summary>As ImportFastaControl.UpdateDigestSettings: the enzyme and digestion chosen, on the document.</summary>
    private SrmDocument UpdateDigestSettings(SrmDocument document)
    {
        var peptideSettings = document.Settings.PeptideSettings;
        var enzymeName = _enzyme.SelectedItem as string;
        var enzyme = Equals(enzymeName, peptideSettings.Enzyme.GetKey())
            ? peptideSettings.Enzyme
            : Settings.Default.GetEnzymeByName(enzymeName) ?? peptideSettings.Enzyme;
        int maxMissedCleavages = _maxMissedCleavages.SelectedItem as int? ?? peptideSettings.DigestSettings.MaxMissedCleavages;
        var digest = new DigestSettings(maxMissedCleavages, peptideSettings.DigestSettings.ExcludeRaggedEnds);
        if (Equals(enzyme, peptideSettings.Enzyme) && Equals(digest, peptideSettings.DigestSettings))
            return document;
        return document.ChangeSettings(document.Settings.ChangePeptideSettings(
            peptideSettings.ChangeEnzyme(enzyme).ChangeDigestSettings(digest)));
    }

    #endregion

    /// <summary>
    /// As ImportPeptideSearchDlg.WizardFinish: the wizard's document, with the FASTA file's proteins when one is
    /// given, becomes the open one with the results files added as replicates, as one change; the results load
    /// in the background, as File > Import > Results loads them.
    /// </summary>
    private void WizardFinish()
    {
        Settings.Default.ImportResultsSimultaneousFiles = _simultaneousFiles.SelectedIndex;
        Settings.Default.ImportResultsDoAutoRetry = _autoRetry.IsChecked == true;
        var namedResults = ImportPeptideSearch.EnsureUniqueNames(_foundResultsFiles)
            .Select(file => new KeyValuePair<string, MsDataFileUri[]>(file.Name, new MsDataFileUri[] { new MsDataFilePath(file.Path) }))
            .ToList();
        string? fastaPath = _pagesToSkip.Contains(Pages.import_fasta_page) || string.IsNullOrWhiteSpace(_fastaFile.Text) ? null : _fastaFile.Text;
        // As ImportFastaControl.ImportFasta without FASTA content: a document without peptides needs the FASTA's
        if (fastaPath == null && !_pagesToSkip.Contains(Pages.import_fasta_page) && _document.PeptideCount == 0)
        {
            ShowError(TextUtil.LineSeparate("The document does not contain any peptides.",
                "Please import FASTA to add peptides to the document."), _fastaFile);
            return;
        }
        var document = fastaPath != null ? UpdateDigestSettings(_document) : _document;
        _next.IsEnabled = false;
        var monitor = new MainWindow.StatusBarProgressMonitor(_mainWindow);
        Task.Run(() =>
        {
            if (fastaPath == null)
                return document;
            var docFasta = ImportPeptideSearch.PrepareImportFasta(document);
            return ImportPeptideSearch.ImportFasta(docFasta, fastaPath, null, monitor, null, out _, out _, out _);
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
            new AssociateProteinsDlg(docNew, fastaPath).ShowDialog<SrmDocument?>(this).ContinueWith(associateTask =>
            {
                if (associateTask.Result is { } docAssociated)
                    AddResults(docAssociated, namedResults);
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
        Close();
    }

    private bool ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDlg.Show(this, message);
        return false;
    }

    private bool TryParseDouble(TextBox textBox, string name, double min, double max, out double value)
    {
        if (!double.TryParse(textBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name), textBox);
        if (value < min)
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, min), textBox);
        if (value > max)
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max), textBox);
        return true;
    }

    private bool TryParseInt(TextBox textBox, string name, int min, int max, out int value)
    {
        if (!int.TryParse(textBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must contain an integer.", name), textBox);
        if (value < min)
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, min), textBox);
        if (value > max)
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max), textBox);
        return true;
    }

    private static Control Field(string label, Control control) => Field(new TextBlock { Text = label }, control);

    private static Control Field(TextBlock label, Control control)
    {
        var field = new StackPanel { Spacing = 2, Margin = new Thickness(0, 6, 0, 0) };
        field.Children.Add(label);
        control.HorizontalAlignment = HorizontalAlignment.Left;
        field.Children.Add(control);
        return field;
    }

    private static Control Row(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        foreach (var control in controls)
            row.Children.Add(control);
        return row;
    }

    /// <summary>A search file in the list, with its score type and threshold once BlibBuild has read them.</summary>
    private sealed class SearchFile
    {
        public SearchFile(string filePath)
        {
            FilePath = filePath;
        }

        public string FilePath { get; }
        public ScoreType? ScoreType { get; set; }
        public double? ScoreThreshold { get; set; }
        public string? Error { get; set; }

        public override string ToString()
        {
            string name = Path.GetFileName(FilePath);
            if (Error != null)
                return name + @" - " + Error;
            if (ScoreType == null)
                return name + @" - ...";
            return string.Format(CultureInfo.CurrentCulture, @"{0} - {1} {2}", name, ScoreType, ScoreThreshold);
        }
    }
}

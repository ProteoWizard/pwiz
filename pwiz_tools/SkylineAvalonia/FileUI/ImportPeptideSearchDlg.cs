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
/// and the DIA searches Skyline runs itself are not here yet; <see cref="RunPeptideSearchDlg"/> runs a DDA search.
/// </summary>
internal sealed class ImportPeptideSearchDlg : PeptideSearchWizardDlg
{
    public enum Pages { spectra_page, chromatograms_page, match_modifications_page, transition_settings_page, full_scan_settings_page, import_fasta_page }

    private readonly HashSet<Pages> _pagesToSkip = new();

    // Spectral library page
    private readonly RadioButton _workflowDda = new() { Content = "DDA with MS1 filtering", GroupName = "Workflow", IsChecked = true };
    private readonly RadioButton _workflowPrm = new() { Content = "PRM", GroupName = "Workflow" };
    private readonly RadioButton _workflowDia = new() { Content = "DIA", GroupName = "Workflow" };
    private readonly BuildLibraryGridView _searchFiles = new() { Height = 160, MinWidth = 520 };
    private readonly ComboBox _irtStandards = new() { MinWidth = 220 };
    private readonly CheckBox _filterForDocumentPeptides = new() { Content = "Filter for document peptides" };
    private readonly CheckBox _includeAmbiguousMatches = new() { Content = "Include ambiguous matches" };

    // Chromatograms page
    private readonly ListBox _resultsFilesFound = new() { Height = 140, MinWidth = 520 };
    private readonly ListBox _resultsFilesMissing = new() { Height = 80, MinWidth = 520 };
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

    private readonly CheckBox _exclusionUseDiaWindow = new() { Content = "Use DIA precursor window for exclusion" };

    // FASTA page
    private readonly TextBox _fastaFile = new() { MinWidth = 420 };
    private readonly ComboBox _decoyMethod = new()
    {
        MinWidth = 180, ItemsSource = new[] { string.Empty, DecoyGeneration.SHUFFLE_SEQUENCE, DecoyGeneration.REVERSE_SEQUENCE }, SelectedIndex = 0,
    };
    private readonly TextBox _numDecoys = new() { Width = 60, IsEnabled = false, Text = 1.ToString(CultureInfo.CurrentCulture) };
    private readonly CheckBox _autoTrain = new() { Content = "Automatically train mProphet model", IsEnabled = false };

    public ImportPeptideSearchDlg(MainWindow mainWindow, ResultsMemoryDocumentContainer container, string documentPath)
        : base(mainWindow, container, documentPath, "Import Peptide Search")
    {
        _searchFiles.FilesChanged += (_, _) =>
        {
            if (CurrentPage == Pages.spectra_page)
                _next.IsEnabled = IsSpectraPageReady;
        };
        Closed += (_, _) => _searchFiles.Cancel();
        _irtStandards.ItemsSource = Settings.Default.IrtStandardList.ToList();
        _irtStandards.SelectedItem = Settings.Default.IrtStandardList.FirstOrDefault(standard => standard.IsEmpty);
        _decoyMethod.SelectionChanged += (_, _) => UpdateDecoyMethod();
        _autoTrain.IsCheckedChanged += (_, _) => CheckAutoTrain();
        _simultaneousFiles.SelectedIndex = Math.Clamp(Settings.Default.ImportResultsSimultaneousFiles, 0, 2);
        _autoRetry.IsChecked = Settings.Default.ImportResultsDoAutoRetry;
        ShowPage(Pages.spectra_page);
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
        removeFiles.Click += (_, _) => _searchFiles.RemoveFile();
        var fileButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        fileButtons.Children.Add(addFiles);
        fileButtons.Children.Add(removeFiles);
        panel.Children.Add(fileButtons);
        panel.Children.Add(Field("iRT standard peptides:", _irtStandards));
        panel.Children.Add(_includeAmbiguousMatches);
        panel.Children.Add(_filterForDocumentPeptides);
        return panel;
    }

    /// <summary>As BuildLibraryGridView.IsReady: files, each with its score type and threshold.</summary>
    private bool IsSpectraPageReady => _searchFiles.IsReady;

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
        _foundResultsFiles = _importPeptideSearch.GetFoundResultsFiles().ToList();
        // As ImportPeptideSearchDlg.NextPage: for DIA the results are runs the user chooses, not the runs the library's
        // spectra came from, unless the search results are peak boundaries or the library's spectra are DIA
        _hasPeakBoundaries = _searchFiles.FilePaths.All(path => path.EndsWith(BiblioSpecLiteBuilder.EXT_TSV));
        bool librarySpectraDia = _importPeptideSearch.DocLib.LibraryDetails.DataFiles.All(dataFile =>
            dataFile.WorkflowType == pwiz.Skyline.Model.Lib.WorkflowType.DIA);
        _chooseResultsFiles = WorkflowType == Workflow.dia && !_hasPeakBoundaries && !librarySpectraDia;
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

    #region Transition settings page

    /// <summary>
    /// As TransitionSettingsControl.Initialize for the PRM and DIA workflows: the settings
    /// <see cref="ImportPeptideSearch.GetWorkflowTransitionSettings"/> gives them.
    /// </summary>
    private void InitializeTransitionSettings()
    {
        var settings = _document.Settings.TransitionSettings;
        if (WorkflowType != Workflow.dda)
            settings = ImportPeptideSearch.GetWorkflowTransitionSettings(settings, WorkflowType == Workflow.dia);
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
        _exclusionUseDiaWindow.IsChecked = settings.Filter.ExclusionUseDIAWindow;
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
        if (WorkflowType == Workflow.dia)
            panel.Children.Add(_exclusionUseDiaWindow);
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
            measuredIons, settings.Filter.PrecursorMzWindow, WorkflowType == Workflow.dia && _exclusionUseDiaWindow.IsChecked == true,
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
        panel.Children.Add(Field("FASTA file:", row));
        if (OffersDecoys)
        {
            panel.Children.Add(Row(Field("Decoy generation method:", _decoyMethod), Field("Decoys per target:", _numDecoys)));
            panel.Children.Add(_autoTrain);
        }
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
        if (!TryGetDecoysPerTarget(out double decoysPerTarget))
            return;
        string decoyMethod = DecoyMethod;
        bool autoTrain = _autoTrain.IsChecked == true;
        var irtStandard = _importPeptideSearch.IrtStandard;
        var document = fastaPath != null ? UpdateDigestSettings(_document) : _document;
        _next.IsEnabled = false;
        var monitor = new MainWindow.StatusBarProgressMonitor(_mainWindow);
        Task.Run(() =>
        {
            if (fastaPath == null)
                return document;
            var docFasta = ImportPeptideSearch.PrepareImportFasta(document);
            return ImportPeptideSearch.ImportFasta(docFasta, fastaPath, irtStandard, monitor, null, out _, out _, out _);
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
        Close();
    }
}

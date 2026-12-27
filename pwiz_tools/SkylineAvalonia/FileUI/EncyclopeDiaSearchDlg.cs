/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using pwiz.Common.Chemistry;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Menus;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// File > Search > EncyclopeDIA Search, as Skyline's EncyclopeDiaSearchDlg: the FASTA file to search, how Koina predicts its
/// peptides' spectra, the narrow window runs which make a chromatogram library, the wide window runs which are quantified,
/// EncyclopeDIA's settings, and the search itself. Finish adds the two libraries made to the document and goes on in an
/// <see cref="ImportPeptideSearchDlg"/>, which imports the wide window runs.
/// </summary>
internal sealed class EncyclopeDiaSearchDlg : PeptideSearchWizardDlg
{
    public enum Pages { fasta_page, koina_page, narrow_window_page, wide_window_page, search_settings, run_page }

    private const string RUN_TEXT = "Run";
    private const int DEFAULT_NCE = 33;
    private const int MAX_CHARGE = 6;

    private readonly Dictionary<Pages, Control> _pages = new();
    private readonly Button _back = new() { Content = "< Back", MinWidth = 80 };
    private readonly TextBox _fastaFile = new() { MinWidth = 420 };
    private readonly TextBox _defaultCharge = new() { Width = 60, Text = "3" };
    private readonly ComboBox _defaultNce = new() { MinWidth = 60 };
    private readonly TextBox _minCharge = new() { Width = 60, Text = "2" };
    private readonly TextBox _maxCharge = new() { Width = 60, Text = "3" };
    private readonly TextBox _koinaMinMz = new() { Width = 80 };
    private readonly TextBox _koinaMaxMz = new() { Width = 80 };
    private readonly List<ImportPeptideSearch.FoundResultsFile> _narrowWindowFiles = new();
    private readonly List<ImportPeptideSearch.FoundResultsFile> _wideWindowFiles = new();
    private readonly TextBox _ms1Tolerance = new() { Width = 80 };
    private readonly ComboBox _ms1ToleranceUnit = new() { MinWidth = 80 };
    private readonly TextBox _ms2Tolerance = new() { Width = 80 };
    private readonly ComboBox _ms2ToleranceUnit = new() { MinWidth = 80 };
    private readonly EncyclopeDiaHelpers.EncyclopeDiaConfig _config = new();
    private readonly SearchProgressPanel _searchProgress = new();
    private CancellationTokenSource? _cancellation; // Set while the search runs
    private EncyclopeDiaHelpers.FastaToKoinaInputCsvConfig _koinaSettings = new();
    private EncyclopeDiaSettings? _searchedSettings; // What the last search which succeeded searched

    public EncyclopeDiaSearchDlg(MainWindow mainWindow, ResultsMemoryDocumentContainer container, string documentPath)
        : base(mainWindow, container, documentPath, "EncyclopeDIA Search")
    {
        _defaultNce.ItemsSource = Enumerable.Range(EncyclopeDiaHelpers.FastaToKoinaInputCsvConfig.MinNCE,
            EncyclopeDiaHelpers.FastaToKoinaInputCsvConfig.MaxNCE - EncyclopeDiaHelpers.FastaToKoinaInputCsvConfig.MinNCE + 1).ToList();
        _defaultNce.SelectedItem = DEFAULT_NCE;
        ShowTolerance(_ms1Tolerance, _ms1ToleranceUnit, _config.Ptol, _config.PtolUnits);
        ShowTolerance(_ms2Tolerance, _ms2ToleranceUnit, _config.Ftol, _config.FtolUnits);
        _back.Click += (_, _) => ShowPage(CurrentPage - 1);
        _buttons.Children.Insert(0, _back);
        _searchProgress.CancelClick += (_, _) => _cancellation?.Cancel();
        Closing += ConfirmCancelRun;
        ShowPage(Pages.fasta_page);
    }

    public Pages CurrentPage { get; private set; }

    protected override Workflow WorkflowType => Workflow.dia;

    private static void ShowTolerance(TextBox tolerance, ComboBox unit, double? value, EncyclopeDiaHelpers.EncyclopeDiaConfig.MassErrorType? errorType)
    {
        // In the order of MzTolerance.Units
        unit.ItemsSource = new[] { "Da", "ppm" };
        unit.SelectedIndex = (int)(errorType == EncyclopeDiaHelpers.EncyclopeDiaConfig.MassErrorType.PPM ? MzTolerance.Units.ppm : MzTolerance.Units.mz);
        tolerance.Text = value?.ToString(CultureInfo.CurrentCulture);
    }

    #region Pages

    private void ShowPage(Pages page)
    {
        CurrentPage = page;
        _pageTitle.Text = page switch
        {
            Pages.fasta_page => "Choose FASTA",
            Pages.koina_page => "Koina Settings",
            Pages.narrow_window_page => "Specify Narrow Window Results",
            Pages.wide_window_page => "Specify Wide Window Results",
            Pages.search_settings => "EncyclopeDIA Settings",
            _ => "Run Search",
        };
        if (!_pages.TryGetValue(page, out var content))
        {
            content = _pages[page] = page switch
            {
                Pages.fasta_page => CreateFastaPage(),
                Pages.koina_page => CreateKoinaPage(),
                Pages.narrow_window_page => CreateResultsFilesPage(_narrowWindowFiles),
                Pages.wide_window_page => CreateResultsFilesPage(_wideWindowFiles),
                Pages.search_settings => CreateSearchSettingsPage(),
                _ => _searchProgress,
            };
        }
        _pageHost.Content = content;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool running = _cancellation != null;
        _back.IsEnabled = CurrentPage != Pages.fasta_page && !running;
        _next.Content = CurrentPage switch
        {
            Pages.run_page => FINISH_TEXT,
            Pages.search_settings => RUN_TEXT,
            _ => NEXT_TEXT,
        };
        _next.IsEnabled = CurrentPage != Pages.run_page || !running && _searchedSettings != null;
        _searchProgress.SetRunning(running, running || _searchedSettings != null);
    }

    protected override async void NextPage()
    {
        try
        {
            if (CurrentPage == Pages.run_page)
            {
                await ImportLibraries();
                return;
            }
            if (!LeavePage())
                return;
            ShowPage(CurrentPage + 1);
            if (CurrentPage == Pages.run_page)
                await Run();
        }
        catch (Exception x)
        {
            _ = MessageDlg.Show(this, x.Message);
        }
    }

    /// <summary>Whether what the page asks for is valid.</summary>
    private bool LeavePage()
    {
        switch (CurrentPage)
        {
            case Pages.fasta_page:
                if (!File.Exists(FastaPath))
                    return ShowError("A FASTA file is required for an EncyclopeDIA/Koina search.", _fastaFile);
                break;
            case Pages.koina_page:
                return UpdateKoinaSettings();
            case Pages.search_settings:
                return UpdateSearchSettings();
        }
        return true;
    }

    private string FastaPath => _fastaFile.Text?.Trim() ?? string.Empty;

    private Control CreateFastaPage()
    {
        var browse = new Button { Content = "Browse..." };
        browse.Click += async (_, _) =>
        {
            if (await FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions { Title = "Open FASTA" }) is { } path)
                _fastaFile.Text = path;
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(_fastaFile);
        row.Children.Add(browse);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        panel.Children.Add(CreateDigestFields());
        panel.Children.Add(Field("FASTA file:", row));
        return panel;
    }

    private Control CreateKoinaPage()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        panel.Children.Add(Row(Field("Default charge:", _defaultCharge), Field("Default NCE:", _defaultNce)));
        panel.Children.Add(Row(Field("Min charge:", _minCharge), Field("Max charge:", _maxCharge)));
        panel.Children.Add(Row(Field("Min m/z:", _koinaMinMz), Field("Max m/z:", _koinaMaxMz)));
        return panel;
    }

    private bool UpdateKoinaSettings()
    {
        if (!TryParseInt(_defaultCharge, "Default charge", 1, MAX_CHARGE, out int defaultCharge) ||
            !TryParseInt(_minCharge, "Min charge", 1, MAX_CHARGE, out int minCharge) ||
            !TryParseInt(_maxCharge, "Max charge", minCharge, MAX_CHARGE, out int maxCharge) ||
            !TryParseMz(_koinaMinMz, "Min m/z", 0, out var minMz) ||
            !TryParseMz(_koinaMaxMz, "Max m/z", minMz ?? 0, out var maxMz))
        {
            return false;
        }
        _koinaSettings = new EncyclopeDiaHelpers.FastaToKoinaInputCsvConfig
        {
            DefaultCharge = defaultCharge,
            DefaultNCE = _defaultNce.SelectedItem as int? ?? DEFAULT_NCE,
            MinCharge = minCharge,
            MaxCharge = maxCharge,
            MinMz = minMz,
            MaxMz = maxMz,
        };
        return true;
    }

    // Blank for no limit
    private bool TryParseMz(TextBox textBox, string name, double min, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(textBox.Text))
            return true;
        if (!TryParseDouble(textBox, name, min, TransitionInstrument.MAX_MEASURABLE_MZ, out double mz))
            return false;
        value = mz;
        return true;
    }

    private Control CreateResultsFilesPage(List<ImportPeptideSearch.FoundResultsFile> resultsFiles)
    {
        var list = new ListBox { Height = 200, MinWidth = 520, SelectionMode = SelectionMode.Multiple };
        void UpdateList() => list.ItemsSource = resultsFiles.Select(file => file.Name).ToList();
        var browse = new Button { Content = "Browse...", MinWidth = 80 };
        browse.Click += async (_, _) =>
        {
            await BrowseResultsFiles(resultsFiles);
            UpdateList();
        };
        var remove = new Button { Content = "Remove", MinWidth = 80 };
        remove.Click += (_, _) =>
        {
            foreach (int index in list.Selection.SelectedIndexes.OrderByDescending(index => index).ToList())
                resultsFiles.RemoveAt(index);
            UpdateList();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(browse);
        buttons.Children.Add(remove);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = "Results files:" });
        panel.Children.Add(list);
        panel.Children.Add(buttons);
        return panel;
    }

    private Control CreateSearchSettingsPage()
    {
        var additionalSettings = new Button { Content = "Additional Settings..." };
        additionalSettings.Click += (_, _) => _ = new KeyValueGridDlg("Additional Settings", _config.Parameters.Values).ShowDialog(this);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        panel.Children.Add(Row(Field("MS1 tolerance:", _ms1Tolerance), Field("MS1 tolerance unit:", _ms1ToleranceUnit)));
        panel.Children.Add(Row(Field("MS2 tolerance:", _ms2Tolerance), Field("MS2 tolerance unit:", _ms2ToleranceUnit)));
        panel.Children.Add(additionalSettings);
        return panel;
    }

    private bool UpdateSearchSettings()
    {
        if (!TryParseDouble(_ms1Tolerance, "MS1 tolerance", 0, double.MaxValue, out double ms1Tolerance) ||
            !TryParseDouble(_ms2Tolerance, "MS2 tolerance", 0, double.MaxValue, out double ms2Tolerance))
        {
            return false;
        }
        _config.Ptol = ms1Tolerance;
        _config.PtolUnits = GetErrorType(_ms1ToleranceUnit);
        _config.Ftol = ms2Tolerance;
        _config.FtolUnits = GetErrorType(_ms2ToleranceUnit);
        return true;
    }

    private static EncyclopeDiaHelpers.EncyclopeDiaConfig.MassErrorType GetErrorType(ComboBox unit)
    {
        return unit.SelectedIndex == (int)MzTolerance.Units.ppm
            ? EncyclopeDiaHelpers.EncyclopeDiaConfig.MassErrorType.PPM
            : EncyclopeDiaHelpers.EncyclopeDiaConfig.MassErrorType.AMU;
    }

    #endregion

    #region Search

    private EncyclopeDiaSettings GetSettings(string? chromLibraryPath = null, string? quantLibraryPath = null)
    {
        // The digestion may have changed since the Koina page
        var peptideSettings = UpdateDigestSettings(_document).Settings.PeptideSettings;
        _koinaSettings.MaxMissedCleavage = peptideSettings.DigestSettings.MaxMissedCleavages;
        return new EncyclopeDiaSettings(
            new ImportFastaSettings(peptideSettings.Enzyme, peptideSettings.DigestSettings.MaxMissedCleavages, FastaPath, null, null,
                string.Empty, null, false, null),
            _koinaSettings, _narrowWindowFiles.Select(file => new MsDataFilePath(file.Path)).ToList(),
            _wideWindowFiles.Select(file => new MsDataFilePath(file.Path)).ToList(), _config, chromLibraryPath, quantLibraryPath);
    }

    private async Task Run()
    {
        _searchedSettings = null;
        var cancellation = _cancellation = new CancellationTokenSource();
        _searchProgress.Clear();
        UpdateButtons();
        try
        {
            if (!await SearchToolDownload.CheckConfiguredTools(this, EncyclopeDiaHelpers.FilesToDownload, () => ToolsMenu.EditSearchTools(this, FileDialogs)) ||
                !await SearchToolDownload.Download(this, "EncyclopeDIA", EncyclopeDiaHelpers.FilesToDownload))
            {
                _searchProgress.AddLogLine("EncyclopeDIA is required for the search.");
                return;
            }
            var settings = GetSettings();
            var monitor = _searchProgress.CreateMonitor(cancellation.Token);
            await Task.Run(() =>
            {
                IProgressStatus status = new ProgressStatus();
                EncyclopeDiaSearch.Run(settings, monitor, () => _searchProgress.CreateFilesMonitor(cancellation.Token), cancellation.Token, ref status);
            });
            cancellation.Token.ThrowIfCancellationRequested();
            _searchedSettings = GetSettings(EncyclopeDiaSearch.GetChromLibraryPath(settings), EncyclopeDiaSearch.GetQuantLibraryPath(settings));
            _searchProgress.ShowCompleted();
            _searchProgress.AddLogLine("Search done.");
        }
        catch (Exception x)
        {
            if (cancellation.IsCancellationRequested)
            {
                _searchProgress.AddLogLine("Search canceled.");
                return;
            }
            _searchProgress.AddLogLine(x.Message);
            _searchProgress.AddLogLine("Search failed.");
        }
        finally
        {
            _searchProgress.HideFiles();
            _cancellation = null;
            UpdateButtons();
        }
    }

    private async void ConfirmCancelRun(object? sender, WindowClosingEventArgs e)
    {
        if (_cancellation is not { } cancellation)
            return;
        e.Cancel = true;
        if (await MultiButtonMsgDlg.ShowYesNo(this, "Cannot close wizard while the search is running. Do you want to cancel the search?"))
            cancellation.Cancel();
    }

    /// <summary>
    /// As EncyclopeDiaSearchDlg.ImportEncyclopediaLibrary: the document gets the libraries the search made, and an
    /// <see cref="ImportPeptideSearchDlg"/> takes it from there. This wizard closes when that one finishes.
    /// </summary>
    private async Task ImportLibraries()
    {
        var settings = _searchedSettings!;
        string quantLibraryPath = settings.EncyclopeDiaQuantLibrary.Path;
        var libraries = new List<Library>();
        var librarySpecs = new List<LibrarySpec>();
        string libraryPath = string.Empty;
        try
        {
            var broker = new ProgressWaitBroker(monitor =>
            {
                foreach (string path in new[] { quantLibraryPath, settings.EncyclopeDiaChromLibrary.Path })
                {
                    libraryPath = path;
                    var library = EncyclopeDiaLibrary.Load(new EncyclopeDiaSpec(path, path), new DefaultFileLoadMonitor(monitor));
                    libraries.Add(library);
                    librarySpecs.Add(library.CreateSpec(path));
                }
            });
            bool completed = await LongWaitDlg.PerformWork(this, "Loading Library", "Loading Library", broker.PerformWork);
            if (broker.Status.IsError)
                throw broker.Status.ErrorException;
            if (!completed)
                return;
        }
        catch (Exception x)
        {
            await MessageDlg.Show(this, TextUtil.LineSeparate(
                string.Format(CultureInfo.CurrentCulture, "An error occurred attempting to import the {0} library.", libraryPath), x.Message));
            return;
        }
        _mainWindow.DocumentWindow.ModifyDocument("Ran EncyclopeDIA Search",
            doc => doc.ChangeSettings(doc.Settings.ChangePeptideSettings(
                doc.Settings.PeptideSettings.ChangeLibraries(doc.Settings.PeptideSettings.Libraries.ChangeLibraries(librarySpecs, libraries)))),
            settings.EntryCreator.Create);

        var searchedFiles = new ImportPeptideSearchDlg.SearchedFiles(quantLibraryPath, _wideWindowFiles.ToList(), FastaPath,
            settings.FastaSettings.Enzyme.GetKey(), settings.FastaSettings.MaxMissedCleavages);
        if (await new ImportPeptideSearchDlg(_mainWindow, _container, _documentPath, searchedFiles) { FileDialogs = FileDialogs }.ShowDialog<bool>(this))
        {
            Close();
            return;
        }
        foreach (var stream in libraries.SelectMany(library => library.ReadStreams))
            stream.CloseStream();
    }

    #endregion
}

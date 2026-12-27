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
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Hibernate;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Lib.Midas;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Graphs;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// View > Libraries > Library Explorer, as Skyline's ViewLibraryDlg (Spectral Library Explorer): a window
/// beside the main window that chooses one of the user's spectral libraries, lists its peptides or molecules
/// a page of 100 at a time, filtered by the start of their text in the chosen field (or anywhere in it after
/// a "*"), and graphs the best spectrum of the selected entry with its peaks matched to the fragment ions of
/// the current settings and the modifications found for the library. Add adds the selected entry to the
/// document and Add All every entry of the library that matches the document's settings, after saying how
/// much it will add, optionally associating them with the proteins of the background proteome. A library with
/// modifications the document and the user's settings lack is opened with the Add Modifications dialog. An entry
/// with redundant spectra offers each of them, by its file and retention time.
/// </summary>
internal sealed class ViewLibraryDlg : Window
{
    private const int PAGE_SIZE = 100;
    private const string NUM_FORMAT = "#,0";

    private readonly MainWindow _mainWindow;
    private readonly ComboBox _comboLibrary = new() { MinWidth = 300 };
    private readonly TextBox _textFilter = new() { MinWidth = 110 };
    private readonly ComboBox _comboFilterCategory = new() { MinWidth = 110 };
    private readonly TextBlock _peptideLabel = new() { Text = "Peptide:", Margin = new Thickness(0, 6, 0, 2) };
    private readonly ListBox _listPeptide = new();
    private readonly TextBlock _peptideCount = new();
    private readonly TextBlock _pageCount = new();
    private readonly Button _previous = new() { Content = "<< Previous" };
    private readonly Button _next = new() { Content = "Next >>" };
    private readonly TextBlock _labelFile = new();
    private readonly TextBlock _labelRT = new();
    private readonly ComboBox _comboRedundantSpectra = new() { Name = "comboRedundantSpectra", MinWidth = 240, IsVisible = false };
    // The entry whose spectra are in the list, and their names
    private ViewLibraryPepInfo? _redundantSpectraEntry;
    private IReadOnlyList<string> _redundantSpectraNames = Array.Empty<string>();
    private readonly LibraryMatchView _graph = new();
    private readonly SpectrumPropertySheet _propertySheet = new();
    private SpectrumProperties? _spectrumProperties;
    // The ions to show, each with whether it is shown and how to show or hide it
    private readonly List<(ToggleButton Button, Func<bool> IsShown)> _ionButtons = new();

    private readonly Button _add = new() { Content = "Add", MinWidth = 80 };
    private readonly Button _addAll = new() { Content = "Add All...", MinWidth = 80 };
    private readonly CheckBox _associateProteins = new() { Content = "Associate proteins" };
    private readonly GlobalQValueFilterPanel _qValueFilter = new();
    private readonly CheckBox _showModMasses = new()
    {
        Name = "cbShowModMasses", Content = "Show modification masses", IsChecked = Settings.Default.ShowModMassesInExplorer
    };

    private Library? _selectedLibrary;
    private LibrarySpec? _selectedSpec;
    // A library the window loaded itself, rather than took from the document, whose file it closes
    private bool _ownsLibrary;
    private ViewLibraryPepInfoList? _peptides;
    private IList<int> _currentRange = Array.Empty<int>();
    private LibKeyModificationMatcher _matcher = new();
    private int _page;
    private bool _updating;
    // The settings the list was last matched to
    private SrmSettings? _shownSettings;
    // As ViewLibraryDlg: the filter text of each filter field, kept as the user flips between them
    private readonly Dictionary<string, string> _filterTextPerCategory = new();
    private string? _previousCategory;

    public ViewLibraryDlg(MainWindow mainWindow, string? libraryName)
    {
        _mainWindow = mainWindow;
        Title = "Spectral Library Explorer";
        Width = 900;
        Height = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        foreach (var name in LibraryNames())
            _comboLibrary.Items.Add(name);
        _comboLibrary.SelectionChanged += (_, _) =>
        {
            if (!_updating)
                ChangeSelectedLibrary();
        };
        _textFilter.TextChanged += (_, _) =>
        {
            if (!_updating)
                FilterAndUpdate();
        };
        _comboFilterCategory.SelectionChanged += (_, _) =>
        {
            if (!_updating)
                ChangeFilterCategory();
        };
        _listPeptide.SelectionChanged += (_, _) =>
        {
            if (!_updating)
                UpdateGraph();
        };
        _listPeptide.ItemTemplate = new FuncDataTemplate<ViewLibraryPepInfo>((_, _) => CreateEntryView(), true);
        _previous.Click += (_, _) => PreviousPage();
        _next.Click += (_, _) => NextPage();
        _graph.DialogOwner = this;
        _graph.OptionsChanged += UpdateGraph;
        _graph.SpectrumChanged += UpdateProperties;

        var libraryRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8) };
        libraryRow.Children.Add(new TextBlock { Text = "Library:", VerticalAlignment = VerticalAlignment.Center });
        libraryRow.Children.Add(_comboLibrary);
        var details = new Button { Name = "btnLibDetails", Content = "..." };
        ToolTip.SetTip(details, "Library Details");
        details.Click += (_, _) =>
        {
            if (_selectedLibrary != null)
                _ = new SpectrumLibraryInfoDlg(_selectedLibrary.LibraryDetails).ShowDialog(this);
        };
        libraryRow.Children.Add(details);
        libraryRow.Children.Add(_showModMasses);
        _showModMasses.IsCheckedChanged += (_, _) =>
        {
            Settings.Default.ShowModMassesInExplorer = _showModMasses.IsChecked == true;
            ShowEntries(_listPeptide.SelectedIndex);
        };

        var filterRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        filterRow.Children.Add(new TextBlock { Text = "Filter:", VerticalAlignment = VerticalAlignment.Center });
        filterRow.Children.Add(_textFilter);
        filterRow.Children.Add(new TextBlock { Text = "By:", VerticalAlignment = VerticalAlignment.Center });
        filterRow.Children.Add(_comboFilterCategory);

        var pageRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        pageRow.Children.Add(_previous);
        pageRow.Children.Add(_next);
        pageRow.Children.Add(_pageCount);
        _pageCount.VerticalAlignment = VerticalAlignment.Center;

        // In reading order, so the list is named by the label above it
        var listPanel = new Grid { Width = 300, Margin = new Thickness(8, 0, 4, 0), RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto") };
        var listRows = new Control[] { filterRow, _peptideLabel, _listPeptide, _peptideCount, pageRow };
        for (int row = 0; row < listRows.Length; row++)
        {
            Grid.SetRow(listRows[row], row);
            listPanel.Children.Add(listRows[row]);
        }

        var spectrumInfo = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(0, 0, 0, 4) };
        spectrumInfo.Children.Add(_labelFile);
        spectrumInfo.Children.Add(_comboRedundantSpectra);
        spectrumInfo.Children.Add(_labelRT);
        _labelFile.VerticalAlignment = _labelRT.VerticalAlignment = VerticalAlignment.Center;
        _comboRedundantSpectra.SelectionChanged += (_, _) =>
        {
            if (!_updating)
                UpdateGraph();
        };
        var graphPanel = new DockPanel { Margin = new Thickness(4, 0, 8, 0) };
        DockPanel.SetDock(spectrumInfo, PanelDock.Top);
        graphPanel.Children.Add(spectrumInfo);
        var ionButtons = CreateIonButtons();
        DockPanel.SetDock(ionButtons, PanelDock.Right);
        graphPanel.Children.Add(ionButtons);
        DockPanel.SetDock(_propertySheet, PanelDock.Right);
        graphPanel.Children.Add(_propertySheet);
        graphPanel.Children.Add(_graph);

        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 80 };
        close.Click += (_, _) => Close();
        _add.Click += (_, _) => AddPeptide();
        _addAll.Click += (_, _) => AddAllPeptides();
        var buttons = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(close, PanelDock.Right);
        var addButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        addButtons.Children.Add(_add);
        addButtons.Children.Add(_addAll);
        addButtons.Children.Add(_associateProteins);
        addButtons.Children.Add(_qValueFilter);
        buttons.Children.Add(close);
        buttons.Children.Add(addButtons);

        var panel = new DockPanel();
        DockPanel.SetDock(libraryRow, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        DockPanel.SetDock(listPanel, PanelDock.Left);
        panel.Children.Add(libraryRow);
        panel.Children.Add(buttons);
        panel.Children.Add(listPanel);
        panel.Children.Add(graphPanel);
        Content = panel;

        _mainWindow.DocumentShown += OnDocumentShown;
        Closed += (_, _) =>
        {
            _mainWindow.DocumentShown -= OnDocumentShown;
            CloseLibrary();
        };

        // As ViewLibraryDlg: the named library, else the first in the list
        int index = libraryName != null ? _comboLibrary.Items.IndexOf(libraryName) : -1;
        if (index < 0 && _comboLibrary.Items.Count > 0)
            index = 0;
        if (index >= 0)
        {
            _updating = true;
            _comboLibrary.SelectedIndex = index;
            _updating = false;
            // Once this shows, as a library with modifications to add asks about them over it
            Opened += (_, _) => ChangeSelectedLibrary();
        }
        else
        {
            UpdateLibraryContents();
        }
    }

    // The tool bar on the right of the spectrum, which shows and hides ion types and charges
    private Control CreateIonButtons()
    {
        var set = Settings.Default;
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(4, 0, 0, 0) };
        AddIonButton(panel, "A", "A-ions", () => set.ShowAIons, value => set.ShowAIons = value);
        AddIonButton(panel, "B", "B-ions", () => set.ShowBIons, value => set.ShowBIons = value);
        AddIonButton(panel, "C", "C-ions", () => set.ShowCIons, value => set.ShowCIons = value);
        AddIonButton(panel, "X", "X-ions", () => set.ShowXIons, value => set.ShowXIons = value);
        AddIonButton(panel, "Y", "Y-ions", () => set.ShowYIons, value => set.ShowYIons = value);
        AddIonButton(panel, "Z", "Z-ions", () => set.ShowZIons, value => set.ShowZIons = value);
        panel.Children.Add(new Separator());
        AddIonButton(panel, "1", "Charge 1 ions", () => set.ShowCharge1, value => set.ShowCharge1 = value);
        AddIonButton(panel, "2", "Charge 2 ions", () => set.ShowCharge2, value => set.ShowCharge2 = value);
        return panel;
    }

    private void AddIonButton(Panel panel, string text, string toolTip, Func<bool> isShown, Action<bool> show)
    {
        var button = new ToggleButton { Content = text, Width = 26, Padding = new Thickness(0, 3), HorizontalContentAlignment = HorizontalAlignment.Center, IsChecked = isShown() };
        ToolTip.SetTip(button, toolTip);
        AutomationProperties.SetName(button, toolTip);
        button.Click += (_, _) =>
        {
            show(button.IsChecked == true);
            UpdateGraph();
        };
        _ionButtons.Add((button, isShown));
        panel.Children.Add(button);
    }

    /// <summary>
    /// As SkylineWindow.ViewSpectralLibraries: brings the open window forward, else opens one on the
    /// library named, or on the document's first. With no library to show, says so.
    /// </summary>
    public static void ShowFor(MainWindow mainWindow, string? libraryName = null)
    {
        if (mainWindow.OwnedWindows.OfType<ViewLibraryDlg>().FirstOrDefault() is { } open)
        {
            open.Activate();
            return;
        }
        if (Settings.Default.SpectralLibraryList.Count == 0 && FirstDocumentLibraryName(mainWindow.Document) == null)
        {
            _ = MessageDialog.ShowAsync(mainWindow,
                "No libraries to show. Add a library in Settings > Peptide Settings > Library.", MainWindow.AppName);
            return;
        }
        new ViewLibraryDlg(mainWindow, libraryName ?? FirstDocumentLibraryName(mainWindow.Document)).Show(mainWindow);
    }

    /// <summary>
    /// As SkylineWindow.ViewSpectralLibraries: the name of the document's first library, the one the
    /// window starts with, or null when the document has none.
    /// </summary>
    public static string? FirstDocumentLibraryName(SrmDocument? document)
    {
        var libraries = document?.Settings.PeptideSettings.Libraries;
        if (libraries == null)
            return null;
        for (int i = 0; i < libraries.LibrarySpecs.Count; i++)
        {
            var name = libraries.Libraries[i]?.Name ?? libraries.LibrarySpecs[i]?.Name;
            if (!string.IsNullOrEmpty(name))
                return name;
        }
        return null;
    }

    // The open document, or an empty one before a document is opened
    private SrmDocument Document => _mainWindow.Document ?? new SrmDocument(SrmSettingsList.GetDefault());

    // The libraries of the user's list, and those of the document not in it
    private IEnumerable<string> LibraryNames()
    {
        var names = Settings.Default.SpectralLibraryList.Select(spec => spec.Name).ToList();
        var docSpecs = _mainWindow.Document?.Settings.PeptideSettings.Libraries.LibrarySpecs ?? Array.Empty<LibrarySpec>();
        names.AddRange(docSpecs.Where(spec => spec != null && !names.Contains(spec.Name)).Select(spec => spec.Name));
        return names;
    }

    private LibrarySpec? FindSpec(string name)
    {
        var docSpec = _mainWindow.Document?.Settings.PeptideSettings.Libraries.LibrarySpecs
            .FirstOrDefault(spec => spec != null && spec.Name == name);
        if (docSpec != null)
            return docSpec;
        return Settings.Default.SpectralLibraryList.FirstOrDefault(spec => spec.Name == name);
    }

    /// <summary>
    /// As ViewLibraryDlg.LoadLibrary: the document's loaded copy of the chosen library when it has one, else
    /// the library loaded from its file, apart from the window.
    /// </summary>
    private void ChangeSelectedLibrary()
    {
        CloseLibrary();
        var name = _comboLibrary.SelectedItem as string;
        var spec = name != null ? FindSpec(name) : null;
        _selectedSpec = spec;
        if (spec == null)
        {
            UpdateLibraryContents();
            return;
        }
        var library = DocumentLibrary(spec) ?? _mainWindow.DocumentContainer?.LibraryManager.TryGetLibrary(spec);
        if (library != null)
        {
            _selectedLibrary = library;
            UpdateLibraryContents();
            return;
        }
        _peptideCount.Text = "Loading library...";
        _comboLibrary.IsEnabled = false;
        Task.Run(() => spec.LoadLibrary(new DefaultFileLoadMonitor(new SilentProgressMonitor()))).ContinueWith(task =>
        {
            _comboLibrary.IsEnabled = true;
            if (task.Exception != null || task.Result == null)
            {
                var message = string.Format(CultureInfo.CurrentCulture,
                    "An error occurred attempting to import the {0} library.", spec.Name);
                if (task.Exception != null)
                    message += Environment.NewLine + task.Exception.GetBaseException().Message;
                _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
            }
            else if (Equals(_comboLibrary.SelectedItem, spec.Name))
            {
                _selectedLibrary = task.Result;
                _ownsLibrary = true;
            }
            UpdateLibraryContents();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private Library? DocumentLibrary(LibrarySpec spec)
    {
        var libraries = _mainWindow.Document?.Settings.PeptideSettings.Libraries;
        if (libraries == null)
            return null;
        for (int i = 0; i < libraries.LibrarySpecs.Count; i++)
        {
            if (libraries.LibrarySpecs[i]?.Name == spec.Name && libraries.Libraries[i] is { IsLoaded: true } library)
                return library;
        }
        return null;
    }

    private void CloseLibrary()
    {
        if (_ownsLibrary && _selectedLibrary != null)
        {
            foreach (var pooledStream in _selectedLibrary.ReadStreams)
                pooledStream.CloseStream();
        }
        _selectedLibrary = null;
        _ownsLibrary = false;
    }

    /// <summary>
    /// As ViewLibraryDlg.UpdateViewLibraryDlg: matches the modifications of the library to the document's, asking
    /// about those neither the document nor the user's settings have, then shows its entries.
    /// </summary>
    private async void UpdateLibraryContents()
    {
        _peptides = null;
        _currentRange = Array.Empty<int>();
        _listPeptide.Items.Clear();
        var library = _selectedLibrary;
        // Hidden when the library has none
        _qValueFilter.Levels = library?.GlobalQValueLevels.ToList() ?? new List<GlobalQValueLevel>();
        if (library is not (null or MidasLibrary))
        {
            await MatchModifications(library);
            if (!ReferenceEquals(library, _selectedLibrary))
                return;
        }
        else
        {
            _matcher = new LibKeyModificationMatcher();
        }
        ShowLibraryContents();
    }

    /// <summary>
    /// As ViewLibraryDlg.MatchModifications: the entries are matched with the modifications found for the library,
    /// with those the user chooses in Add Modifications, or, when that is canceled, with the document's own.
    /// </summary>
    private async Task MatchModifications(Library library)
    {
        var modificationMatches = new LibraryModificationMatches(Document.Settings, library);
        _matcher = modificationMatches.Matcher;
        if (string.IsNullOrEmpty(_matcher.FoundMatches) && modificationMatches.UnmatchedSequences.Count == 0)
            return;
        if (modificationMatches.MatchedMods.Count == 0 && modificationMatches.UnmatchedSequences.Count == 0 ||
            !await new AddModificationsDlg(modificationMatches).ShowDialog<bool>(this))
        {
            _matcher.ClearMatches();
            return;
        }
        if (modificationMatches.HasNewMods)
        {
            _mainWindow.DocumentWindow.ModifyDocument(LibResources.ViewLibraryDlg_MatchModifications_Add_modifications,
                modificationMatches.ChangeDocument, modificationMatches.CreateAuditLogEntry);
            Document.Settings.UpdateDefaultModifications(false);
        }
    }

    /// <summary>
    /// As ViewLibraryDlg.OnDocumentChange: entries are matched again when the document's transition settings or
    /// modifications change.
    /// </summary>
    private void OnDocumentShown(SrmDocument document)
    {
        var before = _shownSettings;
        if (_peptides == null || before == null)
            return;
        var modificationsBefore = before.PeptideSettings.Modifications;
        var modifications = document.Settings.PeptideSettings.Modifications;
        bool modificationsChanged = !Equals(modificationsBefore, modifications);
        if (!modificationsChanged && Equals(before.TransitionSettings, document.Settings.TransitionSettings))
            return;
        if (modificationsChanged && _matcher.HasMatches)
            _matcher.UpdateMatches(modificationsBefore, modifications);
        ShowEntries(_listPeptide.SelectedIndex);
        UpdateGraph();
    }

    /// <summary>The entries of the library, the first page of them, unfiltered.</summary>
    private void ShowLibraryContents()
    {
        IEnumerable<ViewLibraryPepInfo> pepInfos = Array.Empty<ViewLibraryPepInfo>();
        if (_selectedLibrary != null)
        {
            var library = _selectedLibrary;
            pepInfos = library.Keys.Select(key => WithIonMobility(library, new ViewLibraryPepInfo(key, library.TryGetLibInfo(key, out var libInfo) ? libInfo : null)));
        }
        _peptides = new ViewLibraryPepInfoList(pepInfos, _matcher, string.Empty, out var allPeptides);
        _peptideLabel.Text = allPeptides ? "Peptide:" : "Molecule:";

        _updating = true;
        _comboFilterCategory.Items.Clear();
        foreach (var category in _peptides._stringSearchFields)
            _comboFilterCategory.Items.Add(_peptides.comboFilterCategoryDict[category]);
        foreach (var category in _peptides._accessionNumberTypes)
            _comboFilterCategory.Items.Add(category);
        _comboFilterCategory.SelectedIndex = 0;
        _filterTextPerCategory.Clear();
        _previousCategory = null;
        _textFilter.Text = string.Empty;
        _updating = false;
        FilterAndUpdate();
    }

    /// <summary>
    /// As ViewLibraryDlg.comboFilterCategory_SelectedIndexChanged: filtering by precursor m/z first works
    /// out the m/z of every entry, and each field keeps its own filter text.
    /// </summary>
    private void ChangeFilterCategory()
    {
        if (_peptides == null || _comboFilterCategory.SelectedItem is not string category)
            return;
        if (category == pwiz.Skyline.Properties.Resources.PeptideTipProvider_RenderTip_Precursor_m_z && !_peptides._mzCalculated)
            CalculateEveryMz(_peptides);
        _peptides.CreateCachedList(category);
        if (category != _previousCategory)
        {
            var text = _filterTextPerCategory.TryGetValue(category, out var kept) ? kept : string.Empty;
            if (_textFilter.Text != text)
            {
                // The text box's change filters the list
                _textFilter.Text = text;
                return;
            }
        }
        FilterAndUpdate();
    }

    // As ViewLibraryPepInfoList.CalculateEveryMz, with the settings of this window's document
    private void CalculateEveryMz(ViewLibraryPepInfoList peptides)
    {
        var documentSettings = Document.Settings;
        foreach (var entry in peptides)
        {
            if (entry.Key.IsPrecursorKey)
                entry.PrecursorMz = entry.Key.PrecursorMz.GetValueOrDefault();
            else if (entry.Target != null)
            {
                entry.GetPeptideInfo(documentSettings, _matcher, out var settings, out var precursor, out var mods);
                entry.PrecursorMz = entry.CalcMz(settings, precursor, mods);
            }
        }
        peptides._mzCalculated = true;
    }

    /// <summary>As ViewLibraryDlg.FilterAndUpdate: the entries the filter text matches, from the first page.</summary>
    private void FilterAndUpdate()
    {
        if (_peptides == null)
            return;
        var category = _comboFilterCategory.SelectedItem as string ?? string.Empty;
        var filterText = _textFilter.Text ?? string.Empty;
        _currentRange = _peptides.Filter(filterText, category);
        _filterTextPerCategory[category] = filterText;
        _previousCategory = category;
        _page = _currentRange.Count > 0 ? 1 : 0;
        UpdatePage();
    }

    private int Pages => (_currentRange.Count + PAGE_SIZE - 1) / PAGE_SIZE;

    private void PreviousPage()
    {
        if (_page <= 1)
            return;
        _page--;
        UpdatePage();
    }

    private void NextPage()
    {
        if (_page >= Pages)
            return;
        _page++;
        UpdatePage();
    }

    /// <summary>
    /// As ViewLibraryDlg.UpdateStatusArea and UpdateListPeptide: the entries of the current page, the first
    /// selected, and which of them are shown.
    /// </summary>
    private void UpdatePage()
    {
        int start = PageStart;
        int end = Math.Min(start + PAGE_SIZE, _currentRange.Count);
        ShowEntries(0);

        bool hasPeptides = _peptides == null || _peptides.All(entry => entry.Key.IsProteomicKey);
        var countFormat = hasPeptides ? "Peptides {0} through {1} of {2} total." : "Molecules {0} through {1} of {2} total.";
        int showStart = _currentRange.Count > 0 ? start + 1 : 0;
        _peptideCount.Text = string.Format(CultureInfo.CurrentCulture, countFormat, showStart.ToString(NUM_FORMAT),
            end.ToString(NUM_FORMAT), _currentRange.Count.ToString(NUM_FORMAT));
        _pageCount.Text = string.Format(CultureInfo.CurrentCulture, "Page {0} of {1}", _page, Pages);
        _previous.IsEnabled = _page > 1;
        _next.IsEnabled = _page < Pages;
        UpdateGraph();
    }

    private int PageStart => _page > 0 ? (_page - 1) * PAGE_SIZE : 0;

    /// <summary>
    /// As ViewLibraryDlg.UpdateListPeptide: the entries of the current page, each with the peptide or molecule it is
    /// with the document's settings and the modifications found for the library, if it is one.
    /// </summary>
    private void ShowEntries(int selectedIndex)
    {
        var settings = Document.Settings;
        _shownSettings = settings;
        int start = PageStart;
        int end = Math.Min(start + PAGE_SIZE, _currentRange.Count);
        _updating = true;
        _listPeptide.Items.Clear();
        if (_selectedLibrary != null && _selectedSpec != null && end > start)
        {
            var pepMatcher = new ViewLibraryPepMatching(Document, _selectedLibrary, _selectedSpec, _matcher, _peptides);
            var diff = new SrmSettingsDiff(true, false, true, false, false, false);
            for (int i = start; i < end; i++)
            {
                var pepInfo = _peptides![_currentRange[i]];
                _listPeptide.Items.Add(pepMatcher.AssociateMatchingPeptide(pepInfo, pepInfo.Key.Adduct, diff));
            }
            _listPeptide.SelectedIndex = Math.Clamp(selectedIndex, 0, _listPeptide.Items.Count - 1);
        }
        _updating = false;
    }

    // An entry of the list: the icon of the peptide or molecule it matches, or room for one, and its text.
    // Views are reused as the list scrolls, so what differs between entries follows the view's entry.
    private Control CreateEntryView()
    {
        var icon = new Image { Width = 16, Height = 16 };
        var text = new PeptideTextBlock { VerticalAlignment = VerticalAlignment.Center };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        panel.Children.Add(icon);
        panel.Children.Add(text);
        panel.DataContextChanged += (_, _) =>
        {
            if (panel.DataContext is not ViewLibraryPepInfo pepInfo)
                return;
            icon.Source = pepInfo.PeptideNode == null ? null : NodeIcons.Get(pepInfo.PeptideNode.IsProteomic ? "Peptide" : "Molecule");
            text.TextRuns = GetTextRuns(pepInfo);
            // The masses of the modifications, which the list only marks
            ToolTip.SetTip(panel, pepInfo.AnnotatedDisplayText);
        };
        return panel;
    }

    /// <summary>
    /// As ViewLibraryDlg.GetTextSequences: a matched entry as the peptide it matches shows in the Targets tree, and
    /// any other with all of its modified amino acids alike.
    /// </summary>
    private IReadOnlyList<PeptideTextRun> GetTextRuns(ViewLibraryPepInfo pepInfo)
    {
        if (_showModMasses.IsVisible && Settings.Default.ShowModMassesInExplorer)
            return new[] { new PeptideTextRun(pepInfo.AnnotatedDisplayText, PeptideTextStyle.plain, System.Drawing.Color.Black) };
        if (pepInfo.PeptideNode != null)
        {
            var settings = _shownSettings ?? Document.Settings;
            if (_matcher.HasMatches)
                settings = settings.ChangePeptideModifications(_ => _matcher.MatcherPepMods);
            return PeptideFormatter.GetTextRuns(pepInfo.PeptideNode, settings, pepInfo.GetPlainDisplayString(),
                DisplayModificationOption.NOT_SHOWN).ToList();
        }
        return pepInfo.GetUnmatchedTextRuns().ToList();
    }

    /// <summary>
    /// As ViewLibraryDlg.UpdateUI: the best spectrum of the selected entry, its file and retention time,
    /// matched to the ions the user chose to see.
    /// </summary>
    private void UpdateGraph()
    {
        // The graph's right-click menu chooses the same ions
        foreach (var (button, isShown) in _ionButtons)
            button.IsChecked = isShown();
        // As ViewLibraryDlg.UpdateUI: a MIDAS library has no sequences to add
        bool isSequenceLibrary = _selectedLibrary != null && _selectedLibrary is not MidasLibrary;
        _addAll.IsEnabled = isSequenceLibrary;
        _add.IsEnabled = isSequenceLibrary && _listPeptide.SelectedItem != null;
        _associateProteins.IsVisible = _showModMasses.IsVisible = _peptides == null || _peptides.All(entry => entry.Key.IsProteomicKey);
        _labelFile.Text = string.Empty;
        _labelRT.Text = string.Empty;
        var spectrum = new LibraryMatchSpectrum(Document);
        if (_selectedLibrary == null || _listPeptide.SelectedItem is not ViewLibraryPepInfo pepInfo)
        {
            _comboRedundantSpectra.IsVisible = false;
            _spectrumProperties = null;
            UpdateProperties();
            _graph.ShowSpectrum(spectrum, _selectedLibrary == null ? "No library is loaded." : "No entry is selected.");
            return;
        }
        string message = "No spectrum was found for " + pepInfo.DisplayText + ".";
        try
        {
            var spectrumInfo = ChooseSpectrum(_selectedLibrary, pepInfo);
            if (_comboRedundantSpectra.IsVisible)
                _labelFile.Text = "File:";
            else if (!string.IsNullOrEmpty(spectrumInfo?.FileName))
                _labelFile.Text = string.Format(CultureInfo.CurrentCulture, "File: {0}", spectrumInfo.FileName);
            if (spectrumInfo != null)
                _labelRT.Text = GetSpectrumText(spectrumInfo);
            var documentSettings = Document.Settings;
            pepInfo.GetPeptideInfo(documentSettings, _matcher, out var settings, out var precursor, out var mods);
            // The count of an entry's spectra is known from the best one, and kept when another is chosen
            _spectrumProperties = spectrumInfo?.CreateProperties(pepInfo, precursor, _matcher, _spectrumProperties ?? new SpectrumProperties());
            spectrum.CalculateLibraryEntry(settings, precursor, mods, spectrumInfo,
                _selectedLibrary.Name + " - " + SpectrumTitle(pepInfo));
        }
        catch (Exception x)
        {
            message = x.Message;
        }
        UpdateProperties();
        _graph.ShowSpectrum(spectrum, message);
    }

    private void UpdateProperties()
    {
        _propertySheet.ShowProperties(_graph.ShowSpectrumProperties ? _spectrumProperties : null);
    }

    /// <summary>
    /// As ViewLibraryDlg.SetupRedundantSpectraCombo: the spectrum of an entry to show, which is the best one until the
    /// user chooses another from the list, shown when there are more.
    /// </summary>
    private SpectrumInfoLibrary? ChooseSpectrum(Library library, ViewLibraryPepInfo pepInfo)
    {
        var spectra = library.GetSpectra(pepInfo.Key, null, LibraryRedundancy.all)
            .Select(spectrum => (Spectrum: spectrum, Name: string.Format(CultureInfo.CurrentCulture, "{0} ({1:F2} min)", spectrum.FileName, spectrum.RetentionTime)))
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (spectra.Count <= 1)
        {
            _comboRedundantSpectra.IsVisible = false;
            _redundantSpectraEntry = null;
            // Some older libraries give only the best spectrum
            return spectra.Count == 1 ? spectra[0].Spectrum : library.GetSpectra(pepInfo.Key, null, LibraryRedundancy.best).FirstOrDefault();
        }
        _comboRedundantSpectra.IsVisible = true;
        var names = spectra.Select(item => item.Name).ToList();
        if (!Equals(_redundantSpectraEntry?.Key, pepInfo.Key) || !_redundantSpectraNames.SequenceEqual(names))
        {
            _redundantSpectraEntry = pepInfo;
            _redundantSpectraNames = names;
            bool updating = _updating;
            _updating = true;
            _comboRedundantSpectra.ItemsSource = names;
            _comboRedundantSpectra.SelectedIndex = Math.Max(0, spectra.FindIndex(item => item.Spectrum.IsBest));
            _updating = updating;
        }
        return spectra[Math.Max(0, _comboRedundantSpectra.SelectedIndex)].Spectrum;
    }

    // The retention time, collisional cross section and ion mobility of a spectrum, those it has
    private static string GetSpectrumText(SpectrumInfoLibrary spectrumInfo)
    {
        var chromatograms = spectrumInfo.ChromatogramData;
        var parts = new List<string>();
        if ((chromatograms?.RetentionTime ?? spectrumInfo.RetentionTime) is { } retentionTime)
            parts.Add("RT: " + retentionTime.ToString(Formats.RETENTION_TIME, CultureInfo.CurrentCulture));
        var ionMobility = spectrumInfo.IonMobilityInfo;
        if (ionMobility != null && !ionMobility.IsEmpty)
        {
            if ((chromatograms?.CCS ?? ionMobility.CollisionalCrossSectionSqA) is { } ccs)
                parts.Add("CCS: " + ccs.ToString("F2", CultureInfo.CurrentCulture));
            string mobilityText = string.Empty;
            if (ionMobility.HasIonMobilityValue)
                mobilityText = string.Format(CultureInfo.CurrentCulture, "IM: {0:F2} {1}", ionMobility.IonMobility.Mobility, ionMobility.IonMobility.UnitsString);
            if ((ionMobility.HighEnergyIonMobilityValueOffset ?? 0) != 0)
                mobilityText += string.Format(CultureInfo.CurrentCulture, "({0:F2})", ionMobility.HighEnergyIonMobilityValueOffset);
            if (mobilityText.Length > 0)
                parts.Add(mobilityText);
        }
        return string.Join("  ", parts);
    }

    // As ViewLibraryDlg.SetIonMobilityCCSValues, so the entries can be filtered by them
    private static ViewLibraryPepInfo WithIonMobility(Library library, ViewLibraryPepInfo entry)
    {
        var ionMobility = library.TryGetIonMobilityInfos(new[] { entry.Key }, out var ionMobilities)
            ? ionMobilities.GetIonMobilityDict().Values.SelectMany(values => values).FirstOrDefault()
            : null;
        if (ionMobility == null)
            return entry;
        if (ionMobility.HasCollisionalCrossSection)
            entry.CCS = ionMobility.CollisionalCrossSectionSqA;
        if (ionMobility.HasIonMobilityValue)
        {
            entry.IonMobility = ionMobility.IonMobility.Mobility;
            entry.IonMobilityUnits = ionMobility.IonMobility.UnitsString;
        }
        return entry;
    }

    // As ViewLibraryDlg's graph: the sequence and charge of a peptide, the name and adduct of a molecule
    private static string SpectrumTitle(ViewLibraryPepInfo pepInfo)
    {
        if (pepInfo.Target == null)
            return pepInfo.DisplayText;
        if (pepInfo.Key.IsProteomicKey)
            return pepInfo.UnmodifiedTargetText + ", Charge " + pepInfo.Charge.ToString(CultureInfo.CurrentCulture);
        return pepInfo.Target.DisplayName + pepInfo.Adduct;
    }

    private bool HasSmallMolecules => _peptides != null && !_peptides.All(entry => entry.Key.IsProteomicKey);

    private bool AssociateProteins => _associateProteins.IsVisible && _associateProteins.IsChecked == true;

    /// <summary>
    /// As ViewLibraryDlg.CheckLibraryInSettings: the document to add to, with the chosen library added to
    /// its settings when the user asks for that. Null when the user cancels.
    /// </summary>
    private void WithLibraryInSettings(Action<SrmDocument> addTo)
    {
        var document = Document;
        var docLibraries = document.Settings.PeptideSettings.Libraries;
        if (docLibraries.GetLibrary(_selectedSpec!.Name) != null)
        {
            addTo(document);
            return;
        }
        var message = TextUtil.LineSeparate(
            string.Format(CultureInfo.CurrentCulture, "The library {0} is not currently added to your document.", _selectedSpec.Name),
            "Would you like to add it?");
        var spec = _selectedSpec;
        var library = _selectedLibrary!;
        MultiButtonMsgDlg.ShowYesNoCancel(this, message, "Yes", "No").ContinueWith(task =>
        {
            if (task.Result == MessageResult.Cancel)
                return;
            if (task.Result == MessageResult.Yes)
            {
                document = document.ChangeSettings(document.Settings.ChangePeptideLibraries(pepLibraries =>
                    pepLibraries.ChangeLibraries(new List<LibrarySpec>(docLibraries.LibrarySpecs) { spec },
                        new List<Library>(docLibraries.Libraries) { library })));
            }
            addTo(document);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As ViewLibraryDlg.EnsureBackgroundProteome: with Associate proteins checked, the library's own protein
    /// groups when it has protein q-values, else the document's background proteome, which must exist and,
    /// for Add All, may be upgraded.
    /// </summary>
    private async Task<bool> EnsureBackgroundProteome(SrmDocument document, ViewLibraryPepMatching pepMatcher, bool ensureDigested,
        AuditLogEntryCreatorList entryCreators)
    {
        if (!AssociateProteins)
            return true;
        if (_selectedLibrary!.GlobalQValueLevels.Contains(GlobalQValueLevel.protein))
        {
            pepMatcher.UseLibraryProteinGroups = true;
            return true;
        }
        var backgroundProteome = document.Settings.PeptideSettings.BackgroundProteome;
        if (backgroundProteome.BackgroundProteomeSpec.IsNone)
        {
            _ = MessageDlg.Show(this, "A background proteome is required to associate proteins.");
            return false;
        }
        if (ensureDigested && !await BackgroundProteomeUpgrade.EnsureDigested(this, backgroundProteome, entryCreators))
            return false;
        pepMatcher.SetBackgroundProteome(backgroundProteome);
        return true;
    }

    /// <summary>
    /// As ViewLibraryDlg.EnsureDuplicateProteinFilter: when some matched peptides match several proteins or
    /// none, or fail the filter settings, asks how to add them. Calls <paramref name="next"/> unless the
    /// user cancels.
    /// </summary>
    private void WithDuplicateProteinFilter(ViewLibraryPepMatching pepMatcher, bool single, Action next)
    {
        if (!pepMatcher.HasFilterChoices)
        {
            next();
            return;
        }
        new FilterMatchedPeptidesDlg(pepMatcher.MultipleProteinsPerPeptideCount, pepMatcher.UnmatchedPeptidesCount,
                pepMatcher.FilteredPeptidesCount, single, pepMatcher.HasSmallMoleculeMatches)
            .ShowDialog<bool>(this).ContinueWith(task =>
            {
                if (task.Result)
                    next();
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static AuditLogEntry CreateAddPeptideEntry(SrmDocumentPair docPair, MessageType type, AuditLogEntryCreatorList entryCreators,
        params object[] args)
    {
        return AuditLogEntry.CreateSimpleEntry(type, docPair.NewDocumentType, args).Merge(docPair, entryCreators);
    }

    /// <summary>
    /// Add, as ViewLibraryDlg.AddPeptide: the selected entry matched to the document's settings, with any
    /// modifications found for the library, added at the selection, unless it does not match them, falls
    /// outside the instrument's m/z range or the DIA isolation scheme, or is already in the document.
    /// </summary>
    private void AddPeptide()
    {
        if (_selectedLibrary == null || _selectedSpec == null || _peptides == null ||
            _listPeptide.SelectedItem is not ViewLibraryPepInfo pepInfo)
        {
            return;
        }
        WithLibraryInSettings(startingDocument => _ = AddPeptide(startingDocument, pepInfo));
    }

    private async Task AddPeptide(SrmDocument startingDocument, ViewLibraryPepInfo pepInfo)
    {
        // Open m/z limitations without allowing doc node tree to change, since that can take
        // seconds to achieve in a large document.
        var broadRangeDocument = startingDocument.ChangeSettingsNoDiff(startingDocument.Settings
            .ChangeTransitionInstrument(i => i.ChangeMinMz(TransitionInstrument.MIN_MEASUREABLE_MZ).ChangeMaxMz(TransitionInstrument.MAX_MEASURABLE_MZ))
            .ChangeTransitionFullScan(fs => fs.ChangeAcquisitionMethod(FullScanAcquisitionMethod.None, null)));
        var matcher = _matcher;
        var pepMatcher = new ViewLibraryPepMatching(broadRangeDocument, _selectedLibrary, _selectedSpec, matcher, _peptides);
        var entryCreators = new AuditLogEntryCreatorList();
        entryCreators.Add(new ViewLibrarySettings(AssociateProteins, null).EntryCreator);
        entryCreators.Add(AuditLogEntry.SettingsLogFunction);
        if (!await EnsureBackgroundProteome(startingDocument, pepMatcher, false, entryCreators))
            return;

        var nodePepMatched = pepMatcher.MatchSinglePeptide(pepInfo);
        if (nodePepMatched == null || nodePepMatched.Children.Count == 0)
        {
            _ = MessageDlg.Show(this, "Modifications for this peptide do not match current document settings.");
            return;
        }
        double precursorMz = nodePepMatched.TransitionGroups.First().PrecursorMz;
        double minMz = startingDocument.Settings.TransitionSettings.Instrument.MinMz;
        double maxMz = startingDocument.Settings.TransitionSettings.Instrument.MaxMz;
        if (minMz > precursorMz || precursorMz > maxMz)
        {
            _ = MessageDlg.Show(this, string.Format(CultureInfo.CurrentCulture,
                "The precursor m/z {0:F04} is outside the instrument range {1} to {2}.", precursorMz, minMz, maxMz));
            return;
        }
        var isolationScheme = startingDocument.Settings.TransitionSettings.FullScan.IsolationScheme;
        if (isolationScheme != null && !isolationScheme.IsInRangeMz(precursorMz))
        {
            _ = MessageDlg.Show(this, string.Format(CultureInfo.CurrentCulture,
                "The precursor m/z {0:F04} is not measured by the current DIA isolation scheme.", precursorMz));
            return;
        }
        var keyMatched = nodePepMatched.SequenceKey;
        var chargeMatched = ((TransitionGroupDocNode)nodePepMatched.Children[0]).TransitionGroup.PrecursorAdduct;
        if (!AssociateProteins && Document.Peptides.Contains(nodePep => Equals(nodePep.SequenceKey, keyMatched) && nodePep.HasChildCharge(chargeMatched)))
        {
            _ = MessageDlg.Show(this, string.Format(CultureInfo.CurrentCulture,
                "The peptide {0} already exists with charge {1} in the current document.", nodePepMatched.Peptide, chargeMatched));
            return;
        }

        var libraryName = _selectedSpec!.Name;
        WithDuplicateProteinFilter(pepMatcher, true, () =>
        {
            var documentWindow = _mainWindow.DocumentWindow;
            var toPath = documentWindow.SelectedPath;
            var selectedPath = toPath;
            string message = string.Format(CultureInfo.CurrentCulture, "Add library peptide {0}", nodePepMatched.Peptide.Target);
            documentWindow.ModifyDocument(message, doc =>
            {
                var newDoc = doc;
                if (!ReferenceEquals(doc.Settings.PeptideSettings.Libraries, startingDocument.Settings.PeptideSettings.Libraries))
                {
                    newDoc = newDoc.ChangeSettings(newDoc.Settings.ChangePeptideLibraries(_ =>
                        startingDocument.Settings.PeptideSettings.Libraries));
                }
                if (matcher.HasMatches)
                {
                    var matchingDocument = newDoc;
                    newDoc = newDoc.ChangeSettings(newDoc.Settings.ChangePeptideModifications(_ =>
                        matcher.SafeMergeImplicitMods(matchingDocument)));
                }
                newDoc = pepMatcher.AddPeptides(newDoc, null, toPath, out selectedPath);
                if (newDoc.MoleculeTransitionGroupCount == doc.MoleculeTransitionGroupCount)
                    return doc;
                if (!matcher.HasMatches)
                    return newDoc;
                var modsNew = matcher.GetDocModifications(newDoc);
                return newDoc.ChangeSettings(newDoc.Settings.ChangePeptideModifications(_ => modsNew));
            }, docPair => CreateAddPeptideEntry(docPair, MessageType.added_peptide_from_library, entryCreators,
                nodePepMatched.AuditLogText, libraryName));
            documentWindow.SelectedPath = selectedPath;
            Document.Settings.UpdateDefaultModifications(true, true);
        });
    }

    /// <summary>
    /// Add All, as ViewLibraryDlg.AddAllPeptides: matches every entry of the library to the document's
    /// settings apart from the window, then says how many proteins, peptides, precursors and transitions it
    /// will add and how many entries it ignores, and adds them at the selection when the user agrees.
    /// </summary>
    private void AddAllPeptides()
    {
        if (_selectedLibrary == null || _selectedSpec == null || _peptides == null)
            return;
        WithLibraryInSettings(startingDocument => _ = AddAllPeptides(startingDocument));
    }

    private async Task AddAllPeptides(SrmDocument startingDocument)
    {
        if (!_qValueFilter.TryGetFilter(this, out var qValueFilter))
            return;
        var matcher = _matcher;
        var startingDocumentImplicitMods = startingDocument;
        if (matcher.HasMatches)
        {
            startingDocumentImplicitMods = startingDocumentImplicitMods.ChangeSettings(
                startingDocument.Settings.ChangePeptideModifications(_ => matcher.SafeMergeImplicitMods(startingDocument)));
        }
        var pepMatcher = new ViewLibraryPepMatching(startingDocumentImplicitMods, _selectedLibrary, _selectedSpec, matcher, _peptides)
        {
            QValueFilter = qValueFilter
        };
        var entryCreators = new AuditLogEntryCreatorList();
        entryCreators.Add(new ViewLibrarySettings(AssociateProteins, qValueFilter).EntryCreator);
        entryCreators.Add(AuditLogEntry.SettingsLogFunction);
        if (!await EnsureBackgroundProteome(startingDocument, pepMatcher, true, entryCreators))
            return;
        var documentWindow = _mainWindow.DocumentWindow;
        pepMatcher.AddAllPeptidesSelectedPath = documentWindow.SelectedPath;
        int peptidesCount = _peptides!.Count;
        bool hasSmallMolecules = HasSmallMolecules;
        bool associateProteins = AssociateProteins;
        var libraryName = _selectedSpec!.Name;

        if (!await PerformAddWork(hasSmallMolecules ? "Matching Molecules" : "Matching Peptides",
                hasSmallMolecules
                    ? "Matching molecules to the current document settings"
                    : "Matching peptides to the current document settings",
                pepMatcher.MatchAllPeptides))
        {
            return;
        }
        if (pepMatcher.MatchedPeptideCount == 0)
        {
            _ = MessageDlg.Show(this, "No peptides match the current document settings.");
            return;
        }
        WithDuplicateProteinFilter(pepMatcher, false, async () =>
        {
            if (!await PerformAddWork(hasSmallMolecules ? "Adding Molecules" : "Adding Peptides", string.Empty, pepMatcher.AddAllMatchedPeptides))
                return;
            var newDocument = pepMatcher.DocAllPeptides;
            if (newDocument == null)
                return;
            ConfirmAddAll(startingDocument, newDocument, pepMatcher, peptidesCount, hasSmallMolecules,
                associateProteins, libraryName, entryCreators);
        });
    }

    /// <summary>Does work of Add All apart from the window. False when the user cancels it, or it fails, which is said.</summary>
    private async Task<bool> PerformAddWork(string title, string message, Action<ILongWaitBroker> performWork)
    {
        _addAll.IsEnabled = _add.IsEnabled = false;
        try
        {
            return await LongWaitDlg.PerformWork(this, title, message, performWork);
        }
        catch (Exception x)
        {
            _ = MessageDlg.Show(this, x.GetBaseException().Message);
            return false;
        }
        finally
        {
            UpdateGraph();
        }
    }

    private void ConfirmAddAll(SrmDocument startingDocument, SrmDocument newDocument, ViewLibraryPepMatching pepMatcher,
        int peptidesCount, bool hasSmallMolecules, bool associateProteins, string libraryName, AuditLogEntryCreatorList entryCreators)
    {
        var numMatchedPeptides = pepMatcher.MatchedPeptideCount;
        var peptideCountDiff = newDocument.MoleculeCount - startingDocument.MoleculeCount;
        var groupCountDiff = newDocument.MoleculeTransitionGroupCount - startingDocument.MoleculeTransitionGroupCount;
        if (peptideCountDiff + groupCountDiff == 0)
        {
            _ = MessageDlg.Show(this, "All library peptides already exist in the current document.");
            return;
        }
        var pepGroupCountDiff = newDocument.MoleculeGroupCount - startingDocument.MoleculeGroupCount;
        string proteins = associateProteins
            ? string.Format(CultureInfo.CurrentCulture, "{0} proteins,", pepGroupCountDiff)
            : string.Empty;
        var format = hasSmallMolecules
            ? "This operation will add {0} {1} molecules, {2} precursors and {3} transitions to the document."
            : "This operation will add {0} {1} peptides, {2} precursors and {3} transitions to the document.";
        string msg = string.Format(CultureInfo.CurrentCulture, format, proteins, peptideCountDiff, groupCountDiff,
            newDocument.MoleculeTransitionCount - startingDocument.MoleculeTransitionCount);
        var numSkipped = pepMatcher.SkippedPeptideCount;
        var hasSkipped = numSkipped > 0;
        var numUnmatchedPeptides = peptidesCount - numMatchedPeptides - pepMatcher.QValueFilteredCount;
        var hasUnmatched = numUnmatchedPeptides > 0;
        if (hasSkipped || hasUnmatched)
        {
            string duplicatePeptides = hasSkipped ? string.Format(CultureInfo.CurrentCulture, "{0} existing", numSkipped) : string.Empty;
            string unmatchedPeptides = hasUnmatched ? string.Format(CultureInfo.CurrentCulture, "{0} unmatched", numUnmatchedPeptides) : string.Empty;
            string entrySuffix = numSkipped + numUnmatchedPeptides > 1 ? "entries" : "entry";
            msg = TextUtil.LineSeparate(msg, string.Empty, string.Empty,
                string.Format(CultureInfo.CurrentCulture, hasSkipped && hasUnmatched
                        ? "{0} and {1} library {2} will be ignored."
                        : "{0}{1} library {2} will be ignored.",
                    duplicatePeptides, unmatchedPeptides, entrySuffix));
        }
        if (pepMatcher.QValueFilteredCount > 0)
        {
            msg = TextUtil.LineSeparate(msg, string.Empty, string.Format(CultureInfo.CurrentCulture,
                "{0} library entries fail the global cutoff and will not be added.", pepMatcher.QValueFilteredCount));
        }
        MultiButtonMsgDlg.ShowOkCancel(this, msg, "Add All").ContinueWith(task =>
        {
            if (!task.Result)
                return;
            var matcher = pepMatcher;
            var modMatcher = _matcher;
            PeptideModifications? modsNew = null;
            if (modMatcher.HasMatches)
            {
                modsNew = modMatcher.GetDocModifications(newDocument);
                var mods = modsNew;
                newDocument = newDocument.ChangeSettings(newDocument.Settings.ChangePeptideModifications(_ => mods));
            }
            var current = Document;
            if (!ReferenceEquals(current, startingDocument) &&
                !Equals(current.Settings.PeptideSettings.Modifications, startingDocument.Settings.PeptideSettings.Modifications))
            {
                _ = MessageDlg.Show(this, TextUtil.LineSeparate("The document changed during processing.", "Please retry this operation."));
                return;
            }
            var documentWindow = _mainWindow.DocumentWindow;
            var toPath = documentWindow.SelectedPath;
            var selectedPath = pepMatcher.AddAllPeptidesSelectedPath;
            documentWindow.ModifyDocument(string.Format(CultureInfo.CurrentCulture, "Add all peptides from {0} library", libraryName), doc =>
            {
                if (ReferenceEquals(doc, startingDocument))
                    return newDocument;
                var newDoc = doc;
                if (!ReferenceEquals(doc.Settings.PeptideSettings.Libraries, startingDocument.Settings.PeptideSettings.Libraries))
                {
                    newDoc = newDoc.ChangeSettings(newDoc.Settings.ChangePeptideLibraries(_ =>
                        startingDocument.Settings.PeptideSettings.Libraries));
                }
                newDoc = matcher.AddPeptides(newDoc, null, toPath, out selectedPath);
                if (newDoc.MoleculeTransitionGroupCount == doc.MoleculeTransitionGroupCount)
                    return doc;
                if (modsNew == null)
                    return newDoc;
                return newDoc.ChangeSettings(newDoc.Settings.ChangePeptideModifications(_ => modsNew));
            }, docPair => CreateAddPeptideEntry(docPair, MessageType.added_all_peptides_from_library, entryCreators,
                matcher.MatchedPeptideCount, libraryName));
            documentWindow.SelectedPath = selectedPath;
            Document.Settings.UpdateDefaultModifications(true, true);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}

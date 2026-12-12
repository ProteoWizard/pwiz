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
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Hibernate;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Graphs;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// View > Libraries > Library Explorer, as Skyline's ViewLibraryDlg (Spectral Library Explorer): a window
/// beside the main window that chooses one of the user's spectral libraries, lists its peptides or molecules
/// a page of 100 at a time, filtered by the start of their text in the chosen field (or anywhere in it after
/// a "*"), and graphs the best spectrum of the selected entry with its peaks matched to the fragment ions of
/// the current settings and the modifications found for the library. Not here: Add and Add All to the
/// document with protein association and the global q-value cutoff, the dialog that adds modifications the
/// document lacks, the redundant spectra chooser, library details, the chromatograms, ion mobility values,
/// the modification-mass display, the entry tips and the sequence ruler. The list is not matched to the
/// document's peptides.
/// </summary>
internal sealed class ViewLibraryDlg : Window
{
    private const int PAGE_SIZE = 100;
    private const string NUM_FORMAT = "#,0";

    private readonly MainWindow _mainWindow;
    private readonly ComboBox _comboLibrary = new() { MinWidth = 300 };
    private readonly TextBox _textFilter = new() { MinWidth = 140 };
    private readonly ComboBox _comboFilterCategory = new() { MinWidth = 110 };
    private readonly TextBlock _peptideLabel = new() { Text = "Peptide:", Margin = new Thickness(0, 6, 0, 2) };
    private readonly ListBox _listPeptide = new();
    private readonly TextBlock _peptideCount = new();
    private readonly TextBlock _pageCount = new();
    private readonly Button _previous = new() { Content = "<< Previous" };
    private readonly Button _next = new() { Content = "Next >>" };
    private readonly TextBlock _labelFile = new();
    private readonly TextBlock _labelRT = new();
    private readonly LibraryMatchView _graph = new();

    private Library? _selectedLibrary;
    // A library the window loaded itself, rather than took from the document, whose file it closes
    private bool _ownsLibrary;
    private ViewLibraryPepInfoList? _peptides;
    private IList<int> _currentRange = Array.Empty<int>();
    private LibKeyModificationMatcher _matcher = new();
    private int _page;
    private bool _updating;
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
        _previous.Click += (_, _) => PreviousPage();
        _next.Click += (_, _) => NextPage();
        _graph.DialogOwner = this;
        _graph.OptionsChanged += UpdateGraph;

        var libraryRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8) };
        libraryRow.Children.Add(new TextBlock { Text = "Library:", VerticalAlignment = VerticalAlignment.Center });
        libraryRow.Children.Add(_comboLibrary);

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
        spectrumInfo.Children.Add(_labelRT);
        var graphPanel = new DockPanel { Margin = new Thickness(4, 0, 8, 0) };
        DockPanel.SetDock(spectrumInfo, PanelDock.Top);
        graphPanel.Children.Add(spectrumInfo);
        graphPanel.Children.Add(_graph);

        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 80 };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(close);

        var panel = new DockPanel();
        DockPanel.SetDock(libraryRow, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        DockPanel.SetDock(listPanel, PanelDock.Left);
        panel.Children.Add(libraryRow);
        panel.Children.Add(buttons);
        panel.Children.Add(listPanel);
        panel.Children.Add(graphPanel);
        Content = panel;

        Closed += (_, _) => CloseLibrary();

        // As ViewLibraryDlg: the named library, else the first in the list
        int index = libraryName != null ? _comboLibrary.Items.IndexOf(libraryName) : -1;
        if (index < 0 && _comboLibrary.Items.Count > 0)
            index = 0;
        if (index >= 0)
        {
            _updating = true;
            _comboLibrary.SelectedIndex = index;
            _updating = false;
            ChangeSelectedLibrary();
        }
        else
        {
            UpdateLibraryContents();
        }
    }

    /// <summary>
    /// As SkylineWindow.ViewSpectralLibraries: brings the open window forward, else opens one on the
    /// document's first library. With no library to show, says so.
    /// </summary>
    public static void ShowFor(MainWindow mainWindow)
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
        new ViewLibraryDlg(mainWindow, FirstDocumentLibraryName(mainWindow.Document)).Show(mainWindow);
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
        if (_ownsLibrary)
            _selectedLibrary?.ReadStream?.CloseStream();
        _selectedLibrary = null;
        _ownsLibrary = false;
    }

    /// <summary>
    /// As ViewLibraryDlg.UpdateViewLibraryDlg: the entries of the library, its modifications matched to
    /// the document's, and the first page of them, unfiltered.
    /// </summary>
    private void UpdateLibraryContents()
    {
        _matcher = new LibKeyModificationMatcher();
        var document = _mainWindow.Document;
        IEnumerable<ViewLibraryPepInfo> pepInfos = Array.Empty<ViewLibraryPepInfo>();
        if (_selectedLibrary != null)
        {
            var library = _selectedLibrary;
            if (document != null)
            {
                _matcher.CreateMatches(document.Settings, library.Keys, Settings.Default.StaticModList,
                    Settings.Default.HeavyModList, library.Name);
            }
            pepInfos = library.Keys.Select(key => new ViewLibraryPepInfo(key, library.TryGetLibInfo(key, out var libInfo) ? libInfo : null));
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
        int start = _page > 0 ? (_page - 1) * PAGE_SIZE : 0;
        int end = Math.Min(start + PAGE_SIZE, _currentRange.Count);
        _updating = true;
        _listPeptide.Items.Clear();
        for (int i = start; i < end; i++)
            _listPeptide.Items.Add(_peptides![_currentRange[i]]);
        if (_listPeptide.Items.Count > 0)
            _listPeptide.SelectedIndex = 0;
        _updating = false;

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

    /// <summary>
    /// As ViewLibraryDlg.UpdateUI: the best spectrum of the selected entry, its file and retention time,
    /// matched to the ions the user chose to see.
    /// </summary>
    private void UpdateGraph()
    {
        _labelFile.Text = string.Empty;
        _labelRT.Text = string.Empty;
        var spectrum = new LibraryMatchSpectrum(Document);
        if (_selectedLibrary == null || _listPeptide.SelectedItem is not ViewLibraryPepInfo pepInfo)
        {
            _graph.ShowSpectrum(spectrum, _selectedLibrary == null ? "No library is loaded." : "No entry is selected.");
            return;
        }
        string message = "No spectrum was found for " + pepInfo.DisplayText + ".";
        try
        {
            var spectrumInfo = _selectedLibrary.GetSpectra(pepInfo.Key, null, LibraryRedundancy.best).FirstOrDefault();
            if (spectrumInfo != null)
            {
                if (!string.IsNullOrEmpty(spectrumInfo.FileName))
                    _labelFile.Text = string.Format(CultureInfo.CurrentCulture, "File: {0}", spectrumInfo.FileName);
                if (spectrumInfo.RetentionTime.HasValue)
                    _labelRT.Text = "RT: " + spectrumInfo.RetentionTime.Value.ToString(Formats.RETENTION_TIME, CultureInfo.CurrentCulture);
            }
            var documentSettings = Document.Settings;
            pepInfo.GetPeptideInfo(documentSettings, _matcher, out var settings, out var precursor, out var mods);
            spectrum.CalculateLibraryEntry(settings, precursor, mods, spectrumInfo,
                _selectedLibrary.Name + " - " + SpectrumTitle(pepInfo));
        }
        catch (Exception x)
        {
            message = x.Message;
        }
        _graph.ShowSpectrum(spectrum, message);
    }

    // As ViewLibraryDlg's graph: the sequence and charge of a peptide, the name and adduct of a molecule
    private static string SpectrumTitle(ViewLibraryPepInfo pepInfo)
    {
        if (pepInfo.Target == null)
            return pepInfo.DisplayText;
        if (pepInfo.Key.IsProteomicKey)
            return pepInfo.Target.DisplayName + ", Charge " + pepInfo.Charge.ToString(CultureInfo.CurrentCulture);
        return pepInfo.Target.DisplayName + pepInfo.Adduct;
    }
}

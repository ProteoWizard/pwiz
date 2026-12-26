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
using pwiz.SkylineAvalonia.Graphs;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// View > Libraries > Library Explorer, as Skyline's ViewLibraryDlg (Spectral Library Explorer): a window
/// beside the main window that chooses one of the user's spectral libraries, lists its peptides or molecules
/// a page of 100 at a time, filtered by the start of their text in the chosen field (or anywhere in it after
/// a "*"), and graphs the best spectrum of the selected entry with its peaks matched to the fragment ions of
/// the current settings and the modifications found for the library. Add adds the selected entry to the
/// document and Add All every entry of the library that matches the document's settings, after saying how
/// much it will add, optionally associating them with the proteins of the background proteome. Not here:
/// the dialog that offers to add the library's modifications the document lacks (the entries are matched
/// with the modifications the document has, as when that dialog is declined), the global q-value cutoff of Add All, upgrading an older background
/// proteome, the redundant spectra chooser, library details, the chromatograms, ion mobility values, the
/// modification-mass display, the entry tips and the sequence ruler. The list is not matched to the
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

    private readonly Button _add = new() { Content = "Add", MinWidth = 80 };
    private readonly Button _addAll = new() { Content = "Add All...", MinWidth = 80 };
    private readonly CheckBox _associateProteins = new() { Content = "Associate proteins" };

    private Library? _selectedLibrary;
    private LibrarySpec? _selectedSpec;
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
        _add.Click += (_, _) => AddPeptide();
        _addAll.Click += (_, _) => AddAllPeptides();
        var buttons = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(close, PanelDock.Right);
        var addButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        addButtons.Children.Add(_add);
        addButtons.Children.Add(_addAll);
        addButtons.Children.Add(_associateProteins);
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
                // As ViewLibraryDlg.MatchModifications when the user declines to add the library's
                // modifications to the document: entries are matched with the document's own
                if (!string.IsNullOrEmpty(_matcher.FoundMatches) || _matcher.UnmatchedSequences.Any())
                    _matcher.ClearMatches();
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
        // As ViewLibraryDlg.UpdateUI: a MIDAS library has no sequences to add
        bool isSequenceLibrary = _selectedLibrary != null && _selectedLibrary is not MidasLibrary;
        _addAll.IsEnabled = isSequenceLibrary;
        _add.IsEnabled = isSequenceLibrary && _listPeptide.SelectedItem != null;
        _associateProteins.IsVisible = _peptides == null || _peptides.All(entry => entry.Key.IsProteomicKey);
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
    /// for Add All, be digested.
    /// </summary>
    private bool EnsureBackgroundProteome(SrmDocument document, ViewLibraryPepMatching pepMatcher, bool ensureDigested)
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
        if (ensureDigested)
        {
            bool digested;
            try
            {
                using var proteomeDb = backgroundProteome.OpenProteomeDb();
                digested = proteomeDb.IsDigested();
            }
            catch (Exception e)
            {
                _ = MessageDlg.Show(this, TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                    "An error occurred while trying to process the file {0}.", backgroundProteome.DatabasePath), e.Message));
                return false;
            }
            if (!digested)
            {
                _ = MessageDlg.Show(this, string.Format(CultureInfo.CurrentCulture,
                    "The background proteome {0} is in an older format. Upgrade it in Skyline to associate proteins.",
                    backgroundProteome.Name));
                return false;
            }
        }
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

    private static AuditLogEntry CreateAddPeptideEntry(SrmDocumentPair docPair, MessageType type, params object[] args)
    {
        var entryCreators = new AuditLogEntryCreatorList();
        entryCreators.Add(AuditLogEntry.SettingsLogFunction);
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
        WithLibraryInSettings(startingDocument => AddPeptide(startingDocument, pepInfo));
    }

    private void AddPeptide(SrmDocument startingDocument, ViewLibraryPepInfo pepInfo)
    {
        // Open m/z limitations without allowing doc node tree to change, since that can take
        // seconds to achieve in a large document.
        var broadRangeDocument = startingDocument.ChangeSettingsNoDiff(startingDocument.Settings
            .ChangeTransitionInstrument(i => i.ChangeMinMz(TransitionInstrument.MIN_MEASUREABLE_MZ).ChangeMaxMz(TransitionInstrument.MAX_MEASURABLE_MZ))
            .ChangeTransitionFullScan(fs => fs.ChangeAcquisitionMethod(FullScanAcquisitionMethod.None, null)));
        var matcher = _matcher;
        var pepMatcher = new ViewLibraryPepMatching(broadRangeDocument, _selectedLibrary, _selectedSpec, matcher, _peptides);
        if (!EnsureBackgroundProteome(startingDocument, pepMatcher, false))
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
            }, docPair => CreateAddPeptideEntry(docPair, MessageType.added_peptide_from_library,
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
        WithLibraryInSettings(AddAllPeptides);
    }

    private void AddAllPeptides(SrmDocument startingDocument)
    {
        var matcher = _matcher;
        var startingDocumentImplicitMods = startingDocument;
        if (matcher.HasMatches)
        {
            startingDocumentImplicitMods = startingDocumentImplicitMods.ChangeSettings(
                startingDocument.Settings.ChangePeptideModifications(_ => matcher.SafeMergeImplicitMods(startingDocument)));
        }
        var pepMatcher = new ViewLibraryPepMatching(startingDocumentImplicitMods, _selectedLibrary, _selectedSpec, matcher, _peptides);
        if (!EnsureBackgroundProteome(startingDocument, pepMatcher, true))
            return;
        var documentWindow = _mainWindow.DocumentWindow;
        pepMatcher.AddAllPeptidesSelectedPath = documentWindow.SelectedPath;
        int peptidesCount = _peptides!.Count;
        bool hasSmallMolecules = HasSmallMolecules;
        bool associateProteins = AssociateProteins;
        var libraryName = _selectedSpec!.Name;

        _addAll.IsEnabled = _add.IsEnabled = false;
        _peptideCount.Text = hasSmallMolecules
            ? "Matching molecules to the current document settings"
            : "Matching peptides to the current document settings";
        Task.Run(() => pepMatcher.MatchAllPeptides(new SilentLongWaitBroker(CancellationToken.None))).ContinueWith(matchTask =>
        {
            UpdatePage();
            if (matchTask.Exception != null)
            {
                _ = MessageDlg.Show(this, matchTask.Exception.GetBaseException().Message);
                return;
            }
            if (pepMatcher.MatchedPeptideCount == 0)
            {
                _ = MessageDlg.Show(this, "No peptides match the current document settings.");
                return;
            }
            WithDuplicateProteinFilter(pepMatcher, false, () =>
            {
                _addAll.IsEnabled = _add.IsEnabled = false;
                Task.Run(() => pepMatcher.AddAllMatchedPeptides(new SilentLongWaitBroker(CancellationToken.None))).ContinueWith(addTask =>
                {
                    UpdateGraph();
                    if (addTask.Exception != null)
                    {
                        _ = MessageDlg.Show(this, addTask.Exception.GetBaseException().Message);
                        return;
                    }
                    var newDocument = pepMatcher.DocAllPeptides;
                    if (newDocument == null)
                        return;
                    ConfirmAddAll(startingDocument, newDocument, pepMatcher, peptidesCount, hasSmallMolecules,
                        associateProteins, libraryName);
                }, TaskScheduler.FromCurrentSynchronizationContext());
            });
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ConfirmAddAll(SrmDocument startingDocument, SrmDocument newDocument, ViewLibraryPepMatching pepMatcher,
        int peptidesCount, bool hasSmallMolecules, bool associateProteins, string libraryName)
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
            }, docPair => CreateAddPeptideEntry(docPair, MessageType.added_all_peptides_from_library,
                matcher.MatchedPeptideCount, libraryName));
            documentWindow.SelectedPath = selectedPath;
            Document.Settings.UpdateDefaultModifications(true, true);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}

/*
 * Original author: Matt Chambers <matt.chambers .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2009 Vanderbilt University - Nashville, TN 37232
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
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using pwiz.CommonMsData;
using Pwiz.Gui.DataSources;
using Pwiz.Gui.Dialogs;
using Pwiz.SeeMS.Controls;

namespace Pwiz.SeeMS.Views;

/// <summary>Where a spectrum or chromatogram chosen from a list goes.</summary>
internal enum ShowMode
{
    /// <summary>In place of the current graph's item of the same kind (a double-click).</summary>
    InCurrentGraph,
    /// <summary>In place of everything in the current graph.</summary>
    AsCurrentGraph,
    NewGraph,
    /// <summary>Drawn over the current graph's item of the same kind.</summary>
    Overlay,
    /// <summary>In a pane of its own added to the current graph.</summary>
    NewPane,
}

/// <summary>
/// SeeMS's window: graphs and heatmaps in tabs above, the spectrum and chromatogram lists of each
/// open run in tabs below, and the processing and annotation of the current spectrum at the right.
/// </summary>
internal sealed class MainWindow : Window
{
    private const string AppTitle = "SeeMS";

    private readonly AppSettings _settings;
    private readonly CommandLine _commandLine;
    private readonly ProcessingManager _processing = new();
    private readonly List<OpenSource> _sources = new();
    private readonly TabControl _documents = new();
    private readonly TabControl _lists = new();
    private readonly ProcessingPanel _processingPanel;
    private readonly AnnotationPanel _annotationPanel = new();
    private readonly Border _sidePanel;
    private readonly GridSplitter _sideSplitter;
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 2) };
    private readonly ProgressBar _progress = new() { Width = 200, Minimum = 0, Maximum = 100, IsVisible = false, Margin = new Thickness(6, 2) };
    private readonly MenuItem _recentMenu = new() { Header = "_Recent Files" };
    private readonly Grid _mainGrid;
    private int _loadingCount;

    /// <summary>A run that is open, with its list views and the reading of its rows.</summary>
    private sealed class OpenSource
    {
        public required ManagedDataSource Source { get; init; }
        public required DataListView<SpectrumRow> Spectra { get; init; }
        public required DataListView<ChromatogramRow> Chromatograms { get; init; }
        public required TabItem SpectraTab { get; init; }
        public required TabItem ChromatogramsTab { get; init; }
        public CancellationTokenSource Loading { get; } = new();
        public bool ShownInitialGraph { get; set; }
    }

    public MainWindow(AppSettings settings, CommandLine commandLine)
    {
        _settings = settings;
        _commandLine = commandLine;
        Title = AppTitle;
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://seems/Resources/SpectrumIcon.ico")));
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;
        if (settings.WindowX is { } x && settings.WindowY is { } y)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint((int)x, (int)y);
        }
        if (settings.WindowMaximized)
            WindowState = WindowState.Maximized;

        _processingPanel = new ProcessingPanel(_processing);
        _processing.Changed += (_, _) => ForEachGraph(g => g.ReloadAll());
        _annotationPanel.AnnotationsChanged += (_, row) => ReloadPanesShowing(row);

        var sideTabs = new TabControl();
        sideTabs.Items.Add(new TabItem { Header = "Processing", Content = _processingPanel });
        sideTabs.Items.Add(new TabItem { Header = "Annotation", Content = _annotationPanel });
        _sidePanel = new Border { Child = sideTabs, BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1, 0, 0, 0) };
        _sideSplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };

        _documents.SelectionChanged += (_, _) => CurrentGraphChanged();

        var center = new Grid { RowDefinitions = new RowDefinitions("3*,4,2*") };
        Grid.SetRow(_documents, 0);
        var listSplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows };
        Grid.SetRow(listSplitter, 1);
        Grid.SetRow(_lists, 2);
        center.Children.Add(_documents);
        center.Children.Add(listSplitter);
        center.Children.Add(_lists);

        _mainGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,330") };
        Grid.SetColumn(center, 0);
        Grid.SetColumn(_sideSplitter, 1);
        Grid.SetColumn(_sidePanel, 2);
        _mainGrid.Children.Add(center);
        _mainGrid.Children.Add(_sideSplitter);
        _mainGrid.Children.Add(_sidePanel);

        var statusBar = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(240, 240, 240)) };
        DockPanel.SetDock(_progress, Dock.Right);
        statusBar.Children.Add(_progress);
        statusBar.Children.Add(_status);

        var root = new DockPanel();
        var menu = CreateMenu();
        DockPanel.SetDock(menu, Dock.Top);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(menu);
        root.Children.Add(statusBar);
        root.Children.Add(_mainGrid);
        Content = root;

        Opened += async (_, _) => await OpenStartupFilesAsync();
        Closing += (_, _) => SaveWindowPlacement();
        Closed += (_, _) =>
        {
            foreach (var open in _sources.ToList())
                CloseSource(open);
        };
    }

    #region Menus

    private static MenuItem Item(string header, Func<Task> action, KeyGesture? gesture = null)
    {
        var item = GraphControl.MenuItem(header, action);
        item.InputGesture = gesture;
        return item;
    }

    private static MenuItem Item(string header, Action action, KeyGesture? gesture = null) =>
        Item(header, () => { action(); return Task.CompletedTask; }, gesture);

    private MenuItem Check(string header, Func<bool> get, Action<bool> set)
    {
        var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = get() };
        item.Click += (_, _) =>
        {
            set(!get());
            item.IsChecked = get();
            _settings.Save();
        };
        return item;
    }

    private Menu CreateMenu()
    {
        var open = Item("_Open...", OpenWithDialogAsync, new KeyGesture(Key.O, KeyModifiers.Control));
        var file = new MenuItem { Header = "_File" };
        file.Items.Add(open);
        file.Items.Add(_recentMenu);
        file.Items.Add(new Separator());
        file.Items.Add(Item("_Close Current Run", CloseCurrentSource));
        file.Items.Add(Item("Close _All Runs", () => { foreach (var s in _sources.ToList()) CloseSource(s); }));
        file.Items.Add(new Separator());
        file.Items.Add(Item("E_xit", Close));
        RebuildRecentMenu();

        var view = new MenuItem { Header = "_View" };
        view.Items.Add(Check("Time in _Minutes", () => _settings.TimeInMinutes, v =>
        {
            _settings.TimeInMinutes = v;
            ForEachGraph(g => g.ReloadAll());
            RefreshLists();
        }));
        var decimals = new MenuItem { Header = "_Decimal Places" };
        for (int places = 0; places <= 5; ++places)
        {
            int p = places;
            var item = new MenuItem { Header = p.ToString(CultureInfo.CurrentCulture), ToggleType = MenuItemToggleType.Radio, GroupName = "DecimalPlaces", IsChecked = _settings.DecimalPlaces == p };
            item.Click += (_, _) =>
            {
                _settings.DecimalPlaces = p;
                _settings.Save();
                ForEachGraph(g => g.InvalidateVisual());
                RefreshLists();
            };
            decimals.Items.Add(item);
        }
        view.Items.Add(decimals);
        view.Items.Add(new Separator());
        view.Items.Add(Check("Spectrum m/z Labels", () => _settings.ShowScanMzLabels, v => { _settings.ShowScanMzLabels = v; ForEachGraph(g => g.InvalidateVisual()); }));
        view.Items.Add(Check("Spectrum Intensity Labels", () => _settings.ShowScanIntensityLabels, v => { _settings.ShowScanIntensityLabels = v; ForEachGraph(g => g.InvalidateVisual()); }));
        view.Items.Add(Check("Chromatogram Time Labels", () => _settings.ShowChromatogramTimeLabels, v => { _settings.ShowChromatogramTimeLabels = v; ForEachGraph(g => g.InvalidateVisual()); }));
        view.Items.Add(Check("Chromatogram Intensity Labels", () => _settings.ShowChromatogramIntensityLabels, v => { _settings.ShowChromatogramIntensityLabels = v; ForEachGraph(g => g.InvalidateVisual()); }));
        view.Items.Add(Check("Ignore Zero Intensity Points", () => _settings.IgnoreZeroIntensityPoints, v => { _settings.IgnoreZeroIntensityPoints = v; ForEachGraph(g => g.ReloadAll()); }));
        view.Items.Add(new Separator());
        view.Items.Add(Check("_Processing and Annotation", () => _sidePanel.IsVisible, v =>
        {
            _sidePanel.IsVisible = _sideSplitter.IsVisible = v;
            _mainGrid.ColumnDefinitions[2].Width = v ? new GridLength(330) : new GridLength(0);
            _mainGrid.ColumnDefinitions[1].Width = v ? new GridLength(4) : new GridLength(0);
        }));

        // Reader options take effect for the runs opened afterwards: they change what the reader makes of the file.
        var reading = new MenuItem { Header = "_Reading" };
        reading.Items.Add(new MenuItem { Header = "Applies to runs opened afterwards", IsEnabled = false });
        reading.Items.Add(Check("SIM as Spectra", () => _settings.SimAsSpectra, v => _settings.SimAsSpectra = v));
        reading.Items.Add(Check("SRM as Spectra", () => _settings.SrmAsSpectra, v => _settings.SrmAsSpectra = v));
        reading.Items.Add(Check("Combine Ion Mobility Spectra", () => _settings.CombineIonMobilitySpectra, v => _settings.CombineIonMobilitySpectra = v));
        reading.Items.Add(Check("Accept Zero-Length Spectra", () => _settings.AcceptZeroLengthSpectra, v => _settings.AcceptZeroLengthSpectra = v));

        var window = new MenuItem { Header = "_Window" };
        window.Items.Add(Item("Close Current Graph", () => { if (_documents.SelectedItem is TabItem tab) CloseDocument(tab); }, new KeyGesture(Key.W, KeyModifiers.Control)));
        window.Items.Add(Item("Close All Graphs", () => { foreach (var tab in _documents.Items.OfType<TabItem>().ToList()) CloseDocument(tab); }));

        var help = new MenuItem { Header = "_Help" };
        help.Items.Add(Item("_About SeeMS", ShowAboutAsync));

        var menu = new Menu();
        menu.Items.Add(file);
        menu.Items.Add(view);
        menu.Items.Add(reading);
        menu.Items.Add(window);
        menu.Items.Add(help);
        return menu;
    }

    private void RebuildRecentMenu()
    {
        _recentMenu.Items.Clear();
        foreach (var recent in _settings.RecentFiles)
        {
            var path = recent;
            var runPath = MSDataRunPath.Parse(path);
            _recentMenu.Items.Add(Item(runPath.RunIndex == 0 ? runPath.Filepath : runPath.Filepath + " (run " + runPath.RunIndex + ")",
                async () => await OpenRunAsync(runPath)));
        }
        _recentMenu.IsEnabled = _recentMenu.Items.Count > 0;
    }

    private async Task ShowAboutAsync()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? string.Empty;
        await MessageDialog.ShowAsync(this,
            "SeeMS " + version + Environment.NewLine +
            "ProteoWizard " + Pwiz.Data.MsData.ProteoWizardVersion.ToString() + Environment.NewLine + Environment.NewLine +
            "A viewer for mass spectrometry data." + Environment.NewLine +
            "Original author: Matt Chambers. Licensed under the Apache License, Version 2.0.",
            "About SeeMS");
    }

    #endregion

    #region Opening and closing runs

    private async Task OpenStartupFilesAsync()
    {
        try
        {
            foreach (var path in _commandLine.Files)
                await OpenPathAsync(path);
        }
        catch (Exception e)
        {
            Program.HandleException("Error opening " + string.Join(", ", _commandLine.Files), e);
        }
        if (_commandLine.TestMode && _loadingCount == 0)
            Close();
    }

    private async Task OpenWithDialogAsync()
    {
        var classifier = new ExtensionSourceClassifier(ManagedDataSource.FileExtensionsByType());
        using var browser = new DataSourceBrowser(classifier, classifier.SourceTypes);
        var window = new OpenDataSourceWindow(browser);
        MsDataFileUri? initial = string.IsNullOrEmpty(_settings.LastBrowseDirectory) || !Directory.Exists(_settings.LastBrowseDirectory)
            ? null
            : new MsDataFilePath(_settings.LastBrowseDirectory);
        var sources = await window.ShowAsync(this, initial);
        if (window.CurrentDirectory is MsDataFilePath directory)
        {
            _settings.LastBrowseDirectory = directory.FilePath;
            _settings.Save();
        }
        if (sources == null)
            return;
        foreach (var source in sources)
        {
            if (source is MsDataFilePath path)
                await OpenPathAsync(path.FilePath);
            else
                await MessageDialog.ShowAsync(this, "SeeMS opens local files only: " + source, AppTitle);
        }
    }

    /// <summary>Opens a file, asking which runs to open when it has several, or the run of a "path:index".</summary>
    public async Task OpenPathAsync(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            var runPath = MSDataRunPath.Parse(path);
            if (runPath.Filepath != path && (File.Exists(runPath.Filepath) || Directory.Exists(runPath.Filepath)))
            {
                await OpenRunAsync(runPath);
                return;
            }
            await MessageDialog.ShowAsync(this, "The file does not exist: " + path, AppTitle);
            return;
        }

        SetStatus("Reading the runs of " + Path.GetFileName(path) + "...");
        IReadOnlyList<string> runIds;
        try
        {
            runIds = await Task.Run(() => ManagedDataSource.ReadRunIds(path));
        }
        catch (Exception e)
        {
            SetStatus(string.Empty);
            Program.HandleException("Error opening " + path, e);
            return;
        }
        IReadOnlyList<int> runs = Enumerable.Range(0, Math.Max(1, runIds.Count)).ToList();
        if (runIds.Count > 1 && !_commandLine.TestMode)
        {
            var chosen = await RunPickerWindow.ShowAsync(this, path, runIds);
            if (chosen == null || chosen.Count == 0)
            {
                SetStatus(string.Empty);
                return;
            }
            runs = chosen;
        }
        foreach (int run in runs)
            await OpenRunAsync(new MSDataRunPath(path, run));
    }

    private async Task OpenRunAsync(MSDataRunPath runPath)
    {
        var existing = _sources.FirstOrDefault(s => s.Source.RunPath == runPath);
        if (existing != null)
        {
            _lists.SelectedItem = existing.SpectraTab;
            return;
        }

        SetStatus("Opening " + runPath.DisplayName + "...");
        ManagedDataSource source;
        try
        {
            var settings = _settings;
            source = await Task.Run(() => ManagedDataSource.Open(runPath, settings));
        }
        catch (Exception e)
        {
            SetStatus(string.Empty);
            Program.HandleException("Error opening " + runPath.DisplayName, e);
            return;
        }

        _settings.AddRecentFile(runPath.ToString());
        _settings.Save();
        RebuildRecentMenu();

        var spectra = new DataListView<SpectrumRow>(ListColumns.ForSpectra(source, _settings));
        var chromatograms = new DataListView<ChromatogramRow>(ListColumns.ForChromatograms());
        var open = new OpenSource
        {
            Source = source,
            Spectra = spectra,
            Chromatograms = chromatograms,
            SpectraTab = new TabItem { Header = source.Name + " spectra", Content = spectra },
            ChromatogramsTab = new TabItem { Header = source.Name + " chromatograms", Content = chromatograms },
        };
        _sources.Add(open);
        _lists.Items.Add(open.SpectraTab);
        _lists.Items.Add(open.ChromatogramsTab);
        _lists.SelectedItem = open.SpectraTab;

        spectra.RowActivated += (_, row) => Show(new MassSpectrum(row), ShowMode.InCurrentGraph);
        chromatograms.RowActivated += (_, row) => Show(new ChromatogramItem(row), ShowMode.InCurrentGraph);
        spectra.BuildContextMenu = menu => BuildSpectrumMenu(open, menu);
        chromatograms.BuildContextMenu = menu => BuildChromatogramMenu(open, menu);
        spectra.ColumnsChanged += (_, _) =>
        {
            _settings.HiddenSpectrumColumns = spectra.Columns.Where(c => !c.Visible).Select(c => c.Key).ToList();
            _settings.Save();
        };

        await LoadRowsAsync(open);
    }

    private async Task LoadRowsAsync(OpenSource open)
    {
        var source = open.Source;
        var token = open.Loading.Token;
        ++_loadingCount;
        _progress.IsVisible = true;
        try
        {
            await Task.Run(() => source.LoadAllRows(
                (status, percent) => Dispatcher.UIThread.Post(() =>
                {
                    SetStatus(status);
                    _progress.Value = percent;
                }),
                (chromatogramRows, spectrumRows) => Dispatcher.UIThread.Post(() =>
                {
                    if (token.IsCancellationRequested)
                        return;
                    source.ChromatogramRows.AddRange(chromatogramRows);
                    source.SpectrumRows.AddRange(spectrumRows);
                    open.Chromatograms.AddRows(chromatogramRows);
                    open.Spectra.AddRows(spectrumRows);
                    if (!open.ShownInitialGraph && source.SpectrumRows.Count > 0)
                        ShowInitialGraph(open);
                }),
                token), token);

            // The last batch was posted before this continuation: it runs first.
            await Dispatcher.UIThread.InvokeAsync(() => { });
            if (token.IsCancellationRequested)
                return;
            source.IsFullyLoaded = true;
            if (!open.ShownInitialGraph)
                ShowInitialGraph(open);
            ApplyCommandLineSpectrum(open);
            SetStatus(string.Format(CultureInfo.CurrentCulture, "{0}: {1:N0} spectra, {2:N0} chromatograms",
                                    source.Name, source.SpectrumRows.Count, source.ChromatogramRows.Count));
        }
        catch (OperationCanceledException)
        {
            // closed while loading
        }
        catch (Exception e)
        {
            Program.HandleException("Error reading " + source.Name, e);
        }
        finally
        {
            if (--_loadingCount == 0)
                _progress.IsVisible = false;
            if (_commandLine.TestMode && _loadingCount == 0)
                Dispatcher.UIThread.Post(Close, DispatcherPriority.Background);
        }
    }

    /// <summary>A new graph with the run's first chromatogram (its TIC) above its first spectrum.</summary>
    private void ShowInitialGraph(OpenSource open)
    {
        open.ShownInitialGraph = true;
        var items = new List<GraphItem>();
        var source = open.Source;
        if (source.ChromatogramRows.Count > 0)
            items.Add(new ChromatogramItem(source.ChromatogramRows[0]));
        if (source.SpectrumRows.Count > 0 && _commandLine.SpectrumIndex == null && _commandLine.SpectrumId == null)
            items.Add(new MassSpectrum(source.SpectrumRows[0]));
        if (items.Count == 0)
            return;
        var graph = NewGraph();
        foreach (var item in items)
            graph.AddPane(item.Kind, new[] { item });
        UpdateDocumentTitle(graph);
        CurrentGraphChanged();
    }

    private void ApplyCommandLineSpectrum(OpenSource open)
    {
        SpectrumRow? row = null;
        var rows = open.Source.SpectrumRows;
        if (_commandLine.SpectrumIndex is { } index && index >= 0 && index < rows.Count)
            row = rows.FirstOrDefault(r => r.Index == index);
        else if (_commandLine.SpectrumId is { } id)
            row = rows.FirstOrDefault(r => r.Id == id);
        if (row == null)
            return;
        if (_commandLine.Annotation != null)
        {
            try
            {
                var annotation = PeptideFragmentationAnnotation.FromArgument(_commandLine.Annotation);
                if (annotation != null)
                    row.Annotations.Add(annotation);
            }
            catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
            {
                Program.HandleException("Error in --annotation", e);
            }
        }
        open.Spectra.Select(row);
        Show(new MassSpectrum(row), ShowMode.InCurrentGraph);
    }

    private OpenSource? CurrentSource()
    {
        if (CurrentGraph?.ActivePane?.FirstItem?.Source is { } graphSource)
            return _sources.FirstOrDefault(s => s.Source == graphSource);
        return _sources.FirstOrDefault(s => s.SpectraTab == _lists.SelectedItem || s.ChromatogramsTab == _lists.SelectedItem);
    }

    private void CloseCurrentSource()
    {
        if (CurrentSource() is { } open)
            CloseSource(open);
    }

    private void CloseSource(OpenSource open)
    {
        open.Loading.Cancel();
        _sources.Remove(open);
        _lists.Items.Remove(open.SpectraTab);
        _lists.Items.Remove(open.ChromatogramsTab);
        foreach (var tab in _documents.Items.OfType<TabItem>().ToList())
        {
            switch (tab.Content)
            {
                case GraphControl graph:
                    foreach (var pane in graph.Panes.Where(p => p.Items.Any(i => i.Source == open.Source)).ToList())
                        graph.RemovePane(pane);
                    if (graph.Panes.Count == 0)
                        CloseDocument(tab);
                    else
                        UpdateDocumentTitle(graph);
                    break;
                case IHasSource view when view.Source == open.Source:
                    CloseDocument(tab);
                    break;
            }
        }
        _processing.Forget(open.Source);
        if (_annotationPanel.Row?.Source == open.Source)
            CurrentGraphChanged();
        var source = open.Source;
        // A graph may still be reading from it: dispose once the reads holding the lock are done.
        Task.Run(() =>
        {
            lock (source.SyncRoot)
                source.Dispose();
            open.Loading.Dispose();
        });
    }

    #endregion

    #region Graphs

    private GraphControl? CurrentGraph => (_documents.SelectedItem as TabItem)?.Content as GraphControl;

    private void ForEachGraph(Action<GraphControl> action)
    {
        foreach (var graph in _documents.Items.OfType<TabItem>().Select(t => t.Content).OfType<GraphControl>())
            action(graph);
    }

    private void RefreshLists()
    {
        foreach (var open in _sources)
        {
            open.Spectra.RefreshCells();
            open.Chromatograms.RefreshCells();
        }
    }

    private GraphControl NewGraph()
    {
        var graph = new GraphControl(_settings, _processing);
        graph.NavigateRequested += Graph_NavigateRequested;
        graph.PointClicked += Graph_PointClicked;
        graph.ActivePaneChanged += (_, _) => CurrentGraphChanged();
        graph.PaneLoaded += _ => _annotationPanel.RefreshResults();
        graph.ExtendContextMenu = (pane, menu) => ExtendGraphMenu(graph, pane, menu);
        AddDocument(graph, "Graph");
        return graph;
    }

    private TabItem AddDocument(Control content, string title)
    {
        var text = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis };
        var close = new Button { Content = "✕", Padding = new Thickness(4, 0), Margin = new Thickness(6, 0, 0, 0), Background = Brushes.Transparent, FontSize = 10 };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(text);
        header.Children.Add(close);
        ToolTip.SetTip(header, title);
        var tab = new TabItem { Header = header, Content = content, Tag = text };
        close.Click += (_, _) => CloseDocument(tab);
        _documents.Items.Add(tab);
        _documents.SelectedItem = tab;
        return tab;
    }

    private void CloseDocument(TabItem tab)
    {
        _documents.Items.Remove(tab);
        (tab.Content as IDisposable)?.Dispose();
        CurrentGraphChanged();
    }

    private void UpdateDocumentTitle(GraphControl graph)
    {
        var tab = _documents.Items.OfType<TabItem>().FirstOrDefault(t => t.Content == graph);
        if (tab?.Tag is TextBlock text)
        {
            text.Text = graph.Title.Length == 0 ? "Graph" : graph.Title;
            ToolTip.SetTip((Control)tab.Header!, text.Text);
        }
    }

    /// <summary>Points the processing and annotation panels at the spectrum of the current graph.</summary>
    private void CurrentGraphChanged()
    {
        var graph = CurrentGraph;
        var pane = graph?.ActivePane is { Kind: GraphKind.Spectrum } active
            ? active
            : graph?.Panes.FirstOrDefault(p => p.Kind == GraphKind.Spectrum);
        var row = (pane?.FirstItem as MassSpectrum)?.Row;
        _processingPanel.SetRow(row);
        _annotationPanel.SetRow(row);
    }

    private void Show(GraphItem item, ShowMode mode)
    {
        var graph = CurrentGraph;
        if (graph == null || mode == ShowMode.NewGraph)
        {
            graph = NewGraph();
            mode = ShowMode.NewPane;
        }
        var pane = graph.ActivePane is { } active && active.Kind == item.Kind
            ? active
            : graph.Panes.FirstOrDefault(p => p.Kind == item.Kind);
        switch (mode)
        {
            case ShowMode.AsCurrentGraph:
                foreach (var p in graph.Panes.ToList())
                    graph.RemovePane(p);
                graph.AddPane(item.Kind, new[] { item });
                break;
            case ShowMode.Overlay when pane != null:
                graph.SetItems(pane, pane.Items.Append(item).ToList());
                break;
            case ShowMode.NewPane:
                graph.AddPane(item.Kind, new[] { item });
                break;
            default:
                if (pane != null)
                    graph.SetItems(pane, new[] { item });
                else
                    graph.AddPane(item.Kind, new[] { item });
                break;
        }
        UpdateDocumentTitle(graph);
        CurrentGraphChanged();
    }

    private void ReloadPanesShowing(SpectrumRow row)
    {
        ForEachGraph(graph =>
        {
            foreach (var pane in graph.Panes.Where(p => p.Items.OfType<MassSpectrum>().Any(s => s.Row == row)))
                graph.SetItems(pane, pane.Items.ToList());
        });
    }

    private void Graph_NavigateRequested(GraphPane pane, int delta)
    {
        if (CurrentGraph is not { } graph || pane.FirstItem is not { } item)
            return;
        var open = _sources.FirstOrDefault(s => s.Source == item.Source);
        if (open == null)
            return;
        if (item is MassSpectrum spectrum)
        {
            var rows = open.Spectra.ShownRows;
            int index = IndexOf(rows, spectrum.Row);
            int next = index + delta;
            if (index < 0 || next < 0 || next >= rows.Count)
                return;
            open.Spectra.Select(rows[next]);
            graph.SetItems(pane, new[] { new MassSpectrum(rows[next]) });
        }
        else if (item is ChromatogramItem chromatogram)
        {
            var rows = open.Chromatograms.ShownRows;
            int index = IndexOf(rows, chromatogram.Row);
            int next = index + delta;
            if (index < 0 || next < 0 || next >= rows.Count)
                return;
            open.Chromatograms.Select(rows[next]);
            graph.SetItems(pane, new[] { new ChromatogramItem(rows[next]) });
        }
        UpdateDocumentTitle(graph);
        CurrentGraphChanged();
    }

    private static int IndexOf<T>(IReadOnlyList<T> rows, T row) where T : class
    {
        for (int i = 0; i < rows.Count; ++i)
        {
            if (ReferenceEquals(rows[i], row))
                return i;
        }
        return -1;
    }

    /// <summary>A click on a chromatogram shows the spectrum acquired nearest that time.</summary>
    private void Graph_PointClicked(object? sender, GraphPointEventArgs e)
    {
        double x = e.Data.Points.X[e.Index];
        double y = e.Data.Points.Y[e.Index];
        string format = "F" + _settings.DecimalPlaces.ToString(CultureInfo.InvariantCulture);
        SetStatus(e.Data.XAxisTitle + " " + x.ToString(format, CultureInfo.CurrentCulture) + ", " +
                  e.Data.YAxisTitle + " " + y.ToString(format, CultureInfo.CurrentCulture));

        if (e.Pane.Kind != GraphKind.Chromatogram || e.Pane.FirstItem is not { } item || sender is not GraphControl graph)
            return;
        var open = _sources.FirstOrDefault(s => s.Source == item.Source);
        var rows = open?.Spectra.ShownRows;
        if (open == null || rows == null || rows.Count == 0)
            return;
        double seconds = _settings.TimeInMinutes ? x * 60 : x;
        var nearest = rows.MinBy(r => Math.Abs(r.ScanTime - seconds))!;
        open.Spectra.Select(nearest);
        var spectrumPane = graph.Panes.FirstOrDefault(p => p.Kind == GraphKind.Spectrum);
        if (spectrumPane != null)
            graph.SetItems(spectrumPane, new[] { new MassSpectrum(nearest) });
        else
            graph.AddPane(GraphKind.Spectrum, new[] { new MassSpectrum(nearest) });
        UpdateDocumentTitle(graph);
        CurrentGraphChanged();
    }

    private void ExtendGraphMenu(GraphControl graph, GraphPane? pane, ContextMenu menu)
    {
        if (pane == null)
            return;
        menu.Items.Add(new Separator());
        var data = pane.Data.FirstOrDefault();
        var points = Item("Show Data Points", () =>
        {
            if (data != null)
                new DataPointTableWindow(data, _settings).Show(this);
        });
        points.IsEnabled = data != null;
        menu.Items.Add(points);
        menu.Items.Add(Item("Show Details", () => ShowDetails(pane.FirstItem)));
        var remove = Item("Remove Pane", () =>
        {
            graph.RemovePane(pane);
            if (graph.Panes.Count == 0 && _documents.Items.OfType<TabItem>().FirstOrDefault(t => t.Content == graph) is { } tab)
                CloseDocument(tab);
            else
                UpdateDocumentTitle(graph);
            CurrentGraphChanged();
        });
        menu.Items.Add(remove);
    }

    private void ShowDetails(GraphItem? item)
    {
        try
        {
            switch (item)
            {
                case MassSpectrum spectrum:
                    DetailsWindow.ForSpectrum(spectrum.Row).Show(this);
                    break;
                case ChromatogramItem chromatogram:
                    DetailsWindow.ForChromatogram(chromatogram.Row).Show(this);
                    break;
            }
        }
        catch (Exception e)
        {
            Program.HandleException("Error reading details", e);
        }
    }

    #endregion

    #region List menus

    private void BuildSpectrumMenu(OpenSource open, ContextMenu menu)
    {
        var rows = open.Spectra.SelectedRows;
        var row = open.Spectra.SelectedRow;
        if (row == null)
            return;
        menu.Items.Add(Item("Show in Current Graph", () => Show(new MassSpectrum(row), ShowMode.InCurrentGraph)));
        menu.Items.Add(Item("Show as Current Graph", () => Show(new MassSpectrum(row), ShowMode.AsCurrentGraph)));
        menu.Items.Add(Item("Show in New Graph", () => Show(new MassSpectrum(row), ShowMode.NewGraph)));
        menu.Items.Add(Item("Overlay on Current Graph", () =>
        {
            foreach (var r in rows)
                Show(new MassSpectrum(r), ShowMode.Overlay);
        }));
        menu.Items.Add(Item("Show in New Pane", () =>
        {
            foreach (var r in rows)
                Show(new MassSpectrum(r), ShowMode.NewPane);
        }));
        menu.Items.Add(new Separator());
        var isolation = Item("Show Precursor Isolation Window", () => Show(new MassSpectrum(row, precursorWindowOnly: true), ShowMode.NewPane));
        isolation.IsEnabled = row.MsLevel > 1;
        menu.Items.Add(isolation);
        menu.Items.Add(Item("Show Details", () => ShowDetails(new MassSpectrum(row))));
        menu.Items.Add(new Separator());
        var ionMobility = Item("Show Ion Mobility Heatmap", () =>
        {
            var view = new IonMobilityHeatmapView(open.Source, open.Source.SpectrumRows.ToList(), row, _settings);
            AddDocument(view, view.Title);
        });
        ionMobility.IsEnabled = open.Source.SpectrumRows.Any(r => r.HasIonMobilityData);
        menu.Items.Add(ionMobility);
        var timeMz = Item("Show MS1 Peaks Heatmap", () =>
        {
            var view = new TimeMzHeatmapView(open.Source, open.Source.SpectrumRows.ToList(), _settings);
            AddDocument(view, view.Title);
        });
        timeMz.IsEnabled = open.Source.IsFullyLoaded;
        menu.Items.Add(timeMz);
    }

    private void BuildChromatogramMenu(OpenSource open, ContextMenu menu)
    {
        var rows = open.Chromatograms.SelectedRows;
        var row = open.Chromatograms.SelectedRow;
        if (row == null)
            return;
        menu.Items.Add(Item("Show in Current Graph", () => Show(new ChromatogramItem(row), ShowMode.InCurrentGraph)));
        menu.Items.Add(Item("Show as Current Graph", () => Show(new ChromatogramItem(row), ShowMode.AsCurrentGraph)));
        menu.Items.Add(Item("Show in New Graph", () => Show(new ChromatogramItem(row), ShowMode.NewGraph)));
        menu.Items.Add(Item("Overlay on Current Graph", () =>
        {
            foreach (var r in rows)
                Show(new ChromatogramItem(r), ShowMode.Overlay);
        }));
        menu.Items.Add(Item("Show in New Pane", () =>
        {
            foreach (var r in rows)
                Show(new ChromatogramItem(r), ShowMode.NewPane);
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Show Details", () => ShowDetails(new ChromatogramItem(row))));
    }

    #endregion

    private void SetStatus(string text) => _status.Text = text;

    private void SaveWindowPlacement()
    {
        _settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            _settings.WindowX = Position.X;
            _settings.WindowY = Position.Y;
            _settings.WindowWidth = Width;
            _settings.WindowHeight = Height;
        }
        _settings.Save();
    }
}

/// <summary>A document view that shows one run, closed with it.</summary>
internal interface IHasSource
{
    ManagedDataSource Source { get; }
}

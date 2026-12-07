/*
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

using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Dock.Avalonia.Controls;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Graphs;
using pwiz.SkylineAvalonia.Reports;
using pwiz.SkylineAvalonia.Tools;
using DockOrientation = Dock.Model.Core.Orientation;
using Orientation = Avalonia.Layout.Orientation;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// Skyline's main window, as far as this proof of concept goes: the Targets tree of the open
/// document docked at the left, a summary of the document in the middle, and the properties of
/// the selected target at the right. Each can be dragged elsewhere or out into its own window.
/// View > Live Reports opens Skyline's grids as documents beside the summary, kept up to date with
/// the selection in the tree and the replicate chosen in the toolbar.
/// </summary>
internal sealed class MainWindow : Window
{
    private const string AppName = "Skyline";

    private readonly TreeView _tree = new() { SelectionMode = SelectionMode.Multiple };
    private readonly StackPanel _summary = new() { Margin = new Thickness(12), Spacing = 4 };
    private readonly Grid _properties = new() { Margin = new Thickness(8), ColumnDefinitions = new ColumnDefinitions("Auto,*") };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 2) };
    private readonly TextBlock _counts = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 2) };
    private readonly ComboBox _replicates = new() { MinWidth = 180, IsEnabled = false };
    private readonly MenuItem _groupComparisonsMenu = new() { Header = "_Group Comparisons" };
    private readonly MenuItem _listsMenu = new() { Header = "_Lists" };
    private readonly Factory _factory = new();
    private readonly IRootDock _dockLayout;
    private readonly DocumentDock _documents;
    private readonly Document _summaryDocument;
    private readonly Dictionary<string, (Document Dockable, ILiveReport View)> _liveReports = new();
    // Read by the JSON tool service on its own thread; replaced, never changed, on the UI thread
    private volatile LiveReportState? _state;
    private ResultsMemoryDocumentContainer? _documentContainer;
    private readonly AvaloniaJsonToolService _toolService;
    private readonly MenuItem _toolsMenu = new() { Header = "_Tools" };
    private bool _settingReplicates;

    public MainWindow(string? startupPath)
    {
        Title = AppName;
        Width = 1400;
        Height = 900;
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://SkylineAvalonia/Resources/Skyline_Release.ico")));

        _tree.ItemTemplate = new FuncTreeDataTemplate<TargetNode>(CreateNodeView, node => node.Children);
        // A document of thousands of proteins would otherwise make a row for each, which takes seconds
        _tree.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        _tree.Styles.Add(new Style(x => x.OfType<TreeViewItem>())
        {
            Setters = { new Setter(TreeViewItem.IsExpandedProperty, new Binding(nameof(TargetNode.IsExpanded)) { Mode = BindingMode.TwoWay }) },
        });
        _tree.SelectionChanged += (_, _) =>
        {
            ShowProperties(_tree.SelectedItem as TargetNode);
            if (_state != null)
                SetState(_state with { Selection = _tree.SelectedItems.OfType<TargetNode>().Select(node => node.Path).ToList() });
        };
        _replicates.SelectionChanged += (_, _) =>
        {
            if (!_settingReplicates && _state != null && _replicates.SelectedIndex >= 0)
                SetState(_state with { ReplicateIndex = _replicates.SelectedIndex });
        };

        var factory = _factory;
        var targets = new Tool { Id = "Targets", Title = "Targets", Content = _tree, CanClose = false };
        var properties = new Tool { Id = "Properties", Title = "Properties", Content = new ScrollViewer { Content = _properties }, CanClose = false };
        _summaryDocument = new Document { Id = "Summary", Title = "Document", Content = new ScrollViewer { Content = _summary }, CanClose = false };
        _documents = new DocumentDock
        {
            Id = "Documents",
            IsCollapsable = false,
            CanCreateDocument = false,
            VisibleDockables = factory.CreateList<IDockable>(_summaryDocument),
            ActiveDockable = _summaryDocument,
        };
        var left = new ToolDock
        {
            Id = "Left",
            Alignment = Alignment.Left,
            Proportion = 0.25,
            VisibleDockables = factory.CreateList<IDockable>(targets),
            ActiveDockable = targets,
        };
        var right = new ToolDock
        {
            Id = "Right",
            Alignment = Alignment.Right,
            Proportion = 0.2,
            VisibleDockables = factory.CreateList<IDockable>(properties),
            ActiveDockable = properties,
        };
        var layout = new ProportionalDock
        {
            Orientation = DockOrientation.Horizontal,
            VisibleDockables = factory.CreateList<IDockable>(left, new ProportionalDockSplitter(), _documents, new ProportionalDockSplitter(), right),
        };
        var rootDock = factory.CreateRootDock();
        rootDock.VisibleDockables = factory.CreateList<IDockable>(layout);
        rootDock.DefaultDockable = layout;
        rootDock.ActiveDockable = layout;
        factory.InitLayout(rootDock);
        _dockLayout = rootDock;
        var dockControl = new DockControl { Factory = factory, Layout = rootDock, InitializeFactory = true, InitializeLayout = true };
        factory.DockableClosed += (_, e) =>
        {
            foreach (var entry in _liveReports.Where(entry => ReferenceEquals(entry.Value.Dockable, e.Dockable)).ToList())
                _liveReports.Remove(entry.Key);
        };

        // The replicate chooser of Skyline's main toolbar: the replicate the grids show.
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 3) };
        toolbar.Children.Add(new TextBlock { Text = "Replicate:", VerticalAlignment = VerticalAlignment.Center });
        toolbar.Children.Add(_replicates);

        var statusBar = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(240, 240, 240)) };
        DockPanel.SetDock(_counts, PanelDock.Right);
        statusBar.Children.Add(_counts);
        statusBar.Children.Add(_status);

        var root = new DockPanel();
        var menu = MainMenu = CreateMenu();
        DockPanel.SetDock(menu, PanelDock.Top);
        DockPanel.SetDock(toolbar, PanelDock.Top);
        DockPanel.SetDock(statusBar, PanelDock.Bottom);
        root.Children.Add(menu);
        root.Children.Add(toolbar);
        root.Children.Add(statusBar);
        root.Children.Add(dockControl);
        Content = root;

        ShowSummary(null, null);
        _status.Text = "Ready";

        // The JSON pipe external tools and the AI Connector talk to. Skyline names it, and the pipe of
        // its older tool service, after this GUID, which tools get as $(SkylineConnection).
        ProgramContext.MainToolServiceName ??= Guid.NewGuid().ToString();
        _toolService = new AvaloniaJsonToolService(this, ProgramContext.MainToolServiceName);
        _toolService.Start();
        if (Settings.Default.EnableMcpAutoConnect)
            _toolService.WriteConnectionInfo();
        Closed += (_, _) => _toolService.Dispose();
        if (startupPath != null)
            Opened += async (_, _) => await OpenAsync(startupPath);
        Closed += (_, _) => _documentContainer?.Dispose();
    }

    /// <summary>The open document with the selection and replicate, or null; safe to read on any thread.</summary>
    public LiveReportState? State => _state;

    /// <summary>The menu bar. UI thread only.</summary>
    public Menu MainMenu { get; }

    /// <summary>The docked panels and the windows floating from this one. UI thread only.</summary>
    public IRootDock DockLayout => _dockLayout;

    /// <summary>The text of the selected node in the Targets tree. UI thread only.</summary>
    public string? SelectedNodeText => (_tree.SelectedItem as TargetNode)?.Text;

    /// <summary>Selects these nodes of the Targets tree, the first as the one the properties show. UI thread only.</summary>
    public void Select(IReadOnlyList<IdentityPath> paths)
    {
        var nodes = paths.Select(RevealNode).OfType<TargetNode>().ToList();
        _tree.SelectedItems.Clear();
        foreach (var node in nodes)
            _tree.SelectedItems.Add(node);
        if (nodes.Count > 0)
            _tree.ScrollIntoView(nodes[0]);
        if (_state != null)
            SetState(_state with { Selection = nodes.Select(node => node.Path).ToList() });
    }

    /// <summary>Chooses the replicate in the toolbar, which the grids follow. UI thread only.</summary>
    public void SelectReplicate(int index)
    {
        _replicates.SelectedIndex = index;
    }

    // The node of the tree at this path, creating the nodes on the way down as the tree would, and
    // expanding those above it so it shows, as Skyline does when something selects a node
    private TargetNode? RevealNode(IdentityPath path)
    {
        IReadOnlyList<TargetNode>? level = _tree.ItemsSource as IReadOnlyList<TargetNode>;
        TargetNode? node = null;
        for (int depth = 0; depth < path.Length && level != null; depth++)
        {
            var pathTo = path.GetPathTo(depth);
            if (node != null)
                node.IsExpanded = true;
            node = level.FirstOrDefault(n => Equals(n.Path, pathTo));
            if (node == null)
                return null;
            level = node.Children;
        }
        return node;
    }

    private Menu CreateMenu()
    {
        var open = new MenuItem { Header = "_Open...", InputGesture = new KeyGesture(Key.O, KeyModifiers.Control) };
        open.Click += async (_, _) => await OpenWithDialogAsync();
        HotKeyManager.SetHotKey(open, new KeyGesture(Key.O, KeyModifiers.Control));
        var exit = new MenuItem { Header = "E_xit" };
        exit.Click += (_, _) => Close();
        var file = new MenuItem { Header = "_File" };
        file.Items.Add(open);
        file.Items.Add(new Separator());
        file.Items.Add(exit);

        var expandAll = new MenuItem { Header = "_Expand All" };
        expandAll.Click += (_, _) => SetExpanded(true);
        var collapseAll = new MenuItem { Header = "_Collapse All" };
        collapseAll.Click += (_, _) => SetExpanded(false);
        var view = new MenuItem { Header = "_View" };
        view.Items.Add(expandAll);
        view.Items.Add(collapseAll);
        view.Items.Add(new Separator());
        view.Items.Add(CreateLiveReportsMenu());
        view.Items.Add(CreateRetentionTimesMenu());
        view.Items.Add(CreatePeakAreasMenu());
        var massErrors = new MenuItem { Header = "_Mass Errors" };
        // The title makes the form id the one Skyline gives this graph: GraphSummary:Mass Errors - Replicate Comparison
        massErrors.Items.Add(LiveReportItem("_Replicate Comparison", "GraphSummary:MassErrorReplicate",
                                            "Mass Errors - Replicate Comparison", () => new MassErrorReplicateView()));
        massErrors.Items.Add(LiveReportItem("_Peptide Comparison", "GraphSummary:MassErrorPeptide",
                                            "Mass Errors - Peptide Comparison", () => new MassErrorPeptideView()));
        massErrors.Items.Add(LiveReportItem("_Histogram", "GraphSummary:MassErrorHistogram",
                                            "Mass Errors - Histogram", () => new MassErrorHistogramView()));
        view.Items.Add(massErrors);
        // Titled with its peptide, which makes its form id Skyline's: CalibrationForm:Calibration Curve: <peptide>
        view.Items.Add(LiveReportItem("Calibration Curve", "CalibrationForm:CalibrationCurve", "Calibration Curve",
                                      () => new CalibrationCurveView()));
        view.Items.Add(LiveReportItem("_Library Match", "GraphSpectrum:LibraryMatch", "Library Match",
                                      () => new LibraryMatchView()));
        // Titled with its replicate once it shows one, which makes its form id Skyline's: GraphChromatogram:<replicate>
        view.Items.Add(LiveReportItem("C_hromatogram", "GraphChromatogram:Chromatogram", "Chromatogram",
                                      () => new ChromatogramView()));

        var menu = new Menu();
        menu.Items.Add(file);
        // The rest of Skyline's menu bar, for the look of it.
        foreach (var header in new[] { "_Edit", "_Refine" })
            menu.Items.Add(new MenuItem { Header = header, IsEnabled = false });
        menu.Items.Add(view);
        menu.Items.Add(new MenuItem { Header = "_Settings", IsEnabled = false });
        menu.Items.Add(CreateToolsMenu());
        menu.Items.Add(new MenuItem { Header = "_Help", IsEnabled = false });
        return menu;
    }

    /// <summary>
    /// Tools: the external tools installed in this Skyline, which include the AI Connector once it is
    /// installed, and installing one from its zip file. Rebuilt each time it opens.
    /// </summary>
    private MenuItem CreateToolsMenu()
    {
        _toolsMenu.Items.Add(new MenuItem());   // Lets the menu open; replaced on opening
        _toolsMenu.SubmenuOpened += (_, _) => FillToolsMenu();
        return _toolsMenu;
    }

    private void FillToolsMenu()
    {
        _toolsMenu.Items.Clear();
        foreach (var tool in Settings.Default.ToolList)
        {
            var item = new MenuItem { Header = tool.DisplayTitle };
            var toolDescription = tool;
            item.Click += (_, _) => RunTool(toolDescription);
            _toolsMenu.Items.Add(item);
        }
        if (_toolsMenu.Items.Count > 0)
            _toolsMenu.Items.Add(new Separator());
        var install = new MenuItem { Header = "_Install Tool from File..." };
        install.Click += (_, _) => InstallToolFromFile();
        _toolsMenu.Items.Add(install);
    }

    private void RunTool(ToolDescription tool)
    {
        try
        {
            new ToolLauncher(() => _state!).Run(tool);
            _status.Text = "Started " + tool.DisplayTitle;
        }
        catch (Exception e)
        {
            _status.Text = "Failed to start " + tool.DisplayTitle + ": " + e.Message;
        }
    }

    private void InstallToolFromFile()
    {
        StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Install Tool",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Skyline Tools") { Patterns = new[] { "*.zip" } } },
        }).ContinueWith(task =>
        {
            if (task.Result.Count == 0 || task.Result[0].TryGetLocalPath() is not { } path)
                return;
            try
            {
                var messages = new ZipToolInstaller().Install(path);
                _status.Text = messages.Count > 0
                    ? string.Join(" ", messages)
                    : "Installed " + Path.GetFileName(path);
            }
            catch (Exception e)
            {
                _status.Text = "Failed to install " + Path.GetFileName(path) + ": " + e.Message;
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
    /// <summary>View > Live Reports, with Skyline's items in Skyline's order.</summary>
    private MenuItem CreateLiveReportsMenu()
    {
        var liveReports = new MenuItem { Header = "Li_ve Reports" };
        liveReports.Items.Add(LiveReportItem("_Document Grid", "DocumentGrid", "Document Grid", () => new DocumentGridView()));
        liveReports.Items.Add(LiveReportItem("_Audit Log", "AuditLog", "Audit Log", () => new AuditLogView()));
        liveReports.Items.Add(_groupComparisonsMenu);
        liveReports.Items.Add(LiveReportItem("_Results Grid", "ResultsGrid", "Results Grid", () => new ResultsGridView()));
        liveReports.Items.Add(LiveReportItem("_Candidate Peaks", "CandidatePeaks", "Candidate Peaks", () => new CandidatePeaksView()));
        liveReports.Items.Add(_listsMenu);
        liveReports.Items.Add(LiveReportItem("_Spectrum Grid", "SpectrumGrid", "Spectrum Grid", () => new SpectrumGridView()));
        UpdateDocumentMenus(null);
        return liveReports;
    }

    /// <summary>View > Peak Areas, with the graphs ported so far.</summary>
    private MenuItem CreatePeakAreasMenu()
    {
        var peakAreas = new MenuItem { Header = "_Peak Areas" };
        // The title makes the form id the one Skyline gives this graph: GraphSummary:Peak Areas - Replicate Comparison
        peakAreas.Items.Add(LiveReportItem("_Replicate Comparison", "GraphSummary:PeakAreaReplicate",
                                           "Peak Areas - Replicate Comparison", () => new PeakAreaReplicateView()));
        peakAreas.Items.Add(LiveReportItem("_Peptide Comparison", "GraphSummary:PeakAreaPeptide",
                                           "Peak Areas - Peptide Comparison", () => new PeakAreaPeptideView()));
        peakAreas.Items.Add(LiveReportItem("_CV Histogram", "GraphSummary:PeakAreaCVHistogram",
                                           "Peak Areas - CV Histogram", () => new AreaCVHistogramView()));
        return peakAreas;
    }

    /// <summary>View > Retention Times, with the graphs ported so far.</summary>
    private MenuItem CreateRetentionTimesMenu()
    {
        var retentionTimes = new MenuItem { Header = "_Retention Times" };
        var regression = new MenuItem { Header = "R_egression" };
        regression.Items.Add(LiveReportItem("_Score To Run", "GraphSummary:RetentionTimeRegression",
                                            "Retention Times - Score To Run Regression", () => new RetentionTimeRegressionView()));
        regression.Items.Add(LiveReportItem("_Run To Run", "GraphSummary:RetentionTimeRunToRun",
                                            "Retention Times - Run To Run Regression", () => new RetentionTimeRegressionView(true)));
        retentionTimes.Items.Add(regression);
        // The title makes the form id the one Skyline gives this graph: GraphSummary:Retention Times - Replicate Comparison
        retentionTimes.Items.Add(LiveReportItem("_Replicate Comparison", "GraphSummary:RetentionTimeReplicate",
                                                "Retention Times - Replicate Comparison", () => new RetentionTimeReplicateView()));
        retentionTimes.Items.Add(LiveReportItem("_Peptide Comparison", "GraphSummary:RetentionTimePeptide",
                                                "Retention Times - Peptide Comparison", () => new RetentionTimePeptideView()));
        return retentionTimes;
    }

    private MenuItem LiveReportItem(string header, string id, string title, Func<ILiveReport> create)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => ShowLiveReport(id, title, create);
        return item;
    }

    /// <summary>The Group Comparisons and Lists submenus, which name the document's own.</summary>
    private void UpdateDocumentMenus(SrmDocument? document)
    {
        var dataSettings = document?.Settings.DataSettings;
        FillSubmenu(_groupComparisonsMenu, dataSettings?.GroupComparisonDefs.Select(def => def.Name), "(none)",
                    name => ShowLiveReport("GroupComparison:" + name, name, () => new GroupComparisonView(name)));
        FillSubmenu(_listsMenu, dataSettings?.Lists.Select(list => list.ListName), "(none)",
                    name => ShowLiveReport("List:" + name, name, () => new ListGridView(name)));
    }

    private static void FillSubmenu(MenuItem menu, IEnumerable<string>? names, string empty, Action<string> show)
    {
        menu.Items.Clear();
        foreach (var name in names ?? Enumerable.Empty<string>())
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => show(name);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = empty, IsEnabled = false });
    }

    /// <summary>Activates the grid if it is open, else opens it as a document beside the others.</summary>
    private void ShowLiveReport(string id, string title, Func<ILiveReport> create)
    {
        if (!_liveReports.TryGetValue(id, out var entry))
        {
            var view = create();
            var dockable = new Document { Id = id, Title = title, Content = view };
            if (view is GraphView graph)
            {
                graph.TitleChanged += newTitle => dockable.Title = newTitle;
                graph.ReplicateChosen += SelectReplicate;
                graph.TargetChosen += path => Select(new[] { path });
                graph.OptionsChanged += () =>
                {
                    if (_state != null)
                        SetState(_state);
                };
            }
            entry = (dockable, view);
            _liveReports.Add(id, entry);
            _factory.AddDockable(_documents, entry.Dockable);
            if (_state != null)
                view.Update(_state);
            else
                view.ShowMessage("Open a Skyline document with File > Open.");
        }
        _factory.SetActiveDockable(entry.Dockable);
        _factory.SetFocusedDockable(_documents, entry.Dockable);
    }

    private void SetState(LiveReportState state)
    {
        _state = state;
        foreach (var (_, view) in _liveReports.Values)
            view.Update(state);
    }

    private static Control CreateNodeView(TargetNode node, INameScope _)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (node.Icon != null)
            panel.Children.Add(new Image { Source = node.Icon, Width = 16, Height = 16 });
        panel.Children.Add(new TextBlock { Text = node.Text, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private void SetExpanded(bool expanded)
    {
        if (_tree.ItemsSource is not IReadOnlyList<TargetNode> nodes)
            return;
        foreach (var node in nodes)
            node.SetExpandedAll(expanded);
    }

    private async Task OpenWithDialogAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Skyline Documents") { Patterns = new[] { "*.sky" } } },
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            await OpenAsync(path);
    }

    private async Task OpenAsync(string path)
    {
        _status.Text = "Opening " + Path.GetFileName(path) + "...";
        var stopwatch = Stopwatch.StartNew();
        SrmDocument document;
        ResultsMemoryDocumentContainer container;
        IReadOnlyList<TargetNode> nodes;
        try
        {
            (document, container, nodes) = await Task.Run(() =>
            {
                var (doc, docContainer) = LoadDocument(path);
                return (doc, docContainer, TargetNode.ForDocument(doc));
            });
        }
        catch (Exception e)
        {
            _status.Text = "Failed to open " + Path.GetFileName(path) + ": " + e.Message;
            return;
        }

        _documentContainer?.Dispose();
        _documentContainer = container;
        Title = AppName + " - " + Path.GetFileName(path);
        _tree.ItemsSource = nodes;
        ShowSummary(document, path);
        ShowProperties(null);
        UpdateDocumentMenus(document);
        SetReplicates(document);
        SetState(LiveReportState.Create(document, path));
        _counts.Text = string.Format(CultureInfo.CurrentCulture, "{0:N0} prot   {1:N0} pep   {2:N0} prec   {3:N0} tran",
                                     document.MoleculeGroupCount, document.MoleculeCount,
                                     document.MoleculeTransitionGroupCount, document.MoleculeTransitionCount);
        _status.Text = string.Format(CultureInfo.CurrentCulture, "Opened {0} in {1:N1} s", Path.GetFileName(path), stopwatch.Elapsed.TotalSeconds);
    }

    private void SetReplicates(SrmDocument document)
    {
        var names = document.Settings.MeasuredResults?.Chromatograms.Select(c => c.Name).ToList() ?? new List<string>();
        _settingReplicates = true;
        try
        {
            _replicates.ItemsSource = names;
            _replicates.SelectedIndex = names.Count > 0 ? 0 : -1;
            _replicates.IsEnabled = names.Count > 0;
        }
        finally
        {
            _settingReplicates = false;
        }
    }

    /// <summary>
    /// As SkylineCmd opens a document: CommandLine reads it, its audit log and its settings lists,
    /// then a ResultsMemoryDocumentContainer loads what it refers to - the results cache, libraries,
    /// iRT and optimization databases - which the grids' results and spectra need. The container
    /// holds the cache open, so it is kept until the next document replaces it.
    /// </summary>
    private static (SrmDocument, ResultsMemoryDocumentContainer) LoadDocument(string path)
    {
        var output = new StringWriter();
        SrmDocument? document;
        using (var commandLine = new CommandLine(new CommandStatusWriter(output)))
        {
            document = commandLine.OpenSkyFile(path) ? commandLine.Document : null;
        }
        if (document == null)
            throw new IOException(output.ToString().Trim());
        var container = new ResultsMemoryDocumentContainer(null, path);
        try
        {
            container.SetDocument(document, container.Document, !document.IsLoaded);
            return (container.Document, container);
        }
        catch
        {
            container.Dispose();
            throw;
        }
    }

    private void ShowSummary(SrmDocument? document, string? path)
    {
        _summary.Children.Clear();
        if (document == null || path == null)
        {
            _summary.Children.Add(new TextBlock { Text = "Open a Skyline document with File > Open.", Foreground = Brushes.Gray });
            return;
        }
        _summaryDocument.Title = Path.GetFileName(path);
        AddHeading(Path.GetFileName(path));
        AddLine("Location", Path.GetDirectoryName(path) ?? string.Empty);
        AddLine("Format version", document.FormatVersion.ToString());

        var settings = document.Settings;
        AddHeading("Targets");
        AddLine(document.Molecules.Any(m => !m.IsProteomic) ? "Molecule lists" : "Proteins", document.MoleculeGroupCount.ToString("N0", CultureInfo.CurrentCulture));
        AddLine("Peptides / molecules", document.MoleculeCount.ToString("N0", CultureInfo.CurrentCulture));
        AddLine("Precursors", document.MoleculeTransitionGroupCount.ToString("N0", CultureInfo.CurrentCulture));
        AddLine("Transitions", document.MoleculeTransitionCount.ToString("N0", CultureInfo.CurrentCulture));

        AddHeading("Settings");
        AddLine("Enzyme", settings.PeptideSettings.Enzyme.Name);
        AddLine("Background proteome", settings.PeptideSettings.BackgroundProteome.IsNone ? "None" : settings.PeptideSettings.BackgroundProteome.Name);
        var libraries = settings.PeptideSettings.Libraries.LibrarySpecs.Where(l => l != null).Select(l => l.Name).ToList();
        AddLine("Libraries", libraries.Count == 0 ? "None" : string.Join(", ", libraries));
        AddLine("Precursor charges", string.Join(", ", settings.TransitionSettings.Filter.PeptidePrecursorCharges.Select(c => c.ToString())));
        AddLine("Ion types", string.Join(", ", settings.TransitionSettings.Filter.PeptideIonTypes.Select(t => t.ToString())));

        AddHeading("Results");
        var replicates = settings.MeasuredResults?.Chromatograms.Select(c => c.Name).ToList() ?? new List<string>();
        AddLine("Replicates", replicates.Count == 0 ? "None" : replicates.Count.ToString(CultureInfo.CurrentCulture));
        foreach (var name in replicates.Take(50))
            AddLine(string.Empty, name);
        if (replicates.Count > 50)
            AddLine(string.Empty, "...");
    }

    private void AddHeading(string text)
    {
        _summary.Children.Add(new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 14, Margin = new Thickness(0, 10, 0, 2) });
    }

    private void AddLine(string name, string value)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(new TextBlock { Text = name, Width = 160, Foreground = Brushes.DimGray });
        line.Children.Add(new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap, MaxWidth = 700 });
        _summary.Children.Add(line);
    }

    private void ShowProperties(TargetNode? node)
    {
        _properties.Children.Clear();
        _properties.RowDefinitions.Clear();
        if (node == null)
            return;
        int row = 0;
        foreach (var (name, value) in node.Properties())
        {
            _properties.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = name, Foreground = Brushes.DimGray, Margin = new Thickness(0, 2, 12, 2) };
            var text = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2) };
            Grid.SetRow(label, row);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            _properties.Children.Add(label);
            _properties.Children.Add(text);
            ++row;
        }
    }
}

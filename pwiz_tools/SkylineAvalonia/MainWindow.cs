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
using Avalonia.Styling;
using Avalonia.Threading;
using Pwiz.Gui.Dialogs;
using Dock.Avalonia.Controls;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Ionic.Zip;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.ProteomeDatabase.Fasta;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Find;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Layout;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Lists;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.Skyline.Model.Serialization;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls.AuditLog;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Graphs;
using pwiz.SkylineAvalonia.Reports;
using pwiz.SkylineAvalonia.SettingsUI;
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
internal sealed partial class MainWindow : Window
{
    public const string AppName = "Skyline";

    /// <summary>The key shortcuts are held with: Ctrl, or Command on macOS.</summary>
    private static readonly KeyModifiers COMMAND_KEY = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    // The form id of the Find Results view: FindResultsForm:Find Results, as Skyline's
    private const string FIND_RESULTS_ID = "FindResultsForm:FindResults";

    private readonly TargetTree _tree = new();
    private readonly Menus.TargetsClipboard _targetsClipboard;

    /// <summary>The right-click menu of the Targets tree.</summary>
    internal TargetsContextMenu TargetsMenu { get; }
    internal Menus.TargetsClipboard TargetsClipboard => _targetsClipboard;

    internal TargetTree TargetTree => _tree;

    /// <summary>Asks the Tool Store which installed tools have updates.</summary>
    public void CheckForToolUpdates() => _toolsMenu.CheckForUpdates();

    private readonly StackPanel _summary = new() { Margin = new Thickness(12), Spacing = 4 };
    private readonly Grid _properties = new() { Margin = new Thickness(8), ColumnDefinitions = new ColumnDefinitions("Auto,*") };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 2) };
    private readonly DockPanel _toolbar = new() { Margin = new Thickness(6, 3), LastChildFill = false };
    private readonly DockPanel _statusBar = new() { Background = new SolidColorBrush(Color.FromRgb(240, 240, 240)) };
    private readonly TextBlock _counts = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 2) };
    private readonly ComboBox _replicates = new() { MinWidth = 180, IsEnabled = false };
    // The interfaces Skyline's mode button offers, in its order
    private static readonly (SrmDocument.DOCUMENT_TYPE Mode, string Text)[] UI_MODES =
    {
        (SrmDocument.DOCUMENT_TYPE.proteomic, "Proteomics interface"),
        (SrmDocument.DOCUMENT_TYPE.small_molecules, "Molecule interface"),
        (SrmDocument.DOCUMENT_TYPE.mixed, "Mixed interface"),
    };
    private readonly ComboBox _modeChooser = new() { MinWidth = 160, VerticalAlignment = VerticalAlignment.Center };
    private SrmDocument.DOCUMENT_TYPE _modeUI = SrmDocument.DOCUMENT_TYPE.proteomic;
    private bool _settingModeUI;
    private Menus.FileCommands _fileCommands = null!;
    private readonly MenuItem _groupComparisonsMenu = new() { Header = "_Group Comparisons" };
    private readonly MenuItem _listsMenu = new() { Header = "_Lists" };
    private readonly Factory _factory = new();
    private readonly IRootDock _dockLayout;
    private readonly DocumentDock _documents;
    private readonly ProportionalDock _layout;
    private readonly DockControl _dockControl;
    private readonly Document _summaryDocument;
    private readonly Dictionary<string, (IDockable Dockable, ILiveReport View)> _liveReports = new();
    private const string CHROMATOGRAM_GRAPH = "GraphChromatogram";
    // As SkylineWindow._listGraphChrom: the open chromatogram graphs, one to a replicate, the most recently shown last
    private readonly List<Document> _chromatogramGraphs = new();
    private readonly Menus.IntegrationMenu _integrationMenu;
    private readonly Menus.RefineMenu _refineMenu;
    private readonly MenuItem _chromatogramItem = new() { Header = "C_hromatogram", IsEnabled = false };
    private readonly MenuItem _chromatogramsMenu = new() { Header = "Chr_omatograms", IsEnabled = false };
    private bool _arrangingGraphs;
    private bool _shiftHeld;
    // Read by the JSON tool service on its own thread; replaced, never changed, on the UI thread
    private volatile LiveReportState? _state;
    private ResultsMemoryDocumentContainer? _documentContainer;
    private AllChromatogramsGraph? _importWindow;
    // True when the user hid the import window during the import under way
    private bool _importWindowHidden;
    private ImportProgressFreeze? _pendingImportFreeze;
    private readonly AvaloniaJsonRpcDispatcher _toolDispatcher;
    private readonly MainDocumentWindow _documentWindow;
    private readonly Menus.ToolsMenu _toolsMenu;
    private readonly MenuItem _undoItem = new() { Header = "_Undo" };
    private readonly MenuItem _redoItem = new() { Header = "_Redo" };
    private readonly MenuItem _peptideSettingsItem = new() { Header = "_Peptide Settings..." };
    private readonly MenuItem _modifyTargetItem = new() { Header = "_Modify Peptide..." };
    private const string UNDO_REDO_LIST_CLASS = "undoRedoList";
    private readonly SplitButton _undoButton =CreateUndoRedoButton("Undo", "Edit_Undo");
    private readonly SplitButton _redoButton = CreateUndoRedoButton("Redo", "Edit_Redo");
    private readonly DocumentHistory _history = new();
    // The user revision of the document as last opened or saved, which tells whether it has unsaved changes
    private int _savedRevisionIndex;
    private DocumentFormat _savedDocumentFormat = DocumentFormat.CURRENT;
    private bool _replacingTargets;
    private bool _settingReplicates;
    private bool _closeConfirmed;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public MainWindow(string? startupPath)
    {
        _integrationMenu = new Menus.IntegrationMenu(this);
        _toolsMenu = new Menus.ToolsMenu(this, () => _state, () => _shiftHeld);
        _refineMenu = new Menus.RefineMenu(this);
        _targetsClipboard = new Menus.TargetsClipboard(this, _tree);
        Title = AppName;
        Width = 1400;
        Height = 900;
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://SkylineAvalonia/Resources/Skyline_Release.ico")));

        _tree.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
            {
                DeleteSelectedTargets();
                e.Handled = true;
            }
            else if (e.KeyModifiers == COMMAND_KEY && e.Key is Key.X or Key.C or Key.V)
            {
                if (e.Key == Key.X)
                    _targetsClipboard.Cut();
                else if (e.Key == Key.C)
                    _targetsClipboard.Copy();
                else
                    _targetsClipboard.Paste();
                e.Handled = true;
            }
        };
        TargetsMenu = new TargetsContextMenu(this, _tree);
        TargetsMenu.Attach(_tree);
        _tree.NewTarget.GetDocument = () => Document;
        _tree.NewTarget.Entered += text => _ = AddNewTarget(text);
        _tree.Renamed += RenameTarget;
        _tree.Dropped += MoveTargets;
        _tree.GetTip = path => Document == null ? null : TargetTip.Create(Document, path, _tree.SelectedNode?.Path);
        ApplyTextZoom();
        _tree.SelectionChanged += (_, _) =>
        {
            if (_replacingTargets)
                return;
            ShowProperties(_tree.SelectedNode);
            if (_state != null)
                SetState(_state with { Selection = _tree.SelectedNodes.Select(node => node.Path).ToList() });
        };
        _replicates.SelectionChanged += (_, _) =>
        {
            if (!_settingReplicates && _state != null && _replicates.SelectedIndex >= 0)
            {
                SetState(_state with { ReplicateIndex = _replicates.SelectedIndex });
                if (_replicates.SelectedItem is string replicate)
                    ShowChromatogramGraphOf(replicate);
            }
        };

        var factory = _factory;
        var targets = _targetsTool = new Tool { Id = "SequenceTreeForm", Title = "Targets", Content = _tree, CanClose = false };
        var properties = _propertiesTool = new Tool { Id = "Properties", Title = "Properties", Content = new ScrollViewer { Content = _properties }, CanClose = false };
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
        var layout = _layout = new ProportionalDock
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
        var dockControl = _dockControl = new DockControl { Factory = factory, Layout = rootDock, InitializeFactory = true, InitializeLayout = true };
        factory.DockableClosed += (_, e) =>
        {
            foreach (var entry in _liveReports.Where(entry => ReferenceEquals(entry.Value.Dockable, e.Dockable)).ToList())
            {
                _liveReports.Remove(entry.Key);
                _summaryLabelLayouts.Remove(entry.Key);
                // A graph of a grid's rows stops following the grid
                (entry.Value.View as IDisposable)?.Dispose();
            }
            if (e.Dockable is Document document)
                _chromatogramGraphs.Remove(document);
            // The chromatogram graphs no longer mark the spectrum of a Library Match view that has closed
            if (_state != null)
                SetState(_state);
            if (e.Dockable != null)
                _layoutPassengers.Remove(e.Dockable);
        };
        // As SkylineWindow.ActiveDocumentChanged: a chromatogram graph brought forward chooses its replicate
        factory.FocusedDockableChanged += (_, e) =>
        {
            if (!_arrangingGraphs && e.Dockable is Document graph && _chromatogramGraphs.Contains(graph))
            {
                MoveToMostRecent(graph);
                int index = (_replicates.ItemsSource as IList<string>)?.IndexOf(graph.Title) ?? -1;
                if (index >= 0)
                    SelectReplicate(index);
            }
        };

        // The replicate chooser of Skyline's main toolbar: the replicate the grids show.
        var replicate = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        replicate.Children.Add(new TextBlock { Text = "Replicate:", VerticalAlignment = VerticalAlignment.Center });
        replicate.Children.Add(_replicates);
        // The interface chooser at the right end of Skyline's main toolbar
        _modeChooser.ItemsSource = UI_MODES.Select(mode => mode.Text).ToList();
        ToolTip.SetTip(_modeChooser, "User interface");
        if (Enum.TryParse(Settings.Default.UIMode, out SrmDocument.DOCUMENT_TYPE defaultModeUI) &&
            UI_MODES.Any(mode => mode.Mode == defaultModeUI))
        {
            _modeUI = defaultModeUI;
        }
        ShowModeUI();
        _modeChooser.SelectionChanged += (_, _) =>
        {
            if (!_settingModeUI && _modeChooser.SelectedIndex >= 0)
                SetModeUI(UI_MODES[_modeChooser.SelectedIndex].Mode);
        };
        var toolbar = _toolbar;
        DockPanel.SetDock(_modeChooser, PanelDock.Right);
        toolbar.Children.Add(_modeChooser);
        // The Undo and Redo buttons of Skyline's main toolbar, each with the list of changes it steps through,
        // as wide as the longest of them
        Styles.Add(new Style(x => x.OfType<MenuFlyoutPresenter>().Class(UNDO_REDO_LIST_CLASS))
        {
            Setters = { new Setter(MaxWidthProperty, double.PositiveInfinity) }
        });
        _undoButton.Click += (_, _) => UndoRedo(-1);
        _redoButton.Click += (_, _) => UndoRedo(1);
        var undoRedo = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(0, 0, 12, 0) };
        undoRedo.Children.Add(_undoButton);
        undoRedo.Children.Add(_redoButton);
        toolbar.Children.Add(undoRedo);
        toolbar.Children.Add(replicate);

        var statusBar = _statusBar;
        DockPanel.SetDock(_counts, PanelDock.Right);
        statusBar.Children.Add(_counts);
        statusBar.Children.Add(_status);

        var root = new DockPanel();
        var menu = MainMenu = CreateMenu();
        new SystemMenuBar(this, menu).Attach();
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
        // Shift+F3 finds backwards, as SkylineWindow.ProcessCmdKey, with no menu item of its own
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F3 && e.KeyModifiers == KeyModifiers.Shift)
            {
                FindNext(true);
                e.Handled = true;
            }
        };
        // Ctrl+Up and Ctrl+Down, View > Chromatograms > Previous and Next Replicate, show the replicate before and
        // after the one shown, as in SkylineWindow, before the control with the keyboard scrolls for them
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != COMMAND_KEY || e.Key != Key.Up && e.Key != Key.Down || e.Source is TextBox)
                return;
            StepReplicate(e.Key == Key.Up ? -1 : 1);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Whether Shift is held, which Avalonia gives only with an event: the Tools menu shows the tools a
        // tool.json hides while it is, as SkylineWindow.PopulateToolsMenu reads ModifierKeys
        AddHandler(KeyDownEvent, (_, e) => _shiftHeld = e.Key is Key.LeftShift or Key.RightShift || e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                   Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        AddHandler(KeyUpEvent, (_, e) => _shiftHeld = e.Key is not (Key.LeftShift or Key.RightShift) && e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                   Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        AddHandler(PointerPressedEvent, (_, e) => _shiftHeld = e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                   Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        Deactivated += (_, _) => _shiftHeld = false;

        // The JSON pipe external tools and the AI Connector talk to. Skyline names it, and the pipe of
        // its older tool service, after this GUID, which tools get as $(SkylineConnection).
        ProgramContext.MainToolServiceName ??= Guid.NewGuid().ToString();
        _documentWindow = new MainDocumentWindow(this);
        BackgroundJobs.GetProgressMonitor = () => new StatusBarProgressMonitor(this);
        _toolDispatcher = new AvaloniaJsonRpcDispatcher(this, ProgramContext.MainToolServiceName);
        _toolDispatcher.Start();
        if (Settings.Default.EnableMcpAutoConnect)
            _toolDispatcher.WriteConnectionInfo();
        Closed += (_, _) => _closed.TrySetResult();
        Closed += (_, _) => _toolDispatcher.Shutdown();
        if (startupPath != null)
            Opened += async (_, _) => await OpenAsync(startupPath);
        Closed += (_, _) => _documentContainer?.Dispose();
        // Views still open let go of what they use, as the file the Full Scan window reads
        Closed += (_, _) =>
        {
            foreach (var view in _liveReports.Values.Select(entry => entry.View).OfType<IDisposable>())
                view.Dispose();
        };
        // Keeps the choices made in the graphs' menus for the next session, as Skyline does, though not a test's
        Closed += (_, _) =>
        {
            if (!ProgramContext.FunctionalTest)
                Settings.Default.Save();
        };
    }

    /// <summary>Completes when the window has closed.</summary>
    public Task ClosedTask => _closed.Task;

    /// <summary>The window as Skyline's data binding sees it. UI thread only.</summary>
    public MainDocumentWindow DocumentWindow => _documentWindow;

    /// <summary>Closes the window without offering to save changes. UI thread only.</summary>
    public void CloseDiscardingChanges()
    {
        _closeConfirmed = true;
        Close();
    }

    /// <summary>The open document with the selection and replicate, or null; safe to read on any thread.</summary>
    public LiveReportState? State => _state;

    /// <summary>Asks for the files to open and save to. UI thread only.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    /// <summary>The menu bar. UI thread only.</summary>
    public Menu MainMenu { get; }

    /// <summary>The docked panels and the windows floating from this one. UI thread only.</summary>
    public IRootDock DockLayout => _dockLayout;

    /// <summary>The text of the selected node in the Targets tree. UI thread only.</summary>
    public string? SelectedNodeText => _tree.SelectedNode?.Text;

    /// <summary>The paths of the nodes selected in the Targets tree. UI thread only.</summary>
    public IList<IdentityPath> SelectedPaths => _tree.SelectedNodes.Select(node => node.Path).ToList();

    /// <summary>Selects these nodes of the Targets tree, the first as the one the properties show. UI thread only.</summary>
    public void Select(IReadOnlyList<IdentityPath> paths)
    {
        var nodes = paths.Select(_tree.Reveal).OfType<TargetNode>().ToList();
        _tree.Select(nodes);
        if (_state != null)
            SetState(_state with { Selection = nodes.Select(node => node.Path).ToList() });
    }

    /// <summary>
    /// The interface the window shows: for proteomics, for molecules, or for both. It is the one chosen in the
    /// toolbar, until a document is shown that the interface chosen is not for. UI thread only.
    /// </summary>
    public SrmDocument.DOCUMENT_TYPE ModeUI => _modeUI;

    /// <summary>
    /// Chooses the interface, as Skyline's mode button does, and keeps the choice for the next session. An
    /// interface the open document is not for, as the proteomics one for a document with molecules, is refused
    /// with a message. UI thread only.
    /// </summary>
    public void SetModeUI(SrmDocument.DOCUMENT_TYPE mode)
    {
        if (UI_MODES.All(uiMode => uiMode.Mode != mode))
            throw new ArgumentException("The interface is proteomic, small_molecules or mixed.");
        string? refusal = mode == SrmDocument.DOCUMENT_TYPE.small_molecules && Document is { HasPeptides: true }
            ? UtilResources.ModeUIAwareFormHelper_EnableNeededButtonsForModeUI_Cannot_switch_to_molecule_interface_because_the_current_document_contains_proteomics_data_
            : mode == SrmDocument.DOCUMENT_TYPE.proteomic && Document is { HasSmallMolecules: true }
                ? UtilResources.ModeUIAwareFormHelper_EnableNeededButtonsForModeUI_Cannot_switch_to_proteomics_interface_because_the_current_document_contains_small_molecules_data_
                : null;
        if (refusal != null)
        {
            ShowModeUI();
            _ = MessageDialog.ShowAsync(this, refusal, AppName);
            return;
        }
        _modeUI = mode;
        Settings.Default.UIMode = mode.ToString();
        ShowModeUI();
        if (_state != null)
            SetState(_state);
    }

    /// <summary>View > User Interface, which chooses as the button at the end of the toolbar does.</summary>
    private MenuItem CreateUserInterfaceMenu()
    {
        var userInterface = new MenuItem { Header = "U_ser Interface" };
        var items = new[]
        {
            (Mode: SrmDocument.DOCUMENT_TYPE.proteomic, Header: "_Proteomics"),
            (Mode: SrmDocument.DOCUMENT_TYPE.small_molecules, Header: "_Molecule"),
            (Mode: SrmDocument.DOCUMENT_TYPE.mixed, Header: "Mi_xed")
        }.Select(choice =>
        {
            var item = new MenuItem { Header = choice.Header, ToggleType = MenuItemToggleType.Radio };
            item.Click += (_, _) => SetModeUI(choice.Mode);
            return (choice.Mode, Item: item);
        }).ToList();
        foreach (var (_, item) in items)
            userInterface.Items.Add(item);
        userInterface.SubmenuOpened += (_, _) =>
        {
            foreach (var (mode, item) in items)
                item.IsChecked = mode == _modeUI;
        };
        return userInterface;
    }

    private void ShowModeUI()
    {
        // As SkylineWindow, whose menu names the settings for the targets of the interface
        _modifyTargetItem.Header = _modeUI == SrmDocument.DOCUMENT_TYPE.small_molecules ? "_Modify Molecule..." : "_Modify Peptide...";
        _peptideSettingsItem.Header = _modeUI == SrmDocument.DOCUMENT_TYPE.small_molecules
            ? "_Molecule Settings..."
            : "_Peptide Settings...";
        _settingModeUI = true;
        try
        {
            _modeChooser.SelectedIndex = Array.FindIndex(UI_MODES, mode => mode.Mode == _modeUI);
        }
        finally
        {
            _settingModeUI = false;
        }
    }

    // As SkylineWindow: a document with targets the interface is not for changes the interface, to the kind of
    // the document when it is opened, or when the interface is for one kind only
    private void UpdateModeUI(SrmDocument document, bool opening)
    {
        var documentType = document.DocumentType;
        if (_modeUI == documentType || documentType == SrmDocument.DOCUMENT_TYPE.none ||
            _modeUI == SrmDocument.DOCUMENT_TYPE.mixed && !opening)
        {
            return;
        }
        _modeUI = documentType;
        ShowModeUI();
    }

    /// <summary>Chooses the replicate in the toolbar, which the grids follow. UI thread only.</summary>
    public void SelectReplicate(int index)
    {
        _replicates.SelectedIndex = index;
    }

    private Menu CreateMenu()
    {
        var newDocument = CommandItem("_New", new KeyGesture(Key.N, COMMAND_KEY), async () => await NewDocumentAsync());
        var open = CommandItem("_Open...", new KeyGesture(Key.O, COMMAND_KEY), async () => await OpenWithDialogAsync());
        var save = CommandItem("_Save", new KeyGesture(Key.S, COMMAND_KEY), async () => await SaveAsync());
        var saveAs = CommandItem("Save _As...", new KeyGesture(Key.S, COMMAND_KEY | KeyModifiers.Shift),
                                 async () => await SaveAsAsync());
        var exit = new MenuItem { Header = "E_xit" };
        exit.Click += (_, _) => Close();
        var file = new MenuItem { Header = "_File" };
        var start = new MenuItem { Header = "S_tart..." };
        start.Click += async (_, _) => await ShowStartPage();
        file.Items.Add(start);
        file.Items.Add(newDocument);
        file.Items.Add(open);
        var shareCommands = new Menus.ShareCommands(this);
        var panoramaCommands = new Menus.PanoramaCommands(this, shareCommands);
        file.Items.Add(panoramaCommands.OpenItem());
        // As SkylineWindow.openContainingFolderMenuItem_Click: Explorer opens the saved document's folder with it selected
        var openContainingFolder = new MenuItem { Header = "Open _containing folder" };
        openContainingFolder.Click += (_, _) =>
        {
            if (DocumentFilePath is { } documentPath)
                System.Diagnostics.Process.Start(@"explorer.exe", string.Format(@"/select, ""{0}""", documentPath));
        };
        file.SubmenuOpened += (_, _) => openContainingFolder.IsEnabled = DocumentFilePath != null && OperatingSystem.IsWindows();
        file.Items.Add(openContainingFolder);
        file.Items.Add(new Separator());
        file.Items.Add(save);
        file.Items.Add(saveAs);
        file.Items.Add(shareCommands.ShareItem());
        file.Items.Add(panoramaCommands.UploadItem());
        file.Items.Add(new Separator());
        var runPeptideSearch = new MenuItem { Header = "_Run Peptide Search..." };
        runPeptideSearch.Click += (_, _) => ShowRunPeptideSearchDlg();
        var search = new MenuItem { Header = "Searc_h" };
        search.Items.Add(runPeptideSearch);
        var diannSearch = new MenuItem { Header = "_DIA-NN Search..." };
        diannSearch.Click += (_, _) => ShowRunPeptideSearchDlg(directDiaSearchEngine: SearchEngine.DIANN);
        search.Items.Add(diannSearch);
        var encyclopeDiaSearch = new MenuItem { Header = "_EncyclopeDIA Search..." };
        encyclopeDiaSearch.Click += (_, _) => ShowEncyclopeDiaSearchDlg();
        search.Items.Add(encyclopeDiaSearch);
        var featureDetection = new MenuItem { Header = "_Feature Detection..." };
        featureDetection.Click += (_, _) => ShowRunPeptideSearchDlg(isFeatureDetection: true);
        search.Items.Add(featureDetection);
        file.Items.Add(search);
        var importResults = new MenuItem { Header = "_Results..." };
        importResults.Click += (_, _) => ImportResults();
        var import = new MenuItem { Header = "_Import" };
        import.Items.Add(importResults);
        var importPeakBoundaries = new MenuItem { Header = "Peak _Boundaries..." };
        importPeakBoundaries.Click += async (_, _) => await ImportPeakBoundariesAsync();
        import.Items.Add(importPeakBoundaries);
        var importPeptideSearch = new MenuItem { Header = "_Peptide Search..." };
        importPeptideSearch.Click += (_, _) => ShowImportPeptideSearchDlg(FileUI.PeptideSearchWizardDlg.Workflow.dda);
        import.Items.Add(importPeptideSearch);
        var importFasta = new MenuItem { Header = "_FASTA..." };
        importFasta.Click += async (_, _) => await ImportFastaAsync();
        import.Items.Add(importFasta);
        var fileCommands = _fileCommands = new Menus.FileCommands(this);
        import.Items.Add(fileCommands.ImportAssayLibraryItem());
        import.Items.Add(fileCommands.ImportTransitionListItem());
        import.Items.Add(fileCommands.ImportDocumentItem());
        import.Items.Add(fileCommands.ImportAnnotationsItem());
        import.Items.Add(fileCommands.ImportLayoutItem());
        file.Items.Add(import);
        var exportReport = new MenuItem { Header = "_Report..." };
        exportReport.Click += (_, _) => ShowExportReportDialog();
        var export = new MenuItem { Header = "_Export" };
        var exportTransitionList = new MenuItem { Header = "_Transition List..." };
        exportTransitionList.Click += (_, _) => ShowExportMethodDlg(ExportFileType.List);
        export.Items.Add(exportTransitionList);
        var exportIsolationList = new MenuItem { Header = "_Isolation List..." };
        exportIsolationList.Click += (_, _) => ShowExportIsolationListDlg();
        export.Items.Add(exportIsolationList);
        var exportMethod = new MenuItem { Header = "_Method..." };
        exportMethod.Click += (_, _) => ShowExportMethodDlg(ExportFileType.Method);
        export.Items.Add(exportMethod);
        export.Items.Add(exportReport);
        export.Items.Add(fileCommands.ExportChromatogramsItem());
        var exportMProphetFeatures = new MenuItem { Header = "m_Prophet Features..." };
        exportMProphetFeatures.Click += (_, _) => ShowMProphetFeaturesDialog();
        export.Items.Add(exportMProphetFeatures);
        export.Items.Add(fileCommands.ExportAnnotationsItem());
        export.Items.Add(fileCommands.ExportLayoutItem());
        file.Items.Add(export);
        file.Items.Add(new Separator());
        var recentFilesSeparator = new Separator();
        file.Items.Add(recentFilesSeparator);
        file.Items.Add(exit);
        file.SubmenuOpened += (_, _) => FillRecentFiles(file, recentFilesSeparator);
        FillRecentFiles(file, recentFilesSeparator);

        _undoItem.InputGesture = new KeyGesture(Key.Z, COMMAND_KEY);
        _undoItem.Click += (_, _) => UndoRedo(-1);
        HotKeyManager.SetHotKey(_undoItem, _undoItem.InputGesture);
        _redoItem.InputGesture = new KeyGesture(Key.Y, COMMAND_KEY);
        _redoItem.Click += (_, _) => UndoRedo(1);
        HotKeyManager.SetHotKey(_redoItem, _redoItem.InputGesture);
        var edit = new MenuItem { Header = "_Edit" };
        edit.Items.Add(_undoItem);
        edit.Items.Add(_redoItem);
        edit.Items.Add(new Separator());
        // As Skyline's: these keys cut, copy, paste and delete in the Targets tree only, where they do not take a
        // key from a text box
        var cut = new MenuItem { Header = "Cu_t", InputGesture = new KeyGesture(Key.X, COMMAND_KEY) };
        cut.Click += (_, _) => _targetsClipboard.Cut();
        edit.Items.Add(cut);
        var copy = new MenuItem { Header = "_Copy", InputGesture = new KeyGesture(Key.C, COMMAND_KEY) };
        copy.Click += (_, _) => _targetsClipboard.Copy();
        edit.Items.Add(copy);
        var paste = new MenuItem { Header = "_Paste", InputGesture = new KeyGesture(Key.V, COMMAND_KEY) };
        paste.Click += (_, _) => _targetsClipboard.Paste();
        edit.Items.Add(paste);
        var delete = new MenuItem { Header = "_Delete", InputGesture = new KeyGesture(Key.Delete) };
        delete.Click += (_, _) => DeleteSelectedTargets();
        edit.Items.Add(delete);
        edit.Items.Add(new Separator());
        // As EditMenu's setStandardTypeMenuItem, filled for the selection when it opens
        var setStandardType = new MenuItem { Header = "Set Standard T_ype" };
        setStandardType.Items.Add(new MenuItem { Header = "None" });
        setStandardType.SubmenuOpened += (_, _) => TargetsMenu.FillStandardTypeMenu(setStandardType);
        edit.Items.Add(setStandardType);
        _modifyTargetItem.Click += async (_, _) => await ModifySelected();
        edit.Items.Add(_modifyTargetItem);
        edit.Items.Add(CommandItem("Uni_que Peptides...", null, () => _ = ShowUniquePeptidesDlg()));
        edit.Items.Add(CommandItem("Edit Spectrum Fi_lter...", null, () => EditUI.EditSpectrumFilterDlg.EditSpectrumFilter(this)));
        edit.Items.Add(new Separator());
        edit.Items.Add(_integrationMenu.CreateMenu());
        var insert = new MenuItem { Header = "_Insert" };
        var insertProteins = new MenuItem { Header = "Pr_oteins..." };
        insertProteins.Click += (_, _) => ShowPasteDlg(EditUI.PasteDlg.TABS.ProteinList);
        insert.Items.Add(insertProteins);
        var insertPeptides = new MenuItem { Header = "_Peptides..." };
        insertPeptides.Click += (_, _) => ShowPasteDlg(EditUI.PasteDlg.TABS.PeptideList);
        insert.Items.Add(insertPeptides);
        var insertTransitionList = new MenuItem { Header = "_Transition List..." };
        insertTransitionList.Click += (_, _) => ShowInsertTransitionListDlg();
        insert.Items.Add(insertTransitionList);
        edit.Items.Add(insert);
        edit.Items.Add(new Separator());
        // As Skyline's: Ctrl+A selects all in a text box that has the focus, the menu item every node in the tree
        edit.Items.Add(CommandItem("Select _All", null, () => _tree.SelectAll()));
        edit.Items.Add(new Separator());
        edit.Items.Add(CommandItem("_Find...", new KeyGesture(Key.F, COMMAND_KEY), ShowFindNodeDlg));
        edit.Items.Add(CommandItem("Find _Next", new KeyGesture(Key.F3), () => FindNext(false)));
        edit.Items.Add(new Separator());
        edit.Items.Add(CommandItem("_Edit Note", null, EditNote));
        edit.Items.Add(new Separator());
        edit.Items.Add(CommandItem("Manage Re_sults...", new KeyGesture(Key.R, COMMAND_KEY), ShowManageResultsDlg));
        edit.Items.Add(new Separator());
        edit.Items.Add(CreateExpandAllMenu());
        edit.Items.Add(CreateCollapseAllMenu());
        UpdateUndoRedoItems();

        var view = new MenuItem { Header = "_View" };
        view.Items.Add(LiveReportItem("_Files", FILES_TREE_ID, "Files", () => new Controls.FilesTreeView(this)));
        view.Items.Add(CreateProteinsDisplayMenu());
        view.Items.Add(CreateTextZoomMenu());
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
        massErrors.Items.Add(LiveReportItem("_2D Histogram", "GraphSummary:MassErrorHistogram2D",
                                            "Mass Errors - 2D Histogram", () => new MassErrorHistogram2DView()));
        view.Items.Add(massErrors);
        var detections = new MenuItem { Header = "_Detections" };
        detections.Items.Add(LiveReportItem("_Replicate Comparison", "GraphSummary:DetectionsReplicate",
                                            "Detections - Replicate Comparison", () => new DetectionsReplicateView()));
        detections.Items.Add(LiveReportItem("_Histogram", "GraphSummary:DetectionsHistogram",
                                            "Detections - Histogram", () => new DetectionsHistogramView()));
        view.Items.Add(detections);
        // Titled with its peptide, which makes its form id Skyline's: CalibrationForm:Calibration Curve: <peptide>
        view.Items.Add(LiveReportItem("Calibration Curve", "CalibrationForm:CalibrationCurve", "Calibration Curve",
                                      () => new CalibrationCurveView()));
        // As Skyline's View > Libraries > Library Explorer
        var libraries = new MenuItem { Header = "_Libraries" };
        var libraryExplorer = new MenuItem { Header = "Library _Explorer" };
        libraryExplorer.Click += (_, _) => SettingsUI.ViewLibraryDlg.ShowFor(this);
        libraries.Items.Add(libraryExplorer);
        new Menus.SpectrumIonMenu(() => Document, RefreshViews).AddTo(libraries);
        view.Items.Add(libraries);
        view.Items.Add(LiveReportItem("_Library Match", "GraphSpectrum:LibraryMatch", "Library Match",
                                      () => new GraphSpectrum()));
        // The chromatogram graph of the replicate chosen in the toolbar, which WinForms Skyline shows for every
        // replicate once the document has results
        _chromatogramItem.Click += (_, _) =>
        {
            if (_replicates.SelectedItem is string replicate)
                ShowChromatogramGraph(replicate);
        };
        view.Items.Add(_chromatogramItem);
        view.Items.Add(CreateChromatogramsMenu());
        view.Items.Add(CreateTransitionsMenu());
        view.Items.Add(CreateTransformMenu());
        view.Items.Add(CreateAutoZoomMenu());
        view.Items.Add(new Separator());
        view.Items.Add(CreateArrangeGraphsMenu());
        // As ViewMenu's toolBarToolStripMenuItem and statusToolStripMenuItem, which save Skyline's own settings
        view.Items.Add(new Separator());
        var showToolBar = new MenuItem { Header = "Tool _Bar", ToggleType = MenuItemToggleType.CheckBox };
        showToolBar.Click += (_, _) => ShowToolBar(!_toolbar.IsVisible);
        var showStatusBar = new MenuItem { Header = "Stat_us Bar", ToggleType = MenuItemToggleType.CheckBox };
        showStatusBar.Click += (_, _) => ShowStatusBar(!_statusBar.IsVisible);
        view.SubmenuOpened += (_, _) =>
        {
            showToolBar.IsChecked = _toolbar.IsVisible;
            showStatusBar.IsChecked = _statusBar.IsVisible;
        };
        view.Items.Add(CreateUserInterfaceMenu());
        view.Items.Add(new Separator());
        view.Items.Add(showToolBar);
        view.Items.Add(showStatusBar);

        var menu = new Menu();
        menu.Items.Add(file);
        menu.Items.Add(edit);
        menu.Items.Add(_refineMenu.CreateMenu());
        menu.Items.Add(view);
        _peptideSettingsItem.Click += (_, _) => ShowPeptideSettingsUI();
        var documentSettings = new MenuItem { Header = "_Document Settings..." };
        documentSettings.Click += (_, _) => ShowDocumentSettingsDialog();
        var settings = new MenuItem { Header = "_Settings" };
        new Menus.SettingsMenu(this).AddTo(settings);
        settings.Items.Add(_peptideSettingsItem);
        var transitionSettings = new MenuItem { Header = "_Transition Settings..." };
        transitionSettings.Click += (_, _) => ShowTransitionSettingsUI();
        settings.Items.Add(transitionSettings);
        settings.Items.Add(documentSettings);
        settings.Items.Add(new Separator());
        var integrateAll = new MenuItem { Header = "I_ntegrate All", ToggleType = MenuItemToggleType.CheckBox };
        integrateAll.Click += (_, _) => SetIntegrateAll(!IsIntegrateAll);
        settings.SubmenuOpened += (_, _) => integrateAll.IsChecked = IsIntegrateAll;
        settings.Items.Add(integrateAll);
        menu.Items.Add(settings);
        menu.Items.Add(_toolsMenu.CreateMenu(LiveReportItem("_Immediate Window", IMMEDIATE_WINDOW_ID, "Immediate Window",
            _toolsMenu.CreateImmediateWindow)));
        menu.Items.Add(new Menus.HelpMenu(this).CreateMenu());
        return menu;
    }

    // As SkylineWindow.StoreNewSettings: new documents start with the settings last chosen
    private void StoreNewSettings()
    {
        if (Document?.Settings is not { } settings)
            return;
        Settings.Default.SrmSettingsList = Settings.Default.SrmSettingsList.StoreCurrent(ref settings);
    }

    // Settings a user has changed are no longer those saved by their name
    private static SrmDocument WithDefaultName(SrmDocument document, SrmDocument changed)
    {
        return ReferenceEquals(document, changed) || changed.Settings.Name == SrmSettingsList.DefaultName ? changed
            : changed.ChangeSettings((SrmSettings) changed.Settings.ChangeName(SrmSettingsList.DefaultName));
    }

    private bool IsIntegrateAll => Document?.Settings.TransitionSettings.Integration.IsIntegrateAll ?? false;

    /// <summary>
    /// Settings > Integrate All, as SkylineWindow.SetIntegrateAll: whether every transition of a precursor is
    /// integrated over its peak, even where it has no peak of its own.
    /// </summary>
    private void SetIntegrateAll(bool integrateAll)
    {
        if (Document == null || integrateAll == IsIntegrateAll)
            return;
        _documentWindow.ModifyDocument(integrateAll ? "Set integrate all" : "Clear integrate all",
            doc => doc.ChangeSettings(pwiz.Skyline.Model.DocSettings.Extensions.SettingsExtensions.ChangeTransitionIntegration(
                doc.Settings, i => i.ChangeIntegrateAll(integrateAll))),
            pwiz.Skyline.Model.AuditLog.AuditLogEntry.SettingsLogFunction);
    }

    /// <summary>
    /// Settings > Document Settings: chooses the document's annotations, lists, result file rules and
    /// reports, and on OK changes the document, logged as Skyline logs a change of its settings.
    /// </summary>
    private void ShowDocumentSettingsDialog()
    {
        if (Document is not { } document)
        {
            _status.Text = "Open a Skyline document with File > Open.";
            return;
        }
        var dlg = new SettingsUI.DocumentSettingsDlg(document);
        dlg.ShowDialog<bool>(this).ContinueWith(task =>
        {
            if (!task.Result || Document == null)
                return;
            try
            {
                _documentWindow.ModifyDocument("Change document settings", dlg.ChangeDocument,
                    pwiz.Skyline.Model.AuditLog.AuditLogEntry.SettingsLogFunction);
                StoreNewSettings();
            }
            catch (Exception e)
            {
                _status.Text = "Failed to change the document settings: " + e.Message;
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Settings > Transition Settings, as SkylineWindow.ShowTransitionSettingsUI: on OK the document takes the
    /// settings chosen, logged as Skyline logs a change of its settings.
    /// </summary>
    private void ShowTransitionSettingsUI()
    {
        if (Document is not { } document)
        {
            _status.Text = "Open a Skyline document with File > Open.";
            return;
        }
        var dlg = new SettingsUI.TransitionSettingsUI(document, ModeUI, documentFilePath: DocumentFilePath) { FileDialogs = FileDialogs };
        dlg.ShowDialog<pwiz.Skyline.Model.DocSettings.TransitionSettings?>(this).ContinueWith(task =>
        {
            var transitionSettings = task.Result;
            if (transitionSettings == null || Document == null)
                return;
            try
            {
                _documentWindow.ModifyDocument("Changing transition settings",
                    doc => WithDefaultName(doc, SettingsUI.TransitionSettingsUI.ChangeDocument(doc, transitionSettings)),
                    pwiz.Skyline.Model.AuditLog.AuditLogEntry.SettingsLogFunction);
                StoreNewSettings();
            }
            catch (Exception e)
            {
                _status.Text = "Failed to change the transition settings: " + e.Message;
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Edit > Insert > Proteins or Peptides, as SkylineWindow.ShowPasteProteinsDlg and ShowPastePeptidesDlg:
    /// on Insert the proteins or peptides listed go into the document, as one change, and the first protein,
    /// or the protein or peptide list the peptides went into, is selected.
    /// </summary>
    public void ShowPasteDlg(EditUI.PasteDlg.TABS tab)
    {
        if (Document == null)
            CreateNewDocument();
        if (Document is not { } document)
            return;
        var selectedPath = _documentWindow.SelectedPath;
        var dlg = new EditUI.PasteDlg(document, selectedPath, tab);
        dlg.ShowDialog<object?>(this).ContinueWith(task =>
        {
            if (task.Result == null || Document == null)
                return;
            var gridText = dlg.GridText;
            try
            {
                switch (task.Result)
                {
                    case ProteinListInserter proteinInserter:
                        var names = proteinInserter.Names.ToList();
                        _documentWindow.ModifyDocument("Insert protein list",
                            doc => proteinInserter.AddProteins(doc, ref selectedPath) ??
                                   throw new InvalidOperationException("The proteins could not be added to the document."),
                            docPair => pwiz.Skyline.Model.AuditLog.AuditLogEntry.CreateCountChangeEntry(
                                pwiz.Skyline.Model.AuditLog.MessageType.inserted_protein,
                                pwiz.Skyline.Model.AuditLog.MessageType.inserted_proteins, docPair.NewDocumentType, names, names.Count).ChangeExtraInfo(gridText));
                        break;
                    case PeptideListInserter peptideInserter:
                        var sequences = peptideInserter.Sequences.ToList();
                        _documentWindow.ModifyDocument("Insert peptide list",
                            doc => peptideInserter.AddPeptides(doc, false, ref selectedPath) ??
                                   throw new InvalidOperationException("The peptides could not be added to the document."),
                            docPair => pwiz.Skyline.Model.AuditLog.AuditLogEntry.CreateCountChangeEntry(
                                pwiz.Skyline.Model.AuditLog.MessageType.inserted_peptide,
                                pwiz.Skyline.Model.AuditLog.MessageType.inserted_peptides, docPair.NewDocumentType, sequences, sequences.Count).ChangeExtraInfo(gridText));
                        break;
                }
                if (selectedPath != null)
                    _documentWindow.SelectedPath = selectedPath;
            }
            catch (Exception e)
            {
                _status.Text = "Failed to insert the list: " + e.Message;
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// File > Export > Transition List and Method, as SkylineWindow.ShowExportMethodDialog.
    /// </summary>
    private void ShowExportMethodDlg(ExportFileType fileType)
    {
        if (Document is not { } document || document.MoleculeTransitionCount == 0)
        {
            _ = MessageDialog.ShowAsync(this, "The document must contain targets for which to export a method.", AppName);
            return;
        }
        _ = new FileUI.ExportMethodDlg(this, document, fileType).ShowDialog<bool>(this);
    }

    /// <summary>
    /// File > Export > Isolation List, as SkylineWindow.exportIsolationListMenuItem_Click: there must be targets or
    /// an isolation scheme of prespecified windows.
    /// </summary>
    private void ShowExportIsolationListDlg()
    {
        if (Document is not { } document)
            return;
        var isolationScheme = document.Settings.TransitionSettings.FullScan.IsolationScheme;
        if (document.MoleculeCount == 0 && (isolationScheme == null || isolationScheme.FromResults))
        {
            _ = MessageDialog.ShowAsync(this, "There is no isolation list data to export.", AppName);
            return;
        }
        _ = new FileUI.ExportMethodDlg(this, document, ExportFileType.IsolationList).ShowDialog<bool>(this);
    }

    /// <summary>
    /// Settings > Peptide Settings, as SkylineWindow.ShowPeptideSettingsUI: on OK the document takes the
    /// settings chosen, logged as Skyline logs a change of its settings.
    /// </summary>
    private void ShowPeptideSettingsUI()
    {
        if (Document is not { } document)
        {
            _status.Text = "Open a Skyline document with File > Open.";
            return;
        }
        var dlg = new SettingsUI.PeptideSettingsUI(document, ModeUI) { FileDialogs = FileDialogs, DocumentContainer = DocumentContainer, MainWindow = this };
        dlg.ShowDialog<pwiz.Skyline.Model.DocSettings.PeptideSettings?>(this).ContinueWith(task =>
        {
            var peptideSettings = task.Result;
            if (Document == null)
                return;
            var oldStandard = pwiz.Skyline.Model.Irt.RCalcIrt.IrtPeptides(Document).ToHashSet();
            if (peptideSettings != null)
                ChangePeptideSettings(peptideSettings);
            if (dlg.ExploreLibraryName != null)
                SettingsUI.ViewLibraryDlg.ShowFor(this, dlg.ExploreLibraryName);
            if (peptideSettings != null)
                _ = SettingsUI.AddIrtStandardsToDocumentDlg.OfferStandards(this, oldStandard, _fileCommands.FindSpectralLibrary);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ChangePeptideSettings(pwiz.Skyline.Model.DocSettings.PeptideSettings peptideSettings)
    {
        try
        {
            _documentWindow.ModifyDocument("Changing peptide settings",
                doc => WithDefaultName(doc, SettingsUI.PeptideSettingsUI.ChangeDocument(doc, peptideSettings)),
                pwiz.Skyline.Model.AuditLog.AuditLogEntry.SettingsLogFunction);
            StoreNewSettings();
        }
        catch (Exception e)
        {
            _status.Text = "Failed to change the peptide settings: " + e.Message;
        }
    }

    /// <summary>
    /// View > Live Reports > Group Comparisons > Add..., as SkylineWindow.AddGroupComparison: the group
    /// comparison defined is added to the user's and the document's.
    /// </summary>
    private void AddGroupComparison()
    {
        if (Document is not { } document)
        {
            _status.Text = "Open a Skyline document with File > Open.";
            return;
        }
        var dlg = new Controls.GroupComparison.EditGroupComparisonDlg(document, GroupComparisonDef.EMPTY,
            Settings.Default.GroupComparisonDefList);
        dlg.ShowDialog<GroupComparisonDef?>(this).ContinueWith(task =>
        {
            var def = task.Result;
            if (def == null || Document == null)
                return;
            try
            {
                Settings.Default.GroupComparisonDefList = Settings.Default.GroupComparisonDefList.ChangeAdd(def);
                _documentWindow.ModifyDocument("Add Fold Change",
                    doc => doc.ChangeSettings(doc.Settings.ChangeDataSettings(doc.Settings.DataSettings.AddGroupComparisonDef(def))),
                    pwiz.Skyline.Model.AuditLog.AuditLogEntry.SettingsLogFunction);
            }
            catch (Exception e)
            {
                _status.Text = "Failed to add the group comparison: " + e.Message;
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>As SkylineWindow.ShowGroupComparisonWindow: the grid of a group comparison's fold changes. UI thread only.</summary>
    public void ShowGroupComparisonWindow(string name)
    {
        ShowLiveReport("FoldChangeGrid:" + name, name + ":Grid", () => new GroupComparisonView(name));
    }

    /// <summary>As FoldChangeGrid.ShowGraph: the bar graph of a group comparison grid's rows, beside it.</summary>
    private void ShowFoldChangeBarGraph(GroupComparisonView grid)
    {
        string name = grid.GroupComparisonName;
        ShowFoldChangeGraph(grid, "FoldChangeBarGraph:" + name, name + ":Bar Graph", () => new FoldChangeBarGraph(grid));
    }

    /// <summary>As FoldChangeGrid.ShowVolcanoPlot: the group comparison's volcano plot, beside its grid.</summary>
    private void ShowFoldChangeVolcanoPlot(GroupComparisonView grid)
    {
        string name = grid.GroupComparisonName;
        ShowFoldChangeGraph(grid, "FoldChangeVolcanoPlot:" + name, name + ":Volcano Plot", () => new FoldChangeVolcanoPlot(grid));
    }

    private void ShowFoldChangeGraph(GroupComparisonView grid, string id, string title, Func<ILiveReport> createView)
    {
        bool isNew = !_liveReports.ContainsKey(id);
        ShowLiveReport(id, title, createView);
        // A new graph goes in a pane of its own to the right of the grid's, so both show
        var gridDockable = _liveReports.Values.FirstOrDefault(entry => ReferenceEquals(entry.View, grid)).Dockable;
        var graphDockable = _liveReports[id].Dockable;
        if (isNew && gridDockable != null && ReferenceEquals(gridDockable.Owner, graphDockable.Owner))
        {
            _factory.NewHorizontalDocumentDock(graphDockable);
            if (gridDockable.Owner is IDock gridDock)
            {
                _factory.SetActiveDockable(gridDockable);
                _factory.SetFocusedDockable(gridDock, gridDockable);
            }
        }
    }

    /// <summary>
    /// As DataboundGridControl.ShowHeatMap: the heat map of a grid's rows, one per grid, titled as
    /// WinForms titles its HeatMapGraph.
    /// </summary>
    private void ShowHeatMap(string gridId, ReportGridView grid)
    {
        ShowLiveReport("HeatMapGraph:" + gridId, HeatMapGraph.MakeTitle(grid), () => new HeatMapGraph(grid));
    }

    /// <summary>As DataboundGridControl.ShowPcaPlot: the PCA plot of a grid's rows, one per grid.</summary>
    private void ShowPcaPlot(string gridId, ReportGridView grid)
    {
        ShowLiveReport("PcaPlot:" + gridId, PcaPlotView.MakeTitle(grid), () => new PcaPlotView(grid));
    }

    /// <summary>
    /// Closes a panel of the main window, as the close button on its tab does. False for a panel that cannot
    /// be closed, as the Targets tree. UI thread only.
    /// </summary>
    public bool ClosePanel(IDockable dockable)
    {
        if (!dockable.CanClose)
            return false;
        _factory.CloseDockable(dockable);
        return true;
    }

    /// <summary>View > Live Reports > Audit Log.</summary>
    public void ShowAuditLog()
    {
        var (title, create) = _reportFactories[AUDIT_LOG_ID];
        ShowLiveReport(AUDIT_LOG_ID, title, create);
    }

    /// <summary>Tools > Immediate Window.</summary>
    public void ShowImmediateWindow()
    {
        ShowLiveReport(IMMEDIATE_WINDOW_ID, "Immediate Window", _toolsMenu.CreateImmediateWindow);
    }

    /// <summary>File > Export > Report..., as Skyline's ShowExportReportDialog.</summary>
    private void ShowExportReportDialog()
    {
        if (Document == null)
            return;
        new ExportLiveReportDlg(this).ShowDialog(this);
    }

    /// <summary>View > Live Reports > Results Grid.</summary>
    private void ShowResultsGrid()
    {
        ShowLiveReport("LiveResultsGrid", "Results Grid", () => new ResultsGridView());
    }

    /// <summary>
    /// File > Import > Results..., as SkylineWindow.ImportResults: asks in an <see cref="FileUI.ImportResultsDlg"/>
    /// for the files and the replicates they become, adds them to the document as one change, and shows the first
    /// replicate added. The results loader then reads the files into the document's results cache, beside its file,
    /// so a document never saved has none yet and is refused.
    /// </summary>
    private async void ImportResults()
    {
        if (Document is not { } document)
            return;
        if (document.MoleculeTransitionCount == 0)
        {
            _ = MessageDialog.ShowAsync(this, "You must add at least one target transition before importing results.", AppName);
            return;
        }
        if (DocumentFilePath is not { } documentPath)
        {
            _ = MessageDialog.ShowAsync(this, "You must save this document before importing results.", AppName);
            return;
        }
        if (await ChooseRetentionTimeFilterReplicates(document) is not { } chooseReplicatesEntries)
            return;
        var irtMessage = ResultsImport.CheckIrtStandards(document, out bool canImport);
        if (!canImport)
        {
            await Alerts.MessageDlg.Show(this, irtMessage);
            return;
        }
        if (irtMessage != null && !await Alerts.MultiButtonMsgDlg.ShowYesNo(this, irtMessage))
            return;
        if (ResultsImport.CheckDecoysMatch(document) is { } decoysMessage)
        {
            switch (await Alerts.MultiButtonMsgDlg.ShowYesNoCancel(this, decoysMessage,
                        SkylineResources.SkylineWindow_ImportResults_Generate, SkylineResources.SkylineWindow_ImportResults_Continue))
            {
                case MessageResult.Yes:
                    if (!await _refineMenu.ShowGenerateDecoysDlg())
                        return;
                    break;
                case MessageResult.No:
                    if (!await Alerts.MultiButtonMsgDlg.ShowYesNo(this, SkylineResources.SkylineWindow_ImportResults_Are_you_sure__Peak_scoring_models_trained_with_non_matching_targets_and_decoys_may_produce_incorrect_results_))
                        return;
                    break;
                default:
                    return;
            }
        }
        else if (ResultsImport.ShouldPromptForDecoys(document))
        {
            var addDecoys = await Alerts.MultiButtonMsgDlg.ShowYesNoCancel(this, SkylineResources.SkylineWindow_ImportResults_This_document_does_not_contain_decoy_peptides__Would_you_like_to_add_decoy_peptides_before_extracting_chromatograms__After_chromatogram_extraction_is_finished__Skyline_will_use_the_decoy_and_target_chromatograms_to_train_a_peak_scoring_model_in_order_to_choose_better_peaks_);
            if (addDecoys != MessageResult.No && !(addDecoys == MessageResult.Yes && await _refineMenu.ShowGenerateDecoysDlg()))
                return;
        }
        if (Document == null || !await CheckForExistingResultsBeforeImporting(Document, documentPath))
            return;
        var dlg = new FileUI.ImportResultsDlg(Document, documentPath) { FileDialogs = FileDialogs };
        var chosenResults = await dlg.ShowDialog<KeyValuePair<string, MsDataFileUri[]>[]?>(this);
        if (chosenResults == null || chosenResults.Length == 0 || Document == null)
            return;
        var namedResults = await FileUI.ImportResultsLockMassDlg.ChooseLockMass(this, Document, chosenResults);
        if (namedResults == null || Document == null)
            return;
        string description = namedResults.Count == 1 ? "Import " + namedResults[0].Key : "Import results";
        // The audit log entry Skyline makes of the import: the files, and what the user chose
        _documentWindow.ModifyDocument(description,
            doc => ResultsImport.AddResults(ResultsImport.ChangeAutoTrain(doc), documentPath, namedResults, dlg.OptimizationName, false),
            docPair => dlg.FormSettings!.EntryCreator.Create(docPair).Merge(docPair, chooseReplicatesEntries));
        // As the toolbar's replicate choice, which the grids and graphs follow
        _replicates.SelectedItem = namedResults[0].Key;
    }

    /// <summary>
    /// As SkylineWindow.CheckForExistingResultsBeforeImporting: offers to save the document when its results cache
    /// has results it does not. False when the import should not go on.
    /// </summary>
    private async Task<bool> CheckForExistingResultsBeforeImporting(SrmDocument document, string documentPath)
    {
        if (!ResultsImport.HasOtherCachedResults(document, documentPath))
            return true;
        switch (await Alerts.MultiButtonMsgDlg.ShowYesNoCancel(this, SkylineResources.SkylineWindow_SaveDocumentBeforeImportingResults))
        {
            case MessageResult.Yes:
                try
                {
                    SaveDocument(documentPath);
                }
                catch (Exception e)
                {
                    await Alerts.MessageDlg.Show(this, e.Message);
                    return false;
                }
                return true;
            case MessageResult.No:
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// As SkylineWindow.CheckRetentionTimeFilter: asks which replicates to predict retention times from when
    /// chromatograms are extracted around predicted times. What the audit log is to say of the choice, or null when
    /// the import cannot go on.
    /// </summary>
    private async Task<AuditLogEntryCreatorList?> ChooseRetentionTimeFilterReplicates(SrmDocument document)
    {
        var entries = new AuditLogEntryCreatorList();
        switch (ResultsImport.CheckRetentionTimeFilter(document))
        {
            case RetentionTimeFilterCheck.no_prediction_algorithm:
                await Alerts.MessageDlg.Show(this, pwiz.Skyline.Properties.Resources.SkylineWindow_CheckRetentionTimeFilter_NoPredictionAlgorithm);
                return null;
            case RetentionTimeFilterCheck.not_calibrated:
                return await Alerts.MultiButtonMsgDlg.ShowOkCancel(this, SkylineResources.SkylineWindow_CheckRetentionTimeFilter_NoReplicatesAvailableForPrediction)
                    ? entries : null;
            case RetentionTimeFilterCheck.choose_replicates:
                var replicateNames = await new FileUI.ChooseSchedulingReplicatesDlg(document).ShowDialog<List<string>?>(this);
                if (replicateNames == null || Document?.Settings.MeasuredResults == null)
                    return null;
                ModifyDocumentNoUndo(ResultsImport.ChangeRetentionTimeFilterReplicates(Document, replicateNames));
                entries.Add(new ChooseSchedulingReplicatesSettings(replicateNames).EntryCreator);
                return entries;
        }
        return entries;
    }

    /// <summary>
    /// File > Import > Peptide Search..., as SkylineWindow.ShowImportPeptideSearchDlg: the wizard needs a saved
    /// document, since the library it builds and the results it imports go beside its file.
    /// </summary>
    public void ShowImportPeptideSearchDlg(FileUI.PeptideSearchWizardDlg.Workflow workflow)
    {
        if (Document == null || DocumentContainer is not { } container)
            return;
        if (DocumentFilePath is not { } documentPath)
        {
            _ = MessageDialog.ShowAsync(this, "You must save this document before importing a peptide search.", AppName);
            return;
        }
        new FileUI.ImportPeptideSearchDlg(this, container, documentPath, workflow) { FileDialogs = FileDialogs }.ShowDialog(this);
    }

    /// <summary>
    /// File > Search > Run Peptide Search, as SkylineWindow.ShowRunPeptideSearchDlg: the search, its library and its
    /// results go beside the saved document's file. Its DIA-NN Search starts with that engine chosen, and its Feature
    /// Detection finds features rather than peptides.
    /// </summary>
    private void ShowRunPeptideSearchDlg(bool isFeatureDetection = false, SearchEngine? directDiaSearchEngine = null)
    {
        if (Document == null || DocumentContainer is not { } container)
            return;
        if (DocumentFilePath is not { } documentPath)
            _ = MessageDialog.ShowAsync(this, "You must save this document before " + (isFeatureDetection ? "performing feature detection." : "running a peptide search."), AppName);
        else if (!Document.IsLoaded)
            _ = MessageDialog.ShowAsync(this, "The document must be fully loaded before " + (isFeatureDetection ? "performing feature detection." : "running a peptide search."), AppName);
        else
            new FileUI.RunPeptideSearchDlg(this, container, documentPath, isFeatureDetection, directDiaSearchEngine) { FileDialogs = FileDialogs }.ShowDialog(this);
    }

    private async void ShowEncyclopeDiaSearchDlg()
    {
        if (Document == null || DocumentContainer is not { } container)
            return;
        await ToolsUI.ToolOptionsUI.CheckKoinaSettings(this, this);
        if (!pwiz.Skyline.Model.Koina.Models.KoinaHelpers.KoinaSettingsValid)
            return;
        if (DocumentFilePath is not { } documentPath)
            _ = MessageDialog.ShowAsync(this, "You must save this document before importing a peptide search.", AppName);
        else if (!Document.IsLoaded)
            _ = MessageDialog.ShowAsync(this, "The document must be fully loaded before importing a peptide search.", AppName);
        else
            _ = new FileUI.EncyclopeDiaSearchDlg(this, container, documentPath) { FileDialogs = FileDialogs }.ShowDialog(this);
    }

    /// <summary>
    /// Edit > Manage Results, as SkylineWindow.ManageResults: on OK the document keeps the replicates left, in their
    /// new order, or none, and the libraries which belong to it the runs left.
    /// </summary>
    public async void ShowManageResultsDlg()
    {
        if (_documentContainer is not { } container || Document is not { } document ||
            !document.Settings.HasResults && !document.Settings.HasDocumentLibrary)
        {
            _ = MessageDialog.ShowAsync(this, "The document must contain mass spec data to manage results.", AppName);
            return;
        }
        var dlg = new FileUI.ManageResultsDlg(document, DocumentFilePath, container.LibraryManager)
        {
            ShowRescore = ShowRescoreResultsDlg,
            ShowMinimize = owner => new FileUI.MinimizeResultsDlg(this).ShowDialog<bool>(owner),
        };
        var chromatograms = await dlg.ShowDialog<List<ChromatogramSet>?>(this);
        if (chromatograms == null || Document == null)
            return;
        // Before anything else changes the results, which would change the cache before the document is saved
        var reimport = dlg.ReimportChromatograms;
        if (reimport.Count > 0 && !await ReimportChromatograms(document, reimport))
            return;
        bool unloadLibraries = false;
        try
        {
            if (dlg.RemovedRuns.Count > 0 && !dlg.IsRemoveAllRuns)
            {
                var removeRuns = new ProgressWaitBroker(progressMonitor =>
                    unloadLibraries = DocumentLibraryRuns.RemoveRuns(document.Settings, dlg.RemovedRuns.ToArray(), progressMonitor));
                await Controls.LongWaitDlg.PerformWork(this, AppName, "Removing library runs from document library.", removeRuns.PerformWork);
            }
            if (Document == null)
                return;
            _documentWindow.ModifyDocument("Manage results", doc =>
            {
                if (dlg.IsRemoveAllRuns)
                    doc = DocumentLibraryRuns.RemoveLibraries(doc);
                else if (unloadLibraries)
                    doc = DocumentLibraryRuns.UnloadLibraries(doc, container.LibraryManager);
                return DocumentLibraryRuns.ChangeReplicates(doc, chromatograms, dlg.RemovedRuns);
            }, dlg.FormSettings.EntryCreator.Create);
            // The change to the document has closed the files
            if (dlg.IsRemoveAllRuns && DocumentFilePath != null)
                DocumentLibraryRuns.DeleteLibraryFiles(DocumentFilePath);
        }
        catch (Exception e)
        {
            await Alerts.MessageDlg.Show(this, e.Message);
        }
    }

    /// <summary>
    /// As SkylineWindow.ReimportChromatograms: has the replicates imported again, a change Edit > Undo does not
    /// know of. False when the user cancelled it, or their old chromatograms could not be removed.
    /// </summary>
    private async Task<bool> ReimportChromatograms(SrmDocument document, IReadOnlyList<ChromatogramSet> reimport)
    {
        if (_documentContainer is not { } container || DocumentFilePath is not { } documentPath)
            return false;
        MeasuredResults? results = null;
        try
        {
            if (!await Controls.LongWaitDlg.PerformWork(this, AppName, SkylineResources.SkylineWindow_ReimportChromatograms_Reimporting_chromatograms,
                    broker => results = ResultsImport.RemoveFromCache(document.Settings.MeasuredResults, reimport.ToList(), documentPath,
                        container.ChromatogramManager.StreamManager, broker)))
            {
                return false;
            }
        }
        catch (Exception e)
        {
            await Alerts.MessageDlg.Show(this, string.Join(Environment.NewLine,
                string.Format(SkylineResources.SkylineWindow_ReimportChromatograms_Error_updating_file___0___,
                    ChromatogramCache.FinalPathForName(documentPath, null)), e.Message));
            return false;
        }
        if (Document == null)
            return false;
        ModifyDocumentNoUndo(ResultsImport.ChangeToReimport(Document, results!, reimport.ToList()));
        return true;
    }

    /// <summary>
    /// Manage Results > Re-score, as RescoreResultsDlg.RescoreToFile: saves the document to the file the
    /// <see cref="FileUI.RescoreResultsDlg"/> names when it is not saved there, then has the results loader find
    /// and score the peaks again, a change Edit > Undo cannot take back. True once the re-scoring has started.
    /// </summary>
    private Task<bool> ShowRescoreResultsDlg(Window owner)
    {
        return new FileUI.RescoreResultsDlg(this).ShowDialog<string?>(owner).ContinueWith(task =>
        {
            if (task.Result is not { } targetFile)
                return false;
            if (Dirty || targetFile != DocumentFilePath)
            {
                try
                {
                    SaveDocument(targetFile);
                }
                catch (Exception e)
                {
                    _ = MessageDialog.ShowAsync(this, e.Message, "Save");
                    return false;
                }
            }
            if (Document is not { } doc)
                return false;
            ModifyDocumentNoUndo(doc.ChangeSettingsNoDiff(doc.Settings.ChangeMeasuredResults(
                doc.Settings.MeasuredResults.ChangeRecalcStatus())));
            return true;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>File > Export > mProphet Features, as Skyline's ShowMProphetFeaturesDialog.</summary>
    private void ShowMProphetFeaturesDialog()
    {
        if (Document is not { } document)
            return;
        new FileUI.MProphetFeaturesDlg(this, document, DocumentFilePath).ShowDialog(this);
    }

    /// <summary>
    /// Edit > Insert > Transition List, as Skyline's: waits for a transition list to be pasted, then imports it
    /// as <see cref="ImportMassList"/> does.
    /// </summary>
    public void ShowInsertTransitionListDlg()
    {
        if (Document == null)
            CreateNewDocument();
        new FileUI.InsertTransitionListDlg().ShowDialog<string?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } transitionListText)
                return;
            // As long as it has columns the text is taken for a transition list
            if (!MassListImporter.IsColumnar(transitionListText, out var formatProvider, out char separator, out _))
            {
                _ = MessageDialog.ShowAsync(this, pwiz.Skyline.Properties.Resources.SkylineWindow_importMassListMenuItem_Click_Data_columns_not_found_in_first_line, AppName);
                return;
            }
            ImportMassList(new MassListInputs(transitionListText, formatProvider, separator), "Paste transition list");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As SkylineWindow.ImportMassList: shows the transition list in an
    /// <see cref="FileUI.ImportTransitionListColumnSelectDlg"/> for the user to say what its columns mean, and
    /// on OK adds its targets to the document after the selected one, as one change, and selects the first
    /// added. For new molecules whose transitions the document's settings would choose otherwise, it offers
    /// that, as SkylineWindow.HandleSmallMoleculeAutomanage does. For iRT values and library intensities in the
    /// list, it makes the offers of <see cref="FileUI.MassListLibraryImport"/>, or for an assay library adds them unasked.
    /// </summary>
    internal async void ImportMassList(MassListInputs inputs, string description, bool isAssayLibrary = false)
    {
        if (Document is not { } docCurrent)
            return;
        var insertPath = _tree.SelectedNode?.Path;
        MassListImporter? importer;
        try
        {
            importer = docCurrent.PreImportMassList(inputs, null, true, SrmDocument.DOCUMENT_TYPE.none, true, ModeUI);
        }
        catch (Exception e)
        {
            _ = MessageDialog.ShowAsync(this, e.Message, AppName);
            return;
        }
        if (importer == null)
            return;
        var dlg = new FileUI.ImportTransitionListColumnSelectDlg(importer, docCurrent, insertPath, isAssayLibrary);
        if (await dlg.ShowDialog<FileUI.TransitionListImport?>(this) is not { } import || ReferenceEquals(import.Document, docCurrent))
            return;
        var docNew = import.Document;
        var offer = new SmallMoleculeAutoManageOffer(importer, docCurrent, docNew);
        if (offer.IsOffered)
        {
            var answer = await MultiButtonMsgDlg.ShowYesNoCancel(this, offer.Prompt, SkylineResources.SkylineWindow_ImportMassList_Enable,
                SkylineResources.SkylineWindow_ImportMassList_Disable);
            // Cancel adds nothing, as in Skyline
            if (answer == MessageResult.Cancel)
                return;
            if (answer != MessageResult.No)
                docNew = offer.ManagedDocument;
        }
        if (isAssayLibrary && Menus.FileCommands.GetMissingFromAssayLibrary(import) is { } missing)
        {
            _ = MessageDialog.ShowAsync(this, missing, AppName);
            return;
        }
        var libraryImport = new FileUI.MassListLibraryImport(this, import, docNew, isAssayLibrary);
        if (await libraryImport.OfferAsync())
            AddMassList(import, libraryImport, docCurrent, description, inputs.InputFilename, isAssayLibrary);
    }

    /// <summary>The document with an imported transition list's targets, as one change, and the first added selected.</summary>
    private void AddMassList(FileUI.TransitionListImport import, FileUI.MassListLibraryImport libraryImport, SrmDocument docCurrent, string description,
        string? inputPath, bool isAssayLibrary)
    {
        var docNew = libraryImport.Document;
        if (!ReferenceEquals(Document, docCurrent))
        {
            _ = MessageDialog.ShowAsync(this, "The document changed while the transition list was being imported. Try again.", AppName);
            return;
        }
        _documentWindow.ModifyDocument(description, _ => docNew, docPair =>
        {
            var extraInfo = new[]
            {
                string.Format(SkylineResources.SkylineWindow_ImportMassList__0__transitions_added,
                    docPair.NewDoc.MoleculeTransitionCount - docPair.OldDoc.MoleculeTransitionCount),
                string.Format(SkylineResources.SkylineWindow_ImportMassList_Columns_identified_as__0_,
                    TextUtil.ToCsvLine(import.ColumnTypes.Select(columnType => "'" + columnType + "'"))),
                // The text of a file may be too much for the audit log
                string.IsNullOrEmpty(inputPath) ? import.ListText : null,
            };
            var entryCreators = new pwiz.Skyline.Model.AuditLog.AuditLogEntryCreatorList();
            if (libraryImport.IsLibraryCreated && !isAssayLibrary)
            {
                entryCreators.Add(new pwiz.Skyline.Model.AuditLog.MessageInfo(
                    pwiz.Skyline.Model.AuditLog.MessageType.imported_spectral_library_intensities, docPair.NewDocumentType));
            }
            var messageInfo = string.IsNullOrEmpty(inputPath)
                ? new pwiz.Skyline.Model.AuditLog.MessageInfo(pwiz.Skyline.Model.AuditLog.MessageType.imported_transition_list, docPair.NewDocumentType)
                : new pwiz.Skyline.Model.AuditLog.MessageInfo(isAssayLibrary
                        ? pwiz.Skyline.Model.AuditLog.MessageType.imported_assay_library_from_file
                        : pwiz.Skyline.Model.AuditLog.MessageType.imported_transition_list_from_file,
                    docPair.NewDocumentType, pwiz.Skyline.Model.AuditLog.AuditLogPath.Create(inputPath));
            return pwiz.Skyline.Model.AuditLog.AuditLogEntry.CreateSingleMessageEntry(messageInfo,
                TextUtil.LineSeparate(extraInfo.Where(info => !string.IsNullOrEmpty(info)))).Merge(docPair, entryCreators);
        });
        libraryImport.UpdateSettingsLists();
        // The lists added show their molecules
        foreach (var group in docNew.MoleculeGroups)
        {
            if (group.Children.Count > 0 && docCurrent.FindNodeIndex(group.Id) < 0)
                _tree.Reveal(new IdentityPath(group.Id, group.Children[0].Id));
        }
        if (import.SelectPath != null)
            Select(new[] { import.SelectPath });
    }

    /// <summary>
    /// File > Import > Peak Boundaries..., as SkylineWindow.ImportPeakBoundaries: the peaks of the document's results
    /// given the boundaries in a text file, as one change, after asking about what in the file the document does not have.
    /// </summary>
    private async Task ImportPeakBoundariesAsync()
    {
        if (Document is not { } document || !document.Settings.HasResults)
        {
            await MessageDialog.ShowAsync(this,
                pwiz.Skyline.Properties.Resources.SkylineWindow_ShowChromatogramFeaturesDialog_The_document_must_have_imported_results_, AppName);
            return;
        }
        string description = SkylineResources.SkylineWindow_ImportPeakBoundaries_Import_PeakBoundaries;
        string? path = await FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions { Title = description, Filter = TextUtil.FileDialogFiltersAll() });
        if (path == null)
            return;
        var modeUI = ModeUI;
        var importer = new PeakBoundaryImporter(document);
        try
        {
            var modifiedDocument = await Task.Run(() =>
                importer.ModifyDocument(modeUI, path, new StatusBarProgressMonitor(this), Helpers.CountLinesInFile(path)));
            ShowStatus(string.Empty);
            foreach (var message in importer.GetUnrecognizedMessages())
            {
                if (!await MultiButtonMsgDlg.ShowOkCancel(this, message))
                    return;
            }
            if (modifiedDocument == null)
                return;
            if (!ReferenceEquals(Document, document))
            {
                await MessageDialog.ShowAsync(this, SkylineResources.SkylineWindow_ImportPeakBoundaries_Unexpected_document_change_during_operation, AppName);
                return;
            }
            _documentWindow.ModifyDocument(description, _ => modifiedDocument.Document, _ => modifiedDocument.AuditLogEntry);
        }
        catch (Exception e)
        {
            ShowStatus(string.Empty);
            await MessageDialog.ShowAsync(this, TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                SkylineResources.SkylineWindow_ImportPeakBoundariesFile_Failed_reading_the_file__0__, path), e.Message), AppName);
        }
    }

    /// <summary>File > Import > FASTA..., as SkylineWindow.importFASTAMenuItem_Click.</summary>
    public async Task ImportFastaAsync()
    {
        if (Document == null)
        {
            _status.Text = "Open a Skyline document with File > Open.";
            return;
        }
        // FASTA files often have no extension, so any file can be chosen
        var path = await FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions { Title = "Import FASTA" });
        if (path != null)
            await ImportFastaFileAsync(path);
    }

    /// <summary>
    /// As SkylineWindow.ImportFastaFile and ImportFasta: reads the file on another thread, showing its progress
    /// in the status bar, into the document after the selected target, asks in an <see cref="EmptyProteinsDlg"/>
    /// whether to keep proteins with no peptides, and makes the result one change, selecting the first protein
    /// added. A peptide list (a file starting with "&gt;&gt;") has its modifications matched to the settings,
    /// after asking whether to use the Unimod definitions of any not there.
    /// </summary>
    public async Task ImportFastaFileAsync(string path)
    {
        if (Document == null)
            return;
        bool peptideList;
        try
        {
            using var reader = new StreamReader(path);
            peptideList = (reader.ReadLine() ?? string.Empty).StartsWith(PeptideGroupBuilder.PEPTIDE_LIST_PREFIX);
        }
        catch (Exception e)
        {
            _ = MessageDialog.ShowAsync(this, string.Format(CultureInfo.CurrentCulture, "Failed reading the file {0}. {1}",
                path, e.Message), AppName);
            return;
        }
        await ImportFastaAsync(() => new StreamReader(path), () => Helpers.CountLinesInFile(path), peptideList,
            "Import FASTA", docPair => pwiz.Skyline.Model.AuditLog.AuditLogEntry.CreateSingleMessageEntry(
                new pwiz.Skyline.Model.AuditLog.MessageInfo(pwiz.Skyline.Model.AuditLog.MessageType.imported_fasta,
                    docPair.NewDocumentType, pwiz.Skyline.Model.AuditLog.AuditLogPath.Create(path))),
            e => string.Format(CultureInfo.CurrentCulture, "Failed reading the file {0}. {1}", path, e.Message));
    }

    /// <summary>
    /// As SkylineWindow.ImportFasta for pasted text: imports <paramref name="text"/>, FASTA or, when
    /// <paramref name="peptideList"/>, a "&gt;&gt;" peptide list, as <see cref="ImportFastaFileAsync"/> imports a
    /// file, recording the text in the audit log.
    /// </summary>
    public Task ImportFastaTextAsync(string text, bool peptideList, string description)
    {
        return ImportFastaAsync(() => new StringReader(text), () => Helpers.CountLinesInString(text), peptideList,
            description, docPair => pwiz.Skyline.Model.AuditLog.AuditLogEntry.CreateSingleMessageEntry(
                new pwiz.Skyline.Model.AuditLog.MessageInfo(peptideList
                        ? pwiz.Skyline.Model.AuditLog.MessageType.imported_peptide_list
                        : pwiz.Skyline.Model.AuditLog.MessageType.imported_fasta_paste,
                    docPair.NewDocumentType), text),
            e => e.Message);
    }

    private async Task ImportFastaAsync(Func<TextReader> openReader, Func<long> countLines, bool peptideList,
        string description, Func<SrmDocumentPair, pwiz.Skyline.Model.AuditLog.AuditLogEntry> createAuditEntry,
        Func<Exception, string> errorMessage)
    {
        if (Document is not { } docCurrent)
            return;
        var insertPath = _tree.SelectedNode?.Path;
        ModificationMatcher? matcher = null;
        SrmDocument docNew;
        int emptyProteins;
        try
        {
            List<string>? peptideListLines = null;
            if (peptideList)
            {
                matcher = new ModificationMatcher();
                List<string> sequences;
                using (var reader = openReader())
                    peptideListLines = PastedText.ReadPeptideList(reader, out sequences);
                matcher.CreateMatches(docCurrent.Settings, sequences, Settings.Default.StaticModList, Settings.Default.HeavyModList);
                if (!string.IsNullOrEmpty(matcher.FoundMatches) && !await MultiButtonMsgDlg.ShowOkCancel(this,
                        TextUtil.LineSeparate(SkylineResources.SkylineWindow_ImportFasta_Would_you_like_to_use_the_Unimod_definitions_for_the_following_modifications,
                            string.Empty, matcher.FoundMatches)))
                {
                    return;
                }
            }
            var progressMonitor = new StatusBarProgressMonitor(this);
            var finalMatcher = matcher;
            (docNew, emptyProteins) = await Task.Run(() =>
            {
                long lineCount = countLines();
                using TextReader reader = peptideListLines != null ? new StringListReader(peptideListLines) : openReader();
                var imported = docCurrent.ImportFasta(reader, progressMonitor, lineCount, finalMatcher, insertPath,
                    out _, out _, out int empty);
                return (imported, empty);
            });
        }
        catch (Exception e)
        {
            _ = MessageDialog.ShowAsync(this, errorMessage(e), AppName);
            return;
        }
        if (!ReferenceEquals(Document, docCurrent))
        {
            _ = MessageDialog.ShowAsync(this, "Unexpected document change during operation.", AppName);
            return;
        }

        // As ImportFastaHelper.AskWhetherToKeepEmptyProteins
        if (emptyProteins > FastaImporter.MaxEmptyPeptideGroupCount)
        {
            await MessageDialog.ShowAsync(this, string.Format(CultureInfo.CurrentCulture,
                "This operation discarded {0} proteins with no peptides matching the current filter settings.", emptyProteins), AppName);
        }
        else if (emptyProteins > 0)
        {
            var keep = await new EmptyProteinsDlg(emptyProteins).ShowDialog<bool?>(this);
            if (keep == null)
            {
                _status.Text = "Ready";
                return;
            }
            if (keep == false)
                docNew = ImportPeptideSearch.RemoveProteinsByPeptideCount(docNew, 1);
        }
        if (!ReferenceEquals(Document, docCurrent))
        {
            _ = MessageDialog.ShowAsync(this, "Unexpected document change during operation.", AppName);
            return;
        }
        if (Equals(docCurrent, docNew))
        {
            _status.Text = "Ready";
            return;
        }
        if (matcher != null)
        {
            var modifications = matcher.GetDocModifications(docNew);
            docNew = docNew.ChangeSettings(docNew.Settings.ChangePeptideModifications(_ => modifications));
            docNew.Settings.UpdateDefaultModifications(false);
        }

        _documentWindow.ModifyDocument(description, _ => docNew, createAuditEntry);
        _status.Text = "Ready";
        // The first protein added is selected
        var added = docNew.MoleculeGroups.FirstOrDefault(group => docCurrent.FindNodeIndex(group.Id) < 0);
        if (added != null)
            Select(new[] { new IdentityPath(added.Id) });
    }

    /// <summary>The window showing the progress of importing results, or null when none is open. UI thread only.</summary>
    public AllChromatogramsGraph? ImportWindow => _importWindow;

    // The progress of an import, as SkylineWindow.UpdateImportProgress: shows it in the import window, opening
    // the window, unless the user hid it during this import or the settings say not to, and finishes the window
    // when the import has
    private void UpdateImportProgress(ResultsMemoryDocumentContainer container, MultiProgressStatus status)
    {
        if (!ReferenceEquals(container, _documentContainer))
            return;
        if (_importWindow == null)
        {
            if (status.IsFinal || status.IsEmpty || _importWindowHidden ||
                !Settings.Default.AutoShowAllChromatogramsGraph && _pendingImportFreeze == null)
            {
                if (status.IsFinal)
                    _importWindowHidden = false;
                return;
            }
            var importWindow = new AllChromatogramsGraph(container.ChromatogramManager);
            importWindow.Closed += (_, _) =>
            {
                // Hide, while the import goes on, keeps the window from opening again until the next one
                _importWindowHidden = !importWindow.Finished;
                if (ReferenceEquals(_importWindow, importWindow))
                    _importWindow = null;
                // The loader never tries a file that failed again until it forgets it
                if (importWindow.Finished && importWindow.HasErrors)
                    container.ChromatogramManager.ResetProgress(container.Document);
            };
            if (_pendingImportFreeze != null)
            {
                importWindow.SetFrozenProgress(_pendingImportFreeze);
                _pendingImportFreeze = null;
            }
            _importWindow = importWindow;
            importWindow.Show(this);
        }
        _importWindow.UpdateStatus(status);
        if (status.IsFinal)
            FinishImport(status.IsError);
    }

    // The import has finished: the window says so, and closes unless the user's settings keep it open
    private void FinishImport(bool failed = false)
    {
        _importWindowHidden = false;
        // A document whose files all failed to import never finishes loading
        if (_importWindow == null || !failed && _documentContainer?.Document.IsLoaded == false)
            return;
        _importWindow.Finish();
        // As Skyline, a window that shows an error stays open
        if (Settings.Default.ImportResultsAutoCloseWindow && !_importWindow.IsFrozen && !_importWindow.HasErrors)
            _importWindow.Close();
    }

    /// <summary>
    /// For a screenshot: holds the import window still at the progress given, once the first file has loaded, as
    /// <see cref="AllChromatogramsGraph.SetFrozenProgress"/>, now or, with no import under way, for the next one.
    /// UI thread only.
    /// </summary>
    public void FreezeImportProgress(ImportProgressFreeze freeze)
    {
        if (_importWindow != null)
            _importWindow.SetFrozenProgress(freeze);
        else
        {
            _pendingImportFreeze = freeze;
            // Keeps a quick import from finishing before its window has opened and been held still
            _documentContainer?.ChromatogramManager.FreezeProgressForScreenshot();
        }
    }

    /// <summary>Lets the import window show the progress of the import again, and the import finish. UI thread only.</summary>
    public void ReleaseImportProgress()
    {
        _pendingImportFreeze = null;
        if (_importWindow != null)
            _importWindow.ReleaseFrozenProgress();
        else
            _documentContainer?.ChromatogramManager.ReleaseProgressFreeze();
    }

    /// <summary>
    /// Cancel Import, as AllChromatogramsGraph.ClickCancel: the document keeps only the files already in its
    /// results cache, as one change. UI thread only.
    /// </summary>
    public void CancelImport()
    {
        if (Document?.Settings.MeasuredResults is not { } results)
            return;
        var filtered = results.FilterFiles(info => results.IsCachedFile(info.FilePath));
        if (filtered != null && ArrayUtil.ReferencesEqual(filtered.Chromatograms, results.Chromatograms))
            return;
        ModifyDocument("Cancel import", Document.ChangeMeasuredResults(filtered));
    }

    /// <summary>As SkylineWindow.ShowToolBar: shows or hides the toolbar, saving the choice where Skyline does.</summary>
    public void ShowToolBar(bool show)
    {
        Settings.Default.RTPredictorVisible = show;
        _toolbar.IsVisible = show;
    }

    /// <summary>As SkylineWindow.ShowStatusBar: shows or hides the status bar, saving the choice.</summary>
    public void ShowStatusBar(bool show)
    {
        Settings.Default.ShowStatusBar = show;
        _statusBar.IsVisible = show;
    }

    /// <summary>
    /// As AllChromatogramsGraph.Retry: adds <paramref name="filePath"/> back into each of its replicates, so the
    /// results loader imports it again. No step of Edit > Undo.
    /// </summary>
    public void RetryImport(MsDataFileUri filePath, IEnumerable<string> replicateNames)
    {
        if (Document is not { } document)
            return;
        var oldResults = document.Settings.MeasuredResults ?? new MeasuredResults(Array.Empty<ChromatogramSet>());
        ModifyDocumentNoUndo(document.ChangeMeasuredResults(oldResults.AddDataFile(filePath, replicateNames)));
    }

    /// <summary>
    /// Passes the results loader's progress to the UI thread, where an import's goes to the import window, as
    /// SkylineWindow.UpdateProgress does.
    /// </summary>
    private sealed class ImportProgressMonitor : IProgressMonitor
    {
        private readonly MainWindow _mainWindow;
        private readonly ResultsMemoryDocumentContainer _container;

        public ImportProgressMonitor(MainWindow mainWindow, ResultsMemoryDocumentContainer container)
        {
            _mainWindow = mainWindow;
            _container = container;
        }

        public bool IsCanceled => false;

        public bool HasUI => true;

        public UpdateProgressResponse UpdateProgress(IProgressStatus status)
        {
            if (status is MultiProgressStatus multiProgressStatus)
                Dispatcher.UIThread.Post(() => _mainWindow.UpdateImportProgress(_container, multiProgressStatus));
            return UpdateProgressResponse.normal;
        }
    }

    /// <summary>
    /// Adds what the user typed after the last target, as SkylineWindow.sequenceTree_AfterNodeEdit (see
    /// <see cref="NewTargetText"/>), and leaves the box empty for the next one.
    /// </summary>
    private async Task AddNewTarget(string text)
    {
        if (Document == null)
            return;
        bool isProteomic = ModeUI != SrmDocument.DOCUMENT_TYPE.small_molecules;
        string? question = null;
        var newTarget = NewTargetText.Parse(Document, text, isProteomic, message =>
        {
            question = message;
            return false;
        });
        if (question != null && await Alerts.MultiButtonMsgDlg.ShowOkCancel(this, question) && Document != null)
            newTarget = NewTargetText.Parse(Document, text, isProteomic, _ => true);
        if (newTarget != null)
        {
            _documentWindow.ModifyDocument(newTarget.Description, newTarget.AddTo, newTarget.CreateAuditLogEntry);
            _tree.ScrollToEnd();
        }
        _tree.NewTarget.Text = string.Empty;
    }

    // As SkylineWindow.sequenceTree_DragDrop
    private void MoveTargets(IReadOnlyList<TargetNode> nodes, IdentityPath targetPath)
    {
        if (Document is not { } document)
            return;
        string GetNodeName(SrmDocument doc, DocNode node) => AuditLogEntry.GetNodeName(doc, node).ToString();
        string dropName = targetPath.IsRoot ? PropertyNames.DocumentNodeCounts : GetNodeName(document, document.FindNode(targetPath));
        var movedPaths = new List<IdentityPath>();
        _documentWindow.ModifyDocument(SkylineResources.SkylineWindow_sequenceTree_DragDrop_Drag_and_drop, doc =>
        {
            movedPaths.Clear();
            foreach (var node in nodes)
            {
                doc = doc.MoveNode(node.Path, targetPath, out var movedPath);
                movedPaths.Add(movedPath);
            }
            return doc;
        }, docPair =>
        {
            var entry = AuditLogEntry.CreateCountChangeEntry(MessageType.drag_and_dropped_node, MessageType.drag_and_dropped_nodes, docPair.NewDocumentType,
                nodes.Select(node => GetNodeName(docPair.OldDoc, node.DocNode)), nodes.Count,
                str => MessageArgs.Create(str, dropName), MessageArgs.Create(nodes.Count, dropName));
            return nodes.Count == 1 ? entry : entry.ChangeAllInfo(nodes.Select(node =>
                new MessageInfo(MessageType.drag_and_dropped_node, docPair.NewDocumentType, GetNodeName(docPair.OldDoc, node.DocNode), dropName)).ToList());
        });
        Select(movedPaths);
    }

    // As SkylineWindow.sequenceTree_AfterNodeEdit, for a protein or peptide list
    private void RenameTarget(TargetNode node, string name)
    {
        string oldName = node.Text;
        _documentWindow.ModifyDocument(
            string.Format(SkylineResources.SkylineWindow_sequenceTree_AfterNodeEdit_Edit_name__0__, name),
            doc => doc.FindNode(node.Path) is PeptideGroupDocNode nodeGroup ? (SrmDocument)doc.ReplaceChild(nodeGroup.ChangeName(name)) : doc,
            docPair => AuditLogEntry.CreateSimpleEntry(MessageType.renamed_node, docPair.NewDocumentType, oldName, name));
    }

    /// <summary>Edit > Delete, as SkylineWindow.EditDelete: removes the targets selected in the tree, as one change.</summary>
    internal void DeleteSelectedTargets()
    {
        var paths = _tree.SelectedNodes.Select(node => node.Path).ToHashSet();
        if (Document == null || paths.Count == 0)
            return;
        var selectAfter = NodeAfterDelete(Document, _tree.SelectedNode?.Path, paths);
        string description = string.Format(CultureInfo.CurrentCulture, "Delete {0}", paths.Count == 1 ? _tree.SelectedNode?.Text : "items");
        DocNodeDeleter.DeleteSelectedNodes(_documentWindow, description, paths);
        if (selectAfter != null && Document?.FindNode(selectAfter) != null)
            Select(new[] { selectAfter });
    }

    /// <summary>The path of the peptide the selected node is or is in, as SequenceTree.GetNodeOfType, or null.</summary>
    private IdentityPath? SelectedPeptidePath
    {
        get
        {
            var path = _tree.SelectedNode?.Path;
            if (path == null || path.Length <= (int)SrmDocument.Level.Molecules)
                return null;
            return path.GetPathTo((int)SrmDocument.Level.Molecules);
        }
    }

    /// <summary>
    /// Edit > Modify, as EditMenu.modifyPeptideMenuItem_Click: the selected small molecule, precursor or product ion,
    /// or the peptide the selected node is or is in.
    /// </summary>
    internal async Task ModifySelected()
    {
        if (_tree.SelectedNode is { } node && !await new Menus.MoleculeCommands(this).Modify(node.Path))
            ModifyPeptide();
    }

    /// <summary>
    /// As SkylineWindow.ModifyPeptide for a peptide: its modifications, chosen in an <see cref="EditPepModsDlg"/>.
    /// </summary>
    private void ModifyPeptide()
    {
        var path = SelectedPeptidePath;
        if (Document is not { } document || path == null || document.FindNode(path) is not PeptideDocNode { Peptide.IsCustomMolecule: false } nodePep)
            return;
        var dlg = new EditPepModsDlg(document.Settings, nodePep);
        dlg.ShowDialog<object?>(this).ContinueWith(task =>
        {
            if (ReferenceEquals(task.Result, EditPepModsDlg.Cancelled) || Document is not { } docCurrent)
                return;
            var explicitMods = (ExplicitMods?)task.Result;
            var listStaticMods = Settings.Default.StaticModList.ToArray();
            var listHeavyMods = Settings.Default.HeavyModList.ToArray();
            ModifyDocument(string.Format(CultureInfo.CurrentCulture, "Modify {0}", nodePep.ModifiedSequenceDisplay),
                docCurrent.ChangePeptideMods(path, explicitMods, dlg.IsCreateCopy, listStaticMods, listHeavyMods));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // As SequenceTree.MAX_PEPTIDE_EXPANSION and MAX_TRANSITION_EXPANSTION: the most targets the tree expands
    private const int MAX_PEPTIDE_EXPANSION = 2000;
    private const int MAX_TRANSITION_EXPANSION = 10 * 1000;

    /// <summary>
    /// Edit > Expand All: expands the Targets tree to show the peptides, precursors or transitions, unless the
    /// document has more than the tree expands, and remembers it in the settings.
    /// </summary>
    private MenuItem CreateExpandAllMenu()
    {
        var menu = new MenuItem { Header = "E_xpand All" };
        menu.Items.Add(CommandItem("_Proteins", null, () => ExpandTargets(1)));
        menu.Items.Add(CommandItem("P_eptides", null, () => ExpandTargets(2)));
        menu.Items.Add(CommandItem("P_recursors", null, () => ExpandTargets(3)));
        return menu;
    }

    /// <summary>Edit > Collapse All: hides what is under the proteins, peptides or precursors, and remembers it in the settings.</summary>
    private MenuItem CreateCollapseAllMenu()
    {
        var menu = new MenuItem { Header = "C_ollapse All" };
        menu.Items.Add(CommandItem("_Proteins", null, () => CollapseTargets(1)));
        menu.Items.Add(CommandItem("P_eptides", null, () => CollapseTargets(2)));
        menu.Items.Add(CommandItem("P_recursors", null, () => CollapseTargets(3)));
        return menu;
    }

    private void CollapseTargets(int depth)
    {
        _tree.CollapseFromDepth(depth);
        Settings.Default.SequenceTreeExpandPrecursors = false;
        if (depth <= 2)
            Settings.Default.SequenceTreeExpandPeptides = false;
        if (depth <= 1)
            Settings.Default.SequenceTreeExpandProteins = false;
    }

    private void ExpandTargets(int depth)
    {
        var document = _documentContainer?.Document;
        if (document == null)
            return;
        if (depth < 3 ? document.MoleculeCount > MAX_PEPTIDE_EXPANSION : document.MoleculeTransitionCount > MAX_TRANSITION_EXPANSION)
        {
            _ = MessageDialog.ShowAsync(this, "The number of targets exceeds the limit for this operation.", AppName);
            return;
        }
        _tree.ExpandToDepth(depth);
        Settings.Default.SequenceTreeExpandProteins = true;
        if (depth >= 2)
            Settings.Default.SequenceTreeExpandPeptides = true;
        if (depth >= 3)
            Settings.Default.SequenceTreeExpandPrecursors = true;
    }

    /// <summary>Expand Selection of the Targets tree, for depths as those of Edit > Expand All, and 0 to collapse.</summary>
    internal void ExpandSelection(int depth)
    {
        int count = _tree.SelectedNodes.Sum(node => CountDescendants(node.DocNode, node.Depth, depth));
        if (count > MAX_PEPTIDE_EXPANSION)
        {
            _ = MessageDialog.ShowAsync(this, string.Format(CultureInfo.CurrentCulture,
                "Expanding the selection would show {0} targets, which exceeds the limit of {1}.", count, MAX_PEPTIDE_EXPANSION), AppName);
            return;
        }
        _tree.ExpandSelection(depth);
    }

    private static int CountDescendants(DocNode docNode, int nodeDepth, int depth)
    {
        return nodeDepth >= depth || docNode is not DocNodeParent parent
            ? 0
            : parent.Children.Sum(child => 1 + CountDescendants(child, nodeDepth + 1, depth));
    }

    // As TreeViewMS's text factors
    private static readonly (string Header, double Factor)[] TEXT_ZOOMS = { ("_Default", 1), ("_Large", 1.25), ("E_xtra Large", 1.5) };
    private double? _defaultTreeFontSize;

    /// <summary>As Skyline's View > Text Zoom: the size of the Targets tree's text, kept in the settings.</summary>
    private MenuItem CreateTextZoomMenu()
    {
        var menu = new MenuItem { Header = "Te_xt Zoom" };
        foreach (var (header, factor) in TEXT_ZOOMS)
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, GroupName = "TextZoom" };
            item.Click += (_, _) =>
            {
                Settings.Default.TextZoom = factor;
                ApplyTextZoom();
            };
            menu.Items.Add(item);
        }
        menu.SubmenuOpened += (_, _) =>
        {
            double zoom = Settings.Default.TextZoom;
            for (int i = 0; i < TEXT_ZOOMS.Length; i++)
                ((MenuItem)menu.Items[i]!).IsChecked = TEXT_ZOOMS[i].Factor == zoom || i == 0 && !TEXT_ZOOMS.Any(z => z.Factor == zoom);
        };
        return menu;
    }

    private void ApplyTextZoom()
    {
        _defaultTreeFontSize ??= _tree.FontSize;
        double zoom = Settings.Default.TextZoom;
        _tree.FontSize = _defaultTreeFontSize.Value * (zoom > 0 ? zoom : 1);
    }

    /// <summary>
    /// View > Proteins, as ViewMenu's: whether the Targets tree names proteins by name, accession, preferred name
    /// or gene.
    /// </summary>
    private MenuItem CreateProteinsDisplayMenu()
    {
        var proteins = new MenuItem { Header = "_Proteins" };
        var modes = new[]
        {
            (ProteinMetadataManager.ProteinDisplayMode.ByName, "By _Name"),
            (ProteinMetadataManager.ProteinDisplayMode.ByAccession, "By _Accession"),
            (ProteinMetadataManager.ProteinDisplayMode.ByPreferredName, "By _Preferred Name"),
            (ProteinMetadataManager.ProteinDisplayMode.ByGene, "By _Gene"),
        };
        foreach (var (mode, header) in modes)
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio };
            item.Click += (_, _) => UpdateTargetsDisplayMode(mode);
            proteins.Items.Add(item);
        }
        proteins.SubmenuOpened += (_, _) =>
        {
            var current = ProteinMetadataManager.ProteinsDisplayMode(Settings.Default.ShowPeptidesDisplayMode);
            for (int i = 0; i < modes.Length; i++)
                ((MenuItem)proteins.Items[i]!).IsChecked = modes[i].Item1 == current;
        };
        return proteins;
    }

    // As ViewMenu.UpdateTargetsDisplayMode: the tree shows the proteins named again
    private void UpdateTargetsDisplayMode(ProteinMetadataManager.ProteinDisplayMode mode)
    {
        Settings.Default.ShowPeptidesDisplayMode = mode.ToString();
        if (Document is { } document)
            _tree.ReplaceRoots(TargetNode.ForDocument(document));
    }

    /// <summary>
    /// Edit > Edit Note, as SkylineWindow.EditNote: the note, color and annotations an <see cref="EditNoteDlg"/>
    /// gives the selected targets, as one change of the document.
    /// </summary>
    internal void EditNote()
    {
        if (Document is not { } document || _tree.SelectedNode is not { } selectedNode)
            return;
        var selPaths = SelectedPaths.Where(path => path.Length > 0 && document.FindNode(path) != null).ToList();
        if (selPaths.Count == 0)
            return;
        string title = selPaths.Count > 1 ? "Edit Note" : "Edit Note " + selectedNode.Text;
        var dlg = new EditNoteDlg(document, selPaths, title);
        dlg.ShowDialog<bool>(this).ContinueWith(task =>
        {
            if (!task.Result)
                return;
            if (dlg.ColorIndex != -1)
                Settings.Default.AnnotationColor = dlg.ColorIndex;
            string changedTargets = selPaths.Count == 1
                ? selectedNode.Text
                : string.Format(CultureInfo.CurrentCulture, AuditLogStrings.SkylineWindow_EditNote__0__targets, selPaths.Count);
            _documentWindow.ModifyDocument("Edit Note", doc => dlg.ChangeAnnotations(doc, selPaths),
                docPair => AuditLogEntry.DiffDocNodes(MessageType.edited_note, docPair, changedTargets));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Edit > Unique Peptides, as EditMenu.ShowUniquePeptidesDlg: the peptides of the selected proteins checked
    /// against the background proteome, those the user excludes removed from the document.
    /// </summary>
    private async Task ShowUniquePeptidesDlg()
    {
        if (Document is not { } document)
            return;
        var backgroundProteome = document.Settings.PeptideSettings.BackgroundProteome;
        if (backgroundProteome.IsNone)
        {
            _ = Alerts.MessageDlg.Show(this, TextUtil.LineSeparate("Inspecting peptide uniqueness requires a background proteome.",
                "Choose a background proteome in the Digestions tab of the Peptide Settings."));
            return;
        }
        // The proteins of the selected nodes that have peptides, each once
        var proteins = SelectedPaths.Where(path => path.Length > 0)
            .Select(path => document.FindNode(path.GetIdentity(0)) as PeptideGroupDocNode)
            .OfType<PeptideGroupDocNode>()
            .Where(nodeGroup => nodeGroup.Molecules.Any())
            .Distinct().ToList();
        if (proteins.Count == 0)
            return;
        if (!await SettingsUI.BackgroundProteomeUpgrade.EnsureDigested(this, backgroundProteome, null))
            return;
        _ = new EditUI.UniquePeptidesDlg(document, proteins).ShowDialog<IReadOnlyList<IdentityPath>?>(this).ContinueWith(task =>
        {
            var excluded = task.Result;
            if (excluded == null || excluded.Count == 0 || _documentWindow == null)
                return;
            var labels = excluded.Select(path => document.FindNode(path)).OfType<PeptideDocNode>()
                .Select(nodePep => nodePep.ModifiedSequenceDisplay).ToList();
            _documentWindow.ModifyDocument("Exclude peptides",
                doc => doc.ExcludePeptides(excluded.ToHashSet()),
                docPair => pwiz.Skyline.Model.AuditLog.AuditLogEntry.CreateCountChangeEntry(
                    pwiz.Skyline.Model.AuditLog.MessageType.excluded_peptide,
                    pwiz.Skyline.Model.AuditLog.MessageType.excluded_peptides, docPair.NewDocumentType, labels, labels.Count));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Pick Children on the Targets tree's right-click menu, as SrmTreeNode.ShowPickList: the children of the
    /// selected node, chosen in a <see cref="PopupPickList"/>.
    /// </summary>
    internal void ShowPickChildren()
    {
        var path = _tree.SelectedNode?.Path;
        if (Document is not { } document || path == null)
            return;
        PopupPickList popup;
        DocNodeParent nodeParent;
        if (document.FindNode(path) is PeptideGroupDocNode nodeProtein)
        {
            popup = new PopupPickList(document.Settings, nodeProtein);
            nodeParent = nodeProtein;
        }
        else if (document.FindNode(path) is PeptideDocNode nodePep)
        {
            popup = new PopupPickList(document.Settings, nodePep);
            nodeParent = nodePep;
        }
        else if (document.FindNode(path) is TransitionGroupDocNode nodeGroup &&
                 document.FindNode(path.Parent) is PeptideDocNode nodeGroupPep)
        {
            popup = new PopupPickList(document.Settings, nodeGroupPep, nodeGroup);
            nodeParent = nodeGroup;
        }
        else
        {
            return;
        }
        popup.ShowDialog<PopupPickList.PickedList?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } picked || Document is not { } docCurrent)
                return;
            // As SrmTreeNode.Pick: nothing to do when the pick is what the node has
            if (ArrayUtil.EqualsDeep(picked.Chosen.ToArray(), nodeParent.Children.ToArray()) && nodeParent.AutoManageChildren == picked.AutoManageChildren &&
                popup.IsSynchSiblings == popup.WasSynchSiblings)
            {
                return;
            }
            if (popup.IsSynchSiblings != popup.WasSynchSiblings)
                Settings.Default.SynchronizeIsotopeTypes = popup.IsSynchSiblings;
            ModifyDocument("Pick children", (SrmDocument)docCurrent.PickChildren(docCurrent.Settings, path, picked, popup.IsSynchSiblings));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// The node to select once the paths are deleted, as Skyline's tree does: the next of the selected node's
    /// siblings that stays, else the one before it, else its parent; null when that is the document.
    /// </summary>
    private static IdentityPath? NodeAfterDelete(SrmDocument document, IdentityPath? selected, ICollection<IdentityPath> deleted)
    {
        if (selected == null || selected.IsRoot)
            return null;
        var parentPath = selected.Parent;
        if ((parentPath.IsRoot ? document : document.FindNode(parentPath)) is not DocNodeParent parent)
            return null;
        var siblings = parent.Children.Select(child => new IdentityPath(parentPath, child.Id)).ToList();
        int index = siblings.IndexOf(selected);
        var next = siblings.Skip(index + 1).FirstOrDefault(path => !deleted.Contains(path)) ??
                   siblings.Take(Math.Max(index, 0)).LastOrDefault(path => !deleted.Contains(path));
        return next ?? (parentPath.IsRoot ? null : parentPath);
    }

    /// <summary>Edit > Find..., as EditMenu.findMenuItem_Click: activates the Find window if it is open, else opens it.</summary>
    private void ShowFindNodeDlg()
    {
        if (OwnedWindows.OfType<EditUI.FindNodeDlg>().FirstOrDefault() is { } findNodeDlg)
        {
            findNodeDlg.Activate();
            return;
        }
        new EditUI.FindNodeDlg(this) { FindOptions = FindOptions.ReadFromSettings(Settings.Default) }.Show(this);
    }

    /// <summary>
    /// Edit > Find Next, and Shift+F3 with <paramref name="reverse"/>, as SkylineWindow.FindNext: from the
    /// selected node, the next match of the options in the user's settings, going round past the end of the
    /// document, matched against the text the tree shows. Says so when nothing matches. UI thread only.
    /// </summary>
    public void FindNext(bool reverse)
    {
        if (_state?.Document is not { } document)
            return;
        var findOptions = FindOptions.ReadFromSettings(Settings.Default).ChangeForward(!reverse);
        var startPath = _tree.SelectedNode?.Path ?? IdentityPath.ROOT;
        var findResult = document.SearchDocument(new Bookmark(startPath), findOptions, FindDisplaySettings(document, _state.ReplicateIndex),
            new SilentProgressMonitor());
        if (findResult == null)
        {
            _ = MessageDialog.ShowAsync(this, findOptions.GetNotFoundMessage(), AppName);
            return;
        }
        DisplayFindResult(document, findResult);
    }

    /// <summary>
    /// Find All, as SkylineWindow.FindAll: every match of the options in the user's settings, listed in the Find
    /// Results view, or a message over <paramref name="owner"/> when nothing matches. UI thread only.
    /// </summary>
    public void FindAll(Window owner)
    {
        FindAll(owner, FindOptions.ReadFromSettings(Settings.Default));
    }

    /// <summary>
    /// Find All with <paramref name="findOptions"/>, as SkylineWindow.FindAll with its options given, as the peak
    /// scoring model editor finds the targets missing a score. UI thread only.
    /// </summary>
    public void FindAll(Window owner, FindOptions findOptions)
    {
        if (_state?.Document is not { } document)
            return;
        var findPredicate = new FindPredicate(findOptions, FindDisplaySettings(document, _state.ReplicateIndex));
        var results = findPredicate.FindAll(new SilentProgressMonitor(), document).ToList();
        if (results.Count == 0)
        {
            _ = MessageDialog.ShowAsync(owner, findOptions.GetNotFoundMessage(), AppName);
            return;
        }
        // As SkylineWindow.ShowFindResults: a Find All lists its matches in the view already open
        if (_liveReports.TryGetValue(FIND_RESULTS_ID, out var entry) && entry.View is EditUI.FindResultsView findResults)
            findResults.ChangeResults(results);
        ShowLiveReport(FIND_RESULTS_ID, "Find Results", () => new EditUI.FindResultsView(results, findResult =>
        {
            if (_state != null)
                DisplayFindResult(_state.Document, findResult);
        }));
    }

    // The text of the targets as the tree shows them, which Find matches against
    private static DisplaySettings FindDisplaySettings(SrmDocument document, int replicateIndex)
    {
        return new DisplaySettings(new NormalizedValueCalculator(document), null, false, replicateIndex,
            NormalizeOption.RatioToFirstStandard(document.Settings));
    }

    /// <summary>
    /// As SkylineWindow.DisplayFindResult: selects the node and the replicate where the match is, and shows
    /// the Results Grid for a match in a replicate's note or annotation.
    /// </summary>
    private void DisplayFindResult(SrmDocument document, FindResult findResult)
    {
        if (findResult.FindMatch == null || BookmarkEnumerator.TryGet(document, findResult.Bookmark) is not { } bookmarkEnumerator)
            return;
        Select(new[] { bookmarkEnumerator.IdentityPath });
        if (bookmarkEnumerator.ResultsIndex >= 0)
            SelectReplicate(bookmarkEnumerator.ResultsIndex);
        bool isAnnotationOrNote = findResult.FindMatch.AnnotationName != null || findResult.FindMatch.Note;
        if (isAnnotationOrNote && findResult.Bookmark.ChromFileInfoId != null)
            ShowResultsGrid();
    }

    /// <summary>View > Live Reports, with Skyline's items in Skyline's order.</summary>
    private MenuItem CreateLiveReportsMenu()
    {
        var liveReports = new MenuItem { Header = "Li_ve Reports" };
        liveReports.Items.Add(LiveReportItem("_Document Grid", "DocumentGridForm", "Document Grid", () => new DocumentGridView()));
        liveReports.Items.Add(LiveReportItem("_Audit Log", AUDIT_LOG_ID, "Audit Log", () => new AuditLogView()));
        liveReports.Items.Add(_groupComparisonsMenu);
        var resultsGrid = new MenuItem { Header = "_Results Grid" };
        resultsGrid.Click += (_, _) => ShowResultsGrid();
        liveReports.Items.Add(resultsGrid);
        liveReports.Items.Add(LiveReportItem("_Candidate Peaks", "CandidatePeakForm", "Candidate Peaks", () => new CandidatePeaksView()));
        liveReports.Items.Add(_listsMenu);
        liveReports.Items.Add(LiveReportItem("_Spectrum Grid", "SpectrumGridForm", "Spectrum Grid", () => new SpectrumGridView()));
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
        peakAreas.Items.Add(LiveReportItem("CV _2D Histogram", "GraphSummary:PeakAreaCVHistogram2D",
                                           "Peak Areas - CV 2D Histogram", () => new AreaCVHistogram2DView()));
        peakAreas.Items.Add(LiveReportItem("Relative _Abundance", "GraphSummary:PeakAreaRelativeAbundance",
                                           "Peak Areas - Relative Abundance", () => new RelativeAbundanceView()));
        peakAreas.Items.Add(LiveReportItem("Relative Abundance _Comparison", "GraphSummary:PeakAreaAbundanceComparison",
                                           "Peak Areas - Relative Abundance Comparison", () => new AbundanceComparisonView()));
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
        retentionTimes.Items.Add(LiveReportItem("_Scheduling", "GraphSummary:RetentionTimeScheduling",
                                                "Retention Times - Scheduling", () => new RetentionTimeSchedulingView()));
        var alignment = new MenuItem { Header = "Ali_gnment" };
        alignment.Click += (_, _) => ShowAlignmentForm();
        retentionTimes.Items.Add(alignment);
        return retentionTimes;
    }

    // As SkylineWindow.ShowRetentionTimeAlignmentForm: the one already open, or a new one
    private void ShowAlignmentForm()
    {
        if (OwnedWindows.OfType<AlignmentForm>().FirstOrDefault() is { } open)
            open.Activate();
        else
            new AlignmentForm(this).Show(this);
    }

    /// <summary>View > Auto-Zoom, as ViewMenu's: whether the chromatogram graphs show all of each chromatogram or zoom to its peak.</summary>
    private MenuItem CreateAutoZoomMenu()
    {
        var autoZoom = new MenuItem { Header = "Auto-_Zoom" };
        var none = AutoZoomItem("_None", ChromatogramView.AUTO_ZOOM_NONE, new KeyGesture(Key.F11, KeyModifiers.Shift));
        var bestPeak = AutoZoomItem("_Best Peak", ChromatogramView.AUTO_ZOOM_PEAK, new KeyGesture(Key.F11));
        // As ViewMenu's autoZoomRTWindowMenuItem and autoZoomBothMenuItem, which need a retention time predictor
        var window = AutoZoomItem("_Retention Time Window", ChromatogramView.AUTO_ZOOM_WINDOW, new KeyGesture(Key.F11, KeyModifiers.Control));
        var both = AutoZoomItem("B_oth", ChromatogramView.AUTO_ZOOM_BOTH, new KeyGesture(Key.F11, KeyModifiers.Control | KeyModifiers.Shift));
        autoZoom.Items.Add(none);
        autoZoom.Items.Add(bestPeak);
        autoZoom.Items.Add(window);
        autoZoom.Items.Add(both);
        autoZoom.SubmenuOpened += (_, _) =>
        {
            bool hasRt = Document?.Settings.PeptideSettings.Prediction.RetentionTime != null;
            window.IsEnabled = both.IsEnabled = hasRt;
            none.IsChecked = Settings.Default.AutoZoomChromatogram == ChromatogramView.AUTO_ZOOM_NONE;
            bestPeak.IsChecked = Settings.Default.AutoZoomChromatogram == ChromatogramView.AUTO_ZOOM_PEAK;
            window.IsChecked = Settings.Default.AutoZoomChromatogram == ChromatogramView.AUTO_ZOOM_WINDOW;
            both.IsChecked = Settings.Default.AutoZoomChromatogram == ChromatogramView.AUTO_ZOOM_BOTH;
        };
        return autoZoom;
    }

    /// <summary>
    /// View > Transitions: which of a precursor's transitions the chromatogram and replicate graphs show, as
    /// Skyline's ViewMenu offers them. Single shows the selected transition alone, with its optimization steps.
    /// </summary>
    private MenuItem CreateTransitionsMenu()
    {
        var transitions = new MenuItem { Header = "_Transitions" };
        var items = new[]
        {
            TransitionsItem("_All", TransitionDisplay.All),
            TransitionsItem("_Single", TransitionDisplay.Single),
            TransitionsItem("_Precursors", TransitionDisplay.Precursors),
            TransitionsItem("Pro_ducts", TransitionDisplay.Products),
            TransitionsItem("_Total", TransitionDisplay.Total),
        };
        foreach (var item in items)
            transitions.Items.Add(item.Item);
        // As ViewMenu's basePeakMenuItem and ticMenuItem: the whole-file chromatograms, shown only when the
        // results stored them
        var allIonsSeparator = new Separator();
        var allIons = new[]
        {
            AllIonsItem("_Base Peak", ChromatogramView.DISPLAY_BASE_PEAK),
            AllIonsItem("T_IC", ChromatogramView.DISPLAY_TIC),
        };
        transitions.Items.Add(allIonsSeparator);
        foreach (var item in allIons)
            transitions.Items.Add(item.Item);
        // As ViewMenu's qcMenuItem, whose items are the traces of the results
        var qcTraces = new MenuItem { Header = "Q_C" };
        transitions.Items.Add(qcTraces);
        // As ViewMenu's splitGraphMenuItem: precursor and product ions in separate panes
        var splitGraph = CommandItem("Split _Graph", null, () =>
        {
            ChromatogramView.SplitGraph = !ChromatogramView.SplitGraph;
            if (_state != null)
                SetState(_state);
        });
        splitGraph.ToggleType = MenuItemToggleType.CheckBox;
        var onlyQuantitative = CommandItem("Only _Quantitative", null, () =>
        {
            Settings.Default.ShowQuantitativeOnly = !Settings.Default.ShowQuantitativeOnly;
            RefreshViews();
        });
        onlyQuantitative.ToggleType = MenuItemToggleType.CheckBox;
        transitions.Items.Add(new Separator());
        transitions.Items.Add(onlyQuantitative);
        transitions.Items.Add(splitGraph);
        transitions.SubmenuOpened += (_, _) =>
        {
            var current = TransitionDisplayExtensions.FromPersistedString(Settings.Default.ShowTransitionGraphs);
            bool allIonsShown = ChromatogramView.AllIonsExtractor.HasValue;
            foreach (var item in items)
                item.Item.IsChecked = !allIonsShown && item.Display == current;
            var settings = Document?.Settings;
            bool showAllIons = settings is { HasResults: true } && settings.MeasuredResults.HasAllIonsChromatograms;
            allIonsSeparator.IsVisible = showAllIons;
            qcTraces.Items.Clear();
            foreach (string traceName in showAllIons ? settings!.MeasuredResults.QcTraceNames : Array.Empty<string>())
            {
                var item = new MenuItem
                {
                    Header = traceName.Replace("_", "__"), ToggleType = MenuItemToggleType.Radio, IsChecked = ChromatogramView.IsQcTraceShown(traceName),
                };
                item.Click += (_, _) =>
                {
                    ChromatogramView.ShowQcTrace(traceName);
                    RefreshViews();
                };
                qcTraces.Items.Add(item);
            }
            qcTraces.IsVisible = qcTraces.Items.Count > 0;
            foreach (var item in allIons)
            {
                item.Item.IsVisible = showAllIons;
                item.Item.IsChecked = item.Display == Settings.Default.ShowTransitionGraphs;
            }
            splitGraph.IsChecked = ChromatogramView.SplitGraph;
            onlyQuantitative.IsChecked = Settings.Default.ShowQuantitativeOnly;
        };
        return transitions;
    }

    /// <summary>Draws the graphs and reports again after a change of the settings they are drawn by.</summary>
    public void RefreshViews()
    {
        if (_state != null)
            SetState(_state);
    }

    private (MenuItem Item, string Display) AllIonsItem(string header, string display)
    {
        var item = CommandItem(header, null, () =>
        {
            Settings.Default.ShowTransitionGraphs = display;
            if (_state != null)
                SetState(_state);
        });
        item.ToggleType = MenuItemToggleType.Radio;
        return (item, display);
    }

    /// <summary>
    /// View > Transform, as ViewMenu's transformChromMenuItem: how the chromatogram graphs show their points,
    /// the same choice as the graphs' own Transform menu.
    /// </summary>
    private MenuItem CreateTransformMenu()
    {
        var transform = new MenuItem { Header = "Tra_nsform" };
        var items = new[]
        {
            ("_None", TransformChrom.raw),
            ("_Interpolated", TransformChrom.interpolated),
            ("_Second Derivative", TransformChrom.craw2d),
            ("Savitzky-_Golay Smoothing", TransformChrom.savitzky_golay),
        }.Select(choice =>
        {
            var item = CommandItem(choice.Item1, null, () =>
            {
                Settings.Default.TransformTypeChromatogram = choice.Item2.ToString();
                if (_state != null)
                    SetState(_state);
            });
            item.ToggleType = MenuItemToggleType.Radio;
            return (Item: item, Transform: choice.Item2);
        }).ToList();
        foreach (var item in items)
            transform.Items.Add(item.Item);
        transform.SubmenuOpened += (_, _) =>
        {
            foreach (var item in items)
                item.Item.IsChecked = item.Transform == ChromatogramView.Transform;
        };
        return transform;
    }

    private (MenuItem Item, TransitionDisplay Display) TransitionsItem(string header, TransitionDisplay display)
    {
        var item = CommandItem(header, null, () =>
        {
            Settings.Default.ShowTransitionGraphs = display.ToPersistedString();
            if (_state != null)
                SetState(_state);
        });
        item.ToggleType = MenuItemToggleType.Radio;
        return (item, display);
    }

    private MenuItem AutoZoomItem(string header, string autoZoom, KeyGesture gesture)
    {
        var item = CommandItem(header, gesture, () =>
        {
            Settings.Default.AutoZoomChromatogram = autoZoom;
            if (_state != null)
                SetState(_state);
        });
        item.ToggleType = MenuItemToggleType.Radio;
        return item;
    }

    private MenuItem LiveReportItem(string header, string id, string title, Func<ILiveReport> create)
    {
        _reportFactories[id] = (title, create);
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => ShowLiveReport(id, title, create);
        return item;
    }

    /// <summary>The Group Comparisons and Lists submenus, which name the document's own.</summary>
    private void UpdateDocumentMenus(SrmDocument? document)
    {
        var dataSettings = document?.Settings.DataSettings;
        // As ViewMenu.groupComparisonsMenuItem_DropDownOpening: the document's, then Add...
        _groupComparisonsMenu.Items.Clear();
        foreach (var name in dataSettings?.GroupComparisonDefs.Select(def => def.Name) ?? Enumerable.Empty<string>())
        {
            var item = new MenuItem { Header = name.Replace("_", "__") };
            item.Click += (_, _) => ShowGroupComparisonWindow(name);
            _groupComparisonsMenu.Items.Add(item);
        }
        if (_groupComparisonsMenu.Items.Count > 0)
            _groupComparisonsMenu.Items.Add(new Separator());
        var addGroupComparison = new MenuItem { Header = "_Add..." };
        addGroupComparison.Click += (_, _) => AddGroupComparison();
        _groupComparisonsMenu.Items.Add(addGroupComparison);
        FillSubmenu(_listsMenu, dataSettings?.Lists.Select(list => list.ListName), "(none)",
                    name => ShowLiveReport("ListGridForm:" + name, name, () => new ListGridView(name)));
        // As ViewMenu's listsMenuItem: Define New List comes first, before the document's lists
        var defineNewList = new MenuItem { Header = "_Define New List..." };
        defineNewList.Click += (_, _) => AddListDefinition();
        _listsMenu.Items.Insert(0, defineNewList);
    }

    /// <summary>
    /// As SkylineWindow.AddListDefinition: a new list, designed in a <see cref="SettingsUI.ListDesigner"/>, joins the saved
    /// lists and the document's.
    /// </summary>
    private void AddListDefinition()
    {
        if (Document == null)
        {
            _status.Text = "Open a Skyline document with File > Open.";
            return;
        }
        new SettingsUI.ListDesigner(ListData.EMPTY, Settings.Default.ListDefList).ShowDialog<ListData?>(this).ContinueWith(task =>
        {
            var listData = task.Result;
            if (listData == null || Document == null)
                return;
            try
            {
                Settings.Default.ListDefList = Settings.Default.ListDefList.ChangeAdd(listData);
                _documentWindow.ModifyDocument("Add Fold Change",
                    doc => doc.ChangeSettings(doc.Settings.ChangeDataSettings(doc.Settings.DataSettings.AddListDef(listData))),
                    AuditLogEntry.SettingsLogFunction);
            }
            catch (Exception e)
            {
                _ = MessageDialog.ShowAsync(this, "Failed to add the list: " + e.Message, AppName);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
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
            IDockable dockable = view is Controls.FilesTreeView
                ? new Tool { Id = id, Title = title, Content = view }
                : new Document { Id = id, Title = title, Content = view };
            if (view is ReportGridView grid)
            {
                if (string.IsNullOrEmpty(grid.DataGridTitle))
                    grid.DataGridTitle = title;
                grid.DefaultOwner = this;
                string gridId = id;
                grid.HeatMapRequested += g => ShowHeatMap(gridId, g);
                grid.PcaPlotRequested += g => ShowPcaPlot(gridId, g);
                // As DocumentGridForm, whose title, and the Audit Log's, names the report shown
                if (view is DocumentGridView or AuditLogView)
                    grid.ReportNameChanged += reportName => dockable.Title = reportName == null ? title : title + ": " + reportName;
            }
            if (view is ResultsGridView resultsGrid)
                resultsGrid.ReplicateChosen += SelectReplicate;
            if (view is ChromatogramView chromatogram)
            {
                chromatogram.PeakChangeRequested += ChangePeak;
                chromatogram.PeakPicked += PickPeak;
                chromatogram.Zoomed += SynchronizeZoom;
                chromatogram.ApplyPeakRequested += subsequent => _integrationMenu.ApplyPeak(subsequent);
                chromatogram.ScanClicked += ShowGraphFullScan;
                chromatogram.SpectrumPicked += PickSpectrum;
                chromatogram.SelectedSpectrum = SelectedSpectrum;
                _chromatogramGraphs.Add((Document)dockable);
            }
            // As SkylineWindow.SynchMzScaleToolStripMenuItemClick: the spectra which can share an m/z range
            if (view is GraphSpectrum { Graph: LibraryMatchView libraryMatch })
            {
                libraryMatch.CanSynchronizeMz = () => FullScanGraph != null;
                libraryMatch.MzRangeChanged += () =>
                {
                    if (Settings.Default.SyncMZScale && libraryMatch.MzRange is { } range)
                        FullScanGraph?.SetMzRange(range);
                };
            }
            if (view is GraphFullScan fullScan)
            {
                fullScan.CanSynchronizeMz = () => LibraryMatchGraph != null;
                fullScan.SharedMzRange = () => Settings.Default.SyncMZScale ? LibraryMatchGraph?.MzRange : null;
                fullScan.MzRangeChanged += () =>
                {
                    if (Settings.Default.SyncMZScale && fullScan.MzRange is { } range)
                        LibraryMatchGraph?.SetMzRange(range);
                };
            }
            if (view is GroupComparisonView groupComparison)
            {
                groupComparison.ShowGraphRequested += ShowFoldChangeBarGraph;
                groupComparison.ShowVolcanoPlotRequested += ShowFoldChangeVolcanoPlot;
            }
            if ((view as GraphView ?? (view as IGraphHost)?.Graph) is { } graph)
            {
                graph.TitleChanged += newTitle => dockable.Title = newTitle;
                graph.DialogOwner = this;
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
            // As in Skyline, the Files view goes behind the targets tree
            _factory.AddDockable(dockable is Tool && _targetsTool.Owner is IDock targetsDock ? targetsDock : _documents, dockable);
            if (_state != null)
                view.Update(_state);
            else
                view.ShowMessage("Open a Skyline document with File > Open.");
        }
        _factory.SetActiveDockable(entry.Dockable);
        _factory.SetFocusedDockable(entry.Dockable.Owner as IDock ?? _documents, entry.Dockable);
    }

    /// <summary>
    /// View > Chromatograms, as Skyline's: an item for each replicate, which shows its chromatogram graph, then
    /// Previous and Next Replicate, and Close and Close All of the chromatogram graphs.
    /// </summary>
    private MenuItem CreateChromatogramsMenu()
    {
        var replicatesEnd = new Separator();
        _chromatogramsMenu.Items.Add(replicatesEnd);
        _chromatogramsMenu.Items.Add(GestureItem("Pre_vious Replicate", new KeyGesture(Key.Up, COMMAND_KEY),
                                                 () => StepReplicate(-1)));
        _chromatogramsMenu.Items.Add(GestureItem("Ne_xt Replicate", new KeyGesture(Key.Down, COMMAND_KEY),
                                                 () => StepReplicate(1)));
        _chromatogramsMenu.Items.Add(new Separator());
        var close = CommandItem("_Close", new KeyGesture(Key.F4, COMMAND_KEY), CloseMostRecentChromatogramGraph);
        _chromatogramsMenu.Items.Add(close);
        _chromatogramsMenu.Items.Add(CommandItem("Close _All", new KeyGesture(Key.F4, COMMAND_KEY | KeyModifiers.Shift),
                                                 CloseAllChromatogramGraphs));
        // As ViewMenu.chromatogramsMenuItem_DropDownOpening: the document's replicates, before the separator
        _chromatogramsMenu.SubmenuOpened += (_, _) =>
        {
            while (!ReferenceEquals(_chromatogramsMenu.Items[0], replicatesEnd))
                _chromatogramsMenu.Items.RemoveAt(0);
            var names = _state?.Document.Settings.MeasuredResults?.Chromatograms.Select(c => c.Name) ?? Enumerable.Empty<string>();
            int index = 0;
            foreach (var name in names)
            {
                var item = new MenuItem { Header = name.Replace("_", "__") };
                item.Click += (_, _) => ShowChromatogramGraph(name);
                _chromatogramsMenu.Items.Insert(index++, item);
            }
            close.IsEnabled = _chromatogramGraphs.Count > 0;
        };
        return _chromatogramsMenu;
    }

    private static string ChromatogramGraphId(string replicate) => CHROMATOGRAM_GRAPH + ":" + replicate;

    /// <summary>
    /// As SkylineWindow.ShowGraphChrom: brings forward the chromatogram graph of the replicate, opening it if it
    /// is not open. Its tab is titled with the replicate, which makes its form id Skyline's: GraphChromatogram:&lt;replicate&gt;
    /// </summary>
    private void ShowChromatogramGraph(string replicate)
    {
        ShowLiveReport(ChromatogramGraphId(replicate), replicate, () => new ChromatogramView { ReplicateName = replicate });
        MoveToMostRecent((Document)_liveReports[ChromatogramGraphId(replicate)].Dockable);
    }

    /// <summary>
    /// As SkylineWindow.graphChromatogram_ClickedChromatogram: shows the scan a point of a chromatogram was extracted
    /// from in the Full Scan window, opening it. UI thread only.
    /// </summary>
    public void ShowGraphFullScan(ChromatogramScan scan)
    {
        if (scan.ScanIndex < 0)
        {
            _ = Alerts.MessageDlg.Show(this, string.Format("The raw file must be re-imported in order to show full scans: {0}",
                scan.ScanProvider.DataFilePath));
            return;
        }
        ShowLiveReport(FULL_SCAN_GRAPH, "Full Scan", () => new GraphFullScan());
        FullScanGraph?.ShowScan(scan);
    }

    /// <summary>As SkylineWindow.DestroyGraphFullScan.</summary>
    private void CloseFullScanGraph()
    {
        if (_liveReports.TryGetValue(FULL_SCAN_GRAPH, out var entry))
            _factory.CloseDockable(entry.Dockable);
    }

    private LibraryMatchView? LibraryMatchGraph =>
        _liveReports.Values.Select(entry => entry.View).OfType<GraphSpectrum>().FirstOrDefault()?.Graph as LibraryMatchView;

    /// <summary>The Full Scan window, or null when it is not open.</summary>
    public GraphFullScan? FullScanGraph =>
        _liveReports.TryGetValue(FULL_SCAN_GRAPH, out var entry) ? entry.View as GraphFullScan : null;

    /// <summary>
    /// Shows the scan of a time on a chromatogram of the replicate chosen, as clicking it there does: that of a
    /// transition, or, for none, of the transition most intense then. False when no chromatogram shown can show it.
    /// UI thread only.
    /// </summary>
    public bool ShowFullScan(double retentionTime, Identity? transitionId)
    {
        var chromatograms = _state?.Document.Settings.MeasuredResults?.Chromatograms;
        if (chromatograms == null || _state!.ReplicateIndex < 0 || _state.ReplicateIndex >= chromatograms.Count)
            return false;
        string replicate = chromatograms[_state.ReplicateIndex].Name;
        ShowChromatogramGraph(replicate);
        return _liveReports[ChromatogramGraphId(replicate)].View is ChromatogramView view && view.ClickTime(retentionTime, transitionId);
    }

    /// <summary>
    /// As SkylineWindow.comboResults_SelectedIndexChanged: the chromatogram graph of the replicate chosen comes
    /// forward, opening when no chromatogram graph is open. With none of its own, the least recently shown graph
    /// changes to show it, as Skyline's does once it has as many graphs as it allows, without taking its pane
    /// from the window the user works in.
    /// </summary>
    private void ShowChromatogramGraphOf(string replicate)
    {
        if (_liveReports.TryGetValue(ChromatogramGraphId(replicate), out var entry))
        {
            _factory.SetActiveDockable(entry.Dockable);
            MoveToMostRecent((Document)entry.Dockable);
        }
        else if (_chromatogramGraphs.Count > 0)
        {
            var graph = _chromatogramGraphs[0];
            RetitleChromatogramGraph(graph, replicate);
            MoveToMostRecent(graph);
        }
        else
        {
            var focused = FocusManager?.GetFocusedElement();
            ShowChromatogramGraph(replicate);
            // The replicate list keeps the focus, as Skyline's does
            focused?.Focus();
        }
    }

    /// <summary>Changes a chromatogram graph to show <paramref name="replicate"/>, titled with its name.</summary>
    private void RetitleChromatogramGraph(Document graph, string replicate)
    {
        var view = (ChromatogramView)_liveReports[graph.Id!].View;
        _liveReports.Remove(graph.Id!);
        graph.Id = ChromatogramGraphId(replicate);
        graph.Title = replicate;
        _liveReports.Add(graph.Id, (graph, view));
        view.ReplicateName = replicate;
        if (_state != null)
            view.Update(_state);
    }

    /// <summary>
    /// As SkylineWindow.OnDocumentUIChanged when the results change: a replicate renamed keeps its chromatogram
    /// graph, titled with its new name.
    /// </summary>
    private void RenameChromatogramGraphs(SrmDocument? before, SrmDocument document)
    {
        var resultsBefore = before?.Settings.MeasuredResults;
        var results = document.Settings.MeasuredResults;
        if (resultsBefore == null || results == null || ReferenceEquals(resultsBefore, results))
            return;
        foreach (var graph in _chromatogramGraphs.ToList())
        {
            string name = ((ChromatogramView)_liveReports[graph.Id!].View).ReplicateName;
            if (resultsBefore.TryGetChromatogramSet(name, out var setBefore, out _) &&
                results.TryGetChromatogramSet(setBefore.Id.GlobalIndex, out var set, out _) &&
                !Equals(set.Name, name) && !_liveReports.ContainsKey(ChromatogramGraphId(set.Name)))
            {
                RetitleChromatogramGraph(graph, set.Name);
            }
        }
    }

    /// <summary>
    /// As SkylineWindow.OnDocumentUIChanged when a change adds replicates: a chromatogram graph for each new
    /// replicate, while fewer than Skyline's most chromatogram graphs are open, with the first of them on top.
    /// The focus stays where it was.
    /// </summary>
    private void ShowNewChromatogramGraphs(SrmDocument? before, SrmDocument document)
    {
        var results = document.Settings.MeasuredResults;
        var resultsBefore = before?.Settings.MeasuredResults;
        if (results == null || ReferenceEquals(results, resultsBefore))
            return;
        var replicatesBefore = resultsBefore?.Chromatograms.Select(set => set.Id.GlobalIndex).ToHashSet() ?? new HashSet<int>();
        var added = results.Chromatograms.Where(set => !replicatesBefore.Contains(set.Id.GlobalIndex))
            .Select(set => set.Id.GlobalIndex).ToList();
        if (added.Count == 0)
            return;
        var focused = FocusManager?.GetFocusedElement();
        string? first = null;
        foreach (int globalIndex in added)
        {
            if (!results.TryGetChromatogramSet(globalIndex, out var set, out _) ||
                _liveReports.ContainsKey(ChromatogramGraphId(set.Name)))
            {
                continue;
            }
            if (_chromatogramGraphs.Count >= Settings.Default.MaxChromatogramGraphs)
                break;
            ShowChromatogramGraph(set.Name);
            first ??= set.Name;
        }
        if (first == null)
            return;
        // The first is on top, since it gets its chromatograms first
        ShowChromatogramGraph(first);
        focused?.Focus();
    }

    /// <summary>
    /// As BackgroundLoader.CloseRemovedStreams for the window: closes the results caches the window showed that the
    /// document it shows now no longer has. A graph drawn from the earlier document, after the results loader closed
    /// those caches, opened them again, and an open cache keeps an import from replacing its file.
    /// </summary>
    private static void CloseRemovedCacheStreams(SrmDocument? before, SrmDocument document)
    {
        var streamsBefore = before?.Settings.MeasuredResults?.ReadStreams;
        if (streamsBefore == null)
            return;
        var streamsNow = (document.Settings.MeasuredResults?.ReadStreams ?? Enumerable.Empty<IPooledStream>())
            .Select(stream => stream.GlobalIndex).ToHashSet();
        foreach (var stream in streamsBefore.Where(stream => !streamsNow.Contains(stream.GlobalIndex)))
            stream.CloseStream();
    }

    /// <summary>View > Chromatograms > Previous or Next Replicate: the replicate before or after the one chosen.</summary>
    private void StepReplicate(int step)
    {
        int index = _replicates.SelectedIndex + step;
        if (_replicates.SelectedIndex >= 0 && 0 <= index && index < _replicates.ItemCount)
            SelectReplicate(index);
    }

    private void MoveToMostRecent(Document graph)
    {
        _chromatogramGraphs.Remove(graph);
        _chromatogramGraphs.Add(graph);
    }

    /// <summary>View > Chromatograms > Close, as SkylineWindow.CloseMostRecentChromatogram.</summary>
    private void CloseMostRecentChromatogramGraph()
    {
        if (_chromatogramGraphs.Count == 0)
            return;
        _factory.CloseDockable(_chromatogramGraphs[^1]);
        if (_chromatogramGraphs.LastOrDefault() is { } next)
            _factory.SetActiveDockable(next);
    }

    /// <summary>View > Chromatograms > Close All, as SkylineWindow.CloseAllChromatograms.</summary>
    private void CloseAllChromatogramGraphs()
    {
        foreach (var graph in _chromatogramGraphs.ToList())
            _factory.CloseDockable(graph);
    }

    /// <summary>As SkylineWindow.UpdateGraphPanes: the graph of a replicate the document no longer has closes.</summary>
    private void CloseRemovedChromatogramGraphs(SrmDocument document)
    {
        var replicates = document.Settings.MeasuredResults?.Chromatograms.Select(c => c.Name).ToHashSet() ?? new HashSet<string>();
        foreach (var graph in _chromatogramGraphs.Where(graph => !replicates.Contains(graph.Title)).ToList())
            _factory.CloseDockable(graph);
        _chromatogramItem.IsEnabled = _chromatogramsMenu.IsEnabled = replicates.Count > 0;
        if (replicates.Count == 0)
            CloseFullScanGraph();
    }

    /// <summary>
    /// As EditMenu.RemovePeakInternal for each precursor: its peak removed in the file of the replicate, and in the
    /// replicates whose integration is synchronized with it, as <see cref="PeakBoundsChange.RemovePeak"/> does.
    /// </summary>
    public static SrmDocument RemovePeaks(SrmDocument document, IEnumerable<IdentityPath> groupPaths, string replicateName,
        MsDataFileUri filePath)
    {
        if (!document.Settings.HasResults ||
            !document.Settings.MeasuredResults.TryGetChromatogramSet(replicateName, out var chromSet, out int resultsIndex) ||
            chromSet.FindFile(filePath) is not { } fileId)
        {
            return document;
        }
        foreach (var groupPath in groupPaths)
        {
            if (document.FindNode(groupPath) is TransitionGroupDocNode nodeGroup)
                document = PeakBoundsChange.RemovePeak(document, resultsIndex, fileId, groupPath, nodeGroup, null);
        }
        return document;
    }

    /// <summary>The file whose chromatograms the replicate's chromatogram graph shows, or null without one.</summary>
    public MsDataFileUri? ChromatogramFilePath(string replicateName) =>
        _chromatogramGraphs.Select(graph => graph.Content).OfType<ChromatogramView>()
            .FirstOrDefault(view => view.ReplicateName == replicateName)?.FilePath;

    /// <summary>
    /// As SkylineWindow's change of a peak picked or removed in a chromatogram graph: the peak of each of the
    /// precursors is integrated between the new times in the replicate's file, with its precursors of matching
    /// retention time and its synchronized replicates as <see cref="PeakBoundsChange"/> does, or removed, as one
    /// change of the document. Times are not aligned between files, as Skyline aligns them only while its
    /// chromatogram graphs are aligned.
    /// </summary>

    private void ChangePeak(ChromatogramView.PeakChange change)
    {
        bool remove = !change.StartTime.HasValue;
        _documentWindow.ModifyDocument(remove ? "Remove peak" : "Change peak",
            doc => remove
                ? RemovePeaks(doc, change.PrecursorPaths, change.ReplicateName, change.FilePath)
                : PeakBoundsChange.ChangePeakBounds(doc, change.PrecursorPaths.SelectMany(path =>
                {
                    // As SkylineWindow.ChangePeakBounds with GetSynchronizedPeakBoundChanges
                    var peakBoundsChange = new PeakBoundsChange(path, null, change.ReplicateName, change.FilePath,
                        change.StartTime, change.EndTime, null);
                    return new[] { peakBoundsChange }.Concat(PeakBoundsChange.GetSynchronizedChanges(doc, peakBoundsChange, null));
                }).ToList()),
            docPair => remove
                ? pwiz.Skyline.Model.AuditLog.AuditLogEntry.CreateSimpleEntry(pwiz.Skyline.Model.AuditLog.MessageType.removed_peak_from,
                    docPair.OldDocumentType,
                    pwiz.Skyline.Model.AuditLog.AuditLogEntry.GetNodeName(docPair.OldDoc, docPair.OldDoc.FindNode(change.PrecursorPaths[0])),
                    change.ReplicateName)
                : change.PrecursorPaths.Count == 1
                    ? pwiz.Skyline.Model.AuditLog.AuditLogEntry.CreateSimpleEntry(pwiz.Skyline.Model.AuditLog.MessageType.changed_peak_bounds_of,
                        docPair.OldDocumentType,
                        pwiz.Skyline.Model.AuditLog.AuditLogEntry.GetNodeName(docPair.OldDoc, docPair.OldDoc.FindNode(change.PrecursorPaths[0])))
                        .ChangeAllInfo(PeakBoundsMessages(docPair.OldDoc, change))
                    : pwiz.Skyline.Model.AuditLog.AuditLogEntry.CreateSimpleEntry(pwiz.Skyline.Model.AuditLog.MessageType.changed_peak_bounds,
                        docPair.OldDocumentType));
    }

    /// <summary>
    /// As SkylineWindow's change of a peak chosen by its label in a chromatogram graph: that peak integrated in the
    /// replicate's file, with the synchronized replicates and the precursors of matching retention time.
    /// </summary>
    private void PickPeak(ChromatogramView.PeakPick pick)
    {
        _documentWindow.ModifyDocument(string.Format(CultureInfo.CurrentCulture, "Pick peak {0:F01}", pick.Time),
            doc => PeakBoundsChange.PickPeak(doc, pick.PrecursorPath, pick.ReplicateName, pick.FilePath, pick.TransitionId, pick.Time, null),
            docPair =>
            {
                var precursor = (TransitionGroupDocNode)docPair.OldDoc.FindNode(pick.PrecursorPath);
                DocNode node = pick.TransitionId == null ? precursor : precursor.FindNode(pick.TransitionId);
                return pwiz.Skyline.Model.AuditLog.AuditLogEntry.CreateSimpleEntry(pwiz.Skyline.Model.AuditLog.MessageType.picked_peak,
                    docPair.OldDocumentType, pwiz.Skyline.Model.AuditLog.AuditLogEntry.GetNodeName(docPair.OldDoc, node),
                    pick.ReplicateName, pick.Time.ToString("#.0", CultureInfo.CurrentCulture));
            });
    }

    private void SynchronizeZoom(ChromatogramView source, Pwiz.Graph.XRangeChangedEventArgs e)
    {
        if (!Settings.Default.AutoZoomAllChromatograms)
            return;
        foreach (var view in _chromatogramGraphs.Select(graph => graph.Content).OfType<ChromatogramView>()
                     .Where(view => !ReferenceEquals(view, source)))
        {
            view.SynchronizeZoom(source, e);
        }
    }

    /// <summary>
    /// The detail messages of a change of the peak of one precursor: its start and its end, each from the time it
    /// had in <paramref name="document"/> to its new time.
    /// </summary>
    private static IList<pwiz.Skyline.Model.AuditLog.MessageInfo> PeakBoundsMessages(SrmDocument document, ChromatogramView.PeakChange change)
    {
        var name = pwiz.Skyline.Model.AuditLog.AuditLogEntry.GetNodeName(document, document.FindNode(change.PrecursorPaths[0]));
        float? startTime = null, endTime = null;
        if (document.FindNode(change.PrecursorPaths[0]) is TransitionGroupDocNode { Results: not null } precursor &&
            document.Settings.MeasuredResults!.TryGetChromatogramSet(change.ReplicateName, out _, out int replicateIndex) &&
            precursor.Results[replicateIndex].FirstOrDefault(info => info.OptimizationStep == 0) is { } chromInfo)
        {
            startTime = chromInfo.StartRetentionTime;
            endTime = chromInfo.EndRetentionTime;
        }
        return new[]
        {
            new pwiz.Skyline.Model.AuditLog.MessageInfo(pwiz.Skyline.Model.AuditLog.MessageType.changed_peak_start_all,
                document.DocumentType, name, change.ReplicateName,
                pwiz.Skyline.Model.AuditLog.LogMessage.RoundDecimal(startTime, 2),
                pwiz.Skyline.Model.AuditLog.LogMessage.RoundDecimal(change.StartTime, 2)),
            new pwiz.Skyline.Model.AuditLog.MessageInfo(pwiz.Skyline.Model.AuditLog.MessageType.changed_peak_end_all,
                document.DocumentType, name, change.ReplicateName,
                pwiz.Skyline.Model.AuditLog.LogMessage.RoundDecimal(endTime, 2),
                pwiz.Skyline.Model.AuditLog.LogMessage.RoundDecimal(change.EndTime, 2))
        };
    }

    /// <summary>View > Arrange Graphs, as Skyline's: the open graphs and grids laid out in panes.</summary>
    private MenuItem CreateArrangeGraphsMenu()
    {
        var arrange = new MenuItem { Header = "_Arrange Graphs" };
        var tiled = new MenuItem { Header = "_Tiled", InputGesture = new KeyGesture(Key.T, COMMAND_KEY | KeyModifiers.Shift) };
        tiled.Click += (_, _) => ArrangeGraphs(DisplayGraphsType.Tiled);
        var column = new MenuItem { Header = "_Column" };
        column.Click += (_, _) => ArrangeGraphs(DisplayGraphsType.Column);
        var row = new MenuItem { Header = "_Row" };
        row.Click += (_, _) => ArrangeGraphs(DisplayGraphsType.Row);
        var tabbed = new MenuItem { Header = "T_abbed", InputGesture = new KeyGesture(Key.T, COMMAND_KEY | KeyModifiers.Alt) };
        tabbed.Click += (_, _) => ArrangeGraphsTabbed();
        var grouped = new MenuItem { Header = "_Grouped..." };
        grouped.Click += (_, _) => ArrangeGraphsGrouped();
        arrange.Items.Add(tiled);
        arrange.Items.Add(column);
        arrange.Items.Add(row);
        arrange.Items.Add(tabbed);
        arrange.Items.Add(grouped);
        return arrange;
    }

    // The share of the window a panel docked at an edge of it takes
    private const double EDGE_PROPORTION = 0.3;

    /// <summary>
    /// Moves a panel to a pane of its own along an edge of the window, beside everything else the window shows,
    /// as dragging the panel's tab to the docking indicator of that edge does. UI thread only.
    /// </summary>
    public void DockAtEdge(IDockable dockable, DockOperation edge)
    {
        // The rest keeps most of the window
        if (_dockLayout.VisibleDockables?.FirstOrDefault() is IDock all)
            DockAtSide(dockable, all, edge, EDGE_PROPORTION);
    }

    /// <summary>
    /// Moves a panel to a pane of its own at a side of the pane that shows another panel, the two sharing the
    /// space evenly, as dragging the panel's tab to a docking indicator of that pane does. UI thread only.
    /// </summary>
    public void DockBeside(IDockable dockable, IDockable other, DockOperation side)
    {
        if (!ReferenceEquals(dockable, other) && other.Owner is IDock otherPane)
            DockAtSide(dockable, otherPane, side, 0.5);
    }

    private void DockAtSide(IDockable dockable, IDock beside, DockOperation side, double proportion)
    {
        _factory.RemoveDockable(dockable, true);
        var pane = new DocumentDock
        {
            Id = "Docked" + dockable.Id,
            CanCreateDocument = false,
            VisibleDockables = _factory.CreateList(dockable),
            ActiveDockable = dockable,
        };
        double share = double.IsNaN(beside.Proportion) ? 1 : beside.Proportion;
        if (ReferenceEquals(beside, GraphArea))
        {
            // A pane beside the whole graph area stays in it, as Skyline keeps it in the document zone, rather
            // than joining the row of side panes
            var area = new ProportionalDock
            {
                Orientation = side is DockOperation.Top or DockOperation.Bottom ? DockOrientation.Vertical : DockOrientation.Horizontal,
                Proportion = beside.Proportion,
                VisibleDockables = _factory.CreateList<IDockable>(beside),
            };
            _layout.VisibleDockables![_layout.VisibleDockables.IndexOf(beside)] = area;
            _factory.InitDockable(area, _layout);
        }
        _factory.SplitToDock(beside, pane, side);
        // The two together take the place of the one, whose share of its own surroundings the split has
        if (beside.Owner is IDock split)
            split.Proportion = share;
        beside.Proportion = 1 - proportion;
        pane.Proportion = proportion;
        _factory.SetActiveDockable(dockable);
        _factory.SetFocusedDockable(pane, dockable);
    }

    /// <summary>
    /// The part of the layout between the left and right panes, where the graphs and grids open: the middle of the
    /// five parts of the main row, which are the left panes, a splitter, this, a splitter and the right panes.
    /// </summary>
    private IDockable GraphArea => _layout.VisibleDockables![2];

    /// <summary>
    /// The graphs and grids open in the graph area, as SkylineWindow.GetArrangeableGraphs: in the order they are
    /// placed, top to bottom and left to right, or in the order Skyline lists them, which puts the library match
    /// first, then the retention time and peak area graphs, then the chromatograms.
    /// </summary>
    private List<IDockable> GetArrangeableGraphs(GroupGraphsOrder order, bool reversed)
    {
        var graphArea = GraphArea;
        var graphs = (graphArea is IDock dock ? _factory.Find(dock, dockable => dockable is IDocument) : new[] { graphArea })
            .Where(dockable => !ReferenceEquals(dockable, _summaryDocument)).Distinct().ToList();
        if (order != GroupGraphsOrder.Position)
            graphs = graphs.OrderBy(graph => DocumentOrder(graph.Id)).ToList();
        if (reversed)
            graphs.Reverse();
        return graphs;
    }

    private static int DocumentOrder(string? id)
    {
        string[] kinds = { "GraphSpectrum", "GraphSummary:RetentionTime", "GraphSummary:PeakArea", "GraphChromatogram" };
        int index = Array.FindIndex(kinds, kind => id?.StartsWith(kind, StringComparison.Ordinal) ?? false);
        return index < 0 ? kinds.Length : index;
    }

    private GroupGraphsOrder ArrangeGraphsOrder => Enum.TryParse(Settings.Default.ArrangeGraphsOrder, out GroupGraphsOrder order) ? order : GroupGraphsOrder.Position;

    /// <summary>View > Arrange Graphs > Tiled, Row or Column: each graph in its own pane.</summary>
    private void ArrangeGraphs(DisplayGraphsType displayType)
    {
        var graphs = GetArrangeableGraphs(ArrangeGraphsOrder, Settings.Default.ArrangeGraphsReversed);
        if (graphs.Count >= 2)
            ArrangeGraphsGrouped(graphs, graphs.Count, GroupGraphsType.separated, displayType);
    }

    /// <summary>View > Arrange Graphs > Tabbed: every graph a tab of one pane.</summary>
    private void ArrangeGraphsTabbed()
    {
        var graphs = GetArrangeableGraphs(ArrangeGraphsOrder, Settings.Default.ArrangeGraphsReversed);
        if (graphs.Count >= 2)
            ArrangeGraphsGrouped(graphs, 1, GroupGraphsType.separated, DisplayGraphsType.Tiled);
    }

    /// <summary>View > Arrange Graphs > Grouped: the graphs dealt among as many panes as the user chooses.</summary>
    private void ArrangeGraphsGrouped()
    {
        int count = GetArrangeableGraphs(GroupGraphsOrder.Position, false).Count;
        var dlg = new ArrangeGraphsGroupedDlg(Math.Max(1, count));
        dlg.ShowDialog<GroupedArrangement?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } arrangement)
                return;
            var graphs = GetArrangeableGraphs(arrangement.GroupOrder, arrangement.Reversed);
            if (graphs.Count >= 2)
                ArrangeGraphsGrouped(graphs, arrangement.Groups, arrangement.GroupType, arrangement.DisplayType);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As SkylineWindow.ArrangeGraphsGrouped: the graphs dealt into <paramref name="groups"/> panes, each a set
    /// of tabs, laid out in one row, one column, or as many rows as keep each pane no more than twice as tall as
    /// it is wide. The document's own tab stays in the first pane.
    /// </summary>
    private void ArrangeGraphsGrouped(IList<IDockable> graphs, int groups, GroupGraphsType groupType, DisplayGraphsType displayType)
    {
        // The panes laid out again focus a graph, which must not choose another replicate; the dock control
        // focuses it when it lays out the panes, after this returns
        _arrangingGraphs = true;
        Dispatcher.UIThread.Post(() => _arrangingGraphs = false, DispatcherPriority.Background);
        var graphArea = GraphArea;
        // The graph area's size, from the window's and the share the side panes take of its width
        double sideShare = _layout.VisibleDockables!.Where(side => !ReferenceEquals(side, graphArea) && side is not IProportionalDockSplitter)
            .Sum(side => double.IsNaN(side.Proportion) ? 0 : side.Proportion);
        double width = Math.Max(1, _dockControl.Bounds.Width * (1 - sideShare));
        double height = Math.Max(1, _dockControl.Bounds.Height);
        var tiles = GraphArrangement.Arrange(graphs, groups, groupType, displayType, width, height);

        // The panes that held the graphs let them go, so that each graph is in just one
        if (graphArea is IDock oldArea)
        {
            foreach (var oldDock in _factory.Find(oldArea, dockable => dockable is IDocumentDock).OfType<IDock>().Append(oldArea).OfType<IDocumentDock>())
                oldDock.VisibleDockables = _factory.CreateList<IDockable>();
        }
        bool isFirst = true;
        int paneNumber = 0;
        IDockable Pane(List<IDockable> paneGraphs)
        {
            var dock = isFirst ? _documents : new DocumentDock { Id = "Documents" + ++paneNumber, CanCreateDocument = false };
            var dockables = isFirst ? paneGraphs.Prepend(_summaryDocument) : paneGraphs;
            isFirst = false;
            dock.VisibleDockables = _factory.CreateList(dockables.ToArray());
            dock.ActiveDockable = paneGraphs[0];
            return dock;
        }
        IDockable Split(IList<IDockable> parts, DockOrientation orientation)
        {
            if (parts.Count == 1)
                return parts[0];
            var split = new List<IDockable>();
            foreach (var part in parts)
            {
                if (split.Count > 0)
                    split.Add(new ProportionalDockSplitter());
                split.Add(part);
            }
            return new ProportionalDock { Orientation = orientation, VisibleDockables = _factory.CreateList(split.ToArray()) };
        }
        var arranged = Split(tiles.Select(rowTiles => Split(rowTiles.Select(Pane).ToList(), DockOrientation.Horizontal)).ToList(),
                             DockOrientation.Vertical);
        arranged.Proportion = graphArea.Proportion;
        int index = _layout.VisibleDockables!.IndexOf(graphArea);
        _layout.VisibleDockables[index] = arranged;
        _factory.InitDockable(arranged, _layout);
    }

    private void SetState(LiveReportState state)
    {
        Menus.SpectrumIonMenu.UpdateLosses(_state?.Document, state.Document);
        _state = state;
        _tree.ReplicateIndex = state.ReplicateIndex;
        UpdateNodeCounts(state.Document, state.Selection.FirstOrDefault());
        // The chromatogram graphs mark the spectrum the Library Match view shows, so it is updated first
        _liveReports.Values.Select(entry => entry.View).OfType<GraphSpectrum>().FirstOrDefault()?.Update(state);
        var selectedSpectrum = SelectedSpectrum;
        foreach (var (_, view) in _liveReports.Values)
        {
            if (view is ChromatogramView chromatogram)
                chromatogram.SelectedSpectrum = selectedSpectrum;
            view.Update(state);
        }
    }

    // As StateProvider.SelectedSpectrum: the spectrum the Library Match view shows, or null when it is not open
    private SpectrumDisplayInfo? SelectedSpectrum =>
        _liveReports.Values.Select(entry => entry.View).OfType<GraphSpectrum>().FirstOrDefault()?.SelectedSpectrum;

    // As SkylineWindow.graphChromatogram_PickedSpectrum
    private void PickSpectrum(MsDataFileUri filePath, double retentionTime)
    {
        const string id = "GraphSpectrum:LibraryMatch";
        ShowLiveReport(id, "Library Match", () => new GraphSpectrum());
        ((GraphSpectrum)_liveReports[id].View).SelectSpectrum(filePath, retentionTime);
    }


    // The documents opened or saved most recently, in front of the separator before Exit, as
    // SkylineWindow.fileMenu_DropDownOpening
    private void FillRecentFiles(MenuItem file, Separator separatorAfter)
    {
        foreach (var item in file.Items.OfType<MenuItem>().Where(item => item.Tag is RecentFile).ToList())
            file.Items.Remove(item);
        var recentFiles = Settings.Default.GetMruMenuItems();
        foreach (var (path, text) in recentFiles)
        {
            var item = new MenuItem { Header = text.Replace(@"_", @"__").Replace('&', '_'), Tag = new RecentFile(path) };
            ToolTip.SetTip(item, path);
            item.Click += async (_, _) =>
            {
                if (await ConfirmDiscardChangesAsync())
                    await OpenAsync(path);
            };
            file.Items.Insert(file.Items.IndexOf(separatorAfter), item);
        }
        separatorAfter.IsVisible = recentFiles.Count > 0;
    }

    private sealed record RecentFile(string Path);

    public async Task OpenWithDialogAsync()
    {
        if (!await ConfirmDiscardChangesAsync())
            return;
        var path = await FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            DefaultExt = SrmDocument.EXT,
            // As Skyline's File > Open, without the .skyp files it can open
            Filter = TextUtil.FileDialogFiltersAll(
                TextUtil.FileDialogFilter(ModelResources.SrmDocument_FILTER_DOC_AND_SKY_ZIP_Skyline_Files,
                                          SrmDocument.EXT, SrmDocumentSharing.EXT_SKY_ZIP),
                SrmDocumentSharing.FILTER_SHARING),
        });
        if (path != null)
            await OpenAsync(path);
    }

    /// <summary>Opens a document in place of the one open, unless the user keeps its changes.</summary>
    public async Task OpenFileAsync(string path)
    {
        if (await ConfirmDiscardChangesAsync())
            await OpenAsync(path);
    }

    private async Task OpenAsync(string path)
    {
        _status.Text = "Opening " + Path.GetFileName(path) + "...";
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await Task.Run(() => OpenDocument(path, AskForLogEntry));
        }
        catch (SharedFileException e)
        {
            _status.Text = "Failed to open " + Path.GetFileName(path) + ": " + e.Message;
            await MessageDialog.ShowAsync(this, e.Message, AppName);
            return;
        }
        catch (Exception e)
        {
            _status.Text = "Failed to open " + Path.GetFileName(path) + ": " + e.Message;
            return;
        }
        _status.Text = string.Format(CultureInfo.CurrentCulture, "Opened {0} in {1:N1} s", Path.GetFileName(path), stopwatch.Elapsed.TotalSeconds);
    }

    // As SkylineWindow.AskForLogEntry. Not on the UI thread, which shows the dialogs while this waits.
    private AuditLogEntry? AskForLogEntry() => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        bool describe = await MultiButtonMsgDlg.ShowYesNo(this,
            AuditLogStrings.SkylineWindow_AskForLogEntry_The_audit_log_does_not_match_the_current_document__Would_you_like_to_add_a_log_entry_describing_the_changes_made_to_the_document_);
        return describe ? await new DocumentChangeLogEntryDlg().ShowDialog<AuditLogEntry?>(this) : null;
    }).GetAwaiter().GetResult();

    /// <summary>
    /// Opens the document at <paramref name="path"/> in place of the one open, and returns it loaded. Not on
    /// the UI thread: the document loads on the calling thread, and the window is updated on the UI thread.
    /// A shared .sky.zip is extracted beside itself, as Skyline extracts one, and the document it holds opened.
    /// </summary>
    /// <param name="path">The document, or a shared one</param>
    /// <param name="askForLogEntry">Gives the entry for changes the document's audit log does not have, or null
    /// for one saying only that there were such changes</param>
    public SrmDocument OpenDocument(string path, Func<AuditLogEntry?>? askForLogEntry = null)
    {
        // As Skyline's OpenDocumentFilePath: a .zip by name, or a zip renamed, as a download can be
        if (PathEx.HasExtension(path, SrmDocumentSharing.EXT) || SrmDocumentSharing.IsZipFile(path))
            path = ExtractSharedFile(path);
        var (document, container) = LoadDocument(path, askForLogEntry);
        var nodes = TargetNode.ForDocument(document);
        Dispatcher.UIThread.Invoke(() => ReplaceDocument(container, nodes, path));
        return document;
    }

    /// <summary>Shows a message in the status bar. UI thread only.</summary>
    public void ShowStatus(string message)
    {
        _status.Text = message;
    }

    /// <summary>The open document, or null before one is opened. UI thread only.</summary>
    public SrmDocument? Document => _documentContainer?.Document;

    /// <summary>The file of the open document, or null for a new one never saved. UI thread only.</summary>
    public string? DocumentFilePath => _state?.DocumentPath;

    /// <summary>The container of the open document, whose library manager loads and builds its libraries.</summary>
    internal ResultsMemoryDocumentContainer? DocumentContainer => _documentContainer;

    /// <summary>
    /// True when the document and its results and libraries have loaded and the window shows it so, or no
    /// document is open. UI thread only.
    /// </summary>
    public bool IsDocumentLoaded => Document is not { } document ||
                                    document.IsLoaded && ReferenceEquals(document, _state?.Document);

    /// <summary>True when the document has changes since it was opened or saved. UI thread only.</summary>
    public bool Dirty => Document != null && Document.UserRevisionIndex != _savedRevisionIndex;

    /// <summary>The format of the document's file, or null when the document has changes or no file. UI thread only.</summary>
    public DocumentFormat? GetFileFormatOnDisk() => !Dirty && DocumentFilePath != null ? _savedDocumentFormat : null;

    /// <summary>What Undo and Redo would take back or make again, as the JSON tool service lists them. UI thread only.</summary>
    public DocumentHistory History => _history;

    /// <summary>Shows a document opened, or made new, in place of the one open, with no history of changes.</summary>
    private void ReplaceDocument(ResultsMemoryDocumentContainer container, IReadOnlyList<TargetNode> nodes, string? path)
    {
        _documentContainer?.Dispose();
        _importWindow?.Close();
        _importWindowHidden = false;
        _documentContainer = container;
        // As SkylineWindow's results loader: the progress of an import, with the chromatograms read, goes to
        // the window that shows it
        container.ChromatogramManager.SupportAllGraphs = true;
        container.ProgressMonitor = new ImportProgressMonitor(this, container);
        container.Listen(OnContainerDocumentChanged);
        var document = container.Document;
        UpdateModeUI(document, path != null);
        _history.Clear();
        _savedRevisionIndex = document.UserRevisionIndex;
        _savedDocumentFormat = document.FormatVersion;
        _tree.Roots = nodes;
        ShowProperties(null);
        SetReplicates(document);
        CloseRemovedChromatogramGraphs(document);
        CloseFullScanGraph();
        SetState(LiveReportState.Create(document, path, _documentWindow));
        ShowDocumentDetails(document, path);
        if (path != null)
        {
            Settings.Default.AddToMruList(path);
            ShowOpenedDocumentLayout(document, path);
        }
    }

    /// <summary>Raised on the UI thread once a change to the open document, or another document, shows.</summary>
    public event Action<SrmDocument>? DocumentShown;

    /// <summary>
    /// Shows a change to the open document: the tree keeps what it had expanded and selected, and the
    /// grids and graphs the replicate chosen.
    /// </summary>
    private void ShowChangedDocument(SrmDocument document, string? path)
    {
        UpdateModeUI(document, false);
        // The views show the selection with the changed document below. With the document before it, they would open
        // the files of libraries which have been closed.
        _replacingTargets = true;
        try
        {
            _tree.ReplaceRoots(TargetNode.ForDocument(document));
        }
        finally
        {
            _replacingTargets = false;
        }
        ShowProperties(_tree.SelectedNode);
        var before = _state?.Document;
        SetReplicates(document, _replicates.SelectedItem as string);
        RenameChromatogramGraphs(before, document);
        CloseRemovedChromatogramGraphs(document);
        var state = LiveReportState.Create(document, path, _documentWindow);
        SetState(state with
        {
            Selection = _tree.SelectedNodes.Select(node => node.Path).ToList(),
            ReplicateIndex = Math.Max(0, _replicates.SelectedIndex),
        });
        ShowNewChromatogramGraphs(before, document);
        CloseRemovedCacheStreams(before, document);
        ShowDocumentDetails(document, path);
    }

    private void ShowDocumentDetails(SrmDocument document, string? path)
    {
        ShowSummary(document, path);
        UpdateDocumentMenus(document);
        UpdateTitle();
        UpdateUndoRedoItems();
        UpdateNodeCounts(document, _state?.Selection.FirstOrDefault());
        DocumentShown?.Invoke(document);
    }

    /// <summary>
    /// The status bar's counts, as SkylineWindow.UpdateNodeCountStatus: how many of each level the document has,
    /// after the position at that level of the selected node, or of its first descendant, as "1/49 prot".
    /// </summary>
    private void UpdateNodeCounts(SrmDocument document, IdentityPath? selected)
    {
        int[]? positions = selected != null && !selected.IsRoot && document.FindNode(selected) != null
            ? document.GetNodePositions(selected)
            : null;
        bool proteomic = _modeUI == SrmDocument.DOCUMENT_TYPE.proteomic;
        var levels = new[]
        {
            (SrmDocument.Level.MoleculeGroups, proteomic ? "prot" : "list"),
            (SrmDocument.Level.Molecules, proteomic ? "pep" : "mol"),
            (SrmDocument.Level.TransitionGroups, "prec"),
            (SrmDocument.Level.Transitions, "tran"),
        };
        _counts.Text = string.Join("   ", levels.Select(level =>
        {
            int depth = (int)level.Item1;
            int count = document.GetCount(depth);
            if (count == 0)
                return "0 " + level.Item2;
            int position = positions != null && depth < positions.Length && positions[depth] != -1 ? positions[depth] + 1 : count;
            return string.Format(CultureInfo.CurrentCulture, "{0:N0}/{1:N0} {2}", position, count, level.Item2);
        }));
    }

    /// <summary>The window title: the document's name, with a * while it has unsaved changes, as Skyline shows it.</summary>
    private void UpdateTitle()
    {
        if (Document == null)
        {
            Title = AppName;
            return;
        }
        string name = DocumentFilePath != null ? Path.GetFileName(DocumentFilePath) : "(new document)";
        Title = AppName + " - " + name + (Dirty ? " *" : string.Empty);
    }

    private void UpdateUndoRedoItems()
    {
        var undo = _history.UndoDescriptions;
        var redo = _history.RedoDescriptions;
        _undoItem.Header = undo.Count > 0 ? "_Undo " + MenuText(undo[0]) : "_Undo";
        _undoItem.IsEnabled = undo.Count > 0;
        _redoItem.Header = redo.Count > 0 ? "_Redo " + MenuText(redo[0]) : "_Redo";
        _redoItem.IsEnabled = redo.Count > 0;
        FillUndoRedoButton(_undoButton, undo, -1);
        FillUndoRedoButton(_redoButton, redo, 1);
    }

    // An underscore in a menu item's text marks its access key unless it is doubled
    private static string MenuText(string text) => text.Replace("_", "__");

    /// <summary>
    /// Lists the changes a tool bar button steps through, the next one first: a click on one takes back,
    /// or makes again, that change and every one listed before it.
    /// </summary>
    private void FillUndoRedoButton(SplitButton button, IReadOnlyList<string> descriptions, int direction)
    {
        button.IsEnabled = descriptions.Count > 0;
        var flyout = (MenuFlyout)button.Flyout!;
        flyout.Items.Clear();
        for (int i = 0; i < descriptions.Count; i++)
        {
            int position = direction * (i + 1);
            var item = new MenuItem { Header = MenuText(descriptions[i]) };
            item.Click += (_, _) => UndoRedo(position);
            flyout.Items.Add(item);
        }
    }

    private static SplitButton CreateUndoRedoButton(string name, string iconName)
    {
        var button = new SplitButton
        {
            Name = name,
            Content = NodeIcons.Get(iconName) is { } icon ? new Image { Source = icon, Width = 16, Height = 16 } : name,
            Flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft, FlyoutPresenterClasses = { UNDO_REDO_LIST_CLASS } },
            IsEnabled = false,
            Padding = new Thickness(4, 2),
        };
        ToolTip.SetTip(button, name);
        return button;
    }

    /// <summary>
    /// Makes <paramref name="document"/>, a change of the open document, the open document, without a step
    /// of Edit > Undo. The change counts as unsaved. UI thread only.
    /// </summary>
    public void ModifyDocumentNoUndo(SrmDocument document)
    {
        var before = Document ?? throw new InvalidOperationException("No document is open.");
        if (ReferenceEquals(document, before))
            return;
        if (document.UserRevisionIndex == before.UserRevisionIndex)
            document = document.IncrementUserRevisionIndex();
        SetDocument(document, before);
    }

    /// <summary>
    /// Makes <paramref name="document"/>, a change of the open document, the open document: one step of
    /// Edit > Undo, named by <paramref name="description"/>. The change counts as unsaved. UI thread only.
    /// </summary>
    public void ModifyDocument(string description, SrmDocument document)
    {
        var before = Document ?? throw new InvalidOperationException("No document is open.");
        if (ReferenceEquals(document, before))
            return;
        if (document.UserRevisionIndex == before.UserRevisionIndex)
            document = document.IncrementUserRevisionIndex();
        _history.Record(description, before);
        SetDocument(document, before);
    }

    /// <summary>
    /// Takes back changes, for a negative <paramref name="position"/>, or makes undone ones again, for a
    /// positive one: -1 is Edit > Undo, 1 is Edit > Redo. UI thread only.
    /// </summary>
    public void UndoRedo(int position)
    {
        var current = Document;
        if (position == 0 || current == null)
            return;
        var document = position < 0 ? _history.Undo(-position, current) : _history.Redo(position, current);
        SetDocument(document, current);
    }

    private void SetDocument(SrmDocument document, SrmDocument before)
    {
        var container = _documentContainer!;
        if (!container.SetDocument(document, before))
            throw new InvalidOperationException("The document changed while it was being changed. Try again.");
        ShowChangedDocument(container.Document, DocumentFilePath);
        if (!container.Document.IsLoaded)
            WhenLoaded(container);
    }

    /// <summary>
    /// Shows a loaded document that a background loader changed after <see cref="WhenLoaded"/> showed it, which
    /// would otherwise never be shown. Any thread.
    /// </summary>
    private void OnContainerDocumentChanged(object? sender, DocumentChangedEventArgs e)
    {
        var container = (ResultsMemoryDocumentContainer)sender!;
        var trainedType = AutoTrainManager.CompletedType(container.Document, e.DocumentPrevious);
        Dispatcher.UIThread.Post(() =>
        {
            // A change posted as the window closed has no window left to show it in
            if (_closed.Task.IsCompleted || !ReferenceEquals(container, _documentContainer))
                return;
            var document = container.Document;
            if (document.IsLoaded && !ReferenceEquals(document, _state?.Document))
            {
                ShowChangedDocument(document, DocumentFilePath);
                FinishImport();
            }
            if (trainedType != PeptideIntegration.AutoTrainType.none)
                _ = ShowTrainedModel(trainedType);
        });
    }

    /// <summary>
    /// As SkylineWindow.AutoTrainCompleted: the peak scoring model just trained for the document goes into the user's
    /// list of models, and an mProphet model is shown for the user to change, which picks the peaks again with it.
    /// </summary>
    private async Task ShowTrainedModel(PeptideIntegration.AutoTrainType trainedType)
    {
        if (Document is not { } document)
            return;
        var model = document.Settings.PeptideSettings.Integration.PeakScoringModel;
        Settings.Default.PeakScoringModelList = Settings.Default.PeakScoringModelList.ChangeAdd(model);
        if (trainedType == PeptideIntegration.AutoTrainType.default_model)
            return;

        var dlg = new EditPeakScoringModelDlg(this, document, model, Settings.Default.PeakScoringModelList);
        var modelNew = await dlg.ShowDialog<PeakScoringModelSpec?>(this);
        if (modelNew == null || Equals(model, modelNew))
            return;
        Settings.Default.PeakScoringModelList = (PeakScoringModelList)Settings.Default.PeakScoringModelList.ChangeItemsWith(items =>
        {
            items[items.IndexOf(model)] = modelNew;
        });
        var before = Document;
        SrmDocument? changed = null;
        var broker = new ProgressWaitBroker(monitor => changed = AutoTrainManager.ReintegrateWithModel(before, modelNew, monitor));
        try
        {
            await LongWaitDlg.PerformWork(this, "Reintegrating", string.Empty, broker.PerformWork);
        }
        catch (Exception e)
        {
            await MessageDialog.ShowAsync(this, string.Join(Environment.NewLine, "Failed attempting to reintegrate peaks.", e.Message), AppName);
            return;
        }
        if (changed != null && ReferenceEquals(before, Document))
            ModifyDocumentNoUndo(changed);
    }

    /// <summary>Shows the document again once the libraries and results a change added have loaded.</summary>
    private void WhenLoaded(ResultsMemoryDocumentContainer container)
    {
        _status.Text = "Loading...";
        Task.Run(container.WaitForComplete).ContinueWith(_ =>
        {
            if (!ReferenceEquals(container, _documentContainer))
                return;
            ShowChangedDocument(container.Document, DocumentFilePath);
            FinishImport();
            _status.Text = "Ready";
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>File > New. Gives false when the user keeps the changes of the document open.</summary>
    public async Task<bool> NewDocumentAsync()
    {
        if (!await ConfirmDiscardChangesAsync())
            return false;
        CreateNewDocument();
        _status.Text = "New document";
        return true;
    }

    /// <summary>File > Start: the page of recent files, ways to start a document and tutorials.</summary>
    public Task ShowStartPage() => new StartPage(this).ShowDialog(this);

    /// <summary>
    /// Where the background proteome manager looks up protein details it cannot read from a protein's
    /// description. Null for the web, as SkylineWindow's BackgroundProteomeManager.FastaImporter.
    /// </summary>
    public WebEnabledFastaImporter? ProteinMetadataImporter
    {
        get => _fastaImporter;
        set
        {
            _fastaImporter = value;
            foreach (var manager in _documentContainer?.BackgroundLoaders.OfType<BackgroundProteomeManager>() ??
                                    Enumerable.Empty<BackgroundProteomeManager>())
            {
                manager.FastaImporter = value ?? new WebEnabledFastaImporter();
            }
        }
    }
    private WebEnabledFastaImporter? _fastaImporter;

    /// <summary>
    /// A container for a document, with its loaders: those of ResultsMemoryDocumentContainer and, as
    /// SkylineWindow has, the background proteome's, without which a document with one never loads, and the one
    /// that trains a peak scoring model once the results of a document that asks for one have loaded.
    /// </summary>
    private ResultsMemoryDocumentContainer NewDocumentContainer(string? path)
    {
        var container = new ResultsMemoryDocumentContainer(null, path);
        var backgroundProteomeManager = new BackgroundProteomeManager();
        if (_fastaImporter != null)
            backgroundProteomeManager.FastaImporter = _fastaImporter;
        backgroundProteomeManager.Register(container);
        container.Register(backgroundProteomeManager);
        var autoTrainManager = new AutoTrainManager();
        autoTrainManager.Register(container);
        container.Register(autoTrainManager);
        return container;
    }

    /// <summary>Makes a new document, never saved, with these settings or, as Skyline starts one, the user's default settings. UI thread only.</summary>
    public SrmDocument CreateNewDocument(SrmSettings? settings = null)
    {
        var document = new SrmDocument(SrmSettingsList.GetNewDocumentSettings(settings ?? Settings.Default.SrmSettingsList[0]));
        document.Settings.UpdateLists(null);
        var container = NewDocumentContainer(null);
        container.SetDocument(document, container.Document);
        ReplaceDocument(container, TargetNode.ForDocument(container.Document), null);
        return container.Document;
    }

    /// <summary>Saves the document to its file, or asks for one for a document never saved. False if not saved.</summary>
    public async Task<bool> SaveAsync()
    {
        if (Document == null)
            return false;
        if (DocumentFilePath == null)
            return await SaveAsAsync();
        return await SaveToAsync(DocumentFilePath);
    }

    internal async Task<bool> SaveAsAsync()
    {
        if (Document == null)
            return false;
        var path = await FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            DefaultExt = SrmDocument.EXT,
            Filter = TextUtil.FileDialogFiltersAll(SrmDocument.FILTER_DOC),
            FileName = DocumentFilePath != null ? Path.GetFileName(DocumentFilePath) : null,
        });
        if (path == null)
            return false;
        return await SaveToAsync(path);
    }

    private async Task<bool> SaveToAsync(string path)
    {
        _status.Text = "Saving " + Path.GetFileName(path) + "...";
        try
        {
            await Task.Run(() => SaveDocument(path));
        }
        catch (Exception e)
        {
            _status.Text = "Failed to save " + Path.GetFileName(path) + ": " + e.Message;
            await MessageDialog.ShowAsync(this, e.Message, "Save");
            return false;
        }
        _status.Text = "Saved " + Path.GetFileName(path);
        return true;
    }

    /// <summary>
    /// Saves the open document to <paramref name="path"/>, as SkylineCmd saves one, and makes that its file.
    /// Any thread: the work happens on the calling thread, and the window is updated on the UI thread.
    /// </summary>
    public void SaveDocument(string path)
    {
        var (document, oldPath) = Dispatcher.UIThread.Invoke(() => (Document, DocumentFilePath));
        if (document == null)
            throw new InvalidOperationException("No document is open.");
        var output = new StringWriter();
        SrmDocument saved;
        using (var commandLine = new CommandLine(new CommandStatusWriter(output), document, oldPath))
            saved = commandLine.SaveDocument(document, path, output, _documentContainer?.ChromatogramManager.StreamManager);
        Dispatcher.UIThread.Invoke(() =>
        {
            _savedRevisionIndex = saved.UserRevisionIndex;
            _savedDocumentFormat = DocumentFormat.CURRENT;
            if (_documentContainer != null)
            {
                _documentContainer.DocumentFilePath = path;
                // A Save As renamed the document library for the new file, or saving left out of the results cache
                // what the document no longer has: show the document as saved, or, if it changed while it was saved,
                // the change with its library renamed and its results read from the new cache too
                if (!ReferenceEquals(saved, document))
                {
                    var current = _documentContainer.Document;
                    SetDocument(ReferenceEquals(current, document) ? saved : ChangeToSaved(current, document, saved, path), current);
                }
            }
            if (_state != null)
                SetState(_state with { DocumentPath = path });
            Settings.Default.AddToMruList(path);
            ShowDocumentDetails(_documentContainer?.Document ?? document, path);
            SaveWindowLayout(path);
        });
    }

    private static SrmDocument ChangeToSaved(SrmDocument current, SrmDocument document, SrmDocument saved, string path)
    {
        if (document.Settings.PeptideSettings.Libraries.HasDocumentLibrary &&
            !ReferenceEquals(document.Settings.PeptideSettings.Libraries, saved.Settings.PeptideSettings.Libraries))
        {
            current = RenamedDocumentLibrary.ChangeDocumentLibraryName(current, path);
        }
        var resultsSaved = saved.Settings.MeasuredResults;
        var resultsCurrent = current.Settings.MeasuredResults;
        if (resultsSaved == null || resultsCurrent is not { IsLoaded: true } || ReferenceEquals(resultsSaved, document.Settings.MeasuredResults))
            return current;
        return current.ChangeMeasuredResults(resultsSaved.ChangeChromatograms(resultsCurrent.Chromatograms));
    }

    /// <summary>Asks whether to save unsaved changes before they would be lost; false to keep them open.</summary>
    public async Task<bool> ConfirmDiscardChangesAsync()
    {
        if (!Dirty)
            return true;
        string name = DocumentFilePath != null ? Path.GetFileName(DocumentFilePath) : "the new document";
        var result = await MessageDialog.ShowAsync(this, "Do you want to save changes to " + name + "?", AppName,
                                                   MessageButtons.YesNoCancel, MessageResult.Yes);
        return result switch
        {
            MessageResult.Yes => await SaveAsync(),
            MessageResult.No => true,
            _ => false,
        };
    }

    /// <summary>Offers to save unsaved changes when the window closes, as Skyline does.</summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || !Dirty && BackgroundJobs.Running.Length == 0)
            return;
        e.Cancel = true;
        if (!await ConfirmDiscardChangesAsync() || !await StopBackgroundJobsAsync())
            return;
        _closeConfirmed = true;
        Close();
    }

    /// <summary>
    /// As Skyline when it exits: asks whether to stop the background jobs still running, and waits for them to end. False to
    /// stay open.
    /// </summary>
    private async Task<bool> StopBackgroundJobsAsync()
    {
        var uncanceled = BackgroundJobs.Running.Where(job => !BackgroundJobs.IsCancelRequested(job.JobId)).ToArray();
        if (uncanceled.Length > 0)
        {
            string message = uncanceled.Length == 1
                ? string.Format(
                    SkylineResources.SkylineWindow_AskToStopBackgroundJobs_Background_jobs_must_be_stopped_before_exiting___0__is_still_running__Do_you_want_to_stop_it_,
                    uncanceled[0].Description)
                : string.Format(
                    SkylineResources.SkylineWindow_AskToStopBackgroundJobs_Background_jobs_must_be_stopped_before_exiting__Do_you_want_to_stop_the__0__jobs_that_are_still_running_,
                    uncanceled.Length);
            if (!await Alerts.MultiButtonMsgDlg.ShowOkCancel(this, message))
                return false;
        }
        if (!BackgroundJobs.CancelAll())
            return true;
        return await LongWaitDlg.PerformWork(this, AppName,
            SkylineResources.SkylineWindow_WaitForBackgroundJobs_Waiting_for_background_jobs_to_end, broker =>
            {
                while (!broker.IsCanceled && BackgroundJobs.CancelAll())
                    Thread.Sleep(100);
            }, 500);
    }

    // An item whose shortcut a key handler of the window takes, so the item only shows it
    private static MenuItem GestureItem(string header, KeyGesture gesture, Action action)
    {
        var item = new MenuItem { Header = header, InputGesture = gesture };
        item.Click += (_, _) => action();
        return item;
    }

    private MenuItem CommandItem(string header, KeyGesture? gesture, Action action)
    {
        var item = new MenuItem { Header = header, InputGesture = gesture };
        item.Click += (_, _) => action();
        HotKeyManager.SetHotKey(item, gesture);
        return item;
    }

    /// <summary>The document's replicates in the toolbar, choosing <paramref name="select"/> if it has it, else the first.</summary>
    private void SetReplicates(SrmDocument document, string? select = null)
    {
        var names = document.Settings.MeasuredResults?.Chromatograms.Select(c => c.Name).ToList() ?? new List<string>();
        _settingReplicates = true;
        try
        {
            _replicates.ItemsSource = names;
            _replicates.SelectedIndex = names.Count > 0 ? Math.Max(0, select != null ? names.IndexOf(select) : 0) : -1;
            _replicates.IsEnabled = names.Count > 0;
        }
        finally
        {
            _settingReplicates = false;
        }
    }

    /// <summary>
    /// Extracts a shared .sky.zip into a new folder beside it, as Skyline's OpenSharedFile does, and returns
    /// the path of the document it held. The status bar shows how far it has got. Throws
    /// <see cref="SharedFileException"/> with Skyline's message when the zip cannot be extracted.
    /// </summary>
    private string ExtractSharedFile(string zipPath)
    {
        var sharing = new SrmDocumentSharing(zipPath);
        try
        {
            sharing.Extract(new StatusBarProgressMonitor(this));
        }
        catch (ZipException zipException)
        {
            throw new SharedFileException(string.Format(SkylineResources.SkylineWindow_OpenSharedFile_The_zip_file__0__cannot_be_read,
                                                        zipPath), zipException);
        }
        catch (Exception e)
        {
            throw new SharedFileException(TextUtil.LineSeparate(string.Format(
                Skyline.Properties.Resources.SkylineWindow_OpenSharedFile_Failure_extracting_Skyline_document_from_zip_file__0__,
                zipPath), e.Message), e);
        }
        return sharing.DocumentPath;
    }

    /// <summary>A shared file that could not be extracted, with the message Skyline shows for it.</summary>
    private sealed class SharedFileException : IOException
    {
        public SharedFileException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }

    /// <summary>Shows the progress of work on another thread in the status bar.</summary>
    internal sealed class StatusBarProgressMonitor : IProgressMonitor
    {
        private readonly MainWindow _mainWindow;

        public StatusBarProgressMonitor(MainWindow mainWindow)
        {
            _mainWindow = mainWindow;
        }

        public bool IsCanceled => false;

        public bool HasUI => true;

        public UpdateProgressResponse UpdateProgress(IProgressStatus status)
        {
            string message = GetMessage(status);
            Dispatcher.UIThread.Post(() =>
            {
                _mainWindow.ShowStatus(message);
                if (status is JobProgressStatus { IsError: true } jobStatus)
                    _ = Alerts.MessageDlg.Show(_mainWindow, jobStatus.Description + ": " + message);
            });
            return UpdateProgressResponse.normal;
        }

        private static string GetMessage(IProgressStatus status)
        {
            if (status is JobProgressStatus && status.IsFinal)
            {
                if (status.IsError)
                    return status.ErrorException.Message;
                // Another job may still be running
                var otherJob = BackgroundJobs.Running.LastOrDefault();
                if (otherJob == null)
                    return "Ready";
                status = otherJob;
            }
            // The percent is negative when it is not known
            return status.PercentComplete < 0
                ? status.Message
                : string.Format(CultureInfo.CurrentCulture, "{0} ({1}%)", status.Message, status.PercentComplete);
        }
    }

    /// <summary>
    /// As SkylineCmd opens a document: CommandLine reads it, its audit log and its settings lists,
    /// then a ResultsMemoryDocumentContainer loads what it refers to - the results cache, libraries,
    /// iRT and optimization databases - which the grids' results and spectra need. The container
    /// holds the cache open, so it is kept until the next document replaces it.
    /// </summary>
    private (SrmDocument, ResultsMemoryDocumentContainer) LoadDocument(string path, Func<AuditLogEntry?>? askForLogEntry)
    {
        var output = new StringWriter();
        SrmDocument? document;
        using (var commandLine = new CommandLine(new CommandStatusWriter(output)) { AskForLogEntry = askForLogEntry })
        {
            document = commandLine.OpenSkyFile(path) ? commandLine.Document : null;
        }
        if (document == null)
            throw new IOException(output.ToString().Trim());
        var container = NewDocumentContainer(path);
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
        if (document == null)
        {
            _summary.Children.Add(new TextBlock { Text = "Open a Skyline document with File > Open.", Foreground = Brushes.Gray });
            return;
        }
        string documentName = path != null ? Path.GetFileName(path) : "(new document)";
        _summaryDocument.Title = documentName;
        AddHeading(documentName);
        AddLine("Location", path != null ? GetSummaryLocation(path) : "Not saved");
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

    /// <summary>
    /// The folder of the document, in full, or by its own name alone in a functional test, so that a
    /// screenshot shows no folders of the machine it was taken on.
    /// </summary>
    private static string GetSummaryLocation(string path)
    {
        string folder = Path.GetDirectoryName(path) ?? string.Empty;
        return ProgramContext.FunctionalTest ? Path.GetFileName(folder) : folder;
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

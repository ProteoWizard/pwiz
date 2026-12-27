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
using Avalonia.Threading;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Layout;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Files;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Reports;
using DockOrientation = Dock.Model.Core.Orientation;
using ViewLayout = pwiz.Skyline.Model.Layout.DockLayout;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// The window layout a document keeps beside it in its ".sky.view" file, which WinForms Skyline reads and writes too:
/// the graphs and grids open, the panes they are tabbed in, and where each pane is docked or floats.
/// </summary>
internal sealed partial class MainWindow
{
    /// <summary>The ids of the summary graphs, with the kind and graph type a ".sky.view" names each by.</summary>
    private static readonly (DockLayoutWindowType Type, GraphTypeSummary GraphType, string Id)[] SUMMARY_GRAPHS =
    {
        (DockLayoutWindowType.RetentionTimes, GraphTypeSummary.replicate, "GraphSummary:RetentionTimeReplicate"),
        (DockLayoutWindowType.RetentionTimes, GraphTypeSummary.peptide, "GraphSummary:RetentionTimePeptide"),
        (DockLayoutWindowType.RetentionTimes, GraphTypeSummary.schedule, "GraphSummary:RetentionTimeScheduling"),
        (DockLayoutWindowType.RetentionTimes, GraphTypeSummary.score_to_run_regression, "GraphSummary:RetentionTimeRegression"),
        (DockLayoutWindowType.RetentionTimes, GraphTypeSummary.run_to_run_regression, "GraphSummary:RetentionTimeRunToRun"),
        (DockLayoutWindowType.PeakAreas, GraphTypeSummary.replicate, "GraphSummary:PeakAreaReplicate"),
        (DockLayoutWindowType.PeakAreas, GraphTypeSummary.peptide, "GraphSummary:PeakAreaPeptide"),
        (DockLayoutWindowType.PeakAreas, GraphTypeSummary.histogram, "GraphSummary:PeakAreaCVHistogram"),
        (DockLayoutWindowType.PeakAreas, GraphTypeSummary.histogram2d, "GraphSummary:PeakAreaCVHistogram2D"),
        (DockLayoutWindowType.PeakAreas, GraphTypeSummary.abundance, "GraphSummary:PeakAreaRelativeAbundance"),
        (DockLayoutWindowType.PeakAreas, GraphTypeSummary.abundance_comparison, "GraphSummary:PeakAreaAbundanceComparison"),
        (DockLayoutWindowType.MassErrors, GraphTypeSummary.replicate, "GraphSummary:MassErrorReplicate"),
        (DockLayoutWindowType.MassErrors, GraphTypeSummary.peptide, "GraphSummary:MassErrorPeptide"),
        (DockLayoutWindowType.MassErrors, GraphTypeSummary.histogram, "GraphSummary:MassErrorHistogram"),
        (DockLayoutWindowType.MassErrors, GraphTypeSummary.histogram2d, "GraphSummary:MassErrorHistogram2D"),
        (DockLayoutWindowType.Detections, GraphTypeSummary.detections, "GraphSummary:DetectionsReplicate"),
        (DockLayoutWindowType.Detections, GraphTypeSummary.detections_histogram, "GraphSummary:DetectionsHistogram"),
    };

    /// <summary>The windows that keep nothing but their kind, by id.</summary>
    private const string RESULTS_GRID_ID = "LiveResultsGrid";
    private const string DOCUMENT_GRID_ID = "DocumentGridForm";
    private const string IMMEDIATE_WINDOW_ID = "ImmediateWindow";
    private const string AUDIT_LOG_ID = "AuditLogForm";
    private const string FILES_TREE_ID = "FilesTreeForm";

    private static readonly (DockLayoutWindowType Type, string Id)[] SIMPLE_WINDOWS =
    {
        (DockLayoutWindowType.Spectrum, "GraphSpectrum:LibraryMatch"),
        (DockLayoutWindowType.ResultsGrid, RESULTS_GRID_ID),
        (DockLayoutWindowType.DocumentGrid, DOCUMENT_GRID_ID),
        (DockLayoutWindowType.AuditLog, AUDIT_LOG_ID),
        (DockLayoutWindowType.Files, FILES_TREE_ID),
        (DockLayoutWindowType.Immediate, IMMEDIATE_WINDOW_ID),
        (DockLayoutWindowType.CandidatePeaks, "CandidatePeakForm"),
        (DockLayoutWindowType.Calibration, "CalibrationForm:CalibrationCurve"),
    };

    private const string LIST_GRID = "ListGridForm:";
    private const string FOLD_CHANGE_GRID = "FoldChangeGrid:";
    private const string FOLD_CHANGE_BAR_GRAPH = "FoldChangeBarGraph:";
    private const string FOLD_CHANGE_VOLCANO_PLOT = "FoldChangeVolcanoPlot:";
    private const string HEAT_MAP_GRAPH = "HeatMapGraph:";
    private const string FULL_SCAN_GRAPH = "GraphFullScan";

    /// <summary>The Targets tree and the Properties pane, which stay open whatever the layout.</summary>
    private readonly Tool _targetsTool;
    private readonly Tool _propertiesTool;

    /// <summary>How each window the View menu opens is made, by id, so a layout can open it.</summary>
    private readonly Dictionary<string, (string Title, Func<ILiveReport> Create)> _reportFactories = new();

    /// <summary>
    /// The windows of the layout loaded that Avalonia does not show, as the Find Results, by a panel that shared their
    /// pane: saving puts them back in that panel's pane, so that Skyline shows them again.
    /// </summary>
    private readonly Dictionary<IDockable, List<string>> _layoutPassengers = new();

    /// <summary>
    /// The label positions the layout loaded keeps for each summary graph, by id, which Avalonia does not let labels
    /// be dragged to but saving writes back, so that Skyline places them where they were.
    /// </summary>
    private readonly Dictionary<string, string> _summaryLabelLayouts = new();

    /// <summary>
    /// The window a ".sky.view" names for an open panel, or null for one only Avalonia has, as the document summary
    /// and the Properties pane.
    /// </summary>
    private DockLayoutWindow? IdentifyWindow(IDockable dockable)
    {
        if (ReferenceEquals(dockable, _targetsTool))
            return DockLayoutWindow.Targets(_tree.GetTreeState());
        string? id = dockable.Id;
        if (id == null || !_liveReports.ContainsKey(id))
            return null;
        if (id.StartsWith(CHROMATOGRAM_GRAPH + ":", StringComparison.Ordinal))
            return DockLayoutWindow.Chromatogram(id.Substring(CHROMATOGRAM_GRAPH.Length + 1));
        foreach (var summary in SUMMARY_GRAPHS.Where(summary => summary.Id == id))
            return DockLayoutWindow.SummaryGraph(summary.Type, summary.GraphType, _summaryLabelLayouts.TryGetValue(id, out var labelLayout) ? labelLayout : null);
        foreach (var simple in SIMPLE_WINDOWS.Where(simple => simple.Id == id))
            return DockLayoutWindow.Simple(simple.Type);
        if (id.StartsWith(LIST_GRID, StringComparison.Ordinal))
            return DockLayoutWindow.List(id.Substring(LIST_GRID.Length));
        if (id.StartsWith(FOLD_CHANGE_GRID, StringComparison.Ordinal))
            return DockLayoutWindow.FoldChange(DockLayoutWindowType.FoldChangeGrid, id.Substring(FOLD_CHANGE_GRID.Length));
        if (id.StartsWith(FOLD_CHANGE_BAR_GRAPH, StringComparison.Ordinal))
            return DockLayoutWindow.FoldChange(DockLayoutWindowType.FoldChangeBarGraph, id.Substring(FOLD_CHANGE_BAR_GRAPH.Length));
        if (id.StartsWith(FOLD_CHANGE_VOLCANO_PLOT, StringComparison.Ordinal))
            return DockLayoutWindow.FoldChange(DockLayoutWindowType.FoldChangeVolcanoPlot, id.Substring(FOLD_CHANGE_VOLCANO_PLOT.Length));
        if (id.StartsWith(HEAT_MAP_GRAPH, StringComparison.Ordinal) && DataGridIdOf(id.Substring(HEAT_MAP_GRAPH.Length)) is { } ownerGrid)
            return DockLayoutWindow.DataboundGraph(DockLayoutWindowType.HeatMap, ownerGrid);
        return null;
    }

    /// <summary>
    /// The grid a ".sky.view" names for the grid panel with this id, as Skyline's heat maps name the grid they belong
    /// to, or null for a panel that is not one of those grids.
    /// </summary>
    private static DataGridId? DataGridIdOf(string gridId)
    {
        if (gridId == DOCUMENT_GRID_ID)
            return new DataGridId(DataGridType.DOCUMENT_GRID, null);
        if (gridId == RESULTS_GRID_ID)
            return new DataGridId(DataGridType.RESULTS_GRID, null);
        if (gridId.StartsWith(LIST_GRID, StringComparison.Ordinal))
            return new DataGridId(DataGridType.LIST, gridId.Substring(LIST_GRID.Length));
        if (gridId.StartsWith(FOLD_CHANGE_GRID, StringComparison.Ordinal))
            return new DataGridId(DataGridType.GROUP_COMPARISON, gridId.Substring(FOLD_CHANGE_GRID.Length));
        return null;
    }

    /// <summary>The grid window of a grid a ".sky.view" names, or null for one Avalonia does not have.</summary>
    private static DockLayoutWindow? GridWindowOf(DataGridId dataGridId)
    {
        if (Equals(dataGridId.DataGridType, DataGridType.DOCUMENT_GRID))
            return DockLayoutWindow.Simple(DockLayoutWindowType.DocumentGrid);
        if (Equals(dataGridId.DataGridType, DataGridType.RESULTS_GRID))
            return DockLayoutWindow.Simple(DockLayoutWindowType.ResultsGrid);
        if (Equals(dataGridId.DataGridType, DataGridType.LIST) && dataGridId.Name != null)
            return DockLayoutWindow.List(dataGridId.Name);
        if (Equals(dataGridId.DataGridType, DataGridType.GROUP_COMPARISON) && dataGridId.Name != null)
            return DockLayoutWindow.FoldChange(DockLayoutWindowType.FoldChangeGrid, dataGridId.Name);
        return null;
    }

    /// <summary>
    /// Opens the panel for a window a ".sky.view" names, as SkylineWindow.DeserializeForm: null for one Avalonia does not
    /// have, or for a replicate, list or group comparison the document does not have.
    /// </summary>
    private IDockable? OpenLayoutWindow(DockLayoutWindow window, SrmDocument document)
    {
        string? id = null;
        var dataSettings = document.Settings.DataSettings;
        switch (window.Type)
        {
            case DockLayoutWindowType.Targets:
                if (window.TreeState != null)
                    _tree.RestoreTreeState(window.TreeState);
                return _targetsTool;
            case DockLayoutWindowType.Chromatogram:
                if (window.Name == null || document.MeasuredResults?.ContainsChromatogram(window.Name) != true ||
                    _chromatogramGraphs.Count >= Settings.Default.MaxChromatogramGraphs)
                {
                    return null;
                }
                ShowChromatogramGraph(window.Name);
                id = ChromatogramGraphId(window.Name);
                break;
            case DockLayoutWindowType.List:
                // As SkylineWindow.CreateListForm: a list window saved without its list's name shows the first list
                string? listName = string.IsNullOrEmpty(window.Name) ? dataSettings.Lists.FirstOrDefault()?.ListName : window.Name;
                if (listName == null || dataSettings.Lists.All(list => list.ListName != listName))
                    return null;
                id = LIST_GRID + listName;
                ShowLiveReport(id, listName, () => new ListGridView(listName));
                break;
            case DockLayoutWindowType.HeatMap:
            {
                // The heat map's grid opens too, as it shows the grid's rows
                var gridWindow = window.OwnerGrid is { } ownerGrid ? GridWindowOf(ownerGrid) : null;
                if (gridWindow == null || OpenLayoutWindow(gridWindow, document)?.Id is not { } gridId ||
                    _liveReports[gridId].View is not ReportGridView grid)
                {
                    return null;
                }
                ShowHeatMap(gridId, grid);
                id = HEAT_MAP_GRAPH + gridId;
                break;
            }
            case DockLayoutWindowType.FoldChangeGrid:
            case DockLayoutWindowType.FoldChangeBarGraph:
            case DockLayoutWindowType.FoldChangeVolcanoPlot:
            {
                if (window.Name == null || dataSettings.GroupComparisonDefs.All(def => def.Name != window.Name))
                    return null;
                ShowGroupComparisonWindow(window.Name);
                id = FOLD_CHANGE_GRID + window.Name;
                if (window.Type != DockLayoutWindowType.FoldChangeGrid && _liveReports[id].View is GroupComparisonView grid)
                {
                    if (window.Type == DockLayoutWindowType.FoldChangeBarGraph)
                    {
                        ShowFoldChangeBarGraph(grid);
                        id = FOLD_CHANGE_BAR_GRAPH + window.Name;
                    }
                    else
                    {
                        ShowFoldChangeVolcanoPlot(grid);
                        id = FOLD_CHANGE_VOLCANO_PLOT + window.Name;
                    }
                }
                break;
            }
            default:
                if (window.IsSummaryGraph)
                {
                    // A graph saved without a graph type, by early versions of Skyline, is the replicate comparison
                    var graphType = window.GraphType ?? (window.Type == DockLayoutWindowType.Detections
                        ? GraphTypeSummary.detections
                        : GraphTypeSummary.replicate);
                    id = SUMMARY_GRAPHS.FirstOrDefault(summary => summary.Type == window.Type && summary.GraphType == graphType).Id;
                    if (id != null && window.SummaryLabelLayout != null)
                        _summaryLabelLayouts[id] = window.SummaryLabelLayout;
                }
                else
                {
                    id = SIMPLE_WINDOWS.FirstOrDefault(simple => simple.Type == window.Type).Id;
                }
                if (id == null || !_reportFactories.TryGetValue(id, out var factory))
                    return null;
                ShowLiveReport(id, factory.Title, factory.Create);
                break;
        }
        return id != null && _liveReports.TryGetValue(id, out var entry) ? entry.Dockable : null;
    }

    /// <summary>
    /// As SkylineWindow.LoadLayout: the graphs and grids open give way to the ones the layout names, placed in panes as the
    /// layout places them. The targets tree stays docked, where the layout docks it or else at the left, and the Properties
    /// pane stays at the right.
    /// </summary>
    private void LoadWindowLayout(ViewLayout layout, SrmDocument document)
    {
        // Laying out the panes focuses graphs, which must not choose another replicate
        _arrangingGraphs = true;
        Dispatcher.UIThread.Post(() => _arrangingGraphs = false, DispatcherPriority.Background);

        foreach (var (dockable, _) in _liveReports.Values.ToList())
            _factory.CloseDockable(dockable);
        foreach (var dockWindow in _dockLayout.Windows?.ToList() ?? new List<IDockWindow>())
            _factory.CloseWindow(dockWindow);
        _documents.VisibleDockables = _factory.CreateList<IDockable>(_summaryDocument);
        _documents.ActiveDockable = _summaryDocument;

        _summaryLabelLayouts.Clear();
        var dockables = new IDockable?[layout.Contents.Count];
        for (int i = 0; i < dockables.Length; i++)
        {
            if (layout.GetShowingPane(i) >= 0)
                dockables[i] = OpenLayoutWindow(DockLayoutWindow.Parse(layout.Contents[i].PersistString), document);
        }
        _layoutPassengers.Clear();
        for (int pane = 0; pane < layout.Panes.Count; pane++)
        {
            var showing = layout.GetShowingContents(pane).ToList();
            var anchor = showing.Select(content => dockables[content]).FirstOrDefault(dockable => dockable != null);
            if (anchor == null)
                continue;
            foreach (int content in showing.Where(content => dockables[content] == null))
            {
                if (!_layoutPassengers.TryGetValue(anchor, out var passengers))
                    _layoutPassengers.Add(anchor, passengers = new List<string>());
                passengers.Add(layout.Contents[content].PersistString);
            }
        }
        var placed = new HashSet<IDockable>();
        List<IDockable> PaneWindows(int pane, Func<IDockable, bool> accept)
        {
            return layout.GetShowingContents(pane).Select(content => dockables[content])
                .OfType<IDockable>().Where(dockable => accept(dockable) && placed.Add(dockable)).Select(Detach).ToList();
        }
        IDockable? ActiveOf(int pane, IList<IDockable> windows)
        {
            int active = layout.Panes[pane].ActiveContent;
            var dockable = active >= 0 && active < dockables.Length ? dockables[active] : null;
            return dockable != null && windows.Contains(dockable) ? dockable : windows.FirstOrDefault();
        }

        // The floating windows first, since a panel floats from the dock it is in
        foreach (var floatingWindow in layout.FloatingWindows.OrderBy(window => window.ZOrderIndex))
        {
            var panes = DockLayoutNode.FromNestedPanes(floatingWindow.NestedPanes)?.Panes ?? Enumerable.Empty<int>();
            var windows = panes.SelectMany(pane => PaneWindows(pane, dockable => dockable is Document)).ToList();
            if (windows.Count == 0)
                continue;
            _factory.SplitToWindow(_documents, windows[0], floatingWindow.X, floatingWindow.Y,
                Math.Max(100, floatingWindow.Width), Math.Max(100, floatingWindow.Height));
            if (windows[0].Owner is not IDock floatingDock)
                continue;
            foreach (var dockable in windows.Skip(1))
            {
                _factory.RemoveDockable(dockable, false);
                _factory.AddDockable(floatingDock, dockable);
            }
        }

        // Each docked pane becomes a dock, the first of the document area the one with the document summary
        bool usedDocuments = false;
        int paneNumber = 0;
        IDockable? Pane(int pane)
        {
            var tools = PaneWindows(pane, dockable => dockable is Tool);
            var documents = PaneWindows(pane, dockable => dockable is not Tool);
            IDockable? toolDock = null, documentDock = null;
            if (tools.Count > 0)
            {
                toolDock = new ToolDock
                {
                    Id = "LayoutTools" + ++paneNumber,
                    VisibleDockables = _factory.CreateList(tools.ToArray()),
                    ActiveDockable = ActiveOf(pane, tools),
                };
            }
            if (documents.Count > 0)
            {
                DocumentDock dock;
                if (!usedDocuments && layout.Panes[pane].DockState == DockLayoutState.Document)
                {
                    usedDocuments = true;
                    dock = _documents;
                    documents.Insert(0, _summaryDocument);
                }
                else
                {
                    dock = new DocumentDock { Id = "Documents" + ++paneNumber, CanCreateDocument = false };
                }
                dock.VisibleDockables = _factory.CreateList(documents.ToArray());
                dock.ActiveDockable = ActiveOf(pane, documents);
                documentDock = dock;
            }
            if (toolDock == null || documentDock == null)
                return toolDock ?? documentDock;
            return Split(DockOrientation.Vertical, toolDock, documentDock, 0.5);
        }
        IDockable? Zone(DockLayoutState dockState)
        {
            var zone = layout.GetZone(dockState);
            return zone == null ? null : Build(DockLayoutNode.FromNestedPanes(zone.NestedPanes));
        }
        IDockable? Build(DockLayoutNode? node)
        {
            if (node == null)
                return null;
            if (node.IsLeaf)
                return Pane(node.Pane);
            var first = Build(node.First);
            var second = Build(node.Second);
            if (first == null || second == null)
                return first ?? second;
            return Split(node.IsSideBySide ? DockOrientation.Horizontal : DockOrientation.Vertical, first, second, node.FirstProportion);
        }

        var documentArea = Zone(DockLayoutState.Document);
        if (!usedDocuments)
            documentArea = documentArea == null ? _documents : Split(DockOrientation.Vertical, _documents, documentArea, 0.5);
        var left = Zone(DockLayoutState.DockLeft);
        var right = Zone(DockLayoutState.DockRight);
        var top = Zone(DockLayoutState.DockTop);
        var bottom = Zone(DockLayoutState.DockBottom);
        // The targets tree and the Properties pane, which Avalonia always shows
        if (!placed.Contains(_targetsTool))
        {
            var targets = new ToolDock { Id = "Left", Alignment = Alignment.Left, VisibleDockables = _factory.CreateList(Detach(_targetsTool)), ActiveDockable = _targetsTool };
            left = left == null ? targets : Split(DockOrientation.Vertical, targets, left, 0.5);
        }
        var properties = new ToolDock { Id = "Right", Alignment = Alignment.Right, VisibleDockables = _factory.CreateList(Detach(_propertiesTool)), ActiveDockable = _propertiesTool };
        bool hasRight = right != null;
        right = right == null ? properties : Split(DockOrientation.Vertical, right, properties, 0.75);

        left!.Proportion = ZoneProportion(layout.DockLeftPortion, Bounds.Width);
        right.Proportion = hasRight ? ZoneProportion(layout.DockRightPortion, Bounds.Width) : 0.2;
        documentArea!.Proportion = double.NaN;
        _layout.Orientation = DockOrientation.Horizontal;
        _layout.VisibleDockables = _factory.CreateList(left, new ProportionalDockSplitter(), documentArea, new ProportionalDockSplitter(), right);
        _factory.InitDockable(_layout, _dockLayout);

        // The top and bottom zones span the main window, above and below the rest
        IDockable root = _layout;
        if (top != null || bottom != null)
        {
            var parts = new List<IDockable>();
            if (top != null)
            {
                top.Proportion = ZoneProportion(layout.DockTopPortion, Bounds.Height);
                parts.Add(top);
                parts.Add(new ProportionalDockSplitter());
            }
            _layout.Proportion = double.NaN;
            parts.Add(_layout);
            if (bottom != null)
            {
                bottom.Proportion = ZoneProportion(layout.DockBottomPortion, Bounds.Height);
                parts.Add(new ProportionalDockSplitter());
                parts.Add(bottom);
            }
            root = new ProportionalDock { Id = "LayoutRoot", Orientation = DockOrientation.Vertical, VisibleDockables = _factory.CreateList(parts.ToArray()) };
        }
        _dockLayout.VisibleDockables = _factory.CreateList(root);
        _dockLayout.DefaultDockable = root;
        _dockLayout.ActiveDockable = root;
        _factory.InitDockable(root, _dockLayout);

        // The pane that was active comes forward
        int activePane = layout.ActiveDocumentPane >= 0 ? layout.ActiveDocumentPane : layout.ActivePane;
        if (activePane >= 0 && activePane < layout.Panes.Count)
        {
            int content = layout.Panes[activePane].ActiveContent;
            if (content >= 0 && content < dockables.Length && dockables[content] is { Owner: IDock } active)
                _factory.SetActiveDockable(active);
        }
    }

    /// <summary>
    /// A panel taken out of the pane that holds it, so that it is shown in just one: its content, a single control,
    /// can have only one parent.
    /// </summary>
    private static IDockable Detach(IDockable dockable)
    {
        if (dockable.Owner is IDock { VisibleDockables: { } siblings } owner)
        {
            siblings.Remove(dockable);
            if (ReferenceEquals(owner.ActiveDockable, dockable))
                owner.ActiveDockable = siblings.FirstOrDefault();
        }
        return dockable;
    }

    private static IDockable Split(DockOrientation orientation, IDockable first, IDockable second, double firstProportion)
    {
        first.Proportion = firstProportion;
        second.Proportion = 1 - firstProportion;
        return new ProportionalDock
        {
            Orientation = orientation,
            VisibleDockables = new List<IDockable> { first, new ProportionalDockSplitter(), second },
        };
    }

    /// <summary>A zone's share of the main window: a fraction, or pixels when more than 1, as the docking library keeps it.</summary>
    private static double ZoneProportion(double portion, double windowSize)
    {
        if (portion > 1)
            portion = windowSize > 0 ? portion / windowSize : ViewLayout.DEFAULT_PORTION;
        return Math.Max(0.05, Math.Min(0.9, portion));
    }

    /// <summary>As SkylineWindow.SaveLayout: the layout of the panels open, for a ".sky.view" file.</summary>
    private ViewLayout SaveWindowLayout()
    {
        var layout = new ViewLayout();
        var contents = new Dictionary<IDockable, int>();

        DockLayoutNode? ToNode(IDockable dockable, DockLayoutState dockState)
        {
            if (dockable is IProportionalDock proportional)
            {
                var parts = (proportional.VisibleDockables ?? new List<IDockable>())
                    .Where(part => part is not IProportionalDockSplitter)
                    .Select(part => (Node: ToNode(part, dockState), part.Proportion))
                    .Where(part => part.Node != null).ToList();
                if (parts.Count == 0)
                    return null;
                bool equalShares = parts.Any(part => double.IsNaN(part.Proportion) || part.Proportion <= 0);
                var shares = parts.Select(part => equalShares ? 1 : part.Proportion).ToList();
                bool isSideBySide = proportional.Orientation == DockOrientation.Horizontal;
                var node = parts[parts.Count - 1].Node!;
                double rest = shares[parts.Count - 1];
                for (int i = parts.Count - 2; i >= 0; i--)
                {
                    rest += shares[i];
                    node = DockLayoutNode.Split(isSideBySide, parts[i].Node!, node, shares[i] / rest);
                }
                return node;
            }
            if (dockable is not IDock dock)
                return null;
            var windows = (dock.VisibleDockables ?? new List<IDockable>())
                .Select(child => (Dockable: child, Window: IdentifyWindow(child)))
                .Where(child => child.Window != null).ToList();
            if (windows.Count == 0)
                return null;
            var pane = new DockLayoutPane { DockState = dockState };
            foreach (var (child, window) in windows)
            {
                if (!contents.TryGetValue(child, out int content))
                {
                    content = layout.Contents.Count;
                    contents.Add(child, content);
                    layout.Contents.Add(new DockLayoutContent
                    {
                        PersistString = window!.PersistString,
                        IsFloating = dockState == DockLayoutState.Floating,
                    });
                }
                pane.Contents.Add(content);
            }
            foreach (var (child, _) in windows)
            {
                if (!_layoutPassengers.TryGetValue(child, out var passengers))
                    continue;
                foreach (string persistString in passengers)
                {
                    pane.Contents.Add(layout.Contents.Count);
                    layout.Contents.Add(new DockLayoutContent
                    {
                        PersistString = persistString,
                        IsFloating = dockState == DockLayoutState.Floating,
                    });
                }
            }
            pane.ActiveContent = dock.ActiveDockable != null && contents.TryGetValue(dock.ActiveDockable, out int active) ? active : pane.Contents[0];
            layout.Panes.Add(pane);
            return DockLayoutNode.Leaf(layout.Panes.Count - 1);
        }
        DockLayoutNode? Region(IEnumerable<IDockable> parts, DockLayoutState dockState, bool isSideBySide)
        {
            var list = parts.Where(part => part is not IProportionalDockSplitter).ToList();
            if (list.Count == 0)
                return null;
            if (list.Count == 1)
                return ToNode(list[0], dockState);
            return ToNode(new ProportionalDock
            {
                Orientation = isSideBySide ? DockOrientation.Horizontal : DockOrientation.Vertical,
                VisibleDockables = list,
            }, dockState);
        }
        void AddZone(DockLayoutState dockState, int zOrderIndex, DockLayoutNode? node)
        {
            var zone = new DockLayoutZone { DockState = dockState, ZOrderIndex = zOrderIndex };
            if (node != null)
                zone.NestedPanes.AddRange(node.ToNestedPanes());
            layout.DockZones.Add(zone);
        }

        // The zones of the main window: the parts of the panel row before and after the graph area, and above and below it
        // The document zone is the parts of the row from the first that holds graphs or grids to the last, which
        // takes in a pane a drag docked beside the graph area; the panes either side are the left and right zones.
        // The first and last parts of the row are always the left and right zones, whatever grids they hold
        var row = _layout.VisibleDockables ?? new List<IDockable>();
        // A Tool is an IDocument as well, so tools and their docks are ruled out first
        static bool HoldsDocuments(IDockable part) => part is not ITool and not IToolDock && part is IDocument or IDocumentDock ||
                                                      part is IDock { VisibleDockables: { } children } && children.Any(HoldsDocuments);
        int graphIndex = row.IndexOf(GraphArea);
        var interior = Enumerable.Range(1, Math.Max(0, row.Count - 2)).Where(i => HoldsDocuments(row[i])).ToList();
        int firstDocuments = interior.Count > 0 ? Math.Min(graphIndex, interior.First()) : graphIndex;
        int lastDocuments = interior.Count > 0 ? Math.Max(graphIndex, interior.Last()) : graphIndex;
        var documentParts = row.Skip(firstDocuments).Take(lastDocuments - firstDocuments + 1).ToList();
        var leftParts = row.Take(firstDocuments).ToList();
        var rightParts = row.Skip(lastDocuments + 1).ToList();
        var topParts = new List<IDockable>();
        var bottomParts = new List<IDockable>();
        // Panes docked at an edge of the main window split a dock around the row, which an outer one splits again
        for (IDockable inner = _layout; inner.Owner is IProportionalDock outer; inner = outer)
        {
            var parts = outer.VisibleDockables ?? new List<IDockable>();
            int index = parts.IndexOf(inner);
            bool isSideBySide = outer.Orientation == DockOrientation.Horizontal;
            (isSideBySide ? leftParts : topParts).InsertRange(0, parts.Take(index));
            (isSideBySide ? rightParts : bottomParts).AddRange(parts.Skip(index + 1));
        }

        AddZone(DockLayoutState.Document, 1, Region(documentParts, DockLayoutState.Document, true));
        AddZone(DockLayoutState.DockLeft, 3, Region(leftParts, DockLayoutState.DockLeft, true));
        AddZone(DockLayoutState.DockRight, 2, Region(rightParts, DockLayoutState.DockRight, true));
        AddZone(DockLayoutState.DockTop, 5, Region(topParts, DockLayoutState.DockTop, false));
        AddZone(DockLayoutState.DockBottom, 4, Region(bottomParts, DockLayoutState.DockBottom, false));
        double Portion(IEnumerable<IDockable> parts)
        {
            double proportion = parts.Where(part => part is not IProportionalDockSplitter).Sum(part => double.IsNaN(part.Proportion) ? 0 : part.Proportion);
            return proportion > 0 && proportion < 1 ? proportion : ViewLayout.DEFAULT_PORTION;
        }
        layout.DockLeftPortion = Portion(leftParts);
        layout.DockRightPortion = Portion(rightParts);
        layout.DockTopPortion = Portion(topParts);
        layout.DockBottomPortion = Portion(bottomParts);

        int zOrder = 0;
        foreach (var dockWindow in _dockLayout.Windows ?? new List<IDockWindow>())
        {
            var content = dockWindow.Layout?.ActiveDockable ?? dockWindow.Layout?.VisibleDockables?.FirstOrDefault();
            var node = content == null ? null : ToNode(content, DockLayoutState.Floating);
            if (node == null)
                continue;
            var floatingWindow = new DockLayoutFloatingWindow
            {
                X = (int) Math.Round(dockWindow.X),
                Y = (int) Math.Round(dockWindow.Y),
                Width = (int) Math.Round(dockWindow.Width),
                Height = (int) Math.Round(dockWindow.Height),
                ZOrderIndex = zOrder++,
            };
            floatingWindow.NestedPanes.AddRange(node.ToNestedPanes());
            layout.FloatingWindows.Add(floatingWindow);
        }

        // The document pane whose tab was chosen last
        var focused = _dockLayout.FocusedDockable;
        layout.ActiveDocumentPane = layout.Panes.FindIndex(pane => pane.DockState == DockLayoutState.Document &&
            focused != null && contents.TryGetValue(focused, out int content) && pane.Contents.Contains(content));
        if (layout.ActiveDocumentPane < 0)
            layout.ActiveDocumentPane = layout.Panes.FindIndex(pane => pane.DockState == DockLayoutState.Document);
        return layout;
    }

    /// <summary>
    /// As SkylineWindow's document change: a document opened shows the layout saved beside it; one without, the chromatogram
    /// graphs of its replicates. Says what is wrong with a layout it cannot read, and goes on with the windows open.
    /// </summary>
    private void ShowOpenedDocumentLayout(SrmDocument document, string? path)
    {
        string? viewFile = path != null ? SkylineViewFile.GetViewFile(path) : null;
        if (viewFile != null && File.Exists(viewFile))
        {
            // As SkylineWindow.UpdateGraphUI's message for a layout it cannot load
            if (TryLoadLayoutFile(viewFile, document, "Rename or delete this file to restore the default layout."))
                return;
        }
        _layoutPassengers.Clear();
        _summaryLabelLayouts.Clear();
        ShowNewChromatogramGraphs(null, document);
    }

    /// <summary>As SkylineWindow.ImportLayout: arranges the windows as a ".sky.view" file does, or says why it cannot.</summary>
    public void ImportLayout(string viewFile, SrmDocument document)
    {
        TryLoadLayoutFile(viewFile, document, null);
    }

    /// <summary>As SkylineWindow.ExportLayout: writes the layout of the windows to a ".sky.view" file.</summary>
    public void ExportLayout(string viewFile)
    {
        var layout = SaveWindowLayout();
        using var stream = File.Create(viewFile);
        layout.Write(stream);
    }

    // The windows open stay as they are when the file cannot be read
    private bool TryLoadLayoutFile(string viewFile, SrmDocument document, string? advice)
    {
        try
        {
            ViewLayout layout;
            using (var stream = File.OpenRead(viewFile))
                layout = ViewLayout.Read(stream);
            LoadWindowLayout(layout, document);
            return true;
        }
        catch (Exception x) when (x is IOException or InvalidDataException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            _ = MessageDialog.ShowAsync(this, string.Join(Environment.NewLine, new[]
            {
                string.Format("Failure attempting to load the window layout file {0}.", viewFile), advice, x.Message,
            }.Where(line => line != null)), AppName);
            return false;
        }
    }

    /// <summary>As SkylineWindow.SaveLayout: writes the layout beside the document saved, so either Skyline shows it next time.</summary>
    private void SaveWindowLayout(string documentPath)
    {
        try
        {
            ExportLayout(SkylineViewFile.GetViewFile(documentPath));
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            ShowStatus("The window layout could not be saved: " + x.Message);
        }
    }
}

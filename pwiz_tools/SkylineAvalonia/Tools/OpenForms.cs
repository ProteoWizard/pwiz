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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.LogicalTree;
using Pwiz.Graph;
using Dock.Avalonia.Controls;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using SkylineTool;
using pwiz.SkylineAvalonia.Graphs;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// The windows and docked panels of Avalonia Skyline, described as Skyline's GetOpenForms describes its
/// forms: an id of the form Type:Title and the DockState names of Skyline's dock panel, so a caller reads
/// both Skylines alike. UI thread only.
/// </summary>
internal sealed class OpenForms
{
    /// <summary>
    /// The type the main window is reported as: the name of Skyline's main window, which callers already
    /// know, rather than the name of the Avalonia class.
    /// </summary>
    public const string MAIN_WINDOW_TYPE = "SkylineWindow";

    // Skyline reports every top-level window, its main window included, as a dialog
    private const string DIALOG = "Dialog";
    private const string DOCUMENT = "Document";
    private const string FLOAT = "Float";
    private const string DOCKED = "Docked";
    private const int MAX_MESSAGE_LENGTH = 500;

    private readonly MainWindow _mainWindow;

    public OpenForms(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
    }

    /// <summary>
    /// The top-level windows, newest first, as the one opened last is normally on top, then the panels
    /// docked in the main window and in the windows floating from it. Hidden panels are left out.
    /// </summary>
    public FormInfo[] GetForms()
    {
        return TopLevelWindows().Select(DescribeWindow)
                                .Concat(Dockables().Select(entry => DescribeDockable(entry.Dockable, entry.DockState)))
                                .ToArray();
    }

    /// <summary>
    /// The graph whose form has this id, or null when no open graph has it: a graph panel, or the graph in a
    /// window.
    /// </summary>
    public GraphView? FindGraph(string formId)
    {
        var dockable = Dockables().Select(entry => entry.Dockable)
                                  .FirstOrDefault(d => DescribeDockable(d, DOCKED).Id == formId);
        if (dockable != null)
            return GetGraph(dockable);
        var window = TopLevelWindows().FirstOrDefault(w => DescribeWindow(w).Id == formId);
        return window?.GetLogicalDescendants().OfType<GraphView>().FirstOrDefault();
    }

    /// <summary>
    /// The plot of the form with this id, or null when it has none: its graph, or a plot which is not a graph of the
    /// document, as in a dialog.
    /// </summary>
    public PlotView? FindPlot(string formId)
    {
        return FindGraph(formId) ?? TopLevelWindows().FirstOrDefault(w => DescribeWindow(w).Id == formId)?
            .GetLogicalDescendants().OfType<PlotView>().FirstOrDefault();
    }

    /// <summary>
    /// The window, or the content of the panel, whose form has this id, or null when none has it. A
    /// panel behind another tab is found but is not drawn, so it has no size.
    /// </summary>
    public Control? FindForm(string formId)
    {
        var window = TopLevelWindows().FirstOrDefault(w => DescribeWindow(w).Id == formId);
        if (window != null)
            return window;
        var dockable = Dockables().Select(entry => entry.Dockable)
                                  .FirstOrDefault(d => DescribeDockable(d, DOCKED).Id == formId);
        return (dockable switch { Document document => document.Content, Tool tool => tool.Content, _ => null }) as Control;
    }

    /// <summary>The panel whose form has this id, or null when no open panel has it.</summary>
    public IDockable? FindDockable(string formId)
    {
        return Dockables().Select(entry => entry.Dockable).FirstOrDefault(d => DescribeDockable(d, DOCKED).Id == formId);
    }

    // The panels docked in the main window, then the ones auto-hidden at its edges, then the floating ones
    private IEnumerable<(IDockable Dockable, string DockState)> Dockables()
    {
        var dockables = new List<(IDockable, string)>();
        var layout = _mainWindow.DockLayout;
        AddDockables(dockables, layout, null);
        AddPinned(dockables, layout.LeftPinnedDockables, @"DockLeftAutoHide");
        AddPinned(dockables, layout.RightPinnedDockables, @"DockRightAutoHide");
        AddPinned(dockables, layout.TopPinnedDockables, @"DockTopAutoHide");
        AddPinned(dockables, layout.BottomPinnedDockables, @"DockBottomAutoHide");
        foreach (var dockWindow in layout.Windows ?? Enumerable.Empty<IDockWindow>())
        {
            if (dockWindow.Layout != null)
                AddDockables(dockables, dockWindow.Layout, FLOAT);
        }
        return dockables;
    }

    // A window floating a panel out of the main window is reported as the panel, not as a window
    private IEnumerable<Window> TopLevelWindows()
    {
        // An application started without a desktop lifetime, as a test starts one, has no list of its
        // windows; the dialogs are then found as the windows the main window owns, and they own
        IEnumerable<Window>? windows = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows;
        return (windows ?? SelfAndOwnedWindows(_mainWindow))
            .Where(window => window.IsVisible && !(window is HostWindow))
            .Reverse();
    }

    private static IEnumerable<Window> SelfAndOwnedWindows(Window window)
    {
        return new[] { window }.Concat(window.OwnedWindows.SelectMany(SelfAndOwnedWindows));
    }

    /// <summary>The top-level windows, newest first, the windows panels float in left out.</summary>
    public IReadOnlyList<Window> Windows => TopLevelWindows().ToList();

    /// <summary>
    /// A window as GetOpenForms describes it. A window other than the main one says what it shows, as a
    /// message box's text, so a caller can read why it is in the way.
    /// </summary>
    public FormInfo DescribeWindow(Window window)
    {
        bool isMainWindow = ReferenceEquals(window, _mainWindow);
        var formType = window as IFormType;
        string type = isMainWindow ? MAIN_WINDOW_TYPE : formType?.FormType ?? window.GetType().Name;
        string title = string.IsNullOrEmpty(window.Title) ? type : window.Title;
        string? message = isMainWindow ? null : FormControls.WindowText(window);
        if (message != null && message.Length > MAX_MESSAGE_LENGTH)
            message = message.Substring(0, MAX_MESSAGE_LENGTH) + @"...";
        return new FormInfo
        {
            Type = type, SubType = formType?.FormSubType, Title = title, Id = type + @":" + title, DockState = DIALOG,
            DetailedMessage = string.IsNullOrEmpty(message) ? null : message,
        };
    }

    /// <summary>
    /// Adds the panels under a dock. A panel in a document dock is a "Document", one in a tool dock is
    /// docked on the side the tool dock is aligned to, and one in a floating window is "Float" wherever
    /// it sits in that window.
    /// </summary>
    private static void AddDockables(List<(IDockable, string)> dockables, IDockable dockable, string? dockState)
    {
        if (dockable is IDock dock)
        {
            if (dockState != FLOAT)
            {
                if (dock is IDocumentDock)
                    dockState = DOCUMENT;
                else if (dock is IToolDock toolDock)
                    dockState = GetToolDockState(toolDock.Alignment) ?? dockState;
            }
            foreach (var child in dock.VisibleDockables ?? Enumerable.Empty<IDockable>())
                AddDockables(dockables, child, dockState);
        }
        else if (dockable is ITool || dockable is IDocument)
        {
            dockables.Add((dockable, dockState ?? DOCKED));
        }
    }

    private static void AddPinned(List<(IDockable, string)> dockables, IList<IDockable>? pinned, string dockState)
    {
        foreach (var dockable in pinned ?? Enumerable.Empty<IDockable>())
            dockables.Add((dockable, dockState));
    }

    /// <summary>
    /// A panel's type is its dockable id up to any colon: "DocumentGridForm" for the Document Grid, and
    /// "FoldChangeGrid" for every group comparison, whose id goes on with the comparison's name.
    /// </summary>
    private static FormInfo DescribeDockable(IDockable dockable, string dockState)
    {
        string id = dockable.Id ?? string.Empty;
        int colon = id.IndexOf(':');
        string type = colon >= 0 ? id.Substring(0, colon) : id;
        if (string.IsNullOrEmpty(type))
            type = dockable.GetType().Name;
        string title = string.IsNullOrEmpty(dockable.Title) ? type : dockable.Title;
        var graph = GetGraph(dockable);
        return new FormInfo
        {
            Type = type, Title = title, Id = type + @":" + title, DockState = dockState,
            HasGraph = graph is { HasPlot: true }, DetailedMessage = graph?.Message,
        };
    }

    private static GraphView? GetGraph(IDockable dockable)
    {
        var content = (dockable as Document)?.Content;
        return content as GraphView ?? (content as IGraphHost)?.Graph;
    }

    private static string? GetToolDockState(Alignment alignment)
    {
        switch (alignment)
        {
            case Alignment.Left:
                return @"DockLeft";
            case Alignment.Right:
                return @"DockRight";
            case Alignment.Top:
                return @"DockTop";
            case Alignment.Bottom:
                return @"DockBottom";
            default:
                return null;
        }
    }
}

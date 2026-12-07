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
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using SkylineTool;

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
        var forms = TopLevelWindows().Select(DescribeWindow).ToList();
        var layout = _mainWindow.DockLayout;
        AddDockables(forms, layout, null);
        AddPinned(forms, layout.LeftPinnedDockables, @"DockLeftAutoHide");
        AddPinned(forms, layout.RightPinnedDockables, @"DockRightAutoHide");
        AddPinned(forms, layout.TopPinnedDockables, @"DockTopAutoHide");
        AddPinned(forms, layout.BottomPinnedDockables, @"DockBottomAutoHide");
        foreach (var dockWindow in layout.Windows ?? Enumerable.Empty<IDockWindow>())
        {
            if (dockWindow.Layout != null)
                AddDockables(forms, dockWindow.Layout, FLOAT);
        }
        return forms.ToArray();
    }

    // A window floating a panel out of the main window is reported as the panel, not as a window
    private IEnumerable<Window> TopLevelWindows()
    {
        var windows = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows;
        return (windows ?? Array.Empty<Window>())
            .Where(window => window.IsVisible && !(window is HostWindow))
            .Reverse();
    }

    private FormInfo DescribeWindow(Window window)
    {
        string type = ReferenceEquals(window, _mainWindow) ? MAIN_WINDOW_TYPE : window.GetType().Name;
        string title = string.IsNullOrEmpty(window.Title) ? type : window.Title;
        return new FormInfo { Type = type, Title = title, Id = type + @":" + title, DockState = DIALOG };
    }

    /// <summary>
    /// Adds the panels under a dock. A panel in a document dock is a "Document", one in a tool dock is
    /// docked on the side the tool dock is aligned to, and one in a floating window is "Float" wherever
    /// it sits in that window.
    /// </summary>
    private static void AddDockables(List<FormInfo> forms, IDockable dockable, string? dockState)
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
                AddDockables(forms, child, dockState);
        }
        else if (dockable is ITool || dockable is IDocument)
        {
            forms.Add(DescribeDockable(dockable, dockState ?? DOCKED));
        }
    }

    private static void AddPinned(List<FormInfo> forms, IList<IDockable>? pinned, string dockState)
    {
        foreach (var dockable in pinned ?? Enumerable.Empty<IDockable>())
            forms.Add(DescribeDockable(dockable, dockState));
    }

    /// <summary>
    /// A panel's type is its dockable id up to any colon: "DocumentGrid" for the Document Grid, and
    /// "GroupComparison" for every group comparison, whose id goes on with the comparison's name.
    /// </summary>
    private static FormInfo DescribeDockable(IDockable dockable, string dockState)
    {
        string id = dockable.Id ?? string.Empty;
        int colon = id.IndexOf(':');
        string type = colon >= 0 ? id.Substring(0, colon) : id;
        if (string.IsNullOrEmpty(type))
            type = dockable.GetType().Name;
        string title = string.IsNullOrEmpty(dockable.Title) ? type : dockable.Title;
        return new FormInfo { Type = type, Title = title, Id = type + @":" + title, DockState = dockState };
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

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
using Avalonia.Layout;
using Avalonia.Media;
using Pwiz.Graph;
using pwiz.Skyline.Model.DocSettings;
using ScottPlot;
using Color = ScottPlot.Color;
using Colors = ScottPlot.Colors;
using HorizontalAlignment = Avalonia.Layout.HorizontalAlignment;
using Orientation = Avalonia.Layout.Orientation;
using VerticalAlignment = Avalonia.Layout.VerticalAlignment;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Isolation Window Graph, as Skyline's DiaIsolationWindowsGraphForm: three cycles of isolation windows drawn as boxes
/// against m/z, each cycle a band of the reversed Y axis with its windows stepping down it, an overlap scheme's cycles
/// each taking half of the windows in turn. Margins are drawn beside the windows, gaps and overlaps between the
/// windows of a cycle across its band, and, for an overlap scheme, the m/z a window shares with the next cycle's
/// windows as a pale ray down to them. Check boxes under the graph show and hide the margins (titling the graph
/// Measurement or Extraction Windows), the gaps, the single cycle overlaps and the overlap rays, each over a swatch
/// of its color; Show margins is there only for windows with margins and Show overlap only for an overlap scheme.
/// Close closes it.
/// </summary>
internal sealed class DiaIsolationWindowsGraphForm : Window
{
    private const int TOTAL_CYCLES_SHOWN = 3;
    private const double Y_SCALE_MAX = TOTAL_CYCLES_SHOWN;
    private const double Y_SCALE_MIN = -0.25;
    private const string TITLE_MEASUREMENT = "Measurement Windows";
    private const string TITLE_EXTRACTION = "Extraction Windows";

    private static readonly Color MARGIN_COLOR = Colors.Salmon;
    private static readonly Color WINDOW_COLOR = Colors.SteelBlue;
    private static readonly Color OVERLAP_RAY_COLOR = Color.FromARGB(0x644682B4);
    private static readonly Color GAP_COLOR = Colors.Red;
    private static readonly Color OVERLAP_COLOR = Colors.Orange;

    /// <summary>A box in graph units, as a ZedGraph BoxObj's location: its left, its top on the reversed Y axis, and its size.</summary>
    private readonly record struct Box(double X1, double Y1, double Width, double Height)
    {
        public double X2 => X1 + Width;
    }

    private readonly PlotView _graph = new();
    private readonly List<IPlottable> _margins = new();
    private readonly List<IPlottable> _gaps = new();
    private readonly List<IPlottable> _overlaps = new();
    private readonly List<IPlottable> _overlapRays = new();
    private readonly CheckBox _showMargins = new() { Content = "Show margins" };
    private readonly CheckBox _showGaps = new() { Content = "Show gaps", IsChecked = true };
    private readonly CheckBox _showOverlapsSingle = new() { Content = "Show single cycle overlaps", IsChecked = true };
    private readonly CheckBox _showOverlapRays = new() { Content = "Show overlap" };

    public DiaIsolationWindowsGraphForm(IReadOnlyList<IsolationWindow> isolationWindows, bool usesMargins, object? deconvolution)
    {
        Title = "Isolation Window Graph";
        Width = 603;
        Height = 313;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        bool overlap = EditIsolationSchemeDlg.DeconvolutionMethod.IsOverlap(deconvolution);
        DrawGraph(isolationWindows, usesMargins, overlap);

        _showMargins.IsChecked = usesMargins;
        _showOverlapRays.IsChecked = overlap;
        _showMargins.IsCheckedChanged += (_, _) =>
        {
            bool show = _showMargins.IsChecked == true;
            _graph.Plot.Title(show ? TITLE_MEASUREMENT : TITLE_EXTRACTION);
            ShowBoxes(_margins, show);
        };
        _showGaps.IsCheckedChanged += (_, _) => ShowBoxes(_gaps, _showGaps.IsChecked == true);
        _showOverlapsSingle.IsCheckedChanged += (_, _) => ShowBoxes(_overlaps, _showOverlapsSingle.IsChecked == true);
        _showOverlapRays.IsCheckedChanged += (_, _) => ShowBoxes(_overlapRays, _showOverlapRays.IsChecked == true);

        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        legend.Children.Add(LegendItem(new TextBlock { Text = "Windows" }, WINDOW_COLOR));
        if (usesMargins)
            legend.Children.Add(LegendItem(_showMargins, MARGIN_COLOR));
        legend.Children.Add(LegendItem(_showGaps, GAP_COLOR));
        legend.Children.Add(LegendItem(_showOverlapsSingle, OVERLAP_COLOR));
        if (overlap)
            legend.Children.Add(LegendItem(_showOverlapRays, OVERLAP_RAY_COLOR));

        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 80, VerticalAlignment = VerticalAlignment.Bottom };
        close.Click += (_, _) => Close();
        var bottom = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(close, PanelDock.Right);
        bottom.Children.Add(close);
        bottom.Children.Add(legend);

        var panel = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        panel.Children.Add(bottom);
        panel.Children.Add(_graph);
        Content = panel;
    }

    /// <summary>A legend entry: its label or check box over a swatch of its color.</summary>
    private static Control LegendItem(Control label, Color color)
    {
        var item = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Bottom };
        item.Children.Add(label);
        item.Children.Add(new Border
        {
            Width = 25,
            Height = 10,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Avalonia.Media.Color.FromArgb(color.A, color.R, color.G, color.B)),
        });
        return item;
    }

    private void ShowBoxes(IEnumerable<IPlottable> boxes, bool show)
    {
        foreach (var box in boxes)
            box.IsVisible = show;
        _graph.Refresh();
    }

    /// <summary>
    /// As the DiaIsolationWindowsGraphForm constructor: the windows of each cycle, their margins, and the gaps,
    /// overlaps and overlap rays between them. Windows are compared in the order given, not sorted by m/z.
    /// </summary>
    private void DrawGraph(IReadOnlyList<IsolationWindow> isolationWindows, bool usesMargins, bool overlap)
    {
        var windows = new List<Box>();
        var margins = new List<Box>();
        var gaps = new List<Box>();
        var overlaps = new List<Box>();
        var rays = new List<Box>();
        double smallestMz = double.MaxValue;
        double largestMz = 0;
        int windowCount = isolationWindows.Count;

        for (int cycle = 0; cycle < TOTAL_CYCLES_SHOWN; cycle++)
        {
            int firstIndex = overlap && cycle % 2 == 1 ? windowCount / 2 : 0;
            int stopIndex = overlap && cycle % 2 == 0 ? windowCount / 2 : windowCount;
            for (int i = firstIndex; i < stopIndex; i++)
            {
                var window = isolationWindows[i];
                double windowY = cycle + (double)(i - firstIndex) / (stopIndex - firstIndex);
                double windowHeight = 1.0 / (stopIndex - firstIndex);
                var windowBox = new Box(window.Start, windowY, window.End - window.Start, windowHeight);
                windows.Add(windowBox);
                if (usesMargins)
                {
                    double marginLeftWidth = window.StartMargin ?? 0;
                    double marginRightWidth = window.EndMargin ?? window.StartMargin ?? 0;
                    margins.Add(new Box(windowBox.X1 - marginLeftWidth, windowY, marginLeftWidth, windowHeight));
                    margins.Add(new Box(windowBox.X2, windowY, marginRightWidth, windowHeight));
                    largestMz = Math.Max(windowBox.X2 + marginRightWidth, largestMz);
                    smallestMz = Math.Min(windowBox.X1 - marginLeftWidth, smallestMz);
                }
                largestMz = Math.Max(largestMz, windowBox.X2);
                smallestMz = Math.Min(smallestMz, windowBox.X1);
            }
        }

        int cycleCount = overlap ? windowCount / 2 : windowCount;
        for (int cycle = 0; cycle < TOTAL_CYCLES_SHOWN; cycle++)
        {
            int currentCycleStart = cycle * cycleCount;
            var currentCycleWindows = windows.GetRange(currentCycleStart, cycleCount);
            var nextCycleWindows = cycle < TOTAL_CYCLES_SHOWN - 1
                ? windows.GetRange(currentCycleStart + cycleCount, cycleCount)
                : null;

            for (int i = 0; i < currentCycleWindows.Count; i++)
            {
                var current = currentCycleWindows[i];
                if (i < currentCycleWindows.Count - 1)
                {
                    var next = currentCycleWindows[i + 1];
                    if (current.X2 < next.X1)
                        gaps.Add(new Box(current.X2, Math.Floor(current.Y1), next.X1 - current.X2, 1));
                    if (current.X2 > next.X1)
                        overlaps.Add(new Box(next.X1, Math.Floor(current.Y1), current.X2 - next.X1, 1));
                }

                if (overlap && i % 2 == 0 && nextCycleWindows != null)
                {
                    int leftBoxIndex = cycle % 2 == 0 ? i : i - 1;
                    int rightBoxIndex = cycle % 2 == 0 ? i + 1 : i;
                    var rayLeft = leftBoxIndex >= 0 ? GetOverlapRay(current, nextCycleWindows[leftBoxIndex]) : null;
                    var rayRight = rightBoxIndex < nextCycleWindows.Count ? GetOverlapRay(current, nextCycleWindows[rightBoxIndex]) : null;
                    // A window overlapping only one window of the next cycle sends its whole width down to it
                    if (rayLeft != null && rayRight == null)
                        rayLeft = rayLeft.Value with { X1 = current.X1, Width = current.Width };
                    else if (rayRight != null && rayLeft == null)
                        rayRight = rayRight.Value with { X1 = current.X1, Width = current.Width };
                    if (rayLeft != null)
                        rays.Add(rayLeft.Value);
                    if (rayRight != null)
                        rays.Add(rayRight.Value);
                }
            }
        }

        // ZedGraph draws the first box added on top, so the windows go over everything else
        var plot = _graph.Plot;
        AddBoxes(plot, rays, OVERLAP_RAY_COLOR, false, _overlapRays);
        AddBoxes(plot, overlaps, OVERLAP_COLOR, true, _overlaps);
        AddBoxes(plot, gaps, GAP_COLOR, true, _gaps);
        AddBoxes(plot, margins, MARGIN_COLOR, true, _margins);
        AddBoxes(plot, windows, WINDOW_COLOR, true, null);

        plot.Title(TITLE_MEASUREMENT);
        plot.XLabel("m/z");
        plot.YLabel("Cycle");
        if (windowCount > 0)
            _graph.FullXRangeProvider = () => (smallestMz, largestMz);
        // The first cycle at the top
        _graph.FixedYRange = (Y_SCALE_MAX, Y_SCALE_MIN);
        _graph.ShowPlot();
    }

    /// <summary>As DiaIsolationWindowsGraphForm.GetOverLapRay: the m/z a window shares with one of the next cycle, from the top of the one to the top of the other, or null when they share none.</summary>
    private static Box? GetOverlapRay(Box top, Box bottom)
    {
        double height = bottom.Y1 - top.Y1;
        if (bottom.X2 > top.X1 && bottom.X2 <= top.X2)
        {
            double x1 = Math.Max(top.X1, bottom.X1);
            return new Box(x1, top.Y1, bottom.X2 - x1, height);
        }
        if (bottom.X1 < top.X2 && bottom.X1 >= top.X1)
            return new Box(bottom.X1, top.Y1, Math.Min(bottom.X2, top.X2) - bottom.X1, height);
        if (top.X1 > bottom.X1 && top.X2 < bottom.X2)
            return new Box(top.X1, top.Y1, top.Width, height);
        return null;
    }

    private static void AddBoxes(Plot plot, IEnumerable<Box> boxes, Color color, bool outlined, List<IPlottable>? added)
    {
        foreach (var box in boxes)
        {
            var rectangle = plot.Add.Rectangle(box.X1, box.X2, box.Y1, box.Y1 + box.Height);
            rectangle.FillStyle.Color = color;
            rectangle.LineStyle.Color = outlined ? color : Colors.Transparent;
            rectangle.LineStyle.Width = outlined ? 1 : 0;
            added?.Add(rectangle);
        }
    }
}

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
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace Pwiz.SeeMS.Controls;

/// <summary>One plot area of a <see cref="GraphControl"/>: the items overlaid in it and its zoom.</summary>
internal sealed class GraphPane
{
    private readonly Stack<(double Min, double Max)> _zoomHistory = new();
    private int _loadGeneration;

    public GraphPane(GraphKind kind)
    {
        Kind = kind;
    }

    public GraphKind Kind { get; }
    public List<GraphItem> Items { get; } = new();
    public List<PlotData> Data { get; } = new();

    /// <summary>Set while the items are being read, or when reading them failed.</summary>
    public string? Status { get; set; }

    /// <summary>The visible X range, or null to show everything.</summary>
    public (double Min, double Max)? XRange { get; private set; }

    public Rect Bounds { get; set; }
    public Rect PlotArea { get; set; }

    public GraphItem? FirstItem => Items.Count > 0 ? Items[0] : null;

    public (double Min, double Max) FullXRange()
    {
        double min = double.MaxValue, max = double.MinValue;
        foreach (var data in Data.Where(d => d.Points.Count > 0))
        {
            min = Math.Min(min, data.Points.X[0]);
            max = Math.Max(max, data.Points.X[^1]);
        }
        if (min > max)
            return (0, 1);
        if (min == max)
            return (min - 1, max + 1);
        // A little room each side so the outermost sticks are not on the axis.
        double pad = (max - min) * 0.02;
        return (Data.Any(d => d.IsSticks) ? min - pad : min, Data.Any(d => d.IsSticks) ? max + pad : max);
    }

    public (double Min, double Max) VisibleXRange() => XRange ?? FullXRange();

    public double VisibleYMax()
    {
        var (x0, x1) = VisibleXRange();
        double max = 0;
        foreach (var data in Data)
        {
            var points = data.Points;
            int start = points.LowerBound(x0);
            for (int i = start; i < points.Count && points.X[i] <= x1; ++i)
                max = Math.Max(max, points.Y[i]);
        }
        return max > 0 ? max * 1.1 : 1;
    }

    public void ZoomTo(double min, double max, bool remember = true)
    {
        if (max <= min)
            return;
        if (remember)
            _zoomHistory.Push(VisibleXRange());
        XRange = (min, max);
    }

    public bool UndoZoom()
    {
        if (_zoomHistory.Count == 0)
            return false;
        XRange = _zoomHistory.Pop();
        return true;
    }

    public void Unzoom()
    {
        _zoomHistory.Clear();
        XRange = null;
    }

    public int NextLoadGeneration() => ++_loadGeneration;
    public bool IsCurrentLoad(int generation) => generation == _loadGeneration;
}

internal sealed class GraphPointEventArgs : EventArgs
{
    public GraphPointEventArgs(GraphPane pane, PlotData data, int index)
    {
        Pane = pane;
        Data = data;
        Index = index;
    }

    public GraphPane Pane { get; }
    public PlotData Data { get; }
    public int Index { get; }
}

/// <summary>
/// Draws spectra and chromatograms in one or more stacked panes. Drag zooms the X axis, Ctrl+drag
/// pans, the wheel zooms about the pointer, a middle click undoes a zoom and a double-click shows
/// everything; the left and right arrow keys ask for the previous or next item.
/// </summary>
internal sealed class GraphControl : Control
{
    private const double DragThreshold = 4;
    private static readonly Color[] s_overlayColors = { Colors.Blue, Colors.Red, Colors.Green, Colors.DarkOrange, Colors.Purple, Colors.Teal, Colors.Brown, Colors.Magenta };
    private static readonly Typeface s_typeface = new(FontFamily.Default);
    private static readonly string[] s_pngPatterns = { "*.png" };
    private static readonly Typeface s_boldTypeface = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);

    private readonly AppSettings _settings;
    private readonly ProcessingManager _processing;
    private GraphPane? _dragPane;
    private Point _dragStart;
    private Point _dragCurrent;
    private bool _dragging;
    private bool _panning;
    private (double Min, double Max) _panStartRange;

    public GraphControl(AppSettings settings, ProcessingManager processing)
    {
        _settings = settings;
        _processing = processing;
        Focusable = true;
        ClipToBounds = true;
        ContextRequested += Graph_ContextRequested;
    }

    public List<GraphPane> Panes { get; } = new();

    /// <summary>The pane last clicked, which the arrow keys move through.</summary>
    public GraphPane? ActivePane { get; private set; }

    /// <summary>Zooming one pane zooms the other panes of the same kind.</summary>
    public bool SynchronizeZoom { get; set; } = true;

    /// <summary>Panes side by side instead of one above the other.</summary>
    public bool Tiled { get; set; }

    /// <summary>A click (not a drag) near a point.</summary>
    public event EventHandler<GraphPointEventArgs>? PointClicked;

    /// <summary>An arrow key: -1 for the previous item in the active pane, +1 for the next.</summary>
    public event Action<GraphPane, int>? NavigateRequested;

    /// <summary>A click made another pane the active one.</summary>
    public event EventHandler? ActivePaneChanged;

    /// <summary>A pane's items were read (or failed to be).</summary>
    public event Action<GraphPane>? PaneLoaded;

    private void SetActivePane(GraphPane pane)
    {
        if (ActivePane == pane)
            return;
        ActivePane = pane;
        ActivePaneChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Lets the owner add its own commands to the context menu of a pane.</summary>
    public Action<GraphPane?, ContextMenu>? ExtendContextMenu { get; set; }

    public string Title => string.Join(", ", Panes.Select(p => p.FirstItem?.Title).Where(t => t != null));

    /// <summary>Replaces the items of <paramref name="pane"/>, keeping its zoom, and reads them.</summary>
    public void SetItems(GraphPane pane, IEnumerable<GraphItem> items)
    {
        pane.Items.Clear();
        pane.Items.AddRange(items);
        Load(pane);
    }

    public GraphPane AddPane(GraphKind kind, IEnumerable<GraphItem> items)
    {
        var pane = new GraphPane(kind);
        Panes.Add(pane);
        ActivePane ??= pane;
        SetItems(pane, items);
        return pane;
    }

    public void RemovePane(GraphPane pane)
    {
        Panes.Remove(pane);
        if (ActivePane == pane)
            ActivePane = Panes.FirstOrDefault();
        InvalidateVisual();
    }

    /// <summary>Reads every pane again, as after a change to the processing.</summary>
    public void ReloadAll()
    {
        foreach (var pane in Panes)
            Load(pane);
    }

    private void Load(GraphPane pane)
    {
        int generation = pane.NextLoadGeneration();
        pane.Status = "Loading...";
        InvalidateVisual();
        var items = pane.Items.ToList();
        Task.Run(() =>
        {
            try
            {
                var data = items.Select(item => item.Load(_settings, _processing)).ToList();
                Dispatcher.UIThread.Post(() => ItemsLoaded(pane, generation, data, null));
            }
            catch (Exception e)
            {
                Program.Log("Error reading " + string.Join(", ", items) + ": " + e);
                Dispatcher.UIThread.Post(() => ItemsLoaded(pane, generation, new List<PlotData>(), "Error: " + e.Message));
            }
        });
    }

    private void ItemsLoaded(GraphPane pane, int generation, List<PlotData> data, string? error)
    {
        if (!pane.IsCurrentLoad(generation))
            return;
        pane.Data.Clear();
        pane.Data.AddRange(data);
        pane.Status = error;
        PaneLoaded?.Invoke(pane);
        // A zoom outside the new data would show nothing.
        if (pane.XRange is { } range)
        {
            var (fullMin, fullMax) = pane.FullXRange();
            if (range.Max < fullMin || range.Min > fullMax)
                pane.Unzoom();
        }
        InvalidateVisual();
    }

    #region Layout and drawing

    private void LayoutPanes()
    {
        var bounds = new Rect(Bounds.Size);
        int count = Panes.Count;
        if (count == 0)
            return;
        int columns = Tiled ? (int)Math.Ceiling(Math.Sqrt(count)) : 1;
        int rows = (int)Math.Ceiling(count / (double)columns);
        double width = bounds.Width / columns;
        double height = bounds.Height / rows;
        for (int i = 0; i < count; ++i)
        {
            var paneBounds = new Rect(i % columns * width, i / columns * height, width, height);
            Panes[i].Bounds = paneBounds;
            Panes[i].PlotArea = new Rect(paneBounds.X + 72, paneBounds.Y + 26, Math.Max(10, paneBounds.Width - 72 - 16), Math.Max(10, paneBounds.Height - 26 - 42));
        }
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Brushes.White, null, new Rect(Bounds.Size));
        LayoutPanes();
        foreach (var pane in Panes)
            DrawPane(context, pane);

        if (_dragging && !_panning && _dragPane != null)
        {
            var plot = _dragPane.PlotArea;
            double x0 = Math.Clamp(Math.Min(_dragStart.X, _dragCurrent.X), plot.Left, plot.Right);
            double x1 = Math.Clamp(Math.Max(_dragStart.X, _dragCurrent.X), plot.Left, plot.Right);
            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(48, 0, 120, 215)), new Pen(Brushes.SteelBlue), new Rect(x0, plot.Top, x1 - x0, plot.Height));
        }
    }

    private static FormattedText Text(string text, double size, IBrush brush, bool bold = false) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold ? s_boldTypeface : s_typeface, size, brush);

    private void DrawPane(DrawingContext context, GraphPane pane)
    {
        var plot = pane.PlotArea;
        var axisPen = new Pen(Brushes.Black);
        var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(232, 232, 232)));

        var title = pane.FirstItem?.Title ?? string.Empty;
        if (pane.Items.Count > 1)
            title = pane.Items.Count.ToString(CultureInfo.CurrentCulture) + " items";
        var titleText = Text(title, 13, Brushes.Black, true);
        titleText.MaxTextWidth = Math.Max(1, pane.Bounds.Width - 8);
        titleText.MaxLineCount = 1;
        titleText.Trimming = TextTrimming.CharacterEllipsis;
        context.DrawText(titleText, new Point(pane.Bounds.X + Math.Max(4, (pane.Bounds.Width - titleText.Width) / 2), pane.Bounds.Y + 4));

        var (x0, x1) = pane.VisibleXRange();
        double yMax = pane.VisibleYMax();
        double ToPixelX(double x) => plot.Left + (x - x0) / (x1 - x0) * plot.Width;
        double ToPixelY(double y) => plot.Bottom - y / yMax * plot.Height;

        // Grid and ticks.
        foreach (double tick in NiceTicks(x0, x1, Math.Max(2, (int)(plot.Width / 90))))
        {
            double px = ToPixelX(tick);
            context.DrawLine(gridPen, new Point(px, plot.Top), new Point(px, plot.Bottom));
            context.DrawLine(axisPen, new Point(px, plot.Bottom), new Point(px, plot.Bottom + 4));
            var label = Text(FormatAxis(tick, x1 - x0), 11, Brushes.Black);
            context.DrawText(label, new Point(px - label.Width / 2, plot.Bottom + 5));
        }
        foreach (double tick in NiceTicks(0, yMax, Math.Max(2, (int)(plot.Height / 50))))
        {
            double py = ToPixelY(tick);
            context.DrawLine(gridPen, new Point(plot.Left, py), new Point(plot.Right, py));
            context.DrawLine(axisPen, new Point(plot.Left - 4, py), new Point(plot.Left, py));
            var label = Text(FormatIntensity(tick, yMax), 11, Brushes.Black);
            context.DrawText(label, new Point(plot.Left - 6 - label.Width, py - label.Height / 2));
        }

        var first = pane.Data.FirstOrDefault();
        if (first != null)
        {
            var xTitle = Text(first.XAxisTitle, 12, Brushes.Black, true);
            context.DrawText(xTitle, new Point(plot.Left + (plot.Width - xTitle.Width) / 2, plot.Bottom + 21));
            var yTitle = Text(first.YAxisTitle, 12, Brushes.Black, true);
            using (context.PushTransform(Matrix.CreateTranslation(-yTitle.Width / 2, -yTitle.Height / 2) *
                                         Matrix.CreateRotation(-Math.PI / 2) *
                                         Matrix.CreateTranslation(pane.Bounds.X + 4 + yTitle.Height / 2, plot.Top + plot.Height / 2)))
            {
                context.DrawText(yTitle, new Point(0, 0));
            }
        }

        using (context.PushClip(plot))
        {
            foreach (var data in pane.Data)
                DrawAnnotations(context, pane, data, true, ToPixelX, ToPixelY);

            for (int i = 0; i < pane.Data.Count; ++i)
            {
                var data = pane.Data[i];
                var color = pane.Data.Count > 1 ? s_overlayColors[i % s_overlayColors.Length] : data.Color;
                DrawCurve(context, data, new Pen(new SolidColorBrush(color), 1), x0, x1, ToPixelX, ToPixelY);
            }
        }

        foreach (var data in pane.Data)
        {
            DrawPointLabels(context, pane, data, x0, x1, ToPixelX, ToPixelY);
            DrawAnnotations(context, pane, data, false, ToPixelX, ToPixelY);
        }

        context.DrawRectangle(null, axisPen, plot);

        if (pane.Data.Count > 1)
            DrawLegend(context, pane);

        var info = pane.Data.SelectMany(d => d.InfoLines).ToList();
        if (info.Count > 0)
        {
            var infoText = Text(string.Join(Environment.NewLine, info), 11, Brushes.Black);
            var origin = new Point(plot.Right - infoText.Width - 6, plot.Top + 4);
            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), null, new Rect(origin, new Size(infoText.Width, infoText.Height)).Inflate(3));
            context.DrawText(infoText, origin);
        }

        if (pane.Status != null)
        {
            var status = Text(pane.Status, 14, Brushes.DimGray);
            context.DrawText(status, new Point(plot.Left + (plot.Width - status.Width) / 2, plot.Top + (plot.Height - status.Height) / 2));
        }
        else if (pane.Data.All(d => d.Points.Count == 0))
        {
            var empty = Text("No data points", 14, Brushes.DimGray);
            context.DrawText(empty, new Point(plot.Left + (plot.Width - empty.Width) / 2, plot.Top + (plot.Height - empty.Height) / 2));
        }
    }

    /// <summary>
    /// Draws a curve with at most a few segments per pixel column: the minimum and maximum within
    /// each column look the same as every point in it, and a million-point profile stays fast.
    /// </summary>
    private static void DrawCurve(DrawingContext context, PlotData data, Pen pen, double x0, double x1,
                                  Func<double, double> toPixelX, Func<double, double> toPixelY)
    {
        var points = data.Points;
        if (points.Count == 0)
            return;
        // One point beyond each edge so lines run off the plot instead of stopping short.
        int start = Math.Max(0, points.LowerBound(x0) - 1);
        int end = Math.Min(points.Count, points.LowerBound(x1) + 1);
        if (end <= start)
            return;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            double baseline = toPixelY(0);
            if (data.IsSticks)
            {
                int column = int.MinValue;
                double columnMax = 0;
                void Flush()
                {
                    if (column == int.MinValue)
                        return;
                    ctx.BeginFigure(new Point(column + 0.5, baseline), false);
                    ctx.LineTo(new Point(column + 0.5, toPixelY(columnMax)));
                    ctx.EndFigure(false);
                }
                for (int i = start; i < end; ++i)
                {
                    int px = (int)Math.Floor(toPixelX(points.X[i]));
                    if (px != column)
                    {
                        Flush();
                        column = px;
                        columnMax = 0;
                    }
                    columnMax = Math.Max(columnMax, points.Y[i]);
                }
                Flush();
            }
            else
            {
                bool begun = false;
                int column = int.MinValue;
                double columnMin = 0, columnMax = 0, lastY = 0;
                void Add(Point p)
                {
                    if (!begun)
                    {
                        ctx.BeginFigure(p, false);
                        begun = true;
                    }
                    else
                    {
                        ctx.LineTo(p);
                    }
                }
                for (int i = start; i < end; ++i)
                {
                    double px = toPixelX(points.X[i]);
                    int c = (int)Math.Floor(px);
                    double y = points.Y[i];
                    if (c == column)
                    {
                        columnMin = Math.Min(columnMin, y);
                        columnMax = Math.Max(columnMax, y);
                        lastY = y;
                        continue;
                    }
                    if (column != int.MinValue && columnMax > columnMin)
                    {
                        Add(new Point(column + 0.5, toPixelY(columnMax)));
                        Add(new Point(column + 0.5, toPixelY(columnMin)));
                        Add(new Point(column + 0.5, toPixelY(lastY)));
                    }
                    Add(new Point(px, toPixelY(y)));
                    column = c;
                    columnMin = columnMax = lastY = y;
                }
                if (begun)
                    ctx.EndFigure(false);
            }
        }
        context.DrawGeometry(null, pen, geometry);
    }

    private static (double X, double Y) ToPixel(GraphPane pane, CoordinateFrame frame, double x, double y,
                                         Func<double, double> toPixelX, Func<double, double> toPixelY)
    {
        var plot = pane.PlotArea;
        return frame switch
        {
            CoordinateFrame.Data => (toPixelX(x), toPixelY(y)),
            CoordinateFrame.XDataYFraction => (toPixelX(x), plot.Top + y * plot.Height),
            _ => (plot.Left + x * plot.Width, plot.Top + y * plot.Height),
        };
    }

    private static void DrawAnnotations(DrawingContext context, GraphPane pane, PlotData data, bool behindData,
                                 Func<double, double> toPixelX, Func<double, double> toPixelY)
    {
        foreach (var annotation in data.Annotations.Where(a => a.BehindData == behindData))
        {
            using var clip = annotation.ClipToPlot ? context.PushClip(pane.PlotArea) : default(DrawingContext.PushedState?);
            switch (annotation)
            {
                case GraphLine line:
                {
                    var (ax, ay) = ToPixel(pane, line.Frame, line.X1, line.Y1, toPixelX, toPixelY);
                    var (bx, by) = ToPixel(pane, line.Frame, line.X2, line.Y2, toPixelX, toPixelY);
                    var dash = line.Dash switch { LineDash.Dash => DashStyle.Dash, LineDash.Dot => DashStyle.Dot, _ => null };
                    context.DrawLine(new Pen(new SolidColorBrush(line.Color), line.Width, dash), new Point(ax, ay), new Point(bx, by));
                    break;
                }
                case GraphText text:
                {
                    var (px, py) = ToPixel(pane, text.Frame, text.X, text.Y, toPixelX, toPixelY);
                    var formatted = Text(text.Text, text.FontSize, new SolidColorBrush(text.Color), text.Bold);
                    formatted.TextAlignment = TextAlignment.Center;
                    double left = text.AnchorX switch { TextAnchorX.Left => px, TextAnchorX.Right => px - formatted.Width, _ => px - formatted.Width / 2 };
                    double top = text.AnchorY switch { TextAnchorY.Top => py, TextAnchorY.Center => py - formatted.Height / 2, _ => py - formatted.Height - 2 };
                    if (text.WhiteBackground)
                        context.DrawRectangle(Brushes.White, null, new Rect(left - 1, top, formatted.Width + 2, formatted.Height));
                    context.DrawText(formatted, new Point(left, top));
                    break;
                }
            }
        }
    }

    /// <summary>Labels the most intense points that have room, as the settings ask for this kind of graph.</summary>
    private void DrawPointLabels(DrawingContext context, GraphPane pane, PlotData data, double x0, double x1,
                                 Func<double, double> toPixelX, Func<double, double> toPixelY)
    {
        bool labelX = data.Kind == GraphKind.Spectrum ? _settings.ShowScanMzLabels : _settings.ShowChromatogramTimeLabels;
        bool labelY = data.Kind == GraphKind.Spectrum ? _settings.ShowScanIntensityLabels : _settings.ShowChromatogramIntensityLabels;
        if (!labelX && !labelY || data.Points.Count == 0)
            return;

        var points = data.Points;
        int start = points.LowerBound(x0);
        int end = points.LowerBound(x1);
        if (end <= start)
            return;

        // Local maxima only: the points of a profile peak's flank would crowd out the next peak.
        var candidates = new List<int>();
        for (int i = start; i < end; ++i)
        {
            double y = points.Y[i];
            if (y <= 0)
                continue;
            if (!data.IsSticks && (i > 0 && points.Y[i - 1] > y || i + 1 < points.Count && points.Y[i + 1] > y))
                continue;
            candidates.Add(i);
        }
        candidates.Sort((a, b) => points.Y[b].CompareTo(points.Y[a]));

        string format = "F" + _settings.DecimalPlaces.ToString(CultureInfo.InvariantCulture);
        var placed = new List<Rect>();
        var plot = pane.PlotArea;
        var brush = Brushes.Black;
        foreach (int i in candidates.Take(500))
        {
            if (placed.Count >= 60)
                break;
            var parts = new List<string>();
            if (labelX)
                parts.Add(points.X[i].ToString(format, CultureInfo.CurrentCulture));
            if (labelY)
                parts.Add(points.Y[i].ToString(points.Y[i] >= 10000 ? "0.###e+0" : format, CultureInfo.CurrentCulture));
            var text = Text(string.Join(Environment.NewLine, parts), 10, brush);
            text.TextAlignment = TextAlignment.Center;
            double px = toPixelX(points.X[i]);
            double py = toPixelY(points.Y[i]);
            var rect = new Rect(px - text.Width / 2, py - text.Height - 2, text.Width, text.Height);
            if (rect.Left < plot.Left || rect.Right > plot.Right || rect.Top < plot.Top - 20 || placed.Any(r => r.Intersects(rect)))
                continue;
            placed.Add(rect);
            context.DrawText(text, rect.TopLeft);
        }
    }

    private static void DrawLegend(DrawingContext context, GraphPane pane)
    {
        var plot = pane.PlotArea;
        double y = plot.Top + 4;
        for (int i = 0; i < pane.Data.Count; ++i)
        {
            var color = s_overlayColors[i % s_overlayColors.Length];
            var text = Text(pane.Data[i].Title, 11, Brushes.Black);
            text.MaxTextWidth = Math.Max(1, plot.Width / 2);
            text.MaxLineCount = 1;
            text.Trimming = TextTrimming.CharacterEllipsis;
            var origin = new Point(plot.Left + 8, y);
            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), null, new Rect(origin.X - 2, y - 1, text.Width + 30, text.Height + 2));
            context.DrawLine(new Pen(new SolidColorBrush(color), 2), new Point(origin.X, y + text.Height / 2), new Point(origin.X + 20, y + text.Height / 2));
            context.DrawText(text, new Point(origin.X + 24, y));
            y += text.Height + 2;
        }
    }

    /// <summary>Ticks at 1, 2 or 5 times a power of ten, about <paramref name="target"/> of them.</summary>
    internal static IEnumerable<double> NiceTicks(double min, double max, int target)
    {
        double range = max - min;
        if (range <= 0 || double.IsNaN(range) || double.IsInfinity(range))
            yield break;
        double rough = range / target;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        double ratio = rough / magnitude;
        double step = magnitude * (ratio <= 1.5 ? 1 : ratio <= 3 ? 2 : ratio <= 7 ? 5 : 10);
        for (double tick = Math.Ceiling(min / step) * step; tick <= max + step * 1e-9; tick += step)
            yield return Math.Abs(tick) < step * 1e-9 ? 0 : tick;
    }

    private static string FormatAxis(double value, double range)
    {
        int decimals = range <= 0 ? 0 : Math.Clamp((int)Math.Ceiling(-Math.Log10(range / 10)), 0, 6);
        return value.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture);
    }

    private static string FormatIntensity(double value, double max) =>
        value == 0 ? "0" : max >= 10000 ? value.ToString("0.#e+0", CultureInfo.CurrentCulture) : value.ToString("G4", CultureInfo.CurrentCulture);

    #endregion

    #region Mouse and keyboard

    private GraphPane? PaneAt(Point point) => Panes.FirstOrDefault(p => p.Bounds.Contains(point));

    private void ZoomPane(GraphPane pane, double min, double max, bool remember = true)
    {
        pane.ZoomTo(min, max, remember);
        if (SynchronizeZoom)
        {
            foreach (var other in Panes.Where(p => p != pane && p.Kind == pane.Kind))
                other.ZoomTo(min, max, remember);
        }
        InvalidateVisual();
    }

    private void ForEachSynchronized(GraphPane pane, Action<GraphPane> action)
    {
        action(pane);
        if (SynchronizeZoom)
        {
            foreach (var other in Panes.Where(p => p != pane && p.Kind == pane.Kind))
                action(other);
        }
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var position = e.GetPosition(this);
        var pane = PaneAt(position);
        if (pane == null)
            return;
        SetActivePane(pane);
        var properties = e.GetCurrentPoint(this).Properties;

        if (properties.IsMiddleButtonPressed)
        {
            ForEachSynchronized(pane, p => p.UndoZoom());
            e.Handled = true;
            return;
        }
        if (!properties.IsLeftButtonPressed)
            return;
        if (e.ClickCount == 2)
        {
            ForEachSynchronized(pane, p => p.Unzoom());
            e.Handled = true;
            return;
        }

        _dragPane = pane;
        _dragStart = _dragCurrent = position;
        _dragging = false;
        _panning = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        _panStartRange = pane.VisibleXRange();
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragPane == null)
            return;
        _dragCurrent = e.GetPosition(this);
        if (!_dragging && Math.Abs(_dragCurrent.X - _dragStart.X) < DragThreshold)
            return;
        _dragging = true;
        if (_panning)
        {
            var (min, max) = _panStartRange;
            double shift = (_dragStart.X - _dragCurrent.X) / _dragPane.PlotArea.Width * (max - min);
            ZoomPane(_dragPane, min + shift, max + shift, false);
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var pane = _dragPane;
        if (pane == null)
            return;
        _dragPane = null;
        e.Pointer.Capture(null);
        var plot = pane.PlotArea;
        var (x0, x1) = pane.VisibleXRange();
        double ToDataX(double px) => x0 + (Math.Clamp(px, plot.Left, plot.Right) - plot.Left) / plot.Width * (x1 - x0);

        if (_dragging)
        {
            _dragging = false;
            if (_panning)
            {
                // Remember where the pan started, so a middle click goes back there.
                var end = pane.VisibleXRange();
                ForEachSynchronized(pane, p =>
                {
                    p.ZoomTo(_panStartRange.Min, _panStartRange.Max, false);
                    p.ZoomTo(end.Min, end.Max);
                });
            }
            else
            {
                double a = ToDataX(Math.Min(_dragStart.X, _dragCurrent.X));
                double b = ToDataX(Math.Max(_dragStart.X, _dragCurrent.X));
                if (b > a)
                    ZoomPane(pane, a, b);
            }
            InvalidateVisual();
            return;
        }

        if (e.InitialPressMouseButton == MouseButton.Left && plot.Contains(_dragStart))
            RaisePointClicked(pane, ToDataX(_dragStart.X));
    }

    private void RaisePointClicked(GraphPane pane, double x)
    {
        // The nearest point within a few pixels, in any of the pane's curves.
        var plot = pane.PlotArea;
        var (x0, x1) = pane.VisibleXRange();
        double tolerance = 5 * (x1 - x0) / plot.Width;
        PlotData? best = null;
        int bestIndex = -1;
        double bestDistance = double.MaxValue;
        foreach (var data in pane.Data)
        {
            var points = data.Points;
            int i = points.LowerBound(x - tolerance);
            for (; i < points.Count && points.X[i] <= x + tolerance; ++i)
            {
                double distance = Math.Abs(points.X[i] - x);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = data;
                    bestIndex = i;
                }
            }
        }
        if (best != null)
            PointClicked?.Invoke(this, new GraphPointEventArgs(pane, best, bestIndex));
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var position = e.GetPosition(this);
        var pane = PaneAt(position);
        if (pane == null || !pane.PlotArea.Contains(position))
            return;
        var (x0, x1) = pane.VisibleXRange();
        double anchor = x0 + (position.X - pane.PlotArea.Left) / pane.PlotArea.Width * (x1 - x0);
        double factor = e.Delta.Y > 0 ? 1 / 1.25 : 1.25;
        var (fullMin, fullMax) = pane.FullXRange();
        double min = anchor - (anchor - x0) * factor;
        double max = anchor + (x1 - anchor) * factor;
        if (max - min >= fullMax - fullMin)
            ForEachSynchronized(pane, p => p.Unzoom());
        else
            ZoomPane(pane, min, max);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (ActivePane == null)
            return;
        if (e.Key is Key.Left or Key.Right)
        {
            NavigateRequested?.Invoke(ActivePane, e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
        }
    }

    private void Graph_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        GraphPane? pane = null;
        if (e.TryGetPosition(this, out var position))
            pane = PaneAt(position);
        pane ??= ActivePane;
        if (pane != null)
            SetActivePane(pane);

        var menu = new ContextMenu();
        var items = new List<Control>
        {
            MenuItem("Copy Image", async () => await CopyImageAsync()),
            MenuItem("Save Image...", async () => await SaveImageAsync()),
            new Separator(),
            CheckItem("Stacked", !Tiled, () => { Tiled = false; InvalidateVisual(); }),
            CheckItem("Tiled", Tiled, () => { Tiled = true; InvalidateVisual(); }),
            CheckItem("Synchronize Zoom", SynchronizeZoom, () => SynchronizeZoom = !SynchronizeZoom),
            MenuItem("Show All", () => { foreach (var p in Panes) p.Unzoom(); InvalidateVisual(); return Task.CompletedTask; }),
        };
        foreach (var item in items)
            menu.Items.Add(item);
        ExtendContextMenu?.Invoke(pane, menu);
        menu.Open(this);
        e.Handled = true;
    }

    internal static MenuItem MenuItem(string header, Func<Task> action)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) =>
        {
            try
            {
                await action();
            }
            catch (Exception x)
            {
                Program.HandleException(header, x);
            }
        };
        return item;
    }

    internal static MenuItem CheckItem(string header, bool isChecked, Action action)
    {
        var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = isChecked };
        item.Click += (_, _) => action();
        return item;
    }

    #endregion

    #region Images

    public Avalonia.Media.Imaging.RenderTargetBitmap RenderImage()
    {
        var size = new PixelSize(Math.Max(1, (int)Bounds.Width), Math.Max(1, (int)Bounds.Height));
        var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
        bitmap.Render(this);
        return bitmap;
    }

    public async Task CopyImageAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null)
            return;
        using var bitmap = RenderImage();
        await Avalonia.Input.Platform.ClipboardExtensions.SetBitmapAsync(clipboard, bitmap);
    }

    public async Task SaveImageAsync()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage == null)
            return;
        var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Save Image",
            DefaultExtension = "png",
            SuggestedFileName = "graph.png",
            FileTypeChoices = new[] { new Avalonia.Platform.Storage.FilePickerFileType("PNG image") { Patterns = s_pngPatterns } },
        });
        if (file == null)
            return;
        using var bitmap = RenderImage();
        await using var stream = await file.OpenWriteAsync();
        bitmap.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    #endregion
}

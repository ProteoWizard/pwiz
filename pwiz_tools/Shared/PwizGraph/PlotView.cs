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
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using ScottPlot;
using ScottPlot.Avalonia;

namespace Pwiz.Graph;

/// <summary>How the visible X range changed.</summary>
public enum XRangeChange
{
    /// <summary>Zoomed or panned to <see cref="XRangeChangedEventArgs.Min"/> to <see cref="XRangeChangedEventArgs.Max"/>.</summary>
    Zoom,
    /// <summary>Went back to the range before the last zoom.</summary>
    Undo,
    /// <summary>Showed everything.</summary>
    ShowAll,
}

/// <summary>Says how a gesture changed a graph's visible X range.</summary>
public sealed class XRangeChangedEventArgs : EventArgs
{
    /// <summary>A change to the visible X range.</summary>
    public XRangeChangedEventArgs(XRangeChange change, double min, double max, bool remember)
    {
        Change = change;
        Min = min;
        Max = max;
        Remember = remember;
    }

    /// <summary>How the range changed.</summary>
    public XRangeChange Change { get; }
    /// <summary>The new lower end of the range, for a zoom.</summary>
    public double Min { get; }
    /// <summary>The new upper end of the range, for a zoom.</summary>
    public double Max { get; }

    /// <summary>Whether the range zoomed from goes on the history an undo returns to.</summary>
    public bool Remember { get; }
}

/// <summary>Says where a click on a graph was.</summary>
public sealed class PlotClickedEventArgs : EventArgs
{
    /// <summary>A click at a point in data units.</summary>
    public PlotClickedEventArgs(double x, double y, double unitsPerPixelX, double unitsPerPixelY)
    {
        X = x;
        Y = y;
        UnitsPerPixelX = unitsPerPixelX;
        UnitsPerPixelY = unitsPerPixelY;
    }

    /// <summary>Where the click was, in data units.</summary>
    public double X { get; }
    /// <summary>The Y of the click, in data units.</summary>
    public double Y { get; }

    /// <summary>The width of a pixel in X data units, to say how near a point must be to count.</summary>
    public double UnitsPerPixelX { get; }

    /// <summary>The height of a pixel in Y data units.</summary>
    public double UnitsPerPixelY { get; }
}

/// <summary>
/// A ScottPlot graph that zooms as Skyline's and SeeMS's graphs do: a drag zooms the X axis to the
/// range dragged over, Ctrl+drag pans, the wheel zooms about the pointer, a middle click undoes a zoom
/// and a double-click shows everything. A message can stand in place of the graph. UI thread only.
/// </summary>
public class PlotView : Panel
{
    private const double DRAG_THRESHOLD = 4;
    private const double WHEEL_ZOOM_FACTOR = 1.25;
    // The headroom above the highest visible point when the Y axis follows the X zoom
    private const double Y_HEADROOM = 1.1;
    private const float AXIS_TITLE_FONT_SIZE = 13;
    private static readonly string[] PNG_PATTERNS = { "*.png" };
    // The image size of a graph never yet shown, as when it opened behind another tab
    private static readonly Size DEFAULT_IMAGE_SIZE = new(800, 600);

    private readonly AvaPlot _avaPlot = new();
    // The size the graph was last shown at, which its image keeps while the graph is hidden
    private Size _imageSize = DEFAULT_IMAGE_SIZE;
    private readonly GestureLayer _gestures;
    private readonly TextBlock _message = new()
    {
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        Foreground = Brushes.DimGray,
        FontSize = 14,
        IsHitTestVisible = false,
        IsVisible = false,
    };
    private readonly Stack<(double Min, double Max)> _zoomHistory = new();
    private bool _pressed;
    private bool _dragging;
    private bool _panning;
    // True for a drag that started beneath the X axis while something listens for those
    private bool _axisDrag;
    private Point _dragStart;
    private Point _dragCurrent;
    private (double Min, double Max) _panStartRange;

    /// <summary>An empty graph.</summary>
    public PlotView()
    {
        // These gestures replace ScottPlot's own, which zoom both axes and pan with the left button
        _avaPlot.UserInputProcessor.Disable();
        // Axis titles the size of Skyline's, smaller than ScottPlot's, so a long one fits beside a short graph
        foreach (var axis in new IAxis[] { Plot.Axes.Left, Plot.Axes.Right, Plot.Axes.Bottom, Plot.Axes.Top })
            axis.Label.FontSize = AXIS_TITLE_FONT_SIZE;
        _gestures = new GestureLayer(this);
        Children.Add(_avaPlot);
        Children.Add(_gestures);
        Children.Add(_message);
        ContextRequested += PlotView_ContextRequested;
    }

    /// <summary>The ScottPlot plot to add the graph's plottables to.</summary>
    public Plot Plot => _avaPlot.Plot;

    /// <summary>True while the graph is shown, false while a message stands in its place.</summary>
    public bool HasPlot => _avaPlot.IsVisible;

    /// <summary>The message shown in place of the graph, or null when the graph is shown.</summary>
    public string? Message => _message.IsVisible ? _message.Text : null;

    /// <summary>The Y range to show whatever the graph holds, or null to fit the Y axis to it.</summary>
    public (double Bottom, double Top)? FixedYRange { get; set; }

    /// <summary>The bottom of the Y axis wherever the graph is drawn, in place of the one it would have.</summary>
    public double? YAxisMin { get; set; }

    /// <summary>The top of the Y axis wherever the graph is drawn, in place of the one it would have.</summary>
    public double? YAxisMax { get; set; }

    /// <summary>
    /// Whether the Y axis runs from zero to just above the highest point of the curves in the visible
    /// X range, as a spectrum or chromatogram does, rather than fitting all the data.
    /// </summary>
    public bool FitYToVisibleCurves { get; set; }

    /// <summary>The X range "show all" shows, or null for the range of the data.</summary>
    public Func<(double Min, double Max)>? FullXRangeProvider { get; set; }

    /// <summary>Whether the context menu offers Copy Image and Save Image for this graph.</summary>
    public bool ShowImageCommands { get; set; } = true;

    /// <summary>Lets the owner add its own commands to the context menu.</summary>
    public Action<ContextMenu>? ExtendContextMenu { get; set; }

    /// <summary>The visible X range, or null to show everything.</summary>
    public (double Min, double Max)? XRange { get; private set; }

    /// <summary>A gesture changed the visible X range, which an owner may copy to other graphs.</summary>
    public event EventHandler<XRangeChangedEventArgs>? XRangeChanged;

    /// <summary>A click, not a drag, with the left button.</summary>
    public event EventHandler<PlotClickedEventArgs>? Clicked;

    /// <summary>The pointer moved over the graph with no button down, or, with null, left it.</summary>
    public event EventHandler<PlotClickedEventArgs?>? Hovered;

    /// <summary>Any button went down on the graph, for an owner that follows which graph is active.</summary>
    public event EventHandler? Pressed;

    /// <summary>Shows a message in place of the graph.</summary>
    public void ShowMessage(string message)
    {
        _avaPlot.IsVisible = false;
        _message.Text = message;
        _message.IsVisible = true;
    }

    /// <summary>Shows the graph, in place of any message, drawn as it now stands.</summary>
    public void ShowPlot()
    {
        _message.IsVisible = false;
        _avaPlot.IsVisible = true;
        Refresh();
    }

    /// <summary>Draws the graph again, with its axes set to the visible range.</summary>
    public void Refresh()
    {
        var (x0, x1) = VisibleXRange();
        Plot.Axes.SetLimitsX(x0, x1);
        if (FixedYRange is (double fixedBottom, double fixedTop))
            Plot.Axes.SetLimitsY(fixedBottom, fixedTop);
        else if (FitYToVisibleCurves)
            Plot.Axes.SetLimitsY(VisibleYMin(x0, x1), VisibleYMax(x0, x1));
        else if (VisibleBarsYRange(x0, x1) is (double bottom, double top))
            Plot.Axes.SetLimitsY(bottom, top);
        else
            Plot.Axes.AutoScaleY();
        if (YAxisMin != null || YAxisMax != null)
        {
            var limits = Plot.Axes.GetLimits();
            Plot.Axes.SetLimitsY(YAxisMin ?? limits.Bottom, YAxisMax ?? limits.Top);
        }
        _avaPlot.Refresh();
    }

    /// <summary>The X range shown: the zoom, or everything.</summary>
    public (double Min, double Max) VisibleXRange() => XRange ?? FullXRange();

    /// <summary>The X range of everything in the graph, or as <see cref="FullXRangeProvider"/> gives it.</summary>
    public (double Min, double Max) FullXRange()
    {
        if (FullXRangeProvider != null)
            return FullXRangeProvider();
        double min = double.MaxValue, max = double.MinValue;
        foreach (var plottable in Plot.GetPlottables().Where(p => p.IsVisible))
        {
            var limits = plottable.GetAxisLimits();
            if (!limits.IsRealX)
                continue;
            min = Math.Min(min, limits.Left);
            max = Math.Max(max, limits.Right);
        }
        if (min > max)
            return (0, 1);
        if (min == max)
            return (min - 1, max + 1);
        return (min, max);
    }

    /// <summary>Zooms to an X range, by default remembering the one zoomed from for an undo.</summary>
    public void ZoomTo(double min, double max, bool remember = true)
    {
        if (max <= min)
            return;
        if (remember)
            _zoomHistory.Push(VisibleXRange());
        XRange = (min, max);
        Refresh();
    }

    /// <summary>Goes back to the range before the last remembered zoom; false when there is none.</summary>
    public bool UndoZoom()
    {
        if (_zoomHistory.Count == 0)
            return false;
        XRange = _zoomHistory.Pop();
        Refresh();
        return true;
    }

    /// <summary>Shows everything, forgetting the zooms.</summary>
    public void ShowAll()
    {
        _zoomHistory.Clear();
        XRange = null;
        Refresh();
    }

    /// <summary>Forgets the zooms, for the graph drawn next, as when it shows something else.</summary>
    public void ForgetZoom()
    {
        _zoomHistory.Clear();
        XRange = null;
    }

    /// <summary>Forgets a zoom that would show none of the data now in the graph.</summary>
    public void ShowAllIfZoomedOutside()
    {
        if (XRange is not { } range)
            return;
        var (fullMin, fullMax) = FullXRange();
        if (range.Max < fullMin || range.Min > fullMax)
            ShowAll();
    }

    /// <summary>
    /// The X range shown and the Y range the axes now have, as left, right, bottom and top, in
    /// data units.
    /// </summary>
    public (double Left, double Right, double Bottom, double Top) GetZoom()
    {
        var (x0, x1) = VisibleXRange();
        var limits = Plot.Axes.GetLimits();
        return (x0, x1, limits.Bottom, limits.Top);
    }

    /// <summary>
    /// Clicks the graph at a point in data units, as a user's click there would, raising
    /// <see cref="Clicked"/>. False when no graph is shown or the point is outside the axes.
    /// </summary>
    public bool ClickAt(double x, double y)
    {
        if (!HasPlot || DataRect() is not { } dataRect)
            return false;
        var (x0, x1) = VisibleXRange();
        var limits = Plot.Axes.GetLimits();
        if (x < x0 || x > x1 || y < limits.Bottom || y > limits.Top)
            return false;
        Clicked?.Invoke(this, new PlotClickedEventArgs(x, y, (x1 - x0) / dataRect.Width, limits.VerticalSpan / dataRect.Height));
        return true;
    }

    /// <summary>
    /// Drags across the graph from one X to another in data units, as a user's drag would, zooming
    /// to the range between them and raising <see cref="XRangeChanged"/>.
    /// </summary>
    public bool DragZoom(double xFrom, double xTo)
    {
        double min = Math.Min(xFrom, xTo), max = Math.Max(xFrom, xTo);
        if (!HasPlot || max <= min)
            return false;
        Zoom(min, max, true);
        return true;
    }

    /// <summary>
    /// Raised with the X range, in data units, of a drag that starts beneath the X axis. With no listener such a
    /// drag zooms, as a drag across the graph does.
    /// </summary>
    public event Action<double, double>? XAxisDragged;

    /// <summary>
    /// Drags beneath the X axis from one X to another in data units, as a user's drag there would, raising
    /// <see cref="XAxisDragged"/>. False when no graph is shown or nothing listens for the drag.
    /// </summary>
    public bool DragXAxis(double xFrom, double xTo)
    {
        double min = Math.Min(xFrom, xTo), max = Math.Max(xFrom, xTo);
        if (!HasPlot || max <= min || XAxisDragged == null)
            return false;
        XAxisDragged(min, max);
        return true;
    }

    /// <summary>Keeps the size the graph is shown at, for its image while it is hidden.</summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.NewSize.Width >= 1 && e.NewSize.Height >= 1)
            _imageSize = e.NewSize;
    }

    /// <summary>
    /// The graph as a PNG of the size it is shown at, or of the size it was last shown at while it is
    /// hidden behind another tab, or null while a message is shown.
    /// </summary>
    public byte[]? GetImageBytes()
    {
        if (!HasPlot)
            return null;
        int width = (int)Math.Round(_imageSize.Width);
        int height = (int)Math.Round(_imageSize.Height);
        return Plot.GetImage(width, height).GetImageBytes(ImageFormat.Png);
    }

    /// <summary>Copies the graph to the clipboard as a picture.</summary>
    public async Task CopyImageAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        var bytes = GetImageBytes();
        if (clipboard == null || bytes == null)
            return;
        using var bitmap = new Bitmap(new MemoryStream(bytes));
        await clipboard.SetBitmapAsync(bitmap);
    }

    /// <summary>Asks for a file and saves the graph to it as a PNG.</summary>
    public async Task SaveImageAsync()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        var bytes = GetImageBytes();
        if (storage == null || bytes == null)
            return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Image",
            DefaultExtension = "png",
            SuggestedFileName = "graph.png",
            FileTypeChoices = new[] { new FilePickerFileType("PNG image") { Patterns = PNG_PATTERNS } },
        });
        if (file == null)
            return;
        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(bytes);
    }

    private double VisibleYMin(double x0, double x1)
    {
        return Plot.GetPlottables().OfType<CurvePlot>().Where(c => c.IsVisible)
            .Select(c => c.MinY(x0, x1)).DefaultIfEmpty(0).Min() * Y_HEADROOM;
    }

    private double VisibleYMax(double x0, double x1)
    {
        double max = Plot.GetPlottables().OfType<CurvePlot>().Where(c => c.IsVisible)
                         .Select(c => c.MaxY(x0, x1)).DefaultIfEmpty(0).Max();
        return max > 0 ? max * Y_HEADROOM : 1;
    }

    /// <summary>
    /// The Y range of the bars in the visible X range, and of any lines over them, with room above, and below unless they stand
    /// on zero; null when the graph has no bars there.
    /// </summary>
    private (double Bottom, double Top)? VisibleBarsYRange(double x0, double x1)
    {
        var bars = Plot.GetPlottables().OfType<ScottPlot.Plottables.BarPlot>().Where(b => b.IsVisible)
            .SelectMany(b => b.Bars)
            .Where(bar => bar.Position + bar.Size / 2 >= x0 && bar.Position - bar.Size / 2 <= x1)
            .Concat(Plot.GetPlottables().OfType<BarsPlot>().Where(b => b.IsVisible).SelectMany(b => b.BarsBetween(x0, x1)))
            .ToList();
        if (bars.Count == 0)
            return null;
        double low = bars.Min(bar => Math.Min(bar.ValueBase, bar.Value));
        double high = bars.Max(BarsPlot.Top);
        // Lines drawn over the bars, such as running totals, must stay in view too, though not
        // those measured on the right axis, such as dot products
        foreach (var scatter in Plot.GetPlottables().OfType<ScottPlot.Plottables.Scatter>()
                     .Where(s => s.IsVisible && !ReferenceEquals(s.Axes.YAxis, Plot.Axes.Right)))
        {
            foreach (var point in scatter.Data.GetScatterPoints())
            {
                if (point.X >= x0 && point.X <= x1 && double.IsFinite(point.Y))
                    high = Math.Max(high, point.Y);
            }
        }
        double room = high > low ? (high - low) * (Y_HEADROOM - 1) : Math.Max(Math.Abs(high), 1) * (Y_HEADROOM - 1);
        // Bars that all stand up from one base, as from zero or the floor of a log axis, need no
        // room below them; bars that hang down or float, as retention time ranges do, need it
        double firstBase = bars[0].ValueBase;
        bool standOnOneBase = bars.All(bar => bar.ValueBase == firstBase && bar.Value >= bar.ValueBase);
        return (low == 0 || standOnOneBase ? low : low - room, high + room);
    }

    #region Gestures

    /// <summary>
    /// The plot area in this control's coordinates, from the last render, which ScottPlot measures in
    /// its own pixels.
    /// </summary>
    private Rect? DataRect()
    {
        var render = Plot.LastRender;
        if (render.FigureRect.Width <= 0 || _avaPlot.Bounds.Width <= 0)
            return null;
        double scale = render.FigureRect.Width / _avaPlot.Bounds.Width;
        var data = render.DataRect;
        return new Rect(data.TopLeft.X / scale, data.TopLeft.Y / scale, data.Width / scale, data.Height / scale);
    }

    private double ToDataX(Rect dataRect, double x)
    {
        var (x0, x1) = VisibleXRange();
        return x0 + (Math.Clamp(x, dataRect.Left, dataRect.Right) - dataRect.Left) / dataRect.Width * (x1 - x0);
    }

    private double ToDataY(Rect dataRect, double y)
    {
        var limits = Plot.Axes.GetLimits();
        return limits.Bottom + (dataRect.Bottom - Math.Clamp(y, dataRect.Top, dataRect.Bottom)) / dataRect.Height * (limits.Top - limits.Bottom);
    }

    private void Zoom(double min, double max, bool remember)
    {
        ZoomTo(min, max, remember);
        XRangeChanged?.Invoke(this, new XRangeChangedEventArgs(XRangeChange.Zoom, min, max, remember));
    }

    private void Undo()
    {
        UndoZoom();
        XRangeChanged?.Invoke(this, new XRangeChangedEventArgs(XRangeChange.Undo, 0, 0, false));
    }

    private void Unzoom()
    {
        ShowAll();
        XRangeChanged?.Invoke(this, new XRangeChangedEventArgs(XRangeChange.ShowAll, 0, 0, false));
    }

    private void OnPressed(PointerPressedEventArgs e)
    {
        Pressed?.Invoke(this, EventArgs.Empty);
        if (!HasPlot)
            return;
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsMiddleButtonPressed)
        {
            Undo();
            e.Handled = true;
            return;
        }
        if (!properties.IsLeftButtonPressed)
            return;
        if (e.ClickCount == 2)
        {
            Unzoom();
            e.Handled = true;
            return;
        }
        _pressed = true;
        _dragging = false;
        _dragStart = _dragCurrent = e.GetPosition(this);
        _panning = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        _axisDrag = !_panning && XAxisDragged != null && DataRect() is { } pressedRect && _dragStart.Y > pressedRect.Bottom;
        _panStartRange = VisibleXRange();
        e.Pointer.Capture(_gestures);
        e.Handled = true;
    }

    private void OnMoved(PointerEventArgs e)
    {
        if (!_pressed)
        {
            RaiseHovered(e.GetPosition(this));
            return;
        }
        _dragCurrent = e.GetPosition(this);
        if (!_dragging && Math.Abs(_dragCurrent.X - _dragStart.X) < DRAG_THRESHOLD)
            return;
        _dragging = true;
        if (_panning && DataRect() is { } dataRect)
        {
            var (min, max) = _panStartRange;
            double shift = (_dragStart.X - _dragCurrent.X) / dataRect.Width * (max - min);
            Zoom(min + shift, max + shift, false);
        }
        _gestures.InvalidateVisual();
    }

    private void RaiseHovered(Point? position)
    {
        if (Hovered == null)
            return;
        if (position is not { } point || !HasPlot || DataRect() is not { } dataRect || !dataRect.Contains(point))
        {
            Hovered.Invoke(this, null);
            return;
        }
        var (x0, x1) = VisibleXRange();
        Hovered.Invoke(this, new PlotClickedEventArgs(ToDataX(dataRect, point.X), ToDataY(dataRect, point.Y),
            (x1 - x0) / dataRect.Width, Plot.Axes.GetLimits().VerticalSpan / dataRect.Height));
    }

    private void OnReleased(PointerReleasedEventArgs e)
    {
        if (!_pressed)
            return;
        _pressed = false;
        e.Pointer.Capture(null);
        bool dragged = _dragging;
        _dragging = false;
        _gestures.InvalidateVisual();
        if (DataRect() is not { } dataRect)
            return;

        if (dragged)
        {
            if (_panning)
            {
                // Remember where the pan started, so an undo goes back there
                var end = VisibleXRange();
                Zoom(_panStartRange.Min, _panStartRange.Max, false);
                Zoom(end.Min, end.Max, true);
            }
            else
            {
                double a = ToDataX(dataRect, Math.Min(_dragStart.X, _dragCurrent.X));
                double b = ToDataX(dataRect, Math.Max(_dragStart.X, _dragCurrent.X));
                if (b <= a)
                    return;
                if (_axisDrag)
                    XAxisDragged?.Invoke(a, b);
                else
                    Zoom(a, b, true);
            }
            return;
        }

        if (e.InitialPressMouseButton == MouseButton.Left && dataRect.Contains(_dragStart))
        {
            var (x0, x1) = VisibleXRange();
            Clicked?.Invoke(this, new PlotClickedEventArgs(ToDataX(dataRect, _dragStart.X), ToDataY(dataRect, _dragStart.Y),
                                                           (x1 - x0) / dataRect.Width,
                                                           Plot.Axes.GetLimits().VerticalSpan / dataRect.Height));
        }
    }

    private void OnWheel(PointerWheelEventArgs e)
    {
        var position = e.GetPosition(this);
        if (!HasPlot || DataRect() is not { } dataRect || !dataRect.Contains(position))
            return;
        var (x0, x1) = VisibleXRange();
        double anchor = ToDataX(dataRect, position.X);
        double factor = e.Delta.Y > 0 ? 1 / WHEEL_ZOOM_FACTOR : WHEEL_ZOOM_FACTOR;
        var (fullMin, fullMax) = FullXRange();
        double min = anchor - (anchor - x0) * factor;
        double max = anchor + (x1 - anchor) * factor;
        if (max - min >= fullMax - fullMin)
            Unzoom();
        else
            Zoom(min, max, true);
        e.Handled = true;
    }

    // The band a zoom drag covers, across the plot area's height
    private void RenderDragBand(DrawingContext context)
    {
        if (!_dragging || _panning || DataRect() is not { } dataRect)
            return;
        double x0 = Math.Clamp(Math.Min(_dragStart.X, _dragCurrent.X), dataRect.Left, dataRect.Right);
        double x1 = Math.Clamp(Math.Max(_dragStart.X, _dragCurrent.X), dataRect.Left, dataRect.Right);
        context.DrawRectangle(new SolidColorBrush(Avalonia.Media.Color.FromArgb(48, 0, 120, 215)), new Pen(Brushes.SteelBlue),
                              new Rect(x0, dataRect.Top, x1 - x0, dataRect.Height));
    }

    private void PlotView_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var menu = BuildContextMenu();
        if (menu.Items.Count == 0)
            return;
        menu.Open(this);
        e.Handled = true;
    }

    /// <summary>The context menu a right-click opens: Copy Image, Save Image and the owner's commands.</summary>
    public ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        if (ShowImageCommands && HasPlot)
        {
            var copy = new MenuItem { Header = "Copy Image" };
            copy.Click += async (_, _) => await CopyImageAsync();
            var save = new MenuItem { Header = "Save Image..." };
            save.Click += async (_, _) => await SaveImageAsync();
            menu.Items.Add(copy);
            menu.Items.Add(save);
            if (XRange != null)
            {
                var zoomOut = new MenuItem { Header = "Zoom Out" };
                zoomOut.Click += (_, _) => Unzoom();
                menu.Items.Add(zoomOut);
            }
        }
        ExtendContextMenu?.Invoke(menu);
        return menu;
    }

    /// <summary>
    /// Lies over the plot to take the pointer, which ScottPlot's control would otherwise handle, and
    /// to draw the band a zoom drag covers.
    /// </summary>
    private sealed class GestureLayer : Control
    {
        private readonly PlotView _owner;

        public GestureLayer(PlotView owner)
        {
            _owner = owner;
        }

        public override void Render(DrawingContext context)
        {
            // A transparent fill makes the whole layer take the pointer
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            _owner.RenderDragBand(context);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            _owner.OnPressed(e);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            _owner.OnMoved(e);
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            // A context menu opening over the graph takes the pointer from it too
            if (_owner.ContextMenu?.IsOpen != true)
                _owner.RaiseHovered(null);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            _owner.OnReleased(e);
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            _owner.OnWheel(e);
        }
    }

    #endregion
}

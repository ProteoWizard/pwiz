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
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Pwiz.SeeMS.Controls;

/// <summary>
/// Bins points into pixels and colors each by the log of its most intense point, blue for the
/// weakest to red for the strongest. Drag a rectangle to zoom, middle click to undo a zoom and
/// double-click to show everything.
/// </summary>
internal sealed class HeatmapControl : Control, IDisposable
{
    private static readonly Typeface s_typeface = new(FontFamily.Default);
    private static readonly Typeface s_boldTypeface = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);

    private readonly Stack<(double X0, double X1, double Y0, double Y1)> _zoomHistory = new();
    private HeatmapData? _data;
    private (double X0, double X1, double Y0, double Y1) _full;
    private (double X0, double X1, double Y0, double Y1)? _zoom;
    private WriteableBitmap? _bitmap;
    private (int Width, int Height, (double, double, double, double) Range)? _bitmapKey;
    private Point? _dragStart;
    private Point _dragCurrent;

    public HeatmapControl()
    {
        ClipToBounds = true;
    }

    /// <summary>Shown in place of the map while there is nothing to draw.</summary>
    public string? Status
    {
        get => _status;
        set
        {
            _status = value;
            InvalidateVisual();
        }
    }

    private string? _status = "Loading...";

    public HeatmapData? Data
    {
        get => _data;
        set
        {
            _data = value;
            _zoom = null;
            _zoomHistory.Clear();
            _bitmapKey = null;
            _full = FullRange(value);
            InvalidateVisual();
        }
    }

    private static (double, double, double, double) FullRange(HeatmapData? data)
    {
        if (data == null || data.X.Count == 0)
            return (0, 1, 0, 1);
        double x0 = data.X.Min(), x1 = data.X.Max(), y0 = data.Y.Min(), y1 = data.Y.Max();
        if (x1 <= x0)
            (x0, x1) = (x0 - 0.5, x1 + 0.5);
        if (y1 <= y0)
            (y0, y1) = (y0 - 0.5, y1 + 0.5);
        return (x0, x1, y0, y1);
    }

    private (double X0, double X1, double Y0, double Y1) Range => _zoom ?? _full;

    private Rect PlotArea => new(72, 26, Math.Max(10, Bounds.Width - 72 - 16), Math.Max(10, Bounds.Height - 26 - 42));

    public void Dispose()
    {
        _bitmap?.Dispose();
        _bitmap = null;
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Brushes.White, null, new Rect(Bounds.Size));
        var plot = PlotArea;
        var axisPen = new Pen(Brushes.Black);
        var (x0, x1, y0, y1) = Range;

        if (_data != null)
        {
            var title = Text(_data.Title, 13, true);
            context.DrawText(title, new Point(Math.Max(4, (Bounds.Width - title.Width) / 2), 4));
            var xTitle = Text(_data.XAxisTitle, 12, true);
            context.DrawText(xTitle, new Point(plot.Left + (plot.Width - xTitle.Width) / 2, plot.Bottom + 21));
            var yTitle = Text(_data.YAxisTitle, 12, true);
            using (context.PushTransform(Matrix.CreateTranslation(-yTitle.Width / 2, -yTitle.Height / 2) *
                                         Matrix.CreateRotation(-Math.PI / 2) *
                                         Matrix.CreateTranslation(4 + yTitle.Height / 2, plot.Top + plot.Height / 2)))
            {
                context.DrawText(yTitle, new Point(0, 0));
            }

            var bitmap = GetBitmap((int)plot.Width, (int)plot.Height);
            if (bitmap != null)
                context.DrawImage(bitmap, new Rect(plot.X, plot.Y, (int)plot.Width, (int)plot.Height));
        }

        foreach (double tick in NiceTicks(x0, x1, Math.Max(2, (int)(plot.Width / 90))))
        {
            double px = plot.Left + (tick - x0) / (x1 - x0) * plot.Width;
            context.DrawLine(axisPen, new Point(px, plot.Bottom), new Point(px, plot.Bottom + 4));
            var label = Text(Format(tick, x1 - x0), 11);
            context.DrawText(label, new Point(px - label.Width / 2, plot.Bottom + 5));
        }
        foreach (double tick in NiceTicks(y0, y1, Math.Max(2, (int)(plot.Height / 50))))
        {
            double py = plot.Bottom - (tick - y0) / (y1 - y0) * plot.Height;
            context.DrawLine(axisPen, new Point(plot.Left - 4, py), new Point(plot.Left, py));
            var label = Text(Format(tick, y1 - y0), 11);
            context.DrawText(label, new Point(plot.Left - 6 - label.Width, py - label.Height / 2));
        }
        context.DrawRectangle(null, axisPen, plot);

        if (_dragStart is { } start)
        {
            var rect = new Rect(start, _dragCurrent).Intersect(plot);
            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), new Pen(Brushes.Black), rect);
        }

        string? message = _status ?? (_data is { X.Count: 0 } ? "No data points" : null);
        if (message != null)
        {
            var text = Text(message, 14);
            context.DrawText(text, new Point(plot.Left + (plot.Width - text.Width) / 2, plot.Top + (plot.Height - text.Height) / 2));
        }
    }

    private static FormattedText Text(string text, double size, bool bold = false) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold ? s_boldTypeface : s_typeface, size, Brushes.Black);

    private static string Format(double value, double range)
    {
        int decimals = range <= 0 ? 0 : Math.Clamp((int)Math.Ceiling(-Math.Log10(range / 10)), 0, 6);
        return value.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture);
    }

    private WriteableBitmap? GetBitmap(int width, int height)
    {
        if (_data == null || width <= 0 || height <= 0)
            return null;
        var range = Range;
        var key = (width, height, ((double, double, double, double))range);
        if (_bitmap != null && _bitmapKey == key)
            return _bitmap;

        var (x0, x1, y0, y1) = range;
        var bins = new double[width * height];
        for (int i = 0; i < _data.X.Count; ++i)
        {
            double x = _data.X[i], y = _data.Y[i];
            if (x < x0 || x > x1 || y < y0 || y > y1)
                continue;
            int px = Math.Min(width - 1, (int)((x - x0) / (x1 - x0) * width));
            int py = Math.Min(height - 1, (int)((y1 - y) / (y1 - y0) * height));
            ref double bin = ref bins[py * width + px];
            bin = Math.Max(bin, _data.Z[i]);
        }

        double logMin = double.MaxValue, logMax = double.MinValue;
        foreach (double z in bins)
        {
            if (z <= 0)
                continue;
            double log = Math.Log10(z);
            logMin = Math.Min(logMin, log);
            logMax = Math.Max(logMax, log);
        }
        double logRange = logMax > logMin ? logMax - logMin : 1;

        var pixels = new int[width * height];
        for (int i = 0; i < bins.Length; ++i)
        {
            pixels[i] = bins[i] <= 0
                ? unchecked((int)0xFFFFFFFF)
                : Palette((Math.Log10(bins[i]) - logMin) / logRange);
        }

        _bitmap?.Dispose();
        _bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var buffer = _bitmap.Lock())
        {
            for (int row = 0; row < height; ++row)
                Marshal.Copy(pixels, row * width, buffer.Address + row * buffer.RowBytes, width);
        }
        _bitmapKey = key;
        return _bitmap;
    }

    /// <summary>Blue, cyan, green, yellow, red as <paramref name="t"/> goes from 0 to 1, as BGRA.</summary>
    private static int Palette(double t)
    {
        t = Math.Clamp(t, 0, 1) * 4;
        double r, g, b;
        if (t < 1) (r, g, b) = (0, t, 1);
        else if (t < 2) (r, g, b) = (0, 1, 2 - t);
        else if (t < 3) (r, g, b) = (t - 2, 1, 0);
        else (r, g, b) = (1, 4 - t, 0);
        return unchecked((int)0xFF000000) | (int)(r * 255) << 16 | (int)(g * 255) << 8 | (int)(b * 255);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsMiddleButtonPressed)
        {
            if (_zoomHistory.Count > 0)
            {
                var previous = _zoomHistory.Pop();
                _zoom = previous == _full ? null : previous;
                InvalidateVisual();
            }
            return;
        }
        if (!properties.IsLeftButtonPressed)
            return;
        if (e.ClickCount == 2)
        {
            _zoom = null;
            _zoomHistory.Clear();
            InvalidateVisual();
            return;
        }
        var position = e.GetPosition(this);
        if (!PlotArea.Contains(position))
            return;
        _dragStart = _dragCurrent = position;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragStart == null)
            return;
        _dragCurrent = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragStart is not { } start)
            return;
        _dragStart = null;
        e.Pointer.Capture(null);
        var rect = new Rect(start, _dragCurrent).Intersect(PlotArea);
        if (rect.Width >= 4 && rect.Height >= 4)
        {
            var plot = PlotArea;
            var (x0, x1, y0, y1) = Range;
            double DataX(double px) => x0 + (px - plot.Left) / plot.Width * (x1 - x0);
            double DataY(double py) => y0 + (plot.Bottom - py) / plot.Height * (y1 - y0);
            _zoomHistory.Push(Range);
            _zoom = (DataX(rect.Left), DataX(rect.Right), DataY(rect.Bottom), DataY(rect.Top));
        }
        InvalidateVisual();
    }

    /// <summary>Ticks at 1, 2 or 5 times a power of ten, about <paramref name="target"/> of them.</summary>
    private static IEnumerable<double> NiceTicks(double min, double max, int target)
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
}

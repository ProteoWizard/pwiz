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

using ScottPlot;
using SkiaSharp;
using AvaloniaColor = Avalonia.Media.Color;

namespace Pwiz.Graph;

/// <summary>
/// A spectrum or chromatogram: sorted points drawn as a connected line, or as a stick up from zero
/// at each point for centroid data. It draws at most a few segments per pixel column, since the
/// minimum and maximum within a column look the same as every point in it, so a million-point
/// profile stays fast.
/// </summary>
public sealed class CurvePlot : IPlottable
{
    // Room each side of sticks, as a fraction of their range, so the outermost are not on the axis
    private const double STICK_PADDING = 0.02;

    /// <summary>A curve through these points.</summary>
    public CurvePlot(PlotPoints points)
    {
        Points = points;
    }

    /// <summary>The points the curve goes through.</summary>
    public PlotPoints Points { get; }

    /// <summary>A stick per point rather than a line through them.</summary>
    public bool IsSticks { get; set; }

    /// <summary>The color of the line or sticks.</summary>
    public AvaloniaColor Color { get; set; } = Avalonia.Media.Colors.Gray;
    /// <summary>The width of the line or sticks in pixels.</summary>
    public float LineWidth { get; set; } = 1;

    /// <summary>Whether the line is dotted rather than solid.</summary>
    public bool IsDotted { get; set; }

    /// <summary>The color the area between the line and zero is filled with, or null for no fill.</summary>
    public AvaloniaColor? FillColor { get; set; }

    /// <summary>The curve's entry in the legend, or null for none.</summary>
    public string? LegendText { get; set; }

    /// <inheritdoc/>
    public bool IsVisible { get; set; } = true;
    /// <inheritdoc/>
    public IAxes Axes { get; set; } = new Axes();

    /// <inheritdoc/>
    public IEnumerable<LegendItem> LegendItems
    {
        get
        {
            if (LegendText == null)
                return Array.Empty<LegendItem>();
            return new[] { new LegendItem { LabelText = LegendText, LineColor = ToScottPlot(Color), LineWidth = 2 } };
        }
    }

    /// <inheritdoc/>
    public AxisLimits GetAxisLimits()
    {
        if (Points.Count == 0)
            return AxisLimits.NoLimits;
        double min = Points.X[0];
        double max = Points.X[^1];
        if (IsSticks)
        {
            double pad = (max - min) * STICK_PADDING;
            min -= pad;
            max += pad;
        }
        return new AxisLimits(min, max, MinY(double.MinValue, double.MaxValue), MaxY(double.MinValue, double.MaxValue));
    }

    /// <summary>The highest point between two X values, or 0 when there is none.</summary>
    public double MaxY(double x0, double x1)
    {
        double max = 0;
        for (int i = Points.LowerBound(x0); i < Points.Count && Points.X[i] <= x1; ++i)
            max = Math.Max(max, Points.Y[i]);
        return max;
    }

    /// <summary>The lowest point between two X values, or 0 when none is below it.</summary>
    public double MinY(double x0, double x1)
    {
        double min = 0;
        for (int i = Points.LowerBound(x0); i < Points.Count && Points.X[i] <= x1; ++i)
            min = Math.Min(min, Points.Y[i]);
        return min;
    }

    /// <inheritdoc/>
    public void Render(RenderPack rp)
    {
        if (Points.Count == 0)
            return;
        double x0 = Axes.XAxis.Min;
        double x1 = Axes.XAxis.Max;
        // One point beyond each edge so lines run off the plot instead of stopping short
        int start = Math.Max(0, Points.LowerBound(x0) - 1);
        int end = Math.Min(Points.Count, Points.LowerBound(x1) + 1);
        if (end <= start)
            return;

        using var path = IsSticks ? StickPath(start, end) : LinePath(start, end);
        if (FillColor is { } fillColor && !IsSticks)
        {
            float baseline = Axes.GetPixelY(0);
            using var area = new SKPath(path);
            area.LineTo(path.LastPoint.X, baseline);
            area.LineTo(path.GetPoint(0).X, baseline);
            area.Close();
            using var fill = new SKPaint { Color = ToSkia(fillColor), IsAntialias = true };
            rp.Canvas.DrawPath(area, fill);
        }
        using var paint = new SKPaint
        {
            Color = ToSkia(Color),
            IsStroke = true,
            StrokeWidth = LineWidth,
            IsAntialias = true,
        };
        using var dots = IsDotted ? SKPathEffect.CreateDash(new[] { LineWidth, LineWidth * 2 }, 0) : null;
        paint.PathEffect = dots;
        rp.Canvas.DrawPath(path, paint);
    }

    private SKPath StickPath(int start, int end)
    {
        var path = new SKPath();
        float baseline = Axes.GetPixelY(0);
        int column = int.MinValue;
        double columnMin = 0, columnMax = 0;
        for (int i = start; i < end; ++i)
        {
            int px = (int)Math.Floor(Axes.GetPixelX(Points.X[i]));
            if (px != column)
            {
                AddStick(path, column, baseline, columnMin, columnMax);
                column = px;
                columnMin = columnMax = 0;
            }
            columnMin = Math.Min(columnMin, Points.Y[i]);
            columnMax = Math.Max(columnMax, Points.Y[i]);
        }
        AddStick(path, column, baseline, columnMin, columnMax);
        return path;
    }

    private void AddStick(SKPath path, int column, float baseline, double min, double max)
    {
        if (column == int.MinValue)
            return;
        path.MoveTo(column + 0.5f, min < 0 ? Axes.GetPixelY(min) : baseline);
        path.LineTo(column + 0.5f, Axes.GetPixelY(max));
    }

    private SKPath LinePath(int start, int end)
    {
        var path = new SKPath();
        bool begun = false;
        int column = int.MinValue;
        double columnMin = 0, columnMax = 0, lastY = 0;
        void Add(float x, double y)
        {
            float py = Axes.GetPixelY(y);
            if (begun)
            {
                path.LineTo(x, py);
            }
            else
            {
                path.MoveTo(x, py);
                begun = true;
            }
        }
        for (int i = start; i < end; ++i)
        {
            float px = Axes.GetPixelX(Points.X[i]);
            int c = (int)Math.Floor(px);
            double y = Points.Y[i];
            if (c == column)
            {
                columnMin = Math.Min(columnMin, y);
                columnMax = Math.Max(columnMax, y);
                lastY = y;
                continue;
            }
            if (column != int.MinValue && columnMax > columnMin)
            {
                Add(column + 0.5f, columnMax);
                Add(column + 0.5f, columnMin);
                Add(column + 0.5f, lastY);
            }
            Add(px, y);
            column = c;
            columnMin = columnMax = lastY = y;
        }
        return path;
    }

    internal static SKColor ToSkia(AvaloniaColor color) => new(color.R, color.G, color.B, color.A);

    internal static ScottPlot.Color ToScottPlot(AvaloniaColor color) => new(color.R, color.G, color.B, color.A);
}

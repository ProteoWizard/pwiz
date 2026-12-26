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

namespace Pwiz.Graph;

/// <summary>
/// Labels the most intense points of a curve that have room for a label, the way the peaks of a
/// spectrum or chromatogram are labeled with their m/z or time and intensity.
/// </summary>
public sealed class PointLabelPlot : IPlottable, IRenderLast
{
    // The most points considered, and the most labeled, however many fit
    private const int MAX_CANDIDATES = 500;
    private const int MAX_LABELS = 60;
    // How far above the plot area a label of a point near its top may reach
    private const float OVERHANG = 20;

    private readonly PlotPoints _points;
    private readonly bool _isSticks;
    private readonly Func<double, double, string?> _labelPoint;

    /// <param name="curve">The curve whose points are labeled.</param>
    /// <param name="labelPoint">The label of the point at an X and Y.</param>
    public PointLabelPlot(CurvePlot curve, Func<double, double, string?> labelPoint)
        : this(curve.Points, curve.IsSticks, labelPoint)
    {
        Axes = curve.Axes;
    }

    /// <param name="points">The points labeled, in order of X.</param>
    /// <param name="isSticks">True when the points are sticks, each its own peak, not a profile.</param>
    /// <param name="labelPoint">The label of the point at an X and Y, or null for none.</param>
    public PointLabelPlot(PlotPoints points, bool isSticks, Func<double, double, string?> labelPoint)
    {
        _points = points;
        _isSticks = isSticks;
        _labelPoint = labelPoint;
    }

    /// <summary>The labels of all the points which have one, whether or not there is room to draw them.</summary>
    public IEnumerable<string> Labels
    {
        get
        {
            for (int i = 0; i < _points.X.Length; i++)
            {
                if (_labelPoint(_points.X[i], _points.Y[i]) is { Length: > 0 } label)
                    yield return label;
            }
        }
    }

    /// <summary>The color of the label of the point at an X and Y; black when not set.</summary>
    public Func<double, double, SKColor>? ColorPoint { get; set; }

    /// <summary>The color behind each label, so the lines it crosses do not run through it; none when not set.</summary>
    public SKColor? Background { get; set; }

    /// <summary>The labels' font size in pixels.</summary>
    public float FontSize { get; set; } = 10;

    /// <inheritdoc/>
    public bool IsVisible { get; set; } = true;
    /// <inheritdoc/>
    public IAxes Axes { get; set; } = new Axes();
    /// <inheritdoc/>
    public IEnumerable<LegendItem> LegendItems => Array.Empty<LegendItem>();
    /// <inheritdoc/>
    public AxisLimits GetAxisLimits() => AxisLimits.NoLimits;

    /// <summary>Draws nothing: the labels go on after the axes, in <see cref="RenderLast"/>.</summary>
    public void Render(RenderPack rp)
    {
    }

    /// <summary>
    /// Draws the labels after ScottPlot has drawn the axes and no longer clips, since a label of a point
    /// near the top of the plot area may reach above it.
    /// </summary>
    public void RenderLast(RenderPack rp)
    {
        var points = _points;
        int start = points.LowerBound(Axes.XAxis.Min);
        int end = points.LowerBound(Axes.XAxis.Max);
        if (end <= start)
            return;

        var dataRect = rp.DataRect;
        var placed = new List<SKRect>();
        foreach (int i in LocalMaxima(points, start, end).OrderByDescending(i => Math.Abs(points.Y[i])).Take(MAX_CANDIDATES))
        {
            if (placed.Count >= MAX_LABELS)
                break;
            string? label = _labelPoint(points.X[i], points.Y[i]);
            if (string.IsNullOrEmpty(label))
                continue;
            using var text = new PlotText(label, FontSize);
            float px = Axes.GetPixelX(points.X[i]);
            float py = Axes.GetPixelY(points.Y[i]);
            // A label of a point near either side moves in to fit, still above its point
            float left = Math.Clamp(px - text.Width / 2, dataRect.Left, Math.Max(dataRect.Left, dataRect.Right - text.Width));
            // A stick below zero has its label under it
            float top = points.Y[i] < 0 ? py + 2 : py - text.Height - 2;
            var rect = SKRect.Create(left, top, text.Width, text.Height);
            if (rect.Right > dataRect.Right || rect.Top < dataRect.Top - OVERHANG || rect.Bottom > dataRect.Bottom ||
                placed.Any(r => r.IntersectsWith(rect)))
            {
                continue;
            }
            placed.Add(rect);
            if (Background is { } background)
            {
                using var fill = new SKPaint { Color = background };
                rp.Canvas.DrawRect(rect, fill);
            }
            text.Draw(rp.Canvas, rect.Left, rect.Top, ColorPoint?.Invoke(points.X[i], points.Y[i]) ?? SKColors.Black);
        }
    }

    // The flank of a profile peak would crowd out the next peak, so only its top is labeled
    private IEnumerable<int> LocalMaxima(PlotPoints points, int start, int end)
    {
        for (int i = start; i < end; ++i)
        {
            double y = points.Y[i];
            if (_isSticks ? y == 0 : y <= 0)
                continue;
            if (!_isSticks && (i > 0 && points.Y[i - 1] > y || i + 1 < points.Count && points.Y[i + 1] > y))
                continue;
            yield return i;
        }
    }
}

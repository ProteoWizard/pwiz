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
/// Vertical bars, each filling whole pixel columns and at least one wide, so that thousands of
/// bars, each narrower than a pixel, still show, as Skyline's graphs of every peptide in a
/// document show them. ScottPlot's own bars draw such a bar as a faint smear or not at all.
/// </summary>
public sealed class BarsPlot : IPlottable
{
    /// <param name="bars">The bars, each with its position, base, value, width and fill color.</param>
    public BarsPlot(IEnumerable<Bar> bars)
    {
        Bars = bars.ToList();
    }

    /// <summary>The bars drawn.</summary>
    public IReadOnlyList<Bar> Bars { get; }

    /// <inheritdoc/>
    public bool IsVisible { get; set; } = true;
    /// <inheritdoc/>
    public IAxes Axes { get; set; } = new Axes();
    /// <inheritdoc/>
    public IEnumerable<LegendItem> LegendItems => Array.Empty<LegendItem>();

    /// <inheritdoc/>
    public AxisLimits GetAxisLimits()
    {
        if (Bars.Count == 0)
            return AxisLimits.NoLimits;
        return new AxisLimits(Bars.Min(bar => bar.Position - bar.Size / 2), Bars.Max(bar => bar.Position + bar.Size / 2),
                              Bars.Min(bar => Math.Min(bar.ValueBase, bar.Value)),
                              Bars.Max(bar => Math.Max(bar.ValueBase, bar.Value)));
    }

    /// <summary>The bars that reach into an X range.</summary>
    public IEnumerable<Bar> BarsBetween(double x0, double x1) =>
        Bars.Where(bar => bar.Position + bar.Size / 2 >= x0 && bar.Position - bar.Size / 2 <= x1);

    /// <inheritdoc/>
    public void Render(RenderPack rp)
    {
        var dataRect = rp.DataRect;
        using var paint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };
        foreach (var bar in BarsBetween(Axes.XAxis.Min, Axes.XAxis.Max))
        {
            float left = (float)Math.Round(Axes.GetPixelX(bar.Position - bar.Size / 2));
            float right = (float)Math.Round(Axes.GetPixelX(bar.Position + bar.Size / 2));
            if (right <= left)
                right = left + 1;
            float top = Axes.GetPixelY(Math.Max(bar.ValueBase, bar.Value));
            float bottom = Axes.GetPixelY(Math.Min(bar.ValueBase, bar.Value));
            if (bottom - top < 1)
                bottom = top + 1;
            var rect = new SKRect(Math.Max(left, dataRect.Left), Math.Max(top, dataRect.Top),
                                  Math.Min(right, dataRect.Right), Math.Min(bottom, dataRect.Bottom));
            if (rect.Width <= 0 || rect.Height <= 0)
                continue;
            paint.Color = new SKColor(bar.FillColor.R, bar.FillColor.G, bar.FillColor.B, bar.FillColor.A);
            rp.Canvas.DrawRect(rect, paint);
        }
    }
}

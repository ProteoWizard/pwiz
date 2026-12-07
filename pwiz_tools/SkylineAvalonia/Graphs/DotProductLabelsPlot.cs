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

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// A label over each replicate's bars, as Skyline writes the dot products there: the largest
/// font up to <see cref="MAX_FONT_SIZE"/> whose widest label spans no more than 1.2 replicates,
/// or none when even the smallest is wider, so that neighboring labels do not run together.
/// </summary>
internal sealed class DotProductLabelsPlot : IPlottable
{
    private const float MAX_FONT_SIZE = 12;
    private const float MIN_FONT_SIZE = 5;
    private const double MAX_WIDTH_IN_REPLICATES = 1.2;

    /// <param name="labels">The text, the position and the top of the bars of each labeled replicate.</param>
    public DotProductLabelsPlot(IEnumerable<(string Text, double Position, double Top)> labels)
    {
        Labels = labels.ToList();
    }

    public IReadOnlyList<(string Text, double Position, double Top)> Labels { get; }

    public bool IsVisible { get; set; } = true;
    public IAxes Axes { get; set; } = new Axes();
    public IEnumerable<LegendItem> LegendItems => Array.Empty<LegendItem>();

    // The labels take room above the bars only when they are drawn, which depends on the pixels
    public AxisLimits GetAxisLimits() => AxisLimits.NoLimits;

    public void Render(RenderPack rp)
    {
        if (Labels.Count == 0)
            return;
        var style = new LabelStyle { Alignment = Alignment.LowerCenter, ForeColor = Colors.Black };
        using var paint = Paint.NewDisposablePaint();
        double replicateWidth = Math.Abs(Axes.GetPixelX(1) - Axes.GetPixelX(0));
        for (float fontSize = MAX_FONT_SIZE; fontSize >= MIN_FONT_SIZE; fontSize--)
        {
            style.FontSize = fontSize;
            if (Labels.Max(label => style.Measure(label.Text, paint).Width) > MAX_WIDTH_IN_REPLICATES * replicateWidth)
                continue;
            rp.Canvas.Save();
            var dataRect = rp.DataRect;
            rp.Canvas.ClipRect(new SkiaSharp.SKRect(dataRect.Left, dataRect.Top, dataRect.Right, dataRect.Bottom));
            foreach (var label in Labels)
            {
                var pixel = new Pixel(Axes.GetPixelX(label.Position), Axes.GetPixelY(label.Top) - 2);
                style.Render(rp.Canvas, pixel, paint, label.Text, true);
            }
            rp.Canvas.Restore();
            return;
        }
    }
}

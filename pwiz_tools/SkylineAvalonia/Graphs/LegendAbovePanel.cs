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
/// A legend in rows above the plot, centered over the whole graph, as Skyline's graphs show theirs. ScottPlot's own
/// LegendPanel measures its height for the width of the last rendering's figure and then fits the legend into the
/// narrower plot area, so a legend that wraps there into more rows is cut off: this one measures and draws the
/// legend at one width, the figure's. A figure too small for both the legend and its plot shows the plot alone.
/// </summary>
internal sealed class LegendAbovePanel : IPanel
{
    // Space left at each side of the figure
    private const float SIDE_MARGIN = 8;
    // The least height that shows a plot and its axes
    private const float MIN_PLOT_HEIGHT = 180;
    // Tall enough for any legend: the layout only needs to wrap at the width
    private const int UNLIMITED_HEIGHT = 10000;

    private readonly Legend _legend;
    private readonly Func<PixelSize> _figureSize;

    /// <param name="legend">The plot's legend.</param>
    /// <param name="figureSize">The size of the figure being rendered, in pixels.</param>
    public LegendAbovePanel(Legend legend, Func<PixelSize> figureSize)
    {
        _legend = legend;
        _figureSize = figureSize;
    }

    public bool IsVisible { get; set; } = true;
    public Edge Edge { get; set; } = Edge.Top;
    public float MinimumSize { get; set; }
    public float MaximumSize { get; set; } = float.MaxValue;
    public bool ShowDebugInformation { get; set; }

    /// <summary>Space above and below the legend, in pixels.</summary>
    public float VerticalPadding { get; set; } = 4;

    private float LegendWidth => Math.Max(_figureSize().Width - 2 * SIDE_MARGIN, 1);

    private PixelRect? LegendRect(Paint paint)
    {
        if (!IsVisible || !_legend.GetItems().Any())
            return null;
        var rect = _legend.GetLayout(new PixelSize(LegendWidth, UNLIMITED_HEIGHT), paint).LegendRect;
        float figureHeight = _figureSize().Height;
        // Before the first rendering starts, there is no figure to be too small
        return figureHeight > 0 && figureHeight - rect.Height < MIN_PLOT_HEIGHT ? null : rect;
    }

    public float Measure(Paint paint)
    {
        return LegendRect(paint) is { } rect ? rect.Height + 2 * VerticalPadding : 0;
    }

    public PixelRect GetPanelRect(PixelRect dataRect, float size, float offset, Paint paint)
    {
        return new PixelRect(dataRect.Left, dataRect.Right, dataRect.Top - offset - size, dataRect.Top - offset);
    }

    public void Render(RenderPack rp, float size, float offset)
    {
        if (LegendRect(rp.Paint) is not { } rect)
            return;
        float left = rp.FigureRect.Left + (rp.FigureRect.Width - rect.Width) / 2;
        float top = rp.DataRect.Top - offset - size + VerticalPadding;
        _legend.Render(rp.Canvas, rp.Paint, new PixelRect(left, left + rect.Width, top + rect.Height, top), Alignment.UpperCenter);
    }
}

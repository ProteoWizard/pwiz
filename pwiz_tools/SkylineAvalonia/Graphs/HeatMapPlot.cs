/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

using pwiz.Common.Graph;
using ScottPlot;
using SkiaSharp;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// The points of a heat map as dots, larger and hotter in color the more intense they are, as HeatMapGraphPane draws
/// them. How many points are drawn follows the size of the plot, so a scan of millions of points stays fast.
/// </summary>
internal sealed class HeatMapPlot : IPlottable
{
    private const int MIN_DOT_SIZE = 4;
    private const int MAX_DOT_SIZE = 13;

    private readonly HeatMapData _data;
    private readonly double _yMin;
    private readonly double _yMax;

    /// <param name="data">The points.</param>
    /// <param name="yMin">The lowest Y of a point drawn.</param>
    /// <param name="yMax">The highest Y of a point drawn.</param>
    public HeatMapPlot(HeatMapData data, double yMin, double yMax)
    {
        _data = data;
        _yMin = yMin;
        _yMax = yMax;
    }

    public HeatMapData Data => _data;
    public bool IsVisible { get; set; } = true;
    public IAxes Axes { get; set; } = new Axes();
    public IEnumerable<LegendItem> LegendItems => Array.Empty<LegendItem>();
    public AxisLimits GetAxisLimits() => AxisLimits.NoLimits;

    /// <summary>The colors of the points between two X and two Y values, on a plot area of the size in pixels.</summary>
    public IList<HeatMapSeries> GetSeries(double xMin, double xMax, double yMin, double yMax, double width, double height)
    {
        return _data.GetSeries(xMin, xMax, Math.Max(yMin, _yMin), Math.Min(yMax, _yMax),
            MIN_DOT_SIZE * (xMax - xMin) / width, MIN_DOT_SIZE * (yMax - yMin) / height,
            MIN_DOT_SIZE, MAX_DOT_SIZE, true, 0);
    }

    public void Render(RenderPack rp)
    {
        if (rp.DataRect.Width < 1 || rp.DataRect.Height < 1)
            return;
        foreach (var series in GetSeries(Axes.XAxis.Min, Axes.XAxis.Max, Axes.YAxis.Min, Axes.YAxis.Max, rp.DataRect.Width, rp.DataRect.Height))
        {
            using var paint = new SKPaint { Color = new SKColor(unchecked((uint)series.Argb)), IsAntialias = true };
            foreach (var point in series.Points)
                rp.Canvas.DrawCircle(Axes.GetPixelX(point.Point.X), Axes.GetPixelY(point.Point.Y), series.DotRadius / 2f, paint);
        }
    }
}

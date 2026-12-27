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

using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// Names beside points of a graph. Arranged, each name is put in the free place nearest its point, clear of the other
/// names and points, with a line to the point when it is not beside it; a name with no free place nearby stays beside
/// its point.
/// </summary>
internal sealed class PointLabelsPlot : IPlottable
{
    private const float FONT_SIZE = 12;
    private const float POINT_RADIUS = 5;
    private const int MAX_RING = 9;
    private const int DIRECTIONS = 16;

    private readonly bool _arrange;
    private readonly List<(string Text, double X, double Y, Color Color)> _labels = new();

    public PointLabelsPlot(bool arrange)
    {
        _arrange = arrange;
    }

    public bool IsVisible { get; set; } = true;
    public IAxes Axes { get; set; } = new Axes();
    public IEnumerable<LegendItem> LegendItems => Array.Empty<LegendItem>();

    /// <summary>The labels, each with where it was last drawn, in pixels.</summary>
    public IReadOnlyList<(string Text, PixelRect Bounds)> Drawn { get; private set; } = Array.Empty<(string, PixelRect)>();

    public void Add(string text, double x, double y, Color color) => _labels.Add((text, x, y, color));

    public AxisLimits GetAxisLimits() => AxisLimits.NoLimits;

    public void Render(RenderPack rp)
    {
        var style = new LabelStyle { Alignment = Alignment.UpperLeft, FontSize = FONT_SIZE };
        using var paint = Paint.NewDisposablePaint();
        var dataRect = rp.DataRect;
        var shown = _labels.Select(label => (Label: label, Point: new Pixel(Axes.GetPixelX(label.X), Axes.GetPixelY(label.Y))))
            .Where(label => dataRect.Contains(label.Point)).ToList();
        var taken = shown.Select(label => Around(label.Point.X, label.Point.Y, 2 * POINT_RADIUS, 2 * POINT_RADIUS)).ToList();
        var drawn = new List<(string, PixelRect)>();
        rp.Canvas.Save();
        rp.Canvas.ClipRect(new SkiaSharp.SKRect(dataRect.Left, dataRect.Top, dataRect.Right, dataRect.Bottom));
        foreach (var (label, point) in shown)
        {
            var size = style.Measure(label.Text, paint).Size;
            var bounds = Beside(point, size, dataRect);
            if (_arrange && taken.Any(rect => Overlaps(rect, bounds)))
            {
                foreach (var place in NearbyPlaces(point, size))
                {
                    if (!IsWithin(place, dataRect) || taken.Any(rect => Overlaps(rect, place)))
                        continue;
                    bounds = place;
                    var end = new Pixel(Math.Clamp(point.X, bounds.Left, bounds.Right), Math.Clamp(point.Y, bounds.Top, bounds.Bottom));
                    Drawing.DrawLine(rp.Canvas, paint, point, end, new LineStyle(1, label.Color.WithAlpha(.5)));
                    break;
                }
            }
            taken.Add(bounds);
            drawn.Add((label.Text, bounds));
            style.ForeColor = label.Color;
            style.Render(rp.Canvas, new Pixel(bounds.Left, bounds.Top), paint, label.Text, true);
        }
        rp.Canvas.Restore();
        Drawn = drawn;
    }

    // Above and to the right of the point, or to its left where there is no room
    private static PixelRect Beside(Pixel point, PixelSize size, PixelRect dataRect)
    {
        float left = point.X + POINT_RADIUS + 1;
        if (left + size.Width > dataRect.Right)
            left = point.X - POINT_RADIUS - 1 - size.Width;
        float top = Math.Max(dataRect.Top, point.Y - size.Height);
        return new PixelRect(left, left + size.Width, top + size.Height, top);
    }

    private static IEnumerable<PixelRect> NearbyPlaces(Pixel point, PixelSize size)
    {
        for (int ring = 1; ring <= MAX_RING; ring++)
        {
            float distance = ring * size.Height;
            for (int direction = 0; direction < DIRECTIONS; direction++)
            {
                double angle = 2 * Math.PI * direction / DIRECTIONS;
                yield return Around(point.X + (float)Math.Cos(angle) * (distance + size.Width / 2),
                    point.Y - (float)Math.Sin(angle) * distance, size.Width, size.Height);
            }
        }
    }

    private static PixelRect Around(float x, float y, float width, float height) =>
        new(x - width / 2, x + width / 2, y + height / 2, y - height / 2);

    private static bool Overlaps(PixelRect a, PixelRect b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    private static bool IsWithin(PixelRect rect, PixelRect outer) =>
        rect.Left >= outer.Left && rect.Right <= outer.Right && rect.Top >= outer.Top && rect.Bottom <= outer.Bottom;
}

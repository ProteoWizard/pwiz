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
/// Lines and text laid over a graph, in data units or in fractions of the plot area. Add one before
/// the curves for the annotations behind the data and one after them for those in front.
/// </summary>
public sealed class AnnotationPlot : IPlottable, IRenderLast
{
    // On and off lengths, in pixels, of a dashed and a dotted line
    private static readonly float[] DASH_INTERVALS = { 6f, 3f };
    private static readonly float[] DOT_INTERVALS = { 1.5f, 2.5f };

    /// <summary>Draws these annotations.</summary>
    public AnnotationPlot(IEnumerable<GraphAnnotation> annotations)
    {
        Annotations = annotations.ToList();
    }

    /// <summary>The annotations drawn.</summary>
    public IReadOnlyList<GraphAnnotation> Annotations { get; }

    /// <inheritdoc/>
    public bool IsVisible { get; set; } = true;
    /// <inheritdoc/>
    public IAxes Axes { get; set; } = new Axes();
    /// <inheritdoc/>
    public IEnumerable<LegendItem> LegendItems => Array.Empty<LegendItem>();

    // Annotations follow the data; they never stretch the axes
    /// <inheritdoc/>
    public AxisLimits GetAxisLimits() => AxisLimits.NoLimits;

    /// <summary>Draws the annotations cut off at the plot area's edges, which ScottPlot clips to.</summary>
    public void Render(RenderPack rp)
    {
        _drawnText.Clear();
        _drawnTags.Clear();
        foreach (var annotation in Annotations.Where(a => a.ClipToPlot))
            Draw(rp, annotation);
    }

    /// <summary>
    /// Draws the annotations allowed past the plot area's edges, after ScottPlot has drawn the axes
    /// and no longer clips.
    /// </summary>
    public void RenderLast(RenderPack rp)
    {
        foreach (var annotation in Annotations.Where(a => !a.ClipToPlot))
            Draw(rp, annotation);
    }

    private void Draw(RenderPack rp, GraphAnnotation annotation)
    {
        switch (annotation)
        {
            case GraphBox box:
                DrawBox(rp, box);
                break;
            case GraphLine line:
                DrawLine(rp, line);
                break;
            case GraphText text:
                DrawText(rp, text);
                break;
        }
    }

    private void DrawBox(RenderPack rp, GraphBox box)
    {
        var (ax, ay) = ToPixel(rp.DataRect, box.Frame, box.X1, box.Y1);
        var (bx, by) = ToPixel(rp.DataRect, box.Frame, box.X2, box.Y2);
        using var paint = new SKPaint { Color = CurvePlot.ToSkia(box.Color) };
        rp.Canvas.DrawRect(new SKRect(Math.Min(ax, bx), Math.Min(ay, by), Math.Max(ax, bx), Math.Max(ay, by)), paint);
    }

    private void DrawLine(RenderPack rp, GraphLine line)
    {
        var (ax, ay) = ToPixel(rp.DataRect, line.Frame, line.X1, line.Y1);
        var (bx, by) = ToPixel(rp.DataRect, line.Frame, line.X2, line.Y2);
        using var paint = new SKPaint
        {
            Color = CurvePlot.ToSkia(line.Color),
            IsStroke = true,
            StrokeWidth = (float)line.Width,
            IsAntialias = true,
            PathEffect = line.Dash switch
            {
                LineDash.Dash => SKPathEffect.CreateDash(DASH_INTERVALS, 0),
                LineDash.Dot => SKPathEffect.CreateDash(DOT_INTERVALS, 0),
                _ => null,
            },
        };
        rp.Canvas.DrawLine(ax, ay, bx, by, paint);
    }

    // Where text that is left out when it overlaps was drawn in this rendering
    private readonly List<SKRect> _drawnText = new();
    // Where text that can be clicked was drawn in this rendering
    private readonly List<(SKRect Bounds, object Tag)> _drawnTags = new();

    /// <summary>The tag of the text last drawn at a point in data units, or null when there is none with a tag.</summary>
    public object? FindTag(double x, double y)
    {
        float px = Axes.GetPixelX(x), py = Axes.GetPixelY(y);
        return _drawnTags.LastOrDefault(drawn => drawn.Bounds.Contains(px, py)).Tag;
    }

    private void DrawText(RenderPack rp, GraphText text)
    {
        var (px, py) = ToPixel(rp.DataRect, text.Frame, text.X, text.Y);
        using var formatted = new PlotText(text.Text, (float)text.FontSize, text.Bold);
        float left = text.AnchorX switch
        {
            TextAnchorX.Left => px,
            TextAnchorX.Right => px - formatted.Width,
            _ => px - formatted.Width / 2,
        };
        float top = text.AnchorY switch
        {
            TextAnchorY.Top => py,
            TextAnchorY.Center => py - formatted.Height / 2,
            _ => py - formatted.Height - 2,
        };
        var bounds = SKRect.Create(left, top, formatted.Width, formatted.Height);
        if (text.OmitIfOverlapping)
        {
            if (_drawnText.Any(drawn => drawn.IntersectsWith(bounds)))
                return;
            _drawnText.Add(bounds);
        }
        if (text.Tag != null)
            _drawnTags.Add((bounds, text.Tag));
        if (text.WhiteBackground)
        {
            using var background = new SKPaint { Color = SKColors.White };
            rp.Canvas.DrawRect(left - 1, top, formatted.Width + 2, formatted.Height, background);
        }
        var align = text.AnchorX switch
        {
            TextAnchorX.Left => SKTextAlign.Left,
            TextAnchorX.Right => SKTextAlign.Right,
            _ => SKTextAlign.Center,
        };
        formatted.Draw(rp.Canvas, left, top, CurvePlot.ToSkia(text.Color), align);
    }

    // A fraction's Y is measured down from the top of the plot area
    private (float X, float Y) ToPixel(PixelRect dataRect, CoordinateFrame frame, double x, double y)
    {
        return frame switch
        {
            CoordinateFrame.Data => (Axes.GetPixelX(x), Axes.GetPixelY(y)),
            CoordinateFrame.XDataYFraction => (Axes.GetPixelX(x), (float)(dataRect.Top + y * dataRect.Height)),
            _ => ((float)(dataRect.Left + x * dataRect.Width), (float)(dataRect.Top + y * dataRect.Height)),
        };
    }
}

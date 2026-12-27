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

using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Lib;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// Draws rulers of a peptide's sequence near the top of its spectrum, as AminoAcidLadderObj: a line with a tick at each
/// fragment ion in the color of its type, a drop line from the tick to the matched peak or the axis, and the residues
/// between the ticks.
/// </summary>
internal sealed class IonSeriesRulerPlot : IPlottable
{
    private const float TICK_HALF_HEIGHT = 4;
    private const float LABEL_LEFT_MARGIN = 4;
    private static readonly Color LABEL_COLOR = Colors.DimGray;

    public IList<IonSeriesRuler> Rulers { get; set; } = Array.Empty<IonSeriesRuler>();
    public float FontSize { get; set; } = 10;

    public bool IsVisible { get; set; } = true;
    public IAxes Axes { get; set; } = new Axes();
    public IEnumerable<LegendItem> LegendItems => Array.Empty<LegendItem>();
    // A ruler spans the whole sequence, which is no reason to show more than the peaks
    public AxisLimits GetAxisLimits() => AxisLimits.NoLimits;

    public void Render(RenderPack rp)
    {
        if (Rulers.Count == 0)
            return;
        using var paint = Paint.NewDisposablePaint();
        var rect = rp.DataRect;
        rp.Canvas.Save();
        rp.Canvas.ClipRect(new SkiaSharp.SKRect(rect.Left, rect.Top, rect.Right, rect.Bottom));
        foreach (var ruler in Rulers)
            RenderRuler(rp, paint, ruler);
        rp.Canvas.Restore();
    }

    private void RenderRuler(RenderPack rp, Paint paint, IonSeriesRuler ruler)
    {
        var rect = rp.DataRect;
        var style = new LabelStyle { Alignment = Alignment.LowerCenter, ForeColor = LABEL_COLOR, FontSize = FontSize };
        float labelHeight = style.Measure("M", paint).Height;
        // Low enough to leave room for the residues above the line of the top ruler
        float y = Math.Max(rect.Top + (IonSeriesRuler.FIRST_SLOT_TOP + ruler.Slot * IonSeriesRuler.SLOT_HEIGHT) * rect.Height,
            rect.Top + labelHeight);

        foreach (var series in ruler.Series)
        {
            for (int i = 0; i < series.Boundaries.Length - 1; i++)
            {
                float x = Axes.GetPixelX(series.Boundaries[i]);
                float bottom = Axes.GetPixelY(0);
                if (series.PeakIntensities.TryGetValue(i + 1, out double intensity))
                    bottom = Math.Min(bottom, Axes.GetPixelY(intensity));
                DrawLine(rp, paint, x, y, x, bottom, Colors.LightGray, 1);
            }
        }

        float start = ruler.Series.Min(series => Axes.GetPixelX(series.Boundaries[0]));
        float end = ruler.Series.Max(series => Axes.GetPixelX(series.Boundaries[^1]));
        DrawLine(rp, paint, start, y, end, y, Colors.DarkGray, 1.5f);
        foreach (var series in ruler.Series)
        {
            foreach (double boundary in series.Boundaries)
            {
                float x = Axes.GetPixelX(boundary);
                DrawLine(rp, paint, x, y - TICK_HALF_HEIGHT, x, y + TICK_HALF_HEIGHT, ToColor(series.Color), 1);
            }
        }

        for (int i = 0; i < ruler.IntervalLabels.Length; i++)
        {
            float x = (Axes.GetPixelX(ruler.ReferenceBoundaries[i]) + Axes.GetPixelX(ruler.ReferenceBoundaries[i + 1])) / 2;
            style.Render(rp.Canvas, new Pixel(x, y), paint, ruler.IntervalLabels[i], true);
        }

        if (end >= rect.Left && start <= rect.Right)
            RenderName(rp, paint, ruler, start, y);
    }

    // The ion types in their colors, the loss and the charge, left of the line but never off the graph
    private void RenderName(RenderPack rp, Paint paint, IonSeriesRuler ruler, float start, float y)
    {
        var style = new LabelStyle { Alignment = Alignment.LowerLeft, FontSize = FontSize };
        var parts = ruler.Series.Select(series => (Text: series.IonType.GetLocalizedString(), Color: ToColor(series.Color))).ToList();
        parts.Add((ruler.LossText, parts[0].Color));
        parts.Add((ruler.Charge > 1 ? new string('+', ruler.Charge) : string.Empty, LABEL_COLOR));
        var measured = parts.Where(part => part.Text.Length > 0)
            .Select(part => (part.Text, part.Color, style.Measure(part.Text, paint).Width)).ToList();
        float x = Math.Max(start - measured.Sum(part => part.Width) - LABEL_LEFT_MARGIN, rp.DataRect.Left + LABEL_LEFT_MARGIN);
        foreach (var (text, color, width) in measured)
        {
            style.ForeColor = color;
            style.Render(rp.Canvas, new Pixel(x, y), paint, text, true);
            x += width;
        }
    }

    private static void DrawLine(RenderPack rp, Paint paint, float x1, float y1, float x2, float y2, Color color, float width) =>
        Drawing.DrawLine(rp.Canvas, paint, new Pixel(x1, y1), new Pixel(x2, y2), color, width);

    private static Color ToColor(System.Drawing.Color color) => new(color.R, color.G, color.B, color.A);
}

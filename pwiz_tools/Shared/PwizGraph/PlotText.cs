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

using SkiaSharp;

namespace Pwiz.Graph;

/// <summary>
/// Text of one or more lines, centered on the widest or lined up on one edge, measured and drawn on a Skia canvas in
/// the plot's pixels.
/// </summary>
internal sealed class PlotText : IDisposable
{
    private readonly SKFont _font;
    private readonly string[] _lines;

    public PlotText(string text, float size, bool bold = false)
    {
        var typeface = bold ? SKTypeface.FromFamilyName(null, SKFontStyle.Bold) : SKTypeface.Default;
        _font = new SKFont(typeface, size);
        _lines = text.Replace("\r\n", "\n").Split('\n');
        Width = _lines.Max(line => _font.MeasureText(line));
        Height = _lines.Length * _font.Spacing;
    }

    public float Width { get; }
    public float Height { get; }

    /// <summary>
    /// Draws the text with its top left corner at a point, its lines centered on the widest, or lined
    /// up on its left or right edge.
    /// </summary>
    public void Draw(SKCanvas canvas, float left, float top, SKColor color, SKTextAlign align = SKTextAlign.Center)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        float baseline = top - _font.Metrics.Ascent;
        foreach (var line in _lines)
        {
            float x = align switch
            {
                SKTextAlign.Left => left,
                SKTextAlign.Right => left + Width,
                _ => left + Width / 2,
            };
            canvas.DrawText(line, x, baseline, align, _font, paint);
            baseline += _font.Spacing;
        }
    }

    public void Dispose()
    {
        _font.Dispose();
    }
}

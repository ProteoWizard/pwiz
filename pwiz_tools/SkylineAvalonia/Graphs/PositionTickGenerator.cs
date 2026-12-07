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
/// Ticks for a bottom axis with a name at each whole number, standing on end: every name when
/// they fit side by side, else every second, third and so on, so they never overlap, the rest
/// keeping a tick without a name. Zooming in brings them back.
/// </summary>
internal sealed class PositionTickGenerator : ITickGenerator
{
    // The room a name standing on end takes across the axis, as a multiple of its font size
    private const double LINE_HEIGHT_FACTOR = 1.3;

    private readonly IReadOnlyList<string> _names;

    public PositionTickGenerator(IReadOnlyList<string> names)
    {
        _names = names;
    }

    public Tick[] Ticks { get; set; } = Array.Empty<Tick>();

    public int MaxTickCount { get; set; } = int.MaxValue;

    public void Regenerate(CoordinateRange range, Edge edge, PixelLength size, Paint paint, LabelStyle labelStyle)
    {
        double pixelsPerPosition = range.Span == 0 ? 0 : size.Length / Math.Abs(range.Span);
        double room = labelStyle.FontSize * LINE_HEIGHT_FACTOR;
        int step = pixelsPerPosition <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(room / pixelsPerPosition));
        // ScottPlot draws the name of a tick outside the range beside the plot, so those are left out
        int first = Math.Max(0, (int)Math.Ceiling(Math.Min(range.Min, range.Max)));
        int last = Math.Min(_names.Count - 1, (int)Math.Floor(Math.Max(range.Min, range.Max)));
        Ticks = Enumerable.Range(first, Math.Max(0, last - first + 1))
            .Select(i => i % step == 0 ? new Tick(i, _names[i], true) : new Tick(i, string.Empty, false))
            .ToArray();
    }
}

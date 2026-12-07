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

using Avalonia.Controls;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;
using ScottPlot.Avalonia;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// A graph that follows the document and selection, drawn with ScottPlot, or a message in its
/// place when there is nothing to draw. Its data and picture can be read for the AI Connector
/// as Skyline's graphs' Copy Data and Copy Image give them. UI thread only.
/// </summary>
internal abstract class GraphView : Panel, ILiveReport
{
    // Room under the axis per character of the longest replicate name, which stands on end
    private const int TICK_LABEL_CHAR_WIDTH = 7;
    private const int TICK_LABEL_PADDING = 12;

    private readonly AvaPlot _plot = new();
    private readonly TextBlock _message = new()
    {
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        IsVisible = false,
    };
    private object? _offerKey;

    protected GraphView()
    {
        Children.Add(_plot);
        Children.Add(_message);
    }

    /// <summary>True while a graph is drawn, false while a message stands in its place.</summary>
    public bool HasGraph => _plot.IsVisible;

    public void Update(LiveReportState state)
    {
        var key = OfferKey(state);
        if (Equals(key, _offerKey))
            return;
        _offerKey = key;
        Offer(state);
    }

    public void ShowMessage(string message)
    {
        _plot.IsVisible = false;
        _message.Text = message;
        _message.IsVisible = true;
    }

    /// <summary>
    /// The graph's data as tab-separated text, a header line and a line per point, or nothing
    /// when no graph is drawn.
    /// </summary>
    public string GetData()
    {
        using var writer = new StringWriter();
        if (HasGraph)
            WriteData(writer);
        return writer.ToString();
    }

    /// <summary>The graph as a PNG of the size it is shown at, or null when no graph is drawn.</summary>
    public byte[]? GetImageBytes()
    {
        if (!HasGraph)
            return null;
        int width = Math.Max(1, (int)Math.Round(Bounds.Width));
        int height = Math.Max(1, (int)Math.Round(Bounds.Height));
        return _plot.Plot.GetImage(width, height).GetImageBytes(ImageFormat.Png);
    }

    /// <summary>What the graph depends on, so it is drawn again only when that changes.</summary>
    protected abstract object OfferKey(LiveReportState state);

    protected abstract void Offer(LiveReportState state);

    protected abstract void WriteData(TextWriter writer);

    /// <summary>Clears the plot for drawing; call <see cref="EndPlot"/> when done.</summary>
    protected Plot BeginPlot()
    {
        _plot.Plot.Clear();
        _plot.Plot.Legend.ManualItems.Clear();
        return _plot.Plot;
    }

    protected void EndPlot()
    {
        _message.IsVisible = false;
        _plot.IsVisible = true;
        _plot.Refresh();
    }

    /// <summary>Labels the bottom axis with one name per whole number, standing on end.</summary>
    protected static void SetReplicateTicks(Plot plot, IReadOnlyList<string> names)
    {
        plot.Axes.Bottom.SetTicks(Enumerable.Range(0, names.Count).Select(i => (double)i).ToArray(), names.ToArray());
        plot.Axes.Bottom.TickLabelStyle.Rotation = -90;
        plot.Axes.Bottom.TickLabelStyle.Alignment = Alignment.MiddleRight;
        int longest = names.Count == 0 ? 0 : names.Max(name => name.Length);
        plot.Axes.Bottom.MinimumSize = longest * TICK_LABEL_CHAR_WIDTH + TICK_LABEL_PADDING;
    }
}

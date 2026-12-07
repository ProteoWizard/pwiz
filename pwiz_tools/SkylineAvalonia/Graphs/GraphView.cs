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

using Pwiz.Graph;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// A graph that follows the document and selection, or a message in its place when there is
/// nothing to draw. It zooms as SeeMS's graphs do, the plot view being theirs. Its data and picture
/// can be read for the AI Connector as Skyline's graphs' Copy Data and Copy Image give them.
/// UI thread only.
/// </summary>
internal abstract class GraphView : PlotView, ILiveReport
{
    // Room under the axis per character of the longest replicate name, which stands on end
    private const int TICK_LABEL_CHAR_WIDTH = 7;
    private const int TICK_LABEL_PADDING = 12;

    private object? _offerKey;
    private string? _title;

    /// <summary>
    /// Raised when the graph names what it now shows, such as its replicate, for the window holding
    /// it to show as its title.
    /// </summary>
    public event Action<string>? TitleChanged;

    /// <summary>Raised when a click on a replicate graph chooses a replicate, by its index.</summary>
    public event Action<int>? ReplicateChosen;

    protected GraphView()
    {
        Clicked += (_, e) =>
        {
            int replicate = (int)Math.Round(e.X);
            if (replicate >= 0 && replicate < ReplicateCount)
                ReplicateChosen?.Invoke(replicate);
        };
    }

    /// <summary>
    /// How many replicates a replicate graph shows, one per whole number along its X axis, which
    /// makes a click choose the nearest; zero for a graph that is not one.
    /// </summary>
    protected int ReplicateCount { get; set; }

    public void Update(LiveReportState state)
    {
        var key = OfferKey(state);
        if (Equals(key, _offerKey))
            return;
        _offerKey = key;
        Offer(state);
    }

    /// <summary>
    /// The graph's data as tab-separated text, a header line and a line per point, or nothing
    /// when no graph is drawn.
    /// </summary>
    public string GetData()
    {
        using var writer = new StringWriter();
        if (HasPlot)
            WriteData(writer);
        return writer.ToString();
    }

    /// <summary>What the graph depends on, so it is drawn again only when that changes.</summary>
    protected abstract object OfferKey(LiveReportState state);

    protected abstract void Offer(LiveReportState state);

    protected abstract void WriteData(TextWriter writer);

    protected void SetTitle(string title)
    {
        if (title == _title)
            return;
        _title = title;
        TitleChanged?.Invoke(title);
    }

    /// <summary>Clears the plot for drawing; call <see cref="PlotView.ShowPlot"/> when done.</summary>
    protected Plot BeginPlot()
    {
        Plot.Clear();
        Plot.Legend.ManualItems.Clear();
        return Plot;
    }

    /// <summary>Shades the replicate chosen in the toolbar, when it is one of those shown.</summary>
    protected static void ShadeReplicate(Plot plot, int replicateIndex, int replicateCount)
    {
        if (replicateIndex < 0 || replicateIndex >= replicateCount)
            return;
        var shade = plot.Add.HorizontalSpan(replicateIndex - 0.5, replicateIndex + 0.5);
        shade.FillStyle.Color = Colors.Gray.WithAlpha(0.25);
        shade.LineStyle.Width = 0;
    }

    /// <summary>Labels the bottom axis with one name per whole number, standing on end.</summary>
    protected void SetReplicateTicks(Plot plot, IReadOnlyList<string> names)
    {
        ReplicateCount = names.Count;
        plot.Axes.Bottom.SetTicks(Enumerable.Range(0, names.Count).Select(i => (double)i).ToArray(), names.ToArray());
        plot.Axes.Bottom.TickLabelStyle.Rotation = -90;
        plot.Axes.Bottom.TickLabelStyle.Alignment = Alignment.MiddleRight;
        int longest = names.Count == 0 ? 0 : names.Max(name => name.Length);
        plot.Axes.Bottom.MinimumSize = longest * TICK_LABEL_CHAR_WIDTH + TICK_LABEL_PADDING;
    }
}

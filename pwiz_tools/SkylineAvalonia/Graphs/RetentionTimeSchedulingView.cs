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

using System.Globalization;
using pwiz.Common.Collections;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Retention Times > Scheduling: how many transitions a scheduled method would measure at
/// once over the gradient, for the document's window and the others Skyline compares it with.
/// </summary>
internal sealed class RetentionTimeSchedulingView : GraphView
{
    private RetentionTimeScheduling? _scheduling;

    // The windows to compare, in minutes, as Skyline keeps them: comma separated, invariant culture
    private static ImmutableList<double> OtherWindows()
    {
        var windows = new List<double>();
        foreach (var value in (Settings.Default.RTScheduleWindows ?? string.Empty).Split(','))
        {
            if (double.TryParse(value.Trim(), NumberStyles.Float | NumberStyles.AllowThousands,
                                NumberFormatInfo.InvariantInfo, out double window))
            {
                windows.Add(window);
            }
        }
        return ImmutableList.ValueOf(windows);
    }

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, Settings.Default.RTScheduleWindows, Settings.Default.PrimaryTransitionCountGraph);

    protected override void Offer(LiveReportState state)
    {
        _scheduling = null;
        var scheduling = new RetentionTimeScheduling(state.Document)
        {
            OtherWindows = OtherWindows(),
            PrimaryTransitionCount = Settings.Default.PrimaryTransitionCountGraph,
        };
        scheduling.Calculate();
        if (scheduling.Curves.Count == 0)
        {
            ShowMessage("Nothing can be scheduled: the document has no measured retention times or retention time predictor.");
            return;
        }
        _scheduling = scheduling;

        var plot = BeginPlot();
        var palette = new ScottPlot.Palettes.Category10();
        for (int i = 0; i < scheduling.Curves.Count; i++)
        {
            var curve = scheduling.Curves[i];
            var line = plot.Add.ScatterLine(curve.Times.ToArray(), curve.Counts.ToArray(),
                                            i == 0 ? Colors.Blue : palette.GetColor(i));
            line.LineWidth = 1.5f;
            line.LegendText = string.Format(CultureInfo.CurrentCulture, "{0} Minute Window", curve.Window);
        }
        plot.ShowLegend(Alignment.UpperRight);
        plot.XLabel("Scheduled Time");
        plot.YLabel(scheduling.CountsPrecursors ? "Concurrent Precursors" : "Concurrent Transitions");
        plot.Axes.Margins(bottom: 0);
        ShowPlot();
    }

    /// <summary>A line per time, a column of counts per window.</summary>
    protected override void WriteData(TextWriter writer)
    {
        if (_scheduling == null)
            return;
        var curves = _scheduling.Curves;
        writer.WriteLine(string.Join("\t", new[] { "Scheduled Time" }.Concat(curves.Select(curve =>
            string.Format(CultureInfo.CurrentCulture, "{0} Minute Window", curve.Window)))));
        // Each window's curve spans its own times; a time a curve does not reach is left empty
        var times = curves.SelectMany(curve => curve.Times).Distinct().OrderBy(time => time);
        var lookups = curves.Select(curve => curve.Times.Zip(curve.Counts).ToDictionary(pair => pair.First, pair => pair.Second)).ToList();
        foreach (double time in times)
        {
            var counts = lookups.Select(lookup => lookup.TryGetValue(time, out double count)
                ? count.ToString(CultureInfo.CurrentCulture) : string.Empty);
            writer.WriteLine(string.Join("\t", new[] { time.ToString("0.00", CultureInfo.CurrentCulture) }.Concat(counts)));
        }
    }
}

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
using Avalonia.Controls;
using Pwiz.Graph;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// A replicate comparison graph of bars: a series per transition or precursor, a bar of each per
/// replicate, stacked or side by side, the chosen replicate shaded.
/// </summary>
internal abstract class ReplicateBarView : GraphView
{
    // The width of a replicate's bars, of the space between replicates
    private const double BAR_GROUP_WIDTH = 0.8;

    private IReadOnlyList<string> _replicateNames = Array.Empty<string>();
    private IReadOnlyList<ReplicateSeries> _series = Array.Empty<ReplicateSeries>();

    /// <summary>
    /// Draws the bars. Values that may be negative, such as errors, need room below zero;
    /// all others start the value axis at zero. On a log scale the bars stand side by side,
    /// since stacked logs mean nothing.
    /// </summary>
    protected void DrawBars(IReadOnlyList<string> replicateNames, IReadOnlyList<ReplicateSeries> series,
                            bool isStacked, string yAxisTitle, int selectedReplicate, bool logScale = false,
                            ReplicateGrouping? grouping = null)
    {
        if (grouping != null)
        {
            replicateNames = grouping.Names;
            selectedReplicate = grouping.GroupOf(selectedReplicate);
            if (Settings.Default.ShowPeptideCV)
            {
                // Variations do not add up, so they stand side by side
                bool asDecimal = Settings.Default.PeakDecimalCv;
                series = series.Select(s => grouping.GroupCv(s, asDecimal)).ToList();
                yAxisTitle = string.Format(asDecimal ? "{0} CV" : "{0} CV (%)", yAxisTitle);
                isStacked = false;
            }
            else
            {
                series = series.Select(grouping.Group).ToList();
            }
        }
        _replicateNames = replicateNames;
        _series = series;
        var plot = BeginPlot();
        int replicateCount = replicateNames.Count;
        ShadePosition(plot, selectedReplicate, replicateCount);
        if (logScale)
            isStacked = false;
        double logBase = logScale ? LogBase(series.SelectMany(s => s.Values)) : 0;

        double barWidth = isStacked || series.Count == 0 ? BAR_GROUP_WIDTH : BAR_GROUP_WIDTH / series.Count;
        var bars = new List<Bar>();
        bool anyNegative = false;
        for (int iReplicate = 0; iReplicate < replicateCount; iReplicate++)
        {
            double stackBase = 0;
            for (int iSeries = 0; iSeries < series.Count; iSeries++)
            {
                double? value = series[iSeries].Values[iReplicate];
                if (!value.HasValue || logScale && value.Value <= 0)
                    continue;
                anyNegative |= value.Value < 0;
                double position = isStacked
                    ? iReplicate
                    : iReplicate - BAR_GROUP_WIDTH / 2 + (iSeries + 0.5) * barWidth;
                double valueBase = isStacked ? stackBase : logBase;
                bars.Add(new Bar
                {
                    Position = position,
                    ValueBase = valueBase,
                    Value = logScale ? Math.Log10(value.Value) : valueBase + value.Value,
                    Size = barWidth,
                    FillColor = Color.FromColor(series[iSeries].Color),
                    // The spread of a group's replicates, left off a log scale
                    Error = logScale ? 0 : series[iSeries].Errors?[iReplicate] ?? 0,
                    ErrorSize = 0.5,
                    LineWidth = 0,
                });
                if (isStacked)
                    stackBase += value.Value;
            }
        }
        plot.Add.Plottable(new BarsPlot(bars));

        foreach (var oneSeries in series)
            plot.Legend.ManualItems.Add(new LegendItem { LabelText = oneSeries.Label, FillColor = Color.FromColor(oneSeries.Color) });
        plot.ShowLegend(Alignment.UpperRight);

        SetReplicateTicks(plot, replicateNames, grouping);
        plot.YLabel(yAxisTitle);
        if (logScale)
            SetLogValueAxis(plot, yAxisTitle);
        else if (anyNegative)
            plot.Add.HorizontalLine(0, 1, Colors.Black);
        else
            plot.Axes.Margins(bottom: 0);
        FullXRangeProvider = () => (-0.5, replicateCount - 0.5);
        ShowPlot();
    }

    /// <summary>
    /// Group By, and CV Values once the replicates are grouped: the variation within each group in
    /// place of its mean, as Skyline offers it.
    /// </summary>
    protected void AddGroupingOptions(IList<MenuItem> options, SrmDocument document)
    {
        options.Add(GroupByMenu(document));
        if (CurrentGrouping(document) != null)
            options.Add(OptionItem("CV Values", Settings.Default.ShowPeptideCV, value => Settings.Default.ShowPeptideCV = value));
    }

    /// <summary>The settings that change how grouped replicates are drawn, for a view's offer key.</summary>
    protected static object GroupingKey() =>
        (Settings.Default.GroupByReplicateAnnotation, Settings.Default.ShowPeptideCV, Settings.Default.PeakDecimalCv);

    /// <summary>A line per replicate, a column per series, as the bars show them.</summary>
    protected override void WriteData(TextWriter writer)
    {
        if (_series.Count == 0)
            return;
        var withErrors = _series.Where(s => s.Errors != null).ToList();
        writer.WriteLine(string.Join("\t", new[] { "Replicate" }.Concat(_series.Select(s => s.Label))
                                         .Concat(withErrors.Select(s => s.Label + " Std Dev"))));
        for (int iReplicate = 0; iReplicate < _replicateNames.Count; iReplicate++)
        {
            int i = iReplicate;
            var values = _series.Select(s => s.Values[i]?.ToString(CultureInfo.CurrentCulture) ?? string.Empty);
            var errors = withErrors.Select(s => s.Errors![i]?.ToString(CultureInfo.CurrentCulture) ?? string.Empty);
            writer.WriteLine(string.Join("\t", new[] { _replicateNames[iReplicate] }.Concat(values).Concat(errors)));
        }
    }
}

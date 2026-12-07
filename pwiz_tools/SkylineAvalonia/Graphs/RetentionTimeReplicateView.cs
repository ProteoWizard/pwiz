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
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;
using AvaloniaColors = Avalonia.Media.Colors;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Retention Times > Replicate Comparison: for each replicate, a bar per transition (or per
/// precursor of a peptide) from where its peak starts to where it ends, a black line across it at
/// the apex and a thin one up and down it for the width at half maximum, the chosen replicate shaded.
/// </summary>
internal sealed class RetentionTimeReplicateView : GraphView
{
    // The width of a replicate's bars, of the space between replicates
    private const double BAR_GROUP_WIDTH = 0.8;

    private SrmDocument? _document;
    private IReadOnlyList<string> _replicateNames = Array.Empty<string>();
    private IReadOnlyList<RetentionTimeSeries> _series = Array.Empty<RetentionTimeSeries>();

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, state.Selection.FirstOrDefault()?.ToString(), state.ReplicateIndex,
         Settings.Default.GroupByReplicateAnnotation);

    protected override void Offer(LiveReportState state)
    {
        _document = state.Document;
        _series = Array.Empty<RetentionTimeSeries>();
        var retentionTimes = new ReplicateRetentionTimes(state.Document);
        retentionTimes.Calculate(state.Selection.FirstOrDefault());
        switch (retentionTimes.Status)
        {
            case ReplicateRetentionTimes.GraphStatus.NoResults:
                ShowMessage("The document has no results.");
                return;
            case ReplicateRetentionTimes.GraphStatus.NoSelection:
                ShowMessage("Select a peptide in the Targets tree to see its retention times.");
                return;
        }
        Draw(retentionTimes, state.ReplicateIndex, CurrentGrouping(state.Document));
    }

    private void Draw(ReplicateRetentionTimes retentionTimes, int selectedReplicate, ReplicateGrouping? grouping)
    {
        _replicateNames = grouping?.Names ?? (IReadOnlyList<string>) retentionTimes.ReplicateNames;
        _series = grouping == null ? retentionTimes.Series : retentionTimes.Series.Select(grouping.Group).ToList();
        if (grouping != null)
            selectedReplicate = grouping.GroupOf(selectedReplicate);
        var plot = BeginPlot();
        int replicateCount = _replicateNames.Count;
        ShadePosition(plot, selectedReplicate, replicateCount);

        var series = _series;
        double barWidth = series.Count == 0 ? BAR_GROUP_WIDTH : BAR_GROUP_WIDTH / series.Count;
        var bars = new List<Bar>();
        var marks = new List<GraphAnnotation>();
        for (int iReplicate = 0; iReplicate < replicateCount; iReplicate++)
        {
            for (int iSeries = 0; iSeries < series.Count; iSeries++)
            {
                var range = series[iSeries].Ranges[iReplicate];
                if (range == null)
                    continue;
                double position = iReplicate - BAR_GROUP_WIDTH / 2 + (iSeries + 0.5) * barWidth;
                bars.Add(new Bar
                {
                    Position = position,
                    ValueBase = range.Start,
                    Value = range.End,
                    Size = barWidth,
                    FillColor = Color.FromColor(series[iSeries].Color),
                    LineWidth = 0,
                });
                marks.Add(new GraphLine(position - barWidth / 2, range.RetentionTime, position + barWidth / 2, range.RetentionTime,
                                        CoordinateFrame.Data, AvaloniaColors.Black));
                if (range.Fwhm > 0)
                {
                    marks.Add(new GraphLine(position, range.RetentionTime - range.Fwhm / 2, position, range.RetentionTime + range.Fwhm / 2,
                                            CoordinateFrame.Data, AvaloniaColors.Black));
                }
            }
        }
        plot.Add.Plottable(new BarsPlot(bars));
        plot.Add.Plottable(new AnnotationPlot(marks));

        foreach (var oneSeries in series)
            plot.Legend.ManualItems.Add(new LegendItem { LabelText = oneSeries.Label, FillColor = Color.FromColor(oneSeries.Color) });
        plot.ShowLegend(Alignment.UpperRight);

        SetReplicateTicks(plot, _replicateNames, grouping);
        plot.YLabel("Retention Time");
        FullXRangeProvider = () => (-0.5, replicateCount - 0.5);
        ShowPlot();
    }

    protected override void WriteData(TextWriter writer)
    {
        if (_series.Count == 0)
            return;
        writer.WriteLine("Replicate\tSeries\tRetention Time\tStart\tEnd\tFWHM");
        for (int iReplicate = 0; iReplicate < _replicateNames.Count; iReplicate++)
        {
            foreach (var oneSeries in _series)
            {
                var range = oneSeries.Ranges[iReplicate];
                if (range == null)
                    continue;
                writer.WriteLine(string.Join("\t", _replicateNames[iReplicate], oneSeries.Label,
                    Format(range.RetentionTime), Format(range.Start), Format(range.End), Format(range.Fwhm)));
            }
        }
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        if (_document != null)
            options.Add(GroupByMenu(_document));
    }

    private static string Format(double value) => value.ToString(CultureInfo.CurrentCulture);
}

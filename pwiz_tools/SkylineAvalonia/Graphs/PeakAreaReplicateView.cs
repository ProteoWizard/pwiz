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
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Peak Areas > Replicate Comparison: the peak areas of the selected node in each
/// replicate, as bars, the chosen replicate shaded. The transitions of a precursor stack, the
/// precursors of a peptide stand side by side.
/// </summary>
internal sealed class PeakAreaReplicateView : GraphView
{
    // The width of a replicate's bars, of the space between replicates
    private const double BAR_GROUP_WIDTH = 0.8;

    private ReplicatePeakAreas? _peakAreas;

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, state.Selection.FirstOrDefault()?.ToString(), state.ReplicateIndex,
         Settings.Default.AreaNormalizeOption.PersistedName, Settings.Default.ShowQuantitativeOnly);

    protected override void Offer(LiveReportState state)
    {
        _peakAreas = new ReplicatePeakAreas(state.Document)
        {
            NormalizeOption = Settings.Default.AreaNormalizeOption,
            QuantitativeOnly = Settings.Default.ShowQuantitativeOnly,
        };
        _peakAreas.Calculate(state.Selection.FirstOrDefault());
        switch (_peakAreas.Status)
        {
            case ReplicatePeakAreas.GraphStatus.NoResults:
                ShowMessage("The document has no results.");
                return;
            case ReplicatePeakAreas.GraphStatus.NoSelection:
                ShowMessage("Select a peptide in the Targets tree to see its peak areas.");
                return;
        }
        DrawBars(_peakAreas, state.ReplicateIndex);
    }

    private void DrawBars(ReplicatePeakAreas peakAreas, int selectedReplicate)
    {
        var plot = BeginPlot();
        int replicateCount = peakAreas.ReplicateNames.Count;
        if (selectedReplicate >= 0 && selectedReplicate < replicateCount)
        {
            var shade = plot.Add.HorizontalSpan(selectedReplicate - 0.5, selectedReplicate + 0.5);
            shade.FillStyle.Color = Colors.Gray.WithAlpha(0.25);
            shade.LineStyle.Width = 0;
        }

        var series = peakAreas.Series;
        double barWidth = peakAreas.IsStacked || series.Count == 0 ? BAR_GROUP_WIDTH : BAR_GROUP_WIDTH / series.Count;
        var bars = new List<Bar>();
        for (int iReplicate = 0; iReplicate < replicateCount; iReplicate++)
        {
            double stackBase = 0;
            for (int iSeries = 0; iSeries < series.Count; iSeries++)
            {
                double? value = series[iSeries].Values[iReplicate];
                if (!value.HasValue)
                    continue;
                double position = peakAreas.IsStacked
                    ? iReplicate
                    : iReplicate - BAR_GROUP_WIDTH / 2 + (iSeries + 0.5) * barWidth;
                double valueBase = peakAreas.IsStacked ? stackBase : 0;
                bars.Add(new Bar
                {
                    Position = position,
                    ValueBase = valueBase,
                    Value = valueBase + value.Value,
                    Size = barWidth,
                    FillColor = Color.FromColor(series[iSeries].Color),
                    LineWidth = 0,
                });
                if (peakAreas.IsStacked)
                    stackBase += value.Value;
            }
        }
        plot.Add.Bars(bars);

        foreach (var oneSeries in series)
            plot.Legend.ManualItems.Add(new LegendItem { LabelText = oneSeries.Label, FillColor = Color.FromColor(oneSeries.Color) });
        plot.ShowLegend(Alignment.UpperRight);

        SetReplicateTicks(plot, peakAreas.ReplicateNames);
        plot.YLabel(peakAreas.YAxisTitle);
        plot.Axes.Margins(bottom: 0);
        FullXRangeProvider = () => (-0.5, replicateCount - 0.5);
        ShowPlot();
    }

    protected override void WriteData(TextWriter writer)
    {
        if (_peakAreas?.Status != ReplicatePeakAreas.GraphStatus.Ok)
            return;
        writer.WriteLine(string.Join("\t", new[] { "Replicate" }.Concat(_peakAreas.Series.Select(s => s.Label))));
        for (int iReplicate = 0; iReplicate < _peakAreas.ReplicateNames.Count; iReplicate++)
        {
            var values = _peakAreas.Series.Select(s => s.Values[iReplicate]?.ToString(CultureInfo.CurrentCulture) ?? string.Empty);
            writer.WriteLine(string.Join("\t", new[] { _peakAreas.ReplicateNames[iReplicate] }.Concat(values)));
        }
    }
}

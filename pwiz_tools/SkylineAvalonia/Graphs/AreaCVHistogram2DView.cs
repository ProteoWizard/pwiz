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
using pwiz.Skyline.Controls.Graphs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Peak Areas > CV 2D Histogram: how many peptides have each coefficient of variation at
/// each mean peak area, as a heat map, with the median CV and the CV cutoff marked.
/// </summary>
internal sealed class AreaCVHistogram2DView : GraphView
{
    // The width of a mean area bin, as a log, as AreaCVGraphData bins them
    private const double AREA_BIN_WIDTH = 0.05;
    private const string POINTS_TYPE_DECOYS = "decoys";

    private AreaCVGraphData? _data;
    private double _factor;

    private static double DisplayFactor => Settings.Default.AreaCVShowDecimals ? 1.0 : 100.0;

    private static AreaCVGraphData.AreaCVGraphSettings CreateSettings()
    {
        var normalizeOption = Settings.Default.AreaNormalizeOption;
        if (normalizeOption == NormalizeOption.MAXIMUM || normalizeOption == NormalizeOption.TOTAL)
            normalizeOption = NormalizeOption.NONE;
        double toDecimal = 1 / DisplayFactor;
        return new AreaCVGraphData.AreaCVGraphSettings(GraphTypeSummary.histogram2d, normalizeOption,
            null, null,
            string.Equals(Settings.Default.AreaCVPointsType, POINTS_TYPE_DECOYS, StringComparison.OrdinalIgnoreCase),
            Settings.Default.AreaCVQValueCutoff, Settings.Default.AreaCVCVCutoff * toDecimal, 2,
            Settings.Default.AreaCVHistogramBinWidth * toDecimal,
            Helpers.ParseEnum(Settings.Default.AreaCVMsLevel, AreaCVMsLevel.products),
            Helpers.ParseEnum(Settings.Default.AreaCVTransitions, AreaCVTransitions.all), 0);
    }

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, CreateSettings(), Settings.Default.AreaCVShowMedianCV, Settings.Default.AreaCVShowCVCutoff,
         Settings.Default.AreaCVLogScale);

    protected override void Offer(LiveReportState state)
    {
        _data = null;
        if (!state.Document.Settings.HasResults)
        {
            ShowMessage("The document has no results.");
            return;
        }
        var data = new AreaCVGraphData(new NormalizedValueCalculator(state.Document), CreateSettings());
        if (!data.IsValid || data.Data.Count == 0)
        {
            ShowMessage("Not enough data");
            return;
        }
        _data = data;
        _factor = DisplayFactor;
        double binWidth = Settings.Default.AreaCVHistogramBinWidth;
        string unit = Settings.Default.AreaCVShowDecimals ? string.Empty : "%";

        var plot = BeginPlot();
        DrawHeatSquares(plot, data.Data.Select(d => (d.MeanArea + AREA_BIN_WIDTH / 2, d.CV * _factor + binWidth / 2, d.Frequency)),
                        Settings.Default.AreaCVLogScale, "Frequency");

        double left = data.Data.Min(d => d.MeanArea);
        double right = data.Data.Max(d => d.MeanArea) + AREA_BIN_WIDTH;
        bool anyLine = false;
        if (Settings.Default.AreaCVShowMedianCV)
        {
            var median = plot.Add.HorizontalLine(data.MedianCV * _factor, 1, Colors.Blue);
            median.LegendText = string.Format(CultureInfo.CurrentCulture, "Median: {0}{1}",
                FormatCV(data.MedianCV * _factor), unit);
            anyLine = true;
        }
        if (Settings.Default.AreaCVShowCVCutoff)
        {
            var cutoff = plot.Add.HorizontalLine(Settings.Default.AreaCVCVCutoff, 1, Colors.Red);
            cutoff.LegendText = string.Format(CultureInfo.CurrentCulture, "Below {0}{1}: {2}{1}",
                Settings.Default.AreaCVCVCutoff, unit, FormatCV(data.BelowCVCutoff * _factor));
            anyLine = true;
        }
        if (anyLine)
            plot.ShowLegend(Alignment.UpperRight);

        plot.XLabel("Log10 Mean Area");
        plot.YLabel(Settings.Default.AreaCVShowDecimals ? "CV" : "CV (%)");
        // The CV axis starts from zero, with room for the squares of the lowest bin
        plot.Add.Marker(left, 0, MarkerShape.None, 0, Colors.Transparent);
        plot.Axes.Margins(bottom: 0.02);
        FullXRangeProvider = () => (left, right);
        ShowPlot();
    }

    private static string FormatCV(double value) =>
        value.ToString(Settings.Default.AreaCVShowDecimals ? "0.###" : "0.#", CultureInfo.CurrentCulture);

    /// <summary>A line per cell: its log mean area, its CV and how many peptides it holds.</summary>
    protected override void WriteData(TextWriter writer)
    {
        if (_data == null)
            return;
        writer.WriteLine(Settings.Default.AreaCVShowDecimals ? "Log10 Mean Area\tCV\tFrequency" : "Log10 Mean Area\tCV (%)\tFrequency");
        foreach (var d in _data.Data.OrderBy(d => d.MeanArea).ThenBy(d => d.CV))
        {
            writer.WriteLine("{0}\t{1}\t{2}", d.MeanArea.ToString("0.00", CultureInfo.CurrentCulture),
                (d.CV * _factor).ToString(CultureInfo.CurrentCulture), d.Frequency);
        }
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        options.Add(OptionItem("Show Median CV", Settings.Default.AreaCVShowMedianCV,
            value => Settings.Default.AreaCVShowMedianCV = value));
        options.Add(OptionItem("Show CV Cutoff", Settings.Default.AreaCVShowCVCutoff,
            value => Settings.Default.AreaCVShowCVCutoff = value));
        options.Add(OptionItem("Log Scale", Settings.Default.AreaCVLogScale,
            value => Settings.Default.AreaCVLogScale = value));
    }
}

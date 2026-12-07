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
    // The side of a bin's square, in pixels
    private const float CELL_SIZE = 8;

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

        // A square per bin of mean area and of CV, as Skyline draws it, a fixed size so that a
        // bin stays visible however few peptides there are; its color is how many it holds
        bool logScale = Settings.Default.AreaCVLogScale;
        var frequencies = new FrequencyColors(data.Data.Select(d => Intensity(d.Frequency, logScale)));
        var plot = BeginPlot();
        foreach (var d in data.Data.OrderBy(d => d.Frequency))
        {
            plot.Add.Marker(d.MeanArea + AREA_BIN_WIDTH / 2, d.CV * _factor + binWidth / 2,
                            MarkerShape.FilledSquare, CELL_SIZE, frequencies.GetColor(Intensity(d.Frequency, logScale)));
        }
        var colorBar = plot.Add.ColorBar(frequencies);
        colorBar.Label = logScale ? "Log Frequency" : "Frequency";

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

    private static double Intensity(int frequency, bool logScale) => logScale ? Math.Log10(frequency) : frequency;

    /// <summary>The colors of the frequencies, for the squares and the color bar beside them.</summary>
    private sealed class FrequencyColors : IHasColorAxis
    {
        private readonly ScottPlot.Range _range;

        public FrequencyColors(IEnumerable<double> intensities)
        {
            var values = intensities.ToList();
            double min = values.Min(), max = values.Max();
            _range = new ScottPlot.Range(min, max > min ? max : min + 1);
        }

        public IColormap Colormap { get; set; } = new ScottPlot.Colormaps.Turbo();

        public ScottPlot.Range GetRange() => _range;

        public Color GetColor(double intensity) => Colormap.GetColor((intensity - _range.Min) / (_range.Max - _range.Min));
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

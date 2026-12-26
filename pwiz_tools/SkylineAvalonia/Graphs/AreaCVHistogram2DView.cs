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
using pwiz.Skyline.Model;
using pwiz.Skyline.Properties;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Peak Areas > CV 2D Histogram: how many peptides have each coefficient of variation at
/// each mean peak area, with the median CV and the CV cutoff marked.
/// </summary>
internal sealed class AreaCVHistogram2DView : AreaCVView
{
    // The width of a mean area bin, as a log, as AreaCVGraphData bins them
    private const double AREA_BIN_WIDTH = 0.05;

    protected override GraphTypeSummary GraphType => GraphTypeSummary.histogram2d;

    protected override void Draw(AreaCVGraphData data)
    {
        double binWidth = Settings.Default.AreaCVHistogramBinWidth;
        var plot = BeginPlot();
        DrawHeatSquares(plot, data.Data.Select(d => (d.MeanArea + AREA_BIN_WIDTH / 2, d.CV * Factor + binWidth / 2, d.Frequency)),
                        Settings.Default.AreaCVLogScale, "Frequency");

        double left = data.Data.Min(d => d.MeanArea);
        double right = data.Data.Max(d => d.MeanArea) + AREA_BIN_WIDTH;
        bool anyLine = false;
        if (Settings.Default.AreaCVShowMedianCV)
        {
            var median = plot.Add.HorizontalLine(data.MedianCV * Factor, 1, Colors.Blue);
            median.LegendText = MedianText(data);
            anyLine = true;
        }
        if (Settings.Default.AreaCVShowCVCutoff)
        {
            var cutoff = plot.Add.HorizontalLine(Settings.Default.AreaCVCVCutoff, 1, Colors.Red);
            cutoff.LegendText = CutoffText(data);
            anyLine = true;
        }
        if (anyLine)
            plot.ShowLegend(Alignment.UpperRight);

        plot.XLabel("Log10 Mean Area");
        plot.YLabel(CVTitle);
        // The CV axis starts from zero, with room for the squares of the lowest bin
        plot.Add.Marker(left, 0, MarkerShape.None, 0, Colors.Transparent);
        plot.Axes.Margins(bottom: 0.02);
        if (!double.IsNaN(Settings.Default.AreaCVMinLog10Area))
            left = Settings.Default.AreaCVMinLog10Area;
        if (!double.IsNaN(Settings.Default.AreaCVMaxLog10Area))
            right = Settings.Default.AreaCVMaxLog10Area;
        FullXRangeProvider = () => (left, right);
        YAxisMax = double.IsNaN(Settings.Default.AreaCVMaxCV) ? null : Settings.Default.AreaCVMaxCV;
        ShowPlot();
    }

    /// <summary>A line per cell: its log mean area, its CV and how many peptides it holds.</summary>
    protected override void WriteData(TextWriter writer)
    {
        if (Data == null)
            return;
        writer.WriteLine("Log10 Mean Area\t{0}\tFrequency", CVTitle);
        foreach (var d in Data.Data.OrderBy(d => d.MeanArea).ThenBy(d => d.CV))
        {
            writer.WriteLine("{0}\t{1}\t{2}", d.MeanArea.ToString("0.00", CultureInfo.CurrentCulture),
                (d.CV * Factor).ToString(CultureInfo.CurrentCulture), d.Frequency);
        }
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        base.AddOptions(options);
        options.Add(OptionItem("Log Scale", Settings.Default.AreaCVLogScale,
            value => Settings.Default.AreaCVLogScale = value));
    }
}

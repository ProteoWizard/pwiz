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
using pwiz.Skyline.Controls.Graphs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// The Peak Areas CV graphs, which show the coefficients of variation of the peptides' peak
/// areas across the replicates, with the median CV and the CV cutoff marked. Their choices are
/// Skyline's and are kept in the same settings.
/// </summary>
internal abstract class AreaCVView : GraphView
{
    // The persisted name of the WinForms PointsTypePeakArea.decoys, which shows the decoys' CVs
    private const string POINTS_TYPE_DECOYS = "decoys";
    // A CV needs a peak area in at least this many replicates, as in Skyline
    private const int MINIMUM_DETECTIONS = 2;
    // The bin widths offered, in percent
    private static readonly double[] BIN_WIDTHS = { 0.5, 1.0, 1.5, 2.0 };

    private SrmDocument? _document;

    protected AreaCVGraphData? Data { get; private set; }
    /// <summary>What a CV is multiplied by to be shown: 100 for percentages, 1 for decimals.</summary>
    protected double Factor { get; private set; }

    protected abstract GraphTypeSummary GraphType { get; }

    // The CV is shown as a percentage unless the user chose decimals; the settings that hold a CV
    // (the cutoff and the bin width) are in the units shown.
    private static double DisplayFactor => Settings.Default.AreaCVShowDecimals ? 1.0 : 100.0;
    private static bool Decoys => string.Equals(Settings.Default.AreaCVPointsType, POINTS_TYPE_DECOYS, StringComparison.OrdinalIgnoreCase);
    private static AreaCVTransitions TransitionChoice => Helpers.ParseEnum(Settings.Default.AreaCVTransitions, AreaCVTransitions.all);
    private static AreaCVMsLevel MsLevel => Helpers.ParseEnum(Settings.Default.AreaCVMsLevel, AreaCVMsLevel.products);

    private AreaCVGraphData.AreaCVGraphSettings CreateSettings()
    {
        var normalizeOption = Settings.Default.AreaNormalizeOption;
        if (normalizeOption == NormalizeOption.MAXIMUM || normalizeOption == NormalizeOption.TOTAL)
            normalizeOption = NormalizeOption.NONE;
        double toDecimal = 1 / DisplayFactor;
        // Counting the best N transitions is not offered here, so "count" falls back to all of them
        var transitions = TransitionChoice == AreaCVTransitions.count ? AreaCVTransitions.all : TransitionChoice;
        return new AreaCVGraphData.AreaCVGraphSettings(GraphType, normalizeOption, null, null, Decoys,
            Settings.Default.AreaCVQValueCutoff, Settings.Default.AreaCVCVCutoff * toDecimal, MINIMUM_DETECTIONS,
            Settings.Default.AreaCVHistogramBinWidth * toDecimal, MsLevel, transitions, 0);
    }

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, CreateSettings(), Settings.Default.AreaCVShowMedianCV, Settings.Default.AreaCVShowCVCutoff,
         Settings.Default.AreaCVLogScale);

    protected override void Offer(LiveReportState state)
    {
        Data = null;
        _document = state.Document;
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
        Data = data;
        Factor = DisplayFactor;
        Draw(data);
    }

    protected abstract void Draw(AreaCVGraphData data);

    protected static string Unit => Settings.Default.AreaCVShowDecimals ? string.Empty : "%";
    protected static string CVTitle => Settings.Default.AreaCVShowDecimals ? "CV" : "CV (%)";

    protected static string FormatCV(double value) =>
        value.ToString(Settings.Default.AreaCVShowDecimals ? "0.###" : "0.#", CultureInfo.CurrentCulture);

    protected string MedianText(AreaCVGraphData data) =>
        string.Format(CultureInfo.CurrentCulture, "Median: {0}{1}", FormatCV(data.MedianCV * Factor), Unit);

    protected string CutoffText(AreaCVGraphData data) =>
        string.Format(CultureInfo.CurrentCulture, "Below {0}{1}: {2}{1}",
            Settings.Default.AreaCVCVCutoff, Unit, FormatCV(data.BelowCVCutoff * Factor));

    protected override void AddOptions(IList<MenuItem> options)
    {
        if (_document != null)
            options.Add(NormalizedToMenu(_document, false));

        var points = new MenuItem { Header = "Points" };
        points.Items.Add(ChoiceItem("Targets", !Decoys, () => Settings.Default.AreaCVPointsType = "targets"));
        points.Items.Add(ChoiceItem("Decoys", Decoys, () => Settings.Default.AreaCVPointsType = POINTS_TYPE_DECOYS));
        options.Add(points);

        var transitions = new MenuItem { Header = "Transitions" };
        transitions.Items.Add(ChoiceItem("All", TransitionChoice != AreaCVTransitions.best,
            () => Settings.Default.AreaCVTransitions = AreaCVTransitions.all.ToString()));
        transitions.Items.Add(ChoiceItem("Best", TransitionChoice == AreaCVTransitions.best,
            () => Settings.Default.AreaCVTransitions = AreaCVTransitions.best.ToString()));
        transitions.Items.Add(new Separator());
        transitions.Items.Add(ChoiceItem("Precursors", MsLevel == AreaCVMsLevel.precursors,
            () => Settings.Default.AreaCVMsLevel = AreaCVMsLevel.precursors.ToString()));
        transitions.Items.Add(ChoiceItem("Products", MsLevel == AreaCVMsLevel.products,
            () => Settings.Default.AreaCVMsLevel = AreaCVMsLevel.products.ToString()));
        options.Add(transitions);

        var binWidth = new MenuItem { Header = "Bin Width" };
        double percentToShown = DisplayFactor / 100;
        foreach (double width in BIN_WIDTHS)
        {
            double shown = width * percentToShown;
            binWidth.Items.Add(ChoiceItem(width.ToString(CultureInfo.CurrentCulture) + "%",
                Math.Abs(Settings.Default.AreaCVHistogramBinWidth - shown) < 1e-9,
                () => Settings.Default.AreaCVHistogramBinWidth = shown));
        }
        options.Add(binWidth);

        options.Add(OptionItem("Show Median CV", Settings.Default.AreaCVShowMedianCV,
            value => Settings.Default.AreaCVShowMedianCV = value));
        options.Add(OptionItem("Show CV Cutoff", Settings.Default.AreaCVShowCVCutoff,
            value => Settings.Default.AreaCVShowCVCutoff = value));
        options.Add(OptionItem("Show Decimals", Settings.Default.AreaCVShowDecimals, SetShowDecimals));
    }

    /// <summary>
    /// Shows CVs as decimals or percentages, converting the settings held in the units shown
    /// so that they keep their meaning.
    /// </summary>
    private static void SetShowDecimals(bool showDecimals)
    {
        if (showDecimals == Settings.Default.AreaCVShowDecimals)
            return;
        double factor = showDecimals ? 0.01 : 100.0;
        Settings.Default.AreaCVHistogramBinWidth *= factor;
        Settings.Default.AreaCVCVCutoff *= factor;
        Settings.Default.AreaCVShowDecimals = showDecimals;
    }
}

/// <summary>
/// View > Peak Areas > CV Histogram: how many peptides have each coefficient of variation of
/// their peak areas across the replicates.
/// </summary>
internal sealed class AreaCVHistogramView : AreaCVView
{
    protected override GraphTypeSummary GraphType => GraphTypeSummary.histogram;

    protected override void Draw(AreaCVGraphData data)
    {
        double binWidth = Settings.Default.AreaCVHistogramBinWidth;
        var plot = BeginPlot();
        var bars = data.Data.Select(d => new Bar
        {
            Position = d.CV * Factor + binWidth / 2,
            ValueBase = 0,
            Value = d.Frequency,
            Size = binWidth,
            FillColor = Colors.Green,
            LineWidth = 0,
        }).ToList();
        plot.Add.Plottable(new BarsPlot(bars));

        bool anyLine = false;
        if (Settings.Default.AreaCVShowMedianCV)
        {
            var median = plot.Add.VerticalLine(data.MedianCV * Factor, 1, Colors.Blue);
            median.LegendText = MedianText(data);
            anyLine = true;
        }
        if (Settings.Default.AreaCVShowCVCutoff)
        {
            var cutoff = plot.Add.VerticalLine(Settings.Default.AreaCVCVCutoff, 1, Colors.Red);
            cutoff.LegendText = CutoffText(data);
            anyLine = true;
        }
        if (anyLine)
            plot.ShowLegend(Alignment.UpperRight);

        plot.XLabel(CVTitle);
        plot.YLabel("Frequency");
        plot.Axes.Margins(bottom: 0);
        double maxX = data.MaxCV * Factor + binWidth;
        FullXRangeProvider = () => (0, maxX);
        ShowPlot();
    }

    /// <summary>A line per bin: the lowest CV it holds and how many peptides it holds.</summary>
    protected override void WriteData(TextWriter writer)
    {
        if (Data == null)
            return;
        writer.WriteLine("{0}\tFrequency", CVTitle);
        foreach (var d in Data.Data.OrderBy(d => d.CV))
            writer.WriteLine("{0}\t{1}", (d.CV * Factor).ToString(CultureInfo.CurrentCulture), d.Frequency);
    }
}

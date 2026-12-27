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
using pwiz.Skyline.Model.Ui;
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
    // The persisted names of the WinForms DotProductDisplayOption values offered
    protected const string DOTP_NONE = "none";
    protected const string DOTP_LABEL = "label";
    protected const string DOTP_LINE = "line";

    /// <summary>Whether the graph shows its legend, as the graph's Legend option chooses.</summary>
    protected virtual bool ShowsLegend => true;

    private IReadOnlyList<string> _replicateNames = Array.Empty<string>();
    private IReadOnlyList<ReplicateSeries> _series = Array.Empty<ReplicateSeries>();
    private IReadOnlyList<double?>? _dotProducts;
    private string? _dotProductLabel;

    /// <summary>
    /// Draws the bars. Values that may be negative, such as errors, need room below zero;
    /// all others start the value axis at zero. On a log scale the bars stand side by side,
    /// since stacked logs mean nothing.
    /// </summary>
    protected internal void DrawBars(IReadOnlyList<string> replicateNames, IReadOnlyList<ReplicateSeries> series,
                            bool isStacked, string yAxisTitle, int selectedReplicate, bool logScale = false,
                            ReplicateGrouping? grouping = null, ReplicateExpectation? expectation = null,
                            BarScaling scaling = BarScaling.None, bool asLines = false)
    {
        var dotProducts = expectation?.DotProducts;
        if (grouping != null)
        {
            replicateNames = grouping.Names;
            selectedReplicate = grouping.GroupOf(selectedReplicate);
            if (dotProducts != null)
                dotProducts = grouping.ReplicateIndexes.Select(indexes => Mean(indexes.Select(i => dotProducts[i]))).ToList();
            if (grouping.GroupBy != null && Settings.Default.ShowPeptideCV)
            {
                // Variations do not add up, so they stand side by side
                bool asDecimal = Settings.Default.PeakDecimalCv;
                series = series.Select(s => grouping.GroupCv(s, asDecimal)).ToList();
                yAxisTitle = string.Format(asDecimal ? "{0} CV" : "{0} CV (%)", yAxisTitle);
                isStacked = false;
                scaling = BarScaling.None;
            }
            else
            {
                series = series.Select(grouping.Group).ToList();
            }
        }
        // The expected bar stands before the replicates, as tall as the tallest of them, as
        // Skyline shows it, only where the transitions stack
        int leading = 0;
        if (expectation != null && Settings.Default.ShowLibraryPeakArea && isStacked && !logScale && replicateNames.Count > 0)
        {
            leading = 1;
            var expectedValues = ScaleToTallest(expectation.Values, series, replicateNames.Count);
            replicateNames = new[] { expectation.BarLabel }.Concat(replicateNames).ToList();
            series = series.Select((s, i) => new ReplicateSeries(s.Label, s.Color, s.IdentityPath, s.IsSelected,
                new double?[] { expectedValues[i] }.Concat(s.Values),
                s.Errors == null ? null : new double?[] { null }.Concat(s.Errors))).ToList();
            if (selectedReplicate >= 0)
                selectedReplicate += leading;
            if (dotProducts != null)
                dotProducts = new double?[] { null }.Concat(dotProducts).ToList();
        }
        if (scaling != BarScaling.None)
        {
            // Percentages of a replicate's total stack, as Skyline stacks them
            if (scaling == BarScaling.Total)
                isStacked = true;
            series = ScaleBars(series, replicateNames.Count, isStacked, scaling);
            yAxisTitle = scaling == BarScaling.Maximum ? "Peak Area Normalized" : "Peak Area Percentage";
        }
        _replicateNames = replicateNames;
        _series = series;
        _dotProducts = dotProducts;
        _dotProductLabel = expectation?.DotProductLabel;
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
        if (asLines)
            AddLines(plot, series, logScale);
        else
            plot.Add.Plottable(new BarsPlot(bars));

        foreach (var oneSeries in series)
            plot.Legend.ManualItems.Add(new LegendItem { LabelText = oneSeries.Label, FillColor = Color.FromColor(oneSeries.Color) });
        bool showDotProducts = expectation != null && dotProducts != null &&
                               Settings.Default.PeakAreaDotpDisplay == DOTP_LINE && dotProducts.Any(dotp => dotp.HasValue);
        if (showDotProducts)
            DrawDotProducts(plot, dotProducts!, expectation!.DotProductLabel, expectation.Cutoff);
        bool showDotProductLabels = !showDotProducts && expectation != null && dotProducts != null &&
                                    Settings.Default.PeakAreaDotpDisplay == DOTP_LABEL;
        if (showDotProductLabels)
            plot.Add.Plottable(DotProductLabels(bars, dotProducts!, expectation!.DotProductLabel));
        if (ShowsLegend && !asLines)
            ShowLegendAbove(plot);
        else
            plot.HideLegend();

        SetReplicateTicks(plot, replicateNames, grouping, leading);
        plot.YLabel(yAxisTitle);
        if (logScale)
            SetLogValueAxis(plot, yAxisTitle);
        else if (anyNegative)
            plot.Add.HorizontalLine(0, 1, Colors.Black);
        else if (showDotProductLabels)
            plot.Axes.Margins(bottom: 0, top: 0.2); // Room for the labels over the tallest bars
        else
            plot.Axes.Margins(bottom: 0);
        // Dot products run from 0 to 1.1, set after the margins, which scale every axis to its data
        if (showDotProducts)
            plot.Axes.SetLimitsY(0, 1.1, plot.Axes.Right);
        // A maximum of 1, or 100 percent, with room for labels over it
        if (scaling != BarScaling.None)
            plot.Axes.SetLimitsY(0, (scaling == BarScaling.Maximum ? 1 : 100) * (showDotProductLabels ? 1.15 : 1));
        FullXRangeProvider = () => (-0.5, replicateCount - 0.5);
        YAxisMin = MinValueSetting != 0 ? MinValueSetting : null;
        YAxisMax = MaxValueSetting != 0 ? MaxValueSetting : null;
        ShowPlot();
    }

    // A line for each series across the replicates that have a value for it
    private static void AddLines(Plot plot, IReadOnlyList<ReplicateSeries> series, bool logScale)
    {
        foreach (var oneSeries in series)
        {
            var points = Enumerable.Range(0, oneSeries.Values.Count)
                .Where(i => oneSeries.Values[i].HasValue && (!logScale || oneSeries.Values[i] > 0)).ToList();
            var values = points.Select(i => oneSeries.Values[i]!.Value).Select(value => logScale ? Math.Log10(value) : value);
            var line = plot.Add.Scatter(points.Select(i => (double)i).ToArray(), values.ToArray(), Color.FromColor(oneSeries.Color));
            line.LineWidth = 2;
            line.MarkerSize = 6;
        }
    }

    /// <summary>The bottom of the value axis the graph's properties set, or 0 for its own.</summary>
    protected virtual double MinValueSetting => 0;

    /// <summary>The top of the value axis the graph's properties set, or 0 for its own.</summary>
    protected virtual double MaxValueSetting => 0;

    protected override object? SettingsKey => (FontSizeSetting, MinValueSetting, MaxValueSetting);

    /// <summary>
    /// The bars divided by the tallest stack, or the tallest bar where they stand side by side,
    /// or each replicate's as percentages of its total, as Skyline scales them.
    /// </summary>
    private static IReadOnlyList<ReplicateSeries> ScaleBars(IReadOnlyList<ReplicateSeries> series, int replicateCount,
                                                            bool isStacked, BarScaling scaling)
    {
        double StackTotal(int i) => series.Sum(s => Math.Max(s.Values[i] ?? 0, 0));
        double[] divisors;
        if (scaling == BarScaling.Total)
        {
            divisors = Enumerable.Range(0, replicateCount).Select(i => StackTotal(i) / 100).ToArray();
        }
        else
        {
            double max = isStacked
                ? Enumerable.Range(0, replicateCount).Select(StackTotal).DefaultIfEmpty(0).Max()
                : series.SelectMany(s => s.Values).Select(value => value ?? 0).DefaultIfEmpty(0).Max();
            divisors = Enumerable.Repeat(max, replicateCount).ToArray();
        }
        double? Divide(double? value, int i) => value.HasValue && divisors[i] > 0 ? value / divisors[i] : value;
        return series.Select(s => new ReplicateSeries(s.Label, s.Color, s.IdentityPath, s.IsSelected,
            s.Values.Select(Divide),
            // The spread of a percentage of each replicate's own total means nothing
            scaling == BarScaling.Total ? null : s.Errors?.Select(Divide))).ToList();
    }

    /// <summary>
    /// The expected values scaled so that their stack is as tall as the tallest replicate's, as
    /// Skyline draws a library spectrum beside the measured areas.
    /// </summary>
    private static IReadOnlyList<double> ScaleToTallest(IReadOnlyList<double> expected, IReadOnlyList<ReplicateSeries> series,
                                                        int replicateCount)
    {
        double tallest = Enumerable.Range(0, replicateCount)
            .Max(i => series.Sum(s => Math.Max(s.Values[i] ?? 0, 0)));
        double total = expected.Sum();
        double scale = total > 0 ? tallest / total : 0;
        return expected.Select(value => value * scale).ToList();
    }

    /// <summary>
    /// The dot product of each replicate with the expectation, as a dashed line on the right axis
    /// from 0 to 1.1, those at or below the cutoff marked red, as Skyline draws them.
    /// </summary>
    private static void DrawDotProducts(Plot plot, IReadOnlyList<double?> dotProducts, string label, double cutoff)
    {
        var points = dotProducts.Select((dotp, i) => (Position: (double)i, DotProduct: dotp))
            .Where(point => point.DotProduct.HasValue).ToList();
        var dimGray = Colors.DimGray;
        var line = plot.Add.Scatter(points.Select(p => p.Position).ToArray(), points.Select(p => p.DotProduct!.Value).ToArray(), dimGray);
        line.LineWidth = 2;
        line.LinePattern = LinePattern.Dashed;
        line.MarkerShape = MarkerShape.FilledDiamond;
        line.MarkerSize = 7;
        line.Axes.YAxis = plot.Axes.Right;
        plot.Legend.ManualItems.Add(new LegendItem
        {
            LabelText = label, LineColor = dimGray, LineWidth = 2, LinePattern = LinePattern.Dashed,
            MarkerShape = MarkerShape.FilledDiamond, MarkerColor = dimGray,
        });
        plot.Axes.Right.Label.Text = label;
        if (!Settings.Default.PeakAreaDotpCutoffShow)
            return;

        var below = points.Where(p => p.DotProduct <= cutoff).ToList();
        if (below.Count > 0)
        {
            var marks = plot.Add.Scatter(below.Select(p => p.Position).ToArray(), below.Select(p => p.DotProduct!.Value).ToArray(), Colors.Red);
            marks.LineWidth = 0;
            marks.MarkerShape = MarkerShape.FilledDiamond;
            marks.MarkerSize = 11;
            marks.Axes.YAxis = plot.Axes.Right;
        }
        var cutoffLine = plot.Add.HorizontalLine(cutoff, 1, Colors.Red);
        cutoffLine.Axes.YAxis = plot.Axes.Right;
        string cutoffLabel = string.Format(CultureInfo.CurrentCulture, "{0} cutoff - {1:F2}", label, cutoff);
        plot.Legend.ManualItems.Add(new LegendItem { LabelText = cutoffLabel, LineColor = Colors.Red, LineWidth = 1 });
        var count = plot.Add.Annotation(string.Format(CultureInfo.CurrentCulture, "Replicates above {0} cutoff: {1}, below cutoff: {2}",
            label, points.Count - below.Count, below.Count), Alignment.UpperLeft);
        count.LabelBackgroundColor = Colors.Transparent;
        count.LabelBorderColor = Colors.Transparent;
        count.LabelShadowColor = Colors.Transparent;
    }

    /// <summary>The dot product of each replicate written over its bars, as "dotp" above "0.92".</summary>
    private static DotProductLabelsPlot DotProductLabels(IReadOnlyList<Bar> bars, IReadOnlyList<double?> dotProducts, string label)
    {
        var labels = dotProducts.Select((dotp, i) => (DotProduct: dotp, Position: i))
            .Where(point => point.DotProduct.HasValue)
            .Select(point => (Text: string.Format(CultureInfo.CurrentCulture, "{0}\n{1:F2}", label, point.DotProduct!.Value),
                              Position: (double)point.Position,
                              Top: bars.Where(bar => Math.Abs(bar.Position - point.Position) < 0.5)
                                       .Select(BarsPlot.Top).DefaultIfEmpty(0).Max()));
        return new DotProductLabelsPlot(labels);
    }

    private static double? Mean(IEnumerable<double?> values)
    {
        var present = values.OfType<double>().ToList();
        return present.Count == 0 ? null : present.Average();
    }

    /// <summary>A line per replicate, a column per series, as the bars show them.</summary>
    // The bars of every series are one plottable, so a series is named from the legend: a point per replicate, at
    // the replicate's place along the X axis, with no value where it has no bar
    protected override IList<GraphCurveInfo> DescribeCurves()
    {
        var curves = _series.Select(series => new GraphCurveInfo
        {
            Label = series.Label,
            X = Enumerable.Range(0, series.Values.Count).Select(i => (double)i).ToList(),
            Y = series.Values.Select(value => value ?? double.NaN).ToList()
        }).ToList();
        curves.AddRange(base.DescribeCurves());
        return curves;
    }

    protected override void WriteData(TextWriter writer)
    {
        if (_series.Count == 0)
            return;
        var withErrors = _series.Where(s => s.Errors != null).ToList();
        var header = new[] { "Replicate" }.Concat(_series.Select(s => s.Label))
            .Concat(withErrors.Select(s => s.Label + " Std Dev"));
        if (_dotProducts != null)
            header = header.Append(_dotProductLabel!);
        writer.WriteLine(string.Join("\t", header));
        for (int iReplicate = 0; iReplicate < _replicateNames.Count; iReplicate++)
        {
            int i = iReplicate;
            var values = _series.Select(s => Format(s.Values[i]));
            var errors = withErrors.Select(s => Format(s.Errors![i]));
            var cells = new[] { _replicateNames[iReplicate] }.Concat(values).Concat(errors);
            if (_dotProducts != null)
                cells = cells.Append(Format(_dotProducts[i]));
            writer.WriteLine(string.Join("\t", cells));
        }
    }

    private static string Format(double? value) => value?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
}

/// <summary>
/// What a precursor's transitions are expected to measure, drawn beside the replicates: a bar of
/// the expected values, and each replicate's dot product with them, against a cutoff.
/// </summary>
internal sealed class ReplicateExpectation
{
    public ReplicateExpectation(string barLabel, IReadOnlyList<double> values, string dotProductLabel,
                                IReadOnlyList<double?> dotProducts, double cutoff)
    {
        BarLabel = barLabel;
        Values = values;
        DotProductLabel = dotProductLabel;
        DotProducts = dotProducts;
        Cutoff = cutoff;
    }

    public string BarLabel { get; }
    public IReadOnlyList<double> Values { get; }
    public string DotProductLabel { get; }
    public IReadOnlyList<double?> DotProducts { get; }
    public double Cutoff { get; }
}

/// <summary>How a graph scales its bars after measuring them: not at all, to the maximum, or to each replicate's total.</summary>
internal enum BarScaling
{
    None,
    Maximum,
    Total
}

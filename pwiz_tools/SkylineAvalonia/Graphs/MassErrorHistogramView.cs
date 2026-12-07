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
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// The Mass Errors histograms, which count the same mass errors. The choices are the WinForms
/// ones and are kept in the same settings.
/// </summary>
internal abstract class MassErrorHistogramBase : GraphView
{
    // The persisted names of the WinForms mass error enums
    private const string PRECURSORS = "precursors";
    private const string PRODUCTS = "products";
    private const string ALL = "all";
    private const string BEST = "best";
    private const string SINGLE = "single";
    private const string TARGETS = "targets";
    private const string TARGETS_1FDR = "targets_1FDR";
    private const string DECOYS = "decoys";

    protected MassErrorHistogram? Histogram { get; private set; }

    private static string DisplayType => Settings.Default.MassErrorHistogramDisplayType ?? PRODUCTS;
    private static string TransitionChoice => Settings.Default.MassErrorHistogramTransition ?? BEST;
    private static string PointsType => Settings.Default.MassErrorPointsType ?? TARGETS;
    private static string ReplicateDisplay => Settings.Default.ShowRegressionReplicateEnum ?? ALL;

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, ReplicateDisplay == SINGLE ? state.ReplicateIndex : -1, DisplayType, TransitionChoice,
         PointsType, ReplicateDisplay, Settings.Default.MassErorrHistogramBinSize, OfferKeyMore());

    /// <summary>What else the graph depends on, beyond the mass errors it counts.</summary>
    protected virtual object? OfferKeyMore() => null;

    protected abstract void Draw(MassErrorHistogram histogram);

    protected override void Offer(LiveReportState state)
    {
        Histogram = null;
        if (!state.Document.Settings.HasResults)
        {
            ShowMessage("The document has no results.");
            return;
        }
        var histogram = new MassErrorHistogram(state.Document)
        {
            BinSize = Settings.Default.MassErorrHistogramBinSize,
            ReplicateIndex = ReplicateDisplay == SINGLE ? state.ReplicateIndex : -1,
            BestReplicate = ReplicateDisplay == BEST,
            Precursors = DisplayType == PRECURSORS,
            BestTransitionOnly = TransitionChoice == BEST,
            Decoys = PointsType == DECOYS,
            PassingFdrOnly = PointsType == TARGETS_1FDR,
        };
        histogram.Calculate();
        if (histogram.Bins.Count == 0)
        {
            ShowMessage("Mass errors unavailable");
            return;
        }
        Histogram = histogram;
        Draw(histogram);
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        var replicates = new MenuItem { Header = "Replicates" };
        replicates.Items.Add(ChoiceItem("All", ReplicateDisplay == ALL, () => Settings.Default.ShowRegressionReplicateEnum = ALL));
        replicates.Items.Add(ChoiceItem("Single", ReplicateDisplay == SINGLE, () => Settings.Default.ShowRegressionReplicateEnum = SINGLE));
        replicates.Items.Add(ChoiceItem("Best", ReplicateDisplay == BEST, () => Settings.Default.ShowRegressionReplicateEnum = BEST));
        options.Add(replicates);

        var points = new MenuItem { Header = "Points" };
        points.Items.Add(ChoiceItem("Targets", PointsType == TARGETS, () => Settings.Default.MassErrorPointsType = TARGETS));
        points.Items.Add(ChoiceItem("Targets at 1% FDR", PointsType == TARGETS_1FDR, () => Settings.Default.MassErrorPointsType = TARGETS_1FDR));
        points.Items.Add(ChoiceItem("Decoys", PointsType == DECOYS, () => Settings.Default.MassErrorPointsType = DECOYS));
        options.Add(points);

        var transitions = new MenuItem { Header = "Transitions" };
        transitions.Items.Add(ChoiceItem("All", TransitionChoice == ALL, () => Settings.Default.MassErrorHistogramTransition = ALL));
        transitions.Items.Add(ChoiceItem("Best", TransitionChoice == BEST, () => Settings.Default.MassErrorHistogramTransition = BEST));
        options.Add(transitions);

        options.Add(ChoiceItem("Precursors", DisplayType == PRECURSORS, () => Settings.Default.MassErrorHistogramDisplayType = PRECURSORS));
        options.Add(ChoiceItem("Products", DisplayType == PRODUCTS, () => Settings.Default.MassErrorHistogramDisplayType = PRODUCTS));
    }
}

/// <summary>
/// View > Mass Errors > Histogram: how many transitions have each mass error, with their mean
/// and standard deviation.
/// </summary>
internal sealed class MassErrorHistogramView : MassErrorHistogramBase
{
    protected override void Draw(MassErrorHistogram histogram)
    {
        var plot = BeginPlot();
        var bars = histogram.Bins.Select(bin => new Bar
        {
            Position = bin.Start + histogram.BinSize / 2,
            Value = bin.Count,
            Size = histogram.BinSize,
            FillColor = Color.FromARGB(0xFFB4DCFF),
            LineWidth = 0,
        }).ToList();
        plot.Add.Plottable(new BarsPlot(bars));
        plot.Add.Annotation(string.Format(CultureInfo.CurrentCulture, "Mean: {0:0.0}\nSt. Dev.: {1:0.0}",
            histogram.Mean, histogram.StdDev), Alignment.UpperRight);

        plot.XLabel("Mass Error (ppm)");
        plot.YLabel("Count");
        plot.Axes.Margins(bottom: 0);
        double min = histogram.Bins.First().Start, max = histogram.Bins.Last().Start + histogram.BinSize;
        if (Settings.Default.MinMassError != 0)
            min = Settings.Default.MinMassError;
        if (Settings.Default.MaxMassError != 0)
            max = Settings.Default.MaxMassError;
        FullXRangeProvider = () => (min, max);
        ShowPlot();
    }

    /// <summary>A line per bin: the lowest mass error it holds and how many transitions have one in it.</summary>
    protected override void WriteData(TextWriter writer)
    {
        if (Histogram == null)
            return;
        writer.WriteLine("Mass Error (ppm)\tCount");
        foreach (var bin in Histogram.Bins)
            writer.WriteLine("{0}\t{1}", bin.Start.ToString(CultureInfo.CurrentCulture), bin.Count);
    }
}

/// <summary>
/// View > Mass Errors > 2D Histogram: how many transitions have each mass error at each
/// retention time, or m/z, as squares colored by the count.
/// </summary>
internal sealed class MassErrorHistogram2DView : MassErrorHistogramBase
{
    // The persisted names of the WinForms Histogram2DXAxis
    private const string RETENTION_TIME = "retention_time";
    private const string MASS_TO_CHARGE = "mass_to_charge";
    // How many bins span the X values, as Skyline divides them
    private const int X_BIN_COUNT = 100;

    private MassErrorHistogram2D? _cells;

    private static bool ByMz => Settings.Default.MassErrorHistogram2DXAxis == MASS_TO_CHARGE;
    private static string XTitle => ByMz ? "m/z" : "Retention Time";

    protected override object? OfferKeyMore() =>
        (Settings.Default.MassErrorHistogram2DXAxis, Settings.Default.MassErrorHistogram2DLogScale);

    protected override void Draw(MassErrorHistogram histogram)
    {
        Func<MassErrorPoint, double> getX = ByMz ? point => point.Mz : point => point.RetentionTime;
        var cells = new MassErrorHistogram2D(histogram.Points, getX, X_BIN_COUNT, histogram.BinSize);
        _cells = cells;
        var plot = BeginPlot();
        DrawHeatSquares(plot, cells.Cells.Select(cell =>
                (cell.X + cells.XBinSize / 2, cell.MassError + histogram.BinSize / 2, cell.Count)),
            Settings.Default.MassErrorHistogram2DLogScale, "Count");
        var zero = plot.Add.HorizontalLine(0, 1, Colors.Gray, LinePattern.Dashed);
        zero.LegendText = string.Empty;
        plot.XLabel(XTitle);
        plot.YLabel("Mass Error (ppm)");
        double left = cells.Cells.Min(cell => cell.X), right = cells.Cells.Max(cell => cell.X) + cells.XBinSize;
        FullXRangeProvider = () => (left, right);
        ShowPlot();
    }

    /// <summary>A line per cell: the lowest X and mass error it holds, and how many transitions it holds.</summary>
    protected override void WriteData(TextWriter writer)
    {
        if (_cells == null)
            return;
        writer.WriteLine("{0}\tMass Error (ppm)\tCount", XTitle);
        foreach (var cell in _cells.Cells)
        {
            writer.WriteLine("{0}\t{1}\t{2}", cell.X.ToString(CultureInfo.CurrentCulture),
                cell.MassError.ToString(CultureInfo.CurrentCulture), cell.Count);
        }
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        base.AddOptions(options);
        var xAxis = new MenuItem { Header = "X Axis" };
        xAxis.Items.Add(ChoiceItem("Retention Time", !ByMz, () => Settings.Default.MassErrorHistogram2DXAxis = RETENTION_TIME));
        xAxis.Items.Add(ChoiceItem("m/z", ByMz, () => Settings.Default.MassErrorHistogram2DXAxis = MASS_TO_CHARGE));
        options.Add(xAxis);
        options.Add(OptionItem("Log Scale", Settings.Default.MassErrorHistogram2DLogScale,
            value => Settings.Default.MassErrorHistogram2DLogScale = value));
    }
}

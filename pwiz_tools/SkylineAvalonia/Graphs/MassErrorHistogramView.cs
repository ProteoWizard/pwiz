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
/// View > Mass Errors > Histogram: how many transitions have each mass error, with their mean
/// and standard deviation. The choices are the WinForms ones and are kept in the same settings.
/// </summary>
internal sealed class MassErrorHistogramView : GraphView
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

    private MassErrorHistogram? _histogram;

    private static string DisplayType => Settings.Default.MassErrorHistogramDisplayType ?? PRODUCTS;
    private static string TransitionChoice => Settings.Default.MassErrorHistogramTransition ?? BEST;
    private static string PointsType => Settings.Default.MassErrorPointsType ?? TARGETS;
    private static string ReplicateDisplay => Settings.Default.ShowRegressionReplicateEnum ?? ALL;

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, ReplicateDisplay == SINGLE ? state.ReplicateIndex : -1, DisplayType, TransitionChoice,
         PointsType, ReplicateDisplay, Settings.Default.MassErorrHistogramBinSize);

    protected override void Offer(LiveReportState state)
    {
        _histogram = null;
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
        _histogram = histogram;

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
        if (_histogram == null)
            return;
        writer.WriteLine("Mass Error (ppm)\tCount");
        foreach (var bin in _histogram.Bins)
            writer.WriteLine("{0}\t{1}", bin.Start.ToString(CultureInfo.CurrentCulture), bin.Count);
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

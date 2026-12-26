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
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// The Detections graphs: how many precursors or peptides the replicates detect below a q value
/// cutoff. They share Skyline's settings, which name the target type and the scale by their
/// English labels.
/// </summary>
internal abstract class DetectionsView : GraphView
{
    private const string PEPTIDE = "Peptide";
    private const string PRECURSOR = "Precursor";
    private const string PERCENT_SCALE = "% of all {0}s";
    private const string COUNT_SCALE = "{0} Count";
    private static readonly float[] Q_VALUE_CUTOFFS = { 0.001f, 0.01f, 0.05f };

    protected static readonly Color BarColor = Color.FromARGB(0xFFB4DCFF);

    protected static bool Peptides => Settings.Default.DetectionsTargetType == PEPTIDE;
    protected static bool Percent => Settings.Default.DetectionsYScaleFactor == PERCENT_SCALE;
    protected static string TargetName => Peptides ? PEPTIDE : PRECURSOR;

    protected Detections? Data { get; private set; }

    protected override float FontSizeSetting => Settings.Default.AreaFontSize;

    protected override Window CreatePropertiesDlg() => new DetectionPropertiesDlg(Data?.ReplicateNames.Count ?? Settings.Default.DetectionsRepCount);

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, Settings.Default.DetectionsQValueCutoff, Settings.Default.DetectionsTargetType,
         Settings.Default.DetectionsYScaleFactor, Settings.Default.DetectionsRepCount,
         Settings.Default.DetectionsShowAtLeastN, Settings.Default.DetectionsShowSelection,
         Settings.Default.DetectionsShowMean, Settings.Default.DetectionsShowLegend, OfferKeyMore(state));

    /// <summary>What else the graph depends on, beyond the document and the Detections settings.</summary>
    protected virtual object? OfferKeyMore(LiveReportState state) => null;

    protected override void Offer(LiveReportState state)
    {
        Data = null;
        float cutoff = Settings.Default.DetectionsQValueCutoff;
        if (!state.Document.Settings.HasResults)
        {
            ShowMessage("The document has no results.");
            return;
        }
        if (cutoff <= 0 || cutoff >= 1)
        {
            ShowMessage("The q value cutoff must be between 0 and 1.");
            return;
        }
        var detections = new Detections(state.Document) { QValueCutoff = cutoff, Peptides = Peptides };
        detections.Calculate();
        if (!detections.HasQValues)
        {
            ShowMessage("The document has no q values. Train an mProphet model to give its peaks q values.");
            return;
        }
        Data = detections;
        Draw(state, detections);
    }

    protected abstract void Draw(LiveReportState state, Detections detections);

    /// <summary>What a count is divided by to be drawn: a hundredth of the most detected, for percentages.</summary>
    protected static double Scale(Detections detections)
    {
        if (!Percent)
            return 1;
        int max = detections.Cumulative.DefaultIfEmpty(0).Max();
        return max == 0 ? 1 : max / 100.0;
    }

    protected static string ValueTitle =>
        string.Format(CultureInfo.CurrentCulture, "Detections ({0})",
            string.Format(CultureInfo.CurrentCulture, Percent ? PERCENT_SCALE : COUNT_SCALE, TargetName));

    protected static BarsPlot MakeBars(IEnumerable<double> values) =>
        new BarsPlot(values.Select((value, i) => new Bar
        {
            Position = i,
            ValueBase = 0,
            Value = value,
            Size = 0.7,
            FillColor = BarColor,
            LineColor = Colors.Black,
            LineWidth = 1,
        }).ToList());

    protected override void AddOptions(IList<MenuItem> options)
    {
        options.Add(ChoiceItem("Precursors", !Peptides, () => Settings.Default.DetectionsTargetType = PRECURSOR));
        options.Add(ChoiceItem("Peptides", Peptides, () => Settings.Default.DetectionsTargetType = PEPTIDE));

        var qValue = new MenuItem { Header = "Q Value Cutoff" };
        var cutoffs = Q_VALUE_CUTOFFS.Append(Settings.Default.DetectionsQValueCutoff).Distinct().OrderBy(q => q);
        foreach (float cutoff in cutoffs)
        {
            qValue.Items.Add(ChoiceItem(cutoff.ToString(CultureInfo.CurrentCulture),
                cutoff == Settings.Default.DetectionsQValueCutoff, () => Settings.Default.DetectionsQValueCutoff = cutoff));
        }
        options.Add(qValue);

        var scale = new MenuItem { Header = "Y Scale" };
        scale.Items.Add(ChoiceItem("Count", !Percent, () => Settings.Default.DetectionsYScaleFactor = COUNT_SCALE));
        scale.Items.Add(ChoiceItem("Percent", Percent, () => Settings.Default.DetectionsYScaleFactor = PERCENT_SCALE));
        options.Add(scale);
    }
}

/// <summary>
/// View > Detections > Replicate Comparison: the targets each replicate detects as bars, with the
/// running totals detected in any replicate and in all of them so far as lines.
/// </summary>
internal sealed class DetectionsReplicateView : DetectionsView
{
    protected override object? OfferKeyMore(LiveReportState state) =>
        Settings.Default.DetectionsShowSelection ? state.ReplicateIndex : -1;

    protected override void Draw(LiveReportState state, Detections detections)
    {
        double scale = Scale(detections);
        int count = detections.ReplicateNames.Count;
        var positions = Enumerable.Range(0, count).Select(i => (double)i).ToArray();
        double[] Scaled(IEnumerable<int> values) => values.Select(value => value / scale).ToArray();

        var plot = BeginPlot();
        var bars = MakeBars(Scaled(detections.Counts));
        plot.Add.Plottable(bars);
        var cumulative = plot.Add.ScatterLine(positions, Scaled(detections.Cumulative), Colors.Coral);
        cumulative.LineWidth = 2;
        cumulative.LegendText = "cumulative";
        var allRuns = plot.Add.ScatterLine(positions, Scaled(detections.AllRuns), Colors.Black);
        allRuns.LineWidth = 2;
        allRuns.LegendText = "all runs";

        if (Settings.Default.DetectionsShowAtLeastN)
        {
            // More replicates than the document has would be none at all
            int minReplicates = Math.Min(Settings.Default.DetectionsRepCount, count);
            int atLeast = detections.CountForMinReplicates(minReplicates);
            var line = plot.Add.HorizontalLine(atLeast / scale, 1, Colors.Blue, LinePattern.Dashed);
            line.LegendText = string.Format(CultureInfo.CurrentCulture, "at least {0} (of {1}) - {2:#,##0}",
                minReplicates, count, atLeast);
        }
        if (Settings.Default.DetectionsShowSelection && state.ReplicateIndex >= 0 && state.ReplicateIndex < count)
        {
            var selected = plot.Add.VerticalLine(state.ReplicateIndex, 1, Colors.Black, LinePattern.Dashed);
            selected.LegendText = string.Empty;
        }
        if (Settings.Default.DetectionsShowMean)
        {
            var stats = new Statistics(detections.Counts.Select(value => (double)value));
            plot.Add.Annotation(string.Format(CultureInfo.CurrentCulture, "Mean: {0:#,##0}\nStddev: {1:#,##0}",
                stats.Mean(), stats.StdDev()), Alignment.UpperLeft);
        }
        if (Settings.Default.DetectionsShowLegend)
            plot.ShowLegend(Alignment.LowerRight);

        SetReplicateTicks(plot, detections.ReplicateNames);
        plot.YLabel(ValueTitle);
        plot.Axes.Margins(bottom: 0);
        FullXRangeProvider = () => (-0.5, count - 0.5);
        ShowPlot();
    }

    /// <summary>A line per replicate: its name and its counts.</summary>
    protected override void WriteData(TextWriter writer)
    {
        if (Data == null)
            return;
        writer.WriteLine("Replicate\t{0} Count\tCumulative\tAll Runs", TargetName);
        for (int i = 0; i < Data.ReplicateNames.Count; i++)
            writer.WriteLine("{0}\t{1}\t{2}\t{3}", Data.ReplicateNames[i], Data.Counts[i], Data.Cumulative[i], Data.AllRuns[i]);
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        base.AddOptions(options);
        int minReplicates = Data == null ? Settings.Default.DetectionsRepCount
            : Math.Min(Settings.Default.DetectionsRepCount, Data.ReplicateNames.Count);
        options.Add(OptionItem(string.Format(CultureInfo.CurrentCulture, "Show At Least {0} Replicates", minReplicates),
            Settings.Default.DetectionsShowAtLeastN, value => Settings.Default.DetectionsShowAtLeastN = value));
        options.Add(OptionItem("Show Selection", Settings.Default.DetectionsShowSelection,
            value => Settings.Default.DetectionsShowSelection = value));
        options.Add(OptionItem("Show Mean", Settings.Default.DetectionsShowMean,
            value => Settings.Default.DetectionsShowMean = value));
        options.Add(OptionItem("Show Legend", Settings.Default.DetectionsShowLegend,
            value => Settings.Default.DetectionsShowLegend = value));
    }
}

/// <summary>
/// View > Detections > Histogram: how many targets are detected in exactly one replicate, two,
/// and so on up to every one.
/// </summary>
internal sealed class DetectionsHistogramView : DetectionsView
{
    protected override void Draw(LiveReportState state, Detections detections)
    {
        double scale = Scale(detections);
        int count = detections.Histogram.Count;
        var plot = BeginPlot();
        plot.Add.Plottable(MakeBars(detections.Histogram.Select(value => value / scale)));
        plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic
        {
            IntegerTicksOnly = true,
            LabelFormatter = position => (position + 1).ToString("N0", CultureInfo.CurrentCulture),
        };
        plot.XLabel("Replicate Count");
        plot.YLabel(Percent ? ValueTitle : "Frequency");
        plot.Axes.Margins(bottom: 0);
        FullXRangeProvider = () => (-0.5, count - 0.5);
        ShowPlot();
    }

    /// <summary>A line per replicate count: how many targets were detected in exactly that many.</summary>
    protected override void WriteData(TextWriter writer)
    {
        if (Data == null)
            return;
        writer.WriteLine("Replicate Count\tFrequency");
        for (int i = 0; i < Data.Histogram.Count; i++)
            writer.WriteLine("{0}\t{1}", i + 1, Data.Histogram[i]);
    }
}

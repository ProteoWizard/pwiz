/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.GroupComparison;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Peak Areas > Relative Abundance Comparison: a box plot for each replicate of the abundances of its proteins,
/// or its peptides, with those beyond the whiskers as points, as Skyline's AreaAbundanceComparisonGraphPane. A click
/// chooses the replicate, and the protein or peptide of a point beyond the whiskers.
/// </summary>
internal sealed class AbundanceComparisonView : GraphView
{
    private const double BOX_WIDTH = 0.6;
    // How near a click must be to a point to choose it
    private const double POINT_PIXELS = 6;

    private readonly List<ReplicateBox> _boxes = new();
    private readonly List<(double X, double Y, IdentityPath Path)> _outliers = new();
    private SrmDocument? _document;

    public AbundanceComparisonView()
    {
        Clicked += (_, e) =>
        {
            var nearest = _outliers
                .Select(point => (point.Path, Distance: Math.Max(Math.Abs(point.X - e.X) / e.UnitsPerPixelX,
                                                                 Math.Abs(point.Y - e.Y) / e.UnitsPerPixelY)))
                .Where(point => point.Distance <= POINT_PIXELS).OrderBy(point => point.Distance).FirstOrDefault();
            if (nearest.Path != null)
                ChooseTarget(nearest.Path);
        };
    }

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, Settings.Default.AreaProteinTargets, Settings.Default.RelativeAbundanceLogScale,
         Settings.Default.ExcludePeptideListsFromAbundanceGraph, Settings.Default.ExcludeStandardsFromAbundanceGraph,
         Settings.Default.AbundanceComparisonGroupByAnnotation, GroupingKey());

    protected override void Offer(LiveReportState state)
    {
        _document = state.Document;
        _boxes.Clear();
        _outliers.Clear();
        if (!state.Document.Settings.HasResults)
        {
            ShowMessage("The document has no results.");
            return;
        }
        var abundance = new RelativeAbundance(state.Document)
        {
            ProteinLevel = Settings.Default.AreaProteinTargets,
            ExcludePeptideLists = Settings.Default.ExcludePeptideListsFromAbundanceGraph,
            ExcludeStandards = Settings.Default.ExcludeStandardsFromAbundanceGraph,
        };
        abundance.Calculate();

        var chromatograms = state.Document.Settings.MeasuredResults.Chromatograms;
        // Only the order is shared with the other graphs of replicates: this one is grouped by its own setting
        var order = ReplicateGrouping.FromPersistedStrings(state.Document, null, Settings.Default.OrderByReplicateAnnotation,
            OrderedByTime);
        var replicateIndexes = order?.ReplicateIndexes.Select(indexes => indexes[0]).ToList() ??
                               Enumerable.Range(0, chromatograms.Count).ToList();
        var groupBy = ReplicateValue.FromPersistedString(state.Document.Settings, Settings.Default.AbundanceComparisonGroupByAnnotation);
        var calculator = new AnnotationCalculator(state.Document);
        for (int position = 0; position < replicateIndexes.Count; position++)
        {
            int replicateIndex = replicateIndexes[position];
            var points = abundance.Points.SelectMany(point => point.ReplicateValues[replicateIndex]
                .Where(value => value > 0).Select(value => (point.Label, point.Path, Value: value)));
            var boxPlot = BoxPlotStatistics.ComputeLogBoxPlot(points, point => point.Value, out var outliers);
            if (boxPlot == null)
                continue;
            var chromatogramSet = chromatograms[replicateIndex];
            _boxes.Add(new ReplicateBox(position, chromatogramSet.Name,
                groupBy?.GetValue(calculator, chromatogramSet)?.ToString() ?? string.Empty, boxPlot, outliers));
        }
        if (_boxes.Count == 0)
        {
            ShowMessage("The document has no abundances to compare.");
            return;
        }

        bool logScale = Settings.Default.RelativeAbundanceLogScale;
        double Y(double value) => logScale ? Math.Log10(value) : value;
        var plot = BeginPlot();
        var usedColors = new List<System.Drawing.Color>();
        foreach (var group in _boxes.GroupBy(box => box.Group))
        {
            var color = groupBy == null ? System.Drawing.Color.LightGreen : ColorGenerator.GetColor(group.Key, usedColors);
            usedColors.Add(color);
            var boxes = plot.Add.Boxes(group.Select(box => new Box
            {
                Position = box.Position,
                Width = BOX_WIDTH,
                BoxMin = Y(box.BoxPlot.Q1),
                BoxMax = Y(box.BoxPlot.Q3),
                BoxMiddle = Y(box.BoxPlot.Median),
                WhiskerMin = Y(box.BoxPlot.Min),
                WhiskerMax = Y(box.BoxPlot.Max),
            }).ToList());
            boxes.FillColor = Color.FromColor(color);
            boxes.LineColor = Colors.Black;
            boxes.LegendText = group.Key;
        }
        foreach (var box in _boxes)
            _outliers.AddRange(box.Outliers.Select(outlier => ((double)box.Position, Y(outlier.Value), outlier.Path)));
        if (_outliers.Count > 0)
        {
            var markers = plot.Add.ScatterPoints(_outliers.Select(point => point.X).ToArray(),
                                                 _outliers.Select(point => point.Y).ToArray(), Colors.Black);
            markers.MarkerShape = MarkerShape.OpenCircle;
            markers.MarkerSize = 5;
            markers.LegendText = groupBy == null ? string.Empty : "Outliers";
        }

        SetReplicateTicks(plot, replicateIndexes.Select(index => chromatograms[index].Name).ToList(), order);
        string title = "Peak Area";
        var normalizationMethod = state.Document.Settings.PeptideSettings.Quantification.NormalizationMethod;
        if (normalizationMethod != null && !Equals(normalizationMethod, NormalizationMethod.NONE))
            title = normalizationMethod.GetAxisTitle(title);
        if (logScale)
        {
            SetLogValueAxis(plot, title, false);
        }
        else
        {
            plot.YLabel(title);
            plot.Axes.Margins(bottom: 0);
            YAxisMin = 0;
        }
        if (groupBy != null)
            plot.ShowLegend(Edge.Right);
        FullXRangeProvider = () => (-0.5, replicateIndexes.Count - 0.5);
        ShowPlot();
    }

    /// <summary>A line per replicate: the box and whiskers, and how many points are beyond them.</summary>
    protected override void WriteData(TextWriter writer)
    {
        if (_boxes.Count == 0)
            return;
        writer.WriteLine("Replicate\tMin\tQ1\tMedian\tQ3\tMax\tOutliers");
        foreach (var box in _boxes)
        {
            var values = new[] { box.BoxPlot.Min, box.BoxPlot.Q1, box.BoxPlot.Median, box.BoxPlot.Q3, box.BoxPlot.Max };
            writer.WriteLine("{0}\t{1}\t{2}", box.Replicate,
                string.Join("\t", values.Select(value => value.ToString(CultureInfo.CurrentCulture))), box.Outliers.Count);
        }
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        if (_document is { } document && document.Settings.HasResults)
        {
            options.Add(ReplicateOrderMenu(document));
            options.Add(GroupByMenu(document, Settings.Default.AbundanceComparisonGroupByAnnotation,
                groupBy => Settings.Default.AbundanceComparisonGroupByAnnotation = groupBy));
        }
        options.Add(OptionItem("Log Scale", Settings.Default.RelativeAbundanceLogScale,
            value => Settings.Default.RelativeAbundanceLogScale = value));
    }

    private sealed record ReplicateBox(int Position, string Replicate, string Group, BoxPlotTag BoxPlot,
        List<(string Label, IdentityPath Path, double Value)> Outliers);
}

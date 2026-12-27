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
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Ui;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;
using AvaloniaColors = Avalonia.Media.Colors;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Retention Times > Replicate Comparison: for each replicate, a bar per transition (or per
/// precursor of a peptide) from where its peak starts to where it ends, a black line across it at
/// the apex and a thin one up and down it for the width at half maximum, the chosen replicate shaded.
/// </summary>
internal sealed class RetentionTimeReplicateView : GraphView
{
    // The width of a replicate's bars, of the space between replicates
    private const double BAR_GROUP_WIDTH = 0.8;

    private SrmDocument? _document;
    private IReadOnlyList<string> _replicateNames = Array.Empty<string>();
    private IReadOnlyList<RetentionTimeSeries> _series = Array.Empty<RetentionTimeSeries>();
    // The value of each transition in each replicate, when one value is chosen in place of All
    private IReadOnlyList<ReplicateSeries> _values = Array.Empty<ReplicateSeries>();
    private string _valueTitle = string.Empty;

    /// <summary>The Value choice: All the times of a peak, or its retention time, FWHM or full width alone.</summary>
    private static RTPeptideValue Value =>
        Enum.TryParse(Settings.Default.RTPeptideValue, out RTPeptideValue value) ? value : RTPeptideValue.All;

    protected override float FontSizeSetting => Settings.Default.AreaFontSize;

    protected override Window CreatePropertiesDlg() => new RTChartPropertyDlg();

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, string.Join("|", state.Selection.Select(path => path.ToString())), state.ReplicateIndex,
         GroupingKey(), Settings.Default.RTPeptideValue, Settings.Default.ShowTransitionGraphs,
         Settings.Default.ShowRetentionTimesLegend);

    protected override void Offer(LiveReportState state)
    {
        _document = state.Document;
        _series = Array.Empty<RetentionTimeSeries>();
        _values = Array.Empty<ReplicateSeries>();
        var retentionTimes = new ReplicateRetentionTimes(state.Document) { Transitions = CurrentTransitionDisplay };
        if (GraphSelection.GetPeptidePaths(state.Document, state.Selection) is { } peptidePaths)
            retentionTimes.CalculatePeptides(peptidePaths);
        else
            retentionTimes.Calculate(state.Selection.FirstOrDefault());
        switch (retentionTimes.Status)
        {
            case ReplicateRetentionTimes.GraphStatus.NoResults:
                ShowMessage("The document has no results.");
                return;
            case ReplicateRetentionTimes.GraphStatus.NoSelection:
                ShowMessage("Select a peptide in the Targets tree to see its retention times.");
                return;
        }
        if (Value == RTPeptideValue.All)
            Draw(retentionTimes, state.ReplicateIndex, CurrentGrouping(state.Document));
        else
            DrawValues(retentionTimes, state.ReplicateIndex, CurrentGrouping(state.Document));
    }

    private void Draw(ReplicateRetentionTimes retentionTimes, int selectedReplicate, ReplicateGrouping? grouping)
    {
        _replicateNames = grouping?.Names ?? (IReadOnlyList<string>) retentionTimes.ReplicateNames;
        _series = grouping == null ? retentionTimes.Series : retentionTimes.Series.Select(grouping.Group).ToList();
        if (grouping != null)
            selectedReplicate = grouping.GroupOf(selectedReplicate);
        var plot = BeginPlot();
        int replicateCount = _replicateNames.Count;
        ShadePosition(plot, selectedReplicate, replicateCount);

        var series = _series;
        // The peaks of several peptides stand over each other, as they elute one after another
        bool isOverlaid = retentionTimes.ShowsPeptides;
        double barWidth = series.Count == 0 || isOverlaid ? BAR_GROUP_WIDTH : BAR_GROUP_WIDTH / series.Count;
        var bars = new List<Bar>();
        var marks = new List<GraphAnnotation>();
        for (int iReplicate = 0; iReplicate < replicateCount; iReplicate++)
        {
            for (int iSeries = 0; iSeries < series.Count; iSeries++)
            {
                var range = series[iSeries].Ranges[iReplicate];
                if (range == null)
                    continue;
                double position = isOverlaid ? iReplicate : iReplicate - BAR_GROUP_WIDTH / 2 + (iSeries + 0.5) * barWidth;
                bars.Add(new Bar
                {
                    Position = position,
                    ValueBase = range.Start,
                    Value = range.End,
                    Size = barWidth,
                    FillColor = Color.FromColor(series[iSeries].Color),
                    LineWidth = 0,
                });
                if (isOverlaid)
                    continue;
                marks.Add(new GraphLine(position - barWidth / 2, range.RetentionTime, position + barWidth / 2, range.RetentionTime,
                                        CoordinateFrame.Data, AvaloniaColors.Black));
                if (range.Fwhm > 0)
                {
                    marks.Add(new GraphLine(position, range.RetentionTime - range.Fwhm / 2, position, range.RetentionTime + range.Fwhm / 2,
                                            CoordinateFrame.Data, AvaloniaColors.Black));
                }
            }
        }
        plot.Add.Plottable(new BarsPlot(bars));
        plot.Add.Plottable(new AnnotationPlot(marks));

        foreach (var oneSeries in series)
            plot.Legend.ManualItems.Add(new LegendItem { LabelText = oneSeries.Label, FillColor = Color.FromColor(oneSeries.Color) });
        if (Settings.Default.ShowRetentionTimesLegend && !retentionTimes.ShowsPeptides)
            ShowLegendAbove(plot);
        else
            plot.HideLegend();

        SetReplicateTicks(plot, _replicateNames, grouping);
        plot.YLabel("Retention Time");
        FullXRangeProvider = () => (-0.5, replicateCount - 0.5);
        ShowPlot();
    }

    // The bars of each series in legend order, a point a replicate at its peak's time, or the lines of one value
    protected override IList<GraphCurveInfo> DescribeCurves()
    {
        if (_series.Count == 0)
            return base.DescribeCurves();
        return _series.Select(series => new GraphCurveInfo
        {
            Label = series.Label,
            X = Enumerable.Range(0, series.Ranges.Count).Select(i => (double)i).ToList(),
            Y = series.Ranges.Select(range => range?.RetentionTime ?? double.NaN).ToList(),
        }).ToList();
    }

    /// <summary>
    /// One value of each peak, a line for each transition across the replicates, with the spread of a
    /// group's replicates or in place of them their variation, as Skyline draws a single value.
    /// </summary>
    private void DrawValues(ReplicateRetentionTimes retentionTimes, int selectedReplicate, ReplicateGrouping? grouping)
    {
        var value = Value;
        _valueTitle = value.ToLocalizedString();
        var values = retentionTimes.Series.Select(s => new ReplicateSeries(s.Label, s.Color, s.IdentityPath, s.IsSelected,
            s.Ranges.Select(range => range == null ? (double?)null : GetValue(range, value)))).ToList();
        _replicateNames = retentionTimes.ReplicateNames;
        if (grouping != null)
        {
            _replicateNames = grouping.Names;
            selectedReplicate = grouping.GroupOf(selectedReplicate);
            if (grouping.GroupBy != null && Settings.Default.ShowPeptideCV)
            {
                bool asDecimal = Settings.Default.PeakDecimalCv;
                values = values.Select(s => grouping.GroupCv(s, asDecimal)).ToList();
                _valueTitle = string.Format(asDecimal ? "{0} CV" : "{0} CV (%)", _valueTitle);
            }
            else
            {
                values = values.Select(grouping.Group).ToList();
            }
        }
        _values = values;
        var plot = BeginPlot();
        int replicateCount = _replicateNames.Count;
        ShadePosition(plot, selectedReplicate, replicateCount);
        foreach (var oneSeries in values)
        {
            var points = Enumerable.Range(0, replicateCount).Where(i => oneSeries.Values[i].HasValue).ToList();
            var color = Color.FromColor(oneSeries.Color);
            var xs = points.Select(i => (double)i).ToArray();
            var ys = points.Select(i => oneSeries.Values[i]!.Value).ToArray();
            var line = plot.Add.Scatter(xs, ys, color);
            line.LineWidth = oneSeries.IsSelected ? 3 : 2;
            line.MarkerSize = 6;
            line.LegendText = oneSeries.Label;
            if (oneSeries.Errors != null)
            {
                var errors = plot.Add.ErrorBar(xs, ys, points.Select(i => oneSeries.Errors[i] ?? 0).ToArray());
                errors.Color = Colors.Black;
            }
        }
        if (Settings.Default.ShowRetentionTimesLegend && !retentionTimes.ShowsPeptides)
            ShowLegendAbove(plot);
        else
            plot.HideLegend();
        SetReplicateTicks(plot, _replicateNames, grouping);
        plot.YLabel(_valueTitle);
        // Widths and variations start at zero, which the fit to the lines includes with a line there,
        // times where the peaks are
        if (value != RTPeptideValue.Retention || grouping?.GroupBy != null && Settings.Default.ShowPeptideCV)
        {
            plot.Add.HorizontalLine(0, 1, Colors.Black);
            plot.Axes.Margins(bottom: 0);
        }
        FullXRangeProvider = () => (-0.5, replicateCount - 0.5);
        ShowPlot();
    }

    private static double GetValue(RetentionTimeRange range, RTPeptideValue value)
    {
        switch (value)
        {
            case RTPeptideValue.FWHM:
                return range.Fwhm;
            case RTPeptideValue.FWB:
                return range.End - range.Start;
            default:
                return range.RetentionTime;
        }
    }

    protected override void WriteData(TextWriter writer)
    {
        if (_values.Count > 0)
        {
            WriteValues(writer);
            return;
        }
        if (_series.Count == 0)
            return;
        writer.WriteLine("Replicate\tSeries\tRetention Time\tStart\tEnd\tFWHM");
        for (int iReplicate = 0; iReplicate < _replicateNames.Count; iReplicate++)
        {
            foreach (var oneSeries in _series)
            {
                var range = oneSeries.Ranges[iReplicate];
                if (range == null)
                    continue;
                writer.WriteLine(string.Join("\t", _replicateNames[iReplicate], oneSeries.Label,
                    Format(range.RetentionTime), Format(range.Start), Format(range.End), Format(range.Fwhm)));
            }
        }
    }

    private void WriteValues(TextWriter writer)
    {
        bool hasErrors = _values.Any(s => s.Errors != null);
        writer.WriteLine("Replicate\tSeries\t" + _valueTitle + (hasErrors ? "\tSD" : string.Empty));
        for (int iReplicate = 0; iReplicate < _replicateNames.Count; iReplicate++)
        {
            foreach (var oneSeries in _values)
            {
                var value = oneSeries.Values[iReplicate];
                if (!value.HasValue)
                    continue;
                string line = string.Join("\t", _replicateNames[iReplicate], oneSeries.Label, Format(value.Value));
                if (hasErrors)
                    line += "\t" + (oneSeries.Errors?[iReplicate] is double error ? Format(error) : string.Empty);
                writer.WriteLine(line);
            }
        }
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        if (_document == null)
            return;
        var valueMenu = new MenuItem { Header = "Value" };
        valueMenu.Items.Add(ValueItem("All", RTPeptideValue.All));
        valueMenu.Items.Add(ValueItem("Retention Time", RTPeptideValue.Retention));
        valueMenu.Items.Add(ValueItem("FWHM", RTPeptideValue.FWHM));
        valueMenu.Items.Add(ValueItem("FWB", RTPeptideValue.FWB));
        options.Add(valueMenu);
        options.Add(TransitionsMenu(_document));
        // The variation of a single value, not of the whole peak
        AddReplicateOptions(options, _document, Value != RTPeptideValue.All);
        options.Add(OptionItem("Legend", Settings.Default.ShowRetentionTimesLegend,
            value => Settings.Default.ShowRetentionTimesLegend = value));
    }

    private MenuItem ValueItem(string header, RTPeptideValue value) =>
        ChoiceItem(header, Value == value, () => Settings.Default.RTPeptideValue = value.ToString());

    private static string Format(double value) => value.ToString(CultureInfo.CurrentCulture);
}

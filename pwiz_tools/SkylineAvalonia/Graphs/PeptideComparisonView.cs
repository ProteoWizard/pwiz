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
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;
using AvaloniaColors = Avalonia.Media.Colors;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// The Peptide Comparison graphs: for each peptide and charge in the document, a bar per isotope
/// label type with its value in the replicate chosen in the toolbar, the selected peptide shaded.
/// A click on a peptide selects it.
/// </summary>
internal abstract class PeptideComparisonView : GraphView
{
    // The width of a peptide's bars, of the space between peptides
    protected const double BAR_GROUP_WIDTH = 0.8;

    protected PeptideComparison? Comparison { get; private set; }

    /// <summary>The series the graph draws, of those the comparison holds.</summary>
    protected IReadOnlyList<PeptideSeries> ShownSeries =>
        Comparison?.Series.Where(ShowsSeries).ToList() ?? (IReadOnlyList<PeptideSeries>)Array.Empty<PeptideSeries>();

    protected virtual bool ShowsSeries(PeptideSeries series) => true;

    /// <summary>As SummaryPeptideGraphPane's MaxValueSetting: the top of the value axis, or 0 for its own.</summary>
    protected virtual double MaxValueSetting => 0;

    /// <summary>As SummaryPeptideGraphPane's MinValueSetting: the bottom of the value axis, or 0 for its own.</summary>
    protected virtual double MinValueSetting => 0;

    /// <summary>As SummaryPeptideGraphPane's MaxCVSetting: the top of the axis of CVs, or 0 for its own.</summary>
    protected virtual double MaxCvSetting => 0;

    /// <summary>Whether the graph shows CVs in place of values.</summary>
    protected virtual bool ShowsCv => false;

    protected override object? SettingsKey => (FontSizeSetting, MaxValueSetting, MinValueSetting, MaxCvSetting);

    /// <summary>How the comparison normalizes its areas; only a graph of areas needs any.</summary>
    protected virtual NormalizeOption AreaNormalizeOption => NormalizeOption.NONE;

    // The persisted names of the WinForms SummaryPeptideOrder and AreaScope values, which all the
    // Peptide Comparison graphs share
    private static readonly (string Name, PeptideOrder Order, string Caption)[] ORDERS =
    {
        ("document", PeptideOrder.Document, "Document"),
        ("time", PeptideOrder.Time, "Retention Time"),
        ("area", PeptideOrder.Area, "Peak Area"),
        ("mass_error", PeptideOrder.MassError, "Mass Error"),
    };
    private const string SCOPE_PROTEIN = "protein";
    private const string SCOPE_DOCUMENT = "document";

    private static PeptideOrder Order =>
        ORDERS.FirstOrDefault(order => order.Name == Settings.Default.AreaPeptideOrderEnum).Order;
    private static bool ProteinOnly => Settings.Default.PeakAreaScope == SCOPE_PROTEIN;

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, state.Selection.FirstOrDefault()?.ToString(), state.ReplicateIndex, Order, ProteinOnly, ReplicateDisplay);

    protected override void Offer(LiveReportState state)
    {
        Comparison = new PeptideComparison(state.Document)
        {
            NormalizeOption = AreaNormalizeOption,
            Order = Order,
            ProteinOnly = ProteinOnly,
            Replicates = ReplicateDisplay == REPLICATES_SINGLE ? PeptideReplicates.Single
                : ReplicateDisplay == REPLICATES_BEST ? PeptideReplicates.Best : PeptideReplicates.All,
        };
        Comparison.Calculate(state.ReplicateIndex, state.Selection.FirstOrDefault());
        if (Comparison.Status == PeptideComparison.GraphStatus.NoResults)
        {
            ShowMessage("The document has no results.");
            return;
        }

        var plot = BeginPlot();
        int count = Comparison.Positions.Count;
        ShadePosition(plot, Comparison.SelectedIndex, count);
        var series = ShownSeries;
        double barWidth = series.Count == 0 ? BAR_GROUP_WIDTH : BAR_GROUP_WIDTH / series.Count;
        for (int iSeries = 0; iSeries < series.Count; iSeries++)
        {
            var positions = Enumerable.Range(0, count)
                .Select(i => i - BAR_GROUP_WIDTH / 2 + (iSeries + 0.5) * barWidth).ToList();
            AddSeries(plot, series[iSeries], positions, barWidth);
        }
        // As Skyline's, a legend only to tell several series apart
        if (series.Count > 1)
        {
            foreach (var oneSeries in series)
                plot.Legend.ManualItems.Add(new LegendItem { LabelText = oneSeries.Label, FillColor = Color.FromColor(oneSeries.Color) });
            plot.ShowLegend(Alignment.UpperRight);
        }

        SetTargetTicks(plot, Comparison.Positions.Select(p => p.Label).ToList(),
                       Comparison.Positions.Select(p => p.PeptidePath).ToList());
        plot.XLabel("Peptide");
        plot.YLabel(YAxisTitle);
        FinishValueAxis(plot);
        FullXRangeProvider = () => (-0.5, count - 0.5);
        // As SummaryPeptideGraphPane: the axis limits the graph's properties set
        if (ShowsCv)
        {
            YAxisMax = MaxCvSetting != 0 ? MaxCvSetting : null;
        }
        else
        {
            YAxisMax = MaxValueSetting != 0 ? MaxValueSetting : null;
            YAxisMin = MinValueSetting != 0 ? MinValueSetting : null;
        }
        ShowPlot();
    }

    protected abstract string YAxisTitle { get; }

    protected override void AddOptions(IList<MenuItem> options)
    {
        var order = new MenuItem { Header = "Order" };
        foreach (var (name, value, caption) in ORDERS)
            order.Items.Add(ChoiceItem(caption, Order == value, () => Settings.Default.AreaPeptideOrderEnum = name));
        options.Add(order);
        var scope = new MenuItem { Header = "Scope" };
        scope.Items.Add(ChoiceItem("Document", !ProteinOnly, () => Settings.Default.PeakAreaScope = SCOPE_DOCUMENT));
        scope.Items.Add(ChoiceItem("Protein", ProteinOnly, () => Settings.Default.PeakAreaScope = SCOPE_PROTEIN));
        options.Add(scope);
        options.Add(ReplicatesMenu());
    }

    /// <summary>Starts the value axis at zero, for values that are never negative.</summary>
    protected virtual void FinishValueAxis(Plot plot)
    {
        plot.Axes.Margins(bottom: 0);
    }

    /// <summary>Draws a series' values at these positions along the X axis, one per peptide.</summary>
    protected abstract void AddSeries(Plot plot, PeptideSeries series, IReadOnlyList<double> positions, double barWidth);

    protected static string Format(double? value) => value?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
}

/// <summary>A peptide comparison of a bar per peptide, of one value of each series.</summary>
internal abstract class PeptideBarView : PeptideComparisonView
{
    protected abstract IReadOnlyList<double?> GetValues(PeptideSeries series);

    /// <summary>The standard deviation of each value, drawn as an error bar, or null for none.</summary>
    protected virtual IReadOnlyList<double?>? GetErrors(PeptideSeries series) => null;

    /// <summary>Whether the values are drawn on a log axis.</summary>
    protected virtual bool LogScale => false;

    /// <summary>What the graph says instead when no peptide has a value.</summary>
    protected abstract string NoValuesMessage { get; }

    protected override void Offer(LiveReportState state)
    {
        base.Offer(state);
        if (Comparison?.Status == PeptideComparison.GraphStatus.Ok &&
            ShownSeries.All(series => GetValues(series).All(value => !value.HasValue)))
        {
            ShowMessage(NoValuesMessage);
        }
    }

    protected override void AddSeries(Plot plot, PeptideSeries series, IReadOnlyList<double> positions, double barWidth)
    {
        var values = GetValues(series);
        var errors = GetErrors(series);
        bool logScale = LogScale;
        // Every series' bars start at the same place, below the smallest value of any
        double logBase = logScale && Comparison != null ? LogBase(ShownSeries.SelectMany(GetValues)) : 0;
        var bars = new List<Bar>();
        for (int i = 0; i < positions.Count; i++)
        {
            double? value = values[i];
            if (!value.HasValue || logScale && value.Value <= 0)
                continue;
            bars.Add(new Bar
            {
                Position = positions[i],
                ValueBase = logBase,
                Value = logScale ? Math.Log10(value.Value) : value.Value,
                Size = barWidth,
                FillColor = Color.FromColor(series.Color),
                LineWidth = 0,
                // The spread is left off a log scale, where it means nothing
                Error = logScale ? 0 : errors?[i] ?? 0,
                ErrorSize = 0.5,
            });
        }
        plot.Add.Plottable(new BarsPlot(bars));
    }

    protected override void FinishValueAxis(Plot plot)
    {
        if (LogScale)
            SetLogValueAxis(plot, YAxisTitle);
        else
            base.FinishValueAxis(plot);
    }

    protected override void WriteData(TextWriter writer)
    {
        if (Comparison?.Status != PeptideComparison.GraphStatus.Ok)
            return;
        var withErrors = ShownSeries.Where(s => GetErrors(s) != null).ToList();
        writer.WriteLine(string.Join("\t", new[] { "Peptide" }.Concat(ShownSeries.Select(s => s.Label))
                                         .Concat(withErrors.Select(s => s.Label + " Std Dev"))));
        for (int i = 0; i < Comparison.Positions.Count; i++)
        {
            var values = ShownSeries.Select(s => Format(GetValues(s)[i]));
            var errors = withErrors.Select(s => Format(GetErrors(s)![i]));
            writer.WriteLine(string.Join("\t", new[] { Comparison.Positions[i].Label }.Concat(values).Concat(errors)));
        }
    }
}

/// <summary>View > Peak Areas > Peptide Comparison: each peptide's total peak area in the replicate.</summary>
internal sealed class PeakAreaPeptideView : PeptideBarView
{
    private static bool ShowCv => Settings.Default.ShowPeptideCV;

    protected override bool ShowsCv => ShowCv;

    protected override float FontSizeSetting => Settings.Default.AreaFontSize;

    protected override double MaxValueSetting => Settings.Default.PeakAreaMaxArea;

    protected override Window CreatePropertiesDlg() => new AreaChartPropertyDlg();

    protected override double MaxCvSetting => Settings.Default.PeakAreaMaxCv;

    protected override string YAxisTitle
    {
        get
        {
            string title = Comparison?.AreaTitle ?? "Peak Area";
            if (!ShowCv)
                return title;
            return string.Format(Settings.Default.PeakDecimalCv ? "{0} CV" : "{0} CV (%)", title);
        }
    }

    // CV Values shows each area's variation, its standard deviation over its mean, in place of it
    protected override IReadOnlyList<double?> GetValues(PeptideSeries series)
    {
        if (!ShowCv)
            return series.Areas;
        double scale = Settings.Default.PeakDecimalCv ? 1 : 100;
        return series.Areas.Select((area, i) => series.AreaErrors[i] / area * scale).ToList();
    }

    protected override IReadOnlyList<double?>? GetErrors(PeptideSeries series) => ShowCv ? null : series.AreaErrors;

    // As when every ratio needs a label type no peptide has a peak of
    protected override string NoValuesMessage => "No peptide has a value to show in the replicate.";

    protected override bool ShowsSeries(PeptideSeries series) => !series.IsRatioStandard;

    protected override NormalizeOption AreaNormalizeOption => Settings.Default.AreaNormalizeOption;

    protected override bool LogScale => Settings.Default.AreaLogScale;

    protected override object OfferKey(LiveReportState state) =>
        (base.OfferKey(state), Settings.Default.AreaLogScale, Settings.Default.AreaNormalizeOption.PersistedName,
         ShowCv, Settings.Default.PeakDecimalCv);

    protected override void AddOptions(IList<MenuItem> options)
    {
        base.AddOptions(options);
        if (Comparison != null)
            options.Add(NormalizedToMenu(Comparison.Document, false));
        options.Add(OptionItem("CV Values", ShowCv, value => Settings.Default.ShowPeptideCV = value));
        options.Add(OptionItem("Log Scale", Settings.Default.AreaLogScale, value => Settings.Default.AreaLogScale = value));
    }
}

/// <summary>
/// View > Mass Errors > Peptide Comparison: each peptide's mean mass error in ppm in the
/// replicate, above or below zero.
/// </summary>
internal sealed class MassErrorPeptideView : PeptideBarView
{
    protected override string YAxisTitle => "Mass Error (ppm)";

    // As MassErrorPeptideGraphPane: the axis limits and text size of Mass Error Graph Properties
    protected override float FontSizeSetting => Settings.Default.AreaFontSize;

    protected override double MinValueSetting => Settings.Default.MinMassError;

    protected override double MaxValueSetting => Settings.Default.MaxMassError;

    protected override Window CreatePropertiesDlg() => new MassErrorChartPropertyDlg();

    protected override IReadOnlyList<double?> GetValues(PeptideSeries series) => series.MassErrors;

    protected override IReadOnlyList<double?>? GetErrors(PeptideSeries series) => series.MassErrorErrors;

    // Mass errors are measured only from full-scan data, never from SRM
    protected override string NoValuesMessage => "No mass errors were measured in the replicate.";

    protected override void FinishValueAxis(Plot plot)
    {
        plot.Add.HorizontalLine(0, 1, Colors.Black);
    }
}

/// <summary>
/// View > Retention Times > Peptide Comparison: each peptide's peak in the replicate, a bar from
/// where it starts to where it ends, a black line across it at the apex and one up and down it for
/// the width at half maximum.
/// </summary>
internal sealed class RetentionTimePeptideView : PeptideComparisonView
{
    protected override string YAxisTitle => "Retention Time";

    protected override float FontSizeSetting => Settings.Default.AreaFontSize;

    protected override double MaxValueSetting => Settings.Default.PeakTimeMax;

    protected override double MinValueSetting => Settings.Default.PeakTimeMin;

    protected override Window CreatePropertiesDlg() => new RTChartPropertyDlg();

    protected override double MaxCvSetting => Settings.Default.PeakTimeMaxCv;

    protected override void AddSeries(Plot plot, PeptideSeries series, IReadOnlyList<double> positions, double barWidth)
    {
        var bars = new List<Bar>();
        var marks = new List<GraphAnnotation>();
        for (int i = 0; i < positions.Count; i++)
        {
            var range = series.RetentionTimes[i];
            if (range == null)
                continue;
            double position = positions[i];
            bars.Add(new Bar
            {
                Position = position,
                ValueBase = range.Start,
                Value = range.End,
                Size = barWidth,
                FillColor = Color.FromColor(series.Color),
                LineWidth = 0,
            });
            marks.Add(new GraphLine(position - barWidth / 2, range.RetentionTime, position + barWidth / 2, range.RetentionTime,
                                    CoordinateFrame.Data, AvaloniaColors.Black));
            if (range.Fwhm > 0)
            {
                marks.Add(new GraphLine(position, range.RetentionTime - range.Fwhm / 2, position, range.RetentionTime + range.Fwhm / 2,
                                        CoordinateFrame.Data, AvaloniaColors.Black));
            }
        }
        plot.Add.Plottable(new BarsPlot(bars));
        plot.Add.Plottable(new AnnotationPlot(marks));
    }

    protected override void WriteData(TextWriter writer)
    {
        if (Comparison?.Status != PeptideComparison.GraphStatus.Ok)
            return;
        writer.WriteLine("Peptide\tSeries\tRetention Time\tStart\tEnd\tFWHM");
        for (int i = 0; i < Comparison.Positions.Count; i++)
        {
            foreach (var oneSeries in Comparison.Series)
            {
                var range = oneSeries.RetentionTimes[i];
                if (range == null)
                    continue;
                writer.WriteLine(string.Join("\t", Comparison.Positions[i].Label, oneSeries.Label,
                    Format(range.RetentionTime), Format(range.Start), Format(range.End), Format(range.Fwhm)));
            }
        }
    }
}

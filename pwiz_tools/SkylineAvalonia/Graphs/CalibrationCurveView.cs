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
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;
using AvaloniaColor = Avalonia.Media.Color;
using AvaloniaColors = Avalonia.Media.Colors;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Calibration Curve: the selected peptide's normalized area in each replicate against its
/// concentration, a marker shape per sample type, hollow when left out of the fit, with the fitted
/// curve, the lines that place the chosen replicate on it, and the equation in the corner. A click on
/// a point chooses its replicate.
/// </summary>
internal sealed class CalibrationCurveView : GraphView
{
    private const string FORM_TITLE = "Calibration Curve";
    private const float POINT_SIZE = 7;
    private const float SELECTED_POINT_SIZE = 13;
    // How near a click must be to a point, in pixels, to choose its replicate
    private const double CLICK_PIXELS = 8;
    // The room beside the points at either end of the X axis, as a fraction of their range
    private const double X_MARGIN = 0.03;
    // The longest line of the message above the graph, in characters
    private const int MESSAGE_LINE_LENGTH = 70;
    private static readonly AvaloniaColor SELECTION_LINE_COLOR = AvaloniaColor.FromArgb(128, 255, 0, 0);

    private static readonly Dictionary<SampleType, (MarkerShape Filled, MarkerShape Hollow)> MARKER_SHAPES = new()
    {
        { SampleType.UNKNOWN, (MarkerShape.Eks, MarkerShape.OpenCircle) },
        { SampleType.STANDARD, (MarkerShape.FilledSquare, MarkerShape.OpenSquare) },
        { SampleType.QC, (MarkerShape.FilledDiamond, MarkerShape.OpenDiamond) },
        { SampleType.SOLVENT, (MarkerShape.FilledCircle, MarkerShape.OpenCircle) },
        { SampleType.BLANK, (MarkerShape.FilledTriangleUp, MarkerShape.OpenTriangleUp) },
        { SampleType.DOUBLE_BLANK, (MarkerShape.FilledTriangleDown, MarkerShape.OpenTriangleDown) },
    };

    private CalibrationGraphData? _data;
    private IReadOnlyList<string> _replicateNames = Array.Empty<string>();
    private LiveReportState? _state;

    public CalibrationCurveView()
    {
        Clicked += (_, e) => ChooseNearestPoint(e);
    }

    protected override float FontSizeSetting => Settings.Default.CalibrationCurveOptions.FontSize;

    protected override Window CreatePropertiesDlg() => new CalibrationCurveOptionsDlg();

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, state.Selection.FirstOrDefault()?.ToString(), state.ReplicateIndex,
         Settings.Default.CalibrationCurveOptions);

    protected override void Offer(LiveReportState state)
    {
        _state = state;
        _data = CalibrationGraphData.Create(state.Document, state.Selection.FirstOrDefault(), state.ReplicateIndex,
                                            Settings.Default.CalibrationCurveOptions);
        _replicateNames = state.Document.Settings.MeasuredResults?.Chromatograms.Select(c => c.Name).ToList()
                          ?? (IReadOnlyList<string>)Array.Empty<string>();
        if (_data.Error != null)
        {
            SetTitle(FORM_TITLE);
            ShowMessage(_data.Error);
            return;
        }
        SetTitle(FORM_TITLE + ": " + _data.Title);
        Draw(_data);
    }

    // Where a value is drawn along an axis: its log on a log axis, as Skyline draws them
    private double X(double x) => _data?.LogXAxis == true ? Math.Log10(x) : x;
    private double Y(double y) => _data?.LogYAxis == true ? Math.Log10(y) : y;

    // A log axis has no place for a value of zero or less
    private bool Shown(double x, double y) =>
        (_data?.LogXAxis != true || x > 0) && (_data?.LogYAxis != true || y > 0);

    private void Draw(CalibrationGraphData data)
    {
        var plot = BeginPlot();
        // The selection's lines go behind the curve and points, as Skyline draws them
        plot.Add.Plottable(new AnnotationPlot(data.SelectionLines.Where(line => Shown(line.X1, line.Y1) && Shown(line.X2, line.Y2)).Select(line =>
            new GraphLine(X(line.X1), Y(line.Y1), X(line.X2), Y(line.Y2), CoordinateFrame.Data, SELECTION_LINE_COLOR, 2))));
        var annotations = new List<GraphAnnotation>();

        if (data.CurvePoints.Count > 0)
        {
            var curvePoints = data.CurvePoints.Where(p => Shown(p.X, p.Y)).ToList();
            var curve = plot.Add.ScatterLine(curvePoints.Select(p => X(p.X)).ToArray(),
                                             curvePoints.Select(p => Y(p.Y)).ToArray(), Colors.Gray);
            curve.LineWidth = Settings.Default.CalibrationCurveOptions.LineWidth;
            curve.LegendText = "Calibration Curve";
        }
        foreach (var series in data.Series)
        {
            var shapes = MARKER_SHAPES[series.SampleType];
            var points = series.Points.Where(p => Shown(p.X, p.Y)).ToList();
            var scatter = plot.Add.ScatterPoints(points.Select(p => X(p.X)).ToArray(), points.Select(p => Y(p.Y)).ToArray(),
                                                 Color.FromColor(series.Color));
            scatter.MarkerShape = series.IsExcluded ? shapes.Hollow : shapes.Filled;
            scatter.MarkerSize = POINT_SIZE;
            if (series.Label != null)
                scatter.LegendText = series.Label;
        }
        if (data.SelectedPoint is { } selected && Shown(selected.X, selected.Y))
        {
            var mark = plot.Add.ScatterPoints(new double[] { X(selected.X) }, new double[] { Y(selected.Y) }, Colors.Red);
            mark.MarkerShape = MarkerShape.OpenCircle;
            mark.MarkerSize = SELECTED_POINT_SIZE;
            mark.MarkerLineWidth = 2;
        }
        AddLimit(plot, data.LimitOfDetection, data, "Limit of Detection", LinePattern.Dotted);
        AddLimit(plot, data.LimitOfQuantification, data, "Lower Limit of Quantification", LinePattern.Dashed);

        if (data.LabelLines.Count > 0)
        {
            annotations.Add(new GraphText(string.Join("\n", data.LabelLines), 0.01, 0.01, CoordinateFrame.Fraction,
                                          AvaloniaColors.Black, AnchorX: TextAnchorX.Left, AnchorY: TextAnchorY.Top));
        }
        plot.Add.Plottable(new AnnotationPlot(annotations));

        plot.Title(WrapWords(data.Message ?? string.Empty, MESSAGE_LINE_LENGTH));
        plot.XLabel(data.XAxisTitle);
        plot.YLabel(data.YAxisTitle);
        if (data.LogXAxis)
            plot.Axes.Bottom.TickGenerator = LogTicks();
        if (data.LogYAxis)
            plot.Axes.Left.TickGenerator = LogTicks();
        // Opaque, so the lines behind it do not show through
        plot.Legend.BackgroundColor = Colors.White;
        if (Settings.Default.CalibrationCurveOptions.ShowLegend)
            plot.ShowLegend(Alignment.LowerRight);
        else
            plot.HideLegend();
        var xs = data.Series.SelectMany(s => s.Points).Where(p => Shown(p.X, p.Y)).Select(p => X(p.X))
            .Concat(data.CurvePoints.Where(p => Shown(p.X, p.Y)).Select(p => X(p.X))).ToList();
        if (xs.Count > 0)
        {
            double margin = Math.Max((xs.Max() - xs.Min()) * X_MARGIN, double.Epsilon);
            double xMin = xs.Min() - margin, xMax = xs.Max() + margin;
            FullXRangeProvider = () => (xMin, xMax);
        }
        else
        {
            FullXRangeProvider = null;
        }
        ShowPlot();
    }

    private void AddLimit(Plot plot, double? limit, CalibrationGraphData data, string label, LinePattern pattern)
    {
        if (!limit.HasValue || data.MinY > data.MaxY || !Shown(limit.Value, data.MinY))
            return;
        var line = plot.Add.ScatterLine(new[] { X(limit.Value), X(limit.Value) }, new[] { Y(data.MinY), Y(data.MaxY) }, Colors.Black);
        line.LinePattern = pattern;
        line.LineWidth = Settings.Default.CalibrationCurveOptions.LineWidth;
        line.LegendText = label;
    }

    private void ChooseNearestPoint(PlotClickedEventArgs e)
    {
        if (_data == null || e.UnitsPerPixelX <= 0 || e.UnitsPerPixelY <= 0)
            return;
        var nearest = _data.Series.SelectMany(s => s.Points).Where(point => Shown(point.X, point.Y))
            .Select(point => (point, Distance: Math.Sqrt(Square((X(point.X) - e.X) / e.UnitsPerPixelX) +
                                                         Square((Y(point.Y) - e.Y) / e.UnitsPerPixelY))))
            .OrderBy(candidate => candidate.Distance)
            .FirstOrDefault();
        if (nearest.point != null && nearest.Distance <= CLICK_PIXELS)
            ChooseReplicate(nearest.point.CalibrationPoint.ReplicateIndex);
    }

    private static double Square(double value) => value * value;

    protected override void AddOptions(IList<MenuItem> options)
    {
        // As CalibrationGraphControl.MakeExcludeStandardMenuItem, for the replicate chosen
        if (_state is { } state &&
            CalibrationExclusion.Create(state.Document, state.Selection.FirstOrDefault(), state.ReplicateIndex) is { } exclusion)
        {
            var exclude = new MenuItem { Header = exclusion.MenuItemText };
            exclude.Click += (_, _) => state.DataSchema.SkylineWindow.ModifyDocument(exclusion.MenuItemText,
                exclusion.ChangeDocument, exclusion.CreateEntry);
            options.Add(exclude);
        }
        var current = Settings.Default.CalibrationCurveOptions;
        options.Add(OptionItem("Single Batch", current.SingleBatch, value => SetOptions(current.ChangeSingleBatch(value))));
        options.Add(OptionItem("Show Legend", current.ShowLegend, value => SetOptions(current.ChangeShowLegend(value))));
        options.Add(OptionItem("Show Selection", current.ShowSelection, value => SetOptions(current.ChangeShowSelection(value))));
        options.Add(OptionItem("Show Figures of Merit", current.ShowFiguresOfMerit,
                               value => SetOptions(current.ChangeShowFiguresOfMerit(value))));
        options.Add(OptionItem("Log X Axis", current.LogXAxis, value => SetOptions(current.ChangeLogXAxis(value))));
        options.Add(OptionItem("Log Y Axis", current.LogYAxis, value => SetOptions(current.ChangeLogYAxis(value))));
    }

    /// <summary>Ticks for values drawn as their logs: one at each power of ten, labelled with the value.</summary>
    private static ScottPlot.TickGenerators.NumericAutomatic LogTicks() => new()
    {
        MinorTickGenerator = new ScottPlot.TickGenerators.LogMinorTickGenerator(),
        IntegerTicksOnly = true,
        LabelFormatter = log => Math.Pow(10, log).ToString("0.###E0", CultureInfo.CurrentCulture),
    };

    private static void SetOptions(CalibrationCurveOptions options) => Settings.Default.CalibrationCurveOptions = options;

    // Breaks text into lines of at most this many characters, between words
    private static string WrapWords(string text, int lineLength)
    {
        var lines = new List<string>();
        string line = string.Empty;
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > lineLength)
            {
                lines.Add(line);
                line = word;
            }
            else
            {
                line = line.Length == 0 ? word : line + " " + word;
            }
        }
        if (line.Length > 0)
            lines.Add(line);
        return string.Join("\n", lines);
    }

    protected override void WriteData(TextWriter writer)
    {
        if (_data == null || _data.Error != null)
            return;
        writer.WriteLine(string.Join("\t", "Replicate", "Sample Type", "Excluded", _data.XAxisTitle, _data.YAxisTitle));
        foreach (var series in _data.Series)
        {
            foreach (var point in series.Points)
            {
                int replicateIndex = point.CalibrationPoint.ReplicateIndex;
                string replicate = replicateIndex < _replicateNames.Count ? _replicateNames[replicateIndex] : string.Empty;
                writer.WriteLine(string.Join("\t", replicate, series.SampleType,
                    series.IsExcluded ? "True" : "False",
                    point.X.ToString(CultureInfo.CurrentCulture), point.Y.ToString(CultureInfo.CurrentCulture)));
            }
        }
    }
}

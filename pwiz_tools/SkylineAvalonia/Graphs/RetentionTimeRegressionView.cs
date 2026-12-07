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
using pwiz.Common.SystemUtil.Caching;
using Pwiz.Graph;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;
using AvaloniaColors = Avalonia.Media.Colors;
using DataPoint = pwiz.Skyline.Model.RetentionTimes.RetentionTimeRegressionGraphData.DataPoint;
using RegressionSnapshot = pwiz.Skyline.Model.RetentionTimes.RetentionTimeRegressionGraphData.RegressionSnapshot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Retention Times > Regression > Score To Run: each peptide's measured retention time in the
/// chosen replicate against its score from the retention time calculator, with the regression line
/// through them and, when refinement leaves some out, the outliers and the line before refinement.
/// The selected peptide is red; a click on a point selects its peptide.
/// </summary>
internal sealed class RetentionTimeRegressionView : GraphView
{
    // Skyline's colors for this graph
    private static readonly Color COLOR_REFINED = Colors.DarkBlue;
    private static readonly Color COLOR_OUTLIERS = Colors.BlueViolet;
    private static readonly Color COLOR_LINE_REFINED = Colors.Black;
    private static readonly Color COLOR_LINE_ALL = Colors.BlueViolet;
    private static readonly Color COLOR_LINE_PREDICT = Colors.DarkGray;
    private static readonly Color COLOR_SELECTED = Colors.Red;
    private const float POINT_SIZE = 6;
    private const float SELECTED_POINT_SIZE = 9;
    // How near a click must be to a point, in pixels, to choose its peptide
    private const double CLICK_PIXELS = 8;
    // The room beside the points at either end of the X axis, as a fraction of their range
    private const double X_MARGIN = 0.03;

    private RetentionTimeRegressionSettings? _settings;
    private RegressionSnapshot? _snapshot;
    private string _xAxisTitle = string.Empty;
    private string _yAxisTitle = string.Empty;

    public RetentionTimeRegressionView()
    {
        Clicked += (_, e) => ChooseNearestPoint(e);
    }

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, state.Selection.FirstOrDefault()?.ToString(), state.ReplicateIndex,
         Settings.Default.RTPointsType, Settings.Default.RTRegressionMethod, Settings.Default.RTRefinePeptides,
         Settings.Default.RTResidualRThreshold, Settings.Default.RTPredictorVisible, Settings.Default.RtCalculatorOption);

    protected override void Offer(LiveReportState state)
    {
        _snapshot = null;
        var measuredResults = state.Document.Settings.MeasuredResults;
        if (measuredResults == null || state.ReplicateIndex < 0 || state.ReplicateIndex >= measuredResults.Chromatograms.Count)
        {
            ShowMessage("The document has no results.");
            return;
        }
        _settings = CreateSettings(state.Document, state.ReplicateIndex);
        _snapshot = RetentionTimeRegressionGraphData.ComputeSnapshot(_settings,
            new ProductionMonitor(CancellationToken.None, _ => { }));
        if (_snapshot.AllPoints.Count == 0)
        {
            ShowMessage("No peptides have both a score and a measured retention time.");
            return;
        }
        _xAxisTitle = _settings.CalculatorName?.AxisTitle
                      ?? (_snapshot.Calculator != null
                          ? new AlignmentTarget.Irt(_snapshot.Calculator).GetAxisTitle(RTPeptideValue.Retention)
                          : string.Empty);
        _yAxisTitle = "Measured Time (" + measuredResults.Chromatograms[state.ReplicateIndex].Name + ")";
        Draw(_snapshot, _settings, state.Selection.FirstOrDefault());
    }

    // The settings Skyline's graph uses for a single replicate, as the user last chose them
    private static RetentionTimeRegressionSettings CreateSettings(SrmDocument document, int replicateIndex)
    {
        var pointsType = Helpers.ParseEnum(Settings.Default.RTPointsType, PointsTypeRT.targets);
        if (pointsType == PointsTypeRT.standards && !document.GetRetentionTimeStandards().Any())
            pointsType = PointsTypeRT.targets;
        if (pointsType == PointsTypeRT.decoys && !document.Molecules.Any(peptide => peptide.IsDecoy))
            pointsType = PointsTypeRT.targets;
        var regressionMethod = Helpers.ParseEnum(Settings.Default.RTRegressionMethod, RegressionMethodRT.linear);
        bool canRefine = regressionMethod == RegressionMethodRT.linear || regressionMethod == RegressionMethodRT.log;
        return new RetentionTimeRegressionSettings(document, replicateIndex, -1, false,
            Settings.Default.RTResidualRThreshold, Settings.Default.RTRefinePeptides && canRefine, pointsType,
            regressionMethod, Settings.Default.RtCalculatorOption, false);
    }

    private void Draw(RegressionSnapshot snapshot, RetentionTimeRegressionSettings settings, IdentityPath? selectedPath)
    {
        var plot = BeginPlot();
        bool hasOutliers = snapshot.Outliers.Count > 0;
        if (hasOutliers)
        {
            AddRegressionLine(plot, snapshot.StatisticsRefined, snapshot.RegressionAll, "Regression Refined", COLOR_LINE_REFINED);
            AddRegressionLine(plot, snapshot.StatisticsAll, snapshot.RegressionAll, "Regression", COLOR_LINE_ALL);
        }
        else
        {
            AddRegressionLine(plot, snapshot.StatisticsAll, snapshot.RegressionAll,
                settings.Refine ? "Regression Refined" : "Regression", COLOR_LINE_REFINED);
        }
        if (snapshot.RegressionPredict != null && Settings.Default.RTPredictorVisible)
            AddRegressionLine(plot, snapshot.StatisticsPredict, snapshot.RegressionAll, "Predictor", COLOR_LINE_PREDICT);

        string pointsLabel = Helpers.PeptideToMoleculeTextMapper.Translate(settings.Refine ? "Peptides Refined" : "Peptides",
                                                                           settings.Document.DocumentType);
        AddPoints(plot, snapshot.RefinedPoints, pointsLabel, COLOR_REFINED, POINT_SIZE);
        if (hasOutliers)
            AddPoints(plot, snapshot.Outliers, "Outliers", COLOR_OUTLIERS, POINT_SIZE);
        var selected = snapshot.AllPoints.FirstOrDefault(point => Equals(point.IdentityPath, selectedPath));
        if (selected != null)
            AddPoints(plot, new[] { selected }, null, COLOR_SELECTED, SELECTED_POINT_SIZE);

        var regression = snapshot.RegressionRefined ?? snapshot.RegressionAll;
        var statistics = snapshot.StatisticsRefined ?? snapshot.StatisticsAll;
        string description = regression?.Conversion != null && statistics != null
            ? regression.Conversion.GetRegressionDescription(statistics.R, regression.TimeWindow)
            : "slope = ?, intercept = ?\nwindow = ?\nr = ?";
        plot.Add.Plottable(new AnnotationPlot(new GraphAnnotation[]
        {
            new GraphText(description, 0.02, 0.02, CoordinateFrame.Fraction, AvaloniaColors.Black,
                          AnchorX: TextAnchorX.Left, AnchorY: TextAnchorY.Top),
        }));

        plot.ShowLegend(Alignment.LowerRight);
        plot.XLabel(_xAxisTitle);
        plot.YLabel(_yAxisTitle);
        var xs = snapshot.AllPoints.Select(GetX).ToList();
        double margin = (xs.Max() - xs.Min()) * X_MARGIN;
        double xMin = xs.Min() - margin, xMax = xs.Max() + margin;
        FullXRangeProvider = () => (xMin, xMax);
        ShowPlot();
    }

    private static void AddRegressionLine(Plot plot, RetentionTimeStatistics? statistics, RetentionTimeRegression? regression,
                                          string label, Color color)
    {
        if (statistics == null || regression == null)
            return;
        regression.Conversion.GetCurve(statistics, out double[] xs, out double[] ys);
        if (xs.Length == 0)
            return;
        var line = plot.Add.ScatterLine(xs, ys, color);
        line.LegendText = label;
        line.LineWidth = 1;
        var ends = plot.Add.ScatterPoints(new[] { xs[0], xs[^1] }, new[] { ys[0], ys[^1] }, color);
        ends.MarkerShape = MarkerShape.FilledSquare;
        ends.MarkerSize = POINT_SIZE;
    }

    private void AddPoints(Plot plot, IReadOnlyCollection<DataPoint> points, string? label, Color color, float size)
    {
        if (points.Count == 0)
            return;
        var scatter = plot.Add.ScatterPoints(points.Select(GetX).ToArray(), points.Select(GetY).ToArray(), color);
        scatter.MarkerShape = MarkerShape.FilledDiamond;
        scatter.MarkerSize = size;
        if (label != null)
            scatter.LegendText = label;
    }

    private double GetX(DataPoint point) => point.X ?? _snapshot?.Calculator?.UnknownScore ?? 0;

    private double GetY(DataPoint point) => point.Y ?? _snapshot?.Calculator?.UnknownScore ?? 0;

    private void ChooseNearestPoint(PlotClickedEventArgs e)
    {
        if (_snapshot == null || e.UnitsPerPixelX <= 0 || e.UnitsPerPixelY <= 0)
            return;
        var nearest = _snapshot.AllPoints
            .Select(point => (point, Distance: Math.Sqrt(Square((GetX(point) - e.X) / e.UnitsPerPixelX) +
                                                         Square((GetY(point) - e.Y) / e.UnitsPerPixelY))))
            .OrderBy(candidate => candidate.Distance)
            .FirstOrDefault();
        if (nearest.point != null && nearest.Distance <= CLICK_PIXELS)
            ChooseTarget(nearest.point.IdentityPath);
    }

    private static double Square(double value) => value * value;

    protected override void AddOptions(IList<MenuItem> options)
    {
        options.Add(OptionItem("Refine", Settings.Default.RTRefinePeptides, value => Settings.Default.RTRefinePeptides = value));
        options.Add(OptionItem("Show Predictor", Settings.Default.RTPredictorVisible,
                               value => Settings.Default.RTPredictorVisible = value));
    }

    protected override void WriteData(TextWriter writer)
    {
        if (_snapshot == null)
            return;
        var outliers = new HashSet<IdentityPath>(_snapshot.Outliers.Select(point => point.IdentityPath));
        writer.WriteLine(string.Join("\t", "Peptide", _xAxisTitle, _yAxisTitle, "Outlier"));
        foreach (var point in _snapshot.AllPoints)
        {
            writer.WriteLine(string.Join("\t", point.ModifiedTarget.DisplayName,
                GetX(point).ToString(CultureInfo.CurrentCulture), GetY(point).ToString(CultureInfo.CurrentCulture),
                outliers.Contains(point.IdentityPath) ? "True" : "False"));
        }
    }
}

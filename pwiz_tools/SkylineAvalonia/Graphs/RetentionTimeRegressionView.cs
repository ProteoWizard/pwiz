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
using pwiz.Common.SystemUtil;
using pwiz.Common.SystemUtil.Caching;
using Pwiz.Graph;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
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
/// The selected peptide is red; a click on a point selects its peptide. Run To Run puts the measured
/// times of an origin replicate, chosen from the context menu, along the X axis in place of the scores.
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

    // Run To Run puts another replicate's times along the X axis, not the calculator's scores
    private readonly bool _runToRun;
    // The replicate along the X axis of Run To Run, chosen from the context menu
    private int _originIndex;
    private IReadOnlyList<string> _replicateNames = Array.Empty<string>();

    public RetentionTimeRegressionView(bool runToRun = false)
    {
        _runToRun = runToRun;
        Clicked += (_, e) => ChooseNearestPoint(e);
    }

    // The plot types of Skyline's PlotTypeRT, as Settings.Default.RTPlotType holds them
    private const string PLOT_CORRELATION = "correlation";
    private const string PLOT_RESIDUALS = "residuals";

    private LiveReportState? _state;

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, state.Selection.FirstOrDefault()?.ToString(), state.ReplicateIndex,
         Settings.Default.RTPointsType, Settings.Default.RTRegressionMethod, Settings.Default.RTRefinePeptides,
         Settings.Default.RTResidualRThreshold, Settings.Default.RTPredictorVisible, Settings.Default.RtCalculatorOption, _originIndex,
         Settings.Default.RTPlotType);

    /// <summary>
    /// The regression the residuals are measured from, as RTLinearRegressionGraphPane's ResidualsRegression: the
    /// predictor's, else the refined one, else the one through all the points, whichever first has a conversion.
    /// Null when the graph shows the measured times themselves.
    /// </summary>
    private IRegressionFunction? ResidualsConversion
    {
        get
        {
            if (!Equals(Settings.Default.RTPlotType, PLOT_RESIDUALS) || _snapshot == null)
                return null;
            if (_snapshot.RegressionPredict?.Conversion != null)
                return _snapshot.ConversionPredict ?? _snapshot.RegressionPredict.Conversion;
            return _snapshot.RegressionRefined?.Conversion ?? _snapshot.RegressionAll?.Conversion;
        }
    }

    protected override void Offer(LiveReportState state)
    {
        _state = state;
        _snapshot = null;
        var measuredResults = state.Document.Settings.MeasuredResults;
        if (measuredResults == null || state.ReplicateIndex < 0 || state.ReplicateIndex >= measuredResults.Chromatograms.Count)
        {
            ShowMessage("The document has no results.");
            return;
        }
        _replicateNames = measuredResults.Chromatograms.Select(chrom => chrom.Name).ToList();
        if (_originIndex >= _replicateNames.Count)
            _originIndex = 0;
        _settings = CreateSettings(state.Document, state.ReplicateIndex, _runToRun ? _originIndex : -1);
        if (InitializeCalculators(_settings))
            _settings = CreateSettings(state.Document, state.ReplicateIndex, _runToRun ? _originIndex : -1);
        _snapshot = RetentionTimeRegressionGraphData.ComputeSnapshot(_settings,
            new ProductionMonitor(CancellationToken.None, _ => { }));
        if (_snapshot.AllPoints.Count == 0)
        {
            ShowMessage("No peptides have both a score and a measured retention time.");
            return;
        }
        _xAxisTitle = _runToRun
            ? "Measured Time (" + _replicateNames[_originIndex] + ")"
            : _settings.CalculatorName?.AxisTitle
                      ?? (_snapshot.Calculator != null
                          ? new AlignmentTarget.Irt(_snapshot.Calculator).GetAxisTitle(RTPeptideValue.Retention)
                          : string.Empty);
        _yAxisTitle = ResidualsConversion != null
            ? "Time from Regression (" + measuredResults.Chromatograms[state.ReplicateIndex].Name + ")"
            : "Measured Time (" + measuredResults.Chromatograms[state.ReplicateIndex].Name + ")";
        Draw(_snapshot, _settings, state.Selection.FirstOrDefault());
    }

    /// <summary>
    /// As RTLinearRegressionGraphPane's RtScoreInitializer: loads the iRT databases of the calculators in the
    /// list the graph scores against that are not loaded yet, and puts them in the list loaded, so that a
    /// calculator chosen from the Calculator menu can be plotted. True when the list changed. A calculator
    /// that fails to load is left as it is, unusable, as Skyline leaves it.
    /// </summary>
    private static bool InitializeCalculators(RetentionTimeRegressionSettings settings)
    {
        if (settings.CalculatorName != null && settings.CalculatorName is not RtCalculatorOption.Irt)
            return false;
        var settingsList = Settings.Default.RTScoreCalculatorList;
        bool anyChanges = false;
        foreach (var calculator in settings.GetCalculators().Where(calc => !calc.IsUsable).ToList())
        {
            RetentionScoreCalculatorSpec? initialized;
            try
            {
                initialized = calculator.Initialize(new SilentProgressMonitor());
            }
            catch (Exception)
            {
                continue;
            }
            if (initialized != null && settingsList.Contains(calculator))
            {
                settingsList = settingsList.ChangeValue(initialized);
                anyChanges = true;
            }
        }
        if (anyChanges)
            Settings.Default.RTScoreCalculatorList = settingsList;
        return anyChanges;
    }

    // The settings Skyline's graph uses for a single replicate, as the user last chose them
    private static RetentionTimeRegressionSettings CreateSettings(SrmDocument document, int replicateIndex, int originIndex)
    {
        var pointsType = Helpers.ParseEnum(Settings.Default.RTPointsType, PointsTypeRT.targets);
        if (pointsType == PointsTypeRT.standards && !document.GetRetentionTimeStandards().Any())
            pointsType = PointsTypeRT.targets;
        if (pointsType == PointsTypeRT.decoys && !document.Molecules.Any(peptide => peptide.IsDecoy))
            pointsType = PointsTypeRT.targets;
        if (pointsType == PointsTypeRT.targets_fdr && !HasQValues(document))
            pointsType = PointsTypeRT.targets;
        var regressionMethod = Helpers.ParseEnum(Settings.Default.RTRegressionMethod, RegressionMethodRT.linear);
        return new RetentionTimeRegressionSettings(document, replicateIndex, originIndex, false,
            Settings.Default.RTResidualRThreshold, Settings.Default.RTRefinePeptides && CanRefine(regressionMethod), pointsType,
            regressionMethod, Settings.Default.RtCalculatorOption, originIndex >= 0);
    }

    private static bool HasQValues(SrmDocument document) =>
        document.Settings.HasResults && document.Settings.PeptideSettings.Integration.PeakScoringModel.IsTrained;

    // As RTGraphController.CanDoRefinementForRegressionMethod
    private static bool CanRefine(RegressionMethodRT regressionMethod) =>
        regressionMethod is RegressionMethodRT.linear or RegressionMethodRT.log;

    private void Draw(RegressionSnapshot snapshot, RetentionTimeRegressionSettings settings, IdentityPath? selectedPath)
    {
        var plot = BeginPlot();
        bool hasOutliers = snapshot.Outliers.Count > 0;
        if (ResidualsConversion != null)
        {
            // As RTLinearRegressionGraphPane.GraphResiduals: the line the residuals are measured from lies along zero
            var xs0 = snapshot.AllPoints.Select(GetX).ToList();
            var zero = plot.Add.ScatterLine(new[] { xs0.Min(), xs0.Max() }, new[] { 0.0, 0.0 }, COLOR_LINE_REFINED);
            zero.LineWidth = 1;
        }
        else if (hasOutliers)
        {
            AddRegressionLine(plot, snapshot.StatisticsRefined, snapshot.RegressionAll, "Regression Refined", COLOR_LINE_REFINED);
            AddRegressionLine(plot, snapshot.StatisticsAll, snapshot.RegressionAll, "Regression", COLOR_LINE_ALL);
        }
        else
        {
            AddRegressionLine(plot, snapshot.StatisticsAll, snapshot.RegressionAll,
                settings.Refine ? "Regression Refined" : "Regression", COLOR_LINE_REFINED);
        }
        if (snapshot.RegressionPredict != null && Settings.Default.RTPredictorVisible && ResidualsConversion == null)
            AddRegressionLine(plot, snapshot.StatisticsPredict, snapshot.RegressionAll, "Predictor", COLOR_LINE_PREDICT);

        string pointsLabel = Helpers.PeptideToMoleculeTextMapper.Translate(settings.Refine ? "Peptides Refined" : "Peptides",
                                                                           settings.Document.DocumentType);
        AddPoints(plot, snapshot.RefinedPoints, pointsLabel, COLOR_REFINED, POINT_SIZE);
        if (hasOutliers)
            AddPoints(plot, snapshot.Outliers, "Outliers", COLOR_OUTLIERS, POINT_SIZE);
        // A precursor or transition selected picks out its peptide's point
        var selected = snapshot.AllPoints.FirstOrDefault(point => IsAtOrUnder(selectedPath, point.IdentityPath));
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
        // A peptide without a measured time may be placed below zero, which is out of sight
        YAxisMin = ResidualsConversion == null ? 0 : null;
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
        // A point without both a score and a time has no residual
        if (ResidualsConversion != null)
            points = points.Where(point => point.X.HasValue && point.Y.HasValue).ToList();
        if (points.Count == 0)
            return;
        var scatter = plot.Add.ScatterPoints(points.Select(GetX).ToArray(), points.Select(GetY).ToArray(), color);
        scatter.MarkerShape = MarkerShape.FilledDiamond;
        scatter.MarkerSize = size;
        if (label != null)
            scatter.LegendText = label;
    }

    private double GetX(DataPoint point) => point.X ?? _snapshot?.Calculator?.UnknownScore ?? 0;

    // As GraphData.GetYCorrelation and GetYResidual
    private double GetY(DataPoint point)
    {
        if (ResidualsConversion is { } conversion && point.X.HasValue && point.Y.HasValue)
            return Math.Round(point.Y.Value - conversion.GetY(point.X.Value), 6);
        return point.Y ?? _snapshot?.Calculator?.UnknownScore ?? 0;
    }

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

    private static bool IsAtOrUnder(IdentityPath? path, IdentityPath ancestor) =>
        path != null && path.Length >= ancestor.Length && Equals(path.GetPathTo(ancestor.Length - 1), ancestor);

    protected override void AddOptions(IList<MenuItem> options)
    {
        var plotType = new MenuItem { Header = "Plot" };
        plotType.Items.Add(ChoiceItem("Correlation", !Equals(Settings.Default.RTPlotType, PLOT_RESIDUALS),
                                      () => Settings.Default.RTPlotType = PLOT_CORRELATION));
        plotType.Items.Add(ChoiceItem("Residuals", Equals(Settings.Default.RTPlotType, PLOT_RESIDUALS),
                                      () => Settings.Default.RTPlotType = PLOT_RESIDUALS));
        options.Add(plotType);
        if (CreatePointsMenu() is { } points)
            options.Add(points);
        var setThreshold = new MenuItem { Header = "Set Threshold..." };
        setThreshold.Click += (_, _) => ShowRegressionRTThresholdDlg();
        options.Add(setThreshold);
        var regressionMethod = Helpers.ParseEnum(Settings.Default.RTRegressionMethod, RegressionMethodRT.linear);
        var regressionMethods = new MenuItem { Header = "Regression Method" };
        foreach (var (header, method) in new[]
                 {
                     ("Linear Regression", RegressionMethodRT.linear),
                     ("Kernel Density Estimation", RegressionMethodRT.kde),
                     ("Logarithmic Regression", RegressionMethodRT.log),
                     ("Loess", RegressionMethodRT.loess)
                 })
        {
            regressionMethods.Items.Add(ChoiceItem(header, method == regressionMethod,
                () => Settings.Default.RTRegressionMethod = method.ToString()));
        }
        options.Add(regressionMethods);
        var createRegression = new MenuItem { Header = "Create Regression...", IsEnabled = _snapshot != null && !_runToRun };
        createRegression.Click += (_, _) => CreateRegression();
        options.Add(createRegression);
        if (!_runToRun)
            options.Add(CreateCalculatorMenu());
        // As RetentionTimesContextMenu: Remove Outliers shows when the regression leaves points out
        if (!_runToRun && _snapshot is { Outliers.Count: > 0 })
        {
            var removeOutliers = new MenuItem { Header = "Remove Outliers" };
            removeOutliers.Click += (_, _) => RemoveOutliers();
            options.Add(removeOutliers);
        }
        var refine = OptionItem("Refine", Settings.Default.RTRefinePeptides, value => Settings.Default.RTRefinePeptides = value);
        refine.IsEnabled = CanRefine(regressionMethod);
        options.Add(refine);
        options.Add(OptionItem("Show Predictor", Settings.Default.RTPredictorVisible,
                               value => Settings.Default.RTPredictorVisible = value));
        if (_runToRun && _replicateNames.Count > 0)
        {
            var origin = new MenuItem { Header = "Origin" };
            for (int i = 0; i < _replicateNames.Count; i++)
            {
                int index = i;
                origin.Items.Add(ChoiceItem(_replicateNames[i], i == _originIndex, () => _originIndex = index));
            }
            options.Add(origin);
        }
    }

    /// <summary>
    /// Remove Outliers, as SkylineWindow.RemoveRTOutliers: the peptides the regression leaves out deleted from the document.
    /// </summary>
    private void RemoveOutliers()
    {
        if (_state is not { } state || _snapshot is not { } snapshot)
            return;
        var outlierPaths = snapshot.Outliers.Select(point => point.IdentityPath).ToList();
        var outlierIds = new HashSet<int>(outlierPaths.Select(path => path.Child.GlobalIndex));
        state.DataSchema.SkylineWindow.ModifyDocument("Remove retention time outliers",
            doc => (SrmDocument)doc.RemoveAll(outlierIds),
            docPair => pwiz.Skyline.Model.AuditLog.AuditLogEntry.CreateCountChangeEntry(
                pwiz.Skyline.Model.AuditLog.MessageType.removed_rt_outlier, pwiz.Skyline.Model.AuditLog.MessageType.removed_rt_outliers,
                docPair.OldDocumentType, outlierPaths,
                path => pwiz.Skyline.Model.AuditLog.MessageArgs.Create(pwiz.Skyline.Model.AuditLog.AuditLogEntry.GetNodeName(docPair.OldDoc, docPair.OldDoc.FindNode(path))),
                null));
    }

    /// <summary>
    /// Points, as RetentionTimesContextMenu's: which peptides the regression is of, the targets, the iRT
    /// standards or the decoys, offered when the document has standards or decoys, or the targets detected at 1% FDR
    /// in the replicate, offered when it has a trained peak scoring model.
    /// </summary>
    private MenuItem? CreatePointsMenu()
    {
        if (_state?.Document is not { } document)
            return null;
        bool hasStandards = document.GetRetentionTimeStandards().Any();
        bool hasDecoys = document.Molecules.Any(peptide => peptide.IsDecoy);
        bool hasQValues = HasQValues(document);
        if (!hasStandards && !hasDecoys && !hasQValues)
            return null;
        var pointsType = Helpers.ParseEnum(Settings.Default.RTPointsType, PointsTypeRT.targets);
        var points = new MenuItem { Header = "Points" };
        points.Items.Add(PointsItem("Targets", PointsTypeRT.targets, pointsType));
        if (hasQValues)
            points.Items.Add(PointsItem("Targets at 1% FDR", PointsTypeRT.targets_fdr, pointsType));
        if (hasStandards)
            points.Items.Add(PointsItem("Standards", PointsTypeRT.standards, pointsType));
        if (hasDecoys)
            points.Items.Add(PointsItem("Decoys", PointsTypeRT.decoys, pointsType));
        return points;
    }

    private MenuItem PointsItem(string header, PointsTypeRT pointsType, PointsTypeRT chosen) =>
        ChoiceItem(header, pointsType == chosen, () => Settings.Default.RTPointsType = pointsType.ToString());

    /// <summary>
    /// Calculator, as RetentionTimesContextMenu.SetupCalculatorChooser: the calculators the document can plot
    /// against, and Auto, which picks the best of them.
    /// </summary>
    private MenuItem CreateCalculatorMenu()
    {
        var calculator = new MenuItem { Header = "Calculator" };
        var chosen = Settings.Default.RtCalculatorOption;
        if (_state?.Document is { } document)
        {
            foreach (var option in RtCalculatorOption.GetOptions(document))
                calculator.Items.Add(ChoiceItem(option.DisplayName, Equals(option, chosen), () => Settings.Default.RtCalculatorOption = option));
        }
        calculator.Items.Add(ChoiceItem("Auto", string.IsNullOrEmpty(Settings.Default.RTCalculatorName),
            () => Settings.Default.RtCalculatorOption = new RtCalculatorOption.Irt(string.Empty)));
        calculator.Items.Add(new Separator());
        var add = new MenuItem { Header = "Add..." };
        add.Click += (_, _) => EditCalculator(null);
        calculator.Items.Add(add);
        // As RetentionTimesContextMenu: Edit Current shows only for a calculator of the regression the user can edit
        if ((_snapshot?.RegressionRefined ?? _snapshot?.RegressionAll)?.Calculator is RCalcIrt current)
        {
            var editCurrent = new MenuItem { Header = "Edit Current..." };
            editCurrent.Click += (_, _) => EditCalculator(current);
            calculator.Items.Add(editCurrent);
        }
        return calculator;
    }

    /// <summary>
    /// Calculator > Add and Edit Current, as RetentionTimesContextMenu.addCalculatorContextMenuItem_Click and
    /// SkylineWindow.ShowEditCalculatorDlg: an iRT calculator added to the user's, or the regression's edited, and
    /// the document's predictor given the edited one when it used the calculator before.
    /// </summary>
    private void EditCalculator(RCalcIrt? calcOld)
    {
        if (_state is not { } state || OwnerWindow is not { } owner)
            return;
        var list = Settings.Default.RTScoreCalculatorList;
        var existing = list.Where(calc => !Equals(calc.Name, calcOld?.Name)).ToList();
        new SettingsUI.EditIrtCalcDlg(state.Document, calcOld, existing).ShowDialog<RCalcIrt?>(owner).ContinueWith(task =>
        {
            if (task.Result is not { } calcNew || Equals(calcNew, calcOld))
                return;
            Settings.Default.RTScoreCalculatorList = Settings.Default.RTScoreCalculatorList.ChangeValue(calcNew);
            if (calcOld == null)
                return;
            state.DataSchema.SkylineWindow.ModifyDocument(string.Format(CultureInfo.CurrentCulture, "Update {0} calculator", calcNew.Name),
                doc =>
                {
                    var regressionDoc = doc.Settings.PeptideSettings.Prediction.RetentionTime;
                    if (regressionDoc == null || !Equals(calcOld.Name, regressionDoc.Calculator.Name) || Equals(calcNew, regressionDoc.Calculator))
                        return doc;
                    return doc.ChangeSettings(doc.Settings.ChangePeptidePrediction(predict =>
                        predict.ChangeRetentionTime(predict.RetentionTime.ChangeCalculator(calcNew))));
                },
                pwiz.Skyline.Model.AuditLog.AuditLogEntry.SettingsLogFunction);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Set Threshold, as SkylineWindow.ShowRegressionRTThresholdDlg: the least r of the refined regression.</summary>
    private void ShowRegressionRTThresholdDlg()
    {
        if (OwnerWindow is not { } owner)
            return;
        new EditUI.RegressionRTThresholdDlg(Settings.Default.RTResidualRThreshold).ShowDialog<double?>(owner).ContinueWith(task =>
        {
            if (task.Result is not { } threshold)
                return;
            Settings.Default.RTResidualRThreshold = threshold;
            OnOptionsChanged();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Create Regression, as SkylineWindow.CreateRegression: the refined regression, named for the document,
    /// edited and then added to the user's regressions and made the document's retention time predictor.
    /// </summary>
    private void CreateRegression()
    {
        if (_snapshot == null || _state is not { } state || OwnerWindow is not { } owner)
            return;
        var regression = (_settings?.Refine == true ? _snapshot.RegressionRefined : null) ?? _snapshot.RegressionAll;
        if (regression == null)
            return;
        var window = state.DataSchema.SkylineWindow;
        var existingNames = Settings.Default.RetentionTimeList.Select(item => item.Name).ToList();
        string name = Path.GetFileNameWithoutExtension(window.DocumentFilePath) ?? "Regression";
        if (existingNames.Contains(name))
        {
            int i = 2;
            while (existingNames.Contains(name + i))
                i++;
            name += i;
        }
        regression = (RetentionTimeRegression)regression.ChangeName(name);
        new SettingsUI.EditRTDlg(state.Document, regression, existingNames).ShowDialog<RetentionTimeRegression?>(owner).ContinueWith(task =>
        {
            if (task.Result is not { } edited)
                return;
            Settings.Default.RetentionTimeList = Settings.Default.RetentionTimeList.ChangeAdd(edited);
            window.ModifyDocument("Set regression " + edited.Name,
                doc => doc.ChangeSettings(doc.Settings.ChangePeptidePrediction(p => p.ChangeRetentionTime(edited))),
                pwiz.Skyline.Model.AuditLog.AuditLogEntry.SettingsLogFunction);
        }, TaskScheduler.FromCurrentSynchronizationContext());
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

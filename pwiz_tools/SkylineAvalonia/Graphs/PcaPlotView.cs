/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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

using Avalonia.Controls;
using Avalonia.Threading;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Clustering;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Databinding.Clustering;
using pwiz.Skyline.Model.Databinding;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// The principal component analysis plot of a grid's rows, as PcaPlot: the rows clustered as the heat map clusters
/// them, then analyzed on the rows or on a group of pivoted columns, the data set chosen above the plot with the two
/// components its axes show. A point's first header value picks its symbol and its second its color. It follows the
/// grid, and a click on a point selects its target and replicate.
/// </summary>
internal sealed class PcaPlotView : DockPanel, ILiveReport, IGraphHost, IDisposable
{
    private static readonly MarkerShape[] MARKER_SHAPES =
    {
        MarkerShape.FilledSquare, MarkerShape.FilledDiamond, MarkerShape.FilledTriangleUp, MarkerShape.FilledCircle,
        MarkerShape.Eks, MarkerShape.Cross, MarkerShape.Asterisk, MarkerShape.FilledTriangleDown,
        MarkerShape.HorizontalBar, MarkerShape.VerticalBar,
    };
    private const double CLICK_RADIUS = 6;
    private const Avalonia.Layout.VerticalAlignment CENTER = Avalonia.Layout.VerticalAlignment.Center;

    private readonly ReportGridView _grid;
    private readonly ComboBox _dataSets = new() { MinWidth = 160, VerticalAlignment = CENTER };
    private readonly NumericUpDown _xAxis = NewComponentBox();
    private readonly NumericUpDown _yAxis = NewComponentBox();
    private readonly PcaGraph _graph;
    private bool _inUpdateControls;
    private PcaChoice _choice = PcaChoice.EMPTY;
    private PcaPlotData? _data;
    private CancellationTokenSource? _calculating;
    private LiveReportState? _state;
    private int _rowsVersion;
    private int _resultsVersion = -1;
    private readonly List<PcaPlotData.Point> _points = new();

    public PcaPlotView(ReportGridView grid)
    {
        _grid = grid;
        _graph = new PcaGraph(this);
        var toolbar = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Margin = new Avalonia.Thickness(4, 2) };
        toolbar.Children.Add(new TextBlock { Text = "Dataset:", VerticalAlignment = CENTER });
        toolbar.Children.Add(_dataSets);
        toolbar.Children.Add(new TextBlock { Text = "X-Axis", VerticalAlignment = CENTER, Margin = new Avalonia.Thickness(8, 0, 0, 0) });
        toolbar.Children.Add(_xAxis);
        toolbar.Children.Add(new TextBlock { Text = "Y-Axis", VerticalAlignment = CENTER, Margin = new Avalonia.Thickness(8, 0, 0, 0) });
        toolbar.Children.Add(_yAxis);
        SetDock(toolbar, Avalonia.Controls.Dock.Top);
        Children.Add(toolbar);
        Children.Add(_graph);

        _dataSets.SelectionChanged += (_, _) =>
        {
            if (!_inUpdateControls && _dataSets.SelectedIndex >= 0)
                Choice = Choice.ChangeDataSetIndex(_dataSets.SelectedIndex);
        };
        _xAxis.ValueChanged += (_, e) =>
        {
            if (!_inUpdateControls && e.NewValue.HasValue)
                Choice = Choice.ChangeXComponent((int)e.NewValue.Value - 1);
        };
        _yAxis.ValueChanged += (_, e) =>
        {
            if (!_inUpdateControls && e.NewValue.HasValue)
                Choice = Choice.ChangeYComponent((int)e.NewValue.Value - 1);
        };
        _grid.RowsShown += GridRowsShown;
    }

    private static NumericUpDown NewComponentBox() => new()
    {
        Minimum = 1, Maximum = 1, Value = 1, Increment = 1, FormatString = "0", MinWidth = 100,
        VerticalAlignment = CENTER,
    };

    /// <summary>The graph the plot draws in, whose events the window follows as any graph's.</summary>
    public GraphView Graph => _graph;

    /// <summary>The components the axes show and the data set analyzed, which a ".sky.view" keeps for the plot.</summary>
    public PcaChoice Choice
    {
        get => _choice;
        set
        {
            _choice = value;
            UpdateControls();
        }
    }

    /// <summary>The title WinForms' PcaPlot gives the plot of this grid's report.</summary>
    public static string MakeTitle(ReportGridView grid)
    {
        string title = "PCA Plot";
        if (!string.IsNullOrEmpty(grid.DataGridTitle))
            title += ":" + grid.DataGridTitle;
        if (grid.IsSavedReport)
            title += "(" + grid.ReportName + ")";
        return title;
    }

    public void Update(LiveReportState state) => _graph.Update(state);

    public void ShowMessage(string message) => _graph.ShowMessage(message);

    public void Dispose()
    {
        _grid.RowsShown -= GridRowsShown;
        _calculating?.Cancel();
    }

    private void GridRowsShown()
    {
        _rowsVersion++;
        _graph.ShowTitle(MakeTitle(_grid));
        if (_state != null)
            _graph.Update(_state);
    }

    private void Offer(LiveReportState state)
    {
        _state = state;
        _graph.ShowTitle(MakeTitle(_grid));
        if (_resultsVersion != _rowsVersion)
            Calculate();
        else
            UpdateControls();
    }

    /// <summary>Clusters the grid's rows on a thread of its own, as PcaPlot's PcaCalculator.</summary>
    private void Calculate()
    {
        _calculating?.Cancel();
        var reportResults = _grid.Results;
        var dataSchema = _grid.ReportDataSchema;
        if (reportResults == null || dataSchema == null || _grid.IsRunning)
        {
            ShowMessage("Waiting for data...");
            return;
        }
        ShowMessage("Calculating...");
        var cancellation = _calculating = new CancellationTokenSource();
        int version = _rowsVersion;
        var token = cancellation.Token;
        new Thread(() =>
        {
            PcaPlotData? data;
            string? error = null;
            try
            {
                data = CalculateData(token, dataSchema, reportResults);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                data = null;
                error = e.Message;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (token.IsCancellationRequested)
                    return;
                _data = data;
                _resultsVersion = version;
                if (data == null)
                    ShowMessage(error ?? "The report has no numeric values to cluster.");
                else
                    UpdateControls();
            });
        }) { IsBackground = true, Name = "PCA Plot" }.Start();
    }

    private static PcaPlotData? CalculateData(CancellationToken cancellationToken, DataSchema dataSchema, ReportResults reportResults)
    {
        var clusterInput = new ClusterInput(dataSchema, reportResults, ClusteringSpec.DEFAULT, null);
        var clusterResults = clusterInput.GetClusterResultsTuple(new ProgressHandler(cancellationToken));
        if (clusterResults == null)
            return null;
        var colorScheme = ReportColorScheme.FromClusteredResults(cancellationToken, clusterResults.Item2);
        return new PcaPlotData(clusterResults.Item1, colorScheme, dataSchema.DataSchemaLocalizer);
    }

    /// <summary>As PcaPlot.UpdateControls: offers the data sets, chooses the one saved or else the first, and draws.</summary>
    private void UpdateControls()
    {
        bool wasInUpdateControls = _inUpdateControls;
        try
        {
            _inUpdateControls = true;
            var dataSets = _data?.DataSets ?? ImmutableList.Empty<PcaPlotData.DataSet>();
            _dataSets.ItemsSource = dataSets.Select(dataSet => dataSet.Caption).ToList();
            // PcaPlot draws nothing until a data set is chosen; this shows the first
            if (dataSets.Count > 0 && (_choice.DataSetIndex < 0 || _choice.DataSetIndex >= dataSets.Count))
                _choice = _choice.ChangeDataSetIndex(0);
            if (dataSets.Count > 0)
                _dataSets.SelectedIndex = _choice.DataSetIndex;
            Draw();
        }
        finally
        {
            _inUpdateControls = wasInUpdateControls;
        }
    }

    /// <summary>As PcaPlot.UpdateGraph: a curve of points for each set of header values.</summary>
    private void Draw()
    {
        _points.Clear();
        var data = _data;
        if (data == null || _choice.DataSetIndex < 0 || _choice.DataSetIndex >= data.DataSets.Count)
        {
            if (data != null && data.DataSets.Count == 0)
                ShowMessage("The report has no values to analyze.");
            return;
        }
        var dataSet = data.DataSets[_choice.DataSetIndex];
        int dimensionCount = data.GetDimensionCount(dataSet);
        _choice = _choice.ConstrainComponents(dimensionCount);
        var pointGroups = data.GetPoints(dataSet, _choice.XComponent, _choice.YComponent);
        _xAxis.Maximum = _yAxis.Maximum = Math.Max(1, dimensionCount);
        _xAxis.Value = _choice.XComponent + 1;
        _yAxis.Value = _choice.YComponent + 1;

        string title;
        if (dataSet.SeriesGroup == null)
        {
            title = "PCA on rows";
        }
        else
        {
            title = string.Join(" ", dataSet.ValueCaptions);
            var rowHeaderCaptions = data.GetRowHeaderCaptions(_grid.ReportDataSchema?.DataSchemaLocalizer ?? DataSchemaLocalizer.INVARIANT).ToList();
            if (rowHeaderCaptions.Count > 0)
                title += " Across " + string.Join(" ", rowHeaderCaptions);
        }

        const int symbolHeaderLevel = 0;
        const int colorHeaderLevel = 1;
        var symbolObjects = pointGroups.Keys.Where(key => key.Count > symbolHeaderLevel).Select(key => key[symbolHeaderLevel]).ToList();
        symbolObjects.Sort(CollectionUtil.ColumnValueComparer);

        var plot = _graph.StartPlot();
        foreach (var entry in pointGroups)
        {
            var shape = MarkerShape.FilledCircle;
            if (entry.Key.Count > symbolHeaderLevel)
                shape = MARKER_SHAPES[symbolObjects.IndexOf(entry.Key[symbolHeaderLevel]) % MARKER_SHAPES.Length];
            var color = entry.Key.Count > colorHeaderLevel ? Color.FromColor(entry.Key[colorHeaderLevel].Color) : Colors.Black;
            var scatter = plot.Add.ScatterPoints(entry.Value.Select(point => point.X).ToArray(), entry.Value.Select(point => point.Y).ToArray(), color);
            scatter.MarkerShape = shape;
            scatter.MarkerSize = 7;
            scatter.LegendText = string.Join(" ", entry.Key.Select(headerLevel => (headerLevel.Value ?? string.Empty).ToString()));
            _points.AddRange(entry.Value);
        }
        plot.Title(title);
        plot.XLabel(string.Format("Principal Component {0}", _choice.XComponent + 1));
        plot.YLabel(string.Format("Principal Component {0}", _choice.YComponent + 1));
        plot.Legend.BackgroundColor = Colors.White;
        if (pointGroups.Count < 16)
            plot.ShowLegend(Alignment.UpperRight);
        else
            plot.HideLegend();
        _graph.ShowPlot();
    }

    /// <summary>As PcaPlot's MouseDown: a click on a point selects its target and replicate.</summary>
    private void ChooseNearestPoint(double x, double y, double unitsPerPixelX, double unitsPerPixelY)
    {
        if (unitsPerPixelX <= 0 || unitsPerPixelY <= 0 || _state == null)
            return;
        PcaPlotData.Point? nearest = null;
        double nearestDistance = CLICK_RADIUS;
        foreach (var point in _points)
        {
            double dx = (point.X - x) / unitsPerPixelX;
            double dy = (point.Y - y) / unitsPerPixelY;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance <= nearestDistance)
            {
                nearest = point;
                nearestDistance = distance;
            }
        }
        var pointInfo = nearest?.PointInfo;
        if (pointInfo == null)
            return;
        if (pointInfo.IdentityPath != null)
            _graph.ChooseTargetOf(pointInfo.IdentityPath);
        if (pointInfo.ReplicateName != null)
        {
            var names = _state.Document.Settings.MeasuredResults?.Chromatograms.Select(c => c.Name).ToList();
            int index = names?.IndexOf(pointInfo.ReplicateName) ?? -1;
            if (index >= 0)
                _graph.ChooseReplicateOf(index);
        }
    }

    private void WriteData(TextWriter writer)
    {
        writer.WriteLine("Label\tX\tY");
        foreach (var point in _points)
        {
            writer.WriteLine(string.Join("\t", string.Join(" ", point.PointInfo.HeaderLevels.Select(level => level.Value)),
                point.X.ToString(System.Globalization.CultureInfo.InvariantCulture),
                point.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>The plot itself, under the data set and component choices.</summary>
    private sealed class PcaGraph : GraphView
    {
        private readonly PcaPlotView _owner;

        public PcaGraph(PcaPlotView owner)
        {
            _owner = owner;
            Clicked += (_, e) => owner.ChooseNearestPoint(e.X, e.Y, e.UnitsPerPixelX, e.UnitsPerPixelY);
        }

        public void ShowTitle(string title) => SetTitle(title);
        public Plot StartPlot() => BeginPlot();
        public void ChooseTargetOf(pwiz.Skyline.Model.IdentityPath path) => ChooseTarget(path);
        public void ChooseReplicateOf(int replicateIndex) => ChooseReplicate(replicateIndex);

        protected override object OfferKey(LiveReportState state) => (_owner._rowsVersion, _owner._choice);

        protected override void Offer(LiveReportState state) => _owner.Offer(state);

        protected override void WriteData(TextWriter writer) => _owner.WriteData(writer);
    }
}

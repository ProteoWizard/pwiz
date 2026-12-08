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

using Avalonia.Threading;
using Pwiz.Graph;
using pwiz.Common.DataAnalysis.Clustering;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Clustering;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// The heat map of a grid's rows, as HeatMapGraph: the rows clustered as WinForms' ClusterInput clusters them
/// (the grid's numeric columns, pivoted by replicate, the default clustering), a row per grid row and a
/// column per value, each colored by the report's color scheme, the row and column headers on the axes. It
/// follows the grid, and a click on a cell selects its target and replicate. Its title is WinForms':
/// "Heat Map:" and the grid's DataGridId, with the name of a saved report in parentheses.
/// </summary>
internal sealed class HeatMapGraph : GraphView, IDisposable
{
    private readonly ReportGridView _grid;
    private CancellationTokenSource? _calculating;
    private HeatMapResults? _results;
    private LiveReportState? _state;
    private int _rowsVersion;
    private int _resultsVersion = -1;

    public HeatMapGraph(ReportGridView grid)
    {
        _grid = grid;
        _grid.RowsShown += GridRowsShown;
        Clicked += (_, e) => ClickCell(e.X, e.Y);
    }

    /// <summary>The title WinForms' HeatMapGraph gives the heat map of this grid's report.</summary>
    public static string MakeTitle(ReportGridView grid)
    {
        string title = "Heat Map";
        if (!string.IsNullOrEmpty(grid.DataGridTitle))
            title += ":" + grid.DataGridTitle;
        if (grid.IsSavedReport)
            title += "(" + grid.ReportName + ")";
        return title;
    }

    private string MakeTitle() => MakeTitle(_grid);

    public void Dispose()
    {
        _grid.RowsShown -= GridRowsShown;
        _calculating?.Cancel();
    }

    private void GridRowsShown()
    {
        _rowsVersion++;
        SetTitle(MakeTitle());
        if (_state != null)
            Update(_state);
    }

    protected override object OfferKey(LiveReportState state) =>
        (_rowsVersion, state.Selection.FirstOrDefault()?.ToString(), state.ReplicateIndex);

    protected override void Offer(LiveReportState state)
    {
        _state = state;
        SetTitle(MakeTitle());
        if (_resultsVersion != _rowsVersion)
        {
            Calculate();
            return;
        }
        Draw(state);
    }

    /// <summary>Clusters the grid's rows on a thread of its own, as HeatMapGraph's HeatMapCalculator.</summary>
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
        Task.Run(() =>
        {
            HeatMapResults? results;
            string? error = null;
            try
            {
                results = HeatMapResults.Calculate(token, dataSchema, reportResults);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                results = null;
                error = e.Message;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (token.IsCancellationRequested)
                    return;
                _results = results;
                _resultsVersion = version;
                if (results == null)
                    ShowMessage(error ?? "The report has no numeric values to cluster.");
                else if (_state != null)
                    Draw(_state);
            });
        }, token);
    }

    private void Draw(LiveReportState state)
    {
        var results = _results;
        if (results == null)
        {
            ShowMessage("The report has no numeric values to cluster.");
            return;
        }
        var plot = BeginPlot();
        int rowCount = results.RowHeaders.Count;
        var bars = results.Points.Where(point => point.Color.HasValue).Select(point => new Bar
        {
            Position = point.ColumnIndex,
            ValueBase = rowCount - 1 - point.RowIndex - 0.5,
            Value = rowCount - 1 - point.RowIndex + 0.5,
            Size = 1,
            FillColor = Color.FromColor(point.Color!.Value),
            LineWidth = 0,
        }).ToList();
        plot.Add.Plottable(new BarsPlot(bars));

        // The selected target in the chosen replicate is outlined, as HeatMapGraph.UpdateSelection
        var selectedPath = state.Selection.FirstOrDefault();
        var chromatograms = state.Document.Settings.MeasuredResults?.Chromatograms;
        string? selectedReplicate = chromatograms != null && state.ReplicateIndex >= 0 && state.ReplicateIndex < chromatograms.Count
            ? chromatograms[state.ReplicateIndex].Name : null;
        foreach (var point in results.Points.Where(p => Equals(p.IdentityPath, selectedPath) && Equals(p.ReplicateName, selectedReplicate)))
        {
            double y = rowCount - 1 - point.RowIndex;
            var box = plot.Add.Rectangle(point.ColumnIndex - 0.5, point.ColumnIndex + 0.5, y - 0.5, y + 0.5);
            box.FillStyle.Color = Colors.Transparent;
            box.LineStyle.Color = Colors.Black;
            box.LineStyle.Width = 2;
        }

        // A name at each whole number along each axis, the first row at the top
        var columnNames = results.ColumnHeaders;
        plot.Axes.Bottom.TickGenerator = new PositionTickGenerator(columnNames);
        plot.Axes.Bottom.TickLabelStyle.Rotation = -90;
        plot.Axes.Bottom.TickLabelStyle.Alignment = Alignment.MiddleRight;
        plot.Axes.Bottom.MinimumSize = Math.Min(200, (columnNames.Count == 0 ? 0 : columnNames.Max(name => name.Length)) * 7 + 12);
        plot.Axes.Left.TickGenerator = new PositionTickGenerator(results.RowHeaders.Reverse().ToList());
        plot.XLabel(results.ColumnTitle);
        plot.YLabel(results.RowTitle);
        plot.Axes.Margins(0, 0);
        int columnCount = columnNames.Count;
        FullXRangeProvider = () => (-0.5, columnCount - 0.5);
        ShowPlot();
    }

    /// <summary>As HeatMapGraph's Select: a click on a cell selects its target and its replicate.</summary>
    private void ClickCell(double x, double y)
    {
        var results = _results;
        if (results == null || _state == null)
            return;
        int column = (int)Math.Round(x);
        int row = results.RowHeaders.Count - 1 - (int)Math.Round(y);
        var point = results.Points.FirstOrDefault(p => p.ColumnIndex == column && p.RowIndex == row);
        if (point == null)
            return;
        if (point.IdentityPath != null)
            ChooseTarget(point.IdentityPath);
        if (point.ReplicateName != null)
        {
            var names = _state.Document.Settings.MeasuredResults?.Chromatograms.Select(c => c.Name).ToList();
            int index = names?.IndexOf(point.ReplicateName) ?? -1;
            if (index >= 0)
                ChooseReplicate(index);
        }
    }

    protected override void WriteData(TextWriter writer)
    {
        var results = _results;
        if (results == null)
            return;
        writer.WriteLine("Row\tColumn\tColor");
        foreach (var point in results.Points)
        {
            writer.WriteLine(string.Join("\t", results.RowHeaders[point.RowIndex],
                point.ColumnIndex < results.ColumnHeaders.Count ? results.ColumnHeaders[point.ColumnIndex] : string.Empty,
                point.Color.HasValue ? "#" + point.Color.Value.ToArgb().ToString("X8") : string.Empty));
        }
    }

    /// <summary>
    /// What the heat map draws, as WinForms' ClusterGraphResults, made as its ClusterInput.GetClusterGraphResults
    /// makes them, without the dendrograms.
    /// </summary>
    private sealed class HeatMapResults
    {
        public sealed record Point(int RowIndex, int ColumnIndex, System.Drawing.Color? Color, IdentityPath? IdentityPath, string? ReplicateName);

        private HeatMapResults(IReadOnlyList<string> rowHeaders, IReadOnlyList<string> columnHeaders, string rowTitle,
                               string columnTitle, IReadOnlyList<Point> points)
        {
            RowHeaders = rowHeaders;
            ColumnHeaders = columnHeaders;
            RowTitle = rowTitle;
            ColumnTitle = columnTitle;
            Points = points;
        }

        public IReadOnlyList<string> RowHeaders { get; }
        public IReadOnlyList<string> ColumnHeaders { get; }
        public string RowTitle { get; }
        public string ColumnTitle { get; }
        public IReadOnlyList<Point> Points { get; }

        public static HeatMapResults? Calculate(CancellationToken cancellationToken, DataSchema dataSchema, ReportResults reportResults)
        {
            var clusterer = Clusterer.CreateClusterer(cancellationToken, ClusteringSpec.DEFAULT, reportResults);
            if (clusterer == null)
                return null;
            var clusteredResults = clusterer.GetClusteredResults(new ProgressHandler(cancellationToken));
            var colorScheme = ReportColorScheme.FromClusteredResults(cancellationToken, clusteredResults);
            var localizer = dataSchema.DataSchemaLocalizer;

            var columnHeaders = new List<string>();
            var columnSeries = new List<PivotedProperties.Series>();
            var cellLocators = new List<CellLocator>();
            string columnTitle = string.Empty;
            var groups = clusteredResults.PivotedProperties.SeriesGroups;
            foreach (var group in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var groupColumnHeaders = clusteredResults.ClusteredProperties.GetColumnHeaders(group).ToList();
                var groupHeaders = Enumerable.Range(0, group.PivotKeys.Count)
                    .Select(i => group.PivotCaptions[i].GetCaption(localizer)).ToList();
                foreach (var series in group.SeriesList)
                {
                    if (clusteredResults.ClusteredProperties.GetColumnRole(series) is not ClusterRole.Transform)
                        continue;
                    columnSeries.Add(series);
                    columnHeaders.AddRange(groupHeaders);
                    for (int iProperty = 0; iProperty < series.PropertyIndexes.Count; iProperty++)
                    {
                        var headers = groupColumnHeaders.Prepend(series).Select(s => s.PropertyDescriptors[iProperty]).ToList();
                        cellLocators.Add(CellLocator.ForColumn(headers, clusteredResults.ItemProperties));
                    }
                }
                if (groups.Count == 1)
                    columnTitle = string.Join(" ", groupColumnHeaders.Select(series => series.SeriesCaption.GetCaption(localizer)));
            }

            var rowHeaders = new List<string>();
            var points = new List<Point>();
            for (int iRow = 0; iRow < clusteredResults.RowCount; iRow++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var rowItem = clusteredResults.RowItems[iRow];
                var parts = clusteredResults.ClusteredProperties.RowHeaders.Select(header => header.GetValue(rowItem)).ToList();
                rowHeaders.Add(CaptionComponentList.SpaceSeparate(parts).GetCaption(DataSchemaLocalizer.INVARIANT));
                int iCol = 0;
                foreach (var series in columnSeries)
                {
                    foreach (var color in colorScheme.GetSeriesColors(series, rowItem))
                    {
                        var locator = iCol < cellLocators.Count ? cellLocators[iCol] : null;
                        points.Add(new Point(iRow, iCol, color, locator?.GetSkylineDocNode(rowItem)?.IdentityPath,
                                             locator?.GetReplicate(rowItem)?.Name));
                        iCol++;
                    }
                }
            }
            string rowTitle = string.Join(" ", clusteredResults.ClusteredProperties.RowHeaders.Select(header => header.DisplayName));
            return new HeatMapResults(rowHeaders, columnHeaders, rowTitle, columnTitle, points);
        }
    }
}

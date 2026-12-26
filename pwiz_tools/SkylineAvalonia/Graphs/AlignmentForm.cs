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

using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Pwiz.Graph;
using ScottPlot;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.SkylineAvalonia.Controls;
using Color = ScottPlot.Color;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Retention Times > Alignment, as Skyline's AlignmentForm: the linear regressions which map the times
/// peptides were identified at in each run of the document's libraries to their times in the run chosen, and a graph
/// of the regression of the run selected in the list. It follows the document until it is closed.
/// </summary>
internal sealed class AlignmentForm : Window
{
    private const string DESCRIPTION =
        "Skyline uses the retention times of peptide identifications in your spectral libraries in order to be able to " +
        "normalize the times of your replicates. When aligning two replicates, Skyline performs a linear regression on the " +
        "times of the peptides that were found in both replicates. Skyline tries to get a linear regression with a " +
        "correlation coefficient (i.e. \"R\") greater than .99. Skyline will refine the regression by excluding outliers " +
        "until the target correlation is achieved.";
    private const string NUMBER_FORMAT = "0.0000";
    private const float POINT_SIZE = 8;
    // As RTLinearRegressionGraphPane.COLOR_REFINED and COLOR_OUTLIERS
    private static readonly Color COLOR_POINTS = Color.FromColor(System.Drawing.Color.DarkBlue);
    private static readonly Color COLOR_OUTLIERS = Color.FromColor(System.Drawing.Color.BlueViolet);

    private readonly MainWindow _mainWindow;
    private readonly ComboBox _alignAgainst = new() { MinWidth = 260 };
    private readonly TextGrid _grid = new() { Height = 90 };
    private readonly PlotView _graph = new();
    private SrmDocument? _document;
    private IReadOnlyList<RetentionTimeSource> _runs = Array.Empty<RetentionTimeSource>();
    private IList<LibraryRunAlignment> _alignments = Array.Empty<LibraryRunAlignment>();
    private int _selectedRow;
    private bool _showResiduals;
    private bool _updating;
    private int _alignmentVersion;

    public AlignmentForm(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        Title = "Retention Time Alignment";
        Width = 700;
        Height = 560;
        MinWidth = 400;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var description = new TextBlock { Text = DESCRIPTION, TextWrapping = TextWrapping.Wrap };
        var alignAgainst = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8) };
        alignAgainst.Children.Add(new TextBlock
        {
            Text = "Align replicates against:", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        });
        alignAgainst.Children.Add(_alignAgainst);
        var panel = new DockPanel { Margin = new Thickness(10) };
        foreach (Control control in new Control[] { description, alignAgainst, _grid })
        {
            DockPanel.SetDock(control, PanelDock.Top);
            panel.Children.Add(control);
        }
        panel.Children.Add(_graph);
        Content = panel;

        _alignAgainst.SelectionChanged += (_, _) =>
        {
            if (!_updating)
                UpdateRows();
        };
        _grid.CellTapped += (_, row) =>
        {
            _selectedRow = row;
            UpdateGraph();
        };
        _graph.ExtendContextMenu = AddPlotMenu;
        _mainWindow.DocumentShown += UpdateRuns;
        Closed += (_, _) => _mainWindow.DocumentShown -= UpdateRuns;
        if (_mainWindow.Document is { } document)
            UpdateRuns(document);
    }

    /// <summary>True once the regressions to the run chosen have been calculated.</summary>
    public bool IsComplete { get; private set; }

    // The runs change only with the libraries, so most changes of the document leave the form as it is
    private void UpdateRuns(SrmDocument document)
    {
        bool sameTimes = _document != null &&
                         ReferenceEquals(document.Settings.PeptideSettings.Libraries, _document.Settings.PeptideSettings.Libraries);
        _document = document;
        if (sameTimes)
            return;
        var selected = _alignAgainst.SelectedIndex >= 0 ? _runs[_alignAgainst.SelectedIndex].Name : FindRunOfSelectedReplicate(document);
        _runs = LibraryRunAlignment.ListRuns(document.Settings).ToList();
        _updating = true;
        _alignAgainst.ItemsSource = _runs.Select(run => run.Name).ToList();
        _alignAgainst.SelectedIndex = _runs.Count == 0 ? -1 : Math.Max(0, _runs.ToList().FindIndex(run => run.Name == selected));
        _updating = false;
        UpdateRows();
    }

    private string? FindRunOfSelectedReplicate(SrmDocument document)
    {
        var chromatograms = document.Settings.MeasuredResults?.Chromatograms;
        int index = _mainWindow.DocumentWindow.SelectedResultsIndex;
        if (chromatograms == null || index < 0 || index >= chromatograms.Count)
            return null;
        var runs = ResultNameMap.FromNamedElements(LibraryRunAlignment.ListRuns(document.Settings));
        return chromatograms[index].MSDataFileInfos.Select(runs.Find).FirstOrDefault(run => run != null)?.Name;
    }

    private void UpdateRows()
    {
        int version = ++_alignmentVersion;
        IsComplete = false;
        _alignments = Array.Empty<LibraryRunAlignment>();
        _selectedRow = 0;
        ShowRows();
        if (_document is not { } document || _alignAgainst.SelectedIndex < 0)
            return;
        _graph.ShowMessage("Waiting for retention time alignment");
        var target = _runs[_alignAgainst.SelectedIndex];
        Task.Run(() => LibraryRunAlignment.AlignRuns(document.Settings, target)).ContinueWith(task =>
        {
            if (version != _alignmentVersion)
                return;
            _alignments = task.Result;
            IsComplete = true;
            ShowRows();
            UpdateGraph();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ShowRows()
    {
        bool showLibrary = _alignments.Select(alignment => alignment.Library).Distinct().Count() > 1;
        var headers = new List<string>
        {
            "Data File", "Slope", "Intercept", "R", "# Outliers", "Unrefined Slope", "Unrefined Intercept", "Unrefined R", "# Points"
        };
        if (showLibrary)
            headers.Insert(0, "Library");
        _grid.SetRows(headers, _alignments.Select(alignment =>
        {
            var cells = new List<string>
            {
                alignment.DataFile, FormatNumber(alignment.Slope), FormatNumber(alignment.Intercept),
                FormatNumber(alignment.CorrelationCoefficient), alignment.OutlierCount.ToString() ?? string.Empty,
                FormatNumber(alignment.UnrefinedSlope), FormatNumber(alignment.UnrefinedIntercept),
                FormatNumber(alignment.UnrefinedCorrelationCoefficient), alignment.PointCount.ToString() ?? string.Empty
            };
            if (showLibrary)
                cells.Insert(0, alignment.Library);
            return (IReadOnlyList<string>)cells;
        }));
    }

    private static string FormatNumber(double? value) => value?.ToString(NUMBER_FORMAT, CultureInfo.CurrentCulture) ?? string.Empty;

    private void AddPlotMenu(ContextMenu menu)
    {
        var plotType = new MenuItem { Header = "Plot" };
        plotType.Items.Add(PlotTypeItem("Correlation", false));
        plotType.Items.Add(PlotTypeItem("Residuals", true));
        menu.Items.Insert(0, plotType);
        menu.Items.Insert(1, new Separator());
    }

    private MenuItem PlotTypeItem(string header, bool residuals)
    {
        var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, IsChecked = _showResiduals == residuals };
        item.Click += (_, _) =>
        {
            _showResiduals = residuals;
            _graph.ForgetZoom();
            UpdateGraph();
        };
        return item;
    }

    private void UpdateGraph()
    {
        if (_selectedRow >= _alignments.Count)
            return;
        var alignment = _alignments[_selectedRow];
        var times = alignment.AlignedRetentionTimes;
        var points = new List<Coordinates>();
        var outliers = new List<Coordinates>();
        for (int i = 0; i < times.Regression.PeptideTimes.Count; i++)
        {
            var peptideTime = times.Regression.PeptideTimes[i];
            double originalTime = times.OriginalTimes[peptideTime.PeptideSequence].RetentionTime;
            double alignedTime = peptideTime.RetentionTime;
            if (_showResiduals)
                alignedTime = times.Regression.GetRetentionTime(originalTime)!.Value - alignedTime;
            (times.OutlierIndexes.Contains(i) ? outliers : points).Add(new Coordinates(originalTime, alignedTime));
        }

        var plot = _graph.Plot;
        plot.Clear();
        plot.Legend.ManualItems.Clear();
        AddPoints(plot, outliers, "Outliers", COLOR_OUTLIERS);
        AddPoints(plot, points, Helpers.PeptideToMoleculeTextMapper.Translate(outliers.Count > 0 ? "Peptides Refined" : "Peptides",
            _document!.DocumentType), COLOR_POINTS);
        if (points.Count > 0 && !_showResiduals)
        {
            var conversion = (times.RegressionRefined ?? times.Regression).Conversion;
            double xMin = points.Min(point => point.X), xMax = points.Max(point => point.X);
            var line = plot.Add.ScatterLine(new[] { xMin, xMax }, new[] { conversion.GetY(xMin), conversion.GetY(xMax) }, ScottPlot.Colors.Black);
            line.LineWidth = 1;
            line.LegendText = "Regression line";
        }
        plot.ShowLegend(Alignment.UpperLeft);
        plot.Title(string.Format(CultureInfo.CurrentCulture, "Alignment of {0} to {1}", alignment.DataFile, alignment.Target.Name));
        plot.XLabel("Time from " + alignment.DataFile);
        plot.YLabel(_showResiduals ? "Time from Regression" : "Aligned Time");
        _graph.ShowPlot();
    }

    private static void AddPoints(Plot plot, List<Coordinates> points, string label, Color color)
    {
        if (points.Count == 0)
            return;
        var scatter = plot.Add.ScatterPoints(points, color);
        scatter.MarkerShape = MarkerShape.FilledDiamond;
        scatter.MarkerSize = POINT_SIZE;
        scatter.LegendText = label;
    }
}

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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Graph;
using pwiz.Skyline.Model;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Graphs;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;
using AvaloniaColors = Avalonia.Media.Colors;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Refine > Compare Peak Scoring, as Skyline's ComparePeakPickingDlg: the peaks of peak scoring models and of
/// files of peak boundaries, each added in an <see cref="AddPeakCompareDlg"/>, compared with the document's.
/// The ROC plot draws, for each comparison checked in the list, the peaks it picks correctly against its
/// observed false positive rate, as a total or a fraction of the document's peaks, best scores first, with
/// the 0.01 false positive rate marked. Score Details lists one comparison's peaks, and Score Comparison
/// pairs the peaks of two, or only those one picks correctly and the other does not.
/// Left out of Skyline's dialog: Edit List, the Q-q plot and Run Comparison tabs, Refresh after the document
/// changes, a click on a grid row selecting its target and replicate, and saving the graph or its data.
/// </summary>
internal sealed class ComparePeakPickingDlg : Window
{
    private const double MARGIN = 1.1;
    private const double Q_VALUE_SIG = 0.01;
    private const double X_AXIS_FOCUS = 0.05;
    private const string TOTAL_CORRECT_PEAKS = "Total Correct Peaks";
    private const string FRACTION_OF_MANUAL_IDS = "Fraction of Manual ID's";
    private const string FRACTION_OF_PEAK_GROUPS = "Fraction of Peak Groups";

    private static readonly string[] SCORE_HEADERS =
    {
        "Replicate", "Sequence", "Charge", "Peak Match", "Score", "Q value", "Picked Apex", "Picked Start",
        "Picked End", "True Apex", "True Start", "True End",
    };

    private static readonly string[] COMPARISON_HEADERS =
    {
        "Replicate", "Sequence", "Charge", "Peak Match (left)", "Peak Match (right)", "Score (left)",
        "Score (right)", "Q Value (left)", "Q Value (right)", "Apex (left)", "Apex (right)", "True Start Peak",
        "True End Peak",
    };

    private readonly MainWindow _mainWindow;
    private readonly SrmDocument _document;
    private readonly List<ComparePeakBoundaries> _comparers = new();
    private readonly CheckedListBox _checkedListCompare = new() { Name = "checkedListCompare" };
    private readonly ComboBox _comboYAxis = new() { MinWidth = 180 };
    private readonly CheckBox _checkIdLabels = new() { IsChecked = true };
    private readonly CheckBox _checkXRange = new();
    private readonly RocGraph _graphRoc = new();
    private readonly ComboBox _comboDetails = new() { MinWidth = 200 };
    private readonly TextGrid _gridScore = new() { Name = "dataGridViewScore" };
    private readonly ComboBox _comboCompare1 = new() { MinWidth = 200 };
    private readonly ComboBox _comboCompare2 = new() { MinWidth = 200 };
    private readonly CheckBox _checkConflicts = new() { Content = "Show conflicts only" };
    private readonly TextGrid _gridComparison = new() { Name = "dataGridViewScoreComparison" };
    private bool _updatingLists;

    public ComparePeakPickingDlg(MainWindow mainWindow, SrmDocument document)
    {
        _mainWindow = mainWindow;
        _document = document;
        Title = "Compare Peak Picking";
        Width = 1000;
        Height = 680;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _checkIdLabels.Content = string.Format(CultureInfo.CurrentCulture, "Show #ID's at {0} FP", Q_VALUE_SIG);
        _checkXRange.Content = string.Format(CultureInfo.CurrentCulture, "Focus X Range on {0} FP", Q_VALUE_SIG);
        _comboYAxis.ItemsSource = new[] { TOTAL_CORRECT_PEAKS, FRACTION_OF_MANUAL_IDS, FRACTION_OF_PEAK_GROUPS };
        _comboYAxis.SelectedItem = TOTAL_CORRECT_PEAKS;
        _comboYAxis.SelectionChanged += (_, _) => UpdateGraph();
        _checkIdLabels.IsCheckedChanged += (_, _) => UpdateGraph();
        _checkXRange.IsCheckedChanged += (_, _) => UpdateGraph();
        _checkedListCompare.ItemCheckChanged += (_, _) => ComparersChecked();
        _comboDetails.SelectionChanged += (_, _) => UpdateDetailsGrid();
        _comboCompare1.SelectionChanged += (_, _) => UpdateCompareGrid();
        _comboCompare2.SelectionChanged += (_, _) => UpdateCompareGrid();
        _checkConflicts.IsCheckedChanged += (_, _) => UpdateCompareGrid();

        var add = new Button { Content = "A_dd...", MinWidth = 80 };
        add.Click += (_, _) => Add();
        var listPanel = new DockPanel { Width = 220, Margin = new Thickness(0, 0, 8, 0) };
        var listLabel = new TextBlock { Text = "Models and files to compare:", Margin = new Thickness(0, 0, 0, 2) };
        DockPanel.SetDock(listLabel, PanelDock.Top);
        listPanel.Children.Add(listLabel);
        var listButtons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        listButtons.Children.Add(add);
        DockPanel.SetDock(listButtons, PanelDock.Bottom);
        listPanel.Children.Add(listButtons);
        listPanel.Children.Add(_checkedListCompare);

        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "ROC plot", Content = CreateRocTab() });
        tabs.Items.Add(new TabItem { Header = "Score Details", Content = CreateDetailsTab() });
        tabs.Items.Add(new TabItem { Header = "Score Comparison", Content = CreateComparisonTab() });

        var close = new Button { Content = "_Close", IsCancel = true, IsDefault = true, MinWidth = 80, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        close.Margin = new Thickness(0, 8, 0, 0);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(close, PanelDock.Bottom);
        panel.Children.Add(close);
        DockPanel.SetDock(listPanel, PanelDock.Left);
        panel.Children.Add(listPanel);
        panel.Children.Add(tabs);
        Content = panel;
        UpdateAll();
    }

    /// <summary>
    /// As ComparePeakPickingDlg.Add: a comparison made in an <see cref="AddPeakCompareDlg"/> added to the list,
    /// checked.
    /// </summary>
    private void Add()
    {
        new AddPeakCompareDlg(_mainWindow, _document, _comparers.ToList()).ShowDialog<ComparePeakBoundaries?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } comparer)
                return;
            _comparers.Add(comparer);
            UpdateCheckedList();
            UpdateAll();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private Control CreateRocTab()
    {
        var strip = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        strip.Children.Add(new TextBlock { Text = "Y axis scale:", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        strip.Children.Add(_comboYAxis);
        _checkIdLabels.Margin = new Thickness(16, 0, 0, 0);
        strip.Children.Add(_checkIdLabels);
        _checkXRange.Margin = new Thickness(16, 0, 0, 0);
        strip.Children.Add(_checkXRange);
        var panel = new DockPanel();
        DockPanel.SetDock(strip, PanelDock.Top);
        panel.Children.Add(strip);
        panel.Children.Add(_graphRoc);
        return panel;
    }

    private Control CreateDetailsTab()
    {
        var strip = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 4, 0, 4) };
        strip.Children.Add(new TextBlock { Text = "Show results for:", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        strip.Children.Add(_comboDetails);
        var panel = new DockPanel();
        DockPanel.SetDock(strip, PanelDock.Top);
        panel.Children.Add(strip);
        panel.Children.Add(_gridScore);
        return panel;
    }

    private Control CreateComparisonTab()
    {
        var strip = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 4, 0, 4) };
        strip.Children.Add(new TextBlock { Text = "Compare:", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        strip.Children.Add(_comboCompare1);
        strip.Children.Add(new TextBlock { Text = "with:", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
        strip.Children.Add(_comboCompare2);
        _checkConflicts.Margin = new Thickness(16, 0, 0, 0);
        strip.Children.Add(_checkConflicts);
        var panel = new DockPanel();
        DockPanel.SetDock(strip, PanelDock.Top);
        panel.Children.Add(strip);
        panel.Children.Add(_gridComparison);
        return panel;
    }

    private void UpdateCheckedList()
    {
        _updatingLists = true;
        try
        {
            _checkedListCompare.SetItems(_comparers.Select(comparer => comparer.Name),
                _comparers.Where(comparer => comparer.IsActive).Select(comparer => comparer.Name).ToList());
        }
        finally
        {
            _updatingLists = false;
        }
    }

    // As ComparePeakPickingDlg.checkedListCompare_ItemCheck: only the checked comparisons are drawn and listed
    private void ComparersChecked()
    {
        if (_updatingLists)
            return;
        var checkedNames = _checkedListCompare.CheckedTexts;
        foreach (var comparer in _comparers)
            comparer.IsActive = checkedNames.Contains(comparer.Name);
        UpdateAll();
    }

    private void UpdateAll()
    {
        UpdateGraph();
        UpdateComboBoxes();
        UpdateDetailsGrid();
        UpdateCompareGrid();
    }

    private ComparePeakPickingNormalizer Normalizer => (_comboYAxis.SelectedItem as string) switch
    {
        FRACTION_OF_MANUAL_IDS => ComparePeakPickingNormalizer.frac_manual,
        FRACTION_OF_PEAK_GROUPS => ComparePeakPickingNormalizer.frac_all,
        _ => ComparePeakPickingNormalizer.total,
    };

    /// <summary>
    /// As ComparePeakPickingDlg.UpdateGraph: a curve for each checked comparison, colored by its place in the
    /// list with the Distinct color scheme, labeled where it crosses the 0.01 false positive rate, and a line
    /// at that rate.
    /// </summary>
    private void UpdateGraph()
    {
        var active = _comparers.Select((comparer, index) => (Comparer: comparer, Index: index))
            .Where(entry => entry.Comparer.IsActive).ToList();
        if (active.Count == 0)
        {
            _graphRoc.ShowMessage("Add models/files for comparison to see a ROC plot.");
            return;
        }
        var colors = Settings.Default.ColorSchemes.GetDefaults()
            .First(scheme => scheme.Name == Skyline.Properties.Resources.ColorSchemeList_GetDefaults_Distinct).TransitionColors;
        var curves = new List<RocCurve>();
        foreach (var (comparer, index) in active)
        {
            var points = MakeRocPoints(comparer, Normalizer);
            // Skyline's Q-q plot sorts the matches by q value last, which is the order its grids show them in
            if (!comparer.HasNoQValues)
                comparer.Matches.Sort(PeakBoundsMatch.CompareQValue);
            curves.Add(new RocCurve(comparer.Name, points, colors[index % colors.Count]));
        }
        _graphRoc.Draw(curves, _comboYAxis.SelectedItem as string ?? TOTAL_CORRECT_PEAKS,
            _checkIdLabels.IsChecked == true, _checkXRange.IsChecked == true);
    }

    /// <summary>
    /// As ComparePeakPickingDlg.MakeRocLists: the matches sorted best first, by score or, when there are none,
    /// by q value, and for each the observed false positive rate and the correct peaks so far, with its q value.
    /// </summary>
    private static IReadOnlyList<RocPoint> MakeRocPoints(ComparePeakBoundaries comparer, ComparePeakPickingNormalizer normalizer)
    {
        var matches = comparer.Matches;
        matches.Sort(comparer.HasNoScores ? PeakBoundsMatch.CompareQValue : PeakBoundsMatch.CompareScore);
        double scalingFactor = normalizer switch
        {
            ComparePeakPickingNormalizer.frac_manual => matches.Count(match => !match.IsMissingTruePeak),
            ComparePeakPickingNormalizer.frac_all => matches.Count,
            _ => 1,
        };
        var points = new List<RocPoint>(matches.Count);
        int truePositives = 0;
        int falsePositives = 0;
        foreach (var match in matches)
        {
            if (match.IsFalsePositive)
                falsePositives++;
            if (match.IsMatch)
                truePositives++;
            // Null q values get the worst score
            points.Add(new RocPoint(falsePositives / (double)(truePositives + falsePositives),
                truePositives / scalingFactor, match.QValue ?? 1.0));
        }
        return points;
    }

    // As ComparePeakPickingDlg.UpdateComboBoxes: the checked comparisons, the first chosen
    private void UpdateComboBoxes()
    {
        var names = _comparers.Where(comparer => comparer.IsActive).Select(comparer => comparer.Name).ToList();
        foreach (var comboBox in new[] { _comboDetails, _comboCompare1, _comboCompare2 })
        {
            comboBox.ItemsSource = names;
            comboBox.SelectedIndex = names.Count > 0 ? 0 : -1;
        }
    }

    private ComparePeakBoundaries? Chosen(ComboBox comboBox) =>
        comboBox.SelectedItem is string name ? _comparers.FirstOrDefault(comparer => comparer.Name == name) : null;

    // As ComparePeakPickingDlg.UpdateDetailsGrid: a row per match of the comparison chosen
    private void UpdateDetailsGrid()
    {
        var comparer = Chosen(_comboDetails);
        var rows = comparer == null
            ? Enumerable.Empty<IReadOnlyList<string>>()
            : comparer.Matches.Select(match => (IReadOnlyList<string>)new[]
            {
                match.FileName, match.Sequence.ToString(), match.Charge.ToString(), match.IsMatch.ToString(),
                Number(match.Score), QValue(match.QValue), Number(match.PickedApex), Number(match.PickedStartBoundary),
                Number(match.PickedEndBoundary), Number(match.TrueApex), Number(match.TrueStartBoundary),
                Number(match.TrueEndBoundary),
            });
        _gridScore.SetRows(SCORE_HEADERS, rows);
    }

    /// <summary>
    /// As ComparePeakPickingDlg.UpdateCompareGrid: the matches of the two comparisons chosen, paired by
    /// transition group and file, or only the pairs one picks correctly and the other does not.
    /// </summary>
    private void UpdateCompareGrid()
    {
        var comparer1 = Chosen(_comboCompare1);
        var comparer2 = Chosen(_comboCompare2);
        var rows = new List<IReadOnlyList<string>>();
        if (comparer1 != null && comparer2 != null)
        {
            var matchDict1 = comparer1.Matches.ToDictionary(match => match.Key);
            bool conflictsOnly = _checkConflicts.IsChecked == true;
            foreach (var match2 in comparer2.Matches)
            {
                if (!matchDict1.TryGetValue(match2.Key, out var match1))
                    continue;
                if (conflictsOnly && match1.IsMatch == match2.IsMatch)
                    continue;
                rows.Add(new[]
                {
                    match1.ReplicateName, match1.ModifiedSequence.ToString(), match1.Charge.ToString(),
                    match1.IsMatch.ToString(), match2.IsMatch.ToString(), Number(match1.Score), Number(match2.Score),
                    QValue(match1.QValue), QValue(match2.QValue), Number(match1.PickedApex), Number(match2.PickedApex),
                    Number(match1.TrueStartBoundary), Number(match1.TrueEndBoundary),
                });
            }
        }
        _gridComparison.SetRows(COMPARISON_HEADERS, rows);
    }

    // The formats of Skyline's grid columns: N2 for scores and times, E2 for q values
    private static string Number(double? value) => value?.ToString(@"N2", CultureInfo.CurrentCulture) ?? string.Empty;

    private static string QValue(double? value) => value?.ToString(@"E2", CultureInfo.CurrentCulture) ?? string.Empty;

    private enum ComparePeakPickingNormalizer { total, frac_manual, frac_all }

    private sealed record RocPoint(double X, double Y, double QValue);

    private sealed record RocCurve(string Name, IReadOnlyList<RocPoint> Points, System.Drawing.Color Color);

    /// <summary>The ROC plot, drawn from the comparisons rather than from the document and selection.</summary>
    private sealed class RocGraph : GraphView
    {
        private IReadOnlyList<RocCurve> _curves = Array.Empty<RocCurve>();

        /// <summary>
        /// Draws the curves, with their labels at the 0.01 false positive rate when asked, the X axis to 0.05
        /// when focused, and a line at that rate.
        /// </summary>
        public void Draw(IReadOnlyList<RocCurve> curves, string yAxisTitle, bool showLabels, bool focusXRange)
        {
            _curves = curves;
            var plot = BeginPlot();
            double maxX = 0;
            double maxY = 0;
            var labels = new List<GraphAnnotation>();
            foreach (var curve in curves)
            {
                var points = curve.Points;
                if (points.Count == 0)
                    continue;
                maxY = Math.Max(maxY, points.Max(point => point.Y));
                maxX = focusXRange ? X_AXIS_FOCUS : Math.Max(maxX, points.Max(point => point.X));
                var scatter = plot.Add.Scatter(points.Select(point => point.X).ToArray(), points.Select(point => point.Y).ToArray(),
                    Color.FromColor(curve.Color));
                scatter.LegendText = curve.Name;
                scatter.MarkerSize = 0;
                scatter.LineWidth = 3;
                // As ComparePeakPickingDlg.PlaceLabelAtCutoff: the correct peaks at the first point past the rate
                if (showLabels && points.FirstOrDefault(point => point.X > Q_VALUE_SIG) is { } cutoffPoint)
                {
                    labels.Add(new GraphText(string.Format(CultureInfo.CurrentCulture, @"{0:0.##} (q: {1:F04})", cutoffPoint.Y, cutoffPoint.QValue),
                        Q_VALUE_SIG, cutoffPoint.Y, CoordinateFrame.Data, AvaloniaColors.Black, 11));
                }
            }
            if (showLabels)
            {
                var significance = plot.Add.Scatter(new[] { Q_VALUE_SIG, Q_VALUE_SIG }, new[] { 0, maxY * MARGIN },
                    Color.FromColor(System.Drawing.Color.DarkRed));
                significance.LegendText = string.Format(CultureInfo.CurrentCulture, "{0} observed false positive rate", Q_VALUE_SIG);
                significance.MarkerSize = 0;
            }
            plot.Add.Plottable(new AnnotationPlot(labels));
            ShowLegendAbove(plot);
            plot.Title("ROC Plot Comparison");
            plot.XLabel("Observed False Positive Rate");
            plot.YLabel(yAxisTitle);
            double xMax = maxX > 0 ? maxX * MARGIN : 1;
            double yMax = maxY > 0 ? maxY * MARGIN : 1;
            FullXRangeProvider = () => (0, xMax);
            FixedYRange = (0, yMax);
            ForgetZoom();
            ShowPlot();
        }

        protected override object OfferKey(LiveReportState state) => _curves;

        protected override void Offer(LiveReportState state)
        {
            // Drawn from the comparisons, which the document does not change
        }

        protected override void WriteData(TextWriter writer)
        {
            writer.WriteLine(string.Join("\t", "Comparison", "Observed False Positive Rate", Plot.Axes.Left.Label.Text, "Q value"));
            foreach (var curve in _curves)
            {
                foreach (var point in curve.Points)
                {
                    writer.WriteLine(string.Join("\t", curve.Name, point.X.ToString(CultureInfo.CurrentCulture),
                        point.Y.ToString(CultureInfo.CurrentCulture), point.QValue.ToString(CultureInfo.CurrentCulture)));
                }
            }
        }
    }
}

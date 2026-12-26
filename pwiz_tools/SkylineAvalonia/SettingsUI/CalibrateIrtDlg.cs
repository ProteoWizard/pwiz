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
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Hibernate;
using pwiz.Skyline.Model.Irt;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Graphs;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Calibrate iRT Calculator, as Skyline's CalibrateIrtDlg for a new standard: Use Results picks evenly spaced
/// standard peptides from the document's measured times, and two of them, the fixed points, are given iRT values
/// that set a line through which the iRT values of the others follow. Given a standard, it is recalibrated instead: the
/// fixed points are given new iRT values, and the rest follow. Closes with the new standard, or null when cancelled.
/// Calculating from another standard and the CiRT peptides are not here yet.
/// </summary>
internal sealed class CalibrateIrtDlg : Window
{
    public const int MIN_STANDARD_PEPTIDES = 5;
    public const int MIN_SUGGESTED_STANDARD_PEPTIDES = 10;
    private const int MAX_STANDARD_PEPTIDES_WITHOUT_ASKING = 20;

    private readonly SrmDocument _document;
    private readonly IReadOnlyCollection<IrtStandard> _existing;
    private readonly IrtStandard? _standard;
    private readonly IReadOnlyCollection<DbIrtPeptide> _updatePeptides;
    private readonly IrtPeptidePicker _picker = new();
    private readonly List<StandardPeptide> _peptides = new();
    private readonly TextBox _name = new() { MinWidth = 240 };
    private readonly ComboBox _regression = new() { MinWidth = 240 };
    private readonly EditableGrid _grid = new(new[]
    {
        new EditableGridColumn("Target", "2*", IsReadOnly: true),
        new EditableGridColumn("Retention time (min)", IsReadOnly: true),
        new EditableGridColumn("iRT", IsReadOnly: true),
    }, false) { Name = "gridViewCalibrate", Height = 220, Width = 420 };
    private readonly TextBlock _count = new() { Text = "0 peptides" };
    private readonly ComboBox _minPeptide = new() { MinWidth = 160 };
    private readonly ComboBox _maxPeptide = new() { MinWidth = 160 };
    private readonly TextBox _minIrt = new() { Width = 80, Text = "0" };
    private readonly TextBox _maxIrt = new() { Width = 80, Text = "100" };
    private readonly TextBlock _equation = new();
    private bool _updating;

    // The ways of calculating the iRT values, as CalibrateIrtDlg.RegressionOption.All without the other standards
    private static readonly (string Name, IIrtRegression Regression)[] REGRESSION_OPTIONS =
    {
        ("Fixed points (linear)", new RegressionLine()),
        ("Fixed points (logarithmic)", new LogRegression(true)),
    };

    /// <param name="document">The document whose measured times the standards are picked by</param>
    /// <param name="existing">The standards whose names are taken</param>
    /// <param name="standard">The standard to recalibrate, or null for a new one</param>
    /// <param name="updatePeptides">Peptides whose iRT values OK changes to the scale the standard is recalibrated to</param>
    public CalibrateIrtDlg(SrmDocument document, IReadOnlyCollection<IrtStandard> existing, IrtStandard? standard = null,
        IReadOnlyCollection<DbIrtPeptide>? updatePeptides = null)
    {
        _document = document;
        _existing = existing;
        _standard = standard;
        _updatePeptides = updatePeptides ?? Array.Empty<DbIrtPeptide>();
        Title = "Calibrate iRT Calculator";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _regression.ItemsSource = REGRESSION_OPTIONS.Select(option => option.Name).ToList();
        _regression.SelectedIndex = 0;
        _regression.SelectionChanged += (_, _) => UpdateEquation();
        _minPeptide.SelectionChanged += (_, _) => UpdateEquation();
        _maxPeptide.SelectionChanged += (_, _) => UpdateEquation();
        _minIrt.TextChanged += (_, _) => UpdateEquation();
        _maxIrt.TextChanged += (_, _) => UpdateEquation();

        var useResults = new Button { Content = "Use Results" };
        useResults.Click += (_, _) => UseResults();
        var graphRegression = new Button { Content = "Graph..." };
        graphRegression.Click += (_, _) => GraphRegression();
        var graphIrts = new Button { Content = "Graph..." };
        graphIrts.Click += (_, _) => GraphIrts();

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Name:" });
        fields.Children.Add(_name);
        fields.Children.Add(new TextBlock { Text = "Calculate from:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_regression);
        fields.Children.Add(new TextBlock { Text = "Standard calibration peptides:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_grid);
        var below = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        below.Children.Add(useResults);
        below.Children.Add(graphIrts);
        below.Children.Add(_count);
        _count.VerticalAlignment = VerticalAlignment.Center;
        fields.Children.Add(below);
        var fixedPoints = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), Margin = new Thickness(0, 6, 0, 0) };
        AddCell(fixedPoints, Field("Min fixed peptide:", _minPeptide), 0, 0);
        AddCell(fixedPoints, Field("Min iRT value:", _minIrt), 0, 1);
        AddCell(fixedPoints, Field("Max fixed peptide:", _maxPeptide), 1, 0);
        AddCell(fixedPoints, Field("Max iRT value:", _maxIrt), 1, 1);
        fields.Children.Add(fixedPoints);
        var equation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        equation.Children.Add(graphRegression);
        _equation.VerticalAlignment = VerticalAlignment.Center;
        equation.Children.Add(_equation);
        fields.Children.Add(equation);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
        if (standard != null)
            ShowRecalibration(standard);
    }

    // Whether the peptides shown are those of the standard to recalibrate, until others are picked from the results
    private bool IsRecalibration => _peptides.Any(peptide => peptide.OriginalIrt.HasValue);

    /// <summary>
    /// Shows the peptides of a standard, with the times the document measured, and suggests as the fixed points the
    /// first and last with whole number iRT values, which are likely those it was calibrated by.
    /// </summary>
    private void ShowRecalibration(IrtStandard standard)
    {
        var measuredTimes = new Dictionary<Target, double>();
        foreach (var nodePep in _document.Peptides.Where(nodePep => nodePep.PercentileMeasuredRetentionTime.HasValue && !nodePep.IsDecoy))
            measuredTimes.TryAdd(nodePep.ModifiedTarget, nodePep.PercentileMeasuredRetentionTime!.Value);
        _name.Text = standard.Name;
        var peptides = standard.Peptides.OrderBy(peptide => peptide.Irt).Select(peptide => new StandardPeptide(peptide.Target,
            measuredTimes.TryGetValue(peptide.Target, out double time) ? time : double.NaN) { OriginalIrt = peptide.Irt }).ToList();
        if (peptides.Count == 0)
            return;
        int first = peptides.FindIndex(IsWholeNumber);
        int last = peptides.FindLastIndex(IsWholeNumber);
        if (first == -1)
        {
            first = 0;
            last = peptides.Count - 1;
        }
        else if (first == last)
        {
            if (first < peptides.Count / 2)
                last = peptides.Count - 1;
            else
                first = 0;
        }
        SetPeptides(peptides, first, last);
        _minIrt.Text = peptides[first].OriginalIrt!.Value.ToString(CultureInfo.CurrentCulture);
        _maxIrt.Text = peptides[last].OriginalIrt!.Value.ToString(CultureInfo.CurrentCulture);
    }

    private static bool IsWholeNumber(StandardPeptide peptide)
    {
        double irt = peptide.OriginalIrt ?? double.NaN;
        return Math.Round(irt, 8) == Math.Round(irt);
    }

    private static void AddCell(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        control.Margin = new Thickness(0, 0, 16, 4);
        grid.Children.Add(control);
    }

    private static Control Field(string label, Control control)
    {
        var field = new StackPanel { Spacing = 2 };
        field.Children.Add(new TextBlock { Text = label });
        control.HorizontalAlignment = HorizontalAlignment.Left;
        field.Children.Add(control);
        return field;
    }

    private IIrtRegression SelectedRegression => REGRESSION_OPTIONS[Math.Max(0, _regression.SelectedIndex)].Regression;

    // The standard peptides in the order the fixed point peptides are listed
    private List<StandardPeptide> PeptidesSorted => _peptides.OrderBy(peptide => peptide.CalibrateFrom).ToList();

    /// <summary>
    /// As CalibrateIrtDlg.SetCalibrationPeptides: picks the standard peptides from the measured times of the
    /// document's peptides, after saying when there are too few of them, and asking when there are fewer than
    /// suggested.
    /// </summary>
    private void UseResults()
    {
        if (!_document.Settings.HasResults)
        {
            ShowError("The document must contain results to calibrate a standard.");
            return;
        }
        int count = _document.Molecules.Where(nodePep => nodePep.SchedulingTime.HasValue)
            .Select(nodePep => nodePep.ModifiedTarget).Distinct().Count();
        if (count < MIN_STANDARD_PEPTIDES)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture,
                "The document contains results for {0} peptides, which is less than the minimum requirement of {1} to calibrate a standard.",
                count, MIN_STANDARD_PEPTIDES));
            return;
        }
        if (count > MAX_STANDARD_PEPTIDES_WITHOUT_ASKING)
        {
            new AddIrtStandardsDlg(count, string.Format(CultureInfo.CurrentCulture,
                "The current document contains {0} peptides with measured retention times. It is suggested that you use a small number of peptides that can be easily measured in a single injection for an iRT standard. You can do this by editing the document to contain only the desired peptides, or by choosing a number of peptides below to have Skyline select automatically from the current document.",
                count)).ShowDialog<int?>(this).ContinueWith(task =>
            {
                if (task.Result is { } chosen)
                    PickPeptides(chosen);
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }
        if (count < MIN_SUGGESTED_STANDARD_PEPTIDES)
        {
            string message = string.Format(CultureInfo.CurrentCulture,
                "The document contains results for {0} peptides, but using fewer than {1} standard peptides is not recommended. Are you sure you want to continue?",
                count, MIN_SUGGESTED_STANDARD_PEPTIDES);
            MessageDialog.ShowAsync(this, message, MainWindow.AppName, MessageButtons.YesNo).ContinueWith(task =>
            {
                if (task.Result == MessageResult.Yes)
                    PickPeptides(count);
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }
        PickPeptides(count);
    }

    // As CalibrationGridViewDriver.Recalculate for a fixed point regression, without the CiRT peptides
    private void PickPeptides(int count)
    {
        if (!_picker.HasScoredPeptides)
            _picker.ScorePeptides(_document, new SilentProgressMonitor());
        var picked = _picker.Pick(count, null, null);
        // As StandardsChanged: the fixed point peptides are the first and last by retention time
        SetPeptides(picked.Select(peptide => new StandardPeptide(peptide.Target, peptide.RetentionTime)).ToList(), 0, picked.Count - 1);
    }

    // Shows the peptides, with the fixed points at these places in the order PeptidesSorted has them
    private void SetPeptides(IEnumerable<StandardPeptide> peptides, int minIndex, int maxIndex)
    {
        _peptides.Clear();
        _peptides.AddRange(peptides);
        _count.Text = _peptides.Count == 1 ? "1 peptide" : string.Format(CultureInfo.CurrentCulture, "{0} peptides", _peptides.Count);
        var names = PeptidesSorted.Select(peptide => peptide.Target.ToString()).ToList();
        _updating = true;
        try
        {
            _minPeptide.ItemsSource = names;
            _maxPeptide.ItemsSource = names.ToList();
            _minPeptide.SelectedIndex = minIndex;
            _maxPeptide.SelectedIndex = maxIndex;
        }
        finally
        {
            _updating = false;
        }
        UpdateEquation();
    }

    /// <summary>As CalibrateIrtDlg.TryGetRegression: the line through the fixed points, or null with the reason.</summary>
    private IIrtRegression? TryGetRegression(out string? error)
    {
        error = null;
        var regression = SelectedRegression;
        if (!double.TryParse(_minIrt.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out double minIrt))
        {
            error = "Min iRT value must contain a decimal value.";
            return null;
        }
        if (regression is LogRegression && minIrt < 0.01)
        {
            error = "Min iRT value must be greater than or equal to 0.01.";
            return null;
        }
        if (!double.TryParse(_maxIrt.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out double maxIrt))
        {
            error = "Max iRT value must contain a decimal value.";
            return null;
        }
        if (maxIrt < minIrt)
        {
            error = string.Format(CultureInfo.CurrentCulture, "Max iRT value must be greater than or equal to {0}.", minIrt);
            return null;
        }
        if (_peptides.Count == 0)
        {
            error = "Standard calibration peptides are required.";
            return null;
        }
        int minIndex = _minPeptide.SelectedIndex, maxIndex = _maxPeptide.SelectedIndex;
        if (minIndex < 0 || maxIndex < 0)
        {
            error = "Invalid fixed point peptides.";
            return null;
        }
        var sorted = PeptidesSorted;
        double minRt = sorted[minIndex].CalibrateFrom, maxRt = sorted[maxIndex].CalibrateFrom;
        if (minRt >= maxRt)
        {
            error = "Maximum fixed point peptide must have a greater measured retention time than the minimum fixed point peptide.";
            return null;
        }
        return regression.ChangePoints(new[] { minRt, maxRt }, new[] { minIrt, maxIrt });
    }

    /// <summary>As CalibrateIrtDlg.UpdateEquation: each peptide's iRT value from the line through the fixed points.</summary>
    private void UpdateEquation()
    {
        if (_updating)
            return;
        var regression = TryGetRegression(out _);
        foreach (var peptide in _peptides)
            peptide.Irt = regression?.GetY(peptide.CalibrateFrom) ?? double.NaN;
        _equation.Text = regression?.DisplayEquation ?? string.Empty;
        _grid.SetRows(_peptides.Select(peptide => (IReadOnlyList<string>)new[]
        {
            peptide.Target.ToString(),
            Format(peptide.RetentionTime),
            Format(peptide.Irt),
        }));
    }

    // As gridViewCalibrate_CellFormatting
    private static string Format(double value) =>
        double.IsNaN(value) ? string.Empty : value.ToString(Formats.RETENTION_TIME, CultureInfo.CurrentCulture);

    /// <summary>As CalibrateIrtDlg.GraphRegression: the measured times of the fixed points against their iRT values.</summary>
    private void GraphRegression()
    {
        var regression = TryGetRegression(out string? error);
        if (regression == null)
        {
            ShowError(error!);
            return;
        }
        var sorted = PeptidesSorted;
        var fixedPoints = new[] { sorted[_minPeptide.SelectedIndex], sorted[_maxPeptide.SelectedIndex] };
        ShowGraph("Calibration", fixedPoints.Select(peptide => peptide.CalibrateFrom).ToArray(),
            fixedPoints.Select(peptide => peptide.Irt).ToArray(), regression);
    }

    /// <summary>As CalibrateIrtDlg.GraphIrts: every standard peptide's measured time against its iRT value.</summary>
    private void GraphIrts()
    {
        var regression = TryGetRegression(out string? error);
        if (regression == null)
        {
            ShowError(error!);
            return;
        }
        ShowGraph("iRT values", _peptides.Select(peptide => peptide.CalibrateFrom).ToArray(),
            _peptides.Select(peptide => peptide.Irt).ToArray(), regression);
    }

    private void ShowGraph(string title, double[] times, double[] irts, IIrtRegression regression)
    {
        new GraphRegression(new[]
        {
            new GraphRegression.Data(title, IsRecalibration ? "Old iRT" : "Measured", IsRecalibration ? "New iRT" : "iRT", times, irts, regression as RegressionLine, null),
        }).ShowDialog(this);
    }

    /// <summary>As CalibrateIrtDlg.OkDialog: the standard of the peptides and their iRT values, named.</summary>
    private void OkDialog()
    {
        string name = (_name.Text ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            ShowError("Name cannot be empty.");
            return;
        }
        if (_existing.Any(standard => !(IsRecalibration && ReferenceEquals(standard, _standard)) && Equals(standard.Name, name)))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The iRT standard {0} already exists.", name));
            return;
        }
        if (_peptides.Count < MIN_STANDARD_PEPTIDES)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "Please enter at least {0} standard peptides.", MIN_STANDARD_PEPTIDES));
            return;
        }
        var regression = TryGetRegression(out string? error);
        if (regression == null)
        {
            ShowError(error!);
            return;
        }
        if (IsRecalibration)
        {
            foreach (var peptide in _updatePeptides)
                peptide.Irt = regression.GetY(peptide.Irt);
        }
        var irtPeptides = _peptides.Select(peptide => new DbIrtPeptide(peptide.Target, peptide.Irt, true, TimeSource.peak)).ToList();
        string docXml = IrtDb.GenerateDocumentXml(irtPeptides.Select(peptide => peptide.Target), _document, null);
        Close(new IrtStandard(name, null, docXml, irtPeptides));
    }

    private void ShowError(string message)
    {
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }

    private sealed class StandardPeptide
    {
        public StandardPeptide(Target target, double retentionTime)
        {
            Target = target;
            RetentionTime = retentionTime;
        }

        public Target Target { get; }
        public double RetentionTime { get; }
        /// <summary>The iRT value of the standard being recalibrated, or null for a new standard.</summary>
        public double? OriginalIrt { get; init; }
        /// <summary>What the new iRT value is calculated from.</summary>
        public double CalibrateFrom => OriginalIrt ?? RetentionTime;
        public double Irt { get; set; } = double.NaN;
    }
}

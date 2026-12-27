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
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Graphs;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edit Retention Time Predictor, as Skyline's EditRTDlg: the name, the calculator, chosen from the user's
/// calculators or added or edited from the list, the slope and intercept or a regression calculated from the
/// measured peptides, and the time window. The measured peptides are typed or pasted, or are those of the document's
/// results. Closes with the regression, or null when cancelled.
/// </summary>
internal sealed class EditRTDlg : Window
{
    private const string ADD_ITEM = "<Add...>";
    private const string EDIT_CURRENT = "<Edit current...>";

    private readonly SrmDocument _document;
    private readonly RetentionTimeRegression? _regression;
    private readonly IReadOnlyCollection<string> _existingNames;
    private readonly TextBox _name = new() { MinWidth = 240 };
    private readonly ComboBox _calculator = new() { MinWidth = 240 };
    private readonly CheckBox _autoCalc = new() { Content = "Auto-calculate regression" };
    private readonly TextBox _slope = new() { Width = 100 };
    private readonly TextBox _intercept = new() { Width = 100 };
    private readonly TextBox _timeWindow = new() { Width = 100 };
    private readonly EditableGrid _peptides = new(new[]
    {
        new EditableGridColumn("Modified Sequence", "2*"),
        new EditableGridColumn("Retention time"),
    }) { Name = "gridPeptides", Height = 180, Width = 340 };
    private readonly Button _calculate = new() { Name = "btnCalculate" };
    private readonly Button _peptideCount = new() { Name = "labelRValue" };
    private readonly Button _showGraph = new() { Content = "Show Graph..." };
    private readonly StackPanel _peptidePanel = new() { Spacing = 4 };
    private RetentionTimeStatistics? _statistics;
    // The peptides last put in the grid, which shows their times rounded
    private IReadOnlyList<MeasuredRetentionTime> _shownPeptides = Array.Empty<MeasuredRetentionTime>();
    private string? _calculatorLast;
    private bool _choosingCalculator;

    public EditRTDlg(SrmDocument document, RetentionTimeRegression? regression, IReadOnlyCollection<string> existingNames)
    {
        _document = document;
        _regression = regression;
        _existingNames = existingNames;
        Title = "Edit Retention Time Predictor";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _name.Text = regression?.Name;
        LoadCalculators(regression?.Calculator.Name ?? Settings.Default.RTScoreCalculatorList.FirstOrDefault()?.Name);
        _calculator.SelectionChanged += (_, _) => CalculatorChosen();
        var line = regression?.Conversion as RegressionLineElement;
        // Only an iRT calculator has a regression calculated from each run
        _autoCalc.IsEnabled = SelectedCalculator is RCalcIrt;
        _autoCalc.IsChecked = regression == null ? _autoCalc.IsEnabled : regression.IsAutoCalculated || line == null;
        if (line != null)
        {
            _slope.Text = line.Slope.ToString(CultureInfo.CurrentCulture);
            _intercept.Text = line.Intercept.ToString(CultureInfo.CurrentCulture);
        }
        if (regression != null)
            _timeWindow.Text = string.Format(CultureInfo.CurrentCulture, @"{0:F04}", regression.TimeWindow);
        SetPeptides(regression?.PeptideTimes ?? (IEnumerable<MeasuredRetentionTime>)Array.Empty<MeasuredRetentionTime>());
        _statistics = regression != null && _shownPeptides.Count > 0 ? regression.CalcStatistics(_shownPeptides.ToList(), null) : null;
        ShowPeptideCount(_shownPeptides.Count);
        _peptideCount.Click += (_, _) =>
        {
            if (_statistics != null)
                new RTDetails(_statistics).ShowDialog(this);
        };
        _calculate.Click += (_, _) => ShowPeptides(!_peptidePanel.IsVisible);
        _showGraph.Click += async (_, _) => await ShowGraph();
        var useResults = new Button { Content = "Use Results", IsEnabled = document.Settings.HasResults };
        useResults.Click += async (_, _) => await UseResults();

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Name:" });
        fields.Children.Add(_name);
        fields.Children.Add(new TextBlock { Text = "Calculator:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_calculator);
        _autoCalc.Margin = new Thickness(0, 6, 0, 0);
        fields.Children.Add(_autoCalc);
        var slopeIntercept = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        slopeIntercept.Children.Add(Field("Slope:", _slope));
        slopeIntercept.Children.Add(Field("Intercept:", _intercept));
        fields.Children.Add(slopeIntercept);
        var window = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        window.Children.Add(_timeWindow);
        window.Children.Add(new TextBlock { Text = "min", VerticalAlignment = VerticalAlignment.Center });
        fields.Children.Add(Field("Time window:", window));
        _calculate.Margin = new Thickness(0, 6, 0, 0);
        fields.Children.Add(_calculate);
        _peptidePanel.Children.Add(new TextBlock { Text = "Measured peptides:" });
        _peptidePanel.Children.Add(_peptides);
        var peptideButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        peptideButtons.Children.Add(useResults);
        peptideButtons.Children.Add(_showGraph);
        peptideButtons.Children.Add(_peptideCount);
        _peptidePanel.Children.Add(peptideButtons);
        fields.Children.Add(_peptidePanel);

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
        ShowPeptides(_shownPeptides.Count > 0 || Settings.Default.EditRTVisible);
        _autoCalc.IsCheckedChanged += (_, _) => UpdateAutoCalc();
        UpdateAutoCalc();
    }

    /// <summary>Asks for files, for the editor of the calculators.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    private static Control Field(string label, Control control)
    {
        var field = new StackPanel { Spacing = 2 };
        field.Children.Add(new TextBlock { Text = label });
        control.HorizontalAlignment = HorizontalAlignment.Left;
        field.Children.Add(control);
        return field;
    }

    /// <summary>
    /// The user's calculators, with <paramref name="selected"/> chosen, then the items that add or edit them, as
    /// SettingsListComboDriver.LoadList.
    /// </summary>
    private void LoadCalculators(string? selected)
    {
        var names = Settings.Default.RTScoreCalculatorList.Select(calc => calc.Name).ToList();
        if (_regression != null && !names.Contains(_regression.Calculator.Name))
            names.Add(_regression.Calculator.Name);
        bool choosing = _choosingCalculator;
        _choosingCalculator = true;
        _calculatorLast = selected;
        _calculator.ItemsSource = names.Concat(new[] { ADD_ITEM, EDIT_CURRENT }).ToList();
        _calculator.SelectedItem = selected;
        _choosingCalculator = choosing;
    }

    /// <summary>
    /// As SettingsListComboDriver.SelectedIndexChangedEvent: an editing item goes back to the calculator chosen
    /// before it, and opens its editor once the drop-down has closed.
    /// </summary>
    private void CalculatorChosen()
    {
        if (_calculator.SelectedItem is not string chosen)
            return;
        if (chosen != ADD_ITEM && chosen != EDIT_CURRENT)
        {
            bool isChanged = _calculatorLast != chosen;
            _calculatorLast = chosen;
            if (isChanged && !_choosingCalculator)
                _ = CalculatorChanged();
            return;
        }
        _calculator.SelectedItem = _calculatorLast;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => EditCalculator(chosen == EDIT_CURRENT ? SelectedCalculator : null));
    }

    // The calculator chosen: the regression's own when its name is chosen, else the user's
    private RetentionScoreCalculatorSpec? SelectedCalculator
    {
        get
        {
            if (_regression != null && Equals(_calculatorLast, _regression.Calculator.Name))
                return _regression.Calculator;
            return Settings.Default.RTScoreCalculatorList.FirstOrDefault(calc => Equals(calc.Name, _calculatorLast));
        }
    }

    private void EditCalculator(RetentionScoreCalculatorSpec? calc)
    {
        if (calc != null && calc is not RCalcIrt)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The calculator {0} cannot be edited.", calc.Name), _calculator);
            return;
        }
        EditCalculator(this, _document, (RCalcIrt?)calc, FileDialogs).ContinueWith(task =>
        {
            if (task.Result is not { } edited)
                return;
            LoadCalculators(edited.Name);
            _ = CalculatorChanged();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Adds an iRT calculator, or edits one, in an <see cref="EditIrtCalcDlg"/>, as RTScoreCalculatorList's item
    /// editor, and keeps it in the settings. Gives the calculator, or null when cancelled.
    /// </summary>
    internal static async Task<RCalcIrt?> EditCalculator(Window owner, SrmDocument document, RCalcIrt? calc, FileDialogs fileDialogs)
    {
        var list = Settings.Default.RTScoreCalculatorList;
        var existing = list.Where(item => !Equals(item.Name, calc?.Name)).ToList();
        var edited = await new EditIrtCalcDlg(document, calc, existing) { FileDialogs = fileDialogs }.ShowDialog<RCalcIrt?>(owner);
        if (edited == null)
            return null;
        Settings.Default.RTScoreCalculatorList = (RTScoreCalculatorList)list.ChangeItemsWith(items =>
        {
            int i = items.IndexOf(item => Equals(item.Name, calc?.Name ?? edited.Name));
            if (i >= 0)
                items[i] = edited;
            else
                items.Add(edited);
        });
        return edited;
    }

    // As EditRTDlg.cbAutoCalc_CheckedChanged: a regression calculated from each run has no line or peptides of its own
    private void UpdateAutoCalc()
    {
        bool isAutoCalc = _autoCalc.IsChecked == true;
        _slope.IsEnabled = _intercept.IsEnabled = _calculate.IsEnabled = !isAutoCalc;
        if (!isAutoCalc)
            return;
        ShowPeptides(false);
        _slope.Text = _intercept.Text = string.Empty;
        SetPeptides(Array.Empty<MeasuredRetentionTime>());
    }

    #region Measured peptides

    private void ShowPeptides(bool visible)
    {
        _peptidePanel.IsVisible = visible;
        _calculate.Content = visible ? "<< Calculate" : "Calculate >>";
    }

    private static string FormatTime(double time) => time.ToString(@"0.##", CultureInfo.CurrentCulture);

    private void SetPeptides(IEnumerable<MeasuredRetentionTime> peptides)
    {
        _shownPeptides = peptides.ToList();
        _peptides.SetRows(_shownPeptides.Select(peptide => (IReadOnlyList<string>)new[] { peptide.PeptideSequence.ToString(), FormatTime(peptide.RetentionTime) }));
    }

    /// <summary>
    /// The peptides of the grid. A row that still shows a peptide put there keeps the time it has beyond what the grid
    /// shows. Says what is wrong with a row, and gives null, for one without a peptide and a time.
    /// </summary>
    private IList<MeasuredRetentionTime>? GetPeptides()
    {
        var peptides = new List<MeasuredRetentionTime>();
        var targets = new HashSet<Target>();
        var rows = _peptides.Rows;
        for (int i = 0; i < rows.Count; i++)
        {
            string targetText = rows[i][0].Trim();
            string timeText = rows[i][1].Trim();
            if (targetText.Length == 0 && timeText.Length == 0)
                continue;
            var peptide = i < _shownPeptides.Count ? _shownPeptides[i] : null;
            if (peptide == null || peptide.PeptideSequence.ToString() != targetText || FormatTime(peptide.RetentionTime) != timeText)
            {
                var error = MeasuredPeptide.ValidateSequence(new Target(targetText)) ?? MeasuredPeptide.ValidateRetentionTime(timeText, false);
                if (error != null)
                {
                    ShowError(error, _peptides);
                    return null;
                }
                peptide = new MeasuredRetentionTime(new Target(targetText), double.Parse(timeText, CultureInfo.CurrentCulture));
            }
            if (!targets.Add(peptide.PeptideSequence))
            {
                ShowError(string.Format(CultureInfo.CurrentCulture, "The peptide {0} appears multiple times in the list.", peptide.PeptideSequence), _peptides);
                return null;
            }
            peptides.Add(peptide);
        }
        return peptides;
    }

    private void ShowPeptideCount(int count)
    {
        _peptideCount.IsEnabled = _statistics != null;
        _peptideCount.Content = string.Format(CultureInfo.CurrentCulture, "({0} peptides, R = {1})", count,
            Math.Round(_statistics?.R ?? 0, RetentionTimeRegression.ThresholdPrecision));
    }

    /// <summary>
    /// As EditRTDlg.CalculatorChanged: fills in what is still empty for an iRT calculator, which only can have its
    /// regression calculated from each run, and calculates the regression of the measured peptides.
    /// </summary>
    private async Task CalculatorChanged()
    {
        if (SelectedCalculator is not { } calculator)
            return;
        _autoCalc.IsEnabled = calculator is RCalcIrt;
        if (calculator is RCalcIrt)
        {
            if (string.IsNullOrWhiteSpace(_name.Text))
                _name.Text = Helpers.GetUniqueName(calculator.Name, name => !_existingNames.Contains(name));
            if (string.IsNullOrEmpty(_slope.Text) && string.IsNullOrEmpty(_intercept.Text))
                _autoCalc.IsChecked = true;
            if (string.IsNullOrEmpty(_timeWindow.Text))
                _timeWindow.Text = ImportPeptideSearch.DEFAULT_RT_WINDOW.ToString(CultureInfo.CurrentCulture);
        }
        else
        {
            _autoCalc.IsChecked = false;
        }
        if (GetPeptides() is { Count: > 0 } peptides && await Calculate(calculator, peptides) is { } chosen)
            SetPeptides(chosen);
    }

    /// <summary>Use Results, as EditRTDlg.AddResults: the document's measured peptides, with the calculator that fits them best.</summary>
    private async Task UseResults()
    {
        var peptides = MeasuredPeptideRegression.GetDocumentPeptides(_document).ToList();
        SetPeptides(await Calculate(null, peptides) ?? peptides);
    }

    /// <summary>
    /// As EditRTDlg.UpdateCalculator: shows the regression of the peptides with a calculator, or, for null, with the
    /// one of the user's calculators that fits them best, which is then chosen. Gives the peptides the calculator
    /// uses, or null when there is no regression.
    /// </summary>
    private async Task<IList<MeasuredRetentionTime>?> Calculate(RetentionScoreCalculatorSpec? calculator, IList<MeasuredRetentionTime> peptides)
    {
        if (peptides.Count == 0)
            return null;
        var calculators = calculator == null ? Settings.Default.RTScoreCalculatorList.ToArray() : new[] { calculator };
        MeasuredPeptideRegression? result = null;
        IList<MeasuredRetentionTime> chosen = peptides;
        try
        {
            if (!await InitializeCalculators(calculators))
                return null;
            if (calculator != null && !calculators[0].IsUsable)
            {
                await MessageDlg.Show(this, "The calculator cannot be used to score peptides. Please check its settings.");
                return null;
            }
            await LongWaitDlg.PerformWork(this, Title!, "Calculating the regression", _ =>
            {
                result = calculator == null ? MeasuredPeptideRegression.CalculateBest(calculators, peptides)
                    : MeasuredPeptideRegression.Calculate(calculators, peptides);
                if (result != null)
                    chosen = MeasuredPeptideRegression.ChoosePeptides(result.Calculator, peptides);
            });
        }
        catch (CalculatorException x)
        {
            await MessageDlg.Show(this, x.Message);
            return null;
        }
        if (result == null)
        {
            _slope.Text = _intercept.Text = _timeWindow.Text = string.Empty;
            return null;
        }
        if (chosen.Count == 0)
        {
            await MessageDlg.Show(this, string.Format(CultureInfo.CurrentCulture, "The {0} calculator cannot score any of the peptides.", result.Calculator.Name));
            return null;
        }
        _statistics = result.Statistics;
        if (result.Regression != null)
        {
            if (result.Regression.Conversion is RegressionLineElement line)
            {
                _slope.Text = line.Slope.ToString(CultureInfo.CurrentCulture);
                _intercept.Text = line.Intercept.ToString(CultureInfo.CurrentCulture);
            }
            _timeWindow.Text = string.Format(CultureInfo.CurrentCulture, @"{0:F01}", result.Regression.TimeWindow);
        }
        ShowPeptideCount(result.PeptideCount);
        if (calculator == null)
        {
            LoadCalculators(result.Calculator.Name);
            _autoCalc.IsEnabled = result.Calculator is RCalcIrt;
        }
        return chosen;
    }

    /// <summary>
    /// Opens the databases of the calculators which are not open yet, in place, and keeps them open in the user's
    /// settings. Gives false when the user canceled it.
    /// </summary>
    private async Task<bool> InitializeCalculators(RetentionScoreCalculatorSpec[] calculators)
    {
        if (calculators.All(calculator => calculator.IsUsable))
            return true;
        RetentionScoreCalculatorSpec[] initialized = calculators;
        var broker = new ProgressWaitBroker(monitor => initialized = RTScoreCalculatorList.Initialize(calculators, monitor));
        if (!await LongWaitDlg.PerformWork(this, "Initializing", "Initializing calculators", broker.PerformWork))
            return false;
        for (int i = 0; i < calculators.Length; i++)
        {
            Settings.Default.RTScoreCalculatorList = Settings.Default.RTScoreCalculatorList.SetInitializedValue(calculators[i], initialized[i]);
            calculators[i] = initialized[i];
        }
        return true;
    }

    /// <summary>As EditRTDlg.ShowGraph: the measured times against the calculator's scores, with the best line and the one entered.</summary>
    private async Task ShowGraph()
    {
        if (SelectedCalculator is not { } calculator || GetPeptides() is not { } peptides)
            return;
        var calculators = new[] { calculator };
        if (!await InitializeCalculators(calculators))
            return;
        calculator = calculators[0];
        if (!TryGetDecimal(_slope, "Slope", out double slope) || !TryGetDecimal(_intercept, "Intercept", out double intercept))
            return;
        var times = peptides.Select(peptide => peptide.RetentionTime).ToArray();
        var scores = peptides.Select(peptide => calculator.ScoreSequence(peptide.PeptideSequence) ?? calculator.UnknownScore).ToArray();
        var statTimes = new Statistics(times);
        var statScores = new Statistics(scores);
        await new GraphRegression(new[]
        {
            new GraphRegression.Data("Retention Times by Score", calculator.Name, "Measured Time", scores, times,
                new RegressionLine(statTimes.Slope(statScores), statTimes.Intercept(statScores)), new RegressionLine(slope, intercept)),
        }).ShowDialog(this);
    }

    #endregion

    /// <summary>As EditRTDlg.OkDialog.</summary>
    private void OkDialog()
    {
        string name = (_name.Text ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            ShowError("Name cannot be empty.", _name);
            return;
        }
        if (_existingNames.Contains(name))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The retention time regression {0} already exists.", name), _name);
            return;
        }
        double? slope = null, intercept = null;
        if (_autoCalc.IsChecked != true)
        {
            if (!TryGetDecimal(_slope, "Slope", out double slopeValue) || !TryGetDecimal(_intercept, "Intercept", out double interceptValue))
                return;
            slope = slopeValue;
            intercept = interceptValue;
        }
        if (!TryGetDecimal(_timeWindow, "Time window", out double window))
            return;
        if (window <= 0)
        {
            ShowError("Time window must be greater than 0.", _timeWindow);
            return;
        }
        if (SelectedCalculator is not { } calculator)
        {
            ShowError("Retention time prediction requires a calculator algorithm.", _calculator);
            return;
        }
        if (GetPeptides() is not { } peptides)
            return;
        Close(new RetentionTimeRegression(name, calculator, slope, intercept, window, peptides));
    }

    private bool TryGetDecimal(TextBox textBox, string label, out double value)
    {
        if (double.TryParse(textBox.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            return true;
        ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", label), textBox);
        return false;
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}

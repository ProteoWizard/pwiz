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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edit Retention Time Predictor, as Skyline's EditRTDlg: the name, the calculator, chosen from the user's
/// calculators or added or edited from the list, the slope and intercept or a regression calculated from the
/// measured peptides, and the time window. A new predictor starts empty; the retention time regression graph's
/// Create Regression gives one made from measured times. Closes with the regression, or null when cancelled.
/// The calculators' Edit list, and editing and calculating from the measured peptides, are not here yet.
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
    private string? _calculatorLast;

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
        // A new predictor's regression is calculated unless the user enters it
        _autoCalc.IsChecked = regression == null || regression.IsAutoCalculated || line == null;
        if (line != null)
        {
            _slope.Text = line.Slope.ToString(CultureInfo.CurrentCulture);
            _intercept.Text = line.Intercept.ToString(CultureInfo.CurrentCulture);
        }
        if (regression != null)
            _timeWindow.Text = string.Format(CultureInfo.CurrentCulture, @"{0:F04}", regression.TimeWindow);
        _autoCalc.IsCheckedChanged += (_, _) => UpdateAutoCalc();
        UpdateAutoCalc();

        var peptideTimes = PeptideTimes;
        var statistics = regression != null && peptideTimes.Count > 0 ? regression.CalcStatistics(peptideTimes.ToList(), null) : null;
        var measured = new Button
        {
            Name = "labelRValue",
            IsEnabled = statistics != null,
            Content = string.Format(CultureInfo.CurrentCulture, "({0} peptides, R = {1})", peptideTimes.Count,
                Math.Round(statistics?.R ?? 0, RetentionTimeRegression.ThresholdPrecision)),
        };

        if (statistics != null)
            measured.Click += (_, _) => _ = new RTDetails(statistics).ShowDialog(this);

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
        fields.Children.Add(new TextBlock { Text = "Measured peptides:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(measured);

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
    }

    /// <summary>Asks for files, for the editor of the calculators.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    private IList<MeasuredRetentionTime> PeptideTimes =>
        _regression?.PeptideTimes ?? (IList<MeasuredRetentionTime>)Array.Empty<MeasuredRetentionTime>();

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
        _calculatorLast = selected;
        _calculator.ItemsSource = names.Concat(new[] { ADD_ITEM, EDIT_CURRENT }).ToList();
        _calculator.SelectedItem = selected;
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
            _calculatorLast = chosen;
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
            if (task.Result is { } edited)
                LoadCalculators(edited.Name);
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

    private void UpdateAutoCalc()
    {
        _slope.IsEnabled = _intercept.IsEnabled = _autoCalc.IsChecked != true;
    }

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
        Close(new RetentionTimeRegression(name, calculator, slope, intercept, window, PeptideTimes));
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

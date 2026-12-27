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
using pwiz.Skyline.Properties;

namespace pwiz.SkylineAvalonia.Controls.GroupComparison;

/// <summary>
/// As Skyline's VolcanoPlotPropertiesDlg: the fold change and adjusted p-value cutoffs the volcano plots draw, as
/// log 2 fold change and -log 10 p-value, or, with Log unchecked, as a fold change and a p-value. The plots show
/// each change as it is typed; Cancel puts back the cutoffs there were. OK closes the dialog with true. Filtering
/// out the points that fail the cutoffs is not here.
/// </summary>
internal sealed class VolcanoPlotPropertiesDlg : Window
{
    private const string FORMAT = "0.######";

    private readonly TextBox _foldChange = new() { Width = 100 };
    private readonly TextBlock _foldChangeUnit = new() { Text = "Log2", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _pValue = new() { Width = 100 };
    private readonly TextBlock _pValueUnit = new() { Text = "-Log10", VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _log = new() { Content = "Log", IsChecked = true };
    private readonly CheckBox _filter = new() { Name = "checkBoxFilter", Content = "Filter insignificant points" };
    private readonly bool _oldFilter;
    private readonly double _oldLog2FoldChangeCutoff;
    private readonly double _oldPValueCutoff;
    private readonly Action _preview;
    private bool _converting;
    private bool _accepted;

    /// <param name="preview">Draws the volcano plots again with the cutoffs in the settings.</param>
    public VolcanoPlotPropertiesDlg(Action preview)
    {
        _preview = preview;
        Title = "Volcano Plot Properties";
        Width = 300;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _oldLog2FoldChangeCutoff = Settings.Default.Log2FoldChangeCutoff;
        _oldPValueCutoff = Settings.Default.PValueCutoff;
        _foldChange.Text = double.IsNaN(_oldLog2FoldChangeCutoff) ? string.Empty : _oldLog2FoldChangeCutoff.ToString(FORMAT, CultureInfo.CurrentCulture);
        _pValue.Text = double.IsNaN(_oldPValueCutoff) ? string.Empty : _oldPValueCutoff.ToString(FORMAT, CultureInfo.CurrentCulture);
        if (!Settings.Default.VolcanoPlotPropertiesLog)
        {
            _log.IsChecked = false;
            ConvertLog(_foldChange, false, 2, false);
            ConvertLog(_pValue, false, 10, true);
            _foldChangeUnit.IsVisible = _pValueUnit.IsVisible = false;
        }
        _foldChange.TextChanged += (_, _) => Preview();
        _pValue.TextChanged += (_, _) => Preview();
        _log.IsCheckedChanged += (_, _) => LogChanged();
        _oldFilter = Settings.Default.FilterVolcanoPlotPoints;
        _filter.IsChecked = _oldFilter;
        _filter.IsCheckedChanged += (_, _) =>
        {
            Settings.Default.FilterVolcanoPlotPoints = _filter.IsChecked == true;
            _preview();
        };

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = "Fold change cutoff:" });
        var foldChangeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foldChangeRow.Children.Add(_foldChange);
        foldChangeRow.Children.Add(_foldChangeUnit);
        panel.Children.Add(foldChangeRow);
        panel.Children.Add(new TextBlock { Text = "Adjusted p value cutoff:" });
        var pValueRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        pValueRow.Children.Add(_pValue);
        pValueRow.Children.Add(_pValueUnit);
        panel.Children.Add(pValueRow);
        panel.Children.Add(_log);
        panel.Children.Add(_filter);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;

        // As VolcanoPlotProperties_FormClosing: closing other than by OK puts back the cutoffs there were
        Closed += (_, _) =>
        {
            if (!_accepted)
            {
                Settings.Default.Log2FoldChangeCutoff = _oldLog2FoldChangeCutoff;
                Settings.Default.PValueCutoff = _oldPValueCutoff;
                Settings.Default.FilterVolcanoPlotPoints = _oldFilter;
            }
            _preview();
        };
    }

    private bool IsLog => _log.IsChecked == true;

    private static bool TryParse(TextBox textBox, out double value) =>
        double.TryParse(textBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);

    // As VolcanoPlotPropertiesDlg.Preview: the cutoffs as typed so far, or none where a value is not valid
    private void Preview()
    {
        if (_converting)
            return;
        bool log = IsLog;
        Settings.Default.Log2FoldChangeCutoff = TryParse(_foldChange, out double foldChange) && (log || foldChange > 0)
            ? Math.Abs(log ? foldChange : ConvertBetweenLogs(foldChange, true, 2, false))
            : double.NaN;
        Settings.Default.PValueCutoff = TryParse(_pValue, out double pValue) && pValue >= 0 && (log || pValue <= 1)
            ? (log ? pValue : ConvertBetweenLogs(pValue, true, 10, true))
            : double.NaN;
        _preview();
    }

    // As VolcanoPlotPropertiesDlg.checkBoxLog_CheckedChanged
    private void LogChanged()
    {
        bool log = IsLog;
        _converting = true;
        ConvertLog(_foldChange, log, 2, false);
        ConvertLog(_pValue, log, 10, true);
        _converting = false;
        _foldChangeUnit.IsVisible = _pValueUnit.IsVisible = log;
        Preview();
    }

    private static double ConvertBetweenLogs(double value, bool log, int logBase, bool negate)
    {
        if (log)
        {
            value = Math.Log(value, logBase);
            if (negate)
                value = -value;
        }
        else
        {
            if (negate)
                value = -value;
            value = Math.Pow(logBase, value);
        }
        return value;
    }

    // As VolcanoPlotPropertiesDlg.UpdateTextBoxAndLabel: a value that cannot be converted is cleared
    private static void ConvertLog(TextBox textBox, bool log, int logBase, bool negate)
    {
        var text = textBox.Text;
        textBox.Text = string.Empty;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value))
            return;
        value = ConvertBetweenLogs(value, log, logBase, negate);
        if (!double.IsNaN(value) && !double.IsInfinity(value))
            textBox.Text = value.ToString(FORMAT, CultureInfo.CurrentCulture);
    }

    /// <summary>
    /// As VolcanoPlotPropertiesDlg.OkDialog: an empty cutoff is none; a fold change must be a number, positive
    /// unless a log, and a p-value from 0, at most 1 unless a log.
    /// </summary>
    private void OkDialog()
    {
        bool log = IsLog;
        double foldChange = double.NaN;
        if (!string.IsNullOrEmpty(_foldChange.Text) && (!TryParse(_foldChange, out foldChange) || !log && foldChange <= 0))
        {
            ShowError(log ? "Fold change cutoff must contain a decimal value." : "Fold change cutoff must be greater than 0.", _foldChange);
            return;
        }
        double pValue = double.NaN;
        if (!string.IsNullOrEmpty(_pValue.Text) && (!TryParse(_pValue, out pValue) || pValue < 0 || !log && pValue > 1))
        {
            ShowError(log ? "Adjusted p value cutoff must be greater than or equal to 0." : "Adjusted p value cutoff must be between 0 and 1.", _pValue);
            return;
        }
        Settings.Default.Log2FoldChangeCutoff = Math.Abs(log ? foldChange : ConvertBetweenLogs(foldChange, true, 2, false));
        Settings.Default.PValueCutoff = log ? pValue : ConvertBetweenLogs(pValue, true, 10, true);
        Settings.Default.VolcanoPlotPropertiesLog = log;
        _accepted = true;
        Close(true);
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}

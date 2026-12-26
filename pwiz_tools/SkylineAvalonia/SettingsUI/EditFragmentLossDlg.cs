/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Defines a neutral loss of a modification, as Skyline's EditFragmentLossDlg (Edit Loss): a chemical formula, or
/// monoisotopic and average masses, its charge, and when transitions with the loss are chosen. Closing with OK
/// gives the loss; Cancel gives null.
/// </summary>
internal sealed class EditFragmentLossDlg : Window
{
    private readonly IReadOnlyList<FragmentLoss> _existing;
    private readonly TextBox _formula = new() { Width = 220 };
    private readonly TextBox _averageLoss = new() { Width = 120 };
    private readonly TextBox _monoLoss = new() { Width = 120 };
    private readonly TextBox _charge = new() { Width = 60, Text = 0.ToString(CultureInfo.CurrentCulture) };
    private readonly ComboBox _includeLoss = new() { MinWidth = 160 };

    public EditFragmentLossDlg(FragmentLoss? loss, IReadOnlyList<FragmentLoss> existing)
    {
        _existing = existing;
        Title = "Edit Loss";
        Width = 300;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _includeLoss.ItemsSource = new[]
        {
            LossInclusion.Never.GetLocalizedString(),
            LossInclusion.Library.GetLocalizedString(),
            LossInclusion.Always.GetLocalizedString(),
        };
        _includeLoss.SelectedItem = (loss?.Inclusion ?? LossInclusion.Library).GetLocalizedString();
        if (loss != null)
        {
            _formula.Text = loss.Formula ?? string.Empty;
            _charge.Text = loss.Charge.ToString(CultureInfo.CurrentCulture);
            if (string.IsNullOrEmpty(loss.Formula))
            {
                _monoLoss.Text = FormatMass(loss.MonoisotopicMass);
                _averageLoss.Text = FormatMass(loss.AverageMass);
            }
        }
        UpdateMasses();
        _formula.TextChanged += (_, _) => UpdateMasses();

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        AddField(panel, "Loss chemical formula:", _formula);
        AddField(panel, "Average loss:", _averageLoss);
        AddField(panel, "Monoisotopic loss:", _monoLoss);
        AddField(panel, "Charge:", _charge);
        AddField(panel, "Include loss by default:", _includeLoss);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(panel);
        Content = dock;
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) });
        control.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(control);
    }

    private static string FormatMass(double mass) => mass == 0 ? string.Empty : mass.ToString(CultureInfo.CurrentCulture);

    private string FormulaText => _formula.Text?.Trim() ?? string.Empty;

    /// <summary>As FormulaBox: with a formula, its masses show and cannot be edited.</summary>
    private void UpdateMasses()
    {
        bool hasFormula = FormulaText.Length > 0;
        if (hasFormula || !_monoLoss.IsEnabled)
        {
            string mono = string.Empty, average = string.Empty;
            if (hasFormula)
            {
                try
                {
                    mono = FormatMass(FormulaMass(BioMassCalc.MONOISOTOPIC));
                    average = FormatMass(FormulaMass(BioMassCalc.AVERAGE));
                }
                catch (ArgumentException)
                {
                    // Not a formula yet: OK says what is wrong with it
                }
            }
            _monoLoss.Text = mono;
            _averageLoss.Text = average;
        }
        _monoLoss.IsEnabled = _averageLoss.IsEnabled = !hasFormula;
    }

    private double FormulaMass(BioMassCalc massCalc) => SequenceMassCalc.FormulaMass(massCalc, FormulaText, SequenceMassCalc.MassPrecision);

    /// <summary>As EditFragmentLossDlg.OkDialog.</summary>
    private void OkDialog()
    {
        string? formula = null;
        double? monoLoss = null;
        double? averageLoss = null;
        if (FormulaText.Length > 0)
        {
            formula = FormulaText;
            try
            {
                double massMono = FormulaMass(BioMassCalc.MONOISOTOPIC);
                double massAverage = FormulaMass(BioMassCalc.AVERAGE);
                if (Math.Min(massMono, massAverage) < FragmentLoss.MIN_LOSS_MASS)
                {
                    ShowError(string.Format(CultureInfo.CurrentCulture, "Neutral loss masses must be greater than or equal to {0}.", FragmentLoss.MIN_LOSS_MASS), _formula);
                    return;
                }
                if (Math.Max(massMono, massAverage) > FragmentLoss.MAX_LOSS_MASS)
                {
                    ShowError(string.Format(CultureInfo.CurrentCulture, "Neutral loss masses must be less than or equal to {0}.", FragmentLoss.MAX_LOSS_MASS), _formula);
                    return;
                }
            }
            catch (ArgumentException x)
            {
                ShowError(x.Message, _formula);
                return;
            }
        }
        else if (string.IsNullOrWhiteSpace(_monoLoss.Text) && string.IsNullOrWhiteSpace(_averageLoss.Text))
        {
            ShowError("Please specify a formula or constant masses.", _formula);
            return;
        }
        else
        {
            if (!TryGetNumber(_monoLoss, "Monoisotopic loss", FragmentLoss.MIN_LOSS_MASS, FragmentLoss.MAX_LOSS_MASS, out var mass))
                return;
            monoLoss = mass;
            if (!TryGetNumber(_averageLoss, "Average loss", FragmentLoss.MIN_LOSS_MASS, FragmentLoss.MAX_LOSS_MASS, out mass))
                return;
            averageLoss = mass;
        }
        if (!int.TryParse(_charge.Text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var charge))
        {
            ShowError("Charge must contain an integer.", _charge);
            return;
        }
        if (Math.Abs(charge) > Transition.MAX_PRODUCT_CHARGE)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "Charge must be between {0} and {1}.", -Transition.MAX_PRODUCT_CHARGE, Transition.MAX_PRODUCT_CHARGE), _charge);
            return;
        }

        var inclusion = LossInclusionExtension.GetEnum(_includeLoss.SelectedItem as string, LossInclusion.Library);
        var loss = new FragmentLoss(formula, monoLoss, averageLoss, inclusion).ChangeCharge(charge);
        if (_existing.Contains(loss))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The loss '{0}' already exists", loss), _formula);
            return;
        }
        Close(loss);
    }

    private bool TryGetNumber(TextBox textBox, string name, double min, double max, out double value)
    {
        string? message = null;
        if (!double.TryParse(textBox.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            message = string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name);
        else if (value < min)
            message = string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, min);
        else if (value > max)
            message = string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max);
        if (message == null)
            return true;
        ShowError(message, textBox);
        return false;
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDlg.Show(this, message);
    }
}

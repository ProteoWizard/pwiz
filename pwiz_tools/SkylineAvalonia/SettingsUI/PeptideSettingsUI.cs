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
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Model.GroupComparison;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// The peptide settings, as Skyline's PeptideSettingsUI (Peptide Settings). Only its Quantification tab is
/// here: the regression fit, normalization method, simple precursor ratios, regression weighting, MS level,
/// units, the figures of merit (how the LOD is calculated, the max LOQ CV and bias), and the qualitative ion
/// ratio threshold. Closing with OK gives the quantification settings as chosen, which
/// <see cref="ChangeDocument"/> puts into a document; Cancel gives null.
/// </summary>
internal sealed class PeptideSettingsUI : Window
{
    /// <summary>The tabs this dialog has, of Skyline's.</summary>
    public enum TABS { Quantification }

    // As PeptideSettingsUI._quantMsLevels, which the MS level choices All, 1 and 2 stand for
    private static readonly int?[] QUANT_MS_LEVELS = { null, 1, 2 };

    private readonly SrmDocument _document;
    private readonly QuantificationSettings _quantification;
    private readonly TabControl _tabs = new();
    private readonly ComboBox _regressionFit = new() { MinWidth = 220 };
    private readonly ComboBox _normalizationMethod = new() { MinWidth = 220 };
    private readonly CheckBox _simpleRatios = new() { Content = "Simple precursor ratios" };
    private readonly ComboBox _regressionWeighting = new() { MinWidth = 220 };
    private readonly ComboBox _msLevel = new() { MinWidth = 100 };
    private readonly TextBox _units = new() { MinWidth = 220 };
    private readonly ComboBox _lodMethod = new() { MinWidth = 220 };
    private readonly TextBox _maxLoqCv = new() { Width = 70 };
    private readonly TextBox _maxLoqBias = new() { Width = 70 };
    private readonly TextBox _ionRatioThreshold = new() { Width = 70 };
    private bool _loading;

    public PeptideSettingsUI(SrmDocument document, TABS? tab = null)
    {
        _document = document;
        _quantification = document.Settings.PeptideSettings.Quantification;
        Title = "Peptide Settings";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _loading = true;
        try
        {
            _regressionFit.ItemsSource = RegressionFit.All.ToList();
            _regressionFit.SelectedItem = _quantification.RegressionFit;
            _normalizationMethod.ItemsSource = NormalizationMethods(_quantification.NormalizationMethod);
            _normalizationMethod.SelectedItem = _quantification.NormalizationMethod ?? NormalizationMethod.NONE;
            _simpleRatios.IsChecked = _quantification.SimpleRatios;
            _regressionWeighting.ItemsSource = RegressionWeighting.All.ToList();
            _regressionWeighting.SelectedItem = _quantification.RegressionWeighting;
            _msLevel.ItemsSource = new[] { "All", "1", "2" };
            _msLevel.SelectedIndex = Math.Max(0, Array.IndexOf(QUANT_MS_LEVELS, _quantification.MsLevel));
            _units.Text = _quantification.Units ?? string.Empty;
            UpdateLodOptions(_quantification.LodCalculation ?? LodCalculation.NONE);
            _maxLoqCv.Text = Format(_quantification.MaxLoqCv);
            _maxLoqBias.Text = Format(_quantification.MaxLoqBias);
            _ionRatioThreshold.Text = Format(_quantification.QualitativeIonRatioThreshold);
        }
        finally
        {
            _loading = false;
        }
        _regressionFit.SelectionChanged += (_, _) => RegressionFitChanged();

        _tabs.ItemsSource = new[]
        {
            new TabItem { Header = "Quantification", Content = CreateQuantificationTab() },
        };
        if (tab.HasValue)
            _tabs.SelectedIndex = (int)tab.Value;

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(_tabs);
        Content = panel;
    }

    private static string Format(double? value) => value?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;

    private Control CreateQuantificationTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        void AddField(string label, Control control, string? unit = null)
        {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) });
            if (unit == null)
            {
                control.HorizontalAlignment = HorizontalAlignment.Left;
                panel.Children.Add(control);
                return;
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            row.Children.Add(control);
            row.Children.Add(new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(row);
        }
        AddField("Regression fit:", _regressionFit);
        AddField("Normalization method:", _normalizationMethod);
        panel.Children.Add(_simpleRatios);
        AddField("Regression weighting:", _regressionWeighting);
        AddField("MS level", _msLevel);
        AddField("Units", _units);

        var figuresOfMerit = new StackPanel { Spacing = 3, Margin = new Thickness(8, 0, 0, 0) };
        panel.Children.Add(new TextBlock { Text = "Figures of merit", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        var merit = panel;
        panel = figuresOfMerit;
        AddField("Calculate LOD by:", _lodMethod);
        AddField("Max LOQ CV:", _maxLoqCv, "%");
        AddField("Max LOQ bias:", _maxLoqBias, "%");
        panel = merit;
        panel.Children.Add(figuresOfMerit);
        AddField("Qualitative ion ratio threshold:", _ionRatioThreshold, "%");
        return panel;
    }

    /// <summary>
    /// As PeptideSettingsUI.UpdateComboNormalizationMethod: the methods the document can use, and the one
    /// it uses, by their names, as "Ratio to Global Standards".
    /// </summary>
    private List<NormalizationMethod> NormalizationMethods(NormalizationMethod? current)
    {
        var methods = NormalizationMethod.ListNormalizationMethods(_document).Distinct().ToList();
        current ??= NormalizationMethod.NONE;
        if (!methods.Contains(current))
            methods.Add(current);
        return methods;
    }

    public NormalizationMethod QuantNormalizationMethod
    {
        get => _normalizationMethod.SelectedItem as NormalizationMethod ?? NormalizationMethod.NONE;
        set => _normalizationMethod.SelectedItem = value;
    }

    public RegressionFit? QuantRegressionFit => _regressionFit.SelectedItem as RegressionFit;

    /// <summary>
    /// As comboRegressionFit_SelectedIndexChanged: the LOD choices follow the fit, and choosing Bilinear
    /// chooses the LOD calculation and max LOQ CV it is meant to be used with.
    /// </summary>
    private void RegressionFitChanged()
    {
        if (_loading)
            return;
        UpdateLodOptions(_lodMethod.SelectedItem as LodCalculation);
        if (Equals(_regressionFit.SelectedItem, RegressionFit.BILINEAR) && !Equals(_quantification.RegressionFit, RegressionFit.BILINEAR))
        {
            if (LodCalculation.NONE.Equals(_lodMethod.SelectedItem))
                _lodMethod.SelectedItem = LodCalculation.TURNING_POINT_STDERR;
            if (string.IsNullOrWhiteSpace(_maxLoqCv.Text))
                _maxLoqCv.Text = 20.ToString(CultureInfo.CurrentCulture);
        }
    }

    private void UpdateLodOptions(LodCalculation? current)
    {
        var options = LodCalculation.ForRegressionFit(_regressionFit.SelectedItem as RegressionFit).ToList();
        _lodMethod.ItemsSource = options;
        _lodMethod.SelectedItem = current != null && options.Contains(current) ? current : LodCalculation.NONE;
    }

    /// <summary>
    /// As PeptideSettingsUI.ValidateNewSettings for the Quantification tab: the settings as chosen, or null
    /// after saying what is wrong.
    /// </summary>
    public QuantificationSettings? GetQuantificationSettings()
    {
        var quantification = QuantificationSettings.DEFAULT
            .ChangeNormalizationMethod(QuantNormalizationMethod)
            .ChangeRegressionWeighting(_regressionWeighting.SelectedItem as RegressionWeighting)
            .ChangeRegressionFit(_regressionFit.SelectedItem as RegressionFit)
            .ChangeMsLevel(QUANT_MS_LEVELS[Math.Max(0, _msLevel.SelectedIndex)])
            .ChangeUnits(_units.Text)
            .ChangeLodCalculation(_lodMethod.SelectedItem as LodCalculation);
        if (Equals(quantification.LodCalculation, LodCalculation.TURNING_POINT) &&
            !Equals(quantification.RegressionFit, RegressionFit.BILINEAR))
        {
            ShowError("In order to use the \"Bilinear turning point\" method of LOD calculation, \"Regression fit\" must be set to \"Bilinear\".", _lodMethod);
            return null;
        }
        if (!TryGetValue(_maxLoqBias, "Max LOQ bias", out var maxLoqBias))
            return null;
        if (maxLoqBias.HasValue)
            quantification = quantification.ChangeMaxLoqBias(maxLoqBias);
        if (!TryGetValue(_maxLoqCv, "Max LOQ CV", out var maxLoqCv))
            return null;
        if (maxLoqCv.HasValue)
            quantification = quantification.ChangeMaxLoqCv(maxLoqCv);
        if (!TryGetValue(_ionRatioThreshold, "Qualitative ion ratio threshold", out var ionRatioThreshold))
            return null;
        if (ionRatioThreshold.HasValue)
            quantification = quantification.ChangeQualitativeIonRatioThreshold(ionRatioThreshold);
        return quantification.ChangeSimpleRatios(_simpleRatios.IsChecked == true);
    }

    /// <summary>As MessageBoxHelper.ValidateDecimalTextBox with a minimum of 0, for a box that may be left empty.</summary>
    private bool TryGetValue(TextBox textBox, string name, out double? value)
    {
        value = null;
        var text = textBox.Text?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return true;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var number))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name), textBox);
            return false;
        }
        if (number < 0)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, 0), textBox);
            return false;
        }
        value = number;
        return true;
    }

    /// <summary>The document with the quantification settings as chosen, as PeptideSettingsUI.OkDialog changes it.</summary>
    public static SrmDocument ChangeDocument(SrmDocument document, QuantificationSettings quantification)
    {
        var peptideSettings = document.Settings.PeptideSettings;
        if (Equals(peptideSettings.Quantification, quantification))
            return document;
        return document.ChangeSettings(document.Settings.ChangePeptideSettings(peptideSettings.ChangeAbsoluteQuantification(quantification)));
    }

    private void OkDialog()
    {
        var quantification = GetQuantificationSettings();
        if (quantification != null)
            Close(quantification);
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}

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
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// As Skyline's RTChartPropertyDlg, AreaChartPropertyDlg and MassErrorChartPropertyDlg: the axis limits of the
/// summary graphs, whether their CVs show as decimals or percents, and the size of their text. An empty limit is
/// none. OK saves them to the settings and closes the dialog with true.
/// </summary>
internal abstract class ChartPropertyDlg : Window
{
    // As GraphFontSize's sizes
    private static readonly (string Name, float PointSize)[] FONT_SIZES =
    {
        ("x-small", 8), ("small", 10), ("normal", 12), ("large", 14), ("x-large", 16),
    };

    private readonly TextBox _maxCv = new() { Width = 80 };
    private readonly TextBlock _cvPercent = new() { Text = "%", VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _decimalCv = new() { Content = "Display decimal CV values" };
    private readonly ComboBox _fontSize = new() { Width = 120 };

    protected ChartPropertyDlg(string title)
    {
        Title = title;
        Width = 320;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
    }

    private bool _hasCv;

    /// <summary>
    /// Lays the dialog out: the graph's own limit fields, then the maximum CV and whether CVs show as decimals,
    /// unless maxCv is null, then the text size, then any <paramref name="extraFields"/>.
    /// </summary>
    protected void CreateContent(string? dimensionsTitle, IEnumerable<Control> limitFields, double? maxCv,
        IEnumerable<Control>? extraFields = null)
    {
        _hasCv = maxCv.HasValue;
        _decimalCv.IsChecked = Settings.Default.PeakDecimalCv;
        _cvPercent.IsVisible = !Settings.Default.PeakDecimalCv;
        _maxCv.Text = FormatLimit(maxCv ?? 0);
        _decimalCv.IsCheckedChanged += (_, _) => DecimalCvChanged();
        foreach (var (name, _) in FONT_SIZES)
            _fontSize.Items.Add(name);
        int fontIndex = Array.FindIndex(FONT_SIZES, size => size.PointSize == FontSizeSetting);
        _fontSize.SelectedIndex = fontIndex >= 0 ? fontIndex : 2;

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 4 };
        if (dimensionsTitle != null)
            panel.Children.Add(new TextBlock { Text = dimensionsTitle, FontWeight = Avalonia.Media.FontWeight.SemiBold });
        foreach (var field in limitFields)
            panel.Children.Add(field);
        if (_hasCv)
        {
            panel.Children.Add(Field("Maximum CV:", _maxCv, _cvPercent));
            panel.Children.Add(_decimalCv);
        }
        panel.Children.Add(new TextBlock { Text = "Font size:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_fontSize);
        foreach (var field in extraFields ?? Enumerable.Empty<Control>())
            panel.Children.Add(field);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>A label above a text box and the unit after it.</summary>
    protected static Control Field(string label, TextBox textBox, TextBlock unit)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        row.Children.Add(textBox);
        row.Children.Add(unit);
        var field = new StackPanel { Spacing = 2 };
        field.Children.Add(new TextBlock { Text = label });
        field.Children.Add(row);
        return field;
    }

    protected static string FormatLimit(double value) =>
        value != 0 ? value.ToString(CultureInfo.CurrentCulture) : string.Empty;

    private bool IsDecimalCv => _decimalCv.IsChecked == true;

    // As cbDecimalCvs_CheckedChanged: the maximum CV is converted between a decimal and a percent
    private void DecimalCvChanged()
    {
        _cvPercent.IsVisible = !IsDecimalCv;
        if (double.TryParse(_maxCv.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double maxCv))
            _maxCv.Text = (maxCv * (IsDecimalCv ? 0.01 : 100)).ToString(CultureInfo.CurrentCulture);
    }

    /// <summary>
    /// As MessageBoxHelper.ValidateDecimalTextBox: an empty field is 0, otherwise a number from min to max, or
    /// null after telling the user it is not.
    /// </summary>
    protected double? ValidateLimit(TextBox textBox, string name, double min, double max)
    {
        if (string.IsNullOrEmpty(textBox.Text))
            return 0;
        string? error = null;
        if (!double.TryParse(textBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value))
            error = string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name);
        else if (value < min)
            error = string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, min);
        else if (value > max)
            error = string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max);
        if (error == null)
            return value;
        ShowFieldError(textBox, error);
        return null;
    }

    /// <summary>Puts the focus on <paramref name="textBox"/> and says what is wrong with it.</summary>
    protected void ShowFieldError(TextBox textBox, string error)
    {
        textBox.Focus();
        _ = MessageDialog.ShowAsync(this, error, MainWindow.AppName);
    }

    /// <summary>The setting that holds the graphs' text size.</summary>
    protected virtual float FontSizeSetting
    {
        get => Settings.Default.AreaFontSize;
        set => Settings.Default.AreaFontSize = value;
    }

    /// <summary>Checks the graph's own limits and, when they are valid, saves them.</summary>
    protected abstract bool ValidateAndSaveLimits(double maxCv);

    private void OkDialog()
    {
        // As OkDialog: a CV is at most 500%, or 5 as a decimal
        var maxCv = _hasCv ? ValidateLimit(_maxCv, "Maximum CV", 0, IsDecimalCv ? 5 : 500) : 0;
        if (maxCv == null || !ValidateAndSaveLimits(maxCv.Value))
            return;
        if (_hasCv)
            Settings.Default.PeakDecimalCv = IsDecimalCv;
        FontSizeSetting = FONT_SIZES[Math.Max(0, _fontSize.SelectedIndex)].PointSize;
        Close(true);
    }
}

/// <summary>As Skyline's RTChartPropertyDlg: the retention time graphs' time and CV limits and text size.</summary>
internal sealed class RTChartPropertyDlg : ChartPropertyDlg
{
    private readonly TextBox _maxTime = new() { Width = 80, Text = FormatLimit(Settings.Default.PeakTimeMax) };
    private readonly TextBox _minTime = new() { Width = 80, Text = FormatLimit(Settings.Default.PeakTimeMin) };

    public RTChartPropertyDlg() : base("Retention Time Graph Properties")
    {
        CreateContent("Graph time dimensions:", new[]
        {
            Field("Maximum time:", _maxTime, new TextBlock { Text = "min", VerticalAlignment = VerticalAlignment.Center }),
            Field("Minimum time:", _minTime, new TextBlock { Text = "min", VerticalAlignment = VerticalAlignment.Center }),
        }, Settings.Default.PeakTimeMaxCv);
    }

    protected override bool ValidateAndSaveLimits(double maxCv)
    {
        var maxTime = ValidateLimit(_maxTime, "Maximum time", 5, 1000);
        if (maxTime == null)
            return false;
        var minTime = ValidateLimit(_minTime, "Minimum time", 0, 1000);
        if (minTime == null)
            return false;
        Settings.Default.PeakTimeMax = maxTime.Value;
        Settings.Default.PeakTimeMin = minTime.Value;
        Settings.Default.PeakTimeMaxCv = maxCv;
        return true;
    }
}

/// <summary>
/// As Skyline's AreaChartPropertyDlg: the peak area graphs' area and CV limits and text size. The dot product
/// display options are not here.
/// </summary>
internal sealed class AreaChartPropertyDlg : ChartPropertyDlg
{
    // As DotProductDisplayOption: the persisted value and the text Skyline shows for it
    private static readonly (string Value, string Text)[] DOTP_DISPLAY_TYPES =
    {
        ("none", "None"), ("label", "Labels"), ("line", "Line"),
    };

    private readonly TextBox _maxArea = new() { Width = 120, Text = FormatLimit(Settings.Default.PeakAreaMaxArea) };
    private readonly ComboBox _dotpDisplayType = new() { Width = 120 };
    private readonly CheckBox _showDotpCutoff = new() { Content = "Show cutoff value", IsChecked = Settings.Default.PeakAreaDotpCutoffShow };
    private readonly TextBlock _cutoffLabel = new() { Text = "Cutoff Values:" };
    // As the rows of dataGridDotpCutoffValues: library, isotope distribution and ratio to label dot products
    private readonly (string Label, TextBox TextBox)[] _cutoffs =
    {
        ("dotp", new TextBox { Width = 80, Text = Settings.Default.PeakAreaDotpCutoffValue.ToString(CultureInfo.CurrentCulture) }),
        ("idotp", new TextBox { Width = 80, Text = Settings.Default.PeakAreaIDotpCutoffValue.ToString(CultureInfo.CurrentCulture) }),
        ("rdotp", new TextBox { Width = 80, Text = Settings.Default.PeakAreaRDotpCutoffValue.ToString(CultureInfo.CurrentCulture) }),
    };

    public AreaChartPropertyDlg() : base("Area Graph Properties")
    {
        foreach (var (_, text) in DOTP_DISPLAY_TYPES)
            _dotpDisplayType.Items.Add(text);
        int displayIndex = Array.FindIndex(DOTP_DISPLAY_TYPES, type => type.Value == Settings.Default.PeakAreaDotpDisplay);
        _dotpDisplayType.SelectedIndex = displayIndex >= 0 ? displayIndex : 0;
        _dotpDisplayType.SelectionChanged += (_, _) => EnableCutoffs();
        _showDotpCutoff.IsCheckedChanged += (_, _) => EnableCutoffs();
        var dotProduct = new List<Control>
        {
            new TextBlock { Text = "Dot Product Display:", FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) },
            new TextBlock { Text = "Display Type:" },
            _dotpDisplayType,
            _showDotpCutoff,
            _cutoffLabel,
        };
        foreach (var (label, textBox) in _cutoffs)
            dotProduct.Add(Field(label + ":", textBox, new TextBlock()));
        CreateContent("Graph area dimensions:", new[]
        {
            Field("Maximum area:", _maxArea, new TextBlock()),
        }, Settings.Default.PeakAreaMaxCv, dotProduct);
        EnableCutoffs();
    }

    private string DotpDisplay => DOTP_DISPLAY_TYPES[Math.Max(0, _dotpDisplayType.SelectedIndex)].Value;

    // As SetDisplayType and cbShowDotpCutoff_CheckedChanged: cutoffs apply only to the dot product line
    private void EnableCutoffs()
    {
        bool line = DotpDisplay == "line";
        _showDotpCutoff.IsEnabled = line;
        bool cutoffs = line && _showDotpCutoff.IsChecked == true;
        _cutoffLabel.IsEnabled = cutoffs;
        foreach (var (_, textBox) in _cutoffs)
            textBox.IsEnabled = cutoffs;
    }

    protected override bool ValidateAndSaveLimits(double maxCv)
    {
        var maxArea = ValidateLimit(_maxArea, "Maximum area", 5, double.MaxValue);
        if (maxArea == null)
            return false;
        // As OkDialog: each cutoff, when shown, is a decimal from 0 to 1
        var cutoffValues = new float[_cutoffs.Length];
        bool showCutoff = _showDotpCutoff.IsChecked == true;
        for (int i = 0; showCutoff && i < _cutoffs.Length; i++)
        {
            var (label, textBox) = _cutoffs[i];
            if (!float.TryParse(textBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out cutoffValues[i]))
            {
                ShowFieldError(textBox, $"{label} must contain a decimal value.");
                return false;
            }
            if (cutoffValues[i] < 0 || cutoffValues[i] > 1)
            {
                ShowFieldError(textBox, $"{label} must be between 0 and 1.");
                return false;
            }
        }
        Settings.Default.PeakAreaMaxArea = maxArea.Value;
        Settings.Default.PeakAreaMaxCv = maxCv;
        Settings.Default.PeakAreaDotpDisplay = DotpDisplay;
        Settings.Default.PeakAreaDotpCutoffShow = showCutoff;
        if (showCutoff)
        {
            Settings.Default.PeakAreaDotpCutoffValue = cutoffValues[0];
            Settings.Default.PeakAreaIDotpCutoffValue = cutoffValues[1];
            Settings.Default.PeakAreaRDotpCutoffValue = cutoffValues[2];
        }
        return true;
    }
}

/// <summary>As Skyline's MassErrorChartPropertyDlg: the mass error graphs' limits and text size.</summary>
internal sealed class MassErrorChartPropertyDlg : ChartPropertyDlg
{
    private readonly TextBox _maxError = new() { Width = 80, Text = FormatLimit(Settings.Default.MaxMassError) };
    private readonly TextBox _minError = new() { Width = 80, Text = FormatLimit(Settings.Default.MinMassError) };

    public MassErrorChartPropertyDlg() : base("Mass Error Graph Properties")
    {
        CreateContent("Graph area dimensions:", new[]
        {
            Field("Maximum mass error:", _maxError, new TextBlock()),
            Field("Minimum mass error:", _minError, new TextBlock()),
        }, null);
    }

    // As OkDialog: the minimum is at most 0 and the maximum at least 0
    protected override bool ValidateAndSaveLimits(double maxCv)
    {
        var min = ValidateLimit(_minError, "Minimum mass error", double.MinValue, 0);
        if (min == null)
            return false;
        var max = ValidateLimit(_maxError, "Maximum mass error", 0, double.MaxValue);
        if (max == null)
            return false;
        Settings.Default.MinMassError = min.Value;
        Settings.Default.MaxMassError = max.Value;
        return true;
    }
}

/// <summary>As Skyline's SpectrumChartPropertyDlg: the width of the spectrum graphs' lines and their text size.</summary>
internal sealed class SpectrumChartPropertyDlg : ChartPropertyDlg
{
    private readonly TextBox _lineWidth = new() { Width = 60, Text = Settings.Default.SpectrumLineWidth.ToString(CultureInfo.CurrentCulture) };

    public SpectrumChartPropertyDlg() : base("Spectrum Graph Properties")
    {
        CreateContent(null, new[] { Field("Line width:", _lineWidth, new TextBlock()) }, null);
    }

    protected override float FontSizeSetting
    {
        get => Settings.Default.SpectrumFontSize;
        set => Settings.Default.SpectrumFontSize = value;
    }

    // As OkDialog: a whole number from 1 to 5
    protected override bool ValidateAndSaveLimits(double maxCv)
    {
        var lineWidth = ValidateLimit(_lineWidth, "Line width", 1, 5);
        if (lineWidth == null)
            return false;
        if (string.IsNullOrEmpty(_lineWidth.Text) || lineWidth.Value != Math.Floor(lineWidth.Value))
        {
            _lineWidth.Focus();
            _ = MessageDialog.ShowAsync(this, "Line width must contain an integer.", MainWindow.AppName);
            return false;
        }
        Settings.Default.SpectrumLineWidth = (int)lineWidth.Value;
        return true;
    }
}

/// <summary>
/// As Skyline's ChromChartPropertyDlg: the chromatogram graphs' line width, text size, Best Peak time range,
/// intensity limits and the digits of the retention times they label. Show multiple peptides is not here.
/// </summary>
internal sealed class ChromChartPropertyDlg : ChartPropertyDlg
{
    // As GraphChromatogram.DEFAULT_PEAK_RELATIVE_WINDOW
    private const double DEFAULT_PEAK_RELATIVE_WINDOW = 3.4;

    private readonly TextBox _lineWidth = new() { Width = 60, Text = Settings.Default.ChromatogramLineWidth.ToString(CultureInfo.CurrentCulture) };
    private readonly TextBox _timeRange = new() { Width = 80 };
    private readonly CheckBox _relative = new() { Content = "Peak width relative" };
    private readonly CheckBox _showMultiplePeptides = new() { Content = "Show multiple peptides", IsChecked = Settings.Default.AllowMultiplePeptideSelection };
    private readonly TextBox _minIntensity = new() { Width = 120, Text = FormatLimit(Settings.Default.ChromatogramMinIntensity) };
    private readonly TextBox _maxIntensity = new() { Width = 120, Text = FormatLimit(Settings.Default.ChromatogramMaxIntensity) };
    private readonly NumericUpDown _rtDigits = new() { Width = 120, Minimum = 1, Maximum = 4, Increment = 1, FormatString = "0" };

    public ChromChartPropertyDlg() : base("Chromatogram Graph Properties")
    {
        // As the constructor: no time range is the default relative one
        if (Settings.Default.ChromatogramTimeRange == 0)
        {
            Settings.Default.ChromatogramTimeRange = DEFAULT_PEAK_RELATIVE_WINDOW;
            Settings.Default.ChromatogramTimeRangeRelative = true;
        }
        _timeRange.Text = Settings.Default.ChromatogramTimeRange.ToString(CultureInfo.CurrentCulture);
        _relative.IsChecked = Settings.Default.ChromatogramTimeRangeRelative;
        _rtDigits.Value = Math.Min(Math.Max(1, Settings.Default.ChromatogramDisplayRTDigits), 4);
        var minutes = new TextBlock { Text = "minutes", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        _relative.IsCheckedChanged += (_, _) => minutes.IsVisible = _relative.IsChecked != true;
        minutes.IsVisible = _relative.IsChecked != true;
        var rtDigits = new StackPanel { Spacing = 2 };
        rtDigits.Children.Add(new TextBlock { Text = "Retention time annotation digits:" });
        rtDigits.Children.Add(_rtDigits);
        CreateContent("Graph area dimensions:", new Control[]
        {
            Field("Line width:", _lineWidth, new TextBlock()),
            Field("Best peak time range:", _timeRange, minutes),
            _relative,
            Field("Minimum Intensity:", _minIntensity, new TextBlock()),
            Field("Maximum Intensity:", _maxIntensity, new TextBlock()),
            rtDigits,
            _showMultiplePeptides,
        }, null);
    }

    protected override float FontSizeSetting
    {
        get => Settings.Default.ChromatogramFontSize;
        set => Settings.Default.ChromatogramFontSize = value;
    }

    protected override bool ValidateAndSaveLimits(double maxCv)
    {
        var lineWidth = ValidateLimit(_lineWidth, "Line width", 1, 5);
        if (lineWidth == null)
            return false;
        if (string.IsNullOrEmpty(_lineWidth.Text) || lineWidth.Value != Math.Floor(lineWidth.Value))
        {
            _lineWidth.Focus();
            _ = MessageDialog.ShowAsync(this, "Line width must contain an integer.", MainWindow.AppName);
            return false;
        }
        var timeRange = ValidateLimit(_timeRange, "Best peak time range", 0.05, 15);
        if (timeRange == null)
            return false;
        var minIntensity = ValidateLimit(_minIntensity, "Minimum Intensity", 0, double.MaxValue);
        if (minIntensity == null)
            return false;
        var maxIntensity = ValidateLimit(_maxIntensity, "Maximum Intensity", 5, double.MaxValue);
        if (maxIntensity == null)
            return false;
        Settings.Default.ChromatogramLineWidth = (int)lineWidth.Value;
        Settings.Default.ChromatogramTimeRange = timeRange.Value;
        Settings.Default.ChromatogramTimeRangeRelative = _relative.IsChecked == true;
        Settings.Default.ChromatogramMinIntensity = minIntensity.Value;
        Settings.Default.ChromatogramMaxIntensity = maxIntensity.Value;
        if (maxIntensity.Value != 0)
            Settings.Default.LockYChrom = true;
        Settings.Default.ChromatogramDisplayRTDigits = (int)(_rtDigits.Value ?? 1);
        Settings.Default.AllowMultiplePeptideSelection = _showMultiplePeptides.IsChecked == true;
        return true;
    }
}

/// <summary>
/// As Skyline's CalibrationCurveOptionsDlg: the width of the lines, the text size, the scales of the axes, and what
/// the calibration curve shows.
/// </summary>
internal sealed class CalibrationCurveOptionsDlg : ChartPropertyDlg
{
    private readonly TextBox _lineWidth = new() { Width = 80 };
    private readonly CheckBox _logXAxis = new() { Content = "Logarithmic X Axis" };
    private readonly CheckBox _logYAxis = new() { Content = "Logarithmic Y Axis" };
    private readonly CheckedListBox _sampleTypes = new() { Name = "checkedListBoxSampleTypes", Height = 130 };
    private readonly CheckBox _singleBatch = new() { Content = "Show replicates from only one batch" };
    private readonly CheckBox _showLegend = new() { Content = "Show legend" };
    private readonly CheckBox _showFiguresOfMerit = new() { Content = "Show figures of merit" };

    public CalibrationCurveOptionsDlg() : base("Calibration Curve Display Options")
    {
        var options = Settings.Default.CalibrationCurveOptions;
        _lineWidth.Text = FormatLimit(options.LineWidth);
        _logXAxis.IsChecked = options.LogXAxis;
        _logYAxis.IsChecked = options.LogYAxis;
        _sampleTypes.SetItems(SampleType.ALL.Select(type => type.ToString()), options.DisplaySampleTypes.Select(type => type.ToString()).ToList());
        _singleBatch.IsChecked = options.SingleBatch;
        _showLegend.IsChecked = options.ShowLegend;
        _showFiguresOfMerit.IsChecked = options.ShowFiguresOfMerit;
        CreateContent(null, new[] { Field("Line width:", _lineWidth, new TextBlock()) }, null, new Control[]
        {
            _logXAxis, _logYAxis, new TextBlock { Text = "Show sample types:" }, _sampleTypes, _singleBatch, _showLegend, _showFiguresOfMerit
        });
    }

    protected override float FontSizeSetting
    {
        get => Settings.Default.CalibrationCurveOptions.FontSize;
        set => Settings.Default.CalibrationCurveOptions = Settings.Default.CalibrationCurveOptions.ChangeFontSize(value);
    }

    protected override bool ValidateAndSaveLimits(double maxCv)
    {
        if (ValidateLimit(_lineWidth, "Line width", 0, 100) is not { } lineWidth)
            return false;
        var sampleTypes = _sampleTypes.CheckedTexts;
        Settings.Default.CalibrationCurveOptions = Settings.Default.CalibrationCurveOptions
            .ChangeLineWidth((float) lineWidth)
            .ChangeLogXAxis(_logXAxis.IsChecked == true)
            .ChangeLogYAxis(_logYAxis.IsChecked == true)
            .ChangeDisplaySampleTypes(SampleType.ALL.Where(type => sampleTypes.Contains(type.ToString())))
            .ChangeSingleBatch(_singleBatch.IsChecked == true)
            .ChangeShowLegend(_showLegend.IsChecked == true)
            .ChangeShowFiguresOfMerit(_showFiguresOfMerit.IsChecked == true);
        return true;
    }
}

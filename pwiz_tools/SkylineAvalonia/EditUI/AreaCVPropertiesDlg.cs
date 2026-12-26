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

using Avalonia.Controls;
using Avalonia.Layout;
using pwiz.Skyline.Properties;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// The cutoffs, lines and axis limits of the CV histograms, as Skyline's AreaCVToolbarProperties. An empty limit is
/// none, which the settings hold as NaN.
/// </summary>
internal sealed class AreaCVPropertiesDlg : ChartPropertyDlg
{
    private readonly bool _is2DHistogram;
    private readonly TextBox _qValueCutoff = LimitBox("textQValueCutoff", Settings.Default.AreaCVQValueCutoff);
    private readonly TextBox _cvCutoff = LimitBox("textCvCutoff", Settings.Default.AreaCVCVCutoff);
    private readonly TextBox _maxCv = LimitBox("textMaximumCv", Settings.Default.AreaCVMaxCV);
    private readonly TextBox _maxFrequency = LimitBox("textMaxFrequency", Settings.Default.AreaCVMaxFrequency);
    private readonly TextBox _minLog10Area = LimitBox("textMinLog10", Settings.Default.AreaCVMinLog10Area);
    private readonly TextBox _maxLog10Area = LimitBox("textMaxLog10", Settings.Default.AreaCVMaxLog10Area);
    private readonly CheckBox _showCutoff = new() { Content = "Show CV cutoff", IsChecked = Settings.Default.AreaCVShowCVCutoff };
    private readonly CheckBox _showMedian = new() { Content = "Show median", IsChecked = Settings.Default.AreaCVShowMedianCV };

    public AreaCVPropertiesDlg(bool is2DHistogram) : base("Area CV Graph Properties")
    {
        _is2DHistogram = is2DHistogram;
        string unit = Settings.Default.AreaCVShowDecimals ? string.Empty : "%";
        var fields = new List<Control>
        {
            Field("Q value cutoff:", _qValueCutoff, UnitText(string.Empty)),
            Field("CV cutoff:", _cvCutoff, UnitText(unit)),
            _showCutoff,
            _showMedian,
            Field("Maximum CV:", _maxCv, UnitText(unit)),
        };
        if (is2DHistogram)
        {
            fields.Add(Field("Minimum Log10 Area:", _minLog10Area, UnitText(string.Empty)));
            fields.Add(Field("Maximum Log10 Area:", _maxLog10Area, UnitText(string.Empty)));
        }
        else
        {
            fields.Add(Field("Maximum Frequency:", _maxFrequency, UnitText(string.Empty)));
        }
        CreateContent(null, fields, null);
    }

    private static TextBox LimitBox(string name, double value) =>
        new() { Name = name, Width = 80, Text = double.IsNaN(value) ? string.Empty : FormatLimit(value) };

    private static TextBlock UnitText(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };

    protected override bool ValidateAndSaveLimits(double maxCv)
    {
        if (string.IsNullOrEmpty(_cvCutoff.Text))
        {
            ShowFieldError(_cvCutoff, "CV cutoff must contain a decimal value.");
            return false;
        }
        if (!TryGetLimit(_qValueCutoff, "Q value cutoff", 1, out double qValueCutoff) ||
            !TryGetLimit(_cvCutoff, "CV cutoff", double.MaxValue, out double cvCutoff) ||
            !TryGetLimit(_maxCv, "Maximum CV", double.MaxValue, out double maximumCv) ||
            !TryGetLimit(_maxFrequency, "Maximum Frequency", double.MaxValue, out double maxFrequency) ||
            !TryGetLimit(_minLog10Area, "Minimum Log10 Area", double.MaxValue, out double minLog10Area) ||
            !TryGetLimit(_maxLog10Area, "Maximum Log10 Area", double.MaxValue, out double maxLog10Area))
        {
            return false;
        }
        if (_is2DHistogram && minLog10Area >= maxLog10Area)
        {
            ShowFieldError(_maxLog10Area, "The maximum log10 area has to be greater than the minimum log10 area");
            return false;
        }
        Settings.Default.AreaCVQValueCutoff = qValueCutoff;
        Settings.Default.AreaCVCVCutoff = cvCutoff;
        Settings.Default.AreaCVShowCVCutoff = _showCutoff.IsChecked == true;
        Settings.Default.AreaCVShowMedianCV = _showMedian.IsChecked == true;
        Settings.Default.AreaCVMaxCV = maximumCv;
        Settings.Default.AreaCVMaxFrequency = maxFrequency;
        Settings.Default.AreaCVMinLog10Area = minLog10Area;
        Settings.Default.AreaCVMaxLog10Area = maxLog10Area;
        return true;
    }

    private bool TryGetLimit(TextBox textBox, string name, double max, out double limit)
    {
        limit = double.NaN;
        if (string.IsNullOrWhiteSpace(textBox.Text))
            return true;
        var value = ValidateLimit(textBox, name, 0, max);
        limit = value ?? double.NaN;
        return value.HasValue;
    }
}

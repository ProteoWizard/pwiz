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
using Avalonia.Controls;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edit Compensation Voltage Parameters, as Skyline's EditCoVDlg: the range of voltages, and the steps each of the three tunings
/// divides its range into. Closes with the parameters, or null when cancelled.
/// </summary>
internal sealed class EditCoVDlg : EditItemDlg
{
    private readonly CompensationVoltageParameters? _parameters;
    private readonly IReadOnlyList<CompensationVoltageParameters> _existing;
    private readonly TextBox _name = new() { Width = 220 };
    private readonly TextBox _min = new() { Width = 100 };
    private readonly TextBox _max = new() { Width = 100 };
    private readonly TextBox _stepsRough = new() { Width = 70 };
    private readonly TextBox _stepsMedium = new() { Width = 70 };
    private readonly TextBox _stepsFine = new() { Width = 70 };

    public EditCoVDlg(CompensationVoltageParameters? parameters, IReadOnlyList<CompensationVoltageParameters> existing)
        : base("Edit Compensation Voltage Parameters")
    {
        _parameters = parameters;
        _existing = existing;
        AddField("Name:", _name);
        AddField("Minimum CoV:", _min);
        AddField("Maximum CoV:", _max);
        AddField("Rough tune step count:", _stepsRough);
        AddField("Medium tune step count:", _stepsMedium);
        AddField("Fine tune step count:", _stepsFine);
        if (parameters == null)
            return;
        _name.Text = parameters.Name;
        _min.Text = parameters.MinCov.ToString(CultureInfo.CurrentCulture);
        _max.Text = parameters.MaxCov.ToString(CultureInfo.CurrentCulture);
        _stepsRough.Text = parameters.StepCountRough.ToString(CultureInfo.CurrentCulture);
        _stepsMedium.Text = parameters.StepCountMedium.ToString(CultureInfo.CurrentCulture);
        _stepsFine.Text = parameters.StepCountFine.ToString(CultureInfo.CurrentCulture);
    }

    protected override void OkDialog()
    {
        if (!ValidateName(_name, out var name))
            return;
        if (_existing.Any(other => !ReferenceEquals(_parameters, other) && Equals(name, other.Name)))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The compensation voltage parameters '{0}' already exist.", name), _name);
            return;
        }
        if (!ValidateDecimal(_min, "Minimum CoV", null, null, out double min) || !ValidateDecimal(_max, "Maximum CoV", null, null, out double max))
            return;
        if (max < min)
        {
            ShowError("Maximum compensation voltage cannot be less than minimum compensation voltage.", _max);
            return;
        }
        if (!ValidateSteps(_stepsRough, "Rough tune step count", out int rough) || !ValidateSteps(_stepsMedium, "Medium tune step count", out int medium) ||
            !ValidateSteps(_stepsFine, "Fine tune step count", out int fine))
        {
            return;
        }
        Close(new CompensationVoltageParameters(name, min, max, rough, medium, fine));
    }

    private bool ValidateSteps(TextBox textBox, string name, out int steps) =>
        ValidateNumber(textBox, name, CompensationVoltageParameters.MIN_STEP_COUNT, CompensationVoltageParameters.MAX_STEP_COUNT, out steps);
}

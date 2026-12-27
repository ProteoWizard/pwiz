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
using Avalonia.Media;
using pwiz.CommonMsData;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.SettingsUI;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Waters Lockmass Correction, as Skyline's ImportResultsLockMassDlg: the m/z of the lockspray for each polarity and the
/// tolerance it is looked for within, any of them empty for no correction. Closes with the parameters, which it also
/// saves in the settings, or with null when cancelled.
/// </summary>
internal sealed class ImportResultsLockMassDlg : EditItemDlg
{
    private readonly TextBox _positive = new() { Name = "textLockmassPositive", Width = 120 };
    private readonly TextBox _negative = new() { Name = "textLockmassNegative", Width = 120 };
    private readonly TextBox _tolerance = new() { Name = "textLockmassTolerance", Width = 120 };

    public ImportResultsLockMassDlg() : base("Waters Lockmass Correction")
    {
        var parameters = Settings.Default.LockmassParameters;
        _positive.Text = Format(parameters.LockmassPositive);
        _negative.Text = Format(parameters.LockmassNegative);
        _tolerance.Text = Format(parameters.LockmassTolerance);
        AddControl(new TextBlock
        {
            Text = "Leave these fields empty if no lockspray was used, or if lockmass correction has already been applied.",
            TextWrapping = TextWrapping.Wrap, MaxWidth = 280
        });
        AddField("ESI+ (m/z):", _positive);
        AddField("ESI- (m/z):", _negative);
        AddField("Tolerance (Da):", _tolerance);
    }

    /// <summary>
    /// The files to import with the lockmass correction the user chooses for them, asking only when one of them
    /// may need it, or null when the user cancels.
    /// </summary>
    public static async Task<List<KeyValuePair<string, MsDataFileUri[]>>?> ChooseLockMass(Window owner, SrmDocument document,
        IReadOnlyList<KeyValuePair<string, MsDataFileUri[]>> namedResults)
    {
        LockMassParameters? parameters = null;
        if (ResultsImport.IsLockMassCorrectionCandidate(document, namedResults))
        {
            parameters = await new ImportResultsLockMassDlg().ShowDialog<LockMassParameters?>(owner);
            if (parameters == null)
                return null;
        }
        return ResultsImport.ChangeLockMassParameters(namedResults, parameters);
    }

    private static string Format(double? value) => value?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;

    protected override void OkDialog()
    {
        if (!ValidateOptional(_positive, "ESI+", 0, null, out double positive) ||
            !ValidateOptional(_negative, "ESI-", 0, null, out double negative) ||
            !ValidateOptional(_tolerance, "Tolerance", LockMassParameters.LOCKMASS_TOLERANCE_MIN,
                LockMassParameters.LOCKMASS_TOLERANCE_MAX, out double tolerance))
        {
            return;
        }
        var parameters = LockMassParameters.Create(positive, negative, tolerance);
        Settings.Default.LockmassParameters = parameters;
        Close(parameters);
    }

    // An empty field is 0
    private bool ValidateOptional(TextBox textBox, string name, double min, double? max, out double value)
    {
        value = 0;
        return string.IsNullOrWhiteSpace(textBox.Text) || ValidateDecimal(textBox, name, min, max, out value);
    }
}

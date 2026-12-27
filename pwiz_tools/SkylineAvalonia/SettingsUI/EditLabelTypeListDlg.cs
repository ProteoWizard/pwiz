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
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edit Label Types, as Skyline's EditLabelTypeListDlg: the names of the isotope label types other than light, one per line.
/// Closes with the label types, or null when cancelled.
/// </summary>
internal sealed class EditLabelTypeListDlg : EditItemDlg
{
    private readonly TextBox _labelTypes = new() { AcceptsReturn = true, Width = 200, Height = 140 };

    public EditLabelTypeListDlg(IEnumerable<IsotopeLabelType> labelTypes) : base("Edit Label Types")
    {
        AddField("Label types:", _labelTypes);
        ToolTip.SetTip(_labelTypes, "Enter label type names, one per line.");
        _labelTypes.Text = string.Join(Environment.NewLine, labelTypes.Select(labelType => labelType.Name));
    }

    protected override void OkDialog()
    {
        var names = (_labelTypes.Text ?? string.Empty).Split('\r', '\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
        // Reports use the names as identifiers without regard to case
        var namesById = new Dictionary<string, string>();
        foreach (string name in names)
        {
            string id = Helpers.MakeId(name).ToLowerInvariant();
            if (Equals(id, IsotopeLabelType.light.Name))
            {
                ShowError(string.Format(CultureInfo.CurrentCulture, "The name '{0}' conflicts with the default light isotope label type.", name), _labelTypes);
                return;
            }
            if (namesById.TryGetValue(id, out var existing))
            {
                ShowError(Equals(existing, name)
                    ? string.Format(CultureInfo.CurrentCulture, "The label name '{0}' may not be used more than once.", name)
                    : string.Format(CultureInfo.CurrentCulture, "The label names '{0}' and '{1}' conflict. Use more unique names.", existing, name), _labelTypes);
                return;
            }
            namesById.Add(id, name);
        }
        if (names.Count == 0)
            names.Add(IsotopeLabelType.heavy.Name);
        Close(names.Select((name, i) => new IsotopeLabelType(name, IsotopeLabelType.light.SortOrder + 1 + i)).ToList());
    }
}

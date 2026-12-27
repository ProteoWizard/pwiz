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
using Avalonia.Layout;
using pwiz.Skyline.Model.Lib;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// A level and a cutoff for filtering library entries on a global q-value, as Skyline's GlobalQValueFilterControls.
/// An empty cutoff means no filter. Shows only when there are <see cref="Levels"/>.
/// </summary>
internal sealed class GlobalQValueFilterPanel : StackPanel
{
    private readonly ComboBox _level = new() { Name = "comboQValueLevel", MinWidth = 130 };
    private readonly TextBox _cutoff = new() { Name = "textQValueCutoff", Width = 70 };
    private IReadOnlyList<GlobalQValueLevel> _levels = Array.Empty<GlobalQValueLevel>();

    public GlobalQValueFilterPanel()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 6;
        IsVisible = false;
        Children.Add(new TextBlock { Text = "Global cutoff:", VerticalAlignment = VerticalAlignment.Center });
        Children.Add(_level);
        Children.Add(_cutoff);
    }

    /// <summary>The levels offered, empty when there are none to filter on. The level chosen stays when it can.</summary>
    public IReadOnlyList<GlobalQValueLevel> Levels
    {
        get => _levels;
        set
        {
            var selected = _level.SelectedIndex >= 0 ? _levels[_level.SelectedIndex] : (GlobalQValueLevel?)null;
            _levels = value.ToList();
            _level.ItemsSource = _levels.Select(level => level switch
            {
                GlobalQValueLevel.protein => "Protein q-value",
                GlobalQValueLevel.peptide => "Peptide q-value",
                _ => "Precursor q-value",
            }).ToList();
            _level.SelectedIndex = _levels.Count == 0 ? -1 : Math.Max(0, _levels.ToList().FindIndex(level => level == selected));
            IsVisible = _levels.Count > 0;
        }
    }

    /// <summary>
    /// Reads the filter, null when there is no level or the cutoff is empty. False, after telling the user, when the
    /// cutoff is not a number between 0 and 1.
    /// </summary>
    public bool TryGetFilter(Window owner, out GlobalQValueFilter? filter)
    {
        filter = null;
        if (_level.SelectedIndex < 0 || string.IsNullOrWhiteSpace(_cutoff.Text))
            return true;
        if (!double.TryParse(_cutoff.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var cutoff) || cutoff is < 0 or > 1)
        {
            _cutoff.Focus();
            _cutoff.SelectAll();
            _ = MessageDlg.Show(owner, "The q-value cutoff must be a number between 0 and 1, or empty to add every entry.");
            return false;
        }
        filter = new GlobalQValueFilter(_levels[_level.SelectedIndex], cutoff);
        return true;
    }
}

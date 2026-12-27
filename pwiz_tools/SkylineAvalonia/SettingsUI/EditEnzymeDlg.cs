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
/// Edit Enzyme, as Skyline's EditEnzymeDlg: the residues it cleaves at, on either or both sides, and those which prevent it.
/// Closes with the enzyme, or null when cancelled.
/// </summary>
internal sealed class EditEnzymeDlg : EditItemDlg
{
    private const int C_TERMINAL = 0, N_TERMINAL = 1, BOTH = 2;
    private readonly Enzyme? _enzyme;
    private readonly IReadOnlyList<Enzyme> _existing;
    private readonly TextBox _name = new() { Width = 220 };
    private readonly ComboBox _type = new() { MinWidth = 120, ItemsSource = new[] { "C-terminal", "N-terminal", "Both" } };
    private readonly TextBox _cleavage = new() { Width = 160 };
    private readonly TextBox _restrict = new() { Width = 160 };
    private readonly TextBox _cleavageN = new() { Width = 160 };
    private readonly TextBox _restrictN = new() { Width = 160 };
    private readonly TextBlock _cleavageLabel;
    private readonly TextBlock _restrictLabel;
    private readonly TextBlock _cleavageNLabel;
    private readonly TextBlock _restrictNLabel;
    private readonly CheckBox _semiCleavage = new() { Content = "Allow semi-cleavage" };

    public EditEnzymeDlg(Enzyme? enzyme, IReadOnlyList<Enzyme> existing) : base("Edit Enzyme")
    {
        _enzyme = enzyme;
        _existing = existing;
        AddField("Name:", _name);
        AddField("Type:", _type);
        _cleavageLabel = AddField(string.Empty, _cleavage);
        _restrictLabel = AddField(string.Empty, _restrict);
        _cleavageNLabel = AddField("Cleave N-terminal to:", _cleavageN);
        _restrictNLabel = AddField("Unless preceded by:", _restrictN);
        AddControl(_semiCleavage);
        ToolTip.SetTip(_semiCleavage, "Allows peptides with only one end matching a cleavage site.\nUse only with a spectral library containing semi-cleavage search results.");

        _type.SelectedIndex = C_TERMINAL;
        if (enzyme != null)
        {
            _name.Text = enzyme.Name;
            _type.SelectedIndex = enzyme.IsBothTerm ? BOTH : enzyme.IsNTerm ? N_TERMINAL : C_TERMINAL;
            bool isN = _type.SelectedIndex == N_TERMINAL;
            _cleavage.Text = isN ? enzyme.CleavageN : enzyme.CleavageC;
            _restrict.Text = isN ? enzyme.RestrictN : enzyme.RestrictC;
            if (enzyme.IsBothTerm)
            {
                _cleavageN.Text = enzyme.CleavageN;
                _restrictN.Text = enzyme.RestrictN;
            }
            _semiCleavage.IsChecked = enzyme.IsSemiCleaving;
        }
        _type.SelectionChanged += (_, _) => UpdateType();
        UpdateType();
    }

    private void UpdateType()
    {
        bool isN = _type.SelectedIndex == N_TERMINAL;
        _cleavageLabel.Text = isN ? _cleavageNLabel.Text : "Cleave C-terminal to:";
        _restrictLabel.Text = isN ? _restrictNLabel.Text : "Unless followed by:";
        _cleavageNLabel.IsVisible = _cleavageN.IsVisible = _restrictNLabel.IsVisible = _restrictN.IsVisible = _type.SelectedIndex == BOTH;
    }

    protected override void OkDialog()
    {
        if (!ValidateName(_name, out var name))
            return;
        const string cleaveTo = "Cleave";
        if (!ValidateAminoAcids(_cleavage, cleaveTo, false, out var cleavage) || !ValidateAminoAcids(_restrict, cleaveTo, true, out var restrict))
            return;
        Enzyme enzyme;
        if (_type.SelectedIndex == BOTH)
        {
            if (!ValidateAminoAcids(_cleavageN, cleaveTo, false, out var cleavageN) || !ValidateAminoAcids(_restrictN, cleaveTo, true, out var restrictN))
                return;
            enzyme = new Enzyme(name, cleavage, restrict, cleavageN, restrictN, _semiCleavage.IsChecked == true);
        }
        else if (_type.SelectedIndex == N_TERMINAL)
        {
            enzyme = new Enzyme(name, null, null, cleavage, restrict, _semiCleavage.IsChecked == true);
        }
        else
        {
            enzyme = new Enzyme(name, cleavage, restrict, null, null, _semiCleavage.IsChecked == true);
        }
        // Skyline checks a new enzyme only, but another of the same name and residues has the same key
        if (_existing.Any(other => !ReferenceEquals(other, _enzyme) && Equals(other.GetKey(), enzyme.GetKey())))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The enzyme '{0}' already exists.", name), _name);
            return;
        }
        Close(enzyme);
    }
}

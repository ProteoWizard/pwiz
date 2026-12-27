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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edit Special Ion, as Skyline's EditMeasuredIonDlg: either a fragment always worth measuring, beside certain residues, or a
/// product ion of a given formula or m/z, such as a reporter ion. Closes with the ion, or null when cancelled.
/// </summary>
internal sealed class EditMeasuredIonDlg : EditItemDlg
{
    private readonly MeasuredIon? _measuredIon;
    private readonly IReadOnlyList<MeasuredIon> _existing;
    private readonly TextBox _name = new() { Width = 220 };
    private readonly RadioButton _isFragment = new() { Content = "Intense fragment", GroupName = "MeasuredIonType" };
    private readonly RadioButton _isCustom = new() { Content = "Custom product ion", GroupName = "MeasuredIonType" };
    private readonly TextBox _fragment = new() { Width = 120 };
    private readonly TextBox _restrict = new() { Width = 120 };
    private readonly ComboBox _type = new() { MinWidth = 120, ItemsSource = new[] { "C-terminus", "N-terminus" }, SelectedIndex = 0 };
    private readonly TextBox _minAAs = new() { Width = 60 };
    private readonly TextBox _formula = new() { Width = 220 };
    private readonly TextBox _averageMz = new() { Width = 120 };
    private readonly TextBox _monoisotopicMz = new() { Width = 120 };
    private readonly TextBox _charge = new() { Width = 60, Text = 1.ToString(CultureInfo.CurrentCulture) };

    public EditMeasuredIonDlg(MeasuredIon? measuredIon, IReadOnlyList<MeasuredIon> existing) : base("Edit Special Ion")
    {
        _measuredIon = measuredIon;
        _existing = existing;
        AddField("Name:", _name);
        AddControl(_isFragment);
        AddField("Fragment AAs:", _fragment);
        AddField("Unless next AAs:", _restrict);
        AddField("Type:", _type);
        AddField("Min AAs:", _minAAs);
        AddControl(_isCustom);
        AddField("Ion chemical formula:", _formula);
        AddField("Average m/z:", _averageMz);
        AddField("Monoisotopic m/z:", _monoisotopicMz);
        AddField("Charge:", _charge);

        _minAAs.Text = MeasuredIon.DEFAULT_MIN_FRAGMENT_LENGTH.ToString(CultureInfo.CurrentCulture);
        _isFragment.IsChecked = measuredIon?.IsFragment ?? true;
        _isCustom.IsChecked = !_isFragment.IsChecked;
        if (measuredIon != null)
        {
            _name.Text = measuredIon.Name;
            if (measuredIon.IsFragment)
            {
                _fragment.Text = measuredIon.Fragment;
                _restrict.Text = measuredIon.Restrict;
                _type.SelectedIndex = measuredIon.Terminus == SequenceTerminus.C ? 0 : 1;
                _minAAs.Text = measuredIon.MinFragmentLength?.ToString(CultureInfo.CurrentCulture);
            }
            else
            {
                var ion = measuredIon.SettingsCustomIon;
                _charge.Text = measuredIon.Charge.ToString(CultureInfo.CurrentCulture);
                if (ion.ParsedMolecule.IsMassOnly)
                    ShowMzs(ion.MonoisotopicMass, ion.AverageMass, measuredIon.Adduct);
                else
                    _formula.Text = ion.ParsedMolecule.ToString();
            }
        }
        _isFragment.IsCheckedChanged += (_, _) => UpdateIonType();
        _formula.TextChanged += (_, _) => UpdateMzs();
        _charge.TextChanged += (_, _) => UpdateMzs();
        UpdateIonType();
    }

    private string FormulaText => (_formula.Text ?? string.Empty).Trim();

    private void UpdateIonType()
    {
        bool isFragment = _isFragment.IsChecked == true;
        foreach (var control in new Control[] { _fragment, _restrict, _type, _minAAs })
            control.IsEnabled = isFragment;
        foreach (var control in new Control[] { _formula, _averageMz, _monoisotopicMz, _charge })
            control.IsEnabled = !isFragment;
        UpdateMzs();
    }

    // With a formula, its m/z values show and cannot be edited. The formula includes the ionizing atoms, so the charge adds no mass.
    private void UpdateMzs()
    {
        bool hasFormula = FormulaText.Length > 0;
        if (hasFormula)
        {
            _averageMz.Text = _monoisotopicMz.Text = string.Empty;
            if (int.TryParse(_charge.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int charge) && charge != 0)
            {
                try
                {
                    ShowMzs(FormulaMass(BioMassCalc.MONOISOTOPIC), FormulaMass(BioMassCalc.AVERAGE), Adduct.FromChargeNoMass(charge));
                }
                catch (ArgumentException)
                {
                    // Not a formula yet: OK says what is wrong with it
                }
            }
        }
        else if (!_monoisotopicMz.IsEnabled && _isCustom.IsChecked == true && _averageMz.Tag is true)
        {
            _averageMz.Text = _monoisotopicMz.Text = string.Empty;
        }
        _averageMz.Tag = hasFormula;
        _averageMz.IsEnabled = _monoisotopicMz.IsEnabled = !hasFormula && _isCustom.IsChecked == true;
    }

    private void ShowMzs(double monoisotopicMass, double averageMass, Adduct adduct)
    {
        _monoisotopicMz.Text = adduct.MzFromNeutralMass(monoisotopicMass, MassType.Monoisotopic).ToString(CultureInfo.CurrentCulture);
        _averageMz.Text = adduct.MzFromNeutralMass(averageMass, MassType.Average).ToString(CultureInfo.CurrentCulture);
    }

    private double FormulaMass(BioMassCalc massCalc) => SequenceMassCalc.FormulaMass(massCalc, FormulaText, SequenceMassCalc.MassPrecision);

    protected override void OkDialog()
    {
        if (!ValidateName(_name, out var name))
            return;
        if (_existing.Any(ion => !ReferenceEquals(_measuredIon, ion) && Equals(name, ion.Name)))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The special ion '{0}' already exists.", name), _name);
            return;
        }
        var measuredIon = _isFragment.IsChecked == true ? GetFragment(name) : GetCustomIon(name);
        if (measuredIon != null)
            Close(measuredIon);
    }

    private MeasuredIon? GetFragment(string name)
    {
        if (!ValidateAminoAcids(_fragment, "Fragment AAs", false, out var fragment) ||
            !ValidateAminoAcids(_restrict, "Unless next AAs", true, out var restrict) ||
            !ValidateNumber(_minAAs, "Min AAs", MeasuredIon.MIN_MIN_FRAGMENT_LENGTH, MeasuredIon.MAX_MIN_FRAGMENT_LENGTH, out int minAAs))
        {
            return null;
        }
        return new MeasuredIon(name, fragment, restrict, _type.SelectedIndex == 0 ? SequenceTerminus.C : SequenceTerminus.N, minAAs);
    }

    private MeasuredIon? GetCustomIon(string name)
    {
        if (!ValidateNumber(_charge, "Charge", Transition.MIN_PRODUCT_CHARGE, Transition.MAX_PRODUCT_CHARGE, out int charge))
            return null;
        var adduct = Adduct.FromChargeNoMass(charge);
        string? formula = FormulaText.Length > 0 ? FormulaText : null;
        double monoisotopicMass, averageMass;
        if (formula != null)
        {
            try
            {
                monoisotopicMass = FormulaMass(BioMassCalc.MONOISOTOPIC);
                averageMass = FormulaMass(BioMassCalc.AVERAGE);
            }
            catch (ArgumentException x)
            {
                ShowError(x.Message, _formula);
                return null;
            }
        }
        else if (string.IsNullOrWhiteSpace(_monoisotopicMz.Text) && string.IsNullOrWhiteSpace(_averageMz.Text))
        {
            ShowError("Please specify a formula or constant masses.", _formula);
            return null;
        }
        else
        {
            if (!ValidateDecimal(_monoisotopicMz, "Monoisotopic m/z", 0, null, out double monoisotopicMz) ||
                !ValidateDecimal(_averageMz, "Average m/z", 0, null, out double averageMz))
            {
                return null;
            }
            monoisotopicMass = adduct.MassFromMz(monoisotopicMz, MassType.Monoisotopic);
            averageMass = adduct.MassFromMz(averageMz, MassType.Average);
        }
        if (Math.Min(monoisotopicMass, averageMass) < MeasuredIon.MIN_REPORTER_MASS)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "Reporter ion masses must be greater than or equal to {0}.", MeasuredIon.MIN_REPORTER_MASS), _formula);
            return null;
        }
        if (Math.Max(monoisotopicMass, averageMass) > MeasuredIon.MAX_REPORTER_MASS)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "Reporter ion masses must be less than or equal to {0}.", MeasuredIon.MAX_REPORTER_MASS), _formula);
            return null;
        }
        return new MeasuredIon(name, formula, monoisotopicMass, averageMass, adduct);
    }
}

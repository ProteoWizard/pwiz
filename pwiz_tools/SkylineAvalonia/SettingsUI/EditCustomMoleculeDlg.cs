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
using pwiz.Common.Chemistry;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Alerts;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Defines a small molecule, one of its precursors or one of its product ions, as Skyline's EditCustomMoleculeDlg.
/// Closing with OK gives true, and the result properties what was entered.
/// </summary>
internal sealed class EditCustomMoleculeDlg : Window
{
    public enum UsageMode { MoleculeNew, MoleculeEdit, Precursor, Fragment }

    private readonly SrmDocument _document;
    private readonly UsageMode _usageMode;
    private readonly int _minCharge;
    private readonly int _maxCharge;
    private readonly TextBox _name = new() { Name = "textName", Width = 290 };
    private readonly TextBox _charge = new() { Name = "textCharge", Width = 60 };
    private readonly ComboBox _labelType = new() { Name = "comboIsotopeLabelType", MinWidth = 120 };
    private readonly TextBox _retentionTime = new() { Name = "textRetentionTime", Width = 120 };
    private readonly TextBox _retentionTimeWindow = new() { Name = "textRetentionTimeWindow", Width = 120 };
    private readonly TextBox _precursorCollisionEnergy = new() { Name = "textBoxPrecursorCollisionEnergy", Width = 120 };
    private readonly TextBox _ionMobility = new() { Name = "textIonMobility", Width = 120 };
    private readonly ComboBox _ionMobilityUnits = new() { Name = "comboBoxIonMobilityUnits", MinWidth = 120 };
    private readonly TextBox _ccs = new() { Name = "textBoxCCS", Width = 120 };
    private readonly TextBox _collisionEnergy = new() { Name = "textCollisionEnergy", Width = 120 };
    private readonly TextBox _ionMobilityOffset = new() { Name = "textIonMobilityHighEnergyOffset", Width = 120 };
    private readonly TextBox _sLens = new() { Name = "textSLens", Width = 120 };
    private readonly TextBox _coneVoltage = new() { Name = "textConeVoltage", Width = 120 };
    private readonly TextBox _declusteringPotential = new() { Name = "textDeclusteringPotential", Width = 120 };
    private readonly FormulaBox _formulaBox;
    private readonly List<TypedModifications> _labelTypes = new();
    private bool _updatingCharge;

    /// <param name="title">The title of the window</param>
    /// <param name="usageMode">What is defined, which decides the fields shown</param>
    /// <param name="document">The document the molecule is or will be in</param>
    /// <param name="molecule">The molecule shown first, or null for a new one</param>
    /// <param name="adduct">The adduct shown first, or empty for the molecule itself</param>
    public EditCustomMoleculeDlg(string title, UsageMode usageMode, SrmDocument document, CustomMolecule? molecule, Adduct adduct)
    {
        _document = document;
        _usageMode = usageMode;
        (_minCharge, _maxCharge) = usageMode == UsageMode.Fragment
            ? (Transition.MIN_PRODUCT_CHARGE, Transition.MAX_PRODUCT_CHARGE)
            : (TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE);
        ResultMolecule = molecule;
        ResultAdduct = adduct;
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _name.Text = molecule?.Name ?? string.Empty;
        _name.IsEnabled = usageMode != UsageMode.Precursor;
        _formulaBox = new FormulaBox(FormulaLabel(molecule), usageMode switch
        {
            UsageMode.MoleculeEdit => FormulaBox.EditMode.FormulaOnly,
            UsageMode.Precursor => FormulaBox.EditMode.AdductOnly,
            _ => FormulaBox.EditMode.FormulaAndAdduct,
        }, molecule, adduct);
        ShowCharge();
        _formulaBox.AdductChanged += ShowCharge;
        _charge.TextChanged += (_, _) => ChangeCharge();

        _labelTypes.Add(new TypedModifications(IsotopeLabelType.light, Array.Empty<StaticMod>()));
        _labelTypes.AddRange(document.Settings.PeptideSettings.Modifications.GetHeavyModifications());
        _labelType.ItemsSource = _labelTypes.Select(typedMods => typedMods.LabelType.Name).ToList();
        _labelType.SelectedIndex = 0;
        _labelType.SelectionChanged += (_, _) => _formulaBox.SetIsotopeLabels(IsotopeLabels());

        _ionMobilityUnits.ItemsSource = Enum.GetValues<eIonMobilityUnits>().Where(IonMobilityFilter.IsUserSelectableIonMobilityUnit)
            .Select(IonMobilityFilter.IonMobilityUnitsL10NString).ToList();
        _ionMobilityUnits.SelectedIndex = 0;
        _ionMobility.TextChanged += (_, _) => PopulateIonMobilityUnits();
        Content = CreateContent();
    }

    /// <summary>The precursors or product ions the molecule or precursor has, which the result may not repeat.</summary>
    public IReadOnlyList<Identity> ExistingIds { get; init; } = Array.Empty<Identity>();

    /// <summary>The one of <see cref="ExistingIds"/> being changed, or null for a new one.</summary>
    public Identity? InitialId { get; init; }

    /// <summary>The adducts of the precursors of a molecule being changed, which must still make sense.</summary>
    public IReadOnlyList<Adduct> ChildAdducts { get; init; } = Array.Empty<Adduct>();

    public CustomMolecule? ResultMolecule { get; private set; }

    public Adduct ResultAdduct { get; private set; }

    public IsotopeLabelType LabelType
    {
        get => _labelTypes[Math.Max(0, _labelType.SelectedIndex)].LabelType;
        init => _labelType.SelectedIndex = Math.Max(0, _labelTypes.FindIndex(typedMods => Equals(typedMods.LabelType, value)));
    }

    public ExplicitRetentionTimeInfo? RetentionTime
    {
        get => GetNumber(_retentionTime) is { } time ? new ExplicitRetentionTimeInfo(time, GetNumber(_retentionTimeWindow)) : null;
        init
        {
            ShowPositive(_retentionTime, value?.RetentionTime);
            ShowPositive(_retentionTimeWindow, value?.RetentionTimeWindow);
        }
    }

    public ExplicitTransitionGroupValues PrecursorValues
    {
        get => ExplicitTransitionGroupValues.Create(GetNumber(_precursorCollisionEnergy), GetNumber(_ionMobility), IonMobilityUnits,
            GetNumber(_ccs));
        init
        {
            // The units first, so none are chosen for the ion mobility
            int index = _ionMobilityUnits.Items.IndexOf(IonMobilityFilter.IonMobilityUnitsL10NString(value.IonMobilityUnits));
            _ionMobilityUnits.SelectedIndex = Math.Max(0, index);
            ShowNonZero(_precursorCollisionEnergy, value.CollisionEnergy);
            ShowNonZero(_ionMobility, value.IonMobility);
            ShowPositive(_ccs, value.CollisionalCrossSectionSqA);
        }
    }

    public ExplicitTransitionValues TransitionValues
    {
        get => ExplicitTransitionValues.Create(GetNumber(_collisionEnergy), GetNumber(_ionMobilityOffset), GetNumber(_sLens),
            GetNumber(_coneVoltage), GetNumber(_declusteringPotential));
        init
        {
            ShowPositive(_collisionEnergy, value.CollisionEnergy);
            // Negative values are normal here
            _ionMobilityOffset.Text = value.IonMobilityHighEnergyOffset?.ToString(CultureInfo.CurrentCulture);
            ShowPositive(_sLens, value.SLens);
            ShowPositive(_coneVoltage, value.ConeVoltage);
            ShowPositive(_declusteringPotential, value.DeclusteringPotential);
        }
    }

    private bool HasPrecursor => _usageMode is UsageMode.MoleculeNew or UsageMode.Precursor;
    private bool HasRetentionTime => _usageMode is UsageMode.MoleculeNew or UsageMode.MoleculeEdit;
    private bool HasCharge => _usageMode != UsageMode.MoleculeEdit;

    private eIonMobilityUnits IonMobilityUnits =>
        IonMobilityFilter.IonMobilityUnitsFromL10NString(_ionMobilityUnits.SelectedItem as string);

    private static double? GetNumber(TextBox textBox) =>
        double.TryParse(textBox.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var value) ? value : null;

    private static void ShowPositive(TextBox textBox, double? value) => ShowNonZero(textBox, value > 0 ? value : null);

    private static void ShowNonZero(TextBox textBox, double? value) =>
        textBox.Text = (value ?? 0) == 0 ? string.Empty : value!.Value.ToString(CultureInfo.CurrentCulture);

    private string FormulaLabel(CustomMolecule? molecule)
    {
        if (_usageMode == UsageMode.MoleculeEdit)
            return "Chemical formula:";
        if (_usageMode != UsageMode.Precursor || molecule == null)
            return "Ion chemical formula:";
        string name = molecule.ParsedMolecule.IsMassOnly ? molecule.ToString() : molecule.ParsedMolecule.ToString();
        return string.Format(CultureInfo.CurrentCulture, "Adduct for {0}:", name);
    }

    private Control CreateContent()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        AddField(panel, "Name:", _name);
        _formulaBox.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(_formulaBox);
        if (HasCharge)
            AddField(panel, "Charge:", _charge);
        if (HasPrecursor)
            AddField(panel, "Isotope label type:", _labelType);

        var fields = new List<(string Label, Control Control)>();
        if (HasRetentionTime)
        {
            fields.Add(("Retention time:", _retentionTime));
            fields.Add(("Retention time window:", _retentionTimeWindow));
        }
        if (HasPrecursor)
        {
            fields.Add(("Ion mobility:", _ionMobility));
            fields.Add(("Ion mobility units:", _ionMobilityUnits));
            fields.Add(("Collisional Cross Section (sqA):", _ccs));
            fields.Add(("Collision energy:", _precursorCollisionEnergy));
        }
        if (_usageMode == UsageMode.Fragment)
        {
            fields.Add(("Collision energy:", _collisionEnergy));
            fields.Add(("High energy ion mobility offset:", _ionMobilityOffset));
            fields.Add(("S-Lens:", _sLens));
            fields.Add(("Cone voltage:", _coneVoltage));
            fields.Add(("Declustering potential:", _declusteringPotential));
        }
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,16,Auto"), Margin = new Thickness(8) };
        for (int i = 0; i < fields.Count; i++)
        {
            if (i % 2 == 0)
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var cell = new StackPanel();
            AddField(cell, fields[i].Label, fields[i].Control);
            Grid.SetRow(cell, i / 2);
            Grid.SetColumn(cell, i % 2 * 2);
            grid.Children.Add(cell);
        }
        panel.Children.Add(new Avalonia.Controls.Primitives.HeaderedContentControl { Header = "Explicit values (optional)", Content = grid, Margin = new Thickness(0, 10, 0, 0) });

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(panel);
        return dock;
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) });
        control.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(control);
    }

    // The charge of the adduct typed: "M+Na" shows as 1. Without an adduct the charge stays.
    private void ShowCharge()
    {
        if (_formulaBox.Adduct.IsEmpty || _updatingCharge)
            return;
        _updatingCharge = true;
        _charge.Text = _formulaBox.Adduct.AdductCharge.ToString(CultureInfo.CurrentCulture);
        _updatingCharge = false;
    }

    // As textCharge_TextChanged: the adduct with the charge typed, as from [M+Na] to [M+2Na] for 2
    private void ChangeCharge()
    {
        if (_updatingCharge || !TryGetCharge(out int charge, out _) || charge == _formulaBox.Adduct.AdductCharge)
            return;
        _updatingCharge = true;
        try
        {
            _formulaBox.SetAdduct(_formulaBox.Adduct.IsEmpty
                ? Adduct.NonProteomicProtonatedFromCharge(charge)
                : _formulaBox.Adduct.ChangeCharge(charge));
        }
        catch (InvalidDataException x)
        {
            _charge.Text = _formulaBox.Adduct.AdductCharge.ToString(CultureInfo.CurrentCulture);
            ShowError(x.Message, _charge);
        }
        finally
        {
            _updatingCharge = false;
        }
    }

    private bool TryGetCharge(out int charge, out string? message)
    {
        message = null;
        if (!int.TryParse(_charge.Text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out charge))
            message = "Charge must contain an integer.";
        else if (Math.Abs(charge) < _minCharge || Math.Abs(charge) > _maxCharge)
            message = string.Format(CultureInfo.CurrentCulture, "Value {0} for Charge must be between {1} and {2} or {3} and {4}.", charge, -_maxCharge, -_minCharge, _minCharge, _maxCharge);
        return message == null;
    }

    // As comboLabelType_SelectedIndexChanged: the formulas the label type replaces, with their labeled ones
    private IReadOnlyDictionary<string, string>? IsotopeLabels()
    {
        var labels = new Dictionary<string, string>();
        var modifications = _labelTypes[Math.Max(0, _labelType.SelectedIndex)].Modifications;
        foreach (var label in modifications.Where(mod => mod.LabelAtoms != LabelAtoms.None).SelectMany(mod => mod.LabelNames))
            labels.TryAdd(BioMassCalc.MONOISOTOPIC.StripLabelsFromFormula(label), label);
        return labels.Count == 0 ? null : labels;
    }

    // As EditCustomMoleculeDlg.PopulateIonMobilityUnits: the units of the document's ion mobilities when they all have the same
    private void PopulateIonMobilityUnits()
    {
        if (string.IsNullOrEmpty(_ionMobility.Text) || IonMobilityUnits != eIonMobilityUnits.none)
            return;
        var candidates = TransitionIonMobilityFiltering.GetDocumentIonMobilityUnits(_document);
        if (candidates.Count == 1)
            _ionMobilityUnits.SelectedItem = IonMobilityFilter.IonMobilityUnitsL10NString(candidates.Single());
    }

    /// <summary>As EditCustomMoleculeDlg.OkDialog.</summary>
    private void OkDialog()
    {
        if (!ValidateNumbers())
            return;
        int charge = 0;
        if (HasCharge && !TryGetCharge(out charge, out var chargeMessage))
        {
            ShowError(chargeMessage!, _charge);
            return;
        }
        if (_formulaBox.FormulaError != null)
        {
            // User must fix the problem before we will admit the new values
            ShowError(_formulaBox.FormulaError, _formulaBox.FormulaTextBox);
            return;
        }
        if (HasCharge && _formulaBox.Adduct.IsEmpty)
        {
            if (_usageMode == UsageMode.Precursor)
            {
                ShowError(string.Format(CultureInfo.CurrentCulture, "\"{0}\" is not an adduct.", _formulaBox.FormulaTextBox.Text), _formulaBox.FormulaTextBox);
                return;
            }
            _formulaBox.SetAdduct(Adduct.NonProteomicProtonatedFromCharge(charge));
        }
        if (_formulaBox.NeutralFormula.Length == 0 &&
            (!ValidateNumber(_formulaBox.AverageTextBox, "Average", true) || !ValidateNumber(_formulaBox.MonoTextBox, "Monoisotopic", true)))
        {
            return;
        }
        var adduct = _formulaBox.Adduct;
        var monoMass = _formulaBox.MonoMass ?? new TypedMass(0, MassType.Monoisotopic);
        var averageMass = _formulaBox.AverageMass ?? new TypedMass(0, MassType.Average);
        if (GetMassError(monoMass, averageMass, adduct) is { } massError)
        {
            ShowError(massError, _formulaBox.FormulaTextBox);
            return;
        }
        if (HasPrecursor && !ValidateIonMobility())
            return;
        if (!TryCreateMolecule(monoMass, averageMass, adduct, out var molecule))
            return;
        if (GetDuplicateError(molecule, adduct) is { } duplicateError)
        {
            ShowError(duplicateError, HasPrecursor ? _formulaBox.FormulaTextBox : _name);
            return;
        }
        ResultMolecule = molecule;
        ResultAdduct = adduct;
        Close(true);
    }

    private bool ValidateNumbers()
    {
        if (HasRetentionTime && (!ValidateNumber(_retentionTime, "Retention time") || !ValidateNumber(_retentionTimeWindow, "Retention time window")))
            return false;
        if (HasRetentionTime && GetNumber(_retentionTimeWindow).HasValue && !GetNumber(_retentionTime).HasValue)
        {
            ShowError(SkylineResources.Peptide_ExplicitRetentionTimeWindow_Explicit_retention_time_window_requires_an_explicit_retention_time_value_, _retentionTimeWindow);
            return false;
        }
        if (HasPrecursor && (!ValidateNumber(_ionMobility, "Ion mobility") || !ValidateNumber(_ccs, "Collisional Cross Section (sqA)") ||
                             !ValidateNumber(_precursorCollisionEnergy, "Collision energy")))
        {
            return false;
        }
        return _usageMode != UsageMode.Fragment ||
               ValidateNumber(_collisionEnergy, "Collision energy") &&
               ValidateNumber(_ionMobilityOffset, "High energy ion mobility offset") && ValidateNumber(_sLens, "S-Lens") &&
               ValidateNumber(_coneVoltage, "Cone voltage") && ValidateNumber(_declusteringPotential, "Declustering potential");
    }

    private bool ValidateNumber(TextBox textBox, string name, bool isRequired = false)
    {
        if (GetNumber(textBox).HasValue || !isRequired && string.IsNullOrWhiteSpace(textBox.Text))
            return true;
        ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name), textBox);
        return false;
    }

    // Ion mobility value must have ion mobility units
    private bool ValidateIonMobility()
    {
        if (GetNumber(_ionMobility) is not { } ionMobility)
            return true;
        if (IonMobilityUnits == eIonMobilityUnits.none)
        {
            ShowError(SkylineResources.EditCustomMoleculeDlg_OkDialog_Please_specify_the_ion_mobility_units_, _ionMobilityUnits);
            return false;
        }
        if (ionMobility > 0 || ionMobility < 0 && IonMobilityFilter.AcceptNegativeMobilityValues(IonMobilityUnits))
            return true;
        ShowError(string.Format(CultureInfo.CurrentCulture,
            SkylineResources.SmallMoleculeTransitionListReader_ReadPrecursorOrProductColumns_Invalid_ion_mobility_value__0_, ionMobility), _ionMobility);
        return false;
    }

    private string? GetMassError(TypedMass monoMass, TypedMass averageMass, Adduct adduct)
    {
        if (Math.Min(monoMass.Value, averageMass.Value) < CustomMolecule.MIN_MASS)
        {
            return string.Format(CultureInfo.CurrentCulture,
                SkylineResources.EditCustomMoleculeDlg_OkDialog_Custom_molecules_must_have_a_mass_greater_than_or_equal_to__0__, CustomMolecule.MIN_MASS);
        }
        if (Math.Max(monoMass.Value, averageMass.Value) > CustomMolecule.MAX_MASS)
        {
            return string.Format(CultureInfo.CurrentCulture,
                SkylineResources.EditCustomMoleculeDlg_OkDialog_Custom_molecules_must_have_a_mass_less_than_or_equal_to__0__, CustomMolecule.MAX_MASS);
        }
        var transitionSettings = _document.Settings.TransitionSettings;
        if (HasCharge && (!transitionSettings.IsMeasurablePrecursor(adduct.MzFromNeutralMass(monoMass, MassType.Monoisotopic)) ||
                          !transitionSettings.IsMeasurablePrecursor(adduct.MzFromNeutralMass(averageMass, MassType.Average))))
        {
            return SkylineResources.SkylineWindow_AddMolecule_The_precursor_m_z_for_this_molecule_is_out_of_range_for_your_instrument_settings_;
        }
        return null;
    }

    private bool TryCreateMolecule(TypedMass monoMass, TypedMass averageMass, Adduct adduct, out CustomMolecule molecule)
    {
        molecule = ResultMolecule!;
        string formula = _formulaBox.NeutralFormula;
        string name = _name.Text?.Trim() ?? string.Empty;
        try
        {
            if (_usageMode == UsageMode.Precursor)
            {
                // Only the adduct changes: does it make sense with the formula?
                if (formula.Length > 0)
                    adduct.ApplyToFormula(formula);
                return true;
            }
            if (formula.Length == 0)
            {
                molecule = new CustomMolecule(monoMass, averageMass, name);
                return true;
            }
            molecule = new CustomMolecule(formula, name.Length == 0 ? formula : name);
            // The formula must make sense with the precursors, which may not remove more atoms than it has
            foreach (var childAdduct in ChildAdducts)
                childAdduct.ApplyToFormula(formula);
            return true;
        }
        catch (Exception x) when (x is InvalidOperationException || SmallMoleculeTransitionListReader.IsParserException(x))
        {
            ShowError(x.Message, _formulaBox.FormulaTextBox);
            return false;
        }
    }

    // Adducts are compared as formulas so proteomic and non-proteomic protonation are the same
    private string? GetDuplicateError(CustomMolecule molecule, Adduct adduct)
    {
        foreach (var id in ExistingIds.Where(id => !ReferenceEquals(id, InitialId)))
        {
            if (id is TransitionGroup group && Equals(group.LabelType, LabelType) && Equals(group.PrecursorAdduct.AsFormula(), adduct.AsFormula()))
                return SkylineResources.EditCustomMoleculeDlg_OkDialog_A_precursor_with_that_adduct_and_label_type_already_exists_;
            if (id is Transition transition && Equals(transition.CustomIon, molecule) && Equals(transition.Adduct.AsFormula(), adduct.AsFormula()))
                return "A similar transition already exists.";
        }
        return null;
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDlg.Show(this, message);
    }
}

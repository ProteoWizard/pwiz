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
using Avalonia.Media;
using pwiz.Common.Chemistry;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// The chemical formula of a molecule, its adduct or both, with the masses, or the m/z values when there is an
/// adduct, as Skyline's FormulaBox. Without a formula the masses can be edited.
/// </summary>
internal sealed class FormulaBox : StackPanel
{
    public enum EditMode { FormulaOnly, AdductOnly, FormulaAndAdduct }

    private static readonly string[] SYMBOLS =
    {
        BioMassCalc.H, BioMassCalc.H2, BioMassCalc.H3, BioMassCalc.C, BioMassCalc.C13, BioMassCalc.C14, BioMassCalc.N,
        BioMassCalc.N15, BioMassCalc.O, BioMassCalc.O18, BioMassCalc.P, BioMassCalc.P32, BioMassCalc.S, BioMassCalc.S33,
        BioMassCalc.S34, BioMassCalc.Cl, BioMassCalc.Cl37, BioMassCalc.Br, BioMassCalc.Br81,
    };

    private readonly EditMode _editMode;
    // The masses of a molecule known only by them: they stay when its adduct changes
    private readonly TypedMass? _fixedMonoMass;
    private readonly TypedMass? _fixedAverageMass;
    private readonly TextBox _formula = new() { Name = "textFormula", Width = 260 };
    private readonly TextBox _mono = new() { Name = "textMono", Width = 140 };
    private readonly TextBox _average = new() { Name = "textAverage", Width = 140 };
    private IReadOnlyDictionary<string, string>? _isotopeLabels;
    private bool _updating;

    /// <param name="label">The label of the formula</param>
    /// <param name="editMode">What of the formula and adduct can be edited</param>
    /// <param name="molecule">The molecule shown first, or null for a new one</param>
    /// <param name="adduct">The adduct shown first, or empty to show masses</param>
    public FormulaBox(string label, EditMode editMode, CustomMolecule? molecule, Adduct adduct)
    {
        _editMode = editMode;
        Spacing = 3;
        bool hasFormula = molecule != null && !molecule.ParsedMolecule.IsMassOnly;
        NeutralFormula = hasFormula ? molecule!.ParsedMolecule.ToString() : string.Empty;
        Adduct = adduct;
        if (molecule != null && !hasFormula)
        {
            MonoMass = _fixedMonoMass = molecule.MonoisotopicMass;
            AverageMass = _fixedAverageMass = molecule.AverageMass;
        }

        var insert = new Button { Name = "btnFormula", Content = "\u25B8", Flyout = CreateMenu() };
        var formulaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        formulaRow.Children.Add(_formula);
        formulaRow.Children.Add(insert);
        bool isMz = !adduct.IsEmpty;
        Children.Add(new TextBlock { Text = label });
        Children.Add(formulaRow);
        var masses = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,16,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), Margin = new Thickness(0, 6, 0, 0) };
        AddCell(masses, new TextBlock { Text = isMz ? "Monoisotopic m/z:" : "Monoisotopic mass:" }, 0, 0);
        AddCell(masses, _mono, 1, 0);
        AddCell(masses, new TextBlock { Text = isMz ? "Average m/z:" : "Average mass:" }, 0, 2);
        AddCell(masses, _average, 1, 2);
        Children.Add(masses);

        ShowFormula();
        ParseFormula();
        _formula.TextChanged += (_, _) => Update(ParseFormula);
        _mono.TextChanged += (_, _) => Update(() => MonoMass = MassFromText(_mono, MassType.Monoisotopic));
        _average.TextChanged += (_, _) => Update(() => AverageMass = MassFromText(_average, MassType.Average));
    }

    /// <summary>The formula without its adduct, empty for a molecule known only by its masses.</summary>
    public string NeutralFormula { get; private set; }

    public Adduct Adduct { get; private set; }

    /// <summary>The mass of the neutral molecule, or null when it is not known.</summary>
    public TypedMass? MonoMass { get; private set; }

    /// <summary>The mass of the neutral molecule, or null when it is not known.</summary>
    public TypedMass? AverageMass { get; private set; }

    /// <summary>What is wrong with the formula typed, or null.</summary>
    public string? FormulaError { get; private set; }

    public TextBox FormulaTextBox => _formula;
    public TextBox MonoTextBox => _mono;
    public TextBox AverageTextBox => _average;

    /// <summary>Raised when typing a formula has changed the adduct.</summary>
    public event Action? AdductChanged;

    /// <summary>Isotope labels to calculate the masses with, from the formulas they replace, unless the adduct has its own.</summary>
    public void SetIsotopeLabels(IReadOnlyDictionary<string, string>? isotopeLabels)
    {
        _isotopeLabels = isotopeLabels;
        Update(ParseFormula);
    }

    /// <summary>Changes the adduct, in the formula shown and in the m/z values.</summary>
    public void SetAdduct(Adduct adduct)
    {
        Update(() =>
        {
            Adduct = adduct;
            ShowFormula();
            ParseFormula();
        });
    }

    private static void AddCell(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    private static TypedMass CalculateMass(BioMassCalc massCalc, string formula) =>
        SequenceMassCalc.FormulaMass(massCalc, formula, SequenceMassCalc.MassPrecision);

    // Changes made to one field by editing another do not count as edits
    private void Update(Action action)
    {
        if (_updating)
            return;
        _updating = true;
        try
        {
            action();
        }
        finally
        {
            _updating = false;
        }
    }

    private void ShowFormula()
    {
        string adductFormula = Adduct.IsEmpty ? string.Empty : Adduct.AdductFormula;
        _formula.Text = _editMode switch
        {
            EditMode.AdductOnly => adductFormula,
            EditMode.FormulaOnly => NeutralFormula,
            _ => NeutralFormula + adductFormula,
        };
    }

    /// <summary>As FormulaBox.UpdateAverageAndMonoTextsForFormula: the formula, adduct and masses of the text typed.</summary>
    private void ParseFormula()
    {
        FormulaError = null;
        bool valid = true;
        var adductBefore = Adduct;
        try
        {
            string text = _formula.Text?.Trim() ?? string.Empty;
            if (_editMode == EditMode.AdductOnly && text.Length > 0 && !text.StartsWith('['))
                text = '[' + text + ']'; // Assume they're trying to type an adduct
            string formula = _editMode == EditMode.AdductOnly ? NeutralFormula + text : text;
            if (formula.StartsWith('[') || !IonInfo.IsFormulaWithAdduct(formula, out _, out var adduct, out var neutralFormula, true))
            {
                neutralFormula = _editMode == EditMode.AdductOnly ? NeutralFormula : formula;
                if (Adduct.TryParse(text, out adduct, Adduct.ADDUCT_TYPE.non_proteomic, true))
                {
                    if (_editMode != EditMode.AdductOnly)
                        neutralFormula = string.Empty;
                }
                else
                {
                    adduct = Adduct.EMPTY;
                }
            }
            if (_editMode != EditMode.AdductOnly)
                NeutralFormula = neutralFormula;
            if (_editMode != EditMode.FormulaOnly)
                Adduct = adduct;
            if (_editMode == EditMode.AdductOnly && adduct.IsEmpty || _editMode == EditMode.FormulaOnly && !adduct.IsEmpty)
                valid = false;
            if (NeutralFormula.Length > 0)
                CalculateMasses();
            else
                UpdateMassesForAdduct();
        }
        catch (Exception x) when (x is InvalidOperationException or InvalidDataException or ArgumentException or InvalidChemicalModificationException)
        {
            valid = false;
            FormulaError = x.Message;
        }
        if (valid)
            _formula.ClearValue(TextBox.ForegroundProperty);
        else
            _formula.Foreground = Brushes.Red;
        if (!valid && NeutralFormula.Length > 0)
        {
            MonoMass = AverageMass = null;
            _mono.Text = _average.Text = string.Empty;
        }
        ToolTip.SetTip(_formula, FormulaError ?? (_editMode == EditMode.FormulaOnly ? null : Adduct.Tips.Trim()));
        // Without a formula the masses are edited instead, unless the molecule is not
        _mono.IsEnabled = _average.IsEnabled = _editMode != EditMode.AdductOnly && NeutralFormula.Length == 0;
        if (!Equals(adductBefore, Adduct))
            AdductChanged?.Invoke();
    }

    private void CalculateMasses()
    {
        if (Molecule.Parse(NeutralFormula).Values.Any(count => count < 0))
        {
            throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture,
                "The formula \"{0}\" would result in negative atom counts.", NeutralFormula));
        }
        string formula = NeutralFormula;
        // An isotope declared by the adduct takes precedence
        if (_isotopeLabels != null && (Adduct.IsEmpty || !Adduct.HasIsotopeLabels))
            formula = _isotopeLabels.Aggregate(formula, (current, pair) => current.Replace(pair.Key, pair.Value));
        MonoMass = CalculateMass(BioMassCalc.MONOISOTOPIC, formula);
        AverageMass = CalculateMass(BioMassCalc.AVERAGE, formula);
        ShowMasses();
    }

    // The masses of a new molecule are those which give the m/z values typed; a known molecule keeps its own
    private void UpdateMassesForAdduct()
    {
        if (_fixedMonoMass == null)
        {
            MonoMass = MassFromText(_mono, MassType.Monoisotopic);
            AverageMass = MassFromText(_average, MassType.Average);
            return;
        }
        MonoMass = _fixedMonoMass;
        AverageMass = _fixedAverageMass;
        ShowMasses();
    }

    private void ShowMasses()
    {
        _mono.Text = TextFromMass(MonoMass, MassType.Monoisotopic);
        _average.Text = TextFromMass(AverageMass, MassType.Average);
    }

    private string TextFromMass(TypedMass? mass, MassType massType)
    {
        if (mass is not { } value)
            return string.Empty;
        double result = Adduct.IsEmpty
            ? value.Value
            : Math.Abs(SequenceMassCalc.PersistentMZ(Adduct.MzFromNeutralMass(value.Value, massType)));
        return result.ToString(CultureInfo.CurrentCulture);
    }

    private TypedMass? MassFromText(TextBox textBox, MassType massType)
    {
        if (!double.TryParse(textBox.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var value))
            return null;
        return Adduct.IsEmpty ? new TypedMass(value, massType) : new TypedMass(Adduct.MassFromMz(value, massType), massType);
    }

    // As FormulaBox's popup menu: the elements to insert where the cursor is, and the adducts by charge
    private MenuFlyout CreateMenu()
    {
        var menu = new MenuFlyout();
        if (_editMode != EditMode.AdductOnly)
        {
            foreach (var symbol in SYMBOLS)
            {
                // Header text takes an underscore for an access key, which no symbol has
                menu.Items.Add(CreateItem(symbol, () => InsertSymbol(symbol)));
            }
        }
        if (_editMode != EditMode.FormulaOnly)
        {
            foreach (var charge in new[] { 1, 2, 3, -1, -2, -3 })
                menu.Items.Add(CreateAdductMenu(charge));
        }
        return menu;
    }

    private MenuItem CreateAdductMenu(int charge)
    {
        var menu = new MenuItem { Header = "Adducts " + new string(charge > 0 ? '+' : '-', Math.Abs(charge)) };
        var more = new MenuItem { Header = "More" };
        var shown = new HashSet<Adduct>();
        foreach (var adduct in Adduct.MenuOrder(Adduct.COMMON_CHARGEONLY_ADDUCTS, charge))
        {
            shown.Add(adduct);
            menu.Items.Add(CreateItem(adduct.ToString(), () => ReplaceAdduct(adduct)));
        }
        foreach (var adduct in Adduct.MenuOrder(Adduct.DEFACTO_STANDARD_ADDUCTS, charge).Where(shown.Add))
        {
            // Another level for the more exotic adducts, and those which follow them
            var parent = more.Items.Count > 0 || adduct.GetComposition().Count > 2 ? more : menu;
            parent.Items.Add(CreateItem(adduct.ToString(), () => ReplaceAdduct(adduct)));
        }
        if (more.Items.Count > 0)
            menu.Items.Add(more);
        return menu;
    }

    private static MenuItem CreateItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void InsertSymbol(string symbol)
    {
        string text = _formula.Text ?? string.Empty;
        int insertAt = Math.Clamp(_formula.CaretIndex, 0, text.Length);
        _formula.Text = text.Insert(insertAt, symbol);
        _formula.CaretIndex = insertAt + symbol.Length;
        _formula.Focus();
    }

    private void ReplaceAdduct(Adduct adduct)
    {
        string text = _formula.Text ?? string.Empty;
        int start = text.LastIndexOf('[');
        if (start >= 0 && text.IndexOf(']') > start)
            text = text[..start];
        _formula.Text = text + adduct;
    }
}

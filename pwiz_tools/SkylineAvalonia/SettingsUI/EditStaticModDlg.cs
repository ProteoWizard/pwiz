/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using pwiz.Skyline.Model.Crosslinking;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Defines a structural or an isotope modification, as Skyline's EditStaticModDlg (Edit Structural
/// Modification, Edit Isotope Modification): its name, the amino acids and the terminus it applies to, and
/// either a chemical formula, the atoms that are labeled (isotope modifications only), or monoisotopic and
/// average masses. A structural modification may be variable; an isotope modification has a relative
/// retention time. Typing or choosing the name of a Unimod modification fills in the rest. Loss >> shows the
/// neutral losses of a structural modification, to add, edit and delete. Closing with OK gives the modification;
/// Cancel gives null.
/// </summary>
internal sealed class EditStaticModDlg : Window
{
    private const char SEPARATOR_AA = ',';
    private const double MIN_MASS = -1500;
    private const double MAX_MASS = 5000;

    private readonly StaticMod? _original;
    private readonly IReadOnlyList<StaticMod> _existing;
    private readonly bool _heavy;
    private bool _filling;

    private readonly TextBox _name = new() { Width = 300 };
    private readonly ComboBox _uniMod = new() { Width = 300 };
    private readonly TextBox _aminoAcids = new() { Width = 120 };
    private readonly ComboBox _terminus = new() { MinWidth = 70 };
    private readonly CheckBox _variable = new() { Content = "Variable" };
    private readonly CheckBox _crosslinker = new() { Name = "cbCrosslinker", Content = "Crosslinker" };
    private readonly TextBox _formula = new() { Width = 220 };
    private readonly CheckBox _label13C = new() { Content = "13C" };
    private readonly CheckBox _label15N = new() { Content = "15N" };
    private readonly CheckBox _label18O = new() { Content = "18O" };
    private readonly CheckBox _label2H = new() { Content = "2H" };
    // Offered only for a modification which already has one of them, as Skyline's are
    private readonly CheckBox _label37Cl = new() { Content = "37Cl", IsVisible = false };
    private readonly CheckBox _label81Br = new() { Content = "81Br", IsVisible = false };
    private readonly TextBox _monoMass = new() { Width = 120 };
    private readonly TextBox _averageMass = new() { Width = 120 };
    private readonly ComboBox _relativeRT = new() { MinWidth = 160 };
    private readonly Button _showLoss = new() { HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _lossPanel = new() { Spacing = 3 };
    private readonly ListBox _losses = new() { Height = 80 };
    private readonly Button _addLoss = new() { Content = "Add neutral loss" };
    private readonly Button _editLoss = new() { Content = "Edit neutral loss" };
    private readonly Button _deleteLoss = new() { Content = "Delete neutral loss" };

    public EditStaticModDlg(StaticMod? modification, IEnumerable<StaticMod> existing, bool heavy)
    {
        _original = modification;
        _existing = existing.ToList();
        _heavy = heavy;
        Title = heavy ? "Edit Isotope Modification" : "Edit Structural Modification";
        Width = 360;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _terminus.ItemsSource = new[] { string.Empty, ModTerminus.N.ToString(), ModTerminus.C.ToString() };
        _terminus.SelectedIndex = 0;
        _relativeRT.ItemsSource = new[]
        {
            RelativeRT.Matching.GetLocalizedString(),
            RelativeRT.Overlapping.GetLocalizedString(),
            RelativeRT.Preceding.GetLocalizedString(),
            RelativeRT.Unknown.GetLocalizedString(),
        };
        _relativeRT.SelectedIndex = 0;
        var uniModNames = (heavy ? UniMod.DictIsotopeModNames : UniMod.DictStructuralModNames).Keys.ToList();
        uniModNames.Sort(StringComparer.CurrentCultureIgnoreCase);
        _uniMod.ItemsSource = uniModNames;

        ShowLoss = false;
        UpdateLossButtons();
        if (modification != null)
        {
            _name.Text = modification.Name;
            Fill(modification);
        }
        _name.TextChanged += (_, _) => NameChanged();
        _uniMod.SelectionChanged += (_, _) => UniModChosen();

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        AddField(panel, "Name:", _name);
        AddField(panel, "Unimod modification:", _uniMod);
        AddField(panel, "Amino acid:", _aminoAcids);
        AddField(panel, "Terminus:", _terminus);
        if (!heavy)
        {
            _variable.Margin = new Thickness(0, 6, 0, 0);
            panel.Children.Add(_variable);
            panel.Children.Add(_crosslinker);
            _variable.IsEnabled = _crosslinker.IsChecked != true;
            _crosslinker.IsCheckedChanged += (_, _) => _variable.IsEnabled = _crosslinker.IsChecked != true;
        }
        else
        {
            var labels = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 6, 0, 0) };
            labels.Children.Add(_label13C);
            labels.Children.Add(_label15N);
            labels.Children.Add(_label18O);
            labels.Children.Add(_label2H);
            labels.Children.Add(_label37Cl);
            labels.Children.Add(_label81Br);
            panel.Children.Add(labels);
        }
        AddField(panel, "Chemical formula:", _formula);
        AddField(panel, "Monoisotopic mass:", _monoMass);
        AddField(panel, "Average mass:", _averageMass);
        if (heavy)
            AddField(panel, "Relative retention time:", _relativeRT);
        else
            AddLossControls(panel);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var dock = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(panel);
        Content = dock;
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) });
        control.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(control);
    }

    /// <summary>Shows everything about a modification but its name.</summary>
    private void Fill(StaticMod modification)
    {
        _filling = true;
        try
        {
            _aminoAcids.Text = modification.AAs ?? string.Empty;
            _terminus.SelectedItem = modification.Terminus?.ToString() ?? string.Empty;
            _variable.IsChecked = modification.IsVariable;
            _formula.Text = modification.Formula ?? string.Empty;
            _label13C.IsChecked = (modification.LabelAtoms & LabelAtoms.C13) != 0;
            _label15N.IsChecked = (modification.LabelAtoms & LabelAtoms.N15) != 0;
            _label18O.IsChecked = (modification.LabelAtoms & LabelAtoms.O18) != 0;
            _label2H.IsChecked = (modification.LabelAtoms & LabelAtoms.H2) != 0;
            _label37Cl.IsChecked = _label37Cl.IsVisible = modification.Label37Cl;
            _label81Br.IsChecked = _label81Br.IsVisible = modification.Label81Br;
            _crosslinker.IsChecked = modification.CrosslinkerSettings != null;
            bool showMasses = string.IsNullOrEmpty(modification.Formula) && modification.LabelAtoms == LabelAtoms.None;
            _monoMass.Text = showMasses ? FormatMass(modification.MonoisotopicMass) : string.Empty;
            _averageMass.Text = showMasses ? FormatMass(modification.AverageMass) : string.Empty;
            _relativeRT.SelectedItem = modification.RelativeRT.GetLocalizedString();
            SetLosses(modification.Losses ?? Array.Empty<FragmentLoss>());
            ShowLoss = !_heavy && modification.HasLoss;
        }
        finally
        {
            _filling = false;
        }
    }

    private void AddLossControls(Panel panel)
    {
        _showLoss.Margin = new Thickness(0, 8, 0, 0);
        _showLoss.Click += (_, _) => ShowLoss = !ShowLoss;
        _losses.SelectionChanged += (_, _) => UpdateLossButtons();
        _addLoss.Click += (_, _) => _ = AddLoss();
        _editLoss.Click += (_, _) => _ = EditLoss();
        _deleteLoss.Click += (_, _) => DeleteLoss();
        var buttons = new WrapPanel();
        foreach (var button in new[] { _addLoss, _editLoss, _deleteLoss })
        {
            button.Margin = new Thickness(0, 0, 4, 4);
            buttons.Children.Add(button);
        }
        _lossPanel.Children.Add(new TextBlock { Text = "Losses:", Margin = new Thickness(0, 6, 0, 0) });
        _lossPanel.Children.Add(_losses);
        _lossPanel.Children.Add(buttons);
        panel.Children.Add(_showLoss);
        panel.Children.Add(_lossPanel);
    }

    /// <summary>Whether the losses show, as Skyline's Loss >> button shows and hides them.</summary>
    private bool ShowLoss
    {
        get => _lossPanel.IsVisible;
        set
        {
            _lossPanel.IsVisible = value;
            _showLoss.Content = value ? "Loss <<" : "Loss >>";
        }
    }

    private List<FragmentLoss> Losses => _losses.Items.OfType<FragmentLoss>().ToList();

    private void SetLosses(IEnumerable<FragmentLoss> losses, FragmentLoss? selected = null)
    {
        _losses.Items.Clear();
        foreach (var loss in FragmentLoss.SortByMz(losses.ToArray()))
            _losses.Items.Add(loss);
        _losses.SelectedItem = selected;
        UpdateLossButtons();
    }

    private void UpdateLossButtons()
    {
        _editLoss.IsEnabled = _deleteLoss.IsEnabled = _losses.SelectedItem != null;
    }

    private async Task AddLoss()
    {
        var losses = Losses;
        var loss = await new EditFragmentLossDlg(null, losses).ShowDialog<FragmentLoss?>(this);
        if (loss != null)
            SetLosses(losses.Append(loss), loss);
    }

    private async Task EditLoss()
    {
        if (_losses.SelectedItem is not FragmentLoss lossEdit)
            return;
        var losses = Losses;
        losses.Remove(lossEdit);
        var loss = await new EditFragmentLossDlg(lossEdit, losses).ShowDialog<FragmentLoss?>(this);
        if (loss != null)
            SetLosses(losses.Append(loss), loss);
    }

    private void DeleteLoss()
    {
        int indexSelected = _losses.SelectedIndex;
        if (indexSelected < 0)
            return;
        _losses.Items.RemoveAt(indexSelected);
        _losses.SelectedIndex = Math.Min(indexSelected, _losses.Items.Count - 1);
    }

    private static string FormatMass(double? mass) => mass?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;

    /// <summary>A name which is that of a Unimod modification fills in the rest, when defining a new modification.</summary>
    private void NameChanged()
    {
        if (_filling || _original != null)
            return;
        var uniMod = UniMod.GetModification(_name.Text?.Trim() ?? string.Empty, !_heavy);
        if (uniMod != null)
            Fill(uniMod);
    }

    private void UniModChosen()
    {
        if (_uniMod.SelectedItem is not string name)
            return;
        var uniMod = UniMod.GetModification(name, !_heavy);
        if (uniMod == null)
            return;
        _filling = true;
        try
        {
            _name.Text = name;
        }
        finally
        {
            _filling = false;
        }
        Fill(uniMod);
    }

    private LabelAtoms GetLabelAtoms()
    {
        var labelAtoms = LabelAtoms.None;
        if (!_heavy)
            return labelAtoms;
        if (_label13C.IsChecked == true)
            labelAtoms |= LabelAtoms.C13;
        if (_label15N.IsChecked == true)
            labelAtoms |= LabelAtoms.N15;
        if (_label18O.IsChecked == true)
            labelAtoms |= LabelAtoms.O18;
        if (_label2H.IsChecked == true)
            labelAtoms |= LabelAtoms.H2;
        if (_label37Cl.IsChecked == true)
            labelAtoms |= LabelAtoms.Cl37;
        if (_label81Br.IsChecked == true)
            labelAtoms |= LabelAtoms.Br81;
        return labelAtoms;
    }

    /// <summary>As EditStaticModDlg.OkDialog.</summary>
    private void OkDialog()
    {
        var name = _name.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} cannot be empty.", "Name"), _name);
            return;
        }
        if ((_original == null || !Equals(name, _original.Name)) && _existing.Any(mod => Equals(mod.Name, name)))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The modification '{0}' already exists.", name), _name);
            return;
        }

        // The amino acids in the cleanest possible format, as "K, R"
        string? aas = string.Join(@", ", (_aminoAcids.Text ?? string.Empty).Split(SEPARATOR_AA)
            .Select(aa => aa.Trim()).Where(aa => aa.Length > 0));
        if (aas.Length == 0)
            aas = null;
        ModTerminus? term = null;
        if (_terminus.SelectedItem is string termString && termString.Length > 0)
            term = (ModTerminus)Enum.Parse(typeof(ModTerminus), termString);
        bool isVariable = !_heavy && _variable.IsChecked == true;
        if (isVariable && aas == null && term == null)
        {
            ShowError("Variable modifications must specify amino acid or terminus.", _aminoAcids);
            return;
        }

        string? formula = _formula.Text?.Trim();
        if (string.IsNullOrEmpty(formula))
            formula = null;
        var labelAtoms = formula == null ? GetLabelAtoms() : LabelAtoms.None;
        double? monoMass = null;
        double? avgMass = null;
        IList<FragmentLoss>? losses = Losses.Count > 0 ? Losses : null;
        if (formula != null)
        {
            try
            {
                SequenceMassCalc.FormulaMass(BioMassCalc.MONOISOTOPIC, formula, SequenceMassCalc.MassPrecision);
            }
            catch (ArgumentException x)
            {
                ShowError(x.Message, _formula);
                return;
            }
        }
        else if (labelAtoms == LabelAtoms.None)
        {
            // The masses may both be empty if there are losses
            bool hasMass = !string.IsNullOrWhiteSpace(_monoMass.Text) || !string.IsNullOrWhiteSpace(_averageMass.Text);
            if (hasMass || losses == null)
            {
                if (!TryGetMass(_monoMass, "Monoisotopic mass", out var mass))
                    return;
                monoMass = mass;
                if (!TryGetMass(_averageMass, "Average mass", out mass))
                    return;
                avgMass = mass;
            }
            else if (isVariable)
            {
                ShowError("The variable checkbox only applies to precursor modification.  Product ion losses are inherently variable.", _variable);
                return;
            }
        }
        else if (aas == null && term.HasValue)
        {
            ShowError("Labeled atoms on terminal modification are not valid.", _terminus);
            return;
        }

        var relativeRT = RelativeRT.Matching;
        if (_heavy && _relativeRT.SelectedItem is string relativeRTText)
            relativeRT = RelativeRTExtension.GetEnum(relativeRTText);

        StaticMod newMod;
        try
        {
            newMod = new StaticMod(name, aas, term, isVariable, formula, labelAtoms, relativeRT, monoMass, avgMass, losses);
            if (!_heavy && _crosslinker.IsChecked == true)
                newMod = newMod.ChangeCrosslinkerSettings(CrosslinkerSettings.EMPTY);
        }
        catch (Exception x)
        {
            ShowError(x.Message, _name);
            return;
        }

        // A modification which is as Unimod defines the one of its name is the Unimod modification
        var uniMod = UniMod.GetModification(name, !_heavy);
        if (uniMod != null && newMod.Equivalent(uniMod))
            newMod = uniMod.MatchVariableAndLossInclusion(newMod);

        var equivalent = _existing.FirstOrDefault(mod => newMod.Equivalent(mod) && !Equals(mod, _original));
        if (equivalent == null)
        {
            Close(newMod);
            return;
        }
        var message = string.Join(Environment.NewLine,
            "There is an existing modification with the same settings:",
            string.Format(CultureInfo.CurrentCulture, "'{0}'.", equivalent.Name),
            string.Empty,
            "Continue?");
        MessageDialog.ShowAsync(this, message, MainWindow.AppName, MessageButtons.OkCancel).ContinueWith(task =>
        {
            if (task.Result == MessageResult.Ok)
                Close(newMod);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>As MessageBoxHelper.ValidateDecimalTextBox for a mass a modification may have.</summary>
    private bool TryGetMass(TextBox textBox, string name, out double mass)
    {
        if (!double.TryParse(textBox.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out mass))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name), textBox);
            return false;
        }
        if (mass < MIN_MASS)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, MIN_MASS), textBox);
            return false;
        }
        if (mass > MAX_MASS)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, MAX_MASS), textBox);
            return false;
        }
        return true;
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}

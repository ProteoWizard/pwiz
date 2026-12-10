/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// The peptide settings, as Skyline's PeptideSettingsUI (Peptide Settings). Its Modifications and
/// Quantification tabs are here. Modifications has the structural and isotope modifications, each a checked
/// list of the modifications of the user's settings which can be edited, the isotope label type whose
/// modifications are shown, the internal standard type, and the most variable modifications and neutral
/// losses a peptide may have. Quantification has the regression fit, normalization method, simple precursor
/// ratios, regression weighting, MS level, units, the figures of merit (how the LOD is calculated, the max
/// LOQ CV and bias), and the qualitative ion ratio threshold. The other peptide settings stay as the document
/// has them. Closing with OK gives the peptide settings as chosen, which <see cref="ChangeDocument"/> puts
/// into a document; Cancel gives null.
/// </summary>
internal sealed class PeptideSettingsUI : Window
{
    /// <summary>The tabs this dialog has, of Skyline's.</summary>
    public enum TABS { Modifications, Quantification }

    // As PeptideSettingsUI._quantMsLevels, which the MS level choices All, 1 and 2 stand for
    private static readonly int?[] QUANT_MS_LEVELS = { null, 1, 2 };

    private readonly SrmDocument _document;
    private readonly PeptideSettings _peptideSettings;
    private readonly QuantificationSettings _quantification;
    private readonly TabControl _tabs = new();

    // Modifications
    private readonly CheckedListBox _staticMods = new() { Height = 96 };
    private readonly CheckedListBox _heavyMods = new() { Height = 96 };
    private readonly ComboBox _maxVariableMods = new() { MinWidth = 70 };
    private readonly ComboBox _maxNeutralLosses = new() { MinWidth = 70 };
    private readonly ComboBox _labelType = new() { MinWidth = 160 };
    private readonly ComboBox _standardType = new() { MinWidth = 160 };
    private readonly List<TypedModifications> _typedHeavyMods;
    private readonly string _standardTypeLoaded;
    private int _labelTypeIndex;

    // Quantification
    private readonly ComboBox _regressionFit = new() { MinWidth = 220 };
    private readonly ComboBox _normalizationMethod = new() { MinWidth = 220 };
    private readonly CheckBox _simpleRatios = new() { Content = "Simple precursor ratios" };
    private readonly ComboBox _regressionWeighting = new() { MinWidth = 220 };
    private readonly ComboBox _msLevel = new() { MinWidth = 100 };
    private readonly TextBox _units = new() { MinWidth = 220 };
    private readonly ComboBox _lodMethod = new() { MinWidth = 220 };
    private readonly TextBox _maxLoqCv = new() { Width = 70 };
    private readonly TextBox _maxLoqBias = new() { Width = 70 };
    private readonly TextBox _ionRatioThreshold = new() { Width = 70 };
    private bool _loading;

    public PeptideSettingsUI(SrmDocument document, TABS? tab = null)
    {
        _document = document;
        _peptideSettings = document.Settings.PeptideSettings;
        _quantification = _peptideSettings.Quantification;
        Title = "Peptide Settings";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var modifications = _peptideSettings.Modifications;
        _typedHeavyMods = modifications.GetHeavyModifications().ToList();
        if (_typedHeavyMods.Count == 0)
            _typedHeavyMods.Add(new TypedModifications(IsotopeLabelType.heavy, new StaticMod[0]));
        _standardTypeLoaded = modifications.InternalStandardTypes.Count == 0
            ? IsotopeLabelType.NONE_NAME
            : modifications.InternalStandardTypes[0].Name;

        _loading = true;
        try
        {
            LoadModifications(modifications);

            _regressionFit.ItemsSource = RegressionFit.All.ToList();
            _regressionFit.SelectedItem = _quantification.RegressionFit;
            _normalizationMethod.ItemsSource = NormalizationMethods(_quantification.NormalizationMethod);
            _normalizationMethod.SelectedItem = _quantification.NormalizationMethod ?? NormalizationMethod.NONE;
            _simpleRatios.IsChecked = _quantification.SimpleRatios;
            _regressionWeighting.ItemsSource = RegressionWeighting.All.ToList();
            _regressionWeighting.SelectedItem = _quantification.RegressionWeighting;
            _msLevel.ItemsSource = new[] { "All", "1", "2" };
            _msLevel.SelectedIndex = Math.Max(0, Array.IndexOf(QUANT_MS_LEVELS, _quantification.MsLevel));
            _units.Text = _quantification.Units ?? string.Empty;
            UpdateLodOptions(_quantification.LodCalculation ?? LodCalculation.NONE);
            _maxLoqCv.Text = Format(_quantification.MaxLoqCv);
            _maxLoqBias.Text = Format(_quantification.MaxLoqBias);
            _ionRatioThreshold.Text = Format(_quantification.QualitativeIonRatioThreshold);
        }
        finally
        {
            _loading = false;
        }
        _regressionFit.SelectionChanged += (_, _) => RegressionFitChanged();
        _labelType.SelectionChanged += (_, _) => LabelTypeChanged();

        _tabs.ItemsSource = new[]
        {
            new TabItem { Header = "Modifications", Content = CreateModificationsTab() },
            new TabItem { Header = "Quantification", Content = CreateQuantificationTab() },
        };
        _tabs.SelectedIndex = (int)(tab ?? TABS.Quantification);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(_tabs);
        Content = panel;
    }

    private static string Format(double? value) => value?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;

    /// <summary>The tab that is showing.</summary>
    public TABS SelectedTab
    {
        get => (TABS)Math.Max(0, _tabs.SelectedIndex);
        set => _tabs.SelectedIndex = (int)value;
    }

    private void LoadModifications(PeptideModifications modifications)
    {
        LoadModList(_staticMods, Settings.Default.StaticModList, modifications.StaticModifications);
        _maxVariableMods.ItemsSource = Enumerable.Range(PeptideModifications.MIN_MAX_VARIABLE_MODS,
            PeptideModifications.MAX_MAX_VARIABLE_MODS - PeptideModifications.MIN_MAX_VARIABLE_MODS + 1).ToList();
        _maxVariableMods.SelectedItem = modifications.MaxVariableMods;
        _maxNeutralLosses.ItemsSource = Enumerable.Range(PeptideModifications.MIN_MAX_NEUTRAL_LOSSES,
            PeptideModifications.MAX_MAX_NEUTRAL_LOSSES - PeptideModifications.MIN_MAX_NEUTRAL_LOSSES + 1).ToList();
        _maxNeutralLosses.SelectedItem = modifications.MaxNeutralLosses;

        _labelType.ItemsSource = _typedHeavyMods.Select(typedMods => typedMods.LabelType.Name).ToList();
        _labelTypeIndex = 0;
        _labelType.SelectedIndex = 0;
        LoadModList(_heavyMods, Settings.Default.HeavyModList, _typedHeavyMods[0].Modifications);

        var standardTypes = new List<string> { IsotopeLabelType.NONE_NAME, IsotopeLabelType.LIGHT_NAME };
        standardTypes.AddRange(_typedHeavyMods.Select(typedMods => typedMods.LabelType.Name));
        _standardType.ItemsSource = standardTypes;
        _standardType.SelectedItem = _standardTypeLoaded;
    }

    /// <summary>
    /// Shows the names of the modifications of a list of the settings and of <paramref name="chosen"/>,
    /// with the chosen ones checked.
    /// </summary>
    private static void LoadModList(CheckedListBox listBox, IEnumerable<StaticMod> settingsList, IEnumerable<StaticMod> chosen)
    {
        var chosenNames = chosen.Select(mod => mod.Name).ToList();
        listBox.SetItems(settingsList.Select(mod => mod.Name).Union(chosenNames).ToList(),
            new HashSet<string>(chosenNames), listBox.SelectedText);
    }

    /// <summary>
    /// The checked modifications of a list: each as the list of the settings has it, or else as
    /// <paramref name="current"/> has it.
    /// </summary>
    private static StaticMod[] ChosenMods(CheckedListBox listBox, SettingsList<StaticMod> settingsList, IEnumerable<StaticMod> current)
    {
        var currentMods = current.ToList();
        var chosen = new List<StaticMod>();
        foreach (var name in listBox.CheckedTexts)
        {
            if (settingsList.TryGetValue(name, out var mod))
            {
                chosen.Add(mod);
                continue;
            }
            var modCurrent = currentMods.FirstOrDefault(m => Equals(m.Name, name));
            if (modCurrent != null)
                chosen.Add(modCurrent);
        }
        return chosen.ToArray();
    }

    /// <summary>The checked isotope modifications become those of the label type that was showing.</summary>
    private void StoreHeavyMods()
    {
        var typedMods = _typedHeavyMods[_labelTypeIndex];
        var chosen = ChosenMods(_heavyMods, Settings.Default.HeavyModList, typedMods.Modifications);
        if (!chosen.SequenceEqual(typedMods.Modifications))
            _typedHeavyMods[_labelTypeIndex] = new TypedModifications(typedMods.LabelType, chosen);
    }

    private void LabelTypeChanged()
    {
        if (_loading || _labelType.SelectedIndex < 0 || _labelType.SelectedIndex == _labelTypeIndex)
            return;
        StoreHeavyMods();
        _labelTypeIndex = _labelType.SelectedIndex;
        LoadModList(_heavyMods, Settings.Default.HeavyModList, _typedHeavyMods[_labelTypeIndex].Modifications);
    }

    private Control CreateModificationsTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        var editStaticMods = new Button { Name = "btnEditStaticMods", Content = "Edit List...", HorizontalAlignment = HorizontalAlignment.Left };
        editStaticMods.Click += (_, _) => EditModList(false);
        var editHeavyMods = new Button { Name = "btnEditHeavyMods", Content = "Edit List...", HorizontalAlignment = HorizontalAlignment.Left };
        editHeavyMods.Click += (_, _) => EditModList(true);

        panel.Children.Add(new TextBlock { Text = "Structural modifications:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_staticMods);
        panel.Children.Add(editStaticMods);
        AddField(panel, "Max variable mods:", _maxVariableMods);
        AddField(panel, "Max losses:", _maxNeutralLosses);
        AddField(panel, "Isotope label type:", _labelType);
        panel.Children.Add(new TextBlock { Text = "Isotope modifications:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_heavyMods);
        panel.Children.Add(editHeavyMods);
        AddField(panel, "Internal standard type:", _standardType);
        return panel;
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) });
        control.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(control);
    }

    /// <summary>
    /// Edits the structural or the isotope modifications of the settings in an
    /// <see cref="EditListDlg{TList,TItem}"/>, as SettingsListBoxDriver.EditList, keeping checked the
    /// modifications still in the list.
    /// </summary>
    private void EditModList(bool heavy)
    {
        SettingsList<StaticMod> list = heavy ? Settings.Default.HeavyModList : Settings.Default.StaticModList;
        var dlg = new EditListDlg<SettingsListBase<StaticMod>, StaticMod>(list)
        {
            ItemEditor = (owner, mod, existing) => new EditStaticModDlg(mod, existing, heavy).ShowDialog<StaticMod?>(owner),
            CopyItemFunc = list.CopyItem,
        };
        dlg.ShowDialog<IReadOnlyList<StaticMod>?>(this).ContinueWith(task =>
        {
            var listNew = task.Result;
            if (listNew == null)
                return;
            var listChanged = list.ChangeItemsWith(items =>
            {
                items.Clear();
                items.AddRange(listNew);
            });
            var listBox = heavy ? _heavyMods : _staticMods;
            var chosenNames = listBox.CheckedTexts.Where(name => listNew.Any(mod => Equals(mod.Name, name))).ToList();
            if (heavy)
                Settings.Default.HeavyModList = (HeavyModList)listChanged;
            else
                Settings.Default.StaticModList = (StaticModList)listChanged;
            listBox.SetItems(listNew.Select(mod => mod.Name).ToList(), new HashSet<string>(chosenNames), listBox.SelectedText);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As PeptideSettingsUI.ValidateNewSettings for the Modifications tab: the modifications as chosen.
    /// </summary>
    public PeptideModifications GetModifications()
    {
        var current = _peptideSettings.Modifications;
        StoreHeavyMods();
        var staticMods = ChosenMods(_staticMods, Settings.Default.StaticModList, current.StaticModifications);
        int maxVariableMods = _maxVariableMods.SelectedItem as int? ?? current.MaxVariableMods;
        int maxNeutralLosses = _maxNeutralLosses.SelectedItem as int? ?? current.MaxNeutralLosses;

        // The internal standard types stay as the document has them, of which there may be several,
        // unless another type is chosen.
        IList<IsotopeLabelType> standardTypes = current.InternalStandardTypes;
        var standardTypeName = _standardType.SelectedItem as string ?? _standardTypeLoaded;
        if (!Equals(standardTypeName, _standardTypeLoaded))
        {
            if (Equals(standardTypeName, IsotopeLabelType.NONE_NAME))
                standardTypes = new IsotopeLabelType[0];
            else if (Equals(standardTypeName, IsotopeLabelType.LIGHT_NAME))
                standardTypes = new[] { IsotopeLabelType.light };
            else
                standardTypes = new[] { _typedHeavyMods.First(typedMods => Equals(typedMods.LabelType.Name, standardTypeName)).LabelType };
        }

        var modifications = new PeptideModifications(staticMods, maxVariableMods, maxNeutralLosses,
            _typedHeavyMods, standardTypes);
        // Should not be possible to change explicit modifications in the background,
        // so this should be safe.  CONSIDER: Document structure because of a library load?
        modifications = modifications.DeclareExplicitMods(_document, Settings.Default.StaticModList, Settings.Default.HeavyModList);
        return Equals(modifications, current) ? current : modifications;
    }

    private Control CreateQuantificationTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        void AddField(string label, Control control, string? unit = null)
        {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) });
            if (unit == null)
            {
                control.HorizontalAlignment = HorizontalAlignment.Left;
                panel.Children.Add(control);
                return;
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            row.Children.Add(control);
            row.Children.Add(new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(row);
        }
        AddField("Regression fit:", _regressionFit);
        AddField("Normalization method:", _normalizationMethod);
        panel.Children.Add(_simpleRatios);
        AddField("Regression weighting:", _regressionWeighting);
        AddField("MS level", _msLevel);
        AddField("Units", _units);

        var figuresOfMerit = new StackPanel { Spacing = 3, Margin = new Thickness(8, 0, 0, 0) };
        panel.Children.Add(new TextBlock { Text = "Figures of merit", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        var merit = panel;
        panel = figuresOfMerit;
        AddField("Calculate LOD by:", _lodMethod);
        AddField("Max LOQ CV:", _maxLoqCv, "%");
        AddField("Max LOQ bias:", _maxLoqBias, "%");
        panel = merit;
        panel.Children.Add(figuresOfMerit);
        AddField("Qualitative ion ratio threshold:", _ionRatioThreshold, "%");
        return panel;
    }

    /// <summary>
    /// As PeptideSettingsUI.UpdateComboNormalizationMethod: the methods the document can use, and the one
    /// it uses, by their names, as "Ratio to Global Standards".
    /// </summary>
    private List<NormalizationMethod> NormalizationMethods(NormalizationMethod? current)
    {
        var methods = NormalizationMethod.ListNormalizationMethods(_document).Distinct().ToList();
        current ??= NormalizationMethod.NONE;
        if (!methods.Contains(current))
            methods.Add(current);
        return methods;
    }

    public NormalizationMethod QuantNormalizationMethod
    {
        get => _normalizationMethod.SelectedItem as NormalizationMethod ?? NormalizationMethod.NONE;
        set => _normalizationMethod.SelectedItem = value;
    }

    public RegressionFit? QuantRegressionFit => _regressionFit.SelectedItem as RegressionFit;

    /// <summary>
    /// As comboRegressionFit_SelectedIndexChanged: the LOD choices follow the fit, and choosing Bilinear
    /// chooses the LOD calculation and max LOQ CV it is meant to be used with.
    /// </summary>
    private void RegressionFitChanged()
    {
        if (_loading)
            return;
        UpdateLodOptions(_lodMethod.SelectedItem as LodCalculation);
        if (Equals(_regressionFit.SelectedItem, RegressionFit.BILINEAR) && !Equals(_quantification.RegressionFit, RegressionFit.BILINEAR))
        {
            if (LodCalculation.NONE.Equals(_lodMethod.SelectedItem))
                _lodMethod.SelectedItem = LodCalculation.TURNING_POINT_STDERR;
            if (string.IsNullOrWhiteSpace(_maxLoqCv.Text))
                _maxLoqCv.Text = 20.ToString(CultureInfo.CurrentCulture);
        }
    }

    private void UpdateLodOptions(LodCalculation? current)
    {
        var options = LodCalculation.ForRegressionFit(_regressionFit.SelectedItem as RegressionFit).ToList();
        _lodMethod.ItemsSource = options;
        _lodMethod.SelectedItem = current != null && options.Contains(current) ? current : LodCalculation.NONE;
    }

    /// <summary>
    /// As PeptideSettingsUI.ValidateNewSettings for the Quantification tab: the settings as chosen, or null
    /// after saying what is wrong.
    /// </summary>
    public QuantificationSettings? GetQuantificationSettings()
    {
        var quantification = QuantificationSettings.DEFAULT
            .ChangeNormalizationMethod(QuantNormalizationMethod)
            .ChangeRegressionWeighting(_regressionWeighting.SelectedItem as RegressionWeighting)
            .ChangeRegressionFit(_regressionFit.SelectedItem as RegressionFit)
            .ChangeMsLevel(QUANT_MS_LEVELS[Math.Max(0, _msLevel.SelectedIndex)])
            .ChangeUnits(_units.Text)
            .ChangeLodCalculation(_lodMethod.SelectedItem as LodCalculation);
        if (Equals(quantification.LodCalculation, LodCalculation.TURNING_POINT) &&
            !Equals(quantification.RegressionFit, RegressionFit.BILINEAR))
        {
            ShowError("In order to use the \"Bilinear turning point\" method of LOD calculation, \"Regression fit\" must be set to \"Bilinear\".", _lodMethod);
            return null;
        }
        if (!TryGetValue(_maxLoqBias, "Max LOQ bias", out var maxLoqBias))
            return null;
        if (maxLoqBias.HasValue)
            quantification = quantification.ChangeMaxLoqBias(maxLoqBias);
        if (!TryGetValue(_maxLoqCv, "Max LOQ CV", out var maxLoqCv))
            return null;
        if (maxLoqCv.HasValue)
            quantification = quantification.ChangeMaxLoqCv(maxLoqCv);
        if (!TryGetValue(_ionRatioThreshold, "Qualitative ion ratio threshold", out var ionRatioThreshold))
            return null;
        if (ionRatioThreshold.HasValue)
            quantification = quantification.ChangeQualitativeIonRatioThreshold(ionRatioThreshold);
        return quantification.ChangeSimpleRatios(_simpleRatios.IsChecked == true);
    }

    /// <summary>As MessageBoxHelper.ValidateDecimalTextBox with a minimum of 0, for a box that may be left empty.</summary>
    private bool TryGetValue(TextBox textBox, string name, out double? value)
    {
        value = null;
        var text = textBox.Text?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return true;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var number))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name), textBox);
            return false;
        }
        if (number < 0)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, 0), textBox);
            return false;
        }
        value = number;
        return true;
    }

    /// <summary>
    /// As PeptideSettingsUI.ValidateNewSettings: the peptide settings of the document with the
    /// modifications and the quantification settings as chosen, or null after saying what is wrong.
    /// </summary>
    public PeptideSettings? GetPeptideSettings()
    {
        var quantification = GetQuantificationSettings();
        if (quantification == null)
            return null;
        var peptideSettings = _peptideSettings;
        var modifications = GetModifications();
        if (!ReferenceEquals(modifications, peptideSettings.Modifications))
            peptideSettings = peptideSettings.ChangeModifications(modifications);
        if (!Equals(quantification, peptideSettings.Quantification))
            peptideSettings = peptideSettings.ChangeAbsoluteQuantification(quantification);
        return peptideSettings;
    }

    /// <summary>The document with the peptide settings as chosen, as PeptideSettingsUI.OkDialog changes it.</summary>
    public static SrmDocument ChangeDocument(SrmDocument document, PeptideSettings peptideSettings)
    {
        if (Equals(document.Settings.PeptideSettings, peptideSettings))
            return document;
        return document.ChangeSettings(document.Settings.ChangePeptideSettings(peptideSettings));
    }

    private void OkDialog()
    {
        var peptideSettings = GetPeptideSettings();
        if (peptideSettings != null)
            Close(peptideSettings);
    }

    private void ShowError(string message, Control control)
    {
        SelectedTab = TABS.Quantification;
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}

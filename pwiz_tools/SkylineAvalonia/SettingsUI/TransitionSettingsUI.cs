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
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// The transition settings, as Skyline's TransitionSettingsUI (Transition Settings). Its Prediction and Filter
/// tabs are here; the Filter tab has the peptide fields only. The library, instrument, full-scan, ion mobility
/// and integration settings, and the molecule adducts and ion types of the filter, stay as the document has
/// them. Closing with OK gives the transition settings as chosen, which <see cref="ChangeDocument"/> puts into
/// a document; Cancel gives null.
/// </summary>
internal sealed class TransitionSettingsUI : Window
{
    /// <summary>The tabs this dialog has, of Skyline's.</summary>
    public enum TABS { Prediction, Filter }

    private readonly TransitionSettings _transitionSettings;
    private readonly TabControl _tabs = new();

    // Prediction
    private readonly ComboBox _precursorMass = new() { MinWidth = 160 };
    private readonly ComboBox _productMass = new() { MinWidth = 160 };
    private readonly ComboBox _collisionEnergy = new() { MinWidth = 220 };
    private readonly ComboBox _declusteringPotential = new() { MinWidth = 220 };
    private readonly ComboBox _optimizationLibrary = new() { MinWidth = 220 };
    private readonly ComboBox _compensationVoltage = new() { MinWidth = 220 };
    private readonly CheckBox _useOptimized = new() { Content = "Use optimization values when present" };
    private readonly TextBlock _optimizeTypeLabel = new() { Text = "Optimize by:", Margin = new Thickness(0, 6, 0, 0) };
    private readonly ComboBox _optimizeType = new() { MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left };

    // Filter
    private readonly TextBox _precursorCharges = new() { Width = 160 };
    private readonly TextBox _ionCharges = new() { Width = 160 };
    private readonly TextBox _ionTypes = new() { Width = 160 };
    private readonly ComboBox _rangeFrom = new() { MinWidth = 220 };
    private readonly ComboBox _rangeTo = new() { MinWidth = 220 };
    private readonly CheckedListBox _specialIons = new() { Height = 110 };
    private readonly TextBox _exclusionWindow = new() { Width = 70 };
    private readonly CheckBox _exclusionUseDiaWindow = new() { Content = "Use DIA precursor window for exclusion" };
    private readonly CheckBox _autoSelect = new() { Content = "Auto-select all matching transitions" };

    public TransitionSettingsUI(SrmDocument document, TABS? tab = null)
    {
        _transitionSettings = document.Settings.TransitionSettings;
        Title = "Transition Settings";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        LoadPrediction(_transitionSettings.Prediction);
        LoadFilter(_transitionSettings.Filter);
        _useOptimized.IsCheckedChanged += (_, _) => UpdateOptimizeType();

        _tabs.ItemsSource = new[]
        {
            new TabItem { Header = "Prediction", Content = CreatePredictionTab() },
            new TabItem { Header = "Filter", Content = CreateFilterTab() },
        };
        if (tab.HasValue)
            _tabs.SelectedIndex = (int)tab.Value;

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

    /// <summary>The tab that is showing.</summary>
    public TABS SelectedTab
    {
        get => (TABS)Math.Max(0, _tabs.SelectedIndex);
        set => _tabs.SelectedIndex = (int)value;
    }

    /// <summary>
    /// As TransitionSettingsUI.OkDialog for the Prediction and Filter tabs: the settings as chosen, or null
    /// after saying what is wrong.
    /// </summary>
    public TransitionSettings? GetTransitionSettings()
    {
        var prediction = GetPrediction();
        var filter = GetFilter();
        if (filter == null)
            return null;
        if (Equals(prediction, _transitionSettings.Prediction))
            prediction = _transitionSettings.Prediction;
        if (Equals(filter, _transitionSettings.Filter))
            filter = _transitionSettings.Filter;
        return new TransitionSettings(prediction, filter, _transitionSettings.Libraries,
            _transitionSettings.Integration, _transitionSettings.Instrument, _transitionSettings.FullScan,
            _transitionSettings.IonMobilityFiltering);
    }

    /// <summary>The document with the transition settings as chosen, as TransitionSettingsUI.OkDialog changes it.</summary>
    public static SrmDocument ChangeDocument(SrmDocument document, TransitionSettings transitionSettings)
    {
        if (Equals(document.Settings.TransitionSettings, transitionSettings))
            return document;
        return document.ChangeSettings(document.Settings.ChangeTransitionSettings(transitionSettings));
    }

    private void LoadPrediction(TransitionPrediction prediction)
    {
        var massTypes = new[] { MassType.Monoisotopic.GetLocalizedString(), MassType.Average.GetLocalizedString() };
        _precursorMass.ItemsSource = massTypes;
        _precursorMass.SelectedItem = prediction.PrecursorMassType.GetLocalizedString();
        _productMass.ItemsSource = massTypes;
        _productMass.SelectedItem = prediction.FragmentMassType.GetLocalizedString();

        SetNames(_collisionEnergy, Settings.Default.CollisionEnergyList.Select(item => item.GetKey()),
            prediction.CollisionEnergy?.GetKey());
        SetNames(_declusteringPotential, Settings.Default.DeclusterPotentialList.Select(item => item.GetKey()),
            prediction.DeclusteringPotential?.GetKey());
        SetNames(_optimizationLibrary, Settings.Default.OptimizationLibraryList.Select(item => item.GetKey()),
            prediction.OptimizedLibrary?.GetKey());
        SetNames(_compensationVoltage, Settings.Default.CompensationVoltageList.Select(item => item.GetKey()),
            prediction.CompensationVoltage?.GetKey());

        _optimizeType.ItemsSource = new[]
        {
            OptimizedMethodType.Precursor.GetLocalizedString(),
            OptimizedMethodType.Transition.GetLocalizedString(),
        };
        if (prediction.OptimizedMethodType == OptimizedMethodType.None)
        {
            _optimizeType.SelectedIndex = 0;
        }
        else
        {
            _useOptimized.IsChecked = true;
            _optimizeType.SelectedItem = prediction.OptimizedMethodType.GetLocalizedString();
        }
        UpdateOptimizeType();
    }

    /// <summary>
    /// Gives a list its names, with None chosen when <paramref name="selected"/> is null. A name the
    /// document uses which the list lacks is added.
    /// </summary>
    private static void SetNames(ComboBox comboBox, IEnumerable<string> names, string? selected)
    {
        var list = names.ToList();
        selected ??= CollisionEnergyList.ELEMENT_NONE;
        if (!list.Contains(selected))
            list.Add(selected);
        comboBox.ItemsSource = list;
        comboBox.SelectedItem = selected;
    }

    private void UpdateOptimizeType()
    {
        _optimizeTypeLabel.IsVisible = _optimizeType.IsVisible = _useOptimized.IsChecked == true;
    }

    private void LoadFilter(TransitionFilter filter)
    {
        _precursorCharges.Text = filter.PeptidePrecursorChargesString;
        _ionCharges.Text = filter.PeptideProductChargesString;
        _ionTypes.Text = filter.PeptideIonTypesString;
        _rangeFrom.ItemsSource = TransitionFilter.GetStartFragmentFinderLabels().ToList();
        _rangeFrom.SelectedItem = filter.FragmentRangeFirst.Label;
        _rangeTo.ItemsSource = TransitionFilter.GetEndFragmentFinderLabels().ToList();
        _rangeTo.SelectedItem = filter.FragmentRangeLast.Label;
        var chosenIons = filter.MeasuredIons.Select(ion => ion.GetKey()).ToList();
        _specialIons.SetItems(Settings.Default.MeasuredIonList.Select(ion => ion.GetKey()).Union(chosenIons), chosenIons);
        if (filter.PrecursorMzWindow != 0)
            _exclusionWindow.Text = filter.PrecursorMzWindow.ToString(CultureInfo.CurrentCulture);
        _exclusionUseDiaWindow.IsChecked = filter.ExclusionUseDIAWindow;
        _autoSelect.IsChecked = filter.AutoSelect;
    }

    private Control CreatePredictionTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        AddField(panel, "Precursor mass:", _precursorMass);
        AddField(panel, "Product ion mass:", _productMass);
        AddField(panel, "Collision energy:", _collisionEnergy);
        AddField(panel, "Declustering potential:", _declusteringPotential);
        AddField(panel, "Optimization library:", _optimizationLibrary);
        AddField(panel, "Compensation voltage:", _compensationVoltage);
        _useOptimized.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(_useOptimized);
        panel.Children.Add(_optimizeTypeLabel);
        panel.Children.Add(_optimizeType);
        return panel;
    }

    private Control CreateFilterTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        AddField(panel, "Precursor charges:", _precursorCharges);
        AddField(panel, "Ion charges:", _ionCharges);
        AddField(panel, "Ion types:", _ionTypes);
        panel.Children.Add(new TextBlock { Text = "Product ion selection", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        var selection = new StackPanel { Spacing = 3, Margin = new Thickness(8, 0, 0, 0) };
        AddField(selection, "From:", _rangeFrom);
        AddField(selection, "To:", _rangeTo);
        selection.Children.Add(new TextBlock { Text = "Special ions:", Margin = new Thickness(0, 6, 0, 0) });
        selection.Children.Add(_specialIons);
        panel.Children.Add(selection);
        var exclusion = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        exclusion.Children.Add(_exclusionWindow);
        exclusion.Children.Add(new TextBlock { Text = "m/z", VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = "Precursor m/z exclusion window:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(exclusion);
        panel.Children.Add(_exclusionUseDiaWindow);
        _autoSelect.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(_autoSelect);
        return panel;
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) });
        control.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(control);
    }

    private TransitionPrediction GetPrediction()
    {
        var current = _transitionSettings.Prediction;
        var precursorMassType = MassTypeLocalizationExtension.GetEnum(SelectedName(_precursorMass));
        var fragmentMassType = MassTypeLocalizationExtension.GetEnum(SelectedName(_productMass));

        // A choice left as the document has it keeps the document's own object, which the lists of
        // the settings may lack.
        var collisionEnergyName = SelectedName(_collisionEnergy);
        var collisionEnergy = Equals(collisionEnergyName, current.CollisionEnergy?.GetKey())
            ? current.CollisionEnergy
            : Settings.Default.GetCollisionEnergyByName(collisionEnergyName);
        var declusteringPotentialName = SelectedName(_declusteringPotential);
        var declusteringPotential = Equals(declusteringPotentialName, current.DeclusteringPotential?.GetKey())
            ? current.DeclusteringPotential
            : Settings.Default.GetDeclusterPotentialByName(declusteringPotentialName);
        var optimizationLibraryName = SelectedName(_optimizationLibrary);
        var optimizationLibrary = Equals(optimizationLibraryName, current.OptimizedLibrary?.GetKey())
            ? current.OptimizedLibrary
            : Settings.Default.GetOptimizationLibraryByName(optimizationLibraryName);
        var compensationVoltageName = SelectedName(_compensationVoltage);
        var compensationVoltage = Equals(compensationVoltageName, current.CompensationVoltage?.GetKey())
            ? current.CompensationVoltage
            : Settings.Default.GetCompensationVoltageByName(compensationVoltageName);

        var optimizedMethodType = OptimizedMethodType.None;
        if (_useOptimized.IsChecked == true)
            optimizedMethodType = OptimizedMethodTypeExtension.GetEnum(SelectedName(_optimizeType));
        return new TransitionPrediction(precursorMassType, fragmentMassType, collisionEnergy,
            declusteringPotential, compensationVoltage, optimizationLibrary, optimizedMethodType);
    }

    private static string SelectedName(ComboBox comboBox) => comboBox.SelectedItem as string ?? string.Empty;

    private TransitionFilter? GetFilter()
    {
        var current = _transitionSettings.Filter;
        if (!TryGetCharges(_precursorCharges, "Precursor charges", TransitionGroup.MIN_PRECURSOR_CHARGE,
                TransitionGroup.MAX_PRECURSOR_CHARGE, out var precursorCharges))
        {
            return null;
        }
        if (!TryGetCharges(_ionCharges, "Ion charges", Transition.MIN_PRODUCT_CHARGE,
                Transition.MAX_PRODUCT_CHARGE, out var productCharges))
        {
            return null;
        }
        var ionTypes = TransitionFilter.ParseTypes(_ionTypes.Text ?? string.Empty, new IonType[0]);
        if (ionTypes.Length == 0)
        {
            ShowError(TABS.Filter, "Ion types must contain a comma separated list of ion types a, b, c, x, y, z and p (for precursor).", _ionTypes);
            return null;
        }
        ionTypes = ionTypes.Distinct().ToArray();

        double exclusionWindow = 0;
        var exclusionText = _exclusionWindow.Text?.Trim() ?? string.Empty;
        if (exclusionText.Length > 0 && !Equals(exclusionText, 0.ToString(CultureInfo.CurrentCulture)))
        {
            if (!TryGetDecimal(_exclusionWindow, "Precursor m/z exclusion window", TransitionFilter.MIN_EXCLUSION_WINDOW,
                    TransitionFilter.MAX_EXCLUSION_WINDOW, out exclusionWindow))
            {
                return null;
            }
        }

        var fragmentRangeFirst = TransitionFilter.GetStartFragmentNameFromLabel(SelectedName(_rangeFrom));
        var fragmentRangeLast = TransitionFilter.GetEndFragmentNameFromLabel(SelectedName(_rangeTo));
        var chosenIons = _specialIons.CheckedTexts.ToHashSet();
        var measuredIons = Settings.Default.MeasuredIonList.Where(ion => chosenIons.Contains(ion.GetKey()))
            .Concat(current.MeasuredIons.Where(ion => chosenIons.Contains(ion.GetKey()) &&
                                                      !Settings.Default.MeasuredIonList.ContainsKey(ion.GetKey())))
            .ToArray();
        return new TransitionFilter(precursorCharges, productCharges, ionTypes,
            current.SmallMoleculePrecursorAdducts, current.SmallMoleculeFragmentAdducts, current.SmallMoleculeIonTypes,
            fragmentRangeFirst, fragmentRangeLast, measuredIons, exclusionWindow,
            _exclusionUseDiaWindow.IsChecked == true, _autoSelect.IsChecked == true);
    }

    /// <summary>
    /// As TransitionSettingsControl.ValidateAdductListTextBox for peptides: a comma separated list of the
    /// charges from <paramref name="min"/> to <paramref name="max"/>, without repeats.
    /// </summary>
    private bool TryGetCharges(TextBox textBox, string name, int min, int max, out Adduct[] charges)
    {
        charges = ArrayUtil.Parse(textBox.Text ?? string.Empty, Adduct.FromStringAssumeProtonated,
            TextUtil.SEPARATOR_CSV, new Adduct[0]);
        if (charges.Length > 0 && charges.All(adduct => TransitionFilter.IsChargeInRange(adduct, min, max, true)))
        {
            charges = charges.Distinct().ToArray();
            return true;
        }
        ShowError(TABS.Filter, string.Format(CultureInfo.CurrentCulture,
            "{0} must contain a comma separated list of integers describing charge states between {1} and {2}.",
            name, min, max), textBox);
        return false;
    }

    /// <summary>As MessageBoxHelper.ValidateDecimalTextBox with a minimum and a maximum.</summary>
    private bool TryGetDecimal(TextBox textBox, string name, double min, double max, out double value)
    {
        if (!double.TryParse(textBox.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value))
        {
            ShowError(TABS.Filter, string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name), textBox);
            return false;
        }
        if (value < min)
        {
            ShowError(TABS.Filter, string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, min), textBox);
            return false;
        }
        if (value > max)
        {
            ShowError(TABS.Filter, string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max), textBox);
            return false;
        }
        return true;
    }

    private void OkDialog()
    {
        var transitionSettings = GetTransitionSettings();
        if (transitionSettings != null)
            Close(transitionSettings);
    }

    private void ShowError(TABS tab, string message, Control control)
    {
        SelectedTab = tab;
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}

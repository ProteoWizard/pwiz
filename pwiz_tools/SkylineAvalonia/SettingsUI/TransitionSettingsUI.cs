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
using Avalonia.LogicalTree;
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Common.Chemistry;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// The transition settings, as Skyline's TransitionSettingsUI (Transition Settings). Its Prediction, Filter,
/// Instrument and Full-Scan tabs are here. The Filter tab has the fields for peptides in the proteomics
/// interface, the fields for molecules in the molecule interface, and a page of each in the mixed interface;
/// the fields the interface leaves out stay as the document has them. The Full-Scan tab chooses isotope
/// enrichments from the saved list without editing it, and isolation schemes from the saved list, which its
/// "<Add...>", "<Edit current...>" and "<Edit list...>" items edit with an <see cref="EditIsolationSchemeDlg"/>
/// and an <see cref="EditListDlg{TList,TItem}"/>. The library, ion mobility and
/// integration settings and the spectrum filter stay as the document has them. Closing with OK gives the
/// transition settings as chosen, which <see cref="ChangeDocument"/> puts into a document; Cancel gives null.
/// </summary>
internal sealed class TransitionSettingsUI : Window
{
    /// <summary>The tabs this dialog has, of Skyline's.</summary>
    public enum TABS { Prediction, Filter, Library, Instrument, FullScan }

    private const double SURE_QUANT_MZ_MATCH_TOLERANCE = 0.007;

    // The items after a list's settings in its drop-down, as SettingsListComboDriver adds them
    private const string ADD_ITEM = "<Add...>";
    private const string EDIT_CURRENT = "<Edit current...>";
    private const string EDIT_LIST = "<Edit list...>";

    private readonly SrmDocument _document;
    private readonly TransitionSettings _transitionSettings;
    private readonly TabControl _tabs = new();
    // The collision energy chosen before one of the editing items, which choosing it goes back to
    private string? _collisionEnergyLast;
    // True once the user has edited the collision energy regressions, after which a name means the list's regression
    private bool _collisionEnergyEdited;
    // The isolation scheme chosen before one of the editing items, which choosing it goes back to
    private string? _isolationSchemeLast;
    // True once the user has edited the isolation schemes, after which a name means the list's scheme
    private bool _isolationSchemeEdited;
    // True while choosing an editing item goes back to the scheme chosen before it, which is no change
    private bool _isolationSchemeReverting;
    private readonly IList<IonType> _initialIonTypes;
    // While the document's settings load, the changes they make are not the user's
    private bool _loading = true;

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
    private readonly TextBox _moleculePrecursorAdducts = new() { Width = 280 };
    private readonly TextBox _moleculeFragmentAdducts = new() { Width = 280 };
    private readonly TextBox _moleculeIonTypes = new() { Width = 70 };
    private readonly TextBox _exclusionWindow = new() { Width = 70 };
    private readonly CheckBox _exclusionUseDiaWindow = new() { Content = "Use DIA precursor window for exclusion" };
    private readonly CheckBox _autoSelect = new() { Content = "Auto-select all matching transitions" };
    private readonly TextBlock _exclusionWindowLabel = new() { Text = "Precursor m/z exclusion window:", Margin = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel _exclusionWindowRow = new() { Orientation = Orientation.Horizontal, Spacing = 4 };

    // Library
    private readonly TextBox _ionMatchTolerance = new() { Width = 70 };
    private readonly ComboBox _toleranceUnits = new() { Width = 90 };
    private readonly CheckBox _libraryPick = new() { Content = "If a library spectrum is available, pick its most intense ions" };
    private readonly StackPanel _pickPanel = new() { Spacing = 3, Margin = new Thickness(16, 0, 0, 0) };
    private readonly TextBox _ionCount = new() { Width = 70 };
    private readonly TextBox _minIonCount = new() { Width = 70 };
    private readonly RadioButton _pickAll = new() { Content = "From filtered ion charges and types", GroupName = "LibraryPick" };
    private readonly RadioButton _pickAllPlus = new() { Content = "From filtered ion charges and types plus filtered product ions", GroupName = "LibraryPick" };
    private readonly RadioButton _pickFiltered = new() { Content = "From filtered product ions", GroupName = "LibraryPick" };

    // Instrument
    private readonly TextBox _minMz = new() { Width = 70 };
    private readonly TextBox _maxMz = new() { Width = 70 };
    private readonly CheckBox _dynamicMin = new() { Content = "Dynamic min product m/z" };
    private readonly TextBox _mzMatchTolerance = new() { Width = 70 };
    private readonly TextBox _maxTransitions = new() { Width = 70 };
    private readonly TextBox _maxInclusions = new() { Width = 70 };
    private readonly TextBox _minTime = new() { Width = 70 };
    private readonly TextBox _maxTime = new() { Width = 70 };
    private readonly CheckBox _triggeredAcquisition = new() { Content = "Triggered chromatogram acquisition" };

    // Full-Scan: MS1 filtering
    private readonly ComboBox _precursorIsotopes = new() { MinWidth = 120 };
    private readonly TextBlock _precursorIsotopeFilterLabel = new() { Text = "Peaks:" };
    private readonly TextBox _precursorIsotopeFilter = new() { Width = 60 };
    private readonly TextBlock _precursorIsotopeFilterPercent = new() { Text = "%", VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _includeMinusOnePrecursor = new() { Content = "and M-1" };
    private readonly ComboBox _precursorAnalyzer = new() { MinWidth = 120, IsEnabled = false };
    private readonly TextBlock _precursorResLabel = new() { Text = "Resolving power:" };
    private readonly TextBox _precursorRes = new() { Width = 90 };
    private readonly TextBlock _precursorAtLabel = new() { Text = "At:", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _precursorAt = new() { Width = 60 };
    private readonly TextBlock _precursorUnits = new() { Text = "m/z", VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _enrichments = new() { MinWidth = 220, IsEnabled = false };

    // Full-Scan: MS/MS filtering
    private readonly List<FullScanAcquisitionMethod> _acquisitionMethods = new();
    private readonly ComboBox _acquisitionMethod = new() { MinWidth = 120 };
    private readonly ComboBox _productAnalyzer = new() { MinWidth = 120, IsEnabled = false };
    private readonly ComboBox _isolationScheme = new() { MinWidth = 220 };
    private readonly TextBlock _productResLabel = new() { Text = "Resolving power:" };
    private readonly TextBox _productRes = new() { Width = 90 };
    private readonly TextBlock _productAtLabel = new() { Text = "At:", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _productAt = new() { Width = 60 };
    private readonly TextBlock _productUnits = new() { Text = "m/z", VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _highSelectivity = new() { Content = "Use high-selectivity extraction" };

    // Full-Scan: retention time filtering
    private readonly StackPanel _retentionTimeGroup = new() { Spacing = 3, Margin = new Thickness(8, 0, 0, 0) };
    private readonly RadioButton _keepAllTime = new() { Content = "Include all matching scans", GroupName = "RetentionTime" };
    // Skyline's two radio buttons read the same, "Use only scans within", with the minutes after; here each
    // names what the minutes are around, so that the two can be told apart by what they say.
    private readonly RadioButton _useSchedulingWindow = new() { Content = "Use only scans near predicted RT, within", GroupName = "RetentionTime" };
    private readonly TextBox _timeAroundPrediction = new() { Width = 50 };
    private readonly RadioButton _timeAroundMs2Ids = new() { Content = "Use only scans near MS/MS IDs, within", GroupName = "RetentionTime" };
    private readonly TextBox _timeAroundMs2IdsText = new() { Width = 50 };

    public TransitionSettingsUI(SrmDocument document,
        SrmDocument.DOCUMENT_TYPE modeUI = SrmDocument.DOCUMENT_TYPE.proteomic, TABS? tab = null)
    {
        _transitionSettings = document.Settings.TransitionSettings;
        Title = "Transition Settings";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _document = document;
        _initialIonTypes = _transitionSettings.Filter.PeptideIonTypes;
        LoadPrediction(_transitionSettings.Prediction);
        _collisionEnergy.SelectionChanged += (_, _) => CollisionEnergyChosen();
        LoadFilter(_transitionSettings.Filter);
        // As Skyline's, the range the filter ends with decides first which ions can be picked from a library
        UpdateLibraryPickForRange();
        LoadLibraries(_transitionSettings.Libraries);
        _rangeTo.SelectionChanged += (_, _) => UpdateLibraryPickForRange();
        _useOptimized.IsCheckedChanged += (_, _) => UpdateOptimizeType();
        LoadInstrument(_transitionSettings.Instrument);
        LoadFullScan();
        _loading = false;

        _tabs.ItemsSource = new[]
        {
            new TabItem { Header = "Prediction", Content = CreatePredictionTab() },
            new TabItem { Header = "Filter", Content = CreateFilterTab(modeUI) },
            new TabItem { Header = "Library", Content = CreateLibraryTab() },
            new TabItem { Header = "Instrument", Content = CreateInstrumentTab() },
            new TabItem { Header = "Full-Scan", Content = CreateFullScanTab() },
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
    /// As TransitionSettingsUI.OkDialog for the tabs this dialog has: the settings as chosen, or null
    /// after saying what is wrong.
    /// </summary>
    public TransitionSettings? GetTransitionSettings()
    {
        var prediction = GetPrediction();
        var filter = GetFilter();
        if (filter == null)
            return null;
        var libraries = GetLibraries();
        if (libraries == null)
            return null;
        var instrument = GetInstrument();
        if (instrument == null)
            return null;
        var fullScan = GetFullScan(prediction, instrument);
        if (fullScan == null)
            return null;
        if (Equals(prediction, _transitionSettings.Prediction))
            prediction = _transitionSettings.Prediction;
        if (Equals(filter, _transitionSettings.Filter))
            filter = _transitionSettings.Filter;
        if (Equals(libraries, _transitionSettings.Libraries))
            libraries = _transitionSettings.Libraries;
        if (Equals(instrument, _transitionSettings.Instrument))
            instrument = _transitionSettings.Instrument;
        if (Equals(fullScan, _transitionSettings.FullScan))
            fullScan = _transitionSettings.FullScan;
        return new TransitionSettings(prediction, filter, libraries,
            _transitionSettings.Integration, instrument, fullScan, _transitionSettings.IonMobilityFiltering);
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

        LoadCollisionEnergies(prediction.CollisionEnergy?.GetKey());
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

    /// <summary>
    /// The collision energy regressions, with <paramref name="selected"/> chosen, then the items that add or edit
    /// them, as SettingsListComboDriver.LoadList.
    /// </summary>
    private void LoadCollisionEnergies(string? selected)
    {
        var names = Settings.Default.CollisionEnergyList.Select(item => item.GetKey()).ToList();
        selected ??= CollisionEnergyList.ELEMENT_NONE;
        if (!names.Contains(selected))
            names.Add(selected);
        _collisionEnergyLast = selected;
        _collisionEnergy.ItemsSource = names.Concat(new[] { ADD_ITEM, EDIT_CURRENT, EDIT_LIST }).ToList();
        _collisionEnergy.SelectedItem = selected;
    }

    /// <summary>
    /// As SettingsListComboDriver.SelectedIndexChangedEvent: an editing item goes back to the regression chosen before
    /// it, and opens its editor.
    /// </summary>
    private void CollisionEnergyChosen()
    {
        if (_collisionEnergy.SelectedItem is not string chosen)
            return;
        if (chosen != ADD_ITEM && chosen != EDIT_CURRENT && chosen != EDIT_LIST)
        {
            _collisionEnergyLast = chosen;
            return;
        }
        _collisionEnergy.SelectedItem = _collisionEnergyLast;
        // After the drop-down has closed, as Skyline's editor opens once the choice is made
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (chosen == ADD_ITEM)
                EditCollisionEnergy(null);
            else if (chosen == EDIT_CURRENT)
                EditCollisionEnergy(Settings.Default.GetCollisionEnergyByName(_collisionEnergyLast));
            else
                EditCollisionEnergyList();
        });
    }

    /// <summary>Adds a regression, or edits one, in an <see cref="EditCEDlg"/>, and chooses it.</summary>
    private void EditCollisionEnergy(CollisionEnergyRegression? regression)
    {
        var list = Settings.Default.CollisionEnergyList;
        var existing = list.ToList();
        new EditCEDlg(_document, regression, existing).ShowDialog<CollisionEnergyRegression?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } edited)
                return;
            Settings.Default.CollisionEnergyList = (CollisionEnergyList)list.ChangeItemsWith(items =>
            {
                int i = regression != null ? items.IndexOf(regression) : -1;
                if (i >= 0)
                    items[i] = edited;
                else
                    items.Add(edited);
            });
            _collisionEnergyEdited = true;
            LoadCollisionEnergies(edited.GetKey());
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Edits the collision energy regressions in an <see cref="EditListDlg{TList,TItem}"/>, as SettingsListComboDriver.EditList.</summary>
    private void EditCollisionEnergyList()
    {
        var list = Settings.Default.CollisionEnergyList;
        var dlg = new EditListDlg<SettingsListBase<CollisionEnergyRegression>, CollisionEnergyRegression>(list)
        {
            ItemEditor = (owner, regression, existing) =>
                new EditCEDlg(_document, regression, existing.ToList()).ShowDialog<CollisionEnergyRegression?>(owner),
            CopyItemFunc = list.CopyItem,
        };
        dlg.ShowDialog<IReadOnlyList<CollisionEnergyRegression>?>(this).ContinueWith(task =>
        {
            var listNew = task.Result;
            if (listNew == null)
                return;
            // The list leaves out None, which stays first
            Settings.Default.CollisionEnergyList = (CollisionEnergyList)list.ChangeItemsWith(items =>
            {
                var excluded = items.Take(list.ExcludeDefaults).ToList();
                items.Clear();
                items.AddRange(excluded.Concat(listNew));
            });
            _collisionEnergyEdited = true;
            string? selected = _collisionEnergyLast;
            if (!listNew.Any(regression => Equals(regression.GetKey(), selected)))
                selected = null;
            LoadCollisionEnergies(selected);
        }, TaskScheduler.FromCurrentSynchronizationContext());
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
        _moleculePrecursorAdducts.Text = filter.SmallMoleculePrecursorAdductsString;
        _moleculeFragmentAdducts.Text = filter.SmallMoleculeFragmentAdductsString;
        _moleculeIonTypes.Text = filter.SmallMoleculeIonTypesString;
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

    /// <summary>
    /// The Filter tab: the fields for peptides alone in the proteomics interface, else a page for each kind of
    /// target the interface is for, then the fields that hold for both.
    /// </summary>
    private Control CreateFilterTab(SrmDocument.DOCUMENT_TYPE modeUI)
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        if (modeUI == SrmDocument.DOCUMENT_TYPE.proteomic)
        {
            AddPeptideFilterFields(panel);
        }
        else
        {
            var pages = new List<TabItem>();
            if (modeUI != SrmDocument.DOCUMENT_TYPE.small_molecules)
            {
                var peptides = new StackPanel { Margin = new Thickness(8), Spacing = 3 };
                AddPeptideFilterFields(peptides);
                pages.Add(new TabItem { Header = "Peptides", Content = peptides });
            }
            var molecules = new StackPanel { Margin = new Thickness(8), Spacing = 3 };
            AddField(molecules, "Precursor adducts:", _moleculePrecursorAdducts);
            AddField(molecules, "Fragment adducts:", _moleculeFragmentAdducts);
            AddField(molecules, "Ion types:", _moleculeIonTypes);
            pages.Add(new TabItem { Header = "Molecules", Content = molecules });
            panel.Children.Add(new TabControl { ItemsSource = pages });
        }
        _exclusionWindowRow.Children.Add(_exclusionWindow);
        _exclusionWindowRow.Children.Add(new TextBlock { Text = "m/z", VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(_exclusionWindowLabel);
        panel.Children.Add(_exclusionWindowRow);
        panel.Children.Add(_exclusionUseDiaWindow);
        _autoSelect.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(_autoSelect);
        return panel;
    }

    private void AddPeptideFilterFields(Panel panel)
    {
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
        var collisionEnergy = Equals(collisionEnergyName, current.CollisionEnergy?.GetKey()) && !_collisionEnergyEdited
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
        if (!TryGetAdducts(_moleculePrecursorAdducts, "Precursor adducts", out var moleculePrecursorAdducts))
            return null;
        if (!TryGetAdducts(_moleculeFragmentAdducts, "Fragment adducts", out var moleculeFragmentAdducts))
            return null;
        var moleculeIonTypes = TransitionFilter.ParseSmallMoleculeTypes(_moleculeIonTypes.Text ?? string.Empty, new IonType[0]);
        if (moleculeIonTypes.Length == 0)
        {
            ShowError(TABS.Filter, "Ion types must contain a comma separated list of ion types. Valid types are \"f\" (for fragment) and/or \"p\" (for precursor).", _moleculeIonTypes);
            return null;
        }
        moleculeIonTypes = moleculeIonTypes.Distinct().ToArray();

        double exclusionWindow = 0;
        var exclusionText = IsDia ? string.Empty : _exclusionWindow.Text?.Trim() ?? string.Empty;
        if (exclusionText.Length > 0 && !Equals(exclusionText, 0.ToString(CultureInfo.CurrentCulture)))
        {
            if (!TryGetDecimal(TABS.Filter, _exclusionWindow, "Precursor m/z exclusion window", TransitionFilter.MIN_EXCLUSION_WINDOW,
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
            moleculePrecursorAdducts, moleculeFragmentAdducts, moleculeIonTypes,
            fragmentRangeFirst, fragmentRangeLast, measuredIons, exclusionWindow,
            IsDia && _exclusionUseDiaWindow.IsChecked == true, _autoSelect.IsChecked == true);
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

    /// <summary>
    /// As TransitionSettingsControl.ValidateAdductListTextBox for molecules: a comma separated list of adducts,
    /// or of charges, each taken for the adduct of that charge alone, without repeats.
    /// </summary>
    private bool TryGetAdducts(TextBox textBox, string name, out Adduct[] adducts)
    {
        const int min = Transition.MIN_PRODUCT_CHARGE;
        const int max = Transition.MAX_PRODUCT_CHARGE;
        adducts = ArrayUtil.Parse(textBox.Text ?? string.Empty, Adduct.FromStringAssumeChargeOnly,
            TextUtil.SEPARATOR_CSV, new Adduct[0]);
        if (adducts.Length > 0 && adducts.All(adduct => TransitionFilter.IsChargeInRange(adduct, min, max, false)))
        {
            adducts = adducts.Distinct().ToArray();
            return true;
        }
        ShowError(TABS.Filter, string.Format(CultureInfo.CurrentCulture,
            "{0} must contain a comma separated list of adducts or integers describing charge states with absolute values from {1} to {2}.",
            name, min, max), textBox);
        return false;
    }

    /// <summary>
    /// As MessageBoxHelper.ValidateDecimalTextBox with a minimum and a maximum. Thousands separators are
    /// allowed, as the resolving powers are shown with them.
    /// </summary>
    private bool TryGetDecimal(TABS tab, TextBox textBox, string name, double min, double max, out double value)
    {
        if (!double.TryParse(textBox.Text?.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out value))
        {
            ShowError(tab, string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name), textBox);
            return false;
        }
        return IsInRange(tab, textBox, name, value, min, max);
    }

    /// <summary>As MessageBoxHelper.ValidateNumberTextBox with a minimum and a maximum.</summary>
    private bool TryGetInteger(TABS tab, TextBox textBox, string name, int min, int max, out int value)
    {
        if (!int.TryParse(textBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
        {
            ShowError(tab, string.Format(CultureInfo.CurrentCulture, "{0} must contain an integer.", name), textBox);
            return false;
        }
        return IsInRange(tab, textBox, name, value, min, max);
    }

    /// <summary>As <see cref="TryGetInteger"/> for a field that may be left empty, which gives null.</summary>
    private bool TryGetOptionalInteger(TABS tab, TextBox textBox, string name, int min, int max, out int? value)
    {
        value = null;
        if (string.IsNullOrEmpty(textBox.Text))
            return true;
        if (!TryGetInteger(tab, textBox, name, min, max, out int number))
            return false;
        value = number;
        return true;
    }

    private bool IsInRange(TABS tab, TextBox textBox, string name, double value, double min, double max)
    {
        if (value < min)
        {
            ShowError(tab, string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, min), textBox);
            return false;
        }
        if (value > max)
        {
            ShowError(tab, string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max), textBox);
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
        // A field of the Filter tab may be on the page behind the one showing
        foreach (var page in control.GetLogicalAncestors().OfType<TabItem>())
            page.IsSelected = true;
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }

    private void LoadLibraries(TransitionLibraries libraries)
    {
        _toleranceUnits.ItemsSource = new[] { "m/z", "ppm" };
        _toleranceUnits.SelectedIndex = (int)libraries.IonMatchMzTolerance.Unit;
        _ionMatchTolerance.Text = libraries.IonMatchMzTolerance.Value.ToString(CultureInfo.CurrentCulture);
        _libraryPick.IsChecked = libraries.Pick != TransitionLibraryPick.none;
        _pickPanel.IsVisible = _libraryPick.IsChecked == true;
        _libraryPick.IsCheckedChanged += (_, _) => _pickPanel.IsVisible = _libraryPick.IsChecked == true;
        _minIonCount.Text = libraries.MinIonCount != 0 ? libraries.MinIonCount.ToString(CultureInfo.CurrentCulture) : string.Empty;
        _ionCount.Text = libraries.IonCount.ToString(CultureInfo.CurrentCulture);
        CheckLibraryPick(libraries.Pick);
    }

    private void CheckLibraryPick(TransitionLibraryPick pick)
    {
        switch (pick)
        {
            case TransitionLibraryPick.filter:
                _pickFiltered.IsChecked = true;
                break;
            case TransitionLibraryPick.all_plus:
                _pickAllPlus.IsChecked = true;
                break;
            default:
                _pickAll.IsChecked = true;
                break;
        }
    }

    /// <summary>
    /// As TransitionSettingsUI.comboRangeTo_SelectedIndexChanged: a range that ends after a count of ions sets
    /// the count of ions picked from a library to it, and they cannot then be picked from the filtered
    /// product ions alone.
    /// </summary>
    private void UpdateLibraryPickForRange()
    {
        var fragmentRangeLastName = TransitionFilter.GetEndFragmentNameFromLabel(SelectedName(_rangeTo));
        if (TransitionFilter.GetEndFragmentFinder(fragmentRangeLastName) is IEndCountFragmentFinder countFinder)
        {
            _ionCount.Text = countFinder.Count.ToString(CultureInfo.CurrentCulture);
            if (_pickAllPlus.IsChecked != true)
                _pickAll.IsChecked = true;
            _pickFiltered.IsEnabled = false;
        }
        else
        {
            _ionCount.Text = _transitionSettings.Libraries.IonCount.ToString(CultureInfo.CurrentCulture);
            _pickFiltered.IsEnabled = true;
        }
    }

    private Control CreateLibraryTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        var tolerance = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        tolerance.Children.Add(Field("Ion match tolerance:", _ionMatchTolerance));
        tolerance.Children.Add(Field("Tolerance units:", _toleranceUnits));
        panel.Children.Add(tolerance);
        _libraryPick.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(_libraryPick);
        _pickPanel.Children.Add(new TextBlock { Text = "Pick:" });
        // As in Skyline's tab order, the text after each count comes before it, so that the counts are named
        // "product ions" and "minimum product ions" as Skyline names them; the columns put the text after
        var counts = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 6,
            RowSpacing = 3,
            Margin = new Thickness(0, 0, 0, 6),
        };
        AddCell(counts, new TextBlock { Text = "product ions", VerticalAlignment = VerticalAlignment.Center }, 0, 1);
        AddCell(counts, _ionCount, 0, 0);
        AddCell(counts, new TextBlock { Text = "minimum product ions", VerticalAlignment = VerticalAlignment.Center }, 1, 1);
        AddCell(counts, _minIonCount, 1, 0);
        _pickPanel.Children.Add(counts);
        _pickPanel.Children.Add(_pickAll);
        _pickPanel.Children.Add(_pickAllPlus);
        _pickPanel.Children.Add(_pickFiltered);
        panel.Children.Add(_pickPanel);
        return panel;
    }

    private static void AddCell(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    /// <summary>As TransitionSettingsUI.OkDialog for the Library tab.</summary>
    private TransitionLibraries? GetLibraries()
    {
        var pick = TransitionLibraryPick.none;
        if (_libraryPick.IsChecked == true)
        {
            if (_pickAll.IsChecked == true)
                pick = TransitionLibraryPick.all;
            else if (_pickAllPlus.IsChecked == true)
                pick = TransitionLibraryPick.all_plus;
            else
                pick = TransitionLibraryPick.filter;
        }
        var unit = (MzTolerance.Units)Math.Max(0, _toleranceUnits.SelectedIndex);
        if (!TryGetDecimal(TABS.Library, _ionMatchTolerance, "Ion match tolerance", TransitionLibraries.MIN_MATCH_TOLERANCE,
                TransitionLibraries.GetMaxMatchTolerance(unit), out double ionMatchTolerance))
        {
            return null;
        }
        int minIonCount = _transitionSettings.Libraries.MinIonCount;
        int ionCount = _transitionSettings.Libraries.IonCount;
        if (pick != TransitionLibraryPick.none)
        {
            if (string.IsNullOrEmpty(_minIonCount.Text))
                minIonCount = 0;
            else if (!TryGetInteger(TABS.Library, _minIonCount, "Minimum product ions", 0, TransitionLibraries.MAX_ION_COUNT, out minIonCount))
                return null;
            if (!TryGetInteger(TABS.Library, _ionCount, "Product ions", TransitionLibraries.MIN_ION_COUNT, TransitionLibraries.MAX_ION_COUNT, out ionCount))
                return null;
            if (minIonCount > ionCount)
            {
                ShowError(TABS.Library, string.Format(CultureInfo.CurrentCulture,
                    "Library ion count value {0} must not be less than min ion count value {1}.", ionCount, minIonCount), _ionCount);
                return null;
            }
        }
        return new TransitionLibraries(new MzTolerance(ionMatchTolerance, unit), minIonCount, ionCount, pick);
    }

    private void LoadInstrument(TransitionInstrument instrument)
    {
        _minMz.Text = instrument.MinMz.ToString(CultureInfo.CurrentCulture);
        _maxMz.Text = instrument.MaxMz.ToString(CultureInfo.CurrentCulture);
        _dynamicMin.IsChecked = instrument.IsDynamicMin;
        _mzMatchTolerance.Text = instrument.MzMatchTolerance.ToString(CultureInfo.CurrentCulture);
        _maxTransitions.Text = instrument.MaxTransitions?.ToString(CultureInfo.CurrentCulture);
        _maxInclusions.Text = instrument.MaxInclusions?.ToString(CultureInfo.CurrentCulture);
        _minTime.Text = instrument.MinTime?.ToString(CultureInfo.CurrentCulture);
        _maxTime.Text = instrument.MaxTime?.ToString(CultureInfo.CurrentCulture);
        _triggeredAcquisition.IsChecked = instrument.TriggeredAcquisition;
    }

    private Control CreateInstrumentTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        AddField(panel, "Min m/z:", WithUnits(_minMz, "m/z"));
        AddField(panel, "Max m/z:", WithUnits(_maxMz, "m/z"));
        panel.Children.Add(_dynamicMin);
        AddField(panel, "Method match tolerance m/z:", WithUnits(_mzMatchTolerance, "m/z"));
        AddField(panel, "Firmware transition limit:", _maxTransitions);
        AddField(panel, "Firmware inclusion limit:", _maxInclusions);
        AddField(panel, "Min time:", WithUnits(_minTime, "min"));
        AddField(panel, "Max time:", WithUnits(_maxTime, "min"));
        _triggeredAcquisition.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(_triggeredAcquisition);
        return panel;
    }

    private static Control WithUnits(Control control, string units)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        row.Children.Add(control);
        row.Children.Add(new TextBlock { Text = units, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    /// <summary>As TransitionSettingsUI.OkDialog for the Instrument tab.</summary>
    private TransitionInstrument? GetInstrument()
    {
        if (!TryGetInteger(TABS.Instrument, _minMz, "Min m/z", TransitionInstrument.MIN_MEASUREABLE_MZ,
                TransitionInstrument.MAX_MEASURABLE_MZ - TransitionInstrument.MIN_MZ_RANGE, out int minMz))
        {
            return null;
        }
        if (!TryGetInteger(TABS.Instrument, _maxMz, "Max m/z", minMz + TransitionInstrument.MIN_MZ_RANGE,
                TransitionInstrument.MAX_MEASURABLE_MZ, out int maxMz))
        {
            return null;
        }
        if (!TryGetDecimal(TABS.Instrument, _mzMatchTolerance, "Method match tolerance m/z",
                TransitionInstrument.MIN_MZ_MATCH_TOLERANCE, TransitionInstrument.MAX_MZ_MATCH_TOLERANCE, out double mzMatchTolerance))
        {
            return null;
        }
        if (!TryGetOptionalInteger(TABS.Instrument, _maxTransitions, "Firmware transition limit",
                TransitionInstrument.MIN_TRANSITION_MAX, TransitionInstrument.MAX_TRANSITION_MAX, out int? maxTransitions))
        {
            return null;
        }
        if (!TryGetOptionalInteger(TABS.Instrument, _maxInclusions, "Firmware inclusion limit",
                TransitionInstrument.MIN_INCLUSION_MAX, TransitionInstrument.MAX_INCLUSION_MAX, out int? maxInclusions))
        {
            return null;
        }
        if (!TryGetOptionalInteger(TABS.Instrument, _minTime, "Min time", TransitionInstrument.MIN_TIME,
                TransitionInstrument.MAX_TIME, out int? minTime))
        {
            return null;
        }
        if (!TryGetOptionalInteger(TABS.Instrument, _maxTime, "Max time", TransitionInstrument.MIN_TIME,
                TransitionInstrument.MAX_TIME, out int? maxTime))
        {
            return null;
        }
        if (minTime.HasValue && maxTime.HasValue && maxTime.Value - minTime.Value < TransitionInstrument.MIN_TIME_RANGE)
        {
            ShowError(TABS.Instrument, string.Format(CultureInfo.CurrentCulture,
                "The allowable retention time range {0} to {1} must be at least {2} minutes apart.",
                minTime, maxTime, TransitionInstrument.MIN_TIME_RANGE), _maxTime);
            return null;
        }
        return new TransitionInstrument(minMz, maxMz, _dynamicMin.IsChecked == true, mzMatchTolerance,
                maxTransitions, maxInclusions, minTime, maxTime)
            .ChangeTriggeredAcquisition(_triggeredAcquisition.IsChecked == true);
    }

    private TransitionFullScan FullScan => _transitionSettings.FullScan;

    private FullScanPrecursorIsotopes PrecursorIsotopes =>
        FullScanPrecursorIsotopesExtension.GetEnum(_precursorIsotopes.SelectedItem as string, FullScanPrecursorIsotopes.None);

    private FullScanMassAnalyzerType PrecursorMassAnalyzer => TransitionFullScan.ParseMassAnalyzer(SelectedName(_precursorAnalyzer));

    private FullScanMassAnalyzerType ProductMassAnalyzer => TransitionFullScan.ParseMassAnalyzer(SelectedName(_productAnalyzer));

    private FullScanAcquisitionMethod AcquisitionMethod => _acquisitionMethod.SelectedIndex >= 0
        ? _acquisitionMethods[_acquisitionMethod.SelectedIndex]
        : FullScanAcquisitionMethod.None;

    private bool IsDia => AcquisitionMethod == FullScanAcquisitionMethod.DIA;

    // EI treats MS1 data as fragments, so MS1 filtering does not apply
    private bool Ms2Only => AcquisitionMethod == FullScanAcquisitionMethod.EI;

    /// <summary>The isotope enrichments chosen: the document's own when its name is chosen, else the saved one.</summary>
    private IsotopeEnrichments? Enrichments
    {
        get
        {
            if (_enrichments.SelectedItem is not string name)
                return null;
            if (Equals(name, FullScan.IsotopeEnrichments?.Name))
                return FullScan.IsotopeEnrichments;
            return Settings.Default.IsotopeEnrichmentsList.TryGetValue(name, out var enrichments) ? enrichments : null;
        }
    }

    /// <summary>The isolation scheme chosen: the document's own when its name is chosen, else the saved one.</summary>
    private IsolationScheme? IsolationScheme
    {
        get
        {
            if (_isolationScheme.SelectedItem is not string name)
                return null;
            if (!_isolationSchemeEdited && Equals(name, FullScan.IsolationScheme?.Name))
                return FullScan.IsolationScheme;
            return Settings.Default.IsolationSchemeList.TryGetValue(name, out var scheme) ? scheme : null;
        }
    }

    /// <summary>
    /// As FullScanSettingsControl.Initialize: the lists, then the choices the document has, each change
    /// setting the fields that depend on it as it does when the user makes it.
    /// </summary>
    private void LoadFullScan()
    {
        var fullScan = FullScan;
        _precursorIsotopes.ItemsSource = new[]
        {
            FullScanPrecursorIsotopes.None.GetLocalizedString(),
            FullScanPrecursorIsotopes.Count.GetLocalizedString(),
            FullScanPrecursorIsotopes.Percent.GetLocalizedString(),
        };
        _precursorAnalyzer.ItemsSource = TransitionFullScan.MASS_ANALYZERS;
        _productAnalyzer.ItemsSource = TransitionFullScan.MASS_ANALYZERS;
        _enrichments.ItemsSource = WithName(Settings.Default.IsotopeEnrichmentsList.Select(item => item.Name),
            fullScan.IsotopeEnrichments?.Name);
        LoadIsolationSchemes(fullScan.IsolationScheme?.Name, false);
        _acquisitionMethods.AddRange(FullScanAcquisitionMethod.AVAILABLE);
        if (!_acquisitionMethods.Contains(fullScan.AcquisitionMethod))
            _acquisitionMethods.Add(fullScan.AcquisitionMethod);
        _acquisitionMethod.ItemsSource = _acquisitionMethods.Select(method => method.Label).ToList();
        ToolTip.SetTip(_acquisitionMethod, TextUtil.LineSeparate(_acquisitionMethods
            .Where(method => !string.IsNullOrEmpty(method.Tooltip))
            .Select(method => method.Label + @": " + method.Tooltip)));

        _enrichments.SelectedItem = fullScan.IsotopeEnrichments?.Name;
        _isolationScheme.SelectedItem = fullScan.IsolationScheme?.Name;
        _precursorIsotopes.SelectionChanged += (_, _) => OnPrecursorIsotopesChanged();
        _precursorAnalyzer.SelectionChanged += (_, _) => UpdatePrecursorAnalyzerType();
        _acquisitionMethod.SelectionChanged += (_, _) => OnAcquisitionMethodChanged();
        _productAnalyzer.SelectionChanged += (_, _) => UpdateProductAnalyzerType();
        _isolationScheme.SelectionChanged += (_, _) => IsolationSchemeChosen();

        _precursorIsotopes.SelectedItem = fullScan.PrecursorIsotopes.GetLocalizedString();
        _precursorAnalyzer.SelectedItem = TransitionFullScan.MassAnalyzerToString(fullScan.PrecursorMassAnalyzer);
        _acquisitionMethod.SelectedIndex = _acquisitionMethods.IndexOf(fullScan.AcquisitionMethod);
        _isolationScheme.SelectedItem = fullScan.IsolationScheme?.Name;
        // A selection that is already made raises no change, so the fields that follow are set here too
        OnPrecursorIsotopesChanged();
        UpdatePrecursorAnalyzerType();
        UpdateProductAnalyzerType();
        _highSelectivity.IsChecked = fullScan.UseSelectiveExtraction;
        UpdateSelectivityOption();

        _timeAroundPrediction.Text = TransitionFullScan.DEFAULT_TIME_AROUND_MS2_IDS.ToString(CultureInfo.CurrentCulture);
        _timeAroundMs2IdsText.Text = TransitionFullScan.DEFAULT_TIME_AROUND_MS2_IDS.ToString(CultureInfo.CurrentCulture);
        switch (fullScan.RetentionTimeFilterType)
        {
            case RetentionTimeFilterType.scheduling_windows:
                _useSchedulingWindow.IsChecked = true;
                _timeAroundPrediction.Text = fullScan.RetentionTimeFilterLength.ToString(CultureInfo.CurrentCulture);
                break;
            case RetentionTimeFilterType.ms2_ids:
                _timeAroundMs2Ids.IsChecked = true;
                _timeAroundMs2IdsText.Text = fullScan.RetentionTimeFilterLength.ToString(CultureInfo.CurrentCulture);
                break;
            default:
                _keepAllTime.IsChecked = true;
                break;
        }
        foreach (var radio in new[] { _keepAllTime, _useSchedulingWindow, _timeAroundMs2Ids })
            radio.IsCheckedChanged += (_, _) => UpdateRetentionTimeFilterUi();
        UpdateRetentionTimeFilterUi();
        UpdateExclusionUi();
    }

    /// <summary>The names of a list, with <paramref name="name"/> added when the list lacks it.</summary>
    private static List<string> WithName(IEnumerable<string> names, string? name)
    {
        var list = names.ToList();
        if (name != null && !list.Contains(name))
            list.Add(name);
        return list;
    }

    private Control CreateFullScanTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };

        panel.Children.Add(GroupTitle("MS1 filtering", 0));
        var ms1 = new StackPanel { Spacing = 3, Margin = new Thickness(8, 0, 0, 0) };
        ms1.Children.Add(Row(Field("Isotope peaks included:", _precursorIsotopes),
            Field("Precursor mass analyzer:", _precursorAnalyzer)));
        var isotopeFilter = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        isotopeFilter.Children.Add(_precursorIsotopeFilter);
        isotopeFilter.Children.Add(_precursorIsotopeFilterPercent);
        _includeMinusOnePrecursor.VerticalAlignment = VerticalAlignment.Bottom;
        ms1.Children.Add(Row(Field(_precursorIsotopeFilterLabel, isotopeFilter), _includeMinusOnePrecursor));
        ms1.Children.Add(Field(_precursorResLabel, ResolutionRow(_precursorRes, _precursorAtLabel, _precursorAt, _precursorUnits)));
        AddField(ms1, "Isotope labeling enrichment:", _enrichments);
        panel.Children.Add(ms1);

        panel.Children.Add(GroupTitle("MS/MS filtering", 10));
        var ms2 = new StackPanel { Spacing = 3, Margin = new Thickness(8, 0, 0, 0) };
        ms2.Children.Add(Row(Field("Acquisition method:", _acquisitionMethod),
            Field("Product mass analyzer:", _productAnalyzer)));
        AddField(ms2, "Isolation scheme:", _isolationScheme);
        ms2.Children.Add(Field(_productResLabel, ResolutionRow(_productRes, _productAtLabel, _productAt, _productUnits)));
        panel.Children.Add(ms2);
        _highSelectivity.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(_highSelectivity);

        panel.Children.Add(GroupTitle("Retention time filtering", 10));
        _retentionTimeGroup.Children.Add(_keepAllTime);
        _retentionTimeGroup.Children.Add(RetentionTimeRow(_useSchedulingWindow, _timeAroundPrediction, "minutes of predicted RT"));
        _retentionTimeGroup.Children.Add(RetentionTimeRow(_timeAroundMs2Ids, _timeAroundMs2IdsText, "minutes of MS/MS IDs"));
        panel.Children.Add(_retentionTimeGroup);
        return panel;
    }

    private static TextBlock GroupTitle(string text, double top) =>
        new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, top, 0, 0) };

    private static Control Field(string label, Control control) => Field(new TextBlock { Text = label }, control);

    private static Control Field(TextBlock label, Control control)
    {
        var field = new StackPanel { Spacing = 2, Margin = new Thickness(0, 6, 0, 0) };
        field.Children.Add(label);
        control.HorizontalAlignment = HorizontalAlignment.Left;
        field.Children.Add(control);
        return field;
    }

    private static Control Row(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        foreach (var control in controls)
            row.Children.Add(control);
        return row;
    }

    private static Control ResolutionRow(TextBox res, TextBlock atLabel, TextBox at, TextBlock units)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        row.Children.Add(res);
        row.Children.Add(atLabel);
        row.Children.Add(at);
        row.Children.Add(units);
        return row;
    }

    /// <summary>
    /// A radio button, then its minutes. The units come before the minutes in the logical tree, which
    /// automation reads, so that they label the field, and after it on the screen.
    /// </summary>
    private static Control RetentionTimeRow(RadioButton radio, TextBox minutes, string units)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto") };
        var unitsText = new TextBlock { Text = units, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        minutes.Margin = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(radio, 0);
        Grid.SetColumn(unitsText, 2);
        Grid.SetColumn(minutes, 1);
        row.Children.Add(radio);
        row.Children.Add(unitsText);
        row.Children.Add(minutes);
        return row;
    }

    /// <summary>As FullScanSettingsControl.comboPrecursorIsotopes_SelectedIndexChanged.</summary>
    private void OnPrecursorIsotopesChanged()
    {
        var precursorIsotopes = PrecursorIsotopes;
        bool percentType = precursorIsotopes == FullScanPrecursorIsotopes.Percent;
        _precursorIsotopeFilterLabel.Text = percentType ? "Min % of base peak:" : "Peaks:";
        _precursorIsotopeFilterPercent.IsVisible = percentType;

        if (precursorIsotopes == FullScanPrecursorIsotopes.None)
        {
            _precursorIsotopeFilter.Text = string.Empty;
            _precursorIsotopeFilter.IsEnabled = false;
            _enrichments.SelectedIndex = -1;
            _enrichments.IsEnabled = false;
            _precursorAnalyzer.SelectedIndex = -1;
            _precursorAnalyzer.IsEnabled = false;
        }
        else
        {
            // Back to the type the document has: its values
            if (precursorIsotopes == FullScan.PrecursorIsotopes)
            {
                _precursorIsotopeFilter.Text = FullScan.PrecursorIsotopeFilter?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
                _includeMinusOnePrecursor.IsChecked = FullScan.IncludeMinusOnePrecursor;
                if (FullScan.IsotopeEnrichments != null)
                    _enrichments.SelectedItem = FullScan.IsotopeEnrichments.Name;
                if (!_precursorAnalyzer.IsEnabled)
                    _precursorAnalyzer.SelectedItem = TransitionFullScan.MassAnalyzerToString(FullScan.PrecursorMassAnalyzer);
            }
            else
            {
                _precursorIsotopeFilter.Text = (percentType
                    ? TransitionFullScan.DEFAULT_ISOTOPE_PERCENT
                    : TransitionFullScan.DEFAULT_ISOTOPE_COUNT).ToString(CultureInfo.CurrentCulture);
                bool qitInvalid = percentType && PrecursorMassAnalyzer == FullScanMassAnalyzerType.qit;
                if (!_precursorAnalyzer.IsEnabled || qitInvalid)
                {
                    _precursorAnalyzer.SelectedItem = _productAnalyzer.SelectedItem == null ||
                                                      (qitInvalid && ProductMassAnalyzer == FullScanMassAnalyzerType.qit)
                        ? TransitionFullScan.MassAnalyzerToString(FullScanMassAnalyzerType.centroided)
                        : _productAnalyzer.SelectedItem;
                    _enrichments.SelectedItem = IsotopeEnrichmentsList.GetDefault().Name;
                }
            }
            _enrichments.IsEnabled = _enrichments.SelectedIndex != -1;
            _precursorIsotopeFilter.IsEnabled = true;
        }
        SetPrecursorResEnabled();
        UpdatePrecursorIonType();
        UpdateRetentionTimeFilterUi();
    }

    /// <summary>As FullScanSettingsControl.UpdatePrecursorAnalyzerType.</summary>
    private void UpdatePrecursorAnalyzerType()
    {
        var precursorMassAnalyzer = PrecursorMassAnalyzer;
        SetAnalyzerType(precursorMassAnalyzer, FullScan.PrecursorMassAnalyzer, FullScan.PrecursorRes,
            FullScan.PrecursorResMz, _precursorResLabel, _precursorRes, _precursorAtLabel, _precursorAt, _precursorUnits);

        // For QIT, only 1 isotope peak is allowed
        if (precursorMassAnalyzer == FullScanMassAnalyzerType.qit)
        {
            _precursorIsotopes.SelectedItem = FullScanPrecursorIsotopes.Count.GetLocalizedString();
            _precursorIsotopeFilter.Text = 1.ToString(CultureInfo.CurrentCulture);
            _enrichments.SelectedIndex = -1;
            _enrichments.IsEnabled = false;
        }
        else if (precursorMassAnalyzer != FullScanMassAnalyzerType.none && !_enrichments.IsEnabled)
        {
            _enrichments.SelectedIndex = 0;
            _enrichments.IsEnabled = true;
        }
        SetPrecursorResEnabled();
        UpdateSelectivityOption();
    }

    private void SetPrecursorResEnabled()
    {
        bool enableRes = PrecursorIsotopes != FullScanPrecursorIsotopes.None && !Ms2Only;
        _precursorRes.IsEnabled = enableRes;
        _precursorAt.IsEnabled = enableRes;
        _precursorAnalyzer.IsEnabled = enableRes;
        ToolTip.SetTip(_precursorAnalyzer, PrecursorIsotopes != FullScanPrecursorIsotopes.None && Ms2Only
            ? FullScanAcquisitionMethod.EI.Tooltip
            : null);
        // The M-1 isotope peak can only be extracted with MS1 filtering on a high resolution mass analyzer
        _includeMinusOnePrecursor.IsEnabled = PrecursorIsotopes != FullScanPrecursorIsotopes.None && !Ms2Only &&
                                              TransitionFullScan.IsHighResAnalyzer(PrecursorMassAnalyzer);
    }

    /// <summary>
    /// As TransitionSettingsUI.OnFullScanEnabledChanged for MS1 filtering: it adds the precursor to the ion
    /// types of the Filter tab, for peptides and for molecules, and turning it off takes it out unless the
    /// document had it.
    /// </summary>
    private void UpdatePrecursorIonType()
    {
        if (_loading)
            return;
        bool ms1Enabled = _precursorAnalyzer.IsEnabled;
        var ionTypes = TransitionFilter.ParseTypes(_ionTypes.Text ?? string.Empty, new IonType[0]).ToList();
        if (ionTypes.Contains(IonType.precursor) != ms1Enabled)
        {
            if (ms1Enabled)
                ionTypes.Add(IonType.precursor);
            else if (!_initialIonTypes.Contains(IonType.precursor))
                ionTypes.Remove(IonType.precursor);
            if (ionTypes.Count > 0)
                _ionTypes.Text = TransitionFilter.ToStringIonTypes(ionTypes, true);
        }
        UpdateMoleculeIonType(IonType.precursor, ms1Enabled);
    }

    /// <summary>
    /// As TransitionSettingsUI.OnFullScanEnabledChanged for the molecule ion types: MS1 filtering adds the
    /// precursor, MS/MS filtering the fragment, and turning either off takes it out unless the document had it.
    /// </summary>
    private void UpdateMoleculeIonType(IonType ionType, bool enabled)
    {
        var ionTypes = TransitionFilter.ParseSmallMoleculeTypes(_moleculeIonTypes.Text ?? string.Empty, new IonType[0]).ToList();
        if (ionTypes.Contains(ionType) == enabled)
            return;
        if (!enabled)
        {
            if (_transitionSettings.Filter.SmallMoleculeIonTypes.Contains(ionType))
                return;
            ionTypes.Remove(ionType);
        }
        else if (ionType == IonType.custom)
            ionTypes.Insert(0, ionType);
        else
            ionTypes.Add(ionType);
        if (ionTypes.Count > 0)
            _moleculeIonTypes.Text = TransitionFilter.ToStringSmallMoleculeIonTypes(ionTypes, true);
    }

    /// <summary>As FullScanSettingsControl.comboAcquisitionMethod_SelectedIndexChanged.</summary>
    private void OnAcquisitionMethodChanged()
    {
        var acquisitionMethod = AcquisitionMethod;
        if (acquisitionMethod == FullScanAcquisitionMethod.None)
        {
            _isolationScheme.SelectedIndex = -1;
            _isolationScheme.IsEnabled = false;
            _productAnalyzer.SelectedIndex = -1;
            _productAnalyzer.IsEnabled = false;
        }
        else
        {
            _isolationScheme.IsEnabled = acquisitionMethod == FullScanAcquisitionMethod.DIA;
            if (!_isolationScheme.IsEnabled)
                _isolationScheme.SelectedIndex = -1;
            if (!_productAnalyzer.IsEnabled)
            {
                // Back to the method the document has: its analyzer
                _productAnalyzer.SelectedItem = acquisitionMethod == FullScan.AcquisitionMethod
                    ? TransitionFullScan.MassAnalyzerToString(FullScan.ProductMassAnalyzer)
                    : _precursorAnalyzer.SelectedItem ?? TransitionFullScan.MassAnalyzerToString(FullScanMassAnalyzerType.centroided);
            }
            _productAnalyzer.IsEnabled = true;
        }
        SetPrecursorResEnabled();
        UpdateSelectivityOption();
        UpdateRetentionTimeFilterUi();
        UpdateExclusionUi();
        if (!_loading)
            UpdateMoleculeIonType(IonType.custom, acquisitionMethod != FullScanAcquisitionMethod.None);
        // As TransitionSettingsUI.FullScanSettingsControl_OnAcquisitionMethodChanged
        if (!_loading && acquisitionMethod == FullScanAcquisitionMethod.SureQuant)
        {
            _mzMatchTolerance.Text = SURE_QUANT_MZ_MATCH_TOLERANCE.ToString(CultureInfo.CurrentCulture);
            _triggeredAcquisition.IsChecked = true;
        }
    }

    private void UpdateProductAnalyzerType()
    {
        SetAnalyzerType(ProductMassAnalyzer, FullScan.ProductMassAnalyzer, FullScan.ProductRes,
            FullScan.ProductResMz, _productResLabel, _productRes, _productAtLabel, _productAt, _productUnits);
        UpdateSelectivityOption();
    }

    /// <summary>
    /// The isolation schemes, with <paramref name="selected"/> chosen when <paramref name="select"/> is true, then the
    /// items that add or edit them, as SettingsListComboDriver.LoadList. A name the document uses which the list
    /// lacks is added.
    /// </summary>
    private void LoadIsolationSchemes(string? selected, bool select)
    {
        var names = WithName(Settings.Default.IsolationSchemeList.Select(item => item.Name), _isolationSchemeEdited ? null : FullScan.IsolationScheme?.Name);
        _isolationSchemeLast = selected;
        _isolationScheme.ItemsSource = names.Concat(new[] { ADD_ITEM, EDIT_CURRENT, EDIT_LIST }).ToList();
        if (select)
            _isolationScheme.SelectedItem = selected;
    }

    /// <summary>
    /// As SettingsListComboDriver.SelectedIndexChangedEvent: an editing item goes back to the isolation scheme chosen
    /// before it, and opens its editor.
    /// </summary>
    private void IsolationSchemeChosen()
    {
        if (_isolationSchemeReverting)
            return;
        var chosen = _isolationScheme.SelectedItem as string;
        if (chosen != ADD_ITEM && chosen != EDIT_CURRENT && chosen != EDIT_LIST)
        {
            _isolationSchemeLast = chosen;
            OnIsolationSchemeChanged();
            return;
        }
        _isolationSchemeReverting = true;
        _isolationScheme.SelectedItem = _isolationSchemeLast;
        _isolationSchemeReverting = false;
        // After the drop-down has closed, as Skyline's editor opens once the choice is made
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (chosen == ADD_ITEM)
                EditIsolationScheme(null);
            else if (chosen == EDIT_CURRENT)
                EditCurrentIsolationScheme();
            else
                EditIsolationSchemeList();
        });
    }

    /// <summary>As SettingsListComboDriver.EditCurrent: only a scheme the user saved, not a default, is edited.</summary>
    private void EditCurrentIsolationScheme()
    {
        var list = Settings.Default.IsolationSchemeList;
        if (_isolationSchemeLast == null || !list.TryGetValue(_isolationSchemeLast, out var scheme) ||
            list.IndexOf(scheme) < list.ExcludeDefaults)
        {
            return;
        }
        EditIsolationScheme(scheme);
    }

    /// <summary>Adds an isolation scheme, or edits one, in an <see cref="EditIsolationSchemeDlg"/>, saves it, and chooses it.</summary>
    private void EditIsolationScheme(IsolationScheme? isolationScheme)
    {
        var list = Settings.Default.IsolationSchemeList;
        new EditIsolationSchemeDlg(isolationScheme, list.ToList()).ShowDialog<IsolationScheme?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } edited)
                return;
            Settings.Default.IsolationSchemeList = (IsolationSchemeList)list.ChangeItemsWith(items =>
            {
                int i = isolationScheme != null ? items.IndexOf(isolationScheme) : -1;
                if (i >= 0)
                    items[i] = edited;
                else
                    items.Add(edited);
            });
            _isolationSchemeEdited = true;
            LoadIsolationSchemes(edited.Name, true);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Edits the isolation schemes in an <see cref="EditListDlg{TList,TItem}"/>, as SettingsListComboDriver.EditList.</summary>
    private void EditIsolationSchemeList()
    {
        var list = Settings.Default.IsolationSchemeList;
        var dlg = new EditListDlg<SettingsListBase<IsolationScheme>, IsolationScheme>(list)
        {
            ItemEditor = (owner, isolationScheme, existing) =>
                new EditIsolationSchemeDlg(isolationScheme, existing).ShowDialog<IsolationScheme?>(owner),
            CopyItemFunc = list.CopyItem,
        };
        dlg.ShowDialog<IReadOnlyList<IsolationScheme>?>(this).ContinueWith(task =>
        {
            var listNew = task.Result;
            if (listNew == null)
                return;
            // The list leaves out its defaults, which stay first
            Settings.Default.IsolationSchemeList = (IsolationSchemeList)list.ChangeItemsWith(items =>
            {
                var excluded = items.Take(list.ExcludeDefaults).ToList();
                items.Clear();
                items.AddRange(excluded.Concat(listNew));
            });
            _isolationSchemeEdited = true;
            string? selected = _isolationSchemeLast;
            if (!Settings.Default.IsolationSchemeList.Any(scheme => Equals(scheme.Name, selected)))
                selected = null;
            LoadIsolationSchemes(selected, true);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>As TransitionSettingsUI.IsolationSchemeChanged, for a change the user makes.</summary>
    private void OnIsolationSchemeChanged()
    {
        UpdateExclusionUi();
        if (_loading)
            return;
        var isolationScheme = IsolationScheme;
        _exclusionUseDiaWindow.IsChecked = IsDia && isolationScheme != null && !isolationScheme.FromResults &&
                                           !isolationScheme.IsAllIons;
    }

    /// <summary>
    /// As TransitionSettingsUI.DoIsolationSchemeChanged: DIA uses the precursor window for exclusion,
    /// other methods an m/z window.
    /// </summary>
    private void UpdateExclusionUi()
    {
        bool isDia = IsDia;
        _exclusionUseDiaWindow.IsVisible = isDia;
        _exclusionWindowLabel.IsVisible = _exclusionWindowRow.IsVisible = !isDia;
        if (isDia)
            _exclusionWindow.Text = string.Empty;
    }

    /// <summary>As FullScanSettingsControl.SetAnalyzerType: the resolution fields for a mass analyzer.</summary>
    private static void SetAnalyzerType(FullScanMassAnalyzerType analyzerType, FullScanMassAnalyzerType analyzerTypeCurrent,
        double? resCurrent, double? resMzCurrent, TextBlock label, TextBox textRes, TextBlock labelAt, TextBox textAt,
        TextBlock units)
    {
        string labelText = "Resolution:";
        if (analyzerType == FullScanMassAnalyzerType.none)
        {
            textRes.IsEnabled = false;
            textRes.Text = string.Empty;
            labelAt.IsVisible = textAt.IsVisible = false;
            units.IsVisible = false;
        }
        else if (analyzerType == FullScanMassAnalyzerType.centroided)
        {
            labelAt.IsVisible = textAt.IsVisible = false;
            textRes.IsEnabled = true;
            textRes.Text = FormatRes(resCurrent.HasValue && analyzerTypeCurrent == analyzerType
                ? resCurrent
                : TransitionFullScan.DEFAULT_CENTROIDED_PPM, analyzerType);
            labelText = "Mass Accuracy:";
            units.Text = "ppm";
            units.IsVisible = true;
        }
        else
        {
            textRes.IsEnabled = true;
            // A QIT resolution is in m/z; orbitrap and FT-ICR resolving powers are at an m/z
            bool variableRes = false;
            bool unitsShown = true;
            if (analyzerType != FullScanMassAnalyzerType.qit)
            {
                labelText = "Resolving power:";
                variableRes = analyzerType != FullScanMassAnalyzerType.tof;
                unitsShown = variableRes;
            }
            textRes.Text = FormatRes(analyzerType == analyzerTypeCurrent && resCurrent.HasValue
                ? resCurrent
                : TransitionFullScan.DEFAULT_RES_VALUES[(int)analyzerType], analyzerType);
            labelAt.IsVisible = textAt.IsVisible = variableRes;
            textAt.Text = (resMzCurrent ?? TransitionFullScan.DEFAULT_RES_MZ).ToString(CultureInfo.CurrentCulture);
            units.Text = "m/z";
            units.IsVisible = unitsShown;
        }
        label.Text = labelText;
    }

    private static string FormatRes(double? resolvingPower, FullScanMassAnalyzerType analyzerType)
    {
        if (!resolvingPower.HasValue)
            return string.Empty;
        return analyzerType == FullScanMassAnalyzerType.centroided
            ? resolvingPower.Value.ToString(CultureInfo.CurrentCulture)
            : resolvingPower.Value.ToString(@"#,0.####", CultureInfo.CurrentCulture);
    }

    /// <summary>As FullScanSettingsControl.UpdateSelectivityOption: high selectivity needs profile data.</summary>
    private void UpdateSelectivityOption()
    {
        _highSelectivity.IsEnabled = IsProfileMode(_precursorAnalyzer) || IsProfileMode(_productAnalyzer);
        if (!_highSelectivity.IsEnabled)
            _highSelectivity.IsChecked = false;
    }

    private static bool IsProfileMode(ComboBox comboAnalyzerType)
    {
        if (!comboAnalyzerType.IsEnabled)
            return false;
        var analyzerType = TransitionFullScan.ParseMassAnalyzer(SelectedName(comboAnalyzerType));
        return analyzerType != FullScanMassAnalyzerType.centroided && analyzerType != FullScanMassAnalyzerType.none;
    }

    private RetentionTimeFilterType RetentionTimeFilterType
    {
        get
        {
            if (_useSchedulingWindow.IsChecked == true)
                return RetentionTimeFilterType.scheduling_windows;
            if (_timeAroundMs2Ids.IsChecked == true)
                return RetentionTimeFilterType.ms2_ids;
            return RetentionTimeFilterType.none;
        }
    }

    /// <summary>As FullScanSettingsControl.UpdateRetentionTimeFilterUi.</summary>
    private void UpdateRetentionTimeFilterUi()
    {
        bool disabled = AcquisitionMethod == FullScanAcquisitionMethod.None &&
                        PrecursorIsotopes == FullScanPrecursorIsotopes.None;
        _retentionTimeGroup.IsEnabled = !disabled;
        _timeAroundPrediction.IsEnabled = _useSchedulingWindow.IsChecked == true;
        _timeAroundMs2IdsText.IsEnabled = _timeAroundMs2Ids.IsChecked == true;

        var warning = GetRetentionTimeFilterWarning();
        if (_keepAllTime.IsChecked == true && !disabled && warning != null)
        {
            _keepAllTime.Foreground = Brushes.Red;
            ToolTip.SetTip(_keepAllTime, warning);
        }
        else
        {
            _keepAllTime.ClearValue(ForegroundProperty);
            ToolTip.SetTip(_keepAllTime, null);
        }
    }

    /// <summary>As FullScanSettingsControl.GetRetentionTimeFilterWarning, for the warning shown on Include all.</summary>
    private string? GetRetentionTimeFilterWarning()
    {
        var acquisitionMethod = AcquisitionMethod;
        if (acquisitionMethod == FullScanAcquisitionMethod.PRM ||
            acquisitionMethod == FullScanAcquisitionMethod.SureQuant ||
            acquisitionMethod == FullScanAcquisitionMethod.Targeted)
        {
            return null;
        }
        return RetentionTimeFilterType == RetentionTimeFilterType.none
            ? "Full gradient chromatograms will take longer to import, consume more disk space, and may make peak picking less effective."
            : null;
    }

    /// <summary>
    /// As TransitionSettingsUI.OkDialog and FullScanSettingsControl.ValidateFullScanSettings for the
    /// Full-Scan tab.
    /// </summary>
    private TransitionFullScan? GetFullScan(TransitionPrediction prediction, TransitionInstrument instrument)
    {
        var precursorIsotopes = PrecursorIsotopes;
        var precursorMassAnalyzer = PrecursorMassAnalyzer;
        if (precursorIsotopes != FullScanPrecursorIsotopes.None && precursorMassAnalyzer != FullScanMassAnalyzerType.qit)
        {
            if (!prediction.PrecursorMassType.IsMonoisotopic())
            {
                ShowError(TABS.Prediction, "High resolution MS1 filtering requires use of monoisotopic precursor masses.", _precursorMass);
                return null;
            }
            if (Enrichments == null)
            {
                ShowError(TABS.FullScan, "Isotope enrichment settings are required for MS1 filtering on high resolution mass spectrometers.", _enrichments);
                return null;
            }
        }

        var isolationScheme = IsolationScheme;
        var acquisitionMethod = AcquisitionMethod;
        if (isolationScheme == null && acquisitionMethod == FullScanAcquisitionMethod.DIA)
        {
            ShowError(TABS.FullScan, "An isolation scheme is required to match multiple precursors.", _isolationScheme);
            return null;
        }
        if (isolationScheme != null && isolationScheme.WindowsPerScan.HasValue && !instrument.MaxInclusions.HasValue)
        {
            ShowError(TABS.Instrument, "Before performing a multiplexed DIA scan, the instrument's firmware inclusion limit must be specified.", _maxInclusions);
            return null;
        }
        if (IsDia && _exclusionUseDiaWindow.IsChecked == true && isolationScheme != null)
        {
            if (isolationScheme.IsAllIons)
            {
                ShowError(TABS.Filter, "Cannot use DIA window for precursor exclusion when 'All Ions' is selected as the isolation scheme. To use the DIA window for precursor exclusion, change the isolation scheme in the Full Scan settings.", _exclusionUseDiaWindow);
                return null;
            }
            if (isolationScheme.FromResults)
            {
                ShowError(TABS.Filter, "Cannot use DIA window for precursor exclusion when isolation scheme does not contain prespecified windows. Please select an isolation scheme with prespecified windows.", _exclusionUseDiaWindow);
                return null;
            }
        }

        double? precursorIsotopeFilter = null;
        double? precursorRes = null;
        double? precursorResMz = null;
        if (precursorIsotopes != FullScanPrecursorIsotopes.None)
        {
            bool count = precursorIsotopes == FullScanPrecursorIsotopes.Count;
            if (!TryGetDecimal(TABS.FullScan, _precursorIsotopeFilter, count ? "Peaks" : "Min % of base peak",
                    count ? TransitionFullScan.MIN_ISOTOPE_COUNT : TransitionFullScan.MIN_ISOTOPE_PERCENT,
                    count ? TransitionFullScan.MAX_ISOTOPE_COUNT : TransitionFullScan.MAX_ISOTOPE_PERCENT, out double filter))
            {
                return null;
            }
            precursorIsotopeFilter = filter;
            if (precursorMassAnalyzer == FullScanMassAnalyzerType.qit && (!count || filter != 1))
            {
                ShowError(TABS.FullScan, "For MS1 filtering with a QIT mass analyzer only 1 isotope peak is supported.", _precursorIsotopeFilter);
                return null;
            }
            if (!TryGetResolution(_precursorRes, _precursorResLabel, precursorMassAnalyzer, out precursorRes))
                return null;
            if (!TryGetResolutionMz(_precursorAt, precursorMassAnalyzer, out precursorResMz))
                return null;
        }

        double? productRes = null;
        double? productResMz = null;
        var productMassAnalyzer = ProductMassAnalyzer;
        if (acquisitionMethod != FullScanAcquisitionMethod.None)
        {
            if (!TryGetResolution(_productRes, _productResLabel, productMassAnalyzer, out productRes))
                return null;
            if (!TryGetResolutionMz(_productAt, productMassAnalyzer, out productResMz))
                return null;
        }

        var retentionTimeFilterType = RetentionTimeFilterType;
        double retentionTimeFilterLength = 0;
        var minutesText = retentionTimeFilterType switch
        {
            RetentionTimeFilterType.scheduling_windows => _timeAroundPrediction,
            RetentionTimeFilterType.ms2_ids => _timeAroundMs2IdsText,
            _ => null,
        };
        if (minutesText != null &&
            (!double.TryParse(minutesText.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out retentionTimeFilterLength) ||
             retentionTimeFilterLength < 0))
        {
            ShowError(TABS.FullScan, "This is not a valid number of minutes.", minutesText);
            return null;
        }

        try
        {
            return new TransitionFullScan(acquisitionMethod, isolationScheme, productMassAnalyzer, productRes, productResMz,
                    precursorIsotopes, precursorIsotopeFilter,
                    _includeMinusOnePrecursor.IsChecked == true && _includeMinusOnePrecursor.IsEnabled,
                    precursorMassAnalyzer, precursorRes, precursorResMz, _highSelectivity.IsChecked == true, Enrichments,
                    retentionTimeFilterType, retentionTimeFilterLength)
                .ChangeIgnoreSimScans(FullScan.IgnoreSimScans)
                .ChangeSpectrumFilter(FullScan.SpectrumClassFilter);
        }
        catch (InvalidDataException e)
        {
            ShowError(TABS.FullScan, e.Message, _acquisitionMethod);
            return null;
        }
    }

    /// <summary>As FullScanSettingsControl.ValidatePrecursorRes and ValidateProductRes.</summary>
    private bool TryGetResolution(TextBox textRes, TextBlock label, FullScanMassAnalyzerType analyzerType, out double? res)
    {
        res = null;
        double min, max;
        if (analyzerType == FullScanMassAnalyzerType.qit)
        {
            min = TransitionFullScan.MIN_LO_RES;
            max = TransitionFullScan.MAX_LO_RES;
        }
        else if (analyzerType == FullScanMassAnalyzerType.centroided)
        {
            min = TransitionFullScan.MIN_CENTROID_PPM;
            max = TransitionFullScan.MAX_CENTROID_PPM;
        }
        else
        {
            min = TransitionFullScan.MIN_HI_RES;
            max = TransitionFullScan.MAX_HI_RES;
        }
        if (!TryGetDecimal(TABS.FullScan, textRes, (label.Text ?? string.Empty).TrimEnd(':'), min, max, out double value))
            return false;
        res = value;
        return true;
    }

    /// <summary>As FullScanSettingsControl.ValidatePrecursorResMz and ValidateProductResMz: orbitrap and FT-ICR only.</summary>
    private bool TryGetResolutionMz(TextBox textAt, FullScanMassAnalyzerType analyzerType, out double? resMz)
    {
        resMz = null;
        if (analyzerType != FullScanMassAnalyzerType.orbitrap && analyzerType != FullScanMassAnalyzerType.ft_icr)
            return true;
        if (!TryGetDecimal(TABS.FullScan, textAt, "At", TransitionFullScan.MIN_RES_MZ, TransitionFullScan.MAX_RES_MZ, out double value))
            return false;
        resMz = value;
        return true;
    }
}

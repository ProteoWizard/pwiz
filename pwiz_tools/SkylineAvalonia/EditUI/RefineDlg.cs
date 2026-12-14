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
using Avalonia.LogicalTree;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Controls.GroupComparison;
using pwiz.SkylineAvalonia.SettingsUI;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Refine > Advanced, as Skyline's RefineDlg with its Document, Results, Consistency and Group Comparison tabs:
/// the rules by which targets are removed from the document, or picked again. The Results tab shows only when the
/// document has results, and the Consistency tab, peak area CV and detection rules, only when it has two replicates
/// or more. The Group Comparison tab removes targets below adjusted p value and fold change cutoffs.
/// OK closes the dialog with the rules, as a <see cref="RefinementSettings"/>, when every field is valid;
/// Cancel gives null.
/// </summary>
internal sealed class RefineDlg : Window
{
    private const string REMOVE_LABEL_TYPE = "Remove label type:";
    private const string ADD_LABEL_TYPE = "Add label type:";
    private const string PRECURSORS = "Precursors";
    private const string PRODUCTS = "Products";

    private readonly SrmDocument _document;
    private readonly SrmSettings _settings;

    private readonly TabControl _tabs = new();

    // Document tab
    private readonly TextBox _minPeptides = new() { Width = 70 };
    private readonly CheckBox _removeRepeatedPeptides = new() { Content = "Remove repeated peptides" };
    private readonly CheckBox _removeDuplicatePeptides = new() { Content = "Remove duplicate peptides" };
    private readonly CheckBox _removeMissingLibrary = new() { Content = "Remove peptides missing library match" };
    private readonly TextBox _minTransitions = new() { Width = 70 };
    private readonly TextBlock _labelTypeLabel = new() { Text = REMOVE_LABEL_TYPE };
    private readonly ComboBox _labelType = new() { Width = 150 };
    private readonly CheckBox _addLabelType = new() { Content = "Add" };
    private readonly CheckBox _autoPeptides = new() { Content = "Peptides" };
    private readonly CheckBox _autoPrecursors = new() { Content = "Precursors" };
    private readonly CheckBox _autoTransitions = new() { Content = "Transitions" };

    // Results tab
    private readonly TextBox _minPeakFoundRatio = new() { Width = 70 };
    private readonly TextBox _maxPeakFoundRatio = new() { Width = 70 };
    private readonly TextBox _maxPepPeakRank = new() { Width = 70 };
    private readonly TextBox _maxPeakRank = new() { Width = 70 };
    private readonly CheckBox _preferLarger = new() { Content = "Prefer larger product ions", IsEnabled = false };
    private readonly CheckBox _maxPrecursorOnly = new() { Content = "Max precursor peak only" };
    private readonly RadioButton _removeMissing = new() { Content = "Remove nodes missing results", GroupName = "RefineMissing" };
    private readonly RadioButton _ignoreMissing = new() { Content = "Ignore nodes missing results", GroupName = "RefineMissing", IsChecked = true };
    private readonly TextBox _rtRegressionThreshold = new() { Width = 70 };
    private readonly TextBox _minDotProduct = new() { Width = 70, IsEnabled = false };
    private readonly TextBox _minIdotProduct = new() { Width = 70, IsEnabled = false };
    private readonly ComboBox _replicateUse = new() { Width = 100 };

    // Consistency tab
    private readonly TextBox _cvCutoff = new() { Width = 70 };
    private readonly ComboBox _normalizeTo = new() { Width = 200 };
    private readonly ComboBox _transitions = new() { Width = 100 };
    private readonly ComboBox _transitionType = new() { Width = 100 };
    private readonly TextBox _qValueCutoff = new() { Width = 70 };
    private readonly NumericUpDown _detections = new() { Width = 120, FormatString = "0", Increment = 1 };
    private readonly List<NormalizeOption> _normalizeOptions = new();

    // Group Comparison tab
    private readonly CheckedSettingsList<GroupComparisonDef> _groupComparisons = new(
        () => Settings.Default.GroupComparisonDefList,
        list => Settings.Default.GroupComparisonDefList = (GroupComparisonDefList)list);
    private readonly TextBox _pValue = new() { Width = 70 };
    private readonly TextBlock _pValueUnit = new() { Text = "-Log10", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _foldChange = new() { Width = 70 };
    private readonly TextBlock _foldChangeUnit = new() { Text = "Log2", VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _log = new() { Content = "Log", IsChecked = true };
    private readonly ComboBox _msLevelGroupComparison = new() { Width = 70 };

    public RefineDlg(SrmDocument document)
    {
        _document = document;
        _settings = document.Settings;
        Title = "Refine";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _labelType.ItemsSource = new[] { string.Empty, IsotopeLabelType.LIGHT_NAME }
            .Concat(_settings.PeptideSettings.Modifications.GetHeavyModifications().Select(mods => mods.LabelType.Name))
            .ToList();
        _labelType.SelectedIndex = 0;
        _addLabelType.IsCheckedChanged += (_, _) =>
            _labelTypeLabel.Text = _addLabelType.IsChecked == true ? ADD_LABEL_TYPE : REMOVE_LABEL_TYPE;
        _removeMissingLibrary.IsEnabled = _settings.PeptideSettings.Libraries.HasLibraries;

        _tabs.Items.Add(new TabItem { Header = "Document", Content = CreateDocumentTab() });
        if (_settings.HasResults)
        {
            _replicateUse.ItemsSource = new[] { "All", "Best" };
            _replicateUse.SelectedIndex = 0;
            _maxPeakRank.TextChanged += (_, _) =>
            {
                _preferLarger.IsEnabled = !string.IsNullOrEmpty(_maxPeakRank.Text);
                if (!_preferLarger.IsEnabled)
                    _preferLarger.IsChecked = false;
            };
            _minDotProduct.IsEnabled = _settings.PeptideSettings.Libraries.HasLibraries;
            _minIdotProduct.IsEnabled = _settings.TransitionSettings.FullScan.IsHighResPrecursor;
            _tabs.Items.Add(new TabItem { Header = "Results", Content = CreateResultsTab() });
        }
        if (_settings.HasResults && _settings.MeasuredResults.Chromatograms.Count >= 2)
            _tabs.Items.Add(new TabItem { Header = "Consistency", Content = CreateConsistencyTab() });
        _tabs.Items.Add(new TabItem { Header = "Group Comparison", Content = CreateGroupComparisonTab() });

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
        _tabs.Margin = new Thickness(8, 8, 8, 0);
        panel.Children.Add(_tabs);
        Content = panel;
        Opened += (_, _) => _minPeptides.Focus();
    }

    public string MinPeptides
    {
        get => _minPeptides.Text ?? string.Empty;
        set => _minPeptides.Text = value;
    }

    public string MinTransitions
    {
        get => _minTransitions.Text ?? string.Empty;
        set => _minTransitions.Text = value;
    }

    private Control CreateDocumentTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        panel.Children.Add(Field("Min peptides per protein:", _minPeptides));
        panel.Children.Add(_removeRepeatedPeptides);
        panel.Children.Add(_removeDuplicatePeptides);
        panel.Children.Add(_removeMissingLibrary);
        panel.Children.Add(Field("Min transitions per precursor:", _minTransitions));
        var labelTypeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        labelTypeRow.Children.Add(_labelType);
        labelTypeRow.Children.Add(_addLabelType);
        panel.Children.Add(Field(_labelTypeLabel, labelTypeRow));
        var autoRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        autoRow.Children.Add(_autoPeptides);
        autoRow.Children.Add(_autoPrecursors);
        autoRow.Children.Add(_autoTransitions);
        panel.Children.Add(Field("Auto-select all:", autoRow));
        return panel;
    }

    private Control CreateResultsTab()
    {
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        var ratios = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        ratios.Children.Add(Field("Min peak found ratio:", _minPeakFoundRatio));
        ratios.Children.Add(Field("Max peak found ratio:", _maxPeakFoundRatio));
        panel.Children.Add(ratios);
        panel.Children.Add(Field("Max peptide peak rank:", _maxPepPeakRank));
        panel.Children.Add(Field("Max transition peak rank:", _maxPeakRank));
        panel.Children.Add(_preferLarger);
        panel.Children.Add(_maxPrecursorOnly);
        panel.Children.Add(_removeMissing);
        panel.Children.Add(_ignoreMissing);
        panel.Children.Add(new TextBlock { Text = "Retention time outliers:" });
        panel.Children.Add(Field("Target r value for linear regression:", _rtRegressionThreshold));
        var correlation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        correlation.Children.Add(Field("Min dotp:", _minDotProduct));
        correlation.Children.Add(Field("Min idotp:", _minIdotProduct));
        panel.Children.Add(Field("Expected relative intensity correlation:", correlation));
        panel.Children.Add(Field("Replicate inclusion:", _replicateUse));
        return panel;
    }

    // As RefineDlg's constructor for the Consistency tab: Q values and detections only with a trained peak scoring
    // model; summed transitions all, best, or a count up to the most any precursor has; the transition types the
    // document has
    private Control CreateConsistencyTab()
    {
        _qValueCutoff.IsEnabled = _settings.PeptideSettings.Integration.PeakScoringModel.IsTrained;
        _detections.IsEnabled = _qValueCutoff.IsEnabled;
        _detections.Minimum = 1;
        _detections.Maximum = _settings.MeasuredResults.Chromatograms.Count;
        _detections.Value = 1;

        _normalizeOptions.Add(NormalizeOption.DEFAULT);
        _normalizeOptions.AddRange(NormalizeOption.AvailableNormalizeOptions(_document));
        _normalizeOptions.Add(NormalizeOption.NONE);
        _normalizeTo.ItemsSource = _normalizeOptions.Select(option => option.Caption).ToList();
        _normalizeTo.SelectedIndex = _normalizeOptions.Count - 1;

        var transitions = new List<string> { "all", "best" };
        int maxTransitions = _document.MoleculeTransitionGroups.Select(nodeGroup => nodeGroup.TransitionCount).DefaultIfEmpty().Max();
        for (int i = 1; i <= maxTransitions; i++)
            transitions.Add(i.ToString(CultureInfo.CurrentCulture));
        _transitions.ItemsSource = transitions;
        _transitions.SelectedIndex = 0;

        var transitionTypes = new List<string>();
        if (_document.MoleculeTransitions.Any(nodeTran => nodeTran.IsMs1))
            transitionTypes.Add(PRECURSORS);
        if (_document.MoleculeTransitions.Any(nodeTran => !nodeTran.IsMs1))
            transitionTypes.Add(PRODUCTS);
        _transitionType.ItemsSource = transitionTypes;
        _transitionType.SelectedIndex = transitionTypes.Count - 1;
        _transitionType.IsEnabled = transitionTypes.Count > 1;

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = "Peak Areas", FontWeight = Avalonia.Media.FontWeight.SemiBold });
        var cvRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        cvRow.Children.Add(_cvCutoff);
        cvRow.Children.Add(new TextBlock { Text = "%", VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(Field("CV cutoff:", cvRow));
        panel.Children.Add(Field("Normalize to:", _normalizeTo));
        var transitionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        transitionRow.Children.Add(Field("Summed transitions:", _transitions));
        transitionRow.Children.Add(Field("Transition type:", _transitionType));
        panel.Children.Add(transitionRow);
        panel.Children.Add(new TextBlock { Text = "Detection", FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
        panel.Children.Add(Field("Q value cutoff:", _qValueCutoff));
        var detectionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        detectionsRow.Children.Add(_detections);
        detectionsRow.Children.Add(new TextBlock { Text = "replicates", VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(Field("Detected in:", detectionsRow));
        return panel;
    }

    // As RefineDlg's constructor for the Group Comparison tab: the user's group comparisons with the document's
    // checked, and the MS levels the document's transitions have, the last of them chosen
    private Control CreateGroupComparisonTab()
    {
        _groupComparisons.LoadList(_document.Settings.DataSettings.GroupComparisonDefs);
        _groupComparisons.ListBox.Height = 140;
        var msLevels = new List<string>();
        if (_document.PeptideTransitions.Any(nodeTran => nodeTran.IsMs1))
            msLevels.Add("1");
        if (_document.PeptideTransitions.Any(nodeTran => !nodeTran.IsMs1))
            msLevels.Add("2");
        _msLevelGroupComparison.ItemsSource = msLevels;
        _msLevelGroupComparison.SelectedIndex = msLevels.Count - 1;
        _msLevelGroupComparison.IsEnabled = msLevels.Count != 1;
        _log.IsCheckedChanged += (_, _) => LogChanged();

        var editList = new Button { Content = "Edit List..." };
        editList.Click += (_, _) => _groupComparisons.EditList(this, (owner, groupComparisonDef, existing) =>
            new EditGroupComparisonDlg(_document, groupComparisonDef ?? GroupComparisonDef.EMPTY, existing)
                .ShowDialog<GroupComparisonDef?>(owner), Settings.Default.GroupComparisonDefList.CopyItem);

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        var listRow = new DockPanel();
        DockPanel.SetDock(editList, PanelDock.Right);
        editList.VerticalAlignment = VerticalAlignment.Top;
        editList.Margin = new Thickness(6, 0, 0, 0);
        listRow.Children.Add(editList);
        listRow.Children.Add(_groupComparisons.ListBox);
        panel.Children.Add(new TextBlock { Text = "Group comparisons:" });
        panel.Children.Add(listRow);
        var pValueRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        pValueRow.Children.Add(_pValue);
        pValueRow.Children.Add(_pValueUnit);
        panel.Children.Add(Field("Adjusted p value cutoff:", pValueRow));
        var foldChangeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foldChangeRow.Children.Add(_foldChange);
        foldChangeRow.Children.Add(_foldChangeUnit);
        panel.Children.Add(Field("Fold change cutoff:", foldChangeRow));
        panel.Children.Add(_log);
        panel.Children.Add(Field("MS level:", _msLevelGroupComparison));
        return panel;
    }

    // As RefineDlg.checkBoxLog_CheckedChanged: the cutoffs are converted to or from log2 fold change and -log10
    // p value, and the unit labels show only for logs
    private void LogChanged()
    {
        bool log = _log.IsChecked == true;
        ConvertLog(_foldChange, log, 2, false);
        ConvertLog(_pValue, log, 10, true);
        _foldChangeUnit.IsVisible = _pValueUnit.IsVisible = log;
    }

    // As VolcanoPlotPropertiesDlg.UpdateTextBoxAndLabel: a value that cannot be converted is cleared
    private static void ConvertLog(TextBox textBox, bool log, int logBase, bool negate)
    {
        var text = textBox.Text;
        textBox.Text = string.Empty;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value))
            return;
        if (log)
        {
            value = Math.Log(value, logBase);
            if (negate)
                value = -value;
        }
        else
        {
            if (negate)
                value = -value;
            value = Math.Pow(logBase, value);
        }
        if (!double.IsNaN(value) && !double.IsInfinity(value))
            textBox.Text = value.ToString("0.######", CultureInfo.CurrentCulture);
    }

    // As RefineDlg.GetTransitionFromIdx: the last choice is all transitions, a count from 2 up is that many of
    // the best, and best or 1 is the best one
    private AreaCVTransitions GetTransitions(out int? countTransitions)
    {
        countTransitions = null;
        int index = _transitions.SelectedIndex;
        if (index <= 0 || index == _transitions.ItemCount - 1)
            return AreaCVTransitions.all;
        if (index > 2)
        {
            countTransitions = index - 1;
            return AreaCVTransitions.count;
        }
        return AreaCVTransitions.best;
    }

    private static Control Field(string label, Control control)
    {
        return Field(new TextBlock { Text = label }, control);
    }

    private static Control Field(TextBlock label, Control control)
    {
        var field = new StackPanel { Spacing = 2 };
        field.Children.Add(label);
        control.HorizontalAlignment = HorizontalAlignment.Left;
        field.Children.Add(control);
        return field;
    }

    /// <summary>As RefineDlg.OkDialog.</summary>
    public void OkDialog()
    {
        if (!TryGetOptionalInteger(_minPeptides, "Min peptides per protein", 0, 10, out int? minPeptidesPerProtein))
            return;
        if (!TryGetOptionalInteger(_minTransitions, "Min transitions per precursor", 0, 100, out int? minTransitionsPerPrecursor))
            return;

        IsotopeLabelType? refineLabelType = null;
        if (_labelType.SelectedItem is string typeName && !string.IsNullOrEmpty(typeName))
            refineLabelType = _settings.PeptideSettings.Modifications.GetModificationsByName(typeName).LabelType;
        bool addLabelType = _addLabelType.IsChecked == true;
        // If adding, make sure there is something to add
        if (addLabelType && refineLabelType != null && !CanAddLabelType(refineLabelType))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture,
                "The label type '{0}' cannot be added. There are no modifications for this type.", refineLabelType.Name), _labelType);
            return;
        }

        if (!TryGetOptionalDecimal(_minPeakFoundRatio, "Min peak found ratio", 0, 1, out double? minPeakFoundRatio))
            return;
        if (!TryGetOptionalDecimal(_maxPeakFoundRatio, "Max peak found ratio", 0, 1, out double? maxPeakFoundRatio))
            return;
        if (minPeakFoundRatio.HasValue && maxPeakFoundRatio.HasValue && minPeakFoundRatio.Value > maxPeakFoundRatio.Value)
        {
            ShowError("Max peak found ratio must be less than min peak found ratio.", _maxPeakFoundRatio);
            return;
        }
        if (!TryGetOptionalInteger(_maxPepPeakRank, "Max peptide peak rank", 1, 20, out int? maxPepPeakRank))
            return;
        if (!TryGetOptionalInteger(_maxPeakRank, "Max transition peak rank", 1, 20, out int? maxPeakRank))
            return;
        if (!TryGetOptionalDecimal(_rtRegressionThreshold, "Target r value for linear regression", 0, 1, out double? rtRegressionThreshold))
            return;
        if (!TryGetOptionalDecimal(_minDotProduct, "Min dotp", 0, 1, out double? dotProductThreshold))
            return;
        if (!TryGetOptionalDecimal(_minIdotProduct, "Min idotp", 0, 1, out double? idotProductThreshold))
            return;
        if (!TryGetOptionalDecimal(_cvCutoff, "CV cutoff", 0, double.MaxValue, out double? cvCutoff))
            return;
        if (!TryGetOptionalDecimal(_qValueCutoff, "Q value cutoff", 0, 1, out double? qValueCutoff))
            return;
        int? minimumDetections = _detections.IsEnabled && _detections.Value.HasValue ? (int)_detections.Value.Value : null;
        var normalizeOption = _normalizeTo.SelectedIndex >= 0 ? _normalizeOptions[_normalizeTo.SelectedIndex] : NormalizeOption.NONE;
        var transitions = GetTransitions(out int? countTransitions);
        var msLevel = Equals(_transitionType.SelectedItem, PRECURSORS)
            ? AreaCVMsLevel.precursors
            : AreaCVMsLevel.products;

        bool logCutoffs = _log.IsChecked == true;
        if (!TryGetOptionalDecimal(_pValue, "Adjusted p value cutoff", 0, logCutoffs ? double.MaxValue : 1, out double? adjustedPValueCutoff))
            return;
        if (logCutoffs && adjustedPValueCutoff.HasValue)
            adjustedPValueCutoff = Math.Pow(10, -adjustedPValueCutoff.Value);
        if (!TryGetOptionalDecimal(_foldChange, "Fold change cutoff", logCutoffs ? double.MinValue : 0, double.MaxValue, out double? foldChangeCutoff))
            return;
        if (foldChangeCutoff.HasValue)
            foldChangeCutoff = Math.Abs(logCutoffs ? foldChangeCutoff.Value : Math.Log(foldChangeCutoff.Value, 2));
        int? msLevelGroupComparison = null;
        if ((adjustedPValueCutoff.HasValue || foldChangeCutoff.HasValue) && _msLevelGroupComparison.SelectedItem is string msLevelText)
            msLevelGroupComparison = int.Parse(msLevelText, CultureInfo.InvariantCulture);

        Close(new RefinementSettings
        {
            MinPeptidesPerProtein = minPeptidesPerProtein,
            RemoveRepeatedPeptides = _removeRepeatedPeptides.IsChecked == true,
            RemoveDuplicatePeptides = _removeDuplicatePeptides.IsChecked == true,
            RemoveMissingLibrary = _removeMissingLibrary.IsChecked == true,
            MinTransitionsPepPrecursor = minTransitionsPerPrecursor,
            RefineLabelType = refineLabelType,
            AddLabelType = addLabelType,
            MinPeakFoundRatio = minPeakFoundRatio,
            MaxPeakFoundRatio = maxPeakFoundRatio,
            MaxPepPeakRank = maxPepPeakRank,
            MaxPrecursorPeakOnly = _maxPrecursorOnly.IsChecked == true,
            MaxPeakRank = maxPeakRank,
            PreferLargeIons = _preferLarger.IsChecked == true,
            RemoveMissingResults = _removeMissing.IsChecked == true,
            RTRegressionThreshold = rtRegressionThreshold,
            DotProductThreshold = dotProductThreshold,
            IdotProductThreshold = idotProductThreshold,
            UseBestResult = _replicateUse.SelectedIndex > 0,
            AutoPickChildrenAll = (_autoPeptides.IsChecked == true ? PickLevel.peptides : 0) |
                                  (_autoPrecursors.IsChecked == true ? PickLevel.precursors : 0) |
                                  (_autoTransitions.IsChecked == true ? PickLevel.transitions : 0),
            CVCutoff = cvCutoff,
            QValueCutoff = qValueCutoff,
            MinimumDetections = minimumDetections,
            NormalizationMethod = normalizeOption,
            Transitions = transitions,
            CountTransitions = countTransitions,
            MSLevel = msLevel,
            AdjustedPValueCutoff = adjustedPValueCutoff,
            FoldChangeCutoff = foldChangeCutoff,
            MSLevelGroupComparison = msLevelGroupComparison,
            GroupComparisonDefs = _groupComparisons.Chosen.ToList(),
        });
    }

    private bool CanAddLabelType(IsotopeLabelType labelType)
    {
        if (_settings.TryGetPrecursorCalc(labelType, null) != null)
            return true;

        return _document.Molecules.Any(nodePep => _settings.TryGetPrecursorCalc(labelType, nodePep.ExplicitMods) != null);
    }

    /// <summary>As MessageBoxHelper.ValidateNumberTextBox for a field that may be left empty, which gives null.</summary>
    private bool TryGetOptionalInteger(TextBox textBox, string name, int min, int max, out int? value)
    {
        value = null;
        if (string.IsNullOrEmpty(textBox.Text))
            return true;
        if (!int.TryParse(textBox.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out int number))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must contain an integer.", name), textBox);
            return false;
        }
        if (!IsInRange(textBox, name, number, min, max))
            return false;
        value = number;
        return true;
    }

    /// <summary>As MessageBoxHelper.ValidateDecimalTextBox for a field that may be left empty, which gives null.</summary>
    private bool TryGetOptionalDecimal(TextBox textBox, string name, double min, double max, out double? value)
    {
        value = null;
        if (string.IsNullOrEmpty(textBox.Text))
            return true;
        if (!double.TryParse(textBox.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out double number))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name), textBox);
            return false;
        }
        if (!IsInRange(textBox, name, number, min, max))
            return false;
        value = number;
        return true;
    }

    private bool IsInRange(TextBox textBox, string name, double value, double min, double max)
    {
        if (value < min)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, min), textBox);
            return false;
        }
        if (value > max)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max), textBox);
            return false;
        }
        return true;
    }

    private void ShowError(string message, Control control)
    {
        foreach (var page in control.GetLogicalAncestors().OfType<TabItem>())
            page.IsSelected = true;
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}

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
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.SkylineAvalonia.Controls.GroupComparison;

/// <summary>
/// Defines a group comparison, as Skyline's EditGroupComparisonDlg (Edit Group Comparison): its name, the
/// replicate annotation whose values are the groups, the control group and the group compared to it, the
/// annotation that identifies technical replicates, the normalization method, the confidence level, the MS
/// level and the scope, and, under Advanced, the summary method, zero for missing peaks and a q-value
/// cutoff. Each choice changes the definition at once, and the choices offered follow it, as WinForms'
/// UpdateSettings does. Closing with OK gives the definition; Cancel gives null.
/// Shown by a group comparison grid's Settings button, it edits the document's group comparison in place,
/// as WinForms' EditGroupComparisonDlg(FoldChangeBindingSource) does: without the name or the buttons, each
/// choice is a change of the document, which the grid shows at once, and a change of the document from
/// elsewhere shows in the dialog.
/// </summary>
internal sealed class EditGroupComparisonDlg : Window
{
    private readonly GroupComparisonDef _originalGroupComparisonDef;
    private readonly IReadOnlyList<GroupComparisonDef> _existingGroupComparisons;
    // The window whose document each choice changes, or null for a dialog that gives the definition on OK
    private readonly ISkylineDocumentWindow? _documentWindow;
    private SrmDocument _document;
    private GroupComparisonDef _groupComparisonDef;
    private bool _inChangeSettings;

    private readonly StackPanel _namePanel = new() { Spacing = 3 };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBox _name = new() { MinWidth = 300 };
    private readonly ComboBox _controlAnnotation = new() { MinWidth = 300 };
    private readonly ComboBox _controlValue = new() { MinWidth = 300 };
    private readonly ComboBox _caseValue = new() { MinWidth = 300 };
    private readonly ComboBox _identityAnnotation = new() { MinWidth = 300 };
    private readonly ComboBox _normalizationMethod = new() { MinWidth = 300 };
    private readonly TextBox _confidenceLevel = new() { Width = 80 };
    private readonly ComboBox _msLevel = new() { MinWidth = 120 };
    private readonly RadioButton _scopeProtein = new() { Content = "Protein", GroupName = "Scope" };
    private readonly RadioButton _scopePeptide = new() { Content = "Peptide", GroupName = "Scope" };
    private readonly Button _advanced = new() { Content = "Advanced >>" };
    private readonly StackPanel _advancedPanel = new() { Spacing = 3, IsVisible = false };
    private readonly ComboBox _summaryMethod = new() { MinWidth = 300 };
    private readonly CheckBox _useZeroForMissingPeaks = new() { Content = "Use zero for missing peaks" };
    private readonly TextBox _qValueCutoff = new() { Name = "tbxQValueCutoff", Width = 80 };

    /// <param name="document">The document whose replicates' annotations the groups are chosen from.</param>
    /// <param name="groupComparisonDef">The definition to edit, GroupComparisonDef.EMPTY for a new one.</param>
    /// <param name="existingGroupComparisons">The definitions there are, whose names a new one must not repeat.</param>
    public EditGroupComparisonDlg(SrmDocument document, GroupComparisonDef groupComparisonDef,
                                  IEnumerable<GroupComparisonDef> existingGroupComparisons)
        : this(document, groupComparisonDef, existingGroupComparisons, null)
    {
    }

    /// <summary>Edits the document's group comparison named <paramref name="groupComparisonName"/> in place.</summary>
    /// <param name="documentWindow">The window whose document each choice changes.</param>
    /// <param name="document">The window's document.</param>
    /// <param name="groupComparisonName">The name of the group comparison to edit.</param>
    public EditGroupComparisonDlg(ISkylineDocumentWindow documentWindow, SrmDocument document, string groupComparisonName)
        : this(document, FindGroupComparisonDef(document, groupComparisonName) ?? GroupComparisonDef.EMPTY.ChangeName(groupComparisonName),
               Array.Empty<GroupComparisonDef>(), documentWindow)
    {
        Title = TextUtil.ColonSeparate(Title, groupComparisonName);
        _namePanel.IsVisible = false;
        _buttons.IsVisible = false;
    }

    private EditGroupComparisonDlg(SrmDocument document, GroupComparisonDef groupComparisonDef,
                                   IEnumerable<GroupComparisonDef> existingGroupComparisons, ISkylineDocumentWindow? documentWindow)
    {
        _document = document;
        _documentWindow = documentWindow;
        _originalGroupComparisonDef = groupComparisonDef;
        _groupComparisonDef = groupComparisonDef;
        _existingGroupComparisons = existingGroupComparisons.ToList();
        Title = "Edit Group Comparison";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _name.Text = groupComparisonDef.Name ?? string.Empty;

        _controlAnnotation.SelectionChanged += (_, _) => ChangeDef(def => def.ChangeControlReplicateValue(_controlAnnotation.SelectedItem as ReplicateValue));
        _controlValue.SelectionChanged += (_, _) => ChangeDef(def =>
        {
            def = def.ChangeControlValue(SerializeGroupIdentifier(_controlValue.SelectedItem as GroupIdentifier?));
            return Equals(def.ControlValue, def.CaseValue) ? def.ChangeCaseValue(string.Empty) : def;
        });
        _caseValue.SelectionChanged += (_, _) => ChangeDef(def => def.ChangeCaseValue(SerializeGroupIdentifier(_caseValue.SelectedItem as GroupIdentifier?)));
        _identityAnnotation.SelectionChanged += (_, _) => ChangeDef(def =>
        {
            var identityAnnotation = _identityAnnotation.SelectedItem as ReplicateValue;
            return def.ChangeIdentityReplicateValue(identityAnnotation).ChangeAverageTechnicalReplicates(identityAnnotation != null);
        });
        _normalizationMethod.SelectionChanged += (_, _) => ChangeDef(def => def.ChangeNormalizeOption(NormalizeOption));
        _confidenceLevel.TextChanged += (_, _) =>
        {
            if (TryParseDecimal(_confidenceLevel.Text, 0, 100, out double confidenceLevel))
                ChangeDef(def => def.ChangeConfidenceLevelTimes100(confidenceLevel));
        };
        _msLevel.SelectionChanged += (_, _) =>
        {
            if (_msLevel.SelectedItem is MsLevelOption msLevel)
                ChangeDef(def => def.ChangeMsLevel(msLevel));
        };
        _scopeProtein.IsCheckedChanged += (_, _) => ChangeDef(def => def.ChangePerProtein(_scopeProtein.IsChecked == true));
        _summaryMethod.SelectionChanged += (_, _) =>
            ChangeDef(def => def.ChangeSummarizationMethod(_summaryMethod.SelectedItem as SummarizationMethod ?? SummarizationMethod.DEFAULT));
        _useZeroForMissingPeaks.IsCheckedChanged += (_, _) => ChangeDef(def => def.ChangeUseZeroForMissingPeaks(_useZeroForMissingPeaks.IsChecked == true));
        _qValueCutoff.TextChanged += (_, _) =>
        {
            var text = _qValueCutoff.Text?.Trim() ?? string.Empty;
            if (text.Length == 0)
                ChangeDef(def => def.ChangeQValueCutoff(null));
            else if (TryParseDecimal(text, 0, 1, out double qValueCutoff))
                ChangeDef(def => def.ChangeQValueCutoff(qValueCutoff));
        };
        _advanced.Click += (_, _) => ShowAdvanced(true);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        _buttons.Children.Add(ok);
        _buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(10), Spacing = 3 };
        void AddField(StackPanel parent, string label, Control control)
        {
            parent.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 5, 0, 0) });
            control.HorizontalAlignment = HorizontalAlignment.Left;
            parent.Children.Add(control);
        }
        AddField(_namePanel, "Name:", _name);
        panel.Children.Add(_namePanel);
        AddField(panel, "Control group annotation:", _controlAnnotation);
        AddField(panel, "Control group value:", _controlValue);
        AddField(panel, "Value to compare against:", _caseValue);
        AddField(panel, "Identity annotation (for technical replicates):", _identityAnnotation);
        AddField(panel, "Normalization method:", _normalizationMethod);
        var confidence = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        confidence.Children.Add(_confidenceLevel);
        confidence.Children.Add(new TextBlock { Text = "%", VerticalAlignment = VerticalAlignment.Center });
        var confidenceAndLevel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 40 };
        var confidencePanel = new StackPanel { Spacing = 3 };
        AddField(confidencePanel, "Confidence level:", confidence);
        var msLevelPanel = new StackPanel { Spacing = 3 };
        AddField(msLevelPanel, "MS level:", _msLevel);
        confidenceAndLevel.Children.Add(confidencePanel);
        confidenceAndLevel.Children.Add(msLevelPanel);
        panel.Children.Add(confidenceAndLevel);
        panel.Children.Add(new TextBlock { Text = "Scope", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
        var scope = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        scope.Children.Add(_scopePeptide);
        scope.Children.Add(_scopeProtein);
        panel.Children.Add(scope);
        _advanced.HorizontalAlignment = HorizontalAlignment.Left;
        _advanced.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(_advanced);
        AddField(_advancedPanel, "Summary method:", _summaryMethod);
        _advancedPanel.Children.Add(_useZeroForMissingPeaks);
        _advancedPanel.Children.Add(new TextBlock { Text = "Q-value cutoff", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
        _advancedPanel.Children.Add(new TextBlock { Text = "Treat peaks with Detection Q-Value greater than cutoff as missing.", TextWrapping = TextWrapping.Wrap });
        _qValueCutoff.HorizontalAlignment = HorizontalAlignment.Left;
        _advancedPanel.Children.Add(_qValueCutoff);
        panel.Children.Add(_advancedPanel);
        panel.Children.Add(_buttons);
        Content = panel;

        OnModelChanged();
    }

    /// <summary>The definition as chosen, named as the Name box says, as EditGroupComparisonDlg.GroupComparisonDef.</summary>
    public GroupComparisonDef GroupComparisonDef
    {
        get => _groupComparisonDef.ChangeName(_name.Text ?? string.Empty);
        set
        {
            _groupComparisonDef = value.ChangeName(_name.Text ?? string.Empty);
            OnModelChanged();
        }
    }

    public string GroupComparisonName => _name.Text ?? string.Empty;

    public NormalizeOption NormalizeOption =>
        (_normalizationMethod.SelectedItem as NormalizationItem)?.NormalizeOption ?? NormalizeOption.NONE;

    /// <summary>
    /// Shows the window's document as it is now, for a dialog that edits the document's group comparison in
    /// place: its group comparison, and the choices the document leaves. Closes when the document no longer
    /// has the group comparison.
    /// </summary>
    public void ShowDocument(SrmDocument document)
    {
        if (_documentWindow == null || ReferenceEquals(document, _document))
            return;
        _document = document;
        var def = FindGroupComparisonDef(document, _originalGroupComparisonDef.Name);
        if (def == null)
        {
            Close();
            return;
        }
        _groupComparisonDef = def;
        OnModelChanged();
    }

    private static GroupComparisonDef? FindGroupComparisonDef(SrmDocument document, string? name) =>
        document.Settings.DataSettings.GroupComparisonDefs.FirstOrDefault(def => def.Name == name);

    private void ChangeDef(Func<GroupComparisonDef, GroupComparisonDef> change)
    {
        if (_inChangeSettings)
            return;
        var def = change(_groupComparisonDef);
        if (Equals(def, _groupComparisonDef))
            return;
        _groupComparisonDef = def;
        OnModelChanged();
        if (_documentWindow != null)
            ChangeDocument(_documentWindow, def);
    }

    /// <summary>As EditGroupComparisonDlg.ChangeGroupComparisonDef, pushing the change to the document.</summary>
    private void ChangeDocument(ISkylineDocumentWindow documentWindow, GroupComparisonDef def)
    {
        string? name = _originalGroupComparisonDef.Name;
        documentWindow.ModifyDocument("Change Group Comparison",
            doc => GroupComparisonModel.ApplyChangesToDocument(doc, name, def), AuditLogEntry.SettingsLogFunction);
        Settings.Default.GroupComparisonDefList = Settings.Default.GroupComparisonDefList.ChangeAdd(def);
    }

    private void OnModelChanged()
    {
        if (_inChangeSettings)
            return;
        _inChangeSettings = true;
        try
        {
            UpdateSettings();
        }
        finally
        {
            _inChangeSettings = false;
        }
    }

    /// <summary>As EditGroupComparisonDlg.UpdateSettings: the choices the definition leaves, and its values among them.</summary>
    private void UpdateSettings()
    {
        var srmSettings = _document.Settings;
        var def = _groupComparisonDef;
        var controlReplicateValue = def.GetControlReplicateValue(srmSettings);
        var availableReplicateValues = ReplicateValue.GetGroupableReplicateValues(_document).ToList();
        ReplaceComboItems(_controlAnnotation, availableReplicateValues.Cast<object?>(), controlReplicateValue);
        var controlValues = ListControlValues();
        var controlGroupIdentifier = def.GetControlGroupIdentifier(controlReplicateValue);
        ReplaceComboItems(_controlValue, controlValues.Cast<object?>(), controlGroupIdentifier);
        var caseValues = controlValues.Except(new[] { controlGroupIdentifier }).Prepend(GroupIdentifier.EMPTY).Distinct().ToList();
        ReplaceComboItems(_caseValue, caseValues.Cast<object?>(), def.GetCaseGroupIdentifier(controlReplicateValue) ?? GroupIdentifier.EMPTY);
        ReplaceComboItems(_identityAnnotation, availableReplicateValues.Cast<object?>().Prepend(null), def.GetIdentityReplicateValue(srmSettings));
        ReplaceComboItems(_normalizationMethod, ListNormalizeOptions(), MakeNormalizationItem(def.NormalizationMethod));
        ReplaceComboItems(_summaryMethod, SummarizationMethod.ListSummarizationMethods().Cast<object?>(), def.SummarizationMethod);
        _confidenceLevel.Text = def.ConfidenceLevelTimes100.ToString(CultureInfo.CurrentCulture);
        ReplaceComboItems(_msLevel, MsLevelOption.AllOptions.Cast<object?>(), def.MsLevel);
        _scopeProtein.IsChecked = def.PerProtein;
        _scopePeptide.IsChecked = !def.PerProtein;
        _useZeroForMissingPeaks.IsChecked = def.UseZeroForMissingPeaks;
        _qValueCutoff.Text = def.QValueCutoff?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        if (def.QValueCutoff.HasValue || !Equals(def.SummarizationMethod, SummarizationMethod.AVERAGING) || def.UseZeroForMissingPeaks)
            ShowAdvanced(true);
    }

    private IEnumerable<object?> ListNormalizeOptions()
    {
        var options = NormalizationMethod.ListNormalizationMethods(_document).Select(NormalizeOption.FromNormalizationMethod);
        if (_document.Settings.PeptideSettings.Quantification.RegressionFit != null &&
            CalibrationCurveFitter.AnyBatchNames(_document.Settings))
        {
            options = options.Prepend(NormalizeOption.CALIBRATED);
        }
        return options.Prepend(NormalizeOption.DEFAULT).Select(MakeNormalizationItem);
    }

    /// <summary>As EditGroupComparisonDlg.ListControlValues: the values of the control annotation among the replicates.</summary>
    private GroupIdentifier[] ListControlValues()
    {
        var settings = _document.Settings;
        var replicateValue = _groupComparisonDef.GetControlReplicateValue(settings);
        if (replicateValue == null || !settings.HasResults)
            return Array.Empty<GroupIdentifier>();
        var annotationCalculator = new AnnotationCalculator(_document);
        return settings.MeasuredResults.Chromatograms
            .Select(chromatogram => GroupIdentifier.MakeGroupIdentifier(replicateValue.GetValue(annotationCalculator, chromatogram)))
            .Distinct().OrderBy(id => id).ToArray();
    }

    private string? SerializeGroupIdentifier(GroupIdentifier? groupIdentifier) =>
        (_controlAnnotation.SelectedItem as ReplicateValue)?.Serialize(groupIdentifier);

    /// <summary>As EditGroupComparisonDlg.ReplaceComboItems: a null item is shown as an empty one.</summary>
    private static void ReplaceComboItems(ComboBox comboBox, IEnumerable<object?> items, object? selectedItem)
    {
        var itemObjects = items.Select(item => item ?? string.Empty).ToList();
        var selectedObject = selectedItem ?? string.Empty;
        int newSelectedIndex = itemObjects.IndexOf(selectedObject);
        var current = comboBox.ItemsSource as IList<object>;
        if (current != null && newSelectedIndex == comboBox.SelectedIndex && itemObjects.SequenceEqual(current))
            return;
        comboBox.ItemsSource = itemObjects;
        comboBox.SelectedIndex = newSelectedIndex;
    }

    private void ShowAdvanced(bool show)
    {
        _advancedPanel.IsVisible = show;
        _advanced.IsVisible = !show;
    }

    private NormalizationItem MakeNormalizationItem(NormalizeOption normalizeOption) =>
        new(normalizeOption, GetNormalizeOptionText(normalizeOption));

    /// <summary>As EditGroupComparisonDlg.GetNormalizeOptionText: Default names the document's normalization method.</summary>
    private string GetNormalizeOptionText(NormalizeOption normalizeOption)
    {
        var settings = _document.Settings;
        if (Equals(normalizeOption, NormalizeOption.DEFAULT))
        {
            return string.Format(QuantificationStrings.SkylineWindow_MakeNormalizeToMenuItem_Default___0__,
                settings.PeptideSettings.Quantification.NormalizationMethod);
        }
        if (Equals(normalizeOption, NormalizeOption.CALIBRATED))
            return CalibrationCurveFitter.AnyBatchNames(settings) ? "Batch Calibration Curve" : QuantificationStrings.Calibration_Curve;
        return normalizeOption.ToString();
    }

    /// <summary>As EditGroupComparisonDlg.OkDialog, with its messages.</summary>
    private void OkDialog()
    {
        var name = _name.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            ShowError("Name cannot be empty.", _name);
            return;
        }
        if (name != _originalGroupComparisonDef.Name && _existingGroupComparisons.Any(comparison => comparison.Name == name))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "There is already a group comparison named {0}.", name), _name);
            return;
        }
        if (!TryParseDecimal(_confidenceLevel.Text, 0, 100, out _))
        {
            ShowError("Confidence level must be a decimal value between 0 and 100.", _confidenceLevel);
            return;
        }
        _name.Text = name;
        Close(GroupComparisonDef);
    }

    private static bool TryParseDecimal(string? text, double min, double max, out double value) =>
        double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value) && value >= min && value <= max;

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }

    /// <summary>A normalization choice, shown by its text, as EditGroupComparisonDlg.NormalizationItem.</summary>
    private sealed class NormalizationItem
    {
        public NormalizationItem(NormalizeOption normalizeOption, string text)
        {
            NormalizeOption = normalizeOption;
            Text = text;
        }

        public NormalizeOption NormalizeOption { get; }
        public string Text { get; }

        public override string ToString() => Text;

        public override bool Equals(object? obj) => obj is NormalizationItem other && Equals(NormalizeOption, other.NormalizeOption);

        public override int GetHashCode() => NormalizeOption.GetHashCode();
    }
}

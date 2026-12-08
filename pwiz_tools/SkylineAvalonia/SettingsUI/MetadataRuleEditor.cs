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

using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings.MetadataExtraction;
using pwiz.Skyline.Model.ElementLocators.ExportAnnotations;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edits one rule of a result file rule set, as Skyline's MetadataRuleEditor (Rule Editor): the property
/// of a result file whose text is matched, the regular expression it is matched with, what the match is
/// replaced with, and the property the result goes into. The preview shows what the rule makes of each of
/// the document's result files. Closing with OK gives the rule; Cancel gives null.
/// </summary>
internal sealed class MetadataRuleEditor : Window
{
    private readonly SkylineDataSchema _dataSchema;
    private readonly MetadataExtractor _metadataExtractor;

    private readonly ComboBox _source = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _pattern = new();
    private readonly TextBox _replacement = new();
    private readonly ComboBox _target = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextGrid _preview = new() { MinHeight = 160 };
    private readonly IBrush? _patternBackground;

    public MetadataRuleEditor(SrmDocument document)
    {
        Title = "Rule Editor";
        Width = 560;
        Height = 520;
        MinWidth = 400;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _dataSchema = SkylineDataSchema.MemoryDataSchema(document, SkylineDataSchema.GetLocalizedSchemaLocalizer());
        _metadataExtractor = new MetadataExtractor(_dataSchema, typeof(ResultFile));
        _source.ItemsSource = _metadataExtractor.GetSourceColumns().ToList();
        _target.ItemsSource = _metadataExtractor.GetTargetColumns().ToList();
        SelectItem(_source, PropertyPath.Root.Property(nameof(ResultFile.FileName)));
        _patternBackground = _pattern.Background;

        _source.SelectionChanged += (_, _) => UpdateRows();
        _target.SelectionChanged += (_, _) => UpdateRows();
        _pattern.TextChanged += (_, _) => UpdateRows();
        _replacement.TextChanged += (_, _) => UpdateRows();

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Source value:" });
        fields.Children.Add(_source);
        fields.Children.Add(new TextBlock { Text = "Pattern (regular expression):", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_pattern);
        fields.Children.Add(new TextBlock { Text = "Replacement:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_replacement);
        fields.Children.Add(new TextBlock { Text = "Target:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_target);
        fields.Children.Add(new TextBlock { Text = "Preview:", Margin = new Thickness(0, 6, 0, 0) });

        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(fields, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(fields);
        panel.Children.Add(buttons);
        panel.Children.Add(_preview);
        Content = panel;

        UpdateRows();
    }

    /// <summary>The rule as the controls show it, as MetadataRuleEditor.MetadataRule.</summary>
    public MetadataRule MetadataRule
    {
        get
        {
            var rule = new MetadataRule();
            if (_source.SelectedItem is TextColumnWrapper source)
                rule = rule.ChangeSource(source.PropertyPath);
            if (!string.IsNullOrEmpty(_pattern.Text))
                rule = rule.ChangePattern(_pattern.Text);
            if (!string.IsNullOrEmpty(_replacement.Text))
                rule = rule.ChangeReplacement(_replacement.Text);
            if (_target.SelectedItem is TextColumnWrapper target)
                rule = rule.ChangeTarget(target.PropertyPath);
            return rule;
        }
        set
        {
            SelectItem(_source, value.Source);
            _pattern.Text = value.Pattern;
            _replacement.Text = value.Replacement;
            SelectItem(_target, value.Target);
        }
    }

    private static void SelectItem(ComboBox combo, PropertyPath? propertyPath)
    {
        var items = (IReadOnlyList<TextColumnWrapper>)combo.ItemsSource!;
        combo.SelectedIndex = propertyPath == null || propertyPath.IsRoot
            ? -1
            : items.ToList().FindIndex(item => Equals(item.PropertyPath, propertyPath));
    }

    /// <summary>
    /// As MetadataRuleEditor.UpdateRows: the pattern shown red when it is no regular expression, and the
    /// preview's columns as GetDefaultViewInfo chooses them, the ones that would say nothing new left out.
    /// </summary>
    private void UpdateRows()
    {
        var errors = new List<CommonException<MetadataExtractor.StepError>>();
        var step = _metadataExtractor.ResolveStep(MetadataRule, errors);
        bool regexError = errors.Any(error => error.ExceptionDetail.Property == nameof(MetadataRule.Pattern));
        _pattern.Background = regexError ? Brushes.Red : _patternBackground;

        var results = _dataSchema.ResultFileList.Values
            .Select(resultFile => (ResultFile: resultFile, Result: _metadataExtractor.ApplyStep(resultFile, step)))
            .ToList();
        var columns = new List<(string Header, Func<MetadataStepResult, string?> Value)>();
        if (step.Source != null)
            columns.Add((step.Source.DisplayName, result => result.Source));
        if (results.Any(row => row.Result is { Match: false }))
            columns.Add(("Match", result => result.Match.ToString()));
        if (results.Any(row => ShowMatchedValueColumn(row.Result)))
            columns.Add(("Matched Value", result => result.MatchedValue));
        if (results.Any(row => ShowReplacedValueColumn(row.Result)))
            columns.Add(("Replaced Value", result => result.ErrorText ?? result.ReplacedValue));
        if (step.Target != null)
            columns.Add((step.Target.DisplayName, result => Convert.ToString(result.TargetValue)));

        var headers = new List<string> { "Result File" };
        headers.AddRange(columns.Select(column => column.Header));
        _preview.SetRows(headers, results.Select(row =>
        {
            var cells = new List<string> { row.ResultFile.FileName };
            cells.AddRange(columns.Select(column => row.Result == null ? string.Empty : column.Value(row.Result) ?? string.Empty));
            return (IReadOnlyList<string>)cells;
        }));
    }

    private static bool ShowMatchedValueColumn(MetadataStepResult? result)
    {
        if (result is not { Match: true } || result.MatchedValue == result.Source)
            return false;
        return !(result.ReplacedValue == result.MatchedValue && result.MatchedValue == Convert.ToString(result.TargetValue));
    }

    private static bool ShowReplacedValueColumn(MetadataStepResult? result)
    {
        if (!ShowMatchedValueColumn(result))
            return false;
        if (!string.IsNullOrEmpty(result!.ErrorText))
            return true;
        return result.MatchedValue != result.ReplacedValue && result.ReplacedValue != Convert.ToString(result.TargetValue);
    }

    /// <summary>As MetadataRuleEditor.OkDialog, with its messages.</summary>
    private void OkDialog()
    {
        if (_source.SelectedItem is not TextColumnWrapper)
        {
            ShowError("Source value cannot be empty.", _source);
            return;
        }
        if (!string.IsNullOrEmpty(_pattern.Text))
        {
            try
            {
                _ = new Regex(_pattern.Text);
            }
            catch (ArgumentException)
            {
                ShowError(string.Format("The text '{0}' must either be a valid regular expression or blank", _pattern.Text), _pattern);
                return;
            }
        }
        if (_target.SelectedItem is not TextColumnWrapper)
        {
            ShowError("Target cannot be empty.", _target);
            return;
        }
        Close(MetadataRule);
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}

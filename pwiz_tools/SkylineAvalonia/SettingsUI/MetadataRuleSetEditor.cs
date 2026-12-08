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
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings.MetadataExtraction;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edits a result file rule set, as Skyline's MetadataRuleSetEditor (Rule Set Editor): its name, and its
/// rules in a grid of Source, Pattern, Replacement and Target, typed into there or edited one at a time in
/// the <see cref="MetadataRuleEditor"/> that the "..." button opens for the rule of the current cell, or
/// for a new rule when the current cell is in the new row. The preview shows the values the rules give
/// each of the document's result files. Closing with OK gives the rule set; Cancel gives null.
/// </summary>
internal sealed class MetadataRuleSetEditor : Window
{
    private const int COLUMN_SOURCE = 0;
    private const int COLUMN_PATTERN = 1;
    private const int COLUMN_REPLACEMENT = 2;
    private const int COLUMN_TARGET = 3;

    private readonly SrmDocument _document;
    private readonly SkylineDataSchema _dataSchema;
    private readonly MetadataExtractor _metadataExtractor;
    private readonly IReadOnlyList<MetadataRuleSet> _existing;
    private readonly string? _originalName;
    // The choices of the Source and Target columns, as their text and the property each names
    private readonly List<(string Text, PropertyPath? Path)> _sources;
    private readonly List<(string Text, PropertyPath? Path)> _targets;

    private readonly TextBox _name = new() { MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly EditableGrid _rules;
    private readonly TextGrid _preview = new() { MinHeight = 120 };
    private readonly TextBlock _previewLabel = new() { Text = "Preview:", Margin = new Thickness(0, 8, 0, 4) };

    public MetadataRuleSetEditor(SrmDocument document, MetadataRuleSet? metadataRuleSet, IEnumerable<MetadataRuleSet> existing)
    {
        _document = document;
        metadataRuleSet ??= new MetadataRuleSet(typeof(ResultFile));
        _originalName = metadataRuleSet.Name;
        _existing = existing.ToList();
        Title = "Rule Set Editor";
        Width = 720;
        Height = 560;
        MinWidth = 480;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _dataSchema = SkylineDataSchema.MemoryDataSchema(document, SkylineDataSchema.GetLocalizedSchemaLocalizer());
        _metadataExtractor = new MetadataExtractor(_dataSchema, typeof(ResultFile));
        // As UpdateRuleSet: the properties there are, then any a rule names that the document does not have
        _sources = _metadataExtractor.GetSourceColumns().Select(col => (col.DisplayName, (PropertyPath?)col.PropertyPath)).ToList();
        _targets = _metadataExtractor.GetTargetColumns().Select(col => (col.DisplayName, (PropertyPath?)col.PropertyPath)).ToList();
        foreach (var rule in metadataRuleSet.Rules)
        {
            if (rule.Source != null && _sources.All(source => !Equals(source.Path, rule.Source)))
                _sources.Add((rule.Source.ToString(), rule.Source));
            if (rule.Target != null && _targets.All(target => !Equals(target.Path, rule.Target)))
                _targets.Add((rule.Target.ToString(), rule.Target));
        }
        _rules = new EditableGrid(new[]
        {
            new EditableGridColumn("Source", "*", _sources.Select(source => source.Text).ToList(),
                TextOf(_sources, PropertyPath.Root.Property(nameof(ResultFile.FileName)))),
            new EditableGridColumn("Pattern"),
            new EditableGridColumn("Replacement"),
            new EditableGridColumn("Target", "*", _targets.Select(target => target.Text).ToList()),
        }) { MinHeight = 120 };
        _rules.CellsChanged += (_, _) => UpdateResults();

        // The grid's tool strip, as Skyline's: Remove, Up and Down show images there, named by these texts, and
        // "..." edits the rule of the current cell. It has no tooltip, which would name it in its place
        var remove = new Button { Content = "Remove" };
        remove.Click += (_, _) => RemoveRule();
        var up = new Button { Content = "Up" };
        up.Click += (_, _) => MoveRule(true);
        var down = new Button { Content = "Down" };
        down.Click += (_, _) => MoveRule(false);
        var edit = new Button { Content = "..." };
        edit.Click += (_, _) => EditRule(_rules.CurrentCell.Row);
        var toolStrip = new StackPanel { Spacing = 4, Width = 80, Margin = new Thickness(6, 0, 0, 0) };
        foreach (var button in new[] { remove, up, down, edit })
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            toolStrip.Children.Add(button);
        }

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var top = new StackPanel { Spacing = 4 };
        top.Children.Add(new TextBlock { Text = "Name:" });
        top.Children.Add(_name);
        top.Children.Add(new TextBlock { Text = "Rules:", Margin = new Thickness(0, 6, 0, 0) });

        var rulesPanel = new DockPanel();
        DockPanel.SetDock(toolStrip, PanelDock.Right);
        rulesPanel.Children.Add(toolStrip);
        rulesPanel.Children.Add(_rules);

        var previewPanel = new DockPanel();
        DockPanel.SetDock(_previewLabel, PanelDock.Top);
        previewPanel.Children.Add(_previewLabel);
        previewPanel.Children.Add(_preview);

        var split = new Grid { RowDefinitions = new RowDefinitions("*,*") };
        Grid.SetRow(previewPanel, 1);
        split.Children.Add(rulesPanel);
        split.Children.Add(previewPanel);

        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(top, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(top);
        panel.Children.Add(buttons);
        panel.Children.Add(split);
        Content = panel;

        MetadataRuleSet = metadataRuleSet;
    }

    /// <summary>The rule set as the controls show it: its name, and a rule for each row of the grid.</summary>
    public MetadataRuleSet MetadataRuleSet
    {
        get => new MetadataRuleSet(typeof(ResultFile)).ChangeName(_name.Text ?? string.Empty).ChangeRules(Rules);
        set
        {
            _name.Text = value.Name;
            ShowRules(value.Rules, 0);
        }
    }

    public string RuleName
    {
        get => _name.Text ?? string.Empty;
        set => _name.Text = value;
    }

    private IReadOnlyList<MetadataRule> Rules => _rules.Rows.Select(row => new MetadataRule()
        .ChangeSource(PathOf(_sources, row[COLUMN_SOURCE]))
        .ChangePattern(NullIfEmpty(row[COLUMN_PATTERN]))
        .ChangeReplacement(NullIfEmpty(row[COLUMN_REPLACEMENT]))
        .ChangeTarget(PathOf(_targets, row[COLUMN_TARGET]))).ToList();

    private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;

    private static PropertyPath? PathOf(List<(string Text, PropertyPath? Path)> choices, string text) =>
        choices.FirstOrDefault(choice => choice.Text == text).Path;

    private static string TextOf(List<(string Text, PropertyPath? Path)> choices, PropertyPath? path) =>
        path == null ? string.Empty : choices.FirstOrDefault(choice => Equals(choice.Path, path)).Text ?? string.Empty;

    /// <summary>Shows these rules in the grid, the current cell in the row given, or the new row past them.</summary>
    private void ShowRules(IReadOnlyList<MetadataRule> rules, int currentRow)
    {
        var column = _rules.CurrentCell.Column;
        _rules.SetRows(rules.Select(rule => (IReadOnlyList<string>)new[]
        {
            TextOf(_sources, rule.Source), rule.Pattern ?? string.Empty, rule.Replacement ?? string.Empty, TextOf(_targets, rule.Target),
        }));
        _rules.SetCurrentCell(column, Math.Min(currentRow, rules.Count));
    }

    /// <summary>
    /// As MetadataRuleSetEditor.EditRule: edits the rule of a row in a <see cref="MetadataRuleEditor"/>, or,
    /// for the new row, a new rule that goes after the others.
    /// </summary>
    public void EditRule(int ruleIndex)
    {
        var rules = Rules;
        if (ruleIndex < 0 || ruleIndex > rules.Count)
            return;
        bool appendRule = ruleIndex == rules.Count;
        var rule = appendRule ? CreateNewStep() : rules[ruleIndex];
        var dlg = new MetadataRuleEditor(_document) { MetadataRule = rule };
        dlg.ShowDialog<MetadataRule?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } newRule)
                return;
            var newRules = Rules.ToList();
            if (appendRule)
                newRules.Add(newRule);
            else
                newRules[ruleIndex] = newRule;
            ShowRules(newRules, ruleIndex);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static MetadataRule CreateNewStep()
    {
        return new MetadataRule().ChangeSource(PropertyPath.Root.Property(nameof(ResultFile.FileName)));
    }

    private void RemoveRule()
    {
        int row = _rules.CurrentCell.Row;
        var rules = Rules.ToList();
        if (row >= rules.Count)
            return;
        rules.RemoveAt(row);
        ShowRules(rules, row);
    }

    private void MoveRule(bool upwards)
    {
        int row = _rules.CurrentCell.Row;
        int newRow = upwards ? row - 1 : row + 1;
        var rules = Rules.ToList();
        if (row >= rules.Count || newRow < 0 || newRow >= rules.Count)
            return;
        (rules[row], rules[newRow]) = (rules[newRow], rules[row]);
        ShowRules(rules, newRow);
    }

    /// <summary>
    /// As MetadataRuleSetEditor.UpdateResults: a row for each result file, with the value the first rule
    /// that matches gives each target. The preview is hidden when the document has no result files.
    /// </summary>
    private void UpdateResults()
    {
        var steps = Rules.Select(rule => _metadataExtractor.ResolveStep(rule, null)).ToList();
        var columnKeys = new List<ExtractedMetadataResultRow.ColumnKey>();
        var rows = new List<ExtractedMetadataResultRow>();
        foreach (var resultFile in _dataSchema.ResultFileList.Values)
        {
            var row = new ExtractedMetadataResultRow(resultFile);
            foreach (var step in steps)
            {
                ExtractedMetadataResultRow.ColumnKey? columnKey = null;
                if (step.Target != null)
                {
                    columnKey = new ExtractedMetadataResultRow.ColumnKey(step.Target.PropertyPath, step.Target.DisplayName);
                    if (!columnKeys.Contains(columnKey))
                        columnKeys.Add(columnKey);
                }
                row.AddRuleResult(columnKey, _metadataExtractor.ApplyStep(resultFile, step));
            }
            rows.Add(row);
        }
        var headers = new List<string> { "Result File" };
        headers.AddRange(columnKeys.Select(key => key.DisplayName));
        _preview.SetRows(headers, rows.Select(row =>
        {
            var cells = new List<string> { ((ResultFile)row.SourceObject).FileName };
            cells.AddRange(columnKeys.Select(key => row.Values.TryGetValue(key, out var value)
                ? value.ErrorText ?? Convert.ToString(value.ExtractedValue) ?? string.Empty
                : string.Empty));
            return (IReadOnlyList<string>)cells;
        }));
        _preview.IsVisible = _previewLabel.IsVisible = rows.Count > 0;
    }

    /// <summary>As MetadataRuleSetEditor.OkDialog, with its messages.</summary>
    private void OkDialog()
    {
        var name = _name.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            ShowError("Name cannot be empty.", _name);
            return;
        }
        if (name != _originalName && _existing.Any(ruleSet => ruleSet.Name == name))
        {
            ShowError(string.Format("There is already a result file rule set named '{0}'.", name), _name);
            return;
        }
        var rules = Rules;
        for (int row = 0; row < rules.Count; row++)
        {
            var rule = rules[row];
            if (rule.Source == null)
            {
                ShowCellError("Source cannot be blank", COLUMN_SOURCE, row);
                return;
            }
            if (!string.IsNullOrEmpty(rule.Pattern))
            {
                try
                {
                    _ = new Regex(rule.Pattern);
                }
                catch (ArgumentException exception)
                {
                    ShowCellError("This is not a valid regular expression." + Environment.NewLine + exception.Message, COLUMN_PATTERN, row);
                    return;
                }
            }
            if (rule.Target == null)
            {
                ShowCellError("Target cannot be blank", COLUMN_TARGET, row);
                return;
            }
        }
        Close(MetadataRuleSet.ChangeName(name));
    }

    private void ShowCellError(string message, int column, int row)
    {
        _rules.SetCurrentCell(column, row);
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}

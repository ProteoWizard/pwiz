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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Properties;
using Color = System.Drawing.Color;

namespace pwiz.SkylineAvalonia.Controls.GroupComparison;

/// <summary>
/// As Skyline's VolcanoPlotFormattingDlg: the rules which color, shape, size and label the points of a graph
/// whose names or fold changes match their expressions, a rule lower in the list overriding those above it. The
/// graph shows each change as it is made. OK closes the dialog with true.
/// </summary>
internal sealed class VolcanoPlotFormattingDlg : Window
{
    private const int EXPRESSION_COLUMN = 0;
    private const int RGB_COLUMN = 2;
    private const int HEX_COLUMN = 3;
    private const int SWATCH_COLUMN = 5;
    private const int USE_COLOR_COLUMN = 6;
    private const int SYMBOL_COLUMN = 7;
    private const int SIZE_COLUMN = 8;
    private const int LABELED_COLUMN = 9;
    private const int COLUMN_COUNT = 10;

    private static readonly IReadOnlyList<(PointSymbol? Symbol, string Name)> SYMBOLS = new (PointSymbol?, string)[]
    {
        (null, "None"),
        (PointSymbol.Circle, "●"),
        (PointSymbol.Square, "■"),
        (PointSymbol.Triangle, "▲"),
        (PointSymbol.TriangleDown, "▼"),
        (PointSymbol.Diamond, "◆"),
        (PointSymbol.XCross, "×"),
        (PointSymbol.Plus, "+"),
        (PointSymbol.Star, "★"),
        (PointSymbol.OutlineCircle, "○"),
        (PointSymbol.OutlineSquare, "□"),
        (PointSymbol.OutlineTriangle, "△"),
        (PointSymbol.OutlineTriangleDown, "▽"),
        (PointSymbol.OutlineDiamond, "◇"),
    };

    private static readonly IReadOnlyList<(PointSize? Size, string Name)> SIZES = new (PointSize?, string)[]
    {
        (null, "None"),
        (PointSize.x_small, "X-Small"),
        (PointSize.small, "Small"),
        (PointSize.normal, "Normal"),
        (PointSize.large, "Large"),
        (PointSize.x_large, "X-Large"),
    };

    private readonly MatchExpressionBuilder _builder;
    private readonly ICutoffSettings? _cutoffSettings;
    private readonly bool _hasFoldChangeResults;
    private readonly Action<IReadOnlyList<MatchRgbHexColor>> _updateGraph;
    private readonly Action<IdentityPath> _select;
    private readonly EditableGrid _grid;
    private readonly CheckBox _advanced = new() { Content = "Advanced" };
    private readonly Button _delete = new() { Content = "Delete" };
    private readonly Button _up = new() { Content = "Up" };
    private readonly Button _down = new() { Content = "Down" };
    private readonly List<MatchRgbHexColor> _rules;
    // The values the grid last showed or was given for each rule, which tell what the user has changed
    private readonly List<string[]> _shownValues = new();
    private bool _updating;

    public VolcanoPlotFormattingDlg(MatchExpressionBuilder builder, ICutoffSettings? cutoffSettings, bool hasFoldChangeResults,
        IEnumerable<MatchRgbHexColor> rules, Action<IReadOnlyList<MatchRgbHexColor>> updateGraph, Action<IdentityPath> select)
    {
        _builder = builder;
        _cutoffSettings = cutoffSettings;
        _hasFoldChangeResults = hasFoldChangeResults;
        _updateGraph = updateGraph;
        _select = select;
        _rules = rules.Select(rule => rule.Clone()).ToList();
        Title = hasFoldChangeResults ? "Volcano Plot Formatting" : "Protein Expression Formatting";
        Width = 720;
        Height = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _grid = new EditableGrid(new EditableGridColumn[]
        {
            new("Expression"),
            new(string.Empty, "Auto", ButtonClicked: CreateExpression),
            new("RGB", "110"),
            new("Hex", "90"),
            new(string.Empty, "Auto", ButtonClicked: ChooseColor),
            new(string.Empty, "Auto", IsColorSwatch: true),
            new("Color", "Auto", IsCheckBox: true),
            new("Symbol", "90", SYMBOLS.Select(symbol => symbol.Name).ToList()),
            new("Size", "100", SIZES.Select(size => size.Name).ToList()),
            new("Labeled", "Auto", IsCheckBox: true),
        });
        _grid.SetColumnVisible(HEX_COLUMN, false);
        ShowRules(0);
        _grid.CellsChanged += (_, _) => CellsChanged();
        _grid.CurrentCellChanged += (_, _) =>
        {
            // A value typed in part, or an expression without what it matches, is shown as the rule has it
            RefreshRows();
            UpdateButtons();
        };
        _advanced.IsChecked = Settings.Default.ShowAdvancedVolcanoPlotFormatting;
        ShowAdvancedColumns();
        _advanced.IsCheckedChanged += (_, _) =>
        {
            Settings.Default.ShowAdvancedVolcanoPlotFormatting = _advanced.IsChecked == true;
            ShowAdvancedColumns();
        };
        var colorType = new ComboBox { ItemsSource = new[] { "RGB", "Hex" }, SelectedIndex = 0 };
        colorType.SelectionChanged += (_, _) =>
        {
            _grid.SetColumnVisible(RGB_COLUMN, colorType.SelectedIndex == 0);
            _grid.SetColumnVisible(HEX_COLUMN, colorType.SelectedIndex == 1);
        };

        _delete.Click += (_, _) => DeleteRule();
        _up.Click += (_, _) => MoveRule(-1);
        _down.Click += (_, _) => MoveRule(1);
        var ruleButtons = new StackPanel { Spacing = 4, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var button in new[] { _delete, _up, _down })
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            ruleButtons.Children.Add(button);
        }

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        options.Children.Add(colorType);
        options.Children.Add(_advanced);
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => Close(true);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(options);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        DockPanel.SetDock(ruleButtons, PanelDock.Right);
        panel.Children.Add(bottom);
        panel.Children.Add(ruleButtons);
        panel.Children.Add(_grid);
        Content = panel;
        UpdateButtons();
    }

    /// <summary>The rules as the dialog now has them.</summary>
    public IReadOnlyList<MatchRgbHexColor> Rules => _rules;

    private void ShowAdvancedColumns()
    {
        _grid.SetColumnVisible(SYMBOL_COLUMN, _advanced.IsChecked == true);
        _grid.SetColumnVisible(SIZE_COLUMN, _advanced.IsChecked == true);
    }

    private static string[] GetValues(MatchRgbHexColor rule)
    {
        var values = new string[COLUMN_COUNT];
        Array.Fill(values, string.Empty);
        values[EXPRESSION_COLUMN] = rule.Expression ?? string.Empty;
        values[RGB_COLUMN] = rule.Rgb;
        values[HEX_COLUMN] = values[SWATCH_COLUMN] = rule.Hex;
        values[USE_COLOR_COLUMN] = rule.UseColor.ToString();
        values[SYMBOL_COLUMN] = SYMBOLS.First(symbol => symbol.Symbol == rule.PointSymbol).Name;
        values[SIZE_COLUMN] = SIZES.First(size => size.Size == rule.PointSize).Name;
        values[LABELED_COLUMN] = rule.Labeled.ToString();
        return values;
    }

    // Shows all of the rules again, one of them the current one
    private void ShowRules(int currentRule)
    {
        _updating = true;
        try
        {
            _shownValues.Clear();
            _shownValues.AddRange(_rules.Select(GetValues));
            _grid.SetRows(_shownValues);
            if (currentRule < _rules.Count)
                _grid.SetCurrentCell(EXPRESSION_COLUMN, currentRule);
        }
        finally
        {
            _updating = false;
        }
        for (int row = 0; row < _rules.Count; row++)
            ShowExpressionError(row);
    }

    private void ShowExpressionError(int row)
    {
        _grid.ShowError(EXPRESSION_COLUMN, row, _rules[row].MatchExpression == null);
    }

    // Shows what has changed in the rules, leaving a cell the user is typing into as typed
    private void RefreshRows()
    {
        if (_updating)
            return;
        for (int row = 0; row < _rules.Count; row++)
        {
            var values = GetValues(_rules[row]);
            var gridValues = _grid.Rows[row];
            for (int column = 0; column < COLUMN_COUNT; column++)
            {
                if (_grid.IsTyping(column, row))
                    continue;
                if (values[column] != gridValues[column])
                    _grid.SetValue(column, row, values[column]);
                _shownValues[row][column] = values[column];
            }
            ShowExpressionError(row);
        }
    }

    private void CellsChanged()
    {
        if (_updating)
            return;
        var rows = _grid.Rows;
        int? chooseColorRow = null;
        for (int row = 0; row < rows.Count; row++)
        {
            if (row == _rules.Count)
            {
                _rules.Add(new MatchRgbHexColor());
                _shownValues.Add(GetValues(_rules[row]));
            }
            for (int column = 0; column < COLUMN_COUNT; column++)
            {
                string value = rows[row][column];
                if (value == _shownValues[row][column])
                    continue;
                _shownValues[row][column] = value;
                if (column == USE_COLOR_COLUMN && value == true.ToString() && !_rules[row].UseColor)
                    chooseColorRow = row;
                else
                    ChangeRule(_rules[row], column, value);
            }
        }
        RefreshRows();
        UpdateButtons();
        _updateGraph(_rules);
        if (chooseColorRow is { } chooseRow)
            ChooseColor(chooseRow);
    }

    private void ChangeRule(MatchRgbHexColor rule, int column, string value)
    {
        switch (column)
        {
            case EXPRESSION_COLUMN:
                ChangeExpression(rule, value);
                break;
            case RGB_COLUMN:
                if (value.Length == 0)
                    rule.Color = Color.Empty;
                else if (RgbHexColor.ParseRgb(value) is { } rgbColor)
                    rule.Color = rgbColor;
                break;
            case HEX_COLUMN:
                if (value.Length == 0)
                    rule.Color = Color.Empty;
                else if (RgbHexColor.ParseHtmlColor(value) is { } hexColor)
                    rule.Color = hexColor;
                break;
            case USE_COLOR_COLUMN:
                rule.UseColor = value == true.ToString();
                break;
            case SYMBOL_COLUMN:
                rule.PointSymbol = SYMBOLS.FirstOrDefault(symbol => symbol.Name == value).Symbol;
                break;
            case SIZE_COLUMN:
                rule.PointSize = SIZES.FirstOrDefault(size => size.Name == value).Size;
                break;
            case LABELED_COLUMN:
                rule.Labeled = value == true.ToString();
                break;
        }
    }

    // An expression that does not say what it matches is a regular expression for the names shown
    private void ChangeExpression(MatchRgbHexColor rule, string expression)
    {
        rule.Expression = expression;
        if (rule.MatchExpression == null && !rule.InvalidMatchOptions && MatchExpression.IsRegexValid(expression))
            rule.Expression = DefaultMatchExpression(expression).ToString();
    }

    private MatchExpression DefaultMatchExpression(string regex) =>
        _builder.GetDefaultMatchExpression(regex, ProteinMetadataManager.ProteinsDisplayMode(Settings.Default.ShowPeptidesDisplayMode));

    private void CreateExpression(int row)
    {
        var rule = _rules[row];
        var dlg = new CreateMatchExpressionDlg(_builder, _cutoffSettings, _hasFoldChangeResults,
            rule.MatchExpression ?? DefaultMatchExpression(rule.Expression), _select);
        dlg.ShowDialog<MatchExpression?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } expression)
                return;
            rule.Expression = expression.ToString();
            RefreshRows();
            _updateGraph(_rules);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ChooseColor(int row)
    {
        var rule = _rules[row];
        new ColorDlg(rule.UseColor ? rule.Color : Color.Red).ShowDialog<Color?>(this).ContinueWith(task =>
        {
            if (task.Result is { } color)
                rule.Color = color;
            RefreshRows();
            _updateGraph(_rules);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private int CurrentRule => _grid.CurrentCell.Row;

    private void UpdateButtons()
    {
        _delete.IsEnabled = CurrentRule < _rules.Count;
        _up.IsEnabled = CurrentRule > 0 && CurrentRule < _rules.Count;
        _down.IsEnabled = CurrentRule < _rules.Count - 1;
    }

    private void DeleteRule()
    {
        int row = CurrentRule;
        _rules.RemoveAt(row);
        RulesMoved(Math.Max(0, Math.Min(row, _rules.Count - 1)));
    }

    private void MoveRule(int offset)
    {
        int row = CurrentRule;
        var rule = _rules[row];
        _rules.RemoveAt(row);
        _rules.Insert(row + offset, rule);
        RulesMoved(row + offset);
    }

    private void RulesMoved(int currentRule)
    {
        ShowRules(currentRule);
        UpdateButtons();
        _updateGraph(_rules);
    }
}

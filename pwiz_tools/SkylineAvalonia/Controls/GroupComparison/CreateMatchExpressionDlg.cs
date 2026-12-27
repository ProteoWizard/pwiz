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
using Avalonia.Media;
using Avalonia.Threading;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.GroupComparison;

namespace pwiz.SkylineAvalonia.Controls.GroupComparison;

/// <summary>
/// As Skyline's CreateMatchExpressionDlg: makes the match expression of a formatting rule from a regular
/// expression, the name it matches and the cutoffs, and lists the rows of the graph it matches, as they are
/// chosen. Choosing a row selects its protein or peptide. OK closes the dialog with the expression.
/// </summary>
internal sealed class CreateMatchExpressionDlg : Window
{
    private readonly MatchExpressionBuilder _builder;
    private readonly ICutoffSettings? _cutoffSettings;
    private readonly TextBox _expression = new() { MinWidth = 200 };
    private readonly ComboBox _match = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _foldChange = new() { MinWidth = 150 };
    private readonly ComboBox _pValue = new() { MinWidth = 150 };
    private readonly ListBox _matchingRows = new() { MinHeight = 160 };
    private CancellationTokenSource _cancellationTokenSource = new();

    public CreateMatchExpressionDlg(MatchExpressionBuilder builder, ICutoffSettings? cutoffSettings, bool hasFoldChangeResults,
        MatchExpression expression, Action<IdentityPath> select)
    {
        _builder = builder;
        _cutoffSettings = cutoffSettings;
        Title = "Create Match Expression";
        Width = 490;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        LoadOptions(_match, builder.GetNameOptions(), expression);
        LoadOptions(_foldChange, MatchExpressionBuilder.GetFoldChangeOptions(), expression);
        LoadOptions(_pValue, MatchExpressionBuilder.GetPValueOptions(), expression);
        _expression.Text = expression.RegExpr;

        var enterList = new Button { Content = "Enter List...", VerticalAlignment = VerticalAlignment.Bottom };
        enterList.Click += (_, _) => new MatchExpressionListDlg(this).Show(this);
        var expressionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,150") };
        AddToRow(expressionRow, 0, LabeledControl("Regular expression:", _expression));
        AddToRow(expressionRow, 1, enterList);
        AddToRow(expressionRow, 2, LabeledControl("Match:", _match));

        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, IsVisible = hasFoldChangeResults };
        filters.Children.Add(LabeledControl("Fold Change cutoff:", _foldChange));
        filters.Children.Add(LabeledControl("P-Value cutoff:", _pValue));

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => Close(CurrentMatchExpression);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = 8 };
        var rows = new Control[] { expressionRow, filters, _matchingRows, buttons };
        for (int i = 0; i < rows.Length; i++)
        {
            Grid.SetRow(rows[i], i);
            panel.Children.Add(rows[i]);
        }
        Content = panel;

        _matchingRows.SelectionChanged += (_, _) =>
        {
            if (_matchingRows.SelectedItem is ListBoxItem { Tag: IdentityPath path })
                select(path);
        };
        _expression.TextChanged += (_, _) => ShowMatchingRows();
        foreach (var comboBox in new[] { _match, _foldChange, _pValue })
            comboBox.SelectionChanged += (_, _) => ShowMatchingRows();
        Closed += (_, _) => _cancellationTokenSource.Cancel();
        ShowMatchingRows();
    }

    private static void LoadOptions(ComboBox comboBox, IList<MatchOptionStringPair> options, MatchExpression expression)
    {
        comboBox.ItemsSource = options;
        comboBox.SelectedItem = MatchOptionStringPair.Find(options, expression.matchOptions);
    }

    private static Control LabeledControl(string label, Control control)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(control);
        return panel;
    }

    private static void AddToRow(Grid row, int column, Control control)
    {
        control.Margin = new Thickness(column == 0 ? 0 : 6, 0, 0, 0);
        Grid.SetColumn(control, column);
        row.Children.Add(control);
    }

    public string RegularExpression
    {
        get => _expression.Text ?? string.Empty;
        set => _expression.Text = value;
    }

    public MatchExpression CurrentMatchExpression =>
        new(RegularExpression, new[] { _foldChange, _pValue, _match }
            .Select(comboBox => ((MatchOptionStringPair)comboBox.SelectedItem!).MatchOption).OfType<MatchOption>());

    // The rows are matched in the background, dropped when the expression changes again before they are all read
    private void ShowMatchingRows()
    {
        _cancellationTokenSource.Cancel();
        _cancellationTokenSource = new CancellationTokenSource();
        var expression = CurrentMatchExpression;
        if (!expression.IsRegexValid())
        {
            _expression.Foreground = Brushes.Red;
            _matchingRows.ItemsSource = null;
            return;
        }
        _expression.ClearValue(ForegroundProperty);
        var cancellationToken = _cancellationTokenSource.Token;
        IsMatching = true;
        Task.Run(() =>
        {
            var rows = _builder.GetMatchingRows(expression, _cutoffSettings, cancellationToken);
            Dispatcher.UIThread.Post(() =>
            {
                if (rows == null || cancellationToken.IsCancellationRequested)
                    return;
                IsMatching = false;
                _matchingRows.ItemsSource = rows.Select(row => new ListBoxItem { Content = row.Value, Tag = row.IdentityPath, Padding = new Thickness(6, 2) }).ToList();
            });
        }, cancellationToken);
    }

    /// <summary>True until the list shows the rows the expression matches.</summary>
    public bool IsMatching { get; private set; }
}

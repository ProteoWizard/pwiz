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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Common.DataBinding;

namespace pwiz.SkylineAvalonia.Reports.Editor;

/// <summary>
/// The Columns tab of the report editor, as the WinForms ChooseColumnsTab: checking a column in the
/// tree adds it to the report, before the first selected column or at the end. The report's columns
/// can be moved, removed and given a caption of their own, which is shown in bold.
/// </summary>
internal sealed class ColumnsTab : UserControl
{
    private readonly ViewEditor _editor;
    private readonly FieldTree _fields = new(true);
    private readonly ListBox _columns = new() { SelectionMode = SelectionMode.Multiple };
    private readonly Button _up = new() { Content = "Up", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _down = new() { Content = "Down", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _remove = new() { Content = "Remove", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _caption = new() { PlaceholderText = "Caption" };
    private bool _updating;

    public ColumnsTab(ViewEditor editor)
    {
        _editor = editor;
        _fields.NodeChecked += (node, isChecked) =>
        {
            if (isChecked)
                AddColumn(node.ValueColumn.PropertyPath);
            else
                RemoveColumn(node.ValueColumn.PropertyPath);
        };
        _fields.ShowHiddenFieldsRequested += (_, _) => _editor.ShowHiddenFields = true;
        _columns.ItemTemplate = new FuncDataTemplate<ColumnItem>((item, _) => item == null ? new TextBlock() : new TextBlock
        {
            Text = item.Text,
            FontWeight = item.HasCaption ? FontWeight.Bold : FontWeight.Normal,
            [ToolTip.TipProperty] = item.HasCaption ? item.DefaultCaption : null,
        });
        _columns.SelectionChanged += (_, _) =>
        {
            if (_updating)
                return;
            // Selecting one column shows it in the tree, as in Skyline
            if (_columns.SelectedItems?.Count == 1 && _columns.SelectedItem is ColumnItem selected)
                _fields.SelectColumn(selected.Column.PropertyPath);
            UpdateButtons();
        };
        _up.Click += (_, _) => MoveColumns(true);
        _down.Click += (_, _) => MoveColumns(false);
        _remove.Click += (_, _) => RemoveSelectedColumns();
        _caption.LostFocus += (_, _) => ApplyCaption();
        _caption.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                ApplyCaption();
                e.Handled = true;
            }
        };


        var buttons = new StackPanel { Spacing = 4, Width = 80, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(_up);
        buttons.Children.Add(_down);
        buttons.Children.Add(_remove);

        // The list after its label, so the label names it, and the caption box after the list
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var columnsLabel = new TextBlock { Text = "Columns:", Margin = new Thickness(0, 0, 0, 4) };
        var columnsBorder = new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = _columns };
        Grid.SetRow(columnsBorder, 1);
        Grid.SetRow(_caption, 2);
        _caption.Margin = new Thickness(0, 4, 0, 0);
        right.Children.Add(columnsLabel);
        right.Children.Add(columnsBorder);
        right.Children.Add(_caption);

        var left = new DockPanel();
        var fieldsLabel = new TextBlock { Text = "Available fields:", Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(fieldsLabel, PanelDock.Top);
        left.Children.Add(fieldsLabel);
        left.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = _fields });

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Margin = new Thickness(6) };
        Grid.SetColumn(buttons, 1);
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(buttons);
        grid.Children.Add(right);
        Content = grid;
    }

    public FieldTree Fields => _fields;

    /// <summary>Shows the editor's report, keeping the selected columns selected where it can.</summary>
    public void OnViewChange(IReadOnlyList<int>? selection = null)
    {
        var viewInfo = _editor.TransformedViewInfo;
        _fields.ShowHiddenFields = _editor.ShowHiddenFields;
        _fields.Alphabetical = _editor.Alphabetical;
        _fields.RootColumn = viewInfo.ParentColumn;
        _fields.SublistId = viewInfo.SublistId;
        var visible = VisibleColumns(viewInfo);
        _fields.SetCheckedColumns(visible.Select(column => column.PropertyPath));
        selection ??= SelectedIndexes();
        _updating = true;
        try
        {
            // Each column is named as the report names it in its grid, from the row the report reads, as
            // Skyline names it: "Precursor", not the "Precursors" of the tree's document-wide path
            var reported = VisibleColumns(_editor.ViewInfo);
            _columns.ItemsSource = visible.Select((column, i) =>
                new ColumnItem(column, reported.Count == visible.Count ? reported[i] : column)).ToList();
            _columns.SelectedItems?.Clear();
            var items = (IList<ColumnItem>)_columns.ItemsSource;
            foreach (var index in selection.Where(i => i >= 0 && i < items.Count))
                _columns.SelectedItems?.Add(items[index]);
        }
        finally
        {
            _updating = false;
        }
        UpdateButtons();
    }

    private static IList<DisplayColumn> VisibleColumns(ViewInfo viewInfo) =>
        viewInfo.DisplayColumns.Where(column => !column.ColumnSpec.Hidden).ToList();

    private IReadOnlyList<int> SelectedIndexes()
    {
        if (_columns.ItemsSource is not IList<ColumnItem> items || _columns.SelectedItems == null)
            return Array.Empty<int>();
        return _columns.SelectedItems.OfType<ColumnItem>().Select(items.IndexOf).Where(i => i >= 0).OrderBy(i => i).ToList();
    }

    private IList<ColumnSpec> ColumnSpecs => VisibleColumns(_editor.TransformedViewInfo).Select(column => column.ColumnSpec).ToList();

    private void SetColumnSpecs(IEnumerable<ColumnSpec> columns, IReadOnlyList<int> selection)
    {
        var viewSpec = _editor.TransformedViewInfo.GetViewSpec();
        var newColumns = columns.Concat(viewSpec.Columns.Where(column => column.Hidden)).ToList();
        if (newColumns.SequenceEqual(viewSpec.Columns))
            return;
        _editor.SetTransformedViewSpec(viewSpec.SetColumns(newColumns), selection);
    }

    public void AddColumn(PropertyPath propertyPath)
    {
        var columns = ColumnSpecs.ToList();
        var selection = SelectedIndexes();
        int index = selection.Count == 0 ? columns.Count : selection.Min();
        columns.Insert(index, new ColumnSpec(propertyPath));
        // As ChooseColumnsTab, the selected columns stay selected, so columns added one after another keep their order
        SetColumnSpecs(columns, selection.Select(i => i + 1).ToList());
    }

    public void RemoveColumn(PropertyPath propertyPath)
    {
        var columns = ColumnSpecs.ToList();
        int index = columns.FindIndex(column => Equals(column.PropertyPath, propertyPath));
        if (index < 0)
            return;
        columns.RemoveAt(index);
        SetColumnSpecs(columns, Array.Empty<int>());
    }

    private void RemoveSelectedColumns()
    {
        var selection = SelectedIndexes();
        if (selection.Count == 0)
            return;
        var columns = ColumnSpecs.Where((_, i) => !selection.Contains(i)).ToList();
        SetColumnSpecs(columns, columns.Count == 0 ? Array.Empty<int>() : new[] { Math.Min(selection.Min(), columns.Count - 1) });
    }

    /// <summary>Moves the selected columns past their neighbor, as ListViewHelper.MoveItems.</summary>
    private void MoveColumns(bool upwards)
    {
        var selection = SelectedIndexes();
        var columns = ColumnSpecs.ToList();
        if (selection.Count == 0)
            return;
        var order = Enumerable.Range(0, columns.Count).ToList();
        var selected = new HashSet<int>(selection);
        var newSelection = new List<int>();
        if (upwards)
        {
            for (int i = 1; i < order.Count; i++)
            {
                if (selected.Contains(order[i]) && !selected.Contains(order[i - 1]))
                    (order[i - 1], order[i]) = (order[i], order[i - 1]);
            }
        }
        else
        {
            for (int i = order.Count - 2; i >= 0; i--)
            {
                if (selected.Contains(order[i]) && !selected.Contains(order[i + 1]))
                    (order[i + 1], order[i]) = (order[i], order[i + 1]);
            }
        }
        for (int i = 0; i < order.Count; i++)
        {
            if (selected.Contains(order[i]))
                newSelection.Add(i);
        }
        SetColumnSpecs(order.Select(i => columns[i]), newSelection);
    }

    private void ApplyCaption()
    {
        var selection = SelectedIndexes();
        if (selection.Count != 1)
            return;
        var columns = ColumnSpecs.ToList();
        var column = columns[selection[0]];
        string? caption = string.IsNullOrWhiteSpace(_caption.Text) ? null : _caption.Text;
        if (Equals(column.Caption, caption))
            return;
        columns[selection[0]] = column.SetCaption(caption);
        SetColumnSpecs(columns, selection);
    }

    private void UpdateButtons()
    {
        var selection = SelectedIndexes();
        int count = (_columns.ItemsSource as IList<ColumnItem>)?.Count ?? 0;
        _remove.IsEnabled = selection.Count > 0;
        _up.IsEnabled = selection.Count > 0 && selection.Where((index, i) => index != i).Any();
        _down.IsEnabled = selection.Count > 0 && selection.Reverse().Where((index, i) => index != count - 1 - i).Any();
        _caption.IsEnabled = selection.Count == 1;
        _caption.Text = selection.Count == 1 ? ColumnSpecs[selection[0]].Caption ?? string.Empty : string.Empty;
    }

    private sealed class ColumnItem
    {
        public ColumnItem(DisplayColumn column, DisplayColumn reported)
        {
            Column = column;
            Text = reported.GetColumnCaption(null, ColumnCaptionType.localized);
            HasCaption = !string.IsNullOrEmpty(column.ColumnSpec.Caption);
            if (HasCaption && reported.ColumnDescriptor != null)
                DefaultCaption = reported.DataSchema.GetColumnCaption(reported.ColumnDescriptor).GetCaption(reported.DataSchema.DataSchemaLocalizer);
        }

        public DisplayColumn Column { get; }
        public string Text { get; }
        public bool HasCaption { get; }
        public string? DefaultCaption { get; }

        public override string ToString() => Text;
    }
}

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
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Common.DataBinding;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.Reports.Editor;

/// <summary>
/// The Filter tab of the report editor, as the WinForms FilterTab: Add adds a filter for the column chosen
/// in the tree (as does a double-click), starting as "has any value", and Delete deletes the filter of the
/// grid's current row. The grid has a row for each filter: its column, its operation, chosen from those its
/// column's type allows, and its operand, read as the column's type reads it.
/// </summary>
internal sealed class FilterTab : UserControl
{
    private const int COLUMN_OPERATION = 1;
    private const int COLUMN_OPERAND = 2;
    private readonly ViewEditor _editor;
    private readonly FieldTree _fields = new(false);
    private readonly Button _add = new() { Content = "Add >>", IsEnabled = false, Width = 80 };
    private readonly Button _delete = new() { Content = "Delete", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly EditableGrid _filters;
    private IReadOnlyList<FilterInfo> _filterInfos = Array.Empty<FilterInfo>();
    private bool _showing;

    public FilterTab(ViewEditor editor)
    {
        _editor = editor;
        _filters = new EditableGrid(new[]
        {
            new EditableGridColumn("Column", "2*", IsReadOnly: true),
            new EditableGridColumn("Operation", "1.5*", RowChoices: row => Operations(row).Select(op => op.DisplayName).ToList()),
            new EditableGridColumn("Value", "2*"),
        }, false);
        _filters.CellsChanged += (_, _) =>
        {
            if (!_showing)
                ApplyCells();
        };
        _fields.SelectedNodeChanged += (_, _) => _add.IsEnabled = _fields.SelectedNode != null;
        _fields.NodeDoubleTapped += (_, node) => AddFilter(node.ValueColumn);
        _fields.ShowHiddenFieldsRequested += (_, _) => _editor.ShowHiddenFields = true;
        _add.Click += (_, _) =>
        {
            if (_fields.SelectedNode is { } node)
                AddFilter(node.ValueColumn);
        };
        _delete.Click += (_, _) => DeleteFilter(_filters.CurrentCell.Row);

        var left = new DockPanel();
        var fieldsLabel = new TextBlock { Text = "Available fields:", Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(fieldsLabel, PanelDock.Top);
        left.Children.Add(fieldsLabel);
        left.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = _fields });

        var right = new DockPanel();
        var filtersLabel = new TextBlock { Text = "Filters:", Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(filtersLabel, PanelDock.Top);
        _delete.Margin = new Thickness(0, 4, 0, 0);
        DockPanel.SetDock(_delete, PanelDock.Bottom);
        right.Children.Add(filtersLabel);
        right.Children.Add(_delete);
        right.Children.Add(_filters);

        _add.Margin = new Thickness(6, 0);
        _add.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,Auto,3*"), Margin = new Thickness(6) };
        Grid.SetColumn(_add, 1);
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(_add);
        grid.Children.Add(right);
        Content = grid;
    }

    public FieldTree Fields => _fields;

    public void OnViewChange()
    {
        var viewInfo = _editor.TransformedViewInfo;
        _fields.ShowHiddenFields = _editor.ShowHiddenFields;
        _fields.Alphabetical = _editor.Alphabetical;
        _fields.RootColumn = viewInfo.ParentColumn;
        _fields.SublistId = viewInfo.SublistId;
        _filterInfos = viewInfo.Filters.ToList();
        var rows = _filterInfos.Select(RowValues).ToList();
        _delete.IsEnabled = rows.Count > 0;
        // The cells a user is typing in are left alone when they already say what the filters are
        if (rows.Count == _filters.Rows.Count && rows.Zip(_filters.Rows).All(pair => pair.First.SequenceEqual(pair.Second)))
            return;
        _showing = true;
        try
        {
            _filters.SetRows(rows);
        }
        finally
        {
            _showing = false;
        }
    }

    private static IReadOnlyList<string> RowValues(FilterInfo filterInfo)
    {
        var columnDescriptor = filterInfo.ColumnDescriptor;
        var predicate = filterInfo.FilterSpec.Predicate;
        return new[]
        {
            columnDescriptor == null ? filterInfo.FilterSpec.Column : columnDescriptor.GetColumnCaption(ColumnCaptionType.localized),
            predicate.FilterOperation.DisplayName,
            columnDescriptor == null ? string.Empty : predicate.GetOperandDisplayText(columnDescriptor),
        };
    }

    // The operations a filter's column allows, its own among them
    private IReadOnlyList<IFilterOperation> Operations(int row)
    {
        if (row >= _filterInfos.Count)
            return Array.Empty<IFilterOperation>();
        var filterInfo = _filterInfos[row];
        return FilterOperations.ListOperations()
            .Where(op => op == filterInfo.FilterSpec.Predicate.FilterOperation || filterInfo.ColumnDescriptor == null || op.IsValidFor(filterInfo.ColumnDescriptor))
            .ToList();
    }

    // A user's change to an operation or an operand changes that filter
    private void ApplyCells()
    {
        var rows = _filters.Rows;
        for (int i = 0; i < rows.Count && i < _filterInfos.Count; i++)
        {
            var filterInfo = _filterInfos[i];
            if (filterInfo.ColumnDescriptor == null || RowValues(filterInfo).SequenceEqual(rows[i]))
                continue;
            var operation = Operations(i).FirstOrDefault(op => op.DisplayName == rows[i][COLUMN_OPERATION])
                            ?? filterInfo.FilterSpec.Predicate.FilterOperation;
            SetFilter(i, filterInfo.ColumnDescriptor, operation, operation.HasOperand() ? rows[i][COLUMN_OPERAND] : null);
            return;
        }
    }

    private void AddFilter(ColumnDescriptor columnDescriptor)
    {
        var viewSpec = _editor.TransformedViewInfo.GetViewSpec();
        var filters = viewSpec.Filters.Append(new FilterSpec(columnDescriptor.PropertyPath, FilterPredicate.HAS_ANY_VALUE));
        _editor.SetTransformedViewSpec(viewSpec.SetFilters(filters));
    }

    private void DeleteFilter(int index)
    {
        var viewSpec = _editor.TransformedViewInfo.GetViewSpec();
        if (index < 0 || index >= viewSpec.Filters.Count)
            return;
        _editor.SetTransformedViewSpec(viewSpec.SetFilters(viewSpec.Filters.Where((_, i) => i != index)));
    }

    private void SetFilter(int index, ColumnDescriptor columnDescriptor, IFilterOperation filterOperation, string? operand)
    {
        var viewSpec = _editor.TransformedViewInfo.GetViewSpec();
        var filters = viewSpec.Filters.ToArray();
        // An operand the column's type cannot read is kept as typed
        var predicate = FilterPredicate.SafeParse(columnDescriptor.DataSchema, columnDescriptor.PropertyType, filterOperation, operand);
        filters[index] = filters[index].SetPredicate(predicate);
        _editor.SetTransformedViewSpec(viewSpec.SetFilters(filters));
    }
}

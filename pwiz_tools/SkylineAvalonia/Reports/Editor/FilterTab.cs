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
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Common.DataBinding;

namespace pwiz.SkylineAvalonia.Reports.Editor;

/// <summary>
/// The Filter tab of the report editor, as the WinForms FilterTab: a filter is added for the column
/// chosen in the tree (Add, or a double-click), starting as "has any value". Each filter's operation
/// is chosen from those its column's type allows, and its operand is read as the column's type reads
/// it. A filter Skyline cannot apply is shown in red, with the reason as its tooltip.
/// </summary>
internal sealed class FilterTab : UserControl
{
    private static readonly IBrush ERROR_BRUSH = new SolidColorBrush(Color.FromRgb(0xFF, 0xD0, 0xD0));
    private readonly ViewEditorWindow _editor;
    private readonly FieldTree _fields = new(false);
    private readonly Button _add = new() { Content = "Add >", IsEnabled = false, Width = 80 };
    private readonly Grid _filters = new() { ColumnDefinitions = new ColumnDefinitions("2*,1.5*,2*,Auto") };

    public FilterTab(ViewEditorWindow editor)
    {
        _editor = editor;
        _fields.SelectedNodeChanged += (_, _) => _add.IsEnabled = _fields.SelectedNode != null;
        _fields.NodeDoubleTapped += (_, node) => AddFilter(node.ValueColumn);
        _fields.ShowHiddenFieldsRequested += (_, _) => _editor.ShowHiddenFields = true;
        _add.Click += (_, _) =>
        {
            if (_fields.SelectedNode is { } node)
                AddFilter(node.ValueColumn);
        };

        var left = new DockPanel();
        var fieldsLabel = new TextBlock { Text = "Available fields:", Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(fieldsLabel, PanelDock.Top);
        left.Children.Add(fieldsLabel);
        left.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = _fields });

        var right = new DockPanel();
        var filtersLabel = new TextBlock { Text = "Filters:", Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(filtersLabel, PanelDock.Top);
        right.Children.Add(filtersLabel);
        right.Children.Add(new Border
        {
            BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = _filters, Padding = new Thickness(2) },
        });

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
        _filters.Children.Clear();
        _filters.RowDefinitions.Clear();
        AddHeader("Column", 0);
        AddHeader("Operation", 1);
        AddHeader("Value", 2);
        _filters.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int i = 0; i < viewInfo.Filters.Count; i++)
        {
            _filters.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            AddFilterRow(viewInfo.Filters[i], i, i + 1);
        }
    }

    private void AddHeader(string text, int column)
    {
        var header = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(4, 2) };
        Grid.SetColumn(header, column);
        _filters.Children.Add(header);
    }

    private void AddFilterRow(FilterInfo filterInfo, int index, int row)
    {
        var columnDescriptor = filterInfo.ColumnDescriptor;
        var predicate = filterInfo.FilterSpec.Predicate;
        var columnText = new TextBlock
        {
            Text = columnDescriptor == null ? filterInfo.FilterSpec.Column : columnDescriptor.GetColumnCaption(ColumnCaptionType.localized),
            TextDecorations = columnDescriptor == null ? TextDecorations.Strikethrough : null,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(4, 2),
        };
        ToolTip.SetTip(columnText, columnDescriptor == null ? "This column does not exist." : columnText.Text);
        // Double-clicking a filter's column shows it in the tree.
        columnText.DoubleTapped += (_, _) => _fields.SelectColumn(filterInfo.FilterSpec.ColumnId);

        var operations = FilterOperations.ListOperations()
            .Where(op => op == predicate.FilterOperation || columnDescriptor == null || op.IsValidFor(columnDescriptor))
            .ToList();
        var operation = new ComboBox
        {
            ItemsSource = operations.Select(op => op.DisplayName).ToList(),
            SelectedIndex = operations.IndexOf(predicate.FilterOperation),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(2),
            IsEnabled = columnDescriptor != null,
        };
        var operand = new TextBox
        {
            Text = columnDescriptor == null ? string.Empty : predicate.GetOperandDisplayText(columnDescriptor),
            IsEnabled = columnDescriptor != null && predicate.FilterOperation.HasOperand(),
            Margin = new Thickness(2),
        };
        operation.SelectionChanged += (_, _) =>
        {
            if (operation.SelectedIndex >= 0 && operations[operation.SelectedIndex] != predicate.FilterOperation)
                SetFilter(index, columnDescriptor!, operations[operation.SelectedIndex], operand.Text);
        };
        void CommitOperand()
        {
            if (operand.Text != predicate.GetOperandDisplayText(columnDescriptor!))
                SetFilter(index, columnDescriptor!, predicate.FilterOperation, operand.Text);
        }
        operand.LostFocus += (_, _) => CommitOperand();
        operand.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitOperand();
                e.Handled = true;
            }
        };
        var delete = new Button { Content = "✕", Padding = new Thickness(6, 2), Margin = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(delete, "Delete this filter");
        delete.Click += (_, _) => DeleteFilter(index);

        var cells = new Control[] { columnText, operation, operand, delete };
        for (int column = 0; column < cells.Length; column++)
        {
            Control cell = cells[column];
            if (filterInfo.Error != null && column < 3)
            {
                cell = new Border { Background = ERROR_BRUSH, Child = cells[column] };
                ToolTip.SetTip(cell, filterInfo.Error);
            }
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            _filters.Children.Add(cell);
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
        _editor.SetTransformedViewSpec(viewSpec.SetFilters(viewSpec.Filters.Where((_, i) => i != index)));
    }

    private void SetFilter(int index, ColumnDescriptor columnDescriptor, IFilterOperation filterOperation, string? operand)
    {
        var viewSpec = _editor.TransformedViewInfo.GetViewSpec();
        var filters = viewSpec.Filters.ToArray();
        // An operand the column's type cannot read is kept as typed, and the filter shows the error.
        var predicate = FilterPredicate.SafeParse(columnDescriptor.DataSchema, columnDescriptor.PropertyType, filterOperation, operand);
        filters[index] = filters[index].SetPredicate(predicate);
        _editor.SetTransformedViewSpec(viewSpec.SetFilters(filters));
    }
}

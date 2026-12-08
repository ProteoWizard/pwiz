/*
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
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Layout;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>
/// Filters a grid's rows by one column, as Skyline's QuickFilterForm (Show rows where [column]...): up to two
/// conditions on the column's values, which replace the column's filters and keep the other columns'.
/// Closing with OK, Clear Filter or Clear All Filters gives the grid's new filter; Cancel gives null.
/// </summary>
internal sealed class QuickFilterForm : Window
{
    private readonly DataPropertyDescriptor _propertyDescriptor;
    private readonly RowFilter _rowFilter;
    private readonly ComboBox _operation1 = new() { Name = "comboOperation1", MinWidth = 200 };
    private readonly TextBox _operand1 = new() { Name = "tbxOperand1", MinWidth = 200 };
    private readonly ComboBox _operation2 = new() { Name = "comboOperation2", MinWidth = 200 };
    private readonly TextBox _operand2 = new() { Name = "tbxOperand2", MinWidth = 200 };

    public QuickFilterForm(DataPropertyDescriptor propertyDescriptor, RowFilter rowFilter)
    {
        _propertyDescriptor = propertyDescriptor;
        _rowFilter = rowFilter;
        Title = string.Format(CultureInfo.CurrentCulture, "Show rows where {0}...", propertyDescriptor.DisplayName);
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        Populate(_operation1, FilterOperations.OP_HAS_ANY_VALUE.DisplayName);
        Populate(_operation2, "No other filter");
        _operation1.SelectionChanged += (_, _) => OperationChanged(_operation1, _operand1);
        _operation2.SelectionChanged += (_, _) => OperationChanged(_operation2, _operand2);
        _operation1.SelectedIndex = _operation2.SelectedIndex = 0;
        var columnFilters = rowFilter.GetColumnFilters(propertyDescriptor).ToArray();
        if (columnFilters.Length >= 1)
            SetFilter(_operation1, _operand1, columnFilters[0]);
        if (columnFilters.Length >= 2)
            SetFilter(_operation2, _operand2, columnFilters[1]);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
        cancel.Click += (_, _) => Close(null);
        var clearFilter = new Button { Content = "Clear Filter", MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
        clearFilter.Click += (_, _) =>
        {
            var columnId = ColumnId.GetColumnId(_propertyDescriptor);
            Close(_rowFilter.SetColumnFilters(_rowFilter.ColumnFilters.Where(filter => !Equals(columnId, filter.ColumnId))));
        };
        var clearAllFilters = new Button { Content = "Clear All Filters", MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
        clearAllFilters.Click += (_, _) => Close(RowFilter.Empty);

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Filter type:" });
        fields.Children.Add(_operation1);
        fields.Children.Add(_operand1);
        fields.Children.Add(new TextBlock { Text = "and:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_operation2);
        fields.Children.Add(_operand2);
        var buttons = new StackPanel { Spacing = 4, Margin = new Thickness(10, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        buttons.Children.Add(clearFilter);
        buttons.Children.Add(clearAllFilters);
        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
    }

    private void Populate(ComboBox comboBox, string hasAnyValueCaption)
    {
        foreach (var filterOperation in FilterOperations.ListOperations())
        {
            if (!_propertyDescriptor.CanBeFiltered(filterOperation))
                continue;
            comboBox.Items.Add(new FilterItem(filterOperation == FilterOperations.OP_HAS_ANY_VALUE
                ? hasAnyValueCaption
                : filterOperation.DisplayName, filterOperation));
        }
    }

    private void SetFilter(ComboBox comboBox, TextBox operand, RowFilter.ColumnFilter columnFilter)
    {
        for (int i = 0; i < comboBox.Items.Count; i++)
        {
            if (comboBox.Items[i] is FilterItem item && Equals(columnFilter.Predicate.FilterOperation, item.FilterOperation))
            {
                comboBox.SelectedIndex = i;
                break;
            }
        }
        operand.Text = columnFilter.Predicate.GetOperandDisplayText(_propertyDescriptor.DataSchema, _propertyDescriptor.PropertyType);
    }

    /// <summary>An operation without an operand, as Is Blank, empties and disables its text box.</summary>
    private static void OperationChanged(ComboBox comboBox, TextBox operand)
    {
        if (comboBox.SelectedItem is FilterItem item && item.FilterOperation.HasOperand())
        {
            operand.IsEnabled = true;
        }
        else
        {
            operand.Text = string.Empty;
            operand.IsEnabled = false;
        }
    }

    private RowFilter.ColumnFilter? MakeColumnFilter(ComboBox comboBox, TextBox operand)
    {
        if (comboBox.SelectedItem is not FilterItem item || item.FilterOperation == FilterOperations.OP_HAS_ANY_VALUE)
            return null;
        var predicate = FilterPredicate.Parse(_propertyDescriptor.DataSchema, _propertyDescriptor.PropertyType, item.FilterOperation, operand.Text);
        return new RowFilter.ColumnFilter(ColumnId.GetColumnId(_propertyDescriptor), predicate);
    }

    private void OkDialog()
    {
        RowFilter rowFilter;
        try
        {
            var columnFilters = new List<RowFilter.ColumnFilter>();
            if (MakeColumnFilter(_operation1, _operand1) is { } filter1)
                columnFilters.Add(filter1);
            if (MakeColumnFilter(_operation2, _operand2) is { } filter2)
                columnFilters.Add(filter2);
            var columnId = ColumnId.GetColumnId(_propertyDescriptor);
            columnFilters.AddRange(_rowFilter.ColumnFilters.Where(filter => !Equals(filter.ColumnId, columnId)));
            rowFilter = _rowFilter.SetColumnFilters(columnFilters);
            rowFilter.GetPredicate(_propertyDescriptor.DataSchema, _propertyDescriptor);
        }
        catch (Exception e)
        {
            _ = MessageDialog.ShowAsync(this, e.Message, MainWindow.AppName);
            return;
        }
        Close(rowFilter);
    }

    private sealed record FilterItem(string DisplayName, IFilterOperation FilterOperation)
    {
        public override string ToString() => DisplayName;
    }
}

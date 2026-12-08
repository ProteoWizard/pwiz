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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Layout;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>
/// Groups and totals a grid's rows, as Skyline's PivotEditor (Pivot Editor): the grid's columns, of which the
/// selected ones are added as row headers, which group the rows, as column headers, whose values make
/// columns, or as values, totaled by the operation chosen beside them. Closing with OK gives the pivot;
/// Cancel gives null.
/// </summary>
internal sealed class PivotEditor : Window
{
    private readonly DataSchema _dataSchema;
    private readonly IReadOnlyList<DataPropertyDescriptor> _allProperties;
    private PivotSpec _pivotSpec;
    private List<DataPropertyDescriptor> _availableProperties = new();
    private bool _inUpdateUi;

    private readonly ListBox _availableColumns = new() { Name = "availableColumnList", SelectionMode = SelectionMode.Multiple, MinWidth = 220 };
    private readonly ComboBox _aggregateOp = new() { Name = "comboAggregateOp", MinWidth = 120 };
    private readonly ListBox _rowHeaders = new() { Height = 90 };
    private readonly ListBox _columnHeaders = new() { Height = 90 };
    private readonly ListBox _values = new() { Height = 90 };
    private readonly Button _addRowHeader = new() { Content = "Add Row Header >>" };
    private readonly Button _addColumnHeader = new() { Content = "Add Column Header >>" };
    private readonly Button _addValue = new() { Content = "Add Value >>" };

    public PivotEditor(DataSchema dataSchema, IReadOnlyList<DataPropertyDescriptor> allProperties, PivotSpec pivotSpec)
    {
        _dataSchema = dataSchema;
        _allProperties = allProperties;
        _pivotSpec = pivotSpec;
        Title = "Pivot Editor";
        Width = 640;
        Height = 480;
        MinWidth = 480;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        foreach (var op in AggregateOperation.ALL)
            _aggregateOp.Items.Add(op);
        _aggregateOp.SelectedIndex = 0;
        _availableColumns.SelectionChanged += (_, _) =>
        {
            if (!_inUpdateUi)
                UpdateButtons();
        };
        _addRowHeader.Click += (_, _) => AddRowHeader();
        _addColumnHeader.Click += (_, _) => AddColumnHeader();
        _addValue.Click += (_, _) => AddValue();

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => Close(_pivotSpec);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        // The columns first, so the lists on the right are each named by the label above them
        var right = new Grid { RowDefinitions = new RowDefinitions("*,*,*"), ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(8, 0, 0, 0) };
        AddSection(right, 0, _addRowHeader, null, "Row Headers", _rowHeaders);
        AddSection(right, 1, _addColumnHeader, null, "Column Headers", _columnHeaders);
        AddSection(right, 2, _addValue, _aggregateOp, "Values", _values);

        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        DockPanel.SetDock(_availableColumns, PanelDock.Left);
        panel.Children.Add(buttons);
        panel.Children.Add(_availableColumns);
        panel.Children.Add(right);
        Content = panel;
        UpdateUi();
    }

    private static void AddSection(Grid grid, int row, Button add, Control? extra, string label, ListBox list)
    {
        var buttons = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        buttons.Children.Add(add);
        if (extra != null)
            buttons.Children.Add(extra);
        var section = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var caption = new TextBlock { Text = label };
        DockPanel.SetDock(caption, PanelDock.Top);
        section.Children.Add(caption);
        section.Children.Add(list);
        Grid.SetRow(buttons, row);
        Grid.SetRow(section, row);
        Grid.SetColumn(section, 1);
        grid.Children.Add(buttons);
        grid.Children.Add(section);
    }

    /// <summary>The pivot as the editor has it.</summary>
    public PivotSpec PivotSpec => _pivotSpec;

    private void SetPivotSpec(PivotSpec pivotSpec)
    {
        _pivotSpec = pivotSpec;
        UpdateUi();
    }

    private void UpdateUi()
    {
        _inUpdateUi = true;
        try
        {
            Fill(_rowHeaders, _pivotSpec.RowHeaders.Select(column => Caption(column, caption => caption)));
            Fill(_columnHeaders, _pivotSpec.ColumnHeaders.Select(column => Caption(column, caption => caption)));
            Fill(_values, _pivotSpec.Values.Select(column => Caption(column, column.AggregateOperation.QualifyColumnCaption)));
            // A column that is a row or column header is not offered again
            _availableProperties = _allProperties.Where(pd => _pivotSpec.RowHeaders.Concat(_pivotSpec.ColumnHeaders)
                .All(column => !Equals(column.SourceColumn, ColumnId.GetColumnId(pd)))).ToList();
            Fill(_availableColumns, _availableProperties.Select(pd => pd.DisplayName));
        }
        finally
        {
            _inUpdateUi = false;
        }
        UpdateButtons();
    }

    private static void Fill(ListBox list, IEnumerable<string> texts)
    {
        list.Items.Clear();
        foreach (var text in texts)
            list.Items.Add(text);
    }

    private string Caption(PivotSpec.Column column, Func<IColumnCaption, IColumnCaption> captionMaker)
    {
        if (column.Caption != null)
            return column.Caption;
        var pd = _allProperties.FirstOrDefault(p => Equals(column.SourceColumn, ColumnId.GetColumnId(p)));
        var caption = pd != null ? ColumnCaption.GetColumnCaption(pd) : ColumnCaption.UnlocalizableCaption(column.SourceColumn.ToString());
        return captionMaker(caption).GetCaption(_dataSchema.DataSchemaLocalizer);
    }

    private List<DataPropertyDescriptor> SelectedProperties()
    {
        var selected = _availableColumns.SelectedItems?.Cast<object>().ToHashSet() ?? new HashSet<object>();
        return Enumerable.Range(0, _availableProperties.Count)
            .Where(i => selected.Contains(_availableColumns.Items[i]!))
            .Select(i => _availableProperties[i]).ToList();
    }

    /// <summary>As PivotEditor.UpdateButtons: the operations offered are those every selected column's type allows.</summary>
    private void UpdateButtons()
    {
        var selected = SelectedProperties();
        _addRowHeader.IsEnabled = _addColumnHeader.IsEnabled = _addValue.IsEnabled = selected.Count > 0;
        if (selected.Count == 0)
            return;
        var current = _aggregateOp.SelectedItem as AggregateOperation;
        var types = selected.Select(pd => pd.PropertyType).Distinct().ToList();
        var ops = AggregateOperation.ALL.Where(op => types.All(type => op.IsValidForType(_dataSchema, type))).ToList();
        if (ops.SequenceEqual(_aggregateOp.Items.OfType<AggregateOperation>()))
            return;
        _aggregateOp.Items.Clear();
        foreach (var op in ops)
            _aggregateOp.Items.Add(op);
        if (ops.Count > 0)
            _aggregateOp.SelectedIndex = Math.Max(0, current == null ? 0 : ops.IndexOf(current));
    }

    private void AddRowHeader()
    {
        var columns = SelectedProperties().Select(pd => new PivotSpec.Column(ColumnId.GetColumnId(pd)));
        SetPivotSpec(_pivotSpec.ChangeRowHeaders(_pivotSpec.RowHeaders.Concat(columns)));
    }

    private void AddColumnHeader()
    {
        var columns = SelectedProperties().Select(pd => new PivotSpec.Column(ColumnId.GetColumnId(pd)).ChangeVisible(false));
        SetPivotSpec(_pivotSpec.ChangeColumnHeaders(_pivotSpec.ColumnHeaders.Concat(columns)));
    }

    private void AddValue()
    {
        if (_aggregateOp.SelectedItem is not AggregateOperation op)
            return;
        var columns = SelectedProperties().Select(pd => new PivotSpec.AggregateColumn(ColumnId.GetColumnId(pd), op));
        SetPivotSpec(_pivotSpec.ChangeValues(_pivotSpec.Values.Concat(columns)));
    }
}

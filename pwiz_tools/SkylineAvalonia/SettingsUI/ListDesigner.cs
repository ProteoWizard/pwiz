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
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lists;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Designs a list, as Skyline's ListDesigner (List Designer): its name, its properties, each a name and a
/// type, typed or pasted into the grid, and which properties identify and name its items. A list that
/// has items keeps them, its renamed properties included. Closing with Save gives the list; Cancel gives null.
/// </summary>
internal sealed class ListDesigner : Window
{
    private const int COLUMN_NAME = 0;
    private const int COLUMN_TYPE = 1;

    private readonly ListData _listDataOriginal;
    private readonly IReadOnlyList<ListDef> _existing;
    // The types a property can have, by the text the Property Type column shows
    private readonly Dictionary<string, ListPropertyType> _types = new();
    // The name each row's property had in the original list, or null for a row the user added
    private readonly List<string?> _originalNames = new();
    private bool _updating;

    private readonly TextBox _listName = new() { MinWidth = 260 };
    private readonly EditableGrid _properties;
    private readonly ComboBox _idProperty = new() { MinWidth = 180 };
    private readonly ComboBox _displayProperty = new() { MinWidth = 180 };

    /// <param name="listData">The list to edit, or <see cref="ListData.EMPTY"/> for a new one.</param>
    /// <param name="existing">The lists there are, whose names a new list must not repeat.</param>
    public ListDesigner(ListData? listData, IEnumerable<ListData> existing)
    {
        _listDataOriginal = listData ?? ListData.EMPTY;
        _existing = existing.Select(list => list.ListDef).ToList();
        Title = "List Designer";
        Width = 480;
        Height = 460;
        MinWidth = 380;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        foreach (var type in ListPropertyType.ListPropertyTypes(_existing))
        {
            if (type.AnnotationType != AnnotationDef.AnnotationType.value_list)
                _types[type.Label] = type;
        }
        _properties = new EditableGrid(new[]
        {
            new EditableGridColumn("Property Name"),
            new EditableGridColumn("Property Type", "*", _types.Keys.ToList()),
        });
        _properties.CellsChanged += (_, _) =>
        {
            if (!_updating)
                UpdatePropertyChoices();
        };
        var delete = new Button { Content = "Delete" };
        ToolTip.SetTip(delete, "Delete the property of the current row");
        delete.Click += (_, _) => DeleteCurrentProperty();

        var save = new Button { Content = "Save", MinWidth = 80 };
        save.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);

        var top = new StackPanel { Spacing = 4, Margin = new Thickness(10, 10, 10, 4) };
        top.Children.Add(new TextBlock { Text = "List name:" });
        top.Children.Add(_listName);
        top.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { delete } });

        var bottom = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto"),
            Margin = new Thickness(10, 4, 10, 10),
        };
        AddCell(bottom, new TextBlock { Text = "ID property", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4) }, 0, 0);
        AddCell(bottom, _idProperty, 0, 1);
        AddCell(bottom, new TextBlock { Text = "Display property", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4) }, 1, 0);
        AddCell(bottom, _displayProperty, 1, 1);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        Grid.SetColumnSpan(buttons, 3);
        AddCell(bottom, buttons, 2, 0);
        _idProperty.Margin = _displayProperty.Margin = new Thickness(0, 0, 0, 4);

        var panel = new DockPanel();
        DockPanel.SetDock(top, PanelDock.Top);
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        panel.Children.Add(top);
        panel.Children.Add(bottom);
        panel.Children.Add(new Border { Margin = new Thickness(10, 0), Child = _properties });
        Content = panel;

        SetListDef(_listDataOriginal.ListDef);
    }

    private static void AddCell(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    private void SetListDef(ListDef listDef)
    {
        _listName.Text = listDef.Name;
        _listName.IsReadOnly = !string.IsNullOrEmpty(listDef.Name);
        _originalNames.Clear();
        _originalNames.AddRange(listDef.Properties.Select(property => (string?)property.Name));
        _updating = true;
        try
        {
            _properties.SetRows(listDef.Properties.Select(property => new[] { property.Name, TypeText(property.ListPropertyType) }));
        }
        finally
        {
            _updating = false;
        }
        SetPropertyChoices(_idProperty, listDef.IdProperty);
        SetPropertyChoices(_displayProperty, listDef.DisplayProperty);
    }

    private string TypeText(ListPropertyType type)
    {
        // A lookup into a list that is gone is still a type the property has
        if (!_types.ContainsKey(type.Label))
            _types[type.Label] = type;
        return type.Label;
    }

    private void DeleteCurrentProperty()
    {
        int row = _properties.CurrentCell.Row;
        if (row >= _properties.RowCount - 1)
            return;
        if (row < _originalNames.Count)
            _originalNames.RemoveAt(row);
        _properties.DeleteCurrentRow();
    }

    private void UpdatePropertyChoices()
    {
        SetPropertyChoices(_idProperty, _idProperty.SelectedItem as string);
        SetPropertyChoices(_displayProperty, _displayProperty.SelectedItem as string);
    }

    /// <summary>
    /// As ListDesigner.PopulatePropertyDropdown: nothing, then the names of the properties, keeping the
    /// choice made, even of a property no longer there.
    /// </summary>
    private void SetPropertyChoices(ComboBox comboBox, string? currentValue)
    {
        var items = new List<string> { string.Empty };
        items.AddRange(PropertyNames().Where(name => name.Length > 0).Distinct());
        if (!string.IsNullOrEmpty(currentValue) && !items.Contains(currentValue))
            items.Add(currentValue);
        comboBox.ItemsSource = items;
        comboBox.SelectedItem = string.IsNullOrEmpty(currentValue) ? string.Empty : currentValue;
    }

    private IEnumerable<string> PropertyNames() => _properties.Rows.Select(row => row[COLUMN_NAME]);

    /// <summary>The property each row defines; a row with nothing in it defines <see cref="AnnotationDef.EMPTY"/>.</summary>
    private IList<AnnotationDef> PropertyDefs()
    {
        return _properties.Rows.Select(row =>
        {
            var annotationDef = AnnotationDef.EMPTY;
            if (row[COLUMN_NAME].Length > 0)
                annotationDef = (AnnotationDef)annotationDef.ChangeName(row[COLUMN_NAME]);
            if (row[COLUMN_TYPE].Length > 0 && _types.TryGetValue(row[COLUMN_TYPE], out var type))
                annotationDef = annotationDef.ChangeType(type.AnnotationType).ChangeLookup(type.Lookup);
            return annotationDef;
        }).ToList();
    }

    /// <summary>The list as designed, as ListDesigner.GetListDef.</summary>
    public ListData GetListDef()
    {
        var listDef = new ListDef(_listName.Text ?? string.Empty);
        listDef = listDef.ChangeProperties(PropertyDefs().Where(def => !string.IsNullOrEmpty(def.Name)));
        listDef = listDef.ChangeIdProperty(_idProperty.SelectedItem as string);
        listDef = listDef.ChangeDisplayProperty(_displayProperty.SelectedItem as string);
        if (_listDataOriginal.RowCount == 0)
            return new ListData(listDef);
        var rows = _properties.Rows;
        var columnNameMap = new Dictionary<string, string>();
        for (int i = 0; i < rows.Count && i < _originalNames.Count; i++)
        {
            if (!string.IsNullOrEmpty(_originalNames[i]))
                columnNameMap[rows[i][COLUMN_NAME]] = _originalNames[i]!;
        }
        return _listDataOriginal.ChangeListDef(listDef, columnNameMap);
    }

    /// <summary>As ListDesigner.OkDialog, with its messages.</summary>
    private void OkDialog()
    {
        var name = _listName.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            ShowError("List name cannot be empty.", _listName);
            return;
        }
        if (name != _listDataOriginal.ListName && _existing.Any(listDef => listDef.Name == name))
        {
            ShowError(string.Format("There is already a list named '{0}'.", name), _listName);
            return;
        }
        var propertyNames = new HashSet<string>();
        var propertyDefs = PropertyDefs();
        for (int i = 0; i < propertyDefs.Count; i++)
        {
            if (Equals(AnnotationDef.EMPTY, propertyDefs[i]))
                continue;
            var propertyName = propertyDefs[i].Name;
            if (string.IsNullOrEmpty(propertyName) || !propertyNames.Add(propertyName))
            {
                _properties.SetCurrentCell(COLUMN_NAME, i);
                ShowError(string.IsNullOrEmpty(propertyName) ? "Name cannot be blank" : "Duplicate property name", _properties);
                return;
            }
        }
        foreach (var comboBox in new[] { _idProperty, _displayProperty })
        {
            if (comboBox.SelectedItem is string property && property.Length > 0 && !propertyNames.Contains(property))
            {
                ShowError("No such property", comboBox);
                return;
            }
        }
        ListData listData;
        try
        {
            listData = GetListDef();
        }
        catch (Exception e)
        {
            ShowError("There was an error trying to apply this list definition to the original data:" + Environment.NewLine + e.Message, _properties);
            return;
        }
        Close(listData);
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}

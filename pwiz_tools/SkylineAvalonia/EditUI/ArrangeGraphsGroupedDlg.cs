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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using pwiz.Skyline.Properties;
using Pwiz.Gui.Dialogs;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>How graphs are dealt into groups: each group filled in turn, or one graph to each group in turn.</summary>
internal enum GroupGraphsType { separated, distributed }

/// <summary>How the groups are laid out: in rows and columns close to square, in one row, or in one column.</summary>
internal enum DisplayGraphsType { Tiled, Row, Column }

/// <summary>The order the graphs are dealt in: as they are placed, or as Skyline lists them, or by run time.</summary>
internal enum GroupGraphsOrder { Position, Document, Acquired_Time }

/// <summary>What <see cref="ArrangeGraphsGroupedDlg"/> chose, for the main window to arrange its graphs by.</summary>
internal sealed record GroupedArrangement(int Groups, GroupGraphsType GroupType, DisplayGraphsType DisplayType,
                                          GroupGraphsOrder GroupOrder, bool Reversed);

/// <summary>
/// As Skyline's ArrangeGraphsGroupedDlg: how many panes to arrange the graphs in, how to deal them among the
/// panes, how to lay the panes out and in what order to take the graphs. Remembered in the settings Skyline
/// keeps them in, and closes with the arrangement, or null when cancelled.
/// </summary>
internal sealed class ArrangeGraphsGroupedDlg : Window
{
    private static readonly (DisplayGraphsType Value, string Text)[] DISPLAY_TYPES =
    {
        (DisplayGraphsType.Tiled, "Tiled"), (DisplayGraphsType.Row, "Row"), (DisplayGraphsType.Column, "Column"),
    };
    private static readonly (GroupGraphsOrder Value, string Text)[] ORDERS =
    {
        (GroupGraphsOrder.Position, "Position"), (GroupGraphsOrder.Document, "Document"),
        (GroupGraphsOrder.Acquired_Time, "Acquired Time"),
    };

    private readonly int _countGraphs;
    private readonly TextBox _groups = new() { Width = 100, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly RadioButton _separate = new() { Content = "Separate graphs into groups", GroupName = "GroupType" };
    private readonly RadioButton _distribute = new() { Content = "Distribute graphs among groups", GroupName = "GroupType" };
    private readonly ComboBox _display = new() { Width = 120 };
    private readonly ComboBox _order = new() { Width = 120 };
    private readonly CheckBox _reversed = new() { Content = "Reversed" };

    public ArrangeGraphsGroupedDlg(int countGraphs)
    {
        _countGraphs = countGraphs;
        Title = "Arrange Graphs Grouped";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var settings = Settings.Default;
        _groups.Text = settings.ArrangeGraphsGroups.ToString(CultureInfo.CurrentCulture);
        (ParseEnum(settings.ArrangeGraphsType, GroupGraphsType.separated) == GroupGraphsType.distributed ? _distribute : _separate).IsChecked = true;
        _display.ItemsSource = DISPLAY_TYPES.Select(type => type.Text).ToList();
        _display.SelectedIndex = Array.FindIndex(DISPLAY_TYPES, type => type.Value == ParseEnum(settings.DisplayGraphsType, DisplayGraphsType.Tiled));
        _order.ItemsSource = ORDERS.Select(order => order.Text).ToList();
        _order.SelectedIndex = Array.FindIndex(ORDERS, order => order.Value == ParseEnum(settings.ArrangeGraphsOrder, GroupGraphsOrder.Position));
        _reversed.IsChecked = settings.ArrangeGraphsReversed;

        var ok = new Button { Content = "OK", IsDefault = true, Width = 87 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 87 };
        cancel.Click += (_, _) => Close(null);

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Group panes:" });
        fields.Children.Add(_groups);
        fields.Children.Add(new StackPanel { Margin = new Thickness(0, 10, 0, 0), Children = { _separate, _distribute } });
        fields.Children.Add(new TextBlock { Text = "Display:", Margin = new Thickness(0, 10, 0, 0) });
        fields.Children.Add(_display);
        fields.Children.Add(new TextBlock { Text = "Sort order:", Margin = new Thickness(0, 10, 0, 0) });
        fields.Children.Add(_order);
        fields.Children.Add(_reversed);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(24, 16, 0, 0), Children = { ok, cancel } };
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
    }

    private static T ParseEnum<T>(string? text, T defaultValue) where T : struct, Enum
    {
        return Enum.TryParse(text, out T value) ? value : defaultValue;
    }

    private void OkDialog()
    {
        if (!int.TryParse(_groups.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int groups) ||
            groups < 1 || groups > _countGraphs)
        {
            _ = MessageDialog.ShowAsync(this, string.Format(CultureInfo.CurrentCulture,
                "Group panes must be a whole number from 1 to {0}.", _countGraphs), Title ?? string.Empty);
            return;
        }
        var groupType = _distribute.IsChecked == true ? GroupGraphsType.distributed : GroupGraphsType.separated;
        var displayType = DISPLAY_TYPES[Math.Max(0, _display.SelectedIndex)].Value;
        var order = ORDERS[Math.Max(0, _order.SelectedIndex)].Value;
        bool reversed = _reversed.IsChecked == true;

        var settings = Settings.Default;
        settings.ArrangeGraphsGroups = groups;
        settings.ArrangeGraphsType = groupType.ToString();
        settings.DisplayGraphsType = displayType.ToString();
        settings.ArrangeGraphsOrder = order.ToString();
        // As Skyline: only for the document order, or later arrangements would flip the order back and forth
        if (order == GroupGraphsOrder.Document)
            settings.ArrangeGraphsReversed = reversed;
        Close(new GroupedArrangement(groups, groupType, displayType, order, reversed));
    }
}

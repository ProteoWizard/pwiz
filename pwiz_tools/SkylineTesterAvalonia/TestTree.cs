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
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace pwiz.SkylineTesterAvalonia;

/// <summary>
/// The tree of tests with a check box on each node, drawn as a list of the rows that show, each
/// indented by its depth with an expander before it, as SkylineAvalonia's Targets tree is. A list makes
/// rows only for what is in view, where a TreeView lays out every row of an expanded node.
/// </summary>
internal sealed class TestTree : UserControl
{
    private const double INDENT = 16;

    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Single };
    private readonly AvaloniaList<TestNode> _rows = new();
    private TestNode? _root;

    public TestTree()
    {
        _list.ItemsSource = _rows;
        _list.ItemTemplate = new FuncDataTemplate<TestNode>((_, _) => CreateRowView(), true);
        _list.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        _list.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is TestNode node)
                SetExpanded(node, !node.IsExpanded);
        };
        Content = _list;
    }

    /// <summary>The node above all the tests, shown expanded.</summary>
    public TestNode? Root
    {
        get => _root;
        set
        {
            _root = value;
            _rows.Clear();
            if (value == null)
                return;
            _rows.Add(value);
            SetExpanded(value, true);
        }
    }

    public void SetExpanded(TestNode node, bool expanded)
    {
        if (!node.HasChildren || node.IsExpanded == expanded)
            return;
        int index = _rows.IndexOf(node);
        if (expanded)
        {
            node.IsExpanded = true;
            if (index >= 0)
                _rows.InsertRange(index + 1, VisibleDescendants(node));
        }
        else
        {
            if (index >= 0)
                _rows.RemoveRange(index + 1, CountVisibleDescendants(index));
            node.IsExpanded = false;
        }
    }

    private static List<TestNode> VisibleDescendants(TestNode node)
    {
        var rows = new List<TestNode>();
        AddVisibleDescendants(node, rows);
        return rows;
    }

    private static void AddVisibleDescendants(TestNode node, List<TestNode> rows)
    {
        if (!node.IsExpanded)
            return;
        foreach (var child in node.Children)
        {
            rows.Add(child);
            AddVisibleDescendants(child, rows);
        }
    }

    // The rows after this one that are under it, all deeper than it
    private int CountVisibleDescendants(int index)
    {
        int depth = _rows[index].Depth;
        int end = index + 1;
        while (end < _rows.Count && _rows[end].Depth > depth)
            end++;
        return end - index - 1;
    }

    // Space checks or unchecks the selected node; Right and Left expand and collapse it
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || _list.SelectedItem is not TestNode node)
            return;
        switch (e.Key)
        {
            case Key.Space:
                node.IsChecked = node.IsChecked != true;
                e.Handled = true;
                break;
            case Key.Right:
                SetExpanded(node, true);
                e.Handled = true;
                break;
            case Key.Left:
                SetExpanded(node, false);
                e.Handled = true;
                break;
        }
    }

    // A row: the indent, the expander, the check box and the name. Rows are reused as the list
    // scrolls, so everything that differs between nodes is bound to the row's node.
    private Control CreateRowView()
    {
        var expander = new TextBlock
        {
            Width = INDENT,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            [!TextBlock.TextProperty] = new Binding(nameof(TestNode.ExpanderGlyph)),
        };
        expander.PointerPressed += (sender, e) =>
        {
            if ((sender as Control)?.DataContext is TestNode node)
            {
                SetExpanded(node, !node.IsExpanded);
                e.Handled = true;
            }
        };
        var checkBox = new CheckBox
        {
            MinWidth = 0,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            [!CheckBox.IsCheckedProperty] = new Binding(nameof(TestNode.IsChecked)) { Mode = BindingMode.TwoWay },
        };
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            [!MarginProperty] = new Binding(nameof(TestNode.Depth))
            {
                Converter = new FuncValueConverter<int, Thickness>(depth => new Thickness(depth * INDENT, 0, 0, 0)),
            },
        };
        panel.Children.Add(new Panel { Width = INDENT, Children = { expander } });
        panel.Children.Add(checkBox);
        panel.Children.Add(new TextBlock { VerticalAlignment = VerticalAlignment.Center, [!TextBlock.TextProperty] = new Binding(nameof(TestNode.Text)) });
        return panel;
    }
}

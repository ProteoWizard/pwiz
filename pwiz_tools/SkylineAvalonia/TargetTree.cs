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
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// The Targets tree, drawn as a list of the rows that show, each indented by its depth with an
/// expander before it. A list makes rows only for what is in view however many nodes are expanded,
/// where a TreeView lays out every row of an expanded node, which takes seconds for thousands.
/// </summary>
internal sealed class TargetTree : UserControl
{
    private const double INDENT = 16;
    // As SrmTreeNode.ANNOTATION_WIDTH: the size of the triangle that marks a node with annotations
    private const double ANNOTATION_WIDTH = 5;

    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple };
    private readonly AvaloniaList<TargetNode> _rows = new();
    private IReadOnlyList<TargetNode> _roots = Array.Empty<TargetNode>();

    public TargetTree()
    {
        _list.ItemsSource = _rows;
        _list.ItemTemplate = new FuncDataTemplate<TargetNode>((node, _) => CreateRowView(node), true);
        _list.SelectionChanged += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
        _list.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        _list.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is TargetNode node)
                SetExpanded(node, !node.IsExpanded);
        };
        Content = _list;
    }

    public event EventHandler? SelectionChanged;

    /// <summary>The nodes at the top of the tree, all collapsed when set.</summary>
    public IReadOnlyList<TargetNode> Roots
    {
        get => _roots;
        set
        {
            _roots = value;
            _rows.Clear();
            _rows.AddRange(value);
        }
    }

    /// <summary>
    /// Shows the nodes of a changed document in place of these, expanding the nodes that were expanded
    /// and selecting those that were selected, where the document still has them.
    /// </summary>
    public void ReplaceRoots(IReadOnlyList<TargetNode> roots)
    {
        var expandedPaths = _rows.Where(node => node.IsExpanded).Select(node => node.Path).ToList();
        var selectedPaths = SelectedNodes.Select(node => node.Path).ToList();
        Roots = roots;
        foreach (var path in expandedPaths)
        {
            if (Reveal(path) is { } node)
                SetExpanded(node, true);
        }
        Select(selectedPaths.Select(Reveal).OfType<TargetNode>().ToList());
    }

    /// <summary>
    /// The nodes expanded, the nodes selected and the row at the top, in the text <see cref="TreeStateFormat"/>
    /// describes, which Skyline saves for its Targets tree in a ".sky.view".
    /// </summary>
    public string GetTreeState()
    {
        string expansion = TreeStateFormat.GetExpansionString(_roots, node => node.IsExpanded, node => node.Children);
        int selectedIndex = SelectedNode != null ? _rows.IndexOf(SelectedNode) : -1;
        var selectionIndices = SelectedNodes.Select(node => _rows.IndexOf(node)).Where(i => i >= 0).OrderBy(i => i);
        string selection = TreeStateFormat.GetMultipleSelectionString(selectedIndex, selectionIndices);
        return string.Join(TreeStateFormat.SEPARATOR.ToString(), expansion, selection,
            TopRowIndex().ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Expands and selects the nodes <paramref name="treeState"/> names, in the text <see cref="TreeStateFormat"/>
    /// describes, and scrolls the row it names to the top, or else to the node selected; nothing for text not in
    /// that form.
    /// </summary>
    public void RestoreTreeState(string treeState)
    {
        var parts = treeState.Split(TreeStateFormat.SEPARATOR);
        if (parts.Length < 3)
            return;
        try
        {
            TreeStateFormat.TraverseExpansionString(parts[0], _roots.ToList(), node => node.Children.ToList(),
                node =>
                {
                    if (node.HasChildren)
                        node.IsExpanded = true;
                });
            ShowExpandedRows();
            int selectedIndex = TreeStateFormat.ParseMultipleSelectionString(parts[1], _rows.Count, out var selectionIndices);
            if (selectedIndex >= 0)
            {
                var selected = new List<TargetNode> { _rows[selectedIndex] };
                selected.AddRange(selectionIndices.Where(i => i != selectedIndex).Select(i => _rows[i]));
                Select(selected);
            }
            if (int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int topIndex) &&
                topIndex >= 0 && topIndex < _rows.Count)
                Dispatcher.UIThread.Post(() => ScrollToTop(topIndex), DispatcherPriority.Loaded);
        }
        catch (FormatException)
        {
        }
    }

    /// <summary>Scrolls the row at this index to the top of the list, or as near it as the list scrolls.</summary>
    private void ScrollToTop(int rowIndex)
    {
        if (rowIndex >= _rows.Count || _list.FindDescendantOfType<ScrollViewer>() is not { } scrollViewer)
            return;
        _list.ScrollIntoView(rowIndex);
        _list.UpdateLayout();
        var position = _list.ContainerFromIndex(rowIndex)?.TranslatePoint(default, scrollViewer);
        if (position.HasValue)
            scrollViewer.Offset = new Vector(scrollViewer.Offset.X, Math.Max(0, scrollViewer.Offset.Y + position.Value.Y));
    }

    /// <summary>The index of the first row in view, or 0 when the list shows none.</summary>
    private int TopRowIndex()
    {
        int top = int.MaxValue;
        foreach (var container in _list.GetRealizedContainers())
        {
            var position = container.TranslatePoint(default, _list);
            if (position.HasValue && position.Value.Y + container.Bounds.Height > 0)
                top = Math.Min(top, _list.IndexFromContainer(container));
        }
        return top == int.MaxValue || top < 0 ? 0 : top;
    }

    /// <summary>The nodes that show, top to bottom.</summary>
    public IReadOnlyList<TargetNode> Rows => _rows;

    /// <summary>The node the properties show: the one selected first.</summary>
    public TargetNode? SelectedNode => _list.SelectedItem as TargetNode;

    public IReadOnlyList<TargetNode> SelectedNodes => _list.SelectedItems?.OfType<TargetNode>().ToList()
                                                       ?? (IReadOnlyList<TargetNode>)Array.Empty<TargetNode>();

    /// <summary>Selects these nodes, which must show, and scrolls to the first.</summary>
    public void Select(IReadOnlyList<TargetNode> nodes)
    {
        var selected = _list.SelectedItems;
        if (selected == null)
            return;
        selected.Clear();
        foreach (var node in nodes)
            selected.Add(node);
        if (nodes.Count > 0)
            _list.ScrollIntoView(nodes[0]);
    }

    /// <summary>Selects every node that shows, as Edit > Select All does in Skyline.</summary>
    public void SelectAll()
    {
        Select(_rows.ToList());
    }

    /// <summary>
    /// The node at this path, expanding those above it so it shows, as Skyline does when something
    /// selects a node; null when the document has no such node.
    /// </summary>
    public TargetNode? Reveal(IdentityPath path)
    {
        IReadOnlyList<TargetNode> level = _roots;
        TargetNode? node = null;
        for (int depth = 0; depth < path.Length; depth++)
        {
            if (node != null)
                SetExpanded(node, true);
            var pathTo = path.GetPathTo(depth);
            node = level.FirstOrDefault(n => Equals(n.Path, pathTo));
            if (node == null)
                return null;
            level = node.Children;
        }
        return node;
    }

    /// <summary>Shows or hides a node's children, keeping the expanded state of those under it.</summary>
    public void SetExpanded(TargetNode node, bool expanded)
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

    /// <summary>
    /// Collapses the nodes at a depth and under it, so 1 collapses the proteins, 2 the peptides and 3 the precursors,
    /// keeping the selected nodes which still show selected.
    /// </summary>
    public void CollapseFromDepth(int depth)
    {
        var selected = SelectedNodes;
        foreach (var root in _roots)
            root.CollapseFromDepth(depth);
        ShowExpandedRows();
        Select(selected.Where(node => node.Depth < depth).ToList());
    }

    /// <summary>
    /// Expands every node above a depth, so 1 shows the peptides, 2 the precursors and 3 the transitions,
    /// keeping the selection.
    /// </summary>
    public void ExpandToDepth(int depth)
    {
        var selected = SelectedNodes;
        foreach (var root in _roots)
            root.ExpandToDepth(depth);
        ShowExpandedRows();
        Select(selected);
    }

    private void ShowExpandedRows()
    {
        var rows = new List<TargetNode>();
        foreach (var root in _roots)
        {
            rows.Add(root);
            rows.AddRange(VisibleDescendants(root));
        }
        _rows.Clear();
        _rows.AddRange(rows);
    }

    private static List<TargetNode> VisibleDescendants(TargetNode node)
    {
        var rows = new List<TargetNode>();
        AddVisibleDescendants(node, rows);
        return rows;
    }

    private static void AddVisibleDescendants(TargetNode node, List<TargetNode> rows)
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

    // Right expands, or moves to the first child; Left collapses, or moves to the parent
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || SelectedNode is not { } node)
            return;
        if (e.Key == Key.Right)
        {
            if (node.HasChildren && !node.IsExpanded)
                SetExpanded(node, true);
            else if (node.IsExpanded && node.Children.Count > 0)
                Select(new[] { node.Children[0] });
            e.Handled = true;
        }
        else if (e.Key == Key.Left)
        {
            if (node.IsExpanded)
                SetExpanded(node, false);
            else if (node.Depth > 0)
            {
                int index = _rows.IndexOf(node);
                while (index > 0 && _rows[index].Depth >= node.Depth)
                    index--;
                Select(new[] { _rows[index] });
            }
            e.Handled = true;
        }
    }

    // A row: the indent, the expander, the icon and the text. Rows are reused as the list scrolls,
    // so everything that differs between nodes is bound to the row's node.
    private Control CreateRowView(TargetNode _)
    {
        var expander = new TextBlock
        {
            Width = INDENT,
            TextAlignment = Avalonia.Media.TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Avalonia.Media.Brushes.Transparent,
            [!TextBlock.TextProperty] = new Binding(nameof(TargetNode.ExpanderGlyph)),
        };
        expander.PointerPressed += (sender, e) =>
        {
            if ((sender as Control)?.DataContext is TargetNode node)
            {
                SetExpanded(node, !node.IsExpanded);
                e.Handled = true;
            }
        };
        var expanderSlot = new Panel { Width = INDENT, Children = { expander } };
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            [!MarginProperty] = new Binding(nameof(TargetNode.Depth))
            {
                Converter = new Avalonia.Data.Converters.FuncValueConverter<int, Thickness>(depth => new Thickness(depth * INDENT, 0, 0, 0)),
            },
        };
        panel.Children.Add(expanderSlot);
        panel.Children.Add(new Image { Width = 16, Height = 16, [!Image.SourceProperty] = new Binding(nameof(TargetNode.Icon)) });
        // The text, with Skyline's triangle at its top right corner when the node has annotations
        panel.Children.Add(new AnnotatedText
        {
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0, 0, ANNOTATION_WIDTH, 0),
            [!PeptideTextBlock.TextRunsProperty] = new Binding(nameof(TargetNode.TextRuns)),
            [!AnnotatedText.HasAnnotationsProperty] = new Binding(nameof(TargetNode.HasAnnotations)),
            [!AnnotatedText.AnnotationBrushProperty] = new Binding(nameof(TargetNode.AnnotationBrush)),
        });
        return panel;
    }

    /// <summary>
    /// A node's text, with the triangle Skyline draws at the top right corner of the text of a node with
    /// annotations. The triangle is drawn where the text ends, whatever width the row gives the text.
    /// </summary>
    private sealed class AnnotatedText : PeptideTextBlock
    {
        public static readonly StyledProperty<bool> HasAnnotationsProperty =
            AvaloniaProperty.Register<AnnotatedText, bool>(nameof(HasAnnotations));
        public static readonly StyledProperty<Avalonia.Media.IBrush?> AnnotationBrushProperty =
            AvaloniaProperty.Register<AnnotatedText, Avalonia.Media.IBrush?>(nameof(AnnotationBrush));

        static AnnotatedText()
        {
            AffectsRender<AnnotatedText>(HasAnnotationsProperty, AnnotationBrushProperty);
        }

        public bool HasAnnotations
        {
            get => GetValue(HasAnnotationsProperty);
            set => SetValue(HasAnnotationsProperty, value);
        }

        public Avalonia.Media.IBrush? AnnotationBrush
        {
            get => GetValue(AnnotationBrushProperty);
            set => SetValue(AnnotationBrushProperty, value);
        }

        protected override void RenderTextLayout(Avalonia.Media.DrawingContext context, Point origin)
        {
            base.RenderTextLayout(context, origin);
            if (!HasAnnotations || AnnotationBrush == null)
                return;
            double right = origin.X + TextLayout.Width + ANNOTATION_WIDTH;
            var triangle = new Avalonia.Media.StreamGeometry();
            using (var geometry = triangle.Open())
            {
                geometry.BeginFigure(new Point(right - ANNOTATION_WIDTH, origin.Y), true);
                geometry.LineTo(new Point(right, origin.Y));
                geometry.LineTo(new Point(right, origin.Y + ANNOTATION_WIDTH));
                geometry.EndFigure(true);
            }
            context.DrawGeometry(AnnotationBrush, null, triangle);
        }
    }
}

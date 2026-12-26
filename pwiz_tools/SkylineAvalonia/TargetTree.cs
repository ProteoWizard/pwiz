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
using pwiz.Skyline.Model.Results;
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
    private int _replicateIndex;
    private bool _showBestReplicate;
    private NormalizeOption? _normalizeOption;
    // Over the row of the node being renamed
    private readonly TextBox _rename = new()
    {
        PlaceholderText = "Name",
        IsVisible = false,
        MinHeight = 0,
        Padding = new Thickness(2, 0),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        MinWidth = 160,
    };
    private TargetNode? _renamedNode;

    private const double DRAG_THRESHOLD = 6;
    // The targets the mouse went down on, where it did, and whether it has moved far enough to drag them
    private IReadOnlyList<TargetNode> _pressed = Array.Empty<TargetNode>();
    private Point _pressedPoint;
    private bool _isDragging;
    // Above the target the dragged ones would go before
    private readonly Border _dropLine = new()
    {
        Height = 2,
        Background = Avalonia.Media.Brushes.DodgerBlue,
        IsVisible = false,
        IsHitTestVisible = false,
        VerticalAlignment = VerticalAlignment.Top,
    };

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
        DockPanel.SetDock(NewTarget, PanelDock.Bottom);
        NewTarget.Left += () => _list.Focus();
        NewTarget.GotFocus += (_, _) => _list.SelectedItems?.Clear();
        _list.AddHandler(TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);
        _rename.AddHandler(KeyDownEvent, OnRenameKeyDown, RoutingStrategies.Tunnel);
        _rename.LostFocus += (_, _) => EndRename(true);
        Content = new DockPanel { Children = { NewTarget, new Panel { Children = { _list, _rename, _dropLine } } } };
        _list.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        _list.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel, true);
        _list.AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel, true);
        _list.PointerCaptureLost += (_, _) => EndDrag();
    }

    /// <summary>Where the user types a target to add after the last one.</summary>
    public NewTargetBox NewTarget { get; } = new();

    /// <summary>Scrolls to the last of the targets.</summary>
    public void ScrollToEnd()
    {
        if (_rows.Count > 0)
            _list.ScrollIntoView(_rows.Count - 1);
    }

    public event EventHandler? SelectionChanged;

    /// <summary>Raised with the new name of a protein or peptide list, when the user has typed one.</summary>
    public event Action<TargetNode, string>? Renamed;

    /// <summary>
    /// Raised with the targets the user has dragged, and the path of the one they are dropped on, the root's after the
    /// last of the proteins.
    /// </summary>
    public event Action<IReadOnlyList<TargetNode>, IdentityPath>? Dropped;

    /// <summary>The row of the target selected, or the tree itself when none is in view, for a menu to open at.</summary>
    public Control SelectedRow => _list.SelectedItem is { } node && _list.ContainerFromItem(node) is { } row ? row : _list;

    /// <summary>Gives the data tip of the target at a path, shown when the mouse rests on it.</summary>
    public Func<IdentityPath, Control?>? GetTip { get; set; }

    /// <summary>
    /// What a key pressed on the tree goes to: the box for a new target, or the one for a new name, while the user types
    /// in it, else the list of the targets.
    /// </summary>
    public Control KeyTarget => _rename.IsVisible ? _rename : NewTarget.IsFocused ? NewTarget : _list;

    /// <summary>The nodes at the top of the tree, all collapsed when set.</summary>
    public IReadOnlyList<TargetNode> Roots
    {
        get => _roots;
        set
        {
            // As SequenceTree: another document starts with the ratios to its first standard
            if (value.Count > 0 && (_roots.Count == 0 || !ReferenceEquals(value[0].Display.DocumentId, _roots[0].Display.DocumentId)))
                _normalizeOption = null;
            _roots = value;
            _rows.Clear();
            _rows.AddRange(value);
            ChangeDisplay();
        }
    }

    /// <summary>The replicate whose results the nodes show, unless they show the best of each peptide.</summary>
    public int ReplicateIndex
    {
        get => _replicateIndex;
        set
        {
            _replicateIndex = value;
            ChangeDisplay();
        }
    }

    /// <summary>Whether the nodes show the results of the best replicate of each peptide.</summary>
    public bool ShowBestReplicate
    {
        get => _showBestReplicate;
        set
        {
            _showBestReplicate = value;
            ChangeDisplay();
        }
    }

    /// <summary>What the ratios of the nodes are to. One the tree cannot show is ignored.</summary>
    public NormalizeOption? NormalizeOption
    {
        get => _roots.Count > 0 ? _roots[0].Display.NormalizeOption : _normalizeOption;
        set
        {
            if (!TargetDisplay.IsSupported(value))
                return;
            _normalizeOption = value;
            ChangeDisplay();
        }
    }

    private void ChangeDisplay()
    {
        if (_roots.Count == 0 || !_roots[0].Display.Change(_replicateIndex, _showBestReplicate, _normalizeOption))
            return;
        foreach (var root in _roots)
            root.RefreshResults();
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

    /// <summary>
    /// Shows the selected nodes down to a depth, as SequenceTree.ExpandSelection, so 0 collapses them, 1 shows the
    /// peptides of the proteins, 2 the precursors and 3 the transitions. The nodes shown are selected with them.
    /// </summary>
    public void ExpandSelection(int depth)
    {
        var selected = SelectedNodes.ToHashSet();
        foreach (var node in SelectedNodes.OrderByDescending(node => node.Depth))
        {
            if (node.Depth >= depth)
            {
                node.IsExpanded = false;
                continue;
            }
            node.ExpandToDepth(depth);
            node.CollapseFromDepth(depth + 1);
            selected.UnionWith(VisibleDescendants(node));
        }
        ShowExpandedRows();
        Select(_rows.Where(selected.Contains).ToList());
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
        if (e.KeyModifiers != KeyModifiers.None)
            return;
        // The box for a new target comes after the last of the targets
        if (e.Key == Key.End || e.Key == Key.Down && (_rows.Count == 0 || ReferenceEquals(SelectedNode, _rows[^1])))
        {
            NewTarget.Focus();
            e.Handled = true;
            return;
        }
        if (SelectedNode is not { } node)
            return;
        if (e.Key == Key.F2)
        {
            BeginRename(node.Text);
            e.Handled = true;
            return;
        }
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

    private static TargetNode? NodeOf(object? source) => (source as Control)?.DataContext as TargetNode;

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = Array.Empty<TargetNode>();
        if (!e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed || e.KeyModifiers != KeyModifiers.None || NodeOf(e.Source) is not { } node)
            return;
        // The click that starts a drag leaves only its own node selected
        _pressed = SelectedNodes.Contains(node) ? SelectedNodes : new[] { node };
        _pressedPoint = e.GetPosition(_list);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed.Count == 0)
            return;
        var point = e.GetPosition(_list);
        if (!_isDragging)
        {
            if (Math.Abs(point.Y - _pressedPoint.Y) < DRAG_THRESHOLD || !CanDrag(_pressed))
                return;
            _isDragging = true;
        }
        var target = NodeAt(point);
        bool canDrop = GetDropPath(_pressed, target) != null;
        Cursor = new Cursor(canDrop ? StandardCursorType.DragMove : StandardCursorType.No);
        var top = canDrop && target != null ? _list.ContainerFromItem(target)?.TranslatePoint(default, _list) : null;
        _dropLine.IsVisible = top.HasValue;
        _dropLine.Margin = new Thickness(0, top?.Y ?? 0, 0, 0);
        if (_list.FindDescendantOfType<ScrollViewer>() is { } scrollViewer)
        {
            if (point.Y < DRAG_THRESHOLD)
                scrollViewer.LineUp();
            else if (point.Y > _list.Bounds.Height - DRAG_THRESHOLD)
                scrollViewer.LineDown();
        }
        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var nodes = _pressed;
        bool isDrop = _isDragging;
        EndDrag();
        if (!isDrop)
            return;
        e.Handled = true;
        Drop(nodes, NodeAt(e.GetPosition(_list)));
    }

    private void EndDrag()
    {
        _pressed = Array.Empty<TargetNode>();
        _isDragging = false;
        _dropLine.IsVisible = false;
        Cursor = null;
    }

    private TargetNode? NodeAt(Point point) => NodeOf(_list.InputHitTest(point));

    /// <summary>Drops targets on another, as the user does with the mouse, where that is allowed.</summary>
    /// <param name="nodes">The targets dragged.</param>
    /// <param name="target">The target under the mouse, or null below the last one.</param>
    public void Drop(IReadOnlyList<TargetNode> nodes, TargetNode? target)
    {
        if (CanDrag(nodes) && GetDropPath(nodes, target) is { } path)
            Dropped?.Invoke(nodes, path);
    }

    // As SkylineWindow.sequenceTree_ItemDrag: proteins and lists, or peptides in lists
    private static bool CanDrag(IReadOnlyList<TargetNode> nodes)
    {
        return nodes.All(node => node.DocNode is PeptideGroupDocNode) ||
               nodes.All(node => node.DocNode is PeptideDocNode { Peptide: { FastaSequence: null, IsDecoy: false } });
    }

    // As SkylineWindow.GetDropTarget: a protein goes before the one it is dropped on, or after the one it is dropped
    // inside of; a peptide goes before a peptide of a list, or to the end of a list. Null for no such place, or for one
    // of the dragged targets itself.
    private IdentityPath? GetDropPath(IReadOnlyList<TargetNode> nodes, TargetNode? target)
    {
        if (target != null && nodes.Any(node => target.Path.Length >= node.Path.Length && Equals(node.Path, target.Path.GetPathTo(node.Path.Length - 1))))
            return null;
        if (nodes[0].DocNode is PeptideGroupDocNode)
        {
            if (target == null)
                return IdentityPath.ROOT;
            if (target.Depth == 0)
                return target.Path;
            int next = _roots.ToList().FindIndex(root => Equals(root.Path, target.Path.GetPathTo(0))) + 1;
            return next < _roots.Count ? _roots[next].Path : IdentityPath.ROOT;
        }
        if (target == null)
            return null;
        var path = target.Path.GetPathTo(Math.Min(target.Depth, (int)SrmDocument.Level.Molecules));
        var group = _roots.First(root => Equals(root.Path, path.GetPathTo(0))).DocNode;
        return group is PeptideGroupDocNode { IsPeptideList: true, IsDecoy: false } ? path : null;
    }

    // Typing on a protein or peptide list gives it a new name, as on Skyline's tree
    private void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Text) && !char.IsControl(e.Text[0]) && BeginRename(e.Text))
            e.Handled = true;
    }

    /// <summary>Puts a text box with <paramref name="text"/> over the selected node, if it is one the user can rename.</summary>
    private bool BeginRename(string? text)
    {
        if (SelectedNodes.Count != 1 || SelectedNode is not { DocNode: PeptideGroupDocNode { IsDecoy: false } } node)
            return false;
        _list.ScrollIntoView(node);
        _list.UpdateLayout();
        var position = _list.ContainerFromItem(node)?.TranslatePoint(default, _list);
        if (position == null)
            return false;
        _renamedNode = node;
        // After the expander and the icon
        _rename.Margin = new Thickness(Math.Max(0, position.Value.X) + INDENT + 28, position.Value.Y, 0, 0);
        _rename.Text = text;
        _rename.IsVisible = true;
        _rename.Focus();
        _rename.CaretIndex = _rename.Text?.Length ?? 0;
        return true;
    }

    private void EndRename(bool commit)
    {
        var node = _renamedNode;
        if (node == null)
            return;
        _renamedNode = null;
        string name = _rename.Text?.Trim() ?? string.Empty;
        _rename.IsVisible = false;
        _list.Focus();
        if (commit && name.Length > 0 && name != node.Text)
            Renamed?.Invoke(node, name);
    }

    private void OnRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape))
            return;
        e.Handled = true;
        EndRename(e.Key == Key.Enter);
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
        // The tip is made when it opens, for the target the row then shows
        ToolTip.SetTip(panel, string.Empty);
        ToolTip.AddToolTipOpeningHandler(panel, (sender, e) =>
        {
            var tip = !_isDragging && NodeOf(sender) is { } node ? GetTip?.Invoke(node.Path) : null;
            if (tip == null)
                e.Cancel = true;
            else
                ToolTip.SetTip(panel, tip);
        });
        panel.Children.Add(expanderSlot);
        // The mark for the peaks found, which takes no room in a document without results
        panel.Children.Add(new Image
        {
            Width = 16,
            Height = 16,
            [!Image.SourceProperty] = new Binding(nameof(TargetNode.PeakIcon)),
            [!IsVisibleProperty] = new Binding(nameof(TargetNode.PeakIcon)) { Converter = Avalonia.Data.Converters.ObjectConverters.IsNotNull },
        });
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

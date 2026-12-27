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

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using pwiz.Common.DataBinding;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.Reports.Editor;

/// <summary>
/// The columns a report can show, as a tree, as the WinForms AvailableFieldsTree shows them: a node's
/// children are made when it is first shown, since the columns of a type can go on forever. Advanced
/// columns are in grey italics and obsolete ones struck out, and both are left out unless hidden fields
/// are shown. A node is shaded when a column beneath it is checked. Its value, as the AI Connector reads
/// and sets it, is the selected node's path of captions from the top, as "Proteins > Peptides".
/// </summary>
internal sealed class FieldTree : UserControl, ITextValueControl, IScrollToCurrent
{
    private const string PATH_SEPARATOR = " > ";

    private readonly TreeView _tree = new();
    private List<FieldNode> _roots = new();
    private ColumnDescriptor? _rootColumn;
    private PropertyPath _sublistId = PropertyPath.Root;
    private HashSet<PropertyPath> _checkedColumns = new();
    private bool _showHiddenFields;
    private bool _alphabetical;
    // The node last selected or checked, which the tree scrolls to
    private FieldNode? _currentNode;

    public FieldTree(bool showCheckBoxes)
    {
        ShowCheckBoxes = showCheckBoxes;
        _tree.ItemsSource = _roots;
        _tree.ItemTemplate = new FuncTreeDataTemplate<FieldNode>(CreateNodeView, node => node.Children);
        // A node's expansion lives on the node, so the tree can be rebuilt without losing it.
        _tree.Styles.Add(new Style(x => x.OfType<TreeViewItem>())
        {
            Setters = { new Setter(TreeViewItem.IsExpandedProperty, new ReflectionBinding(nameof(FieldNode.IsExpanded)) { Mode = BindingMode.TwoWay }) },
        });
        _tree.SelectionChanged += (_, _) =>
        {
            _currentNode = SelectedNode ?? _currentNode;
            SelectedNodeChanged?.Invoke(this, EventArgs.Empty);
        };
        _tree.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(true)?.DataContext is FieldNode node)
                NodeDoubleTapped?.Invoke(this, node);
        };
        Content = _tree;
    }

    public bool ShowCheckBoxes { get; }

    /// <summary>The node selected in the tree, or null.</summary>
    public FieldNode? SelectedNode => _tree.SelectedItem as FieldNode;

    public event EventHandler? SelectedNodeChanged;

    public event EventHandler<FieldNode>? NodeDoubleTapped;

    /// <summary>The user checked or unchecked a node: the node and its new state.</summary>
    public event Action<FieldNode, bool>? NodeChecked;

    public ColumnDescriptor? RootColumn
    {
        get => _rootColumn;
        set
        {
            if (Equals(_rootColumn, value))
                return;
            _rootColumn = value;
            Rebuild();
        }
    }

    public PropertyPath SublistId
    {
        get => _sublistId;
        set
        {
            if (Equals(_sublistId, value))
                return;
            _sublistId = value;
            ForEachMadeNode(node => node.Refresh());
        }
    }

    public bool ShowHiddenFields
    {
        get => _showHiddenFields;
        set
        {
            if (_showHiddenFields == value)
                return;
            _showHiddenFields = value;
            Rebuild();
        }
    }

    public bool Alphabetical
    {
        get => _alphabetical;
        set
        {
            if (_alphabetical == value)
                return;
            _alphabetical = value;
            Rebuild();
        }
    }

    /// <summary>The columns of the report, which are checked in the tree.</summary>
    public void SetCheckedColumns(IEnumerable<PropertyPath> columns)
    {
        var newValue = new HashSet<PropertyPath>(columns);
        if (newValue.SetEquals(_checkedColumns))
            return;
        _checkedColumns = newValue;
        ForEachMadeNode(node => node.Refresh());
    }

    internal bool IsChecked(FieldNode node) => _checkedColumns.Contains(node.ValueColumn.PropertyPath);

    internal bool ContainsChecked(FieldNode node) =>
        !IsChecked(node) && _checkedColumns.Any(path => path.StartsWith(node.TreeColumn.PropertyPath));

    internal bool IsSublist(FieldNode node) =>
        node.TreeColumn.CollectionInfo != null && _sublistId.StartsWith(node.TreeColumn.PropertyPath);

    /// <summary>
    /// Shows the node of a column, making and expanding the nodes above it. Hidden fields are shown if
    /// the column is one of them. Returns false if the column is not in the tree.
    /// </summary>
    public bool SelectColumn(PropertyPath propertyPath)
    {
        var node = FindNode(propertyPath);
        if (node == null && !ShowHiddenFields && _rootColumn != null && FindColumn(_rootColumn, propertyPath) != null)
        {
            ShowHiddenFieldsRequested?.Invoke(this, EventArgs.Empty);
            node = FindNode(propertyPath);
        }
        if (node == null)
            return false;
        SelectNode(node);
        return true;
    }

    /// <summary>Selects a node shown in the tree, opening the nodes above it, as a user's click does.</summary>
    public void SelectNode(FieldNode node)
    {
        for (var parent = node.Parent; parent != null; parent = parent.Parent)
            parent.IsExpanded = true;
        _tree.SelectedItem = node;
        _currentNode = node;
        // The nodes' containers are made by the next layout, which may lose a selection made before it
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_tree.SelectedItem, node))
                _tree.SelectedItem = node;
            ScrollToCurrent();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Scrolls the tree to show the node last selected or checked, if the tree still shows it, and the row above
    /// and below it, so that a scroll bar along the edge does not cover it.
    /// </summary>
    public void ScrollToCurrent()
    {
        if (_currentNode is not { } node)
            return;
        var item = _tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(i => i.DataContext == node);
        // The item's bounds take in the nodes beneath it; its header is its own row
        var header = item?.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == @"PART_Header");
        if (header != null)
            header.BringIntoView(new Rect(0, -header.Bounds.Height, header.Bounds.Width, 3 * header.Bounds.Height));
        else
            item?.BringIntoView();
    }

    string ITextValueControl.ControlType => @"TreeView";

    string? ITextValueControl.ValueText => SelectedNode == null ? null : PathText(SelectedNode);

    /// <summary>The captions of the nodes from the top of the tree down to this one.</summary>
    public static string PathText(FieldNode node)
    {
        var captions = new List<string>();
        for (FieldNode? n = node; n != null; n = n.Parent)
            captions.Insert(0, n.Caption);
        return string.Join(PATH_SEPARATOR, captions);
    }

    /// <summary>Selects the node at a path of captions, each among the nodes the tree shows beneath the one before.</summary>
    void ITextValueControl.SetValueText(string value)
    {
        SelectNode(FindNodeAtPath(value));
    }

    /// <summary>
    /// Checks or unchecks the node at a path of captions, as a click on its check box does, opening the
    /// nodes above it.
    /// </summary>
    public void CheckNode(string path, bool isChecked)
    {
        if (!ShowCheckBoxes)
            throw new InvalidOperationException(@"The fields of this tree have no check boxes.");
        var node = FindNodeAtPath(path);
        for (var parent = node.Parent; parent != null; parent = parent.Parent)
            parent.IsExpanded = true;
        // A user scrolls to a node to click its box; the nodes' containers are made by the next layout
        _currentNode = node;
        Dispatcher.UIThread.Post(ScrollToCurrent, DispatcherPriority.Background);
        if (node.IsChecked == isChecked)
            return;
        NodeChecked?.Invoke(node, isChecked);
        node.Refresh();
    }

    /// <summary>
    /// The node at a path of captions. A user clicks the node they see, however deep, so the path may start
    /// at any node showing in the tree (every node above it open), as the WinForms connector allows.
    /// </summary>
    private FieldNode FindNodeAtPath(string value)
    {
        IReadOnlyList<FieldNode> nodes = _roots;
        FieldNode? node = null;
        foreach (var caption in value.Split('>').Select(segment => segment.Trim()))
        {
            if (node != null)
                nodes = node.Children;
            var match = FindCaption(nodes, caption);
            if (match == null && node == null)
                match = FindCaption(ShownNodes(_roots).ToList(), caption);
            node = match ?? throw new ArgumentException(@"No field " + caption + (node == null ? @" at the top of the tree" : @" under " + PathText(node)) +
                                                        @". The fields there are: " + string.Join(@", ", nodes.Select(n => n.Caption)));
        }
        if (node == null)
            throw new ArgumentException(@"Name a field by its path, as Proteins > Peptides.");
        return node;
    }

    private static FieldNode? FindCaption(IEnumerable<FieldNode> nodes, string caption)
    {
        return nodes.FirstOrDefault(n => string.Equals(n.Caption, caption, StringComparison.CurrentCultureIgnoreCase));
    }

    private static IEnumerable<FieldNode> ShownNodes(IEnumerable<FieldNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            if (node.IsExpanded)
            {
                foreach (var shown in ShownNodes(node.Children))
                    yield return shown;
            }
        }
    }

    /// <summary>The captions of the nodes beneath the selected one, or of the top nodes when none is selected.</summary>
    IReadOnlyList<string> ITextValueControl.OptionTexts =>
        (SelectedNode?.Children ?? _roots).Select(node => node.Caption).ToList();

    /// <summary>Asks the editor to show hidden fields, which every tree of the editor then does.</summary>
    public event EventHandler? ShowHiddenFieldsRequested;

    /// <summary>The columns beneath a column, in the order the tree shows them.</summary>
    public IEnumerable<ColumnDescriptor> ListChildren(ColumnDescriptor parent)
    {
        IEnumerable<ColumnDescriptor> children = ListAllChildren(parent);
        if (!ShowHiddenFields)
            children = children.Where(child => !IsAdvanced(child, parent) && !IsObsolete(child));
        if (Alphabetical)
            children = children.OrderBy(child => child.GetColumnCaption(ColumnCaptionType.localized), StringComparer.CurrentCultureIgnoreCase);
        return children;
    }

    internal IReadOnlyList<FieldNode> MakeChildren(FieldNode parent)
    {
        return ListChildren(parent.TreeColumn).Select(column => new FieldNode(this, parent, column, IsAdvanced(column, parent.TreeColumn), IsObsolete(column))).ToList();
    }

    private void Rebuild()
    {
        var expanded = new HashSet<PropertyPath>();
        ForEachMadeNode(node =>
        {
            if (node.IsExpanded)
                expanded.Add(node.TreeColumn.PropertyPath);
        });
        var selected = SelectedNode?.TreeColumn.PropertyPath;
        _currentNode = null;
        // The tree still counts on the nodes it shows while it is given others
        _roots = new List<FieldNode>();
        if (_rootColumn != null)
        {
            if (_rootColumn.DataSchema.IsRootTypeSelectable(_rootColumn.PropertyType))
            {
                _roots.Add(new FieldNode(this, null, _rootColumn, false, false) { IsExpanded = true });
            }
            else
            {
                _roots.AddRange(ListChildren(_rootColumn).Select(column => new FieldNode(this, null, column, IsAdvanced(column, _rootColumn), IsObsolete(column))));
                // When every top-level node is a collection, as for Skyline's Proteins and Replicates, the
                // first is opened, so the user sees ordinary columns.
                if (_roots.Count > 0 && _roots.All(node => node.TreeColumn.CollectionInfo != null))
                    _roots[0].IsExpanded = true;
            }
        }
        foreach (var path in expanded.OrderBy(p => p.Length))
        {
            var node = FindNode(path);
            if (node != null)
                node.IsExpanded = true;
        }
        _tree.ItemsSource = _roots;
        if (selected != null)
            SelectColumn(selected);
    }

    private FieldNode? FindNode(PropertyPath propertyPath)
    {
        IEnumerable<FieldNode> nodes = _roots;
        while (true)
        {
            var node = nodes.FirstOrDefault(n => propertyPath.StartsWith(n.TreeColumn.PropertyPath));
            if (node == null)
                return null;
            if (node.TreeColumn.PropertyPath.Equals(propertyPath) || node.ValueColumn.PropertyPath.Equals(propertyPath))
                return node;
            nodes = node.Children;
        }
    }

    private void ForEachMadeNode(Action<FieldNode> action)
    {
        var stack = new Stack<FieldNode>(_roots);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            action(node);
            foreach (var child in node.MadeChildren)
                stack.Push(child);
        }
    }

    private IList<ColumnDescriptor> ListAllChildren(ColumnDescriptor parent)
    {
        var result = new List<ColumnDescriptor>();
        if (parent.CollectionInfo != null && parent.CollectionInfo.IsDictionary)
        {
            result.Add(parent.ResolveChild(@"Key"));
            result.AddRange(ListAllChildren(parent.ResolveChild(@"Value")));
            return result;
        }
        foreach (var child in parent.GetChildColumns())
            result.Add(child.GetCollectionColumn() ?? child);
        return result;
    }

    private ColumnDescriptor? FindColumn(ColumnDescriptor start, PropertyPath propertyPath)
    {
        if (propertyPath.Equals(start.PropertyPath))
            return start;
        foreach (var child in ListAllChildren(start))
        {
            if (propertyPath.StartsWith(child.PropertyPath) && FindColumn(child, propertyPath) is { } found)
                return found;
        }
        return null;
    }

    private static bool IsObsolete(ColumnDescriptor column)
    {
        var parentType = column.Parent?.PropertyType;
        if (parentType is { IsGenericType: true } && parentType.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
            return column.Name == nameof(KeyValuePair<object, object>.Key);
        return column.DataSchema.IsObsolete(column);
    }

    private static bool IsAdvanced(ColumnDescriptor? column, ColumnDescriptor parent)
    {
        for (; column != null && column.PropertyPath.StartsWith(parent.PropertyPath); column = column.Parent)
        {
            if (column.IsAdvanced)
                return true;
        }
        return false;
    }

    private Control CreateNodeView(FieldNode node, INameScope _)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        panel.Bind(Panel.BackgroundProperty, new ReflectionBinding(nameof(FieldNode.Background)));
        if (ShowCheckBoxes)
        {
            var checkBox = new CheckBox { MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            checkBox.Bind(ToggleButton.IsCheckedProperty, new ReflectionBinding(nameof(FieldNode.IsChecked)) { Mode = BindingMode.OneWay });
            checkBox.IsCheckedChanged += (_, _) =>
            {
                bool value = checkBox.IsChecked == true;
                if (value != node.IsChecked)
                {
                    NodeChecked?.Invoke(node, value);
                    node.Refresh();
                }
            };
            // Fluent's 20 pixel box scaled to the 16 pixels of a Windows tree's, for rows as tight as Skyline's
            panel.Children.Add(new LayoutTransformControl { LayoutTransform = new ScaleTransform(0.8, 0.8), Child = checkBox });
        }
        var glyph = new TextBlock { Width = 14, Foreground = Brushes.SteelBlue, VerticalAlignment = VerticalAlignment.Center };
        glyph.Bind(TextBlock.TextProperty, new ReflectionBinding(nameof(FieldNode.Glyph)));
        glyph.Bind(ToolTip.TipProperty, new ReflectionBinding(nameof(FieldNode.GlyphToolTip)));
        panel.Children.Add(glyph);
        var text = new TextBlock
        {
            Text = node.Caption,
            VerticalAlignment = VerticalAlignment.Center,
            FontStyle = node.IsAdvanced && !node.IsObsolete ? FontStyle.Italic : FontStyle.Normal,
            TextDecorations = node.IsObsolete ? TextDecorations.Strikethrough : null,
        };
        // Setting Foreground to null would hide the text rather than inherit the theme's brush.
        if (node.IsAdvanced || node.IsObsolete)
            text.Foreground = Brushes.Gray;
        if (!string.IsNullOrEmpty(node.TreeColumn.Description))
            ToolTip.SetTip(text, node.TreeColumn.Description);
        panel.Children.Add(text);
        return panel;
    }
}

/// <summary>
/// A column in the <see cref="FieldTree"/>. For a dictionary the tree shows the dictionary, and the
/// column a report gets is its values.
/// </summary>
internal sealed class FieldNode : INotifyPropertyChanged
{
    private static readonly IBrush CONTAINS_CHECKED_BRUSH = new SolidColorBrush(Color.FromRgb(0xE3, 0xE3, 0xE3));
    private readonly FieldTree _tree;
    private IReadOnlyList<FieldNode>? _children;
    private bool _isExpanded;

    public FieldNode(FieldTree tree, FieldNode? parent, ColumnDescriptor treeColumn, bool isAdvanced, bool isObsolete)
    {
        _tree = tree;
        Parent = parent;
        TreeColumn = treeColumn;
        ValueColumn = treeColumn.CollectionInfo is { IsDictionary: true } ? treeColumn.ResolveChild(@"Value") : treeColumn;
        Caption = treeColumn.GetColumnCaption(ColumnCaptionType.localized);
        IsAdvanced = isAdvanced;
        IsObsolete = isObsolete;
    }

    public FieldNode? Parent { get; }
    public ColumnDescriptor TreeColumn { get; }
    public ColumnDescriptor ValueColumn { get; }
    public string Caption { get; }
    public bool IsAdvanced { get; }
    public bool IsObsolete { get; }

    /// <summary>The nodes beneath this one, made the first time they are asked for.</summary>
    public IReadOnlyList<FieldNode> Children => _children ??= _tree.MakeChildren(this);

    internal IEnumerable<FieldNode> MadeChildren => _children ?? (IEnumerable<FieldNode>)Array.Empty<FieldNode>();

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
                return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    public bool IsChecked => _tree.IsChecked(this);

    public IBrush Background => _tree.ContainsChecked(this) ? CONTAINS_CHECKED_BRUSH : Brushes.Transparent;

    /// <summary>
    /// A mark for a collection column: a list the report has rows for (its sublist), or one pivoted into
    /// columns.
    /// </summary>
    public string Glyph => TreeColumn.CollectionInfo == null ? string.Empty : _tree.IsSublist(this) ? "≡" : "⇉";

    public string? GlyphToolTip => TreeColumn.CollectionInfo == null ? null
        : _tree.IsSublist(this) ? "A row for each item" : "A column for each item";

    public void Refresh()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public override string ToString() => Caption;
}

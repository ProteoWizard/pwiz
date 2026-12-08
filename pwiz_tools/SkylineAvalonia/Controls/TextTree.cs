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

using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// A tree of text nodes, all expanded, as a WinForms TreeView a dialog fills and expands. Its value, as the AI
/// Connector reads and sets it, is the selected node's path of texts from the top, as "Main > Peptide Areas".
/// </summary>
internal sealed class TextTree : UserControl, ITextValueControl
{
    private const string PATH_SEPARATOR = " > ";
    private readonly TreeView _tree = new();
    private IReadOnlyList<TextTreeNode> _roots = Array.Empty<TextTreeNode>();

    public TextTree()
    {
        _tree.ItemTemplate = new FuncTreeDataTemplate<TextTreeNode>((node, _) => new TextBlock { Text = node.Text }, node => node.Children);
        _tree.SelectionChanged += (_, e) =>
        {
            // As a WinForms TreeView whose BeforeSelect cancels the selection, a node that cannot be selected
            // leaves the one selected before
            if (SelectedNode is { } node && CanSelect != null && !CanSelect(node))
            {
                _tree.SelectedItem = e.RemovedItems.OfType<TextTreeNode>().FirstOrDefault();
                return;
            }
            SelectedNodeChanged?.Invoke(this, EventArgs.Empty);
        };
        _tree.ContainerPrepared += (_, e) =>
        {
            if (e.Container is TreeViewItem item)
                item.IsExpanded = true;
        };
        Content = _tree;
    }

    public IReadOnlyList<TextTreeNode> Roots
    {
        get => _roots;
        set
        {
            _roots = value;
            _tree.ItemsSource = value;
        }
    }

    public TextTreeNode? SelectedNode
    {
        get => _tree.SelectedItem as TextTreeNode;
        set => _tree.SelectedItem = value;
    }

    public event EventHandler? SelectedNodeChanged;

    /// <summary>Which nodes the user can select, or null for every node.</summary>
    public Func<TextTreeNode, bool>? CanSelect { get; set; }

    string ITextValueControl.ControlType => @"TreeView";

    string? ITextValueControl.ValueText => SelectedNode == null ? null : PathText(SelectedNode);

    void ITextValueControl.SetValueText(string value)
    {
        IReadOnlyList<TextTreeNode> nodes = _roots;
        TextTreeNode? node = null;
        foreach (var text in value.Split('>').Select(segment => segment.Trim()))
        {
            if (node != null)
                nodes = node.Children;
            node = nodes.FirstOrDefault(n => string.Equals(n.Text, text, StringComparison.CurrentCultureIgnoreCase))
                   ?? throw new ArgumentException(@"No item " + text + (node == null ? @" at the top of the tree" : @" under " + PathText(node)) +
                                                  @". The items there are: " + string.Join(@", ", nodes.Select(n => n.Text)));
        }
        SelectedNode = node ?? throw new ArgumentException(@"Name an item by its path, as Main > Peptide Areas.");
    }

    /// <summary>The texts of the nodes beneath the selected one, or of the top nodes when none is selected.</summary>
    IReadOnlyList<string> ITextValueControl.OptionTexts => (SelectedNode?.Children ?? _roots).Select(node => node.Text).ToList();

    private static string PathText(TextTreeNode node)
    {
        var texts = new List<string>();
        for (var n = node; n != null; n = n.Parent)
            texts.Insert(0, n.Text);
        return string.Join(PATH_SEPARATOR, texts);
    }
}

/// <summary>A node of a <see cref="TextTree"/>: its text, what it stands for, and the nodes beneath it.</summary>
internal sealed class TextTreeNode
{
    private readonly List<TextTreeNode> _children = new();

    public TextTreeNode(string text, object? tag = null, TextTreeNode? parent = null)
    {
        Text = text;
        Tag = tag;
        Parent = parent;
        parent?._children.Add(this);
    }

    public string Text { get; }
    public object? Tag { get; }
    public TextTreeNode? Parent { get; }
    public IReadOnlyList<TextTreeNode> Children => _children;

    public override string ToString() => Text;
}

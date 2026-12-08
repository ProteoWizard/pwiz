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

namespace pwiz.SkylineTesterAvalonia;

/// <summary>
/// One node of the test tree: all the tests, one test assembly, or one test. Checking a node checks
/// everything under it, and a node with some of its tests checked shows as partly checked.
/// </summary>
internal sealed class TestNode : INotifyPropertyChanged
{
    private const string EXPANDED_GLYPH = "\x25BE";
    private const string COLLAPSED_GLYPH = "\x25B8";

    private readonly List<TestNode> _children = new();
    private bool? _isChecked = false;
    private bool _isExpanded;

    public TestNode(string text, TestNode? parent = null, TestCase? test = null)
    {
        Text = text;
        Parent = parent;
        Test = test;
        parent?._children.Add(this);
    }

    public string Text { get; }
    public TestNode? Parent { get; }

    /// <summary>The test this node runs, or null for a node of several tests.</summary>
    public TestCase? Test { get; }

    public IReadOnlyList<TestNode> Children => _children;
    public bool HasChildren => _children.Count > 0;
    public int Depth => Parent == null ? 0 : Parent.Depth + 1;

    /// <summary>
    /// Whether the node's tests run: true or false, or null when only some of them do. Setting it
    /// sets every node under this one alike.
    /// </summary>
    public bool? IsChecked
    {
        get => _isChecked;
        set
        {
            SetSubtreeChecked(value == true);
            Parent?.UpdateCheckedFromChildren();
        }
    }

    /// <summary>
    /// Whether the node shows its children. Change it through <see cref="TestTree.SetExpanded"/>,
    /// which also shows or hides their rows.
    /// </summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (value == _isExpanded)
                return;
            _isExpanded = value;
            OnPropertyChanged(nameof(IsExpanded));
            OnPropertyChanged(nameof(ExpanderGlyph));
        }
    }

    public string ExpanderGlyph => !HasChildren ? string.Empty : IsExpanded ? EXPANDED_GLYPH : COLLAPSED_GLYPH;

    public IEnumerable<TestNode> Leaves => HasChildren ? _children.SelectMany(child => child.Leaves) : new[] { this };

    /// <summary>
    /// Checks the tests named, and only those, below this node. For restoring what was checked
    /// when the window was last closed.
    /// </summary>
    public void CheckOnly(ISet<string> testIds)
    {
        foreach (var leaf in Leaves)
            leaf.SetChecked(leaf.Test != null && testIds.Contains(leaf.Test.Id));
        UpdateCheckedFromLeaves();
    }

    private bool? UpdateCheckedFromLeaves()
    {
        if (!HasChildren)
            return _isChecked;
        var states = _children.Select(child => child.UpdateCheckedFromLeaves()).ToList();
        SetChecked(CombinedState(states));
        return _isChecked;
    }

    private void SetSubtreeChecked(bool isChecked)
    {
        SetChecked(isChecked);
        foreach (var child in _children)
            child.SetSubtreeChecked(isChecked);
    }

    private void UpdateCheckedFromChildren()
    {
        SetChecked(CombinedState(_children.Select(child => child._isChecked).ToList()));
        Parent?.UpdateCheckedFromChildren();
    }

    private static bool? CombinedState(IReadOnlyList<bool?> states)
    {
        if (states.All(state => state == true))
            return true;
        if (states.All(state => state == false))
            return false;
        return null;
    }

    private void SetChecked(bool? isChecked)
    {
        if (isChecked == _isChecked)
            return;
        _isChecked = isChecked;
        OnPropertyChanged(nameof(IsChecked));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

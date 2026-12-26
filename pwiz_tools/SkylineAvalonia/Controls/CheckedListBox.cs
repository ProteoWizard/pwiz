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
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Styling;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// A list whose items each have a check box, as WinForms' CheckedListBox: an item is checked or not apart
/// from being selected. The items are text, and are told apart by it.
/// </summary>
internal sealed class CheckedListBox : ListBox
{
    private readonly AvaloniaList<CheckItem> _items = new();

    public CheckedListBox()
    {
        SelectionMode = SelectionMode.Single;
        ItemsSource = _items;
        Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(2, 0)), new Setter(MinHeightProperty, 0.0) },
        });
        ItemTemplate = new FuncDataTemplate<CheckItem>((item, _) =>
        {
            // A row as tall as WinForms' CheckedListBox gives it, not the touch-sized one of the Fluent theme
            var checkBox = new CheckBox { MinHeight = 0, Padding = new Thickness(4, 0, 0, 0) };
            checkBox.Bind(ToggleButton.IsCheckedProperty, new ReflectionBinding(nameof(CheckItem.IsChecked)) { Mode = BindingMode.TwoWay });
            checkBox.Bind(ContentControl.ContentProperty, new ReflectionBinding(nameof(CheckItem.Text)));
            return checkBox;
        });
    }

    // The look of a list box, which a subclass does not otherwise get
    protected override Type StyleKeyOverride => typeof(ListBox);

    /// <summary>Raised when an item is checked or unchecked.</summary>
    public event EventHandler? ItemCheckChanged;

    /// <summary>The text of every item, in order.</summary>
    public IReadOnlyList<string> Texts => _items.Select(item => item.Text).ToList();

    /// <summary>The text of the checked items, in order.</summary>
    public IReadOnlyList<string> CheckedTexts => _items.Where(item => item.IsChecked).Select(item => item.Text).ToList();

    /// <summary>The places in the list of the checked items, which tell apart items that read alike.</summary>
    public IReadOnlyList<int> CheckedIndices => Enumerable.Range(0, _items.Count).Where(i => _items[i].IsChecked).ToList();

    /// <summary>The text of the selected item, or null.</summary>
    public string? SelectedText => (SelectedItem as CheckItem)?.Text;

    /// <summary>
    /// Shows these items, checking the ones in <paramref name="checkedTexts"/>, and selects
    /// <paramref name="selectedText"/> if it is among them.
    /// </summary>
    public void SetItems(IEnumerable<string> texts, ICollection<string> checkedTexts, string? selectedText = null)
    {
        foreach (var item in _items)
            item.PropertyChanged -= ItemPropertyChanged;
        _items.Clear();
        foreach (var text in texts)
        {
            var item = new CheckItem(text) { IsChecked = checkedTexts.Contains(text) };
            item.PropertyChanged += ItemPropertyChanged;
            _items.Add(item);
        }
        SelectedItem = _items.FirstOrDefault(item => item.Text == selectedText);
    }

    /// <summary>Checks the items with these texts and unchecks the rest.</summary>
    public void SetCheckedTexts(ICollection<string> checkedTexts)
    {
        foreach (var item in _items)
            item.IsChecked = checkedTexts.Contains(item.Text);
    }

    /// <summary>Scrolls the list no further than it takes to show the item with this text.</summary>
    public void ScrollToText(string text)
    {
        int index = _items.ToList().FindIndex(item => item.Text == text);
        if (index >= 0)
            ScrollIntoView(index);
    }

    private void ItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        ItemCheckChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>An item: its text, which is what the list shows and what <see cref="ToString"/> gives, and its check.</summary>
    private sealed class CheckItem : INotifyPropertyChanged
    {
        private bool _isChecked;

        public CheckItem(string text)
        {
            Text = text;
        }

        public string Text { get; }

        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked == value)
                    return;
                _isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public override string ToString() => Text;
    }
}

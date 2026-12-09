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
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using pwiz.Skyline.Model.Find;
using pwiz.SkylineAvalonia.Reports;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// The matches Edit > Find... > Find All finds, as Skyline's FindResultsForm: where each one is, the kind of
/// place, and the text it matched in, the match in bold. Double-click or Enter shows a match in the Targets
/// tree and the replicate it is in. A match a change to the document leaves no longer true is struck through.
/// </summary>
internal sealed class FindResultsView : UserControl, ILiveReport
{
    private const double LOCATION_WIDTH = 240;
    private const double TYPE_WIDTH = 120;

    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Single };
    private readonly Action<FindResult> _display;
    private List<FindResultItem> _items = new();

    public FindResultsView(IEnumerable<FindResult> findResults, Action<FindResult> display)
    {
        _display = display;
        // Rows as close as a list view's, under the column headers
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(0, 1)), new Setter(MinHeightProperty, 0.0) },
        });
        _list.ItemTemplate = new FuncDataTemplate<FindResultItem>((item, _) => item == null ? new TextBlock() : RowFor(item));
        _list.DoubleTapped += (_, _) => DisplaySelected();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                DisplaySelected();
                e.Handled = true;
            }
        };

        var header = Row(Header("Location"), Header("Type"), Header("Text"));
        header.Background = new SolidColorBrush(Color.FromRgb(240, 240, 240));
        var panel = new DockPanel();
        DockPanel.SetDock(header, Avalonia.Controls.Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(_list);
        Content = panel;
        ChangeResults(findResults);
    }

    /// <summary>The number of matches listed.</summary>
    public int ItemCount => _items.Count;

    /// <summary>Lists these matches in place of those listed.</summary>
    public void ChangeResults(IEnumerable<FindResult> findResults)
    {
        _items = findResults.Select(findResult => new FindResultItem(findResult)).ToList();
        _list.ItemsSource = _items;
    }

    public void Update(LiveReportState state)
    {
        bool changed = false;
        var items = _items.Select(item =>
        {
            var findResult = item.FindResult.ChangeDocument(state.Document);
            if (findResult.Equals(item.FindResult))
                return item;
            changed = true;
            return new FindResultItem(findResult);
        }).ToList();
        if (!changed)
            return;
        int selected = _list.SelectedIndex;
        _items = items;
        _list.ItemsSource = _items;
        _list.SelectedIndex = selected;
    }

    public void ShowMessage(string message)
    {
        // The matches stay listed until a Find All lists others
    }

    private void DisplaySelected()
    {
        if (_list.SelectedItem is FindResultItem item)
            _display(item.FindResult);
    }

    private static Grid RowFor(FindResultItem item)
    {
        var findResult = item.FindResult;
        var decorations = findResult.IsValid ? null : TextDecorations.Strikethrough;
        var match = findResult.FindMatch;
        var text = new TextBlock { TextDecorations = decorations };
        string displayText = match.DisplayText ?? string.Empty;
        int start = Math.Clamp(match.RangeStart, 0, displayText.Length);
        int end = Math.Clamp(match.RangeEnd, start, displayText.Length);
        text.Inlines = new InlineCollection
        {
            new Run(displayText.Substring(0, start)),
            new Run(displayText.Substring(start, end - start)) { FontWeight = FontWeight.Bold },
            new Run(displayText.Substring(end)),
        };
        return Row(new TextBlock { Text = findResult.LocationName, TextDecorations = decorations },
                   new TextBlock { Text = findResult.LocationType, TextDecorations = decorations },
                   text);
    }

    private static TextBlock Header(string text) => new() { Text = text, Margin = new Thickness(0, 3) };

    private static Grid Row(TextBlock location, TextBlock type, TextBlock text)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(LOCATION_WIDTH + "," + TYPE_WIDTH + ",*") };
        foreach (var (cell, column) in new[] { (location, 0), (type, 1), (text, 2) })
        {
            cell.TextTrimming = TextTrimming.CharacterEllipsis;
            cell.VerticalAlignment = VerticalAlignment.Center;
            cell.Margin = new Thickness(4, 0);
            Grid.SetColumn(cell, column);
            row.Children.Add(cell);
        }
        return row;
    }

    /// <summary>A match in the list, named by its place and text, as a test or the AI Connector chooses it.</summary>
    private sealed class FindResultItem
    {
        public FindResultItem(FindResult findResult)
        {
            FindResult = findResult;
        }

        public FindResult FindResult { get; }

        public override string ToString() => FindResult.LocationName + @" " + FindResult.FindMatch.DisplayText;
    }
}

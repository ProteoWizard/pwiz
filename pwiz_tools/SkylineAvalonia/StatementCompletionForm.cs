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
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using pwiz.Skyline.Model.Proteome;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// The pop-up list of the proteins and peptides that complete what the user types, as Skyline's
/// StatementCompletionForm. It never takes the keyboard from the text box, which moves its selection.
/// </summary>
internal sealed class StatementCompletionForm : Window
{
    private const double ROW_HEIGHT = 20;
    private const double WIDTH = 480;
    private const int MAX_ROWS = 12;

    private readonly AvaloniaList<StatementCompletionItem> _items = new();
    private readonly ListBox _list = new() { Name = "listView" };

    public StatementCompletionForm()
    {
        Title = "Matches";
        WindowDecorations = WindowDecorations.None;
        ShowActivated = false;
        ShowInTaskbar = false;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = WIDTH;
        _list.ItemsSource = _items;
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(TemplatedControl.PaddingProperty, new Thickness(4, 0)),
                new Setter(MinHeightProperty, 0.0),
                new Setter(HeightProperty, ROW_HEIGHT),
            },
        });
        _list.ItemTemplate = new FuncDataTemplate<StatementCompletionItem>((item, _) => item == null ? null : CreateRow(item));
        _list.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is StatementCompletionItem item)
            {
                e.Handled = true;
                ItemChosen?.Invoke(item);
            }
        }, RoutingStrategies.Tunnel);
        Content = new Border { BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray, Child = _list };
    }

    /// <summary>Raised when the user clicks an item.</summary>
    public event Action<StatementCompletionItem>? ItemChosen;

    public StatementCompletionItem? SelectedItem => _list.SelectedItem as StatementCompletionItem;

    /// <summary>Lists the items, the only one selected, and gives the window the height they need.</summary>
    public void SetItems(IList<StatementCompletionItem> items)
    {
        _items.Clear();
        _items.AddRange(items);
        _list.SelectedIndex = items.Count == 1 ? 0 : -1;
        Height = Math.Min(items.Count, MAX_ROWS) * ROW_HEIGHT + 4;
    }

    /// <summary>Selects the next item, or the one before; the first, or the last, when none is selected.</summary>
    public void MoveSelection(bool down)
    {
        int index = _list.SelectedIndex < 0 ? (down ? 0 : _items.Count - 1) : _list.SelectedIndex + (down ? 1 : -1);
        if (index < 0 || index >= _items.Count)
            return;
        _list.SelectedIndex = index;
        _list.ScrollIntoView(index);
    }

    private static Control CreateRow(StatementCompletionItem item)
    {
        var row = new DockPanel();
        var icon = new Image
        {
            Source = NodeIcons.Get(item.Peptide == null ? "Protein" : "Peptide"),
            Width = 16,
            Height = 16,
            Margin = new Thickness(0, 0, 4, 0),
        };
        DockPanel.SetDock(icon, PanelDock.Left);
        row.Children.Add(icon);
        var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        AddHighlighted(name, item.Text, item.SearchText);
        DockPanel.SetDock(name, PanelDock.Left);
        row.Children.Add(name);
        var description = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brushes.Gray };
        AddHighlighted(description, item.Description, item.DescriptionHighlight);
        row.Children.Add(description);
        if (!string.IsNullOrEmpty(item.ToolTipText))
            ToolTip.SetTip(row, item.ToolTipText);
        return row;
    }

    // The part of the text that the user typed in bold
    private static void AddHighlighted(TextBlock textBlock, string? text, string? highlight)
    {
        text ??= string.Empty;
        int start = string.IsNullOrEmpty(highlight) ? -1 : text.IndexOf(highlight, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            textBlock.Text = text;
            return;
        }
        int end = start + highlight!.Length;
        textBlock.Inlines!.Add(new Run(text[..start]));
        textBlock.Inlines.Add(new Run(text[start..end]) { FontWeight = FontWeight.Bold });
        textBlock.Inlines.Add(new Run(text[end..]));
    }
}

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
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Pwiz.SeeMS.Views;

/// <summary>A column of a <see cref="DataListView{TRow}"/>: what it shows and how it sorts.</summary>
internal sealed class ListColumn<TRow>
{
    public ListColumn(string key, string header, Func<TRow, string> text, Func<TRow, IComparable?>? sortKey = null, double width = 90)
    {
        Key = key;
        Header = header;
        Text = text;
        SortKey = sortKey ?? (row => text(row));
        Width = width;
    }

    public string Key { get; }
    public string Header { get; }
    public Func<TRow, string> Text { get; }
    public Func<TRow, IComparable?> SortKey { get; }
    public double Width { get; }
    public bool IsRightAligned { get; init; }
    public bool Visible { get; set; } = true;

    /// <summary>The values a row may have that the filter keeps; null keeps every row.</summary>
    public HashSet<string>? Filter { get; set; }
}

/// <summary>
/// A table of rows with sortable, filterable columns. Click a header to sort by it (again to
/// reverse); right-click a header to filter by its values or choose the columns shown.
/// </summary>
internal sealed class DataListView<TRow> : UserControl where TRow : class
{
    private const string Blank = "(Blanks)";

    private readonly List<TRow> _allRows = new();
    private readonly AvaloniaList<TRow> _shown = new();
    private readonly TableView _table;
    private readonly TextBlock _countText;
    private readonly List<ListColumn<TRow>> _columns;
    private ListColumn<TRow>? _sortColumn;
    private bool _sortDescending;
    private bool _refreshPending;

    public DataListView(IEnumerable<ListColumn<TRow>> columns)
    {
        _columns = columns.ToList();
        _table = new TableView
        {
            ItemsSource = _shown,
            SelectionMode = SelectionMode.Multiple,
            CanUserResizeColumns = true,
        };
        _table.SelectionChanged += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
        _table.DoubleTapped += (_, e) =>
        {
            if (SelectedRow is { } row && e.Source is Visual v && v.FindAncestorOfType<TableViewRow>() != null)
                RowActivated?.Invoke(this, row);
        };
        _table.KeyDown += Table_KeyDown;
        _table.ContextRequested += Table_ContextRequested;

        _countText = new TextBlock { Margin = new Thickness(4, 1), Foreground = Brushes.DimGray, FontSize = 11 };
        var panel = new DockPanel();
        DockPanel.SetDock(_countText, PanelDock.Bottom);
        panel.Children.Add(_countText);
        panel.Children.Add(_table);
        Content = panel;
        RebuildColumns();
        UpdateCount();
    }

    public IReadOnlyList<ListColumn<TRow>> Columns => _columns;

    /// <summary>The rows the filters keep, in the order shown.</summary>
    public IReadOnlyList<TRow> ShownRows => _shown;

    public IReadOnlyList<TRow> AllRows => _allRows;

    public TRow? SelectedRow => _table.SelectedItem as TRow;

    public IReadOnlyList<TRow> SelectedRows => _table.SelectedItems?.OfType<TRow>().ToList() ?? new List<TRow>();

    /// <summary>A double-click or Enter on a row.</summary>
    public event EventHandler<TRow>? RowActivated;

    public event EventHandler? SelectionChanged;

    /// <summary>Called when the row context menu opens, to fill it for the selected rows.</summary>
    public Action<ContextMenu>? BuildContextMenu { get; set; }

    /// <summary>Called when the user changes which columns are visible.</summary>
    public event EventHandler? ColumnsChanged;

    public void AddRows(IReadOnlyList<TRow> rows)
    {
        _allRows.AddRange(rows);
        if (_sortColumn == null && _columns.All(c => c.Filter == null))
        {
            _shown.AddRange(rows);
            UpdateCount();
            return;
        }
        // Sorted or filtered: one refresh for a burst of batches.
        if (_refreshPending)
            return;
        _refreshPending = true;
        DispatcherTimer.RunOnce(() =>
        {
            _refreshPending = false;
            Refresh();
        }, TimeSpan.FromMilliseconds(500));
    }

    public void Select(TRow row)
    {
        _table.SelectedItem = row;
        _table.ScrollIntoView(row);
    }

    /// <summary>Redraws the cells, as after a change to how values are formatted.</summary>
    public void RefreshCells() => RebuildColumns();

    private void Table_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SelectedRow is { } row)
        {
            RowActivated?.Invoke(this, row);
            e.Handled = true;
        }
    }

    private void Table_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is Visual v && v.FindAncestorOfType<TableViewColumnHeader>() != null)
            return; // the header has its own menu
        var menu = new ContextMenu();
        BuildContextMenu?.Invoke(menu);
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("Select Columns...", SelectColumnsAsync));
        menu.Open(_table);
        e.Handled = true;
    }

    private static MenuItem MenuItem(string header, Func<Task> action) => Controls.GraphControl.MenuItem(header, action);

    private void RebuildColumns()
    {
        _table.Columns.Clear();
        foreach (var column in _columns.Where(c => c.Visible))
        {
            var captured = column;
            _table.Columns.Add(new TableViewColumn
            {
                // The header is text, and its template makes a control for each presenter that shows
                // it: the table can show a header in a new presenter, and a control can have only one
                // parent.
                Header = captured.Header,
                HeaderTemplate = new FuncDataTemplate<string>((_, _) => CreateHeader(captured)),
                Width = new GridLength(captured.Width),
                MinWidth = 30,
                CanUserResize = true,
                CellTemplate = new FuncDataTemplate<TRow>((row, _) => new TextBlock
                {
                    Text = row == null ? string.Empty : captured.Text(row),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = captured.IsRightAligned ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    Margin = new Thickness(3, 0),
                }),
            });
        }
    }

    private TextBlock CreateHeader(ListColumn<TRow> column)
    {
        string glyph = _sortColumn == column ? (_sortDescending ? " ▼" : " ▲") : string.Empty;
        string filter = column.Filter != null ? " ⧩" : string.Empty;
        var text = new TextBlock
        {
            Text = column.Header + glyph + filter,
            FontWeight = column.Filter != null ? FontWeight.Bold : FontWeight.Normal,
            Background = Brushes.Transparent,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        text.Tapped += (_, _) =>
        {
            if (_sortColumn == column)
                _sortDescending = !_sortDescending;
            else
                (_sortColumn, _sortDescending) = (column, false);
            Refresh();
        };
        text.ContextRequested += (_, e) =>
        {
            var menu = new ContextMenu();
            menu.Items.Add(MenuItem("Sort Ascending", () => SortBy(column, false)));
            menu.Items.Add(MenuItem("Sort Descending", () => SortBy(column, true)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Filter...", () => ShowFilterAsync(column, text)));
            var clear = MenuItem("Clear Filter", () => { column.Filter = null; Refresh(); return Task.CompletedTask; });
            clear.IsEnabled = column.Filter != null;
            menu.Items.Add(clear);
            var clearAll = MenuItem("Clear All Filters", () => { foreach (var c in _columns) c.Filter = null; Refresh(); return Task.CompletedTask; });
            clearAll.IsEnabled = _columns.Any(c => c.Filter != null);
            menu.Items.Add(clearAll);
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Select Columns...", SelectColumnsAsync));
            menu.Open(text);
            e.Handled = true;
        };
        return text;
    }

    private Task SortBy(ListColumn<TRow> column, bool descending)
    {
        (_sortColumn, _sortDescending) = (column, descending);
        Refresh();
        return Task.CompletedTask;
    }

    private void Refresh()
    {
        var selected = SelectedRow;
        IEnumerable<TRow> rows = _allRows;
        foreach (var column in _columns.Where(c => c.Filter != null))
        {
            var filter = column.Filter!;
            rows = rows.Where(row =>
            {
                var value = column.Text(row);
                return filter.Contains(string.IsNullOrEmpty(value) ? Blank : value);
            });
        }
        if (_sortColumn != null)
        {
            var key = _sortColumn.SortKey;
            rows = _sortDescending
                ? rows.OrderByDescending(key, Comparer<IComparable?>.Default)
                : rows.OrderBy(key, Comparer<IComparable?>.Default);
        }
        _shown.Clear();
        _shown.AddRange(rows.ToList());
        RebuildColumns();
        UpdateCount();
        if (selected != null && _shown.Contains(selected))
            Select(selected);
    }

    private void UpdateCount()
    {
        _countText.Text = _shown.Count == _allRows.Count
            ? _allRows.Count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " rows"
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, "{0:N0} of {1:N0} rows", _shown.Count, _allRows.Count);
    }

    /// <summary>A checklist of the column's distinct values; the rows with an unchecked value are hidden.</summary>
    private Task ShowFilterAsync(ListColumn<TRow> column, Control anchor)
    {
        // The values of rows the other filters keep, so the list offers only what can be seen.
        var otherFilters = _columns.Where(c => c != column && c.Filter != null).ToList();
        var values = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var row in _allRows)
        {
            if (otherFilters.Any(c => !c.Filter!.Contains(NonEmpty(c.Text(row)))))
                continue;
            values.Add(NonEmpty(column.Text(row)));
            if (values.Count > 5000)
                break;
        }

        var boxes = values.Select(v => new CheckBox { Content = v, IsChecked = column.Filter == null || column.Filter.Contains(v) }).ToList();
        var search = new TextBox { PlaceholderText = "Search", Margin = new Thickness(0, 0, 0, 4) };
        var all = new CheckBox { Content = "(Select All)", IsChecked = boxes.All(b => b.IsChecked == true) };
        var nonBlanks = new Button { Content = "Non-blanks", Margin = new Thickness(0, 0, 4, 0) };
        var list = new StackPanel();
        foreach (var box in boxes)
            list.Children.Add(box);
        search.TextChanged += (_, _) =>
        {
            var term = search.Text ?? string.Empty;
            foreach (var box in boxes)
                box.IsVisible = ((string)box.Content!).Contains(term, StringComparison.CurrentCultureIgnoreCase);
        };
        all.IsCheckedChanged += (_, _) =>
        {
            foreach (var box in boxes.Where(b => b.IsVisible))
                box.IsChecked = all.IsChecked == true;
        };
        nonBlanks.Click += (_, _) =>
        {
            foreach (var box in boxes)
                box.IsChecked = (string)box.Content! != Blank;
        };

        var ok = new Button { Content = "OK", IsDefault = true, Width = 70, Margin = new Thickness(0, 0, 4, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 70 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        buttons.Children.Add(nonBlanks);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var content = new DockPanel { Width = 260 };
        DockPanel.SetDock(search, PanelDock.Top);
        DockPanel.SetDock(all, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        content.Children.Add(search);
        content.Children.Add(all);
        content.Children.Add(buttons);
        content.Children.Add(new ScrollViewer { Content = list, MaxHeight = 320 });

        var flyout = new Flyout { Content = content, Placement = PlacementMode.Bottom };
        ok.Click += (_, _) =>
        {
            var kept = boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Content!).ToHashSet();
            column.Filter = kept.Count == boxes.Count ? null : kept;
            flyout.Hide();
            Refresh();
        };
        cancel.Click += (_, _) => flyout.Hide();
        flyout.ShowAt(anchor);
        return Task.CompletedTask;
    }

    private static string NonEmpty(string value) => string.IsNullOrEmpty(value) ? Blank : value;

    private async Task SelectColumnsAsync()
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner == null)
            return;
        var boxes = _columns.Select(c => new CheckBox { Content = c.Header, IsChecked = c.Visible }).ToList();
        var list = new StackPanel { Margin = new Thickness(8) };
        foreach (var box in boxes)
            list.Children.Add(box);
        var ok = new Button { Content = "OK", IsDefault = true, Width = 70, Margin = new Thickness(0, 0, 4, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 70 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(new ScrollViewer { Content = list });
        var dialog = new Window
        {
            Title = "Select Columns",
            Width = 280,
            Height = 460,
            Content = panel,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        bool accepted = false;
        ok.Click += (_, _) =>
        {
            accepted = true;
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(owner);
        if (!accepted)
            return;
        for (int i = 0; i < boxes.Count; ++i)
            _columns[i].Visible = boxes[i].IsChecked == true;
        if (!_columns.Any(c => c.Visible))
            _columns[0].Visible = true;
        RebuildColumns();
        ColumnsChanged?.Invoke(this, EventArgs.Empty);
    }
}

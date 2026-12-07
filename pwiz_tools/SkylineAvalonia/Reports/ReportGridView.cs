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

using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Internal;
using pwiz.Common.DataBinding.Layout;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.ElementLocators.ExportAnnotations;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.SkylineAvalonia.Reports.Editor;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>A report the grid can show: its view, the layout saved with it, and where its rows come from.</summary>
internal sealed record ReportChoice(string Name, ViewInfo ViewInfo, ViewLayout? Layout, IRowSource RowSource)
{
    public override string ToString() => Name;
}

/// <summary>
/// A Skyline live report: a choice of reports at the top, as Skyline's grid has, and the rows of
/// the chosen one below. The report is run by pwiz.Common's <see cref="SynchronousQuery"/> -
/// the same query a report export runs - which applies its filters, sorts and pivots, and the
/// cells are formatted as an export formats them. Click a header to sort by it; the Find box
/// keeps the rows with the text in any column.
/// </summary>
internal class ReportGridView : UserControl
{
    private readonly ComboBox _reports = new() { MinWidth = 220, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBox _find = new() { Width = 200, PlaceholderText = "Find" };
    private readonly TextBlock _records = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), Foreground = Brushes.DimGray };
    private readonly TextBlock _note = new() { Margin = new Thickness(6, 0, 6, 4), Foreground = Brushes.DarkOrange, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _message = new()
    {
        Margin = new Thickness(24), Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false,
    };
    private readonly TableView _table;
    private readonly AvaloniaList<ReportRow> _shown = new();
    private readonly DsvWriter _formatter = new(CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture, '\t');
    private List<ReportRow> _allRows = new();
    private ItemProperties _columns = ItemProperties.EMPTY;
    private int _sortColumn = -1;
    private bool _sortDescending;
    private CancellationTokenSource? _running;
    private bool _settingReports;
    private string? _preferredReport;
    private string? _currentCellReport;
    private readonly MenuItem _editReport = new() { Header = "_Edit Report..." };
    private readonly MenuItem _copyReport = new() { Header = "_Copy Report..." };
    private readonly MenuItem _deleteReport = new() { Header = "_Delete Report" };

    public ReportGridView()
    {
        _editReport.Click += (_, _) => EditReport(false);
        _copyReport.Click += (_, _) => EditReport(true);
        _deleteReport.Click += (_, _) => DeleteReport();
        var reportMenu = new Button { Content = "▾", Padding = new Thickness(6, 2), Margin = new Thickness(0, 0, 8, 0) };
        ToolTip.SetTip(reportMenu, "Edit, copy or delete the report");
        var flyout = new MenuFlyout { Items = { _editReport, _copyReport, _deleteReport } };
        flyout.Opening += (_, _) => UpdateReportMenu();
        reportMenu.Flyout = flyout;
        _table = new TableView { ItemsSource = _shown, SelectionMode = SelectionMode.Multiple, CanUserResizeColumns = true };
        _table.SelectionChanged += (_, _) => SelectedRowChanged?.Invoke(this, EventArgs.Empty);
        _reports.SelectionChanged += (_, _) =>
        {
            if (!_settingReports && _reports.SelectedItem is ReportChoice choice)
                Run(choice);
        };
        _find.TextChanged += (_, _) => ApplyFindAndSort();

        var toolbar = new DockPanel { Margin = new Thickness(4) };
        var reportsLabel = new TextBlock { Text = "Reports:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        DockPanel.SetDock(reportsLabel, PanelDock.Left);
        DockPanel.SetDock(_reports, PanelDock.Left);
        DockPanel.SetDock(reportMenu, PanelDock.Left);
        DockPanel.SetDock(_find, PanelDock.Right);
        toolbar.Children.Add(reportsLabel);
        toolbar.Children.Add(_reports);
        toolbar.Children.Add(reportMenu);
        toolbar.Children.Add(_find);
        DockPanel.SetDock(_records, PanelDock.Left);
        toolbar.Children.Add(_records);

        var panel = new DockPanel();
        DockPanel.SetDock(toolbar, PanelDock.Top);
        DockPanel.SetDock(_note, PanelDock.Top);
        panel.Children.Add(toolbar);
        panel.Children.Add(_note);
        // A message, when there is one, stands in the middle of the empty grid.
        panel.Children.Add(new Panel { Children = { _table, _message } });
        Content = panel;
    }

    /// <summary>The row selected in the grid, as the report's row object (a Peptide, an AuditLogRow...).</summary>
    public object? SelectedRowValue => (_table.SelectedItem as ReportRow)?.Item.Value;

    public event EventHandler? SelectedRowChanged;

    /// <summary>
    /// Offers these reports, keeping the one shown if it is still among them (by name), else
    /// showing <paramref name="defaultName"/> or the first.
    /// </summary>
    public void SetReports(IReadOnlyList<ReportChoice> reports, string? defaultName = null)
    {
        var current = _preferredReport ?? (_reports.SelectedItem as ReportChoice)?.Name;
        _preferredReport = null;
        var choice = reports.FirstOrDefault(r => r.Name == current)
                     ?? reports.FirstOrDefault(r => r.Name == defaultName)
                     ?? reports.FirstOrDefault();
        _settingReports = true;
        try
        {
            _reports.ItemsSource = reports;
            _reports.SelectedItem = choice;
        }
        finally
        {
            _settingReports = false;
        }
        if (choice != null)
            Run(choice);
        else
            Show(ReportResults.EMPTY, null);
    }

    /// <summary>Shows a message in place of rows, for a grid that has nothing to show yet.</summary>
    public void ShowMessage(string message)
    {
        _running?.Cancel();
        _reports.ItemsSource = null;
        Show(ReportResults.EMPTY, null);
        _records.Text = string.Empty;
        _message.Text = message;
        _message.IsVisible = true;
    }

    /// <summary>A note above the rows, kept until the next report runs.</summary>
    public void ShowStatus(string text)
    {
        _note.Text = text;
        _note.IsVisible = !string.IsNullOrEmpty(text);
    }

    /// <summary>
    /// How the report editor shows this grid's columns: the Document Grid's lists the columns that follow
    /// a replicate as Skyline does, and offers to pivot replicates and isotope labels.
    /// </summary>
    protected virtual IViewTransformer? ViewTransformer => null;

    /// <summary>
    /// The user's saved reports changed: offer the reports again, showing <paramref name="reportName"/>.
    /// A grid that offers no saved reports does nothing.
    /// </summary>
    protected virtual void ReportsChanged(string? reportName)
    {
    }

    /// <summary>Asks the next <see cref="SetReports"/> to show this report.</summary>
    protected void PreferReport(string? reportName)
    {
        _preferredReport = reportName;
    }

    private ReportChoice? CurrentReport => _reports.SelectedItem as ReportChoice;

    private static bool IsSaved(ReportChoice choice) => Equals(choice.ViewInfo.ViewGroup, PersistedViews.MainGroup);

    private void UpdateReportMenu()
    {
        var current = CurrentReport;
        _editReport.IsEnabled = _copyReport.IsEnabled = current != null;
        _deleteReport.IsEnabled = current != null && IsSaved(current);
    }

    /// <summary>
    /// Edits the report shown, as the grid's Edit Report and Copy Report do: a built-in report, or a copy,
    /// is edited as a new report without a name, and is saved among the user's reports (the Main group).
    /// </summary>
    private void EditReport(bool copy)
    {
        var current = CurrentReport;
        if (current == null || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        bool saved = IsSaved(current) && !copy;
        var viewSpec = current.ViewInfo.GetViewSpec();
        if (!saved)
            viewSpec = viewSpec.SetName(string.Empty);
        var viewInfo = new ViewInfo(current.ViewInfo.ParentColumn, viewSpec);
        var savedReports = Settings.Default.PersistedViews.GetViewSpecList(PersistedViews.MainGroup.Id) ?? ViewSpecList.EMPTY;
        var editor = new ViewEditorWindow(viewInfo, ViewTransformer, savedReports.ViewSpecs.Select(spec => spec.Name));
        string? originalName = saved ? current.Name : null;
        editor.ShowDialog<ViewSpec?>(owner).ContinueWith(task =>
        {
            var newViewSpec = task.Result;
            if (newViewSpec == null)
                return;
            var list = Settings.Default.PersistedViews.GetViewSpecList(PersistedViews.MainGroup.Id) ?? ViewSpecList.EMPTY;
            list = list.ReplaceView(originalName, new ViewSpecLayout(newViewSpec, list.GetViewLayouts(newViewSpec.Name)));
            SaveReports(list);
            ReportsChanged(newViewSpec.Name);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void DeleteReport()
    {
        var current = CurrentReport;
        if (current == null || !IsSaved(current))
            return;
        var list = Settings.Default.PersistedViews.GetViewSpecList(PersistedViews.MainGroup.Id) ?? ViewSpecList.EMPTY;
        SaveReports(list.ReplaceView(current.Name, null));
        ReportsChanged(null);
    }

    /// <summary>
    /// Saves the user's reports in Skyline's settings. Unlike Skyline, the open document's own copy of
    /// its reports is not changed, since this version of Skyline does not save documents.
    /// </summary>
    private static void SaveReports(ViewSpecList list)
    {
        Settings.Default.PersistedViews.SetViewSpecList(PersistedViews.MainGroup.Id, list);
        Settings.Default.Save();
    }

    // ===== The grid as the AI Connector drives it =====

    /// <summary>Whether a report is still running, so the rows shown are not yet its rows.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>The message shown in place of rows, as when a document has no audit log, or null.</summary>
    public string? Message => _message.IsVisible ? _message.Text : null;

    /// <summary>The cell a paste starts at, as a column index and an index into the rows shown.</summary>
    public (int Column, int Row) CurrentCell { get; private set; }

    /// <summary>The column headers and the rows shown, as tab-separated columns and newline-separated rows.</summary>
    public string GetText()
    {
        var lines = new List<string> { string.Join('\t', _columns.Select(column => column.DisplayName)) };
        lines.AddRange(_shown.Select(row => string.Join('\t', Enumerable.Range(0, _columns.Count).Select(column => Text(row, column)))));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Makes a cell the current one, selecting its row and scrolling to it.</summary>
    public void SetCurrentCell(int column, int row)
    {
        if (column < 0 || column >= _columns.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(column), string.Format(CultureInfo.InvariantCulture,
                @"The grid has {0} columns, numbered from 0.", _columns.Count));
        }
        if (row < 0 || row >= _shown.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(row), string.Format(CultureInfo.InvariantCulture,
                @"The grid shows {0} rows, numbered from 0.", _shown.Count));
        }
        CurrentCell = (column, row);
        _table.SelectedIndex = row;
        _table.ScrollIntoView(row);
    }

    /// <summary>
    /// Pastes tab-separated text at the current cell, filling down and to the right as Skyline's grid does:
    /// read-only columns are skipped, and text past the last row or column is left out. The cells change
    /// together, as one change of the document. Returns how many cells were set.
    /// </summary>
    public int Paste(string text)
    {
        var report = CurrentReport ?? throw new InvalidOperationException(@"The grid shows no report.");
        if (IsRunning)
            throw new InvalidOperationException(@"The report is still running. Try again when it shows its rows.");
        if (report.ViewInfo.DataSchema is not SkylineDataSchema dataSchema)
            throw new InvalidOperationException(@"The report " + report.Name + @" cannot be changed.");
        var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        var (firstColumn, firstRow) = CurrentCell;
        int cellCount = 0;
        dataSchema.BeginBatchModifyDocument();
        try
        {
            for (int i = 0; i < lines.Length && firstRow + i < _shown.Count; i++)
            {
                var item = _shown[firstRow + i].Item;
                var values = lines[i].Split('\t');
                for (int j = 0; j < values.Length && firstColumn + j < _columns.Count; j++)
                {
                    var descriptor = _columns[firstColumn + j];
                    if (descriptor.IsReadOnly)
                        continue;
                    descriptor.SetValue(item, ConvertValue(values[j], descriptor));
                    cellCount++;
                }
            }
            if (cellCount == 0)
            {
                dataSchema.RollbackBatchModifyDocument();
                return 0;
            }
            dataSchema.CommitBatchModifyDocument(@"Paste",
                new BatchModifyInfo(BatchModifyAction.Paste, report.Name, RowFilter.Empty, text));
            return cellCount;
        }
        catch (Exception)
        {
            dataSchema.RollbackBatchModifyDocument();
            throw;
        }
    }

    /// <summary>
    /// A cell's text as its column's value. A column Skyline imports text into, like Standard Type, reads it
    /// as an import of properties does; otherwise empty is no value, and the type's converter reads the rest.
    /// </summary>
    private static object? ConvertValue(string text, PropertyDescriptor descriptor)
    {
        var type = Nullable.GetUnderlyingType(descriptor.PropertyType) ?? descriptor.PropertyType;
        try
        {
            if (descriptor is ColumnPropertyDescriptor { DisplayColumn.ColumnDescriptor: { } column } &&
                new TextColumnWrapper(column).Formatter is { } formatter)
            {
                return formatter.ParseValue(CultureInfo.CurrentCulture, text);
            }
            if (type == typeof(string))
                return text;
            if (text.Length == 0)
                return null;
            var converter = descriptor.Converter;
            if (converter != null && converter.CanConvertFrom(typeof(string)))
                return converter.ConvertFromString(null, CultureInfo.CurrentCulture, text);
            return Convert.ChangeType(text, type, CultureInfo.CurrentCulture);
        }
        catch (Exception e)
        {
            throw new FormatException(string.Format(CultureInfo.InvariantCulture,
                @"{0} is not a value of the column {1}: {2}", text, descriptor.DisplayName, e.Message), e);
        }
    }

    private void Run(ReportChoice choice)
    {
        _running?.Cancel();
        IsRunning = true;
        // The current cell stays where it was while the same report runs again, as after a paste
        if (choice.Name != _currentCellReport)
            CurrentCell = (0, 0);
        _currentCellReport = choice.Name;
        var cancellation = _running = new CancellationTokenSource();
        _records.Text = "Running " + choice.Name + "...";
        ShowStatus(string.Empty);
        _message.IsVisible = false;
        var token = cancellation.Token;
        Task.Run(() =>
        {
            try
            {
                var results = SynchronousQuery.GetReportResults(token, choice.ViewInfo, choice.Layout, choice.RowSource);
                Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested)
                        Show(results, choice.Layout);
                });
            }
            catch (OperationCanceledException)
            {
                // a newer report or document replaced this one
            }
            catch (Exception e)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested)
                    {
                        Show(ReportResults.EMPTY, null);
                        _message.Text = "Error: " + e.Message;
                        _message.IsVisible = true;
                    }
                });
            }
        }, token);
    }

    private void Show(ReportResults results, ViewLayout? layout)
    {
        IsRunning = false;
        _columns = results.ItemProperties;
        var formats = new ColumnFormats();
        layout?.ApplyFormats(formats);
        _formatter.ColumnFormats = formats;
        _allRows = results.RowItems.Select(item => new ReportRow(item, _columns.Count)).ToList();
        _sortColumn = -1;
        RebuildColumns();
        ApplyFindAndSort();
    }

    private void RebuildColumns()
    {
        _table.Columns.Clear();
        for (int i = 0; i < _columns.Count; ++i)
        {
            int column = i;
            var descriptor = _columns[i];
            bool numeric = IsNumeric(descriptor.PropertyType);
            // The header is text, and its template makes a control for each presenter that shows it:
            // the table can show a header in a new presenter, and a control can have only one parent.
            _table.Columns.Add(new TableViewColumn
            {
                Header = descriptor.DisplayName + (_sortColumn == column ? (_sortDescending ? " ▼" : " ▲") : string.Empty),
                HeaderTemplate = new FuncDataTemplate<string>((text, _) =>
                {
                    var header = new TextBlock
                    {
                        Text = text,
                        Background = Brushes.Transparent,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    };
                    ToolTip.SetTip(header, descriptor.DisplayName);
                    header.Tapped += (_, _) =>
                    {
                        if (_sortColumn == column)
                            _sortDescending = !_sortDescending;
                        else
                            (_sortColumn, _sortDescending) = (column, false);
                        RebuildColumns();
                        ApplyFindAndSort();
                    };
                    return header;
                }),
                Width = new GridLength(Math.Clamp(descriptor.DisplayName.Length * 7 + 24, 70, 220)),
                MinWidth = 30,
                CanUserResize = true,
                CellTemplate = new FuncDataTemplate<ReportRow>((row, _) => new TextBlock
                {
                    Text = row == null ? string.Empty : Text(row, column),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = numeric ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    Margin = new Thickness(3, 0),
                }),
            });
        }
    }

    private string Text(ReportRow row, int column)
    {
        var cells = row.Cells;
        if (cells[column] == null)
        {
            try
            {
                cells[column] = _formatter.GetFormattedValue(row.Item, _columns[column]);
            }
            catch (Exception e)
            {
                cells[column] = "#" + e.GetType().Name;
            }
        }
        return cells[column]!;
    }

    private void ApplyFindAndSort()
    {
        IEnumerable<ReportRow> rows = _allRows;
        var find = _find.Text;
        if (!string.IsNullOrEmpty(find))
        {
            rows = rows.Where(row => Enumerable.Range(0, _columns.Count)
                .Any(c => Text(row, c).Contains(find, StringComparison.CurrentCultureIgnoreCase)));
        }
        if (_sortColumn >= 0 && _sortColumn < _columns.Count)
        {
            var descriptor = _columns[_sortColumn];
            int column = _sortColumn;
            Func<ReportRow, object?> key = row => SortKey(row, descriptor, column);
            var comparer = Comparer<object?>.Create(CompareValues);
            rows = _sortDescending ? rows.OrderByDescending(key, comparer) : rows.OrderBy(key, comparer);
        }
        _shown.Clear();
        _shown.AddRange(rows.ToList());
        if (CurrentCell.Row >= _shown.Count || CurrentCell.Column >= _columns.Count)
            CurrentCell = (0, 0);
        _records.Text = _shown.Count == _allRows.Count
            ? string.Format(CultureInfo.CurrentCulture, "Records: {0:N0}", _allRows.Count)
            : string.Format(CultureInfo.CurrentCulture, "Records: {0:N0} of {1:N0}", _shown.Count, _allRows.Count);
    }

    private object? SortKey(ReportRow row, PropertyDescriptor descriptor, int column)
    {
        try
        {
            var value = descriptor.GetValue(row.Item);
            return value is IComparable ? value : Text(row, column);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int CompareValues(object? x, object? y)
    {
        if (x == null || y == null)
            return x == null ? (y == null ? 0 : -1) : 1;
        if (x.GetType() == y.GetType() && x is IComparable comparable)
            return comparable.CompareTo(y);
        return string.Compare(x.ToString(), y.ToString(), StringComparison.CurrentCultureIgnoreCase);
    }

    private static bool IsNumeric(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(double) || type == typeof(float) || type == typeof(int) || type == typeof(long) || type == typeof(decimal);
    }

    /// <summary>A row of the report, with its cells' text made as they are first shown.</summary>
    private sealed class ReportRow
    {
        public ReportRow(RowItem item, int columnCount)
        {
            Item = item;
            Cells = new string?[columnCount];
        }

        public RowItem Item { get; }
        public string?[] Cells { get; }
    }
}

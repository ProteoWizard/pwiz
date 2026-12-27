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
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// A small grid of text cells a user types into, as a WinForms DataGridView. One that lets the user add rows
/// has a new row last, and typing or pasting into it adds a row after it. A column of choices shows a
/// drop-down list in each cell, a column of check boxes, each read as True or False, and a read-only
/// column text the user cannot change. Pasting tab-separated text fills cells down and to the right of the
/// current cell, as Ctrl-V does in Skyline's grids; Ctrl-V does that here when the clipboard holds more than one
/// cell's text, and otherwise pastes into the cell being edited.
/// </summary>
internal sealed class EditableGrid : UserControl
{
    private readonly IReadOnlyList<EditableGridColumn> _columns;
    private readonly bool _allowNewRow;
    private readonly Grid _cells = new();
    // The values of the rows, the new row last when there is one
    private readonly List<string[]> _values = new();
    private readonly List<Control[]> _rowControls = new();
    private readonly HashSet<int> _hiddenColumns = new();
    private bool _updating;

    public EditableGrid(IReadOnlyList<EditableGridColumn> columns, bool allowNewRow = true)
    {
        _columns = columns;
        _allowNewRow = allowNewRow;
        _cells.ColumnDefinitions = new ColumnDefinitions(string.Join(@",", columns.Select(column => column.Width)));
        _cells.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int i = 0; i < columns.Count; i++)
        {
            var header = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(240, 240, 240)),
                BorderBrush = Brushes.LightGray,
                BorderThickness = new Thickness(0, 0, 1, 1),
                Child = new TextBlock { Text = columns[i].Header, Margin = new Thickness(4, 2), FontWeight = FontWeight.SemiBold },
            };
            Grid.SetColumn(header, i);
            _cells.Children.Add(header);
        }
        if (_allowNewRow)
            AddRow();
        Content = new Border
        {
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = _cells, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
        };
        // Before the cell's text box, which would paste the whole text into itself
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control && PasteCellsFromClipboard())
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// Starts pasting the clipboard's text into the cells when it is tab-separated or has more than one line, as
    /// <see cref="Paste"/> does. Returns false, leaving the paste to the cell being edited, when there is no clipboard.
    /// </summary>
    private bool PasteCellsFromClipboard()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return false;
        // The clipboard is read asynchronously, so a single cell's text is put in the current cell here too
        clipboard.TryGetTextAsync().ContinueWith(task =>
        {
            if (task.IsFaulted || string.IsNullOrEmpty(task.Result))
                return;
            var text = task.Result;
            try
            {
                if (text.TrimEnd('\r', '\n').IndexOfAny(new[] { '\t', '\n' }) >= 0)
                    Paste(text);
                else if (_rowControls[CurrentCell.Row][CurrentCell.Column] is TextBox { IsReadOnly: false } textBox)
                    textBox.SelectedText = text.TrimEnd('\r', '\n');
            }
            catch (FormatException e)
            {
                if (TopLevel.GetTopLevel(this) is Window owner)
                    _ = MessageDialog.ShowAsync(owner, e.Message, MainWindow.AppName);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return true;
    }

    /// <summary>Raised when the user or a paste changes a cell, or rows are added or deleted.</summary>
    public event EventHandler? CellsChanged;

    /// <summary>Raised after a paste, with the index of the first row it changed and how many it changed.</summary>
    public event Action<int, int>? RowsPasted;

    /// <summary>Raised when another cell becomes the current one, as a click or the keyboard moves to it.</summary>
    public event EventHandler? CurrentCellChanged;

    private (int Column, int Row) _currentCell;

    /// <summary>The cell a paste starts at, as a column index and a row index, the new row counted.</summary>
    public (int Column, int Row) CurrentCell
    {
        get => _currentCell;
        private set
        {
            if (_currentCell == value)
                return;
            _currentCell = value;
            CurrentCellChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Shows or hides a column, which keeps its values, as DataGridViewColumn.Visible.</summary>
    public void SetColumnVisible(int column, bool visible)
    {
        if (!(visible ? _hiddenColumns.Remove(column) : _hiddenColumns.Add(column)))
            return;
        _cells.ColumnDefinitions[column].Width = visible ? GridLength.Parse(_columns[column].Width) : new GridLength(0);
        foreach (var control in _cells.Children.Where(child => Grid.GetColumn(child) == column))
            control.IsVisible = visible;
    }

    /// <summary>
    /// Shows again which cells the user may change, after a change to what a column's
    /// <see cref="EditableGridColumn.RowReadOnly"/> says of a row.
    /// </summary>
    public void UpdateReadOnly()
    {
        for (int row = 0; row < _rowControls.Count; row++)
        {
            for (int column = 0; column < _columns.Count; column++)
            {
                bool readOnly = IsReadOnly(column, row);
                switch (_rowControls[row][column])
                {
                    case CheckBox checkBox:
                        checkBox.IsEnabled = !readOnly;
                        break;
                    case TextBox textBox:
                        textBox.IsReadOnly = readOnly;
                        break;
                    case ComboBox comboBox:
                        comboBox.IsEnabled = !readOnly;
                        break;
                }
            }
        }
    }

    /// <summary>
    /// Offers again what <see cref="EditableGridColumn.RowChoices"/> says of each row, after a change to it. A value that
    /// is no longer one of the choices stays, as one more of them.
    /// </summary>
    public void UpdateChoices()
    {
        _updating = true;
        for (int row = 0; row < _rowControls.Count; row++)
        {
            for (int column = 0; column < _columns.Count; column++)
            {
                if (_columns[column].RowChoices == null || _rowControls[row][column] is not ComboBox comboBox)
                    continue;
                var choices = Choices(column, row)!;
                string value = _values[row][column];
                if (value.Length > 0 && !choices.Contains(value))
                    choices = choices.Append(value).ToList();
                if (comboBox.ItemsSource is IEnumerable<string> current && current.SequenceEqual(choices))
                    continue;
                comboBox.ItemsSource = choices;
                comboBox.SelectedItem = value.Length == 0 ? null : value;
            }
        }
        _updating = false;
    }

    private bool IsReadOnly(int column, int row) =>
        _columns[column].IsReadOnly || _columns[column].IsColorSwatch || _columns[column].ButtonClicked != null || _columns[column].RowReadOnly?.Invoke(row) == true;

    /// <summary>The number of rows, the new row counted, as a DataGridView counts them.</summary>
    public int RowCount => _values.Count;

    /// <summary>The values of the rows, the new row left out. A cell with nothing in it is empty.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Rows => _values.Take(_values.Count - NewRowCount).Select(row => (IReadOnlyList<string>)row.ToArray()).ToList();

    private int NewRowCount => _allowNewRow ? 1 : 0;

    /// <summary>Shows these rows, and an empty new row after them when the user may add rows.</summary>
    public void SetRows(IEnumerable<IReadOnlyList<string>> rows)
    {
        while (_values.Count > 0)
            RemoveLastRow();
        foreach (var values in rows)
        {
            AddRow();
            for (int i = 0; i < _columns.Count; i++)
                SetCell(i, _values.Count - 1, i < values.Count ? values[i] : string.Empty);
        }
        if (_allowNewRow)
            AddRow();
        CurrentCell = (0, 0);
        CellsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Whether the user is typing into a cell.</summary>
    public bool IsTyping(int column, int row) =>
        row < _rowControls.Count && _rowControls[row][column] is TextBox { IsFocused: true, IsReadOnly: false };

    /// <summary>Draws the text of a cell the user types into as an error, or as other text.</summary>
    public void ShowError(int column, int row, bool isError)
    {
        if (_rowControls[row][column] is not TextBox textBox)
            return;
        if (isError)
            textBox.Foreground = Brushes.Red;
        else
            textBox.ClearValue(ForegroundProperty);
    }

    /// <summary>Changes the value of one cell without raising <see cref="CellsChanged"/>.</summary>
    public void SetValue(int column, int row, string value) => SetCell(column, row, value);

    /// <summary>Deletes the row of the current cell, unless it is the new row.</summary>
    public void DeleteCurrentRow()
    {
        int row = CurrentCell.Row;
        if (row >= _values.Count - NewRowCount)
            return;
        var rows = Rows.Where((_, i) => i != row).ToList();
        SetRows(rows);
        CurrentCell = (CurrentCell.Column, Math.Max(0, Math.Min(row, _values.Count - 1)));
    }

    /// <summary>
    /// The headers of the visible columns and the rows, the new row left out, as tab-separated columns and newline-separated rows,
    /// with tabs and line breaks in a header or cell escaped, as Skyline's grids give theirs.
    /// </summary>
    public string GetText()
    {
        var lines = new List<string> { TextUtil.ToEscapedTSV(_columns.Select(column => column.Header).Where((_, i) => !_hiddenColumns.Contains(i))) };
        lines.AddRange(Rows.Select(row => TextUtil.ToEscapedTSV(row.Where((_, i) => !_hiddenColumns.Contains(i)))));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Clicks the button in a cell.</summary>
    public void ClickCell(int column, int row)
    {
        SetCurrentCell(column, row);
        if (_rowControls[row][column] is not Button button)
        {
            throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                @"The cell at column {0}, row {1} is not a button.", column, row));
        }
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>Makes a cell the current one, as clicking it does. The new row may be the current one.</summary>
    public void SetCurrentCell(int column, int row)
    {
        if (column < 0 || column >= _columns.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(column), string.Format(CultureInfo.InvariantCulture,
                @"Column {0} is out of range; the grid has {1} columns, numbered from 0.", column, _columns.Count));
        }
        if (row < 0 || row >= _values.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(row), string.Format(CultureInfo.InvariantCulture,
                @"Row {0} is out of range; the grid has {1} rows, numbered from 0.", row, _values.Count));
        }
        CurrentCell = (column, row);
        _rowControls[row][column].BringIntoView();
    }

    /// <summary>
    /// Pastes tab-separated text at the current cell, filling down and to the right: text past the last
    /// column is left out, as is text for a read-only column, and rows are added for text past the last row
    /// when the user may add rows, else left out too. A cell of a column of choices takes one of its choices,
    /// or nothing. Returns how many cells were set.
    /// </summary>
    public int Paste(string text)
    {
        var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        var (firstColumn, firstRow) = CurrentCell;
        if (!_allowNewRow)
            lines = lines.Take(Math.Max(0, _values.Count - firstRow)).ToArray();
        // Every value is checked before any cell changes, so a paste with a bad value changes nothing
        var values = lines.Select(line => line.Split('\t').Take(_columns.Count - firstColumn).ToArray()).ToList();
        for (int i = 0; i < values.Count; i++)
        {
            for (int j = 0; j < values[i].Length; j++)
                values[i][j] = ParseValue(firstColumn + j, firstRow + i, values[i][j]);
        }
        int cellCount = 0;
        for (int i = 0; i < values.Count; i++)
        {
            int row = firstRow + i;
            while (_allowNewRow && row >= _values.Count - 1)
            {
                FillNewRowValues(_values.Count - 1);
                AddRow();
            }
            for (int j = 0; j < values[i].Length; j++)
            {
                if (IsReadOnly(firstColumn + j, row))
                    continue;
                SetCell(firstColumn + j, row, values[i][j]);
                cellCount++;
            }
        }
        CellsChanged?.Invoke(this, EventArgs.Empty);
        RowsPasted?.Invoke(firstRow, values.Count);
        return cellCount;
    }

    private string ParseValue(int column, int row, string text)
    {
        if (_columns[column].IsCheckBox && !_columns[column].IsReadOnly)
        {
            if (!bool.TryParse(text.Trim(), out bool isChecked))
            {
                throw new FormatException(string.Format(CultureInfo.InvariantCulture,
                    @"{0} is not True or False, the values of the check boxes of the column {1}.", text, _columns[column].Header));
            }
            return isChecked.ToString();
        }
        var choices = Choices(column, row);
        if (choices == null || text.Length == 0 || _columns[column].IsReadOnly)
            return text;
        return choices.FirstOrDefault(choice => string.Equals(choice, text, StringComparison.CurrentCultureIgnoreCase))
               ?? throw new FormatException(string.Format(CultureInfo.InvariantCulture,
                   @"{0} is not a choice of the column {1}. Its choices are: {2}", text, _columns[column].Header, string.Join(@", ", choices)));
    }

    private IReadOnlyList<string>? Choices(int column, int row) => _columns[column].RowChoices?.Invoke(row) ?? _columns[column].Choices;

    private void SetCell(int column, int row, string value)
    {
        _updating = true;
        try
        {
            _values[row][column] = value;
            switch (_rowControls[row][column])
            {
                case TextBox textBox:
                    textBox.Text = value;
                    break;
                case ComboBox comboBox:
                    comboBox.SelectedItem = value.Length == 0 ? null : value;
                    break;
                case CheckBox checkBox:
                    checkBox.IsChecked = bool.TryParse(value, out bool isChecked) && isChecked;
                    break;
                case Border swatch:
                    swatch.Background = Color.TryParse(value, out var color) ? new SolidColorBrush(color) : null;
                    break;
            }
        }
        finally
        {
            _updating = false;
        }
    }

    private void AddRow()
    {
        int row = _values.Count;
        _values.Add(_columns.Select(column => column.IsCheckBox ? false.ToString() : string.Empty).ToArray());
        _cells.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var controls = new Control[_columns.Count];
        for (int i = 0; i < _columns.Count; i++)
        {
            int column = i;
            Control control;
            if (_columns[i].ButtonClicked is { } buttonClicked)
            {
                var button = new Button { Content = "...", Padding = new Thickness(6, 2), VerticalAlignment = VerticalAlignment.Stretch };
                button.Click += (_, _) =>
                {
                    CurrentCell = (column, row);
                    if (_allowNewRow && row == _values.Count - 1)
                    {
                        FillNewRowValues(row);
                        AddRow();
                        CellsChanged?.Invoke(this, EventArgs.Empty);
                    }
                    buttonClicked(row);
                };
                control = button;
            }
            else if (_columns[i].IsColorSwatch)
            {
                control = new Border { MinWidth = 24, MinHeight = 20 };
            }
            else if (_columns[i].IsCheckBox)
            {
                var checkBox = new CheckBox { IsEnabled = !IsReadOnly(i, row), HorizontalAlignment = HorizontalAlignment.Center };
                checkBox.IsCheckedChanged += (_, _) => OnUserEdit(column, row, (checkBox.IsChecked == true).ToString());
                control = checkBox;
            }
            else if (!_columns[i].IsReadOnly && Choices(i, row) is { } choices)
            {
                var comboBox = new ComboBox { ItemsSource = choices, HorizontalAlignment = HorizontalAlignment.Stretch };
                comboBox.SelectionChanged += (_, _) => OnUserEdit(column, row, comboBox.SelectedItem as string ?? string.Empty);
                control = comboBox;
            }
            else
            {
                var textBox = new TextBox { IsReadOnly = _columns[i].IsReadOnly };
                textBox.TextChanged += (_, _) => OnUserEdit(column, row, textBox.Text ?? string.Empty);
                control = textBox;
            }
            control.Margin = new Thickness(1);
            control.GotFocus += (_, _) => CurrentCell = (column, row);
            control.PointerPressed += (_, _) => CurrentCell = (column, row);
            Grid.SetColumn(control, column);
            Grid.SetRow(control, row + 1);
            control.IsVisible = !_hiddenColumns.Contains(column);
            _cells.Children.Add(control);
            controls[i] = control;
        }
        _rowControls.Add(controls);
    }

    private void RemoveLastRow()
    {
        foreach (var control in _rowControls[^1])
            _cells.Children.Remove(control);
        _rowControls.RemoveAt(_rowControls.Count - 1);
        _values.RemoveAt(_values.Count - 1);
        _cells.RowDefinitions.RemoveAt(_cells.RowDefinitions.Count - 1);
    }

    // A value the user typed or chose; one typed into the new row makes it a row, with a new row after it
    private void OnUserEdit(int column, int row, string value)
    {
        if (_updating || row >= _values.Count)
            return;
        _values[row][column] = value;
        if (_allowNewRow && row == _values.Count - 1 && value.Length > 0)
        {
            FillNewRowValues(row);
            AddRow();
        }
        CellsChanged?.Invoke(this, EventArgs.Empty);
    }

    // The new row becoming a row takes the values a new row starts with in the cells still empty
    private void FillNewRowValues(int row)
    {
        for (int column = 0; column < _columns.Count; column++)
        {
            if (_columns[column].NewRowValue is { Length: > 0 } value && _values[row][column].Length == 0)
                SetCell(column, row, value);
        }
    }
}

/// <summary>
/// A column of an <see cref="EditableGrid"/>: its header, its width as a grid column width ("*", "Auto",
/// "150"), for a column of drop-down lists, the choices, the same in every row or each row's own, the value
/// its cell of the new row takes when the user starts a row there, as a DataGridView bound to a list makes a
/// new item with its defaults, whether the user can change its cells, whether they are check boxes, and the
/// rows whose cell the user cannot change in a column whose other cells can be. A column of buttons has what a
/// click does with the index of its row, and a column of color swatches shows the colors its values name.
/// </summary>
internal sealed record EditableGridColumn(string Header, string Width = "*", IReadOnlyList<string>? Choices = null,
    string? NewRowValue = null, bool IsReadOnly = false, Func<int, IReadOnlyList<string>>? RowChoices = null,
    bool IsCheckBox = false, Func<int, bool>? RowReadOnly = null, Action<int>? ButtonClicked = null, bool IsColorSwatch = false);

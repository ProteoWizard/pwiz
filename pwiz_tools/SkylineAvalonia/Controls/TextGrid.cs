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
using Avalonia.Media;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// A read-only grid of text, as the preview grids of Skyline's rule editors: column headers over rows
/// of cells, scrolled when there are more than fit.
/// </summary>
internal sealed class TextGrid : UserControl
{
    private readonly Grid _cells = new();
    private IReadOnlyList<string> _headers = Array.Empty<string>();
    private IReadOnlyList<IReadOnlyList<string>> _rows = Array.Empty<IReadOnlyList<string>>();

    public TextGrid()
    {
        var scrollViewer = new ScrollViewer
        {
            Content = _cells,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        // The headers stay at the top while the rows scroll under them
        scrollViewer.ScrollChanged += (_, _) => PlaceHeaders(scrollViewer.Offset.Y);
        Content = new Border
        {
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1),
            Child = scrollViewer,
        };
    }

    private void PlaceHeaders(double offsetY)
    {
        foreach (var header in _cells.Children.Where(child => Grid.GetRow(child) == 0))
            header.RenderTransform = new TranslateTransform(0, offsetY);
    }

    /// <summary>A cell was clicked, as its column and row (counting from the first row under the headers).</summary>
    public event Action<int, int>? CellTapped;

    /// <summary>The rows shown, each a cell's text per column.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Rows => _rows;

    /// <summary>Shows these columns and rows in place of the ones shown.</summary>
    public void SetRows(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows)
    {
        _headers = headers.ToList();
        _rows = rows.ToList();
        _cells.Children.Clear();
        _cells.RowDefinitions.Clear();
        _cells.ColumnDefinitions = new ColumnDefinitions(string.Join(@",", _headers.Select(_ => @"Auto")));
        _cells.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int column = 0; column < _headers.Count; column++)
        {
            var header = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(240, 240, 240)),
                BorderBrush = Brushes.LightGray,
                BorderThickness = new Thickness(0, 0, 1, 1),
                Child = new TextBlock { Text = _headers[column], Margin = new Thickness(4, 2), FontWeight = FontWeight.SemiBold },
                // Over the rows that scroll under it
                ZIndex = 1,
            };
            Grid.SetColumn(header, column);
            _cells.Children.Add(header);
        }
        for (int row = 0; row < _rows.Count; row++)
        {
            _cells.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int column = 0; column < _headers.Count; column++)
            {
                var text = column < _rows[row].Count ? _rows[row][column] : string.Empty;
                var cell = new Border
                {
                    BorderBrush = Brushes.LightGray,
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Child = new TextBlock { Text = text, Margin = new Thickness(4, 1) },
                };
                Grid.SetColumn(cell, column);
                Grid.SetRow(cell, row + 1);
                int cellColumn = column, cellRow = row;
                cell.Background = Brushes.Transparent;
                cell.Tapped += (_, _) => CellTapped?.Invoke(cellColumn, cellRow);
                _cells.Children.Add(cell);
            }
        }
    }

    /// <summary>Scrolls so that a row, counted from the first one under the headers, is the first one shown.</summary>
    public void ScrollToRow(int row)
    {
        if (row < 0 || row >= _rows.Count)
            throw new ArgumentOutOfRangeException(nameof(row), @"The grid shows " + _rows.Count + @" rows, numbered from 0.");
        var scrollViewer = (ScrollViewer)((Border)Content!).Child!;
        UpdateLayout();
        var cell = _cells.Children.First(child => Grid.GetRow(child) == row + 1);
        var header = _cells.Children.First(child => Grid.GetRow(child) == 0);
        scrollViewer.Offset = new Vector(scrollViewer.Offset.X, Math.Max(0, cell.Bounds.Y - header.Bounds.Height));
        PlaceHeaders(scrollViewer.Offset.Y);
    }

    /// <summary>Clicks a cell, as a link in it that opens a form.</summary>
    public void ClickCell(int column, int row)
    {
        CellTapped?.Invoke(column, row);
    }

    /// <summary>The column headers and the rows, as tab-separated columns and newline-separated rows.</summary>
    public string GetText()
    {
        var lines = new List<string> { string.Join('\t', _headers) };
        lines.AddRange(_rows.Select(row => string.Join('\t', row)));
        return string.Join(Environment.NewLine, lines);
    }
}

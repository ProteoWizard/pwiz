/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// What <see cref="ImportTransitionListColumnSelectDlg"/> closes with: the document with the transition list
/// added, the target to select in it, the meaning chosen for each column, the text of the list as shown, and
/// the iRT values, library intensities and proteins the list has.
/// </summary>
internal sealed record TransitionListImport(SrmDocument Document, IdentityPath? SelectPath,
                                            IList<string> ColumnTypes, string ListText,
                                            List<MeasuredRetentionTime> IrtPeptides, List<SpectrumMzInfo> LibrarySpectra,
                                            List<PeptideGroupDocNode> PeptideGroups);

/// <summary>
/// As Skyline's ImportTransitionListColumnSelectDlg: the first lines of a transition list, each column under
/// its header and a drop-down list that says what the column means for the import, which starts as what
/// Skyline found in the list. Peptides or Molecules says which kind of list it is, and which meanings the
/// drop-down lists offer. Check For Errors says what an import would refuse; OK imports the list, offering to
/// leave out the transitions with errors. Closes with the import, or null when cancelled. Associate proteins puts
/// first a column of the proteins of the background proteome that hold the peptides.
/// </summary>
internal sealed class ImportTransitionListColumnSelectDlg : Window
{
    private static readonly IBrush GRID_LINE = Brushes.LightGray;
    private static readonly IBrush HEADER_BACKGROUND = new SolidColorBrush(Color.FromRgb(240, 240, 240));

    private readonly SrmDocument _document;
    private readonly TransitionListColumnSelections _selections;
    private readonly Grid _cells = new();
    private readonly ScrollViewer _scrollViewer;
    private readonly List<ComboBox?> _combos = new();
    private readonly List<List<TextBlock>> _columnCells = new();
    private readonly RadioButton _peptides = new() { Content = "Peptides", GroupName = "TransitionListType" };
    private readonly RadioButton _molecules = new() { Content = "Molecules", GroupName = "TransitionListType" };
    private readonly CheckBox _showUnused = new() { Content = "Show unused columns", IsChecked = true };
    private readonly CheckBox _associateProteins = new() { Content = "Associate proteins" };
    private bool _updating;

    public ImportTransitionListColumnSelectDlg(MassListImporter importer, SrmDocument document, IdentityPath? insertPath, bool isAssayLibrary = false)
    {
        _document = document;
        _selections = new TransitionListColumnSelections(importer, document, insertPath, isAssayLibrary);
        Title = isAssayLibrary ? "Import Assay Library: Identify Columns" : "Import Transition List: Identify Columns";
        Width = 777;
        Height = 424;
        MinWidth = 520;
        MinHeight = 240;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        (_selections.IsPeptideList ? _peptides : _molecules).IsChecked = true;
        _peptides.IsCheckedChanged += (_, _) =>
        {
            _selections.IsPeptideList = _peptides.IsChecked == true;
            ShowAssociateProteins();
            ShowColumns();
        };
        _showUnused.IsCheckedChanged += (_, _) => ShowColumns();
        _associateProteins.IsCheckedChanged += (_, _) => AssociateProteinsChanged();

        var checkForErrors = new Button { Content = "Check For Errors", MinWidth = 80 };
        checkForErrors.Click += async (_, _) => await CheckForErrorsAsync(false);
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += async (_, _) =>
        {
            if (await CheckForErrorsAsync(true) is { } import)
                Close(import);
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);

        _scrollViewer = new ScrollViewer
        {
            Content = _cells,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        // The headers and the drop-down lists stay at the top while the rows scroll under them
        _scrollViewer.ScrollChanged += (_, _) => PlaceHeaders();

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Center };
        options.Children.Add(_peptides);
        options.Children.Add(_molecules);
        options.Children.Add(_showUnused);
        options.Children.Add(_associateProteins);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(checkForErrors);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(options);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        panel.Children.Add(bottom);
        panel.Children.Add(new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = _scrollViewer });
        Content = panel;
        ShowColumns();
        // As Skyline, which checks the box when it first shows the list
        ShowAssociateProteins();
        if (_associateProteins.IsVisible)
            _associateProteins.IsChecked = true;
    }

    private MassListImporter Importer => _selections.Importer;

    private static string IgnoreColumn => TransitionListColumnType.IgnoreColumnName;

    // As Skyline, the box is there for a list of peptides in a document with a background proteome
    private void ShowAssociateProteins()
    {
        _updating = true;
        try
        {
            _associateProteins.IsVisible = _selections.CanAssociateProteins || _selections.IsProteinsAssociated;
            _associateProteins.IsChecked = _selections.IsProteinsAssociated;
        }
        finally
        {
            _updating = false;
        }
    }

    // Associates the peptides with the proteins that hold them in a first column of protein names, or takes that back
    private void AssociateProteinsChanged()
    {
        if (_updating)
            return;
        if (_associateProteins.IsChecked == true)
        {
            if (!_selections.AssociateProteins(CancellationToken.None))
            {
                ShowAssociateProteins();
                _ = MessageDialog.ShowAsync(this,
                    "These filters cannot be applied as they would result in an empty transition list.", Title ?? string.Empty);
                return;
            }
        }
        else
        {
            _selections.UnassociateProteins();
        }
        ShowAssociateProteins();
        ShowColumns();
    }

    // Lays the list out again: its headers, a drop-down list for each column, then its first lines
    private void ShowColumns()
    {
        var columnTypes = _selections.ColumnTypes;
        var availableTypes = _selections.AvailableColumnTypes.ToList();
        var headers = Importer.RowReader.Indices.Headers;
        var lines = Importer.RowReader.Lines;
        var rows = lines.Take(TransitionListColumnSelections.N_DISPLAY_LINES)
            .Select(line => line.ParseDsvFields(Importer.Separator)).ToList();
        bool showUnused = _showUnused.IsChecked == true;

        _updating = true;
        try
        {
            _cells.Children.Clear();
            _combos.Clear();
            _columnCells.Clear();
            _cells.ColumnDefinitions = new ColumnDefinitions(string.Join(",", columnTypes.Select(_ => "Auto")));
            _cells.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", rows.Count + 3)));
            for (int column = 0; column < columnTypes.Count; column++)
            {
                _columnCells.Add(new List<TextBlock>());
                if (!showUnused && columnTypes[column] == IgnoreColumn)
                {
                    _combos.Add(null);
                    continue;
                }
                // As Skyline names the columns of a list with no headers
                string header = headers != null && column < headers.Length
                    ? headers[column]
                    : string.Format(CultureInfo.CurrentCulture, "Column {0}", column + 1);
                var headerText = new TextBlock { Text = header, MaxWidth = 110, TextWrapping = TextWrapping.Wrap };
                AddCell(headerText, column, 0, HEADER_BACKGROUND, 2);
                var combo = new ComboBox
                {
                    ItemsSource = availableTypes, SelectedItem = columnTypes[column],
                    HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 100, MaxWidth = 170,
                };
                int comboColumn = column;
                combo.SelectionChanged += (_, _) =>
                {
                    if (_updating || combo.SelectedItem is not string columnType)
                        return;
                    _selections.SetColumnType(comboColumn, columnType);
                    ShowAssociateProteins();
                    ShowColumnTypes();
                };
                Grid.SetColumn(combo, column);
                Grid.SetRow(combo, 1);
                combo.ZIndex = 2;
                _cells.Children.Add(combo);
                _combos.Add(combo);
            }
            for (int row = 0; row < rows.Count; row++)
            {
                for (int column = 0; column < columnTypes.Count; column++)
                {
                    if (_combos[column] == null)
                        continue;
                    var text = new TextBlock { Text = column < rows[row].Length ? rows[row][column] : string.Empty };
                    _columnCells[column].Add(text);
                    AddCell(text, column, row + 2, null, 0);
                }
            }
            // As Skyline marks a list longer than it shows
            if (lines.Count > rows.Count)
            {
                for (int column = 0; column < columnTypes.Count; column++)
                {
                    if (_combos[column] != null)
                        AddCell(new TextBlock { Text = "..." }, column, rows.Count + 2, null, 0);
                }
            }
        }
        finally
        {
            _updating = false;
        }
        ShowColumnTypes();
        PlaceHeaders();
    }

    private void AddCell(TextBlock text, int column, int row, IBrush? background, int zIndex)
    {
        text.Margin = new Thickness(4, 2);
        var cell = new Border
        {
            BorderBrush = GRID_LINE, BorderThickness = new Thickness(0, 0, 1, 1), Background = background,
            Child = text, ZIndex = zIndex,
        };
        Grid.SetColumn(cell, column);
        Grid.SetRow(cell, row);
        _cells.Children.Add(cell);
    }

    // The drop-down lists show the meanings chosen, and an ignored column is greyed
    private void ShowColumnTypes()
    {
        var columnTypes = _selections.ColumnTypes;
        _updating = true;
        try
        {
            for (int column = 0; column < columnTypes.Count; column++)
            {
                if (_combos[column] is not { } combo)
                    continue;
                combo.SelectedItem = columnTypes[column];
                var foreground = columnTypes[column] == IgnoreColumn ? Brushes.Gray : Brushes.Black;
                foreach (var cell in _columnCells[column])
                    cell.Foreground = foreground;
            }
        }
        finally
        {
            _updating = false;
        }
    }

    private void PlaceHeaders()
    {
        var transform = new TranslateTransform(0, _scrollViewer.Offset.Y);
        foreach (var header in _cells.Children.Where(child => Grid.GetRow(child) < 2))
            header.RenderTransform = transform;
    }

    /// <summary>
    /// Imports the list with the meanings chosen and shows what is wrong with it, or, unless
    /// <paramref name="silentSuccess"/>, that nothing is. Returns the import when the list has no errors, or the
    /// user chose to leave out the transitions that have them, and null otherwise.
    /// </summary>
    private async Task<TransitionListImport?> CheckForErrorsAsync(bool silentSuccess)
    {
        string title = Title ?? string.Empty;
        SrmDocument document;
        IdentityPath? selectPath;
        List<MeasuredRetentionTime> irtPeptides;
        List<SpectrumMzInfo> librarySpectra;
        List<TransitionImportErrorInfo> errors;
        List<PeptideGroupDocNode> peptideGroups;
        var missingColumns = _selections.GetMissingEssentialColumns();
        try
        {
            document = _selections.Import(null, out selectPath, out irtPeptides, out librarySpectra, out errors, out peptideGroups);
        }
        catch (Exception e)
        {
            await MessageDialog.ShowAsync(this, e.Message, title);
            return null;
        }
        bool isErrorAll = ReferenceEquals(document, _document);
        // The meanings a user chose are kept for the next list like this one
        if (!isErrorAll && _selections.IsChanged && silentSuccess)
            _selections.SaveColumnTypes();
        if (errors.Count > 0)
        {
            if (missingColumns.Count > 0)
            {
                await MessageDialog.ShowAsync(this, TextUtil.SpaceSeparate(
                    pwiz.Skyline.Properties.Resources.ImportTransitionListErrorDlg_ImportTransitionListErrorDlg_This_transition_list_cannot_be_imported_as_it_does_not_provide_values_for_,
                    TextUtil.LineSeparate(missingColumns)), title);
                return null;
            }
            if (!await new ImportTransitionListErrorDlg(errors, isErrorAll, silentSuccess).ShowDialog<bool>(this))
                return null;
        }
        else if (!silentSuccess)
        {
            await MessageDialog.ShowAsync(this, pwiz.Skyline.Properties.Resources.PasteDlg_ShowNoErrors_No_errors, title);
        }
        return new TransitionListImport(document, selectPath, _selections.ColumnTypes, ListText(), irtPeptides, librarySpectra, peptideGroups);
    }

    // The list as shown, for the audit log
    private string ListText()
    {
        var text = new StringBuilder();
        var headers = Importer.RowReader.Indices.Headers;
        if (headers != null && headers.Length > 0)
            text.AppendLine(string.Join(Importer.RowReader.Separator.ToString(), headers));
        foreach (var line in Importer.RowReader.Lines.Where(line => !string.IsNullOrEmpty(line)))
            text.AppendLine(line);
        return text.ToString();
    }
}

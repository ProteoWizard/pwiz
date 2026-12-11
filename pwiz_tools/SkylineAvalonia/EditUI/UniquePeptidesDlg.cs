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
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.ProteomeDatabase.API;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Unique Peptides, as Skyline's UniquePeptidesDlg: a row for each peptide of the chosen proteins, and a column for
/// each other protein of the background proteome with the peptide's sequence, read from the proteome on another
/// thread. Clearing a peptide's Included check box excludes it; the right-click menu includes or excludes the
/// current peptide, all peptides, or those unique to their protein, gene or species, or found in no other protein
/// of the proteome. The current cell's protein, with its sequence and the peptide in it, shows below. Closing with
/// OK gives the peptides excluded, which may be none; Cancel gives null.
/// </summary>
internal sealed class UniquePeptidesDlg : Window
{
    private const int COLUMN_INCLUDED = 0;
    private const int COLUMN_PEPTIDE = 1;
    private const int COLUMN_FIRST_PROTEIN = 2;

    private enum UniquenessType { protein, gene, species }

    private readonly BackgroundProteome _backgroundProteome;
    private readonly IReadOnlyList<PeptideGroupDocNode> _proteins;
    private readonly List<(IdentityPath Path, PeptideDocNode Peptide)> _peptides = new();
    // For each peptide, the other proteins of the proteome with its sequence
    private List<HashSet<Protein>> _peptideProteins = new();
    // The peptides found in the proteome's copy of their own protein
    private readonly HashSet<IdentityPath> _peptidesInBackgroundProteome = new();
    private List<Protein> _proteinColumns = new();
    private EditableGrid? _grid;

    private readonly ContentControl _gridHost = new() { MinHeight = 120 };
    private readonly TextBox _proteinName = new() { IsReadOnly = true };
    private readonly TextBox _proteinDescription = new() { IsReadOnly = true };
    private readonly TextBox _proteinDetails = new() { IsReadOnly = true };
    private readonly SelectableTextBlock _sequence = new() { TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Courier New"), FontSize = 11 };

    public UniquePeptidesDlg(SrmDocument document, IReadOnlyList<PeptideGroupDocNode> proteins)
    {
        _backgroundProteome = document.Settings.PeptideSettings.BackgroundProteome;
        _proteins = proteins;
        foreach (var nodeGroup in proteins)
        {
            foreach (var nodePep in nodeGroup.Molecules.Where(nodePep => nodePep.IsProteomic))
                _peptides.Add((new IdentityPath(nodeGroup.PeptideGroup, nodePep.Peptide), nodePep));
        }
        Title = "Unique Peptides";
        Width = 640;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        // An empty grid until the proteome has been read
        _gridHost.Content = new EditableGrid(new EditableGridColumn[] { new("Included", "70", IsCheckBox: true), new("Peptide", "Auto", IsReadOnly: true) }, false);

        var details = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"), Margin = new Thickness(0, 8, 0, 0) };
        AddDetail(details, 0, "Name:", _proteinName);
        AddDetail(details, 1, "Description:", _proteinDescription);
        AddDetail(details, 2, "Details:", _proteinDetails);
        var sequence = new ScrollViewer { Content = _sequence, Margin = new Thickness(0, 4, 0, 0) };
        Grid.SetRow(sequence, 3);
        Grid.SetColumnSpan(sequence, 2);
        details.Children.Add(sequence);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => Close(ExcludedPeptides());
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var split = new Grid { RowDefinitions = new RowDefinitions("*,5,*") };
        split.Children.Add(_gridHost);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows };
        Grid.SetRow(splitter, 1);
        split.Children.Add(splitter);
        Grid.SetRow(details, 2);
        split.Children.Add(details);

        var panel = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(split);
        Content = panel;

        Opened += (_, _) => QueryPeptideProteins();
    }

    private static void AddDetail(Grid grid, int row, string label, Control control)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 6, 2) };
        Grid.SetRow(text, row);
        grid.Children.Add(text);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        control.Margin = new Thickness(0, 2);
        grid.Children.Add(control);
    }

    /// <summary>
    /// As UniquePeptidesDlg.QueryPeptideProteins: the proteins of the proteome's digestion with each peptide's
    /// sequence, other than the proteome's copy of the peptide's own protein.
    /// </summary>
    private void QueryPeptideProteins()
    {
        var sequences = _peptides.Select(peptide => peptide.Peptide.Peptide.Target.Sequence).ToList();
        Task.Run(() =>
        {
            using var proteomeDb = _backgroundProteome.OpenProteomeDb();
            var digestion = proteomeDb.GetDigestion();
            return digestion?.GetProteinsWithSequences(sequences, CancellationToken.None);
        }).ContinueWith(task =>
        {
            if (task.Exception != null)
            {
                var x = task.Exception.GetBaseException();
                MessageDlg.Show(this, TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                    "Failed querying background proteome {0}.", _backgroundProteome.Name), x.Message))
                    .ContinueWith(_ => Close(null), TaskScheduler.FromCurrentSynchronizationContext());
                return;
            }
            var proteinsBySequence = task.Result;
            _peptideProteins = new List<HashSet<Protein>>();
            foreach (var (path, nodePep) in _peptides)
            {
                var proteins = new HashSet<Protein>();
                var nodeGroup = _proteins.First(group => ReferenceEquals(group.PeptideGroup, path.GetIdentity(0)));
                if (proteinsBySequence != null && proteinsBySequence.TryGetValue(nodePep.Peptide.Target.Sequence, out var proteinsForSequence))
                {
                    foreach (var protein in proteinsForSequence)
                    {
                        if (protein.Sequence == nodeGroup.PeptideGroup.Sequence)
                            _peptidesInBackgroundProteome.Add(path);
                        else
                            proteins.Add(protein);
                    }
                }
                _peptideProteins.Add(proteins);
            }
            ShowGrid();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // As UniquePeptidesDlg.AddProteinRowsToGrid: a check box column for each protein, headed by its accession, its
    // preferred name when no other protein has it, else its name, and its gene; every peptide included
    private void ShowGrid()
    {
        _proteinColumns = _peptideProteins.SelectMany(proteins => proteins).Distinct().ToList();
        _proteinColumns.Sort();
        var preferredNameCounts = _proteinColumns.Where(protein => !string.IsNullOrEmpty(protein.PreferredName))
            .GroupBy(protein => protein.PreferredName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var columns = new List<EditableGridColumn>
        {
            new("Included", "70", IsCheckBox: true),
            new("Peptide", "Auto", IsReadOnly: true),
        };
        foreach (var protein in _proteinColumns)
        {
            string name = protein.Name;
            if (!string.IsNullOrEmpty(protein.PreferredName) && preferredNameCounts[protein.PreferredName] == 1)
                name = protein.PreferredName;
            var lines = new List<string>();
            if (!string.IsNullOrEmpty(protein.Accession))
                lines.Add(protein.Accession);
            lines.Add(name);
            if (!string.IsNullOrEmpty(protein.Gene))
                lines.Add(protein.Gene);
            columns.Add(new EditableGridColumn(string.Join("\n", lines), "Auto", IsReadOnly: true, IsCheckBox: true));
        }
        _grid = new EditableGrid(columns, false);
        var rows = new List<IReadOnlyList<string>>();
        for (int i = 0; i < _peptides.Count; i++)
        {
            var row = new List<string> { true.ToString(), _peptides[i].Peptide.Peptide.Target.ToString() };
            row.AddRange(_proteinColumns.Select(protein => _peptideProteins[i].Contains(protein).ToString()));
            rows.Add(row);
        }
        _grid.SetRows(rows);
        _grid.CurrentCellChanged += (_, _) => ShowCurrentProtein();
        _grid.ContextMenu = CreateContextMenu();
        _gridHost.Content = _grid;
        if (rows.Count > 0)
            _grid.SetCurrentCell(COLUMN_PEPTIDE, 0);
        ShowCurrentProtein();
    }

    private ContextMenu CreateContextMenu()
    {
        var menu = new ContextMenu();
        void Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Include", () => SetCurrentRowIncluded(true));
        Add("Exclude", () => SetCurrentRowIncluded(false));
        menu.Items.Add(new Separator());
        Add("Unique Proteins Only", () => SelectUnique(1, UniquenessType.protein));
        Add("Unique Genes Only", () => SelectUnique(1, UniquenessType.gene));
        Add("Unique Species Only", () => SelectUnique(1, UniquenessType.species));
        Add("Exclude Peptides in Background Proteome", () => SelectUnique(0, UniquenessType.protein));
        menu.Items.Add(new Separator());
        Add("Include All", () => SetIncluded(_ => true));
        Add("Exclude All", () => SetIncluded(_ => false));
        return menu;
    }

    private bool IsIncluded(int row) => _grid != null && bool.TryParse(_grid.Rows[row][COLUMN_INCLUDED], out bool included) && included;

    private void SetIncluded(Func<int, bool> included)
    {
        if (_grid == null)
            return;
        var current = _grid.CurrentCell;
        var rows = _grid.Rows.Select((row, i) =>
        {
            var values = row.ToArray();
            values[COLUMN_INCLUDED] = included(i).ToString();
            return (IReadOnlyList<string>)values;
        }).ToList();
        _grid.SetRows(rows);
        _grid.SetCurrentCell(current.Column, current.Row);
    }

    private void SetCurrentRowIncluded(bool included)
    {
        if (_grid == null)
            return;
        int currentRow = _grid.CurrentCell.Row;
        SetIncluded(row => row == currentRow ? included : IsIncluded(row));
    }

    /// <summary>
    /// As UniquePeptidesDlg.SelectPeptidesWithNumberOfMatchesAtOrBelowThreshold: each peptide included when it
    /// matches at most <paramref name="threshold"/> proteins, genes or species, its own protein in the proteome
    /// counting as one. Proteins with no gene or species are listed in a message, since the choice may be wrong.
    /// </summary>
    private void SelectUnique(int threshold, UniquenessType uniqueBy)
    {
        if (_grid == null)
            return;
        var dubious = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var included = new bool[_peptides.Count];
        for (int row = 0; row < _peptides.Count; row++)
        {
            var (path, nodePep) = _peptides[row];
            var parent = _proteins.First(group => ReferenceEquals(group.PeptideGroup, path.GetIdentity(0)));
            int matchCount = _peptidesInBackgroundProteome.Contains(path) ? 1 : 0;
            foreach (var protein in _proteinColumns.Where(protein => _peptideProteins[row].Contains(protein)))
            {
                if (uniqueBy == UniquenessType.protein)
                {
                    matchCount++;
                }
                else
                {
                    // ATP5B and atp5b are the same thing, as are "mus musculus" and "MUS MUSCULUS"
                    string valueA = uniqueBy == UniquenessType.gene ? parent.ProteinMetadata.Gene : parent.ProteinMetadata.Species;
                    string valueB = uniqueBy == UniquenessType.gene ? protein.Gene : protein.Species;
                    if (!string.IsNullOrEmpty(valueA) && !string.IsNullOrEmpty(valueB) &&
                        string.Compare(valueA, valueB, StringComparison.OrdinalIgnoreCase) != 0)
                        matchCount++;
                    if (string.IsNullOrEmpty(valueA))
                        dubious.Add(parent.Name);
                    if (string.IsNullOrEmpty(valueB))
                        dubious.Add(protein.Name);
                }
                if (matchCount > threshold)
                    break;
            }
            included[row] = matchCount <= threshold;
        }
        SetIncluded(row => included[row]);
        if (dubious.Count > 0)
        {
            _ = MessageDlg.Show(this, TextUtil.LineSeparate(
                uniqueBy == UniquenessType.gene
                    ? "Some background proteome proteins did not have gene information, this selection may be suspect."
                    : "Some background proteome proteins did not have species information, this selection may be suspect.",
                "These proteins include:",
                TextUtil.LineSeparate(dubious)));
        }
    }

    // As UniquePeptidesDlg.dataGridView1_CurrentCellChanged: the protein of the current cell's column, or the
    // peptide's own protein, with the peptide's sequence bold and blue in the protein's sequence
    private void ShowCurrentProtein()
    {
        _sequence.Inlines?.Clear();
        if (_grid == null || _grid.CurrentCell.Row >= _peptides.Count)
            return;
        var (cellColumn, cellRow) = _grid.CurrentCell;
        var (path, nodePep) = _peptides[cellRow];
        var nodeGroup = _proteins.First(group => ReferenceEquals(group.PeptideGroup, path.GetIdentity(0)));
        ProteinMetadata metadata;
        string? proteinSequence;
        if (cellColumn >= COLUMN_FIRST_PROTEIN && cellColumn - COLUMN_FIRST_PROTEIN < _proteinColumns.Count)
        {
            var protein = _proteinColumns[cellColumn - COLUMN_FIRST_PROTEIN];
            metadata = protein.ProteinMetadata;
            proteinSequence = protein.Sequence;
        }
        else
        {
            metadata = nodeGroup.ProteinMetadata;
            proteinSequence = nodeGroup.PeptideGroup.Sequence;
        }
        _proteinName.Text = metadata.Name;
        _proteinDescription.Text = metadata.Description;
        _proteinDetails.Text = metadata.DisplayTextWithoutNameOrDescription();
        if (string.IsNullOrEmpty(proteinSequence))
            return;
        string peptideSequence = nodePep.Peptide.Target.Sequence;
        var inlines = _sequence.Inlines ??= new InlineCollection();
        int lastIndex = 0;
        for (int index = proteinSequence.IndexOf(peptideSequence, StringComparison.Ordinal);
             index >= 0;
             index = proteinSequence.IndexOf(peptideSequence, lastIndex, StringComparison.Ordinal))
        {
            inlines.Add(new Run(proteinSequence.Substring(lastIndex, index - lastIndex)));
            inlines.Add(new Run(peptideSequence) { FontWeight = FontWeight.Bold, Foreground = Brushes.Blue });
            lastIndex = index + peptideSequence.Length;
        }
        inlines.Add(new Run(proteinSequence.Substring(lastIndex)));
    }

    // The peptides whose Included check box is clear
    private IReadOnlyList<IdentityPath> ExcludedPeptides()
    {
        return Enumerable.Range(0, _grid?.RowCount ?? 0).Where(row => !IsIncluded(row))
            .Select(row => _peptides[row].Path).ToList();
    }

    /// <summary>
    /// As UniquePeptidesDlg.ExcludePeptidesFromDocument: the excluded peptides removed from their proteins, which
    /// stop managing their peptides automatically.
    /// </summary>
    public static SrmDocument ExcludePeptides(SrmDocument document, IReadOnlyCollection<IdentityPath> excluded)
    {
        var excludedSet = excluded.ToHashSet();
        var children = document.MoleculeGroups.Select(nodeGroup =>
        {
            var nodeGroupNew = nodeGroup.ChangeChildrenChecked(nodeGroup.Molecules.Where(nodePep =>
                !excludedSet.Contains(new IdentityPath(nodeGroup.PeptideGroup, nodePep.Id))).ToArray());
            if (!ReferenceEquals(nodeGroupNew, nodeGroup))
                nodeGroupNew = ((PeptideGroupDocNode)nodeGroupNew).ChangeAutoManageChildren(false);
            return (DocNode)nodeGroupNew;
        }).ToList();
        return (SrmDocument)document.ChangeChildrenChecked(children);
    }
}

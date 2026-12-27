/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using Avalonia.Layout;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Crosslinking;
using pwiz.Skyline.Model.DocSettings;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Edit Linked Peptides, as Skyline's EditLinkedPeptidesDlg: the peptides linked to a peptide, each with modifications of
/// its own, and the crosslinks between them, or within the peptide. Closes with the peptide's modifications, or null when
/// cancelled.
/// </summary>
internal sealed class EditLinkedPeptidesDlg : Window
{
    private const int COLUMN_SEQUENCE = 0;
    // In the order of LinkedPeptidesEditor.Column
    private const int COLUMN_CROSSLINKER = 0, COLUMN_PEPTIDE1 = 1, COLUMN_AA1 = 2, COLUMN_PEPTIDE2 = 3, COLUMN_AA2 = 4;

    private readonly SrmSettings _settings;
    private readonly PeptideStructure _structure;
    private readonly LinkedPeptidesEditor _editor;
    private readonly EditableGrid _peptides;
    private readonly EditableGrid _crosslinks;
    // The sequence and modifications of the peptide of each row, null for those the document gives it
    private readonly List<(string Sequence, ExplicitMods? Mods)> _peptideMods = new();
    private bool _updating;

    public EditLinkedPeptidesDlg(SrmSettings settings, PeptideStructure structure)
    {
        _settings = settings;
        _structure = structure;
        _editor = new LinkedPeptidesEditor(settings, structure);
        Title = "Edit Linked Peptides";
        Width = 660;
        Height = 460;
        MinWidth = 480;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _peptides = new EditableGrid(new[]
        {
            new EditableGridColumn("Peptide Sequence"),
            new EditableGridColumn("Modifications", "110", ButtonClicked: row => _ = EditModifications(row)),
        }) { Name = "dataGridViewLinkedPeptides" };
        _crosslinks = new EditableGrid(new[]
        {
            new EditableGridColumn("Crosslinker", Choices: _editor.Crosslinkers.Keys.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).Prepend(string.Empty).ToList()),
            new EditableGridColumn("Peptide #1", RowChoices: _ => PeptideChoices),
            new EditableGridColumn("Amino Acid #1", "110", RowChoices: row => AminoAcidChoices(row, COLUMN_PEPTIDE1)),
            new EditableGridColumn("Peptide #2", RowChoices: _ => PeptideChoices),
            new EditableGridColumn("Amino Acid #2", "110", RowChoices: row => AminoAcidChoices(row, COLUMN_PEPTIDE2)),
        }) { Name = "dataGridViewCrosslinks" };

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new Grid { Margin = new Thickness(12), RowSpacing = 4, RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,2*,Auto") };
        var rows = new Control[]
        {
            new TextBlock { Text = "Primary peptide: " + structure.Peptides[0].Sequence },
            new TextBlock { Text = "Linked Peptides:" }, _peptides,
            new TextBlock { Text = "Crosslinks:" }, _crosslinks, buttons
        };
        for (int row = 0; row < rows.Length; row++)
        {
            Grid.SetRow(rows[row], row);
            panel.Children.Add(rows[row]);
        }
        Content = panel;

        for (int i = 1; i < structure.Peptides.Count; i++)
            _peptideMods.Add((structure.Peptides[i].Sequence, structure.ExplicitModList[i]));
        _peptides.SetRows(_peptideMods.Select(peptide => (IReadOnlyList<string>)new[] { peptide.Sequence, string.Empty }));
        var sequences = PeptideSequences;
        _crosslinks.SetRows(structure.Crosslinks.Where(crosslink => crosslink.Sites.Count == 2)
            .Select(crosslink => FormatRow(sequences, crosslink.Crosslinker.Name, ToIndexes(crosslink.Sites.Sites[0]), ToIndexes(crosslink.Sites.Sites[1]))));
        _peptides.CellsChanged += (_, _) => UpdateCrosslinks();
        _crosslinks.CellsChanged += (_, _) => UpdateCrosslinks();
        UpdateCrosslinks();
    }

    /// <summary>Goes to the crosslink at a position in the primary peptide, or adds one there.</summary>
    public void SelectCrosslink(StaticMod? crosslinker, int aaIndex)
    {
        var rows = _crosslinks.Rows;
        for (int i = 0; i < rows.Count; i++)
        {
            foreach (int column in new[] { COLUMN_PEPTIDE1, COLUMN_PEPTIDE2 })
            {
                if (GetPeptideIndex(rows[i], column) != 0 || ParseIndex(rows[i][column + 1]) != aaIndex)
                    continue;
                if (crosslinker != null)
                    _crosslinks.SetValue(COLUMN_CROSSLINKER, i, crosslinker.Name);
                _crosslinks.SetCurrentCell(column + 1, i);
                return;
            }
        }
        var sequences = PeptideSequences;
        _crosslinks.SetRows(rows.Append(FormatRow(sequences, crosslinker?.Name ?? string.Empty, (0, aaIndex), (-1, -1))));
        UpdateCrosslinks();
        _crosslinks.SetCurrentCell(sequences.Count > 1 ? COLUMN_PEPTIDE2 : COLUMN_AA2, rows.Count);
    }

    private static (int Peptide, int AminoAcid) ToIndexes(CrosslinkSite site) => (site.PeptideIndex, site.AaIndex);

    // An index is -1 where nothing is chosen
    private static IReadOnlyList<string> FormatRow(IReadOnlyList<string> sequences, string crosslinker,
        (int Peptide, int AminoAcid) site1, (int Peptide, int AminoAcid) site2) => new[]
    {
        crosslinker, FormatPeptide(sequences, site1.Peptide), FormatAminoAcid(sequences, site1.Peptide, site1.AminoAcid),
        FormatPeptide(sequences, site2.Peptide), FormatAminoAcid(sequences, site2.Peptide, site2.AminoAcid)
    };

    // The primary peptide and those linked to it, without the empty rows after the last
    private IReadOnlyList<string> PeptideSequences
    {
        get
        {
            var sequences = _peptides.Rows.Select(row => row[COLUMN_SEQUENCE].Trim()).Prepend(_structure.Peptides[0].Sequence).ToList();
            while (sequences[^1].Length == 0)
                sequences.RemoveAt(sequences.Count - 1);
            return sequences;
        }
    }

    private IReadOnlyList<string> PeptideChoices
    {
        get
        {
            var sequences = PeptideSequences;
            return Enumerable.Range(0, sequences.Count).Select(i => FormatPeptide(sequences, i)).Prepend(string.Empty).ToList();
        }
    }

    // The positions of the chosen peptide the chosen crosslinker can attach to
    private IReadOnlyList<string> AminoAcidChoices(int row, int peptideColumn)
    {
        var choices = new List<string> { string.Empty };
        var rows = _crosslinks?.Rows;
        if (rows == null || row >= rows.Count || !_editor.Crosslinkers.TryGetValue(rows[row][COLUMN_CROSSLINKER], out var crosslinker))
            return choices;
        var sequences = PeptideSequences;
        int peptideIndex = sequences.Count == 1 ? 0 : GetPeptideIndex(rows[row], peptideColumn);
        if (peptideIndex < 0 || peptideIndex >= sequences.Count)
            return choices;
        string sequence = sequences[peptideIndex];
        choices.AddRange(Enumerable.Range(0, sequence.Length)
            .Where(i => string.IsNullOrEmpty(crosslinker.AAs) || crosslinker.AAs.Contains(sequence[i]))
            .Select(i => FormatAminoAcid(sequences, peptideIndex, i)));
        return choices;
    }

    private static string FormatPeptide(IReadOnlyList<string> sequences, int index) => index < 0
        ? string.Empty
        : string.Format(CultureInfo.InvariantCulture, "{0}:{1}", index + 1, index < sequences.Count ? sequences[index] : string.Empty);

    private static string FormatAminoAcid(IReadOnlyList<string> sequences, int peptideIndex, int aaIndex)
    {
        if (sequences.Count == 1)
            peptideIndex = 0;
        return LinkedPeptidesEditor.MakeAaIndexOption(peptideIndex >= 0 && peptideIndex < sequences.Count ? sequences[peptideIndex] : null, aaIndex).Key;
    }

    // The index in the text of a peptide or an amino acid, whose number starts it, or -1 for none
    private static int ParseIndex(string text) =>
        int.TryParse(text.Split(':')[0].Trim('<', '>'), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number - 1 : -1;

    private static int GetPeptideIndex(IReadOnlyList<string> row, int peptideColumn) => ParseIndex(row[peptideColumn]);

    // Shows the crosslinks with the peptides as they now are, and offers what each can attach to
    private void UpdateCrosslinks()
    {
        if (_updating)
            return;
        _updating = true;
        try
        {
            var sequences = PeptideSequences;
            _crosslinks.SetColumnVisible(COLUMN_PEPTIDE1, sequences.Count > 1);
            _crosslinks.SetColumnVisible(COLUMN_PEPTIDE2, sequences.Count > 1);
            var rows = _crosslinks.Rows;
            var formatted = rows.Select(row => FormatRow(sequences, row[COLUMN_CROSSLINKER],
                (GetPeptideIndex(row, COLUMN_PEPTIDE1), ParseIndex(row[COLUMN_AA1])),
                (GetPeptideIndex(row, COLUMN_PEPTIDE2), ParseIndex(row[COLUMN_AA2])))).ToList();
            foreach (bool afterChoices in new[] { false, true })
            {
                if (afterChoices)
                    _crosslinks.UpdateChoices();
                for (int i = 0; i < rows.Count; i++)
                {
                    for (int column = COLUMN_PEPTIDE1; column <= COLUMN_AA2; column++)
                    {
                        if (rows[i][column] != formatted[i][column])
                            _crosslinks.SetValue(column, i, formatted[i][column]);
                    }
                }
            }
        }
        finally
        {
            _updating = false;
        }
    }

    // The modifications of the peptide of a row, which stay with its sequence when rows before it are deleted
    private ExplicitMods? GetMods(int row, string sequence)
    {
        return row < _peptideMods.Count && _peptideMods[row].Sequence == sequence
            ? _peptideMods[row].Mods
            : _peptideMods.FirstOrDefault(peptide => peptide.Sequence == sequence).Mods;
    }

    private IReadOnlyList<CrosslinkRow> CrosslinkRows
    {
        get
        {
            bool singlePeptide = PeptideSequences.Count == 1;
            return _crosslinks.Rows.Select(row => new CrosslinkRow
            {
                Crosslinker = row[COLUMN_CROSSLINKER],
                PeptideIndex1 = singlePeptide ? 0 : GetPeptideIndex(row, COLUMN_PEPTIDE1),
                AaIndex1 = ParseIndex(row[COLUMN_AA1]),
                PeptideIndex2 = singlePeptide ? 0 : GetPeptideIndex(row, COLUMN_PEPTIDE2),
                AaIndex2 = ParseIndex(row[COLUMN_AA2]),
            }).ToList();
        }
    }

    private async Task EditModifications(int row)
    {
        var rows = _peptides.Rows;
        if (row >= rows.Count)
            return;
        string sequence = rows[row][COLUMN_SEQUENCE].Trim();
        if (!TryMakePeptide(row, sequence, out var peptide))
            return;
        var nodePeptide = _editor.MakeLinkedPeptideNode(peptide!, row + 1, GetMods(row, sequence), CrosslinkRows);
        var result = await new EditPepModsDlg(_settings, nodePeptide, false).ShowDialog<object?>(this);
        if (ReferenceEquals(result, EditPepModsDlg.Cancelled))
            return;
        var mods = Enumerable.Range(0, rows.Count).Select(i => (rows[i][COLUMN_SEQUENCE].Trim(), GetMods(i, rows[i][COLUMN_SEQUENCE].Trim()))).ToList();
        mods[row] = (sequence, ((ExplicitMods?)result)?.ChangeCrosslinkStructure(null));
        _peptideMods.Clear();
        _peptideMods.AddRange(mods);
    }

    private bool TryMakePeptide(int row, string sequence, out Peptide? peptide)
    {
        peptide = null;
        string message = "The peptide sequence cannot be blank.";
        if (sequence.Length > 0)
        {
            try
            {
                peptide = new Peptide(sequence);
                return true;
            }
            catch (Exception e)
            {
                message = e.Message;
            }
        }
        _peptides.SetCurrentCell(COLUMN_SEQUENCE, row);
        _ = MessageDlg.Show(this, message);
        return false;
    }

    private void OkDialog()
    {
        var peptides = new List<Peptide>();
        var mods = new List<ExplicitMods?>();
        var sequences = PeptideSequences;
        for (int i = 1; i < sequences.Count; i++)
        {
            if (!TryMakePeptide(i - 1, sequences[i], out var peptide))
                return;
            peptides.Add(peptide!);
            mods.Add(GetMods(i - 1, sequences[i]));
        }
        var crosslinks = new List<Crosslink>();
        var allSites = new HashSet<CrosslinkSite>();
        var rows = CrosslinkRows;
        for (int i = 0; i < rows.Count; i++)
        {
            var problems = new List<LinkedPeptidesEditor.Problem>();
            var crosslink = _editor.MakeCrosslink(sequences.ToList(), allSites, rows[i], problems);
            if (problems.Count > 0)
            {
                _crosslinks.SetCurrentCell((int)problems[0].Column, i);
                _ = MessageDlg.Show(this, GetMessage(problems[0].Type, rows[i].Crosslinker));
                return;
            }
            if (crosslink != null)
                crosslinks.Add(crosslink);
        }
        var explicitMods = _editor.MakeExplicitMods(peptides, mods, crosslinks);
        if (explicitMods == null)
            _ = MessageDlg.Show(this, "Some crosslinked peptides are not connected.");
        else
            Close(explicitMods);
    }

    private static string GetMessage(LinkedPeptidesEditor.ProblemType problemType, string crosslinker) => problemType switch
    {
        LinkedPeptidesEditor.ProblemType.invalid_crosslinker => "Invalid crosslinker",
        LinkedPeptidesEditor.ProblemType.invalid_peptide => "This peptide is not valid.",
        LinkedPeptidesEditor.ProblemType.blank_position => "This amino acid position cannot be blank.",
        LinkedPeptidesEditor.ProblemType.invalid_position => "This is not a valid amino acid position in this peptide.",
        LinkedPeptidesEditor.ProblemType.cannot_attach =>
            string.Format(CultureInfo.CurrentCulture, "The crosslinker '{0}' cannot attach to this amino acid position.", crosslinker),
        LinkedPeptidesEditor.ProblemType.same_ends => "Both ends of this crosslink cannot be the same.",
        _ => "This amino acid position in this peptide is already being used by another crosslink.",
    };
}

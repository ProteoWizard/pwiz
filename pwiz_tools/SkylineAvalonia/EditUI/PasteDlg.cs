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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Takes a list of proteins or of peptides to add to the document, as the Protein List and Peptide List tabs
/// of Skyline's PasteDlg (Insert). The protein list is a grid of protein names, each with its description,
/// sequence, accession, preferred name, gene and species, which may be empty for a protein the background
/// proteome has. The peptide list is a grid of peptide sequences, which may have modifications, each with the
/// name of the protein or peptide list it goes into, which may be empty. Either list can be typed or pasted.
/// Check for Errors says whether the list on the tab showing can be added. Insert closes the dialog with that
/// list, as a <see cref="ProteinListInserter"/> or a <see cref="PeptideListInserter"/>, when it can be added
/// to the document; Cancel gives null.
/// </summary>
internal sealed class PasteDlg : Window
{
    public enum TABS { ProteinList, PeptideList }

    private const int COLUMN_SEQUENCE = 0;
    private const int COLUMN_PROTEIN = 1;

    private readonly SrmDocument _document;
    private readonly IdentityPath? _selectedPath;
    private readonly TabControl _tabs = new();
    private readonly EditableGrid _proteinGrid;
    private readonly EditableGrid _peptideGrid;
    // The rows and names already looked for in the background proteome
    private readonly HashSet<(int, string)> _proteinNamesSought = new();

    public PasteDlg(SrmDocument document, IdentityPath? selectedPath, TABS tab = TABS.PeptideList)
    {
        _document = document;
        _selectedPath = selectedPath;
        Title = "Insert";
        Width = 640;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _proteinGrid = new EditableGrid(new[]
        {
            new EditableGridColumn("Name"),
            new EditableGridColumn("Description"),
            new EditableGridColumn("Sequence"),
            new EditableGridColumn("Accession"),
            new EditableGridColumn("Preferred Name"),
            new EditableGridColumn("Gene"),
            new EditableGridColumn("Species"),
        });
        _peptideGrid = new EditableGrid(new[]
        {
            new EditableGridColumn("Peptide Sequence"),
            new EditableGridColumn("Protein Name"),
            new EditableGridColumn("Protein Description", IsReadOnly: true),
        });
        _peptideGrid.RowsPasted += AssociatePastedPeptides;
        _proteinGrid.RowsPasted += (_, _) => FillProteins();
        _proteinGrid.CurrentCellChanged += (_, _) => FillProteins();

        var insert = new Button { Content = "Insert", IsDefault = true, MinWidth = 80 };
        insert.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var validate = new Button { Content = "Check for Errors", MinWidth = 80 };
        validate.Click += (_, _) => CheckForErrors();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(validate);
        buttons.Children.Add(insert);
        buttons.Children.Add(cancel);

        _proteinGrid.Margin = _peptideGrid.Margin = new Thickness(0, 4, 0, 0);
        _tabs.ItemsSource = new[]
        {
            new TabItem { Header = "Protein List", Content = _proteinGrid },
            new TabItem { Header = "Peptide List", Content = _peptideGrid },
        };
        _tabs.SelectedIndex = (int)tab;
        _tabs.Margin = new Thickness(8, 8, 8, 0);
        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(_tabs);
        Content = panel;
    }

    /// <summary>The tab that is showing.</summary>
    public TABS SelectedTab
    {
        get => (TABS)Math.Max(0, _tabs.SelectedIndex);
        set => _tabs.SelectedIndex = (int)value;
    }

    /// <summary>The rows of the grid showing as text, as it would be copied.</summary>
    public string GridText => SelectedTab == TABS.ProteinList ? _proteinGrid.GetText() : _peptideGrid.GetText();

    /// <summary>
    /// As PasteDlg.PasteAndFilterMatches: when the document has a background proteome, gives the peptides just pasted
    /// without a protein the proteins it has them in, a row for each, and asks what to do with those that match
    /// several, match none or fail the filter settings. Cancel takes the pasted rows out.
    /// </summary>
    private async void AssociatePastedPeptides(int firstRow, int count)
    {
        if (_document.Settings.PeptideSettings.BackgroundProteome.IsNone)
            return;
        var rows = _peptideGrid.Rows;
        var before = rows.Take(firstRow).ToList();
        var pasted = rows.Skip(firstRow).Take(count).ToList();
        var after = rows.Skip(firstRow + count).ToList();
        void ShowRows(IEnumerable<IReadOnlyList<string>> rowsPasted) => _peptideGrid.SetRows(before.Concat(rowsPasted).Concat(after));

        List<IReadOnlyList<string>> associated;
        AssociateProteinsHelper helper;
        try
        {
            associated = AssociateProteins(pasted, true, out helper);
        }
        catch (InvalidDataException e)
        {
            await MessageDialog.ShowAsync(this, e.Message, MainWindow.AppName);
            ShowRows([]);
            return;
        }
        ShowRows(associated);
        if (helper.numUnmatched + helper.numMultipleMatches + helper.numFiltered == 0)
            return;

        var filterDlg = new FilterMatchedPeptidesDlg(helper.numMultipleMatches, helper.numUnmatched, helper.numFiltered,
            associated.Count == 1, false);
        if (!await filterDlg.ShowDialog<bool>(this))
        {
            ShowRows([]);
            return;
        }
        bool keepAllPeptides =
            (helper.numMultipleMatches == 0 || AssociateProteinsHelper.FilterMultipleProteinMatches == BackgroundProteome.DuplicateProteinsFilter.AddToAll) &&
            (helper.numUnmatched == 0 || Settings.Default.LibraryPeptidesAddUnmatched) &&
            (helper.numFiltered == 0 || Settings.Default.LibraryPeptidesKeepFiltered);
        if (!keepAllPeptides)
            ShowRows(AssociateProteins(pasted, false, out _));
    }

    private List<IReadOnlyList<string>> AssociateProteins(IEnumerable<IReadOnlyList<string>> rows, bool keepAllPeptides, out AssociateProteinsHelper helper)
    {
        helper = new AssociateProteinsHelper(_document);
        var seenSequences = new HashSet<string>();
        var associated = new List<IReadOnlyList<string>>();
        foreach (var row in rows)
        {
            string sequence = row[COLUMN_SEQUENCE].Trim();
            var action = helper.DetermineAssociateAction(row[COLUMN_PROTEIN].Trim(), sequence, seenSequences, keepAllPeptides);
            switch (action)
            {
                case AssociateProteinsHelper.AssociateAction.throw_exception:
                    throw new InvalidDataException("This peptide sequence contains invalid characters.");
                case AssociateProteinsHelper.AssociateAction.do_not_associate:
                    associated.Add(row);
                    break;
                case AssociateProteinsHelper.AssociateAction.first_occurrence:
                case AssociateProteinsHelper.AssociateAction.all_occurrences:
                    var proteins = action == AssociateProteinsHelper.AssociateAction.first_occurrence ? helper.proteins.Take(1) : helper.proteins;
                    associated.AddRange(proteins.Select(protein => new[] { sequence, protein.Name, protein.Description ?? string.Empty }));
                    break;
            }
        }
        return associated;
    }

    /// <summary>
    /// As PasteDlg.gridViewProteins_CellValueChanged: a protein which has only a name gets its sequence and the rest from
    /// the background proteome, once for each name.
    /// </summary>
    private void FillProteins()
    {
        var backgroundProteome = _document.Settings.PeptideSettings.BackgroundProteome;
        if (backgroundProteome.IsNone)
            return;
        var rows = _proteinGrid.Rows;
        for (int i = 0; i < rows.Count; i++)
        {
            string name = rows[i][0].Trim();
            if (name.Length == 0 || rows[i].Skip(1).Any(value => value.Length > 0) || !_proteinNamesSought.Add((i, name)))
                continue;
            // The name of a protein in the background proteome may have an extra "|" on the end
            var fastaSequence = backgroundProteome.GetFastaSequence(name, out var metadata) ??
                                backgroundProteome.GetFastaSequence(name + "|", out metadata);
            if (fastaSequence == null)
                continue;
            var values = new[]
            {
                fastaSequence.Name, fastaSequence.Description, fastaSequence.Sequence, metadata?.Accession,
                metadata?.PreferredName, metadata?.Gene, metadata?.Species,
            };
            for (int column = 0; column < values.Length; column++)
                _proteinGrid.SetValue(column, i, values[column] ?? string.Empty);
        }
    }

    /// <summary>The protein list as it is in its grid.</summary>
    private ProteinListInserter CreateProteinInserter()
    {
        return new ProteinListInserter(_proteinGrid.Rows);
    }

    /// <summary>
    /// True if the protein list can be added to the document. If not, says why and makes the cell at fault
    /// the current one.
    /// </summary>
    private bool Validate(ProteinListInserter inserter)
    {
        var selectedPath = _selectedPath;
        if (inserter.AddProteins(_document, ref selectedPath) != null)
            return true;
        if (inserter.ErrorRow >= 0)
        {
            int column = inserter.Error == ProteinListInserter.ErrorType.invalid_sequence
                ? (int)ProteinListInserter.Column.sequence
                : (int)ProteinListInserter.Column.name;
            _proteinGrid.SetCurrentCell(column, inserter.ErrorRow);
        }
        _proteinGrid.Focus();
        _ = MessageDialog.ShowAsync(this, ErrorText(inserter), MainWindow.AppName);
        return false;
    }

    private static string ErrorText(ProteinListInserter inserter)
    {
        switch (inserter.Error)
        {
            case ProteinListInserter.ErrorType.missing_sequence:
                return "Missing protein sequence";
            case ProteinListInserter.ErrorType.not_in_background_proteome:
                return "This protein was not found in the background proteome database.";
            default:
                return string.Format(CultureInfo.CurrentCulture, "Invalid protein sequence: {0}", inserter.ErrorMessage);
        }
    }

    /// <summary>The peptide list as it is in its grid.</summary>
    private PeptideListInserter CreateInserter()
    {
        return new PeptideListInserter(_peptideGrid.Rows.Select(row => new KeyValuePair<string, string>(
            row.Count > COLUMN_SEQUENCE ? row[COLUMN_SEQUENCE].Trim() : string.Empty,
            row.Count > COLUMN_PROTEIN ? row[COLUMN_PROTEIN].Trim() : string.Empty)));
    }

    /// <summary>
    /// True if the peptide list can be added to the document. If not, says why and makes the cell at fault
    /// the current one.
    /// </summary>
    private bool Validate(PeptideListInserter inserter)
    {
        var selectedPath = _selectedPath;
        if (inserter.AddPeptides(_document, true, ref selectedPath) != null)
            return true;
        if (inserter.ErrorRow >= 0)
            _peptideGrid.SetCurrentCell(COLUMN_SEQUENCE, inserter.ErrorRow);
        _peptideGrid.Focus();
        _ = MessageDialog.ShowAsync(this, ErrorText(inserter), MainWindow.AppName);
        return false;
    }

    private static string ErrorText(PeptideListInserter inserter)
    {
        switch (inserter.Error)
        {
            case PeptideListInserter.ErrorType.blank_sequence:
                return "The peptide sequence cannot be blank.";
            case PeptideListInserter.ErrorType.invalid_characters:
                return "This peptide sequence contains invalid characters.";
            case PeptideListInserter.ErrorType.unsupported_crosslink:
                return "The structure of this crosslinked peptide is not supported by Skyline";
            case PeptideListInserter.ErrorType.not_in_protein:
                return "This peptide sequence was not found in the protein sequence";
            case PeptideListInserter.ErrorType.uninterpretable_modifications:
                return "Unable to interpret peptide modifications";
            default:
                return inserter.ErrorMessage ?? string.Empty;
        }
    }

    private void CheckForErrors()
    {
        bool valid = SelectedTab == TABS.ProteinList ? Validate(CreateProteinInserter()) : Validate(CreateInserter());
        if (valid)
            _ = MessageDialog.ShowAsync(this, "No errors", MainWindow.AppName);
    }

    /// <summary>
    /// As PasteDlg.OkDialog: closes with the list on the tab showing if it can be added, after asking, for a
    /// peptide list, whether to use the Unimod definitions of the modifications that only Unimod has.
    /// </summary>
    private void OkDialog()
    {
        if (SelectedTab == TABS.ProteinList)
        {
            var proteinInserter = CreateProteinInserter();
            if (Validate(proteinInserter))
                Close(proteinInserter);
            return;
        }
        var inserter = CreateInserter();
        if (!Validate(inserter))
            return;
        if (string.IsNullOrEmpty(inserter.FoundMatches))
        {
            Close(inserter);
            return;
        }
        var message = string.Join(Environment.NewLine,
            "Would you like to use the Unimod definitions for the following modifications?",
            string.Empty, inserter.FoundMatches);
        MessageDialog.ShowAsync(this, message, MainWindow.AppName, MessageButtons.OkCancel).ContinueWith(task =>
        {
            if (task.Result == MessageResult.Ok)
                Close(inserter);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}

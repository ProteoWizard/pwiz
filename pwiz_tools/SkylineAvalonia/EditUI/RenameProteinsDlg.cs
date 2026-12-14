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
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.ProteomeDatabase.API;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Refine > Rename Proteins, as Skyline's RenameProteinsDlg: a grid of current and new protein names, typed or
/// pasted, or filled with every protein (Populate), with the names a FASTA file gives the same sequences, or with
/// the proteins' accessions, preferred names or genes. OK closes the dialog with the new name of each current
/// name, rows without a new name left out; Cancel gives null.
/// </summary>
internal sealed class RenameProteinsDlg : Window
{
    private readonly SrmDocument _document;
    private readonly EditableGrid _grid = new(new[]
    {
        new EditableGridColumn("Current Name"),
        new EditableGridColumn("New Name"),
    });

    public RenameProteinsDlg(SrmDocument document)
    {
        _document = document;
        Title = "Rename Proteins";
        Width = 560;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 90 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
        cancel.Click += (_, _) => Close(null);
        var populate = new Button { Content = "Populate", MinWidth = 90 };
        populate.Click += (_, _) => PopulateGrid();
        var fasta = new Button { Content = "FASTA...", MinWidth = 90 };
        fasta.Click += (_, _) => BrowseFasta();
        var accession = new Button { Content = "Accession", MinWidth = 90 };
        accession.Click += (_, _) => UseMetadata(metadata => metadata.Accession);
        var preferredName = new Button { Content = "Preferred Name", MinWidth = 90 };
        preferredName.Click += (_, _) => UseMetadata(metadata => metadata.PreferredName);
        var gene = new Button { Content = "Gene", MinWidth = 90 };
        gene.Click += (_, _) => UseMetadata(metadata => metadata.Gene);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var button in new[] { ok, cancel })
            buttons.Children.Add(button);
        buttons.Children.Add(new Separator { Margin = new Thickness(0, 6) });
        foreach (var button in new[] { populate, fasta, accession, preferredName, gene })
            buttons.Children.Add(button);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(_grid);
        Content = panel;
    }

    public FileDialogs FileDialogs { get; set; } = new();

    /// <summary>The new name of each protein renamed, once OK has closed the dialog.</summary>
    public IReadOnlyDictionary<string, string> NameToNewName { get; private set; } = new Dictionary<string, string>();

    /// <summary>
    /// As RenameProteinsDlg.OkDialog: each row with a new name must name a protein of the document, and none
    /// more than once with different new names.
    /// </summary>
    public void OkDialog()
    {
        var nameToNewName = new Dictionary<string, string>();
        var namesExisting = new HashSet<string>(_document.MoleculeGroups.Select(nodePepGroup => nodePepGroup.Name));
        foreach (var row in _grid.Rows)
        {
            string currentName = row[0];
            string newName = row[1];
            if (string.IsNullOrWhiteSpace(newName))
                continue;
            if (nameToNewName.TryGetValue(currentName, out var existingName))
            {
                if (Equals(existingName, newName))
                    continue;
                ShowMessage(string.Format(CultureInfo.CurrentCulture,
                    SkylineResources.RenameProteinsDlg_OkDialog_Cannot_rename__0__more_than_once__Please_remove_either__1__or__2__,
                    currentName, existingName, newName));
                return;
            }
            if (!namesExisting.Contains(currentName))
            {
                ShowMessage(string.Format(CultureInfo.CurrentCulture, SkylineResources.RenameProteinsDlg_OkDialog__0__is_not_a_current_protein, currentName));
                return;
            }
            nameToNewName.Add(currentName, newName);
        }
        NameToNewName = nameToNewName;
        Close(nameToNewName);
    }

    /// <summary>As RenameProteinsDlg.PopulateGrid: every protein's name, with no new name.</summary>
    public void PopulateGrid()
    {
        _grid.SetRows(_document.MoleculeGroups.Select(nodePepGroup => nodePepGroup.Name).Distinct()
            .Select(name => (IReadOnlyList<string>)new[] { name, string.Empty }));
    }

    // As RenameProteinsDlg.btnFASTA_Click
    private void BrowseFasta()
    {
        FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions { Title = "Add FASTA File" }).ContinueWith(task =>
        {
            if (task.Result is not { } fileName)
                return;
            Settings.Default.FastaDirectory = Path.GetDirectoryName(fileName);
            UseFastaFile(fileName);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As RenameProteinsDlg.UseFastaFile: each protein whose sequence the FASTA file has, named as the file
    /// names it, when that differs.
    /// </summary>
    public void UseFastaFile(string fastaFile)
    {
        try
        {
            var existToNewName = new Dictionary<string, string>();
            var seqToNames = new Dictionary<string, List<string>>();
            foreach (var nodePepGroup in _document.MoleculeGroups)
            {
                string sequence = nodePepGroup.PeptideGroup.Sequence;
                if (string.IsNullOrEmpty(sequence))
                    continue;
                if (!seqToNames.TryGetValue(sequence, out var names))
                    seqToNames.Add(sequence, names = new List<string>());
                if (!names.Contains(nodePepGroup.Name))
                    names.Add(nodePepGroup.Name);
            }
            using (var reader = new StreamReader(fastaFile))
            {
                foreach (var seq in FastaData.ParseFastaFile(reader))
                {
                    if (!seqToNames.TryGetValue(seq.Sequence, out var names))
                        continue;
                    seqToNames.Remove(seq.Sequence);
                    foreach (var name in names.Where(name => !Equals(name, seq.Name)))
                    {
                        if (existToNewName.ContainsKey(name))
                        {
                            throw new IOException(string.Format(CultureInfo.CurrentCulture,
                                SkylineResources.RenameProteinsDlg_UseFastaFile_The_document_contains_a_naming_conflict_The_name__0__is_currently_used_by_multiple_protein_sequences, name));
                        }
                        existToNewName.Add(name, seq.Name);
                    }
                }
            }
            if (!SetNewNames(existToNewName))
            {
                ShowMessage(string.Format(CultureInfo.CurrentCulture,
                    "No protein sequence matches found between the current document and the FASTA file {0}", fastaFile));
            }
        }
        catch (IOException x)
        {
            ShowMessage(string.Format(CultureInfo.CurrentCulture, "Failed reading the file {0}. {1}", fastaFile, x.Message));
        }
    }

    // As RenameProteinsDlg.UseAccessionOrPreferredNameorGene: the protein's name when it has no such metadata
    private void UseMetadata(Func<ProteinMetadata, string?> getText)
    {
        var nameToNewName = new Dictionary<string, string>();
        foreach (var nodePepGroup in _document.MoleculeGroups)
        {
            if (!nameToNewName.ContainsKey(nodePepGroup.Name))
                nameToNewName.Add(nodePepGroup.Name, getText(nodePepGroup.ProteinMetadata) ?? nodePepGroup.Name);
        }
        if (!SetNewNames(nameToNewName))
            ShowMessage("No protein metadata available");
    }

    // The proteins of the document with a new name, in document order; false when there are none
    private bool SetNewNames(IReadOnlyDictionary<string, string> nameToNewName)
    {
        var rows = _document.MoleculeGroups.Where(nodePepGroup => nameToNewName.ContainsKey(nodePepGroup.Name))
            .Select(nodePepGroup => (IReadOnlyList<string>)new[] { nodePepGroup.Name, nameToNewName[nodePepGroup.Name] })
            .ToList();
        _grid.SetRows(rows);
        return rows.Count > 0;
    }

    private void ShowMessage(string message)
    {
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}

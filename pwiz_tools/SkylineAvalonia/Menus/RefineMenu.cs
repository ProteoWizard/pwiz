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

using Avalonia.Controls;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;

namespace pwiz.SkylineAvalonia.Menus;

/// <summary>
/// The Refine menu, as Skyline's RefineMenu: commands that remove targets from the document, or sort its
/// proteins, each as one change to the document, and Advanced, which refines by the rules chosen in a
/// <see cref="EditUI.RefineDlg"/>.
/// </summary>
internal sealed class RefineMenu
{
    private readonly MainWindow _mainWindow;

    public RefineMenu(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
    }

    public MenuItem CreateMenu()
    {
        var refine = new MenuItem { Header = "_Refine" };
        refine.Items.Add(Item("Remove _Missing Results", RemoveMissingResults));
        refine.Items.Add(new Separator());
        refine.Items.Add(Item("Remove _Empty Proteins", RemoveEmptyProteins));
        var sort = new MenuItem { Header = "_Sort Proteins" };
        sort.Items.Add(Item("By _Name", () => SortProteins("Sort proteins by name",
            PeptideGroupDocNode.CompareNames, MessageType.sort_protein_name)));
        sort.Items.Add(Item("By _Accession", () => SortProteins("Sort proteins by accession",
            PeptideGroupDocNode.CompareAccessions, MessageType.sort_protein_accession)));
        sort.Items.Add(Item("By _Preferred Name", () => SortProteins("Sort proteins by preferred name",
            PeptideGroupDocNode.ComparePreferredNames, MessageType.sort_protein_preferred_name)));
        sort.Items.Add(Item("By _Gene", () => SortProteins("Sort proteins by gene",
            PeptideGroupDocNode.CompareGenes, MessageType.sort_protein_gene)));
        refine.Items.Add(sort);
        refine.Items.Add(new Separator());
        refine.Items.Add(Item("Remo_ve Empty Peptides", () => RemoveNodes("Remove empty peptides",
            new RefinementSettings { MinPrecursorsPerPeptide = 1 },
            MessageType.removed_empty_peptide, MessageType.removed_empty_peptides)));
        refine.Items.Add(Item("Remove D_uplicate Peptides", () => RemoveNodes("Remove duplicate peptides",
            new RefinementSettings { RemoveDuplicatePeptides = true },
            MessageType.removed_duplicate_peptide, MessageType.removed_duplicate_peptides)));
        refine.Items.Add(Item("Remove Repeated Pept_ides", () => RemoveNodes("Remove repeated peptides",
            new RefinementSettings { RemoveRepeatedPeptides = true },
            MessageType.removed_repeated_peptide, MessageType.removed_repeated_peptides)));
        refine.Items.Add(new Separator());
        refine.Items.Add(Item("_Advanced...", ShowRefineDlg));
        // Nothing to refine without a document
        refine.SubmenuOpened += (_, _) =>
        {
            foreach (var item in refine.Items.OfType<MenuItem>())
                item.IsEnabled = _mainWindow.Document != null;
        };
        return refine;
    }

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    public void RemoveMissingResults()
    {
        var refinementSettings = new RefinementSettings { RemoveMissingResults = true };
        Modify("Remove missing results", refinementSettings.Refine,
            docPair => AuditLogEntry.CreateSimpleEntry(MessageType.removed_missing_results, docPair.NewDocumentType));
    }

    public void RemoveEmptyProteins()
    {
        RemoveNodes("Remove empty proteins", new RefinementSettings { MinPeptidesPerProtein = 1 },
            MessageType.removed_empty_protein, MessageType.removed_empty_proteins);
    }

    private void RemoveNodes(string description, RefinementSettings refinementSettings, MessageType singular, MessageType plural)
    {
        Modify(description, refinementSettings.Refine,
            docPair => AuditLogEntry.CreateRemoveNodesEntry(docPair, singular, plural));
    }

    /// <summary>
    /// As RefineMenu.PerformSort: the proteins sorted, the iRT standards first and the decoys last, each
    /// group sorted on its own.
    /// </summary>
    private void SortProteins(string description, Comparison<PeptideGroupDocNode> comparison, MessageType type)
    {
        Modify(description, doc =>
        {
            var listIrt = new List<PeptideGroupDocNode>();
            var listProteins = new List<PeptideGroupDocNode>(doc.Children.Count);
            var listDecoy = new List<PeptideGroupDocNode>();
            foreach (var nodePepGroup in doc.MoleculeGroups)
            {
                if (nodePepGroup.IsDecoy)
                    listDecoy.Add(nodePepGroup);
                else if (nodePepGroup.PeptideCount > 0 && nodePepGroup.Peptides.All(nodePep => nodePep.GlobalStandardType == StandardType.IRT))
                    listIrt.Add(nodePepGroup);
                else
                    listProteins.Add(nodePepGroup);
            }
            listIrt.Sort(comparison);
            listProteins.Sort(comparison);
            listDecoy.Sort(comparison);
            return (SrmDocument)doc.ChangeChildrenChecked(listIrt.Concat(listProteins).Concat(listDecoy).ToArray());
        }, docPair => AuditLogEntry.CreateSingleMessageEntry(new MessageInfo(type, docPair.NewDocumentType)));
    }

    /// <summary>Refine > Advanced, as RefineMenu.ShowRefineDlg.</summary>
    public void ShowRefineDlg()
    {
        if (_mainWindow.Document is not { } document)
            return;
        var dlg = new EditUI.RefineDlg(document);
        dlg.ShowDialog<RefinementSettings?>(_mainWindow).ContinueWith(task =>
        {
            var refinementSettings = task.Result;
            if (refinementSettings == null)
                return;
            Modify("Refine", refinementSettings.Refine, refinementSettings.EntryCreator.Create);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Modify(string description, Func<SrmDocument, SrmDocument> act, Func<SrmDocumentPair, AuditLogEntry> logFunc)
    {
        if (_mainWindow.Document == null)
            return;
        try
        {
            _mainWindow.DocumentWindow.ModifyDocument(description, act, logFunc);
        }
        catch (Exception e)
        {
            _ = MessageDialog.ShowAsync(_mainWindow, "Failed to refine the document: " + e.Message, MainWindow.AppName);
        }
    }
}

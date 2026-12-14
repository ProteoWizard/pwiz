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
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;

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
        refine.Items.Add(Item("Accept _Proteins...", AcceptProteins));
        refine.Items.Add(Item("Remove _Empty Proteins", RemoveEmptyProteins));
        refine.Items.Add(Item("Associa_te Proteins...", ShowAssociateProteinsDlg));
        refine.Items.Add(Item("Re_name Proteins...", ShowRenameProteinsDlg));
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
        refine.Items.Add(Item("A_ccept Peptides...", AcceptPeptides));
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
        refine.Items.Add(Item("Permute Isotope Modi_fications...", ShowPermuteIsotopeModificationsDlg));
        refine.Items.Add(Item("_Advanced...", ShowRefineDlg));
        refine.Items.Add(new Separator());
        refine.Items.Add(Item("_Reintegrate...", ShowReintegrateDialog));
        refine.Items.Add(Item("Add _Decoys...", AddDecoys));
        refine.Items.Add(Item("C_ompare Peak Scoring...", ShowCompareModelsDlg));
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

    /// <summary>
    /// Refine > Accept Proteins, as RefineMenu.AcceptProteins: keeps only the proteins an
    /// <see cref="EditUI.RefineProteinListDlg"/> lists.
    /// </summary>
    public void AcceptProteins()
    {
        if (_mainWindow.Document is not { } document)
            return;
        var dlg = new EditUI.RefineProteinListDlg(document);
        dlg.ShowDialog<RefinementSettings?>(_mainWindow).ContinueWith(task =>
        {
            if (task.Result is not { } refinementSettings)
                return;
            Modify("Accept proteins", refinementSettings.Refine, docPair =>
                CreateAcceptEntry(docPair, MessageType.accepted_protein, MessageType.accepted_proteins, dlg.AcceptedProteins, dlg.ProteinsText));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Refine > Accept Peptides, as RefineMenu.AcceptPeptides: keeps only the peptides an
    /// <see cref="EditUI.RefineListDlg"/> lists, and removes the proteins left empty when it asks.
    /// </summary>
    public void AcceptPeptides()
    {
        if (_mainWindow.Document is not { } document)
            return;
        var dlg = new EditUI.RefineListDlg(document);
        dlg.ShowDialog<RefinementSettings?>(_mainWindow).ContinueWith(task =>
        {
            if (task.Result is not { } refinementSettings)
                return;
            Modify("Accept peptides", refinementSettings.Refine, docPair =>
                CreateAcceptEntry(docPair, MessageType.accepted_peptide, MessageType.accept_peptides, dlg.AcceptedPeptideTexts, dlg.PeptidesText));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // As RefineListDlg.RefineListSettings.CreateEntry: the count of items accepted, with the list as typed in
    // the extra info
    private static AuditLogEntry CreateAcceptEntry(SrmDocumentPair docPair, MessageType singular, MessageType plural,
        IReadOnlyCollection<string> accepted, string text)
    {
        var entry = AuditLogEntry.CreateCountChangeEntry(singular, plural, docPair.NewDocumentType, accepted, accepted.Count)
            .ClearAllInfo();
        return entry.ChangeExtraInfo(entry.ExtraInfo + Environment.NewLine + Environment.NewLine + text);
    }

    /// <summary>
    /// Refine > Associate Proteins, as RefineMenu.ShowAssociateProteinsDlg: the document the
    /// <see cref="EditUI.AssociateProteinsDlg"/> computes becomes the open one, unless the document changed while
    /// it was open.
    /// </summary>
    public void ShowAssociateProteinsDlg()
    {
        if (_mainWindow.Document is not { } documentOrig)
            return;
        var dlg = new EditUI.AssociateProteinsDlg(documentOrig);
        dlg.ShowDialog<SrmDocument?>(_mainWindow).ContinueWith(task =>
        {
            if (task.Result is not { } associated)
                return;
            var formSettings = dlg.FormSettings;
            Modify("Associated proteins", doc =>
            {
                if (!ReferenceEquals(documentOrig, doc))
                    throw new InvalidDataException("Unexpected document change during operation.");
                return associated;
            }, formSettings.EntryCreator.Create);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Refine > Rename Proteins, as RefineMenu.ShowRenameProteinsDlg: each protein the
    /// <see cref="EditUI.RenameProteinsDlg"/> names given its new name.
    /// </summary>
    public void ShowRenameProteinsDlg()
    {
        if (_mainWindow.Document is not { } document)
            return;
        new EditUI.RenameProteinsDlg(document).ShowDialog<IReadOnlyDictionary<string, string>?>(_mainWindow).ContinueWith(task =>
        {
            if (task.Result is not { } nameToNewName)
                return;
            var renamed = nameToNewName.Where(pair => !Equals(pair.Key, pair.Value)).ToList();
            Modify("Rename proteins", doc => RenameProteins(doc, renamed),
                docPair => AuditLogEntry.CreateCountChangeEntry(MessageType.renamed_single_protein,
                    MessageType.renamed_proteins, docPair.NewDocumentType, renamed,
                    pair => MessageArgs.Create(pair.Key, pair.Value), null));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // As RefineMenu.RenameProtein: the first protein with each name
    private static SrmDocument RenameProteins(SrmDocument doc, IEnumerable<KeyValuePair<string, string>> renamed)
    {
        foreach (var pair in renamed)
        {
            var node = doc.MoleculeGroups.FirstOrDefault(nodePepGroup => Equals(pair.Key, nodePepGroup.Name));
            if (node != null)
                doc = (SrmDocument)doc.ReplaceChild(node.ChangeName(pair.Value));
        }
        return doc;
    }

    /// <summary>
    /// Refine > Permute Isotope Modifications, as PermuteIsotopeModificationsDlg.OkDialog: the isotope modification
    /// the <see cref="EditUI.PermuteIsotopeModificationsDlg"/> chooses permuted on another thread, its progress in
    /// the status bar, and the document that results made the open one, unless the document changed meanwhile.
    /// </summary>
    public void ShowPermuteIsotopeModificationsDlg()
    {
        if (_mainWindow.Document == null)
            return;
        new EditUI.PermuteIsotopeModificationsDlg().ShowDialog<EditUI.PermuteIsotopeModificationsDlg.Choice?>(_mainWindow).ContinueWith(task =>
        {
            if (task.Result is not { } choice || _mainWindow.Document is not { } originalDocument)
                return;
            var globalStaticMods = Settings.Default.StaticModList.ToList();
            var globalIsotopeMods = Settings.Default.HeavyModList.ToList();
            var progressMonitor = new MainWindow.StatusBarProgressMonitor(_mainWindow);
            var deferSettingsChangeDoc = originalDocument.BeginDeferSettingsChanges();
            Task.Run(() =>
            {
                var permuter = new IsotopeModificationPermuter(choice.IsotopeModification, choice.SimplePermutation,
                    IsotopeLabelType.heavy, globalStaticMods, globalIsotopeMods);
                var newDocument = permuter.PermuteIsotopeModifications(progressMonitor, deferSettingsChangeDoc);
                if (ReferenceEquals(newDocument, deferSettingsChangeDoc))
                    return null;
                return newDocument.EndDeferSettingsChanges(originalDocument,
                    new SrmSettingsChangeMonitor(progressMonitor, "Updating settings"));
            }).ContinueWith(permuteTask =>
            {
                _mainWindow.ShowStatus(string.Empty);
                if (permuteTask.Exception != null)
                {
                    _ = MessageDialog.ShowAsync(_mainWindow, "Failed to permute isotope modifications: " +
                        permuteTask.Exception.GetBaseException().Message, MainWindow.AppName);
                    return;
                }
                if (permuteTask.Result is not { } newDocument)
                    return;
                Modify("Permute isotope modifications", doc =>
                {
                    if (!ReferenceEquals(doc, originalDocument))
                        throw new InvalidDataException("Unexpected document change during operation.");
                    return newDocument;
                }, docPair => AuditLogEntry.CreateSimpleEntry(choice.SimplePermutation
                        ? MessageType.permuted_isotope_label_simple
                        : MessageType.permuted_isotope_label_complete,
                    docPair.NewDocumentType, choice.IsotopeModification.Name));
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }, TaskScheduler.FromCurrentSynchronizationContext());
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

    /// <summary>
    /// Refine > Reintegrate, as RefineMenu.ShowReintegrateDialog: for a document whose results are loaded, the
    /// document the <see cref="EditUI.ReintegrateDlg"/> reintegrates becomes the open one.
    /// </summary>
    public void ShowReintegrateDialog()
    {
        if (_mainWindow.Document is not { } documentOrig)
            return;
        string? error = null;
        if (!documentOrig.Settings.HasResults)
            error = "The document must have imported results.";
        else if (documentOrig.MoleculeCount == 0)
            error = "The document must have targets in order to reintegrate chromatograms.";
        else if (!documentOrig.IsLoaded)
            error = "The document must finish loading before its peaks can be reintegrated.";
        if (error != null)
        {
            _ = MessageDialog.ShowAsync(_mainWindow, error, MainWindow.AppName);
            return;
        }
        var dlg = new EditUI.ReintegrateDlg(_mainWindow, documentOrig);
        dlg.ShowDialog<SrmDocument?>(_mainWindow).ContinueWith(task =>
        {
            if (task.Result is not { } reintegrated)
                return;
            var formSettings = dlg.FormSettings;
            Modify("Reintegrate peaks", doc =>
            {
                if (!ReferenceEquals(documentOrig, doc))
                    throw new InvalidDataException("Unexpected document change during operation.");
                return reintegrated;
            }, formSettings.EntryCreator.Create);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Refine > Compare Peak Scoring, as RefineMenu.ShowCompareModelsDlg: for a document whose results are loaded,
    /// the peaks of peak scoring models and peak boundary files compared with its own in a
    /// <see cref="EditUI.ComparePeakPickingDlg"/>.
    /// </summary>
    public void ShowCompareModelsDlg()
    {
        if (_mainWindow.Document is not { } document)
            return;
        string? error = null;
        if (!document.Settings.HasResults)
            error = "The document must have imported results.";
        else if (document.MoleculeCount == 0)
            error = "The document must have targets in order to compare model peak picking.";
        else if (!document.IsLoaded)
            error = "The document must be fully loaded in order to compare model peak picking.";
        if (error != null)
        {
            _ = MessageDialog.ShowAsync(_mainWindow, error, MainWindow.AppName);
            return;
        }
        new EditUI.ComparePeakPickingDlg(_mainWindow, document).Show(_mainWindow);
    }

    /// <summary>
    /// Refine > Add Decoys, as RefineMenu's: asks before replacing decoys the document has, adds the decoys an
    /// <see cref="EditUI.GenerateDecoysDlg"/> asks for, and selects the first decoy protein.
    /// </summary>
    public void AddDecoys()
    {
        if (_mainWindow.Document is not { } document)
            return;
        if (document.PeptideCount == 0)
        {
            _ = MessageDialog.ShowAsync(_mainWindow, "The document must contain peptides to generate decoys.", MainWindow.AppName);
            return;
        }
        if (document.PeptideGroups.Any(nodePeptideGroup => nodePeptideGroup.IsDecoy))
        {
            MessageDialog.ShowAsync(_mainWindow,
                string.Join(Environment.NewLine, "This operation will replace the existing decoys.", "Are you sure you want to continue?"),
                MainWindow.AppName, MessageButtons.OkCancel).ContinueWith(task =>
            {
                if (task.Result == MessageResult.Ok)
                    ShowGenerateDecoysDlg();
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }
        ShowGenerateDecoysDlg();
    }

    private void ShowGenerateDecoysDlg()
    {
        if (_mainWindow.Document is not { } document)
            return;
        if (document.Settings.PeptideSettings.Libraries.AnyExplicitPeakBounds())
        {
            MessageDialog.ShowAsync(_mainWindow,
                "Are you sure you want to add decoys to this document? Decoys added now will not have the peak boundaries of the document's libraries.",
                MainWindow.AppName, MessageButtons.OkCancel).ContinueWith(task =>
            {
                if (task.Result == MessageResult.Ok)
                    ShowGenerateDecoysDlg(document);
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }
        ShowGenerateDecoysDlg(document);
    }

    private void ShowGenerateDecoysDlg(SrmDocument document)
    {
        new EditUI.GenerateDecoysDlg(document).ShowDialog<RefinementSettings?>(_mainWindow).ContinueWith(task =>
        {
            if (task.Result is not { } refinementSettings)
                return;
            Modify("Generate decoys", DocumentModifier.Create(refinementSettings.ModifyDocumentByGeneratingDecoys));
            if (_mainWindow.Document is { } current &&
                current.PeptideGroups.FirstOrDefault(nodePeptideGroup => nodePeptideGroup.IsDecoy) is { } nodePepGroup)
            {
                _mainWindow.Select(new[]
                {
                    current.GetPathTo((int)SrmDocument.Level.MoleculeGroups, current.FindNodeIndex(nodePepGroup.Id)),
                });
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Modify(string description, IDocumentModifier modifier)
    {
        if (_mainWindow.Document == null)
            return;
        try
        {
            _mainWindow.DocumentWindow.ModifyDocument(description, modifier);
        }
        catch (Exception e)
        {
            _ = MessageDialog.ShowAsync(_mainWindow, "Failed to refine the document: " + e.Message, MainWindow.AppName);
        }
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

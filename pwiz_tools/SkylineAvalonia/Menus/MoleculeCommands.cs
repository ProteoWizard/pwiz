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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.SettingsUI;
using SkylineCoreResources = pwiz.Skyline.SkylineResources;

namespace pwiz.SkylineAvalonia.Menus;

/// <summary>
/// The commands of the Targets tree that add a small molecule, precursor or product ion under the selected target,
/// or change the selected one.
/// </summary>
internal sealed class MoleculeCommands
{
    private readonly MainWindow _mainWindow;

    public MoleculeCommands(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
    }

    /// <summary>
    /// The menu text for what can be added under a node, or null when no small molecule can.
    /// </summary>
    public static string? GetAddText(SrmDocument document, IdentityPath path)
    {
        return document.FindNode(path) switch
        {
            PeptideGroupDocNode group when group.IsEmpty || group.IsNonProteomic => "Add Molecule...",
            PeptideDocNode { IsProteomic: false } => "Add Precursor...",
            TransitionGroupDocNode { IsCustomIon: true } => "Add Transition...",
            _ => null,
        };
    }

    /// <summary>As SkylineWindow.AddSmallMolecule.</summary>
    public async Task Add(IdentityPath path)
    {
        if (_mainWindow.Document is not { } document)
            return;
        switch (document.FindNode(path))
        {
            case PeptideGroupDocNode nodeGroup:
                await AddMolecule(document, path, nodeGroup);
                break;
            case PeptideDocNode nodePep:
                await AddPrecursor(document, path, nodePep);
                break;
            case TransitionGroupDocNode nodeTranGroup:
                await AddTransition(document, path, nodeTranGroup);
                break;
        }
    }

    /// <summary>
    /// Changes the small molecule, precursor or product ion at a path, as EditMenu.modifyPeptideMenuItem_Click does.
    /// False when it is none of these.
    /// </summary>
    public async Task<bool> Modify(IdentityPath path)
    {
        if (_mainWindow.Document is not { } document)
            return false;
        switch (document.FindNode(path))
        {
            case TransitionDocNode nodeTran when nodeTran.Transition.IsNonPrecursorNonReporterCustomIon():
                await ModifyTransition(document, path, nodeTran);
                return true;
            case TransitionGroupDocNode { IsCustomIon: true } nodeTranGroup:
                await ModifyPrecursor(document, path, nodeTranGroup);
                return true;
        }
        if (path.Length <= (int)SrmDocument.Level.Molecules)
            return false;
        var pathPep = path.GetPathTo((int)SrmDocument.Level.Molecules);
        if (document.FindNode(pathPep) is not PeptideDocNode { Peptide.IsCustomMolecule: true } nodePep)
            return false;
        await ModifyMolecule(document, pathPep, nodePep);
        return true;
    }

    private async Task AddMolecule(SrmDocument document, IdentityPath path, PeptideGroupDocNode nodeGroup)
    {
        if (!nodeGroup.IsPeptideList)
        {
            await MessageDlg.Show(_mainWindow, SkylineCoreResources.SkylineWindow_AddMolecule_Custom_molecules_cannot_be_added_to_a_protein_);
            return;
        }
        if (!nodeGroup.IsEmpty && nodeGroup.IsProteomic)
        {
            await MessageDlg.Show(_mainWindow, SkylineCoreResources.SkylineWindow_AddMolecule_Custom_molecules_cannot_be_added_to_a_peptide_list_);
            return;
        }
        var dlg = new EditCustomMoleculeDlg(SkylineCoreResources.SkylineWindow_AddSmallMolecule_Add_Small_Molecule_and_Precursor,
            EditCustomMoleculeDlg.UsageMode.MoleculeNew, document, null, Adduct.NonProteomicProtonatedFromCharge(1));
        if (!await dlg.ShowDialog<bool>(_mainWindow))
            return;
        string name = dlg.ResultMolecule!.DisplayName;
        ModifyDocument(SkylineCoreResources.SkylineWindow_AddSmallMolecule_Add_small_molecule__0_, name,
            doc => SmallMoleculeEditor.AddMolecule(doc, path, dlg.ResultMolecule, dlg.ResultAdduct, dlg.LabelType,
                dlg.RetentionTime, dlg.PrecursorValues),
            docPair => AuditLogEntry.DiffDocNodes(MessageType.added_small_molecule, docPair, name));
        SelectAdded(document, path);
    }

    private async Task AddPrecursor(SrmDocument document, IdentityPath path, PeptideDocNode nodePep)
    {
        // The precursors it has are the likely basis for adding a heavy version
        var first = nodePep.TransitionGroups.FirstOrDefault();
        var dlg = new EditCustomMoleculeDlg(SkylineCoreResources.SkylineWindow_AddSmallMolecule_Add_Precursor,
            EditCustomMoleculeDlg.UsageMode.Precursor, document, nodePep.Peptide.CustomMolecule,
            first?.TransitionGroup.PrecursorAdduct ?? Adduct.NonProteomicProtonatedFromCharge(1))
        {
            ExistingIds = GetPrecursorIds(nodePep),
            PrecursorValues = first?.ExplicitValues ?? ExplicitTransitionGroupValues.EMPTY,
            LabelType = first?.TransitionGroup.LabelType ?? IsotopeLabelType.light,
        };
        if (!await dlg.ShowDialog<bool>(_mainWindow))
            return;
        TransitionGroupDocNode? nodeAdded = null;
        ModifyDocument(SkylineCoreResources.SkylineWindow_AddSmallMolecule_Add_small_molecule_precursor__0_,
            dlg.ResultMolecule!.DisplayName, doc =>
            {
                nodeAdded = SmallMoleculeEditor.CreatePrecursor(doc,
                    new TransitionGroup(nodePep.Peptide, dlg.ResultAdduct, dlg.LabelType), dlg.PrecursorValues);
                return (SrmDocument)doc.Add(path, nodeAdded);
            }, docPair => AuditLogEntry.DiffDocNodes(MessageType.added_small_molecule_precursor, docPair, nodeAdded!.AuditLogText));
        SelectAdded(document, path);
    }

    private async Task AddTransition(SrmDocument document, IdentityPath path, TransitionGroupDocNode nodeGroup)
    {
        var last = nodeGroup.Transitions.LastOrDefault();
        var dlg = new EditCustomMoleculeDlg(SkylineCoreResources.SkylineWindow_AddMolecule_Add_Transition,
            EditCustomMoleculeDlg.UsageMode.Fragment, document, nodeGroup.CustomMolecule,
            last?.Transition.Adduct ?? Adduct.NonProteomicProtonatedFromCharge(1))
        {
            ExistingIds = GetTransitionIds(nodeGroup),
            TransitionValues = last?.ExplicitValues ?? ExplicitTransitionValues.EMPTY,
        };
        if (!await dlg.ShowDialog<bool>(_mainWindow))
            return;
        string name = dlg.ResultMolecule!.DisplayName;
        ModifyDocument(SkylineCoreResources.SkylineWindow_AddMolecule_Add_custom_product_ion__0_, name,
            doc => SmallMoleculeEditor.AddTransition(doc, path, nodeGroup, dlg.ResultMolecule, dlg.ResultAdduct, dlg.TransitionValues),
            docPair => AuditLogEntry.DiffDocNodes(MessageType.added_small_molecule_transition, docPair, name));
        SelectAdded(document, path);
    }

    private async Task ModifyMolecule(SrmDocument document, IdentityPath path, PeptideDocNode nodePep)
    {
        var dlg = new EditCustomMoleculeDlg("Modify Small Molecule", EditCustomMoleculeDlg.UsageMode.MoleculeEdit, document,
            nodePep.Peptide.CustomMolecule, Adduct.EMPTY)
        {
            RetentionTime = nodePep.ExplicitRetentionTime,
            ChildAdducts = nodePep.TransitionGroups.Select(nodeGroup => nodeGroup.PrecursorAdduct).ToList(),
        };
        if (await dlg.ShowDialog<bool>(_mainWindow))
        {
            ModifyNode(path, nodePep, nodePep.ModifiedTarget.DisplayName,
                doc => SmallMoleculeEditor.ModifyMolecule(doc, path, nodePep, dlg.ResultMolecule!, dlg.RetentionTime));
        }
    }

    private async Task ModifyPrecursor(SrmDocument document, IdentityPath path, TransitionGroupDocNode nodeGroup)
    {
        var nodePep = (PeptideDocNode)document.FindNode(path.Parent);
        var dlg = new EditCustomMoleculeDlg("Modify Custom Ion Precursor", EditCustomMoleculeDlg.UsageMode.Precursor, document,
            nodeGroup.CustomMolecule, nodeGroup.PrecursorAdduct)
        {
            ExistingIds = GetPrecursorIds(nodePep),
            InitialId = nodeGroup.TransitionGroup,
            PrecursorValues = nodeGroup.ExplicitValues,
            LabelType = nodeGroup.TransitionGroup.LabelType,
        };
        if (await dlg.ShowDialog<bool>(_mainWindow))
        {
            ModifyNode(path, nodeGroup, nodeGroup.AuditLogText,
                doc => SmallMoleculeEditor.ModifyPrecursor(doc, path, nodeGroup, dlg.ResultAdduct, dlg.LabelType, dlg.PrecursorValues));
        }
    }

    private async Task ModifyTransition(SrmDocument document, IdentityPath path, TransitionDocNode nodeTran)
    {
        var nodeGroup = (TransitionGroupDocNode)document.FindNode(path.Parent);
        var dlg = new EditCustomMoleculeDlg("Modify Transition", EditCustomMoleculeDlg.UsageMode.Fragment, document,
            nodeTran.Transition.CustomIon, nodeTran.Transition.Adduct)
        {
            ExistingIds = GetTransitionIds(nodeGroup),
            InitialId = nodeTran.Transition,
            TransitionValues = nodeTran.ExplicitValues,
        };
        if (await dlg.ShowDialog<bool>(_mainWindow))
        {
            ModifyNode(path, nodeTran, nodeTran.AuditLogText,
                doc => SmallMoleculeEditor.ModifyTransition(doc, path, nodeTran, dlg.ResultMolecule!, dlg.ResultAdduct, dlg.TransitionValues));
        }
    }

    private static IReadOnlyList<Identity> GetPrecursorIds(PeptideDocNode nodePep) =>
        nodePep.TransitionGroups.Select(nodeGroup => nodeGroup.TransitionGroup).Where(group => group.IsCustomIon).ToList();

    private static IReadOnlyList<Identity> GetTransitionIds(TransitionGroupDocNode nodeGroup) =>
        nodeGroup.Transitions.Select(nodeTran => nodeTran.Transition).Where(transition => transition.IsNonReporterCustomIon()).ToList();

    /// <summary>Changes a node, which may give it another identity, and keeps it selected.</summary>
    private void ModifyNode(IdentityPath path, DocNode node, string name, Func<SrmDocument, SrmDocument> modify)
    {
        var before = _mainWindow.Document!;
        ModifyDocument("Modify {0}", name, modify,
            docPair => AuditLogEntry.DiffDocNodes(MessageType.modified, docPair, AuditLogEntry.GetNodeName(docPair.OldDoc, node)));
        if (_mainWindow.Document!.FindNode(path) == null)
            SelectAdded(before, path.Parent);
    }

    private void ModifyDocument(string description, string name, Func<SrmDocument, SrmDocument> modify,
        Func<SrmDocumentPair, AuditLogEntry> createEntry)
    {
        _mainWindow.DocumentWindow.ModifyDocument(string.Format(CultureInfo.CurrentCulture, description, name), modify, createEntry);
    }

    /// <summary>Selects the child of the node at <paramref name="parentPath"/> that <paramref name="before"/> did not have.</summary>
    private void SelectAdded(SrmDocument before, IdentityPath parentPath)
    {
        if (before.FindNode(parentPath) is not DocNodeParent parentBefore ||
            _mainWindow.Document?.FindNode(parentPath) is not DocNodeParent parent)
        {
            return;
        }
        var added = parent.Children.FirstOrDefault(child => parentBefore.FindNodeIndex(child.Id) < 0);
        if (added != null)
            _mainWindow.Select(new[] { new IdentityPath(parentPath, added.Id) });
    }
}

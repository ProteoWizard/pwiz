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
using Avalonia.Controls;
using Avalonia.Interactivity;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Menus;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// The right-click menu of the Targets tree, as Skyline's TreeNodeContextMenu, built for the nodes selected each
/// time it opens: the items that act on the selection are shown, or enabled, only when they apply to it.
/// </summary>
internal sealed class TargetsContextMenu
{
    private readonly MainWindow _mainWindow;
    private readonly TargetTree _tree;

    public TargetsContextMenu(MainWindow mainWindow, TargetTree tree)
    {
        _mainWindow = mainWindow;
        _tree = tree;
    }

    /// <summary>The menu as it is for the selection now.</summary>
    public ContextMenu Build()
    {
        var menu = new ContextMenu();
        var document = _mainWindow.Document;
        if (document == null)
            return menu;
        var selected = _tree.SelectedNodes;
        if (selected.Count > 0)
        {
            menu.Items.Add(Item("Cut", (_, _) => _mainWindow.TargetsClipboard.Cut()));
            menu.Items.Add(Item("Copy", (_, _) => _mainWindow.TargetsClipboard.Copy()));
        }
        menu.Items.Add(Item("Paste", (_, _) => _mainWindow.TargetsClipboard.Paste()));
        if (selected.Count > 0)
        {
            menu.Items.Add(Item("Delete", (_, _) => _mainWindow.DeleteSelectedTargets()));
            menu.Items.Add(new Separator());
            menu.Items.Add(ExpandSelectionMenu());
        }
        // As SequenceTree.CanPickChildren, for the children picked here
        if (selected.Count == 1 && PopupPickList.CanPick(selected[0].DocNode))
            menu.Items.Add(Item("Pick Children", (_, _) => _mainWindow.ShowPickChildren()));
        if (selected.Count == 1 && MoleculeCommands.GetAddText(document, selected[0].Path) is { } addText)
            menu.Items.Add(Item(addText, async (_, _) => await new MoleculeCommands(_mainWindow).Add(selected[0].Path)));
        if (selected.Any(node => node.DocNode is PeptideDocNode { IsDecoy: false }))
            menu.Items.Add(StandardTypeMenu(document, selected));
        // Not for a precursor ion of a molecule, which its settings make
        if (selected.Count == 1 && selected[0].Path.Length > (int)SrmDocument.Level.Molecules &&
            !(selected[0].DocNode is TransitionDocNode nodeTran && nodeTran.Transition.IsPrecursor() && nodeTran.Transition.IsCustom()))
        {
            menu.Items.Add(Item("Modify...", async (_, _) => await _mainWindow.ModifySelected()));
        }
        // As TreeNodeContextMenu's editSpectrumFilterContextMenuItem: shown when the selection holds precursors
        if (_mainWindow.SelectedPaths.Any(path => document.FindNode(path) != null &&
                document.EnumeratePathsAtLevel(path, SrmDocument.Level.TransitionGroups).Any()))
        {
            menu.Items.Add(Item("Edit Spectrum Filter...", (_, _) => EditSpectrumFilterDlg.EditSpectrumFilter(_mainWindow)));
        }
        AddQuantitativeItems(menu, selected);
        if (selected.Count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Edit Note", (_, _) => _mainWindow.EditNote()));
        }
        AddResultsItems(menu, document);
        return menu;
    }

    /// <summary>The menu, built when it opens, for a control the tree's menu belongs to.</summary>
    public void Attach(Control control)
    {
        control.ContextMenu = new ContextMenu();
        control.ContextMenu.Opening += (_, _) =>
        {
            var built = Build();
            var items = built.Items.ToList();
            built.Items.Clear();
            control.ContextMenu.Items.Clear();
            foreach (var item in items)
                control.ContextMenu.Items.Add(item);
        };
    }

    /// <summary>
    /// As EditMenu.UpdateStandardTypeMenu: fills <paramref name="menu"/> with the standard types for the
    /// peptides selected now, each checked when all of them have it.
    /// </summary>
    public void FillStandardTypeMenu(MenuItem menu)
    {
        menu.Items.Clear();
        if (_mainWindow.Document is { } document)
            AddStandardTypeItems(menu, document, _tree.SelectedNodes);
    }

    // As TreeNodeContextMenu: Ratios To, for a choice of standards, and Replicates
    private void AddResultsItems(ContextMenu menu, SrmDocument document)
    {
        var settings = document.Settings;
        if (!settings.HasResults)
            return;
        menu.Items.Add(new Separator());
        var modifications = settings.PeptideSettings.Modifications;
        var standardTypes = modifications.RatioInternalStandardTypes;
        if (settings.HasGlobalStandardArea || standardTypes.Count > 1 && modifications.HasHeavyModifications)
        {
            var ratios = new MenuItem { Header = "Ratios To" };
            foreach (var standardType in standardTypes)
                ratios.Items.Add(RatioItem(standardType.Title, NormalizeOption.FromIsotopeLabelType(standardType)));
            if (settings.HasGlobalStandardArea)
                ratios.Items.Add(RatioItem("Global Standards", NormalizeOption.GLOBAL_STANDARDS));
            menu.Items.Add(ratios);
        }
        var replicates = new MenuItem { Header = "Replicates" };
        replicates.Items.Add(CheckedItem("Single", !_tree.ShowBestReplicate, () => _tree.ShowBestReplicate = false));
        replicates.Items.Add(CheckedItem("Best", _tree.ShowBestReplicate, () =>
        {
            _tree.ShowBestReplicate = true;
            // Make sure the best replicate of the current peptide is the one chosen
            var path = _tree.SelectedNodes.FirstOrDefault()?.Path;
            if (path?.Length > (int)SrmDocument.Level.Molecules &&
                document.FindNode(path.GetPathTo((int)SrmDocument.Level.Molecules)) is PeptideDocNode { BestResult: >= 0 } nodePep)
            {
                _mainWindow.SelectReplicate(nodePep.BestResult);
            }
        }));
        menu.Items.Add(replicates);
    }

    private MenuItem RatioItem(string header, NormalizeOption normalizeOption)
    {
        return CheckedItem(header, Equals(_tree.NormalizeOption, normalizeOption), () =>
        {
            Settings.Default.AreaNormalizeOption = normalizeOption;
            _tree.NormalizeOption = normalizeOption;
            _mainWindow.RefreshViews();
        });
    }

    private static MenuItem CheckedItem(string header, bool isChecked, Action choose)
    {
        var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, IsChecked = isChecked };
        item.Click += (_, _) => choose();
        return item;
    }

    // As TreeNodeContextMenu's expandSelectionContextMenuItem: how deep the selected nodes are shown
    private MenuItem ExpandSelectionMenu()
    {
        bool isProteomic = _mainWindow.ModeUI == SrmDocument.DOCUMENT_TYPE.proteomic;
        var menu = new MenuItem { Header = "Expand Selection" };
        menu.Items.Add(Item("None", (_, _) => _mainWindow.ExpandSelection(0)));
        menu.Items.Add(Item(isProteomic ? "Protein" : "Molecule List", (_, _) => _mainWindow.ExpandSelection(1)));
        menu.Items.Add(Item(isProteomic ? "Peptide" : "Molecule", (_, _) => _mainWindow.ExpandSelection(2)));
        menu.Items.Add(Item("Precursor", (_, _) => _mainWindow.ExpandSelection(3)));
        return menu;
    }

    // As setStandardTypeContextMenuItem_DropDownOpening: a check by the type all the selected peptides have
    private MenuItem StandardTypeMenu(SrmDocument document, IReadOnlyList<TargetNode> selected)
    {
        var menu = new MenuItem { Header = "Set Standard Type" };
        AddStandardTypeItems(menu, document, selected);
        return menu;
    }

    private void AddStandardTypeItems(MenuItem menu, SrmDocument document, IReadOnlyList<TargetNode> selected)
    {
        var peptides = selected.Select(node => node.DocNode).OfType<PeptideDocNode>().ToList();
        var selectedTypes = peptides.Select(peptide => peptide.GlobalStandardType).Distinct().ToList();
        var rtRegression = document.Settings.PeptideSettings.Prediction.RetentionTime;
        foreach (var (header, standardType) in new[]
                 {
                     ("None", (StandardType?)null),
                     ("Global Standard", StandardType.GLOBAL_STANDARD),
                     ("Surrogate Standard", StandardType.SURROGATE_STANDARD),
                     ("QC", StandardType.QC),
                     ("iRT", StandardType.IRT),
                 })
        {
            var item = Item(header, (_, _) => SetStandardType(standardType));
            if (standardType == StandardType.IRT)
            {
                item.IsVisible = rtRegression == null || rtRegression.Calculator is not RCalcIrt;
                item.IsEnabled = selectedTypes.Contains(StandardType.IRT);
            }
            else
            {
                item.IsEnabled = peptides.Count >= 1 && !selectedTypes.Contains(StandardType.IRT);
            }
            item.ToggleType = MenuItemToggleType.CheckBox;
            item.IsChecked = selectedTypes.Count == 1 && Equals(selectedTypes[0], standardType);
            menu.Items.Add(item);
        }
    }

    // As SkylineWindow.SetStandardType
    private void SetStandardType(StandardType? standardType)
    {
        if (_mainWindow.Document is not { } document)
            return;
        var paths = _tree.SelectedNodes.Select(node => node.Path).ToList();
        var peptides = paths.Select(document.FindNode).OfType<PeptideDocNode>().ToList();
        if (peptides.Count == 0)
            return;
        string description = standardType == null ? "Clear standard type" : $"Set standard type to {standardType}";
        var type = peptides.Count == 1 ? MessageType.set_standard_type : MessageType.set_standard_type_peptides;
        string changedPeptides = peptides.Count == 1 ? peptides[0].AuditLogText : peptides.Count.ToString(CultureInfo.CurrentCulture);
        _mainWindow.DocumentWindow.ModifyDocument(description, doc => doc.ChangeStandardType(standardType, paths),
            docPair => AuditLogEntry.DiffDocNodes(type, docPair, changedPeptides));
    }

    // As TreeNodeContextMenu: Quantitative, checked when the transitions selected are, for transitions that are all
    // one or the other; Mark Transitions Quantitative for a mix
    private void AddQuantitativeItems(ContextMenu menu, IReadOnlyList<TargetNode> selected)
    {
        var values = selected.SelectMany(node => Transitions(node.DocNode))
            .Select(transition => transition.ExplicitQuantitative).Distinct().ToList();
        if (values.Count == 2)
        {
            menu.Items.Add(Item("Mark Transitions Quantitative", (_, _) => MarkQuantitative(true)));
        }
        else if (values.Count == 1)
        {
            bool quantitative = values[0];
            var item = Item("Quantitative", (_, _) => MarkQuantitative(!quantitative));
            item.ToggleType = MenuItemToggleType.CheckBox;
            item.IsChecked = quantitative;
            item.IsVisible = !quantitative || selected.All(node => node.DocNode is TransitionDocNode);
            menu.Items.Add(item);
        }
    }

    private static IEnumerable<TransitionDocNode> Transitions(DocNode docNode)
    {
        return docNode switch
        {
            TransitionDocNode transition => new[] { transition },
            DocNodeParent parent => parent.Children.SelectMany(Transitions),
            _ => Enumerable.Empty<TransitionDocNode>(),
        };
    }

    /// <summary>As SkylineWindow.MarkQuantitative: every transition at or under the nodes selected, as one change.</summary>
    public void MarkQuantitative(bool quantitative)
    {
        if (_mainWindow.Document is not { } document)
            return;
        var paths = new HashSet<IdentityPath>();
        foreach (var path in _tree.SelectedNodes.Select(node => node.Path).OrderBy(path => path.Length))
        {
            bool hasAncestor = false;
            for (var parent = path.Parent; !parent.IsRoot && !hasAncestor; parent = parent.Parent)
                hasAncestor = paths.Contains(parent);
            if (!hasAncestor)
                paths.Add(path);
        }
        var original = document;
        foreach (var path in paths)
        {
            var node = document.FindNode(path);
            if (node == null)
                continue;
            var changed = ChangeQuantitative(node, quantitative);
            if (ReferenceEquals(node, changed))
                continue;
            if (!document.DeferSettingsChanges)
                document = document.BeginDeferSettingsChanges();
            document = (SrmDocument)document.ReplaceChild(path.Parent, changed);
        }
        if (document.DeferSettingsChanges)
            document = document.EndDeferSettingsChanges(original, null);
        _mainWindow.ModifyDocument(quantitative ? "Mark transitions quantitative" : "Mark transitions non-quantitative", document);
    }

    private static DocNode ChangeQuantitative(DocNode docNode, bool quantitative)
    {
        if (docNode is TransitionDocNode transition)
            return transition.ExplicitQuantitative == quantitative ? transition : transition.ChangeQuantitative(quantitative);
        if (docNode is not DocNodeParent parent)
            return docNode;
        return parent.ChangeChildrenChecked(parent.Children.Select(child => ChangeQuantitative(child, quantitative)).ToArray());
    }

    private static MenuItem Item(string header, EventHandler<RoutedEventArgs> click)
    {
        var item = new MenuItem { Header = header };
        item.Click += click;
        return item;
    }
}

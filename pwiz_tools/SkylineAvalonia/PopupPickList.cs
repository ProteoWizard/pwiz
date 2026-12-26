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
using Avalonia.Layout;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// The Pick Children pop-up of the Targets tree, as Skyline's PopupPickList, for a protein, a peptide or a precursor:
/// the children it could have, checked for the ones it has. The choices are those the settings allow, or all of them,
/// and those whose text has every word typed to find. Closing with OK gives the children left checked, shown or
/// not (see <see cref="PickedList"/>); Cancel gives null. A precursor's other isotope labels can be kept the same
/// as it (see <see cref="IsSynchSiblings"/>).
/// </summary>
internal sealed class PopupPickList : Window
{
    private readonly Func<bool, List<DocNode>> _getChoices;
    private readonly Func<DocNode, string> _getLabel;
    private readonly List<DocNode> _chosenAtStart;
    private List<PickListChoice> _choices = new();
    // The choices the list shows, in its order
    private List<PickListChoice> _shown = new();
    private bool _updating;
    private readonly CheckBox _selectAll = new() { Content = "Select All" };
    private readonly TextBox _find = new() { PlaceholderText = "Find", MinWidth = 90 };
    private readonly CheckBox _filter = new() { Content = "Filter" };
    private readonly CheckBox _autoManage = new();
    private readonly CheckedListBox _list = new() { Name = "pickListMulti" };
    private readonly CheckBox _synchronize = new() { Content = "Synchronize isotope label types", IsVisible = false, Margin = new Thickness(8, 4, 8, 0) };

    public PopupPickList(SrmSettings settings, PeptideGroupDocNode nodeProtein)
        : this(nodeProtein, "peptides", nameof(Settings.FilterPeptides), useFilter => GetChoices(settings, nodeProtein, useFilter),
            choice => PeptideDocNode.GetLabel((PeptideDocNode)choice, string.Empty))
    {
        // As PeptideGroupTreeNode.ShowAutoManageChildren
        _autoManage.IsVisible = !nodeProtein.IsPeptideList;
    }

    public PopupPickList(SrmSettings settings, PeptideDocNode nodePeptide)
        : this(nodePeptide, "precursors", nameof(Settings.FilterTransitionGroups), useFilter => GetChoices(settings, nodePeptide, useFilter),
            choice => GetPickLabel((TransitionGroupDocNode)choice))
    {
    }

    public PopupPickList(SrmSettings settings, PeptideDocNode nodePeptide, TransitionGroupDocNode nodeGroup)
        : this(nodeGroup, "transitions", nameof(Settings.FilterTransitions), useFilter => GetChoices(settings, nodePeptide, nodeGroup, useFilter),
            choice => TransitionDocNode.GetLabel((TransitionDocNode)choice, string.Empty))
    {
        _synchronize.IsVisible = !settings.PeptideSettings.Quantification.SimpleRatios &&
                                 nodePeptide.HasSiblingsToSynch(settings, nodeGroup, false);
        _synchronize.IsChecked = _synchronize.IsVisible && Settings.Default.SynchronizeIsotopeTypes &&
                                 !nodePeptide.HasSiblingsToSynch(settings, nodeGroup, true);
        WasSynchSiblings = IsSynchSiblings;
    }

    private PopupPickList(DocNodeParent parent, string childrenName, string filterSetting, Func<bool, List<DocNode>> getChoices, Func<DocNode, string> getLabel)
    {
        Title = "Pick Children";
        Width = 380;
        Height = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _getChoices = getChoices;
        _getLabel = getLabel;
        _chosenAtStart = parent.Children.ToList();

        // As PopupPickList: the filtered choices if the filter was last left on, unless they leave out a child the node has
        bool filter = (bool)Settings.Default[filterSetting];
        var choices = getChoices(filter);
        if (filter && !_chosenAtStart.All(chosen => choices.Any(choice => ReferenceEquals(choice, chosen))))
        {
            filter = false;
            choices = getChoices(false);
        }
        _filter.IsChecked = filter;
        SetChoices(choices);
        _list.SetItems(_list.Texts, _list.CheckedTexts.ToHashSet(), _list.Texts.FirstOrDefault());
        _autoManage.Content = "Auto-select filtered " + childrenName;
        _autoManage.IsChecked = parent.AutoManageChildren;

        _list.ItemCheckChanged += (_, _) => ItemCheckChanged();
        _find.TextChanged += (_, _) => ShowChoices();
        _filter.IsCheckedChanged += (_, _) =>
        {
            bool useFilter = _filter.IsChecked == true;
            Settings.Default[filterSetting] = useFilter;
            SetChoices(_getChoices(useFilter));
        };
        _selectAll.IsCheckedChanged += (_, _) => SelectAll();
        _autoManage.IsCheckedChanged += (_, _) => AutoManageChanged();

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var top = new DockPanel { Margin = new Thickness(8, 4), HorizontalSpacing = 8 };
        DockPanel.SetDock(_selectAll, PanelDock.Left);
        DockPanel.SetDock(_filter, PanelDock.Right);
        top.Children.Add(_selectAll);
        top.Children.Add(_filter);
        top.Children.Add(_find);
        _autoManage.Margin = new Thickness(8, 4, 8, 0);

        var panel = new DockPanel();
        DockPanel.SetDock(top, PanelDock.Top);
        DockPanel.SetDock(_autoManage, PanelDock.Bottom);
        panel.Children.Add(top);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        DockPanel.SetDock(_synchronize, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(_synchronize);
        panel.Children.Add(_autoManage);
        panel.Children.Add(_list);
        Content = panel;
    }

    /// <summary>Whether the pop-up picks the children of this node.</summary>
    public static bool CanPick(DocNode? node) => node is PeptideDocNode || node is TransitionGroupDocNode ||
        node is PeptideGroupDocNode { IsDecoy: false } group && (group.Id is FastaSequence || group.Children.Count > 0);

    /// <summary>Whether the precursors of the other isotope label types get the same transitions.</summary>
    public bool IsSynchSiblings => _synchronize.IsChecked == true;

    /// <summary>What <see cref="IsSynchSiblings"/> was when the pop-up opened.</summary>
    public bool WasSynchSiblings { get; }

    private static string GetPickLabel(TransitionGroupDocNode choice) =>
        TransitionGroupDocNode.GetLabel(choice.TransitionGroup, choice.PrecursorMz, string.Empty);

    private void OkDialog()
    {
        Close(new PickedList(_choices.Where(choice => choice.Chosen).Select(choice => choice.Node), _autoManage.IsChecked == true));
    }

    /// <summary>Something the node could have as a child, and whether the user picked it.</summary>
    private sealed class PickListChoice
    {
        public PickListChoice(DocNode node, string label, bool chosen)
        {
            Node = node;
            Label = label;
            Chosen = chosen;
        }

        public DocNode Node { get; }
        public string Label { get; }
        public bool Chosen { get; set; }
    }

    // The choices keep what the user picked of the ones there were before
    private void SetChoices(List<DocNode> choices)
    {
        var pickedLabels = _choices.Where(choice => choice.Chosen).Select(choice => choice.Label).ToHashSet();
        bool isFirst = _choices.Count == 0;
        _choices = choices.Select(node =>
        {
            string label = _getLabel(node);
            return new PickListChoice(node, label, isFirst ? _chosenAtStart.Any(chosen => ReferenceEquals(chosen, node)) : pickedLabels.Contains(label));
        }).ToList();
        ShowChoices();
    }

    private void ShowChoices()
    {
        var words = (_find.Text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _shown = _choices.Where(choice => words.All(word => choice.Label.Contains(word, StringComparison.CurrentCultureIgnoreCase))).ToList();
        UpdateChecks(() => _list.SetItems(_shown.Select(choice => choice.Label),
            _shown.Where(choice => choice.Chosen).Select(choice => choice.Label).ToHashSet(), _list.SelectedText));
    }

    // Changes the check boxes without taking it for a pick of the user's
    private void UpdateChecks(Action act)
    {
        _updating = true;
        try
        {
            act();
            _selectAll.IsChecked = _shown.All(choice => choice.Chosen);
        }
        finally
        {
            _updating = false;
        }
    }

    // As PopupPickList.SetItemChecked: a pick the user makes is no longer the one the settings make
    private void ItemCheckChanged()
    {
        if (_updating)
            return;
        var checkedIndices = _list.CheckedIndices.ToHashSet();
        for (int i = 0; i < _shown.Count; i++)
            _shown[i].Chosen = checkedIndices.Contains(i);
        UpdateChecks(() => _autoManage.IsChecked = false);
    }

    private void SelectAll()
    {
        if (_updating)
            return;
        foreach (var choice in _shown)
            choice.Chosen = _selectAll.IsChecked == true;
        UpdateChecks(() => _autoManage.IsChecked = false);
        ShowChoices();
    }

    // As PopupPickList.AutoManageChildren: the children the settings pick, and nothing else, picked again
    private void AutoManageChanged()
    {
        if (_updating || _autoManage.IsChecked != true)
            return;
        _find.Text = string.Empty;
        _filter.IsChecked = true;
        foreach (var choice in _choices)
            choice.Chosen = true;
        ShowChoices();
    }

    // As PeptideGroupTreeNode.GetChoices: the peptides the settings allow, each with the precursors they would give it,
    // and in place of each one the protein already has, that one
    private static List<DocNode> GetChoices(SrmSettings settings, PeptideGroupDocNode nodeProtein, bool useFilter)
    {
        IList<DocNode> choices = nodeProtein.GetPeptideNodes(settings, useFilter)
            .Select(nodePep => (DocNode)nodePep.ChangeSettings(settings, SrmSettingsDiff.ALL))
            .Where(nodePep => !useFilter || settings.TransitionSettings.Libraries.MinIonCount == 0 || ((PeptideDocNode)nodePep).Children.Count != 0)
            .ToList();
        if (settings.PeptideSettings.Libraries.RankId != null && !nodeProtein.IsPeptideList)
            choices = PeptideGroup.RankPeptides(choices, settings, useFilter);
        var merged = choices.ToList();
        MergeChosen(merged, nodeProtein.Children, useFilter, node => ((PeptideDocNode)node).Key, ComesAfter);
        return merged;
    }

    /// <summary>The peptides of a protein that the settings allow, those the document has among them.</summary>
    public static IEnumerable<PeptideDocNode> GetFilteredPeptides(SrmSettings settings, PeptideGroupDocNode nodeProtein) =>
        GetChoices(settings, nodeProtein, true).Cast<PeptideDocNode>();

    // As PeptideGroupTreeNode.GetPickInsertIndex: a peptide goes before the one that starts after it, and before the
    // same peptide with modifications of its own
    private static bool ComesAfter(DocNode choice, DocNode inserted)
    {
        var nodeChoice = (PeptideDocNode)choice;
        var nodeInserted = (PeptideDocNode)inserted;
        return nodeInserted.Peptide.Begin < nodeChoice.Peptide.Begin ||
               Equals(nodeInserted.Peptide, nodeChoice.Peptide) && nodeChoice.HasExplicitMods;
    }

    // As PeptideTreeNode.GetChoices: the precursors the settings allow, each with the transitions they would give
    // it, and in place of each one the peptide already has, that one
    private static List<DocNode> GetChoices(SrmSettings settings, PeptideDocNode nodePeptide, bool useFilter)
    {
        var mods = nodePeptide.ExplicitMods;
        var listChildrenNew = new List<DocNode>();
        foreach (var group in nodePeptide.GetTransitionGroups(settings, mods, useFilter))
        {
            // The maximum allowable precursor charge may be larger than it makes sense to show
            var charges = group.IsProteomic
                ? settings.TransitionSettings.Filter.PeptidePrecursorCharges
                : settings.TransitionSettings.Filter.SmallMoleculePrecursorAdducts;
            if (Math.Abs(group.PrecursorAdduct.AdductCharge) > TransitionGroup.MAX_PRECURSOR_CHARGE_PICK && !charges.Contains(group.PrecursorAdduct))
                continue;
            var transitions = nodePeptide.GetMatchingTransitions(group, settings, mods);
            var nodeChoice = new TransitionGroupDocNode(group, transitions).ChangeSettings(settings, nodePeptide, mods, SrmSettingsDiff.ALL);
            if (!useFilter || settings.TransitionSettings.Libraries.HasMinIonCount(nodeChoice))
                listChildrenNew.Add(nodeChoice);
        }
        var nodePep = (PeptideDocNode)nodePeptide.ChangeChildren(listChildrenNew);
        nodePep.ChangeSettings(settings, SrmSettingsDiff.PROPS);
        var choices = new List<DocNode>(nodePep.Children);
        MergeChosen(choices, nodePeptide.Children, useFilter, node => node.Id);
        return choices;
    }

    // As TransitionGroupTreeNode.GetChoices: the transitions the settings allow, merged with the ones the precursor
    // has before and after its results are brought up to date, so that peak boundaries set by hand are kept
    private static List<DocNode> GetChoices(SrmSettings settings, PeptideDocNode nodePeptide,
        TransitionGroupDocNode nodeGroup, bool useFilter)
    {
        var listChildrenNew = nodeGroup.GetPrecursorChoices(settings, nodePeptide.ExplicitMods, useFilter).ToList();
        MergeChosen(listChildrenNew, nodeGroup.Children, useFilter, node => ((TransitionDocNode)node).Key(nodeGroup));
        var nodeGroupNew = (TransitionGroupDocNode)nodeGroup.ChangeChildrenChecked(listChildrenNew);
        var diff = new SrmSettingsDiff(settings, true);
        nodeGroupNew = nodeGroupNew.UpdateResults(settings, diff, nodePeptide, nodeGroup);
        var nodePep = (PeptideDocNode)nodePeptide.ReplaceChild(nodeGroupNew);
        nodePep = nodePep.ChangeSettings(settings, new SrmSettingsDiff(diff, SrmSettingsDiff.PROPS));
        var id = nodeGroupNew.Id;
        if (nodePep.Children.FirstOrDefault(node => ReferenceEquals(node.Id, id)) is TransitionGroupDocNode updated)
            nodeGroupNew = updated;
        var choices = new List<DocNode>(nodeGroupNew.Children);
        MergeChosen(choices, nodeGroup.Children, useFilter, node => ((TransitionDocNode)node).Key(nodeGroupNew));
        return choices;
    }

    // As SrmTreeNode.MergeChosen: a choice the node already has, by its identity or else its key, is that child, and
    // unless the choices are filtered, a child that is none of the choices goes after the choice before it, and after
    // the choices up to the first that comes after it
    private static void MergeChosen<TKey>(IList<DocNode> choices, IList<DocNode> listChosen, bool useFilter,
        Func<DocNode, TKey> keySelector, Func<DocNode, DocNode, bool>? comesAfter = null)
    {
        var locations = new int[listChosen.Count];
        for (int iChosen = 0; iChosen < listChosen.Count; iChosen++)
        {
            var chosen = listChosen[iChosen];
            int i = choices.ToList().FindIndex(choice => choice.Id.GlobalIndex == chosen.Id.GlobalIndex);
            if (i < 0)
                i = choices.ToList().FindIndex(choice => Equals(keySelector(choice), keySelector(chosen)));
            if (i >= 0)
                choices[i] = chosen;
            locations[iChosen] = i;
        }
        if (useFilter)
            return;
        int iInsert = 0;
        for (int iChosen = 0; iChosen < listChosen.Count; iChosen++)
        {
            if (locations[iChosen] >= 0)
            {
                iInsert = choices.IndexOf(listChosen[iChosen]) + 1;
                continue;
            }
            while (comesAfter != null && iInsert < choices.Count && !listChosen.Contains(choices[iInsert]) && !comesAfter(choices[iInsert], listChosen[iChosen]))
                iInsert++;
            choices.Insert(iInsert++, listChosen[iChosen]);
        }
    }

    /// <summary>The children picked, and whether the settings manage them from now on.</summary>
    public sealed class PickedList : IPickedList
    {
        public PickedList(IEnumerable<DocNode> chosen, bool autoManageChildren)
        {
            Chosen = chosen;
            AutoManageChildren = autoManageChildren;
        }

        public IEnumerable<DocNode> Chosen { get; }
        public bool AutoManageChildren { get; }
    }
}

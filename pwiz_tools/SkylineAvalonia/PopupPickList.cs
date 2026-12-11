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
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// The Pick Children pop-up of the Targets tree, as Skyline's PopupPickList, for a peptide: the precursors it
/// could have, checked for the ones it has. Closing with OK gives the precursors left checked (see
/// <see cref="PickedList"/>); Cancel gives null. Only a peptide's children are picked here; Skyline also picks a
/// protein's peptides and a precursor's transitions, and has a filter toggle and Select All.
/// </summary>
internal sealed class PopupPickList : Window
{
    private readonly IReadOnlyList<DocNode> _choices;
    private readonly IReadOnlyList<string> _labels;
    private readonly CheckedListBox _list = new() { Name = "pickListMulti" };
    private bool _autoManageChildren;

    public PopupPickList(SrmSettings settings, PeptideDocNode nodePeptide)
    {
        Title = "Pick Children";
        Width = 320;
        Height = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var chosenAtStart = nodePeptide.Children.ToList();
        // As PopupPickList: the filtered choices, unless they leave out a child the peptide has
        var choices = GetChoices(settings, nodePeptide, true);
        if (chosenAtStart.Any(chosen => !choices.Any(choice => ReferenceEquals(choice, chosen))))
            choices = GetChoices(settings, nodePeptide, false);
        _choices = choices;
        _labels = choices.Select(choice => GetPickLabel((TransitionGroupDocNode)choice)).ToList();
        _autoManageChildren = nodePeptide.AutoManageChildren;
        var checkedLabels = new HashSet<string>(Enumerable.Range(0, choices.Count)
            .Where(i => chosenAtStart.Any(chosen => ReferenceEquals(chosen, choices[i]))).Select(i => _labels[i]));
        _list.SetItems(_labels, checkedLabels, _labels.FirstOrDefault());
        // As PopupPickList.SetItemChecked: a pick the user makes is no longer the one the settings make
        _list.ItemCheckChanged += (_, _) => _autoManageChildren = false;

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(_list);
        Content = panel;
    }

    /// <summary>Whether the pop-up picks the children of this node.</summary>
    public static bool CanPick(DocNode? node) => node is PeptideDocNode;

    private static string GetPickLabel(TransitionGroupDocNode choice) =>
        TransitionGroupDocNode.GetLabel(choice.TransitionGroup, choice.PrecursorMz, string.Empty);

    private void OkDialog()
    {
        var checkedLabels = _list.CheckedTexts.ToHashSet();
        var picked = Enumerable.Range(0, _choices.Count).Where(i => checkedLabels.Contains(_labels[i])).Select(i => _choices[i]).ToList();
        Close(new PickedList(picked, _autoManageChildren));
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
        MergeChosen(choices, nodePeptide.Children, useFilter);
        return choices;
    }

    // As SrmTreeNode.MergeChosen: a choice the node already has is that child, and unless the choices are filtered,
    // a child that is none of the choices goes after the choice before it
    private static void MergeChosen(IList<DocNode> choices, IList<DocNode> listChosen, bool useFilter)
    {
        var locations = new int[listChosen.Count];
        for (int iChosen = 0; iChosen < listChosen.Count; iChosen++)
        {
            var chosen = listChosen[iChosen];
            int i = choices.ToList().FindIndex(choice => choice.Id.GlobalIndex == chosen.Id.GlobalIndex);
            if (i < 0)
                i = choices.ToList().FindIndex(choice => Equals(choice.Id, chosen.Id));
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
                iInsert = choices.IndexOf(listChosen[iChosen]) + 1;
            else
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

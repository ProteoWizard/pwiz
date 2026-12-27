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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Crosslinking;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.SettingsUI;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Chooses a peptide's modifications one amino acid at a time, as Skyline's EditPepModsDlg (Edit Modifications):
/// a row for each amino acid, with a combo box of the structural modifications that apply to it and one for each
/// isotope label type of the document, in reading order by amino acid. Choosing a crosslinker edits the peptides linked
/// to this one. Closing with OK gives the peptide's explicit modifications, null for the document's own; Cancel gives
/// <see cref="Cancelled"/>.
/// </summary>
internal sealed class EditPepModsDlg : Window
{
    private const string ADD_ITEM = "<Add...>", EDIT_CURRENT_ITEM = "<Edit current...>", EDIT_LIST_ITEM = "<Edit list...>";

    /// <summary>The result of Cancel, told apart from OK with no explicit modifications (null).</summary>
    public static readonly object Cancelled = new();

    private readonly SrmSettings _settings;
    private readonly PeptideDocNode _nodePeptide;
    private readonly List<IsotopeLabelType> _heavyLabelTypes;
    // The combo boxes of each label type, light first, one for each amino acid
    private readonly Dictionary<IsotopeLabelType, List<ComboBox>> _combos = new();
    // The button beside each amino acid that edits the crosslink there
    private readonly List<Button> _crosslinkButtons = new();
    // The choice before the one being made, which <Add...> goes back to
    private readonly Dictionary<ComboBox, string> _lastChoice = new();
    private readonly CheckBox _createCopy = new() { Name = "cbCreateCopy", Content = "Create copy" };
    // Whether this is the peptide itself, rather than one linked to it, whose crosslinks belong to the peptide
    private readonly bool _isMainPeptide;
    // The peptide's modifications, with the crosslinks as they have been edited
    private ExplicitMods? _explicitMods;
    private bool _updating;

    public EditPepModsDlg(SrmSettings settings, PeptideDocNode nodePeptide, bool isMainPeptide = true)
    {
        _isMainPeptide = isMainPeptide;
        _explicitMods = nodePeptide.ExplicitMods;
        _settings = settings;
        _nodePeptide = nodePeptide;
        _heavyLabelTypes = settings.PeptideSettings.Modifications.GetHeavyModifications().Select(mods => mods.LabelType).ToList();
        Title = "Edit Modifications";
        Width = 330 + 170 * _heavyLabelTypes.Count;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var labelTypes = new[] { IsotopeLabelType.light }.Concat(_heavyLabelTypes).ToList();
        var grid = new Grid { Margin = new Thickness(12), ColumnSpacing = 6, RowSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        foreach (var _ in labelTypes)
            grid.ColumnDefinitions.Add(new ColumnDefinition(160, GridUnitType.Pixel));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int col = 0; col < labelTypes.Count; col++)
        {
            var heading = new TextBlock { Text = col == 0 ? "Structural:" : GetIsotopeLabelText(labelTypes[col]) };
            Grid.SetColumn(heading, col + 1);
            grid.Children.Add(heading);
        }

        string sequence = nodePeptide.Peptide.Target.Sequence;
        foreach (var labelType in labelTypes)
            _combos[labelType] = new List<ComboBox>();
        for (int i = 0; i < sequence.Length; i++)
        {
            int row = i + 1;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var aa = new TextBlock { Text = sequence[i].ToString(CultureInfo.InvariantCulture), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(aa, row);
            grid.Children.Add(aa);
            for (int col = 0; col < labelTypes.Count; col++)
            {
                var labelType = labelTypes[col];
                var combo = new ComboBox
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                Grid.SetRow(combo, row);
                Grid.SetColumn(combo, col + 1);
                grid.Children.Add(combo);
                _combos[labelType].Add(combo);
                int indexAA = i;
                UpdateComboItems(labelType, indexAA, InitialChoice(labelType, indexAA));
                combo.SelectionChanged += (_, _) => ModificationChosen(labelType, indexAA);
            }
            int indexCrosslink = i;
            var editCrosslink = new Button { Name = "btnEditLink" + row, Content = "Link...", IsEnabled = isMainPeptide };
            editCrosslink.Click += (_, _) => _ = EditLinkedPeptides(FindCrosslink(indexCrosslink)?.Crosslinker, indexCrosslink);
            Grid.SetRow(editCrosslink, row);
            Grid.SetColumn(editCrosslink, labelTypes.Count + 1);
            grid.Children.Add(editCrosslink);
            _crosslinkButtons.Add(editCrosslink);
        }

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => _ = OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(Cancelled);
        var reset = new Button { Name = "btnReset", Content = "Reset", MinWidth = 80 };
        reset.Click += (_, _) => ResetMods();
        _createCopy.IsVisible = isMainPeptide;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(_createCopy);
        buttons.Children.Add(reset);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(new ScrollViewer { Content = grid });
        Content = panel;
        UpdateCrosslinkButtons();
    }

    /// <summary>Whether the modifications are for a copy of the peptide, which stays as it is.</summary>
    public bool IsCreateCopy => _createCopy.IsChecked == true;

    // As EditPepModsDlg.GetIsotopeLabelText
    private static string GetIsotopeLabelText(IsotopeLabelType labelType) =>
        string.Format(CultureInfo.CurrentCulture, "Isotope {0}:", labelType);

    private static SettingsList<StaticMod> GetSettingsModsList(IsotopeLabelType labelType) =>
        labelType.IsLight ? Settings.Default.StaticModList : Settings.Default.HeavyModList;

    // As EditPepModsDlg.UpdateComboItems: the peptide's explicit modification on the amino acid, else the document's
    // own modification that applies to it
    private string InitialChoice(IsotopeLabelType labelType, int indexAA)
    {
        var explicitMods = _explicitMods;
        var listExplicitMods = explicitMods?.GetModifications(labelType);
        bool selectEither = labelType.IsLight && explicitMods != null && explicitMods.IsVariableStaticMods;
        string? explicitName = listExplicitMods?.FirstOrDefault(mod => mod.IndexAA == indexAA)?.Modification.Name;
        if (labelType.IsLight)
            explicitName ??= FindCrosslink(indexAA)?.Crosslinker.Name;
        if (explicitName != null)
            return explicitName;
        if (listExplicitMods != null && !selectEither)
            return string.Empty;
        var listDocMods = labelType.IsLight
            ? _settings.PeptideSettings.Modifications.StaticModifications
            : _settings.PeptideSettings.Modifications.GetModifications(labelType);
        string seq = _nodePeptide.Peptide.Target.Sequence;
        return ApplicableMods(labelType, indexAA).Where(mod => !mod.IsCrosslinker)
            .LastOrDefault(mod => listDocMods != null && listDocMods.Any(modDoc => !modDoc.IsExplicit && Equals(modDoc.Name, mod.Name)) &&
                                  mod.IsApplicableMod(seq, indexAA))?.Name ?? string.Empty;
    }

    private IEnumerable<StaticMod> ApplicableMods(IsotopeLabelType labelType, int indexAA)
    {
        string seq = _nodePeptide.Peptide.Target.Sequence;
        return GetSettingsModsList(labelType).Where(mod => mod.IsApplicableMod(seq, indexAA) || mod.IsApplicableCrosslink(seq, indexAA));
    }

    private void UpdateComboItems(IsotopeLabelType labelType, int indexAA, string selected)
    {
        var combo = _combos[labelType][indexAA];
        var items = new List<string> { string.Empty };
        items.AddRange(ApplicableMods(labelType, indexAA).Select(mod => mod.Name));
        if (_isMainPeptide)
            items.AddRange(new[] { ADD_ITEM, EDIT_CURRENT_ITEM, EDIT_LIST_ITEM });
        _updating = true;
        combo.ItemsSource = items;
        combo.SelectedItem = items.Contains(selected) ? selected : string.Empty;
        _updating = false;
        combo.IsEnabled = _isMainPeptide || !labelType.IsLight || FindCrosslink(indexAA) == null;
        _lastChoice[combo] = (string)combo.SelectedItem!;
    }

    // Every combo box of a label type as the peptide's modifications now are
    private void UpdateComboBoxes(IsotopeLabelType labelType)
    {
        for (int i = 0; i < _combos[labelType].Count; i++)
            UpdateComboItems(labelType, i, InitialChoice(labelType, i));
        UpdateCrosslinkButtons();
    }

    // As EditPepModsDlg.ResetMods: the modifications the document gives the peptide, and its variable ones
    private void ResetMods()
    {
        var explicitMods = _nodePeptide.ExplicitMods;
        _explicitMods = !_nodePeptide.HasVariableMods
            ? null
            : explicitMods.HasHeavyModifications
                ? new ExplicitMods(_nodePeptide.Peptide, explicitMods.StaticModifications, Array.Empty<TypedExplicitModifications>(), true)
                : explicitMods;
        foreach (var labelType in _combos.Keys)
            UpdateComboBoxes(labelType);
    }

    private void SelectItem(ComboBox combo, string item)
    {
        _updating = true;
        combo.SelectedItem = item;
        _updating = false;
    }

    // <Add...> and the others like it go back to the choice before them, and then to what they change it to
    private void ModificationChosen(IsotopeLabelType labelType, int indexAA)
    {
        var combo = _combos[labelType][indexAA];
        if (_updating || combo.SelectedItem is not string chosen)
            return;
        if (chosen is ADD_ITEM or EDIT_CURRENT_ITEM or EDIT_LIST_ITEM)
        {
            SelectItem(combo, _lastChoice[combo]);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = chosen switch
            {
                ADD_ITEM => AddModification(labelType, indexAA),
                EDIT_CURRENT_ITEM => EditModification(labelType, indexAA),
                _ => EditModificationList(labelType, indexAA)
            });
            return;
        }
        if (labelType.IsLight)
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = CheckCrosslink(indexAA, chosen));
        else
            _lastChoice[combo] = chosen;
    }

    // The amino acid keeps the choice before one whose crosslink was cancelled
    private async Task CheckCrosslink(int indexAA, string chosen)
    {
        var combo = _combos[IsotopeLabelType.light][indexAA];
        Settings.Default.StaticModList.TryGetValue(chosen, out var mod);
        if (await EnsureCrosslink(mod, indexAA))
            _lastChoice[combo] = combo.SelectedItem as string ?? string.Empty;
        else
            SelectItem(combo, _lastChoice[combo]);
        UpdateCrosslinkButtons();
    }

    private CrosslinkStructure CrosslinkStructure => _explicitMods?.CrosslinkStructure ?? CrosslinkStructure.EMPTY;

    private Crosslink? FindCrosslink(int indexAA) =>
        CrosslinkStructure.Crosslinks.FirstOrDefault(crosslink => crosslink.Sites.Contains(new CrosslinkSite(0, indexAA)));

    // As EditPepModsDlg.UpdateEditLinkButton
    private void UpdateCrosslinkButtons()
    {
        for (int i = 0; i < _crosslinkButtons.Count; i++)
        {
            var crosslink = FindCrosslink(i);
            _crosslinkButtons[i].IsVisible = crosslink != null;
            if (crosslink != null)
                ToolTip.SetTip(_crosslinkButtons[i], DescribeCrosslink(crosslink, i));
        }
    }

    private string DescribeCrosslink(Crosslink crosslink, int indexAA)
    {
        var otherSites = crosslink.Sites.Where(site => site.PeptideIndex != 0 || site.AaIndex != indexAA).ToList();
        if (otherSites.Count == 0)
            return string.Format(CultureInfo.CurrentCulture, "Invalid crosslink: {0}", crosslink);
        var site = otherSites[0];
        var peptide = site.PeptideIndex == 0 ? _nodePeptide.Peptide : CrosslinkStructure.LinkedPeptides[site.PeptideIndex - 1];
        return string.Format(CultureInfo.CurrentCulture, site.PeptideIndex == 0 ? "Looplink: {1} [{2}]" : "Crosslink to {0}: {1} [{2}]",
            peptide.Sequence, peptide.Sequence[site.AaIndex], site.AaIndex + 1);
    }

    /// <summary>
    /// As EditPepModsDlg.EnsureLinkedPeptide: a crosslinker chosen for an amino acid has a crosslink there, which the user
    /// edits, and anything else chosen removes the one there. False when the user cancels.
    /// </summary>
    private async Task<bool> EnsureCrosslink(StaticMod? mod, int indexAA)
    {
        if (mod?.CrosslinkerSettings == null)
        {
            var newStructure = CrosslinkStructure.RemoveCrosslinksAtSite(new CrosslinkSite(0, indexAA));
            if (Equals(newStructure, CrosslinkStructure))
                return true;
            if (!newStructure.IsConnected())
            {
                var result = await MultiButtonMsgDlg.ShowYesNoCancel(this,
                    "Removing the crosslink on this amino acid will result in a crosslinked peptide no longer being connected. Would you like to edit the crosslinks now or discard the disconnected peptides?",
                    "&Edit Crosslinks", "&Discard");
                if (result == MessageResult.Yes)
                {
                    await EditLinkedPeptides(null, null);
                    return true;
                }
                if (result != MessageResult.No)
                    return false;
                newStructure = newStructure.RemoveDisconnectedPeptides();
            }
            _explicitMods = GetCurrentExplicitMods()!.ChangeCrosslinkStructure(newStructure);
            UpdateComboBoxes(IsotopeLabelType.light);
            return true;
        }
        if (FindCrosslink(indexAA)?.Crosslinker.Name != mod.Name)
            await EditLinkedPeptides(mod, indexAA);
        return FindCrosslink(indexAA)?.Crosslinker.Name == mod.Name;
    }

    private async Task EditLinkedPeptides(StaticMod? crosslinker, int? indexAA)
    {
        var dlg = new EditLinkedPeptidesDlg(_settings, new PeptideStructure(_nodePeptide.Peptide, GetCurrentExplicitMods()));
        if (indexAA.HasValue)
            dlg.SelectCrosslink(crosslinker, indexAA.Value);
        if (await dlg.ShowDialog<ExplicitMods?>(this) is not { } explicitMods)
            return;
        _explicitMods = explicitMods;
        UpdateComboBoxes(IsotopeLabelType.light);
    }

    private async Task OkDialog()
    {
        var explicitMods = GetCurrentExplicitMods();
        if (explicitMods != null && !explicitMods.CrosslinkStructure.IsConnected())
        {
            await MessageDlg.Show(this, "One or more of the crosslinked peptides are no longer attached to this peptide.");
            await EditLinkedPeptides(null, null);
            return;
        }
        Close(explicitMods);
    }

    private async Task AddModification(IsotopeLabelType labelType, int indexAA)
    {
        var list = GetSettingsModsList(labelType);
        if (await new EditStaticModDlg(null, list.ToList(), !labelType.IsLight).ShowDialog<StaticMod?>(this) is { } modNew)
            await ChangeList(labelType, indexAA, modNew.Name, items => items.Add(modNew));
    }

    private async Task EditModification(IsotopeLabelType labelType, int indexAA)
    {
        var list = GetSettingsModsList(labelType);
        if (!list.TryGetValue(_lastChoice[_combos[labelType][indexAA]], out var mod))
            return;
        if (await new EditStaticModDlg(mod, list.ToList(), !labelType.IsLight).ShowDialog<StaticMod?>(this) is { } modNew)
            await ChangeList(labelType, indexAA, modNew.Name, items => items[items.IndexOf(mod)] = modNew);
    }

    private async Task EditModificationList(IsotopeLabelType labelType, int indexAA)
    {
        var list = GetSettingsModsList(labelType);
        var dlg = new EditListDlg<SettingsListBase<StaticMod>, StaticMod>(list)
        {
            ItemEditor = (owner, mod, existing) => new EditStaticModDlg(mod, existing, !labelType.IsLight).ShowDialog<StaticMod?>(owner),
            CopyItemFunc = mod => (StaticMod)mod.ChangeName(string.Empty)
        };
        if (await dlg.ShowDialog<IReadOnlyList<StaticMod>?>(this) is not { } listNew)
            return;
        await ChangeList(labelType, indexAA, _lastChoice[_combos[labelType][indexAA]], items =>
        {
            items.Clear();
            items.AddRange(listNew);
        });
    }

    // As EditPepModsDlg.LoadLists: every combo box of the label type offers the modifications of the changed list which
    // apply, and one chooses the modification of the change
    private async Task ChangeList(IsotopeLabelType labelType, int indexAA, string chosen, Action<List<StaticMod>> changeItems)
    {
        var listChanged = GetSettingsModsList(labelType).ChangeItemsWith(items =>
        {
            var changed = items.ToList();
            changeItems(changed);
            items.Clear();
            items.AddRange(changed);
        });
        if (labelType.IsLight)
            Settings.Default.StaticModList = (StaticModList)listChanged;
        else
            Settings.Default.HeavyModList = (HeavyModList)listChanged;
        var combos = _combos[labelType];
        string last = _lastChoice[combos[indexAA]];
        for (int i = 0; i < combos.Count; i++)
            UpdateComboItems(labelType, i, i == indexAA ? chosen : _lastChoice[combos[i]]);
        if (!labelType.IsLight || chosen == last)
            return;
        _lastChoice[combos[indexAA]] = last;
        await CheckCrosslink(indexAA, chosen);
    }

    private static IList<ExplicitMod> GetExplicitMods(IList<ComboBox> combos, SettingsList<StaticMod> listSettingsMods)
    {
        var listMods = new List<ExplicitMod>();
        for (int i = 0; i < combos.Count; i++)
        {
            if (combos[i].SelectedItem is string modName && !string.IsNullOrEmpty(modName) &&
                listSettingsMods.TryGetValue(modName, out var settingsMod))
            {
                listMods.Add(new ExplicitMod(i, settingsMod));
            }
        }
        return listMods.ToArray();
    }

    // As EditPepModsDlg.GetCurrentExplicitMods
    private ExplicitMods? GetCurrentExplicitMods()
    {
        var peptide = _nodePeptide.Peptide;
        var explicitModsCurrent = _nodePeptide.ExplicitMods;
        var crosslinkStructure = CrosslinkStructure;
        var modsDoc = _settings.PeptideSettings.Modifications;
        var staticList = Settings.Default.StaticModList;
        var heavyList = Settings.Default.HeavyModList;
        var implicitMods = new ExplicitMods(_nodePeptide, modsDoc.StaticModifications, staticList,
            modsDoc.GetHeavyModifications(), heavyList);

        TypedExplicitModifications? staticTypedMods = null;
        bool isVariableStaticMods = false;
        IList<ExplicitMod>? staticMods = GetExplicitMods(_combos[IsotopeLabelType.light], staticList)
            .Where(mod => mod.Modification.CrosslinkerSettings == null).ToList();
        if (ArrayUtil.EqualsDeep(staticMods, implicitMods.StaticModifications) && !crosslinkStructure.HasCrosslinks)
        {
            if (!_nodePeptide.HasVariableMods)
                staticMods = null;
            else
            {
                staticMods = explicitModsCurrent!.StaticModifications;
                isVariableStaticMods = true;
            }
        }
        else if (explicitModsCurrent != null && ArrayUtil.EqualsDeep(staticMods, explicitModsCurrent.StaticModifications))
        {
            staticMods = explicitModsCurrent.StaticModifications;
        }
        if (staticMods != null)
            staticTypedMods = new TypedExplicitModifications(peptide, IsotopeLabelType.light, staticMods);

        var listHeavyTypedMods = new List<TypedExplicitModifications>();
        foreach (var labelType in _heavyLabelTypes)
        {
            var heavyMods = GetExplicitMods(_combos[labelType], heavyList);
            if (ArrayUtil.EqualsDeep(heavyMods, implicitMods.GetModifications(labelType)))
                continue;
            var heavyTypedMods = new TypedExplicitModifications(peptide, labelType, heavyMods);
            listHeavyTypedMods.Add(heavyTypedMods.AddModMasses(staticTypedMods));
        }

        ExplicitMods? explicitMods = null;
        if (staticMods != null || listHeavyTypedMods.Count > 0 || !crosslinkStructure.IsEmpty)
        {
            explicitMods = new ExplicitMods(peptide, staticMods, listHeavyTypedMods, isVariableStaticMods)
                .ChangeCrosslinkStructure(crosslinkStructure);
        }
        return Equals(explicitMods, explicitModsCurrent) ? explicitModsCurrent : explicitMods;
    }
}

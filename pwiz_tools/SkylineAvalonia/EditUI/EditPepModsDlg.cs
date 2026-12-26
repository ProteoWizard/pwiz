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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Crosslinking;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.SettingsUI;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Chooses a peptide's modifications one amino acid at a time, as Skyline's EditPepModsDlg (Edit Modifications):
/// a row for each amino acid, with a combo box of the structural modifications that apply to it and one for each
/// isotope label type of the document, in reading order by amino acid. &lt;Add...&gt; defines a new modification.
/// Closing with OK gives the peptide's explicit modifications, null for the document's own; Cancel gives
/// <see cref="Cancelled"/>. Crosslinks, Create copy, Reset and &lt;Edit current...&gt;/&lt;Edit list...&gt; are
/// not here; a crosslinked peptide keeps its crosslinks.
/// </summary>
internal sealed class EditPepModsDlg : Window
{
    private const string ADD_ITEM = "<Add...>";

    /// <summary>The result of Cancel, told apart from OK with no explicit modifications (null).</summary>
    public static readonly object Cancelled = new();

    private readonly SrmSettings _settings;
    private readonly PeptideDocNode _nodePeptide;
    private readonly List<IsotopeLabelType> _heavyLabelTypes;
    // The combo boxes of each label type, light first, one for each amino acid
    private readonly Dictionary<IsotopeLabelType, List<ComboBox>> _combos = new();
    // The choice before the one being made, which <Add...> goes back to
    private readonly Dictionary<ComboBox, string> _lastChoice = new();

    public EditPepModsDlg(SrmSettings settings, PeptideDocNode nodePeptide)
    {
        _settings = settings;
        _nodePeptide = nodePeptide;
        _heavyLabelTypes = settings.PeptideSettings.Modifications.GetHeavyModifications().Select(mods => mods.LabelType).ToList();
        Title = "Edit Modifications";
        Width = 220 + 170 * _heavyLabelTypes.Count;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var labelTypes = new[] { IsotopeLabelType.light }.Concat(_heavyLabelTypes).ToList();
        var grid = new Grid { Margin = new Thickness(12), ColumnSpacing = 6, RowSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        foreach (var _ in labelTypes)
            grid.ColumnDefinitions.Add(new ColumnDefinition(160, GridUnitType.Pixel));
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
        }

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => Close(GetCurrentExplicitMods());
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(Cancelled);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(new ScrollViewer { Content = grid });
        Content = panel;
    }

    // As EditPepModsDlg.GetIsotopeLabelText
    private static string GetIsotopeLabelText(IsotopeLabelType labelType) =>
        string.Format(CultureInfo.CurrentCulture, "Isotope {0}:", labelType);

    private static SettingsList<StaticMod> GetSettingsModsList(IsotopeLabelType labelType) =>
        labelType.IsLight ? Settings.Default.StaticModList : Settings.Default.HeavyModList;

    // As EditPepModsDlg.UpdateComboItems: the peptide's explicit modification on the amino acid, else the document's
    // own modification that applies to it
    private string InitialChoice(IsotopeLabelType labelType, int indexAA)
    {
        var explicitMods = _nodePeptide.ExplicitMods;
        var listExplicitMods = explicitMods?.GetModifications(labelType);
        bool selectEither = labelType.IsLight && explicitMods != null && explicitMods.IsVariableStaticMods;
        string? explicitName = listExplicitMods?.FirstOrDefault(mod => mod.IndexAA == indexAA)?.Modification.Name;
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
        items.Add(ADD_ITEM);
        combo.ItemsSource = items;
        combo.SelectedItem = items.Contains(selected) ? selected : string.Empty;
        _lastChoice[combo] = (string)combo.SelectedItem!;
    }

    // <Add...> goes back to the choice before it and defines a new modification, which it then chooses
    private void ModificationChosen(IsotopeLabelType labelType, int indexAA)
    {
        var combo = _combos[labelType][indexAA];
        if (combo.SelectedItem is not string chosen)
            return;
        if (chosen != ADD_ITEM)
        {
            _lastChoice[combo] = chosen;
            return;
        }
        combo.SelectedItem = _lastChoice[combo];
        Avalonia.Threading.Dispatcher.UIThread.Post(() => AddModification(labelType, indexAA));
    }

    private void AddModification(IsotopeLabelType labelType, int indexAA)
    {
        var list = GetSettingsModsList(labelType);
        new EditStaticModDlg(null, list.ToList(), !labelType.IsLight).ShowDialog<StaticMod?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } modNew)
                return;
            var listChanged = list.ChangeItemsWith(items => items.Add(modNew));
            if (labelType.IsLight)
                Settings.Default.StaticModList = (StaticModList)listChanged;
            else
                Settings.Default.HeavyModList = (HeavyModList)listChanged;
            // As EditPepModsDlg.LoadLists: every combo box of the label type offers the new modification where it
            // applies, and this one chooses it
            var combos = _combos[labelType];
            for (int i = 0; i < combos.Count; i++)
                UpdateComboItems(labelType, i, i == indexAA ? modNew.Name : _lastChoice[combos[i]]);
        }, TaskScheduler.FromCurrentSynchronizationContext());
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

    // As EditPepModsDlg.GetCurrentExplicitMods, keeping the peptide's crosslinks
    private ExplicitMods? GetCurrentExplicitMods()
    {
        var peptide = _nodePeptide.Peptide;
        var explicitModsCurrent = _nodePeptide.ExplicitMods;
        var crosslinkStructure = explicitModsCurrent?.CrosslinkStructure ?? CrosslinkStructure.EMPTY;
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

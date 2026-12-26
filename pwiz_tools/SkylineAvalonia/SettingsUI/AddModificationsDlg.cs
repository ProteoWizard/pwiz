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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// As Skyline's AddModificationsDlg (Add Modifications): the modifications a library has which the document and the
/// user's settings lack, to choose which of them to interpret the library with or to add to the document, and the
/// modified amino acids which match no modification known. Closes with true for OK.
/// </summary>
internal sealed class AddModificationsDlg : Window
{
    private const int MIN_ITEMS_TO_SELECT_ALL = 4;

    private readonly CheckedListBox _matched = new() { MinHeight = 80 };
    private readonly CheckBox _selectAll = new() { Content = "Select / deselect _all" };
    private readonly ListBox _unmatched = new() { MinHeight = 60 };
    private readonly Grid _lists = new() { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,*") };

    public AddModificationsDlg(LibraryModificationMatches modificationMatches)
    {
        ModificationMatches = modificationMatches;
        Title = "Add Modifications";
        Width = 420;
        Height = 380;
        MinWidth = 340;
        MinHeight = 280;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _selectAll.IsCheckedChanged += (_, _) => _matched.SetCheckedTexts(_selectAll.IsChecked == true ? _matched.Texts.ToHashSet() : new HashSet<string>());

        AddRow(0, new TextBlock
        {
            Text = "This library appears to contain the modifications listed below. Please select the ones you wish to use with the library:",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4),
        });
        AddRow(1, _matched);
        AddRow(2, _selectAll);
        AddRow(3, new TextBlock { Text = "The following modifications could not be interpreted:", Margin = new Thickness(0, 8, 0, 4) });
        AddRow(4, _unmatched);

        var addSelected = new MenuItem { Header = "Add s_elected modifications" };
        addSelected.Click += (_, _) => AddSelectedModifications();
        var addStructural = new MenuItem { Header = "Add _structural modification..." };
        addStructural.Click += (_, _) => _ = AddNewModification(false);
        var addHeavy = new MenuItem { Header = "Add _heavy modification..." };
        addHeavy.Click += (_, _) => _ = AddNewModification(true);
        var addToDocument = new Button
        {
            Content = "Add to _Document...",
            Flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft, Items = { addSelected, addStructural, addHeavy } },
        };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var closeButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        closeButtons.Children.Add(ok);
        closeButtons.Children.Add(cancel);
        var buttons = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
        DockPanel.SetDock(addToDocument, PanelDock.Left);
        DockPanel.SetDock(closeButtons, PanelDock.Right);
        buttons.Children.Add(addToDocument);
        buttons.Children.Add(closeButtons);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(_lists);
        Content = panel;
        ShowMatches();
    }

    /// <summary>What the library's modifications match, as the user has chosen.</summary>
    public LibraryModificationMatches ModificationMatches { get; }

    private void AddRow(int row, Control control)
    {
        Grid.SetRow(control, row);
        _lists.Children.Add(control);
    }

    private void ShowMatches()
    {
        var texts = ModificationMatches.MatchedMods.Select(LibraryModificationMatches.GetDisplayText).ToList();
        _matched.SetItems(texts, new HashSet<string>());
        _selectAll.IsChecked = false;
        _selectAll.IsVisible = texts.Count >= MIN_ITEMS_TO_SELECT_ALL;
        _unmatched.ItemsSource = ModificationMatches.UnmatchedSequences;
        bool hasUnmatched = ModificationMatches.UnmatchedSequences.Count > 0;
        _lists.Children[3].IsVisible = _unmatched.IsVisible = hasUnmatched;
        _lists.RowDefinitions[4].Height = hasUnmatched ? GridLength.Star : new GridLength(0);
    }

    private List<StaticMod> GetCheckedModifications()
    {
        var checkedTexts = _matched.CheckedTexts.ToHashSet();
        return ModificationMatches.MatchedMods.Where(mod => checkedTexts.Contains(LibraryModificationMatches.GetDisplayText(mod))).ToList();
    }

    private void AddSelectedModifications()
    {
        ModificationMatches.AddMatchedMods(GetCheckedModifications());
        ShowMatches();
    }

    private async Task AddNewModification(bool heavy)
    {
        IEnumerable<StaticMod> existing = heavy ? Settings.Default.HeavyModList : Settings.Default.StaticModList;
        var newMod = await new EditStaticModDlg(null, existing, heavy).ShowDialog<StaticMod?>(this);
        if (newMod == null)
            return;
        if (heavy)
            ModificationMatches.AddHeavyMod(newMod);
        else
            ModificationMatches.AddStaticMod(newMod);
        ShowMatches();
    }

    private void OkDialog()
    {
        ModificationMatches.UseMatchedMods(GetCheckedModifications());
        Close(true);
    }
}

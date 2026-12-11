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

using System.Xml.Serialization;
using Avalonia.Controls;
using pwiz.Common.Collections;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// A list of the user's settings in a checked list, as Skyline's SettingsListBoxDriver: the items are
/// the list's, by name, and the checked ones are the document's.
/// </summary>
internal sealed class CheckedSettingsList<TItem> where TItem : IKeyContainer<string>, IXmlSerializable
{
    private readonly Func<SettingsList<TItem>> _getList;
    private readonly Action<SettingsList<TItem>> _setList;

    public CheckedSettingsList(Func<SettingsList<TItem>> getList, Action<SettingsList<TItem>> setList)
    {
        _getList = getList;
        _setList = setList;
    }

    public CheckedListBox ListBox { get; } = new();

    public SettingsList<TItem> List
    {
        get => _getList();
        set => _setList(value);
    }

    /// <summary>The checked items, in the list's order.</summary>
    public TItem[] Chosen
    {
        get
        {
            var list = List;
            return ListBox.CheckedTexts.Select(name => list.TryGetValue(name, out var item) ? item : default)
                .Where(item => item != null).Select(item => item!).ToArray();
        }
    }

    /// <summary>Shows the list's items, checking the chosen ones, and keeping the selected item selected.</summary>
    public void LoadList(IEnumerable<TItem> chosen)
    {
        var chosenNames = new HashSet<string>(chosen.Select(item => item.GetKey()));
        ListBox.SetItems(List.Select(item => item.GetKey()), chosenNames, ListBox.SelectedText);
    }

    /// <summary>
    /// Edits the whole list in an <see cref="EditListDlg{TList,TItem}"/>, as SettingsListBoxDriver.EditList,
    /// keeping checked the items still in it.
    /// </summary>
    public void EditList(Window owner, Func<Window, TItem?, IReadOnlyList<TItem>, Task<TItem?>>? itemEditor, Func<TItem, TItem> copyItem)
    {
        var dlg = new EditListDlg<SettingsListBase<TItem>, TItem>(List) { ItemEditor = itemEditor, CopyItemFunc = copyItem };
        dlg.ShowDialog<IReadOnlyList<TItem>?>(owner).ContinueWith(task =>
        {
            var listNew = task.Result;
            if (listNew == null)
                return;
            List = (SettingsList<TItem>)List.ChangeItemsWith(items =>
            {
                items.Clear();
                items.AddRange(listNew);
            });
            LoadList(Chosen);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}

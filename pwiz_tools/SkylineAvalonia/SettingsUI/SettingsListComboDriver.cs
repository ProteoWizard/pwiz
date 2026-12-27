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

using System.Xml.Serialization;
using Avalonia.Controls;
using pwiz.Common.Collections;
using pwiz.Skyline.Properties;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// A drop-down list of the names in one of the lists of the user's settings, with items that add and edit them, as Skyline's
/// SettingsListComboDriver.
/// </summary>
internal sealed class SettingsListComboDriver<TItem> where TItem : class, IKeyContainer<string>, IXmlSerializable
{
    private const string ADD_ITEM = "<Add...>";
    private const string EDIT_CURRENT = "<Edit current...>";
    private const string EDIT_LIST = "<Edit list...>";

    private readonly Window _owner;
    private readonly ComboBox _comboBox;
    private readonly Func<SettingsList<TItem>> _getList;
    private readonly Action<SettingsList<TItem>> _setList;
    private readonly Func<Window, TItem?, IReadOnlyList<TItem>, Task<TItem?>> _editItem;
    private readonly TItem? _documentItem;
    // Once an item is edited, the document's item gives way to the saved one of the same name
    private bool _edited;
    private bool _reverting;
    private string? _last;

    /// <param name="owner">Window the editors open over</param>
    /// <param name="comboBox">The drop-down list</param>
    /// <param name="getList">Gets the list from the settings</param>
    /// <param name="setList">Saves the list, once edited, in the settings</param>
    /// <param name="editItem">Edits an item, or a new one for a null item, given those there are; null when cancelled</param>
    /// <param name="documentItem">The item the document uses, which the list may lack, or null for none</param>
    public SettingsListComboDriver(Window owner, ComboBox comboBox, Func<SettingsList<TItem>> getList, Action<SettingsList<TItem>> setList,
        Func<Window, TItem?, IReadOnlyList<TItem>, Task<TItem?>> editItem, TItem? documentItem)
    {
        _owner = owner;
        _comboBox = comboBox;
        _getList = getList;
        _setList = setList;
        _editItem = editItem;
        _documentItem = documentItem;
        _comboBox.SelectionChanged += (_, _) => OnSelectionChanged();
    }

    /// <summary>The item chosen: the document's own when its name is chosen, else the saved one, or null for neither.</summary>
    public TItem? Selected
    {
        get
        {
            if (_comboBox.SelectedItem is not string name)
                return null;
            if (!_edited && Equals(name, _documentItem?.GetKey()))
                return _documentItem;
            return _getList().TryGetValue(name, out var item) ? item : null;
        }
    }

    /// <summary>
    /// Fills the drop-down list, with the item of the given name chosen, or without a choice when <paramref name="select"/> is
    /// false. A name the document uses which the list lacks is added.
    /// </summary>
    public void LoadList(string? selected, bool select = true)
    {
        var names = _getList().Select(item => item.GetKey()).ToList();
        if (!_edited && _documentItem != null && !names.Contains(_documentItem.GetKey()))
            names.Add(_documentItem.GetKey());
        _reverting = true;
        _comboBox.ItemsSource = names.Concat(new[] { ADD_ITEM, EDIT_CURRENT, EDIT_LIST }).ToList();
        _reverting = false;
        _last = selected;
        if (select)
            _comboBox.SelectedItem = selected;
    }

    // An editing item goes back to the item chosen before it, and opens its editor
    private void OnSelectionChanged()
    {
        if (_reverting)
            return;
        var chosen = _comboBox.SelectedItem as string;
        if (chosen != ADD_ITEM && chosen != EDIT_CURRENT && chosen != EDIT_LIST)
        {
            _last = chosen;
            return;
        }
        _reverting = true;
        _comboBox.SelectedItem = _last;
        _reverting = false;
        // After the drop-down has closed, as Skyline's editor opens once the choice is made
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (chosen == ADD_ITEM)
                _ = EditAsync(null);
            else if (chosen == EDIT_CURRENT)
                _ = EditCurrentAsync();
            else
                _ = EditListAsync();
        });
    }

    // Only an item the user saved, not one the list always starts with, is edited
    private async Task EditCurrentAsync()
    {
        var list = _getList();
        if (_last != null && list.TryGetValue(_last, out var item) && list.IndexOf(item) >= list.ExcludeDefaults)
            await EditAsync(item);
    }

    private async Task EditAsync(TItem? item)
    {
        var list = _getList();
        var edited = await _editItem(_owner, item, list.ToList());
        if (edited == null)
            return;
        _setList((SettingsList<TItem>)list.ChangeItemsWith(items =>
        {
            int i = item != null ? items.IndexOf(item) : -1;
            if (i >= 0)
                items[i] = edited;
            else
                items.Add(edited);
        }));
        _edited = true;
        LoadList(edited.GetKey());
    }

    private async Task EditListAsync()
    {
        var list = _getList();
        var dlg = new EditListDlg<SettingsListBase<TItem>, TItem>(list) { ItemEditor = _editItem, CopyItemFunc = list.CopyItem };
        var listNew = await dlg.ShowDialog<IReadOnlyList<TItem>?>(_owner);
        if (listNew == null)
            return;
        // The dialog leaves out the items the list always starts with, which stay first
        _setList((SettingsList<TItem>)list.ChangeItemsWith(items =>
        {
            var excluded = items.Take(list.ExcludeDefaults).ToList();
            items.Clear();
            items.AddRange(excluded.Concat(listNew));
        }));
        _edited = true;
        var keys = _getList().Select(item => item.GetKey()).ToList();
        LoadList(keys.Contains(_last!) ? _last : keys.FirstOrDefault());
    }
}

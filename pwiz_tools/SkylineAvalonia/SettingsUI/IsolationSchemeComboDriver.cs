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

using Avalonia.Controls;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// The isolation scheme choices of a drop-down list, with items that add and edit them, as Skyline's
/// SettingsListComboDriver for its isolation schemes.
/// </summary>
internal sealed class IsolationSchemeComboDriver
{
    private const string ADD_ITEM = "<Add...>";
    private const string EDIT_CURRENT = "<Edit current...>";
    private const string EDIT_LIST = "<Edit list...>";

    private readonly Window _owner;
    private readonly ComboBox _comboBox;
    private readonly IsolationScheme? _documentScheme;
    // Once a scheme is edited, the document's scheme gives way to the saved one of the same name
    private bool _edited;
    private bool _reverting;
    private string? _last;

    public IsolationSchemeComboDriver(Window owner, ComboBox comboBox, IsolationScheme? documentScheme)
    {
        _owner = owner;
        _comboBox = comboBox;
        _documentScheme = documentScheme;
        _comboBox.SelectionChanged += (_, _) => OnSelectionChanged();
    }

    public event Action? SelectionChanged;

    /// <summary>The isolation scheme chosen: the document's own when its name is chosen, else the saved one.</summary>
    public IsolationScheme? Selected
    {
        get
        {
            if (_comboBox.SelectedItem is not string name)
                return null;
            if (!_edited && Equals(name, _documentScheme?.Name))
                return _documentScheme;
            return Settings.Default.IsolationSchemeList.TryGetValue(name, out var scheme) ? scheme : null;
        }
    }

    /// <summary>
    /// The isolation schemes, with <paramref name="selected"/> chosen when <paramref name="select"/> is true, then the
    /// items that add or edit them, as SettingsListComboDriver.LoadList. A name the document uses which the list
    /// lacks is added.
    /// </summary>
    public void LoadList(string? selected, bool select)
    {
        var names = WithName(Settings.Default.IsolationSchemeList.Select(item => item.Name), _edited ? null : _documentScheme?.Name);
        _last = selected;
        _comboBox.ItemsSource = names.Concat(new[] { ADD_ITEM, EDIT_CURRENT, EDIT_LIST }).ToList();
        if (select)
            _comboBox.SelectedItem = selected;
    }

    /// <summary>
    /// As SettingsListComboDriver.SelectedIndexChangedEvent: an editing item goes back to the isolation scheme chosen
    /// before it, and opens its editor.
    /// </summary>
    private void OnSelectionChanged()
    {
        if (_reverting)
            return;
        var chosen = _comboBox.SelectedItem as string;
        if (chosen != ADD_ITEM && chosen != EDIT_CURRENT && chosen != EDIT_LIST)
        {
            _last = chosen;
            SelectionChanged?.Invoke();
            return;
        }
        _reverting = true;
        _comboBox.SelectedItem = _last;
        _reverting = false;
        // After the drop-down has closed, as Skyline's editor opens once the choice is made
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (chosen == ADD_ITEM)
                EditIsolationScheme(null);
            else if (chosen == EDIT_CURRENT)
                EditCurrentIsolationScheme();
            else
                EditIsolationSchemeList();
        });
    }

    /// <summary>As SettingsListComboDriver.EditCurrent: only a scheme the user saved, not a default, is edited.</summary>
    private void EditCurrentIsolationScheme()
    {
        var list = Settings.Default.IsolationSchemeList;
        if (_last == null || !list.TryGetValue(_last, out var scheme) ||
            list.IndexOf(scheme) < list.ExcludeDefaults)
        {
            return;
        }
        EditIsolationScheme(scheme);
    }

    /// <summary>Adds an isolation scheme, or edits one, in an <see cref="EditIsolationSchemeDlg"/>, saves it, and chooses it.</summary>
    private void EditIsolationScheme(IsolationScheme? isolationScheme)
    {
        var list = Settings.Default.IsolationSchemeList;
        new EditIsolationSchemeDlg(isolationScheme, list.ToList()).ShowDialog<IsolationScheme?>(_owner).ContinueWith(task =>
        {
            if (task.Result is not { } edited)
                return;
            Settings.Default.IsolationSchemeList = (IsolationSchemeList)list.ChangeItemsWith(items =>
            {
                int i = isolationScheme != null ? items.IndexOf(isolationScheme) : -1;
                if (i >= 0)
                    items[i] = edited;
                else
                    items.Add(edited);
            });
            _edited = true;
            LoadList(edited.Name, true);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Edits the isolation schemes in an <see cref="EditListDlg{TList,TItem}"/>, as SettingsListComboDriver.EditList.</summary>
    private void EditIsolationSchemeList()
    {
        var list = Settings.Default.IsolationSchemeList;
        var dlg = new EditListDlg<SettingsListBase<IsolationScheme>, IsolationScheme>(list)
        {
            ItemEditor = (owner, isolationScheme, existing) =>
                new EditIsolationSchemeDlg(isolationScheme, existing).ShowDialog<IsolationScheme?>(owner),
            CopyItemFunc = list.CopyItem,
        };
        dlg.ShowDialog<IReadOnlyList<IsolationScheme>?>(_owner).ContinueWith(task =>
        {
            var listNew = task.Result;
            if (listNew == null)
                return;
            // The list leaves out its defaults, which stay first
            Settings.Default.IsolationSchemeList = (IsolationSchemeList)list.ChangeItemsWith(items =>
            {
                var excluded = items.Take(list.ExcludeDefaults).ToList();
                items.Clear();
                items.AddRange(excluded.Concat(listNew));
            });
            _edited = true;
            string? selected = _last;
            if (!Settings.Default.IsolationSchemeList.Any(scheme => Equals(scheme.Name, selected)))
                selected = null;
            LoadList(selected, true);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static List<string> WithName(IEnumerable<string> names, string? name)
    {
        var list = names.ToList();
        if (name != null && !list.Contains(name))
            list.Add(name);
        return list;
    }
}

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
using Pwiz.Gui.Dialogs;
using System.Xml.Serialization;
using pwiz.Common.Collections;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edits a list of the user's settings, as Skyline's EditListDlg (named "EditListDlg`2" by its type, as
/// Skyline's generic one is): items are added, edited and copied with the list's item editor, and removed,
/// moved and reset to the list's defaults here. Without an item editor there is no Add, Edit or Copy, as in
/// Skyline. Closing with OK gives the edited items; Cancel gives null.
/// </summary>
internal sealed class EditListDlg<TList, TItem> : Window
    where TList : IEnumerable<TItem>, IListDefaults<TItem>, IListEditorSupport
    where TItem : IKeyContainer<string>, IXmlSerializable
{
    private readonly TList _model;
    private readonly List<TItem> _list;
    private Func<Window, TItem?, IReadOnlyList<TItem>, Task<TItem?>>? _itemEditor;

    private readonly ListBox _listBox = new() { SelectionMode = SelectionMode.Single, MinHeight = 200 };
    private readonly Button _add = new() { Content = "Add..." };
    private readonly Button _remove = new() { Content = "Remove" };
    private readonly Button _edit = new() { Content = "Edit..." };
    private readonly Button _up = new() { Content = "Up" };
    private readonly Button _down = new() { Content = "Down" };
    private readonly Button _reset = new() { Content = "Reset..." };
    private readonly Button _copy = new() { Content = "Copy..." };

    public EditListDlg(TList model)
    {
        _model = model;
        _list = model.ToList();
        Title = model.Title;
        Width = 400;
        Height = 380;
        MinWidth = 320;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _listBox.SelectionChanged += (_, _) => UpdateButtons();
        _listBox.DoubleTapped += (_, _) => EditItem();
        _add.Click += (_, _) => AddItem();
        _remove.Click += (_, _) => RemoveItem();
        _edit.Click += (_, _) => EditItem();
        _up.Click += (_, _) => MoveItem(-1);
        _down.Click += (_, _) => MoveItem(1);
        _reset.Click += (_, _) => ConfirmResetList();
        _copy.Click += (_, _) => CopyItem();
        _reset.IsVisible = model.AllowReset;
        ItemEditor = null;

        var ok = new Button { Content = "OK", IsDefault = true };
        ok.Click += (_, _) => Close(GetAllEdited());
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        // OK and Cancel at the top, then the list's buttons in Skyline's groups: change, move, manage
        var buttons = new StackPanel { Spacing = 4, Width = 90, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var button in new[] { ok, cancel, _add, _remove, _edit, _up, _down, _reset, _copy })
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            buttons.Children.Add(button);
        }
        _add.Margin = _up.Margin = _reset.Margin = new Thickness(0, 12, 0, 0);

        var label = new TextBlock { Text = model.Label.Replace(@"&&", "\0").Replace(@"&", string.Empty).Replace("\0", @"&"), Margin = new Thickness(0, 0, 0, 4) };
        var left = new DockPanel();
        DockPanel.SetDock(label, PanelDock.Top);
        left.Children.Add(label);
        left.Children.Add(_listBox);

        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(left);
        Content = panel;

        ReloadList();
    }

    /// <summary>
    /// Shows an item to edit, or a new one for a null item, over the window given, with the items there
    /// are, and gives the item as edited, or null when the user cancelled. Null for a list whose items are
    /// not edited one at a time, which hides Add, Edit and Copy.
    /// </summary>
    public Func<Window, TItem?, IReadOnlyList<TItem>, Task<TItem?>>? ItemEditor
    {
        get => _itemEditor;
        set
        {
            _itemEditor = value;
            _add.IsVisible = _edit.IsVisible = _copy.IsVisible = value != null;
        }
    }

    /// <summary>Copies an item, its name made empty, for Copy to edit as a new item. Null to copy by editing the item itself.</summary>
    public Func<TItem, TItem>? CopyItemFunc { get; set; }

    /// <summary>The items as edited, the defaults the list leaves out not among them.</summary>
    public IReadOnlyList<TItem> GetAllEdited() => _list.ToList();

    /// <summary>The defaults the list leaves out, then the items as edited, as an item editor checks names against.</summary>
    private IReadOnlyList<TItem> GetAll()
    {
        return _model.GetDefaults(_model.RevisionIndexCurrent).Take(ExcludeDefaults).Concat(_list).ToList();
    }

    private int ExcludeDefaults => (_model as SettingsListBase<TItem>)?.ExcludeDefaults ?? 0;

    private void ReloadList()
    {
        int countExclude = Math.Min(ExcludeDefaults, _list.Count);
        _list.RemoveRange(0, countExclude);
        ShowItems(_list.Count > 0 ? 0 : -1);
    }

    private void ShowItems(int selectedIndex)
    {
        _listBox.ItemsSource = _list.Select(item => _model.GetDisplayName(item)).ToList();
        _listBox.SelectedIndex = selectedIndex;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool enable = _listBox.SelectedIndex >= 0;
        _copy.IsEnabled = _edit.IsEnabled = _remove.IsEnabled = _up.IsEnabled = _down.IsEnabled = enable;
    }

    private void AddItem()
    {
        var editor = _itemEditor;
        editor?.Invoke(this, default, GetAll()).ContinueWith(task =>
        {
            if (task.Result is { } item)
                InsertAfterSelection(item);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void CopyItem()
    {
        int i = _listBox.SelectedIndex;
        var editor = _itemEditor;
        if (i < 0 || editor == null)
            return;
        var copy = CopyItemFunc != null ? CopyItemFunc(_list[i]) : _list[i];
        editor(this, copy, GetAll()).ContinueWith(task =>
        {
            if (task.Result is { } item)
                InsertAfterSelection(item);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void InsertAfterSelection(TItem item)
    {
        int i = _listBox.SelectedIndex + 1;
        _list.Insert(i, item);
        ShowItems(i);
    }

    private void EditItem()
    {
        int i = _listBox.SelectedIndex;
        var editor = _itemEditor;
        if (i < 0 || editor == null)
            return;
        editor(this, _list[i], GetAll()).ContinueWith(task =>
        {
            if (task.Result is { } item)
            {
                _list[i] = item;
                ShowItems(i);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void RemoveItem()
    {
        int i = _listBox.SelectedIndex;
        if (i < 0)
            return;
        _list.RemoveAt(i);
        ShowItems(Math.Min(i, _list.Count - 1));
    }

    private void MoveItem(int direction)
    {
        int i = _listBox.SelectedIndex;
        int j = i + direction;
        if (i < 0 || j < 0 || j >= _list.Count)
            return;
        (_list[i], _list[j]) = (_list[j], _list[i]);
        ShowItems(j);
    }

    private void ConfirmResetList()
    {
        MessageDialog.ShowAsync(this, "This will reset the list to its default values. Continue?", MainWindow.AppName, MessageButtons.YesNo)
            .ContinueWith(task =>
            {
                if (task.Result == MessageResult.Yes)
                    ResetList();
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ResetList()
    {
        _list.Clear();
        _list.AddRange(_model.GetDefaults(_model.RevisionIndexCurrent));
        ReloadList();
    }
}

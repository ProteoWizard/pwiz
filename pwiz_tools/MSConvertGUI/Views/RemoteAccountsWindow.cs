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

using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using pwiz.CommonMsData.RemoteApi;

namespace MSConvertGUI.Views;

/// <summary>The list of remote accounts, with Add, Edit and Remove. OK saves the list.</summary>
internal sealed class RemoteAccountsWindow : Window
{
    private readonly ObservableCollection<RemoteAccount> _accounts;
    private readonly ListBox _list;
    private IReadOnlyList<RemoteAccount>? _result;

    private RemoteAccountsWindow(IEnumerable<RemoteAccount> accounts)
    {
        Title = "Edit Remote Accounts";
        Width = 560;
        Height = 360;
        MinWidth = 400;
        MinHeight = 250;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _accounts = new ObservableCollection<RemoteAccount>(accounts);
        _list = new ListBox
        {
            ItemsSource = _accounts,
            ItemTemplate = new FuncDataTemplate<RemoteAccount>((account, _) => new TextBlock
            {
                Text = account == null ? string.Empty : RemoteAccountFields.FormatAccountDisplay(account),
            }),
        };
        _list.DoubleTapped += async (_, _) => await EditAsync();

        Button MakeButton(string text, Func<Task> action)
        {
            var button = new Button { Content = text, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += async (_, _) => await action();
            return button;
        }

        var add = MakeButton("Add...", AddAsync);
        var edit = MakeButton("Edit...", EditAsync);
        var remove = MakeButton("Remove", () =>
        {
            if (_list.SelectedItem is RemoteAccount account)
                _accounts.Remove(account);
            return Task.CompletedTask;
        });
        var ok = MakeButton("OK", () =>
        {
            _result = _accounts.ToList();
            Close();
            return Task.CompletedTask;
        });
        ok.IsDefault = true;
        var cancel = MakeButton("Cancel", () =>
        {
            Close();
            return Task.CompletedTask;
        });
        cancel.IsCancel = true;

        void UpdateButtons() => edit.IsEnabled = remove.IsEnabled = _list.SelectedItem != null;
        _list.SelectionChanged += (_, _) => UpdateButtons();
        UpdateButtons();

        var side = new StackPanel { Spacing = 6, Margin = new Thickness(8, 0, 0, 0), Children = { add, edit, remove } };
        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 6,
            Margin = new Thickness(0, 8, 0, 0),
            Children = { ok, cancel },
        };
        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        DockPanel.SetDock(side, Dock.Right);
        panel.Children.Add(bottom);
        panel.Children.Add(side);
        panel.Children.Add(_list);
        Content = panel;
    }

    private async Task AddAsync()
    {
        var account = await RemoteAccountDetailWindow.ShowAsync(this, null, _accounts);
        if (account != null)
        {
            _accounts.Add(account);
            _list.SelectedItem = account;
        }
    }

    private async Task EditAsync()
    {
        if (_list.SelectedItem is not RemoteAccount existing)
            return;
        var account = await RemoteAccountDetailWindow.ShowAsync(this, existing, _accounts.Where(a => !ReferenceEquals(a, existing)));
        if (account != null)
        {
            int index = _accounts.IndexOf(existing);
            _accounts[index] = account;
            _list.SelectedItem = account;
        }
    }

    /// <summary>Edits the saved accounts; returns them as saved, or null when cancelled.</summary>
    public static async Task<IReadOnlyList<RemoteAccount>?> ShowAsync(Window owner)
    {
        var window = new RemoteAccountsWindow(MSConvertRemoteAccountServices.INSTANCE.GetRemoteAccountList());
        await window.ShowDialog(owner);
        if (window._result != null)
            MSConvertRemoteAccountServices.INSTANCE.SetAccounts(window._result);
        return window._result;
    }
}

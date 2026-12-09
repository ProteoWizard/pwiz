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
using Avalonia.Interactivity;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// Shows a window's menu bar in the system's own menu bar where there is one: the macOS menu bar, or the
/// global menu of a Linux desktop such as KDE Plasma. The window's <see cref="Menu"/> stays the menu that
/// is clicked, by tests and the AI Connector too; the system's menu is a copy of it, made again as each
/// submenu opens, and its items click the window menu's. The window's own menu bar is hidden while the
/// system shows the copy, and shown when it does not, as on Windows. UI thread only.
/// </summary>
internal sealed class SystemMenuBar
{
    private readonly Window _window;
    private readonly Menu _menu;

    public SystemMenuBar(Window window, Menu menu)
    {
        _window = window;
        _menu = menu;
    }

    /// <summary>Gives the window the copy of its menu for the system to show.</summary>
    public void Attach()
    {
        var bar = new NativeMenu();
        foreach (var item in _menu.Items.OfType<MenuItem>())
            bar.Items.Add(CreateSubmenuItem(item));
        NativeMenu.SetMenu(_window, bar);
        _window.PropertyChanged += OnWindowPropertyChanged;
        UpdateMenuVisible();
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == NativeMenu.IsNativeMenuExportedProperty)
            UpdateMenuVisible();
    }

    private void UpdateMenuVisible()
    {
        _menu.IsVisible = !NativeMenu.GetIsNativeMenuExported(_window);
    }

    private static NativeMenuItem CreateItem(MenuItem source)
    {
        return source.Items.OfType<MenuItem>().Any() ? CreateSubmenuItem(source) : CreateCommandItem(source);
    }

    /// <summary>
    /// An item that opens a submenu. The system asks for a submenu's items before it shows them and
    /// before it looks for the item a shortcut key chooses, and gets those the window's submenu has once
    /// it has been told it opened, which is when Skyline fills the submenus that change.
    /// </summary>
    private static NativeMenuItem CreateSubmenuItem(MenuItem source)
    {
        var submenu = new NativeMenu();
        Fill(submenu, source);
        submenu.NeedsUpdate += (_, _) =>
        {
            source.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
            Fill(submenu, source);
        };
        var item = CreateHeaderItem(source);
        item.Menu = submenu;
        return item;
    }

    private static NativeMenuItem CreateCommandItem(MenuItem source)
    {
        var item = CreateHeaderItem(source);
        item.Gesture = source.InputGesture;
        item.ToggleType = source.ToggleType;
        item.IsChecked = source.IsChecked;
        item.Click += (_, _) => source.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return item;
    }

    private static NativeMenuItem CreateHeaderItem(MenuItem source)
    {
        return new NativeMenuItem
        {
            Header = HeaderText(source),
            IsEnabled = source.IsEffectivelyEnabled,
            IsVisible = source.IsVisible,
        };
    }

    private static void Fill(NativeMenu menu, MenuItem source)
    {
        menu.Items.Clear();
        foreach (var child in source.Items)
        {
            if (child is Separator)
                menu.Items.Add(new NativeMenuItemSeparator());
            else if (child is MenuItem item)
                menu.Items.Add(CreateItem(item));
        }
    }

    /// <summary>The header without its access key marker: system menus have no access keys.</summary>
    private static string HeaderText(MenuItem item)
    {
        if (item.Header is not string header)
            return item.Header?.ToString() ?? string.Empty;
        // An underscore marks the access key; a doubled one is a literal underscore
        return header.Replace(@"__", "\0").Replace(@"_", string.Empty).Replace("\0", @"_");
    }
}

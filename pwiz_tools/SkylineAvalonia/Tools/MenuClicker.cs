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

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// Clicks an item of a menu by its visible path, such as "View > Peak Areas > Replicate Comparison",
/// as a user would: each submenu on the way is opened, so menus filled as they open have their items,
/// and a disabled item cannot be clicked. A segment matches an item's text without its access key
/// underscore or a trailing ellipsis, ignoring case. UI thread only.
/// </summary>
internal sealed class MenuClicker
{
    private const char PATH_SEPARATOR = '>';
    private const string ELLIPSIS = @"...";
    private static readonly string ELLIPSIS_CHAR = ((char)0x2026).ToString();

    private readonly IEnumerable<MenuItem> _items;
    private readonly string _menuName;

    /// <summary>Clicks the items of a menu bar or context menu, named in errors as given.</summary>
    public MenuClicker(MenuBase menu, string menuName)
    {
        _items = menu.Items.OfType<MenuItem>();
        _menuName = menuName;
    }

    /// <summary>Clicks the items of a flyout menu, named in errors as given.</summary>
    public MenuClicker(MenuFlyout flyout, string menuName)
    {
        _items = flyout.Items.OfType<MenuItem>();
        _menuName = menuName;
    }

    /// <summary>
    /// Finds the item and posts its click, which runs once this returns, so an item that opens a
    /// window does not keep the caller waiting. Throws an <see cref="ArgumentException"/> naming the
    /// items there are when a segment matches none.
    /// </summary>
    public void Click(string menuPath, Action? afterClick = null)
    {
        var item = Find(menuPath);
        Dispatcher.UIThread.Post(() =>
        {
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            afterClick?.Invoke();
        });
    }

    private MenuItem Find(string menuPath)
    {
        var segments = menuPath.Split(PATH_SEPARATOR).Select(segment => Normalize(segment.Trim())).ToArray();
        if (segments.Any(segment => segment.Length == 0))
            throw new ArgumentException(@"The menu path " + menuPath + @" has an empty segment. Separate the items with '>'.");

        var items = _items;
        MenuItem? item = null;
        string pathSoFar = string.Empty;
        foreach (var segment in segments)
        {
            if (item != null)
            {
                // Opening a submenu is what fills one built as it opens
                item.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
                items = item.Items.OfType<MenuItem>();
                if (!items.Any())
                    throw new ArgumentException(@"The menu item " + pathSoFar + @" has no submenu.");
            }
            var level = items.ToList();
            item = level.FirstOrDefault(candidate => string.Equals(Text(candidate), segment, StringComparison.CurrentCultureIgnoreCase))
                   ?? throw new ArgumentException(@"No menu item " + segment + @" in " +
                                                  (pathSoFar.Length == 0 ? _menuName : pathSoFar) + @". Its items are: " +
                                                  string.Join(@", ", level.Select(Text).Where(text => text.Length > 0)) + @".");
            pathSoFar = pathSoFar.Length == 0 ? Text(item) : pathSoFar + @" > " + Text(item);
            if (!item.IsEffectivelyEnabled)
                throw new ArgumentException(@"The menu item " + pathSoFar + @" is disabled.");
        }
        if (item!.Items.OfType<MenuItem>().Any())
            throw new ArgumentException(@"The menu item " + pathSoFar + @" opens a submenu. Add the item to click in it.");
        return item;
    }

    /// <summary>
    /// The item among <paramref name="items"/> a user would mean by <paramref name="text"/>, matched as a
    /// segment of a menu path is. Throws an <see cref="ArgumentException"/> naming the items when none matches.
    /// </summary>
    public static MenuItem FindItem(IEnumerable<MenuItem> items, string text)
    {
        var level = items.ToList();
        string wanted = Normalize(text.Trim());
        return level.FirstOrDefault(candidate => string.Equals(Text(candidate), wanted, StringComparison.CurrentCultureIgnoreCase))
               ?? throw new ArgumentException(@"No menu item " + wanted + @". The items are: " +
                                              string.Join(@", ", level.Select(Text).Where(itemText => itemText.Length > 0)) + @".");
    }

    /// <summary>True when one of <paramref name="items"/> has the whole of <paramref name="text"/> as its text.</summary>
    public static bool HasItem(IEnumerable<MenuItem> items, string text)
    {
        string wanted = Normalize(text.Trim());
        return items.Any(candidate => string.Equals(Text(candidate), wanted, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>What the user reads: the header without its access key marker or a trailing ellipsis.</summary>
    private static string Text(MenuItem item)
    {
        if (item.Header is not string header)
            return string.Empty;
        // An underscore marks the access key; a doubled one is a literal underscore
        return Normalize(header.Replace(@"__", "\0").Replace(@"_", string.Empty).Replace("\0", @"_"));
    }

    /// <summary>A path's segment, as a user may write it, or an item's text, without a trailing ellipsis.</summary>
    private static string Normalize(string text)
    {
        if (text.EndsWith(ELLIPSIS, StringComparison.Ordinal))
            text = text.Substring(0, text.Length - ELLIPSIS.Length);
        else if (text.EndsWith(ELLIPSIS_CHAR, StringComparison.Ordinal))
            text = text.Substring(0, text.Length - ELLIPSIS_CHAR.Length);
        return text.Trim();
    }
}

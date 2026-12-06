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

namespace Pwiz.SeeMS.Views;

/// <summary>Asks which runs of a file that holds several (a WIFF file's samples) to open.</summary>
internal sealed class RunPickerWindow : Window
{
    private readonly ListBox _list;
    private IReadOnlyList<int>? _result;

    private RunPickerWindow(string path, IReadOnlyList<string> runIds)
    {
        Title = "Open Runs";
        Width = 420;
        Height = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _list = new ListBox { SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle, ItemsSource = runIds };
        _list.SelectAll();
        var prompt = new TextBlock { Text = System.IO.Path.GetFileName(path) + " has " + runIds.Count + " runs. Choose the runs to open:", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(8) };
        var ok = new Button { Content = "Open", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 4, 0) };
        ok.Click += (_, _) =>
        {
            _result = _list.Selection.SelectedIndexes.OrderBy(i => i).ToList();
            Close();
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80 };
        cancel.Click += (_, _) => Close();
        var all = new Button { Content = "Select All", Margin = new Thickness(0, 0, 4, 0) };
        all.Click += (_, _) => _list.SelectAll();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(all);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(prompt, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(prompt);
        panel.Children.Add(buttons);
        panel.Children.Add(_list);
        Content = panel;
    }

    /// <summary>The indexes of the runs chosen, or null when cancelled.</summary>
    public static async Task<IReadOnlyList<int>?> ShowAsync(Window owner, string path, IReadOnlyList<string> runIds)
    {
        var window = new RunPickerWindow(path, runIds);
        await window.ShowDialog(owner);
        return window._result;
    }
}

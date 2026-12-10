/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Edit > Insert > Transition List, as Skyline's InsertTransitionListDlg: a large box that waits for a
/// transition list to be pasted into it. Nothing can be typed in it. Closes with the text pasted, or null
/// when cancelled.
/// </summary>
internal sealed class InsertTransitionListDlg : Window
{
    private readonly TextBox _text = new()
    {
        PlaceholderText = "Press Ctrl-V to paste here.",
        AcceptsReturn = true,
        FontSize = 24,
        CaretBrush = Brushes.Transparent,
        TextAlignment = TextAlignment.Center,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    public InsertTransitionListDlg()
    {
        Title = "Insert Transition List";
        Width = 586;
        Height = 293;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        // Only a paste changes the text, which a key typed would otherwise do too
        _text.AddHandler(TextInputEvent, (_, e) => e.Handled = true, RoutingStrategies.Tunnel);
        _text.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Back or Key.Delete or Key.Tab)
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
        _text.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_text.Text))
                Close(_text.Text);
        };

        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Right };
        cancel.Click += (_, _) => Close(null);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(cancel, PanelDock.Bottom);
        cancel.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(cancel);
        panel.Children.Add(_text);
        Content = panel;
        Opened += (_, _) => _text.Focus();
    }
}

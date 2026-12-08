/*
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
using Avalonia.Media;

namespace pwiz.SkylineAvalonia.Reports.Editor;

/// <summary>
/// The report editor's Find Column window, as Skyline's FindColumnDlg: it stays open beside the editor,
/// and Find Next and Find Previous select, in the editor's tree, the next column whose caption has the
/// text in it.
/// </summary>
internal sealed class FindColumnDlg : Window
{
    private readonly ViewEditor _editor;
    private readonly TextBox _findWhat = new() { MinWidth = 240 };
    private readonly CheckBox _matchCase = new() { Content = "Match Case" };
    private readonly TextBlock _notFound = new() { Foreground = Brushes.DarkRed, TextWrapping = TextWrapping.Wrap };

    public FindColumnDlg(ViewEditor editor)
    {
        _editor = editor;
        Title = "Find Column";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var findNext = new Button { Content = "Find Next", IsDefault = true, MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
        findNext.Click += (_, _) => Find(true);
        var findPrevious = new Button { Content = "Find Previous", MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
        findPrevious.Click += (_, _) => Find(false);
        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
        close.Click += (_, _) => Close();

        var left = new StackPanel { Spacing = 4 };
        left.Children.Add(new TextBlock { Text = "Find what:" });
        left.Children.Add(_findWhat);
        left.Children.Add(_matchCase);
        left.Children.Add(_notFound);
        var buttons = new StackPanel { Spacing = 4, Margin = new Thickness(10, 0, 0, 0) };
        buttons.Children.Add(findNext);
        buttons.Children.Add(findPrevious);
        buttons.Children.Add(close);
        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(left);
        Content = panel;
    }

    private void Find(bool forward)
    {
        var text = _findWhat.Text?.Trim() ?? string.Empty;
        bool found = _editor.FindColumn(text, _matchCase.IsChecked == true, forward);
        _notFound.Text = found || text.Length == 0 ? string.Empty : "No column has \"" + text + "\" in its name.";
    }
}

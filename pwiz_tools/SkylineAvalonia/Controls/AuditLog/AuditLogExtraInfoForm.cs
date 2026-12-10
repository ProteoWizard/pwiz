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
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

namespace pwiz.SkylineAvalonia.Controls.AuditLog;

/// <summary>
/// As Skyline's AuditLogExtraInfoForm: the message of an audit log entry and, beneath it, the extra
/// information the entry carries, such as the text pasted or the files imported, which Copy puts on the
/// clipboard.
/// </summary>
internal sealed class AuditLogExtraInfoForm : Window
{
    private const double TEXT_WIDTH = 460;
    private const double EXTRA_INFO_HEIGHT = 180;

    public AuditLogExtraInfoForm(string message, string extraInfo)
    {
        Title = "Audit Log Extra Information";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var messageBox = new TextBox { Text = message, IsReadOnly = true, Width = TEXT_WIDTH };
        var extraInfoBox = new TextBox
        {
            Text = extraInfo,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            Width = TEXT_WIDTH,
            Height = EXTRA_INFO_HEIGHT,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(extraInfoBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(extraInfoBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);

        var copy = new Button { Content = "_Copy", MinWidth = 80 };
        copy.Click += (_, _) => Clipboard?.SetTextAsync(extraInfo);
        var ok = new Button { Content = "_OK", IsDefault = true, IsCancel = true, MinWidth = 80 };
        ok.Click += (_, _) => Close();

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = "Message:" });
        panel.Children.Add(messageBox);
        panel.Children.Add(extraInfoBox);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(copy);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        Content = panel;
    }
}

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

namespace Pwiz.Gui.Dialogs;

/// <summary>A modal prompt for one line of text.</summary>
public sealed class TextInputDialog : Window
{
    private readonly TextBox _textBox;
    private string? _result;

    private TextInputDialog(string title, string prompt, string initialText)
    {
        Title = title;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        Width = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _textBox = new TextBox { Text = initialText };

        var ok = new Button { Content = "OK", MinWidth = 80, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) =>
        {
            _result = _textBox.Text ?? string.Empty;
            Close();
        };
        cancel.Click += (_, _) => Close();
        _textBox.TextChanged += (_, _) => ok.IsEnabled = !string.IsNullOrWhiteSpace(_textBox.Text);
        ok.IsEnabled = !string.IsNullOrWhiteSpace(initialText);

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = prompt },
                _textBox,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Margin = new Thickness(0, 8, 0, 0),
                    Children = { ok, cancel },
                },
            },
        };

        Opened += (_, _) =>
        {
            _textBox.Focus();
            _textBox.SelectAll();
        };
    }

    /// <summary>The text entered, trimmed; null when the prompt was cancelled.</summary>
    public static async Task<string?> ShowAsync(Window owner, string title, string prompt, string initialText = "")
    {
        var dialog = new TextInputDialog(title, prompt, initialText);
        await dialog.ShowDialog(owner);
        return dialog._result?.Trim();
    }
}

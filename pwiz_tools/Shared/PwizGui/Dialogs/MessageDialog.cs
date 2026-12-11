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
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;

namespace Pwiz.Gui.Dialogs;

/// <summary>The buttons a <see cref="MessageDialog"/> offers.</summary>
public enum MessageButtons
{
    /// <summary>OK alone.</summary>
    Ok,
    /// <summary>OK and Cancel.</summary>
    OkCancel,
    /// <summary>Yes and No.</summary>
    YesNo,
    /// <summary>Yes, No and Cancel.</summary>
    YesNoCancel,
}

/// <summary>The button that closed a <see cref="MessageDialog"/>.</summary>
public enum MessageResult
{
    /// <summary>Not closed yet.</summary>
    None,
    /// <summary>OK, or the close box of an OK-only dialog.</summary>
    Ok,
    /// <summary>Cancel, or the close box of a dialog offering Cancel.</summary>
    Cancel,
    /// <summary>Yes.</summary>
    Yes,
    /// <summary>No, or the close box of a Yes/No dialog.</summary>
    No,
}

/// <summary>
/// A modal message with a choice of buttons, the counterpart of WinForms' MessageBox.
/// The text is selectable, so it can be copied.
/// </summary>
public class MessageDialog : Window
{
    private MessageResult _result = MessageResult.None;

    /// <summary>
    /// A message, with these buttons, the one for <paramref name="defaultResult"/> pressed by Enter. A button
    /// says what <paramref name="buttonTexts"/> gives for its result, as "Enable" for Yes, or else its result.
    /// </summary>
    protected MessageDialog(string text, string title, MessageButtons buttons, MessageResult defaultResult,
        IReadOnlyDictionary<MessageResult, string>? buttonTexts = null)
    {
        Title = title;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        MinWidth = 300;
        MaxWidth = 800;

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };

        var cancelResult = buttons switch
        {
            MessageButtons.Ok => MessageResult.Ok,
            MessageButtons.YesNo => MessageResult.No,
            _ => MessageResult.Cancel,
        };

        foreach (var result in ResultsFor(buttons))
        {
            var button = new Button
            {
                Content = buttonTexts != null && buttonTexts.TryGetValue(result, out var buttonText) ? buttonText : result.ToString(),
                MinWidth = 80,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                IsDefault = result == defaultResult || (defaultResult == MessageResult.None && result == ResultsFor(buttons)[0]),
                IsCancel = result == cancelResult,
            };
            var buttonResult = result;
            button.Click += (_, _) =>
            {
                _result = buttonResult;
                Close();
            };
            buttonPanel.Children.Add(button);
        }

        Content = new DockPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                new Border { [DockPanel.DockProperty] = Dock.Bottom, Margin = new Thickness(0, 16, 0, 0), Child = buttonPanel },
                new SelectableTextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            },
        };

        // A dialog closed with the window's close box answers like Cancel.
        Closing += (_, _) =>
        {
            if (_result == MessageResult.None)
                _result = cancelResult;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control) && Clipboard != null)
                _ = Clipboard.SetTextAsync(title + Environment.NewLine + text);
        };
    }

    private static MessageResult[] ResultsFor(MessageButtons buttons) => buttons switch
    {
        MessageButtons.OkCancel => new[] { MessageResult.Ok, MessageResult.Cancel },
        MessageButtons.YesNo => new[] { MessageResult.Yes, MessageResult.No },
        MessageButtons.YesNoCancel => new[] { MessageResult.Yes, MessageResult.No, MessageResult.Cancel },
        _ => new[] { MessageResult.Ok },
    };

    /// <summary>Shows the message modally over <paramref name="owner"/> and returns the button pressed.</summary>
    public static async Task<MessageResult> ShowAsync(Window owner, string text, string title,
        MessageButtons buttons = MessageButtons.Ok, MessageResult defaultResult = MessageResult.None)
    {
        var dialog = new MessageDialog(text, title, buttons, defaultResult);
        await dialog.ShowDialog(owner);
        return dialog._result;
    }

    /// <summary>
    /// Shows this message modally over <paramref name="owner"/>; the task gives the button pressed. A subclass,
    /// named for the kind of message it is, shows itself this way. The task completes as the dialog closes, on
    /// the UI thread, so what the caller does with the answer is queued there before the UI next goes idle.
    /// </summary>
    public Task<MessageResult> ShowMessage(Window owner)
    {
        return ShowDialog(owner).ContinueWith(_ => _result, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>Asks a Yes/No question; true for Yes.</summary>
    public static async Task<bool> ConfirmAsync(Window owner, string text, string title)
    {
        return await ShowAsync(owner, text, title, MessageButtons.YesNo) == MessageResult.Yes;
    }
}

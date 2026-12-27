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

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// Asks for a folder in a window of Skyline's own, in place of the operating system's picker, as
/// <see cref="FileDialogWindow"/> asks for a file: a "Folder name" field, and Select Folder and Cancel. Closes with
/// the full path of a folder that exists, or null when cancelled.
/// </summary>
internal sealed class FolderDialogWindow : Window, IFormType
{
    private readonly string _initialFolder;
    private readonly TextBox _folderName = new() { MinWidth = 360 };

    public FolderDialogWindow(string? title, string? initialFolder)
    {
        _initialFolder = string.IsNullOrEmpty(initialFolder) ? Environment.CurrentDirectory : initialFolder;
        Title = title ?? @"Select Folder";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _folderName.Text = _initialFolder;

        var accept = new Button { Content = @"Select Folder", IsDefault = true, MinWidth = 80 };
        accept.Click += (_, _) => Accept();
        var cancel = new Button { Content = @"Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Margin = new Thickness(0, 12, 0, 0),
        };
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = @"Folder name:" });
        panel.Children.Add(_folderName);
        panel.Children.Add(buttons);
        Content = panel;
        Opened += (_, _) =>
        {
            _folderName.Focus();
            _folderName.SelectAll();
        };
    }

    public string FormType => @"Dialog";

    public string? FormSubType => @"FolderDialog";

    private void Accept()
    {
        string name = (_folderName.Text ?? string.Empty).Trim();
        string? path = null;
        if (name.Length > 0 && name.IndexOfAny(Path.GetInvalidPathChars()) < 0)
            path = Path.GetFullPath(name, _initialFolder);
        if (Directory.Exists(path))
            Close(path);
        else
            _ = MessageDialog.ShowAsync(this, name + Environment.NewLine + @"Path does not exist.", Title ?? string.Empty);
    }
}

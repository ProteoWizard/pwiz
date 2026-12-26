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
/// A file dialog of Skyline's own, in place of the operating system's picker, that a caller finds and drives
/// as the WinForms Skyline's native file dialogs: form id "Dialog:" and its caption, sub-type OpenFileDialog
/// or SaveFileDialog, a "File name" field, and Open or Save and Cancel. A name typed without an extension
/// gets the chosen file type's, else the default one; a relative name is in the folder shown, and a folder
/// typed and accepted becomes the folder shown, as in the native dialog. With <see cref="Multiselect"/>, several
/// names are typed each in quotes. Closes with the full path chosen, or null when cancelled.
/// </summary>
internal sealed class FileDialogWindow : Window, IFormType
{
    private const string CONFIRM_SAVE_AS_TITLE = @"Confirm Save As";

    private readonly FileDialogOptions _options;
    private readonly bool _isSave;
    private readonly IReadOnlyList<FileFilter> _filters;
    private readonly TextBlock _folderText = new();
    private readonly TextBox _fileName = new() { MinWidth = 360 };
    private readonly ComboBox _fileType = new() { MinWidth = 360 };
    private string _folder = Environment.CurrentDirectory;

    public FileDialogWindow(FileDialogOptions options, bool isSave)
    {
        _options = options;
        _isSave = isSave;
        _filters = options.Filters;
        Title = options.Title ?? (isSave ? FileDialogOptions.SAVE_TITLE : FileDialogOptions.OPEN_TITLE);
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        foreach (var filter in _filters)
            _fileType.Items.Add(filter.Name);
        _fileType.SelectedIndex = _filters.Count > 0 ? 0 : -1;
        // The native Save dialog adds the file type's extension to the name it starts with
        string fileName = options.FileName ?? string.Empty;
        _fileName.Text = isSave && fileName.Length > 0 ? WithExtension(fileName) : fileName;
        ShowFolder();

        var accept = new Button { Content = isSave ? @"Save" : @"Open", IsDefault = true, MinWidth = 80 };
        accept.Click += (_, _) => Accept();
        var cancel = new Button { Content = @"Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close();

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(_folderText);
        fields.Children.Add(new TextBlock { Text = @"File name:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_fileName);
        if (_filters.Count > 0)
        {
            fields.Children.Add(new TextBlock { Text = isSave ? @"Save as type:" : @"Files of type:", Margin = new Thickness(0, 6, 0, 0) });
            fields.Children.Add(_fileType);
        }
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Margin = new Thickness(0, 12, 0, 0),
        };
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(fields);
        panel.Children.Add(buttons);
        Content = panel;

        Opened += (_, _) =>
        {
            _fileName.Focus();
            _fileName.SelectAll();
        };
    }

    public string FormType => @"Dialog";

    public string? FormSubType => _isSave ? @"SaveFileDialog" : @"OpenFileDialog";

    /// <summary>True to let the user open several files.</summary>
    public bool Multiselect { get; init; }

    /// <summary>The full paths of the files chosen to open, none when cancelled.</summary>
    public IReadOnlyList<string> FileNames { get; private set; } = Array.Empty<string>();

    private void ShowFolder()
    {
        _folderText.Text = @"Folder: " + _folder;
    }

    private void Accept()
    {
        string name = (_fileName.Text ?? string.Empty).Trim();
        if (name.Length == 0)
            return;
        if (Multiselect && name.StartsWith('"'))
        {
            var paths = name.Split('"', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(GetPath).ToList();
            if (paths.All(p => p != null && CheckExists(p)))
            {
                FileNames = paths.OfType<string>().ToList();
                Close(FileNames[0]);
            }
            return;
        }
        var path = GetPath(name);
        if (path == null)
            return;
        if (Directory.Exists(path))
        {
            _folder = path;
            _fileName.Text = string.Empty;
            ShowFolder();
            return;
        }
        if (_isSave)
            AcceptSave(path);
        else
            AcceptOpen(path);
    }

    private string? GetPath(string name)
    {
        try
        {
            return Path.GetFullPath(name, _folder);
        }
        catch (Exception e)
        {
            ShowMessage(name + Environment.NewLine + e.Message);
            return null;
        }
    }

    private void AcceptSave(string path)
    {
        path = WithExtension(path);
        if (!Directory.Exists(Path.GetDirectoryName(path)))
        {
            ShowMessage(path + Environment.NewLine + @"Path does not exist." + Environment.NewLine + @"Check the path and try again.");
            return;
        }
        if (!_options.OverwritePrompt || !File.Exists(path))
        {
            Close(path);
            return;
        }
        string question = Path.GetFileName(path) + @" already exists." + Environment.NewLine + @"Do you want to replace it?";
        MessageDialog.ConfirmAsync(this, question, CONFIRM_SAVE_AS_TITLE).ContinueWith(task =>
        {
            if (task.Result)
                Close(path);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void AcceptOpen(string path)
    {
        if (!File.Exists(path) && string.IsNullOrEmpty(Path.GetExtension(path)))
            path = WithExtension(path);
        if (!CheckExists(path))
            return;
        FileNames = new[] { path };
        Close(path);
    }

    private bool CheckExists(string path)
    {
        if (!_options.CheckFileExists || File.Exists(path))
            return true;
        ShowMessage(Path.GetFileName(path) + Environment.NewLine + @"File not found." + Environment.NewLine + @"Check the file name and try again.");
        return false;
    }

    /// <summary>The path with the chosen file type's extension, else the default one, when it has none.</summary>
    private string WithExtension(string path)
    {
        if (!string.IsNullOrEmpty(Path.GetExtension(path)))
            return path;
        var filter = _fileType.SelectedIndex >= 0 ? _filters[_fileType.SelectedIndex] : null;
        string? extension = filter?.Extension ?? _options.DefaultExt;
        if (string.IsNullOrEmpty(extension))
            return path;
        return path + (extension.StartsWith('.') ? extension : @"." + extension);
    }

    private void ShowMessage(string message)
    {
        _ = MessageDialog.ShowAsync(this, message, Title ?? string.Empty);
    }
}

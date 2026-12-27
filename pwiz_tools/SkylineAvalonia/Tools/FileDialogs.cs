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
using Avalonia.Platform.Storage;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// Asks the user for a file to open or to save to. Normally the operating system's own picker asks; with
/// <see cref="InApp"/>, a window of Skyline's own does, which a test drives as the WinForms Skyline's tests
/// drive the native Open and Save dialogs, headless as well as with real windows. UI thread only.
/// </summary>
internal sealed class FileDialogs
{
    /// <summary>True to ask in a <see cref="FileDialogWindow"/> rather than the operating system's picker.</summary>
    public bool InApp { get; set; }

    /// <summary>The file chosen to open, or null when the user cancelled.</summary>
    public Task<string?> ShowOpenFileDialog(Window owner, FileDialogOptions options)
    {
        if (InApp)
            return new FileDialogWindow(options, false).ShowDialog<string?>(owner);
        return owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = options.Title ?? FileDialogOptions.OPEN_TITLE,
            AllowMultiple = false,
            FileTypeFilter = PickerFileTypes(options),
        }).ContinueWith(task => task.Result.Count > 0 ? task.Result[0].TryGetLocalPath() : null,
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The files chosen to open, none when the user cancelled.</summary>
    public async Task<IReadOnlyList<string>> ShowOpenFilesDialog(Window owner, FileDialogOptions options)
    {
        if (InApp)
        {
            var dialog = new FileDialogWindow(options, false) { Multiselect = true };
            await dialog.ShowDialog<string?>(owner);
            return dialog.FileNames;
        }
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = options.Title ?? FileDialogOptions.OPEN_TITLE,
            AllowMultiple = true,
            FileTypeFilter = PickerFileTypes(options),
        });
        return files.Select(file => file.TryGetLocalPath()).OfType<string>().ToList();
    }

    /// <summary>The file chosen to save to, or null when the user cancelled.</summary>
    public Task<string?> ShowSaveFileDialog(Window owner, FileDialogOptions options)
    {
        if (InApp)
            return new FileDialogWindow(options, true).ShowDialog<string?>(owner);
        return owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = options.Title ?? FileDialogOptions.SAVE_TITLE,
            SuggestedFileName = options.FileName,
            DefaultExtension = options.DefaultExt?.TrimStart('.'),
            ShowOverwritePrompt = options.OverwritePrompt,
            FileTypeChoices = PickerFileTypes(options),
        }).ContinueWith(task => task.Result?.TryGetLocalPath(), TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The folder chosen, or null when the user cancelled. Starts in the initial folder when there is one.</summary>
    public async Task<string?> ShowFolderDialog(Window owner, string? title, string? initialFolder = null)
    {
        if (InApp)
            return await new FolderDialogWindow(title, initialFolder).ShowDialog<string?>(owner);
        var options = new FolderPickerOpenOptions { Title = title };
        if (!string.IsNullOrEmpty(initialFolder))
            options.SuggestedStartLocation = await owner.StorageProvider.TryGetFolderFromPathAsync(initialFolder);
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(options);
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private static IReadOnlyList<FilePickerFileType> PickerFileTypes(FileDialogOptions options)
    {
        return options.Filters.Select(filter => new FilePickerFileType(filter.Name) { Patterns = filter.Patterns }).ToList();
    }
}

/// <summary>
/// What a file dialog asks for, as WinForms' OpenFileDialog and SaveFileDialog are told it, so a call site
/// reads as the WinForms Skyline's does.
/// </summary>
internal sealed class FileDialogOptions
{
    /// <summary>The captions Windows gives its file dialogs when they are given none.</summary>
    public const string OPEN_TITLE = @"Open";
    public const string SAVE_TITLE = @"Save As";

    /// <summary>The caption, or null for the one Windows gives the dialog: Open or Save As.</summary>
    public string? Title { get; set; }

    /// <summary>The file name the dialog starts with.</summary>
    public string? FileName { get; set; }

    /// <summary>The extension, as ".csv", added to a file name typed without one when the file type chosen has none.</summary>
    public string? DefaultExt { get; set; }

    /// <summary>The file types, as a WinForms file dialog's Filter: "CSV (*.csv)|*.csv|All Files (*.*)|*.*".</summary>
    public string? Filter { get; set; }

    /// <summary>True for a Save dialog to ask before replacing a file.</summary>
    public bool OverwritePrompt { get; set; } = true;

    /// <summary>True for an Open dialog to refuse a file that does not exist.</summary>
    public bool CheckFileExists { get; set; } = true;

    /// <summary>The file types <see cref="Filter"/> names, in order.</summary>
    public IReadOnlyList<FileFilter> Filters
    {
        get
        {
            var parts = (Filter ?? string.Empty).Split('|');
            var filters = new List<FileFilter>();
            for (int i = 0; i + 1 < parts.Length; i += 2)
                filters.Add(new FileFilter(parts[i], parts[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
            return filters;
        }
    }
}

/// <summary>A file type a file dialog offers: its name and its patterns, as "*.csv".</summary>
internal sealed record FileFilter(string Name, IReadOnlyList<string> Patterns)
{
    /// <summary>The extension of the first pattern, as ".csv", or null for a pattern that matches any, as "*.*".</summary>
    public string? Extension
    {
        get
        {
            var pattern = Patterns.FirstOrDefault();
            if (pattern == null || !pattern.StartsWith(@"*.", StringComparison.Ordinal))
                return null;
            string extension = pattern.Substring(1);
            return extension.IndexOfAny(new[] { '*', '?' }) >= 0 ? null : extension;
        }
    }
}

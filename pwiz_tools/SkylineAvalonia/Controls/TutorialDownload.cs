/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Startup;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Menus;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// Downloads the files of a tutorial to a folder the user chooses, opens its document, or a new one, and shows its pages
/// in the web browser, as Skyline's ActionTutorial.
/// </summary>
internal sealed class TutorialDownload
{
    private readonly MainWindow _mainWindow;
    private readonly TutorialInfo _tutorial;

    public TutorialDownload(MainWindow mainWindow, TutorialInfo tutorial)
    {
        _mainWindow = mainWindow;
        _tutorial = tutorial;
    }

    public async Task Start()
    {
        string name = Path.GetFileNameWithoutExtension(new Uri(_tutorial.ZipUrl).LocalPath);
        string defaultFolder = Path.Combine(Settings.Default.ActiveDirectory is { Length: > 0 } active
            ? active
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), name);
        if (await new PathChooserDlg(defaultFolder).ShowDialog<string?>(_mainWindow) is not { } folder)
            return;
        if (!await _mainWindow.ConfirmDiscardChangesAsync())
            return;
        // Beside the files it is extracted to, where there is room for them
        string zipPath = folder.TrimEnd(Path.DirectorySeparatorChar) + ".download.zip";
        try
        {
            Directory.CreateDirectory(folder);
            var download = new ProgressWaitBroker(progressMonitor =>
            {
                var status = new ProgressStatus("Downloading to: " + folder + Environment.NewLine +
                                                "Tutorial will open in browser when download is complete.");
                using var httpClient = new HttpClientWithProgress(progressMonitor, status);
                httpClient.DownloadFile(_tutorial.ZipUrl, zipPath);
            });
            if (!await LongWaitDlg.PerformWork(_mainWindow, "Downloading Tutorial ZIP File", string.Empty, download.PerformWork))
                return;
            var extract = new ProgressWaitBroker(progressMonitor => Extract(zipPath, folder, progressMonitor));
            if (!await LongWaitDlg.PerformWork(_mainWindow, "Extracting Tutorial ZIP File", string.Empty, extract.PerformWork))
                return;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (e is not OperationCanceledException)
                await Alerts.MessageDlg.Show(_mainWindow, e.Message);
            return;
        }
        finally
        {
            FileEx.SafeDelete(zipPath, true);
        }
        await ShowTutorial(folder);
    }

    private async Task ShowTutorial(string folder)
    {
        if (!string.IsNullOrEmpty(_tutorial.SkyFileInZip))
        {
            await _mainWindow.OpenFileAsync(Path.Combine(folder, _tutorial.SkyFileInZip));
        }
        else
        {
            // Where the dialogs for the tutorial's files then start
            Settings.Default.LibraryDirectory = Settings.Default.ActiveDirectory = Settings.Default.ExportDirectory =
                Settings.Default.FastaDirectory = Settings.Default.LibraryResultsDirectory = Settings.Default.ProteomeDbDirectory = folder;
            _mainWindow.CreateNewDocument();
            await Alerts.MessageDlg.Show(_mainWindow, "Files extracted to: " + folder);
        }
        HelpMenu.OpenLink(_mainWindow, _tutorial.WikiUrl + "&show=html&ver=" + Install.TutorialVersionFolder);
    }

    /// <summary>Extracts the files without the folder at the top of the archive, which the chosen folder is in place of.</summary>
    private static void Extract(string zipPath, string folder, IProgressMonitor progressMonitor)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        long total = Math.Max(1, archive.Entries.Sum(entry => entry.Length));
        long extracted = 0;
        IProgressStatus status = new ProgressStatus(string.Empty);
        foreach (var entry in archive.Entries)
        {
            if (progressMonitor.IsCanceled)
                return;
            string relativePath = entry.FullName.Substring(entry.FullName.IndexOf('/') + 1);
            if (relativePath.Length == 0 || relativePath.EndsWith('/'))
                continue;
            string path = Path.GetFullPath(Path.Combine(root, relativePath));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The tutorial archive names a file outside its folder: " + entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            status = status.ChangeMessage("Extracting " + relativePath).ChangePercentComplete((int)(extracted * 100 / total));
            progressMonitor.UpdateProgress(status);
            entry.ExtractToFile(path, true);
            extracted += entry.Length;
        }
    }

    /// <summary>Asks for the folder for the files, as Skyline's PathChooserDlg.</summary>
    private sealed class PathChooserDlg : Window
    {
        private readonly TextBox _path;

        public PathChooserDlg(string folder)
        {
            Title = MainWindow.AppName;
            Width = 520;
            SizeToContent = SizeToContent.Height;
            CanResize = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            _path = new TextBox { Name = "textBoxPath", Text = folder };
            var browse = new Button { Content = "Browse...", Margin = new Thickness(6, 0, 0, 0) };
            browse.Click += async (_, _) =>
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions());
                if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
                    _path.Text = path;
            };
            var row = new DockPanel();
            DockPanel.SetDock(browse, PanelDock.Right);
            row.Children.Add(browse);
            row.Children.Add(_path);
            var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
            ok.Click += async (_, _) => await OkDialog();
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
            cancel.Click += (_, _) => Close(null);
            Content = new StackPanel
            {
                Margin = new Thickness(12),
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "Folder for tutorial files:" },
                    row,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { ok, cancel }
                    }
                }
            };
        }

        private async Task OkDialog()
        {
            string? path = _path.Text?.Trim();
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path))
            {
                await Alerts.MessageDlg.Show(this, "Enter the path of a folder.");
                return;
            }
            if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any() &&
                !await Alerts.MultiButtonMsgDlg.ShowYesNo(this, "The folder already has files in it, which the tutorial's may replace. Do you want to use it?"))
            {
                return;
            }
            Close(path);
        }
    }
}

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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using pwiz.PanoramaClient;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Where to upload the document to, as Skyline's PublishDocumentDlg for Panorama: a folder the user can upload to, and
/// the .sky.zip to write on the way. Closes with true.
/// </summary>
internal sealed class PublishDocumentDlg : Window
{
    private readonly TextTree _folders = new() { Name = "treeViewFolders" };
    private readonly TextBox _filePath = new() { Name = "tbFilePath" };
    private readonly FileDialogs _fileDialogs;

    public PublishDocumentDlg(IEnumerable<KeyValuePair<Server, IReadOnlyList<PanoramaFolder>>> serverFolders, string documentPath, FileDialogs fileDialogs)
    {
        _fileDialogs = fileDialogs;
        Title = "Upload Document";
        Width = 480;
        Height = 480;
        MinWidth = 320;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _folders.Roots = serverFolders.Select(server => PanoramaFilePicker.ServerNode(server.Key, server.Key.GetKey(), server.Value)).ToList();
        _filePath.Text = FileTimeEx.GetTimeStampedFileName(documentPath);

        var browse = new Button { Content = "Browse...", Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += async (_, _) => await Browse();
        var file = new DockPanel();
        DockPanel.SetDock(browse, PanelDock.Right);
        file.Children.Add(browse);
        file.Children.Add(_filePath);
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += async (_, _) => await OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var bottom = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        bottom.Children.Add(new TextBlock { Text = "File:" });
        bottom.Children.Add(file);
        bottom.Children.Add(buttons);
        var label = new TextBlock { Text = "Panorama Folders:", Margin = new Thickness(0, 0, 0, 4) };
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(label, PanelDock.Top);
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        panel.Children.Add(label);
        panel.Children.Add(bottom);
        panel.Children.Add(_folders);
        Content = panel;
    }

    public PanoramaFolder? SelectedFolder => _folders.SelectedNode?.Tag as PanoramaFolder;

    public string FilePath => _filePath.Text ?? string.Empty;

    private async Task Browse()
    {
        var path = await _fileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            Title = "Upload Document",
            DefaultExt = SrmDocumentSharing.EXT_SKY_ZIP,
            Filter = TextUtil.FileDialogFiltersAll("Skyline Shared Documents", SrmDocumentSharing.EXT),
            FileName = Path.GetFileName(FilePath),
        });
        if (path != null)
            _filePath.Text = path;
    }

    private async Task OkDialog()
    {
        if (SelectedFolder == null)
            await MessageDlg.Show(this, SkylineResources.PublishDocumentDlg_OkDialog_Please_select_a_folder);
        else if (!SelectedFolder.CanUpload)
            await MessageDlg.Show(this, SkylineResources.PublishDocumentDlg_UploadSharedZipFile_You_do_not_have_permission_to_upload_to_the_given_folder);
        else
            Close(true);
    }
}

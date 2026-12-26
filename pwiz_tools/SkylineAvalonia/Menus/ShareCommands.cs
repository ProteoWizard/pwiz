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

using Avalonia.Controls;
using pwiz.CommonMsData;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Files;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.Menus;

/// <summary>
/// File > Share, as SkylineWindow.ShareDocument: the document with its supporting files in one .sky.zip.
/// </summary>
internal sealed class ShareCommands
{
    private readonly MainWindow _mainWindow;

    public ShareCommands(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
    }

    public MenuItem ShareItem()
    {
        var item = new MenuItem { Header = "S_hare..." };
        item.Click += async (_, _) => await ShareDocument();
        return item;
    }

    private async Task ShareDocument()
    {
        if (_mainWindow.Document is not { } document)
        {
            _mainWindow.ShowStatus("Open a Skyline document with File > Open.");
            return;
        }
        if (!document.IsLoaded)
        {
            await MessageDlg.Show(_mainWindow, TextUtil.LineSeparate(document.NonLoadedStateDescriptions.Prepend(
                SkylineResources.SkylineWindow_shareDocumentMenuItem_Click_The_document_must_be_fully_loaded_before_it_can_be_shared)));
            return;
        }
        if (!await _mainWindow.ConfirmDiscardChangesAsync())
            return;
        string? documentPath = _mainWindow.DocumentFilePath;
        var dlg = new ShareTypeDlg(_mainWindow.Document, documentPath, _mainWindow.GetFileFormatOnDisk(), SkylineVersion.CURRENT);
        if (await dlg.ShowDialog<ShareType?>(_mainWindow) is not { } shareType)
            return;
        var path = await _mainWindow.FileDialogs.ShowSaveFileDialog(_mainWindow, new FileDialogOptions
        {
            Title = SkylineResources.SkylineWindow_shareDocumentMenuItem_Click_Share_Document,
            DefaultExt = SrmDocumentSharing.EXT_SKY_ZIP,
            Filter = TextUtil.FileDialogFilterAll(SkylineResources.SkylineWindow_shareDocumentMenuItem_Click_Skyline_Shared_Documents, SrmDocumentSharing.EXT),
            FileName = documentPath != null ? Path.GetFileNameWithoutExtension(documentPath) + SrmDocumentSharing.EXT_SKY_ZIP : null,
        });
        if (path != null)
            await ShareDocument(path, shareType);
    }

    /// <summary>
    /// Writes the document open to a .sky.zip, with the layout of the windows. False when the user canceled it or it failed,
    /// which a message says.
    /// </summary>
    public async Task<bool> ShareDocument(string fileDest, ShareType shareType)
    {
        try
        {
            string? documentPath = _mainWindow.DocumentFilePath;
            var sharing = new SrmDocumentSharing(_mainWindow.Document, documentPath, fileDest, shareType);
            if (shareType.MustSaveNewDocument)
            {
                sharing.ViewFilePath = SkylineViewFile.GetViewFile(Path.Combine(sharing.EnsureTempDir().DirPath, sharing.GetDocumentFileName()));
                _mainWindow.ExportLayout(sharing.ViewFilePath);
            }
            else if (documentPath != null && SkylineViewFile.GetViewFile(documentPath) is { } viewFilePath && File.Exists(viewFilePath))
            {
                sharing.ViewFilePath = viewFilePath;
            }
            bool finished = await LongWaitDlg.PerformWork(_mainWindow, SkylineResources.SkylineWindow_ShareDocument_Compressing_Files, string.Empty,
                new ProgressWaitBroker(sharing.Share).PerformWork);
            if (finished)
                _mainWindow.ShowStatus("Shared the document as " + Path.GetFileName(fileDest));
            return finished;
        }
        catch (Exception x)
        {
            await MessageDlg.Show(_mainWindow, TextUtil.LineSeparate(
                string.Format(SkylineResources.SkylineWindow_ShareDocument_Failed_attempting_to_create_sharing_file__0__, fileDest), x.Message));
            return false;
        }
    }
}

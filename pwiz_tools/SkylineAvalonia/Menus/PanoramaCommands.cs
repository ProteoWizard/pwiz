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

using System.Net;
using Avalonia.Controls;
using Newtonsoft.Json.Linq;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.PanoramaClient;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.FileUI;
using pwiz.SkylineAvalonia.Tools;
using pwiz.SkylineAvalonia.ToolsUI;

namespace pwiz.SkylineAvalonia.Menus;

/// <summary>
/// File > Open From Panorama and Upload to Panorama, as SkylineWindow has them.
/// </summary>
internal sealed class PanoramaCommands
{
    private readonly MainWindow _mainWindow;
    private readonly ShareCommands _shareCommands;

    public PanoramaCommands(MainWindow mainWindow, ShareCommands shareCommands)
    {
        _mainWindow = mainWindow;
        _shareCommands = shareCommands;
    }

    public MenuItem OpenItem() => Item("Open From Panora_ma...", OpenFromPanorama);

    public MenuItem UploadItem() => Item("_Upload to Panorama...", UploadDocument);

    private static MenuItem Item(string header, Func<Task> command)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) => await command();
        return item;
    }

    private async Task OpenFromPanorama()
    {
        if (Settings.Default.ServerList.Count == 0)
        {
            var message = TextUtil.LineSeparate(SkylineResources.SkylineWindow_OpenFromPanorama_No_Panorama_servers_were_found_,
                SkylineResources.SkylineWindow_OpenFromPanorama_Press__Add__to_add_a_new_server_);
            if (!await MultiButtonMsgDlg.ShowOkCancel(_mainWindow, message, SkylineResources.SkylineWindow_Add) || !await AddServer())
                return;
        }

        var folders = await LoadFolders(Settings.Default.ServerList.Cast<PanoramaServer>().ToList(), false,
            SkylineResources.SkylineWindow_OpenFromPanorama_Loading_remote_server_folders);
        if (folders == null)
            return;
        var picker = new PanoramaFilePicker(folders);
        if (await picker.ShowDialog<bool?>(_mainWindow) != true)
            return;

        var file = picker.SelectedFile!;
        var folder = picker.SelectedFolder!;
        bool isZip = file.Name.EndsWith(SrmDocumentSharing.EXT);
        var path = await _mainWindow.FileDialogs.ShowSaveFileDialog(_mainWindow, new FileDialogOptions
        {
            FileName = file.Name,
            DefaultExt = isZip ? SrmDocumentSharing.EXT : SrmDocument.EXT,
            Filter = TextUtil.FileDialogFiltersAll(SrmDocument.FILTER_DOC_AND_SKY_ZIP, SrmDocumentSharing.FILTER_SHARING),
        });
        if (path != null && await DownloadFile(file, folder, path))
            await _mainWindow.OpenFileAsync(path);
    }

    private async Task<bool> DownloadFile(PanoramaSkylineFile file, PanoramaFolder folder, string path)
    {
        try
        {
            var client = CreateClient(folder.Server);
            using var fileSaver = new FileSaver(path);
            var download = new ProgressWaitBroker(progressMonitor => client.DownloadFile(file.GetFileUrl(folder.Server, folder.Path),
                fileSaver.SafeName, file.Size, file.Name, progressMonitor, new ProgressStatus()));
            if (!await LongWaitDlg.PerformWork(_mainWindow,
                    string.Format(SkylineResources.SkylineWindow_OpenFromPanorama_Downloading_file__0_, file.Name), string.Empty, download.PerformWork))
            {
                return false;
            }
            return fileSaver.Commit();
        }
        catch (Exception x)
        {
            await MessageDlg.Show(_mainWindow, NetworkRequestException.GetHttpStatusCode(x) == HttpStatusCode.NotFound
                ? Resources.SkylineWindow_DownloadPanoramaFile_File_does_not_exist__It_may_have_been_deleted_on_the_server_
                : x.Message);
            return false;
        }
    }

    private async Task UploadDocument()
    {
        if (_mainWindow.Document is not { } document)
        {
            _mainWindow.ShowStatus("Open a Skyline document with File > Open.");
            return;
        }
        if (!document.IsLoaded)
        {
            await MessageDlg.Show(_mainWindow, SkylineResources.SkylineWindow_ShowPublishDlg_The_document_must_be_fully_loaded_before_it_can_be_uploaded_);
            return;
        }
        if (_mainWindow.DocumentFilePath == null &&
            (!await MultiButtonMsgDlg.ShowOkCancel(_mainWindow, SkylineResources.SkylineWindow_ShowPublishDlg_The_document_must_be_saved_before_it_can_be_uploaded_) ||
             !await _mainWindow.SaveAsAsync()))
        {
            return;
        }
        string documentPath = _mainWindow.DocumentFilePath!;
        if (!PanoramaUtil.LabKeyAllowedFileName(documentPath, out var error))
        {
            await MessageDlg.Show(_mainWindow, TextUtil.LineSeparate(
                string.Format(SkylineResources.SkylineWindow_ShowPublishDlg__0__is_not_a_valid_file_name_for_uploading_to_Panorama_, Path.GetFileName(documentPath)),
                string.Format(Resources.Error___0_, error)));
            return;
        }
        // A document without changes keeps the version of its file
        if (_mainWindow.Dirty && !await _mainWindow.SaveAsync())
            return;
        if (!await CheckServersToUploadTo())
            return;

        var savedUri = _mainWindow.Document.Settings.DataSettings.PanoramaPublishUri;
        if (savedUri != null && !string.IsNullOrEmpty(savedUri.ToString()))
        {
            var message = string.Format(TextUtil.LineSeparate(SkylineResources.SkylineWindow_PublishToSavedUri_This_file_was_last_uploaded_to___0_,
                SkylineResources.SkylineWindow_PublishToSavedUri_Upload_to_the_same_location_), savedUri);
            var answer = await MultiButtonMsgDlg.ShowYesNoCancel(_mainWindow, message);
            if (answer == MessageResult.Yes)
                await UploadToSavedUri(savedUri, documentPath);
            if (answer != MessageResult.No)
                return;
        }

        var folders = await LoadFolders(Settings.Default.ServerList.Where(server => server.HasUserAccount()).ToList(), true,
            SkylineResources.SkylineWindow_OpenFromPanorama_Loading_remote_server_folders);
        if (folders == null)
            return;
        var dlg = new PublishDocumentDlg(folders, documentPath, _mainWindow.FileDialogs);
        if (await dlg.ShowDialog<bool?>(_mainWindow) == true)
            await ShareAndUpload(dlg.SelectedFolder!.Server, dlg.SelectedFolder.Path.Trim('/') + '/', dlg.FilePath);
    }

    // As SkylineWindow.ShowPublishDlg: there must be a server, and an account on it, to upload with
    private async Task<bool> CheckServersToUploadTo()
    {
        var servers = Settings.Default.ServerList;
        if (servers.Count == 0)
        {
            var answer = await MultiButtonMsgDlg.ShowYesNoCancel(_mainWindow, TextUtil.LineSeparate(
                    SkylineResources.SkylineWindow_ShowPublishDlg_There_are_no_Panorama_servers_to_upload_to,
                    Resources.SkylineWindow_ShowPublishDlg_Press_Register_to_register_for_a_project_on_PanoramaWeb_,
                    SkylineResources.SkylineWindow_ShowPublishDlg_Press_Continue_to_use_the_server_of_your_choice_),
                SkylineResources.SkylineWindow_ShowPublishDlg_Register, SkylineResources.SkylineWindow_ShowPublishDlg_Continue);
            if (answer is not (MessageResult.Yes or MessageResult.No))
                return false;
            if (answer == MessageResult.Yes)
                HelpMenu.OpenLink(_mainWindow, "https://panoramaweb.org/signup.url");
            if (!await AddServer())
                return false;
        }
        else if (!servers.Any(server => server.HasUserAccount()))
        {
            var answer = await MultiButtonMsgDlg.ShowYesNoCancel(_mainWindow, TextUtil.LineSeparate(
                    Resources.SkylineWindow_ShowPublishDlg_There_are_no_Panorama_servers_with_a_user_account__To_upload_documents_to_a_server_a_user_account_is_required_,
                    string.Empty,
                    SkylineResources.SkylineWindow_ShowPublishDlg_Press__Edit_existing__to_add_user_account_information_for_an_existing_server_,
                    SkylineResources.SkylineWindow_OpenFromPanorama_Press__Add__to_add_a_new_server_),
                SkylineResources.SkylineWindow_ShowPublishDlg_Edit_existing, SkylineResources.SkylineWindow_Add);
            if (answer is not (MessageResult.Yes or MessageResult.No))
                return false;
            if (answer == MessageResult.Yes)
                await EditServerDlg.EditServerList(_mainWindow);
            else if (!await AddServer())
                return false;
        }
        if (Settings.Default.ServerList.Any(server => server.HasUserAccount()))
            return true;
        await MessageDlg.Show(_mainWindow, SkylineResources.SkylineWindow_ShowPublishDlg_Document_cannot_be_uploaded_to_a_Panorama_server_without_a_user_account_);
        return false;
    }

    private async Task<bool> AddServer()
    {
        var servers = Settings.Default.ServerList;
        var server = await new EditServerDlg(new Server(PanoramaUtil.PANORAMA_WEB, string.Empty, string.Empty), servers.ToList()).ShowDialog<Server?>(_mainWindow);
        if (server == null)
            return false;
        Settings.Default.ServerList = servers.ChangeAdd(server);
        return true;
    }

    // The folders of each server, or null when the user canceled or a server failed, which a message says
    private async Task<IReadOnlyList<KeyValuePair<TServer, IReadOnlyList<PanoramaFolder>>>?> LoadFolders<TServer>(IReadOnlyList<TServer> servers, bool forUpload, string title)
        where TServer : PanoramaServer
    {
        var result = new List<KeyValuePair<TServer, IReadOnlyList<PanoramaFolder>>>();
        var errors = new List<string>();
        var load = new ProgressWaitBroker(progressMonitor =>
        {
            IProgressStatus status = new ProgressStatus("Requesting remote server folders").ChangePercentComplete(-1);
            progressMonitor.UpdateProgress(status);
            foreach (var server in servers)
            {
                if (progressMonitor.IsCanceled)
                    return;
                try
                {
                    var json = PanoramaFolder.LoadJson(CreateClient(server), server, progressMonitor, status);
                    result.Add(new KeyValuePair<TServer, IReadOnlyList<PanoramaFolder>>(server, PanoramaFolder.GetSubFolders(server, json, forUpload)));
                }
                catch (Exception x) when (x is IOException or PanoramaServerException)
                {
                    errors.Add(TextUtil.LineSeparate(server.URI.ToString(), x.Message));
                }
            }
        });
        try
        {
            if (!await LongWaitDlg.PerformWork(_mainWindow, title, string.Empty, load.PerformWork))
                return null;
        }
        catch (Exception x)
        {
            await MessageDlg.Show(_mainWindow, x.Message);
            return null;
        }
        if (errors.Count == 0)
            return result;
        await MessageDlg.Show(_mainWindow, TextUtil.LineSeparate(errors.Prepend(string.Empty)
            .Prepend("Failed attempting to retrieve information from the following servers:")
            .Append("Go to Tools > Options > Panorama tab to update the username and password.")));
        return null;
    }

    private async Task UploadToSavedUri(Uri savedUri, string documentPath)
    {
        var server = Settings.Default.ServerList.FirstOrDefault(s => s.URI.Host.Equals(savedUri.Host));
        if (server == null)
        {
            await MessageDlg.Show(_mainWindow, TextUtil.LineSeparate(
                string.Format(SkylineResources.SkylineWindow_PublishToSavedUri_The_server__0__is_not_in_your_list_of_Panorama_servers_, savedUri.Host),
                SkylineResources.SkylineWindow_PublishToSavedUri_Go_to_Tools___Options___Panorama_tab_to_add_the_server_to_your_settings_));
            return;
        }
        JToken? folders = null;
        var validate = new ProgressWaitBroker(progressMonitor =>
            folders = CreateClient(server).GetInfoForFolders(PanoramaUpload.GetFolderToQuery(server, savedUri), progressMonitor, new ProgressStatus()));
        try
        {
            if (!await LongWaitDlg.PerformWork(_mainWindow, SkylineResources.SkylineWindow_PublishToSavedUri_Validating_saved_folder, string.Empty, validate.PerformWork))
                return;
        }
        catch (Exception x)
        {
            await MessageDlg.Show(_mainWindow, x.Message);
            return;
        }
        if (PanoramaUpload.GetServerRelativePath(folders, savedUri) is { } folderPath)
            await ShareAndUpload(server, folderPath, FileTimeEx.GetTimeStampedFileName(documentPath));
        else
            await MessageDlg.Show(_mainWindow, Resources.PublishDocumentDlg_UploadSharedZipFile_You_do_not_have_permission_to_upload_to_the_given_folder);
    }

    private async Task ShareAndUpload(PanoramaServer server, string folderPath, string zipFilePath)
    {
        var client = CreateClient(server);
        SkylineVersion? supportedVersion = null;
        try
        {
            var cacheVersion = PanoramaShareVersions.GetDocumentCacheVersion(_mainWindow.Document);
            if (!await LongWaitDlg.PerformWork(_mainWindow, SkylineResources.SkylineWindow_PublishToSavedUri_Validating_saved_folder, string.Empty,
                    _ => supportedVersion = new PanoramaShareVersions(client).GetSupportedVersionForCacheFormat(cacheVersion)))
            {
                return;
            }
        }
        catch (Exception x)
        {
            await MessageDlg.Show(_mainWindow, x.Message);
            return;
        }
        // Panorama does not expect mass spec data in the .sky.zip
        var dlg = new ShareTypeDlg(_mainWindow.Document!, _mainWindow.DocumentFilePath, _mainWindow.GetFileFormatOnDisk(), supportedVersion!, false);
        if (await dlg.ShowDialog<ShareType?>(_mainWindow) is { } shareType && await _shareCommands.ShareDocument(zipFilePath, shareType))
            await UploadZipFile(client, folderPath, zipFilePath);
    }

    private async Task UploadZipFile(IPanoramaClient client, string folderPath, string zipFilePath)
    {
        Uri? uploadedUri = null;
        var upload = new ProgressWaitBroker(progressMonitor => uploadedUri = client.SendZipFile(folderPath, zipFilePath, progressMonitor,
            new ProgressStatus(SkylineResources.PanoramaPublishHelper_PublishDocToPanorama_Uploading_document_to_Panorama)));
        try
        {
            if (!await LongWaitDlg.PerformWork(_mainWindow, UtilResources.PublishDocumentDlg_UploadSharedZipFile_Uploading_File, string.Empty, upload.PerformWork) ||
                uploadedUri == null)
            {
                return;
            }
        }
        catch (Exception x)
        {
            if ((x as PanoramaImportErrorException ?? x.InnerException as PanoramaImportErrorException) is not { } importError)
                await MessageDlg.Show(_mainWindow, x.Message);
            else if (await MultiButtonMsgDlg.ShowYesNo(_mainWindow, PanoramaUpload.GetErrorMessage(importError)))
                HelpMenu.OpenLink(_mainWindow, importError.JobUrl.ToString());
            return;
        }

        if (PanoramaUpload.GetFolderUri(client, folderPath) is { } folderUri)
        {
            _mainWindow.DocumentWindow.ModifyDocument(SkylineResources.SkylineWindow_ChangeDocPanoramaUri_Store_Panorama_upload_location,
                doc => doc.ChangeSettings(doc.Settings.ChangeDataSettings(doc.Settings.DataSettings.ChangePanoramaPublishUri(folderUri))),
                AuditLogEntry.SettingsLogFunction);
        }
        if (await MultiButtonMsgDlg.ShowYesNo(_mainWindow,
                UtilResources.AbstractPanoramaPublishClient_UploadSharedZipFile_Upload_succeeded__would_you_like_to_view_the_file_in_Panorama_))
        {
            HelpMenu.OpenLink(_mainWindow, uploadedUri.ToString());
        }
    }

    private static IPanoramaClient CreateClient(PanoramaServer server) => new WebPanoramaClient(server.URI, server.Username, server.Password);
}

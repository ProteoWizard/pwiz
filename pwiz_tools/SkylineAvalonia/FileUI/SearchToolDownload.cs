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

using System.Globalization;
using Avalonia.Controls;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>Installs the programs a search needs, as SearchSettingsControl.EnsureRequiredFilesDownloaded and SimpleFileDownloaderDlg.</summary>
internal static class SearchToolDownload
{
    /// <summary>
    /// Checks that the files the user configured in Tools > Options in place of those Skyline downloads exist, and lets the user
    /// edit them when one does not. False when one does not.
    /// </summary>
    public static async Task<bool> CheckConfiguredTools(Window owner, IEnumerable<FileDownloadInfo> requiredFiles, Func<Task> editSearchTools)
    {
        var missingTool = SimpleFileDownloader.SearchToolsConfiguredButMissing(requiredFiles).FirstOrDefault();
        if (missingTool == null)
            return true;
        await MessageDlg.Show(owner, string.Format(CultureInfo.CurrentCulture, "The search tool {0} was not found.", missingTool.Path));
        await editSearchTools();
        return false;
    }

    /// <summary>Downloads the files not downloaded yet, when the user agrees. False when any is still missing.</summary>
    public static async Task<bool> Download(Window owner, string toolName, IEnumerable<FileDownloadInfo> requiredFiles)
    {
        var filesToDownload = SimpleFileDownloader.FilesNotAlreadyDownloaded(requiredFiles).ToList();
        if (filesToDownload.Count == 0)
            return true;
        var urls = filesToDownload.Select(file => file.DownloadUrl.ToString()).Distinct().ToList();
        string message = urls.Count == 1
            ? "The following file is required. Do you want to download it?"
            : "The following files are required. Do you want to download them?";
        if (!await MultiButtonMsgDlg.ShowYesNo(owner, TextUtil.LineSeparate(urls.Prepend(string.Empty).Prepend(message))))
            return false;
        string title = string.Format(CultureInfo.CurrentCulture, "Download {0}", toolName);
        return await LongWaitDlg.PerformWork(owner, title, title, broker => new ProgressWaitBroker(monitor =>
                   SimpleFileDownloader.DownloadRequiredFiles(filesToDownload, monitor)).PerformWork(broker)) &&
               !SimpleFileDownloader.FilesNotAlreadyDownloaded(filesToDownload).Any();
    }
}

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

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using JetBrains.Annotations;
using Newtonsoft.Json;
using pwiz.Common.SystemUtil;
using pwiz.Common.SystemUtil.Zip;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Tools
{
    public interface IToolStoreClient
    {
        /// <summary>
        /// Returns a list of ToolStoreItems which are used to populate the ToolStoreDlg.
        /// </summary>
        IList<ToolStoreItem> GetToolStoreItems();

        /// <summary>
        /// Downloads the tool zip file associated with the given packageIdentifer to the FileSaver's temp location.
        /// The downloaded file is written to fileSaver.SafeName (~SK*.tmp in the destination directory).
        /// Caller controls cleanup by committing or disposing the FileSaver.
        /// Uses IProgressMonitor for progress reporting and cancellation support.
        /// If the monitor is cancelled, this method must return promptly.
        /// </summary>
        /// <param name="progressMonitor">Progress monitor for reporting download progress and handling cancellation</param>
        /// <param name="progressStatus">Initial progress status with message to display during download</param>
        /// <param name="packageIdentifier">Unique identifier for the tool package to download</param>
        /// <param name="fileSaver">FileSaver managing the destination zip file (downloads to fileSaver.SafeName)</param>
        /// <param name="downloadUrl">Optional server-provided download URL path (preferred over constructing from LSID)</param>
        void GetToolZipFile(IProgressMonitor progressMonitor, IProgressStatus progressStatus, string packageIdentifier, FileSaver fileSaver, string downloadUrl = null);
        
        /// <summary>
        /// Returns true if the given package (identified by its version), has an update available. The
        /// version is the string representation of the version installed
        /// </summary>
        bool IsToolUpdateAvailable(string identifier, Version version);

        /// <summary>
        /// Reads the tool's tool-inf/tool.json without downloading the whole tool zip. Returns null
        /// if the tool has none, or the store cannot say where its zip is. Called on a background
        /// thread, and may throw if the zip cannot be read.
        /// </summary>
        ToolManifest GetToolManifest(ToolStoreItem tool);
    }

    public class WebToolStoreClient : IToolStoreClient
    {
        /// <summary>
        /// The server the Tool Store is on, from the ToolStoreUrl setting. Released Skylines can be
        /// pointed at a new address by editing their .config file, and a test or a developer can
        /// point one at another server, such as a local LabKey server, without changing the code.
        /// </summary>
        public static Uri ToolStoreUri => new Uri(Settings.Default.ToolStoreUrl);

        protected const string GET_TOOLS_URL = "/skyts/home/getToolsApi.view";
        protected const string DOWNLOAD_TOOL_URL = "/skyts/home/downloadTool.view";
        public const string TOOL_DETAILS_URL = "/skyts/home/details.view";

        protected Dictionary<String, Version> latestVersions_;

        [UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
        protected struct ToolStoreVersion
        {
            public string Identifier;
            public string Version;
        }

        public IList<ToolStoreItem> GetToolStoreItems()
        {
            return JsonConvert.DeserializeObject<ToolStoreItem[]>(GetToolsJson());
        }

        public void GetToolZipFile(IProgressMonitor progressMonitor, IProgressStatus progressStatus, string packageIdentifier,
            FileSaver fileSaver, string downloadUrl = null)
        {
            GetToolZipFileWithProgress(progressMonitor, progressStatus, packageIdentifier, fileSaver, downloadUrl);
        }

        public static void GetToolZipFileWithProgress(IProgressMonitor progressMonitor, IProgressStatus progressStatus, string packageIdentifier, FileSaver fileSaver, string downloadUrl = null)
        {
            using var httpClient = new HttpClientWithProgress(progressMonitor, progressStatus);
            Uri downloadUri;
            if (!string.IsNullOrEmpty(downloadUrl))
            {
                // Use server-provided download URL (correct container path)
                downloadUri = new Uri(ToolStoreUri, downloadUrl);
            }
            else
            {
                // Fall back to constructing URL from LSID
                var uri = new UriBuilder(ToolStoreUri)
                {
                    Path = DOWNLOAD_TOOL_URL,
                    Query = @"lsid=" + Uri.EscapeDataString(packageIdentifier)
                };
                downloadUri = uri.Uri;
            }

            // Download the tool zip file directly to FileSaver's temp location (~SK*.tmp)
            // Progress reporting and cancellation handled by HttpClientWithProgress
            // FileSaver provides automatic cleanup if not committed
            httpClient.DownloadFile(downloadUri, fileSaver.SafeName);
        }

        public bool IsToolUpdateAvailable(string identifier, Version version)
        {
            if (latestVersions_ == null)
            {
                latestVersions_ = new Dictionary<string, Version>();
                var toolInfo = JsonConvert.DeserializeObject<ToolStoreVersion[]>(GetToolsJson());
                foreach (var info in toolInfo)
                    latestVersions_.Add(info.Identifier, new Version(info.Version));
            }

            return (latestVersions_.ContainsKey(identifier)) && version < latestVersions_[identifier];
        }

        protected string GetToolsJson()
        {
            using var httpClient = new HttpClientWithProgress(new SilentProgressMonitor());
            return httpClient.DownloadString(ToolStoreUri + GET_TOOLS_URL);
        }

        public ToolManifest GetToolManifest(ToolStoreItem tool)
        {
            using var httpClient = new HttpClientWithProgress(new SilentProgressMonitor());
            var zipUri = GetToolZipWebDavUri(httpClient, tool);
            if (zipUri == null)
                return null;
            return ToolManifest.ReadFromZip(new HttpZipReader(httpClient, zipUri));
        }

        /// <summary>
        /// The WebDAV address of the tool's zip, which, unlike the download action, answers Range
        /// requests. Each version of a tool has its own folder on the server, which the Tool Store
        /// reveals only in the address of the tool's icon, so a tool without an icon gets null. The
        /// name of the zip comes from a HEAD request to the download action.
        /// </summary>
        public static Uri GetToolZipWebDavUri(HttpClientWithProgress httpClient, ToolStoreItem tool)
        {
            const string filesPrefix = @"/files/";
            const string iconSuffix = @"/icon.png";
            string iconUrl = tool.IconUrl;
            if (string.IsNullOrEmpty(tool.DownloadUrl) || iconUrl == null ||
                !iconUrl.StartsWith(filesPrefix) || !iconUrl.EndsWith(iconSuffix))
            {
                return null;
            }
            string folderPath = iconUrl.Substring(filesPrefix.Length, iconUrl.Length - filesPrefix.Length - iconSuffix.Length);

            // noSaveCookie keeps the request out of the tool's download count
            var downloadUri = new Uri(ToolStoreUri, tool.DownloadUrl + (tool.DownloadUrl.Contains(@"?") ? @"&" : @"?") + @"noSaveCookie=1");
            string zipName;
            using (var request = new HttpRequestMessage(HttpMethod.Head, downloadUri))
            using (var response = httpClient.SendRequest(request))
            {
                zipName = GetContentDispositionFileName(response);
            }
            if (string.IsNullOrEmpty(zipName))
                return null;

            // Unescaped first, in case the server sends the icon address already escaped
            var segments = folderPath.Split('/').Select(segment => Uri.EscapeDataString(Uri.UnescapeDataString(segment)));
            string path = @"/_webdav/" + string.Join(@"/", segments) + @"/%40files/" + Uri.EscapeDataString(zipName);
            return new Uri(ToolStoreUri, path);
        }

        /// <summary>
        /// The download action answers with Content-Disposition: filename="Tool.zip", which has no
        /// disposition type, so HttpClient does not parse it.
        /// </summary>
        private static string GetContentDispositionFileName(HttpResponseMessage response)
        {
            if (!response.Content.Headers.NonValidated.TryGetValues(@"Content-Disposition", out var values))
                return null;
            foreach (var value in values)
            {
                var match = Regex.Match(value, @"filename=""([^""]+)""");
                if (match.Success)
                    return Path.GetFileName(match.Groups[1].Value);
            }
            return null;
        }
    }

    public class ToolStoreItem
    {
        public string Name { get; private set; }
        public string Authors { get; private set; }
        public string Organization { get; private set; }
        public string Provider { get; private set; }
        public string Version { get; private set; }
        public string Description { get; private set; }
        public string Identifier { get; private set; }
        public string Languages { get; private set; }
        /// <summary>
        /// The tool's icon, as the bytes of an image file, or null for a tool without one.
        /// </summary>
        public byte[] IconData { get; private set; }
        public bool Installed { get; private set; }
        public bool IsMostRecentVersion { get; private set; }
        public string FilePath { get; private set; }
        public string DownloadUrl { get; private set; }
        public string IconUrl { get; private set; }

        /// <summary>
        /// The tool's tool.json, once read from the Tool Store, if it has one.
        /// </summary>
        public ToolManifest Manifest { get; set; }

        /// <summary>
        /// The tool's name in the user interface language, which only its tool.json can give.
        /// <see cref="Name"/> is what the Tool Store calls the tool.
        /// </summary>
        public string DisplayName => Manifest?.Name?.GetText(CultureInfo.CurrentUICulture) ?? Name;

        /// <summary>
        /// Why this Skyline cannot install the tool, which only its tool.json can say, or null.
        /// </summary>
        public string IncompatibilityMessage => Manifest?.GetIncompatibilityMessage(DisplayName,
            ToolManifest.CurrentSkylineVersion, ToolManifestMenuItem.CurrentPlatform);

        public bool IsCompatible => IncompatibilityMessage == null;

        public bool ManifestRequested { get; set; }
        /// <summary>
        /// True once the attempt to read <see cref="Manifest"/> has finished, whether or not it found one.
        /// </summary>
        public bool ManifestRead { get; set; }

        public bool IconDownloading { get; private set; }
        public Action IconLoadComplete { get; set; }
        
        public ToolStoreItem(ToolStoreItem item)
        {
            Name = item.Name;
            Authors = item.Authors;
            Organization = item.Organization;
            Provider = item.Provider;
            Version = item.Version;
            Description = item.Description;
            Identifier = item.Identifier;
            Languages = item.Languages;
            IconData = item.IconData;
            Installed = item.Installed;
            IsMostRecentVersion = item.IsMostRecentVersion;
            FilePath = item.FilePath;
            DownloadUrl = item.DownloadUrl;
            IconUrl = item.IconUrl;
            Manifest = item.Manifest;
        }

        public ToolStoreItem(string name,
                             string authors,
                             string providers,
                             string version,
                             string description,
                             string identifier,
                             byte[] iconData,
                             string filePath = null)
        {
            Name = name;
            Authors = authors;
            Provider = providers;
            Version = version;
            Description = description;
            Identifier = identifier;
            IconData = iconData;
            Installed = ToolStoreUtil.IsInstalled(identifier);
            IsMostRecentVersion = ToolStoreUtil.IsMostRecentVersion(identifier, version);
            FilePath = filePath;
        }

        [JsonConstructor]
        public ToolStoreItem(string name,
                             string authors,
                             string organization,
                             string provider,
                             string version,
                             string description,
                             string identifier,
                             string languages,
                             string iconUrl,
                             string downloadUrl)
        {
            Name = name;
            Authors = authors;
            Organization = organization;
            Provider = provider;
            Version = version;
            // ReSharper disable LocalizableElement
            Description = description != null ? description.Replace("\n", Environment.NewLine) : null;
            // ReSharper restore LocalizableElement
            Identifier = identifier;
            Languages = languages;
            IconUrl = iconUrl;
            if (iconUrl != null)
            {
                IconDownloading = true;
                var iconUri = new Uri(WebToolStoreClient.ToolStoreUri + iconUrl);
                
                // Download icon asynchronously on background thread
                ActionUtil.RunAsync(() =>
                {
                    try
                    {
                        using var httpClient = new HttpClientWithProgress(new SilentProgressMonitor());
                        IconData = httpClient.DownloadData(iconUri.AbsoluteUri);
                        IconDownloading = false;
                        if (IconLoadComplete != null)
                            IconLoadComplete();
                    }
                    catch (Exception exception)
                    {
                        IconDownloading = false;
                        // Ignore but log to debug console in debug builds
                        Debug.WriteLine($@"Failed to download tool icon: {exception.Message}");
                    }
                });
            }
            Installed = ToolStoreUtil.IsInstalled(identifier);
            IsMostRecentVersion = ToolStoreUtil.IsMostRecentVersion(identifier, version);
            DownloadUrl = downloadUrl;
            UriBuilder uri = new UriBuilder(WebToolStoreClient.ToolStoreUri)
                {
                    Path = WebToolStoreClient.TOOL_DETAILS_URL,
                    Query = @"name=" + Uri.EscapeDataString(name)
                };
            FilePath = uri.Uri.AbsoluteUri;
        }
    }

    public static class ToolStoreUtil
    {
        public static IToolStoreClient ToolStoreClient { get; set; }

        // for testing, return a TestToolStoreClient with the desired attributes and a path to a local directory with which to populate the store, updates etc.
        public static IToolStoreClient CreateClient()
        {
            return new WebToolStoreClient();
//            return new TestToolStoreClient(@"C:\proj\pwiz\pwiz_tools\Skyline\Executables\Tools\ToolStore");
        }

        static ToolStoreUtil()
        {
            ToolStoreClient = CreateClient();
        }

        /// <returns>True if the a tool with the given identifier is installed.</returns>
        public static bool IsInstalled(string identifier)
        {
            return Settings.Default.ToolList.Contains(
                description => Equals(description.PackageIdentifier, identifier));
        }

        /// <returns>True if the a tool with the given identifier is the most recent.</returns>
        public static bool IsMostRecentVersion(string identifier, string version)
        {
            return Settings.Default.ToolList.Contains(
                    description =>
                        Equals(description.PackageIdentifier, identifier) &&
                        !string.IsNullOrEmpty(description.PackageVersion) &&
                        new Version(description.PackageVersion) >= new Version(version));
        }

        /// <returns>The string representation of the version of the installed tool with the given identifier. If the tool
        /// is not installed, returns null.</returns>
        public static string GetCurrentVersion(string identifier)
        {
            var tool = Settings.Default.ToolList.FirstOrDefault(
                description => Equals(description.PackageIdentifier, identifier));
            return tool != null ? tool.PackageVersion : null;
        }

        public static IEnumerable<ToolDescription> UpdatableTools(IEnumerable<ToolDescription> tools)
        {
            return tools.Where(description => !string.IsNullOrWhiteSpace(description.PackageVersion));
        }

        /// <summary>
        /// Checks the web to see if there are updates available to any currently installed tools. If there are updates,
        /// sets the ToolDescription's UpdateAvailable bool to true.
        /// </summary>
        public static void CheckForUpdates(IList<ToolDescription> tools)
        {
            try
            {
                foreach (var toolDescription in UpdatableTools(tools))
                {
                    toolDescription.UpdateAvailable = ToolStoreClient.IsToolUpdateAvailable(toolDescription.PackageIdentifier,
                                                                                   new Version(toolDescription.PackageVersion));
                }
            }
// ReSharper disable EmptyGeneralCatchClause
            catch
// ReSharper restore EmptyGeneralCatchClause
            {
                // fail and give up; hopefully it will work the next time
            }
        }
    }
}

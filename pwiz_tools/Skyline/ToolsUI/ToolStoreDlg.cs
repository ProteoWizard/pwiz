/*
 * Original author: Trevor Killeen <killeent .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2013 University of Washington - Seattle, WA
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
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using JetBrains.Annotations;
using Newtonsoft.Json;
using pwiz.Common.Controls;
using pwiz.Common.SystemUtil;
using pwiz.Common.SystemUtil.Zip;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;

namespace pwiz.Skyline.ToolsUI
{
    public partial class ToolStoreDlg : FormEx
    {
        private IToolStoreClient _toolStoreClient;

        private readonly IList<ToolStoreItem> _tools;
        /// <summary>
        /// The tools in the list: those of <see cref="_tools"/> that this Skyline can install, or
        /// all of them when incompatible tools are shown.
        /// </summary>
        private readonly BindingList<ToolStoreItem> _visibleTools = new BindingList<ToolStoreItem>();
        private readonly ToolInstallUI.InstallProgram _installProgram;

        public ToolStoreDlg(IToolStoreClient toolStoreClient, IList<ToolStoreItem> tools, ToolInstallUI.InstallProgram installProgram)
        {
            _toolStoreClient = toolStoreClient;
            _tools = tools;
            _installProgram = installProgram;

            InitializeComponent();

            Icon = Resources.Skyline;
            // Drawn here, to strike out the tools this Skyline cannot install
            listBoxTools.ItemHeight = listBoxTools.Font.Height;
        }
        
        public IToolStoreClient ToolStoreClient
        {
            set => _toolStoreClient = value;
        }

        private void ToolStore_Load(object sender, EventArgs e)
        {
            PopulateToolList();
        }

        private void PopulateToolList()
        {
            listBoxTools.DataSource = _visibleTools;
            listBoxTools.DisplayMember = nameof(ToolStoreItem.DisplayName);
            UpdateVisibleTools();
            // Every tool's tool.json, not only the selected tool's, because the list shows the name
            // from it, and leaves out a tool whose tool.json says this Skyline cannot install it
            foreach (var tool in _tools)
                RequestManifest(tool);
        }

        /// <summary>
        /// Fills the list with the tools to show, keeping the selected tool selected if it is still
        /// shown. A tool whose tool.json has not been read yet is shown, since most have none.
        /// </summary>
        private void UpdateVisibleTools()
        {
            var selectedTool = SelectedTool;
            int selectedIndex = listBoxTools.SelectedIndex;
            _visibleTools.RaiseListChangedEvents = false;
            _visibleTools.Clear();
            foreach (var tool in _tools.Where(tool => cbShowIncompatible.Checked || tool.IsCompatible))
                _visibleTools.Add(tool);
            _visibleTools.RaiseListChangedEvents = true;
            _visibleTools.ResetBindings();
            if (_visibleTools.Count > 0)
            {
                int index = _visibleTools.IndexOf(selectedTool);
                listBoxTools.SelectedIndex = index >= 0 ? index : Math.Max(0, Math.Min(selectedIndex, _visibleTools.Count - 1));
            }
            UpdateDisplayedTool();
        }

        private ToolStoreItem SelectedTool =>
            listBoxTools.SelectedIndex >= 0 && listBoxTools.SelectedIndex < _visibleTools.Count
                ? _visibleTools[listBoxTools.SelectedIndex]
                : null;

        private void listBoxTools_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateDisplayedTool();
        }

        private void cbShowIncompatible_CheckedChanged(object sender, EventArgs e)
        {
            UpdateVisibleTools();
        }

        private void listBoxTools_DrawItem(object sender, DrawItemEventArgs e)
        {
            e.DrawBackground();
            if (e.Index >= 0 && e.Index < _visibleTools.Count)
            {
                var tool = _visibleTools[e.Index];
                using var strikeoutFont = tool.IsCompatible ? null : new Font(e.Font, FontStyle.Strikeout);
                TextRenderer.DrawText(e.Graphics, tool.DisplayName, strikeoutFont ?? e.Font, e.Bounds, e.ForeColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            e.DrawFocusRectangle();
        }

        private void UpdateDisplayedTool()
        {
            var toolStoreItem = SelectedTool;
            buttonInstallUpdate.Enabled = buttonToolStore.Enabled = toolStoreItem != null;
            if (toolStoreItem == null)
            {
                // Every tool in the store is one this Skyline cannot install
                pictureBoxTool.Image = null;
                textBoxOrganization.Text = textBoxAuthors.Text = textBoxLanguages.Text = string.Empty;
                textBoxStatus.Text = textBoxDescription.Text = linkLabelProvider.Text = string.Empty;
                return;
            }
            toolStoreItem.IconLoadComplete = null;
            if (toolStoreItem.IconDownloading)
            {
                toolStoreItem.IconLoadComplete = () =>
                {
                    try
                    {
                        if (IsHandleCreated)
                        {
                            Invoke(new Action(() => pictureBoxTool.Image = toolStoreItem.ToolImage));
                        }
                    }
                    catch (Exception)
                    {
                        // Ignore
                    }
                };
            }
            pictureBoxTool.Image = toolStoreItem.ToolImage;
            textBoxOrganization.Text = toolStoreItem.Organization;
            textBoxAuthors.Text = toolStoreItem.Authors;

            linkLabelProvider.Text = toolStoreItem.Provider;
            linkLabelProvider.LinkArea = new LinkArea(0, linkLabelProvider.Text.Length);
            linkLabelProvider.Links.Clear();
            linkLabelProvider.Links.Add(0, linkLabelProvider.Text.Length, linkLabelProvider.Text);

            textBoxLanguages.Text = toolStoreItem.Languages;
            textBoxStatus.Text = FormatVersionText(toolStoreItem);
            textBoxDescription.Text = GetDescriptionText(toolStoreItem);

            if (toolStoreItem.Installed && toolStoreItem.IsMostRecentVersion)
                buttonInstallUpdate.Text = ToolsUIResources.ToolStoreDlg_UpdateDisplayedTool_Reinstall;
            else if (toolStoreItem.Installed)
                buttonInstallUpdate.Text = ToolsUIResources.ToolStoreDlg_UpdateDisplayedTool_Update;
            else
                buttonInstallUpdate.Text = ToolsUIResources.ToolStoreDlg_UpdateDisplayedTool_Install;
            // Installing would fail, with the message the description already shows
            buttonInstallUpdate.Enabled = toolStoreItem.IsCompatible;
        }

        /// <summary>
        /// Reads the tool's tool.json from the Tool Store in the background, and shows the tool
        /// again with it. The Tool Store server knows nothing of
        /// tool.json, so this is the only way to see it before installing the tool. A tool without
        /// one, or a failure to read it, leaves what the server describes.
        /// </summary>
        private void RequestManifest(ToolStoreItem toolStoreItem)
        {
            if (toolStoreItem.ManifestRequested)
                return;
            toolStoreItem.ManifestRequested = true;
            var toolStoreClient = _toolStoreClient;
            ActionUtil.RunAsync(() =>
            {
                ToolManifest manifest = null;
                try
                {
                    manifest = toolStoreClient.GetToolManifest(toolStoreItem);
                }
                catch (Exception exception) when (!ExceptionUtil.IsProgrammingDefect(exception))
                {
                    Debug.WriteLine($@"Failed to read the manifest of {toolStoreItem.Name}: {exception.Message}");
                }
                ControlUtil.SafeBeginInvoke(this, () =>
                {
                    toolStoreItem.Manifest = manifest;
                    toolStoreItem.ManifestRead = true;
                    // Shows the tool's name from its tool.json in the list, or takes the tool out of it
                    if (manifest != null)
                        UpdateVisibleTools();
                });
            });
        }

        private static string GetDescriptionText(ToolStoreItem tool)
        {
            var manifest = tool.Manifest;
            string description = FormatDescriptionText(tool.Description);
            if (manifest == null)
                return description;

            var localizedDescription = manifest.Description?.GetText(CultureInfo.CurrentUICulture);
            if (localizedDescription != null)
            {
                // ReSharper disable LocalizableElement
                description = localizedDescription.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
                // ReSharper restore LocalizableElement
            }
            var skylineVersionText = tool.IncompatibilityMessage ?? GetSkylineVersionText(manifest);
            if (skylineVersionText == null)
                return description;
            return TextUtil.LineSeparate(skylineVersionText, string.Empty, description);
        }

        /// <summary>
        /// Which versions of Skyline a tool that this one can install supports, from its tool.json,
        /// or null if it does not say.
        /// </summary>
        private static string GetSkylineVersionText(ToolManifest manifest)
        {
            var skylineVersion = ToolInstaller.GetSkylineVersion();
            var platform = ToolManifestMenuItem.CurrentPlatform;
            var lines = new List<string>();
            if (manifest.MinSkylineVersion != null)
            {
                lines.Add(string.Format(ToolsUIResources.ToolStoreDlg_GetSkylineVersionText_Requires__0__version__1__or_later_,
                    Program.Name, manifest.MinSkylineVersion));
            }
            var newerMenuItemVersion = manifest.MenuItems.Where(item => item.RunsOn(platform))
                .Select(item => item.MinSkylineVersion)
                .Where(version => version != null && version > skylineVersion).Min();
            if (newerMenuItemVersion != null)
            {
                lines.Add(string.Format(ToolsUIResources.ToolStoreDlg_GetSkylineVersionText_More_of_this_tool_s_menu_items_are_available_in__0__version__1__and_later_,
                    Program.Name, newerMenuItemVersion));
            }
            return lines.Any() ? TextUtil.LineSeparate(lines) : null;
        }

        private static string FormatVersionText(ToolStoreItem tool)
        {
            if (!tool.Installed && !tool.IsMostRecentVersion)
            {
                return string.Format(ToolsUIResources.ToolStoreDlg_FormatVersionText_Not_currently_installed__Version___0__is_available, tool.Version);
            } 
            else if (!tool.IsMostRecentVersion)
            {
                return
                    string.Format(
                        ToolsUIResources.ToolStoreDlg_FormatVersionText_Version__0__currently_installed__Version__1__is_available_,
                        ToolStoreUtil.GetCurrentVersion(tool.Identifier), tool.Version);
            }
            else
            {
                return string.Format(ToolsUIResources.ToolStoreDlg_FormatVersionText_Currently_installed_and_fully_updated__Version___0___,
                                 ToolStoreUtil.GetCurrentVersion(tool.Identifier));
            }
        }

        private static string FormatDescriptionText(string description)
        {
            if (description == null)
                return null;

            description = description.Trim();
            
            // ReSharper disable LocalizableElement
            if (description.StartsWith("\"") && description.EndsWith("\""))
            // ReSharper restore LocalizableElement
                description = description.Substring(1, description.Length - 2);

            return description;
        }

        private void buttonInstallUpdate_Click(object sender, EventArgs e)
        {
            DownloadAndInstallSelectedTool();
        }

        public void DownloadTool(int index)
        {
            listBoxTools.SelectedIndex = index;
            DownloadAndInstallSelectedTool();
        }

        public void DownloadSelectedTool()
        {
            // For backward compatibility with tests - delegates to new method
            DownloadAndInstallSelectedTool();
        }

        private void DownloadAndInstallSelectedTool()
        {
            var selectedTool = SelectedTool;
            string identifier = selectedTool.Identifier;
            string toolName = selectedTool.Name;
            string downloadUrl = selectedTool.DownloadUrl;
            string toolsDirectory = ToolDescriptionHelpers.GetToolsDirectory();

            // Use FileSaver pattern: download to ~SK*.tmp, extract/install, never commit (auto-cleanup)
            // Logical destination is toolName.zip in tools directory (for error messages)
            string zipDestination = Path.Combine(toolsDirectory, toolName + ToolDescription.EXT_INSTALL);
            using (var fileSaver = new FileSaver(zipDestination))
            {
                try
                {
                    // Download to FileSaver temp file (~SK*.tmp in tools directory)
                    var downloadMessage = string.Format(ToolsUIResources.ToolStoreDlg_DownloadSelectedTool_Downloading__0_, selectedTool.DisplayName);
                    var progressStatus = new ProgressStatus(downloadMessage);
                    IProgressStatus downloadStatus;
                    using (var dlg = new LongWaitDlg())
                    {
                        downloadStatus = dlg.PerformWork(this, 500, progressMonitor =>
                        {
                            _toolStoreClient.GetToolZipFile(progressMonitor, progressStatus, identifier, fileSaver, downloadUrl);
                        });
                    }
                    
                    if (downloadStatus.IsCanceled)
                        return; // FileSaver.Dispose() will auto-delete ~SK*.tmp
                    
                    // Extract and install the tool from the temp file
                    ToolInstallUI.InstallZipTool(this, fileSaver.SafeName, _installProgram);
                    
                    // Success - set DialogResult to dismiss form
                    // FileSaver.Dispose() will auto-delete ~SK*.tmp (never committed)
                    DialogResult = DialogResult.OK;
                }
                catch (Exception ex)
                {
                    // FileSaver.Dispose() will auto-delete ~SK*.tmp
                    ExceptionUtil.DisplayOrReportException(this, ex);
                }
            }
        }

        private void buttonToolStore_Click(object sender, EventArgs e)
        {
            WebHelpers.OpenLink(this, SelectedTool.FilePath);
        }

        private void linkLabelProvider_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            WebHelpers.OpenLink(this, e.Link.LinkData as string);
        }

        #region Functional testing support

        public int ToolCount { get { return _tools.Count; } }

        public IEnumerable<ToolStoreItem> GetTools()
        {
            return _tools.Select(tool => new ToolStoreItem(tool));
        }

        public void SelectTool(string toolName)
        {
            int toolIndex = _visibleTools.IndexOf(tool => Equals(tool.Name, toolName));
            listBoxTools.SelectedIndex = toolIndex;
        }

        public bool IsIconDownloading => SelectedTool.IconDownloading;

        /// <summary>
        /// True once the attempt to read every tool's tool.json has finished.
        /// </summary>
        public bool IsManifestRead => _tools.All(tool => tool.ManifestRead);

        /// <summary>
        /// The number of tools in the list, which leaves out those this Skyline cannot install
        /// unless <see cref="ShowIncompatibleTools"/> is set.
        /// </summary>
        public int VisibleToolCount => listBoxTools.Items.Count;

        public bool ShowIncompatibleTools
        {
            get { return cbShowIncompatible.Checked; }
            set { cbShowIncompatible.Checked = value; }
        }

        public bool IsSelectedToolCompatible => SelectedTool.IsCompatible;

        public string DescriptionText => textBoxDescription.Text;

        public bool InstallEnabled => buttonInstallUpdate.Enabled;

        public string SelectedToolText => listBoxTools.GetItemText(listBoxTools.SelectedItem);

        #endregion
    }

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
        public Image ToolImage { get; private set; }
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
        public string IncompatibilityMessage => Manifest?.GetIncompatibilityMessage(DisplayName);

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
            ToolImage = item.ToolImage;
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
                             Image toolImage,
                             string filePath = null)
        {
            Name = name;
            Authors = authors;
            Provider = providers;
            Version = version;
            Description = description;
            Identifier = identifier;
            ToolImage = toolImage;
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
            ToolImage = ToolStoreUtil.DefaultImage;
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
                        byte[] iconData = httpClient.DownloadData(iconUri.AbsoluteUri);
                        
                        using (MemoryStream ms = new MemoryStream(iconData))
                        {
                            ToolImage = Image.FromStream(ms);
                        }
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
        public static Image DefaultImage
        {
            get { return Resources.ExternalTool; }
        }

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

        public static IEnumerable<ToolDescription> UpdatableTools(IList<ToolDescription> tools)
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

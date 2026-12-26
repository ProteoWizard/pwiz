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
using System.Windows.Forms;
using pwiz.Common.Controls;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;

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

            Icon = ImageResources.Skyline;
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
                            Invoke(new Action(() => pictureBoxTool.Image = GetToolImage(toolStoreItem)));
                        }
                    }
                    catch (Exception)
                    {
                        // Ignore
                    }
                };
            }
            pictureBoxTool.Image = GetToolImage(toolStoreItem);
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

        private static Image GetToolImage(ToolStoreItem toolStoreItem)
        {
            if (toolStoreItem.IconData != null)
            {
                try
                {
                    using var stream = new MemoryStream(toolStoreItem.IconData);
                    return Image.FromStream(stream);
                }
                catch (ArgumentException)
                {
                    // Not an image
                }
            }
            return ImageResources.ExternalTool;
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
            var lines = new List<string>();
            if (manifest.MinSkylineVersion != null)
            {
                lines.Add(string.Format(ToolsUIResources.ToolStoreDlg_GetSkylineVersionText_Requires__0__version__1__or_later_,
                    ProgramContext.Name, manifest.MinSkylineVersion));
            }
            var newerMenuItemVersion = manifest.GetNextMenuItemVersion(ToolManifest.CurrentSkylineVersion, ToolManifestMenuItem.CurrentPlatform);
            if (newerMenuItemVersion != null)
            {
                lines.Add(string.Format(ToolsUIResources.ToolStoreDlg_GetSkylineVersionText_More_of_this_tool_s_menu_items_are_available_in__0__version__1__and_later_,
                    ProgramContext.Name, newerMenuItemVersion));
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
                    ExceptionUtilUI.DisplayOrReportException(this, ex);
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
}

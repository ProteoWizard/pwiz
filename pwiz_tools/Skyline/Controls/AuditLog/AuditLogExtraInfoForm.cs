/*
 * Original author: Tobias Rohde <tobiasr .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2018 University of Washington - Seattle, WA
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
using System.IO;
using System.Linq;
using System.Windows.Forms;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.UtilUI;

namespace pwiz.Skyline.Controls.AuditLog
{
    public partial class AuditLogExtraInfoForm : FormEx
    {
        private const int STATE_COLLAPSED = 0;
        private const int STATE_EXPANDED = 1;

        private readonly Dictionary<ListViewItem, AuditLogFile> _containedFiles = new Dictionary<ListViewItem, AuditLogFile>();

        public AuditLogExtraInfoForm(string text, string extraInfo, IList<AuditLogFile> files)
        {
            InitializeComponent();

            // Resize form to fit text and extra info (horizontally)
            var textWidth = TextRenderer.MeasureText(text, messageTextBox.Font).Width;
            var widthChange = textWidth - messageTextBox.Width;

            var extraInfoWidth = TextRenderer.MeasureText(extraInfo, extraInfoTextBox.Font).Width;
            widthChange = Math.Min(720, Math.Max(extraInfoWidth - extraInfoTextBox.Width, widthChange));

            if (widthChange > 0)
                Width += widthChange;

            messageTextBox.Text = text;
            // A text box only starts a new line at a carriage return and line feed
            extraInfoTextBox.Text = extraInfo?.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            ShowFiles(files);
            if (files.Count > 0 && string.IsNullOrEmpty(extraInfo))
            {
                splitContainer.Panel1Collapsed = true;
                copyButton.Visible = false;
                showInExplorerButton.Left = copyButton.Left;
            }
        }

        private void ShowFiles(IList<AuditLogFile> files)
        {
            if (files.Count == 0)
            {
                showInExplorerButton.Visible = false;
                var filesHeight = splitContainer.Height - splitContainer.SplitterDistance;
                splitContainer.Panel2Collapsed = true;
                Height -= filesHeight;
                return;
            }

            Width += Math.Max(0, listViewFiles.Columns.Cast<ColumnHeader>().Sum(column => column.Width) +
                                 SystemInformation.VerticalScrollBarWidth - listViewFiles.ClientSize.Width);
            if (files.Any(file => file.ContainedFiles.Count > 0))
                listViewFiles.StateImageList = CreateStateImageList();
            foreach (var file in files)
            {
                var status = GetStatus(file, out var existingPath);
                var item = CreateItem(file.FilePath, file.FilePath, file.Size, status, file.Sha256Hex, existingPath);
                if (file.ContainedFiles.Count > 0)
                {
                    item.StateImageIndex = STATE_COLLAPSED;
                    _containedFiles.Add(item, file);
                }
                listViewFiles.Items.Add(item);
            }
            listViewFiles.Items[0].Selected = true;
            UpdateShowInExplorerButton();
        }

        private static ListViewItem CreateItem(string text, string path, long? size, string status, string sha256Hex, string existingPath)
        {
            var item = new ListViewItem(text)
            {
                Tag = existingPath,
                ToolTipText = TextUtil.LineSeparate(new[] { path, status, sha256Hex }.Where(line => line != null))
            };
            item.SubItems.Add(size.HasValue ? string.Format(new FileSizeFormatProvider(), @"{0:fs1}", size.Value) : string.Empty);
            item.SubItems.Add(status);
            item.SubItems.Add(sha256Hex ?? string.Empty);
            return item;
        }

        /// <summary>
        /// Shows or hides the files in a folder, in rows below it.
        /// </summary>
        private void SetExpanded(ListViewItem item, bool expanded)
        {
            if (item == null || !_containedFiles.TryGetValue(item, out var folder) || expanded == (item.StateImageIndex == STATE_EXPANDED))
                return;
            listViewFiles.BeginUpdate();
            try
            {
                item.StateImageIndex = expanded ? STATE_EXPANDED : STATE_COLLAPSED;
                int index = item.Index + 1;
                foreach (var file in folder.ContainedFiles)
                {
                    if (expanded)
                        listViewFiles.Items.Insert(index++, CreateContainedItem(folder, file));
                    else
                        listViewFiles.Items.RemoveAt(index);
                }
            }
            finally
            {
                listViewFiles.EndUpdate();
            }
            UpdateShowInExplorerButton();
        }

        private static ListViewItem CreateContainedItem(AuditLogFile folder, AuditLogFile.ContainedFile file)
        {
            var path = folder.FilePath + Path.DirectorySeparatorChar + file.Name.Replace('/', Path.DirectorySeparatorChar);
            var exists = File.Exists(path);
            return CreateItem(new string(' ', 4) + file.Name, path, file.Size,
                exists ? AuditLogStrings.AuditLogExtraInfoForm_Original_file : AuditLogStrings.AuditLogExtraInfoForm_File_not_found,
                file.Sha256Hex, exists ? Path.GetFullPath(path) : null);
        }

        /// <summary>
        /// Draws the signs that show whether a folder is expanded, in the order of the state constants.
        /// </summary>
        private ImageList CreateStateImageList()
        {
            components ??= new Container();
            var imageList = new ImageList(components) { ColorDepth = ColorDepth.Depth32Bit };
            foreach (var expanded in new[] { false, true })
            {
                var bitmap = new Bitmap(imageList.ImageSize.Width, imageList.ImageSize.Height);
                using var graphics = Graphics.FromImage(bitmap);
                using var pen = new Pen(SystemColors.WindowText);
                int center = bitmap.Width / 2;
                graphics.DrawRectangle(pen, center - 4, center - 4, 8, 8);
                graphics.DrawLine(pen, center - 2, center, center + 2, center);
                if (!expanded)
                    graphics.DrawLine(pen, center, center - 2, center, center + 2);
                imageList.Images.Add(bitmap);
            }
            return imageList;
        }

        private void listViewFiles_MouseClick(object sender, MouseEventArgs e)
        {
            var hit = listViewFiles.HitTest(e.Location);
            if (e.Button == MouseButtons.Left && hit.Location == ListViewHitTestLocations.StateImage)
                SetExpanded(hit.Item, hit.Item.StateImageIndex == STATE_COLLAPSED);
        }

        private void listViewFiles_KeyDown(object sender, KeyEventArgs e)
        {
            if ((e.KeyCode == Keys.Right || e.KeyCode == Keys.Left) && _containedFiles.ContainsKey(listViewFiles.FocusedItem ?? new ListViewItem()))
            {
                SetExpanded(listViewFiles.FocusedItem, e.KeyCode == Keys.Right);
                e.Handled = true;
            }
        }

        /// <summary>
        /// Describes what can be shown for a file: the contents that the audit log remembers, or else whatever
        /// is now at the original path, which may have changed since.
        /// </summary>
        private static string GetStatus(AuditLogFile file, out string existingPath)
        {
            existingPath = file.FindCopy();
            if (existingPath != null)
                return AuditLogStrings.AuditLogExtraInfoForm_Remembered;
            if (!File.Exists(file.FilePath) && !Directory.Exists(file.FilePath))
                return AuditLogStrings.AuditLogExtraInfoForm_File_not_found;
            existingPath = Path.GetFullPath(file.FilePath);
            return file.StoredName == null
                ? AuditLogStrings.AuditLogExtraInfoForm_Original_file
                : AuditLogStrings.AuditLogExtraInfoForm_Original_file__remembered_contents_are_missing;
        }

        private void listViewFiles_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateShowInExplorerButton();
        }

        private void UpdateShowInExplorerButton()
        {
            showInExplorerButton.Enabled = SelectedFilePath != null;
        }

        private void listViewFiles_ItemActivate(object sender, EventArgs e)
        {
            ShowInExplorer();
        }

        private void showInExplorerButton_Click(object sender, EventArgs e)
        {
            ShowInExplorer();
        }

        private void ShowInExplorer()
        {
            if (SelectedFilePath != null)
                Process.Start(@"explorer.exe", $@"/select,""{SelectedFilePath}""");
        }

        /// <summary>
        /// The path that would be shown in Windows Explorer, or null if the selected file cannot be found.
        /// </summary>
        public string SelectedFilePath
        {
            get { return listViewFiles.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.Tag as string; }
        }

        public void SelectFile(int index)
        {
            listViewFiles.Items[index].Selected = true;
        }

        public bool ExtraInfoVisible
        {
            get { return !splitContainer.Panel1Collapsed; }
        }

        public bool FilesVisible
        {
            get { return !splitContainer.Panel2Collapsed; }
        }

        public void ExpandFile(int index, bool expanded)
        {
            SetExpanded(listViewFiles.Items[index], expanded);
        }

        public IList<string> FileNames
        {
            get { return listViewFiles.Items.Cast<ListViewItem>().Select(item => item.Text.Trim()).ToList(); }
        }

        public IList<string> FileStatuses
        {
            get { return listViewFiles.Items.Cast<ListViewItem>().Select(item => item.SubItems[columnContents.Index].Text).ToList(); }
        }

        public void OkDialog()
        {
            DialogResult = DialogResult.OK;
        }

        private void okButton_Click(object sender, EventArgs e)
        {
            OkDialog();
        }

        private void copyButton_Click(object sender, EventArgs e)
        {
            ClipboardHelper.SetClipboardText(this, extraInfoTextBox.Text);
        }

        // Test Support
        public string Message
        {
            get { return messageTextBox.Text; }
        }

        public string ExtraInfo
        {
            get { return extraInfoTextBox.Text; }
        }
    }
}

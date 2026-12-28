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
using System.Diagnostics;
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
            extraInfoTextBox.Text = extraInfo;
            ShowFiles(files);
        }

        private void ShowFiles(IList<AuditLogFile> files)
        {
            if (files.Count == 0)
            {
                labelFiles.Visible = listViewFiles.Visible = showInExplorerButton.Visible = false;
                var filesHeight = listViewFiles.Bottom - extraInfoTextBox.Bottom;
                extraInfoTextBox.Height += filesHeight;
                Height -= filesHeight;
                return;
            }

            Width += Math.Max(0, listViewFiles.Columns.Cast<ColumnHeader>().Sum(column => column.Width) +
                                 SystemInformation.VerticalScrollBarWidth - listViewFiles.ClientSize.Width);
            foreach (var file in files)
            {
                var status = GetStatus(file, out var existingPath);
                var item = new ListViewItem(file.FilePath)
                {
                    Tag = existingPath,
                    ToolTipText = TextUtil.LineSeparate(new[] { file.FilePath, status, file.Sha256Hex }.Where(line => line != null))
                };
                item.SubItems.Add(file.Size.HasValue
                    ? string.Format(new FileSizeFormatProvider(), @"{0:fs1}", file.Size.Value)
                    : string.Empty);
                item.SubItems.Add(status);
                item.SubItems.Add(file.Sha256Hex ?? string.Empty);
                listViewFiles.Items.Add(item);
            }
            listViewFiles.Items[0].Selected = true;
            UpdateShowInExplorerButton();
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

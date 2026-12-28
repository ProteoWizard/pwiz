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
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.PanoramaClient;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls.Databinding;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.AuditLog.Databinding;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Collections;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.UtilUI;

namespace pwiz.Skyline.Controls.AuditLog
{
    public partial class AuditLogForm : DocumentGridForm
    {
        // Cached icon to avoid GDI handle leak - ToIcon() creates a native handle that must be disposed
        private static readonly Icon AUDIT_LOG_ICON = ImageResources.AuditLog.ToIcon();

        private readonly SkylineWindow _skylineWindow;
        //private readonly ToolStripButton _clearLogButton;
        private readonly CheckBox _enableAuditLogging;
        private readonly ToolStripButton _recordOnPanoramaButton;
        private readonly ToolStripLabel _signatureStatusLabel;

        public AuditLogForm(SkylineViewContext viewContext, string defaultViewName)
            : base(viewContext, AuditLogStrings.AuditLogForm_AuditLogForm_Audit_Log)
        {
            InitializeComponent();

            Icon = AUDIT_LOG_ICON;

            _skylineWindow = viewContext.SkylineDataSchema.GetSkylineWindow();

            //_clearLogButton = new ToolStripButton(AuditLogStrings.AuditLogForm_AuditLogForm_Clear_log);

            _enableAuditLogging = new CheckBox
            {
                Text = AuditLogStrings.AuditLogForm_AuditLogForm_Enable_audit_logging,
                Checked = _skylineWindow.DocumentUI.Settings.DataSettings.AuditLogging,
                BackColor = Color.Transparent,
                AutoCheck = false
            };

            var checkBoxHost = new ToolStripControlHost(_enableAuditLogging)
            {
                Alignment = ToolStripItemAlignment.Right
            };

            _recordOnPanoramaButton = new ToolStripButton
            {
                Alignment = ToolStripItemAlignment.Right,
                DisplayStyle = ToolStripItemDisplayStyle.Text
            };
            UpdateRecordOnPanoramaButton();

            _signatureStatusLabel = new ToolStripLabel
            {
                Alignment = ToolStripItemAlignment.Right
            };
            UpdateSignatureStatus();

            //NavBar.BindingNavigator.Items.Add(_clearLogButton);
            NavBar.BindingNavigator.Items.Add(checkBoxHost);
            NavBar.BindingNavigator.Items.Add(_recordOnPanoramaButton);
            NavBar.BindingNavigator.Items.Add(_signatureStatusLabel);

            if (!string.IsNullOrEmpty(Settings.Default.AuditLogView))
            {
                var viewName = ViewName.Parse(Settings.Default.AuditLogView);
                if (viewName.HasValue)
                    DataboundGridControl.ChooseView(viewName.Value);
            }
            else
            {
                DataboundGridControl.ChooseView(defaultViewName);
            }
        }

        public void EnableAuditLogging(bool enable)
        {
            if (!enable && AuditLogPanoramaRecorder.IsBound(_skylineWindow.DocumentUI))
            {
                MessageDlg.Show(this, AuditLogStrings.AuditLogForm_EnableAuditLogging_This_document_s_audit_log_is_recorded_on_Panorama__Stop_recording_it_on_Panorama_before_turning_off_audit_logging_);
                return;
            }
            if (!enable && !_skylineWindow.DocumentUI.AuditLog.AuditLogEntries.IsRoot)
            {
                using (var dlg = new AlertDlg(
                        AuditLogStrings.AuditLogForm_EnableAuditLogging_This_will_clear_the_audit_log_and_delete_it_permanently_once_the_document_gets_saved__Do_you_want_to_proceed_,
                        MessageBoxButtons.YesNo))
                {
                    if (dlg.ShowDialog(this) != DialogResult.Yes)
                    {
                        return;
                    }
                }
            }

            _skylineWindow.ModifyDocument(string.Empty, // Audit logging takes care of this now
                doc =>
                {
                    var dataSettings = doc.Settings.DataSettings;
                    dataSettings = dataSettings.ChangeAuditLogging(enable);
                    if (enable)
                    {
                        dataSettings = dataSettings.ChangeDocumentGuid();
                    }
                    return doc.ChangeSettings(doc.Settings.ChangeDataSettings(dataSettings));
                },
                AuditLogEntry.SettingsLogFunction);
            _skylineWindow.StoreNewSettings(_skylineWindow.DocumentUI.Settings);
            _enableAuditLogging.Checked = enable;
        }

        private void enableAuditLogging_Click(object sender, EventArgs e)
        {
            EnableAuditLogging(!((CheckBox)sender).Checked);
        }

        /// <summary>
        /// Creates the folder picker over the saved Panorama servers. Tests replace it to show folders without a server.
        /// </summary>
        public Func<IList<PanoramaServer>, PanoramaDirectoryPicker> FolderPickerFactory { get; set; } =
            servers => new PanoramaDirectoryPicker(servers.ToList(), null);

        /// <summary>
        /// Binds the document to a Panorama folder the user picks, so that every save is recorded there
        /// (21 CFR Part 11). Turns on audit logging if it is off.
        /// </summary>
        public void RecordOnPanorama()
        {
            var recorder = _skylineWindow.AuditLogRecorderFactory();
            if (recorder.Servers.Count == 0)
            {
                MessageDlg.Show(this, TextUtil.LineSeparate(
                    AuditLogStrings.AuditLogForm_RecordOnPanorama_There_are_no_Panorama_servers_in_your_settings_,
                    SkylineResources.SkylineWindow_PublishToSavedUri_Go_to_Tools___Options___Panorama_tab_to_add_the_server_to_your_settings_));
                return;
            }

            Uri folderUri;
            using (var picker = FolderPickerFactory(recorder.Servers))
            {
                try
                {
                    using var longWaitDlg = new LongWaitDlg();
                    longWaitDlg.PerformWork(this, 800, (IProgressMonitor progressMonitor) => picker.LoadServerData(progressMonitor));
                    if (longWaitDlg.IsCanceled)
                        return;
                }
                catch (Exception e)
                {
                    ExceptionUtilUI.DisplayOrReportException(this, e);
                    return;
                }
                if (picker.ShowDialog(this) == DialogResult.Cancel)
                    return;
                var server = picker.FolderBrowser.GetActiveServer();
                if (server == null || string.IsNullOrEmpty(picker.SelectedPath))
                    return;
                folderUri = new Uri(server.URI, picker.SelectedPath.Trim('/'));
            }

            // A document that starts audit logging gets a new identity, as when the check box turns it on
            var dataSettings = _skylineWindow.DocumentUI.Settings.DataSettings;
            var documentGuid = dataSettings.AuditLogging ? dataSettings.DocumentGuid : Guid.NewGuid().ToString();
            try
            {
                using var longWaitDlg = new LongWaitDlg();
                longWaitDlg.PerformWork(this, 800, () => recorder.CheckFolder(folderUri, documentGuid));
                if (longWaitDlg.IsCanceled)
                    return;
            }
            catch (Exception e)
            {
                if (ExceptionUtil.IsProgrammingDefect(e))
                    throw;
                MessageDlg.ShowWithException(this, TextUtil.LineSeparate(
                    string.Format(AuditLogStrings.AuditLogForm_RecordOnPanorama_The_audit_log_cannot_be_recorded_in_the_Panorama_folder__0__, folderUri),
                    e.Message), e);
                return;
            }

            ChangeAuditLogPanoramaUri(folderUri, documentGuid);
        }

        /// <summary>
        /// Unbinds the document from its Panorama folder after the user confirms. The folder keeps what it recorded,
        /// and the audit log records the change.
        /// </summary>
        public void StopRecordingOnPanorama()
        {
            var folderUri = _skylineWindow.DocumentUI.Settings.DataSettings.AuditLogPanoramaUri;
            if (folderUri == null)
                return;
            if (MultiButtonMsgDlg.Show(this,
                    string.Format(AuditLogStrings.AuditLogForm_StopRecordingOnPanorama_Saves_of_this_document_will_no_longer_be_recorded_in_the_Panorama_folder__0___The_folder_keeps_what_it_has_already_recorded__Do_you_want_to_stop_recording_, folderUri),
                    MessageBoxButtons.YesNo) != DialogResult.Yes)
            {
                return;
            }
            ChangeAuditLogPanoramaUri(null, null);
        }

        private void ChangeAuditLogPanoramaUri(Uri folderUri, string documentGuid)
        {
            var recordingChange = folderUri != null
                ? new MessageInfo(nameof(AuditLogMessages.started_recording_on_panorama), _skylineWindow.DocumentUI.DocumentType, folderUri.ToString())
                : new MessageInfo(nameof(AuditLogMessages.stopped_recording_on_panorama), _skylineWindow.DocumentUI.DocumentType,
                    _skylineWindow.DocumentUI.Settings.DataSettings.AuditLogPanoramaUri?.ToString());
            _skylineWindow.ModifyDocument(string.Empty,
                doc =>
                {
                    var dataSettings = doc.Settings.DataSettings;
                    if (folderUri != null && !dataSettings.AuditLogging)
                        dataSettings = dataSettings.ChangeAuditLogging(true).ChangeDocumentGuid(documentGuid);
                    return doc.ChangeSettings(doc.Settings.ChangeDataSettings(dataSettings.ChangeAuditLogPanoramaUri(folderUri)));
                },
                docPair => AuditLogEntry.SettingsLogFunction(docPair).ChangeUndoRedo(recordingChange).ChangeSummary(recordingChange));
        }

        private void recordOnPanoramaButton_Click(object sender, EventArgs e)
        {
            if (AuditLogPanoramaRecorder.IsBound(_skylineWindow.DocumentUI))
                StopRecordingOnPanorama();
            else
                RecordOnPanorama();
        }

        private void UpdateRecordOnPanoramaButton()
        {
            var folderUri = _skylineWindow.DocumentUI.Settings.DataSettings.AuditLogPanoramaUri;
            _recordOnPanoramaButton.Text = folderUri == null
                ? AuditLogStrings.AuditLogForm_UpdateRecordOnPanoramaButton_Record_on_Panorama___
                : AuditLogStrings.AuditLogForm_UpdateRecordOnPanoramaButton_Stop_Recording_on_Panorama___;
            _recordOnPanoramaButton.ToolTipText = folderUri?.ToString();
        }

        /// <summary>
        /// The signatures on the latest signed state recorded on Panorama, and whether the document changed since.
        /// </summary>
        public string SignatureStatusText => _signatureStatusLabel.Text;

        private void UpdateSignatureStatus()
        {
            var status = _skylineWindow.AuditLogSignatureStatus;
            _signatureStatusLabel.Text = status?.ToString() ?? string.Empty;
            _signatureStatusLabel.ForeColor = status != null && status.ChangedSinceSigned ? Color.Red : SystemColors.ControlText;
        }

        private void _skylineWindow_AuditLogSignatureStatusChanged(object sender, EventArgs e)
        {
            UpdateSignatureStatus();
        }

        private void _clearLogButton_Click(object sender, EventArgs e)
        {
            _skylineWindow.ClearAuditLog();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);

            _skylineWindow.DocumentUIChangedEvent += _skylineWindow_DocumentUIChangedEvent;
            _skylineWindow.AuditLogSignatureStatusChanged += _skylineWindow_AuditLogSignatureStatusChanged;
            _skylineWindow.RefreshAuditLogSignatureStatus();
            BindingListSource.ListChanged += BindingListSource_ListChanged;
            //_clearLogButton.Click += _clearLogButton_Click;
            _enableAuditLogging.Click += enableAuditLogging_Click;
            _recordOnPanoramaButton.Click += recordOnPanoramaButton_Click;
            DataGridView.RowPrePaint += DataGridView_RowPrePaint;
        }

        private void _skylineWindow_DocumentUIChangedEvent(object sender, Model.DocumentChangedEventArgs e)
        {
            _enableAuditLogging.Checked = ((SkylineWindow) sender).DocumentUI.Settings.DataSettings.AuditLogging;
            UpdateRecordOnPanoramaButton();
            UpdateSignatureStatus();
        }

        void DataGridView_RowPrePaint(object sender, DataGridViewRowPrePaintEventArgs e)
        {
            var rowItem = DataGridView.Rows[e.RowIndex].DataBoundItem as RowItem;
            if (rowItem == null)
                return;

            var auditLogRow = rowItem.Value as AuditLogRow;
            if (auditLogRow == null || rowItem.RowKey.Length == 0 || !rowItem.RowKey.Last.Key.Equals(PropertyPath.Root.Property(@"Details").LookupAllItems()))
                return;

            if ((int)rowItem.RowKey.Last.Value == 0)
                DataGridView.Rows[e.RowIndex].DefaultCellStyle.BackColor = Color.LightGray;
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            DataGridView.RowPrePaint -= DataGridView_RowPrePaint;
            _enableAuditLogging.CheckedChanged -= enableAuditLogging_Click;
            _recordOnPanoramaButton.Click -= recordOnPanoramaButton_Click;
            //_clearLogButton.Click -= _clearLogButton_Click;
            BindingListSource.ListChanged -= BindingListSource_ListChanged;
            _skylineWindow.DocumentUIChangedEvent -= _skylineWindow_DocumentUIChangedEvent;
            _skylineWindow.AuditLogSignatureStatusChanged -= _skylineWindow_AuditLogSignatureStatusChanged;

            base.OnHandleDestroyed(e);
        }

        void BindingListSource_ListChanged(object sender, System.ComponentModel.ListChangedEventArgs e)
        {
            if (ViewInfo != null && ViewInfo.ViewGroup != null)
                Settings.Default.AuditLogView = ViewInfo.ViewGroup.Id.ViewName(ViewInfo.Name).ToString();
        }

        private static ViewInfo CreateAuditLogViewInfo(SkylineDataSchema dataSchema, string name, params string[] columnNames)
        {
            var columnDescriptor = ColumnDescriptor.RootColumn(dataSchema, typeof(AuditLogRow));
            var viewSpec = new ViewSpec().SetName(name).SetRowType(columnDescriptor.PropertyType);
            var columns = columnNames.Select(c => new ColumnSpec(PropertyPath.Parse(c)));

            viewSpec = viewSpec.SetSublistId(PropertyPath.Root.Property(@"Details").LookupAllItems());
            viewSpec = viewSpec.SetColumns(columns);

            return new ViewInfo(columnDescriptor, viewSpec).ChangeViewGroup(ViewGroup.BUILT_IN);
        }

        public static AuditLogForm MakeAuditLogForm(SkylineWindow skylineWindow)
        {
            var dataSchema = new SkylineWindowDataSchema(skylineWindow);
            var viewInfos = new[]
            {
                CreateAuditLogViewInfo(dataSchema, AuditLogStrings.AuditLogForm_MakeAuditLogForm_Undo_Redo, @"Time", @"UndoRedoMessage", @"Reason"),
                CreateAuditLogViewInfo(dataSchema, AuditLogStrings.AuditLogForm_MakeAuditLogForm_Summary, @"Time", @"SummaryMessage", @"Reason"),
                CreateAuditLogViewInfo(dataSchema, AuditLogStrings.AuditLogForm_MakeAuditLogForm_All_Info, @"Time", @"Details!*.AllInfoMessage", @"Reason")
            };

            var rowSource = new AuditLogRowSource(dataSchema);
            var rowSourceInfo = new RowSourceInfo(typeof(AuditLogRow), rowSource, viewInfos);
            var viewContext = new SkylineViewContext(dataSchema, new[] { rowSourceInfo });

            return new AuditLogForm(viewContext, viewInfos[2].Name);
        }

        private class AuditLogRowSource : SkylineObjectList<AuditLogRow>
        {
            public AuditLogRowSource(SkylineDataSchema dataSchema) : base(dataSchema)
            {
            }

            private static AuditLogRow GetRow(AuditLogEntry entry, SkylineDataSchema skylineDataSchema, int id)
            {
                return new AuditLogRow(skylineDataSchema, entry, id);
            }

            public override IEnumerable GetItems()
            {
                return DataSchema.Document.AuditLog.AuditLogEntries.Enumerate().Select((e, i) => GetRow(e, DataSchema, i + 1));
            }
        }
    }
}

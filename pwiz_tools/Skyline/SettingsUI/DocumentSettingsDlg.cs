/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2015 University of Washington - Seattle, WA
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
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Controls.Editor;
using pwiz.Common.SystemUtil;
using pwiz.PanoramaClient;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Controls.Databinding;
using pwiz.Skyline.Controls.GroupComparison;
using pwiz.Skyline.Controls.Lists;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.MetadataExtraction;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Lists;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.SettingsUI
{
    public partial class DocumentSettingsDlg : FormEx
    {
        public enum TABS { annotations, metadata_rules, lists, group_comparisons, reports, audit_log }
        private readonly SettingsListBoxDriver<AnnotationDef> _annotationsListBoxDriver;
        private readonly SettingsListBoxDriver<GroupComparisonDef> _groupComparisonsListBoxDriver;
        private readonly SettingsListBoxDriver<ListData> _listsListBoxDriver;
        private readonly SettingsListBoxDriver<MetadataRuleSet> _metadataRuleSetsListBoxDriver;
        private DataSettings _originalSettings;
        private readonly SkylineWindow _skylineWindow;
        private int? _auditLogMaxFileMegabytes;
        private Uri _panoramaFolderUri;
        // A document that starts audit logging gets a new identity
        private readonly string _newDocumentGuid = Guid.NewGuid().ToString();

        public DocumentSettingsDlg(SkylineWindow documentContainer)
        {
            InitializeComponent();
            Icon = ImageResources.Skyline;
            DocumentContainer = _skylineWindow = documentContainer;
            var dataSettings = DocumentContainer.Document.Settings.DataSettings;
            _annotationsListBoxDriver = new SettingsListBoxDriver<AnnotationDef>(
                checkedListBoxAnnotations, Settings.Default.AnnotationDefList);
            _annotationsListBoxDriver.LoadList(dataSettings.AnnotationDefs);
            _groupComparisonsListBoxDriver = new SettingsListBoxDriver<GroupComparisonDef>(
                checkedListBoxGroupComparisons, Settings.Default.GroupComparisonDefList);
            _groupComparisonsListBoxDriver.LoadList(dataSettings.GroupComparisonDefs);
            var listDataList = new ListDefList().ChangeAddRange(Settings.Default.ListDefList.Concat(dataSettings.Lists));
            _listsListBoxDriver = new SettingsListBoxDriver<ListData>(
                checkedListBoxLists, listDataList);
            _listsListBoxDriver.LoadList(dataSettings.Lists);
            var dataSchema = new SkylineDataSchema(documentContainer, DataSchemaLocalizer.INVARIANT);
            chooseViewsControl.ViewContext = new SkylineViewContext(dataSchema, new RowSourceInfo[0]);
            chooseViewsControl.ShowCheckboxes = true;
            chooseViewsControl.CheckedViews = dataSettings.ViewSpecList.ViewSpecs.Select(
                viewSpec => PersistedViews.MainGroup.Id.ViewName(viewSpec.Name));
            _metadataRuleSetsListBoxDriver = new SettingsListBoxDriver<MetadataRuleSet>(checkedListBoxRuleSets, Settings.Default.MetadataRuleSets);
            _metadataRuleSetsListBoxDriver.LoadList(dataSettings.MetadataRuleSets);
            _originalSettings = dataSettings;
            var auditLogSettings = dataSettings.AuditLogSettings ?? AuditLogSettings.DEFAULT;
            _auditLogMaxFileMegabytes = auditLogSettings.MaxFileMegabytes;
            textMaxFileMegabytes.Text = _auditLogMaxFileMegabytes?.ToString(LocalizationHelper.CurrentCulture) ?? string.Empty;
            _panoramaFolderUri = auditLogSettings.PanoramaUri;
            cbVerifyWithPanorama.Checked = _panoramaFolderUri != null;
            cbRememberFiles.Checked = auditLogSettings.RememberFiles;
            cbHashResultsFiles.Checked = auditLogSettings.HashResultsFiles;
            cbEnableAuditLogging.Checked = dataSettings.AuditLogging;
            UpdateAuditLogControls();
            UpdateSignatureStatus();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _skylineWindow.AuditLogSignatureStatusChanged += SkylineWindow_AuditLogSignatureStatusChanged;
            _skylineWindow.RefreshAuditLogSignatureStatus();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            _skylineWindow.AuditLogSignatureStatusChanged -= SkylineWindow_AuditLogSignatureStatusChanged;
            base.OnHandleDestroyed(e);
        }

        public IDocumentUIContainer DocumentContainer { get; private set; }

        public DataSettings GetDataSettings(DataSettings dataSettings)
        {
            var selectedViews = new HashSet<string>(chooseViewsControl.CheckedViews
                .Where(viewName=>viewName.GroupId.Equals(PersistedViews.MainGroup.Id))
                .Select(viewName=>viewName.Name));
            var viewSpecs = Settings.Default.PersistedViews.GetViewSpecList(PersistedViews.MainGroup.Id)
                .Filter(view => selectedViews.Contains(view.Name));
            if (EnableAuditLogging && !dataSettings.AuditLogging)
                dataSettings = dataSettings.ChangeDocumentGuid(_newDocumentGuid);
            var auditLogSettings = EnableAuditLogging
                ? AuditLogSettings.DEFAULT.ChangePanoramaUri(AuditLogPanoramaUri)
                    .ChangeRememberFiles(RememberFiles)
                    .ChangeMaxFileMegabytes(_auditLogMaxFileMegabytes)
                    .ChangeHashResultsFiles(HashResultsFiles)
                : null;
            return dataSettings.ChangeAnnotationDefs(_annotationsListBoxDriver.Chosen)
                .ChangeGroupComparisonDefs(_groupComparisonsListBoxDriver.Chosen)
                .ChangeViewSpecList(viewSpecs)
                .ChangeListDefs(_listsListBoxDriver.Chosen)
                .ChangeExtractedMetadata(_metadataRuleSetsListBoxDriver.Chosen)
                .ChangeAuditLogSettings(auditLogSettings);
        }

        private void btnAddAnnotation_Click(object sender, System.EventArgs e)
        {
            AddAnnotation();
        }

        public void AddAnnotation()
        {
            using (var editDlg = new DefineAnnotationDlg(Settings.Default.AnnotationDefList))
            {
                if (editDlg.ShowDialog(this) == DialogResult.OK)
                {
                    var chosen = _annotationsListBoxDriver.Chosen.ToList();
                    var annotationDef = editDlg.GetAnnotationDef();
                    chosen.Add(annotationDef);
                    Settings.Default.AnnotationDefList = Settings.Default.AnnotationDefList.ChangeAdd(annotationDef);
                    _annotationsListBoxDriver.LoadList(chosen);
                }
            }
        }

        private void btnEditAnnotationList_Click(object sender, System.EventArgs e)
        {
            EditAnnotationList();
        }

        public void EditAnnotationList()
        {
            _annotationsListBoxDriver.EditList();
        }

        public CheckedListBox AnnotationsCheckedListBox { get { return checkedListBoxAnnotations; }}

        private void btnAddGroupComparison_Click(object sender, System.EventArgs e)
        {
            AddGroupComparison();
        }

        public void AddGroupComparison()
        {
            using (var editDlg = new EditGroupComparisonDlg(
                DocumentContainer,
                GroupComparisonDef.EMPTY,
                Settings.Default.GroupComparisonDefList))
            {
                if (editDlg.ShowDialog(this) == DialogResult.OK)
                {
                    var chosen = _groupComparisonsListBoxDriver.Chosen.ToList();
                    Settings.Default.GroupComparisonDefList = Settings.Default.GroupComparisonDefList.ChangeAdd(editDlg.GroupComparisonDef);
                    chosen.Add(editDlg.GroupComparisonDef);
                    _groupComparisonsListBoxDriver.LoadList(chosen);
                }
            }
        }

        public CheckedListBox GroupComparisonsCheckedListBox { get { return checkedListBoxGroupComparisons; } }

        private void btnEditGroupComparisonList_Click(object sender, System.EventArgs e)
        {
            EditGroupComparisonList();
        }

        public void EditGroupComparisonList()
        {
            _groupComparisonsListBoxDriver.EditList(DocumentContainer);
        }

        private void btnOK_Click(object sender, System.EventArgs e)
        {
            OkDialog();
        }

        public void OkDialog()
        {
            if (!ValidateAuditLogSettings())
                return;

            var chosenLists = new HashSet<string>(_listsListBoxDriver.Chosen.Select(data => data.ListName));
            var removedListsWithData = DocumentContainer.Document.Settings.DataSettings.Lists
                .Where(list => !chosenLists.Contains(list.ListName) && list.RowCount > 0).ToArray();
            if (removedListsWithData.Any())
            {
                string message;
                if (removedListsWithData.Length == 1)
                {
                    var list = removedListsWithData[0];
                    message = string.Format(
                        SettingsUIResources.DocumentSettingsDlg_OkDialog_The_list___0___has__1__items_in_it__If_you_remove_that_list_from_your_document__those_items_will_be_deleted__Are_you_sure_you_want_to_delete_those_items_from_that_list_,
                        list.ListName, list.RowCount);
                }
                else
                {
                    message = TextUtil.LineSeparate(new[]
                        {
                            SettingsUIResources.DocumentSettingsDlg_OkDialog_The_following_lists_have_items_in_them_which_will_be_deleted_when_you_remove_the_lists_from_your_document_
                        }
                        .Concat(removedListsWithData.Select(list =>
                            string.Format(SettingsUIResources.DocumentSettingsDlg_OkDialog_List___0___with__1__items, list.ListName, list.RowCount)))
                        .Concat(new[]{SettingsUIResources.DocumentSettingsDlg_OkDialog_Are_you_sure_you_want_to_delete_those_items_from_those_lists_}));
                }
                if (MultiButtonMsgDlg.Show(this, message, MultiButtonMsgDlg.BUTTON_OK) == DialogResult.Cancel)
                {
                    return;
                }
            }

            if (!ValidateMetadataRules())
            {
                return;
            }

            Settings.Default.ListDefList = Settings.Default.ListDefList.ChangeItems(_listsListBoxDriver.List.Select(list=>list.DeleteAllRows()));

            DialogResult = DialogResult.OK;
        }

        public void EditMetadataRuleList()
        {
            _metadataRuleSetsListBoxDriver.EditList(GetDocumentForEditor());
        }

        public bool ValidateMetadataRules()
        {
            var newDataSettings = GetDataSettings(DocumentContainer.DocumentUI.Settings.DataSettings);
            if (!newDataSettings.MetadataRuleSets.Any() || Equals(_originalSettings, newDataSettings))
            {
                return true;
            }
            var document = DocumentContainer.DocumentUI;
            document = document.ChangeSettings(document.Settings.ChangeDataSettings(newDataSettings));
            MetadataExtractor.ApplyRules(document, null, out CommonException<MetadataExtractor.RuleError> error);
            if (error != null)
            {
                string message =
                    string.Format(
                        SettingsUIResources.DocumentSettingsDlg_ValidateMetadataRules_An_error_occurred_while_applying_the_rule___0____Do_you_want_to_continue_with_the_change_to_the_Document_Settings_,
                        error.ExceptionDetail.RuleName);
                var alertDlg = new AlertDlg(message, MessageBoxButtons.OKCancel) { Exception = error };
                if (alertDlg.ShowAndDispose(this) == DialogResult.Cancel)
                {
                    return false;
                }
            }

            return true;
        }

        private bool ValidateAuditLogSettings()
        {
            if (EnableAuditLogging && VerifyWithPanorama && _panoramaFolderUri == null)
            {
                SelectTab(TABS.audit_log);
                MessageDlg.Show(this, AuditLogStrings.DocumentSettingsDlg_ValidateAuditLogSettings_Choose_a_Panorama_folder_to_verify_the_audit_log_with_);
                btnBrowsePanoramaFolder.Focus();
                return false;
            }
            if (!ConfirmStopRecording())
                return false;
            if (!EnableAuditLogging)
            {
                if (!_originalSettings.AuditLogging || _skylineWindow.DocumentUI.AuditLog.AuditLogEntries.IsRoot)
                    return true;
                using var dlg = new AlertDlg(
                    AuditLogStrings.AuditLogForm_EnableAuditLogging_This_will_clear_the_audit_log_and_delete_it_permanently_once_the_document_gets_saved__Do_you_want_to_proceed_,
                    MessageBoxButtons.YesNo);
                return dlg.ShowDialog(this) == DialogResult.Yes;
            }
            if (!RememberFiles)
                return true;

            int? maxFileMegabytes = null;
            if (!string.IsNullOrWhiteSpace(textMaxFileMegabytes.Text))
            {
                if (!new MessageBoxHelper(this).ValidateNumberTextBox(textMaxFileMegabytes, 0, null, out var value))
                    return false;
                maxFileMegabytes = value;
            }
            _auditLogMaxFileMegabytes = maxFileMegabytes;
            return true;
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool EnableAuditLogging
        {
            get { return cbEnableAuditLogging.Checked; }
            set { cbEnableAuditLogging.Checked = value; }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool RememberFiles
        {
            get { return cbRememberFiles.Checked; }
            set { cbRememberFiles.Checked = value; }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool HashResultsFiles
        {
            get { return cbHashResultsFiles.Checked; }
            set { cbHashResultsFiles.Checked = value; }
        }

        /// <summary>
        /// The size of the largest file to remember, as text, or blank if there is no limit.
        /// </summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string MaxFileMegabytesText
        {
            get { return textMaxFileMegabytes.Text; }
            set { textMaxFileMegabytes.Text = value; }
        }

        /// <summary>
        /// The Panorama folder that will record every save once the user clicks OK, or null (21 CFR Part 11).
        /// </summary>
        public Uri AuditLogPanoramaUri { get { return VerifyWithPanorama ? _panoramaFolderUri : null; } }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool VerifyWithPanorama
        {
            get { return cbVerifyWithPanorama.Checked; }
            set { cbVerifyWithPanorama.Checked = value; }
        }

        /// <summary>
        /// The signatures on the latest signed state recorded on Panorama, and whether the document changed since.
        /// </summary>
        public string SignatureStatusText { get { return labelSignatureStatus.Text; } }

        /// <summary>
        /// Creates the folder picker over the saved Panorama servers. Tests replace it to show folders without a server.
        /// </summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Func<IList<PanoramaServer>, PanoramaDirectoryPicker> FolderPickerFactory { get; set; } =
            servers => new PanoramaDirectoryPicker(servers.ToList(), null);

        private void cbEnableAuditLogging_CheckedChanged(object sender, EventArgs e)
        {
            if (!EnableAuditLogging && AuditLogPanoramaUri != null)
            {
                MessageDlg.Show(this, AuditLogStrings.AuditLogForm_EnableAuditLogging_This_document_s_audit_log_is_recorded_on_Panorama__Turn_off_Panorama_verification_in_Document_Settings_before_turning_off_audit_logging_);
                EnableAuditLogging = true;
            }
            UpdateAuditLogControls();
        }

        private void cbVerifyWithPanorama_CheckedChanged(object sender, EventArgs e)
        {
            UpdateAuditLogControls();
        }

        private void cbRememberFiles_CheckedChanged(object sender, EventArgs e)
        {
            UpdateAuditLogControls();
        }

        private void btnBrowsePanoramaFolder_Click(object sender, EventArgs e)
        {
            BrowsePanoramaFolder();
        }

        /// <summary>
        /// Lets the user pick a Panorama folder that can record every save.
        /// </summary>
        public void BrowsePanoramaFolder()
        {
            var recorder = _skylineWindow.AuditLogRecorderFactory();
            if (!recorder.Servers.Any(server => server.HasUserAccount()))
            {
                if (!_skylineWindow.EnsurePanoramaServerWithAccount(this, AuditLogStrings.DocumentSettingsDlg_BrowsePanoramaFolder_There_are_no_Panorama_servers_in_your_settings_))
                    return;
                recorder = _skylineWindow.AuditLogRecorderFactory();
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
                // The server gives folder names as they appear to the user, for example with spaces
                var folderNames = picker.SelectedPath.Trim('/').Split('/');
                folderUri = new Uri(server.URI, string.Join(@"/", folderNames.Select(Uri.EscapeDataString)));
            }

            var documentGuid = _originalSettings.AuditLogging ? _originalSettings.DocumentGuid : _newDocumentGuid;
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
                    string.Format(AuditLogStrings.DocumentSettingsDlg_BrowsePanoramaFolder_The_audit_log_cannot_be_recorded_in_the_Panorama_folder__0__, folderUri),
                    e.Message), e);
                return;
            }

            _panoramaFolderUri = folderUri;
            UpdateAuditLogControls();
        }

        /// <summary>
        /// Asks the user whether to stop recording, if that is what clicking OK would do. The folder keeps what it recorded.
        /// </summary>
        private bool ConfirmStopRecording()
        {
            return _originalSettings.AuditLogSettings?.PanoramaUri == null || AuditLogPanoramaUri != null ||
                   MultiButtonMsgDlg.Show(this,
                       string.Format(AuditLogStrings.DocumentSettingsDlg_ConfirmStopRecording_Saves_of_this_document_will_no_longer_be_recorded_in_the_Panorama_folder__0___The_folder_keeps_what_it_has_already_recorded__Do_you_want_to_stop_recording_, _originalSettings.AuditLogSettings.PanoramaUri),
                       MessageBoxButtons.YesNo) == DialogResult.Yes;
        }

        private void UpdateAuditLogControls()
        {
            textPanoramaFolder.Text = _panoramaFolderUri?.ToString() ?? string.Empty;
            groupBoxPanorama.Enabled = groupBoxFiles.Enabled = EnableAuditLogging;
            labelPanoramaFolder.Enabled = textPanoramaFolder.Enabled = btnBrowsePanoramaFolder.Enabled = VerifyWithPanorama;
            labelMaxFileMegabytes.Enabled = textMaxFileMegabytes.Enabled = labelNoLimit.Enabled = RememberFiles;
        }

        private void UpdateSignatureStatus()
        {
            var status = _skylineWindow.AuditLogSignatureStatus;
            labelSignatureStatus.Text = status?.ToString() ?? string.Empty;
            labelSignatureStatus.ForeColor = status != null && status.ChangedSinceSigned ? Color.Red : SystemColors.ControlText;
        }

        private void SkylineWindow_AuditLogSignatureStatusChanged(object sender, EventArgs e)
        {
            UpdateSignatureStatus();
        }

        public TabControl GetTabControl()
        {
            return tabControl;
        }

        public void SelectTab(TABS tab)
        {
            tabControl.SelectedIndex = (int) tab;
        }

        public ChooseViewsControl ChooseViewsControl { get { return chooseViewsControl; } }

        private void btnAddList_Click(object sender, System.EventArgs e)
        {
            AddList();
        }

        public void AddList()
        {
            using (var editDlg = new ListDesigner(ListData.EMPTY, _listsListBoxDriver.List))
            {
                if (editDlg.ShowDialog(this) == DialogResult.OK)
                {
                    var chosen = _listsListBoxDriver.Chosen.ToList();
                    var listDef = editDlg.GetListDef();
                    chosen.Add(listDef);
                    _listsListBoxDriver.List = (SettingsList<ListData>) _listsListBoxDriver.List.ChangeItemsWith(items => items.Add(listDef));
                    _listsListBoxDriver.LoadList(chosen);
                }
            }
            
        }

        private void btnManageLists_Click(object sender, System.EventArgs e)
        {
            ManageListDefs();
        }

        public void ManageListDefs()
        {
            _listsListBoxDriver.EditList();
        }

        private void btnEditReportList_Click(object sender, System.EventArgs e)
        {
            EditReportList();
        }

        public void EditReportList()
        {
            var dataSchema = new SkylineDataSchema(DocumentContainer, SkylineDataSchema.GetLocalizedSchemaLocalizer());
            var viewContext = new DocumentGridViewContext(dataSchema) {EnablePreview = true};
            using (var manageViewsForm = new ManageViewsForm(viewContext))
            {
                manageViewsForm.ShowDialog(this);
            }
        }

        private void btnAddReport_Click(object sender, System.EventArgs e)
        {
            NewReport();
        }

        public void NewReport()
        {
            var dataSchema = SkylineWindowDataSchema.FromDocumentContainer(DocumentContainer);
            var viewContext = new DocumentGridViewContext(dataSchema) { EnablePreview = true };
            var newView = viewContext.NewView(this, PersistedViews.MainGroup);
            if (newView != null)
            {
                chooseViewsControl.SelectView(newView.Name);
                chooseViewsControl.CheckedViews = chooseViewsControl.CheckedViews
                    .Append(PersistedViews.MainGroup.Id.ViewName(newView.Name));
            }
        }

        public void AddMetadataRule()
        {
            using (var editDlg = new MetadataRuleSetEditor(GetDocumentForEditor(), new MetadataRuleSet(typeof(ResultFile)),
                Settings.Default.MetadataRuleSets))
            {
                if (editDlg.ShowDialog(this) == DialogResult.OK)
                {
                    var chosen = _metadataRuleSetsListBoxDriver.Chosen.ToList();
                    Settings.Default.MetadataRuleSets = Settings.Default.MetadataRuleSets.ChangeAdd(editDlg.MetadataRuleSet);
                    chosen.Add(editDlg.MetadataRuleSet);
                    _metadataRuleSetsListBoxDriver.LoadList(chosen);
                }
            }
        }

        private void btnAddMetadataRule_Click(object sender, System.EventArgs e)
        {
            AddMetadataRule();
        }

        private void btnEditMetadataRuleList_Click(object sender, System.EventArgs e)
        {
            EditMetadataRuleList();
        }

        /// <summary>
        /// Returns a document whose data settings have all of the annotations from the Settings.Default,
        /// so that users can define rules which use annotations that have not yet
        /// been added to the document (this unfortunately cannot be used with the Group Comparison editor because
        /// the Group Comparison Preview really wants to interact with the SkylineWindow and give the user the full
        /// experience of a Document Grid).
        /// </summary>
        public SrmDocument GetDocumentForEditor()
        {
            var document = DocumentContainer.Document;
            var annotationDefs = new MappedList<string, AnnotationDef>();
            annotationDefs.AddRange(document.Settings.DataSettings.AnnotationDefs);
            annotationDefs.AddRange(Settings.Default.AnnotationDefList);
            if (!annotationDefs.SequenceEqual(document.Settings.DataSettings.AnnotationDefs))
            {
                document = document.ChangeSettingsNoDiff(
                    document.Settings.ChangeDataSettings(
                        document.Settings.DataSettings.ChangeAnnotationDefs(annotationDefs)));
            }

            return document;
        }
    }
}

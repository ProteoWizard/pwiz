namespace pwiz.Skyline.SettingsUI
{
    partial class DocumentSettingsDlg
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            this.components = new System.ComponentModel.Container();
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(DocumentSettingsDlg));
            this.tabControl = new System.Windows.Forms.TabControl();
            this.tabPageAnnotations = new System.Windows.Forms.TabPage();
            this.btnAddAnnotation = new System.Windows.Forms.Button();
            this.label1 = new System.Windows.Forms.Label();
            this.btnEditAnnotationList = new System.Windows.Forms.Button();
            this.checkedListBoxAnnotations = new System.Windows.Forms.CheckedListBox();
            this.tabPageResultFileRules = new System.Windows.Forms.TabPage();
            this.btnAddMetadataRuleSet = new System.Windows.Forms.Button();
            this.btnEditMetadataRuleSetList = new System.Windows.Forms.Button();
            this.lblMetadataRulesDescription = new System.Windows.Forms.Label();
            this.checkedListBoxRuleSets = new System.Windows.Forms.CheckedListBox();
            this.tabPageLists = new System.Windows.Forms.TabPage();
            this.lblListsDescription = new System.Windows.Forms.Label();
            this.btnAddList = new System.Windows.Forms.Button();
            this.btnManageLists = new System.Windows.Forms.Button();
            this.checkedListBoxLists = new System.Windows.Forms.CheckedListBox();
            this.tabPageGroupComparisons = new System.Windows.Forms.TabPage();
            this.lblGroupComparisonsDescription = new System.Windows.Forms.Label();
            this.btnAddGroupComparison = new System.Windows.Forms.Button();
            this.btnEditGroupComparisonList = new System.Windows.Forms.Button();
            this.checkedListBoxGroupComparisons = new System.Windows.Forms.CheckedListBox();
            this.tabPageReports = new System.Windows.Forms.TabPage();
            this.btnAddReport = new System.Windows.Forms.Button();
            this.btnEditReportList = new System.Windows.Forms.Button();
            this.labelReports = new System.Windows.Forms.Label();
            this.chooseViewsControl = new pwiz.Common.DataBinding.Controls.Editor.ChooseViewsControl();
            this.tabPageAuditLog = new System.Windows.Forms.TabPage();
            this.cbEnableAuditLogging = new System.Windows.Forms.CheckBox();
            this.groupBoxPanorama = new System.Windows.Forms.GroupBox();
            this.cbVerifyWithPanorama = new System.Windows.Forms.CheckBox();
            this.labelPanoramaFolder = new System.Windows.Forms.Label();
            this.textPanoramaFolder = new System.Windows.Forms.TextBox();
            this.btnBrowsePanoramaFolder = new System.Windows.Forms.Button();
            this.labelSignatureStatus = new System.Windows.Forms.Label();
            this.groupBoxFiles = new System.Windows.Forms.GroupBox();
            this.cbRememberFiles = new System.Windows.Forms.CheckBox();
            this.labelMaxFileMegabytes = new System.Windows.Forms.Label();
            this.textMaxFileMegabytes = new System.Windows.Forms.TextBox();
            this.labelNoLimit = new System.Windows.Forms.Label();
            this.cbHashResultsFiles = new System.Windows.Forms.CheckBox();
            this.helpTip = new System.Windows.Forms.ToolTip(this.components);
            this.btnCancel = new System.Windows.Forms.Button();
            this.btnOK = new System.Windows.Forms.Button();
            this.tabControl.SuspendLayout();
            this.tabPageAnnotations.SuspendLayout();
            this.tabPageResultFileRules.SuspendLayout();
            this.tabPageLists.SuspendLayout();
            this.tabPageGroupComparisons.SuspendLayout();
            this.tabPageReports.SuspendLayout();
            this.tabPageAuditLog.SuspendLayout();
            this.groupBoxPanorama.SuspendLayout();
            this.groupBoxFiles.SuspendLayout();
            this.SuspendLayout();
            // 
            // tabControl
            // 
            resources.ApplyResources(this.tabControl, "tabControl");
            this.tabControl.Controls.Add(this.tabPageAnnotations);
            this.tabControl.Controls.Add(this.tabPageResultFileRules);
            this.tabControl.Controls.Add(this.tabPageLists);
            this.tabControl.Controls.Add(this.tabPageGroupComparisons);
            this.tabControl.Controls.Add(this.tabPageReports);
            this.tabControl.Controls.Add(this.tabPageAuditLog);
            this.tabControl.Name = "tabControl";
            this.tabControl.SelectedIndex = 0;
            // 
            // tabPageAnnotations
            // 
            this.tabPageAnnotations.Controls.Add(this.btnAddAnnotation);
            this.tabPageAnnotations.Controls.Add(this.label1);
            this.tabPageAnnotations.Controls.Add(this.btnEditAnnotationList);
            this.tabPageAnnotations.Controls.Add(this.checkedListBoxAnnotations);
            resources.ApplyResources(this.tabPageAnnotations, "tabPageAnnotations");
            this.tabPageAnnotations.Name = "tabPageAnnotations";
            this.tabPageAnnotations.UseVisualStyleBackColor = true;
            // 
            // btnAddAnnotation
            // 
            resources.ApplyResources(this.btnAddAnnotation, "btnAddAnnotation");
            this.btnAddAnnotation.Name = "btnAddAnnotation";
            this.btnAddAnnotation.UseVisualStyleBackColor = true;
            this.btnAddAnnotation.Click += new System.EventHandler(this.btnAddAnnotation_Click);
            // 
            // label1
            // 
            resources.ApplyResources(this.label1, "label1");
            this.label1.Name = "label1";
            // 
            // btnEditAnnotationList
            // 
            resources.ApplyResources(this.btnEditAnnotationList, "btnEditAnnotationList");
            this.btnEditAnnotationList.Name = "btnEditAnnotationList";
            this.btnEditAnnotationList.UseVisualStyleBackColor = true;
            this.btnEditAnnotationList.Click += new System.EventHandler(this.btnEditAnnotationList_Click);
            // 
            // checkedListBoxAnnotations
            // 
            resources.ApplyResources(this.checkedListBoxAnnotations, "checkedListBoxAnnotations");
            this.checkedListBoxAnnotations.CheckOnClick = true;
            this.checkedListBoxAnnotations.FormattingEnabled = true;
            this.checkedListBoxAnnotations.Name = "checkedListBoxAnnotations";
            // 
            // tabPageResultFileRules
            // 
            this.tabPageResultFileRules.Controls.Add(this.btnAddMetadataRuleSet);
            this.tabPageResultFileRules.Controls.Add(this.btnEditMetadataRuleSetList);
            this.tabPageResultFileRules.Controls.Add(this.lblMetadataRulesDescription);
            this.tabPageResultFileRules.Controls.Add(this.checkedListBoxRuleSets);
            resources.ApplyResources(this.tabPageResultFileRules, "tabPageResultFileRules");
            this.tabPageResultFileRules.Name = "tabPageResultFileRules";
            this.tabPageResultFileRules.UseVisualStyleBackColor = true;
            // 
            // btnAddMetadataRuleSet
            // 
            resources.ApplyResources(this.btnAddMetadataRuleSet, "btnAddMetadataRuleSet");
            this.btnAddMetadataRuleSet.Name = "btnAddMetadataRuleSet";
            this.btnAddMetadataRuleSet.UseVisualStyleBackColor = true;
            this.btnAddMetadataRuleSet.Click += new System.EventHandler(this.btnAddMetadataRule_Click);
            // 
            // btnEditMetadataRuleSetList
            // 
            resources.ApplyResources(this.btnEditMetadataRuleSetList, "btnEditMetadataRuleSetList");
            this.btnEditMetadataRuleSetList.Name = "btnEditMetadataRuleSetList";
            this.btnEditMetadataRuleSetList.UseVisualStyleBackColor = true;
            this.btnEditMetadataRuleSetList.Click += new System.EventHandler(this.btnEditMetadataRuleList_Click);
            // 
            // lblMetadataRulesDescription
            // 
            resources.ApplyResources(this.lblMetadataRulesDescription, "lblMetadataRulesDescription");
            this.lblMetadataRulesDescription.Name = "lblMetadataRulesDescription";
            // 
            // checkedListBoxRuleSets
            // 
            resources.ApplyResources(this.checkedListBoxRuleSets, "checkedListBoxRuleSets");
            this.checkedListBoxRuleSets.CheckOnClick = true;
            this.checkedListBoxRuleSets.FormattingEnabled = true;
            this.checkedListBoxRuleSets.Name = "checkedListBoxRuleSets";
            // 
            // tabPageLists
            // 
            this.tabPageLists.Controls.Add(this.lblListsDescription);
            this.tabPageLists.Controls.Add(this.btnAddList);
            this.tabPageLists.Controls.Add(this.btnManageLists);
            this.tabPageLists.Controls.Add(this.checkedListBoxLists);
            resources.ApplyResources(this.tabPageLists, "tabPageLists");
            this.tabPageLists.Name = "tabPageLists";
            this.tabPageLists.UseVisualStyleBackColor = true;
            // 
            // lblListsDescription
            // 
            resources.ApplyResources(this.lblListsDescription, "lblListsDescription");
            this.lblListsDescription.Name = "lblListsDescription";
            // 
            // btnAddList
            // 
            resources.ApplyResources(this.btnAddList, "btnAddList");
            this.btnAddList.Name = "btnAddList";
            this.btnAddList.UseVisualStyleBackColor = true;
            this.btnAddList.Click += new System.EventHandler(this.btnAddList_Click);
            // 
            // btnManageLists
            // 
            resources.ApplyResources(this.btnManageLists, "btnManageLists");
            this.btnManageLists.Name = "btnManageLists";
            this.btnManageLists.UseVisualStyleBackColor = true;
            this.btnManageLists.Click += new System.EventHandler(this.btnManageLists_Click);
            // 
            // checkedListBoxLists
            // 
            resources.ApplyResources(this.checkedListBoxLists, "checkedListBoxLists");
            this.checkedListBoxLists.CheckOnClick = true;
            this.checkedListBoxLists.FormattingEnabled = true;
            this.checkedListBoxLists.Name = "checkedListBoxLists";
            // 
            // tabPageGroupComparisons
            // 
            this.tabPageGroupComparisons.Controls.Add(this.lblGroupComparisonsDescription);
            this.tabPageGroupComparisons.Controls.Add(this.btnAddGroupComparison);
            this.tabPageGroupComparisons.Controls.Add(this.btnEditGroupComparisonList);
            this.tabPageGroupComparisons.Controls.Add(this.checkedListBoxGroupComparisons);
            resources.ApplyResources(this.tabPageGroupComparisons, "tabPageGroupComparisons");
            this.tabPageGroupComparisons.Name = "tabPageGroupComparisons";
            this.tabPageGroupComparisons.UseVisualStyleBackColor = true;
            // 
            // lblGroupComparisonsDescription
            // 
            resources.ApplyResources(this.lblGroupComparisonsDescription, "lblGroupComparisonsDescription");
            this.lblGroupComparisonsDescription.Name = "lblGroupComparisonsDescription";
            // 
            // btnAddGroupComparison
            // 
            resources.ApplyResources(this.btnAddGroupComparison, "btnAddGroupComparison");
            this.btnAddGroupComparison.Name = "btnAddGroupComparison";
            this.btnAddGroupComparison.UseVisualStyleBackColor = true;
            this.btnAddGroupComparison.Click += new System.EventHandler(this.btnAddGroupComparison_Click);
            // 
            // btnEditGroupComparisonList
            // 
            resources.ApplyResources(this.btnEditGroupComparisonList, "btnEditGroupComparisonList");
            this.btnEditGroupComparisonList.Name = "btnEditGroupComparisonList";
            this.btnEditGroupComparisonList.UseVisualStyleBackColor = true;
            this.btnEditGroupComparisonList.Click += new System.EventHandler(this.btnEditGroupComparisonList_Click);
            // 
            // checkedListBoxGroupComparisons
            // 
            resources.ApplyResources(this.checkedListBoxGroupComparisons, "checkedListBoxGroupComparisons");
            this.checkedListBoxGroupComparisons.CheckOnClick = true;
            this.checkedListBoxGroupComparisons.FormattingEnabled = true;
            this.checkedListBoxGroupComparisons.Name = "checkedListBoxGroupComparisons";
            // 
            // tabPageReports
            // 
            this.tabPageReports.Controls.Add(this.btnAddReport);
            this.tabPageReports.Controls.Add(this.btnEditReportList);
            this.tabPageReports.Controls.Add(this.labelReports);
            this.tabPageReports.Controls.Add(this.chooseViewsControl);
            resources.ApplyResources(this.tabPageReports, "tabPageReports");
            this.tabPageReports.Name = "tabPageReports";
            this.tabPageReports.UseVisualStyleBackColor = true;
            // 
            // btnAddReport
            // 
            resources.ApplyResources(this.btnAddReport, "btnAddReport");
            this.btnAddReport.Name = "btnAddReport";
            this.btnAddReport.UseVisualStyleBackColor = true;
            this.btnAddReport.Click += new System.EventHandler(this.btnAddReport_Click);
            // 
            // btnEditReportList
            // 
            resources.ApplyResources(this.btnEditReportList, "btnEditReportList");
            this.btnEditReportList.Name = "btnEditReportList";
            this.btnEditReportList.UseVisualStyleBackColor = true;
            this.btnEditReportList.Click += new System.EventHandler(this.btnEditReportList_Click);
            // 
            // labelReports
            // 
            resources.ApplyResources(this.labelReports, "labelReports");
            this.labelReports.Name = "labelReports";
            // 
            // chooseViewsControl
            // 
            this.chooseViewsControl.AllowEditing = false;
            resources.ApplyResources(this.chooseViewsControl, "chooseViewsControl");
            this.chooseViewsControl.FilterRowSources = false;
            this.chooseViewsControl.GrayDisabledRowSources = false;
            this.chooseViewsControl.MultiSelect = true;
            this.chooseViewsControl.Name = "chooseViewsControl";
            this.chooseViewsControl.ShowCheckboxes = false;
            this.chooseViewsControl.ShowGroupChooser = false;
            // 
            // tabPageAuditLog
            // 
            this.tabPageAuditLog.Controls.Add(this.cbEnableAuditLogging);
            this.tabPageAuditLog.Controls.Add(this.groupBoxPanorama);
            this.tabPageAuditLog.Controls.Add(this.groupBoxFiles);
            resources.ApplyResources(this.tabPageAuditLog, "tabPageAuditLog");
            this.tabPageAuditLog.Name = "tabPageAuditLog";
            this.tabPageAuditLog.UseVisualStyleBackColor = true;
            // 
            // cbEnableAuditLogging
            // 
            resources.ApplyResources(this.cbEnableAuditLogging, "cbEnableAuditLogging");
            this.cbEnableAuditLogging.Name = "cbEnableAuditLogging";
            this.cbEnableAuditLogging.UseVisualStyleBackColor = true;
            this.cbEnableAuditLogging.CheckedChanged += new System.EventHandler(this.cbEnableAuditLogging_CheckedChanged);
            // 
            // groupBoxPanorama
            // 
            this.groupBoxPanorama.Controls.Add(this.cbVerifyWithPanorama);
            this.groupBoxPanorama.Controls.Add(this.labelPanoramaFolder);
            this.groupBoxPanorama.Controls.Add(this.textPanoramaFolder);
            this.groupBoxPanorama.Controls.Add(this.btnBrowsePanoramaFolder);
            this.groupBoxPanorama.Controls.Add(this.labelSignatureStatus);
            resources.ApplyResources(this.groupBoxPanorama, "groupBoxPanorama");
            this.groupBoxPanorama.Name = "groupBoxPanorama";
            this.groupBoxPanorama.TabStop = false;
            // 
            // cbVerifyWithPanorama
            // 
            resources.ApplyResources(this.cbVerifyWithPanorama, "cbVerifyWithPanorama");
            this.cbVerifyWithPanorama.Name = "cbVerifyWithPanorama";
            this.helpTip.SetToolTip(this.cbVerifyWithPanorama, resources.GetString("cbVerifyWithPanorama.ToolTip"));
            this.cbVerifyWithPanorama.UseVisualStyleBackColor = true;
            this.cbVerifyWithPanorama.CheckedChanged += new System.EventHandler(this.cbVerifyWithPanorama_CheckedChanged);
            // 
            // labelPanoramaFolder
            // 
            resources.ApplyResources(this.labelPanoramaFolder, "labelPanoramaFolder");
            this.labelPanoramaFolder.Name = "labelPanoramaFolder";
            this.helpTip.SetToolTip(this.labelPanoramaFolder, resources.GetString("labelPanoramaFolder.ToolTip"));
            // 
            // textPanoramaFolder
            // 
            resources.ApplyResources(this.textPanoramaFolder, "textPanoramaFolder");
            this.textPanoramaFolder.Name = "textPanoramaFolder";
            this.textPanoramaFolder.ReadOnly = true;
            this.helpTip.SetToolTip(this.textPanoramaFolder, resources.GetString("textPanoramaFolder.ToolTip"));
            // 
            // btnBrowsePanoramaFolder
            // 
            resources.ApplyResources(this.btnBrowsePanoramaFolder, "btnBrowsePanoramaFolder");
            this.btnBrowsePanoramaFolder.Name = "btnBrowsePanoramaFolder";
            this.btnBrowsePanoramaFolder.UseVisualStyleBackColor = true;
            this.btnBrowsePanoramaFolder.Click += new System.EventHandler(this.btnBrowsePanoramaFolder_Click);
            // 
            // labelSignatureStatus
            // 
            resources.ApplyResources(this.labelSignatureStatus, "labelSignatureStatus");
            this.labelSignatureStatus.Name = "labelSignatureStatus";
            // 
            // groupBoxFiles
            // 
            this.groupBoxFiles.Controls.Add(this.cbRememberFiles);
            this.groupBoxFiles.Controls.Add(this.labelMaxFileMegabytes);
            this.groupBoxFiles.Controls.Add(this.textMaxFileMegabytes);
            this.groupBoxFiles.Controls.Add(this.labelNoLimit);
            this.groupBoxFiles.Controls.Add(this.cbHashResultsFiles);
            resources.ApplyResources(this.groupBoxFiles, "groupBoxFiles");
            this.groupBoxFiles.Name = "groupBoxFiles";
            this.groupBoxFiles.TabStop = false;
            // 
            // cbRememberFiles
            // 
            resources.ApplyResources(this.cbRememberFiles, "cbRememberFiles");
            this.cbRememberFiles.Name = "cbRememberFiles";
            this.cbRememberFiles.UseVisualStyleBackColor = true;
            this.cbRememberFiles.CheckedChanged += new System.EventHandler(this.cbRememberFiles_CheckedChanged);
            // 
            // labelMaxFileMegabytes
            // 
            resources.ApplyResources(this.labelMaxFileMegabytes, "labelMaxFileMegabytes");
            this.labelMaxFileMegabytes.Name = "labelMaxFileMegabytes";
            // 
            // textMaxFileMegabytes
            // 
            resources.ApplyResources(this.textMaxFileMegabytes, "textMaxFileMegabytes");
            this.textMaxFileMegabytes.Name = "textMaxFileMegabytes";
            // 
            // labelNoLimit
            // 
            resources.ApplyResources(this.labelNoLimit, "labelNoLimit");
            this.labelNoLimit.Name = "labelNoLimit";
            // 
            // cbHashResultsFiles
            // 
            resources.ApplyResources(this.cbHashResultsFiles, "cbHashResultsFiles");
            this.cbHashResultsFiles.Name = "cbHashResultsFiles";
            this.helpTip.SetToolTip(this.cbHashResultsFiles, resources.GetString("cbHashResultsFiles.ToolTip"));
            this.cbHashResultsFiles.UseVisualStyleBackColor = true;
            // 
            // helpTip
            // 
            this.helpTip.AutoPopDelay = 32767;
            this.helpTip.InitialDelay = 500;
            this.helpTip.ReshowDelay = 100;
            // 
            // btnCancel
            // 
            resources.ApplyResources(this.btnCancel, "btnCancel");
            this.btnCancel.DialogResult = System.Windows.Forms.DialogResult.Cancel;
            this.btnCancel.Name = "btnCancel";
            this.btnCancel.UseVisualStyleBackColor = true;
            // 
            // btnOK
            // 
            resources.ApplyResources(this.btnOK, "btnOK");
            this.btnOK.Name = "btnOK";
            this.btnOK.UseVisualStyleBackColor = true;
            this.btnOK.Click += new System.EventHandler(this.btnOK_Click);
            // 
            // DocumentSettingsDlg
            // 
            this.AcceptButton = this.btnOK;
            resources.ApplyResources(this, "$this");
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.CancelButton = this.btnCancel;
            this.Controls.Add(this.btnCancel);
            this.Controls.Add(this.btnOK);
            this.Controls.Add(this.tabControl);
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Name = "DocumentSettingsDlg";
            this.ShowIcon = false;
            this.ShowInTaskbar = false;
            this.tabControl.ResumeLayout(false);
            this.tabPageAnnotations.ResumeLayout(false);
            this.tabPageResultFileRules.ResumeLayout(false);
            this.tabPageLists.ResumeLayout(false);
            this.tabPageGroupComparisons.ResumeLayout(false);
            this.tabPageReports.ResumeLayout(false);
            this.tabPageAuditLog.ResumeLayout(false);
            this.tabPageAuditLog.PerformLayout();
            this.groupBoxPanorama.ResumeLayout(false);
            this.groupBoxPanorama.PerformLayout();
            this.groupBoxFiles.ResumeLayout(false);
            this.groupBoxFiles.PerformLayout();
            this.ResumeLayout(false);

        }

        #endregion

        private System.Windows.Forms.TabControl tabControl;
        private System.Windows.Forms.TabPage tabPageAnnotations;
        private System.Windows.Forms.TabPage tabPageGroupComparisons;
        private System.Windows.Forms.Label label1;
        private System.Windows.Forms.Button btnEditAnnotationList;
        private System.Windows.Forms.CheckedListBox checkedListBoxAnnotations;
        private System.Windows.Forms.Button btnAddAnnotation;
        private System.Windows.Forms.Button btnCancel;
        private System.Windows.Forms.Button btnOK;
        private System.Windows.Forms.Button btnAddGroupComparison;
        private System.Windows.Forms.Button btnEditGroupComparisonList;
        private System.Windows.Forms.CheckedListBox checkedListBoxGroupComparisons;
        private System.Windows.Forms.TabPage tabPageReports;
        private Common.DataBinding.Controls.Editor.ChooseViewsControl chooseViewsControl;
        private System.Windows.Forms.Label labelReports;
        private System.Windows.Forms.TabPage tabPageLists;
        private System.Windows.Forms.Button btnAddList;
        private System.Windows.Forms.Button btnManageLists;
        private System.Windows.Forms.CheckedListBox checkedListBoxLists;
        private System.Windows.Forms.Button btnEditReportList;
        private System.Windows.Forms.Button btnAddReport;
        private System.Windows.Forms.TabPage tabPageResultFileRules;
        private System.Windows.Forms.CheckedListBox checkedListBoxRuleSets;
        private System.Windows.Forms.Label lblListsDescription;
        private System.Windows.Forms.Label lblGroupComparisonsDescription;
        private System.Windows.Forms.Label lblMetadataRulesDescription;
        private System.Windows.Forms.Button btnAddMetadataRuleSet;
        private System.Windows.Forms.Button btnEditMetadataRuleSetList;
        private System.Windows.Forms.TabPage tabPageAuditLog;
        private System.Windows.Forms.ToolTip helpTip;
        private System.Windows.Forms.CheckBox cbEnableAuditLogging;
        private System.Windows.Forms.GroupBox groupBoxPanorama;
        private System.Windows.Forms.CheckBox cbVerifyWithPanorama;
        private System.Windows.Forms.Label labelPanoramaFolder;
        private System.Windows.Forms.TextBox textPanoramaFolder;
        private System.Windows.Forms.Button btnBrowsePanoramaFolder;
        private System.Windows.Forms.Label labelSignatureStatus;
        private System.Windows.Forms.GroupBox groupBoxFiles;
        private System.Windows.Forms.CheckBox cbRememberFiles;
        private System.Windows.Forms.Label labelMaxFileMegabytes;
        private System.Windows.Forms.TextBox textMaxFileMegabytes;
        private System.Windows.Forms.Label labelNoLimit;
        private System.Windows.Forms.CheckBox cbHashResultsFiles;
    }
}
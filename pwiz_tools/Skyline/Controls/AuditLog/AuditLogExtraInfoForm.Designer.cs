namespace pwiz.Skyline.Controls.AuditLog
{
    partial class AuditLogExtraInfoForm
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
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(AuditLogExtraInfoForm));
            this.label1 = new System.Windows.Forms.Label();
            this.messageTextBox = new System.Windows.Forms.TextBox();
            this.okButton = new System.Windows.Forms.Button();
            this.copyButton = new System.Windows.Forms.Button();
            this.extraInfoTextBox = new System.Windows.Forms.TextBox();
            this.labelFiles = new System.Windows.Forms.Label();
            this.listViewFiles = new System.Windows.Forms.ListView();
            this.columnFile = new System.Windows.Forms.ColumnHeader();
            this.columnSize = new System.Windows.Forms.ColumnHeader();
            this.columnContents = new System.Windows.Forms.ColumnHeader();
            this.columnSha256 = new System.Windows.Forms.ColumnHeader();
            this.showInExplorerButton = new System.Windows.Forms.Button();
            this.splitContainer = new System.Windows.Forms.SplitContainer();
            ((System.ComponentModel.ISupportInitialize)(this.splitContainer)).BeginInit();
            this.splitContainer.Panel1.SuspendLayout();
            this.splitContainer.Panel2.SuspendLayout();
            this.splitContainer.SuspendLayout();
            this.SuspendLayout();
            // 
            // label1
            // 
            resources.ApplyResources(this.label1, "label1");
            this.label1.Name = "label1";
            // 
            // messageTextBox
            // 
            resources.ApplyResources(this.messageTextBox, "messageTextBox");
            this.messageTextBox.BackColor = System.Drawing.SystemColors.Window;
            this.messageTextBox.Name = "messageTextBox";
            this.messageTextBox.ReadOnly = true;
            // 
            // okButton
            // 
            resources.ApplyResources(this.okButton, "okButton");
            this.okButton.Name = "okButton";
            this.okButton.UseVisualStyleBackColor = true;
            this.okButton.Click += new System.EventHandler(this.okButton_Click);
            // 
            // copyButton
            // 
            resources.ApplyResources(this.copyButton, "copyButton");
            this.copyButton.Name = "copyButton";
            this.copyButton.UseVisualStyleBackColor = true;
            this.copyButton.Click += new System.EventHandler(this.copyButton_Click);
            // 
            // extraInfoTextBox
            // 
            resources.ApplyResources(this.extraInfoTextBox, "extraInfoTextBox");
            this.extraInfoTextBox.BackColor = System.Drawing.SystemColors.Window;
            this.extraInfoTextBox.Name = "extraInfoTextBox";
            this.extraInfoTextBox.ReadOnly = true;
            // 
            // labelFiles
            // 
            resources.ApplyResources(this.labelFiles, "labelFiles");
            this.labelFiles.Name = "labelFiles";
            // 
            // listViewFiles
            // 
            resources.ApplyResources(this.listViewFiles, "listViewFiles");
            this.listViewFiles.Columns.AddRange(new System.Windows.Forms.ColumnHeader[] {
            this.columnFile,
            this.columnSize,
            this.columnContents,
            this.columnSha256});
            this.listViewFiles.FullRowSelect = true;
            this.listViewFiles.MultiSelect = false;
            this.listViewFiles.Name = "listViewFiles";
            this.listViewFiles.ShowItemToolTips = true;
            this.listViewFiles.UseCompatibleStateImageBehavior = false;
            this.listViewFiles.View = System.Windows.Forms.View.Details;
            this.listViewFiles.ItemActivate += new System.EventHandler(this.listViewFiles_ItemActivate);
            this.listViewFiles.KeyDown += new System.Windows.Forms.KeyEventHandler(this.listViewFiles_KeyDown);
            this.listViewFiles.MouseClick += new System.Windows.Forms.MouseEventHandler(this.listViewFiles_MouseClick);
            this.listViewFiles.SelectedIndexChanged += new System.EventHandler(this.listViewFiles_SelectedIndexChanged);
            // 
            // columnFile
            // 
            resources.ApplyResources(this.columnFile, "columnFile");
            // 
            // columnSize
            // 
            resources.ApplyResources(this.columnSize, "columnSize");
            this.columnSize.TextAlign = System.Windows.Forms.HorizontalAlignment.Right;
            // 
            // columnContents
            // 
            resources.ApplyResources(this.columnContents, "columnContents");
            // 
            // columnSha256
            // 
            resources.ApplyResources(this.columnSha256, "columnSha256");
            // 
            // showInExplorerButton
            // 
            resources.ApplyResources(this.showInExplorerButton, "showInExplorerButton");
            this.showInExplorerButton.Name = "showInExplorerButton";
            this.showInExplorerButton.UseVisualStyleBackColor = true;
            this.showInExplorerButton.Click += new System.EventHandler(this.showInExplorerButton_Click);
            // 
            // splitContainer
            // 
            resources.ApplyResources(this.splitContainer, "splitContainer");
            this.splitContainer.Name = "splitContainer";
            // 
            // splitContainer.Panel1
            // 
            this.splitContainer.Panel1.Controls.Add(this.extraInfoTextBox);
            // 
            // splitContainer.Panel2
            // 
            this.splitContainer.Panel2.Controls.Add(this.labelFiles);
            this.splitContainer.Panel2.Controls.Add(this.listViewFiles);
            // 
            // AuditLogExtraInfoForm
            // 
            this.AcceptButton = this.okButton;
            resources.ApplyResources(this, "$this");
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.CancelButton = this.okButton;
            this.Controls.Add(this.splitContainer);
            this.Controls.Add(this.copyButton);
            this.Controls.Add(this.okButton);
            this.Controls.Add(this.messageTextBox);
            this.Controls.Add(this.label1);
            this.Controls.Add(this.showInExplorerButton);
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Name = "AuditLogExtraInfoForm";
            this.ShowIcon = false;
            this.splitContainer.Panel1.ResumeLayout(false);
            this.splitContainer.Panel1.PerformLayout();
            this.splitContainer.Panel2.ResumeLayout(false);
            this.splitContainer.Panel2.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)(this.splitContainer)).EndInit();
            this.splitContainer.ResumeLayout(false);
            this.ResumeLayout(false);
            this.PerformLayout();

        }

        #endregion

        private System.Windows.Forms.Label label1;
        private System.Windows.Forms.TextBox messageTextBox;
        private System.Windows.Forms.Button okButton;
        private System.Windows.Forms.Button copyButton;
        private System.Windows.Forms.TextBox extraInfoTextBox;
        private System.Windows.Forms.Label labelFiles;
        private System.Windows.Forms.ListView listViewFiles;
        private System.Windows.Forms.ColumnHeader columnFile;
        private System.Windows.Forms.ColumnHeader columnSize;
        private System.Windows.Forms.ColumnHeader columnContents;
        private System.Windows.Forms.ColumnHeader columnSha256;
        private System.Windows.Forms.Button showInExplorerButton;
        private System.Windows.Forms.SplitContainer splitContainer;
    }
}
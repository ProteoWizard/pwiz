namespace pwiz.Skyline.Menus
{
    partial class SpectrumContextMenu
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

        #region Component Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            this.components = new System.ComponentModel.Container();
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(SpectrumContextMenu));
            this.ionTypesContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.fragmentionsContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.specialionsContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.precursorIonContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.toolStripSeparator11 = new System.Windows.Forms.ToolStripSeparator();
            this.chargesContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.toolStripSeparator12 = new System.Windows.Forms.ToolStripSeparator();
            this.ranksContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.scoreContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.massErrorToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.calibratedMzContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.ionMzValuesContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.observedMzValuesContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.duplicatesContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.toolStripSeparator13 = new System.Windows.Forms.ToolStripSeparator();
            this.lockYaxisContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.toolStripSeparator14 = new System.Windows.Forms.ToolStripSeparator();
            this.koinaLibMatchItem = new System.Windows.Forms.ToolStripMenuItem();
            this.mirrorMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.toolStripSeparator61 = new System.Windows.Forms.ToolStripSeparator();
            this.spectrumGraphPropsContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.showLibSpectrumPropertiesContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.showFullScanSpectrumPropertiesContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.toolStripSeparator15 = new System.Windows.Forms.ToolStripSeparator();
            this.zoomSpectrumContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.toolStripSeparator27 = new System.Windows.Forms.ToolStripSeparator();
            this.showLibraryChromatogramsSpectrumContextMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.synchMzScaleToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.contextMenuSpectrum = new System.Windows.Forms.ContextMenuStrip(this.components);
            this.contextMenuSpectrum.SuspendLayout();
            this.SuspendLayout();
            // 
            // ionTypesContextMenuItem
            // 
            this.ionTypesContextMenuItem.Name = "ionTypesContextMenuItem";
            resources.ApplyResources(this.ionTypesContextMenuItem, "ionTypesContextMenuItem");
            this.ionTypesContextMenuItem.DropDownOpening += new System.EventHandler(this.ionTypeMenuItem_DropDownOpening);
            // 
            // fragmentionsContextMenuItem
            // 
            this.fragmentionsContextMenuItem.CheckOnClick = true;
            this.fragmentionsContextMenuItem.Name = "fragmentionsContextMenuItem";
            resources.ApplyResources(this.fragmentionsContextMenuItem, "fragmentionsContextMenuItem");
            this.fragmentionsContextMenuItem.Click += new System.EventHandler(this.fragmentsMenuItem_Click);
            // 
            // specialionsContextMenuItem
            // 
            this.specialionsContextMenuItem.CheckOnClick = true;
            this.specialionsContextMenuItem.Name = "specialionsContextMenuItem";
            resources.ApplyResources(this.specialionsContextMenuItem, "specialionsContextMenuItem");
            this.specialionsContextMenuItem.Click += new System.EventHandler(this.specialionsContextMenuItem_Click);
            // 
            // precursorIonContextMenuItem
            // 
            this.precursorIonContextMenuItem.Name = "precursorIonContextMenuItem";
            resources.ApplyResources(this.precursorIonContextMenuItem, "precursorIonContextMenuItem");
            this.precursorIonContextMenuItem.Click += new System.EventHandler(this.precursorIonMenuItem_Click);
            // 
            // toolStripSeparator11
            // 
            this.toolStripSeparator11.Name = "toolStripSeparator11";
            resources.ApplyResources(this.toolStripSeparator11, "toolStripSeparator11");
            // 
            // chargesContextMenuItem
            // 
            this.chargesContextMenuItem.Name = "chargesContextMenuItem";
            resources.ApplyResources(this.chargesContextMenuItem, "chargesContextMenuItem");
            this.chargesContextMenuItem.DropDownOpening += new System.EventHandler(this.chargesMenuItem_DropDownOpening);
            // 
            // toolStripSeparator12
            // 
            this.toolStripSeparator12.Name = "toolStripSeparator12";
            resources.ApplyResources(this.toolStripSeparator12, "toolStripSeparator12");
            // 
            // ranksContextMenuItem
            // 
            this.ranksContextMenuItem.CheckOnClick = true;
            this.ranksContextMenuItem.Name = "ranksContextMenuItem";
            resources.ApplyResources(this.ranksContextMenuItem, "ranksContextMenuItem");
            this.ranksContextMenuItem.Click += new System.EventHandler(this.ranksMenuItem_Click);
            // 
            // scoreContextMenuItem
            // 
            this.scoreContextMenuItem.CheckOnClick = true;
            this.scoreContextMenuItem.Name = "scoreContextMenuItem";
            resources.ApplyResources(this.scoreContextMenuItem, "scoreContextMenuItem");
            this.scoreContextMenuItem.Click += new System.EventHandler(this.scoresContextMenuItem_Click);
            // 
            // massErrorToolStripMenuItem
            // 
            this.massErrorToolStripMenuItem.CheckOnClick = true;
            this.massErrorToolStripMenuItem.Name = "massErrorToolStripMenuItem";
            resources.ApplyResources(this.massErrorToolStripMenuItem, "massErrorToolStripMenuItem");
            this.massErrorToolStripMenuItem.Click += new System.EventHandler(this.massErrorToolStripMenuItem_Click);
            //
            // calibratedMzContextMenuItem
            //
            this.calibratedMzContextMenuItem.Name = "calibratedMzContextMenuItem";
            resources.ApplyResources(this.calibratedMzContextMenuItem, "calibratedMzContextMenuItem");
            this.calibratedMzContextMenuItem.Click += new System.EventHandler(this.calibratedMzContextMenuItem_Click);
            // 
            // ionMzValuesContextMenuItem
            // 
            this.ionMzValuesContextMenuItem.CheckOnClick = true;
            this.ionMzValuesContextMenuItem.Name = "ionMzValuesContextMenuItem";
            resources.ApplyResources(this.ionMzValuesContextMenuItem, "ionMzValuesContextMenuItem");
            this.ionMzValuesContextMenuItem.Click += new System.EventHandler(this.ionMzValuesContextMenuItem_Click);
            // 
            // observedMzValuesContextMenuItem
            // 
            this.observedMzValuesContextMenuItem.CheckOnClick = true;
            this.observedMzValuesContextMenuItem.Name = "observedMzValuesContextMenuItem";
            resources.ApplyResources(this.observedMzValuesContextMenuItem, "observedMzValuesContextMenuItem");
            this.observedMzValuesContextMenuItem.Click += new System.EventHandler(this.observedMzValuesContextMenuItem_Click);
            // 
            // duplicatesContextMenuItem
            // 
            this.duplicatesContextMenuItem.CheckOnClick = true;
            this.duplicatesContextMenuItem.Name = "duplicatesContextMenuItem";
            resources.ApplyResources(this.duplicatesContextMenuItem, "duplicatesContextMenuItem");
            this.duplicatesContextMenuItem.Click += new System.EventHandler(this.duplicatesContextMenuItem_Click);
            // 
            // toolStripSeparator13
            // 
            this.toolStripSeparator13.Name = "toolStripSeparator13";
            resources.ApplyResources(this.toolStripSeparator13, "toolStripSeparator13");
            // 
            // lockYaxisContextMenuItem
            // 
            this.lockYaxisContextMenuItem.CheckOnClick = true;
            this.lockYaxisContextMenuItem.Name = "lockYaxisContextMenuItem";
            resources.ApplyResources(this.lockYaxisContextMenuItem, "lockYaxisContextMenuItem");
            this.lockYaxisContextMenuItem.Click += new System.EventHandler(this.lockYaxisContextMenuItem_Click);
            // 
            // toolStripSeparator14
            // 
            this.toolStripSeparator14.Name = "toolStripSeparator14";
            resources.ApplyResources(this.toolStripSeparator14, "toolStripSeparator14");
            // 
            // koinaLibMatchItem
            // 
            this.koinaLibMatchItem.Name = "koinaLibMatchItem";
            resources.ApplyResources(this.koinaLibMatchItem, "koinaLibMatchItem");
            this.koinaLibMatchItem.Click += new System.EventHandler(this.koinaLibMatchItem_Click);
            // 
            // mirrorMenuItem
            // 
            this.mirrorMenuItem.Name = "mirrorMenuItem";
            resources.ApplyResources(this.mirrorMenuItem, "mirrorMenuItem");
            this.mirrorMenuItem.Click += new System.EventHandler(this.mirrorMenuItem_Click);
            // 
            // toolStripSeparator61
            // 
            this.toolStripSeparator61.Name = "toolStripSeparator61";
            resources.ApplyResources(this.toolStripSeparator61, "toolStripSeparator61");
            // 
            // spectrumGraphPropsContextMenuItem
            // 
            this.spectrumGraphPropsContextMenuItem.Name = "spectrumGraphPropsContextMenuItem";
            resources.ApplyResources(this.spectrumGraphPropsContextMenuItem, "spectrumGraphPropsContextMenuItem");
            this.spectrumGraphPropsContextMenuItem.Click += new System.EventHandler(this.spectrumGraphPropsContextMenuItem_Click);
            // 
            // showLibSpectrumPropertiesContextMenuItem
            // 
            this.showLibSpectrumPropertiesContextMenuItem.Name = "showLibSpectrumPropertiesContextMenuItem";
            resources.ApplyResources(this.showLibSpectrumPropertiesContextMenuItem, "showLibSpectrumPropertiesContextMenuItem");
            this.showLibSpectrumPropertiesContextMenuItem.Click += new System.EventHandler(this.showLibSpectrumPropertiesContextMenuItem_Click);
            // 
            // showFullScanSpectrumPropertiesContextMenuItem
            // 
            this.showFullScanSpectrumPropertiesContextMenuItem.Name = "showFullScanSpectrumPropertiesContextMenuItem";
            resources.ApplyResources(this.showFullScanSpectrumPropertiesContextMenuItem, "showFullScanSpectrumPropertiesContextMenuItem");
            this.showFullScanSpectrumPropertiesContextMenuItem.Click += new System.EventHandler(this.showFullScanSpectrumPropertiesContextMenuItem_Click);
            // 
            // toolStripSeparator15
            // 
            this.toolStripSeparator15.Name = "toolStripSeparator15";
            resources.ApplyResources(this.toolStripSeparator15, "toolStripSeparator15");
            // 
            // zoomSpectrumContextMenuItem
            // 
            this.zoomSpectrumContextMenuItem.Name = "zoomSpectrumContextMenuItem";
            resources.ApplyResources(this.zoomSpectrumContextMenuItem, "zoomSpectrumContextMenuItem");
            this.zoomSpectrumContextMenuItem.Click += new System.EventHandler(this.zoomSpectrumContextMenuItem_Click);
            // 
            // toolStripSeparator27
            // 
            this.toolStripSeparator27.Name = "toolStripSeparator27";
            resources.ApplyResources(this.toolStripSeparator27, "toolStripSeparator27");
            // 
            // showLibraryChromatogramsSpectrumContextMenuItem
            // 
            this.showLibraryChromatogramsSpectrumContextMenuItem.Name = "showLibraryChromatogramsSpectrumContextMenuItem";
            resources.ApplyResources(this.showLibraryChromatogramsSpectrumContextMenuItem, "showLibraryChromatogramsSpectrumContextMenuItem");
            this.showLibraryChromatogramsSpectrumContextMenuItem.Click += new System.EventHandler(this.showChromatogramsSpectrumContextMenuItem_Click);
            // 
            // synchMzScaleToolStripMenuItem
            // 
            this.synchMzScaleToolStripMenuItem.CheckOnClick = true;
            this.synchMzScaleToolStripMenuItem.Name = "synchMzScaleToolStripMenuItem";
            resources.ApplyResources(this.synchMzScaleToolStripMenuItem, "synchMzScaleToolStripMenuItem");
            this.synchMzScaleToolStripMenuItem.Click += new System.EventHandler(this.synchMzScaleToolStripMenuItem_Click);
            // 
            // contextMenuSpectrum
            // 
            this.contextMenuSpectrum.Items.AddRange(new System.Windows.Forms.ToolStripItem[] {
            this.ionTypesContextMenuItem,
            this.toolStripSeparator11,
            this.chargesContextMenuItem,
            this.toolStripSeparator12,
            this.ranksContextMenuItem,
            this.scoreContextMenuItem,
            this.massErrorToolStripMenuItem,
            this.calibratedMzContextMenuItem,
            this.ionMzValuesContextMenuItem,
            this.observedMzValuesContextMenuItem,
            this.duplicatesContextMenuItem,
            this.toolStripSeparator13,
            this.lockYaxisContextMenuItem,
            this.toolStripSeparator14,
            this.koinaLibMatchItem,
            this.mirrorMenuItem,
            this.toolStripSeparator61,
            this.spectrumGraphPropsContextMenuItem,
            this.showLibSpectrumPropertiesContextMenuItem,
            this.showFullScanSpectrumPropertiesContextMenuItem,
            this.toolStripSeparator15,
            this.zoomSpectrumContextMenuItem,
            this.toolStripSeparator27,
            this.showLibraryChromatogramsSpectrumContextMenuItem,
            this.synchMzScaleToolStripMenuItem});
            this.contextMenuSpectrum.Name = "contextMenuSpectrum";
            resources.ApplyResources(this.contextMenuSpectrum, "contextMenuSpectrum");
            // 
            // SpectrumContextMenu
            // 
            this.Name = "SpectrumContextMenu";
            this.contextMenuSpectrum.ResumeLayout(false);
            this.ResumeLayout(false);

        }

        #endregion

        private System.Windows.Forms.ContextMenuStrip contextMenuSpectrum;
        private System.Windows.Forms.ToolStripMenuItem ionTypesContextMenuItem;
        private System.Windows.Forms.ToolStripMenuItem fragmentionsContextMenuItem;
        private System.Windows.Forms.ToolStripMenuItem specialionsContextMenuItem;
        private System.Windows.Forms.ToolStripMenuItem precursorIonContextMenuItem;
        private System.Windows.Forms.ToolStripSeparator toolStripSeparator11;
        private System.Windows.Forms.ToolStripMenuItem chargesContextMenuItem;
        private System.Windows.Forms.ToolStripSeparator toolStripSeparator12;
        private System.Windows.Forms.ToolStripMenuItem ranksContextMenuItem;
        private System.Windows.Forms.ToolStripMenuItem scoreContextMenuItem;
        private System.Windows.Forms.ToolStripMenuItem massErrorToolStripMenuItem;
        private System.Windows.Forms.ToolStripMenuItem calibratedMzContextMenuItem;
        private System.Windows.Forms.ToolStripMenuItem ionMzValuesContextMenuItem;
        private System.Windows.Forms.ToolStripMenuItem observedMzValuesContextMenuItem;
        private System.Windows.Forms.ToolStripMenuItem duplicatesContextMenuItem;
        private System.Windows.Forms.ToolStripSeparator toolStripSeparator13;
        private System.Windows.Forms.ToolStripMenuItem lockYaxisContextMenuItem;
        private System.Windows.Forms.ToolStripSeparator toolStripSeparator14;
        private System.Windows.Forms.ToolStripMenuItem koinaLibMatchItem;
        private System.Windows.Forms.ToolStripMenuItem mirrorMenuItem;
        private System.Windows.Forms.ToolStripSeparator toolStripSeparator61;
        private System.Windows.Forms.ToolStripMenuItem spectrumGraphPropsContextMenuItem;
        private System.Windows.Forms.ToolStripMenuItem showLibSpectrumPropertiesContextMenuItem;
        private System.Windows.Forms.ToolStripMenuItem showFullScanSpectrumPropertiesContextMenuItem;
        private System.Windows.Forms.ToolStripSeparator toolStripSeparator15;
        private System.Windows.Forms.ToolStripMenuItem zoomSpectrumContextMenuItem;
        private System.Windows.Forms.ToolStripSeparator toolStripSeparator27;
        private System.Windows.Forms.ToolStripMenuItem showLibraryChromatogramsSpectrumContextMenuItem;
        private System.Windows.Forms.ToolStripMenuItem synchMzScaleToolStripMenuItem;
    }
}

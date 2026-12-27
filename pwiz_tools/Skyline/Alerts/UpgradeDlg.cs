/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2016 University of Washington - Seattle, WA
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
using System.Windows.Forms;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.UtilUI;

namespace pwiz.Skyline.Alerts
{
    public partial class UpgradeDlg : ModeUIInvariantFormEx // This dialog is neither proteomic nor small mol
    {
        private readonly string _defaultButtonText;
        private readonly string _downloadButtonText;
        private readonly string _downloadDetailText;
        private readonly string _downloadDirectionsText;

        public UpgradeDlg(string versionText, bool updateFound)
        {
            InitializeComponent();

            _defaultButtonText = btnLater.Text;
            _downloadButtonText = btnInstall.Text;
            _downloadDetailText = labelDetail.Text;
            _downloadDirectionsText = labelDirections.Text;
            VersionText = versionText;
            UpdateFound = updateFound;

            pictureSkyline.Image = Program.SkylineImage;

            if (!updateFound)
            {
                labelRelease.Text = AlertsResources.UpgradeDlg_UpgradeDlg_No_update_was_found_;
                labelDetail.Visible = labelDirections.Visible = linkReleaseNotes.Visible = false;
                btnLater.Visible = false;
                btnInstall.Text = MultiButtonMsgDlg.BUTTON_OK;
            }
            else
            {
                labelRelease.Text = string.Format(labelRelease.Text, ProgramContext.Name, versionText ?? string.Empty);
            }

            cbAtStartup.Checked = UpgradeManager.CheckAtStartup;
        }

        public string VersionText { get; private set; }
        public bool UpdateFound { get; private set; }

        /// <summary>
        /// Whether accepting downloads and runs the installer, rather than opening the download
        /// in the browser, which is what the dialog describes until this is set.
        /// </summary>
        public bool RunsInstaller
        {
            get { return _runsInstaller; }
            set
            {
                _runsInstaller = value;
                if (!UpdateFound)
                    return;
                btnInstall.Text = value ? AlertsResources.UpgradeDlg_RunsInstaller_Upgrade : _downloadButtonText;
                labelDetail.Text = value
                    ? string.Format(AlertsResources.UpgradeDlg_RunsInstaller__0__will_close_to_install_the_upgrade__then_start_again_, ProgramContext.Name)
                    : _downloadDetailText;
                labelDirections.Text = value
                    ? AlertsResources.UpgradeDlg_RunsInstaller_Click_the_Upgrade_button_to_download_and_install_it_
                    : _downloadDirectionsText;
            }
        }
        private bool _runsInstaller;

        public bool CheckAtStartup
        {
            get { return cbAtStartup.Checked; }
            set { cbAtStartup.Checked = value; }
        }

        private void cbAtStartup_CheckedChanged(object sender, EventArgs e)
        {
            btnLater.Text = cbAtStartup.Checked ? _defaultButtonText : AlertsResources.UpgradeDlg_cbAtStartup_CheckedChanged_Maybe__Later;

            // Make this change immediate and persistent.
            UpgradeManager.CheckAtStartup = cbAtStartup.Checked;
            Settings.Default.SaveWithoutExceptions();
        }

        private void linkReleaseNotes_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            string notes = Install.Type == Install.InstallType.release ? @"notes" : @"notes-daily";
            WebHelpers.OpenSkylineShortLink(this, notes);
        }
    }
}

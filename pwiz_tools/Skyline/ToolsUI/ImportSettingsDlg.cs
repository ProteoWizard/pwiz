/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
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
using System.Linq;
using System.Windows.Forms;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;

namespace pwiz.Skyline.ToolsUI
{
    /// <summary>
    /// Lets the user pick which other installed Skyline to take settings from. Only installed
    /// Skylines are offered: the settings file is tied to the Tools folder beside it, and an
    /// arbitrary user.config from somewhere on disk would name tools that are not there.
    /// </summary>
    public partial class ImportSettingsDlg : FormEx
    {
        /// <summary>
        /// Whether to uninstall whichever installation is chosen, if it can be. Kept apart from
        /// the checkbox, which is cleared while an installation that cannot be uninstalled is
        /// selected.
        /// </summary>
        private bool _uninstallWanted;

        /// <param name="installations">The installations to offer.</param>
        /// <param name="userInitiated">True when the user chose Import Settings; false when
        /// Skyline offers the import unasked at its first start, and the dialog asks whether to
        /// import at all. Only a first start uninstalls by default: a new version is replacing
        /// the one it imports from.</param>
        public ImportSettingsDlg(IEnumerable<SkylineInstallation> installations, bool userInitiated)
        {
            InitializeComponent();
            Icon = ImageResources.Skyline;
            _uninstallWanted = !userInitiated;
            if (!userInitiated)
            {
                labelInstallations.Text = ToolsUIResources.ImportSettingsDlg_ImportSettingsDlg__Do_you_want_to_import_settings_from_one_of_these_previous_versions_;
                btnCancel.Text = ToolsUIResources.ImportSettingsDlg_ImportSettingsDlg_Don_t_Import;
            }
            foreach (var installation in installations)
                listInstallations.Items.Add(installation);
            if (listInstallations.Items.Count > 0)
                listInstallations.SelectedIndex = 0;
            UpdateControls();
        }

        /// <summary>
        /// What to do once the user clicks Import, or null while the dialog is still open.
        /// </summary>
        public SettingsImporter Importer { get; private set; }

        public SkylineInstallation SelectedInstallation
        {
            get { return listInstallations.SelectedItem as SkylineInstallation; }
            set { listInstallations.SelectedItem = value; }
        }

        public bool UninstallSelected
        {
            get { return cbUninstall.Checked; }
            set { cbUninstall.Checked = value; }
        }

        public void OkDialog()
        {
            var installation = SelectedInstallation;
            if (installation == null)
            {
                MessageDlg.Show(this, ToolsUIResources.ImportSettingsDlg_OkDialog_Choose_the_installation_to_import_settings_from_);
                return;
            }
            bool uninstall = UninstallSelected && installation.CanUninstall;
            Importer = new SettingsImporter(installation.UserConfigFile)
            {
                KeepInstallationId = !uninstall,
                UninstallCommand = uninstall ? installation.UninstallCommand : null
            };
            DialogResult = DialogResult.OK;
        }

        private void UpdateControls()
        {
            var installation = SelectedInstallation;
            bool canUninstall = installation != null && installation.CanUninstall;
            cbUninstall.Enabled = canUninstall;
            cbUninstall.Checked = canUninstall && _uninstallWanted;
            btnOk.Enabled = installation != null;
        }

        private void listInstallations_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateControls();
        }

        private void cbUninstall_CheckedChanged(object sender, EventArgs e)
        {
            if (cbUninstall.Enabled)
                _uninstallWanted = cbUninstall.Checked;
        }

        private void btnOk_Click(object sender, EventArgs e)
        {
            OkDialog();
        }

        #region Functional testing support

        public IList<SkylineInstallation> Installations
        {
            get { return listInstallations.Items.Cast<SkylineInstallation>().ToList(); }
        }

        public bool UninstallEnabled
        {
            get { return cbUninstall.Enabled; }
        }

        #endregion
    }
}

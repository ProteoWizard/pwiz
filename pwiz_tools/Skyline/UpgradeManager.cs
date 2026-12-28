/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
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
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;

namespace pwiz.Skyline
{
    /// <summary>
    /// Asks the <see cref="UpdateChecker"/> whether a newer Skyline has been published, once when
    /// the first window comes up and whenever the user asks from the Help menu, and offers to
    /// install it when there is one.
    /// </summary>
    public sealed class UpgradeManager
    {
        private static bool _checkedAtStartup;
        private static UpdateChecker _checker;

        public static UpdateChecker Checker
        {
            get { return _checker ??= new UpdateChecker(); }
            set
            {
                _checkedAtStartup = false;
                _checker = value;
            }
        }

        public static bool CheckAtStartup
        {
            get { return Settings.Default.UpdateCheckAtStartup; }
            set { Settings.Default.UpdateCheckAtStartup = value; }
        }

        private readonly Control _parentWindow;
        private readonly bool _startup;

        public static void CheckForUpdateAsync(Control parentWindow, bool startup = true)
        {
            if (startup)
            {
                if (_checkedAtStartup)
                    return;
                _checkedAtStartup = true;
                if (!Checker.Enabled || !CheckAtStartup)
                    return;
            }
            new UpgradeManager(parentWindow, startup).BeginCheck();
        }

        private UpgradeManager(Control parentWindow, bool startup)
        {
            _parentWindow = parentWindow;
            _startup = startup;
        }

        private Control ParentWindow
        {
            get { return FormUtil.FindTopLevelOpenForm() ?? _parentWindow; }
        }

        private void BeginCheck()
        {
            var worker = new BackgroundWorker();
            worker.DoWork += updateCheck_DoWork;
            worker.RunWorkerCompleted += updateCheck_Complete;
            worker.RunWorkerAsync();
        }

        private void updateCheck_DoWork(object sender, DoWorkEventArgs e)
        {
            try
            {
                e.Result = Checker.CheckForNewerVersion();
            }
            catch (Exception x)
            {
                e.Result = x;
            }
        }

        private void updateCheck_Complete(object sender, RunWorkerCompletedEventArgs e)
        {
            if (e.Result is Exception ex)
            {
                // Nobody asked for the startup check, and being offline is an ordinary way for
                // it to fail, so only a check the user requested reports the failure.
                if (_startup)
                {
                    Debug.WriteLine($@"Failed to check for an update: {ex.Message}");
                    return;
                }
                // No manifest in the folder says nothing was released, rather than that the check failed
                MessageDlg.ShowWithException(ParentWindow, Checker.GetNotPublishedText(ex) ??
                    Resources.UpgradeManager_updateCheck_Complete_Failed_attempting_to_check_for_an_upgrade_, ex);
                // Show no upgrade found message to allow a user to turn off or on this checking
                ShowUpgradeForm(null, false);
                return;
            }
            var newerVersion = e.Result as Version;
            if (newerVersion != null)
            {
                if (ShowUpgradeForm(newerVersion, true))
                    Install(newerVersion);
            }
            else if (!_startup)
            {
                ShowUpgradeForm(null, false);
            }
        }

        /// <summary>
        /// Replaces this installation with the given version: downloads its installer, closes
        /// Skyline and runs the installer, which starts the new Skyline when it is done. A user
        /// who could not replace the installation gets the browser download instead (see
        /// <see cref="UpdateChecker.RunsInstaller"/>).
        /// </summary>
        private void Install(Version version)
        {
            if (!Checker.RunsInstaller)
            {
                Checker.OpenDownload(ParentWindow, version);
                return;
            }
            string installerPath = null;
            try
            {
                using var longWaitDlg = new LongWaitDlg();
                longWaitDlg.Text = string.Format(SkylineResources.UpgradeManager_Install_Upgrading__0_, ProgramContext.Name);
                longWaitDlg.Message = string.Format(SkylineResources.UpgradeManager_Install_Downloading_the__0__installer,
                    Checker.ProductName);
                var status = longWaitDlg.PerformWork(ParentWindow, 500,
                    progressMonitor => installerPath = Checker.DownloadInstaller(progressMonitor, version));
                if (status.IsCanceled)
                    return;
                // Nothing downloaded is run unless it is from the publisher of this Skyline.
                if (!Checker.IsTrustedInstaller(installerPath))
                {
                    throw new IOException(string.Format(
                        SkylineResources.UpgradeManager_Install_The_downloaded_installer__0__is_not_signed_by_the_publisher_of__1__and_was_not_run_,
                        installerPath, ProgramContext.Name));
                }
            }
            catch (Exception x)
            {
                MessageDlg.ShowWithException(ParentWindow, SkylineResources.UpgradeManager_Install_Failed_attempting_to_upgrade_, x);
                return;
            }
            CloseAndRunInstaller(installerPath);
        }

        /// <summary>
        /// Closes Skyline before the installer runs, so that the user can save a document first and
        /// the installer does not close Skyline with unsaved work. The installer starts as the
        /// main window closes, because the process ends with that window (see
        /// SkylineWindow.OnHandleDestroyed), and not at all if the user cancels the close.
        /// </summary>
        private void CloseAndRunInstaller(string installerPath)
        {
            var mainWindow = Program.MainWindow;
            if (mainWindow == null || mainWindow.IsDisposed)
            {
                // Still on the start page, with no document to save.
                if (TryRunInstaller(ParentWindow, installerPath))
                    Application.Exit();
                return;
            }
            void RunInstaller(object sender, FormClosedEventArgs e) => TryRunInstaller(null, installerPath);
            mainWindow.FormClosed += RunInstaller;
            mainWindow.Close();
            if (!mainWindow.IsDisposed)
                mainWindow.FormClosed -= RunInstaller;
        }

        private bool TryRunInstaller(Control parent, string installerPath)
        {
            try
            {
                Checker.RunInstaller(installerPath);
                return true;
            }
            catch (Exception x)
            {
                MessageDlg.ShowWithException(parent, SkylineResources.UpgradeManager_Install_Failed_attempting_to_upgrade_, x);
                return false;
            }
        }

        private bool ShowUpgradeForm(Version availableVersion, bool updateFound)
        {
            string versionText = availableVersion != null
                ? GetVersionDiff(Checker.CurrentVersion, availableVersion)
                : null;

            using (var dlgUpgrade = new UpgradeDlg(versionText, updateFound))
            {
                dlgUpgrade.Text = ProgramContext.Name;
                dlgUpgrade.RunsInstaller = Checker.RunsInstaller;
                try
                {
                    return dlgUpgrade.ShowDialog(ParentWindow) == DialogResult.OK;
                }
                catch (ObjectDisposedException)
                {
                    try
                    {
                        return dlgUpgrade.ShowDialog(ParentWindow) == DialogResult.OK;
                    }
                    catch (Exception)
                    {
                        return false;
                    }
                }
            }
        }

        private static string GetVersionDiff(Version versionCurrent, Version versionAvailable)
        {
            // For Skyline versioning: Major.Minor.Build.Revision = YY.N.B.DDD
            // B=0 is release, B=1 is daily, B=9 is feature complete
            // Only show abbreviated version (YY.N) for actual releases (Build=0)
            // when the release number (YY.N) has changed
            bool majorUpgrade = versionCurrent == null ||
                                versionCurrent.Major != versionAvailable.Major ||
                                versionCurrent.Minor != versionAvailable.Minor;
            bool isRelease = versionAvailable.Build == 0;

            // A later release of the same day has the same version, and only its commit to show
            if (Equals(versionCurrent, versionAvailable))
                return PublishedRelease.GetVersionText(versionAvailable, Checker.LastManifest?.Current.Commit, true);
            if (majorUpgrade && isRelease)
                return string.Format(@"{0}.{1}", versionAvailable.Major, versionAvailable.Minor);
            return versionAvailable.ToString();
        }
    }
}

/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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
using System.Deployment.Application;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using pwiz.Common.GUI;
using pwiz.Skyline;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Controls.Startup;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    [TestClass]
    public class UpgradeBasicTest : AbstractFunctionalTest
    {
        private TestDeployment _deployment;

        internal static TestDeployment CreateDeployment()
        {
            var testDeployment = new TestDeployment
            {
                IsNetworkDeployed = true,
                CurrentVersion = new Version(3, 6, 1, 10171),
                UpdateVersion = new Version(3, 6, 1, 10172),
                UpdateBytes = 34 * 1024 * 1024,
                UpdateDurationMillis = 1500 // Show LongWaitDlg
            };
            UpgradeManager.AppDeployment = testDeployment;
            return testDeployment;
        }

        [TestMethod]
        public void UpgradeBasicFunctionalTest()
        {
            _deployment = CreateDeployment();

            RunFunctionalTest();
        }

        protected override void InitializeSkylineSettings()
        {
            base.InitializeSkylineSettings();
            UpgradeManager.CheckAtStartup = true;
        }

        protected override void DoTest()
        {
            var upgradeDlg = WaitForOpenForm<UpgradeDlg>();
            Assert.IsTrue(upgradeDlg.UpdateFound && upgradeDlg.UpdateAutomatic);
            Assert.AreEqual(_deployment.UpdateVersion.ToString(), upgradeDlg.VersionText);
            RunUI(() =>
            {
                // Changing check at startup should update immediately
                Assert.IsTrue(UpgradeManager.CheckAtStartup);
                Assert.IsTrue(upgradeDlg.CheckAtStartup);
                upgradeDlg.CheckAtStartup = false;
                Assert.IsFalse(UpgradeManager.CheckAtStartup);
            });
            OkDialog(upgradeDlg, upgradeDlg.AcceptButton.PerformClick);
            var longWaitDlg = WaitForOpenForm<LongWaitDlg>();
            OkDialog(longWaitDlg, () => { });   // Do nothing and the long wait should go away.
            WaitForCondition(() => Equals(_deployment.CurrentVersion, _deployment.UpdateVersion));
            var noUpgradeDlg = ShowDialog<UpgradeDlg>(SkylineWindow.CheckForUpdate);
            Assert.IsFalse(noUpgradeDlg.UpdateFound);
            Assert.IsFalse(noUpgradeDlg.CheckAtStartup);
            OkDialog(upgradeDlg, noUpgradeDlg.AcceptButton.PerformClick);
        }
    }

    [TestClass]
    public class UpgradeCancelTest : AbstractFunctionalTest
    {
        private TestDeployment _deployment;

        [TestMethod]
        public void UpgradeCancelFunctionalTest()
        {
            _deployment = UpgradeBasicTest.CreateDeployment();

            RunFunctionalTest();
        }

        protected override void InitializeSkylineSettings()
        {
            base.InitializeSkylineSettings();
            UpgradeManager.CheckAtStartup = true;
        }

        protected override void DoTest()
        {
            var upgradeDlg = WaitForOpenForm<UpgradeDlg>();
            OkDialog(upgradeDlg, upgradeDlg.CancelButton.PerformClick);
            var longWaitDlg = TryWaitForOpenForm<LongWaitDlg>(800);
            Assert.IsNull(longWaitDlg);
            var startPage = ShowDialog<StartPage>(SkylineWindow.OpenStartPage);
            upgradeDlg = TryWaitForOpenForm<UpgradeDlg>(200);
            Assert.IsNull(upgradeDlg);
            OkDialog(startPage, startPage.Close);
            upgradeDlg = ShowDialog<UpgradeDlg>(SkylineWindow.CheckForUpdate);
            Assert.IsTrue(upgradeDlg.UpdateFound);
            OkDialog(upgradeDlg, upgradeDlg.AcceptButton.PerformClick);
            longWaitDlg = WaitForOpenForm<LongWaitDlg>();
            OkDialog(longWaitDlg, () => { });   // Do nothing and the long wait should go away.
            WaitForCondition(() => Equals(_deployment.CurrentVersion, _deployment.UpdateVersion));

            _deployment.UpdateVersion = new Version(3, 7, 1, 10173);
            upgradeDlg = ShowDialog<UpgradeDlg>(SkylineWindow.CheckForUpdate);
            Assert.IsTrue(upgradeDlg.UpdateFound);
            Assert.AreEqual("3.7", upgradeDlg.VersionText);
            OkDialog(upgradeDlg, upgradeDlg.AcceptButton.PerformClick);
            longWaitDlg = WaitForOpenForm<LongWaitDlg>();
            OkDialog(longWaitDlg, longWaitDlg.CancelDialog);
            Assert.IsFalse(TryWaitForCondition(100, () => Equals(_deployment.CurrentVersion, _deployment.UpdateVersion)));
        }
    }

    [TestClass]
    public class UpgradeErrorsTest : AbstractFunctionalTest
    {
        private TestDeployment _deployment;

        [TestMethod]
        public void UpgradeErrorsFunctionalTest()
        {
            _deployment = UpgradeBasicTest.CreateDeployment();

            RunFunctionalTest();
        }

        protected override void InitializeSkylineSettings()
        {
            base.InitializeSkylineSettings();
            UpgradeManager.CheckAtStartup = false;
        }

        private const string errorText = "Update error text";

        protected override void DoTest()
        {
            // Trust exception
            var upgradeDlg = TryWaitForOpenForm<UpgradeDlg>(200);
            Assert.IsNull(upgradeDlg);
            _deployment.UpdateCheckError = new TrustNotGrantedException();
            upgradeDlg = ShowDialog<UpgradeDlg>(SkylineWindow.CheckForUpdate);
            Assert.IsTrue(upgradeDlg.UpdateFound);
            Assert.IsFalse(upgradeDlg.UpdateAutomatic);
            Assert.AreEqual(_deployment.UpdateVersion.ToString(), upgradeDlg.VersionText);
            RunDlg<MessageDlg>(upgradeDlg.AcceptButton.PerformClick, dlg =>
            {
                Assert.AreEqual(TestDeployment.INSTALL_LINK_TEXT, dlg.Message);
                dlg.OkDialog();
            });

            // Any other exception
            _deployment.UpdateCheckError = new Exception(errorText);
            var errorDlg = ShowDialog<MessageDlg>(SkylineWindow.CheckForUpdate);
            Assert.AreEqual(Resources.UpgradeManager_updateCheck_Complete_Failed_attempting_to_check_for_an_upgrade_, errorDlg.Message);
            Assert.AreEqual(CommonAlertDlg.FormatExceptionDetailMessage(_deployment.UpdateCheckError), errorDlg.DetailMessage);
            RunDlg<UpgradeDlg>(errorDlg.OkDialog, noUpdateDlg =>
            {
                Assert.IsFalse(noUpdateDlg.UpdateFound);
                noUpdateDlg.AcceptButton.PerformClick();
            });

            // Exception during update
            _deployment.UpdateError = _deployment.UpdateCheckError;
            _deployment.UpdateCheckError = null;
            upgradeDlg = ShowDialog<UpgradeDlg>(SkylineWindow.CheckForUpdate);
            Assert.IsTrue(upgradeDlg.UpdateFound && upgradeDlg.UpdateAutomatic);
            Assert.AreEqual(_deployment.UpdateVersion.ToString(), upgradeDlg.VersionText);
            RunDlg<MessageDlg>(upgradeDlg.AcceptButton.PerformClick, dlg =>
            {
                Assert.AreEqual(Resources.UpgradeManager_updateCheck_Complete_Failed_attempting_to_upgrade_, dlg.Message);
                Assert.AreEqual(CommonAlertDlg.FormatExceptionDetailMessage(_deployment.UpdateError), errorDlg.DetailMessage);
                dlg.OkDialog();
            });
            upgradeDlg = WaitForOpenForm<UpgradeDlg>();
            Assert.IsTrue(upgradeDlg.UpdateFound);
            Assert.IsFalse(upgradeDlg.UpdateAutomatic);
            Assert.IsNull(upgradeDlg.VersionText);
            RunDlg<MessageDlg>(upgradeDlg.AcceptButton.PerformClick, dlg =>
            {
                Assert.AreEqual(TestDeployment.INSTALL_LINK_TEXT, dlg.Message);
                dlg.OkDialog();
            });
        }
    }

    /// <summary>
    /// A ClickOnce Skyline that finds a newer Skyline published as an installer: the startup
    /// check offers that version, and accepting it closes Skyline and runs the installer instead
    /// of updating through ClickOnce. A close the user cancels runs no installer. Then what the
    /// installed Skyline is handed: the settings with this installation's uninstall command saved
    /// in them, and their path in the registry.
    /// </summary>
    [TestClass]
    public class UpgradeToInstallerTest : AbstractFunctionalTest
    {
        private const string UNINSTALL_COMMAND = "uninstall this installation";
        private const string PRODUCT_NAME = "ExampleProductName";
        private static readonly string HANDOFF_KEY_PATH = @"Software\MacCossLabUW\" + nameof(UpgradeToInstallerTest);

        private TestDeployment _deployment;

        [TestMethod]
        public void UpgradeToInstallerFunctionalTest()
        {
            using (_deployment = UpgradeBasicTest.CreateDeployment())
            {
                _deployment.AvailableInnoInstallerVersion = new Version(3, 6, 1, 10200);
                RunFunctionalTest();
            }
        }

        protected override void InitializeSkylineSettings()
        {
            base.InitializeSkylineSettings();
            UpgradeManager.CheckAtStartup = true;
        }

        protected override void DoTest()
        {
            TestSupportedWindows();
            TestInstallClosesSkylineFirst();
            TestCanceledCloseRunsNoInstaller();
            TestHandoff();
        }

        /// <summary>
        /// The installer is offered only where it installs: 64-bit Windows 10 or later.
        /// </summary>
        private static void TestSupportedWindows()
        {
            AssertEx.IsTrue(UpgradeManager.IsInnoInstallerSupported(new Version(10, 0, 19045), true));
            AssertEx.IsTrue(UpgradeManager.IsInnoInstallerSupported(new Version(10, 0, 26100), true));
            // Windows 8.1 and 7
            AssertEx.IsFalse(UpgradeManager.IsInnoInstallerSupported(new Version(6, 3, 9600), true));
            AssertEx.IsFalse(UpgradeManager.IsInnoInstallerSupported(new Version(6, 1, 7601), true));
            // 32-bit Windows 10
            AssertEx.IsFalse(UpgradeManager.IsInnoInstallerSupported(new Version(10, 0, 19045), false));
        }

        /// <summary>
        /// The startup offer, accepted: the installer runs as the main window closes, not before.
        /// A stand-in takes the main window's place, so that the Skyline under test stays open.
        /// </summary>
        private void TestInstallClosesSkylineFirst()
        {
            var upgradeDlg = WaitForOpenForm<UpgradeDlg>();
            Assert.IsTrue(upgradeDlg.UpdateFound);
            Assert.AreEqual(_deployment.AvailableInnoInstallerVersion.ToString(), upgradeDlg.VersionText);

            var getMainWindow = UpgradeManager.GetMainWindow;
            Form mainWindow = null;
            RunUI(() =>
            {
                mainWindow = new Form();
                mainWindow.Show();
                mainWindow.FormClosing += (sender, e) => AssertEx.AreEqual(0, _deployment.InstallersRun);
            });
            try
            {
                UpgradeManager.GetMainWindow = () => mainWindow;
                OkDialog(upgradeDlg, upgradeDlg.AcceptButton.PerformClick);
                WaitForCondition(() => _deployment.InstallersRun == 1);
                RunUI(() => AssertEx.IsTrue(mainWindow.IsDisposed));
            }
            finally
            {
                UpgradeManager.GetMainWindow = getMainWindow;
            }
            Assert.AreEqual(_deployment.AvailableInnoInstallerVersion, _deployment.DownloadedInnoVersion);
            Assert.AreEqual(TestDeployment.INSTALLER_PATH, _deployment.InstallerPathRun);
            // Not updated through ClickOnce
            Assert.AreNotEqual(_deployment.UpdateVersion, _deployment.CurrentVersion);
        }

        /// <summary>
        /// With unsaved changes, accepting the upgrade asks to save them first. Canceling that
        /// keeps Skyline open and runs no installer, so the new Skyline never uninstalls one
        /// that is still running.
        /// </summary>
        private void TestCanceledCloseRunsNoInstaller()
        {
            RunUI(() => SkylineWindow.ModifyDocument("Change precursor charges", doc => doc.ChangeSettings(
                doc.Settings.ChangeTransitionFilter(f => f.ChangePeptidePrecursorCharges(new[] { Adduct.TRIPLY_PROTONATED })))));
            // As the startup offer finds it: Help > Check for Updates saves the document first.
            var upgradeDlg = ShowDialog<UpgradeDlg>(() => UpgradeManager.CheckForUpdateAsync(SkylineWindow, false));
            var saveChangesDlg = ShowDialog<MultiButtonMsgDlg>(upgradeDlg.AcceptButton.PerformClick);
            AssertEx.AreEqual(SkylineResources.SkylineWindow_CheckSaveDocument_Do_you_want_to_save_changes, saveChangesDlg.Message);
            OkDialog(saveChangesDlg, saveChangesDlg.BtnCancelClick);
            RunUI(() =>
            {
                AssertEx.IsFalse(SkylineWindow.IsDisposed);
                AssertEx.IsTrue(SkylineWindow.Dirty);
                AssertEx.AreEqual(1, _deployment.InstallersRun);
            });
        }

        private void TestHandoff()
        {
            var handoff = new InstallerHandoff { HandoffKeyPath = HANDOFF_KEY_PATH, ProductName = PRODUCT_NAME };
            try
            {
                RunUI(() => handoff.Record(UNINSTALL_COMMAND));
                Assert.AreEqual(UNINSTALL_COMMAND, Settings.Default.UninstallCommand);
                string configFile;
                using (var key = Registry.CurrentUser.OpenSubKey(HANDOFF_KEY_PATH))
                {
                    Assert.IsNotNull(key);
                    configFile = key.GetValue(PRODUCT_NAME) as string;
                }
                // The settings file just saved, which the new Skyline reads the command from
                Assert.IsNotNull(configFile);
                Assert.AreEqual("user.config", Path.GetFileName(configFile));
                AssertEx.FileExists(configFile);
                AssertEx.Contains(File.ReadAllText(configFile), UNINSTALL_COMMAND);
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(HANDOFF_KEY_PATH, false);
            }
        }
    }

    internal class TestDeployment : UpgradeManager.IDeployment, IDisposable
    {
        public const string INSTALL_LINK_TEXT = "Install link";

        private bool _isCanceled;
        private Action<UpgradeManager.UpdateProgress> _progress;
        private Action<UpgradeManager.UpdateCompletedDetails> _completed;

        public bool IsNetworkDeployed { get; set; }
        public Version CurrentVersion { get; set; }
        public Version UpdateVersion { get; set; }
        public long UpdateBytes { get; set; }
        public int UpdateDurationMillis { get; set; }
        public Exception UpdateCheckError { get; set; }
        public Exception UpdateError { get; set; }

        public UpgradeManager.UpdateCheckDetails CheckForDetailedUpdate()
        {
            if (UpdateCheckError != null)
                throw UpdateCheckError;

            return new UpgradeManager.UpdateCheckDetails(!Equals(CurrentVersion, UpdateVersion), UpdateVersion, UpdateBytes);
        }

        public void UpdateAsync(Action<UpgradeManager.UpdateProgress> updateProgress,
                                Action<UpgradeManager.UpdateCompletedDetails> updateComplete)
        {
            _progress = updateProgress;
            _completed = updateComplete;

            var worker = new BackgroundWorker();
            worker.DoWork += update_DoWork;
            worker.RunWorkerCompleted += update_Complete;
            worker.RunWorkerAsync();
        }

        private void update_DoWork(object sender, DoWorkEventArgs e)
        {
            const int cycles = 10;
            long totalBytes = UpdateBytes;
            for (int i = 0; i < cycles; i++)
            {
                if (_isCanceled || UpdateError != null)
                    return;
                Thread.Sleep(UpdateDurationMillis / cycles);
                _progress(new UpgradeManager.UpdateProgress((i + 1) * totalBytes / cycles, totalBytes));
            }
            CurrentVersion = UpdateVersion;
        }

        private void update_Complete(object sender, RunWorkerCompletedEventArgs e)
        {
            _completed(new UpgradeManager.UpdateCompletedDetails(_isCanceled, UpdateError));
        }

        public void UpdateAsyncCancel()
        {
            _isCanceled = true;
        }

        public void Restart()
        {
            // Do nothing
        }

        public Version GetVersionFromUpdateLocation()
        {
            return UpdateVersion;
        }

        public void OpenInstallLink(Control parentWindow)
        {
            MessageDlg.Show(parentWindow, INSTALL_LINK_TEXT);
        }

        /// <summary>
        /// The installer version to report as published, or null for none, which leaves the
        /// ClickOnce update path the other tests exercise.
        /// </summary>
        public Version AvailableInnoInstallerVersion { get; set; }

        /// <summary>
        /// The path <see cref="DownloadInnoInstaller"/> reports, with nothing downloaded.
        /// </summary>
        public const string INSTALLER_PATH = "downloaded installer";

        /// <summary>
        /// The version <see cref="DownloadInnoInstaller"/> was last asked for.
        /// </summary>
        public Version DownloadedInnoVersion { get; private set; }

        /// <summary>
        /// How many times <see cref="RunInnoInstaller"/> was called, instead of running an
        /// installer, and with what path the last time.
        /// </summary>
        public int InstallersRun { get; private set; }
        public string InstallerPathRun { get; private set; }

        public Version GetAvailableInnoInstallerVersion()
        {
            return AvailableInnoInstallerVersion;
        }

        public string DownloadInnoInstaller(Control parentWindow, Version version)
        {
            DownloadedInnoVersion = version;
            return INSTALLER_PATH;
        }

        public void RunInnoInstaller(string installerPath)
        {
            InstallersRun++;
            InstallerPathRun = installerPath;
        }

        public void Dispose()
        {
            _progress = null;
            _completed = null;
        }
    }
}

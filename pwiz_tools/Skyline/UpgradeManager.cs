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
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;

namespace pwiz.Skyline
{
    public sealed class UpgradeManager
    {
        private static bool _checkedAtStartup;

        public static IDeployment _appDeployment = new AppDeploymentWrapper();

        public static IDeployment AppDeployment
        {
            get { return _appDeployment; }
            set
            {
                _checkedAtStartup = false;
                _appDeployment = value;
            }
        }

        public static bool CheckAtStartup
        {
            get { return Settings.Default.UpdateCheckAtStartup; }
            set { Settings.Default.UpdateCheckAtStartup = value; }
        }

        /// <summary>
        /// The window closed before the Inno Setup installer runs: the main Skyline window, or
        /// null while only the start page is open. A test replaces this with a window of its own,
        /// so that accepting the installer does not close the Skyline under test.
        /// </summary>
        public static Func<Form> GetMainWindow { get; set; } = () => Program.MainWindow;

        /// <summary>
        /// True if the Inno Setup installer can install on a computer with the given Windows
        /// version: it installs only on 64-bit Windows 10 or later, while this ClickOnce Skyline
        /// also runs on Windows 7 and 8.1. Its refusal would be silent, since it runs with
        /// /SUPPRESSMSGBOXES after Skyline closes, so it is not offered where it would refuse.
        /// </summary>
        public static bool IsInnoInstallerSupported(Version windowsVersion, bool is64BitWindows)
        {
            return is64BitWindows && windowsVersion.Major >= 10;
        }

        private readonly Control _parentWindow;
        private readonly bool _startup;
        private AutoResetEvent _endUpdateEvent;
        private UpdateCheckDetails _updateInfo;
        private UpdateCompletedDetails _completeArgs;

        public static void CheckForUpdateAsync(Control parentWindow, bool startup = true)
        {
            if (startup)
            {
                if (_checkedAtStartup)
                    return;
                _checkedAtStartup = true;
            }

            if (AppDeployment.IsNetworkDeployed && (CheckAtStartup || !startup))
            {
                new UpgradeManager(parentWindow, startup).BeginCheck();
            }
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
            // Use backround worker instead of CheckForUpdateAsync to avoid
            // saving state about update availability
            var worker = new BackgroundWorker();
            worker.DoWork += updateCheck_DoWork;
            worker.RunWorkerCompleted += updateCheck_Complete;
            worker.RunWorkerAsync();
        }

        private void updateCheck_DoWork(object sender, DoWorkEventArgs e)
        {
            try
            {
                // A newer Skyline published as an installer replaces this ClickOnce one. Until
                // one is published, ClickOnce keeps updating as before.
                var innoVersion = AppDeployment.GetAvailableInnoInstallerVersion();
                if (innoVersion != null)
                {
                    e.Result = innoVersion;
                    return;
                }
                e.Result = AppDeployment.CheckForDetailedUpdate();
            }
            catch (Exception x)
            {
                e.Result = x;
            }
        }

        private void updateCheck_Complete(object sender, RunWorkerCompletedEventArgs e)
        {
            if (e.Result is Version innoVersion)
            {
                if (ShowUpgradeForm(innoVersion, true, true))
                    InstallInnoVersion(innoVersion);
                return;
            }
            var exTrust = e.Result as TrustNotGrantedException;
            if (exTrust != null)
            {
                if (ShowUpgradeForm(AppDeployment.GetVersionFromUpdateLocation(), false, true))
                    AppDeployment.OpenInstallLink(ParentWindow);
                return;
            }
            var ex = e.Result as Exception;
            if (ex != null)
            {
                // Show an error message box to allow a user to inspect the exception stack trace
                MessageDlg.ShowWithException(ParentWindow,
                    Resources.UpgradeManager_updateCheck_Complete_Failed_attempting_to_check_for_an_upgrade_, ex);
                // Show no upgrade found message to allow a user to turn off or on this checking
                ShowUpgradeForm(null, false, false);
                return;
            }
            _updateInfo = e.Result as UpdateCheckDetails;
            if (_updateInfo != null && _updateInfo.UpdateAvailable)
            {
                if (!ShowUpgradeForm(_updateInfo.AvailableVersion, true, true))
                    return;

                using (var longWaitUpdate = new LongWaitDlg())
                {
                    longWaitUpdate.Text = string.Format(SkylineResources.UpgradeManager_updateCheck_Complete_Upgrading__0_, Program.Name);
                    longWaitUpdate.Message = GetProgressMessage(0, _updateInfo.UpdateSizeBytes ?? 0);
                    longWaitUpdate.ProgressValue = 0;
                    AutoResetEvent endUpdateEvent = null;
                    try
                    {
                        lock (this)
                        {
                            Assume.IsNull(_endUpdateEvent);
                            _endUpdateEvent = endUpdateEvent = new AutoResetEvent(false);
                        }

                        longWaitUpdate.PerformWork(ParentWindow, 500, broker =>
                        {
                            BeginUpdate(broker);
                            endUpdateEvent.WaitOne();
                            broker.ProgressValue = 100;
                        });
                    }
                    finally
                    {
                        lock (this)
                        {
                            if (endUpdateEvent != null)
                            {
                                _endUpdateEvent = null;
                            }
                        }
                        endUpdateEvent?.Dispose();
                    }
                }
                if (_completeArgs == null || _completeArgs.Cancelled)
                    return;

                if (_completeArgs.Error != null)
                {
                    MessageDlg.ShowWithException(ParentWindow,
                        Resources.UpgradeManager_updateCheck_Complete_Failed_attempting_to_upgrade_, _completeArgs.Error);
                    if (ShowUpgradeForm(null, false, true))
                        AppDeployment.OpenInstallLink(ParentWindow);
                    return;
                }

                AppDeployment.Restart();
            }
            else if (!_startup)
            {
                ShowUpgradeForm(null, false, false);
            }
        }

        /// <summary>
        /// Replaces this ClickOnce Skyline with the published Inno Setup one: downloads and checks
        /// its installer, closes Skyline, and runs the installer, which starts the new Skyline
        /// when it is done.
        /// </summary>
        private void InstallInnoVersion(Version version)
        {
            string installerPath = AppDeployment.DownloadInnoInstaller(ParentWindow, version);
            if (installerPath != null)
                CloseAndRunInstaller(installerPath);
        }

        /// <summary>
        /// Closes Skyline before the installer runs, so that the user can save a document first,
        /// and the new Skyline never uninstalls this one while it is still open. The installer
        /// starts as the main window closes, because the process ends with that window (see
        /// SkylineWindow.OnHandleDestroyed), and not at all if the user cancels the close.
        /// </summary>
        private void CloseAndRunInstaller(string installerPath)
        {
            var mainWindow = GetMainWindow();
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

        private static bool TryRunInstaller(Control parent, string installerPath)
        {
            try
            {
                AppDeployment.RunInnoInstaller(installerPath);
                return true;
            }
            catch (Exception ex)
            {
                MessageDlg.ShowWithException(parent,
                    Resources.UpgradeManager_updateCheck_Complete_Failed_attempting_to_upgrade_, ex);
                return false;
            }
        }

        private void BeginUpdate(ILongWaitBroker broker)
        {
            AppDeployment.UpdateAsync(ev => update_ProgressChanged(ev, broker), update_Complete);
        }

        private bool ShowUpgradeForm(Version availableVersion, bool automatic, bool updateFound)
        {
            string versionText = availableVersion != null
                ? GetVersionDiff(AppDeployment.CurrentVersion, availableVersion)
                : null;

            using (var dlgUpgrade = new UpgradeDlg(versionText, automatic, updateFound))
            {
                dlgUpgrade.Text = Program.Name;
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
            if (versionCurrent.Major != versionAvailable.Major || versionCurrent.Minor != versionAvailable.Minor)
                return string.Format(@"{0}.{1}", versionAvailable.Major, versionAvailable.Minor);
            return versionAvailable.ToString();
        }

        private void update_ProgressChanged(UpdateProgress e, ILongWaitBroker broker)
        {
            if (broker.IsCanceled)
                AppDeployment.UpdateAsyncCancel();
            else
            {
                long updateBytes = Math.Max(_updateInfo.UpdateSizeBytes ?? 0, e.BytesTotal);
                broker.Message = GetProgressMessage(e.BytesCompleted, updateBytes);
                broker.ProgressValue = updateBytes == 0
                    ? 0 : (int)Math.Min(99, e.BytesCompleted * 100 / updateBytes);
            }
        }

        private string GetProgressMessage(long bytesCompleted, long totalBytes)
        {
            return string.Format(SkylineResources.UpgradeManager_GetProgressMessage_Upgrading_to__0___downloading__1__of__2__, _updateInfo.AvailableVersion,
                new FileSize(bytesCompleted), new FileSize(totalBytes));
        }

        private void update_Complete(UpdateCompletedDetails e)
        {
            _completeArgs = e;
            lock (this)
            {
                _endUpdateEvent?.Set();
            }
        }

        /// <summary>
        /// The ClickOnce deployment this Skyline runs from, and the two ways it can be upgraded:
        /// by ClickOnce itself, or by the Inno Setup installer published in the InstallUrl folder,
        /// which replaces ClickOnce. The installer is checked for first.
        /// </summary>
        public interface IDeployment
        {
            /// <summary>
            /// Whether this Skyline was started through ClickOnce. Nothing is checked for otherwise.
            /// </summary>
            bool IsNetworkDeployed { get; }
            Version CurrentVersion { get; }

            UpdateCheckDetails CheckForDetailedUpdate();
            void UpdateAsync(Action<UpdateProgress> updateProgress, Action<UpdateCompletedDetails> updateComplete);
            void UpdateAsyncCancel();
            void Restart();

            Version GetVersionFromUpdateLocation();
            void OpenInstallLink(Control parentWindow);

            /// <summary>
            /// The version of the Inno Setup installer published in the InstallUrl folder, when it
            /// is newer than this one, or null when none is published, it cannot be read, or it is
            /// not newer.
            /// </summary>
            Version GetAvailableInnoInstallerVersion();

            /// <summary>
            /// Downloads the published Inno Setup installer, checks that it is from the publisher
            /// of this Skyline, and leaves the new Skyline what it needs to take this one's
            /// settings and uninstall it (see <see cref="InstallerHandoff"/>). Returns the
            /// installer's path, or null when the download was canceled or failed, or the
            /// installer was refused, after telling the user why.
            /// </summary>
            string DownloadInnoInstaller(Control parentWindow, Version version);

            /// <summary>
            /// Starts the downloaded installer. Called as this Skyline closes, so that it is gone
            /// before the new one uninstalls it.
            /// </summary>
            void RunInnoInstaller(string installerPath);
        }

        public sealed class UpdateCheckDetails
        {
            public UpdateCheckDetails(bool updateAvailable, Version availableVersion, long? updateSizeBytes)
            {
                UpdateAvailable = updateAvailable;
                AvailableVersion = availableVersion;
                UpdateSizeBytes = updateSizeBytes;
            }

            public bool UpdateAvailable { get; private set; }
            public Version AvailableVersion { get; private set; }
            public long? UpdateSizeBytes { get; private set; }
        }

        public sealed class UpdateProgress
        {
            public UpdateProgress(long bytesCompleted, long bytesTotal)
            {
                BytesCompleted = bytesCompleted;
                BytesTotal = bytesTotal;
            }

            public long BytesCompleted { get; private set; }
            public long BytesTotal { get; private set; }
        }

        public sealed class UpdateCompletedDetails
        {
            public UpdateCompletedDetails(bool cancelled, Exception error)
            {
                Cancelled = cancelled;
                Error = error;
            }

            public bool Cancelled { get; private set; }
            public Exception Error { get; private set; }
        }

        private sealed class AppDeploymentWrapper : IDeployment
        {
            private readonly ApplicationDeployment _applicationDeployment;

            public AppDeploymentWrapper()
            {
                if (ApplicationDeployment.IsNetworkDeployed)
                    _applicationDeployment = ApplicationDeployment.CurrentDeployment;
            }

            public bool IsNetworkDeployed
            {
                get { return _applicationDeployment != null; }
            }

            public Version CurrentVersion { get { return _applicationDeployment.CurrentVersion; } }

            public UpdateCheckDetails CheckForDetailedUpdate()
            {
                // CONSIDER: Some way to set trust to get this working? Below did not work
                // https://stackoverflow.com/questions/14688282/clickonce-full-trust-app-update-failing-with-trustnotgrantedexception-on-windows
//                var appId = new ApplicationIdentity(_applicationDeployment.UpdatedApplicationFullName);
//                var unrestrictedPerms = new PermissionSet(PermissionState.Unrestricted);
//                var appTrust = new ApplicationTrust(appId)
//                {
//                    DefaultGrantSet = new PolicyStatement(unrestrictedPerms),
//                    IsApplicationTrustedToRun = true,
//                    Persist = true
//                };
//                ApplicationSecurityManager.UserApplicationTrusts.Add(appTrust);
                var info = _applicationDeployment.CheckForDetailedUpdate(false);

                // Accessing version and size properties throw if no update is available
                if (!info.UpdateAvailable)
                    return new UpdateCheckDetails(false, null, null);

                return new UpdateCheckDetails(info.UpdateAvailable, info.AvailableVersion, info.UpdateSizeBytes);
            }

            public void UpdateAsync(Action<UpdateProgress> updateProgress,
                                    Action<UpdateCompletedDetails> updateComplete)
            {
                _applicationDeployment.UpdateProgressChanged += (s, e) =>
                {
                    updateProgress(new UpdateProgress(e.BytesCompleted, e.BytesTotal));
                };
                _applicationDeployment.UpdateCompleted += (s, e) =>
                {
                    updateComplete(new UpdateCompletedDetails(e.Cancelled, e.Error));
                };
                _applicationDeployment.UpdateAsync();
            }

            public void UpdateAsyncCancel()
            {
                _applicationDeployment.UpdateAsyncCancel();
            }

            public void Restart()
            {
                Application.Restart();
            }

            public Version GetVersionFromUpdateLocation()
            {
                try
                {
                    using var httpClient = new HttpClientWithProgress(new SilentProgressMonitor());
                    string applicationPage = httpClient.DownloadString(_applicationDeployment.UpdateLocation);
                    // ReSharper disable once LocalizableElement
                    Match match = Regex.Match(applicationPage, "<assemblyIdentity .*version=\"([^\"]*)\"");
                    if (match.Success)
                        return new Version(match.Groups[1].Value);
                }
                catch (Exception ex)
                {
                    // Ignore but log to debug console in debug builds
                    // Detailed error from HttpClientWithProgress preserved for diagnostics
                    Debug.WriteLine($@"Failed to check for updates: {ex.Message}");
                }
                return null;
            }

            public void OpenInstallLink(Control parentWindow)
            {
                bool is64 = Environment.Is64BitOperatingSystem;
                string shorNameInstall = Install.Type == Install.InstallType.release
                    ? (is64 ? @"skyline64" : @"skyline32")
                    : (is64 ? @"skyline-daily64" : @"skyline-daily32"); // Keep -daily

                WebHelpers.OpenSkylineShortLink(parentWindow, shorNameInstall);
            }

            public Version GetAvailableInnoInstallerVersion()
            {
                // On Windows 7 or 8.1 ClickOnce updates stay the only updates.
                if (!IsInnoInstallerSupported(Environment.OSVersion.Version, Environment.Is64BitOperatingSystem))
                    return null;
                try
                {
                    // The manifest the installer build publishes beside the installer:
                    // { "version": "26.1.1.300" }
                    using var httpClient = new HttpClientWithProgress(new SilentProgressMonitor());
                    var manifest = JObject.Parse(httpClient.DownloadString(
                        GetPublishedUri(Settings.Default.ProductName + @".json")));
                    string versionText = (string) manifest[@"version"] ?? string.Empty;
                    if (!Version.TryParse(versionText, out var version))
                        return null;
                    return version > CurrentVersion ? version : null;
                }
                catch (Exception ex)
                {
                    // Not published yet, or unreachable: ClickOnce carries on as before.
                    Debug.WriteLine($@"No published installer: {ex.Message}");
                    return null;
                }
            }

            public string DownloadInnoInstaller(Control parentWindow, Version version)
            {
                string installerFileName = Settings.Default.ProductName + @"-Setup-" + version + @".exe";
                string installerPath = Path.Combine(Path.GetTempPath(), installerFileName);
                try
                {
                    using (var longWaitDlg = new LongWaitDlg())
                    {
                        longWaitDlg.Text = string.Format(SkylineResources.UpgradeManager_updateCheck_Complete_Upgrading__0_, Program.Name);
                        longWaitDlg.Message = string.Format(
                            SkylineResources.UpgradeManager_InstallInnoVersion_Downloading_the__0__installer,
                            Settings.Default.ProductName);
                        var status = longWaitDlg.PerformWork(parentWindow, 500, progressMonitor =>
                        {
                            using var httpClient = new HttpClientWithProgress(progressMonitor);
                            httpClient.DownloadFile(GetPublishedUri(installerFileName), installerPath);
                        });
                        if (status.IsCanceled)
                            return null;
                    }
                    // Nothing downloaded is run unless it is from the publisher of this Skyline.
                    // ClickOnce checked the publisher of its updates itself; this installer is not
                    // a ClickOnce update. Refused, it leaves this ClickOnce installation as it was.
                    if (!IsTrustedInstaller(installerPath))
                    {
                        throw new IOException(string.Format(
                            SkylineResources.UpgradeManager_InstallInnoVersion_The_downloaded_installer__0__is_not_signed_by_the_publisher_of__1__and_was_not_run_,
                            installerPath, Program.Name));
                    }
                    // Recorded while Skyline is still open, so that a failure is seen. A close the
                    // user then cancels leaves it in place, for a Skyline installed later by hand.
                    var handoff = new InstallerHandoff();
                    handoff.Record(handoff.FindClickOnceUninstallCommand());
                    return installerPath;
                }
                catch (Exception ex)
                {
                    MessageDlg.ShowWithException(parentWindow,
                        Resources.UpgradeManager_updateCheck_Complete_Failed_attempting_to_upgrade_, ex);
                    return null;
                }
            }

            public void RunInnoInstaller(string installerPath)
            {
                // For the current user only, as the ClickOnce installation was, with no
                // questions: /SILENT shows only the installer's progress, and /LAUNCH starts
                // the new Skyline when it is done, since a silent install has no finish page.
                // The installer replaces this Skyline, and the new one uninstalls it.
                Process.Start(new ProcessStartInfo(installerPath,
                    @"/SILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER /LAUNCH") { UseShellExecute = true });
            }

            private static bool IsTrustedInstaller(string installerPath)
            {
                using var process = Process.GetCurrentProcess();
                return AuthenticodeSignature.IsTrustedInstaller(installerPath, process.MainModule?.FileName);
            }

            private static Uri GetPublishedUri(string fileName)
            {
                string folderUrl = Settings.Default.InstallUrl;
                if (!folderUrl.EndsWith(@"/"))
                    folderUrl += @"/";
                return new Uri(folderUrl + Uri.EscapeDataString(fileName));
            }
        }
    }
}

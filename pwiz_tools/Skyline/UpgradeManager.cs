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
                    AppDeployment.InstallInnoVersion(ParentWindow, innoVersion);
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
            // For Skyline versioning: Major.Minor.Build.Revision = YY.N.B.DDD
            // B=0 is release, B=1 is daily, B=9 is feature complete
            // Only show abbreviated version (YY.N) for actual releases (Build=0)
            // when the release number (YY.N) has changed
            bool majorUpgrade = versionCurrent.Major != versionAvailable.Major ||
                                versionCurrent.Minor != versionAvailable.Minor;
            bool isRelease = versionAvailable.Build == 0;

            if (majorUpgrade && isRelease)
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
            /// Downloads the published Inno Setup installer, leaves the new Skyline what it needs to
            /// take this one's settings and uninstall it (see <see cref="InstallerHandoff"/>),
            /// starts the installer, and closes this Skyline so that it can be replaced.
            /// </summary>
            void InstallInnoVersion(Control parentWindow, Version version);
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

            public void InstallInnoVersion(Control parentWindow, Version version)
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
                            return;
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
                    var handoff = new InstallerHandoff();
                    handoff.Record(handoff.FindClickOnceUninstallCommand());
                    // For the current user only, as the ClickOnce installation was, with no
                    // questions: /SILENT shows only the installer's progress, and /LAUNCH starts
                    // the new Skyline when it is done, since a silent install has no finish page.
                    Process.Start(new ProcessStartInfo(installerPath,
                        @"/SILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER /LAUNCH") { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    MessageDlg.ShowWithException(parentWindow,
                        Resources.UpgradeManager_updateCheck_Complete_Failed_attempting_to_upgrade_, ex);
                    return;
                }
                // The installer replaces this Skyline, and the new one uninstalls it.
                Application.Exit();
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

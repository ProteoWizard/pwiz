/*
 * Original author: Trevor Killeen <killeent .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2013 University of Washington - Seattle, WA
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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.ToolsUI
{
    public partial class RInstaller : FormEx
    {
        private readonly string _version;
        private bool _installed;  // Not readonly - updated when R installation succeeds
        private readonly TextWriter _writer;
        private string PathToInstallScript { get; set; }
        private ICollection<ToolPackage> PackagesToInstall { get; set; }

        public RInstaller(ProgramPathContainer rPathContainer, ICollection<ToolPackage> packages, TextWriter writer, string pathToInstallScript)
            : this(rPathContainer, packages, RUtil.CheckInstalled(rPathContainer.ProgramVersion), writer, pathToInstallScript)
        {
        }

        public RInstaller(ProgramPathContainer rPathContainer, ICollection<ToolPackage> packages, bool installed, TextWriter writer, string pathToInstallScript)
        {
            PackagesToInstall = packages;
            _version = rPathContainer.ProgramVersion;
            _installed = installed;
            _writer = writer;
            PathToInstallScript = pathToInstallScript;
            InitializeComponent();
        }

        public bool IsLoaded { get; private set; }

        private void RInstaller_Load(object sender, EventArgs e)
        {
            if (!_installed && (PackagesToInstall.Count != 0))
            {
                PopulatePackageListBox();
                labelMessage.Text = string.Format(Resources.RInstaller_RInstaller_Load_This_tool_requires_the_use_of_R__0__and_the_following_packages_,
                                                  _version);
            }
            else if (!_installed)
            {
                labelMessage.Text = string.Format(
                    Resources.RInstaller_RInstaller_Load_This_tool_requires_the_use_of_R__0___Click_Install_to_begin_the_installation_process_,
                    _version);
                int shift = btnCancel.Top - listBoxPackages.Top;
                listBoxPackages.Visible = listBoxPackages.Enabled = false;
                Height -= shift;
            }
            else if (PackagesToInstall.Count != 0)
            {
                PopulatePackageListBox();
                labelMessage.Text = Resources.RInstaller_RInstaller_Load_This_Tool_requires_the_use_of_the_following_R_Packages_;
            }
            IsLoaded = true;
        }

        private IList<string> MakePackageList()
        {
            var packageList = new List<string>();
            foreach (var packageContainer in PackagesToInstall)
            {
                if (packageContainer.Version == null)
                {
                    packageList.Add(packageContainer.Name);
                }
                else
                {
                    packageList.Add(string.Concat(packageContainer.Name, @" (", packageContainer.Version, @")"));
                }
            }
            return packageList;
        } 

        private void PopulatePackageListBox()
        {
            listBoxPackages.DataSource = MakePackageList();
        }

        private void btnInstall_Click(object sender, EventArgs e)
        {
            OkDialog();
        }

        public void OkDialog()
        {
            Enabled = false;

            if ((_installed || GetR()) && (PackagesToInstall.Count == 0 || GetPackages()))
            {
                // Installation succeeded - close the dialog
                DialogResult = DialogResult.Yes;
            }
            else
            {
                // Installation failed or was canceled - re-enable the form so user can retry
                Enabled = true;
            }
        }

        private bool GetR()
        {
            try
            {
                IProgressStatus status;
                using (var dlg = new LongWaitDlg())
                {
                    // Short wait, because this can't possible happen fast enough to avoid
                    // showing progress, except in testing
                    status = dlg.PerformWork(this, 50, progressMonitor =>
                    {
                        progressMonitor.UpdateProgress(new ProgressStatus(ToolsUIResources.RInstaller_InstallR_Downloading_R));
                        DownloadR(progressMonitor);
                    });
                }
                if (status.IsCanceled)
                    return false; // Stay on form, allow retry
                    
                using (var dlg = new LongWaitDlg(null, false))
                {
                    dlg.Message = ToolsUIResources.RInstaller_GetR_Installing_R;
                    dlg.PerformWork(this, 50, InstallR);
                }
                MessageDlg.Show(this, Resources.RInstaller_GetR_R_installation_complete_);
                
                // Mark R as installed so we don't try to install it again on retry
                _installed = true;
            }
            catch (Exception ex)
            {
                MessageDlg.ShowException(this, ex);
                return false; // Stay on form, allow retry
            }
            return true;
        }

        private string DownloadPath { get; set; }

        private void DownloadR(IProgressMonitor longWaitBroker)
        {
            // the repository containing the downloadable R exes
            const string baseUri = "http://cran.r-project.org/bin/windows/base/";

            // format the file name, e.g. R-2.15.2-win.exe
            string exe = @"R-" + _version + @"-win.exe";

            // create the download path for the file
            DownloadPath = Path.GetTempPath() + exe;

            // create the webclient
            using (var webClient = new MultiFileAsynchronousDownloadClient(longWaitBroker, 2))
            {
                // First try downloading it as if it is the most recent release of R. The most
                // recent version is stored in a different location of the CRAN repo than older versions.
                // Otherwise, check and see if it is an older release

                var recentUri = new Uri(baseUri + exe);
                var olderUri = new Uri(baseUri + @"old/" + _version + @"/" + exe);

                try
                {
                    webClient.DownloadFileAsyncOrThrow(recentUri, DownloadPath);
                }
                catch (OperationCanceledException)
                {
                    // Don't try alternate URL on cancellation, just propagate
                    throw;
                }
                catch (Exception)
                {
                    // First URL failed, try the older release location
                    webClient.DownloadFileAsyncOrThrow(olderUri, DownloadPath);
                }
            }
        }

        private void InstallR()
        {
            var processRunner = TestRunProcess ?? new SynchronousRunProcess();
            // an exit code of 0 indicates a successful installation
            if (processRunner.RunProcess(new Process {StartInfo = new ProcessStartInfo {FileName = DownloadPath}}) != 0)
                throw new ToolExecutionException(
                    Resources.RInstaller_InstallR_R_installation_was_not_completed__Cancelling_tool_installation_);
        }

        private bool GetPackages()
        {
            try
            {
                using (var dlg = new LongWaitDlg(null, false))
                {
                    dlg.Message = ToolsUIResources.RInstaller_GetPAckages_Installing_Packages;
                    dlg.PerformWork(this, 1000, InstallPackages);
                }
            }
            catch (Exception ex)
            {
                ExceptionUtilUI.DisplayOrReportException(this, ex);
                return false;
            }
            return true;
        }

        // Exit code when the user exits the package install command script before it finishes.
        public const int EXIT_EARLY_CODE = -1073741510;

        private void InstallPackages()
        {
            if (PackagesToInstall.Count == 0)
                return;

            const string checkedSite = RUtil.INTERNET_CHECK_SITE;
            if (!RUtil.CheckForInternetConnection(out var errorMessage))
            {
                var failureMessage = GetInternetConnectionForPackagesFailureMessage(checkedSite, errorMessage);
                throw new ToolExecutionException(failureMessage);
            }

            string programPath = PackageInstallHelpers.FindRProgramPath(_version);
            var argumentBuilder = new StringBuilder();
            // ReSharper disable LocalizableElement
            argumentBuilder.Append("\"" + programPath + "\"").Append(" -f \"").Append(PathToInstallScript).Append("\" --slave");
            // ReSharper restore LocalizableElement
            try
            {
                ISkylineProcessRunnerWrapper processRunner = TestSkylineProcessRunnerWrapper ?? new SkylineProcessRunnerWrapper();
                int exitCode = processRunner.RunProcess(argumentBuilder.ToString(), true, _writer);
                if (exitCode == EXIT_EARLY_CODE) // When the user exits the command script before it finishes.
                {
                    throw new ToolExecutionException(string.Format(Resources.RInstaller_InstallPackages_Error__Package_installation_did_not_complete__Output_logged_to_the_Immediate_Window_));
                }
                if (exitCode != 0)
                {
                    throw new ToolExecutionException(Resources.RInstaller_InstallPackages_Unknown_Error_installing_packages__Output_logged_to_the_Immediate_Window_);
                }

                //Check for packages again. 
                var failedPackages = PackageInstallHelpers.WhichPackagesToInstall(PackagesToInstall, programPath);
                if (failedPackages.Count != 0)
                {
                    if (failedPackages.Count == 1)
                    {
                        throw new ToolExecutionException(
                            string.Format(TextUtil.LineSeparate(ToolsUIResources.RInstaller_InstallPackages_The_package__0__failed_to_install_,
                                                                string.Empty,
                                                                Resources.RInstaller_InstallPackages_Output_logged_to_the_Immediate_Window_), failedPackages.First().Name));
                    }
                    IEnumerable<string> failedPackagesTitles = failedPackages.Select(p => p.Name);
                    throw new ToolExecutionException(
                        TextUtil.LineSeparate(Resources.RInstaller_InstallPackages_The_following_packages_failed_to_install_,
                                                            string.Empty,                                    
                                                            TextUtil.LineSeparate(failedPackagesTitles),
                                                            string.Empty,
                                                            Resources.RInstaller_InstallPackages_Output_logged_to_the_Immediate_Window_));
                }
            }
            catch (IOException ex)
            {
                throw new ToolExecutionException(TextUtil.LineSeparate(Resources.RInstaller_InstallPackages_Unknown_error_installing_packages__Tool_Installation_Failed_,
                                                                  string.Empty,
                                                                  ex.Message));
            }
        }

        public static string GetInternetConnectionForPackagesFailureMessage(string checkedSite, string errorMessage)
        {
            var failedMessage = string.IsNullOrEmpty(checkedSite)
                ? ToolsUIResources.RInstaller_InstallPackages_Error__No_internet_connection_
                : string.Format(ToolsUIResources.RInstaller_InstallPackages_Error__Failed_to_connect_to_the_website__0_, checkedSite);
                
            // Include detailed error message if available (DNS failure, proxy issues, etc.)
            var messageParts = new List<string> { failedMessage };
            if (!string.IsNullOrEmpty(errorMessage))
                messageParts.Add(errorMessage);
            messageParts.Add(string.Empty);
            messageParts.Add(ToolsUIResources.RInstaller_InstallPackages_Installing_R_packages_requires_an_internet_connection__Please_check_your_connection_and_try_again);
            return TextUtil.LineSeparate(messageParts.ToArray());
        }

        #region Functional testing support

        public interface IPackageInstallHelpers
        {
            ICollection<ToolPackage> WhichPackagesToInstall(ICollection<ToolPackage> packages, string pathToR);
            string FindRProgramPath(string rVersion);
        } 

        public IPackageInstallHelpers PackageInstallHelpers
        {
            get { return _packageInstallHelpers ??= new PackageInstallHelpers(); }
            set { _packageInstallHelpers = value; }
        }
        private IPackageInstallHelpers _packageInstallHelpers { get; set; }

        public IRunProcess TestRunProcess { get; set; }
        public ISkylineProcessRunnerWrapper TestSkylineProcessRunnerWrapper { get; set; }   

        public string Message
        {
            get { return labelMessage.Text; }
        }

        public int PackagesListCount
        {
            get { return listBoxPackages.Items.Count; }
        }
        #endregion
    }

    internal class PackageInstallHelpers : RInstaller.IPackageInstallHelpers
    {
        public ICollection<ToolPackage> WhichPackagesToInstall(ICollection<ToolPackage> packages, string pathToR)
        {
            return RUtil.WhichPackagesToInstall(packages, pathToR);
        }

        public string FindRProgramPath(string rVersion)
        {
            return RUtil.FindRProgramPath(rVersion);
        }
    }

    public static class RUtil
    {
        private const string REGISTRY_LOCATION = @"SOFTWARE\R-core\R\";

        // Checks the registry to see if the specified version of R is installed on
        // the local machine, e.g. "2.15.2" or "3.0.0"
        /// <summary>
        /// Checks the registry to see if the specified version of R is installed on the local
        /// machine, e.g. "2.15.2" or "3.00"
        /// </summary>
        /// <param name="rVersion">The version to check</param>
        public static bool CheckInstalled(string rVersion)
        {
            return (Registry.LocalMachine.OpenSubKey(REGISTRY_LOCATION + rVersion) ?? Registry.CurrentUser.OpenSubKey(REGISTRY_LOCATION + rVersion)) != null;
        }

        /// <summary>
        /// Finds the program path for the specified version of R.
        /// </summary>
        /// <param name="rVersion">The version of R, e.g. "2.15.2"</param>
        public static string FindRProgramPath(string rVersion)
        {
            RegistryKey rKey = Registry.LocalMachine.OpenSubKey(REGISTRY_LOCATION + rVersion) ?? Registry.CurrentUser.OpenSubKey(REGISTRY_LOCATION + rVersion);
            if (rKey == null)
                return null;

            string installPath = rKey.GetValue(@"InstallPath") as string;
            // ReSharper disable LocalizableElement
            return (installPath != null) ? installPath + "\\bin\\R.exe" : null;
            // ReSharper restore LocalizableElement
        }

        /// <summary>
        ///  Writes a file with an R script that will check for each package.
        /// </summary>
        /// <param name="packages"> list of all packages to check.</param>
        /// <returns> Path to R script</returns>
        public static string WriteCheckForPackagesFile(IEnumerable<ToolPackage> packages)
        {
            var filePath = Path.GetTempFileName();
            using (StreamWriter file = new StreamWriter(filePath))
            {
                file.WriteLine(@"a<-installed.packages()");
                file.WriteLine(@"packages<-a[,1]");

                // Function that looks up all the version of a specified package.
                
                foreach (ToolPackage package in packages)
                {
                    string name = package.Name;
                    string version = package.Version;
                    file.WriteLine(@"# Check For Package {0}", name);
                    // ReSharper disable LocalizableElement
                    file.WriteLine("cat(\"{0} - \")", name);
                    // ReSharper restore LocalizableElement
                    if (string.IsNullOrEmpty(version))
                    {
                        // Just check if it exists if there is no version provided
                        // ReSharper disable LocalizableElement
                        file.WriteLine("cat (is.element(\"{0}\",packages))", name);
                        // ReSharper restore LocalizableElement
                    }
                    else
                    {
                        // ReSharper disable LocalizableElement
                        file.WriteLine("cat (is.element(\"{0}\",packages) && (packageVersion(\"{0}\") >= \"{1}\"))", name, version);
                        // ReSharper restore LocalizableElement
                    }
                    // ReSharper disable LocalizableElement
                    file.WriteLine("cat(\"\\n\")");
                    // ReSharper restore LocalizableElement
                }
                file.Flush();
            }
            return filePath;
        }

        /// <summary>
        ///  Given a list of packages it determines which need to be installed and which are already installed.
        /// </summary>
        /// <param name="packages">Collection of package names to check for</param>
        /// <param name="pathToR">Path to R</param>
        /// <returns>Collection of packages that need to be installed</returns>
        public static ICollection<ToolPackage> WhichPackagesToInstall(ICollection<ToolPackage> packages, string pathToR)
        {
            List<ToolPackage> packagesToInstall = new List<ToolPackage>();
            string pathToScript = WriteCheckForPackagesFile(packages);
            string response = RunRscript(pathToR, pathToScript);
            string[] lines = response.Split('\n');
            foreach (var line in lines.Where(l => !string.IsNullOrEmpty(l)))
            {
                string[] split = line.Split('-');
                if (split.Length > 1 && split[1].Contains(@"FALSE"))
                {
                    string packageName = split[0].Trim();
                    var toInstall = packages.First(packageContainer => Equals(packageContainer.Name, packageName));
                    packagesToInstall.Add(toInstall);
                }
            }
            FileEx.SafeDelete(pathToScript);

            return packagesToInstall;
        }

        /// <summary>
        /// Runs a given R script
        /// </summary>
        private static string RunRscript(string pathToR, string pathToScriptFile)
        {
            string args = String.Format(@"-f {0} --slave", pathToScriptFile);
            ProcessStartInfo startInfo = new ProcessStartInfo(pathToR, args)
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true
                };
            Process p = new Process { StartInfo = startInfo };
            p.Start();
            return p.StandardOutput.ReadToEnd();
        }

        /// <summary>
        /// The main CRAN site. Tool package install scripts download from CRAN mirrors, and
        /// Skyline downloads R itself from here, so reaching it indicates whether an install
        /// can download what it needs.
        /// </summary>
        public const string INTERNET_CHECK_SITE = "cran.r-project.org";

        /// <summary>
        /// How long the connectivity probe waits before reporting failure. Long enough for a slow
        /// proxy to answer and for Windows to report a specific connect failure (about 21 seconds),
        /// but well short of the full HTTP response timeout, which would leave the user waiting minutes.
        /// </summary>
        public static readonly TimeSpan INTERNET_CHECK_TIMEOUT = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Returns true if internet connection is available and can reach CRAN.
        /// Uses a lightweight HEAD request to minimize bandwidth and verify connectivity
        /// to the site R packages are downloaded from.
        /// </summary>
        /// <param name="errorMessage">If returns false, contains a user-friendly error message explaining the issue</param>
        public static bool CheckForInternetConnection(out string errorMessage)
        {
            return CheckForInternetConnection(new Uri(@"https://" + INTERNET_CHECK_SITE), INTERNET_CHECK_TIMEOUT, out errorMessage);
        }

        /// <summary>
        /// Returns true if a HEAD request to <paramref name="uri"/> succeeds within <paramref name="timeout"/>.
        /// </summary>
        /// <param name="uri">The address to probe</param>
        /// <param name="timeout">How long to wait for an answer before giving up</param>
        /// <param name="errorMessage">If returns false, contains a user-friendly error message explaining the issue</param>
        public static bool CheckForInternetConnection(Uri uri, TimeSpan timeout, out string errorMessage)
        {
            errorMessage = null;

            // The client gives up sooner only through its cancellation token
            using var timeoutSource = new CancellationTokenSource(timeout);
            try
            {
                using var httpClient = new HttpClientWithProgress(new SilentProgressMonitor(timeoutSource.Token));
                return httpClient.Head(uri);
            }
            catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
            {
                errorMessage = string.Format(ToolsUIResources.RUtil_CheckForInternetConnection_Timed_out_after__0__seconds_,
                    timeout.TotalSeconds);
                return false;
            }
            catch (Exception ex)
            {
                // HttpClientWithProgress provides detailed error messages (DNS failure, proxy issues, etc.)
                // Preserve this useful information for the user
                errorMessage = ex.Message;
                return false;
            }
        }
    }
}


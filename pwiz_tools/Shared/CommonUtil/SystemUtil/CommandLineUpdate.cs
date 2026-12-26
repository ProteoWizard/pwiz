/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Principal;
using pwiz.Common.CommonResources;

namespace pwiz.Common.SystemUtil
{
    /// <summary>
    /// What a command-line program says and does about a newer published version of itself,
    /// for a copy an installer put where it runs from: the notice after a run, and the
    /// arguments that ask now, turn the notice off, and install the newer version. The run
    /// itself never waits on the network: the notice reports what an earlier run learned and,
    /// when that has grown old, a background thread asks again (see <see cref="UpdateNotice"/>).
    /// The text is the same for every program, which gives its own name and arguments.
    ///
    /// Installing is refused, with the reason and what to do instead, for a copy no installer
    /// put there, for a user who cannot replace the installation's files, and while another
    /// program of the installation runs: the installer would end it to replace its files,
    /// and with it a search that has run for hours.
    /// </summary>
    public class CommandLineUpdate
    {
        private readonly PublishedVersionChecker _checker;

        /// <param name="checker">What is published, the version running and how it was installed.</param>
        /// <param name="recordFolder">A folder the user can write to, where the record is kept.</param>
        /// <param name="commandName">What the user typed to run this program, for telling
        /// them what to type next.</param>
        public CommandLineUpdate(PublishedVersionChecker checker, string recordFolder, string commandName)
        {
            _checker = checker;
            Notice = new UpdateNotice(checker, recordFolder);
            CommandName = commandName;
            CanRunInstaller = true;
            GetRunningPrograms = () => FindProgramsRunningFrom(InstallationFolder);
            RefreshWait = TimeSpan.FromSeconds(2);
        }

        public UpdateNotice Notice { get; }

        /// <summary>
        /// True once one of the commands has answered in this run, which leaves the notice
        /// after the run nothing to add.
        /// </summary>
        public bool HasAnswered { get; set; }

        public string CommandName { get; }

        /// <summary>
        /// The argument that installs the newer version, as the user types it.
        /// </summary>
        public string UpdateArgument { get; set; }

        /// <summary>
        /// The argument that turns the notice off, as the user types it.
        /// </summary>
        public string NoticeOffArgument { get; set; }

        /// <summary>
        /// Whether the installer has to ask Windows for administrator rights: the installation
        /// is for everyone and this run is not elevated. The installer asks by itself, which
        /// starts the installed program again as the user and not as the administrator, so
        /// the user is only told why the prompt appears.
        /// </summary>
        public bool AsksForAdministrator { get; set; }

        /// <summary>
        /// False for a copy that no installer put where it is, such as one unpacked from a
        /// zip file, which is told where the newer one is instead.
        /// </summary>
        public bool CanRunInstaller { get; set; }

        /// <summary>
        /// True for a copy installed to be kept beside other versions, which a newer version
        /// does not replace. Like a copy no installer installed, it is told where the newer
        /// one is: its user chose to install each version, and chooses again how the newer
        /// one is installed.
        /// </summary>
        public bool IsVersionSpecific { get; set; }

        /// <summary>
        /// The name of the published file a copy that cannot run the installer is sent to,
        /// for a version. The installer's when null.
        /// </summary>
        public Func<Version, string> GetDownloadFileName { get; set; }

        /// <summary>
        /// Says that the installer is being downloaded, given the line that names it, and
        /// returns what shows the download's progress the way the program shows the progress
        /// of its other work. Disposed after the download when it can be. When null, the line
        /// is written and the download shows no progress.
        /// </summary>
        public Func<string, IProgressMonitor> BeginDownloadProgress { get; set; }

        /// <summary>
        /// The platform of the zip file such a copy is sent to, as the manifest names it. A
        /// release that lists that file is the better source of its name, since a second
        /// release of one day is published under another name. None when null.
        /// </summary>
        public string DownloadPlatform { get; set; }

        /// <summary>
        /// The folder a version is already installed in, for a product whose versions can be
        /// installed side by side, so that it is not installed, or told of, a second time.
        /// </summary>
        public Func<Version, string> FindInstalledVersion { get; set; }

        /// <summary>
        /// The folder the installer replaces, or null when that is not known.
        /// </summary>
        public string InstallationFolder { get; set; }

        /// <summary>
        /// Names the other running programs whose files the installer would replace.
        /// </summary>
        public Func<IList<string>> GetRunningPrograms { get; set; }

        /// <summary>
        /// How long the notice waits for a check this run started, so that a run too short
        /// for the check to finish still learns something. A check takes a fraction of a
        /// second where the server answers, and is due about once a day.
        /// </summary>
        public TimeSpan RefreshWait { get; set; }

        /// <summary>
        /// Starts a check on a background thread when one is due.
        /// </summary>
        public void RefreshInBackground()
        {
            Notice.RefreshInBackground();
        }

        /// <summary>
        /// Writes a few lines about a newer version that an earlier run learned of, or nothing.
        /// </summary>
        public void WriteNotice(TextWriter writer)
        {
            if (HasAnswered)
                return;
            Notice.WaitForRefresh(RefreshWait);
            var newer = Notice.GetNewerRelease();
            if (newer == null || FindInstalled(newer) != null)
                return;
            writer.WriteLine();
            WriteAvailable(writer, newer);
            writer.WriteLine(MessageResources.CommandLineUpdate_WriteNotice_To_turn_off_this_notice___0_,
                GetCommand(NoticeOffArgument));
        }

        /// <summary>
        /// Asks now what is published and writes the answer. Returns false when the answer
        /// could not be had.
        /// </summary>
        public bool CheckNow(TextWriter writer)
        {
            HasAnswered = true;
            if (!TryGetNewerRelease(writer, out var newer))
                return false;
            if (newer != null)
                WriteAvailable(writer, newer);
            return true;
        }

        /// <summary>
        /// Turns the notice, and the checks behind it, off or on for this user.
        /// </summary>
        public void SetOff(bool off, TextWriter writer)
        {
            HasAnswered = true;
            Notice.IsOff = off;
            writer.WriteLine(off
                ? MessageResources.CommandLineUpdate_SetOff_The_notice_of_a_newer_version_is_off_
                : MessageResources.CommandLineUpdate_SetOff_The_notice_of_a_newer_version_is_on_);
        }

        /// <summary>
        /// Installs the newer version when there is one: downloads its installer, checks that
        /// it is signed by this program's publisher, and starts it. The installer replaces
        /// this program, so the caller ends its run. Returns false when that could not be done.
        /// </summary>
        public bool Update(TextWriter writer)
        {
            HasAnswered = true;
            if (!TryGetNewerRelease(writer, out var newer))
                return false;
            if (newer == null)
                return true;
            var newerVersion = newer.Version;
            string installedFolder = FindInstalled(newer);
            if (installedFolder != null)
            {
                writer.WriteLine(MessageResources.CommandLineUpdate_Update__0___1__is_already_installed_in__2_,
                    _checker.ProductName, newerVersion, installedFolder);
                return true;
            }
            if (IsVersionSpecific)
            {
                writer.WriteLine(MessageResources.CommandLineUpdate_Update_Error__This_copy_of__0__is_a_version_specific_installation__which_cannot_be_updated_to_a_newer_version_in_place__To_install__1__beside_it__download__2_,
                    _checker.ProductName, GetVersionText(newer), GetDownloadUri(newer).AbsoluteUri);
                return false;
            }
            if (!CanRunInstaller)
            {
                writer.WriteLine(MessageResources.CommandLineUpdate_Update_Error__This_copy_of__0__was_not_installed_by_its_installer_and_cannot_upgrade_itself__Download__1_,
                    _checker.ProductName, GetDownloadUri(newer).AbsoluteUri);
                return false;
            }
            var runningPrograms = GetRunningPrograms();
            if (runningPrograms.Count > 0)
            {
                writer.WriteLine(MessageResources.CommandLineUpdate_Update_Error___0__cannot_be_upgraded_while_it_is_running___1___Run_this_command_again_when_it_has_finished_,
                    _checker.ProductName, string.Join(@", ", runningPrograms));
                return false;
            }

            // The checker gives the version's installer the same name: the name the manifest
            // just read has for it
            string installerName = _checker.GetInstallerFileName(newer);
            string downloading = string.Format(MessageResources.CommandLineUpdate_Update_Downloading__0_, installerName);
            IProgressMonitor progressMonitor;
            if (BeginDownloadProgress != null)
                progressMonitor = BeginDownloadProgress(downloading);
            else
            {
                writer.WriteLine(downloading);
                progressMonitor = new SilentProgressMonitor();
            }
            string installerPath;
            try
            {
                installerPath = _checker.DownloadInstaller(progressMonitor, newerVersion);
            }
            catch (Exception x)
            {
                writer.WriteLine(MessageResources.CommandLineUpdate_Update_Error__Failed_to_download__0____1_, installerName, x.Message);
                return false;
            }
            finally
            {
                (progressMonitor as IDisposable)?.Dispose();
            }
            // Held open from before it is checked until it runs, so that the file that runs
            // is the file that was checked: nothing can write to it or replace it meanwhile
            FileStream installerHold;
            try
            {
                installerHold = new FileStream(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch (Exception x)
            {
                writer.WriteLine(MessageResources.CommandLineUpdate_Update_Error__Failed_to_download__0____1_, installerName, x.Message);
                return false;
            }
            string refusal = null;
            using (installerHold)
            {
                if (!_checker.IsPublishedFile(installerPath))
                    refusal = MessageResources.CommandLineUpdate_Update_Error__The_downloaded_installer__0__is_not_the_file_that_was_published_and_was_not_run_;
                else if (!_checker.IsTrustedInstaller(installerPath))
                    refusal = MessageResources.CommandLineUpdate_Update_Error__The_downloaded_installer__0__is_not_signed_by_the_publisher_of_this_program_and_was_not_run_;
                else
                {
                    try
                    {
                        _checker.RunInstaller(installerPath);
                    }
                    catch (Exception x)
                    {
                        writer.WriteLine(MessageResources.CommandLineUpdate_Update_Error__Failed_to_start_the_installer__0____1_, installerName, x.Message);
                        return false;
                    }
                }
            }
            if (refusal != null)
            {
                FileEx.SafeDelete(installerPath, true);
                writer.WriteLine(refusal, installerName);
                return false;
            }
            writer.WriteLine(MessageResources.CommandLineUpdate_Update_Installing__0___1_, _checker.ProductName,
                GetVersionText(newer));
            if (AsksForAdministrator)
                writer.WriteLine(MessageResources.CommandLineUpdate_Update_Windows_asks_for_administrator_rights_to_install_it__because_this_copy_of__0__was_installed_for_all_users_, _checker.ProductName);
            return true;
        }

        /// <summary>
        /// The other processes running a program from the folder or below it, each as its
        /// name and process id. A process that cannot be asked where it runs from, as one of
        /// another user, is not one the installer could end either.
        /// </summary>
        public static IList<string> FindProgramsRunningFrom(string folder)
        {
            var programs = new List<string>();
            if (string.IsNullOrEmpty(folder))
                return programs;
            string prefix = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                            Path.DirectorySeparatorChar;
            int currentId = Environment.ProcessId;
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (process.Id == currentId)
                            continue;
                        string path = process.MainModule?.FileName;
                        if (path != null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            programs.Add(string.Format(@"{0} ({1})", Path.GetFileName(path), process.Id));
                    }
                    catch (Exception)
                    {
                        // Ended meanwhile, or not this user's to look at
                    }
                }
            }
            return programs;
        }

        /// <summary>
        /// Whether this process has administrator rights, which replacing an installation
        /// for all users takes. Never on a system without that kind of installation.
        /// </summary>
        public static bool IsAdministrator()
        {
            return OperatingSystem.IsWindows() && IsWindowsAdministrator();
        }

        [SupportedOSPlatform("windows")]
        private static bool IsWindowsAdministrator()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        /// <summary>
        /// For a program with windows that also runs command lines, in which an installer
        /// started by one would end the program under its user.
        /// </summary>
        public static void WriteNotCommandLine(TextWriter writer)
        {
            writer.WriteLine(MessageResources.CommandLineUpdate_WriteNotCommandLine_Newer_versions_are_checked_for_and_installed_from_the_command_line_only_by_the_command_line_program_);
        }

        /// <summary>
        /// For a command about newer versions beside other arguments: it is refused rather
        /// than run without them, or with them while an installer replaces the program.
        /// The message names what else was found, so that nobody has to guess at it.
        /// </summary>
        public static void WriteNotAlone(TextWriter writer, string argumentText, IEnumerable<string> otherArguments)
        {
            writer.WriteLine(GetNotAloneText(argumentText, otherArguments));
        }

        public static string GetNotAloneText(string argumentText, IEnumerable<string> otherArguments)
        {
            return string.Format(MessageResources.CommandLineUpdate_GetNotAloneText_Error___0__must_be_the_only_argument_on_the_command_line__Also_found___1_, argumentText, string.Join(@" ", otherArguments));
        }

        public static void WriteNotInBatch(TextWriter writer, string argumentText)
        {
            writer.WriteLine(MessageResources.CommandLineUpdate_WriteNotInBatch_Error___0__cannot_be_used_in_a_file_of_batch_commands_, argumentText);
        }

        public static void WriteNotInstalled(TextWriter writer)
        {
            writer.WriteLine(MessageResources.CommandLineUpdate_WriteNotInstalled_Updates_are_available_only_for_an_installed_copy__This_copy_was_not_installed_by_an_installer_);
        }

        /// <summary>
        /// Asks what is published. False when that failed, which has been written; otherwise
        /// the newer release, or null when this is the latest, which has been written too.
        /// </summary>
        private bool TryGetNewerRelease(TextWriter writer, out PublishedRelease newer)
        {
            newer = null;
            PublishedRelease published;
            try
            {
                published = Notice.RefreshRelease();
            }
            catch (Exception x)
            {
                string notPublished = _checker.GetNotPublishedText(x);
                if (notPublished != null)
                    writer.WriteLine(MessageResources.CommandLineUpdate_TryGetNewerRelease_Error___0_, notPublished);
                else
                {
                    writer.WriteLine(MessageResources.CommandLineUpdate_TryGetNewerVersion_Error__Failed_to_check_for_a_newer_version_of__0____1_,
                        _checker.ProductName, x.Message);
                }
                return false;
            }

            if (_checker.IsNewer(published))
                newer = published;
            else
                writer.WriteLine(MessageResources.CommandLineUpdate_TryGetNewerVersion__0___1__is_the_latest_version_,
                    _checker.ProductName, _checker.CurrentVersion);
            return true;
        }

        private void WriteAvailable(TextWriter writer, PublishedRelease newer)
        {
            writer.WriteLine(MessageResources.CommandLineUpdate_WriteAvailable__0___1__is_available_, _checker.ProductName,
                GetVersionText(newer));
            // A copy that cannot upgrade itself is told where the newer one is
            writer.WriteLine(MessageResources.CommandLineUpdate_WriteAvailable_To_upgrade_from__0____1_,
                PublishedRelease.GetVersionText(_checker.CurrentVersion, _checker.CurrentCommit, IsSameVersion(newer)),
                CanRunInstaller && !IsVersionSpecific ? GetCommand(UpdateArgument) : GetDownloadUri(newer).AbsoluteUri);
        }

        /// <summary>
        /// Whether the release is a later commit of the version that is running, which then
        /// takes the commit to tell from it.
        /// </summary>
        private bool IsSameVersion(PublishedRelease newer)
        {
            return Equals(newer.Version, _checker.CurrentVersion);
        }

        private string GetVersionText(PublishedRelease newer)
        {
            return PublishedRelease.GetVersionText(newer.Version, newer.Commit, IsSameVersion(newer));
        }

        /// <summary>
        /// Where the release is installed beside this one, or null. A later commit of the
        /// running version is not: what is installed under that version is this copy.
        /// </summary>
        private string FindInstalled(PublishedRelease newer)
        {
            return IsSameVersion(newer) ? null : FindInstalledVersion?.Invoke(newer.Version);
        }

        private Uri GetDownloadUri(PublishedRelease newer)
        {
            // A version-specific installation is installed beside by the installer
            if (IsVersionSpecific)
                return _checker.GetPublishedUri(_checker.GetInstallerFileName(newer));
            string fileName = DownloadPlatform == null
                ? null
                : newer.GetFileName(PublishedFile.KIND_ZIP, DownloadPlatform, _checker.NoNetRuntime);
            return _checker.GetPublishedUri(fileName ?? GetDownloadFileName?.Invoke(newer.Version) ??
                                            _checker.GetInstallerFileName(newer));
        }

        private string GetCommand(string argument)
        {
            return CommandName + @" " + argument;
        }
    }
}

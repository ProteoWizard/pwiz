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
using System.IO;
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
            CanReplaceInstallation = true;
        }

        public UpdateNotice Notice { get; }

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
        /// Whether this user can replace the files of the installation: its owner, or an
        /// elevated administrator for one installed for everyone. Anyone else is told so,
        /// and where the installer is.
        /// </summary>
        public bool CanReplaceInstallation { get; set; }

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
            var newerVersion = Notice.GetNewerVersion();
            if (newerVersion == null)
                return;
            writer.WriteLine();
            WriteAvailable(writer, newerVersion);
            writer.WriteLine(MessageResources.CommandLineUpdate_WriteNotice_To_turn_off_this_notice___0_,
                GetCommand(NoticeOffArgument));
        }

        /// <summary>
        /// Asks now what is published and writes the answer. Returns false when the answer
        /// could not be had.
        /// </summary>
        public bool CheckNow(TextWriter writer)
        {
            if (!TryGetNewerVersion(writer, out var newerVersion))
                return false;
            if (newerVersion != null)
                WriteAvailable(writer, newerVersion);
            return true;
        }

        /// <summary>
        /// Turns the notice, and the checks behind it, off or on for this user.
        /// </summary>
        public void SetOff(bool off, TextWriter writer)
        {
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
            if (!TryGetNewerVersion(writer, out var newerVersion))
                return false;
            if (newerVersion == null)
                return true;
            if (!CanReplaceInstallation)
            {
                writer.WriteLine(MessageResources.CommandLineUpdate_Update_Error__This_copy_of__0__was_installed_for_all_users__To_upgrade_it__run_this_command_as_an_administrator__or_download__1_,
                    _checker.ProductName, _checker.GetInstallerUri(newerVersion).AbsoluteUri);
                return false;
            }

            string installerName = _checker.GetInstallerFileName(newerVersion);
            writer.WriteLine(MessageResources.CommandLineUpdate_Update_Downloading__0_, installerName);
            string installerPath;
            try
            {
                installerPath = _checker.DownloadInstaller(new SilentProgressMonitor(), newerVersion);
            }
            catch (Exception x)
            {
                writer.WriteLine(MessageResources.CommandLineUpdate_Update_Error__Failed_to_download__0____1_, installerName, x.Message);
                return false;
            }
            if (!_checker.IsTrustedInstaller(installerPath))
            {
                FileEx.SafeDelete(installerPath, true);
                writer.WriteLine(MessageResources.CommandLineUpdate_Update_Error__The_downloaded_installer__0__is_not_signed_by_the_publisher_of_this_program_and_was_not_run_,
                    installerName);
                return false;
            }
            _checker.RunInstaller(installerPath);
            writer.WriteLine(MessageResources.CommandLineUpdate_Update_Installing__0___1_, _checker.ProductName, newerVersion);
            return true;
        }

        public static void WriteNotInstalled(TextWriter writer)
        {
            writer.WriteLine(MessageResources.CommandLineUpdate_WriteNotInstalled_Newer_versions_are_checked_for_only_by_a_copy_that_an_installer_installed_);
        }

        /// <summary>
        /// Asks what is published. False when that failed, which has been written; otherwise
        /// the newer version, or null when this is the latest, which has been written too.
        /// </summary>
        private bool TryGetNewerVersion(TextWriter writer, out Version newerVersion)
        {
            newerVersion = null;
            Version published;
            try
            {
                published = Notice.Refresh();
            }
            catch (Exception x)
            {
                writer.WriteLine(MessageResources.CommandLineUpdate_TryGetNewerVersion_Error__Failed_to_check_for_a_newer_version_of__0____1_,
                    _checker.ProductName, x.Message);
                return false;
            }

            var current = _checker.CurrentVersion;
            if (current == null || published.CompareTo(current) > 0)
                newerVersion = published;
            else
                writer.WriteLine(MessageResources.CommandLineUpdate_TryGetNewerVersion__0___1__is_the_latest_version_, _checker.ProductName, current);
            return true;
        }

        private void WriteAvailable(TextWriter writer, Version newerVersion)
        {
            writer.WriteLine(MessageResources.CommandLineUpdate_WriteAvailable__0___1__is_available_, _checker.ProductName, newerVersion);
            writer.WriteLine(MessageResources.CommandLineUpdate_WriteAvailable_To_upgrade_from__0____1_,
                _checker.CurrentVersion, GetCommand(UpdateArgument));
        }

        private string GetCommand(string argument)
        {
            return CommandName + @" " + argument;
        }
    }
}

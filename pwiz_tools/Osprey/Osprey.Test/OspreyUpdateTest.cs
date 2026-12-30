/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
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
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.CommonResources;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// What Osprey says and does about a newer published version: <c>--check-for-updates</c>,
    /// <c>--update</c>, <c>--update-notice</c> and the notice after a run, for a copy unpacked
    /// from a zip file and for one an installer installed, with nothing downloaded or run.
    /// </summary>
    [TestClass]
    public class OspreyUpdateTest
    {
        private const string INSTALL_URL = "https://osprey.example.org/installers/";
        private static readonly Version CURRENT_VERSION = new Version(26, 1, 1, 100);
        private static readonly Version NEWER_VERSION = new Version(26, 1, 1, 200);
        private const string FIRST_COMMIT = "1a2b3c4d5e6f708192a3b4c5d6e7f8091a2b3c4d";
        private const string SECOND_COMMIT = "9f8e7d6c5b4a39281706f5e4d3c2b1a09f8e7d6c";
        private const long INSTALLER_SIZE = 125418472;
        private const string UNLISTED_COMMIT = "0123456789abcdef0123456789abcdef01234567";
        private const string PLATFORM_LINUX = "linux-x64";
        private const string PLATFORM_WINDOWS = "win-x64";

        public TestContext TestContext { get; set; }

        [TestMethod]
        public void TestUpdateArguments()
        {
            // Each is a command of its own: no input, library or output beside it
            Assert.IsNull(OspreyCommandArgs.ParseArgs(ArgTokens.Split(OspreyCommandArgs.ARG_FASTA + @"p.fasta")).UpdateCommand);
            Assert.AreEqual(OspreyUpdateCommand.check, ParseCommand(OspreyCommandArgs.ARG_CHECK_FOR_UPDATES.ArgumentText));
            Assert.AreEqual(OspreyUpdateCommand.install, ParseCommand(OspreyCommandArgs.ARG_UPDATE.ArgumentText));
            Assert.AreEqual(OspreyUpdateCommand.notice_off, ParseCommand(OspreyCommandArgs.ARG_UPDATE_NOTICE + OspreyArgNames.VALUE_OFF));
            Assert.AreEqual(OspreyUpdateCommand.notice_on, ParseCommand(OspreyArgNames.Text(OspreyArgNames.UPDATE_NOTICE, @"ON")));
            Run(Program.EXIT_CODE_FAILURE_TO_START, OspreyArgNames.Text(OspreyArgNames.UPDATE_NOTICE, @"maybe"));

            // A version-specific installation is registered under a key that carries its version
            var standard = new UninstallRegistry.Entry { KeyName = @"{8C03D3FA-EA86-4678-B6C4-E356E7EF1D68}_is1" };
            var versioned = new UninstallRegistry.Entry { KeyName = @"{8C03D3FA-EA86-4678-B6C4-E356E7EF1D68}_" + CURRENT_VERSION + @"_is1" };
            Assert.IsFalse(OspreyUpdate.IsVersionSpecific(standard, CURRENT_VERSION));
            Assert.IsTrue(OspreyUpdate.IsVersionSpecific(versioned, CURRENT_VERSION));
            Assert.IsFalse(OspreyUpdate.IsVersionSpecific(versioned, NEWER_VERSION));
            Assert.IsFalse(OspreyUpdate.IsVersionSpecific(new UninstallRegistry.Entry(), CURRENT_VERSION));
        }

        [TestMethod]
        public void TestUpdateCommands()
        {
            string folder = Path.Combine(TestContext.TestRunDirectory ?? Path.GetTempPath(), @"OspreyUpdate_" + Guid.NewGuid().ToString(@"N"));
            var currentBefore = OspreyUpdate.Current;
            try
            {
                var checker = new TestChecker(folder) { Published = CURRENT_VERSION };
                var update = OspreyUpdate.Create(checker, folder);
                update.RefreshWait = TimeSpan.FromMinutes(1);
                update.GetRunningPrograms = () => checker.RunningPrograms;
                update.GetDownloadFileName = published => OspreyUpdate.PRODUCT_NAME + @"-" + published + @"-linux-x64.zip";
                OspreyUpdate.Current = update;
                string checkArgument = OspreyCommandArgs.ARG_CHECK_FOR_UPDATES.ArgumentText;
                string updateArgument = OspreyCommandArgs.ARG_UPDATE.ArgumentText;
                string offArgument = OspreyCommandArgs.ARG_UPDATE_NOTICE + OspreyArgNames.VALUE_OFF;
                string onArgument = OspreyCommandArgs.ARG_UPDATE_NOTICE + OspreyArgNames.VALUE_ON;

                // No answer: an error that names the product, and no notice from it
                checker.Published = null;
                string failed = string.Format(MessageResources.CommandLineUpdate_TryGetNewerVersion_Error__Failed_to_check_for_a_newer_version_of__0____1_,
                    OspreyUpdate.PRODUCT_NAME, string.Empty);
                StringAssert.Contains(Run(Program.EXIT_CODE_RAN_WITH_ERRORS, checkArgument), failed);
                StringAssert.Contains(Run(Program.EXIT_CODE_RAN_WITH_ERRORS, updateArgument), failed);
                Assert.AreEqual(string.Empty, GetNotice(update));

                // The latest version says so, and has nothing to install
                checker.Published = CURRENT_VERSION;
                string latest = string.Format(MessageResources.CommandLineUpdate_TryGetNewerVersion__0___1__is_the_latest_version_,
                    OspreyUpdate.PRODUCT_NAME, CURRENT_VERSION);
                StringAssert.Contains(Run(Program.EXIT_CODE_SUCCESS, checkArgument), latest);
                StringAssert.Contains(Run(Program.EXIT_CODE_SUCCESS, updateArgument), latest);
                Assert.AreEqual(string.Empty, GetNotice(update));

                // A copy unpacked from a zip file is told where the newer zip file is
                checker.Published = NEWER_VERSION;
                update.CanRunInstaller = false;
                string available = string.Format(MessageResources.CommandLineUpdate_WriteAvailable__0___1__is_available_,
                    OspreyUpdate.PRODUCT_NAME, NEWER_VERSION);
                string zipUrl = INSTALL_URL + update.GetDownloadFileName(NEWER_VERSION);
                string output = Run(Program.EXIT_CODE_SUCCESS, checkArgument);
                StringAssert.Contains(output, available);
                StringAssert.Contains(output, string.Format(MessageResources.CommandLineUpdate_WriteAvailable_To_upgrade_from__0____1_,
                    CURRENT_VERSION, zipUrl));
                StringAssert.Contains(Run(Program.EXIT_CODE_RAN_WITH_ERRORS, updateArgument), string.Format(
                    MessageResources.CommandLineUpdate_Update_Error__This_copy_of__0__was_not_installed_by_its_installer_and_cannot_upgrade_itself__Download__1_,
                    OspreyUpdate.PRODUCT_NAME, zipUrl));
                Assert.IsNull(checker.InstallerDownloaded);

                // A test build looks among the test releases, and OSPREY_INSTALL_URL moves either kind
                Assert.AreEqual(OspreyUpdate.INSTALL_URL, OspreyUpdate.GetInstallUrl(null, false));
                Assert.AreEqual(OspreyUpdate.INSTALL_URL + OspreyUpdate.TEST_FOLDER, OspreyUpdate.GetInstallUrl(string.Empty, true));
                Assert.AreEqual(INSTALL_URL, OspreyUpdate.GetInstallUrl(INSTALL_URL, false));
                Assert.AreEqual(INSTALL_URL, OspreyUpdate.GetInstallUrl(INSTALL_URL, true));

                // A copy without its own .NET runtime is sent to the zip file without one
                var withRuntimeName = update.GetDownloadFileName;
                checker.NoNetRuntime = true;
                update.GetDownloadFileName = published => OspreyUpdate.GetZipFileName(published, PLATFORM_WINDOWS, checker.NoNetRuntime);
                string smallZipUrl = INSTALL_URL + OspreyUpdate.PRODUCT_NAME + PublishedVersionChecker.NO_NET_RUNTIME_INFIX +
                                     @"-" + NEWER_VERSION + @"-" + PLATFORM_WINDOWS + @".zip";
                StringAssert.Contains(Run(Program.EXIT_CODE_SUCCESS, checkArgument), smallZipUrl);
                checker.NoNetRuntime = false;
                Assert.AreEqual(OspreyUpdate.PRODUCT_NAME + @"-" + NEWER_VERSION + @"-" + PLATFORM_WINDOWS + @".zip",
                    update.GetDownloadFileName(NEWER_VERSION));
                update.GetDownloadFileName = withRuntimeName;

                // An installed copy is told what to type, and how to stop being told
                update.CanRunInstaller = true;
                string upgradeCommand = string.Format(MessageResources.CommandLineUpdate_WriteAvailable_To_upgrade_from__0____1_,
                    CURRENT_VERSION, OspreyUpdate.PRODUCT_NAME + @" " + updateArgument);
                StringAssert.Contains(Run(Program.EXIT_CODE_SUCCESS, checkArgument), upgradeCommand);
                // The answer leaves the notice after the same run nothing to add
                var sameRun = new StringWriter();
                update.WriteNotice(sameRun);
                Assert.AreEqual(string.Empty, sameRun.ToString());
                string notice = GetNotice(update);
                StringAssert.Contains(notice, available);
                StringAssert.Contains(notice, upgradeCommand);
                StringAssert.Contains(notice, string.Format(MessageResources.CommandLineUpdate_WriteNotice_To_turn_off_this_notice___0_,
                    OspreyUpdate.PRODUCT_NAME + @" " + offArgument));
                StringAssert.Contains(Run(Program.EXIT_CODE_SUCCESS, offArgument), MessageResources.CommandLineUpdate_SetOff_The_notice_of_a_newer_version_is_off_);
                Assert.AreEqual(string.Empty, GetNotice(update));
                Assert.IsNull(update.Notice.RefreshInBackground());
                // Asking still answers with the notice off
                StringAssert.Contains(Run(Program.EXIT_CODE_SUCCESS, checkArgument), available);
                StringAssert.Contains(Run(Program.EXIT_CODE_SUCCESS, onArgument), MessageResources.CommandLineUpdate_SetOff_The_notice_of_a_newer_version_is_on_);
                Assert.AreEqual(notice, GetNotice(update));

                // Not while another Osprey runs from the installation: the installer would end it
                checker.RunningPrograms.Add(@"Osprey.exe (1234)");
                StringAssert.Contains(Run(Program.EXIT_CODE_RAN_WITH_ERRORS, updateArgument), string.Format(
                    MessageResources.CommandLineUpdate_Update_Error___0__cannot_be_upgraded_while_it_is_running___1___Run_this_command_again_when_it_has_finished_,
                    OspreyUpdate.PRODUCT_NAME, checker.RunningPrograms[0]));
                Assert.IsNull(checker.InstallerDownloaded);
                checker.RunningPrograms.Clear();

                // Not a download that is not the file the manifest lists, whoever signed it
                string installerName = checker.GetInstallerFileName(NEWER_VERSION);
                checker.PublishedSha256 = new string('0', 64);
                StringAssert.Contains(Run(Program.EXIT_CODE_RAN_WITH_ERRORS, updateArgument), string.Format(
                    MessageResources.CommandLineUpdate_Update_Error__The_downloaded_installer__0__is_not_the_file_that_was_published_and_was_not_run_,
                    installerName));
                Assert.AreEqual(NEWER_VERSION, checker.InstallerDownloaded);
                Assert.IsFalse(File.Exists(Path.Combine(folder, installerName)));
                Assert.IsNull(checker.InstallerRun);

                // Nor one that another publisher signed
                checker.PublishedSha256 = checker.InstallerSha256;
                checker.Trusted = false;
                StringAssert.Contains(Run(Program.EXIT_CODE_RAN_WITH_ERRORS, updateArgument), string.Format(
                    MessageResources.CommandLineUpdate_Update_Error__The_downloaded_installer__0__is_not_signed_by_the_publisher_of_this_program_and_was_not_run_,
                    installerName));
                Assert.IsFalse(File.Exists(Path.Combine(folder, installerName)));
                Assert.IsNull(checker.InstallerRun);

                // The published installer of this publisher is run, the way this copy was installed
                checker.Trusted = true;
                output = Run(Program.EXIT_CODE_SUCCESS, updateArgument);
                StringAssert.Contains(output, string.Format(MessageResources.CommandLineUpdate_Update_Downloading__0_, installerName));
                StringAssert.Contains(output, string.Format(MessageResources.CommandLineUpdate_Update_Installing__0___1_,
                    OspreyUpdate.PRODUCT_NAME, NEWER_VERSION));
                Assert.AreEqual(Path.Combine(folder, installerName), checker.InstallerRun);
                string asksText = string.Format(MessageResources.CommandLineUpdate_Update_Windows_asks_for_administrator_rights_to_install_it__because_this_copy_of__0__was_installed_for_all_users_, OspreyUpdate.PRODUCT_NAME);
                Assert.IsFalse(output.Contains(asksText));

                // An installation for all users is upgraded too, and the user is told why
                // Windows asks for administrator rights
                update.AsksForAdministrator = true;
                StringAssert.Contains(Run(Program.EXIT_CODE_SUCCESS, updateArgument), asksText);
                update.AsksForAdministrator = false;

                // Beside other arguments a command is refused rather than run without them,
                // and the message names what else it found
                StringAssert.Contains(RunArguments(Program.EXIT_CODE_FAILURE_TO_START, updateArgument, OspreyCommandArgs.ARG_NO_PREFILTER.ArgumentText),
                    CommandLineUpdate.GetNotAloneText(updateArgument, new[] { OspreyCommandArgs.ARG_NO_PREFILTER.ArgumentText }));

                // A version-specific installation is not replaced: it is told where the newer
                // installer is, by the notice and when asked to upgrade, and nothing is run
                update.IsVersionSpecific = true;
                checker.InstallerRun = null;
                StringAssert.Contains(GetNotice(update), INSTALL_URL + installerName);
                Assert.IsFalse(GetNotice(update).Contains(upgradeCommand));
                StringAssert.Contains(Run(Program.EXIT_CODE_RAN_WITH_ERRORS, updateArgument), string.Format(
                    MessageResources.CommandLineUpdate_Update_Error__This_copy_of__0__is_a_version_specific_installation__which_cannot_be_updated_to_a_newer_version_in_place__To_install__1__beside_it__download__2_,
                    OspreyUpdate.PRODUCT_NAME, NEWER_VERSION, INSTALL_URL + installerName));
                Assert.IsNull(checker.InstallerRun);
                update.IsVersionSpecific = false;

                // A version already installed beside this one is neither installed again nor told of
                string besideFolder = Path.Combine(folder, @"beside");
                update.FindInstalledVersion = published => besideFolder;
                StringAssert.Contains(Run(Program.EXIT_CODE_SUCCESS, updateArgument), string.Format(
                    MessageResources.CommandLineUpdate_Update__0___1__is_already_installed_in__2_,
                    OspreyUpdate.PRODUCT_NAME, NEWER_VERSION, besideFolder));
                Assert.AreEqual(string.Empty, GetNotice(update));
                update.FindInstalledVersion = null;

                // Once it is the version running, there is nothing more to say
                checker.CurrentVersion = NEWER_VERSION;
                Assert.AreEqual(string.Empty, GetNotice(update));

                // A run too short for its check to finish still learns of a newer version:
                // the notice gives the check it started a moment
                checker.CurrentVersion = CURRENT_VERSION;
                File.Delete(update.Notice.RecordPath);
                Assert.AreEqual(string.Empty, GetNotice(update));
                Assert.IsNotNull(update.Notice.RefreshInBackground());
                Assert.AreEqual(notice, GetNotice(update));
                // And then nothing asks again until the answer has grown old
                Assert.IsNull(update.Notice.RefreshInBackground());

                VerifySecondReleaseOfDay(checker, update, folder);
            }
            finally
            {
                OspreyUpdate.Current = currentBefore;
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
        }

        /// <summary>
        /// A second release of one day has the version of the first and another commit. It is
        /// newer only for a copy built from a commit the manifest lists as one it took the
        /// place of, and its files are the ones the manifest names for it.
        /// </summary>
        private static void VerifySecondReleaseOfDay(TestChecker checker, CommandLineUpdate update, string folder)
        {
            string checkArgument = OspreyCommandArgs.ARG_CHECK_FOR_UPDATES.ArgumentText;
            string updateArgument = OspreyCommandArgs.ARG_UPDATE.ArgumentText;
            string firstShort = FIRST_COMMIT.Substring(0, PublishedRelease.SHORT_COMMIT_LENGTH);
            string secondShort = SECOND_COMMIT.Substring(0, PublishedRelease.SHORT_COMMIT_LENGTH);
            string firstInstaller = checker.GetInstallerFileName(new PublishedRelease(NEWER_VERSION));
            string secondInstaller = OspreyUpdate.PRODUCT_NAME + @"-Setup-" + NEWER_VERSION + @"-" + secondShort + @".exe";
            string secondZip = OspreyUpdate.PRODUCT_NAME + @"-" + NEWER_VERSION + @"-" + secondShort + @"-" + PLATFORM_LINUX + @".zip";
            checker.ManifestText = string.Format(
                @"{{ ""format"": 1, ""product"": ""{0}"", ""version"": ""{1}"", ""commit"": ""{2}"", ""releases"": [ " +
                @"{{ ""version"": ""{1}"", ""commit"": ""{2}"", ""files"": [ " +
                @"{{ ""name"": ""{4}"", ""kind"": ""installer"", ""platform"": ""win-x64"", ""size"": {9}, ""sha256"": ""{7}"" }}, " +
                @"{{ ""name"": ""{5}"", ""kind"": ""zip"", ""platform"": ""{8}"" }} ] }}, " +
                @"{{ ""version"": ""{1}"", ""commit"": ""{3}"", ""files"": [ " +
                @"{{ ""name"": ""{6}"", ""kind"": ""installer"", ""platform"": ""win-x64"" }} ] }} ] }}",
                OspreyUpdate.PRODUCT_NAME, NEWER_VERSION, SECOND_COMMIT, FIRST_COMMIT, secondInstaller, secondZip,
                firstInstaller, checker.InstallerSha256, PLATFORM_LINUX, INSTALLER_SIZE);
            checker.CurrentVersion = NEWER_VERSION;
            string latest = string.Format(MessageResources.CommandLineUpdate_TryGetNewerVersion__0___1__is_the_latest_version_,
                OspreyUpdate.PRODUCT_NAME, NEWER_VERSION);

            // Not for the second release itself, a copy that does not know its commit, or one
            // the manifest does not list, such as a build of a developer
            foreach (string commit in new[] { SECOND_COMMIT, secondShort, null, string.Empty, UNLISTED_COMMIT })
            {
                checker.CurrentCommit = commit;
                StringAssert.Contains(Run(Program.EXIT_CODE_SUCCESS, checkArgument), latest);
                Assert.AreEqual(string.Empty, GetNotice(update));
            }

            // The first release is told of the second, with the commits to tell them apart
            checker.CurrentCommit = firstShort;
            string available = string.Format(MessageResources.CommandLineUpdate_WriteAvailable__0___1__is_available_,
                OspreyUpdate.PRODUCT_NAME, NEWER_VERSION + @"-" + secondShort);
            string output = Run(Program.EXIT_CODE_SUCCESS, checkArgument);
            StringAssert.Contains(output, available);
            // The size the manifest gives a file is what its download's progress is a share of
            Assert.AreEqual(INSTALLER_SIZE, checker.LastManifest.GetSize(secondInstaller));
            Assert.IsNull(checker.LastManifest.GetSize(secondZip));
            StringAssert.Contains(output, string.Format(MessageResources.CommandLineUpdate_WriteAvailable_To_upgrade_from__0____1_,
                NEWER_VERSION + @"-" + firstShort, OspreyUpdate.PRODUCT_NAME + @" " + updateArgument));

            // A copy unpacked from a zip file is sent to the second release's zip file, also
            // by a later run that has only the record to go by
            update.CanRunInstaller = false;
            update.DownloadPlatform = PLATFORM_LINUX;
            checker.ManifestText = null;
            checker.Published = null;
            StringAssert.Contains(GetNotice(update), INSTALL_URL + secondZip);
            update.CanRunInstaller = true;

            // The installer that is run is the second release's, though a copy of this
            // version is what is installed
            checker.Published = NEWER_VERSION;
            checker.ManifestText = checker.LastManifestText;
            update.FindInstalledVersion = published => folder;
            output = Run(Program.EXIT_CODE_SUCCESS, updateArgument);
            StringAssert.Contains(output, string.Format(MessageResources.CommandLineUpdate_Update_Downloading__0_, secondInstaller));
            Assert.AreEqual(Path.Combine(folder, secondInstaller), checker.InstallerRun);
            update.FindInstalledVersion = null;

            // An older version is told of the current release as of any newer version
            checker.CurrentVersion = CURRENT_VERSION;
            StringAssert.Contains(Run(Program.EXIT_CODE_SUCCESS, checkArgument), string.Format(
                MessageResources.CommandLineUpdate_WriteAvailable__0___1__is_available_, OspreyUpdate.PRODUCT_NAME, NEWER_VERSION) + Environment.NewLine);
        }

        private static OspreyUpdateCommand? ParseCommand(string argument)
        {
            return OspreyCommandArgs.ParseArgs(ArgTokens.Split(argument)).UpdateCommand;
        }

        private static string Run(int expectedExitCode, string argument)
        {
            return RunArguments(expectedExitCode, ArgTokens.Split(argument));
        }

        private static string RunArguments(int expectedExitCode, params string[] arguments)
        {
            int exitCode = InProcessOsprey.Run(arguments, out string output);
            Assert.AreEqual(expectedExitCode, exitCode, output);
            return output;
        }

        /// <summary>
        /// The notice after a later run than the one a command answered in.
        /// </summary>
        private static string GetNotice(CommandLineUpdate update)
        {
            update.HasAnswered = false;
            var writer = new StringWriter();
            update.WriteNotice(writer);
            return writer.ToString();
        }

        /// <summary>
        /// Publishes what the test says, downloads a file of its own making and runs nothing.
        /// </summary>
        private class TestChecker : PublishedVersionChecker
        {
            private static readonly byte[] INSTALLER_BYTES = { 1, 2, 3 };
            private readonly string _folder;

            public TestChecker(string folder)
                : base(OspreyUpdate.PRODUCT_NAME, INSTALL_URL, CURRENT_VERSION)
            {
                _folder = folder;
                Trusted = true;
                RunningPrograms = new List<string>();
            }

            /// <summary>
            /// The version the manifest names, or null for a server that does not answer.
            /// </summary>
            public Version Published { get; set; }
            /// <summary>
            /// The hash the manifest lists for the newer installer, or null for none.
            /// </summary>
            public string PublishedSha256 { get; set; }
            /// <summary>
            /// The whole manifest, for a test that says more than a version in it.
            /// </summary>
            public string ManifestText { get; set; }
            public string LastManifestText { get; private set; }
            public bool Trusted { get; set; }
            public List<string> RunningPrograms { get; }
            public Version InstallerDownloaded { get; private set; }
            public string InstallerRun { get; set; }

            public string InstallerSha256
            {
                get { return Convert.ToHexString(SHA256.HashData(INSTALLER_BYTES)); }
            }

            protected override string DownloadManifestText()
            {
                if (ManifestText != null)
                    return LastManifestText = ManifestText;
                if (Published == null)
                    throw new IOException(string.Empty);
                string files = PublishedSha256 == null
                    ? string.Empty
                    : string.Format(@"{{ ""name"": ""{0}"", ""kind"": ""installer"", ""sha256"": ""{1}"" }}",
                        GetInstallerFileName(Published), PublishedSha256);
                return string.Format(@"{{ ""format"": 1, ""product"": ""{0}"", ""version"": ""{1}"", " +
                                     @"""releases"": [ {{ ""version"": ""{1}"", ""files"": [ {2} ] }} ] }}",
                    ProductName, Published, files);
            }

            public override string DownloadInstaller(IProgressMonitor progressMonitor, Version version)
            {
                InstallerDownloaded = version;
                Directory.CreateDirectory(_folder);
                string path = Path.Combine(_folder, GetInstallerFileName(version));
                File.WriteAllBytes(path, INSTALLER_BYTES);
                return path;
            }

            public override bool IsTrustedInstaller(string installerPath)
            {
                return Trusted;
            }

            public override void RunInstaller(string installerPath)
            {
                InstallerRun = installerPath;
            }
        }
    }
}

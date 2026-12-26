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
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.CommonResources;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Tests for <see cref="UpdateNotice"/>, which lets a command-line run report a newer
    /// published version from a record it keeps, without waiting on the network.
    /// </summary>
    [TestClass]
    public class UpdateNoticeTest : AbstractUnitTestEx
    {
        private const string INSTALL_URL = "https://skyline.example.org/software/";
        private const string PRODUCT_NAME = "Notice Test";
        private static readonly Version CURRENT_VERSION = new Version(3, 6, 1, 10171);
        private static readonly Version NEWER_VERSION = new Version(3, 6, 1, 10172);
        private static readonly Version NEWEST_VERSION = new Version(3, 7, 0, 10173);
        private const string FIRST_COMMIT = "1a2b3c4d5e6f708192a3b4c5d6e7f8091a2b3c4d";
        private const string SECOND_COMMIT = "9f8e7d6c5b4a39281706f5e4d3c2b1a09f8e7d6c";
        private const string UNLISTED_COMMIT = "0123456789abcdef0123456789abcdef01234567";

        private PublishedVersionChecker _checker;
        private DateTime _now;

        [TestMethod]
        public void TestUpdateNotice()
        {
            _checker = new PublishedVersionChecker(PRODUCT_NAME, INSTALL_URL, CURRENT_VERSION);
            _now = new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc);
            var folder = Path.Combine(TestContext.GetTestResultsPath(), @"UpdateNotice");
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            // The folder is not there yet: the first check makes it
            var notice = new UpdateNotice(_checker, folder) { UtcNow = () => _now };

            VerifyRecord(notice, null, true);

            // A check that cannot reach the manifest fails quietly in the background, and is
            // recorded as tried, so the runs that follow do not each try again
            using (HttpClientTestHelper.SimulateHttp404())
            {
                var thread = notice.RefreshInBackground();
                Assert.IsNotNull(thread);
                Assert.IsTrue(thread.IsBackground);
                thread.Join();
                Assert.IsTrue(File.Exists(notice.RecordPath));
                VerifyRecord(notice, null, false);
                Assert.IsNull(notice.RefreshInBackground());
                AssertEx.ThrowsException<Exception>(() => notice.Refresh());
                VerifyRecord(notice, null, false);
                // With no answer yet, it is tried again sooner than an answer is asked for again
                Assert.IsTrue(notice.RetryInterval < notice.CheckInterval);
                _now += notice.RetryInterval - TimeSpan.FromMinutes(1);
                VerifyRecord(notice, null, false);
                _now += TimeSpan.FromMinutes(1);
                VerifyRecord(notice, null, true);
            }

            // Nothing newer is published: recorded, but nothing to report
            using (Publish(CURRENT_VERSION))
            {
                notice.RefreshInBackground().Join();
            }
            VerifyRecord(notice, null, false);
            Assert.IsNull(notice.RefreshInBackground());

            // A newer version is published, and found only once the record has grown old
            using (Publish(NEWER_VERSION))
            {
                _now += notice.CheckInterval - TimeSpan.FromMinutes(1);
                Assert.IsNull(notice.RefreshInBackground());
                VerifyRecord(notice, null, false);
                _now += TimeSpan.FromMinutes(1);
                // A run that ends at once gives the check it started a moment to finish
                Assert.IsNotNull(notice.RefreshInBackground());
                notice.WaitForRefresh(TimeSpan.FromMinutes(1));
            }
            // Reported from the record, with nothing published to ask
            using (HttpClientTestHelper.SimulateHttp404())
            {
                VerifyRecord(notice, NEWER_VERSION, false);
                // Another process of the same user reads the same record
                VerifyRecord(new UpdateNotice(_checker, folder) { UtcNow = () => _now }, NEWER_VERSION, false);
                // Another product keeps its own record in the same folder
                var otherChecker = new PublishedVersionChecker(PRODUCT_NAME + @"-daily", INSTALL_URL, CURRENT_VERSION);
                var otherNotice = new UpdateNotice(otherChecker, folder) { UtcNow = () => _now };
                Assert.AreNotEqual(notice.RecordPath, otherNotice.RecordPath);
                VerifyRecord(otherNotice, null, true);

                // A check that fails keeps the version already known, and waits like any other
                _now += notice.CheckInterval;
                VerifyRecord(notice, NEWER_VERSION, true);
                AssertEx.ThrowsException<Exception>(() => notice.Refresh());
                VerifyRecord(notice, NEWER_VERSION, false);
                _now += notice.RetryInterval;
                VerifyRecord(notice, NEWER_VERSION, true);
                AssertEx.ThrowsException<Exception>(() => notice.Refresh());
                VerifyRecord(notice, NEWER_VERSION, false);
            }

            // Any version is newer than a running version that is not known
            _checker.CurrentVersion = null;
            VerifyRecord(notice, NEWER_VERSION, false);

            // Once the newer version is the one running, the record no longer applies
            _checker.CurrentVersion = NEWER_VERSION;
            VerifyRecord(notice, null, false);
            using (Publish(NEWEST_VERSION))
            {
                Assert.AreEqual(NEWEST_VERSION, notice.Refresh());
            }
            VerifyRecord(notice, NEWEST_VERSION, false);

            // A record that cannot be read, or that is from the future, is checked again
            File.WriteAllText(notice.RecordPath, @"not json");
            VerifyRecord(notice, null, true);
            using (Publish(NEWEST_VERSION))
            {
                notice.Refresh();
            }
            VerifyRecord(notice, NEWEST_VERSION, false);
            _now -= TimeSpan.FromDays(2);
            VerifyRecord(notice, NEWEST_VERSION, true);

            // Turned off, nothing is reported or checked, and what was known is kept for when
            // it is turned on again
            _now += TimeSpan.FromDays(3);
            VerifyRecord(notice, NEWEST_VERSION, true);
            Assert.IsFalse(notice.IsOff);
            notice.IsOff = true;
            Assert.IsTrue(notice.IsOff);
            VerifyRecord(notice, null, false);
            Assert.IsNull(notice.RefreshInBackground());
            notice.IsOff = false;
            VerifyRecord(notice, NEWEST_VERSION, true);

            TestCommandLine(folder);
            VerifySecondReleaseOfDay(folder);

            // No temporary file is left beside the record, and one that a process left
            // behind long ago is removed by the next check
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
            string abandonedPath = notice.RecordPath + @".abandoned.tmp";
            File.WriteAllText(abandonedPath, string.Empty);
            File.SetLastWriteTimeUtc(abandonedPath, DateTime.UtcNow - TimeSpan.FromDays(1));
            using (Publish(NEWEST_VERSION))
            {
                notice.Refresh();
            }
            Assert.IsFalse(File.Exists(abandonedPath));
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
        }

        /// <summary>
        /// The command line's arguments, and the notice after a run, for a stand-in installation.
        /// </summary>
        private void TestCommandLine(string folder)
        {
            const string commandName = "NoticeTestCmd";
            const string productName = PRODUCT_NAME + " Cmd";
            var checkerBefore = _checker;
            var checker = new TestInstallerChecker(productName, INSTALL_URL, CURRENT_VERSION);
            _checker = checker;
            var installed = CommandLineUpdateNotice.Create(checker, folder, commandName);
            var installedBefore = CommandLineUpdateNotice.Installed;
            string checkArgument = CommandArgs.ARG_CHECK_FOR_UPDATES.ArgumentText;
            string updateArgument = CommandArgs.ARG_UPDATE.ArgumentText;
            string offArgument = CommandArgs.ARG_UPDATE_NOTICE + CommandArgs.ARG_VALUE_UPDATE_NOTICE_OFF;
            try
            {
                // Inside Skyline, as from its Immediate Window, the commands are refused: an
                // installer they started would end Skyline under its user
                CommandLineUpdateNotice.Installed = null;
                using (HttpClientTestHelper.SimulateHttp404())
                {
                    Assert.IsFalse(CommandLineUpdateNotice.IsCommandLineProgram);
                    foreach (var argument in new[] { checkArgument, updateArgument, offArgument })
                    {
                        AssertEx.Contains(RunCommand(argument),
                            MessageResources.CommandLineUpdate_WriteNotCommandLine_Newer_versions_are_checked_for_and_installed_from_the_command_line_only_by_the_command_line_program_);
                    }
                }

                // Not an installation: nothing is asked
                CommandLineUpdateNotice.IsCommandLineProgram = true;
                using (HttpClientTestHelper.SimulateHttp404())
                {
                    foreach (var argument in new[] { checkArgument, updateArgument, offArgument })
                    {
                        AssertEx.Contains(RunCommand(argument),
                            MessageResources.CommandLineUpdate_WriteNotInstalled_Updates_are_available_only_for_an_installed_copy__This_copy_was_not_installed_by_an_installer_);
                    }
                }

                CommandLineUpdateNotice.Installed = installed;
                Assert.AreEqual(string.Empty, GetNotice(installed));
                using (HttpClientTestHelper.SimulateHttp404())
                {
                    // No manifest in the folder: nothing has been released, and the message
                    // names the product, ahead of where it looked
                    string failed = string.Format(MessageResources.CommandLineUpdate_TryGetNewerRelease_Error___0_, string.Format(
                        MessageResources.PublishedVersionChecker_GetNotPublishedText_No_release_of__0__has_been_published_at__1_, productName, string.Empty));
                    AssertEx.Contains(RunCommand(false, checkArgument), failed);
                    AssertEx.Contains(RunCommand(false, updateArgument), failed);
                }
                string latest = string.Format(MessageResources.CommandLineUpdate_TryGetNewerVersion__0___1__is_the_latest_version_,
                    productName, CURRENT_VERSION);
                using (Publish(CURRENT_VERSION))
                {
                    AssertEx.Contains(RunCommand(checkArgument), latest);
                    AssertEx.Contains(RunCommand(updateArgument), latest);
                }
                Assert.AreEqual(string.Empty, GetNotice(installed));
                Assert.IsNull(checker.InstallerRun);

                // A newer version, and what to type to get it
                string available = TextUtil.LineSeparate(
                    string.Format(MessageResources.CommandLineUpdate_WriteAvailable__0___1__is_available_, productName, NEWER_VERSION),
                    string.Format(MessageResources.CommandLineUpdate_WriteAvailable_To_upgrade_from__0____1_, CURRENT_VERSION,
                        commandName + @" " + updateArgument));
                using (Publish(NEWER_VERSION))
                {
                    AssertEx.Contains(RunCommand(checkArgument), available);
                    // The answer is the whole run: nothing else on the command line is done,
                    // and the notice after the run has nothing to add
                    Assert.IsTrue(installed.HasAnswered);
                    var notice = new StringWriter();
                    installed.WriteNotice(notice);
                    Assert.AreEqual(string.Empty, notice.ToString());
                }
                // A later run reports it without asking, and says how to stop being told
                string turnOff = string.Format(MessageResources.CommandLineUpdate_WriteNotice_To_turn_off_this_notice___0_,
                    commandName + @" " + offArgument);
                using (HttpClientTestHelper.SimulateHttp404())
                {
                    AssertEx.Contains(GetNotice(installed), TextUtil.LineSeparate(available, turnOff));
                }

                AssertEx.Contains(RunCommand(offArgument),
                    MessageResources.CommandLineUpdate_SetOff_The_notice_of_a_newer_version_is_off_);
                Assert.AreEqual(string.Empty, GetNotice(installed));
                // With the screen width SkylineCmd adds at a terminal, a command is still alone
                AssertEx.Contains(RunCommand(CommandArgs.ARG_INTERNAL_SCREEN_WIDTH + @"100",
                        CommandArgs.ARG_UPDATE_NOTICE + CommandArgs.ARG_VALUE_UPDATE_NOTICE_ON),
                    MessageResources.CommandLineUpdate_SetOff_The_notice_of_a_newer_version_is_on_);
                AssertEx.Contains(GetNotice(installed), available);

                using (Publish(NEWER_VERSION))
                {
                    // Beside other arguments, or on a line of a file of batch commands, a command
                    // is refused: the rest would be left undone, or done while an installer
                    // replaced the program
                    foreach (var argument in new[] { checkArgument, updateArgument, offArgument })
                    {
                        // The message names what else it found
                        AssertEx.Contains(RunCommand(false, argument, CommandArgs.ARG_VERSION.ArgumentText),
                            CommandLineUpdate.GetNotAloneText(argument.Split('=')[0], new[] { CommandArgs.ARG_VERSION.ArgumentText }));
                    }
                    string batchPath = Path.Combine(Path.GetTempPath(), @"UpdateNoticeTest.batch.txt");
                    File.WriteAllText(batchPath, updateArgument);
                    try
                    {
                        AssertEx.Contains(RunCommand(false, CommandArgs.ARG_BATCH + batchPath), string.Format(
                            MessageResources.CommandLineUpdate_WriteNotInBatch_Error___0__cannot_be_used_in_a_file_of_batch_commands_, updateArgument));
                    }
                    finally
                    {
                        File.Delete(batchPath);
                    }
                    Assert.IsNull(checker.InstallerDownloaded);

                    // An installer that the publisher did not sign is not run
                    checker.Trusted = false;
                    string installerName = checker.GetInstallerFileName(NEWER_VERSION);
                    AssertEx.Contains(RunCommand(false, updateArgument), string.Format(
                        MessageResources.CommandLineUpdate_Update_Error__The_downloaded_installer__0__is_not_signed_by_the_publisher_of_this_program_and_was_not_run_,
                        installerName));
                    Assert.AreEqual(NEWER_VERSION, checker.InstallerDownloaded);
                    Assert.IsNull(checker.InstallerRun);

                    // An installation for everyone is upgraded too, and the user is told why
                    // Windows asks for administrator rights
                    checker.Trusted = true;
                    installed.AsksForAdministrator = true;
                    AssertEx.Contains(RunCommand(updateArgument),
                        string.Format(MessageResources.CommandLineUpdate_Update_Downloading__0_, installerName),
                        string.Format(MessageResources.CommandLineUpdate_Update_Installing__0___1_, productName, NEWER_VERSION),
                        string.Format(MessageResources.CommandLineUpdate_Update_Windows_asks_for_administrator_rights_to_install_it__because_this_copy_of__0__was_installed_for_all_users_, productName));
                    Assert.AreEqual(installerName, Path.GetFileName(checker.InstallerRun));
                }
            }
            finally
            {
                CommandLineUpdateNotice.Installed = installedBefore;
                CommandLineUpdateNotice.IsCommandLineProgram = false;
                _checker = checkerBefore;
                FileEx.SafeDelete(checker.InstallerPath, true);
                File.Delete(installed.Notice.RecordPath);
            }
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
        /// Downloads and runs nothing, and remembers what it was asked to.
        /// </summary>
        private class TestInstallerChecker : PublishedVersionChecker
        {
            public TestInstallerChecker(string productName, string installUrl, Version currentVersion)
                : base(productName, installUrl, currentVersion)
            {
                Trusted = true;
            }

            public bool Trusted { get; set; }
            public Version InstallerDownloaded { get; private set; }
            public string InstallerRun { get; private set; }
            public string InstallerPath { get; private set; }

            public override string DownloadInstaller(IProgressMonitor progressMonitor, Version version)
            {
                InstallerDownloaded = version;
                InstallerPath = Path.Combine(Path.GetTempPath(), GetInstallerFileName(version));
                File.WriteAllText(InstallerPath, string.Empty);
                return InstallerPath;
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

        /// <summary>
        /// A second release of one day has the version of the first and another commit. It is
        /// newer only for a copy built from a commit the manifest lists as one it took the
        /// place of, and its installers are the ones the manifest names for it, which a later
        /// run knows from the record.
        /// </summary>
        private void VerifySecondReleaseOfDay(string folder)
        {
            string productName = PRODUCT_NAME + @" Commit";
            string firstShort = FIRST_COMMIT.Substring(0, PublishedRelease.SHORT_COMMIT_LENGTH);
            string secondShort = SECOND_COMMIT.Substring(0, PublishedRelease.SHORT_COMMIT_LENGTH);
            var checker = new PublishedVersionChecker(productName, INSTALL_URL, NEWER_VERSION) { CurrentCommit = firstShort };
            string firstInstaller = checker.GetInstallerFileName(NEWER_VERSION);
            string secondInstaller = productName + @"-Setup-" + NEWER_VERSION + @"-" + secondShort + @".exe";
            string secondNoRuntime = productName + @"-NoNetRuntime-Setup-" + NEWER_VERSION + @"-" + secondShort + @".exe";
            string json = "{ \"format\": 1, \"version\": \"" + NEWER_VERSION + "\", \"commit\": \"" + SECOND_COMMIT + "\", \"releases\": [ " +
                          "{ \"version\": \"" + NEWER_VERSION + "\", \"commit\": \"" + SECOND_COMMIT + "\", \"files\": [ " +
                          "{ \"name\": \"" + secondNoRuntime + "\", \"kind\": \"installer\", \"platform\": \"win-x64\", \"runtime\": \"none\" }, " +
                          "{ \"name\": \"" + secondInstaller + "\", \"kind\": \"installer\", \"platform\": \"win-x64\" } ] }, " +
                          "{ \"version\": \"" + NEWER_VERSION + "\", \"commit\": \"" + FIRST_COMMIT + "\", \"files\": [ " +
                          "{ \"name\": \"" + firstInstaller + "\", \"kind\": \"installer\", \"platform\": \"win-x64\" } ] }, " +
                          "{ \"version\": \"" + CURRENT_VERSION + "\", \"commit\": \"" + UNLISTED_COMMIT + "\", \"files\": [] } ] }";
            var notice = new UpdateNotice(checker, folder) { UtcNow = () => _now };
            var manifestUri = checker.ManifestUri;
            using (new HttpClientTestHelper(new HttpClientTestBehavior
                   {
                       ResponseFactory = uri => Equals(uri, manifestUri) ? new MemoryStream(Encoding.UTF8.GetBytes(json)) : null
                   }))
            {
                Assert.AreEqual(NEWER_VERSION, checker.CheckForNewerVersion());
                Assert.AreEqual(secondInstaller, checker.GetInstallerFileName(NEWER_VERSION));
                Assert.AreEqual(NEWER_VERSION, notice.Refresh());
            }

            // A later run, and one of an installation without its own .NET runtime
            var laterChecker = new PublishedVersionChecker(productName, INSTALL_URL, NEWER_VERSION) { CurrentCommit = firstShort };
            var laterNotice = new UpdateNotice(laterChecker, folder) { UtcNow = () => _now };
            var newer = laterNotice.GetNewerRelease();
            Assert.IsNotNull(newer);
            Assert.AreEqual(SECOND_COMMIT, newer.Commit);
            Assert.AreEqual(firstInstaller, laterChecker.GetInstallerFileName(NEWER_VERSION));
            Assert.AreEqual(secondInstaller, laterChecker.GetInstallerFileName(newer));
            laterChecker.NoNetRuntime = true;
            Assert.AreEqual(secondNoRuntime, laterChecker.GetInstallerFileName(newer));

            // Not for the second release itself, a copy that does not know its commit, or one
            // the manifest does not list under this version, such as a build of a developer
            foreach (string commit in new[] { SECOND_COMMIT, secondShort, null, string.Empty, UNLISTED_COMMIT })
            {
                laterChecker.CurrentCommit = commit;
                Assert.IsNull(laterNotice.GetNewerRelease());
            }
            // An older version is told of it whatever its commit
            laterChecker.CurrentVersion = CURRENT_VERSION;
            Assert.AreEqual(NEWER_VERSION, laterNotice.GetNewerVersion());
            File.Delete(notice.RecordPath);
        }

        private static void VerifyRecord(UpdateNotice notice, Version expectedNewer, bool expectedDue)
        {
            Assert.AreEqual(expectedNewer, notice.GetNewerVersion());
            Assert.AreEqual(expectedDue, notice.IsRefreshDue());
        }

        /// <summary>
        /// Serves a manifest naming the version, with more in it than the version, as the
        /// release writes it, until the helper is disposed.
        /// </summary>
        private HttpClientTestHelper Publish(Version version)
        {
            string json = "{ \"format\": 1, \"" + PublishedVersionChecker.VERSION_PROPERTY + "\": \"" + version +
                          "\", \"releases\": [ { \"version\": \"" + version + "\", \"files\": [] } ] }";
            var manifestUri = _checker.ManifestUri;
            return new HttpClientTestHelper(new HttpClientTestBehavior
            {
                ResponseFactory = uri => Equals(uri, manifestUri) ? new MemoryStream(Encoding.UTF8.GetBytes(json)) : null
            });
        }
    }
}

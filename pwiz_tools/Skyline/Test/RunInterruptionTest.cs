/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.SkylineTestUtil;
using SkylineNightly;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Tests the classification SkylineNightly uses to explain a run that ended without finishing,
    /// from synthetic Windows event records shaped like the real ones (insertion strings, not
    /// formatted messages).
    /// </summary>
    [TestClass]
    public class RunInterruptionTest : AbstractUnitTest
    {
        private const string RUNTIMES_13 = "Microsoft.NETCore.App 10.0.13, Microsoft.WindowsDesktop.App 10.0.13";
        private const string RUNTIMES_14 = "Microsoft.NETCore.App 10.0.14, Microsoft.WindowsDesktop.App 10.0.14";
        private const string TRUSTED_INSTALLER = @"C:\WINDOWS\servicing\TrustedInstaller.exe";
        private const string WINLOGON = @"C:\WINDOWS\system32\winlogon.exe";
        private const string CUMULATIVE_UPDATE = "2026-10 Cumulative Update for Windows 10 Version 22H2 for x64-based Systems (KB5066791)";
        private const string DOTNET_UPDATE = "2026-10 .NET 10.0.14 Security Update for x64 Client (KB5068000)";
        private const string DEFENDER_UPDATE = "Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version 1.461.209.0)";
        private const string STORE_UPDATE = "9PLM9XGG6VKS-OpenAI.Codex";

        private static readonly DateTime RUN_START = new DateTime(2026, 10, 25, 10, 30, 0);
        private static readonly DateTime LAST_WRITE = new DateTime(2026, 10, 26, 3, 10, 0);

        [TestMethod]
        public void TestRunInterruption()
        {
            TestWindowsUpdateRestart();
            TestOtherRestart();
            TestUnexpectedShutdown();
            TestNightlyCrash();
            TestStillRunning();
            TestRuntimeChangeOnly();
            TestParseRuntimes();
            TestReadMachineState();
            TestMissingSdkStopsRetry();
            TestDescribeBuildFailure();
            TestRevisionFromCommitDate();
        }

        private static void TestWindowsUpdateRestart()
        {
            // The insertion string may or may not carry the computer name after the process path
            foreach (var process in new[] { TRUSTED_INSTALLER, TRUSTED_INSTALLER + @" (BSPRATT-UW2)" })
            {
                var events = new[]
                {
                    Update(RUN_START.AddHours(2), DEFENDER_UPDATE),
                    Update(RUN_START.AddHours(3), STORE_UPDATE),
                    Update(LAST_WRITE.AddMinutes(-30), CUMULATIVE_UPDATE),
                    Update(LAST_WRITE.AddMinutes(-20), DOTNET_UPDATE),
                    Restart(LAST_WRITE.AddMinutes(2), process),
                    // After the restart: not part of the interrupted run
                    Update(LAST_WRITE.AddHours(1), "2026-10 Update after the restart (KB0000001)")
                };
                var interruption = RunInterruption.Diagnose(events, LAST_WRITE, false, RUNTIMES_13, RUNTIMES_14);
                Assert.AreEqual(InterruptionCause.windows_update_restart, interruption.Cause);
                Assert.AreEqual(LAST_WRITE.AddMinutes(2), interruption.Time);
                AssertEx.Contains(interruption.Detail, TRUSTED_INSTALLER, @"NT AUTHORITY\SYSTEM", @"restart");
                CollectionAssert.AreEqual(new[] { CUMULATIVE_UPDATE, DOTNET_UPDATE }, interruption.UpdatesInstalled.ToArray());
                AssertEx.Contains(interruption.RuntimeChange, RUNTIMES_13, RUNTIMES_14);
                AssertEx.Contains(interruption.ToString(), CUMULATIVE_UPDATE, DOTNET_UPDATE, RUNTIMES_14);
            }
        }

        private static void TestOtherRestart()
        {
            // A restart well before the log's last write cannot have ended the run
            var events = new[]
            {
                Restart(RUN_START.AddHours(-1), TRUSTED_INSTALLER),
                Restart(LAST_WRITE.AddMinutes(5), WINLOGON)
            };
            var interruption = RunInterruption.Diagnose(events, LAST_WRITE, false, RUNTIMES_13, RUNTIMES_13);
            Assert.AreEqual(InterruptionCause.restart, interruption.Cause);
            AssertEx.Contains(interruption.Detail, WINLOGON);
            Assert.IsNull(interruption.RuntimeChange);
            Assert.AreEqual(0, interruption.UpdatesInstalled.Count);
        }

        private static void TestUnexpectedShutdown()
        {
            foreach (var shutdown in new[]
                     {
                         new SystemEventRecord(LAST_WRITE.AddMinutes(30), RunInterruption.PROVIDER_EVENT_LOG, RunInterruption.ID_UNEXPECTED_SHUTDOWN, @"3:12:00 AM", @"10/26/2026"),
                         new SystemEventRecord(LAST_WRITE.AddMinutes(30), RunInterruption.PROVIDER_KERNEL_POWER, RunInterruption.ID_POWER_LOSS)
                     })
            {
                var interruption = RunInterruption.Diagnose(new[] { shutdown }, LAST_WRITE, false, null, RUNTIMES_14);
                Assert.AreEqual(InterruptionCause.unexpected_shutdown, interruption.Cause);
                // No runtimes line in a log from before the line existed, so nothing to compare
                Assert.IsNull(interruption.RuntimeChange);
            }

            // The same ids from other providers are not shutdowns
            var unrelated = new SystemEventRecord(LAST_WRITE.AddMinutes(30), @"Some-Other-Provider", RunInterruption.ID_POWER_LOSS);
            Assert.AreEqual(InterruptionCause.unknown, RunInterruption.Diagnose(new[] { unrelated }, LAST_WRITE, false, null, RUNTIMES_14).Cause);
        }

        private static void TestNightlyCrash()
        {
            // The BSPRATT-UW2 failure: the runtime was serviced underneath SkylineNightly, which then
            // failed to load a framework assembly on its finalizer thread
            const string exceptionInfo = @"Exception Info: System.IO.FileNotFoundException: Could not load file or assembly 'System.Diagnostics.TraceSource, Version=6.0.0.0'";
            var crashText = string.Join(Environment.NewLine,
                @"Application: SkylineNightly.exe",
                @"CoreCLR Version: 10.0.1326.50504",
                @".NET Version: 10.0.13",
                @"Description: The process was terminated due to an unhandled exception.",
                exceptionInfo,
                @"   at Microsoft.Diagnostics.Runtime.WindowsProcessDataReader.Finalize()");
            var events = new[]
            {
                // A TestRunner crash does not end SkylineNightly
                new SystemEventRecord(LAST_WRITE, RunInterruption.PROVIDER_DOTNET_RUNTIME, RunInterruption.ID_DOTNET_CRASH,
                    @"Application: TestRunner.exe" + Environment.NewLine + @"Exception Info: System.InvalidOperationException"),
                new SystemEventRecord(LAST_WRITE.AddSeconds(20), RunInterruption.PROVIDER_DOTNET_RUNTIME, RunInterruption.ID_DOTNET_CRASH, crashText),
                // The process stays alive behind its crash dialog until the next run stops it
                Restart(LAST_WRITE.AddHours(10), WINLOGON)
            };
            var interruption = RunInterruption.Diagnose(events, LAST_WRITE, true, RUNTIMES_13, RUNTIMES_14);
            Assert.AreEqual(InterruptionCause.crash, interruption.Cause);
            AssertEx.Contains(interruption.Detail, exceptionInfo);
            Assert.IsNotNull(interruption.RuntimeChange);

            var nativeCrash = new SystemEventRecord(LAST_WRITE.AddSeconds(20), RunInterruption.PROVIDER_APPLICATION_ERROR, RunInterruption.ID_APPLICATION_CRASH,
                @"SkylineNightly.exe", @"3.0.26299.0", @"6a1b2c3d", @"coreclr.dll", @"10.0.1326.50504", @"6a1b2c3d", @"c0000005", @"0000000000176ec2");
            interruption = RunInterruption.Diagnose(new[] { nativeCrash }, LAST_WRITE, false, RUNTIMES_13, RUNTIMES_13);
            Assert.AreEqual(InterruptionCause.crash, interruption.Cause);
            AssertEx.Contains(interruption.Detail, @"coreclr.dll", @"c0000005");
        }

        private static void TestStillRunning()
        {
            var interruption = RunInterruption.Diagnose(Array.Empty<SystemEventRecord>(), LAST_WRITE, true, RUNTIMES_13, RUNTIMES_13);
            Assert.AreEqual(InterruptionCause.still_running, interruption.Cause);
            Assert.IsNull(interruption.Time);
        }

        private static void TestRuntimeChangeOnly()
        {
            // With no cause event, only updates before the log's last write belong to the run; the
            // machine kept updating after the run was dead, and that must not be blamed on it
            var events = new[]
            {
                Update(LAST_WRITE.AddMinutes(-5), DOTNET_UPDATE),
                Update(LAST_WRITE.AddHours(15), CUMULATIVE_UPDATE)
            };
            var interruption = RunInterruption.Diagnose(events, LAST_WRITE, false, RUNTIMES_13, RUNTIMES_14);
            Assert.AreEqual(InterruptionCause.unknown, interruption.Cause);
            AssertEx.Contains(interruption.RuntimeChange, RUNTIMES_14);
            CollectionAssert.AreEqual(new[] { DOTNET_UPDATE }, interruption.UpdatesInstalled.ToArray());
        }

        private static void TestParseRuntimes()
        {
            var log = string.Join("\r\n", @"[10:30:03] 10/25/2026", @"[10:30:03] " + RunInterruption.RUNTIMES_PREFIX + RUNTIMES_13,
                @"[10:30:04] buildRoot is D:\Nightly\SkylineTesterForNightly_perf\pwiz", string.Empty);
            Assert.AreEqual(RUNTIMES_13, RunInterruption.ParseRuntimes(log));
            Assert.IsNull(RunInterruption.ParseRuntimes(@"[10:30:03] 10/25/2026" + "\r\n"));
        }

        /// <summary>
        /// Reads this machine's real event logs and runtimes. What they contain varies by machine, so
        /// this checks only that the queries are well formed and return what was asked for.
        /// </summary>
        private static void TestReadMachineState()
        {
            var since = DateTime.Now.AddDays(-7);
            var requestedIds = RunInterruption.SYSTEM_EVENT_IDS.Concat(RunInterruption.APPLICATION_EVENT_IDS).ToArray();
            foreach (var record in MachineState.ReadEvents(since))
            {
                CollectionAssert.Contains(requestedIds, record.Id);
                Assert.IsTrue(record.Time >= since.AddMinutes(-1));
            }
            // The runtime this test is running on says what the answer must be. From the machine's
            // installation, as on a machine that builds these tests with the .NET SDK, it must be
            // listed by its version. A parallel test worker in a container runs on the runtime
            // staged beside the tests; if the machine has none installed, that is "none".
            string runtimes = MachineState.DescribeInstalledRuntimes();
            string sharedDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"dotnet", @"shared");
            // The running runtime's folder is shared\Microsoft.NETCore.App\[version] under its root
            string runningDir = RuntimeEnvironment.GetRuntimeDirectory().TrimEnd(Path.DirectorySeparatorChar);
            Assert.IsTrue(Directory.Exists(runningDir), runningDir);
            if (runningDir.StartsWith(sharedDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                AssertEx.Contains(runtimes,
                    Path.GetFileName(Path.GetDirectoryName(runningDir)) + @" " + Path.GetFileName(runningDir));
            }
            else if (Directory.Exists(sharedDir))
            {
                AssertEx.Contains(runtimes, @"Microsoft.NETCore.App ");
            }
            else
            {
                Assert.AreEqual(@"none", runtimes);
            }
            MachineState.IsRestartPending();
        }

        /// <summary>
        /// The banner scripts\Ensure-DotnetSdk.ps1 writes when no installed SDK satisfies global.json,
        /// as SkylineTester's log receives it from a nightly (captured from a CreateNoWindow launch with
        /// redirected output: plain text, no color codes).
        /// </summary>
        private static readonly string[] SDK_MISSING_BANNER =
        {
            @"========================================================================================",
            @"  BUILD STOPPED: .NET 10 SDK MISSING",
            @"  global.json asks for 10.0.100 (rollForward latestFeature).",
            @"  Installed SDKs: 9.0.316, 11.0.101",
            @"  A Visual Studio update can remove a separately installed .NET SDK.",
            @"  ",
            @"  Not installing: no one is present to approve an install (nightly, or no visible console).",
            @"  ",
            @"  To fix, run:",
            @"      winget install --id Microsoft.DotNet.SDK.10 --exact --source winget",
            @"========================================================================================"
        };

        private const string COMPILE_ERROR =
            @"C:\Nightly\pwiz\pwiz_tools\Skyline\Model\Foo.cs(12,5): error CS0103: The name 'bar' does not exist in the current context";

        private static void TestMissingSdkStopsRetry()
        {
            // No retry for a missing SDK: nothing a later attempt does can install one on an
            // unattended machine
            var missingSdk = FailedBuildLog(SDK_MISSING_BANNER);
            AssertEx.Contains(BuildFailure.FindUnretryableFailure(missingSdk), @"BUILD STOPPED: .NET 10 SDK MISSING");
            var notOnPath = FailedBuildLog(@"  BUILD STOPPED: dotnet IS NOT ON PATH");
            AssertEx.Contains(BuildFailure.FindUnretryableFailure(notOnPath), @"BUILD STOPPED: dotnet IS NOT ON PATH");
            var stillMissing = FailedBuildLog(@"  BUILD STOPPED: .NET 10 SDK STILL MISSING after winget (exit code 1)");
            AssertEx.Contains(BuildFailure.FindUnretryableFailure(stillMissing), @"BUILD STOPPED: .NET 10 SDK STILL MISSING");

            // Everything else is retried: a commit pushed in the meantime can fix the source or
            // global.json, and a network or file lock failure can pass on its own
            Assert.IsNull(BuildFailure.FindUnretryableFailure(FailedBuildLog(COMPILE_ERROR)));
            Assert.IsNull(BuildFailure.FindUnretryableFailure(FailedBuildLog(
                @"  BUILD STOPPED: no global.json in C:\Nightly\pwiz")));
            Assert.IsNull(BuildFailure.FindUnretryableFailure(FailedBuildLog(
                @"C:\Nightly\pwiz\pwiz_tools\Skyline\Skyline.csproj : error NU1301: Unable to load the service index for source https://api.nuget.org/v3/index.json.")));
            Assert.IsNull(BuildFailure.FindUnretryableFailure(FailedBuildLog()));
            Assert.IsNull(BuildFailure.FindUnretryableFailure(string.Empty));
            Assert.IsNull(BuildFailure.FindUnretryableFailure(null));
        }

        private static void TestDescribeBuildFailure()
        {
            // A missing SDK is described by its whole banner, which says what to install
            var sdkDescription = BuildFailure.Describe(FailedBuildLog(SDK_MISSING_BANNER));
            AssertEx.Contains(sdkDescription, @"BUILD STOPPED: .NET 10 SDK MISSING",
                @"Not installing: no one is present", @"winget install --id Microsoft.DotNet.SDK.10");

            // Any other failure by the end of the build output, where the errors are, and no more
            // of it than a results page can show
            var filler = Enumerable.Range(1, 3 * BuildFailure.MAX_DESCRIPTION_LINES)
                .Select(i => string.Format(@"  Project{0} -> C:\Nightly\pwiz\bin\Project{0}.dll", i)).ToArray();
            var compileDescription = BuildFailure.Describe(FailedBuildLog(filler.Concat(new[] { COMPILE_ERROR }).ToArray()));
            AssertEx.Contains(compileDescription, COMPILE_ERROR);
            Assert.IsFalse(compileDescription.Contains(filler[0]), compileDescription);
            Assert.IsTrue(compileDescription.Split('\n').Length <= BuildFailure.MAX_DESCRIPTION_LINES, compileDescription);
            Assert.IsFalse(compileDescription.Contains(@"# Process cmd had nonzero exit code"), compileDescription);

            // Without terminal color codes, whose escape character the posted XML cannot carry
            var esc = ((char)27).ToString();
            var coloredDescription = BuildFailure.Describe(FailedBuildLog(esc + @"[31;1m" + COMPILE_ERROR + esc + @"[0m"));
            Assert.AreEqual(COMPILE_ERROR, coloredDescription);

            // Nothing to describe when the build finished, or never started
            Assert.IsNull(BuildFailure.Describe(SucceededBuildLog()));
            Assert.IsNull(BuildFailure.Describe(@"# Nightly started Wednesday, December 16, 2026 9:00 PM"));
            Assert.IsNull(BuildFailure.Describe(string.Empty));
            Assert.IsNull(BuildFailure.Describe(null));
        }

        private static void TestRevisionFromCommitDate()
        {
            // The same number PwizVersion.targets builds into the version banner: two-digit year
            // and three-digit day of year of the commit date, as git's %ci gives it
            Assert.AreEqual(@"26350", BuildFailure.RevisionFromCommitDate(@"2026-12-16 15:04:50 -0800"));
            Assert.AreEqual(@"26005", BuildFailure.RevisionFromCommitDate(@"2026-01-05 09:00:00 +0000"));
            Assert.AreEqual(@"24366", BuildFailure.RevisionFromCommitDate(@"2024-12-31 23:59:59 -0800"));
            Assert.AreEqual(@"26350", BuildFailure.RevisionFromCommitDate(" 2026-12-16 15:04:50 -0800\r\n"));
            Assert.IsNull(BuildFailure.RevisionFromCommitDate(@"fatal: not a git repository"));
            Assert.IsNull(BuildFailure.RevisionFromCommitDate(string.Empty));
            Assert.IsNull(BuildFailure.RevisionFromCommitDate(null));
        }

        private static readonly string[] NIGHTLY_LOG_START =
        {
            @"# Nightly started Wednesday, December 16, 2026 9:00 PM",
            string.Empty,
            @"# Building Skyline...",
            @"> ""C:\Nightly\pwiz\pwiz_tools\Skyline\build.bat"" Release --i-agree-to-the-vendor-licenses --no-tests --no-warnings-as-errors"
        };

        /// <summary>
        /// A nightly log that stopped during the build, with <paramref name="buildOutput"/> where
        /// build.bat's output goes.
        /// </summary>
        private static string FailedBuildLog(params string[] buildOutput)
        {
            var lines = NIGHTLY_LOG_START
                .Concat(buildOutput)
                .Concat(new[]
                {
                    string.Empty,
                    @"# Process cmd had nonzero exit code 1",
                    string.Empty,
                    @"# Stopped Wednesday, December 16, 2026 9:05 PM"
                });
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>
        /// A nightly log whose build finished, stopped before any test ran.
        /// </summary>
        private static string SucceededBuildLog()
        {
            var lines = NIGHTLY_LOG_START
                .Concat(new[]
                {
                    @"  Skyline -> C:\Nightly\pwiz\pwiz_tools\Skyline\bin\x64\Release\Skyline.dll",
                    string.Empty,
                    @"# Build done.",
                    string.Empty,
                    @"# Stopped Wednesday, December 16, 2026 9:45 PM"
                });
            return string.Join(Environment.NewLine, lines);
        }

        private static SystemEventRecord Update(DateTime time, string title)
        {
            return new SystemEventRecord(time, RunInterruption.PROVIDER_WINDOWS_UPDATE, RunInterruption.ID_UPDATE_INSTALLED,
                title, Guid.Empty.ToString(), @"1");
        }

        private static SystemEventRecord Restart(DateTime time, string process)
        {
            // Insertion strings: process, computer, reason, reason code, shutdown type, comment, user
            return new SystemEventRecord(time, RunInterruption.PROVIDER_USER32, RunInterruption.ID_RESTART_INITIATED,
                process, @"BSPRATT-UW2", @"Operating System: Service pack (Planned)", @"0x80020010", @"restart",
                string.Empty, @"NT AUTHORITY\SYSTEM");
        }
    }
}

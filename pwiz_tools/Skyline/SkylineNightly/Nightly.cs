/*
 * Original author: Don Marsh <donmarsh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2014 University of Washington - Seattle, WA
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
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.ServiceModel;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;
using Ionic.Zip;
using Microsoft.Win32.TaskScheduler;
using SkylineNightly.Properties;

namespace SkylineNightly
{
    // ReSharper disable LocalizableElement
    public class Nightly
    {

        private const string NIGHTLY_TASK_NAME = "Skyline nightly build";

        private const string SKYLINETESTER_ZIP_NAME = "SkylineTester.zip";
        private const string TEAM_CITY_BUILD_TYPE_64_MASTER = "bt209";

        // N.B. choice of "release" and "integration" branches is made in TeamCity VCS Roots "pwiz Github Skyline_Integration_Only" and "pwiz Github Skyline_Release_Only"
        // Thus TC admins can easily change the "release" and "integration" git branches at http://teamcity.labkey.org/admin/editProject.html?projectId=ProteoWizard&tab=projectVcsRoots
        private const string TEAM_CITY_BUILD_TYPE_64_RELEASE = "ProteoWizard_WindowsX8664SkylineReleaseBranchMsvcProfessional";
        private const string TEAM_CITY_BUILD_TYPE_64_INTEGRATION = "ProteoWizard_SkylineIntegrationBranchX8664";
        private const string LABKEY_PROTOCOL = "https";
        private const string LABKEY_SERVER_ROOT = "skyline.ms";
        private const string LABKEY_MODULE = "testresults";
        private const string LABKEY_ACTION = "post";
        private const string LABKEY_EMAIL_NOTIFICATION_ACTION = "sendEmailNotification";

        private static string GetPostUrl(string path)
        {
            return GetUrl(path, LABKEY_MODULE, LABKEY_ACTION);
        }

        private static string GetUrl(string path, string controller, string action)
        {
            return LABKEY_PROTOCOL + "://" + LABKEY_SERVER_ROOT + "/" + controller + "/" + path + "/" +
                   action + ".view";
        }

        private static string LABKEY_URL = GetPostUrl("home/development/Nightly%20x64");
        private static string LABKEY_PERF_URL = GetPostUrl("home/development/Performance%20Tests");
        private static string LABKEY_LEAK_URL = GetPostUrl("home/development/Nightly%20x64%20Leak%20Detection");
        private static string LABKEY_RELEASE_URL = GetPostUrl("home/development/Release%20Branch");
        private static string LABKEY_RELEASE_PERF_URL = GetPostUrl("home/development/Release%20Branch%20Performance%20Tests");
        private static string LABKEY_RELEASE_LEAK_URL = GetPostUrl("home/development/Release%20Branch%20Leak%20Detection");
        private static string LABKEY_INTEGRATION_URL = GetPostUrl("home/development/Integration");
        private static string LABKEY_INTEGRATION_PERF_URL = GetPostUrl("home/development/Integration%20With%20Perf%20Tests");
        private static string LABKEY_INTEGRATION_LEAK_URL = GetPostUrl("home/development/Integration%20Leak%20Detection");
        private static string LABKEY_HOME_URL = GetUrl("home", "project", "begin");

        public static string LABKEY_EMAIL_NOTIFICATION_URL = GetUrl("home/development/Nightly%20x64", LABKEY_MODULE, LABKEY_EMAIL_NOTIFICATION_ACTION);

        private static string LABKEY_CSRF = @"X-LABKEY-CSRF";

        private const string GIT_MASTER_URL = "https://github.com/ProteoWizard/pwiz";
        // Delimiter SkylineTester.csproj puts before the branch name in InformationalVersion.
        private const string BRANCH_MARKER = ".branch.";
        private const string GIT_BRANCHES_URL = GIT_MASTER_URL + "/tree/";
        private const string SKYLINETESTER_FILES_DIR = "SkylineTester Files";

        /// <summary>
        /// Written by <see cref="Finish"/>. A nightly log without it belongs to a run that ended some
        /// other way: a restart, a crash, or a process still stuck when the next run started.
        /// </summary>
        private const string NIGHTLY_DONE = "Done.  Exit message: ";
        private const string NIGHTLY_LOG_PREFIX = "SkylineNightly-";

        /// <summary>
        /// Commands whose logs (see <see cref="ForCommand"/>) are not runs, and must not hide an
        /// interrupted run that came before them.
        /// </summary>
        private static readonly string[] COMMAND_LOG_NAMES = { "parse", "post", "help" };

        /// <summary>The nightly log of the run in progress, for <see cref="LogUnhandledException"/>.</summary>
        private static string _currentLogFileName;

        /// <summary>The main thread, the log monitor and the machine monitor all append to one log.</summary>
        private static readonly object _logLock = new object();

        /// <summary>
        /// Records an exception that is about to terminate SkylineNightly in the nightly log, which
        /// otherwise ends mid-run with no hint of why.
        /// </summary>
        public static void LogUnhandledException(object exception)
        {
            var logFileName = _currentLogFileName;
            if (string.IsNullOrEmpty(logFileName))
                return;
            try
            {
                Log(logFileName, "Unhandled exception, SkylineNightly is terminating: " + exception);
                Log(logFileName, "Installed .NET runtimes now: " + MachineState.DescribeInstalledRuntimes());
            }
            catch (Exception)
            {
                // Nothing more can be done for a process that is already going down
            }
        }

        private DateTime _startTime;
        public string LogFileName { get; private set; }
        private readonly Xml _nightly;
        private readonly Xml _failures;
        private readonly Xml _leaks;
        private Xml _pass;
        private readonly string _logDir;
        private readonly RunSpec _runSpec; // Null when constructed for a parse or post command
        private readonly string _logName; // Names the log file: the run's short name, or the command
        private string PwizDir
        {
            get
            {
                // Place source code in SkylineTester instead of next to it, so we can 
                // still proceed if the source tree is locked against delete for any reason
                return Path.Combine(_skylineTesterDir, "pwiz");
            }
        }
        private string _skylineTesterDir;

        /// <summary>Caller asked to keep an existing source tree instead of re-cloning it.</summary>
        private readonly bool _reuseCheckout;

        /// <summary>Caller asked to install a locally built SkylineTester.zip rather than download one.</summary>
        private readonly bool _localSkylineTester;

        /// <summary>
        /// Whether a checkout actually was preserved. Distinct from <see cref="_reuseCheckout"/>:
        /// the first run with the option has nothing to reuse yet, and must still let SkylineTester
        /// clone. Set by <see cref="CreateSkylineTesterDirectory"/>, read when writing the .skytr.
        /// </summary>
        private bool _reusedCheckout;

        public Nightly(RunSpec runSpec, string decorateSrcDirName = null, string logDir = null,
            bool reuseCheckout = false, bool localSkylineTester = false)
            : this(runSpec, runSpec.ShortName, decorateSrcDirName, logDir, reuseCheckout, localSkylineTester)
        {
        }

        /// <summary>
        /// A Nightly for the parse and post commands, which work on an existing log rather than
        /// running anything, so there is no run to describe - only a name for their own log file.
        /// </summary>
        public static Nightly ForCommand(string command, string logDir = null)
        {
            return new Nightly(null, command, null, logDir, false, false);
        }

        private Nightly(RunSpec runSpec, string logName, string decorateSrcDirName, string logDir,
            bool reuseCheckout, bool localSkylineTester)
        {
            _runSpec = runSpec;
            _logName = logName;
            _reuseCheckout = reuseCheckout;
            _localSkylineTester = localSkylineTester;
            _nightly = new Xml("nightly");
            _failures = _nightly.Append("failures");
            _leaks = _nightly.Append("leaks");
            
            // Locate relevant directories.
            var nightlyDir = GetNightlyDir();
            _logDir = logDir ?? Path.Combine(nightlyDir, "Logs");
            // Clean up after any old screengrab directories
            var logDirScreengrabs = Path.Combine(_logDir, "NightlyScreengrabs");
            if (Directory.Exists(logDirScreengrabs))
                Directory.Delete(logDirScreengrabs, true);
            // First guess at working directory - distinguish between run types for machines that do double duty
            _skylineTesterDir = Path.Combine(nightlyDir, "SkylineTesterForNightly_" + logName + (decorateSrcDirName ?? string.Empty));
        }

        public static string NightlyTaskName { get { return NIGHTLY_TASK_NAME; } }
        public static string NightlyTaskNameWithUser { get { return string.Format("{0} ({1})", NIGHTLY_TASK_NAME, Environment.UserName);} }
        public static Task NightlyTask
        {
            get
            {
                using (var ts = new TaskService())
                    return ts.FindTask(NightlyTaskName) ?? ts.FindTask(NightlyTaskNameWithUser);
            }
        }

        public TimeSpan TargetDuration => _runSpec?.TargetDuration ?? TimeSpan.FromHours(RunSpec.STANDARD_DURATION_HOURS);

        public void Finish(string message, string errMessage)
        {
            // Leave a note for the user, in a way that won't interfere with our next run
            Log(NIGHTLY_DONE);
            Log(!string.IsNullOrEmpty(message) ? message : "none");
            if (!string.IsNullOrEmpty(errMessage))
                Log(errMessage);
            if (string.IsNullOrEmpty(LogFileName))
            {
                if (!string.IsNullOrEmpty(message))
                {
                    MessageBox.Show(message, @"SkylineNightly Help");
                }
            }
            else
            {
                var process = new Process
                {
                    StartInfo =
                    {
                        FileName = "notepad.exe", 
                        Arguments = LogFileName
                    }
                };
                process.Start();
            }
        }

        public static string SkylineTesterStoppedByUser = "SkylineTester stopped by user";

        public string RunAndPost()
        {
            string runResult;
            try
            {
                runResult = Run();
                if (runResult.Equals(SkylineTesterStoppedByUser))
                {
                    Log("No results posted");
                    return runResult;
                }
            }
            catch (Exception e)
            {
                runResult = QuitWithError(e.Message);
            }

            // Post to the folder for the run the log shows, not the run that was asked for: an older
            // SkylineTester on a branch cannot run a leak run yet, and its results belong with the
            // standard runs.
            var postResult = Post(Parse());
            if (!string.IsNullOrEmpty(postResult))
            {
                if (!string.IsNullOrEmpty(runResult))
                    runResult += "\n"; 
                runResult += postResult;
            }
            return runResult;
        }

        private const int RETRY_TIMEOUT_IN_MINUTES = 10;

        private void WaitForRetry()
        {
            Thread.Sleep(60 * 1000 * RETRY_TIMEOUT_IN_MINUTES);
        }

        private int CalcAllowedRetries(int minutes)
        {
            return minutes / RETRY_TIMEOUT_IN_MINUTES;
        }

        /// <summary>
        /// Run nightly build/test and report results to server.
        /// </summary>
        private string Run()
        {
            // Locate relevant directories.
            var nightlyDir = GetNightlyDir();
            var skylineNightlySkytr = Path.Combine(nightlyDir, "SkylineNightly.skytr");
            var skylineTesterZipName = _skylineTesterDir + ".zip";

            // Before anything stops the previous run or starts a new log: did that run end on its own?
            // Not exact: any other SkylineNightly counts, including an open settings window.
            var unfinishedLog = FindUnfinishedNightlyLog();
            var earlierNightlyRunning = GetOtherNightlyProcesses().Any();

            KillProcesses();

            // Create place to put run logs
            if (!Directory.Exists(_logDir))
                Directory.CreateDirectory(_logDir);
            // Start the nightly log file
            StartLog();
            Log(RunInterruption.RUNTIMES_PREFIX + MachineState.DescribeInstalledRuntimes());
            if (unfinishedLog != null)
                ReportInterruptedRun(unfinishedLog, earlierNightlyRunning);
            using var machineMonitor = new MachineStateMonitor(message => Log(message));

            // Clean-up and create a place to run the tests
            Delete(skylineNightlySkytr);
            CreateSkylineTesterDirectory();

            Log("buildRoot is " + PwizDir);

            var branchUrl = AcquireSkylineTester(skylineTesterZipName);
            var durationHours = CreateSkylineNightlySkytrFile(nightlyDir, branchUrl, skylineNightlySkytr);

            // Start SkylineTester to do the build.
            var processInfo = CreateSkylineTesterProcessInfo(skylineNightlySkytr);

            Process skylineTesterProcess;
            string unretryableFailure = null;
            do
            {
                using var logMonitor = new LogFileMonitor(_logDir, LogFileName, _runSpec);

                skylineTesterProcess = Process.Start(processInfo);
                if (skylineTesterProcess == null)
                    return QuitWithError("SkylineTester did not start");

                Log("SkylineTester started");

                string result = WaitForSkylineTester(skylineTesterProcess, logMonitor, durationHours);
                if (!string.IsNullOrEmpty(result))
                {
                    // An error or user canceled, so return the result
                    return result;
                }
            }
            while (RetryTester(skylineTesterProcess, 60, out unretryableFailure));

            // Reported as an error, so that "indefinitely" stops instead of starting the same
            // failing build over and over
            return unretryableFailure ?? string.Empty;
        }

        private bool RetryTester(Process skylineTesterProcess, int maxRetryMinutes, out string unretryableFailure)
        {
            unretryableFailure = null;

            // No retry if the wait time is already exceeded
            var actualDuration = DateTime.UtcNow - skylineTesterProcess.StartTime.ToUniversalTime();
            if (actualDuration.TotalMinutes > maxRetryMinutes)
                return false;

            // And not if there is a log file with tests run in it
            string logFile = GetLatestLog();
            var log = logFile != null && File.Exists(logFile) ? File.ReadAllText(logFile) : null;
            if (log != null && ParseTests(log, false) > 0)
            {
                return false;
            }

            // Nor if the build stopped for a reason no later attempt can fix
            var stopLine = BuildFailure.FindUnretryableFailure(log);
            if (stopLine != null)
            {
                unretryableFailure = "No tests run, and retrying cannot fix the build: " + stopLine;
                Log(unretryableFailure);
                return false;
            }

            // But if the log file is missing or lacking any tests, then wait and retry
            Log("No tests run in " + Math.Round(actualDuration.TotalMinutes) + " minutes. Will try again in " +
                RETRY_TIMEOUT_IN_MINUTES + " minutes.");
            WaitForRetry();
            return true;
        }

        /// <summary>
        /// The most recent nightly log when it lacks the line <see cref="Finish"/> writes, meaning
        /// the run that wrote it ended without finishing. Null when it finished or there is none.
        /// </summary>
        private string FindUnfinishedNightlyLog()
        {
            try
            {
                if (!Directory.Exists(_logDir))
                    return null;
                var latest = new DirectoryInfo(_logDir).GetFiles(NIGHTLY_LOG_PREFIX + "*.log")
                    .Where(f => !COMMAND_LOG_NAMES.Any(c => f.Name.StartsWith(NIGHTLY_LOG_PREFIX + c + "-")))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .FirstOrDefault();
                if (latest == null || ReadSharedText(latest.FullName).Contains(NIGHTLY_DONE))
                    return null;
                return latest.FullName;
            }
            catch (Exception)
            {
                return null;    // Never keep a run from starting over a diagnosis
            }
        }

        /// <summary>
        /// Explains, in both nightly logs and in an alert, why the previous run never finished. Without
        /// this a run lost to a Windows Update restart reads as a missing result and a random crash.
        /// </summary>
        private void ReportInterruptedRun(string unfinishedLog, bool earlierNightlyRunning)
        {
            try
            {
                var logInfo = new FileInfo(unfinishedLog);
                // UTC throughout: an overnight run can span the fall-back hour
                var lastWriteUtc = logInfo.LastWriteTimeUtc;
                var interruption = RunInterruption.Diagnose(MachineState.ReadEvents(logInfo.CreationTimeUtc), lastWriteUtc,
                    earlierNightlyRunning, RunInterruption.ParseRuntimes(ReadSharedText(unfinishedLog)),
                    MachineState.DescribeInstalledRuntimes());
                var report = string.Format("Previous run did not finish: {0} (last written {1:g})", logInfo.Name,
                                 lastWriteUtc.ToLocalTime()) + Environment.NewLine + interruption;
                Log(report);
                Log(unfinishedLog, "Run did not finish. Diagnosed by the next run:" + Environment.NewLine + interruption);
                // Keep the old log older than the new one, so it is not mistaken for the latest run
                File.SetLastWriteTimeUtc(unfinishedLog, lastWriteUtc);

                // In the background: with skyline.ms unreachable, the retries would hold up the run for minutes
                var subject = string.Format("[{0}] !!! TestResults alert (previous run interrupted: {1})",
                    Environment.MachineName, interruption.ShortDescription);
                var message = Environment.MachineName + Environment.NewLine + report;
                new Thread(() =>
                {
                    if (SendEmailNotification(null, subject, message) == null)
                        Log("Failed to send the interrupted run alert");
                }) { IsBackground = true }.Start();
            }
            catch (Exception e)
            {
                Log("Failed to diagnose the unfinished previous run " + unfinishedLog + ": " + e.Message);
            }
        }

        /// <summary>
        /// Reads a log another process may still be appending to, which File.ReadAllText refuses.
        /// </summary>
        private static string ReadSharedText(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        private static IEnumerable<Process> GetOtherNightlyProcesses()
        {
            var currentId = Process.GetCurrentProcess().Id;
            return Process.GetProcessesByName("skylinenightly").Where(p => p.Id != currentId);
        }

        private void KillProcesses()
        {
            // Kill any other instance of SkylineNightly
            foreach (var process in GetOtherNightlyProcesses())
                process.Kill();

            // Kill processes started within the proposed working directory - most likely SkylineTester and/or TestRunner.
            // This keeps stuck tests around for 24 hours, which should be sufficient, but allows us to replace directory
            // on a daily basis - otherwise we could fill the hard drive on smaller machines
            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    if (process.Modules[0].FileName.StartsWith(_skylineTesterDir) &&
                        process.Id != Process.GetCurrentProcess().Id)
                    {
                        process.Kill();
                    }
                }
                // ReSharper disable once EmptyGeneralCatchClause
                catch (Exception)
                {
                }
            }
        }

        public void StartLog()
        {
            _startTime = DateTime.Now;

            // Create log file.
            LogFileName = Path.Combine(_logDir, string.Format("SkylineNightly-{0}-{1}.log", _logName,
                _startTime.ToString("yyyy-MM-dd-HH-mm", CultureInfo.InvariantCulture)));
            _currentLogFileName = LogFileName;
            Log(_startTime.ToShortDateString());
        }

        /// <summary>
        /// True when <paramref name="pwizDir"/> holds a source tree worth reusing: a git repo that
        /// also has a checked-out working tree.
        ///
        /// Directory existence alone is not enough. A clone interrupted part way (a killed run, a
        /// dropped connection) leaves a large .git with an EMPTY working tree and no index; reusing
        /// that makes "git pull" backfill the whole object store rather than doing the quick
        /// incremental update that is the point of the option. Re-cloning is the cheaper repair.
        /// </summary>
        private static bool IsUsableCheckout(string pwizDir)
        {
            if (!Directory.Exists(Path.Combine(pwizDir, ".git")))
                return false;
            // An index means a checkout actually completed; a tracked file confirms the working
            // tree really was written out.
            return File.Exists(Path.Combine(pwizDir, ".git", "index")) &&
                   File.Exists(Path.Combine(pwizDir, "Jamroot.jam"));
        }

        private void CreateSkylineTesterDirectory()
        {
            if (_reuseCheckout && IsUsableCheckout(PwizDir))
            {
                // The source tree deliberately lives INSIDE this folder (see PwizDir), so the
                // wholesale delete below would take the checkout with it. Clear out only the
                // SkylineTester binaries around it; the zip is extracted over the top afterwards
                // with OverwriteSilently, so it does not need an empty directory.
                //
                // Staying in this exact folder also matters: the retry path below moves to a
                // sibling ("_1", "_2", ...) when a delete fails, which would silently abandon the
                // checkout we are trying to reuse.
                Log("Reusing existing checkout at " + PwizDir);
                foreach (var dir in Directory.GetDirectories(_skylineTesterDir))
                {
                    if (string.Equals(Path.GetFileName(dir), "pwiz", StringComparison.OrdinalIgnoreCase))
                        continue;
                    Delete(dir);
                }
                foreach (var file in Directory.GetFiles(_skylineTesterDir))
                    Delete(file);
                _reusedCheckout = true;
                return;
            }

            if (_reuseCheckout)
                Log("No usable checkout at " + PwizDir + " to reuse; it will be cloned this run");

            string nextDir = _skylineTesterDir;
            int retry = 1;
            for (;;)
            {
                try
                {
                    // Stop when a directory is found that does not exist
                    if (!Directory.Exists(nextDir))
                    {
                        Log("SkylineTester folder " + nextDir + " ready for use");
                        break;
                    }

                    // Try deleting it, if it does exist
                    Log("Deleting SkylineTester folder " + nextDir);
                    Delete(nextDir);
                }
                catch (Exception e)
                {
                    if (Directory.Exists(nextDir))
                    {
                        // Work around files that cannot be deleted
                        var lastDir = nextDir;
                        nextDir = _skylineTesterDir + "_" + retry++;
                        Log("Unable to delete " + lastDir + "(" + e + "),  using " + nextDir + " instead.");
                    }
                }
            }

            _skylineTesterDir = nextDir;
            Directory.CreateDirectory(_skylineTesterDir);
        }

        private double CreateSkylineNightlySkytrFile(string nightlyDir, string branchUrl, string skylineNightlySkytr)
        {
            // Create ".skytr" file to execute nightly build in SkylineTester.
            var assembly = Assembly.GetExecutingAssembly();
            const string resourceName = "SkylineNightly.SkylineNightly.skytr";
            double durationHours;
            using (var stream = assembly.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                {
                    throw new IOException(string.Format("Missing the embedded resource {0}", resourceName));
                }

                using (var reader = new StreamReader(stream))
                {
                    var skylineTester = Xml.FromString(reader.ReadToEnd());
                    skylineTester.GetChild("nightlyStartTime").Set(DateTime.Now.ToShortTimeString());
                    skylineTester.GetChild("nightlyRoot").Set(nightlyDir);
                    skylineTester.GetChild("buildRoot").Set(_skylineTesterDir);
                    skylineTester.GetChild("nightlyRunType").Set(GetSkylineTesterRunType(_runSpec.RunType));
                    // A SkylineTester from before the run type existed reads these instead
                    skylineTester.GetChild("nightlyRunPerfTests").Set(_runSpec.IsPerf ? "true" : "false");
                    skylineTester.GetChild("nightlyDuration").Set(((int)TargetDuration.TotalHours).ToString());
                    // Only sync-in-place when there is actually a tree to sync. TabBuild does nothing
                    // at all when updateBuild is set but the directory is missing, which would leave
                    // the build with no source.
                    skylineTester.GetChild("nukeBuild").Set(_reusedCheckout ? "false" : "true");
                    skylineTester.GetChild("updateBuild").Set(_reusedCheckout ? "true" : "false");
                    if (!string.IsNullOrEmpty(branchUrl) && branchUrl.Contains("tree"))
                    {
                        skylineTester.GetChild("nightlyBuildTrunk").Set("false");
                        skylineTester.GetChild("nightlyBranch").Set("true");
                        skylineTester.GetChild("nightlyBranchUrl").Set(branchUrl);
                        Log("Testing branch at " + branchUrl);
                    }

                    skylineTester.Save(skylineNightlySkytr);
                    durationHours = double.Parse(skylineTester.GetChild("nightlyDuration").Value);
                }
            }

            return durationHours;
        }

        /// <summary>
        /// The run type as it appears in the nightlyRunType element of a .skytr file, which is
        /// the text of SkylineTester's Nightly tab combo box (see TabNightly.RUN_TYPE_*).
        /// </summary>
        private static string GetSkylineTesterRunType(RunType runType)
        {
            switch (runType)
            {
                case RunType.leak:
                    return "Leak checking";
                case RunType.perf:
                    return "Perf";
                case RunType.standard_leak:
                    return "Standard with leak checking";
                default:
                    return "Standard";
            }
        }

        private ProcessStartInfo CreateSkylineTesterProcessInfo(string skylineNightlySkytr)
        {
            var skylineTesterExe = Path.Combine(_skylineTesterDir, "SkylineTester Files", "SkylineTester.exe");
            Log(string.Format("Starting {0} with config file {1}, which contains:", skylineTesterExe, skylineNightlySkytr));
            Array.ForEach(File.ReadAllLines(skylineNightlySkytr), line => Log(line));

            var processInfo = new ProcessStartInfo(skylineTesterExe, skylineNightlySkytr)
            {
                WorkingDirectory = Path.GetDirectoryName(skylineTesterExe) ?? string.Empty
            };
            return processInfo;
        }

        /// <summary>
        /// Figures out which branch the downloaded SkylineTester was built from.
        /// </summary>
        /// <remarks>
        /// Two build systems answer this differently, and one SkylineNightly.exe has to cope with
        /// both. The C++ build writes pwiz\Version.cpp (Jamroot's generate-version.cpp rule); a
        /// .NET build never runs bjam, so SkylineTester.csproj stamps the same facts into
        /// SkylineTester's own assembly metadata instead. Since SkylineNightlyShim always
        /// downloads SkylineNightly.exe from master, this must understand both regardless of which
        /// branch it happens to be testing - and one machine may test both kinds of branch.
        /// </remarks>
        /// <returns>Branch URL, or null if neither stamp names a branch</returns>
        private string ResolveBranchUrl()
        {
            var testerFiles = Path.Combine(_skylineTesterDir, SKYLINETESTER_FILES_DIR);
            var versionCpp = Path.Combine(testerFiles, "Version.cpp");
            var testerDll = Path.Combine(testerFiles, "SkylineTester.dll");
            var haveVersionCpp = File.Exists(versionCpp);
            var haveTesterDll = File.Exists(testerDll);
            if (!haveVersionCpp && !haveTesterDll)
            {
                // Neither build system's stamp is present, so this is not a complete
                // SkylineTester. Throw rather than return, so the caller retries - it used to get
                // this behavior from ReadAllLines failing on a missing Version.cpp.
                throw new FileNotFoundException(
                    "Downloaded SkylineTester contains neither Version.cpp nor SkylineTester.dll", versionCpp);
            }

            // Try each stamp that is present. Do not use ?? to chain these: the first reader can
            // return an empty string, and it can throw on a malformed file, either of which would
            // skip a perfectly good stamp from the other build system.
            var branch = haveVersionCpp ? ReadBranchFromVersionCpp(versionCpp) : null;
            var source = "Version.cpp";
            if (string.IsNullOrEmpty(branch) && haveTesterDll)
            {
                branch = ReadBranchFromTesterAssembly(testerDll);
                source = "SkylineTester.dll";
            }

            if (string.IsNullOrEmpty(branch))
            {
                // Not fatal - the caller treats null as "assume master" - but it means a nightly
                // may test and report master while pointed at a branch, so say so in the log.
                Log("WARNING: could not determine the branch from the downloaded SkylineTester" +
                    " (Version.cpp present: " + haveVersionCpp + ", SkylineTester.dll present: " + haveTesterDll +
                    "). This run will be treated as master.");
                return null;
            }

            Log("Branch " + branch + " identified from " + source);
            return branch.Equals("master")
                ? GIT_MASTER_URL
                : GIT_BRANCHES_URL + branch; // Looks like https://github.com/ProteoWizard/pwiz/tree/Skyline/skyline_9_7
        }

        /// <summary>The C++ build's answer, or null when Version.cpp names no branch.</summary>
        private string ReadBranchFromVersionCpp(string versionCpp)
        {
            // Looks like std::string Version::Branch()   {return "Skyline/skyline_9_7";}
            var branchLine = File.ReadAllLines(versionCpp).FirstOrDefault(l => l.Contains("Version::Branch"));
            // Any line merely containing "Version::Branch" matches, including a comment or a
            // reformatted body, so do not assume the quoted value is there to be indexed.
            var quoted = branchLine?.Split(new[] { "\"" }, StringSplitOptions.None);
            return quoted == null || quoted.Length < 2 ? null : quoted[1];
        }

        /// <summary>
        /// The .NET build's answer, or null when the assembly carries no branch stamp.
        /// SkylineTester.csproj stamps InformationalVersion as
        /// "&lt;version&gt;+&lt;sha&gt;.branch.&lt;branch&gt;".
        /// </summary>
        private string ReadBranchFromTesterAssembly(string testerDll)
        {
            // Read through FileVersionInfo rather than loading the assembly: this runs against a
            // build that may target a different framework than SkylineNightly itself. Trim as
            // Install.cs does - Win32 version resources are padded, and stray characters would
            // ride into the branch name.
            var productVersion = FileVersionInfo.GetVersionInfo(testerDll).ProductVersion?.Trim();
            if (string.IsNullOrEmpty(productVersion))
                return null;
            // A branch name contains '/', so it cannot be the last dot-separated token of a
            // version string; ".branch." delimits it instead of a plain split.
            var branchIndex = productVersion.IndexOf(BRANCH_MARKER, StringComparison.Ordinal);
            return branchIndex < 0 ? null : productVersion.Substring(branchIndex + BRANCH_MARKER.Length);
        }

        /// <summary>
        /// Downloads and extracts SkylineTester ZIP file and determines the branch name.
        /// </summary>
        /// <param name="skylineTesterZipPath">Full local destination path for the downloaded zip. The remote artifact name is fixed by SKYLINETESTER_ZIP_NAME.</param>
        /// <returns>Branch URL</returns>
        /// <exception cref="IOException">Failure after 2 hours throws an exception with the reason</exception>
        /// <summary>
        /// Puts a SkylineTester into <see cref="_skylineTesterDir"/> and returns the branch URL it
        /// was built from, either from TeamCity or from a locally built zip.
        /// </summary>
        private string AcquireSkylineTester(string skylineTesterZipPath)
        {
            return _localSkylineTester
                ? InstallLocalSkylineTester()
                : DownloadSkylineTester(skylineTesterZipPath);
        }

        /// <summary>
        /// Installs the SkylineTester.zip built from this SkylineNightly's own checkout, skipping
        /// TeamCity entirely. Produce it with "build.bat Release SkylineTester.zip".
        ///
        /// The branch still comes from the installed assembly's stamped version, exactly as for a
        /// downloaded zip, so the tested branch is whichever branch the zip was BUILT from - not
        /// necessarily the branch currently checked out.
        /// </summary>
        private string InstallLocalSkylineTester()
        {
            var localZip = FindLocalSkylineTesterZip();
            Log("Installing locally built SkylineTester from " + localZip);
            if (!InstallSkylineTester(localZip, _skylineTesterDir))
                throw new IOException("SkylineTester installation failed for " + localZip);
            // Deliberately NOT deleted, unlike the downloaded copy: this is the user's build output.
            var branchUrl = ResolveBranchUrlFromInstalledTester();
            Log("Locally built SkylineTester reports branch " + (branchUrl ?? "master"));
            return branchUrl;
        }

        /// <summary>
        /// Locates the SkylineTester.zip produced by build.bat in the checkout this SkylineNightly
        /// was built from. Walks up from the running assembly looking for the Skyline tree rather
        /// than counting parent directories, so it survives a change of output layout.
        /// </summary>
        private static string FindLocalSkylineTesterZip()
        {
            // AppContext.BaseDirectory, not Assembly.Location, which is empty in a single-file build.
            var dir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            for (; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                var skylineDir = Path.Combine(dir, "pwiz_tools", "Skyline");
                if (!File.Exists(Path.Combine(skylineDir, "build.bat")))
                    continue;

                var binDir = Path.Combine(skylineDir, "bin");
                if (!Directory.Exists(binDir))
                    break;

                // Prefer the canonical staging dir, then any workflow-specific one, newest first -
                // the same preference order SkylineTester itself uses to pick a build directory.
                var candidates = Directory.GetDirectories(binDir, "staging*")
                    // Skip pre-rename leftovers: the staging dir used to be named after the target
                    // framework ("staging-net8"). bin/ is gitignored and nothing prunes it, so a dev
                    // who upgraded still has one - and its binaries target a runtime that is no longer
                    // staged. Any "staging-net<tfm>" is stale by construction; "staging",
                    // "staging-record" and "staging-validate" are current.
                    .Where(d => !Path.GetFileName(d).StartsWith(@"staging-net", StringComparison.OrdinalIgnoreCase))
                    .Select(d => Path.Combine(d, "Release", SKYLINETESTER_ZIP_NAME))
                    .Where(File.Exists)
                    .OrderByDescending(z => Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(z))) == "staging")
                    .ThenByDescending(File.GetLastWriteTimeUtc)
                    .ToList();
                if (candidates.Count > 0)
                    return candidates[0];
                break;
            }

            throw new IOException(string.Format(
                "No locally built {0} found. Build one with \"build.bat Release {0}\" in pwiz_tools\\Skyline, " +
                "or drop the --local option to download it from TeamCity.", SKYLINETESTER_ZIP_NAME));
        }

        /// <summary>
        /// Reads the branch the installed SkylineTester was built from. SkylineTester.csproj stamps
        /// InformationalVersion as "&lt;version&gt;+&lt;sha&gt;.branch.&lt;branch&gt;". Read through
        /// FileVersionInfo rather than loading the assembly: this runs against a build that may
        /// target a different framework than SkylineNightly itself.
        /// </summary>
        private string ResolveBranchUrlFromInstalledTester()
        {
            var testerDll = Path.Combine(_skylineTesterDir, "SkylineTester Files", "SkylineTester.dll");
            var productVersion = FileVersionInfo.GetVersionInfo(testerDll).ProductVersion;
            // A branch name contains '/', so it cannot be the last dot-separated token of a
            // version string; ".branch." delimits it instead of a plain split.
            var branchIndex = productVersion?.IndexOf(BRANCH_MARKER, StringComparison.Ordinal) ?? -1;
            if (branchIndex < 0)
                return null;
            var branch = productVersion.Substring(branchIndex + BRANCH_MARKER.Length);
            return branch.Equals("master")
                ? GIT_MASTER_URL
                : GIT_BRANCHES_URL + branch; // Looks like https://github.com/ProteoWizard/pwiz/tree/Skyline/skyline_9_7
        }

        private string DownloadSkylineTester(string skylineTesterZipPath)
        {
            // Fetch the token once up front: fails fast on a misconfigured machine (rather
            // than getting silently retried for the two hours of the loop below) and pins
            // the token value for the whole run, so behavior is consistent even if the
            // env var were to change mid-run.
            var token = TeamCityNightlyAuth.GetRequiredToken();

            // Download most recent build of SkylineTester.
            int attempts = CalcAllowedRetries(120); // Retry for up to two hours
            var useLastSuccessfulInsteadOfLastFinished = false;
            string failedReason = "Unable to download SkylineTester";
            for (int i = 0; i < attempts; i++)
            {
                try
                {
                    DownloadSkylineTester(skylineTesterZipPath, _runSpec.Branch, useLastSuccessfulInsteadOfLastFinished, token);
                }
                catch (Exception ex)
                {
                    failedReason = "Unable to download SkylineTester";

                    // After 30 minutes, start trying for lastSuccessful build instead
                    useLastSuccessfulInsteadOfLastFinished = i > CalcAllowedRetries(30);
                    if (useLastSuccessfulInsteadOfLastFinished)
                    {
                        Log("Exception while downloading SkylineTester: " + ex.Message +
                            " (TeamCity outage? Retrying every 60 seconds for an additional 90 minutes, attempting download of lastSuccessful build instead of lastFinished.)");
                    }
                    else
                    {
                        Log("Exception while downloading SkylineTester: " + ex.Message +
                            " (Retrying every 60 seconds for 30 minutes.)");
                    }

                    WaitForRetry();
                    continue;
                }

                // Install SkylineTester.
                if (!InstallSkylineTester(skylineTesterZipPath, _skylineTesterDir))
                {
                    throw new IOException("SkylineTester installation failed.");
                }

                try
                {
                    // Delete zip file.
                    Log("Delete zip file " + skylineTesterZipPath);
                    File.Delete(skylineTesterZipPath);

                    // Figure out which branch we're working in - the downloaded SkylineTester zip tells us.
                    return ResolveBranchUrl();   // success
                }
                catch (Exception ex)
                {
                    failedReason = "Unable to identify branch from the downloaded SkylineTester";

                    Log("Exception while unzipping SkylineTester: " + ex.Message +
                        " (Probably still being built, will retry every 60 seconds for 30 minutes.)");

                    WaitForRetry();
                }
            }

            throw new IOException(failedReason);
        }

        private void DownloadSkylineTester(string skylineTesterZip, Branch branch, bool desperate, string token)
        {
            var isRelease = branch == Branch.release;
            var isIntegration = branch == Branch.integration;
            // Always the branch's own build, whatever SKYLINE_NIGHTLY_BRANCH says: that variable chooses the
            // SkylineNightly a machine runs, and SkylineNightly has to drive every branch's SkylineTester
            var branchType = (isRelease || isIntegration) ? "" : "?branch=master"; // TC has a config just for release branch, and another for integration branch, but main config builds pull requests, other branches etc
            var buildType = isIntegration ? TEAM_CITY_BUILD_TYPE_64_INTEGRATION : isRelease ? TEAM_CITY_BUILD_TYPE_64_RELEASE : TEAM_CITY_BUILD_TYPE_64_MASTER;

            string zipFileLink = TeamCityNightlyAuth.GetArtifactUrl(buildType, SKYLINETESTER_ZIP_NAME, branchType, desperate);
            if (desperate)
            {
                Log("In retry, download possibly stale (\".lastSuccessful\" rather than \".lastFinished\") SkylineTester zip file as " + zipFileLink);
            }
            else
            {
                Log("Download SkylineTester zip file as " + zipFileLink);
            }
            TeamCityNightlyAuth.DownloadArtifact(zipFileLink, skylineTesterZip, token); // N.B. depending on caller to do try/catch
        }

        private bool InstallSkylineTester(string skylineTesterZip, string skylineTesterDir)
        {
            using var zipFile = new ZipFile(skylineTesterZip);

            try
            {
                Log("Unzip SkylineTester");
                zipFile.ExtractAll(skylineTesterDir, ExtractExistingFileAction.OverwriteSilently);
            }
            catch (Exception e)
            {
                Log("Error attempting to unzip SkylineTester: " + e);
                return false;
            }

            return true;
        }

        private string WaitForSkylineTester(Process skylineTesterProcess, LogFileMonitor logMonitor, double durationHours)
        {
            // Calculate end time: convert to UTC, add the duration, then convert back to local time.
            // Conversion to UTC before adding the duration avoids DST issues.
            var endTime = skylineTesterProcess.StartTime.ToUniversalTime().AddHours(durationHours).ToLocalTime();
            var originalEndTime = endTime;
            while (DateTime.Now < endTime.AddMinutes(30))
            {
                if (skylineTesterProcess.HasExited)
                {
                    if (skylineTesterProcess.ExitCode == 0xDEAD)
                    {
                        // User killed, don't post
                        return Log(SkylineTesterStoppedByUser);
                    }

                    Log("SkylineTester finished");
                    return string.Empty;    // Success
                }

                endTime = CheckForHang(logMonitor, endTime, originalEndTime);

                Thread.Sleep(1000);
            }

            SaveErrorScreenshot();
            return Log("SkylineTester has exceeded its " + durationHours + " hour runtime.  You should investigate.");
        }

        private DateTime CheckForHang(LogFileMonitor logMonitor, DateTime endTime, DateTime originalEndTime)
        {
            if (endTime == originalEndTime)
            {
                if (logMonitor.IsHang)
                {
                    var now = DateTime.Now;
                    if (9 <= now.Hour && now.Hour < 17)
                    {
                        // between 9am-5pm, set end time to 4 hours from now (unless scheduled end is already 4+ hours from now)
                        var newEndTime = DateTime.Now.AddHours(4);
                        if (newEndTime > originalEndTime && SetEndTime(newEndTime))
                            endTime = newEndTime;
                    }
                    else
                    {
                        // extend the end time until 12pm to give us more time to attach a debugger
                        var newEndTime = originalEndTime.AddHours(16);
                        newEndTime = new DateTime(newEndTime.Year, newEndTime.Month, newEndTime.Day, 12, 0, 0);
                        if (SetEndTime(newEndTime))
                            endTime = newEndTime;
                    }
                }
            }
            else if (!logMonitor.IsHang)
            {
                // If we get here, we've already extended the end time due to a hang and log file is now being modified again.
                DateTime newEndTime;
                if (logMonitor.IsDebugger)
                {
                    // Assume that the log file is being modified because someone has taken manual action, and extend the end time further
                    // to prevent SkylineTester from being killed while someone is looking at it.
                    newEndTime = originalEndTime.AddDays(2);
                }
                else
                {
                    // SkylineTester continued without a debugger being attached. Restore original end time.
                    newEndTime = originalEndTime;
                    var min = DateTime.Now.AddMinutes(1);
                    if (newEndTime <= min)
                        newEndTime = min;
                }

                if (endTime != newEndTime && SetEndTime(newEndTime))
                    endTime = newEndTime;
            }

            return endTime;
        }

        /// <summary>
        /// Parses a nightly log into the XML that gets posted, and returns the run it came from: the
        /// branch from the clone command's working directory, the run type from the key phrases
        /// TestRunner logs (see "# Perf tests" and "# Leak checking only" in TestRunner's Program.cs).
        /// </summary>
        public RunSpec Parse(string logFile = null, bool parseOnlyNoXmlOut = false)
        {
            if (logFile == null)
                logFile = GetLatestLog();
            if (logFile == null || !File.Exists(logFile))
                throw new Exception(string.Format("cannot locate {0}", logFile ?? "current log"));
            var log = File.ReadAllText(logFile);
            var parsedDuration = TargetDuration;

            // Extract log start time from log contents
            var reStartTime = new Regex(@"\n\# Nightly started (.*)\r\n", RegexOptions.Compiled); // As in "# Nightly started Thursday, May 12, 2016 8:00 PM"
            var reStoppedTime = new Regex(@"\n\# Stopped (.*)\r\n");
            var stMatch = reStartTime.Match(log);
            if (stMatch.Success)
            {
                var dateTimeStr = stMatch.Groups[1].Value;
                if (DateTime.TryParse(dateTimeStr, out _startTime))
                {
                    _startTime = DateTime.SpecifyKind(_startTime, DateTimeKind.Local);
                }
            }
            var endMatch = reStoppedTime.Match(log);
            if (endMatch.Success)
            {
                var dateTimeEnd = endMatch.Groups[1].Value;
                if (DateTime.TryParse(dateTimeEnd, out var endTime))
                {
                    endTime = DateTime.SpecifyKind(endTime, DateTimeKind.Local);
                    parsedDuration = endTime.ToUniversalTime() - _startTime.ToUniversalTime();
                }
            }

            // Extract all test lines.
            var testCount = ParseTests(log);

            // Extract failures.
            ParseFailures(log);

            // Extract leaks.
            ParseLeaks(log);

            // A build that stopped before any test ran
            if (testCount == 0)
                AddBuildFailure(log);

            var runType = log.Contains("# Perf tests") ? RunType.perf
                : log.Contains("# Leak checking only") ? RunType.leak
                : RunType.standard;
            if (runType == RunType.leak)
                CheckLeakSweepComplete(log);
            // TestRunner logs the key phrases, so a build that stopped leaves none: post its failure
            // with the run that was asked for, where its absence would otherwise show
            else if (testCount == 0 && _runSpec != null)
                runType = _runSpec.RunType;
            // The working directory in the clone command names the branch (see RunSpec.ShortName)
            var matchBranch = new Regex(@"git\.exe.*clone.*-b.*SkylineTesterForNightly_([a-z]+)").Match(log);
            var branch = !matchBranch.Success ? Branch.master
                : Equals("integration", matchBranch.Groups[1].Value) ? Branch.integration
                : Equals("release", matchBranch.Groups[1].Value) ? Branch.release
                : Branch.master;

            var machineName = Environment.MachineName;
            // Get machine name from logfile name, in case it's not from this machine
            var reMachineName = new Regex(@"(.*)_\d+\-\d+\-\d+_\d+\-\d+\-\d+\.\w+", RegexOptions.Compiled); // As in "NATBR-LAB-PC_2016-05-12_20-00-19.log"
            var mnMatch = reMachineName.Match(Path.GetFileName(logFile));
            if (mnMatch.Success)
            {
                machineName = mnMatch.Groups[1].Value.ToUpperInvariant();
            }

            // See if we can parse revision info from the log
            string revisionInfo = null;
            string gitHash = null;
            // Checked out revision 9708.
            var reRevision = new Regex(@"\nChecked out revision (.*)\.\r\n", RegexOptions.Compiled); // As in "Checked out revision 9708."
            var revMatch = reRevision.Match(log);
            if (revMatch.Success)
            {
                revisionInfo = revMatch.Groups[1].Value;
                gitHash = "(svn)";
            }
            else // Look for log message where we emit our build ID
            {
                // look for build message like "ProteoWizard 3.0.18099.a0147f2 x64 AMD64"
                reRevision = new Regex(@"\nProteoWizard \d+\.\d+\.([^ ]*)\.([^ ]*).*\r\n", RegexOptions.Compiled); 
                revMatch = reRevision.Match(log);
                if (revMatch.Success)
                {
                    revisionInfo = revMatch.Groups[1].Value;
                    gitHash = revMatch.Groups[2].Value;
                }
            }

            _nightly["id"] = machineName;
            _nightly["os"] = Environment.OSVersion;
            var buildroot = ParseBuildRoot(log);
            _nightly["revision"] = revisionInfo ?? GetRevision(buildroot);
            _nightly["git_hash"] = gitHash ?? GitCommand(buildroot, @"rev-parse --short HEAD");
            _nightly["start"] = _startTime;
            int durationMinutes = (int)parsedDuration.TotalMinutes;
            // Round down or up by 1 minute to report even hours in this common case
            if (durationMinutes % 60 == 1)
                durationMinutes--;
            else if (durationMinutes % 60 == 59)
                durationMinutes++;
            _nightly["duration"] = durationMinutes;
            _nightly["testsrun"] = testCount;
            _nightly["failures"] = _failures.Count;
            _nightly["leaks"] = _leaks.Count;

            // Save XML file.
            if (!parseOnlyNoXmlOut)
            {
                var xmlFile = Path.ChangeExtension(logFile, ".xml");
                File.WriteAllText(xmlFile, _nightly.ToString());
            }
            return new RunSpec(branch, runType);
        }

        private class TestLogLineProperties
        {
            private enum EndType { heaps, handles, old, none }

            private static Regex END_TEST_OLD = new Regex(@" \d+ failures, ([\.\d]+)/([\.\d]+) MB, (\d+) sec\.\r\n", RegexOptions.Compiled);
            private static Regex END_TEST_HANDLES = new Regex(@" \d+ failures, ([\.\d]+)/([\.\d]+) MB, ([\.\d]+)/([\.\d]+) handles, (\d+) sec\.\r\n", RegexOptions.Compiled);
            private static Regex END_TEST_HEAPS = new Regex(@" \d+ failures, ([\.\d]+)/([\.\d]+)/([\.\d]+) MB, ([\.\d]+)/([\.\d]+) handles, (\d+) sec\.\r\n", RegexOptions.Compiled);

            private Match _startMatch;
            private Match _endMatch;
            private EndType _endMatchType;

            public TestLogLineProperties(Match startMatch, string log)
            {
                _startMatch = startMatch;
                _endMatchType = FindEndMatch(log);
            }

            private static EndType LAST_BEST_END_TYPE = EndType.none;

            private EndType FindEndMatch(string log)
            {
                var regexes = new[] { END_TEST_HEAPS, END_TEST_HANDLES, END_TEST_OLD };
                int beyondSart = _startMatch.Index + _startMatch.Length;
                // First see if the last matching type matches within this line
                if (LAST_BEST_END_TYPE != EndType.none)
                {
                    var match = regexes[(int)LAST_BEST_END_TYPE].Match(log, beyondSart);
                    int nextNewline = log.IndexOf('\n', beyondSart);
                    if (match.Success && match.Index < nextNewline)
                    {
                        _endMatch = match;
                        return LAST_BEST_END_TYPE;
                    }
                }
                // Enumerate through possible formats, starting with the most recent first
                Match bestMatch = null;
                var bestEndType = EndType.none;
                for (int i = 0; i < regexes.Length; i++)
                {
                    var match = regexes[i].Match(log, beyondSart);
                    // The closest matching type is the best. Otherwise there may be a match many lines away.
                    if (match.Success && (bestMatch == null || bestMatch.Index > match.Index))
                    {
                        bestMatch = match;
                        bestEndType = (EndType) i;
                    }
                }

                if (bestMatch != null)
                {
                    _endMatch = bestMatch;
                    LAST_BEST_END_TYPE = bestEndType;
                }

                return bestEndType;
            }

            public string Timestamp { get { return _startMatch.Groups[1].Value; } }
            public string PassId { get { return _startMatch.Groups[2].Value; } }
            public string TestId { get { return _startMatch.Groups[3].Value; } }
            public string Name { get { return _startMatch.Groups[4].Value; } }
            public string Language { get { return _startMatch.Groups[5].Value; } }

            public string Managed { get { return _endMatch.Groups[1].Value; } }
            public string Heaps { get { return _endMatchType == EndType.heaps ? _endMatch.Groups[2].Value : null; } }
            public string Total { get { return _endMatch.Groups[_endMatchType == EndType.heaps ? 3 : 2].Value; } }
            public string UserGdiHandles { get { return _endMatchType != EndType.old ? _endMatch.Groups[_endMatch.Groups.Count-3].Value : null; } }
            public string TotalHandles { get { return _endMatchType != EndType.old ? _endMatch.Groups[_endMatch.Groups.Count-2].Value : null; } }
            public string Duration { get { return _endMatch.Groups[_endMatch.Groups.Count-1].Value; } }

            public bool IsEnded
            {
                get
                {
                    return _endMatchType != EndType.none &&
                           !string.IsNullOrEmpty(Managed) &&
                           !string.IsNullOrEmpty(Total) &&
                           !string.IsNullOrEmpty(Duration);
                }
            }
        }

        private int ParseTests(string log, bool storeXml = true)
        {
            // Expecting:
            // <time> <pass> <test-name> <language> [test-output]<failure-count> failures, <memory-counts> MB, <handle-counts> handles, <seconds> secs.
            // Match first 4 elements and the trailing space
            var startTest = new Regex(@"\r\n\[(\d\d:\d\d)\] +(\d+).(\d+) +(\S+) +\((\w\w)\) ", RegexOptions.Compiled);

            string lastPass = null;
            int testCount = 0;
            for (var startMatch = startTest.Match(log); startMatch.Success; startMatch = startMatch.NextMatch())
            {
                var lineProperties = new TestLogLineProperties(startMatch, log);

                if (!lineProperties.IsEnded)
                    continue;

                if (lastPass != lineProperties.PassId)
                {
                    lastPass = lineProperties.PassId;
                    if (storeXml)
                    {
                        _pass = _nightly.Append("pass");
                        _pass["id"] = lineProperties.PassId;
                    }
                }

                if (storeXml)
                {
                    var test = _pass.Append("test");
                    test["id"] = lineProperties.TestId;
                    test["name"] = lineProperties.Name;
                    test["language"] = lineProperties.Language;
                    test["timestamp"] = lineProperties.Timestamp;
                    test["duration"] = lineProperties.Duration;
                    test["managed"] = lineProperties.Managed;
                    if (!string.IsNullOrEmpty(lineProperties.Heaps))
                        test["committed"] = lineProperties.Heaps;
                    test["total"] = lineProperties.Total;
                    if (!string.IsNullOrEmpty(lineProperties.UserGdiHandles))
                        test["user_gdi"] = lineProperties.UserGdiHandles;
                    if (!string.IsNullOrEmpty(lineProperties.TotalHandles))
                        test["handles"] = lineProperties.TotalHandles;
                }

                testCount++;
            }
            return testCount;
        }

        /// <summary>
        /// A leak checking run must get through every test at least once, or the tail of the
        /// alphabet is never leak-checked on that machine. That is easy to miss on the results
        /// page, so a run that never logged its first sweep complete is reported as a failure.
        /// </summary>
        private void CheckLeakSweepComplete(string log)
        {
            if (log.Contains("# Pass 1 sweep 1 complete."))
                return;
            var failure = _failures.Append("failure");
            failure["name"] = "LeakCheckingIncomplete";
            failure["timestamp"] = _startTime.ToString("HH:mm", CultureInfo.InvariantCulture);
            failure["pass"] = "1";
            failure["test"] = "0";
            failure["language"] = "en";
            failure.Set(Environment.NewLine +
                        "Leak checking did not get through every test once before the run was stopped. " +
                        "This machine is too slow for a leak checking run of this length: schedule it as a standard run instead." +
                        Environment.NewLine);
        }

        /// <summary>
        /// A build that stopped is reported as a failure, so the results page says why the machine
        /// ran no tests. Without one there is nothing to post, and the machine just appears to be
        /// missing.
        /// </summary>
        private void AddBuildFailure(string log)
        {
            var description = BuildFailure.Describe(log);
            if (description == null)
                return;
            var failure = _failures.Append("failure");
            failure["name"] = "BuildFailed";
            failure["timestamp"] = _startTime.ToString("HH:mm", CultureInfo.InvariantCulture);
            failure["pass"] = "0";
            failure["test"] = "0";
            failure["language"] = "en";
            // Any other character XML cannot carry would make Post fail to read the XML back
            failure.Set(Environment.NewLine + ReplaceInvalidXmlChars(description) + Environment.NewLine);
        }

        private void ParseFailures(string log)
        {
            var startFailure = new Regex(@"\r\n!!! (\S+) FAILED\r\n", RegexOptions.Compiled);
            var endFailure = new Regex(@"\r\n!!!\r\n", RegexOptions.Compiled);
            var failureTest = new Regex(@"\r\n\[(\d\d:\d\d)\] +(\d+).(\d+) +(\S+)\s+\(+(\S+)\)",
                RegexOptions.Compiled | RegexOptions.RightToLeft);

            for (var startMatch = startFailure.Match(log); startMatch.Success; startMatch = startMatch.NextMatch())
            {
                var name = startMatch.Groups[1].Value;
                var endMatch = endFailure.Match(log, startMatch.Index);
                var failureTestMatch = failureTest.Match(log, startMatch.Index);
                var timestamp = failureTestMatch.Groups[1].Value;
                var passId = failureTestMatch.Groups[2].Value;
                var testId = failureTestMatch.Groups[3].Value;
                var language = failureTestMatch.Groups[5].Value;
                if (string.IsNullOrEmpty(passId) || string.IsNullOrEmpty(testId))
                    continue;
                var failureDescription = log.Substring(startMatch.Index + startMatch.Length,
                    endMatch.Index - startMatch.Index - startMatch.Length);
                var failure = _failures.Append("failure");
                failure["name"] = name;
                failure["timestamp"] = timestamp;
                failure["pass"] = passId;
                failure["test"] = testId;
                failure["language"] = language;
                failure.Set(Environment.NewLine + failureDescription + Environment.NewLine);
            }
        }

        private void ParseLeaks(string log)
        {
            // Leaks in Private Bytes
            var leakPattern = new Regex(@"!!! (\S+) LEAKED ([0-9.]+) bytes", RegexOptions.Compiled);
            for (var match = leakPattern.Match(log); match.Success; match = match.NextMatch())
            {
                var leak = _leaks.Append("leak");
                leak["name"] = match.Groups[1].Value;
                leak["bytes"] = match.Groups[2].Value;
            }
            // Leaks in Process and Managed Heaps
            var leakTypePattern = new Regex(@"!!! (\S+) LEAKED ([0-9.]+) ([^ ]*) bytes", RegexOptions.Compiled);
            for (var match = leakTypePattern.Match(log); match.Success; match = match.NextMatch())
            {
                var leak = _leaks.Append("leak");
                leak["name"] = match.Groups[1].Value;
                leak["bytes"] = match.Groups[2].Value;
                leak["type"] = match.Groups[3].Value;
            }
            // Handle leaks
            var leakHandlesPattern = new Regex(@"!!! (\S+) HANDLE-LEAKED ([.0-9]+) (\S+)", RegexOptions.Compiled);
            for (var match = leakHandlesPattern.Match(log); match.Success; match = match.NextMatch())
            {
                var leak = _leaks.Append("leak");
                leak["name"] = match.Groups[1].Value;
                leak["handles"] = match.Groups[2].Value;
                leak["type"] = match.Groups[3].Value;
            }
        }

        private string ParseBuildRoot(string log)
        {
            // Look for:  > "C:\Program Files\Git\cmd\git.exe" clone "https://github.com/ProteoWizard/pwiz" "C:\Nightly\SkylineTesterForNightly_trunk\pwiz"
            var brPattern = new Regex(@".*"".*git\.exe"" clone "".*"" ""(.*)""", RegexOptions.Compiled);
            var match = brPattern.Match(log);
            if (!match.Success)
            {
                brPattern = new Regex(@"Deleting Build directory\.\.\.\r\n\> rmdir /s ""(\S+)""", RegexOptions.Compiled);
                match = brPattern.Match(log);
            }
            if (match.Success)
            {
                return match.Groups[1].Value;
            }
            return PwizDir;
        }

        /// <summary>
        /// Post the latest results to the server, or the given run's XML, with that run's log.
        /// </summary>
        public string Post(RunSpec runSpec, string xmlFile = null)
        {
            string logFile;
            if (xmlFile == null)
            {
                logFile = GetLatestLog();
                if (logFile == null)
                    return string.Empty;
                xmlFile = Path.ChangeExtension(logFile, ".xml");
            }
            else
            {
                // The log of the run being posted, not the newest log: posting an earlier run's XML must not carry
                // the latest run's log, from which the server reads the last test and would report a hang in it.
                logFile = Path.ChangeExtension(xmlFile, ".log");
            }

            var xml = File.ReadAllText(xmlFile);
            if (File.Exists(logFile))
            {
                var log = File.ReadAllText(logFile);
                var hangReport = GetHangReportPath(logFile);
                if (File.Exists(hangReport))
                    log += File.ReadAllText(hangReport);
                XDocument doc = XDocument.Parse(xml);
                if (doc.Root != null)
                {
                    try
                    {
                        doc.Root.Add(new XElement("Log", ReplaceInvalidXmlChars(log)));
                        xml = doc.ToString();
                    }
                    catch (Exception e)
                    {
                        Xml.ShowXmlExceptionDetailsAndDie(e, log);
                    }
                }
            }
            else
            {
                Log(string.Format("No log {0} to post with the results", logFile));
            }

            // A run with no tests is posted only for its failures, such as a build that stopped
            if (string.IsNullOrEmpty(xml) || (!xml.Contains("<test id") && !xml.Contains("<failure ")))
            {
                return @"No tests found in log. No results posted";
            }

            // Post to server.
            var url = GetResultsUrl(runSpec);
            var result = PostToLink(url, xml, xmlFile);
            var resultParts = result.ToLower().Split(':');
            if (resultParts.Length == 2 && resultParts[0].Contains("success") && resultParts[1].Contains("true"))
                result = string.Empty;
            return result;
        }

        /// <summary>
        /// The skyline.ms folder that receives a run's results: one per branch and run type, except
        /// that the pre-split combined run posts with the standard runs of its branch.
        /// </summary>
        private static string GetResultsUrl(RunSpec runSpec)
        {
            switch (runSpec.Branch)
            {
                case Branch.integration:
                    return runSpec.IsPerf ? LABKEY_INTEGRATION_PERF_URL
                        : runSpec.RunType == RunType.leak ? LABKEY_INTEGRATION_LEAK_URL
                        : LABKEY_INTEGRATION_URL;
                case Branch.release:
                    return runSpec.IsPerf ? LABKEY_RELEASE_PERF_URL
                        : runSpec.RunType == RunType.leak ? LABKEY_RELEASE_LEAK_URL
                        : LABKEY_RELEASE_URL;
                default:
                    return runSpec.IsPerf ? LABKEY_PERF_URL
                        : runSpec.RunType == RunType.leak ? LABKEY_LEAK_URL
                        : LABKEY_URL;
            }
        }

        public string GetLatestLog()
        {
            return GetLatestLog(_logDir);
        }

        /// <summary>
        /// Where <see cref="LogFileMonitor"/> writes the hang report for a run's log. Not a ".log"
        /// file, so <see cref="GetLatestLog(string)"/> never mistakes it for a run's log.
        /// </summary>
        public static string GetHangReportPath(string logFile)
        {
            return Path.ChangeExtension(logFile, ".hang.txt");
        }

        public static string GetLatestLog(string logDir)
        {
            var directory = new DirectoryInfo(logDir);
            var logFile = directory.GetFiles()
                .Where(f => f.Name.StartsWith(Environment.MachineName) && f.Name.EndsWith(".log"))
                .OrderByDescending(f => f.LastWriteTime)
                .FirstOrDefault();
            return logFile == null ? null : logFile.FullName;
        }

        /// <summary>
        /// Post data to the given link URL.
        /// </summary>
        private string PostToLink(string link, string postData, string filePath)
        {
            var errmessage = string.Empty;
            Log("Posting results to " + link);
            for (var retry = 5; retry > 0; retry--)
            {
                try
                {
                    using (var client = CreateLabKeyClient(LogFileName, TimeSpan.FromSeconds(100)))
                    using (var content = new MultipartFormDataContent())
                    {
                        var xmlPart = new ByteArrayContent(Encoding.UTF8.GetBytes(postData));
                        xmlPart.Headers.ContentType = new MediaTypeHeaderValue("text/xml");
                        // Built by hand to keep the wire format the server has always received.
                        // ContentDispositionHeaderValue leaves values unquoted unless they are quoted here, and
                        // the Add(content, name, fileName) overload also adds a filename* parameter.
                        xmlPart.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
                        {
                            Name = "\"xml_file\"",
                            FileName = "\"" + (filePath != null ? Path.GetFileName(filePath) : "xml_file") + "\""
                        };
                        content.Add(xmlPart);
                        var request = new HttpRequestMessage(HttpMethod.Post, link) { Version = HttpVersion.Version10, Content = content };
                        using (var response = client.SendAsync(request).GetAwaiter().GetResult())
                        {
                            response.EnsureSuccessStatusCode();
                            return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        }
                    }
                }
                catch (Exception e)
                {
                    Log(errmessage = e.ToString());
                }
                if (retry > 1)
                {
                    Thread.Sleep(30000);
                    Log("Retrying post");
                }
            }
            Log(errmessage = "Failed to post results: " + errmessage); 
            return errmessage;
        }

        public static string SendEmailNotification(string to, string subject, string message)
        {
            var postParams = new List<string>();
            if (!string.IsNullOrEmpty(to))
                postParams.Add("to=" + Uri.EscapeDataString(to));
            if (!string.IsNullOrEmpty(subject))
                postParams.Add("subject=" + Uri.EscapeDataString(subject));
            if (!string.IsNullOrEmpty(message))
                postParams.Add("message=" + Uri.EscapeDataString(message));
            var postData = Encoding.ASCII.GetBytes(string.Join("&", postParams));
            for (var retry = 5; retry > 0; retry--)
            {
                try
                {
                    using (var client = CreateLabKeyClient(null, TimeSpan.FromSeconds(30)))
                    using (var content = new ByteArrayContent(postData))
                    {
                        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
                        using (var response = client.PostAsync(LABKEY_EMAIL_NOTIFICATION_URL, content).GetAwaiter().GetResult())
                        {
                            response.EnsureSuccessStatusCode();
                            return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        }
                    }
                }
                catch (Exception)
                {
                    // We will retry
                }
                if (retry > 1)
                    Thread.Sleep(30000);
            }
            return null;
        }

        private static string GetNightlyDir()
        {
            var nightlyDir = Settings.Default.NightlyFolder;
            return Path.IsPathRooted(nightlyDir)
                ? nightlyDir
                // Kept for backward compatibility, but we don't allow this anymore, because the Documents
                // folder is a terrible place to be running these high-use, nightly tests from.
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), nightlyDir);
        }

        private static string GitCommand(string workingdir, string cmd)
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var exe = Path.Combine(programFiles, @"Git\cmd\git.exe");
            Process git = new Process
            {
                StartInfo =
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    FileName = exe,
                    WorkingDirectory = workingdir,
                    Arguments = cmd,
                    CreateNoWindow = true
                }
            };
            git.Start();
            var gitOutput = git.StandardOutput.ReadToEnd();
            git.WaitForExit();
            return gitOutput.Trim();
        }

        /// <summary>
        /// The revision for a run whose log has no version banner, as when the build stopped before
        /// printing it. Computed the way the banner's is, because skyline.ms rejects a run without a
        /// numeric revision.
        /// </summary>
        private string GetRevision(string pwizDir)
        {
            var revision = BuildFailure.RevisionFromCommitDate(GitCommand(pwizDir, @"log -1 --format=%ci HEAD"));
            return revision ?? "unknownDate." + GitCommand(pwizDir, @"rev-parse --short HEAD");
        }

        /// <summary>
        /// Delete a file or directory, with quite a lot of retry on the expectation that 
        /// it's probably the TortoiseGit windows explorer icon plugin getting in your way
        /// </summary>
        private void Delete(string fileOrDir)
        {
            for (var i = 5; i >0; i--)
            {
                try
                {
                    DeleteRecursive(fileOrDir);
                    break;
                }
                catch (Exception ex)
                {
                    if (i == 1)
                        throw;
                    Log("Retrying failed delete of " + fileOrDir + ": " + ex.Message);
                    var random = new Random();
                    Thread.Sleep(1000 + random.Next(0, 5000)); // A little stutter-step to avoid unlucky sync with TortoiseGit icon update
                }
            }
        }

        private void DeleteRecursive(string fileOrDir)
        {
            if (File.Exists(fileOrDir))
            {
                File.SetAttributes(fileOrDir, FileAttributes.Normal);   // Protect against failing on read-only files
                File.Delete(fileOrDir);
            }
            else if (Directory.Exists(fileOrDir))
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(fileOrDir))
                {
                    DeleteRecursive(entry);
                }
                Directory.Delete(fileOrDir, true);
            }
        }

        private string Log(string message)
        {
            Log(LogFileName, message);
            return message;
        }

        public static string Log(string logFileName, string message)
        {
            var time = DateTime.Now;
            var timestampedMessage = string.Format(
                "[{0}:{1}:{2}] {3}",
                time.Hour.ToString("D2"),
                time.Minute.ToString("D2"),
                time.Second.ToString("D2"),
                message);
            if (!string.IsNullOrEmpty(logFileName))
            {
                lock (_logLock)
                {
                    File.AppendAllText(logFileName, timestampedMessage + Environment.NewLine);
                }
            }
            return timestampedMessage;
        }

        private string QuitWithError(string message)
        {
            SaveErrorScreenshot();
            Finish("Quit with error", message);
            return message;
        }

        private void SaveErrorScreenshot()
        {
            // Capture the screen in hopes of finding exception dialogs etc
            // From http://stackoverflow.com/questions/362986/capture-the-screen-into-a-bitmap

            try
            {
                foreach (var screen in Screen.AllScreens) // Handle multi-monitor
                {
                    // Create a new bitmap.
                    using (var bmpScreenshot = new Bitmap(screen.Bounds.Width, screen.Bounds.Height, PixelFormat.Format32bppArgb))
                    {
                        // Create a graphics object from the bitmap.
                        using (var gfxScreenshot = Graphics.FromImage(bmpScreenshot))
                        {
                            // Take the screenshot from the upper left corner to the right bottom corner.
                            gfxScreenshot.CopyFromScreen(screen.Bounds.X, screen.Bounds.Y,
                                0, 0, screen.Bounds.Size, CopyPixelOperation.SourceCopy);

                            // Save the screenshot
                            const string basename = "SkylineNightly_error_screenshot";
                            const string ext = ".png";
                            var fileScreenshot = Path.Combine(GetNightlyDir(), basename + ext);
                            for (var retry = 0; File.Exists(fileScreenshot); retry++)
                                fileScreenshot = Path.Combine(GetNightlyDir(), basename + "_" + retry + ext);
                            bmpScreenshot.Save(fileScreenshot, ImageFormat.Png);
                            Log("Diagnostic screenshot saved to \"" + fileScreenshot + "\"");
                        }
                    }
                }
            }
            catch (Exception x)
            {
                Log("Could not create diagnostic screenshot: got exception \"" + x.Message + "\"");
            }
        }

        /// <summary>
        /// Creates an <see cref="HttpClient"/> holding a skyline.ms session, with the CSRF header LabKey requires on a POST.
        /// </summary>
        private static HttpClient CreateLabKeyClient(string logFileName, TimeSpan timeout)
        {
            var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), UseDefaultCredentials = true };
            var client = new HttpClient(handler) { Timeout = timeout };
            try
            {
                using (var response = client.GetAsync(LABKEY_HOME_URL).GetAwaiter().GetResult())
                    response.EnsureSuccessStatusCode();
                var csrf = handler.CookieContainer.GetCookies(new Uri(LABKEY_HOME_URL))[LABKEY_CSRF];
                if (csrf != null)
                {
                    // The server set a cookie called X-LABKEY-CSRF. Send its value back as a header on the POST.
                    client.DefaultRequestHeaders.Add(LABKEY_CSRF, csrf.Value);
                }
                else
                {
                    Log(logFileName, @"CSRF token not found.");
                }
                return client;
            }
            catch (Exception e)
            {
                client.Dispose();
                throw new IOException(@"Error establishing a session and getting a CSRF token", e);
            }
        }

        // Must match NightlyListener.PIPE_NAME in SkylineTester's TabNightly.cs
        private const string END_TIME_PIPE_NAME = "SkylineNightly.SetEndTime";
        private const int END_TIME_PIPE_CONNECT_MSEC = 1000;
        // SkylineTester replies after changing its stop timer on its UI thread, which may be busy
        private const int END_TIME_PIPE_REPLY_MSEC = 10000;

        private static readonly ChannelFactory<IEndTimeSetter> END_TIME_SETTER_FACTORY =
            new ChannelFactory<IEndTimeSetter>(new NetNamedPipeBinding(), new EndpointAddress("net.pipe://localhost/Nightly/SetEndTime"));

        /// <summary>
        /// Sets the end time of an already running nightly run (e.g. on a hang, to give someone time to
        /// attach a debugger). A .NET 10 SkylineTester listens on a plain named pipe; a .NET Framework
        /// SkylineTester (the release branch until it moves to .NET 10) hosts a WCF endpoint instead.
        /// WCF is tried first: with no endpoint it fails at once, while the pipe waits out its connect
        /// timeout, and failed attempts are retried every second.
        /// </summary>
        public bool SetEndTime(DateTime endTime)
        {
            string result;
            var wcfError = TrySetEndTimeByWcf(endTime);
            if (wcfError == null)
            {
                result = "OK (WCF)";
            }
            else
            {
                var pipeError = TrySetEndTimeByPipe(endTime);
                result = pipeError == null
                    ? "OK (pipe)"
                    : string.Format("WCF: {0} pipe: {1}", wcfError, pipeError);
            }
            Log(string.Format("Setting nightly end time to {0} {1}: {2}",
                endTime.ToShortDateString(), endTime.ToShortTimeString(), result));
            return result.StartsWith("OK");
        }

        private static string TrySetEndTimeByPipe(DateTime endTime)
        {
            // One deadline for the write and the reply, so that a server which accepts the connection
            // and then neither reads nor replies cannot block this. Asynchronous (overlapped), so that
            // canceling really ends a pending write or read.
            using var deadline = new CancellationTokenSource(END_TIME_PIPE_REPLY_MSEC);
            try
            {
                using var client = new NamedPipeClientStream(".", END_TIME_PIPE_NAME, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                client.Connect(END_TIME_PIPE_CONNECT_MSEC);
                var request = Encoding.UTF8.GetBytes(
                    endTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) + "\n");
                client.WriteAsync(request, 0, request.Length, deadline.Token).Wait();
                using var reader = new StreamReader(client, Encoding.UTF8, false, 1024, true);
                var reply = reader.ReadLineAsync(deadline.Token).AsTask().Result;
                return Equals(reply, "OK") ? null : reply ?? "No reply";
            }
            catch (Exception) when (deadline.IsCancellationRequested)
            {
                return string.Format("No reply in {0} seconds", END_TIME_PIPE_REPLY_MSEC / 1000);
            }
            catch (Exception x)
            {
                return x.Message;
            }
        }

        private static string TrySetEndTimeByWcf(DateTime endTime)
        {
            try
            {
                END_TIME_SETTER_FACTORY.CreateChannel().SetEndTime(endTime);
                return null;
            }
            catch (Exception x)
            {
                return x.Message;
            }
        }

        // Allows SkylineNightly to change the stop time of a nightly run via IPC
        [ServiceContract]
        public interface IEndTimeSetter
        {
            [OperationContract]
            void SetEndTime(DateTime endTime);
        }
        /// <summary>
        /// Replace all invalid characters in the string with a backslash followed by 'u' and the hexadecimal code of the character.
        /// Invalid characters are most of the control characters as well as surrogate characters which are not a high surrogate
        /// followed by a low surrogate.
        /// </summary>
        public static string ReplaceInvalidXmlChars(string s)
        {
            StringBuilder stringBuilder = null;
            for (int i = 0; i < s.Length; i++)
            {
                var ch = s[i];
                if (XmlConvert.IsXmlChar(ch) && !char.IsSurrogate(ch))
                {
                    stringBuilder?.Append(ch);
                    continue;
                }
                if (char.IsHighSurrogate(ch) && i < s.Length - 1)
                {
                    var chLow = s[i + 1];
                    if (XmlConvert.IsXmlSurrogatePair(chLow, ch))
                    {
                        stringBuilder?.Append(ch);
                        stringBuilder?.Append(chLow);
                        i++;
                        continue;
                    }
                }
                if (stringBuilder == null)
                {
                    stringBuilder = new StringBuilder(s.Length);
                    stringBuilder.Append(s.Substring(0, i));
                }
                stringBuilder.Append("\\u" + ((int)ch).ToString("X4"));
            }
            return stringBuilder?.ToString() ?? s;
        }
    }

    // ReSharper restore LocalizableElement
}

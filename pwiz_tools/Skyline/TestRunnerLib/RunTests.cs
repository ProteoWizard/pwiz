/*
 * Original author: Don Marsh <donmarsh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5) <noreply .at. anthropic.com>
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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using JetBrains.Annotations;
using log4net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.SkylineTestUtil;
using TestRunnerLib.PInvoke;

namespace TestRunnerLib
{
    public class TestInfo
    {
        private bool? _isAuditLogTest;

        public readonly Type TestClassType;
        public readonly MethodInfo TestMethod;
        public readonly MethodInfo SetTestContext;
        public readonly MethodInfo TestInitialize;
        public readonly MethodInfo TestCleanup;
        public readonly bool IsPerfTest;
        public readonly int? MinidumpLeakThreshold;
        public readonly int? MaxToolTipTableCapacity; // Overrides KeyboardToolTipTableCheck.MaxCapacity for this test
        public readonly bool DoNotRunInParallel;
        public readonly bool DoNotRunInNightly;
        public readonly bool DoNotUseUnicode; // If true, test is known to have trouble with Unicode (3rd party tool, mz5, etc), or the system does not support it
        public readonly DateTime? SkipTestUntil; // If set, test will be skipped if the current (UTC) date is before the SkipTestUntil date

        public TestInfo(Type testClass, MethodInfo testMethod, MethodInfo testInitializeMethod, MethodInfo testCleanupMethod)
        {
            TestClassType = testClass;
            TestMethod = testMethod;
            SetTestContext = testClass.GetMethod("set_TestContext");
            TestInitialize = testInitializeMethod;
            TestCleanup = testCleanupMethod;
            IsPerfTest = (testClass.Namespace ?? String.Empty).Equals("TestPerf");

            // If true, don't add Unicode characters to TMP environment variable etc
            DoNotUseUnicode = !ProcessEx.CanConvertUnicodePaths || 
                              (RunTests.GetAttribute(testMethod, "NoUnicodeTestingAttribute") != null); 
            var noParallelTestAttr = RunTests.GetAttribute(testMethod, "NoParallelTestingAttribute");
            DoNotRunInParallel = noParallelTestAttr != null;

            var noNightlyTestAttr = RunTests.GetAttribute(testMethod, "NoNightlyTestingAttribute");
            DoNotRunInNightly = noNightlyTestAttr != null;

            var skipTestUntilAttr = RunTests.GetAttribute(testMethod, "SkipTestUntilAttribute") as SkipTestUntilAttribute;
            SkipTestUntil = skipTestUntilAttr?.SkipTestUntil;

            var minidumpAttr = RunTests.GetAttribute(testMethod, "MinidumpLeakThresholdAttribute");
            MinidumpLeakThreshold = minidumpAttr != null
                ? (int?) minidumpAttr.GetType().GetProperty("ThresholdMB")?.GetValue(minidumpAttr)
                : null;

            var toolTipTableAttr = RunTests.GetAttribute(testMethod, "MaxToolTipTableCapacityAttribute");
            MaxToolTipTableCapacity = toolTipTableAttr != null
                ? (int?) toolTipTableAttr.GetType().GetProperty("Capacity")?.GetValue(toolTipTableAttr)
                : null;
        }

        /// <summary>
        /// True if this test records audit logging. This property is delay loaded because it
        /// can end up locking test DLLs which can be a problem for the nightly tests.
        /// </summary>
        public bool IsAuditLogTest
        {
            get
            {
                if (!_isAuditLogTest.HasValue)
                {
                    _isAuditLogTest = false;

                    var auditLogProp = TestClassType.GetProperty("AuditLogCompareLogs");
                    if (auditLogProp != null)
                    {
                        var testObj = Activator.CreateInstance(TestClassType);
                        SetTestContext?.Invoke(testObj, new object[]
                        {
                            new TestRunnerContext
                            {
                                Properties = { ["TestName"] = TestMethod.Name }
                            }
                        });
                        _isAuditLogTest = (bool)auditLogProp.GetValue(testObj);
                    }
                }

                return _isAuditLogTest.Value;
            }
        }
    }

    public class RunTests
    {
        private readonly Process _process;
        private readonly StreamWriter _log;
        private readonly bool _showStatus;
        private readonly bool _buildMode;
        private readonly bool _cleanupLevelAll;

        private const string _unicodeSubdirName = @"Ütest"; // We may introduce a subdir into the test path to test unicode support

        public readonly TestRunnerContext TestContext;
        public CultureInfo Language = new CultureInfo("en-US");
        public long CheckCrtLeaks;
        public int FailureCount { get; private set; }
        public readonly Dictionary<string, int> ErrorCounts = new Dictionary<string, int>();
        public readonly Dictionary<string, int> FailureCounts = new Dictionary<string, int>();
        public InvokeSkyline Skyline { get; private set; }
        public int LastTestDuration { get; private set; }
        public int LastTotalHandleCount { get; private set; }
        public int LastGdiHandleCount { get; private set; }
        public int LastUserHandleCount { get; private set; }
        public long TotalMemoryBytes { get; private set; }
        public long CommittedMemoryBytes { get; private set; }
        public long ManagedMemoryBytes { get; private set; }
        public bool AccessInternet { get; set; }
        public bool RunPerfTests { get; set; }
        public bool RetryDataDownloads { get; set; }
        public bool RecordAuditLogs { get; set; }
        public bool RunsSmallMoleculeVersions { get; set; }
        public bool TeamCityTestDecoration { get; set; }
        public bool Verbose { get; set; }
        public bool ReportHeaps { get; set; }
        public bool ReportHandles { get; set; }
        public bool SortHandlesByCount { get; set; }  // Sort handle types by count (descending) instead of alphabetically
        public bool IsParallelClient { get; private set; }
        public string ParallelClientId { get; private set; }

        // dotMemory snapshot configuration - set DotMemoryWarmupRuns > 0 to enable
        // When running under dotMemory profiler, snapshots will be taken:
        //   1. After DotMemoryWarmupRuns iterations (always)
        //   2. After DotMemoryWarmupRuns + DotMemoryWaitRuns iterations (only if WaitRuns > 0)
        public int DotMemoryWarmupRuns { get; set; }
        public int DotMemoryWaitRuns { get; set; }
        public bool DotMemoryCollectAllocations { get; set; } // Collect allocation stack traces
        public List<int> DotMemoryAtTests { get; set; } // Snapshot tickets consumed as tests match; -1 = keep running
        public bool ProfilingComplete { get; private set; } // Set when all configured snapshots are done
        private int _dotMemoryIterationCount;
        private string _dotMemoryTestName;

        // Escape hatch to skip the system-heap accounting (GetProcessHeapSizes) entirely. Normally left
        // off: the accounting is segment-heap safe. HeapWalk/HeapLock fault with a fatal, non-catchable
        // AccessViolation in a Windows Segment Heap process (the default on Windows Server + Windows
        // containers, hence on the net8 Docker workers and the TeamCity build agents) -- and even on some
        // classic HEAP_NO_SERIALIZE heaps -- so on net8 GetProcessHeapSizes reads committed/reserved via
        // HeapSummary (which never walks) instead of walking; net472 keeps the historically-safe walk.
        // Leak tracking therefore keeps working on net8. This flag is just a manual escape hatch now: the
        // SKYLINE_TESTRUNNER_SKIP_SYSTEM_HEAPS env var or the skipsystemheaps=on arg forces it all off.
        public static bool SkipSystemHeaps { get; set; } =
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SKYLINE_TESTRUNNER_SKIP_SYSTEM_HEAPS"));

        public bool ReportSystemHeaps
        {
            get { return !RunPerfTests && !SkipSystemHeaps; }   // 12-hour perf runs get much slower with system heap reporting
        }

        public static bool WriteMiniDumps
        {
            get { return false; }
        }

        public RunTests(
            bool demoMode,
            bool buildMode,
            bool offscreen,
            bool internet,
            bool originalURLs,
            bool showStatus,
            bool perftests,
            bool runsmallmoleculeversions,
            bool recordauditlogs,
            bool teamcityTestDecoration,
            bool teamcityCleanup,
            bool retrydatadownloads,
            IEnumerable<string> pauseForms,
            int pauseSeconds = 0,
            int pauseStartingScreenshot = 1,
            bool useVendorReaders = true,
            int timeoutMultiplier = 1,
            string results = null,
            StreamWriter log = null,
            bool verbose = false,
            bool isParallelClient = false,
            bool reportHeaps = false,
            bool reportHandles = false,
            bool sortHandlesByCount = false,
            bool aiConnector = false)
        {
            _buildMode = buildMode;
            _log = log;
            _process = Process.GetCurrentProcess();
            _showStatus = showStatus;
            TestContext = new TestRunnerContext();
            IsParallelClient = isParallelClient;
            ReportHeaps = reportHeaps;
            ReportHandles = reportHandles;
            SortHandlesByCount = sortHandlesByCount;
            SetTestDir(TestContext, results);

            // Minimize disk use on TeamCity VMs by removing downloaded files
            // during test clean-up
            if (teamcityCleanup)
            {
                // teamcity-cleanup=on flag forces cleanup level to "all" for local testing/debugging
                _cleanupLevelAll = true;
                TestContext.Properties["DesiredCleanupLevel"] = "all"; // Must match DesiredCleanupLevel value
            }
            else if (teamcityTestDecoration)
            {
                var isTeamCity = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(@"TEAMCITY_VERSION"));
                if (isTeamCity)
                {
                    _cleanupLevelAll = true;
                    TestContext.Properties["DesiredCleanupLevel"] = "all"; // Must match DesiredCleanupLevel value
                }
                else
                {
                    // if TC test decoration has been set on a dev computer for testing, don't delete downloaded zips
                    TestContext.Properties["DesiredCleanupLevel"] = "persistent_files"; // Must match DesiredCleanupLevel value
                }
            }

            if (isParallelClient)
            {
                TestContext.Properties[TestRunnerContext.PARALLEL_TEST_PROPERTY] = string.Empty; // Just the presence of the key is the flag
            }

            // Set Skyline state for unit testing.
            Skyline = new InvokeSkyline();
            Skyline.Set("StressTest", true);
            Skyline.Set("FunctionalTest", true);
            Skyline.Set("SkylineOffscreen", !demoMode && offscreen);
            Skyline.Set("DemoMode", demoMode);
            Skyline.Set("AiConnector", aiConnector);
            Skyline.Set("UseOriginalURLs", originalURLs);
            Skyline.Set("NoVendorReaders", !useVendorReaders);
            Skyline.Set("NoSaveSettings", true);
            Skyline.Set("UnitTestTimeoutMultiplier", timeoutMultiplier);
            Skyline.Set("PauseSeconds", pauseSeconds);
            Skyline.Set("PauseStartingScreenshot", pauseStartingScreenshot);
            Skyline.Set("PauseForms", pauseForms != null ? pauseForms.ToList() : null);
            Skyline.Set("Log", (Action<string>)(s => Log(s)));
            Skyline.Run("Init");

            AccessInternet = internet;
            RunPerfTests = perftests;
            RetryDataDownloads = retrydatadownloads; // When true, try re-downloading data files on test failure, in case the failure is due to stale data
            RunsSmallMoleculeVersions = runsmallmoleculeversions;  // Run the small molecule version of various tests?
            RecordAuditLogs = recordauditlogs; // Replace or create audit logs for tutorial tests
            TeamCityTestDecoration = teamcityTestDecoration;
            Verbose = verbose;

            // Disable logging.
            LogManager.GetRepository().Threshold = LogManager.GetRepository().LevelMap["OFF"];
        }

        private void SetTestDir(TestContext testContext, string resultsDir)
        {
            if (string.IsNullOrEmpty(resultsDir))
                resultsDir = Path.Combine(GetProjectPath("TestResults"), "TestRunner results");
            else if (IsParallelClient && resultsDir.Contains("TestResults_"))
                ParallelClientId = resultsDir.Split('_').Last();
            // Seed both keys. The deprecated TestDir property and TestRunDirectory read different
            // entries, so moving callers onto the latter needs it present: under VSTest the adapter
            // fills these in, but under TestRunner we are the adapter, and the property MSTest is
            // steering everyone toward would otherwise come back null.
            testContext.Properties["TestDir"] = resultsDir;
            testContext.Properties["TestRunDirectory"] = resultsDir;
            if (Directory.Exists(resultsDir))
                Try<Exception>(() => Directory.Delete(resultsDir, true), 4, false);
            if (Directory.Exists(resultsDir))
                Log("!!! Couldn't delete results directory: {0}\n", resultsDir);
        }

        private static string GetProjectPath(string relativePath)
        {
            for (string directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                 directory != null && directory.Length > 10;
                 directory = Path.GetDirectoryName(directory))
            {
                if (File.Exists(Path.Combine(directory, "Skyline.sln")))
                    return Path.Combine(directory, relativePath);
            }
            return Path.GetFullPath(relativePath);
        }

        private static string GetAssemblyPath(string assembly)
        {
            var runnerExeDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (runnerExeDirectory == null)
                throw new ApplicationException("Can't find path to TestRunner.exe");
            return Path.Combine(runnerExeDirectory, assembly);
        }

        public bool Run(TestInfo test, int pass, int testNumber, string dmpDir, bool heapOutput)
        {
            TeamCityStartTest(test, pass);

            // Track iterations for dotMemory snapshots
            var currentTestName = test.TestMethod.Name;
            if (_dotMemoryTestName != currentTestName)
            {
                _dotMemoryTestName = currentTestName;
                _dotMemoryIterationCount = 0;
            }
            _dotMemoryIterationCount++;

            if (_showStatus)
                Log("#@ Running {0} ({1})...\n", test.TestMethod.Name, Language.TwoLetterISOLanguageName);

            if (_buildMode)
            {
                Log("{0,3}. {1,-46} ",
                    testNumber,
                    test.TestMethod.Name);
            }
            else
            {
                string testName;
                if (Verbose)
                    testName = test.TestClassType.Name + "." + test.TestMethod.Name;
                else
                    testName = test.TestMethod.Name;

                var time = DateTime.Now;
                Log("[{0}:{1}] {2,3}.{3,-3} {4,-46} ({5}) ",
                    time.Hour.ToString("D2"),
                    time.Minute.ToString("D2"),
                    pass,
                    testNumber,
                    testName,
                    Language.TwoLetterISOLanguageName);
            }

            Exception exception = null;
            var stopwatch = new Stopwatch();
            stopwatch.Start();
            var saveCulture = Thread.CurrentThread.CurrentCulture;
            var saveUICulture = Thread.CurrentThread.CurrentUICulture;
            var saveTmp = Environment.GetEnvironmentVariable(@"TMP");

            if (string.IsNullOrEmpty(dmpDir))
                dmpDir = Path.Combine(TestContext.TestRunDirectory, test.TestMethod.Name, "Minidumps");

            var preDumpPath = WritePreMiniDumpIfRequested(test, pass, testNumber, dmpDir);

            string tmpTestDir = null; // If non-null, we've put temp files in an elaborately named temp directory, so delete it when done

            try
            {
                // Run test in a separate method so the test class instance is not kept
                // alive on this method's stack frame during GC leak checking. In Debug
                // builds, the JIT extends local variable lifetimes to the end of the
                // method for debuggability, which would prevent the test instance (and
                // everything it references, including SkylineWindow) from being collected.
                tmpTestDir = RunTestInstance(test, pass);
            }
            catch (Exception e)
            {
                exception = e;
            }
            stopwatch.Stop();
            LastTestDuration = (int) stopwatch.ElapsedMilliseconds;

            if (tmpTestDir != null)
            {
                // Get rid of the temp directory we created as testdir/"~&TMP ^"/testname (should be done already, double checking here)
                try
                {
                    if (Directory.Exists(tmpTestDir))
                    {
                        FileLockingProcessFinder.DeleteDirectoryWithFileLockingDetails(tmpTestDir);
                    }
                }
                catch (Exception deleteException)
                {
                    throw new IOException($"Unable to remove temp directory \"{tmpTestDir}\"", deleteException);
                }
                // Get rid of the parent directory we created as testdir/"~&TMP ^"
                try
                {
                    var tmpParent = Path.Combine(tmpTestDir, "..");
                    if (Directory.Exists(tmpParent))
                    {
                        Directory.Delete(tmpParent, true);
                    }
                }
                catch
                {
                    // ignored - if it's not empty we've already complained about that
                }

                // Restore TMP
                Environment.SetEnvironmentVariable(@"TMP", saveTmp);
            }

            // Restore culture.
            Thread.CurrentThread.CurrentCulture = saveCulture;
            Thread.CurrentThread.CurrentUICulture = saveUICulture;

            // Release strong refs pinned from the previous test's leak check BEFORE
            // collecting, so they don't act as roots that keep the current test's
            // objects alive (cascade prevention).
            GarbageCollectionTracker.ClearPins();

            // Allow as much to be garbage collected as possible
            MemoryManagement.FlushMemory();

            // GC leak checking and dotMemory snapshot handling. The result line is already started,
            // so lines that must not split it are held in postResultLog until it is complete.
            var postResultLog = new StringBuilder();
            exception = HandlePostTestProfiling(test.TestMethod.Name, test.MaxToolTipTableCapacity, pass, testNumber,
                exception, postResultLog);

            var heapCounts = ReportSystemHeaps
                ? MemoryManagement.GetProcessHeapSizes(heapOutput ? dmpDir : null)
                : new MemoryManagement.HeapAllocationSizes[1];
            // Collect right before sampling, so the numbers describe the floor the next test
            // starts from rather than whatever the GC kept in reserve after the last one.
            // FlushMemory above already collected once; this is the one pass that decommits.
            MemoryManagement.CollectForMeasurement();
            var managedBytes = GC.GetTotalMemory(false); // Managed heap
            var committedBytes = heapCounts.Sum(h => h.Committed);
            ManagedMemoryBytes = managedBytes;
            CommittedMemoryBytes = committedBytes;
            var previousPrivateBytes = TotalMemoryBytes;
            TotalMemoryBytes = _process.PrivateMemorySize64;
            LastTotalHandleCount = GetHandleCount(User32Test.HandleType.total);
            LastUserHandleCount = GetHandleCount(User32Test.HandleType.user);
            LastGdiHandleCount = GetHandleCount(User32Test.HandleType.gdi);

            var leak = (TotalMemoryBytes - previousPrivateBytes) / MB;
            WritePostMiniDumpIfRequested(test, preDumpPath, leak);

            if (exception == null)
            {
                // Test succeeded.
                Log(ReportSystemHeaps
                        ? "{0,3} failures, {1:F2}/{2:F2}/{3:F1} MB, {4}/{5} handles, {6} sec.\r\n"
                        : "{0,3} failures, {1:F2}/{3:F1} MB, {4}/{5} handles, {6} sec.\r\n",
                    FailureCount, 
                    ManagedMemory,
                    CommittedMemory,
                    TotalMemory,
                    LastUserHandleCount + LastGdiHandleCount,
                    LastTotalHandleCount,
                    LastTestDuration/1000);
                Log(@"{0}", postResultLog);

                // Report heap counts if requested (usually only useful when handles are not leaking)
                if (ReportHeaps && ReportSystemHeaps)
                {
                    Log("# Heaps " + string.Join("\t", heapCounts.Select(s => s.ToString())) + Environment.NewLine);
                }
                
                // Report handle counts if requested (useful for debugging handle leaks).
                // The per-type handle enumeration comes from the C++/CLI TestDiagnostics.dll
                // (HandleEnumeratorWrapper), which is net472-only. On net8 a pure-C# P/Invoke
                // reimplementation would be needed; skip per-type handle reporting for now.
                // CRT leak checking removed - was disabled (required special debug pwiz_cli_data.dll build)

                if (heapOutput && ReportSystemHeaps)
                {
                    const int sizeOutputs = 50;
                    const int stringOutputs = 50;
                    var allSizes = new List<Tuple<int, long, int>>();
                    var allStrings = new List<Tuple<int, string, int>>();
                    for (int i = 0; i < heapCounts.Length; i++)
                    {
                        var heapCount = heapCounts[i];
                        // CommittedSizes and StringCounts are filled in by a HeapWalk, which
                        // GetProcessHeapSizes() does not perform on net8 - HeapLock/HeapWalk fault
                        // with a non-catchable AccessViolation on a Windows Segment Heap - so both
                        // stay null there and only the Committed/Reserved totals are available.
                        if (heapCount.CommittedSizes != null)
                        {
                            allSizes.AddRange(heapCount.CommittedSizes.Take(sizeOutputs).Select(p =>
                                new Tuple<int, long, int>(i, p.Key, p.Value)));
                        }
                        if (heapCount.StringCounts != null)
                        {
                            allStrings.AddRange(heapCount.StringCounts.Take(stringOutputs).Select(p =>
                                new Tuple<int, string, int>(i, p.Key, p.Value)));
                        }
                    }

                    if (allSizes.Count == 0 && allStrings.Count == 0)
                    {
                        // Say so rather than logging two empty lists. Silence here previously
                        // arrived as an ArgumentNullException that killed the whole run.
                        Log("# HEAP DETAIL unavailable - per-block heap walking is net472-only\r\n");
                    }
                    else
                    {
                        var sizeText = allSizes.OrderByDescending(s => s.Item3).Take(sizeOutputs)
                            .Select(s => string.Format("{0}:{1}:{2}", s.Item1, s.Item2, s.Item3));
                        Log("# HEAP SIZES (top {0}) - {1}\r\n", sizeOutputs, string.Join(", ", sizeText));
                        var stringText = allStrings.OrderByDescending(s => s.Item3).Take(stringOutputs)
                            .Select(s => string.Format("{0}:\"{1}\":{2}", s.Item1, s.Item2, s.Item3));
                        Log("# HEAP STRINGS (top {0}) - {1}\r\n", stringOutputs, string.Join(", ", stringText));
                    }
                }

                TeamCityFinishTest(test, pass);

                return true;
            }

            // Save failure information.
            FailureCount++;
            if (FailureCounts.ContainsKey(test.TestMethod.Name))
                FailureCounts[test.TestMethod.Name]++;
            else
                FailureCounts[test.TestMethod.Name] = 1;
            var message = exception.InnerException == null ? exception.Message : exception.InnerException.Message;
            if (!string.IsNullOrEmpty(ParallelClientId))
                message += $"\nOn parallel client {ParallelClientId}";
            var stackTrace = exception.InnerException == null ? exception.StackTrace : exception.InnerException.StackTrace;
            var failureInfo = "# " + test.TestMethod.Name + "FAILED:\n" +
                message + "\n" +
                stackTrace;
            if (ErrorCounts.ContainsKey(failureInfo))
                ErrorCounts[failureInfo]++;
            else
                ErrorCounts[failureInfo] = 1;

            TeamCityFinishTest(test, pass, message + '\n' + stackTrace);

            Log(ReportSystemHeaps
                    ? "{0,3} failures, {1:F2}/{2:F2}/{3:F1} MB, {4}/{5} handles, {6} sec.\r\n\r\n!!! {7} FAILED\r\n{8}\r\n{9}\r\n!!!\r\n\r\n"
                    : "{0,3} failures, {1:F2}/{3:F1} MB, {4}/{5} handles, {6} sec.\r\n\r\n!!! {7} FAILED\r\n{8}\r\n{9}\r\n!!!\r\n\r\n",
                FailureCount,
                ManagedMemory,
                CommittedMemory,
                TotalMemory,
                LastUserHandleCount + LastGdiHandleCount,
                LastTotalHandleCount,
                LastTestDuration/1000,
                test.TestMethod.Name,
                message,
                exception);
            Log(@"{0}", postResultLog);
            return false;
        }

        /// <summary>
        /// Creates the test class instance, sets up context, runs the test, and cleans up.
        /// Separated from Run() so the test instance local goes out of scope when this
        /// method returns, ensuring it can be garbage collected before GC leak checking.
        /// </summary>
        /// <returns>The temporary test directory path, or null if none was created.</returns>
        private string RunTestInstance(TestInfo test, int pass)
        {
            // Create test class.
            var testObject = Activator.CreateInstance(test.TestClassType);

            // Set the TestContext.
            TestContext.HasPassed = false;
            TestContext.Properties["AccessInternet"] = AccessInternet.ToString();
            TestContext.Properties["RunPerfTests"] = RunPerfTests.ToString();
            TestContext.Properties["RetryDataDownloads"] = RetryDataDownloads.ToString();
            TestContext.Properties["RunSmallMoleculeTestVersions"] = RunsSmallMoleculeVersions.ToString(); // Run the AsSmallMolecule version of tests when available?
            TestContext.Properties["TestName"] = test.TestMethod.Name;
            TestContext.Properties["UnicodeDecoration"] = test.DoNotUseUnicode ? null : _unicodeSubdirName; // N.B. "UnicodeDecoration" must agree with ExtensionTestContext.cs
            TestContext.Properties["RecordAuditLogs"] = RecordAuditLogs.ToString();
            TestContext.Properties["TestPass"] = pass.ToString();
            if (IsParallelClient)
            {
                Environment.SetEnvironmentVariable(@"SKYLINE_TESTER_PARALLEL_CLIENT_ID", ParallelClientId); // Read by TryHelper.IsParallelClient in pwiz_tools\Shared\CommonUtil
            }

            if (test.SetTestContext != null)
            {
                var context = new object[] { TestContext };
                test.SetTestContext.Invoke(testObject, context);
            }

            // Switch to selected culture.
            LocalizationHelper.CurrentCulture = LocalizationHelper.CurrentUICulture = Language;
            LocalizationHelper.InitThread();

            // Set the TMP file path to something peculiar - helps guarantee support for
            // unusual user names since temp file path is usually in the user directory
            // Also helps detect 3rd party tools that leave temp files behind
            var tmpTestDir = SetTMP(test);
            CleanUpTestDir(tmpTestDir, false);   // Attempt to cleanup first, in case something was left behind by a failing test

            if (test.SkipTestUntil == null || DateTime.UtcNow >= test.SkipTestUntil)
            {
                if (test.SkipTestUntil != null)
                    Log("Note: SkipTestUntil attribute is present, but the skip date has been reached so the test will run.");

                // Run the test and time it.
                if (test.TestInitialize != null)
                    test.TestInitialize.Invoke(testObject, null);

                test.TestMethod.Invoke(testObject, null);

                // Need to set the test outcome to passed or it won't get set which impacts cleanup
                TestContext.HasPassed = true;
                if (test.TestCleanup != null)
                    test.TestCleanup.Invoke(testObject, null);
            }
            else if (test.SkipTestUntil != null)
            {
                Log("Skipping due to SkipTestUntil attribute (until {0})", test.SkipTestUntil.Value.ToShortDateString());
            }

            // Check for any left over files
            var allEntries = CleanUpTestDir(tmpTestDir, true);
            if (allEntries.Count > 0)
            {
                allEntries.Insert(0, string.Format("The test {0} left these temp files behind:", test.TestMethod.Name));
                throw new IOException(string.Join("\r\n", allEntries));
            }

            return tmpTestDir;
        }

        /// <summary>
        /// Writes a "pre_" minidump before the test runs, if WriteMiniDumps is enabled
        /// and the test has a MinidumpLeakThreshold attribute.
        /// </summary>
        /// <returns>The full path of the pre-dump file, or null if no dump was written.</returns>
        private string WritePreMiniDumpIfRequested(TestInfo test, int pass, int testNumber, string dmpDir)
        {
            if (!WriteMiniDumps || test.MinidumpLeakThreshold == null)
                return null;

            var dumpFileName = string.Format("pre_{0}.{1}_{2}_{3}_{4:yyyy_MM_dd__hh_mm_ss_tt}.dmp",
                pass, testNumber, test.TestMethod.Name, Language.TwoLetterISOLanguageName, DateTime.Now);
            var path = Path.Combine(dmpDir, dumpFileName);
            WriteMiniDump(path);
            return path;
        }

        /// <summary>
        /// Writes a "post_" minidump after a leak is detected, using the pre-dump path
        /// to derive the post-dump filename.
        /// </summary>
        private void WritePostMiniDumpIfRequested(TestInfo test, string preDumpPath, long leak)
        {
            if (preDumpPath == null)
                return;
            if (leak < test.MinidumpLeakThreshold)
            {
                FileEx.SafeDelete(preDumpPath, true);
            }
            else
            {
                var path = preDumpPath.Replace(@"\pre_", @"\post_");
                WriteMiniDump(path);
            }
        }

        private void WriteMiniDump(string path)
        {
            try
            {
                var dumpDir = Path.GetDirectoryName(path);
                if (dumpDir != null)    // Keep ReSharper happy
                    Directory.CreateDirectory(dumpDir);

                if (!MiniDump.WriteMiniDump(path))
                    Log("[WARNING] Failed to write mini dump to '{0}' (GetLastError() = {1})", path, Marshal.GetLastWin32Error());
            }
            catch (Exception ex)
            {
                Log("[WARNING] Exception thrown when creating memory dump: {0}\r\n{1}\r\n", ex.InnerException?.Message ?? ex.Message, ex.InnerException?.StackTrace ?? ex.StackTrace);
            }
        }

        private string SetTMP(TestInfo test)
        {

            // Set the temp file path to something peculiar - helps guarantee support for
            // unusual usernames since temp file path is usually in the user directory
            //
            // But adding Unicode characters (e.g. 试验, means "test") breaks many 3rd party tools
            // (e.g. msFragger), causes trouble with mz5 reader, etc, so watch for custom test
            // attribute that turns that off per test in cases where we were not able to work around it
            //
            // N.B as of Oct 2025 we have successfully worked around Unicode issues with msFragger et al
            // using Windows 8.3 filename conversion where available. So test.DoNotUseUnicode is usually
            // false on a windows system, but true under Wine or in Docker instances.
            var doNotUseUnicode = test.DoNotUseUnicode;
            var tmpTestDir = string.Empty;
            var unicodeDecoration = string.Empty;
            for (var retry = 0; retry < 2; retry++)
            {
                var testDir = TestContext.Properties["TestDir"].ToString();
                var testTmp = @"~&TMP ^";
                if (TeamCityTestDecoration)
                {
                    testTmp = Path.Combine(@"..", testTmp); // TeamCity path length concerns, don't worry as much about tidy nesting
                }
                unicodeDecoration = doNotUseUnicode ? string.Empty : @"试验";
                tmpTestDir =
                    Path.GetFullPath(Path.Combine(testDir, testTmp, test.TestMethod.Name + unicodeDecoration));
                if (tmpTestDir.Length > 100)
                {
                    // Avoid pushing the 260 character limit for windows paths - remember that there will be subdirs below this
                    // e.g. in case of a long root path, use
                    //      c:\crazy long username\massive subdir name\wacky installation dirname\pwiz_tools\Skyline\~test &tmp^\TMMENF910 试验"
                    // instead of
                    //      c:\crazy long username\massive subdir name\wacky installation dirname\pwiz_tools\Skyline\~test &tmp^\TestMyMostExcellentNebulousFunction 试验"
                    tmpTestDir = Path.GetFullPath(Path.Combine(testDir, testTmp,
                        $"{string.Concat(test.TestMethod.Name.Where(char.IsUpper))}{test.TestMethod.Name.Sum(c => c)}{unicodeDecoration}"));
                }

                if (!Directory.Exists(tmpTestDir))
                {
                    Directory.CreateDirectory(tmpTestDir);
                }

                Environment.SetEnvironmentVariable(@"TMP", tmpTestDir);

                if (doNotUseUnicode)
                {
                    break;
                }

                // Verify that the filesystem supports 8.3 conversion of unicode in paths
                var shortPath = PathEx.GetNonUnicodePath(tmpTestDir);
                if (shortPath.IndexOf(unicodeDecoration, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    break; // Successfully translated to non-unicode path
                }
                // Filesystem does not support 8.3 unicode conversion, so retry without unicode
                doNotUseUnicode = true;
            }

            if (!doNotUseUnicode)
            {
                // This is an optional symlink (e.g. on bspratt's dev machine) to actual downloads area
                var unicodeSymlink = @"c:\täst-dätä";
                if (Directory.Exists(unicodeSymlink))
                {
                    Environment.SetEnvironmentVariable(PathEx.SKYLINE_DOWNLOAD_PATH, unicodeSymlink);
                }
            }

            // Decorate tempfile names with peculiar characters
            PathEx.RandomFileNameDecoration = @$"t^m&p{unicodeDecoration} ";
            return tmpTestDir;
        }

        public static void CleanupMSAmandaTmpFiles()
        {
            // MSAmanda intentionally leaves tempfiles behind (as caches in case of repeat runs)
            // But our test system wants a clean finish
            // TODO(MattC): tidy up MSAmanda implementation so that we can distinguish intentional uses of tmp dir (caching potentially re-used files) from accidental directory creation and/or not-reused files within
            var msAmandaTmpDir = Path.Combine(Path.GetTempPath(), "~SK" /* must match MSAmandaSearchWrapper.MS_AMANDA_TMP */);
            try
            {
                if (Directory.Exists(msAmandaTmpDir))
                {
                    Directory.Delete(msAmandaTmpDir, true);
                }
            }
            catch
            {
                // ignored
            }
        }

        /// <summary>
        /// Resets the test directory to empty when cleanupLevel is 'all'.
        /// </summary>
        /// <returns>A list of the entries, if any, that were removed</returns>
        private List<string> CleanUpTestDir(string tmpTestDir, bool final)
        {
            CleanupMSAmandaTmpFiles();  // TODO(MattC): tidy up MSAmanda implementation so that we can distinguish intentional uses of tmp dir (caching potentially re-used files) from accidental directory creation and/or not-reused files within
            CleanupShellExtensionTmpFiles(tmpTestDir);
            var abandonedFilesList = new List<string>();
            // If everything is supposed to be cleaned up, then check for any left over files
            if (_cleanupLevelAll)
            {
                CleanupAbandonedFiles(TestContext.TestRunDirectory, !final, abandonedFilesList);
            }
            CleanupAbandonedFiles(tmpTestDir, !final, abandonedFilesList); // It's always an error to leave any tempfiles behind

            // If we added a subdir for unicode testing, it's ok to leave that behind as long as it's empty
            var unicodeSubDir = abandonedFilesList.Find(entry => entry.EndsWith(_unicodeSubdirName));
            if (!string.IsNullOrEmpty(unicodeSubDir))
            {
                abandonedFilesList.Remove(unicodeSubDir);
            }

            return abandonedFilesList;
        }

        /// <summary>
        /// The native OpenFileDialog can leave these files in the temp folder. Delete them rather than
        /// exempt them from the check below, so that a file we cannot delete fails the test saying so.
        /// </summary>
        private static void CleanupShellExtensionTmpFiles(string tmpTestDir)
        {
            if (string.IsNullOrEmpty(tmpTestDir))
            {
                return;
            }
            foreach (var fileName in new[] { @"OptaneIconOverlay.ico" })
            {
                var filePath = Path.Combine(tmpTestDir, fileName);
                if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                }
            }
        }

        private void CleanupAbandonedFiles(string dir, bool recreateDirAfterClean, List<string> abandonedFilesList)
        {
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                var oldCount = abandonedFilesList.Count; // List may have entries from a previous call
                abandonedFilesList.AddRange(Directory.EnumerateFileSystemEntries(dir).Select(f => Path.Combine(dir, f)));
                if (abandonedFilesList.Count > oldCount)
                {
                    // Directory is not empty, attempt to get rid of everything and recreate the directory as directed.
                    try
                    {
                        Directory.Delete(dir, true);
                        if (recreateDirAfterClean)
                        {
                            Directory.CreateDirectory(dir);
                        }
                    }
                    catch (Exception)
                    {
                        // Do nothing
                    }
                }
            }
        }

        public class LeakingTest
        {
            public LeakingTest(string testMethodName, int leakThresholdMb)
            {
                TestMethodName = testMethodName;
                LeakThresholdMB = leakThresholdMb;
            }

            public string TestMethodName { get; private set; }
            public int LeakThresholdMB { get; private set; }
        }

        public static class MemoryManagement
        {
            [DllImportAttribute("kernel32.dll", EntryPoint = "SetProcessWorkingSetSize", ExactSpelling = true, CharSet =
                CharSet.Ansi, SetLastError = true)]
            private static extern int SetProcessWorkingSetSize(IntPtr process, int minimumWorkingSetSize, int
                maximumWorkingSetSize);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern UInt32 GetProcessHeaps(
                UInt32 NumberOfHeaps,
                IntPtr[] ProcessHeaps);

            [Flags]
            public enum PROCESS_HEAP_ENTRY_WFLAGS : ushort
            {
                PROCESS_HEAP_ENTRY_BUSY = 0x0004,
                PROCESS_HEAP_ENTRY_DDESHARE = 0x0020,
                PROCESS_HEAP_ENTRY_MOVEABLE = 0x0010,
                PROCESS_HEAP_REGION = 0x0001,
                PROCESS_HEAP_UNCOMMITTED_RANGE = 0x0002,
            }
            [StructLayoutAttribute(LayoutKind.Explicit)]
            public struct UNION_BLOCK
            {
                [FieldOffset(0)]
                public STRUCT_BLOCK Block;

                [FieldOffset(0)]
                public STRUCT_REGION Region;
            }
            [StructLayoutAttribute(LayoutKind.Sequential)]
            public struct STRUCT_BLOCK
            {
                public IntPtr hMem;
                public uint dwReserved1_1;
                public uint dwReserved1_2;
                public uint dwReserved1_3;
            }
            [StructLayoutAttribute(LayoutKind.Sequential)]
            public struct STRUCT_REGION
            {
                public uint dwCommittedSize;
                public uint dwUnCommittedSize;
                public IntPtr lpFirstBlock;
                public IntPtr lpLastBlock;
            }
            [StructLayoutAttribute(LayoutKind.Sequential)]
            public struct PROCESS_HEAP_ENTRY
            {
                public IntPtr lpData;
                public uint cbData;
                public byte cbOverhead;
                public byte iRegionIndex;
                public PROCESS_HEAP_ENTRY_WFLAGS wFlags;
                public UNION_BLOCK UnionBlock;
            }

            [DllImport("kernel32.dll", SetLastError = true)]
            static extern bool HeapWalk(IntPtr hHeap, ref PROCESS_HEAP_ENTRY lpEntry);

            [DllImport("kernel32.dll", SetLastError = true)]
            static extern bool HeapLock(IntPtr hHeap);

            [DllImport("kernel32.dll", SetLastError = true)]
            static extern bool HeapUnlock(IntPtr hHeap);

            // HeapSummary yields committed/reserved/allocated totals without walking the heap, so it can
            // read a segment heap where HeapWalk cannot. Available on Windows 8+ (kernelbase.dll). Wrapped
            // in try/catch at the call site in case the export is unavailable on the host OS.
            [StructLayoutAttribute(LayoutKind.Sequential)]
            public struct HEAP_SUMMARY
            {
                public uint cb;                 // sizeof(HEAP_SUMMARY); must be set before the call
                public UIntPtr cbAllocated;
                public UIntPtr cbCommitted;
                public UIntPtr cbReserved;
                public UIntPtr cbMaxReserve;
            }

            [DllImport("kernelbase.dll", SetLastError = true)]
            static extern bool HeapSummary(IntPtr hHeap, uint dwFlags, ref HEAP_SUMMARY lpSummary);

            public static bool HeapDiagnostics { get; set; }

            public struct HeapAllocationSizes
            {
                public long Committed { get; set; }
                public long Reserved { get; set; }
                public long Unknown { get; set; }

                public List<KeyValuePair<long, int>> CommittedSizes { get; set; }
                public List<KeyValuePair<string, int>> StringCounts { get; set; }

                public override string ToString()
                {
                    return string.Format("{0:F2}, {1:F2}, {2:F2}",
                        Committed / (double)MB,
                        Reserved / (double)MB,
                        Unknown / (double)MB);
                }
            }

            private static readonly SizeTracker[] TRACK_SIZES = {new SizeTracker(120), new SizeTracker(624)};

            private class SizeTracker
            {
                private static int _dumps;

                public static void NextDump()
                {
                    _dumps++;
                }

                private readonly int _size;
                private readonly HashSet<IntPtr> _seenAllocations = new HashSet<IntPtr>();
                private TextWriter _currentDump;

                public SizeTracker(int size)
                {
                    _size = size;
                }

                private string DumpFile => "SizeDump" + _size + "_" + _dumps + ".txt";

                public void OpenDumpFile(string dmpDir)
                {
                    if (!Directory.Exists(dmpDir))
                        Directory.CreateDirectory(dmpDir);
                    _currentDump = new StreamWriter(new FileStream(Path.Combine(dmpDir, DumpFile), FileMode.Create));
                }

                public void CloseDumpFile()
                {
                    if (_currentDump != null)
                    {
                        _currentDump.Close();
                        _currentDump = null;
                    }
                }

                public void DumpUnseenSize(IntPtr pData, byte[] byteData)
                {
                    if (_currentDump != null && byteData.Length == _size && !_seenAllocations.Contains(pData))
                    {
                        DumpBytes(byteData);
                        _currentDump.WriteLine();
                        _seenAllocations.Add(pData);
                    }
                }

                private const int DUMP_WIDTH = 16;

                private void DumpBytes(byte[] byteData)
                {
                    int charPrintCount = Characters(byteData.Length);
                    for (int i = 0; i < charPrintCount; i++)
                    {
                        if (i < byteData.Length)
                        {
                            var b = byteData[i];
                            _currentDump.Write(b.ToString("X2"));
                        }
                        else
                        {
                            _currentDump.Write("  ");
                        }
                        _currentDump.Write(' ');
                        if (i % DUMP_WIDTH == DUMP_WIDTH - 1)
                        {
                            for (int j = DUMP_WIDTH - 1; j >= 0; j--)
                            {
                                int byteIndex = i - j;
                                var bc = byteIndex < byteData.Length ? byteData[byteIndex] : (byte) 0x20;
                                if (IsPrintableLowerAscii(bc))
                                    _currentDump.Write((char) bc);
                                else
                                    _currentDump.Write(".");
                            }
                            _currentDump.WriteLine();
                        }
                    }
                }

                private int Characters(int byteDataLength)
                {
                    return (Math.Max(0, byteDataLength-1) / DUMP_WIDTH + 1) * DUMP_WIDTH;
                }
            }

            public static HeapAllocationSizes[] GetProcessHeapSizes(string dmpDir)
            {
                if (HeapDiagnostics && dmpDir != null)
                {
                    SizeTracker.NextDump();
                    TRACK_SIZES.ForEach(t => t.OpenDumpFile(dmpDir));
                }
                var count = GetProcessHeaps(0, null);
                var buffer = new IntPtr[count];
                GetProcessHeaps(count, buffer);
                var sizes = new HeapAllocationSizes[count];

                // net8: never walk. HeapLock/HeapWalk fault with a fatal, non-catchable AccessViolation on
                // a Windows Segment Heap (the default on Windows Server + Windows containers) AND on some
                // classic-signature heaps -- e.g. HEAP_NO_SERIALIZE ones with a null lock -- and no cheap
                // heap-type check reliably tells the safe ones from the unsafe ones across Windows builds
                // (a segment-signature check still crashed on HeapLock on the TeamCity Windows Server
                // agent). HeapSummary never walks and works on every heap, so use it for the
                // committed/reserved totals. cbAllocated matches the walk's "busy bytes" Committed
                // semantics (and is the more sensitive leak signal); leak tracking keeps working. The
                // per-block HeapDiagnostics detail is net472-only.
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        var summary = new HEAP_SUMMARY { cb = (uint)Marshal.SizeOf(typeof(HEAP_SUMMARY)) };
                        if (HeapSummary(buffer[i], 0, ref summary))
                        {
                            sizes[i].Committed += (long)summary.cbAllocated.ToUInt64();
                            sizes[i].Reserved += (long)summary.cbReserved.ToUInt64();
                        }
                    }
                    catch (Exception)
                    {
                        // HeapSummary unavailable on this OS; leave this heap's totals at zero.
                    }
                }
                if (HeapDiagnostics)
                    TRACK_SIZES.ForEach(t => t.CloseDumpFile());
                return sizes;
            }

            private static IEnumerable<string> FindStrings(byte[] byteData)
            {
                const int MIN_STRING_LENGTH = 8;
                var byteSb = new StringBuilder();
                bool inString = false;
                for (var j = 0; j < byteData.Length; j++)
                {
                    var b = byteData[j];
                    if (IsPrintableLowerAscii(b))
                    {
                        inString = true;
                        byteSb.Append((char) b);
                    }
                    else if (inString && b == 0)
                    {
                        // Support for Unicode strings where characters will
                        // be alternating printable with zeros
                        inString = false;   // If the next character is not printable, accumulation will end
                    }
                    else
                    {
                        if (byteSb.Length >= MIN_STRING_LENGTH)
                            yield return byteSb.ToString();
                        byteSb.Clear();
                        inString = false;
                    }
                }

                if (byteSb.Length >= MIN_STRING_LENGTH)
                    yield return byteSb.ToString(); // Add the last string
            }

            private static bool IsPrintableLowerAscii(byte b)
            {
                return 32 <= b && b <= 126;
            }

            public static void FlushMemory()
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                {
                    // Dispose the Process, or its handle stays open until a finalizer runs and
                    // shows up as a +1 in the handle count sampled after this.
                    using var current = Process.GetCurrentProcess();
                    SetProcessWorkingSetSize(current.Handle, -1, -1);
                }
            }

            /// <summary>
            /// A full, compacting collection whose purpose is a quiet measurement point: after
            /// it, private bytes should be what the process truly holds, not what the GC has
            /// decided to keep on hand for the next allocations.
            /// </summary>
            /// <remarks>
            /// <para>The regions-based GC (.NET 7+) retains a budget of free regions after an
            /// ordinary full collection and decommits them only gradually, so a private-bytes
            /// sample taken after <c>GC.Collect()</c> lags the live size by a variable amount.
            /// In the .NET 10 nightly that showed as spikes of 400-900 MB on a ~350 MB floor
            /// where the .NET Framework run of the same suite was smooth - noise that made the
            /// private-bytes axis useless for leak detection. <c>GCCollectionMode.Aggressive</c>
            /// is the mode the runtime provides for "the process is about to go idle": it
            /// compacts every generation - on .NET 9+ the LOH included - and decommits as much
            /// as it can. It is more expensive than a plain collection, which is why it is used
            /// here in the test harness and not in Skyline.</para>
            /// <para>A per-sample collection rather than a process-wide GC setting on purpose:
            /// it leaves the GC every test runs under identical to production, and the one
            /// setting measured against it (the segments GC, <c>DOTNET_GCName=clrgc.dll</c>)
            /// was clearly worse. Measured on the twelve spikiest nightly tests (2026-09-16):
            /// private bytes above managed + heaps went from a median of 355 MB (max 1.9 GB) to
            /// a near-constant 31-33 MB; wall time unchanged within run-to-run noise on that
            /// slice and on 179 TestData tests. The per-test seconds in the log stop before
            /// this runs, so only whole-run time reflects its cost.</para>
            /// </remarks>
            public static void CollectForMeasurement()
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
        }

        private int GetHandleCount(User32Test.HandleType handleType)
        {
            if (handleType == User32Test.HandleType.total)
                return _process.HandleCount;

            return _process.GetGuiResources(handleType);
        }

        private static void Try<TEx>(Action action, int loopCount, bool throwOnFailure = true, int milliseconds = 500) 
            where TEx : Exception
        {
            for (int i = 1; i < loopCount; i++)
            {
                try
                {
                    action();
                    return;
                }
                catch (TEx)
                {
                    Thread.Sleep(milliseconds);
                }
            }

            // Try the last time, and let the exception go.
            if (throwOnFailure)
                action();
        }

        private const int MB = 1024 * 1024;

        public double TotalMemory { get { return TotalMemoryBytes / (double) MB; } }

        public double CommittedMemory { get { return CommittedMemoryBytes / (double)MB; } }

        public double ManagedMemory { get { return ManagedMemoryBytes / (double) MB; } }


        private static readonly object _logLock = new object();
        [StringFormatMethod("info")]
        public void Log(string info, params object[] args)
        {
            lock (_logLock)
            {
                Log(_log, info, args);
            }
        }

        [StringFormatMethod("info")]

        // N.B. not thread safe, use the non-static version (which calls this) from any RunTests object
        public static void Log(StreamWriter log, string info, params object[] args)
        {
            Console.Write(info, args);
            Console.Out.Flush(); // Get this info to TeamCity or SkylineTester ASAP
            if (log != null)
            {
                log.Write(info, args);
                log.Flush();
            }
        }

        /// <summary>
        /// Handles all post-test profiling: GC leak checks, the keyboard tooltip table check,
        /// dotMemory snapshots, and ProfilingComplete signaling. Returns the exception to
        /// propagate (may be the original or a new GC-LEAK or GC-COST exception). The keyboard
        /// tooltip table check writes its lines to postResultLog, for the caller to log after
        /// the test's result line, and applies maxToolTipTableCapacity in place of its default
        /// limit when the test sets one.
        /// </summary>
        private Exception HandlePostTestProfiling(string testName, int? maxToolTipTableCapacity, int pass,
            int testNumber, Exception exception, StringBuilder postResultLog)
        {
            // Check for GC leaks - objects registered by test code that should
            // have been collected after FlushMemory's full GC cycle.
            var gcLeakMessage = GarbageCollectionTracker.CheckAfterTest(
                testName, DotMemoryWarmupRuns, exception, Log);
            if (gcLeakMessage != null)
            {
                Log("!!! {0} GC-LEAK {1}\n", testName, gcLeakMessage);
                exception = new Exception(gcLeakMessage);
            }

            // Report a test that filled WinForms' keyboard tooltip table, which would slow every
            // later collection, then empty the table for the next test.
            var toolTipTableMessage = KeyboardToolTipTableCheck.CheckAfterTest(testName,
                (format, args) => postResultLog.AppendFormat(format, args), maxToolTipTableCapacity);
            if (toolTipTableMessage != null)
                exception ??= new Exception(toolTipTableMessage);

            _process.Refresh();

            // Take dotMemory snapshots at configured iteration counts or test numbers
            TakeDotMemorySnapshotIfNeeded(testName);
            TakeDotMemorySnapshotAtTest(testName, pass, testNumber);

            return exception;
        }

        /// <summary>
        /// Takes dotMemory snapshots at configured iteration counts when running under dotMemory profiler.
        /// Set DotMemoryWarmupRuns > 0 to enable. DotMemoryWaitRuns controls the second snapshot:
        ///   0 = single snapshot after warmup only
        ///   N = second snapshot after warmup + N additional runs
        /// Sets ProfilingComplete after the final configured snapshot.
        /// </summary>
        private void TakeDotMemorySnapshotIfNeeded(string testName)
        {
            // Early exit if not configured - MemoryProfiler is never called,
            // so JetBrains.Profiler.Api assembly is never loaded
            if (DotMemoryWarmupRuns <= 0)
                return;

            // Pass through setting (applied on first Snapshot call)
            MemoryProfiler.CollectAllocations = DotMemoryCollectAllocations;

            if (_dotMemoryIterationCount == DotMemoryWarmupRuns)
            {
                var snapshotName = $"{testName}_Warmup_After{DotMemoryWarmupRuns}";
                Log("\n# Taking dotMemory snapshot: {0}\n", snapshotName);
                MemoryProfiler.Snapshot(snapshotName);

                // Single-snapshot mode: done after warmup
                if (DotMemoryWaitRuns <= 0)
                    ProfilingComplete = true;
            }
            else if (DotMemoryWaitRuns > 0 && _dotMemoryIterationCount == DotMemoryWarmupRuns + DotMemoryWaitRuns)
            {
                var snapshotName = $"{testName}_Analysis_After{DotMemoryWarmupRuns + DotMemoryWaitRuns}";
                Log("\n# Taking dotMemory snapshot: {0}\n", snapshotName);
                MemoryProfiler.Snapshot(snapshotName);
                ProfilingComplete = true;
            }
        }

        /// <summary>
        /// Takes a dotMemory snapshot after specific test numbers within a pass.
        /// Each matching test number is a "snapshot ticket" consumed on use.
        /// Duplicates (e.g. "5,6,5,5") allow snapshots at the same test across passes.
        /// Use -1 as a sentinel to keep running indefinitely (never matches a test).
        /// Sets ProfilingComplete when no tickets remain.
        /// </summary>
        private void TakeDotMemorySnapshotAtTest(string testName, int pass, int testNumber)
        {
            if (DotMemoryAtTests == null || !DotMemoryAtTests.Remove(testNumber))
                return;

            MemoryProfiler.CollectAllocations = DotMemoryCollectAllocations;

            var snapshotName = $"Pass{pass}_Test{testNumber}_{testName}";
            Log("\n# Taking dotMemory snapshot: {0}\n", snapshotName);
            MemoryProfiler.Snapshot(snapshotName);

            if (DotMemoryAtTests.Count == 0)
                ProfilingComplete = true;
        }

        public string TeamCityPassName(int pass)
        {
            return pass switch
            {
                0 => "Pass0_french_mzML_no_internet",
                1 => "Pass1_leak_detection",
                _ => "Pass2_general"
            };
        }

        public string TeamCityTestName(TestInfo test, int pass)
        {
            return $@"{Path.GetFileNameWithoutExtension(test.TestMethod.Module.Name)}.{TeamCityPassName(pass)}.{test.TestMethod.Name}-{Language.TwoLetterISOLanguageName}";
        }

        public void TeamCityStartTest(TestInfo test, int pass)
        {
            if (!TeamCityTestDecoration)
                return;

            string msg = string.Format(@"##teamcity[testStarted name='{0}' captureStandardOutput='true']", TeamCityTestName(test, pass));
            Console.WriteLine(msg);
            Console.Out.Flush();
            if (IsParallelClient)
            {
                _log.WriteLine(msg);
                _log.Flush();
            }
        }

        public void TeamCityFinishTest(TestInfo test, int pass, string errorMessage = null)
        {
            if (!TeamCityTestDecoration)
                return;

            if (errorMessage?.Length > 0)
            {
                // ReSharper disable LocalizableElement
                var tcMessage = new StringBuilder(errorMessage);
                tcMessage.Replace("|", "||");
                tcMessage.Replace("'", "|'");
                tcMessage.Replace("\n", "|n");
                tcMessage.Replace("\r", "|r");
                tcMessage.Replace("[", "|[");
                tcMessage.Replace("]", "|]");
                string failMsg = string.Format("##teamcity[testFailed name='{0}' message='{1}']", TeamCityTestName(test, pass), tcMessage);
                Console.WriteLine(failMsg);
                if (IsParallelClient)
                    _log.WriteLine(failMsg);
                // ReSharper restore LocalizableElement
            }

            string msg = string.Format(@"##teamcity[testFinished name='{0}' duration='{1}']", TeamCityTestName(test, pass), LastTestDuration);
            Console.WriteLine(msg);
            Console.Out.Flush();
            if (IsParallelClient)
            {
                _log.WriteLine(msg);
                _log.Flush();
            }
        }

        /// <param name="testDll">The test assembly, by name next to TestRunner or by full path</param>
        /// <param name="loader">How to load it. Defaults to <see cref="LoadFromAssembly.Try"/>,
        /// which is what TestRunner needs: it goes on to RUN these tests, so the assemblies have to
        /// load the way they will at execution time. A caller that only reads names - a test tree -
        /// passes <see cref="LoadFromAssembly.TryWithoutLocking"/> instead, so that browsing a build
        /// directory does not take a write lock on everything in it.</param>
        public static IEnumerable<TestInfo> GetTestInfos(string testDll, Func<string, Assembly> loader = null)
        {
            var dllPath = GetAssemblyPath(testDll);
            // Not every test project is necessarily deployed next to TestRunner (each net8 SDK
            // project builds to its own bin). A test DLL that isn't present simply has no tests.
            if (!File.Exists(dllPath))
                yield break;
            var assembly = (loader ?? LoadFromAssembly.Try)(dllPath);
            var types = assembly.GetTypes();

            foreach (var type in types)
            {
                if (type.IsClass && HasAttribute(type, "TestClassAttribute"))
                {
                    if (!DerivesFromAbstractUnitTest(type))
                    {
                        Console.WriteLine($@"ERROR: {type.Name} does not derive from AbstractUnitTest!"); 
                    }
                    MethodInfo testInitializeMethod = null;
                    MethodInfo testCleanupMethod = null;
                    var methods = type.GetMethods();
                    foreach (var method in methods)
                    {
                        if (HasAttribute(method, "TestInitializeAttribute"))
                            testInitializeMethod = method;
                        if (HasAttribute(method, "TestCleanupAttribute"))
                            testCleanupMethod = method;
                    }
                    foreach (var method in methods)
                    {
                        if (HasAttribute(method, "TestMethodAttribute"))
                            yield return new TestInfo(type, method, testInitializeMethod, testCleanupMethod);
                    }
                }
            }
        }

        private static bool DerivesFromAbstractUnitTest(Type type)
        {
            while (type != null)
            {
                if (type.Name == "AbstractUnitTest")
                    return true;
                type = type.BaseType;
            }
            return false;
        }

        public static Attribute GetAttribute(MemberInfo info, string attributeName)
        {
            var attributes = info.GetCustomAttributes(false);
            return attributes.OfType<Attribute>()
                .FirstOrDefault(attribute => attribute.ToString().EndsWith(attributeName));
        }

        // Determine if the given class or method from an assembly has the given attribute.
        private static bool HasAttribute(MemberInfo info, string attributeName)
        {
            return GetAttribute(info, attributeName) != null;
        }

        public static string RunCommand(string command, string args, string message, bool useShellExecute = false, bool elevated = false)
        {
            var psi = new ProcessStartInfo(command, args)
            {
                RedirectStandardOutput = !useShellExecute,
                RedirectStandardError = !useShellExecute,
                UseShellExecute = useShellExecute,
                CreateNoWindow = !useShellExecute
            };
            if (elevated)
                psi.Verb = "runas";

            var p = Process.Start(psi);

            var output = new StringBuilder();

            if (!useShellExecute)
            {
                var reader = new ProcessStreamReader(p);
                string line;
                while (!(line = reader.ReadLine()).IsNullOrEmpty())
                    output.AppendLine(line);
            }

            p?.WaitForExit();
            if (p == null || p.ExitCode != 0)
                throw new InvalidOperationException($"{message}\r\n\r\nDetails:\r\n'\"{command}\" {args}' returned an error ({output.ToString().Trim()});");
             
            return output.ToString();
        }

        public const string DOCKER_IMAGE_NAME = "chambm/always_up_runner";

        public const string IS_DOCKER_RUNNING_MESSAGE = "Is Docker Desktop installed and is the daemon running? " +
                                                        GETTING_PARALLEL_TESTING_WORKING;

        public const string GETTING_PARALLEL_TESTING_WORKING =
            "See the parallelmode wiki page for setup information on parallel testing for Skyline: " +
            "https://skyline.ms/parallelmode.url";

        public static string ALWAYS_UP_RUNNER_REPO => Path.Combine(PathEx.GetDownloadsPath(), @"AlwaysUpRunner-master");
        public static string ALWAYS_UP_SERVICE_EXE => Path.Combine(ALWAYS_UP_RUNNER_REPO, @"AlwaysUpService.exe");

        /// <summary>
        /// How long to wait for "docker ps" when listing workers. Bounded because every caller is
        /// somewhere a hang is unacceptable: the end of a run, a ProcessExit handler the runtime
        /// gives about two seconds, and SkylineTester's UI thread at the start of every run. A
        /// daemon that is starting or wedged makes the CLI block rather than fail, and none of
        /// those callers can afford to wait for it.
        /// </summary>
        private const int DOCKER_LIST_TIMEOUT_MILLIS = 10 * 1000;

        public static IEnumerable<string> GetDockerWorkerNames()
        {
            string dockerPsOutput = RunCommandBounded("docker", "ps --format \"{{.Names}}\" -f \"ancestor=chambm/always_up_runner\"",
                IS_DOCKER_RUNNING_MESSAGE, DOCKER_LIST_TIMEOUT_MILLIS);
            // Split on either ending. The docker CLI writes LF, not CRLF, so splitting on
            // Environment.NewLine returns ONE string holding every name - which matches no
            // container, so teardown silently kills nothing.
            foreach (var dockerWorkerName in dockerPsOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                yield return dockerWorkerName;
        }

        /// <summary>
        /// How long to wait for "docker kill" on the way out of a run. Generous for a command that
        /// normally returns in well under a second, but finite: a wedged daemon must not keep a
        /// finished run alive.
        /// </summary>
        private const int DOCKER_KILL_TIMEOUT_MILLIS = 30 * 1000;

        public static void KillParallelWorkers(Process hostWorker, string workerNames = null, string runTag = null)
        {
            // Kill the host worker before asking docker for anything. Listing the containers shells out
            // to docker, which throws if it is absent or wedged, and that must not be what stops the
            // host worker from being killed.
            try
            {
                // The caller holds the Process rather than its id, so this cannot reach a stranger
                // that inherited a recycled pid, and it needs no guess about the process name -
                // under coverage the host worker runs as dotCover rather than as TestRunner.
                if (hostWorker != null && !hostWorker.HasExited)
                    hostWorker.Kill();
            }
            catch (InvalidOperationException)
            {
                // Process.Kill() on a process that has already exited, which is the ordinary end of a
                // run that finished on its own. (Process.GetProcessById threw ArgumentException for
                // this; holding the Process instead means the exit race arrives as this type.)
            }
            catch (Exception ex)
            {
                Console.WriteLine(@"Failed to kill host worker process: " + ex.Message);
            }

            string namesToKill;
            try
            {
                namesToKill = GetWorkersStillRunning(workerNames, runTag);
            }
            catch (Exception ex)
            {
                // Docker may be absent or wedged. Fall back to killing whatever was launched: a kill
                // for a container that is already gone is noisy, and leaking one is worse than noisy.
                Console.WriteLine(@"Could not list running workers: " + ex.Message);
                namesToKill = workerNames ?? string.Empty;
            }

            if (string.IsNullOrEmpty(namesToKill))
                return; // No containers to kill

            KillWorkers(namesToKill.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        }

        /// <summary>
        /// Runs a command and gives up after <paramref name="timeoutMillis"/> rather than waiting
        /// forever. For callers on a path where blocking is worse than not knowing the answer.
        /// </summary>
        private static string RunCommandBounded(string command, string args, string message, int timeoutMillis)
        {
            var psi = new ProcessStartInfo(command, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            var p = Process.Start(psi);
            if (p == null)
                throw new InvalidOperationException(message);

            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMillis))
            {
                // Leave it running rather than adding another wait to a path that is already over
                // budget. The caller gets an exception, which every one of them treats as "docker
                // could not answer" and carries on.
                throw new InvalidOperationException(
                    string.Format(@"{0} ('{1} {2}' did not finish within {3} ms)", message, command, args, timeoutMillis));
            }

            if (p.ExitCode != 0)
                throw new InvalidOperationException($"{message}\r\n\r\nDetails:\r\n'\"{command}\" {args}' returned an error;");

            return output.Result;
        }

        /// <summary>
        /// Stops the named worker containers. Shared by teardown at the end of a run and by
        /// SkylineTester offering to clear leftovers before one starts.
        /// </summary>
        public static void KillWorkers(ICollection<string> workerNames)
        {
            if (workerNames == null || workerNames.Count == 0)
                return;

            var names = string.Join(@" ", workerNames);
            Console.WriteLine(@$"Sending docker kill command to: {names}");
            var psi = new ProcessStartInfo(@"docker", $@"kill {names}")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            var killProcess = Process.Start(psi);

            // Bounded, because this runs on the way out. A wedged docker daemon makes the CLI hang
            // rather than fail, and an unbounded wait here holds the whole run open at the moment it
            // is trying to end - turning a leaked container into a run that never exits.
            if (killProcess != null && !killProcess.WaitForExit(DOCKER_KILL_TIMEOUT_MILLIS))
                Console.WriteLine(@$"docker kill did not finish within {DOCKER_KILL_TIMEOUT_MILLIS} ms; containers may still be running: {names}");
        }

        /// <summary>
        /// Every worker container currently running, trimmed and without blanks.
        /// </summary>
        public static IEnumerable<string> GetRunningWorkerNames()
        {
            return GetDockerWorkerNames().Select(name => name.Trim()).Where(name => !string.IsNullOrEmpty(name));
        }

        /// <summary>
        /// The worker containers still running that belong to the run tagged <paramref name="runTag"/>,
        /// whether or not this process still knows the names it launched.
        /// <para>Scoping by the run tag is what lets teardown be thorough AND safe. Killing exactly the
        /// remembered names misses a container whose name was never recorded, and killing every worker
        /// on the machine reaches a concurrent run's containers - neither is acceptable, and the run
        /// timestamp already embedded in every name answers it precisely.</para>
        /// </summary>
        private static string GetWorkersStillRunning(string workerNames, string runTag)
        {
            var running = new HashSet<string>(GetRunningWorkerNames(), StringComparer.OrdinalIgnoreCase);

            // Names this run is known to have launched, plus anything else carrying its tag.
            var mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(workerNames))
            {
                foreach (var launched in workerNames.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                             .Where(running.Contains))
                {
                    mine.Add(launched);
                }
            }
            if (!string.IsNullOrEmpty(runTag))
            {
                foreach (var tagged in running.Where(name => name.IndexOf(runTag, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    mine.Add(tagged);
                }
            }
            return string.Join(@" ", mine);
        }

        /// <summary>
        /// Kills the parallel workers when disposed, so they are torn down on every exit from a
        /// parallel run.
        /// <para>A worker is a container, and a container outlives the run that started it unless
        /// something stops it. Teardown used to hang solely off the console control handler, which
        /// only fires when the process is terminated from outside, so a run that simply FINISHED left
        /// its workers alive. They then held the mounted checkout open indefinitely - long enough to
        /// wedge a later run's staging step with no error, just silence.</para>
        /// </summary>
        public class ParallelWorkerTeardown : IDisposable
        {
            private readonly Func<Process> _getHostWorker;
            private readonly Func<string> _getWorkerNames;
            private readonly string _runTag;
            private int _torndown;

            /// <summary>
            /// The scope currently in force, for <see cref="TearDownNow"/>.
            /// </summary>
            private static ParallelWorkerTeardown _current;

            /// <summary>
            /// Tears down the workers of the run in progress, for code about to call
            /// <see cref="Environment.Exit"/> - which runs no finally block, and whose ProcessExit
            /// handlers .NET Framework cuts off after about two seconds. Docker cannot be relied on
            /// to answer in that budget, so an exit that means to clean up has to say so here first
            /// rather than leave it to the runtime.
            /// </summary>
            public static void TearDownNow()
            {
                _current?.TearDown();
            }

            /// <param name="getHostWorker">Reads the host worker process at teardown time, or null if
            /// there is none. Deferred for the same reason as the names: the host worker has not been
            /// launched yet when this scope is created, so reading it now yields null</param>
            /// <param name="getWorkerNames">Reads the launched worker names at teardown time, since
            /// workers are still being launched when this scope is created</param>
            /// <param name="runTag">The timestamp this run embeds in the names of the containers it
            /// launches. It is what makes "this run's workers" answerable without a name list, so
            /// teardown can be thorough without reaching a concurrent run's containers</param>
            public ParallelWorkerTeardown(Func<Process> getHostWorker, Func<string> getWorkerNames, string runTag)
            {
                _getHostWorker = getHostWorker;
                _getWorkerNames = getWorkerNames;
                _runTag = runTag;
                _current = this;

                // Environment.Exit does NOT run finally blocks, and this scope surrounds code that
                // leaves through several of them - so disposing at the end of the block cannot be the
                // only way teardown happens, or an early exit leaks every container it launched.
                // ProcessExit does run on Environment.Exit, which closes that hole. It still does not
                // run when the process is killed outright (SkylineTester stopping a run), and nothing
                // inside the process can - that path is covered by reporting orphans on the next run.
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            }

            private void OnProcessExit(object sender, EventArgs e)
            {
                TearDown();
            }

            public void Dispose()
            {
                AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
                TearDown();
                _current = null;
            }

            /// <summary>
            /// Runs once however many times it is called: Dispose and ProcessExit both reach here on a
            /// normal run, and killing the same host worker twice would report a spurious failure.
            /// </summary>
            private void TearDown()
            {
                if (Interlocked.Exchange(ref _torndown, 1) != 0)
                    return;

                try
                {
                    KillParallelWorkers(_getHostWorker(), _getWorkerNames(), _runTag);
                }
                catch (Exception ex)
                {
                    // Never let teardown replace the result of the run it is cleaning up after
                    Console.WriteLine(@"Failed to tear down parallel workers: " + ex.Message);
                }
            }
        }
    }
}

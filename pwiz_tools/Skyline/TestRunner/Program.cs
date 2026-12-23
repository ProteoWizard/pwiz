/*
 * Original author: Don Marsh <donmarsh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2012 University of Washington - Seattle, WA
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Ionic.Zip;
using Microsoft.Win32;
using NetMQ;
using NetMQ.Sockets;
using Newtonsoft.Json.Linq;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util;
//WARNING: Including TestUtil in this project causes a strange build problem, where the first
//         build from Visual Studio after a full bjam build removes all of the Skyline project
//         root files from the Skyline bin directory, leaving it un-runnable until a full
//         rebuild is performed.  Do not commit a reference to TestUtil to this project without
//         testing this case and getting someone else to validate that you have fixed this
//         problem.
//using pwiz.SkylineTestUtil;
using TestRunnerLib;
using TestRunnerLib.PInvoke;


namespace TestRunner
{
    internal static class Program
    {
        private static readonly string[] TEST_DLLS = { "Test.dll", "TestUI.dll", "TestData.dll", "TestConnected.dll", "TestFunctional.dll", "TestTutorial.dll", "CommonTest.dll", "TestPerf.dll" };

        private static readonly string executingDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        private static readonly string[] allLanguages = new FindLanguages(executingDirectory, "en-US", "fr-FR", "tr-TR").Enumerate().ToArray(); // Languages used in pass 1, and in pass 2 perftets
        private static readonly string[] qualityLanguages = allLanguages.Where(l => !l.StartsWith("tr")).ToArray(); // "fr" and "tr" pretty much test the same thing, so just use fr in pass 2

        private const int LeakTrailingDeltas = 7;   // Number of trailing deltas to average and check against thresholds below
        // CONSIDER: Ideally these thresholds would be zero, but memory and handle retention are not stable enough to support that
        //           The problem is that we don't reliably return to exactly the same state during EndTest and these numbers go both up and down
        private const int KB = 1024;
        private static LeakTracking LeakThresholds = new LeakTracking
        {
            // Average delta per test between 8 runs (7 deltas)
            TotalMemory = 150 * KB, // Too much variance to track leaks in just 12 runs
            HeapMemory = 20 * KB,
            ManagedMemory = 8 * KB,
            TotalHandles = 2,
            UserGdiHandles = 1
        };
        private const int CrtLeakThreshold = 1000;  // No longer used
        private const int LeakCheckIterations = 24; // Maximum number of runs to try to achieve below thresholds for trailing deltas
        private static bool IsFixedLeakIterations { get { return false; } } // CONSIDER: It would be nice to make this true to reduce test run count variance

        class ExpandedLeakCheck
        {
            public ExpandedLeakCheck(int? iterations = null, bool reportLeakEarly = false)
            {
                Iterations = iterations ?? LeakCheckIterations * 2;
                ReportLeakEarly = reportLeakEarly;
            }

            /// <summary>
            /// Only if <see cref="ReportLeakEarly"/> is false, the number of
            /// iterations used to detect a leak is extended to this value.
            /// </summary>
            public int Iterations { get; set; }

            /// <summary>
            /// Leaks get reported at the normal number of iterations. If a leak
            /// is detected testing begins an infinite loop on the failing test
            /// to get more information on whether it is truly leaking.
            /// </summary>
            public bool ReportLeakEarly { get; set; }
        }

        // These tests get extra runs to meet the leak thresholds
        private static Dictionary<string, ExpandedLeakCheck> LeakCheckIterationsOverrideByTestName = new Dictionary<string, ExpandedLeakCheck>
        {
            // These tests check leaks at the normal time and then start an infinite
            // loop when a leak is detected.
            {"TestGroupedStudiesTutorialDraft", new ExpandedLeakCheck(LeakCheckIterations * 4, true)},
            {"TestInstrumentInfo", new ExpandedLeakCheck(LeakCheckIterations * 2, true)},
            // These tests expand the number of iterations before reporting a leak
            // with no potential for infinite looping on a detected leak.
            {"TestLibraryExplorer", new ExpandedLeakCheck()},
            {"TestLibraryExplorerAsSmallMolecules", new ExpandedLeakCheck()},
            // Native heap keeps growing while tiered JIT recompiles the vendor readers' hot methods,
            // and Mobilion's SDK frees its internal HDF5 caches only periodically
            {"TestTicChromatogram", new ExpandedLeakCheck()},
            // Native heap climbs for 15-25 iterations while tiered JIT recompiles the mzML reader's hot
            // methods, then drops back; flat with DOTNET_TieredCompilation=0
            {"AgilentMseChromatogramTest", new ExpandedLeakCheck()},
            {"AgilentMseChromatogramTestAsSmallMolecules", new ExpandedLeakCheck()},
            {"AgilentMseChromatogramTestAsSmallMoleculeMasses", new ExpandedLeakCheck()},
            {"AgilentMseChromatogramTestAsNegativeSmallMolecules", new ExpandedLeakCheck()},
            // Tests which show the native common file dialog need more iterations to stabilize
            // because the Windows shell cache grows
            {"TestNativeFileDialog", new ExpandedLeakCheck(LeakCheckIterations * 4)},
            {"TestNativeMessageBox", new ExpandedLeakCheck(LeakCheckIterations * 4)},
            {"TestLayoutExportImport", new ExpandedLeakCheck(LeakCheckIterations * 4)}
        };

        //  These tests only need to be run once, regardless of language, so they get turned off in pass 0 after a single invocation
        public static string[] RunOnceTestNames = { "AaantivirusTestExclusion", "CodeInspection" };

        // These tests are allowed to fail the total memory leak threshold, and extra iterations are not done to stabilize a spiky total memory distribution
        public static string[] MutedTotalMemoryLeakTestNames = { "TestMs1Tutorial", "TestGroupedStudiesTutorialDraft", "TestPermuteIsotopeModifications" };

        // These tests are allowed to fail the heap memory leak threshold, and extra iterations are not done to stabilize a spiky total memory distribution
        public static string[] MutedHeapMemoryLeakTestNames = { };

        // These tests are allowed to fail the total handle leak threshold, and extra iterations are not done to stabilize a spiky total handle distribution
        public static string[] MutedTotalHandleLeakTestNames = { };

        // These tests are allowed to fail the user/GDI handle leak threshold, and extra iterations are not done to stabilize a spiky handle distribution
        public static string[] MutedUserGdiHandleLeakTestNames = { };

        private static int GetLeakCheckIterations(TestInfo test)
        {
            return LeakCheckIterationsOverrideByTestName.TryGetValue(test.TestMethod.Name, out var value)
                ? value.Iterations
                : LeakCheckIterations;
        }

        private static bool GetLeakCheckReportEarly(TestInfo test)
        {
            return LeakCheckIterationsOverrideByTestName.ContainsKey(test.TestMethod.Name) &&
                   LeakCheckIterationsOverrideByTestName[test.TestMethod.Name].ReportLeakEarly;
        }


        private struct LeakTracking
        {
            public LeakTracking(RunTests runTests) : this()
            {
                TotalMemory = runTests.TotalMemoryBytes;
                HeapMemory = runTests.CommittedMemoryBytes;
                ManagedMemory = runTests.ManagedMemoryBytes;
                TotalHandles = runTests.LastTotalHandleCount;
                UserGdiHandles = runTests.LastUserHandleCount + runTests.LastGdiHandleCount;
            }

            public double TotalMemory { get; set; }
            public double HeapMemory { get; set; }
            public double ManagedMemory { get; set; }
            public double TotalHandles { get; set; }
            public double UserGdiHandles { get; set; }

            public bool BelowThresholds(LeakTracking leakThresholds, string testName)
            {
                return (TotalMemory < leakThresholds.TotalMemory || MutedTotalMemoryLeakTestNames.Contains(testName)) &&
                       (HeapMemory < leakThresholds.HeapMemory || MutedHeapMemoryLeakTestNames.Contains(testName)) &&
                       ManagedMemory < leakThresholds.ManagedMemory &&
                       (TotalHandles < leakThresholds.TotalHandles || MutedTotalHandleLeakTestNames.Contains(testName)) &&
                       (UserGdiHandles < leakThresholds.UserGdiHandles || MutedUserGdiHandleLeakTestNames.Contains(testName));
            }

            public static LeakTracking MeanDeltas(List<LeakTracking> values)
            {
                return new LeakTracking
                {
                    TotalMemory = MeanDelta(values, l => l.TotalMemory),
                    HeapMemory = MeanDelta(values, l => l.HeapMemory),
                    ManagedMemory = MeanDelta(values, l => l.ManagedMemory),
                    TotalHandles = MeanDelta(values, l => l.TotalHandles),
                    UserGdiHandles = MeanDelta(values, l => l.UserGdiHandles)
                };
            }
            private static double MeanDelta(List<LeakTracking> values, Func<LeakTracking, double> getValue)
            {
                var listDelta = new List<double>();
                for (int i = 1; i < values.Count; i++)
                    listDelta.Add(getValue(values[i]) - getValue(values[i - 1]));
                return listDelta.Average();
            }

            public string GetLeakMessage(LeakTracking leakThresholds, string testName)
            {
                var message = string.Empty;
                if (ManagedMemory >= leakThresholds.ManagedMemory)
                    message += string.Format("!!! {0} LEAKED {1:0.#} Managed bytes\r\n", testName, ManagedMemory);
                if (HeapMemory >= leakThresholds.HeapMemory && !MutedHeapMemoryLeakTestNames.Contains(testName))
                    message += string.Format("!!! {0} LEAKED {1:0.#} Heap bytes\r\n", testName, HeapMemory);
                if (TotalMemory >= leakThresholds.TotalMemory && !MutedTotalMemoryLeakTestNames.Contains(testName))
                    message += string.Format("!!! {0} LEAKED {1:0.#} bytes\r\n", testName, TotalMemory);
                if (UserGdiHandles >= leakThresholds.UserGdiHandles && !MutedUserGdiHandleLeakTestNames.Contains(testName))
                    message += string.Format("!!! {0} HANDLE-LEAKED {1:0.#} User+GDI\r\n", testName, UserGdiHandles);
                if (TotalHandles >= leakThresholds.TotalHandles && !MutedTotalHandleLeakTestNames.Contains(testName))
                    message += string.Format("!!! {0} HANDLE-LEAKED {1:0.#} Total\r\n", testName, TotalHandles);
                return string.IsNullOrEmpty(message) ? null : message;
            }

            public string GetLogMessage(string testName, int passedCount)
            {
                // Report the final mean average deltas over the passing or final 8 runs (7 deltas)
                return string.Format("# {0} deltas ({1}): {2}\r\n", testName, passedCount, this);
            }

            public override string ToString()
            {
                return string.Format("managed = {0:0.#} KB, heap = {1:0.#} KB, memory = {2:0.#} KB, user-gdi = {3:0.#}, total = {4:0.#}",
                    ManagedMemory / KB, HeapMemory / KB, TotalMemory / KB, UserGdiHandles, TotalHandles);
            }

            public LeakTracking Max(LeakTracking lastDeltas)
            {
                return new LeakTracking
                {
                    TotalMemory = Math.Max(TotalMemory, lastDeltas.TotalMemory),
                    HeapMemory = Math.Max(HeapMemory, lastDeltas.HeapMemory),
                    ManagedMemory = Math.Max(ManagedMemory, lastDeltas.ManagedMemory),
                    TotalHandles = Math.Max(TotalHandles, lastDeltas.TotalHandles),
                    UserGdiHandles = Math.Max(UserGdiHandles, lastDeltas.UserGdiHandles)
                };
            }

            public LeakTracking Min(LeakTracking lastDeltas)
            {
                return new LeakTracking
                {
                    TotalMemory = Math.Min(TotalMemory, lastDeltas.TotalMemory),
                    HeapMemory = Math.Min(HeapMemory, lastDeltas.HeapMemory),
                    ManagedMemory = Math.Min(ManagedMemory, lastDeltas.ManagedMemory),
                    TotalHandles = Math.Min(TotalHandles, lastDeltas.TotalHandles),
                    UserGdiHandles = Math.Min(UserGdiHandles, lastDeltas.UserGdiHandles)
                };
            }
        }

        /// <summary>
        /// Assembles the staged test directory that net8 tests run from, and reports what it did.
        /// </summary>
        private static int StageTests(CommandLineArgs commandLineArgs)
        {
            try
            {
                var skylineDir = GetSkylineDirectory().FullName;
                var configuration = commandLineArgs.ArgAsString("configuration");
                var stager = new TestStager(skylineDir, configuration, Console.WriteLine);

                // stageprojects= narrows staging to the projects named, comma separated.
                // SkylineTester is not in the default set - it is a dev/CI tool rather than
                // part of the product - so the only way it reaches the staging directory it
                // has to RUN from is for the build to ask for it by name. Empty means the
                // default set, which is what a plain staging pass wants.
                var projects = commandLineArgs.ArgAsString("stageprojects");
                if (!string.IsNullOrEmpty(projects))
                    stager.Projects = projects.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);

                // The portable runtime is the same bytes every time and takes about thirty
                // seconds, so a caller staging one project at a time bundles it on the first
                // pass and turns it off for the rest.
                stager.StageRuntime = commandLineArgs.ArgAsBool("stageruntime");

                stager.Stage();
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Staging failed: " + e.Message);
                return 1;
            }
        }

        static readonly string commandLineOptions =
            "?;/?;-?;help;skylinetester;debug;results;" +
            "test;skip;filter;form;" +
            "loop=0;repeat=1;pause=0;startingshot=1;random=off;offscreen=on;multi=1;wait=off;internet=off;originalurls=off;" +
            "parallelmode=off;workercount=0;waitforworkers=off;keepworkerlogs=off;checkdocker=on;workername;queuehost;workerport;workertimeout;alwaysupcltpassword;skipsystemheaps=off;" +
            "coverage=off;dotcoverexe=jetbrains.dotcover.commandlinetools\\2023.3.3\\tools\\dotCover.exe;" +
            "maxsecondspertest=-1;" +
            "demo=off;showformnames=off;dpiaware=off;status=off;buildcheck=0;aiconnector=off;" +
            "stage=off;configuration=Debug;stageprojects=;stageruntime=on;" +
            "quality=off;qualityonly=off;pass0=off;pass1=off;pass2=on;" +
            "perftests=off;perffirst=off;" +
            "retrydatadownloads=off;" +
            "runsmallmoleculeversions=off;" +
            "recordauditlogs=off;" +
            "clipboardcheck=off;profile=off;vendors=on;language=fr-FR,en-US;" +
            "log=TestRunner.log;report=TestRunner.log;dmpdir=Minidumps;" +
            "teamcitytestdecoration=off;teamcitytestsuite=;teamcitycleanup=off;" +
            "verbose=off;listonly;showheader=on;" +
            "reportheaps=off;reporthandles=off;sorthandlesbycount=off;" +
            "dotmemorywarmup=5;dotmemorywaitruns=0;dotmemorycollectallocations=off;dotmemoryattests";

        private static readonly string dotCoverFilters = "/Filters=+:module=TestRunner /Filters=+:module=Skyline-daily /Filters=+:module=Skyline* /Filters=+:module=CommonTest " +
                                                         "/Filters=+:module=Test* /Filters=+:module=MSGraph /Filters=+:module=ProteomeDb /Filters=+:module=BiblioSpec " +
                                                         "/Filters=+:module=pwiz.Common* /Filters=+:module=ProteowizardWrapper* /Filters=+:module=BullseyeSharp /Filters=+:module=PanoramaClient " +
                                                         "/Filters=-:class=alglib /Filters=-:class=Inference.*";

        [STAThread, MethodImpl(MethodImplOptions.NoOptimization)]
        static int Main(string[] args)
        {
            // As shipping Skyline does, and earlier than its Main could here: hundreds of tests run
            // in this process first, and any that opens a real file dialog can load a shell
            // extension's older msvcp140, which every native library loaded afterwards would bind to.
            Pwiz.Util.Misc.AppLocalCrt.Pin();
            Console.OutputEncoding = Encoding.UTF8;

            // dpiaware=on runs the tests system-DPI-aware, like shipping Skyline, so tutorial
            // screenshots are taken at the display scale. It must precede SetDefaultFont, which
            // fixes WinForms scaling. The default stays DPI-unaware: 96-DPI test geometry.
            if (new CommandLineArgs(args, commandLineOptions).ArgAsBool("dpiaware"))
                Application.SetHighDpiMode(HighDpiMode.SystemAware);

            // Pin the WinForms default font exactly as shipping Skyline does, before any control
            // is created. Skyline sets this in its own Main, but by the time the first functional
            // test calls that, hundreds of unit tests have run in this process and may already
            // have created a window - after which the font can no longer be set. Doing it here
            // guarantees every test sees the same metrics as the shipping app.
            pwiz.Skyline.Program.SetDefaultFont();

            // Opt the test runner into the latest WinForms accessibility level by explicitly setting
            // all four UseLegacyAccessibilityFeatures switches to false BEFORE any control is created.
            // This is test-host only -- it does not change shipping Skyline behavior.
            //
            // Why: at this exe's framework-default accessibility behavior (it targets .NET 4.7.2),
            // closing a window does not release some UI Automation accessible-object provider handles,
            // so the post-test GC check reports SkylineWindow/SrmDocument as not collected. Determined
            // empirically on the affected Windows Server 2022 agent by toggling these switches: the
            // framework default leaks, all-false (latest level) is clean, and all-true (full legacy) is
            // also clean -- i.e. it is the intermediate default level that leaks, not either extreme.
            //
            // These must be set EXPLICITLY: WinForms resolves the effective accessibility level from the
            // four switches, applying target-framework defaults to any left unset, so leaving them unset
            // is NOT the same as setting them false. (AppContext.TryGetSwitch also reports false for an
            // unset switch, so the difference is not visible by reading the switch values back -- only by
            // behavior.) Setting all four is intentional: it lands on the latest level regardless of where
            // the framework default sits, and is harmless.
            //
            // Alternative: setting all four to TRUE (full legacy accessibility) was also observed to stop
            // the leak, by disabling the modern UI Automation provider path entirely. That is a larger
            // behavioral change, kept as a note in case the latest-level behavior regresses in a future
            // framework.
            AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures", false);
            AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures.2", false);
            AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures.3", false);
            AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures.4", false);

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += ThreadExceptionEventHandler;

            _testRunStartTime = DateTime.UtcNow;

            // Let .NET 8 tool apphosts that tests spawn (BlibBuild.exe, BlibFilter.exe, SkylineCmd.exe, ...)
            // resolve the runtime. This process itself runs via the staged dotnet.exe muxer, which self-locates
            // its runtime with no env var; but a bare apphost launched via ProcessRunner does not use the muxer --
            // it looks for DOTNET_ROOT, a global install, or a co-located hostfxr.dll. In the Docker worker the
            // image has no global .NET and the AlwaysUp .\TestUser service session does not inherit `docker run -e`
            // vars, so without this the apphost dies with 0x80008083 "Failed to resolve hostfxr.dll", hanging or
            // failing every library-build/tool test and taking its worker down. Setting DOTNET_ROOT in THIS
            // process's environment is inherited by the child processes it spawns (which read the process env,
            // not the service session), sidestepping that limitation.
            SetDotNetRootForChildApphosts();

            // Parse command line args and initialize default values.
            var commandLineArgs = new CommandLineArgs(args, commandLineOptions);

            // skipsystemheaps=on is a manual escape hatch to skip the GetProcessHeapSizes system-heap
            // accounting entirely. It is no longer needed for segment-heap safety -- on net8
            // GetProcessHeapSizes reads committed/reserved via HeapSummary instead of the AccessViolation-prone
            // HeapWalk (which faults on the segment heaps Windows Server + containers use by default) -- but
            // it stays available for diagnosing heap issues without a rebuild.
            if (commandLineArgs.ArgAsBool("skipsystemheaps"))
                RunTests.SkipSystemHeaps = true;

            // stage=1 assembles the staged test directory and exits. This is the same code the
            // staging script and SkylineTester use, so there is one implementation of staging
            // rather than one per caller.
            if (commandLineArgs.ArgAsBool("stage"))
                return StageTests(commandLineArgs);

            switch (commandLineArgs.SearchArgs("?;/?;-?;help;report"))
            {
                case "?":
                case "/?":
                case "-?":
                case "help":
                    Help();
                    return 0;

                case "report":
                    Report(commandLineArgs.ArgAsString("report"));
                    return 0;
            }

            Console.WriteLine();
            if (!commandLineArgs.ArgAsBool("status") && !commandLineArgs.ArgAsBool("buildcheck") && !commandLineArgs.HasArg("listonly") && commandLineArgs.ArgAsBool("showheader"))
            {
                Console.WriteLine("TestRunner " + string.Join(" ", args) + "\n");
                Console.WriteLine("Process: {0}\n", Process.GetCurrentProcess().Id);
            }

            if (commandLineArgs.HasArg("debug"))
            {
                Console.WriteLine("*** Launching debugger ***\n\n");

                // NOTE: For efficient debugging of Skyline, it is most useful to choose a debugger
                // that already has Skyline.sln loaded.  Otherwise, you might not be able to set
                // breakpoints.
                Debugger.Break();
            }

            // Create log file.
            var logStream = new FileStream(
                commandLineArgs.ArgAsString("log"),
                FileMode.Create,
                FileAccess.Write,
                FileShare.ReadWrite);
            var log = new StreamWriter(logStream);

            bool allTestsPassed = true;

            // run a client that listens for messages which tell the client to run a test, or quit
            if (commandLineArgs.ArgAsString("parallelmode") == "client")
            {
                return ListenToTestQueue(log, commandLineArgs);
            }

            try
            {
                // Load list of tests.
                var unfilteredTestList = LoadTestList(commandLineArgs);

                // Filter test list.
                var testList = unfilteredTestList;
                if (commandLineArgs.HasArg("filter"))
                {
                    testList = new List<TestInfo>();
                    var filterRanges = commandLineArgs.ArgAsString("filter").Split(',');
                    foreach (var range in filterRanges)
                    {
                        var bounds = range.Split('-');
                        if (bounds.Length < 1 || bounds.Length > 2)
                        {
                            throw new ArgumentException("Unrecognized filter parameter: {0}", range);
                        }
                        int low;
                        if (!int.TryParse(bounds[0], out low))
                        {
                            throw new ArgumentException("Unrecognized filter parameter: {0}", range);
                        }
                        int high = low;
                        if (bounds.Length == 2 && !int.TryParse(bounds[1], out high))
                        {
                            throw new ArgumentException("Unrecognized filter parameter: {0}", range);
                        }
                        for (var i = low-1; i <= high-1; i++)
                        {
                            testList.Add(unfilteredTestList[i]);
                        }
                    }
                }

                if (testList.Count == 0)
                {
                    Console.WriteLine("No tests found");
                    allTestsPassed = false;
                }
                else if (commandLineArgs.HasArg("listonly"))
                {
                    foreach(var test in testList)
                        // Location, not the obsolete CodeBase: both name the same DLL here, and only the
                        // file name is printed.
                        Console.WriteLine("{0}\t{1}", Path.GetFileName(test.TestClassType.Assembly.Location), test.TestMethod.Name);
                    return 0;
                }
                else
                {
                    var passes = commandLineArgs.ArgAsLong("loop");
                    var repeat = commandLineArgs.ArgAsLong("repeat");
                    if (commandLineArgs.ArgAsBool("buildcheck"))
                    {
                        passes = 1;
                        repeat = 1;
                    }

                    TeamCityStartTestSuite(commandLineArgs);

                    bool autoScreenshots = commandLineArgs.ArgAsLong("pause") == 3;
                    // Prevent system sleep.
                    using (new Kernel32Test.SystemSleep(autoScreenshots))
                    {
                        // Pause before first test for profiling.
                        bool profiling = commandLineArgs.ArgAsBool("profile");
                        if (profiling)
                        {
                            Console.WriteLine("\nRunning each test once to warm up memory...\n");
                            allTestsPassed = RunTestPasses(testList, unfilteredTestList, commandLineArgs, log, 1, 1,
                                true);
                            Console.WriteLine("\nTaking memory snapshot...\n");
                            MemoryProfiler.Snapshot("start");
                            if (passes == 0)
                                passes = 1;
                        }

                        allTestsPassed =
                            RunTestPasses(testList, unfilteredTestList, commandLineArgs, log, passes, repeat, profiling) &&
                            allTestsPassed;

                        // Pause for profiling
                        if (profiling)
                        {
                            Console.WriteLine("\nTaking second memory snapshot...\n");
                            MemoryProfiler.Snapshot("end");
                        }
                    }

                    TeamCityFinishTestSuite(commandLineArgs);
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("\nCaught exception in TestRunnner.Program.Main:\n" + e.Message);
                ReportBuildProblem(e.Message);
                if (string.IsNullOrEmpty(e.StackTrace))
                    Console.WriteLine("No stacktrace");
                else
                    Console.WriteLine(e.StackTrace);
                if (e.InnerException != null)
                {
                    var inner = e.InnerException;
                    int i = 0;
                    while (inner != null)
                    {
                        Console.WriteLine($"Inner exception {++i}:");
                        Console.WriteLine(inner.Message);
                        if (string.IsNullOrEmpty(inner.StackTrace))
                            Console.WriteLine("No stacktrace");
                        else
                            Console.WriteLine(inner.StackTrace);
                        inner = inner.InnerException;
                    }
                }
                else
                {
                    Console.WriteLine("No inner exception.");
                }
                Console.Out.Flush(); // Get this info to TeamCity or SkylineTester ASAP
                allTestsPassed = false;
            }

            // Display report.
            log.Close();
            Console.WriteLine("\n");
            if (!commandLineArgs.ArgAsBool("status"))
                Report(commandLineArgs.ArgAsString("log"));

            // Ungraceful exit to avoid unwinding errors
            //Process.GetCurrentProcess().Kill();

            if (commandLineArgs.ArgAsBool("wait"))
            {
                // The parked process is what a developer inspects in Task Manager or dotMemory,
                // so make it the same quiet point the per-test samples use
                RunTests.MemoryManagement.CollectForMeasurement();
                Console.Out.WriteLine("Press <enter> to continue");
                Console.ReadLine();
            }

            // delete per-process tools directory
            if (Path.GetFileName(ToolDescriptionHelpers.GetToolsDirectory()) != ToolDescriptionHelpers.GetToolsDirectoryBasis())
            {
                DirectoryEx.SafeDelete(ToolDescriptionHelpers.GetToolsDirectory());
                DirectoryEx.SafeDelete(ToolDescriptionHelpers.GetSharedToolFilesDirectory());
            }

            return allTestsPassed ? 0 : 1;
        }

        // from https://stackoverflow.com/questions/13634868/get-the-default-gateway
        public static IPAddress GetDefaultGateway()
        {
            return NetworkInterface
                .GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().GatewayAddresses)
                .Select(g => g?.Address)
                .FirstOrDefault(a => a?.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6);
                // .Where(a => Array.FindIndex(a.GetAddressBytes(), b => b != 0) >= 0)
        }

        private static int ListenToTestQueue(StreamWriter log, CommandLineArgs commandLineArgs)
        {
            bool allTestsPassed = true;
            int CLIENT_WAIT_TIMEOUT = 10; // time to wait for a message from server before exiting, in seconds

            Action<string> TeeLog = msg =>
            {
                Console.WriteLine(msg);
                log.WriteLine(msg);
            };

            string host;
            if (commandLineArgs.HasArg("queuehost"))
                host = commandLineArgs.ArgAsString("queuehost");
            else
                host = GetDefaultGateway()?.ToString() ?? "localhost";

            string workerName = commandLineArgs.ArgAsString("workername") ?? throw new InvalidOperationException("parallelmode=client processes must have workername parameter set");
            int workerPort = Convert.ToInt32(commandLineArgs.ArgAsString("workerport") ?? throw new InvalidOperationException("parallelmode=client processes must have workerport parameter set"));

            Console.WriteLine($"Connecting to host at {host}:{workerPort}");
            using (var sender = new PushSocket($">tcp://{host}:{workerPort}"))
            using (var receiver = new PullSocket())
            using (var sender2 = new PushSocket())
            using (var cts = new CancellationTokenSource())
            {
                var factory = new TaskFactory(cts.Token);

                int heartbeatPort = 0;

                // start heartbeat thread from server
                void SendWorkerHeartbeat()
                {
                    using (var heartbeatReceiver = new PushSocket())
                    {
                        Interlocked.Add(ref heartbeatPort, heartbeatReceiver.BindRandomPort("tcp://*"));

                        const int maxAttempts = 3;
                        while (!cts.IsCancellationRequested)
                        {
                            for (int attempts = 0; attempts < maxAttempts; ++attempts)
                            {
                                if (!heartbeatReceiver.TrySendFrameEmpty(TimeSpan.FromSeconds(15)))
                                {
                                    TeeLog("Server heartbeat could not be sent.");
                                    if (attempts == maxAttempts-1)
                                    {
                                        cts.Cancel();
                                        break;
                                    }
                                    continue;
                                }
                                break;
                            }
                            Thread.Sleep(3000);
                        }
                    }
                }

                factory.StartNew(() => {
                    try
                    {
                        SendWorkerHeartbeat();
                    }
                    catch (Exception e)
                    {
                        TeeLog("Error sending worker heartbeat: " + e);
                        Environment.Exit(1);
                    }
                }, TaskCreationOptions.LongRunning);

                while(heartbeatPort == 0)
                    Thread.Sleep(500);

                int tasksPort = receiver.BindRandomPort("tcp://*"); // port for receiving tasks from server
                int resultsPort = sender2.BindRandomPort("tcp://*"); // port for sending results to server

                string ip = workerName.Contains(HOST_WORKER_NAME) ? "localhost" : Dns.GetHostEntry(Dns.GetHostName()).AddressList
                    .First(a => a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6).ToString();
                string workerId = $"{workerName}/{ip}/{tasksPort}/{resultsPort}/{heartbeatPort}";
                TeeLog($"Sending worker name and IP: {workerId}");
                sender.SendFrame(workerId);


                receiver.ReceiveReady += (s, args) =>
                {
                    var msg = receiver.ReceiveFrameString();

                    // the server has no test to hand out yet, but the run is not over - ask again
                    if (msg == WORKER_WAIT_MESSAGE)
                        return;

                    // first check for a quit message
                    if (msg == WORKER_QUIT_MESSAGE)
                    {
                        cts.Cancel();
                        return;
                    }

                    string testName = msg.Split('/')[0];
                    string testLanguage = msg.Split('/')[1];
                    int testPass = Convert.ToInt32(msg.Split('/')[2]);
                    int[] passEnabled = { 0, 0, 0 };
                    passEnabled[testPass] = 1;
                    var cargs = new CommandLineArgs(new[] { "test=" + testName }, commandLineOptions);
                    commandLineArgs.SetArg("language", testLanguage);
                    for (var pass = 0; pass < passEnabled.Length; pass++)
                    {
                        var enabled = passEnabled[pass];
                        commandLineArgs.SetArg("pass" + pass, enabled.ToString());
                    }

                    var testList = LoadTestList(cargs);
                    TeeLog($"Starting test {testName}-{testLanguage}-{testPass}");
                    using (var testLogStream = new MemoryStream())
                    using (var testLog = new StreamWriter(testLogStream, new UTF8Encoding(false)))
                    {
                        bool passed = RunTestPasses(testList, testList, commandLineArgs, testLog, 1, 1);
                        allTestsPassed &= passed;
                        TeeLog(Encoding.UTF8.GetString(testLogStream.GetBuffer()));
                        var resultBuffer = testLogStream.GetBuffer().Prepend(Convert.ToByte(passed));
                        if (!sender2.TrySendFrame(TimeSpan.FromSeconds(CLIENT_WAIT_TIMEOUT), resultBuffer.ToArray(), (int) testLogStream.Length+1))
                        {
                            TeeLog($"Exiting due to no response from server in {CLIENT_WAIT_TIMEOUT} seconds.");
                            cts.Cancel();
                        }
                    }

                    //sender.SendFrame(passed.ToString());
                };

                Thread.Sleep(1000);

                while (!cts.IsCancellationRequested)
                {
                    // This should be redundant with the new "Starting test" message, but may help debugging if there are connection issues
                    // TeeLog("Waiting for message");
                    if (!sender2.TrySignalOK())
                    {
                        Thread.Sleep(2000);
                        continue;
                    }

                    if (!receiver.Poll(TimeSpan.FromSeconds(CLIENT_WAIT_TIMEOUT)))
                    {
                        TeeLog($"Exiting due to no response from server in {CLIENT_WAIT_TIMEOUT} seconds.");
                        cts.Cancel();
                    }
                }
            }
            return allTestsPassed ? 0 : 1;
        }

        private static long MinBytesPerNormalWorker => MemoryInfo.Gibibyte * 2;
        private static long MinBytesPerBigWorker => MemoryInfo.Gibibyte * 6;
        //static bool testRequeue = true;

        /// <summary>
        /// Under TeamCity, marks the build failed the moment TestRunner stops, with its reason. The
        /// scripts that call it go on to the other test passes and fail the step only at the end,
        /// so a run that never started a test - no firewall rule, no Docker image - would otherwise
        /// show as passing until then, and as an exit code and a short test count after.
        /// </summary>
        private static void ReportBuildProblem(string message)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TEAMCITY_VERSION")))
                return;
            var firstLine = (message ?? string.Empty).Split('\n')[0].Trim();
            var description = $"TestRunner stopped: {firstLine}";
            if (description.Length > 1000)
                description = description.Substring(0, 997) + "...";
            var escaped = new StringBuilder(description)
                .Replace("|", "||").Replace("'", "|'").Replace("\n", "|n").Replace("\r", "|r")
                .Replace("[", "|[").Replace("]", "|]");
            Console.WriteLine($"##teamcity[buildProblem description='{escaped}']");
            Console.Out.Flush();
        }

        private const string ALWAYS_UP_PASSWORD_VARIABLE = "ALWAYS_UP_PASSWORD";

        /// <summary>
        /// The password for the AlwaysUpCLT binaries the Docker worker image is built with: the
        /// alwaysupcltpassword argument, else the ALWAYS_UP_PASSWORD environment variable, as a build
        /// agent sets it, else typed at the console. A run nobody can type it into stops and says what
        /// to set rather than waiting forever.
        /// </summary>
        private static string GetAlwaysUpPassword(CommandLineArgs commandLineArgs)
        {
            var pass = commandLineArgs.ArgAsStringOrDefault("alwaysupcltpassword");
            if (string.IsNullOrEmpty(pass))
                pass = Environment.GetEnvironmentVariable(ALWAYS_UP_PASSWORD_VARIABLE);
            if (!string.IsNullOrEmpty(pass))
                return pass;
            if (Console.IsInputRedirected || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TEAMCITY_VERSION")))
            {
                throw new InvalidOperationException(
                    $"Building the {RunTests.DOCKER_IMAGE_NAME} Docker image needs the password for the AlwaysUpCLT " +
                    $"binaries, and nobody can type it here. Set the {ALWAYS_UP_PASSWORD_VARIABLE} environment variable " +
                    "or pass alwaysupcltpassword=. " + RunTests.GETTING_PARALLEL_TESTING_WORKING);
            }
            Console.Write("Enter password to extract AlwaysUpCLT_licensed_binaries: ");
            return GetPasswordFromConsole();
        }

        private static string GetPasswordFromConsole()
        {
            ConsoleKey key;
            string pass = string.Empty;
            do
            {
                var keyInfo = Console.ReadKey(intercept: true);
                key = keyInfo.Key;

                if (key == ConsoleKey.Backspace && pass.Length > 0)
                {
                    Console.Write("\b \b");
                    pass = pass.Substring(0, pass.Length - 1);
                }
                else if (!char.IsControl(keyInfo.KeyChar))
                {
                    Console.Write("*");
                    pass += keyInfo.KeyChar;
                }
            } while (key != ConsoleKey.Enter);

            return pass;
        }

        private static void CheckDocker(CommandLineArgs commandLineArgs)
        {
            var dockerVersionOutput = RunTests.RunCommand("docker", "version -f \"{{json .}}\"", RunTests.IS_DOCKER_RUNNING_MESSAGE);
            var dockerVersionJson = JObject.Parse(dockerVersionOutput);
            if (dockerVersionJson["Server"]!["Os"]!.Value<string>() != "windows")
            {
                Console.WriteLine("Switching Docker engine to Windows containers (this will stop any running containers)...");
                RunTests.RunCommand($"{Environment.GetEnvironmentVariable("ProgramFiles")}\\Docker\\Docker\\DockerCli.exe",
                    "-SwitchWindowsEngine",
                    "Are Hyper-V and Container features enabled?");
            }

            //RunCommand("netsh", $"advfirewall firewall add rule name=\"TestRunner\" dir=in action=allow protocol=tcp program=\"{Assembly.GetExecutingAssembly().Location}\"", string.Empty, true, true);

            var dockerImagesOutput = RunTests.RunCommand("docker", $"images {RunTests.DOCKER_IMAGE_NAME}", RunTests.IS_DOCKER_RUNNING_MESSAGE);
            bool hasImage = dockerImagesOutput.Contains(RunTests.DOCKER_IMAGE_NAME);
            if (hasImage && commandLineArgs.ArgAsBool("checkdocker"))
            {
                // check that it can run (for some reason the images get stale and stop working after a period of time)
                var pwizRoot = Path.GetDirectoryName(Path.GetDirectoryName(GetSkylineDirectory().FullName));
                string workerName = $"docker_check{GetTestRunTimeStamp()}";
                string testRunnerExe = GetTestRunnerExe();
                string dockerArgs = $"run --name {workerName} --rm -v \"{pwizRoot}\":c:\\pwiz {GetDockerEnvArgs()}{RunTests.DOCKER_IMAGE_NAME} \"{testRunnerExe} {GetTestRunnerTargetArg()}help\"";
                Console.WriteLine("Checking that Docker always_up_runner container can run.");
                string checkOutput = RunTests.RunCommand("docker", dockerArgs, "Error checking whether always_up_runner can start");
                if (checkOutput.Contains("StartService FAILED"))
                {
                    Console.WriteLine(checkOutput.Trim());
                    Console.WriteLine("Check failed. Deleting and rebuilding always_up_runner image.");
                    // rebuild image
                    RunTests.RunCommand("docker", $"rmi {RunTests.DOCKER_IMAGE_NAME}", "Error deleting always_up_runner");
                    hasImage = false;
                }
            }

            if (!hasImage)
            {
                Console.WriteLine($"'{RunTests.DOCKER_IMAGE_NAME}' is missing; building it now.");
                var buildPath = RunTests.ALWAYS_UP_RUNNER_REPO;
                if (!File.Exists(RunTests.ALWAYS_UP_SERVICE_EXE))
                {
                    using var tmpDir = new TemporaryDirectory();
                    try
                    {
                        using var httpClient = new HttpClientWithProgress(new SilentProgressMonitor());
                        string tmpFile = Path.Combine(tmpDir.DirPath, "master.zip");
                        httpClient.DownloadFile("https://github.com/ProteoWizard/AlwaysUpRunner/archive/refs/heads/master.zip", tmpFile);

                        using var alwaysUpRunnerCode = new ZipFile(tmpFile);
                        alwaysUpRunnerCode.ExtractAll(Path.GetDirectoryName(buildPath)!, ExtractExistingFileAction.OverwriteSilently);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Failed to download AlwaysUpRunner: {ex.Message}");
                        throw new IOException($"Cannot build Docker image without AlwaysUpRunner. {ex.Message}", ex);
                    }

                    var pass = GetAlwaysUpPassword(commandLineArgs);
                    try
                    {
                        RunTests.RunCommand(Path.Combine(buildPath, "AlwaysUpCLT_licensed_binaries.exe"), $"-y \"-p{pass}\" \"-o{buildPath}\"", "Wrong password?");
                    }
                    catch (InvalidOperationException e) when (!string.IsNullOrEmpty(pass))
                    {
                        // The message repeats the command line, and with it the password, into the build log
                        throw new InvalidOperationException(e.Message.Replace(pass, @"********"));
                    }
                }

                string productName = (string) Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName", null);
                var dockerBaseImage = Environment.OSVersion.Version.Build >= 22000 || productName.Contains("Server")
                    ? string.Empty
                    : "--build-arg BASE_WINDOWS_IMAGE=mcr.microsoft.com/windows:1809-amd64";
                RunTests.RunCommand("docker", $"build \"{buildPath}\" -t \"{RunTests.DOCKER_IMAGE_NAME}\" {dockerBaseImage}", RunTests.IS_DOCKER_RUNNING_MESSAGE, true);
            }
        }

        private static Process LaunchHostWorker(CommandLineArgs commandLineArgs, int workerPort, StreamWriter log, ConcurrentBag<string> coverageSnapshots)
        {
            var pwizRoot = Path.GetDirectoryName(Path.GetDirectoryName(GetSkylineDirectory().FullName));
            Assume.IsNotNull(pwizRoot);
            // Adding timestamp to worker name voids conflicts between this and any previous invocation
            string workerName = $"{HOST_WORKER_NAME}{GetTestRunTimeStamp()}";
            string testRunnerLog = string.Empty;
            if (commandLineArgs.ArgAsBool("keepworkerlogs"))
                testRunnerLog = @$"log=""{pwizRoot}\TestRunner-{workerName}.log""";

            // here paths are in host space
            var testRunnerExe = GetHostTestRunnerExe();
            var testRunnerArgs = $"parallelmode=client showheader=0 results=\"{pwizRoot}\\TestResults_host\" {testRunnerLog}";
            if (commandLineArgs.ArgAsBool("coverage"))
            {
                string dotCoverExe = GetFullDotCoverExePath(commandLineArgs);
                testRunnerArgs =
                    $"cover {dotCoverFilters} /Output={pwizRoot}\\coverage-{workerName}.dcvr /ReturnTargetExitCode /AnalyzeTargetArguments=false /TargetExecutable={testRunnerExe} -- " +
                    testRunnerArgs;
                testRunnerExe = Path.Combine(pwizRoot!, dotCoverExe);
                coverageSnapshots.Add($"coverage-{workerName}.dcvr");
            }
            testRunnerArgs = AddPassThroughArguments(commandLineArgs, testRunnerArgs);
            testRunnerArgs += $" workerport={workerPort} workername={workerName} queuehost=localhost";
            Console.WriteLine($"Launching {workerName}: {testRunnerExe} {testRunnerArgs}");
            log?.WriteLine($"Launching {workerName}: {testRunnerExe} {testRunnerArgs}");
            var psi = new ProcessStartInfo(testRunnerExe, testRunnerArgs);
            psi.WindowStyle = ProcessWindowStyle.Minimized;
            psi.CreateNoWindow = false;
            psi.UseShellExecute = true;
            var proc = Process.Start(psi);
            if (proc?.WaitForExit(1000) ?? true)
            {
                throw new IOException($"Error launching host worker: {proc?.ExitCode ?? -1}");
            }
            // Return the Process, not its id. Holding it keeps a handle open, so Windows cannot
            // hand this pid to something else once the worker exits, and teardown never has to
            // guess whether the pid it holds is still the worker. The name would not settle that
            // either: under coverage this process is dotCover, not TestRunner.
            return proc;
        }

        private static string LaunchDockerWorker(int i, CommandLineArgs commandLineArgs, ref string workerNames, bool bigWorker,
            long workerBytes, int workerPort, StreamWriter log, ConcurrentBag<string> coverageSnapshots)
        {
            var pwizRoot = Path.GetDirectoryName(Path.GetDirectoryName(GetSkylineDirectory().FullName));
            string workerName = DockerWorkerName(i, bigWorker);
            string dockerRunRedirect = string.Empty;
            string testRunnerLog = @$"c:\AlwaysUpCLT\TestRunner-{workerName}.log";
            if (commandLineArgs.ArgAsBool("keepworkerlogs"))
                testRunnerLog = @$"c:\pwiz\TestRunner-{workerName}.log";

            // paths in testRunnerCmd are in container-space (c:\pwiz is mounted from pwizRoot, c:\downloads is mounted from GetDownloadsPath(), c:\AlwaysUpCLT is not copied to the host)
            var testRunnerExe = GetTestRunnerExe();
            var testRunnerCmd = $@" parallelmode=client showheader=0 results=c:\AlwaysUpCLT\TestResults_{i} log={testRunnerLog} workerport={workerPort} workername={workerName}";
            
            if (commandLineArgs.ArgAsBool("coverage"))
            {
                var dotCoverExe = commandLineArgs.ArgAsString("dotcoverexe"); // use relative path
                // On net8 testRunnerExe is dotnet.exe (the muxer); the TestRunner.dll it runs is the
                // first target argument after the "--" separator.
                testRunnerCmd =
                    $@"c:\pwiz\{dotCoverExe} cover {dotCoverFilters} /Output=c:\pwiz\coverage-{workerName}.dcvr /ReturnTargetExitCode /AnalyzeTargetArguments=false /TargetExecutable={testRunnerExe} -- {GetTestRunnerTargetArg()}" +
                    testRunnerCmd;
                coverageSnapshots.Add($"coverage-{workerName}.dcvr");
            }
            else
                testRunnerCmd = testRunnerExe + " " + GetTestRunnerTargetArg() + testRunnerCmd.TrimStart();
            testRunnerCmd = AddPassThroughArguments(commandLineArgs, testRunnerCmd);

            string dockerArgs = $"run --name {workerName} --rm -m {workerBytes}b -v \"{PathEx.GetDownloadsPath()}\":c:\\downloads -v \"{pwizRoot}\":c:\\pwiz {GetDockerEnvArgs()}{RunTests.DOCKER_IMAGE_NAME} \"{testRunnerCmd}\" {dockerRunRedirect}";
            Console.WriteLine($"Launching {workerName}: docker {dockerArgs}");
            log?.WriteLine($"Launching {workerName}: docker {dockerArgs}");
            workerNames = (workerNames ?? "") + $"{workerName} ";
            var psi = new ProcessStartInfo("docker", dockerArgs);
            psi.WindowStyle = ProcessWindowStyle.Minimized;
            psi.CreateNoWindow = false;
            psi.UseShellExecute = true;
            var proc = Process.Start(psi);
            if (proc?.WaitForExit(1000) ?? true)
            {
                Console.WriteLine($"Error launching docker worker: {proc?.ExitCode ?? -1}");
                log?.WriteLine($"Error launching docker worker: {proc?.ExitCode ?? -1}");
            }
            return workerName;
        }

        private static DateTime _testRunStartTime;
        // Avoids conflicts between this and any previous invocation that may not have torn down its workers yet
        // Helps when a run is cancelled then quickly restarted, as often happens when you realize you've forgotten
        // to select certain tests etc
        private static string GetTestRunTimeStamp()
        {
            return $"_{_testRunStartTime.ToString("yyyyMMddHHmmss")}";
        }

        private static string AddPassThroughArguments(CommandLineArgs commandLineArgs, string testRunnerCmd)
        {
            foreach (string p in new[] { "perftests", "teamcitytestdecoration", "buildcheck", "runsmallmoleculeversions", "recordauditlogs", "dpiaware" })
                testRunnerCmd += $" {p}={commandLineArgs.ArgAsString(p)}";
            return testRunnerCmd;
        }

        // The runnable TestRunner executable on the host. On net472 Assembly.Location is the .exe
        // already; on net8 it's the managed TestRunner.dll and the runnable apphost is the sibling
        // .exe, which is what Process.Start / the Docker worker command must reference.
        private static string GetHostTestRunnerExe()
        {
            var location = Assembly.GetExecutingAssembly().Location;
            if (location.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var exe = Path.ChangeExtension(location, ".exe");
                if (File.Exists(exe))
                    return exe;
            }
            return location;
        }

        // Container-space path of the staged TestRunner.exe. The container mounts pwizRoot at c:\pwiz,
        // so any host path under pwizRoot becomes c:\pwiz\<relative>. The old code anchored on
        // "pwiz_tools\Skyline\bin", which the net8 SDK per-project bin layout (pwiz_tools\Skyline\
        // <Project>\bin\... or a staged bin dir) no longer matches.
        private static string GetContainerTestRunnerExe()
        {
            var testRunnerExe = GetHostTestRunnerExe();
            var pwizRoot = Path.GetDirectoryName(Path.GetDirectoryName(GetSkylineDirectory().FullName));
            return pwizRoot != null && testRunnerExe.StartsWith(pwizRoot + Path.DirectorySeparatorChar, StringComparison.CurrentCultureIgnoreCase)
                ? Path.Combine(@"c:\pwiz", testRunnerExe.Substring(pwizRoot.Length).TrimStart('\\', '/'))
                : @"c:\pwiz\pwiz_tools\Skyline\bin\x64\Release\TestRunner.exe";
        }

        // Point DOTNET_ROOT at the portable runtime staged next to this assembly (<staged>\dotnet, which
        // ships hostfxr under dotnet\host\fxr\<ver>) so bare apphosts this process spawns can resolve it.
        // No-op when DOTNET_ROOT is already set (respect an explicit runtime) or when the staged runtime is
        // absent (net472, or an unstaged dev bin layout where a global .NET install is used instead).
        private static void SetDotNetRootForChildApphosts()
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(@"DOTNET_ROOT")))
                return;
            var stagedRuntime = Path.Combine(AppContext.BaseDirectory, @"dotnet");
            if (File.Exists(Path.Combine(stagedRuntime, @"dotnet.exe")) &&
                Directory.Exists(Path.Combine(stagedRuntime, @"host", @"fxr")))
            {
                Environment.SetEnvironmentVariable(@"DOTNET_ROOT", stagedRuntime);
            }
        }

        // The executable the Docker worker launches. On net8 the image has no .NET installed and the
        // apphost can't be pointed at the staged runtime via DOTNET_ROOT: AlwaysUp runs the worker as
        // a Windows service (account .\TestUser) whose session does not inherit `docker run -e` vars,
        // so the apphost fails with "You must install .NET / Failed to resolve hostfxr.dll". Instead
        // launch via the staged dotnet.exe muxer, which self-locates its runtime from its own folder
        // (<staged>\dotnet) with no environment variable at all. net472 launches the apphost directly.
        private static string GetTestRunnerExe()
        {
            // Container paths under c:\pwiz\...\staging\ contain no spaces, so no quoting needed.
            return Path.GetDirectoryName(GetContainerTestRunnerExe()) + @"\dotnet\dotnet.exe";
        }

        // The managed target that must follow GetTestRunnerExe() on net8 (the DLL the muxer runs),
        // with a trailing space; empty on net472 where the apphost itself is the program.
        private static string GetTestRunnerTargetArg()
        {
            return Path.ChangeExtension(GetContainerTestRunnerExe(), ".dll") + " ";
        }

        // Options spliced into `docker run` for the Docker workers: the --isolation from
        // SKYLINE_DOCKER_ISOLATION, if set. No environment variables are passed: container workers
        // no longer need SKYLINE_TESTRUNNER_SKIP_SYSTEM_HEAPS to dodge the segment-heap
        // AccessViolation -- on net8 GetProcessHeapSizes reads committed/reserved with HeapSummary instead
        // of walking the heaps a Windows Server container uses by default, so the committed-heap
        // leak-tracking number keeps working in the container. Kept as the single seam for any future
        // `docker run -e` needs. (The net8 runtime is supplied by the staged dotnet.exe muxer - see
        // GetTestRunnerExe - not by an environment variable.)
        private static string GetDockerEnvArgs()
        {
            return GetDockerIsolationArg();
        }

        private const string DOCKER_ISOLATION_VARIABLE = "SKYLINE_DOCKER_ISOLATION";

        /// <summary>
        /// The --isolation for the worker containers, from SKYLINE_DOCKER_ISOLATION (process or
        /// hyperv), or Docker's default when it is not set: hyperv on Windows 10 and 11, process on
        /// Windows Server. Process isolation shares the host's CPUs where hyperv gives each container
        /// 2, which is what makes the choice worth measuring.
        /// </summary>
        private static string GetDockerIsolationArg()
        {
            var isolation = Environment.GetEnvironmentVariable(DOCKER_ISOLATION_VARIABLE)?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(isolation))
                return string.Empty;
            if (isolation != "process" && isolation != "hyperv")
                throw new ArgumentException($"{DOCKER_ISOLATION_VARIABLE} must be process or hyperv, not '{isolation}'");
            return $"--isolation={isolation} ";
        }

        private static void LaunchAndWaitForDockerWorker(int i, CommandLineArgs commandLineArgs, ref string workerNames, bool bigWorker,
            long workerBytes, int workerPort, ConcurrentDictionary<string, ParallelWorkerInfo> workerInfo, StreamWriter log, ConcurrentBag<string> coverageSnapshots)
        {
            string currentWorkerNames = workerNames;
            string workerName = LaunchDockerWorker(i, commandLineArgs, ref currentWorkerNames, bigWorker, workerBytes, workerPort, log, coverageSnapshots);
            for (int attempt = 0; attempt< 10; ++attempt)
            {
                Thread.Sleep(3000);
                if (workerInfo.ContainsKey(workerName))
                {
                    workerNames = currentWorkerNames;
                    return;
                }
            }
            throw new Exception($"Worker {workerName} did not connect.");
        }

        /// <summary>
        /// The language pass 0 runs in, French exercising an interesting set of edge cases. Pass 1 is
        /// queued under it as well, needing some language to be queued under and setting its own anyway.
        /// <para>
        /// This is the same canonical form <see cref="GetCanonicalLanguage"/> produces, so that it lands
        /// on the same queue entry, and in the same tools directory, as a requested French rather than
        /// creating a second set of both.
        /// </para>
        /// </summary>
        private const string PASS_0_AND_1_LANGUAGE = "fr-FR";

        /// <summary>
        /// The loop count that means "keep going until stopped".
        /// </summary>
        private const int LOOP_FOREVER = 0;

        /// <summary>
        /// Whether a loop count means "keep going until stopped". Anything non-positive does: the
        /// argument defaults to 0, but a nightly run passes -1, and the rest of this file has always
        /// read both that way. Comparing against <see cref="LOOP_FOREVER"/> alone quietly turns -1 into
        /// a single pass.
        /// </summary>
        private static bool LoopsForever(int loop)
        {
            return loop <= LOOP_FOREVER;
        }

        /// <summary>
        /// Told to a worker when the run is over and it should shut down.
        /// </summary>
        private const string WORKER_QUIT_MESSAGE = "TestRunnerQuit";

        /// <summary>
        /// Told to a worker when there is no test to give it yet but the run is not over, so that it
        /// keeps asking instead of retiring. Needed because a worker only ever holds one test at a time
        /// and queues its next one when that finishes, which leaves the queue briefly empty whenever the
        /// workers between them hold every remaining test.
        /// </summary>
        private const string WORKER_WAIT_MESSAGE = "TestRunnerWait";

        /// <summary>
        /// Name prefix of the worker running in this process's own machine rather than a container.
        /// </summary>
        private const string HOST_WORKER_NAME = "hostWorker";

        /// <summary>
        /// Name prefix of a container worker launched to take over the work only a big worker can be
        /// given, when the host worker has died.
        /// <para>
        /// A constant rather than a literal in two places because the naming and the recognizing have
        /// to agree: a worker launched as a big worker but not recognized as one is never offered a
        /// test that cannot run in parallel, so it quits immediately and those tests are stranded.
        /// </para>
        /// </summary>
        private const string BIG_WORKER_NAME = "docker_big_worker";

        /// <summary>
        /// Name prefix of an ordinary container worker.
        /// </summary>
        private const string NORMAL_WORKER_NAME = "docker_worker";

        /// <summary>
        /// How long to let the host worker exit on its own before generating the coverage report.
        /// Under coverage that process is dotCover, which writes its snapshot on exit, so this is
        /// the difference between a report and an empty one. Bounded so a host worker that never
        /// exits delays the report rather than hanging the run.
        /// </summary>
        private const int HOST_WORKER_EXIT_TIMEOUT_MILLIS = 60 * 1000;

        /// <summary>
        /// The name a container worker will be launched under. Worked out separately from launching it
        /// so that its place in the pool can be held before it exists - see ParallelWorkerInfo.Reserved.
        /// The timestamp voids conflicts between this and any previous invocation.
        /// </summary>
        private static string DockerWorkerName(int i, bool bigWorker)
        {
            return $"{(bigWorker ? BIG_WORKER_NAME : NORMAL_WORKER_NAME)}{GetTestRunTimeStamp()}_{i}";
        }

        /// <summary>
        /// How many heartbeat windows in a row a worker has to miss before it is taken for dead.
        /// <para>
        /// More than one, because a single missed window does not mean the worker is gone: a container
        /// starved of CPU can miss its slot while the test it is running carries on perfectly well.
        /// Taking that for death matters more than it used to - a dead worker's tools directories are
        /// released for somebody else to claim, so getting it wrong puts a second worker into a
        /// directory the first is still working in, which is the collision this all exists to prevent
        /// (issue 4447).
        /// </para>
        /// </summary>
        private const int MISSED_HEARTBEATS_BEFORE_DEAD = 3;

        // How many workers may go away while running one test before the test counts as failed.
        // Before that it goes back in the queue for another worker, and passing there is passing.
        private const int MAX_LOST_WORKERS_PER_TEST = 3;

        /// <summary>
        /// How long one worker may spend on one dispatch before it is taken to have wedged rather than
        /// to be slow. Generous on purpose - it has to sit above the longest test anyone legitimately
        /// runs, because the penalty for being wrong is failing a run that would have finished. The
        /// penalty for having no limit at all is worse: a wedged test keeps answering heartbeats
        /// through its own thread, and every other worker then waits on work it will never hand back,
        /// so the run never ends and says nothing about why.
        /// <para>
        /// Only applied to the passes where one dispatch is one run of the test. See
        /// <see cref="LEAK_PASS"/> for the one it cannot be applied to.
        /// </para>
        /// </summary>
        private static readonly TimeSpan WEDGED_TEST_TIMEOUT = TimeSpan.FromMinutes(60);

        /// <summary>
        /// The pass that looks for cumulative leaks, and the one pass a duration limit cannot be put on.
        /// One dispatch of it runs the test many times over - two dozen, four times that for some tests
        /// - and when it does find a leak it goes on running it for as long as it takes, by design. So
        /// no finite limit tells a worker wedged in there apart from one doing exactly what it was
        /// asked. Noticing a wedge during it needs the client to report progress per iteration rather
        /// than per dispatch, which it does not do yet, so for now it is simply left alone.
        /// </summary>
        private const int LEAK_PASS = 1;

        /// <summary>
        /// One unit of queued work: everything still to be run for a single test/language pair.
        /// <para>
        /// An entry is either sitting in the queue or checked out by exactly one worker - never both,
        /// and never duplicated. That, plus the tools directories a checkout claims, is what keeps two
        /// workers out of the per-test state a test needs to itself (issue 4447). Rather than
        /// pre-queueing every pass and loop iteration as its own entry, this walks its own schedule:
        /// the worker returns a result, the entry advances one step, and only then is it queued again.
        /// </para>
        /// <para>
        /// Passes 0 and 1 run once per test rather than once per language, so they get a lead entry of
        /// their own and the per-language pass 2 entries do not exist until it is finished. See
        /// <see cref="CreateLeadEntry"/>.
        /// </para>
        /// </summary>
        private class QueuedTestInfo
        {
            private readonly bool[] _passEnabled;
            private readonly int _repeatingPass;  // The pass that runs more than once, or -1 if none does
            private readonly int _repeatCount;    // How many times it runs
            private readonly string[] _followOnLanguages;  // Languages to hand pass 2 to, empty if none
            private readonly int _loop;

            private QueuedTestInfo(TestInfo testInfo, string language, bool[] passEnabled,
                int repeatingPass, int repeatCount, string[] followOnLanguages, int loop)
            {
                TestInfo = testInfo;
                Language = language;
                _passEnabled = passEnabled;
                _repeatingPass = repeatingPass;
                _repeatCount = repeatCount;
                _followOnLanguages = followOnLanguages;
                _loop = loop;

                Pass = Array.FindIndex(_passEnabled, enabled => enabled);
            }

            /// <summary>
            /// The entry that runs passes 0 and 1 for a test. Neither is a per-language pass: pass 0
            /// fixes its own culture and pass 1 cycles all of them itself, so both are queued once, under
            /// the French that pass 0 uses.
            /// <para>
            /// This entry owns the test while it runs - the per-language pass 2 entries are not created
            /// until its schedule is exhausted (see <see cref="CreateFollowOnEntries"/>). So nothing can
            /// be holding one of this test's tools directories while pass 1 walks through them, because
            /// none of those entries exist yet (issue 4447).
            /// </para>
            /// </summary>
            public static QueuedTestInfo CreateLeadEntry(TestInfo testInfo, bool[] passEnabled, int loop,
                string[] languages)
            {
                bool runsPass2 = IsPassEnabled(passEnabled, 2);
                var leadPasses = new[] { IsPassEnabled(passEnabled, 0), IsPassEnabled(passEnabled, 1), false };

                // Pass 2 is normally the pass that loops. With pass 2 disabled it is pass 1 that repeats,
                // and only when looping indefinitely, which is how the sequential runner treats the leak
                // pass. N.B. decided from the pass flags for the run rather than this entry's copy of
                // them, which never has pass 2 set and would always pick pass 1.
                bool repeatsPass1 = leadPasses[1] && !runsPass2 && LoopsForever(loop);
                return new QueuedTestInfo(testInfo, PASS_0_AND_1_LANGUAGE, leadPasses,
                    repeatsPass1 ? 1 : -1, int.MaxValue,
                    runsPass2 ? languages : new string[0], loop);
            }

            private static bool IsPassEnabled(bool[] passEnabled, int pass)
            {
                return pass < passEnabled.Length && passEnabled[pass];
            }

            public TestInfo TestInfo { get; }
            public string Language { get; }
            public int LoopCount { get; private set; }

            /// <summary>
            /// The pass to run next, or -1 when this entry has nothing left to run.
            /// </summary>
            public int Pass { get; private set; }

            public bool HasWork => Pass >= 0;

            /// <summary>
            /// Whether a worker has ever returned a result for this entry. What tells work nobody got
            /// to apart from work that simply has iterations left, which is the whole difference when
            /// the run loops until it is stopped and so always has something outstanding.
            /// </summary>
            public bool HasRun { get; private set; }

            public void MarkRun()
            {
                HasRun = true;
            }

            /// <summary>
            /// How many workers went away while holding this entry, without returning a result.
            /// </summary>
            public int LostWorkerCount { get; private set; }

            /// <summary>
            /// Counts one more worker lost while holding this entry, and says whether it should be
            /// given another worker: a worker that stops responding once says more about the worker
            /// than the test, so only the <see cref="MAX_LOST_WORKERS_PER_TEST"/>th one fails it.
            /// </summary>
            public bool RecordLostWorker()
            {
                return ++LostWorkerCount < MAX_LOST_WORKERS_PER_TEST;
            }

            /// <summary>
            /// The tools directories running <see cref="Pass"/> will touch, which a worker must have all
            /// of to check this entry out. Normally just the one for the language the entry was queued
            /// under, but pass 1 cycles every language itself, so it needs all of them.
            /// <para>
            /// Named the way the directories are rather than after the test, because the directory is the
            /// resource being shared: long test names shorten to their capitals and digits, so different
            /// tests can land in one directory - e.g. TestDdaSearch and TestDiaSearch are both DS13 - and
            /// must not run at once even though the queue sees them as unrelated.
            /// </para>
            /// </summary>
            public IEnumerable<string> RequiredToolsDirectories
            {
                get
                {
                    // Every language, not just the first few: pass 1 keeps going while it is still
                    // deciding on a leak, so it can wrap around the list any number of times.
                    var cultures = Pass == 1 ? allLanguages : new[] { Language };
                    return cultures.Select(culture =>
                        PathEx.GetTestDirectoryName(TestInfo.TestMethod.Name, ResolvedCultureName(culture)));
                }
            }

            /// <summary>
            /// Everything a worker must claim to check this entry out: its
            /// <see cref="RequiredToolsDirectories"/>, and the shared test data the test names with
            /// ExclusiveTestDataAttribute, which no two tests may use at once in any language. The
            /// data claims are prefixed so that none can ever equal a directory name.
            /// </summary>
            public IEnumerable<string> RequiredClaims =>
                RequiredToolsDirectories.Concat(TestInfo.ExclusiveTestData.Select(name => @"test data: " + name));

            /// <summary>
            /// The culture name the CLIENT ends up running under, which is what its tools directory
            /// gets named after.
            /// <para>It is not always the string that was queued: where a runtime normalizes a
            /// deprecated culture name, reserving the queued spelling locks a directory that culture
            /// never writes and leaves the one it does write unprotected. Both spellings were found
            /// side by side in a staging directory, which is what that looks like on disk.</para>
            /// <para>NOTE, measured 2026-08-25: .NET Framework 4.8 does NOT do this - "zh-CHS"
            /// constructs and round-trips as "zh-CHS". So on net472 this resolves to the queued
            /// string and the call is a no-op. It is kept because it is cheap and because the
            /// normalization it guards against is real on .NET, which the port moves to; whoever
            /// works the net8 line should confirm the spelling there rather than trust this note.
            /// </para>
            /// <para>Falls back to the string as queued for a name CultureInfo does not recognize, so
            /// an unusable language still fails the test that asked for it rather than throwing while
            /// the server is handing work out.</para>
            /// </summary>
            private static string ResolvedCultureName(string culture)
            {
                try
                {
                    return new CultureInfo(culture).Name;
                }
                catch (CultureNotFoundException)
                {
                    return culture;
                }
            }

            /// <summary>
            /// The entries to queue now that this one has finished with the test: pass 2 in each language
            /// that was asked for. Empty for anything but a lead entry that had pass 2 to hand on.
            /// </summary>
            /// <summary>
            /// How many entries <see cref="CreateFollowOnEntries"/> will produce, for sizing the worker
            /// pool up front without building entries that would then be thrown away.
            /// </summary>
            public int FollowOnCount => _followOnLanguages.Length;

            /// <summary>
            /// How many more times this entry would have run its test, so that a run ending with work
            /// still queued can say how much it skipped.
            /// <para>
            /// Counting entries instead understates it badly: a lead entry stands for its own passes
            /// plus every pass 2 entry it never got as far as creating, so one stranded entry can be a
            /// whole test across every language and loop iteration. Pass 1 counts as the one dispatch
            /// it is, whatever number of leak iterations it would have gone on to do inside that, and a
            /// pass that repeats without end counts as one because no honest number exists.
            /// </para>
            /// </summary>
            public int RemainingRunCount
            {
                get
                {
                    if (!HasWork)
                        return 0;

                    int count = 0;
                    for (int pass = Pass; pass < _passEnabled.Length; ++pass)
                    {
                        if (!_passEnabled[pass])
                            continue;
                        count += pass == _repeatingPass && _repeatCount != int.MaxValue
                            ? _repeatCount - LoopCount
                            : 1;
                    }

                    int runsPerFollowOn = LoopsForever(_loop) ? 1 : _loop;
                    return count + _followOnLanguages.Length * runsPerFollowOn;
                }
            }

            public IEnumerable<QueuedTestInfo> CreateFollowOnEntries()
            {
                // Materialized, not left deferred: enumerating twice would build a second set of
                // entries for the same test/language pairs, and one entry per pair is the whole basis
                // for two workers never being handed the same one.
                return _followOnLanguages.Select(language => new QueuedTestInfo(TestInfo, language,
                    new[] { false, false, true }, 2,
                    LoopsForever(_loop) ? int.MaxValue : _loop, new string[0], _loop))
                    .ToArray();
            }

            /// <summary>
            /// The pass number to log this run under. Loop iterations of pass 2 are reported as passes
            /// 3, 4, 5 and so on, the way the sequential runner numbers them, but the leak pass repeats
            /// in place and stays pass 1 however many iterations it takes.
            /// </summary>
            public int LoggedPass => Pass == 2 ? Pass + LoopCount : Pass;

            /// <summary>
            /// Step to the next pass or loop iteration. Returns false when the schedule is exhausted,
            /// meaning this entry should not be queued again.
            /// </summary>
            public bool TryAdvance()
            {
                if (!HasWork)
                    return false; // Guards against restarting an exhausted schedule from the beginning

                if (Pass == _repeatingPass && LoopCount + 1 < _repeatCount)
                {
                    ++LoopCount;
                    return true;
                }

                Pass = Array.FindIndex(_passEnabled, Pass + 1, enabled => enabled);
                return HasWork;
            }
        }

        private class ParallelWorkerInfo
        {
            public bool IsAlive { get; set; } = true;

            /// <summary>
            /// Set once the worker has been told to shut down, so that it going quiet afterwards is
            /// understood as it doing what it was asked rather than as it having died.
            /// </summary>
            public bool Retired { get; set; }

            /// <summary>
            /// Set when the worker has held one test far too long to still be running it. Its test is
            /// then given to nobody else and the tools directories it claimed are never released,
            /// because its process is still sitting in them.
            /// </summary>
            public bool Wedged { get; set; }

            /// <summary>
            /// Set on a slot held for a worker that has been launched but has not connected yet, with
            /// the time it was held from. A replacement container takes tens of seconds to come up, and
            /// the run decides the pool is empty and cancels within a second of it being so - so
            /// without keeping its place, a replacement can never register and launching one is futile.
            /// The slot is only honored for as long as connecting ought to take, so a replacement that
            /// never arrives cannot hold the run open either.
            /// </summary>
            public bool Reserved { get; set; }
            public DateTime ReservedAt { get; set; }

            /// <summary>
            /// The test the worker is running, or null between tests, which pass it is running it in,
            /// and when it was handed over. Answering heartbeats is not the same as making progress -
            /// the heartbeat has a thread of its own - so this is the only thing that shows a worker has
            /// stopped getting anywhere.
            /// </summary>
            public string CurrentTest { get; set; }
            public int CurrentTestPass { get; set; }
            public DateTime CurrentTestStarted { get; set; }
        }

        private static Process HostWorker { get; set; }

        private static bool PushToTestQueue(List<TestInfo> testList, List<TestInfo> unfilteredTestList, CommandLineArgs commandLineArgs, StreamWriter log)
        {
            var cts = new CancellationTokenSource();
            var factory = new TaskFactory(cts.Token);
            var testQueue = new ConcurrentQueue<QueuedTestInfo>();
            var nonParallelTestQueue = new ConcurrentQueue<QueuedTestInfo>();
            var workerInfoByName = new ConcurrentDictionary<string, ParallelWorkerInfo>();
            var coverageSnapshots = new ConcurrentBag<string>();
            var tasks = new List<Task>();
            var timer = new Stopwatch();
            int testsFailed = 0;
            int testsResultsReturned = 0;
            // Tests checked out by a worker, counted apart because only the host worker can take the
            // non-parallel ones: everybody else is finished once the parallel work is, and should not be
            // kept idling through a tail of non-parallel tests it could never be given. Both are guarded
            // by the testQueue lock.
            int parallelTestsInFlight = 0;
            int nonParallelTestsInFlight = 0;

            // Tools directories held by a checked-out test, so that no two workers are ever in one at
            // the same time. Compared without regard to case, because these name directories and
            // Windows does not distinguish them by case: two spellings of one culture are one
            // directory, and comparing them as two is how both get handed out at once. Also guarded by
            // the testQueue lock.
            var toolsDirectoriesInUse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Tests that were checked out by a worker which then wedged. They are not put back in the
            // queue - see the wedged branch below - so they are kept here to be reported at the end.
            // Also guarded by the testQueue lock.
            var abandonedEntries = new List<QueuedTestInfo>();

            // Directories claimed by a worker that was given up on rather than seen to stop. Its process
            // may still be in them, so they are never released, which means anything still needing one
            // can never run. Such an entry has to come out of the queue rather than sit in it: a queue
            // that never empties is a run that never ends. Also guarded by the testQueue lock.
            var permanentlyHeldDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Tests that cannot run in parallel are kept apart, to be handed only to the host worker
            ConcurrentQueue<QueuedTestInfo> QueueFor(QueuedTestInfo queuedTestInfo)
            {
                return queuedTestInfo.TestInfo.DoNotRunInParallel ? nonParallelTestQueue : testQueue;
            }

            // Take the first entry whose tools directories are all free, claiming them, and put back any
            // that had to be passed over. Passing an entry over rather than waiting on it keeps the
            // worker busy, and cannot deadlock: the directories are claimed all at once or not at all,
            // so no worker ever holds one while waiting for another. The ones it wanted are held aside
            // for the rest of the scan so that a later entry cannot take them and starve it.
            // Must be called under the testQueue lock.
            QueuedTestInfo TryCheckOutTest(ConcurrentQueue<QueuedTestInfo> queue, out List<string> claimed)
            {
                var passedOver = new List<QueuedTestInfo>();
                var heldAside = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                QueuedTestInfo checkedOut = null;
                claimed = null;
                while (queue.TryDequeue(out var candidate))
                {
                    var required = candidate.RequiredClaims.ToList();

                    // Nothing is ever going to free these, so this entry can never run. Putting it back
                    // would leave the queue permanently non-empty, and no worker would ever conclude
                    // the run was over - a silent hang in place of an honest report.
                    if (required.Any(dir => permanentlyHeldDirectories.Contains(dir)))
                    {
                        abandonedEntries.Add(candidate);
                        continue;
                    }

                    if (required.All(dir => !toolsDirectoriesInUse.Contains(dir) && !heldAside.Contains(dir)))
                    {
                        toolsDirectoriesInUse.UnionWith(required);
                        checkedOut = candidate;
                        claimed = required;
                        break;
                    }
                    heldAside.UnionWith(required);
                    passedOver.Add(candidate);
                }
                foreach (var entry in passedOver)
                    queue.Enqueue(entry);
                return checkedOut;
            }
            int workerCount = (int) commandLineArgs.ArgAsLong("workercount");
            int dockerWorkerCount = workerCount - 1;
            var dockerTimeoutSecondsOverride = Environment.GetEnvironmentVariable("SKYLINE_TESTRUNNER_DOCKER_TIMEOUT_SEC");
            int workerTimeout = Convert.ToInt32(commandLineArgs.ArgAsStringOrDefault("workertimeout", dockerTimeoutSecondsOverride ?? "60"));
            int loop = (int) commandLineArgs.ArgAsLong("loop");
            bool[] passEnabled = {
                commandLineArgs.ArgAsBool("pass0"),
                commandLineArgs.ArgAsBool("pass1"),
                commandLineArgs.ArgAsBool("pass2")
            };
            var languages = GetLanguages(commandLineArgs);
            if (commandLineArgs.ArgAsBool("buildcheck"))
            {
                loop = 1;
                languages = new[] { "en-US" };
            }

            // Each worker connection is handled on its own thread, so LogTestOutput is called
            // concurrently. Console and the shared StreamWriter are not thread-safe -- unsynchronized
            // WriteLine calls race and (on net8) throw IndexOutOfRangeException, which the worker
            // thread's catch escalates to Environment.Exit, killing the whole parallel run. Serialize
            // the writes so a parallel pass completes.
            var logWriteLock = new object();
            Action<string, StreamWriter, int> LogTestOutput = (testOutput, testLog, pass) =>
            {
                testOutput = testOutput.Trim(' ', '\t', '\r', '\n');
                testOutput = Regex.Replace(testOutput, @"\d+ failures", $"{testsFailed} failures");
                testOutput = Regex.Replace(testOutput, @"^(\[\d+:\d+\])?\s*(\d+)\.(\d+)?", $" $1 {pass}.{testsResultsReturned} ", RegexOptions.Multiline);

                lock (logWriteLock)
                {
                    Console.WriteLine(testOutput);
                    testLog.WriteLine(testOutput);
                }
            };

            // One lead entry per test, carrying everything it still has to run - see QueuedTestInfo for
            // why work is not queued per pass and iteration, and why the per-language pass 2 entries do
            // not appear until the lead entry is done
            // How wide the run will eventually get, counted as it is queued. Not how many entries are in
            // the queue now: a test that still has passes 0 or 1 to run is a single entry until they are
            // done, so sizing the pool off the queue would leave most workers unstarted for the whole
            // run. Counted rather than calculated so that a run which queues nothing gets no workers.
            int parallelPairCount = 0;
            foreach (var testInfo in testList)
            {
                var leadEntry = QueuedTestInfo.CreateLeadEntry(testInfo, passEnabled, loop, languages);
                // The widest this test ever gets, not the total it will run: a lead entry is replaced by
                // its follow-ons rather than running alongside them, so adding the two would size the
                // pool above the concurrency that can ever exist and can trip the memory pre-flight.
                if (!testInfo.DoNotRunInParallel)
                    parallelPairCount += Math.Max(leadEntry.HasWork ? 1 : 0, leadEntry.FollowOnCount);

                if (leadEntry.HasWork)
                {
                    QueueFor(leadEntry).Enqueue(leadEntry);
                    continue;
                }

                // Nothing to gate behind, as when only pass 2 was asked for, so fan out right away
                foreach (var followOnEntry in leadEntry.CreateFollowOnEntries())
                    QueueFor(followOnEntry).Enqueue(followOnEntry);
            }
            if (parallelPairCount < dockerWorkerCount)
            {
                Console.WriteLine($"There are fewer parallelizable test/language pairs ({parallelPairCount}) than the number of specified parallel workers ({dockerWorkerCount}); reducing workercount to {parallelPairCount + 1}.");
                Console.WriteLine($"  Parallelizable: {parallelPairCount} test/language pairs");
                Console.WriteLine($"  Non-parallelizable: {nonParallelTestQueue.Count} test/language pairs (will run serially on hostWorker)");
                workerCount = parallelPairCount + 1;
                dockerWorkerCount = parallelPairCount;
            }

            // check docker daemon is working and build always_up_runner if necessary
            if (dockerWorkerCount > 0)
            {
                CheckDocker(commandLineArgs);
                WorkerFirewall.EnsureWorkersCanConnect();
            }

            // open socket that listens for workers to connect
            // workerNames is declared out here so the teardown scope can read the names as they
            // are launched. Disposing that scope is what stops the workers when a run finishes
            // normally; the console control handler installed below only covers outside termination.
            string workerNames = null;
            using (var receiver = new PullSocket())
            using (new RunTests.ParallelWorkerTeardown(() => HostWorker, () => workerNames, GetTestRunTimeStamp()))
            {
                // get system-assigned port which will passed to workers with "workerport" parameter
                int workerPort;
                if (commandLineArgs.HasArg("workerport"))
                {
                    workerPort = (int)commandLineArgs.ArgAsLong("workerport");
                }
                else
                {
                    // Select the first unused port above 9810 to communicate with the worker.
                    // The Windows server "macs2.gs.washington.edu" is configured to be able to use any port between 9810 and 9820
                    workerPort = UnusedPortFinder.FindUnusedPort(9810, 65535);
                }
                receiver.Bind($"tcp://*:{workerPort}");

                // try to kill docker workers if process is terminated externally (e.g. SkylineTester)
                Kernel32Test.SetConsoleCtrlHandler(c =>
                {
                    // The run tag matters most here. workerNames is only committed once a container
                    // CONNECTS, so one that was launched and has not connected yet is running and
                    // absent from that list - and this handler kills the process immediately after,
                    // so neither Dispose nor ProcessExit gets a turn. Matching on the tag reaches
                    // those containers, where names alone would leave them behind.
                    RunTests.KillParallelWorkers(HostWorker, workerNames, GetTestRunTimeStamp());
                    cts.Cancel();
                    Process.GetCurrentProcess().Kill();
                    return true;
                }, true);

                if (dockerWorkerCount > 0)
                {
                    long availableBytesForNormalWorkers = MemoryInfo.AvailableBytes - MinBytesPerBigWorker;

                    int normalWorkerCount = workerCount - 1;
                    long normalWorkerBytes = MinBytesPerNormalWorker * normalWorkerCount;
                    long totalWorkerBytes = normalWorkerBytes + MinBytesPerBigWorker;
                    if (availableBytesForNormalWorkers < normalWorkerBytes)
                    {
                        // As many workers as the free memory holds rather than none: on a shared
                        // machine something else can be holding memory the run counted on, and
                        // fewer workers is a slower run where stopping is a failed one
                        long fitting = Math.Max(0, availableBytesForNormalWorkers / MinBytesPerNormalWorker);
                        if (fitting < 1)
                            throw new ArgumentException($"not enough free memory ({MemoryInfo.AvailableBytes / MemoryInfo.Mebibyte} MB) for {workerCount} workers: need at least {totalWorkerBytes / MemoryInfo.Mebibyte} MB");
                        var reduced = $"Only {MemoryInfo.AvailableBytes / MemoryInfo.Mebibyte} MB of memory is free, " +
                                      $"enough for {fitting} of the {normalWorkerCount} Docker workers asked for " +
                                      $"({totalWorkerBytes / MemoryInfo.Mebibyte} MB needed); running with {fitting}.";
                        Console.WriteLine(reduced);
                        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TEAMCITY_VERSION")))
                            Console.WriteLine($"##teamcity[message text='{reduced}' status='WARNING']");
                        normalWorkerCount = (int) fitting;
                        dockerWorkerCount = normalWorkerCount;
                        workerCount = normalWorkerCount + 1;
                    }

                    long perWorkerBytes = availableBytesForNormalWorkers / normalWorkerCount;

                    // The download cache the workers share exists before any of them starts. A worker
                    // in a container that looked for the folder, and then found another worker had
                    // created it, went on being told for about 5 seconds that it was not there, and
                    // could not create its temporary file in it ("Win32 Error: 267").
                    Directory.CreateDirectory(SimpleFileDownloader.GetCachedDownloadsDirectory());

                    void LaunchDockerWorkers()
                    {
                        bool waitForWorkerConnect = commandLineArgs.ArgAsBool("waitforworkers");
                        if (waitForWorkerConnect)
                        {
                            for (int i = 0; i < normalWorkerCount; ++i)
                            {
                                int i2 = i;
                                TryHelper.Try<Exception>(() => LaunchAndWaitForDockerWorker(i2, commandLineArgs, ref workerNames, false, perWorkerBytes, workerPort, workerInfoByName, log, coverageSnapshots), 4, 3000);
                            }
                        }
                        else
                        {
                            for (int i = 0; i < normalWorkerCount; ++i)
                            {
                                LaunchDockerWorker(i, commandLineArgs, ref workerNames, false, perWorkerBytes, workerPort, log, coverageSnapshots);
                                Thread.Sleep(1000);
                            }
                        }
                        //LaunchDockerWorker(normalWorkerCount, commandLineArgs, ref workerNames, true);
                    }

                    factory.StartNew(() => {
                        try
                        {
                            LaunchDockerWorkers();
                        }
                        catch (Exception e)
                        {
                            Console.Error.WriteLine("Error launching Docker workers: " + e);
                            RunTests.ParallelWorkerTeardown.TearDownNow();   // Exit runs no finally
                            Environment.Exit(1);
                        }
                    });
                }

                // fix this to get PID of TestRunner, not dotCover
                HostWorker = LaunchHostWorker(commandLineArgs, workerPort, log, coverageSnapshots);
                // A worker still counts while its container is booting. Without that, a replacement is
                // launched into a pool that is declared empty a second later, and it can never register.
                bool AnyWorkerAliveOrPending()
                {
                    return workerInfoByName.Any(kvp => kvp.Value.IsAlive &&
                        (!kvp.Value.Reserved ||
                         DateTime.UtcNow - kvp.Value.ReservedAt < TimeSpan.FromSeconds(workerTimeout)));
                }

                // wait for workers to finish
                void WaitForWorkersToFinish()
                {
                    // server test thread will not return until all workers have finished in order to handle requeued tests
                    while (!cts.IsCancellationRequested || workerInfoByName.IsEmpty || AnyWorkerAliveOrPending())
                    {
                        if (workerInfoByName.IsEmpty || AnyWorkerAliveOrPending())
                        {
                            Thread.Sleep(1000);
                            continue;
                        }

                        cts.Cancel();
                    }
                }

                tasks.Add(factory.StartNew(() => {
                    try
                    {
                        WaitForWorkersToFinish();
                    }
                    catch (Exception e)
                    {
                        Console.Error.WriteLine("Error running worker wait thread: " + e);
                        RunTests.ParallelWorkerTeardown.TearDownNow();   // Exit runs no finally
                        Environment.Exit(1);
                    }
                }, TaskCreationOptions.LongRunning));

                Console.WriteLine("Running {0}{1} tests{2}{3} in parallel with {4} workers...",
                    testList.Count,
                    testList.Count < unfilteredTestList.Count ? "/" + unfilteredTestList.Count : "",
                    (loop <= 0) ? " forever" : (loop == 1) ? "" : " in " + loop + " loops",
                    "", /*(repeat <= 1) ? "" : ", repeated " + repeat + " times each per language",*/
                    workerCount);

                var waitingForWorkers = new Stopwatch();
                waitingForWorkers.Start();

                // main thread listens for workers to connect
                while (!cts.IsCancellationRequested)
                {
                    // listen for workerName/IP/tasksPort/resultsPort/heartbeatPort string from a worker
                    if (!receiver.TryReceiveFrameString(TimeSpan.FromSeconds(1), out var workerId))
                    {
                        if (waitingForWorkers.Elapsed.TotalSeconds > workerTimeout)
                        {
                            Console.Error.WriteLine($"No workers connected to the server in {workerTimeout} seconds.");
                            Console.Error.WriteLine("Be sure to check BOTH public and private options if prompted to \"Allow TestRunner to communicate on these networks\".");
                            Console.Error.WriteLine("See https://skyline.ms/wiki/home/development/page.view?name=Troubleshooting_parallel_mode for troubleshooting tips.\r\n");

                            RunTests.ParallelWorkerTeardown.TearDownNow();   // Exit runs no finally
                            Environment.Exit(1);
                        }
                        continue;
                    }

                    waitingForWorkers.Stop();

                    string[] workerIdParts = workerId.Split('/');
                    string workerName = workerIdParts[0];
                    string workerIP = workerIdParts[1];
                    string tasksPort = workerIdParts[2];
                    string resultsPort = workerIdParts[3];
                    string heartbeatPort = workerIdParts[4];
                    bool isBigWorker = workerName.Contains(HOST_WORKER_NAME) || workerName.Contains(BIG_WORKER_NAME);
                    var workerInfo = workerInfoByName[workerName] = new ParallelWorkerInfo();

                    Console.WriteLine($"Connection from worker {workerId}");
                    void HandleWorkerConnection()
                    {
                        using (var workerSender = new PushSocket($">tcp://{workerIP}:{tasksPort}"))
                        using (var workerReceiver = new PullSocket($">tcp://{workerIP}:{resultsPort}"))
                        {

                            while (!cts.IsCancellationRequested)
                            {
                                // listen for "ready" signal from worker
                                if (!workerReceiver.TryReceiveSignal(TimeSpan.FromSeconds(3), out bool signal) && workerInfo.IsAlive)
                                    continue;

                                if (!workerInfo.IsAlive)
                                    return;

                                QueuedTestInfo testInfo = null;
                                List<string> claimedToolsDirectories = null;
                                bool runIsOver;
                                lock (testQueue) // Check out a test and count it as in flight as one step
                                {
                                    if (isBigWorker)
                                        testInfo = TryCheckOutTest(nonParallelTestQueue, out claimedToolsDirectories);
                                    bool gotNonParallelTest = testInfo != null;
                                    if (testInfo == null)
                                        testInfo = TryCheckOutTest(testQueue, out claimedToolsDirectories);

                                    if (testInfo != null)
                                    {
                                        if (gotNonParallelTest)
                                            ++nonParallelTestsInFlight;
                                        else
                                            ++parallelTestsInFlight;
                                    }

                                    // Nothing left that this worker in particular could ever be given.
                                    // The queues have to be tested rather than inferred from having got
                                    // nothing: a checkout also comes back empty when everything left
                                    // needs a tools directory another worker is still in, and retiring
                                    // over that would lose a worker for the rest of the run.
                                    runIsOver = testInfo == null && parallelTestsInFlight == 0 && testQueue.IsEmpty &&
                                                (!isBigWorker || (nonParallelTestsInFlight == 0 && nonParallelTestQueue.IsEmpty));
                                }

                                if (testInfo == null)
                                {
                                    if (!runIsOver)
                                    {
                                        // Some other worker still holds a test and will queue its next
                                        // one when it finishes. Retiring this worker over a momentarily
                                        // empty queue would shrink the pool for the rest of the run.
                                        Thread.Sleep(500); // Enough that idle workers are not trading messages flat out
                                        workerSender.TrySendFrame(TimeSpan.FromSeconds(5), WORKER_WAIT_MESSAGE);
                                        continue;
                                    }
                                    workerSender.TrySendFrame(WORKER_QUIT_MESSAGE);
                                    workerInfo.Retired = true;
                                    workerInfo.IsAlive = false;
                                    return;
                                }

                                string testName = testInfo.TestInfo.TestMethod.Name;
                                bool gotResult = false;
                                try
                                {
                                    //Console.WriteLine(testInfo.TestMethod.Name);
                                    workerInfo.CurrentTestStarted = DateTime.UtcNow;
                                    workerInfo.CurrentTestPass = testInfo.Pass;
                                    workerInfo.CurrentTest = testInfo.TestInfo.TestMethod.Name + "/" + testInfo.Language + "/" + testInfo.Pass;
                                    if (!workerSender.TrySendFrame(TimeSpan.FromSeconds(5), workerInfo.CurrentTest))
                                        continue;
                                    lock (timer) timer.Start();
                                    byte[] result = null;
                                    while (!workerReceiver.TryReceiveFrameBytes(TimeSpan.FromSeconds(5), out result) && workerInfo.IsAlive) { }
                                    if (result == null)
                                        continue;
                                    gotResult = true;
                                    bool testPassed = Convert.ToBoolean(result[0]);
                                    if (!testPassed)
                                        Interlocked.Increment(ref testsFailed);
                                    string testOutput = Encoding.UTF8.GetString(result, 1, result.Length - 1);
                                    LogTestOutput(testOutput, log, testInfo.LoggedPass);
                                    Interlocked.Increment(ref testsResultsReturned);
                                    testInfo.MarkRun();
                                    // Only now that this pair's result is in can it go back in the queue,
                                    // which is what keeps another worker from running it concurrently
                                    if (testInfo.TryAdvance())
                                        QueueFor(testInfo).Enqueue(testInfo);
                                    else
                                    {
                                        // Done with the test, so anything that was waiting on it - the
                                        // per-language pass 2 entries behind a lead entry - can go in now
                                        foreach (var followOnEntry in testInfo.CreateFollowOnEntries())
                                            QueueFor(followOnEntry).Enqueue(followOnEntry);
                                    }
                                }
                                finally
                                {
                                    // Read once, and only where it can mean anything. The heartbeat
                                    // thread can set this at any moment, including after the success
                                    // path above has already advanced the entry and queued it: a result
                                    // coming back means the test finished, so whatever the flag says by
                                    // now, this is only an abandonment when nothing came back.
                                    bool wedged = !gotResult && workerInfo.Wedged;
                                    if (!gotResult && !wedged)
                                    {
                                        // A worker given up on for missed heartbeats may still be running
                                        // its test, starved of CPU rather than dead. Stop its container
                                        // before its claims are released below, or the next worker to take
                                        // the same tools directory or test data would share it with a
                                        // process still using it.
                                        if (!workerName.Contains(HOST_WORKER_NAME) && !cts.IsCancellationRequested)
                                        {
                                            try
                                            {
                                                RunTests.RunCommand("docker", $"kill {workerName}", $"Failed to stop {workerName}");
                                            }
                                            catch (Exception e)
                                            {
                                                // Usually gone already, which is the outcome wanted
                                                Console.Error.WriteLine(e.Message);
                                            }
                                        }
                                        // Put it back even when the run is being cancelled and nobody
                                        // will pick it up again. A test that got no result did not run,
                                        // and leaving it in the queue is what lets the end of the run
                                        // notice that and say so instead of reporting success. Only a
                                        // test that has now lost MAX_LOST_WORKERS_PER_TEST workers stays
                                        // out, failed: by then it is the likelier cause.
                                        if (testInfo.RecordLostWorker() || cts.IsCancellationRequested)
                                        {
                                            Console.Error.WriteLine($"No result for test {workerInfo.CurrentTest}; requeuing " +
                                                                    $"(worker {testInfo.LostWorkerCount} of {MAX_LOST_WORKERS_PER_TEST} it may lose)...");
                                            QueueFor(testInfo).Enqueue(testInfo);
                                        }
                                        else
                                        {
                                            Interlocked.Increment(ref testsFailed);
                                            // The !!! shape Report() and SkylineNightly parse, in the log
                                            lock (workerInfoByName)
                                            {
                                                foreach (var line in new[]
                                                {
                                                    $"!!! {testName} FAILED",
                                                    $"{MAX_LOST_WORKERS_PER_TEST} workers stopped responding while running " +
                                                    $"{workerInfo.CurrentTest}, each given up on without a result, so the test " +
                                                    @"is not tried again. No stack trace: nothing came back from the workers.",
                                                    @"!!!"
                                                })
                                                {
                                                    Console.WriteLine(line);
                                                    log?.WriteLine(line);
                                                }
                                                log?.Flush();
                                            }
                                        }
                                    }

                                    // Only stop counting this test as in flight once it is either queued
                                    // again or finished for good. Releasing it any earlier would leave a
                                    // moment where it is in neither place, and a worker arriving then
                                    // would conclude the run was over.
                                    lock (testQueue)
                                    {
                                        // The directories claimed at checkout, not the ones the entry
                                        // wants now: advancing it off pass 1 narrows that to a single
                                        // language and would leave the rest claimed forever.
                                        if (claimedToolsDirectories != null)
                                            toolsDirectoriesInUse.ExceptWith(claimedToolsDirectories);

                                        if (wedged)
                                        {
                                            // Deliberately not requeued above, and its directories moved
                                            // across rather than freed. The worker was given up on, not
                                            // seen to stop, so its process may still be in them: handing
                                            // the test to somebody else would put two workers in one
                                            // directory, the collision this all exists to prevent
                                            // (issue 4447). Kept so the end of the run can say it never
                                            // finished, and held so nothing queues behind it forever.
                                            abandonedEntries.Add(testInfo);
                                            if (claimedToolsDirectories != null)
                                                permanentlyHeldDirectories.UnionWith(claimedToolsDirectories);
                                        }

                                        if (testInfo.TestInfo.DoNotRunInParallel)
                                            --nonParallelTestsInFlight;
                                        else
                                            --parallelTestsInFlight;
                                    }
                                    workerInfo.CurrentTest = null; // Between tests, so not one to time
                                }
                            }
                        }
                    }

                    tasks.Add(factory.StartNew(() => {
                        try
                        {
                            HandleWorkerConnection();
                        }
                        catch (Exception e)
                        {
                            Console.Error.WriteLine("Error in worker handling thread: " + e);
                            RunTests.ParallelWorkerTeardown.TearDownNow();   // Exit runs no finally
                            Environment.Exit(1);
                        }
                    }, TaskCreationOptions.LongRunning));

                    // start heartbeat for worker
                    void ListenForWorkerHeartbeat()
                    {
                        using (var workerHeartbeat = new PullSocket($">tcp://{workerIP}:{heartbeatPort}"))
                        {
                            var msg = new Msg();
                            msg.InitEmpty();
                            int missedHeartbeats = 0;
                            while (!cts.IsCancellationRequested)
                            {
                                if (!workerHeartbeat.TryReceive(ref msg, TimeSpan.FromSeconds(5)))
                                {
                                    // Give it the next window or two before writing it off - see
                                    // MISSED_HEARTBEATS_BEFORE_DEAD for why one missed window is not
                                    // enough to act on
                                    if (++missedHeartbeats < MISSED_HEARTBEATS_BEFORE_DEAD)
                                        continue;

                                    workerInfo.IsAlive = false;

                                    // Judge this on whether the worker was told to stop, not on whether
                                    // the queue happens to be empty: with one entry per test/language
                                    // pair it usually is, which would mean never noticing a worker died
                                    if (workerInfo.Retired || cts.IsCancellationRequested)
                                        return;
                                    // Written to the LOG rather than only to the console, so a run that
                                    // sheds workers says so. Deliberately says nothing about WHY the
                                    // worker went quiet: all this detection knows is that heartbeats
                                    // stopped, and a container starved of CPU can miss its window while
                                    // its test runs on - see MISSED_HEARTBEATS_BEFORE_DEAD. The exit code
                                    // would settle it, but `docker run --rm` deletes the container before
                                    // anything can ask. Not a failure of the test it held: that goes back
                                    // in the queue for another worker, and fails only when
                                    // MAX_LOST_WORKERS_PER_TEST workers are lost running it - see where
                                    // the worker's connection gives up waiting for its result.
                                    var lostTest = workerInfo.CurrentTest;
                                    var report = lostTest == null
                                        ? new[]
                                        {
                                            $"Worker {workerName} stopped responding between tests and was " +
                                            @"given up on. No test result was lost, but the pool is smaller."
                                        }
                                        : new[]
                                        {
                                            $"Worker {workerName} stopped responding while running {lostTest} and " +
                                            @"was given up on. No result came back for that test."
                                        };
                                    lock (workerInfoByName)   // Every worker's heartbeat runs its own thread
                                    {
                                        foreach (var line in report)
                                        {
                                            Console.WriteLine(line);
                                            log?.WriteLine(line);
                                        }
                                        log?.Flush();
                                    }
                                    if (commandLineArgs.ArgAsBool("coverage"))
                                    {
                                        Console.WriteLine("Aborting coverage run due to failed worker (coverage from that worker is lost).");
                                        // Scoped to this run: without the names and the tag, this kills
                                        // every worker container on the machine, including a concurrent
                                        // run's - and this path then kills the process, so it is the
                                        // last chance to get the scope right.
                                        RunTests.KillParallelWorkers(HostWorker, workerNames, GetTestRunTimeStamp());
                                        Process.GetCurrentProcess().Kill();
                                    }

                                    if (workerCount > 0 && !cts.IsCancellationRequested && !AnyWorkerAliveOrPending())
                                    {
                                        Console.WriteLine("No more workers alive: starting another worker.");

                                        // Hold its place before launching it. The run cancels as soon as
                                        // nothing is alive, which is now, so a replacement with no slot
                                        // of its own would be cancelled out from under itself long
                                        // before a Windows container could boot and connect.
                                        int replacementIndex = workerInfoByName.Count + 1;
                                        workerInfoByName[DockerWorkerName(replacementIndex, true)] =
                                            new ParallelWorkerInfo { Reserved = true, ReservedAt = DateTime.UtcNow };
                                        LaunchDockerWorker(replacementIndex, commandLineArgs, ref workerNames, true, MinBytesPerBigWorker, workerPort, log, coverageSnapshots);
                                    }
                                    return;
                                }
                                //Console.WriteLine($"Heartbeat from {workerIP}.");
                                missedHeartbeats = 0; // Only consecutive misses count towards death

                                // A heartbeat says the worker's process is up, not that its test is
                                // getting anywhere. Stop waiting on one that plainly is not.
                                var currentTest = workerInfo.CurrentTest;
                                if (currentTest != null && !workerInfo.Wedged &&
                                    workerInfo.CurrentTestPass != LEAK_PASS &&
                                    DateTime.UtcNow - workerInfo.CurrentTestStarted > WEDGED_TEST_TIMEOUT)
                                {
                                    Console.WriteLine(
                                        $"Worker {workerName} has been on test {currentTest} for over " +
                                        $"{WEDGED_TEST_TIMEOUT.TotalMinutes} minutes and is presumed wedged; giving up on it.");
                                    workerInfo.Wedged = true;
                                    workerInfo.IsAlive = false;
                                    return;
                                }
                                Thread.Sleep(3000);
                            }
                            workerInfo.IsAlive = false;
                        }
                    }

                    factory.StartNew(() => {
                        try
                        {
                            ListenForWorkerHeartbeat();
                        }
                        catch (Exception e)
                        {
                            Console.Error.WriteLine("Error listening for worker heartbeat: " + e);
                            RunTests.ParallelWorkerTeardown.TearDownNow();   // Exit runs no finally
                            Environment.Exit(1);
                        }
                    }, TaskCreationOptions.LongRunning);
                }

                Console.WriteLine("Waiting for worker tasks to finish.");
                foreach (var task in tasks)
                    task.Wait();

                Console.WriteLine($"Parallel testing finished in {timer.Elapsed} ({timer.Elapsed.TotalSeconds}s)");

                // Inside the teardown scope on purpose. Under coverage the host worker IS dotCover, and
                // teardown kills it - so generating the report after the scope closes reports on a
                // process that was just killed, and every parallel coverage run fails.
                if (coverageSnapshots.Any())
                {
                    // Being inside the scope is not enough on its own. dotCover writes its snapshot
                    // when the profiled process EXITS, and the server task returns as soon as it has
                    // sent the quit message - so the tasks completing does not mean the host worker
                    // is gone. Without this wait the report is generated before the snapshot exists,
                    // and teardown then kills the process that was about to write it.
                    if (HostWorker != null && !HostWorker.HasExited &&
                        !HostWorker.WaitForExit(HOST_WORKER_EXIT_TIMEOUT_MILLIS))
                    {
                        Console.WriteLine(
                            $"Host worker did not exit within {HOST_WORKER_EXIT_TIMEOUT_MILLIS} ms; coverage may be incomplete.");
                    }

                    GenerateCoverageReport(commandLineArgs, coverageSnapshots);
                }
            }

            // Every worker has finished, so anything still queued is work nobody ever ran - most likely
            // because the only worker that could have run it went away. Report that rather than passing:
            // a run that quietly skipped tests must not look like a run that passed them.
            // A run that loops until something stops it always has work outstanding at the moment it
            // stops, so leftover QUEUE entries prove nothing by themselves. The ones that never ran
            // at all still do.
            var leftInQueue = testQueue.Concat(nonParallelTestQueue).ToList();
            if (LoopsForever(loop))
                leftInQueue = leftInQueue.Where(entry => !entry.HasRun).ToList();

            // Abandoned entries are NOT subject to that: they were taken from the queue by a worker
            // that then went away or wedged, which is a failure whatever the loop mode. Filtering
            // them by HasRun is what hid this all along - a test that dies on its fifth pass has run
            // four times, so every one of them was dropped, and four nights of runs that each lost
            // half their workers ended reporting no failures at all.
            var neverRun = leftInQueue.Concat(abandonedEntries).ToList();

            if (neverRun.Count > 0)
            {
                // Reported as one failure per test, in the shape Report() and SkylineNightly both
                // parse, and written to the log rather than only to the console - Report() reads the
                // log file. Summarizing on stderr instead, as this used to, produces a run that fails
                // while its own summary says "No failures" and names nothing.
                foreach (var entry in neverRun)
                {
                    foreach (var line in new[]
                    {
                        $"!!! {entry.TestInfo.TestMethod.Name} FAILED",
                        $"Never run: {entry.RemainingRunCount} queued run(s) in {entry.Language} were " +
                        @"left behind when the worker holding them went away or wedged.",
                        @"!!!"
                    })
                    {
                        Console.WriteLine(line);
                        log.WriteLine(line);
                    }
                }
                log.Flush();
                return false;
            }

            return testsFailed == 0;
        }

        private static string GetFullDotCoverExePath(CommandLineArgs commandLineArgs)
        {
            var pwizRoot = Path.GetDirectoryName(Path.GetDirectoryName(GetSkylineDirectory().FullName));
            if (pwizRoot == null)
                throw new InvalidOperationException("Unable to determine path to ProteoWizard root directory.");
            return Path.Combine(pwizRoot, commandLineArgs.ArgAsString("dotcoverexe"));
        }

        private static void GenerateCoverageReport(CommandLineArgs commandLineArgs, ConcurrentBag<string> coverageSnapshots)
        {
            var pwizRoot = Path.GetDirectoryName(Path.GetDirectoryName(GetSkylineDirectory().FullName))!;
            string dotCoverExe = GetFullDotCoverExePath(commandLineArgs);
            string mergedCoverageFilepath = Path.Combine(pwizRoot, $"coverage{GetTestRunTimeStamp()}.dcvr");
            var snapshotsWithFullPath = coverageSnapshots.Select(s => Path.Combine(pwizRoot, s)).ToList();
            string mergeLogPath = Path.Combine(pwizRoot, "merge.log");
            string mergeErrLogPath = Path.Combine(pwizRoot, "merge.err.log");
            // wait for the snapshots to be saved
            foreach (var snapshot in snapshotsWithFullPath)
            {
                for (int retry = 0; retry < 10 && !File.Exists(snapshot); ++retry)
                    Thread.Sleep(500);
                if (!File.Exists(snapshot))
                    throw new FileNotFoundException($"coverage snapshot {snapshot} did not get saved to disk");
            }
            var psi = new ProcessStartInfo(dotCoverExe, $"merge /LogFile={mergeLogPath} /Output={mergedCoverageFilepath} /Source=" + string.Join(";", snapshotsWithFullPath));
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            var mergeProcess = Process.Start(psi);
            if (mergeProcess == null || mergeProcess.WaitForExit(10000) && mergeProcess.ExitCode != 0)
            {
                Console.WriteLine($"Error merging coverage snapshots: {mergeProcess?.ExitCode ?? -1}");
                Console.WriteLine("Command: " + psi.FileName + " " + psi.Arguments);
                return;
            }
            File.Delete(mergeLogPath);
            File.Delete(mergeErrLogPath);

            string coverageReportFilename = Path.ChangeExtension(mergedCoverageFilepath, ".html");
            psi.Arguments = $"report /ReportType=html /Source={mergedCoverageFilepath} /Output={coverageReportFilename}";
            var reportProcess = Process.Start(psi);
            if (reportProcess == null || reportProcess.WaitForExit(10000) && reportProcess.ExitCode != 0)
            {
                Console.WriteLine($"Error generating coverage report: {reportProcess?.ExitCode ?? -1}");
                Console.WriteLine("Command: " + psi.FileName + " " + psi.Arguments);
                return;
            }

            foreach(var snapshot in snapshotsWithFullPath)
                FileEx.SafeDelete(snapshot);
            Process.Start(coverageReportFilename);
        }

        private static string[] GetLanguages(CommandLineArgs args)
        {
            string value = args.ArgAsString("language");
            if (value == "all")
                return allLanguages;
            // Distinct because prefixes canonicalize, so e.g. "en,en-US" both name the same language
            return value.Split(',').Select(GetCanonicalLanguage).Distinct().ToArray();
        }

        private static string GetCanonicalLanguage(string rawLanguage)
        {
            // If the raw language is a prefix of something from allLanguages, use
            // the full name. Case-insensitively, because a culture name is not case sensitive and
            // "fr-fr" left uncanonicalized names the same tools directory as "fr-FR" while comparing
            // as a different one, which is how two clients end up in it at once (issue 4447).
            foreach (var language in allLanguages)
            {
                if (language.StartsWith(rawLanguage, StringComparison.OrdinalIgnoreCase))
                    return language;
            }
            return rawLanguage;
        }

        private static DirectoryInfo GetSkylineDirectory()
        {
            string skylinePath = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            var skylineDirectory = skylinePath != null ? new DirectoryInfo(skylinePath) : null;
            while (skylineDirectory != null)
            {
                skylineDirectory = skylineDirectory.Parent;
                if (skylineDirectory == null)
                    break;

                if (skylineDirectory.Name.ToLowerInvariant() == "skyline")
                    return skylineDirectory;
                else
                    foreach (var subdir in skylineDirectory.GetDirectories())
                        if (Directory.Exists(Path.Combine(subdir.FullName, "pwiz_tools", "Skyline")))
                            return new DirectoryInfo(Path.Combine(subdir.FullName, "pwiz_tools", "Skyline"));
            }

            return null;
        }

        private static void TeamCitySettings(CommandLineArgs commandLineArgs, out bool teamcityTestDecoration, out string testSpecification)
        {
            teamcityTestDecoration = commandLineArgs.ArgAsBool("teamcitytestdecoration");
            testSpecification = commandLineArgs.ArgAsStringOrDefault("teamcitytestsuite") ??
                                commandLineArgs.ArgAsStringOrDefault("test") ??
                                "all";
        }

        private static void TeamCityStartTestSuite(CommandLineArgs commandLineArgs)
        {
            TeamCitySettings(commandLineArgs, out bool teamcityTestDecoration, out string testSpecification);
            if (teamcityTestDecoration)
                Console.WriteLine($"##teamcity[testSuiteStarted name='{testSpecification}']");
        }

        private static void TeamCityFinishTestSuite(CommandLineArgs commandLineArgs)
        {
            TeamCitySettings(commandLineArgs, out bool teamcityTestDecoration, out string testSpecification);
            if (teamcityTestDecoration)
                Console.WriteLine($"##teamcity[testSuiteFinished name='{testSpecification}']");
        }

        // Run all test passes.
        private static bool RunTestPasses(
            List<TestInfo> testList, 
            List<TestInfo> unfilteredTestList, 
            CommandLineArgs commandLineArgs, 
            StreamWriter log, 
            long loopCount, 
            long repeat,
            bool profiling = false)
        {
            bool buildMode = commandLineArgs.ArgAsBool("buildcheck");
            bool randomOrder = commandLineArgs.ArgAsBool("random");
            bool demoMode = commandLineArgs.ArgAsBool("demo");
            bool offscreen = commandLineArgs.ArgAsBool("offscreen");
            bool internet = commandLineArgs.ArgAsBool("internet");
            bool useOriginalURLs = commandLineArgs.ArgAsBool("originalurls");
            bool perftests = commandLineArgs.ArgAsBool("perftests");
            bool perfFirst = commandLineArgs.ArgAsBool("perffirst"); // Nightly perf order: perf tests first, then the suite, then perf tests in further languages
            bool retrydatadownloads = commandLineArgs.ArgAsBool("retrydatadownloads"); // When true, re-download data files on test failure in case its due to data staleness
            bool runsmallmoleculeversions = commandLineArgs.ArgAsBool("runsmallmoleculeversions"); // Run the various tests that are versions of other tests with the document completely converted to small molecules?
            bool recordauditlogs = commandLineArgs.ArgAsBool("recordauditlogs"); // Replace or create audit logs for tutorial tests
            bool useVendorReaders = commandLineArgs.ArgAsBool("vendors");
            bool showStatus = commandLineArgs.ArgAsBool("status");
            bool showFormNames = commandLineArgs.ArgAsBool("showformnames");
            bool aiConnector = commandLineArgs.ArgAsBool("aiconnector"); // Register each test's Skyline with the MCP, so a session can drive a paused test
            bool qualityMode = commandLineArgs.ArgAsBool("quality");
            bool pass0 = commandLineArgs.ArgAsBool("pass0");
            bool pass1 = commandLineArgs.ArgAsBool("pass1");
            bool pass2 = commandLineArgs.ArgAsBool("pass2");
            int timeoutMultiplier = (int) commandLineArgs.ArgAsLong("multi");
            int pauseSeconds = (int) commandLineArgs.ArgAsLong("pause");
            int pauseStartingScreenshot = (int)commandLineArgs.ArgAsLong("startingshot");
            var formList = commandLineArgs.ArgAsString("form");
            if (!formList.IsNullOrEmpty())
                perftests = true;
            var pauseDialogs = (string.IsNullOrEmpty(formList)) ? null : formList.Split(',');
            var results = commandLineArgs.ArgAsString("results");
            var maxSecondsPerTest = commandLineArgs.ArgAsDouble("maxsecondspertest");
            var dmpDir = commandLineArgs.ArgAsString("dmpdir");
            bool teamcityTestDecoration = commandLineArgs.ArgAsBool("teamcitytestdecoration");
            bool teamcityCleanup = commandLineArgs.ArgAsBool("teamcitycleanup");
            bool verbose = commandLineArgs.ArgAsBool("verbose");
            bool reportHeaps = commandLineArgs.ArgAsBool("reportheaps");
            bool reportHandles = commandLineArgs.ArgAsBool("reporthandles");
            bool sortHandlesByCount = commandLineArgs.ArgAsBool("sorthandlesbycount");
            int dotMemoryWarmup = (int) commandLineArgs.ArgAsLong("dotmemorywarmup");
            int dotMemoryWaitRuns = (int) commandLineArgs.ArgAsLong("dotmemorywaitruns");
            bool dotMemoryCollectAllocations = commandLineArgs.ArgAsBool("dotmemorycollectallocations");
            string parallelMode = commandLineArgs.ArgAsString("parallelmode");
            bool serverMode = parallelMode == "server";
            bool clientMode = parallelMode == "client";
            bool asNightly = offscreen && qualityMode;  // While it is possible to run quality off screen from the Quality tab, this is what we use to distinguish for treatment of perf tests
            bool coverage = commandLineArgs.ArgAsBool("coverage");

            // If pausing for screenshots, make sure this process is allowed to fully activate its forms
            if (pauseSeconds != 0)
            {
                Process.GetCurrentProcess().AllowSetForegroundWindow();
            }

            // If running Nightly tests, remove any flagged for exclusion by the NoNightlyTesting custom attribute
            if (asNightly)
            {
                testList.RemoveAll(test => test.DoNotRunInNightly);
                unfilteredTestList.RemoveAll(test => test.DoNotRunInNightly);
            }

            // If we haven't been told to run perf tests, remove any from the list
            // which may have shown up by default
            if (!perftests)
            {
                testList.RemoveAll(test => test.IsPerfTest);
                unfilteredTestList.RemoveAll(test => test.IsPerfTest);
            }

            // If this is a nightly run, check the SKYLINE_NIGHTLY_TEST_EXCLUSIONS env var
            HandleNightlyTestExclusions(testList, unfilteredTestList, log, asNightly);

            // Even if we have been told to run perftests, if none are in the list
            // then make sure we don't chat about perf tests in the log
            perftests &= testList.Any(t => t.IsPerfTest);
            perfFirst &= perftests;

            if (buildMode)
            {
                randomOrder = false;
                demoMode = false;
                offscreen = true;
                useVendorReaders = true;
                showStatus = false;
                qualityMode = false;
                pauseSeconds = 0;
            }

            if (serverMode)
            {
                if (coverage)
                {
                    if (!File.Exists(GetFullDotCoverExePath(commandLineArgs)))
                        throw new ArgumentException($"The file specified by dotcoverexe ({commandLineArgs.ArgAsString("dotcoverexe")} does not exist: it must be the path to command-line dotCover.exe relative to the pwiz root");
                }

                return PushToTestQueue(testList, unfilteredTestList, commandLineArgs, log);
            }

            if (coverage)
                throw new ArgumentException("Coverage only works in parallel testing mode.");

            var runTests = new RunTests(
                demoMode, buildMode, offscreen, internet, useOriginalURLs, showStatus, perftests,
                runsmallmoleculeversions, recordauditlogs, teamcityTestDecoration, teamcityCleanup,
                retrydatadownloads,
                pauseDialogs, pauseSeconds, pauseStartingScreenshot, useVendorReaders, timeoutMultiplier,
                results, log, verbose, clientMode, reportHeaps, reportHandles, sortHandlesByCount, aiConnector);

            // Configure dotMemory snapshot settings only when explicitly requested
            if (commandLineArgs.HasArg("dotmemorywarmup") || commandLineArgs.HasArg("dotmemorywaitruns"))
            {
                runTests.DotMemoryWarmupRuns = dotMemoryWarmup;
                runTests.DotMemoryWaitRuns = dotMemoryWaitRuns;
                runTests.DotMemoryCollectAllocations = dotMemoryCollectAllocations;
            }

            // Take dotMemory snapshots after specific test numbers (e.g. dotmemoryattests=187,188)
            var dotMemoryAtTests = commandLineArgs.ArgAsString("dotmemoryattests");
            if (!string.IsNullOrEmpty(dotMemoryAtTests))
            {
                runTests.DotMemoryAtTests = new List<int>(
                    dotMemoryAtTests.Split(',').Select(s => int.Parse(s.Trim())));
                runTests.DotMemoryCollectAllocations = dotMemoryCollectAllocations;
            }

            var timer = new Stopwatch();
            timer.Start();
            using (new DebuggerListener(runTests))
            {
                if (asNightly && !string.IsNullOrEmpty(dmpDir) && Directory.Exists(dmpDir))
                {
                    runTests.Log("# Deleting memory dumps.\r\n");

                    var dmpDirInfo = new DirectoryInfo(dmpDir);
                    var memoryDumps = dmpDirInfo.GetFileSystemInfos("*.dmp")
                        .OrderBy(f => f.CreationTime)
                        .ToArray();

                    runTests.Log("# Found {0} memory dumps in {1}.\r\n", memoryDumps.Length, dmpDir);

                    // Only keep 5 pairs. If memory dumps are deleted manually it could
                    // happen that we delete a pre-dump but not a post-dump
                    if (memoryDumps.Length > 10)
                    {
                        foreach (var dmp in memoryDumps.Take(memoryDumps.Length - 10))
                        {
                            // Just to double check that we don't delete other files
                            if (dmp.Extension == ".dmp" &&
                                (dmp.Name.StartsWith("pre_") || dmp.Name.StartsWith("post_")))
                            {
                                runTests.Log("# Deleting {0}.\r\n", dmp.FullName);
                                File.Delete(dmp.FullName);

                                if (File.Exists(dmp.FullName))
                                    runTests.Log("# WARNING: {0} not deleted.\r\n", dmp.FullName);
                            }
                            else
                            {
                                runTests.Log("# Skipping deletion of {0}.\r\n", dmp.FullName);
                            }
                        }
                    }

                    runTests.Log("\r\n");
                }

                if (commandLineArgs.ArgAsBool("clipboardcheck"))
                {
                    runTests.TestContext.Properties["ClipboardCheck"] = "TestRunner clipboard check";
                    Console.WriteLine("Checking clipboard use for {0} tests...\n", testList.Count);
                    loopCount = 1;
                    randomOrder = false;
                }
                else if (commandLineArgs.ArgAsBool("showheader"))
                {
                    if (!randomOrder && formList.IsNullOrEmpty() && perftests && !perfFirst)
                        runTests.Log("Perf tests will run last, for maximum overall test coverage.\r\n");
                    runTests.Log("Running {0}{1} tests{2}{3}...\r\n",
                        testList.Count,
                        testList.Count < unfilteredTestList.Count ? "/" + unfilteredTestList.Count : "",
                        (loopCount <= 0) ? " forever" : (loopCount == 1) ? "" : " in " + loopCount + " loops",
                        (repeat <= 1) ? "" : ", repeated " + repeat + " times each per language");
                    // Record the session environment once per run. Nightly reports heap leaks on the
                    // native-dialog / connector tests on most machines but NOT on all of them (RITACH-DSK and
                    // KAIPOT-PC1 were clean on the same commit), and the leading explanation is that Win32
                    // window create/destroy leaks native heap in a Terminal Services (remoted display) session.
                    // Logging this makes that correlation checkable from the nightly logs alone -- and tells us
                    // whether TerminalServerSession is even a trustworthy way to detect the condition, since it
                    // has been observed reading False in a session whose SESSIONNAME is "RDP-Tcp#0".
                    runTests.Log("# Session: TerminalServerSession={0}, SESSIONNAME={1}, MonitorCount={2}\r\n",
                        SystemInformation.TerminalServerSession,
                        Environment.GetEnvironmentVariable("SESSIONNAME") ?? "(unset)",
                        SystemInformation.MonitorCount);
                    // Display layout, for the net10 GDI+ failures that appear ONLY on the MacCoss
                    // console agent. Every one of them is the same stack: a form being shown ->
                    // SplitContainer.OnLayout -> RepaintSplitterRect -> Graphics.FillRectangle
                    // throwing "A generic error occurred in GDI+". Offscreen mode parks every form
                    // at CommonFormEx.GetOffscreenPoint(), which is min(all screen origins) minus
                    // the PRIMARY screen size -- so the coordinate, and whether the window keeps any
                    // owning monitor at all, depends entirely on the agent's display layout. The
                    // same tests pass on the AWS agents and on a 2-monitor dev box, so log the
                    // layout that does produce it. Calls the real method rather than restating the
                    // formula, so this cannot drift from what SetOffscreen actually does.
                    foreach (var screen in Screen.AllScreens)
                        runTests.Log("# Screen: {0} bounds={1} working={2}{3}\r\n",
                            screen.DeviceName, screen.Bounds, screen.WorkingArea,
                            screen.Primary ? " PRIMARY" : "");
                    runTests.Log("# Offscreen point: {0}\r\n", CommonFormEx.GetOffscreenPoint());
                    // The memory columns are only comparable between runs under the same GC
                    // regime. A container's memory limit or a machine-wide DOTNET_gc* variable
                    // changes it, and nothing else in the log would say so.
                    var gcConfig = GC.GetConfigurationVariables();
                    var gcKeys = new[] { "GCServer", "GCConcurrent", "GCName", "GCConserveMemory", "GCHeapHardLimit", "GCHeapHardLimitPercent", "GCRegionRange" };
                    runTests.Log("# GC: server={0}, concurrent={1}, {2}\r\n", GCSettings.IsServerGC,
                        AppContext.GetData("System.GC.Concurrent") ?? "default",
                        string.Join(", ", gcKeys.Where(gcConfig.ContainsKey).Select(k => k + "=" + gcConfig[k])));
                }

                // Get list of languages
                var languages = buildMode
                    ? new[] { "en-US" }
                    : GetLanguages(commandLineArgs);

                if (showFormNames)
                    runTests.Skyline.Set("ShowFormNames", true);

                var removeList = new List<TestInfo>();

                // Pass 0: Test an interesting collection of edge cases:
                //         French number format,
                //         No vendor readers,
                //         No internet access,
                if (pass0)
                {
                    if (!clientMode)
                    {
                        runTests.Log("\r\n");
                        runTests.Log("# Pass 0: Run with French number format, no vendor readers, no internet access.\r\n");
                        if (testList.Any(t => t.IsPerfTest))
                        {
                            // These are largely about vendor and/or internet performance, so not worth doing in pass 0
                            runTests.Log("# Skipping perf tests for pass 0.\r\n");
                        }
                    }

                    runTests.Language = new CultureInfo(PASS_0_AND_1_LANGUAGE);
                    runTests.Skyline.Set("NoVendorReaders", true);
                    runTests.AccessInternet = false;
                    runTests.RunPerfTests = false;
                    runTests.CheckCrtLeaks = CrtLeakThreshold;
                    for (int testNumber = 0; testNumber < testList.Count; testNumber++)
                    {
                        var test = testList[testNumber];
                        if (test.IsPerfTest)
                        {
                            // These are largely about vendor and/or internet performance, so not worth doing in pass 0
                            continue;
                        }
                        if (!runTests.Run(test, 0, testNumber, dmpDir, false) || // No point in re-running a failed test
                            RunOnceTestNames.Contains(test.TestMethod.Name)) // No point in running certain tests more than once
                        {
                            removeList.Add(test);
                        }
                    }
                    runTests.Skyline.Set("NoVendorReaders", false);
                    runTests.AccessInternet = internet;
                    runTests.RunPerfTests = perftests;
                    runTests.CheckCrtLeaks = 0;

                    foreach (var removeTest in removeList)
                        testList.Remove(removeTest);
                    removeList.Clear();
                }

                // Pass 1: Look for cumulative leaks when test is run multiple times.
                if (pass1)
                {
                    if (!clientMode)
                    {
                        runTests.Log("\r\n");
                        runTests.Log("# Pass 1: Run tests multiple times to detect memory leaks.\r\n");
                        if (testList.Any(t => t.IsPerfTest))
                        {
                            // These are generally too lengthy to run multiple times, so not a good fit for pass 1
                            runTests.Log("# Skipping perf tests for pass 1 leak checks.\r\n");
                        }
                        if (asNightly && !pass2)
                        {
                            // NB the phrase "# Leak checking only" in a log is a key for SkylineNightly to post to a different URL - so don't mess with this.
                            runTests.Log("# Leak checking only: pass 1 is repeated over every test until the run is stopped.\r\n");
                        }
                    }

                    var maxDeltas = new LeakTracking();
                    int maxIterationCount = 0;

                    int pass1LoopCount = 0;
                    if (!pass2 && loopCount <= 0)
                        pass1LoopCount = int.MaxValue;

                    var failedTests = new List<TestInfo>();
                    for (int pass1Count = 0; pass1Count <= pass1LoopCount; ++pass1Count)
                    {
                        if (pass1Count > 0)
                            runTests.Log("# Pass 1 sweep {0}: every test again, for an independent measurement.\r\n", pass1Count + 1);

                        for (int testNumber = 0; testNumber < testList.Count; testNumber++)
                        {
                            var test = testList[testNumber];
                            bool failed = false;

                            if (test.IsPerfTest)
                            {
                                // These are generally too lengthy to run multiple times, so not a good fit for pass 1
                                continue;
                            }

                            if (RunOnceTestNames.Contains(test.TestMethod.Name))
                            {
                                // Not leak checks, but the antivirus check still wants to be the first thing a run does
                                if (pass1Count == 0 && !runTests.Run(test, 1, testNumber, dmpDir, false))
                                    failedTests.Add(test);
                                continue;
                            }

                            // Run test repeatedly until we can confidently assess the leak status.
                            var numLeakCheckIterations = GetLeakCheckIterations(test);
                            var runTestForever = false;
                            var hangIteration = -1;
                            var listValues = new List<LeakTracking>();
                            LeakTracking? minDeltas = null;
                            int? passedIndex = null;
                            int iterationCount = 0;
                            string leakMessage = null;
                            var leakHanger = new LeakHanger();  // In case of a leak, this object will hang until freed by a debugger
                            for (int i = 0; i < numLeakCheckIterations || runTestForever; i++, iterationCount++)
                            {
                                // Run the test in the next language.
                                runTests.Language = new CultureInfo(allLanguages[i % allLanguages.Length]);
                                if (!runTests.Run(test, 1, testNumber, dmpDir, hangIteration >= 0 && (i - hangIteration) % 100 == 0))
                                {
                                    failed = true;
                                    failedTests.Add(test);
                                    break;
                                }

                                // Run linear regression on memory size samples.
                                listValues.Add(new LeakTracking(runTests));
                                if (listValues.Count <= LeakTrailingDeltas)
                                    continue;

                                if (!runTestForever)
                                {
                                    // Stop accumulating points if all leak minimal values are below the threshold values.
                                    var lastDeltas = LeakTracking.MeanDeltas(listValues);
                                    minDeltas = minDeltas.HasValue ? minDeltas.Value.Min(lastDeltas) : lastDeltas;
                                    if (minDeltas.Value.BelowThresholds(LeakThresholds, test.TestMethod.Name))
                                    {
                                        passedIndex = passedIndex ?? i;

                                        if (!IsFixedLeakIterations && !leakHanger.IsTestMode)
                                            break;
                                    }

                                    // Report leak message at LeakCheckIterations, not the expanded count from GetLeakCheckIterations(test)
                                    if (leakHanger.IsTestMode ||
                                        GetLeakCheckReportEarly(test) && iterationCount + 1 == Math.Min(numLeakCheckIterations, LeakCheckIterations))
                                    {
                                        leakMessage = minDeltas.Value.GetLeakMessage(LeakThresholds, test.TestMethod.Name);
                                        if (leakMessage != null)
                                        {
                                            runTests.Log(leakMessage);
                                            // runTests.Log("# Entering infinite loop.");
                                            // leakHanger.Wait();

                                            if (!teamcityTestDecoration)
                                                runTestForever = true; // Once we break out of the loop, just keep running this test
                                            hangIteration = i;
                                            RunTests.MemoryManagement.HeapDiagnostics = true;
                                        }
                                    }
                                }

                                // Remove the oldest point unless this is the last iteration
                                // So that the report below will be based on the set that just
                                // failed the leak check
                                if (!passedIndex.HasValue || i < LeakCheckIterations - 1)
                                {
                                    listValues.RemoveAt(0);
                                }
                            }

                            if (failed)
                                continue;

                            if (!GetLeakCheckReportEarly(test))
                            {
                                leakMessage = minDeltas.Value.GetLeakMessage(LeakThresholds, test.TestMethod.Name);
                                if (leakMessage != null)
                                    runTests.Log(leakMessage);
                            }

                            if (leakMessage != null)
                                removeList.Add(test);
                            runTests.Log(minDeltas.Value.GetLogMessage(test.TestMethod.Name, iterationCount + 1));

                            maxDeltas = maxDeltas.Max(minDeltas.Value);
                            maxIterationCount = Math.Max(maxIterationCount, iterationCount);
                        }

                        // A failure can leak badly, so give up on a failed test for the following sweeps (a leak is
                        // kept for its independent measurement). Leaked and failed tests are both dropped from pass 2.
                        // NB the phrase "# Pass 1 sweep 1 complete" is how SkylineNightly tells a leak checking run
                        // that got through every test from one that did not - so don't mess with this.
                        foreach (var failedTest in failedTests)
                            testList.Remove(failedTest);
                        removeList.AddRange(failedTests);
                        failedTests.Clear();
                        runTests.Log("# Pass 1 sweep {0} complete.\r\n", pass1Count + 1);
                    }

                    runTests.Log(maxDeltas.GetLogMessage("MaximumLeaks", maxIterationCount));
                    foreach (var removeTest in removeList)
                        testList.Remove(removeTest);
                    removeList.Clear();
                }

                if (qualityMode)
                    languages = qualityLanguages;

                // Run all test passes.
                int pass = 2; // at this point we always start at pass 2 (pass0 and pass1 will have run already, optionally)
                int passEnd = pass + (int)loopCount;
                if (loopCount <= 0)
                {
                    passEnd = int.MaxValue;
                }

                if (!pass2)
                    return runTests.FailureCount == 0;

                if (pass < passEnd && testList.Count > 0 && !clientMode)
                {
                    runTests.Log("\r\n");
                    runTests.Log("# Pass 2+: Run tests in each selected language.\r\n");
                }

                int perfPass = pass; // For nightly tests, we'll run perf tests just once per language, and only in one language (dynamically chosen for coverage) if english and french (along with any others) are both enabled
                bool needsPerfTestPass2Warning = asNightly && testList.Any(t => t.IsPerfTest); // No perf tests, no warning
                var perfTestsOneLanguageOnly = !perfFirst && asNightly && perftests && languages.Any(l => l.StartsWith("en")) && languages.Any(l => l.StartsWith("fr"));

                // A nightly perf run (perffirst=on) keeps the perf tests apart from the suite: pass 2 is the perf
                // tests once in the rotating language and then the suite once in every language, tutorials and
                // functional tests first. Each later pass is the perf tests in the next language, so a fast machine
                // gains perf languages and a slow one loses them, never the suite. Once every language has had its
                // perf pass, the remaining passes cycle the suite.
                var perfTests = new List<TestInfo>();
                var runOnceTests = new List<TestInfo>(); // The antivirus check, which wants to be the first thing a run does
                int perfLanguageStart = GetPerfTestLanguageIndex(); // Once: a pass may start after midnight
                if (perfFirst)
                {
                    perfTests = testList.Where(t => t.IsPerfTest).ToList();
                    runOnceTests = testList.Where(t => RunOnceTestNames.Contains(t.TestMethod.Name)).ToList();
                    testList = OrderForPerfNight(testList.Where(t => !t.IsPerfTest && !runOnceTests.Contains(t)));
                    // NB the phrase "# Perf tests" in a log is a key for SkylineNightly to post to a different URL - so don't mess with this.
                    runTests.Log("# Perf tests first, once in one language, then all tests once in each selected language, then perf tests in each further language until stopped.\r\n");
                }

                // Runs each of the tests once (or repeat times) in each of the languages, as part of the current pass,
                // numbering them on from the tests already run in the pass. Returns false when the run is to stop entirely.
                int passTestNumber = 0;
                bool RunTestsInLanguages(IList<TestInfo> tests, string[] testLanguages)
                {
                    var testPass = randomOrder ? tests.RandomOrder().ToList() : tests;
                    foreach (var test in testPass)
                    {
                        // Perf Tests are generally too lengthy to run multiple times (but non-english format check is useful, so rotate through on a per-day basis - including "tr")
                        var languagesThisTest = (test.IsPerfTest && perfTestsOneLanguageOnly) ? new[] { allLanguages[perfLanguageStart] } : testLanguages;
                        if (perfTestsOneLanguageOnly && needsPerfTestPass2Warning)
                        {
                            // NB the phrase "# Perf tests" in a log is a key for SkylineNightly to post to a different URL - so don't mess with this.
                            runTests.Log("# Perf tests will be run only once, and only in one language, dynamically chosen (by day and machine) for coverage.  To run perf tests in specific languages, enable all but English.\r\n");
                            needsPerfTestPass2Warning = false;
                        }

                        // Run once (or repeat times) for each language.
                        for (int i = 0; i < languagesThisTest.Length; i++)
                        {
                            runTests.Language = new CultureInfo(languagesThisTest[i]);
                            var stopWatch = new Stopwatch();
                            stopWatch.Start(); // Limit the repeats in case of very long tests
                            for (int repeatCounter = 1; repeatCounter <= repeat; repeatCounter++)
                            {
                                if (!perfFirst && asNightly && test.IsPerfTest && ((pass > perfPass) || (repeatCounter > 1)))
                                {
                                    // Perf Tests are generally too lengthy to run multiple times (but per-language check is useful)
                                    if (needsPerfTestPass2Warning)
                                    {
                                        // NB the phrase "# Perf tests" in a log is a key for SkylineNightly to post to a different URL - so don't mess with this.
                                        runTests.Log("# Perf tests will be run only once per language.\r\n");
                                        needsPerfTestPass2Warning = false;
                                    }
                                    break;
                                }
                                if (!runTests.Run(test, pass, passTestNumber, dmpDir, false) || // Test failed, don't rerun
                                    RunOnceTestNames.Contains(test.TestMethod.Name)) // No point in running certain tests more than once
                                {
                                    removeList.Add(test);
                                    i = languagesThisTest.Length - 1;   // Don't run other languages.
                                    break;
                                }
                                if (runTests.ProfilingComplete) // All configured snapshots taken
                                {
                                    runTests.Log("# Profiling complete - stopping test run.\r\n");
                                    return false;
                                }
                                if (maxSecondsPerTest > 0)
                                {
                                    var maxSecondsPerTestPerLanguage = maxSecondsPerTest / languagesThisTest.Length; // We'd like no more than 5 minutes per test across all languages when doing stess tests
                                    if (stopWatch.Elapsed.TotalSeconds > maxSecondsPerTestPerLanguage && repeatCounter <= repeat - 1)
                                    {
                                        runTests.Log("# Breaking repeat test at count {0} of requested {1} (at {2} minutes), to allow other tests and languages to run.\r\n", repeatCounter, repeat, stopWatch.Elapsed.TotalMinutes);
                                        break;
                                    }
                                }
                            }
                            if (profiling)
                                break;
                        }
                        passTestNumber++;
                    }
                    return true;
                }

                for (; pass < passEnd; pass++)
                {
                    if (testList.Count == 0 && perfTests.Count == 0)
                        break;

                    passTestNumber = 0;
                    bool continueRun = true;
                    if (perfFirst)
                    {
                        // One perf language per pass, starting with the rotating language
                        int perfLanguageOffset = pass - perfPass;
                        bool perfLanguagesDone = perfLanguageOffset >= allLanguages.Length;
                        if (pass == perfPass)
                            continueRun = RunTestsInLanguages(runOnceTests, new[] { languages[0] });
                        if (continueRun && !perfLanguagesDone)
                            continueRun = RunTestsInLanguages(perfTests, new[] { allLanguages[(perfLanguageStart + perfLanguageOffset) % allLanguages.Length] });
                        // The suite runs once, after the first perf language, and cycles only once the perf languages are exhausted
                        if (continueRun && (pass == perfPass || perfLanguagesDone))
                            continueRun = RunTestsInLanguages(testList, languages);
                    }
                    else
                    {
                        continueRun = RunTestsInLanguages(testList, languages);
                    }

                    foreach (var removeTest in removeList)
                    {
                        testList.Remove(removeTest);
                        perfTests.Remove(removeTest);
                    }
                    removeList.Clear();

                    if (!continueRun)
                        break;
                }
            }

            Console.WriteLine($"Tests finished in {timer.Elapsed} ({timer.Elapsed.TotalSeconds}s)");
            return runTests.FailureCount == 0;
        }

        /// <summary>
        /// The index into allLanguages of the first perf test language of a nightly run, rotating by day so
        /// that every language gets covered over a week, and by machine so that machines running perf tests
        /// on the same night cover different languages instead of all choosing the same one. Later perf
        /// passes walk the languages in order from there.
        /// </summary>
        private static int GetPerfTestLanguageIndex()
        {
            return (DateTime.Now.DayOfYear + GetMachineLanguageOffset()) % allLanguages.Length;
        }

        private static int GetMachineLanguageOffset()
        {
            // Not string.GetHashCode, which is randomized per process on newer runtimes
            int hash = 0;
            foreach (char c in Environment.MachineName)
                hash = unchecked(hash * 31 + c);
            return (hash & int.MaxValue) % allLanguages.Length;
        }

        /// <summary>
        /// Suite order for a nightly perf run: tutorials, then functional tests, then the unit test
        /// projects, each alphabetical. The stop time usually lands inside the suite on a slower machine,
        /// so the projects most likely to catch a regression go first.
        /// </summary>
        private static List<TestInfo> OrderForPerfNight(IEnumerable<TestInfo> tests)
        {
            return tests.OrderBy(GetPerfNightProjectOrder).ThenBy(t => t.TestMethod.Name).ToList();
        }

        private static int GetPerfNightProjectOrder(TestInfo test)
        {
            var assemblyName = test.TestClassType.Assembly.GetName().Name;
            if (Equals(assemblyName, "TestTutorial"))
                return 0;
            if (Equals(assemblyName, "TestFunctional"))
                return 1;
            return 2;
        }

        //
        // Check for local ban on certain tests in nightly runs
        //
        private static void HandleNightlyTestExclusions(List<TestInfo> testList, List<TestInfo> unfilteredTestList, StreamWriter log, bool asNightly)
        {
            if (asNightly)
            {
                const string EnvVarSkylineNightlyTestExclusions = "SKYLINE_NIGHTLY_TEST_EXCLUSIONS";
                var localNightlyBans = new HashSet<string>();
                var exclusions = (Environment.GetEnvironmentVariable(EnvVarSkylineNightlyTestExclusions) ?? string.Empty);
                foreach (var bannedPatterns in exclusions.Split(','))
                {
                    if (string.IsNullOrEmpty(bannedPatterns))
                    {
                        continue;
                    }
                    var pattern = new Regex(bannedPatterns.Trim());
                    foreach (var t in testList)
                    {
                        if (pattern.Match(t.TestMethod.Name).Success)
                        {
                            localNightlyBans.Add(t.TestMethod.Name);
                        }
                    }
                    foreach (var t in unfilteredTestList)
                    {
                        if (pattern.Match(t.TestMethod.Name).Success)
                        {
                            localNightlyBans.Add(t.TestMethod.Name);
                        }
                    }
                }

                testList.RemoveAll(t => localNightlyBans.Any(lb => Equals(lb, t.TestMethod.Name)));
                unfilteredTestList.RemoveAll(t => localNightlyBans.Any(lb => Equals(lb, t.TestMethod.Name)));

                if (localNightlyBans.Any())
                {
                    RunTests.Log(log, $"# Local environment variable ${EnvVarSkylineNightlyTestExclusions} is set as \"{exclusions}\", skipping these tests:\n");
                    foreach (var banned in localNightlyBans)
                    {
                        RunTests.Log(log, $"# {banned}\n");
                    }
                }
            }
        }

        /// <summary>
        /// A class that hangs indefinitely waiting for a debugger to be attached to
        /// end the wait by setting the _endWait value to true. Some complexity needed
        /// to be added to the Wait() function in order to keep the compiler from
        /// simply optimizing it away.
        /// </summary>
        private class LeakHanger
        {
            // ReSharper disable NotAccessedField.Local
            private bool _endWait;
            private long _iterationCount;
            private DateTime _startTime;
            // ReSharper restore NotAccessedField.Local

            public bool IsTestMode
            {
                get { return false; }
            }

            public bool EndWait
            {
                get { return _endWait; }
                set { _endWait = value; }
            }

            public void Wait()
            {
                _startTime = DateTime.Now;

                // Loop forever so someone can attach a debugger
                while (!EndWait)
                {
                    Thread.Sleep(5000);
                    _iterationCount++;
                }

                RunTests.MemoryManagement.HeapDiagnostics = true;
            }
        }

        // Load list of tests to be run into TestList.
        private static List<TestInfo> LoadTestList(CommandLineArgs commandLineArgs)
        {
            List<string> testNames;
            var testList = new List<TestInfo>();

            // Clear forms/tests cache if desired.
            var formArg = commandLineArgs.ArgAsString("form");

            // Load lists of tests to run.
            if (string.IsNullOrEmpty(formArg))
                testNames = LoadList(commandLineArgs.ArgAsString("test"));

            // Find which tests best cover the desired forms.
            else
            {
                var formLookup = new FormLookup();
                List<string> uncoveredForms;
                testNames = formLookup.FindTests(LoadList(formArg), out uncoveredForms);
                if (uncoveredForms.Count > 0)
                {
                    MessageBox.Show("No tests found to show these Forms: " + string.Join(", ", uncoveredForms), "Warning");
                    return testList;
                }
            }

            // Maintain order in list of explicitly specified tests
            var testDict = new Dictionary<string, int>();
            for (int i = 0; i < testNames.Count; i++)
            {
                if (testDict.ContainsKey(testNames[i]))
                {
                    MessageBox.Show("Duplicate test name: " + testNames[i]);
                    throw new ArgumentException("Duplicate test name: " + testNames[i]);
                }
                testDict.Add(testNames[i], i);
            }

            // Use List<TestInfo> per slot to support class names (which may have multiple tests)
            var testArray = new List<TestInfo>[testNames.Count];
            for (int i = 0; i < testNames.Count; i++)
                testArray[i] = new List<TestInfo>();

            var skipList = LoadList(commandLineArgs.ArgAsString("skip"));

            // Find tests in the test dlls.
            foreach (var testDll in TEST_DLLS)
            {
                foreach (var testInfo in RunTests.GetTestInfos(testDll))
                {
                    var testName = testInfo.TestClassType.Name + "." + testInfo.TestMethod.Name;
                    if (testNames.Count == 0 || testNames.Contains(testName) ||
                        testNames.Contains(testInfo.TestMethod.Name) ||
                        testNames.Contains(testInfo.TestClassType.Name))
                    {
                        if (!skipList.Contains(testName) && !skipList.Contains(testInfo.TestMethod.Name))
                        {
                            if (testNames.Count == 0)
                                testList.Add(testInfo);
                            else
                            {
                                // Lookup in priority order: full name, method name, class name
                                string lookup = testNames.Contains(testName) ? testName :
                                    testNames.Contains(testInfo.TestMethod.Name) ? testInfo.TestMethod.Name :
                                    testInfo.TestClassType.Name;
                                testArray[testDict[lookup]].Add(testInfo);
                            }
                        }
                    }
                }
            }
            if (testNames.Count > 0)
                testList.AddRange(testArray.SelectMany(list => list));

            // Sort tests alphabetically, but run perf tests last for best coverage in a fixed amount of time.
            // However, if tests were explicitly specified (via file or command line), preserve that order.
            if (testNames.Count == 0)
            {
                return testList.OrderBy(e => e.IsPerfTest).ThenBy(e => e.TestMethod.Name).ToList();
            }
            else
            {
                // User explicitly specified test order - preserve it exactly
                return testList;
            }
        }

        private static List<TestInfo> GetTestList(IEnumerable<string> dlls)
        {
            var testList = new List<TestInfo>();

            // Find tests in the test dlls.
            foreach (var testDll in dlls)
            {
                testList.AddRange(RunTests.GetTestInfos(testDll));
            }

            // Sort tests alphabetically.
            testList.Sort((x, y) => String.CompareOrdinal(x.TestMethod.Name, y.TestMethod.Name));

            return testList;
        }

        // Load a list of tests specified on the command line as a comma-separated list.  Any name prefixed with '@'
        // is a file containing test names separated by white space or new lines, with '#' indicating a comment.
        private static List<string> LoadList(string testList)
        {
            var inputList = testList.Split(',');
            var outputList = new List<string>();
            var allTests = GetTestList(TEST_DLLS);

            // Check for empty list.
            if (inputList.Length == 1 && inputList[0] == "")
            {
                return outputList;
            }

            foreach (var name in inputList)
            {
                if (name.StartsWith("@"))
                {
                    var file = name.Substring(1);
                    var lines = File.ReadAllLines(file);
                    foreach (var line in lines)
                    {
                        // remove comments
                        var lineParts = line.Split('#');
                        if (lineParts.Length > 0 && lineParts[0] != "")
                        {
                            // split multiple test names in one line
                            outputList.AddRange(lineParts[0].Trim().Split(' ', '\t'));
                        }
                    }
                }
                else if (name.StartsWith("~"))
                {
                    // e.g. ~.*Waters.*
                    var testRegex = new Regex(name.Substring(1));
                    foreach (var testInfo in allTests)
                    {
                        var testName = testInfo.TestClassType.Name + "." + testInfo.TestMethod.Name;
                        if (testRegex.IsMatch(testName))
                            outputList.Add(testName);
                    }
                }
                else if (name.EndsWith(".dll", StringComparison.CurrentCultureIgnoreCase))
                {
                    foreach (var testInfo in RunTests.GetTestInfos(name))
                        outputList.Add(testInfo.TestClassType.Name + "." + testInfo.TestMethod.Name);
                }
                else
                {
                    outputList.Add(name);
                }
            }

            return outputList;
        }

        private class DebuggerListener : IDisposable
        {
            private readonly RunTests _runTests;
            private readonly AutoResetEvent _doneSignal;
            private readonly BackgroundWorker _bw;
            private static bool _debuggerAttached;

            public DebuggerListener(RunTests runTests)
            {
                _runTests = runTests;
                _doneSignal = new AutoResetEvent(false);
                _bw = new BackgroundWorker {WorkerSupportsCancellation = true};
                _bw.DoWork += ListenForDebugger;
                _bw.RunWorkerAsync(runTests);
            }

            private void ListenForDebugger(object sender, DoWorkEventArgs e)
            {
                while (!_debuggerAttached && !_bw.CancellationPending)
                {
                    if (Debugger.IsAttached)
                    {
                        _debuggerAttached = true;
                        _runTests.Log("\r\n#!!!!! DEBUGGING STARTED !!!!!\r\n");
                    }
                    Thread.Sleep(100);
                }
                _doneSignal.Set();
            }

            public void Dispose()
            {
                _bw.CancelAsync();
                _doneSignal.WaitOne();
            }
        }

        private class LeakingTest
        {
            public string TestName;
            public double LeakSize;
        }

        // Generate a summary report of errors and memory leaks from a log file.
        private static void Report(string logFile)
        {
            var logLines = File.ReadAllLines(logFile);

            var errorList = new List<string>();
            var leakList = new List<LeakingTest>();
            var handleLeakList = new List<LeakingTest>();
            var crtLeakList = new List<LeakingTest>();

            string error = null;
            foreach (var line in logLines)
            {
                if (error != null)
                {
                    if (line == "!!!")
                    {
                        errorList.Add(error);
                        error = null;
                    }
                    else
                    {
                        error += "# " + line + "\n";
                    }
                    continue;
                }

                var parts = Regex.Replace(line, @"\s+", " ").Trim().Split(' ');

                // Is it an error line?
                if (parts[0] == "!!!")
                {
                    var test = parts[1];
                    var failureType = parts[2];

                    if (failureType == "LEAKED")
                    {
                        var leakSize = double.Parse(parts[3]);
                        leakList.Add(new LeakingTest { TestName = test, LeakSize = leakSize });
                        continue;
                    }
                    else if (failureType == "HANDLE-LEAKED")
                    {
                        var leakSize = double.Parse(parts[3]);
                        handleLeakList.Add(new LeakingTest { TestName = test, LeakSize = leakSize });
                        continue;
                    }
                    else if (failureType == "CRT-LEAKED")
                    {
                        var leakSize = long.Parse(parts[3]);
                        crtLeakList.Add(new LeakingTest { TestName = test, LeakSize = leakSize });
                        continue;
                    }

                    error = "# " + test + " FAILED:\n";
                }
            }

            // Print list of errors sorted in descending order of frequency.
            Console.WriteLine();
            if (errorList.Count == 0)
                Console.WriteLine("# No failures.\n");
            foreach (var failure in errorList)
                Console.WriteLine(failure);

            if (leakList.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine("# Leaking tests (bytes leaked per run):");
                ReportLeaks(leakList);
            }

            if (handleLeakList.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine("# Leaking handles tests (handles per run):");
                ReportLeaks(handleLeakList);
            }

            if (crtLeakList.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine("# Tests leaking unmanaged memory:");
                ReportLeaks(crtLeakList);
            }
        }

        private static void ReportLeaks(IEnumerable<LeakingTest> leakList)
        {
            foreach (var leakTest in leakList.OrderByDescending(test => test.LeakSize))
            {
                Console.WriteLine("#    {0,-36} {1,10:0.#}",
                    leakTest.TestName.Substring(0, Math.Min(36, leakTest.TestName.Length)),
                    leakTest.LeakSize);
            }
        }

        // Display help documentation.
        private static void Help()
        {
            Console.WriteLine(@"
TestRunner with no parameters runs all Skyline unit tests (marked [TestMethod])
in random order until the process is killed.  It produces a log file (TestRunner.log)
in the current directory.  You can get a summary of errors and memory leaks by running
""TestRunner report"".

Here is a list of recognized arguments:

    test=[test1,test2,...]          Run one or more tests by name (separated by ',').
                                    Test names can be just the method name, the class name
                                    (to run all tests in that class), or the method name
                                    prefixed by the class name and a period (such as
                                    IrtTest.IrtFunctionalTest).  Tests must belong
                                    to a class marked [TestClass], although the method does
                                    not need to be marked [TestMethod] to be included in a
                                    test run.  A name prefixed by '@' (such as ""@fail.txt"")
                                    refers to a text file containing test names separated by
                                    white space or new lines.  These files can also include
                                    single-line comments starting with a '#' character.

    skip=[test1,test2,...]          Skip the tests specified by name, using the same scheme
                                    as the test option described above.  You can specify
                                    tests by name or by file (prefixed by the '@' character).

    filter=[a-b,c-d,...]            Once the list of tests has been generated using the test
                                    and/or skip options, filter allows ranges of tests to be
                                    run.  This can be useful in narrowing down a problem that
                                    occurred somewhere in a large test set.  For example,
                                    filter=1-10 will run the first 10 tests in the alphabetized
                                    list. Multiple ranges are allowed, such as 
                                    filter=3-7,9,13-19.

    loop=[n]                        Run the tests ""n"" times, where n is a non-negative
                                    integer.  A value of 0 will run the tests forever
                                    (or until the process is killed).  That is the default
                                    setting if the loop argument is not specified.

    repeat=[n]                      Repeat each test ""n"" times, where n is a positive integer.
                                    This can help diagnose consistent memory leaks, in contrast
                                    with a leak that occurs only the first time a test is run.

    maxsecondspertest=[n]           Used in conjunction with the repeat value, this limits the
                                    amount of time a repeated test will take to no more than ""n"" 
                                    seconds, where  n is an integer greater than 0.  If this time 
                                    is exceeded, the test will not be repeated further.

    random=[on|off]                 Run the tests in random order (random=on, the default)
                                    or alphabetic order (random=off).  Each test is selected
                                    exactly once per loop, regardless of the order.
                                    
    offscreen=[on|off]              Set offscreen=on (the default) to keep Skyline windows
                                    from flashing on the desktop during a test run.

    dpiaware=[on|off]               Set dpiaware=on to run system-DPI-aware, as shipping
                                    Skyline does, so that tutorial screenshots are taken at
                                    the display scale. The default (off) keeps the test run
                                    at 96 DPI, which tutorial screenshots normally require.

    language=[language1,language2,...]  Choose a random language from this list before executing
                                    each test.  Default value is ""en-US,fr-FR"".  You can
                                    specify just one language if you want all tests to run
                                    in that language.

    demo=[on|off]                   Set demo=on to pause slightly at PauseForScreenshot() calls
                                    maximize the main window and show all-chromatograms graph
                                    in lower-right corner

    multi=[n]                       Multiply timeouts in unit tests by a factor of ""n"".
                                    This is necessary when running multiple instances of 
                                    TestRunner simultaneously.

    log=[file]                      Writes log information to the specified file.  The
                                    default log file is TestRunner.log in the current
                                    directory.

    report=[file]                   Displays a summary of the errors and memory leaks
                                    recorded in the log file produced during a prior
                                    run of TestRunner.  If you don't specify a file,
                                    it will use TestRunner.log in the current directory.
                                    The report is formatted so it can be used as an input
                                    file for the ""test"" or ""skip"" options in a subsequent
                                    run.

    retrydatadownloads=[on|off]     Set retrydatadownloads=on to enable retry of data downloads
                                    on test failures, with the idea that the failure might be due
                                    to stale data sets.

    originalurls=[on|off]           Set originalurls=on to use direct links to download-on-the-fly
                                    dependencies like Crux and MSFragger. Otherwise a cached
                                    location on AWS S3 will be used.

    profile=[on|off]                Set profile=on to enable memory profiling mode.
                                    TestRunner will pause for 10 seconds after the first
                                    test is run to allow you to take a memory snapshot.
                                    After the test run it will sleep instead of terminating
                                    to allow you to take a final memory snapshot.

    perftests=[on|off]              Set perftests=on to include the TestPerf tests (large data
                                    sets, long running), which are otherwise removed from the list.

    perffirst=[on|off]              Nightly perf run order, used with perftests=on and loop=0:
                                    the perf tests once in one language (rotating by day and by
                                    machine), then the other tests once in each language, tutorials
                                    and functional tests first, then the perf tests again in each
                                    further language until the run is stopped.

    vendors=[on|off]                If vendors=on, Skyline's tests will use vendor readers to
                                    read data files.  If vendors=off, tests will read data using
                                    the mzML format.  This is useful to isolate memory leaks or
                                    other problems that might occur in the vendor readers.

    clipboardcheck                  When this argument is specified, TestRunner runs
                                    each test once, and makes sure that it did not use
                                    the system clipboard.  If a test uses the clipboard,
                                    stress testing might be compromised on a computer
                                    which is running other processes simultaneously.

    parallelmode=[off|server]       When set to server, TestRunner will launch Docker workers
                                    to run the configured tests in parallel. Docker Desktop
                                    must be installed and containers must be enabled in the
                                    operating system. Ask Matt for the Getting Started guide.

    workercount=[n]                 The number of parallel workers to run. One of the workers
                                    will be on the host, so only workercount - 1 Docker
                                    containers will be launched.

    workerport=[n]                  The port the parallel server will listen for worker connections
                                    on. If unset, a random port will be used.

    keepworkerlogs=[on|off]         Set keepworkerlogs=on to persist individual logs from each 
                                    Docker worker. Useful for debugging issues related to running
                                    tests inside a container.
");
        }

        private static void ThreadExceptionEventHandler(Object sender, ThreadExceptionEventArgs e)
        {
            Console.WriteLine("Report from TestRunner.Program.ThreadExceptionEventHandler:");
            Console.WriteLine(e.Exception.Message);
            if (string.IsNullOrEmpty(e.Exception.StackTrace))
                Console.WriteLine("No stacktrace");
            else
                Console.WriteLine(e.Exception.StackTrace);
            if (e.Exception.InnerException != null)
            {
                Console.WriteLine("Inner exception:");
                Console.WriteLine(e.Exception.InnerException.Message);
                if (string.IsNullOrEmpty(e.Exception.InnerException.StackTrace))
                    Console.WriteLine("No stacktrace");
                else
                    Console.WriteLine(e.Exception.InnerException.StackTrace);
            }
            else
            {
                Console.WriteLine("No inner exception.");
            }
            Console.Out.Flush(); // Get this info to TeamCity or SkylineTester ASAP
        }

        public static IEnumerable<TItem> RandomOrder<TItem>(this IList<TItem> list)
        {
            int count = list.Count;
            var indexOrder = new int[count];
            for (int i = 0; i < count; i++)
                indexOrder[i] = i;
            Random r = new Random();
            for (int i = 0; i < count; i++)
            {
                int index = r.Next(count);
                int swap = indexOrder[0];
                indexOrder[0] = indexOrder[index];
                indexOrder[index] = swap;
            }
            foreach (int i in indexOrder)
            {
                yield return list[i];
            }
        }
    }
}

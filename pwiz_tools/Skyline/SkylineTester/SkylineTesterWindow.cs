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
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using Microsoft.Win32.TaskScheduler;
using SkylineTester.Properties;
using TestRunnerLib;
using TestRunnerLib.PInvoke;
using ZedGraph;
using Label = System.Windows.Forms.Label;
using Timer = System.Windows.Forms.Timer;

namespace SkylineTester
{
    public partial class SkylineTesterWindow : Form
    {
        #region Fields

        public const string SummaryLog = "Summary.log";
        public const string SkylineTesterFiles = "SkylineTester Files";

        public const string DocumentationLink =
            "https://skyline.ms/wiki/home/development/page.view?name=SkylineTesterDoc";

        public string Git { get; private set; }
        public string Devenv { get; private set; }
        public string RootDir { get; private set; }
        public string Exe { get; private set; }
        public string ExeDir { get; private set; }
        public string DefaultLogFile { get; private set; }
        public string NightlyLogFile { get; set; }
        public Summary Summary { get; set; }
        public Summary.Run NewNightlyRun { get; set; }
        public int TestsRun { get; set; }
        public string LastTestResult { get; set; }
        public string LastRunName { get; set; }
        public string RunningTestName { get; private set; }
        public int LastTabIndex { get; private set; }
        public int NightlyTabIndex { get; private set; }
        public BuildDirs SelectedBuild { get; private set; }
        public bool ShiftKeyPressed { get; private set; }

        private Button _defaultButton;
        private bool _restart;

        public Button DefaultButton
        {
            get { return _defaultButton; }
            set
            {
                _defaultButton = value;
                if (_runningTab == null)
                    AcceptButton = _defaultButton;
            }
        }

        private readonly Dictionary<string, string> _languageNames = new Dictionary<string, string>
        {
            {"en-US", "English"},
            {"fr-FR", "French"},
            {"tr-TR", "Turkish"},
            {"ja", "Japanese"},
            {"ru", "Russian"},
            {"de", "German"},
            {"es", "Spanish"},
            {"zh-Hans", "Chinese"}   // Was zh-CHS before the branch-wide zh-CHS -> zh-Hans resx rename
        };

        private static readonly string[] TEST_DLLS =
        {
            "Test.dll", "TestData.dll", "TestFunctional.dll", "TestTutorial.dll",
            "CommonTest.dll", "TestConnected.dll", "TestPerf.dll"
        };

        private static readonly string[] FORMS_DLLS = {"TestFunctional.dll", "TestTutorial.dll"};
        private static readonly string[] TUTORIAL_DLLS = {"TestTutorial.dll", "TestPerf.dll"};

        private readonly string _resultsDir;
        private readonly string _openFile;
        private readonly bool _autoRun;

        private Button[] _runButtons;
        private TabBase _runningTab;
        private DateTime _runStartTime;
        private Timer _runTimer;

        private TabForms _tabForms;
        private TabTutorials _tabTutorials;
        private TabTests _tabTests;
        private TabBuild _tabBuild;
        private TabQuality _tabQuality;
        private TabNightly _tabNightly;
        private TabOutput _tabOutput;
        private TabRunStats _tabRunStats;
        private TabBase[] _tabs;

        private int _findPosition;
        private string _findText;
        private Dictionary<string, string> _treeViewStateFromSettings = new Dictionary<string, string>();

        private ZedGraphControl graphMemory;

        private ZedGraphControl nightlyGraphMemory;
        private ZedGraphControl graphMemoryHistory;
        private ZedGraphControl graphFailures;
        private ZedGraphControl graphDuration;
        private ZedGraphControl graphTestsRun;

        #endregion Fields

        #region Create and load window

        public SkylineTesterWindow()
        {
            InitializeComponent();

            // Get placement values before changing anything.
            Point location = Settings.Default.WindowLocation;
            Size size = Settings.Default.WindowSize;
            bool maximize = Settings.Default.WindowMaximized;

            // Restore window placement.
            if (!location.IsEmpty)
            {
                StartPosition = FormStartPosition.Manual;
                Location = location;
            }
            if (!size.IsEmpty)
                Size = size;
            if (maximize)
                WindowState = FormWindowState.Maximized;
        }

        public SkylineTesterWindow(string[] args)
            : this()
        {
            // Check for --autorun flag
            _autoRun = args.Contains("--autorun");
            args = args.Where(a => a != "--autorun").ToArray();

            // Grab some critical config values to avoid some timing issues in the initialization process
            string settings = args.Length > 0 ? File.ReadAllText(args[0]) : Settings.Default.SavedSettings;
            if (!string.IsNullOrEmpty(settings))
            {
                var xml = new XmlDocument();
                xml.LoadXml(settings);
                var elementNightlyRoot = xml.SelectSingleNode("/SkylineTester/nightlyRoot");
                if (elementNightlyRoot != null)
                    nightlyRoot.Text = elementNightlyRoot.InnerText;
                var elementBuildRoot = xml.SelectSingleNode("/SkylineTester/buildRoot");
                if (elementBuildRoot != null)
                    buildRoot.Text = elementBuildRoot.InnerText;
            }

            Exe = Assembly.GetExecutingAssembly().Location;
            ExeDir = Path.GetDirectoryName(Exe);
            // Prefer a directory named exactly "Skyline", falling back to the first "Skyline*" only
            // if there is none above us. The standalone SkylineTester deployment is rooted on a
            // SkylineTester directory and needs that fallback, but in a source tree the same match
            // hits the SkylineTester project folder: on net472 the exe is under Skyline\bin\..., so
            // the walk reached Skyline, while an SDK-style build puts it under
            // Skyline\SkylineTester\bin\..., which stopped a level early and put the run log and
            // test list in the project folder instead of beside the solution.
            RootDir = ExeDir;
            string skylineStarterDir = null;
            while (RootDir != null)
            {
                var dirName = Path.GetFileName(RootDir);
                if (Equals(dirName, "Skyline"))
                    break;
                if (skylineStarterDir == null && dirName.StartsWith("Skyline"))
                    skylineStarterDir = RootDir;
                RootDir = Path.GetDirectoryName(RootDir);
            }
            RootDir = RootDir ?? skylineStarterDir;
            if (RootDir == null)
                throw new ApplicationException("Can't find Skyline or SkylineTester directory");

            _resultsDir = Path.Combine(RootDir, "SkylineTester Results");
            DefaultLogFile = Path.Combine(RootDir, "SkylineTester.log");
            // Deliberately not deleted here. Starting a run rolls it aside, so leaving it means the
            // last run's log survives a restart of this window instead of being thrown away by the
            // act of reopening it to go look at that log.

            testSet.SelectedIndex = 0;

            runMode.SelectedIndex = 0;

            InitLanguages(formsLanguage);
            InitLanguages(tutorialsLanguage);
            EnableButtonSelectFailedTests(false); // No tests run yet

            runSerial.Checked = true; // default to serial; saved settings will override

            if (args.Length > 0)
                _openFile = args[0];
            else if (!string.IsNullOrEmpty(Settings.Default.SavedSettings))
                LoadSettingsFromString(Settings.Default.SavedSettings);
        }

        private void SkylineTesterWindow_Load(object sender, EventArgs e)
        {
            if (!Program.IsRunning)
                return; // design mode

            // Register file/exe/icon associations.
            var checkRegistry = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Classes\SkylineTester\shell\open\command", null, null);
            Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\SkylineTester\shell\open\command", null,
                Assembly.GetExecutingAssembly().Location.Quote() + @" ""%1""");
            Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\.skyt", null, "SkylineTester");
            Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\.skytr", null, "SkylineTester");

            // Refresh shell if association changed.
            if (checkRegistry == null)
                Shell32Test.SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero);

            _runButtons = new[]
            {
                runForms, runTutorials, runTests, runBuild, runQuality, runNightly
            };

            GetBuildPrerequisites();
            FindBuilds();

            commandShell.StopButton = buttonStop;
            commandShell.AddColorPattern("# ", Color.DarkGreen);
            commandShell.AddColorPattern("> ", Color.FromArgb(120, 120, 120));
            commandShell.AddColorPattern("...skipped ", Color.Orange);
            commandShell.AddColorPattern("...failed ", Color.Red);
            commandShell.AddColorPattern("!!!", Color.Red);
            commandShell.AddColorPatternEx("   at ", ":line ", Color.Blue);

            commandShell.ColorLine = line =>
            {
                if (line.StartsWith("...skipped ") ||
                    line.StartsWith("...failed ") ||
                    line.StartsWith("!!! "))
                {
                    _tabOutput.ProcessError(line);
                }
            };

            commandShell.FilterFunc = line =>
            {
                if (line == null)
                    return false;

                if (line.StartsWith("[MLRAW:"))
                    return false;

                // Filter out false error from Waters DLL (it's looking .ind, ultimately finds and uses .idx)
                if (line.StartsWith("Error opening index file") && line.EndsWith(".ind"))
                    return false;

                if (line.StartsWith("#@ "))
                {
                    // Update status.
                    RunUI(() =>
                    {
                        RunningTestName = line.Remove(0, "#@ Running ".Length).TrimEnd('.');
                        statusLabel.Text = line.Substring(3);
                    });
                    return false;
                }

                // Detect TestRunner completion
                if (line.StartsWith("Tests finished in "))
                {
                    RunUI(() =>
                    {
                        // Clear the running test name and reset status
                        RunningTestName = null;
                        statusLabel.Text = "Tests completed";
                    });
                    return true; // Still show this line in output
                }

                if (line.StartsWith("...skipped ") ||
                    line.StartsWith("...failed ") ||
                    line.StartsWith("!!! "))
                {
                    RunUI(() => _tabOutput.ProcessError(line));
                }

                if (NewNightlyRun != null)
                {
                    if (line.StartsWith("!!! "))
                    {
                        var parts = line.Split(' ');
                        if (parts[2] == "LEAKED" || parts[2] == "CRT-LEAKED" || parts[2] == "HANDLE-LEAKED")
                            NewNightlyRun.Leaks++;
                    }
                    else if (line.Length > 6 && line[0] == '[' && line[6] == ']' && line.Contains(" failures, "))
                    {
                        lock (NewNightlyRun)
                        {
                            LastTestResult = line;
                            TestsRun++;
                        }
                    }
                }

                return true;
            };

            if (_openFile != null)
                LoadSettingsFromFile(_openFile);

            TabBase.MainWindow = this;
            _tabForms = new TabForms();
            _tabTutorials = new TabTutorials();
            _tabTests = new TabTests();
            _tabBuild = new TabBuild();
            _tabQuality = new TabQuality();
            _tabNightly = new TabNightly();
            _tabOutput = new TabOutput();
            _tabRunStats = new TabRunStats();

            _tabs = new TabBase[]
            {
                _tabForms,
                _tabTutorials,
                _tabTests,
                _tabBuild,
                _tabQuality,
                _tabNightly,
                _tabOutput,
                _tabRunStats
            };
            NightlyTabIndex = Array.IndexOf(_tabs, _tabNightly);
            // Make sure NightlyExit is checked for IsNightlyRun() which makes testings
            // easier by just making this function return true. The nightly tests usually
            // set this in the .skytr file.
            NightlyExit.Checked = NightlyExit.Checked || IsNightlyRun();

            InitQuality();
            _previousTab = tabs.SelectedIndex;
            _tabs[_previousTab].Enter();
            statusLabel.Text = "";

            StartBackgroundLoadTestSet();
        }

        private void StartBackgroundLoadTestSet()
        {
            var loader = new BackgroundWorker();
            loader.DoWork += BackgroundLoad;
            loader.RunWorkerCompleted += BackgroundLoadCompleted;
            loader.RunWorkerAsync(testSet.SelectedItem?.ToString() ?? "All tests");
        }

        private void BackgroundLoadCompleted(object sender, RunWorkerCompletedEventArgs e)
        {
            if (_autoRun)
                BeginInvoke(Run);
        }

        private void BackgroundLoad(object sender, DoWorkEventArgs e)
        {
            try
            {
                var skylineNode = new TreeNode("Skyline tests");

                lock (_testAssemblySearchPaths)
                    _testAssemblySearchPaths.Clear();
                var anyTestsFound = false;

                // Load all tests from each dll.
                var testSetValue = e.Argument;
                var arrayDllNames = Equals(testSetValue, "All tests") ? TEST_DLLS : TUTORIAL_DLLS;
                foreach (var testDll in arrayDllNames)
                {
                    var tests = GetTestInfos(testDll).OrderBy(test => test.TestMethod.Name).ToArray();
                    anyTestsFound |= tests.Length > 0;

                    // Add tests to test tree view.
                    var dllName = testDll.Replace(".dll", "");
                    var childNodes = new List<TreeNode>(tests.Length);
                    foreach (var test in tests)
                    {
                        switch (testSetValue)
                        {
                            case "Tutorial tests":
                                if (!test.TestMethod.Name.EndsWith("Tutorial"))
                                    continue;
                                break;
                            case "Audit log tests":
                            {
                                if (!test.IsAuditLogTest)
                                    continue;
                                break;
                            }
                        }

                        childNodes.Add(new TreeNode(test.TestMethod.Name));
                    }
                    skylineNode.Nodes.Add(new TreeNode(dllName, childNodes.ToArray()));
                }

                bool tutorialsLoaded = false;

                RunUI(() =>
                {
                    if (!Equals(testSet.SelectedItem, testSetValue))
                        return;

                    testsTree.Nodes.Clear();
                    testsTree.Nodes.Add(skylineNode);
                    skylineNode.Expand();

                    // An empty tree used to look like a build with no tests in it. Say which
                    // directories were looked in, because the answer is nearly always that the
                    // solution has not been built into the configuration this program expects.
                    if (!anyTestsFound)
                        ReportNoTestAssembliesFound();

                    // Restore checked tests from file after tree is populated
                    RestoreCheckedTestsFromFile();

                    tutorialsLoaded = tutorialsTree.Nodes.Count > 0;

//                    var focusNode = new TreeNode("Focus tests");
//                    focusNode.Nodes.Add(new TreeNode("Mzml speed", new []{new TreeNode("x")}));
//                    focusNode.Nodes.Add(new TreeNode("Gene name", new []{new TreeNode("y")}));
//                    testsTree.Nodes.Add(focusNode);
//                    focusNode.Expand();
                });

                if (tutorialsLoaded)
                    return;

                var tutorialTests = new List<string>();
                foreach (var tutorialDll in TUTORIAL_DLLS)
                    tutorialTests.AddRange(GetTestInfos(tutorialDll, "NoLocalizationAttribute", "Tutorial").Select(t => t.TestMethod.Name));
                foreach (var test in tutorialTests.ToArray())
                {
                    // Remove any tutorial tests we've hacked for extra testing (extending test name not to end with Tutorial) - not of interest to localizers
                    if (!test.EndsWith("Tutorial"))
                        tutorialTests.Remove(test);
                }
                var tutorialNodes = new TreeNode[tutorialTests.Count];
                tutorialTests = tutorialTests.OrderBy(test => test).ToList();
                RunUI(() =>
                {
                    for (int i = 0; i < tutorialNodes.Length; i++)
                    {
                        tutorialNodes[i] = new TreeNode(tutorialTests[i]);
                    }
                    tutorialsTree.Nodes.Clear();
                    tutorialsTree.Nodes.Add(new TreeNode("Tutorial tests", tutorialNodes));
                    tutorialsTree.ExpandAll();
                    // More common to choose just one tutorial to run on the tutorials tab
                    // tutorialsTree.Nodes[0].Checked = true;
                    // TabTests.CheckAllChildNodes(tutorialsTree.Nodes[0], true);

                    // Restore checked tutorials from settings after tree is populated
                    if (_treeViewStateFromSettings.TryGetValue(tutorialsTree.Name, out var tutorialNames) &&
                        !string.IsNullOrEmpty(tutorialNames))
                    {
                        CheckNodes(tutorialsTree, tutorialNames.Split(','));
                        UpdateAllParentNodeCheckStates(tutorialsTree);
                    }

                    // Add forms to forms tree view.
                    _tabForms.CreateFormsGrid();
                });
            }
            catch (Exception ex)
            {
                // A .skytr auto-run starts just below, so a modal here blocks the whole pass
                // before it begins, with nobody to dismiss it.
                ReportOrShow(ex.Message);
            }

            if (_openFile != null && Path.GetExtension(_openFile) == ".skytr")
            {
                RunUI(Run);
            }
        }

        /// <summary>
        /// Restore checked tests from "SkylineTester test list.txt" file on startup.
        /// This enables bidirectional sync between SkylineTester UI and LLM test execution.
        /// </summary>
        private void RestoreCheckedTestsFromFile()
        {
            var testListPath = Path.Combine(RootDir, "SkylineTester test list.txt");

            if (!File.Exists(testListPath))
                return; // No file to restore from

            try
            {
                // Read test names from file (skip comments and blank lines)
                var testNames = File.ReadAllLines(testListPath)
                    .Select(line => line.Trim())
                    .Where(line => !string.IsNullOrEmpty(line))
                    .Where(line => !line.StartsWith("#"))
                    .ToHashSet();

                if (testNames.Count == 0)
                    return; // Empty file, nothing to restore

                // Check tests in the tree that match the file
                CheckNodes(testsTree, testNames);

                // Update parent nodes to show tri-state (gray = partial selection)
                UpdateAllParentNodeCheckStates(testsTree);
            }
            catch (Exception)
            {
                // If we can't read or parse the file, just skip auto-restore
                // Don't crash the application on startup for this feature
            }
        }

        public static bool Implements(Type type, string interfaceName)
        {
            return type.GetInterfaces().Any(t => t.Name == interfaceName);
        }

        /// <summary>
        /// Every directory <see cref="FindTestAssembly"/> looked in without finding a test
        /// assembly, so an empty tree can say where it looked instead of just coming up empty.
        /// </summary>
        private readonly List<string> _testAssemblySearchPaths = new List<string>();

        /// <summary>
        /// Locates a test assembly to list tests from, preferring the per-project BUILD OUTPUT.
        /// <para>That is the directory the stager copies FROM, so it is what a run will actually
        /// execute, and listing from it means a test just added and built appears immediately.
        /// Listing from the staged directory instead can only ever be as fresh as the last run: a
        /// developer adding a test would not see it until some unrelated test was run to trigger
        /// staging, and after a clean build nothing is staged at all, which is what shows the
        /// project names with no tests under them.</para>
        /// </summary>
        private string FindTestAssembly(string testDll)
        {
#if NET472
            // One bin holds this program and the tests alike, so there is nothing to choose between
            var testDir = GetSelectedBuildDir() ?? ExeDir;
            var net472Path = Path.Combine(testDir, testDll);
            if (File.Exists(net472Path))
                return net472Path;
            lock (_testAssemblySearchPaths)
                _testAssemblySearchPaths.Add(testDir);
            return null;
#else
            var searched = new List<string>();
            var buildOutput = GetBuildOutputTestDll(testDll, searched);
            if (buildOutput != null)
                return buildOutput;
            // Fall back to whatever is staged. Older than the build by definition, but better than
            // nothing when the build output was cleaned away and a staged copy survives.
            var stagedDir = GetSelectedBuildDir();
            if (stagedDir != null)
            {
                var stagedPath = Path.Combine(stagedDir, testDll);
                if (File.Exists(stagedPath))
                    return stagedPath;
                searched.Add(stagedDir);
            }
            // Last, look beside this program. In a distributed zip there is no source tree to
            // build from and nothing staged yet, and the tests ship in "SkylineTester Files"
            // next to SkylineTester.exe - the same one-bin arrangement the net472 path above
            // handles with "?? ExeDir". Without this the shipped zip lists no tests at all.
            var exeDirPath = Path.Combine(ExeDir, testDll);
            if (File.Exists(exeDirPath))
                return exeDirPath;
            searched.Add(ExeDir);
            lock (_testAssemblySearchPaths)
                _testAssemblySearchPaths.AddRange(searched);
            return null;
#endif
        }

        /// <summary>
        /// Explains an empty test tree, naming every directory searched. Without this the window
        /// shows the project names with nothing under them and no indication why.
        /// </summary>
        private void ReportNoTestAssembliesFound()
        {
            string[] searched;
            lock (_testAssemblySearchPaths)
                searched = _testAssemblySearchPaths.Distinct().ToArray();
            var message = new StringBuilder();
            message.AppendLine("No test assemblies were found, so no tests can be listed.");
            message.AppendLine();
            message.AppendLine("Build the solution in " + PreferredConfiguration() +
                               ", the configuration this program was built as.");
            if (searched.Length > 0)
            {
                message.AppendLine();
                message.AppendLine("Looked in:");
                foreach (var dir in searched)
                    message.AppendLine("    " + dir);
            }
            ReportOrShow(message.ToString());
        }

        public IEnumerable<TestInfo> GetTestInfos(string testDll, string filterAttribute = null, string filterName = null)
        {
            var dllPath = FindTestAssembly(testDll);
            if (dllPath == null)
                return new TestInfo[0];   // Reported once for the whole tree, with the paths searched
            return TestRunnerLib.RunTests.GetTestInfos(dllPath, LoadTestAssembly).Where(info =>
                (filterAttribute == null || !info.TestMethod.CustomAttributes.Any(attr => Equals(attr.AttributeType.Name, filterAttribute))) &&
                (filterName == null || info.TestMethod.Name.Contains(filterName)));
        }

        /// <summary>
        /// The build directory the test assemblies are currently being read from, for
        /// <see cref="ResolveFromTestDir"/>. Not necessarily this program's own directory.
        /// </summary>
        private static string _testDir;
        private static bool _resolvingFromTestDir;

        /// <summary>
        /// The loader the test tree reads with. Reading the tree must not lock the build it is
        /// reading: the staged directory these come from is the one a run stages INTO, and
        /// Assembly.LoadFrom holds every file it maps until this program exits - which is how a
        /// tree that had just listed the tests stopped the staging needed to run them.
        /// </summary>
        private static Assembly LoadTestAssembly(string dllPath)
        {
            // Only the test DLL itself is named here; its dependencies arrive through the resolver
            // below, because loading from bytes gets none of LoadFrom's probing of the directory
            // the file came from. Most of them are also next to this program and resolve normally,
            // but MSTest's ObjectModel is only in the staged build.
            _testDir = Path.GetDirectoryName(dllPath);
            if (!_resolvingFromTestDir)
            {
                _resolvingFromTestDir = true;
                AppDomain.CurrentDomain.AssemblyResolve += ResolveFromTestDir;
            }
            return LoadFromAssembly.TryWithoutLocking(dllPath);
        }

        /// <summary>
        /// Supplies a dependency that exists only in the build directory being read, from its bytes,
        /// so that resolving it does not re-lock what <see cref="LoadTestAssembly"/> stopped locking.
        /// Returning null leaves the normal resolution to report the failure.
        /// </summary>
        private static Assembly ResolveFromTestDir(object sender, ResolveEventArgs args)
        {
            if (_testDir == null)
                return null;
            try
            {
                var path = Path.Combine(_testDir, new AssemblyName(args.Name).Name + ".dll");
                return File.Exists(path) ? LoadFromAssembly.TryWithoutLocking(path) : null;
            }
            catch (Exception)
            {
                // A dependency this cannot supply is not this program's failure to report. The
                // tree simply lists no tests from that DLL, which is visible; throwing from a
                // resolve handler is not.
                return null;
            }
        }

        // Determine if the given class or method from an assembly has the given attribute.
        private static bool HasAttribute(MemberInfo info, string attributeName)
        {
            var attributes = info.GetCustomAttributes(false);
            return attributes.Any(attribute => attribute.ToString().EndsWith(attributeName));
        }

        #endregion

        /// <summary>
        /// True when there is no one at the keyboard to answer a dialog.
        /// <para>Covers the unattended entry points: SkylineNightly launching this program on a
        /// .skytr, --autorun, and running as a child of SkylineNightly at all. A modal on any of
        /// them blocks the pass until someone
        /// dismisses it, which is why a nightly that found no tests presented as an eight-minute
        /// hang rather than as a message anyone could read. Report to the run log instead of
        /// prompting whenever this is true.</para>
        /// </summary>
        private bool IsUnattended
        {
            get
            {
                // Deliberately NOT commandShell.IsUnattended: TabBuild latches that true on any
                // nuke build and nothing ever resets it, so keying off it made an attended
                // developer lose every dialog below for the rest of the session. It is also not
                // set by the run-again timer or the restart-after-failure paths, so it never
                // covered what it appeared to.
                return _autoRun ||
                       (_openFile != null &&
                        Equals(Path.GetExtension(_openFile), ".skytr")) ||
                       IsNightlyRun();
            }
        }

        /// <summary>
        /// Shows <paramref name="message"/>, or writes it to the run log when nobody is there to
        /// dismiss it. The caller decides what to do next either way: this reports, it does not
        /// choose.
        /// </summary>
        public void ReportOrShow(string message)
        {
            if (IsUnattended)
                commandShell.AddImmediate("# {0}", message.Replace(Environment.NewLine, " "));
            else
                MessageBox.Show(this, message, "SkylineTester", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static bool IsNightlyRun()
        {
            // Uncomment for testing
//            return true;

            bool isNightly;
            try
            {
                // From http://stackoverflow.com/questions/2531837/how-can-i-get-the-pid-of-the-parent-process-of-my-application
                var myId = Process.GetCurrentProcess().Id;
                var query = string.Format("SELECT ParentProcessId FROM Win32_Process WHERE ProcessId = {0}", myId);
                var search = new ManagementObjectSearcher("root\\CIMV2", query);
                var queryObj = search.Get().Cast<ManagementBaseObject>().First();
                var parentId = (uint) queryObj["ParentProcessId"];
                var parent = Process.GetProcessById((int) parentId);
                // Only go interactive if our parent process is not named "SkylineNightly"
                isNightly = CultureInfo.InvariantCulture.CompareInfo.IndexOf(parent.ProcessName, "SkylineNightly", CompareOptions.IgnoreCase) >= 0;
            }
            catch
            {
                isNightly = false;
            }
            return isNightly;
        }

        private Thread _waitForClose;

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // If child process is attached to debugger, don't shut down without asking
            if (commandShell.IsDebuggerAttached)
            {
                var message = string.Format("The currently running test is attached to a debugger.  Are you sure you want to close {0}?", Text);
                if (MessageBox.Show(message, Text, MessageBoxButtons.OKCancel) != DialogResult.OK)
                {
                    e.Cancel = true;
                    return;
                }
            }

            // If there are tests running, check with user before actually shutting down.
            if (_runningTab != null && !ShiftKeyPressed)
            {
                // Wait a little longer for the active tab to finish if it was killed,
                // since it is relatively easy to click the Stop button and then close
                // the window and end up here.
                if (_waitForClose == null && commandShell.IsKilled)
                {
                    _waitForClose = new Thread(() =>
                    {
                        // Wait 1 second more at most
                        for (int i = 0; i < 10; i++)
                        {
                            if (_runningTab == null)
                                break;
                            Thread.Sleep(100);
                        }

                        RunUI(Close);
                    });
                    _waitForClose.Start();
                    e.Cancel = true;
                    return;
                }

                _waitForClose = null;

                // Skip that check if we closed programatically.
                var isNightly = IsNightlyRun();

                var message = isNightly
                    ? string.Format("The currently running tests are part of a SkylineNightly run. Are you sure you want to end all tests and close {0}?  No report will be sent to the server if you do.", Text)
                    : string.Format("Tests are running. Are you sure you want to end all tests and close {0}?", Text);
                if (MessageBox.Show(message, Text, MessageBoxButtons.OKCancel) != DialogResult.OK)
                {
                    e.Cancel = true;
                    return;
                }
                if (isNightly)
                    Program.UserKilledTestRun = true;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _runningTab = null;
            var preserveHungProcesses = IsNightlyRun();
            commandShell.Stop(preserveHungProcesses);
            Settings.Default.SavedSettings = SaveSettings();
            Settings.Default.Save();
            base.OnFormClosed(e);
        }

        private int _previousTab;
        private int _lastActiveActionTabIndex; // Tab to restore on startup (not Output tab)

        private void TabChanged(object sender, EventArgs e)
        {
            StoreLastActiveTab();

            if (_tabs == null)
                return;

            _tabs[_previousTab].Leave();
            LastTabIndex = _previousTab;
            _previousTab = tabs.SelectedIndex;
            _findPosition = 0;

            RunUI(() => _tabs[_previousTab].Enter(), 500);
        }

        private void StoreLastActiveTab()
        {
            // Track workflow tab (not Output tab) for smart tab restoration
            if (tabs.SelectedTab != tabOutput)
                _lastActiveActionTabIndex = tabs.SelectedIndex;
        }

        public void ShowOutput()
        {
            tabs.SelectTab(tabOutput);
        }

        public void SetStatus(string status = null)
        {
            statusLabel.Text = status;
        }

#if DEBUG
        private bool _buildDebug = true;
#else
        private bool _buildDebug;
#endif

        public enum BuildDirs
        {
            bin32,
            bin64,
            build32,
            build64,
            nightly32,
            nightly64,
            zip32,
            zip64
        }

        private string[] GetPossibleBuildDirs()
        {
            // net8 tests run from a *staged* directory assembled by Stage-Tests.ps1 that
            // co-locates TestRunner.exe, the test DLLs, and Skyline-daily (the net8 analogue of the
            // net472 single bin\x64\Release, which no longer exists because projects build to
            // per-project bin\...\net8.0-windows dirs). net8 is x64-only, so only the 64-bit
            // slots are populated: the two "bin" slots from the most recent
            // staging*\<Config> build in the developer's checkout, and the Nightly slot from
            // the checkout a nightly just cloned and built. The zip slots are unused (hidden).
            // BOTH Nightly slots get that one directory, because the nightly build produces only
            // an x64 staging dir but the UI still offers a 32-bit choice: nightlyBuildType's
            // designer default is "32 bit", TabNightly.Enter forces index 0 when it is unset, and
            // StartNightly then selects nightly32. Leaving that slot null reproduced the very bug
            // this fixes for the DEFAULT selection - a .skytr saying nightlyBuildType=1 was all
            // that hid it.
            // Offer BOTH staged configurations. Only one used to be listed, so a developer could
            // not run the other without rebuilding this program - and while Release was picked
            // unconditionally, that silently ran stale Release binaries against a fresh Debug build.
            var preferred = PreferredConfiguration();
            var other = Equals(preferred, "Debug") ? "Release" : "Debug";
            return new[]
            {
                null,                             // bin (32 bit)   - n/a on net8
                GetNet8StagingDir(preferred),     // bin (64 bit)   - staged, this build's configuration
                null,                             // Build (32 bit)
                GetNet8StagingDir(other),         // Build (64 bit) - staged, the other configuration
                GetNightlyStagingDir(),           // Nightly (32 bit) - same dir; see below
                GetNightlyStagingDir(),           // Nightly (64 bit) - staged, in the nightly checkout
                null,                             // zip (32 bit)
                null,                             // zip (64 bit)
            };
        }

#if !NET472
        /// <summary>
        /// The staged test directory for one configuration, or null when nothing is staged there.
        /// <para>The staging script assembles TestRunner.exe, the test DLLs and Skyline under
        /// &lt;checkout&gt;\pwiz_tools\Skyline\bin\staging[-record/-validate]\&lt;Config&gt;. The
        /// canonical "staging" wins over the workflow-specific subsets when both are present.</para>
        /// </summary>
        /// <summary>
        /// The Skyline project directory this program was built into, or null when the layout is
        /// not recognized. Both the staged directory and the per-project build outputs hang off it.
        /// </summary>
        private string SkylineDirectory()
        {
            var skylineDir = ExeDir;
            while (skylineDir != null &&
                   !string.Equals(Path.GetFileName(skylineDir), "Skyline", StringComparison.OrdinalIgnoreCase))
                skylineDir = Path.GetDirectoryName(skylineDir);
            return skylineDir;
        }

        /// <summary>
        /// A test assembly in its own project's build output, which is where the stager copies from.
        /// <para>The target-framework folder is discovered rather than named, so this keeps working
        /// across the port as the moniker moves (net8.0-windows, net10.0-windows, whatever is
        /// next).</para>
        /// </summary>
        /// <param name="testDll">File name of the assembly, e.g. "TestFunctional.dll"</param>
        /// <param name="searched">Collects the directories looked in, for reporting an empty tree</param>
        private string GetBuildOutputTestDll(string testDll, List<string> searched)
        {
            var skylineDir = SkylineDirectory();
            if (skylineDir == null)
                return null;
            // The project directory is the assembly name, e.g. TestFunctional.dll -> TestFunctional
            var projectBin = Path.Combine(skylineDir, Path.GetFileNameWithoutExtension(testDll) ?? string.Empty,
                "bin", "x64", PreferredConfiguration());
            searched.Add(projectBin);
            if (!Directory.Exists(projectBin))
                return null;
            try
            {
                // Newest first, so a stale moniker left behind by an earlier port cannot win
                return Directory.GetDirectories(projectBin)
                    .Select(d => Path.Combine(d, testDll))
                    .Where(File.Exists)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        private string GetNet8StagingDir(string configuration)
        {
            var skylineDir = SkylineDirectory();
            if (skylineDir == null)
                return null;
            var binDir = Path.Combine(skylineDir, "bin");
            if (!Directory.Exists(binDir))
                return null;
            try
            {
                var candidates = Directory.GetDirectories(binDir, TestStager.STAGING_ROOT + "*")
                    .Select(d => Path.Combine(d, configuration))
                    .Where(d => File.Exists(Path.Combine(d, "TestRunner.exe")))
                    .ToList();
                return candidates.FirstOrDefault(d =>
                           string.Equals(Path.GetFileName(Path.GetDirectoryName(d)), TestStager.STAGING_ROOT,
                               StringComparison.OrdinalIgnoreCase))
                       ?? candidates.OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Where a nightly run's tests live: the staged directory inside the checkout the nightly
        /// just cloned and built.
        /// <para>Named whether or not it exists yet, which is the point of it. This slot is read
        /// when the test step is QUEUED, and that happens before the build has run, so requiring
        /// the directory to exist would leave the slot null forever - which is what left a nightly
        /// building successfully and then running no tests at all. By the time it is used it does
        /// exist, twice over: the nightly build stages into exactly this directory (--no-tests
        /// skips only the test RUN), and <see cref="AddTestRunner"/> re-stages before running.</para>
        /// <para>Derived from the nightly build root rather than from <see cref="SkylineDirectory"/>
        /// like the developer slots, because a nightly runs this program from the unzipped distro,
        /// which is outside any checkout - SkylineDirectory() is null there. It must NOT fall back
        /// to the distro: its "SkylineTester Files" folder holds a complete set of test DLLs from
        /// TeamCity's build of the same branch, so tests would run and pass while saying nothing
        /// about the checkout that was just built.</para>
        /// </summary>
        private string GetNightlyStagingDir()
        {
            // GetNightlyBuildRoot reads Control.Text, which reaches the window handle and is not
            // legal off the UI thread - and the test-tree load reaches this from a BackgroundWorker
            // (BackgroundLoad -> FindTestAssembly -> GetSelectedBuildDir). Every slot used to
            // resolve from ExeDir and touched no controls, so this path is new. The nightly always
            // asks on the UI thread (TabNightly.Run -> AddTestRunner), and at startup the staged
            // directory does not exist yet anyway, so answering null off-thread costs nothing and
            // keeps the listing from throwing wherever cross-thread checking is on.
            if (InvokeRequired)
                return null;
            var skylineDir = Path.Combine(GetNightlyBuildRoot(), @"pwiz\pwiz_tools\Skyline");
            return Path.Combine(skylineDir, "bin", TestStager.STAGING_ROOT, TabBuild.BUILD_CONFIGURATION);
        }

        /// <summary>
        /// The configuration this program is running as, taken from its own location rather than
        /// from conditional compilation, so one rule covers however it was built.
        /// <para>The configuration sits at a different depth in each of the three layouts this
        /// program runs from: a build output nests the target framework under it
        /// (...\bin\[x64\]&lt;Config&gt;\&lt;tfm&gt;), the staged directory simply IS it
        /// (...\bin\staging*\&lt;Config&gt;), and the unzipped nightly distro does not contain it at
        /// all, being outside any checkout.</para>
        /// <para>Those two are the ONLY shapes a run from inside a checkout takes, so anything
        /// else is the unzipped distro, which is built as
        /// <see cref="TabBuild.BUILD_CONFIGURATION"/> and only ever tests what a nightly built.</para>
        /// <para>Reading only the parent folder answered "Debug" for both the staged and the distro
        /// case. That is how a nightly which had just built Release came to report "Build the
        /// solution in Debug", and how a Release staged run described itself as Debug. Do NOT
        /// reintroduce a Debug fallback keyed on being outside a checkout:
        /// <see cref="SkylineDirectory"/> matches any ancestor named "Skyline", so a nightly rooted
        /// under one - D:\Skyline\Nightly\... - would silently answer Debug all over again.</para>
        /// </summary>
        private string PreferredConfiguration()
        {
            return AsConfigurationName(Path.GetFileName(ExeDir)) ??
                   AsConfigurationName(Path.GetFileName(Path.GetDirectoryName(ExeDir) ?? string.Empty)) ??
                   TabBuild.BUILD_CONFIGURATION;
        }

        /// <summary>
        /// The canonical spelling of a build configuration folder name, or null when the name is
        /// not one. Returns the canonical form rather than what was on disk so that callers which
        /// compare configurations by value keep working whatever case the folder carries.
        /// </summary>
        private static string AsConfigurationName(string name)
        {
            if (string.Equals(name, "Release", StringComparison.OrdinalIgnoreCase))
                return "Release";
            if (string.Equals(name, "Debug", StringComparison.OrdinalIgnoreCase))
                return "Debug";
            return null;
        }
#endif

        /// <summary>
        /// The build directory a RUN uses: the selected one when it actually holds TestRunner.exe,
        /// otherwise the directory staging will create.
        /// <para>Callers during a run must use this rather than re-reading the UI selection.
        /// <see cref="FindBuilds"/> records an out-of-range sentinel when it finds no build, and it
        /// runs at startup - before the staging that a run performs. So a selection made when
        /// nothing was staged still reads as "nothing" for the rest of the session, and
        /// <see cref="GetSelectedBuildDir"/> keeps returning null even once the directory exists.</para>
        /// </summary>
        public string GetRunBuildDir()
        {
            var selected = GetSelectedBuildDir();
            if (!string.IsNullOrEmpty(selected) && File.Exists(Path.Combine(selected, "TestRunner.exe")))
                return selected;
            return GetStagingTargetDir() ?? selected;
        }

        /// <summary>
        /// Where tests should be staged to when nothing is staged yet, or null when this build
        /// cannot stage at all.
        /// <para>Requiring an already-staged directory before running the step that creates one is
        /// a deadlock: after a clean build nothing is staged, so a developer could not run tests
        /// until some earlier staged copy happened to survive. The stager lives in the build
        /// output, so if it is there the directory can simply be created.</para>
        /// </summary>
        private string GetStagingTargetDir()
        {
#if NET472
            return null;   // net472 runs straight out of its single bin; nothing is ever staged
#else
            var skylineDir = SkylineDirectory();
            if (skylineDir == null)
                return null;
            var configuration = PreferredConfiguration();
            // Only propose a target that something can actually fill
            if (FindStagerExe(skylineDir, configuration) == null)
                return null;
            return Path.Combine(skylineDir, "bin", TestStager.STAGING_ROOT, configuration);
#endif
        }

        /// <summary>
        /// Queues the staging step that brings the staged test directory up to date with the current
        /// build, returning false only if it cannot be queued at all.
        /// <para>net8 tests execute from a staged directory assembled by the staging script, not from
        /// the per-project build output Visual Studio writes. Building in the IDE therefore has NO
        /// effect on what the tests load until something re-stages, and nothing used to say so: a
        /// developer would edit code, rebuild, run tests, and silently exercise whatever was staged
        /// last - in one observed case a build from the previous night.</para>
        /// <para>This runs as a queued command rather than inline. Staging inline blocked the UI
        /// thread with no progress, so the window simply looked hung, and reading the script's output
        /// streams in sequence could deadlock outright once it filled a pipe buffer. Queued, it
        /// streams to the log like every other step and the window stays alive. Staging is a robocopy
        /// merge that skips files already identical, so it is cheap enough to run every time, which
        /// is safer than trusting a staleness heuristic to notice every kind of change.</para>
        /// </summary>
        /// <param name="buildDir">The directory tests will run from</param>
        /// <returns>False if tests run from a staged directory that cannot be staged</returns>
        public bool AddStagingCommand(string buildDir)
        {
            // Only a staged directory can drift from the build. Where tests run straight out of the
            // build output there is nothing to bring up to date.
            if (!IsStagingDir(buildDir))
                return true;

            // <Skyline>\bin\staging\<Config> - the configuration is the leaf
            var configuration = Path.GetFileName(buildDir);
            var skylineDir = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(buildDir)));
            if (skylineDir == null)
                return true;

            // Run the stager straight out of the build output, never the staged copy: staging with
            // a stale stager is how staging quietly stops keeping up with its own fixes.
            var stagerExe = FindStagerExe(skylineDir, configuration);
            if (stagerExe == null)
            {
                ReportOrShow(string.Join(Environment.NewLine,
                    "Tests run from a staged directory, assembled by TestRunner.",
                    "It was not found, so the tests would run whatever was staged last rather than",
                    "what you just built.",
                    string.Empty,
                    "Looked beside this program, and under: " +
                    Path.Combine(skylineDir, @"TestRunner", @"bin", @"[platform\]", configuration, TestStager.TFM)));
                return false;
            }

            commandShell.Add("{0} stage=1 configuration={1}", stagerExe.Quote(), configuration);
            return true;
        }

        /// <summary>
        /// The TestRunner build output that matches THIS program's own build, or null if there
        /// is none.
        /// <para>Derived from where SkylineTester itself is running, because TestRunner is its
        /// sibling project and shares the output layout. Reconstructing the path instead means
        /// guessing the platform: dotnet with no platform writes bin\&lt;Config&gt;\&lt;TFM&gt;,
        /// while Visual Studio building x64 writes bin\x64\&lt;Config&gt;\&lt;TFM&gt;. A guess that
        /// lands on the wrong one still finds a binary when an older build left one there, which
        /// is worse than finding none: staging then runs a stager from a different build, and the
        /// failure surfaces as an unrecognized argument rather than as anything about staging.</para>
        /// </summary>
        private static string FindStagerExe(string skylineDir, string configuration)
        {
            // Beside this program first - same build, so the platform matches by construction.
            var ownDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (!string.IsNullOrEmpty(ownDir))
            {
                var sibling = Path.Combine(ownDir, "TestRunner.exe");
                if (File.Exists(sibling))
                    return sibling;

                var fromOwnPath = ReplaceProjectDir(ownDir, "SkylineTester", "TestRunner");
                if (fromOwnPath != null)
                {
                    var candidate = Path.Combine(fromOwnPath, "TestRunner.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
            }

            // Running from outside a checkout (the nightly's "SkylineTester Files" folder), so
            // fall back to the layouts a build can produce, and prefer the newest.
            var roots = new[]
            {
                Path.Combine(skylineDir, "TestRunner", "bin", "x64", configuration, TestStager.TFM),
                Path.Combine(skylineDir, "TestRunner", "bin", configuration, TestStager.TFM)
            };
            return roots.Select(dir => Path.Combine(dir, "TestRunner.exe"))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }

        /// <summary>
        /// Swaps one project directory name for another in a build output path, or null when the
        /// path does not contain it.
        /// </summary>
        private static string ReplaceProjectDir(string path, string fromName, string toName)
        {
            var parts = path.Split(Path.DirectorySeparatorChar);
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                if (!Equals(parts[i], fromName))
                    continue;
                parts[i] = toName;
                return string.Join(Path.DirectorySeparatorChar.ToString(), parts);
            }
            return null;
        }

        /// <summary>
        /// True for the staged directories the staging script assembles
        /// (&lt;Skyline&gt;\bin\staging*\&lt;Config&gt;), which is where the staged tests run from. Keying
        /// off the directory shape rather than the compiled framework keeps this correct wherever the
        /// staged layout is used, and needs no conditional compilation.
        /// </summary>
        private static bool IsStagingDir(string buildDir)
        {
            if (string.IsNullOrEmpty(buildDir))
                return false;
            var stagingRoot = Path.GetFileName(Path.GetDirectoryName(buildDir) ?? string.Empty);
            return stagingRoot.StartsWith(TestStager.STAGING_ROOT, StringComparison.OrdinalIgnoreCase);
        }

        public void FindBuilds()
        {
            var buildDirs = GetPossibleBuildDirs();

            // Determine which builds exist.
            CheckBuildDirExistence(buildDirs);
            if (buildDirs.All(dir => dir == null))
            {
                _buildDebug = !_buildDebug;
                buildDirs = GetPossibleBuildDirs();
                CheckBuildDirExistence(buildDirs);
                _buildDebug = buildDirs.Any(dir => dir != null);
            }

            // Hide builds that don't exist.
            int defaultIndex = int.MaxValue;
            for (int i = 0; i < buildDirs.Length; i++)
            {
                var item = (ToolStripMenuItem) selectBuildMenuItem.DropDownItems[i];
                if (buildDirs[i] == null)
                    item.Visible = false;
                else
                {
                    item.Visible = true;
                    // A staged slot is named after its configuration. The fixed menu text ("bin
                    // (64 bit)") says nothing about which build is about to run, which is how a
                    // Release staging got tested against a Debug build without anyone noticing.
                    if (IsStagingDir(buildDirs[i]))
                        item.Text = "Staged " + Path.GetFileName(buildDirs[i]);
                    defaultIndex = Math.Min(defaultIndex, i);
                }
            }

            // Select first available build if previously selected build doesn't exist. When no build
            // exists at all, defaultIndex stays int.MaxValue; keep SelectedBuild in range so
            // GetSelectedBuildDir doesn't index out of bounds.
            var newSelection = buildDirs[(int) SelectedBuild] != null ? SelectedBuild : (BuildDirs) defaultIndex;
            if ((int) newSelection >= 0 && (int) newSelection < buildDirs.Length)
                SelectBuild(newSelection);
        }

        private static void CheckBuildDirExistence(string[] buildDirs)
        {
            for (int i = 0; i < buildDirs.Length; i++)
            {
                if (buildDirs[i] == null)
                    continue;   // Unpopulated slot (e.g. the 32-bit slots on net8)
                if (!File.Exists(Path.Combine(buildDirs[i], "Skyline.exe")) &&
                    !File.Exists(Path.Combine(buildDirs[i], "Skyline-daily.exe")))  // Keep -daily
                {
                    buildDirs[i] = null;
                }
            }
        }

        public void SelectBuild(BuildDirs select)
        {
            SelectedBuild = select;

            // Clear all checks.
            foreach (var buildDirType in (BuildDirs[]) Enum.GetValues(typeof (BuildDirs)))
            {
                if ((int)buildDirType < selectBuildMenuItem.DropDownItems.Count)
                {
                    var item = (ToolStripMenuItem) selectBuildMenuItem.DropDownItems[(int) buildDirType];
                    item.Checked = false;
                }
            }

            // Check the selected build.
            if ((int)select >= 0 && (int)select < selectBuildMenuItem.DropDownItems.Count)
            {
                var selectedItem = (ToolStripMenuItem) selectBuildMenuItem.DropDownItems[(int) select];
                selectedItem.Visible = true;
                selectedItem.Checked = true;
                selectedBuild.Text = selectedItem.Text;
                // Reset languages to match the selected build
                InitLanguages(formsLanguage);
                InitLanguages(tutorialsLanguage);
            }
        }

        public string GetSelectedBuildDir()
        {
            var buildDirs = GetPossibleBuildDirs();
            // SelectedBuild can hold an out-of-range sentinel when no build directory was found
            // (FindBuilds leaves defaultIndex at int.MaxValue). Guard so callers get null rather
            // than an IndexOutOfRangeException.
            int index = (int) SelectedBuild;
            return index >= 0 && index < buildDirs.Length ? buildDirs[index] : null;
        }

        private string GetZipPath(int architecture)
        {
            return
                (File.Exists(Path.Combine(RootDir, "fileio.dll")) && architecture == 32) ||
                (File.Exists(Path.Combine(RootDir, "ThermoFisher.CommonCore.RawFileReader.dll")) && architecture == 64)
                    ? RootDir
                    : "\\";
        }

        public enum MemoryGraphLocation { quality, nightly }

        public interface IMemoryGraphContainer
        {
            MemoryGraphLocation Location { get; }
            Summary.Run CurrentRun { get; }
            List<string> Labels { get; }
            List<string> FindTest { get; }
            bool UseRunningLogFile { get; }

            BackgroundWorker UpdateWorker { get; set; }
        }

        public void UpdateMemoryGraph(IMemoryGraphContainer graphContainer)
        {
            if (graphContainer.Location == MemoryGraphLocation.quality)
            {
                UpdateMemoryGraph(graphContainer,
                    GraphMemory,
                    LabelDuration,
                    LabelTestsRun,
                    LabelFailures,
                    LabelLeaks,
                    QualityMemoryGraphType);
            }
            else
            {
                UpdateMemoryGraph(graphContainer,
                    NightlyGraphMemory,
                    NightlyLabelDuration,
                    NightlyLabelTestsRun,
                    NightlyLabelFailures,
                    NightlyLabelLeaks,
                    NightlyMemoryGraphType);
            }
        }

        private const string LABEL_TITLE_MEMORY = "Memory Used";
        private const string LABEL_TITLE_HANDLES = "Handles Held";
        private const string LABEL_UNITS_MEMORY = "MB";
        private const string LABEL_UNITS_HANDLE = "Handles";
        private const string LABEL_CURVE_MEMORY_TOTAL = "Total";
        private const string LABEL_CURVE_MEMORY_HEAPS = "Heaps";
        private const string LABEL_CURVE_MEMORY_MANAGED = "Managed";
        private const string LABEL_CURVE_HANDLES_TOTAL = "Total";
        private const string LABEL_CURVE_HANDLES_USER_GDI = "User + GDI";
        private const string LABEL_MENU_MEMORY_TOTAL = "Total Memory";
        private const string LABEL_MENU_HANDLES_TOTAL = "Total Handles";

        private void UpdateMemoryGraph(IMemoryGraphContainer graphContainer,
            ZedGraphControl graphControl,
            Label duration, Label testsRun, Label failures, Label leaks,
            bool memoryGraphType)
        {
            var pane = graphControl.GraphPane;
            pane.Title.FontSpec.Size = 13;
            pane.Title.Text = memoryGraphType ? LABEL_TITLE_MEMORY : LABEL_TITLE_HANDLES;
            pane.YAxis.Title.Text = memoryGraphType ? LABEL_UNITS_MEMORY : LABEL_UNITS_HANDLE;

            bool showTotalCurve = memoryGraphType ? Settings.Default.ShowTotalMemory : Settings.Default.ShowTotalHandles;
            bool showMiddleCurve = memoryGraphType && Settings.Default.ShowHeapMemory;
            bool showLowCurve = memoryGraphType ? Settings.Default.ShowManagedMemory : Settings.Default.ShowUserGdiHandles;

            var run = graphContainer.CurrentRun;
            if (run == null)
            {
                pane.CurveList.Clear();
                pane.XAxis.Scale.TextLabels = new string[0];
                duration.Text = testsRun.Text = failures.Text = leaks.Text = string.Empty;
                graphControl.Refresh();
                return;
            }

            duration.Text = (run.RunMinutes / 60) + ":" + (run.RunMinutes % 60).ToString("D2");
            testsRun.Text = run.TestsRun.ToString(CultureInfo.InvariantCulture);
            failures.Text = run.Failures.ToString(CultureInfo.InvariantCulture);
            leaks.Text = run.Leaks.ToString(CultureInfo.InvariantCulture);

            if (graphContainer.UpdateWorker != null)
                return;

            var worker = new BackgroundWorker();
            graphContainer.UpdateWorker = worker;
            worker.DoWork += (sender, args) =>
            {
                var minorMemoryPoints = showLowCurve ? new PointPairList() : null;
                var middleMemoryPoints = showMiddleCurve ? new PointPairList() : null;
                var majorMemoryPoints = showTotalCurve ? new PointPairList() : null;

                var logFile = graphContainer.UseRunningLogFile ? DefaultLogFile : Summary.GetLogFile(run);
                var labels = new List<string>();
                var findTest = new List<string>();
                if (File.Exists(logFile))
                {
                    string[] logLines;
                    try
                    {
                        lock (CommandShell.LogLock)
                        {
                            logLines = File.ReadAllLines(logFile);
                        }
                    }
                    catch (Exception)
                    {
                        logLines = new string[] { };// Log file is busy
                    }
                    foreach (var line in logLines)
                    {
                        ParseMemoryLine(line, memoryGraphType,
                            minorMemoryPoints, middleMemoryPoints, majorMemoryPoints,
                            labels, findTest);
                    }
                }

                RunUI(() =>
                {
                    pane.CurveList.Clear();

                    try
                    {
                        if (pane.XAxis.Scale.Min < 1)
                            pane.XAxis.Scale.Min = 1;
                        if (pane.XAxis.Scale.Max > labels.Count || pane.XAxis.Scale.Max == graphContainer.Labels.Count)
                            pane.XAxis.Scale.Max = labels.Count;
                        pane.XAxis.Scale.MinGrace = 0;
                        pane.XAxis.Scale.MaxGrace = 0;
                        pane.YAxis.Scale.MinGrace = 0.05;
                        pane.YAxis.Scale.MaxGrace = 0.05;
                        pane.XAxis.Scale.TextLabels = labels.ToArray();
                        pane.Legend.FontSpec.Size = 11;
                        pane.XAxis.Title.FontSpec.Size = 11;
                        pane.XAxis.Scale.FontSpec.Size = 11;

                        graphContainer.Labels.Clear();
                        graphContainer.Labels.AddRange(labels);
                        graphContainer.FindTest.Clear();
                        graphContainer.FindTest.AddRange(findTest);

                        var fillGreen = new Fill(Color.FromArgb(70, 150, 70), Color.FromArgb(150, 230, 150), -90);
//                        var fillYellow = new Fill(Color.FromArgb(237, 125, 49), Color.FromArgb(255, 192, 0), -90);
                        var fillPurple = new Fill(Color.FromArgb(160, 120, 160), Color.FromArgb(220, 180, 220), -90);
                        var fillBlue = new Fill(Color.FromArgb(91, 155, 213), Color.LightBlue, -90);
                        if (minorMemoryPoints != null && minorMemoryPoints.Count > 0)
                        {
                            var managedMemoryCurve = pane.AddCurve(memoryGraphType ? LABEL_CURVE_MEMORY_MANAGED : LABEL_CURVE_HANDLES_USER_GDI,
                                minorMemoryPoints, Color.Black, SymbolType.None);
                            managedMemoryCurve.Line.Fill = fillGreen;
                        }
                        if (middleMemoryPoints != null && middleMemoryPoints.Count > 0)
                        {
                            var middleMemoryCurve = pane.AddCurve(LABEL_CURVE_MEMORY_HEAPS,
                                middleMemoryPoints, Color.Black, SymbolType.None);
                            middleMemoryCurve.Line.Fill = fillBlue;
                        }
                        if (majorMemoryPoints != null && majorMemoryPoints.Count > 0)
                        {
                            var totalMemoryCurve = pane.AddCurve(memoryGraphType ? LABEL_CURVE_MEMORY_TOTAL : LABEL_CURVE_HANDLES_TOTAL,
                                majorMemoryPoints, Color.Black, SymbolType.None);
                            totalMemoryCurve.Line.Fill = fillPurple;
                        }

                        pane.AxisChange();
                        graphControl.Refresh();
                    }
                    // ReSharper disable once EmptyGeneralCatchClause
                    catch (Exception)
                    {
                        // Weird: I got an exception assigning to TextLabels once.  No need
                        // to kill a whole nightly run for that.
                    }
                });

                graphContainer.UpdateWorker = null;
            };

            worker.RunWorkerAsync();
        }

        public static void ParseMemoryLine(string line, bool memoryGraphType,
            PointPairList minorMemoryPoints,
            PointPairList middleMemoryPoints,
            PointPairList majorMemoryPoints,
            List<string> labels,
            List<string> findTest)
        {
            // If this line doesn't look like it should have memory information, just skip it entirely
            if (line.Length < 7 || line[0] != '[' || line[3] != ':' || line[6] != ']' ||
                line.IndexOf("failures, ", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return;
            }

            var testNumber = line.Substring(8, 7).Trim();
            var testName = line.Substring(16, 46).TrimEnd();
            // Expecting:
            // <time> <pass> <test-name> <language> [test-output]<failure-count> failures, <memory-counts> MB, <handle-counts> handles, <seconds> secs.
            var parts = Regex.Split(line, "\\s+");
            var partsIndex = parts.Length - (memoryGraphType ? 6 : 4);
            var unitsIndex = partsIndex + 1;
            var units = memoryGraphType ? LABEL_UNITS_MEMORY : LABEL_UNITS_HANDLE;
            double minorMemory = 0, majorMemory = 0;
            double? middleMemory = null;
            if (6 < parts.Length && parts[unitsIndex].Equals(units + ",", StringComparison.InvariantCultureIgnoreCase))
            {
                try
                {
                    var memoryParts = parts[partsIndex].Split('/');
                    minorMemory = double.Parse(memoryParts[0]);
                    if (memoryParts.Length > 2)
                    {
                        middleMemory = double.Parse(memoryParts[1]);
                        // To be sure the two lower values, which are somewhat independent,
                        // show up on the graph, the first is added to the second.
                        middleMemory += minorMemory;
                    }
                    majorMemory = double.Parse(memoryParts[memoryParts.Length - 1]);
                }
                catch (Exception)
                {
                    minorMemory = majorMemory = 0;
                    middleMemory = null;
                }
            }
            var minorTag = GetPointTag(minorMemory, units, testNumber, testName);
            var middleTag = GetPointTag(middleMemory, units, testNumber, testName);
            var majorTag = GetPointTag(majorMemory, units, testNumber, testName);

            if (labels.LastOrDefault() == testNumber)
            {
                if (minorMemoryPoints != null)
                {
                    minorMemoryPoints[minorMemoryPoints.Count - 1].Y = minorMemory;
                    minorMemoryPoints[minorMemoryPoints.Count - 1].Tag = minorTag;
                }
                if (majorMemoryPoints != null)
                {
                    majorMemoryPoints[majorMemoryPoints.Count - 1].Y = majorMemory;
                    majorMemoryPoints[majorMemoryPoints.Count - 1].Tag = majorTag;
                }
                if (middleMemoryPoints != null && middleMemory.HasValue)
                {
                    middleMemoryPoints[middleMemoryPoints.Count - 1].Y = middleMemory.Value;
                    middleMemoryPoints[middleMemoryPoints.Count - 1].Tag = middleTag;
                }
            }
            else
            {
                labels.Add(testNumber);
                findTest.Add(line.Substring(8, 54).TrimEnd() + " ");
                if (minorMemoryPoints != null)
                    minorMemoryPoints.Add(minorMemoryPoints.Count, minorMemory, minorTag);
                if (majorMemoryPoints != null)
                    majorMemoryPoints.Add(majorMemoryPoints.Count, majorMemory, majorTag);
                if (middleMemoryPoints != null && middleMemory.HasValue)
                    middleMemoryPoints.Add(middleMemoryPoints.Count, middleMemory.Value, middleTag);
            }
        }

        private static string GetPointTag(double? memory, string units, string testNumber, string testName)
        {
            return memory.HasValue
                ? "{0} {1}\n{2:F2} {3:F1}".With(memory, units, testNumber, testName)
                : null;
        }

        private void GraphControlOnContextMenuBuilder(IMemoryGraphContainer graphContainer, ZedGraphControl graph, ContextMenuStrip menuStrip)
        {
            // Store original menuitems in an array, and insert a separator
            ToolStripItem[] items = new ToolStripItem[menuStrip.Items.Count];
            int iUnzoom = -1;
            for (int i = 0; i < items.Length; i++)
            {
                items[i] = menuStrip.Items[i];
                string tag = (string)items[i].Tag;
                if (tag == @"unzoom")
                    iUnzoom = i;
            }

            if (iUnzoom != -1)
                menuStrip.Items.Insert(iUnzoom, new ToolStripSeparator());

            int iInsert = 0;
            AddGraphPointSetMenuItem(graphContainer, menuStrip, iInsert++, LABEL_MENU_MEMORY_TOTAL,
                () => Settings.Default.ShowTotalMemory, b => Settings.Default.ShowTotalMemory = b);
            AddGraphPointSetMenuItem(graphContainer, menuStrip, iInsert++, LABEL_CURVE_MEMORY_HEAPS,
                () => Settings.Default.ShowHeapMemory, b => Settings.Default.ShowHeapMemory = b);
            AddGraphPointSetMenuItem(graphContainer, menuStrip, iInsert++, LABEL_CURVE_MEMORY_MANAGED,
                () => Settings.Default.ShowManagedMemory, b => Settings.Default.ShowManagedMemory = b);
            AddGraphPointSetMenuItem(graphContainer, menuStrip, iInsert++, LABEL_MENU_HANDLES_TOTAL,
                () => Settings.Default.ShowTotalHandles, b => Settings.Default.ShowTotalHandles = b);
            AddGraphPointSetMenuItem(graphContainer, menuStrip, iInsert++, LABEL_CURVE_HANDLES_USER_GDI,
                () => Settings.Default.ShowUserGdiHandles, b => Settings.Default.ShowUserGdiHandles = b);

            menuStrip.Items.Insert(iInsert++, new ToolStripSeparator());

            // Remove some ZedGraph menu items not of interest
            foreach (var item in items)
            {
                string tag = (string)item.Tag;
                if (tag == @"set_default" || tag == @"show_val")
                    menuStrip.Items.Remove(item);
            }
        }

        private void AddGraphPointSetMenuItem(IMemoryGraphContainer graphContainer, ContextMenuStrip menuStrip, int i,
            string label, Func<bool> get, Action<bool> set)
        {
            var menuItem = new ToolStripMenuItem(label, null, (s, e) =>
            {
                set(!get());
                UpdateMemoryGraph(graphContainer);
            });
            menuItem.Checked = get();
            menuStrip.Items.Insert(i, menuItem);
        }

        #region Menu

        private void open_Click(object sender, EventArgs e)
        {
            var openFileDialog = new OpenFileDialog {Filter = "Skyline Tester (*.skyt;*.skytr)|*.skyt;*.skytr"};
            if (openFileDialog.ShowDialog() != DialogResult.Cancel)
                LoadSettingsFromFile(openFileDialog.FileName);
        }

        private void save_Click(object sender, EventArgs e)
        {
            var saveFileDialog = new SaveFileDialog {Filter = "Skyline Tester (*.skyt;*.skytr)|*.skyt;*.skytr"};
            if (saveFileDialog.ShowDialog() != DialogResult.Cancel)
                Save(saveFileDialog.FileName);
        }

        public void Save(string skytFile)
        {
            File.WriteAllText(skytFile, SaveSettings());
        }

        public string SaveSettings()
        {
            var root = CreateElement(
                "SkylineTester",
                tabs,
                accessInternet,

                // Forms
                formsLanguage,
                showFormNames,

                // Tutorials
                pauseTutorialsScreenShots,
                modeTutorialsCoverShots,
                pauseTutorialsDelay,
                pauseTutorialsSeconds,
                pauseStartingScreenshot,
                tutorialsDemoMode,
                tutorialsLanguage,
                showFormNamesTutorial,
                tutorialsTree,

                // Tests
                runLoops,
                runLoopsCount,
                runIndefinitely,
                repeat,
                randomize,
                recordAuditLogs,
                offscreen,
                testsEnglish,
                testsChinese,
                testsFrench,
                testsGerman,
                testsJapanese,
                testsRussian,
                testsSpanish,
                testsTurkish,
                // testsTree,  // Don't save testsTree to settings - prefer "SkylineTester test list.txt" file
                                // to avoid confusion between two sources of truth for checked tests
                runCheckedTests,
                skipCheckedTests,
                testSet,
                runMode,
                runParallel,
                runSerial,
                parallelWorkerCount,
                coverageCheckbox,

                // Build
                buildTrunk,
                buildBranch,
                branchUrl,
                buildRoot,
                build32,
                build64,
                runBuildVerificationTests,
                startSln,
                nukeBuild,
                updateBuild,
                incrementalBuild,

                // Quality
                qualityPassDefinite,
                qualityPassCount,
                qualityPassIndefinite,
                pass0,
                pass1,
                qualityAllTests,
                qualityChooseTests,

                // Nightly
                nightlyStartTime,
                nightlyDuration,
                nightlyBuildType,
                nightlyBuildTrunk,
                nightlyRunType,
                nightlyBranch,
                nightlyBranchUrl,
                nightlyRoot,
                nightlyRunIndefinitely);

            XDocument doc = new XDocument(root);
            return doc.ToString();
        }


        private void exit_Click(object sender, EventArgs e)
        {
            Close();
        }

        private void documentationToolStripMenuItem_Click(object sender, EventArgs e)
        {
            try
            {
                // UseShellExecute is required for a URL on net8 (defaults false there, true on net472).
                Process.Start(new ProcessStartInfo(DocumentationLink) { UseShellExecute = true });
            }
            catch (Exception)
            {
                MessageBox.Show("Could not open web browser to show link: " + DocumentationLink);
            }
        }

        private void about_Click(object sender, EventArgs e)
        {
            using (var aboutWindow = new AboutWindow())
            {
                aboutWindow.ShowDialog();
            }
        }

        private void SaveZipFileInstaller(object sender, EventArgs e)
        {
            var skylineDirectory = GetSkylineDirectory(ExeDir);
            if (skylineDirectory == null)
            {
                MessageBox.Show(this,
                    "To create the zip file, you must run SkylineTester from the bin directory of the Skyline project.");
                return;
            }

            var saveFileDialog = new SaveFileDialog
            {
                FileName = "SkylineTester.zip",
                Title = "Save zip file installer",
                Filter = "Zip file (*.zip)|*.zip"
            };
            if (saveFileDialog.ShowDialog() != DialogResult.OK)
                return;

            commandShell.RunStartTime = DateTime.UtcNow;
            TabBase.StartLog("Zip", null, true);
            commandShell.Add("{0} {1}", Assembly.GetExecutingAssembly().Location.Quote(),
                saveFileDialog.FileName.Quote());
            RunCommands();
        }

        private void LoadSettingsFromString(string settings)
        {
            using (var stream = new StringReader(settings))
            {
                LoadSettings(XDocument.Load(stream));
            }
        }

        private void LoadSettingsFromFile(string file)
        {
            LoadSettings(XDocument.Load(file));
        }

        private void LoadSettings(XDocument doc)
        {
            foreach (var element in doc.Descendants())
            {
                var name = element.Name.ToString();
                var control = Controls.Find(name, true).FirstOrDefault();
                if (control == null)
                {
                    var menuItems = menuStrip1.Items.Find(name, true);
                    if (menuItems.Length > 0)
                        ((ToolStripMenuItem)menuItems[0]).Checked = (element.Value == "true");
                    continue;
                }

                var tab = control as TabControl;
                if (tab != null)
                {
                    tab.SelectTab(element.Value);
                    StoreLastActiveTab();
                    continue;
                }

                var button = control as RadioButton;
                if (button != null)
                {
                    if (element.Value == "true")
                        button.Checked = true;
                    continue;
                }

                var checkBox = control as CheckBox;
                if (checkBox != null)
                {
                    checkBox.Checked = (element.Value == "true");
                    continue;
                }

                var textBox = control as TextBox;
                if (textBox != null)
                {
                    textBox.Text = element.Value;
                    continue;
                }

                var comboBox = control as ComboBox;
                if (comboBox != null)
                {
                    comboBox.SelectedItem = element.Value;
                    continue;
                }

                var treeView = control as TreeView;
                if (treeView != null)
                {
                    // Trees may not be populated yet during LoadSettings, save names for later
                    _treeViewStateFromSettings[treeView.Name] = element.Value;
                    continue;
                }

                var upDown = control as NumericUpDown;
                if (upDown != null)
                {
                    upDown.Value = int.Parse(element.Value);
                    continue;
                }

                var domainUpDown = control as DomainUpDown;
                if (domainUpDown != null)
                {
                    domainUpDown.SelectedIndex = int.Parse(element.Value);
                    continue;
                }

                var dateTimePicker = control as DateTimePicker;
                if (dateTimePicker != null)
                {
                    dateTimePicker.Value = DateTime.Parse(element.Value);
                    continue;
                }

                var label = control as Label;
                if (label != null)
                {
                    label.Text = element.Value;
                    continue;
                }

                throw new ApplicationException("Attempted to load unknown control type.");
            }

            LoadNightlyRunType(doc);
        }

        /// <summary>
        /// Settings saved before the nightly run type existed describe the run with a perf tests
        /// checkbox. Map that to the run type it meant, so that an older SkylineNightly, or a
        /// developer's saved settings, still get the run they asked for.
        /// </summary>
        private void LoadNightlyRunType(XDocument doc)
        {
            if (doc.Descendants(nightlyRunType.Name).Any())
                return;
            var perfTestsElement = doc.Descendants("nightlyRunPerfTests").FirstOrDefault();
            if (perfTestsElement == null)
                return; // Not a nightly document, so nothing to say about the run type

            nightlyRunType.SelectedItem = perfTestsElement.Value == "true"
                ? TabNightly.RUN_TYPE_PERF
                : TabNightly.RUN_TYPE_STANDARD_WITH_LEAK_CHECKING;
        }

        private XElement CreateElement(string name, params object[] childElements)
        {
            var element = new XElement(name);
            foreach (var child in childElements)
            {
                var tab = child as TabControl;
                if (tab != null)
                {
                    // Save workflow tab (not Output tab) for smart tab restoration
                    var tabIndexToSave = _lastActiveActionTabIndex;
                    var tabNameToSave = tab.TabPages[tabIndexToSave].Name;
                    element.Add(new XElement(tab.Name, tabNameToSave));
                    continue;
                }

                var button = child as RadioButton;
                if (button != null)
                {
                    element.Add(new XElement(button.Name, button.Checked));
                    continue;
                }

                var checkBox = child as CheckBox;
                if (checkBox != null)
                {
                    element.Add(new XElement(checkBox.Name, checkBox.Checked));
                    continue;
                }

                var textBox = child as TextBox;
                if (textBox != null)
                {
                    element.Add(new XElement(textBox.Name, textBox.Text));
                    continue;
                }

                var comboBox = child as ComboBox;
                if (comboBox != null)
                {
                    element.Add(new XElement(comboBox.Name, comboBox.SelectedItem));
                    continue;
                }

                var treeView = child as TreeView;
                if (treeView != null)
                {
                    element.Add(new XElement(treeView.Name, GetCheckedNodes(treeView)));
                    continue;
                }

                var upDown = child as NumericUpDown;
                if (upDown != null)
                {
                    element.Add(new XElement(upDown.Name, upDown.Value));
                    continue;
                }

                var domainUpDown = child as DomainUpDown;
                if (domainUpDown != null)
                {
                    element.Add(new XElement(domainUpDown.Name, domainUpDown.SelectedIndex));
                    continue;
                }

                var dateTimePicker = child as DateTimePicker;
                if (dateTimePicker != null)
                {
                    element.Add(new XElement(dateTimePicker.Name, dateTimePicker.Value.ToShortTimeString()));
                    continue;
                }

                var menuItem = child as ToolStripMenuItem;
                if (menuItem != null)
                {
                    element.Add(new XElement(menuItem.Name, menuItem.Checked));
                    continue;
                }

                var label = child as Label;
                if (label != null)
                {
                    element.Add(new XElement(label.Name, label.Text));
                    continue;
                }

                throw new ApplicationException("Attempted to save unknown control type");
            }

            return element;
        }

        #endregion Menu

        #region Tree support

        // After a tree node's Checked property is changed, all its child nodes are updated to the same value.
        private void node_AfterCheck(object sender, TreeViewEventArgs e)
        {
            // The code only executes if the user caused the checked state to change.
            if (e.Action != TreeViewAction.Unknown)
            {
                if (e.Node.Nodes.Count > 0)
                {
                    TabTests.CheckAllChildNodes(e.Node, e.Node.Checked);
                    // Reset colors for this node and all descendants since they all have the same state now
                    ResetNodeColorsRecursive(e.Node);
                }

                // Update parent nodes to reflect mixed state
                UpdateParentNodeCheckState(e.Node.Parent);
            }
        }

        /// <summary>
        /// Resets ForeColor to default for a node and all its descendants.
        /// Used after checking/unchecking all children to clear any mixed-state indicators.
        /// </summary>
        private void ResetNodeColorsRecursive(TreeNode node)
        {
            var defaultColor = node.TreeView?.ForeColor ?? SystemColors.WindowText;
            node.ForeColor = defaultColor;
            foreach (TreeNode child in node.Nodes)
            {
                ResetNodeColorsRecursive(child);
            }
        }

        /// <summary>
        /// Updates a parent node's checked state based on its children.
        /// Uses tri-state logic: unchecked (no children checked), checked (all checked),
        /// or indeterminate (some checked) shown via ForeColor.
        /// </summary>
        private void UpdateParentNodeCheckState(TreeNode parentNode)
        {
            if (parentNode == null)
                return;

            ApplyTriStateToNode(parentNode);

            // Recursively update grandparent
            UpdateParentNodeCheckState(parentNode.Parent);
        }

        /// <summary>
        /// Applies tri-state checkbox logic to a single node based on its children's states.
        /// Sets checked state and ForeColor (gray for partial selection).
        /// </summary>
        private void ApplyTriStateToNode(TreeNode node)
        {
            if (node.Nodes.Count == 0)
                return;

            int checkedCount = 0;
            int totalCount = node.Nodes.Count;

            foreach (TreeNode child in node.Nodes)
            {
                if (child.Checked)
                    checkedCount++;
            }

            // Temporarily disable AfterCheck event to prevent recursion
            var treeView = node.TreeView;
            if (treeView != null)
            {
                treeView.AfterCheck -= node_AfterCheck;
                try
                {
                    if (checkedCount == 0)
                    {
                        node.Checked = false;
                        node.ForeColor = treeView.ForeColor; // Normal color
                    }
                    else if (checkedCount == totalCount)
                    {
                        node.Checked = true;
                        node.ForeColor = treeView.ForeColor; // Normal color
                    }
                    else
                    {
                        // Partial selection - show as checked with different color to indicate mixed state
                        node.Checked = true;
                        node.ForeColor = Color.Gray; // Mixed state indicator
                    }
                }
                finally
                {
                    treeView.AfterCheck += node_AfterCheck;
                }
            }
        }

        /// <summary>
        /// Updates all parent nodes in a tree to reflect their children's check states.
        /// Call this after programmatically checking/unchecking child nodes.
        /// </summary>
        public void UpdateAllParentNodeCheckStates(TreeView treeView)
        {
            foreach (TreeNode rootNode in treeView.Nodes)
            {
                UpdateParentNodesRecursive(rootNode);
            }
        }

        private void UpdateParentNodesRecursive(TreeNode node)
        {
            // First, recurse to update children
            foreach (TreeNode child in node.Nodes)
            {
                UpdateParentNodesRecursive(child);
            }

            // Then update this node if it has children
            ApplyTriStateToNode(node);
        }

        private static void CheckNodes(TreeView treeView, ICollection<string> checkedNames)
        {
            foreach (TreeNode childNode in treeView.Nodes)
            {
                UncheckNodes(childNode);
                CheckNodes(childNode, checkedNames);
            }
        }

        private static void CheckNodes(TreeNode node, ICollection<string> checkedNames)
        {
            if (checkedNames.Contains(node.Text))
                node.Checked = true;

            foreach (TreeNode childNode in node.Nodes)
                CheckNodes(childNode, checkedNames);
        }

        private static void UncheckNodes(TreeNode node)
        {
            node.Checked = false;
            foreach (TreeNode childNode in node.Nodes)
                UncheckNodes(childNode);
        }

        private string GetCheckedNodes(TreeView treeView)
        {
            var names = new StringBuilder();
            foreach (TreeNode childNode in treeView.Nodes)
                GetCheckedNodes(childNode, names);
            return names.Length > 0 ? names.ToString(1, names.Length - 1) : String.Empty;
        }

        private void GetCheckedNodes(TreeNode node, StringBuilder names)
        {
            if (node.Checked)
            {
                names.Append(",");
                names.Append(node.Text);
            }

            foreach (TreeNode childNode in node.Nodes)
                GetCheckedNodes(childNode, names);
        }

        public void EnableButtonSelectFailedTests(bool hasFailures)
        {
            buttonSelectFailedTestsTab.Enabled = buttonSelectFailedTestsTab.Visible = hasFailures;
            buttonSelectFailedOutputTab.Enabled = buttonSelectFailedOutputTab.Visible = hasFailures;
        }

        #endregion Tree support

        #region Accessors

        public ToolStripMenuItem AccessInternet             { get { return accessInternet; } }
        public TextBox          BranchUrl                   { get { return branchUrl; } }
        public CheckBox         Build32                     { get { return build32; } }
        public CheckBox         Build64                     { get { return build64; } }
        public TextBox          BuildRoot                   { get { return buildRoot; } }
        public RadioButton      BuildTrunk                  { get { return buildTrunk; } }
        public Button           ButtonDeleteBuild           { get { return buttonDeleteBuild; } }
        public Button           ButtonOpenLog               { get { return buttonOpenLog; } }
        public Button           ButtonViewLog               { get { return buttonViewLog; } }
        public ComboBox         ComboOutput                 { get { return comboBoxOutput; } }
        public ComboBox         ComboRunStats               { get { return comboBoxRunStats; } }
        public ComboBox         ComboRunStatsCompare        { get { return comboBoxRunStatsCompare; } }
        public CommandShell     CommandShell                { get { return commandShell; } }
        public DataGridView     DataGridRunStats            { get { return dataGridRunStats; } }
        public Button           DeleteNightlyTask           { get { return buttonDeleteNightlyTask; } }
        public RichTextBox      ErrorConsole                { get { return errorConsole; } }
        public ComboBox         FormsLanguage               { get { return formsLanguage; } }
        public DataGridView     FormsGrid                   { get { return formsGrid; } }
        public ToolStripLabel   FormsSeenPercent            { get { return labelFormsSeenPercent; } }
        public ZedGraphControl  GraphDuration               { get { return graphDuration; } }
        public ZedGraphControl  GraphFailures               { get { return graphFailures; } }
        public ZedGraphControl  GraphMemory                 { get { return graphMemory; } }
        public ZedGraphControl  GraphMemoryHistory          { get { return graphMemoryHistory; } }
        public ZedGraphControl  GraphTestsRun               { get { return graphTestsRun; } }
        public Label            LabelDuration               { get { return labelDuration; } }
        public Label            LabelFailures               { get { return labelFailures; } }
        public Label            LabelLeaks                  { get { return labelLeaks; } }
        public Label            LabelSpecifyPath            { get { return labelSpecifyPath; } }
        public Label            LabelTestsRun               { get { return labelTestsRun; } }
        public TextBox          NightlyBranchUrl            { get { return nightlyBranchUrl; } }
        public RadioButton      NightlyBuildTrunk           { get { return nightlyBuildTrunk; } }
        public DomainUpDown     NightlyBuildType            { get { return nightlyBuildType; } }
        public Button           NightlyDeleteRun            { get { return nightlyDeleteRun; } }
        public NumericUpDown    NightlyDuration             { get { return nightlyDuration; } }
        public CheckBox         NightlyExit                 { get { return nightlyExit; } }
        public Label            NightlyLabelDuration        { get { return nightlyLabelDuration; } }
        public Label            NightlyLabelFailures        { get { return nightlyLabelFailures; } }
        public Label            NightlyLabelLeaks           { get { return nightlyLabelLeaks; } }
        public Label            NightlyLabelTestsRun        { get { return nightlyLabelTestsRun; } }
        public ZedGraphControl  NightlyGraphMemory          { get { return nightlyGraphMemory; } }
        public CheckBox         NightlyRunIndefinitely      { get { return nightlyRunIndefinitely; } }
        public Label            NightlyRoot                 { get { return nightlyRoot; } }
        public ComboBox         NightlyRunDate              { get { return nightlyRunDate; } }
        public ComboBox         NightlyRunType              { get { return nightlyRunType; } }
        public DateTimePicker   NightlyStartTime            { get { return nightlyStartTime; } }
        public Label            NightlyTestName             { get { return nightlyTestName; } }
        public WindowThumbnail  NightlyThumbnail            { get { return nightlyThumbnail; } }
        public Button           NightlyViewLog              { get { return nightlyViewLog; } }
        public bool             NightlyMemoryGraphType      { get { return radioNightlyMemory.Checked; } }
        public RadioButton      NukeBuild                   { get { return nukeBuild; } }
        public CheckBox         Offscreen                   { get { return offscreen; } }
        public ComboBox         OutputJumpTo                { get { return outputJumpTo; } }
        public SplitContainer   OutputSplitContainer        { get { return outputSplitContainer; } }
        public CheckBox         Pass0                       { get { return pass0; } }
        public CheckBox         Pass1                       { get { return pass1; } }
        public RadioButton      ModeTutorialsCoverShots     { get { return modeTutorialsCoverShots; } }
        public TextBox          PauseStartingScreenshot           { get { return pauseStartingScreenshot; } }
        public RadioButton      PauseTutorialsScreenShots   { get { return pauseTutorialsScreenShots; } }
        public NumericUpDown    PauseTutorialsSeconds       { get { return pauseTutorialsSeconds; } }
        public RadioButton      QualityChooseTests          { get { return qualityChooseTests; } }
        public TabPage          QualityPage                 { get { return tabQuality; } }
        public NumericUpDown    QualityPassCount            { get { return qualityPassCount; } }
        public RadioButton      QualityPassDefinite         { get { return qualityPassDefinite; } }
        public Label            QualityTestName             { get { return qualityTestName; } }
        public CheckBox         QualityRunSmallMoleculeVersions { get { return qualityRunSmallMoleculeVersions; } }
        public WindowThumbnail  QualityThumbnail            { get { return qualityThumbnail; } }
        public bool             QualityMemoryGraphType      { get { return radioQualityMemory.Checked; } }
        public Button           RunBuild                    { get { return runBuild; } }
        public CheckBox         RunBuildVerificationTests   { get { return runBuildVerificationTests; } }
        public Button           RunForms                    { get { return runForms; } }
        public ComboBox         RunTestMode                 { get { return runMode; } }
        public RadioButton      RunIndefinitely             { get { return runIndefinitely; } }
        public NumericUpDown    RunLoopsCount               { get { return runLoopsCount; } }
        public Button           RunNightly                  { get { return runNightly; } }
        public RadioButton      RunParallel                 { get { return runParallel; } }
        public CheckBox         RunCoverage                 { get { return coverageCheckbox; } }
        public NumericUpDown    RunParallelWorkerCount      { get { return parallelWorkerCount; } }
        public Button           RunQuality                  { get { return runQuality; } }
        public Button           RunTests                    { get { return runTests; } }
        public Button           RunTutorials                { get { return runTutorials; } }
        public CheckBox         ShowFormNames               { get { return showFormNames; } }
        public CheckBox         ShowFormNamesTutorial       { get { return showFormNamesTutorial; } }
        public ComboBox         TestSet                     { get { return testSet; } }
        public RadioButton      SkipCheckedTests            { get { return skipCheckedTests; } }
        public CheckBox         StartSln                    { get { return startSln; } }
        public TabControl       Tabs                        { get { return tabs; } }
        public CheckBox         TestsRunSmallMoleculeVersions { get {  return testsRunSmallMoleculeVersions;} }
        public CheckBox         TestsRandomize              { get { return randomize; } }
        public CheckBox         TestsRecordAuditLogs        { get { return recordAuditLogs; } }
        public ComboBox         TestsRepeatCount            { get { return repeat; } }
        public MyTreeView       TestsTree                   { get { return testsTree; } }
        public CheckBox         TestsChinese                { get { return testsChinese; } }
        public CheckBox         TestsEnglish                { get { return testsEnglish; } }
        public CheckBox         TestsFrench                 { get { return testsFrench; } }
        public CheckBox         TestsJapanese               { get { return testsJapanese; } }
        public CheckBox         TestsRussian                { get { return testsRussian; } }
        public CheckBox         TestsGerman                 { get { return testsGerman; } }
        public CheckBox         TestsSpanish                { get { return testsSpanish; } }
        public CheckBox         TestsTurkish                { get { return testsTurkish; } }
        public RadioButton      TutorialsDemoMode           { get { return tutorialsDemoMode; } }
        public ComboBox         TutorialsLanguage           { get { return tutorialsLanguage; } }
        public MyTreeView       TutorialsTree               { get { return tutorialsTree; } }
        public RadioButton      UpdateBuild                 { get { return updateBuild; } }

        #endregion Accessors

        #region Control events

        private void comboBoxOutput_SelectedIndexChanged(object sender, EventArgs e)
        {
            _tabOutput.ClearErrors();
            commandShell.Load(GetSelectedLog(comboBoxOutput), comboBoxOutput.SelectedIndex == 0,() => _tabOutput.LoadDone());
        }

        private void buttonOpenOutput_Click(object sender, EventArgs e)
        {
            OpenSelectedLog(comboBoxOutput);
        }

        private void buttonDeleteBuild_Click(object sender, EventArgs e)
        {
            _tabBuild.DeleteBuild();
        }

        private void buttonBrowseBuild_Click(object sender, EventArgs e)
        {
            _tabBuild.BrowseBuild();
        }

        private void nightlyBrowseBuild_Click(object sender, EventArgs e)
        {
            _tabNightly.BrowseBuild();
        }

        private void comboRunDate_SelectedIndexChanged(object sender, EventArgs e)
        {
            _tabNightly.RunDateChanged();
        }

        private void buttonOpenLog_Click(object sender, EventArgs e)
        {
            ShowOutput();
        }

        private void buttonDeleteRun_Click(object sender, EventArgs e)
        {
            _tabNightly.DeleteRun();
        }

        private void selectBuild_Click(object sender, EventArgs e)
        {
            SelectBuild((BuildDirs) selectBuildMenuItem.DropDownItems.IndexOf((ToolStripMenuItem)sender));
            // The test tree is loaded from the selected build dir, so reload it when the user switches
            // builds (net472 always read from a fixed ExeDir, so this was previously unnecessary).
            StartBackgroundLoadTestSet();
        }

        private void selectBuildMenuOpening(object sender, EventArgs e)
        {
            FindBuilds();
        }

        private void commandShell_MouseClick(object sender, MouseEventArgs e)
        {
            _tabOutput.CommandShellMouseClick();
        }

        private void errorConsole_SelectionChanged(object sender, EventArgs e)
        {
            if (_tabOutput != null)
                _tabOutput.ErrorSelectionChanged();
        }

        private void SkylineTesterWindow_Move(object sender, EventArgs e)
        {
            if (WindowState == FormWindowState.Normal)
                Settings.Default.WindowLocation = Location;
            Settings.Default.WindowMaximized =
                (WindowState == FormWindowState.Maximized);
        }

        private void SkylineTesterWindow_Resize(object sender, EventArgs e)
        {
            if (WindowState == FormWindowState.Normal)
                Settings.Default.WindowSize = Size;
            Settings.Default.WindowMaximized =
                (WindowState == FormWindowState.Maximized);
        }

        private void findTestToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using (var findWindow = new FindWindow())
            {
                if (findWindow.ShowDialog() != DialogResult.OK)
                    return;
                _findText = findWindow.FindText;
            }

            _findPosition = 0;
            findNextToolStripMenuItem_Click(null, null);
        }

        private void findNextToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_findText == null)
            {
                findTestToolStripMenuItem_Click(null, null);
                return;
            }

            if (_findPosition >= 0)
                _findPosition = _tabs[_previousTab].Find(_findText, _findPosition);

            if (_findPosition == -1)
                MessageBox.Show(this, "Couldn't find \"{0}\"".With(_findText));
        }

        public int FindOutput(string text, int position)
        {
            _tabOutput.AfterLoad = () =>
            {
                _findPosition = _tabOutput.Find(text, position);
            };
            ShowOutput();
            return 0;
        }

        private void buttonDeleteNightlyTask_Click(object sender, EventArgs e)
        {
            using (TaskService ts = new TaskService())
            {
                ts.RootFolder.DeleteTask(TabNightly.NIGHTLY_TASK_NAME, false);
            }
            buttonDeleteNightlyTask.Enabled = false;
        }

        private void buttonNow_Click(object sender, EventArgs e)
        {
            nightlyStartTime.Value = DateTime.Now;
        }

        private void outputJumpTo_SelectedIndexChanged(object sender, EventArgs e)
        {
            _tabOutput.JumpTo(outputJumpTo.SelectedIndex);
        }

        private void outputJumpTo_Click(object sender, EventArgs e)
        {
            _tabOutput.PrepareJumpTo();
        }

        private void formsGrid_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex > 1)
                return;

            // If there is an active run, stop it and then restart.
            bool restart = _runningTab != null;
            if (restart && !ReferenceEquals(_runningTab, _tabForms))
            {
                MessageBox.Show(this,
                    "Tests are running in a different tab. Click Stop before showing forms.");
                return;
            }

            _restart = restart;

            if (e.ColumnIndex == 1)
            {
                var testLink = formsGrid.Rows[e.RowIndex].Cells[1].Value;
                if (testLink != null)
                {
                    var testName = testLink.ToString();
                    for (int i = 0; i < formsGrid.RowCount; i++)
                    {
                        var thisTest = formsGrid.Rows[i].Cells[1].Value;
                        if (thisTest != null)
                            formsGrid.Rows[i].Selected = (thisTest.ToString() == testName);
                    }
                }
            }

            // Start new run.
            RunOrStopByUser();
        }

        private void formsGrid_CellEndEdit(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 2)
                return;

            int value;
            int.TryParse(formsGrid.Rows[e.RowIndex].Cells[2].Value.ToString(), out value);
            formsGrid.Rows[e.RowIndex].Cells[2].Value = value;
        }

        private void clearSeenButton_Click(object sender, EventArgs e)
        {
            FormSeen.Clear();
            _tabForms.UpdateForms();
        }

        private void formsGrid_SelectionChanged(object sender, EventArgs e)
        {
            labelSelectedFormsCount.Text = formsGrid.SelectedRows.Count + " selected";
        }

        private void comboBoxRunStats_SelectedIndexChanged(object sender, EventArgs e)
        {
            _tabRunStats.Process(GetSelectedLog(comboBoxRunStats), GetSelectedLog(comboBoxRunStatsCompare));
        }

        private void radioQualityMemory_CheckedChanged(object sender, EventArgs e)
        {
            _tabQuality.UpdateGraph();
        }

        private void radioQualityHandles_CheckedChanged(object sender, EventArgs e)
        {
            _tabQuality.UpdateGraph();
        }

        private void radioNightlyMemory_CheckedChanged(object sender, EventArgs e)
        {
            _tabNightly.UpdateGraph();
        }

        private void radioNightlyHandles_CheckedChanged(object sender, EventArgs e)
        {
            _tabNightly.UpdateGraph();
        }

        private void ShowDiff(string path, string path2)
        {
            var tGitDiffFiles = "/command:diff /path:" + path + " /path2:" + path2;
            Process.Start("TortoiseGitProc.exe", tGitDiffFiles);
        }

        private string GetPathForLanguage(string formName, string languageName)
        {
            string skylineDir = Path.GetFullPath(Path.Combine(ExeDir, @"..\..\.."));
            string fileName = GetFileForLanguage(formName, languageName);
            var files =  Directory.GetFiles(skylineDir, fileName, SearchOption.AllDirectories);
            if (files.Length == 0)
            {
                string commonDir = Path.GetFullPath(Path.Combine(skylineDir, @"..\Shared\Common"));
                files = Directory.GetFiles(commonDir, fileName, SearchOption.AllDirectories);
                if (files.Length == 0)
                    return String.Empty;
            }

            return files[0];
        }

        private string GetFileForLanguage(string formName, string languageName)
        {
            if (Equals(languageName, "English"))
                return formName + ".resx";
            if (Equals(languageName, "Chinese"))
                return formName + ".zh-CHS.resx";
            if (Equals(languageName, "Japanese"))
                return formName + ".ja.resx";
            if (Equals(languageName, "Russian"))
                return formName + ".ru.resx";
            if (Equals(languageName, "German"))
                return formName + ".de.resx";
            if (Equals(languageName, "French"))
                return formName + ".fr.resx";
            if (Equals(languageName, "Spanish"))
                return formName + ".es.resx";
            return null;
        }

        private void diffButton_Click(object sender, EventArgs e)
        {
            var formName = formsGrid.CurrentRow?.Cells[0].Value.ToString();

            if (formName != null && formName.Contains("."))
                formName = formName.Substring(0, formName.IndexOf(".", StringComparison.Ordinal));

            if (formName != null)
            {
                ShowDiff(GetPathForLanguage(formName, formsLanguage.SelectedItem.ToString()),
                    GetPathForLanguage(formName, formsLanguageDiff.SelectedItem.ToString()));
            }
        }

        private void PopulateFormsLanguageDiff(string language)
        {
            var listLanguages = new List<string> { "English", "Chinese", "Japanese", "Russian", "German", "French", "Spanish" };
            listLanguages.Remove(language);
            if (Equals(language, "English"))
                listLanguages.Insert(0, string.Empty);
            if (!formsLanguageDiff.Enabled)
                formsLanguageDiff.Enabled = true;
            formsLanguageDiff.Items.Clear();
            formsLanguageDiff.Items.AddRange(listLanguages.ToArray());
            if (!Equals(language, "English"))
            {
                formsLanguageDiff.SelectedItem = "English";
                diffButton.Enabled = true;
            }
            else
            {
                diffButton.Enabled = false;
            }
        }

        private void formsLanguage_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (Equals(formsLanguage.SelectedItem.ToString(), "French") || Equals(formsLanguage.SelectedItem.ToString(), "Turkish"))
            {
                formsLanguageDiff.Items.Clear();
                formsLanguageDiff.Enabled = false;
                diffButton.Enabled = false;
            }
            else
            {
                PopulateFormsLanguageDiff(formsLanguage.SelectedItem.ToString());
            }
        }

        private void formsLanguageDiff_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (formsLanguageDiff.SelectedItem.ToString() == "")
                diffButton.Enabled = false;
            else
                diffButton.Enabled = true;
        }

        private string[] GetChangedFileList()
        {
            var skylineDir = Path.GetFullPath(Path.Combine(ExeDir, @"..\..\.."));
            var procStartInfo = new ProcessStartInfo("cmd", "/c " + skylineDir + " & git diff --name-only");

            procStartInfo.RedirectStandardOutput = true;
            procStartInfo.UseShellExecute = false;
            procStartInfo.CreateNoWindow = true;
            var cmd = new Process();
            cmd.StartInfo = procStartInfo;
            cmd.Start();

            var changedFiles = cmd.StandardOutput.ReadToEnd();
            return changedFiles.Split(new[] {"\r\n", "\r", "\n"}, StringSplitOptions.None);
        }

        private static string GetFileName(string file)
        {
            var fileName = Path.GetFileName(file);
            return fileName.Substring(0, fileName.IndexOf(".", StringComparison.Ordinal));
        }

        private void showChangedFiles_CheckedChanged(object sender, EventArgs e)
        {
            var changedFilesArray = GetChangedFileList();

            if (showChangedFiles.Checked)
            {
                foreach (DataGridViewRow row in formsGrid.Rows)
                {
                    var formNoExt = row.Cells[0].Value.ToString().Split('.')[0];

                    foreach (var file in changedFilesArray)
                    {
                        if (!Equals(file, ""))
                        {
                            var filename = GetFileName(file);
                            if (Equals(formNoExt, filename))
                            {
                                row.Visible = true;
                                break;
                            }
                            else
                            {
                                row.Visible = false;
                            }
                        }
                    }
                }
                formsGrid.Update();
                formsGrid.Refresh();
            }
            else
            {
                foreach (DataGridViewRow row in formsGrid.Rows)
                {
                    row.Visible = true;
                }
                formsGrid.Update();
                formsGrid.Refresh();
            }
        }

        private void comboTestSet_SelectedValueChanged(object sender, EventArgs e)
        {
            StartBackgroundLoadTestSet();
        }

        private void buttonRunStatsExportCSV_Click(object sender, EventArgs e)
        {
            _tabRunStats.ExportCSV();
        }

        public void UpdateTestTabControls()
        {
            runSerial_CheckedChanged(null, null);
        }

        private void runSerial_CheckedChanged(object sender, EventArgs e)
        {
            labelParallelOffscreenHint.Location = Offscreen.Location;
            Offscreen.Visible = runSerial.Checked; // Everything happens offscreen in parallel tests, so don't offer the option if we're not serial mode
            labelParallelOffscreenHint.Visible = !Offscreen.Visible;

            if (runSerial.Checked)
            {
                coverageCheckbox.Checked = false;
                coverageCheckbox.Enabled = false;
            }
            else
            {
                coverageCheckbox.Enabled = true;
                runMode.SelectedItem = "Test";  // Only Test mode supported in parallel testing
            }
        }

        private void coverageCheckbox_CheckedChanged(object sender, EventArgs e)
        {
            if (coverageCheckbox.Checked)
            {
                runSerial.Enabled = false;
                runParallel.Checked = true;
            }
            else
            {
                runSerial.Enabled = true;
            }
        }

        private void runMode_SelectedIndexChanged(object sender, EventArgs e)
        {
            // Adjust settings to match the mode
            var runModeTest = RunTestMode.SelectedItem.ToString();
            bool offScreenEnabled = true;
            bool translationLanguagesOnly = false;
            if (!Equals(runModeTest, "Test"))
            {
                runSerial.Checked = true;
                bool isRunQuality = Equals(runModeTest, "Quality");
                if (!isRunQuality)
                    testSet.SelectedItem = "Tutorial tests";
                if (isRunQuality || Equals(runModeTest, "Demo"))
                    runIndefinitely.Checked = true;
                else // Screenshots, Auto-Screenshots, Covershot
                {
                    runLoops.Checked = true;
                    runLoopsCount.Text = 1.ToString();
                    Offscreen.Checked = false;  // Can't do screenshots offscreen
                    offScreenEnabled = false;
                    translationLanguagesOnly = true;
                }
            }

            TestsFrench.Enabled = TestsTurkish.Enabled = !translationLanguagesOnly;
            if (translationLanguagesOnly)
                TestsFrench.Checked = TestsTurkish.Checked = false;
            Offscreen.Enabled = offScreenEnabled;
        }

        #endregion Control events

        private void SkylineTesterWindow_KeyDown(object sender, KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.F5:
                    if (e.Shift)
                        Stop();
                    else
                        Run();
                    e.Handled = true;
                    break;
            }
        }
    }
}

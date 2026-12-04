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
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using TestRunnerLib;
using ZedGraph;
using Timer = System.Windows.Forms.Timer;

namespace SkylineTester
{
    partial class SkylineTesterWindow
    {
        public void RunByTimer(TabBase fromTab)
        {
            RunUI(() => Run(fromTab));
        }

        private void RunOrStopByUser()
        {
            // Stop running task.
            if (_runningTab != null && (_runningTab.IsRunning() || _runningTab.IsWaiting()))
            {
                // StopByUser disables the buttons before it kills anything. Stopping is otherwise
                // asynchronous - _runningTab is not cleared until Done() - and until then this same
                // button means Run again, which is how a nine-hour log was lost.
                if (StopByUser())
                    AcceptButton = DefaultButton;   // Only change if the stop is successful
                return;
            }

            // Only on the path a person started. Run(TabBase) is also reached unattended -
            // SkylineNightly launching a .skytr, the run-again timer, and the restart after a
            // failure - and a modal prompt on any of those hangs the pass with nobody to answer
            // it. A dialog is not an exception, so no catch around the detection would help.
            OfferToStopLeftoverWorkers();

            Run();
        }

        private void Run()
        {
            Run(null);
        }

        private void Run(TabBase fromTab)
        {
            commandShell.ClearLog();

            // Prepare to start task.
            _runningTab = fromTab ?? _tabs[tabs.SelectedIndex];
            if (!_runningTab.Run())
                _runningTab = null;
            if (_runningTab == null)    // note: may be cleared by Run() (e.g., Cancel in DeleteWindow)
                return;

            // A restart can arrive while a "Stopped" hold is still pending; drop it so the button
            // is not restored to "&Run" a second into the run that just started.
            CancelStoppedTimer();
            _stoppingByUser = false;
            foreach (var runButton in _runButtons)
            {
                runButton.Text = "&Stop";
                runButton.Enabled = true;
            }
            buttonStop.Enabled = true;
            EnableButtonSelectFailedTests(false); // Until we have failures to select
            AcceptButton = null;

            // Update elapsed time display.
            ResetElapsedTime();
            commandShell.RunStartTime = _runStartTime;
            if (_runTimer != null)
            {
                _runTimer.Stop();
                _runTimer.Dispose();
            }
            _runTimer = new Timer { Interval = 1000 };
            _runTimer.Tick += (s, a) =>
            {
                var elapsedTime = RunElapsedTime;
                statusRunTime.Text = "{0}:{1:D2}:{2:D2}".With(elapsedTime.Hours, elapsedTime.Minutes, elapsedTime.Seconds);
            };
            _runTimer.Start();
        }

        /// <summary>
        /// Tells the user about worker containers left running by an earlier run, and offers to stop
        /// them before this run starts.
        /// <para>No run of THIS window has started yet, so these belong to something else. Usually
        /// that is an earlier run of ours stopped before it could clean up, but it can also be a run
        /// in progress from another checkout on the same machine - containers are listed by image,
        /// which cannot tell those apart. Hence a prompt rather than a silent kill, and wording that
        /// does not claim more than that.</para>
        /// <para>They are invisible to a developer - they are containers, so they are not in the task
        /// bar and nothing reports them - while holding the mounted checkout open, which wedges a
        /// later build with a file lock that names vmwp.exe rather than anything recognizable.</para>
        /// <para>This exists because one exit cannot be cleaned up from inside the process that
        /// leaked: stopping a run kills TestRunner outright, which runs no teardown of any kind. The
        /// next run is the first moment anything is in a position to notice, and a person is here to
        /// ask.</para>
        /// </summary>
        private void OfferToStopLeftoverWorkers()
        {
            IList<string> leftovers;
            try
            {
                // Fully qualified: "RunTests" alone binds to the Run Tests button on this window.
                leftovers = TestRunnerLib.RunTests.GetRunningWorkerNames().ToList();
            }
            catch (Exception)
            {
                // Docker absent, not running, or wedged. Never block a run that may not need it at all
                // - most runs are not parallel, and this is a convenience, not a gate.
                return;
            }

            if (leftovers.Count == 0)
                return;

            var message = string.Join(Environment.NewLine,
                string.Format("There are {0} test worker containers running that this run did not start.",
                    leftovers.Count),
                string.Empty,
                string.Join(Environment.NewLine, leftovers),
                string.Empty,
                "They are probably left over from an earlier run that was stopped before it could clean",
                "up. They hold the source directory open and can make a later build fail with a file lock.",
                string.Empty,
                "Check that no other test run is using them - they are listed by image, so a run from",
                "another checkout on this machine would appear here too.",
                string.Empty,
                "Stop them now?");

            if (MessageBox.Show(this, message, "Leftover test workers",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }

            try
            {
                TestRunnerLib.RunTests.KillWorkers(leftovers);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not stop the leftover workers: " + ex.Message, "Leftover test workers",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Can be either Run or Stop to the user, because the text is changed once something is running
        /// </summary>
        private void RunOrStop_Clicked(object sender, EventArgs e)
        {
            // Used only in the nightly tab to invoke an immediate nightly run
            ShiftKeyPressed = (ModifierKeys == Keys.Shift);

            RunOrStopByUser();

            ShiftKeyPressed = false;
        }

        /// <summary>
        /// Select failed tests from current run, deselecting others
        /// </summary>
        private void SelectFailedTests(object sender, EventArgs e)
        {
            _tabTests.SetTests(_tabOutput.FailedTests);
        }

        /// <summary>
        /// Allow the Tests tab to run the Quality tab without the overhead of loading the last log.
        /// </summary>
        public void RunQualityFromTestsTab()
        {
            LoadSummary();

            _runningTab = _tabQuality;
            _tabQuality.RunFromTestsTab();
            tabs.SelectTab(tabQuality);
        }

        public TimeSpan RunElapsedTime
        {
            get { return DateTime.UtcNow - _runStartTime; }  // Use UtcNow to avoid hiccups with tests running during DST changeover
        }

        public void ResetElapsedTime()
        {
            _runStartTime = DateTime.UtcNow; // Use UtcNow to avoid hiccups with tests running during DST changeover
        }

        public void StopByTimer()
        {
            // Make sure the stop happens on the UI thread
            RunUI(Stop);
        }

        public bool StopByUser()
        {
            if (IsNightlyRun()) // Ask for confirmation if user clicked Stop during a SkylineNightly run (sender is null for programatic shutdown)
            {
                var message =
                    "The currently running tests are part of a SkylineNightly run. Are you sure you want to end all tests and close SkylineTester?  No report will be sent to the server if you do.";
                if (MessageBox.Show(message, Text, MessageBoxButtons.OKCancel) != DialogResult.OK)
                {
                    return false;
                }
                Program.UserKilledTestRun = true;
            }

            // The confirmation above pumps the message loop, so the run can finish and Done() can
            // run while it is up. Without this the buttons would be disabled for a run that no
            // longer exists, with no Done() left to restore them, and Stop() would dereference a
            // null _runningTab.
            if (_runningTab == null)
                return false;

            // Before Stop(), not after: Cancel() kills the process tree on this thread and takes
            // long enough to see, and until it returns the button is still live and still reads
            // "Stop". Every caller of StopByUser gets this, including the Output tab's own button.
            ShowStopInProgress();

            Stop();

            return true;
        }

        private void Stop()
        {
            _runningTab.Cancel();
        }

        private void Stop_Clicked(object sender, EventArgs e)
        {
            StopByUser();
        }

        public void Done()
        {
            _runningTab = null;

            if (_stoppingByUser)
                ShowStopped();      // Holds a disabled "Stopped" briefly, then restores "&Run"
            else
                ShowReadyToRun();
            buttonStop.Enabled = false;
            AcceptButton = DefaultButton;

            if (_runTimer != null)
            {
                _runTimer.Stop();
                _runTimer.Dispose();
                _runTimer = null;
            }

            SetStatus();

            if (_restart)
            {
                _restart = false;
                Run();
            }
        }

        private bool _stoppingByUser;
        private Timer _stoppedTimer;

        /// <summary>
        /// Disables the Run/Stop buttons and shows "Stopping..." for the window between a stop
        /// request and <see cref="Done"/>, during which the toggle would otherwise start a new run.
        /// </summary>
        private void ShowStopInProgress()
        {
            _stoppingByUser = true;
            CancelStoppedTimer();
            foreach (var runButton in _runButtons)
            {
                runButton.Text = "Stopping...";
                runButton.Enabled = false;
                runButton.Update();     // Paint now - the caller is about to block killing processes
            }
            buttonStop.Enabled = false;
            buttonStop.Update();
        }

        /// <summary>
        /// Holds a disabled "Stopped" for a second so the click that ended the run is visibly
        /// finished before the same button can start another one.
        /// </summary>
        private void ShowStopped()
        {
            foreach (var runButton in _runButtons)
            {
                runButton.Text = "Stopped";
                runButton.Enabled = false;
            }

            CancelStoppedTimer();
            _stoppedTimer = new Timer { Interval = 1000 };
            _stoppedTimer.Tick += (s, a) => ShowReadyToRun();
            _stoppedTimer.Start();
        }

        private void ShowReadyToRun()
        {
            CancelStoppedTimer();
            _stoppingByUser = false;
            foreach (var runButton in _runButtons)
            {
                runButton.Text = "&Run";
                runButton.Enabled = true;
            }
        }

        private void CancelStoppedTimer()
        {
            if (_stoppedTimer == null)
                return;
            _stoppedTimer.Stop();
            _stoppedTimer.Dispose();
            _stoppedTimer = null;
        }

        public string GetBuildRoot()
        {
            var root = buildRoot.Text;
            if (!Path.IsPathRooted(root))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), root);
            return root;
        }

        public string GetNightlyRoot()
        {
            var root = nightlyRoot.Text;
            if (!Path.IsPathRooted(root))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), root);
            return root;
        }

        public string GetNightlyBuildRoot()
        {
            var nRoot = GetNightlyRoot();
            // Only use GetBuildRoot() if it's obviously been set by SkylineNightly.exe
            // - in which case it's going to be below GetNightlyRoot()
            if (!string.IsNullOrEmpty(buildRoot.Text) && GetBuildRoot().StartsWith(nRoot) && GetBuildRoot().Contains("SkylineTesterForNightly"))
                return GetBuildRoot();
            return nRoot;
        }

        public string GetMinidumpDir()
        {
            return Path.Combine(GetNightlyRoot(), "Minidumps");
        }

        public string GetLogsDir()
        {
            return Path.Combine(GetNightlyRoot(), "Logs");
        }

        public DirectoryInfo GetSkylineDirectory(string startDirectory)
        {
            string skylinePath = startDirectory;
            var skylineDirectory = skylinePath != null ? new DirectoryInfo(skylinePath) : null;
            while (skylineDirectory != null && skylineDirectory.Name != "Skyline")
                skylineDirectory = skylineDirectory.Parent;
            return skylineDirectory;
        }

        /// <param name="args">TestRunner command line arguments</param>
        /// <param name="environment">NAME=VALUE environment variables for each TestRunner process, or null</param>
        public void AddTestRunner(string args, IList<string> environment = null)
        {
            // Screenshot modes (pause=-1 manual, -2 cover shot, -3 auto) run system-DPI-aware, like
            // shipping Skyline, so screenshots at a display scale above 100% are rendered at that
            // scale instead of stretched from 96 DPI
            if (Regex.IsMatch(args, @"\bpause=-\d") && !args.Contains("dpiaware="))
                args += " dpiaware=on";

            // Running tests needs a build directory that contains TestRunner.exe. Nothing is staged
            // after a clean build, so fall back to the directory the staging step below will create
            // rather than refusing: demanding a staged directory in order to stage one is a deadlock
            // a developer cannot get out of except by running something else first.
            var selectedBuildDir = GetRunBuildDir();
            if (string.IsNullOrEmpty(selectedBuildDir))
            {
                ReportOrShow(string.Join(Environment.NewLine,
                    "No Skyline build containing TestRunner.exe was found, and none could be staged.",
                    string.Empty,
                    "Build the solution in " + PreferredConfiguration() +
                    ", the configuration this program was built as, or use the Build menu to select a build directory."));
                return;
            }

            // Tests run from a staged directory, not from what the IDE just built, so stage first.
            // Queued ahead of the test commands below so it streams progress to the log; running
            // stale binaries silently is how a fixed bug keeps "reproducing".
            if (!AddStagingCommand(selectedBuildDir))
                return;

            //MemoryChartWindow.Start("TestRunnerMemory.log");
            TestsRun = 0;
            if (Directory.Exists(_resultsDir))
                Try.Multi<Exception>(() => Directory.Delete(_resultsDir, true), 4, false);
            // Don't delete config files when pausing for screenshots
            if (!args.Contains("pause=") || args.Contains("pause=0"))
                DeleteTestRunnerConfigFiles();

            // The resolved directory, not another lookup: when staging is bootstrapping it,
            // the directory does not exist yet at the time these commands are queued.
            var testRunner = Path.Combine(selectedBuildDir, "TestRunner.exe");
            _testRunnerIndex = new List<int>();

            //
            // Isolate each test in its own testrunner if we're repeating each test individually
            //
            int repeatCount = 0;
            if (args.Contains("repeat="))
            {
                repeatCount = Int32.Parse(args.Split(new[] { "repeat=" }, StringSplitOptions.None)[1].Split(' ')[0]);
            }
            if (repeatCount > 1 && args.Contains("test=\"@"))
            {
                // Pick apart a string like to get at the filename for the list of tests
                // offscreen=True loop=1 repeat=100 language=en-US,fr-FR perftests=on test=\"@I:\\Dev\\bg_trunk\\pwiz_tools\\Skyline\\SkylineTester test list.txt\"
                var argparts = args.Split(new[] { "test=\"@" }, StringSplitOptions.None);
                var newArgs = argparts[0] + argparts[1].Split('\"')[1];
                var tests = File.ReadAllLines(argparts[1].Split('\"')[0]);
                var count = args.Split(new[] {"repeat="}, StringSplitOptions.None)[1].Split(' ')[0];
                CommandShell.Log(string.Format("Running {0} tests {1} times each per language.  Each test will be run in its own TestRunner.exe to minimize cross-test interactions.", tests.Length, count));
                foreach (var test in tests)
                {
                    AddEnvironment(environment);
                    _testRunnerIndex.Add(commandShell.Add(
                        "{0} status=on results={1} {2}{3}",
                        testRunner.Quote(),
                        _resultsDir.Quote(),
                        AccessInternet.Checked ? "internet=on " : "",
                        newArgs + " test=\"" + test + "\""));
                }
            }
            else
            {
                AddEnvironment(environment);
                _testRunnerIndex.Add(commandShell.Add(
                    "{0} status=on results={1} {2}{3}",
                    testRunner.Quote(),
                    _resultsDir.Quote(),
                    AccessInternet.Checked ? "internet=on " : "",
                    args));
            }
        }

        /// <summary>
        /// Queues a "set" command for each variable. Each applies only to the next process.
        /// </summary>
        private void AddEnvironment(IList<string> environment)
        {
            if (environment == null)
                return;
            foreach (var variable in environment)
                commandShell.Add("set {0}", variable);
        }

        /// <summary>
        /// Deletes all TestRunner.exe config folders to avoid user.config corruption
        /// that can cause tests to fail indefinitely until it is cleaned up.
        /// </summary>
        private void DeleteTestRunnerConfigFiles()
        {
            var configsRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "AppData/Local/University_of_Washington");
            foreach (var configDir in Directory.EnumerateDirectories(configsRoot, "TestRunner.exe*"))
            {
                Try.Multi<Exception>(() => Directory.Delete(configDir, true), 4, false);
            }
        }

        public void ClearLog()
        {
            commandShell.ClearLog();
            _tabOutput.ClearErrors();
            _testRunnerIndex = new List<int>(new[] { int.MaxValue });
        }

        public void RunCommands()
        {
            RunningTestName = null;
            commandShell.FinishedOneCommand = () => { RunningTestName = null; };
            commandShell.Run(CommandsDone, Restart);
        }

        public int TestRunnerProcessId
        {
            get
            {
                return (commandShell.NextCommand == _testRunnerIndex.Last() + 1)
                    ? commandShell.ProcessId
                    : 0;
            }
        }

        private List<int> _testRunnerIndex;

        public void Restart()
        {
            commandShell.InsertPause();
            commandShell.NextCommand = 0;
            RunCommands();
        }
        public void CommandsDone(bool success)
        {
            commandShell.RestartCount = 0;
            commandShell.UpdateLog();

            if (commandShell.NextCommand > _testRunnerIndex.Last())
            {
                _testRunnerIndex = new List<int>(new[]{int.MaxValue});

                // Report test results. Resolved the same way the run was, because the UI selection
                // can still read as "no build" here even though the run just staged one.
                var reportBuildDir = GetRunBuildDir();
                if (!string.IsNullOrEmpty(reportBuildDir))
                {
                    var testRunner = Path.Combine(reportBuildDir, "TestRunner.exe");
                    commandShell.NextCommand = commandShell.Add("{0} report={1}", testRunner.Quote(), commandShell.LogFile.Quote());
                    RunCommands();
                    return;
                }
                // No directory to report from: finish normally rather than throwing on the way out
            }

            commandShell.Done(success);

            var runningTab = _runningTab;
            if (runningTab != null && runningTab.Stop(success))
            {
                _runningTab = null;
                runningTab.Stopped();
            }
            if (_runningTab == null)
                Done();
        }

        private IEnumerable<string> GetLanguageNames()
        {
            foreach (var language in GetLanguages())
            {
                // Skip any language discovered in the build dir that has no display-name mapping
                // (e.g. a newly added culture) rather than throwing on First().
                var name = _languageNames
                    .Where(lang => lang.Key.StartsWith(language))
                    .Select(lang => lang.Value)
                    .FirstOrDefault();
                if (name != null)
                    yield return name;
            }
        }

        /// <summary>
        /// Returns the set of languages which should always be present, regardless of the
        /// presence of resource DLLs.
        /// </summary>
        private IEnumerable<string> GetLanguages()
        {
            return (new FindLanguages(GetRunBuildDir(), "en", "fr", "tr").Enumerate());
        }

        public void InitLanguages(ComboBox comboBox)
        {
            string selectedItem = comboBox.SelectedItem != null ? comboBox.SelectedItem.ToString() : null;
            comboBox.Items.Clear();
            var languages = GetLanguageNames().ToList();
            foreach (var language in languages)
                comboBox.Items.Add(language);
            if (selectedItem != null)
                comboBox.SelectedItem = selectedItem;
            if (comboBox.SelectedIndex == -1)
                comboBox.SelectedIndex = 0;
        }

        public string GetCulture(ComboBox comboBox)
        {
            return _languageNames.First(x => x.Value == (string)comboBox.SelectedItem).Key;
        }

        public void RefreshLogs()
        {
            if (Tabs.SelectedTab == tabOutput)
                _tabOutput.Enter();
        }

        public void LoadSummary()
        {
            if (Summary == null)
            {
                var summaryLog = Path.Combine(GetLogsDir(), SummaryLog);
                Summary = new Summary(summaryLog);
            }
        }

        public void InitLogSelector(ComboBox combo, Button openButton = null)
        {
            combo.Items.Clear();
            
            LoadSummary();
            foreach (var run in Summary.Runs)
                AddRun(run, combo);

            if (openButton != null)
                openButton.Enabled = (combo.Items.Count > 0);
        }

        public void AddRun(Summary.Run run, ComboBox combo)
        {
            combo.Items.Insert(0, GetRunDisplayText(run));
        }

        public void UpdateRun(Summary.Run run, ComboBox combo)
        {
            combo.Items[0] = GetRunDisplayText(run);
        }

        private static string GetRunDisplayText(Summary.Run run)
        {
            var text = run.Date.ToString("M/d  h:mm tt");
            if (!string.IsNullOrEmpty(run.Revision))
                text += "    (rev. " + run.Revision + ")";
            return text;
        }

        public string GetSelectedLog(ComboBox combo)
        {
            if (combo.SelectedIndex == -1)
                return null;

            int index = combo.SelectedIndex;
            var text = combo.Items[index].ToString();
            return (Char.IsDigit(text[0]))
                ? Summary.GetLogFile(Summary.Runs[combo.Items.Count - 1 - index])
                : (Equals(text,"none") ? null : DefaultLogFile);
        }

        public void OpenSelectedLog(ComboBox combo)
        {
            var file = GetSelectedLog(combo);
            if (File.Exists(file))
            {
                // UseShellExecute must be explicit: it defaults to true on .NET Framework but
                // FALSE on net8, where Process.Start then tries to CreateProcess the .log itself
                // and throws Win32Exception 193 ("not a valid application for this OS platform")
                // instead of opening it in the associated editor.
                var editLogFile = new Process
                    { StartInfo = { FileName = file, UseShellExecute = true } };
                editLogFile.Start();
            }
        }

        private ZedGraphControl CreateMemoryGraph()
        {
            var graph = InitGraph(LABEL_TITLE_MEMORY);
            graph.IsShowPointValues = true;
            graph.IsZoomOnMouseCenter = true;
            graph.PointValueEvent += GraphOnPointValueEvent;
            graph.MouseDownEvent += GraphOnMouseDownEvent;
            graph.MouseUpEvent += GraphOnMouseUpEvent;
            graph.MouseMoveEvent += GraphOnMouseMoveEvent;
            var pane = graph.GraphPane;
            pane.XAxis.Type = AxisType.Text;
            pane.XAxis.Scale.FontSpec.Family = "Courier New";
            pane.XAxis.Scale.FontSpec.Size = 12;
            pane.XAxis.Scale.Align = AlignP.Outside;
            pane.XAxis.MajorTic.IsAllTics = false;
            pane.XAxis.MinorTic.IsAllTics = false;
            pane.XAxis.Scale.IsVisible = true;
            pane.XAxis.Scale.Format = "#";
            pane.XAxis.Scale.Mag = 0;
            pane.YAxis.IsVisible = true;
            pane.YAxis.Scale.FontSpec.Family = "Courier New";
            pane.YAxis.Scale.FontSpec.Size = 12;
            pane.YAxis.Scale.Align = AlignP.Inside;
            pane.YAxis.MinorTic.IsAllTics = false;
            pane.YAxis.Title.Text = LABEL_UNITS_MEMORY;
            pane.YAxis.Scale.Format = "#";
            pane.YAxis.Scale.Mag = 0;
            pane.Legend.IsVisible = true;
            pane.YAxis.Scale.FontSpec.Angle = 90;
            return graph;
        }

        private bool GraphOnMouseMoveEvent(ZedGraphControl sender, MouseEventArgs e)
        {
            if (sender.GraphPane.FindNearestPoint(new PointF(e.X, e.Y), out _, out _))
                sender.Cursor = Cursors.Hand;
            return false;
        }

        private int _cursorIndex;

        private string GraphOnPointValueEvent(ZedGraphControl sender, GraphPane pane, CurveItem curve, int iPt)
        {
            _cursorIndex = iPt;
            return (string) curve[iPt].Tag;
        }

        private Point _mouseDownLocation;

        private bool GraphOnMouseUpEvent(ZedGraphControl sender, MouseEventArgs mouseEventArgs)
        {
            if (mouseEventArgs.Button == MouseButtons.Left && mouseEventArgs.Location == _mouseDownLocation)
                _tabs[_previousTab].MemoryGraphClick(_cursorIndex);
            return false;
        }

        private bool GraphOnMouseDownEvent(ZedGraphControl sender, MouseEventArgs mouseEventArgs)
        {
            if (mouseEventArgs.Button == MouseButtons.Left && sender.MasterPane.FindPane(mouseEventArgs.Location) != null)
                _mouseDownLocation = mouseEventArgs.Location;
            return false;
        }

        private void InitQuality()
        {
            graphMemory = CreateMemoryGraph();
            graphMemory.ContextMenuBuilder += (s, ms, m, o) => GraphControlOnContextMenuBuilder(_tabQuality, s, ms);
            panelMemoryGraph.Controls.Add(graphMemory);
        }

        public void InitNightly()
        {
            AssignGraph(ref nightlyGraphMemory, CreateMemoryGraph(), nightlyGraphPanel);
            nightlyGraphMemory.ContextMenuBuilder += (s, ms, m, o) => GraphControlOnContextMenuBuilder(_tabNightly, s, ms);
            nightlyGraphPanel.Controls.Add(nightlyGraphMemory);

            nightlyTrendsTable.Controls.Clear();

            AssignGraph(ref graphTestsRun, InitGraph("Tests run"), nightlyTrendsTable);
            AssignGraph(ref graphDuration, InitGraph("Duration"), nightlyTrendsTable);
            AssignGraph(ref graphFailures, InitGraph("Failures"), nightlyTrendsTable);
            AssignGraph(ref graphMemoryHistory, InitGraph("Memory used"), nightlyTrendsTable);

            nightlyTrendsTable.Controls.Add(graphMemoryHistory, 0, 0);
            nightlyTrendsTable.Controls.Add(graphFailures, 0, 0);
            nightlyTrendsTable.Controls.Add(graphDuration, 0, 0);
            nightlyTrendsTable.Controls.Add(graphTestsRun, 0, 0);
        }

        private void AssignGraph(ref ZedGraphControl graphControl, ZedGraphControl newGraphControl, Panel parentPanel)
        {
            if (graphControl != null)
            {
                parentPanel.Controls.Remove(graphControl);
                graphControl.Dispose();
            }
            graphControl = newGraphControl;
        }

        private ZedGraphControl InitGraph(string title)
        {
            var graph = new ZedGraphControl
            {
                Dock = DockStyle.Fill,
                EditButtons = MouseButtons.Left,
                EditModifierKeys = Keys.None,
                IsEnableVPan = false,
                IsEnableVZoom = false,
                Margin = new Padding(5)
            };

            var pane = graph.GraphPane;
            pane.Title.Text = title;
            pane.Chart.Border.IsVisible = false;
            pane.YAxis.IsVisible = false;
            pane.X2Axis.IsVisible = false;
            pane.Y2Axis.IsVisible = false;
            pane.XAxis.MajorTic.IsOpposite = false;
            pane.YAxis.MajorTic.IsOpposite = false;
            pane.XAxis.MinorTic.IsOpposite = false;
            pane.YAxis.MinorTic.IsOpposite = false;
            pane.XAxis.MinorTic.IsAllTics = false;
            pane.XAxis.Title.IsVisible = false;
            pane.IsFontsScaled = false;
            pane.XAxis.Scale.MaxGrace = 0.0;
            pane.YAxis.Scale.MaxGrace = 0.05;
            pane.XAxis.Scale.FontSpec.Angle = 90;
            pane.Legend.IsVisible = false;

            return graph;
        }

        public bool HasBuildPrerequisites
        {
            get
            {
                GetBuildPrerequisites();

                if (Git == null)
                {
                    MessageBox.Show("Git.exe is required to build Skyline.  You can install it from https://gitforwindows.org/");
                    return false;
                }

                if (Devenv == null)
                {
                    MessageBox.Show("Visual Studio " + MINIMUM_VISUAL_STUDIO + " (or newer) is required to build Skyline.");
                    return false;
                }

                return true;
            }
        }

        public void GetBuildPrerequisites()
        {
            // Try to find where subversion is available.
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            Git = Path.Combine(programFiles, @"Git\cmd\git.exe");
            if (!File.Exists(Git))
                Git = null;

            // Find Visual Studio, if available.
            Devenv = GetExistingVsIdeFilePath("devenv.exe");
        }

        public const int MINIMUM_VISUAL_STUDIO = 2017;

        // Map internal VS version numbers to marketing years
        private static int GetVsYear(int version)
        {
            // Year-based folders (2017+) are already the year
            if (version >= MINIMUM_VISUAL_STUDIO)
                return version;
            // Internal version mapping: 15=2017, 16=2019, 17=2022, 18=2026, ...
            switch (version)
            {
                case 15: return 2017;
                case 16: return 2019;
                case 17: return 2022;
                case 18: return 2026;
                default: return 2026 + (version - 18) * 2; // Estimate future versions
            }
        }

        public static string GetExistingVsIdeFilePath(string relativePath)
        {
            var programFiles = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            string[] pathTrials =
            {
                @"Microsoft Visual Studio\{0}\Enterprise\Common7\IDE",
                @"Microsoft Visual Studio\{0}\Professional\Common7\IDE",
                @"Microsoft Visual Studio\{0}\Community\Common7\IDE",
            };
            // Check both marketing years (2017-2040) and internal version numbers (15-30)
            // VS 2017-2022 use year-based folders (2017, 2019, 2022)
            // VS 2026+ may use internal version numbers (18 for VS 2026)
            // Find all matches and return the most recent VS version
            var candidates = new List<Tuple<int, string>>(); // (year, path)

            var versionsToCheck = new List<int>();
            for (var year = 2040; year >= MINIMUM_VISUAL_STUDIO; year--)
                versionsToCheck.Add(year);
            for (var version = 30; version >= 15; version--)
                versionsToCheck.Add(version);

            foreach (var version in versionsToCheck)
            {
                foreach (var pathTrial in pathTrials)
                {
                    foreach (var programFilesDir in programFiles)
                    {
                        var path = Path.Combine(Path.Combine(programFilesDir, string.Format(pathTrial, version)), relativePath);
                        if (File.Exists(path))
                            candidates.Add(Tuple.Create(GetVsYear(version), path));
                    }
                }
            }

            // Return the path from the most recent VS version
            return candidates.OrderByDescending(c => c.Item1).FirstOrDefault()?.Item2;
        }

        public void RunUI(Action action, int delayMsec = 0)
        {
            if (delayMsec == 0)
            {
                if (!IsHandleCreated)
                    return;

                try
                {
                    Invoke(action);
                }
                catch (ObjectDisposedException)
                {
                }
            }
            else
            {
                var delayStart = new Timer { Interval = delayMsec };
                delayStart.Tick += (sender, args) =>
                {
                    ((Timer)sender).Stop();
                    RunUI(action);
                };
                delayStart.Start();
            }
        }

        private void RunUI(Action action)
        {
            if (!IsHandleCreated)
                return;

            try
            {
                Invoke(action);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}

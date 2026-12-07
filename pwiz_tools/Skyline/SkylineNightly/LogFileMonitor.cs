/*
 * Original author: Kaipo Tamura <kaipot .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2020 University of Washington - Seattle, WA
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
using System.Linq;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Timers;
using Microsoft.Diagnostics.Runtime;
using Timer = System.Timers.Timer;

namespace SkylineNightly
{
    /// <summary>
    /// This class periodically checks the SkylineTester log file for a hang: no output for a long
    /// period of time. On a hang it writes a report (TestRunner thread stacks and the processes
    /// TestRunner started) next to the log, and <see cref="Nightly.Post"/> appends that report to
    /// the log it posts, so the details reach skyline.ms with the run. If a test finishes after
    /// the stall, it was slow rather than hung, and the report is removed.
    /// </summary>
    public class LogFileMonitor : IDisposable
    {
        private readonly string _oldLog;
        private readonly string _logDir;
        private readonly string _nightlyLog;
        private readonly RunSpec _runSpec;
        private readonly object _lock;

        private string _testerLog;
        private FileStream _fileStream;
        private bool _isHang;
        private bool _hangReportWritten;
        private bool _debuggerAttached;
        private readonly byte[] _buffer;
        private readonly StringBuilder _builder;
        private readonly Regex _testLineRegex;
        // The end of a TestRunner test line, as in " 0 failures, 64.04/223.1 MB, 154/1053 handles, 37 sec."
        private readonly Regex _testEndRegex = new Regex(@" \d+ failures, .* sec\.", RegexOptions.Compiled);
        private string _lastTest;

        private readonly Timer _logChecker;

        public LogFileMonitor(string logDir, string nightlyLog, RunSpec runSpec)
        {
            _oldLog = Nightly.GetLatestLog(logDir);
            _logDir = logDir;
            _nightlyLog = nightlyLog;
            _runSpec = runSpec;
            _testerLog = null;
            _lock = new object();
            _fileStream = null;
            _isHang = false;
            _hangReportWritten = false;
            _debuggerAttached = false;
            _buffer = new byte[8192];
            _builder = new StringBuilder();
            _testLineRegex = new Regex(@"\[\d\d:\d\d\] +\d+.\d+ +(\S+) +\(\w\w\)", RegexOptions.Compiled | RegexOptions.RightToLeft);
            _lastTest = null;
            _logChecker = new Timer(10000); // check log file every 10 seconds
            _logChecker.Elapsed += CheckLog;

            Start();
        }

        private void Start()
        {
            lock (_lock)
            {
                _logChecker.Start();
            }
        }

        public void Dispose()
        {
            Stop();
        }

        public void Stop()
        {
            lock (_lock)
            {
                _fileStream?.Dispose();
                _logChecker.Stop();
            }
        }

        private int HangThreshold => _runSpec.IsPerf ? 90 : 60;
        private string RunModeName => _runSpec.ToString();

        public bool IsHang
        {
            get
            {
                lock (_lock)
                {
                    return _isHang;
                }
            }
        }

        public bool IsDebugger
        {
            get
            {
                if (_debuggerAttached)
                    return true;

                CheckLog(null, null);
                lock (_lock)
                {
                    return _debuggerAttached;
                }
            }
        }

        private void CheckLog(object source, ElapsedEventArgs e)
        {
            if (!Monitor.TryEnter(_lock))
                return;

            try
            {
                var signalTime = e?.SignalTime ?? DateTime.Now;

                if (_fileStream == null)
                {
                    var log = Nightly.GetLatestLog(_logDir);
                    if (Equals(log, _oldLog))
                        return;
                    _testerLog = log;
                    _fileStream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                }

                if (HangThreshold > 0)
                {
                    var lastWrite = File.GetLastWriteTime(_testerLog);
                    // Compare both local and UTC times to avoid false detections of hangs during DST transitions
                    _isHang = lastWrite.AddMinutes(HangThreshold) <= signalTime &&
                              lastWrite.ToUniversalTime().AddMinutes(HangThreshold) <= signalTime.ToUniversalTime();
                    if (_isHang)
                    {
                        if (!_hangReportWritten)
                        {
                            _hangReportWritten = true;
                            WriteHangReport(signalTime, lastWrite);
                        }
                        return;
                    }
                }

                var totalN = 0;
                for (var n = _fileStream.Read(_buffer, 0, _buffer.Length); n > 0; n = _fileStream.Read(_buffer, 0, _buffer.Length))
                {
                    totalN += n;
                    _builder.Append(Encoding.UTF8.GetString(_buffer, 0, n));
                    if (n < _buffer.Length)
                        break;
                }

                if (totalN == 0)
                    return;

                var s = _builder.ToString();

                var match = _testLineRegex.Match(s);
                if (match.Success)
                    _lastTest = match.Groups[1].Value;

                var lastBreak = s.LastIndexOf('\n');
                if (lastBreak < 0)
                    return;

                _builder.Remove(0, lastBreak + 1);
                foreach (var line in s.Substring(0, lastBreak).Split(new[] {"\r", "\n", "\r\n"}, StringSplitOptions.None))
                {
                    // process lines
                    if (!_debuggerAttached && line.Contains("#!!!!! DEBUGGING STARTED !!!!!"))
                    {
                        _debuggerAttached = true;
                    }
                    // A test finished after the stall, so it was slow, not hung. Output that only says the
                    // run stopped (e.g. at its end time) does not count.
                    if (_hangReportWritten && _testEndRegex.IsMatch(line))
                        RemoveHangReport();
                }
            }
            catch
            {
                // ignored
            }
            finally
            {
                Monitor.Exit(_lock);
            }
        }

        private void Log(string message)
        {
            Nightly.Log(_nightlyLog, message);
        }

        private void WriteHangReport(DateTime signalTime, DateTime lastWrite)
        {
            var report = new StringBuilder();
            report.AppendLine();
            report.AppendLine("========================================");
            report.AppendFormat("Hang detected by SkylineNightly on {0} ({1})", Environment.MachineName, RunModeName);
            report.AppendLine();
            report.AppendFormat("Detected: {0} {1}", signalTime.ToShortDateString(), signalTime.ToShortTimeString());
            report.AppendLine();
            report.AppendFormat("Log last modified: {0} {1}", lastWrite.ToShortDateString(), lastWrite.ToShortTimeString());
            report.AppendLine();
            if (!string.IsNullOrEmpty(_lastTest))
            {
                report.AppendFormat("Last test started: {0}", _lastTest);
                report.AppendLine();
            }
            report.AppendLine("========================================");
            AppendTestRunnerStacks(report);
            AppendTestRunnerChildProcesses(report);

            var reportPath = Nightly.GetHangReportPath(_testerLog);
            try
            {
                File.WriteAllText(reportPath, report.ToString());
                Log("Hang detected, report written to " + reportPath);
            }
            catch (Exception x)
            {
                Log(string.Format("Hang detected, failed to write report to {0}: {1}", reportPath, x.Message));
            }
        }

        private void RemoveHangReport()
        {
            _hangReportWritten = false;
            var reportPath = Nightly.GetHangReportPath(_testerLog);
            try
            {
                File.Delete(reportPath);
                Log("A test finished after the stall, removed hang report " + reportPath);
            }
            catch (Exception x)
            {
                Log(string.Format("Failed to remove hang report {0}: {1}", reportPath, x.Message));
            }
        }

        /// <summary>
        /// Lists the processes each TestRunner started, with their command lines. A test that runs an
        /// external tool (e.g. MSFragger, Crux, DIA-NN) can hang inside that tool, where the TestRunner
        /// stacks only show a wait.
        /// </summary>
        private static void AppendTestRunnerChildProcesses(StringBuilder report)
        {
            try
            {
                var processes = new List<ProcessEntry>();
                using (var searcher = new ManagementObjectSearcher(
                           @"SELECT ProcessId, ParentProcessId, Name, CommandLine FROM Win32_Process"))
                using (var results = searcher.Get())
                {
                    foreach (var result in results.Cast<ManagementObject>())
                    {
                        using (result)
                        {
                            processes.Add(new ProcessEntry(Convert.ToInt32(result[@"ProcessId"]),
                                Convert.ToInt32(result[@"ParentProcessId"]),
                                result[@"Name"] as string, result[@"CommandLine"] as string));
                        }
                    }
                }

                foreach (var testRunner in processes.Where(p =>
                             string.Equals(p.Name, @"TestRunner.exe", StringComparison.OrdinalIgnoreCase)))
                {
                    report.AppendLine();
                    report.AppendLine("========================================");
                    report.AppendFormat("Processes started by TestRunner.exe (PID {0}):", testRunner.Id);
                    report.AppendLine();
                    report.AppendLine("========================================");
                    var visited = new HashSet<int> { testRunner.Id };
                    if (!AppendChildProcesses(report, processes, testRunner.Id, 1, visited))
                        report.AppendLine("  (none)");
                }
            }
            catch (Exception ex)
            {
                report.AppendFormat("Child process listing failed: {0}", ex.Message);
                report.AppendLine();
            }
        }

        private static bool AppendChildProcesses(StringBuilder report, List<ProcessEntry> processes, int parentId,
            int depth, HashSet<int> visited)
        {
            var found = false;
            // The visited set guards against a cycle from a reused process ID
            foreach (var child in processes.Where(p => p.ParentId == parentId && visited.Add(p.Id)))
            {
                found = true;
                report.AppendFormat("{0}PID {1}: {2}", new string(' ', depth * 2), child.Id,
                    child.CommandLine ?? child.Name);
                report.AppendLine();
                AppendChildProcesses(report, processes, child.Id, depth + 1, visited);
            }
            return found;
        }

        private class ProcessEntry
        {
            public ProcessEntry(int id, int parentId, string name, string commandLine)
            {
                Id = id;
                ParentId = parentId;
                Name = name;
                CommandLine = commandLine;
            }

            public int Id { get; }
            public int ParentId { get; }
            public string Name { get; }
            public string CommandLine { get; }
        }

        private void AppendTestRunnerStacks(StringBuilder message)
        {
            try
            {
                var testRunnerProcesses = Process.GetProcessesByName("TestRunner");
                if (testRunnerProcesses.Length == 0)
                {
                    message.AppendLine("No TestRunner processes found for stack trace capture.");
                    return;
                }

                foreach (var process in testRunnerProcesses)
                {
                    message.AppendLine();
                    message.AppendLine("========================================");
                    message.AppendFormat("Thread stacks for TestRunner.exe (PID {0}):", process.Id);
                    message.AppendLine();
                    message.AppendLine("========================================");

                    try
                    {
                        // Passive/non-invasive attach. The API changed between the legacy net40 ClrMD
                        // (AttachFlag) and the modern net8 package (a suspend bool); Passive == don't suspend.
                        using (var dataTarget = DataTarget.AttachToProcess(process.Id, false))
                        {
                            var runtime = dataTarget.ClrVersions[0].CreateRuntime();
                            foreach (var thread in runtime.Threads)
                            {
                                if (!thread.IsAlive)
                                    continue;

                                message.AppendFormat("Thread {0:X} (Managed ID: {1})", thread.OSThreadId, thread.ManagedThreadId);
                                message.AppendLine();

                                foreach (var frame in thread.EnumerateStackTrace())
                                {
                                    // ClrMD annotates Type non-null, but this walks a process that is
                                    // already wedged; an NRE here costs the stack the nightly needs
                                    // ReSharper disable once ConstantConditionalAccessQualifier
                                    message.AppendFormat("  {0}.{1}", frame.Method?.Type?.Name ?? "[Unknown]",
                                        frame.Method?.Name ?? "[Unknown]");
                                    message.AppendLine();
                                }

                                message.AppendLine();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        message.AppendFormat("Failed to capture stacks for PID {0}: {1}", process.Id, ex);
                        message.AppendLine();
                    }
                }
            }
            catch (Exception ex)
            {
                message.AppendFormat("Stack trace capture failed: {0}", ex.Message);
                message.AppendLine();
            }
        }
    }
}

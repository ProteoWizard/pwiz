/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace pwiz.SkylineTesterAvalonia;

/// <summary>The tests of one assembly that a run runs.</summary>
internal sealed record TestRunStep(TestAssembly Assembly, IReadOnlyList<TestCase> Tests)
{
    public bool IsWholeAssembly => Tests.Count == Assembly.Tests.Count;
}

/// <summary>
/// Runs tests with "dotnet test", one assembly after another, on a thread of its own, against the
/// Skyline user interface named by <see cref="UiVariable"/>. Writes everything the runs print to a
/// log file and keeps it for the window to show, and counts the results.
/// </summary>
internal sealed class TestRun
{
    /// <summary>The environment variable AbstractSkylineAppTest reads to choose a user interface.</summary>
    public const string UiVariable = @"SKYLINE_TEST_UI";

    // Command lines are limited to 32767 characters on Windows
    private const int MAX_FILTER_LENGTH = 30000;

    // "  Passed TestName [12 ms]", as "dotnet test" reports each test at normal verbosity
    private static readonly Regex RESULT_LINE = new(@"^\s+(Passed|Failed|Skipped) (\S+)", RegexOptions.Compiled);

    private readonly string _ui;
    private readonly string _uiLabel;
    private readonly IReadOnlyList<TestRunStep> _steps;
    private readonly string _logPath;
    private readonly object _lock = new();
    private readonly StringBuilder _pendingOutput = new();
    private readonly List<string> _failed = new();
    private int _passed;
    private int _skipped;
    private string _status = string.Empty;
    private Process? _process;
    private bool _stopRequested;
    private StreamWriter? _log;

    public TestRun(string ui, string uiLabel, IReadOnlyList<TestRunStep> steps, string logPath)
    {
        _ui = ui;
        _uiLabel = uiLabel;
        _steps = steps;
        _logPath = logPath;
    }

    private volatile bool _isFinished;

    public bool IsFinished => _isFinished;

    public void Start()
    {
        new Thread(Run) { IsBackground = true, Name = @"TestRun" }.Start();
    }

    /// <summary>Ends the test process running now and runs no more.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            _stopRequested = true;
            try
            {
                _process?.Kill(true);
            }
            catch (Exception)
            {
                // It has exited already
            }
        }
    }

    /// <summary>What the runs printed since this was last called.</summary>
    public string TakePendingOutput()
    {
        lock (_lock)
        {
            var output = _pendingOutput.ToString();
            _pendingOutput.Clear();
            return output;
        }
    }

    /// <summary>What is running, the results so far and the tests that failed.</summary>
    public string Summary
    {
        get
        {
            lock (_lock)
            {
                var summary = new StringBuilder();
                summary.AppendLine(_status);
                summary.AppendLine(string.Format(@"Passed: {0}   Failed: {1}   Skipped: {2}", _passed, _failed.Count, _skipped));
                foreach (var test in _failed)
                    summary.AppendLine(@"Failed: " + test);
                return summary.ToString();
            }
        }
    }

    private void Run()
    {
        try
        {
            using var log = new StreamWriter(_logPath, false) { AutoFlush = true };
            _log = log;
            foreach (var step in _steps)
            {
                lock (_lock)
                {
                    if (_stopRequested)
                        break;
                }
                RunStep(step);
            }
            bool stopped;
            lock (_lock)
                stopped = _stopRequested;
            SetStatus(stopped ? @"Stopped." : @"Finished.");
            WriteLine(Summary);
        }
        catch (Exception exception)
        {
            SetStatus(@"The run failed: " + exception.Message);
            WriteLine(exception.ToString());
        }
        finally
        {
            lock (_lock)
                _log = null;
            _isFinished = true;
        }
    }

    private void RunStep(TestRunStep step)
    {
        SetStatus(string.Format(@"Running {0} test(s) from {1} against {2}", step.Tests.Count, step.Assembly.Name, _uiLabel));
        WriteLine(string.Format(@"# {0}: {1} test(s) against {2} ({3}={4})", step.Assembly.Path, step.Tests.Count, _uiLabel, UiVariable, _ui));
        var startInfo = new ProcessStartInfo(@"dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(step.Assembly.Path)!,
        };
        startInfo.ArgumentList.Add(@"test");
        startInfo.ArgumentList.Add(step.Assembly.Path);
        startInfo.ArgumentList.Add(@"--logger");
        startInfo.ArgumentList.Add(@"console;verbosity=normal");
        if (!step.IsWholeAssembly)
        {
            var filter = string.Join(@"|", step.Tests.Select(test => @"FullyQualifiedName=" + test.FullyQualifiedName));
            if (filter.Length > MAX_FILTER_LENGTH)
            {
                WriteLine(string.Format(@"Too many tests are checked in {0} to name on a command line. Check them all, or fewer.", step.Assembly.Name));
                return;
            }
            startInfo.ArgumentList.Add(@"--filter");
            startInfo.ArgumentList.Add(filter);
        }
        startInfo.Environment[UiVariable] = _ui;

        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => OnOutputLine(e.Data);
        process.ErrorDataReceived += (_, e) => OnOutputLine(e.Data);
        lock (_lock)
        {
            if (_stopRequested)
                return;
            process.Start();
            _process = process;
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        lock (_lock)
            _process = null;
        WriteLine(string.Format(@"# dotnet test exited with code {0}", process.ExitCode));
    }

    private void OnOutputLine(string? line)
    {
        if (line == null)
            return;
        var match = RESULT_LINE.Match(line);
        if (match.Success)
        {
            lock (_lock)
            {
                switch (match.Groups[1].Value)
                {
                    case @"Passed":
                        _passed++;
                        break;
                    case @"Failed":
                        _failed.Add(match.Groups[2].Value);
                        break;
                    case @"Skipped":
                        _skipped++;
                        break;
                }
            }
        }
        WriteLine(line);
    }

    private void SetStatus(string status)
    {
        lock (_lock)
            _status = status;
    }

    private void WriteLine(string line)
    {
        lock (_lock)
        {
            _log?.WriteLine(line);
            _pendingOutput.AppendLine(line);
        }
    }
}

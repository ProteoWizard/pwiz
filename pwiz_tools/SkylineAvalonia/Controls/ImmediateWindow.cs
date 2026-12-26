/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Reports;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// Tools > Immediate Window, as Skyline's ImmediateWindow: shows what tools write, and runs the line Enter is pressed
/// on, either the tool whose title is on it or SkylineCmd's arguments on the open document.
/// </summary>
internal sealed class ImmediateWindow : UserControl, ILiveReport
{
    private readonly MainWindow _mainWindow;
    private readonly TextBoxStreamWriterHelper _toolOutput;
    private readonly Action<ToolDescription> _runTool;
    private readonly TextBox _text = new()
    {
        Name = "textImWindow",
        AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Consolas,Menlo,monospace"),
    };
    private bool _isRunning;

    /// <param name="mainWindow">The window whose document commands run on</param>
    /// <param name="toolOutput">What tools have written, and write from now on</param>
    /// <param name="runTool">Runs a tool named on a line</param>
    public ImmediateWindow(MainWindow mainWindow, TextBoxStreamWriterHelper toolOutput, Action<ToolDescription> runTool)
    {
        _mainWindow = mainWindow;
        _toolOutput = toolOutput;
        _runTool = runTool;
        _text.Text = toolOutput.Text;
        ScrollViewer.SetHorizontalScrollBarVisibility(_text, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_text, ScrollBarVisibility.Auto);
        // Before the text box, which would put the new line at the cursor
        _text.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            string line = CurrentLine;
            Append(Environment.NewLine);
            RunLine(line);
        }, RoutingStrategies.Tunnel);
        toolOutput.Wrote += (_, line) => Dispatcher.UIThread.Post(() => Append(line + Environment.NewLine));
        Content = _text;
    }

    public void Update(LiveReportState state)
    {
    }

    public void ShowMessage(string message)
    {
    }

    private string CurrentLine
    {
        get
        {
            string text = _text.Text ?? string.Empty;
            int caret = Math.Min(_text.CaretIndex, text.Length);
            int start = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
            int end = text.IndexOf('\n', caret);
            return (end < 0 ? text.Substring(start) : text.Substring(start, end - start)).Trim();
        }
    }

    private void Append(string text)
    {
        _text.Text += text;
        _text.CaretIndex = _text.Text.Length;
    }

    private void RunLine(string line)
    {
        if (line.Length == 0)
            return;
        // Naming a tool runs it, but not when the line adds a tool by a name another has
        var tool = line.Contains(@"--tool-add") ? null : Settings.Default.ToolList.FirstOrDefault(t => line.Contains(t.Title));
        if (tool != null)
            _runTool(tool);
        else if (_isRunning)
            Append("Another command is still running." + Environment.NewLine);
        else
            RunCommand(line);
    }

    /// <summary>
    /// Runs SkylineCmd's arguments as a background job, off the UI thread so that the window stays live, writing what
    /// they say as they say it.
    /// </summary>
    private void RunCommand(string line)
    {
        _isRunning = true;
        var document = _mainWindow.Document;
        string? path = _mainWindow.DocumentFilePath;
        var output = new OutputWriter(this);
        Task.Factory.StartNew(() =>
        {
            string[] args = CommandLine.ParseArgs(line);
            using var job = BackgroundJobs.Start(@"Running command: " + string.Join(@" ", args.Select(CommandArgs.HidePassword)));
            using var commandLine = new MainWindowCommandLine(_mainWindow, document, path, new CommandStatusWriter(output), job.CancellationToken)
            {
                LongWaitBroker = new MainWindowCommandLine.JobProgress(job)
            };
            commandLine.Run(args);
            if (!job.IsCancellationRequested)
                commandLine.UpdateWindowDocument(null);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ContinueWith(task =>
        {
            _isRunning = false;
            if (task.Exception?.GetBaseException() is { } error and not OperationCanceledException)
                Append(error.Message + Environment.NewLine);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Writes to the window from any thread.</summary>
    private sealed class OutputWriter : TextWriter
    {
        private readonly ImmediateWindow _window;

        public OutputWriter(ImmediateWindow window)
        {
            _window = window;
        }

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            Write(value.ToString());
        }

        public override void Write(string? value)
        {
            Dispatcher.UIThread.Post(() => _window.Append(value ?? string.Empty));
        }

        public override void WriteLine()
        {
            Write(Environment.NewLine);
        }

        public override void WriteLine(string? value)
        {
            Write(value + Environment.NewLine);
        }
    }
}

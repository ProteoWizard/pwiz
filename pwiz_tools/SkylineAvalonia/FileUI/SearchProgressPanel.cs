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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// The page of a wizard on which a search runs, as Skyline's SearchControl: what the search says, its progress and a button to
/// cancel it, and above them the progress of the files it works on at once, for a search which reports that. UI thread only,
/// but for the monitors, which the search's thread reports to.
/// </summary>
internal sealed class SearchProgressPanel : DockPanel
{
    // The lines shown while the search runs: laying out all of a long log for each new line would keep the window busy
    private const int MAX_RUNNING_LINES = 500;

    private readonly TextBox _log = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Name = "txtSearchProgress" };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Height = 16 };
    private readonly Button _cancelSearch = new() { Content = "Cancel Search", IsEnabled = false };
    private readonly CheckBox _showTimestamps = new() { Content = "Show timestamps" };
    private readonly Button _openLog = new() { Content = "Open Log", IsVisible = false };
    private string? _logFilePath;
    private bool _running;
    // What was reported and is not shown yet, with how to show it
    private readonly List<(IProgressStatus Status, Action<IProgressStatus> Show)> _waiting = new();
    // Whether lines are being added which will be shown together
    private bool _addingLines;
    private readonly List<(DateTime Time, string Text)> _logLines = new();
    private readonly StackPanel _filePanel = new() { Spacing = 4 };
    private readonly ScrollViewer _fileScroller = new() { MaxHeight = 140, IsVisible = false, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Dictionary<string, (ProgressBar Progress, TextBlock Message)> _files = new();

    public SearchProgressPanel()
    {
        _cancelSearch.Click += (_, _) => CancelClick?.Invoke(this, EventArgs.Empty);
        _showTimestamps.IsCheckedChanged += (_, _) => ShowLog();
        var bottom = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        SetDock(_cancelSearch, PanelDock.Right);
        SetDock(_openLog, PanelDock.Right);
        SetDock(_showTimestamps, PanelDock.Right);
        _openLog.Click += async (_, _) => await OpenLog();
        _openLog.Margin = _showTimestamps.Margin = _cancelSearch.Margin = new Thickness(8, 0, 0, 0);
        bottom.Children.Add(_cancelSearch);
        bottom.Children.Add(_openLog);
        bottom.Children.Add(_showTimestamps);
        bottom.Children.Add(_progress);
        Margin = new Thickness(12);
        _fileScroller.Content = _filePanel;
        SetDock(_fileScroller, PanelDock.Top);
        SetDock(bottom, PanelDock.Bottom);
        Children.Add(_fileScroller);
        Children.Add(bottom);
        Children.Add(_log);
    }

    public event EventHandler? CancelClick;

    /// <summary>The file the search engine writes what it says to, or null for one that keeps none, which has no Open Log button.</summary>
    public string? LogFilePath
    {
        get => _logFilePath;
        set
        {
            _logFilePath = value;
            _openLog.IsVisible = !string.IsNullOrEmpty(value);
        }
    }

    private async Task OpenLog()
    {
        if (LogFilePath == null || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        if (!File.Exists(LogFilePath))
        {
            await MessageDlg.Show(owner, string.Format(CultureInfo.CurrentCulture, "The log file {0} has not been written yet.", LogFilePath));
            return;
        }
        try
        {
            ProcessEx.OpenInShell(LogFilePath);
        }
        catch (Exception x)
        {
            await MessageDlg.Show(owner, x.Message);
        }
    }

    /// <summary>Whether the search can be canceled, and whether its progress is shown, as it is once it is done.</summary>
    public void SetRunning(bool running, bool showProgress)
    {
        _cancelSearch.IsEnabled = running;
        if (_running && !running)
        {
            _running = false;
            ShowLog();
        }
        _running = running;
        _progress.IsVisible = showProgress;
    }

    /// <summary>Shows a search about to start.</summary>
    public void Clear()
    {
        _logLines.Clear();
        _log.Text = string.Empty;
        HideFiles();
    }

    public void ShowCompleted()
    {
        _progress.IsIndeterminate = false;
        _progress.Value = 100;
    }

    public void HideFiles()
    {
        _files.Clear();
        _filePanel.Children.Clear();
        _fileScroller.IsVisible = false;
    }

    public void AddLogLine(string message)
    {
        if (!_addingLines)
            ShowWaiting();
        // As SearchControl.UpdateSearchEngineProgress: neither a line shown a moment ago nor a bare percent
        if (string.IsNullOrEmpty(message) || _logLines.TakeLast(10).Any(line => line.Text == message) ||
            message.EndsWith('%') && double.TryParse(message.AsSpan(0, message.Length - 1), out _))
            return;
        _logLines.Add((DateTime.Now, message));
        if (!_addingLines)
            ShowLog();
    }

    private string LogText(int line)
    {
        var (time, text) = _logLines[line];
        return _showTimestamps.IsChecked == true ? $@"[{time.ToString(@"yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture)}]  {text}" : text;
    }

    private void ShowLog()
    {
        int first = _running ? Math.Max(0, _logLines.Count - MAX_RUNNING_LINES) : 0;
        _log.Text = TextUtil.LineSeparate(Enumerable.Range(first, _logLines.Count - first).Select(LogText));
        _log.CaretIndex = _log.Text.Length;
    }

    public void ShowProgress(IProgressStatus status)
    {
        if (status.IsError)
        {
            AddLogLine(status.ErrorException.Message);
            return;
        }
        int percent = status.SegmentCount > 0
            ? status.Segment * 100 / status.SegmentCount + status.ZoomedPercentComplete / status.SegmentCount
            : status.PercentComplete;
        _progress.IsIndeterminate = status.PercentComplete < 0;
        _progress.Value = Math.Clamp(percent, 0, 100);
        AddLogLine(string.IsNullOrEmpty(status.WarningMessage) ? status.Message : status.WarningMessage);
    }

    /// <summary>Has the user interface show a status another thread reports, with any others reported by then.</summary>
    private void Report(IProgressStatus status, Action<IProgressStatus> show)
    {
        bool isFirst;
        lock (_waiting)
        {
            _waiting.Add((status, show));
            isFirst = _waiting.Count == 1;
        }
        // After input and drawing, however quickly the engine reports
        if (isFirst)
            Dispatcher.UIThread.Post(ShowWaiting, DispatcherPriority.Background);
    }

    /// <summary>Shows all that was reported since the last time, with the lines it adds to the log laid out once.</summary>
    private void ShowWaiting()
    {
        (IProgressStatus Status, Action<IProgressStatus> Show)[] waiting;
        lock (_waiting)
        {
            waiting = _waiting.ToArray();
            _waiting.Clear();
        }
        int lineCount = _logLines.Count;
        _addingLines = true;
        try
        {
            foreach (var (status, show) in waiting)
                show(status);
        }
        finally
        {
            _addingLines = false;
        }
        if (_logLines.Count != lineCount)
            ShowLog();
    }

    private void ShowFileProgress(string file, IProgressStatus status, string message)
    {
        if (!_files.TryGetValue(file, out var controls))
        {
            controls = (new ProgressBar { Minimum = 0, Maximum = 100, Width = 140, Height = 12 }, new TextBlock());
            _files.Add(file, controls);
            var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(controls.Progress);
            row.Children.Add(new TextBlock { Text = file });
            row.Children.Add(controls.Message);
            _filePanel.Children.Add(row);
            _fileScroller.IsVisible = true;
        }
        controls.Progress.Value = Math.Clamp(status.PercentComplete, 0, 100);
        controls.Message.Text = status.ErrorException?.Message ?? message;
        controls.Message.Foreground = status.ErrorException != null ? Brushes.Red : null;
        if (status.ErrorException != null)
            AddLogLine(file + ": " + status.ErrorException.Message);
    }

    /// <summary>Shows the progress another thread reports in the page, and tells it when it is canceled.</summary>
    public IProgressMonitorWithCancellationToken CreateMonitor(CancellationToken cancellationToken) =>
        new SearchMonitor(this, cancellationToken, ShowProgress);

    /// <summary>
    /// As SearchControl.ParallelRunnerProgressControl: shows the progress of each file worked on, given in messages
    /// of the form "file::message".
    /// </summary>
    public IProgressMonitor CreateFilesMonitor(CancellationToken cancellationToken)
    {
        return new SearchMonitor(this, cancellationToken, status =>
        {
            int separator = status.Message.IndexOf(@"::", StringComparison.Ordinal);
            if (separator > 0)
                ShowFileProgress(status.Message.Substring(0, separator), status, status.Message.Substring(separator + 2));
        });
    }

    private sealed class SearchMonitor(SearchProgressPanel panel, CancellationToken cancellationToken, Action<IProgressStatus> show) : IProgressMonitorWithCancellationToken
    {
        private IProgressStatus? _lastStatus;

        public CancellationToken CancellationToken => cancellationToken;
        public bool IsCanceled => cancellationToken.IsCancellationRequested;
        public bool HasUI => true;

        public UpdateProgressResponse UpdateProgress(IProgressStatus status)
        {
            // An engine reports the same status for each spectrum it reads
            var last = _lastStatus;
            if (last == null || last.Message != status.Message || last.PercentComplete != status.PercentComplete ||
                last.Segment != status.Segment || last.WarningMessage != status.WarningMessage || last.State != status.State)
            {
                _lastStatus = status;
                panel.Report(status, show);
            }
            return IsCanceled ? UpdateProgressResponse.cancel : UpdateProgressResponse.normal;
        }
    }
}

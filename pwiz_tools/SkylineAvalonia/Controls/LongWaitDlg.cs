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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Util;
using System.Runtime.ExceptionServices;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// The progress of a long operation, with Cancel, as Skyline's LongWaitDlg. It shows only when the operation
/// takes longer than a moment; the window it is over ignores the mouse until the operation ends.
/// </summary>
internal sealed class LongWaitDlg : Window, ILongWaitBroker
{
    private readonly TextBlock _messageText = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 34 };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Height = 16, IsIndeterminate = true };
    private readonly Button _cancel = new() { Content = "Cancel", IsCancel = true, MinWidth = 80 };
    private readonly CancellationTokenSource _cancellation = new();
    private readonly object _lock = new();
    private string _message;
    private int _progressValue = -1;
    private bool _updatePending;
    private bool _finished;

    // What the work is called in the background, or null when it cannot be sent there
    private string? _jobDescription;
    private readonly Button _background = new() { Content = "Run in Background", IsVisible = false };
    private readonly TaskCompletionSource _sentToBackground = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // The job the work became when the user pressed Run in Background. The work goes on reporting its progress to it
    // after this window has closed.
    private BackgroundJob? _job;
    private bool _workEnded;

    private LongWaitDlg(string title, string message)
    {
        Title = title;
        _message = message;
        _messageText.Text = message;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _cancel.Click += (_, _) => CancelWork();
        _background.Click += (_, _) => RunInBackground();
        Closing += (_, e) =>
        {
            if (_finished)
                return;
            e.Cancel = true;
            CancelWork();
        };
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 10 };
        panel.Children.Add(_messageText);
        panel.Children.Add(_progress);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_background);
        buttons.Children.Add(_cancel);
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>
    /// Does work apart from the window, showing its progress when it takes longer than
    /// <paramref name="delayMillis"/>. Gives false when the user canceled it, and throws what the work throws.
    /// UI thread only.
    /// </summary>
    public static async Task<bool> PerformWork(Window owner, string title, string message, Action<ILongWaitBroker> performWork,
        int delayMillis = 1000)
    {
        var dlg = new LongWaitDlg(title, message);
        return await dlg.WaitForWork(owner, Task.Run(() => performWork(dlg)), delayMillis);
    }

    /// <summary>
    /// Does work which the user may send to the background, as Skyline's LongWaitDlg.StartJob: "Run in Background" closes
    /// this window and makes this return while the work goes on as a job, which shows in the status bar and can be stopped
    /// from Tools > Running Jobs. So the work has to do everything itself that finishes the operation, such as committing
    /// a file, and must not change the document. Gives false when the user canceled it. UI thread only.
    /// </summary>
    public static async Task<bool> StartJob(Window owner, string title, string message, string jobDescription,
        Action<IProgressMonitor> performWork, int delayMillis = 1500)
    {
        var dlg = new LongWaitDlg(title, message) { _jobDescription = jobDescription };
        dlg._background.IsVisible = true;
        var work = Task.Factory.StartNew(() => dlg.DoJobWork(performWork), CancellationToken.None, TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        return await dlg.WaitForWork(owner, work, delayMillis);
    }

    private void DoJobWork(Action<IProgressMonitor> performWork)
    {
        Exception? exception = null;
        try
        {
            new ProgressWaitBroker(performWork).PerformWork(this);
        }
        catch (Exception e)
        {
            exception = e;
        }
        BackgroundJob? job;
        lock (_lock)
        {
            _workEnded = true;
            job = _job;
        }
        if (job == null)
        {
            if (exception != null)
                ExceptionDispatchInfo.Throw(exception);
            return;
        }
        // Nothing is waiting for the work now, so the job tells the user how it ended
        if (exception != null && !IsCanceled)
            job.Failed(exception);
        job.Dispose();
    }

    private void RunInBackground()
    {
        lock (_lock)
        {
            if (_workEnded || _job != null || IsCanceled || _jobDescription == null)
                return;
            _job = BackgroundJobs.Start(_jobDescription);
            // Inside the lock, because after that the work can end and dispose the job
            _job.CancellationToken.Register(_cancellation.Cancel);
            _job.UpdateProgress(_message, _progressValue);
        }
        _sentToBackground.TrySetResult();
    }

    private async Task<bool> WaitForWork(Window owner, Task work, int delayMillis)
    {
        owner.IsHitTestVisible = false;
        try
        {
            await Task.WhenAny(work, Task.Delay(delayMillis));
            if (!work.IsCompleted && owner.IsVisible)
            {
                var shown = ShowDialog(owner);
                await Task.WhenAny(work, _sentToBackground.Task);
                _finished = true;
                Close();
                await shown;
            }
            if (_sentToBackground.Task.IsCompleted)
                return true;
            await work;
            return !IsCanceled;
        }
        catch (OperationCanceledException) when (IsCanceled)
        {
            return false;
        }
        finally
        {
            owner.IsHitTestVisible = true;
        }
    }

    public bool IsCanceled => _cancellation.IsCancellationRequested;

    public CancellationToken CancellationToken => _cancellation.Token;

    public int ProgressValue
    {
        get
        {
            lock (_lock)
            {
                return _progressValue;
            }
        }
        set
        {
            lock (_lock)
            {
                _progressValue = value;
                ReportProgress();
            }
        }
    }

    public string Message
    {
        set
        {
            lock (_lock)
            {
                _message = value;
                ReportProgress();
            }
        }
    }

    public bool IsDocumentChanged(SrmDocument docOrig) => false;

    public void SetProgressCheckCancel(int step, int totalSteps)
    {
        CancellationToken.ThrowIfCancellationRequested();
        ProgressValue = (int)(step * 100L / Math.Max(1, totalSteps));
    }

    private void ReportProgress()
    {
        _job?.UpdateProgress(_message, _progressValue);
        if (!_finished)
            PostUpdate();
    }

    // One update at a time, as work may report its progress far more often than it can be drawn
    private void PostUpdate()
    {
        if (_updatePending)
            return;
        _updatePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            lock (_lock)
            {
                _updatePending = false;
                _messageText.Text = _message;
                _progress.IsIndeterminate = _progressValue < 0;
                _progress.Value = Math.Clamp(_progressValue, 0, 100);
            }
        }, DispatcherPriority.Background);
    }

    private void CancelWork()
    {
        _cancel.IsEnabled = false;
        _background.IsEnabled = false;
        _cancellation.Cancel();
    }
}

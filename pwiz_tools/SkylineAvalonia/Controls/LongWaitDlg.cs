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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// The progress of a long operation, with Cancel, as Skyline's LongWaitDlg. It shows only when the operation
/// takes longer than a moment; the window it is over ignores the mouse until the operation ends.
/// </summary>
internal sealed class LongWaitDlg : Window, ILongWaitBroker
{
    private readonly TextBlock _messageText = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 34 };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Height = 16, IsIndeterminate = true };
    private readonly Button _cancel = new() { Content = "Cancel", IsCancel = true, MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly CancellationTokenSource _cancellation = new();
    private readonly object _lock = new();
    private string _message;
    private int _progressValue = -1;
    private bool _updatePending;
    private bool _finished;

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
        panel.Children.Add(_cancel);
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
        var work = Task.Run(() => performWork(dlg));
        owner.IsHitTestVisible = false;
        try
        {
            await Task.WhenAny(work, Task.Delay(delayMillis));
            if (!work.IsCompleted && owner.IsVisible)
            {
                var shown = dlg.ShowDialog(owner);
                await Task.WhenAny(work);
                dlg._finished = true;
                dlg.Close();
                await shown;
            }
            await work;
            return !dlg.IsCanceled;
        }
        catch (OperationCanceledException) when (dlg.IsCanceled)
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
                PostUpdate();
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
                PostUpdate();
            }
        }
    }

    public bool IsDocumentChanged(SrmDocument docOrig) => false;

    public void SetProgressCheckCancel(int step, int totalSteps)
    {
        CancellationToken.ThrowIfCancellationRequested();
        ProgressValue = (int)(step * 100L / Math.Max(1, totalSteps));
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
        _cancellation.Cancel();
    }
}

/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
using Avalonia.Layout;
using Avalonia.Threading;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// As Skyline's ImportResultsRetryCountdownDlg: counts down to an automatic retry of a failed import. Closes
/// with true at zero or on Retry Now, and with false on Cancel.
/// </summary>
internal sealed class ImportResultsRetryCountdownDlg : Window
{
    private const string RETRY_TEXT = "Import failed! Automatic retry will start in {0} seconds.";

    private readonly TextBlock _seconds = new() { Margin = new Thickness(0, 0, 0, 12) };
    private readonly DispatcherTimer _timer;
    private int _secondsRemaining;

    public ImportResultsRetryCountdownDlg(int retrySeconds)
    {
        Title = "Retry Import Results";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _secondsRemaining = retrySeconds;
        UpdateCount();
        var retryNow = new Button { Content = "Retry Now", MinWidth = 80, IsDefault = true };
        retryNow.Click += (_, _) => RetryNow();
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        cancel.Click += (_, _) => Cancel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(retryNow);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(_seconds);
        panel.Children.Add(buttons);
        Content = panel;

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) =>
        {
            if (--_secondsRemaining <= 0)
                RetryNow();
            else
                UpdateCount();
        });
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void UpdateCount()
    {
        _seconds.Text = string.Format(CultureInfo.CurrentCulture, RETRY_TEXT, _secondsRemaining);
    }

    /// <summary>Retries now, without waiting for the countdown.</summary>
    public void RetryNow()
    {
        _timer.Stop();
        Close(true);
    }

    /// <summary>Stops the countdown with no retry.</summary>
    public void Cancel()
    {
        _timer.Stop();
        Close(false);
    }
}

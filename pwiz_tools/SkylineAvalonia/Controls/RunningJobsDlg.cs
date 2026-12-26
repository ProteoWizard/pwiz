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
using Avalonia.Threading;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>Tools > Running Jobs, as Skyline's RunningJobsDlg: the background jobs, any of which the user can stop.</summary>
internal sealed class RunningJobsDlg : Window
{
    private static readonly TimeSpan REFRESH_INTERVAL = TimeSpan.FromMilliseconds(500);

    private readonly ListBox _jobs = new() { Name = "listJobs", Width = 480, Height = 200 };
    private readonly Button _stopJob = new() { Content = "_Stop Job", MinWidth = 80 };
    private Guid[] _jobIds = Array.Empty<Guid>();

    public RunningJobsDlg()
    {
        Title = "Running Jobs";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _stopJob.Click += (_, _) => StopSelectedJob();
        var close = new Button { Content = "Close", IsDefault = true, IsCancel = true, MinWidth = 80 };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(12, 0, 0, 0) };
        buttons.Children.Add(close);
        buttons.Children.Add(_stopJob);
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(_jobs);
        Content = panel;

        RefreshJobs();
        var timer = new DispatcherTimer(REFRESH_INTERVAL, DispatcherPriority.Background, (_, _) => RefreshJobs());
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    // Keeps the job selected, or selects the first, so that Stop Job always has something to act on
    private void RefreshJobs()
    {
        var jobs = BackgroundJobs.Running;
        var selected = SelectedJobId;
        _jobIds = jobs.Select(job => job.JobId).ToArray();
        var texts = jobs.Select(GetText).ToList();
        if (_jobs.ItemsSource is not List<string> shown || !shown.SequenceEqual(texts))
            _jobs.ItemsSource = texts;
        _jobs.SelectedIndex = selected.HasValue ? Math.Max(Array.IndexOf(_jobIds, selected.Value), jobs.Length == 0 ? -1 : 0) : jobs.Length == 0 ? -1 : 0;
        _stopJob.IsEnabled = SelectedJobId.HasValue;
    }

    private static string GetText(JobProgressStatus job)
    {
        string progress = string.Empty;
        if (BackgroundJobs.IsCancelRequested(job.JobId))
            progress = "Stopping";
        else if (job.PercentComplete >= 0)
            progress = job.PercentComplete.ToString(@"0'%'", CultureInfo.CurrentCulture);
        return string.Join(" - ", new[] { job.Description, job.Message, progress }.Where(text => !string.IsNullOrEmpty(text)));
    }

    private Guid? SelectedJobId => _jobs.SelectedIndex >= 0 && _jobs.SelectedIndex < _jobIds.Length ? _jobIds[_jobs.SelectedIndex] : null;

    // Its row stays, reading "Stopping", until the job has ended
    private void StopSelectedJob()
    {
        if (SelectedJobId is { } jobId)
            BackgroundJobs.Cancel(jobId);
        RefreshJobs();
    }
}

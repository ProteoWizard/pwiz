/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5) <noreply .at. anthropic.com>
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
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using pwiz.Common.SystemUtil;

namespace pwiz.Skyline.UtilUI
{
    /// <summary>
    /// The long operations which the user and tools can list and stop: a report which a tool asked for, an operation the
    /// user sent to the background from its <see cref="Controls.LongWaitDlg"/>, or one which occupies the main window's
    /// thread (<see cref="LongOperationRunner"/>), such as pasting into a grid.
    ///
    /// <para>The progress of the jobs is in the main window's progress list, as the entries which are a
    /// <see cref="JobProgressStatus"/>. This class has only the <see cref="CancellationTokenSource"/> of each job.</para>
    /// </summary>
    public static class BackgroundJobs
    {
        // Lock this while using any of the sources in it, so that a source is not disposed while it is being cancelled.
        private static readonly Dictionary<Guid, CancellationTokenSource> _cancellations =
            new Dictionary<Guid, CancellationTokenSource>();

        // Whether Skyline is exiting, which cancels every job. Guarded by _cancellations.
        private static bool _isExiting;

        /// <summary>
        /// Starts a job and shows it in the status bar. Dispose the job when the work is over. A job which starts while
        /// Skyline is exiting is already cancelled.
        /// </summary>
        /// <param name="description">What the user sees in the status bar ("Exporting report 'Peak Areas'").</param>
        public static BackgroundJob Start(string description)
        {
            var job = new BackgroundJob(new JobProgressStatus(description));
            lock (_cancellations)
            {
                _cancellations.Add(job.JobId, job.CancellationTokenSource);
                if (_isExiting)
                {
                    job.CancellationTokenSource.Cancel();
                }
            }
            ReportProgress(job.Status);
            return job;
        }

        /// <summary>
        /// The jobs which are running, in the order they were started. Empty before the main window exists.
        /// </summary>
        public static JobProgressStatus[] Running
        {
            get
            {
                var progressStatuses = Program.MainWindow?.ProgressStatuses;
                if (progressStatuses == null)
                    return Array.Empty<JobProgressStatus>();
                return progressStatuses.OfType<JobProgressStatus>().ToArray();
            }
        }

        /// <summary>
        /// Asks the job to stop. The work stops at its next cancellation check, so the job can still be
        /// <see cref="Running"/> when this returns. Returns false if no job has this id, which usually means that it had
        /// already finished.
        /// </summary>
        public static bool Cancel(Guid jobId)
        {
            lock (_cancellations)
            {
                if (!_cancellations.TryGetValue(jobId, out var cancellation))
                    return false;
                cancellation.Cancel();
                return true;
            }
        }

        /// <summary>
        /// Asks every job to stop, including any which starts before <see cref="EndExit"/>, because Skyline is about to
        /// close. <see cref="HaveAllEnded"/> says when they have.
        /// </summary>
        public static void BeginExit()
        {
            lock (_cancellations)
            {
                _isExiting = true;
                foreach (var cancellation in _cancellations.Values)
                {
                    cancellation.Cancel();
                }
            }
        }

        /// <summary>
        /// Lets jobs run again, once Skyline has closed or is staying open after all.
        /// </summary>
        public static void EndExit()
        {
            lock (_cancellations)
            {
                _isExiting = false;
            }
        }

        /// <summary>
        /// True when no job is left. Unlike <see cref="Running"/> this includes a job which has not reported any
        /// progress yet.
        /// </summary>
        public static bool HaveAllEnded
        {
            get
            {
                lock (_cancellations)
                {
                    return _cancellations.Count == 0;
                }
            }
        }

        /// <summary>
        /// True if this job has been asked to stop, but has not stopped yet.
        /// </summary>
        public static bool IsCancelRequested(Guid jobId)
        {
            lock (_cancellations)
            {
                return _cancellations.TryGetValue(jobId, out var cancellation) && cancellation.IsCancellationRequested;
            }
        }

        // Does nothing before the main window exists
        internal static void ReportProgress(IProgressStatus status)
        {
            ((IProgressMonitor) Program.MainWindow)?.UpdateProgress(status);
        }

        internal static void Release(BackgroundJob job)
        {
            lock (_cancellations)
            {
                _cancellations.Remove(job.JobId);
                job.CancellationTokenSource.Dispose();
            }
        }
    }

    /// <summary>
    /// A job which is running. Whoever runs the work disposes this when the work is over.
    /// </summary>
    public sealed class BackgroundJob : IDisposable
    {
        internal BackgroundJob(JobProgressStatus status)
        {
            Status = status;
        }

        /// <summary>The status which the job started with. The work reports its progress with changed copies of
        /// it.</summary>
        public JobProgressStatus Status { get; }

        public Guid JobId => Status.JobId;

        internal CancellationTokenSource CancellationTokenSource { get; } = new CancellationTokenSource();

        public CancellationToken CancellationToken => CancellationTokenSource.Token;

        public bool IsCancellationRequested => CancellationTokenSource.IsCancellationRequested;

        /// <summary>
        /// Reports the progress of work which does not do that itself with a copy of <see cref="Status"/>.
        /// </summary>
        /// <param name="message">What the job is doing now, or null to leave the description showing.</param>
        /// <param name="percentComplete">How far along, or -1 when that is not known.</param>
        public void UpdateProgress(string message, int percentComplete)
        {
            // 100 would be a final status, which ends the job. Only Dispose does that.
            if (percentComplete > 99)
                percentComplete = 99;
            var status = Status.ChangeMessage(message ?? Status.Description);
            BackgroundJobs.ReportProgress(status.ChangePercentComplete(percentComplete));
        }

        /// <summary>
        /// Reports that the job failed, which shows the error to the user.
        /// </summary>
        public void Failed(Exception exception)
        {
            BackgroundJobs.ReportProgress(Status.ChangeErrorException(exception));
        }

        /// <summary>
        /// Ends the job, which removes it from the status bar. The final status which this reports does nothing if the job
        /// has already failed.
        /// </summary>
        public void Dispose()
        {
            BackgroundJobs.ReportProgress(IsCancellationRequested ? Status.Cancel() : Status.Complete());
            BackgroundJobs.Release(this);
        }
    }
}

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
using System.Threading;
using pwiz.Common.SystemUtil;

namespace pwiz.Skyline.Model.Util
{
    /// <summary>
    /// The long operations which the user and tools can list and stop: a report which a tool asked for, an operation the
    /// user sent to the background from its progress dialog, or one which occupies the main window's thread, such as
    /// pasting into a grid.
    /// </summary>
    public static class BackgroundJobs
    {
        // Lock this while using any of the sources in it, so that a source is not disposed while it is being cancelled.
        private static readonly Dictionary<Guid, CancellationTokenSource> _cancellations =
            new Dictionary<Guid, CancellationTokenSource>();

        // The latest status of each job which has not reported a final one, in the order they were started.
        private static readonly List<JobProgressStatus> _statuses = new List<JobProgressStatus>();

        /// <summary>
        /// Returns what shows the progress of the jobs to the user, or null if there is nothing yet, such as before the
        /// main window exists. The user interface sets this.
        /// </summary>
        public static Func<IProgressMonitor> GetProgressMonitor { get; set; } = () => null;

        /// <summary>
        /// Starts a job and shows it in the status bar. Dispose the job when the work is over.
        /// </summary>
        /// <param name="description">What the user sees in the status bar ("Exporting report 'Peak Areas'").</param>
        public static BackgroundJob Start(string description)
        {
            var job = new BackgroundJob(new JobProgressStatus(description));
            lock (_cancellations)
            {
                _cancellations.Add(job.JobId, job.CancellationTokenSource);
            }
            ReportProgress(job.Status);
            return job;
        }

        /// <summary>
        /// The jobs which are running, in the order they were started.
        /// </summary>
        public static JobProgressStatus[] Running
        {
            get
            {
                lock (_statuses)
                {
                    return _statuses.ToArray();
                }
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
        /// Asks every job to stop. Returns false if there are none left. Unlike <see cref="Running"/> this includes a job
        /// which has reported its final status but has not been disposed yet.
        /// </summary>
        public static bool CancelAll()
        {
            lock (_cancellations)
            {
                foreach (var cancellation in _cancellations.Values)
                {
                    cancellation.Cancel();
                }
                return _cancellations.Count > 0;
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

        internal static void ReportProgress(IProgressStatus status)
        {
            if (status is JobProgressStatus jobStatus)
                UpdateStatus(jobStatus);
            GetProgressMonitor()?.UpdateProgress(status);
        }

        private static void UpdateStatus(JobProgressStatus status)
        {
            lock (_statuses)
            {
                int index = _statuses.FindIndex(s => s.JobId == status.JobId);
                if (status.IsFinal)
                {
                    if (index >= 0)
                        _statuses.RemoveAt(index);
                }
                else if (index >= 0)
                {
                    _statuses[index] = status;
                }
                else
                {
                    _statuses.Add(status);
                }
            }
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
        /// Shows the progress of an operation as this job's, and cancels the operation when the token is cancelled.
        /// </summary>
        /// <param name="cancellationToken">The <see cref="CancellationToken"/> of the job, or one linked to it.</param>
        public IProgressMonitor CreateProgressMonitor(CancellationToken cancellationToken)
        {
            return new JobProgressMonitor(cancellationToken);
        }

        private class JobProgressMonitor : IProgressMonitor
        {
            private readonly CancellationToken _cancellationToken;

            public JobProgressMonitor(CancellationToken cancellationToken)
            {
                _cancellationToken = cancellationToken;
            }

            public bool IsCanceled => _cancellationToken.IsCancellationRequested;

            public UpdateProgressResponse UpdateProgress(IProgressStatus status)
            {
                // A final status would end the job, but the operation may still have work to do: the exporter reports
                // Complete before the file is committed.
                if (!status.IsFinal)
                    BackgroundJobs.ReportProgress(status);
                return IsCanceled ? UpdateProgressResponse.cancel : UpdateProgressResponse.normal;
            }

            public bool HasUI => BackgroundJobs.GetProgressMonitor()?.HasUI ?? false;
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

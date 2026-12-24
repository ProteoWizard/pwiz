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

using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.UtilUI;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Verifies the "Run in Background" button on <see cref="LongWaitDlg"/>, and stopping the job which the work becomes,
    /// from the list of running jobs and by exiting Skyline.
    /// </summary>
    [TestClass]
    public class LongWaitDlgBackgroundTest : AbstractFunctionalTest
    {
        private const string JOB_DESCRIPTION = @"Test background job";
        private const string WORK_MESSAGE = @"Working on it";
        private const int WORK_PERCENT = 42;

        // Set when the work has reported its first progress
        private readonly ManualResetEventSlim _workStarted = new ManualResetEventSlim(false);
        // Set when PerformWork or StartJob has returned
        private readonly ManualResetEventSlim _performWorkReturned = new ManualResetEventSlim(false);
        // Set to let the work finish when it was not cancelled. Every exit path must set it.
        private readonly ManualResetEventSlim _releaseWork = new ManualResetEventSlim(false);
        // What StartJob returned
        private LongWaitDlg.JobOutcome _outcome;
        // Whether the work stops when its job is cancelled
        private bool _stopOnCancel = true;

        [TestMethod]
        public void TestLongWaitDlgBackground()
        {
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            try
            {
                TestButtonHiddenWithoutDescription();
                TestCanceledWorkIsNotBackgrounded();
                TestWorkRunsOnAsAJob();
            }
            finally
            {
                _releaseWork.Set();
            }
        }

        /// <summary>
        /// The button is not there for work which was started with PerformWork.
        /// </summary>
        private void TestButtonHiddenWithoutDescription()
        {
            StartLongWait(null);
            var longWaitDlg = WaitForOpenForm<LongWaitDlg>();
            AssertEx.IsFalse(GetBackgroundButtonVisible(longWaitDlg));
            _releaseWork.Set();
            WaitForClosedForm(longWaitDlg);
            WaitForPerformWorkReturned();
            ResetForNextRun();
        }

        /// <summary>
        /// Work which has been cancelled but has not stopped yet can no longer be sent to the background.
        /// </summary>
        private void TestCanceledWorkIsNotBackgrounded()
        {
            _stopOnCancel = false;
            StartLongWait(JOB_DESCRIPTION);
            var longWaitDlg = WaitForOpenForm<LongWaitDlg>();
            AssertEx.IsTrue(_workStarted.Wait(WAIT_TIME));
            RunUI(() =>
            {
                longWaitDlg.CancelButton.PerformClick();
                AssertEx.IsFalse(FindBackgroundButton(longWaitDlg).Enabled);
                longWaitDlg.RunInBackground();
                AssertEx.IsTrue(longWaitDlg.Visible);
            });
            AssertEx.AreEqual(0, BackgroundJobs.Running.Length);
            _releaseWork.Set();
            WaitForClosedForm(longWaitDlg);
            WaitForPerformWorkReturned();
            AssertEx.AreEqual(LongWaitDlg.JobOutcome.canceled, _outcome);
            _stopOnCancel = true;
            ResetForNextRun();
        }

        private void TestWorkRunsOnAsAJob()
        {
            StartLongWait(JOB_DESCRIPTION);
            var longWaitDlg = WaitForOpenForm<LongWaitDlg>();
            AssertEx.IsTrue(_workStarted.Wait(WAIT_TIME));
            AssertEx.IsTrue(GetBackgroundButtonVisible(longWaitDlg));

            RunUI(longWaitDlg.RunInBackground);

            WaitForClosedForm(longWaitDlg);
            WaitForPerformWorkReturned();
            AssertEx.AreEqual(LongWaitDlg.JobOutcome.backgrounded, _outcome);

            var jobs = BackgroundJobs.Running;
            AssertEx.AreEqual(1, jobs.Length);
            var job = jobs[0];
            AssertEx.AreEqual(JOB_DESCRIPTION, job.Description);
            AssertEx.AreEqual(WORK_MESSAGE, job.Message);
            AssertEx.AreEqual(WORK_PERCENT, job.PercentComplete);

            TestExitAsksToStopJobs(job);
            TestCancelFromRunningJobsDlg(job);
            TestExitWaitsForStoppedJobs();
        }

        /// <summary>
        /// Exiting with a job running asks whether to stop it. The message names the job if there is only one, and otherwise
        /// says how many there are.
        /// </summary>
        private void TestExitAsksToStopJobs(JobProgressStatus job)
        {
            var messageDlg = ShowDialog<MultiButtonMsgDlg>(SkylineWindow.Close);
            RunUI(() => AssertEx.AreEqual(string.Format(
                    SkylineResources.SkylineWindow_AskToStopBackgroundJobs_Background_jobs_must_be_stopped_before_exiting___0__is_still_running__Do_you_want_to_stop_it_,
                    job.Description),
                messageDlg.Message));
            OkDialog(messageDlg, messageDlg.BtnCancelClick);
            AssertEx.IsFalse(SkylineWindow.IsDisposed);

            using (BackgroundJobs.Start(JOB_DESCRIPTION))
            {
                var messageDlgTwo = ShowDialog<MultiButtonMsgDlg>(SkylineWindow.Close);
                RunUI(() => AssertEx.AreEqual(string.Format(
                        SkylineResources.SkylineWindow_AskToStopBackgroundJobs_Background_jobs_must_be_stopped_before_exiting__Do_you_want_to_stop_the__0__jobs_that_are_still_running_,
                        2),
                    messageDlgTwo.Message));
                OkDialog(messageDlgTwo, messageDlgTwo.BtnCancelClick);
            }
            AssertEx.IsFalse(SkylineWindow.IsDisposed);
        }

        /// <summary>
        /// Answering OK stops the jobs and waits for them to end. Cancelling that wait stays in Skyline, and exiting again
        /// goes on waiting without asking.
        /// </summary>
        private void TestExitWaitsForStoppedJobs()
        {
            _stopOnCancel = false;
            ResetForNextRun();
            StartLongWait(JOB_DESCRIPTION);
            var startedDlg = WaitForOpenForm<LongWaitDlg>();
            AssertEx.IsTrue(_workStarted.Wait(WAIT_TIME));
            RunUI(startedDlg.RunInBackground);
            WaitForClosedForm(startedDlg);
            WaitForPerformWorkReturned();

            var messageDlg = ShowDialog<MultiButtonMsgDlg>(SkylineWindow.Close);
            var waitDlg = ShowDialog<LongWaitDlg>(messageDlg.ClickOk);
            // A job which starts during the wait is cancelled too
            using (var lateJob = BackgroundJobs.Start(JOB_DESCRIPTION))
            {
                AssertEx.IsTrue(lateJob.IsCancellationRequested);
            }
            OkDialog(waitDlg, waitDlg.CancelButton.PerformClick);
            AssertEx.IsFalse(SkylineWindow.IsDisposed);
            // Skyline is staying open, so jobs can run again
            using (var nextJob = BackgroundJobs.Start(JOB_DESCRIPTION))
            {
                AssertEx.IsFalse(nextJob.IsCancellationRequested);
            }
            AssertEx.AreEqual(1, BackgroundJobs.Running.Length);

            // There is no question this time, because every job has already been asked to stop
            var waitDlgAgain = ShowDialog<LongWaitDlg>(SkylineWindow.Close);
            OkDialog(waitDlgAgain, waitDlgAgain.CancelButton.PerformClick);
            AssertEx.IsFalse(SkylineWindow.IsDisposed);

            _releaseWork.Set();
            WaitForCondition(() => BackgroundJobs.Running.Length == 0);
        }

        /// <summary>
        /// Stops the job with the button in the list of running jobs.
        /// </summary>
        private void TestCancelFromRunningJobsDlg(JobProgressStatus job)
        {
            var runningJobsDlg = ShowDialog<RunningJobsDlg>(SkylineWindow.ShowRunningJobsDlg);
            RunUI(() =>
            {
                AssertEx.AreEqual(1, runningJobsDlg.JobCount);
                AssertEx.AreEqual(job.JobId, runningJobsDlg.SelectedJobId);
                runningJobsDlg.StopSelectedJob();
            });

            WaitForCondition(() => BackgroundJobs.Running.Length == 0);
            WaitForConditionUI(() => runningJobsDlg.JobCount == 0);
            OkDialog(runningJobsDlg, runningJobsDlg.Close);
        }

        /// <summary>
        /// Starts the work without waiting for it. If <paramref name="jobDescription"/> is null, the work cannot be sent to
        /// the background.
        /// </summary>
        private void StartLongWait(string jobDescription)
        {
            SkylineWindow.BeginInvoke(() =>
            {
                using (var longWaitDlg = new LongWaitDlg())
                {
                    if (jobDescription == null)
                    {
                        longWaitDlg.PerformWork(SkylineWindow, 0, DoWork);
                    }
                    else
                    {
                        _outcome = longWaitDlg.StartJob(SkylineWindow, 0, jobDescription, DoWork);
                    }
                }
                _performWorkReturned.Set();
            });
        }

        private void DoWork(IProgressMonitor progressMonitor)
        {
            IProgressStatus status = new ProgressStatus(WORK_MESSAGE).ChangePercentComplete(WORK_PERCENT);
            progressMonitor.UpdateProgress(status);
            _workStarted.Set();
            while (!(_stopOnCancel && progressMonitor.IsCanceled) && !_releaseWork.Wait(50))
            {
            }
        }

        private static bool GetBackgroundButtonVisible(LongWaitDlg longWaitDlg)
        {
            bool visible = false;
            RunUI(() => visible = FindBackgroundButton(longWaitDlg).Visible);
            return visible;
        }

        private static System.Windows.Forms.Control FindBackgroundButton(LongWaitDlg longWaitDlg)
        {
            var button = longWaitDlg.Controls.Find(@"btnBackground", true);
            AssertEx.AreEqual(1, button.Length);
            return button[0];
        }

        private void WaitForPerformWorkReturned()
        {
            AssertEx.IsTrue(_performWorkReturned.Wait(WAIT_TIME));
        }

        private void ResetForNextRun()
        {
            _workStarted.Reset();
            _performWorkReturned.Reset();
            _releaseWork.Reset();
        }
    }
}

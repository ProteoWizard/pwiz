/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using System.Threading;
using System.Windows.Forms;
using JetBrains.Annotations;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Controls
{
    public partial class LongWaitDlg : FormEx, ILongWaitBroker, ILongWaitForm
    {
        // ILongWaitForm: a LongWaitDlg exists only while it is driving a long-running operation, so it is
        // always "busy".
        public bool IsBusy => true;

        private readonly string _cancelMessage = string.Format(@" ({0})", ControlsResources.LongWaitDlg_PerformWork_canceled);

        private const int MAX_HEIGHT = 500;
        private readonly int _originalFormHeight;
        private readonly int _originalMessageHeight;
        private Control _parentForm;
        private Exception _exception;
        private int _progressValue = -1;
        private string _message;
        private DateTime _startTime;
        private readonly CancellationTokenSource _cancellationTokenSource;
        private ManualResetEvent _completionEvent;

        // The job the work was handed to when the user pressed "Run in Background". Set on the UI thread and read
        // on the work's thread, which goes on reporting progress to it long after this dialog is gone.
        private volatile BackgroundJob _backgroundJob;

        // The job which progress is reported to: the one above, or one which its owner passed to ReportToJob
        private volatile BackgroundJob _reportedJob;

        // these members should only be accessed in a block which locks on _lock
        #region synchronized members
        private readonly object _lock = new object();
        private bool _finished;
        private bool _windowShown;
        private bool _backgrounded;
        #endregion

        /// <summary>
        /// For operations where a change in the active document should
        /// cause the operation to fail.
        /// </summary>
        private readonly IDocumentContainer _documentContainer;

        public LongWaitDlg(IDocumentContainer documentContainer = null, bool allowCancel = true)
        {
            InitializeComponent();

            Icon = ImageResources.Skyline;

            _documentContainer = documentContainer;

            btnCancel.Visible = btnCancel.Enabled = IsCancellable = allowCancel;

            if (!IsCancellable)
                Height -= Height - btnCancel.Bottom;
            _originalFormHeight = Height;
            _originalMessageHeight = labelMessage.Height;
            _cancellationTokenSource = new CancellationTokenSource();
        }

        public string Message
        {
            get { return _message; }
            set
            {
                _message = value;
                ReportJobProgress();
            }
        }

        public int ProgressValue
        {
            get { return _progressValue; }
            set
            {
                Assume.IsTrue(value <= 100);
                _progressValue = value;
                ReportJobProgress();
            }
        }

        /// <summary>What became of the work <see cref="StartJob"/> ran.</summary>
        public enum JobOutcome
        {
            completed,
            canceled,
            /// <summary>The user sent it to the background; it is still running, as a job.</summary>
            backgrounded
        }

        // What the work is called once it is running in the background. Set by StartJob only, which is what makes
        // the button - and backgrounding at all - something a caller opts into.
        private string _jobDescription;

        public override string DetailedMessage
        {
            get { return string.Format(@"[{0}] {1} ({2}%)", Text, Message, ProgressValue); }
        }

        public bool IsCancellable { get; private set; }

        public void EnableCancelOption(bool enable)
        {
            // Work is done, but it's still nice to have the progress indicator visible for context while any final 
            // steps take place - but it's wrong to offer a cancellation option, so grey it out
            if (btnCancel != null && btnCancel.IsHandleCreated)
            {
                btnCancel.Invoke((Action) (() => btnCancel.Enabled = enable)); 
            }
        }

        public bool IsDocumentChanged(SrmDocument docOrig)
        {
            return _documentContainer != null && !ReferenceEquals(docOrig, _documentContainer.Document);
        }

        public DialogResult ShowDialog(Func<IWin32Window, DialogResult> show)
        {
            // If the window handle is created, show the message in its thread,
            // parented to it.  Otherwise, use the intended parent of this form.
            var parent = (IsHandleCreated ? this : _parentForm);
            DialogResult result = DialogResult.OK;
            parent.Invoke((Action) (() => result = show(parent)));
            return result;
        }

        public void SetProgressCheckCancel(int step, int totalSteps)
        {
            if (IsCanceled)
                throw new OperationCanceledException();
            ProgressValue = (int)(step * 100.0 / totalSteps);
        }

        // PerformWork always runs performWork to completion before returning (even on cancel, which is
        // cooperative), so the delegate is never stored for later. [InstantHandle] tells ReSharper this,
        // so callers can capture and then modify local variables without an "access to modified closure" warning.
        public void PerformWork(Control parent, int delayMillis, [InstantHandle] Action performWork)
        {
            var indefiniteWaitBroker = new IndefiniteWaitBroker(performWork);
            PerformWork(parent, delayMillis, indefiniteWaitBroker.PerformWork);
        }

        public IProgressStatus PerformWork(Control parent, int delayMillis, [InstantHandle] Action<IProgressMonitor> performWork)
        {
            var progressWaitBroker = new ProgressWaitBroker(performWork);
            PerformWork(parent, delayMillis, progressWaitBroker.PerformWork);
            if (progressWaitBroker.IsCanceled)
                return progressWaitBroker.Status.Cancel();
            return progressWaitBroker.Status;
        }

        /// <summary>
        /// Runs work that the user may send to the background, and reports what became of it. The same as
        /// <see cref="PerformWork(Control,int,Action{IProgressMonitor})"/> except that this dialog offers a "Run in
        /// Background" button: pressing it closes the dialog and returns from here with
        /// <see cref="JobOutcome.backgrounded"/>, leaving the work running as a job that reports to the status bar
        /// and can be cancelled there (Tools > Running Jobs).
        ///
        /// <para>It is a separate method, and not an option on PerformWork, because the work has to be written for
        /// it. The delegate OUTLIVES this call, so it must be SELF-CONTAINED: everything that finishes the
        /// operation - committing a file, reporting a result - has to happen inside it, since the caller resumes
        /// the moment the button is pressed and there is nobody left to do it afterwards. Work that applies its
        /// result to the document when it lands may not be run this way at all - the user goes on editing while it
        /// runs, and it would finish by overwriting what they did - nor may work that asks the user something part
        /// way through (the ShowDialog below), which has no window left to show it in once this one has closed.
        /// Everything else keeps calling PerformWork, whose delegate is always finished with by the time it
        /// returns.</para>
        /// </summary>
        /// <param name="parent">The window the dialog belongs to.</param>
        /// <param name="delayMillis">How long to let the work run before showing the dialog at all.</param>
        /// <param name="jobDescription">What the job is called in the status bar and the job list once it is
        /// backgrounded ("Exporting report 'Peak Areas'").</param>
        /// <param name="performWork">The work. Must be self-contained - see above.</param>
        public JobOutcome StartJob(Control parent, int delayMillis, string jobDescription,
            Action<IProgressMonitor> performWork)
        {
            _jobDescription = jobDescription;
            var progressWaitBroker = new ProgressWaitBroker(performWork);
            PerformWork(parent, delayMillis, progressWaitBroker.PerformWork);
            if (_backgroundJob != null)
                return JobOutcome.backgrounded;
            return IsCanceled ? JobOutcome.canceled : JobOutcome.completed;
        }

        public void PerformWork(Control parent, int delayMillis, [InstantHandle] Action<ILongWaitBroker> performWork)
        {
            _startTime = DateTime.UtcNow; // Said to be 117x faster than Now and this is for a delta
            _parentForm = parent;
            ManualResetEvent completionEvent = null;
            try
            {
                lock (this)
                {
                    Assume.IsNull(_completionEvent);
                    _completionEvent = completionEvent = new ManualResetEvent(false);
                }
//                Action<Action<ILongWaitBroker>> runner = RunWork;
//                _result = runner.BeginInvoke(performWork, runner.EndInvoke, null);
                ActionUtil.RunAsync(() => RunWork(performWork));

                // Wait as long as the caller wants before showing the progress
                // animation to the user.
//                _result.AsyncWaitHandle.WaitOne(delayMillis);

                // Return without notifying the user, if the operation completed
                // before the wait expired.
//                if (_result.IsCompleted)
                if (completionEvent.WaitOne(delayMillis))
                    return;

                progressBar.Value = Math.Max(0, _progressValue);
                UpdateLabelMessage();
                btnBackground.Visible = _jobDescription != null;

                ShowDialog(parent);
            }
            finally
            {
                // Once the work is in the background its failure is the job's to report (FinishBackgroundJob), even
                // when it failed before this line was reached. StartJob tells the caller only that it was backgrounded.
                var x = _backgroundJob == null ? _exception : null;

                // Get rid of this window before leaving this function
                Dispose();
                lock (this)
                {
                    if (completionEvent != null)
                    {
                        _completionEvent = null;
                    }
                }
                completionEvent?.Dispose();

                if (IsCanceled && null != x)
                {
                    if (x.HasException<OperationCanceledException>())
                    {
                        x = null;
                    }
                }

                if (x != null)
                {
                    ExceptionUtil.WrapAndThrowException(x);
                }
            }
        }

        /// <summary>
        /// When this dialog is shown, it is necessary to check whether the background job has completed.
        /// If it has, then this dialog needs to be closed right now.
        /// If the background job has not yet completed, then this dialog will be closed by the finally
        /// block in <see cref="RunWork"/>.
        /// </summary>
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            lock (_lock)
            {
                if (_finished)
                {
                    Close();
                }
                else
                {
                    _windowShown = true;
                }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            lock (_lock)
            {
                if (!_finished && !_backgrounded)
                {
                    // If the user is trying to close this form, then treat it the
                    // same as if they had hit "Cancel".
                    OnClickedCancel();
                    e.Cancel = true;
                    return;
                }
                _windowShown = false;
            }
            UpdateTaskbarProgress(TaskbarProgress.TaskbarStates.NoProgress, null);
            base.OnFormClosing(e);
        }


        private void RunWork(Action<ILongWaitBroker> performWork)
        {
            try
            {
                // Called in a UI thread
                LocalizationHelper.InitThread();
                performWork(this);
            }
            catch (Exception x)
            {
                // Simulate a cancel click if the exception thrown has the right type
                if (x.HasException<CancelClickedTestException>())
                    _cancellationTokenSource.Cancel();
                
                _exception = x;
            }
            finally
            {
                lock (_lock)
                {
                    _finished = true;
                    if (_windowShown)
                    {
                        BeginInvoke(FinishDialog);
                    }
                }

                lock (this)
                {
                    _completionEvent?.Set();
                }

                FinishBackgroundJob();
            }
        }

        /// <summary>
        /// Ends the job this work was sent to, if it was sent to one. This is where a backgrounded operation
        /// reports what became of it: <see cref="PerformWork(Control,int,Action{ILongWaitBroker})"/> returned when
        /// the user pressed the button, so the caller that would have been thrown the exception, or seen the
        /// operation through, is long gone.
        /// </summary>
        private void FinishBackgroundJob()
        {
            var job = _backgroundJob;
            if (job == null)
                return;

            // A cancel is not a failure to report - the same rule PerformWork applies to what it rethrows.
            if (_exception != null && !(IsCanceled && _exception.HasException<OperationCanceledException>()))
            {
                job.Failed(_exception);
            }
            job.Dispose();
        }

        private void FinishDialog()
        {
            if (!_cancellationTokenSource.IsCancellationRequested)
            {
                var runningTime = DateTime.UtcNow.Subtract(_startTime);
                
                // Only show 100% progress if the operation completed successfully (no exception)
                if (_exception == null)
                {
                    // Show complete status before returning.
                    progressBar.Value = _progressValue = 100;
                    UpdateLabelMessage();
                    // Display the final complete status for one second, or 10% of the time the job ran for,
                    // whichever is shorter
                    int finalDelayTime = Math.Min(1000, (int) (runningTime.TotalMilliseconds/10));
                    if (finalDelayTime > 0)
                    {
                        timerClose.Interval = finalDelayTime;
                        timerClose.Enabled = true;
                        return;
                    }
                }
                // If there was an exception, don't show 100% progress - just close immediately
            }
            Close();
        }

        public bool IsCanceled
        {
            get { return _cancellationTokenSource.IsCancellationRequested; }
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            OnClickedCancel();
        }

        private void btnBackground_Click(object sender, EventArgs e)
        {
            RunInBackground();
        }

        /// <summary>
        /// Hands the running work to a <see cref="BackgroundJob"/> and closes this dialog, which returns
        /// <see cref="StartJob"/> to its caller while the work goes on. From here the job reports its progress to
        /// the main window's status bar, and cancelling the job is what stops it - it is registered to trip this
        /// dialog's own cancellation, so the work goes on watching the one token it always has.
        /// </summary>
        public void RunInBackground()
        {
            lock (_lock)
            {
                // Nothing to hand over: the work either finished while the user was reaching for the button, or
                // was never started by StartJob, the only caller that says what a job of it would be called. Cancelled
                // work is not handed over either, because it is about to end without doing what the job says.
                if (_finished || _backgrounded || IsCanceled || _jobDescription == null)
                    return;
                _backgroundJob = BackgroundJobs.Start(_jobDescription);
                _backgrounded = true;
                // Inside the lock: once it is released the work can finish and dispose the job, after which its
                // token cannot be read and a progress report would put it back on the status bar.
                ReportToJob(_backgroundJob);
            }
            Close();
        }

        /// <summary>
        /// Reports the progress of the work to <paramref name="job"/> as well, and cancels the work when the job is
        /// cancelled. The work must not report progress after the job has been disposed.
        /// </summary>
        public void ReportToJob(BackgroundJob job)
        {
            _reportedJob = job;
            job.CancellationToken.Register(() => _cancellationTokenSource.Cancel());
            ReportJobProgress();
        }

        // Every report the work makes passes through Message and ProgressValue, so this is the one place that has
        // to forward.
        private void ReportJobProgress()
        {
            _reportedJob?.UpdateProgress(_message, _progressValue);
        }

        private void OnClickedCancel()
        {
            if (!_cancellationTokenSource.IsCancellationRequested)
            {
                _cancellationTokenSource.Cancel();
                btnBackground.Enabled = false;
                labelMessage.Text += _cancelMessage;
            }
        }

        private void timerUpdate_Tick(object sender, EventArgs e)
        {
            var progressValue = _progressValue;
            if (progressValue == -1)
            {
                progressBar.Style = ProgressBarStyle.Marquee;
                UpdateTaskbarProgress(TaskbarProgress.TaskbarStates.Indeterminate, null);
            }
            else
            {
                progressBar.Style = ProgressBarStyle.Continuous;
                progressBar.Value = progressValue;
                UpdateTaskbarProgress(TaskbarProgress.TaskbarStates.Normal, progressBar.Value);
            }

            UpdateLabelMessage();
        }

        private void UpdateLabelMessage()
        {
            if (_message == null)
            {
                return;
            }

            string newMessage = _message +
                                (_cancellationTokenSource.IsCancellationRequested ? _cancelMessage : string.Empty);
            if (Equals(newMessage, labelMessage.Text))
            {
                return;
            }

            labelMessage.Text = newMessage;
            int formGrowth = Math.Max(labelMessage.Height - _originalMessageHeight, 0);
            int newHeight = _originalFormHeight + Math.Min(formGrowth, MAX_HEIGHT);
            if (newHeight > Height)
            {
                Height = _originalFormHeight + formGrowth;
            }
        }

        protected virtual void UpdateTaskbarProgress(TaskbarProgress.TaskbarStates state, int? percentComplete)
        {
            if (Program.MainWindow != null)
                Program.MainWindow.UpdateTaskbarProgress(state, percentComplete);
            else if (Program.StartWindow != null)
                Program.StartWindow.UpdateTaskbarProgress(state, percentComplete);
        }

        private void timerClose_Tick(object sender, EventArgs e)
        {
            Close();
        }

        public CancellationToken CancellationToken { get { return _cancellationTokenSource.Token; } }

        private sealed class IndefiniteWaitBroker
        {
            private readonly Action _performWork;

            public IndefiniteWaitBroker(Action performWork)
            {
                _performWork = performWork;
            }

            public void PerformWork(ILongWaitBroker broker)
            {
                _performWork();
            }
        }
    }
}

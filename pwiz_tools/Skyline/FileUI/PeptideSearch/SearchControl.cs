/*
 * Original author: Viktoria Dorfer <viktoria.dorfer .at. fh-hagenberg.at>,
 *                  Bioinformatics Research Group, University of Applied Sciences Upper Austria
 *
 * Copyright 2020 University of Applied Sciences Upper Austria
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
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using pwiz.Common.Collections;
using pwiz.Common.Controls;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.FileUI.PeptideSearch
{
    public abstract partial class SearchControl : WizardPageControl, IProgressMonitor
    {
        public Action<IProgressStatus> UpdateUI;

        public delegate void SearchFinishedDelegate(bool success);
        public event SearchFinishedDelegate SearchFinished;
        protected virtual void OnSearchFinished(bool success)
        {
            SearchFinished?.Invoke(success);
        }

        protected class ProgressEntry
        {
            public ProgressEntry(DateTime timestamp, string message)
            {
                Timestamp = timestamp;
                Message = message;
            }

            public DateTime Timestamp { get; }
            public string Message { get; }

            public string ToString(bool showTimestamp)
            {
                // ReSharper disable LocalizableElement
                return showTimestamp ? $"[{Timestamp.ToString("yyyy/MM/dd HH:mm:ss")}]  {Message}" : Message;
                // ReSharper restore LocalizableElement
            }

            public override string ToString()
            {
                return ToString(true); // For debugging convenience
            }

        }

        protected List<ProgressEntry> _progressTextItems = new List<ProgressEntry>();

        private readonly int _timestampsToLogGap;
        private IProgressStatus _lastProgressSent; // Set by the threads reporting progress; a race only sends a status twice

        public SearchControl()
        {
            InitializeComponent();
            _timestampsToLogGap = btnOpenLog.Left - showTimestampsCheckbox.Right;
            PlaceTimestampsCheckbox(false);
            UpdateUI = UpdateSearchEngineProgress;
        }

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <remarks>Moved from .Designer.cs file.</remarks>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            _cancelToken?.Cancel();

            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        protected virtual void UpdateTaskbarProgress(TaskbarProgress.TaskbarStates state, int? percentComplete)
        {
            if (Program.MainWindow != null)
                Program.MainWindow.UpdateTaskbarProgress(state, percentComplete);
        }

        public interface IProgressLock
        {
            int? LockLineCount { get; }
            /// <summary>Highest percent complete the progress bar shows while this lock is set, or null for no limit.</summary>
            int? MaxPercentComplete { get; }
            string FilterMessage(string message);
        }

        private IProgressLock _progressLock;

        public IProgressLock ProgressLock
        {
            get
            {
                return _progressLock;
            }
            set
            {
                bool unlocking = IsProgressLocked && value == null;
                _progressLock = value;
                if (unlocking)
                    RefreshProgressTextbox();
            }
        }

        public bool IsProgressLocked
        {
            get
            {
                return (_progressLock?.LockLineCount ?? int.MaxValue) <= _progressTextItems.Count;
            }
        }

        protected int lastSegment = -1;
        protected string lastMessage;
        protected string lastSegmentName;
        protected void UpdateSearchEngineProgress(IProgressStatus status)
        {
            string message = status.IsError ? status.ErrorException.ToString() : status.Message;

            if (status.IsError)
            {
                _errorShown = true;
                MessageDlg.ShowWithException(Program.MainWindow, status.ErrorException.Message, status.ErrorException);
                return;
            }

            // set progressBarText with the first message for a segment
            if (status.SegmentCount > 0 && status.Segment != lastSegment)
            {
                lastSegment = status.Segment;
            }

            if (status.SegmentName != lastSegmentName)
            {
                lastSegmentName = status.SegmentName;
                progressBar.CustomText = status.SegmentName;
            }

            if (!status.WarningMessage.IsNullOrEmpty() && status.WarningMessage != lastMessage)
            {
                lastMessage = message = status.WarningMessage;
                progressBar.CustomText = status.WarningMessage;
            }

            int percentComplete = status.PercentComplete;
            if (status.SegmentCount > 0)
                percentComplete = status.Segment * 100 / status.SegmentCount + status.ZoomedPercentComplete / status.SegmentCount;
            if (ProgressLock?.MaxPercentComplete != null)
                percentComplete = Math.Min(percentComplete, ProgressLock.MaxPercentComplete.Value);

            if (!IsProgressLocked)
            {
                UpdateTaskbarProgress(TaskbarProgress.TaskbarStates.Normal, percentComplete);
                if (status.PercentComplete == -1)
                    progressBar.Style = ProgressBarStyle.Marquee;
                else
                {
                    progressBar.Value = percentComplete;
                    progressBar.Style = ProgressBarStyle.Continuous;
                }
            }

            // look at the last 10 lines for the same message and if found do not relog the same message
            if (Enumerable.Range(Math.Max(0, _progressTextItems.Count - 10), Math.Min(10, _progressTextItems.Count))
                .Any(i => _progressTextItems[i].Message == message))
            {
                return;
            }

            if (message.EndsWith(@"%") && double.TryParse(message.Substring(0, message.Length - 1), out _))
            {
                // Don't update text if the message is just a percent complete update (e.g. "13%") - that gets parsed in ProcessRunner.Run
                return;
            }

            if (ProgressLock != null)
            {
                message = ProgressLock.FilterMessage(message);
                if (string.IsNullOrEmpty(message))
                    return;
            }

            var newEntry = new ProgressEntry(DateTime.Now, message);
            _progressTextItems.Add(newEntry);
            if (!IsProgressLocked)
                txtSearchProgress.AppendLineWithAutoScroll($@"{newEntry.ToString(showTimestampsCheckbox.Checked)}{Environment.NewLine}");
        }

        public void SetProgressBarDisplayStyle(ProgressBarDisplayText style)
        {
            progressBar.DisplayStyle = style;
        }

        public void SetProgressBarText(string message)
        {
            progressBar.CustomText = message;
            if (progressBar.DisplayStyle == ProgressBarDisplayText.CustomText)
            {
                Invalidate();
            }
        }

        public ProgressBar ProgressBar => progressBar;

        public int PercentComplete => progressBar.Value;

        protected CancellationTokenSource _cancelToken;
        private bool _errorShown;

        public abstract void RunSearch();

        /// <summary>
        /// Runs <paramref name="work"/> on a background thread after the search, reporting into this
        /// control's log and progress bar, with the Cancel button canceling it. Calls
        /// <paramref name="finished"/> on the UI thread with true when the work completed.
        /// </summary>
        public void RunAfterSearch(Action<IProgressMonitor, CancellationToken> work, Action<bool> finished)
        {
            var cancelToken = _cancelToken = new CancellationTokenSource();
            _errorShown = false;
            _lastProgressSent = null;
            btnCancel.Enabled = progressBar.Visible = true;
            ActionUtil.RunAsync(() =>
            {
                bool success;
                try
                {
                    work(new AfterSearchProgressMonitor(this), cancelToken.Token);
                    success = !cancelToken.IsCancellationRequested;
                }
                catch (Exception x) when (x is OperationCanceledException || cancelToken.IsCancellationRequested)
                {
                    // Steps that wrap a cancel in their own error are still a cancel
                    success = false;
                }
                catch (Exception x)
                {
                    success = false;
                    Invoke(new MethodInvoker(() =>
                    {
                        UpdateSearchEngineProgress(new ProgressStatus(x.Message));
                        // A step may already have shown its error (e.g. the library build) before failing
                        if (!_errorShown)
                            UpdateSearchEngineProgress(new ProgressStatus().ChangeErrorException(x));
                    }));
                }

                Invoke(new MethodInvoker(() =>
                {
                    if (cancelToken.IsCancellationRequested)
                        UpdateSearchEngineProgress(new ProgressStatus(Resources.DDASearchControl_SearchProgress_Search_canceled));
                    UpdateTaskbarProgress(TaskbarProgress.TaskbarStates.NoProgress, 0);
                    btnCancel.Enabled = false;
                    progressBar.Visible = success;
                    if (success)
                    {
                        progressBar.Style = ProgressBarStyle.Continuous;
                        progressBar.Value = 100;
                    }
                    finished(success);
                    OnSearchFinished(success);
                }));
            }, @"Peptide search follow-up thread");
        }

        /// <summary>
        /// Adds a line to the log, for a summary written when the work is done.
        /// </summary>
        public void AddLogLine(string message)
        {
            // A log line alone leaves the progress bar as it is
            int percent = progressBar.Style == ProgressBarStyle.Marquee ? -1 : progressBar.Value;
            UpdateSearchEngineProgress(new ProgressStatus(message).ChangePercentComplete(percent));
        }

        protected IProgressStatus UpdateSearchEngineProgressMilestone(IProgressStatus status,
            bool success, int segmentsComplete, string cancelledMessage, string failedMessage, string succeededMessage)
        {
            if (_cancelToken.IsCancellationRequested)
            {
                UpdateSearchEngineProgress(status = status.ChangeMessage(cancelledMessage));
                progressBar.Visible = false;
            }
            else if (!success)
            {
                UpdateSearchEngineProgress(status = status.ChangeMessage(failedMessage));
                Cancel();
            }
            else
            {
                if (segmentsComplete == status.SegmentCount)
                    status = status.ChangeSegments(0, 0);

                status = status.ChangeMessage(succeededMessage).Complete();
                UpdateSearchEngineProgress(status);

                if (status.SegmentCount > segmentsComplete)
                    status = status.ChangeSegments(segmentsComplete, status.SegmentCount);
            }

            return status;
        }

        protected void SearchEngine_MessageNotificationEvent(object sender, IProgressStatus status)
        {
            if (InvokeRequired)
            {
                Invoke(UpdateUI, status);
            }
        }

        public bool CanCancel => btnCancel.Enabled;

        public void Cancel()
        {
            _cancelToken?.Cancel();
            btnCancel.Enabled = false;
        }

        public override bool CanWizardClose()
        {
            if (btnCancel.Enabled)
            {
                if (DialogResult.Yes == MessageDlg.Show(Parent,
                        PeptideSearchResources.SearchControl_CanWizardClose_Cannot_close_wizard_while_the_search_is_running_, false,
                        MessageBoxButtons.YesNo))
                {
                    Cancel();
                    SearchFinished += _ => ParentForm?.Close();
                }
                return false;
            }
            return base.CanWizardClose();
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            Cancel();
        }

        private void showTimestampsCheckbox_CheckedChanged(object sender, EventArgs e)
        {
            RefreshProgressTextbox();
        }

        private void btnOpenLog_Click(object sender, EventArgs e)
        {
            OpenLog();
        }

        /// <summary>
        /// The file the search engine's console output is written to as it runs, for an engine that
        /// keeps one beside its output; null when there is none, which hides the Open Log button.
        /// </summary>
        public string LogFilePath { get; private set; }

        public bool CanOpenLog => btnOpenLog.Visible;

        protected void SetLogFilePath(string logFilePath)
        {
            LogFilePath = logFilePath;
            bool showLog = !string.IsNullOrEmpty(logFilePath);
            btnOpenLog.Visible = showLog;
            PlaceTimestampsCheckbox(showLog);
        }

        private void PlaceTimestampsCheckbox(bool showLog)
        {
            // Right aligned with the progress box, or left of the Open Log button when there is a log.
            int right = showLog ? btnOpenLog.Left - _timestampsToLogGap : btnOpenLog.Right;
            showTimestampsCheckbox.Left = right - showTimestampsCheckbox.Width;
        }

        /// <summary>
        /// Opens <see cref="LogFilePath"/> in the application registered for it, the way a user
        /// follows a long search outside Skyline; the file is appended to as the engine runs.
        /// </summary>
        public void OpenLog()
        {
            if (!File.Exists(LogFilePath))
            {
                MessageDlg.Show(this, string.Format(PeptideSearchResources.SearchControl_OpenLog_The_log_file__0__has_not_been_written_yet_, LogFilePath));
                return;
            }
            try
            {
                ProcessEx.OpenInShell(LogFilePath);
            }
            catch (Exception x)
            {
                MessageDlg.ShowWithException(this, x.Message, x);
            }
        }

        private void RefreshProgressTextbox()
        {
            txtSearchProgress.Clear();
            txtSearchProgress.AppendText(TextUtil.LineSeparate(_progressTextItems.Select(entry
                => entry.ToString(showTimestampsCheckbox.Checked))) + Environment.NewLine);

        }

        public string LogText => txtSearchProgress.Text;

        public bool HasUI => true;
        public bool IsCanceled => _cancelToken.IsCancellationRequested;

        /// progress updates from AbstractDdaConverter (should be prefixed by the file currently being processed)
        public virtual UpdateProgressResponse UpdateProgress(IProgressStatus status)
        {
            return ShowProgress(status);
        }

        private UpdateProgressResponse ShowProgress(IProgressStatus status)
        {
            if (IsCanceled)
                return UpdateProgressResponse.cancel;

            if (InvokeRequired)
            {
                // A step that reports once per item (e.g. per library entry or protein) would otherwise
                // wait on the UI thread for every item, though what it shows changes once per percent
                if (IsUnchangedProgress(_lastProgressSent, status))
                    return UpdateProgressResponse.normal;
                _lastProgressSent = status;
                Invoke(new MethodInvoker(() => ShowProgress(status)));
            }
            else
            {
                UpdateSearchEngineProgress(status);
            }

            return UpdateProgressResponse.normal;
        }

        /// <summary>
        /// Shows the progress of the steps after the search as they report it, not through an engine's
        /// <see cref="UpdateProgress"/> (e.g. Hardklor's, which counts the steps of its own search).
        /// </summary>
        private class AfterSearchProgressMonitor : IProgressMonitor
        {
            private readonly SearchControl _control;

            public AfterSearchProgressMonitor(SearchControl control)
            {
                _control = control;
            }

            public bool IsCanceled => _control.IsCanceled;
            public bool HasUI => true;

            public UpdateProgressResponse UpdateProgress(IProgressStatus status)
            {
                return _control.ShowProgress(status);
            }
        }

        private static bool IsUnchangedProgress(IProgressStatus last, IProgressStatus status)
        {
            return last != null && last.State == status.State && last.ProgressEqual(status) &&
                   last.ZoomedPercentComplete == status.ZoomedPercentComplete && last.Segment == status.Segment &&
                   Equals(last.SegmentName, status.SegmentName) && Equals(last.Message, status.Message) &&
                   Equals(last.WarningMessage, status.WarningMessage) && ReferenceEquals(last.ErrorException, status.ErrorException);
        }

        public class ParallelRunnerProgressControl : MultiProgressControl, IProgressMonitor
        {
            private readonly SearchControl _hostControl;

            public ParallelRunnerProgressControl(SearchControl hostControl)
            {
                _hostControl = hostControl;
                ProgressSplit.Panel2Collapsed = true;
            }

            // ReSharper disable once InconsistentlySynchronizedField
            public bool IsCanceled => _hostControl.IsCanceled;

            public UpdateProgressResponse UpdateProgress(IProgressStatus status)
            {
                if (IsCanceled || status.IsCanceled)
                    return UpdateProgressResponse.cancel;

                var match = Regex.Match(status.Message, @"(.*)\:\:(.*)");
                Assume.IsTrue(match.Success && match.Groups.Count == 3,
                    @"ParallelRunnerProgressDlg requires a message like file::message to indicate which file's progress is being updated");

                lock (this)
                {
                    // only make the MultiProgressControl visible if it's actually used
                    if (RowCount == 0)
                    {
                        var hostDialog = _hostControl.Parent;
                        hostDialog.BeginInvoke(new MethodInvoker(() =>
                        {
                            _hostControl.progressSplitContainer.Panel1Collapsed = false;
                            hostDialog.Size = new Size(Math.Min(
                                Screen.FromControl(hostDialog).Bounds.Width * 90 / 100,
                                hostDialog.Width * 2), hostDialog.Height);
                        }));
                    }

                    string name = match.Groups[1].Value;
                    string message = match.Groups[2].Value;
                    Update(name, status.PercentComplete, message, status.ErrorException != null);
                    return IsCanceled ? UpdateProgressResponse.cancel : UpdateProgressResponse.normal;
                }
            }

            public bool HasUI => true;
        }
    }
}

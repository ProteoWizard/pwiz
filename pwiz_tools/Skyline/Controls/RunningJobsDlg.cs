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
using pwiz.Skyline.Model.Util;
using System;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;

namespace pwiz.Skyline.Controls
{
    /// <summary>
    /// Shows the <see cref="BackgroundJobs"/> which are running and lets the user stop them.
    /// </summary>
    public partial class RunningJobsDlg : FormEx
    {
        public RunningJobsDlg()
        {
            InitializeComponent();
            Icon = ImageResources.Skyline;
            RefreshJobs();
        }

        /// <summary>
        /// Updates the rows in place, so that the selected job stays selected.
        /// </summary>
        private void RefreshJobs()
        {
            var jobs = BackgroundJobs.Running;
            listJobs.BeginUpdate();
            try
            {
                foreach (var item in listJobs.Items.Cast<ListViewItem>().ToArray())
                {
                    if (jobs.All(job => !Equals(job.JobId, item.Tag)))
                    {
                        listJobs.Items.Remove(item);
                    }
                }

                foreach (var job in jobs)
                {
                    var item = listJobs.Items.Cast<ListViewItem>().FirstOrDefault(row => Equals(job.JobId, row.Tag));
                    if (item == null)
                    {
                        item = new ListViewItem(job.Description) { Tag = job.JobId };
                        item.SubItems.Add(string.Empty);
                        item.SubItems.Add(string.Empty);
                        listJobs.Items.Add(item);
                    }
                    else
                    {
                        item.Text = job.Description;
                    }
                    item.SubItems[1].Text = job.Message ?? string.Empty;
                    item.SubItems[2].Text = GetProgressText(job);
                }

                // Keep a job selected, so that Stop Job always has something to act on
                if (listJobs.SelectedItems.Count == 0 && listJobs.Items.Count > 0)
                {
                    listJobs.Items[0].Selected = true;
                }
            }
            finally
            {
                listJobs.EndUpdate();
            }
            UpdateButtons();
        }

        private string GetProgressText(JobProgressStatus job)
        {
            if (BackgroundJobs.IsCancelRequested(job.JobId))
                return ControlsResources.RunningJobsDlg_GetProgressText_Stopping;
            if (job.PercentComplete < 0)
                return string.Empty;
            return job.PercentComplete.ToString(@"0'%'", CultureInfo.CurrentCulture);
        }

        private void UpdateButtons()
        {
            btnStopJob.Enabled = SelectedJobId.HasValue;
        }

        public Guid? SelectedJobId
        {
            get
            {
                var item = listJobs.SelectedItems.Cast<ListViewItem>().FirstOrDefault();
                return (Guid?) item?.Tag;
            }
        }

        /// <summary>
        /// Asks the selected job to stop. Its row stays, reading "Stopping", until the job has ended.
        /// </summary>
        public void StopSelectedJob()
        {
            var jobId = SelectedJobId;
            if (jobId.HasValue)
            {
                BackgroundJobs.Cancel(jobId.Value);
            }
            RefreshJobs();
        }

        public int JobCount
        {
            get { return listJobs.Items.Count; }
        }

        private void timerRefresh_Tick(object sender, EventArgs e)
        {
            RefreshJobs();
        }

        private void listJobs_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateButtons();
        }

        private void btnStopJob_Click(object sender, EventArgs e)
        {
            StopSelectedJob();
        }
    }
}

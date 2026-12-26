/*
 * Original author: Shannon Joyner <sjoyner .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2011 University of Washington - Seattle, WA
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
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Windows.Forms;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.UtilUI;

namespace pwiz.Skyline.Alerts
{
    public partial class ReportErrorDlg : FormEx
    {
        /// <summary>
        /// The maximum size of an attachment to include in an error report.
        /// This number needs to be less than the "Maximum file size, in bytes, to allow in database BLOBs"
        /// setting on the Skyline website (which is currently set to 50,000,000)
        /// </summary>
        public const int MAX_ATTACHMENT_SIZE = ErrorReport.MAX_ATTACHMENT_SIZE;

        private ErrorReport _report;

        public static string UserGuid
        {
            get { return ErrorReport.UserGuid; }
        }

        protected ReportErrorDlg()
        {
        }

        /// <summary>The exception message shown in the dialog (what went wrong) -- e.g. so the AI connector's
        /// form gate can report this "Unexpected Error" dialog the way it reports a CommonAlertDlg.</summary>
        public override string DetailedMessage => _report.ExceptionMessage;

        public ReportErrorDlg(Exception e, StackTrace stackTraceExceptionCaughtAt)
        {
            Init(e.GetType().Name, e.Message, ExceptionUtil.GetExceptionText(e, stackTraceExceptionCaughtAt));

            // The user can choose to send the error report unless he's running the daily version,
            // which automatically sends the report.
            if (ErrorReport.IsSentAutomatically)
            {
                btnOK.Visible = false;
                btnOK.DialogResult = DialogResult.None;

                btnCancel.Text = btnOK.Text;
                btnCancel.DialogResult = DialogResult.OK;
                btnCancel.Click += btnOK_Click;
                AcceptButton = btnCancel;

                SetIntroText(
                    AlertsResources.ReportErrorDlg_ReportErrorDlg_An_unexpected_error_has_occurred_as_shown_below,
                    AlertsResources.ReportErrorDlg_ReportErrorDlg_An_error_report_will_be_posted);
            }
        }

        protected void Init(string exceptionType, string exceptionMessage, string stackTraceText)
        {
            InitializeComponent();

            _report = new ErrorReport(exceptionType, exceptionMessage, stackTraceText);

            Icon = ImageResources.Skyline;
            tbErrorDescription.Text = exceptionMessage;
            tbSourceCodeLocation.Text = stackTraceText;
        }

        protected virtual string PostTitle
        {
            get { return _report.PostTitle; }
        }

        public void OkDialog()
        {
            using (var detailedReportErrorDlg = new DetailedReportErrorDlg())
            {
                if (detailedReportErrorDlg.ShowDialog(this) == DialogResult.OK)
                {
                    var skyFile = detailedReportErrorDlg.SkylineFileBytes;
                    _report.Email = detailedReportErrorDlg.Email;
                    _report.Message = detailedReportErrorDlg.Message;

                    SendErrorReportAttachment(detailedReportErrorDlg.ScreenShots, skyFile, detailedReportErrorDlg.IsTest);
                }
                else
                {
                    DialogResult = DialogResult.Cancel;
                }
            }
        }

        private void SendErrorReportAttachment(IEnumerable<Image> screenShots, byte[] skyFileBytes, bool isTest)
        {
            if (isTest) // We don't want to be submitting an exception every time the ReportErrorDlgTest is run.
            {
                DialogResult = DialogResult.OK;
                return;
            }

            var files = new Dictionary<string, byte[]>();
            foreach (var screenShot in screenShots)
            {
                var memoryStream = new MemoryStream();
                screenShot.Save(memoryStream, ImageFormat.Jpeg);
                string name = @"Image-" + (files.Count + 1) + @".jpg";
                files.Add(name, memoryStream.ToArray());
            }

            if (skyFileBytes != null)
            {
                files.Add(@"skylineFile.sky", skyFileBytes);
            }
       
            _report.Post(PostTitle, files);

            DialogResult = DialogResult.OK;
        }

        private string MessageBody
        {
            get { return _report.MessageBody; }
        }

        protected void SetTitleAndIntroText(string title, string line1, string line2)
        {
            Text = title;
            SetIntroText(line1, line2);
        }

        private void SetIntroText(string line1, string line2)
        {
            lblReportError.Text = new StringBuilder()
                .AppendLine(line1)
                .Append(line2)
                .ToString();
        }

        private void btnClipboard_Click(object sender, EventArgs e)
        {
            ClipboardHelper.SetClipboardText(this, MessageBody);
        }

        private void btnOK_Click(object sender, EventArgs e)
        {
            OkDialog();
        }
    }
}

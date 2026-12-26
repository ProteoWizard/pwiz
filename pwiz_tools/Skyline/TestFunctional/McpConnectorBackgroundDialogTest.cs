/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4.8) <noreply .at. anthropic.com>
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
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.DataBinding.Layout;
using pwiz.Skyline.Controls.Databinding;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Cancels an operation on the Document Grid which occupies the main window's thread, as a long paste does. Most
    /// of the tool service needs that thread, so the only way to stop the operation is as a job: listing and
    /// cancelling jobs must work while the thread is busy.
    /// </summary>
    [TestClass]
    public class McpConnectorBackgroundDialogTest : McpConnectorTest
    {
        private const string PROGRESS_MESSAGE = "Working on the grid";

        private volatile bool _workSawCancel;

        // Set by the test to release the main window's thread however the test ended
        private volatile bool _stopWork;

        [TestMethod]
        public void TestMcpConnectorBackgroundDialog()
        {
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            StartToolService();

            RunUI(() =>
            {
                SkylineWindow.Paste("PEPTIDEK\r\nELVISK");
                SkylineWindow.ShowDocumentGrid(true);
            });
            var documentGrid = WaitForOpenForm<DocumentGridForm>();
            RunUI(() => documentGrid.ChooseView(Resources.SkylineViewContext_GetDocumentGridRowSources_Peptides));
            WaitForConditionUI(() => documentGrid.IsComplete && documentGrid.RowCount > 0);
            // The protein metadata loader replaces the document soon after the paste
            var document = WaitForDocumentLoaded();

            // The operation waits to be cancelled, where a real paste would have to be long enough to be caught running
            string description = UtilResources.DataGridViewPasteHandler_DataGridViewOnKeyDown_Paste;
            try
            {
                SkylineWindow.BeginInvoke((Action) (() =>
                {
                    var grid = documentGrid.DataGridView;
                    grid.CurrentCell = grid.Rows[0].Cells.Cast<DataGridViewCell>().First(cell => cell.Visible);
                    BoundDataGridViewPasteHandler.Attach(grid, documentGrid.BindingListSource).PerformUndoableOperation(
                        description, broker =>
                        {
                            broker.Message = PROGRESS_MESSAGE;
                            while (!broker.IsCanceled && !_stopWork)
                                Thread.Sleep(20);
                            _workSawCancel = broker.IsCanceled;
                            return false;
                        }, new BatchModifyInfo(BatchModifyAction.Paste, string.Empty, RowFilter.Empty));
                }));

                WaitForCondition(() => McpConnector.GetRunningJobs().Any(job => job.Message == PROGRESS_MESSAGE));
                var runningJob = McpConnector.GetRunningJobs().Single();
                Assert.AreEqual(description, runningJob.Description);

                AssertComplete(McpConnector.CancelJob(runningJob.Id));
                WaitForCondition(() => _workSawCancel);
            }
            finally
            {
                _stopWork = true;
            }

            WaitForCondition(() => McpConnector.GetRunningJobs().Length == 0);
            // The main window's thread is free again, so this call which needs it returns
            Assert.IsTrue(McpConnector.GetOpenForms().Any(form => form.Type == nameof(DocumentGridForm)));
            Assert.AreSame(document, SkylineWindow.Document);
        }
    }
}

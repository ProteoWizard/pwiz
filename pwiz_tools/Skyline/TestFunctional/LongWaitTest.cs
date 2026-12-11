/*
 * Original author: Don Marsh <donmarsh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2014 University of Washington - Seattle, WA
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
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline;
using pwiz.Skyline.Controls;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    [TestClass]
    public class LongWaitTest : AbstractFunctionalTest
    {
        [TestMethod]
        public void TestLongWait()
        {
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            TestWorkOutlivesDestroyedWindow();

            // Test non-cancellable dialog.
            RunUI(() => // Must start from same thread as Program.MainWindow
            {
                using (var longWaitDlg = new LongWaitDlg(null, false))
                {
                    longWaitDlg.PerformWork(Program.MainWindow, 20, () =>
                    {
                        for (int i = 0; i < 100; i += 10)
                        {
                            Thread.Sleep(5);
                            longWaitDlg.ProgressValue = i;
                        }
                    });
                }
                
            });

            // Show cancellable dialog if we're running this Form from SkylineTester.
            if (Program.PauseForms != null && Program.PauseForms.Contains(typeof(LongWaitDlg).Name))
            {
                RunUI(() => // Must start from same thread as Program.MainWindow
                {
                    using (var longWaitDlg = new LongWaitDlg())
                    {
                        longWaitDlg.PerformWork(Program.MainWindow, 0, () =>
                        {
                            WaitForOpenForm<LongWaitDlg>();
                            longWaitDlg.CancelButton.PerformClick();
                        });
                        Assert.IsTrue(longWaitDlg.IsCanceled);
                    }
                });
            }
        }

        /// <summary>
        /// Work that is still running when the dialog's window is destroyed must finish quietly.
        /// Closing is refused while the work runs, but destroying the owner window takes the
        /// dialog's handle with it - which is how a test that timed out during a library build
        /// tears it down. The work thread then reported its completion to a form with no handle,
        /// and the exception that threw was recorded against the next test to run.
        /// </summary>
        private void TestWorkOutlivesDestroyedWindow()
        {
            using var workStarted = new ManualResetEventSlim();
            using var releaseWork = new ManualResetEventSlim();
            Thread workThread = null;
            Form owner = null;
            RunUI(() =>
            {
                owner = new Form();
                owner.Show(SkylineWindow);
            });
            SkylineWindow.BeginInvoke((Action)(() =>
            {
                using var longWaitDlg = new LongWaitDlg();
                longWaitDlg.PerformWork(owner, 0, () =>
                {
                    workThread = Thread.CurrentThread;
                    workStarted.Set();
                    releaseWork.Wait();
                });
            }));
            try
            {
                var dlg = WaitForOpenForm<LongWaitDlg>();
                RunUI(() => { });   // Let the queued Shown event reach the dialog
                RunUI(() => owner.Dispose());
                WaitForClosedForm(dlg);
                AssertEx.IsTrue(workStarted.Wait(TimeSpan.FromSeconds(10)), @"Work did not start.");
            }
            finally
            {
                // Released whatever failed above, or the parked work thread would hold the run open
                releaseWork.Set();
            }
            Assert.IsNotNull(workThread);
            AssertEx.IsTrue(workThread.Join(TimeSpan.FromSeconds(10)), @"Work thread did not finish.");
        }
    }
}

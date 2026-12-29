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
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.UtilUI;
using pwiz.SkylineTestUtil;
using SkylineTool;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Verifies GetRunningJobs and CancelJob, called through a real connection by a client which did not start the job.
    /// </summary>
    [TestClass]
    public class JsonToolJobsTest : McpConnectorTest
    {
        private const string JOB_DESCRIPTION = @"Test job";
        private const string NOT_A_JOB_MESSAGE = @"Not a job";

        private const int WAIT_MILLIS = 60 * 1000;

        [TestMethod]
        public void TestJsonToolJobs()
        {
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            StartToolService();
            using (var client = SkylineJsonToolClient.Connect(Program.MainJsonRpcDispatcher.PipeName))
            {
                TestNothingRunning(client);
                TestJobListedAndCancelled(client);
                TestJobIdNotRunning(client);
                TestJobIdNotAnId(client);
                TestFinishedVerbLeavesNoJob(client);
            }
            TestCancelledErrorCode();
        }

        private static void TestNothingRunning(IJsonToolService client)
        {
            AssertEx.AreEqual(0, client.GetRunningJobs().Length);
        }

        /// <summary>
        /// A client lists a job which it did not start, and stops it by id. Other progress is reported at the same time,
        /// and is never listed as a job.
        /// </summary>
        private static void TestJobListedAndCancelled(IJsonToolService client)
        {
            var progressMonitor = (IProgressMonitor) Program.MainWindow;
            var testJob = new TestJob(JOB_DESCRIPTION);
            IProgressStatus notAJob = new ProgressStatus(NOT_A_JOB_MESSAGE);
            try
            {
                testJob.Start();
                progressMonitor.UpdateProgress(notAJob);

                var jobs = client.GetRunningJobs();
                AssertEx.AreEqual(1, jobs.Length);
                var jobInfo = jobs[0];
                AssertEx.AreEqual(testJob.JobId.ToString(), jobInfo.Id);
                AssertEx.AreEqual(JOB_DESCRIPTION, jobInfo.Description);
                AssertEx.IsFalse(jobInfo.CancelRequested);

                var cancelResult = client.CancelJob(jobInfo.Id);
                AssertEx.IsTrue(cancelResult.Completed);

                testJob.WaitForStopped();
                AssertEx.AreEqual(0, client.GetRunningJobs().Length);
            }
            finally
            {
                testJob.Stop();
                progressMonitor.UpdateProgress(notAJob.Complete());
            }
        }

        /// <summary>
        /// Cancelling a job which is not running is not an error, because it may have finished since it was listed.
        /// </summary>
        private static void TestJobIdNotRunning(IJsonToolService client)
        {
            var result = client.CancelJob(Guid.NewGuid().ToString());
            AssertEx.IsFalse(result.Completed);
            AssertEx.IsFalse(string.IsNullOrEmpty(result.Message));
        }

        private static void TestJobIdNotAnId(IJsonToolService client)
        {
            AssertEx.ThrowsException<JsonRpcException>(() => client.CancelJob(@"not-a-job-id"),
                exception => AssertEx.AreEqual(JsonToolConstants.ERROR_INVALID_PARAMS, exception.Code));
        }

        /// <summary>
        /// A verb which runs as a job is no longer listed after it has finished.
        /// </summary>
        private static void TestFinishedVerbLeavesNoJob(IJsonToolService client)
        {
            var definition = new ReportDefinition { Select = new[] { @"ProteinName", @"PrecursorMz" } };
            var rows = client.GetReportFromDefinitionRows(definition, 0, 10, false,
                JsonToolConstants.CULTURE_INVARIANT);
            AssertEx.IsNotNull(rows);
            AssertEx.AreEqual(0, client.GetRunningJobs().Length);
        }

        /// <summary>
        /// A client can tell from the error code that its call was cancelled and did not fail.
        /// </summary>
        private static void TestCancelledErrorCode()
        {
            var request = new JObject
            {
                [nameof(JsonToolConstants.JSON_RPC.method)] = nameof(IJsonToolService.GetReportFromDefinitionRows),
                [nameof(JsonToolConstants.JSON_RPC.@params)] = new JArray(
                    new JObject { [@"select"] = new JArray(@"ProteinName") }, 0, 10, false,
                    JsonToolConstants.CULTURE_INVARIANT),
                [nameof(JsonToolConstants.JSON_RPC.id)] = 1
            };
            var response = JObject.Parse(Program.MainJsonRpcDispatcher.HandleRequest(
                Encoding.UTF8.GetBytes(request.ToString()), new CancellationToken(true)));
            var error = response[nameof(JsonToolConstants.JSON_RPC.error)];
            AssertEx.IsNotNull(error);
            AssertEx.AreEqual(JsonToolConstants.ERROR_CANCELLED,
                (int) error[nameof(JsonToolConstants.JSON_RPC.code)]);
        }

        /// <summary>
        /// Stands in for a long call made through the connector, because a real one finishes too fast on a test document to
        /// still be running when the next call arrives.
        /// </summary>
        private class TestJob
        {
            private readonly string _description;
            private readonly ManualResetEventSlim _started = new ManualResetEventSlim(false);
            private readonly ManualResetEventSlim _stopped = new ManualResetEventSlim(false);
            private readonly ManualResetEventSlim _released = new ManualResetEventSlim(false);

            public TestJob(string description)
            {
                _description = description;
            }

            public Guid JobId { get; private set; }

            /// <summary>
            /// Starts the job, and returns once it is running.
            /// </summary>
            public void Start()
            {
                ActionUtil.RunAsync(() =>
                {
                    using (var job = BackgroundJobs.Start(_description))
                    {
                        JobId = job.JobId;
                        _started.Set();
                        while (!job.IsCancellationRequested && !_released.Wait(100))
                        {
                        }
                    }
                    _stopped.Set();
                });
                AssertEx.IsTrue(_started.Wait(WAIT_MILLIS));
            }

            public void WaitForStopped()
            {
                AssertEx.IsTrue(_stopped.Wait(WAIT_MILLIS));
            }

            /// <summary>Ends the job without cancelling it, and waits for it to stop.</summary>
            public void Stop()
            {
                _released.Set();
                _stopped.Wait(WAIT_MILLIS);
            }
        }
    }
}

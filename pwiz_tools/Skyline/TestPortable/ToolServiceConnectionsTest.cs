/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using pwiz.Skyline.Model.Util.Extensions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Lib;
using pwiz.SkylineTestUtil;
using SkylineTool;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// Verifies that Skyline serves several connections to its JSON tool service at once: clients which stay connected
    /// do not keep others out, and a client can list and cancel a command which another one is waiting for, or has
    /// stopped waiting for.
    /// </summary>
    [TestClass]
    public class ToolServiceConnectionsTest : AbstractSkylineAppTest
    {
        private const int CLIENT_COUNT = 6;
        private const int WAIT_MILLIS = 60 * 1000;

        [TestMethod]
        public void TestToolServiceConnections()
        {
            TestFilesZip = @"TestFunctional\RetentionTimeManagerTest.zip";
            RunSkylineAppTest();
        }

        protected override void DoTest()
        {
            App.OpenDocument(TestFilesDir.GetTestPath("ThreeReplicates.sky"));
            WaitForDocumentLoaded();
            VerifyConnectedClientsAllServed();
            VerifyReportsReadAtOnce();
            // Skyline runs a command under a progress dialog, which its own tests cover
            if (UiName != UI_WINFORMS)
                VerifyCommandCancelledFromOtherConnection();
        }

        private static SkylineJsonToolClient Connect()
        {
            return SkylineJsonToolClient.Connect(JsonToolConstants.GetJsonPipeName(ProgramContext.MainToolServiceName));
        }

        private static void VerifyConnectedClientsAllServed()
        {
            var clients = new List<SkylineJsonToolClient>();
            try
            {
                for (int i = 0; i < CLIENT_COUNT; i++)
                {
                    clients.Add(Connect());
                    Assert.AreEqual(Install.Version, clients[i].GetVersion());
                }
                // Each is still connected after the others were served
                foreach (var client in clients)
                    Assert.AreEqual(3, client.GetReplicateNames().Length);
            }
            finally
            {
                clients.ForEach(client => client.Dispose());
            }
        }

        private static void VerifyReportsReadAtOnce()
        {
            var definition = new ReportDefinition { Select = new[] { @"PeptideSequence", @"PrecursorMz", @"ProductMz" } };
            string ReadReport()
            {
                using var client = Connect();
                var rows = client.GetReportFromDefinitionRows(definition, 0, 100, false, JsonToolConstants.CULTURE_INVARIANT);
                return string.Join("\n", rows.Rows.Select(row => string.Join("\t", row)));
            }

            string expected = ReadReport();
            Assert.AreNotEqual(string.Empty, expected);
            var calls = Enumerable.Range(0, CLIENT_COUNT).Select(i => new BackgroundCall(ReadReport)).ToList();
            foreach (var call in calls)
                Assert.AreEqual(expected, call.WaitForResult());
            using var lastClient = Connect();
            Assert.AreEqual(0, lastClient.GetRunningJobs().Length);
        }

        private void VerifyCommandCancelledFromOtherConnection()
        {
            // A command waits for the document to be loaded, which one with a missing library never is
            App.ModifyDocument("Add missing library", doc => doc.ChangeSettings(doc.Settings.ChangePeptideLibraries(
                    libraries => libraries.ChangeLibraries(
                        libraries.LibrarySpecs.Append(new BiblioSpecLiteSpec("Missing", TestFilesDir.GetTestPath("Missing.blib"))).ToArray(),
                        libraries.Libraries.Append(null).ToArray()))),
                AuditLogEntry.SettingsLogFunction);
            string[] args = { @"--refine-min-peptides=1" };
            using var client = Connect();

            var commandClient = Connect();
            var command = new BackgroundCall(() => commandClient.RunCommand(args));
            var job = WaitForJob(client);
            StringAssert.Contains(job.Description, args[0]);
            Assert.AreEqual(Install.Version, client.GetVersion());
            // Commands run one at a time
            AssertEx.ThrowsException<JsonRpcException>(() => client.RunCommand(args));
            Assert.IsTrue(client.CancelJob(job.Id).Completed);
            StringAssert.Contains(command.WaitForResult(), "canceled");
            WaitForCondition(() => client.GetRunningJobs().Length == 0);

            // The command goes on after its client has disconnected
            command = new BackgroundCall(() => commandClient.RunCommand(args));
            job = WaitForJob(client);
            commandClient.Dispose();
            command.WaitForFailure();
            Assert.AreEqual(job.Id, client.GetRunningJobs().Single().Id);
            Assert.IsTrue(client.CancelJob(job.Id).Completed);
            WaitForCondition(() => client.GetRunningJobs().Length == 0);
        }

        private static JobInfo WaitForJob(IJsonToolService client)
        {
            JobInfo job = null;
            WaitForCondition(() => (job = client.GetRunningJobs().SingleOrDefault()) != null);
            return job;
        }

        /// <summary>
        /// A call which a client is waiting for on another thread.
        /// </summary>
        private class BackgroundCall
        {
            private readonly ManualResetEventSlim _finished = new ManualResetEventSlim();
            private string _result;
            private Exception _exception;

            public BackgroundCall(Func<string> call)
            {
                ActionUtil.RunAsync(() =>
                {
                    try
                    {
                        _result = call();
                    }
                    catch (Exception x)
                    {
                        _exception = x;
                    }
                    _finished.Set();
                });
            }

            public string WaitForResult()
            {
                Assert.IsTrue(_finished.Wait(WAIT_MILLIS));
                if (_exception != null)
                    throw new AssertFailedException(_exception.Message, _exception);
                return _result;
            }

            public void WaitForFailure()
            {
                Assert.IsTrue(_finished.Wait(WAIT_MILLIS));
                Assert.IsNotNull(_exception);
            }
        }
    }
}

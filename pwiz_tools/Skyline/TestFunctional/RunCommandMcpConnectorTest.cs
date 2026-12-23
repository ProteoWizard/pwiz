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
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Model;
using pwiz.Skyline.Properties;
using pwiz.Skyline.ToolsUI;
using pwiz.SkylineTestUtil;
using SkylineTool;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Verifies IJsonToolService.RunCommand runs the command under a LongWaitDlg -- so a long command (here a large
    /// FASTA import) shows progress and can be cancelled -- driven through DialogWatcher.CallFunction, so a client
    /// that gives up and disconnects frees the pipe while the command keeps running under its dialog. Then the model,
    /// reconnected, cancels it through the connector. Also checks the guard that refuses a command while a modal (the
    /// running command's own LongWaitDlg) blocks the main window, keeping commands one-at-a-time.
    /// </summary>
    [TestClass]
    public class RunCommandMcpConnectorTest : McpConnectorTest
    {
        [TestMethod]
        public void TestRunCommandMcpConnector()
        {
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            StartToolService();
            string pipeName = Program.MainJsonToolServer.PipeName;
            RunCommandsAtTheSameTime(pipeName);
            CancelReadOnlyCommand(pipeName);
            RunCommandInAnotherLanguage(pipeName);

            string fastaPath = Path.Combine(Path.GetTempPath(), @"RunCommandMcpConnectorTest.fasta");
            WriteLargeFasta(fastaPath);
            try
            {
                // A file path travels through JSON-RPC; forward slashes avoid escaping and .NET opens them on Windows.
                string importArg = @"--import-fasta=" + fastaPath.Replace('\\', '/');

                // A client starts the (long) import, watches Skyline work on it behind the LongWaitDlg, then gives up
                // and disconnects. The request is written raw and its response never read, so closing the pipe really
                // closes it (a client blocked in a synchronous read cannot be disconnected by disposing the stream).
                using (var pipeA = new NamedPipeClientStream(@".", pipeName, PipeDirection.InOut))
                {
                    pipeA.Connect(5000);
                    pipeA.ReadMode = PipeTransmissionMode.Message;
                    // RunCommand takes a single string[] argument, hence the doubled brackets in params.
                    var request = Encoding.UTF8.GetBytes(
                        @"{""jsonrpc"":""2.0"",""method"":""RunCommand"",""params"":[[""" + importArg +
                        @"""]],""id"":1}");
                    pipeA.Write(request, 0, request.Length);
                    pipeA.Flush();
                    // RunCommand shows a LongWaitDlg for the import: proof the command reports progress rather than
                    // looking hung. The command runs on the dialog's background thread; the request that posted it is
                    // parked in the DialogWatcher wait.
                    WaitForOpenForm<LongWaitDlg>();
                }   // dispose == the client giving up: this frees the pipe but must NOT cancel the command

                // The server must now be free WHILE the import it abandoned keeps running. GetVersion needs no UI
                // thread, so it is served even though the UI thread is inside the import's modal loop -- proving the
                // pipe was freed. Without disconnect-frees-the-wait this would block until the import finished.
                var stopwatch = Stopwatch.StartNew();
                using (var clientB = SkylineJsonToolClient.Connect(pipeName))
                {
                    string version = clientB.GetVersion();
                    Assert.IsFalse(string.IsNullOrEmpty(version),
                        @"The pipe server did not serve a new client after the previous one disconnected.");
                }
                stopwatch.Stop();
                Assert.IsTrue(stopwatch.ElapsedMilliseconds < 30 * 1000,
                    string.Format(@"The server took {0} ms to recover from the client disconnect.",
                        stopwatch.ElapsedMilliseconds));

                string longWaitDlgId = WaitForMcpConnectorForm<LongWaitDlg>();
                Assert.IsNotNull(FindOpenForm<LongWaitDlg>(),
                    @"The abandoned command should have kept running -- only the wait for it is abandoned.");

                // A command is refused while a modal (here the running command's own LongWaitDlg) blocks the main
                // window, keeping commands one-at-a-time.
                AssertCommandRefusedWhileBusy(importArg);
                RunReadOnlyCommandWhileBusy(pipeName, importArg);

                // The model, reconnected, finds the still-open progress dialog and cancels it through the connector.
                McpConnector.DismissWithCancelButton(longWaitDlgId);
                WaitForClosedForm<LongWaitDlg>();
            }
            finally
            {
                FileEx.SafeDelete(fastaPath, true);
            }
        }

        /// <summary>
        /// Two connections each run a command which adds a protein, with the main thread held until both commands are
        /// waiting for it. A command may be refused because the other is running, but one which succeeds must not lose
        /// its protein to the other.
        /// </summary>
        private void RunCommandsAtTheSameTime(string pipeName)
        {
            var proteinNames = new[] { @"FIRST_PROTEIN", @"SECOND_PROTEIN" };
            // Long enough to have peptides after the N-terminal residues which the default peptide filter excludes.
            var sequences = new[]
            {
                @"MAAAAAAAAAAKGGGGGGGGGGRSSSSSSSSSSKDDDDDDDDDDRELVISLIVESK",
                @"MVVVVVVVVVVKLLLLLLLLLLRTTTTTTTTTTKEEEEEEEEEERPEPTIDEAGAINK"
            };
            var fastaPaths = proteinNames.Select(name => Path.Combine(Path.GetTempPath(), name + @".fasta")).ToArray();
            var succeeded = new bool[proteinNames.Length];
            var errors = new Exception[proteinNames.Length];
            using var releaseMainThread = new ManualResetEventSlim(false);
            try
            {
                int startCount = DialogWatcher.ModalNestingCount;
                SkylineWindow.BeginInvoke((Action) (() => releaseMainThread.Wait()));
                var threads = Enumerable.Range(0, proteinNames.Length).Select(i =>
                {
                    File.WriteAllText(fastaPaths[i], string.Format(">{0}\n{1}\n", proteinNames[i], sequences[i]));
                    var thread = new Thread(() =>
                    {
                        try
                        {
                            using var client = SkylineJsonToolClient.Connect(pipeName);
                            client.RunCommandSilent(new[] { @"--import-fasta=" + fastaPaths[i].Replace('\\', '/') });
                            succeeded[i] = true;
                        }
                        catch (Exception exception)
                        {
                            errors[i] = exception;
                        }
                    });
                    thread.Start();
                    return thread;
                }).ToArray();
                WaitForCondition(() => DialogWatcher.ModalNestingCount == startCount + proteinNames.Length);
                releaseMainThread.Set();
                foreach (var thread in threads)
                    Assert.IsTrue(thread.Join(WAIT_TIME));
            }
            finally
            {
                releaseMainThread.Set();
                foreach (var fastaPath in fastaPaths)
                    FileEx.SafeDelete(fastaPath, true);
            }

            Assert.IsTrue(succeeded.Any(s => s), string.Join(Environment.NewLine, errors.Select(e => e?.ToString())));
            var documentProteins = SkylineWindow.Document.MoleculeGroups.Select(group => group.Name).ToList();
            for (int i = 0; i < proteinNames.Length; i++)
                Assert.AreEqual(succeeded[i], documentProteins.Contains(proteinNames[i]), proteinNames[i]);
        }

        /// <summary>
        /// A command which only reads the document runs as a job: another connection can see it and stop it, and then
        /// its file is not written.
        /// </summary>
        private void CancelReadOnlyCommand(string pipeName)
        {
            string reportPath = GetReportPath();
            Exception error = null;
            using var releaseMainThread = new ManualResetEventSlim(false);
            Thread thread;
            try
            {
                // The command needs the main thread to give it the document, so this keeps the command from finishing.
                SkylineWindow.BeginInvoke((Action) (() => releaseMainThread.Wait()));
                thread = new Thread(() =>
                {
                    try
                    {
                        using var client = SkylineJsonToolClient.Connect(pipeName);
                        client.RunCommandSilent(GetReportArgs(reportPath));
                    }
                    catch (Exception exception)
                    {
                        error = exception;
                    }
                });
                thread.Start();
                using var otherClient = SkylineJsonToolClient.Connect(pipeName);
                WaitForCondition(() => otherClient.GetRunningJobs().Length == 1);
                Assert.IsTrue(otherClient.CancelJob(otherClient.GetRunningJobs()[0].Id).Completed);
            }
            finally
            {
                releaseMainThread.Set();
            }
            Assert.IsTrue(thread.Join(WAIT_TIME));
            Assert.IsNotNull(error);
            Assert.IsFalse(File.Exists(reportPath));
            Assert.AreEqual(0, McpConnector.GetRunningJobs().Length);
        }

        /// <summary>
        /// The output of a command is in the language it asks for, but nothing else is. What Skyline does for the command on the main thread is in the language
        /// of Skyline.
        /// </summary>
        private void RunCommandInAnotherLanguage(string pipeName)
        {
            var culture = LocalizationHelper.CurrentUICulture;
            string otherLanguage = culture.TwoLetterISOLanguageName == @"ja" ? @"zh-Hans" : @"ja";
            var culturesSeen = new List<CultureInfo>();
            EventHandler<DocumentChangedEventArgs> listener = (sender, args) =>
            {
                culturesSeen.Add(LocalizationHelper.CurrentUICulture);
                culturesSeen.Add(Thread.CurrentThread.CurrentUICulture);
            };
            RunUI(() => SkylineWindow.DocumentUIChangedEvent += listener);
            try
            {
                using var client = SkylineJsonToolClient.Connect(pipeName);
                string output = client.RunCommandSilent(new[] { @"--culture=" + otherLanguage, CommandArgs.ARG_IN.ArgumentText });
                AssertEx.Contains(output, string.Format(Resources.ResourceManager.GetString(
                    @"ValueMissingException_ValueMissingException_", new CultureInfo(otherLanguage))!, CommandArgs.ARG_IN.ArgumentText));
                client.RunCommandSilent(new[] { @"--culture=" + otherLanguage, @"--new", @"--discard-changes" });
            }
            finally
            {
                RunUI(() => SkylineWindow.DocumentUIChangedEvent -= listener);
            }
            Assert.AreEqual(0, SkylineWindow.Document.MoleculeGroupCount);
            CollectionAssert.AreEqual(new[] { culture }, culturesSeen.Distinct().ToArray());
        }

        /// <summary>
        /// A command which only reads the document runs while another command is changing it, but not if it also has an
        /// argument which changes the document.
        /// </summary>
        private void RunReadOnlyCommandWhileBusy(string pipeName, string importArg)
        {
            string reportPath = GetReportPath();
            var reportArgs = GetReportArgs(reportPath);
            var document = SkylineWindow.Document;
            try
            {
                AssertCommandRefusedWhileBusy(reportArgs.Append(importArg).ToArray());
                Assert.IsFalse(File.Exists(reportPath));

                using var client = SkylineJsonToolClient.Connect(pipeName);
                string output = client.RunCommand(reportArgs);
                Assert.IsTrue(File.Exists(reportPath), output);
                Assert.IsNotNull(FindOpenForm<LongWaitDlg>());
                Assert.AreSame(document, SkylineWindow.Document);
                Assert.AreEqual(0, client.GetRunningJobs().Length);
            }
            finally
            {
                FileEx.SafeDelete(reportPath, true);
            }
        }

        private static string GetReportPath()
        {
            return Path.Combine(Path.GetTempPath(), @"RunCommandMcpConnectorTest.csv");
        }

        private static string[] GetReportArgs(string reportPath)
        {
            var reportName = Settings.Default.PersistedViews.GetViewSpecList(PersistedViews.MainGroup.Id).ViewSpecs.First().Name;
            return new[] { @"--report-name=" + reportName, @"--report-file=" + reportPath };
        }

        private void AssertCommandRefusedWhileBusy(params string[] args)
        {
            try
            {
                McpConnector.RunCommand(args);
                Assert.Fail(@"RunCommand should be refused while a command is already running.");
            }
            catch (InvalidOperationException)
            {
                // Expected: the running command's LongWaitDlg blocks the main window, so the command is refused.
            }
        }

        private static void WriteLargeFasta(string path)
        {
            // Many short proteins with tryptic (K/R) sites: enough digestion that the import runs for seconds, so the
            // LongWaitDlg stays up long enough to disconnect, reconnect and cancel before it would finish on its own.
            const string residues = @"AAAAAAAAAAKGGGGGGGGGGRSSSSSSSSSSKDDDDDDDDDDR";
            var sb = new StringBuilder();
            for (int i = 0; i < 20000; i++)
            {
                sb.Append(@">PROT").Append(i).Append('\n');
                for (int j = 0; j < 6; j++)
                    sb.Append(residues).Append('\n');
            }
            File.WriteAllText(path, sb.ToString());
        }
    }
}

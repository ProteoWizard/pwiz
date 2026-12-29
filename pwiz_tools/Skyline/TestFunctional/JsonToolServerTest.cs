/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4.6) <noreply .at. anthropic.com>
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
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Xml.Serialization;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using pwiz.Common.DataBinding;
using pwiz.CommonMsData;
using pwiz.Common.SystemUtil;
using pwiz.Common.SystemUtil.PInvoke;
using pwiz.Skyline;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Controls.Graphs;
using pwiz.Skyline.Controls.Startup;
using pwiz.Skyline.EditUI;
using pwiz.Skyline.Menus;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.SettingsUI;
using pwiz.Skyline.ToolsUI;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;
using SkylineTool;
using JSON_RPC = SkylineTool.JsonToolConstants.JSON_RPC;
using Peptide = pwiz.Skyline.Model.Databinding.Entities.Peptide;
using Transition = pwiz.Skyline.Model.Databinding.Entities.Transition;

namespace pwiz.SkylineTestFunctional
{
    [TestClass]
    public class JsonToolServerTest : AbstractFunctionalTestEx
    {
        [TestMethod]
        public void TestJsonToolServer()
        {
            TestFilesZip = @"TestFunctional\FilesTreeFormTest.data";
            RunFunctionalTest();
        }

        private const string DOCUMENT_NAME = @"Rat_plasma.sky";
        private const string REPORT_AREAS = @"Peptide Normalized Areas";
        private const string COL_PROTEIN_NAME = @"ProteinName";
        private const string COL_PRECURSOR_MZ = @"PrecursorMz";
        private const string COL_PEPTIDE_SEQUENCE = @"PeptideModifiedSequenceMonoisotopicMasses";
        private const string COL_TOTAL_AREA = @"TotalArea";

        protected override void DoTest()
        {
            // Everything is inside the try so that ANY failure gets the window dump, not just the one call that
            // has been failing: the stray dialog could just as easily get in the way of a different verb.
            try
            {
                DoTestWork();
            }
            catch (Exception)
            {
                // Written to the log and the original rethrown UNCHANGED, rather than wrapped. Wrapping would
                // replace the type (so an assertion failure, a timeout and a hang report would all surface as
                // InvalidOperationException) and would fold hwnds and a thread dump into the message, which
                // RunTests uses together with the stack as the key it groups failures by -- making every
                // occurrence unique. Logging the dump and rethrowing is what HangDetection already does.
                Console.Out.WriteLine(DescribeWhatIsOnScreen());
                throw;
            }
        }

        private void DoTestWork()
        {
            OpenDocument(DOCUMENT_NAME);

            string testGuid = @"test-" + Guid.NewGuid();
            var dispatcher = new JsonRpcDispatcher(testGuid);
            var server = new JsonToolServer(dispatcher, CancellationToken.None);

            // Read-only tools
            TestDispatch(dispatcher);
            TestDocumentInfo(server);
            TestSelection(server);
            TestLocations(server);
            TestReplicates(server);
            TestReportDocumentation(server);
            TestNamedReports(server);
            TestReportFromDefinition(server);
            TestReportRows(server);
            TestReportFromDefinitionRows(server);
            TestDocumentSettings(server);
            TestAvailableTutorials(server);
            TestCliHelp(server);
            TestDiagnosticLogging(dispatcher);
            TestOpenForms(server);
            TestScreenCapturePermissionDlg(server);
            TestFormImage(server);
            TestGraphDataAndImage(server);
            TestGraphInteraction(server);
            TestKeyboardVerbs(server);
            TestTutorialFetch(server);
            TestTutorialFetchErrors(server);

            // Document-modifying tools
            TestInsertSmallMoleculeTransitionList(server);
            TestImportProperties(server);
            var doc = TestImportFasta(server);
            TestRunCommand(server, doc);

            TestDocumentOperations(server);

            // Test UI mode and undo/redo on a blank document
            server.RunCommand(CommandArgs.ARG_NEW, CommandArgs.ARG_DISCARD_CHANGES);
            TestUiMode(server);
            TestUndoRedo(server);
            TestBlockedAndDisabledUIControls(server);
            TestClientReadsBoolResult(server);
            TestStartMcpConnection();

            // Last, because it gives the document a background proteome.
            TestPasteKeyStroke(server);
        }

        // A peptide of the mini rat proteome that ships with this test's data, and the protein it belongs
        // to, which only a paste that resolves against the proteome fills in.
        private const string PASTE_PEPTIDE = @"TALAAFNAQNNGTYFK";
        private const string PASTE_PROTEIN = @"NP_037030";

        /// <summary>
        /// Drives the Targets tree's statement completion through send_text and send_key_stroke: type a
        /// peptide sequence, accept the pop-up with Enter. This is the one test that reaches a handler
        /// reading <c>e.KeyData</c> (<c>StatementCompletionTextBox.TextBox_KeyDown</c>), which the key-stroke
        /// parsing assertions cannot.
        /// </summary>
        private void TestPasteKeyStroke(JsonToolServer server)
        {
            // The mini rat proteome that ships with this test's data. With one, the Insert Peptides paste
            // RESOLVES each peptide against it and fills in the protein column, which is the whole point of
            // that form and the branch the connector's paste routes through.
            var peptideSettingsUI = ShowDialog<PeptideSettingsUI>(SkylineWindow.ShowPeptideSettingsUI);
            RunDlg<BuildBackgroundProteomeDlg>(peptideSettingsUI.AddBackgroundProteome, dlg =>
            {
                dlg.BackgroundProteomeName = @"Rat mini";
                dlg.OpenBackgroundProteome(TestFilesDir.GetTestPath(@"Rat_mini.protdb"));
                dlg.OkDialog();
            });
            OkDialog(peptideSettingsUI, peptideSettingsUI.OkDialog);

            var pasteDlg = ShowDialog<PasteDlg>(SkylineWindow.ShowPastePeptidesDlg);
            try
            {
                SetClipboardText(PASTE_PEPTIDE);
                string pasteFormId = server.GetOpenForms().First(f => f.Type == nameof(PasteDlg)).Id;

                // Ctrl+V reaches gridViewPeptides_KeyDown, which tests ClipboardHelper.IsPaste(e.KeyData).
                // This is the one place a composed Keys value is shown to arrive at a handler that reads
                // KeyData; everything else about SendKeyStroke is settled by the parsing assertions.
                var pasted = server.SendKeyStroke(pasteFormId, @"gridViewPeptides", @"Ctrl+V");
                Assert.IsNotNull(pasted);
                AssertEx.IsTrue(pasted.Completed, @"Ctrl+V should complete: " + pasted.Message);

                // The protein column is filled in from the proteome, which a plain cell fill would leave empty.
                WaitForConditionUI(() => pasteDlg.PeptideRowCount > 0, @"The Ctrl+V never reached the grid");
                string grid = server.GetGridText(pasteFormId, @"gridViewPeptides");
                AssertEx.Contains(grid, PASTE_PEPTIDE);
                AssertEx.Contains(grid, PASTE_PROTEIN);

                // An action that takes a value has to be given one, of the kind it takes. Neither a missing
                // value nor one of the wrong kind may become a null string and have the action do nothing
                // while reporting that it had done it.
                var gridPath = server.GetControls(pasteFormId).First(c => c.Name == @"gridViewPeptides").Path;
                AssertEx.ThrowsException<ArgumentException>(() =>
                    server.PerformAction(gridPath, @"paste", null));
                AssertEx.ThrowsException<ArgumentException>(() =>
                    server.PerformAction(gridPath, @"paste", 25));
            }
            finally
            {
                OkDialog(pasteDlg, pasteDlg.CancelDialog);
            }
        }

        // How long to leave a dialog alone before looking at it a second time. This test fails intermittently in
        // nightly with "The operation did not complete because this dialog is open: Dialog:" -- the connector found
        // a native window (class "#32770") whose caption was still EMPTY, which is why the id degenerates to
        // "Dialog:" and says nothing about which dialog it was. The leading theory is that the window had been
        // created but not yet populated, so waiting and looking again should show its text.
        private const int DIALOG_SETTLE_MILLIS = 3000;

        /// <summary>
        /// Everything that might identify a dialog which got in the way: the windows that are open now, the same
        /// list again after the window has had time to finish initializing, and the managed call stacks.
        /// </summary>
        private static string DescribeWhatIsOnScreen()
        {
            var sb = new StringBuilder();
            // EVERY step is guarded on its own. This runs while the test is already failing, so anything that
            // throws out of here would destroy the very failure it exists to explain -- and there is a real way
            // for that to happen: HangDetection's watchdog interrupts the test thread, and the interrupt is
            // delivered at the next blocking call, which is the sleep below.
            Collect(sb, @"windows open at the moment of failure", () => AppendTopLevelWindows(sb));

            // A dialog caught part way through initializing has no text yet, so look again once it has settled.
            Collect(sb, string.Format(@"the same windows {0} ms later", DIALOG_SETTLE_MILLIS), () =>
            {
                Thread.Sleep(DIALOG_SETTLE_MILLIS);
                AppendTopLevelWindows(sb);
            });

            // Shows whether a UI thread is parked in a modal loop (a message box, Form.ShowDialog, a shell common
            // dialog) and what put it there -- which names the dialog even when its own window says nothing.
            // Named for what it can actually return: the full dump where the attach works, and the
            // calling thread's stack alone where it does not.
            //
            // Its own budget, well above the wait-timeout default. This runs on the test thread and
            // exists to show which UI thread is parked in a modal loop - the one question the calling
            // thread's own stack cannot answer - so giving up early here returns something that reads
            // like a thread dump and says nothing.
            Collect(sb, @"thread dump", () => sb.AppendLine(HangDetection.TryGetThreadDump(CALL_STACK_TIMEOUT_MILLIS)));
            return sb.ToString();
        }

        private static void Collect(StringBuilder sb, string heading, Action collect)
        {
            sb.AppendLine();
            sb.AppendLine(string.Format(@"===== {0} =====", heading));
            try
            {
                collect();
            }
            catch (Exception e)
            {
                sb.AppendLine(@"Could not collect this section: " + e);
            }
        }

        // The dump here is worth more time than a wait-timeout diagnostic: a loaded agent with a
        // modal dialog open and many managed threads takes longer to walk, and this is the only
        // record of what put that dialog up.
        private const int CALL_STACK_TIMEOUT_MILLIS = 30 * 1000;

        private static void AppendTopLevelWindows(StringBuilder sb)
        {
            var processId = (uint) Process.GetCurrentProcess().Id;
            int hidden = 0;
            foreach (var hwnd in User32.EnumWindows())
            {
                uint windowProcessId;
                var threadId = User32.GetWindowThreadProcessId(hwnd, out windowProcessId);
                if (windowProcessId != processId)
                    continue;

                var className = User32.GetClassName(hwnd);
                // WinForms leaves dozens of invisible tooltip, drop-down and message-only windows lying around, and
                // listing them buries the one window that matters. The window being chased is known to have been
                // visible -- DialogWatcher only reports a modal it found through IsModalDialogWindow, which
                // requires IsWindowVisible -- so dropping the invisible ones cannot hide it. An invisible "#32770"
                // is kept anyway, as cheap insurance against a dialog seen part way through being shown.
                if (!User32.IsWindowVisible(hwnd) && !Equals(className, @"#32770"))
                {
                    hidden++;
                    continue;
                }

                // GetWindowTextNoBlock rather than GetWindowText: the owning thread may be sitting in a modal loop,
                // and a WM_GETTEXT send would park these diagnostics behind it.
                var caption = User32.GetWindowTextNoBlock(hwnd);
                var owner = User32.GetOwner(hwnd);
                var ownerState = owner == IntPtr.Zero
                    ? string.Empty
                    : User32.IsWindowEnabled(owner)
                        ? @" (owner enabled)"
                        : @" (owner DISABLED, so this window is modal)";
                var managed = Control.FromHandle(hwnd);
                sb.AppendLine(string.Format(
                    @"hwnd=0x{0:X} class={1} visible={2} enabled={3} thread={4} type={5} owner=0x{6:X}{7} caption='{8}'",
                    hwnd.ToInt64(), className, User32.IsWindowVisible(hwnd), User32.IsWindowEnabled(hwnd),
                    threadId, managed == null ? @"(native)" : managed.GetType().Name,
                    owner.ToInt64(), ownerState, caption));

                // For a native dialog the text a user would read lives in its CHILD windows, not its caption --
                // which is exactly what the nightly failure is missing. Not restricted to "#32770":
                // StandaloneWindow.NewStandaloneWindow wraps ANY non-managed top-level window as a NativeDialog,
                // so the window reported as "Dialog:" need not carry the classic dialog class, and restricting
                // this would leave the culprit as a single line with an empty caption -- no better than the
                // failure itself. Anything unmanaged, or anything holding its owner disabled (the signature of a
                // modal), gets its children dumped.
                bool worthOpening = managed == null || (owner != IntPtr.Zero && !User32.IsWindowEnabled(owner));
                if (!worthOpening)
                    continue;
                foreach (var child in User32.EnumChildWindows(hwnd))
                {
                    var childText = User32.GetWindowTextNoBlock(child);
                    if (string.IsNullOrEmpty(childText))
                        continue;
                    sb.AppendLine(string.Format(@"    child id={0} class={1} text='{2}'",
                        User32.GetDlgCtrlID(child), User32.GetClassName(child), childText));
                }
            }
            sb.AppendLine(string.Format(@"({0} invisible non-dialog windows omitted)", hidden));
        }

        /// <summary>
        /// get_value on a check box is the only verb whose result crosses the wire as a JSON bool, and the
        /// client has to unwrap that kind as well as a string, a number and an object. Every other test drives
        /// the server in process, which hands back the raw object and so never
        /// exercises the client's unwrapping at all -- this one goes through a real pipe client, the way an
        /// external tool does.
        /// </summary>
        private void TestClientReadsBoolResult(JsonToolServer server)
        {
            var peptideSettings = ShowDialog<PeptideSettingsUI>(SkylineWindow.ShowPeptideSettingsUI);
            RunUI(() => peptideSettings.SelectedTab = PeptideSettingsUI.TABS.Filter);
            string settingsId = server.GetOpenForms()
                .First(f => f.Type == nameof(PeptideSettingsUI)).Id;

            // Matched on the control Name, which the designer assigns in code, so this does not depend on
            // the UI language.
            var raggedEnds = server.GetControls(settingsId).First(c => c.Name == @"cbRaggedEnds").Path;

            // A dispatcher of its own: the shared one is driven through HandleRequest and never started, and starting
            // it here would leave a live pipe thread behind for whatever runs next.
            using (var clientDispatcher = new JsonRpcDispatcher(@"test-client-" + Guid.NewGuid()))
            {
                clientDispatcher.Start();
                using (var client = SkylineJsonToolClient.Connect(clientDispatcher.PipeName))
                {
                    // Both states, so neither JsonValueKind.True nor False falls through to GetString().
                    foreach (bool expected in new[] { true, false })
                    {
                        server.PerformAction(raggedEnds, @"set_value", expected);
                        object value = client.PerformAction(raggedEnds, @"get_value", null);
                        AssertEx.AreEqual(expected, bool.Parse((string) value),
                            @"The client did not read back the check box's checked state.");
                    }

                    // An omitted optional argument reaches the server as a trailing JSON null, which Dispatch
                    // converts to null -- the same value it would have filled in from the parameter's default.
                    // The client sends every parameter rather than varying the argument count, so this is the
                    // path every optional argument takes.
                    var locations = client.GetLocations(@"group");
                    Assert.IsNotNull(locations, @"GetLocations with an omitted rootLocator returned nothing.");
                    AssertEx.AreEqual(server.GetLocations(@"group").Length, locations.Length,
                        @"GetLocations through the client did not match the same call in process.");
                }
            }

            OkDialog(peptideSettings, () => peptideSettings.DialogResult = DialogResult.Cancel);
        }

        /// <summary>
        /// The AI Connector asks for its connection over the JSON pipe, falling back to the legacy
        /// ToolService only for a Skyline without this method.
        /// </summary>
        private void TestStartMcpConnection()
        {
            string connectionFilePath;
            // A GUID, as $(SkylineConnection) gives a tool
            string connectionName = Guid.NewGuid().ToString();
            using (var clientDispatcher = new JsonRpcDispatcher(connectionName))
            {
                clientDispatcher.Start();
                connectionFilePath = JsonToolConstants.GetConnectionFilePath(clientDispatcher.PipeName);
                using (var client = SkylineJsonToolClient.Connect(clientDispatcher.PipeName))
                {
                    var status = JObject.Parse(client.StartMcpConnection());
                    AssertEx.AreEqual(@"started", (string) status[nameof(JsonToolConstants.JSON.status)]);
                    AssertEx.AreEqual(Settings.Default.EnableMcpAutoConnect,
                        (bool) status[nameof(JsonToolConstants.JSON.auto_connect)]);
                    AssertEx.AreEqual(Install.ProgramNameAndVersion, (string) status[nameof(JsonToolConstants.JSON.version)]);
                }
                Assert.IsTrue(File.Exists(connectionFilePath), @"StartMcpConnection wrote no connection file.");

                // A tool started by Skyline finds the pipe among its arguments; one run outside Skyline
                // finds the Skyline that connected last, which is this one
                string processId = Process.GetCurrentProcess().Id.ToString();
                var fromArguments = SkylineSession.FromArguments(new[] { @"--report", @"Peptides", connectionName });
                AssertEx.AreEqual(processId, fromArguments.Call(client => client.GetProcessId()));
                var running = SkylineSession.FindRunning();
                Assert.IsNotNull(running, @"SkylineSession.FindRunning did not find the connection file.");
                AssertEx.AreEqual(clientDispatcher.PipeName, running.PipeName);
            }
            Assert.IsFalse(File.Exists(connectionFilePath), @"Disposing the dispatcher left its connection file behind.");
        }

        /// <summary>
        /// Test the HandleRequest dispatch path that the MCP server uses over the named pipe.
        /// </summary>
        private void TestDispatch(JsonRpcDispatcher dispatcher)
        {
            // Helper to build a JSON-RPC 2.0 request like the MCP server sends
            JObject buildRequest(string method, params string[] args)
            {
                var obj = new JObject
                {
                    [nameof(JSON_RPC.jsonrpc)] = JsonToolConstants.JSONRPC_VERSION,
                    [nameof(JSON_RPC.method)] = method,
                    [nameof(JSON_RPC.id)] = 1
                };
                if (args.Length > 0)
                    obj[nameof(JSON_RPC.@params)] = new JArray(args);
                return obj;
            }

            // Successful call: GetVersion (0-arg method)
            string versionResponse = dispatcher.HandleRequest(buildRequest(nameof(IJsonToolService.GetVersion)));
            var versionResult = JObject.Parse(versionResponse);
            AssertEx.AreEqual(JsonToolConstants.JSONRPC_VERSION,
                (string)versionResult[nameof(JSON_RPC.jsonrpc)]);
            Assert.IsNotNull(versionResult[nameof(JSON_RPC.result)]);
            AssertEx.Contains((string)versionResult[nameof(JSON_RPC.result)], Install.Version);

            // Successful call: GetSelectedElementLocator (1-arg method with default)
            string locatorResponse = dispatcher.HandleRequest(
                buildRequest(nameof(IJsonToolService.GetSelectedElementLocator), @"Molecule"));
            var locatorResult = JObject.Parse(locatorResponse);
            Assert.IsNotNull(locatorResult[nameof(JSON_RPC.result)]);

            // Error: unknown method (caught by Dispatch, returned as error JSON)
            string unknownResponse = dispatcher.HandleRequest(buildRequest(@"NotARealMethod"));
            var unknownResult = JObject.Parse(unknownResponse);
            Assert.IsNotNull(unknownResult[nameof(JSON_RPC.error)]);
            AssertEx.AreEqual(JsonToolConstants.ERROR_METHOD_NOT_FOUND,
                (int)unknownResult[nameof(JSON_RPC.error)]?[nameof(JSON_RPC.code)]);

            // Error: too few arguments for a method that requires them
            string tooFewResponse = dispatcher.HandleRequest(buildRequest(nameof(IJsonToolService.ExportReport)));
            var tooFewResult = JObject.Parse(tooFewResponse);
            Assert.IsNotNull(tooFewResult[nameof(JSON_RPC.error)]);
            AssertEx.AreEqual(JsonToolConstants.ERROR_INVALID_PARAMS,
                (int)tooFewResult[nameof(JSON_RPC.error)]?[nameof(JSON_RPC.code)]);

            // Error: malformed JSON request
            string badJsonResponse = dispatcher.HandleRequest(
                Encoding.UTF8.GetBytes(@"not json at all"), CancellationToken.None);
            var badJsonResult = JObject.Parse(badJsonResponse);
            Assert.IsNotNull(badJsonResult[nameof(JSON_RPC.error)]);

            // Null params array (no params key in request)
            var noParamsRequest = new JObject
            {
                [nameof(JSON_RPC.jsonrpc)] = JsonToolConstants.JSONRPC_VERSION,
                [nameof(JSON_RPC.method)] = nameof(IJsonToolService.GetVersion),
                [nameof(JSON_RPC.id)] = 1
            };
            string noParamsResponse = dispatcher.HandleRequest(noParamsRequest);
            var noParamsResult = JObject.Parse(noParamsResponse);
            Assert.IsNotNull(noParamsResult[nameof(JSON_RPC.result)]);
        }

        private void TestDocumentInfo(JsonToolServer server)
        {
            // GetDocumentPath - should contain the .sky filename with forward slashes
            string path = server.GetDocumentPath();
            AssertEx.AreEqual(TestFilesDir.GetTestPath(DOCUMENT_NAME).ToForwardSlashPath(), path);

            // GetVersion - should return non-empty version string
            string version = server.GetVersion();
            Assert.AreEqual(Install.Version, version);

            // GetDocumentStatus - verify counts match document
            var status = server.GetDocumentStatus();
            var doc = SkylineWindow.Document;
            Assert.AreEqual(doc.MoleculeGroupCount, status.Groups);
            Assert.AreEqual(doc.MoleculeCount, status.Molecules);
            Assert.AreEqual(doc.MoleculeTransitionGroupCount, status.Precursors);
            Assert.AreEqual(doc.MoleculeTransitionCount, status.Transitions);
            Assert.AreEqual(doc.Settings.MeasuredResults?.Chromatograms.Count ?? 0, status.Replicates);

            // GetProcessId - should match current process
            string pidStr = server.GetProcessId();
            int pid = int.Parse(pidStr);
            Assert.AreEqual(Process.GetCurrentProcess().Id, pid);
        }

        private void TestSelection(JsonToolServer server)
        {
            // Get initial selection
            var sel = server.GetSelection();
            Assert.IsTrue(sel.Locators.Length > 0);

            // GetSelectionText - human-readable location name
            string selText = server.GetSelectionText();
            Assert.IsFalse(string.IsNullOrEmpty(selText));

            // Navigate to a specific peptide and verify selection changes
            var doc = SkylineWindow.Document;
            var firstGroup = doc.MoleculeGroups.First();
            var firstMolecule = firstGroup.Molecules.First();
            var moleculePath = new IdentityPath(firstGroup.Id, firstMolecule.Id);
            RunUI(() => SkylineWindow.SelectedPath = moleculePath);
            WaitForConditionUI(() => SkylineWindow.SelectedPath.Equals(moleculePath));

            var sel2 = server.GetSelection();
            Assert.IsTrue(sel2.Locators.Length > 0);

            // GetSelectedElementLocator - get locator for selected molecule
            string moleculeLocator = server.GetSelectedElementLocator(@"Molecule");
            Assert.IsFalse(string.IsNullOrEmpty(moleculeLocator));

            // SetSelectedElement - navigate to a different location via locator
            var locations = server.GetLocations(JsonToolConstants.LEVEL_MOLECULE);
            Assert.AreEqual(doc.MoleculeCount, locations.Length);

            // Pick the last molecule and navigate to it
            string lastMoleculeLocator = locations.Last().Locator;
            server.SetSelectedElement(lastMoleculeLocator);
            WaitForCondition(() => server.GetSelection().Locators.Contains(lastMoleculeLocator));

            // Multi-selection: select multiple molecules at once
            string firstMoleculeLocator = locations.First().Locator;
            string secondMoleculeLocator = locations.Skip(1).First().Locator;
            server.SetSelectedElement(firstMoleculeLocator,
                TextUtil.LineSeparate(secondMoleculeLocator, lastMoleculeLocator));
            var multiSel = server.GetSelection();
            // Multi-selection should return multiple locators
            Assert.AreEqual(3, multiSel.Locators.Length,
                @"Multi-selection should return 3 locators");
            Assert.IsTrue(multiSel.Locators.Contains(firstMoleculeLocator));
            Assert.IsTrue(multiSel.Locators.Contains(secondMoleculeLocator));
            Assert.IsTrue(multiSel.Locators.Contains(lastMoleculeLocator));

            // Select the insertion node and verify round-trip
            server.SetSelectedElement(JsonUiService.INSERT_NODE_LOCATOR);
            var insertSel = server.GetSelection();
            Assert.IsTrue(insertSel.Locators.Contains(JsonUiService.INSERT_NODE_LOCATOR),
                @"Insertion node selection should round-trip through GetSelection");

            // Navigate back to a regular element to leave things in a known state
            server.SetSelectedElement(firstMoleculeLocator);
            WaitForCondition(() => server.GetSelection().Locators.Contains(firstMoleculeLocator));
        }

        private void TestLocations(JsonToolServer server)
        {
            var doc = SkylineWindow.Document;

            // Group level
            var groups = server.GetLocations(JsonToolConstants.LEVEL_GROUP);
            Assert.AreEqual(doc.MoleculeGroupCount, groups.Length);

            // Molecule level
            var molecules = server.GetLocations(JsonToolConstants.LEVEL_MOLECULE);
            Assert.AreEqual(doc.MoleculeCount, molecules.Length);

            // Precursor level
            var precursors = server.GetLocations(JsonToolConstants.LEVEL_PRECURSOR);
            Assert.AreEqual(doc.MoleculeTransitionGroupCount, precursors.Length);

            // Transition level
            var transitions = server.GetLocations(JsonToolConstants.LEVEL_TRANSITION);
            Assert.AreEqual(doc.MoleculeTransitionCount, transitions.Length);

            // Scoped enumeration - molecules under first group
            string firstGroupLocator = groups.First().Locator;
            var scopedMolecules = server.GetLocations(JsonToolConstants.LEVEL_MOLECULE, firstGroupLocator);
            Assert.AreEqual(doc.MoleculeGroups.First().MoleculeCount, scopedMolecules.Length);

            // Error: invalid level
            AssertEx.ThrowsException<ArgumentException>(() => server.GetLocations(@"invalid"));
        }

        private void TestReplicates(JsonToolServer server)
        {
            var doc = SkylineWindow.Document;
            var chromatograms = doc.Settings.MeasuredResults.Chromatograms;

            // GetReplicateName - should return current replicate
            string currentRep = server.GetReplicateName();
            Assert.IsFalse(string.IsNullOrEmpty(currentRep));

            // GetReplicateNames - count should match
            string[] names = server.GetReplicateNames();
            AssertEx.AreEqual(chromatograms.Count, names.Length);

            // SetReplicate - navigate to a different replicate
            string targetRep = names.Last();
            server.SetReplicate(targetRep);
            WaitForCondition(() => server.GetReplicateName() == targetRep);

            // Error: nonexistent replicate
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.SetReplicate(@"NonexistentReplicate_12345"));
        }

        private void TestReportDocumentation(JsonToolServer server)
        {
            var topics = server.GetReportDocTopics();
            AssertEx.IsTrue(topics.Length > 0);

            // Expect multiple entity topics from Document Grid scope (Protein, Peptide, etc.)
            AssertEx.IsTrue(topics.Length >= 10 && topics.Length <= 16,
                @"Expected 10-16 topics, got " + topics.Length);

            // No IList`1 or raw generic type names
            AssertEx.IsFalse(topics.Any(t => t.Name.Contains(@"IList") || t.Name.Contains(@"`")),
                @"Raw type names should not appear: " + string.Join(@", ", topics.Select(t => t.Name)));

            // Each topic should have a positive column count
            foreach (var topic in topics)
            {
                AssertEx.IsTrue(topic.ColumnCount > 0,
                    @"Expected positive column count for " + topic.Name);
            }

            // Extract just names for ordering checks
            var topicNames = topics.Select(t => t.Name).ToList();

            // Check hierarchy ordering (using Contains for UI-mode flexibility)
            int proteinsIdx = topicNames.FindIndex(t => t.Contains(@"Protein") || t.Contains(@"MoleculeList"));
            int peptidesIdx = topicNames.FindIndex(t =>
                (t.Contains(@"Peptide") || t.Contains(@"Molecule")) &&
                !t.Contains(@"Result") && !t.Contains(@"List"));
            int precursorsIdx = topicNames.FindIndex(t =>
                t.Contains(@"Precursor") && !t.Contains(@"Result") && !t.Contains(@"Summary"));
            int transitionsIdx = topicNames.FindIndex(t =>
                t.Contains(@"Transition") && !t.Contains(@"Result") && !t.Contains(@"Summary"));
            int replicateIdx = topicNames.FindIndex(t => t.Contains(@"Replicate"));

            AssertEx.IsTrue(proteinsIdx >= 0, @"Expected Protein/MoleculeList topic");
            AssertEx.IsTrue(peptidesIdx >= 0, @"Expected Peptides/Molecules topic");
            AssertEx.IsTrue(precursorsIdx >= 0, @"Expected Precursors topic");
            AssertEx.IsTrue(transitionsIdx >= 0, @"Expected Transitions topic");
            AssertEx.IsTrue(replicateIdx >= 0, @"Expected Replicate topic");
            AssertEx.IsTrue(proteinsIdx < peptidesIdx, @"Protein should come before Peptides");
            AssertEx.IsTrue(peptidesIdx < precursorsIdx, @"Peptides before Precursors");
            AssertEx.IsTrue(precursorsIdx < transitionsIdx, @"Precursors before Transitions");

            // Topic detail retrieval
            var firstTopic = server.GetReportDocTopic(topicNames[0]);
            AssertEx.IsNotNull(firstTopic);
            Assert.IsTrue(firstTopic.Columns.Length > 0);
            AssertEx.IsNotNull(firstTopic.Columns[0].Name);

            // Case-insensitive matching
            AssertEx.IsNotNull(server.GetReportDocTopic(topicNames[0].ToLowerInvariant()));

            // Nonexistent topic
            AssertEx.IsNull(server.GetReportDocTopic(@"CompletelyBogusTopicName"));

            // NormalizedArea discoverable (folded into a topic)
            bool foundNormalizedArea = false;
            foreach (var name in topicNames)
            {
                var detail = server.GetReportDocTopic(name);
                if (detail != null && detail.Columns.Any(c => c.Name == @"NormalizedArea"))
                {
                    foundNormalizedArea = true;
                    break;
                }
            }
            AssertEx.IsTrue(foundNormalizedArea, @"NormalizedArea should appear in some topic");

            // Audit log topics available via scope
            var auditTopics = server.GetReportDocTopics(ReportDefinitionReader.SCOPE_AUDIT_LOG);
            AssertEx.IsTrue(auditTopics.Any(t => t.Name.Contains(@"Audit")));

            // Spot-check: resolve a few columns from first topic
            var document = SkylineWindow.Document;
            var dataSchema = SkylineDataSchema.MemoryDataSchema(document, DataSchemaLocalizer.INVARIANT);
            var reader = new ReportDefinitionReader(dataSchema);
            var sampleColumns = firstTopic.Columns.Skip(3).Take(3)
                .Select(c => c.Name).ToList();
            if (sampleColumns.Count > 0)
                AssertEx.IsNotNull(reader.CreateViewSpec(BuildSelectDef(sampleColumns.ToArray())));

            // Entity references and nested parents must be resolvable (bug fix:
            // ViewEditor lets users check these nodes, so they appear in reports)
            AssertEx.IsNotNull(reader.CreateViewSpec(BuildSelectDef(@"Precursor")),
                @"Root entity 'Precursor' should be resolvable");
            AssertEx.IsNotNull(reader.CreateViewSpec(BuildSelectDef(@"Peptide")),
                @"Parent entity 'Peptide' should be resolvable from Precursor");
            AssertEx.IsNotNull(reader.CreateViewSpec(BuildSelectDef(@"ModifiedSequence")),
                @"Nested parent 'ModifiedSequence' should be resolvable");

            // Row source selection: deepest entity level touched by any column wins
            // (matching DocumentViewTransformer.ConvertFromDocumentView behavior)
            var resolver = new ColumnResolver(dataSchema);
            VerifyRowSource(resolver, new[] { @"PeptideModifiedSequence", @"PrecursorMz", @"Area" },
                typeof(Transition), @"Area is TransitionResult -> Transition row source");
            VerifyRowSource(resolver, new[] { @"PeptideModifiedSequence", @"TotalArea" },
                typeof(Precursor), @"TotalArea is PrecursorResult -> Precursor row source");
            VerifyRowSource(resolver, new[] { @"ProteinName", @"PeptideModifiedSequence" },
                typeof(Peptide), @"PeptideModifiedSequence is Peptide -> Peptide row source");
            VerifyRowSource(resolver, new[] { @"ProteinName", @"ProteinDescription" },
                typeof(Protein), @"Only Protein columns -> Protein row source");

            var aquaMods = new[]
            {
                UniMod.GetModification("Label:13C(6)15N(4) (C-term R)", out _),
                UniMod.GetModification("Label:13C(6)15N(2) (C-term K)", out _),
            };
            RunUI(() => SkylineWindow.ModifyDocument("Add K and R labeling", doc =>
                doc.ChangeSettings(doc.Settings.ChangePeptideModifications(pm =>
                        pm.AddHeavyModifications(aquaMods))
                    .ChangeTransitionFilter(tf => tf.ChangeAutoSelect(true))), AuditLogEntry.SettingsLogFunction));

            // Isotope label type pivoting: Precursor and ModifiedSequence should pivot
            // into label-prefixed columns (e.g., "light Precursor", "heavy Precursor")
            string isotopePivotPath = TestFilesDir.GetTestPath(@"report_isotope_pivot.csv");
            var isotopePivotDef = new ReportDefinition
            {
                Select = new[] { @"Peptide", @"Precursor", @"ModifiedSequence" },
                PivotIsotopeLabel = true
            };
            var isotopePivotMetadata = server.ExportReportFromDefinition(
                isotopePivotDef, isotopePivotPath, JsonToolConstants.CULTURE_INVARIANT);
            // With light + heavy labels, pivoting produces one row per peptide
            // with fewer rows than the unpivoted 2-per-peptide result
            int isotopePivotRows = GetRowCount(isotopePivotMetadata);
            AssertEx.IsTrue(isotopePivotRows == 13,
                string.Format(@"Expected 13 pivoted rows (one per peptide), got {0}", isotopePivotRows));
            // Header should contain label-prefixed columns
            var isotopePivotHeader = File.ReadLines(isotopePivotPath).First();
            AssertEx.Contains(isotopePivotHeader, @"light");
            AssertEx.Contains(isotopePivotHeader, @"heavy");
            // Should have more columns than the 3 selected (pivoted into label x value columns)
            int isotopePivotColCount = isotopePivotHeader.ParseDsvFields(TextUtil.SEPARATOR_CSV).Length;
            AssertEx.IsTrue(isotopePivotColCount > 3,
                string.Format(@"Expected pivoted columns > 3, got {0}", isotopePivotColCount));

            // Audit log scope: verify columns resolve and topic content is accessible
            string auditLogPath = TestFilesDir.GetTestPath(@"report_audit_log.csv");
            var columns = new[] { @"SummaryMessage", @"User" };
            var auditLogDef = new ReportDefinition
            {
                Select = columns,
                DataSource = ReportDefinitionReader.SCOPE_AUDIT_LOG
            };
            var auditLogViewSpec = reader.CreateViewSpec(auditLogDef, ReportDefinitionReader.SCOPE_AUDIT_LOG);
            AssertEx.IsNotNull(auditLogViewSpec, @"Audit log columns should resolve");

            // Verify audit log topic has columns that match what we resolved
            var auditLogTopicDetail = server.GetReportDocTopic(@"AuditLog",
                ReportDefinitionReader.SCOPE_AUDIT_LOG);
            foreach (var column in columns)
                Assert.IsTrue(auditLogTopicDetail.Columns.Any(c => c.Name == column));

            // Verify ModifyDocument entry appears in audit log report, then undo and verify it goes away
            var auditLogSummary = server.ExportReportFromDefinition(
                auditLogDef, auditLogPath, JsonToolConstants.CULTURE_INVARIANT);
            AssertEx.AreEqual(2, Helpers.CountLinesInString(auditLogSummary.Preview));
            AssertEx.Contains(auditLogSummary.Preview, columns.ToDsvLine(TextUtil.SEPARATOR_CSV), "Settings changed");

            RunUI(SkylineWindow.Undo);

            auditLogSummary = server.ExportReportFromDefinition(
                auditLogDef, auditLogPath, JsonToolConstants.CULTURE_INVARIANT);
            AssertEx.AreEqual(1, Helpers.CountLinesInString(auditLogSummary.Preview));
            AssertEx.Contains(auditLogSummary.Preview, columns.ToDsvLine(TextUtil.SEPARATOR_CSV));
        }

        private void TestNamedReports(JsonToolServer server)
        {
            string tempPath = TestFilesDir.GetTestPath(@"report_test.csv");

            // ExportReport - export a built-in report
            var metadata = server.ExportReport(REPORT_AREAS, tempPath, JsonToolConstants.CULTURE_INVARIANT);
            AssertEx.IsNotNull(metadata);

            Assert.AreEqual(16, GetRowCount(metadata));
            AssertEx.IsNotNull(metadata.Columns);

            // Verify file was created
            AssertEx.FileExists(tempPath);
            var lines = File.ReadAllLines(tempPath);
            Assert.IsTrue(lines.Length > 1); // Header + data rows

            // Error: nonexistent report
            string tempPath2 = TestFilesDir.GetTestPath(@"report_bad.csv");
            AssertEx.ThrowsException<Exception>(() =>
                server.ExportReport(@"NonexistentReport_12345", tempPath2, JsonToolConstants.CULTURE_INVARIANT));
        }

        private void TestReportFromDefinition(JsonToolServer server)
        {
            // Simple select
            string tempPath = TestFilesDir.GetTestPath(@"report_def_simple.csv");
            var def = BuildSelectDef(COL_PROTEIN_NAME, COL_PEPTIDE_SEQUENCE, COL_PRECURSOR_MZ);
            var metadata = server.ExportReportFromDefinition(def, tempPath, JsonToolConstants.CULTURE_INVARIANT);
            Assert.AreEqual(13, GetRowCount(metadata));
            var lines = File.ReadAllLines(tempPath);
            string header = lines[0];
            AssertEx.Contains(header, COL_PROTEIN_NAME);
            AssertEx.Contains(header, @"PeptideModifiedSequence");
            AssertEx.Contains(header, COL_PRECURSOR_MZ);

            // With filter: PrecursorMz > 500
            string tempPathFilter = TestFilesDir.GetTestPath(@"report_def_filter.csv");
            var filterDef = new ReportDefinition
            {
                Select = new[] { COL_PROTEIN_NAME, COL_PRECURSOR_MZ },
                Filter = new[]
                {
                    new ReportFilter { Column = COL_PRECURSOR_MZ, Op = @">", Value = @"500" }
                }
            };
            var filterMetadata = server.ExportReportFromDefinition(filterDef, tempPathFilter, JsonToolConstants.CULTURE_INVARIANT);
            Assert.AreEqual(11, GetRowCount(filterMetadata));
            // Verify all rows satisfy the filter
            var filterLines = File.ReadAllLines(tempPathFilter);
            int mzColIndex = Array.IndexOf(filterLines[0].ParseDsvFields(TextUtil.SEPARATOR_CSV), COL_PRECURSOR_MZ);
            Assert.IsTrue(mzColIndex >= 0);
            for (int i = 1; i < filterLines.Length; i++)
            {
                string[] cols = filterLines[i].ParseDsvFields(TextUtil.SEPARATOR_CSV);
                if (cols.Length <= mzColIndex || string.IsNullOrEmpty(cols[mzColIndex]))
                    continue;
                double mz = double.Parse(cols[mzColIndex], CultureInfo.InvariantCulture);
                Assert.IsTrue(mz > 500, @"Row {0}: PrecursorMz {1} should be > 500", i, mz);
            }

            // With sort: PrecursorMz descending
            string tempPathSort = TestFilesDir.GetTestPath(@"report_def_sort.csv");
            var sortDef = new ReportDefinition
            {
                Select = new[] { COL_PROTEIN_NAME, COL_PRECURSOR_MZ },
                Sort = new[]
                {
                    new ReportSort { Column = COL_PRECURSOR_MZ, Direction = JsonToolConstants.SORT_DESC }
                }
            };
            var sortMetadata = server.ExportReportFromDefinition(sortDef, tempPathSort, JsonToolConstants.CULTURE_INVARIANT);
            Assert.AreEqual(13, GetRowCount(sortMetadata));
            // Verify descending order
            var sortLines = File.ReadAllLines(tempPathSort);
            int sortMzIndex = Array.IndexOf(sortLines[0].ParseDsvFields(TextUtil.SEPARATOR_CSV), COL_PRECURSOR_MZ);
            double prevMz = double.MaxValue;
            for (int i = 1; i < sortLines.Length; i++)
            {
                string[] cols = sortLines[i].ParseDsvFields(TextUtil.SEPARATOR_CSV);
                if (cols.Length <= sortMzIndex || string.IsNullOrEmpty(cols[sortMzIndex]))
                    continue;
                double mz = double.Parse(cols[sortMzIndex], CultureInfo.InvariantCulture);
                Assert.IsTrue(mz <= prevMz, @"Row {0}: {1} should be <= {2}", i, mz, prevMz);
                prevMz = mz;
            }

            // With pivot_replicate
            string tempPathPivot = TestFilesDir.GetTestPath(@"report_def_pivot.csv");
            var pivotDef = BuildSelectPivotDef(COL_PEPTIDE_SEQUENCE, COL_TOTAL_AREA);
            var pivotMetadata = server.ExportReportFromDefinition(pivotDef, tempPathPivot, JsonToolConstants.CULTURE_INVARIANT);
            // Peptide row source: one row per peptide (13), not per protein (5)
            Assert.AreEqual(13, GetRowCount(pivotMetadata));
            // Pivoted header should contain replicate names as column suffixes
            var pivotHeader = File.ReadLines(tempPathPivot).First();
            // The document has replicates, so the header should have more columns than the 2 we selected
            int pivotColCount = pivotHeader.ParseDsvFields(TextUtil.SEPARATOR_CSV).Length;
            Assert.IsTrue(pivotColCount > 2);
            int replicateCount = pivotColCount - 1;

            // Long format with explicit ReplicateName column: should produce one
            // row per peptide-replicate with the four selected columns, no
            // per-replicate pivoted suffixes. Regression for the
            // report-from-definition bug where adding ReplicateName to the
            // select caused TotalArea (default) or ReplicateName itself
            // (pivot_replicate: false) to be pivoted into per-replicate columns.
            const string COL_REPLICATE_NAME = @"ReplicateName";
            var longSelect = new[]
            {
                COL_PROTEIN_NAME, COL_PEPTIDE_SEQUENCE, COL_REPLICATE_NAME, COL_TOTAL_AREA
            };
            int longRowCount = 13 * replicateCount;

            string tempPathLongDefault = TestFilesDir.GetTestPath(@"report_def_long_default.csv");
            var longDefaultDef = new ReportDefinition { Select = longSelect };
            var longDefaultMetadata = server.ExportReportFromDefinition(
                longDefaultDef, tempPathLongDefault, JsonToolConstants.CULTURE_INVARIANT);
            AssertLongFormat(tempPathLongDefault, longDefaultMetadata, longSelect, longRowCount,
                @"default pivot_replicate");

            string tempPathLongExplicit = TestFilesDir.GetTestPath(@"report_def_long_explicit.csv");
            var longExplicitDef = new ReportDefinition { Select = longSelect, PivotReplicate = false };
            var longExplicitMetadata = server.ExportReportFromDefinition(
                longExplicitDef, tempPathLongExplicit, JsonToolConstants.CULTURE_INVARIANT);
            AssertLongFormat(tempPathLongExplicit, longExplicitMetadata, longSelect, longRowCount,
                @"pivot_replicate: false");

            // With sort ascending (exercises "asc" path in ParseSortDirection)
            string tempPathSortAsc = TestFilesDir.GetTestPath(@"report_def_sort_asc.csv");
            var sortAscDef = new ReportDefinition
            {
                Select = new[] { COL_PROTEIN_NAME, COL_PRECURSOR_MZ },
                Sort = new[]
                {
                    new ReportSort { Column = COL_PRECURSOR_MZ, Direction = JsonToolConstants.SORT_ASC }
                }
            };
            server.ExportReportFromDefinition(sortAscDef, tempPathSortAsc, JsonToolConstants.CULTURE_INVARIANT);
            var sortAscLines = File.ReadAllLines(tempPathSortAsc);
            int sortAscMzIndex = Array.IndexOf(sortAscLines[0].ParseDsvFields(TextUtil.SEPARATOR_CSV), COL_PRECURSOR_MZ);
            double prevAscMz = 0;
            for (int i = 1; i < sortAscLines.Length; i++)
            {
                string[] cols = sortAscLines[i].ParseDsvFields(TextUtil.SEPARATOR_CSV);
                if (cols.Length <= sortAscMzIndex || string.IsNullOrEmpty(cols[sortAscMzIndex]))
                    continue;
                double mz = double.Parse(cols[sortAscMzIndex], CultureInfo.InvariantCulture);
                Assert.IsTrue(mz >= prevAscMz, @"Row {0}: {1} should be >= {2}", i, mz, prevAscMz);
                prevAscMz = mz;
            }

            // With unary filter: isnullorblank (exercises unary op path in ParseFilterSpecs)
            string tempPathUnary = TestFilesDir.GetTestPath(@"report_def_unary.csv");
            var unaryDef = new ReportDefinition
            {
                Select = new[] { COL_PROTEIN_NAME, COL_TOTAL_AREA },
                Filter = new[]
                {
                    new ReportFilter { Column = COL_TOTAL_AREA, Op = @"isnotnullorblank" }
                }
            };
            var unaryMetadata = server.ExportReportFromDefinition(unaryDef, tempPathUnary, JsonToolConstants.CULTURE_INVARIANT);
            Assert.IsTrue(GetRowCount(unaryMetadata) > 0);

            // Error: empty select
            string tempPathBad = TestFilesDir.GetTestPath(@"report_def_bad.csv");
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.ExportReportFromDefinition(new ReportDefinition { Select = new string[0] },
                    tempPathBad, JsonToolConstants.CULTURE_INVARIANT));

            // Error: unknown column with "did you mean" suggestion
            var badColDef = BuildSelectDef(COL_PRECURSOR_MZ + @"z", COL_PROTEIN_NAME);
            AssertEx.ThrowsException<ArgumentException>(() =>
                    server.ExportReportFromDefinition(badColDef, tempPathBad, JsonToolConstants.CULTURE_INVARIANT),
                ex => AssertEx.Contains(ex.Message, COL_PRECURSOR_MZ));

            // Error: unknown filter column
            var badFilterColDef = new ReportDefinition
            {
                Select = new[] { COL_PROTEIN_NAME },
                Filter = new[]
                {
                    new ReportFilter { Column = @"NotAColumn_xyz", Op = @">", Value = @"1" }
                }
            };
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.ExportReportFromDefinition(badFilterColDef, tempPathBad, JsonToolConstants.CULTURE_INVARIANT));

            // Error: unknown filter operation
            var badFilterOpDef = new ReportDefinition
            {
                Select = new[] { COL_PROTEIN_NAME },
                Filter = new[]
                {
                    new ReportFilter { Column = COL_PROTEIN_NAME, Op = @"bogus", Value = @"1" }
                }
            };
            AssertEx.ThrowsException<ArgumentException>(() =>
                    server.ExportReportFromDefinition(badFilterOpDef, tempPathBad, JsonToolConstants.CULTURE_INVARIANT),
                ex => AssertEx.Contains(ex.Message, @"bogus"));

            // Error: missing value for binary filter op
            var missingValDef = new ReportDefinition
            {
                Select = new[] { COL_PROTEIN_NAME },
                Filter = new[]
                {
                    new ReportFilter { Column = COL_PROTEIN_NAME, Op = @">" }
                }
            };
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.ExportReportFromDefinition(missingValDef, tempPathBad, JsonToolConstants.CULTURE_INVARIANT));

            // Error: invalid sort direction
            var badSortDef = new ReportDefinition
            {
                Select = new[] { COL_PROTEIN_NAME },
                Sort = new[]
                {
                    new ReportSort { Column = COL_PROTEIN_NAME, Direction = @"sideways" }
                }
            };
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.ExportReportFromDefinition(badSortDef, tempPathBad, JsonToolConstants.CULTURE_INVARIANT));
        }

        private void TestReportRows(JsonToolServer server)
        {
            const string culture = JsonToolConstants.CULTURE_INVARIANT;

            // count = 0 returns shape only: total_rows + columns with types + empty rows.
            // Derive expected total from this introspection call so the test is robust to
            // report-definition changes that affect row count.
            var shape = server.GetReportRows(REPORT_AREAS, 0, 0, null, null, false, culture);
            Assert.AreEqual(REPORT_AREAS, shape.Report);
            int totalRows = shape.TotalRows;
            Assert.IsTrue(totalRows > 0,
                @"Report '{0}' should produce at least one row on this document", REPORT_AREAS);
            Assert.IsTrue(shape.Columns.Length > 0);
            Assert.IsTrue(shape.Columns.All(c => !string.IsNullOrEmpty(c.Name) && !string.IsNullOrEmpty(c.Type)));
            // No length scan when include_max_length=false: no max_observed_length set.
            Assert.IsTrue(shape.Columns.All(c => c.MaxObservedLength == null && c.MaxLengthSampled == null));
            Assert.AreEqual(0, shape.Rows.Length);
            AssertEx.AreEqual(0, shape.Window.Offset);
            AssertEx.AreEqual(0, shape.Window.Count);
            Assert.IsFalse(shape.Window.Truncated);
            Assert.IsNull(shape.TruncatedAt);

            // count < total_rows returns the requested window only, with full totals.
            int small_n = Math.Min(3, totalRows);
            var small = server.GetReportRows(REPORT_AREAS, 0, small_n, null, null, false, culture);
            Assert.AreEqual(small_n, small.Rows.Length);
            Assert.AreEqual(totalRows, small.TotalRows);
            Assert.AreEqual(0, small.Window.Offset);
            Assert.AreEqual(small_n, small.Window.Count);
            Assert.IsFalse(small.Window.Truncated);

            // count > total_rows clamps to the available rows with truncated=false.
            var oversize = server.GetReportRows(REPORT_AREAS, 0, totalRows + 100, null, null, false, culture);
            Assert.AreEqual(totalRows, oversize.Rows.Length);
            Assert.AreEqual(totalRows, oversize.TotalRows);
            Assert.IsFalse(oversize.Window.Truncated);

            // Tail pattern: offset = total - N returns the last N rows.
            int tail_n = Math.Min(2, totalRows);
            var tail = server.GetReportRows(REPORT_AREAS, totalRows - tail_n, tail_n, null, null, false, culture);
            Assert.AreEqual(tail_n, tail.Rows.Length);
            Assert.AreEqual(totalRows - tail_n, tail.Window.Offset);
            // The last row of the tail window should match the last row of the full result.
            CollectionAssert.AreEqual(oversize.Rows[totalRows - 1], tail.Rows[tail_n - 1]);

            // include_max_length populates max_observed_length on string columns; non-string
            // columns omit the field. Rat_plasma is small, so max_length_sampled stays null
            // (the value is exact, not a sampled estimate).
            var withLengths = server.GetReportRows(REPORT_AREAS, 0, 3, null, null, true, culture);
            var stringCols = withLengths.Columns.Where(c => c.Type == @"string").ToArray();
            Assert.IsTrue(stringCols.Length > 0, @"Report must have at least one string column");
            foreach (var col in stringCols)
            {
                Assert.IsNotNull(col.MaxObservedLength,
                    @"String column {0} should have max_observed_length when include_max_length=true",
                    col.Name);
                Assert.IsTrue(col.MaxObservedLength.Value > 0,
                    @"Column {0} should have positive max_observed_length", col.Name);
                Assert.IsNull(col.MaxLengthSampled,
                    @"With total_rows={0} <= sample limit, max_length_sampled should be omitted (exact)",
                    withLengths.TotalRows);
            }
            // Numeric / boolean / datetime columns omit max_observed_length. Text
            // columns -- both raw strings and entity wrappers reported as "other" --
            // are scanned, so they may carry a length.
            foreach (var col in withLengths.Columns.Where(c => c.Type != @"string" && c.Type != @"other"))
            {
                Assert.IsNull(col.MaxObservedLength,
                    @"Non-text column {0} (type {1}) should omit max_observed_length",
                    col.Name, col.Type);
            }

            // Filter on get_report_rows reduces returned rows and the total reflects the
            // filtered count (not the underlying report's count).
            var filter = new[]
            {
                new ReportFilter { Column = COL_PRECURSOR_MZ, Op = @">", Value = @"500" }
            };
            var filtered = server.GetReportRows(REPORT_AREAS, 0, 100, null, filter, false, culture);
            Assert.IsTrue(filtered.TotalRows < oversize.TotalRows,
                @"Filtered total rows ({0}) should be less than unfiltered ({1})",
                filtered.TotalRows, oversize.TotalRows);
            Assert.AreEqual(filtered.TotalRows, filtered.Rows.Length,
                @"With count > filtered_total, Rows count should match total_rows");

            // Column projection: subset of the report's columns by display name.
            // Use a column we know exists in the report (the first column).
            string firstColName = oversize.Columns[0].Name;
            var projected = server.GetReportRows(REPORT_AREAS, 0, 1,
                new[] { firstColName }, null, false, culture);
            Assert.AreEqual(1, projected.Columns.Length);
            Assert.AreEqual(firstColName, projected.Columns[0].Name);
            Assert.AreEqual(1, projected.Rows[0].Length);

            // Cell-cap enforcement: long values are truncated to MaxCellLength characters
            // plus the "..." marker. Drive the truncation path with a temporarily lowered
            // cell cap so the assertion is meaningful for any test document.
            int savedCellLength = JsonToolServer.MaxCellLength;
            try
            {
                JsonToolServer.MaxCellLength = 5;
                var truncated = server.GetReportRows(REPORT_AREAS, 0, totalRows, null, null, false, culture);
                bool sawTruncated = false;
                int expectedCap = JsonToolServer.MaxCellLength + 3; // "..."
                foreach (var row in truncated.Rows)
                {
                    foreach (var cell in row)
                    {
                        if (cell == null)
                            continue;
                        Assert.IsTrue(cell.Length <= expectedCap,
                            @"Cell length {0} exceeds cap of {1}", cell.Length, expectedCap);
                        if (cell.Length == expectedCap)
                        {
                            StringAssert.EndsWith(cell, @"...");
                            sawTruncated = true;
                        }
                    }
                }
                Assert.IsTrue(sawTruncated,
                    @"Lowering MaxCellLength to 5 should produce at least one truncated cell");
            }
            finally
            {
                JsonToolServer.MaxCellLength = savedCellLength;
            }

            // Row-cap enforcement: when the captured window's payload exceeds
            // MaxResponseChars, trailing rows are dropped and TruncatedAt is set to the
            // index the caller should resume at. Lower the cap to force a drop.
            int savedResponseChars = JsonToolServer.MaxResponseChars;
            try
            {
                JsonToolServer.MaxResponseChars = 200;
                var rowCapped = server.GetReportRows(REPORT_AREAS, 0, totalRows, null, null, false, culture);
                Assert.IsTrue(rowCapped.Window.Truncated,
                    @"Lowered cap should force the row-drop path to run");
                Assert.IsNotNull(rowCapped.TruncatedAt);
                Assert.AreEqual(rowCapped.Window.Offset + rowCapped.Window.Count, rowCapped.TruncatedAt.Value);
                Assert.IsTrue(rowCapped.Window.Count < totalRows);
                Assert.AreEqual(totalRows, rowCapped.TotalRows,
                    @"Truncation should not change total_rows");
            }
            finally
            {
                JsonToolServer.MaxResponseChars = savedResponseChars;
            }

            // Resume round-trip: when the row-cap drops trailing rows, calling again
            // with offset = TruncatedAt must return the row that would have been at that
            // position in an uncapped result. Catches off-by-one in TruncatedAt.
            int savedResponseCharsForResume = JsonToolServer.MaxResponseChars;
            try
            {
                JsonToolServer.MaxResponseChars = 200;
                var firstHalf = server.GetReportRows(REPORT_AREAS, 0, totalRows, null, null, false, culture);
                Assert.IsTrue(firstHalf.Window.Truncated);
                Assert.IsNotNull(firstHalf.TruncatedAt);
                int resumeOffset = firstHalf.TruncatedAt.Value;
                // Restore the cap so the resume call doesn't trim again -- we want the row
                // at resumeOffset, not a re-truncated window.
                JsonToolServer.MaxResponseChars = savedResponseCharsForResume;
                var resumed = server.GetReportRows(REPORT_AREAS, resumeOffset,
                    totalRows - resumeOffset, null, null, false, culture);
                Assert.IsTrue(resumed.Rows.Length > 0,
                    @"Resume at TruncatedAt={0} should return at least one row (totalRows={1})",
                    resumeOffset, totalRows);
                CollectionAssert.AreEqual(oversize.Rows[resumeOffset], resumed.Rows[0],
                    @"Resume row {0} must match the uncapped row at the same offset", resumeOffset);
            }
            finally
            {
                JsonToolServer.MaxResponseChars = savedResponseCharsForResume;
            }

            // Entity-wrapper text columns (type "other") populate max_observed_length too.
            // Regression: an earlier version scanned only typeof(string), so named reports
            // whose text columns are entity wrappers reported null on every column.
            var withLengthsWide = server.GetReportRows(REPORT_AREAS, 0, 0, null, null, true, culture);
            var otherTextCols = withLengthsWide.Columns.Where(c => c.Type == @"other").ToArray();
            Assert.IsTrue(otherTextCols.Length > 0,
                @"Report '{0}' should include at least one entity-wrapper column for this regression check",
                REPORT_AREAS);
            foreach (var col in otherTextCols)
            {
                Assert.IsNotNull(col.MaxObservedLength,
                    @"Entity-wrapper column {0} should have max_observed_length when include_max_length=true",
                    col.Name);
                Assert.IsTrue(col.MaxObservedLength.Value > 0,
                    @"Entity-wrapper column {0} should have positive max_observed_length", col.Name);
            }

            // max_length_sampled = true branch: when total rows exceed the sample cap,
            // text columns are flagged as sampled (lower-bound estimate). Drive the path
            // by lowering MaxLengthSampleRows so a tiny report still trips the cap.
            int savedSampleRows = JsonToolServer.MaxLengthSampleRows;
            try
            {
                JsonToolServer.MaxLengthSampleRows = 1;
                var sampled = server.GetReportRows(REPORT_AREAS, 0, 0, null, null, true, culture);
                var sampledTextCols = sampled.Columns
                    .Where(c => (c.Type == @"string" || c.Type == @"other") && c.MaxObservedLength != null)
                    .ToArray();
                Assert.IsTrue(sampledTextCols.Length > 0,
                    @"Lowering MaxLengthSampleRows to 1 should still produce text columns with lengths");
                foreach (var col in sampledTextCols)
                {
                    Assert.AreEqual(true, col.MaxLengthSampled,
                        @"With totalRows ({0}) > MaxLengthSampleRows (1), column {1} should be flagged sampled=true",
                        sampled.TotalRows, col.Name);
                }
            }
            finally
            {
                JsonToolServer.MaxLengthSampleRows = savedSampleRows;
            }

            // count cap from ValidateWindow: requests beyond the max are rejected.
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetReportRows(REPORT_AREAS, 0, JsonToolServer.MaxRowCount + 1,
                    null, null, false, culture));

            // Error: nonexistent report
            AssertEx.ThrowsException<Exception>(() =>
                server.GetReportRows(@"NonexistentReport_xyz", 0, 5, null, null, false, culture));

            // Error: negative offset
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetReportRows(REPORT_AREAS, -1, 5, null, null, false, culture));

            // Error: negative count
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetReportRows(REPORT_AREAS, 0, -1, null, null, false, culture));

            // Error: unknown projection column
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetReportRows(REPORT_AREAS, 0, 1,
                    new[] { @"NotARealColumn_xyz" }, null, false, culture));

            // Error: unknown filter column
            var badFilter = new[]
            {
                new ReportFilter { Column = @"NotARealColumn_xyz", Op = @">", Value = @"1" }
            };
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetReportRows(REPORT_AREAS, 0, 1, null, badFilter, false, culture));
        }

        private void TestReportFromDefinitionRows(JsonToolServer server)
        {
            const string culture = JsonToolConstants.CULTURE_INVARIANT;

            var def = BuildSelectDef(COL_PROTEIN_NAME, COL_PEPTIDE_SEQUENCE, COL_PRECURSOR_MZ);

            // count = 0 returns shape only.
            var shape = server.GetReportFromDefinitionRows(def, 0, 0, false, culture);
            Assert.AreEqual(13, shape.TotalRows);
            Assert.AreEqual(3, shape.Columns.Length);
            Assert.AreEqual(0, shape.Rows.Length);
            Assert.IsFalse(shape.Window.Truncated);
            // Column types should match what the report schema reports.
            Assert.IsTrue(shape.Columns.Any(c => c.Type == @"string"));
            Assert.IsTrue(shape.Columns.Any(c => c.Type == @"number"));

            // count < total_rows
            var window = server.GetReportFromDefinitionRows(def, 0, 5, false, culture);
            Assert.AreEqual(5, window.Rows.Length);
            Assert.AreEqual(13, window.TotalRows);
            Assert.AreEqual(0, window.Window.Offset);
            Assert.AreEqual(5, window.Window.Count);
            Assert.IsFalse(window.Window.Truncated);

            // Each captured row has one cell per column.
            foreach (var row in window.Rows)
                Assert.AreEqual(3, row.Length);

            // include_max_length: string columns get max_observed_length; numeric omit.
            var withLengths = server.GetReportFromDefinitionRows(def, 0, 3, true, culture);
            var stringCols = withLengths.Columns.Where(c => c.Type == @"string").ToArray();
            Assert.IsTrue(stringCols.Length > 0);
            foreach (var col in stringCols)
                Assert.IsNotNull(col.MaxObservedLength);

            // Filter applied via the definition reduces totals.
            var filterDef = new ReportDefinition
            {
                Select = new[] { COL_PROTEIN_NAME, COL_PRECURSOR_MZ },
                Filter = new[]
                {
                    new ReportFilter { Column = COL_PRECURSOR_MZ, Op = @">", Value = @"500" }
                }
            };
            var filtered = server.GetReportFromDefinitionRows(filterDef, 0, 100, false, culture);
            Assert.AreEqual(11, filtered.TotalRows);
            Assert.AreEqual(11, filtered.Rows.Length);

            // Sort applied via the definition should produce the same row count.
            var sortDef = new ReportDefinition
            {
                Select = new[] { COL_PROTEIN_NAME, COL_PRECURSOR_MZ },
                Sort = new[]
                {
                    new ReportSort { Column = COL_PRECURSOR_MZ, Direction = JsonToolConstants.SORT_DESC }
                }
            };
            var sorted = server.GetReportFromDefinitionRows(sortDef, 0, 100, false, culture);
            Assert.AreEqual(13, sorted.TotalRows);
            int mzIdx = Array.IndexOf(sorted.Columns.Select(c => c.Name).ToArray(), COL_PRECURSOR_MZ);
            Assert.IsTrue(mzIdx >= 0);
            double prev = double.MaxValue;
            foreach (var row in sorted.Rows)
            {
                if (string.IsNullOrEmpty(row[mzIdx])) continue;
                double mz = double.Parse(row[mzIdx], CultureInfo.InvariantCulture);
                Assert.IsTrue(mz <= prev, @"Rows not descending: {0} after {1}", mz, prev);
                prev = mz;
            }

            // Server-side cell truncation: no cell exceeds the cap.
            const int cellCap = 203; // 200 chars + "..." marker
            foreach (var row in sorted.Rows)
                foreach (var cell in row)
                    if (cell != null)
                        Assert.IsTrue(cell.Length <= cellCap);

            // Error: negative offset/count
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetReportFromDefinitionRows(def, -1, 5, false, culture));
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetReportFromDefinitionRows(def, 0, -1, false, culture));

            // Error: bad definition (empty select)
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetReportFromDefinitionRows(new ReportDefinition { Select = new string[0] },
                    0, 5, false, culture));
        }

        private static int GetRowCount(ReportMetadata metadata)
        {
            return metadata.RowCount ?? 0;
        }

        private static void AssertLongFormat(string filePath, ReportMetadata metadata,
            string[] expectedColumns, int expectedRowCount, string variant)
        {
            Assert.AreEqual(expectedRowCount, GetRowCount(metadata),
                @"Long-format row count mismatch ({0})", variant);
            var header = File.ReadLines(filePath).First()
                .ParseDsvFields(TextUtil.SEPARATOR_CSV);
            CollectionAssert.AreEqual(expectedColumns, header,
                @"Long-format ({0}) header mismatch", variant);
        }

        private static void VerifyRowSource(ColumnResolver resolver, string[] columns,
            Type expectedRowSource, string message)
        {
            var result = resolver.Resolve(columns);
            AssertEx.AreEqual(expectedRowSource, result.RowSourceType,
                string.Format(@"Row source mismatch: {0}", message));
        }

        private static ReportDefinition BuildSelectDef(params string[] columns)
        {
            return new ReportDefinition { Select = columns };
        }

        private static ReportDefinition BuildSelectPivotDef(params string[] columns)
        {
            return new ReportDefinition { Select = columns, PivotReplicate = true };
        }

        private void TestDocumentSettings(JsonToolServer server)
        {
            string elementName = typeof(SrmSettings)
                .GetCustomAttribute<XmlRootAttribute>()
                ?.ElementName; // "settings_summary"
            string expectedTag = @"<" + elementName;

            string docSettingsPath = TestFilesDir.GetTestPath(@"doc_settings.xml");
            string result = server.GetDocumentSettings(docSettingsPath);
            AssertEx.FileExists(docSettingsPath);
            string xml = File.ReadAllText(docSettingsPath);
            AssertEx.Contains(xml, expectedTag);

            string defSettingsPath = TestFilesDir.GetTestPath(@"default_settings.xml");
            string defResult = server.GetDefaultSettings(defSettingsPath);
            AssertEx.FileExists(defSettingsPath);
            string defXml = File.ReadAllText(defSettingsPath);
            AssertEx.Contains(defXml, expectedTag);

            // Document settings and default settings should differ
            Assert.AreNotEqual(xml, defXml);
        }

        private void TestAvailableTutorials(JsonToolServer server)
        {
            var tutorials = server.GetAvailableTutorials();
            Assert.IsTrue(tutorials.Length > 0);

            Assert.AreEqual(TutorialCatalog.Tutorials.Length, tutorials.Length);

            // Each tutorial should have non-null properties
            foreach (var tutorial in tutorials)
            {
                Assert.IsFalse(string.IsNullOrEmpty(tutorial.Name),
                    @"Tutorial Name should not be null or empty");
                Assert.IsFalse(string.IsNullOrEmpty(tutorial.Title),
                    @"Tutorial Title should not be null or empty");
            }
        }

        private void TestCliHelp(JsonToolServer server)
        {
            // RunCommandSilent with --help should return sections list
            string iwBefore = GetImmediateWindowText();
            string sections = server.RunCommandSilent(@"--help=sections", @"--help=no-borders");
            Assert.IsFalse(string.IsNullOrEmpty(sections));
            // Silent mode should not write to Immediate Window
            Assert.AreEqual(iwBefore, GetImmediateWindowText());
        }

        private void TestDiagnosticLogging(JsonRpcDispatcher dispatcher)
        {
            // Helper to build a JSON-RPC 2.0 request with optional logging
            JObject buildRequest(string method, bool log, params string[] args)
            {
                var obj = new JObject
                {
                    [nameof(JSON_RPC.jsonrpc)] = JsonToolConstants.JSONRPC_VERSION,
                    [nameof(JSON_RPC.method)] = method,
                    [nameof(JSON_RPC.id)] = 1
                };
                if (args.Length > 0)
                    obj[nameof(JSON_RPC.@params)] = new JArray(args);
                if (log)
                    obj[nameof(JSON_RPC._log)] = true;
                return obj;
            }

            // Logging disabled by default - no _log field in response
            string normalResult = dispatcher.HandleRequest(buildRequest(nameof(IJsonToolService.GetVersion), false));
            var normalJson = JObject.Parse(normalResult);
            Assert.IsNotNull(normalJson[nameof(JSON_RPC.result)]);
            Assert.IsNull(normalJson[nameof(JSON_RPC._log)]);

            // Logging enabled but GetVersion has no Log() calls - no _log field
            string loggedResult = dispatcher.HandleRequest(buildRequest(nameof(IJsonToolService.GetVersion), true));
            var loggedJson = JObject.Parse(loggedResult);
            Assert.IsNotNull(loggedJson[nameof(JSON_RPC.result)]);
            Assert.IsNull(loggedJson[nameof(JSON_RPC._log)]);

            // Error response without logging - no _log field
            string errorResult = dispatcher.HandleRequest(buildRequest(@"NotARealMethod", false));
            var errorJson = JObject.Parse(errorResult);
            Assert.IsNotNull(errorJson[nameof(JSON_RPC.error)]);
            Assert.IsNull(errorJson[nameof(JSON_RPC._log)]);

            // ExportReportFromDefinition with logging - _log field should appear
            string reportPath = TestFilesDir.GetTestPath(@"report_log_test.csv");
            var reportDef = new JObject { [@"select"] = new JArray(COL_PROTEIN_NAME, COL_PRECURSOR_MZ) };
            var reportRequest = new JObject
            {
                [nameof(JSON_RPC.jsonrpc)] = JsonToolConstants.JSONRPC_VERSION,
                [nameof(JSON_RPC.method)] = nameof(IJsonToolService.ExportReportFromDefinition),
                [nameof(JSON_RPC.@params)] = new JArray(reportDef, reportPath,
                    JsonToolConstants.CULTURE_INVARIANT),
                [nameof(JSON_RPC._log)] = true,
                [nameof(JSON_RPC.id)] = 1
            };
            string reportResult = dispatcher.HandleRequest(reportRequest);
            var reportResultJson = JObject.Parse(reportResult);
            Assert.IsNotNull(reportResultJson[nameof(JSON_RPC.result)]);
            string logContent = (string)reportResultJson[nameof(JSON_RPC._log)];
            Assert.IsNotNull(logContent, @"Log should appear for method with Log() calls");
            AssertEx.Contains(logContent, @"ms");
            AssertEx.Contains(logContent, @"Resolved");

            // Same call without logging - no _log field
            string reportPath2 = TestFilesDir.GetTestPath(@"report_nolog_test.csv");
            var noLogRequest = new JObject
            {
                [nameof(JSON_RPC.jsonrpc)] = JsonToolConstants.JSONRPC_VERSION,
                [nameof(JSON_RPC.method)] = nameof(IJsonToolService.ExportReportFromDefinition),
                [nameof(JSON_RPC.@params)] = new JArray(reportDef, reportPath2,
                    JsonToolConstants.CULTURE_INVARIANT),
                [nameof(JSON_RPC.id)] = 1
            };
            string noLogResult = dispatcher.HandleRequest(noLogRequest);
            var noLogResultJson = JObject.Parse(noLogResult);
            Assert.IsNotNull(noLogResultJson[nameof(JSON_RPC.result)]);
            Assert.IsNull(noLogResultJson[nameof(JSON_RPC._log)]);
        }

        private void TestOpenForms(JsonToolServer server)
        {
            var forms = server.GetOpenForms();
            Assert.IsTrue(forms.Length > 0);
            // The Targets panel (SequenceTreeForm) should always be open
            Assert.IsTrue(forms.Any(f => f.Type == nameof(SequenceTreeForm)));
        }

        private void TestScreenCapturePermissionDlg(JsonToolServer server)
        {
            // Ensure permission is not pre-granted
            RunUI(() =>
            {
                Settings.Default.AllowMcpScreenCapture = false;
                ScreenCapture.ResetSessionPermission();
            });

            string formId = server.GetOpenForms()
                .First(f => f.Type == nameof(SequenceTreeForm)).Id;

            // First call with no permission yet: returns Pending synchronously
            // and asynchronously opens the confirmation dialog. The previous
            // implementation blocked the pipe thread inside ShowDialog; the
            // new flow returns immediately so the test thread does not need
            // ActionUtil.RunAsync indirection to drive the dialog.
            string pendingPath = TestFilesDir.GetTestPath(@"pending_test.png");
            string pendingResult = server.GetFormImage(formId, pendingPath);
            AssertEx.AreEqual(JsonUiService.LLM_MSG_SCREEN_CAPTURE_PERMISSION_REQUIRED.Value, pendingResult);
            AssertEx.FileNotExists(pendingPath,
                @"Pending response must not write a file");
            var dlg = WaitForOpenForm<ScreenCapturePermissionDlg>();

            // Second call while the prompt is still pending: returns Pending
            // again without opening a second dialog.
            string repeatPendingPath = TestFilesDir.GetTestPath(@"pending_repeat.png");
            string repeatPendingResult = server.GetFormImage(formId, repeatPendingPath);
            AssertEx.AreEqual(JsonUiService.LLM_MSG_SCREEN_CAPTURE_PERMISSION_REQUIRED.Value, repeatPendingResult);
            AssertEx.FileNotExists(repeatPendingPath);
            AssertEx.AreEqual(1, FormUtil.OpenForms.OfType<ScreenCapturePermissionDlg>().Count());

            // User clicks Cancel: state records denial.
            Assert.IsFalse(dlg.DoNotAskAgain);
            CancelDialog(dlg);

            // Subsequent calls return Denied without re-prompting.
            string deniedPath = TestFilesDir.GetTestPath(@"denied_test.png");
            string deniedResult = server.GetFormImage(formId, deniedPath);
            AssertEx.AreEqual(JsonUiService.LLM_MSG_SCREEN_CAPTURE_DENIED.Value, deniedResult);
            AssertEx.FileNotExists(deniedPath);
            Assert.IsFalse(FormUtil.OpenForms.OfType<ScreenCapturePermissionDlg>().Any(),
                @"Session-denied state must not open a second dialog");

            // Input validation must run before the environment check: an invalid
            // formId throws ArgumentException whether or not screen capture is
            // currently available. (Regression guard for #4229 - on nightly
            // machines with disconnected Remote Desktop, IsDesktopAvailable
            // returned false and short-circuited the form-existence check.)
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetFormImage(@"NonexistentForm:NoTitle",
                    TestFilesDir.GetTestPath(@"denied_invalid.png")));

            // Reset and walk through the Allow path.
            RunUI(ScreenCapture.ResetSessionPermission);
            string allowPath = TestFilesDir.GetTestPath(@"allow_test.png");
            string allowPendingResult = server.GetFormImage(formId, allowPath);
            AssertEx.AreEqual(JsonUiService.LLM_MSG_SCREEN_CAPTURE_PERMISSION_REQUIRED.Value, allowPendingResult);
            dlg = WaitForOpenForm<ScreenCapturePermissionDlg>();
            Assert.IsFalse(dlg.DoNotAskAgain);
            OkDialog(dlg);

            // After Allow, the next call captures. Without a desktop session (e.g. a
            // disconnected Remote Desktop) the form is rendered off-screen instead.
            server.GetFormImage(formId, allowPath);
            AssertEx.FileExists(allowPath);
            Assert.IsTrue(new FileInfo(allowPath).Length > 0);

            // Session permission persists: subsequent calls capture without a dialog.
            string sessionPath = TestFilesDir.GetTestPath(@"session_test.png");
            server.GetFormImage(formId, sessionPath);
            AssertEx.FileExists(sessionPath);
            Assert.IsFalse(FormUtil.OpenForms.OfType<ScreenCapturePermissionDlg>().Any());

            // Malformed formId is rejected on the pipe thread before any
            // permission prompt fires - an obvious bad-input request must not
            // interrupt the user with a confirmation dialog. Reset first so we
            // start from un-granted state.
            RunUI(() =>
            {
                Settings.Default.AllowMcpScreenCapture = false;
                ScreenCapture.ResetSessionPermission();
            });
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetFormImage(@"NoColonHere",
                    TestFilesDir.GetTestPath(@"malformed_test.png")));
            Assert.IsFalse(FormUtil.OpenForms.OfType<ScreenCapturePermissionDlg>().Any(),
                @"Malformed formId must not trigger the permission dialog");

            // Test Allow + DoNotAskAgain - should persist the setting
            string persistPath = TestFilesDir.GetTestPath(@"persist_test.png");
            string persistPendingResult = server.GetFormImage(formId, persistPath);
            AssertEx.AreEqual(JsonUiService.LLM_MSG_SCREEN_CAPTURE_PERMISSION_REQUIRED.Value, persistPendingResult);
            dlg = WaitForOpenForm<ScreenCapturePermissionDlg>();
            RunUI(() => dlg.DoNotAskAgain = true);
            OkDialog(dlg);
            Assert.IsTrue(Settings.Default.AllowMcpScreenCapture);

            server.GetFormImage(formId, persistPath);
            AssertEx.FileExists(persistPath);

            // Clean up setting for other tests
            RunUI(() =>
            {
                Settings.Default.AllowMcpScreenCapture = false;
                ScreenCapture.ResetSessionPermission();
            });
        }

        private void TestFormImage(JsonToolServer server)
        {
            // Grant permission so we can test image capture without dialog
            RunUI(() => Settings.Default.AllowMcpScreenCapture = true);

            // Capture the Targets panel
            string formId = server.GetOpenForms()
                .First(f => f.Type == nameof(SequenceTreeForm)).Id;
            string imageName = @"form_image_test.png";
            string imagePath = TestFilesDir.GetTestPath(imageName);

            // Captured from the screen, or rendered off-screen when there is no desktop session.
            string result = server.GetFormImage(formId, imagePath);
            AssertEx.FileExists(imagePath);
            Assert.IsTrue(new FileInfo(imagePath).Length > 0);
            // Result should be the file path (forward-slash format)
            AssertEx.Contains(result, imageName);

            // Verify the image is valid by loading it
            using (var img = Image.FromFile(imagePath))
            {
                Assert.IsTrue(img.Width > 0);
                Assert.IsTrue(img.Height > 0);
            }

            // Auto-generated path (null filePath) - exercise default path logic
            string autoImagePath = null;
            try
            {
                autoImagePath = server.GetFormImage(formId);
                AssertEx.FileExists(autoImagePath);
            }
            finally
            {
                if (autoImagePath != null)
                    FileEx.SafeDelete(autoImagePath);
            }

            // Error: invalid form ID
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetFormImage(@"NonexistentForm:NoTitle",
                    TestFilesDir.GetTestPath(@"form_bad.png")));

            // Clean up
            RunUI(() => Settings.Default.AllowMcpScreenCapture = false);
        }

        private void TestGraphDataAndImage(JsonToolServer server)
        {
            // Find a graph form from the open forms list
            var forms = server.GetOpenForms();
            var graphForm = forms.FirstOrDefault(f => f.Type.Contains(@"GraphSummary"));
            if (graphForm == null)
            {
                // No graph open - skip gracefully (Rat_plasma.sky should have graphs)
                return;
            }

            string graphId = graphForm.Id;

            // GetGraphData - export to TSV
            string dataPath = TestFilesDir.GetTestPath(@"graph_data.tsv");
            string dataResult = server.GetGraphData(graphId, dataPath);
            AssertEx.FileExists(dataPath);
            Assert.IsTrue(new FileInfo(dataPath).Length > 0);

            // GetGraphImage - export to PNG
            string imagePath = TestFilesDir.GetTestPath(@"graph_image.png");
            string imageResult = server.GetGraphImage(graphId, imagePath);
            AssertEx.FileExists(imagePath);
            Assert.IsTrue(new FileInfo(imagePath).Length > 0);
            // Verify it's a valid image
            using (var img = Image.FromFile(imagePath))
            {
                Assert.IsTrue(img.Width > 0);
                Assert.IsTrue(img.Height > 0);
            }

            // Auto-generated path (null filePath) - exercise default path logic
            string autoDataPath = null;
            try
            {
                autoDataPath = server.GetGraphData(graphId);
                AssertEx.FileExists(autoDataPath);
            }
            finally
            {
                if (autoDataPath != null)
                    FileEx.SafeDelete(autoDataPath);
            }

            // Error: invalid graph ID
            string badGraphPath = TestFilesDir.GetTestPath(@"graph_bad.tsv");
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetGraphData(@"NonexistentGraph:NoTitle", badGraphPath));
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetGraphImage(@"NonexistentGraph:NoTitle",
                    TestFilesDir.GetTestPath(@"graph_bad.png")));

            // Error: non-graph form used with graph methods
            string nonGraphId = forms.First(f => f.Type == nameof(SequenceTreeForm)).Id;
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetGraphData(nonGraphId, badGraphPath));
        }

        /// <summary>
        /// Exercises GetGraphZoom, ZoomGraphTo and ClickGraph against a populated summary graph:
        /// GetGraphZoom reports the pane's data bounds, ZoomGraphTo narrows the view and reads back what it
        /// reports applying, and ClickGraph selects the replicate whose bar it clicked.
        /// </summary>
        private void TestGraphInteraction(JsonToolServer server)
        {
            // Room for the graph. Docked into the default-sized window this pane is about 365x153, and 42
            // replicate labels leave no vertical space for a chart: ZedGraph lays out a rect with NEGATIVE
            // height, which contains no point, so every click misses.
            RunUI(() =>
            {
                SkylineWindow.WindowState = FormWindowState.Normal;
                SkylineWindow.Size = new Size(1200, 800);
                SkylineWindow.ShowPeakAreaReplicateComparison();
            });
            // A peptide, so the graph has a bar per replicate with a real area behind it. Whatever the tests
            // before this one left selected may have none, and a graph of empty bars has nothing to click.
            RunUI(() => SkylineWindow.SelectedPath =
                SkylineWindow.Document.GetPathTo((int) SrmDocument.Level.Molecules, 0));
            WaitForGraphs();
            try
            {
                // The PEAK AREA graph specifically: several GraphSummary forms are open by now, and taking
                // the first would as easily hand back the retention times graph. Matched on its own title,
                // so this holds in every language the test runs in.
                string graphTitle = null;
                RunUI(() => graphTitle = SkylineWindow.GraphPeakArea.Text);
                string graphId = server.GetOpenForms()
                    .First(f => f.Type.Contains(@"GraphSummary") &&
                                f.Id.EndsWith(graphTitle, StringComparison.Ordinal)).Id;

                var zoom = server.GetGraphZoom(graphId);
                Assert.IsNotNull(zoom);
                AssertEx.IsTrue(zoom.Left < zoom.Right, $@"Expected Left < Right, got {zoom.Left}..{zoom.Right}");
                AssertEx.IsTrue(zoom.Bottom < zoom.Top, $@"Expected Bottom < Top, got {zoom.Bottom}..{zoom.Top}");

                // ZoomGraphTo an inner rectangle: the applied X range narrows, and
                // GetGraphZoom reads back exactly what ZoomGraphTo reports applying.
                double xInset = (zoom.Right - zoom.Left) / 4;
                double yInset = (zoom.Top - zoom.Bottom) / 4;
                var request = new SkylineTool.Rectangle
                {
                    Left = zoom.Left + xInset,
                    Right = zoom.Right - xInset,
                    Top = zoom.Top - yInset,
                    Bottom = zoom.Bottom + yInset
                };
                var applied = server.ZoomGraphTo(graphId, request);
                Assert.IsNotNull(applied);
                AssertEx.IsTrue(applied.Right - applied.Left < zoom.Right - zoom.Left,
                    @"ZoomGraphTo should have narrowed the X range.");
                var readBack = server.GetGraphZoom(graphId);
                AssertEx.AreEqual(applied.Left, readBack.Left, 1e-6, @"ZoomGraphTo/GetGraphZoom disagree on Left");
                AssertEx.AreEqual(applied.Right, readBack.Right, 1e-6, @"ZoomGraphTo/GetGraphZoom disagree on Right");
                AssertEx.AreEqual(applied.Top, readBack.Top, 1e-6, @"ZoomGraphTo/GetGraphZoom disagree on Top");
                AssertEx.AreEqual(applied.Bottom, readBack.Bottom, 1e-6, @"ZoomGraphTo/GetGraphZoom disagree on Bottom");

                // An EQUAL edge pair means "no zoom in this direction", leaving that axis exactly as it was.
                // That is also what stops a zoom ever writing Min == Max onto an axis whose auto flags it has
                // just cleared, which nothing downstream repairs and which draws the pane collapsed.
                double flatInset = (readBack.Right - readBack.Left) / 4;
                var flat = new SkylineTool.Rectangle
                {
                    Left = readBack.Left + flatInset, Right = readBack.Right - flatInset,
                    Top = readBack.Top, Bottom = readBack.Top
                };
                var afterFlat = server.ZoomGraphTo(graphId, flat);
                AssertEx.AreEqual(readBack.Top, afterFlat.Top, 1e-6, @"Equal top/bottom should leave Y alone");
                AssertEx.AreEqual(readBack.Bottom, afterFlat.Bottom, 1e-6, @"Equal top/bottom should leave Y alone");
                AssertEx.IsTrue(afterFlat.Right - afterFlat.Left < readBack.Right - readBack.Left,
                    @"Equal top/bottom should still have zoomed X");

                // Equal corners ask for nothing at all, and must change nothing rather than collapse an axis.
                var afterEmpty = server.ZoomGraphTo(graphId,
                    new SkylineTool.Rectangle
                    {
                        Left = afterFlat.Left, Right = afterFlat.Left,
                        Top = afterFlat.Top, Bottom = afterFlat.Top
                    });
                AssertEx.AreEqual(afterFlat.Left, afterEmpty.Left, 1e-6, @"An empty rectangle should change nothing");
                AssertEx.AreEqual(afterFlat.Right, afterEmpty.Right, 1e-6, @"An empty rectangle should change nothing");
                AssertEx.AreEqual(afterFlat.Top, afterEmpty.Top, 1e-6, @"An empty rectangle should change nothing");
                AssertEx.AreEqual(afterFlat.Bottom, afterEmpty.Bottom, 1e-6, @"An empty rectangle should change nothing");
                AssertEx.IsTrue(afterEmpty.Left < afterEmpty.Right && afterEmpty.Bottom < afterEmpty.Top,
                    @"No zoom should ever leave an axis with Min == Max");

                // A coordinate that is not a real number is rejected: an axis given one draws nothing.
                AssertEx.ThrowsException<ArgumentException>(() => server.ZoomGraphTo(graphId,
                    new SkylineTool.Rectangle { Left = double.NaN, Top = 1, Right = 2, Bottom = 0 }));

                // Back to the full range before clicking, so every bar is inside the chart rect and the
                // gesture can reach the one this picks.
                server.ZoomGraphTo(graphId, zoom);
                WaitForGraphs();

                // ClickGraph: a click on a replicate's bar must SELECT that replicate, which is the whole
                // point of the verb - asserting only that the call completed would pass just as happily on
                // a gesture that landed nowhere at all.
                //
                // Two different bars are clicked and the selections compared, rather than one bar checked
                // against an index worked out here. Which replicate a given bar stands for is the graph's
                // business (replicates can be grouped, and the pane carries decoration curves and an "All"
                // bar besides), and reproducing that mapping in this test would be asserting the connector
                // against a copy of the code it is driving. That two different bars select two different
                // replicates cannot happen unless the gesture reached the real handlers.
                var bars = new List<KeyValuePair<double, double>>();
                RunUI(() =>
                {
                    var pane = (SummaryReplicateGraphPane) SkylineWindow.GraphPeakArea.GraphControl
                        .MasterPane.PaneList[0];
                    // The curve carrying a point per replicate bar. CurveList[0] is NOT it - the pane also
                    // holds one-point decoration curves - so the longest one is taken instead of an index
                    // that happens to work today.
                    var points = pane.CurveList.OrderByDescending(c => c.Points.Count).First().Points;
                    bars.AddRange(Enumerable.Range(0, points.Count)
                        .Where(i => !points[i].IsInvalid && points[i].Y > 0)
                        // The X axis is AxisType.Text, an ORDINAL scale: bar i stands at data x = i + 1 and
                        // the x stored on the point is never plotted. Reading points[i].X instead lands the
                        // click off the chart entirely, where it selects nothing at all. The y is the bar's
                        // TOP, because that is where its data point sits and the graph matches a click to
                        // the nearest POINT - halfway up a tall bar is nowhere near one.
                        .Select(i => new KeyValuePair<double, double>(i + 1, points[i].Y))
                        // The tallest bars, which are the ones with the most room to be clicked in.
                        .OrderByDescending(bar => bar.Value)
                        .Take(2));
                });
                AssertEx.AreEqual(2, bars.Count, @"Need two bars with height to click.");

                var selections = new List<int>();
                foreach (var bar in bars)
                {
                    var clickResult = server.ClickGraph(graphId, new SkylineTool.Rectangle
                        { Left = bar.Key, Top = bar.Value, Right = bar.Key, Bottom = bar.Value });
                    Assert.IsNotNull(clickResult);
                    AssertEx.IsTrue(clickResult.Completed, @"ClickGraph should complete: " + clickResult.Message);
                    WaitForGraphs();
                    RunUI(() => selections.Add(SkylineWindow.SelectedResultsIndex));
                }
                AssertEx.AreNotEqual(selections[0], selections[1], string.Format(
                    @"Clicking the bars at x={0} and x={1} selected the same replicate ({2}), so neither click reached the graph.",
                    bars[0].Key, bars[1].Key, selections[0]));

                // Error: the geometry verbs reject a non-graph / missing form like the others.
                AssertEx.ThrowsException<ArgumentException>(() =>
                    server.GetGraphZoom(@"NonexistentGraph:NoTitle"));

                // A rectangle that is not four numbers must come back as the instruction saying so. Anything
                // an LLM gets wrong here - too few coordinates, a word where a number goes, a JSON null --
                // has to end at that message, not as a raw FormatException from inside a conversion.
                var graphPath = new UiElementPath(
                    server.GetControls(graphId).First().Path.Parent, null, null, @"ZedGraphControl");
                foreach (var bad in new object[]
                         {
                             new object[] { 1.0, 2.0, 3.0 },              // too few
                             new object[] { 1.0, 2.0, 3.0, 4.0, 5.0 },    // too many
                             new object[] { 1.0, @"two", 3.0, 4.0 },      // not a number
                             new object[] { 1.0, null, 3.0, 4.0 },        // a JSON null, which converts to 0
                             @"[1, 2, 3]",                                // the string form, too few
                             @"[1, two, 3, 4]"                            // the string form, not a number
                         })
                {
                    // The message matters as much as the throw: it is what tells the caller what shape to
                    // send instead, and it is what a raw conversion failure would have replaced.
                    AssertEx.ThrowsException<ArgumentException>(
                        () => server.PerformAction(graphPath, @"zoom_graph_to", bad),
                        new LlmInstruction(
                            @"This action needs a four-element [left, top, right, bottom] array of graph data coordinates. The gesture goes down at left/top and up at right/bottom, so equal corners are a single click.").ToString());
                }
            }
            finally
            {
                RunUI(() => SkylineWindow.ShowGraphPeakArea(false));
                WaitForGraphs();
            }
        }

        /// <summary>
        /// Exercises the keyboard verbs. SendText must put characters into a control that never had the
        /// focus - the claim the verb is named for. SendKeyStroke rests entirely on
        /// <see cref="ControlElement.ParseKeyStroke"/>: once a key stroke is parsed, delivering it is a single
        /// call, so the parsing is what is worth pinning - every spelling the tool descriptions promise a
        /// caller can use, and every shape they must be told is wrong.
        /// </summary>
        private void TestKeyboardVerbs(JsonToolServer server)
        {
            AssertEx.AreEqual(Keys.Down, ControlElement.ParseKeyStroke(@"Down"));
            AssertEx.AreEqual(Keys.Return, ControlElement.ParseKeyStroke(@"Enter"));
            AssertEx.AreEqual(Keys.Control | Keys.V, ControlElement.ParseKeyStroke(@"Ctrl+V"));
            AssertEx.AreEqual(Keys.Control | Keys.Shift | Keys.Home,
                ControlElement.ParseKeyStroke(@"Ctrl+Shift+Home"));
            AssertEx.AreEqual(ControlElement.ParseKeyStroke(@"Ctrl+Shift+Home"),
                ControlElement.ParseKeyStroke(@"Shift + Ctrl + Home"));

            // A digit names the DIGIT KEY. Enum.TryParse would read it as the enum's underlying VALUE, so
            // "1" would come back as Keys.LButton, a mouse button.
            AssertEx.AreEqual(Keys.D1, ControlElement.ParseKeyStroke(@"1"));
            AssertEx.AreEqual(Keys.D0, ControlElement.ParseKeyStroke(@"0"));
            AssertEx.AreEqual(Keys.Control | Keys.D9, ControlElement.ParseKeyStroke(@"Ctrl+9"));
            AssertEx.ThrowsException<ArgumentException>(() => ControlElement.ParseKeyStroke(@"65"));
            AssertEx.ThrowsException<ArgumentException>(() => ControlElement.ParseKeyStroke(@"-65536"));
            // Nor does a comma-separated list, which Enum.TryParse reads as the bitwise OR of its members:
            // "Down,Enter" is 40|13 = 45, which is Keys.Insert and passes every other check.
            AssertEx.ThrowsException<ArgumentException>(() => ControlElement.ParseKeyStroke(@"Down,Enter"));
            AssertEx.ThrowsException<ArgumentException>(() => ControlElement.ParseKeyStroke(@"Up,Down"));

            AssertEx.ThrowsException<ArgumentException>(() => ControlElement.ParseKeyStroke(null));
            AssertEx.ThrowsException<ArgumentException>(() => ControlElement.ParseKeyStroke(@"Ctrl+Shift"));
            AssertEx.ThrowsException<ArgumentException>(() => ControlElement.ParseKeyStroke(@"Ctrl+A+B"));
            AssertEx.ThrowsException<ArgumentException>(() => ControlElement.ParseKeyStroke(@"Wingding"));

            var peptideSettings = ShowDialog<PeptideSettingsUI>(SkylineWindow.ShowPeptideSettingsUI);
            try
            {
                RunUI(() => peptideSettings.SelectedTab = PeptideSettingsUI.TABS.Filter);
                string settingsId = server.GetOpenForms().First(f => f.Type == nameof(PeptideSettingsUI)).Id;
                // The box is addressed by the LABEL beside it, the only thing the verbs match a control on.
                // label3 sits immediately before the box in tab order, which is what makes it the box's
                // label. Its text is read off the live control, so this holds in every language.
                string excludeLabel = null;
                RunUI(() => excludeLabel = peptideSettings.Controls.Find(@"label3", true).First().Text);

                // Empty first, so what the box holds afterwards is what was typed. Nothing here gives the
                // control the focus, which is the claim send_text is named for.
                server.SetFormValue(settingsId, excludeLabel, string.Empty);
                var sent = server.SendText(settingsId, excludeLabel, @"25");
                AssertEx.IsTrue(sent.Completed, @"send_text should complete: " + sent.Message);
                AssertEx.AreEqual(@"25", server.GetFormValue(settingsId, excludeLabel),
                    @"send_text did not deliver its characters to the text box.");

                // A key that cannot be read reaches the caller as an error rather than being sent as some
                // other key. Named by label, so that what throws is the key, not a missing control.
                AssertEx.ThrowsException<ArgumentException>(() =>
                    server.SendKeyStroke(settingsId, excludeLabel, @"Wingding"));
                AssertEx.ThrowsException<ArgumentException>(() =>
                    server.SendKeyStroke(settingsId, excludeLabel, @"65"));

                // A TYPE names a control only when it picks one. This tab has three text boxes, so "TextBox"
                // says nothing about which and must be refused.
                AssertEx.ThrowsException<ArgumentException>(() =>
                    server.SendText(settingsId, nameof(TextBox), @"25"));

                // Nothing to type is an error, not a no-op reported as success: a value that is not a string
                // arrives as its own text, so only a genuinely absent one lands here.
                var excludePath = server.GetControls(settingsId).First(c => c.Name == @"textExcludeAAs").Path;
                AssertEx.ThrowsException<ArgumentException>(() =>
                    server.PerformAction(excludePath, @"send_text", null));

                // A value of the wrong kind is an error naming what the action takes, where it used to become
                // a null string and leave the action doing nothing.
                AssertEx.ThrowsException<ArgumentException>(() =>
                    server.PerformAction(excludePath, @"send_text", 25));

                // A control that discards WM_CHAR says so rather than reporting that it typed.
                var okPath = server.GetControls(settingsId).First(c => c.Name == @"btnOk").Path;
                AssertEx.ThrowsException<ArgumentException>(() =>
                    server.PerformAction(okPath, @"send_text", @"nope"));
            }
            finally
            {
                OkDialog(peptideSettings, () => peptideSettings.DialogResult = DialogResult.Cancel);
            }
        }

        private const string TUTORIAL_NAME = @"MethodEdit";
        private const string TUTORIAL_EN = @"en";

        private void TestTutorialFetch(JsonToolServer server)
        {
            // Read real tutorial HTML from the repo (same content GitHub would serve)
            string tutorialsDir = TestContext.GetProjectDirectory(@"Documentation\Tutorials");
            string htmlPath = Path.Combine(tutorialsDir, TUTORIAL_NAME, TUTORIAL_EN, @"index.html");
            AssertEx.FileExists(htmlPath, @"Tutorial HTML not found: " + htmlPath);
            string realHtml = File.ReadAllText(htmlPath);

            // Serve the real HTML via HttpClientTestHelper (no network access)
            string tutorialPath = TestFilesDir.GetTestPath(@"tutorial_test.md");
            using (HttpClientTestHelper.SimulateSuccessfulDownload(realHtml))
            {
                var metadata = server.GetTutorial(TUTORIAL_NAME, TUTORIAL_EN, tutorialPath);

                // Verify metadata
                Assert.AreEqual(TUTORIAL_NAME, metadata.Tutorial);
                Assert.AreEqual(TUTORIAL_EN, metadata.Language);
                Assert.IsTrue(metadata.Toc?.Length > 0);
                Assert.IsTrue(metadata.LineCount > 10);
            }

            // Verify markdown was written and has expected structure
            AssertEx.FileExists(tutorialPath);
            string markdown = File.ReadAllText(tutorialPath);
            AssertEx.Contains(markdown, @"# ");  // Has headings
            AssertEx.Contains(markdown, @"[Screenshot:");  // Has image placeholders

            // Serve a real tutorial image from the repo
            string imageFilename = @"s-01.png";
            string repoImagePath = Path.Combine(tutorialsDir, TUTORIAL_NAME, TUTORIAL_EN, imageFilename);
            AssertEx.FileExists(repoImagePath, @"Tutorial image not found: " + repoImagePath);
            byte[] realImageData = File.ReadAllBytes(repoImagePath);

            string imagePath = TestFilesDir.GetTestPath(@"tutorial_image.png");
            using (HttpClientTestHelper.SimulateSuccessfulDownload(realImageData))
            {
                var imageMetadata = server.GetTutorialImage(TUTORIAL_NAME, imageFilename, TUTORIAL_EN, imagePath);
                Assert.IsNotNull(imageMetadata.FilePath);
                Assert.AreEqual(imageFilename, imageMetadata.Image);
            }
            AssertEx.FileExists(imagePath);
            Assert.AreEqual(realImageData.Length, new FileInfo(imagePath).Length);
        }

        private void TestTutorialFetchErrors(JsonToolServer server)
        {
            // Unknown tutorial name
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetTutorial(@"NonexistentTutorial"));

            // HTTP 404 - tutorial not found on GitHub
            string tempPath = TestFilesDir.GetTestPath(@"tutorial_404.md");
            using (HttpClientTestHelper.SimulateHttp404())
            {
                AssertEx.ThrowsException<IOException>(() =>
                    server.GetTutorial(TUTORIAL_NAME, TUTORIAL_EN, tempPath));
            }

            // Network failure
            using (HttpClientTestHelper.SimulateNoNetworkInterface())
            {
                AssertEx.ThrowsException<IOException>(() =>
                    server.GetTutorial(TUTORIAL_NAME, TUTORIAL_EN, tempPath));
            }

            // User cancellation
            using (HttpClientTestHelper.SimulateCancellation())
            {
                AssertEx.ThrowsException<IOException>(() =>
                    server.GetTutorial(TUTORIAL_NAME, TUTORIAL_EN, tempPath));
            }

            // Invalid image filename (path traversal prevention)
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetTutorialImage(TUTORIAL_NAME, @"../../../etc/passwd"));
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.GetTutorialImage(TUTORIAL_NAME, @"sub\dir\img.png"));
        }

        private void TestInsertSmallMoleculeTransitionList(JsonToolServer server)
        {
            var doc = SkylineWindow.Document;
            int groupsBefore = doc.MoleculeGroupCount;

            string csvText = GetSmallMoleculeTransitionsText();
            server.InsertSmallMoleculeTransitionList(csvText);

            var docAfter = SkylineWindow.Document;
            Assert.IsTrue(docAfter.MoleculeGroupCount > groupsBefore);
        }

        private void TestImportProperties(JsonToolServer server)
        {
            // Add an annotation definition to the document
            var annotationDef = new AnnotationDef(@"TestAnnotation",
                AnnotationDef.AnnotationTargetSet.Singleton(AnnotationDef.AnnotationTarget.protein),
                AnnotationDef.AnnotationType.text,
                null);
            RunUI(() => SkylineWindow.ModifyDocument(@"Add test annotation",
                d => d.ChangeSettings(d.Settings.ChangeAnnotationDefs(
                    defs => defs.Concat(new[] { annotationDef }).ToList()))));

            // Get protein locators
            var groups = server.GetLocations(JsonToolConstants.LEVEL_GROUP);
            Assert.IsTrue(groups.Length > 0);

            // Build CSV for ImportProperties: ElementLocator,TestAnnotation
            string firstGroupLocator = groups.First().Locator;
            string csvText = @"ElementLocator,TestAnnotation" + Environment.NewLine +
                             firstGroupLocator + @",test_value";

            server.ImportProperties(csvText);
        }

        private SrmDocument TestImportFasta(JsonToolServer server)
        {
            var docBefore = SkylineWindow.Document;

            // Select the insertion node to append at end (matching command-line behavior)
            server.SetSelectedElement(JsonUiService.INSERT_NODE_LOCATOR);

            // Import with keepEmptyProteins=true - protein has no peptides matching
            // the document filter criteria, so it will be empty
            server.ImportFasta(TEXT_FASTA, @"true");
            WaitForProteinMetadataBackgroundLoaderCompletedUI();
            var docAfterKeep = SkylineWindow.Document;
            Assert.IsTrue(docAfterKeep.MoleculeGroupCount > docBefore.MoleculeGroupCount,
                @"FASTA import should add protein groups");
            Assert.IsTrue(docAfterKeep.MoleculeGroups.Any(g => g.Name.Contains(@"ALBU_BOVIN")),
                @"Document should contain the imported ALBU_BOVIN protein");

            RunUI(() => SkylineWindow.Undo());
            Assert.AreSame(docBefore, SkylineWindow.Document);

            // Import with keepEmptyProteins=false - empty protein should be removed
            server.ImportFasta(TEXT_FASTA, @"false");
            var docAfterRemove = SkylineWindow.Document;
            Assert.IsFalse(docAfterRemove.MoleculeGroups.Any(g => g.Name.Contains(@"ALBU_BOVIN")),
                @"Empty ALBU_BOVIN protein should have been removed");
            Assert.AreSame(docBefore, SkylineWindow.Document,
                @"Document should be unchanged when all imported proteins are empty");
            return docAfterKeep;
        }

        private void TestUiMode(JsonToolServer server)
        {
            // Get current mode
            string mode = server.GetUiMode();
            Assert.AreEqual(nameof(SrmDocument.DOCUMENT_TYPE.proteomic), mode);

            // Set to mixed
            server.SetUiMode(nameof(SrmDocument.DOCUMENT_TYPE.mixed));
            Assert.AreEqual(nameof(SrmDocument.DOCUMENT_TYPE.mixed), server.GetUiMode());

            // Set to small_molecules
            server.SetUiMode(nameof(SrmDocument.DOCUMENT_TYPE.small_molecules));
            Assert.AreEqual(nameof(SrmDocument.DOCUMENT_TYPE.small_molecules), server.GetUiMode());

            // Restore to proteomic
            server.SetUiMode(nameof(SrmDocument.DOCUMENT_TYPE.proteomic));
            Assert.AreEqual(nameof(SrmDocument.DOCUMENT_TYPE.proteomic), server.GetUiMode());

            // Error: invalid mode
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.SetUiMode(@"invalid_mode"));

            // Error: none is not valid
            AssertEx.ThrowsException<ArgumentException>(() =>
                server.SetUiMode(nameof(SrmDocument.DOCUMENT_TYPE.none)));
        }

        private void TestUndoRedo(JsonToolServer server)
        {
            // Capture original document state
            var docOriginal = SkylineWindow.Document;
            int originalExcludeNTermAAs = docOriginal.Settings.PeptideSettings.Filter.ExcludeNTermAAs;

            // Make a change to create an undo entry.
            // Use store=false to avoid modifying the saved settings list.
            RunUI(() => SkylineWindow.ChangeSettings(
                SkylineWindow.DocumentUI.Settings.ChangePeptideFilter(
                    f => f.ChangeExcludeNTermAAs(7)), false));
            var docModified = SkylineWindow.Document;
            Assert.AreNotSame(docOriginal, docModified);
            Assert.AreEqual(7, docModified.Settings.PeptideSettings.Filter.ExcludeNTermAAs);

            // GetUndoRedo should show exactly one undo entry and no redo entries
            var undoMgr = SkylineWindow.GetUndoManager();
            Assert.AreEqual(1, undoMgr.UndoCount);
            Assert.AreEqual(0, undoMgr.RedoCount);
            var info = server.GetUndoRedo();
            Assert.AreEqual(1, info.Length);
            Assert.AreEqual(-1, info[0].Index);
            Assert.IsFalse(string.IsNullOrEmpty(info[0].Description));

            // Undo the change - document should revert to original
            server.SetUndoRedoPosition(-1);
            Assert.AreSame(docOriginal, SkylineWindow.Document);
            Assert.AreEqual(originalExcludeNTermAAs,
                SkylineWindow.Document.Settings.PeptideSettings.Filter.ExcludeNTermAAs);

            // Stack should now have one redo entry and no undo entries
            Assert.AreEqual(0, undoMgr.UndoCount);
            Assert.AreEqual(1, undoMgr.RedoCount);
            var infoAfterUndo = server.GetUndoRedo();
            Assert.AreEqual(1, infoAfterUndo.Length);
            Assert.AreEqual(1, infoAfterUndo[0].Index);

            // Redo - document should return to modified state
            server.SetUndoRedoPosition(1);
            Assert.AreSame(docModified, SkylineWindow.Document);
            Assert.AreEqual(7, SkylineWindow.Document.Settings.PeptideSettings.Filter.ExcludeNTermAAs);

            // Stack should be back to one undo entry
            Assert.AreEqual(1, undoMgr.UndoCount);
            Assert.AreEqual(0, undoMgr.RedoCount);
            var infoAfterRedo = server.GetUndoRedo();
            Assert.AreEqual(1, infoAfterRedo.Length);
            Assert.AreEqual(-1, infoAfterRedo[0].Index);

            // Error: out of range undo
            AssertEx.ThrowsException<ArgumentOutOfRangeException>(() =>
                server.SetUndoRedoPosition(-100));

            // Error: out of range redo (no redo available)
            AssertEx.ThrowsException<ArgumentOutOfRangeException>(() =>
                server.SetUndoRedoPosition(1));

            // index 0 = no-op, document should not change
            server.SetUndoRedoPosition(0);
            Assert.AreSame(docModified, SkylineWindow.Document);

            // Undo to restore original state for subsequent tests
            server.SetUndoRedoPosition(-1);
            Assert.AreSame(docOriginal, SkylineWindow.Document);
        }

        private void TestRunCommand(JsonToolServer server, SrmDocument docAfterKeep)
        {
            // --version output should contain both parts of the version string
            string versionResult = server.RunCommandSilent(CommandArgs.ARG_VERSION);
            // GetVersion returns "26.1.1.061-6c3244bc0a", --version shows "26.1.1.061 (6c3244bc0a)"
            AssertEx.Contains(versionResult, server.GetVersion().Split('-'));

            AssertEx.Contains(server.RunCommandSilent(),
                SkylineResources.CommandLine_ReportNothingWasDone_The_command_did_not_specify_anything_to_do_);

            // Read operation: export a report via CLI (non-silent, writes to Immediate Window)
            string reportPath = TestFilesDir.GetTestPath(@"run_command_report.csv");
            var reportArgs = new[]
            {
                CommandArgs.ARG_REPORT_NAME + REPORT_AREAS,
                CommandArgs.ARG_REPORT_FILE + reportPath.ToForwardSlashPath()
            };
            server.RunCommand(reportArgs);
            AssertEx.FileExists(reportPath);
            Assert.IsTrue(new FileInfo(reportPath).Length > 0);
            // Verify Immediate Window contains the command header and report output
            string iwAfterReport = GetImmediateWindowText();
            AssertEx.Contains(iwAfterReport, TextUtil.SpaceSeparate(reportArgs));
            // Resource: "Exporting report {0}..." and "Report {0} exported successfully to {1}."
            AssertEx.Contains(iwAfterReport,
                string.Format(SkylineResources.CommandLine_ExportLiveReport_Exporting_report__0____, REPORT_AREAS));
            AssertEx.Contains(iwAfterReport,
                string.Format(SkylineResources.CommandLine_ExportLiveReport_Report__0__exported_successfully_to__1__,
                    REPORT_AREAS, reportPath));

            // Write operation: refine to remove proteins with fewer than 100 peptides
            var docBeforeRefine = SkylineWindow.Document;
            var refineArgs = new[] { CommandArgs.ARG_REFINE_MIN_PEPTIDES + @"100" };
            server.RunCommand(refineArgs);
            Assert.AreEqual(0, SkylineWindow.Document.MoleculeGroupCount,
                @"Refine with min-peptides=100 should remove all proteins");
            string iwAfterRefine = GetImmediateWindowText();
            AssertEx.Contains(iwAfterRefine, TextUtil.SpaceSeparate(refineArgs));
            // Resource: "Refining document..."
            AssertEx.Contains(iwAfterRefine,
                Resources.CommandLine_RefineDocument_Refining_document___);

            // Undo and verify exact document identity is restored
            RunUI(() => SkylineWindow.Undo());
            Assert.AreSame(docBeforeRefine, SkylineWindow.Document);

            // Write operation: import FASTA via CLI
            string fastaPath = TestFilesDir.GetTestPath(@"import_test.fasta");
            File.WriteAllText(fastaPath, TEXT_FASTA);
            var docBeforeFasta = SkylineWindow.Document;
            var fastaArgs = new[]
            {
                CommandArgs.ARG_IMPORT_FASTA + fastaPath.ToForwardSlashPath(),
                CommandArgs.ARG_KEEP_EMPTY_PROTEINS.ArgumentText
            };
            server.RunCommand(fastaArgs);
            WaitForProteinMetadataBackgroundLoaderCompletedUI();
            var docAfterFasta = SkylineWindow.Document;
            Assert.IsTrue(docAfterFasta.MoleculeGroupCount > docBeforeFasta.MoleculeGroupCount,
                @"FASTA import should add protein groups");
            Assert.IsTrue(docAfterFasta.MoleculeGroups.Any(g => g.Name.Contains(@"ALBU_BOVIN")),
                @"Document should contain the imported ALBU_BOVIN protein");
            AssertEx.DocumentCloned(docAfterKeep, docAfterFasta);
            string iwAfterFasta = GetImmediateWindowText();
            AssertEx.Contains(iwAfterFasta, TextUtil.SpaceSeparate(fastaArgs));
            // Resource: "Importing FASTA file {0}..."
            AssertEx.Contains(iwAfterFasta,
                string.Format(Resources.CommandLine_ImportFasta_Importing_FASTA_file__0____,
                    Path.GetFileName(fastaPath)));

            // Undo and verify exact document identity is restored
            RunUI(() => SkylineWindow.Undo());
            Assert.AreSame(docBeforeFasta, SkylineWindow.Document);
        }

        /// <summary>
        /// Test document-level operations (--open, --new, --save, --save-as) through
        /// RunCommand, verifying DocumentFilePath updates, dirty state, and round-trip.
        /// </summary>
        private void TestDocumentOperations(JsonToolServer server)
        {
            string originalPath = SkylineWindow.DocumentFilePath;
            int originalGroups = SkylineWindow.Document.MoleculeGroupCount;

            // Save original document so on-disk state matches in-memory state
            // (prior tests may have modified the document without saving)
            server.RunCommand(CommandArgs.ARG_SAVE);

            // --new: create empty document at a temp path
            string newPath = TestFilesDir.GetTestPath(@"doc_ops_new.sky");
            string newResult = server.RunCommand(CommandArgs.ARG_NEW + newPath);
            AssertEx.Contains(newResult, Path.GetFileName(newPath));
            AssertEx.AreEqual(newPath, SkylineWindow.DocumentFilePath);
            AssertEx.AreEqual(0, SkylineWindow.Document.MoleculeGroupCount);

            // Import a FASTA to make the document non-trivial and dirty
            server.SetSelectedElement(JsonUiService.INSERT_NODE_LOCATOR);
            server.ImportFasta(TEXT_FASTA, @"true");
            WaitForProteinMetadataBackgroundLoaderCompletedUI();
            Assert.IsTrue(SkylineWindow.Document.MoleculeGroupCount > 0);
            Assert.IsTrue(SkylineWindow.Dirty);

            // Dirty document protection: --new and --in should fail without --discard-changes
            var docDirty = SkylineWindow.Document;
            string pathDirty = SkylineWindow.DocumentFilePath;

            string dirtyNewResult = server.RunCommand(CommandArgs.ARG_NEW + newPath);
            AssertEx.Contains(dirtyNewResult,
                SkylineResources.CommandLine_RunInner_Error__The_document_has_unsaved_changes__Use___save____out__or___discard_changes_before___new_or___in_);
            AssertDocumentUnchanged(docDirty, pathDirty);

            string dirtyOpenResult = server.RunCommand(CommandArgs.ARG_IN + originalPath);
            AssertEx.Contains(dirtyOpenResult,
                SkylineResources.CommandLine_RunInner_Error__The_document_has_unsaved_changes__Use___save____out__or___discard_changes_before___new_or___in_);
            AssertDocumentUnchanged(docDirty, pathDirty);

            // --new with --discard-changes should succeed on a dirty document
            string discardPath = TestFilesDir.GetTestPath(@"doc_ops_discard.sky");
            string discardResult = server.RunCommand(
                CommandArgs.ARG_NEW + discardPath, CommandArgs.ARG_DISCARD_CHANGES);
            AssertEx.Contains(discardResult, Path.GetFileName(discardPath));
            AssertEx.AreEqual(0, SkylineWindow.Document.MoleculeGroupCount);

            // Re-open the document with data for subsequent tests
            server.RunCommand(CommandArgs.ARG_OPEN + newPath);
            // Re-import to make it dirty again for the --save test
            server.SetSelectedElement(JsonUiService.INSERT_NODE_LOCATOR);
            server.ImportFasta(TEXT_FASTA, @"true");
            WaitForProteinMetadataBackgroundLoaderCompletedUI();
            Assert.IsTrue(SkylineWindow.Dirty);

            // --save: save the modified document, verify clean state
            string saveResult = server.RunCommand(CommandArgs.ARG_SAVE);
            AssertEx.Contains(saveResult, Path.GetFileName(newPath));
            AssertEx.AreEqual(newPath, SkylineWindow.DocumentFilePath);
            Assert.IsFalse(SkylineWindow.Dirty);
            int savedGroups = SkylineWindow.Document.MoleculeGroupCount;

            // --save-as (synonym for --out): save to a different path
            string saveAsPath = TestFilesDir.GetTestPath(@"doc_ops_saveas.sky");
            string saveAsResult = server.RunCommand(CommandArgs.ARG_SAVE_AS + saveAsPath);
            AssertEx.Contains(saveAsResult, Path.GetFileName(saveAsPath));
            AssertEx.AreEqual(saveAsPath, SkylineWindow.DocumentFilePath);
            Assert.IsFalse(SkylineWindow.Dirty);
            AssertEx.FileExists(saveAsPath);

            // --open (synonym for --in): re-open the first saved file, verify round-trip
            string openResult = server.RunCommand(CommandArgs.ARG_OPEN + newPath);
            AssertEx.Contains(openResult, Path.GetFileName(newPath));
            AssertEx.AreEqual(newPath, SkylineWindow.DocumentFilePath);
            AssertEx.AreEqual(savedGroups, SkylineWindow.Document.MoleculeGroupCount);
            Assert.IsTrue(SkylineWindow.Document.MoleculeGroups.Any(
                g => g.Name.Contains(@"ALBU_BOVIN")));

            // --in: re-open the original document from disk
            string inResult = server.RunCommand(CommandArgs.ARG_IN + originalPath);
            AssertEx.Contains(inResult, Path.GetFileName(originalPath));
            AssertEx.AreEqual(originalPath, SkylineWindow.DocumentFilePath);
            AssertEx.AreEqual(originalGroups, SkylineWindow.Document.MoleculeGroupCount);

            // Combined: --open + --refine + --out
            string combinedPath = TestFilesDir.GetTestPath(@"doc_ops_combined.sky");
            string combinedResult = server.RunCommand(
                CommandArgs.ARG_OPEN + newPath,
                CommandArgs.ARG_REFINE_MIN_PEPTIDES + @"100",
                CommandArgs.ARG_OUT + combinedPath);
            AssertEx.AreEqual(combinedPath, SkylineWindow.DocumentFilePath, combinedResult);
            AssertEx.AreEqual(0, SkylineWindow.Document.MoleculeGroupCount);
            AssertEx.FileExists(combinedPath);
            Assert.IsFalse(SkylineWindow.Dirty);

            // --in with .sky.zip: regression check that the MCP path dispatches
            // through OpenSharedFile (extract first) rather than feeding the
            // zip's raw bytes to the XML parser.
            string sharedZipPath = TestFilesDir.GetTestPath(@"doc_ops_shared.sky.zip");
            server.RunCommand(
                CommandArgs.ARG_OPEN + newPath,
                CommandArgs.ARG_SHARE_ZIP + sharedZipPath);
            AssertEx.FileExists(sharedZipPath);
            int sharedGroups = SkylineWindow.Document.MoleculeGroupCount;

            string sharedOpenResult = server.RunCommand(CommandArgs.ARG_IN + sharedZipPath);
            AssertEx.Contains(sharedOpenResult, Path.GetFileName(sharedZipPath));
            Assert.IsTrue(SkylineWindow.DocumentFilePath.EndsWith(SrmDocument.EXT),
                @"Expected extracted .sky path after opening .sky.zip, got " + SkylineWindow.DocumentFilePath);
            AssertEx.AreEqual(sharedGroups, SkylineWindow.Document.MoleculeGroupCount);

            VerifyBatchCommandsUndoRecords(server, newPath);
            VerifyDocumentChangedDuringCommand();
            VerifyOpenWithUnreadableLibrary(server, newPath);
            VerifyCommandWaitsForDocument(server);
            VerifyOpenWithUnreadableDataFile(server);

            // --new to leave a clean state for subsequent tests
            string tempPath = TestFilesDir.GetTestPath(@"doc_ops_temp.sky");
            server.RunCommand(CommandArgs.ARG_NEW + tempPath, CommandArgs.ARG_OVERWRITE);
        }

        /// <summary>
        /// Each undo record names the commands whose changes it contains, which are the ones since the previous record.
        /// </summary>
        private void VerifyBatchCommandsUndoRecords(JsonToolServer server, string documentPath)
        {
            string settingsArg = CommandArgs.ARG_PEPTIDE_MAX_MISSED_CLEAVAGES + @"3";
            string refineArg = CommandArgs.ARG_REFINE_MIN_PEPTIDES + @"100";
            string outArg = CommandArgs.ARG_OUT + TestFilesDir.GetTestPath(@"doc_ops_batch.sky");
            string settingsArg2 = CommandArgs.ARG_PEPTIDE_MAX_MISSED_CLEAVAGES + @"1";
            string batchPath = TestFilesDir.GetTestPath(@"doc_ops_batch.txt");
            File.WriteAllLines(batchPath, new[] { settingsArg, string.Empty, refineArg, outArg.Quote(), settingsArg2 });

            server.RunCommand(CommandArgs.ARG_OPEN + documentPath, CommandArgs.ARG_DISCARD_CHANGES.ArgumentText);
            string output = server.RunCommand(CommandArgs.ARG_BATCH + batchPath);
            AssertEx.DoesNotContain(output,
                SkylineResources.CommandLine_ReportNothingWasDone_The_command_did_not_specify_anything_to_do_);
            List<string> undoDescriptions = null;
            RunUI(() => undoDescriptions = SkylineWindow.GetUndoManager().UndoDescriptions.ToList());
            CollectionAssert.AreEqual(new[]
            {
                string.Format(AuditLogStrings.ran_command_line, settingsArg2),
                string.Format(AuditLogStrings.ran_command_line, CommandLine.JoinArgs(new[] { settingsArg, refineArg, outArg }))
            }, undoDescriptions, TextUtil.LineSeparate(undoDescriptions.Append(output)));

            const string password = @"secret";
            var commandArgs = new CommandArgs(new CommandStatusWriter(new StringWriter()), true);
            commandArgs.ParseArgs(new[] { CommandArgs.ARG_PANORAMA_PASSWORD + password });
            Assert.IsFalse(commandArgs.ArgumentsForLog.Single().Contains(password));
            server.RunCommand(CommandArgs.ARG_PANORAMA_PASSWORD + password);
            Assert.IsFalse(GetImmediateWindowText().Contains(password));
        }

        /// <summary>
        /// A document whose library cannot be read never becomes loaded. The message about the error ends the call which
        /// ran the command, and the user can end the command itself.
        /// </summary>
        private void VerifyOpenWithUnreadableLibrary(JsonToolServer server, string readableDocumentPath)
        {
            const string libraryName = @"doc_ops_unreadable";
            string libraryPath = TestFilesDir.GetTestPath(libraryName + BiblioSpecLiteSpec.EXT);
            File.WriteAllText(libraryPath, @"This is not a library");
            string documentPath = TestFilesDir.GetTestPath(libraryName + SrmDocument.EXT);
            var document = new SrmDocument(SrmSettingsList.GetDefault().ChangePeptideLibraries(libraries =>
                libraries.ChangeLibrarySpecs(new LibrarySpec[] { new BiblioSpecLiteSpec(libraryName, libraryPath) })));
            document.SerializeToFile(documentPath, documentPath, SkylineVersion.CURRENT, null);

            RunCommandWithLoadError(server, CommandArgs.ARG_IN + documentPath, CommandArgs.ARG_DISCARD_CHANGES.ArgumentText);

            // What a batch file changed in the previous document does not end up in the one which failed to load
            server.RunCommand(CommandArgs.ARG_OPEN + readableDocumentPath, CommandArgs.ARG_DISCARD_CHANGES.ArgumentText);
            string batchPath = TestFilesDir.GetTestPath(libraryName + @".txt");
            File.WriteAllLines(batchPath, new[]
            {
                CommandArgs.ARG_PEPTIDE_MAX_MISSED_CLEAVAGES + @"3",
                (CommandArgs.ARG_IN + documentPath).Quote()
            });
            RunCommandWithLoadError(server, CommandArgs.ARG_BATCH + batchPath);
            Assert.AreEqual(documentPath, SkylineWindow.DocumentFilePath);
            Assert.AreEqual(document.Settings.PeptideSettings.DigestSettings.MaxMissedCleavages,
                SkylineWindow.Document.Settings.PeptideSettings.DigestSettings.MaxMissedCleavages);
            Assert.IsTrue(SkylineWindow.Document.Settings.HasLibraries);
        }

        private void RunCommandWithLoadError(JsonToolServer server, params string[] args)
        {
            AssertEx.ThrowsException<InvalidOperationException>(() => server.RunCommand(args));
            var messageDlg = FindOpenForm<MessageDlg>();
            Assert.IsNotNull(messageDlg);
            OkDialog(messageDlg, messageDlg.OkDialog);
            // The command goes on waiting if the message was shown before the wait began
            WaitForConditionUI(() =>
            {
                var longWaitDlg = FindOpenForm<LongWaitDlg>();
                longWaitDlg?.CancelButton.PerformClick();
                return longWaitDlg == null;
            });
            RunUI(() => Assert.IsFalse(SkylineWindow.Document.IsLoaded));
        }

        /// <summary>
        /// A command on a document which is not loaded waits for it, until the user cancels or the document is loaded.
        /// </summary>
        private void VerifyCommandWaitsForDocument(JsonToolServer server)
        {
            const int missedCleavages = 3;
            string settingsArg = CommandArgs.ARG_PEPTIDE_MAX_MISSED_CLEAVAGES + missedCleavages.ToString();
            var unloadedDocument = SkylineWindow.Document;
            Assert.IsFalse(unloadedDocument.IsLoaded);

            string canceledOutput = RunCommandWhileNotLoaded(server, settingsArg, dlg => dlg.CancelButton.PerformClick());
            Assert.AreSame(unloadedDocument, SkylineWindow.Document);

            string output = RunCommandWhileNotLoaded(server, settingsArg, dlg =>
                Assert.IsTrue(SkylineWindow.SetDocument(unloadedDocument.ChangeSettings(
                    unloadedDocument.Settings.ChangePeptideLibraries(libraries =>
                        libraries.ChangeLibrarySpecs(Array.Empty<LibrarySpec>()))), unloadedDocument)));
            Assert.AreEqual(missedCleavages,
                SkylineWindow.Document.Settings.PeptideSettings.DigestSettings.MaxMissedCleavages);
            Assert.IsFalse(SkylineWindow.Document.Settings.HasLibraries);
            // The output of a command which was canceled says so
            Assert.AreNotEqual(output, canceledOutput);
        }

        private string RunCommandWhileNotLoaded(JsonToolServer server, string arg, Action<LongWaitDlg> endWait)
        {
            string output = null;
            Exception error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    output = server.RunCommand(arg);
                }
                catch (Exception exception)
                {
                    error = exception;
                }
            });
            thread.Start();
            var longWaitDlg = WaitForOpenForm<LongWaitDlg>();
            WaitForConditionUI(() => Equals(longWaitDlg.Message,
                MenusResources.RefineMenu_ShowReintegrateDialog_Waiting_for_document_to_finish_loading));
            RunUI(() => endWait(longWaitDlg));
            Assert.IsTrue(thread.Join(WAIT_TIME));
            Assert.IsNull(error, error?.ToString());
            return output;
        }

        /// <summary>
        /// What a background loader changes while a command runs does not matter, but what the user changes does.
        /// </summary>
        private void VerifyDocumentChangedDuringCommand()
        {
            WaitForDocumentLoaded();
            const int missedCleavages = 4;
            ToolServiceCommandLine RunMissedCleavages()
            {
                ToolServiceCommandLine commandLine = null;
                RunUI(() => commandLine = new ToolServiceCommandLine(SkylineWindow,
                    new CommandStatusWriter(new StringWriter()), CancellationToken.None));
                Assert.AreEqual(0, commandLine.Run(new[] { CommandArgs.ARG_PEPTIDE_MAX_MISSED_CLEAVAGES + missedCleavages.ToString() }));
                Assert.IsTrue(commandLine.IsDocumentModified);
                return commandLine;
            }

            var document = SkylineWindow.Document;
            using (var commandLine = RunMissedCleavages())
            {
                RunUI(() => SkylineWindow.ModifyDocument(@"Changed by the user", doc => doc.ChangeSettings(
                    doc.Settings.ChangeTransitionFilter(filter => filter.ChangePeptideProductCharges(new[] { Adduct.SINGLY_PROTONATED, Adduct.DOUBLY_PROTONATED })))));
                var changedDocument = SkylineWindow.Document;
                Assert.AreNotSame(document, changedDocument);
                RunUI(() => AssertEx.ThrowsException<InvalidOperationException>(() => commandLine.UpdateSkylineWindowDocument(null)));
                Assert.AreSame(changedDocument, SkylineWindow.Document);
            }

            using (var commandLine = RunMissedCleavages())
            {
                document = SkylineWindow.Document;
                // As a loader does, without counting it as a change by the user
                Assert.IsTrue(SkylineWindow.SetDocument(document.ChangeSettings(document.Settings.ChangePeptideIntegration(
                    integration => integration.ChangeAutoTrain(PeptideIntegration.AutoTrainType.default_model))), document));
                RunUI(() => commandLine.UpdateSkylineWindowDocument(null));
                Assert.AreEqual(missedCleavages,
                    SkylineWindow.Document.Settings.PeptideSettings.DigestSettings.MaxMissedCleavages);
            }
        }

        /// <summary>
        /// A document whose chromatograms cannot be imported is loaded once the import has failed. The progress
        /// window stays open with the error, for the user to retry from.
        /// </summary>
        private void VerifyOpenWithUnreadableDataFile(JsonToolServer server)
        {
            const string documentName = @"doc_ops_bad_data";
            string dataFilePath = TestFilesDir.GetTestPath(documentName + @".mzML");
            File.WriteAllText(dataFilePath, @"This is not a data file");
            string documentPath = TestFilesDir.GetTestPath(documentName + SrmDocument.EXT);
            var document = new SrmDocument(SrmSettingsList.GetDefault()).ChangeMeasuredResults(
                new MeasuredResults(new[] { new ChromatogramSet(documentName, new[] { new MsDataFilePath(dataFilePath) }) }));
            document.SerializeToFile(documentPath, documentPath, SkylineVersion.CURRENT, null);

            server.RunCommand(CommandArgs.ARG_IN + documentPath, CommandArgs.ARG_DISCARD_CHANGES);
            RunUI(() =>
            {
                Assert.AreEqual(documentPath, SkylineWindow.DocumentFilePath);
                Assert.IsTrue(SkylineWindow.Document.IsLoaded);
                Assert.IsTrue(SkylineWindow.ImportingResultsWindow.HasErrors);
                SkylineWindow.DestroyAllChromatogramsGraph();
            });
        }

        /// <summary>
        /// Verifies that a failed RunCommand left the document, dirty state,
        /// and file path completely unchanged.
        /// </summary>
        private static void AssertDocumentUnchanged(SrmDocument expectedDoc, string expectedPath)
        {
            Assert.AreSame(expectedDoc, SkylineWindow.Document);
            Assert.IsTrue(SkylineWindow.Dirty);
            Assert.AreEqual(expectedPath, SkylineWindow.DocumentFilePath);
        }

        /// <summary>
        /// Get the current text content of the Immediate Window.
        /// </summary>
        private string GetImmediateWindowText()
        {
            string text = null;
            RunUI(() =>
            {
                SkylineWindow.ShowImmediateWindow();
                text = SkylineWindow.ImmediateWindow.TextContent;
            });
            return text;
        }

        // Small FASTA sequence for import test
        private const string TEXT_FASTA =
            @">sp|P02769|ALBU_BOVIN Albumin - Bos taurus (Bovine)
MKWVTFISLLLLFSSAYSRGVFRRDTHKSEIAHRFKDLGEEHFKGLVLIAFSQYLQQCPF
DEHVKLVNELTEFAKTCVADESHAGCEKSLHTLFGDELCKVASLRETYGDMADCCEKQEPE
RNECFLSHKDDSPDLPKLKPDPNTLCDEFKADEKKFWGKYLYEIARRHPYFYAPELLYYA
NKYNGVFQECCQAEDKGACLLPKIETMREKVLASSARQRLRCASIQKFGERALKAWSVAR
";

        private static string GetSmallMoleculeTransitionsText()
        {
            var header = string.Join(@",", new[]
            {
                SmallMoleculeTransitionListColumnHeaders.moleculeGroup,
                SmallMoleculeTransitionListColumnHeaders.namePrecursor,
                SmallMoleculeTransitionListColumnHeaders.nameProduct,
                SmallMoleculeTransitionListColumnHeaders.labelType,
                SmallMoleculeTransitionListColumnHeaders.formulaPrecursor,
                SmallMoleculeTransitionListColumnHeaders.formulaProduct,
                SmallMoleculeTransitionListColumnHeaders.mzPrecursor,
                SmallMoleculeTransitionListColumnHeaders.mzProduct,
                SmallMoleculeTransitionListColumnHeaders.chargePrecursor,
                SmallMoleculeTransitionListColumnHeaders.chargeProduct,
                SmallMoleculeTransitionListColumnHeaders.rtPrecursor,
            });
            return header + "\n" +
                   "TestSmallMol,Ala,,light,,,225,44,1,1,3\n" +
                   "TestSmallMol,Arg,,light,,,310,217,1,1,19\n";
        }

        private void TestBlockedAndDisabledUIControls(JsonToolServer server)
        {
            var forms = server.GetOpenForms();
            var treeFormId = forms.First(f => f.Type == nameof(SequenceTreeForm)).Id;
            var treeForm = FormUtil.OpenForms.OfType<SequenceTreeForm>().First();
            // The Targets tree has no caption, so it is addressed through a path by its Type.
            var treeId = new UiElementPath(
                new UiElementPath(null, treeFormId, null, @"Form"), null, null, @"SequenceTree");

            // 1. Disable the form and verify that interacting with it throws
            RunUI(() => treeForm.Enabled = false);
            try
            {
                AssertEx.ThrowsException<Exception>(() =>
                    server.PerformAction(treeId, @"check_item", @"Peptides"));
                AssertEx.ThrowsException<Exception>(() =>
                    server.ClickFormButton(treeFormId, @"ok"));
            }
            finally
            {
                RunUI(() => treeForm.Enabled = true);
            }

            // 2. Disable a specific control and verify that interacting with it throws.
            var tree = treeForm.SequenceTree;
            RunUI(() => tree.Enabled = false);
            try
            {
                AssertEx.ThrowsException<Exception>(() =>
                    server.PerformAction(treeId, @"check_item", @"Peptides"));
                AssertEx.ThrowsException<Exception>(() =>
                    server.PerformAction(treeId, @"select_item", @"Peptides"));
            }
            finally
            {
                RunUI(() => tree.Enabled = true);
            }

            // 3. Disable a menu item and verify that invoking it throws
            // Found by Name, which the designer assigns in code, rather than by Text, which ApplyResources
            // localizes -- matching on English text fails every non-English run.
            var fileMenu = SkylineWindow.MainMenuStrip.Items.OfType<ToolStripMenuItem>()
                .First(i => Equals(i.Name, @"fileToolStripMenuItem"));
            var saveItem = fileMenu.DropDownItems.OfType<ToolStripMenuItem>()
                .First(i => Equals(i.Name, @"saveMenuItem"));
            bool originalEnabled = false;
            RunUI(() => {
                originalEnabled = saveItem.Enabled;
                saveItem.Enabled = false;
            });
            try
            {
                AssertEx.ThrowsException<Exception>(() =>
                    server.ClickMainMenuItem("File > Save"));
            }
            finally
            {
                RunUI(() => saveItem.Enabled = originalEnabled);
            }

            // 4. While a modal dialog is open, every other window is blocked at the Win32 level (the
            // managed Control.Enabled of those forms stays true), so verbs targeting them must throw --
            // a user could not reach them either until the dialog is handled.
            var transitionSettings = ShowDialog<TransitionSettingsUI>(SkylineWindow.ShowTransitionSettingsUI);
            try
            {
                AssertEx.ThrowsException<Exception>(() =>
                    server.ClickMainMenuItem(@"File > Save"));
                AssertEx.ThrowsException<Exception>(() =>
                    server.PerformAction(treeId, @"check_item", @"Peptides"));
            }
            finally
            {
                OkDialog(transitionSettings, () => transitionSettings.DialogResult = DialogResult.Cancel);
            }
        }
    }
}

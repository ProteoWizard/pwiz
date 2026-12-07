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
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Controls;
using pwiz.Common.DataBinding.Layout;
using pwiz.Common.SystemUtil;
using pwiz.Common.SystemUtil.PInvoke;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.ElementLocators;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
using SkylineTool;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;
using JSON_RPC = SkylineTool.JsonToolConstants.JSON_RPC;

namespace pwiz.Skyline.ToolsUI
{
    /// <summary>
    /// JSON named pipe server hosted inside the Skyline process. <see cref="JsonToolService"/> serves
    /// the pipe and every method that needs only the document; this class tells it the main window's
    /// document and adds the methods that drive Skyline's windows, graphs and dialogs.
    /// </summary>
    public class JsonToolServer : JsonToolService, IJsonToolService
    {
        /// <summary>
        /// The JSON server stands alone: it needs no <see cref="ToolService"/> (the legacy BinaryFormatter
        /// service), only the name the two of them derive their pipe names from - so it can be started by
        /// itself, before the main window exists (see Program.StartToolService).
        /// </summary>
        public JsonToolServer(string toolServiceName) : base(toolServiceName)
        {
        }

        protected override SrmDocument Document => Program.MainWindow?.Document;

        protected override string DocumentFilePath => JsonUiService.GetDocumentPath();

        protected override SrmDocument.DOCUMENT_TYPE ModeUI => Program.MainWindow?.ModeUI ?? SrmDocument.DOCUMENT_TYPE.none;

        protected override bool HasUnsavedChanges => Program.MainWindow?.Dirty ?? false;

        protected override IProgressMonitor ProgressMonitor => Program.MainWindow;

        protected override SrmDocument RequireDocument()
        {
            return JsonUiService.RequireMainWindow().Document;
        }

        // 0-arg methods

        public string GetSelectionText()
        {
            return JsonUiService.GetSelectionText();
        }

        public SelectionInfo GetSelection()
        {
            return JsonUiService.GetSelection();
        }

        public string GetReplicateName()
        {
            return JsonUiService.GetReplicateName();
        }

        // The form whose UI-mode control is live: the main window, or -- before it exists -- the start
        // page, which has its own UI-mode buttons. So get_ui_mode / set_ui_mode work while the start page
        // is showing, not only once the main window is open.
        private static FormEx ActiveModeUiForm => (FormEx) Program.MainWindow ?? Program.StartWindow;

        public string GetUiMode()
        {
            return DialogWatcher.CallFunction(IntPtr.Zero, ()=>ActiveModeUiForm?.ModeUI.ToString(), RequestCancellation);
        }

        public void SetUiMode(string mode)
        {
            if (!Enum.TryParse(mode, true, out SrmDocument.DOCUMENT_TYPE docType) ||
                docType == SrmDocument.DOCUMENT_TYPE.none)
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"Invalid UI mode '{0}'. Must be 'proteomic', 'small_molecules', or 'mixed'.", mode));
            }

            DialogWatcher.PerformAction(IntPtr.Zero, () =>
            {
                if (ActiveModeUiForm == null)
                {
                    throw new InvalidOperationException(new LlmInstruction(@"No window found"));
                }

                ActiveModeUiForm.SetUIMode(docType);
            }, RequestCancellation);
        }

        public UndoRedoEntry[] GetUndoRedo()
        {
            JsonUiService.RequireMainWindow();
            // Capture undo/redo descriptions on the UI thread to avoid concurrent
            // enumeration of the UndoManager stacks which are not thread-safe.
            List<string> undoDescriptions = null;
            List<string> redoDescriptions = null;
            EnsureCompleted(InvokeOnMainWindow(mainWindow =>
            {
                var undoMgr = mainWindow.SkylineWindow.GetUndoManager();
                undoDescriptions = undoMgr.UndoDescriptions.ToList();
                redoDescriptions = undoMgr.RedoDescriptions.ToList();
            }));

            var entries = new List<UndoRedoEntry>();

            // Undo entries: index -1 = most recent undoable change, -2 = next, etc.
            int undoIndex = -1;
            foreach (var desc in undoDescriptions)
                entries.Add(new UndoRedoEntry { Index = undoIndex--, Description = desc });

            // Redo entries: index +1 = most recent redoable change, +2 = next, etc.
            int redoIndex = 1;
            foreach (var desc in redoDescriptions)
                entries.Add(new UndoRedoEntry { Index = redoIndex++, Description = desc });

            return entries.ToArray();
        }

        public void SetUndoRedoPosition(int index)
        {
            InvokeOnMainWindow(mainWindow => mainWindow.SetUndoRedoPosition(index));
        }

        public TutorialListItem[] GetAvailableTutorials()
        {
            return JsonTutorialCatalog.GetCatalog();
        }

        // 1-arg methods

        public string GetSelectedElementLocator(string elementType)
        {
            return JsonUiService.GetSelectedElementLocator(elementType);
        }

        string IJsonToolService.RunCommand(string[] args) => RunCommandImpl(args, false);
        string IJsonToolService.RunCommandSilent(string[] args) => RunCommandImpl(args, true);

        public string RunCommand(params string[] args) => RunCommandImpl(args, false);
        public string RunCommandSilent(params string[] args) => RunCommandImpl(args, true);

        public void ReorderElements(string[] elementLocators)
        {
            InvokeOnMainWindow(mainWindow =>
            {
                var orderedElements = elementLocators.Select(locator =>
                    ElementRefs.FromObjectReference(ElementLocator.Parse(locator))).ToList();
                lock (mainWindow.SkylineWindow.GetDocumentChangeLock())
                {
                    var originalDocument = mainWindow.SkylineWindow.Document;
                    var reorderer = new ElementReorderer(CancellationToken.None, originalDocument);
                    var newDocument = reorderer.SetNewOrder(orderedElements);
                    if (!ReferenceEquals(newDocument, originalDocument))
                    {
                        mainWindow.SkylineWindow.ModifyDocument(
                            ToolsUIResources.ToolService_ReorderElements_Elements_reordered_by_external_tool,
                            doc =>
                            {
                                if (!ReferenceEquals(doc, originalDocument))
                                {
                                    throw new InvalidOperationException(Resources
                                        .SkylineDataSchema_VerifyDocumentCurrent_The_document_was_modified_in_the_middle_of_the_operation_);
                                }
                                return newDocument;
                            },
                            pair => AuditLogEntry.CreateSingleMessageEntry(
                                new MessageInfo(MessageType.reordered_elements, newDocument.DocumentType)));
                    }
                }
            });
        }

        public void InsertSmallMoleculeTransitionList(string textCSV)
        {
            InvokeOnMainWindow(mainWindow =>
            {
                mainWindow.SkylineWindow.InsertSmallMoleculeTransitionList(textCSV,
                    @"Insert small molecule transition list");
            });
        }

        /// <summary>
        /// Imports FASTA text. Reports the empty-protein prompt (raised when <paramref name="keepEmptyProteins"/>
        /// is null) rather than blocking on it: the import runs under a LongWaitDlg, which the wait rides through,
        /// and any dialog left for the user comes back in the <see cref="ActionResult"/> for the caller to drive.
        /// </summary>
        public ActionResult ImportFasta(string textFasta, string keepEmptyProteins = null)
        {
            bool? keepEmpty = keepEmptyProteins == null ? null : bool.Parse(keepEmptyProteins);
            return InvokeOnMainWindow(mainWindow =>
                mainWindow.SkylineWindow.ImportFasta(new StringReader(textFasta),
                    Helpers.CountLinesInString(textFasta), false,
                    @"Import FASTA from MCP",
                    new SkylineWindow.ImportFastaInfo(false, textFasta),
                    keepEmpty));
        }

        /// <summary>
        /// Imports annotation/property values. Like <see cref="ImportFasta"/>, runs its work under a LongWaitDlg
        /// and reports any dialog it leaves open instead of blocking the connection on it.
        /// </summary>
        public ActionResult ImportProperties(string csvText)
        {
            return InvokeOnMainWindow(mainWindow =>
                mainWindow.SkylineWindow.ImportAnnotations(new StringReader(csvText),
                    new MessageInfo(MessageType.imported_annotations,
                        mainWindow.SkylineWindow.Document.DocumentType,
                        @"Import properties from MCP")));
        }

        private StandaloneWindow ResolveForm(string formId)
        {
            return JsonUiService.ResolveForm(formId, RequestCancellation);
        }

        private ActionResult InvokeOnMainWindow(Action<SkylineStandaloneForm> action)
        {
            return JsonUiService.InvokeOnMainWindow(action, RequestCancellation);
        }

        private T CallOnMainWindow<T>(Func<SkylineStandaloneForm, T> function)
        {
            T result = default;
            EnsureCompleted(InvokeOnMainWindow(mainWindow=>result = function(mainWindow)));
            return result;
        }

        private static void EnsureCompleted(ActionResult actionResult)
        {
            DialogWatcher.EnsureCompleted(actionResult);
        }

        private ActionResult InvokeOnForm<TForm>(string formId, Action<TForm> action)
        {
            return JsonUiService.InvokeOnForm(formId, standaloneWindow =>
            {
                if (!(standaloneWindow is TForm form))
                {
                    throw new ArgumentException(new LlmInstruction(
                        $@"{formId} is a {standaloneWindow.GetType().Name} but needs to be a {typeof(TForm).Name}"));
                }

                action(form);
            }, RequestCancellation);
        }

        private TResult CallOnForm<TForm, TResult>(string formId, Func<TForm, TResult> func)
        {
            TResult result = default;
            EnsureCompleted(InvokeOnForm<TForm>(formId, form=>result = func(form)));
            return result;
        }

        public void SetSelectedElement(string elementLocatorString, string additionalLocators = null)
        {
            JsonUiService.SetSelection(elementLocatorString, additionalLocators);
        }

        public void SetReplicate(string replicateName)
        {
            JsonUiService.SetReplicate(replicateName);
        }

        public int ModalNestingCount()
        {
            return DialogWatcher.ModalNestingCount;
        }

        public FormInfo[] GetOpenForms()
        {
            return JsonUiService.GetOpenForms(RequestCancellation);
        }

        public ControlInfo[] GetControls(string formId)
        {
            return ResolveForm(formId).GetControls();
        }

        /// <summary>
        /// The most general way to interact with a control, menu item, or list item (see
        /// <see cref="IJsonToolService"/>): resolve the element the <paramref name="path"/> refers to, then perform
        /// <paramref name="action"/> on it. The action determines the value and return types: "get_actions" ->
        /// ActionInfo[] (name + description + the value it takes); "get_children" -> ControlInfo[] (each Path already
        /// parented onto this element, so it can be used as-is); "click" -> null; "set_value" -> null; "get_value" ->
        /// the value (null, bool, double, or string).
        /// </summary>
        public object PerformAction(UiElementPath path, string action, object value)
        {
            if (path == null)
                throw new ArgumentException(new LlmInstruction(@"A path is required."));
            var uiAction = UiActions.ByName(action) ?? throw new ArgumentException(LlmInstruction.Format(
                @"Unsupported action '{0}'. Use get_actions to list the actions a control supports.", action));
            // The path's root names a form; resolve it (managed or native) and let it perform the action in its own
            // thread context (a managed form on the UI thread inside the dialog-watch; a native dialog on this calling
            // thread). get_actions/get_children are ordinary reads -- the action's Invoke returns the element's
            // SupportedActions / GetChildren(), whose child paths are parented onto the resolved element (its Path was
            // recorded in ResolvePath) so the caller can use them directly.
            return ResolveForm(path.GetRoot().Text).PerformAction(path, uiAction, value);
        }

        public ActionResult ClickMainMenuItem(string menuPath)
        {
            return InvokeOnMainWindow(mainWindow => mainWindow.MainMenuStrip.ClickMenuItemNow(menuPath));
        }

        public ActionResult ClickFormButton(string formId, string button)
        {
            return ResolveForm(formId).ClickButton(button);
        }

        public ActionResult ClickControlMenuItem(string formId, string control, string menuPath)
        {
            return InvokeOnForm<StandaloneForm>(formId, form =>
            {
                // Which menu is meant follows from what "control" names, and MainToolStrip is exactly that dispatch:
                // the form itself gives its menu bar (else its first toolbar, else its right-click menu), a toolstrip
                // gives itself, and any other control gives its right-click menu -- the only menu it has. Look the
                // control up by GetChildren, not Click: what OWNS a menu (a grid, a tree, a graph) need not itself
                // be clickable.
                var element = string.IsNullOrEmpty(control)
                    ? form
                    : form.FindElement(control, UiActions.GetChildren);
                var menuStrip = element.MainToolStrip;
                if (menuStrip == null)
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"'{0}' has no menu to click an item on.", element.Label ?? element.ElementType.Name));
                }
                menuStrip.ClickMenuItemNow(menuPath);
            });
        }

        public ActionResult SetFormValue(string formId, string controlId, string value)
        {
            return ResolveForm(formId).SetValue(controlId, value);
        }

        public string GetFormValue(string formId, string controlId)
        {
            return ResolveForm(formId).GetFormValue(controlId);
        }

        public string[] GetOptions(string formId, string controlId)
        {
            return ResolveForm(formId).GetOptions(controlId);
        }

        public ActionResult SetGridText(string formId, string controlId, string text)
        {
            // Inside InvokeOnForm this already runs ON the grid's UI thread, so it goes straight to InvokeNow --
            // which gates the grid on the way through.
            return InvokeOnForm<StandaloneForm>(formId, form =>
                UiActions.SetGridText.InvokeNow(form.FindGrid(controlId), text ?? string.Empty));
        }

        public ActionResult SetCurrentCellAddress(string formId, string controlId, int column, int row)
        {
            return InvokeOnForm<StandaloneForm>(formId, form =>
                UiActions.SetCurrentCellAddress.InvokeNow(form.FindGrid(controlId), new[] { column, row }));
        }

        public string GetGridText(string formId, string gridId)
        {
            return CallOnForm(formId, (StandaloneForm form) => form.FindGrid(gridId).GetGridText());
        }


        public ActionResult DismissWithAcceptButton(string formId)
        {
            return ResolveForm(formId).DismissWithAcceptButton();
        }

        public ActionResult DismissWithButton(string formId, string button)
        {
            return ResolveForm(formId).DismissWithButton(button);
        }

        public ActionResult DismissWithCancelButton(string formId)
        {
            return ResolveForm(formId).DismissWithCancelButton();
        }

        public WindowSize ResizeWindow(string formId, int width, int height)
        {
            return ResolveForm(formId).ResizeWindow(width, height);
        }

        // The graph verbs all resolve the formId to its form and act on that form's single graph (its
        // GraphElement), on the form's UI thread. There is no separate graph id - a graph form is assumed to
        // have exactly one graph - so the parameter is the same formId GetOpenForms reports.

        public string GetGraphData(string formId, string filePath = null)
        {
            WaitForGraphs();
            return CallOnForm<StandaloneForm, string>(formId, form => form.FindGraph().GetData(filePath));
        }

        public string GetGraphImage(string formId, string filePath = null)
        {
            WaitForGraphs();
            return CallOnForm<StandaloneForm, string>(formId, form => form.FindGraph().GetImage(filePath));
        }

        public ImageBytesMetadata GetGraphImageBytes(string formId)
        {
            WaitForGraphs();
            return CallOnForm<StandaloneForm, ImageBytesMetadata>(formId, form => form.FindGraph().GetImageBytes());
        }

        private const int GRAPH_POLL_MILLIS = 50;
        private const int GRAPH_WAIT_MAX_MILLIS = 10000;

        // The graphs redraw a moment after the selection or the view changes -- on a timer, and then with their
        // data calculated in the background -- so a graph read at once can still show what was there before
        // (e.g. the previous peptide's peak areas across 40 replicates). Wait for them first, as a test's
        // WaitForGraphs does. Called off the UI thread, which is released between polls.
        private static void WaitForGraphs()
        {
            var mainWindow = Program.MainWindow;
            if (mainWindow == null)
                return;
            for (int waited = 0;
                 waited < GRAPH_WAIT_MAX_MILLIS && mainWindow.Invoke((Func<bool>) (() => mainWindow.IsGraphUpdatePending));
                 waited += GRAPH_POLL_MILLIS)
                Thread.Sleep(GRAPH_POLL_MILLIS);
        }

        // The geometry verbs go through the graph's UiActions, so what each one MEANS lives in one place and is
        // the same reached through a named verb or through perform_action. They resolve the graph with FindGraph
        // rather than the action machinery's "the form's single element that supports this": a graph on a
        // background dock tab reports its controls not-visible and so is absent from the control walk, and these
        // verbs have always worked on a graph whichever tab it is on.
        public Rectangle GetGraphZoom(string formId)
        {
            return CallOnForm<StandaloneForm, Rectangle>(formId, form =>
                UiActions.GetGraphZoom.CallNow(form.FindGraph()));
        }

        public Rectangle ZoomGraphTo(string formId, Rectangle bounds)
        {
            return CallOnForm<StandaloneForm, Rectangle>(formId, form =>
                (Rectangle) UiActions.ZoomGraphTo.InvokeNow(form.FindGraph(), bounds));
        }

        public ActionResult ClickGraph(string formId, Rectangle bounds)
        {
            return InvokeOnForm<StandaloneForm>(formId, form =>
                UiActions.ClickGraph.InvokeNow(form.FindGraph(), bounds));
        }

        public ActionResult ShowFullScan(double retentionTime, string replicateName = null, string transitionLocator = null)
        {
            JsonUiService.PrepareFullScan(replicateName, transitionLocator);
            WaitForGraphs();
            var result = InvokeOnMainWindow(mainWindow =>
                JsonUiService.ShowFullScan(mainWindow.SkylineWindow, retentionTime, transitionLocator));
            if (!result.Completed)
                return result;
            result.Message = WaitForFullScan()
                ? JsonUiService.InvokeOnUiThread(() => JsonUiService.DescribeFullScan(Program.MainWindow))
                : LlmInstruction.Format(
                    @"The Full-Scan graph was sent to the scan at {0} minutes and is still loading it after {1} seconds. Skyline finishes on its own, so carry on: read the graph with skyline_get_form_image or skyline_get_graph_image on 'GraphFullScan:Full Scan' in a few seconds, and again if it still shows 'Loading...'.",
                    retentionTime, FULL_SCAN_WAIT_MAX_MILLIS / 1000);
            return result;
        }

        // Short, and well inside the MCP call timeout: an LLM blocked on the UI cannot tell its user what is going on,
        // so a slow load returns "issued, still loading" for the LLM to poll rather than holding the call.
        private const int FULL_SCAN_WAIT_MAX_MILLIS = 10000;

        // The click loads the spectrum in the background (seconds for ion mobility data), and only then does the
        // chromatogram draw the selection circle, so a graph read at once shows "Loading..." and no circle. Waits
        // for both, as a test's CheckFullScanSelection does, and returns false when the spectrum has not loaded in time.
        private static bool WaitForFullScan()
        {
            var mainWindow = Program.MainWindow;
            if (mainWindow == null)
                return false;
            bool IsLoaded() => mainWindow.Invoke((Func<bool>) (() => mainWindow.GraphFullScan?.IsLoaded ?? false));
            for (int waited = 0; waited < FULL_SCAN_WAIT_MAX_MILLIS && !IsLoaded(); waited += GRAPH_POLL_MILLIS)
                Thread.Sleep(GRAPH_POLL_MILLIS);
            if (!IsLoaded())
                return false;
            WaitForGraphs();
            return true;
        }

        // Both find the control the way set_value does (by the label/type GetControls reports). InvokeNow gates
        // it - a missing, blocked or disabled control throws - before anything is sent, and runs the gesture
        // on the form's UI thread.
        public ActionResult SendText(string formId, string controlId, string text)
        {
            return InvokeOnForm<StandaloneForm>(formId, form =>
                UiActions.SendText.InvokeNow(form.FindElement(controlId, UiActions.SendText), text));
        }

        // A blank control presses the key where the keyboard would with the window active -- on its focused
        // control, or the form -- since every control takes a key, so "the one control that supports the
        // action" would never be a single answer.
        public ActionResult SendKeyStroke(string formId, string controlId, string keyStroke)
        {
            return InvokeOnForm<StandaloneForm>(formId, form =>
                UiActions.SendKeyStroke.InvokeNow(string.IsNullOrEmpty(controlId)
                    ? form : form.FindElement(controlId, UiActions.SendKeyStroke), keyStroke));
        }

        public string GetFormImage(string formId, string filePath = null)
        {
            WaitForGraphs();
            return JsonUiService.GetFormImage(formId, filePath, RequestCancellation);
        }

        public ImageBytesMetadata GetFormImageBytes(string formId)
        {
            WaitForGraphs();
            return JsonUiService.GetFormImageBytes(formId, RequestCancellation);
        }

        /// <summary>
        /// Selects items in a settings list. Like <see cref="ImportFasta"/>, reports any dialog the change
        /// raises instead of blocking the connection on it.
        /// </summary>
        public ActionResult SelectSettingsListItems(string listType, string[] itemNames)
        {
            var selector = ResolveDocumentSelector(listType);

            if (selector.SingleSelect && itemNames.Length != 1)
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"{0} requires exactly one item.", listType));
            }

            return InvokeOnMainWindow(mainWindow =>
            {
                try
                {
                    mainWindow.SkylineWindow.ModifyDocument(
                        LlmInstruction.Format(@"Select {0} items", listType),
                        doc => doc.ChangeSettings(selector.SetSelectedItems(doc.Settings, itemNames)),
                        docPair => AuditLogEntry.CreateSimpleEntry(
                            MessageType.ran_command_line,
                            docPair.NewDocumentType,
                            string.Join(@", ", itemNames)));
                }
                catch (SettingsListItemNotFoundException ex)
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Item {0} not found in {1}. Use skyline_add_settings_list_item to add it first.",
                        ex.ItemKey.SingleQuote(), listType));
                }
            });
        }

        public TutorialMetadata GetTutorial(string name, string language = @"en", string filePath = null)
        {
            return JsonTutorialCatalog.FetchTutorial(name, language, filePath);
        }

        public TutorialImageMetadata GetTutorialImage(string name, string imageFilename, string language = @"en", string filePath = null)
        {
            return JsonTutorialCatalog.FetchTutorialImage(name, imageFilename, language, filePath);
        }

        public ImageBytesMetadata GetTutorialImageBytes(string name, string imageFilename, string language = @"en")
        {
            return JsonTutorialCatalog.FetchTutorialImageBytes(name, imageFilename, language);
        }

        private string RunCommandImpl(string[] args, bool silent)
        {
            // A command needs the main window -- its document, file path, and the SkylineWindow document
            // operations -- which does not exist while only the start page is showing. Fail with a clear
            // message instead of a NullReferenceException, and do not let the MCP run a command the user
            // could not run yet.
            JsonUiService.RequireMainWindow();

            // Refuse while a modal dialog blocks the main window. A command modifies the document through the
            // SkylineWindow, and DialogWatcher would post it onto the UI thread where the open modal's own message
            // loop pumps it -- running it re-entrantly under, say, an open Peptide Settings dialog. The transient
            // LongWaitDlg of a command still running after its client disconnected counts here too, keeping commands
            // one-at-a-time: cancel that one (drive its progress dialog) or wait for it before starting another.
            var blockingModals = DialogWatcher.GetOpenModals(RequestCancellation);
            if (blockingModals.Count > 0)
            {
                throw new InvalidOperationException(LlmInstruction.Format(
                    @"Cannot run a command while a dialog is open ({0}). Close it, or cancel a running command through its progress dialog, before running a command.",
                    string.Join(@"; ", blockingModals.Select(m => m.DetailedMessage))));
            }

            var capture = new StringWriter();
            string argsDisplay = string.Join(@" ", args);
            TextWriter output;

            if (silent)
                output = capture;
            else
                output = JsonUiService.CreateImmediateWindowTee(capture, argsDisplay);

            var docBefore = Program.MainWindow.Document;
            var docFilePath = Program.MainWindow.DocumentFilePath;

            // Run the command on a LongWaitDlg's background thread (so the user sees Skyline is busy and can cancel),
            // driven from this pipe thread by DialogWatcher.CallFunction: it returns the captured output when the
            // command finishes, throws if the command leaves an interactive dialog open (EnsureCompleted), and -- if
            // the client disconnects first (the MCP drops the pipe after ~30s) -- abandons only the WAIT, throwing to
            // free the pipe while the command keeps running under its dialog for the model to cancel by hand.
            return DialogWatcher.CallFunction(IntPtr.Zero, () =>
            {
                SrmDocument docAfter = null;
                using (var longWaitDlg = new LongWaitDlg())
                {
                    longWaitDlg.Text = ToolsUIResources.ToolService_RunCommand_Run_command;
                    longWaitDlg.Message = argsDisplay;

                    // PerformWork runs the command on its own background thread while pumping the modal here; the
                    // broker it hands back drives the dialog's progress and reports its Cancel to the command.
                    longWaitDlg.PerformWork(Program.MainWindow, 500, broker =>
                    {
                        var commandLine = new CommandLine(new CommandStatusWriter(output), docBefore, docFilePath)
                        {
                            LongWaitBroker = broker,
                            // Document operations go through SkylineWindow UI, so --in/--new/--save/--out show
                            // LongWaitDlg progress and update DocumentFilePath and clean state. Cancellation is the
                            // dialog's Cancel button, NOT the client disconnect -- the command must outlive the drop.
                            DocumentOperations = new SkylineWindowDocumentOperations(longWaitDlg.CancellationToken)
                        };
                        commandLine.Run(args, true);
                        // Set only after Run returns: a cancel throws out of here, leaving docAfter null so nothing
                        // is applied to the document below.
                        docAfter = commandLine.Document;
                    });
                }

                // If the command modified the document, apply it back to SkylineWindow as a single undo record with a
                // RunCommand audit log entry. We are on the UI thread here (CallFunction posted us), so modify directly.
                // Skip if the host already has the current doc (from --in/--new/--save/--out going through
                // SkylineWindowDocumentOperations).
                if (docAfter != null &&
                    !ReferenceEquals(docAfter, docBefore) &&
                    !ReferenceEquals(docAfter, Program.MainWindow.Document))
                {
                    Program.MainWindow.ModifyDocument(
                        ToolsUIResources.ToolService_RunCommand_Run_command,
                        doc => docAfter,
                        docPair => AuditLogEntry.CreateSimpleEntry(
                            MessageType.ran_command_line,
                            docPair.NewDocumentType, args));
                    Program.MainWindow.Document.Settings.UpdateLists(Program.MainWindow.DocumentFilePath);
                }

                return capture.ToString();
            }, RequestCancellation);
        }

        /// <summary>
        /// <see cref="IDocumentOperations"/> implementation that delegates to
        /// SkylineWindow UI methods, providing LongWaitDlg progress and proper
        /// DocumentFilePath/clean-state management.
        /// </summary>
        // Note the command itself must stay OFF the UI thread: it waits here for the background loaders, and a
        // loader reports progress with a blocking Invoke to the UI thread.
        private class SkylineWindowDocumentOperations : IDocumentOperations
        {
            private readonly CancellationToken _cancellationToken;

            public SkylineWindowDocumentOperations(CancellationToken cancellationToken)
            {
                _cancellationToken = cancellationToken;
            }

            /// <summary>
            /// Runs <paramref name="action"/> on the main window through the dialog-watch, so a step that raises a
            /// dialog -- an --in whose raw files have moved puts up MissingFileDlg -- does not hold the pipe
            /// server's one thread while it is up. The dialog becomes the error this throws (there is no
            /// ActionResult to return through <see cref="IDocumentOperations"/>), which leaves the server free to
            /// take the request that dismisses it.
            /// </summary>
            private void InvokeOnMainWindow(Action<SkylineWindow> action)
            {
                DialogWatcher.EnsureCompleted(JsonUiService.InvokeOnMainWindow(
                    standaloneWindow => action(standaloneWindow.SkylineWindow), _cancellationToken));
            }

            public bool Dirty
            {
                get
                {
                    bool dirty = false;
                    InvokeOnMainWindow(mainWindow => dirty = mainWindow.Dirty);
                    return dirty;
                }
            }

            public SrmDocument OpenDocument(string skylineFile)
            {
                bool success = false;
                InvokeOnMainWindow(mainWindow =>
                {
                    success = mainWindow.LoadFile(skylineFile);
                });
                if (!success)
                    return null;
                return WaitForDocumentLoaded();
            }

            public SrmDocument NewDocument(string skylineFile, bool overwrite)
            {
                InvokeOnMainWindow(mainWindow =>
                {
                    if (skylineFile != null && overwrite)
                    {
                        FileEx.SafeDelete(skylineFile);
                        FileEx.SafeDelete(Path.ChangeExtension(skylineFile, ChromatogramCache.EXT));
                    }
                    // Forced — dirty check is handled by the CLI layer
                    // before reaching this point via --discard-changes.
                    mainWindow.NewDocument(true);
                    if (skylineFile != null)
                    {
                        // Save empty document to set DocumentFilePath so subsequent
                        // --save commands know the correct path
                        mainWindow.SaveDocument(skylineFile);
                    }
                });
                return WaitForDocumentLoaded();
            }

            /// <summary>
            /// Wait for background loaders to finish so that the document returned
            /// to <see cref="CommandLine"/> is fully loaded, matching the contract
            /// of the command-line <see cref="IDocumentOperations"/> implementation.
            /// Without this wait, background loading can advance the MainWindow document
            /// past the snapshot returned here, causing stale-document undo entries.
            /// </summary>
            private static SrmDocument WaitForDocumentLoaded()
            {
                var doc = Program.MainWindow.Document;
                if (doc.IsLoaded)
                    return doc;

                using (var loaded = new ManualResetEventSlim())
                {
                    EventHandler<DocumentChangedEventArgs> handler = (s, e) =>
                    {
                        if (Program.MainWindow.Document.IsLoaded)
                            loaded.Set();
                    };
                    ((IDocumentContainer)Program.MainWindow).Listen(handler);
                    try
                    {
                        // Re-check after subscribing to avoid missed-signal race
                        if (!Program.MainWindow.Document.IsLoaded)
                            loaded.Wait(TimeSpan.FromMinutes(5));
                    }
                    finally
                    {
                        ((IDocumentContainer)Program.MainWindow).Unlisten(handler);
                    }
                }
                return Program.MainWindow.Document;
            }

            public bool SaveDocument(SrmDocument doc, string saveFile)
            {
                bool success = false;
                InvokeOnMainWindow(mainWindow =>
                {
                    // Apply any in-memory modifications (from --refine, etc.) before saving
                    var currentDoc = mainWindow.Document;
                    if (!ReferenceEquals(doc, currentDoc))
                    {
                        mainWindow.ModifyDocument(
                            ToolsUIResources.ToolService_RunCommand_Run_command,
                            d => doc,
                            docPair => AuditLogEntry.CreateSimpleEntry(
                                MessageType.ran_command_line,
                                docPair.NewDocumentType, string.Empty));
                    }
                    // Use no-arg SaveDocument when path is null (--save without --in),
                    // which falls back to the window's current DocumentFilePath
                    if (string.IsNullOrEmpty(saveFile))
                        success = mainWindow.SaveDocument();
                    else
                        success = mainWindow.SaveDocument(saveFile);
                });
                return success;
            }
        }
    }
}

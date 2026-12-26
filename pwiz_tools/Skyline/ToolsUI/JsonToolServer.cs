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
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Ui;
using Newtonsoft.Json.Linq;
using pwiz.Common.Collections;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Controls;
using pwiz.Common.DataBinding.Layout;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.ElementLocators;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;
using SkylineTool;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;

namespace pwiz.Skyline.ToolsUI
{
    /// <summary>
    /// Handles one JSON-RPC request in Skyline, for <see cref="JsonRpcDispatcher"/>. <see cref="JsonToolService"/> has
    /// every method that needs only the document; this class tells it the main window's document and adds the methods
    /// that drive Skyline's windows, graphs and dialogs.
    /// </summary>
    public class JsonToolServer : JsonToolService, IJsonToolService
    {
        public JsonToolServer(JsonRpcDispatcher dispatcher, CancellationToken cancellationToken, ToolLog log = null)
            : base(dispatcher, cancellationToken, log)
        {
        }

        protected override SrmDocument Document => Program.MainWindow?.Document;

        protected override string DocumentFilePath => JsonUiService.GetDocumentPath();

        protected override SrmDocument.DOCUMENT_TYPE ModeUI => Program.MainWindow?.ModeUI ?? SrmDocument.DOCUMENT_TYPE.none;

        protected override bool HasUnsavedChanges => Program.MainWindow?.Dirty ?? false;

        protected override ISkylineApp App => new SkylineWindowApp(CancellationToken);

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
            return DialogWatcher.CallFunction(IntPtr.Zero, ()=>ActiveModeUiForm?.ModeUI.ToString(), CancellationToken);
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
            }, CancellationToken);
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
                    var reorderer = new ElementReorderer(CancellationToken, originalDocument);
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
            return JsonUiService.ResolveForm(formId, CancellationToken);
        }

        private ActionResult InvokeOnMainWindow(Action<SkylineStandaloneForm> action)
        {
            return JsonUiService.InvokeOnMainWindow(action, CancellationToken);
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
            }, CancellationToken);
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

        public WindowSize ResizeWindow(string formId, int width, int height)
        {
            return ResolveForm(formId).ResizeWindow(width, height);
        }

        // The graph verbs all resolve the formId to its form and act on that form's single graph (its
        // GraphElement), on the form's UI thread. There is no separate graph id - a graph form is assumed to
        // have exactly one graph - so the parameter is the same formId GetOpenForms reports.

        public string GetGraphData(string formId, string filePath = null)
        {
            WaitForGraph(formId);
            return CallOnForm<StandaloneForm, string>(formId, form => form.FindGraph().GetData(filePath));
        }

        public string GetGraphImage(string formId, string filePath = null)
        {
            WaitForGraph(formId);
            return CallOnForm<StandaloneForm, string>(formId, form => form.FindGraph().GetImage(filePath));
        }

        public ImageBytesMetadata GetGraphImageBytes(string formId)
        {
            WaitForGraph(formId);
            return CallOnForm<StandaloneForm, ImageBytesMetadata>(formId, form => form.FindGraph().GetImageBytes());
        }

        // Graphs are redrawn a moment after the selection or the view changes, so a graph which was read at once could
        // still show the previous peptide.
        private void WaitForGraph(string formId)
        {
            var form = (ResolveForm(formId) as StandaloneForm)?.Form as DockableFormEx;
            if (form == null)
                return;
            var mainWindow = JsonUiService.RequireMainWindow();
            EnsureCompleted(DialogWatcher.WaitUntil(mainWindow,
                () => IsUpToDate(mainWindow, form), CancellationToken));
        }

        // Whether the form shows the current selection and view, and has nothing left to do in the background
        private static bool IsUpToDate(SkylineWindow mainWindow, DockableFormEx form)
        {
            return !mainWindow.IsUpdatePending(form) && (form as IUpdatesAsynchronously)?.IsComplete != false;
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
            var mainWindow = JsonUiService.RequireMainWindow();
            var result = DialogWatcher.WaitUntil(mainWindow,
                () => !IsChromatogramUpdatePending(mainWindow), CancellationToken);
            if (!result.Completed)
                return result;
            result = DialogWatcher.PerformAction(mainWindow,
                () => JsonUiService.ShowFullScan(mainWindow, retentionTime, transitionLocator), CancellationToken);
            if (!result.Completed)
                return result;
            // The chromatogram gets its selection circle only after the spectrum has loaded
            result = DialogWatcher.WaitUntil(mainWindow,
                () => mainWindow.GraphFullScan?.IsComplete != false && !IsChromatogramUpdatePending(mainWindow),
                CancellationToken);
            if (!result.Completed)
                return result;
            // WaitUntil does not report a message about the spectrum which was shown before the wait began
            var messageDlg = DialogWatcher.GetOpenModals(CancellationToken)
                .FirstOrDefault(modal => modal.IsModal && !modal.IsTransient);
            if (messageDlg != null)
                return new ActionResult { Completed = false, Message = messageDlg.DetailedMessage, FormId = messageDlg.FormId };
            result.Message = JsonUiService.InvokeOnUiThread(() =>
                JsonUiService.DescribeFullScan(mainWindow, retentionTime));
            return result;
        }

        // Whether the chromatogram which a full scan is clicked on is still to be redrawn
        internal static bool IsChromatogramUpdatePending(SkylineWindow mainWindow)
        {
            var graphChrom = mainWindow.GetGraphChrom(mainWindow.SelectedGraphChromName);
            return graphChrom != null && !IsUpToDate(mainWindow, graphChrom);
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
            WaitForGraph(formId);
            return JsonUiService.GetFormImage(formId, filePath, CancellationToken);
        }

        public ImageBytesMetadata GetFormImageBytes(string formId)
        {
            WaitForGraph(formId);
            return JsonUiService.GetFormImageBytes(formId, CancellationToken);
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

            // If the client disconnects, only this wait ends. The command goes on under its LongWaitDlg.
            return DialogWatcher.CallFunction(IntPtr.Zero, () =>
            {
                // If a command ran while a dialog was open, it would change the document underneath that dialog, because the
                // dialog's message loop runs what is posted to the UI thread. The LongWaitDlg of another command counts too, so
                // commands run one at a time.
                VerifyNoOpenDialog();

                var capture = new StringWriter();
                string argsDisplay = string.Join(@" ", args.Select(CommandArgs.HidePassword));
                TextWriter output = silent ? capture : JsonUiService.CreateImmediateWindowTee(capture, argsDisplay);
                bool finished = false;
                using (var longWaitDlg = new LongWaitDlg())
                {
                    longWaitDlg.Text = ToolsUIResources.ToolService_RunCommand_Run_command;
                    longWaitDlg.Message = argsDisplay;
                    var skylineWindow = Program.MainWindow;
                    // The user can cancel the command, but it goes on if the client disconnects
                    using var commandLine = new ToolServiceCommandLine(skylineWindow, new CommandStatusWriter(output),
                        longWaitDlg.CancellationToken);

                    // The document change lock cannot be held while this runs, because the threads which load and save the
                    // document need it
                    longWaitDlg.PerformWork(skylineWindow, 500, broker =>
                    {
                        commandLine.LongWaitBroker = broker;
                        commandLine.Run(args);
                        // Run may return normally after a cancel, with an error in the output
                        finished = !broker.IsCanceled;
                    });
                    if (finished)
                    {
                        commandLine.UpdateSkylineWindowDocument(null);
                    }
                    else
                    {
                        capture.WriteLine(new LlmInstruction(
                            @"The command was canceled. Changes which it had not saved or put in the document were discarded."));
                    }
                }

                return capture.ToString();
            }, CancellationToken);
        }

        private void VerifyNoOpenDialog()
        {
            var blockingModals = DialogWatcher.GetOpenModals(CancellationToken);
            if (blockingModals.Count > 0)
            {
                throw new InvalidOperationException(LlmInstruction.Format(
                    @"Cannot run a command while a dialog is open ({0}). Close it, or cancel a running command through its progress dialog, before running a command.",
                    string.Join(@"; ", blockingModals.Select(m => m.DetailedMessage))));
            }
        }
    }
}

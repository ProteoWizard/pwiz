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
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using DigitalRune.Windows.Docking;
using pwiz.Common.SystemUtil;
using pwiz.Common.SystemUtil.PInvoke;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.ElementLocators;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;
using SkylineTool;
using ZedGraph;

namespace pwiz.Skyline.ToolsUI
{
    /// <summary>
    /// Static service for Skyline UI interactions invoked from the JSON pipe server.
    /// Provides UI thread marshaling primitives, reusable UI patterns (e.g., ImmediateWindow
    /// output tee), and complete UI operations (graph enumeration, selection, etc.).
    /// </summary>
    public static class JsonUiService
    {
        // Internal so GraphElement, which produces the same graph PNGs, shares them.
        internal const string EXT_PNG = @".png";

        // How much of a window's message GetOpenForms reports. Enough to see WHAT is in the way and why; a form list
        // is a summary, and the whole text is there for the asking (get_form_image, or the message an action throws).
        private const int MAX_DETAIL_CHARS = 200;

        /// <summary>What a window says, cut down to fit in a form listing (see <see cref="FormInfo.DetailedMessage"/>).
        /// Newlines collapse to spaces so one form stays one line.</summary>
        internal static string TruncateDetail(string message)
        {
            if (string.IsNullOrEmpty(message))
                return null;
            var oneLine = Regex.Replace(message, @"\s+", @" ").Trim();
            return oneLine.Length <= MAX_DETAIL_CHARS
                ? oneLine
                : oneLine.Substring(0, MAX_DETAIL_CHARS) + @"...";
        }

        // Level 1: Primitives - UI thread marshaling

        /// <summary>
        /// Executes an action on THE UI THREAD -- the main window's, or the StartPage's before it exists. What the
        /// action throws is re-thrown AS ITSELF, with its original stack, so the hop is invisible to the caller.
        ///
        /// <para>It targets the one UI thread and nothing else, and it is not the way to drive a FORM: a verb that
        /// knows which window it is working with goes through a form-scoped helper (JsonToolServer's InvokeOnForm /
        /// InvokeOnMainWindow, or UiElement's PerformAction / CallFunction), which puts the work on THAT window's
        /// thread and brings the dialog-watch and the request's cancellation with it. What is left for this is the
        /// handful of reads and sets that are about Skyline itself rather than any window -- the selection, the UI
        /// mode, the document.</para>
        /// </summary>
        public static void InvokeOnUiThread(Action action)
        {
            Exception caught = null;
            RequireMainOrStart().Invoke(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    caught = ex;
                }
            });
            if (caught != null)
                ExceptionUtil.WrapAndThrowException(caught);
        }

        /// <summary>Executes a function on the UI thread and returns its result (see
        /// <see cref="InvokeOnUiThread(System.Action)"/>).</summary>
        public static T InvokeOnUiThread<T>(Func<T> func)
        {
            T result = default(T);
            InvokeOnUiThread(() => { result = func(); });
            return result;
        }

        // Level 2: UI patterns

        /// <summary>
        /// Creates a TextWriter that tees output to both the given capture writer
        /// and Skyline's Immediate Window. Shows the Immediate Window and writes
        /// the header before returning.
        /// </summary>
        /// <summary>Returns the main Skyline window, or throws an LLM-facing error if it does not exist yet
        /// (only the start page is showing). For verbs that genuinely need the document / main window
        /// itself, so they fail with a clear message instead of a NullReferenceException.</summary>
        public static SkylineWindow RequireMainWindow()
        {
            return Program.MainWindow ?? throw new InvalidOperationException(LlmInstruction.Format(
                @"This requires the main Skyline window, which is not available while the start page is showing."));
        }

        public static FormEx RequireMainOrStart()
        {
            return (FormEx) Program.MainWindow ?? Program.StartWindow ?? throw new InvalidOperationException(LlmInstruction.Format(
                @"Neither the main Skyline window nor the Start Page are showing"));
        }

        // ---- Document / selection reads shared by both tool servers -------------------------------------
        // These live here, not on ToolService, so that JsonToolServer does not need a ToolService to answer them:
        // the JSON server can be started on its own (see Program.StartToolService), before the main window even
        // exists, while the legacy ToolService is started only when an interactive tool runs.

        /// <summary>The path of the open document, or null when none is open (or the main window does not exist).</summary>
        public static string GetDocumentPath()
        {
            return Program.MainWindow?.DocumentFilePath;
        }

        /// <summary>The text of the selected node in the Targets tree -- what the selection "reads as".</summary>
        public static string GetSelectionText()
        {
            string name = null;
            InvokeOnUiThread(() => name = RequireMainWindow().SequenceTree.SelectedNode.Text);
            return name;
        }

        /// <summary>The name of the replicate the chromatogram graphs are showing.</summary>
        public static string GetReplicateName()
        {
            string name = null;
            InvokeOnUiThread(() => name = RequireMainWindow().SelectedGraphChromName);
            return name;
        }

        /// <summary>The element locator of the current selection at the given level ("replicate", "molecule", ...),
        /// or null when nothing is selected at that level.</summary>
        public static string GetSelectedElementLocator(string elementType)
        {
            ElementRef result = null;
            Exception exception = null;
            InvokeOnUiThread(() =>
            {
                try
                {
                    result = GetSelectedElementRefNow(elementType);
                }
                catch (Exception e)
                {
                    exception = e;
                }
            });
            if (exception != null)
            {
                throw new TargetInvocationException(exception);
            }
            return result?.ToString();
        }

        private static ElementRef GetSelectedElementRefNow(string elementType)
        {
            var mainWindow = RequireMainWindow();
            var document = mainWindow.DocumentUI;

            SrmDocument.Level nodeLevel;
            if (elementType == ReplicateRef.PROTOTYPE.ElementType)
            {
                if (!document.Settings.HasResults)
                {
                    return null;
                }

                return ReplicateRef.FromChromatogramSet(document.Settings.MeasuredResults
                    .Chromatograms[mainWindow.ComboResults.SelectedIndex]);
            }

            if (elementType == TransitionRef.PROTOTYPE.ElementType)
            {
                nodeLevel = SrmDocument.Level.Transitions;
            }
            else if (elementType == PrecursorRef.PROTOTYPE.ElementType)
            {
                nodeLevel = SrmDocument.Level.TransitionGroups;
            }
            else if (elementType == MoleculeRef.PROTOTYPE.ElementType)
            {
                nodeLevel = SrmDocument.Level.Molecules;
            }
            else if (elementType == MoleculeGroupRef.PROTOTYPE.ElementType)
            {
                nodeLevel = SrmDocument.Level.MoleculeGroups;
            }
            else
            {
                throw new ArgumentException(string.Format(
                    ToolsUIResources.ToolService_GetSelectedElementRefNow_Unsupported_element_type___0__, elementType));
            }

            var selectedPath = mainWindow.SelectedPath;
            if (selectedPath.Length <= (int) nodeLevel)
            {
                return null;
            }
            var elementRefs = new ElementRefs(document);
            return elementRefs.GetNodeRef(selectedPath.GetPathTo((int) nodeLevel));
        }

        public static TextWriter CreateImmediateWindowTee(TextWriter capture, string header)
        {
            RequireMainWindow();
            TextWriter immediateWriter = null;
            Program.MainWindow.Invoke(() =>
            {
                Program.MainWindow.ShowImmediateWindow();
                Program.MainWindow.ImmediateWindow.WriteFresh(header);
                Program.MainWindow.ImmediateWindow.WriteLine(string.Empty);
                immediateWriter = Program.MainWindow.ImmediateWindow.Writer;
            });
            return new TeeTextWriter(capture, immediateWriter);
        }

        // Level 3: Complete UI operations - Selection

        /// <summary>
        /// Special locator string representing the insertion point at the end of the document tree.
        /// Used by GetSelection/SetSelection to round-trip the insertion node selection.
        /// </summary>
        public const string INSERT_NODE_LOCATOR = @"/Insert";

        public static SelectionInfo GetSelection()
        {
            return InvokeOnUiThread(() =>
            {
                var skylineWindow = Program.MainWindow;
                var document = skylineWindow.DocumentUI;
                var sequenceTree = skylineWindow.SequenceTree;
                var selectedPaths = sequenceTree.SelectedPaths;
                if (selectedPaths.Count == 0)
                    return new SelectionInfo { Locators = Array.Empty<string>() };

                var elementRefs = new ElementRefs(document);
                var locators = new List<string>();
                foreach (var path in selectedPaths)
                {
                    if (path.IsRoot)
                        continue;
                    if (sequenceTree.IsInsertPath(path))
                    {
                        locators.Add(INSERT_NODE_LOCATOR);
                        continue;
                    }
                    var nodeRef = elementRefs.GetNodeRef(path);
                    if (nodeRef == null)
                        continue;
                    locators.Add(nodeRef.ToString());
                }
                return new SelectionInfo { Locators = locators.ToArray() };
            });
        }

        public static void SetSelection(string elementLocatorString, string additionalLocators)
        {
            InvokeOnUiThread(() =>
            {
                var skylineWindow = Program.MainWindow;

                // Primary selection
                if (elementLocatorString == INSERT_NODE_LOCATOR)
                {
                    skylineWindow.SequenceTree.SelectedPath =
                        new IdentityPath(SequenceTree.NODE_INSERT_ID);
                }
                else
                {
                    var elementRef = ElementRefs.FromObjectReference(ElementLocator.Parse(elementLocatorString));
                    if (!IsInDocument(elementRef, skylineWindow.DocumentUI))
                        throw NoSuchElement(elementLocatorString);
                    // Full navigation (bookmark, replicate, scroll)
                    skylineWindow.SelectElement(elementRef);
                }

                // Secondary selections
                if (!string.IsNullOrEmpty(additionalLocators))
                {
                    var document = skylineWindow.DocumentUI;
                    var allPaths = new List<IdentityPath> { skylineWindow.SequenceTree.SelectedPath };
                    foreach (var line in additionalLocators.Split('\n'))
                    {
                        var trimmed = line.Trim();
                        if (string.IsNullOrEmpty(trimmed))
                            continue;
                        if (trimmed == INSERT_NODE_LOCATOR)
                        {
                            allPaths.Add(new IdentityPath(SequenceTree.NODE_INSERT_ID));
                            continue;
                        }
                        var elementRef = ElementRefs.FromObjectReference(ElementLocator.Parse(trimmed));
                        if (elementRef is NodeRef nodeRef)
                        {
                            var path = nodeRef.ToIdentityPath(document);
                            if (path == null)
                                throw NoSuchElement(trimmed);
                            allPaths.Add(path);
                        }
                    }
                    skylineWindow.SequenceTree.SelectedPaths = allPaths;
                }
            });
        }

        // Whether the element an ElementRef names is in the document. Navigation to a missing node falls back to
        // the nearest ancestor that exists, and navigation to a missing replicate or result file does nothing,
        // either of which would report success with something else selected.
        private static bool IsInDocument(ElementRef elementRef, SrmDocument document)
        {
            switch (elementRef)
            {
                case NodeRef nodeRef:
                    return nodeRef.ToIdentityPath(document) != null;
                case ReplicateRef replicateRef:
                    return replicateRef.FindChromatogramSet(document) != null;
                case ResultFileRef resultFileRef:
                    var chromatogramSet = ((ReplicateRef) resultFileRef.Parent).FindChromatogramSet(document);
                    return chromatogramSet != null && chromatogramSet.MSDataFilePaths.Any(resultFileRef.Matches);
                case ResultRef resultRef:
                    int replicateIndex = resultRef.FindReplicateIndex(document);
                    return replicateIndex >= 0 &&
                           resultRef.FindChromFileInfo(document.Settings.MeasuredResults.Chromatograms[replicateIndex]) != null &&
                           IsInDocument(resultRef.Parent, document);
                default:
                    return true;
            }
        }

        private static Exception NoSuchElement(string elementLocator)
        {
            return new ArgumentException(LlmInstruction.Format(
                @"No element in the document matches '{0}'. A modified peptide's locator includes its modifications (e.g. C[+57.021464]): take locators from skyline_get_selection or a report's Locator columns.",
                elementLocator));
        }

        public static void SetReplicate(string replicateName)
        {
            InvokeOnUiThread(() =>
            {
                var document = Program.MainWindow.DocumentUI;
                if (!document.Settings.HasResults)
                    throw new InvalidOperationException(@"Document has no results");
                var chromatograms = document.Settings.MeasuredResults.Chromatograms;
                int index = chromatograms.IndexOf(c => c.Name == replicateName);
                if (index < 0)
                    throw new ArgumentException(@"Replicate not found: " + replicateName);
                Program.MainWindow.SelectedResultsIndex = index;
            });
        }

        /// <summary>
        /// Brings up the chromatogram graph that <see cref="ShowFullScan"/> will click: the replicate's (the active one
        /// when <paramref name="replicateName"/> is null), with the precursor of <paramref name="transitionLocator"/>
        /// selected when one is given. The graph redraws a moment later, so wait for it before calling
        /// <see cref="ShowFullScan"/>.
        /// </summary>
        public static void PrepareFullScan(string replicateName, string transitionLocator)
        {
            if (replicateName != null)
                SetReplicate(replicateName);
            if (transitionLocator != null)
            {
                ParseTransitionRef(transitionLocator);
                SetSelection(transitionLocator, null);
            }
            InvokeOnUiThread(() =>
            {
                var skylineWindow = RequireMainWindow();
                if (!skylineWindow.DocumentUI.Settings.HasResults)
                    throw new InvalidOperationException(@"Document has no results");
                skylineWindow.ShowGraphChrom(skylineWindow.SelectedGraphChromName, true);
            });
        }

        /// <summary>
        /// Shows the Full-Scan graph at <paramref name="retentionTime"/> in the active replicate, as clicking its
        /// chromatogram there would, which marks the scan with the selection circle on the chromatogram. The circle
        /// is on the chromatogram of the given transition, or of the transition most intense at that time, and the
        /// graph zooms to that transition. Call on the UI thread, after <see cref="PrepareFullScan"/> and a wait
        /// for the graphs.
        /// </summary>
        public static void ShowFullScan(SkylineWindow skylineWindow, double retentionTime, string transitionLocator)
        {
            Identity transitionId = null;
            if (transitionLocator != null)
            {
                var path = ParseTransitionRef(transitionLocator).ToIdentityPath(skylineWindow.DocumentUI)
                           ?? throw NoSuchElement(transitionLocator);
                transitionId = path.Child;
            }
            string replicateName = skylineWindow.SelectedGraphChromName;
            var graphChrom = skylineWindow.GetGraphChrom(replicateName);
            if (graphChrom == null || !graphChrom.ShowFullScan(retentionTime, transitionId))
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"No chromatogram in replicate '{0}' can show a full scan at retention time {1}{2}. The time may be outside the chromatogram, the transition may not be displayed, a protein or several peptides may be selected, or the replicate may have no full-scan chromatograms (PRM, DDA, DIA or MS1 filtering). Select one precursor or peptide with skyline_set_selection and read its chromatogram with skyline_get_graph_data.",
                    replicateName, retentionTime, transitionLocator != null ? @" for " + transitionLocator : string.Empty));
            }
            // Zoomed to the transition the circle is on, the given one or the most intense, so the graph always
            // shows the m/z the circle marks. A click leaves the zoom as the user last set it.
            skylineWindow.GraphFullScan?.SetZoom(true);
        }

        /// <summary>
        /// What the Full-Scan graph shows once its scan has loaded, so the caller knows without an image: the scan's
        /// type and time, the transition the selection circle is on, and the m/z range the graph is zoomed to.
        /// Throws if the graph has no spectrum. Call on the UI thread.
        /// </summary>
        public static string DescribeFullScan(SkylineWindow skylineWindow, double retentionTime)
        {
            var graphFullScan = skylineWindow.GraphFullScan;
            var spectra = graphFullScan?.MsDataFileScanHelper.MsDataSpectra;
            if (graphFullScan == null || spectra == null || spectra.Length == 0)
            {
                throw new InvalidOperationException(LlmInstruction.Format(
                    @"The Full-Scan graph has no spectrum to show at {0} minutes: the data file has none there, or the graph was closed.",
                    retentionTime));
            }
            var scanHelper = graphFullScan.MsDataFileScanHelper;
            var xScale = graphFullScan.ZedGraphControl.GraphPane.XAxis.Scale;
            return LlmInstruction.Format(
                @"Showing the {0} scan at {1:0.00} minutes from {2}, with the selection circle on the {3} chromatogram; the graph is zoomed to m/z {4:0.0}-{5:0.0}. See it with skyline_get_form_image or skyline_get_graph_image on 'GraphFullScan:Full Scan'.",
                scanHelper.NameFromSource(scanHelper.Source), skylineWindow.SelectedScanRetentionTime,
                scanHelper.FileName, scanHelper.CurrentTransition?.Name, xScale.Min, xScale.Max);
        }

        private static TransitionRef ParseTransitionRef(string transitionLocator)
        {
            return ElementRefs.FromObjectReference(ElementLocator.Parse(transitionLocator)) as TransitionRef
                   ?? throw new ArgumentException(LlmInstruction.Format(
                       @"'{0}' is not a transition locator. Take one from a report's TransitionLocator column or from skyline_get_selection with a transition selected.",
                       transitionLocator));
        }

        public static ActionResult InvokeOnMainWindow(Action<SkylineStandaloneForm> action, CancellationToken cancellationToken)
        {
            var mainWindow = RequireMainWindow();
            return DialogWatcher.PerformAction(mainWindow, () =>
            {
                var skylineStandaloneWindow =
                    new SkylineStandaloneForm(mainWindow, mainWindow.Handle, cancellationToken);
                action(skylineStandaloneWindow);
            }, cancellationToken);
        }

        public static ActionResult InvokeOnForm(string formId, Action<StandaloneWindow> action,
            CancellationToken cancellationToken)
        {
            var window = ResolveForm(formId, cancellationToken);
            return DialogWatcher.PerformAction(window.Hwnd, () =>
            {
                action(window);
            }, cancellationToken);
        }

        // Level 3: Complete UI operations - Generic form interaction

        // Populates a ContextMenuStrip the way right-clicking the graph would: it invokes the graph's
        // ContextMenuBuilder handlers (which add the Skyline-specific items) with a point at the
        // control's center, so the correct graph pane is chosen for a multi-pane graph. The event can
        // only be raised from inside ZedGraphControl, so its backing delegate is fetched by reflection.
        internal static void PopulateGraphContextMenu(ZedGraphControl zedGraph, ContextMenuStrip menuStrip)
        {
            var field = typeof(ZedGraphControl).GetField(@"ContextMenuBuilder",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var builder = field?.GetValue(zedGraph) as ZedGraphControl.ContextMenuBuilderEventHandler;
            if (builder == null)
                throw new ArgumentException(new LlmInstruction(@"This graph has no context menu."));
            var centerPoint = new System.Drawing.Point(zedGraph.Width / 2, zedGraph.Height / 2);
            // menuStrip is the control's reused ContextMenuStrip, so it may still hold items from a previous
            // populate or a prior real right-click; empty it first (as ZedGraph's own contextMenuStrip1_Opening
            // does) before the builder repopulates it.
            menuStrip.Items.Clear();
            // A right-click shows the menu on the graph, which makes the graph its SourceControl, and some
            // builders find their graph through it (the spectrum menu adds its ion-type, charge and rank items
            // only when it finds the annotated spectrum that way). SourceControl can only be set internally.
            SetSourceControl(menuStrip, zedGraph);
            builder(zedGraph, menuStrip, centerPoint, default(ZedGraphControl.ContextMenuObjectState));
        }

        private static void SetSourceControl(ContextMenuStrip menuStrip, Control sourceControl)
        {
            var property = typeof(ContextMenuStrip).GetProperty(@"SourceControlInternal",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (property == null)
                throw new InvalidOperationException(@"ContextMenuStrip.SourceControlInternal not found");
            property.SetValue(menuStrip, sourceControl);
        }

        // Verifies the resolved element supports the action (it is the kind the action targets); the
        // interactable gate is applied later by UiAction.Invoke. Returns the element; throws a clear error
        // (listing the element's actions) if the action does not apply.
        internal static UiElement RequireAction(UiElement element, UiAction action)
        {
            if (!action.AppliesTo(element))
                throw new ArgumentException(LlmInstruction.Format(
                    @"The control '{0}' does not support the action '{1}'. It supports: {2}.",
                    element.Label ?? element.Name, action.SnakeCaseName,
                    string.Join(@", ", element.SupportedActions.Select(a => a.SnakeCaseName))));
            return element;
        }

        // Resolves a UiElementPath to the single element it refers to, given the already-resolved
        // <paramref name="root"/> form (the FormElement or NativeDialog the path's root segment names -- the
        // caller resolves it from that segment's Text, e.g. with path.GetRoot()). Each non-root segment names
        // a child of the element its Parent resolves to, by Index (its position in the parent's child list),
        // Text (its visible label), and/or Type -- every property that is set must match.
        internal static UiElement ResolvePath(UiElementPath path, UiElement root)
        {
            if (path == null)
                throw new ArgumentException(new LlmInstruction(@"A path is required."));

            UiElement element;
            if (path.Parent == null)
            {
                // The root segment names a form (the caller resolved it), so its Type must be "Form" or unset.
                if (!string.IsNullOrEmpty(path.Type) && !string.Equals(path.Type, @"Form", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException(LlmInstruction.Format(
                        @"The root of a path must be a form (Type 'Form' or unset), not '{0}'.", path.Type));
                element = root;
            }
            else
            {
                element = ResolvePath(path.Parent, root).GetChild(path);
            }
            // Record the resolved element's own path, so its get_children parents the controls it lists.
            element.Path = path;
            return element;
        }

        // Level 3: Complete UI operations - Graphs

        /// <summary>Every window a connector caller can address, as the FormInfo the get_open_forms verb reports --
        /// the same set <see cref="FindFormById"/> matches an id against, so a form that is listed here can always
        /// be resolved.
        ///
        /// <para>Normally ONE trip to the main window describes them all: every form lives on its thread, so from
        /// there each can report itself in full. Describing each form through ITS OWN window instead would post a
        /// message to a window that may be closing -- and a destroyed window drops the message, so the read would
        /// never return.</para>
        ///
        /// <para>UNLESS a window belongs to another thread. Skyline shows exactly one such window: the
        /// BackgroundThreadLongWaitDlg that LongOperationRunner puts up for a long grid paste -- and it runs the WORK
        /// on the main thread and only the DIALOG on a thread of its own, so the main thread is busy and not pumping.
        /// The trip would never come back, and the caller would be unable to see the very dialog that would let it
        /// cancel. So when a window comes from another thread, take no trip: describe each window from here, and the
        /// caller gets what can be read from any thread (no DockState, HasGraph or DetailedMessage) and, crucially,
        /// the dialog.</para></summary>
        public static FormInfo[] GetOpenForms(CancellationToken cancellationToken = default)
        {
            // Walked once, and kept in the order it came back (Z-order, topmost first -- load-bearing; see ResolveForm).
            var topLevelWindows = StandaloneWindow.GetTopLevelWindows(cancellationToken).ToList();
            FormInfo[] openForms = null;
            var asyncResult = Program.MainWindow?.BeginInvoke(() =>
            {
                openForms = topLevelWindows.Concat(GetDockedForms(cancellationToken))
                    .Select(form => form.GetFormInfo()).ToArray();
            });
            if (true == asyncResult?.AsyncWaitHandle.WaitOne(MAIN_THREAD_TIMEOUT_MILLIS))
            {
                Assume.IsNotNull(openForms);
                return openForms;
            }
            return topLevelWindows.Select(form => form.GetFormInfo()).ToArray();
        }

        // How long to give the main thread to describe the forms before describing them here instead. A thread that is
        // pumping runs the work at once; one that has not in this long is busy with something long.
        private const int MAIN_THREAD_TIMEOUT_MILLIS = 2000;

        /// <summary>Resolves a formId to the window it addresses -- a managed form (StandaloneForm) or a native
        /// dialog (NativeDialog), so no verb special-cases a native dialog. Throws if no open window has the id.
        ///
        /// <para>An id can name more than one open window: a file dialog's message box carries the file dialog's own
        /// caption, so both are "Dialog:Save As" (see <see cref="NativeDialog.DialogTypeName"/>). The TOPMOST wins --
        /// which is the box, the one actually in the way and the one a user would have to deal with first. That falls
        /// out of the enumeration: EnumWindows walks top-level windows in Z-ORDER, topmost first, so the first match
        /// is the topmost. Load-bearing, so do not reorder these walks.</para>
        ///
        /// <para>Built with the CANCELLATION OF THE REQUEST that asked for it, so every marshal and wait the
        /// returned element (and the tree under it) makes can be abandoned when that client disconnects. The token
        /// comes from the JsonToolServer verb serving the request; in-process callers pass None.</para>
        ///
        /// <para>A native dialog with the id that is open but not ready to be driven is WAITED for, not reported
        /// missing. The shell can lay a file dialog out again after it has been shown and reported, and while it
        /// does, <see cref="NativeDialog.Create"/> rejects it. A caller holding an id it was just given would
        /// otherwise be told the dialog is gone. The wait ends when the dialog is ready, when it closes, when the
        /// request is cancelled, or after <see cref="NATIVE_DIALOG_READY_TIMEOUT_MILLIS"/>.</para></summary>
        public static StandaloneWindow ResolveForm(string formId, CancellationToken cancellationToken)
        {
            ValidateFormIdFormat(formId);
            var window = TryResolveForm(formId, cancellationToken);
            if (window == null)
            {
                // Never wait on the main window's thread: that is the thread that lays the dialog out.
                bool canWait = Program.MainWindow == null || Program.MainWindow.InvokeRequired;
                if (!canWait || !NativeDialog.IsAnyOpenWithId(formId))
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Form not found: {0}. Use skyline_get_open_forms to see available forms.",
                        formId));
                }
                window = WaitForNativeDialog(formId, cancellationToken);
            }
            // The form is the root of its path; record it so get_controls parents the controls onto it. A plain field
            // set, so no UI-thread marshal is needed.
            window.Path = new UiElementPath(null, formId, null, @"Form");
            return window;
        }

        // How long ResolveForm waits for a native dialog that is open but not yet ready to be driven, and how often
        // it looks again.
        private const int NATIVE_DIALOG_READY_TIMEOUT_MILLIS = 10000;
        private const int NATIVE_DIALOG_READY_POLL_MILLIS = 30;

        // The window the id names, or null when no window that can be driven has it.
        private static StandaloneWindow TryResolveForm(string formId, CancellationToken cancellationToken)
        {
            foreach (var dialog in NativeDialog.GetOpenDialogs(cancellationToken))   // topmost first
            {
                if (dialog.FormId == formId)
                    return dialog;
            }
            // Otherwise the window the id names, already built (with its handle) by FindFormById. It can still be a
            // native dialog: this walk enumerates both, and a dialog the shell finishes bringing up between the two
            // walks lands here.
            return FindFormById(formId, cancellationToken);
        }

        // Waits for the native dialog with the id, which is open, to be ready to drive. Only the native dialogs are
        // walked: the window is known to be one, and the full search would take a trip to the main window each time.
        private static StandaloneWindow WaitForNativeDialog(string formId, CancellationToken cancellationToken)
        {
            var stopwatch = Stopwatch.StartNew();
            while (true)
            {
                cancellationToken.WaitHandle.WaitOne(NATIVE_DIALOG_READY_POLL_MILLIS);
                cancellationToken.ThrowIfCancellationRequested();
                var dialog = NativeDialog.GetOpenDialogs(cancellationToken)   // topmost first
                    .FirstOrDefault(d => d.FormId == formId);
                if (dialog != null)
                    return dialog;
                if (!NativeDialog.IsAnyOpenWithId(formId))
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Form not found: {0}. Use skyline_get_open_forms to see available forms.",
                        formId));
                }
                if (stopwatch.ElapsedMilliseconds >= NATIVE_DIALOG_READY_TIMEOUT_MILLIS)
                {
                    throw new InvalidOperationException(LlmInstruction.Format(
                        @"The native dialog {0} is open but did not become ready to use within {1} seconds.",
                        formId, NATIVE_DIALOG_READY_TIMEOUT_MILLIS / 1000));
                }
            }
        }

        private const string FORM_FILE_PREFIX = @"skyline-form";

        // LLM-facing instruction text for the form-image permission states.
        // Wrapped in LlmInstruction so the type makes the not-translated
        // contract explicit, and exposed as fields so tests can assert against
        // the canonical value instead of a brittle English substring
        // (see CRITICAL-RULES.md on translation-proof tests).
        public static readonly LlmInstruction LLM_MSG_SCREEN_CAPTURE_DENIED =
            new LlmInstruction(@"Screen capture denied by user.");
        public static readonly LlmInstruction LLM_MSG_SCREEN_CAPTURE_PERMISSION_REQUIRED =
            new LlmInstruction(@"Screen capture permission required. A confirmation dialog is now open in Skyline; ask the user to grant or deny it, then call this tool again. This is the documented two-phase handshake, not an error.");
        public static readonly LlmInstruction LLM_MSG_SCREEN_CAPTURE_UNAVAILABLE =
            new LlmInstruction(@"Screen capture is not available. The desktop session may be disconnected (e.g. Docker container, disconnected Remote Desktop, or locked workstation). Reconnect the desktop session and try again.");

        public static string GetFormImage(string formId, string filePath, CancellationToken cancellationToken = default(CancellationToken))
        {
            ValidateFormIdFormat(formId);
            // ResolveForm throws "form not found" before any permission prompt, so a bad id never prompts.
            var form = ResolveForm(formId, cancellationToken);
            string denial = CheckScreenCaptureAvailability();
            if (denial != null)
                return denial;
            // The form captures itself in its own thread context (a managed form on the UI thread, from the
            // screen or rendered off-screen; a native dialog by window handle on this thread).
            using (var bitmap = form.CaptureImage())
            {
                if (bitmap == null)
                    return LLM_MSG_SCREEN_CAPTURE_UNAVAILABLE;
                filePath = filePath ?? GetMcpTmpFilePath(FORM_FILE_PREFIX, form.Title, EXT_PNG);
                DirectoryEx.CreateForFilePath(filePath);
                bitmap.Save(filePath, ImageFormat.Png);
            }
            return filePath.ToForwardSlashPath();
        }

        public static ImageBytesMetadata GetFormImageBytes(string formId, CancellationToken cancellationToken = default(CancellationToken))
        {
            ValidateFormIdFormat(formId);
            var form = ResolveForm(formId, cancellationToken);
            string denial = CheckScreenCaptureAvailability();
            if (denial != null)
            {
                // Permission denied, pending, or with no window to ask from: return a structured Message instead
                // of bytes. The wrapper emits Message as plain text content (no error flag) so the response shape
                // matches what the legacy file-based path returned for the same condition.
                return new ImageBytesMetadata { Message = denial };
            }
            using (var bitmap = form.CaptureImage())
            {
                if (bitmap == null)
                    return new ImageBytesMetadata { Message = LLM_MSG_SCREEN_CAPTURE_UNAVAILABLE };
                return new ImageBytesMetadata
                {
                    Data = BitmapToPngBytes(bitmap),
                    FilePath = GetMcpTmpFilePath(FORM_FILE_PREFIX, form.Title, EXT_PNG).ToForwardSlashPath(),
                    MimeType = MIME_TYPE_PNG
                };
            }
        }

        // Captures a screenshot of a native window (e.g. the Open/Save file dialog) by its handle, on the
        // calling (pipe) thread -- the capture is a screen copy and must not marshal to the UI thread, which
        // may be blocked in the dialog's modal loop. GetWindowRect returns logical coordinates, scaled to
        // physical pixels to match the screen copy (the same convention as ScreenCapture.GetForeignWindowRects).
        internal static System.Drawing.Bitmap CaptureNativeWindow(IntPtr windowHandle)
        {
            User32.SetForegroundWindow(windowHandle);
            return CaptureWindowRect(windowHandle);
        }

        // The screen copy alone, for a window that must not be activated to be captured: a tip is topmost already,
        // and activating it deactivates the window it belongs to, which takes the tip down (and closes a pick list).
        internal static System.Drawing.Bitmap CaptureWindowRect(IntPtr windowHandle)
        {
            var rect = new User32.RECT();
            User32.GetWindowRect(windowHandle, ref rect);
            var screenRect = rect.Rectangle * ScreenCapture.GetScalingFactor();
            return ScreenCapture.CaptureScreen(screenRect);
        }

        // Returns null when screen capture can proceed, or the LLM-facing
        // denial / pending / unavailable message that the form-image
        // tools should return to the caller without attempting capture.
        // Called from the pipe thread (no Invoke marshal) so a Pending or
        // Denied response does not pay the UI-thread round trip. A missing
        // desktop is not checked here: a managed form is rendered off-screen
        // instead (throwing if it cannot be), and a native dialog's
        // CaptureImage returns null.
        private static string CheckScreenCaptureAvailability()
        {
            switch (ScreenCapture.EnsurePermission())
            {
                case PermissionResult.denied:
                    return LLM_MSG_SCREEN_CAPTURE_DENIED;
                case PermissionResult.pending:
                    return LLM_MSG_SCREEN_CAPTURE_PERMISSION_REQUIRED;
                case PermissionResult.unavailable:
                    return LLM_MSG_SCREEN_CAPTURE_UNAVAILABLE;
            }
            return null;
        }

        // Cheap formId well-formedness check that runs on the pipe thread,
        // before the screen-capture permission prompt fires. Catching obviously
        // bad input here avoids interrupting the user with a permission dialog
        // for a request that can never succeed.
        private static void ValidateFormIdFormat(string formId)
        {
            if (formId == null || formId.IndexOf(':') < 0)
            {
                throw new ArgumentException(LlmInstruction.Format(
                    @"Invalid form ID format: {0}. Expected 'TypeName:Title'. Use skyline_get_open_forms to get valid IDs.",
                    formId ?? string.Empty));
            }
        }

        internal const string MIME_TYPE_PNG = @"image/png";

        internal static byte[] BitmapToPngBytes(System.Drawing.Bitmap bitmap)
        {
            using (var memory = new MemoryStream())
            {
                bitmap.Save(memory, ImageFormat.Png);
                return memory.ToArray();
            }
        }

        // Private helpers - Graph support

        /// <summary>
        /// Returns the display title for a form, used both in GetOpenForms output
        /// and in FindFormById matching.
        /// </summary>
        internal static string GetFormTitle(Form form, IntPtr hwnd = default(IntPtr))
        {
            // ANOTHER thread owns this form: do not read Text, and do not read Handle either. Control.Text SENDS
            // WM_GETTEXT to the owning thread and waits for it to pump -- and a form is owned by another thread
            // exactly when a BackgroundThreadLongWaitDlg is up, which is when the MAIN thread is busy and NOT pumping,
            // so reading the main window's title (or any other form's) would never come back. (Reading Handle is no
            // better: its getter throws when the cross-thread check is on.) Go to the handle the caller already has:
            // User32.GetWindowTextNoBlock reads another thread's window rather than asking it, so it cannot wait. For a
            // top-level form the caption IS its Text, so the title -- and the id built from it -- are the same either way.
            if (form.InvokeRequired)
            {
                var caption = hwnd != IntPtr.Zero ? User32.GetWindowTextNoBlock(hwnd) : null;
                return !string.IsNullOrEmpty(caption) ? caption : form.GetType().Name;
            }
            if (form is DockableFormEx dockable)
                return !string.IsNullOrEmpty(dockable.Text) ? dockable.Text
                    : !string.IsNullOrEmpty(dockable.TabText) ? dockable.TabText
                    : dockable.GetType().Name;
            return !string.IsNullOrEmpty(form.Text) ? form.Text : form.GetType().Name;
        }

        /// <summary>
        /// Builds a stable form identifier from type name and title. Pass the form's handle when it is already in
        /// hand: the title of a form owned by another thread can only be read from it (see GetFormTitle).
        /// </summary>
        internal static string GetFormId(Form form, IntPtr hwnd = default(IntPtr))
        {
            return form.GetType().Name + @":" + GetFormTitle(form, hwnd);
        }

        internal static ZedGraphControl TryGetZedGraphControl(DockableFormEx form)
        {
            // Use reflection to find any public property that returns ZedGraphControl,
            // so that new graph forms are automatically supported.
            foreach (var prop in form.GetType().GetProperties())
            {
                if (typeof(ZedGraphControl).IsAssignableFrom(prop.PropertyType) && prop.GetIndexParameters().Length == 0)
                    return prop.GetValue(form) as ZedGraphControl;
            }
            return null;
        }

        // The forms docked in the main Skyline window, each as a FormElement, or empty when the main window is not
        // up. Callable from any thread: the docked forms are child windows read through the main window's DockPanel,
        // which must be on its UI thread, so this Invokes the read (and the FormElement construction, which captures
        // each handle) onto that thread. Hidden/unknown-state docked forms are skipped (not on screen).
        private static IList<StandaloneWindow> GetDockedForms(CancellationToken cancellationToken)
        {
            Assume.IsNotNull(Program.MainWindow);
            Assume.IsFalse(Program.MainWindow.InvokeRequired);
            var result = new List<StandaloneWindow>();
            foreach (var form in Program.MainWindow.DockPanel.Contents.OfType<DockableFormEx>())
            {
                var dockState = form.DockState;
                if (dockState == DockState.Hidden || dockState == DockState.Unknown)
                    continue;
                var window = StandaloneWindow.NewStandaloneWindow(form.Handle, cancellationToken);
                if (window != null)
                    result.Add(window);
            }
            return result;
        }

        /// <summary>
        /// Finds a window by its TypeName:Title identifier -- the main window, a form docked in it, an open dialog,
        /// or a native one -- already built, with its window handle captured. Matches the same set
        /// <see cref="GetOpenForms"/> reports, and may be called from any thread. Null when none has the id.
        /// </summary>
        private static StandaloneWindow FindFormById(string formId, CancellationToken cancellationToken)
        {
            // The top-level windows are enumerated from here, off any thread, and that is the whole search for all but
            // a docked form. It matters that this takes NO trip to the main window: the one window Skyline shows on a
            // thread of its own -- the BackgroundThreadLongWaitDlg over a long grid paste -- is up precisely while the
            // main thread is busy doing that paste, and a trip through it would never come back (see GetOpenForms).
            var window = GetFormWithId(StandaloneWindow.GetTopLevelWindows(cancellationToken), formId);
            if (window == null && Program.MainWindow != null)
            {
                // Not a top-level window, so it can only be one docked in the main window -- which can only be read on
                // the main window's thread. Plain Invoke: that thread pumps whenever it is busy for long, so this gets
                // dispatched, and there is nothing here worth the dialog-watch.
                Program.MainWindow.Invoke(new Action(() =>
                    window = GetFormWithId(GetDockedForms(cancellationToken), formId)));
            }
            return window;
        }

        private static StandaloneWindow GetFormWithId(IEnumerable<StandaloneWindow> windows, string formId)
        {
            return windows.FirstOrDefault(window => window.FormId == formId);
        }

        /// <summary>
        /// Returns the shared MCP temp directory, creating it if needed.
        /// Respects the SKYLINE_MCP_TMP_DIR environment variable.
        /// </summary>
        public static string GetMcpTmpDir()
        {
            string tmpDir = Environment.GetEnvironmentVariable(@"SKYLINE_MCP_TMP_DIR");
            if (string.IsNullOrEmpty(tmpDir))
            {
                tmpDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Skyline", @"mcp", @"tmp");
            }
            Directory.CreateDirectory(tmpDir);
            return tmpDir;
        }

        /// <summary>
        /// Generates a timestamped file path in the MCP temp directory.
        /// Format: {prefix}-{sanitized_title}-{yyyyMMdd-HHmmss}{extension}
        /// </summary>
        public static string GetMcpTmpFilePath(string prefix, string title, string extension)
        {
            string safe = Regex.Replace(title ?? string.Empty, @"[^\w\-. ]", @"_").Trim();
            if (safe.Length > 50) safe = safe.Substring(0, 50);
            string timestamp = DateTime.Now.ToString(@"yyyyMMdd-HHmmss");
            return Path.Combine(GetMcpTmpDir(),
                string.Format(@"{0}-{1}-{2}{3}", prefix, safe, timestamp, extension));
        }
    }
}

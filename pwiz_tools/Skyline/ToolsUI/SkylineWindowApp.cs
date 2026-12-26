/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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

using pwiz.Skyline.UtilUI;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using SkylineTool;
using ZedGraph;
using pwiz.Common.DataBinding.Controls.Editor;
using pwiz.Skyline.Controls.Databinding.AuditLog;
using pwiz.Skyline.Controls.Graphs;
using pwiz.Skyline.EditUI;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util.Extensions;
using Label = ZedGraph.Label;

namespace pwiz.Skyline.ToolsUI
{
    /// <summary>
    /// The WinForms Skyline as <see cref="ISkylineApp"/> sees it: its main window and the forms it shows. What
    /// it does waits out any dialog it opens through the same watch the JSON tool service uses, and stops when
    /// <see cref="_cancellationToken"/> is cancelled.
    /// </summary>
    public sealed class SkylineWindowApp : ISkylineApp
    {
        private const int IMPORT_WINDOW_WAIT_MILLIS = 60 * 1000;
        private const int IMPORT_WINDOW_POLL_MILLIS = 50;

        private readonly CancellationToken _cancellationToken;

        public SkylineWindowApp(CancellationToken cancellationToken = default)
        {
            _cancellationToken = cancellationToken;
        }

        private static SkylineWindow Window => JsonUiService.RequireMainWindow();

        public SrmDocument Document => Program.MainWindow?.Document;

        public string DocumentFilePath => JsonUiService.GetDocumentPath();

        public SrmDocument.DOCUMENT_TYPE ModeUI
        {
            get => JsonUiService.InvokeOnUiThread(() => Window.ModeUI);
            set => JsonUiService.InvokeOnUiThread(() => Window.SetUIMode(value));
        }

        public bool Dirty => JsonUiService.InvokeOnUiThread(() => Window.Dirty);

        public bool IsDocumentLoaded => JsonUiService.InvokeOnUiThread(() => Window.DocumentUI.IsLoaded);

        public void NewDocument()
        {
            JsonUiService.InvokeOnUiThread(() => Window.NewDocument(true));
        }

        public void OpenDocument(string path)
        {
            // As File > Open does: a shared .sky.zip is extracted, then the document it holds opened
            if (!JsonUiService.InvokeOnUiThread(() => Window.OpenDocumentFilePath(path)))
                throw new InvalidOperationException(LlmInstruction.Format(@"Failed to open {0}.", path));
        }

        public void SaveDocument(string path)
        {
            if (!JsonUiService.InvokeOnUiThread(() => Window.SaveDocument(path)))
                throw new InvalidOperationException(LlmInstruction.Format(@"Failed to save {0}.", path));
        }

        public void ModifyDocument(string description, Func<SrmDocument, SrmDocument> act,
            Func<SrmDocumentPair, AuditLogEntry> logFunc)
        {
            JsonUiService.InvokeOnUiThread(() => Window.ModifyDocument(description, act, logFunc));
        }

        // Read on the UI thread: the undo manager's stacks are not safe to enumerate from another
        public IList<string> UndoDescriptions =>
            JsonUiService.InvokeOnUiThread(() => Window.GetUndoManager().UndoDescriptions.ToList());

        public IList<string> RedoDescriptions =>
            JsonUiService.InvokeOnUiThread(() => Window.GetUndoManager().RedoDescriptions.ToList());

        public void UndoRedo(int position)
        {
            DialogWatcher.EnsureCompleted(JsonUiService.InvokeOnMainWindow(
                mainWindow => mainWindow.SetUndoRedoPosition(position), _cancellationToken));
        }

        public IdentityPath SelectedPath
        {
            get => JsonUiService.InvokeOnUiThread(() => Window.SelectedPath);
            set => JsonUiService.InvokeOnUiThread(() => Window.SelectedPath = value);
        }

        public IList<IdentityPath> SelectedPaths
        {
            get => JsonUiService.InvokeOnUiThread(() => Window.SequenceTree.SelectedPaths.ToList());
            set => JsonUiService.InvokeOnUiThread(() =>
            {
                // The first is the node a user clicks, the rest are Ctrl+clicked
                Window.SelectedPath = value.FirstOrDefault();
                Window.SequenceTree.SelectedPaths = value.ToList();
            });
        }

        public int SelectedResultsIndex
        {
            get => JsonUiService.InvokeOnUiThread(() => Window.SelectedResultsIndex);
            set => JsonUiService.InvokeOnUiThread(() => Window.SelectedResultsIndex = value);
        }

        public IUiWindow MainWindow => GetWindow(JsonUiService.InvokeOnUiThread(() => JsonUiService.GetFormId(Window)));

        public IList<IUiWindow> OpenWindows =>
            JsonUiService.GetOpenWindows(_cancellationToken)
                .Select(window => (IUiWindow)new WinFormsUiWindow(window.Value.Id, _cancellationToken, window.Value, window.Key as StandaloneForm)).ToList();

        public IUiWindow GetWindow(string formId) => new WinFormsUiWindow(formId, _cancellationToken);

        public ActionResult ClickMainMenuItem(string menuPath)
        {
            return JsonUiService.InvokeOnMainWindow(mainWindow => mainWindow.MainMenuStrip.ClickMenuItemNow(menuPath),
                _cancellationToken);
        }

        public void ShowFullScan(double retentionTime, IdentityPath transitionPath)
        {
            var window = JsonUiService.InvokeOnUiThread(() =>
            {
                Window.ShowGraphChrom(Window.SelectedGraphChromName, true);
                return Window;
            });
            DialogWatcher.EnsureCompleted(DialogWatcher.WaitUntil(window,
                () => !JsonToolServer.IsChromatogramUpdatePending(window), _cancellationToken));
            DialogWatcher.EnsureCompleted(DialogWatcher.PerformAction(window, () =>
            {
                var graphChrom = window.GetGraphChrom(window.SelectedGraphChromName);
                if (graphChrom == null || !graphChrom.ShowFullScan(retentionTime, transitionPath?.Child))
                {
                    throw new ArgumentException(string.Format(
                        @"No chromatogram shown in the chosen replicate can show a full scan at retention time {0}.", retentionTime));
                }
            }, _cancellationToken));
            DialogWatcher.EnsureCompleted(DialogWatcher.WaitUntil(window,
                () => window.GraphFullScan?.IsComplete != false && !JsonToolServer.IsChromatogramUpdatePending(window), _cancellationToken));
        }

        public void FreezeImportProgress(ImportProgressFreeze freeze)
        {
            // The window opens once the import has started, which may be after this returns
            ActionUtil.RunAsync(() =>
            {
                var stopwatch = Stopwatch.StartNew();
                AllChromatogramsGraph importingResultsWindow;
                while ((importingResultsWindow = JsonUiService.InvokeOnUiThread(() => Window.ImportingResultsWindow)) == null)
                {
                    if (stopwatch.ElapsedMilliseconds > IMPORT_WINDOW_WAIT_MILLIS || _cancellationToken.IsCancellationRequested)
                        return;
                    Thread.Sleep(IMPORT_WINDOW_POLL_MILLIS);
                }
                JsonUiService.InvokeOnUiThread(() => importingResultsWindow.SetFrozenProgress(freeze.TotalProgress,
                    freeze.ElapsedTime, null, freeze.GraphIntensityMax, new Dictionary<string, int>(freeze.FileProgress)));
            }, @"Freeze import progress");
        }

        public bool IsImportProgressFrozen =>
            JsonUiService.InvokeOnUiThread(() => Window.ImportingResultsWindow?.IsReadyForScreenshot() ?? false);

        public void ReleaseImportProgress()
        {
            JsonUiService.InvokeOnUiThread(() => Window.ImportingResultsWindow?.ReleaseFrozenProgress());
        }
    }

    /// <summary>
    /// A form, docked or not, or a native dialog, found by its form id each time it is acted on, as the JSON tool
    /// service has always found them.
    /// </summary>
    internal sealed class WinFormsUiWindow : IUiWindow
    {
        // How long a grid read waits for its report to run, and how often it looks
        private const int REPORT_TIMEOUT_MILLIS = 20000;
        private const int REPORT_POLL_MILLIS = 100;

        private readonly CancellationToken _cancellationToken;
        // What the form was when it was listed, if it was
        private readonly FormInfo _listed;

        public WinFormsUiWindow(string formId, CancellationToken cancellationToken, FormInfo listed = null, StandaloneForm form = null)
        {
            FormId = formId;
            _cancellationToken = cancellationToken;
            _listed = listed;
            _form = form;
            // The form is the root of the path of each of its controls, as ResolveForm records it
            if (form != null)
                form.Path = new UiElementPath(null, formId, null, @"Form");
        }

        public string FormId { get; }

        // The form listed or last found with the id. Its title, which is part of its id, can change while it is open: the
        // Document Grid takes the name of its report once the report is ready.
        private StandaloneForm _form;

        private StandaloneWindow Resolve()
        {
            if (_form is { Form: { IsDisposed: false } })
            {
                var found = JsonUiService.TryResolveForm(FormId, _cancellationToken);
                if (found == null || found is StandaloneForm foundForm && ReferenceEquals(foundForm.Form, _form.Form))
                    return _form;
            }
            var window = JsonUiService.ResolveForm(FormId, _cancellationToken);
            _form = window as StandaloneForm;
            return window;
        }

        // Described on the main thread, as GetOpenForms describes every form: off it, only the identifying
        // fields are filled in, and HasGraph is false even for a graph
        public FormInfo GetFormInfo()
        {
            if (_listed != null)
                return _listed;
            var window = Resolve();
            return JsonUiService.InvokeOnUiThread(() => window.GetFormInfo());
        }

        public ControlInfo[] GetControls() => Resolve().GetControls();

        public byte[] GetImage()
        {
            // The window captures itself in its own thread context, as it does for GetFormImage
            using (var bitmap = Resolve().CaptureImage())
            {
                if (bitmap == null)
                    throw new InvalidOperationException(JsonUiService.LLM_MSG_SCREEN_CAPTURE_UNAVAILABLE);
                return JsonUiService.BitmapToPngBytes(bitmap);
            }
        }

        public byte[] GetImage(int width, int height)
        {
            // The WinForms tutorial tests take their screenshots with the layouts they restore
            throw new NotSupportedException(@"A WinForms window is captured at the size it is shown at.");
        }

        public byte[] GetImageWithMenu(string control, string menuPath, int width, int height)
        {
            // The WinForms tutorial tests take their screenshots of open menus themselves
            throw new NotSupportedException(@"A WinForms window is captured without its menus.");
        }

        public byte[] GetControlImage(string controlId)
        {
            throw new NotSupportedException(@"A WinForms window is captured whole.");
        }

        public byte[] GetTargetTipImage(IdentityPath path)
        {
            throw new NotSupportedException(@"A WinForms data tip is not captured.");
        }

        public ActionResult DragTarget(IdentityPath path, IdentityPath targetPath)
        {
            throw new NotSupportedException(@"Drag and drop in the WinForms Targets tree is not automated.");
        }

        public ActionResult DockAtEdge(string edge)
        {
            throw new NotSupportedException(@"A WinForms panel is docked by restoring a layout.");
        }

        public ActionResult DockBeside(string otherFormId, string side)
        {
            throw new NotSupportedException(@"A WinForms panel is docked by restoring a layout.");
        }

        public ActionResult DragGraphXAxis(double xMin, double xMax)
        {
            throw new NotSupportedException(@"A drag beneath the axis of a WinForms graph is not automated.");
        }

        public ActionResult ClickPeakLabel(double time)
        {
            // The labels are there once the graph is up to date and drawn
            GetGraphPanes();
            return InvokeOnForm(form =>
            {
                var graph = (Controls.Graphs.GraphChromatogram) form.Form;
                var peakTime = graph.FindAnnotatedPeakRetentionTime(time, out var nodeGroup, out var nodeTran);
                if (peakTime.IsZero)
                    throw new InvalidOperationException(@"The graph of the form " + FormId + @" labels no peak at " + time + @".");
                graph.FirePickedPeak(nodeGroup, nodeTran, peakTime);
            });
        }

        public ActionResult ZoomGraphX(double xMin, double xMax)
        {
            var form = (StandaloneForm) Resolve();
            var bounds = new SkylineTool.Rectangle { Left = xMin, Right = xMax };
            return JsonUiService.InvokeOnUiThread(() =>
            {
                UiActions.ZoomGraphTo.InvokeNow(form.FindGraph(), bounds);
                return new ActionResult { Completed = true };
            });
        }

        public IList<string> GetTexts()
        {
            IList<string> texts = null;
            DialogWatcher.EnsureCompleted(InvokeOnForm(form =>
            {
                var labels = new List<System.Windows.Forms.Label>();
                AddVisibleLabels(form.Form, labels);
                texts = labels.Where(label => !string.IsNullOrEmpty(label.Text))
                    .Select(label => new { label.Text, Location = form.Form.PointToClient(label.PointToScreen(System.Drawing.Point.Empty)) })
                    .OrderBy(label => label.Location.Y).ThenBy(label => label.Location.X)
                    .Select(label => label.Text).ToList();
            }));
            return texts;
        }

        private static void AddVisibleLabels(System.Windows.Forms.Control parent, List<System.Windows.Forms.Label> labels)
        {
            foreach (System.Windows.Forms.Control control in parent.Controls)
            {
                if (!control.Visible)
                    continue;
                if (control is System.Windows.Forms.Label label)
                    labels.Add(label);
                else
                    AddVisibleLabels(control, labels);
            }
        }

        public IList<GraphPaneInfo> GetGraphPanes()
        {
            // As a user waits for the graph to draw what the document and selection now ask of it
            WhenFormReady(form => form.IsGraphComplete && !(Program.MainWindow?.IsGraphUpdatePending ?? false));
            IList<GraphPaneInfo> panes = null;
            DialogWatcher.EnsureCompleted(InvokeOnForm(form =>
            {
                var masterPane = form.FindGraph().Control.MasterPane;
                // Some panes add their labels only while drawing, and a window off the screen is never painted
                if (masterPane.Rect.Width >= 1 && masterPane.Rect.Height >= 1)
                    masterPane.GetImage().Dispose();
                panes = masterPane.PaneList.Select(DescribePane).ToList();
                // A title above all of the panes, as the full scan graph's
                if (panes.Count > 0 && string.IsNullOrEmpty(panes[0].Title))
                    panes[0].Title = VisibleText(masterPane.Title);
            }));
            return panes;
        }

        private static GraphPaneInfo DescribePane(GraphPane pane)
        {
            return new GraphPaneInfo
            {
                Title = VisibleText(pane.Title),
                XAxisTitle = VisibleText(pane.XAxis.Title),
                YAxisTitle = VisibleText(pane.YAxis.Title),
                Curves = pane.CurveList.Where(curve => curve.IsVisible).Select(curve =>
                {
                    var points = Enumerable.Range(0, curve.Points.Count).Select(i => curve.Points[i]).ToList();
                    return new GraphCurveInfo
                    {
                        Label = curve.Label.Text ?? string.Empty,
                        X = points.Select(point => point.X).ToList(),
                        Y = points.Select(point => point.Y).ToList()
                    };
                }).ToList(),
                Labels = pane.CurveList.Select(curve => curve.Tag).OfType<SpectrumGraphItem>().SelectMany(item => item.IonLabels)
                    .Union(pane.GraphObjList.OfType<TextObj>().Where(text => text.IsVisible).Select(text => text.Text)).ToList()
            };
        }

        private static string VisibleText(Label label) => label.IsVisible ? label.Text ?? string.Empty : string.Empty;

        public ActionResult ClickButton(string button)
        {
            var window = Resolve();
            WaitUntilReadyForClick(window);
            return window.ClickButton(button);
        }

        public ActionResult SetValue(string controlId, string value) => Resolve().SetValue(controlId, value);

        public string GetValue(string controlId) => Resolve().GetFormValue(controlId);

        public ActionResult SendKeyStroke(string controlId, string keyStroke)
        {
            var window = Resolve();
            return window.PerformAction(() => UiActions.SendKeyStroke.InvokeNow(window.FindElement(controlId ?? string.Empty, UiActions.SendKeyStroke), keyStroke));
        }

        public ActionResult SendText(string controlId, string text)
        {
            var window = Resolve();
            return window.PerformAction(() => UiActions.SendText.InvokeNow(window.FindElement(controlId ?? string.Empty, UiActions.SendText), text));
        }

        public string[] GetOptions(string controlId)
        {
            // A graph's lists, as the spectra of Library Match, are there once it shows the current selection
            if (Resolve() is StandaloneForm { Form: IUpdatesAsynchronously })
                WhenFormReady(_ => !(Program.MainWindow?.IsGraphUpdatePending ?? false));
            return Resolve().GetOptions(controlId);
        }

        public ActionResult CheckItem(string controlId, string item, bool isChecked)
        {
            var action = isChecked ? UiActions.CheckItem : UiActions.UncheckItem;
            var window = Resolve();
            return window.PerformAction(() => action.InvokeNow(window.FindElement(controlId ?? string.Empty, action), item));
        }

        public ActionResult ClickMenuItem(string control, string menuPath)
        {
            // A column's menu is there once the report shows its columns, as a user sees them
            if (!string.IsNullOrEmpty(control))
                WhenFormReady(form => form.AreGridsComplete);
            // A graph's menu offers what its data allows once the graph has computed it, as a user sees it drawn
            WhenFormReady(form => form.IsGraphComplete);
            return InvokeOnForm(form =>
            {
                // Which menu is meant follows from what "control" names, and MainToolStrip is exactly that dispatch:
                // the form itself gives its menu bar (else its first toolbar, else its right-click menu), a toolstrip
                // gives itself, a toolbar or menu item gives the menu it drops down, a column's caption gives the
                // menu a click on the column's header shows, and any other control gives its right-click menu --
                // the only menu it has. Look the control up by GetChildren, not Click: what OWNS a menu (a grid, a
                // tree, a graph) need not itself be clickable. A column is looked for first, since the menus of
                // the form hold items named for columns too (Group/Total > Freeze columns up to).
                var element = string.IsNullOrEmpty(control)
                    ? form
                    : (UiElement) form.FindColumnHeader(control, true)
                      ?? form.FindElementOrNull(control, UiActions.GetChildren)
                      ?? form.FindColumnHeader(control, false);
                if (element == null)
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"Nothing named '{0}' has a menu on the form {1}. Name a control (see skyline_get_controls) or the caption of a grid column; the columns are: {2}.",
                        control, FormId, string.Join(@", ", form.ColumnCaptions)));
                }
                var menuStrip = element.MainToolStrip;
                // A window with both a tool bar and a graph, as the Spectral Library Explorer, has the graph's
                // right-click menu too
                if (string.IsNullOrEmpty(control) && menuStrip?.ResolveMenuItem(menuPath) == null)
                    menuStrip = form.FindGraphOrNull()?.MainToolStrip ?? menuStrip;
                if (menuStrip == null)
                {
                    throw new ArgumentException(LlmInstruction.Format(
                        @"'{0}' has no menu to click an item on.", element.Label ?? element.ElementType.Name));
                }
                menuStrip.ClickMenuItemNow(menuPath);
            });
        }

        /// <summary>The grid's text once its report has finished running, as a user waits for the rows to
        /// appear. Waits off the UI thread, and says so when the report is still running.</summary>
        public string GetGridText(string gridId)
        {
            string text = null;
            WhenGridComplete(gridId, grid => text = grid.GetGridText());
            return text;
        }

        // Inside InvokeOnForm these already run ON the grid's UI thread, so they go straight to InvokeNow --
        // which gates the grid on the way through. A click waits, as a user does, for rows a sort or filter
        // is still putting in order.
        public ActionResult SetCurrentCellAddress(string gridId, int column, int row)
        {
            WhenGridComplete(gridId, null);
            return InvokeOnForm(form =>
                UiActions.SetCurrentCellAddress.InvokeNow(form.FindGrid(gridId), new[] { column, row }));
        }

        public ActionResult ClickCellImage(string gridId, int column, int row, int image)
        {
            WhenGridComplete(gridId, null);
            return InvokeOnForm(form =>
            {
                var dataGridView = form.FindGrid(gridId).DataGridView;
                if (!(dataGridView.Rows[row].Cells[column] is TextImageCell cell))
                {
                    throw new ArgumentException(new LlmInstruction(
                        $@"The cell at column {column}, row {row} shows no images."));
                }
                cell.ClickImage(image);
            });
        }

        public ActionResult ClickCell(string gridId, int column, int row)
        {
            return InvokeOnForm(form =>
            {
                var grid = form.FindGrid(gridId);
                UiActions.SetCurrentCellAddress.InvokeNow(grid, new[] { column, row });
                // The space bar presses the button or follows the link of the current cell
                grid.SendKeyStrokeNow(@"Space");
            });
        }

        public ActionResult SelectGridRows(string gridId, int[] rows)
        {
            WhenGridComplete(gridId, null);
            return InvokeOnForm(form => form.FindGrid(gridId).SelectRowsNow(rows));
        }

        public ActionResult SetGridText(string gridId, string text)
        {
            return InvokeOnForm(form =>
            {
                var grid = form.FindGrid(gridId);
                // PasteDlg finds the proteins of peptides pasted, which it does not do for text put in its cells
                if (grid.DataGridView.FindForm() is PasteDlg)
                    grid.PasteNow(text ?? string.Empty);
                else
                    UiActions.SetGridText.InvokeNow(grid, text ?? string.Empty);
            });
        }

        public ActionResult DismissWithButton(string button) => Resolve().DismissWithButton(button);

        public ActionResult DismissWithAcceptButton() => Resolve().DismissWithAcceptButton();

        public ActionResult DismissWithCancelButton() => Resolve().DismissWithCancelButton();

        /// <summary>Waits off the UI thread until the grid's report has finished running, then calls
        /// <paramref name="read"/>, if any, on the grid in the same trip to the UI thread.</summary>
        private void WhenGridComplete(string gridId, Action<GridElement> read)
        {
            WhenFormReady(form =>
            {
                var grid = form.FindGrid(gridId);
                if (!grid.IsComplete)
                    return false;
                read?.Invoke(grid);
                return true;
            });
        }

        // Asks the form on its UI thread until it says it is ready, as a user waits for a report to show its rows
        private void WhenFormReady(Func<StandaloneForm, bool> isReady)
        {
            var stopwatch = Stopwatch.StartNew();
            while (true)
            {
                bool complete = false;
                DialogWatcher.EnsureCompleted(InvokeOnForm(form => complete = isReady(form)));
                if (complete)
                    return;
                if (stopwatch.ElapsedMilliseconds > REPORT_TIMEOUT_MILLIS)
                {
                    throw new TimeoutException(LlmInstruction.Format(
                        @"The report in {0} is still running after {1} seconds. Try again in a few seconds.",
                        FormId, REPORT_TIMEOUT_MILLIS / 1000));
                }
                Thread.Sleep(REPORT_POLL_MILLIS);
            }
        }

        /// <summary>Waits until the form is ready for a click: Find Column searches on a timer, showing a wait
        /// cursor on Find Next until it knows the next match, and a click before then finds nothing.</summary>
        private void WaitUntilReadyForClick(StandaloneWindow window)
        {
            if (!(window is StandaloneForm { Form: FindColumnDlg findColumnDlg }))
                return;
            var stopwatch = Stopwatch.StartNew();
            while (!JsonUiService.InvokeOnUiThread(() => findColumnDlg.IsReadyToSearch()))
            {
                if (stopwatch.ElapsedMilliseconds > REPORT_TIMEOUT_MILLIS)
                {
                    throw new TimeoutException(LlmInstruction.Format(
                        @"{0} is still searching after {1} seconds. Try again in a few seconds.",
                        FormId, REPORT_TIMEOUT_MILLIS / 1000));
                }
                Thread.Sleep(REPORT_POLL_MILLIS);
            }
        }

        private ActionResult InvokeOnForm(Action<StandaloneForm> action)
        {
            var window = Resolve();
            return window.PerformAction(() =>
            {
                if (!(window is StandaloneForm form))
                {
                    throw new ArgumentException(new LlmInstruction(
                        $@"{FormId} is a {window.GetType().Name} but needs to be a {nameof(StandaloneForm)}"));
                }
                action(form);
            });
        }
    }
}

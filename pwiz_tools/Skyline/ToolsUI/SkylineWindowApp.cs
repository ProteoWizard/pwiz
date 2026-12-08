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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Ui;
using pwiz.Skyline.Util.Extensions;
using SkylineTool;

namespace pwiz.Skyline.ToolsUI
{
    /// <summary>
    /// The WinForms Skyline as <see cref="ISkylineApp"/> sees it: its main window and the forms it shows. What
    /// it does waits out any dialog it opens through the same watch the JSON tool service uses, and stops when
    /// <see cref="_cancellationToken"/> is cancelled.
    /// </summary>
    public sealed class SkylineWindowApp : ISkylineApp
    {
        private readonly CancellationToken _cancellationToken;

        public SkylineWindowApp(CancellationToken cancellationToken = default)
        {
            _cancellationToken = cancellationToken;
        }

        private static SkylineWindow Window => JsonUiService.RequireMainWindow();

        public SrmDocument Document => Program.MainWindow?.Document;

        public string DocumentFilePath => JsonUiService.GetDocumentPath();

        public SrmDocument.DOCUMENT_TYPE ModeUI => JsonUiService.InvokeOnUiThread(() => Window.ModeUI);

        public bool Dirty => JsonUiService.InvokeOnUiThread(() => Window.Dirty);

        public bool IsDocumentLoaded => JsonUiService.InvokeOnUiThread(() => Window.DocumentUI.IsLoaded);

        public void NewDocument()
        {
            JsonUiService.InvokeOnUiThread(() => Window.NewDocument(true));
        }

        public void OpenDocument(string path)
        {
            if (!JsonUiService.InvokeOnUiThread(() => Window.OpenFile(path)))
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

        public int SelectedResultsIndex
        {
            get => JsonUiService.InvokeOnUiThread(() => Window.SelectedResultsIndex);
            set => JsonUiService.InvokeOnUiThread(() => Window.SelectedResultsIndex = value);
        }

        public IUiWindow MainWindow => GetWindow(JsonUiService.InvokeOnUiThread(() => JsonUiService.GetFormId(Window)));

        public IList<IUiWindow> OpenWindows =>
            JsonUiService.GetOpenForms(_cancellationToken)
                .Select(form => (IUiWindow)new WinFormsUiWindow(form.Id, _cancellationToken, form)).ToList();

        public IUiWindow GetWindow(string formId) => new WinFormsUiWindow(formId, _cancellationToken);

        public ActionResult ClickMainMenuItem(string menuPath)
        {
            return JsonUiService.InvokeOnMainWindow(mainWindow => mainWindow.MainMenuStrip.ClickMenuItemNow(menuPath),
                _cancellationToken);
        }
    }

    /// <summary>
    /// A form, docked or not, or a native dialog, found by its form id each time it is acted on, as the JSON tool
    /// service has always found them.
    /// </summary>
    internal sealed class WinFormsUiWindow : IUiWindow
    {
        private readonly CancellationToken _cancellationToken;
        // What the form was when it was listed, if it was
        private readonly FormInfo _listed;

        public WinFormsUiWindow(string formId, CancellationToken cancellationToken, FormInfo listed = null)
        {
            FormId = formId;
            _cancellationToken = cancellationToken;
            _listed = listed;
        }

        public string FormId { get; }

        private StandaloneWindow Resolve() => JsonUiService.ResolveForm(FormId, _cancellationToken);

        public FormInfo GetFormInfo() => _listed ?? Resolve().GetFormInfo();

        public ControlInfo[] GetControls() => Resolve().GetControls();

        public ActionResult ClickButton(string button) => Resolve().ClickButton(button);

        public ActionResult SetValue(string controlId, string value) => Resolve().SetValue(controlId, value);

        public string GetValue(string controlId) => Resolve().GetFormValue(controlId);

        public string[] GetOptions(string controlId) => Resolve().GetOptions(controlId);

        public ActionResult ClickMenuItem(string control, string menuPath)
        {
            return InvokeOnForm(form =>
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

        public string GetGridText(string gridId)
        {
            string text = null;
            DialogWatcher.EnsureCompleted(InvokeOnForm(form => text = form.FindGrid(gridId).GetGridText()));
            return text;
        }

        // Inside InvokeOnForm these already run ON the grid's UI thread, so they go straight to InvokeNow --
        // which gates the grid on the way through.
        public ActionResult SetCurrentCellAddress(string gridId, int column, int row)
        {
            return InvokeOnForm(form =>
                UiActions.SetCurrentCellAddress.InvokeNow(form.FindGrid(gridId), new[] { column, row }));
        }

        public ActionResult SetGridText(string gridId, string text)
        {
            return InvokeOnForm(form =>
                UiActions.SetGridText.InvokeNow(form.FindGrid(gridId), text ?? string.Empty));
        }

        public ActionResult DismissWithButton(string button) => Resolve().DismissWithButton(button);

        public ActionResult DismissWithAcceptButton() => Resolve().DismissWithAcceptButton();

        public ActionResult DismissWithCancelButton() => Resolve().DismissWithCancelButton();

        private ActionResult InvokeOnForm(Action<StandaloneForm> action)
        {
            return JsonUiService.InvokeOnForm(FormId, standaloneWindow =>
            {
                if (!(standaloneWindow is StandaloneForm form))
                {
                    throw new ArgumentException(new LlmInstruction(
                        $@"{FormId} is a {standaloneWindow.GetType().Name} but needs to be a {nameof(StandaloneForm)}"));
                }
                action(form);
            }, _cancellationToken);
        }
    }
}

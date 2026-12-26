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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using SkylineTool;

namespace pwiz.Skyline.Model.Ui
{
    /// <summary>
    /// A running Skyline as a whole, whichever user interface shows it: its document and the windows
    /// showing it. The JSON tool service and the tests that run against every user interface both work
    /// through this. Every member may be called from any thread; each one does its work on the user
    /// interface's thread when it needs to.
    /// </summary>
    public interface ISkylineApp
    {
        /// <summary>The open document, or null before one is opened or made new.</summary>
        SrmDocument Document { get; }

        /// <summary>The file of the open document, or null for a new one never saved.</summary>
        string DocumentFilePath { get; }

        /// <summary>
        /// The UI mode the window shows the document in: for proteomics, for molecules, or for both. Setting it
        /// chooses the mode as a user does with the window's mode control.
        /// </summary>
        SrmDocument.DOCUMENT_TYPE ModeUI { get; set; }

        /// <summary>True when the document has changes since it was opened or saved.</summary>
        bool Dirty { get; }

        /// <summary>True when the document and everything it refers to, such as its results and libraries, have loaded.</summary>
        bool IsDocumentLoaded { get; }

        /// <summary>Makes a new document in place of the open one, discarding any unsaved changes.</summary>
        void NewDocument();

        /// <summary>Opens the document at <paramref name="path"/> in place of the open one, discarding any unsaved changes.</summary>
        void OpenDocument(string path);

        /// <summary>Saves the open document to <paramref name="path"/>, which becomes its file.</summary>
        void SaveDocument(string path);

        /// <summary>
        /// Changes the document as one step of Edit > Undo, with the audit log entry <paramref name="logFunc"/>
        /// makes. Throws when the document changes while <paramref name="act"/> runs.
        /// </summary>
        void ModifyDocument(string description, Func<SrmDocument, SrmDocument> act,
            Func<SrmDocumentPair, AuditLogEntry> logFunc);

        /// <summary>What Edit > Undo would take back, the next one first.</summary>
        IList<string> UndoDescriptions { get; }

        /// <summary>What Edit > Redo would make again, the next one first.</summary>
        IList<string> RedoDescriptions { get; }

        /// <summary>
        /// Takes back changes, for a negative <paramref name="position"/>, or makes undone ones again, for a
        /// positive one: -1 is Edit > Undo, 1 is Edit > Redo.
        /// </summary>
        void UndoRedo(int position);

        /// <summary>The selected node of the Targets tree, or null.</summary>
        IdentityPath SelectedPath { get; set; }

        /// <summary>
        /// The selected nodes of the Targets tree, as a user selects several with Ctrl+click: setting them selects
        /// those nodes and no others.
        /// </summary>
        IList<IdentityPath> SelectedPaths { get; set; }

        /// <summary>The replicate the window shows.</summary>
        int SelectedResultsIndex { get; set; }

        /// <summary>The main window.</summary>
        IUiWindow MainWindow { get; }

        /// <summary>The windows and docked panels showing, the main window included.</summary>
        IList<IUiWindow> OpenWindows { get; }

        /// <summary>
        /// The window or panel with this form id. It is looked for each time it is acted on, and an action on
        /// it fails, saying which windows are open, when none with this id is.
        /// </summary>
        IUiWindow GetWindow(string formId);

        /// <summary>Clicks an item of the main window's menu bar, such as "File > Save".</summary>
        ActionResult ClickMainMenuItem(string menuPath);

        /// <summary>
        /// Shows the scan at a time on a chromatogram of the chosen replicate's graph, as clicking the chromatogram
        /// there does: that of the transition, or, for null, of the one most intense at that time. Returns once the
        /// scan has been read and is shown.
        /// </summary>
        void ShowFullScan(double retentionTime, IdentityPath transitionPath);

        /// <summary>
        /// For a screenshot of the window that shows the progress of importing results: from the time the first
        /// file of the import under way, or of the next one, has loaded, the window shows <paramref name="freeze"/>
        /// in place of the import's progress, and the import does not finish until <see cref="ReleaseImportProgress"/>.
        /// </summary>
        void FreezeImportProgress(ImportProgressFreeze freeze);

        /// <summary>True once the import progress window shows the freeze asked for and has drawn its graph.</summary>
        bool IsImportProgressFrozen { get; }

        /// <summary>Lets the import progress window show the import's progress again, and the import finish.</summary>
        void ReleaseImportProgress();
    }
}

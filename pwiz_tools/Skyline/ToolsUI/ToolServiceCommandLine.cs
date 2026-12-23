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

using System;
using System.IO;
using System.Linq;
using System.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.ToolsUI
{
    /// <summary>
    /// Runs a command line from a tool on the document of a <see cref="SkylineWindow"/>. It opens, creates and saves the
    /// document through the window, which shows progress and keeps track of its path and unsaved changes.
    /// Create it on the UI thread, but run it on another: the command waits for the background loaders, and a loader
    /// reports progress with a blocking Invoke to the UI thread.
    /// </summary>
    public class ToolServiceCommandLine : CommandLine
    {
        private readonly SkylineWindow _skylineWindow;
        // The document in the window which the command started from, or null if it opened or created its own.
        private SrmDocument _windowDocument;

        public ToolServiceCommandLine(SkylineWindow skylineWindow, CommandStatusWriter output)
            : base(output, skylineWindow.Document, skylineWindow.DocumentFilePath)
        {
            _skylineWindow = skylineWindow;
            _windowDocument = Document;
        }

        /// <summary>
        /// Cancels waiting for the window.
        /// </summary>
        public CancellationToken CancellationToken { get; set; }

        /// <summary>
        /// Returns the document to replace the one in the window with. If the command started from a document which was
        /// already in the window, its result is only valid while that document is still there, and otherwise this throws.
        /// </summary>
        /// <param name="currentDocument">The document which is in the window now</param>
        public SrmDocument GetReplacementDocument(SrmDocument currentDocument)
        {
            if (_windowDocument != null && !ReferenceEquals(_windowDocument, currentDocument))
            {
                throw new InvalidOperationException(Resources
                    .SkylineDataSchema_VerifyDocumentCurrent_The_document_was_modified_in_the_middle_of_the_operation_);
            }
            return Document;
        }

        /// <summary>
        /// Runs <paramref name="action"/> on the main window. If it shows a dialog, such as the MissingFileDlg for
        /// raw files which have moved, this throws an error describing the dialog instead of waiting for an answer.
        /// </summary>
        private void InvokeOnMainWindow(Action<SkylineWindow> action)
        {
            DialogWatcher.EnsureCompleted(JsonUiService.InvokeOnMainWindow(
                standaloneWindow =>
                {
                    UseSkylineCulture();
                    action(standaloneWindow.SkylineWindow);
                }, CancellationToken));
        }

        /// <summary>
        /// The culture of the command's thread, which --culture may have set, comes along with a call to the
        /// main thread. What the main window shows has to be in the language of Skyline.
        /// </summary>
        private static void UseSkylineCulture()
        {
            LocalizationHelper.InitThread();
        }

        protected override bool IsDirty
        {
            get
            {
                bool dirty = false;
                InvokeOnMainWindow(mainWindow => dirty = mainWindow.Dirty);
                return dirty;
            }
        }

        protected override SrmDocument OpenDocument(string skylineFile)
        {
            return OpenAndLoad(mainWindow => mainWindow.OpenDocumentFilePath(skylineFile));
        }

        protected override SrmDocument NewDocument(string skylineFile, bool overwrite)
        {
            return OpenAndLoad(mainWindow =>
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
                return true;
            });
        }

        /// <summary>
        /// Runs <paramref name="open"/> and waits for the background loaders to finish, so that the document
        /// returned is fully loaded, as it is in <see cref="CommandLine"/>. Without this wait, background loading can advance
        /// the MainWindow document past the snapshot returned here, causing stale-document undo entries.
        ///
        /// <para>Waits as long as loading takes. A document that fails to load never becomes loaded, so an error
        /// ends the wait by throwing. So does canceling the command.</para>
        /// </summary>
        /// <returns>The loaded document, or null if <paramref name="open"/> returned false</returns>
        private SrmDocument OpenAndLoad(Func<SkylineWindow, bool> open)
        {
            var mainWindow = _skylineWindow;
            bool success = false;
            Exception loadError = null;
            // The message box which shows an error can be dismissed before the wait below notices it. A document
            // whose results fail to import does become loaded, so those errors do not matter here.
            void OnProgressUpdate(object sender, ProgressUpdateEventArgs args)
            {
                if (args.Progress.IsError && !(args.Progress is MultiProgressStatus))
                    Volatile.Write(ref loadError, args.Progress.ErrorException);
            }

            var loaders = mainWindow.BackgroundLoaders.ToList();
            loaders.ForEach(loader => loader.ProgressUpdateEvent += OnProgressUpdate);
            try
            {
                DialogWatcher.EnsureCompleted(DialogWatcher.PerformActionUntil(mainWindow,
                    () =>
                    {
                        UseSkylineCulture();
                        success = open(mainWindow);
                    },
                    () => !success || mainWindow.Document.IsLoaded || Volatile.Read(ref loadError) != null,
                    CancellationToken));
            }
            finally
            {
                loaders.ForEach(loader => loader.ProgressUpdateEvent -= OnProgressUpdate);
            }
            if (success && !mainWindow.Document.IsLoaded && loadError != null)
                throw new InvalidOperationException(loadError.Message, loadError);
            if (!success)
                return null;
            _windowDocument = null;
            return mainWindow.Document;
        }

        protected override bool SaveDocument(SrmDocument doc, string saveFile)
        {
            bool success = false;
            InvokeOnMainWindow(mainWindow =>
            {
                // Apply any in-memory modifications (from --refine, etc.) before saving
                if (IsDocumentModified)
                {
                    mainWindow.ModifyDocument(
                        ToolsUIResources.ToolService_RunCommand_Run_command,
                        GetReplacementDocument,
                        docPair => AuditLogEntry.CreateSimpleEntry(
                            MessageType.ran_command_line,
                            docPair.NewDocumentType, string.Empty));
                    SetDocumentUnmodified();
                }
                // Use no-arg SaveDocument when path is null (--save without --in),
                // which falls back to the window's current DocumentFilePath
                if (string.IsNullOrEmpty(saveFile))
                    success = mainWindow.SaveDocument();
                else
                    success = mainWindow.SaveDocument(saveFile);
                if (_windowDocument != null)
                    _windowDocument = mainWindow.Document;
            });
            return success;
        }
    }
}

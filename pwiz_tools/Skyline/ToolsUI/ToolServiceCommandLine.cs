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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Menus;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Results;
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
        // The arguments of the commands which made the changes that are not in the window yet.
        private readonly List<string> _pendingArguments = new List<string>();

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

        protected override int ExecuteCommand(CommandArgs commandArgs)
        {
            int exitCode = base.ExecuteCommand(commandArgs);
            // The commands in a --batch-commands file each come through here themselves.
            if (IsDocumentModified && commandArgs.RequiresSkylineDocument)
                _pendingArguments.AddRange(commandArgs.ArgumentsForLog);
            return exitCode;
        }

        /// <summary>
        /// Puts the changes which are not in the window yet there, as a single undo record. Call this on the UI thread
        /// after the command has finished. Throws if the command started from a document which was already in the
        /// window, and the user has changed that document since. What background loaders have changed is replaced,
        /// and they do it again.
        /// </summary>
        public void UpdateWindow()
        {
            UpdateWindow(_pendingArguments);
        }

        private void UpdateWindow(IEnumerable<string> arguments)
        {
            if (!IsDocumentModified)
                return;
            string argumentsText = JoinArgs(arguments.ToArray());
            _skylineWindow.ModifyDocument(ToolsUIResources.ToolService_RunCommand_Run_command,
                doc =>
                {
                    if (_windowDocument != null && (!ReferenceEquals(doc.Id, _windowDocument.Id) ||
                                                    doc.UserRevisionIndex != _windowDocument.UserRevisionIndex))
                    {
                        throw new InvalidOperationException(Resources
                            .SkylineDataSchema_VerifyDocumentCurrent_The_document_was_modified_in_the_middle_of_the_operation_);
                    }
                    return Document;
                },
                docPair => AuditLogEntry.CreateSimpleEntry(MessageType.ran_command_line, docPair.NewDocumentType,
                    argumentsText));
            _skylineWindow.Document.Settings.UpdateLists(_skylineWindow.DocumentFilePath);
            if (_windowDocument != null)
                _windowDocument = _skylineWindow.Document;
            ResetBaselineDocument();
            _pendingArguments.Clear();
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

        protected override bool IsDirty => _skylineWindow.HasUnsavedChanges(_skylineWindow.Document);

        /// <summary>
        /// Waits for the document in the window to be loaded, however long that takes. The user can cancel the command
        /// if the document is never going to be loaded.
        /// </summary>
        protected override SrmDocument GetCurrentDocument(CommandArgs commandArgs)
        {
            // After opening a document, or changing it, the command goes on with its own copy
            if (_windowDocument == null || IsDocumentModified)
                return base.GetCurrentDocument(commandArgs);
            if (!IsLoaded(_skylineWindow.Document))
            {
                ShowMessage(MenusResources.RefineMenu_ShowReintegrateDialog_Waiting_for_document_to_finish_loading);
                WaitForLoaded();
                ShowMessage(JoinArgs(commandArgs.ArgumentsForLog.ToArray()));
            }
            return _windowDocument = _skylineWindow.Document;
        }

        private void ShowMessage(string message)
        {
            LongWaitBroker?.UpdateProgress(new ProgressStatus(message));
        }

        /// <summary>
        /// Returns whether the background loaders have finished with everything in the document that affects results.
        /// Training a peak scoring model starts only when the document is otherwise loaded, and changes the peaks.
        /// </summary>
        private static bool IsLoaded(SrmDocument document)
        {
            return document.IsLoaded &&
                   !(document.Settings.HasResults && document.Settings.PeptideSettings.Integration.IsAutoTrain);
        }

        protected override SrmDocument OpenDocument(string skylineFile)
        {
            bool success = false;
            InvokeOnMainWindow(mainWindow => success = mainWindow.OpenDocumentFilePath(skylineFile));
            return success ? WaitForOpenedDocument() : null;
        }

        protected override SrmDocument NewDocument(string skylineFile, bool overwrite)
        {
            if (skylineFile != null && overwrite)
            {
                FileEx.SafeDelete(skylineFile);
                FileEx.SafeDelete(Path.ChangeExtension(skylineFile, ChromatogramCache.EXT));
            }
            InvokeOnMainWindow(mainWindow =>
            {
                // Forced — dirty check is handled by the CLI layer
                // before reaching this point via --discard-changes.
                mainWindow.NewDocument(true, SrmSettingsList.GetDefault());
                if (skylineFile != null)
                {
                    // Save empty document to set DocumentFilePath so subsequent
                    // --save commands know the correct path
                    mainWindow.SaveDocument(skylineFile);
                }
            });
            return WaitForOpenedDocument();
        }

        /// <summary>
        /// Waits for the background loaders to finish with the document which the command has put in the window, so that
        /// the document returned is fully loaded, as it is in <see cref="CommandLine"/>. Without this wait, background
        /// loading can advance the window's document past the snapshot returned here, causing stale-document undo entries.
        ///
        /// <para>Waits as long as loading takes. A document that fails to load never becomes loaded, and then the user
        /// can cancel the command.</para>
        /// </summary>
        private SrmDocument WaitForOpenedDocument()
        {
            _windowDocument = null;
            _pendingArguments.Clear();
            WaitForLoaded();
            return _skylineWindow.Document;
        }

        private void WaitForLoaded()
        {
            DialogWatcher.EnsureCompleted(DialogWatcher.PerformActionUntil(_skylineWindow, null,
                () => IsLoaded(_skylineWindow.Document), CancellationToken));
        }

        protected override bool SaveDocument(CommandArgs commandArgs, string saveFile)
        {
            bool success = false;
            InvokeOnMainWindow(mainWindow =>
            {
                // Apply any in-memory modifications (from --refine, etc.) before saving
                UpdateWindow(_pendingArguments.Concat(commandArgs.ArgumentsForLog));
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

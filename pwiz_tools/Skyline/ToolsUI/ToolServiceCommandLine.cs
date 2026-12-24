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
    /// document through the SkylineWindow, which shows progress and keeps track of its path and unsaved changes.
    /// Create it on the UI thread, but run it on another: the command waits for the background loaders, and a loader
    /// reports progress with a blocking Invoke to the UI thread.
    /// </summary>
    public class ToolServiceCommandLine : CommandLine
    {
        private readonly SkylineWindow _skylineWindow;
        // Cancels waiting for the SkylineWindow
        private readonly CancellationToken _cancellationToken;
        // SkylineWindow.Document when the command started, which tells whether the user has changed it since. Null if the
        // command opened or created its own document.
        private SrmDocument _originalSkylineWindowDocument;
        // The commands which made the changes that are not in the SkylineWindow yet.
        private readonly List<CommandArgs> _pendingArgs = new List<CommandArgs>();

        public ToolServiceCommandLine(SkylineWindow skylineWindow, CommandStatusWriter output,
            CancellationToken cancellationToken) : base(output, skylineWindow.Document, skylineWindow.DocumentFilePath)
        {
            _skylineWindow = skylineWindow;
            _cancellationToken = cancellationToken;
            _originalSkylineWindowDocument = Document;
        }

        protected override int ExecuteCommand(CommandArgs commandArgs)
        {
            int exitCode = base.ExecuteCommand(commandArgs);
            // The commands in a --batch-commands file each come through here themselves.
            if (IsDocumentModified && commandArgs.RequiresSkylineDocument)
                _pendingArgs.Add(commandArgs);
            return exitCode;
        }

        /// <summary>
        /// Changes the document in the SkylineWindow to the one which the command has modified, as a single undo record.
        /// Does nothing if there are no changes. Call this on the UI thread. Throws if the command started from a
        /// document which was already in the SkylineWindow, and the user has changed that document since. What background
        /// loaders have changed is replaced, and they do it again.
        /// </summary>
        /// <param name="commandArgs">A command which is still running, to include in the audit log with the ones which
        /// have finished, or null</param>
        public void UpdateSkylineWindowDocument(CommandArgs commandArgs)
        {
            if (!IsDocumentModified)
                return;
            var allArgs = commandArgs == null ? _pendingArgs : _pendingArgs.Append(commandArgs);
            string argumentsText = JoinArgs(allArgs.SelectMany(args => args.ArgumentsForLog).ToArray());
            _skylineWindow.ModifyDocument(ToolsUIResources.ToolService_RunCommand_Run_command,
                doc =>
                {
                    if (_originalSkylineWindowDocument != null &&
                        (!ReferenceEquals(doc.Id, _originalSkylineWindowDocument.Id) ||
                         doc.UserRevisionIndex != _originalSkylineWindowDocument.UserRevisionIndex))
                    {
                        throw new InvalidOperationException(Resources
                            .SkylineDataSchema_VerifyDocumentCurrent_The_document_was_modified_in_the_middle_of_the_operation_);
                    }
                    return Document;
                },
                docPair => AuditLogEntry.CreateSimpleEntry(MessageType.ran_command_line, docPair.NewDocumentType,
                    argumentsText));
            _skylineWindow.Document.Settings.UpdateLists(_skylineWindow.DocumentFilePath);
            ResetBaselineDocument();
            _pendingArgs.Clear();
        }

        /// <summary>
        /// Runs <paramref name="action"/> on the SkylineWindow. If it shows a dialog, such as the MissingFileDlg for
        /// raw files which have moved, this throws an error describing the dialog instead of waiting for an answer.
        /// </summary>
        private void InvokeOnMainWindow(Action<SkylineWindow> action)
        {
            DialogWatcher.EnsureCompleted(JsonUiService.InvokeOnMainWindow(
                standaloneWindow =>
                {
                    UseSkylineCulture();
                    action(standaloneWindow.SkylineWindow);
                }, _cancellationToken));
        }

        /// <summary>
        /// The culture of the command's thread, which --culture may have set, comes along with a call to the
        /// main thread. What the SkylineWindow shows has to be in the language of Skyline.
        /// </summary>
        private static void UseSkylineCulture()
        {
            LocalizationHelper.InitThread();
        }

        protected override bool IsDirty => _skylineWindow.HasUnsavedChanges(_skylineWindow.Document);

        /// <summary>
        /// Waits for the document in the SkylineWindow to be loaded, however long that takes. The user can cancel the command
        /// if the document is never going to be loaded.
        /// </summary>
        protected override SrmDocument GetCurrentDocument(CommandArgs commandArgs)
        {
            // After opening a document, or changing it, the command goes on with its own copy
            if (_originalSkylineWindowDocument == null || IsDocumentModified)
                return base.GetCurrentDocument(commandArgs);
            if (!IsLoaded(_skylineWindow.Document))
            {
                ShowMessage(MenusResources.RefineMenu_ShowReintegrateDialog_Waiting_for_document_to_finish_loading);
                WaitForLoaded();
                ShowMessage(JoinArgs(commandArgs.ArgumentsForLog.ToArray()));
            }
            return _originalSkylineWindowDocument = _skylineWindow.Document;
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
                // CommandLine has already checked whether there are unsaved changes
                mainWindow.NewDocument(true, SrmSettingsList.GetDefault());
                if (skylineFile != null)
                {
                    // This sets DocumentFilePath, which later --save commands use
                    mainWindow.SaveDocument(skylineFile);
                }
            });
            return WaitForOpenedDocument();
        }

        /// <summary>
        /// Waits for the background loaders to finish with the document which the command has put in the SkylineWindow,
        /// so that the document returned is fully loaded, as it is in <see cref="CommandLine"/>. The user can cancel the
        /// command if the document is never going to be loaded.
        /// </summary>
        private SrmDocument WaitForOpenedDocument()
        {
            _originalSkylineWindowDocument = null;
            _pendingArgs.Clear();
            WaitForLoaded();
            return _skylineWindow.Document;
        }

        private void WaitForLoaded()
        {
            DialogWatcher.EnsureCompleted(DialogWatcher.WaitUntil(_skylineWindow,
                () => IsLoaded(_skylineWindow.Document), _cancellationToken));
        }

        protected override bool SaveDocument(CommandArgs commandArgs, string saveFile)
        {
            bool success = false;
            InvokeOnMainWindow(mainWindow =>
            {
                UpdateSkylineWindowDocument(commandArgs);
                // There is no path when --save is used without --in
                if (string.IsNullOrEmpty(saveFile))
                    success = mainWindow.SaveDocument();
                else
                    success = mainWindow.SaveDocument(saveFile);
            });
            return success;
        }
    }
}

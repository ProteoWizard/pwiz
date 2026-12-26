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

// CommandLine and the document model predate nullable annotations
#nullable disable

using pwiz.Skyline.Model.Util.Extensions;
using Avalonia.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// Runs SkylineCmd's arguments on the document of the main window: --in, --new and --save open, make and save the
/// window's document, and what else a command changes becomes the window's as one step of Edit > Undo. It runs on the
/// calling thread, which must not be the UI thread, so the window stays live.
/// </summary>
internal sealed class MainWindowCommandLine : CommandLine
{
    private const int LOADED_POLL_MILLIS = 50;

    private readonly MainWindow _mainWindow;
    private readonly CancellationToken _cancellationToken;
    // The document the command got from the window, which tells whether the user has changed it since
    private SrmDocument _windowDocument;
    // The commands which made the changes that are not in the window yet
    private readonly List<CommandArgs> _pendingArgs = new();

    public MainWindowCommandLine(MainWindow mainWindow, SrmDocument document, string documentPath,
        CommandStatusWriter output, CancellationToken cancellationToken) : base(output, document, documentPath)
    {
        _mainWindow = mainWindow;
        _windowDocument = document;
        _cancellationToken = cancellationToken;
        OwnsProcess = false;
        ShowUsageIfNothingDone = false;
    }

    protected override int ExecuteCommand(CommandArgs commandArgs)
    {
        int exitCode = base.ExecuteCommand(commandArgs);
        // The commands in a --batch-commands file each come through here themselves
        if (IsDocumentModified && commandArgs.RequiresSkylineDocument)
            _pendingArgs.Add(commandArgs);
        return exitCode;
    }

    /// <summary>
    /// Makes the document the command has changed the window's. Does nothing if there are no changes, and throws if
    /// the user has changed the window's document since the command got it. What the background loaders have changed
    /// is replaced, and they do it again.
    /// </summary>
    /// <param name="commandArgs">A command which is still running, to include in the audit log with the ones which
    /// have finished, or null</param>
    public void UpdateWindowDocument(CommandArgs commandArgs)
    {
        if (!IsDocumentModified)
            return;
        var allArgs = commandArgs == null ? _pendingArgs : _pendingArgs.Append(commandArgs);
        string argumentsText = JoinArgs(allArgs.SelectMany(args => args.ArgumentsForLog).ToArray());
        Dispatcher.UIThread.Invoke(() =>
        {
            var current = _mainWindow.Document;
            if (current == null || !ReferenceEquals(current.Id, _windowDocument?.Id) ||
                current.UserRevisionIndex != _windowDocument.UserRevisionIndex)
            {
                throw new InvalidOperationException(LlmInstruction.SpaceSeparate(
                    @"The document changed in Skyline while the command ran, so the command's changes were not",
                    @"applied. Run it again."));
            }
            _mainWindow.ModifyDocument(@"Run command", AddAuditLogEntry(Document, argumentsText));
            _windowDocument = _mainWindow.Document;
        });
        ResetBaselineDocument();
        _pendingArgs.Clear();
    }

    private static SrmDocument AddAuditLogEntry(SrmDocument document, string argumentsText)
    {
        if (!document.Settings.DataSettings.AuditLogging)
            return document;
        return AuditLogEntry.CreateSimpleEntry(MessageType.ran_command_line, document.DocumentType, argumentsText)
            .AppendEntryToDocument(document);
    }

    protected override bool IsDirty => Dispatcher.UIThread.Invoke(() => _mainWindow.Dirty);

    protected override SrmDocument GetCurrentDocument(CommandArgs commandArgs)
    {
        // After changing the document, the command goes on with its own copy
        return IsDocumentModified ? base.GetCurrentDocument(commandArgs) : WaitForLoadedDocument();
    }

    protected override SrmDocument OpenDocument(string skylineFile)
    {
        _mainWindow.OpenDocument(skylineFile);
        _pendingArgs.Clear();
        return WaitForLoadedDocument();
    }

    protected override SrmDocument NewDocument(string skylineFile, bool overwrite)
    {
        if (skylineFile != null && overwrite)
        {
            FileEx.SafeDelete(skylineFile);
            FileEx.SafeDelete(Path.ChangeExtension(skylineFile, ChromatogramCache.EXT));
        }
        Dispatcher.UIThread.Invoke(() => _mainWindow.CreateNewDocument(SrmSettingsList.GetDefault()));
        // This gives the window's document its path, which later --save commands use
        if (skylineFile != null)
            _mainWindow.SaveDocument(skylineFile);
        _pendingArgs.Clear();
        return WaitForLoadedDocument();
    }

    protected override bool SaveDocument(CommandArgs commandArgs, string saveFile)
    {
        UpdateWindowDocument(commandArgs);
        // There is no path when --save is used without --in
        string path = saveFile;
        if (string.IsNullOrEmpty(path))
            path = Dispatcher.UIThread.Invoke(() => _mainWindow.DocumentFilePath);
        if (path == null)
        {
            throw new InvalidOperationException(LlmInstruction.SpaceSeparate(
                @"The document has never been saved. Give a file to save it to with --out."));
        }
        _mainWindow.SaveDocument(path);
        _windowDocument = Dispatcher.UIThread.Invoke(() => _mainWindow.Document);
        return true;
    }

    /// <summary>
    /// Waits for the background loaders to finish with the window's document, however long that takes. The command can
    /// be cancelled if it is never going to be loaded.
    /// </summary>
    private SrmDocument WaitForLoadedDocument()
    {
        while (true)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var document = Dispatcher.UIThread.Invoke(() => _mainWindow.Document) ??
                           throw new InvalidOperationException(@"No document is open in Skyline.");
            if (document.IsLoaded)
                return _windowDocument = document;
            _cancellationToken.WaitHandle.WaitOne(LOADED_POLL_MILLIS);
        }
    }

    /// <summary>Shows how far a command has got as the progress of its job, and cancels it when the job is.</summary>
    public sealed class JobProgress : IProgressMonitor
    {
        private readonly BackgroundJob _job;

        public JobProgress(BackgroundJob job)
        {
            _job = job;
        }

        public bool IsCanceled => _job.IsCancellationRequested;

        public bool HasUI => true;

        public UpdateProgressResponse UpdateProgress(IProgressStatus status)
        {
            _job.UpdateProgress(status.Message, status.PercentComplete);
            return IsCanceled ? UpdateProgressResponse.cancel : UpdateProgressResponse.normal;
        }
    }
}

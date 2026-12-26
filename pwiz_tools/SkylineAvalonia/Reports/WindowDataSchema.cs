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

using pwiz.Common.DataBinding;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Results;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>
/// The data schema of the live reports. A change made through it, such as a paste into a grid, becomes a
/// change of the main window's document, with the audit log entry Skyline makes for it.
/// </summary>
internal sealed class WindowDataSchema : SkylineDataSchema
{
    private readonly ISkylineDocumentWindow _window;

    public WindowDataSchema(SrmDocument document, ISkylineDocumentWindow window, DataSchemaLocalizer? localizer = null)
        : base(Container(document), localizer ?? GetLocalizedSchemaLocalizer())
    {
        _window = window;
    }

    public override ISkylineDocumentWindow SkylineWindow => _window;

    /// <summary>A click on a target's name in a grid selects the target, as in Skyline.</summary>
    public override void SelectDocNode(IdentityPath identityPath)
    {
        _window.SelectedPath = identityPath;
    }

    private static MemoryDocumentContainer Container(SrmDocument document)
    {
        var container = new MemoryDocumentContainer();
        container.SetDocument(document, container.Document);
        return container;
    }
}

/// <summary>
/// The main window as Skyline's data binding sees it: its document, which it changes as one step of
/// Edit > Undo, its selection and its replicate. UI thread only.
/// </summary>
internal sealed class MainDocumentWindow : ISkylineDocumentWindow
{
    private readonly MainWindow _mainWindow;

    public MainDocumentWindow(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
    }

    public SrmDocument.DOCUMENT_TYPE ModeUI => _mainWindow.ModeUI;

    public string? DocumentFilePath => _mainWindow.DocumentFilePath;

    public bool HasSequenceTree => true;

    public void ModifyDocument(string description, Func<SrmDocument, SrmDocument> act, Func<SrmDocumentPair, AuditLogEntry> logFunc)
    {
        ModifyDocument(description, null, act, null, null, logFunc);
    }

    /// <summary>Changes the document as Skyline's ModifyDocument does, logging what <paramref name="logFunc"/> makes of it.</summary>
    public void ModifyDocument(string description, IUndoState? undoState, Func<SrmDocument, SrmDocument> act,
        Action? onModifying, Action? onModified, Func<SrmDocumentPair, AuditLogEntry> logFunc)
    {
        ModifyDocument(description, DocumentModifier.Create(act, logFunc), onModifying, onModified);
    }

    /// <summary>
    /// Changes the document by <paramref name="modifier"/>, which makes the audit log entry with the change, as
    /// Skyline's ModifyDocument taking an IDocumentModifier does.
    /// </summary>
    public void ModifyDocument(string description, IDocumentModifier modifier, Action? onModifying = null, Action? onModified = null)
    {
        var before = _mainWindow.Document ?? throw new InvalidOperationException(@"No document is open.");
        onModifying?.Invoke();
        var modified = modifier.ModifyDocument(before, ModeUI);
        if (modified == null)
            return;
        var entry = modified.AuditLogEntry;
        if (entry is { IsSkip: true })
        {
            // A skipped entry marks a change that left the document as it was but for its audit log, such as
            // the reason typed for an entry: it is made without an entry of its own or a step of Edit > Undo
            if (!ReferenceEquals(modified.Document.AuditLog, before.AuditLog))
            {
                onModified?.Invoke();
                _mainWindow.ModifyDocumentNoUndo(modified.Document);
            }
            return;
        }
        if (entry != null)
        {
            // The entry's undo takes back its change and every change made since
            int undoCount = _mainWindow.History.UndoCount;
            entry = entry.ChangeUndoAction(_ =>
            {
                int changesSince = _mainWindow.History.UndoCount - undoCount;
                if (changesSince > 0)
                    _mainWindow.UndoRedo(-changesSince);
            });
        }
        var after = AuditLogEntry.UpdateDocument(entry, SrmDocumentPair.Create(before, modified.Document, ModeUI));
        onModified?.Invoke();
        // A change is listed for Edit > Undo as its audit log entry describes it
        _mainWindow.ModifyDocument(entry?.UndoRedo.ToString() ?? description, after);
    }

    public IdentityPath? SelectedPath
    {
        get => _mainWindow.State?.Selection.FirstOrDefault();
        set
        {
            if (value != null)
                _mainWindow.Select(new[] { value });
        }
    }

    public int SelectedResultsIndex
    {
        get => _mainWindow.State?.ReplicateIndex ?? 0;
        set => _mainWindow.SelectReplicate(value);
    }

    // Links in a grid's cells go to these. The Avalonia grids show cells as text, without links.
    public void ShowCalibrationForm(bool singleBatch)
    {
    }

    public void ZoomChromatogramToPeak(string replicateName, double startTime, double endTime)
    {
    }

    public void ShowGraphFullScan(IScanProvider scanProvider, int transitionIndex, int scanIndex, int? optStep)
    {
        _mainWindow.ShowGraphFullScan(new ChromatogramScan(scanProvider, transitionIndex, scanIndex, optStep));
    }
}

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

using System.Diagnostics;
using Avalonia;
using Avalonia.Threading;
using pwiz.ProteomeDatabase.Fasta;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Ui;
using SkylineTool;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// Avalonia Skyline as <see cref="ISkylineApp"/> sees it: its main window and the windows it shows.
/// </summary>
public sealed class AvaloniaSkylineApp : ISkylineApp
{
    private readonly MainWindow _mainWindow;
    private readonly UiWindows _windows;

    internal AvaloniaSkylineApp(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        _windows = new UiWindows(mainWindow);
    }

    /// <summary>Avalonia Skyline's application, for a platform to be chosen and the application started.</summary>
    public static AppBuilder Configure() => AppBuilder.Configure<App>().LogToTrace();

    /// <summary>Shows a new main window, with no document, in an application already started. UI thread only.</summary>
    public static AvaloniaSkylineApp ShowMainWindow()
    {
        var mainWindow = new MainWindow(null);
        mainWindow.Show();
        return new AvaloniaSkylineApp(mainWindow);
    }

    /// <summary>How long to give the UI thread to answer before giving up. One that is free does it at once.</summary>
    public int UiThreadTimeoutMillis
    {
        get => _windows.UiThreadTimeoutMillis;
        set => _windows.UiThreadTimeoutMillis = value;
    }

    /// <summary>
    /// True to ask for files in a window of Skyline's own, which a caller drives as the WinForms Skyline's
    /// native file dialogs, rather than in the operating system's picker.
    /// </summary>
    public bool InAppFileDialogs
    {
        get => OnUiThread(() => _mainWindow.FileDialogs.InApp);
        set => OnUiThread(() => _mainWindow.FileDialogs.InApp = value);
    }

    /// <summary>
    /// Where protein details missing from a background proteome are looked up, as a functional test sets
    /// SkylineWindow.BackgroundProteomeManager.FastaImporter to keep it off the web. Null for the web.
    /// </summary>
    public WebEnabledFastaImporter? ProteinMetadataImporter
    {
        set => OnUiThread(() => _mainWindow.ProteinMetadataImporter = value);
    }

    /// <summary>Closes the main window without offering to save changes.</summary>
    // Not through OnUiThread, which gives up when the window closes, as this closes it
    public void Close() => Dispatcher.UIThread.Invoke(_mainWindow.CloseDiscardingChanges);

    public SrmDocument? Document => OnUiThread(() => _mainWindow.Document);

    public string? DocumentFilePath => OnUiThread(() => _mainWindow.DocumentFilePath);

    public SrmDocument.DOCUMENT_TYPE ModeUI
    {
        get => OnUiThread(() => _mainWindow.ModeUI);
        set => OnUiThread(() => _mainWindow.SetModeUI(value));
    }

    public bool Dirty => OnUiThread(() => _mainWindow.Dirty);

    public bool IsDocumentLoaded => OnUiThread(() => _mainWindow.IsDocumentLoaded);

    public void NewDocument() => OnUiThread(() => _mainWindow.CreateNewDocument());

    // The document loads on this thread, as File > Open loads it off the UI thread
    public void OpenDocument(string path) => _mainWindow.OpenDocument(path);

    public void SaveDocument(string path) => _mainWindow.SaveDocument(path);

    public void ModifyDocument(string description, Func<SrmDocument, SrmDocument> act,
        Func<SrmDocumentPair, AuditLogEntry> logFunc)
    {
        OnUiThread(() => _mainWindow.DocumentWindow.ModifyDocument(description, act, logFunc));
    }

    public IList<string> UndoDescriptions => OnUiThread(() => _mainWindow.History.UndoDescriptions.ToList());

    public IList<string> RedoDescriptions => OnUiThread(() => _mainWindow.History.RedoDescriptions.ToList());

    public void UndoRedo(int position) => OnUiThread(() => _mainWindow.UndoRedo(position));

    public IdentityPath? SelectedPath
    {
        get => OnUiThread(() => _mainWindow.DocumentWindow.SelectedPath);
        set => OnUiThread(() => _mainWindow.DocumentWindow.SelectedPath = value);
    }

    public IList<IdentityPath> SelectedPaths
    {
        get => OnUiThread(() => _mainWindow.SelectedPaths);
        set => OnUiThread(() => _mainWindow.Select(value.ToList()));
    }

    public int SelectedResultsIndex
    {
        get => OnUiThread(() => _mainWindow.DocumentWindow.SelectedResultsIndex);
        set => OnUiThread(() => _mainWindow.DocumentWindow.SelectedResultsIndex = value);
    }

    public IUiWindow MainWindow => _windows.MainWindow;

    public IList<IUiWindow> OpenWindows => _windows.OpenWindows;

    public IUiWindow GetWindow(string formId) => _windows.GetWindow(formId);

    public ActionResult ClickMainMenuItem(string menuPath) => _windows.ClickMainMenuItem(menuPath);

    // Long enough to open a large raw file and read a scan of it
    private const int SCAN_TIMEOUT_MILLIS = 120 * 1000;
    private const int SCAN_POLL_MILLIS = 50;

    public void ShowFullScan(double retentionTime, IdentityPath transitionPath)
    {
        if (!OnUiThread(() => _mainWindow.ShowFullScan(retentionTime, transitionPath?.Child)))
        {
            throw new ArgumentException(string.Format(
                @"No chromatogram shown in the chosen replicate can show a full scan at retention time {0}.", retentionTime));
        }
        var stopwatch = Stopwatch.StartNew();
        while (!OnUiThread(() => _mainWindow.FullScanGraph?.IsComplete ?? true))
        {
            if (stopwatch.ElapsedMilliseconds > SCAN_TIMEOUT_MILLIS)
                throw new TimeoutException(@"The scan was not read in time.");
            Thread.Sleep(SCAN_POLL_MILLIS);
        }
    }

    public void FreezeImportProgress(ImportProgressFreeze freeze) => OnUiThread(() => _mainWindow.FreezeImportProgress(freeze));

    public bool IsImportProgressFrozen => OnUiThread(() => _mainWindow.ImportWindow?.IsReadyForScreenshot ?? false);

    public void ReleaseImportProgress() => OnUiThread(_mainWindow.ReleaseImportProgress);

    private void OnUiThread(Action action) => _windows.OnUiThread(() =>
    {
        action();
        return true;
    });

    private T OnUiThread<T>(Func<T> func) => _windows.OnUiThread(func);
}

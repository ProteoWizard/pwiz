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

// IJsonToolService and its models predate nullable annotations
#nullable disable

using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.ElementLocators;
using pwiz.Skyline.Model.ElementLocators.ExportAnnotations;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineAvalonia.Graphs;
using pwiz.SkylineAvalonia.Reports;
using SkylineTool;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// The JSON tool service of Avalonia Skyline, which the AI Connector and the Skyline MCP server talk to.
/// Everything that needs only the document comes from <see cref="JsonToolService"/>, shared with Skyline;
/// this adds the selection and replicate of the main window, and the data and pictures of its graphs. What
/// needs Skyline's other windows (forms, the graphs not yet ported, tutorials, editing the document) answers
/// with an error saying what this Skyline can do.
/// </summary>
internal sealed class AvaloniaJsonToolService : JsonToolService, IJsonToolService
{
    // How long to give the UI thread to answer. One that is free does it at once.
    private const int UI_THREAD_TIMEOUT_MILLIS = 2000;
    // How long a dismissed dialog may take to close, as one that saves on OK does
    private const int DISMISS_TIMEOUT_MILLIS = 30000;
    // How long closing waits for the answer to a request being served
    private const int SHUTDOWN_RESPONSE_TIMEOUT_MILLIS = 2000;
    // How long a grid verb waits for a report to run, and how often it looks
    private const int REPORT_TIMEOUT_MILLIS = 30000;
    private const int REPORT_POLL_MILLIS = 100;
    private const string MESSAGE_SKYLINE_CLOSED = @"Skyline closed.";
    private const string GRAPH_FILE_PREFIX = @"skyline-graph";
    private const string FORM_FILE_PREFIX = @"skyline-form";
    private const string EXT_PNG = @".png";
    private const string MIME_TYPE_PNG = @"image/png";

    private readonly MainWindow _mainWindow;
    private readonly TaskCompletionSource _mainWindowClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public AvaloniaJsonToolService(MainWindow mainWindow, string toolServiceName) : base(toolServiceName)
    {
        _mainWindow = mainWindow;
    }

    protected override SrmDocument Document => _mainWindow.State?.Document;
    protected override string DocumentFilePath => _mainWindow.State?.DocumentPath;
    protected override SrmDocument.DOCUMENT_TYPE ModeUI => Document?.DocumentType ?? SrmDocument.DOCUMENT_TYPE.none;
    protected override bool HasUnsavedChanges => OnUiThread(() => _mainWindow.Dirty);

    public SelectionInfo GetSelection()
    {
        var state = _mainWindow.State;
        if (state == null)
            return new SelectionInfo { Locators = Array.Empty<string>() };
        var elementRefs = new ElementRefs(state.Document);
        return new SelectionInfo
        {
            Locators = state.Selection.Select(path => elementRefs.GetNodeRef(path)?.ToString())
                .Where(locator => locator != null).ToArray()
        };
    }

    public string GetSelectionText()
    {
        return Dispatcher.UIThread.Invoke(() => _mainWindow.SelectedNodeText);
    }

    /// <summary>
    /// The locator of the selection at a level of the tree ("molecule", "precursor", ...), taken from
    /// the first selected node, or of the replicate chosen in the toolbar.
    /// </summary>
    public string GetSelectedElementLocator(string elementType)
    {
        var state = RequireState();
        var document = state.Document;
        if (elementType == ReplicateRef.PROTOTYPE.ElementType)
        {
            var chromatograms = document.Settings.MeasuredResults?.Chromatograms;
            if (chromatograms == null || state.ReplicateIndex >= chromatograms.Count)
                return null;
            return ReplicateRef.FromChromatogramSet(chromatograms[state.ReplicateIndex]).ToString();
        }

        SrmDocument.Level level;
        if (elementType == TransitionRef.PROTOTYPE.ElementType)
            level = SrmDocument.Level.Transitions;
        else if (elementType == PrecursorRef.PROTOTYPE.ElementType)
            level = SrmDocument.Level.TransitionGroups;
        else if (elementType == MoleculeRef.PROTOTYPE.ElementType)
            level = SrmDocument.Level.Molecules;
        else if (elementType == MoleculeGroupRef.PROTOTYPE.ElementType)
            level = SrmDocument.Level.MoleculeGroups;
        else
            throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Unsupported element type:", elementType));

        var selectedPath = state.Selection.FirstOrDefault();
        if (selectedPath == null || selectedPath.Length <= (int)level)
            return null;
        return new ElementRefs(document).GetNodeRef(selectedPath.GetPathTo((int)level))?.ToString();
    }

    public void SetSelectedElement(string elementLocator, string additionalLocators = null)
    {
        var document = RequireState().Document;
        var locators = new[] { elementLocator }.Concat(
            (additionalLocators ?? string.Empty).Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries));
        var paths = new List<IdentityPath>();
        foreach (var locator in locators)
        {
            if (!(ElementRefs.FromObjectReference(ElementLocator.Parse(locator.Trim())) is NodeRef nodeRef))
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Not a document tree element:", locator));
            var path = nodeRef.ToIdentityPath(document) ??
                       throw new ArgumentException(LlmInstruction.SpaceSeparate(@"No such element in the document:", locator));
            paths.Add(path);
        }
        Dispatcher.UIThread.Invoke(() => _mainWindow.Select(paths));
    }

    public string GetReplicateName()
    {
        var state = _mainWindow.State;
        var chromatograms = state?.Document.Settings.MeasuredResults?.Chromatograms;
        if (chromatograms == null || state.ReplicateIndex >= chromatograms.Count)
            return null;
        return chromatograms[state.ReplicateIndex].Name;
    }

    public void SetReplicate(string replicateName)
    {
        var chromatograms = RequireState().Document.Settings.MeasuredResults?.Chromatograms ??
                            throw new InvalidOperationException(LlmInstruction.SpaceSeparate(@"Document has no results"));
        int index = chromatograms.ToList().FindIndex(chromatogram => chromatogram.Name == replicateName);
        if (index < 0)
            throw new ArgumentException(LlmInstruction.SpaceSeparate(@"Replicate not found:", replicateName));
        Dispatcher.UIThread.Invoke(() => _mainWindow.SelectReplicate(index));
    }

    /// <summary>
    /// Avalonia Skyline has no UI mode of its own yet: it shows the document as its contents are.
    /// </summary>
    public string GetUiMode()
    {
        return ModeUI.ToString();
    }

    /// <summary>
    /// Avalonia Skyline opens no modal windows the server could wait on.
    /// </summary>
    /// <summary>The windows open over the main window: the dialogs the actions of the connector left open.</summary>
    public int ModalNestingCount()
    {
        return OnUiThread(() => new OpenForms(_mainWindow).Windows.Count(window => !ReferenceEquals(window, _mainWindow)));
    }

    /// <summary>
    /// The windows and docked panels, described on the UI thread. The form verbs cannot drive them yet.
    /// </summary>
    public FormInfo[] GetOpenForms()
    {
        return OnUiThread(() => new OpenForms(_mainWindow).GetForms());
    }

    /// <summary>
    /// Writes the graph's data, as tab-separated text, to a file and returns its path, or the empty
    /// string when the graph shows a message instead of data.
    /// </summary>
    public string GetGraphData(string formId, string filePath = null)
    {
        string data = OnUiThread(() => FindGraph(formId).GetData());
        if (data.Length == 0)
            return string.Empty;
        filePath ??= GetMcpTmpFilePath(GRAPH_FILE_PREFIX, FormTitle(formId), TextUtil.EXT_TSV);
        WriteFile(filePath, path => File.WriteAllText(path, data));
        return filePath.ToForwardSlashPath();
    }

    /// <summary>Writes the graph as a PNG to a file and returns its path.</summary>
    public string GetGraphImage(string formId, string filePath = null)
    {
        var bytes = GetGraphPng(formId);
        filePath ??= GetMcpTmpFilePath(GRAPH_FILE_PREFIX, FormTitle(formId), EXT_PNG);
        WriteFile(filePath, path => File.WriteAllBytes(path, bytes));
        return filePath.ToForwardSlashPath();
    }

    /// <summary>The graph as PNG bytes, with a path the caller may write them to, which this does not write.</summary>
    public ImageBytesMetadata GetGraphImageBytes(string formId)
    {
        return new ImageBytesMetadata
        {
            Data = GetGraphPng(formId),
            FilePath = GetMcpTmpFilePath(GRAPH_FILE_PREFIX, FormTitle(formId), EXT_PNG).ToForwardSlashPath(),
            MimeType = MIME_TYPE_PNG,
        };
    }

    /// <summary>Writes the window or panel as a PNG to a file and returns its path.</summary>
    public string GetFormImage(string formId, string filePath = null)
    {
        var bytes = OnUiThread(() => GetFormPng(formId));
        filePath ??= GetMcpTmpFilePath(FORM_FILE_PREFIX, FormTitle(formId), EXT_PNG);
        WriteFile(filePath, path => File.WriteAllBytes(path, bytes));
        return filePath.ToForwardSlashPath();
    }

    /// <summary>
    /// The window or panel as PNG bytes, drawn from Skyline's own controls rather than copied from the
    /// screen, so nothing covering it shows and no other application is captured.
    /// </summary>
    public ImageBytesMetadata GetFormImageBytes(string formId)
    {
        return new ImageBytesMetadata
        {
            Data = OnUiThread(() => GetFormPng(formId)),
            FilePath = GetMcpTmpFilePath(FORM_FILE_PREFIX, FormTitle(formId), EXT_PNG).ToForwardSlashPath(),
            MimeType = MIME_TYPE_PNG,
        };
    }

    // UI thread only
    private byte[] GetFormPng(string formId)
    {
        var form = new OpenForms(_mainWindow).FindForm(formId)
                   ?? throw new ArgumentException(@"No open form has the id " + formId + @". Call get_open_forms for the ids of the open forms.");
        var size = form.Bounds.Size;
        if (!form.IsEffectivelyVisible || size.Width < 1 || size.Height < 1)
            throw new ArgumentException(@"The form " + formId + @" is not shown, as when it is behind another tab. Show it first.");
        double scale = TopLevel.GetTopLevel(form)?.RenderScaling ?? 1;
        var pixelSize = new PixelSize((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale));
        using var bitmap = new RenderTargetBitmap(pixelSize, new Vector(96 * scale, 96 * scale));
        // Subpixel text needs an opaque background, which a bitmap of one panel lacks, so it is drawn
        // unsmoothed unless the panel asks for plain smoothing while it is drawn
        var textRenderingMode = TextOptions.GetTextRenderingMode(form);
        TextOptions.SetTextRenderingMode(form, TextRenderingMode.Antialias);
        try
        {
            bitmap.Render(form);
        }
        finally
        {
            TextOptions.SetTextRenderingMode(form, textRenderingMode);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }

    private byte[] GetGraphPng(string formId)
    {
        return OnUiThread(() => FindDrawnGraph(formId).GetImageBytes()!);
    }

    /// <summary>
    /// Clicks an item of the main window's menu bar by its visible path. The click runs after this
    /// returns; Avalonia Skyline opens no modal windows, so there is no dialog to report.
    /// </summary>
    public ActionResult ClickMainMenuItem(string menuPath)
    {
        return Gesture(() => new MenuClicker(_mainWindow.MainMenu, @"the menu bar").Click(menuPath));
    }

    /// <summary>The graph's visible range in data units.</summary>
    public Rectangle GetGraphZoom(string formId)
    {
        return OnUiThread(() => ToRectangle(FindDrawnGraph(formId).GetZoom()));
    }

    /// <summary>
    /// Zooms the graph's X axis to the bounds' left and right, as dragging across it does, and
    /// returns the range it then shows. An equal left and right leave X alone. The Y axis is not
    /// zoomed: it fits what is visible, as it does for a user, who cannot zoom it either.
    /// </summary>
    public Rectangle ZoomGraphTo(string formId, Rectangle bounds)
    {
        return OnUiThread(() =>
        {
            var graph = FindDrawnGraph(formId);
            if (bounds.Left != bounds.Right)
                graph.DragZoom(bounds.Left, bounds.Right);
            return ToRectangle(graph.GetZoom());
        });
    }

    /// <summary>
    /// A click on the graph where the bounds have no size, a drag from left to right otherwise,
    /// which zooms. What a click does is the graph's: on a replicate graph it chooses the replicate.
    /// </summary>
    public ActionResult ClickGraph(string formId, Rectangle bounds)
    {
        return OnUiThread(() =>
        {
            var graph = FindDrawnGraph(formId);
            if (bounds.Left == bounds.Right && bounds.Top == bounds.Bottom)
            {
                if (!graph.ClickAt(bounds.Left, bounds.Top))
                    throw new ArgumentException(@"The point is outside the graph's axes. Call get_graph_zoom for its range.");
            }
            else if (!graph.DragZoom(bounds.Left, bounds.Right))
            {
                throw new ArgumentException(@"A drag needs a left and right that differ.");
            }
            return new ActionResult { Completed = true };
        });
    }

    // UI thread only
    private GraphView FindDrawnGraph(string formId)
    {
        var graph = FindGraph(formId);
        if (!graph.HasPlot)
            throw new ArgumentException(@"The graph " + formId + @" shows a message, not a graph: " + graph.Message);
        return graph;
    }

    private static Rectangle ToRectangle((double Left, double Right, double Bottom, double Top) zoom)
    {
        return new Rectangle { Left = zoom.Left, Right = zoom.Right, Bottom = zoom.Bottom, Top = zoom.Top };
    }

    // UI thread only
    private GraphView FindGraph(string formId)
    {
        return new OpenForms(_mainWindow).FindGraph(formId)
               ?? throw new ArgumentException(@"No open graph has the id " + formId + @". Call get_open_forms for the ids of the open graphs.");
    }

    // A form's title is its id after the type
    private static string FormTitle(string formId)
    {
        int colon = formId.IndexOf(':');
        return colon >= 0 ? formId.Substring(colon + 1) : formId;
    }

    private static void WriteFile(string filePath, Action<string> write)
    {
        DirectoryEx.CreateForFilePath(filePath);
        using var saver = new FileSaver(filePath);
        write(saver.SafeName);
        saver.Commit();
    }

    /// <summary>
    /// Runs a function on the UI thread and returns its result, or throws if the UI thread is too
    /// busy to run it in time.
    /// </summary>
    private T OnUiThread<T>(Func<T> func)
    {
        var task = Dispatcher.UIThread.InvokeAsync(func).GetTask();
        // WaitAny, unlike Wait, does not throw when the function did, and GetResult throws what it threw
        // rather than an AggregateException around it
        if (Task.WaitAny(new Task[] { task, _mainWindowClosed.Task }, UI_THREAD_TIMEOUT_MILLIS) < 0)
        {
            throw new TimeoutException(LlmInstruction.SpaceSeparate(@"Skyline's user interface is busy and did",
                @"not answer in time. Try again."));
        }
        if (!task.IsCompleted)
            throw new InvalidOperationException(MESSAGE_SKYLINE_CLOSED);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Called as the main window closes, on the UI thread. A request still being served, like the dismissal of
    /// the save-changes prompt that closed it, stops waiting for the UI thread and gets its answer sent before
    /// the process ends.
    /// </summary>
    public void Shutdown()
    {
        _mainWindowClosed.TrySetResult();
        WaitForResponseSent(SHUTDOWN_RESPONSE_TIMEOUT_MILLIS);
        Dispose();
    }

    // ===== Changing the document =====

    public string RunCommand(string[] args) => RunCommandImpl(args);
    public string RunCommandSilent(string[] args) => RunCommandImpl(args);

    /// <summary>
    /// Runs SkylineCmd's arguments on the open document, as Skyline does for the AI Connector: --in, --new and
    /// --save open, make and save the document of the window, and a document the command changes becomes the
    /// window's, as one step of Edit > Undo. The command runs on this pipe thread, so the window stays live.
    /// </summary>
    private string RunCommandImpl(string[] args)
    {
        var (documentBefore, path) = OnUiThread(() => (_mainWindow.Document, _mainWindow.DocumentFilePath));
        var output = new StringWriter();
        var operations = new MainWindowDocumentOperations(_mainWindow, documentBefore);
        SrmDocument documentAfter;
        Dispatcher.UIThread.Post(() => _mainWindow.ShowStatus(@"Running command: " + string.Join(@" ", args)));
        try
        {
            using var commandLine = new CommandLine(new CommandStatusWriter(output), documentBefore, path)
            {
                DocumentOperations = operations,
            };
            commandLine.Run(args, true);
            documentAfter = commandLine.Document;
        }
        finally
        {
            Dispatcher.UIThread.Post(() => _mainWindow.ShowStatus(@"Ready"));
        }

        if (documentAfter != null && !ReferenceEquals(documentAfter, operations.WindowDocument))
        {
            Dispatcher.UIThread.Invoke(() =>
            {
                if (!ReferenceEquals(_mainWindow.Document, operations.WindowDocument))
                {
                    throw new InvalidOperationException(LlmInstruction.SpaceSeparate(
                        @"The document changed in Skyline while the command ran, so the command's changes were not",
                        @"applied. Run it again."));
                }
                _mainWindow.ModifyDocument(@"Run command", AddRanCommandEntry(documentAfter, args));
            });
        }
        return output.ToString();
    }

    // ===== Importing text =====

    /// <summary>
    /// Imports FASTA text as pasting it into Skyline does. When proteins come out with no peptides and the
    /// caller has not said whether to keep them, Skyline asks, and the question is the dialog the result names.
    /// </summary>
    public ActionResult ImportFasta(string textFasta, string keepEmptyProteins = null)
    {
        bool? keepEmpty = keepEmptyProteins == null ? null : bool.Parse(keepEmptyProteins);
        var before = CurrentDocument();
        var imported = before.ImportFasta(new StringReader(textFasta), ProgressMonitor, Helpers.CountLinesInString(textFasta),
            false, null, out _, out int emptyProteins);
        var message = new MessageInfo(MessageType.imported_fasta_paste, imported.DocumentType);
        if (emptyProteins == 0 || keepEmpty == true)
            return ApplyImport(@"Import FASTA", before, imported, message, textFasta);
        var withoutEmpty = ImportPeptideSearch.RemoveProteinsByPeptideCount(imported, 1);
        if (keepEmpty == false)
            return ApplyImport(@"Import FASTA", before, withoutEmpty, message, textFasta);

        return Gesture(() =>
        {
            string question = string.Format(CultureInfo.CurrentCulture,
                @"Importing the FASTA made {0} proteins with no peptides that pass the filter settings.{1}{1}Keep them? Yes keeps them, No removes them, and Cancel imports nothing.",
                emptyProteins, Environment.NewLine);
            MessageDialog.ShowAsync(_mainWindow, question, MainWindow.AppName, MessageButtons.YesNoCancel).ContinueWith(task =>
            {
                var answer = task.Result;
                if (answer == MessageResult.Cancel)
                    return;
                if (!ReferenceEquals(_mainWindow.Document, before))
                {
                    _mainWindow.ShowStatus(@"The document changed while Skyline asked about empty proteins, so the FASTA was not imported.");
                    return;
                }
                _mainWindow.ModifyDocument(@"Import FASTA",
                    AddEntry(answer == MessageResult.Yes ? imported : withoutEmpty, message, textFasta));
            }, TaskScheduler.FromCurrentSynchronizationContext());
        });
    }

    /// <summary>Adds the molecules of a small molecule transition list in CSV, with its column headers.</summary>
    public void InsertSmallMoleculeTransitionList(string textCsv)
    {
        var before = CurrentDocument();
        var reader = new SmallMoleculeTransitionListCSVReader(MassListInputs.ReadLinesFromText(textCsv));
        if (reader.RowCount == 0)
            throw new InvalidDataException(Resources.MassListImporter_Import_Empty_transition_list);
        var after = reader.CreateTargets(before, null, out _);
        int transitionCount = reader.RowCount - 1;
        var message = new MessageInfo(transitionCount == 1
            ? MessageType.pasted_single_small_molecule_transition
            : MessageType.pasted_small_molecule_transition_list, after.DocumentType, transitionCount);
        ApplyImport(@"Insert small molecule transition list", before, after, message, textCsv);
    }

    /// <summary>Sets properties of the document's elements from CSV text whose first column locates each element.</summary>
    public ActionResult ImportProperties(string csvText)
    {
        var before = CurrentDocument();
        var after = new DocumentAnnotations(before).ReadAnnotationsFromTextReader(RequestCancellation, new StringReader(csvText));
        var message = new MessageInfo(MessageType.imported_annotations, after.DocumentType, @"Import properties from MCP");
        return ApplyImport(@"Import properties", before, after, message, null);
    }

    private SrmDocument CurrentDocument()
    {
        return OnUiThread(() => _mainWindow.Document)
               ?? throw new InvalidOperationException(@"No document is open in Skyline.");
    }

    /// <summary>
    /// Makes an import's document the window's, as one step of Edit > Undo, unless the document changed in
    /// Skyline while the import was read.
    /// </summary>
    private ActionResult ApplyImport(string description, SrmDocument before, SrmDocument after, MessageInfo message, string extraInfo)
    {
        if (ReferenceEquals(before, after))
            return new ActionResult { Completed = true, Message = @"The document did not change." };
        return OnUiThread(() =>
        {
            if (!ReferenceEquals(_mainWindow.Document, before))
            {
                throw new InvalidOperationException(LlmInstruction.SpaceSeparate(
                    @"The document changed in Skyline while the import was read, so it was not applied. Try again."));
            }
            _mainWindow.ModifyDocument(description, AddEntry(after, message, extraInfo));
            return new ActionResult { Completed = true };
        });
    }

    private static SrmDocument AddEntry(SrmDocument document, MessageInfo message, string extraInfo)
    {
        if (!document.Settings.DataSettings.AuditLogging)
            return document;
        return AuditLogEntry.CreateSingleMessageEntry(message, extraInfo).AppendEntryToDocument(document);
    }

    private static SrmDocument AddRanCommandEntry(SrmDocument document, string[] args)
    {
        if (!document.Settings.DataSettings.AuditLogging)
            return document;
        return AuditLogEntry.CreateSimpleEntry(MessageType.ran_command_line, document.DocumentType, args.Cast<object>().ToArray())
            .AppendEntryToDocument(document);
    }

    /// <summary>
    /// --in, --new and --save of a command run in Skyline: they open, make and save the window's document,
    /// which a user's unsaved changes protect unless the command says to discard them.
    /// </summary>
    private sealed class MainWindowDocumentOperations : IDocumentOperations
    {
        private readonly MainWindow _mainWindow;

        public MainWindowDocumentOperations(MainWindow mainWindow, SrmDocument windowDocument)
        {
            _mainWindow = mainWindow;
            WindowDocument = windowDocument;
        }

        /// <summary>The document the window has from this command, to tell a change the user made meanwhile.</summary>
        public SrmDocument WindowDocument { get; private set; }

        public bool Dirty => Dispatcher.UIThread.Invoke(() => _mainWindow.Dirty);

        public SrmDocument OpenDocument(string skylineFile)
        {
            return WindowDocument = _mainWindow.OpenDocument(skylineFile);
        }

        public SrmDocument NewDocument(string skylineFile, bool overwrite)
        {
            return WindowDocument = Dispatcher.UIThread.Invoke(() =>
            {
                if (skylineFile != null && overwrite)
                {
                    FileEx.SafeDelete(skylineFile);
                    FileEx.SafeDelete(Path.ChangeExtension(skylineFile, ChromatogramCache.EXT));
                }
                var document = _mainWindow.CreateNewDocument();
                if (skylineFile != null)
                    _mainWindow.SaveDocument(skylineFile);
                return document;
            });
        }

        public bool SaveDocument(SrmDocument doc, string saveFile)
        {
            Dispatcher.UIThread.Invoke(() =>
            {
                // A change the command made before --save, such as --refine, is one to undo
                if (!ReferenceEquals(doc, _mainWindow.Document))
                    _mainWindow.ModifyDocument(@"Run command", doc);
                WindowDocument = _mainWindow.Document;
            });
            string path = saveFile ?? Dispatcher.UIThread.Invoke(() => _mainWindow.DocumentFilePath) ??
                          throw new InvalidOperationException(LlmInstruction.SpaceSeparate(
                              @"The document has never been saved. Give a file to save it to with --out."));
            _mainWindow.SaveDocument(path);
            return true;
        }
    }

    public UndoRedoEntry[] GetUndoRedo()
    {
        var (undo, redo) = OnUiThread(() => (_mainWindow.History.UndoDescriptions, _mainWindow.History.RedoDescriptions));
        // -1 is the latest change undo would take back, 1 the next redo would make again
        return undo.Select((description, i) => new UndoRedoEntry { Index = -1 - i, Description = description })
            .Concat(redo.Select((description, i) => new UndoRedoEntry { Index = 1 + i, Description = description }))
            .ToArray();
    }

    public void SetUndoRedoPosition(int index)
    {
        OnUiThread(() =>
        {
            int available = index < 0 ? _mainWindow.History.UndoCount : _mainWindow.History.RedoCount;
            if (Math.Abs(index) > available)
            {
                throw new ArgumentOutOfRangeException(nameof(index), LlmInstruction.Format(
                    @"{0} index {1} is out of range. Only {2} steps are available.", index < 0 ? @"Undo" : @"Redo",
                    index, available));
            }
            _mainWindow.UndoRedo(index);
            return true;
        });
    }

    // ===== The controls of windows and panels =====

    public ControlInfo[] GetControls(string formId)
    {
        return OnUiThread(() => Controls(formId).Describe());
    }

    public ActionResult ClickFormButton(string formId, string button)
    {
        return Gesture(() => FormControls.Click(Controls(formId).Find(button, FormControls.IsClickable, @"button")));
    }

    public ActionResult SetFormValue(string formId, string controlId, string value)
    {
        return Gesture(() => FormControls.SetValue(Controls(formId).Find(controlId, FormControls.IsValued, @"field"), value));
    }

    public string GetFormValue(string formId, string controlId)
    {
        return OnUiThread(() => FormControls.GetValue(Controls(formId).Find(controlId, FormControls.IsValued, @"field")));
    }

    public string[] GetOptions(string formId, string controlId)
    {
        return OnUiThread(() => FormControls.Options(Controls(formId).Find(controlId, FormControls.IsList, @"list")));
    }

    public ActionResult DismissWithButton(string formId, string button)
    {
        return Dismiss(formId, controls => FormControls.Click(controls.Find(button, FormControls.IsClickable, @"button")));
    }

    public ActionResult DismissWithAcceptButton(string formId)
    {
        return Dismiss(formId, controls => FormControls.Click(controls.DefaultButton ?? throw new InvalidOperationException(
            LlmInstruction.SpaceSeparate(@"The form", formId, @"has no default button. Click the button to use with",
                @"click_form_button or dismiss_with_button."))));
    }

    public ActionResult DismissWithCancelButton(string formId)
    {
        return Dismiss(formId, controls =>
        {
            if (controls.CancelButton is { } cancel)
                FormControls.Click(cancel);
            else
                FindWindow(formId).Close();
        });
    }

    // UI thread only
    private FormControls Controls(string formId)
    {
        return new FormControls(formId, FindFormControl(formId));
    }

    // UI thread only
    private Control FindFormControl(string formId)
    {
        return new OpenForms(_mainWindow).FindForm(formId)
               ?? throw new ArgumentException(@"No open form has the id " + formId + @". Call get_open_forms for the ids of the open forms.");
    }

    // UI thread only
    private Window FindWindow(string formId)
    {
        return FindFormControl(formId) as Window
               ?? throw new ArgumentException(LlmInstruction.SpaceSeparate(@"The form", formId,
                   @"is a panel of the main window, not a dialog, so it cannot be dismissed."));
    }

    /// <summary>
    /// Does a user's gesture on the UI thread and lets what it starts settle. A window it opened is the dialog
    /// the result names, for the caller to drive next.
    /// </summary>
    private ActionResult Gesture(Action gesture)
    {
        var before = OnUiThread(() =>
        {
            var windows = new OpenForms(_mainWindow).Windows;
            gesture();
            return windows;
        });
        try
        {
            WaitForUiIdle();
            return OnUiThread(() => ResultAfter(before));
        }
        catch (InvalidOperationException) when (_mainWindowClosed.Task.IsCompleted)
        {
            return new ActionResult { Completed = true, Message = MESSAGE_SKYLINE_CLOSED };
        }
    }

    /// <summary>Closes a dialog with one of its buttons, and waits until it has closed.</summary>
    private ActionResult Dismiss(string formId, Action<FormControls> dismiss)
    {
        var (window, before) = OnUiThread(() =>
        {
            var dialog = FindWindow(formId);
            var windows = new OpenForms(_mainWindow).Windows;
            dismiss(Controls(formId));
            return (dialog, windows);
        });
        var stopwatch = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                WaitForUiIdle();
                if (!OnUiThread(() => window.IsVisible))
                    break;
                if (stopwatch.ElapsedMilliseconds > DISMISS_TIMEOUT_MILLIS)
                {
                    return new ActionResult
                    {
                        Completed = false, FormId = formId,
                        Message = LlmInstruction.SpaceSeparate(@"The dialog did not close. It says:",
                            OnUiThread(() => FormControls.WindowText(window))),
                    };
                }
            }
            // A dialog that closes Skyline, as its save-changes prompt does, closes the main window next
            WaitForUiIdle();
            return OnUiThread(() => ResultAfter(before));
        }
        catch (InvalidOperationException) when (_mainWindowClosed.Task.IsCompleted)
        {
            return new ActionResult { Completed = true, Message = MESSAGE_SKYLINE_CLOSED };
        }
    }

    private void WaitForUiIdle()
    {
        // Twice, because a window the gesture opens is shown in a pass after the one that ran the gesture
        for (int i = 0; i < 2; i++)
        {
            var idle = Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).GetTask();
            Task.WaitAny(new[] { idle, _mainWindowClosed.Task }, UI_THREAD_TIMEOUT_MILLIS);
        }
        if (_mainWindowClosed.Task.IsCompleted)
            throw new InvalidOperationException(MESSAGE_SKYLINE_CLOSED);
    }

    // UI thread only
    private ActionResult ResultAfter(IReadOnlyList<Window> before)
    {
        var openForms = new OpenForms(_mainWindow);
        var opened = openForms.Windows.FirstOrDefault(window => !before.Contains(window));
        if (opened == null)
            return new ActionResult { Completed = true };
        var form = openForms.DescribeWindow(opened);
        return new ActionResult { Completed = false, FormId = form.Id, Message = form.DetailedMessage ?? form.Title };
    }

    // ===== Verbs that need Skyline's other windows =====

    public ActionResult SelectSettingsListItems(string listType, string[] itemNames) => throw NotSupported(nameof(SelectSettingsListItems));
    public void ReorderElements(string[] elementLocators) => throw NotSupported(nameof(ReorderElements));
    public void SetUiMode(string mode) => throw NotSupported(nameof(SetUiMode));
    public object PerformAction(UiElementPath path, string action, object value) => throw NotSupported(nameof(PerformAction));
    /// <summary>
    /// Clicks an item of a graph's right-click menu, the only menu a graph has, so the control may be
    /// empty or name the graph; or of a form's drop-down menu, which the control names, or may leave out
    /// when the form has one. A graph's menu is built as a right-click builds it, a drop-down is opened as
    /// its button opens it, and the click is posted.
    /// </summary>
    public ActionResult ClickControlMenuItem(string formId, string control, string menuPath)
    {
        return Gesture(() =>
        {
            if (new OpenForms(_mainWindow).FindGraph(formId) is { } graph)
            {
                new MenuClicker(graph.BuildContextMenu(), @"the graph's right-click menu").Click(menuPath);
                return;
            }
            var button = (Button)Controls(formId).Find(control, FormControls.HasMenu, @"drop-down menu");
            var flyout = (MenuFlyout)button.Flyout!;
            flyout.ShowAt(button);
            new MenuClicker(flyout, @"the drop-down menu").Click(menuPath, flyout.Hide);
        });
    }

    // ===== Grids =====
    // A live report window has one grid, so the grid's name may be left out, and is not checked.

    /// <summary>The headers and the rows a report grid shows, once its report has run.</summary>
    public string GetGridText(string formId, string gridId)
    {
        var grid = WaitForReport(formId);
        return OnUiThread(() => grid.Message is { } message
            ? throw new InvalidOperationException(@"The grid shows no rows. It says: " + message)
            : grid.GetText());
    }

    /// <summary>Makes a cell of a report grid the current one, where a paste starts.</summary>
    public ActionResult SetCurrentCellAddress(string formId, string controlId, int column, int row)
    {
        var grid = WaitForReport(formId);
        OnUiThread(() =>
        {
            grid.SetCurrentCell(column, row);
            return true;
        });
        return new ActionResult { Completed = true };
    }

    /// <summary>Pastes tab-separated text at the current cell of a report grid, as one change of the document.</summary>
    public ActionResult SetGridText(string formId, string controlId, string text)
    {
        var grid = WaitForReport(formId);
        int cellCount = OnUiThread(() => grid.Paste(text));
        return new ActionResult
        {
            Completed = true,
            Message = cellCount == 0
                ? @"No cell changed: the columns the text covers are read-only."
                : string.Format(CultureInfo.InvariantCulture, @"Set {0} cells.", cellCount),
        };
    }

    /// <summary>The report grid of a form, once the report it is running, if any, shows its rows.</summary>
    private ReportGridView WaitForReport(string formId)
    {
        var grid = OnUiThread(() => FindReportGrid(formId));
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            // A change the caller just made starts the report again in the UI thread's next pass
            WaitForUiIdle();
            if (!OnUiThread(() => grid.IsRunning))
                return grid;
            if (stopwatch.ElapsedMilliseconds > REPORT_TIMEOUT_MILLIS)
                throw new TimeoutException(@"The report in " + formId + @" is still running. Try again.");
            Thread.Sleep(REPORT_POLL_MILLIS);
        }
    }

    // UI thread only
    private ReportGridView FindReportGrid(string formId)
    {
        var form = FindFormControl(formId);
        return form as ReportGridView
               ?? form.GetLogicalDescendants().OfType<ReportGridView>().FirstOrDefault()
               ?? throw new ArgumentException(LlmInstruction.SpaceSeparate(@"The form", formId,
                   @"has no grid. Open one from View > Live Reports, such as the Document Grid."));
    }

    public WindowSize ResizeWindow(string formId, int width, int height) => throw NotSupported(nameof(ResizeWindow));
    public ActionResult ShowFullScan(double retentionTime, string replicateName = null, string transitionLocator = null) => throw NotSupported(nameof(ShowFullScan));
    public ActionResult SendText(string formId, string controlId, string text) => throw NotSupported(nameof(SendText));
    public ActionResult SendKeyStroke(string formId, string controlId, string keyStroke) => throw NotSupported(nameof(SendKeyStroke));
    public TutorialListItem[] GetAvailableTutorials() => throw NotSupported(nameof(GetAvailableTutorials));
    public TutorialMetadata GetTutorial(string name, string language = "en", string filePath = null) => throw NotSupported(nameof(GetTutorial));
    public TutorialImageMetadata GetTutorialImage(string name, string imageFilename, string language = "en", string filePath = null) => throw NotSupported(nameof(GetTutorialImage));
    public ImageBytesMetadata GetTutorialImageBytes(string name, string imageFilename, string language = "en") => throw NotSupported(nameof(GetTutorialImageBytes));


    private LiveReportState RequireState()
    {
        return _mainWindow.State ?? throw new InvalidOperationException(LlmInstruction.SpaceSeparate(
            @"No document is open. Open a document in Skyline first."));
    }

    private static NotSupportedException NotSupported(string method)
    {
        return new NotSupportedException(LlmInstruction.SpaceSeparate(method,
            @"is not available in the Avalonia version of Skyline, which so far shows a document and its",
            @"reports but does not edit it or open Skyline's other windows. Use the report, settings and",
            @"selection tools instead."));
    }
}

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

using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.ElementLocators.ExportAnnotations;
using pwiz.Skyline.Model.Esp;
using pwiz.Skyline.Model.Files;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.FileUI;
using pwiz.SkylineAvalonia.Reports;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.Menus;

/// <summary>
/// Commands of the File menu's Import and Export menus, as SkylineWindow has them: documents, annotations and window
/// layouts, and the export of chromatograms.
/// </summary>
internal sealed class FileCommands
{
    private readonly MainWindow _mainWindow;

    public FileCommands(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
    }

    public MenuItem ImportAssayLibraryItem() => Item("A_ssay Library...", ImportAssayLibrary);

    public MenuItem ImportTransitionListItem() => Item("_Transition List...", ImportTransitionList);

    public MenuItem ImportDocumentItem() => Item("_Document...", ImportDocuments);

    public MenuItem ImportAnnotationsItem() => Item("_Annotations...", ImportAnnotations);

    public MenuItem ImportLayoutItem() => Item("_Window Layout...", ImportLayout);

    public MenuItem ExportChromatogramsItem() => Item("_Chromatograms...", ExportChromatograms);

    public MenuItem ExportAnnotationsItem() => Item("_Annotations...", ExportAnnotations);

    public MenuItem ExportLayoutItem() => Item("_Window Layout...", ExportLayout);

    // Each command works on the document open, and does nothing without one
    private MenuItem Item(string header, Func<SrmDocument, Task> command)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) =>
        {
            if (_mainWindow.Document is { } document)
                _ = command(document);
            else
                _mainWindow.ShowStatus("Open a Skyline document with File > Open.");
        };
        return item;
    }

    /// <summary>
    /// As SkylineWindow.ImportAssayLibrary: the targets of an assay library, with a library of its iRT values and
    /// intensities named for the document, which must have been saved to have a name.
    /// </summary>
    private async Task ImportAssayLibrary(SrmDocument document)
    {
        string title = SkylineResources.SkylineWindow_importAssayLibraryMenuItem_Click_Import_Assay_Library;
        if (await ShowOpenListDialog(title, SkylineResources.SkylineWindow_importAssayLibraryMenuItem_Click_Assay_Library) is not { } path)
            return;
        if (_mainWindow.DocumentFilePath == null &&
            (!await MultiButtonMsgDlg.ShowOkCancel(_mainWindow,
                 SkylineResources.SkylineWindow_ImportAssayLibrary_You_must_save_the_Skyline_document_in_order_to_import_an_assay_library_) ||
             !await _mainWindow.SaveAsAsync()))
        {
            return;
        }
        var assayLibrary = new DocumentAssayLibrary(_mainWindow.DocumentFilePath);
        if (File.Exists(assayLibrary.FilePath) && !await MultiButtonMsgDlg.ShowOkCancel(_mainWindow, string.Format(CultureInfo.CurrentCulture,
                SkylineResources.SkylineWindow_ImportAssayLibrary_There_is_an_existing_library_with_the_same_name__0__as_the_document_library_to_be_created__Overwrite_,
                assayLibrary.Name)))
        {
            return;
        }
        await ReadFile(path, () =>
        {
            assayLibrary.Delete();
            _mainWindow.ImportMassList(new MassListInputs(path), title, true);
        });
    }

    /// <summary>What an assay library must have and <paramref name="import"/> does not, or null when it has it all.</summary>
    public static string? GetMissingFromAssayLibrary(TransitionListImport import)
    {
        var missing = new List<string>();
        if (import.IrtPeptides.Count == 0)
        {
            missing.Add(TextUtil.LineSeparate(SkylineResources.SkylineWindow_ImportMassList_The_file_does_not_contain_iRTs__Valid_column_names_for_iRTs_are_,
                TextUtil.LineSeparate(ColumnIndices.IrtColumnNames)));
        }
        if (import.LibrarySpectra.Count == 0)
        {
            missing.Add(TextUtil.LineSeparate(SkylineResources.SkylineWindow_ImportMassList_The_file_does_not_contain_intensities__Valid_column_names_for_intensities_are_,
                TextUtil.LineSeparate(ColumnIndices.LibraryColumnNames)));
        }
        return missing.Count == 0 ? null : TextUtil.LineSeparate(missing);
    }

    /// <summary>As SkylineWindow.ImportMassList: the targets of a transition list in a file.</summary>
    private async Task ImportTransitionList(SrmDocument document)
    {
        string? path = await ShowOpenListDialog(SkylineResources.SkylineWindow_importMassListMenuItem_Click_Import_Transition_List_title,
            Resources.SkylineWindow_importMassListMenuItem_Click_Transition_List);
        if (path != null)
        {
            await ReadFile(path, () => _mainWindow.ImportMassList(new MassListInputs(path),
                SkylineResources.SkylineWindow_importMassListMenuItem_Click_Import_transition_list));
        }
    }

    private Task<string?> ShowOpenListDialog(string title, string fileType)
    {
        return _mainWindow.FileDialogs.ShowOpenFileDialog(_mainWindow, new FileDialogOptions
        {
            Title = title,
            DefaultExt = TextUtil.EXT_CSV,
            Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter(fileType, TextUtil.EXT_CSV, TextUtil.EXT_TSV)),
        });
    }

    private async Task ReadFile(string path, Action read)
    {
        try
        {
            read();
        }
        catch (Exception x)
        {
            await ShowMessage(string.Format(CultureInfo.CurrentCulture,
                Resources.SkylineWindow_ImportFastaFile_Failed_reading_the_file__0__1__, path, x.Message));
        }
    }

    /// <summary>
    /// As SkylineWindow.ImportFiles: the targets of Skyline documents added after the selected target, as one change,
    /// selecting the first added. For documents with results, an <see cref="ImportDocResultsDlg"/> asks what to do
    /// with them.
    /// </summary>
    private async Task ImportDocuments(SrmDocument document)
    {
        var paths = await _mainWindow.FileDialogs.ShowOpenFilesDialog(_mainWindow, new FileDialogOptions
        {
            Title = "Import Skyline Document",
            DefaultExt = SrmDocument.EXT,
            Filter = TextUtil.FileDialogFiltersAll(SrmDocument.FILTER_DOC),
        });
        if (paths.Count == 0)
            return;
        var filePaths = paths.ToArray();
        string description = SkylineResources.SkylineWindow_ImportFiles_Import_Skyline_document_data;
        try
        {
            var choice = new ImportDocResultsChoice(MeasuredResults.MergeAction.remove, false);
            var entryCreators = new AuditLogEntryCreatorList();
            if (MeasuredResults.HasResults(filePaths))
            {
                var dlg = new ImportDocResultsDlg(!string.IsNullOrEmpty(_mainWindow.DocumentFilePath));
                if (await dlg.ShowDialog<ImportDocResultsChoice?>(_mainWindow) is not { } chosen)
                    return;
                choice = chosen;
                entryCreators.Add(new ImportDocResultsSettings(choice.Action, choice.IsMergePeptides).EntryCreator);
            }
            var selectedPath = _mainWindow.DocumentWindow.SelectedPath;
            var docNew = document;
            IdentityPath? firstAdded = null;
            bool finished = await LongWaitDlg.PerformWork(_mainWindow, description, string.Empty, broker =>
                docNew = document.ImportDocumentFiles(broker, filePaths, choice.Action, choice.IsMergePeptides, FindSpectralLibrary,
                    selectedPath, out firstAdded));
            if (!finished || ReferenceEquals(docNew, document))
                return;
            if (!ReferenceEquals(_mainWindow.Document, document))
            {
                await ShowMessage(Resources.SkylineWindow_ImportFasta_Unexpected_document_change_during_operation);
                return;
            }
            docNew.ValidateResults();
            _mainWindow.DocumentWindow.ModifyDocument(description, _ => docNew, docPair =>
            {
                var entry = AuditLogEntry.CreateCountChangeEntry(MessageType.imported_doc, MessageType.imported_docs,
                    docPair.NewDocumentType, filePaths.Select(AuditLogPath.Create), filePaths.Length, MessageArgs.DefaultSingular, null);
                if (filePaths.Length > 1)
                {
                    entry.AppendAllInfo(filePaths.Select(file =>
                        new MessageInfo(MessageType.imported_doc, docPair.NewDocumentType, AuditLogPath.Create(file))));
                }
                return entry.Merge(docPair, entryCreators, false);
            });
            if (firstAdded != null)
                _mainWindow.DocumentWindow.SelectedPath = firstAdded;
        }
        catch (Exception x)
        {
            await ShowMessage(filePaths.Length == 1
                ? string.Format(CultureInfo.CurrentCulture, SkylineResources.SkylineWindow_importDocumentMenuItem_Click_Failed_importing_file__0__1__, filePaths[0], x.Message)
                : TextUtil.LineSeparate(SkylineResources.SkylineWindow_importDocumentMenuItem_Click_Failed_importing_files, string.Empty,
                    TextUtil.LineSeparate(filePaths), string.Empty, x.Message));
        }
    }

    // Asks for a library of an imported document that is not where the document says, from the thread importing it
    private string? FindSpectralLibrary(string libraryName, string fileName)
    {
        return Dispatcher.UIThread.InvokeAsync(() => _mainWindow.FileDialogs.ShowOpenFileDialog(_mainWindow, new FileDialogOptions
        {
            Title = SkylineResources.SkylineWindow_ConnectLibrarySpecs_Find_Spectral_Library + @" - " + libraryName,
            FileName = Path.GetFileName(fileName),
        })).GetAwaiter().GetResult();
    }

    /// <summary>As SkylineWindow.ImportAnnotations: the annotations and properties in a CSV file set as one change.</summary>
    private async Task ImportAnnotations(SrmDocument document)
    {
        string? path = await _mainWindow.FileDialogs.ShowOpenFileDialog(_mainWindow, new FileDialogOptions
        {
            DefaultExt = TextUtil.EXT_CSV,
            Filter = TextUtil.FileDialogFiltersAll(TextUtil.FILTER_CSV),
        });
        if (path == null)
            return;
        try
        {
            ModifiedDocument? newDocument = null;
            string? warningMessage = null;
            bool finished = await LongWaitDlg.PerformWork(_mainWindow, SkylineResources.SkylineWindow_ImportAnnotations_Import_Annotations,
                SkylineResources.SkylineWindow_ImportAnnotations_Reading_annotations, broker => new ProgressWaitBroker(monitor =>
                {
                    var documentAnnotations = new DocumentAnnotations(document);
                    using var fileStream = File.OpenRead(path);
                    using var progressStream = new ProgressStream(fileStream);
                    progressStream.SetProgressMonitor(monitor,
                        new ProgressStatus(SkylineResources.SkylineWindow_ImportAnnotations_Reading_annotations).ChangePercentComplete(0), true);
                    newDocument = documentAnnotations.ReadAnnotationsFromStream(broker.CancellationToken, path, progressStream);
                    warningMessage = documentAnnotations.GetWarningMessage();
                }).PerformWork(broker));
            if (!finished || newDocument == null)
                return;
            _mainWindow.DocumentWindow.ModifyDocument(SkylineResources.SkylineWindow_ImportAnnotations_Import_Annotations,
                DocumentModifier.FromResult(document, newDocument));
            if (warningMessage != null)
                await ShowMessage(warningMessage);
        }
        catch (Exception x)
        {
            await ShowMessage(x.Message);
        }
    }

    private Task ExportAnnotations(SrmDocument document)
    {
        return new ExportAnnotationsDlg(_mainWindow, new WindowDataSchema(document, _mainWindow.DocumentWindow, DataSchemaLocalizer.INVARIANT))
            .ShowDialog(_mainWindow);
    }

    /// <summary>As SkylineWindow.ShowImportLayoutDlg: arranges the windows as a layout file does.</summary>
    private async Task ImportLayout(SrmDocument document)
    {
        string? path = await _mainWindow.FileDialogs.ShowOpenFileDialog(_mainWindow, new FileDialogOptions
        {
            Title = SkylineResources.SkylineWindow_ShowImportLayoutDlg_Import_Window_Layout,
            Filter = LayoutFilter,
        });
        if (path != null)
            _mainWindow.ImportLayout(path, document);
    }

    /// <summary>As SkylineWindow.ShowExportLayoutDlg: writes the arrangement of the windows to a layout file.</summary>
    private async Task ExportLayout(SrmDocument document)
    {
        string? documentPath = _mainWindow.DocumentFilePath;
        string? path = await _mainWindow.FileDialogs.ShowSaveFileDialog(_mainWindow, new FileDialogOptions
        {
            Title = SkylineResources.SkylineWindow_ShowExportLayoutDlg_Export_Window_Layout,
            Filter = LayoutFilter,
            DefaultExt = SkylineViewFile.EXT_VIEW,
            FileName = documentPath != null ? Path.GetFileName(SkylineViewFile.GetViewFile(documentPath)) : null,
        });
        if (path == null)
            return;
        try
        {
            _mainWindow.ExportLayout(path);
        }
        catch (Exception x)
        {
            await ShowMessage(TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                SkylineResources.SkylineWindow_ExportLayout_Failure_attempting_to_save_the_window_layout_file__0__, path), x.Message));
        }
    }

    private static string LayoutFilter =>
        TextUtil.FileDialogFilter(SkylineResources.SkylineWindow_FILTER_SKY_VIEW_Window_Layout_Files, SkylineViewFile.EXT_VIEW);

    /// <summary>As SkylineWindow.ShowChromatogramFeaturesDialog.</summary>
    private Task ExportChromatograms(SrmDocument document)
    {
        if (!document.Settings.HasResults)
            return ShowMessage(Resources.SkylineWindow_ShowChromatogramFeaturesDialog_The_document_must_have_imported_results_);
        if (document.MoleculeCount == 0)
            return ShowMessage(Resources.SkylineWindow_ShowChromatogramFeaturesDialog_The_document_must_have_targets_for_which_to_export_chromatograms_);
        return new ExportChromatogramDlg(_mainWindow, document).ShowDialog(_mainWindow);
    }

    private Task ShowMessage(string message) => MessageDialog.ShowAsync(_mainWindow, message, MainWindow.AppName);
}

/*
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
using Avalonia.Controls;
using Avalonia.Input;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Files;
using pwiz.Skyline.Model.IonMobility;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Optimization;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Reports;
using pwiz.SkylineAvalonia.SettingsUI;
using pwiz.SkylineAvalonia.SettingsUI.IonMobility;
using BackgroundProteome = pwiz.Skyline.Model.Files.BackgroundProteome;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// The Files view, as Skyline's FilesTreeForm: the files of the document as a tree, those missing marked, with the
/// commands of the file selected in its right-click menu. Unlike FilesTreeForm it renames in a dialog, does not
/// reorder by dragging, and looks for files again when the main window is activated instead of watching folders.
/// </summary>
internal sealed class FilesTreeView : UserControl, ILiveReport, IContextMenuHost
{
    private readonly MainWindow _mainWindow;
    private readonly TextTree _tree = new() { SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock _message = new() { Margin = new Thickness(6), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private SrmDocument? _document;
    private string? _documentPath;
    private SkylineFile? _root;
    private string? _shownState;
    // Where each file looked for is, by the path the document has for it: null for one that is missing
    private Dictionary<string, string?> _localPaths = new();
    private int _searchCount;

    public FilesTreeView(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        _tree.DoubleTapped += (_, _) => OpenNode(_tree.SelectedNode?.Tag as FileModel);
        _tree.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && CanRemove)
                RemoveSelected();
            else if (e.Key == Key.F2 && Selected is IFileRenameable)
                Rename();
            else
                return;
            e.Handled = true;
        };
        var menu = new ContextMenu();
        menu.Opening += (_, _) => FillContextMenu(menu);
        FillContextMenu(menu); // A menu without items does not open
        _tree.ContextMenu = menu;
        Content = _message;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _mainWindow.Activated += MainWindowActivated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _mainWindow.Activated -= MainWindowActivated;
        base.OnDetachedFromVisualTree(e);
    }

    private void MainWindowActivated(object? sender, EventArgs e) => FindFiles();

    public void Update(LiveReportState state)
    {
        if (ReferenceEquals(state.Document, _document) && state.DocumentPath == _documentPath)
            return;
        _document = state.Document;
        _documentPath = state.DocumentPath;
        SkylineFile.ShowFileNames = Settings.Default.FilesViewShowFileNames;
        _root = SkylineFile.Create(_document, _documentPath);
        ShowTree();
        FindFiles();
        Content = _tree;
    }

    public void ShowMessage(string message)
    {
        _message.Text = message;
        Content = _message;
    }

    #region Tree

    private static IEnumerable<FileModel> SelfAndDescendants(FileModel model) =>
        new[] { model }.Concat(model.Files.SelectMany(SelfAndDescendants));

    /// <summary>Looks for the document's files on another thread, and then marks the missing ones.</summary>
    private void FindFiles()
    {
        if (_root == null)
            return;
        int searchCount = ++_searchCount;
        string? documentPath = _documentPath;
        var files = SelfAndDescendants(_root).Where(model => model.ShouldInitializeLocalFile() && !string.IsNullOrEmpty(model.FilePath))
            .Select(model => (model.FilePath, model.FileName)).Distinct().ToList();
        Task.Run(() =>
        {
            var localPaths = new Dictionary<string, string?>();
            foreach (var (filePath, fileName) in files)
                localPaths[filePath] = LocateFile(filePath, fileName, documentPath);
            return localPaths;
        }).ContinueWith(task =>
        {
            if (task.IsFaulted || searchCount != _searchCount)
                return;
            _localPaths = task.Result;
            ShowTree();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // As FileSystemService.LocateFile, which does not find the folders some vendors' data files are
    private static string? LocateFile(string filePath, string fileName, string? documentPath)
    {
        if (File.Exists(filePath) || Directory.Exists(filePath))
            return filePath;
        return documentPath == null ? null : PathEx.FindExistingRelativeFile(documentPath, fileName);
    }

    // The audit log is in memory until the document is saved
    private bool IsMissing(FileModel model) => model is not SkylineAuditLog && !string.IsNullOrEmpty(model.FilePath) &&
        _localPaths.TryGetValue(model.FilePath, out var localPath) && localPath == null;

    private string? LocalPath(FileModel? model) =>
        !string.IsNullOrEmpty(model?.FilePath) && _localPaths.TryGetValue(model.FilePath, out var localPath) ? localPath : null;

    private void ShowTree()
    {
        if (_root == null)
            return;
        string state = string.Join("\n", SelfAndDescendants(_root).Select(model =>
            string.Join("\t", model.GetType().Name, model.IdentityPath, IdOf(model), model.DisplayText, model.FilePath, IsMissing(model))));
        // Most changes to a document change none of its files
        if (state == _shownState)
        {
            UpdateModels(_tree.Roots, new FileModel[] { _root });
            return;
        }
        _shownState = state;
        var selected = SelectedModels.Select(KeyOf).ToHashSet();
        var expanded = _tree.AllNodes.Where(node => node.IsExpanded).Select(node => KeyOf((FileModel)node.Tag!)).ToHashSet();
        var root = CreateNode(_root, null);
        foreach (var node in TextTree.SelfAndDescendants(root))
            node.IsExpanded = node.Tag is SkylineFile || expanded.Contains(KeyOf((FileModel)node.Tag!));
        _tree.Roots = new[] { root };
        _tree.SelectedNodes = _tree.AllNodes.Where(node => selected.Contains(KeyOf((FileModel)node.Tag!))).ToList();
    }

    // The document and the folders are at the root path, which has no identity of its own
    private static int? IdOf(FileModel model) => model.IdentityPath.IsRoot ? null : model.IdentityPath.Child.GlobalIndex;

    private static (Type, int?, string) KeyOf(FileModel model) =>
        (model.GetType(), model is SkylineFile ? null : IdOf(model), model is SkylineFile ? string.Empty : model.FilePath ?? string.Empty);

    private static void UpdateModels(IReadOnlyList<TextTreeNode> nodes, IList<FileModel> models)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            nodes[i].Tag = models[i];
            UpdateModels(nodes[i].Children, models[i].Files);
        }
    }

    private TextTreeNode CreateNode(FileModel model, TextTreeNode? parent)
    {
        // As FilesTreeNode.OnModelChanged: a folder with a missing file is marked too, but not the document
        bool isMissing = model is SkylineFile ? IsMissing(model) : SelfAndDescendants(model).Any(IsMissing);
        var node = new TextTreeNode(model.DisplayText, model, parent)
        {
            Icon = GetIconName(isMissing ? model.ImageMissing : model.ImageAvailable),
            Tip = GetTip(model),
        };
        foreach (var file in model.Files)
            CreateNode(file, node);
        return node;
    }

    private static string GetIconName(ImageId imageId) => imageId switch
    {
        ImageId.folder => "Folder",
        ImageId.folder_missing => "FolderMissing",
        ImageId.file_missing => "FileMissing",
        ImageId.replicate => "Replicate",
        ImageId.replicate_missing => "ReplicateMissing",
        ImageId.replicate_sample_file => "DataProcessing",
        ImageId.peptide_library => "PeptideLib",
        ImageId.skyline => "Skyline_FilesTree",
        ImageId.audit_log => "AuditLog",
        ImageId.cache_file => "CacheFile",
        ImageId.view_file => "ViewFile",
        ImageId.prot_db => "ProtDB",
        ImageId.ims_db => "ImsDB",
        ImageId.opt_db => "OptDB",
        ImageId.irt_calculator => "IrtCalculator",
        _ => "File",
    };

    // As FilesTreeNode.GetTipTable
    private string GetTip(FileModel model)
    {
        var lines = new List<string> { "Name: " + model.Name };
        if (model is ReplicatesFolder replicates)
        {
            lines.Add("Replicates: " + replicates.Files.Count);
            lines.Add("Sample files: " + replicates.SampleFileCount());
        }
        if (model.IsBackedByFile && !string.IsNullOrEmpty(model.FilePath) && _localPaths.TryGetValue(model.FilePath, out var localPath))
        {
            lines.Add("File name: " + model.FileName);
            if (localPath == model.FilePath)
            {
                lines.Add("File path: " + model.FilePath);
            }
            else
            {
                lines.Add("Saved file path: " + model.FilePath);
                lines.Add("Local file path: " + (localPath ?? "File is missing"));
            }
        }
        return string.Join(Environment.NewLine, lines);
    }

    #endregion

    #region Commands

    private IReadOnlyList<FileModel> SelectedModels => _tree.SelectedNodes.Select(node => node.Tag).OfType<FileModel>().ToList();

    private FileModel? Selected => _tree.SelectedNode?.Tag as FileModel;

    private bool IsSameTypeSelected => SelectedModels.Select(model => model.GetType()).Distinct().Count() == 1;

    private bool CanRemove => IsSameTypeSelected && Selected is Replicate or SpectralLibrary;

    public ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        FillContextMenu(menu);
        return menu;
    }

    // As FilesTreeForm.FilesTree_ContextMenuStrip_Opening
    private void FillContextMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        void AddItem(string header, Action action, bool isEnabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = isEnabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        var model = Selected;
        switch (model)
        {
            case ReplicatesFolder:
                AddItem("Manage Results", _mainWindow.ShowManageResultsDlg);
                break;
            case Replicate:
            case ReplicateSampleFile:
                AddItem("Select Replicate", () => SelectReplicate(model));
                break;
            case SpectralLibrariesFolder:
                AddItem("Open Library Explorer", () => ViewLibraryDlg.ShowFor(_mainWindow));
                break;
            case SpectralLibrary:
                AddItem("Open in Library Explorer", () => ViewLibraryDlg.ShowFor(_mainWindow, model.Name));
                break;
            case SkylineAuditLog:
                AddItem("Open Audit Log", _mainWindow.ShowAuditLog);
                break;
        }
        if (model is SpectralLibrary or BackgroundProteome or RTCalc or Skyline.Model.Files.OptimizationLibrary or Skyline.Model.Files.IonMobilityLibrary)
            AddItem("Edit...", () => EditFile(model));
        if (model is IFileRenameable)
            AddItem("Rename...", Rename);
        if (model is { IsBackedByFile: true })
            AddItem("Open Containing Folder", () => OpenContainingFolder(model), LocalPath(model) != null && OperatingSystem.IsWindows());
        if (model is Replicate or SpectralLibrary)
            AddItem("Remove", RemoveSelected, CanRemove);
        if (model is ReplicatesFolder or SpectralLibrariesFolder)
            AddItem("Remove All", () => RemoveAll(model));
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());
        AddItem("Show File Names", () => ShowFileNames(!Settings.Default.FilesViewShowFileNames));
        var showFileNames = (MenuItem)menu.Items[^1]!;
        showFileNames.ToggleType = MenuItemToggleType.CheckBox;
        showFileNames.IsChecked = Settings.Default.FilesViewShowFileNames;
    }

    private void ShowFileNames(bool show)
    {
        SkylineFile.ShowFileNames = Settings.Default.FilesViewShowFileNames = show;
        ShowTree();
    }

    // As FilesTreeForm.DoubleClickNode
    private void OpenNode(FileModel? model)
    {
        switch (model)
        {
            case SkylineAuditLog:
                _mainWindow.ShowAuditLog();
                break;
            case SpectralLibrary:
                ViewLibraryDlg.ShowFor(_mainWindow, model.Name);
                break;
            case ReplicateSampleFile:
                SelectReplicate(model);
                break;
            case BackgroundProteome:
            case RTCalc:
            case Skyline.Model.Files.OptimizationLibrary:
            case Skyline.Model.Files.IonMobilityLibrary:
                EditFile(model);
                break;
        }
    }

    private void SelectReplicate(FileModel model)
    {
        int index = _document?.MeasuredResults?.Chromatograms.ToList().FindIndex(chromatogramSet =>
            ReferenceEquals(chromatogramSet.Id, model.IdentityPath.GetIdentity(0))) ?? -1;
        if (index >= 0)
            _mainWindow.SelectReplicate(index);
    }

    private void OpenContainingFolder(FileModel model)
    {
        if (LocalPath(model) is { } path)
            Process.Start(@"explorer.exe", @"/select,""" + path + @"""");
    }

    /// <summary>Changes the document as one step of Edit > Undo, showing the user why it cannot be changed.</summary>
    private void Modify(string description, Func<SrmDocument, ModifiedDocument> change)
    {
        try
        {
            ModifiedDocument? modified = null;
            _mainWindow.DocumentWindow.ModifyDocument(description, doc => (modified = change(doc)).Document, _ => modified!.AuditLogEntry);
        }
        catch (Exception e)
        {
            _ = MessageDlg.Show(_mainWindow, e.Message);
        }
    }

    private async void RemoveSelected()
    {
        var models = SelectedModels.ToList();
        bool isReplicate = models[0] is Replicate;
        string question = isReplicate
            ? models.Count == 1 ? "Are you sure you want to delete this replicate?" : "Are you sure you want to delete these replicates?"
            : models.Count == 1 ? "Are you sure you want to delete this library?" : "Are you sure you want to delete these libraries?";
        if (!await MultiButtonMsgDlg.ShowYesNo(_mainWindow, question))
            return;
        if (isReplicate)
            Modify("Remove replicate node", doc => Replicate.Delete(doc, null, models));
        else
            Modify("Remove spectral library", doc => SpectralLibrary.Delete(doc, null, models));
    }

    private async void RemoveAll(FileModel folder)
    {
        if (!await MultiButtonMsgDlg.ShowYesNo(_mainWindow, folder is ReplicatesFolder
                ? "Are you sure you want to delete these replicates?"
                : "Are you sure you want to delete these libraries?"))
            return;
        if (folder is ReplicatesFolder replicates)
            Modify("Remove all replicate nodes", doc => replicates.DeleteAll(doc, null));
        else if (folder is SpectralLibrariesFolder libraries)
            Modify("Remove all spectral libraries", doc => libraries.DeleteAll(doc, null));
    }

    private async void Rename()
    {
        if (Selected is not { } model || model is not IFileRenameable renameable || _document == null)
            return;
        var name = await new FileUI.RenameResultDlg(model.Name, Array.Empty<string>())
        {
            Title = model is Replicate ? "Rename Replicate" : "Rename Library"
        }.ShowDialog<string?>(_mainWindow);
        if (string.IsNullOrEmpty(name) || name == model.Name || _document == null)
            return;
        if (!renameable.ValidateNewName(_document, name, out string errorMessage))
        {
            await MessageDlg.Show(_mainWindow, errorMessage);
            return;
        }
        Modify(renameable.AuditLogMessageResource, doc => renameable.PerformRename(doc, null, name));
    }

    // As FilesTreeForm.EditNode: the settings list the file is in changes with the document
    private async void EditFile(FileModel model)
    {
        if (_document is not { } document)
            return;
        var fileDialogs = _mainWindow.FileDialogs;
        var id = model.IdentityPath.GetIdentity(0);
        var peptideSettings = document.Settings.PeptideSettings;
        var transitionSettings = document.Settings.TransitionSettings;
        switch (model)
        {
            case BackgroundProteome:
            {
                BackgroundProteomeSpec proteomeOld = peptideSettings.BackgroundProteome;
                var proteome = await new BuildBackgroundProteomeDlg(proteomeOld, Array.Empty<BackgroundProteomeSpec>()) { FileDialogs = fileDialogs }
                    .ShowDialog<BackgroundProteomeSpec?>(_mainWindow);
                if (proteome == null)
                    return;
                Modify("Update background proteome", doc => BackgroundProteome.Edit(doc, proteome));
                Settings.Default.BackgroundProteomeList = Settings.Default.BackgroundProteomeList.ChangeReplace(proteomeOld, proteome);
                break;
            }
            case RTCalc:
            {
                if (peptideSettings.Prediction.RetentionTime?.Calculator is not RCalcIrt calculatorOld || !ReferenceEquals(calculatorOld.Id, id))
                    return;
                var calculator = await new EditIrtCalcDlg(document, calculatorOld,
                        Settings.Default.RTScoreCalculatorList.Where(calc => !ReferenceEquals(calc, calculatorOld))) { FileDialogs = fileDialogs }
                    .ShowDialog<RCalcIrt?>(_mainWindow);
                if (calculator == null)
                    return;
                Modify("Update retention time calculator", doc => RTCalc.Edit(doc, calculator));
                Settings.Default.RTScoreCalculatorList = Settings.Default.RTScoreCalculatorList.ChangeReplace(calculatorOld, calculator);
                // The regression which uses the calculator, whose name does not change
                if (_mainWindow.Document?.Settings.PeptideSettings.Prediction.RetentionTime is { } regression)
                    Settings.Default.RetentionTimeList = Settings.Default.RetentionTimeList.ChangeValue(regression);
                break;
            }
            case Skyline.Model.Files.OptimizationLibrary:
            {
                var libraryOld = transitionSettings.Prediction.OptimizedLibrary;
                if (libraryOld == null || libraryOld.IsNone || !ReferenceEquals(libraryOld.Id, id))
                    return;
                var library = await new EditOptimizationLibraryDlg(document, libraryOld,
                        Settings.Default.OptimizationLibraryList.Where(lib => !ReferenceEquals(lib, libraryOld)).ToList()) { FileDialogs = fileDialogs }
                    .ShowDialog<Skyline.Model.Optimization.OptimizationLibrary?>(_mainWindow);
                if (library == null)
                    return;
                Modify("Update optimization library", doc => Skyline.Model.Files.OptimizationLibrary.Edit(doc, library));
                Settings.Default.OptimizationLibraryList = Settings.Default.OptimizationLibraryList.ChangeReplace(libraryOld, library);
                break;
            }
            case Skyline.Model.Files.IonMobilityLibrary:
            {
                var filtering = transitionSettings.IonMobilityFiltering;
                var libraryOld = filtering.IonMobilityLibrary;
                if (libraryOld == null || libraryOld.IsNone || !ReferenceEquals(libraryOld.Id, id))
                    return;
                var library = await new EditIonMobilityLibraryDlg(document, _documentPath, _mainWindow.ModeUI, libraryOld,
                        Settings.Default.IonMobilityLibraryList.Where(lib => !ReferenceEquals(lib, libraryOld)), filtering.FilterWindowWidthCalculator)
                        { FileDialogs = fileDialogs }
                    .ShowDialog<Skyline.Model.IonMobility.IonMobilityLibrary?>(_mainWindow);
                if (library == null)
                    return;
                Modify("Update ion mobility library", doc => Skyline.Model.Files.IonMobilityLibrary.Edit(doc, library));
                Settings.Default.IonMobilityLibraryList = Settings.Default.IonMobilityLibraryList.ChangeReplace(libraryOld, library);
                break;
            }
            case SpectralLibrary:
            {
                if (peptideSettings.Libraries.FindLibrarySpec(id) is not { } libraryOld)
                    return;
                var library = await new EditLibraryDlg(libraryOld, Settings.Default.SpectralLibraryList) { FileDialogs = fileDialogs }
                    .ShowDialog<LibrarySpec?>(_mainWindow);
                if (library == null)
                    return;
                Modify("Update spectral library", doc => SpectralLibrary.Edit(doc, libraryOld, library));
                Settings.Default.SpectralLibraryList = Settings.Default.SpectralLibraryList.ChangeReplace(libraryOld, library);
                break;
            }
        }
    }

    #endregion
}

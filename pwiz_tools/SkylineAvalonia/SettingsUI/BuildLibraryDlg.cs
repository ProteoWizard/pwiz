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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using pwiz.BiblioSpec;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Names a new spectral library and chooses the search results it is built from, as Skyline's BuildLibraryDlg with
/// the Files data source: first its name and output path, then its input files, each with its score type and
/// threshold. Finish closes with true and gives the <see cref="Builder"/>, or the library file the user chose to add
/// as it is; Cancel closes with false. The Koina and Carafe sources, iRT standards and Add Directory are not here yet.
/// </summary>
internal sealed class BuildLibraryDlg : Window
{
    private const string NEXT_TEXT = "Next >";
    private const string FINISH_TEXT = "Finish";

    private readonly SrmDocument _document;

    private readonly TextBox _name = new() { Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _path = new() { Width = 400 };
    private readonly ComboBox _action = new() { ItemsSource = new[] { "Create", "Append" }, SelectedIndex = 0, IsEnabled = false, MinWidth = 100 };
    private readonly CheckBox _keepRedundant = new() { Content = "Keep redundant library", IsChecked = Settings.Default.LibraryKeepRedundant };
    private readonly CheckBox _includeAmbiguousMatches = new() { Content = "Include ambiguous matches" };
    private readonly CheckBox _filter = new() { Content = "Filter for document peptides" };

    private readonly BuildLibraryGridView _grid = new();

    private readonly Control _propertiesPage;
    private readonly Control _filesPage;
    private readonly Button _previous = new() { Content = "< Previous", MinWidth = 80, IsEnabled = false };
    private readonly Button _next = new() { Content = NEXT_TEXT, MinWidth = 80, IsDefault = true };

    // Values used to keep from overwriting user changes to synchronized fields
    private string _lastUpdatedFileName = string.Empty;
    private string _lastUpdatedLibName = string.Empty;

    public BuildLibraryDlg(SrmDocument document)
    {
        _document = document;
        Title = "Build Library";
        Width = 560;
        Height = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _grid.FilesChanged += (_, _) => UpdateNext();

        _path.Text = Settings.Default.LibraryDirectory;
        _name.TextChanged += (_, _) => NameChanged();
        _path.TextChanged += (_, _) => PathChanged();
        _filter.IsVisible = document.PeptideCount > 0;
        _filter.IsChecked = document.PeptideCount > 0 && Settings.Default.LibraryFilterDocumentPeptides;

        _propertiesPage = CreatePropertiesPage();
        _filesPage = CreateFilesPage();
        _filesPage.IsVisible = false;

        _previous.Click += (_, _) => ShowPage(false);
        _next.Click += (_, _) => OkWizardPage();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(_previous);
        buttons.Children.Add(_next);
        buttons.Children.Add(cancel);
        var pages = new Panel();
        pages.Children.Add(_propertiesPage);
        pages.Children.Add(_filesPage);
        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(pages);
        Content = panel;
        Closed += (_, _) => _grid.Cancel();
    }

    /// <summary>Asks for the output path and the input files.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    /// <summary>Builds the library as chosen, once closed with Finish.</summary>
    public BiblioSpecLiteBuilder? Builder { get; private set; }

    /// <summary>A file which is a library already, which the user chose to add rather than build one.</summary>
    public string? AddLibraryFile { get; private set; }

    public bool KeepRedundant
    {
        get => _keepRedundant.IsChecked == true;
        set => _keepRedundant.IsChecked = value;
    }

    private Control CreatePropertiesPage()
    {
        var browse = new Button { Content = "Browse..." };
        browse.Click += (_, _) => Browse();
        var pathRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        pathRow.Children.Add(_path);
        pathRow.Children.Add(browse);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        panel.Children.Add(new TextBlock { Text = "Name:" });
        panel.Children.Add(_name);
        panel.Children.Add(new TextBlock { Text = "Output path:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(pathRow);
        panel.Children.Add(new TextBlock { Text = "Action:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_action);
        panel.Children.Add(_keepRedundant);
        panel.Children.Add(_includeAmbiguousMatches);
        panel.Children.Add(_filter);
        return panel;
    }

    private Control CreateFilesPage()
    {
        var label = new TextBlock { Text = "Input Files:", Margin = new Thickness(0, 0, 0, 3) };
        var addFiles = new Button { Content = "Add Files...", HorizontalAlignment = HorizontalAlignment.Stretch };
        addFiles.Click += (_, _) => AddFiles();
        var addPaths = new Button { Content = "Add Paths...", HorizontalAlignment = HorizontalAlignment.Stretch };
        addPaths.Click += (_, _) => AddPaths();
        var remove = new Button { Content = "Remove", HorizontalAlignment = HorizontalAlignment.Stretch };
        remove.Click += (_, _) => _grid.RemoveFile();
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(addFiles);
        buttons.Children.Add(addPaths);
        buttons.Children.Add(remove);
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(label, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(label);
        panel.Children.Add(buttons);
        panel.Children.Add(_grid);
        return panel;
    }

    #region Properties page

    /// <summary>As BuildLibraryDlg.textName_TextChanged: the output path follows the name until the user changes the path.</summary>
    private void NameChanged()
    {
        string outputPath = _path.Text ?? string.Empty;
        if (outputPath.Length > 0 && !Directory.Exists(outputPath))
            outputPath = Path.GetDirectoryName(outputPath) ?? string.Empty;
        string name = _name.Text ?? string.Empty;
        string id = name.Length == 0 ? string.Empty : Helpers.MakeId(name);
        if (_lastUpdatedFileName.Length > 0 && _lastUpdatedFileName != _lastUpdatedLibName)
            return;
        _path.Text = id.Length == 0 ? outputPath : Path.Combine(outputPath, id + BiblioSpecLiteSpec.EXT);
        _lastUpdatedFileName = id;
        _lastUpdatedLibName = id;
    }

    /// <summary>As BuildLibraryDlg.textPath_TextChanged: a library can be appended to when its redundant library was kept.</summary>
    private void PathChanged()
    {
        string path = _path.Text ?? string.Empty;
        _action.IsEnabled = path.EndsWith(BiblioSpecLiteSpec.EXT) && File.Exists(Path.ChangeExtension(path, BiblioSpecLiteSpec.EXT_REDUNDANT));
        if (!_action.IsEnabled)
            _action.SelectedIndex = 0;
    }

    private async void Browse()
    {
        string? path = await FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            FileName = Path.GetFileName(_path.Text),
            DefaultExt = BiblioSpecLiteSpec.EXT,
            Filter = TextUtil.FileDialogFiltersAll(BiblioSpecLiteSpec.FILTER_BLIB),
        });
        if (path == null)
            return;
        Settings.Default.LibraryDirectory = Path.GetDirectoryName(path);
        _path.Text = path;
        _lastUpdatedFileName = Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>As BuildLibraryDlg.ValidateBuilder for the first page: the output path, or null after saying what is wrong.</summary>
    private string? ValidateProperties()
    {
        if (string.IsNullOrWhiteSpace(_name.Text))
            return ShowError("Name cannot be empty.", _name);
        string outputPath = _path.Text ?? string.Empty;
        if (outputPath.Length == 0)
            return ShowError("You must specify an output file path.", _path);
        if (Directory.Exists(outputPath))
            return ShowError(string.Format(CultureInfo.CurrentCulture, "The output path {0} is a directory. You must specify a file path.", outputPath), _path);
        string? outputDir = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(outputDir))
            return ShowError("You must specify an output file path.", _path);
        if (!Directory.Exists(outputDir))
            return ShowError(string.Format(CultureInfo.CurrentCulture, "The directory {0} does not exist.", outputDir), _path);
        if (!outputPath.EndsWith(BiblioSpecLiteSpec.EXT))
            outputPath += BiblioSpecLiteSpec.EXT;
        try
        {
            using var saver = new FileSaver(outputPath);
            saver.CheckException();
        }
        catch (Exception x)
        {
            return ShowError(TextUtil.LineSeparate(
                string.Format(CultureInfo.CurrentCulture, "Failure attempting to create a file in {0}.", outputDir),
                "Please check that you have write access to this folder.", x.Message), _path);
        }
        return outputPath;
    }

    private string? ShowError(string message, Control control)
    {
        MessageDlg.Show(this, message).ContinueWith(_ => control.Focus(), TaskScheduler.FromCurrentSynchronizationContext());
        return null;
    }

    #endregion

    #region Files page

    private async void AddFiles()
    {
        var paths = await FileDialogs.ShowOpenFilesDialog(this, new FileDialogOptions
        {
            Title = "Add Input Files",
            Filter = TextUtil.FileDialogFiltersAll(
                TextUtil.FileDialogFilter("Matched Peptides", LibraryInputFiles.Extensions), BiblioSpecLiteSpec.FILTER_BLIB),
        });
        if (paths.Count == 0)
            return;
        Settings.Default.LibraryResultsDirectory = Path.GetDirectoryName(paths[0]);
        await AddInputFiles(paths);
    }

    private async void AddPaths()
    {
        if (await new AddPathsDlg().ShowDialog<string[]?>(this) is { } paths)
            await AddInputFiles(paths);
    }

    /// <summary>As BuildLibraryDlg.AddInputFiles.</summary>
    private async Task AddInputFiles(IReadOnlyList<string> paths)
    {
        LibraryInputFiles.Check(_grid.FilePaths, paths, false, out var filePaths, out var badPaths);
        if (badPaths.Count > 0)
        {
            if (!badPaths.All(LibraryInputFiles.IsLibraryFile))
            {
                await MessageDlg.Show(this, badPaths.Count == 1
                    ? string.Format(CultureInfo.CurrentCulture, "The file {0} is not a valid library input file.", badPaths[0])
                    : TextUtil.LineSeparate(new[] { "The following files are not valid library input files:", string.Empty }.Concat(badPaths)));
            }
            else if (badPaths.Count > 1)
            {
                await MessageDlg.Show(this,
                    "These files are library files and do not need to be built. Edit the list of libraries to add them directly.");
            }
            else if (await MultiButtonMsgDlg.ShowYesNo(this, string.Format(CultureInfo.CurrentCulture,
                         "The file {0} is a library file and does not need to be built. Would you like to add this library to the document?", badPaths[0])))
            {
                AddLibraryFile = badPaths[0];
                Close(true);
                return;
            }
        }
        await _grid.AddFiles(filePaths);
    }

    #endregion

    private void ShowPage(bool files)
    {
        _propertiesPage.IsVisible = !files;
        _filesPage.IsVisible = files;
        _previous.IsEnabled = files;
        _next.Content = files ? FINISH_TEXT : NEXT_TEXT;
        UpdateNext();
    }

    private void UpdateNext()
    {
        _next.IsEnabled = !_filesPage.IsVisible || _grid.IsReady;
    }

    private async void OkWizardPage()
    {
        var outputPath = ValidateProperties();
        if (outputPath == null)
            return;
        if (!_filesPage.IsVisible)
        {
            ShowPage(true);
            return;
        }
        var thresholdsByFile = await _grid.GetThresholds(this);
        if (thresholdsByFile == null)
            return;
        bool filter = _filter.IsChecked == true;
        string name = _name.Text!.Trim();
        Builder = new BiblioSpecLiteBuilder(name, outputPath, thresholdsByFile.Keys.OrderBy(path => path).ToArray(),
            filter ? LibraryInputFiles.GetTargetPeptides(_document) : null)
        {
            Action = _action.SelectedIndex == 0 ? LibraryBuildAction.Create : LibraryBuildAction.Append,
            IncludeAmbiguousMatches = _includeAmbiguousMatches.IsChecked == true,
            KeepRedundant = KeepRedundant,
            ScoreThresholdsByFile = thresholdsByFile,
            Id = Helpers.MakeId(name),
        };
        Settings.Default.LibraryDirectory = Path.GetDirectoryName(outputPath);
        Settings.Default.LibraryKeepRedundant = KeepRedundant;
        if (_filter.IsVisible)
            Settings.Default.LibraryFilterDocumentPeptides = filter;
        Close(true);
    }
}

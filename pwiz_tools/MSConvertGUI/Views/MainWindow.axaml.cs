/*
 * Original author: Jay Holman <jay.holman .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2011 Vanderbilt University - Nashville, TN 37232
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

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Pwiz.Gui.DataSources;
using Pwiz.Gui.Dialogs;
using pwiz.CommonMsData;

namespace MSConvertGUI.Views;

internal sealed partial class MainWindow : Window
{
    private const string AppTitle = "MSConvertGUI";

    private readonly MainViewModel _viewModel;
    private readonly IReadOnlyList<string> _startupArgs;
    private MsDataFileUri? _lastBrowseDirectory;
    private bool _revertingPreset;

    /// <summary>For the XAML previewer.</summary>
    public MainWindow() : this(new MainViewModel(PresetStore.ForCurrentUser(), new AppSettings()), Array.Empty<string>())
    {
    }

    public MainWindow(MainViewModel viewModel, IReadOnlyList<string> startupArgs)
    {
        _viewModel = viewModel;
        _startupArgs = startupArgs;
        DataContext = viewModel;
        InitializeComponent();
        Title = AppTitle + (Environment.Is64BitProcess ? " (64-bit)" : string.Empty);
        Opened += async (_, _) => await OnOpenedAsync();
    }

    private Task<MessageResult> ShowMessageAsync(string message) => MessageDialog.ShowAsync(this, message, AppTitle);

    private async Task OnOpenedAsync()
    {
        // Command line arguments are added as though typed into the file box and added.
        foreach (var arg in _startupArgs)
        {
            _viewModel.FileBoxText = arg;
            if (!_viewModel.AddFileBoxSource())
            {
                await ShowMessageAsync("Don't know how to read \"" + arg + "\", ignored");
                _viewModel.FileBoxText = string.Empty;
            }
        }

        if (_viewModel.LoadDefaultPreset() is { } message)
            await ShowMessageAsync(message);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        // Running conversions must not keep the process alive.
        MainLogic.ClearQueue();
        Environment.Exit(0);
    }

    #region Input

    private void FileBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _viewModel.AddFileBoxSource();
        }
    }

    private void AddFile_Click(object? sender, RoutedEventArgs e) => _viewModel.AddFileBoxSource();

    private void RemoveFile_Click(object? sender, RoutedEventArgs e)
    {
        _viewModel.RemoveSources(SelectedSources());
    }

    private void SourceList_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            e.Handled = true;
            _viewModel.DeleteSources(SelectedSources());
        }
    }

    private List<SourceItem> SelectedSources() => SourceList.SelectedItems?.OfType<SourceItem>().ToList() ?? new List<SourceItem>();

    private async void BrowseFile_Click(object? sender, RoutedEventArgs e)
    {
        var classifier = new ExtensionSourceClassifier(ReaderList.FullReaderList.FileExtensionsByType());
        var browser = new DataSourceBrowser(classifier, classifier.SourceTypes)
        {
            RemoteAccounts = MSConvertRemoteAccountServices.INSTANCE.GetRemoteAccountList().ToList(),
        };
        var window = new OpenDataSourceWindow(browser)
        {
            EditAccounts = async owner => await RemoteAccountsWindow.ShowAsync(owner),
        };

        var initialDirectory = _lastBrowseDirectory;
        if (_viewModel.FileBoxSource is { } source && !DataSources.IsNetworkSource(source))
        {
            var path = DataSources.GetPath(source);
            if (File.Exists(path) || Directory.Exists(path))
                initialDirectory = new MsDataFilePath(Path.GetDirectoryName(path) ?? path);
        }

        var sources = await window.ShowAsync(this, initialDirectory);
        _lastBrowseDirectory = window.CurrentDirectory;
        if (sources != null)
            _viewModel.AddBrowsedSources(sources);
    }

    private async void BrowseOutput_Click(object? sender, RoutedEventArgs e)
    {
        var options = new FolderPickerOpenOptions { Title = "Output Directory" };
        if (Directory.Exists(_viewModel.OutputFolder))
            options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(_viewModel.OutputFolder);
        var folders = await StorageProvider.OpenFolderPickerAsync(options);
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            _viewModel.OutputFolder = path;
    }

    #endregion

    #region Filters

    private void AddFilter_Click(object? sender, RoutedEventArgs e) => _viewModel.AddFilter();

    private void RemoveFilter_Click(object? sender, RoutedEventArgs e) => _viewModel.RemoveSelectedFilter();

    private void MoveFilterUp_Click(object? sender, RoutedEventArgs e) => _viewModel.MoveSelectedFilter(-1);

    private void MoveFilterDown_Click(object? sender, RoutedEventArgs e) => _viewModel.MoveSelectedFilter(1);

    private void FilterList_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            e.Handled = true;
            _viewModel.RemoveSelectedFilter();
        }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            _viewModel.MoveSelectedFilter(e.Key == Key.Up ? -1 : 1);
        }
    }

    private async void DiaUmpireBrowse_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedFilterEditor is not DiaUmpireEditor editor)
            return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Pick DIA-Umpire Params File",
            AllowMultiple = false,
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            editor.ParamsFile = path;
    }

    #endregion

    #region Presets

    private async void PresetBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_revertingPreset || PresetBox.SelectedItem is not string name || name == _viewModel.SelectedPreset)
            return;
        var message = _viewModel.LoadPreset(name);
        if (_viewModel.SelectedPreset != name)
        {
            // Refused: show the preset the controls still hold.
            _revertingPreset = true;
            PresetBox.SelectedItem = _viewModel.SelectedPreset;
            _revertingPreset = false;
        }
        if (message != null)
            await ShowMessageAsync(message);
    }

    private async void SavePreset_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedPreset is { } name)
            _viewModel.SavePreset(name);
        else
            await SavePresetAsAsync(); // no preset is loaded (one was refused): ask for a name rather than guess one
    }

    private async void SavePresetAs_Click(object? sender, RoutedEventArgs e) => await SavePresetAsAsync();

    private async Task SavePresetAsAsync()
    {
        var name = await TextInputDialog.ShowAsync(this, "Preset Name", "Name of the preset:");
        if (string.IsNullOrEmpty(name))
            return;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            await ShowMessageAsync("A preset name cannot contain any of these characters: " + string.Join(" ", Path.GetInvalidFileNameChars().Where(c => !char.IsControl(c))));
            return;
        }
        if (_viewModel.PresetExists(name) &&
            !await MessageDialog.ConfirmAsync(this, "Preset \"" + name + "\" already exists. Do you want to replace it?", AppTitle))
            return;
        _viewModel.SavePreset(name);
    }

    private void SaveDefaults_Click(object? sender, RoutedEventArgs e) => _viewModel.SaveDefaults();

    #endregion

    #region Actions

    private async void About_Click(object? sender, RoutedEventArgs e)
    {
        await new HelpWindow("About MSConvert", HelpText.AboutWithTooltips).ShowDialog(this);
    }

    private async void ShowCommandLine_Click(object? sender, RoutedEventArgs e)
    {
        string msconvert = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "msconvert.exe" : "msconvert");
        var inputs = _viewModel.UseFileList
            ? _viewModel.Sources.Select(s => s.DisplayText)
            : new[] { "--filelist", _viewModel.FileBoxText };
        string commandLine = CommandLineFormatter.Format(msconvert, _viewModel.CommandLine, inputs, OperatingSystem.IsWindows());

        var result = await MessageDialog.ShowAsync(this,
            "The equivalent msconvert command line for the current settings:" + Environment.NewLine + Environment.NewLine +
            commandLine + Environment.NewLine + Environment.NewLine + "Press OK to copy it to the clipboard.",
            "Command line", MessageButtons.OkCancel);
        if (result == MessageResult.Ok && Clipboard != null)
            await Clipboard.SetTextAsync(commandLine);
    }

    private async void Start_Click(object? sender, RoutedEventArgs e)
    {
        var jobs = _viewModel.GetJobs(out var error);
        if (jobs == null)
        {
            await ShowMessageAsync(error ?? "No files to process");
            return;
        }

        string outputFolder = string.IsNullOrEmpty(_viewModel.OutputFolder) ? AppContext.BaseDirectory : _viewModel.OutputFolder;
        if (!Directory.Exists(outputFolder))
        {
            if (!await MessageDialog.ConfirmAsync(this, "The directory \"" + outputFolder + "\" does not exist. Do you want to create it?", "Create Directory?"))
                return;
            try
            {
                Directory.CreateDirectory(outputFolder);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                await ShowMessageAsync("Unable to create the directory \"" + outputFolder + "\": " + x.Message);
                return;
            }
        }

        var progress = new ProgressWindow(jobs, outputFolder, _viewModel.CommandLine, _viewModel.FilesToConvertInParallel);
        await progress.ShowDialog(this);
    }

    #endregion
}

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

using System.Buffers;
using System.Collections.ObjectModel;
using Pwiz.Gui;
using pwiz.CommonMsData;

namespace MSConvertGUI;

/// <summary>One input in the file list: a local path, a remote item, or a typed URL.</summary>
internal sealed class SourceItem
{
    public SourceItem(object source)
    {
        Source = source;
    }

    public object Source { get; }

    public string DisplayText => DataSources.GetDisplayText(Source);

    public override string ToString() => DisplayText;
}

/// <summary>
/// The state and actions of the main window, apart from the dialogs: which files go in, where
/// the output goes, the options and filters, and the presets that save them. Methods that
/// can fail return the message to show rather than showing it.
/// </summary>
internal sealed class MainViewModel : ObservableObject
{
    private static readonly SearchValues<char> s_wildcards = SearchValues.Create("*?");

    private readonly PresetStore _presets;
    private readonly AppSettings _appSettings;
    private bool _useFileList = true;
    private string _fileBoxText = string.Empty;
    private object? _fileBoxSource;
    private string _outputFolder = string.Empty;
    private string? _selectedPreset;
    private string? _loadedPreset; // the preset whose settings the controls hold
    private string _defaultsDataType = string.Empty;
    private FilterEditor _selectedFilterEditor;
    private FilterEntry? _selectedFilter;

    public MainViewModel(PresetStore presets, AppSettings appSettings)
    {
        _presets = presets;
        _appSettings = appSettings;
        FilterEditors = FilterEditor.CreateAll();
        _selectedFilterEditor = FilterEditors.First(editor => editor is SubsetEditor);
        ReloadPresetNames();
    }

    public ConversionSettings Settings { get; } = new();

    public ObservableCollection<SourceItem> Sources { get; } = new();

    public IReadOnlyList<FilterEditor> FilterEditors { get; }

    public ObservableCollection<string> PresetNames { get; } = new();

    /// <summary>True to convert the listed files; false to convert the files a text file lists.</summary>
    public bool UseFileList
    {
        get => _useFileList;
        set
        {
            if (SetProperty(ref _useFileList, value))
            {
                OnPropertyChanged(nameof(UseTextFile));
                OnPropertyChanged(nameof(CanAddFile));
            }
        }
    }

    public bool UseTextFile
    {
        get => !_useFileList;
        set => UseFileList = !value;
    }

    /// <summary>The file box: typed text, or the name of the source last browsed to.</summary>
    public string FileBoxText
    {
        get => _fileBoxText;
        set
        {
            if (!SetProperty(ref _fileBoxText, value))
                return;
            // A browsed source stays the file box's source only while the box still shows it.
            if (_fileBoxSource != null && value.Trim() != DisplayNameOf(_fileBoxSource))
                _fileBoxSource = null;
            OnPropertyChanged(nameof(CanAddFile));
        }
    }

    /// <summary>What the file box stands for: the browsed source, or else its text.</summary>
    public object? FileBoxSource => _fileBoxSource ?? (string.IsNullOrWhiteSpace(FileBoxText) ? null : FileBoxText.Trim());

    public bool CanAddFile => UseFileList && DataSources.IsValidSource(FileBoxSource, Sources.Select(s => s.Source));

    public string OutputFolder
    {
        get => _outputFolder;
        set => SetProperty(ref _outputFolder, value);
    }

    public FilterEditor SelectedFilterEditor
    {
        get => _selectedFilterEditor;
        set => SetProperty(ref _selectedFilterEditor, value);
    }

    public FilterEntry? SelectedFilter
    {
        get => _selectedFilter;
        set => SetProperty(ref _selectedFilter, value);
    }

    public int FilesToConvertInParallel
    {
        get => _appSettings.NumFilesToConvertInParallel;
        set
        {
            value = Math.Clamp(value, 1, 64);
            if (_appSettings.NumFilesToConvertInParallel == value)
                return;
            _appSettings.NumFilesToConvertInParallel = value;
            _appSettings.Save();
            OnPropertyChanged();
        }
    }

    public string? SelectedPreset
    {
        get => _selectedPreset;
        private set => SetProperty(ref _selectedPreset, value);
    }

    /// <summary>The format of the last file added; the defaults preset is chosen by it.</summary>
    public string DefaultsDataType
    {
        get => _defaultsDataType;
        private set
        {
            if (SetProperty(ref _defaultsDataType, value))
                OnPropertyChanged(nameof(SaveDefaultsLabel));
        }
    }

    public string SaveDefaultsLabel => "Save as defaults for " + (DefaultsDataType.Length > 0 ? DefaultsDataType : "generic") + " data";

    public string CommandLine => Settings.BuildCommandLine();

    private static string DisplayNameOf(object source) => source is MsDataFileUri uri ? uri.GetFileName() : source.ToString() ?? string.Empty;

    /// <summary>Puts a browsed source in the file box, showing its name.</summary>
    public void SetFileBoxSource(object source)
    {
        _fileBoxSource = source;
        SetProperty(ref _fileBoxText, DisplayNameOf(source), nameof(FileBoxText));
        OnPropertyChanged(nameof(CanAddFile));
    }

    /// <summary>Adds the file box's source to the list, if it is valid, and clears the box. A
    /// wildcard pattern adds every file it matches. Returns false when nothing was added.</summary>
    public bool AddFileBoxSource()
    {
        var text = FileBoxText.Trim();
        if (_fileBoxSource == null && text.AsSpan().IndexOfAny(s_wildcards) >= 0)
            return AddWildcardMatches(text);

        var source = FileBoxSource;
        if (!DataSources.IsValidSource(source, Sources.Select(s => s.Source)))
            return false;
        AddSource(source is string typed ? DataSources.FromText(typed) : source!);
        _fileBoxSource = null;
        FileBoxText = string.Empty;
        return true;
    }

    private bool AddWildcardMatches(string pattern)
    {
        string directory = Path.GetDirectoryName(pattern) is { Length: > 0 } dir ? dir : ".";
        if (!Directory.Exists(directory))
            return false;
        bool added = false;
        foreach (var path in Directory.GetFiles(directory, Path.GetFileName(pattern)).Order(StringComparer.CurrentCultureIgnoreCase))
        {
            if (DataSources.IsValidSource(path, Sources.Select(s => s.Source)))
            {
                AddSource(path);
                added = true;
            }
        }
        if (added)
            FileBoxText = string.Empty;
        return added;
    }

    /// <summary>Adds sources chosen in the browser: one goes to the file box, several straight to the list.</summary>
    public void AddBrowsedSources(IReadOnlyList<MsDataFileUri> sources)
    {
        if (sources.Count == 1)
        {
            SetFileBoxSource(sources[0]);
            return;
        }
        foreach (var source in sources)
        {
            if (!Sources.Any(s => Equals(s.Source, source)))
                AddSource(source);
        }
    }

    private void AddSource(object source)
    {
        if (string.IsNullOrEmpty(OutputFolder))
        {
            OutputFolder = DataSources.IsNetworkSource(source)
                ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                : Path.GetDirectoryName(DataSources.GetPath(source)) ?? string.Empty;
        }
        DefaultsDataType = DataSources.IdentifySource(source);
        Sources.Add(new SourceItem(source));
        OnPropertyChanged(nameof(CanAddFile));
    }

    /// <summary>Removes sources from the list, putting the first back in the file box.</summary>
    public void RemoveSources(IReadOnlyList<SourceItem> items)
    {
        if (items.Count == 0)
            return;
        var first = items[0].Source;
        foreach (var item in items.ToList())
            Sources.Remove(item);
        if (first is MsDataFileUri uri)
            SetFileBoxSource(uri);
        else
        {
            _fileBoxSource = null;
            FileBoxText = first.ToString() ?? string.Empty;
        }
        OnPropertyChanged(nameof(CanAddFile));
    }

    /// <summary>Removes sources from the list without touching the file box (the Delete key).</summary>
    public void DeleteSources(IReadOnlyList<SourceItem> items)
    {
        foreach (var item in items.ToList())
            Sources.Remove(item);
        OnPropertyChanged(nameof(CanAddFile));
    }

    public void AddFilter()
    {
        SelectedFilterEditor.AddTo(Settings.Filters);
    }

    public void RemoveSelectedFilter()
    {
        if (SelectedFilter != null)
            Settings.Filters.Remove(SelectedFilter);
    }

    public void MoveSelectedFilter(int offset)
    {
        if (SelectedFilter == null)
            return;
        int index = Settings.Filters.IndexOf(SelectedFilter);
        int newIndex = index + offset;
        if (index < 0 || newIndex < 0 || newIndex >= Settings.Filters.Count)
            return;
        var filter = SelectedFilter;
        Settings.Filters.Move(index, newIndex);
        SelectedFilter = filter;
    }

    #region Presets

    private void ReloadPresetNames()
    {
        var selected = SelectedPreset;
        PresetNames.Clear();
        foreach (var name in _presets.GetNames())
            PresetNames.Add(name);
        SelectedPreset = selected != null && PresetNames.Contains(selected) ? selected : null;
    }

    /// <summary>
    /// Loads a preset into the options and filters. Returns null on success, or the message to
    /// show; a refused preset leaves the settings, and the preset shown, as they were.
    /// </summary>
    public string? LoadPreset(string name)
    {
        if (!_presets.Exists(name))
        {
            SelectedPreset = _loadedPreset;
            return "Can't find preset file \"" + _presets.GetPath(name) + "\"";
        }

        var commandLine = _presets.Read(name);
        if (PresetStore.FindUnsupportedOption(commandLine) is { } unsupported)
        {
            // Show the preset the controls still hold; otherwise Save would write them into the refused one.
            SelectedPreset = _loadedPreset;
            return "Preset \"" + name + "\" uses " + unsupported.Key + ": " + unsupported.Value + Environment.NewLine + Environment.NewLine +
                   "The preset was not loaded. To replace it, set the options you want and use Save As with the same name.";
        }

        var unknown = Settings.ApplyCommandLine(commandLine);
        _loadedPreset = name;
        SelectedPreset = name;
        return unknown.Count == 0
            ? null
            : "Skipped unknown items in preset \"" + name + "\": " + string.Join(", ", unknown);
    }

    public bool PresetExists(string name) => _presets.Exists(name);

    /// <summary>Saves the settings under <paramref name="name"/> and selects that preset.</summary>
    public void SavePreset(string name)
    {
        _presets.Write(name, CommandLine);
        ReloadPresetNames();
        _loadedPreset = name;
        SelectedPreset = name;
    }

    /// <summary>Saves the settings as the defaults for the format of the last file added.</summary>
    public void SaveDefaults()
    {
        SavePreset(PresetStore.DefaultsNameFor(DefaultsDataType));
    }

    /// <summary>
    /// Loads the defaults for the format of the last file added, falling back to the generic
    /// defaults, which are made from the current settings when missing. Returns any message to show.
    /// </summary>
    public string? LoadDefaultPreset()
    {
        string name = PresetStore.DefaultsNameFor(DefaultsDataType);
        string? message = null;
        if (_presets.Exists(name))
        {
            message = LoadPreset(name);
            // Done unless the preset was refused and the generic defaults are still untried.
            if (_loadedPreset == name || name == PresetStore.GenericDefaults)
                return message;
        }

        if (_presets.Exists(PresetStore.GenericDefaults))
            return LoadPreset(PresetStore.GenericDefaults) ?? message;

        SavePreset(PresetStore.GenericDefaults);
        return message;
    }

    #endregion

    /// <summary>
    /// The work items for a conversion: each listed source, or the text file of file names.
    /// Returns null with <paramref name="error"/> set when there is nothing to convert.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>>? GetJobs(out string? error)
    {
        error = null;
        if (UseFileList)
        {
            if (Sources.Count == 0)
            {
                error = "No files to process";
                return null;
            }
            // display text, work item
            return Sources.Select(s => new KeyValuePair<string, string>(s.DisplayText, DataSources.ToWorkItem(s.Source))).ToList();
        }

        var path = FileBoxSource is { } source ? DataSources.GetPath(source) : string.Empty;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            error = "No files to process";
            return null;
        }
        return new[] { new KeyValuePair<string, string>(path, "--filelist|\"" + path + "\"") };
    }
}

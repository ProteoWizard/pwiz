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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.CommonMsData;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// File > Import > Results, as Skyline's ImportResultsDlg: how the files chosen become replicates, one for each
/// file, one for each folder of a folder, all in one new replicate, or added to a replicate the document has. OK asks
/// for the files in an <see cref="OpenDataSourceDialog"/>, or for the folder, then, when the replicate names share a prefix or a suffix, whether to
/// remove it, in an <see cref="ImportResultsNameDlg"/>. Closes with the replicates to add, each named with its
/// files, or null when cancelled; <see cref="OptimizationName"/> says what new replicates were acquired to
/// optimize.
/// </summary>
internal sealed class ImportResultsDlg : Window
{
    private readonly string? _documentFolder;
    private readonly IReadOnlyList<string> _existingNames;
    private readonly RadioButton _createMultiple = new() { Content = "Add single-injection replicates in files", GroupName = "ImportResults", IsChecked = true };
    private readonly RadioButton _createMultipleMulti = new() { Content = "Add multi-injection replicates in directories", GroupName = "ImportResults" };
    private readonly RadioButton _createNew = new() { Content = "Add one new replicate", GroupName = "ImportResults" };
    private readonly TextBox _newName = new() { MinWidth = 260 };
    private readonly RadioButton _addExisting = new() { Content = "Add files to an existing replicate", GroupName = "ImportResults" };
    private readonly ComboBox _existingName = new() { MinWidth = 260 };
    private readonly TextBlock _optimizingLabel = new() { Text = "Optimizing:", VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _optimizing = new() { MinWidth = 200 };
    private readonly StackPanel _tuningRow = new() { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false };
    private readonly ComboBox _tuning = new() { MinWidth = 120 };
    private readonly ComboBox _simultaneousFiles = new() { MinWidth = 140 };
    private readonly CheckBox _showChromatograms = new() { Content = "Show chromatograms during import" };
    private readonly CheckBox _autoRetry = new() { Content = "Retry after import failure" };

    // As ImportResultsDlg: a document with fewer transitions than this hardly needs more than one injection
    private const int MIN_MULTIPLE_TRANSITIONS = 60;
    private readonly bool _warnOnMultiInjection;
    private string? _prefix;
    private string? _suffix;

    /// <summary>
    /// What the files of new replicates were acquired to optimize, as ExportOptimize names it, NONE for files
    /// added to a replicate the document has, as ImportResultsDlg.OptimizationName.
    /// </summary>
    public string OptimizationName
    {
        get
        {
            if (!_optimizing.IsEnabled || _optimizing.SelectedItem is not string name)
                return ExportOptimize.NONE;
            // What to tune says which compensation voltages the files step through
            return name == ExportOptimize.COV && _tuning.SelectedItem is string tuning ? tuning : name;
        }
    }

    public FileDialogs FileDialogs { get; set; } = new();

    /// <summary>What the user chose, as the audit log records it, once the dialog has closed with replicates to add.</summary>
    public ResultsImport.ImportResultsSettings? FormSettings { get; private set; }

    public ImportResultsDlg(SrmDocument document, string? documentPath)
    {
        _documentFolder = documentPath != null ? Path.GetDirectoryName(documentPath) : null;
        _existingNames = document.Settings.MeasuredResults?.Chromatograms.Select(chrom => chrom.Name).ToList() ?? new List<string>();
        _warnOnMultiInjection = document.MoleculeTransitionCount < MIN_MULTIPLE_TRANSITIONS;
        Title = "Import Results";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _newName.Text = DefaultNewName();
        foreach (var name in _existingNames)
            _existingName.Items.Add(name);
        // Nothing to add files to in a document with no replicates
        _addExisting.IsEnabled = _existingNames.Count > 0;
        // As ImportResultsDlg: declustering potential only when the document predicts it
        _optimizing.Items.Add(ExportOptimize.NONE);
        _optimizing.Items.Add(ExportOptimize.CE);
        if (document.Settings.TransitionSettings.Prediction.DeclusteringPotential != null)
            _optimizing.Items.Add(ExportOptimize.DP);
        if (document.Settings.TransitionSettings.Prediction.CompensationVoltage != null)
        {
            _optimizing.Items.Add(ExportOptimize.COV);
            // Each tuning starts from the voltages found by the one before it
            _tuning.Items.Add(ExportOptimize.COV_ROUGH);
            if (!document.GetMissingCompensationVoltages(CompensationVoltageParameters.Tuning.rough).Any())
            {
                _tuning.Items.Add(ExportOptimize.COV_MEDIUM);
                if (!document.GetMissingCompensationVoltages(CompensationVoltageParameters.Tuning.medium).Any())
                    _tuning.Items.Add(ExportOptimize.COV_FINE);
            }
            _tuning.SelectedIndex = 0;
        }
        _optimizing.SelectedIndex = 0;
        _optimizing.SelectionChanged += (_, _) => _tuningRow.IsVisible = Equals(_optimizing.SelectedItem, ExportOptimize.COV);
        foreach (string choice in new[] { "One at a time", "Several", "Many" })
            _simultaneousFiles.Items.Add(choice);
        _simultaneousFiles.SelectedIndex = Math.Clamp(Settings.Default.ImportResultsSimultaneousFiles, 0, 2);
        _showChromatograms.IsChecked = Settings.Default.AutoShowAllChromatogramsGraph;
        _showChromatograms.IsCheckedChanged += (_, _) => Settings.Default.AutoShowAllChromatogramsGraph = _showChromatograms.IsChecked == true;
        _autoRetry.IsChecked = Settings.Default.ImportResultsDoAutoRetry;
        Closed += (_, _) =>
        {
            Settings.Default.ImportResultsSimultaneousFiles = _simultaneousFiles.SelectedIndex;
            Settings.Default.ImportResultsDoAutoRetry = _autoRetry.IsChecked == true;
        };
        ToolTip.SetTip(_createMultiple, "Add any number of single-injection replicates from files.\nEach injection of a file that holds several (.wiff) becomes a separate replicate.");
        ToolTip.SetTip(_createMultipleMulti, "Choose a folder, and a new replicate is created for each of its subfolders\nfrom the results files in it.");
        ToolTip.SetTip(_createNew, "Add a single new replicate with any number of injections and a specific name.");
        ToolTip.SetTip(_addExisting, "Add injections from files to an existing replicate as their results become available.");
        _createMultiple.IsCheckedChanged += (_, _) => UpdateRadioSelection();
        _createMultipleMulti.IsCheckedChanged += (_, _) => UpdateRadioSelection();
        _createNew.IsCheckedChanged += (_, _) => UpdateRadioSelection();
        _addExisting.IsCheckedChanged += (_, _) => UpdateRadioSelection();

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += async (_, _) => await OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);

        var options = new StackPanel { Spacing = 6 };
        options.Children.Add(_createMultiple);
        options.Children.Add(_createMultipleMulti);
        options.Children.Add(_createNew);
        options.Children.Add(Labeled("Name:", _newName));
        options.Children.Add(_addExisting);
        options.Children.Add(Labeled("Name:", _existingName));
        var optimizingRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        optimizingRow.Children.Add(_optimizingLabel);
        optimizingRow.Children.Add(_optimizing);
        _tuningRow.Children.Add(new TextBlock { Text = "Tuning:", VerticalAlignment = VerticalAlignment.Center });
        _tuningRow.Children.Add(_tuning);
        optimizingRow.Children.Add(_tuningRow);
        options.Children.Add(optimizingRow);
        var simultaneousRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        simultaneousRow.Children.Add(new TextBlock { Text = "Files to import simultaneously:", VerticalAlignment = VerticalAlignment.Center });
        simultaneousRow.Children.Add(_simultaneousFiles);
        options.Children.Add(simultaneousRow);
        options.Children.Add(_showChromatograms);
        options.Children.Add(_autoRetry);

        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(options);
        Content = panel;
        UpdateRadioSelection();
    }

    private static Control Labeled(string label, Control control)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(24, 0, 0, 0) };
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(control);
        return row;
    }

    // As ImportResultsDlg.DefaultNewName: "Default", then "Default2" and on, the first the document lacks
    private string DefaultNewName()
    {
        const string defaultName = "Default";
        string name = defaultName;
        for (int i = 2; _existingNames.Contains(name); i++)
            name = defaultName + i;
        return name;
    }

    private void UpdateRadioSelection()
    {
        _newName.IsEnabled = _createNew.IsChecked == true;
        _existingName.IsEnabled = _addExisting.IsChecked == true;
        if (_existingName.IsEnabled && _existingName.SelectedIndex < 0 && _existingName.ItemCount > 0)
            _existingName.SelectedIndex = 0;
        // Files added to a replicate are acquired as it was, as ImportResultsDlg.UpdateRadioSelection
        _optimizing.IsEnabled = _optimizingLabel.IsEnabled = _addExisting.IsChecked != true;
    }

    private async Task OkDialog()
    {
        string? name = null;
        if (_createNew.IsChecked == true)
        {
            name = (_newName.Text ?? string.Empty).Trim();
            string? error = name.Length == 0 ? "A replicate name is required."
                : name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "A result name may not contain any of the characters " + new string(Path.GetInvalidFileNameChars().Where(c => !char.IsControl(c)).ToArray()) + "."
                : _existingNames.Contains(name) ? "The specified name already exists for this document."
                : null;
            if (error != null)
            {
                await MessageDialog.ShowAsync(this, error, Title ?? string.Empty);
                return;
            }
        }
        else if (_addExisting.IsChecked == true)
        {
            name = _existingName.SelectedItem as string;
            if (name == null)
            {
                await MessageDialog.ShowAsync(this, "You must select an existing set of results to which to append new data.", Title ?? string.Empty);
                return;
            }
            if (_warnOnMultiInjection && !await MultiButtonMsgDlg.ShowYesNo(this,
                    "The current document does not appear to have enough transitions to require multiple injections.\n" +
                    "Are you sure you want to continue?"))
                return;
        }
        if (_createMultipleMulti.IsChecked == true)
            await ChooseFolder();
        else
            await ChooseFiles(name);
    }

    // As ImportResultsDlg.GetDataSourcePathsDir: a replicate for each subfolder that has results files, named for it
    private async Task ChooseFolder()
    {
        string? root = await FileDialogs.ShowFolderDialog(this, "Results Directory", _documentFolder);
        if (root == null)
            return;
        KeyValuePair<string, MsDataFileUri[]>[] namedResults;
        try
        {
            namedResults = DataSourceUtil.GetDataSourcesInSubdirs(root).ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await MessageDlg.Show(this, exception.Message);
            return;
        }
        if (namedResults.Length == 0)
        {
            await MessageDlg.Show(this, "No results found in the folder " + root + ".");
            return;
        }
        await ChooseNames(namedResults);
    }

    // The files, or the samples of those that hold several, all for the replicate named, or each for its own
    private async Task ChooseFiles(string? replicateName)
    {
        var dataSources = await new OpenDataSourceDialog(_documentFolder).ShowDialog<MsDataFileUri[]?>(this);
        if (dataSources == null || dataSources.Length == 0)
            return;
        var samples = new List<MsDataFileUri>();
        foreach (var dataSource in dataSources)
        {
            // Only .wiff files hold several samples, as ImportResultsDlg.GetDataSourcePathsFileReplicates
            if (dataSource is MsDataFilePath filePath && DataSourceUtil.IsWiffFile(filePath.FilePath))
            {
                var fileSamples = await ChooseSamples(filePath.FilePath);
                if (fileSamples == null)
                    return;
                samples.AddRange(fileSamples);
            }
            else
                samples.Add(dataSource);
        }
        if (samples.Count == 0)
            return;
        await ChooseNames(replicateName != null
            ? new[] { new KeyValuePair<string, MsDataFileUri[]>(replicateName, samples.ToArray()) }
            : ResultsImport.ReplicatePerFile(samples));
    }

    // The samples of a file the user chooses to import, or null after an error or when cancelled
    private async Task<IEnumerable<MsDataFileUri>?> ChooseSamples(string filePath)
    {
        string[]? sampleNames = null;
        try
        {
            if (!await LongWaitDlg.PerformWork(this, "Sample Names", "Reading sample names from " + Path.GetFileName(filePath),
                    _ => sampleNames = MsDataFileImpl.ReadIds(filePath)))
                return null;
        }
        catch (Exception exception)
        {
            await MessageDlg.Show(this, TextUtil.LineSeparate(
                "An error occurred attempting to read sample information from the file " + filePath + ".",
                "The file may be corrupted, missing, or the correct libraries may not be installed.",
                exception.Message));
            return null;
        }
        var samples = DataSourceUtil.GetWiffSubPaths(filePath, sampleNames, null);
        if (samples == null || samples.Length < 2)
            return samples;
        var chosen = await new ImportResultsSamplesDlg(filePath, samples.Select(sample => sample.SampleName).ToList())
            .ShowDialog<IReadOnlyList<int>?>(this);
        return chosen?.Select(i => samples[i]);
    }

    // Offers to remove the prefix or suffix the names of several replicates share, then closes with them
    private async Task ChooseNames(KeyValuePair<string, MsDataFileUri[]>[] namedResults)
    {
        var names = namedResults.Select(namedResult => namedResult.Key).ToArray();
        string prefix = namedResults.Length > 1 ? ResultsImport.GetCommonPrefix(names) : string.Empty;
        string suffix = namedResults.Length > 1 ? ResultsImport.GetCommonSuffix(names) : string.Empty;
        if (prefix.Length == 0 && suffix.Length == 0)
        {
            CloseWith(namedResults);
            return;
        }
        var nameDlg = new ImportResultsNameDlg(prefix, suffix, names);
        var rename = await nameDlg.ShowDialog<Func<string, string>?>(this);
        if (rename == null)
            return;
        // For the audit log, what the names shared, when the user removed any of it
        if (nameDlg.IsRemove)
        {
            _prefix = prefix.Length == 0 ? null : prefix;
            _suffix = suffix.Length == 0 ? null : suffix;
        }
        CloseWith(namedResults.Select(namedResult =>
            new KeyValuePair<string, MsDataFileUri[]>(rename(namedResult.Key), namedResult.Value)).ToArray());
    }

    // Several replicates get names unlike the document's and each other's, as ImportResultsDlg.EnsureUniqueNames
    private void CloseWith(KeyValuePair<string, MsDataFileUri[]>[] namedResults)
    {
        if (_createMultiple.IsChecked == true || _createMultipleMulti.IsChecked == true)
        {
            var names = Helpers.EnsureUniqueNames(namedResults.Select(namedResult => namedResult.Key).ToList(), _existingNames.ToHashSet());
            namedResults = namedResults.Select((namedResult, i) => new KeyValuePair<string, MsDataFileUri[]>(names[i], namedResult.Value)).ToArray();
        }
        // As ImportResultsDlg.FormSettings: a replicate is named only when the files all go to one
        bool isNamed = _createNew.IsChecked == true || _addExisting.IsChecked == true;
        FormSettings = new ResultsImport.ImportResultsSettings(
            namedResults.SelectMany(namedResult => namedResult.Value.Select(file => file.GetFilePath())).ToList(),
            _createMultiple.IsChecked == true, _createMultipleMulti.IsChecked == true, _createNew.IsChecked == true,
            isNamed ? namedResults[0].Key : ResultsImport.ImportResultsSettings.EMPTY.ReplicateName,
            _addExisting.IsChecked == true, () => OptimizationName,
            (MultiFileLoader.ImportResultsSimultaneousFileOptions)_simultaneousFiles.SelectedIndex, _prefix, _suffix);
        Close(namedResults);
    }
}

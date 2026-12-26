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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using pwiz.Common.Collections;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.FileUI;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// Which results files a shared document is to include, as Skyline's ShareResultsFilesDlg: those found are checked,
/// and those missing can be located. Closes with the <see cref="AuxiliaryFiles"/> chosen.
/// </summary>
internal sealed class ShareResultsFilesDlg : Window
{
    private readonly string? _documentPath;
    private readonly CheckedListBox _files = new() { Name = "checkedListBox" };
    private readonly ListBox _missingFiles = new() { Name = "listboxMissingFiles", Height = 90 };
    private readonly CheckBox _selectAll = new() { Content = "Select / deselect _all", IsThreeState = false };
    private readonly TextBlock _status = new() { Name = "checkedStatus" };
    private readonly StackPanel _missingPanel = new() { Spacing = 6 };
    private List<string> _missing;
    private bool _updating;

    public ShareResultsFilesDlg(string? documentPath, AuxiliaryFiles auxiliaryFiles)
    {
        _documentPath = documentPath;
        _missing = auxiliaryFiles.MissingFiles.ToList();
        Title = "Share Results Files";
        Width = 560;
        Height = 460;
        MinWidth = 380;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _files.SetItems(auxiliaryFiles.FoundFiles.Select(file => file.Filename),
            auxiliaryFiles.FoundFiles.Where(file => file.IsIncluded).Select(file => file.Filename).ToHashSet());
        _files.ItemCheckChanged += (_, _) => UpdateStatus();
        _selectAll.IsCheckedChanged += (_, _) =>
        {
            if (!_updating && _selectAll.IsChecked is { } isChecked)
            {
                _files.SetCheckedTexts(isChecked ? _files.Texts.ToHashSet() : new HashSet<string>());
                UpdateStatus();
            }
        };

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => Close(GetFiles());
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var locate = new Button { Content = "_Locate Files..." };
        locate.Click += async (_, _) => await LocateMissingFiles();
        var find = new Button { Content = "_Find in Folder..." };
        find.Click += async (_, _) => await FindInFolder();
        var locateButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        locateButtons.Children.Add(locate);
        locateButtons.Children.Add(find);
        _missingPanel.Children.Add(new TextBlock { Text = "Missing files:" });
        _missingPanel.Children.Add(_missingFiles);
        _missingPanel.Children.Add(locateButtons);

        var bottom = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        bottom.Children.Add(_selectAll);
        bottom.Children.Add(_status);
        bottom.Children.Add(_missingPanel);
        bottom.Children.Add(buttons);
        var label = new TextBlock { Text = "Files to include:", Margin = new Thickness(0, 0, 0, 4) };
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(label, PanelDock.Top);
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        panel.Children.Add(label);
        panel.Children.Add(bottom);
        panel.Children.Add(_files);
        Content = panel;
        UpdateStatus();
    }

    private AuxiliaryFiles GetFiles()
    {
        var included = _files.CheckedTexts.ToHashSet();
        return new AuxiliaryFiles(_files.Texts.Select(file => new FileChoice(file, included.Contains(file))).ToList(), _missing);
    }

    private void UpdateStatus()
    {
        _status.Text = GetFiles().ToString();
        _missingFiles.ItemsSource = _missing.ToList();
        _missingPanel.IsVisible = _missing.Count > 0;
        int includedCount = _files.CheckedTexts.Count;
        _updating = true;
        _selectAll.IsChecked = includedCount == 0 ? false : includedCount == _files.Texts.Count ? true : null;
        _updating = false;
        _selectAll.IsEnabled = _files.Texts.Count > 0;
    }

    private async Task LocateMissingFiles()
    {
        var files = await new OpenDataSourceDialog(Path.GetDirectoryName(_documentPath)).ShowDialog<MsDataFileUri[]?>(this);
        if (files != null)
            AddFound(files.OfType<MsDataFilePath>().Select(file => file.FilePath));
    }

    private async Task FindInFolder()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Please select the folder containing the missing files.",
        });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } folder)
            return;
        var matchedFiles = new List<string>();
        var missingNames = _missing.ToHashSet();
        try
        {
            await LongWaitDlg.PerformWork(this, SkylineResources.ImportResultsControl_FindResultsFiles_Searching_for_Results_Files, string.Empty,
                broker => AuxiliaryFiles.FindDataFiles(folder, missingNames, matchedFiles, broker));
        }
        catch (Exception x)
        {
            await MessageDlg.Show(this, TextUtil.LineSeparate(
                SkylineResources.ImportResultsControl_FindResultsFiles_An_error_occurred_attempting_to_find_results_files_, x.Message));
        }
        matchedFiles.Sort(NaturalFilenameComparer.Compare);
        AddFound(matchedFiles);
    }

    // Files located are checked, and are missing no more; the others the user chose are not the document's
    private void AddFound(IEnumerable<string> paths)
    {
        var found = paths.Where(path => _missing.Contains(Path.GetFileName(path))).ToList();
        var included = _files.CheckedTexts.Concat(found).ToHashSet();
        _missing = _missing.Except(found.Select(path => Path.GetFileName(path))).ToList();
        _files.SetItems(_files.Texts.Concat(found).ToList(), included);
        UpdateStatus();
    }
}

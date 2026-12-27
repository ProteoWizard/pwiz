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
using Avalonia.Layout;
using pwiz.Skyline.Model.Optimization;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Add Optimization Database, as Skyline's AddOptimizationLibraryDlg: one of the saved libraries, or a library file. Closes with
/// the path of the file, or null when cancelled.
/// </summary>
internal sealed class AddOptimizationLibraryDlg : EditItemDlg
{
    private readonly IReadOnlyList<OptimizationLibrary> _libraries;
    private readonly RadioButton _fromSettings = new() { Content = "A named optimization library:", GroupName = "OptimizationSource", IsChecked = true };
    private readonly RadioButton _fromFile = new() { Content = "An optimization library file:", GroupName = "OptimizationSource" };
    private readonly ComboBox _library = new() { MinWidth = 220 };
    private readonly TextBox _path = new() { Width = 320 };
    private readonly Button _browse = new() { Content = "Browse..." };

    public AddOptimizationLibraryDlg(IReadOnlyList<OptimizationLibrary> libraries) : base("Add Optimization Database")
    {
        _libraries = libraries;
        _library.ItemsSource = libraries.Select(library => library.Name).ToList();
        _library.SelectedIndex = libraries.Count > 0 ? 0 : -1;
        AddControl(new TextBlock { Text = "Import optimizations from:" });
        AddControl(_fromSettings);
        AddField("Library name:", _library);
        AddControl(_fromFile);
        AddField("File path:", _path);
        AddControl(_browse);
        _browse.Click += (_, _) => _ = Browse();
        _fromFile.IsCheckedChanged += (_, _) => UpdateSource();
        UpdateSource();
    }

    /// <summary>Asks for the library file, for Browse.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    private void UpdateSource()
    {
        bool fromFile = _fromFile.IsChecked == true;
        _library.IsEnabled = !fromFile;
        _path.IsEnabled = _browse.IsEnabled = fromFile;
    }

    private async Task Browse()
    {
        var path = await FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            DefaultExt = OptimizationDb.EXT,
            Filter = TextUtil.FileDialogFiltersAll(OptimizationDb.FILTER_OPTDB),
        });
        if (path != null)
            _path.Text = path;
    }

    protected override void OkDialog()
    {
        if (_fromFile.IsChecked != true)
        {
            if (_library.SelectedIndex < 0)
                ShowError("Please choose the optimization library you would like to add.", _library);
            else
                Close(_libraries[_library.SelectedIndex].DatabasePath);
            return;
        }
        string path = (_path.Text ?? string.Empty).Trim();
        const string specifyPath = "Please specify a path to an existing optimization library.";
        if (path.Length == 0)
            ShowError(specifyPath, _path);
        else if (!path.EndsWith(OptimizationDb.EXT))
            ShowError(string.Format(CultureInfo.CurrentCulture, "The file {0} is not an optimization library.", path), _path);
        else if (!File.Exists(path))
            ShowError(TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture, "The file {0} does not exist.", path), specifyPath), _path);
        else
            Close(path);
    }
}

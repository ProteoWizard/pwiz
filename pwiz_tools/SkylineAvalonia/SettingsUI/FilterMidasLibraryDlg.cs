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

using Avalonia.Controls;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Lib.Midas;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Filter MIDAS Library, as Skyline's FilterMidasLibraryDlg: the name and path of a library to hold the spectra of a MIDAS
/// library which match the document. Closes with the name and path, or null when cancelled.
/// </summary>
internal sealed class FilterMidasLibraryDlg : EditItemDlg
{
    private readonly TextBox _name = new() { Width = 320 };
    private readonly TextBox _path = new() { Width = 320 };
    private readonly IReadOnlyList<LibrarySpec> _existing;

    public FilterMidasLibraryDlg(string? documentPath, MidasLibSpec library, IReadOnlyList<LibrarySpec> existing) : base("Filter MIDAS Library")
    {
        _existing = existing;
        _name.Text = Helpers.GetUniqueName(library.Name.Insert(library.Name.StartsWith(MidasLibSpec.PREFIX) ? MidasLibSpec.PREFIX.Length : 0, "Filter_"),
            existing.Select(spec => spec.Name).ToArray());
        if (!string.IsNullOrEmpty(documentPath))
            _path.Text = Path.Combine(Path.GetDirectoryName(documentPath)!, Path.ChangeExtension(Path.GetFileName(library.FilePath), ".midas.blib"));
        AddField("Filtered library name:", _name);
        AddField("Filtered library path:", _path);
        var browse = new Button { Content = "Browse..." };
        browse.Click += (_, _) => _ = Browse();
        AddControl(browse);
    }

    /// <summary>Asks for files.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    private async Task Browse()
    {
        if (await FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
            {
                Title = "Export Filtered MIDAS Library",
                DefaultExt = BiblioSpecLiteSpec.EXT,
                Filter = TextUtil.FileDialogFiltersAll(BiblioSpecLiteSpec.FILTER_BLIB),
            }) is { } path)
            _path.Text = path;
    }

    protected override void OkDialog()
    {
        if (string.IsNullOrEmpty(_name.Text))
            ShowError("You must enter a name for the filtered library.", _name);
        else if (_existing.Any(spec => spec.Name == _name.Text))
            ShowError("A library with this name already exists.", _name);
        else if (string.IsNullOrEmpty(_path.Text))
            ShowError("You must enter a path for the filtered library.", _path);
        else
            Close(Tuple.Create(_name.Text, _path.Text));
    }
}

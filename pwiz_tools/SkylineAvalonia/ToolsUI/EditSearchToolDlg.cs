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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Tools;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.ToolsUI;

/// <summary>
/// As Skyline's EditSearchToolDlg: which program a kind of peptide search runs, in place of the one Skyline would
/// download, and what else to give it on its command line. Closes with the tool, or null when cancelled.
/// </summary>
internal sealed class EditSearchToolDlg : Window
{
    private readonly SearchTool? _searchTool;
    private readonly IReadOnlyList<SearchTool> _existing;
    private readonly ComboBox _toolName = new() { Name = "comboToolName", MinWidth = 200 };
    private readonly TextBox _path = new() { Name = "tbPath", Width = 360 };
    private readonly TextBox _extraArguments = new() { Name = "tbExtraArgs", Width = 360 };

    public EditSearchToolDlg(SearchTool? searchTool, IReadOnlyList<SearchTool> existing, FileDialogs fileDialogs)
    {
        _searchTool = searchTool;
        _existing = existing;
        Title = "Edit Tool";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        // Osprey is unreleased, and not a tool to add in a released build
        _toolName.ItemsSource = Enum.GetNames<SearchToolType>()
            .Where(name => Install.ShowUnreleasedFeatures || name != nameof(SearchToolType.Osprey)).ToList();
        _toolName.SelectedIndex = 0;
        if (searchTool != null)
        {
            _toolName.SelectedItem = searchTool.Name.ToString();
            _path.Text = searchTool.Path;
            _extraArguments.Text = searchTool.ExtraCommandlineArgs;
        }

        var browse = new Button { Content = "Browse..." };
        browse.Click += async (_, _) =>
        {
            if (await fileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
                {
                    Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter("All Executables", ToolDescription.EXTENSIONS)),
                }) is { } path)
            {
                _path.Text = path;
            }
        };
        var pathRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        pathRow.Children.Add(_path);
        pathRow.Children.Add(browse);
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += async (_, _) => await OkDialogAsync();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = "Name:" });
        panel.Children.Add(_toolName);
        panel.Children.Add(new TextBlock { Text = "Path:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(pathRow);
        panel.Children.Add(new TextBlock { Text = "Extra command-line arguments:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_extraArguments);
        buttons.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(buttons);
        Content = panel;
    }

    private async Task OkDialogAsync()
    {
        var name = Enum.Parse<SearchToolType>((string)_toolName.SelectedItem!);
        string path = (_path.Text ?? string.Empty).Trim();
        if (_existing.Any(tool => !ReferenceEquals(_searchTool, tool) && tool.Name == name))
            await ShowErrorAsync(_toolName, "The tool " + name + " is already configured.");
        else if (path.Length == 0)
            await ShowErrorAsync(_path, SkylineResources.AddPeakCompareDlg_OkDialog_File_path_cannot_be_empty_);
        else if (!File.Exists(path))
            await ShowErrorAsync(_path, "The file " + path + " does not exist.");
        else
            Close(new SearchTool(name, path, _extraArguments.Text ?? string.Empty, Path.GetDirectoryName(path), false));
    }

    private async Task ShowErrorAsync(Control control, string message)
    {
        await MessageDlg.Show(this, message);
        control.Focus();
    }
}

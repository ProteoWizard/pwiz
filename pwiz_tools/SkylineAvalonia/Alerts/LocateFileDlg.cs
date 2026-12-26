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
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Tools;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// As Skyline's LocateFileDlg: the path to a program a tool runs in, such as R, which is saved in the settings. Closes
/// with the path, or null when cancelled.
/// </summary>
internal sealed class LocateFileDlg : Window
{
    private readonly ProgramPathContainer _program;
    private readonly FileDialogs _fileDialogs;
    private readonly TextBox _path = new() { Name = "textPath", Width = 360 };

    public LocateFileDlg(ProgramPathContainer program, FileDialogs fileDialogs)
    {
        _program = program;
        _fileDialogs = fileDialogs;
        Title = MainWindow.AppName;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        if (Settings.Default.ToolFilePaths.TryGetValue(program, out var savedPath))
            _path.Text = savedPath;

        var browse = new Button { Content = "Browse..." };
        browse.Click += async (_, _) =>
        {
            if (await _fileDialogs.ShowOpenFileDialog(this, new FileDialogOptions()) is { } path)
                _path.Text = path;
        };
        var field = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        field.Children.Add(_path);
        field.Children.Add(browse);
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = GetMessage(program, savedPath != null), TextWrapping = TextWrapping.Wrap, MaxWidth = 440 });
        panel.Children.Add(field);
        panel.Children.Add(buttons);
        Content = panel;
    }

    private static string GetMessage(ProgramPathContainer program, bool isSaved)
    {
        string version = program.ProgramVersion;
        string requires = version != null
            ? SkylineResources.LocateFileDlg_LocateFileDlg_This_tool_requires_0_version_1
            : "This tool requires {0}.";
        string otherwise = version != null
            ? SkylineResources.LocateFileDlg_LocateFileDlg_Otherwise__please_cancel_and_install__0__version__1__first
            : "Otherwise, please cancel and install {0} first,";
        string message = isSaved
            ? TextUtil.LineSeparate(requires,
                SkylineResources.LocateFileDlg_LocateFileDlg_Below_is_the_saved_value_for_the_path_to_the_executable,
                SkylineResources.LocateFileDlg_LocateFileDlg_Please_verify_and_update_if_incorrect)
            : TextUtil.LineSeparate(requires,
                SkylineResources.LocateFileDlg_LocateFileDlg_If_you_have_it_installed_please_provide_the_path_below,
                otherwise, SkylineResources.LocateFileDlg_LocateFileDlg_then_run_the_tool_again);
        return string.Format(message, program.ProgramName, version);
    }

    // No path removes the one saved
    private void OkDialog()
    {
        string path = (_path.Text ?? string.Empty).Trim();
        if (path.Length > 0 && !File.Exists(path))
        {
            _ = MessageDialog.ShowAsync(this, SkylineResources.LocateFileDlg_PathPasses_You_have_not_provided_a_valid_path_, MainWindow.AppName);
            _path.Focus();
            return;
        }
        // A new dictionary, for the settings to see that it changed
        var paths = new SerializableDictionary<ProgramPathContainer, string>();
        foreach (var entry in Settings.Default.ToolFilePaths.Where(entry => !Equals(entry.Key, _program)))
            paths.Add(entry.Key, entry.Value);
        if (path.Length > 0)
            paths.Add(_program, path);
        Settings.Default.ToolFilePaths = paths;
        Close(path);
    }
}

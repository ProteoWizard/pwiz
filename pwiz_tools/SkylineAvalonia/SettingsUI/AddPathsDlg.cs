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
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Input files for a library, typed or pasted one path to a line, as Skyline's AddPathsDlg. Closing with OK gives the
/// paths; Cancel gives null.
/// </summary>
internal sealed class AddPathsDlg : Window
{
    private readonly TextBox _paths = new() { AcceptsReturn = true, Width = 460, Height = 200 };

    public AddPathsDlg()
    {
        Title = "Add Paths";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var ok = new Button { Content = "OK", MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        panel.Children.Add(new TextBlock { Text = "Paths:" });
        panel.Children.Add(_paths);
        panel.Children.Add(buttons);
        Content = panel;
    }

    private void OkDialog()
    {
        var paths = (_paths.Text ?? string.Empty).Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
        var badPaths = paths.Where(path => !File.Exists(path)).ToList();
        string message = "The following files could not be found:";
        if (badPaths.Count == 0)
        {
            badPaths = paths.Where(path => !LibraryInputFiles.IsValid(path)).ToList();
            message = "The following files are not valid library input files:";
        }
        if (badPaths.Count > 0)
        {
            _ = MessageDlg.Show(this, TextUtil.LineSeparate(new[] { message, string.Empty }.Concat(badPaths.Select(path => @"    " + path))));
            return;
        }
        Close(paths);
    }
}

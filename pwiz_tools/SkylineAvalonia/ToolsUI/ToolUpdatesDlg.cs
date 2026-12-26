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
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Menus;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.ToolsUI;

/// <summary>
/// Tools > Updates, as Skyline's ToolUpdatesDlg: the installed tools the Tool Store has a newer version of, to choose
/// which to download and install.
/// </summary>
internal sealed class ToolUpdatesDlg : Window
{
    private readonly ToolsMenu _toolsMenu;
    private readonly List<(CheckBox Box, string Identifier, string Name)> _packages = new();

    public ToolUpdatesDlg(ToolsMenu toolsMenu, IEnumerable<ToolDescription> tools)
    {
        _toolsMenu = toolsMenu;
        Title = "Tool Updates";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        // A package may have several tools
        var list = new StackPanel { Spacing = 4, Width = 320, MinHeight = 120 };
        foreach (var package in tools.GroupBy(tool => (tool.PackageIdentifier, tool.PackageName)))
        {
            var box = new CheckBox { Content = package.Key.PackageName, IsChecked = true };
            _packages.Add((box, package.Key.PackageIdentifier, package.Key.PackageName));
            list.Children.Add(box);
        }
        var update = new Button { Content = "Update", IsDefault = true, MinWidth = 80 };
        update.Click += async (_, _) => await OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(update);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "Updates are available for these tools:" });
        panel.Children.Add(list);
        panel.Children.Add(buttons);
        Content = panel;
    }

    private async Task OkDialog()
    {
        var chosen = _packages.Where(package => package.Box.IsChecked == true).ToList();
        if (chosen.Count == 0)
        {
            await MessageDlg.Show(this, SkylineResources.ToolUpdatesDlg_btnUpdate_Click_Please_select_at_least_one_tool_to_update_);
            return;
        }
        var updated = new List<string>();
        var failed = new List<string>();
        foreach (var package in chosen)
        {
            // Not in the Tools folder, where an unknown file would be taken for part of a tool
            using var fileSaver = new FileSaver(Path.Combine(Path.GetTempPath(), package.Name + ToolDescription.EXT_INSTALL));
            var download = new ProgressWaitBroker(progressMonitor => ToolStoreUtil.ToolStoreClient.GetToolZipFile(progressMonitor,
                new ProgressStatus(string.Format("Downloading {0}", package.Name)), package.Identifier, fileSaver));
            try
            {
                if (!await LongWaitDlg.PerformWork(this, Title!, string.Empty, download.PerformWork))
                    break;
                var messages = _toolsMenu.InstallZip(fileSaver.SafeName);
                if (messages.Count == 0)
                    updated.Add(package.Name);
                else
                    failed.Add(package.Name + ": " + TextUtil.LineSeparate(messages));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception e)
            {
                failed.Add(package.Name + ": " + e.Message);
            }
        }
        var lines = new List<string>();
        if (updated.Count > 0)
            lines.AddRange(updated.Prepend("Successfully updated the following tools:"));
        if (failed.Count > 0)
            lines.AddRange(failed.Prepend("Failed to update the following tools:"));
        if (lines.Count > 0)
            await MessageDlg.Show(this, TextUtil.LineSeparate(lines));
        if (updated.Count > 0)
            Close(true);
    }
}

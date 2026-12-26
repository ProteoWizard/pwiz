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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Settings > Save Current, as Skyline's SaveSettingsDlg: the name to save the settings of the document by. Closing
/// with OK gives the name; Cancel gives null.
/// </summary>
internal sealed class SaveSettingsDlg : Window
{
    private readonly TextBox _name = new() { MinWidth = 260 };

    public SaveSettingsDlg()
    {
        Title = "Save Settings";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => _ = OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = "Name:" });
        panel.Children.Add(_name);
        panel.Children.Add(buttons);
        Content = panel;
        Opened += (_, _) => _name.Focus();
    }

    private async Task OkDialog()
    {
        string name = _name.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
            await MessageDlg.Show(this, "Name cannot be empty.");
        else if (Settings.Default.SrmSettingsList.All(settings => settings.Name != name) || await MultiButtonMsgDlg.ShowOkCancel(this,
                     TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture, "The name '{0}' already exists.", name),
                         "Do you want to overwrite the existing settings?")))
        {
            Close(name);
            return;
        }
        _name.Focus();
    }
}

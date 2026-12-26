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
using pwiz.Skyline.Model.Irt;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Select iRT Standard, as Skyline's SelectIrtStandardDlg: which of the iRT standards found in a library to use.
/// Closes with the standard, or null when cancelled.
/// </summary>
internal sealed class SelectIrtStandardDlg : Window
{
    public SelectIrtStandardDlg(IEnumerable<IrtStandard> standards)
    {
        Title = "Select iRT Standard";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var choices = new ComboBox { MinWidth = 260, ItemsSource = standards.ToList(), SelectedIndex = 0 };
        var fields = new StackPanel { Spacing = 6 };
        fields.Children.Add(new TextBlock { Text = "Multiple iRT standards were detected. Select the one you would like to use:" });
        fields.Children.Add(choices);
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => Close(choices.SelectedItem);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
    }
}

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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// The retention time regression graph's Set Threshold, as Skyline's RegressionRTThresholdDlg: the least r the
/// refined regression must reach, between 0 and 1. Closes with the threshold, or null when cancelled.
/// </summary>
internal sealed class RegressionRTThresholdDlg : Window
{
    private readonly TextBox _threshold = new() { Width = 80, HorizontalAlignment = HorizontalAlignment.Left };

    public RegressionRTThresholdDlg(double threshold)
    {
        Title = "Set Retention Time Threshold";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _threshold.Text = threshold.ToString(CultureInfo.CurrentCulture);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var fields = new StackPanel { Spacing = 6, MaxWidth = 260 };
        fields.Children.Add(new TextBlock
        {
            Text = "Specify the target minimum value of r for the retention time linear regression.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        fields.Children.Add(new TextBlock { Text = "Threshold:" });
        fields.Children.Add(_threshold);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
        Opened += (_, _) => _threshold.Focus();
    }

    private void OkDialog()
    {
        string? error = null;
        if (!double.TryParse(_threshold.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out double threshold))
            error = "Threshold must contain a decimal value.";
        else if (threshold < 0)
            error = "Threshold must be greater than or equal to 0.";
        else if (threshold > 1)
            error = "Threshold must be less than or equal to 1.";
        if (error != null)
        {
            _threshold.Focus();
            _ = MessageDialog.ShowAsync(this, error, MainWindow.AppName);
            return;
        }
        Close((double?)threshold);
    }
}

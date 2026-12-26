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
using pwiz.Skyline.Properties;
using Pwiz.Gui.Dialogs;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// The chromatogram graph's Retention Times > Above Threshold, as Skyline's ChromatogramRTThresholdDlg: the least
/// intensity a peak must have to be labeled. OK saves it, and that peaks are labeled by it, and closes with true.
/// </summary>
internal sealed class ChromatogramRTThresholdDlg : Window
{
    // The persisted name of ShowRTChrom.threshold
    private const string SHOW_RT_THRESHOLD = "threshold";

    private readonly TextBox _threshold = new() { Width = 100, HorizontalAlignment = HorizontalAlignment.Left };

    public ChromatogramRTThresholdDlg()
    {
        Title = "Retention Time Intensity Threshold";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        if (Settings.Default.ShowRetentionTimesThreshold > 0)
            _threshold.Text = Settings.Default.ShowRetentionTimesThreshold.ToString(CultureInfo.CurrentCulture);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var fields = new StackPanel { Spacing = 6, MaxWidth = 260 };
        fields.Children.Add(new TextBlock
        {
            Text = "Specify the minimum intensity for which retention time labels will be shown.",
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
        if (error != null)
        {
            _threshold.Focus();
            _ = MessageDialog.ShowAsync(this, error, MainWindow.AppName);
            return;
        }
        Settings.Default.ShowRetentionTimesThreshold = threshold;
        Settings.Default.ShowRetentionTimesEnum = SHOW_RT_THRESHOLD;
        Close(true);
    }
}

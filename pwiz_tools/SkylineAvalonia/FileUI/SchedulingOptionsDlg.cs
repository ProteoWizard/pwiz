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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Properties;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Scheduling Data, as Skyline's SchedulingOptionsDlg: whether a scheduled method uses the average retention
/// times of the replicates or those of one replicate. Closes with the choice, or null when cancelled. Skyline's
/// trends option, which it hides, is not here.
/// </summary>
internal sealed class SchedulingOptionsDlg : Window
{
    /// <summary>How a scheduled method is scheduled, and from which replicate when from one.</summary>
    public sealed record Choice(ExportSchedulingAlgorithm Algorithm, int? ReplicateNum);

    private readonly RadioButton _average = new() { Content = "Use retention time average", GroupName = "Scheduling", IsChecked = true };
    private readonly RadioButton _single = new() { Content = "Use values from a single data set", GroupName = "Scheduling" };
    private readonly ComboBox _replicate = new() { MinWidth = 200, IsEnabled = false };

    private readonly Func<int, bool> _canUseReplicate;

    /// <param name="document">The document to schedule</param>
    /// <param name="canUseReplicate">Whether the transitions can be ranked by the replicate with an index, when
    /// the method needs them ranked</param>
    public SchedulingOptionsDlg(SrmDocument document, Func<int, bool> canUseReplicate)
    {
        _canUseReplicate = canUseReplicate;
        Title = "Scheduling Data";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _replicate.ItemsSource = document.Settings.MeasuredResults.Chromatograms.Select(chromatograms => chromatograms.Name).ToList();
        // As radioSingleDataSet_CheckedChanged: the last replicate, when from one
        _single.IsCheckedChanged += (_, _) =>
        {
            _replicate.IsEnabled = _single.IsChecked == true;
            _replicate.SelectedIndex = _replicate.IsEnabled ? _replicate.ItemCount - 1 : -1;
        };
        _single.IsChecked = !Settings.Default.ScheduleAvergeRT;

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var options = new StackPanel { Spacing = 6 };
        options.Children.Add(_average);
        options.Children.Add(_single);
        var replicate = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(24, 0, 0, 0) };
        replicate.Children.Add(new TextBlock { Text = "Replicate:", VerticalAlignment = VerticalAlignment.Center });
        replicate.Children.Add(_replicate);
        options.Children.Add(replicate);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(options);
        Content = panel;
    }

    /// <summary>As SchedulingOptionsDlg.OkDialog.</summary>
    private void OkDialog()
    {
        bool single = _single.IsChecked == true;
        if (single && !_canUseReplicate(Math.Max(0, _replicate.SelectedIndex)))
        {
            _ = MessageDialog.ShowAsync(this, string.Format(
                "The replicate {0} contains peptides without enough information to rank transitions for triggered acquisition.",
                _replicate.SelectedItem), MainWindow.AppName);
            return;
        }
        Settings.Default.ScheduleAvergeRT = !single;
        Close(single
            ? new Choice(ExportSchedulingAlgorithm.Single, Math.Max(0, _replicate.SelectedIndex))
            : new Choice(ExportSchedulingAlgorithm.Average, null));
    }
}

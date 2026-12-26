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
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// As Skyline's SchedulingGraphPropertyDlg: the time windows the retention time scheduling graph compares, and the
/// count of primary transitions of a triggered method. OK saves them to the settings and closes the dialog with
/// true. The Bruker template file is not here, because the graph does not draw a schedule from one.
/// </summary>
internal sealed class SchedulingGraphPropertyDlg : Window
{
    private readonly TextBox _timeWindows = new() { Width = 160 };
    private readonly TextBox _primaryTransitionCount = new() { Width = 80 };

    public SchedulingGraphPropertyDlg()
    {
        Title = "Scheduling Graph Properties";
        Width = 320;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _timeWindows.Text = string.Join(", ", ScheduleWindows.Select(window => window.ToString(CultureInfo.CurrentCulture)));
        int primaryTransitionCount = Settings.Default.PrimaryTransitionCountGraph;
        _primaryTransitionCount.Text = primaryTransitionCount == 0 ? string.Empty : primaryTransitionCount.ToString(CultureInfo.CurrentCulture);

        var timeWindows = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        timeWindows.Children.Add(_timeWindows);
        timeWindows.Children.Add(new TextBlock { Text = "min", VerticalAlignment = VerticalAlignment.Center });
        _primaryTransitionCount.HorizontalAlignment = HorizontalAlignment.Left;

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0),
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = "Time windows:" });
        panel.Children.Add(timeWindows);
        panel.Children.Add(new TextBlock { Text = "Primary transition count:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_primaryTransitionCount);
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>The windows to compare, in minutes, which the settings keep comma separated in the invariant culture.</summary>
    public static IReadOnlyList<double> ScheduleWindows
    {
        get
        {
            var windows = new List<double>();
            foreach (var value in (Settings.Default.RTScheduleWindows ?? string.Empty).Split(','))
            {
                if (double.TryParse(value.Trim(), NumberStyles.Float | NumberStyles.AllowThousands,
                                    NumberFormatInfo.InvariantInfo, out double window))
                {
                    windows.Add(window);
                }
            }
            return windows;
        }
        private set => Settings.Default.RTScheduleWindows =
            string.Join(",", value.Select(window => window.ToString(CultureInfo.InvariantCulture)));
    }

    private void OkDialog()
    {
        var timeWindows = new List<double>();
        foreach (var text in (_timeWindows.Text ?? string.Empty).Split(','))
        {
            if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out double window))
            {
                ShowFieldError(_timeWindows, "Time windows must contain a comma separated list of decimal values.");
                return;
            }
            if (window < PeptidePrediction.MIN_MEASURED_RT_WINDOW || window > PeptidePrediction.MAX_MEASURED_RT_WINDOW)
            {
                ShowFieldError(_timeWindows, string.Format(CultureInfo.CurrentCulture, "Each value of Time windows must be between {0} and {1}.",
                    PeptidePrediction.MIN_MEASURED_RT_WINDOW, PeptidePrediction.MAX_MEASURED_RT_WINDOW));
                return;
            }
            timeWindows.Add(window);
        }

        int primaryTransitionCount = 0;
        if (!string.IsNullOrEmpty(_primaryTransitionCount.Text) &&
            (!int.TryParse(_primaryTransitionCount.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out primaryTransitionCount) ||
             primaryTransitionCount < AbstractMassListExporter.PRIMARY_COUNT_MIN ||
             primaryTransitionCount > AbstractMassListExporter.PRIMARY_COUNT_MAX))
        {
            ShowFieldError(_primaryTransitionCount, string.Format(CultureInfo.CurrentCulture, "Primary transition count must be an integer between {0} and {1}.",
                AbstractMassListExporter.PRIMARY_COUNT_MIN, AbstractMassListExporter.PRIMARY_COUNT_MAX));
            return;
        }

        timeWindows.Sort();
        ScheduleWindows = timeWindows;
        Settings.Default.PrimaryTransitionCountGraph = primaryTransitionCount;
        Close(true);
    }

    private void ShowFieldError(TextBox textBox, string error)
    {
        textBox.Focus();
        _ = MessageDialog.ShowAsync(this, error, MainWindow.AppName);
    }
}

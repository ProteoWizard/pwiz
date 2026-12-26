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
using Avalonia.Media;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// As Skyline's AddRetentionTimePredictorDlg: offers a retention time predictor which uses the iRT values of a library.
/// Yes closes with the predictor, whose calculator is an <see cref="RCalcIrt"/>, and No with null.
/// </summary>
internal sealed class AddRetentionTimePredictorDlg : Window
{
    private readonly RCalcIrt _calculator;
    private readonly TextBox _name = new() { Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _window = new() { Width = 80 };

    public AddRetentionTimePredictorDlg(string libraryName, string libraryPath)
    {
        Title = "Add Retention Time Predictor";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _calculator = new RCalcIrt(Helpers.GetUniqueName(libraryName, Settings.Default.RTScoreCalculatorList.Select(calc => calc.Name).ToArray()), libraryPath);
        _name.Text = Helpers.GetUniqueName(libraryName, Settings.Default.RetentionTimeList.Select(regression => regression.Name).ToArray());
        _window.Text = ImportPeptideSearch.DEFAULT_RT_WINDOW.ToString(CultureInfo.CurrentCulture);

        var yes = new Button { Content = "_Yes", IsDefault = true, MinWidth = 80 };
        yes.Click += (_, _) => OkDialog();
        var no = new Button { Content = "_No", IsCancel = true, MinWidth = 80 };
        no.Click += (_, _) => Close(null);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0),
        };
        buttons.Children.Add(yes);
        buttons.Children.Add(no);
        var windowRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        windowRow.Children.Add(_window);
        windowRow.Children.Add(new TextBlock { Text = "min", VerticalAlignment = VerticalAlignment.Center });
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock
        {
            Text = "The library you are adding contains iRT information. Would you like to add a retention time predictor using this information?",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock { Text = "Name:" });
        panel.Children.Add(_name);
        panel.Children.Add(new TextBlock { Text = "Time window:" });
        panel.Children.Add(windowRow);
        panel.Children.Add(buttons);
        Content = panel;
    }

    private void OkDialog()
    {
        string name = _name.Text?.Trim() ?? string.Empty;
        string? error = null;
        if (!double.TryParse(_window.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double window) || window <= 0)
            error = "Time window must be a number greater than zero.";
        else if (name.Length == 0)
            error = "Name cannot be empty.";
        else if (Settings.Default.RetentionTimeList.Any(regression => regression.Name == name))
            error = "A retention time predictor with that name already exists. Please choose a new name.";
        if (error != null)
            _ = MessageDlg.Show(this, error);
        else
            Close(new RetentionTimeRegression(name, _calculator, null, null, window, new List<MeasuredRetentionTime>()));
    }
}

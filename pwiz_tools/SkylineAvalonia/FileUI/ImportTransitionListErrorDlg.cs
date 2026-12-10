/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using pwiz.Skyline.Model;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// As Skyline's ImportTransitionListErrorDlg: the errors found in a transition list, each with its line and
/// column. When some transitions have no errors and the list is being imported, OK leaves out the ones that
/// have and Cancel goes back to the list. Closes with true for OK when there is something to import.
/// </summary>
internal sealed class ImportTransitionListErrorDlg : Window
{
    public ImportTransitionListErrorDlg(IReadOnlyList<TransitionImportErrorInfo> errors, bool isErrorAll, bool offerCancelButton)
    {
        Title = "Import Transition List";
        Width = 640;
        Height = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        string message;
        if (isErrorAll)
        {
            message = errors.Count == 1
                ? "The imported transition contains an error. Please check the transition list and the Skyline settings and try importing again."
                : string.Format(CultureInfo.CurrentCulture, "All {0} transitions contained errors.  Please check the transition list for errors and try importing again.", errors.Count);
        }
        else if (offerCancelButton)
        {
            message = errors.Count == 1
                ? "A transition contained an error. Skip this transition and import the rest?"
                : string.Format(CultureInfo.CurrentCulture, "{0} transitions contained errors. Skip these {0} transitions and import the rest?", errors.Count);
        }
        else
        {
            message = errors.Count == 1
                ? "A transition contained an error."
                : string.Format(CultureInfo.CurrentCulture, "{0} transitions contained errors.", errors.Count);
        }

        var grid = new TextGrid();
        grid.SetRows(new[] { "Error", "Line", "Column" }, errors.Select(error => (IReadOnlyList<string>)new[]
        {
            error.ErrorMessage,
            error.LineNum?.ToString(CultureInfo.CurrentCulture) ?? string.Empty,
            error.Column?.ToString(CultureInfo.CurrentCulture) ?? string.Empty,
        }));

        // When every transition has an error, OK only closes this window, as Cancel does
        bool canImport = !isErrorAll;
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => Close(canImport);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Margin = new Thickness(0, 10, 0, 0),
        };
        buttons.Children.Add(ok);
        if (canImport && offerCancelButton)
        {
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
            cancel.Click += (_, _) => Close(false);
            buttons.Children.Add(cancel);
        }
        else
        {
            ok.IsCancel = true;
        }

        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(text, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(text);
        panel.Children.Add(buttons);
        panel.Children.Add(grid);
        Content = panel;
    }
}

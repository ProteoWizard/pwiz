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
using pwiz.Skyline.Model.GroupComparison;

namespace pwiz.SkylineAvalonia.Controls.GroupComparison;

/// <summary>
/// As Skyline's MatchExpressionListDlg: a list of names, one on each line, which becomes the regular expression
/// of the dialog it was opened from as it is typed. Cancel puts back the expression there was.
/// </summary>
internal sealed class MatchExpressionListDlg : Window
{
    public MatchExpressionListDlg(CreateMatchExpressionDlg expressionDlg)
    {
        Title = "Enter List";
        Width = 300;
        Height = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        string oldExpression = expressionDlg.RegularExpression;
        var names = new TextBox { AcceptsReturn = true };
        names.TextChanged += (_, _) => expressionDlg.RegularExpression = MatchExpressionBuilder.ListToRegex(names.Text);

        var ok = new Button { Content = "OK", MinWidth = 80 };
        ok.Click += (_, _) => Close();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) =>
        {
            expressionDlg.RegularExpression = oldExpression;
            Close();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12), VerticalSpacing = 8 };
        var label = new TextBlock { Text = "Enter a list of identifiers on separate lines." };
        DockPanel.SetDock(label, PanelDock.Top);
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(label);
        panel.Children.Add(buttons);
        panel.Children.Add(names);
        Content = panel;
    }
}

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

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Add Standard Peptides, as Skyline's AddIrtStandardsDlg: how many of the peptides found to use as iRT standards.
/// Closes with the number, or null when cancelled.
/// </summary>
internal sealed class AddIrtStandardsDlg : Window
{
    private readonly int _peptideCount;
    private readonly TextBox _standardCount = new() { Width = 80, HorizontalAlignment = HorizontalAlignment.Left };

    public AddIrtStandardsDlg(int peptideCount, string message)
    {
        _peptideCount = peptideCount;
        Title = "Add Standard Peptides";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var fields = new StackPanel { Spacing = 6, Width = 340 };
        fields.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        fields.Children.Add(new TextBlock { Text = "Peptide count:" });
        fields.Children.Add(_standardCount);
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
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
        Opened += (_, _) => _standardCount.Focus();
    }

    private void OkDialog()
    {
        if (EditIsolationSchemeDlg.ValidateInteger(this, _standardCount, "Peptide count", CalibrateIrtDlg.MIN_STANDARD_PEPTIDES, _peptideCount, out int count))
            Close((int?)count);
    }
}

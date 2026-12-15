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

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// As Skyline's PasteTypeDlg (Paste Type): asks whether pasted amino acid text is a single protein sequence or
/// a list of peptide sequences. OK closes it with true for a peptide list and false for a protein, and Cancel
/// with null.
/// </summary>
internal sealed class PasteTypeDlg : Window
{
    private readonly RadioButton _protein = new() { Content = "single protein sequence", GroupName = "PasteType", IsChecked = true };
    private readonly RadioButton _peptides = new() { Content = "list of peptides sequences", GroupName = "PasteType" };

    public PasteTypeDlg()
    {
        Title = "Paste Type";
        Width = 320;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var choices = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        choices.Children.Add(new TextBlock { Text = "The pasted text is a" });
        choices.Children.Add(_protein);
        choices.Children.Add(_peptides);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => Close(_peptides.IsChecked == true);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(choices);
        Content = panel;
    }
}

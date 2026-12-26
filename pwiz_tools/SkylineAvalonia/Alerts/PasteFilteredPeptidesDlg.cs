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
using Avalonia.Media;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// As Skyline's PasteFilteredPeptidesDlg (Paste Peptides): lists the pasted peptides the peptide filter would
/// not accept and asks whether to leave them out. Filter closes it with true, Keep with false, and Cancel, which
/// pastes nothing, with null.
/// </summary>
internal sealed class PasteFilteredPeptidesDlg : Window
{
    public PasteFilteredPeptidesDlg(IList<string> peptides)
    {
        Title = "Paste Peptides";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        bool single = peptides.Count == 1;
        var text = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        text.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = single
                ? "The following peptide did not meet the current filter criteria:"
                : "The following peptides did not meet the current filter criteria:",
        });
        text.Children.Add(new ScrollViewer
        {
            MaxHeight = 240,
            Content = new SelectableTextBlock { Text = TextUtil.LineSeparate(peptides), FontFamily = new FontFamily("Courier New") },
        });
        text.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = single ? "Do you want to filter it from the pasted list?" : "Do you want to filter them from the pasted list?",
        });

        var filter = new Button { Content = "Filter", IsDefault = true, MinWidth = 80 };
        filter.Click += (_, _) => Close(true);
        var keep = new Button { Content = "Keep", MinWidth = 80 };
        keep.Click += (_, _) => Close(false);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(filter);
        buttons.Children.Add(keep);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(text);
        Content = panel;
    }
}

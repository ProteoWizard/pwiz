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
using Avalonia.Media;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// Asks whether to keep the proteins an import added with no peptides that pass the filter, as Skyline's
/// EmptyProteinsDlg: Keep closes it with true, Remove with false, and Cancel, which imports nothing, with null.
/// </summary>
internal sealed class EmptyProteinsDlg : Window
{
    // As EmptyProteinsDlg, which warns from this many empty proteins
    private const int MIN_EMPTY_PROTEINS_PERFORMANCE_WARNING = 500;

    public EmptyProteinsDlg(int emptyProteins)
    {
        EmptyProteins = emptyProteins;
        Title = MainWindow.AppName;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        string proteins = emptyProteins == 1
            ? "1 new protein"
            : string.Format(CultureInfo.CurrentCulture, "{0} new proteins", emptyProteins);
        var text = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        text.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = string.Format(CultureInfo.CurrentCulture,
                "This operation has added {0} with no peptides meeting your current filter criteria.", proteins) +
                   Environment.NewLine + "Do you want to remove all empty proteins before showing the document?",
        });
        if (emptyProteins >= MIN_EMPTY_PROTEINS_PERFORMANCE_WARNING)
            text.Children.Add(new TextBlock { Text = "Keeping this many empty proteins may impact performance.", TextWrapping = TextWrapping.Wrap });

        var keep = new Button { Content = "Keep", MinWidth = 80 };
        keep.Click += (_, _) => Close(true);
        var remove = new Button { Content = "Remove", IsDefault = true, MinWidth = 80 };
        remove.Click += (_, _) => Close(false);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(keep);
        buttons.Children.Add(remove);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(text);
        Content = panel;
    }

    /// <summary>How many proteins the import added with no peptides.</summary>
    public int EmptyProteins { get; }
}

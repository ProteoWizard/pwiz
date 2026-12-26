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
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Choose Samples, as Skyline's ImportResultsSamplesDlg: which of the samples in one file to import, all of
/// them to begin with. Closes with the places of those checked, or null when cancelled.
/// </summary>
internal sealed class ImportResultsSamplesDlg : Window
{
    private readonly CheckedListBox _samples = new() { Width = 300, Height = 230 };
    private readonly CheckBox _selectAll = new() { Content = "Select / deselect _all", IsChecked = true };

    public ImportResultsSamplesDlg(string filePath, IReadOnlyCollection<string> sampleNames)
    {
        Title = "Choose Samples";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _samples.SetItems(sampleNames, sampleNames.ToList());
        _selectAll.IsCheckedChanged += (_, _) =>
            _samples.SetCheckedTexts(_selectAll.IsChecked == true ? _samples.Texts.ToList() : Array.Empty<string>());

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => Close(_samples.CheckedIndices);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var fields = new StackPanel { Spacing = 6 };
        fields.Children.Add(new TextBlock { Text = "Multiple samples were found in the file" });
        fields.Children.Add(new TextBlock { Text = Path.GetFileName(filePath) });
        fields.Children.Add(new TextBlock { Text = "Please choose the ones you want to import." });
        fields.Children.Add(_samples);
        fields.Children.Add(_selectAll);
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
    }
}

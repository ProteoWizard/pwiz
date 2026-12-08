/*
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
using pwiz.Skyline.Model.Databinding;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>
/// Chooses the format a column's numbers are shown in, as Skyline's ChooseFormatDlg (Choose Format): one of
/// the formats offered, or a .NET format string typed in. Closing with OK gives true and leaves the format
/// in <see cref="FormatText"/>, empty for the column's own format.
/// </summary>
internal sealed class ChooseFormatDlg : Window
{
    private readonly ComboBox _format = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _customFormat = new();
    private bool _inChangeText;

    public ChooseFormatDlg(string? formatText)
    {
        Title = "Choose Format";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _format.Items.Add(string.Empty);
        foreach (var suggestion in FormatSuggestion.ListFormatSuggestions(CultureInfo.CurrentCulture))
            _format.Items.Add(suggestion);
        _format.SelectionChanged += (_, _) =>
        {
            if (!_inChangeText && _format.SelectedItem is FormatSuggestion suggestion)
                _customFormat.Text = suggestion.FormatString;
        };
        _customFormat.TextChanged += (_, _) => SelectSuggestion();
        _customFormat.Text = formatText ?? string.Empty;
        SelectSuggestion();

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => Close(true);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(10) };
        panel.Children.Add(new TextBlock { Text = "Choose from one of these predefined formats or type a custom format pattern.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_format);
        panel.Children.Add(new TextBlock { Text = "Custom format string:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_customFormat);
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>The format chosen, or empty for the column's own.</summary>
    public string FormatText => _customFormat.Text ?? string.Empty;

    /// <summary>Shows in the list the format the text is, if it is one of them, else the empty item.</summary>
    private void SelectSuggestion()
    {
        if (_inChangeText)
            return;
        _inChangeText = true;
        try
        {
            int selectedIndex = 0;
            for (int i = 0; i < _format.Items.Count; i++)
            {
                if (_format.Items[i] is FormatSuggestion suggestion && suggestion.FormatString == FormatText)
                {
                    selectedIndex = i;
                    break;
                }
            }
            _format.SelectedIndex = selectedIndex;
        }
        finally
        {
            _inChangeText = false;
        }
    }
}

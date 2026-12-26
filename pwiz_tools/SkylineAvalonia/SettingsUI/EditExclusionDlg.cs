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
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// As Skyline's EditExclusionDlg (Edit Exclusion): a named regular expression, which excludes the peptides whose
/// sequence matches it, or those whose sequence does not. OK closes the dialog with the exclusion, Cancel with null.
/// </summary>
internal sealed class EditExclusionDlg : Window
{
    private readonly PeptideExcludeRegex? _exclusion;
    private readonly IReadOnlyList<PeptideExcludeRegex> _existing;
    private readonly TextBox _name = new() { Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _regex = new() { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly RadioButton _sequence = new() { Content = "Amino acid sequence", GroupName = "ApplyTo" };
    private readonly RadioButton _modifiedSequence = new() { Content = "Light modified sequence", GroupName = "ApplyTo" };
    private readonly RadioButton _matching = new() { Content = "Matching expression", GroupName = "Exclude" };
    private readonly RadioButton _notMatching = new() { Content = "Not matching expression", GroupName = "Exclude" };

    public EditExclusionDlg(PeptideExcludeRegex? exclusion, IReadOnlyList<PeptideExcludeRegex> existing)
    {
        _exclusion = exclusion;
        _existing = existing;
        Title = "Edit Exclusion";
        Width = 320;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _name.Text = exclusion?.Name ?? string.Empty;
        _regex.Text = exclusion?.Regex ?? string.Empty;
        _modifiedSequence.IsChecked = exclusion?.IsMatchMod == true;
        _sequence.IsChecked = exclusion?.IsMatchMod != true;
        _notMatching.IsChecked = exclusion?.IsIncludeMatch == true;
        _matching.IsChecked = exclusion?.IsIncludeMatch != true;

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0),
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 3 };
        panel.Children.Add(new TextBlock { Text = "Name:" });
        panel.Children.Add(_name);
        panel.Children.Add(new TextBlock { Text = "Exclusion regular expression:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_regex);
        panel.Children.Add(new TextBlock { Text = "Apply match to:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_sequence);
        panel.Children.Add(_modifiedSequence);
        panel.Children.Add(new TextBlock { Text = "Exclude peptides:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_matching);
        panel.Children.Add(_notMatching);
        panel.Children.Add(buttons);
        Content = panel;
    }

    private void OkDialog()
    {
        string name = _name.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            ShowFieldError(_name, "Name cannot be empty.");
            return;
        }
        if (_existing.Any(exclusion => !ReferenceEquals(_exclusion, exclusion) && Equals(name, exclusion.Name)))
        {
            ShowFieldError(_name, string.Format(CultureInfo.CurrentCulture, "The peptide exclusion '{0}' already exists.", name));
            return;
        }
        string regex = _regex.Text?.Trim() ?? string.Empty;
        if (regex.Length == 0)
        {
            ShowFieldError(_regex, "Exclusion must contain a valid regular expression.");
            return;
        }
        try
        {
            _ = new Regex(regex);
        }
        catch (ArgumentException)
        {
            ShowFieldError(_regex, string.Format(CultureInfo.CurrentCulture, "The text '{0}' is not a valid regular expression.", regex));
            return;
        }
        Close(new PeptideExcludeRegex(name, regex, _notMatching.IsChecked == true, _modifiedSequence.IsChecked == true));
    }

    private void ShowFieldError(TextBox textBox, string error)
    {
        textBox.Focus();
        _ = MessageDialog.ShowAsync(this, error, MainWindow.AppName);
    }
}

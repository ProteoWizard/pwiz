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
using Pwiz.Gui.Dialogs;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// As Skyline's ImportResultsNameDlg: the replicate names of the files chosen share a prefix, a suffix or both,
/// and the user removes some or all of it, or none, seeing the names that result. Closes with the renaming to
/// apply to each name, or null when cancelled.
/// </summary>
internal sealed class ImportResultsNameDlg : Window
{
    private readonly string _prefixInitial;
    private readonly string _suffixInitial;
    private readonly string[] _resultNames;
    private readonly RadioButton _remove = new() { Content = "Remove", GroupName = "RemoveFix", IsChecked = true };
    private readonly RadioButton _dontRemove = new() { Content = "Do not remove", GroupName = "RemoveFix" };
    private readonly TextBox _prefix = new() { MinWidth = 260 };
    private readonly TextBox _suffix = new() { MinWidth = 260 };
    private readonly ListBox _replicateNames = new() { Height = 160, MinWidth = 320 };

    public ImportResultsNameDlg(string prefix, string suffix, string[] resultNames)
    {
        _prefixInitial = prefix;
        _suffixInitial = suffix;
        _resultNames = resultNames;
        Title = "Import Results";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        string explanation = prefix.Length == 0
            ? "The files you have chosen have a common suffix. Would you like to remove some or all of this suffix to shorten the names used in Skyline?"
            : suffix.Length == 0
                ? "The files you have chosen have a common prefix. Would you like to remove some or all of this prefix to shorten the names used in Skyline?"
                : "The files you have chosen have a common prefix and suffix. Would you like to remove some or all of the prefix or suffix to shorten the names used in Skyline?";
        _prefix.Text = prefix;
        _suffix.Text = suffix;
        _prefix.TextChanged += (_, _) => UpdateReplicateNames();
        _suffix.TextChanged += (_, _) => UpdateReplicateNames();
        _remove.IsCheckedChanged += (_, _) => UpdateIsRemove();

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6, MaxWidth = 460 };
        panel.Children.Add(new TextBlock { Text = explanation, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        panel.Children.Add(_dontRemove);
        panel.Children.Add(_remove);
        if (prefix.Length > 0)
            panel.Children.Add(Labeled("Common prefix:", _prefix));
        if (suffix.Length > 0)
            panel.Children.Add(Labeled("Common suffix:", _suffix));
        panel.Children.Add(new TextBlock { Text = "Replicate names:" });
        panel.Children.Add(_replicateNames);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
        UpdateReplicateNames();
    }

    private static Control Labeled(string label, Control control)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(24, 0, 0, 0) };
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(control);
        return row;
    }

    /// <summary>Whether the user chose to remove any of what the names share.</summary>
    public bool IsRemove => _remove.IsChecked == true;

    private string Prefix => IsRemove ? _prefix.Text ?? string.Empty : string.Empty;

    private string Suffix => IsRemove ? _suffix.Text ?? string.Empty : string.Empty;

    // As ImportResultsNameDlg.ApplyNameChange
    private string ApplyNameChange(string name, string prefix, string suffix)
    {
        if (prefix.Length > 0 && name.StartsWith(prefix, StringComparison.Ordinal))
            name = name.Substring(prefix.Length);
        if (suffix.Length > 0 && name.EndsWith(suffix, StringComparison.Ordinal))
            name = name.Substring(0, name.Length - suffix.Length);
        return name;
    }

    private void UpdateIsRemove()
    {
        _prefix.IsEnabled = _suffix.IsEnabled = IsRemove;
        UpdateReplicateNames();
    }

    private void UpdateReplicateNames()
    {
        string prefix = Prefix, suffix = Suffix;
        _replicateNames.ItemsSource = _resultNames.Select(name => ApplyNameChange(name, prefix, suffix)).ToList();
    }

    private void OkDialog()
    {
        string prefix = Prefix, suffix = Suffix;
        string? error = prefix.Length > 0 && !_prefixInitial.StartsWith(prefix, StringComparison.Ordinal)
            ? "The text '" + prefix + "' is not a prefix of the files chosen."
            : suffix.Length > 0 && !_suffixInitial.EndsWith(suffix, StringComparison.Ordinal)
                ? "The text '" + suffix + "' is not a suffix of the files chosen."
                : null;
        if (error != null)
        {
            _ = MessageDialog.ShowAsync(this, error, Title ?? string.Empty);
            return;
        }
        Close(new Func<string, string>(name => ApplyNameChange(name, prefix, suffix)));
    }
}

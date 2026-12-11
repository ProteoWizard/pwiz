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
using Pwiz.Gui.Dialogs;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Rename Replicate, as Skyline's RenameResultDlg: a new name for a replicate, which no other replicate may
/// have. Closes with the name, or null when cancelled.
/// </summary>
internal sealed class RenameResultDlg : Window
{
    private readonly IReadOnlyCollection<string> _existingNames;
    private readonly TextBox _name = new() { MinWidth = 240 };

    public RenameResultDlg(string name, IEnumerable<string> existingNames)
    {
        _existingNames = existingNames.ToList();
        Title = "Rename Replicate";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _name.Text = name;
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var field = new StackPanel { Spacing = 3 };
        field.Children.Add(new TextBlock { Text = "Name:" });
        field.Children.Add(_name);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(field);
        Content = panel;
        Opened += (_, _) =>
        {
            _name.Focus();
            _name.SelectAll();
        };
    }

    /// <summary>As RenameResultDlg.OkDialog.</summary>
    private void OkDialog()
    {
        string name = _name.Text ?? string.Empty;
        if (_existingNames.Contains(name))
        {
            _ = MessageDialog.ShowAsync(this, string.Join(Environment.NewLine,
                string.Format(CultureInfo.CurrentCulture, "The name '{0}' is already in use.", name),
                "Please use a different name."), Title ?? string.Empty);
            return;
        }
        Close(name);
    }
}

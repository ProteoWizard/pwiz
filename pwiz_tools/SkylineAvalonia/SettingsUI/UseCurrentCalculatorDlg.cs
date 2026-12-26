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
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model.Irt;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// What <see cref="UseCurrentCalculatorDlg"/> closes with: the name for a standard of the calculator's own peptides, or
/// null to calibrate a new standard.
/// </summary>
internal sealed record NewIrtStandardChoice(string? CurrentPeptidesName);

/// <summary>
/// Add New iRT Standard, as Skyline's UseCurrentCalculatorDlg: whether to make the standard of the standard peptides in
/// the calculator, or to calibrate another. Closes with a <see cref="NewIrtStandardChoice"/>, or null when cancelled.
/// </summary>
internal sealed class UseCurrentCalculatorDlg : Window
{
    private readonly HashSet<string> _existing;
    private readonly RadioButton _useCurrent = new() { Content = "Use current calculator iRT standard peptides", GroupName = "standard", IsChecked = true };
    private readonly RadioButton _calibrate = new() { Content = "Calibrate new iRT standard", GroupName = "standard" };
    private readonly TextBox _name = new() { Width = 240 };

    public UseCurrentCalculatorDlg(IEnumerable<IrtStandard> existing)
    {
        _existing = existing.Select(standard => standard.Name).ToHashSet();
        Title = "Add New iRT Standard";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _useCurrent.IsCheckedChanged += (_, _) => _name.IsEnabled = _useCurrent.IsChecked == true;
        var name = new StackPanel { Spacing = 4, Margin = new Thickness(20, 0, 0, 0) };
        name.Children.Add(new TextBlock { Text = "Standard name:" });
        name.Children.Add(_name);
        var fields = new StackPanel { Spacing = 6 };
        fields.Children.Add(_useCurrent);
        fields.Children.Add(name);
        fields.Children.Add(_calibrate);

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
    }

    private void OkDialog()
    {
        if (_calibrate.IsChecked == true)
        {
            Close(new NewIrtStandardChoice(null));
            return;
        }
        string name = (_name.Text ?? string.Empty).Trim();
        string? error = null;
        if (name.Length == 0)
            error = "Standard name cannot be empty.";
        else if (_existing.Contains(name))
            error = string.Format(CultureInfo.CurrentCulture, "The iRT standard {0} already exists.", name);
        if (error != null)
        {
            _ = MessageDialog.ShowAsync(this, error, MainWindow.AppName);
            _name.Focus();
            return;
        }
        Close(new NewIrtStandardChoice(name));
    }
}

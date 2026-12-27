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
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Add iRT Database, as Skyline's AddIrtCalculatorDlg: an iRT calculator of the user's settings, or a database file,
/// whose iRT values another calculator adds. Closes with the calculator, or null when cancelled.
/// </summary>
internal sealed class AddIrtCalculatorDlg : Window
{
    private readonly RadioButton _radioSettings = new() { Content = "A named iRT calculator:", GroupName = "source", IsChecked = true };
    private readonly ComboBox _calculators = new() { MinWidth = 300, Margin = new Thickness(20, 0, 0, 0) };
    private readonly RadioButton _radioFile = new() { Content = "An iRT database file:", GroupName = "source" };
    private readonly TextBox _filePath = new() { MinWidth = 300, IsEnabled = false };
    private readonly Button _browse = new() { Content = "Browse...", IsEnabled = false };

    public AddIrtCalculatorDlg(IEnumerable<RCalcIrt> calculators)
    {
        Title = "Add iRT Database";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _calculators.ItemsSource = calculators.ToList();
        _radioFile.IsCheckedChanged += (_, _) => SourceChanged();
        _browse.Click += async (_, _) => await BrowseFile();

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Import peptide retention times from:" });
        fields.Children.Add(_radioSettings);
        fields.Children.Add(new TextBlock { Text = "Calculator name:", Margin = new Thickness(20, 0, 0, 0) });
        fields.Children.Add(_calculators);
        fields.Children.Add(_radioFile);
        fields.Children.Add(new TextBlock { Text = "File path:", Margin = new Thickness(20, 0, 0, 0) });
        var file = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(20, 0, 0, 0) };
        file.Children.Add(_filePath);
        file.Children.Add(_browse);
        fields.Children.Add(file);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += async (_, _) => await OkDialog();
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

    public FileDialogs FileDialogs { get; set; } = new();

    private bool IsFileSource => _radioFile.IsChecked == true;

    private void SourceChanged()
    {
        _calculators.IsEnabled = !IsFileSource;
        _filePath.IsEnabled = _browse.IsEnabled = IsFileSource;
        if (IsFileSource)
            _calculators.SelectedIndex = -1;
        else
            _filePath.Text = string.Empty;
    }

    private async Task BrowseFile()
    {
        var path = await FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Title = "Open iRT Database",
            DefaultExt = IrtDb.EXT,
            Filter = TextUtil.FileDialogFiltersAll(IrtDb.FILTER_IRTDB),
        });
        if (path != null)
            _filePath.Text = path;
    }

    /// <summary>As AddIrtCalculatorDlg.OkDialog: a file must be an existing iRT database.</summary>
    private async Task OkDialog()
    {
        if (!IsFileSource)
        {
            if (_calculators.SelectedItem is RCalcIrt calculator)
                Close(calculator);
            else
                await MessageDlg.Show(this, "Please choose the iRT calculator you would like to add.");
            return;
        }
        string path = _filePath.Text ?? string.Empty;
        string? message = null;
        if (string.IsNullOrEmpty(path))
            message = "Please specify a path to an existing iRT database.";
        else if (!path.EndsWith(IrtDb.EXT))
            message = string.Format(CultureInfo.CurrentCulture, "The file {0} is not an iRT database.", path);
        else if (!File.Exists(path))
            message = TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture, "The file {0} does not exist.", path),
                "Please specify a path to an existing iRT database.");
        if (message != null)
        {
            await MessageDlg.Show(this, message);
            _filePath.Focus();
            return;
        }
        Close(new RCalcIrt(Path.GetFileName(path), path));
    }
}

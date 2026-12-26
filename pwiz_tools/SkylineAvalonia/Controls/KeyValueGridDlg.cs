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
using pwiz.Skyline.Model;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// A search engine's additional settings by name, as Skyline's KeyValueGridDlg: text, or a list for a setting with
/// valid values. OK gives the settings their values, once each is valid for its setting.
/// </summary>
internal sealed class KeyValueGridDlg : Window
{
    private readonly List<(AbstractDdaSearchEngine.Setting Setting, Func<string> GetText)> _rows = new();

    public KeyValueGridDlg(string title, IEnumerable<AbstractDdaSearchEngine.Setting> settings)
    {
        Title = title;
        Width = 460;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(12) };
        foreach (var setting in settings)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = setting.Name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 8, 2) };
            string value = setting.ValueToString(CultureInfo.CurrentCulture);
            var validValues = setting.Value is bool ? new[] { bool.TrueString, bool.FalseString } : setting.ValidValues?.ToArray();
            Control editor;
            if (validValues != null)
            {
                var comboBox = new ComboBox { ItemsSource = validValues, SelectedItem = value, HorizontalAlignment = HorizontalAlignment.Stretch };
                _rows.Add((setting, () => comboBox.SelectedItem as string ?? value));
                editor = comboBox;
            }
            else
            {
                var textBox = new TextBox { Text = value };
                _rows.Add((setting, () => textBox.Text ?? string.Empty));
                editor = textBox;
            }
            Grid.SetRow(label, row);
            Grid.SetRow(editor, row);
            Grid.SetColumn(editor, 1);
            grid.Children.Add(label);
            grid.Children.Add(editor);
        }

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(new ScrollViewer { Content = grid });
        Content = panel;
    }

    private void OkDialog()
    {
        var values = new List<object>();
        foreach (var (setting, getText) in _rows)
        {
            try
            {
                values.Add(setting.Validate(getText()));
            }
            catch (ArgumentException x)
            {
                _ = MessageDlg.Show(this, x.Message);
                return;
            }
        }
        for (int i = 0; i < _rows.Count; i++)
            _rows[i].Setting.Value = values[i];
        Close();
    }
}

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
using System.Xml.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Common.Collections;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Settings > Share, as Skyline's ShareListDlg: the items of a list checked are saved to a file, which
/// <see cref="Import"/> adds to the list of another user.
/// </summary>
internal sealed class ShareListDlg<TList, TItem> : Window
    where TList : SerializableSettingsList<TItem>
    where TItem : IKeyContainer<string>, IXmlSerializable
{
    private readonly TList _list;
    private readonly FileDialogs _fileDialogs;
    private readonly List<CheckBox> _items;
    private readonly Button _ok = new() { Content = "OK", IsDefault = true, IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch };

    public ShareListDlg(TList list, FileDialogs fileDialogs)
    {
        _list = list;
        _fileDialogs = fileDialogs;
        Title = "Save Settings";
        Width = 400;
        Height = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _items = list.Skip(list.ExcludeDefaults).Select(item => new CheckBox { Content = new TextBlock { Text = item.GetKey() }, Tag = item.GetKey() }).ToList();
        foreach (var item in _items)
            item.IsCheckedChanged += (_, _) => _ok.IsEnabled = ChosenNames.Any();
        var selectAll = new CheckBox { Content = "Select / deselect _all" };
        selectAll.IsCheckedChanged += (_, _) => _items.ForEach(item => item.IsChecked = selectAll.IsChecked);
        _ok.Click += (_, _) => _ = OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel { Spacing = 4, Width = 90, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);

        var label = new TextBlock { Text = "Select the settings you want to save to a file.", Margin = new Thickness(0, 0, 0, 4) };
        var items = new ListBox { Name = "CheckedListBox", ItemsSource = _items };
        var left = new DockPanel();
        DockPanel.SetDock(label, PanelDock.Top);
        DockPanel.SetDock(selectAll, PanelDock.Bottom);
        left.Children.Add(label);
        left.Children.Add(selectAll);
        left.Children.Add(items);
        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(left);
        Content = panel;
    }

    private IEnumerable<string> ChosenNames => _items.Where(item => item.IsChecked == true).Select(item => (string) item.Tag!);

    private static string SettingsFilter => TextUtil.FileDialogFilterAll("Skyline Settings", SrmSettingsList.EXT_SETTINGS);

    private async Task OkDialog()
    {
        string? path = await _fileDialogs.ShowSaveFileDialog(this, new FileDialogOptions { DefaultExt = SrmSettingsList.EXT_SETTINGS, Filter = SettingsFilter });
        if (path == null)
            return;
        try
        {
            _list.ExportFile(path, ChosenNames);
        }
        catch (Exception exception)
        {
            await MessageDlg.Show(this, TextUtil.LineSeparate(pwiz.Skyline.Properties.Resources.ShareListDlg_OkDialog_An_error_occurred, exception.Message));
        }
        Close();
    }

    /// <summary>
    /// Adds the items of the file the user chooses to <paramref name="list"/>, a list the settings hold, asking whether to
    /// replace those of the same names.
    /// </summary>
    public static async Task Import(Window owner, TList list, FileDialogs fileDialogs)
    {
        string? path = await fileDialogs.ShowOpenFileDialog(owner, new FileDialogOptions { Filter = SettingsFilter });
        if (path == null)
            return;
        try
        {
            IList<string> existingNames = Array.Empty<string>();
            var imported = list.ImportFile(path, existing => existingNames = existing);
            if (existingNames.Count > 0)
            {
                string message = existingNames.Count == 1
                    ? string.Format(CultureInfo.CurrentCulture, "The name '{0}' already exists. Do you want to replace it?", existingNames[0])
                    : TextUtil.LineSeparate(new[] { "The following names already exist:", string.Empty }.Concat(existingNames)
                        .Concat(new[] { string.Empty, "Do you want to replace them?" }));
                switch (await MultiButtonMsgDlg.ShowYesNoCancel(owner, message))
                {
                    case MessageResult.Yes:
                        imported = list.ImportFile(path, _ => Array.Empty<string>());
                        break;
                    case MessageResult.No:
                        break;
                    default:
                        return;
                }
            }
            Settings.Default.SetSettingsList(imported);
        }
        catch (Exception exception)
        {
            await MessageDlg.Show(owner, TextUtil.LineSeparate(exception.Message, exception.InnerException?.Message ?? string.Empty));
        }
    }
}

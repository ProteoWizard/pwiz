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

using Avalonia.Controls;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.FileUI;
using pwiz.SkylineAvalonia.SettingsUI;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.Menus;

/// <summary>
/// The saved settings of the Settings menu, as SkylineWindow has them: the default settings and those the user has saved,
/// each of which changes the document to it, and Save Current, Edit List, Share and Import.
/// </summary>
internal sealed class SettingsMenu
{
    private readonly MainWindow _mainWindow;
    private readonly Separator _separator = new();
    private readonly MenuItem _saveCurrent = new() { Header = "_Save Current..." };
    private readonly MenuItem _editList = new() { Header = "_Edit List..." };
    private readonly MenuItem _share = new() { Header = "S_hare..." };
    private readonly MenuItem _import = new() { Header = "_Import..." };

    public SettingsMenu(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        _saveCurrent.Click += (_, _) => _ = SaveSettings();
        _editList.Click += (_, _) => _ = EditSettingsList();
        _share.Click += (_, _) => _ = new ShareListDlg<SrmSettingsList, SrmSettings>(Settings.Default.SrmSettingsList, _mainWindow.FileDialogs).ShowDialog(_mainWindow);
        _import.Click += (_, _) => _ = ShareListDlg<SrmSettingsList, SrmSettings>.Import(_mainWindow, Settings.Default.SrmSettingsList, _mainWindow.FileDialogs);
    }

    /// <summary>Puts the saved settings at the top of <paramref name="settingsMenu"/>, to be listed each time it opens.</summary>
    public void AddTo(MenuItem settingsMenu)
    {
        settingsMenu.Items.Add(_separator);
        foreach (var item in new Control[] { _saveCurrent, _editList, _share, _import, new Separator() })
            settingsMenu.Items.Add(item);
        UpdateMenu(settingsMenu);
        settingsMenu.SubmenuOpened += (_, args) =>
        {
            if (ReferenceEquals(args.Source, settingsMenu))
                UpdateMenu(settingsMenu);
        };
    }

    // As SkylineWindow.settingsMenu_DropDownOpening
    private void UpdateMenu(MenuItem settingsMenu)
    {
        var list = Settings.Default.SrmSettingsList;
        var current = _mainWindow.Document?.Settings;
        // No point in saving the settings, if a saved instance is selected.
        _saveCurrent.IsEnabled = current?.Name == SrmSettingsList.DefaultName;
        // Only edit or share, if more than default settings.
        _editList.IsEnabled = _share.IsEnabled = list.Count > 1;

        while (!ReferenceEquals(settingsMenu.Items[0], _separator))
            settingsMenu.Items.RemoveAt(0);
        int index = 0;
        foreach (var settings in list.GetChoices())
        {
            var item = new MenuItem
            {
                Header = settings.Name.Replace(@"_", @"__"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = Equals(settings, current),
            };
            item.Click += (_, _) => _ = SelectSettings(settings);
            settingsMenu.Items.Insert(index++, item);
        }
    }

    // As SkylineWindow.SelectSettingsHandler
    private async Task SelectSettings(SrmSettings settings)
    {
        if (_mainWindow.Document is not { } document)
            return;
        // If the current settings are not in a saved set, then ask to save
        // before overwriting them.
        if (document.Settings.Name == SrmSettingsList.DefaultName)
        {
            switch (await MultiButtonMsgDlg.ShowYesNoCancel(_mainWindow, "Do you want to save your current settings before switching?"))
            {
                case MessageResult.Yes:
                    if (!await SaveSettings())
                        return;
                    break;
                case MessageResult.No:
                    break;
                default:
                    return;
            }
        }
        var settingsNew = SrmSettingsList.ClearLibraries(settings);
        Settings.Default.SrmSettingsList = Settings.Default.SrmSettingsList.StoreCurrent(ref settingsNew);
        _mainWindow.DocumentWindow.ModifyDocument("Change settings", doc => doc.ChangeSettings(settingsNew), AuditLogEntry.SettingsLogFunction);
        settingsNew.UpdateLists(_mainWindow.DocumentFilePath);
        if (_mainWindow.Document is { } changed && !ReferenceEquals(changed, AuditLogEntry.ResetInitialEntry(changed, _mainWindow.ModeUI)))
        {
            _mainWindow.DocumentWindow.ModifyDocument("Reset default settings",
                doc => AuditLogEntry.ResetInitialEntry(doc, _mainWindow.ModeUI), AuditLogEntry.SkipChange);
        }
    }

    // As SkylineWindow.SaveSettings
    private async Task<bool> SaveSettings()
    {
        string? name = await new SaveSettingsDlg().ShowDialog<string?>(_mainWindow);
        if (name == null)
            return false;
        _mainWindow.DocumentWindow.ModifyDocument("Name settings",
            doc => doc.ChangeSettings((SrmSettings) doc.Settings.ChangeName(name)), AuditLogEntry.SkipChange);
        if (_mainWindow.Document is { } document)
            Settings.Default.SrmSettingsList = Settings.Default.SrmSettingsList.ChangeAdd(document.Settings.MakeSavable(name));
        return true;
    }

    private async Task EditSettingsList()
    {
        var list = Settings.Default.SrmSettingsList;
        var listNew = await new EditListDlg<SrmSettingsList, SrmSettings>(list).ShowDialog<IReadOnlyList<SrmSettings>?>(_mainWindow);
        if (listNew != null && _mainWindow.Document is { } document)
            Settings.Default.SrmSettingsList = list.ChangeSaved(listNew, document.Settings);
    }
}

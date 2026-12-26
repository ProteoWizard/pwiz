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
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Menus;
using pwiz.SkylineAvalonia.Tools;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.ToolsUI;

/// <summary>
/// Tools > External Tools, as Skyline's ConfigureToolsDlg: the tools on the Tools menu, with the command, arguments and
/// input report of each, to add, remove and reorder. The tools change when OK or Apply saves them, and installing one
/// saves them first.
/// </summary>
internal sealed class ConfigureToolsDlg : Window
{
    private const int TEXT_WIDTH = 330;

    private readonly MainWindow _mainWindow;
    private readonly ToolsMenu _toolsMenu;
    private readonly ListBox _list = new() { Name = "listTools", Width = TEXT_WIDTH + 60, Height = 130 };
    private readonly TextBox _title = new() { Name = "textTitle", Width = TEXT_WIDTH };
    private readonly TextBlock _commandLabel = new() { Text = "Command:" };
    private readonly TextBox _command = new() { Name = "textCommand", Width = TEXT_WIDTH };
    private readonly TextBlock _argumentsLabel = new() { Text = "Arguments:" };
    private readonly TextBox _arguments = new() { Name = "textArguments", Width = TEXT_WIDTH };
    private readonly TextBox _initialDirectory = new() { Name = "textInitialDirectory", Width = TEXT_WIDTH };
    private readonly ComboBox _report = new() { Name = "comboReport", Width = TEXT_WIDTH };
    private readonly CheckBox _outputImmediateWindow = new() { Content = "Output to Immediate Window" };
    private readonly Button _findCommand = new() { Content = "..." };
    private readonly Button _argumentsMacros = new() { Content = ">" };
    private readonly Button _findInitialDirectory = new() { Content = "..." };
    private readonly Button _initialDirectoryMacros = new() { Content = ">" };
    private readonly Button _remove = new() { Content = "_Remove" };
    private readonly Button _moveUp = new() { Content = "Move _Up" };
    private readonly Button _moveDown = new() { Content = "M_ove Down" };
    private readonly Button _apply = new() { Content = "App_ly" };
    private readonly List<ToolDescription> _removed = new();
    private List<ToolDescription> _tools = new();
    // The tool whose fields are shown
    private int _shown = -1;
    private bool _updating;

    public ConfigureToolsDlg(MainWindow mainWindow, ToolsMenu toolsMenu)
    {
        _mainWindow = mainWindow;
        _toolsMenu = toolsMenu;
        Title = "External Tools";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _report.ItemsSource = new[] { string.Empty }.Concat(Settings.Default.PersistedViews
            .GetViewSpecList(PersistedViews.ExternalToolsGroup.Id).ViewSpecLayouts.Select(view => view.Name)).ToList();
        _list.SelectionChanged += (_, _) => ToolSelected();
        _title.TextChanged += (_, _) => ChangeTool(tool => tool.Title, (tool, text) =>
        {
            tool.Title = text;
            // Translations of the tool's original title would hide the new one
            tool.TitleTranslations = null;
            ShowTools(_shown);
        }, _title.Text);
        _command.TextChanged += (_, _) =>
        {
            ChangeTool(tool => tool.Command, (tool, text) => tool.Command = text, _command.Text);
            UpdateEnabled();
        };
        _arguments.TextChanged += (_, _) => ChangeTool(tool => tool.Arguments, (tool, text) => tool.Arguments = text, _arguments.Text);
        _initialDirectory.TextChanged += (_, _) =>
            ChangeTool(tool => tool.InitialDirectory, (tool, text) => tool.InitialDirectory = text, _initialDirectory.Text);
        _report.SelectionChanged += (_, _) =>
            ChangeTool(tool => tool.ReportTitle, (tool, text) => tool.ReportTitle = text, _report.SelectedItem as string);
        _outputImmediateWindow.IsCheckedChanged += (_, _) => ChangeTool(tool => tool.OutputToImmediateWindow.ToString(),
            (tool, text) => tool.OutputToImmediateWindow = bool.Parse(text), (_outputImmediateWindow.IsChecked == true).ToString());
        _findCommand.Click += (_, _) => FindCommand();
        _findInitialDirectory.Click += (_, _) => FindInitialDirectory();
        _argumentsMacros.Click += (_, _) => ShowMacros(_argumentsMacros, ToolMacros.LIST_ARGUMENTS, macro => _arguments.Text += macro);
        _initialDirectoryMacros.Click += (_, _) =>
            ShowMacros(_initialDirectoryMacros, ToolMacros.LIST_INITIAL_DIRECTORY, macro => _initialDirectory.Text = macro);

        var fields = new StackPanel { Spacing = 3 };
        fields.Children.Add(new TextBlock { Text = "Menu contents:" });
        fields.Children.Add(_list);
        AddField(fields, new TextBlock { Text = "Title:" }, _title);
        AddField(fields, _commandLabel, _command, _findCommand);
        AddField(fields, _argumentsLabel, _arguments, _argumentsMacros);
        AddField(fields, new TextBlock { Text = "Initial directory:" }, _initialDirectory, _findInitialDirectory, _initialDirectoryMacros);
        AddField(fields, new TextBlock { Text = "Input Report:" }, _report);
        _outputImmediateWindow.Margin = new Thickness(0, 6, 0, 0);
        fields.Children.Add(_outputImmediateWindow);

        var ok = new Button { Content = "OK", IsDefault = true };
        ok.Click += async (_, _) =>
        {
            if (await SaveToolsAsync())
                Close(true);
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => CancelDialog();
        _apply.Click += async (_, _) => await SaveToolsAsync();
        var custom = new MenuItem { Header = "Custom..." };
        custom.Click += async (_, _) =>
        {
            if (await CheckToolAsync(_shown))
                AddTool();
        };
        var fromFile = new MenuItem { Header = "From File..." };
        fromFile.Click += (_, _) => Install(_toolsMenu.InstallToolFromFile);
        var fromWeb = new MenuItem { Header = "From Web..." };
        fromWeb.Click += (_, _) => Install(_toolsMenu.ShowToolStore);
        var add = new Button { Content = "Add...", Flyout = new MenuFlyout { Items = { custom, fromFile, fromWeb } } };
        _remove.Click += (_, _) => RemoveTool();
        _moveUp.Click += (_, _) => MoveTool(-1);
        _moveDown.Click += (_, _) => MoveTool(1);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        foreach (var button in new[] { ok, cancel, _apply, add, _remove, _moveUp, _moveDown })
        {
            button.MinWidth = 90;
            buttons.Children.Add(button);
        }

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
        LoadTools(false);
    }

    private static void AddField(StackPanel fields, TextBlock label, Control control, params Button[] buttons)
    {
        label.Margin = new Thickness(0, 6, 0, 0);
        fields.Children.Add(label);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        row.Children.Add(control);
        row.Children.AddRange(buttons);
        fields.Children.Add(row);
    }

    private ToolDescription? ShownTool => _shown >= 0 && _shown < _tools.Count ? _tools[_shown] : null;

    private bool Unsaved
    {
        get => _apply.IsEnabled;
        set => _apply.IsEnabled = value;
    }

    private void LoadTools(bool selectLast)
    {
        _removed.Clear();
        _tools = Settings.Default.ToolList.Select(tool => new ToolDescription(tool)).ToList();
        Unsaved = false;
        ShowTools(_tools.Count == 0 ? -1 : selectLast ? _tools.Count - 1 : 0);
    }

    /// <summary>Lists the tools, and shows the fields of the one at an index, or none for -1.</summary>
    private void ShowTools(int index)
    {
        bool updating = _updating;
        _updating = true;
        try
        {
            _list.ItemsSource = _tools.Select(tool => tool.Title).ToList();
            _list.SelectedIndex = index;
            if (updating || index == _shown && Equals(_title.Text, ShownTool?.Title))
                return;
            _shown = index;
            var tool = ShownTool ?? ToolDescription.EMPTY;
            _title.Text = tool.Title;
            _command.Text = tool.Command;
            _arguments.Text = tool.Arguments;
            _initialDirectory.Text = tool.InitialDirectory;
            _outputImmediateWindow.IsChecked = tool.OutputToImmediateWindow;
            _report.SelectedItem = _report.Items.Contains(tool.ReportTitle) ? tool.ReportTitle : string.Empty;
        }
        finally
        {
            _updating = updating;
        }
        UpdateEnabled();
    }

    // Leaves the tool shown only when nothing is wrong with it
    private async void ToolSelected()
    {
        int selected = _list.SelectedIndex;
        if (_updating || selected == -1 || selected == _shown)
            return;
        if (!await CheckToolAsync(_shown))
            selected = _shown;
        ShowTools(selected);
    }

    private void ChangeTool(Func<ToolDescription, string?> getText, Action<ToolDescription, string> setText, string? text)
    {
        if (_updating || ShownTool is not { } tool || Equals(getText(tool) ?? string.Empty, text ?? string.Empty))
            return;
        setText(tool, text ?? string.Empty);
        Unsaved = true;
    }

    // What applies only to a program is disabled for a web page, and everything for a tool the user may not change
    private void UpdateEnabled()
    {
        bool editable = ShownTool is { IsReadOnly: false };
        bool isWebPage = ToolDescription.IsWebPageCommand(_command.Text ?? string.Empty);
        foreach (var control in new Control[] { _title, _command, _arguments, _argumentsMacros, _report, _remove })
            control.IsEnabled = editable;
        foreach (var control in new Control[] { _initialDirectory, _findCommand, _findInitialDirectory, _initialDirectoryMacros, _outputImmediateWindow })
            control.IsEnabled = editable && !isWebPage;
        _commandLabel.Text = isWebPage ? "URL:" : "Command:";
        _argumentsLabel.Text = isWebPage ? "Query params:" : "Arguments:";
        _moveUp.IsEnabled = _shown > 0;
        _moveDown.IsEnabled = _shown >= 0 && _shown < _tools.Count - 1;
    }

    private void AddTool()
    {
        string title = ToolInstaller.GetUniqueFormat(SkylineResources.ConfigureToolsDlg_GetTitle__New_Tool_0__,
            value => _tools.All(tool => !Equals(tool.Title, value)));
        _tools.Add(new ToolDescription(title, string.Empty, string.Empty));
        Unsaved = true;
        ShowTools(_tools.Count - 1);
        _title.Focus();
    }

    private void RemoveTool()
    {
        if (ShownTool is not { } tool)
            return;
        _removed.Add(tool);
        _tools.RemoveAt(_shown);
        Unsaved = true;
        int next = Math.Min(_shown, _tools.Count - 1);
        _shown = -1;
        ShowTools(next);
    }

    private void MoveTool(int step)
    {
        int index = _shown + step;
        if (ShownTool == null || index < 0 || index >= _tools.Count)
            return;
        (_tools[_shown], _tools[index]) = (_tools[index], _tools[_shown]);
        _shown = index;
        Unsaved = true;
        ShowTools(index);
        UpdateEnabled();
    }

    /// <summary>As ConfigureToolsDlg.CheckPassTool: says what is wrong with a tool and goes to the field, or returns true.</summary>
    private async Task<bool> CheckToolAsync(int index)
    {
        if (index < 0 || index >= _tools.Count)
            return true;
        var tool = _tools[index];
        if (string.IsNullOrEmpty(tool.Title))
            return await ShowErrorAsync(_title, SkylineResources.ConfigureToolsDlg_CheckPassTool_You_must_enter_a_valid_title_for_the_tool);
        if (_tools.Count(other => Equals(other.Title, tool.Title)) > 1)
            return await ShowErrorAsync(_title, "Tool titles must be unique, please enter a unique title for this tool.");
        if (string.IsNullOrEmpty(tool.Command))
        {
            return await ShowErrorAsync(_command, string.Format(CultureInfo.CurrentCulture,
                SkylineResources.ConfigureToolsDlg_CheckPassTool_The_command_cannot_be_blank__please_enter_a_valid_command_for__0_, tool.Title));
        }
        if (tool.IsWebPage)
        {
            return Uri.TryCreate(tool.Command, UriKind.Absolute, out _) || await ShowErrorAsync(_command, "Please specify a valid URL.");
        }
        if (ToolMacros.GetProgramPathContainer(tool.Command) == null && !await CheckCommandAsync(tool))
            return false;
        if (tool.Arguments.Contains(ToolMacros.INPUT_REPORT_TEMP_PATH) && string.IsNullOrEmpty(tool.ReportTitle))
        {
            return await ShowErrorAsync(_report, TextUtil.LineSeparate(
                "You have provided " + ToolMacros.INPUT_REPORT_TEMP_PATH + " as an argument but have not selected a report.",
                "Please select a report or remove " + ToolMacros.INPUT_REPORT_TEMP_PATH + " from arguments."));
        }
        return true;
    }

    private async Task<bool> CheckCommandAsync(ToolDescription tool)
    {
        if (!ToolDescription.CheckExtension(tool.Command))
        {
            return await ShowErrorAsync(_command, string.Format(CultureInfo.CurrentCulture, TextUtil.LineSeparate(
                    SkylineResources.ConfigureToolsDlg_CheckPassTool_The_command_for__0__must_be_of_a_supported_type,
                    SkylineResources.ConfigureToolsDlg_CheckPassTool_Supported_Types___1_,
                    SkylineResources.ConfigureToolsDlg_CheckPassTool_if_you_would_like_the_command_to_launch_a_link__make_sure_to_include_http____or_https___),
                tool.Title, string.Join(@"; ", ToolDescription.EXTENSIONS.Select(extension => @"*" + extension))));
        }
        string command = tool.Command;
        if (command.Contains(ToolMacros.TOOL_DIR))
        {
            if (string.IsNullOrEmpty(tool.ToolDirPath))
            {
                return await ShowErrorAsync(_command,
                    SkylineResources.ConfigureToolsDlg_CheckPassToolInternal__ToolDir__is_not_a_valid_macro_for_a_tool_that_was_not_installed_and_therefore_does_not_have_a_Tool_Directory_);
            }
            command = command.Replace(ToolMacros.TOOL_DIR, tool.ToolDirPath);
        }
        if (File.Exists(command) || !await MultiButtonMsgDlg.ShowYesNo(this, string.Format(CultureInfo.CurrentCulture, TextUtil.LineSeparate(
                SkylineResources.ConfigureToolsDlg_CheckPassTool__The_command_for__0__may_not_exist_in_that_location__Would_you_like_to_edit_it__,
                "Note: if you would like the command to launch a link, make sure to include http:// or https://"), tool.Title)))
        {
            return true;
        }
        _command.Focus();
        return false;
    }

    private async Task<bool> ShowErrorAsync(Control control, string message)
    {
        await MessageDlg.Show(this, message);
        control.Focus();
        return false;
    }

    /// <summary>
    /// Saves the tools, unless something is wrong with the one shown, and deletes the folders of installed tools removed.
    /// </summary>
    private async Task<bool> SaveToolsAsync()
    {
        if (!await CheckToolAsync(_shown))
            return false;
        if (_removed.Count > 0)
        {
            var usedFolders = _tools.Select(tool => tool.ToolDirPath).Where(path => !string.IsNullOrEmpty(path)).ToHashSet();
            foreach (string path in _removed.Select(tool => tool.ToolDirPath).Distinct())
            {
                if (!string.IsNullOrEmpty(path) && !usedFolders.Contains(path) && Directory.Exists(path))
                    DirectoryEx.SafeDelete(path);
            }
            new ToolDotNetRuntimes().RemoveUnneeded(_tools);
            _removed.Clear();
        }
        Settings.Default.ToolList = ToolList.CopyTools(_tools);
        Unsaved = false;
        return true;
    }

    private async void CancelDialog()
    {
        if (Unsaved)
        {
            var answer = await MultiButtonMsgDlg.ShowYesNoCancel(this, SkylineResources.ConfigureToolsDlg_Cancel_Do_you_wish_to_Save_changes_);
            if (answer == Pwiz.Gui.Dialogs.MessageResult.Cancel || answer == Pwiz.Gui.Dialogs.MessageResult.Yes && !await SaveToolsAsync())
                return;
        }
        Close(null);
    }

    private async void Install(Func<Window, Task<bool>> install)
    {
        if (!await CheckToolAsync(_shown))
            return;
        if (Unsaved && (!await MultiButtonMsgDlg.ShowOkCancel(this,
                "You must save changes before installing tools. Would you like to save changes?", "Yes") || !await SaveToolsAsync()))
        {
            return;
        }
        if (await install(this))
        {
            _shown = -1;
            LoadTools(true);
        }
    }

    private async void FindCommand()
    {
        if (ToolMacros.GetProgramPathContainer(_command.Text ?? string.Empty) is { } program)
        {
            await new LocateFileDlg(program, _mainWindow.FileDialogs).ShowDialog<string?>(this);
            return;
        }
        string? path = await _mainWindow.FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter("All Executables", ToolDescription.EXTENSIONS)),
        });
        if (path != null)
            _command.Text = path;
    }

    private async void FindInitialDirectory()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            _initialDirectory.Text = path;
    }

    // The macros that apply to the tool shown
    private void ShowMacros(Button button, IEnumerable<Macro> macros, Action<string> choose)
    {
        bool isWebPage = ToolDescription.IsWebPageCommand(_command.Text ?? string.Empty);
        var menu = new MenuFlyout();
        foreach (var macro in macros)
        {
            if (macro.ShortText == ToolMacros.TOOL_DIR && string.IsNullOrEmpty(ShownTool?.ToolDirPath) ||
                macro.ShortText == ToolMacros.COLLECTED_ARGS && string.IsNullOrEmpty(ShownTool?.ArgsCollectorDllPath) ||
                isWebPage && !macro.IsWebApplicable)
            {
                continue;
            }
            var item = new MenuItem { Header = macro.PlainText };
            item.Click += (_, _) => choose(macro.ShortText);
            menu.Items.Add(item);
        }
        menu.ShowAt(button);
    }
}

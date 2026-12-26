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
using Avalonia.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Reports;
using pwiz.SkylineAvalonia.SettingsUI;
using pwiz.SkylineAvalonia.Tools;
using pwiz.SkylineAvalonia.ToolsUI;

namespace pwiz.SkylineAvalonia.Menus;

/// <summary>
/// The Tools menu, as Skyline's: the external tools installed, which include the AI Connector once it is installed, and
/// the forms that set tools up and show what they and commands do.
/// </summary>
internal sealed class ToolsMenu
{
    private readonly MainWindow _mainWindow;
    private readonly Func<LiveReportState?> _getState;
    private readonly Func<bool> _isShiftHeld;
    private readonly MenuItem _menu = new() { Header = "_Tools" };
    private readonly MenuItem _updates;
    // What tools write, which outlives the Immediate Window
    private readonly TextBoxStreamWriterHelper _toolOutput = new();

    /// <param name="mainWindow">The window whose document the tools use</param>
    /// <param name="getState">The document and selection, for the macros in the tools' arguments</param>
    /// <param name="isShiftHeld">Whether Shift is held, which shows the hidden tools</param>
    public ToolsMenu(MainWindow mainWindow, Func<LiveReportState?> getState, Func<bool> isShiftHeld)
    {
        _mainWindow = mainWindow;
        _getState = getState;
        _isShiftHeld = isShiftHeld;
        _updates = Item("_Updates...", () => new ToolUpdatesDlg(this, UpdatableTools).ShowDialog(_mainWindow));
        mainWindow.Closed += (_, _) => _toolOutput.DeleteTempFiles();
    }

    /// <summary>The menu, whose items are made again each time it opens.</summary>
    /// <param name="immediateWindowItem">The item that shows the Immediate Window</param>
    public MenuItem CreateMenu(MenuItem immediateWindowItem)
    {
        var items = new List<Control>
        {
            Item("Tool _Store...", () => _ = ShowToolStore(_mainWindow)),
            Item("_External Tools...", () => new ConfigureToolsDlg(_mainWindow, this).ShowDialog(_mainWindow)),
            Item("_Search Tools...", () => _ = EditSearchTools(_mainWindow, _mainWindow.FileDialogs)),
            new Separator(),
            immediateWindowItem,
            Item("_Running Jobs...", () => new RunningJobsDlg().ShowDialog(_mainWindow)),
            new Separator(),
            Item("_Options...", () => new ToolOptionsUI(_mainWindow).ShowDialog(_mainWindow)),
        };
        items.ForEach(item => _menu.Items.Add(item));
        _menu.SubmenuOpened += (_, e) =>
        {
            // Not for the submenus of tools within it
            if (ReferenceEquals(e.Source, _menu))
                FillMenu(items);
        };
        return _menu;
    }

    public ImmediateWindow CreateImmediateWindow()
    {
        return new ImmediateWindow(_mainWindow, _toolOutput, RunTool);
    }

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>As SkylineWindow.PopulateToolsMenu: the tools, in submenus where backslashes in their titles say so.</summary>
    private void FillMenu(IEnumerable<Control> items)
    {
        _menu.Items.Clear();
        foreach (var tool in Settings.Default.ToolList.Where(tool => _isShiftHeld() || !tool.Hidden))
        {
            string[] titles = tool.DisplayTitle.Split('\\');
            var parent = _menu;
            foreach (string title in titles.Take(titles.Length - 1))
            {
                var submenu = parent.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Header, title) && item.Items.Count > 0);
                if (submenu == null)
                {
                    submenu = new MenuItem { Header = title };
                    parent.Items.Add(submenu);
                }
                parent = submenu;
            }
            parent.Items.Add(Item(titles.Last(), () => RunTool(tool)));
        }
        if (_menu.Items.Count > 0)
            _menu.Items.Add(new Separator());
        if (UpdatableTools.Any())
            _menu.Items.Add(_updates);
        foreach (var item in items)
            _menu.Items.Add(item);
    }

    private static IEnumerable<ToolDescription> UpdatableTools => Settings.Default.ToolList.Where(tool => tool.UpdateAvailable);

    /// <summary>Asks the Tool Store, off the UI thread, which of the installed tools have updates, for the menu to offer them.</summary>
    public void CheckForUpdates()
    {
        var tools = Settings.Default.ToolList.ToArray();
        if (ToolStoreUtil.UpdatableTools(tools).Any())
        {
            Task.Factory.StartNew(() => ToolStoreUtil.CheckForUpdates(tools), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    /// <summary>As ToolInstallUI.InstallZipFromWeb: shows the tools of the Tool Store. False when none was installed.</summary>
    public async Task<bool> ShowToolStore(Window owner)
    {
        var client = ToolStoreUtil.ToolStoreClient;
        IList<ToolStoreItem>? tools = null;
        try
        {
            if (!await LongWaitDlg.PerformWork(owner, "Tool Store", "Contacting the server", _ => tools = client.GetToolStoreItems()))
                return false;
        }
        catch (Newtonsoft.Json.JsonException)
        {
            await MessageDlg.Show(owner, "The server returned an invalid response. It might be down for maintenance. Please check the Tool Store on the skyline.ms website.");
            return false;
        }
        catch (Exception e)
        {
            await MessageDlg.Show(owner, TextUtil.LineSeparate("Error connecting to the Tool Store.", e.Message));
            return false;
        }
        if (tools == null || tools.Count == 0)
        {
            await MessageDlg.Show(owner, "Unknown error connecting to the tool store");
            return false;
        }
        return await new ToolStoreDlg(this, client, tools).ShowDialog<bool>(owner);
    }

    /// <summary>Edits the list of the search programs Skyline runs.</summary>
    public static async Task EditSearchTools(Window parent, FileDialogs fileDialogs)
    {
        var dlg = new EditListDlg<SettingsListBase<SearchTool>, SearchTool>(Settings.Default.SearchToolList)
        {
            ItemEditor = (owner, tool, existing) =>
                new EditSearchToolDlg(tool, existing, fileDialogs).ShowDialog<SearchTool?>(owner),
        };
        if (await dlg.ShowDialog<IReadOnlyList<SearchTool>?>(parent) is { } tools)
            Settings.Default.SearchToolList = SearchToolList.CopyTools(tools);
    }

    private void RunTool(ToolDescription tool)
    {
        if (tool.OutputToImmediateWindow)
            _mainWindow.ShowImmediateWindow();
        // Off the UI thread: the tool may need a report exported, or a .NET runtime downloaded first
        var state = _getState();
        var launcher = new ToolLauncher(() => state, FindProgramPath, _toolOutput);
        var progressMonitor = new MainWindow.StatusBarProgressMonitor(_mainWindow);
        Task.Factory.StartNew(() => launcher.Run(tool, progressMonitor), CancellationToken.None, TaskCreationOptions.LongRunning,
            TaskScheduler.Default).ContinueWith(task =>
        {
            if (task.Exception == null)
            {
                _mainWindow.ShowStatus("Started " + tool.DisplayTitle);
                return;
            }
            _mainWindow.ShowStatus("Failed to start " + tool.DisplayTitle);
            _ = MessageDlg.Show(_mainWindow, task.Exception.GetBaseException().Message);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // Asks on the UI thread, while the thread starting the tool waits
    private string? FindProgramPath(ProgramPathContainer program)
    {
        return Dispatcher.UIThread.InvokeAsync(() =>
            new LocateFileDlg(program, _mainWindow.FileDialogs).ShowDialog<string?>(_mainWindow)).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Asks for the zip file of a tool and installs it. False when nothing was installed.
    /// </summary>
    public async Task<bool> InstallToolFromFile(Window owner)
    {
        string? path = await _mainWindow.FileDialogs.ShowOpenFileDialog(owner, new FileDialogOptions
        {
            Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter("Zip Files", ToolDescription.EXT_INSTALL)),
        });
        return path != null && await InstallTool(owner, path, Path.GetFileName(path));
    }

    /// <summary>Installs a tool from its zip file, saying what went wrong. False when nothing was installed.</summary>
    public async Task<bool> InstallTool(Window owner, string path, string name)
    {
        IList<string> messages;
        try
        {
            messages = InstallZip(path);
        }
        catch (Exception e)
        {
            await MessageDlg.Show(owner, TextUtil.LineSeparate("Failed to install " + name + ".", e.Message));
            return false;
        }
        _mainWindow.ShowStatus("Installed " + name);
        if (messages.Count > 0)
            await MessageDlg.Show(owner, TextUtil.LineSeparate(messages));
        return true;
    }

    /// <summary>
    /// Installs a tool from its zip file, then downloads the .NET runtime it needs. Gives what the installation says went wrong.
    /// </summary>
    public IList<string> InstallZip(string path)
    {
        var (tools, messages) = new ZipToolInstaller().Install(path);
        var progressMonitor = new MainWindow.StatusBarProgressMonitor(_mainWindow);
        _ = Task.Factory.StartNew(() => ZipToolInstaller.UpdateDotNetRuntimes(tools, progressMonitor), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default).ContinueWith(update =>
        {
            if (update.Exception != null)
            {
                _mainWindow.ShowStatus("The .NET runtime the tool needs could not be downloaded (" +
                    update.Exception.GetBaseException().Message + "). Skyline will try again when you run the tool.");
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return messages;
    }
}

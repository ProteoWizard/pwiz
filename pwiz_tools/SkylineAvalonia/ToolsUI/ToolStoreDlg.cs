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

using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Menus;

namespace pwiz.SkylineAvalonia.ToolsUI;

/// <summary>
/// Tools > Tool Store, as Skyline's ToolStoreDlg: the tools of the Tool Store on skyline.ms, with what each is, to install
/// or update. Tools whose tool.json says this Skyline cannot install them are left out, or struck out when shown.
/// </summary>
internal sealed class ToolStoreDlg : Window
{
    private readonly ToolsMenu _toolsMenu;
    private readonly IToolStoreClient _client;
    private readonly IList<ToolStoreItem> _tools;
    private readonly ListBox _list = new() { Name = "listBoxTools", Width = 220, Height = 400 };
    private readonly CheckBox _showIncompatible = new() { Name = "cbShowIncompatible", Content = "Show incompatible tools" };
    private readonly Image _icon = new() { Width = 96, Height = 96, Stretch = Stretch.Uniform };
    private readonly TextBlock _organization = Value();
    private readonly TextBlock _authors = Value();
    private readonly TextBlock _languages = Value();
    private readonly TextBlock _status = Value();
    private readonly Button _provider = new() { Name = "linkLabelProvider", Foreground = Brushes.Blue, Background = Brushes.Transparent, Padding = new Thickness(0) };
    private readonly TextBox _description = new()
    {
        Name = "textBoxDescription", IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Width = 460, Height = 220
    };
    private readonly Button _install = new() { Name = "buttonInstallUpdate", Content = "Install", MinWidth = 90 };
    private readonly Button _webPage = new() { Name = "buttonToolStore", Content = "Tool Store Page" };
    private bool _updating;

    public ToolStoreDlg(ToolsMenu toolsMenu, IToolStoreClient client, IList<ToolStoreItem> tools)
    {
        _toolsMenu = toolsMenu;
        _client = client;
        _tools = tools;
        Title = "Tool Store";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _list.ItemTemplate = new FuncDataTemplate<ToolStoreItem>((tool, _) => new TextBlock
        {
            Text = tool?.DisplayName,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextDecorations = tool is { IsCompatible: false } ? TextDecorations.Strikethrough : null,
        });
        _list.SelectionChanged += (_, _) =>
        {
            if (!_updating)
                ShowTool();
        };
        _showIncompatible.IsCheckedChanged += (_, _) => ShowTools();
        _provider.Click += (_, _) => HelpMenu.OpenLink(this, SelectedTool!.Provider);
        _install.Click += async (_, _) => await InstallSelected();
        _webPage.Click += (_, _) => HelpMenu.OpenLink(this, SelectedTool!.FilePath);
        var close = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
        close.Click += (_, _) => Close(false);

        var facts = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), Margin = new Thickness(12, 0, 0, 0) };
        AddFact(facts, "Organization:", _organization);
        AddFact(facts, "Authors:", _authors);
        AddFact(facts, "Languages:", _languages);
        AddFact(facts, "More Information:", _provider);
        AddFact(facts, "Status:", _status);
        var top = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 130 };
        top.Children.Add(_icon);
        top.Children.Add(facts);
        var details = new StackPanel { Spacing = 6, Margin = new Thickness(12, 0, 0, 0) };
        details.Children.Add(top);
        details.Children.Add(new TextBlock { Text = "Description:" });
        details.Children.Add(_description);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_webPage);
        buttons.Children.Add(_install);
        buttons.Children.Add(close);
        details.Children.Add(buttons);
        var left = new StackPanel { Spacing = 6 };
        left.Children.Add(_list);
        left.Children.Add(_showIncompatible);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12) };
        content.Children.Add(left);
        content.Children.Add(details);
        Content = content;

        ShowTools();
        ReadManifests();
    }

    private ToolStoreItem? SelectedTool => _list.SelectedItem as ToolStoreItem;

    private static TextBlock Value() => new() { MaxWidth = 250, TextWrapping = TextWrapping.Wrap };

    private static void AddFact(Grid grid, string label, Control value)
    {
        int row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var text = new TextBlock { Text = label, Margin = new Thickness(0, 2, 8, 2) };
        value.Margin = new Thickness(0, 2);
        Grid.SetRow(text, row);
        Grid.SetRow(value, row);
        Grid.SetColumn(value, 1);
        grid.Children.Add(text);
        grid.Children.Add(value);
    }

    /// <summary>Lists the tools to show, with the one selected still selected if it is among them.</summary>
    private void ShowTools()
    {
        var selected = SelectedTool;
        int index = _list.SelectedIndex;
        var visible = _tools.Where(tool => _showIncompatible.IsChecked == true || tool.IsCompatible).ToList();
        _updating = true;
        _list.ItemsSource = visible;
        int found = selected == null ? -1 : visible.IndexOf(selected);
        _list.SelectedIndex = found >= 0 ? found : Math.Min(Math.Max(0, index), visible.Count - 1);
        _updating = false;
        ShowTool();
    }

    private void ShowTool()
    {
        var tool = SelectedTool;
        _icon.Source = tool == null ? null : LoadIcon(tool);
        if (tool is { IconDownloading: true })
        {
            tool.IconLoadComplete = () => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(tool, SelectedTool))
                    _icon.Source = LoadIcon(tool);
            });
        }
        _organization.Text = tool?.Organization;
        _authors.Text = tool?.Authors;
        _languages.Text = tool?.Languages;
        _provider.Content = new TextBlock { Text = tool?.Provider, MaxWidth = 250, TextTrimming = TextTrimming.CharacterEllipsis };
        _provider.IsEnabled = !string.IsNullOrEmpty(tool?.Provider);
        _status.Text = tool == null ? null : GetStatus(tool);
        _description.Text = tool == null ? null : GetDescription(tool);
        _install.Content = tool is not { Installed: true } ? "Install" : tool.IsMostRecentVersion ? "Reinstall" : "Update";
        // Installing would fail, with the message the description already shows
        _install.IsEnabled = tool is { IsCompatible: true };
        _webPage.IsEnabled = tool?.FilePath != null;
    }

    private static Bitmap LoadIcon(ToolStoreItem tool)
    {
        if (tool.IconData != null)
        {
            try
            {
                return new Bitmap(new MemoryStream(tool.IconData));
            }
            catch (Exception e)
            {
                // Not an image
                Debug.WriteLine($@"Failed to read the icon of {tool.Name}: {e.Message}");
            }
        }
        using var stream = AssetLoader.Open(new Uri("avares://SkylineAvalonia/Resources/ExternalTool.bmp"));
        return new Bitmap(stream);
    }

    private static string GetStatus(ToolStoreItem tool)
    {
        if (tool.IsMostRecentVersion)
            return string.Format("Currently installed and fully updated (Version: {0}).", ToolStoreUtil.GetCurrentVersion(tool.Identifier));
        return tool.Installed
            ? string.Format("Version {0} currently installed. Version {1} is available.", ToolStoreUtil.GetCurrentVersion(tool.Identifier), tool.Version)
            : string.Format("Not currently installed. Version: {0} is available", tool.Version);
    }

    // As ToolStoreDlg.GetDescriptionText: the Tool Store's, or that of its tool.json with the versions of Skyline it needs
    private static string GetDescription(ToolStoreItem tool)
    {
        string description = tool.Description?.Trim() ?? string.Empty;
        if (description.Length > 1 && description.StartsWith('"') && description.EndsWith('"'))
            description = description.Substring(1, description.Length - 2);
        if (tool.Manifest is not { } manifest)
            return description;
        description = manifest.Description?.GetText(CultureInfo.CurrentUICulture) ?? description;
        var lines = new List<string>();
        if (tool.IncompatibilityMessage != null)
        {
            lines.Add(tool.IncompatibilityMessage);
        }
        else
        {
            if (manifest.MinSkylineVersion != null)
                lines.Add(string.Format("Requires {0} version {1} or later.", ProgramContext.Name, manifest.MinSkylineVersion));
            if (manifest.GetNextMenuItemVersion(ToolManifest.CurrentSkylineVersion, ToolManifestMenuItem.CurrentPlatform) is { } newerVersion)
            {
                lines.Add(string.Format("More of this tool's menu items are available in {0} version {1} and later.",
                    ProgramContext.Name, newerVersion));
            }
        }
        if (lines.Count == 0)
            return description;
        return TextUtil.LineSeparate(lines.Append(string.Empty).Append(description));
    }

    /// <summary>
    /// Reads each tool's tool.json off the UI thread, since only it has the tool's name in this language and says which
    /// versions of Skyline can install it. A failure to read one leaves what the Tool Store says.
    /// </summary>
    private void ReadManifests()
    {
        var unread = _tools.Where(tool => !tool.ManifestRequested).ToList();
        unread.ForEach(tool => tool.ManifestRequested = true);
        Task.Factory.StartNew(() =>
        {
            foreach (var tool in unread)
            {
                ToolManifest? manifest = null;
                try
                {
                    manifest = _client.GetToolManifest(tool);
                }
                catch (Exception e)
                {
                    Debug.WriteLine($@"Failed to read the manifest of {tool.Name}: {e.Message}");
                }
                Dispatcher.UIThread.Post(() =>
                {
                    tool.Manifest = manifest;
                    tool.ManifestRead = true;
                    if (manifest != null)
                        ShowTools();
                });
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private async Task InstallSelected()
    {
        if (SelectedTool is not { } tool)
            return;
        // Deleted when disposed, since it is never committed
        using var fileSaver = new FileSaver(Path.Combine(ToolDescriptionHelpers.GetToolsDirectory(), tool.Name + ToolDescription.EXT_INSTALL));
        var download = new ProgressWaitBroker(progressMonitor => _client.GetToolZipFile(progressMonitor,
            new ProgressStatus(string.Format("Downloading {0}", tool.DisplayName)), tool.Identifier, fileSaver, tool.DownloadUrl));
        try
        {
            if (!await LongWaitDlg.PerformWork(this, Title!, string.Empty, download.PerformWork))
                return;
        }
        catch (Exception e)
        {
            if (e is not OperationCanceledException)
                await MessageDlg.Show(this, e.Message);
            return;
        }
        if (await _toolsMenu.InstallTool(this, fileSaver.SafeName, tool.DisplayName))
            Close(true);
    }
}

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
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using pwiz.Common.SystemUtil;
using pwiz.PanoramaClient;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// The Skyline documents on Panorama servers, as Skyline's PanoramaFilePicker: the folders on the left, the documents of
/// the folder selected on the right. Closes with true.
/// </summary>
internal sealed class PanoramaFilePicker : Window
{
    private const string COLUMN_WIDTHS = "*,80,70,140";
    private static readonly string RECENT_VERSIONS = "Most recent";
    private static readonly string ALL_VERSIONS = "All";

    private readonly TextTree _folders = new() { Name = "treeView" };
    private readonly ListBox _files = new() { Name = "listView" };
    private readonly ComboBox _versions = new() { Name = "versionOptions", ItemsSource = new[] { RECENT_VERSIONS, ALL_VERSIONS }, SelectedIndex = 0 };
    private readonly StackPanel _versionPanel = new() { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false };
    private readonly TextBlock _message = new() { Name = "noFiles", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 30, 0, 0) };
    private readonly TextBlock _url = new() { Name = "urlLink", Margin = new Thickness(0, 6, 0, 6) };
    private PanoramaSkylineFiles? _skylineFiles;

    public PanoramaFilePicker(IEnumerable<KeyValuePair<PanoramaServer, IReadOnlyList<PanoramaFolder>>> serverFolders)
    {
        Title = "Open From Panorama";
        Width = 820;
        Height = 500;
        MinWidth = 500;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _folders.Roots = serverFolders.Select(server => ServerNode(server.Key, server.Key.URI.ToString(), server.Value)).ToList();
        _folders.SelectedNodeChanged += async (_, _) => await LoadFiles();
        _versions.SelectionChanged += (_, _) => ShowFiles();
        _files.ItemTemplate = new FuncDataTemplate<FileItem>((item, _) =>
        {
            if (item == null)
                return new TextBlock();
            var row = Row(item.File.Name, item.SizeText, item.File.Versions, item.File.Created.ToString(CultureInfo.CurrentCulture));
            ToolTip.SetTip(row, item.File.Description);
            return row;
        });
        _files.DoubleTapped += async (_, _) => await OkDialog();

        _versionPanel.Children.Add(new TextBlock { Text = "Versions:", VerticalAlignment = VerticalAlignment.Center });
        _versionPanel.Children.Add(_versions);
        var open = new Button { Content = "_Open", IsDefault = true, MinWidth = 80 };
        open.Click += async (_, _) => await OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(open);
        buttons.Children.Add(cancel);
        var bottom = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(_versionPanel);

        var header = Row("Name", "Size", "Versions", "Created");
        header.Margin = new Thickness(12, 0, 12, 4);
        var files = new DockPanel();
        DockPanel.SetDock(header, PanelDock.Top);
        files.Children.Add(header);
        files.Children.Add(new Panel { Children = { _files, _message } });
        var label = new TextBlock { Text = "Remote folders:", Margin = new Thickness(0, 0, 0, 4) };
        var folders = new DockPanel();
        DockPanel.SetDock(label, PanelDock.Top);
        folders.Children.Add(label);
        folders.Children.Add(_folders);
        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,6,3*") };
        var splitter = new GridSplitter();
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(files, 2);
        split.Children.Add(folders);
        split.Children.Add(splitter);
        split.Children.Add(files);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        DockPanel.SetDock(_url, PanelDock.Bottom);
        panel.Children.Add(bottom);
        panel.Children.Add(_url);
        panel.Children.Add(split);
        Content = panel;
    }

    public PanoramaFolder? SelectedFolder => _folders.SelectedNode?.Tag as PanoramaFolder;

    public PanoramaSkylineFile? SelectedFile => (_files.SelectedItem as FileItem)?.File;

    /// <summary>The node of a server, with nodes of its folders beneath it.</summary>
    public static TextTreeNode ServerNode(PanoramaServer server, string text, IReadOnlyList<PanoramaFolder> folders)
    {
        var node = new TextTreeNode(text, server);
        AddFolders(node, folders);
        return node;
    }

    private static void AddFolders(TextTreeNode parent, IReadOnlyList<PanoramaFolder> folders)
    {
        foreach (var folder in folders)
            AddFolders(new TextTreeNode(folder.Name, folder, parent), folder.Children);
    }

    private static Grid Row(params string[] texts)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(COLUMN_WIDTHS) };
        for (int i = 0; i < texts.Length; i++)
        {
            var text = new TextBlock { Text = texts[i], TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
            Grid.SetColumn(text, i);
            row.Children.Add(text);
        }
        return row;
    }

    private async Task LoadFiles()
    {
        var folder = SelectedFolder;
        _skylineFiles = null;
        _url.Text = folder != null ? folder.Server.GetUri(folder.Path) : _folders.SelectedNode?.Text;
        ShowFiles();
        if (folder is not { IsTargetedMs: true })
            return;
        _message.Text = "Loading...";
        try
        {
            var files = await Task.Factory.StartNew(() => PanoramaSkylineFiles.Load(folder.Server, folder.Path), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            // The user may have gone on to another folder
            if (!ReferenceEquals(folder, SelectedFolder))
                return;
            _skylineFiles = files;
            ShowFiles();
        }
        catch (Exception x)
        {
            if (!ReferenceEquals(folder, SelectedFolder) || !IsVisible)
                return;
            _message.Text = string.Empty;
            await MessageDlg.Show(this, x.Message);
        }
    }

    private void ShowFiles()
    {
        var items = _skylineFiles?.GetFiles(Equals(_versions.SelectedItem, RECENT_VERSIONS)).Select(file => new FileItem(file)).ToList() ?? new List<FileItem>();
        _files.ItemsSource = items;
        _versionPanel.IsVisible = _skylineFiles?.HasVersions == true;
        _message.Text = items.Count == 0 && SelectedFolder != null ? "There are no Skyline files in this folder" : string.Empty;
    }

    private async Task OkDialog()
    {
        if (SelectedFile == null)
            await MessageDlg.Show(this, "You must select a file first!");
        else
            Close(true);
    }

    private sealed record FileItem(PanoramaSkylineFile File)
    {
        public string SizeText
        {
            get
            {
                if (File.Size <= 0)
                    return string.Empty;
                var formatter = new FileSizeFormatProvider();
                return formatter.Format(@"fs1", File.Size, formatter);
            }
        }

        public override string ToString() => File.Name;
    }
}

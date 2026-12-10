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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.CommonMsData;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// The file dialog Import Results asks for its files in, as Skyline's OpenDataSourceDialog: it lists the
/// folders and the mass spectrometry data sources of the folder shown, a data source being a file or a folder,
/// as a Waters .raw or an Agilent .d, that a reader opens. "Look in" names the folder; several sources are
/// chosen by selecting them in the list. A folder name or a path typed in "Source name" and opened becomes
/// the folder shown, unless it is a data source, which is chosen. Closes with the sources chosen, or null when
/// cancelled.
/// </summary>
internal sealed class OpenDataSourceDialog : Window
{
    public const string TITLE_IMPORT_RESULTS_FILES = "Import Results Files";

    private readonly TextBox _lookIn = new() { MinWidth = 420, MaxWidth = 480, IsReadOnly = true };
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple, Height = 300, MinWidth = 520 };
    private readonly TextBox _sourceName = new() { MinWidth = 420, MaxWidth = 480 };
    private readonly ComboBox _sourceType = new() { MinWidth = 420 };
    private readonly List<SourceEntry> _entries = new();
    private string _folder;

    // A row of the list: a folder to look in, or a data source to choose
    private sealed record SourceEntry(string Name, string Path, bool IsFolder);

    public OpenDataSourceDialog(string? initialFolder)
    {
        Title = TITLE_IMPORT_RESULTS_FILES;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _folder = initialFolder != null && Directory.Exists(initialFolder) ? initialFolder : Environment.CurrentDirectory;

        // As the WinForms dialog's first file type, which matches every format the readers open
        _sourceType.Items.Add("Any spectra format");
        _sourceType.SelectedIndex = 0;

        var up = new Button { Content = "Up" };
        up.Click += (_, _) => GoUp();
        _list.SelectionChanged += (_, _) => ShowSelectedNames();
        _list.DoubleTapped += (_, _) => Accept();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Back)
                GoUp();
        };

        var accept = new Button { Content = "Open", IsDefault = true, MinWidth = 80 };
        accept.Click += (_, _) => Accept();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);

        var lookIn = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        lookIn.Children.Add(new TextBlock { Text = "Look in:", VerticalAlignment = VerticalAlignment.Center });
        lookIn.Children.Add(_lookIn);
        lookIn.Children.Add(up);

        var fields = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), Margin = new Thickness(0, 8, 0, 0) };
        AddField(fields, 0, "Source name:", _sourceName);
        AddField(fields, 1, "Sources of type:", _sourceType);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Margin = new Thickness(0, 12, 0, 0),
        };
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        panel.Children.Add(lookIn);
        panel.Children.Add(_list);
        panel.Children.Add(fields);
        panel.Children.Add(buttons);
        Content = panel;

        ShowFolder(_folder);
        Opened += (_, _) => _sourceName.Focus();
    }

    /// <summary>The folder the list shows.</summary>
    public string CurrentFolder => _folder;

    private static void AddField(Grid grid, int row, string label, Control control)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 8, 2) };
        Grid.SetRow(text, row);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        control.Margin = new Thickness(0, 2);
        grid.Children.Add(text);
        grid.Children.Add(control);
    }

    private void ShowFolder(string folder)
    {
        _folder = folder;
        _lookIn.Text = folder;
        _entries.Clear();
        _entries.AddRange(ListFolder(folder));
        _list.ItemsSource = null;
        _list.ItemsSource = _entries.Select(entry => entry.Name).ToList();
        _sourceName.Text = string.Empty;
    }

    // The folders to look in, then the data sources, each by name, as the WinForms dialog lists them
    private static IEnumerable<SourceEntry> ListFolder(string folder)
    {
        var folders = new List<SourceEntry>();
        var sources = new List<SourceEntry>();
        DirectoryInfo directory = new DirectoryInfo(folder);
        try
        {
            foreach (var subdirectory in directory.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (DataSourceUtil.IsFolderType(DataSourceUtil.GetSourceType(subdirectory)))
                    folders.Add(new SourceEntry(subdirectory.Name, subdirectory.FullName, true));
                else
                    sources.Add(new SourceEntry(subdirectory.Name, subdirectory.FullName, false));
            }
            foreach (var file in directory.EnumerateFiles().OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (DataSourceUtil.IsDataSource(file))
                    sources.Add(new SourceEntry(file.Name, file.FullName, false));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be read shows nothing, as one with nothing to open
        }
        return folders.Concat(sources.OrderBy(source => source.Name, StringComparer.CurrentCultureIgnoreCase));
    }

    private IReadOnlyList<SourceEntry> SelectedEntries =>
        (_list.SelectedItems?.Cast<string>() ?? Enumerable.Empty<string>())
        .Select(name => _entries.First(entry => entry.Name == name)).ToList();

    // As the WinForms dialog: the name of the one item selected, or the quoted names of the sources among several
    private void ShowSelectedNames()
    {
        var selected = SelectedEntries;
        if (selected.Count == 1)
            _sourceName.Text = selected[0].Name;
        else if (selected.Count > 1)
            _sourceName.Text = string.Join(@" ", selected.Where(entry => !entry.IsFolder).Select(entry => @"""" + entry.Name + @""""));
    }

    private void GoUp()
    {
        var parent = Path.GetDirectoryName(_folder);
        if (parent != null)
            ShowFolder(parent);
    }

    private void Accept()
    {
        var selected = SelectedEntries;
        var sources = selected.Where(entry => !entry.IsFolder).ToList();
        if (sources.Count > 0)
        {
            Close(sources.Select(source => (MsDataFileUri)new MsDataFilePath(source.Path)).ToArray());
            return;
        }
        if (selected.Count > 0)
        {
            ShowFolder(selected[0].Path);
            return;
        }
        string name = (_sourceName.Text ?? string.Empty).Trim();
        if (name.Length == 0)
            return;
        string path;
        try
        {
            path = Path.GetFullPath(name, _folder);
        }
        catch (Exception e)
        {
            _ = MessageDialog.ShowAsync(this, name + Environment.NewLine + e.Message, Title ?? string.Empty);
            return;
        }
        if (DataSourceUtil.IsDataSource(path))
        {
            Close(new MsDataFileUri[] { new MsDataFilePath(path) });
            return;
        }
        if (Directory.Exists(path))
        {
            ShowFolder(path);
            return;
        }
        _ = MessageDialog.ShowAsync(this, name + Environment.NewLine + "File not found." + Environment.NewLine +
                                          "Check the file name and try again.", Title ?? string.Empty);
    }
}

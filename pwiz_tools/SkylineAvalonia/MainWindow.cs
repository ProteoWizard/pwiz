/*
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

using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Xml.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Dock.Avalonia.Controls;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Core;
using pwiz.Skyline.Model;
using DockOrientation = Dock.Model.Core.Orientation;
using Orientation = Avalonia.Layout.Orientation;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// Skyline's main window, as far as this proof of concept goes: the Targets tree of the open
/// document docked at the left, a summary of the document in the middle, and the properties of
/// the selected target at the right. Each can be dragged elsewhere or out into its own window.
/// </summary>
internal sealed class MainWindow : Window
{
    private const string AppName = "Skyline";

    private readonly TreeView _tree = new();
    private readonly StackPanel _summary = new() { Margin = new Thickness(12), Spacing = 4 };
    private readonly Grid _properties = new() { Margin = new Thickness(8), ColumnDefinitions = new ColumnDefinitions("Auto,*") };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 2) };
    private readonly TextBlock _counts = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 2) };
    private readonly Document _summaryDocument;

    public MainWindow(string? startupPath)
    {
        Title = AppName;
        Width = 1400;
        Height = 900;
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://SkylineAvalonia/Resources/Skyline_Release.ico")));

        _tree.ItemTemplate = new FuncTreeDataTemplate<TargetNode>(CreateNodeView, node => node.Children);
        _tree.SelectionChanged += (_, _) => ShowProperties(_tree.SelectedItem as TargetNode);

        var factory = new Factory();
        var targets = new Tool { Id = "Targets", Title = "Targets", Content = _tree, CanClose = false };
        var properties = new Tool { Id = "Properties", Title = "Properties", Content = new ScrollViewer { Content = _properties }, CanClose = false };
        _summaryDocument = new Document { Id = "Summary", Title = "Document", Content = new ScrollViewer { Content = _summary }, CanClose = false };
        var documents = new DocumentDock
        {
            Id = "Documents",
            IsCollapsable = false,
            CanCreateDocument = false,
            VisibleDockables = factory.CreateList<IDockable>(_summaryDocument),
            ActiveDockable = _summaryDocument,
        };
        var left = new ToolDock
        {
            Id = "Left",
            Alignment = Alignment.Left,
            Proportion = 0.3,
            VisibleDockables = factory.CreateList<IDockable>(targets),
            ActiveDockable = targets,
        };
        var right = new ToolDock
        {
            Id = "Right",
            Alignment = Alignment.Right,
            Proportion = 0.22,
            VisibleDockables = factory.CreateList<IDockable>(properties),
            ActiveDockable = properties,
        };
        var layout = new ProportionalDock
        {
            Orientation = DockOrientation.Horizontal,
            VisibleDockables = factory.CreateList<IDockable>(left, new ProportionalDockSplitter(), documents, new ProportionalDockSplitter(), right),
        };
        var rootDock = factory.CreateRootDock();
        rootDock.VisibleDockables = factory.CreateList<IDockable>(layout);
        rootDock.DefaultDockable = layout;
        rootDock.ActiveDockable = layout;
        factory.InitLayout(rootDock);
        var dockControl = new DockControl { Factory = factory, Layout = rootDock, InitializeFactory = true, InitializeLayout = true };

        var statusBar = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(240, 240, 240)) };
        DockPanel.SetDock(_counts, PanelDock.Right);
        statusBar.Children.Add(_counts);
        statusBar.Children.Add(_status);

        var root = new DockPanel();
        var menu = CreateMenu();
        DockPanel.SetDock(menu, PanelDock.Top);
        DockPanel.SetDock(statusBar, PanelDock.Bottom);
        root.Children.Add(menu);
        root.Children.Add(statusBar);
        root.Children.Add(dockControl);
        Content = root;

        ShowSummary(null, null);
        _status.Text = "Ready";
        if (startupPath != null)
            Opened += async (_, _) => await OpenAsync(startupPath);
    }

    private Menu CreateMenu()
    {
        var open = new MenuItem { Header = "_Open...", InputGesture = new KeyGesture(Key.O, KeyModifiers.Control) };
        open.Click += async (_, _) => await OpenWithDialogAsync();
        HotKeyManager.SetHotKey(open, new KeyGesture(Key.O, KeyModifiers.Control));
        var exit = new MenuItem { Header = "E_xit" };
        exit.Click += (_, _) => Close();
        var file = new MenuItem { Header = "_File" };
        file.Items.Add(open);
        file.Items.Add(new Separator());
        file.Items.Add(exit);

        var expandAll = new MenuItem { Header = "_Expand All" };
        expandAll.Click += (_, _) => SetExpanded(true);
        var collapseAll = new MenuItem { Header = "_Collapse All" };
        collapseAll.Click += (_, _) => SetExpanded(false);
        var view = new MenuItem { Header = "_View" };
        view.Items.Add(expandAll);
        view.Items.Add(collapseAll);

        var menu = new Menu();
        menu.Items.Add(file);
        // The rest of Skyline's menu bar, for the look of it.
        foreach (var header in new[] { "_Edit", "_Refine" })
            menu.Items.Add(new MenuItem { Header = header, IsEnabled = false });
        menu.Items.Add(view);
        foreach (var header in new[] { "_Settings", "_Tools", "_Help" })
            menu.Items.Add(new MenuItem { Header = header, IsEnabled = false });
        return menu;
    }

    private static Control CreateNodeView(TargetNode node, INameScope _)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (node.Icon != null)
            panel.Children.Add(new Image { Source = node.Icon, Width = 16, Height = 16 });
        panel.Children.Add(new TextBlock { Text = node.Text, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private void SetExpanded(bool expanded)
    {
        foreach (var item in _tree.GetRealizedContainers().OfType<TreeViewItem>())
        {
            if (expanded)
                _tree.ExpandSubTree(item);
            else
                item.IsExpanded = false;
        }
    }

    private async Task OpenWithDialogAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Skyline Documents") { Patterns = new[] { "*.sky" } } },
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            await OpenAsync(path);
    }

    private async Task OpenAsync(string path)
    {
        _status.Text = "Opening " + Path.GetFileName(path) + "...";
        var stopwatch = Stopwatch.StartNew();
        SrmDocument document;
        IReadOnlyList<TargetNode> nodes;
        try
        {
            (document, nodes) = await Task.Run(() =>
            {
                var doc = LoadDocument(path);
                return (doc, TargetNode.ForDocument(doc));
            });
        }
        catch (Exception e)
        {
            _status.Text = "Failed to open " + Path.GetFileName(path) + ": " + e.Message;
            return;
        }

        Title = AppName + " - " + Path.GetFileName(path);
        _tree.ItemsSource = nodes;
        ShowSummary(document, path);
        ShowProperties(null);
        _counts.Text = string.Format(CultureInfo.CurrentCulture, "{0:N0} prot   {1:N0} pep   {2:N0} prec   {3:N0} tran",
                                     document.MoleculeGroupCount, document.MoleculeCount,
                                     document.MoleculeTransitionGroupCount, document.MoleculeTransitionCount);
        _status.Text = string.Format(CultureInfo.CurrentCulture, "Opened {0} in {1:N1} s", Path.GetFileName(path), stopwatch.Elapsed.TotalSeconds);
    }

    /// <summary>As Skyline's command line reads a document: the XML serializer of SrmDocument.</summary>
    private static SrmDocument LoadDocument(string path)
    {
        using var stream = File.OpenRead(path);
        // An XmlReader, so the document knows its own location (BaseUri).
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { IgnoreWhitespace = true }, path);
        return (SrmDocument)new XmlSerializer(typeof(SrmDocument)).Deserialize(reader)!;
    }

    private void ShowSummary(SrmDocument? document, string? path)
    {
        _summary.Children.Clear();
        if (document == null || path == null)
        {
            _summary.Children.Add(new TextBlock { Text = "Open a Skyline document with File > Open.", Foreground = Brushes.Gray });
            return;
        }
        _summaryDocument.Title = Path.GetFileName(path);
        AddHeading(Path.GetFileName(path));
        AddLine("Location", Path.GetDirectoryName(path) ?? string.Empty);
        AddLine("Format version", document.FormatVersion.ToString());

        var settings = document.Settings;
        AddHeading("Targets");
        AddLine(document.Molecules.Any(m => !m.IsProteomic) ? "Molecule lists" : "Proteins", document.MoleculeGroupCount.ToString("N0", CultureInfo.CurrentCulture));
        AddLine("Peptides / molecules", document.MoleculeCount.ToString("N0", CultureInfo.CurrentCulture));
        AddLine("Precursors", document.MoleculeTransitionGroupCount.ToString("N0", CultureInfo.CurrentCulture));
        AddLine("Transitions", document.MoleculeTransitionCount.ToString("N0", CultureInfo.CurrentCulture));

        AddHeading("Settings");
        AddLine("Enzyme", settings.PeptideSettings.Enzyme.Name);
        AddLine("Background proteome", settings.PeptideSettings.BackgroundProteome.IsNone ? "None" : settings.PeptideSettings.BackgroundProteome.Name);
        var libraries = settings.PeptideSettings.Libraries.LibrarySpecs.Where(l => l != null).Select(l => l.Name).ToList();
        AddLine("Libraries", libraries.Count == 0 ? "None" : string.Join(", ", libraries));
        AddLine("Precursor charges", string.Join(", ", settings.TransitionSettings.Filter.PeptidePrecursorCharges.Select(c => c.ToString())));
        AddLine("Ion types", string.Join(", ", settings.TransitionSettings.Filter.PeptideIonTypes.Select(t => t.ToString())));

        AddHeading("Results");
        var replicates = settings.MeasuredResults?.Chromatograms.Select(c => c.Name).ToList() ?? new List<string>();
        AddLine("Replicates", replicates.Count == 0 ? "None" : replicates.Count.ToString(CultureInfo.CurrentCulture));
        foreach (var name in replicates.Take(50))
            AddLine(string.Empty, name);
        if (replicates.Count > 50)
            AddLine(string.Empty, "...");
    }

    private void AddHeading(string text)
    {
        _summary.Children.Add(new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 14, Margin = new Thickness(0, 10, 0, 2) });
    }

    private void AddLine(string name, string value)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(new TextBlock { Text = name, Width = 160, Foreground = Brushes.DimGray });
        line.Children.Add(new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap, MaxWidth = 700 });
        _summary.Children.Add(line);
    }

    private void ShowProperties(TargetNode? node)
    {
        _properties.Children.Clear();
        _properties.RowDefinitions.Clear();
        if (node == null)
            return;
        int row = 0;
        foreach (var (name, value) in node.Properties())
        {
            _properties.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = name, Foreground = Brushes.DimGray, Margin = new Thickness(0, 2, 12, 2) };
            var text = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2) };
            Grid.SetRow(label, row);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            _properties.Children.Add(label);
            _properties.Children.Add(text);
            ++row;
        }
    }
}

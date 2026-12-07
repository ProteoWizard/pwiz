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
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Pwiz.Graph;
using ScottPlot.TickGenerators;

namespace Pwiz.SeeMS.Controls;

/// <summary>One plot area of a <see cref="GraphControl"/>: the items overlaid in it, drawn in its plot view.</summary>
internal sealed class GraphPane
{
    private int _loadGeneration;

    public GraphPane(GraphKind kind)
    {
        Kind = kind;
    }

    public GraphKind Kind { get; }
    public List<GraphItem> Items { get; } = new();
    public List<PlotData> Data { get; } = new();

    /// <summary>Set while the items are being read, or when reading them failed.</summary>
    public string? Status { get; set; }

    /// <summary>The plot view the pane is drawn in, which keeps its zoom.</summary>
    public PlotView View { get; } = new() { FitYToVisibleCurves = true, ShowImageCommands = false };

    public GraphItem? FirstItem => Items.Count > 0 ? Items[0] : null;

    public int NextLoadGeneration() => ++_loadGeneration;
    public bool IsCurrentLoad(int generation) => generation == _loadGeneration;
}

internal sealed class GraphPointEventArgs : EventArgs
{
    public GraphPointEventArgs(GraphPane pane, PlotData data, int index)
    {
        Pane = pane;
        Data = data;
        Index = index;
    }

    public GraphPane Pane { get; }
    public PlotData Data { get; }
    public int Index { get; }
}

/// <summary>
/// Draws spectra and chromatograms in one or more stacked panes, each a plot view shared with
/// Avalonia Skyline. Drag zooms the X axis, Ctrl+drag pans, the wheel zooms about the pointer, a
/// middle click undoes a zoom and a double-click shows everything; the left and right arrow keys ask
/// for the previous or next item.
/// </summary>
internal sealed class GraphControl : Grid
{
    // How near a click must be to a point, in pixels, to click it
    private const double CLICK_TOLERANCE = 5;
    private static readonly Color[] OVERLAY_COLORS = { Colors.Blue, Colors.Red, Colors.Green, Colors.DarkOrange, Colors.Purple, Colors.Teal, Colors.Brown, Colors.Magenta };
    private static readonly string[] PNG_PATTERNS = { "*.png" };

    private readonly AppSettings _settings;
    private readonly ProcessingManager _processing;
    private bool _tiled;

    public GraphControl(AppSettings settings, ProcessingManager processing)
    {
        _settings = settings;
        _processing = processing;
        Focusable = true;
        Background = Brushes.White;
    }

    public List<GraphPane> Panes { get; } = new();

    /// <summary>The pane last clicked, which the arrow keys move through.</summary>
    public GraphPane? ActivePane { get; private set; }

    /// <summary>Zooming one pane zooms the other panes of the same kind.</summary>
    public bool SynchronizeZoom { get; set; } = true;

    /// <summary>Panes side by side instead of one above the other.</summary>
    public bool Tiled
    {
        get => _tiled;
        set
        {
            _tiled = value;
            LayoutPanes();
        }
    }

    /// <summary>A click (not a drag) near a point.</summary>
    public event EventHandler<GraphPointEventArgs>? PointClicked;

    /// <summary>An arrow key: -1 for the previous item in the active pane, +1 for the next.</summary>
    public event Action<GraphPane, int>? NavigateRequested;

    /// <summary>A click made another pane the active one.</summary>
    public event EventHandler? ActivePaneChanged;

    /// <summary>A pane's items were read (or failed to be).</summary>
    public event Action<GraphPane>? PaneLoaded;

    /// <summary>Lets the owner add its own commands to the context menu of a pane.</summary>
    public Action<GraphPane?, ContextMenu>? ExtendContextMenu { get; set; }

    public string Title => string.Join(", ", Panes.Select(p => p.FirstItem?.Title).Where(t => t != null));

    /// <summary>Replaces the items of <paramref name="pane"/>, keeping its zoom, and reads them.</summary>
    public void SetItems(GraphPane pane, IEnumerable<GraphItem> items)
    {
        pane.Items.Clear();
        pane.Items.AddRange(items);
        Load(pane);
    }

    public GraphPane AddPane(GraphKind kind, IEnumerable<GraphItem> items)
    {
        var pane = new GraphPane(kind);
        var view = pane.View;
        view.Pressed += (_, _) =>
        {
            Focus();
            SetActivePane(pane);
        };
        view.XRangeChanged += (_, e) => SynchronizeZoomFrom(pane, e);
        view.Clicked += (_, e) => RaisePointClicked(pane, e);
        view.ExtendContextMenu = menu => FillContextMenu(pane, menu);
        Panes.Add(pane);
        Children.Add(view);
        LayoutPanes();
        ActivePane ??= pane;
        SetItems(pane, items);
        return pane;
    }

    public void RemovePane(GraphPane pane)
    {
        Panes.Remove(pane);
        Children.Remove(pane.View);
        if (ActivePane == pane)
            ActivePane = Panes.FirstOrDefault();
        LayoutPanes();
    }

    /// <summary>Reads every pane again, as after a change to the processing.</summary>
    public void ReloadAll()
    {
        foreach (var pane in Panes)
            Load(pane);
    }

    /// <summary>Draws every pane again, as after a change to the settings for labels.</summary>
    public void Redraw()
    {
        foreach (var pane in Panes)
            Draw(pane);
    }

    private void SetActivePane(GraphPane pane)
    {
        if (ActivePane == pane)
            return;
        ActivePane = pane;
        ActivePaneChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Load(GraphPane pane)
    {
        int generation = pane.NextLoadGeneration();
        pane.Status = "Loading...";
        Draw(pane);
        var items = pane.Items.ToList();
        Task.Run(() =>
        {
            try
            {
                var data = items.Select(item => item.Load(_settings, _processing)).ToList();
                Dispatcher.UIThread.Post(() => ItemsLoaded(pane, generation, data, null));
            }
            catch (Exception e)
            {
                Program.Log("Error reading " + string.Join(", ", items) + ": " + e);
                Dispatcher.UIThread.Post(() => ItemsLoaded(pane, generation, new List<PlotData>(), "Error: " + e.Message));
            }
        });
    }

    private void ItemsLoaded(GraphPane pane, int generation, List<PlotData> data, string? error)
    {
        if (!pane.IsCurrentLoad(generation))
            return;
        pane.Data.Clear();
        pane.Data.AddRange(data);
        pane.Status = error;
        PaneLoaded?.Invoke(pane);
        Draw(pane);
    }

    #region Layout and drawing

    private void LayoutPanes()
    {
        int count = Panes.Count;
        int columns = Tiled ? Math.Max(1, (int)Math.Ceiling(Math.Sqrt(count))) : 1;
        int rows = Math.Max(1, (int)Math.Ceiling(count / (double)columns));
        RowDefinitions.Clear();
        ColumnDefinitions.Clear();
        for (int i = 0; i < rows; ++i)
            RowDefinitions.Add(new RowDefinition(GridLength.Star));
        for (int i = 0; i < columns; ++i)
            ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (int i = 0; i < count; ++i)
        {
            SetRow(Panes[i].View, i / columns);
            SetColumn(Panes[i].View, i % columns);
        }
    }

    private void Draw(GraphPane pane)
    {
        var view = pane.View;
        if (pane.Status != null)
        {
            view.ShowMessage(pane.Status);
            return;
        }
        if (pane.Data.All(d => d.Points.Count == 0))
        {
            view.ShowMessage("No data points");
            return;
        }

        var plot = view.Plot;
        plot.Clear();
        var title = pane.Items.Count > 1 ? pane.Items.Count.ToString(CultureInfo.CurrentCulture) + " items" : pane.FirstItem?.Title ?? string.Empty;
        plot.Title(title, 13);
        var first = pane.Data[0];
        plot.XLabel(first.XAxisTitle, 12);
        plot.YLabel(first.YAxisTitle, 12);
        plot.Axes.Left.TickGenerator = new NumericAutomatic
        {
            LabelFormatter = value => FormatIntensity(value, plot.Axes.GetLimits().Top),
        };

        plot.Add.Plottable(new AnnotationPlot(pane.Data.SelectMany(d => d.Annotations).Where(a => a.BehindData)));
        bool overlaid = pane.Data.Count > 1;
        for (int i = 0; i < pane.Data.Count; ++i)
        {
            var data = pane.Data[i];
            var curve = new CurvePlot(data.Points)
            {
                IsSticks = data.IsSticks,
                Color = overlaid ? OVERLAY_COLORS[i % OVERLAY_COLORS.Length] : data.Color,
                LegendText = overlaid ? data.Title : null,
            };
            plot.Add.Plottable(curve);
            if (LabelPoint(data.Kind) is { } labelPoint)
                plot.Add.Plottable(new PointLabelPlot(curve, labelPoint));
        }
        plot.Add.Plottable(new AnnotationPlot(pane.Data.SelectMany(d => d.Annotations).Where(a => !a.BehindData)));

        if (overlaid)
            plot.ShowLegend(ScottPlot.Alignment.UpperLeft);
        else
            plot.HideLegend();
        var info = pane.Data.SelectMany(d => d.InfoLines).ToList();
        if (info.Count > 0)
            plot.Add.Annotation(string.Join(Environment.NewLine, info), ScottPlot.Alignment.UpperRight);

        view.ShowAllIfZoomedOutside();
        view.ShowPlot();
    }

    /// <summary>The label of a point of this kind of graph, as the settings ask, or null for no labels.</summary>
    private Func<double, double, string>? LabelPoint(GraphKind kind)
    {
        bool labelX = kind == GraphKind.Spectrum ? _settings.ShowScanMzLabels : _settings.ShowChromatogramTimeLabels;
        bool labelY = kind == GraphKind.Spectrum ? _settings.ShowScanIntensityLabels : _settings.ShowChromatogramIntensityLabels;
        if (!labelX && !labelY)
            return null;
        string format = "F" + _settings.DecimalPlaces.ToString(CultureInfo.InvariantCulture);
        return (x, y) =>
        {
            var parts = new List<string>();
            if (labelX)
                parts.Add(x.ToString(format, CultureInfo.CurrentCulture));
            if (labelY)
                parts.Add(y.ToString(y >= 10000 ? "0.###e+0" : format, CultureInfo.CurrentCulture));
            return string.Join("\n", parts);
        };
    }

    private static string FormatIntensity(double value, double max) =>
        value == 0 ? "0" : max >= 10000 ? value.ToString("0.#e+0", CultureInfo.CurrentCulture) : value.ToString("G4", CultureInfo.CurrentCulture);

    #endregion

    #region Mouse and keyboard

    private void SynchronizeZoomFrom(GraphPane pane, XRangeChangedEventArgs e)
    {
        if (!SynchronizeZoom)
            return;
        foreach (var other in Panes.Where(p => p != pane && p.Kind == pane.Kind))
        {
            switch (e.Change)
            {
                case XRangeChange.Zoom:
                    other.View.ZoomTo(e.Min, e.Max, e.Remember);
                    break;
                case XRangeChange.Undo:
                    other.View.UndoZoom();
                    break;
                case XRangeChange.ShowAll:
                    other.View.ShowAll();
                    break;
            }
        }
    }

    // The nearest point within a few pixels, in any of the pane's curves
    private void RaisePointClicked(GraphPane pane, PlotClickedEventArgs e)
    {
        double tolerance = CLICK_TOLERANCE * e.UnitsPerPixelX;
        PlotData? best = null;
        int bestIndex = -1;
        double bestDistance = double.MaxValue;
        foreach (var data in pane.Data)
        {
            var points = data.Points;
            for (int i = points.LowerBound(e.X - tolerance); i < points.Count && points.X[i] <= e.X + tolerance; ++i)
            {
                double distance = Math.Abs(points.X[i] - e.X);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = data;
                    bestIndex = i;
                }
            }
        }
        if (best != null)
            PointClicked?.Invoke(this, new GraphPointEventArgs(pane, best, bestIndex));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (ActivePane == null)
            return;
        if (e.Key is Key.Left or Key.Right)
        {
            NavigateRequested?.Invoke(ActivePane, e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
        }
    }

    private void FillContextMenu(GraphPane pane, ContextMenu menu)
    {
        SetActivePane(pane);
        var items = new List<Control>
        {
            MenuItem("Copy Image", CopyImageAsync),
            MenuItem("Save Image...", SaveImageAsync),
            new Separator(),
            CheckItem("Stacked", !Tiled, () => Tiled = false),
            CheckItem("Tiled", Tiled, () => Tiled = true),
            CheckItem("Synchronize Zoom", SynchronizeZoom, () => SynchronizeZoom = !SynchronizeZoom),
            MenuItem("Show All", () =>
            {
                foreach (var p in Panes)
                    p.View.ShowAll();
                return Task.CompletedTask;
            }),
        };
        foreach (var item in items)
            menu.Items.Add(item);
        ExtendContextMenu?.Invoke(pane, menu);
    }

    internal static MenuItem MenuItem(string header, Func<Task> action)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) =>
        {
            try
            {
                await action();
            }
            catch (Exception x)
            {
                Program.HandleException(header, x);
            }
        };
        return item;
    }

    internal static MenuItem CheckItem(string header, bool isChecked, Action action)
    {
        var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = isChecked };
        item.Click += (_, _) => action();
        return item;
    }

    #endregion

    #region Images

    /// <summary>All the panes in one picture, as they are shown.</summary>
    public Avalonia.Media.Imaging.RenderTargetBitmap RenderImage()
    {
        var size = new PixelSize(Math.Max(1, (int)Bounds.Width), Math.Max(1, (int)Bounds.Height));
        var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
        bitmap.Render(this);
        return bitmap;
    }

    public async Task CopyImageAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null)
            return;
        using var bitmap = RenderImage();
        await Avalonia.Input.Platform.ClipboardExtensions.SetBitmapAsync(clipboard, bitmap);
    }

    public async Task SaveImageAsync()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage == null)
            return;
        var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Save Image",
            DefaultExtension = "png",
            SuggestedFileName = "graph.png",
            FileTypeChoices = new[] { new Avalonia.Platform.Storage.FilePickerFileType("PNG image") { Patterns = PNG_PATTERNS } },
        });
        if (file == null)
            return;
        using var bitmap = RenderImage();
        await using var stream = await file.OpenWriteAsync();
        bitmap.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    #endregion
}

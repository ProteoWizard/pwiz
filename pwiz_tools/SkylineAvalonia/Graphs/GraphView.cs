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

using Avalonia.Controls;
using Pwiz.Graph;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Ui;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;
using System.Globalization;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// A graph that follows the document and selection, or a message in its place when there is
/// nothing to draw. It zooms as SeeMS's graphs do, the plot view being theirs. Its data and picture
/// can be read for the AI Connector as Skyline's graphs' Copy Data and Copy Image give them.
/// UI thread only.
/// </summary>
internal abstract class GraphView : PlotView, ILiveReport
{
    // Room under the axis per character of the longest replicate name, which stands on end
    private const int TICK_LABEL_CHAR_WIDTH = 7;
    private const int TICK_LABEL_PADDING = 12;
    // A replicate name longer than this is shortened on the axis when it shares parts with the others
    private const int LONG_NAME_LENGTH = 12;
    private const int TICK_LABEL_HEIGHT = 24;
    // Room under the names for the axis title
    private const int AXIS_TITLE_HEIGHT = 22;
    // The most of the graph's height names standing on end may take, beyond which their font shrinks, as in
    // Skyline, down to a smallest fraction of its size
    private const float MAX_NAME_HEIGHT_FRACTION = 0.3f;
    private const float MIN_NAME_FONT_SCALE = 0.5f;

    private object? _offerKey;
    private string? _title;
    // The size of the figure being rendered, to whose width a legend above the plot wraps. Kept for each thread: the
    // window draws the plot on Avalonia's render thread while a screenshot draws it on the UI thread at another
    // size, and a size shared between them let one rendering wrap its legend to the other's width.
    private readonly ThreadLocal<PixelSize> _renderSize = new();
    private readonly float _tickLabelFontSize;
    private readonly float _titleFontSize;
    private readonly float _axisLabelFontSize;
    private readonly float? _legendFontSize;

    // As GraphFontSize.NORMAL: the point size at which the plot's own text sizes are drawn
    private const float NORMAL_FONT_SIZE = 12;
    private const string SCIENTIFIC_NOTATION_FORMAT = "0.0#####e0";
    // The names along the X axis, when it has them: how many, the length of the longest, and whether it has a title
    private (int Count, int Longest)? _nameTicks;

    /// <summary>
    /// Raised when the graph names what it now shows, such as its replicate, for the window holding
    /// it to show as its title.
    /// </summary>
    public event Action<string>? TitleChanged;

    /// <summary>Raised when a click on a replicate graph chooses a replicate, by its index.</summary>
    public event Action<int>? ReplicateChosen;

    /// <summary>Raised when a click on a graph of the document's targets chooses one, by its path.</summary>
    public event Action<IdentityPath>? TargetChosen;

    /// <summary>
    /// Raised when the user changes one of the graph's options, which other open graphs may also
    /// follow, for the window to offer them all its state again.
    /// </summary>
    public event Action? OptionsChanged;

    protected GraphView()
    {
        _tickLabelFontSize = Plot.Axes.Bottom.TickLabelStyle.FontSize;
        _titleFontSize = Plot.Axes.Title.Label.FontSize;
        _axisLabelFontSize = Plot.Axes.Bottom.Label.FontSize;
        _legendFontSize = Plot.Legend.FontSize;
        Plot.RenderManager.RenderStarting += (_, rp) =>
        {
            _renderSize.Value = rp.FigureRect.Size;
        };
        // ScottPlot measures the axes before it raises RenderStarting, so the names are laid out for a new size
        // as the size changes, before the plot renders at it
        SizeChanged += (_, _) => LayOutNameTicks();
        ExtendContextMenu = menu =>
        {
            var options = new List<MenuItem>();
            AddOptions(options);
            if (CreatePropertiesDlg() != null)
            {
                var properties = new MenuItem { Header = "Properties..." };
                properties.Click += (_, _) => ShowProperties();
                options.Add(properties);
            }
            if (options.Count == 0)
                return;
            if (menu.Items.Count > 0)
                menu.Items.Add(new Separator());
            foreach (var option in options)
                menu.Items.Add(option);
        };
        Clicked += (_, e) =>
        {
            int position = (int)Math.Round(e.X);
            if (position < 0)
                return;
            if (position < _replicatesAtPositions.Count)
            {
                if (_replicatesAtPositions[position] >= 0)
                    ReplicateChosen?.Invoke(_replicatesAtPositions[position]);
            }
            else if (position < _targetPaths.Count)
                TargetChosen?.Invoke(_targetPaths[position]);
        };
    }

    // The targets a graph of the document's targets shows, one per whole number along its X axis
    private IReadOnlyList<IdentityPath> _targetPaths = Array.Empty<IdentityPath>();

    // The replicate a click at each whole number along the X axis chooses, none for a graph of
    // targets: a group of replicates chooses its last, as Skyline does
    private IReadOnlyList<int> _replicatesAtPositions = Array.Empty<int>();

    public void Update(LiveReportState state)
    {
        var key = (OfferKey(state), SettingsKey, Settings.Default.UsePowerOfTen);
        if (Equals(key, _offerKey))
            return;
        _offerKey = key;
        Offer(state);
    }

    /// <summary>
    /// The graph's data as tab-separated text, a header line and a line per point, or nothing
    /// when no graph is drawn.
    /// </summary>
    public string GetData()
    {
        using var writer = new StringWriter();
        if (HasPlot)
            WriteData(writer);
        return writer.ToString();
    }

    /// <summary>
    /// What the graph shows a user: its titles, its curves with their legend labels and points, and the text on
    /// its plot; nothing when it shows a message.
    /// </summary>
    public virtual IList<GraphPaneInfo> DescribePanes() => DescribePlot(this, HasPlot ? DescribeCurves() : new List<GraphCurveInfo>());

    /// <summary>What a plot shows a user, with <paramref name="curves"/> as its curves; nothing when it shows a message.</summary>
    public static IList<GraphPaneInfo> DescribePlot(PlotView plotView, IList<GraphCurveInfo> curves)
    {
        if (!plotView.HasPlot)
            return new List<GraphPaneInfo>();
        var plot = plotView.Plot;
        var annotations = plot.GetPlottables().OfType<AnnotationPlot>().SelectMany(annotationPlot => annotationPlot.Annotations);
        return new List<GraphPaneInfo>
        {
            new GraphPaneInfo
            {
                Title = plot.Axes.Title.Label.Text ?? string.Empty,
                XAxisTitle = plot.Axes.Bottom.Label.Text ?? string.Empty,
                YAxisTitle = plot.Axes.Left.Label.Text ?? string.Empty,
                Curves = curves,
                Labels = plot.GetPlottables().OfType<PointLabelPlot>().SelectMany(labelPlot => labelPlot.Labels)
                    .Concat(annotations.OfType<GraphText>().Select(text => text.Text))
                    .Concat(plot.GetPlottables().OfType<ScottPlot.Plottables.Annotation>().Select(annotation => annotation.Text)).ToList()
            }
        };
    }

    /// <summary>
    /// The curves the graph draws, in the order its legend lists them: by default its scatter plots and curves, as
    /// labelled in the legend. A graph whose legend does not come from its plottables says what it draws itself.
    /// </summary>
    protected virtual IList<GraphCurveInfo> DescribeCurves() => DescribePlotCurves(this);

    /// <summary>The scatter plots and curves of a plot, as labelled in its legend.</summary>
    public static IList<GraphCurveInfo> DescribePlotCurves(PlotView plotView)
    {
        var curves = new List<GraphCurveInfo>();
        if (!plotView.HasPlot)
            return curves;
        foreach (var plottable in plotView.Plot.GetPlottables())
        {
            switch (plottable)
            {
                case ScottPlot.Plottables.Scatter scatter:
                    var points = scatter.Data.GetScatterPoints();
                    curves.Add(new GraphCurveInfo
                    {
                        Label = scatter.LegendText ?? string.Empty,
                        X = points.Select(point => point.X).ToList(),
                        Y = points.Select(point => point.Y).ToList()
                    });
                    break;
                case CurvePlot curve:
                    curves.Add(new GraphCurveInfo { Label = curve.LegendText ?? string.Empty, X = curve.Points.X, Y = curve.Points.Y });
                    break;
            }
        }
        return curves;
    }

    /// <summary>What the graph depends on, so it is drawn again only when that changes.</summary>
    protected abstract object OfferKey(LiveReportState state);

    /// <summary>
    /// The point size of the graph's text, as a GraphFontSize, from the settings, or 0 for the plot's own sizes.
    /// </summary>
    protected virtual float FontSizeSetting => 0;

    /// <summary>The settings outside the document the graph is drawn with: a change to them draws it again.</summary>
    protected virtual object? SettingsKey => FontSizeSetting;

    private float FontScale => FontSizeSetting > 0 ? FontSizeSetting / NORMAL_FONT_SIZE : 1;

    private float TickLabelFontSize => _tickLabelFontSize * FontScale;

    protected abstract void Offer(LiveReportState state);

    protected abstract void WriteData(TextWriter writer);

    /// <summary>
    /// The dialog that sets the graph's properties, which closes with true when it has changed them, or null
    /// when the graph has none. Its context menu ends with Properties to show it.
    /// </summary>
    protected virtual Window? CreatePropertiesDlg() => null;

    /// <summary>The window that owns the graph's dialogs when the graph is in none, as behind another tab.</summary>
    public Window? DialogOwner { get; set; }

    /// <summary>The window the graph's dialogs belong to: the one it is in, or, behind another tab, <see cref="DialogOwner"/>.</summary>
    protected Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window ?? DialogOwner;

    /// <summary>Shows the graph's properties, drawing the graphs again when they change.</summary>
    public void ShowProperties()
    {
        var dlg = CreatePropertiesDlg();
        var owner = OwnerWindow;
        if (dlg == null || owner == null)
            return;
        dlg.ShowDialog<bool>(owner).ContinueWith(task =>
        {
            if (task.Result)
                OnOptionsChanged();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Adds the graph's options to its context menu, after Copy Image and Save Image.</summary>
    protected virtual void AddOptions(IList<MenuItem> options)
    {
    }

    /// <summary>One of a set of choices in the context menu, which chooses it and draws the graphs again.</summary>
    protected MenuItem ChoiceItem(string header, bool isChosen, Action choose)
    {
        var item = new MenuItem { Header = EscapeAccessKeys(header), ToggleType = MenuItemToggleType.Radio, IsChecked = isChosen };
        item.Click += (_, _) =>
        {
            choose();
            OptionsChanged?.Invoke();
        };
        return item;
    }

    /// <summary>Draws the graphs again once an option of theirs is set other than by a menu item, as from a dialog.</summary>
    protected void OnOptionsChanged()
    {
        OptionsChanged?.Invoke();
    }

    /// <summary>A checked item of the context menu, which sets an option and draws the graphs again.</summary>
    protected MenuItem OptionItem(string header, bool isChecked, Action<bool> setOption)
    {
        var item = new MenuItem { Header = EscapeAccessKeys(header), ToggleType = MenuItemToggleType.CheckBox, IsChecked = isChecked };
        item.Click += (_, _) =>
        {
            setOption(!isChecked);
            OptionsChanged?.Invoke();
        };
        return item;
    }

    // Options are named from the document, as replicates are, so an underscore in one is not an access key
    private static string EscapeAccessKeys(string header) => header.Replace("_", "__");

    protected void SetTitle(string title)
    {
        if (title == _title)
            return;
        _title = title;
        TitleChanged?.Invoke(title);
    }

    /// <summary>Selects a target in the document, as a click on its point in the graph does.</summary>
    protected void ChooseTarget(IdentityPath path) => TargetChosen?.Invoke(path);

    /// <summary>Chooses a replicate in the toolbar, as a click on its point in the graph does.</summary>
    protected void ChooseReplicate(int replicateIndex) => ReplicateChosen?.Invoke(replicateIndex);

    // ScottPlot's own labels leave the decimals out of numbers over 1,000, so that ticks close together read alike
    private static string FormatTick(double value) => Math.Round(value, 10).ToString("#,##0.##########", CultureInfo.CurrentCulture);

    /// <summary>Clears the plot for drawing; call <see cref="PlotView.ShowPlot"/> when done.</summary>
    protected Plot BeginPlot()
    {
        Plot.Clear();
        Plot.Legend.ManualItems.Clear();
        // Clearing the plottables leaves the panels beside them, such as a 2D histogram's color bar or a
        // legend above the plot
        foreach (var panel in Plot.Axes.GetPanels().Where(panel => panel is ScottPlot.Panels.ColorBar or ScottPlot.Panels.LegendPanel or LegendAbovePanel).ToList())
            Plot.Axes.Remove(panel);
        // Nor does it reset the axes, which a graph may have labelled for logs or names last time
        var leftTicks = new ScottPlot.TickGenerators.NumericAutomatic { LabelFormatter = FormatTick };
        // As GraphHelper.FormatGraphPane
        if (Settings.Default.UsePowerOfTen)
            leftTicks.LabelFormatter = value => value.ToString(SCIENTIFIC_NOTATION_FORMAT, CultureInfo.CurrentCulture);
        Plot.Axes.Left.TickGenerator = leftTicks;
        Plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic { LabelFormatter = FormatTick };
        Plot.Axes.Bottom.TickLabelStyle.Rotation = 0;
        Plot.Axes.Bottom.TickLabelStyle.Alignment = Alignment.UpperCenter;
        Plot.Axes.Title.Label.FontSize = _titleFontSize * FontScale;
        foreach (var axis in new IAxis[] { Plot.Axes.Left, Plot.Axes.Bottom, Plot.Axes.Right })
        {
            axis.Label.FontSize = _axisLabelFontSize * FontScale;
            axis.TickLabelStyle.FontSize = TickLabelFontSize;
        }
        Plot.Legend.FontSize = FontSizeSetting > 0 ? (_legendFontSize ?? _tickLabelFontSize) * FontScale : _legendFontSize;
        Plot.Axes.Bottom.MinimumSize = 0;
        YAxisMin = YAxisMax = null;
        _nameTicks = null;
        // A right axis whose range was set shows its ticks, though nothing uses it now
        Plot.Axes.Right.Label.Text = string.Empty;
        Plot.Axes.Right.Range.Reset();
        return Plot;
    }

    /// <summary>Shades the position of the chosen replicate or target, when it is one of those shown.</summary>
    protected static void ShadePosition(Plot plot, int index, int count)
    {
        if (index < 0 || index >= count)
            return;
        var shade = plot.Add.HorizontalSpan(index - 0.5, index + 0.5);
        shade.FillStyle.Color = Colors.Gray.WithAlpha(0.25);
        shade.LineStyle.Width = 0;
    }

    /// <summary>
    /// Shows the legend as Skyline's graphs do: in rows above the plot, where it hides none of the data, with no
    /// shadow and little space around it.
    /// </summary>
    protected void ShowLegendAbove(Plot plot)
    {
        plot.Legend.ShadowColor = Colors.Transparent;
        plot.Legend.OutlineColor = Colors.Black;
        // In rows, as wide as the graph allows
        plot.Legend.Orientation = ScottPlot.Orientation.Horizontal;
        // The legend is drawn by the panel, not inside the plot area
        plot.Legend.IsVisible = false;
        plot.Axes.AddPanel(new LegendAbovePanel(plot.Legend, () => _renderSize.Value));
    }

    /// <summary>
    /// Normalized To, with the choices Skyline offers for the document's peak areas. Percent of
    /// the maximum or the total are offered only to a graph that stacks its bars.
    /// </summary>
    protected MenuItem NormalizedToMenu(SrmDocument document, bool includePercentages)
    {
        var current = Settings.Default.AreaNormalizeOption.Constrain(document.Settings);
        var normalizedTo = new MenuItem { Header = "Normalized To" };
        var choices = new List<NormalizeOption> { NormalizeOption.DEFAULT };
        choices.AddRange(NormalizeOption.AvailableNormalizeOptions(document));
        if (includePercentages)
        {
            choices.Add(NormalizeOption.MAXIMUM);
            choices.Add(NormalizeOption.TOTAL);
        }
        foreach (var choice in choices)
            normalizedTo.Items.Add(NormalizeItem(choice, current));
        normalizedTo.Items.Add(new Separator());
        normalizedTo.Items.Add(NormalizeItem(NormalizeOption.NONE, current));
        return normalizedTo;
    }

    // The persisted names of the WinForms ReplicateDisplay values, the Replicates choice of the
    // graphs that gather values from many replicates
    protected const string REPLICATES_ALL = "all";
    protected const string REPLICATES_SINGLE = "single";
    protected const string REPLICATES_BEST = "best";

    /// <summary>The Replicates choice: all, the one chosen, or each target's best.</summary>
    protected static string ReplicateDisplay => Settings.Default.ShowRegressionReplicateEnum ?? REPLICATES_ALL;

    protected MenuItem ReplicatesMenu()
    {
        var replicates = new MenuItem { Header = "Replicates" };
        replicates.Items.Add(ChoiceItem("All", ReplicateDisplay == REPLICATES_ALL,
            () => Settings.Default.ShowRegressionReplicateEnum = REPLICATES_ALL));
        replicates.Items.Add(ChoiceItem("Single", ReplicateDisplay == REPLICATES_SINGLE,
            () => Settings.Default.ShowRegressionReplicateEnum = REPLICATES_SINGLE));
        replicates.Items.Add(ChoiceItem("Best", ReplicateDisplay == REPLICATES_BEST,
            () => Settings.Default.ShowRegressionReplicateEnum = REPLICATES_BEST));
        return replicates;
    }

    /// <summary>The Transitions choice the chromatogram and replicate graphs share.</summary>
    protected static TransitionDisplay CurrentTransitionDisplay =>
        TransitionDisplayExtensions.FromPersistedString(Settings.Default.ShowTransitionGraphs);

    /// <summary>
    /// Transitions: the selected transition alone, all of a precursor's transitions, its MS1 or product
    /// ones where the document measures both, or their total, as Skyline offers them.
    /// </summary>
    protected MenuItem TransitionsMenu(SrmDocument document)
    {
        var current = CurrentTransitionDisplay;
        var transitions = new MenuItem { Header = "Transitions" };
        if (TransitionDisplayExtensions.IsMultipleIonSources(document.Settings.TransitionSettings.FullScan, null))
        {
            transitions.Items.Add(TransitionDisplayItem("Precursors", TransitionDisplay.Precursors, current));
            transitions.Items.Add(TransitionDisplayItem("Products", TransitionDisplay.Products, current));
        }
        transitions.Items.Add(TransitionDisplayItem("Single", TransitionDisplay.Single, current));
        transitions.Items.Add(TransitionDisplayItem("All", TransitionDisplay.All, current));
        transitions.Items.Add(TransitionDisplayItem("Total", TransitionDisplay.Total, current));
        return transitions;
    }

    private MenuItem TransitionDisplayItem(string header, TransitionDisplay display, TransitionDisplay current) =>
        ChoiceItem(header, display == current, () => Settings.Default.ShowTransitionGraphs = display.ToPersistedString());

    // The persisted names of the WinForms SummaryReplicateOrder values
    private const string ORDER_DOCUMENT = "document";
    private const string ORDER_TIME = "time";

    /// <summary>Whether the replicates are ordered by when they were acquired, where no annotation orders them.</summary>
    protected static bool OrderedByTime => Settings.Default.ReplicateOrderEnum == ORDER_TIME;

    /// <summary>
    /// The order and grouping of replicates that Order and Group By chose, which the replicate
    /// comparison graphs all share, or null to show each replicate in document order.
    /// </summary>
    protected static ReplicateGrouping? CurrentGrouping(SrmDocument document) =>
        ReplicateGrouping.FromPersistedStrings(document, Settings.Default.GroupByReplicateAnnotation,
            Settings.Default.OrderByReplicateAnnotation, OrderedByTime);

    /// <summary>The settings that change how replicates are ordered and grouped, for a view's offer key.</summary>
    protected static object GroupingKey() =>
        (Settings.Default.GroupByReplicateAnnotation, Settings.Default.OrderByReplicateAnnotation,
         Settings.Default.ReplicateOrderEnum, Settings.Default.ShowPeptideCV, Settings.Default.PeakDecimalCv);

    /// <summary>
    /// Order: the replicates in document order, by acquired time, or by an annotation or a
    /// replicate property, which replaces either of the others, as Skyline orders them.
    /// </summary>
    protected MenuItem ReplicateOrderMenu(SrmDocument document)
    {
        var orderBy = CurrentGrouping(document)?.OrderBy;
        bool byTime = OrderedByTime;
        var order = new MenuItem { Header = "Order" };
        order.Items.Add(ChoiceItem("Document", orderBy == null && !byTime, () => OrderReplicates(ORDER_DOCUMENT, null)));
        order.Items.Add(ChoiceItem("Acquired Time", orderBy == null && byTime, () => OrderReplicates(ORDER_TIME, null)));
        foreach (var value in ReplicateValue.GetGroupableReplicateValues(document))
        {
            order.Items.Add(ChoiceItem(value.Title, Equals(value, orderBy),
                () => OrderReplicates(Settings.Default.ReplicateOrderEnum, value.ToPersistedString())));
        }
        return order;
    }

    /// <summary>
    /// Order and Group By, and CV Values once the replicates are grouped, when the graph offers it:
    /// the variation within each group in place of its mean, as Skyline offers it.
    /// </summary>
    protected void AddReplicateOptions(IList<MenuItem> options, SrmDocument document, bool offerCv)
    {
        options.Add(ReplicateOrderMenu(document));
        options.Add(GroupByMenu(document));
        if (offerCv && CurrentGrouping(document)?.GroupBy != null)
            options.Add(OptionItem("CV Values", Settings.Default.ShowPeptideCV, value => Settings.Default.ShowPeptideCV = value));
    }

    /// <summary>
    /// Group By for a graph that keeps a grouping of its own: each replicate, or groups of them by the annotation or
    /// replicate property chosen, given in its persisted form.
    /// </summary>
    protected MenuItem GroupByMenu(SrmDocument document, string? currentPersisted, Action<string?> setGroupBy)
    {
        var groupBy = new MenuItem { Header = "Group By" };
        groupBy.Items.Add(ChoiceItem("Replicate", string.IsNullOrEmpty(currentPersisted), () => setGroupBy(null)));
        foreach (var value in ReplicateValue.GetGroupableReplicateValues(document))
        {
            var persisted = value.ToPersistedString();
            groupBy.Items.Add(ChoiceItem(value.Title, persisted == currentPersisted, () => setGroupBy(persisted)));
        }
        return groupBy;
    }

    private static void OrderReplicates(string order, string? orderByAnnotation)
    {
        Settings.Default.ReplicateOrderEnum = order;
        Settings.Default.OrderByReplicateAnnotation = orderByAnnotation;
    }

    /// <summary>Group By: each replicate, or groups of them by an annotation or a replicate property.</summary>
    protected MenuItem GroupByMenu(SrmDocument document)
    {
        var current = CurrentGrouping(document)?.GroupBy;
        var groupBy = new MenuItem { Header = "Group By" };
        groupBy.Items.Add(ChoiceItem("Replicate", current == null, () => Settings.Default.GroupByReplicateAnnotation = null));
        foreach (var value in ReplicateValue.GetGroupableReplicateValues(document))
        {
            groupBy.Items.Add(ChoiceItem(value.Title, Equals(value, current),
                () => Settings.Default.GroupByReplicateAnnotation = value.ToPersistedString()));
        }
        return groupBy;
    }

    private MenuItem NormalizeItem(NormalizeOption option, NormalizeOption current) =>
        ChoiceItem(option.Caption, Equals(option, current), () => Settings.Default.AreaNormalizeOption = option);

    /// <summary>
    /// Where bars of these values start on a log axis: the power of ten at or below the smallest
    /// positive value, as a log. A log axis has no zero, and values of zero or less are not drawn.
    /// </summary>
    protected static double LogBase(IEnumerable<double?> values)
    {
        double min = double.MaxValue;
        foreach (var value in values)
        {
            if (value > 0 && value.Value < min)
                min = value.Value;
        }
        return min == double.MaxValue ? 0 : Math.Floor(Math.Log10(min));
    }

    /// <summary>
    /// Labels the value axis for values drawn as their logs: a tick at each power of ten, labelled
    /// with the value, and minor ticks spaced as on log paper. Bars that stand on the floor of
    /// the axis need no room below it; points do, or the lowest sits on the edge.
    /// </summary>
    protected static void SetLogValueAxis(Plot plot, string title, bool barsFromFloor = true)
    {
        plot.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic
        {
            MinorTickGenerator = new ScottPlot.TickGenerators.LogMinorTickGenerator(),
            IntegerTicksOnly = true,
            LabelFormatter = log => Math.Pow(10, log).ToString("0E0", System.Globalization.CultureInfo.CurrentCulture),
        };
        plot.YLabel("Log " + title);
        if (barsFromFloor)
            plot.Axes.Margins(bottom: 0);
    }

    /// <summary>
    /// Draws a 2D histogram as Skyline does: a square of a fixed size at the middle of each bin,
    /// so that a bin stays visible however few it holds, colored by its count, or the log of it,
    /// with a color bar for the key. The most counted are drawn last, on top.
    /// </summary>
    protected static void DrawHeatSquares(Plot plot, IEnumerable<(double X, double Y, int Count)> cells, bool logScale, string countTitle)
    {
        var cellList = cells.OrderBy(cell => cell.Count).ToList();
        if (cellList.Count == 0)
            return;
        double Intensity(int count) => logScale ? Math.Log10(count) : count;
        var colors = new CountColors(Intensity(cellList[0].Count), Intensity(cellList[^1].Count));
        foreach (var cell in cellList)
            plot.Add.Marker(cell.X, cell.Y, MarkerShape.FilledSquare, HEAT_SQUARE_SIZE, colors.GetColor(Intensity(cell.Count)));
        var colorBar = plot.Add.ColorBar(colors);
        colorBar.Label = logScale ? "Log " + countTitle : countTitle;
    }

    // The side of a 2D histogram's square, in pixels
    private const float HEAT_SQUARE_SIZE = 8;

    /// <summary>The colors of a 2D histogram's counts, for its squares and its color bar.</summary>
    private sealed class CountColors : IHasColorAxis
    {
        private readonly ScottPlot.Range _range;

        public CountColors(double min, double max)
        {
            _range = new ScottPlot.Range(min, max > min ? max : min + 1);
        }

        public IColormap Colormap { get; set; } = new ScottPlot.Colormaps.Turbo();

        public ScottPlot.Range GetRange() => _range;

        public Color GetColor(double intensity) => Colormap.GetColor((intensity - _range.Min) / (_range.Max - _range.Min));
    }

    /// <summary>
    /// Labels the bottom axis with one replicate name per whole number, standing on end, or one
    /// group name, when the replicates are grouped. As Skyline does to save room, long names lose the parts
    /// they all share.
    /// </summary>
    /// <param name="plot">The plot to label</param>
    /// <param name="names">The names along the axis, the leading ones first</param>
    /// <param name="grouping">The order and grouping of the replicates, or null for each in document order</param>
    /// <param name="leading">How many positions before the replicates are not replicates, such as a library's</param>
    protected void SetReplicateTicks(Plot plot, IReadOnlyList<string> names, ReplicateGrouping? grouping = null, int leading = 0)
    {
        var replicates = grouping == null
            ? Enumerable.Range(0, names.Count - leading)
            : grouping.ReplicateIndexes.Select(indexes => indexes.Last());
        _replicatesAtPositions = Enumerable.Repeat(-1, leading).Concat(replicates).ToList();
        _targetPaths = Array.Empty<IdentityPath>();
        var labels = names.ToArray();
        while (labels.Skip(leading).Any(label => label.Length > LONG_NAME_LENGTH) &&
               pwiz.Skyline.Model.Util.Helpers.RemoveRepeatedLabelText(labels, leading))
        {
        }
        SetNameTicks(plot, labels, grouping?.AxisTitle ?? "Replicate");
    }

    /// <summary>Labels the bottom axis with one target per whole number, its label standing on end.</summary>
    protected void SetTargetTicks(Plot plot, IReadOnlyList<string> labels, IReadOnlyList<IdentityPath> paths, string axisTitle)
    {
        _replicatesAtPositions = Array.Empty<int>();
        _targetPaths = paths;
        SetNameTicks(plot, labels, axisTitle);
    }

    /// <summary>
    /// Makes a click choose the target at the nearest whole number along the X axis, one target
    /// per number from zero, for a graph that labels its X axis with numbers rather than names.
    /// </summary>
    protected void SetTargetPositions(IReadOnlyList<IdentityPath> paths)
    {
        _replicatesAtPositions = Array.Empty<int>();
        _targetPaths = paths;
    }

    private void SetNameTicks(Plot plot, IReadOnlyList<string> names, string axisTitle)
    {
        plot.XLabel(axisTitle);
        plot.Axes.Bottom.TickGenerator = new PositionTickGenerator(names);
        _nameTicks = (names.Count, names.Count == 0 ? 0 : names.Max(name => name.Length));
        LayOutNameTicks();
    }

    /// <summary>
    /// Lays the names along the X axis as Skyline does: across when each fits in its share of the width the graph
    /// is drawn at, else up the axis, in a smaller font when the longest would take too much of the height. Done
    /// at the size the graph has, each time it changes. UI thread only.
    /// </summary>
    private void LayOutNameTicks()
    {
        if (_nameTicks is not var (count, longest) || count == 0)
            return;
        var bottom = Plot.Axes.Bottom;
        // Space the left and right axes take from the width, roughly
        const float axesWidth = 100;
        float textWidth = longest * TICK_LABEL_CHAR_WIDTH;
        var size = Bounds.Size;
        bool across = size.Width > 0 && textWidth + TICK_LABEL_PADDING < (size.Width - axesWidth) / count;
        float fontScale = 1;
        float maxTextWidth = (float)size.Height * MAX_NAME_HEIGHT_FRACTION - TICK_LABEL_PADDING;
        if (!across && size.Height > 0 && textWidth > maxTextWidth)
            fontScale = Math.Max(MIN_NAME_FONT_SCALE, maxTextWidth / textWidth);
        textWidth *= fontScale;
        bottom.TickLabelStyle.FontSize = TickLabelFontSize * fontScale;
        bottom.TickLabelStyle.Rotation = across ? 0 : -90;
        bottom.TickLabelStyle.Alignment = across ? Alignment.UpperCenter : Alignment.MiddleRight;
        bottom.MinimumSize = (across ? TICK_LABEL_HEIGHT : textWidth + TICK_LABEL_PADDING) + AXIS_TITLE_HEIGHT;
    }
}

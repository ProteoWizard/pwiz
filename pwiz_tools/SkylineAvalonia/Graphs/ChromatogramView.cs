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
using Avalonia.Controls;
using Pwiz.Graph;
using ScottPlot;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.RetentionTimes.PeakImputation;
using pwiz.Skyline.Model.Themes;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Reports;
using AvaloniaColor = Avalonia.Media.Color;
using AvaloniaColors = Avalonia.Media.Colors;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// The chromatograms of the selected node in one replicate, as Skyline's GraphChromatogram: a curve per
/// transition, or per precursor of a peptide with several, the integrated peak's boundaries and
/// the retention time of its apex.
/// </summary>
internal sealed class ChromatogramView : GraphView
{
    private const double APEX_LABEL_FONT_SIZE = 11;
    // As GraphChromatogram.DEFAULT_PEAK_RELATIVE_WINDOW: Best Peak shows this many widths of the peak
    private const double DEFAULT_PEAK_RELATIVE_WINDOW = 3.4;
    // The persisted names of the WinForms AutoZoomChrom values that zoom to the best peak
    private const string RETENTION_TIMES_NONE = "none";
    private const string RETENTION_TIMES_ALL = "all";
    private const string RETENTION_TIMES_BEST = "best";
    private const string RETENTION_TIMES_THRESHOLD = "threshold";
    // As GraphChromatogram.ShadeGraph: how opaque the shading of a peak and of the background beneath it is
    private const byte PEAK_SHADE_ALPHA = 50;
    private const byte BACKGROUND_SHADE_ALPHA = 70;
    public const string AUTO_ZOOM_NONE = "none";
    public const string AUTO_ZOOM_PEAK = "peak";
    public const string AUTO_ZOOM_WINDOW = "window";
    public const string AUTO_ZOOM_BOTH = "both";

    // As GraphChromatogram's line width, at which the selected curve is drawn, and the rest a pixel narrower
    private static float SelectedLineWidth => Math.Max(1, Settings.Default.ChromatogramLineWidth);
    private static float UnselectedLineWidth => Math.Max(1, SelectedLineWidth - 1);

    private ReplicateChromatograms? _chromatograms;

    protected override float FontSizeSetting => Settings.Default.ChromatogramFontSize;

    protected override object? SettingsKey => (FontSizeSetting, Settings.Default.ChromatogramLineWidth,
        Settings.Default.ChromatogramMinIntensity, Settings.Default.ChromatogramMaxIntensity,
        Settings.Default.ChromatogramDisplayRTDigits, Settings.Default.ChromatogramTimeRange,
        Settings.Default.ChromatogramTimeRangeRelative, Settings.Default.TransformTypeChromatogram,
        Settings.Default.AllowMultiplePeptideSelection,
        Settings.Default.ShowRetentionTimePred, Settings.Default.ShowRetentionTimesEnum, Settings.Default.ShowRetentionTimesThreshold,
        Settings.Default.ShowMassError, Settings.Default.ShowPeptideIdTimes,
        Settings.Default.ShowAlignedPeptideIdTimes, Settings.Default.ShowUnalignedPeptideIdTimes,
        Settings.Default.ShowChromatogramLegend, Settings.Default.ShowPeakBoundaries,
        Settings.Default.ShowTransitionGraphs, Settings.Default.SplitChromatogramGraph, Settings.Default.ShowExemplaryPeakBounds,
        SelectedSpectrum?.FilePath, SelectedSpectrum?.RetentionTime);

    /// <summary>The spectrum the Library Match view shows, whose time is marked on the chromatogram of its file.</summary>
    public SpectrumDisplayInfo? SelectedSpectrum { get; set; }

    private double? SelectedIdTime =>
        SelectedSpectrum != null && Equals(SelectedSpectrum.FilePath, _chromatograms?.FilePath) ? SelectedSpectrum.RetentionTime : null;

    /// <summary>
    /// As View > Transitions > Split Graph in Skyline: whether the chromatogram graphs show a precursor's MS1 and
    /// product transitions in panes of their own, and a peptide's precursors of different charges or label
    /// types each in a pane of its own. A change shows in the graphs when they are next offered the state.
    /// </summary>
    public static bool SplitGraph
    {
        get => Settings.Default.SplitChromatogramGraph;
        set => Settings.Default.SplitChromatogramGraph = value;
    }

    /// <summary>
    /// As GraphChromatogram.Transform: how the points are shown, from the user's setting, where "none" means
    /// interpolated.
    /// </summary>
    public static TransformChrom Transform
    {
        get
        {
            var transformType = Settings.Default.TransformTypeChromatogram;
            if (transformType == @"none")
                return TransformChrom.interpolated;
            return Helpers.ParseEnum(transformType, TransformChrom.interpolated);
        }
    }

    // The persisted names of the WinForms DisplayTypeChrom values that show a whole-file chromatogram
    public const string DISPLAY_BASE_PEAK = "base_peak";
    public const string DISPLAY_TIC = "tic";
    public const string DISPLAY_QC = "qc";

    /// <summary>
    /// As GraphChromatogram.DisplayType's TIC and Base Peak: the whole-file chromatogram chosen in place of the
    /// selection's, or null for the selection's.
    /// </summary>
    public static ChromExtractor? AllIonsExtractor
    {
        get
        {
            switch (Settings.Default.ShowTransitionGraphs)
            {
                case DISPLAY_TIC:
                    return ChromExtractor.summed;
                case DISPLAY_BASE_PEAK:
                    return ChromExtractor.base_peak;
                case DISPLAY_QC:
                    return ChromExtractor.qc;
                default:
                    return null;
            }
        }
    }

    /// <summary>As SkylineWindow.ShowQc: chooses a trace the instrument recorded, such as a pump's pressure, to show.</summary>
    public static void ShowQcTrace(string traceName)
    {
        Settings.Default.ShowQcTraceName = traceName;
        Settings.Default.ShowTransitionGraphs = DISPLAY_QC;
    }

    public static bool IsQcTraceShown(string traceName) =>
        AllIonsExtractor == ChromExtractor.qc && Settings.Default.ShowQcTraceName == traceName;

    protected override Window CreatePropertiesDlg() => new ChromChartPropertyDlg();
    // The selection last shown: a zoom is kept for another replicate, but not for other targets
    private string? _shownSelection;
    // The panes below this graph's own when Split Graph divides the curves among several, top to bottom
    private readonly List<LowerPane> _lowerPanes = new();

    public ChromatogramView()
    {
        FitYToVisibleCurves = true;
        // As GraphChromatogram: a drag beneath the X axis integrates the peak between the times dragged across
        XAxisDragged += (start, end) => RequestPeakChange(GetPrecursorPaths(0), start, end);
        XRangeChanged += (_, e) => OnZoomed(this, e);
        Clicked += (_, e) => ClickPane(0, e);
    }

    // How near the line of an identification, in pixels, a click must be to show its spectrum, when no chromatogram is as near
    private const double ID_CLICK_RADIUS = 3;
    // How near a chromatogram, in pixels, a click must be to show the scan it was extracted from
    private const double CLICK_RADIUS = 10;

    /// <summary>Raised when the user clicks a point of a chromatogram, with the scan it was extracted from.</summary>
    public event Action<ChromatogramScan>? ScanClicked;

    /// <summary>Raised when the user clicks the line of an identification, with its file and time.</summary>
    public event Action<MsDataFileUri, double>? SpectrumPicked;

    /// <summary>
    /// A peak chosen by its label: the precursor, the transition it is labeled on, the replicate and its file, and
    /// the time to find the peak at.
    /// </summary>
    public sealed record PeakPick(IdentityPath PrecursorPath, Identity? TransitionId, string ReplicateName, MsDataFileUri FilePath,
                                  double Time);

    /// <summary>Raised when the user clicks the label of a peak, to integrate that peak.</summary>
    public event Action<PeakPick>? PeakPicked;

    /// <summary>
    /// Picks the peak labeled nearest a time, as a click on its label would, and returns whether there is one.
    /// </summary>
    public bool PickPeak(double time)
    {
        if (_chromatograms?.Status != ReplicateChromatograms.GraphStatus.Ok)
            return false;
        var nearest = _chromatograms.Curves.SelectMany(curve => curve.PeakLabels.Select(label => new LabeledPeak(curve, label)))
            .MinBy(peak => Math.Abs(peak.Label.Time - time));
        if (nearest == null)
            return false;
        RequestPick(nearest);
        return true;
    }

    // A label of a peak and the curve it is on
    private sealed record LabeledPeak(ChromatogramCurve Curve, ChromatogramPeakLabel Label);

    private void RequestPick(LabeledPeak peak)
    {
        PeakPicked?.Invoke(new PeakPick(peak.Curve.IdentityPath.Parent, peak.Curve.IdentityPath.Child, _chromatograms!.ReplicateName,
                                        _chromatograms.FilePath, _chromatograms.GetPickTime(peak.Curve, peak.Label)));
    }

    private void ClickPane(int paneIndex, PlotClickedEventArgs e)
    {
        PlotView pane = paneIndex == 0 ? this : _lowerPanes[paneIndex - 1];
        if (pane.Plot.GetPlottables().OfType<AnnotationPlot>().Select(annotations => annotations.FindTag(e.X, e.Y))
                .OfType<LabeledPeak>().FirstOrDefault() is { } labeledPeak)
        {
            RequestPick(labeledPeak);
            return;
        }
        if (!CanShowScans || paneIndex >= _chromatograms!.Panes.Count)
            return;
        ChromatogramCurve? nearest = null;
        double nearestTime = 0;
        double nearestDistance = CLICK_RADIUS;
        foreach (var curve in _chromatograms.Panes[paneIndex].Curves.Where(curve => curve.Chromatogram != null))
        {
            // The distance to the line between each two points, as a click between points is on the curve too
            for (int i = 1; i < curve.Times.Count; i++)
            {
                double x1 = (curve.Times[i - 1] - e.X) / e.UnitsPerPixelX, x2 = (curve.Times[i] - e.X) / e.UnitsPerPixelX;
                if (x2 < -CLICK_RADIUS || x1 > CLICK_RADIUS)
                    continue;
                double y1 = (curve.Intensities[i - 1] - e.Y) / e.UnitsPerPixelY, y2 = (curve.Intensities[i] - e.Y) / e.UnitsPerPixelY;
                double dx = x2 - x1, dy = y2 - y1;
                double lengthSquared = dx * dx + dy * dy;
                double fraction = lengthSquared > 0 ? Math.Clamp(-(x1 * dx + y1 * dy) / lengthSquared, 0, 1) : 0;
                double x = x1 + fraction * dx, y = y1 + fraction * dy;
                double distance = Math.Sqrt(x * x + y * y);
                if (distance > nearestDistance)
                    continue;
                nearest = curve;
                nearestDistance = distance;
                nearestTime = e.X + x * e.UnitsPerPixelX;
            }
        }
        if ((nearest == null || nearestDistance > ID_CLICK_RADIUS) && NearestIdTime(e.X, ID_CLICK_RADIUS * e.UnitsPerPixelX) is { } idTime)
            SpectrumPicked?.Invoke(_chromatograms.FilePath, idTime);
        else if (nearest != null)
            RequestScan(nearest, nearestTime);
    }

    private double? NearestIdTime(double time, double tolerance) =>
        _chromatograms?.RetentionTimes?.IdTimes.Select(idTime => (double?)idTime.Time)
            .Where(idTime => Math.Abs(idTime!.Value - time) <= tolerance)
            .MinBy(idTime => Math.Abs(idTime!.Value - time));

    private bool CanShowScans => _chromatograms?.Status == ReplicateChromatograms.GraphStatus.Ok &&
                                 _chromatograms.Document.Settings.TransitionSettings.FullScan.IsEnabled;

    private void RequestScan(ChromatogramCurve curve, double time)
    {
        if (_chromatograms!.FindScan(curve, time, DocumentPath ?? string.Empty) is { } scan)
            ScanClicked?.Invoke(scan);
    }

    /// <summary>The file of the document shown, beside which its data files are looked for.</summary>
    private string? DocumentPath { get; set; }

    /// <summary>
    /// As GraphChromatogram.ShowFullScan: clicks the chromatogram of the transition at a time, or, for no transition,
    /// that of the transition most intense then. False when none shown spans the time or can show a scan.
    /// </summary>
    public bool ClickTime(double time, Identity? transitionId)
    {
        if (!CanShowScans)
            return false;
        var curve = _chromatograms!.Curves
            .Where(c => c.Chromatogram != null && (transitionId == null || ReferenceEquals(c.IdentityPath.Child, transitionId)))
            .Where(c => c.Times.Count > 0 && c.Times[0] <= time && time <= c.Times[^1])
            .MaxBy(c => IntensityAt(c, time));
        if (curve == null)
            return false;
        RequestScan(curve, time);
        return true;
    }

    /// <summary>
    /// A change of the integrated peak of the precursors shown, in a replicate's file: the peak's new start and
    /// end times, or none of either to remove the peak.
    /// </summary>
    public sealed record PeakChange(IReadOnlyList<IdentityPath> PrecursorPaths, string ReplicateName, MsDataFileUri FilePath,
                                    double? StartTime, double? EndTime);

    /// <summary>The name of the replicate whose chromatograms the graph shows, as GraphChromatogram.NameSet.</summary>
    public string ReplicateName { get; set; } = string.Empty;

    /// <summary>Raised when the user changes or removes the integrated peak of the precursors shown.</summary>
    public event Action<PeakChange>? PeakChangeRequested;

    /// <summary>Raised to apply the peak shown to the other replicates, all of them or, when true, those after it.</summary>
    public event Action<bool>? ApplyPeakRequested;

    /// <summary>The file whose chromatograms the graph shows, or null when it shows none.</summary>
    public MsDataFileUri? FilePath => _chromatograms?.Status == ReplicateChromatograms.GraphStatus.Ok ? _chromatograms.FilePath : null;

    private void RequestPeakChange(IReadOnlyList<IdentityPath> precursorPaths, double? startTime, double? endTime)
    {
        if (_chromatograms is { Status: ReplicateChromatograms.GraphStatus.Ok } chromatograms && precursorPaths.Count > 0)
        {
            PeakChangeRequested?.Invoke(new PeakChange(precursorPaths, chromatograms.ReplicateName,
                                                       chromatograms.FilePath, startTime, endTime));
        }
    }

    // The precursors whose peak a change in the pane changes: all those shown, unless the graph is split
    private IReadOnlyList<IdentityPath> GetPrecursorPaths(int paneIndex)
    {
        if (_chromatograms?.Status != ReplicateChromatograms.GraphStatus.Ok)
            return Array.Empty<IdentityPath>();
        if (_chromatograms.Panes.Count <= 1)
            return _chromatograms.PrecursorPaths;
        return paneIndex < _chromatograms.Panes.Count ? _chromatograms.Panes[paneIndex].PrecursorPaths : Array.Empty<IdentityPath>();
    }

    private void OnZoomed(PlotView source, XRangeChangedEventArgs e)
    {
        FollowZoom(source, e);
        Zoomed?.Invoke(this, e);
    }

    /// <summary>Raised when the user zooms the graph, for the graphs whose zooming is synchronized with it.</summary>
    public event Action<ChromatogramView, XRangeChangedEventArgs>? Zoomed;

    /// <summary>
    /// Zooms as another graph was zoomed. With Auto-scale Y-axis off, it shows the intensities the other shows too, so
    /// the heights of their peaks can be compared.
    /// </summary>
    public void SynchronizeZoom(ChromatogramView source, XRangeChangedEventArgs e)
    {
        _sharedIntensityMax = Settings.Default.LockYChrom ? null : source.GetZoom().Top;
        SetSharedIntensities();
        FollowZoom(null, e);
    }

    // As ChromGraphItem.COLOR_IMPUTED_PEAK_SHADE
    private static readonly AvaloniaColor IMPUTED_PEAK_COLOR = new(30, 34, 139, 34);
    // As ChromGraphItem.COLOR_ORIGINAL_PEAK_SHADE
    private static readonly AvaloniaColor ORIGINAL_PEAK_COLOR = new(30, 138, 43, 226);
    // As ChromGraphItem.AddPeakRawTimes: how far down the graph the marks begin, which end at the bottom
    private const double RAW_TIME_TOP = 0.95;

    private double? _sharedIntensityMax;

    private void SetSharedIntensities()
    {
        foreach (var pane in new PlotView[] { this }.Concat(_lowerPanes))
            pane.YAxisMax = _sharedIntensityMax ?? IntensityMaxSetting;
    }

    // As the panes of Skyline's split graph, which zoom together: a zoom in one pane zooms the others the same way
    private void FollowZoom(PlotView? source, XRangeChangedEventArgs e)
    {
        foreach (var pane in new PlotView[] { this }.Concat(_lowerPanes).Where(pane => !ReferenceEquals(pane, source)))
        {
            switch (e.Change)
            {
                case XRangeChange.Zoom:
                    pane.ZoomTo(e.Min, e.Max, e.Remember);
                    break;
                case XRangeChange.Undo:
                    pane.UndoZoom();
                    break;
                case XRangeChange.ShowAll:
                    pane.ShowAll();
                    break;
            }
        }
    }

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, string.Join(@";", state.Selection), ReplicateName, Settings.Default.ShowTransitionGraphs, Settings.Default.ShowQcTraceName,
         Settings.Default.AutoZoomChromatogram, Settings.Default.ShowQuantitativeOnly);

    protected override void Offer(LiveReportState state)
    {
        DocumentPath = state.DocumentPath;
        string selection = string.Join(@";", state.Selection);
        if (_shownSelection != null && selection != _shownSelection)
        {
            ForgetZoom();
            foreach (var pane in _lowerPanes)
                pane.ForgetZoom();
            _sharedIntensityMax = null;
        }
        _shownSelection = selection;
        _chromatograms = new ReplicateChromatograms(state.Document)
        {
            Transitions = CurrentTransitionDisplay,
            Transform = Transform,
            AllIonsExtractor = AllIonsExtractor,
            QcTraceName = Settings.Default.ShowQcTraceName,
            SplitGraph = SplitGraph,
            QuantitativeOnly = Settings.Default.ShowQuantitativeOnly
        };
        int replicateIndex = state.Document.Settings.MeasuredResults?.Chromatograms.ToList()
            .FindIndex(chromatograms => chromatograms.Name == ReplicateName) ?? -1;
        try
        {
            _chromatograms.Calculate(state.Selection.ToList(), replicateIndex);
        }
        // As GraphChromatogram.UpdateGraph: chromatograms that cannot be read, as from a cache an import is
        // still writing, say so in place of the graph until the next change draws it again
        catch (Exception x) when (x is InvalidDataException or IOException or NotSupportedException or
                                      UnauthorizedAccessException or ObjectDisposedException)
        {
            _chromatograms = null;
            SetLowerPaneCount(0);
            ShowMessage(string.Format(CultureInfo.CurrentCulture, "Chromatograms (load failed: {0})", x.Message));
            return;
        }
        if (_chromatograms.Status != ReplicateChromatograms.GraphStatus.Ok)
            SetLowerPaneCount(0);
        switch (_chromatograms.Status)
        {
            case ReplicateChromatograms.GraphStatus.NoResults:
                ShowMessage("The document has no results.");
                return;
            case ReplicateChromatograms.GraphStatus.NoSelection:
                ShowMessage("Select a peptide in the Targets tree to see its chromatograms.");
                return;
            case ReplicateChromatograms.GraphStatus.NotInCache when _chromatograms.AllIonsExtractor.HasValue &&
                                                                     state.Document.Settings.MeasuredResults?.HasAllIonsChromatograms == true:
                // As GraphChromatogram, when the results stored other whole-file chromatograms but not this one
                ShowMessage(_chromatograms.AllIonsExtractor switch
                {
                    ChromExtractor.base_peak => "No base peak chromatogram found",
                    ChromExtractor.qc => "No QC chromatogram found",
                    _ => "No TIC chromatogram found"
                });
                return;
            case ReplicateChromatograms.GraphStatus.NotInCache:
                ShowMessage("No chromatograms of the selection were extracted in " + _chromatograms.ReplicateName + ".");
                return;
        }
        FindImputedPeak(state, replicateIndex);
        Draw(_chromatograms);
    }

    private (SrmDocument Document, IdentityPath PeptidePath)? _imputedPeakKey;
    private ImputedPeak? _imputedPeak;

    /// <summary>
    /// As GraphChromatogram.ShowImputedPeakBounds: finds where the boundaries of the peptide's best scoring peak would be
    /// in this file, on another thread because it may align the retention times of a library's runs, and draws them then.
    /// </summary>
    private void FindImputedPeak(LiveReportState state, int replicateIndex)
    {
        var document = state.Document;
        var peptidePaths = state.Selection.Where(path => path.Length > (int)SrmDocument.Level.Molecules)
            .Select(path => path.GetPathTo((int)SrmDocument.Level.Molecules)).Distinct().ToList();
        if (!ImputedPeak.IsShown(document) || peptidePaths.Count != 1 || _chromatograms!.ShowsPeptides)
        {
            _imputedPeakKey = null;
            _imputedPeak = null;
            return;
        }
        var key = (document, peptidePaths[0]);
        if (_imputedPeakKey is { } current && ReferenceEquals(current.Document, document) && Equals(current.PeptidePath, key.Item2))
            return;
        _imputedPeakKey = key;
        _imputedPeak = null;
        var peptide = (PeptideDocNode)document.FindNode(peptidePaths[0]);
        var chromatogramSet = document.Settings.MeasuredResults.Chromatograms[replicateIndex];
        var filePath = _chromatograms.FilePath;
        Task.Run(() => new PeakBoundaryImputer(document).GetImputedPeakBounds(CancellationToken.None, peptide, chromatogramSet, filePath))
            .ContinueWith(task =>
            {
                if (!Equals(_imputedPeakKey, key) || task.Result == null || _chromatograms == null)
                    return;
                _imputedPeak = task.Result;
                _isExemplaryReplicate = _imputedPeak.IsExemplaryReplicate(chromatogramSet, filePath);
                Draw(_chromatograms);
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private bool _isExemplaryReplicate;

    /// <summary>
    /// Draws the panes, as GraphChromatogram's: the first in this graph, titled with the replicate, the others
    /// in graphs of their own below it, each with its curves, its legend and the peak of its precursors, all
    /// sharing the range Auto-Zoom shows.
    /// </summary>
    private void Draw(ReplicateChromatograms chromatograms)
    {
        var panes = chromatograms.Panes;
        var bestPeakRange = AutoZoomRange(chromatograms);
        Func<(double Min, double Max)>? fullXRange = bestPeakRange.HasValue ? () => bestPeakRange.Value : null;
        SetLowerPaneCount(panes.Count - 1);
        var plot = BeginPlot();
        DrawPane(plot, chromatograms, panes[0]);
        if (!chromatograms.ShowsPeptides)
            ShowLegendAbove(plot);
        plot.Title(_imputedPeak != null && _isExemplaryReplicate
            ? TextUtil.LineSeparate(chromatograms.ReplicateName, "Exemplary Replicate")
            : chromatograms.ReplicateName);
        SetAxes(this, fullXRange);
        ShowPlot();
        for (int i = 0; i < _lowerPanes.Count; i++)
        {
            var lowerPane = _lowerPanes[i];
            lowerPane.Draw(chromatograms, panes[i + 1], fullXRange);
            // A pane added since the graph was zoomed shows the range the others show
            if (!Equals(lowerPane.XRange, XRange))
            {
                if (XRange is { } range)
                    lowerPane.ZoomTo(range.Min, range.Max, false);
                else
                    lowerPane.ShowAll();
            }
        }
    }

    // As GraphChromatogram: the intensity limits of Chromatogram Graph Properties, and the range Auto-Zoom shows
    private void SetAxes(PlotView pane, Func<(double Min, double Max)>? fullXRange)
    {
        pane.FullXRangeProvider = fullXRange;
        pane.YAxisMin = Settings.Default.ChromatogramMinIntensity != 0 ? Settings.Default.ChromatogramMinIntensity : null;
        pane.YAxisMax = _sharedIntensityMax ?? IntensityMaxSetting;
    }

    private static double? IntensityMaxSetting =>
        Settings.Default.ChromatogramMaxIntensity != 0 ? Settings.Default.ChromatogramMaxIntensity : null;

    // Adds or removes panes below this graph's own until there are as many as asked for
    private void SetLowerPaneCount(int count)
    {
        if (count == _lowerPanes.Count)
            return;
        while (_lowerPanes.Count > count)
        {
            Children.Remove(_lowerPanes[^1]);
            _lowerPanes.RemoveAt(_lowerPanes.Count - 1);
        }
        while (_lowerPanes.Count < count)
        {
            var pane = new LowerPane(this, _lowerPanes.Count + 1);
            pane.XAxisDragged += (start, end) => RequestPeakChange(GetPrecursorPaths(pane.PaneIndex), start, end);
            pane.XRangeChanged += (_, e) => OnZoomed(pane, e);
            pane.OptionsChanged += OnOptionsChanged;
            pane.Clicked += (_, e) => ClickPane(pane.PaneIndex, e);
            _lowerPanes.Add(pane);
            Children.Add(pane);
        }
        InvalidateMeasure();
        InvalidateArrange();
    }

    /// <summary>
    /// Stacks the panes of a split graph, each as tall as the others: this graph's own plot, message and gestures
    /// in the top one, and each lower pane in its place below.
    /// </summary>
    protected override Avalonia.Size ArrangeOverride(Avalonia.Size finalSize)
    {
        double paneHeight = finalSize.Height / (_lowerPanes.Count + 1);
        foreach (var child in Children)
        {
            int index = child is LowerPane pane ? pane.PaneIndex : 0;
            child.Arrange(new Avalonia.Rect(0, paneHeight * index, finalSize.Width, paneHeight));
        }
        return finalSize;
    }

    // Draws the pane's curves, its peak's boundaries and the labels at its peaks into the plot
    private void DrawPane(Plot plot, ReplicateChromatograms chromatograms, ChromatogramPane pane)
    {
        var annotations = new List<GraphAnnotation>();
        if (Settings.Default.ShowPeakBoundaries && !chromatograms.ShowsPeptides && pane.PeakStartTime is { } start && pane.PeakEndTime is { } end)
        {
            annotations.Add(new GraphLine(start, 0, start, 1, CoordinateFrame.XDataYFraction, AvaloniaColors.Black,
                                          Dash: LineDash.Dash) { BehindData = true });
            annotations.Add(new GraphLine(end, 0, end, 1, CoordinateFrame.XDataYFraction, AvaloniaColors.Black,
                                          Dash: LineDash.Dash) { BehindData = true });
        }
        if (_imputedPeak?.PeakBounds is { } imputedBounds)
        {
            annotations.Add(new GraphBox(imputedBounds.StartTime, 0, imputedBounds.EndTime, 1, CoordinateFrame.XDataYFraction,
                                         IMPUTED_PEAK_COLOR) { BehindData = true });
        }
        if (Settings.Default.ShowOriginalPeak)
        {
            foreach (var bounds in pane.Curves.Select(curve => curve.OriginalPeakBounds).Where(bounds => bounds != null))
            {
                annotations.Add(new GraphBox(bounds.StartTime, 0, bounds.EndTime, 1, CoordinateFrame.XDataYFraction,
                                             ORIGINAL_PEAK_COLOR) { BehindData = true });
            }
        }
        if (Settings.Default.ChromShowRawTimes)
        {
            foreach (var curve in pane.Curves.Where(curve => curve.RawTimePeak != null))
                AddRawTimes(annotations, curve);
        }
        if (chromatograms.RetentionTimes is { } retentionTimes)
            AddRetentionTimes(annotations, retentionTimes, SelectedIdTime);
        plot.Add.Plottable(new AnnotationPlot(annotations.Where(a => a.BehindData)));
        foreach (var curve in pane.Curves.Where(curve => curve.ShadedPoints != null))
            ShadePeak(plot, curve);

        // The selected curve is drawn on top, but the legend keeps the document's order
        foreach (var curve in pane.Curves.OrderBy(c => c.IsSelected))
        {
            var points = new PlotPoints(curve.Times.Select(t => (double)t).ToArray(),
                                        curve.Intensities.Select(i => (double)i).ToArray());
            plot.Add.Plottable(new CurvePlot(points)
            {
                Color = ToAvalonia(curve.Color),
                LineWidth = curve.IsSelected ? SelectedLineWidth : UnselectedLineWidth,
                IsDotted = !curve.IsQuantitative,
            });
        }
        // Summed peptides are labeled at their peaks, with no legend, as in Skyline
        foreach (var curve in pane.Curves.Where(_ => Settings.Default.ShowChromatogramLegend && !chromatograms.ShowsPeptides))
        {
            plot.Legend.ManualItems.Add(new LegendItem
            {
                LabelText = curve.Label,
                LineColor = Color.FromColor(curve.Color),
                LineWidth = curve.IsSelected ? SelectedLineWidth : UnselectedLineWidth,
            });
        }

        // The tallest peaks are labeled first, and a label that would overlap one already drawn is left out
        foreach (var curve in pane.Curves.Reverse())
        {
            if (curve.LabelTime is { } labelTime)
            {
                annotations.Add(new GraphText(curve.Label, labelTime, IntensityAt(curve, labelTime), CoordinateFrame.Data,
                                              ToAvalonia(curve.Color), APEX_LABEL_FONT_SIZE) { OmitIfOverlapping = true });
            }
        }
        AddPeakLabels(annotations, pane);
        // Curves that are sums of transitions have no labels of their own
        if (!chromatograms.ShowsPeptides && pane.Curves.All(curve => curve.PeakLabels.Count == 0) && pane.PeakApexTime is { } apex)
        {
            double apexHeight = pane.Curves.Select(curve => IntensityAt(curve, apex)).DefaultIfEmpty(0).Max();
            // As ChromGraphItem, with the digits of Chromatogram Graph Properties
            string apexFormat = "F" + Math.Max(0, Settings.Default.ChromatogramDisplayRTDigits);
            annotations.Add(new GraphText(apex.ToString(apexFormat, CultureInfo.CurrentCulture), apex, apexHeight,
                                          CoordinateFrame.Data, AvaloniaColors.Black, APEX_LABEL_FONT_SIZE)
                                          { ClipToPlot = false });
        }
        plot.Add.Plottable(new AnnotationPlot(annotations.Where(a => !a.BehindData)));
        plot.XLabel("Retention Time");
        plot.YLabel(_chromatograms?.ValueTitle ?? "Intensity");
        plot.Axes.Margins(bottom: 0);
    }

    /// <summary>
    /// As ChromGraphItem.AddPeakRawTimes: a mark at each point measured within the peak and how many there are, or a
    /// question mark where the results do not say when the points were measured.
    /// </summary>
    private static void AddRawTimes(List<GraphAnnotation> annotations, ChromatogramCurve curve)
    {
        var rawTimes = curve.Chromatogram.RawTimes;
        bool hasTimes = rawTimes is { Count: > 0 };
        var color = ToAvalonia(ColorScheme.ChromGraphItemSelected);
        double endTime = curve.RawTimePeak.EndRetentionTime;
        int count = 0;
        if (hasTimes)
        {
            foreach (float time in rawTimes!.Where(time => time >= curve.RawTimePeak.StartRetentionTime && time <= endTime))
            {
                annotations.Add(new GraphLine(time, RAW_TIME_TOP, time, 1, CoordinateFrame.XDataYFraction, color, Dash: LineDash.Dash));
                count++;
            }
            if (count == 0)
                return;
        }
        annotations.Add(new GraphText(hasTimes ? " " + count.ToString(CultureInfo.CurrentCulture) : " ?", endTime, RAW_TIME_TOP,
                                      CoordinateFrame.XDataYFraction, color, APEX_LABEL_FONT_SIZE, !hasTimes, TextAnchorX.Left));
    }

    /// <summary>
    /// The labels of the peaks, as ChromGraphItem's: the integrated peak's always, and then, as the user chose, the
    /// others from the tallest down, leaving out those that would cover another.
    /// </summary>
    private static void AddPeakLabels(List<GraphAnnotation> annotations, ChromatogramPane pane)
    {
        string show = Settings.Default.ShowRetentionTimesEnum;
        if (show == RETENTION_TIMES_NONE)
            return;
        var labels = pane.Curves.SelectMany(curve => curve.PeakLabels.Select(label => new LabeledPeak(curve, label)))
            .Where(peak => peak.Label.IsIntegrated || show == RETENTION_TIMES_ALL ||
                           show == RETENTION_TIMES_THRESHOLD && peak.Label.Intensity >= Settings.Default.ShowRetentionTimesThreshold);
        foreach (var peak in labels.OrderByDescending(peak => peak.Label.IsIntegrated).ThenByDescending(peak => peak.Label.Intensity))
        {
            annotations.Add(new GraphText(peak.Label.GetText(), peak.Label.Time, peak.Label.Intensity, CoordinateFrame.Data,
                                          ToAvalonia(peak.Curve.Color), APEX_LABEL_FONT_SIZE)
            {
                OmitIfOverlapping = true, Tag = peak
            });
        }
    }

    // As GraphChromatogram.ShadeGraph: the area of the peak of the curve picked out, and of the background in it
    private static void ShadePeak(Plot plot, ChromatogramCurve curve)
    {
        var times = curve.ShadedPoints.Times.Select(time => (double)time).ToArray();
        var color = ToAvalonia(curve.Color);
        plot.Add.Plottable(new CurvePlot(new PlotPoints(times, curve.ShadedPoints.Intensities.Select(intensity => (double)intensity).ToArray()))
        {
            Color = color,
            FillColor = new AvaloniaColor(PEAK_SHADE_ALPHA, color.R, color.G, color.B)
        });
        if (curve.BackgroundLevel is { } background)
        {
            var intensities = curve.ShadedPoints.Intensities.Select(intensity => (double)Math.Min(intensity, background)).ToArray();
            plot.Add.Plottable(new CurvePlot(new PlotPoints(times, intensities))
            {
                Color = AvaloniaColors.DarkGray,
                LineWidth = 2,
                FillColor = new AvaloniaColor(BACKGROUND_SHADE_ALPHA, 0, 0, 0)
            });
        }
    }

    /// <summary>
    /// As ChromGraphItem.AddAnnotations: the time predicted or given for the peptide, with its window shaded, and the
    /// times it was identified in this file, in others aligned to it and in others which are not.
    /// </summary>
    private static void AddRetentionTimes(List<GraphAnnotation> annotations, RetentionTimeIndicators retentionTimes, double? selectedIdTime)
    {
        double? time = retentionTimes.ExplicitTime?.RetentionTime ?? retentionTimes.PredictedTime;
        if (time is { } expectedTime)
        {
            double window = retentionTimes.ExplicitTime != null
                ? retentionTimes.ExplicitTime.RetentionTimeWindow ?? 0
                : retentionTimes.PredictedWindow;
            if (window > 0)
            {
                annotations.Add(new GraphBox(expectedTime - window / 2, 0, expectedTime + window / 2, 1,
                                             CoordinateFrame.XDataYFraction, AvaloniaColors.LightGoldenrodYellow) { BehindData = true });
            }
        }
        foreach (double unalignedTime in retentionTimes.UnalignedIdTimes)
            annotations.Add(TimeLine(unalignedTime, AvaloniaColors.Cyan));
        foreach (double alignedTime in retentionTimes.AlignedIdTimes)
            annotations.Add(TimeLine(alignedTime, AvaloniaColors.LightBlue));
        foreach (var idTime in retentionTimes.IdTimes)
        {
            // As ChromGraphItem.COLOR_MSMSID_TIME, or red for the spectrum the Library Match view shows
            var color = selectedIdTime is { } selected && Equals((float)selected, (float)idTime.Time) ? AvaloniaColors.Red : AvaloniaColors.Navy;
            AddLabeledTime(annotations, idTime.Time, ("ID " + idTime.PrecursorDescription).TrimEnd(), color);
        }
        if (time.HasValue)
            AddLabeledTime(annotations, time.Value, retentionTimes.ExplicitTime != null ? "Explicit" : "Predicted", AvaloniaColors.Gray);
    }

    private static GraphLine TimeLine(double time, AvaloniaColor color) =>
        new(time, 0, time, 1, CoordinateFrame.XDataYFraction, color) { BehindData = true };

    // The label covers the top of its line, and is left out where it would cover another
    private static void AddLabeledTime(List<GraphAnnotation> annotations, double time, string label, AvaloniaColor color)
    {
        annotations.Add(TimeLine(time, color));
        if (Settings.Default.ShowRetentionTimesEnum == RETENTION_TIMES_NONE)
            return;
        annotations.Add(new GraphText(label + "\n" + time.ToString("F01", CultureInfo.CurrentCulture), time, 0,
                                      CoordinateFrame.XDataYFraction, color, APEX_LABEL_FONT_SIZE,
                                      AnchorY: TextAnchorY.Top, WhiteBackground: true) { BehindData = true, OmitIfOverlapping = true });
    }

    /// <summary>
    /// As GraphHelper.AutoZoomChromatograms: the range Auto-Zoom shows. Retention Time Window shows two thirds of
    /// the predictor's time window on each side of the predicted time; Both widens the best peak to include that
    /// window. Without a predicted time, Retention Time Window shows everything and Both zooms as Best Peak.
    /// </summary>
    private static (double Min, double Max)? AutoZoomRange(ReplicateChromatograms chromatograms)
    {
        string autoZoom = Settings.Default.AutoZoomChromatogram;
        if (autoZoom != AUTO_ZOOM_WINDOW && autoZoom != AUTO_ZOOM_BOTH)
            return BestPeakRange(chromatograms);
        var predicted = PredictedRetentionTime(chromatograms);
        if (predicted == null)
            return autoZoom == AUTO_ZOOM_BOTH ? BestPeakRange(chromatograms) : null;
        var (predictedTime, window) = predicted.Value;
        double windowHalf = window * 2 / 3;
        if (autoZoom == AUTO_ZOOM_WINDOW || chromatograms.PeakStartTime is not { } start || chromatograms.PeakEndTime is not { } end)
            return (predictedTime - windowHalf, predictedTime + windowHalf);
        // Room for the peak, which may be much narrower than the window
        start -= windowHalf / 8;
        end += windowHalf / 8;
        return (Math.Min(start, predictedTime - windowHalf), Math.Max(end, predictedTime + windowHalf));
    }

    // The predicted time and the predictor's time window, when retention time predictions are shown
    private static (double Time, double Window)? PredictedRetentionTime(ReplicateChromatograms chromatograms)
    {
        return chromatograms.RetentionTimes is { PredictedTime: { } time, PredictedWindow: > 0 and var window } ? (time, window) : null;
    }

    /// <summary>
    /// As View > Auto-Zoom > Best Peak in Skyline (GraphHelper.ZoomToPeaks): the integrated peak, widened to
    /// the chromatogram graphs' time range, as a multiple of the peak's width or in minutes, or null to show the
    /// whole chromatogram. Without a predicted retention time, Both zooms as Best Peak does.
    /// </summary>
    private static (double Min, double Max)? BestPeakRange(ReplicateChromatograms chromatograms)
    {
        string autoZoom = Settings.Default.AutoZoomChromatogram;
        if (autoZoom != AUTO_ZOOM_PEAK && autoZoom != AUTO_ZOOM_BOTH ||
            chromatograms.PeakStartTime is not { } start || chromatograms.PeakEndTime is not { } end)
        {
            return null;
        }
        double timeRange = Settings.Default.ChromatogramTimeRange;
        if (end > start && (timeRange == 0 || Settings.Default.ChromatogramTimeRangeRelative))
        {
            double multiplier = timeRange != 0 ? timeRange : DEFAULT_PEAK_RELATIVE_WINDOW;
            double widen = (end - start) * (multiplier - 1) / 2;
            return (start - widen, end + widen);
        }
        double middle = (start + end) / 2;
        return (middle - timeRange / 2, middle + timeRange / 2);
    }

    // The curve's intensity at the scan nearest the time
    private static double IntensityAt(ChromatogramCurve curve, double time)
    {
        if (curve.Times.Count == 0)
            return 0;
        int nearest = 0;
        for (int i = 1; i < curve.Times.Count; i++)
        {
            if (Math.Abs(curve.Times[i] - time) < Math.Abs(curve.Times[nearest] - time))
                nearest = i;
        }
        return curve.Intensities[nearest];
    }

    private static AvaloniaColor ToAvalonia(System.Drawing.Color color) =>
        AvaloniaColor.FromArgb(color.A, color.R, color.G, color.B);

    protected override void AddOptions(IList<MenuItem> options) => AddPaneOptions(options, 0);

    /// <summary>
    /// The context menu's options for a pane: Apply Peak and Remove Peak for the precursors the pane shows, when
    /// they have a peak, as GraphChromatogram offers them for the pane clicked, and the graph's own options.
    /// </summary>
    private void AddPaneOptions(IList<MenuItem> options, int paneIndex)
    {
        if (_chromatograms == null)
            return;
        var precursorPaths = GetPrecursorPaths(paneIndex);
        var pane = paneIndex < _chromatograms.Panes.Count ? _chromatograms.Panes[paneIndex] : null;
        if (precursorPaths.Count > 0 && pane?.PeakStartTime != null)
        {
            // As the Apply Peak and Remove Peak items of GraphChromatogram's context menu
            var applyAll = new MenuItem { Header = "Apply Peak to All" };
            applyAll.Click += (_, _) => ApplyPeakRequested?.Invoke(false);
            options.Add(applyAll);
            var applySubsequent = new MenuItem { Header = "Apply Peak to Subsequent" };
            applySubsequent.Click += (_, _) => ApplyPeakRequested?.Invoke(true);
            options.Add(applySubsequent);
            var removePeak = new MenuItem { Header = "Remove Peak" };
            removePeak.Click += (_, _) => RequestPeakChange(precursorPaths, null, null);
            options.Add(removePeak);
        }
        options.Add(OptionItem("Legend", Settings.Default.ShowChromatogramLegend, show => Settings.Default.ShowChromatogramLegend = show));
        var fullScan = _chromatograms.Document.Settings.TransitionSettings.FullScan;
        if (fullScan.IsEnabled && (fullScan.IsHighResPrecursor || fullScan.IsHighResProduct))
            options.Add(OptionItem("Mass Error", Settings.Default.ShowMassError, show => Settings.Default.ShowMassError = show));
        options.Add(OptionItem("Peak Boundaries", Settings.Default.ShowPeakBoundaries, show => Settings.Default.ShowPeakBoundaries = show));
        options.Add(OptionItem("Original Peak", Settings.Default.ShowOriginalPeak, show => Settings.Default.ShowOriginalPeak = show));
        options.Add(OptionItem("Exemplary Peak", ImputedPeak.IsShown(_chromatograms.Document),
            show => Settings.Default.ShowExemplaryPeakBounds = show));
        options.Add(PeakTimesMenu());
        AddRetentionTimeOptions(options, _chromatograms.Document.Settings);
        options.Add(ChromatogramTransitionsMenu(_chromatograms.Document));
        // As ChromatogramContextMenu's transformChromContextMenuItem
        var transform = new MenuItem { Header = "Transform" };
        foreach (var (header, choice) in new[]
                 {
                     ("None", TransformChrom.raw),
                     ("Interpolated", TransformChrom.interpolated),
                     ("Second Derivative", TransformChrom.craw2d),
                     ("Savitzky-Golay Smoothing", TransformChrom.savitzky_golay),
                 })
        {
            transform.Items.Add(ChoiceItem(header, Transform == choice,
                () => Settings.Default.TransformTypeChromatogram = choice.ToString()));
        }
        options.Add(transform);
        options.Add(OptionItem("Auto-scale Y-axis", Settings.Default.LockYChrom, locked =>
        {
            Settings.Default.LockYChrom = locked;
            if (locked)
                _sharedIntensityMax = null;
        }));
        options.Add(AutoZoomMenu());
        options.Add(OptionItem("Synchronize Zooming", Settings.Default.AutoZoomAllChromatograms,
            synchronize => Settings.Default.AutoZoomAllChromatograms = synchronize));
    }

    /// <summary>As ChromatogramContextMenu's Auto-zoom X-axis, whose last two choices need a retention time predictor.</summary>
    private MenuItem AutoZoomMenu()
    {
        var autoZoom = new MenuItem { Header = "Auto-zoom X-axis" };
        bool hasRt = _chromatograms!.Document.Settings.PeptideSettings.Prediction.RetentionTime != null;
        foreach (var (header, choice, needsRt) in new[]
                 {
                     ("None", AUTO_ZOOM_NONE, false),
                     ("Best Peak", AUTO_ZOOM_PEAK, false),
                     ("Retention Time Window", AUTO_ZOOM_WINDOW, true),
                     ("Both", AUTO_ZOOM_BOTH, true),
                 })
        {
            var item = ChoiceItem(header, Settings.Default.AutoZoomChromatogram == choice, () => Settings.Default.AutoZoomChromatogram = choice);
            item.IsEnabled = !needsRt || hasRt;
            autoZoom.Items.Add(item);
        }
        return autoZoom;
    }

    /// <summary>As ChromatogramContextMenu's Retention Times: which peaks are labeled.</summary>
    private MenuItem PeakTimesMenu()
    {
        var peakTimes = new MenuItem { Header = "Retention Times" };
        foreach (var (header, choice) in new[]
                 {
                     ("All", RETENTION_TIMES_ALL),
                     ("Best Peak", RETENTION_TIMES_BEST),
                     ("None", RETENTION_TIMES_NONE)
                 })
        {
            peakTimes.Items.Add(ChoiceItem(header, Settings.Default.ShowRetentionTimesEnum == choice,
                () => Settings.Default.ShowRetentionTimesEnum = choice));
        }
        var threshold = new MenuItem
        {
            Header = "Above Threshold...", ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = Settings.Default.ShowRetentionTimesEnum == RETENTION_TIMES_THRESHOLD
        };
        threshold.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner && await new ChromatogramRTThresholdDlg().ShowDialog<bool>(owner))
                OnOptionsChanged();
        };
        // As ChromatogramContextMenu's, where None is the last of the choices of peaks
        peakTimes.Items.Insert(peakTimes.Items.Count - 1, threshold);
        peakTimes.Items.Add(new Separator());
        peakTimes.Items.Add(OptionItem("Show Raw Times", Settings.Default.ChromShowRawTimes, show => Settings.Default.ChromShowRawTimes = show));
        return peakTimes;
    }

    /// <summary>As ChromatogramContextMenu's Retention Time Prediction and Peptide ID Times, for a document that has them.</summary>
    private void AddRetentionTimeOptions(IList<MenuItem> options, SrmSettings settings)
    {
        if (settings.PeptideSettings.Prediction.RetentionTime != null)
        {
            options.Add(OptionItem("Retention Time Prediction", Settings.Default.ShowRetentionTimePred,
                show => Settings.Default.ShowRetentionTimePred = show));
        }
        var choices = new List<MenuItem>();
        var libraries = settings.PeptideSettings.Libraries;
        if (libraries.HasLibraries && (settings.TransitionSettings.FullScan.IsEnabled || libraries.HasMidasLibrary))
        {
            choices.Add(OptionItem("Matching", Settings.Default.ShowPeptideIdTimes,
                show => Settings.Default.ShowPeptideIdTimes = show));
        }
        if (settings.HasAlignedTimes())
        {
            choices.Add(OptionItem("Aligned", Settings.Default.ShowAlignedPeptideIdTimes,
                show => Settings.Default.ShowAlignedPeptideIdTimes = show));
        }
        if (settings.HasUnalignedTimes())
        {
            choices.Add(OptionItem("From Other Runs", Settings.Default.ShowUnalignedPeptideIdTimes,
                show => Settings.Default.ShowUnalignedPeptideIdTimes = show));
        }
        if (choices.Count == 0)
            return;
        var idTimes = new MenuItem { Header = "Peptide ID Times" };
        idTimes.Items.Add(OptionItem("None", choices.All(choice => !choice.IsChecked), _ =>
        {
            Settings.Default.ShowPeptideIdTimes = false;
            Settings.Default.ShowAlignedPeptideIdTimes = false;
            Settings.Default.ShowUnalignedPeptideIdTimes = false;
        }));
        foreach (var choice in choices)
            idTimes.Items.Add(choice);
        options.Add(idTimes);
    }

    /// <summary>
    /// As ChromatogramContextMenu's Transitions: the shared choices; where the results stored whole-file
    /// chromatograms, Base Peak and TIC, which show the replicate's base peak or total ion current chromatogram;
    /// and Split Graph.
    /// </summary>
    private MenuItem ChromatogramTransitionsMenu(SrmDocument document)
    {
        var transitions = TransitionsMenu(document);
        if (document.Settings.HasResults && document.Settings.MeasuredResults.HasAllIonsChromatograms)
        {
            var extractor = AllIonsExtractor;
            if (extractor.HasValue)
            {
                // A whole-file chromatogram is shown, so none of the transition choices is
                foreach (var item in transitions.Items.OfType<MenuItem>())
                    item.IsChecked = false;
            }
            transitions.Items.Add(new Separator());
            transitions.Items.Add(ChoiceItem("Base Peak", extractor == ChromExtractor.base_peak,
                () => Settings.Default.ShowTransitionGraphs = DISPLAY_BASE_PEAK));
            transitions.Items.Add(ChoiceItem("TIC", extractor == ChromExtractor.summed,
                () => Settings.Default.ShowTransitionGraphs = DISPLAY_TIC));
            var qcTraces = new MenuItem { Header = "QC" };
            foreach (string traceName in document.Settings.MeasuredResults.QcTraceNames)
                qcTraces.Items.Add(ChoiceItem(traceName, IsQcTraceShown(traceName), () => ShowQcTrace(traceName)));
            if (qcTraces.Items.Count > 0)
                transitions.Items.Add(qcTraces);
        }
        transitions.Items.Add(new Separator());
        transitions.Items.Add(OptionItem("Only Quantitative", Settings.Default.ShowQuantitativeOnly,
            show => Settings.Default.ShowQuantitativeOnly = show));
        transitions.Items.Add(OptionItem("Split Graph", SplitGraph, split => SplitGraph = split));
        return transitions;
    }

    // The legend is made by hand, so the curves are named from what it names, in its order
    protected override IList<GraphCurveInfo> DescribeCurves() => DescribePaneCurves(0);

    /// <summary>What each pane shows, top to bottom, when Split Graph divides the graph among several.</summary>
    public override IList<GraphPaneInfo> DescribePanes()
    {
        var panes = base.DescribePanes();
        if (panes.Count == 0)
            return panes;
        foreach (var lowerPane in _lowerPanes)
        {
            foreach (var paneInfo in lowerPane.DescribePanes())
                panes.Add(paneInfo);
        }
        return panes;
    }

    private IList<GraphCurveInfo> DescribePaneCurves(int paneIndex)
    {
        if (_chromatograms?.Status != ReplicateChromatograms.GraphStatus.Ok || paneIndex >= _chromatograms.Panes.Count)
            return new List<GraphCurveInfo>();
        return _chromatograms.Panes[paneIndex].Curves.Select(curve => new GraphCurveInfo
        {
            Label = curve.Label,
            X = curve.Times.Select(time => (double)time).ToList(),
            Y = curve.Intensities.Select(intensity => (double)intensity).ToList()
        }).ToList();
    }

    protected override void WriteData(TextWriter writer)
    {
        if (_chromatograms?.Status != ReplicateChromatograms.GraphStatus.Ok)
            return;
        writer.WriteLine("Curve\tRetention Time\tIntensity");
        foreach (var curve in _chromatograms.Curves)
        {
            for (int i = 0; i < curve.Times.Count; i++)
            {
                writer.WriteLine(string.Join("\t", curve.Label,
                    curve.Times[i].ToString(CultureInfo.CurrentCulture),
                    curve.Intensities[i].ToString(CultureInfo.CurrentCulture)));
            }
        }
    }

    /// <summary>
    /// A pane of a split chromatogram graph below the graph's first, as GraphChromatogram's other panes: drawn,
    /// zoomed and integrated as the first pane is, with the graph's context menu, for the precursors it shows.
    /// </summary>
    private sealed class LowerPane : GraphView
    {
        private readonly ChromatogramView _owner;

        public LowerPane(ChromatogramView owner, int paneIndex)
        {
            _owner = owner;
            PaneIndex = paneIndex;
            FitYToVisibleCurves = true;
        }

        /// <summary>Where the pane is in the graph, counting the graph's own pane as 0.</summary>
        public int PaneIndex { get; }

        protected override float FontSizeSetting => Settings.Default.ChromatogramFontSize;

        protected override Window CreatePropertiesDlg() => new ChromChartPropertyDlg();

        public void Draw(ReplicateChromatograms chromatograms, ChromatogramPane pane, Func<(double Min, double Max)>? fullXRange)
        {
            var plot = BeginPlot();
            _owner.DrawPane(plot, chromatograms, pane);
            if (!chromatograms.ShowsPeptides)
                ShowLegendAbove(plot);
            _owner.SetAxes(this, fullXRange);
            ShowPlot();
        }

        protected override void AddOptions(IList<MenuItem> options) => _owner.AddPaneOptions(options, PaneIndex);

        protected override IList<GraphCurveInfo> DescribeCurves() => _owner.DescribePaneCurves(PaneIndex);

        // The graph that holds the pane follows the document and writes its data
        protected override object OfferKey(LiveReportState state) => PaneIndex;

        protected override void Offer(LiveReportState state)
        {
        }

        protected override void WriteData(TextWriter writer)
        {
        }
    }
}

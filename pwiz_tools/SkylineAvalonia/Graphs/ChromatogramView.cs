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
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Ui;
using pwiz.Skyline.Util;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;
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
        Settings.Default.ShowTransitionGraphs);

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
    private const string DISPLAY_BASE_PEAK = "base_peak";
    private const string DISPLAY_TIC = "tic";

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
                default:
                    return null;
            }
        }
    }

    protected override Window CreatePropertiesDlg() => new ChromChartPropertyDlg();
    // The selection last shown: a zoom is kept for another replicate, but not for other targets
    private string? _shownSelection;

    public ChromatogramView()
    {
        FitYToVisibleCurves = true;
        // As GraphChromatogram: a drag beneath the X axis integrates the peak between the times dragged across
        XAxisDragged += (start, end) => RequestPeakChange(start, end);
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

    private void RequestPeakChange(double? startTime, double? endTime)
    {
        if (_chromatograms is { Status: ReplicateChromatograms.GraphStatus.Ok, PrecursorPaths.Count: > 0 } chromatograms)
        {
            PeakChangeRequested?.Invoke(new PeakChange(chromatograms.PrecursorPaths, chromatograms.ReplicateName,
                                                       chromatograms.FilePath, startTime, endTime));
        }
    }

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, string.Join(@";", state.Selection), ReplicateName, Settings.Default.ShowTransitionGraphs,
         Settings.Default.AutoZoomChromatogram);

    protected override void Offer(LiveReportState state)
    {
        string selection = string.Join(@";", state.Selection);
        if (_shownSelection != null && selection != _shownSelection)
            ForgetZoom();
        _shownSelection = selection;
        _chromatograms = new ReplicateChromatograms(state.Document)
        {
            Transitions = CurrentTransitionDisplay,
            Transform = Transform,
            AllIonsExtractor = AllIonsExtractor
        };
        int replicateIndex = state.Document.Settings.MeasuredResults?.Chromatograms.ToList()
            .FindIndex(chromatograms => chromatograms.Name == ReplicateName) ?? -1;
        _chromatograms.Calculate(state.Selection.ToList(), replicateIndex);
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
                ShowMessage(_chromatograms.AllIonsExtractor == ChromExtractor.base_peak
                    ? "No base peak chromatogram found"
                    : "No TIC chromatogram found");
                return;
            case ReplicateChromatograms.GraphStatus.NotInCache:
                ShowMessage("No chromatograms of the selection were extracted in " + _chromatograms.ReplicateName + ".");
                return;
        }
        Draw(_chromatograms);
    }

    private void Draw(ReplicateChromatograms chromatograms)
    {
        var plot = BeginPlot();
        var annotations = new List<GraphAnnotation>();
        if (!chromatograms.ShowsPeptides && chromatograms.PeakStartTime is { } start && chromatograms.PeakEndTime is { } end)
        {
            annotations.Add(new GraphLine(start, 0, start, 1, CoordinateFrame.XDataYFraction, AvaloniaColors.Black,
                                          Dash: LineDash.Dash) { BehindData = true });
            annotations.Add(new GraphLine(end, 0, end, 1, CoordinateFrame.XDataYFraction, AvaloniaColors.Black,
                                          Dash: LineDash.Dash) { BehindData = true });
        }
        plot.Add.Plottable(new AnnotationPlot(annotations.Where(a => a.BehindData)));

        // The selected curve is drawn on top, but the legend keeps the document's order
        foreach (var curve in chromatograms.Curves.OrderBy(c => c.IsSelected))
        {
            var points = new PlotPoints(curve.Times.Select(t => (double)t).ToArray(),
                                        curve.Intensities.Select(i => (double)i).ToArray());
            plot.Add.Plottable(new CurvePlot(points)
            {
                Color = ToAvalonia(curve.Color),
                LineWidth = curve.IsSelected ? SelectedLineWidth : UnselectedLineWidth,
            });
        }
        // Summed peptides are labeled at their peaks, with no legend, as in Skyline
        foreach (var curve in chromatograms.Curves.Where(c => !chromatograms.ShowsPeptides))
        {
            plot.Legend.ManualItems.Add(new LegendItem
            {
                LabelText = curve.Label,
                LineColor = Color.FromColor(curve.Color),
                LineWidth = curve.IsSelected ? SelectedLineWidth : UnselectedLineWidth,
            });
        }

        // The tallest peaks are labeled first, and a label that would overlap one already drawn is left out
        foreach (var curve in chromatograms.Curves.Reverse())
        {
            if (curve.LabelTime is { } labelTime)
            {
                annotations.Add(new GraphText(curve.Label, labelTime, IntensityAt(curve, labelTime), CoordinateFrame.Data,
                                              ToAvalonia(curve.Color), APEX_LABEL_FONT_SIZE) { OmitIfOverlapping = true });
            }
        }
        if (!chromatograms.ShowsPeptides && chromatograms.PeakApexTime is { } apex)
        {
            double apexHeight = chromatograms.Curves.Select(curve => IntensityAt(curve, apex)).DefaultIfEmpty(0).Max();
            // As ChromGraphItem, with the digits of Chromatogram Graph Properties
            string apexFormat = "F" + Math.Max(0, Settings.Default.ChromatogramDisplayRTDigits);
            annotations.Add(new GraphText(apex.ToString(apexFormat, CultureInfo.CurrentCulture), apex, apexHeight,
                                          CoordinateFrame.Data, AvaloniaColors.Black, APEX_LABEL_FONT_SIZE)
                                          { ClipToPlot = false });
        }
        plot.Add.Plottable(new AnnotationPlot(annotations.Where(a => !a.BehindData)));

        if (!chromatograms.ShowsPeptides)
            ShowLegendAbove(plot);
        plot.Title(chromatograms.ReplicateName);
        plot.XLabel("Retention Time");
        plot.YLabel("Intensity");
        plot.Axes.Margins(bottom: 0);
        var bestPeakRange = AutoZoomRange(chromatograms);
        FullXRangeProvider = bestPeakRange.HasValue ? () => bestPeakRange.Value : null;
        // As GraphChromatogram: the intensity limits of Chromatogram Graph Properties
        YAxisMin = Settings.Default.ChromatogramMinIntensity != 0 ? Settings.Default.ChromatogramMinIntensity : null;
        YAxisMax = Settings.Default.ChromatogramMaxIntensity != 0 ? Settings.Default.ChromatogramMaxIntensity : null;
        ShowPlot();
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

    // As GraphChromatogram.SetRetentionTimePredictedIndicator: the predicted time of the first precursor's peptide
    // in the file shown, and the predictor's time window, when retention time predictions are shown
    private static (double Time, double Window)? PredictedRetentionTime(ReplicateChromatograms chromatograms)
    {
        var settings = chromatograms.Document.Settings;
        var regression = settings.PeptideSettings.Prediction.RetentionTime;
        if (regression == null || !Settings.Default.ShowRetentionTimePred || chromatograms.PrecursorPaths.Count == 0 ||
            !settings.HasResults || chromatograms.FilePath == null)
        {
            return null;
        }
        if (chromatograms.Document.FindNode(chromatograms.PrecursorPaths[0].Parent) is not PeptideDocNode peptide)
            return null;
        if (!settings.MeasuredResults.TryGetChromatogramSet(chromatograms.ReplicateName, out var chromatogramSet, out _))
            return null;
        var modifiedSequence = settings.GetModifiedSequence(peptide.SourceUnmodifiedTarget, IsotopeLabelType.light, peptide.ExplicitMods);
        var fileId = chromatogramSet.FindFile(chromatograms.FilePath);
        var predictedTime = regression.GetRetentionTime(modifiedSequence, fileId);
        if (predictedTime == null || regression.TimeWindow <= 0)
            return null;
        return (predictedTime.Value, regression.TimeWindow);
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

    protected override void AddOptions(IList<MenuItem> options)
    {
        if (_chromatograms == null)
            return;
        if (_chromatograms is { Status: ReplicateChromatograms.GraphStatus.Ok, PrecursorPaths.Count: > 0, PeakStartTime: not null })
        {
            // As the Apply Peak and Remove Peak items of GraphChromatogram's context menu
            var applyAll = new MenuItem { Header = "Apply Peak to All" };
            applyAll.Click += (_, _) => ApplyPeakRequested?.Invoke(false);
            options.Add(applyAll);
            var applySubsequent = new MenuItem { Header = "Apply Peak to Subsequent" };
            applySubsequent.Click += (_, _) => ApplyPeakRequested?.Invoke(true);
            options.Add(applySubsequent);
            var removePeak = new MenuItem { Header = "Remove Peak" };
            removePeak.Click += (_, _) => RequestPeakChange(null, null);
            options.Add(removePeak);
        }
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
    }

    /// <summary>
    /// As ChromatogramContextMenu's Transitions: the shared choices and, where the results stored whole-file
    /// chromatograms, Base Peak and TIC, which show the replicate's base peak or total ion current chromatogram.
    /// </summary>
    private MenuItem ChromatogramTransitionsMenu(SrmDocument document)
    {
        var transitions = TransitionsMenu(document);
        if (!document.Settings.HasResults || !document.Settings.MeasuredResults.HasAllIonsChromatograms)
            return transitions;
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
        return transitions;
    }

    // The legend is made by hand, so the curves are named from what it names, in its order
    protected override IList<GraphCurveInfo> DescribeCurves()
    {
        if (_chromatograms?.Status != ReplicateChromatograms.GraphStatus.Ok)
            return new List<GraphCurveInfo>();
        return _chromatograms.Curves.Select(curve => new GraphCurveInfo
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
}

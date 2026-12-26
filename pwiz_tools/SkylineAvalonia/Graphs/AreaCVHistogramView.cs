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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;
using SkylineCoreResources = pwiz.Skyline.SkylineResources;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// The Peak Areas CV graphs, which show the coefficients of variation of the peptides' peak
/// areas across the replicates, with the median CV and the CV cutoff marked. Their choices are
/// Skyline's and are kept in the same settings.
/// </summary>
internal abstract class AreaCVView : GraphView
{
    // The persisted name of the WinForms PointsTypePeakArea.decoys, which shows the decoys' CVs
    private const string POINTS_TYPE_DECOYS = "decoys";
    // A CV needs a peak area in at least this many replicates, as in Skyline
    private const int MINIMUM_DETECTIONS = 2;
    // The bin widths offered, in percent
    private static readonly double[] BIN_WIDTHS = { 0.5, 1.0, 1.5, 2.0 };

    // As AreaGraphController.GroupByGroup and GroupByAnnotation, shared by the CV graphs: the replicates whose areas
    // the CVs are of, all of them, those of one value, or for no value each value on its own
    private static string? _groupBy;
    private static object? _groupByAnnotation;

    private SrmDocument? _document;
    private ISkylineDocumentWindow? _skylineWindow;

    protected AreaCVGraphData? Data { get; private set; }
    /// <summary>What a CV is multiplied by to be shown: 100 for percentages, 1 for decimals.</summary>
    protected double Factor { get; private set; }

    protected abstract GraphTypeSummary GraphType { get; }

    // The CV is shown as a percentage unless the user chose decimals; the settings that hold a CV
    // (the cutoff and the bin width) are in the units shown.
    private static double DisplayFactor => Settings.Default.AreaCVShowDecimals ? 1.0 : 100.0;
    private static bool Decoys => string.Equals(Settings.Default.AreaCVPointsType, POINTS_TYPE_DECOYS, StringComparison.OrdinalIgnoreCase);
    private static AreaCVTransitions TransitionChoice => Helpers.ParseEnum(Settings.Default.AreaCVTransitions, AreaCVTransitions.all);
    private static AreaCVMsLevel MsLevel => Helpers.ParseEnum(Settings.Default.AreaCVMsLevel, AreaCVMsLevel.products);

    protected override float FontSizeSetting => Settings.Default.AreaFontSize;

    protected override Window CreatePropertiesDlg() => new AreaCVPropertiesDlg(GraphType == GraphTypeSummary.histogram2d);

    private AreaCVGraphData.AreaCVGraphSettings CreateSettings(SrmDocument document)
    {
        var normalizeOption = Settings.Default.AreaNormalizeOption;
        if (normalizeOption == NormalizeOption.MAXIMUM || normalizeOption == NormalizeOption.TOTAL)
            normalizeOption = NormalizeOption.NONE;
        double toDecimal = 1 / DisplayFactor;
        // Counting the best N transitions is not offered here, so "count" falls back to all of them
        var transitions = TransitionChoice == AreaCVTransitions.count ? AreaCVTransitions.all : TransitionChoice;
        return new AreaCVGraphData.AreaCVGraphSettings(GraphType, normalizeOption,
            ReplicateValue.FromPersistedString(document.Settings, _groupBy), _groupByAnnotation, Decoys,
            Settings.Default.AreaCVQValueCutoff, Settings.Default.AreaCVCVCutoff * toDecimal, MINIMUM_DETECTIONS,
            Settings.Default.AreaCVHistogramBinWidth * toDecimal, MsLevel, transitions, 0);
    }

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, CreateSettings(state.Document), Settings.Default.AreaCVShowMedianCV, Settings.Default.AreaCVShowCVCutoff,
         (Settings.Default.AreaCVLogScale, Settings.Default.AreaCVMaxCV, Settings.Default.AreaCVMaxFrequency,
          Settings.Default.AreaCVMinLog10Area, Settings.Default.AreaCVMaxLog10Area));

    protected override void Offer(LiveReportState state)
    {
        Data = null;
        _document = state.Document;
        _skylineWindow = state.DataSchema.SkylineWindow;
        if (!state.Document.Settings.HasResults)
        {
            ShowMessage("The document has no results.");
            return;
        }
        var data = new AreaCVGraphData(new NormalizedValueCalculator(state.Document), CreateSettings(state.Document));
        if (!data.IsValid || data.Data.Count == 0)
        {
            ShowMessage("Not enough data");
            return;
        }
        Data = data;
        Factor = DisplayFactor;
        Draw(data);
    }

    protected abstract void Draw(AreaCVGraphData data);

    protected static string Unit => Settings.Default.AreaCVShowDecimals ? string.Empty : "%";
    protected static string CVTitle => Settings.Default.AreaCVShowDecimals ? "CV" : "CV (%)";

    protected static string FormatCV(double value) =>
        value.ToString(Settings.Default.AreaCVShowDecimals ? "0.###" : "0.#", CultureInfo.CurrentCulture);

    protected string MedianText(AreaCVGraphData data) =>
        string.Format(CultureInfo.CurrentCulture, "Median: {0}{1}", FormatCV(data.MedianCV * Factor), Unit);

    protected string CutoffText(AreaCVGraphData data) =>
        string.Format(CultureInfo.CurrentCulture, "Below {0}{1}: {2}{1}",
            Settings.Default.AreaCVCVCutoff, Unit, FormatCV(data.BelowCVCutoff * Factor));

    protected override void AddOptions(IList<MenuItem> options)
    {
        if (_document != null)
        {
            options.Add(NormalizedToMenu(_document, false));
            if (GroupReplicatesMenu(_document) is { } groupBy)
                options.Add(groupBy);
        }

        var points = new MenuItem { Header = "Points" };
        points.Items.Add(ChoiceItem("Targets", !Decoys, () => Settings.Default.AreaCVPointsType = "targets"));
        points.Items.Add(ChoiceItem("Decoys", Decoys, () => Settings.Default.AreaCVPointsType = POINTS_TYPE_DECOYS));
        options.Add(points);

        var transitions = new MenuItem { Header = "Transitions" };
        transitions.Items.Add(ChoiceItem("All", TransitionChoice != AreaCVTransitions.best,
            () => Settings.Default.AreaCVTransitions = AreaCVTransitions.all.ToString()));
        transitions.Items.Add(ChoiceItem("Best", TransitionChoice == AreaCVTransitions.best,
            () => Settings.Default.AreaCVTransitions = AreaCVTransitions.best.ToString()));
        transitions.Items.Add(new Separator());
        transitions.Items.Add(ChoiceItem("Precursors", MsLevel == AreaCVMsLevel.precursors,
            () => Settings.Default.AreaCVMsLevel = AreaCVMsLevel.precursors.ToString()));
        transitions.Items.Add(ChoiceItem("Products", MsLevel == AreaCVMsLevel.products,
            () => Settings.Default.AreaCVMsLevel = AreaCVMsLevel.products.ToString()));
        options.Add(transitions);

        var binWidth = new MenuItem { Header = "Bin Width" };
        double percentToShown = DisplayFactor / 100;
        foreach (double width in BIN_WIDTHS)
        {
            double shown = width * percentToShown;
            binWidth.Items.Add(ChoiceItem(width.ToString(CultureInfo.CurrentCulture) + "%",
                Math.Abs(Settings.Default.AreaCVHistogramBinWidth - shown) < 1e-9,
                () => Settings.Default.AreaCVHistogramBinWidth = shown));
        }
        options.Add(binWidth);

        options.Add(OptionItem("Show Median CV", Settings.Default.AreaCVShowMedianCV,
            value => Settings.Default.AreaCVShowMedianCV = value));
        options.Add(OptionItem("Show CV Cutoff", Settings.Default.AreaCVShowCVCutoff,
            value => Settings.Default.AreaCVShowCVCutoff = value));
        options.Add(OptionItem("Show Decimals", Settings.Default.AreaCVShowDecimals, SetShowDecimals));
        var removeAboveCutoff = new MenuItem { Header = "Remove Above CV Cutoff", IsEnabled = Data != null };
        removeAboveCutoff.Click += (_, _) => RemoveAboveCVCutoff();
        options.Add(removeAboveCutoff);
    }

    /// <summary>
    /// Group Replicates By, as the CV graphs' menu and toolbar: a replicate annotation, and one of its values, or null
    /// for a document without any.
    /// </summary>
    private MenuItem? GroupReplicatesMenu(SrmDocument document)
    {
        var replicateValues = ReplicateValue.GetGroupableReplicateValues(document).ToList();
        if (replicateValues.Count == 0)
            return null;
        var menu = new MenuItem { Header = "Group Replicates By" };
        menu.Items.Add(ChoiceItem("All Replicates", _groupBy == null, () => (_groupBy, _groupByAnnotation) = (null, null)));
        foreach (var replicateValue in replicateValues)
        {
            string persisted = replicateValue.ToPersistedString();
            var values = new MenuItem { Header = replicateValue.Title.Replace("_", "__") };
            values.Items.Add(ChoiceItem("All", _groupBy == persisted && _groupByAnnotation == null,
                () => (_groupBy, _groupByAnnotation) = (persisted, null)));
            foreach (var value in AnnotationHelper.GetPossibleAnnotations(document, replicateValue).Where(value => value != null))
            {
                values.Items.Add(ChoiceItem(value.ToString() ?? string.Empty, _groupBy == persisted && Equals(value, _groupByAnnotation),
                    () => (_groupBy, _groupByAnnotation) = (persisted, value)));
            }
            menu.Items.Add(values);
        }
        return menu;
    }

    /// <summary>
    /// Remove Above CV Cutoff, as SkylineWindow.RemoveAboveCVCutoff: deletes the precursors the graph does not show below
    /// the cutoff, those its q value cutoff leaves out included.
    /// </summary>
    private void RemoveAboveCVCutoff()
    {
        if (Data is not { } data || _skylineWindow == null)
            return;
        double cutoff = Settings.Default.AreaCVCVCutoff / DisplayFactor;
        var ids = data.Data.Where(d => d.CV < cutoff).SelectMany(d => d.PeptideAnnotationPairs)
            .Select(pair => pair.TransitionGroup.Id.GlobalIndex).ToHashSet();
        int nodeCount = 0;
        _skylineWindow.ModifyDocument(SkylineCoreResources.SkylineWindow_RemoveAboveCVCutoff_Remove_peptides_above_CV_cutoff, doc =>
        {
            var setRemove = AreaCVRefinementData.IndicesToRemove(doc, ids);
            nodeCount = setRemove.Count;
            return (SrmDocument)doc.RemoveAll(setRemove, null, (int)SrmDocument.Level.Molecules);
        }, docPair => AuditLogEntry.CreateSimpleEntry(
            nodeCount == 1 ? MessageType.removed_peptide_above_cutoff : MessageType.removed_peptides_above_cutoff,
            docPair.OldDocumentType, nodeCount, cutoff * 100));
    }

    /// <summary>
    /// Shows CVs as decimals or percentages, converting the settings held in the units shown
    /// so that they keep their meaning.
    /// </summary>
    private static void SetShowDecimals(bool showDecimals)
    {
        if (showDecimals == Settings.Default.AreaCVShowDecimals)
            return;
        double factor = showDecimals ? 0.01 : 100.0;
        Settings.Default.AreaCVHistogramBinWidth *= factor;
        Settings.Default.AreaCVCVCutoff *= factor;
        Settings.Default.AreaCVShowDecimals = showDecimals;
    }
}

/// <summary>
/// View > Peak Areas > CV Histogram: how many peptides have each coefficient of variation of
/// their peak areas across the replicates.
/// </summary>
internal sealed class AreaCVHistogramView : AreaCVView
{
    protected override GraphTypeSummary GraphType => GraphTypeSummary.histogram;

    protected override void Draw(AreaCVGraphData data)
    {
        double binWidth = Settings.Default.AreaCVHistogramBinWidth;
        var plot = BeginPlot();
        var bars = data.Data.Select(d => new Bar
        {
            Position = d.CV * Factor + binWidth / 2,
            ValueBase = 0,
            Value = d.Frequency,
            Size = binWidth,
            FillColor = Colors.Green,
            LineWidth = 0,
        }).ToList();
        plot.Add.Plottable(new BarsPlot(bars));

        bool anyLine = false;
        if (Settings.Default.AreaCVShowMedianCV)
        {
            var median = plot.Add.VerticalLine(data.MedianCV * Factor, 1, Colors.Blue);
            median.LegendText = MedianText(data);
            anyLine = true;
        }
        if (Settings.Default.AreaCVShowCVCutoff)
        {
            var cutoff = plot.Add.VerticalLine(Settings.Default.AreaCVCVCutoff, 1, Colors.Red);
            cutoff.LegendText = CutoffText(data);
            anyLine = true;
        }
        if (anyLine)
            plot.ShowLegend(Alignment.UpperRight);

        plot.XLabel(CVTitle);
        plot.YLabel("Frequency");
        plot.Axes.Margins(bottom: 0);
        double maxX = double.IsNaN(Settings.Default.AreaCVMaxCV) ? data.MaxCV * Factor + binWidth : Settings.Default.AreaCVMaxCV;
        YAxisMax = double.IsNaN(Settings.Default.AreaCVMaxFrequency) ? null : Settings.Default.AreaCVMaxFrequency;
        FullXRangeProvider = () => (0, maxX);
        ShowPlot();
    }

    /// <summary>A line per bin: the lowest CV it holds and how many peptides it holds.</summary>
    protected override void WriteData(TextWriter writer)
    {
        if (Data == null)
            return;
        writer.WriteLine("{0}\tFrequency", CVTitle);
        foreach (var d in Data.Data.OrderBy(d => d.CV))
            writer.WriteLine("{0}\t{1}", (d.CV * Factor).ToString(CultureInfo.CurrentCulture), d.Frequency);
    }
}

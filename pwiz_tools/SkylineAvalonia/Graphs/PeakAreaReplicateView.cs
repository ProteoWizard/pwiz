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

using System.IO;
using Avalonia.Controls;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.EditUI;
using pwiz.SkylineAvalonia.Reports;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Peak Areas > Replicate Comparison: the peak areas of the selected node in each
/// replicate, as bars, the chosen replicate shaded. The transitions of a precursor stack, the
/// precursors of a peptide stand side by side.
/// </summary>
internal sealed class PeakAreaReplicateView : ReplicateBarView
{
    private ReplicatePeakAreas? _peakAreas;
    private SrmDocument? _document;

    protected override float FontSizeSetting => Settings.Default.AreaFontSize;

    protected override Window CreatePropertiesDlg() => new AreaChartPropertyDlg();

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, string.Join("|", state.Selection.Select(path => path.ToString())), state.ReplicateIndex,
         Settings.Default.AreaNormalizeOption.PersistedName, Settings.Default.ShowQuantitativeOnly,
         Settings.Default.AreaLogScale, GroupingKey(), Settings.Default.ShowLibraryPeakArea,
         Settings.Default.PeakAreaDotpDisplay, Settings.Default.PeakAreaDotpCutoffShow, Settings.Default.ShowTransitionGraphs,
         Settings.Default.ShowPeakAreaLegend, Settings.Default.SplitChromatogramGraph);

    protected override bool ShowsLegend => Settings.Default.ShowPeakAreaLegend;

    protected override void Offer(LiveReportState state)
    {
        _document = state.Document;
        var panes = GetPanes(state.Document, state.Selection.FirstOrDefault());
        var peptidePaths = GraphSelection.GetPeptidePaths(state.Document, state.Selection);
        if (peptidePaths != null)
            panes = panes.Take(1).ToList();
        _peakAreas = CalculatePane(state.Document, panes[0].Path, panes[0].Transitions, peptidePaths);
        SetLowerPaneCount(_peakAreas.Status == ReplicatePeakAreas.GraphStatus.Ok ? panes.Count - 1 : 0);
        switch (_peakAreas.Status)
        {
            case ReplicatePeakAreas.GraphStatus.NoResults:
                ShowMessage("The document has no results.");
                return;
            case ReplicatePeakAreas.GraphStatus.NoSelection:
                ShowMessage("Select a peptide in the Targets tree to see its peak areas.");
                return;
        }
        DrawPane(this, state, _peakAreas);
        for (int i = 0; i < _lowerPanes.Count; i++)
        {
            _lowerPanes[i].PeakAreas = CalculatePane(state.Document, panes[i + 1].Path, panes[i + 1].Transitions);
            DrawPane(_lowerPanes[i], state, _lowerPanes[i].PeakAreas!);
        }
    }

    private static ReplicatePeakAreas CalculatePane(SrmDocument document, IdentityPath? path, TransitionDisplay transitions,
        IList<IdentityPath>? peptidePaths = null)
    {
        var peakAreas = new ReplicatePeakAreas(document)
        {
            NormalizeOption = Settings.Default.AreaNormalizeOption,
            QuantitativeOnly = Settings.Default.ShowQuantitativeOnly,
            Transitions = transitions,
        };
        if (peptidePaths != null)
            peakAreas.CalculatePeptides(peptidePaths);
        else
            peakAreas.Calculate(path);
        return peakAreas;
    }

    private static void DrawPane(ReplicateBarView pane, LiveReportState state, ReplicatePeakAreas peakAreas)
    {
        // Ratios and normalized areas may be log scaled, but not percentages of a maximum or total
        bool logScale = Settings.Default.AreaLogScale &&
                        Settings.Default.AreaNormalizeOption.Constrain(state.Document.Settings).AllowLogScale;
        pane.DrawBars(peakAreas.ReplicateNames, peakAreas.Series, peakAreas.IsStacked, peakAreas.YAxisTitle,
                      state.ReplicateIndex, logScale, CurrentGrouping(state.Document), GetExpectation(peakAreas),
                      GetScaling(Settings.Default.AreaNormalizeOption), peakAreas.ShowsPeptides);
    }

    /// <summary>
    /// What each pane shows, top to bottom, as GraphSummary.CalcPaneKeys divides them when the chromatogram graphs are
    /// split: a precursor's isotope peaks and then its products, or each precursor of a peptide which has several.
    /// </summary>
    private static IReadOnlyList<(IdentityPath? Path, TransitionDisplay Transitions)> GetPanes(SrmDocument document, IdentityPath? path)
    {
        var display = CurrentTransitionDisplay;
        var whole = new (IdentityPath?, TransitionDisplay)[] { (path, display) };
        if (!Settings.Default.SplitChromatogramGraph || path == null || path.Length <= (int)SrmDocument.Level.Molecules)
            return whole;
        var peptidePath = path.GetPathTo((int)SrmDocument.Level.Molecules);
        if (document.FindNode(peptidePath) is not PeptideDocNode peptide)
            return whole;
        bool isPrecursorChosen = path.Length > (int)SrmDocument.Level.TransitionGroups;
        var precursors = peptide.TransitionGroups.Where(precursor =>
            !isPrecursorChosen || ReferenceEquals(precursor.Id, path.GetIdentity((int)SrmDocument.Level.TransitionGroups))).ToList();
        if (precursors.Count > 1)
            return precursors.Select(precursor => ((IdentityPath?)new IdentityPath(peptidePath, precursor.Id), display)).ToList();
        bool isTransitionChosen = path.Length > (int)SrmDocument.Level.Transitions;
        bool isOptimization = document.Settings.MeasuredResults?.Chromatograms.Any(chrom => chrom.OptimizationFunction != null) == true;
        if (precursors.Count == 0 || isOptimization ||
            display != TransitionDisplay.All && (display != TransitionDisplay.Single || isTransitionChosen) ||
            !precursors[0].Transitions.Any(transition => transition.IsMs1) || precursors[0].Transitions.All(transition => transition.IsMs1))
        {
            return whole;
        }
        return new (IdentityPath?, TransitionDisplay)[] { (path, TransitionDisplay.Precursors), (path, TransitionDisplay.Products) };
    }

    private readonly List<LowerPane> _lowerPanes = new();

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
            pane.OptionsChanged += OnOptionsChanged;
            pane.ReplicateChosen += ChooseReplicate;
            _lowerPanes.Add(pane);
            Children.Add(pane);
        }
        InvalidateMeasure();
        InvalidateArrange();
    }

    /// <summary>Stacks the panes, each as tall as the others: this graph's own plot at the top and the others below it.</summary>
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

    /// <summary>What each pane shows, top to bottom.</summary>
    public override IList<GraphPaneInfo> DescribePanes() =>
        base.DescribePanes().Concat(_lowerPanes.SelectMany(pane => pane.DescribePanes())).ToList();

    protected override void WriteData(TextWriter writer)
    {
        base.WriteData(writer);
        foreach (var pane in _lowerPanes)
        {
            writer.WriteLine();
            writer.Write(pane.GetData());
        }
    }

    /// <summary>A pane of the split graph below its first, which the graph that holds it calculates and draws.</summary>
    private sealed class LowerPane : ReplicateBarView
    {
        private readonly PeakAreaReplicateView _owner;

        public LowerPane(PeakAreaReplicateView owner, int paneIndex)
        {
            _owner = owner;
            PaneIndex = paneIndex;
        }

        /// <summary>Where the pane is in the graph, counting the graph's own pane as 0.</summary>
        public int PaneIndex { get; }

        public ReplicatePeakAreas? PeakAreas { get; set; }

        protected override float FontSizeSetting => _owner.FontSizeSetting;

        protected override Window CreatePropertiesDlg() => _owner.CreatePropertiesDlg();

        protected override bool ShowsLegend => _owner.ShowsLegend;

        protected override void AddOptions(IList<MenuItem> options) => _owner.AddPaneOptions(options, PeakAreas);

        protected override object OfferKey(LiveReportState state) => PaneIndex;

        protected override void Offer(LiveReportState state)
        {
        }
    }

    private static BarScaling GetScaling(NormalizeOption normalizeOption)
    {
        if (Equals(normalizeOption, NormalizeOption.MAXIMUM))
            return BarScaling.Maximum;
        return Equals(normalizeOption, NormalizeOption.TOTAL) ? BarScaling.Total : BarScaling.None;
    }

    protected override void AddOptions(IList<MenuItem> options) => AddPaneOptions(options, _peakAreas);

    private void AddPaneOptions(IList<MenuItem> options, ReplicatePeakAreas? peakAreas)
    {
        if (_document == null)
            return;
        options.Add(NormalizedToMenu(_document, true));
        options.Add(TransitionsMenu(_document));
        AddReplicateOptions(options, _document, true);
        AddExpectationOptions(options, peakAreas);
        options.Add(OptionItem("Log Scale", Settings.Default.AreaLogScale, value => Settings.Default.AreaLogScale = value));
        options.Add(OptionItem("Legend", Settings.Default.ShowPeakAreaLegend, value => Settings.Default.ShowPeakAreaLegend = value));
    }

    /// <summary>
    /// Show Library, or Show Expected for an isotope distribution, and Show Dot Product, for a
    /// precursor with an expectation, as Skyline offers them.
    /// </summary>
    private void AddExpectationOptions(IList<MenuItem> options, ReplicatePeakAreas? peakAreas)
    {
        var expected = peakAreas?.Expected ?? ExpectedSource.None;
        if (expected == ExpectedSource.None)
            return;
        options.Add(OptionItem(expected == ExpectedSource.Library ? "Show Library" : "Show Expected",
            Settings.Default.ShowLibraryPeakArea, value => Settings.Default.ShowLibraryPeakArea = value));
        var dotProduct = new MenuItem { Header = "Show Dot Product" };
        dotProduct.Items.Add(ChoiceItem("None", Settings.Default.PeakAreaDotpDisplay == DOTP_NONE,
            () => Settings.Default.PeakAreaDotpDisplay = DOTP_NONE));
        dotProduct.Items.Add(ChoiceItem("Labels", Settings.Default.PeakAreaDotpDisplay == DOTP_LABEL,
            () => Settings.Default.PeakAreaDotpDisplay = DOTP_LABEL));
        dotProduct.Items.Add(ChoiceItem("Line", Settings.Default.PeakAreaDotpDisplay == DOTP_LINE,
            () => Settings.Default.PeakAreaDotpDisplay = DOTP_LINE));
        options.Add(dotProduct);
    }

    private static ReplicateExpectation? GetExpectation(ReplicatePeakAreas peakAreas)
    {
        if (peakAreas.Expected == ExpectedSource.None)
            return null;
        bool library = peakAreas.Expected == ExpectedSource.Library;
        return new ReplicateExpectation(library ? "Library" : "Expected", peakAreas.ExpectedValues,
            peakAreas.DotProductLabel, peakAreas.DotProducts,
            library ? Settings.Default.PeakAreaDotpCutoffValue : Settings.Default.PeakAreaIDotpCutoffValue);
    }
}

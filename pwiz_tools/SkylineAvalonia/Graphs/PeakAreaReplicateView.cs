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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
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
        (state.Document, state.Selection.FirstOrDefault()?.ToString(), state.ReplicateIndex,
         Settings.Default.AreaNormalizeOption.PersistedName, Settings.Default.ShowQuantitativeOnly,
         Settings.Default.AreaLogScale, GroupingKey(), Settings.Default.ShowLibraryPeakArea,
         Settings.Default.PeakAreaDotpDisplay, Settings.Default.PeakAreaDotpCutoffShow, Settings.Default.ShowTransitionGraphs,
         Settings.Default.ShowPeakAreaLegend);

    protected override bool ShowsLegend => Settings.Default.ShowPeakAreaLegend;

    protected override void Offer(LiveReportState state)
    {
        _document = state.Document;
        _peakAreas = new ReplicatePeakAreas(state.Document)
        {
            NormalizeOption = Settings.Default.AreaNormalizeOption,
            QuantitativeOnly = Settings.Default.ShowQuantitativeOnly,
            Transitions = CurrentTransitionDisplay,
        };
        _peakAreas.Calculate(state.Selection.FirstOrDefault());
        switch (_peakAreas.Status)
        {
            case ReplicatePeakAreas.GraphStatus.NoResults:
                ShowMessage("The document has no results.");
                return;
            case ReplicatePeakAreas.GraphStatus.NoSelection:
                ShowMessage("Select a peptide in the Targets tree to see its peak areas.");
                return;
        }
        // Ratios and normalized areas may be log scaled, but not percentages of a maximum or total
        bool logScale = Settings.Default.AreaLogScale &&
                        Settings.Default.AreaNormalizeOption.Constrain(state.Document.Settings).AllowLogScale;
        DrawBars(_peakAreas.ReplicateNames, _peakAreas.Series, _peakAreas.IsStacked, _peakAreas.YAxisTitle,
                 state.ReplicateIndex, logScale, CurrentGrouping(state.Document), GetExpectation(_peakAreas),
                 GetScaling(Settings.Default.AreaNormalizeOption));
    }

    private static BarScaling GetScaling(NormalizeOption normalizeOption)
    {
        if (Equals(normalizeOption, NormalizeOption.MAXIMUM))
            return BarScaling.Maximum;
        return Equals(normalizeOption, NormalizeOption.TOTAL) ? BarScaling.Total : BarScaling.None;
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        if (_document == null)
            return;
        options.Add(NormalizedToMenu(_document, true));
        options.Add(TransitionsMenu(_document));
        AddReplicateOptions(options, _document, true);
        AddExpectationOptions(options);
        options.Add(OptionItem("Log Scale", Settings.Default.AreaLogScale, value => Settings.Default.AreaLogScale = value));
        options.Add(OptionItem("Legend", Settings.Default.ShowPeakAreaLegend, value => Settings.Default.ShowPeakAreaLegend = value));
    }

    /// <summary>
    /// Show Library, or Show Expected for an isotope distribution, and Show Dot Product, for a
    /// precursor with an expectation, as Skyline offers them.
    /// </summary>
    private void AddExpectationOptions(IList<MenuItem> options)
    {
        var expected = _peakAreas?.Expected ?? ExpectedSource.None;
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

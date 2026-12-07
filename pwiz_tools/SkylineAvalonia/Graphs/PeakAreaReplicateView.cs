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

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, state.Selection.FirstOrDefault()?.ToString(), state.ReplicateIndex,
         Settings.Default.AreaNormalizeOption.PersistedName, Settings.Default.ShowQuantitativeOnly,
         Settings.Default.AreaLogScale);

    protected override void Offer(LiveReportState state)
    {
        _document = state.Document;
        _peakAreas = new ReplicatePeakAreas(state.Document)
        {
            NormalizeOption = Settings.Default.AreaNormalizeOption,
            QuantitativeOnly = Settings.Default.ShowQuantitativeOnly,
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
                 state.ReplicateIndex, logScale);
    }

    /// <summary>Normalized To, with the choices Skyline offers for the document.</summary>
    protected override void AddOptions(IList<MenuItem> options)
    {
        if (_document == null)
            return;
        var current = Settings.Default.AreaNormalizeOption.Constrain(_document.Settings);
        var normalizedTo = new MenuItem { Header = "Normalized To" };
        var choices = new List<NormalizeOption> { NormalizeOption.DEFAULT };
        choices.AddRange(NormalizeOption.AvailableNormalizeOptions(_document));
        choices.Add(NormalizeOption.MAXIMUM);
        choices.Add(NormalizeOption.TOTAL);
        foreach (var choice in choices)
            normalizedTo.Items.Add(NormalizeItem(choice, current));
        normalizedTo.Items.Add(new Separator());
        normalizedTo.Items.Add(NormalizeItem(NormalizeOption.NONE, current));
        options.Add(normalizedTo);
        options.Add(OptionItem("Log Scale", Settings.Default.AreaLogScale, value => Settings.Default.AreaLogScale = value));
    }

    private MenuItem NormalizeItem(NormalizeOption option, NormalizeOption current) =>
        ChoiceItem(option.Caption, Equals(option, current), () => Settings.Default.AreaNormalizeOption = option);

}

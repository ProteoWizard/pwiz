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
/// View > Mass Errors > Replicate Comparison: the mass error in ppm of each transition of the
/// selected precursor, or each precursor of the selected peptide, in each replicate, side by side.
/// </summary>
internal sealed class MassErrorReplicateView : ReplicateBarView
{
    private SrmDocument? _document;

    // As MassErrorReplicateGraphPane: the axis limits and text size of Mass Error Graph Properties
    protected override float FontSizeSetting => Settings.Default.AreaFontSize;

    protected override double MinValueSetting => Settings.Default.MinMassError;

    protected override double MaxValueSetting => Settings.Default.MaxMassError;

    protected override Window CreatePropertiesDlg() => new MassErrorChartPropertyDlg();

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, state.Selection.FirstOrDefault()?.ToString(), state.ReplicateIndex,
         GroupingKey());

    protected override void Offer(LiveReportState state)
    {
        _document = state.Document;
        var massErrors = new ReplicateMassErrors(state.Document);
        massErrors.Calculate(state.Selection.FirstOrDefault());
        switch (massErrors.Status)
        {
            case ReplicateMassErrors.GraphStatus.NoResults:
                ShowMessage("The document has no results.");
                return;
            case ReplicateMassErrors.GraphStatus.NoSelection:
                ShowMessage("Select a peptide in the Targets tree to see its mass errors.");
                return;
        }
        // Mass errors are measured only from full-scan data, never from SRM
        if (massErrors.Series.All(series => series.Values.All(value => !value.HasValue)))
        {
            ShowMessage("No mass errors were measured for the selection.");
            return;
        }
        DrawBars(massErrors.ReplicateNames, massErrors.Series, false, "Mass Error (ppm)", state.ReplicateIndex,
                 grouping: CurrentGrouping(state.Document));
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        if (_document != null)
            AddReplicateOptions(options, _document, true);
    }
}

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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Peak Areas > Relative Abundance: every protein, or every peptide, as a point at its rank,
/// most abundant first, the selected one red and named. A click selects the point's target.
/// </summary>
internal sealed class RelativeAbundanceView : GraphView
{
    // The persisted names of the WinForms ReplicateDisplay values
    private const string ALL = "all";
    private const string SINGLE = "single";
    private const string BEST = "best";

    private RelativeAbundance? _abundance;

    private static string ReplicateDisplay => Settings.Default.ShowRegressionReplicateEnum ?? ALL;

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, state.Selection.FirstOrDefault()?.ToString(),
         ReplicateDisplay == SINGLE ? state.ReplicateIndex : -1, ReplicateDisplay,
         Settings.Default.AreaProteinTargets, Settings.Default.RelativeAbundanceLogScale,
         Settings.Default.ExcludePeptideListsFromAbundanceGraph, Settings.Default.ExcludeStandardsFromAbundanceGraph);

    protected override void Offer(LiveReportState state)
    {
        _abundance = null;
        if (!state.Document.Settings.HasResults)
        {
            ShowMessage("The document has no results.");
            return;
        }
        var abundance = new RelativeAbundance(state.Document)
        {
            ProteinLevel = Settings.Default.AreaProteinTargets,
            ReplicateIndex = ReplicateDisplay == SINGLE ? state.ReplicateIndex : null,
            Best = ReplicateDisplay == BEST,
            ExcludePeptideLists = Settings.Default.ExcludePeptideListsFromAbundanceGraph,
            ExcludeStandards = Settings.Default.ExcludeStandardsFromAbundanceGraph,
        };
        abundance.Calculate();
        if (abundance.Points.Count == 0)
        {
            ShowMessage("The document has no targets to rank.");
            return;
        }
        _abundance = abundance;

        bool logScale = Settings.Default.RelativeAbundanceLogScale;
        var points = abundance.Points;
        // A log axis has no place for an abundance of zero
        var shown = Enumerable.Range(0, points.Count).Where(i => !logScale || points[i].Value > 0).ToList();
        double Y(double value) => logScale ? Math.Log10(value) : value;

        var plot = BeginPlot();
        var scatter = plot.Add.ScatterPoints(shown.Select(i => (double)i).ToArray(),
                                             shown.Select(i => Y(points[i].Value)).ToArray(), Colors.Gray);
        scatter.MarkerSize = 4;

        int selected = SelectedIndex(points, state.Selection.FirstOrDefault());
        if (selected >= 0 && (!logScale || points[selected].Value > 0))
        {
            var marker = plot.Add.Marker(selected, Y(points[selected].Value), MarkerShape.FilledCircle, 8, Colors.Red);
            marker.LegendText = string.Empty;
            var label = plot.Add.Text(points[selected].Label, selected, Y(points[selected].Value));
            label.LabelFontColor = Colors.Red;
            // Named toward the middle, so the name of a point near either end stays in view
            bool rightHalf = selected > points.Count / 2;
            label.LabelAlignment = rightHalf ? Alignment.LowerRight : Alignment.LowerLeft;
            label.LabelOffsetX = rightHalf ? -6 : 6;
        }

        bool proteins = abundance.ProteinLevel && !state.Document.HasSmallMolecules;
        plot.XLabel(proteins ? "Protein Rank" : state.Document.HasSmallMolecules ? "Molecule Rank" : "Peptide Rank");
        plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic
        {
            IntegerTicksOnly = true,
            LabelFormatter = position => (position + 1).ToString("N0", CultureInfo.CurrentCulture),
        };
        if (logScale)
            SetLogValueAxis(plot, "Peak Area", false);
        else
        {
            plot.YLabel("Peak Area");
            plot.Axes.Margins(bottom: 0);
        }
        SetTargetPositions(points.Select(point => point.Path).ToList());
        FullXRangeProvider = () => (-1, points.Count);
        ShowPlot();
    }

    // The point of the selected target, or of the protein holding it
    private static int SelectedIndex(IReadOnlyList<AbundancePoint> points, IdentityPath? selection)
    {
        if (selection == null)
            return -1;
        for (int i = 0; i < points.Count; i++)
        {
            var path = points[i].Path;
            if (selection.Length >= path.Length && Equals(selection.GetPathTo(path.Length - 1), path))
                return i;
        }
        return -1;
    }

    /// <summary>A line per point, most abundant first: its rank, its name and its abundance.</summary>
    protected override void WriteData(TextWriter writer)
    {
        if (_abundance == null)
            return;
        writer.WriteLine("Rank\tName\tPeak Area");
        for (int i = 0; i < _abundance.Points.Count; i++)
        {
            var point = _abundance.Points[i];
            writer.WriteLine("{0}\t{1}\t{2}", i + 1, point.Label, point.Value.ToString(CultureInfo.CurrentCulture));
        }
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        options.Add(ChoiceItem("Proteins", Settings.Default.AreaProteinTargets, () => Settings.Default.AreaProteinTargets = true));
        options.Add(ChoiceItem("Peptides", !Settings.Default.AreaProteinTargets, () => Settings.Default.AreaProteinTargets = false));

        var replicates = new MenuItem { Header = "Replicates" };
        replicates.Items.Add(ChoiceItem("All", ReplicateDisplay == ALL, () => Settings.Default.ShowRegressionReplicateEnum = ALL));
        replicates.Items.Add(ChoiceItem("Single", ReplicateDisplay == SINGLE, () => Settings.Default.ShowRegressionReplicateEnum = SINGLE));
        replicates.Items.Add(ChoiceItem("Best", ReplicateDisplay == BEST, () => Settings.Default.ShowRegressionReplicateEnum = BEST));
        options.Add(replicates);

        options.Add(OptionItem("Log Scale", Settings.Default.RelativeAbundanceLogScale,
            value => Settings.Default.RelativeAbundanceLogScale = value));
        options.Add(OptionItem("Exclude Peptide Lists", Settings.Default.ExcludePeptideListsFromAbundanceGraph,
            value => Settings.Default.ExcludePeptideListsFromAbundanceGraph = value));
        options.Add(OptionItem("Exclude Standards", Settings.Default.ExcludeStandardsFromAbundanceGraph,
            value => Settings.Default.ExcludeStandardsFromAbundanceGraph = value));
    }
}

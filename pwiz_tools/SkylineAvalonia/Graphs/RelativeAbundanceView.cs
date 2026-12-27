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
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.SkylineAvalonia.Controls.GroupComparison;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// View > Peak Areas > Relative Abundance: every protein, or every peptide, as a point at its rank,
/// most abundant first, the selected ones red and named, and the others as the document's formatting rules say. A click
/// selects the point's target.
/// </summary>
internal sealed class RelativeAbundanceView : GraphView
{
    // The most points shown as selected
    private const int MAX_SELECTED = 100;

    private RelativeAbundance? _abundance;
    private LiveReportState? _state;
    // The formatting rules as the formatting dialog now has them, or null when it is not showing
    private IReadOnlyList<MatchRgbHexColor>? _previewRules;
    private int _rulesVersion;

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, string.Join("|", state.Selection.Select(path => path.ToString())), _rulesVersion,
         Settings.Default.ShowReplicateSelection, Settings.Default.GroupComparisonAvoidLabelOverlap,
         ReplicateDisplay == REPLICATES_SINGLE ? state.ReplicateIndex : -1, ReplicateDisplay,
         Settings.Default.AreaProteinTargets, Settings.Default.RelativeAbundanceLogScale,
         Settings.Default.ExcludePeptideListsFromAbundanceGraph, Settings.Default.ExcludeStandardsFromAbundanceGraph);

    protected override void Offer(LiveReportState state)
    {
        _abundance = null;
        _state = state;
        if (!state.Document.Settings.HasResults)
        {
            ShowMessage("The document has no results.");
            return;
        }
        var abundance = new RelativeAbundance(state.Document)
        {
            ProteinLevel = Settings.Default.AreaProteinTargets,
            ReplicateIndex = ReplicateDisplay == REPLICATES_SINGLE ? state.ReplicateIndex : null,
            Best = ReplicateDisplay == REPLICATES_BEST,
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
        var paths = points.Select(point => point.Path).ToHashSet();
        var selectedPaths = Settings.Default.ShowReplicateSelection
            ? state.Selection.Select(path => PathOfPoint(path, paths)).Where(path => path != null).Take(MAX_SELECTED).ToHashSet()
            : new HashSet<IdentityPath?>();
        var formattedPoints = new FormattedPoints<int>(plot, i => i, i => Y(points[i].Value), i => points[i].Label);
        formattedPoints.Add(shown.Where(i => !selectedPaths.Contains(points[i].Path)).ToList(),
            _previewRules ?? state.Document.Settings.DataSettings.RelativeAbundanceFormatting.ColorRows,
            (i, expression) => expression.Matches(state.Document, points[i].Protein, points[i].Peptide, null, null), PointSize.normal);
        formattedPoints.AddSelected(shown.Where(i => selectedPaths.Contains(points[i].Path)).ToList());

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

    // The point of a selected target, or of the protein holding it
    private static IdentityPath? PathOfPoint(IdentityPath selection, HashSet<IdentityPath> paths)
    {
        return Enumerable.Range(1, selection.Length).Select(length => selection.GetPathTo(length - 1)).FirstOrDefault(paths.Contains);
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

    private RelativeAbundanceFormatting? Formatting => _state?.Document.Settings.DataSettings.RelativeAbundanceFormatting;

    /// <summary>
    /// As SummaryRelativeAbundanceGraphPane.ShowFormattingDialog: the graph shows the rules as they change, and OK keeps
    /// them in the document.
    /// </summary>
    private void ShowFormattingDialog()
    {
        if (_abundance == null || Formatting is not { } formatting || OwnerWindow is not { } owner || _state?.DataSchema.SkylineWindow is not { } documentWindow)
            return;
        var builder = new MatchExpressionBuilder(_state.Document, _abundance.ProteinLevel, _abundance.Points);
        var dlg = new VolcanoPlotFormattingDlg(builder, null, false, formatting.ColorRows, PreviewRules, ChooseTarget);
        dlg.ShowDialog<bool>(owner).ContinueWith(task =>
        {
            if (task.Result)
            {
                documentWindow.ModifyDocument("Change relative abundance formatting", doc =>
                {
                    var formattingNew = doc.Settings.DataSettings.RelativeAbundanceFormatting.ChangeColorRows(dlg.Rules);
                    return Equals(formattingNew, doc.Settings.DataSettings.RelativeAbundanceFormatting)
                        ? doc
                        : doc.ChangeSettings(doc.Settings.ChangeDataSettings(doc.Settings.DataSettings.ChangeRelativeAbundanceFormatting(formattingNew)));
                }, AuditLogEntry.SettingsLogFunction);
            }
            PreviewRules(null);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void PreviewRules(IReadOnlyList<MatchRgbHexColor>? rules)
    {
        _previewRules = rules;
        _rulesVersion++;
        if (_state != null)
            Update(_state);
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        options.Add(OptionItem("Selection", Settings.Default.ShowReplicateSelection,
            value => Settings.Default.ShowReplicateSelection = value));
        options.Add(OptionItem("Auto Arrange Labels", Settings.Default.GroupComparisonAvoidLabelOverlap,
            value => Settings.Default.GroupComparisonAvoidLabelOverlap = value));
        var formatting = new MenuItem { Header = "Formatting..." };
        formatting.Click += (_, _) => ShowFormattingDialog();
        options.Add(formatting);

        var targets = new MenuItem { Header = "Targets" };
        targets.Items.Add(ChoiceItem("Peptides", !Settings.Default.AreaProteinTargets, () => Settings.Default.AreaProteinTargets = false));
        targets.Items.Add(ChoiceItem("Proteins", Settings.Default.AreaProteinTargets, () => Settings.Default.AreaProteinTargets = true));
        options.Add(targets);

        options.Add(ReplicatesMenu());

        options.Add(OptionItem("Log Scale", Settings.Default.RelativeAbundanceLogScale,
            value => Settings.Default.RelativeAbundanceLogScale = value));
        options.Add(OptionItem("Exclude Peptide Lists", Settings.Default.ExcludePeptideListsFromAbundanceGraph,
            value => Settings.Default.ExcludePeptideListsFromAbundanceGraph = value));
        options.Add(OptionItem("Exclude Standards", Settings.Default.ExcludeStandardsFromAbundanceGraph,
            value => Settings.Default.ExcludeStandardsFromAbundanceGraph = value));
    }
}

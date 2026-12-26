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

using pwiz.Skyline.Model.Ui;
using System.Globalization;
using Pwiz.Graph;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Themes;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// A group comparison's bar graph, as FoldChangeBarGraph: a bar of the log 2 fold change of each row
/// the comparison's grid shows, in the grid's order, with its confidence interval as an error bar. The
/// selected protein or peptide is shaded, and a click on a bar selects its protein or peptide.
/// </summary>
internal sealed class FoldChangeBarGraph : GraphView, IDisposable
{
    private readonly GroupComparisonView _grid;
    private IReadOnlyList<FoldChangeRow> _rows = Array.Empty<FoldChangeRow>();
    private IReadOnlyList<string> _labels = Array.Empty<string>();
    private LiveReportState? _state;
    private int _rowsVersion;

    public FoldChangeBarGraph(GroupComparisonView grid)
    {
        _grid = grid;
        _grid.RowsShown += GridRowsShown;
    }

    public void Dispose()
    {
        _grid.RowsShown -= GridRowsShown;
    }

    private void GridRowsShown()
    {
        _rowsVersion++;
        if (_state != null)
            Update(_state);
    }

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, state.Selection.FirstOrDefault()?.ToString(), _rowsVersion);

    protected override void Offer(LiveReportState state)
    {
        _state = state;
        if (_grid.IsRunning)
        {
            ShowMessage("Calculating...");
            return;
        }
        var rows = _grid.FoldChangeRows;
        var def = state.Document.Settings.DataSettings.GroupComparisonDefs.FirstOrDefault(d => d.Name == _grid.GroupComparisonName);
        if (def == null)
        {
            ShowMessage("The document has no group comparison named " + _grid.GroupComparisonName + ".");
            return;
        }
        _rows = rows;
        _labels = Labels(state.Document, rows);

        var plot = BeginPlot();
        var selected = state.Selection.FirstOrDefault();
        int selectedIndex = -1;
        for (int i = 0; i < rows.Count && selected != null; i++)
        {
            if (IsPathSelected(selected, RowPath(rows[i])))
            {
                selectedIndex = i;
                break;
            }
        }
        ShadePosition(plot, selectedIndex, rows.Count);
        var bars = new List<Bar>();
        for (int i = 0; i < rows.Count; i++)
        {
            var result = rows[i].FoldChangeResult;
            bars.Add(new Bar
            {
                Position = i,
                ValueBase = 0,
                Value = result.Log2FoldChange,
                Size = 0.8,
                FillColor = Colors.Blue,
                LineWidth = 0,
                Error = Error(result),
                ErrorSize = 0.5,
            });
        }
        plot.Add.Plottable(new BarsPlot(bars));
        plot.Add.HorizontalLine(0, 1, Colors.Black);
        SetTargetTicks(plot, _labels, rows.Select(RowPath).ToList());
        plot.XLabel(def.PerProtein ? "Protein" : "Peptide");
        plot.YLabel("Log 2 Fold Change");
        FullXRangeProvider = () => (-0.5, rows.Count - 0.5);
        ShowPlot();
    }

    /// <summary>The bars, as the one curve FoldChangeBarGraph's pane has.</summary>
    protected override IList<GraphCurveInfo> DescribeCurves() => new List<GraphCurveInfo>
    {
        new()
        {
            Label = string.Empty,
            X = Enumerable.Range(0, _rows.Count).Select(i => (double)i).ToList(),
            Y = _rows.Select(row => row.FoldChangeResult.Log2FoldChange).ToList()
        }
    };

    // The half width of the confidence interval, on the log 2 scale, as FoldChangeBarGraph's error
    private static double Error(FoldChangeResult result) =>
        result.FoldChange > 0 && result.MaxFoldChange > 0 ? Math.Log(result.MaxFoldChange / result.FoldChange, 2.0) : 0;

    private static IdentityPath RowPath(FoldChangeRow row) => row.Peptide?.IdentityPath ?? row.Protein.IdentityPath;

    private static bool IsPathSelected(IdentityPath selectedPath, IdentityPath identityPath) =>
        selectedPath.Depth >= identityPath.Depth && Equals(selectedPath.GetPathTo(identityPath.Depth), identityPath);

    /// <summary>
    /// As FoldChangeBarGraph.UpdateGraph labels its bars: a peptide by the shortest prefix that tells it from
    /// the document's others, a protein by its name, with the MS level, label type and group when they vary.
    /// </summary>
    private static IReadOnlyList<string> Labels(SrmDocument document, IReadOnlyList<FoldChangeRow> rows)
    {
        var uniquePrefixGenerator = new UniquePrefixGenerator(document.Molecules.Select(nodePep =>
            new UniquePrefixGenerator.TargetLabel(nodePep.ModifiedTarget.DisplayName, nodePep.IsProteomic)), 3);
        bool showLabelType = rows.Select(row => row.IsotopeLabelType).Distinct().Count() > 1;
        bool showMsLevel = rows.Select(row => row.MsLevel).Distinct().Count() > 1;
        bool showGroup = rows.Select(row => row.Group).Distinct().Count() > 1;
        var labels = new List<string>();
        foreach (var row in rows)
        {
            string label;
            if (row.Peptide != null)
            {
                var nodePep = row.Peptide.DocNode;
                try
                {
                    label = uniquePrefixGenerator.GetUniquePrefix(nodePep.ModifiedTarget.DisplayName, nodePep.IsProteomic);
                }
                catch (Exception)
                {
                    label = nodePep.ModifiedTarget.DisplayName;
                }
            }
            else
            {
                label = ProteinMetadataManager.ProteinModalDisplayText(row.Protein.DocNode);
            }
            if (showMsLevel && row.MsLevel.HasValue)
                label += " MS" + row.MsLevel.Value.ToString(CultureInfo.CurrentCulture);
            if (showLabelType && row.IsotopeLabelType != null)
                label += " (" + row.IsotopeLabelType.Title + ")";
            if (showGroup && !Equals(row.Group, default(GroupIdentifier)))
                label += " " + row.Group;
            labels.Add(label);
        }
        return labels;
    }

    protected override void WriteData(TextWriter writer)
    {
        writer.WriteLine("Label\tLog 2 Fold Change\tError\tAdjusted P-Value");
        for (int i = 0; i < _rows.Count && i < _labels.Count; i++)
        {
            var result = _rows[i].FoldChangeResult;
            writer.WriteLine(string.Join("\t", _labels[i], result.Log2FoldChange.ToString(CultureInfo.CurrentCulture),
                Error(result).ToString(CultureInfo.CurrentCulture), result.AdjustedPValue.ToString(CultureInfo.CurrentCulture)));
        }
    }
}

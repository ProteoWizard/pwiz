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
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Controls.GroupComparison;
using pwiz.SkylineAvalonia.Reports;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// A group comparison's volcano plot, as FoldChangeVolcanoPlot: a point for each row the comparison's grid shows,
/// at its log 2 fold change and the negative log 10 of its adjusted p-value, with the fold change and p-value
/// cutoffs as lines when they are set. The selected proteins or peptides are large red points, the others small
/// gray ones but where the comparison's formatting rules say otherwise, and a click on a point selects its protein or
/// peptide. Filtering out the points that fail the cutoffs, and label layout, are not here.
/// </summary>
internal sealed class FoldChangeVolcanoPlot : GraphView, IDisposable
{
    // As FoldChangeVolcanoPlot: the most points shown as selected, and the least p-value plotted
    private const int MAX_SELECTED = 100;
    private const double MIN_PVALUE = 1E-6;
    // How near a click must be to a point to choose it, in pixels
    private const double CLICK_RADIUS = 6;

    private readonly GroupComparisonView _grid;
    private IReadOnlyList<FoldChangeRow> _rows = Array.Empty<FoldChangeRow>();
    private LiveReportState? _state;
    private int _rowsVersion;
    // The formatting rules as the formatting dialog now has them, or null when it is not showing
    private IReadOnlyList<MatchRgbHexColor>? _previewRules;

    public FoldChangeVolcanoPlot(GroupComparisonView grid)
    {
        _grid = grid;
        _grid.RowsShown += GridRowsShown;
        Clicked += (_, e) => ChooseNearestPoint(e.X, e.Y, e.UnitsPerPixelX, e.UnitsPerPixelY);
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
        (state.Document, string.Join("|", state.Selection.Select(path => path.ToString())), _rowsVersion,
         Settings.Default.Log2FoldChangeCutoff, Settings.Default.PValueCutoff, Settings.Default.GroupComparisonShowSelection);

    private static double Log2FoldChange(FoldChangeRow row) => row.FoldChangeResult.Log2FoldChange;

    private static double NegLog10PValue(FoldChangeRow row) =>
        -Math.Log10(Math.Max(MIN_PVALUE, row.FoldChangeResult.AdjustedPValue));

    private GroupComparisonDef? GroupComparisonDef => _state?.Document.Settings.DataSettings.GroupComparisonDefs
        .FirstOrDefault(def => def.Name == _grid.GroupComparisonName);

    private sealed class SettingsCutoffs : ICutoffSettings
    {
        public double Log2FoldChangeCutoff
        {
            get => Settings.Default.Log2FoldChangeCutoff;
            set => Settings.Default.Log2FoldChangeCutoff = value;
        }

        public double PValueCutoff
        {
            get => Settings.Default.PValueCutoff;
            set => Settings.Default.PValueCutoff = value;
        }

        public bool FoldChangeCutoffValid => CutoffSettings.IsFoldChangeCutoffValid(Log2FoldChangeCutoff);
        public bool PValueCutoffValid => CutoffSettings.IsPValueCutoffValid(PValueCutoff);
    }

    // As the sizes of DotPlotUtil.PointSizeToFloat, in proportion
    private static float MarkerSize(PointSize size) => size switch
    {
        PointSize.x_small => 3,
        PointSize.small => 4,
        PointSize.normal => 6,
        PointSize.large => 8,
        _ => 10,
    };

    private static MarkerShape MarkerShapeOf(PointSymbol symbol) => symbol switch
    {
        PointSymbol.Square => MarkerShape.FilledSquare,
        PointSymbol.Triangle => MarkerShape.FilledTriangleUp,
        PointSymbol.TriangleDown => MarkerShape.FilledTriangleDown,
        PointSymbol.Diamond => MarkerShape.FilledDiamond,
        PointSymbol.XCross => MarkerShape.Eks,
        PointSymbol.Plus => MarkerShape.Cross,
        PointSymbol.Star => MarkerShape.Asterisk,
        PointSymbol.OutlineCircle => MarkerShape.OpenCircle,
        PointSymbol.OutlineSquare => MarkerShape.OpenSquare,
        PointSymbol.OutlineTriangle => MarkerShape.OpenTriangleUp,
        PointSymbol.OutlineTriangleDown => MarkerShape.OpenTriangleDown,
        PointSymbol.OutlineDiamond => MarkerShape.OpenDiamond,
        _ => MarkerShape.FilledCircle,
    };

    private static void AddLabel(Plot plot, FoldChangeRow row, Color color)
    {
        var label = plot.Add.Text(Label(row), Log2FoldChange(row), NegLog10PValue(row));
        label.LabelFontColor = color;
        label.LabelAlignment = Alignment.LowerLeft;
        label.LabelOffsetX = 6;
    }

    private static void AddPoints(Plot plot, IReadOnlyList<FoldChangeRow> rows, Color color, PointSymbol symbol, PointSize size)
    {
        if (rows.Count == 0)
            return;
        var scatter = plot.Add.ScatterPoints(rows.Select(Log2FoldChange).ToArray(), rows.Select(NegLog10PValue).ToArray(), color);
        scatter.MarkerShape = MarkerShapeOf(symbol);
        scatter.MarkerSize = MarkerSize(size);
    }

    /// <summary>
    /// The points not selected, as FoldChangeVolcanoPlot groups them by what the rules that match them say. The points of
    /// an earlier rule are drawn over those of a later one, and those no rule matches beneath them all.
    /// </summary>
    private void AddFormattedPoints(Plot plot, SrmDocument document, IReadOnlyList<FoldChangeRow> rows)
    {
        var rules = (_previewRules ?? GroupComparisonDef?.ColorRows ?? Enumerable.Empty<MatchRgbHexColor>())
            .Where(rule => rule.MatchExpression != null).ToList();
        var cutoffs = new SettingsCutoffs();
        var formats = rows.Select(row => (Row: row, Format: PointFormat.ResolvePointFormat(rules,
            rule => rule.MatchExpression.Matches(document, row.Protein, row.Peptide, row.FoldChangeResult, cutoffs)))).ToList();
        AddPoints(plot, formats.Where(point => point.Format == null).Select(point => point.Row).ToList(), Colors.Gray, PointSymbol.Circle, PointSize.small);
        foreach (var group in formats.Where(point => point.Format != null)
                     .GroupBy(point => (point.Format!.Value.color, point.Format.Value.symbol, point.Format.Value.size, point.Format.Value.labeled))
                     .OrderByDescending(group => group.Min(point => point.Format!.Value.lastRuleIndex)))
        {
            var color = group.Key.color is { } ruleColor ? Color.FromColor(ruleColor) : Colors.Gray;
            var groupRows = group.Select(point => point.Row).ToList();
            AddPoints(plot, groupRows, color, group.Key.symbol ?? PointSymbol.Circle, group.Key.size ?? PointSize.small);
            if (group.Key.labeled)
                groupRows.ForEach(row => AddLabel(plot, row, color));
        }
    }

    protected override void AddOptions(IList<MenuItem> options)
    {
        var formatting = new MenuItem { Header = "Formatting..." };
        formatting.Click += (_, _) => ShowFormattingDialog();
        options.Add(formatting);
    }

    /// <summary>As FoldChangeVolcanoPlot.ShowFormattingDialog: the plot shows the rules as they change, and OK keeps them in the document.</summary>
    private void ShowFormattingDialog()
    {
        if (GroupComparisonDef is not { } def || OwnerWindow is not { } owner || _state?.DataSchema.SkylineWindow is not { } documentWindow)
            return;
        var builder = new MatchExpressionBuilder(_state.Document, def.PerProtein, _rows);
        var dlg = new VolcanoPlotFormattingDlg(builder, new SettingsCutoffs(), true, def.ColorRows, PreviewRules, ChooseTarget);
        dlg.ShowDialog<bool>(owner).ContinueWith(task =>
        {
            _previewRules = null;
            if (task.Result)
            {
                var defNew = def.ChangeColorRows(dlg.Rules);
                documentWindow.ModifyDocument("Change Group Comparison",
                    doc => GroupComparisonModel.ApplyChangesToDocument(doc, def.Name, defNew), AuditLogEntry.SettingsLogFunction);
                Settings.Default.GroupComparisonDefList = Settings.Default.GroupComparisonDefList.ChangeAdd(defNew);
            }
            _rowsVersion++;
            Update(_state);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void PreviewRules(IReadOnlyList<MatchRgbHexColor> rules)
    {
        _previewRules = rules;
        _rowsVersion++;
        if (_state != null)
            Update(_state);
    }

    protected override void Offer(LiveReportState state)
    {
        _state = state;
        if (_grid.IsRunning)
        {
            ShowMessage("Calculating...");
            return;
        }
        var rows = _grid.FoldChangeRows.OrderBy(row => row.FoldChangeResult.AdjustedPValue).ToList();
        _rows = rows;
        var plot = BeginPlot();
        var selected = new List<FoldChangeRow>();
        var others = new List<FoldChangeRow>();
        foreach (var row in rows)
        {
            if (Settings.Default.GroupComparisonShowSelection && selected.Count < MAX_SELECTED && IsSelected(state, row))
                selected.Add(row);
            else
                others.Add(row);
        }
        // Drawn first, beneath the points
        if (CutoffSettings.IsFoldChangeCutoffValid(Settings.Default.Log2FoldChangeCutoff))
        {
            plot.Add.VerticalLine(Settings.Default.Log2FoldChangeCutoff, 1, Colors.Black);
            plot.Add.VerticalLine(-Settings.Default.Log2FoldChangeCutoff, 1, Colors.Black);
        }
        if (CutoffSettings.IsPValueCutoffValid(Settings.Default.PValueCutoff))
            plot.Add.HorizontalLine(Settings.Default.PValueCutoff, 1, Colors.Black);
        AddFormattedPoints(plot, state.Document, others);
        foreach (var row in selected)
        {
            plot.Add.Marker(Log2FoldChange(row), NegLog10PValue(row), MarkerShape.FilledCircle, 8, Colors.Red);
            AddLabel(plot, row, Colors.Red);
        }
        plot.XLabel("Log2 Fold Change");
        plot.YLabel("-Log10 Adjusted P-Value");
        plot.Axes.Margins(bottom: 0);
        if (rows.Count > 0)
        {
            double maxX = Math.Max(1, rows.Max(row => Math.Abs(Log2FoldChange(row))));
            FullXRangeProvider = () => (-maxX * 1.05, maxX * 1.05);
        }
        ShowPlot();
    }

    private static IdentityPath RowPath(FoldChangeRow row) => row.Peptide?.IdentityPath ?? row.Protein.IdentityPath;

    // As DotPlotUtil.IsTargetSelected: the row's peptide or protein, or a node within it, is selected
    private static bool IsSelected(LiveReportState state, FoldChangeRow row)
    {
        var path = RowPath(row);
        return state.Selection.Any(selected => selected.Depth >= path.Depth && Equals(selected.GetPathTo(path.Depth), path));
    }

    private static string Label(FoldChangeRow row) => row.Peptide != null
        ? row.Peptide.DocNode.ModifiedTarget.DisplayName
        : ProteinMetadataManager.ProteinModalDisplayText(row.Protein.DocNode);

    private void ChooseNearestPoint(double x, double y, double unitsPerPixelX, double unitsPerPixelY)
    {
        if (unitsPerPixelX <= 0 || unitsPerPixelY <= 0)
            return;
        FoldChangeRow? nearest = null;
        double nearestDistance = CLICK_RADIUS;
        foreach (var row in _rows)
        {
            double dx = (Log2FoldChange(row) - x) / unitsPerPixelX;
            double dy = (NegLog10PValue(row) - y) / unitsPerPixelY;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance <= nearestDistance)
            {
                nearest = row;
                nearestDistance = distance;
            }
        }
        if (nearest != null)
            ChooseTarget(RowPath(nearest));
    }

    /// <summary>As FoldChangeVolcanoPlot's Properties: the cutoffs, which the plots show as they are typed.</summary>
    protected override Window CreatePropertiesDlg() => new VolcanoPlotPropertiesDlg(OnOptionsChanged);

    protected override void WriteData(TextWriter writer)
    {
        writer.WriteLine("Label\tLog2 Fold Change\t-Log10 Adjusted P-Value");
        foreach (var row in _rows)
        {
            writer.WriteLine(string.Join("\t", Label(row), Log2FoldChange(row).ToString(CultureInfo.CurrentCulture),
                NegLog10PValue(row).ToString(CultureInfo.CurrentCulture)));
        }
    }
}

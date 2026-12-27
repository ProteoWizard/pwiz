/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Properties;
using ScottPlot;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// Draws rows as the points of a graph, colored, shaped, sized and named as the formatting rules which match them say.
/// </summary>
internal sealed class FormattedPoints<TRow>
{
    private readonly Plot _plot;
    private readonly Func<TRow, double> _getX;
    private readonly Func<TRow, double> _getY;
    private readonly Func<TRow, string> _getLabel;
    private readonly PointLabelsPlot _labels = new(Settings.Default.GroupComparisonAvoidLabelOverlap);

    public FormattedPoints(Plot plot, Func<TRow, double> getX, Func<TRow, double> getY, Func<TRow, string> getLabel)
    {
        _plot = plot;
        _getX = getX;
        _getY = getY;
        _getLabel = getLabel;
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

    private void AddPoints(IReadOnlyList<TRow> rows, Color color, PointSymbol symbol, PointSize size)
    {
        if (rows.Count == 0)
            return;
        var scatter = _plot.Add.ScatterPoints(rows.Select(_getX).ToArray(), rows.Select(_getY).ToArray(), color);
        scatter.MarkerShape = MarkerShapeOf(symbol);
        scatter.MarkerSize = MarkerSize(size);
    }

    private void AddLabel(TRow row, Color color) => _labels.Add(_getLabel(row), _getX(row), _getY(row), color);

    /// <summary>
    /// Adds points grouped by what the rules that match them say. The points of an earlier rule are drawn over those of a
    /// later one, and those no rule matches, small and gray, beneath them all.
    /// </summary>
    public void Add(IReadOnlyList<TRow> rows, IEnumerable<MatchRgbHexColor> rules, Func<TRow, MatchExpression, bool> matches, PointSize defaultSize)
    {
        var validRules = rules.Where(rule => rule.MatchExpression != null).ToList();
        var formats = rows.Select(row => (Row: row,
            Format: PointFormat.ResolvePointFormat(validRules, rule => matches(row, rule.MatchExpression)))).ToList();
        AddPoints(formats.Where(point => point.Format == null).Select(point => point.Row).ToList(), Colors.Gray, PointSymbol.Circle, PointSize.small);
        foreach (var group in formats.Where(point => point.Format != null)
                     .GroupBy(point => (point.Format!.Value.color, point.Format.Value.symbol, point.Format.Value.size, point.Format.Value.labeled))
                     .OrderByDescending(group => group.Min(point => point.Format!.Value.lastRuleIndex)))
        {
            var color = group.Key.color is { } ruleColor ? Color.FromColor(ruleColor) : Colors.Gray;
            var groupRows = group.Select(point => point.Row).ToList();
            AddPoints(groupRows, color, group.Key.symbol ?? PointSymbol.Circle, group.Key.size ?? defaultSize);
            if (group.Key.labeled)
                groupRows.ForEach(row => AddLabel(row, color));
        }
    }

    /// <summary>Adds the selected points, large, red and named, and then every name, over all of the points.</summary>
    public void AddSelected(IReadOnlyList<TRow> rows)
    {
        AddPoints(rows, Colors.Red, PointSymbol.Circle, PointSize.large);
        foreach (var row in rows)
            AddLabel(row, Colors.Red);
        _plot.Add.Plottable(_labels);
    }
}

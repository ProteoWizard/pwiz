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
using System;
using System.Collections.Generic;
using System.Linq;
using pwiz.Skyline.EditUI;
using pwiz.Skyline.Model.Results;

// The namespace the Arrange Graphs dialog has always had
namespace pwiz.Skyline.EditUI
{
    /// <summary>How View > Arrange Graphs > Grouped deals the graphs among the panes.</summary>
    public enum GroupGraphsType { separated, distributed }

    /// <summary>How View > Arrange Graphs lays out the panes: tiled, in one row, or in one column.</summary>
    public enum DisplayGraphsType { Tiled, Row, Column }

    /// <summary>The order View > Arrange Graphs puts the graphs in.</summary>
    // ReSharper disable InconsistentNaming
    public enum GroupGraphsOrder { Position, Document, Acquired_Time }
    // ReSharper restore InconsistentNaming
}

namespace pwiz.Skyline.Controls.Layout
{
    /// <summary>
    /// The arithmetic of View > Arrange Graphs: how many rows of panes, which graphs are tabs of which pane,
    /// and how much of the area each row and column takes.
    /// </summary>
    public static class GraphArrangement
    {
        /// <summary>The most times taller than wide a tiled pane may be before the panes go into another row.</summary>
        public const double MAX_TILED_ASPECT_RATIO = 2;

        /// <summary>
        /// The rows <paramref name="groups"/> panes go in, in an area <paramref name="width"/> by <paramref name="height"/>:
        /// one for a row, one per pane for a column, and for tiles as many as keep each pane no more than
        /// <see cref="MAX_TILED_ASPECT_RATIO"/> times taller than wide, and never more than one per pane.
        /// </summary>
        public static int GetRowCount(int groups, DisplayGraphsType displayType, double width, double height)
        {
            groups = Math.Max(1, groups);
            switch (displayType)
            {
                case DisplayGraphsType.Row:
                    return 1;
                case DisplayGraphsType.Column:
                    return groups;
                default:
                    int rows = 1;
                    while (rows < groups && height / rows / (width / (groups / rows + (groups % rows > 0 ? 1 : 0))) > MAX_TILED_ASPECT_RATIO)
                        rows++;
                    return rows;
            }
        }

        /// <summary>
        /// The graphs dealt into <paramref name="groups"/> panes laid out in rows: the result is the rows, top to bottom,
        /// each a list of panes, left to right, each a list of the graphs tabbed in it. The first rows have the extra
        /// pane when the panes do not divide evenly. Separated fills each pane before going on to the next;
        /// distributed deals the graphs out over the panes like cards. Every pane has at least one graph.
        /// </summary>
        public static List<List<List<T>>> Arrange<T>(IList<T> graphs, int groups, GroupGraphsType groupType,
            DisplayGraphsType displayType, double width, double height)
        {
            groups = Math.Max(1, Math.Min(groups, graphs.Count));
            int rows = GetRowCount(groups, displayType, width, height);
            int longRows = groups % rows;
            int columnsShort = groups / rows;
            var tiles = new List<List<List<T>>>();
            for (int iRow = 0; iRow < rows; iRow++)
            {
                int columns = columnsShort + (iRow < longRows ? 1 : 0);
                tiles.Add(Enumerable.Range(0, columns).Select(_ => new List<T>()).ToList());
            }
            var panes = tiles.SelectMany(rowTiles => rowTiles).ToList();
            if (groupType == GroupGraphsType.distributed)
            {
                // As if dealing a card deck over the groups
                for (int iGraph = 0; iGraph < graphs.Count; iGraph++)
                    panes[iGraph % panes.Count].Add(graphs[iGraph]);
            }
            else
            {
                // Filling each group before continuing to the next
                int longGroups = graphs.Count % groups;
                int tabsShort = graphs.Count / groups;
                int iGraph = 0;
                for (int iGroup = 0; iGroup < panes.Count; iGroup++)
                {
                    int tabs = tabsShort + (iGroup < longGroups ? 1 : 0);
                    for (int iTab = 0; iTab < tabs; iTab++)
                        panes[iGroup].Add(graphs[iGraph++]);
                }
            }
            return tiles;
        }

        /// <summary>
        /// The share of the area left for rows or columns <paramref name="index"/> to <paramref name="count"/> - 1 that
        /// row or column <paramref name="index"/> leaves to the ones after it, splitting it off the one before, so that
        /// all of them end up the same size.
        /// </summary>
        public static double GetSplitProportion(int count, int index)
        {
            return (double) (count - index) / (count - index + 1);
        }

        /// <summary>
        /// The replicates in the order Document and Acquired Time put their chromatogram graphs: the document's order, or the
        /// time each was acquired, earliest first, with those of unknown time last.
        /// </summary>
        public static List<ChromatogramSet> GetReplicateOrder(MeasuredResults measuredResults, GroupGraphsOrder order)
        {
            var chromatograms = measuredResults?.Chromatograms.ToList() ?? new List<ChromatogramSet>();
            if (order == GroupGraphsOrder.Acquired_Time)
            {
                // A stable sort, so replicates acquired at the same time keep the document's order
                chromatograms = chromatograms.Select((chromatogramSet, index) => (chromatogramSet, index))
                    .OrderBy(pair => GetRunStartTime(pair.chromatogramSet) ?? DateTime.MaxValue)
                    .ThenBy(pair => GetRunStartTime(pair.chromatogramSet).HasValue ? 0 : 1)
                    .ThenBy(pair => pair.index)
                    .Select(pair => pair.chromatogramSet).ToList();
            }
            return chromatograms;
        }

        /// <summary>When the first of a replicate's files was acquired, or null when none says.</summary>
        public static DateTime? GetRunStartTime(ChromatogramSet chromatogramSet)
        {
            DateTime? runStartTime = null;
            foreach (var fileInfo in chromatogramSet.MSDataFileInfos)
            {
                if (fileInfo.RunStartTime.HasValue && (!runStartTime.HasValue || runStartTime.Value > fileInfo.RunStartTime.Value))
                    runStartTime = fileInfo.RunStartTime;
            }
            return runStartTime;
        }
    }
}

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
using System.Globalization;
using System.Linq;
using System.Text;

namespace pwiz.Common.SystemUtil
{
    /// <summary>
    /// The text a tree's state is saved as, "expansion|selection|top", for any kind of tree node. The expansion
    /// lists the indices of the expanded nodes among their siblings, each followed by its expanded children in
    /// parentheses, as "0(1,3),2". The selection is the index among the nodes showing of the node selected, then of
    /// any others in a multiple selection, singly or as ranges, as "4,2-5,9". The top is the index of the node
    /// showing at the top.
    /// </summary>
    public static class TreeStateFormat
    {
        public const char SEPARATOR = '|';

        /// <summary>
        /// The expansion of <paramref name="nodes"/> and the nodes under them.
        /// </summary>
        public static string GetExpansionString<TNode>(IEnumerable<TNode> nodes, Func<TNode, bool> isExpanded,
            Func<TNode, IEnumerable<TNode>> getChildren)
        {
            int index = 0;
            var result = new StringBuilder();
            foreach (var parent in nodes)
            {
                if (isExpanded(parent))
                {
                    if (result.Length > 0)
                        result.Append(',');
                    result.Append(index);
                    string children = GetExpansionString(getChildren(parent), isExpanded, getChildren);
                    if (children.Length != 0)
                        result.Append('(').Append(children).Append(')');
                }
                index++;
            }
            return result.ToString();
        }

        /// <summary>
        /// Applies <paramref name="action"/>, as expanding, to each node <paramref name="expansion"/> lists, parents
        /// before the children <paramref name="getChildren"/> then gives. False when it names a node the tree lacks.
        /// Throws a <see cref="FormatException"/> for an index that is not a number.
        /// </summary>
        public static bool TraverseExpansionString<TNode>(string expansion, IList<TNode> nodes,
            Func<TNode, IList<TNode>> getChildren, Action<TNode> action)
        {
            using (var data = expansion.GetEnumerator())
            {
                return Traverse(nodes, data, getChildren, action);
            }
        }

        private static bool Traverse<TNode>(IList<TNode> nodes, IEnumerator<char> data,
            Func<TNode, IList<TNode>> getChildren, Action<TNode> action)
        {
            bool finishedEnumerating = !data.MoveNext();
            int currentNode = 0;
            while (!finishedEnumerating)
            {
                char value = data.Current;
                switch (value)
                {
                    case ',':
                        finishedEnumerating = !data.MoveNext();
                        break;
                    case '(':
                        if (currentNode >= nodes.Count)
                            return false;
                        finishedEnumerating = Traverse(getChildren(nodes[currentNode]), data, getChildren, action);
                        break;
                    case ')':
                        return !data.MoveNext();
                    default: // value must be an integer
                        var dataIndex = new StringBuilder();
                        dataIndex.Append(value);
                        finishedEnumerating = !data.MoveNext();

                        while (!finishedEnumerating && data.Current != ',' && data.Current != '(' && data.Current != ')')
                        {
                            dataIndex.Append(data.Current);
                            finishedEnumerating = !data.MoveNext();
                        }

                        currentNode = int.Parse(dataIndex.ToString(), CultureInfo.InvariantCulture);
                        // if invalid node in tree, return false
                        if (currentNode >= nodes.Count)
                            return false;
                        action(nodes[currentNode]);
                        break;
                }
            }
            return true;
        }

        /// <summary>
        /// The selection of a tree that selects several nodes: the index of the node selected, then the indices of
        /// all the nodes in the selection, in order, consecutive ones as ranges.
        /// </summary>
        public static string GetMultipleSelectionString(int selectedIndex, IEnumerable<int> selectionIndices)
        {
            var selectedRanges = new StringBuilder();
            int rangeStart = -1;
            int prevSelection = -1;
            foreach (int index in selectionIndices)
            {
                if (rangeStart == -1)
                {
                    rangeStart = index;
                }
                else if (index != prevSelection + 1)
                {
                    AppendRange(selectedRanges, rangeStart, prevSelection);
                    rangeStart = index;
                }
                prevSelection = index;
            }
            if (rangeStart != -1)
                AppendRange(selectedRanges, rangeStart, prevSelection);
            return selectedIndex.ToString(CultureInfo.InvariantCulture) + @"," + selectedRanges;
        }

        private static void AppendRange(StringBuilder selectedRanges, int rangeStart, int prevSelection)
        {
            if (selectedRanges.Length > 0)
                selectedRanges.Append(',');
            if (rangeStart == prevSelection)
                selectedRanges.Append(rangeStart);
            else
                selectedRanges.AppendFormat(CultureInfo.InvariantCulture, @"{0}-{1}", rangeStart, prevSelection);
        }

        /// <summary>
        /// The index of the node selected, or -1 when it is not one of <paramref name="nodeCount"/> nodes showing,
        /// and in <paramref name="selectionIndices"/> the nodes in the selection with it: each range limited to the
        /// nodes showing, and single nodes up to the first that is not one of them. Throws a
        /// <see cref="FormatException"/> for an index that is not a number.
        /// </summary>
        public static int ParseMultipleSelectionString(string selection, int nodeCount, out IList<int> selectionIndices)
        {
            selectionIndices = new List<int>();
            string[] selections = selection.Split(',');
            int selectedIndex = int.Parse(selections[0], CultureInfo.InvariantCulture);
            if (selectedIndex < 0 || selectedIndex >= nodeCount)
                return -1;
            foreach (string part in selections.Skip(1))
            {
                if (part.Contains(@"-")) // a range and not a single element
                {
                    string[] range = part.Split('-');
                    int start = Math.Min(nodeCount - 1, Math.Max(0, int.Parse(range[0], CultureInfo.InvariantCulture)));
                    int end = Math.Min(nodeCount - 1, Math.Max(0, int.Parse(range[1], CultureInfo.InvariantCulture)));
                    for (int j = start; j <= end; j++)
                        selectionIndices.Add(j);
                }
                else
                {
                    int index = int.Parse(part, CultureInfo.InvariantCulture);
                    if (0 > index || index >= nodeCount)
                        break;
                    selectionIndices.Add(index);
                }
            }
            return selectedIndex;
        }
    }
}

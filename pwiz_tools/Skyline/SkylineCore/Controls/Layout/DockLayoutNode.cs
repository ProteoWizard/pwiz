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

namespace pwiz.Skyline.Controls.Layout
{
    /// <summary>
    /// The panes of a dock zone or floating window as a tree of splits: a leaf is one pane, and a split
    /// divides its area between two parts, side by side or one above the other. A ".sky.view" file
    /// keeps the same arrangement as a list of panes each splitting an earlier one; this converts
    /// between the two.
    /// </summary>
    public class DockLayoutNode
    {
        private DockLayoutNode(int pane, bool isSideBySide, DockLayoutNode first, DockLayoutNode second, double firstProportion)
        {
            Pane = pane;
            IsSideBySide = isSideBySide;
            First = first;
            Second = second;
            FirstProportion = firstProportion;
        }

        public static DockLayoutNode Leaf(int pane)
        {
            return new DockLayoutNode(pane, false, null, null, 1);
        }

        /// <summary>
        /// A split whose first part, at the left or the top, takes <paramref name="firstProportion"/> of the area.
        /// </summary>
        public static DockLayoutNode Split(bool isSideBySide, DockLayoutNode first, DockLayoutNode second, double firstProportion)
        {
            return new DockLayoutNode(-1, isSideBySide, first, second, firstProportion);
        }

        public bool IsLeaf => First == null;

        /// <summary>The index of the pane in <see cref="DockLayout.Panes"/>, for a leaf; otherwise -1.</summary>
        public int Pane { get; }

        /// <summary>For a split: whether its parts are left and right, rather than top and bottom.</summary>
        public bool IsSideBySide { get; }

        public DockLayoutNode First { get; }
        public DockLayoutNode Second { get; }
        public double FirstProportion { get; }

        /// <summary>The panes in the tree, left to right and top to bottom.</summary>
        public IEnumerable<int> Panes
        {
            get
            {
                if (IsLeaf)
                    return new[] { Pane };
                return First.Panes.Concat(Second.Panes);
            }
        }

        /// <summary>
        /// The tree a list of nested panes makes, or null for an empty list. A pane that names a previous pane
        /// not yet in the tree splits the last pane placed, as the docking library would show it.
        /// </summary>
        public static DockLayoutNode FromNestedPanes(IEnumerable<DockLayoutNestedPane> nestedPanes)
        {
            DockLayoutNode root = null;
            int lastPane = -1;
            foreach (var nestedPane in nestedPanes)
            {
                var leaf = Leaf(nestedPane.Pane);
                if (root == null)
                {
                    root = leaf;
                }
                else
                {
                    int prevPane = root.Panes.Contains(nestedPane.PrevPane) ? nestedPane.PrevPane : lastPane;
                    root = root.Replace(prevPane, prev => SplitWith(prev, leaf, nestedPane.Alignment, nestedPane.Proportion));
                }
                lastPane = nestedPane.Pane;
            }
            return root;
        }

        private static DockLayoutNode SplitWith(DockLayoutNode prev, DockLayoutNode added, DockLayoutAlignment alignment, double proportion)
        {
            proportion = Math.Max(0, Math.Min(1, proportion));
            switch (alignment)
            {
                case DockLayoutAlignment.Left:
                    return Split(true, added, prev, proportion);
                case DockLayoutAlignment.Top:
                    return Split(false, added, prev, proportion);
                case DockLayoutAlignment.Bottom:
                    return Split(false, prev, added, 1 - proportion);
                default:
                    return Split(true, prev, added, 1 - proportion);
            }
        }

        private DockLayoutNode Replace(int pane, Func<DockLayoutNode, DockLayoutNode> replace)
        {
            if (IsLeaf)
                return Pane == pane ? replace(this) : this;
            return Split(IsSideBySide, First.Replace(pane, replace), Second.Replace(pane, replace), FirstProportion);
        }

        /// <summary>
        /// The list of nested panes that makes this tree: each split's second part is its first pane docked to the
        /// right of or below the first pane of its first part.
        /// </summary>
        public List<DockLayoutNestedPane> ToNestedPanes()
        {
            var nestedPanes = new List<DockLayoutNestedPane>
            {
                new DockLayoutNestedPane { Pane = Panes.First() }
            };
            AddNestedPanes(nestedPanes);
            return nestedPanes;
        }

        private void AddNestedPanes(List<DockLayoutNestedPane> nestedPanes)
        {
            if (IsLeaf)
                return;
            nestedPanes.Add(new DockLayoutNestedPane
            {
                Pane = Second.Panes.First(),
                PrevPane = First.Panes.First(),
                Alignment = IsSideBySide ? DockLayoutAlignment.Right : DockLayoutAlignment.Bottom,
                Proportion = 1 - FirstProportion
            });
            First.AddNestedPanes(nestedPanes);
            Second.AddNestedPanes(nestedPanes);
        }

        /// <summary>
        /// The tree with only the panes <paramref name="keep"/> accepts, as the docking library shows a zone whose
        /// other panes have no showing windows: a split left with one part becomes that part. Null when no pane is kept.
        /// </summary>
        public DockLayoutNode Prune(Func<int, bool> keep)
        {
            if (IsLeaf)
                return keep(Pane) ? this : null;
            var first = First.Prune(keep);
            var second = Second.Prune(keep);
            if (first == null)
                return second;
            if (second == null)
                return first;
            if (ReferenceEquals(first, First) && ReferenceEquals(second, Second))
                return this;
            return Split(IsSideBySide, first, second, FirstProportion);
        }
    }
}

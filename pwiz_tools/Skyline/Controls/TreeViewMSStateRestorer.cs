/*
 * Original author: Trevor Killeen <killeent .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2013 University of Washington - Seattle, WA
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
using System.Windows.Forms;
using pwiz.Common.SystemUtil;

namespace pwiz.Skyline.Controls
{
    public class TreeViewMSStateRestorer : TreeViewStateRestorer
    {
        
        public TreeViewMSStateRestorer(TreeViewMS tree) : base(tree)
        {
        }

        protected new TreeViewMS Tree
        {
            get { return (TreeViewMS) base.Tree; }
        }


        /// <summary>
        /// <para>The selection string stores which nodes are selected in the graph. The first element
        /// is a single integer representing which node "the" selected node of the underlying TreeView.
        /// The remaining comma-separated elements in the string represent the indices of nodes
        /// that are selected according to the visual order of the nodes</para> 
        ///
        /// <para>These selections can be a single element (e.g. 1), a range (e.g. 1-7) or a disjoint selection
        /// consisting of multiple single elements and/or ranges (e.g. 1,3-6,8)</para>
        /// </summary>
        protected override string GenerateSelectionString()
        {
            var visibleNodes = VisibleNodes.Cast<TreeNodeMS>().ToList();
            int selectedIndex = visibleNodes.FindIndex(node => node.IsSelected);
            var selectionIndices = Enumerable.Range(0, visibleNodes.Count).Where(i => visibleNodes[i].IsInSelection);
            return TreeStateFormat.GetMultipleSelectionString(selectedIndex, selectionIndices);
        }

        public override void RestoreExpansionAndSelection(string persistentString)
        {
            if (!string.IsNullOrEmpty(persistentString))
            {
                string[] stateStrings = persistentString.Split('|');

                // check that the .view file will have the necessary information to rebuild the tree
                if (stateStrings.Length > 2)
                {

                    try
                    {
                        Tree.BeginUpdate();

                        Tree.AutoExpandSingleNodes = false;

                        ExpandTreeFromString(stateStrings[0]);

                        Tree.AutoExpandSingleNodes = true;

                        SelectTreeFromString(stateStrings[1]);
                        NextTopNode = GetTopNodeFromString(stateStrings[2]);

                        Tree.RestoredFromPersistentString = true;
                    }
                    catch (FormatException)
                    {
                        // Ignore and give up
                    }
                    finally
                    {
                        Tree.EndUpdate();
                        Tree.AutoExpandSingleNodes = true;
                    }
                }
            }
        }


        /// <summary>
        /// Reselects tree nodes from the persistent string data
        /// </summary>
        protected override void SelectTreeFromString(string persistentString)
        {
            IList<TreeNode> visualOrder = VisibleNodes.ToArray();
            int selectedIndex = TreeStateFormat.ParseMultipleSelectionString(persistentString, visualOrder.Count,
                out var selectionIndices);
            if (selectedIndex < 0)
                return;
            Tree.SelectedNode = visualOrder[selectedIndex];
            foreach (int index in selectionIndices)
                Tree.SelectNode((TreeNodeMS)visualOrder[index], true);
        }
    }
}

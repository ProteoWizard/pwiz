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

using System.Collections.Generic;
using System.Linq;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding.Entities;

namespace pwiz.Skyline.Model.Databinding
{
    /// <summary>
    /// Deletes the targets of the rows a user chose in a grid, whichever user interface shows the grid: the
    /// question to confirm it with, then the deletion as one step of Edit > Undo. A parent left with no
    /// children is deleted too.
    /// </summary>
    public class DocNodeDeleter
    {
        /// <param name="docNodes">The targets to delete, each counted once however often it is named.</param>
        public DocNodeDeleter(IEnumerable<SkylineDocNode> docNodes)
        {
            var identityPaths = new HashSet<IdentityPath>();
            DocNodes = docNodes.Where(node => identityPaths.Add(node.IdentityPath)).ToList();
        }

        public IList<SkylineDocNode> DocNodes { get; }

        /// <summary>The question to ask before deleting: the targets' own when they are all of one kind.</summary>
        public string ConfirmationMessage
        {
            get
            {
                var confirmationMessages = DocNodes.Select(node => node.GetDeleteConfirmation(DocNodes.Count)).Distinct().ToArray();
                return confirmationMessages.Length == 1
                    ? confirmationMessages[0]
                    : SkylineDocNode.GetGenericDeleteConfirmation(DocNodes.Count);
            }
        }

        /// <summary>Deletes the targets from the window's document, as the change named <paramref name="description"/>.</summary>
        public void Delete(ISkylineDocumentWindow window, string description)
        {
            DeleteIdentityPaths(window, description, new HashSet<IdentityPath>(DocNodes.Select(node => node.IdentityPath)));
        }

        public static void DeleteIdentityPaths(ISkylineDocumentWindow window, string description, HashSet<IdentityPath> identityPaths)
        {
            if (null == window)
                return;
            List<IdentityPath> deletedNodePaths = null;
            window.ModifyDocument(description,
                doc => DeleteNodes(doc, identityPaths, out deletedNodePaths),
                docPair => AuditLogEntry.CreateDeleteNodesEntry(docPair,
                    deletedNodePaths.Select(i => AuditLogEntry.GetNodeName(docPair.OldDoc, docPair.OldDoc.FindNode(i)).ToString()), deletedNodePaths.Count));
        }

        /// <summary>
        /// Deletes the targets a user selected in the tree of targets. Unlike the deletion of the rows of a grid, a parent left with
        /// no children stays, and the transitions of a precursor are deleted from its other isotope label types too.
        /// </summary>
        public static void DeleteSelectedNodes(ISkylineDocumentWindow window, string description, IEnumerable<IdentityPath> selectedPaths)
        {
            var selected = selectedPaths.ToHashSet();
            // A target whose parent is deleted goes with it
            var pathsByParent = selected.Where(path => !selected.Contains(path.Parent)).ToLookup(path => path.Parent);
            window.ModifyDocument(description,
                doc =>
                {
                    bool canSynchSiblings = !doc.Settings.PeptideSettings.Quantification.SimpleRatios;
                    foreach (var paths in pathsByParent)
                    {
                        var removeIds = paths.Select(path => path.Child.GlobalIndex).ToHashSet();
                        var parent = doc.FindNode(paths.Key);
                        if (canSynchSiblings && parent is TransitionGroupDocNode)
                            doc = (SrmDocument) doc.RemoveAllSynched(paths.Key.Parent, paths.Key.Child, removeIds);
                        else if (parent != null)
                            doc = (SrmDocument) doc.RemoveAll(paths.Key, removeIds);
                    }
                    return doc;
                },
                docPair =>
                {
                    var names = pathsByParent.SelectMany(paths => paths).Select(docPair.OldDoc.FindNode).Where(node => node != null)
                        .Select(node => AuditLogEntry.GetNodeName(docPair.OldDoc, node).ToString()).ToList();
                    return AuditLogEntry.CreateDeleteNodesEntry(docPair, names, names.Count);
                });
        }

        private static SrmDocument DeleteNodes(SrmDocument document, HashSet<IdentityPath> identityPathsToDelete, out List<IdentityPath> deletedPaths)
        {
            var newDocument = (SrmDocument)DeleteChildren(document, IdentityPath.ROOT, identityPathsToDelete, out deletedPaths);
            if (newDocument != null)
            {
                return newDocument;
            }
            return (SrmDocument)document.ChangeChildren(new DocNode[0]);
        }

        private static DocNode DeleteChildren(DocNode parent, IdentityPath identityPath, HashSet<IdentityPath> pathsToDelete, out List<IdentityPath> deletedPaths)
        {
            deletedPaths = new List<IdentityPath>();
            var docNodeParent = parent as DocNodeParent;
            if (docNodeParent == null)
            {
                return parent;
            }
            if (docNodeParent.Children.Count == 0)
            {
                return parent;
            }
            var newChildren = new List<DocNode>();
            foreach (var child in docNodeParent.Children)
            {
                var childPath = new IdentityPath(identityPath, child.Id);
                if (pathsToDelete.Contains(childPath))
                {
                    deletedPaths.Add(childPath);
                    continue;
                }

                List<IdentityPath> deletedChildPaths;
                var newChild = DeleteChildren(child, childPath, pathsToDelete, out deletedChildPaths);
                if (newChild != null)
                    newChildren.Add(newChild);
                deletedPaths.AddRange(deletedChildPaths);
            }
            if (newChildren.Count == 0)
            {
                deletedPaths.Clear();
                deletedPaths.Add(identityPath);
                return null;
            }

            if (docNodeParent.AutoManageChildren && docNodeParent.Children.Count != newChildren.Count)
            {
                docNodeParent = docNodeParent.ChangeAutoManageChildren(false);
            }
            return docNodeParent.ChangeChildren(newChildren);
        }
    }
}

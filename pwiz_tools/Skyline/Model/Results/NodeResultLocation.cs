/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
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
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// Identifies the unoptimized result of one precursor or transition in one file of one replicate,
    /// so that its annotations can be read and changed outside of the Document Grid.
    /// </summary>
    public class NodeResultLocation
    {
        /// <summary>
        /// Returns the location of the result of the precursor or transition at <paramref name="nodePath"/>
        /// in a replicate, or null if there is no single such result: the node has no results there,
        /// or has results in more than one file and <paramref name="fileInfo"/> does not choose one.
        /// </summary>
        public static NodeResultLocation Find(SrmDocument document, IdentityPath nodePath, int replicateIndex,
            ChromFileInfo fileInfo)
        {
            var locations = List(document, nodePath, replicateIndex, fileInfo).ToList();
            return locations.Count == 1 ? locations[0] : null;
        }

        /// <summary>
        /// Lists the results of the precursor or transition at <paramref name="nodePath"/> in a replicate,
        /// in every file of it or only in <paramref name="fileInfo"/> if that is not null.
        /// </summary>
        public static IEnumerable<NodeResultLocation> List(SrmDocument document, IdentityPath nodePath,
            int replicateIndex, ChromFileInfo fileInfo)
        {
            if (nodePath == null || replicateIndex < 0)
                return Enumerable.Empty<NodeResultLocation>();
            return GetUnoptimizedChromInfos(document.FindNode(nodePath), replicateIndex)
                .Select(chromInfo => chromInfo.FileId)
                .Where(fileId => fileInfo == null || ReferenceEquals(fileId, fileInfo.FileId))
                .Select(fileId => new NodeResultLocation(nodePath, replicateIndex, fileId));
        }

        public NodeResultLocation(IdentityPath nodePath, int replicateIndex, ChromFileInfoId fileId)
        {
            NodePath = nodePath;
            ReplicateIndex = replicateIndex;
            FileId = fileId;
        }

        public IdentityPath NodePath { get; }
        public int ReplicateIndex { get; }
        public ChromFileInfoId FileId { get; }

        public AnnotationDef.AnnotationTarget GetAnnotationTarget(SrmDocument document)
        {
            return document.FindNode(NodePath) is TransitionDocNode
                ? AnnotationDef.AnnotationTarget.transition_result
                : AnnotationDef.AnnotationTarget.precursor_result;
        }

        /// <summary>
        /// Returns the annotations of the result, or null if the document no longer has it.
        /// </summary>
        public Annotations GetAnnotations(SrmDocument document)
        {
            switch (document.FindNode(NodePath))
            {
                case TransitionGroupDocNode transitionGroupDocNode:
                    return FindChromInfo(transitionGroupDocNode.GetSafeChromInfo(ReplicateIndex))?.Annotations;
                case TransitionDocNode transitionDocNode:
                    return FindChromInfo(transitionDocNode.GetSafeChromInfo(ReplicateIndex))?.Annotations;
                default:
                    return null;
            }
        }

        public SrmDocument ChangeAnnotations(SrmDocument document, Annotations annotations)
        {
            DocNode newDocNode;
            switch (document.FindNode(NodePath))
            {
                case TransitionGroupDocNode transitionGroupDocNode:
                    newDocNode = transitionGroupDocNode.ChangeResults(ChangeChromInfo(transitionGroupDocNode.Results,
                        chromInfo => chromInfo.ChangeAnnotations(annotations)));
                    break;
                case TransitionDocNode transitionDocNode:
                    newDocNode = transitionDocNode.ChangeResults(ChangeChromInfo(transitionDocNode.Results,
                        chromInfo => chromInfo.ChangeAnnotations(annotations)));
                    break;
                default:
                    throw new InvalidOperationException($@"No precursor or transition at {NodePath}");
            }
            return (SrmDocument) document.ReplaceChild(NodePath.Parent, newDocNode);
        }

        private static IEnumerable<ChromInfo> GetUnoptimizedChromInfos(DocNode docNode, int replicateIndex)
        {
            switch (docNode)
            {
                case TransitionGroupDocNode transitionGroupDocNode:
                    return transitionGroupDocNode.GetSafeChromInfo(replicateIndex)
                        .Where(chromInfo => chromInfo.OptimizationStep == 0);
                case TransitionDocNode transitionDocNode:
                    return transitionDocNode.GetSafeChromInfo(replicateIndex)
                        .Where(chromInfo => chromInfo.OptimizationStep == 0);
                default:
                    return Enumerable.Empty<ChromInfo>();
            }
        }

        private T FindChromInfo<T>(IEnumerable<T> chromInfos) where T : ChromInfo
        {
            return chromInfos.FirstOrDefault(IsMatch);
        }

        private Results<T> ChangeChromInfo<T>(Results<T> results, Func<T, T> change) where T : ChromInfo
        {
            var chromInfoList = results[ReplicateIndex];
            for (int i = 0; i < chromInfoList.Count; i++)
            {
                if (IsMatch(chromInfoList[i]))
                    return results.ChangeAt(ReplicateIndex, chromInfoList.ChangeAt(i, change(chromInfoList[i])));
            }
            throw new InvalidOperationException($@"No result in replicate {ReplicateIndex} for {NodePath}");
        }

        private bool IsMatch(ChromInfo chromInfo)
        {
            return ReferenceEquals(chromInfo.FileId, FileId) && GetOptimizationStep(chromInfo) == 0;
        }

        private static int GetOptimizationStep(ChromInfo chromInfo)
        {
            switch (chromInfo)
            {
                case TransitionGroupChromInfo transitionGroupChromInfo:
                    return transitionGroupChromInfo.OptimizationStep;
                case TransitionChromInfo transitionChromInfo:
                    return transitionChromInfo.OptimizationStep;
                default:
                    return 0;
            }
        }
    }
}

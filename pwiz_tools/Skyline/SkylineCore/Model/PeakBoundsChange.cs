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
using pwiz.CommonMsData;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// A new start and end for the peak of a precursor, or of one of its transitions, in one file of a replicate.
    /// Times are measured times; no start and end removes the peak.
    /// </summary>
    public class PeakBoundsChange
    {
        public PeakBoundsChange(IdentityPath groupPath, Transition transition, string nameSet, MsDataFileUri filePath,
            double? startTime, double? endTime, PeakIdentification? identified)
        {
            GroupPath = groupPath;
            Transition = transition;
            NameSet = nameSet;
            FilePath = filePath;
            StartTime = startTime;
            EndTime = endTime;
            Identified = identified;
        }

        public IdentityPath GroupPath { get; }
        public Transition Transition { get; }
        public string NameSet { get; }
        public MsDataFileUri FilePath { get; }
        public double? StartTime { get; }
        public double? EndTime { get; }
        public PeakIdentification? Identified { get; }

        /// <summary>
        /// The document with the changes made, each a user's choice. The other precursors of a changed precursor's
        /// peptide whose retention times match get the same bounds in the same file, unless changed themselves.
        /// </summary>
        public static SrmDocument ChangePeakBounds(SrmDocument document, IEnumerable<PeakBoundsChange> changes)
        {
            SrmDocument beforeDefer = null;
            var changesArr = changes.ToArray();
            if (changesArr.Length > 1 && !document.DeferSettingsChanges)
            {
                beforeDefer = document;
                document = document.BeginDeferSettingsChanges();
            }

            var changedGroupIds = new HashSet<Tuple<IdentityPath, MsDataFileUri>>();
            var peptideChanges = new Dictionary<IdentityPath, Dictionary<MsDataFileUri, PeakBoundsChange>>();
            foreach (var change in changesArr)
            {
                var find = new SrmDocument.FindChromInfos(document, change.GroupPath, change.NameSet, change.FilePath);
                if (find.IndexInfo == -1)
                    continue;

                document = document.ChangePeak(change.GroupPath, change.NameSet, change.FilePath, change.Transition,
                    change.StartTime, change.EndTime, UserSet.TRUE, change.Identified, false);

                changedGroupIds.Add(Tuple.Create(change.GroupPath, change.FilePath));

                var peptidePath = change.GroupPath.Parent;
                if (!peptideChanges.TryGetValue(peptidePath, out var changesByFile))
                {
                    changesByFile = new Dictionary<MsDataFileUri, PeakBoundsChange>();
                    peptideChanges[peptidePath] = changesByFile;
                }
                if (!changesByFile.ContainsKey(change.FilePath))
                {
                    var transitionGroup = (TransitionGroupDocNode) document.FindNode(change.GroupPath);
                    if (transitionGroup.RelativeRT == RelativeRT.Matching)
                        changesByFile.Add(change.FilePath, change);
                }
            }

            // Other precursors with matching retention times get the same peak boundaries
            foreach (var entry in peptideChanges)
            {
                var peptide = (PeptideDocNode)document.FindNode(entry.Key);
                foreach (var change in entry.Value.Values)
                {
                    foreach (var transitionGroup in peptide.TransitionGroups)
                    {
                        if (transitionGroup.RelativeRT != RelativeRT.Matching)
                            continue;
                        var groupId = new IdentityPath(entry.Key, transitionGroup.TransitionGroup);
                        if (changedGroupIds.Contains(Tuple.Create(groupId, change.FilePath)))
                            continue;
                        if (null == TransitionGroupDocNode.FindChromInfo(document, transitionGroup, change.NameSet, change.FilePath))
                            continue;
                        document = document.ChangePeak(groupId, change.NameSet, change.FilePath, null,
                            change.StartTime, change.EndTime, UserSet.TRUE, change.Identified, true);
                    }
                }
            }
            return beforeDefer == null ? document : document.EndDeferSettingsChanges(beforeDefer, null);
        }

        /// <summary>
        /// The document with the peak found at a time in a precursor's chromatograms, or in those of one transition,
        /// integrated in place of the peak integrated now. The files whose integration is synchronized with this one,
        /// and the other precursors of the peptide whose retention times match, get the same bounds.
        /// <paramref name="getAlignment"/> is as for <see cref="GetSynchronizedChanges"/>.
        /// </summary>
        public static SrmDocument PickPeak(SrmDocument document, IdentityPath groupPath, string nameSet, MsDataFileUri filePath,
            Identity transitionId, double measuredTime, Func<MsDataFileUri, AlignmentFunction> getAlignment)
        {
            document = document.ChangePeak(groupPath, nameSet, filePath, transitionId, measuredTime, UserSet.TRUE);

            var activeTransitionGroup = (TransitionGroupDocNode) document.FindNode(groupPath);
            var activeChromInfo = TransitionGroupDocNode.FindChromInfo(document, activeTransitionGroup, nameSet, filePath);

            document = ChangePeakBounds(document, GetSynchronizedChanges(document, new PeakBoundsChange(groupPath, null, nameSet, filePath,
                activeChromInfo.StartRetentionTime.GetValueOrDefault(), activeChromInfo.EndRetentionTime.GetValueOrDefault(), null),
                getAlignment));

            if (activeTransitionGroup.RelativeRT != RelativeRT.Matching)
                return document;
            var peptide = (PeptideDocNode) document.FindNode(groupPath.Parent);
            // See if there are any other transition groups that should have their peak bounds set to the same value
            foreach (var transitionGroup in peptide.TransitionGroups)
            {
                if (transitionGroup.RelativeRT != RelativeRT.Matching)
                    continue;
                var matchingGroupPath = new IdentityPath(groupPath.Parent, transitionGroup.TransitionGroup);
                if (Equals(matchingGroupPath, groupPath) ||
                    TransitionGroupDocNode.FindChromInfo(document, transitionGroup, nameSet, filePath) == null)
                {
                    continue;
                }
                document = document.ChangePeak(matchingGroupPath, nameSet, filePath, null,
                    activeChromInfo.StartRetentionTime, activeChromInfo.EndRetentionTime, UserSet.TRUE, activeChromInfo.Identified, true);
            }
            return document;
        }

        /// <summary>
        /// The document with the peak of a precursor, or of one of its transitions when <paramref name="nodeTran"/> is
        /// given, removed in a file of a replicate, and in every other file of the replicates whose integration is
        /// synchronized with it, when it is.
        /// </summary>
        public static SrmDocument RemovePeak(SrmDocument document, int resultsIndex, ChromFileInfoId chromFileInfoId,
            IdentityPath groupPath, TransitionGroupDocNode nodeGroup, TransitionDocNode nodeTran)
        {
            return RemovePeak(document, resultsIndex, chromFileInfoId, groupPath, nodeGroup, nodeTran, true);
        }

        private static SrmDocument RemovePeak(SrmDocument document, int resultsIndex, ChromFileInfoId chromFileInfoId,
            IdentityPath groupPath, TransitionGroupDocNode nodeGroup, TransitionDocNode nodeTran, bool syncRecurse)
        {
            ChromInfo chromInfo;
            Transition transition;

            if (nodeTran == null)
            {
                chromInfo = nodeGroup.GetChromInfo(resultsIndex, chromFileInfoId);
                transition = null;
            }
            else
            {
                chromInfo = nodeTran.GetChromInfo(resultsIndex, chromFileInfoId);
                transition = nodeTran.Transition;
            }
            if (chromInfo == null)
                return document;

            var chromatograms = document.Settings.MeasuredResults?.Chromatograms;
            if (chromatograms != null && resultsIndex >= 0 && resultsIndex < chromatograms.Count)
            {
                var chromatogramSet = chromatograms[resultsIndex];
                var filePath = chromatogramSet.GetFileInfo(chromInfo.FileId)?.FilePath;
                document = document.ChangePeak(groupPath, chromatogramSet.Name, filePath, transition, 0, 0, UserSet.TRUE,
                    PeakIdentification.FALSE, false);
            }

            if (syncRecurse)
            {
                var syncTargets = document.GetSynchronizeIntegrationChromatogramSets().ToHashSet();
                for (var i = 0; i < document.MeasuredResults.Chromatograms.Count; i++)
                {
                    var chromSet = document.MeasuredResults.Chromatograms[i];
                    if (syncTargets.Contains(chromSet))
                    {
                        foreach (var info in chromSet.MSDataFileInfos.Where(info => !(resultsIndex == i && Equals(chromInfo.FileId, info.FileId))))
                            document = RemovePeak(document, i, info.FileId, groupPath, nodeGroup, nodeTran, false);
                    }
                }
            }

            return document;
        }

        /// <summary>
        /// The same change in every other file of the replicates whose integration is synchronized with the
        /// replicate of <paramref name="change"/>, for the files with chromatograms of its precursor; none when that
        /// replicate is not synchronized. <paramref name="getAlignment"/>, when given, maps each file's times to
        /// shared ones, so that the bounds are aligned between files; it gives null for a file not transformed.
        /// </summary>
        public static IEnumerable<PeakBoundsChange> GetSynchronizedChanges(SrmDocument document, PeakBoundsChange change,
            Func<MsDataFileUri, AlignmentFunction> getAlignment)
        {
            ChromatogramSet thisChromSet = null;
            var syncTargets = new List<ChromatogramSet>();
            foreach (var syncTarget in document.GetSynchronizeIntegrationChromatogramSets())
            {
                syncTargets.Add(syncTarget);
                if (thisChromSet == null && Equals(change.NameSet, syncTarget.Name))
                    thisChromSet = syncTarget;
            }

            if (thisChromSet == null)
                yield break; // This chromatogram is not selected for synchronized integration

            var thisFile = thisChromSet.FindFile(change.FilePath);

            var thisStart = change.StartTime;
            var thisEnd = change.EndTime;
            var regressionThis = getAlignment?.Invoke(change.FilePath);
            if (regressionThis != null)
            {
                thisStart = thisStart.HasValue ? regressionThis.GetY(thisStart.Value) : (double?) null;
                thisEnd = thisEnd.HasValue ? regressionThis.GetY(thisEnd.Value) : (double?) null;
            }

            var groupId = change.GroupPath.Child;
            var nodePep = (PeptideDocNode)document.FindNode(change.GroupPath.Parent);
            if (nodePep == null)
                throw new IdentityNotFoundException(groupId);
            var nodeGroup = (TransitionGroupDocNode)nodePep.FindNode(groupId);
            if (nodeGroup == null)
                throw new IdentityNotFoundException(groupId);

            foreach (var chromSet in syncTargets)
            {
                if (!document.Settings.MeasuredResults.TryLoadChromatogram(chromSet, nodePep, nodeGroup,
                    (float)document.Settings.TransitionSettings.Instrument.MzMatchTolerance, out var chromInfos))
                    continue;

                foreach (var info in chromSet.MSDataFileInfos)
                {
                    if (ReferenceEquals(thisChromSet, chromSet) && ReferenceEquals(thisFile, info.FileId) ||
                        chromInfos.IndexOf(info2 => Equals(info.FilePath, info2.FilePath)) == -1)
                        continue;

                    var start = thisStart;
                    var end = thisEnd;
                    var regression = getAlignment?.Invoke(info.FilePath);
                    if (regression != null)
                    {
                        start = start.HasValue ? regression.GetX(start.Value) : (double?) null;
                        end = end.HasValue ? regression.GetX(end.Value) : (double?) null;
                    }

                    yield return new PeakBoundsChange(change.GroupPath, null, chromSet.Name, info.FilePath,
                        start, end, null);
                }
            }
        }
    }
}

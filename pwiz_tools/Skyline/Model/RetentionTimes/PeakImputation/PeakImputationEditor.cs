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
using System.Threading;
using pwiz.Common.PeakFinding;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;

namespace pwiz.Skyline.Model.RetentionTimes.PeakImputation
{
    /// <summary>
    /// Which peak to use when changing peaks with <see cref="PeakImputationEditor.ChoosePeaks"/>.
    /// </summary>
    public enum PeakImputationChoice
    {
        /// <summary>
        /// The peak chosen by peak picking, marked as set by the user where it replaces another peak.
        /// </summary>
        picked,
        /// <summary>
        /// The imputed peak, marked as set by the user.
        /// </summary>
        imputed,
        /// <summary>
        /// Whatever automatic peak imputation would choose, not marked as set by the user.
        /// </summary>
        automatic,
    }

    /// <summary>
    /// Changes peak boundaries in a document by choosing between picked and imputed peaks, or by
    /// imputing the boundaries of other replicates from a peak the user chooses.
    /// Choices are made from the original document, so that a peak changed earlier does not
    /// change which peak is exemplary for a later change. The exception is the automatic choice,
    /// which chooses the exemplary peak after taking away the peaks set by the user.
    /// </summary>
    public class PeakImputationEditor
    {
        private SrmDocument _document;

        public PeakImputationEditor(SrmDocument document)
        {
            OriginalDocument = document;
            Imputer = new PeakBoundaryImputer(document);
            _document = document.BeginDeferSettingsChanges();
        }

        public SrmDocument OriginalDocument { get; }
        public PeakBoundaryImputer Imputer { get; }

        /// <summary>
        /// Changes the peaks of the molecule in the data files that the filter accepts.
        /// Returns true if any peak changed.
        /// </summary>
        public bool ChoosePeaks(IdentityPath peptidePath, Func<ReplicatePeakImputation, bool> fileFilter,
            PeakImputationChoice choice)
        {
            var peptideDocNode = (PeptideDocNode)OriginalDocument.FindNode(peptidePath);
            if (peptideDocNode == null)
            {
                return false;
            }

            var documentBefore = _document;
            var replicatePeaks = ReplicatePeakImputation.GetReplicatePeakImputations(Imputer, peptideDocNode)
                .Where(fileFilter).ToList();
            switch (choice)
            {
                case PeakImputationChoice.picked:
                    // Peaks which are already the picked peak stay as they are, so that they can still be exemplary
                    foreach (var replicatePeak in replicatePeaks.Where(peak => peak.Status != PeakImputationStatus.picked))
                    {
                        SetPeak(peptidePath, peptideDocNode, replicatePeak, replicatePeak.PickedPeak?.PeakBounds, UserSet.TRUE);
                    }
                    break;
                case PeakImputationChoice.imputed:
                    foreach (var replicatePeak in replicatePeaks.Where(peak => peak.ImputedPeak != null))
                    {
                        SetPeak(peptidePath, peptideDocNode, replicatePeak, replicatePeak.ImputedPeak.PeakBounds, UserSet.TRUE);
                    }
                    break;
                case PeakImputationChoice.automatic:
                    ChooseAutomaticPeaks(peptidePath, peptideDocNode, replicatePeaks, fileFilter);
                    break;
            }

            return !ReferenceEquals(documentBefore, _document);
        }

        /// <summary>
        /// Uses the current peak of the molecule in one data file as the exemplary peak: aligns its
        /// boundaries to every other data file and sets them there, marked as set by the user.
        /// Data files without an alignment are left as they are.
        /// Returns true if any peak changed.
        /// </summary>
        public bool ImputeFromFile(IdentityPath peptidePath, int replicateIndex, MsDataFileUri sourceFile)
        {
            var peptideDocNode = (PeptideDocNode)OriginalDocument.FindNode(peptidePath);
            if (peptideDocNode == null)
            {
                return false;
            }

            var replicatePeaks = ReplicatePeakImputation.GetReplicatePeakImputations(Imputer, peptideDocNode);
            var sourcePeak = replicatePeaks.FirstOrDefault(peak =>
                peak.ReplicateIndex == replicateIndex && Equals(peak.FilePath, sourceFile))?.CurrentPeak;
            if (sourcePeak == null)
            {
                return false;
            }

            var documentBefore = _document;
            foreach (var replicatePeak in replicatePeaks)
            {
                if (replicatePeak.ReplicateIndex == replicateIndex && Equals(replicatePeak.FilePath, sourceFile))
                {
                    continue;
                }

                var alignedPeak = Imputer.AlignPeakBounds(sourcePeak, sourceFile, replicatePeak.FilePath);
                if (alignedPeak != null)
                {
                    SetPeak(peptidePath, peptideDocNode, replicatePeak, alignedPeak, UserSet.TRUE);
                }
            }

            return !ReferenceEquals(documentBefore, _document);
        }

        /// <summary>
        /// Chooses the current peak of the molecule in one data file as the exemplary peak, or takes
        /// that choice away, and then imputes the peaks again in the other data files whose peaks
        /// were not set by the user.
        /// Choosing a data file takes away the choice of any other data file in the same batch, and
        /// marks the peak in the chosen data file as set by the user so that it stays where it is.
        /// Returns true if anything changed.
        /// </summary>
        public bool SetExemplary(IdentityPath peptidePath, int replicateIndex, MsDataFileUri filePath, bool exemplary)
        {
            var peptideDocNode = (PeptideDocNode)_document.FindNode(peptidePath);
            var measuredResults = _document.Settings.MeasuredResults;
            if (peptideDocNode?.Results == null || measuredResults == null)
            {
                return false;
            }

            var chosenPeak = ReplicatePeakImputation.GetReplicatePeakImputations(Imputer, peptideDocNode)
                .FirstOrDefault(peak => peak.ReplicateIndex == replicateIndex && Equals(peak.FilePath, filePath));
            if (chosenPeak == null || exemplary && chosenPeak.CurrentPeak == null)
            {
                return false;
            }

            var documentBefore = _document;
            string batchName = chosenPeak.ChromatogramSet.BatchName;
            bool resultsChanged = false;
            var newResults = new List<ChromInfoList<PeptideChromInfo>>();
            for (int iReplicate = 0; iReplicate < peptideDocNode.Results.Count; iReplicate++)
            {
                var peptideChromInfos = peptideDocNode.Results[iReplicate];
                bool sameBatch = iReplicate < measuredResults.Chromatograms.Count &&
                                 measuredResults.Chromatograms[iReplicate].BatchName == batchName;
                var newChromInfos = new List<PeptideChromInfo>();
                foreach (var peptideChromInfo in peptideChromInfos)
                {
                    var newChromInfo = peptideChromInfo;
                    if (iReplicate == replicateIndex && ReferenceEquals(peptideChromInfo.FileId, chosenPeak.ChromFileInfo.FileId))
                    {
                        newChromInfo = peptideChromInfo.ChangeExemplary(exemplary);
                    }
                    else if (exemplary && sameBatch)
                    {
                        newChromInfo = peptideChromInfo.ChangeExemplary(false);
                    }
                    resultsChanged = resultsChanged || !ReferenceEquals(newChromInfo, peptideChromInfo);
                    newChromInfos.Add(newChromInfo);
                }
                newResults.Add(new ChromInfoList<PeptideChromInfo>(newChromInfos));
            }

            if (resultsChanged)
            {
                _document = (SrmDocument)_document.ReplaceChild(peptidePath.Parent,
                    peptideDocNode.ChangeResults(new Results<PeptideChromInfo>(newResults)));
            }

            if (exemplary && !chosenPeak.SetByUser)
            {
                SetPeak(peptidePath, peptideDocNode, chosenPeak, chosenPeak.CurrentPeak, UserSet.TRUE);
            }

            var changedDocNode = (PeptideDocNode)_document.FindNode(peptidePath);
            bool IsImputable(ReplicatePeakImputation replicatePeak)
            {
                return !replicatePeak.SetByUser &&
                       !(replicatePeak.ReplicateIndex == replicateIndex && Equals(replicatePeak.FilePath, filePath));
            }
            ChooseAutomaticPeaks(peptidePath, changedDocNode,
                ReplicatePeakImputation.GetReplicatePeakImputations(Imputer, changedDocNode).Where(IsImputable),
                IsImputable);

            return !ReferenceEquals(documentBefore, _document);
        }

        /// <summary>
        /// Returns the document with all of the changes made so far.
        /// </summary>
        public SrmDocument GetModifiedDocument(CancellationToken cancellationToken)
        {
            return _document.EndDeferSettingsChanges(OriginalDocument,
                new SrmSettingsChangeMonitor(new SilentProgressMonitor(cancellationToken), string.Empty,
                    new ProgressStatus()));
        }

        /// <summary>
        /// Puts back the picked peaks first, so that the exemplary peak is chosen from peaks which are
        /// not set by the user, as it is when results are imported. Then replaces the picked peaks
        /// which are too far from the imputed peak.
        /// </summary>
        private void ChooseAutomaticPeaks(IdentityPath peptidePath, PeptideDocNode peptideDocNode,
            IEnumerable<ReplicatePeakImputation> replicatePeaks, Func<ReplicatePeakImputation, bool> fileFilter)
        {
            foreach (var replicatePeak in replicatePeaks)
            {
                SetPeak(peptidePath, peptideDocNode, replicatePeak, replicatePeak.PickedPeak?.PeakBounds, UserSet.FALSE);
            }

            var pickedDocNode = UpdateResultsSummary((PeptideDocNode)_document.FindNode(peptidePath));
            foreach (var replicatePeak in ReplicatePeakImputation.GetReplicatePeakImputations(Imputer, pickedDocNode)
                         .Where(fileFilter).Where(peak => peak.AutomaticIsImputed))
            {
                SetPeak(peptidePath, pickedDocNode, replicatePeak, replicatePeak.ImputedPeak.PeakBounds, UserSet.REINTEGRATED);
            }
        }

        /// <summary>
        /// Returns the molecule with its precursor results updated from its transition results.
        /// Changing peaks while settings changes are deferred changes only the transitions, but the
        /// exemplary peak is chosen by looking at the peak boundaries and UserSet of the precursors.
        /// </summary>
        private PeptideDocNode UpdateResultsSummary(PeptideDocNode peptideDocNode)
        {
            return peptideDocNode.ChangeSettings(_document.Settings, new SrmSettingsDiff(_document.Settings, true));
        }

        private void SetPeak(IdentityPath peptidePath, PeptideDocNode peptideDocNode,
            ReplicatePeakImputation replicatePeak, PeakBounds peakBounds, UserSet userSet)
        {
            foreach (var transitionGroupDocNode in peptideDocNode.TransitionGroups)
            {
                var chromInfos = transitionGroupDocNode.GetSafeChromInfo(replicatePeak.ReplicateIndex)
                    .Where(chromInfo => ReferenceEquals(chromInfo.FileId, replicatePeak.ChromFileInfo.FileId))
                    .ToList();
                if (chromInfos.Count == 0)
                {
                    continue;
                }

                var groupPath = new IdentityPath(peptidePath, transitionGroupDocNode.TransitionGroup);
                // Changing a peak to the same boundaries usually keeps the old UserSet value,
                // so remove the peak first if the value has to change.
                if (peakBounds != null && chromInfos.Any(chromInfo => chromInfo.UserSet != userSet))
                {
                    _document = _document.ChangePeak(groupPath, replicatePeak.ChromatogramSet.Name,
                        replicatePeak.FilePath, null, null, null, userSet, null, false);
                }
                _document = _document.ChangePeak(groupPath, replicatePeak.ChromatogramSet.Name,
                    replicatePeak.FilePath, null, peakBounds?.StartTime, peakBounds?.EndTime, userSet, null, false);
            }
        }
    }
}

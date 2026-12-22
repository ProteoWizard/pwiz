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
using pwiz.Common.PeakFinding;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.Results;

namespace pwiz.Skyline.Model.RetentionTimes.PeakImputation
{
    /// <summary>
    /// How the current peak of a molecule in one data file relates to peak imputation.
    /// </summary>
    public enum PeakImputationStatus
    {
        /// <summary>
        /// There is no peak.
        /// </summary>
        missing,
        /// <summary>
        /// The peak is the one that peak picking chose.
        /// </summary>
        picked,
        /// <summary>
        /// The peak was not chosen by peak picking or by the user, so it came from the imputed peak.
        /// </summary>
        imputed,
        /// <summary>
        /// The peak was set by the user, by Apply Peak or by importing peak boundaries.
        /// </summary>
        user_set,
    }

    /// <summary>
    /// The peak picked by peak picking, the imputed peak, and the current peak of a molecule in one data file.
    /// </summary>
    public class ReplicatePeakImputation
    {
        /// <summary>
        /// How far apart two retention times can be, in minutes, and still be the same peak boundary.
        /// </summary>
        private const double TIME_TOLERANCE = 0.001;

        /// <summary>
        /// Returns one item for each data file in which the molecule has results.
        /// </summary>
        public static IList<ReplicatePeakImputation> GetReplicatePeakImputations(PeakBoundaryImputer imputer,
            PeptideDocNode peptideDocNode)
        {
            var result = new List<ReplicatePeakImputation>();
            var measuredResults = imputer.Settings.MeasuredResults;
            if (measuredResults == null || peptideDocNode == null)
            {
                return result;
            }

            bool anyReintegrated = peptideDocNode.AnyReintegratedPeaks();
            for (int replicateIndex = 0; replicateIndex < measuredResults.Chromatograms.Count; replicateIndex++)
            {
                var chromatogramSet = measuredResults.Chromatograms[replicateIndex];
                var chromInfos = peptideDocNode.TransitionGroups
                    .SelectMany(tg => tg.GetSafeChromInfo(replicateIndex))
                    .Where(chromInfo => chromInfo.OptimizationStep == 0).ToList();
                foreach (var chromFileInfo in chromatogramSet.MSDataFileInfos)
                {
                    var fileChromInfos = chromInfos
                        .Where(chromInfo => ReferenceEquals(chromInfo.FileId, chromFileInfo.FileId)).ToList();
                    if (fileChromInfos.Count == 0)
                    {
                        continue;
                    }

                    var pickedPeak = fileChromInfos
                        .Select(chromInfo => anyReintegrated ? chromInfo.ReintegratedPeak : chromInfo.OriginalPeak)
                        .FirstOrDefault(peak => peak != null);
                    var imputedPeak =
                        imputer.GetImputedPeakQuick(peptideDocNode, chromatogramSet, chromFileInfo.FilePath);
                    result.Add(new ReplicatePeakImputation(replicateIndex, chromatogramSet, chromFileInfo,
                        GetCurrentPeak(fileChromInfos), IsSetByUser(fileChromInfos), pickedPeak, imputedPeak,
                        imputer.IsAcceptable(pickedPeak?.PeakBounds, imputedPeak)));
                }
            }

            return result;
        }

        public ReplicatePeakImputation(int replicateIndex, ChromatogramSet chromatogramSet, ChromFileInfo chromFileInfo,
            PeakBounds currentPeak, bool setByUser, ScoredPeakBounds pickedPeak, ImputedPeak imputedPeak,
            bool pickedPeakAcceptable)
        {
            ReplicateIndex = replicateIndex;
            ChromatogramSet = chromatogramSet;
            ChromFileInfo = chromFileInfo;
            CurrentPeak = currentPeak;
            PickedPeak = pickedPeak;
            ImputedPeak = imputedPeak;
            PickedPeakAcceptable = pickedPeakAcceptable;
            SetByUser = setByUser;
            Status = GetStatus(currentPeak, setByUser, pickedPeak);
        }

        public int ReplicateIndex { get; }
        public ChromatogramSet ChromatogramSet { get; }
        public ChromFileInfo ChromFileInfo { get; }
        public MsDataFileUri FilePath
        {
            get { return ChromFileInfo.FilePath; }
        }

        /// <summary>
        /// The integration boundaries the document has now, or null if there is no peak.
        /// </summary>
        public PeakBounds CurrentPeak { get; }

        /// <summary>
        /// The peak chosen by peak picking: the peak scoring model if the document has been reintegrated,
        /// otherwise the peak chosen when the results were imported.
        /// </summary>
        public ScoredPeakBounds PickedPeak { get; }

        /// <summary>
        /// The peak boundaries from the exemplary peak aligned to this data file, or null if there is
        /// no exemplary peak or no alignment for this file.
        /// </summary>
        public ImputedPeak ImputedPeak { get; }

        /// <summary>
        /// True if the picked peak is within the imputation tolerances of the imputed peak,
        /// so that automatic imputation keeps the picked peak.
        /// </summary>
        public bool PickedPeakAcceptable { get; }

        public PeakImputationStatus Status { get; }

        /// <summary>
        /// True if the user chose the current peak, or chose to have no peak, so that imputation leaves it as it is.
        /// </summary>
        public bool SetByUser { get; }

        /// <summary>
        /// True if automatic imputation calls for the imputed peak but the data file has no peak,
        /// which happens when no peak can be integrated at the imputed boundaries, for example
        /// because a poor retention time alignment puts them outside the extracted chromatogram.
        /// </summary>
        public bool ImputedPeakNotIntegrated
        {
            get { return CurrentPeak == null && !SetByUser && AutomaticIsImputed; }
        }

        /// <summary>
        /// True if the exemplary peak came from this data file.
        /// </summary>
        public bool IsExemplary
        {
            get
            {
                var source = ImputedPeak?.ExemplaryPeak?.Source;
                if (source == null || source.LibraryName != null || source.FilePath == null)
                {
                    return false;
                }

                return source.ReplicateName == ChromatogramSet.Name && source.FilePath == FilePath.ToString();
            }
        }

        /// <summary>
        /// The peak that automatic peak imputation would choose: the picked peak if it is acceptable,
        /// otherwise the imputed peak.
        /// </summary>
        public PeakBounds AutomaticPeak
        {
            get
            {
                return AutomaticIsImputed ? ImputedPeak.PeakBounds : PickedPeak?.PeakBounds;
            }
        }

        /// <summary>
        /// True if automatic peak imputation would replace the picked peak with the imputed peak.
        /// </summary>
        public bool AutomaticIsImputed
        {
            get { return !PickedPeakAcceptable && ImputedPeak != null; }
        }

        public static bool SamePeakBounds(PeakBounds peakBounds1, PeakBounds peakBounds2)
        {
            if (peakBounds1 == null || peakBounds2 == null)
            {
                return peakBounds1 == null && peakBounds2 == null;
            }

            return Math.Abs(peakBounds1.StartTime - peakBounds2.StartTime) < TIME_TOLERANCE &&
                   Math.Abs(peakBounds1.EndTime - peakBounds2.EndTime) < TIME_TOLERANCE;
        }

        private static PeakImputationStatus GetStatus(PeakBounds currentPeak, bool setByUser, ScoredPeakBounds pickedPeak)
        {
            if (currentPeak == null)
            {
                return PeakImputationStatus.missing;
            }

            if (pickedPeak != null && SamePeakBounds(currentPeak, pickedPeak.PeakBounds))
            {
                return PeakImputationStatus.picked;
            }

            // Without a picked peak, for example because no peak passed the q value cutoff when
            // reintegrating, a peak came from imputation or from the user
            return setByUser ? PeakImputationStatus.user_set : PeakImputationStatus.imputed;
        }

        public static PeakBounds GetCurrentPeak(IList<TransitionGroupChromInfo> chromInfos)
        {
            var startTimes = chromInfos.Where(chromInfo => chromInfo.StartRetentionTime.HasValue)
                .Select(chromInfo => (double)chromInfo.StartRetentionTime.Value).ToList();
            var endTimes = chromInfos.Where(chromInfo => chromInfo.EndRetentionTime.HasValue)
                .Select(chromInfo => (double)chromInfo.EndRetentionTime.Value).ToList();
            if (startTimes.Count == 0 || endTimes.Count == 0)
            {
                return null;
            }

            double startTime = startTimes.Min();
            double endTime = endTimes.Max();
            if (startTime >= endTime)
            {
                return null;
            }

            return new PeakBounds(startTime, endTime);
        }

        private static bool IsSetByUser(IEnumerable<TransitionGroupChromInfo> chromInfos)
        {
            return chromInfos.Any(chromInfo =>
                chromInfo.UserSet == UserSet.TRUE || chromInfo.UserSet == UserSet.IMPORTED ||
                chromInfo.UserSet == UserSet.MATCHED);
        }
    }
}

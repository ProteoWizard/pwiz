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

using System.Threading;
using pwiz.Common.DataBinding.Attributes;
using pwiz.Skyline.Model.ElementLocators;
using pwiz.Skyline.Model.Hibernate;
using pwiz.Skyline.Model.RetentionTimes.PeakImputation;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Model.Databinding.Entities
{
    /// <summary>
    /// A row in the Peak Imputation Replicates window: the picked, imputed and current peak of
    /// a molecule in one data file.
    /// </summary>
    [InvariantDisplayName(nameof(PeakImputationResult))]
    public class PeakImputationResult : SkylineObject
    {
        private readonly ReplicatePeakImputation _replicatePeak;

        public PeakImputationResult(Peptide peptide, ReplicatePeakImputation replicatePeak)
        {
            _replicatePeak = replicatePeak;
            var replicate = new Replicate(peptide.DataSchema, replicatePeak.ReplicateIndex);
            PeptideResult = new PeptideResult(peptide, new ResultFile(replicate, replicatePeak.ChromFileInfo.FileId, 0));
        }

        protected override SkylineDataSchema GetDataSchema()
        {
            return PeptideResult.DataSchema;
        }

        public override ElementRef GetElementRef()
        {
            return PeptideResult.GetElementRef();
        }

        public Peptide Peptide
        {
            get { return PeptideResult.Peptide; }
        }

        public Replicate Replicate
        {
            get { return PeptideResult.GetResultFile().Replicate; }
        }

        public PeptideResult PeptideResult { get; }

        public string ImputationStatus
        {
            get
            {
                switch (_replicatePeak.Status)
                {
                    case PeakImputationStatus.picked:
                        return EntitiesResources.PeakImputationResult_ImputationStatus_Picked;
                    case PeakImputationStatus.imputed:
                        return EntitiesResources.PeakImputationResult_ImputationStatus_Imputed;
                    case PeakImputationStatus.user_set:
                        return EntitiesResources.PeakImputationResult_ImputationStatus_User_set;
                    default:
                        return EntitiesResources.PeakImputationResult_ImputationStatus_Missing;
                }
            }
        }

        /// <summary>
        /// True if the exemplary peak came from this data file. Setting it to true makes the current
        /// peak in this data file the exemplary peak, and imputes the peaks of every other data file
        /// from it. Setting it to false does nothing: choosing a different exemplary peak is how to
        /// stop this one from being exemplary.
        /// </summary>
        public bool Exemplary
        {
            get { return _replicatePeak.IsExemplary; }
            set
            {
                if (!value || Exemplary)
                {
                    return;
                }

                var peptidePath = PeptideResult.Peptide.IdentityPath;
                ModifyDocument(EditColumnDescription(nameof(Exemplary), value), document =>
                {
                    var editor = new PeakImputationEditor(document);
                    if (!editor.ImputeFromFile(peptidePath, _replicatePeak.ReplicateIndex, _replicatePeak.FilePath))
                    {
                        return document;
                    }
                    return editor.GetModifiedDocument(CancellationToken.None);
                });
            }
        }

        [ChildDisplayName("Picked{0}")]
        public ScoredPeakValue PickedPeak
        {
            get { return ScoredPeakValue.FromScoredPeak(_replicatePeak.PickedPeak); }
        }

        [ChildDisplayName("Imputed{0}")]
        [Format(Formats.RETENTION_TIME)]
        public PrecursorResult.ImputedPeakBounds ImputedPeak
        {
            get { return PrecursorResult.ImputedPeakBounds.FromPeakBounds(_replicatePeak.ImputedPeak?.PeakBounds); }
        }

        /// <summary>
        /// True if the picked peak is close enough to the imputed peak that automatic imputation keeps it.
        /// </summary>
        public bool PickedPeakAcceptable
        {
            get { return _replicatePeak.PickedPeakAcceptable; }
        }

        [ChildDisplayName("Current{0}")]
        [Format(Formats.RETENTION_TIME)]
        public PrecursorResult.ImputedPeakBounds CurrentPeak
        {
            get { return PrecursorResult.ImputedPeakBounds.FromPeakBounds(_replicatePeak.CurrentPeak); }
        }

        public ReplicatePeakImputation GetReplicatePeakImputation()
        {
            return _replicatePeak;
        }

        public override string ToString()
        {
            return PeptideResult.GetResultFile().ToString();
        }
    }
}

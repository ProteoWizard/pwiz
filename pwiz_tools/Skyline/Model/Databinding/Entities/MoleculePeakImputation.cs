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
using pwiz.Common.DataBinding.Attributes;
using pwiz.Skyline.Model.RetentionTimes.PeakImputation;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Model.Databinding.Entities
{
    /// <summary>
    /// A row in the Peak Imputation window: a molecule, its exemplary peak, and how many of its
    /// peaks are picked, imputed, set by the user or missing.
    /// </summary>
    [InvariantDisplayName(nameof(MoleculePeakImputation))]
    public class MoleculePeakImputation : SkylineObject
    {
        private readonly Lazy<IList<ReplicatePeakImputation>> _replicatePeaks;

        public MoleculePeakImputation(Peptide peptide)
        {
            Peptide = peptide;
            _replicatePeaks = new Lazy<IList<ReplicatePeakImputation>>(() =>
                ReplicatePeakImputation.GetReplicatePeakImputations(DataSchema.PeakBoundaryImputer, Peptide.DocNode));
        }

        protected override SkylineDataSchema GetDataSchema()
        {
            return Peptide.DataSchema;
        }

        public Peptide Peptide { get; }

        [ChildDisplayName("Exemplary{0}")]
        public SourcedPeakValue ExemplaryPeak
        {
            get
            {
                return SourcedPeakValue.FromSourcedPeak(DataSchema.PeakBoundaryImputer.GetExemplaryPeak(Peptide.DocNode));
            }
        }

        public int PickedPeakCount
        {
            get { return CountStatus(PeakImputationStatus.picked); }
        }

        public int ImputedPeakCount
        {
            get { return CountStatus(PeakImputationStatus.imputed); }
        }

        public int UserSetPeakCount
        {
            get { return CountStatus(PeakImputationStatus.user_set); }
        }

        public int MissingPeakCount
        {
            get { return CountStatus(PeakImputationStatus.missing); }
        }

        /// <summary>
        /// The number of picked peaks that are farther from the imputed peak than the imputation settings allow.
        /// </summary>
        public int UnacceptablePickedPeakCount
        {
            get { return GetReplicatePeaks().Count(peak => peak.PickedPeak != null && peak.AutomaticIsImputed); }
        }

        /// <summary>
        /// Explains why the molecule's peaks were not imputed, or why some replicates have no peak
        /// where automatic imputation would put one. Null if there is nothing to explain.
        /// </summary>
        public string ImputationWarning
        {
            get
            {
                if (!SrmDocument.Settings.PeptideSettings.Imputation.HasImputation)
                {
                    return null;
                }

                if (PeakBoundaryImputer.IsNotDetected(Peptide.DocNode) &&
                    DataSchema.PeakBoundaryImputer.GetExemplaryPeak(Peptide.DocNode) == null)
                {
                    return EntitiesResources.MoleculePeakImputation_ImputationWarning_Not_detected;
                }

                int notIntegratedCount = GetReplicatePeaks().Count(peak => peak.ImputedPeakNotIntegrated);
                if (notIntegratedCount == 0)
                {
                    return null;
                }

                return string.Format(EntitiesResources.MoleculePeakImputation_ImputationWarning_Not_integrated, notIntegratedCount);
            }
        }

        public IList<ReplicatePeakImputation> GetReplicatePeaks()
        {
            return _replicatePeaks.Value;
        }

        public override string ToString()
        {
            return Peptide.ToString();
        }

        private int CountStatus(PeakImputationStatus status)
        {
            return GetReplicatePeaks().Count(peak => peak.Status == status);
        }
    }
}

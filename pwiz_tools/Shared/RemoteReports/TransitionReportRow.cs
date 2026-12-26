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

namespace pwiz.Skyline.RemoteReports
{
    /// <summary>
    /// One row of a transition report (row source Transition, sublist Results!*): a transition and
    /// one of its results. <see cref="TransitionReportColumn.All"/> has the Skyline column that each
    /// field is. The fields that come from a result are null for a transition with no results.
    /// </summary>
    public struct TransitionReportRow
    {
        public string Protein;
        public string ProteinAccession;
        public string ProteinGene;
        public string Peptide;
        public string PeptideModifiedSequenceUnimodIds;
        public int? PrecursorCharge;
        public double? PrecursorMz;
        public double? IsotopeDotProduct;
        public double? DetectionQValue;
        public string FragmentIon;
        public int? ProductCharge;
        public double? ProductMz;
        public double? Area;
        public double? Background;
        public double? RetentionTime;
        public double? StartTime;
        public double? EndTime;
        public double? Fwhm;
        public double? ShapeCorrelation;
        public bool? Truncated;
        public string ReplicateName;
        public string FileName;
        public double? TicArea;

        /// <summary>
        /// The time in the .sky, which does not say its time zone. Skyline's own report has the
        /// exact time, from the .skyd.
        /// </summary>
        public DateTime? AcquiredTime;
    }
}

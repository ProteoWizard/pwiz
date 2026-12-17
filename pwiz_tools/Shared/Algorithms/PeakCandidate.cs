/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Mythos 5.2) <noreply .at. anthropic.com>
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

namespace pwiz.Algorithms
{
    /// <summary>
    /// One place a peptide may have eluted in a run: a peak for each of its precursors that has
    /// one. A peak detector proposes candidates; it does not rank them. Choosing the best
    /// candidate is the job of a peak score (see <see cref="IPeakScorer"/>).
    /// </summary>
    /// <param name="PrecursorPeaks">One element per precursor, in the order of
    /// <see cref="PeptideChromatograms.Precursors"/>. A null element means no peak was found for
    /// that precursor at this elution. At least one element is not null.</param>
    public sealed record PeakCandidate(IReadOnlyList<PrecursorPeak> PrecursorPeaks)
    {
        public override string ToString()
        {
            return string.Join(@"; ", PrecursorPeaks);
        }
    }
}

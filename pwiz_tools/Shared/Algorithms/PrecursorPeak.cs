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
    /// The peak of one precursor: where its transitions elute.
    /// </summary>
    /// <param name="Bounds">The start and end of the peak, shared by every transition of the
    /// precursor unless <paramref name="TransitionBounds"/> says otherwise.</param>
    /// <param name="ApexTime">The retention time in minutes of the top of the peak.</param>
    /// <param name="TransitionBounds">Optional narrower boundaries for individual transitions, in
    /// the order of <see cref="PrecursorChromatograms.Chromatograms"/>. Null when every transition
    /// uses <paramref name="Bounds"/>; a null element means that transition uses <paramref name="Bounds"/>.</param>
    public sealed record PrecursorPeak(
        TimeRange Bounds,
        double ApexTime,
        IReadOnlyList<TimeRange?> TransitionBounds = null)
    {
        /// <summary>
        /// The boundaries that apply to one transition.
        /// </summary>
        public TimeRange GetTransitionBounds(int transitionIndex)
        {
            if (TransitionBounds == null || transitionIndex >= TransitionBounds.Count)
                return Bounds;
            return TransitionBounds[transitionIndex] ?? Bounds;
        }

        public override string ToString()
        {
            return $@"{ApexTime:F3} {Bounds}";
        }
    }
}

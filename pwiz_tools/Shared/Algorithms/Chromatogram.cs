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
    /// The chromatogram of one transition: the signal of one precursor or fragment ion over time.
    /// The lists are the host's own data and must not be modified.
    /// </summary>
    /// <param name="Times">Retention times in minutes, strictly increasing.</param>
    /// <param name="Intensities">The intensity at each time; same length as <paramref name="Times"/>.</param>
    /// <param name="Source">The kind of scan the signal was extracted from.</param>
    /// <param name="ProductMz">The m/z of the ion that was extracted.</param>
    /// <param name="Name">Label for the ion as the host shows it ("y7", "precursor [M+1]"). For
    /// messages and diagnostics only; may be null.</param>
    /// <param name="MassErrors">The mass error in parts per million at each time, or null when the
    /// host did not record mass errors.</param>
    /// <param name="LibraryIntensity">The intensity the host expects for this ion relative to the
    /// other ions of the same precursor (a spectral library intensity for fragment ions, an isotope
    /// distribution proportion for precursor ions), or null when it has no expectation.</param>
    /// <param name="IsQuantitative">False when the host does not use this transition for
    /// quantification. Such a chromatogram can still help to find the peak.</param>
    public sealed record Chromatogram(
        IReadOnlyList<float> Times,
        IReadOnlyList<float> Intensities,
        ChromatogramSource Source,
        double ProductMz,
        string Name = null,
        IReadOnlyList<float> MassErrors = null,
        double? LibraryIntensity = null,
        bool IsQuantitative = true)
    {
        public int PointCount
        {
            get { return Times.Count; }
        }

        public override string ToString()
        {
            return $@"{Name ?? Source.ToString()} {ProductMz:F4} ({PointCount} points)";
        }
    }
}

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
    /// Every chromatogram of one peptide or molecule in one run - the unit of work for peak
    /// detection, integration and scoring. It carries its own <see cref="Context"/> and
    /// <see cref="Sample"/>, so a list of these is a complete input for an algorithm that looks at
    /// many peptides at once (see <see cref="IRunPeakDetector"/>).
    /// </summary>
    /// <param name="Id">Opaque identifier the host uses to map results back to its own data.
    /// Unique within one run. Do not parse it.</param>
    /// <param name="Name">Display text for the peptide (modified sequence or molecule name). For
    /// messages and diagnostics only.</param>
    /// <param name="Precursors">The peptide's precursors. Results that are "per precursor" are in
    /// this order.</param>
    /// <param name="Context">What the host knows about where the peak should be. Never null.</param>
    /// <param name="Sample">The run the chromatograms come from, or null when the host does not say.</param>
    public sealed record PeptideChromatograms(
        string Id,
        string Name,
        IReadOnlyList<PrecursorChromatograms> Precursors,
        PeakContext Context,
        SampleInfo Sample = null)
    {
        public override string ToString()
        {
            return $@"{Name ?? Id} ({Precursors.Count} precursors)";
        }
    }
}

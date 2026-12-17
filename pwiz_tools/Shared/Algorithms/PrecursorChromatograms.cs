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
    /// All the chromatograms of one precursor: one charge state and isotope label type of a
    /// peptide or molecule.
    /// </summary>
    /// <param name="Id">Opaque identifier the host uses to map results back to its own data.
    /// Unique within one <see cref="PeptideChromatograms"/>. Do not parse it.</param>
    /// <param name="PrecursorMz">The m/z of the precursor ion.</param>
    /// <param name="Charge">The charge of the precursor ion; negative for negative ion mode.</param>
    /// <param name="LabelType">The host's name for the isotope label type ("light", "heavy").</param>
    /// <param name="IsStandard">True when this precursor is an internal standard that the other
    /// precursors of the peptide are measured against.</param>
    /// <param name="Chromatograms">One chromatogram per transition. Results that are "per
    /// transition" are in this order.</param>
    public sealed record PrecursorChromatograms(
        string Id,
        double PrecursorMz,
        int Charge,
        string LabelType,
        bool IsStandard,
        IReadOnlyList<Chromatogram> Chromatograms)
    {
        public override string ToString()
        {
            return $@"{PrecursorMz:F4} {LabelType} ({Chromatograms.Count} transitions)";
        }
    }
}

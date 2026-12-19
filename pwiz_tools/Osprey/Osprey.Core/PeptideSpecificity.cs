/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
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

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// Which termini of a peptide are specific cleavages of the digest's enzyme (or the protein's
    /// own ends), from its most specific occurrence in the database; a decoy has its target's. A
    /// semi-specific search makes the classes; a library that does not say is fully specific.
    /// The values are those of the blib's <c>PeptideSpecificity.Specificity</c> column.
    /// </summary>
    public enum PeptideSpecificity : byte
    {
        /// <summary>Both termini specific, the default.</summary>
        full = 0,
        /// <summary>Only the C-terminus specific.</summary>
        c_term_only = 1,
        /// <summary>Only the N-terminus specific.</summary>
        n_term_only = 2,
        /// <summary>Neither terminus specific.</summary>
        nonspecific = 3,
    }

    public static class PeptideSpecificityExtensions
    {
        /// <summary>True when the peptide's N-terminus is a specific cleavage.</summary>
        public static bool NTermSpecific(this PeptideSpecificity specificity)
        {
            return specificity == PeptideSpecificity.full || specificity == PeptideSpecificity.n_term_only;
        }

        /// <summary>True when the peptide's C-terminus is a specific cleavage.</summary>
        public static bool CTermSpecific(this PeptideSpecificity specificity)
        {
            return specificity == PeptideSpecificity.full || specificity == PeptideSpecificity.c_term_only;
        }
    }
}

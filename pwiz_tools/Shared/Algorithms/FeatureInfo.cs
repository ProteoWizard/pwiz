/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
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

namespace pwiz.Algorithms
{
    /// <summary>
    /// One row of an <see cref="AbundanceMatrix"/>: a transition, a peptide (molecule) or a
    /// protein (molecule list), depending on the matrix's <see cref="AbundanceLevel"/>.
    /// The parent identifiers let an algorithm group rows without the host having to split
    /// the matrix for it: a peptide-level normalization that wants per-protein groups reads
    /// <see cref="ProteinId"/>; a transition rollup is given one peptide's transitions but can
    /// still tell precursors apart through <see cref="PrecursorId"/>.
    /// </summary>
    /// <param name="Id">Opaque identifier the host uses to map results back to its own data.
    /// Unique within one matrix. Do not parse it.</param>
    /// <param name="Name">Display text for the feature (modified sequence, molecule name, protein
    /// name, or a transition label). For messages and diagnostics only.</param>
    /// <param name="ProteinId">Identifier of the protein (molecule list) the row belongs to; null at
    /// the protein level. A peptide shared by several proteins appears once per protein, each row
    /// with its own <see cref="ProteinId"/> and the same <see cref="PeptideId"/>.</param>
    /// <param name="PeptideId">Identifier of the peptide (molecule) the row belongs to; null at the
    /// protein level.</param>
    /// <param name="PrecursorId">Identifier of the precursor the row belongs to; set at the
    /// transition level only.</param>
    /// <param name="RetentionTime">Retention time in minutes representative of the feature across
    /// the samples (Skyline supplies the mean apex time of the quantified peaks), or null when no
    /// peak was found anywhere. Retention-time dependent normalization uses it as the x value.</param>
    /// <param name="IsStandard">True when the feature is a global normalization standard, which a
    /// normalization algorithm may treat as an anchor rather than an analyte.</param>
    public sealed record FeatureInfo(
        string Id,
        string Name,
        string ProteinId = null,
        string PeptideId = null,
        string PrecursorId = null,
        double? RetentionTime = null,
        bool IsStandard = false)
    {
        public override string ToString()
        {
            return Name ?? Id;
        }
    }
}

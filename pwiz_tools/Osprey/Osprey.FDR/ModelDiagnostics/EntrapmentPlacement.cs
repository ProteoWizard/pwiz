/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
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

using System.Collections.Generic;

namespace pwiz.Osprey.FDR.ModelDiagnostics
{
    /// <summary>
    /// Where the searched library's entrapment peptides sit: on entrapment proteins of their
    /// own (the standard design, the <c>_p_target</c> accessions), or on real target proteins
    /// (the protein-aware audit, where an entrapment peptide can collect the protein evidence a
    /// false target would). The FDP views split their entrapment counts by this, so a
    /// protein-aware step that boosts targets on detected proteins shows as the two halves
    /// diverging. Each half is read against the whole list, with the other half left in it
    /// and in the pool the half stands for. For the half on target proteins the host protein
    /// of each target and each such entrapment precursor is kept too, so a hit can be
    /// weighted by how much of its host the search did not report.
    /// </summary>
    public sealed class EntrapmentPlacement
    {
        /// <summary>Library base-ids of the entrapment peptides placed on real target proteins.</summary>
        public HashSet<uint> OnTargetProteinBaseIds { get; } = new HashSet<uint>();

        /// <summary>Entrapment peptides on real target proteins, over the library's targets.</summary>
        public double RatioOnTargetProteins { get; set; }

        /// <summary>Entrapment peptides on entrapment proteins of their own, over the library's targets.</summary>
        public double RatioOnEntrapmentProteins { get; set; }

        /// <summary>True when the library carries entrapment on target proteins, so a split is worth showing.</summary>
        public bool HasEntrapmentOnTargetProteins
        {
            get { return OnTargetProteinBaseIds.Count > 0; }
        }

        /// <summary>True when <paramref name="baseId"/> is an entrapment peptide placed on a real target protein.</summary>
        public bool IsOnTargetProtein(uint baseId)
        {
            return OnTargetProteinBaseIds.Contains(baseId);
        }

        /// <summary>
        /// Host protein index by library base-id, for the targets and for the entrapment placed
        /// on target proteins. A precursor listing several proteins is held by the first. Empty
        /// unless the library carries entrapment on target proteins.
        /// </summary>
        public Dictionary<uint, int> HostProteinByBaseId { get; } = new Dictionary<uint, int>();

        /// <summary>
        /// Library target precursors per host protein, indexed as <see cref="HostProteinByBaseId"/>'s
        /// values. Null when no host proteins were recorded.
        /// </summary>
        public int[] TargetPrecursorsByProtein { get; set; }

        /// <summary>True when host proteins were recorded, so the coverage-weighted estimate can be made.</summary>
        public bool HasHostProteins
        {
            get { return TargetPrecursorsByProtein != null && TargetPrecursorsByProtein.Length > 0; }
        }

        /// <summary>The host protein index of <paramref name="baseId"/>, or <see cref="NO_HOST_PROTEIN"/>.</summary>
        public int HostProteinOf(uint baseId)
        {
            return HostProteinByBaseId.TryGetValue(baseId, out int protein) ? protein : NO_HOST_PROTEIN;
        }

        /// <summary>The host protein index of a precursor that has none recorded.</summary>
        public const int NO_HOST_PROTEIN = -1;
    }
}

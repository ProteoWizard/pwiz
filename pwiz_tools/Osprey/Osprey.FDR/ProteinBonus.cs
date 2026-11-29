/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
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
using pwiz.Osprey.Core;

namespace pwiz.Osprey.FDR
{
    /// <summary>
    /// The post-classifier protein boost (<c>--protein-boost bonus</c>): after a run's protein-blind
    /// model has scored it, a score bonus for the evidence the run's other confident detections give
    /// a candidate's protein, and the run's q-values computed again from the bonused scores. A pure
    /// function of its inputs, independent of row order.
    ///
    /// <para>For one run: the set S is the run's target precursors at run precursor q at or below the
    /// set q. The evidence of a peptide is the number of OTHER distinct peptides in S on its protein,
    /// the largest over its accessions; a peptide is never evidence for itself. A row's bonus is
    /// weight x ln(1 + evidence), and it is added only to a row scoring at or above the lowest score in
    /// S, so the bonus can reorder candidates already near the run's confident set but cannot carry
    /// a row up from far below it. A decoy reads exactly its paired target's evidence, so it gets what
    /// a false target would at that spot.</para>
    ///
    /// <para>The model is not retrained and never sees the evidence: what the protein contributes is
    /// one fixed, monotone term, so its strength is the weight and nothing the training learns.</para>
    /// </summary>
    public static class ProteinBonus
    {
        /// <summary>
        /// One run's bonused scores, in row order. <paramref name="bonusByRow"/> is each row's bonus
        /// before the threshold gate (a function of its peptide alone), and <paramref name="threshold"/>
        /// the lowest score in S, at or above which the bonus applies. When S is empty every bonus is 0
        /// and the threshold is <see cref="double.MaxValue"/>: finite, so a JSON file can hold it.
        /// </summary>
        public static double[] Apply(ProteinBonusRequest request, IReadOnlyList<uint> entryIds,
            IReadOnlyList<bool> isDecoys, IReadOnlyList<double> scores, IReadOnlyList<double> runPrecursorQvalues,
            out double[] bonusByRow, out double threshold)
        {
            var membership = request.Membership;
            int count = entryIds.Count;
            var peptideOfRow = new int[count];
            var inSet = new bool[membership.PeptideCount];
            threshold = double.MaxValue;
            for (int r = 0; r < count; r++)
            {
                int peptide = membership.PeptideOf(entryIds[r] & PercolatorEntry.BASE_ID_MASK);
                peptideOfRow[r] = peptide;
                if (isDecoys[r] || peptide < 0 || !(runPrecursorQvalues[r] <= request.SetQ))
                    continue;
                inSet[peptide] = true;
                if (TotalOrder.Greater(threshold, scores[r]))
                    threshold = scores[r];
            }

            var setPeptidesByProtein = new int[membership.ProteinCount];
            for (int peptide = 0; peptide < inSet.Length; peptide++)
            {
                if (!inSet[peptide])
                    continue;
                foreach (int protein in membership.ProteinsOf(peptide))
                    setPeptidesByProtein[protein]++;
            }

            // A peptide's bonus, once: the evidence is a small integer, and the bonus a function of it.
            var bonusByPeptide = new double?[membership.PeptideCount];
            bonusByRow = new double[count];
            var bonused = new double[count];
            for (int r = 0; r < count; r++)
            {
                int peptide = peptideOfRow[r];
                double bonus = 0;
                if (peptide >= 0)
                {
                    if (!bonusByPeptide[peptide].HasValue)
                        bonusByPeptide[peptide] = BonusFor(request.Weight, Evidence(membership, setPeptidesByProtein, inSet, peptide));
                    bonus = bonusByPeptide[peptide].Value;
                }
                bonusByRow[r] = bonus;
                bonused[r] = Add(scores[r], bonus, threshold);
            }
            return bonused;
        }

        /// <summary>
        /// A score with its bonus when it reaches <paramref name="threshold"/>: the one operation the first
        /// pass applies to its rows and the second pass to a rescored row, so that an unmoved row's score
        /// is the same bits in both.
        /// </summary>
        public static double Add(double score, double bonus, double threshold)
        {
            return score >= threshold ? score + bonus : score;
        }

        /// <summary>The bonus of a peptide with <paramref name="evidence"/> other confident peptides on its protein.</summary>
        public static double BonusFor(double weight, int evidence)
        {
            return evidence <= 0 ? 0 : weight * DeterministicMath.Log(1.0 + evidence);
        }

        private static int Evidence(ProteinBestMembership membership, int[] setPeptidesByProtein, bool[] inSet, int peptide)
        {
            int self = inSet[peptide] ? 1 : 0;
            int evidence = 0;
            foreach (int protein in membership.ProteinsOf(peptide))
                evidence = Math.Max(evidence, setPeptidesByProtein[protein] - self);
            return evidence;
        }
    }

    /// <summary>What a run's first pass asked of the post-classifier protein boost.</summary>
    public sealed class ProteinBonusRequest
    {
        /// <param name="membership">Which peptides sit on which proteins.</param>
        /// <param name="weight">The bonus per unit of ln(1 + evidence), on the run's calibrated score scale.</param>
        /// <param name="setQ">The run precursor q at or below which a target counts as evidence.</param>
        public ProteinBonusRequest(ProteinBestMembership membership, double weight, double setQ)
        {
            if (!(weight > 0))
                throw new ArgumentOutOfRangeException(nameof(weight), @"The protein bonus weight must be positive.");
            if (!(setQ > 0 && setQ < 1))
                throw new ArgumentOutOfRangeException(nameof(setQ), @"The protein bonus set q must be between 0 and 1.");
            Membership = membership ?? throw new ArgumentNullException(nameof(membership));
            Weight = weight;
            SetQ = setQ;
        }

        public ProteinBestMembership Membership { get; }

        /// <summary>The bonus per unit of ln(1 + evidence).</summary>
        public double Weight { get; }

        /// <summary>The run precursor q at or below which a target counts as evidence.</summary>
        public double SetQ { get; }
    }
}

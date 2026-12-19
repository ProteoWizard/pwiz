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

using System;
using System.Collections.Generic;
using System.Linq;
using pwiz.Quasar.Search;

namespace pwiz.Quasar.Candidates
{
    /// <summary>
    /// The candidate filter of the raw-scan mode: a target-decoy competition on the index-step
    /// hyperscore over every candidate PSM of the run, separately for each precursor charge and
    /// <see cref="Specificity"/> of peptide (one group per charge when the search does not split by
    /// specificity, since every PSM is then added as fully specific). A decoy carries its target's
    /// specificity, so each group is a fair competition of its own, and a fully specific peptide is
    /// not held to the threshold the far more numerous semi-specific ones set. The q at a score is
    /// the decoys over the targets scoring at or above it (ties share it), made monotone (the lowest
    /// q at that score or below), so the PSMs with q at most the cut are exactly those scoring at or
    /// above one threshold per group, the same for targets and decoys. Only the hyperscores are
    /// held (4 bytes and a label per PSM).
    /// </summary>
    public sealed class HyperscoreFilter
    {
        /// <summary>The default q cut.</summary>
        public const double DEFAULT_Q = 0.7;

        private readonly Dictionary<(int Charge, Specificity Specificity), (List<float> Scores, List<bool> Decoys)> _byGroup =
            new Dictionary<(int Charge, Specificity Specificity), (List<float> Scores, List<bool> Decoys)>();

        private Dictionary<(int Charge, Specificity Specificity), float> _thresholds;

        /// <summary>Adds a PSM of a fully specific peptide (or of a search not split by specificity).</summary>
        public void Add(int charge, float hyperscore, bool decoy)
        {
            Add(charge, Specificity.full, hyperscore, decoy);
        }

        /// <summary>Adds a PSM of a peptide of <paramref name="specificity"/>.</summary>
        public void Add(int charge, Specificity specificity, float hyperscore, bool decoy)
        {
            if (!_byGroup.TryGetValue((charge, specificity), out var list))
            {
                list = (new List<float>(), new List<bool>());
                _byGroup.Add((charge, specificity), list);
            }
            list.Scores.Add(hyperscore);
            list.Decoys.Add(decoy);
        }

        /// <summary>
        /// Works out each group's threshold for <paramref name="q"/> and releases the scores;
        /// <see cref="Summary"/> then tells what each group keeps.
        /// </summary>
        public void Compute(double q)
        {
            _thresholds = new Dictionary<(int Charge, Specificity Specificity), float>();
            Summary = new List<ChargeSummary>();
            foreach (var group in _byGroup.Keys.OrderBy(g => g.Charge).ThenBy(g => g.Specificity))
            {
                var (scores, decoys) = _byGroup[group];
                var keys = scores.ToArray();
                var labels = decoys.ToArray();
                var summary = Compete(keys, labels, q);
                summary.Charge = group.Charge;
                summary.Specificity = group.Specificity;
                _thresholds[group] = summary.Threshold;
                Summary.Add(summary);
            }
            _byGroup.Clear();
        }

        /// <summary>What each group (charge, then specificity) kept, after <see cref="Compute"/>.</summary>
        public List<ChargeSummary> Summary { get; private set; }

        /// <summary>True for a fully specific PSM of this charge and score that the filter keeps (after <see cref="Compute"/>).</summary>
        public bool Passes(int charge, float hyperscore)
        {
            return Passes(charge, Specificity.full, hyperscore);
        }

        /// <summary>True for a PSM of this charge, specificity and score that the filter keeps (after <see cref="Compute"/>).</summary>
        public bool Passes(int charge, Specificity specificity, float hyperscore)
        {
            return _thresholds.TryGetValue((charge, specificity), out float threshold) && hyperscore >= threshold;
        }

        /// <summary>
        /// The lowest score whose q is at most <paramref name="q"/> (positive infinity when none
        /// is), with the targets and decoys at or above it; reorders <paramref name="decoys"/> best
        /// score first and leaves <paramref name="scores"/> as given.
        /// </summary>
        public static ChargeSummary Compete(float[] scores, bool[] decoys, double q)
        {
            var negated = new float[scores.Length];
            for (int i = 0; i < scores.Length; i++)
                negated[i] = -scores[i];
            Array.Sort(negated, decoys);
            var summary = new ChargeSummary { Threshold = float.PositiveInfinity, Psms = scores.Length };
            int targets = 0, decoyCount = 0;
            for (int i = 0; i < negated.Length; i++)
            {
                if (decoys[i])
                    decoyCount++;
                else
                    targets++;
                // The q of a tie group is taken at its last PSM.
                if (i + 1 < negated.Length && negated[i + 1] == negated[i])
                    continue;
                double fdr = (double)decoyCount / Math.Max(targets, 1);
                if (fdr <= q)
                {
                    summary.Threshold = -negated[i];
                    summary.KeptTargets = targets;
                    summary.KeptDecoys = decoyCount;
                }
            }
            summary.Decoys = decoyCount;
            return summary;
        }

        /// <summary>One group's competition: a charge and a specificity.</summary>
        public sealed class ChargeSummary
        {
            public int Charge { get; set; }
            public Specificity Specificity { get; set; }
            public long Psms { get; set; }
            public long Decoys { get; set; }
            public long KeptTargets { get; set; }
            public long KeptDecoys { get; set; }

            /// <summary>The lowest hyperscore kept; positive infinity when nothing is.</summary>
            public float Threshold { get; set; }
        }
    }
}

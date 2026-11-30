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

namespace pwiz.Quasar.Rescoring
{
    /// <summary>
    /// The candidate filter of the raw-scan mode: a target-decoy competition on the index-step
    /// hyperscore over every candidate PSM of the run, separately for each precursor charge. The q
    /// at a score is the decoys over the targets scoring at or above it (ties share it), made
    /// monotone (the lowest q at that score or below), so the PSMs with q at most the cut are
    /// exactly those scoring at or above one threshold per charge, the same for targets and decoys.
    /// Only the hyperscores are held (4 bytes and a label per PSM).
    /// </summary>
    public sealed class HyperscoreFilter
    {
        /// <summary>The default q cut.</summary>
        public const double DEFAULT_Q = 0.7;

        private readonly Dictionary<int, (List<float> Scores, List<bool> Decoys)> _byCharge =
            new Dictionary<int, (List<float> Scores, List<bool> Decoys)>();

        private Dictionary<int, float> _thresholds;

        /// <summary>Adds a PSM.</summary>
        public void Add(int charge, float hyperscore, bool decoy)
        {
            if (!_byCharge.TryGetValue(charge, out var list))
            {
                list = (new List<float>(), new List<bool>());
                _byCharge.Add(charge, list);
            }
            list.Scores.Add(hyperscore);
            list.Decoys.Add(decoy);
        }

        /// <summary>
        /// Works out each charge's threshold for <paramref name="q"/> and releases the scores;
        /// <see cref="Summary"/> then tells what each charge keeps.
        /// </summary>
        public void Compute(double q)
        {
            _thresholds = new Dictionary<int, float>();
            Summary = new List<ChargeSummary>();
            foreach (var charge in _byCharge.Keys.OrderBy(z => z))
            {
                var (scores, decoys) = _byCharge[charge];
                var keys = scores.ToArray();
                var labels = decoys.ToArray();
                var summary = Compete(keys, labels, q);
                summary.Charge = charge;
                _thresholds[charge] = summary.Threshold;
                Summary.Add(summary);
            }
            _byCharge.Clear();
        }

        /// <summary>What each charge kept, after <see cref="Compute"/>.</summary>
        public List<ChargeSummary> Summary { get; private set; }

        /// <summary>True for a PSM of this charge and score that the filter keeps (after <see cref="Compute"/>).</summary>
        public bool Passes(int charge, float hyperscore)
        {
            return _thresholds.TryGetValue(charge, out float threshold) && hyperscore >= threshold;
        }

        /// <summary>
        /// The lowest score whose q is at most <paramref name="q"/> (positive infinity when none
        /// is), with the targets and decoys at or above it; sorts the arrays, best first.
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

        /// <summary>One charge's competition.</summary>
        public sealed class ChargeSummary
        {
            public int Charge { get; set; }
            public long Psms { get; set; }
            public long Decoys { get; set; }
            public long KeptTargets { get; set; }
            public long KeptDecoys { get; set; }

            /// <summary>The lowest hyperscore kept; positive infinity when nothing is.</summary>
            public float Threshold { get; set; }
        }
    }
}

/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace pwiz.Osprey.FDR
{
    /// <summary>
    /// The target-decoy competition of one fixed set of rows under many different scores: how
    /// many targets pass a q-value threshold when the rows are ranked by a given score. The
    /// same count as <see cref="PercolatorQValues.CountPassingConservative"/> for every score,
    /// for a caller that asks it of the same rows many times (the run model's safeguard asks
    /// once per feature, on every row of the run).
    ///
    /// <para>What does not depend on the score is worked out once: each row's base_id group and
    /// the first target and decoy row of each group. A count then needs only arrays of one
    /// value per group, which it borrows and returns, where the general competition builds two
    /// dictionaries and a list of winners per call - about 400 MB for a 4.5 million row run,
    /// for each of 70 features, on every thread at once.</para>
    ///
    /// <para>The rule is the general competition's
    /// (<see cref="TargetDecoyCompetition.CompeteFromIndices"/>): per base_id the best target
    /// and best decoy, the first row keeping a tie; the higher score wins and a tie goes to the
    /// decoy; winners ranked by score descending then base_id ascending; conservative
    /// q-values. Safe to call from several threads at once.</para>
    /// </summary>
    internal sealed class ScoreCompetition
    {
        private const int NO_ROW = -1;

        private readonly int[] _groupOfRow;
        private readonly bool[] _labels;
        private readonly uint[] _baseIdOfGroup;
        private readonly int[] _firstTargetRow;
        private readonly int[] _firstDecoyRow;
        private readonly ConcurrentBag<Scratch> _scratch = new ConcurrentBag<Scratch>();

        /// <param name="labels">Per row, true for a decoy.</param>
        /// <param name="entryIds">Per row, the entry id; rows compete within a base_id.</param>
        public ScoreCompetition(bool[] labels, uint[] entryIds)
        {
            _labels = labels;
            int count = labels.Length;
            _groupOfRow = new int[count];
            var groupByBaseId = new Dictionary<uint, int>();
            var baseIds = new List<uint>();
            var firstTargets = new List<int>();
            var firstDecoys = new List<int>();
            for (int r = 0; r < count; r++)
            {
                uint baseId = entryIds[r] & PercolatorEntry.BASE_ID_MASK;
                if (!groupByBaseId.TryGetValue(baseId, out int group))
                {
                    group = baseIds.Count;
                    groupByBaseId[baseId] = group;
                    baseIds.Add(baseId);
                    firstTargets.Add(NO_ROW);
                    firstDecoys.Add(NO_ROW);
                }
                _groupOfRow[r] = group;
                var firsts = labels[r] ? firstDecoys : firstTargets;
                if (firsts[group] == NO_ROW)
                    firsts[group] = r;
            }
            _baseIdOfGroup = baseIds.ToArray();
            _firstTargetRow = firstTargets.ToArray();
            _firstDecoyRow = firstDecoys.ToArray();
        }

        /// <summary>
        /// The targets passing <paramref name="fdrThreshold"/> by conservative q-value when the
        /// rows compete under <paramref name="scoreOfRow"/>.
        /// </summary>
        public int CountPassingConservative(Func<int, double> scoreOfRow, double fdrThreshold)
        {
            int groups = _baseIdOfGroup.Length;
            if (groups == 0)
                return 0;
            if (!_scratch.TryTake(out var scratch))
                scratch = new Scratch(groups);
            try
            {
                var bestTarget = scratch.BestTarget;
                var bestDecoy = scratch.BestDecoy;
                // Each group's best of each kind: its first row, then any strictly higher one.
                for (int r = 0; r < _groupOfRow.Length; r++)
                {
                    int group = _groupOfRow[r];
                    double score = scoreOfRow(r);
                    if (_labels[r])
                    {
                        if (r == _firstDecoyRow[group] || score > bestDecoy[group])
                            bestDecoy[group] = score;
                    }
                    else if (r == _firstTargetRow[group] || score > bestTarget[group])
                    {
                        bestTarget[group] = score;
                    }
                }

                // One winner per group: the target only when it scores strictly higher.
                var winners = scratch.Winners;
                for (int group = 0; group < groups; group++)
                {
                    bool hasTarget = _firstTargetRow[group] != NO_ROW;
                    bool hasDecoy = _firstDecoyRow[group] != NO_ROW;
                    bool targetWins = hasTarget && (!hasDecoy || bestTarget[group] > bestDecoy[group]);
                    winners[group] = new Winner(targetWins ? bestTarget[group] : bestDecoy[group],
                        _baseIdOfGroup[group], !targetWins);
                }
                Array.Sort(winners, WinnerOrder.INSTANCE); // Array.Sort OK: the second key is the unique base_id, so no two winners tie

                var isDecoy = scratch.IsDecoy;
                for (int rank = 0; rank < groups; rank++)
                    isDecoy[rank] = winners[rank].IsDecoy;
                var qValues = scratch.QValues;
                PercolatorQValues.ComputeConservativeQvalues(null, isDecoy, qValues);
                int passing = 0;
                for (int rank = 0; rank < groups; rank++)
                {
                    if (!isDecoy[rank] && qValues[rank] <= fdrThreshold)
                        passing++;
                }
                return passing;
            }
            finally
            {
                _scratch.Add(scratch);
            }
        }

        /// <summary>A group's winning score, with what ranks it and whether a decoy won.</summary>
        private readonly struct Winner
        {
            public Winner(double score, uint baseId, bool isDecoy)
            {
                Score = score;
                BaseId = baseId;
                IsDecoy = isDecoy;
            }

            public double Score { get; }
            public uint BaseId { get; }
            public bool IsDecoy { get; }
        }

        /// <summary>Score descending, then base_id ascending: the general competition's order.</summary>
        private sealed class WinnerOrder : IComparer<Winner>
        {
            public static readonly WinnerOrder INSTANCE = new WinnerOrder();

            public int Compare(Winner a, Winner b)
            {
                int cmp = b.Score.CompareTo(a.Score);
                return cmp != 0 ? cmp : a.BaseId.CompareTo(b.BaseId);
            }
        }

        /// <summary>One count's working arrays, a value per group, reused between counts.</summary>
        private sealed class Scratch
        {
            public Scratch(int groups)
            {
                BestTarget = new double[groups];
                BestDecoy = new double[groups];
                Winners = new Winner[groups];
                IsDecoy = new bool[groups];
                QValues = new double[groups];
            }

            public double[] BestTarget { get; }
            public double[] BestDecoy { get; }
            public Winner[] Winners { get; }
            public bool[] IsDecoy { get; }
            public double[] QValues { get; }
        }
    }
}

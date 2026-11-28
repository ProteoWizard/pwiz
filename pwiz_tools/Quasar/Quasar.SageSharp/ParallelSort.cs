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
using System.Numerics;
using System.Threading.Tasks;

namespace pwiz.Quasar.SageSharp
{
    /// <summary>
    /// An in-place parallel sort for the large arrays of the database build (Sage sorts them in
    /// place with rayon's par_sort_unstable). A quicksort partitions the array until there are
    /// enough parts for every processor, the parts are partitioned in parallel, and each is
    /// finished by the framework's introsort, so no buffer the size of the input is allocated
    /// and the worst case stays O(n log n). Not stable: callers either need no particular order
    /// of equal items or make their comparer total.
    /// </summary>
    internal static class ParallelSort
    {
        /// <summary>Below this many items, sorting in one thread is faster.</summary>
        private const int MIN_PARALLEL = 1 << 16;

        public static void Sort<T, TComparer>(T[] items, TComparer comparer) where TComparer : IComparer<T>
        {
            Sort(items, comparer, MIN_PARALLEL);
        }

        /// <summary>
        /// Sorts with parts of at least <paramref name="minParallel"/> items sorted in one thread
        /// (a parameter so tests can make small arrays take the parallel path).
        /// </summary>
        public static void Sort<T, TComparer>(T[] items, TComparer comparer, int minParallel) where TComparer : IComparer<T>
        {
            int n = items.Length;
            int processors = Environment.ProcessorCount;
            if (n <= minParallel || processors == 1)
            {
                items.AsSpan().Sort(comparer);
                return;
            }

            // A few parts per processor balance uneven partitions; the depth limit bounds the
            // linear partition passes when pivots are poor.
            int cutoff = Math.Max(minParallel, n / (4 * processors));
            int depthLimit = 2 * (BitOperations.Log2((uint)processors) + 3);
            SortRange(items, 0, n, comparer, cutoff, depthLimit);
        }

        private static void SortRange<T, TComparer>(T[] items, int lo, int hi, TComparer comparer, int cutoff,
            int depth) where TComparer : IComparer<T>
        {
            if (hi - lo <= cutoff || depth == 0)
            {
                items.AsSpan(lo, hi - lo).Sort(comparer);
                return;
            }

            int split = Partition(items, lo, hi, comparer);
            Parallel.Invoke(
                () => SortRange(items, lo, split, comparer, cutoff, depth - 1),
                () => SortRange(items, split, hi, comparer, cutoff, depth - 1));
        }

        /// <summary>
        /// Hoare's partition of [lo, hi) around the median of its first, middle and last items:
        /// returns a split with lo &lt; split &lt; hi such that no item before it is greater than
        /// any item from it on.
        /// </summary>
        private static int Partition<T, TComparer>(T[] items, int lo, int hi, TComparer comparer)
            where TComparer : IComparer<T>
        {
            int last = hi - 1;
            int mid = lo + (last - lo) / 2;
            // Order the three samples, leaving their median in the middle.
            if (comparer.Compare(items[mid], items[lo]) < 0)
                (items[mid], items[lo]) = (items[lo], items[mid]);
            if (comparer.Compare(items[last], items[mid]) < 0)
            {
                (items[last], items[mid]) = (items[mid], items[last]);
                if (comparer.Compare(items[mid], items[lo]) < 0)
                    (items[mid], items[lo]) = (items[lo], items[mid]);
            }

            var pivot = items[mid];
            int i = lo - 1;
            int j = hi;
            while (true)
            {
                do
                {
                    i++;
                } while (comparer.Compare(items[i], pivot) < 0);

                do
                {
                    j--;
                } while (comparer.Compare(items[j], pivot) > 0);

                if (i >= j)
                    return j + 1;
                (items[i], items[j]) = (items[j], items[i]);
            }
        }
    }
}

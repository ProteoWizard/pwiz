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
using System.Threading.Tasks;

namespace pwiz.Quasar.SageSharp
{
    /// <summary>
    /// A parallel merge sort for the large arrays of the fragment index (Sage sorts them with
    /// rayon's par_sort_unstable). Not stable: callers either need no particular order of equal
    /// items or make their comparer total.
    /// </summary>
    internal static class ParallelSort
    {
        /// <summary>Below this many items per chunk, sorting in one thread is faster.</summary>
        private const int MIN_CHUNK = 1 << 16;

        public static void Sort<T, TComparer>(T[] items, TComparer comparer) where TComparer : IComparer<T>
        {
            int n = items.Length;
            int chunks = Math.Min(Environment.ProcessorCount, Math.Max(1, n / MIN_CHUNK));
            if (chunks <= 1)
            {
                items.AsSpan().Sort(comparer);
                return;
            }

            var runs = new List<int>();
            for (int c = 0; c <= chunks; c++)
                runs.Add((int)((long)n * c / chunks));
            var chunkStarts = runs.ToArray();
            Parallel.For(0, chunks, c => items.AsSpan(chunkStarts[c], chunkStarts[c + 1] - chunkStarts[c]).Sort(comparer));

            var source = items;
            var target = new T[n];
            while (runs.Count > 2)
            {
                var merged = new List<int> { 0 };
                int pairs = (runs.Count - 1) / 2;
                var from = source;
                var to = target;
                var bounds = runs;
                Parallel.For(0, pairs, p =>
                    Merge(from, bounds[2 * p], bounds[2 * p + 1], bounds[2 * p + 2], to, comparer));
                for (int p = 0; p < pairs; p++)
                    merged.Add(runs[2 * p + 2]);
                if ((runs.Count - 1) % 2 == 1)
                {
                    // An odd run out is copied through unchanged.
                    int start = runs[runs.Count - 2];
                    Array.Copy(source, start, target, start, n - start);
                    merged.Add(n);
                }

                runs = merged;
                (source, target) = (target, source);
            }

            if (!ReferenceEquals(source, items))
                Array.Copy(source, items, n);
        }

        private static void Merge<T, TComparer>(T[] source, int start, int middle, int end, T[] target,
            TComparer comparer) where TComparer : IComparer<T>
        {
            int i = start, j = middle, k = start;
            while (i < middle && j < end)
            {
                if (comparer.Compare(source[j], source[i]) < 0)
                    target[k++] = source[j++];
                else
                    target[k++] = source[i++];
            }

            while (i < middle)
                target[k++] = source[i++];
            while (j < end)
                target[k++] = source[j++];
        }
    }
}

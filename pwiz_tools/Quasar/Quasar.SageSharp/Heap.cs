/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), crates/sage/src/heap.rs,
 * Copyright (c) 2022 Michael Lazear, MIT License (see THIRD-PARTY-NOTICES.txt).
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

namespace pwiz.Quasar.SageSharp
{
    /// <summary>
    /// Sage's in-place top-k selection. The order it leaves the kept items in decides which of
    /// two equal-scoring candidates Sage reports first, so it is ported step for step.
    /// </summary>
    public static class Heap
    {
        /// <summary>
        /// Moves the <paramref name="k"/> largest items of <paramref name="slice"/> into its first
        /// <paramref name="k"/> positions, in min-heap order (not sorted). Nothing happens when the
        /// slice has no more than k items.
        /// </summary>
        public static void BoundedMinHeapify<T>(Span<T> slice, int k, IComparer<T> comparer)
        {
            if (slice.Length <= k)
                return;

            // Build a heap in place for the first k elements.
            var heap = slice.Slice(0, k);
            for (int i = k / 2 - 1; i >= 0; i--)
                SiftDown(heap, i, comparer);

            // Scan the rest, inserting items larger than the smallest item in the heap.
            for (int i = k; i < slice.Length; i++)
            {
                if (comparer.Compare(slice[i], slice[0]) > 0)
                {
                    (slice[i], slice[0]) = (slice[0], slice[i]);
                    SiftDown(heap, 0, comparer);
                }
            }
        }

        /// <summary>True if <paramref name="slice"/> satisfies the min-heap property.</summary>
        public static bool CheckHeap<T>(ReadOnlySpan<T> slice, IComparer<T> comparer)
        {
            for (int i = 1; i < slice.Length; i++)
            {
                int parent = (i - 1) / 2;
                if (comparer.Compare(slice[parent], slice[i]) > 0)
                    return false;
            }

            return true;
        }

        private static void SiftDown<T>(Span<T> slice, int index, IComparer<T> comparer)
        {
            while (index * 2 + 1 < slice.Length)
            {
                int left = index * 2 + 1;
                int smallest = index;
                if (comparer.Compare(slice[left], slice[smallest]) < 0)
                    smallest = left;

                int right = index * 2 + 2;
                if (right < slice.Length && comparer.Compare(slice[right], slice[smallest]) < 0)
                    smallest = right;

                if (smallest == index)
                    break;
                (slice[smallest], slice[index]) = (slice[index], slice[smallest]);
                index = smallest;
            }
        }
    }
}

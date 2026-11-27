/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), crates/sage/src/database.rs
 * (binary_search_slice), Copyright (c) 2022 Michael Lazear, MIT License (see THIRD-PARTY-NOTICES.txt).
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

namespace pwiz.Quasar.SageSharp
{
    /// <summary>
    /// Sage's widest-range binary search over sorted values: the indices (left, right) such
    /// that every value between low and high lies in [left, right). Guarantees: values[left]
    /// &lt;= low or left == 0; values[right] &gt; high or right == length.
    /// </summary>
    public static class BinarySearch
    {
        public static (int Left, int Right) Slice<T>(ReadOnlySpan<T> values, T low, T high) where T : IComparable<T>
        {
            int left = Math.Max(PartitionPointBelow(values, low) - 1, 0);
            int right = PartitionPointAtMost(values.Slice(left), high) + left;
            return (left, right);
        }

        /// <summary>The number of leading values below <paramref name="low"/>.</summary>
        private static int PartitionPointBelow<T>(ReadOnlySpan<T> values, T low) where T : IComparable<T>
        {
            int lo = 0;
            int hi = values.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (values[mid].CompareTo(low) < 0)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            return lo;
        }

        /// <summary>The number of leading values at most <paramref name="high"/>.</summary>
        private static int PartitionPointAtMost<T>(ReadOnlySpan<T> values, T high) where T : IComparable<T>
        {
            int lo = 0;
            int hi = values.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (values[mid].CompareTo(high) <= 0)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            return lo;
        }
    }
}

/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
 *
 * Based on osprey (https://github.com/MacCossLab/osprey)
 *   by Michael J. MacCoss, MacCoss Lab, Department of Genome Sciences, UW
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

namespace pwiz.Osprey.Scoring
{
    /// <summary>
    /// The arrays of the candidates' fragment XICs, reused within a thread's scoring of one
    /// isolation window. A window scores tens of thousands of candidates, each with an array
    /// for every fragment XIC and one for their retention times, all of a length set by the
    /// window's RT tolerance; allocated new each time they were a third of everything a run
    /// allocated. An array is of exactly the length asked for, so it reads as a new one does.
    /// The window clears the pool when it ends (<see cref="Clear"/>): the next window's
    /// lengths differ, and nothing is kept between them.
    /// </summary>
    internal static class XicArrayPool
    {
        /// <summary>Longer arrays are not pooled.</summary>
        private const int MAX_LENGTH = 4096;

        [ThreadStatic] private static Stack<double[]>[] _free;   // By length

        /// <summary>An array of <paramref name="length"/> zeros.</summary>
        public static double[] Rent(int length)
        {
            var array = Take(length);
            if (array == null)
                return new double[length];
            Array.Clear(array, 0, length);
            return array;
        }

        /// <summary>An array of <paramref name="length"/> for a caller that writes every element.</summary>
        public static double[] RentUncleared(int length)
        {
            return Take(length) ?? new double[length];
        }

        /// <summary>Gives back an array nothing reads any longer.</summary>
        public static void Return(double[] array)
        {
            if (array == null || array.Length == 0 || array.Length > MAX_LENGTH)
                return;
            if (_free == null)
                _free = new Stack<double[]>[MAX_LENGTH + 1];
            var stack = _free[array.Length];
            if (stack == null)
                _free[array.Length] = stack = new Stack<double[]>();
            stack.Push(array);
        }

        /// <summary>Drops every array this thread holds.</summary>
        public static void Clear()
        {
            _free = null;
        }

        private static double[] Take(int length)
        {
            if (_free == null || length <= 0 || length > MAX_LENGTH)
                return null;
            var stack = _free[length];
            return stack != null && stack.Count > 0 ? stack.Pop() : null;
        }
    }
}

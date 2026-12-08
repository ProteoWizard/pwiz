/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2014 University of Washington - Seattle, WA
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

namespace pwiz.SkylineAlgorithms.GroupComparison
{
    public static class PValues
    {
        /// <summary>
        /// Adjusts p-values for multiple comparisons by the Benjamini-Hochberg method, as R's
        /// p.adjust(method = "BH") does and as Skyline gives the adjusted p-values of a group
        /// comparison.
        /// </summary>
        /// <returns>The adjusted p-values, in the order of <paramref name="pValues"/>.</returns>
        public static double[] AdjustPValues(IEnumerable<double> pValues)
        {
            var entries = pValues.Select((pValue, index) => new Tuple<double, int>(pValue, index)).ToArray();
            Array.Sort(entries);
            double currentMin = 1.0;
            var result = new double[entries.Length];
            for (int i = entries.Length - 1; i >= 0; i--)
            {
                double value = entries[i].Item1 * entries.Length / (i + 1);
                currentMin = Math.Min(value, currentMin);
                result[entries[i].Item2] = currentMin;
            }
            return result;
        }
    }
}

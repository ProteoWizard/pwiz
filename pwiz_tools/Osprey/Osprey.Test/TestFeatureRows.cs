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

using pwiz.Osprey.IO;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// For tests that state a row's features by PIN index. A scored row holds only the features
    /// its search records (<see cref="PinFeatureSelection.VectorLength"/>), and production code
    /// takes no other shape; these convert between that row and a vector with a value for every
    /// PIN feature, so a test can fill and check features by their PIN indices.
    /// </summary>
    internal static class TestFeatureRows
    {
        /// <summary>
        /// The scored row of <paramref name="selection"/> holding the recorded features of
        /// <paramref name="allFeatures"/>, a vector with a value for every PIN feature.
        /// </summary>
        public static double[] ScoredRow(this PinFeatureSelection selection, double[] allFeatures)
        {
            int[] slots = selection.VectorSlots();
            var row = new double[selection.VectorLength];
            for (int f = 0; f < slots.Length; f++)
            {
                if (slots[f] >= 0)
                    row[slots[f]] = allFeatures[f];
            }
            return row;
        }

        /// <summary>
        /// A vector with a value for every PIN feature from <paramref name="scoredRow"/>, a
        /// scored row of <paramref name="selection"/>: 0 for a feature the row does not hold.
        /// </summary>
        public static double[] AllFeatures(this PinFeatureSelection selection, double[] scoredRow)
        {
            int[] slots = selection.SlotsOf(scoredRow);
            var all = new double[slots.Length];
            for (int f = 0; f < slots.Length; f++)
            {
                if (slots[f] >= 0)
                    all[f] = scoredRow[slots[f]];
            }
            return all;
        }
    }
}

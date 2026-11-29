/*
 * Original author: Brian Pratt <bspratt .at. proteinms.net>,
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

using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model.Results;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Tests the memory budget that sizes chromatogram spill file write buffers
    /// </summary>
    [TestClass]
    public class SpillBufferBudgetTest : AbstractUnitTest
    {
        private const long MEBIBYTE = 1024 * 1024;
        private const long GIBIBYTE = 1024 * MEBIBYTE;

        [TestMethod]
        public void TestSpillBufferBudget()
        {
            const int min = SpillBufferBudget.MIN_BUFFER_SIZE;
            const int max = SpillBufferBudget.MAX_BUFFER_SIZE;

            // The largest buffer whose cost for every spill file fits, halving down to 128 KB
            Assert.AreEqual(max, SpillBufferBudget.ChooseBufferSize(170, 170 * MEBIBYTE));
            Assert.AreEqual(max / 2, SpillBufferBudget.ChooseBufferSize(170, 170 * MEBIBYTE - 1));
            Assert.AreEqual(max / 2, SpillBufferBudget.ChooseBufferSize(170, 100 * MEBIBYTE));
            Assert.AreEqual(max / 8, SpillBufferBudget.ChooseBufferSize(170, 30 * MEBIBYTE));
            Assert.AreEqual(max / 8, SpillBufferBudget.ChooseBufferSize(170, 170 * (max / 8)));
            // Never below the minimum, even with nothing left of the budget
            Assert.AreEqual(min, SpillBufferBudget.ChooseBufferSize(170, 170 * (max / 8) - 1));
            Assert.AreEqual(min, SpillBufferBudget.ChooseBufferSize(170, 0));
            Assert.AreEqual(min, SpillBufferBudget.ChooseBufferSize(170, -GIBIBYTE));
            Assert.AreEqual(max, SpillBufferBudget.ChooseBufferSize(1, MEBIBYTE));

            int concurrentImportsAtStart = SpillBufferBudget.ConcurrentImports;
            long reservedAtStart = SpillBufferBudget.ReservedBytes;
            Assert.AreEqual(0, reservedAtStart, "No import should be holding spill buffers while this test runs");
            try
            {
                // Imports running together each get an equal share of the budget, so the last to reserve
                // gets the same size as the first
                SpillBufferBudget.ConcurrentImports = 4;
                long availableMemory = 16 * GIBIBYTE;   // Budget of 5% is 819 MB, a share of 204 MB
                int[] shares = new int[4];
                for (int i = 0; i < shares.Length; i++)
                    shares[i] = SpillBufferBudget.Reserve(170, availableMemory);
                try
                {
                    foreach (var size in shares)
                        Assert.AreEqual(max, size);
                    Assert.AreEqual(4 * 170L * max, SpillBufferBudget.ReservedBytes);
                    // An import beyond the expected count gets what remains, 139 MB
                    int extra = SpillBufferBudget.Reserve(170, availableMemory);
                    Assert.AreEqual(max / 2, extra);
                    // Once too little remains, the floor is still granted
                    int floor = SpillBufferBudget.Reserve(1021, availableMemory);
                    Assert.AreEqual(min, floor);
                    SpillBufferBudget.Release(170, extra);
                    SpillBufferBudget.Release(1021, floor);
                }
                finally
                {
                    foreach (var size in shares)
                        SpillBufferBudget.Release(170, size);
                }
                Assert.AreEqual(0, SpillBufferBudget.ReservedBytes);

                // A share smaller than one megabyte per spill file halves the size
                SpillBufferBudget.ConcurrentImports = 6;   // Share of 136 MB
                int smaller = SpillBufferBudget.Reserve(170, availableMemory);
                SpillBufferBudget.Release(170, smaller);
                Assert.AreEqual(max / 2, smaller);

                // A count below one is treated as one
                SpillBufferBudget.ConcurrentImports = 0;
                Assert.AreEqual(1, SpillBufferBudget.ConcurrentImports);
            }
            finally
            {
                SpillBufferBudget.ConcurrentImports = concurrentImportsAtStart;
            }
            Assert.AreEqual(0, SpillBufferBudget.ReservedBytes);
        }
    }
}

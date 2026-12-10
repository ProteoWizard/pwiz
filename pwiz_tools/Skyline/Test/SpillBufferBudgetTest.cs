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

using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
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

            // Imports running together each get an equal share of the budget, so the last to reserve
            // gets the same size as the first
            long availableMemory = 16 * GIBIBYTE;   // Budget of 5% is 819 MB, a share of 204 MB with 4 imports
            long reserved = 0;
            for (int i = 0; i < 4; i++)
            {
                int share = SpillBufferBudget.ChooseBufferSize(170,
                    SpillBufferBudget.GetBudgetBytes(availableMemory, 1, 4, reserved));
                Assert.AreEqual(max, share);
                reserved += 170L * share;
            }
            // An import beyond the expected count gets what remains, 139 MB
            int extra = SpillBufferBudget.ChooseBufferSize(170,
                SpillBufferBudget.GetBudgetBytes(availableMemory, 1, 4, reserved));
            Assert.AreEqual(max / 2, extra);
            reserved += 170L * extra;
            // Once too little remains, the floor is still granted
            Assert.AreEqual(min, SpillBufferBudget.ChooseBufferSize(1021,
                SpillBufferBudget.GetBudgetBytes(availableMemory, 1, 4, reserved)));
            // A share smaller than one megabyte per spill file halves the size
            Assert.AreEqual(max / 2, SpillBufferBudget.ChooseBufferSize(170,
                SpillBufferBudget.GetBudgetBytes(availableMemory, 1, 6, 0)));   // Share of 136 MB
            // A count below one is treated as one
            Assert.AreEqual(SpillBufferBudget.GetBudgetBytes(availableMemory, 1, 1, 0),
                SpillBufferBudget.GetBudgetBytes(availableMemory, 0, 0, 0));

            // Processes importing one file each share the budget as threads importing one file each do,
            // and each process measures what remains against its own share alone
            Assert.AreEqual(SpillBufferBudget.GetBudgetBytes(availableMemory, 1, 4, 0),
                SpillBufferBudget.GetBudgetBytes(availableMemory, 4, 1, 0));
            Assert.AreEqual(SpillBufferBudget.GetBudgetBytes(availableMemory, 1, 4, 0) - 170L * max,
                SpillBufferBudget.GetBudgetBytes(availableMemory, 4, 1, 170L * max));

            // Reserving and releasing changes the shared total by exactly the buffers granted, measured from
            // whatever imports earlier in this process still hold
            int concurrentImportsAtStart = SpillBufferBudget.ConcurrentImports;
            int importProcessesAtStart = SpillBufferBudget.ImportProcesses;
            long reservedAtStart = SpillBufferBudget.ReservedBytes;
            try
            {
                SpillBufferBudget.ConcurrentImports = 0;
                Assert.AreEqual(1, SpillBufferBudget.ConcurrentImports);
                SpillBufferBudget.ConcurrentImports = 4;
                // So much memory that the budget is not a limit
                int granted = SpillBufferBudget.Reserve(170, 1024 * GIBIBYTE);
                try
                {
                    Assert.AreEqual(max, granted);
                    Assert.AreEqual(reservedAtStart + 170L * granted, SpillBufferBudget.ReservedBytes);
                }
                finally
                {
                    SpillBufferBudget.Release(170, granted);
                }
                Assert.AreEqual(reservedAtStart, SpillBufferBudget.ReservedBytes);

                // The child process of a multi-process import learns from its parent how many processes
                // share the budget, and its reservations are sized from its share
                SpillBufferBudget.ConcurrentImports = 1;
                var parseOutput = new StringWriter();
                var commandArgs = new CommandArgs(new CommandStatusWriter(parseOutput), true);
                Assert.IsTrue(commandArgs.ParseArgs(new[] { @"--import-concurrent-processes=16" }),
                    parseOutput.ToString());
                Assert.AreEqual(16, SpillBufferBudget.ImportProcesses);
                // 5% of 16 GB is 819 MB, which spread over 16 processes leaves 51 MB, about 300 KB for each
                // of 170 spill files, so 256 KB buffers, where a single process would get 1 MB
                Assert.AreEqual(max / 4, SpillBufferBudget.ChooseBufferSize(170,
                    SpillBufferBudget.GetBudgetBytes(availableMemory, 16, 1, 0)));
                int childGranted = SpillBufferBudget.Reserve(170, availableMemory);
                try
                {
                    // Less if imports earlier in this process still hold buffers
                    Assert.AreEqual(SpillBufferBudget.ChooseBufferSize(170,
                        SpillBufferBudget.GetBudgetBytes(availableMemory, 16, 1, reservedAtStart)), childGranted);
                }
                finally
                {
                    SpillBufferBudget.Release(170, childGranted);
                }
                SpillBufferBudget.ImportProcesses = 0;
                Assert.AreEqual(1, SpillBufferBudget.ImportProcesses);
            }
            finally
            {
                SpillBufferBudget.ConcurrentImports = concurrentImportsAtStart;
                SpillBufferBudget.ImportProcesses = importProcessesAtStart;
            }
        }
    }
}

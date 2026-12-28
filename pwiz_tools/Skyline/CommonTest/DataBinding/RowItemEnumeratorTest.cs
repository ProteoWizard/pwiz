/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.SkylineTestUtil;

namespace CommonTest.DataBinding
{
    [TestClass]
    public class RowItemEnumeratorTest : AbstractUnitTest
    {
        /// <summary>
        /// Reading rows can be cancelled, and its progress goes up, while a filter is excluding every row.
        /// </summary>
        [TestMethod]
        public void TestCancelStreamingWhenAllRowsFiltered()
        {
            const int sourceCount = 100;
            const int cancelAfter = 50;
            using var cancellation = new CancellationTokenSource();
            int readCount = 0;
            using var enumerator = new StreamingRowItemEnumerator(
                Enumerable.Range(0, sourceCount).Select(i => new RowItem(i)), sourceCount,
                _ =>
                {
                    if (++readCount == cancelAfter)
                        cancellation.Cancel();
                    return Enumerable.Empty<RowItem>();
                }, null);
            enumerator.SetProgressMonitor(new SilentProgressMonitor(cancellation.Token), new ProgressStatus());

            Assert.IsFalse(enumerator.MoveNext());
            Assert.AreEqual(cancelAfter, readCount);
            // The progress was last updated before reading the last row
            Assert.AreEqual(cancelAfter - 1, enumerator.Status.PercentComplete);
        }
    }
}

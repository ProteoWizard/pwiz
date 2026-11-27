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
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Parquet;
using pwiz.Quasar.Core.Output;
using pwiz.Quasar.IO;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The clusters sidecar (spec Stage 4): windows written as separate row groups, from several
    /// threads, read back with every column and the footer metadata; a sidecar no window wrote
    /// to still carries its metadata.
    /// </summary>
    [TestClass]
    public class ClustersSidecarTest
    {
        private static readonly Dictionary<string, string> METADATA = new Dictionary<string, string>
        {
            [@"tool"] = @"Quasar",
            [@"version"] = @"26.1.1.0",
            [@"settings_hash"] = @"9f2c4e"
        };

        [TestMethod]
        public void TestClustersSidecarRoundTrip()
        {
            using var dir = new FileIoTempDir();
            string path = dir.File(@"run.clusters.parquet");
            var windows = Enumerable.Range(0, 4).Select(w => Enumerable.Range(0, 5 + w).Select(i =>
                new ClusterMemberRow(w, 10 + i % 2, @"run=r window=" + w + @" cluster=" + (10 + i % 2), i,
                    300.0 + 10.0 * i + w, i % 3, i == 0, 100.0 * (i + 1), 1.0 / (i + 1), 9.6 + i, 20.0 + w, 19.9 + w,
                    20.1 + w)).ToList()).ToList();
            // A member with no spectrum id and values that are not finite.
            windows[2].Add(new ClusterMemberRow(2, 99, null, 77, 812.4, 0, false, 0.0, double.NaN,
                double.PositiveInfinity, 20.0, 19.9, 20.1));
            using (var writer = new ClustersSidecarWriter(path, METADATA))
            {
                System.Threading.Tasks.Parallel.ForEach(windows, rows => writer.Write(rows));
                writer.Write(new List<ClusterMemberRow>());
            }

            var read = ClustersSidecarWriter.Read(path, out var metadata);
            AssertMetadata(metadata);
            var expected = windows.SelectMany(w => w).OrderBy(r => r.Window).ThenBy(r => r.TraceId).ToList();
            var actual = read.OrderBy(r => r.Window).ThenBy(r => r.TraceId).ToList();
            Assert.AreEqual(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
                AssertRowEqual(expected[i], actual[i]);

            // One row group per window written, in the order the threads finished, none for the empty write.
            AssertRowGroups(path, windows.Select(w => w.Count).ToArray());

            AssertEmptySidecar(dir.File(@"empty.clusters.parquet"));
        }

        /// <summary>The caller's footer entries and the format version the writer adds.</summary>
        private static void AssertMetadata(Dictionary<string, string> metadata)
        {
            foreach (var entry in METADATA)
                Assert.AreEqual(entry.Value, metadata[entry.Key], entry.Key);
            Assert.AreEqual(ClustersSidecarWriter.FORMAT_VERSION, metadata[ClustersSidecarWriter.KEY_FORMAT_VERSION]);
        }

        private static void AssertRowEqual(ClusterMemberRow e, ClusterMemberRow a)
        {
            Assert.AreEqual(e.Window, a.Window);
            Assert.AreEqual(e.Cluster, a.Cluster);
            Assert.AreEqual(e.SpectrumId, a.SpectrumId);
            Assert.AreEqual(e.TraceId, a.TraceId);
            Assert.AreEqual(e.Mz, a.Mz);
            Assert.AreEqual(e.Charge, a.Charge);
            Assert.AreEqual(e.IsAnchor, a.IsAnchor);
            Assert.AreEqual(e.Area, a.Area);
            Assert.AreEqual(e.SharedFraction, a.SharedFraction);
            Assert.AreEqual(e.DeltaChiSquare, a.DeltaChiSquare);
            Assert.AreEqual(e.ApexRt, a.ApexRt);
            Assert.AreEqual(e.StartRt, a.StartRt);
            Assert.AreEqual(e.EndRt, a.EndRt);
        }

        /// <summary>
        /// The file's row groups, counted with Parquet.Net directly: one per non-empty
        /// <see cref="ClustersSidecarWriter.Write"/>, each holding all of one window's rows and no other's.
        /// </summary>
        private static void AssertRowGroups(string path, int[] windowRowCounts)
        {
            var groupCounts = new List<int>();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var reader = ParquetReader.CreateAsync(stream).GetAwaiter().GetResult();
                try
                {
                    for (int g = 0; g < reader.RowGroupCount; g++)
                    {
                        using var group = reader.OpenRowGroupReader(g);
                        groupCounts.Add((int)group.RowCount);
                    }
                }
                finally
                {
                    reader.DisposeAsync().GetAwaiter().GetResult();
                }
            }

            Assert.AreEqual(windowRowCounts.Length, groupCounts.Count);
            // Read returns the groups in file order, so each group is the next run of its count.
            var rows = ClustersSidecarWriter.Read(path, out _);
            int start = 0;
            var windowsSeen = new List<int>();
            foreach (int count in groupCounts)
            {
                var windows = rows.Skip(start).Take(count).Select(r => r.Window).Distinct().ToList();
                Assert.AreEqual(1, windows.Count);
                Assert.AreEqual(windowRowCounts[windows[0]], count);
                windowsSeen.Add(windows[0]);
                start += count;
            }

            CollectionAssert.AreEquivalent(Enumerable.Range(0, windowRowCounts.Length).ToArray(), windowsSeen.ToArray());
        }

        /// <summary>A sidecar that only ever had empty writes: no rows, no row groups, the metadata.</summary>
        private static void AssertEmptySidecar(string path)
        {
            using (var writer = new ClustersSidecarWriter(path, METADATA))
                writer.Write(Array.Empty<ClusterMemberRow>());

            var rows = ClustersSidecarWriter.Read(path, out var metadata);
            Assert.AreEqual(0, rows.Count);
            AssertMetadata(metadata);
        }
    }
}

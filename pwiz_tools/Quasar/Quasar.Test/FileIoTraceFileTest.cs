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
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Core.Traces;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The Stage 1 trace file: a window's header (isolation target, offsets, scan times and
    /// exposures) and its anchor and centroid traces read back exactly, sparse spans, interior zeros
    /// and empty traces included; a file that is not a trace file, is another version (version 1
    /// held ions per scan and no exposures) or is cut short fails, and so does writing exposures
    /// that do not match the scans.
    /// </summary>
    [TestClass]
    public class FileIoTraceFileTest
    {
        private const int SCAN_COUNT = 12;

        [TestMethod]
        public void TestTraceFileRoundTrip()
        {
            using var dir = new FileIoTempDir();
            string path = dir.File(@"window.qtrf");
            var rt = Enumerable.Range(0, SCAN_COUNT).Select(i => 10.0 + 0.0517 * i).ToArray();
            var exposure = Enumerable.Range(0, SCAN_COUNT).Select(i => 0.0011 * (1 + i % 5)).ToArray();
            var traces = new List<Trace>
            {
                // An anchor with a sparse span and an interior zero, and a value far below 1.
                new Trace(7, true, 501.2345678901, 2, Dense(3, 5.5, 0.0, 7.25, 1.5e6, 3e-300)),
                // A centroid trace with signal from the first scan to the last.
                new Trace(12, false, 250.125, 0, Enumerable.Range(0, SCAN_COUNT).Select(i => 100.0 + i).ToArray()),
                // A trace with no signal at all.
                new Trace(3, true, 300.0, 1, new double[SCAN_COUNT]),
                // One point, on the last scan.
                new Trace(41, false, 1999.987654, 0, Dense(SCAN_COUNT - 1, 42.0)),
                // A span stored with zeros at its ends: only the non-zero point is kept.
                new Trace(5, true, 812.4, 3, SCAN_COUNT, 2, new[] { 0.0, 4.0, 0.0 })
            };

            TraceFile.Write(path, 650.5, 1.25, 1.75, rt, exposure, traces);
            var read = TraceFile.Read(path);

            Assert.AreEqual(650.5, read.Target);
            Assert.AreEqual(1.25, read.LowerOffset);
            Assert.AreEqual(1.75, read.UpperOffset);
            CollectionAssert.AreEqual(rt, read.Rt);
            CollectionAssert.AreEqual(exposure, read.Exposure);
            Assert.AreEqual(traces.Count, read.Traces.Count);
            for (int i = 0; i < traces.Count; i++)
                AssertTraceEqual(traces[i], read.Traces[i]);

            // Only the points with signal are stored: the anchor's span starts at its first and
            // ends at its last non-zero scan, and a trimmed span starts at its one point.
            Assert.AreEqual(3, read.Traces[0].First);
            Assert.AreEqual(7, read.Traces[0].Last);
            Assert.AreEqual(0, read.Traces[1].First);
            Assert.AreEqual(SCAN_COUNT - 1, read.Traces[1].Last);
            Assert.AreEqual(read.Traces[2].First - 1, read.Traces[2].Last);
            Assert.AreEqual(SCAN_COUNT - 1, read.Traces[3].First);
            Assert.AreEqual(3, read.Traces[4].First);
            Assert.AreEqual(3, read.Traces[4].Last);

            AssertEmptyWindow(dir.File(@"empty.qtrf"));
            AssertBadFiles(dir, path);
            Assert.ThrowsException<ArgumentException>(() => TraceFile.Write(dir.File(@"mismatch.qtrf"), 650.5, 1.25, 1.75,
                rt, exposure.Skip(1).ToArray(), traces));
        }

        /// <summary>A trace on the scan axis that is zero before <paramref name="first"/> and after the values.</summary>
        private static double[] Dense(int first, params double[] values)
        {
            var dense = new double[SCAN_COUNT];
            Array.Copy(values, 0, dense, first, values.Length);
            return dense;
        }

        private static void AssertTraceEqual(Trace expected, Trace actual)
        {
            Assert.AreEqual(expected.Id, actual.Id);
            Assert.AreEqual(expected.IsAnchor, actual.IsAnchor);
            Assert.AreEqual(expected.Mz, actual.Mz);
            Assert.AreEqual(expected.Charge, actual.Charge);
            Assert.AreEqual(SCAN_COUNT, actual.ScanCount);
            CollectionAssert.AreEqual(expected.Dense(), actual.Dense(), expected.ToString());
        }

        /// <summary>A window with no scans and no traces reads back as one.</summary>
        private static void AssertEmptyWindow(string path)
        {
            TraceFile.Write(path, 400.0, 0.5, 0.5, Array.Empty<double>(), Array.Empty<double>(), new List<Trace>());
            var read = TraceFile.Read(path);
            Assert.AreEqual(400.0, read.Target);
            Assert.AreEqual(0, read.Rt.Length);
            Assert.AreEqual(0, read.Exposure.Length);
            Assert.AreEqual(0, read.Traces.Count);
        }

        /// <summary>
        /// A file that is not a trace file or is another version is refused, naming the file; one
        /// cut short anywhere, even empty, fails at the end of the stream rather than returning
        /// fewer traces.
        /// </summary>
        private static void AssertBadFiles(FileIoTempDir dir, string goodPath)
        {
            var good = File.ReadAllBytes(goodPath);

            string notTraces = dir.File(@"not-traces.qtrf");
            var wrongMagic = (byte[])good.Clone();
            wrongMagic[0] ^= 0xFF;
            File.WriteAllBytes(notTraces, wrongMagic);
            var ex = Assert.ThrowsException<InvalidDataException>(() => TraceFile.Read(notTraces));
            StringAssert.Contains(ex.Message, notTraces);

            string otherVersion = dir.File(@"other-version.qtrf");
            foreach (int version in new[] { 1, 3 })
            {
                var wrongVersion = (byte[])good.Clone();
                BitConverter.GetBytes(version).CopyTo(wrongVersion, 4);
                File.WriteAllBytes(otherVersion, wrongVersion);
                ex = Assert.ThrowsException<InvalidDataException>(() => TraceFile.Read(otherVersion));
                StringAssert.Contains(ex.Message, otherVersion);
            }

            string truncated = dir.File(@"truncated.qtrf");
            foreach (int length in new[] { 0, 3, 20, good.Length / 2, good.Length - 1 })
            {
                File.WriteAllBytes(truncated, good.Take(length).ToArray());
                Assert.ThrowsException<EndOfStreamException>(() => TraceFile.Read(truncated),
                    length.ToString(CultureInfo.InvariantCulture));
            }
        }
    }
}

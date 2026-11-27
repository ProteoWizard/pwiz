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

using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Osprey.IO;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.IO;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The known templates' input (<c>--features unassigned</c>): an Osprey blib written with
    /// Osprey's own writer, two runs, targets and a library decoy, and <c>RetentionTimes</c> rows
    /// at several q-values and retention times. The run is chosen by file stem, rows above the
    /// q-value cut, decoys and rows without a retention time are left out, and each precursor
    /// carries its own peptide, m/z, charge, fragments, boundaries and apex in that run.
    /// </summary>
    [TestClass]
    public class FileIoOspreyRunReaderTest
    {
        private static readonly Peptide TARGET_1 = new Peptide(@"PEPTIDEK", 465.7270, 2, new[] { 244.1656, 373.2082, 474.2558, 587.3399 });
        private static readonly Peptide TARGET_2 = new Peptide(@"ELVISLIVESK", 615.3655, 2, new[] { 262.1397, 361.2082, 474.2922, 587.3763, 686.4447 });
        private static readonly Peptide TARGET_3 = new Peptide(@"SAMPLERK", 311.8371, 3, new[] { 303.2139, 416.2980, 513.3507 });
        private static readonly Peptide TARGET_4 = new Peptide(@"VLDALDSIK", 487.2794, 2, new[] { 347.2031, 418.2402, 533.2671 });
        private static readonly Peptide TARGET_5 = new Peptide(@"GLSDGEWQQVLNVWGK", 908.4520, 2, new[] { 517.2987, 616.3671, 729.4512 });
        /// <summary>TARGET_1 reversed, supplied by the library as its decoy.</summary>
        private static readonly Peptide DECOY_1 = new Peptide(@"EDITPEPK", 465.7270, 2, new[] { 244.1656, 341.2183, 442.2660 });

        [TestMethod]
        public void TestOspreyRunReader()
        {
            using var dir = new FileIoTempDir();
            string blibPath = dir.File(@"osprey-search.blib");
            WriteBlib(blibPath);

            // Run A at the default cut: targets 1 and 2 (q 0.01 is at the cut, which passes). Not
            // target 3 (retention time 0), target 4 (no retention time, q 0.2), target 5 (q 0.05)
            // or the decoy (q 0.002).
            var runA = OspreyRunReader.Read(blibPath, @"RunA");
            Assert.IsNotNull(runA);
            AssertPrecursors(runA, (TARGET_1, 20.2, 20.9, 20.5), (TARGET_2, 29.6, 30.4, 30.0));

            // The run is found by its file stem, ignoring case, whatever the folder or extension.
            var runALower = OspreyRunReader.Read(blibPath, @"runa");
            Assert.IsNotNull(runALower);
            AssertPrecursors(runALower, (TARGET_1, 20.2, 20.9, 20.5), (TARGET_2, 29.6, 30.4, 30.0));

            // Run B has its own boundaries for target 1; target 2 is above the cut there.
            var runB = OspreyRunReader.Read(blibPath, @"RunB");
            Assert.IsNotNull(runB);
            AssertPrecursors(runB, (TARGET_1, 21.7, 22.4, 22.0));

            // A looser cut takes in target 5, never the decoy or a row without a retention time.
            var loose = OspreyRunReader.Read(blibPath, @"RunA", 0.1);
            Assert.IsNotNull(loose);
            AssertPrecursors(loose, (TARGET_1, 20.2, 20.9, 20.5), (TARGET_2, 29.6, 30.4, 30.0),
                (TARGET_5, 39.8, 40.3, 40.0));
            var all = OspreyRunReader.Read(blibPath, @"RunA", 1.0);
            Assert.IsNotNull(all);
            Assert.AreEqual(3, all.Count);

            // A run the blib does not hold, or a name that is only part of a stem.
            Assert.IsNull(OspreyRunReader.Read(blibPath, @"RunC"));
            Assert.IsNull(OspreyRunReader.Read(blibPath, @"Run"));
        }

        /// <summary>
        /// The search blib: two runs, five targets and a decoy of the first, each a <c>RefSpectra</c>
        /// row with a <c>DecoyPairs</c> row, and <c>RetentionTimes</c> rows per run as Osprey writes
        /// them (a null retention time where the precursor did not pass in the run).
        /// </summary>
        private static void WriteBlib(string path)
        {
            using var writer = new OspreyBlibWriter(path);
            writer.BeginBatch();
            long runA = writer.AddSourceFile(@"C:\data\acquisitions\RunA.raw", @"library.blib", 0.01);
            long runB = writer.AddSourceFile(@"D:\elsewhere\RunB.mzML", @"library.blib", 0.01);

            long target1 = Add(writer, TARGET_1, runA);
            long target2 = Add(writer, TARGET_2, runA);
            long target3 = Add(writer, TARGET_3, runA);
            long decoy1 = Add(writer, DECOY_1, runA);
            long target4 = Add(writer, TARGET_4, runA);
            long target5 = Add(writer, TARGET_5, runA);
            writer.AddDecoyPair(target1, false, false, 0, null);
            writer.AddDecoyPair(decoy1, true, false, 0, target1, @"reverse");
            writer.AddDecoyPair(target2, false, false, 1, null);
            writer.AddDecoyPair(target3, false, false, 2, null);
            writer.AddDecoyPair(target4, false, false, 3, null);
            writer.AddDecoyPair(target5, false, false, 4, null);

            writer.AddRetentionTime(target1, runA, 20.5, 20.2, 20.9, 0.001, true);
            writer.AddRetentionTime(target2, runA, 30.0, 29.6, 30.4, 0.01, true);
            writer.AddRetentionTime(target3, runA, 0.0, 24.0, 24.5, 0.005, true);
            writer.AddRetentionTime(decoy1, runA, 21.0, 20.7, 21.4, 0.002, true);
            writer.AddRetentionTime(target4, runA, null, 35.0, 35.6, 0.2, true);
            writer.AddRetentionTime(target5, runA, 40.0, 39.8, 40.3, 0.05, true);
            writer.AddRetentionTime(target1, runB, 22.0, 21.7, 22.4, 0.003, false);
            writer.AddRetentionTime(target2, runB, 31.0, 30.6, 31.5, 0.5, false);
            writer.Complete();
        }

        private static long Add(OspreyBlibWriter writer, Peptide peptide, long fileId)
        {
            var intensities = peptide.Fragments.Select((_, i) => 1000f * (i + 1)).ToArray();
            return writer.AddSpectrum(peptide.Sequence, peptide.Sequence, peptide.Mz, peptide.Charge, 25.0, 24.5, 25.5,
                peptide.Fragments, intensities, 0.001, fileId, 1, intensities.Sum());
        }

        /// <summary>The precursors read, in apex order, against the expected peptides and their place in the run.</summary>
        private static void AssertPrecursors(List<KnownPrecursor> actual,
            params (Peptide Peptide, double Start, double End, double Apex)[] expected)
        {
            Assert.AreEqual(expected.Length, actual.Count, string.Join(@", ", actual));
            var ordered = actual.OrderBy(p => p.Apex).ToList();
            for (int i = 0; i < expected.Length; i++)
            {
                var (peptide, start, end, apex) = expected[i];
                var precursor = ordered[i];
                Assert.AreEqual(peptide.Sequence, precursor.Peptide);
                Assert.AreEqual(peptide.Mz, precursor.Mz);
                Assert.AreEqual(peptide.Charge, precursor.Charge);
                Assert.AreEqual(start, precursor.Start);
                Assert.AreEqual(end, precursor.End);
                Assert.AreEqual(apex, precursor.Apex);
                CollectionAssert.AreEqual(peptide.Fragments, precursor.FragmentMzs, peptide.Sequence);
            }
        }

        private sealed class Peptide
        {
            public Peptide(string sequence, double mz, int charge, double[] fragments)
            {
                Sequence = sequence;
                Mz = mz;
                Charge = charge;
                Fragments = fragments;
            }

            public string Sequence { get; }
            public double Mz { get; }
            public int Charge { get; }
            public double[] Fragments { get; }

            public override string ToString()
            {
                return Sequence;
            }
        }
    }
}

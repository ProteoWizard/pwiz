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
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Spectra;
using pwiz.Quasar.Core.Output;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The pseudo-spectrum mzML (spec Stage 4) as a reader sees it: written by Quasar and read
    /// back through ProteoWizard's MSData, not by matching text, so it holds for any writer.
    /// Spectrum count and ids, MS level and centroid representation, scan time, the isolation
    /// window on every precursor, one selected ion per candidate with its charge and tier (none
    /// for a tier 3 cluster), the peaks sorted by m/z, the cluster's userParams, the source file
    /// and the software version.
    /// </summary>
    [TestClass]
    public class FileIoPseudoSpectrumMzmlTest
    {
        private const string SOURCE_FILE = @"run.raw";
        private const string VERSION = @"26.1.1.0";
        private const string COMMAND_LINE = @"Quasar -i run.raw --features all";

        [TestMethod]
        public void TestPseudoSpectrumMzmlReadBack()
        {
            var spectra = new[]
            {
                // Tier 3: no candidate, the isolation window alone; peaks not in m/z order.
                new PseudoSpectrum(@"run=r window=12 cluster=3", 21.25, 650.5, 1.5, 2.0,
                    Array.Empty<PrecursorCandidate>(), new[] { 500.25, 175.119, 300.5 }, new[] { 10.5, 30.25, 20.0 },
                    UserParams(21.2, 21.375, 21.24, 0.031, 0.012, 3, 2, 1)),
                // Co-isolated candidates: tier 1 and two tier 2, one of unknown charge.
                new PseudoSpectrum(@"run=r window=12 cluster=4 precursor=650.8123/2", 21.5, 650.5, 1.5, 2.0,
                    new[] { new PrecursorCandidate(650.8123, 2, 1), new PrecursorCandidate(651.1, 3, 2), new PrecursorCandidate(649.9, 0, 2) },
                    new[] { 200.1, 1500.75 }, new[] { 5.5, 0.125 },
                    UserParams(21.4, 21.62, 21.49, 0.027, 0.0, 2, 1, 0)),
                // Another window, one peak.
                new PseudoSpectrum(@"run=r window=13 cluster=1", 33.0625, 675.0, 12.5, 12.5,
                    new[] { new PrecursorCandidate(676.34, 4, 1) }, new[] { 431.2 }, new[] { 1e6 },
                    UserParams(32.9, 33.3, 33.05, 0.05, 0.02, 1, 1, 0)),
                // Without copies (--precursor-copies off): the window, then every candidate.
                new PseudoSpectrum(@"run=r window=13 cluster=2", 33.5, 675.0, 12.5, 12.5,
                    new[] { new PrecursorCandidate(672.8, 2, 1), new PrecursorCandidate(680.01, 3, 2) },
                    new[] { 250.5, 812.4 }, new[] { 7.0, 3.5 },
                    UserParams(33.4, 33.6, 33.5, 0.03, 0.01, 2, 2, 0), true)
            };

            using var dir = new FileIoTempDir();
            string path = dir.File(@"r.quasar.mzML");
            PseudoSpectrumMzmlWriter.Write(path, spectra, @"C:\data\" + SOURCE_FILE, VERSION, COMMAND_LINE);

            using var msData = new MSData();
            ReaderList.Default.Read(path, msData);
            AssertFileMetadata(msData);
            var list = msData.Run.SpectrumList;
            Assert.IsNotNull(list);
            Assert.AreEqual(spectra.Length, list.Count);
            for (int i = 0; i < spectra.Length; i++)
                AssertSpectrum(spectra[i], i, list.GetSpectrum(i, true));
            AssertSearchPrecursors(spectra, SageMzml.Read(path));
        }

        /// <summary>
        /// What Quasar Search reads as each spectrum's precursors: the isolation window (its target, no
        /// charge or tier) where the file gives it, then each candidate's m/z, charge (when known) and tier.
        /// </summary>
        private static void AssertSearchPrecursors(PseudoSpectrum[] expected, List<Search.RawSpectrum> actual)
        {
            Assert.AreEqual(expected.Length, actual.Count);
            for (int i = 0; i < expected.Length; i++)
            {
                var spectrum = expected[i];
                int offset = WindowPrecursors(spectrum);
                var precursors = actual[i].Precursors;
                Assert.AreEqual(offset + spectrum.Precursors.Count, precursors.Count, spectrum.NativeId);
                if (offset == 1)
                {
                    Assert.AreEqual((float)spectrum.IsolationTarget, precursors[0].Mz, spectrum.NativeId);
                    Assert.IsNull(precursors[0].Charge, spectrum.NativeId);
                    Assert.IsNull(precursors[0].Tier, spectrum.NativeId);
                }

                for (int p = 0; p < spectrum.Precursors.Count; p++)
                {
                    var candidate = spectrum.Precursors[p];
                    var precursor = precursors[offset + p];
                    Assert.AreEqual((float)candidate.Mz, precursor.Mz, spectrum.NativeId);
                    int? charge = candidate.Charge > 0 ? candidate.Charge : null;
                    Assert.AreEqual(charge, precursor.Charge, spectrum.NativeId);
                    Assert.AreEqual(candidate.Tier, precursor.Tier, spectrum.NativeId);
                }
            }
        }

        /// <summary>1 when the spectrum's first precursor is the isolation window alone, else 0.</summary>
        private static int WindowPrecursors(PseudoSpectrum spectrum)
        {
            return spectrum.WindowPrecursor || spectrum.Precursors.Count == 0 ? 1 : 0;
        }

        /// <summary>The userParams the pipeline writes for a cluster, in its order.</summary>
        private static KeyValuePair<string, double>[] UserParams(double startRt, double endRt, double mu, double sigma,
            double tau, int members, int anchors, int shared)
        {
            return new[]
            {
                new KeyValuePair<string, double>(@"start_rt", startRt),
                new KeyValuePair<string, double>(@"end_rt", endRt),
                new KeyValuePair<string, double>(@"emg_mu", mu),
                new KeyValuePair<string, double>(@"emg_sigma", sigma),
                new KeyValuePair<string, double>(@"emg_tau", tau),
                new KeyValuePair<string, double>(@"n_members", members),
                new KeyValuePair<string, double>(@"n_anchors", anchors),
                new KeyValuePair<string, double>(@"n_shared", shared)
            };
        }

        /// <summary>The run's source file and the software version and command line that wrote it.</summary>
        private static void AssertFileMetadata(MSData msData)
        {
            Assert.IsTrue(msData.FileDescription.SourceFiles.Any(f => f.Name == SOURCE_FILE),
                string.Join(@", ", msData.FileDescription.SourceFiles.Select(f => f.Name)));
            Assert.IsTrue(msData.Software.Any(s => s.Version == VERSION),
                string.Join(@", ", msData.Software.Select(s => s.Id + @" " + s.Version)));
            Assert.IsTrue(msData.DataProcessings.SelectMany(d => d.ProcessingMethods)
                .SelectMany(m => m.UserParams).Any(p => p.Value == COMMAND_LINE));
        }

        private static void AssertSpectrum(PseudoSpectrum expected, int index, Spectrum actual)
        {
            Assert.AreEqual(expected.NativeId, actual.Id);
            Assert.AreEqual(index, actual.Index);
            Assert.AreEqual(2, actual.CvParam(CVID.MS_ms_level).ValueAs<int>());
            Assert.IsTrue(actual.HasCVParam(CVID.MS_centroid_spectrum), expected.NativeId);

            Assert.AreEqual(1, actual.ScanList.Scans.Count);
            var startTime = actual.ScanList.Scans[0].CvParam(CVID.MS_scan_start_time);
            Assert.IsFalse(startTime.IsEmpty, expected.NativeId);
            Assert.AreEqual(expected.RetentionTime, startTime.TimeInSeconds() / 60.0, 1e-9);

            // One precursor per candidate, after one for the isolation window when there is none or the
            // spectrum lists its candidates.
            int offset = WindowPrecursors(expected);
            int precursorCount = offset + expected.Precursors.Count;
            Assert.AreEqual(precursorCount, actual.Precursors.Count, expected.NativeId);
            for (int p = 0; p < precursorCount; p++)
            {
                var precursor = actual.Precursors[p];
                var window = precursor.IsolationWindow;
                Assert.AreEqual(expected.IsolationTarget, window.CvParam(CVID.MS_isolation_window_target_m_z).ValueAs<double>());
                Assert.AreEqual(expected.IsolationLowerOffset, window.CvParam(CVID.MS_isolation_window_lower_offset).ValueAs<double>());
                Assert.AreEqual(expected.IsolationUpperOffset, window.CvParam(CVID.MS_isolation_window_upper_offset).ValueAs<double>());
                if (p < offset)
                {
                    Assert.AreEqual(0, precursor.SelectedIons.Count, expected.NativeId);
                    continue;
                }

                var candidate = expected.Precursors[p - offset];
                Assert.AreEqual(1, precursor.SelectedIons.Count, expected.NativeId);
                var ion = precursor.SelectedIons[0];
                Assert.AreEqual(candidate.Mz, ion.CvParam(CVID.MS_selected_ion_m_z).ValueAs<double>());
                // A charge of 0 is unknown and is not written.
                var charge = ion.CvParam(CVID.MS_charge_state);
                if (candidate.Charge > 0)
                    Assert.AreEqual(candidate.Charge, charge.ValueAs<int>());
                else
                    Assert.IsTrue(charge.IsEmpty, expected.NativeId);
                Assert.AreEqual(candidate.Tier, ion.UserParam(@"quasar precursor tier").ValueAs<int>());
            }

            // The peaks in m/z order; intensities need only single precision. ProteoWizard puts
            // peaks in order as it reads them, so the order in the file is MzmlWriterTest's to check.
            var order = Enumerable.Range(0, expected.Mzs.Length).OrderBy(i => expected.Mzs[i]).ToArray();
            var mzArray = actual.GetMZArray();
            var intensityArray = actual.GetIntensityArray();
            Assert.IsNotNull(mzArray);
            Assert.IsNotNull(intensityArray);
            Assert.AreEqual(expected.Mzs.Length, actual.DefaultArrayLength);
            CollectionAssert.AreEqual(order.Select(i => expected.Mzs[i]).ToArray(), mzArray.Data.ToArray());
            CollectionAssert.AreEqual(order.Select(i => (float)expected.Intensities[i]).ToArray(),
                intensityArray.Data.Select(v => (float)v).ToArray());

            foreach (var userParam in expected.UserParams)
            {
                var actualParam = actual.UserParam(userParam.Key);
                Assert.IsFalse(actualParam.IsEmpty, userParam.Key);
                Assert.AreEqual(userParam.Value, actualParam.ValueAs<double>(), userParam.Key);
            }
        }
    }
}

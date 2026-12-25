/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Readers;
using pwiz.Osprey.Core;
using pwiz.Osprey.DemuxTool;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// The mzML <c>Osprey.DemuxTool</c> writes, checked as written: the program and its version in the software list,
    /// each step it ran in the spectra's data processing with the command line last, every id unique and every
    /// reference resolved, and each rewritten spectrum's summary terms and selected ion true to its own peaks and
    /// window. Run on the committed slices, through the tool's own entry point.
    /// </summary>
    [TestClass]
    public class DemuxToolMzmlTest
    {
        private const string STELLAR_SLICE = @"pwiz_tools/Osprey/Osprey.Test/Data/Demux/stellar-superoverlap-profile-slice.mzML";
        private const string ASTRAL_SLICE = @"pwiz_tools/Osprey/Osprey.Test/Data/Demux/astral-me-staggered-slice.mzML";
        private const string ZTSCAN_SLICE = @"pwiz_tools/Osprey/Osprey.Test/Data/Demux/ztscan-a1-profile-slice.mzML";
        private const string ZTSCAN_KERNEL = @"pwiz_tools/Osprey/Osprey.Test/Data/Demux/ztscan-a1-kernel.profile.tsv";
        private const string STELLAR_NARROW_SLICE = @"pwiz_tools/Osprey/Osprey.Test/Data/Centrix/stellar-2th-profile-slice.mzML";

        private const string CENTROID_OPTION = @"--centroid"; // Arg literal OK: DemuxTool's own option vocabulary

        private const string MINUTE_UNIT = @"unitAccession=""UO:0000031"" unitName=""minute""";
        private const string SECOND_UNIT = @"unitAccession=""UO:0000010"" unitName=""second""";
        private const string CUSTOM_SOFTWARE = @"MS:1000799";
        private const string CONVERSION_TO_MZML = @"MS:1000544";
        private const string COMMAND_LINE = @"MS:1001885";
        private const string PEAK_PICKING = @"MS:1000035";
        private const string DATA_TRANSFORMATION = @"MS:1000452";

        private static readonly XNamespace NS = @"http://psi.hupo.org/ms/mzml";

        [TestMethod]
        public void TestDemuxToolMzmlProvenance()
        {
            string dir = Path.Combine(Path.GetTempPath(), @"OspreyDemuxToolMzml" + Guid.NewGuid().ToString(@"N"));
            Directory.CreateDirectory(dir);
            try
            {
                // The staggered joint solve: 200 acquired spectra into four 1 Th bins each, centroided by the solve.
                string demultiplexed = Path.Combine(dir, @"demultiplexed.mzML");
                var steps = RunTool(demultiplexed, @"--in", FixturePath(STELLAR_SLICE), @"--out", demultiplexed,
                    @"--scheme", @"staggered", @"--profile", @"--joint", @"--ions");
                var demultiplexing = steps.Single(m => HasUserParam(m, StaggeredDemuxSpectrumList.DEMULTIPLEXING));
                Assert.IsTrue(HasCvParam(demultiplexing, DATA_TRANSFORMATION));
                Assert.IsTrue(HasCvParam(demultiplexing, PEAK_PICKING));
                Assert.AreEqual(800, CheckRewrittenSpectra(demultiplexed, true));

                // Centrix alone: one peak picking step for MS1 and one for MS2, both this program's.
                string centroided = Path.Combine(dir, @"centroided.mzML");
                steps = RunTool(centroided, @"--in", FixturePath(STELLAR_NARROW_SLICE), @"--out", centroided,
                    @"--scheme", @"none", CENTROID_OPTION, @"centrix");
                Assert.AreEqual(2, steps.Count(m => HasCvParam(m, PEAK_PICKING)));
                CheckRewrittenSpectra(centroided, false);

                // The tool's own output as its input: the first run's steps stay ahead of the second's, under one id.
                string remultiplexed = Path.Combine(dir, @"remultiplexed.mzML");
                steps = RunTool(remultiplexed, @"--in", FixturePath(STELLAR_NARROW_SLICE), @"--out", remultiplexed,
                    @"--remultiplex", @"2");
                // The summed windows hold their members' ions, each member at its own fill time.
                double ions = TotalMs2Ions(FixturePath(STELLAR_NARROW_SLICE));
                Assert.AreEqual(ions, TotalMs2Ions(remultiplexed), 1e-5 * ions);
                int stepsOnce = steps.Count;

                // Start times in seconds are read as seconds: the same numbers in seconds come out sixty times earlier.
                string inSeconds = Path.Combine(dir, @"seconds.mzML");
                File.WriteAllText(inSeconds, File.ReadAllText(FixturePath(STELLAR_NARROW_SLICE)).Replace(MINUTE_UNIT, SECOND_UNIT));
                string secondsRemultiplexed = Path.Combine(dir, @"seconds-remultiplexed.mzML");
                RunTool(secondsRemultiplexed, @"--in", inSeconds, @"--out", secondsRemultiplexed, @"--remultiplex", @"2");
                var minutes = Ms2StartMinutes(remultiplexed);
                var fromSeconds = Ms2StartMinutes(secondsRemultiplexed);
                Assert.AreEqual(minutes.Count, fromSeconds.Count);
                for (int i = 0; i < minutes.Count; i++)
                    Assert.AreEqual(minutes[i] / 60, fromSeconds[i], 1e-9);
                string again = Path.Combine(dir, @"again.mzML");
                steps = RunTool(again, @"--in", remultiplexed, @"--out", again, @"--scheme", @"none", CENTROID_OPTION, @"centrix");
                Assert.IsTrue(steps.Count > stepsOnce);
                Assert.AreEqual(2, steps.Count(m => HasCvParam(m, COMMAND_LINE)));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        /// <summary>
        /// The tool on centroided staggered spectra (Astral, 4 Th windows staggered by 2 Th) and on a ZT Scan run: the
        /// file is as valid as the others', and staggered demultiplexing divides each acquired spectrum's intensity between
        /// its two bins without gaining or losing any.
        /// </summary>
        [TestMethod]
        public void TestDemuxToolStaggeredAndScanning()
        {
            string dir = Path.Combine(Path.GetTempPath(), @"OspreyDemuxToolSchemes" + Guid.NewGuid().ToString(@"N"));
            Directory.CreateDirectory(dir);
            try
            {
                string staggered = Path.Combine(dir, @"staggered.mzML");
                var steps = RunTool(staggered, @"--in", FixturePath(ASTRAL_SLICE), @"--out", staggered,
                    @"--scheme", @"staggered", @"--ions");
                Assert.AreEqual(1, steps.Count(m => HasUserParam(m, StaggeredDemuxSpectrumList.DEMULTIPLEXING)));
                Assert.AreEqual(688, CheckRewrittenSpectra(staggered, true));
                var acquired = Ms2Totals(FixturePath(ASTRAL_SLICE));
                var divided = Ms2Totals(staggered);
                Assert.AreEqual(344, acquired.Count);
                for (int i = 0; i < acquired.Count; i++)
                    Assert.AreEqual(acquired[i], divided[2 * i] + divided[2 * i + 1], 1e-5 * acquired[i], string.Format(@"spectrum {0}", i));

                string scanning = Path.Combine(dir, @"scanning.mzML");
                RunTool(scanning, @"--in", FixturePath(ZTSCAN_SLICE), @"--out", scanning, @"--kernel", FixturePath(ZTSCAN_KERNEL),
                    @"--scheme", @"scanning", @"--mz", @"599.6:610.2");
                Assert.AreEqual(60, CheckRewrittenSpectra(scanning, true));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        /// <summary>
        /// What the tool cannot do as asked it refuses, writing nothing: an option it does not have (those of the removed
        /// per-sweep ZT Scan solve among them), a ZT Scan run without its transmission, centroids for the solve that needs
        /// the profile, a joint MS1 for a staggered run, and stepped windows given as a scan.
        /// </summary>
        [TestMethod]
        public void TestDemuxToolRefusals()
        {
            string output = Path.Combine(Path.GetTempPath(), @"OspreyDemuxToolRefused" + Guid.NewGuid().ToString(@"N") + @".mzML");
            string kernel = FixturePath(ZTSCAN_KERNEL);
            foreach (var options in new[]
                     {
                         new[] { ZTSCAN_SLICE, @"--kernel", kernel, @"--scheme", @"scanning", @"--source-positions" },
                         new[] { ZTSCAN_SLICE, @"--kernel", kernel, @"--scheme", @"scanning", @"--sweep-l1-z", @"2" },
                         new[] { ZTSCAN_SLICE, @"--scheme", @"scanning" },
                         new[] { ZTSCAN_SLICE, @"--kernel", kernel, @"--scheme", @"scanning", CENTROID_OPTION, @"events" },
                         new[] { ASTRAL_SLICE, @"--scheme", @"staggered", @"--joint", @"--ms1", @"joint" },
                         new[] { ASTRAL_SLICE, @"--kernel", kernel },
                     })
            {
                var args = new List<string> { @"--in", FixturePath(options[0]), @"--out", output };
                args.AddRange(options.Skip(1));
                Assert.AreEqual(1, DemuxTool.Program.Main(args.ToArray()), string.Join(@" ", options));
                Assert.IsFalse(File.Exists(output), string.Join(@" ", options));
            }
        }

        /// <summary>
        /// Runs the tool and checks the document it wrote. Returns the methods of the spectrum list's data processing
        /// that are this program's, in order.
        /// </summary>
        private static List<XElement> RunTool(string output, params string[] args)
        {
            Assert.AreEqual(0, DemuxTool.Program.Main(args));
            var mzml = XDocument.Load(output).Descendants(NS + @"mzML").Single();

            // This program, by the term for software the vocabulary does not list, at this build's version.
            var softwareList = Child(mzml, @"softwareList").Elements(NS + @"software").ToList();
            var tool = softwareList.Single(s => s.Elements(NS + @"cvParam").Any(c =>
                (string)c.Attribute(@"accession") == CUSTOM_SOFTWARE && (string)c.Attribute(@"value") == MzmlProvenance.SOFTWARE_NAME &&
                (string)s.Attribute(@"version") == OspreyVersion.InformationalVersion));
            string toolId = (string)tool.Attribute(@"id");

            // Ids are unique, and every reference names one.
            var softwareIds = softwareList.Select(s => (string)s.Attribute(@"id")).ToList();
            AssertUnique(softwareIds);
            var processing = Child(mzml, @"dataProcessingList").Elements(NS + @"dataProcessing").ToList();
            var processingIds = processing.Select(d => (string)d.Attribute(@"id")).ToList();
            AssertUnique(processingIds);
            var spectrumList = Child(Child(mzml, @"run"), @"spectrumList");
            AssertUnique(spectrumList.Elements(NS + @"spectrum").Select(s => (string)s.Attribute(@"id")).ToList());
            foreach (var reference in mzml.Descendants().Attributes(@"softwareRef"))
                Assert.IsTrue(softwareIds.Contains(reference.Value), reference.Value);
            foreach (var reference in mzml.Descendants().Attributes().Where(a => a.Name == @"dataProcessingRef" || a.Name == @"defaultDataProcessingRef"))
                Assert.IsTrue(processingIds.Contains(reference.Value), reference.Value);

            // The spectra's data processing: methods in order, the last this program's conversion with its command line.
            var methods = processing.Single(d => (string)d.Attribute(@"id") == (string)spectrumList.Attribute(@"defaultDataProcessingRef"))
                .Elements(NS + @"processingMethod").ToList();
            for (int i = 0; i < methods.Count; i++)
                Assert.AreEqual(i, (int)methods[i].Attribute(@"order"));
            var last = methods.Last();
            Assert.AreEqual(toolId, (string)last.Attribute(@"softwareRef"));
            Assert.IsTrue(HasCvParam(last, CONVERSION_TO_MZML));
            Assert.AreEqual(MzmlProvenance.CommandLine(args),
                (string)CvParams(last).Single(c => (string)c.Attribute(@"accession") == COMMAND_LINE).Attribute(@"value"));
            return methods.Where(m => (string)m.Attribute(@"softwareRef") == toolId).ToList();
        }

        /// <summary>
        /// Reads the MS2 spectra back through ProteoWizard: each is centroided, its total ion current, base peak and
        /// observed range are those of the peaks written, and, when demultiplexed, its selected ion is inside its
        /// isolation window. Returns the number of spectra in the file.
        /// </summary>
        private static int CheckRewrittenSpectra(string path, bool demultiplexed)
        {
            using var msd = new MSData();
            ReaderList.Default.Read(path, msd);
            var spectra = msd.Run.SpectrumList;
            Assert.IsNotNull(spectra);
            for (int i = 0; i < spectra.Count; i++)
            {
                var spectrum = spectra.GetSpectrum(i, true);
                Assert.AreEqual(i, spectrum.Index);
                if (spectrum.Params.CvParamValueOrDefault(CVID.MS_ms_level, 0) != 2)
                    continue;
                Assert.IsTrue(spectrum.Params.HasCVParam(CVID.MS_centroid_spectrum), spectrum.Id);
                Assert.IsFalse(spectrum.Params.HasCVParam(CVID.MS_profile_spectrum), spectrum.Id);
                var mzArray = spectrum.GetMZArray();
                var intensityArray = spectrum.GetIntensityArray();
                Assert.IsNotNull(mzArray);
                Assert.IsNotNull(intensityArray);
                var mz = mzArray.Data;
                var intensity = intensityArray.Data;
                Assert.AreEqual(mz.Count, spectrum.DefaultArrayLength);
                // Intensities are written as 32-bit floats, the terms from the values before they were narrowed.
                double total = intensity.Sum();
                Assert.AreEqual(total, spectrum.Params.CvParamValueOrDefault(CVID.MS_total_ion_current, -1.0), 1e-5 * total, spectrum.Id);
                if (mz.Count > 0)
                {
                    double tallest = intensity.Max();
                    Assert.AreEqual(tallest, spectrum.Params.CvParamValueOrDefault(CVID.MS_base_peak_intensity, -1.0), 1e-5 * tallest, spectrum.Id);
                    Assert.AreEqual(mz.Min(), spectrum.Params.CvParamValueOrDefault(CVID.MS_lowest_observed_m_z, -1.0), 1e-6, spectrum.Id);
                    Assert.AreEqual(mz.Max(), spectrum.Params.CvParamValueOrDefault(CVID.MS_highest_observed_m_z, -1.0), 1e-6, spectrum.Id);
                }
                if (!demultiplexed)
                    continue;
                var precursor = spectrum.Precursors[0];
                double target = precursor.IsolationWindow.CvParamValueOrDefault(CVID.MS_isolation_window_target_m_z, 0.0);
                double lower = target - precursor.IsolationWindow.CvParamValueOrDefault(CVID.MS_isolation_window_lower_offset, 0.0);
                double upper = target + precursor.IsolationWindow.CvParamValueOrDefault(CVID.MS_isolation_window_upper_offset, 0.0);
                foreach (var selected in precursor.SelectedIons)
                {
                    double selectedMz = selected.CvParamValueOrDefault(CVID.MS_selected_ion_m_z, 0.0);
                    Assert.IsTrue(lower <= selectedMz && selectedMz <= upper, spectrum.Id);
                }
            }
            return spectra.Count;
        }

        /// <summary>
        /// The ions (intensity x fill time) of a file's MS2 spectra, summed.
        /// </summary>
        private static double TotalMs2Ions(string path)
        {
            using var msd = new MSData();
            ReaderList.Default.Read(path, msd);
            var spectra = msd.Run.SpectrumList;
            Assert.IsNotNull(spectra);
            double ions = 0;
            for (int i = 0; i < spectra.Count; i++)
            {
                var spectrum = spectra.GetSpectrum(i, true);
                if (spectrum.Params.CvParamValueOrDefault(CVID.MS_ms_level, 0) != 2)
                    continue;
                var intensity = spectrum.GetIntensityArray();
                if (intensity != null)
                    ions += intensity.Data.Sum() * spectrum.ScanList.Scans[0].CvParamValueOrDefault(CVID.MS_ion_injection_time, 0.0);
            }
            return ions;
        }

        /// <summary>Each MS2 spectrum's summed intensity.</summary>
        private static List<double> Ms2Totals(string path)
        {
            using var msd = new MSData();
            ReaderList.Default.Read(path, msd);
            var spectra = msd.Run.SpectrumList;
            Assert.IsNotNull(spectra);
            var totals = new List<double>();
            for (int i = 0; i < spectra.Count; i++)
            {
                var spectrum = spectra.GetSpectrum(i, true);
                if (spectrum.Params.CvParamValueOrDefault(CVID.MS_ms_level, 0) == 2)
                    totals.Add(spectrum.GetIntensityArray()?.Data.Sum() ?? 0);
            }
            return totals;
        }

        /// <summary>Each MS2 spectrum's start time, which the tool writes in minutes.</summary>
        private static List<double> Ms2StartMinutes(string path)
        {
            using var msd = new MSData();
            ReaderList.Default.Read(path, msd);
            var spectra = msd.Run.SpectrumList;
            Assert.IsNotNull(spectra);
            var times = new List<double>();
            for (int i = 0; i < spectra.Count; i++)
            {
                var spectrum = spectra.GetSpectrum(i);
                if (spectrum.Params.CvParamValueOrDefault(CVID.MS_ms_level, 0) != 2)
                    continue;
                var time = spectrum.ScanList.Scans[0].CvParam(CVID.MS_scan_start_time);
                Assert.AreEqual(CVID.UO_minute, time.Units);
                times.Add(spectrum.ScanList.Scans[0].CvParamValueOrDefault(CVID.MS_scan_start_time, 0.0));
            }
            Assert.AreNotEqual(0, times.Count);
            return times;
        }

        private static XElement Child(XElement element, string name)
        {
            var child = element.Element(NS + name);
            Assert.IsNotNull(child, name);
            return child;
        }

        private static IEnumerable<XElement> CvParams(XElement element)
        {
            return element.Elements(NS + @"cvParam");
        }

        private static bool HasCvParam(XElement element, string accession)
        {
            return CvParams(element).Any(c => (string)c.Attribute(@"accession") == accession);
        }

        private static bool HasUserParam(XElement element, string name)
        {
            return element.Elements(NS + @"userParam").Any(u => (string)u.Attribute(@"name") == name);
        }

        private static void AssertUnique(List<string> ids)
        {
            Assert.AreEqual(ids.Count, ids.Distinct().Count());
        }

        private static string FixturePath(string relative)
        {
            return Path.Combine(IOTest.FindPwizRoot(), relative);
        }
    }
}

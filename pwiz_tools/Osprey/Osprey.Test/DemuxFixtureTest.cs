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
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Readers;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Core;
using pwiz.Osprey.Demux;
using pwiz.Osprey.IO;
using pwiz.Osprey.Tasks;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// A real-data slice for each demultiplexing path, its output pinned to a committed golden (Data/Demux/README.md):
    /// an Orbitrap Astral staggered slice through Osprey's <c>--demux auto</c>, a Thermo Stellar SuperOverlap profile
    /// slice through the staggered joint solve and Centrix, and a SCIEX ZT Scan profile slice through the scanning joint
    /// solve. One line per output spectrum (its source scan, window, peak count, summed intensity and intensity-weighted
    /// m/z), so a refactor must reproduce every spectrum and a change to any output shows. A change meant to move them
    /// rewrites the goldens (<see cref="REBLESS_VARIABLE"/>) and says why in its commit.
    /// </summary>
    [TestClass]
    public class DemuxFixtureTest
    {
        private const string FOLDER = @"pwiz_tools/Osprey/Osprey.Test/Data/Demux";
        private const string REBLESS_VARIABLE = @"OSPREY_REBLESS_DEMUX_FIXTURE";
        private const string ASTRAL_SLICE = @"astral-me-staggered-slice.mzML";
        private const string ASTRAL_GOLDEN = @"astral-me-osprey-demux.golden.tsv";
        private const string STELLAR_SLICE = @"stellar-superoverlap-profile-slice.mzML";
        private const string STELLAR_GOLDEN = @"stellar-superoverlap-joint-demux.golden.tsv";
        private const string STELLAR_MEASURE_GOLDEN = @"stellar-superoverlap-joint-demux-sigma038.golden.tsv";
        private const string ZTSCAN_SLICE = @"ztscan-a1-profile-slice.mzML";
        private const string ZTSCAN_KERNEL = @"ztscan-a1-kernel.profile.tsv";
        private const string ZTSCAN_GOLDEN = @"ztscan-a1-joint-demux.golden.tsv";
        private const string ZTSCAN_TOOL_GOLDEN = @"ztscan-a1-tool-demux.golden.tsv";

        private const string CENTROID_OPTION = @"--centroid"; // Arg literal OK: DemuxTool's own option vocabulary
        private const string THREADS_OPTION = @"--threads"; // Arg literal OK: DemuxTool's own option vocabulary

        /// <summary>The summed intensities and mean m/z of a golden are compared to this relative tolerance.</summary>
        private const double RELATIVE_TOLERANCE = 1e-9;

        /// <summary>
        /// Orbitrap Astral, 4 Th windows staggered by 2 Th, through the search's own path: the parse writes the spectra
        /// cache and each spectrum's fill time and analyzer beside it, and <c>--demux auto</c> counts each spectrum's ions
        /// from them and writes the demultiplexed cache Osprey searches, two 2 Th bins per acquired spectrum.
        /// </summary>
        [TestMethod]
        public void TestDemuxAstralFixture()
        {
            string dir = Path.Combine(Path.GetTempPath(), @"OspreyDemuxAstral" + Guid.NewGuid().ToString(@"N"));
            Directory.CreateDirectory(dir);
            try
            {
                string input = Path.Combine(dir, ASTRAL_SLICE);
                File.Copy(FixturePath(ASTRAL_SLICE), input);
                var ctx = new PipelineContext(new OspreyConfig { DemuxMode = DemuxMode.auto, NThreads = 4 },
                    new OspreyTask[0], null, null, null);
                var index = ScoringTaskShared.EnsureSpectraCache(input, false, out _, ctx);
                Assert.AreEqual(SpectraCache.GetDemuxCachePath(input), index.CachePath);

                // Every MS2 spectrum's fill time, and the Astral analyzer, recorded beside the spectra cache.
                string cachePath = SpectraCache.GetCachePath(input);
                var acquisition = AcquisitionSidecar.Load(AcquisitionSidecar.PathFor(cachePath), input);
                Assert.IsNotNull(acquisition);
                var acquired = SpectraCache.LoadSpectraCache(cachePath, input).Ms2Spectra;
                Assert.AreEqual(344, acquired.Count);
                Assert.AreEqual(acquired.Count, acquisition.Count);
                foreach (var spectrum in acquired)
                {
                    Assert.IsTrue(acquisition.TryGet(spectrum.ScanNumber, out double fillTimeMs, out string analyzer));
                    Assert.IsTrue(fillTimeMs > 0 && fillTimeMs <= 10.2, string.Format(@"scan {0} fill time", spectrum.ScanNumber));
                    Assert.AreEqual(MassAnalyzerKind.astral, IonResponse.KindOf(analyzer));
                }

                // 8 windows of 4 Th in two sets 2 Th apart, 9 bins of 2 Th.
                var scheme = Demultiplexer.DetectScheme(acquired);
                Assert.AreEqual(DemuxSchemeKind.overlapping, scheme.Kind);
                Assert.AreEqual(2, scheme.OverlapFactor);
                Assert.AreEqual(8, scheme.Windows.Count);
                Assert.AreEqual(9, scheme.Bins.Count);

                string descriptor = DemuxCacheBuilder.CreateParams(ctx.Config).Descriptor;
                StringAssert.Contains(descriptor, @"ions_from_fill_time=True");
                List<string> GoldenLines(string demuxPath, string source)
                {
                    var demultiplexed = SpectraCache.LoadSpectraCache(demuxPath, source, descriptor).Ms2Spectra;
                    Assert.AreEqual(2 * acquired.Count, demultiplexed.Count);
                    return demultiplexed.Select((s, o) => Line(o, s.ScanNumber.ToString(CultureInfo.InvariantCulture),
                        s.IsolationWindow.LowerBound, s.IsolationWindow.UpperBound, s.Mzs, Widen(s.Intensities))).ToList();
                }
                CheckGolden(ASTRAL_GOLDEN, GoldenLines(index.CachePath, input));

                // --spectra-cache off writes neither the spectra cache nor the fill times beside it, yet the run is
                // demultiplexed from the spectra just read, as above, and keeps its demultiplexed cache. Without
                // --demux it is refused, as when the cache is written.
                string uncachedDir = Path.Combine(dir, @"no-spectra-cache");
                Directory.CreateDirectory(uncachedDir);
                string uncachedInput = Path.Combine(uncachedDir, ASTRAL_SLICE);
                File.Copy(FixturePath(ASTRAL_SLICE), uncachedInput);
                var demuxOff = new PipelineContext(new OspreyConfig { DemuxMode = DemuxMode.off, SpectraCache = false, NThreads = 4 },
                    new OspreyTask[0], null, null, null);
                Assert.ThrowsException<UserMessageException>(() =>
                    ScoringTaskShared.EnsureSpectraCache(uncachedInput, false, out _, demuxOff));
                var uncached = new PipelineContext(new OspreyConfig { DemuxMode = DemuxMode.auto, SpectraCache = false, NThreads = 4 },
                    new OspreyTask[0], null, null, null);
                var uncachedIndex = ScoringTaskShared.EnsureSpectraCache(uncachedInput, false, out _, uncached);
                Assert.AreEqual(SpectraCache.GetDemuxCachePath(uncachedInput), uncachedIndex.CachePath);
                string uncachedSpectra = SpectraCache.GetCachePath(uncachedInput);
                Assert.IsFalse(File.Exists(uncachedSpectra));
                Assert.IsFalse(File.Exists(AcquisitionSidecar.PathFor(uncachedSpectra)));
                CheckGolden(ASTRAL_GOLDEN, GoldenLines(uncachedIndex.CachePath, uncachedInput));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        /// <summary>
        /// Thermo Stellar SuperOverlap, profile: 4 Th windows in four passes 1 Th apart, each acquired spectrum split
        /// among the four 1 Th bins it covers by the staggered joint solve, each share centroided by Centrix, as
        /// <c>Osprey.DemuxTool --scheme staggered --profile --joint --ions</c> runs it. Each spectrum's ions are counted
        /// from its fill time and the ion trap's ion response. Twice: at the default sigma, which detects the most
        /// peptides (three point spacings, 0.6 Th), and at 0.38 Th, which measures fragment m/z best and keeps most M+1
        /// isotopes apart (<c>--peak-sigma-th 0.38</c>).
        /// </summary>
        [TestMethod]
        public void TestDemuxStellarFixture()
        {
            CheckStellarJoint(0, STELLAR_GOLDEN);
            CheckStellarJoint(0.38, STELLAR_MEASURE_GOLDEN);
        }

        /// <summary>
        /// SCIEX ZT Scan, profile: six sweeps of 35 encoded bins (584.8-625.0 m/z, fragments 540-565 m/z) through the
        /// scanning joint solve with its own centroids and the run's measured transmission, as
        /// <c>Osprey.DemuxTool --joint --layout centered:7</c> runs it, the survey scans centroided by the same solve.
        /// The nine output bins (600.2-609.6 m/z) keep 4 context bins and the transmission's 9-bin reach on each side,
        /// and the middle three gather all seven positions of their layout.
        /// The counts of one ion come from the profile's lowest levels, as the tool takes them.
        /// </summary>
        [TestMethod]
        public void TestDemuxZtScanFixture()
        {
            var read = SpectrumFileReader.LoadAllSpectra(FixturePath(ZTSCAN_SLICE));
            Assert.AreEqual(6 * 35, read.Ms2Spectra.Count);
            Assert.AreEqual(6, read.Ms1Spectra.Count);
            var source = new SpectraDemuxSource(read.Ms2Spectra, null, read.Ms1Spectra);

            int half = read.Ms2Spectra.Count / 2;
            double countsPerIon = IonCalibration.CountsPerIon(read.Ms2Spectra.Skip(half).Take(50)
                .SelectMany(s => s.Intensities.Select(v => (double)v)), out double fit);
            Assert.IsTrue(fit >= IonCalibration.MIN_FIT, string.Format(@"counts per ion fit {0}", fit));
            Assert.AreEqual(99.665, countsPerIon, 1.0);

            var options = new ScanningDemuxOptions
            {
                Joint = true,
                JointMs1 = true,
                JointApportion = false,
                GroupBins = 48,
                ContextBins = 4,
                BlockCycles = 4,
                CyclePad = 1,
                Layout = ScanningLayout.Parse(@"centered:7"),
                MinMz = 599.6,
                MaxMz = 610.2,
                CountsPerIon = countsPerIon,
                Threads = 4,
            };
            var kernel = ScanningKernel.Load(FixturePath(ZTSCAN_KERNEL));
            var pipeline = new ScanningDemuxPipeline(source, kernel, options, TextWriter.Null);
            Assert.AreEqual(6, pipeline.CycleCount);
            Assert.AreEqual(6 * 10, pipeline.OutputCount);
            var lines = new List<string>();
            for (int o = 0; o < pipeline.OutputCount; o++)
            {
                int baseIndex = pipeline.BaseIndex(o);
                string scan = source.NativeId(baseIndex);
                if (pipeline.IsSurvey(o))
                {
                    source.Read(baseIndex, out var surveyMz, out var surveyCounts);
                    var centroids = pipeline.CentroidSurvey(surveyMz, surveyCounts);
                    Assert.IsTrue(centroids.HasValue, string.Format(@"survey scan {0}", scan));
                    lines.Add(Line(o, scan, 0, 0, centroids.Value.Mz, centroids.Value.Counts));
                    continue;
                }
                pipeline.WindowOf(o, out double low, out double high);
                var (mz, ions) = pipeline.Peaks(o);
                lines.Add(Line(o, scan, low, high, mz, ions));
            }
            CheckGolden(ZTSCAN_GOLDEN, lines);

            // The same run stopped part-way through a sweep, or after a survey scan: that cycle is left out. Its bins in
            // groups that leave the last one alone are all solved.
            int perCycle = source.Count / 6;
            options.MinMz = 0;
            options.MaxMz = double.MaxValue;
            options.GroupBins = 34;
            options.LastCycle = 0;
            options.CyclePad = 0;
            foreach (int missing in new[] { 10, perCycle - 1 })
            {
                pipeline = new ScanningDemuxPipeline(new EditedRun(source, source.Count - missing, 0), kernel, options, TextWriter.Null);
                Assert.AreEqual(5, pipeline.CycleCount);
                Assert.IsTrue(Enumerable.Range(0, pipeline.OutputCount).Any(o => !pipeline.IsSurvey(o) && pipeline.Peaks(o).Mz.Length > 0));
            }

            // A file that lacks spectra here and there (a conversion that drops the empty ones) keeps every cycle: a missing
            // spectrum is read as empty, and the cycles that have all of theirs come out the same. The first cycle, whose
            // length is the others' measure when nothing is missing, is one that lacks some.
            options.LastCycle = int.MaxValue;
            options.BlockCycles = 1;
            var whole = new ScanningDemuxPipeline(source, kernel, options, TextWriter.Null);
            int MiddleOf(int cycle, int slot) => whole.BaseIndex(cycle * (whole.OutputCount / 6) + 1 + slot);
            var lacking = new[] { MiddleOf(0, 12), MiddleOf(3, 10), MiddleOf(3, 11) };
            var gapped = new EditedRun(source, source.Count, 0, lacking);
            pipeline = new ScanningDemuxPipeline(gapped, kernel, options, TextWriter.Null);
            Assert.AreEqual(6, pipeline.CycleCount);
            Assert.AreEqual(whole.OutputCount, pipeline.OutputCount);
            var ids = new HashSet<string>();
            int filledBeside = 0;
            for (int o = 0; o < pipeline.OutputCount; o++)
            {
                Assert.IsTrue(ids.Add(pipeline.OutputId(gapped.NativeId(pipeline.BaseIndex(o)), o)), string.Format(@"output {0}", o));
                Assert.AreEqual(whole.IsSurvey(o), pipeline.IsSurvey(o));
                if (whole.IsSurvey(o))
                    continue;
                whole.WindowOf(o, out double expectedLow, out double expectedHigh);
                pipeline.WindowOf(o, out double low, out double high);
                Assert.AreEqual(expectedLow, low, 1e-6);
                Assert.AreEqual(expectedHigh, high, 1e-6);
                var expected = whole.Peaks(o);
                var actual = pipeline.Peaks(o);
                int cycle = o / (whole.OutputCount / 6);
                if (cycle == 0 || cycle == 3)
                    filledBeside += actual.Mz.Length > 0 ? 1 : 0;
                else
                    Assert.AreEqual(Line(o, string.Empty, low, high, expected.Mz, expected.Ions), Line(o, string.Empty, low, high, actual.Mz, actual.Ions));
            }
            Assert.IsTrue(filledBeside > 0);

            // A run that starts empty takes both TOF grids from later cycles.
            var quiet = new EditedRun(source, source.Count, 2 * perCycle);
            pipeline = new ScanningDemuxPipeline(quiet, kernel, options, TextWriter.Null);
            quiet.Read(pipeline.BaseIndex(0), out var emptyMz, out var emptyCounts);
            pipeline.CentroidSurvey(emptyMz, emptyCounts);
            source.Read(3 * perCycle, out var laterMz, out var laterCounts);
            Assert.IsTrue(pipeline.CentroidSurvey(laterMz, laterCounts)?.Mz.Length > 0);
            var filled = Enumerable.Range(0, pipeline.OutputCount).Where(o => !pipeline.IsSurvey(o) && pipeline.Peaks(o).Mz.Length > 0).ToList();
            Assert.AreNotEqual(0, filled.Count);
            Assert.IsTrue(filled.All(o => pipeline.BaseIndex(o) >= 2 * perCycle));
        }

        /// <summary>
        /// The same ZT Scan slice through <c>Osprey.DemuxTool</c> itself, with the settings it gives every ZT Scan run (the
        /// solver's scanning defaults, which <see cref="TestDemuxZtScanFixture"/> does not use): the joint solve whether or
        /// not it is asked for, the same at any thread count. As acquired (<c>--raw</c>), and with each run of adjacent
        /// points made one peak, the tool keeps every count.
        /// </summary>
        [TestMethod]
        public void TestDemuxToolZtScanFixture()
        {
            string dir = Path.Combine(Path.GetTempPath(), @"OspreyDemuxToolZtScan" + Guid.NewGuid().ToString(@"N"));
            Directory.CreateDirectory(dir);
            try
            {
                List<ToolSpectrum> Run(string name, params string[] options)
                {
                    string output = Path.Combine(dir, name + @".mzML");
                    var args = new List<string>
                    {
                        @"--in", FixturePath(ZTSCAN_SLICE), @"--kernel", FixturePath(ZTSCAN_KERNEL), @"--out", output,
                        @"--scheme", @"scanning", @"--layout", @"centered:7", @"--mz", @"599.6:610.2",
                    };
                    args.AddRange(options);
                    Assert.AreEqual(0, DemuxTool.Program.Main(args.ToArray()), name);
                    return ReadToolSpectra(output);
                }

                var demultiplexed = Run(@"default", THREADS_OPTION, @"4");
                Assert.AreEqual(6 * 10, demultiplexed.Count);
                Assert.IsTrue(demultiplexed.All(s => s.IsCentroid));
                var lines = demultiplexed.Select((s, o) => s.ToLine(o)).ToList();
                CheckGolden(ZTSCAN_TOOL_GOLDEN, lines);
                CollectionAssert.AreEqual(lines,
                    Run(@"joint", @"--joint", THREADS_OPTION, @"1").Select((s, o) => s.ToLine(o)).ToList());

                // Shares written as profile are labeled profile.
                var shares = Run(@"shares", @"--joint-centrix", @"--joint-profile", @"--cycles", @"2:3").Where(s => s.Upper > 0).ToList();
                Assert.AreEqual(2 * 9, shares.Count);
                Assert.IsTrue(shares.All(s => !s.IsCentroid));

                var acquired = ReadToolSpectra(FixturePath(ZTSCAN_SLICE)).ToDictionary(s => s.Id);
                var raw = Run(@"raw", @"--raw").Where(s => s.Upper > 0).ToList();
                var events = Run(@"events", @"--raw", CENTROID_OPTION, @"events").Where(s => s.Upper > 0).ToList();
                Assert.AreEqual(6 * 9, raw.Count);
                Assert.AreEqual(raw.Count, events.Count);
                for (int i = 0; i < raw.Count; i++)
                {
                    double counts = acquired[raw[i].Id].Intensities.Sum();
                    Assert.IsTrue(counts > 0, raw[i].Id);
                    Assert.AreEqual(counts, raw[i].Intensities.Sum(), 1e-6 * counts, raw[i].Id);
                    Assert.AreEqual(raw[i].Id, events[i].Id);
                    Assert.AreEqual(counts, events[i].Intensities.Sum(), 1e-6 * counts, raw[i].Id);
                    Assert.IsTrue(events[i].Mzs.Count < raw[i].Mzs.Count, raw[i].Id);
                    // Each is labeled what it holds: the profile as read, and its events' centroids.
                    Assert.IsFalse(raw[i].IsCentroid, raw[i].Id);
                    Assert.IsTrue(events[i].IsCentroid, raw[i].Id);
                }
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        /// <summary>One spectrum of a file the tool read or wrote; its window is 0 to 0 for a survey scan.</summary>
        private sealed class ToolSpectrum
        {
            public string Id { get; set; }
            public bool IsCentroid { get; set; }
            public double Lower { get; set; }
            public double Upper { get; set; }
            public IReadOnlyList<double> Mzs { get; set; }
            public IReadOnlyList<double> Intensities { get; set; }

            public string ToLine(int output)
            {
                return Line(output, Id, Lower, Upper, Mzs, Intensities);
            }
        }

        private static List<ToolSpectrum> ReadToolSpectra(string path)
        {
            using var msd = new MSData();
            ReaderList.Default.Read(path, msd);
            var list = msd.Run.SpectrumList;
            Assert.IsNotNull(list);
            var spectra = new List<ToolSpectrum>();
            for (int i = 0; i < list.Count; i++)
            {
                var spectrum = list.GetSpectrum(i, true);
                var read = new ToolSpectrum
                {
                    Id = spectrum.Id,
                    IsCentroid = spectrum.Params.HasCVParam(CVID.MS_centroid_spectrum),
                    Mzs = spectrum.GetMZArray()?.Data.ToArray() ?? new double[0],
                    Intensities = spectrum.GetIntensityArray()?.Data.ToArray() ?? new double[0],
                };
                if (spectrum.Precursors.Count > 0)
                {
                    var window = spectrum.Precursors[0].IsolationWindow;
                    double target = window.CvParamValueOrDefault(CVID.MS_isolation_window_target_m_z, 0.0);
                    read.Lower = target - window.CvParamValueOrDefault(CVID.MS_isolation_window_lower_offset, 0.0);
                    read.Upper = target + window.CvParamValueOrDefault(CVID.MS_isolation_window_upper_offset, 0.0);
                }
                spectra.Add(read);
            }
            return spectra;
        }

        /// <summary>A run cut to its first spectra, or whose first spectra are empty, or some of whose are missing.</summary>
        private sealed class EditedRun : IDemuxSource
        {
            private readonly IDemuxSource _source;
            private readonly int _emptyBefore;
            private readonly int[] _kept;

            public EditedRun(IDemuxSource source, int count, int emptyBefore, params int[] missing)
            {
                _source = source;
                _kept = Enumerable.Range(0, count).Except(missing).ToArray();
                _emptyBefore = emptyBefore;
            }

            public int Count
            {
                get { return _kept.Length; }
            }

            public string NativeId(int index)
            {
                return _source.NativeId(_kept[index]);
            }

            public DemuxSpectrumInfo Describe(int index)
            {
                return _source.Describe(_kept[index]);
            }

            public void Read(int index, out IReadOnlyList<double> mz, out IReadOnlyList<double> intensity)
            {
                mz = new double[0];
                intensity = new double[0];
                if (index >= _emptyBefore)
                    _source.Read(_kept[index], out mz, out intensity);
            }

            public void Release(int index)
            {
                _source.Release(_kept[index]);
            }

            public void Forget(int index)
            {
                _source.Forget(_kept[index]);
            }
        }

        /// <summary>
        /// The Stellar SuperOverlap slice through the staggered joint solve at one profile peak sigma, Th (0: the run's).
        /// </summary>
        private static void CheckStellarJoint(double peakSigmaTh, string golden)
        {
            var read = SpectrumFileReader.LoadAllSpectra(FixturePath(STELLAR_SLICE));
            var ms2 = read.Ms2Spectra;
            Assert.AreEqual(200, ms2.Count);
            var acquisitions = Acquisitions(read, MassAnalyzerKind.ion_trap);

            var scheme = Demultiplexer.DetectScheme(ms2);
            Assert.AreEqual(DemuxSchemeKind.overlapping, scheme.Kind);
            Assert.AreEqual(4, scheme.OverlapFactor);
            Assert.AreEqual(8, scheme.Windows.Count);
            Assert.AreEqual(11, scheme.Bins.Count);

            var options = new ScanningDemuxOptions
            {
                Joint = true, IonsFromFillTime = true, Threads = 4, LinearPeakSigmaTh = peakSigmaTh
            };
            options.JointParameters.UseStaggeredDefaults();
            var pipeline = new StaggeredDemuxPipeline(new SpectraDemuxSource(ms2, acquisitions), options, TextWriter.Null);
            Assert.AreEqual(4 * ms2.Count, pipeline.OutputCount);
            var lines = new List<string>();
            for (int o = 0; o < pipeline.OutputCount; o++)
            {
                var bin = pipeline.BinOf(o);
                var (mz, ions) = pipeline.Peaks(o);
                double perIon = pipeline.IntensityPerIon(o);
                lines.Add(Line(o, ms2[pipeline.BaseIndex(o)].ScanNumber.ToString(CultureInfo.InvariantCulture),
                    bin.LowerBound, bin.UpperBound, mz, ions.Select(v => v * perIon).ToArray()));
            }
            CheckGolden(golden, lines);
        }

        private static string FixturePath(string name)
        {
            return Path.Combine(IOTest.FindPwizRoot(), FOLDER, name);
        }

        /// <summary>Each MS2 spectrum's fill time and its analyzer's ion response, all of the kind expected.</summary>
        private static SpectrumAcquisition[] Acquisitions(SpectrumFileResult read, MassAnalyzerKind expected)
        {
            var acquisitions = new SpectrumAcquisition[read.Ms2Spectra.Count];
            for (int i = 0; i < acquisitions.Length; i++)
            {
                uint scan = read.Ms2Spectra[i].ScanNumber;
                Assert.IsTrue(read.Acquisition.TryGet(scan, out double fillTimeMs, out string analyzer));
                Assert.IsTrue(fillTimeMs > 0, string.Format(@"scan {0} fill time", scan));
                var kind = IonResponse.KindOf(analyzer);
                Assert.AreEqual(expected, kind, string.Format(@"scan {0} analyzer", scan));
                acquisitions[i] = new SpectrumAcquisition(fillTimeMs, IonResponse.Of(kind));
            }
            return acquisitions;
        }

        private static double[] Widen(float[] values)
        {
            return values.Select(v => (double)v).ToArray();
        }

        /// <summary>
        /// One output spectrum: its index, source scan, window (0 for a survey scan), peak count, summed intensity and
        /// intensity-weighted mean m/z.
        /// </summary>
        private static string Line(int output, string scan, double low, double high, IReadOnlyList<double> mz,
            IReadOnlyList<double> intensity)
        {
            var ic = CultureInfo.InvariantCulture;
            double sum = 0, weighted = 0;
            for (int i = 0; i < mz.Count; i++)
            {
                sum += intensity[i];
                weighted += intensity[i] * mz[i];
            }
            return string.Join("\t", output.ToString(ic), scan, low.ToString(@"F4", ic), high.ToString(@"F4", ic),
                mz.Count.ToString(ic), sum.ToString(@"R", ic), (sum > 0 ? weighted / sum : 0).ToString(@"R", ic));
        }

        /// <summary>
        /// The output spectra against the committed golden: index, scan, window and peak count exactly, summed intensity
        /// and mean m/z to <see cref="RELATIVE_TOLERANCE"/>. With the rebless variable set, rewrites the golden and fails,
        /// so a changed output is never accepted silently.
        /// </summary>
        private static void CheckGolden(string name, IReadOnlyList<string> lines)
        {
            string path = FixturePath(name);
            var all = new List<string> { string.Join("\t", @"output", @"scan", @"window_lower", @"window_upper", @"peaks",
                @"intensity", @"mean_mz") };
            all.AddRange(lines);
            if (Environment.GetEnvironmentVariable(REBLESS_VARIABLE) == @"1")
            {
                File.WriteAllLines(path, all);
                Assert.Fail(@"Reblessed {0} ({1} was set); review the diff and commit it.", path, REBLESS_VARIABLE);
            }
            Assert.IsTrue(File.Exists(path), path);
            var expected = File.ReadAllLines(path).Where(l => l.Length > 0).ToArray();
            Assert.AreEqual(expected.Length, all.Count, @"output spectra");
            for (int i = 1; i < all.Count; i++)
            {
                var want = expected[i].Split('\t');
                var have = all[i].Split('\t');
                for (int f = 0; f < 5; f++)
                    Assert.AreEqual(want[f], have[f], string.Format(@"{0} line {1} field {2}", name, i, f));
                for (int f = 5; f < 7; f++)
                {
                    double wantValue = double.Parse(want[f], CultureInfo.InvariantCulture);
                    double haveValue = double.Parse(have[f], CultureInfo.InvariantCulture);
                    Assert.AreEqual(wantValue, haveValue, Math.Abs(wantValue) * RELATIVE_TOLERANCE,
                        string.Format(@"{0} line {1} field {2}", name, i, f));
                }
            }
        }
    }
}

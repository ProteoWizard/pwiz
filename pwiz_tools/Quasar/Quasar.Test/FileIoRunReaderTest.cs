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
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Instruments;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Spectra;
using Pwiz.Util.Misc;
using pwiz.ProteowizardWrapper;
using pwiz.Quasar.Features.Data;
using pwiz.Quasar.IO;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Reading a run for Stage 1 (<see cref="RunReader"/>): the isolation scheme, the MS1 scans
    /// and the MS2 scans grouped by window, each with its time, injection time, isolation window,
    /// analyzer, polarity, representation, base peak and centroids in m/z order. Checked on a DIA
    /// mzML written here through ProteoWizard, where every value is known, and on a Thermo
    /// Stellar raw file against what ProteoWizard's own reader says about it.
    /// </summary>
    [TestClass]
    public class FileIoRunReaderTest
    {
        private const string THERMO_RAW = @"source_cid_test_3scans.raw";
        private const double TIME_TOLERANCE = 1e-9;

        /// <summary>
        /// A DIA run in mzML: three cycles of an Orbitrap MS1 and three windows (two read by the
        /// Astral analyzer, one by an ion trap), given out of m/z order and one with a target
        /// jittered inside the tolerance; then an MS2 with no isolation window, an MS3 and a
        /// negative-mode profile MS1.
        /// </summary>
        [TestMethod]
        public void TestRunReaderDiaMzml()
        {
            var plan = PlanDiaRun();
            using var dir = new FileIoTempDir();
            string path = dir.File(@"dia.mzML");
            WriteMzml(path, plan);

            // The scheme: one target per window, in m/z order, with neither the MS3 nor the
            // MS2 without an isolation window, and the jittered target not a window of its own.
            CollectionAssert.AreEqual(new[] { 450.0, 460.25, 470.5 }, RunReader.ReadWindowTargets(path).ToArray());

            var progress = new List<(int Read, int Total)>();
            var run = RunReader.Read(path, progress: (read, total) => progress.Add((read, total)));
            Assert.AreEqual(path, run.SourcePath);
            Assert.AreEqual(@"Orbitrap Astral", run.InstrumentModel);
            AssertRun(plan, run);
            Assert.AreEqual(3, run.Windows.Count);
            CollectionAssert.AreEqual(new[] { 3, 3, 3 }, run.Windows.Select(w => w.Scans.Count).ToArray());
            Assert.AreEqual(450.0, run.Windows[0].Target);
            Assert.AreEqual(4.5, run.Windows[1].LowerOffset);
            Assert.AreEqual(5.5, run.Windows[1].UpperOffset);
            Assert.AreEqual(6.0, run.Windows[2].UpperOffset);
            Assert.AreEqual(4, run.Ms1.Count);
            CollectionAssert.AreEqual(Enumerable.Range(1, plan.Count).Select(i => (i, plan.Count)).ToArray(), progress.ToArray());

            // The ion conversion follows: alpha for the Astral scans and for the Orbitrap MS1.
            var astralScan = run.Windows[0].Scans[0].Header;
            Assert.AreEqual(MassAnalyzer.astral, astralScan.Analyzer);
            Assert.AreEqual(1.53, IonCalibration.Alpha(run.InstrumentModel, astralScan.Analyzer));
            Assert.AreEqual(10.62, IonCalibration.Alpha(run.InstrumentModel, run.Ms1[0].Header.Analyzer));

            // One window, no MS1: only what is kept is read, numbered among what is kept.
            var one = RunReader.Read(path, target => Math.Abs(target - 460.25) < 0.01, false);
            Assert.AreEqual(0, one.Ms1.Count);
            Assert.AreEqual(1, one.Windows.Count);
            Assert.AreEqual(0, one.Windows[0].Index);
            Assert.AreEqual(460.25, one.Windows[0].Target);
            AssertScans(plan.Where(s => s.MsLevel == 2 && s.Target == 460.25).ToList(), one.Windows[0].Scans);

            AssertAnalyzerNames();
        }

        /// <summary>
        /// A Thermo Stellar raw file (ProteoWizard's own test data: three ion trap MS2 scans of
        /// one target), read with vendor centroiding, against the same file read through
        /// ProteoWizard's MSData and its vendor centroiding directly. Inconclusive only in a
        /// build without the vendor readers.
        /// </summary>
        [TestMethod]
        public void TestRunReaderThermoRaw()
        {
            string rawPath = Path.Combine(FindCheckoutRoot(), @"pwiz", @"data", @"vendor_readers", @"Thermo",
                @"Reader_Thermo_Test.data", THERMO_RAW);
            Assert.IsTrue(File.Exists(rawPath), rawPath);

            // Touching the wrapper registers the vendor readers with ProteoWizard's reader list.
            Assert.AreEqual(0, VendorReaderRegistration.Failures.Count, string.Join(@"; ", VendorReaderRegistration.Failures));
            List<PlannedScan> expected;
            string expectedModel;
            try
            {
                expected = ReadWithMsData(rawPath, out expectedModel);
            }
            catch (VendorSupportNotEnabledException)
            {
                Assert.Inconclusive(@"This build has no vendor readers: " + THERMO_RAW + @" cannot be read.");
                return;
            }

            Assert.AreEqual(3, expected.Count);
            var run = RunReader.Read(rawPath);
            Assert.AreEqual(expectedModel, run.InstrumentModel);
            Assert.AreEqual(@"Stellar", run.InstrumentModel);
            CollectionAssert.AreEqual(expected.Where(s => s.MsLevel == 2).Select(s => s.Target.GetValueOrDefault()).Distinct().ToArray(),
                RunReader.ReadWindowTargets(rawPath).ToArray());
            AssertRun(expected, run);
            Assert.AreEqual(1, run.Windows.Count);
            var header = run.Windows[0].Scans[0].Header;
            Assert.AreEqual(MassAnalyzer.ion_trap, header.Analyzer);
            Assert.IsTrue(header.HasInjectionTime);
            Assert.AreEqual(0.97, IonCalibration.Alpha(run.InstrumentModel, header.Analyzer));
        }

        /// <summary>Analyzer names as ProteoWizard gives them, one per component joined by '/'.</summary>
        private static void AssertAnalyzerNames()
        {
            Assert.AreEqual(MassAnalyzer.unknown, RunReader.AnalyzerOf(null));
            Assert.AreEqual(MassAnalyzer.unknown, RunReader.AnalyzerOf(string.Empty));
            Assert.AreEqual(MassAnalyzer.orbitrap, RunReader.AnalyzerOf(@"quadrupole/orbitrap"));
            Assert.AreEqual(MassAnalyzer.astral, RunReader.AnalyzerOf(@"quadrupole/asymmetric track lossless time-of-flight analyzer"));
            Assert.AreEqual(MassAnalyzer.astral, RunReader.AnalyzerOf(@"Astral"));
            Assert.AreEqual(MassAnalyzer.ion_trap, RunReader.AnalyzerOf(@"radial ejection linear ion trap"));
            Assert.AreEqual(MassAnalyzer.ion_trap, RunReader.AnalyzerOf(@"quadrupole/axial ejection linear ion trap"));
            Assert.AreEqual(MassAnalyzer.ion_trap, RunReader.AnalyzerOf(@"quadrupole ion trap"));
            Assert.AreEqual(MassAnalyzer.other, RunReader.AnalyzerOf(@"fourier transform ion cyclotron resonance mass spectrometer"));
            Assert.AreEqual(MassAnalyzer.other, RunReader.AnalyzerOf(@"quadrupole/time-of-flight"));
        }

        /// <summary>
        /// The run against the scans it should hold: the MS1 scans in file order, and the MS2
        /// scans with an isolation target grouped by target within 0.01 m/z, windows in target
        /// order and their scans in time order.
        /// </summary>
        private static void AssertRun(IReadOnlyList<PlannedScan> plan, RunData run)
        {
            AssertScans(plan.Where(s => s.MsLevel == 1).ToList(), run.Ms1);

            var ms2 = plan.Where(s => s.MsLevel == 2 && s.Target.HasValue).OrderBy(s => s.Target.GetValueOrDefault()).ToList();
            var windows = new List<List<PlannedScan>>();
            foreach (var scan in ms2)
            {
                if (windows.Count > 0 && scan.Target.GetValueOrDefault() - windows[windows.Count - 1][0].Target.GetValueOrDefault() < 0.01)
                    windows[windows.Count - 1].Add(scan);
                else
                    windows.Add(new List<PlannedScan> { scan });
            }

            Assert.AreEqual(windows.Count, run.Windows.Count);
            for (int w = 0; w < windows.Count; w++)
            {
                var window = run.Windows[w];
                var first = windows[w][0];
                Assert.AreEqual(w, window.Index);
                Assert.AreEqual(first.Target.GetValueOrDefault(), window.Target, TIME_TOLERANCE);
                Assert.AreEqual(first.Lower, window.LowerOffset, TIME_TOLERANCE);
                Assert.AreEqual(first.Upper, window.UpperOffset, TIME_TOLERANCE);
                AssertScans(windows[w].OrderBy(s => s.Rt).ToList(), window.Scans);
            }
        }

        private static void AssertScans(IReadOnlyList<PlannedScan> expected, IReadOnlyList<SpectrumData> actual)
        {
            Assert.AreEqual(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
                AssertScan(expected[i], actual[i]);
        }

        /// <summary>Every field of the header, the native id and the centroids, which are put in m/z order.</summary>
        private static void AssertScan(PlannedScan expected, SpectrumData actual)
        {
            var header = actual.Header;
            string id = expected.Id;
            Assert.AreEqual(expected.Index, header.Index, id);
            Assert.AreEqual(expected.MsLevel, header.MsLevel, id);
            Assert.AreEqual(expected.Rt, header.RetentionTime, TIME_TOLERANCE, id);
            if (expected.InjectionTime.HasValue)
                Assert.AreEqual((float)expected.InjectionTime.Value, header.InjectionTimeMs, 1e-4f, id);
            else
                Assert.IsTrue(float.IsNaN(header.InjectionTimeMs), id);
            Assert.AreEqual(expected.InjectionTime.HasValue, header.HasInjectionTime, id);
            if (expected.MsLevel == 1)
            {
                Assert.IsTrue(double.IsNaN(header.IsolationTarget), id);
                Assert.IsTrue(double.IsNaN(header.IsolationLower), id);
                Assert.IsTrue(double.IsNaN(header.IsolationUpper), id);
                Assert.IsFalse(header.HasIsolationWindow, id);
            }
            else
            {
                double target = expected.Target ?? double.NaN;
                Assert.AreEqual(target, header.IsolationTarget, TIME_TOLERANCE, id);
                Assert.AreEqual(target - expected.Lower, header.IsolationLower, TIME_TOLERANCE, id);
                Assert.AreEqual(target + expected.Upper, header.IsolationUpper, TIME_TOLERANCE, id);
                // Half open, as Skyline: the lower bound is inside, the upper bound is not.
                Assert.IsTrue(header.IsolationContains(target), id);
                Assert.IsTrue(header.IsolationContains(target - expected.Lower), id);
                Assert.IsFalse(header.IsolationContains(target + expected.Upper), id);
            }

            var order = Enumerable.Range(0, expected.Mzs.Length).OrderBy(i => expected.Mzs[i]).ToArray();
            var mzs = order.Select(i => expected.Mzs[i]).ToArray();
            var intensities = order.Select(i => expected.Intensities[i]).ToArray();
            CollectionAssert.AreEqual(mzs, actual.Mz, id);
            CollectionAssert.AreEqual(intensities, actual.Intensity, id);
            Assert.AreEqual(mzs.Length, header.PeakCount, id);
            Assert.AreEqual(intensities.Sum(), header.TotalIonCurrent, 1e-9 * Math.Max(1.0, intensities.Sum()), id);
            // The first of equal maxima is the base peak.
            int basePeak = Array.IndexOf(intensities, intensities.Max());
            Assert.AreEqual(mzs[basePeak], header.BasePeakMz, id);
            Assert.AreEqual((float)intensities[basePeak], header.BasePeakIntensity, id);
            AssertPeakQueries(actual, basePeak);

            Assert.AreEqual(expected.Negative ? Polarity.negative : Polarity.positive, header.Polarity, id);
            Assert.AreEqual(expected.Centroided, header.Centroided, id);
            Assert.AreEqual(expected.Analyzer, header.Analyzer, id);
            Assert.AreEqual(Id.Abbreviate(expected.Id), actual.Details.NativeId, id);
        }

        /// <summary>
        /// The range queries on the centroids as read: over every peak, the base peak and the
        /// whole intensity; over the m/z of one peak, that peak; between peaks or below them all,
        /// nothing.
        /// </summary>
        private static void AssertPeakQueries(SpectrumData spectrum, int basePeak)
        {
            var mz = spectrum.Mz;
            int last = mz.Length - 1;
            Assert.AreEqual(basePeak, spectrum.MostIntenseIn(mz[0], mz[last]));
            Assert.AreEqual(spectrum.Intensity.Sum(), spectrum.SumIn(mz[0], mz[last]), 1e-9 * Math.Max(1.0, spectrum.Intensity.Sum()));
            Assert.AreEqual(last, spectrum.MostIntenseIn(mz[last], mz[last]));
            Assert.AreEqual(spectrum.Intensity[last], spectrum.SumIn(mz[last], mz[last]));
            Assert.AreEqual(-1, spectrum.MostIntenseIn(mz[0] - 2.0, mz[0] - 1.0));
            Assert.AreEqual(0.0, spectrum.SumIn(mz[0] - 2.0, mz[0] - 1.0));
            Assert.AreEqual(0, SpectrumData.LowerBound(mz, double.NegativeInfinity));
            Assert.AreEqual(last, SpectrumData.LowerBound(mz, mz[last]));
            Assert.AreEqual(mz.Length, SpectrumData.LowerBound(mz, mz[last] + 1e-6));
        }

        /// <summary>
        /// The DIA run of <see cref="TestRunReaderDiaMzml"/>, in file order: per cycle an MS1 and
        /// the windows at 470.5 (offsets 5 and 6), 450 (5 and 5) and 460.25 (4.5 and 5.5).
        /// </summary>
        private static List<PlannedScan> PlanDiaRun()
        {
            var plan = new List<PlannedScan>();
            for (int cycle = 0; cycle < 3; cycle++)
            {
                double start = 10.0 + 0.05 * cycle;
                plan.Add(new PlannedScan(1, start, 12.5 + cycle, null, 0, 0, MassAnalyzer.orbitrap,
                    new[] { 700.1 + cycle, 450.2, 900.3 }, new[] { 2500.5, 1000.0, 10.0 }));
                // Two equal maxima: the base peak is the one of lower m/z.
                plan.Add(new PlannedScan(2, start + 0.01, 3.25, 470.5, 5.0, 6.0, MassAnalyzer.astral,
                    new[] { 300.25 + cycle, 200.5 }, new[] { 7.0, 7.0 }));
                // The second cycle's target is off by 0.003 m/z, as a vendor's rounding may leave it.
                plan.Add(new PlannedScan(2, start + 0.02, 3.5, cycle == 1 ? 450.003 : 450.0, 5.0, 5.0, MassAnalyzer.astral,
                    new[] { 600.0, 150.1, 300.2 + cycle }, new[] { 2.5, 10.0, 5.0 }));
                // The last cycle's ion trap scan has no injection time.
                plan.Add(new PlannedScan(2, start + 0.03, cycle == 2 ? null : 20.0, 460.25, 4.5, 5.5, MassAnalyzer.ion_trap,
                    new[] { 250.0 + cycle }, new[] { 42.0 + cycle }));
            }

            // Read by neither the scheme nor the windows: an MS2 with no isolation window, an MS3.
            plan.Add(new PlannedScan(2, 10.20, 3.5, null, 0, 0, MassAnalyzer.astral, new[] { 321.0 }, new[] { 1.0 }));
            plan.Add(new PlannedScan(3, 10.21, 30.0, 480.0, 1.0, 1.0, MassAnalyzer.ion_trap, new[] { 222.0 }, new[] { 2.0 }));
            // A negative-mode profile MS1 without an injection time.
            plan.Add(new PlannedScan(1, 10.22, null, null, 0, 0, MassAnalyzer.orbitrap,
                new[] { 500.0, 500.01, 500.02 }, new[] { 1.0, 3.0, 1.0 }) { Negative = true, Centroided = false });

            for (int i = 0; i < plan.Count; i++)
            {
                plan[i].Index = i;
                plan[i].Id = @"controllerType=0 controllerNumber=1 scan=" + (i + 1);
            }

            return plan;
        }

        /// <summary>
        /// Writes <paramref name="plan"/> as indexed mzML through ProteoWizard: an Orbitrap Astral
        /// with an Orbitrap and an Astral configuration, and an ion trap configuration.
        /// </summary>
        private static void WriteMzml(string path, IReadOnlyList<PlannedScan> plan)
        {
            using var msData = new MSData { Id = @"dia" };
            msData.CVs.AddRange(MSData.DefaultCVList);
            msData.FileDescription.FileContent.Set(CVID.MS_MS1_spectrum);
            msData.FileDescription.FileContent.Set(CVID.MS_MSn_spectrum);
            var configurations = new Dictionary<MassAnalyzer, InstrumentConfiguration>
            {
                [MassAnalyzer.orbitrap] = Configuration(@"IC1", CVID.MS_Orbitrap_Astral, CVID.MS_orbitrap, CVID.MS_inductive_detector),
                [MassAnalyzer.astral] = Configuration(@"IC2", CVID.MS_Orbitrap_Astral,
                    CVID.MS_asymmetric_track_lossless_time_of_flight_analyzer, CVID.MS_electron_multiplier),
                [MassAnalyzer.ion_trap] = Configuration(@"IC3", null, CVID.MS_radial_ejection_linear_ion_trap,
                    CVID.MS_electron_multiplier)
            };
            msData.InstrumentConfigurations.AddRange(configurations.Values);
            msData.Run.Id = @"dia";
            msData.Run.DefaultInstrumentConfiguration = configurations[MassAnalyzer.orbitrap];
            var list = new SpectrumListSimple();
            foreach (var scan in plan)
                list.Spectra.Add(ToSpectrum(scan, configurations[scan.Analyzer]));
            msData.Run.SpectrumList = list;
            MSDataFile.Write(msData, path);
        }

        private static InstrumentConfiguration Configuration(string id, CVID? model, CVID analyzer, CVID detector)
        {
            var configuration = new InstrumentConfiguration(id);
            if (model.HasValue)
                configuration.Set(model.Value);
            configuration.ComponentList.Add(new Component(CVID.MS_nanoelectrospray, 1));
            configuration.ComponentList.Add(new Component(CVID.MS_quadrupole, 2));
            configuration.ComponentList.Add(new Component(analyzer, 3));
            configuration.ComponentList.Add(new Component(detector, 4));
            return configuration;
        }

        private static Spectrum ToSpectrum(PlannedScan planned, InstrumentConfiguration configuration)
        {
            var spectrum = new Spectrum { Id = planned.Id, Index = planned.Index };
            spectrum.Params.Set(CVID.MS_ms_level, planned.MsLevel);
            spectrum.Params.Set(planned.MsLevel == 1 ? CVID.MS_MS1_spectrum : CVID.MS_MSn_spectrum);
            spectrum.Params.Set(planned.Centroided ? CVID.MS_centroid_spectrum : CVID.MS_profile_spectrum);
            spectrum.Params.Set(planned.Negative ? CVID.MS_negative_scan : CVID.MS_positive_scan);

            var scan = new Scan { InstrumentConfiguration = configuration };
            scan.Set(CVID.MS_scan_start_time, planned.Rt, CVID.UO_minute);
            if (planned.InjectionTime.HasValue)
                scan.Set(CVID.MS_ion_injection_time, planned.InjectionTime.Value, CVID.UO_millisecond);
            spectrum.ScanList.Scans.Add(scan);
            spectrum.ScanList.Set(CVID.MS_no_combination);

            if (planned.MsLevel > 1)
            {
                // Without a target, only the selected ion says what was fragmented.
                var precursor = new Precursor(planned.Target ?? 555.5);
                if (planned.Target.HasValue)
                {
                    precursor.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, planned.Target.Value, CVID.MS_m_z);
                    precursor.IsolationWindow.Set(CVID.MS_isolation_window_lower_offset, planned.Lower, CVID.MS_m_z);
                    precursor.IsolationWindow.Set(CVID.MS_isolation_window_upper_offset, planned.Upper, CVID.MS_m_z);
                }

                precursor.Activation.Set(CVID.MS_beam_type_collision_induced_dissociation);
                spectrum.Precursors.Add(precursor);
            }

            spectrum.SetMZIntensityArrays(planned.Mzs, planned.Intensities, CVID.MS_number_of_detector_counts);
            return spectrum;
        }

        /// <summary>
        /// <paramref name="path"/> as ProteoWizard's MSData reads it, every spectrum vendor
        /// centroided: what <see cref="RunReader"/> should report for each, and the model of the
        /// first instrument configuration that names one.
        /// </summary>
        private static List<PlannedScan> ReadWithMsData(string path, out string model)
        {
            using var msData = new MSData();
            ReaderList.Default.Read(path, msData);
            model = msData.InstrumentConfigurations.Select(ModelOf).FirstOrDefault(m => !string.IsNullOrEmpty(m));
            var list = msData.Run.SpectrumList;
            Assert.IsNotNull(list);
            var vendor = list as IVendorCentroidingSpectrumList;
            Assert.IsNotNull(vendor);
            var scans = new List<PlannedScan>();
            for (int i = 0; i < list.Count; i++)
            {
                var spectrum = vendor.GetCentroidSpectrum(i, true, new IntegerSet(1, int.MaxValue));
                var scan = spectrum.ScanList.Scans[0];
                var injection = scan.CvParam(CVID.MS_ion_injection_time);
                double? target = null;
                double lower = 0, upper = 0;
                if (spectrum.Precursors.Count > 0)
                {
                    var window = spectrum.Precursors[0].IsolationWindow;
                    target = window.CvParam(CVID.MS_isolation_window_target_m_z).ValueAs<double>();
                    lower = window.CvParam(CVID.MS_isolation_window_lower_offset).ValueAs<double>();
                    upper = window.CvParam(CVID.MS_isolation_window_upper_offset).ValueAs<double>();
                }

                var mzArray = spectrum.GetMZArray();
                var intensityArray = spectrum.GetIntensityArray();
                Assert.IsNotNull(mzArray);
                Assert.IsNotNull(intensityArray);
                scans.Add(new PlannedScan(spectrum.CvParam(CVID.MS_ms_level).ValueAs<int>(),
                    scan.CvParam(CVID.MS_scan_start_time).TimeInSeconds() / 60.0,
                    injection.IsEmpty ? null : injection.ValueAs<double>(), target, lower, upper,
                    AnalyzerOf(scan.InstrumentConfiguration), mzArray.Data.ToArray(), intensityArray.Data.ToArray())
                {
                    Index = i,
                    Id = spectrum.Id,
                    Negative = spectrum.HasCVParam(CVID.MS_negative_scan),
                    Centroided = spectrum.HasCVParam(CVID.MS_centroid_spectrum)
                });
            }

            return scans;
        }

        /// <summary>The model a configuration names: its free-text model when it has one, else its CV term.</summary>
        private static string ModelOf(InstrumentConfiguration configuration)
        {
            var freeText = configuration.UserParam(@"instrument model");
            if (!freeText.IsEmpty)
                return freeText.Value;
            var term = configuration.CvParamChild(CVID.MS_instrument_model);
            return term.IsEmpty || term.Cvid == CVID.MS_instrument_model ? null : term.Name;
        }

        /// <summary>The analyzer of a configuration by the CV hierarchy of its analyzer components.</summary>
        private static MassAnalyzer AnalyzerOf(InstrumentConfiguration configuration)
        {
            var analyzers = configuration?.ComponentList.Where(c => c.Type == ComponentType.Analyzer)
                .Select(c => c.CvParamChild(CVID.MS_mass_analyzer_type).Cvid).ToList();
            if (analyzers == null || analyzers.Count == 0)
                return MassAnalyzer.unknown;
            if (analyzers.Any(a => CvLookup.CvIsA(a, CVID.MS_asymmetric_track_lossless_time_of_flight_analyzer)))
                return MassAnalyzer.astral;
            if (analyzers.Any(a => CvLookup.CvIsA(a, CVID.MS_orbitrap)))
                return MassAnalyzer.orbitrap;
            if (analyzers.Any(a => CvLookup.CvIsA(a, CVID.MS_ion_trap)))
                return MassAnalyzer.ion_trap;
            return MassAnalyzer.other;
        }

        /// <summary>The checkout root: the folder above the test binaries that holds pwiz and pwiz_tools.</summary>
        private static string FindCheckoutRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, @"pwiz", @"data")) &&
                    Directory.Exists(Path.Combine(dir.FullName, @"pwiz_tools")))
                {
                    return dir.FullName;
                }
            }

            Assert.Fail(@"No checkout root above " + AppContext.BaseDirectory);
            return null;
        }

        /// <summary>A scan as written to, or read independently from, a run file: what RunReader should report.</summary>
        private sealed class PlannedScan
        {
            public PlannedScan(int msLevel, double rt, double? injectionTime, double? target, double lower, double upper,
                MassAnalyzer analyzer, double[] mzs, double[] intensities)
            {
                MsLevel = msLevel;
                Rt = rt;
                InjectionTime = injectionTime;
                Target = target;
                Lower = lower;
                Upper = upper;
                Analyzer = analyzer;
                Mzs = mzs;
                Intensities = intensities;
            }

            public int Index { get; set; }
            public string Id { get; set; }
            public int MsLevel { get; }
            public double Rt { get; }
            public double? InjectionTime { get; }
            public double? Target { get; }
            public double Lower { get; }
            public double Upper { get; }
            public MassAnalyzer Analyzer { get; }
            public double[] Mzs { get; }
            public double[] Intensities { get; }
            public bool Negative { get; set; }
            public bool Centroided { get; set; } = true;

            public override string ToString()
            {
                return Id;
            }
        }
    }
}

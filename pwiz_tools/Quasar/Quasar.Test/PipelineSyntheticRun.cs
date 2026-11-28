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
using System.Linq;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Instruments;
using Pwiz.Data.MsData.Spectra;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Core.Elution;
using pwiz.Quasar.Core.Traces;
using pwiz.Quasar.Features.Data;
using pwiz.Quasar.Features.Hardklor;
using pwiz.Quasar.IO;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// A small synthetic DIA run for the pipeline tests, written as mzML with pwiz-sharp. Each
    /// cycle is one MS1 scan and one MS2 scan per isolation window. Peptides elute with an EMG
    /// profile; their b and y fragments appear in their window's MS2 scans as isotope envelopes
    /// (an Orbitrap) or as single unit-resolution centroids whose m/z moves from scan to scan
    /// (an ion trap), and their doubly charged precursors appear in the MS1 scans (and, for a
    /// peptide that asks for it, unfragmented in the MS2 scans too). Every scan
    /// also holds random background centroids, and carries an injection time, so its intensities
    /// convert to ion rates and it counts rate x injection time ions. A profile is set by its area:
    /// its rate, ions per second, integrated over seconds (a pseudo-spectrum reports the apex rate).
    /// Everything is drawn from a seeded <see cref="Random"/>.
    /// </summary>
    internal sealed class PipelineSyntheticRun
    {
        /// <summary>The time between scans of one window, in minutes.</summary>
        public const double CYCLE_MINUTES = 0.02;

        public const double START_MINUTES = 10.0;
        public const float MS1_INJECTION_MS = 50f;
        public const float MS2_INJECTION_MS = 20f;

        /// <summary>The half width of every isolation window, in m/z.</summary>
        public const double WINDOW_OFFSET = 10.0;

        /// <summary>The instrument models, as their CV terms name them and the ion calibration table knows them.</summary>
        public const string ORBITRAP_MODEL = @"Orbitrap Exploris 480";
        public const string ION_TRAP_MODEL = @"Stellar";

        /// <summary>How far a unit-resolution centroid moves from its m/z, at most, from scan to scan.</summary>
        public const double UNIT_JITTER = 0.075;

        /// <summary>Every peptide's elution profile, at its own apex: about 4 scans of a window at half height.</summary>
        public static readonly EmgShape PEAK = new EmgShape(0.0, 0.03, 0.015);

        /// <summary>
        /// The areas (rate integrated over seconds) of a peptide's fragments in the order they are named: at 20 ms per MS2
        /// scan the strongest counts about 1,500 ions at its apex.
        /// </summary>
        private static readonly double[] FRAGMENT_AREAS =
            { 360000.0, 300000.0, 255000.0, 216000.0, 186000.0, 162000.0, 138000.0, 120000.0, 105000.0, 90000.0 };

        /// <summary>The precursor's area (rate integrated over seconds) in the MS1 scans: about 3,600 ions at its apex at 50 ms.</summary>
        private const double PRECURSOR_AREA = 360000.0;

        /// <summary>A peak is not seen in scans where its profile is below this fraction of its apex.</summary>
        private const double DETECTION_FRACTION = 0.02;

        /// <summary>A peak's intensity varies by up to this fraction from scan to scan.</summary>
        private const double INTENSITY_NOISE = 0.05;

        private const int MS1_BACKGROUND_PEAKS = 30;
        private const int MS2_BACKGROUND_PEAKS = 20;

        /// <summary>The ions a background centroid counts in its scan, on average.</summary>
        private const double BACKGROUND_IONS = 15.0;

        /// <summary>
        /// Background peaks keep at least this far, in m/z, from any peptide peak of their scan and
        /// from the background of the two scans before it in the same window, so the background
        /// never links into a trace, even within a unit-resolution tolerance.
        /// </summary>
        private const double BACKGROUND_CLEARANCE = 0.5;

        private const double WATER = 18.0105646837;

        private static readonly PwizEnvelopeModel MODEL = new PwizEnvelopeModel();

        private static readonly Dictionary<char, double> RESIDUE_MASSES = new Dictionary<char, double>
        {
            ['G'] = 57.02146372, ['A'] = 71.03711381, ['S'] = 87.03202840, ['P'] = 97.05276388,
            ['V'] = 99.06841391, ['T'] = 101.04767846, ['L'] = 113.08406398, ['I'] = 113.08406398,
            ['N'] = 114.04292744, ['D'] = 115.02694303, ['Q'] = 128.05857751, ['K'] = 128.09496302,
            ['E'] = 129.04259309, ['H'] = 137.05891186, ['F'] = 147.06841391, ['R'] = 156.10111103,
            ['Y'] = 163.06333853, ['W'] = 186.07931295
        };

        private readonly Random _random;

        /// <summary>The background m/z of the last two scans, by channel: -1 for MS1, else the window.</summary>
        private readonly Dictionary<int, Queue<List<double>>> _recentBackground = new Dictionary<int, Queue<List<double>>>();

        /// <param name="ionTrap">True for unit-resolution scans from an ion trap, false for an Orbitrap.</param>
        /// <param name="windowTargets">The isolation window targets, in increasing m/z.</param>
        /// <param name="cycles">The number of cycles, so of scans in each window.</param>
        /// <param name="peptides">The peptides, each in one of the windows.</param>
        public PipelineSyntheticRun(bool ionTrap, double[] windowTargets, int cycles, params Peptide[] peptides)
        {
            IonTrap = ionTrap;
            WindowTargets = windowTargets;
            Cycles = cycles;
            Peptides = peptides;
            _random = new Random(17);
        }

        public bool IonTrap { get; }
        public double[] WindowTargets { get; }
        public int Cycles { get; }
        public IReadOnlyList<Peptide> Peptides { get; }

        /// <summary>When false, no scan has an injection time.</summary>
        public bool InjectionTimes { get; set; } = true;

        /// <summary>When false, the instrument configuration names no mass analyzer.</summary>
        public bool NamesAnalyzer { get; set; } = true;

        /// <summary>The number of spectra written: an MS1 scan and one MS2 scan per window, every cycle.</summary>
        public int SpectrumCount => Cycles * (WindowTargets.Length + 1);

        /// <summary>The analyzer every scan is recorded with.</summary>
        public MassAnalyzer Analyzer => IonTrap ? MassAnalyzer.ion_trap : MassAnalyzer.orbitrap;

        /// <summary>The time of the MS2 scan of window <paramref name="window"/> in cycle <paramref name="cycle"/>.</summary>
        public double Ms2Time(int cycle, int window)
        {
            return Ms1Time(cycle) + (window + 1) * CYCLE_MINUTES / (WindowTargets.Length + 1);
        }

        public double Ms1Time(int cycle)
        {
            return START_MINUTES + cycle * CYCLE_MINUTES;
        }

        /// <summary>
        /// Ions per second per unit of intensity, and the exposure (injection time, s), of a scan of
        /// the given level, as the pipeline converts them.
        /// </summary>
        public (double RatePerIntensity, double Exposure) Conversion(int msLevel)
        {
            return IonCalibration.Conversion(msLevel == 1 ? MS1_INJECTION_MS : MS2_INJECTION_MS,
                IonCalibration.Alpha(IonTrap ? ION_TRAP_MODEL : ORBITRAP_MODEL, Analyzer));
        }

        /// <summary>Writes the run to <paramref name="path"/> as mzML.</summary>
        public void Write(string path)
        {
            using var msd = new MSData { Id = @"quasar-pipeline-synthetic" };
            foreach (var cv in MSData.DefaultCVList)
                msd.CVs.Add(cv);
            msd.FileDescription.FileContent.Set(CVID.MS_MS1_spectrum);
            msd.FileDescription.FileContent.Set(CVID.MS_MSn_spectrum);
            var instrument = new InstrumentConfiguration(@"IC1");
            instrument.Set(IonTrap ? CVID.MS_Stellar : CVID.MS_Orbitrap_Exploris_480);
            instrument.ComponentList.Add(new Component(CVID.MS_electrospray_ionization, 1));
            if (NamesAnalyzer)
                instrument.ComponentList.Add(new Component(IonTrap ? CVID.MS_radial_ejection_linear_ion_trap : CVID.MS_orbitrap, 2));
            instrument.ComponentList.Add(new Component(IonTrap ? CVID.MS_electron_multiplier : CVID.MS_inductive_detector, 3));
            msd.InstrumentConfigurations.Add(instrument);
            msd.Run.Id = msd.Id;
            msd.Run.DefaultInstrumentConfiguration = instrument;

            var spectra = new SpectrumListSimple();
            for (int cycle = 0; cycle < Cycles; cycle++)
            {
                double time = Ms1Time(cycle);
                var ms1 = new List<(double Mz, double Intensity)>();
                foreach (var peptide in Peptides)
                {
                    AddPeaks(ms1, peptide.PrecursorMz, 2, PrecursorFinder.ISOTOPE_SPACING, peptide.PrecursorAbundances,
                        PRECURSOR_AREA, peptide.Shape, time, Conversion(1));
                }

                AddBackground(ms1, -1, MS1_BACKGROUND_PEAKS, 350.0, 1000.0, Conversion(1));
                spectra.Spectra.Add(NewSpectrum(spectra.Spectra.Count, 1, time, MS1_INJECTION_MS, instrument, ms1));

                for (int window = 0; window < WindowTargets.Length; window++)
                {
                    time = Ms2Time(cycle, window);
                    var ms2 = new List<(double Mz, double Intensity)>();
                    foreach (var peptide in Peptides.Where(p => p.Window == window))
                    {
                        foreach (var fragment in peptide.Fragments)
                        {
                            AddPeaks(ms2, fragment.Mz, fragment.Charge, PwizEnvelopeModel.ISOTOPE_SPACING, fragment.Abundances,
                                fragment.Area, peptide.Shape, time, Conversion(2));
                        }

                        if (peptide.UnfragmentedArea > 0.0)
                        {
                            AddPeaks(ms2, peptide.PrecursorMz, 2, PwizEnvelopeModel.ISOTOPE_SPACING, peptide.PrecursorAbundances,
                                peptide.UnfragmentedArea, peptide.Shape, time, Conversion(2));
                        }
                    }

                    AddBackground(ms2, window, MS2_BACKGROUND_PEAKS, 150.0, 1000.0, Conversion(2));
                    var spectrum = NewSpectrum(spectra.Spectra.Count, 2, time, MS2_INJECTION_MS, instrument, ms2);
                    var precursor = new Precursor();
                    precursor.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, WindowTargets[window], CVID.MS_m_z);
                    precursor.IsolationWindow.Set(CVID.MS_isolation_window_lower_offset, WINDOW_OFFSET, CVID.MS_m_z);
                    precursor.IsolationWindow.Set(CVID.MS_isolation_window_upper_offset, WINDOW_OFFSET, CVID.MS_m_z);
                    precursor.SelectedIons.Add(new SelectedIon(WindowTargets[window]));
                    precursor.Activation.Set(CVID.MS_beam_type_collision_induced_dissociation);
                    spectrum.Precursors.Add(precursor);
                    spectra.Spectra.Add(spectrum);
                }
            }

            msd.Run.SpectrumList = spectra;
            MSDataFile.Write(msd, path);
        }

        /// <summary>
        /// The peaks of one ion at <paramref name="time"/>: its isotopes, <paramref name="spacing"/>
        /// / <paramref name="charge"/> apart, or on an ion trap one centroid holding them all, moved
        /// by up to <see cref="UNIT_JITTER"/>. Nothing below the detection limit. The profile's rate
        /// is its <paramref name="area"/> (rate integrated over seconds) spread over the shape (unit area in minutes), and
        /// an intensity is a rate whatever the scan's injection time.
        /// </summary>
        private void AddPeaks(List<(double Mz, double Intensity)> peaks, double mz, int charge, double spacing,
            IReadOnlyList<double> abundances, double area, EmgShape shape, double time,
            (double RatePerIntensity, double Exposure) conversion)
        {
            double density = shape.Density(time);
            if (density < DETECTION_FRACTION * shape.Density(shape.Mode))
                return;
            double rate = area / ClusterMember.SECONDS_PER_MINUTE * density *
                          (1.0 + INTENSITY_NOISE * (2.0 * _random.NextDouble() - 1.0));
            double intensity = rate / conversion.RatePerIntensity;
            if (IonTrap)
            {
                peaks.Add((mz + UNIT_JITTER * (2.0 * _random.NextDouble() - 1.0), intensity));
                return;
            }

            double basePeak = intensity / abundances.Sum();
            for (int k = 0; k < abundances.Count; k++)
                peaks.Add((mz + k * spacing / charge, basePeak * abundances[k]));
        }

        /// <summary>
        /// Random centroids between <paramref name="low"/> and <paramref name="high"/>, clear of
        /// the peptides' peaks and of the recent background of <paramref name="channel"/> (the MS1
        /// scans, or one window's).
        /// </summary>
        private void AddBackground(List<(double Mz, double Intensity)> peaks, int channel, int count, double low,
            double high, (double RatePerIntensity, double Exposure) conversion)
        {
            double ionsPerIntensity = conversion.RatePerIntensity * conversion.Exposure;
            if (!_recentBackground.TryGetValue(channel, out var recent))
            {
                recent = new Queue<List<double>>();
                _recentBackground.Add(channel, recent);
            }

            var clear = peaks.Select(p => p.Mz).Concat(recent.SelectMany(r => r)).ToList();
            var added = new List<double>();
            while (added.Count < count)
            {
                double mz = low + (high - low) * _random.NextDouble();
                double intensity = BACKGROUND_IONS * (0.5 + _random.NextDouble()) / ionsPerIntensity;
                if (clear.Any(s => Math.Abs(s - mz) < BACKGROUND_CLEARANCE))
                    continue;
                peaks.Add((mz, intensity));
                added.Add(mz);
                clear.Add(mz);
            }

            recent.Enqueue(added);
            if (recent.Count > 2)
                recent.Dequeue();
        }

        private Spectrum NewSpectrum(int index, int msLevel, double time, float injectionMs, InstrumentConfiguration instrument,
            List<(double Mz, double Intensity)> peaks)
        {
            var sorted = peaks.OrderBy(p => p.Mz).ToList();
            var spectrum = new Spectrum
            {
                Index = index,
                Id = string.Format(CultureInfo.InvariantCulture, @"controllerType=0 controllerNumber=1 scan={0}", index + 1)
            };
            spectrum.Params.Set(CVID.MS_ms_level, msLevel);
            spectrum.Params.Set(msLevel == 1 ? CVID.MS_MS1_spectrum : CVID.MS_MSn_spectrum);
            spectrum.Params.Set(CVID.MS_centroid_spectrum);
            spectrum.Params.Set(CVID.MS_positive_scan);
            var scan = new Scan { InstrumentConfiguration = instrument };
            scan.Set(CVID.MS_scan_start_time, time, CVID.UO_minute);
            if (InjectionTimes)
                scan.Set(CVID.MS_ion_injection_time, injectionMs, CVID.UO_millisecond);
            spectrum.ScanList.Scans.Add(scan);
            spectrum.ScanList.Set(CVID.MS_no_combination);
            spectrum.SetMZIntensityArrays(sorted.Select(p => p.Mz).ToArray(), sorted.Select(p => p.Intensity).ToArray(),
                CVID.MS_number_of_detector_counts);
            return spectrum;
        }

        /// <summary>The isotope abundances of a molecule of <paramref name="neutralMass"/>, as Hardklor models it: the most abundant 1.</summary>
        private static double[] IsotopeAbundances(double neutralMass)
        {
            return MODEL.Distribution(Averagine.Compute(neutralMass), HardklorModelLibrary.ABUNDANCE_CUTOFF)
                .Select(p => p.Abundance).ToArray();
        }

        private static double ResidueMass(string residues)
        {
            return residues.Sum(r => RESIDUE_MASSES[r]);
        }

        /// <summary>A peptide of the run: its sequence, its window, its elution and its fragments.</summary>
        public sealed class Peptide
        {
            /// <param name="sequence">Unmodified residues.</param>
            /// <param name="window">The index of the isolation window its precursor falls in.</param>
            /// <param name="apex">The apex of its elution profile, in minutes.</param>
            /// <param name="fragmentNames">Its fragments, b or y ions such as y7, with a + per charge above 1 (y7++).</param>
            public Peptide(string sequence, int window, double apex, params string[] fragmentNames)
            {
                Sequence = sequence;
                Window = window;
                Shape = PEAK.WithModeAt(apex);
                PrecursorMass = ResidueMass(sequence) + WATER;
                PrecursorMz = (PrecursorMass + 2 * TraceBuilder.PROTON) / 2;
                PrecursorAbundances = IsotopeAbundances(PrecursorMass);
                Fragments = fragmentNames.Select((name, i) => new Fragment(sequence, name, FRAGMENT_AREAS[i])).ToArray();
            }

            public string Sequence { get; }
            public int Window { get; }
            public EmgShape Shape { get; }

            /// <summary>The peptide's monoisotopic mass.</summary>
            public double PrecursorMass { get; }

            /// <summary>The monoisotopic m/z of the doubly charged precursor.</summary>
            public double PrecursorMz { get; }

            public IReadOnlyList<double> PrecursorAbundances { get; }
            public IReadOnlyList<Fragment> Fragments { get; }

            /// <summary>
            /// When positive, the precursor also survives unfragmented in the MS2 scans, its doubly
            /// charged envelope with this area (rate integrated over seconds).
            /// </summary>
            public double UnfragmentedArea { get; set; }

            public override string ToString()
            {
                return Sequence;
            }
        }

        /// <summary>A b or y fragment ion of a peptide, at one charge, with its area (rate integrated over seconds).</summary>
        public sealed class Fragment
        {
            public Fragment(string sequence, string name, double area)
            {
                Name = name;
                Charge = Math.Max(1, name.Count(c => c == '+'));
                int length = int.Parse(name.Substring(1).TrimEnd('+'), CultureInfo.InvariantCulture);
                NeutralMass = name[0] == 'b'
                    ? ResidueMass(sequence.Substring(0, length))
                    : ResidueMass(sequence.Substring(sequence.Length - length)) + WATER;
                Area = area;
                Abundances = IsotopeAbundances(NeutralMass);
            }

            public string Name { get; }
            public int Charge { get; }

            /// <summary>The monoisotopic mass of the ion without its charging protons.</summary>
            public double NeutralMass { get; }

            public double Area { get; }
            public IReadOnlyList<double> Abundances { get; }

            /// <summary>The monoisotopic m/z at the ion's own charge.</summary>
            public double Mz => (NeutralMass + Charge * TraceBuilder.PROTON) / Charge;

            /// <summary>The monoisotopic m/z singly charged, where Quasar puts an isotope envelope's trace.</summary>
            public double SinglyChargedMz => NeutralMass + TraceBuilder.PROTON;

            public override string ToString()
            {
                return Name;
            }
        }
    }
}

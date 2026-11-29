/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), crates/sage/src/spectrum.rs,
 * Copyright (c) 2022 Michael Lazear, MIT License (see THIRD-PARTY-NOTICES.txt).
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

namespace pwiz.Quasar.Search
{
    /// <summary>A peak after deisotoping, with the charge and envelope it was assigned.</summary>
    public struct Deisotoped : IEquatable<Deisotoped>
    {
        public Deisotoped(float mz, float intensity, int? charge, int? envelope)
        {
            Mz = mz;
            Intensity = intensity;
            Charge = charge;
            Envelope = envelope;
        }

        public float Mz { get; set; }

        /// <summary>The intensity of this peak plus every isotope peak of its envelope above it.</summary>
        public float Intensity { get; set; }

        public int? Charge { get; set; }

        /// <summary>The index of the envelope's parent peak, null for a parent or an isolated peak.</summary>
        public int? Envelope { get; set; }

        public bool Equals(Deisotoped other)
        {
            return Mz.Equals(other.Mz) && Intensity.Equals(other.Intensity) && Charge == other.Charge &&
                   Envelope == other.Envelope;
        }

        public override bool Equals(object obj)
        {
            return obj is Deisotoped other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Mz, Intensity, Charge, Envelope);
        }

        public override string ToString()
        {
            return $@"Deisotoped[{Mz}, {Intensity}, {Charge}, {Envelope}]";
        }
    }

    /// <summary>A precursor of an MSn spectrum: selected ion (or isolation target) m/z and what is known about it.</summary>
    public sealed class Precursor
    {
        public float Mz { get; set; }
        public float? Intensity { get; set; }
        public int? Charge { get; set; }
        public string SpectrumRef { get; set; }

        /// <summary>The isolation window as a Da tolerance around the precursor m/z, when the file gives one.</summary>
        public Tolerance? IsolationWindow { get; set; }

        public float? InverseIonMobility { get; set; }

        /// <summary>
        /// Quasar's precursor tier (not in Sage): 1 for an MS1 isotope envelope, 2 for an unfragmented
        /// precursor in MS2; null when the file gives none, as for the isolation window itself.
        /// </summary>
        public int? Tier { get; set; }
    }

    /// <summary>Centroid or profile peaks. Sage searches centroids only.</summary>
    public enum Representation
    {
        profile,
        centroid
    }

    /// <summary>
    /// A spectrum as read, before processing. As in Sage, readers set every field themselves.
    /// </summary>
    public sealed class RawSpectrum
    {
        public RawSpectrum()
        {
            Id = @"";
            Precursors = new List<Precursor>();
            Mz = Array.Empty<float>();
            Intensity = Array.Empty<float>();
        }

        public int FileId { get; set; }
        public int MsLevel { get; set; }
        public string Id { get; set; }
        public List<Precursor> Precursors { get; set; }
        public Representation Representation { get; set; }

        /// <summary>Scan start time in minutes.</summary>
        public float ScanStartTime { get; set; }

        public float IonInjectionTime { get; set; }
        public float TotalIonCurrent { get; set; }
        public float[] Mz { get; set; }
        public float[] Intensity { get; set; }

        /// <summary>Ion mobility of each peak, or null.</summary>
        public float[] Mobility { get; set; }
    }

    /// <summary>
    /// A spectrum ready to search: peaks as singly charged neutral masses (m/z - proton, times
    /// the peak charge when deisotoped), sorted by mass, top N by intensity.
    /// </summary>
    public sealed class ProcessedSpectrum
    {
        public ProcessedSpectrum()
        {
            Id = @"";
            Precursors = new List<Precursor>();
            Masses = Array.Empty<float>();
            Intensities = Array.Empty<float>();
            Charges = Array.Empty<byte>();
            Mobilities = Array.Empty<float>();
        }

        public int Level { get; set; }
        public string Id { get; set; }
        public int FileId { get; set; }

        /// <summary>Retention time in minutes.</summary>
        public float ScanStartTime { get; set; }

        public float IonInjectionTime { get; set; }

        /// <summary>The selected ions of the precursors, for MSn spectra.</summary>
        public List<Precursor> Precursors { get; set; }

        /// <summary>Peak masses, ascending.</summary>
        public float[] Masses { get; set; }

        /// <summary>Peak intensities, parallel to <see cref="Masses"/>.</summary>
        public float[] Intensities { get; set; }

        /// <summary>Peak charges, parallel to <see cref="Masses"/>.</summary>
        public byte[] Charges { get; set; }

        /// <summary>Ion mobility of each peak for ion-mobility MS1 spectra, empty otherwise.</summary>
        public float[] Mobilities { get; set; }

        public float TotalIonCurrent { get; set; }

        public int Count => Masses.Length;

        /// <summary>The m/z of peak <paramref name="idx"/> at its charge.</summary>
        public float PeakMz(int idx)
        {
            return Masses[idx] / Charges[idx] + Mass.PROTON;
        }

        /// <summary>The neutral mass and charge of the first precursor, when it has a charge.</summary>
        public (float Mass, int Charge)? ExtractMs1Precursor()
        {
            var precursor = Precursors.FirstOrDefault();
            if (precursor?.Charge == null)
                return null;
            int charge = precursor.Charge.Value;
            return ((precursor.Mz - Mass.PROTON) * charge, charge);
        }

        /// <summary>Whether <paramref name="mz"/> is inside the first precursor's isolation window, when there is one.</summary>
        public bool? InIsolationWindow(float mz)
        {
            var precursor = Precursors.FirstOrDefault();
            if (precursor?.IsolationWindow == null)
                return null;
            var (lo, hi) = precursor.IsolationWindow.Value.Bounds(precursor.Mz - Mass.PROTON);
            return mz >= lo && mz <= hi;
        }

        /// <summary>A copy whose peak arrays can be replaced without changing this spectrum.</summary>
        public ProcessedSpectrum Clone()
        {
            return (ProcessedSpectrum)MemberwiseClone();
        }
    }

    /// <summary>
    /// Turns raw spectra into searchable ones: top N peaks, optionally deisotoped, as neutral masses.
    /// </summary>
    public sealed class SpectrumProcessor
    {
        /// <param name="takeTopN">Keep only the N most intense peaks.</param>
        /// <param name="deisotope">Deisotope and assign fragment charges.</param>
        /// <param name="minDeisotopeMz">Peaks below this m/z are not used as isotope parents.</param>
        public SpectrumProcessor(int takeTopN, bool deisotope, float minDeisotopeMz)
        {
            TakeTopN = takeTopN;
            Deisotope = deisotope;
            MinDeisotopeMz = minDeisotopeMz;
        }

        public int TakeTopN { get; }
        public float MinDeisotopeMz { get; }
        public bool Deisotope { get; }

        /// <summary>
        /// The most intense peak within <paramref name="tolerance"/> of <paramref name="center"/>
        /// (shifted by <paramref name="offset"/>), the last of equal ones; -1 if there is none.
        /// </summary>
        public static int SelectMostIntensePeak(float[] masses, float[] intensities, float center, Tolerance tolerance,
            float offset = 0.0f)
        {
            var (lo, hi) = tolerance.Bounds(center);
            lo += offset;
            hi += offset;

            var (i, j) = BinarySearch.Slice(masses, lo, hi);
            int bestPeak = -1;
            float maxInt = 0.0f;
            for (int idx = i; idx < j; idx++)
            {
                if (masses[idx] >= lo && masses[idx] <= hi && intensities[idx] >= maxInt)
                {
                    maxInt = intensities[idx];
                    bestPeak = idx;
                }
            }

            return bestPeak;
        }

        /// <summary>
        /// <see cref="SelectMostIntensePeak"/> for an m/z (Th) tolerance: a peak of charge c
        /// (mass = (m/z - proton) x c) matches when its m/z is within the tolerance of the
        /// fragment's m/z at c times the searched charge, so its mass window is the tolerance times c
        /// around <paramref name="center"/> (the fragment mass divided by the searched charge).
        /// With singly charged peaks this is the Da search. <paramref name="maxCharge"/> is the
        /// highest peak charge of the spectrum.
        /// </summary>
        public static int SelectMostIntensePeakMz(float[] masses, float[] intensities, byte[] charges, float center,
            Tolerance tolerance, int maxCharge)
        {
            float lower = center + Math.Min(tolerance.Lo, tolerance.Lo * maxCharge);
            float upper = center + Math.Max(tolerance.Hi, tolerance.Hi * maxCharge);
            var (i, j) = BinarySearch.Slice(masses, lower, upper);
            int bestPeak = -1;
            float maxInt = 0.0f;
            for (int idx = i; idx < j; idx++)
            {
                int charge = charges[idx];
                float lo = center + tolerance.Lo * charge;
                float hi = center + tolerance.Hi * charge;
                if (masses[idx] >= lo && masses[idx] <= hi && intensities[idx] >= maxInt)
                {
                    maxInt = intensities[idx];
                    bestPeak = idx;
                }
            }

            return bestPeak;
        }

        /// <summary>
        /// Finds C13 isotope peaks within <paramref name="ppm"/> and folds their intensity into
        /// the parent peak, for charges 1 to <paramref name="maxCharge"/>.
        /// </summary>
        public static Deisotoped[] DeisotopePeaks(float[] mz, float[] intensity, int maxCharge, float ppm, float minMz)
        {
            var peaks = new Deisotoped[mz.Length];
            for (int i = 0; i < mz.Length; i++)
                peaks[i] = new Deisotoped(mz[i], intensity[i], null, null);

            // Is the peak at index i an isotope peak? Two pointers, j the fast one.
            for (int i = mz.Length - 1; i >= 0; i--)
            {
                int j = Math.Max(i - 1, 0);
                while (mz[i] - mz[j] <= Mass.NEUTRON + Tolerance.PpmToDeltaMass(mz[i], ppm) && mz[j] >= minMz)
                {
                    float delta = mz[i] - mz[j];
                    float tol = Tolerance.PpmToDeltaMass(mz[i], ppm);
                    for (int charge = 1; charge <= maxCharge; charge++)
                    {
                        float iso = Mass.NEUTRON / charge;
                        if (Math.Abs(delta - iso) <= tol && intensity[i] < intensity[j])
                        {
                            // Make sure this peak is not already part of another charge's envelope.
                            if (peaks[i].Charge.HasValue && peaks[i].Charge.Value != charge)
                                continue;
                            peaks[j].Intensity += peaks[i].Intensity;
                            peaks[j].Charge = charge;
                            peaks[i].Charge = charge;
                            peaks[i].Envelope = j;
                        }
                    }

                    j = Math.Max(j - 1, 0);
                    if (j == 0)
                        break;
                }
            }

            return peaks;
        }

        /// <summary>Points every envelope member at its top parent and zeroes the members' intensity.</summary>
        public static void PathCompression(Deisotoped[] peaks)
        {
            for (int idx = 0; idx < peaks.Length; idx++)
            {
                if (!peaks[idx].Envelope.HasValue)
                    continue;
                int parent = peaks[idx].Envelope.Value;
                if (peaks[parent].Envelope.HasValue)
                    peaks[idx].Envelope = peaks[parent].Envelope;
                peaks[idx].Intensity = 0.0f;
            }
        }

        public ProcessedSpectrum Process(RawSpectrum spectrum)
        {
            float[] masses, intensities, mobilities;
            byte[] charges;
            if (spectrum.MsLevel == 1 && spectrum.Mobility != null)
            {
                masses = spectrum.Mz.Select(m => m - Mass.PROTON).ToArray();
                SortColumnsByMass(ref masses, spectrum.Intensity, Ones(masses.Length), spectrum.Mobility,
                    out intensities, out charges, out mobilities);
            }
            else
            {
                byte[] unsortedCharges;
                float[] unsortedIntensities;
                if (spectrum.MsLevel == 2)
                {
                    ProcessMs2(Deisotope, spectrum, out masses, out unsortedIntensities, out unsortedCharges);
                }
                else
                {
                    masses = spectrum.Mz.Select(m => (m - Mass.PROTON) * 1.0f).ToArray();
                    unsortedIntensities = (float[])spectrum.Intensity.Clone();
                    unsortedCharges = Ones(masses.Length);
                }

                SortColumnsByMass(ref masses, unsortedIntensities, unsortedCharges, Array.Empty<float>(),
                    out intensities, out charges, out mobilities);
            }

            float totalIonCurrent = 0.0f;
            foreach (float intensity in intensities)
                totalIonCurrent += intensity;

            return new ProcessedSpectrum
            {
                Level = spectrum.MsLevel,
                Id = spectrum.Id,
                FileId = spectrum.FileId,
                ScanStartTime = spectrum.ScanStartTime,
                IonInjectionTime = spectrum.IonInjectionTime,
                Precursors = spectrum.Precursors,
                Masses = masses,
                Intensities = intensities,
                Charges = charges,
                Mobilities = mobilities,
                TotalIonCurrent = totalIonCurrent
            };
        }

        private void ProcessMs2(bool shouldDeisotope, RawSpectrum spectrum, out float[] masses,
            out float[] intensities, out byte[] charges)
        {
            if (spectrum.Representation != Representation.centroid)
                throw new InvalidOperationException(string.Format(QuasarSearchResources.Spectrum_Profile, spectrum.Id));

            // Without a precursor charge, deisotope fragments up to z=3.
            int charge = spectrum.Precursors.FirstOrDefault()?.Charge ?? 3;

            if (shouldDeisotope)
            {
                var peaks = DeisotopePeaks(spectrum.Mz, spectrum.Intensity, charge, 10.0f, MinDeisotopeMz);
                var mz = peaks.Select(p => p.Mz).ToArray();
                var peakIntensities = peaks.Select(p => p.Intensity).ToArray();
                var peakCharges = peaks.Select(p => (byte)(p.Charge ?? 1)).ToArray();
                var indices = new List<int>();
                for (int i = 0; i < peaks.Length; i++)
                {
                    if (!peaks[i].Envelope.HasValue)
                        indices.Add(i);
                }

                RetainTopNByIntensity(indices, mz, peakIntensities, TakeTopN, true);
                masses = new float[indices.Count];
                intensities = new float[indices.Count];
                charges = new byte[indices.Count];
                for (int k = 0; k < indices.Count; k++)
                {
                    int idx = indices[k];
                    byte peakCharge = peakCharges[idx];
                    masses[k] = (mz[idx] - Mass.PROTON) * peakCharge;
                    intensities[k] = peakIntensities[idx];
                    charges[k] = peakCharge;
                }
            }
            else
            {
                var allMasses = spectrum.Mz.Select(m => (m - Mass.PROTON) * 1.0f).ToArray();
                var indices = Enumerable.Range(0, allMasses.Length).ToList();
                RetainTopNByIntensity(indices, allMasses, spectrum.Intensity, TakeTopN, false);
                masses = indices.Select(i => allMasses[i]).ToArray();
                intensities = indices.Select(i => spectrum.Intensity[i]).ToArray();
                charges = Ones(indices.Count);
            }
        }

        /// <summary>
        /// Keeps the <paramref name="n"/> most intense peaks. Ties in intensity keep the lower mass
        /// when <paramref name="preferLowMass"/>, the higher one otherwise, so the kept set does
        /// not depend on the selection algorithm.
        /// </summary>
        private static void RetainTopNByIntensity(List<int> indices, float[] masses, float[] intensities, int n,
            bool preferLowMass)
        {
            if (n == 0)
            {
                indices.Clear();
                return;
            }

            if (indices.Count <= n)
                return;

            // Sage selects with select_nth_unstable on (intensity, mass); a full sort on the same
            // total order keeps the same set. Their order does not matter: peaks are sorted by mass next.
            indices.Sort((a, b) =>
            {
                int cmp = intensities[a].CompareTo(intensities[b]);
                if (cmp != 0)
                    return cmp;
                return preferLowMass ? masses[b].CompareTo(masses[a]) : masses[a].CompareTo(masses[b]);
            });
            indices.RemoveRange(0, indices.Count - n);
        }

        /// <summary>A stable sort of the peak columns by mass.</summary>
        private static void SortColumnsByMass(ref float[] masses, float[] intensities, byte[] charges,
            float[] mobilities, out float[] sortedIntensities, out byte[] sortedCharges, out float[] sortedMobilities)
        {
            if (masses.Length <= 1)
            {
                sortedIntensities = intensities;
                sortedCharges = charges;
                sortedMobilities = mobilities;
                return;
            }

            var columnMasses = masses;
            var order = Enumerable.Range(0, masses.Length).OrderBy(i => columnMasses[i]).ToArray();
            bool hasMobility = mobilities.Length != 0;
            masses = order.Select(i => columnMasses[i]).ToArray();
            sortedIntensities = order.Select(i => intensities[i]).ToArray();
            sortedCharges = order.Select(i => charges[i]).ToArray();
            sortedMobilities = hasMobility ? order.Select(i => mobilities[i]).ToArray() : Array.Empty<float>();
        }

        private static byte[] Ones(int count)
        {
            var ones = new byte[count];
            Array.Fill(ones, (byte)1);
            return ones;
        }
    }
}

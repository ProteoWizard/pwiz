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
using System.Threading.Tasks;
using pwiz.Quasar.Search;

namespace pwiz.Quasar.Candidates
{
    /// <summary>
    /// Keeps only the peaks of a raw scan that persist in time (as Kronik requires of a feature):
    /// a peak stays when, in some <c>span</c> consecutive scans of its isolation window that include
    /// its own scan, at least <c>required</c> scans (its own counted) have a peak within the fragment
    /// tolerance of it (an m/z tolerance at the peak's charge, since the masses are decharged). A fragment of an eluting peptide is seen in the scans around it; noise and
    /// most chance peaks are not, so they stop producing index matches. The kept peaks are then cut
    /// to the most intense <c>maxPeaks</c>.
    /// </summary>
    public static class PersistentPeaks
    {
        /// <summary>
        /// The filtered copies of <paramref name="scans"/> (one isolation window, in time order;
        /// null entries are absent scans and stay null).
        /// </summary>
        public static ProcessedSpectrum[] Filter(IReadOnlyList<ProcessedSpectrum> scans, int required, int span,
            Tolerance tolerance, int maxPeaks, int threads)
        {
            var result = new ProcessedSpectrum[scans.Count];
            Parallel.For(0, scans.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) },
                i => result[i] = FilterOne(scans, i, required, span, tolerance, maxPeaks));
            return result;
        }

        private static ProcessedSpectrum FilterOne(IReadOnlyList<ProcessedSpectrum> scans, int i, int required, int span,
            Tolerance tolerance, int maxPeaks)
        {
            var scan = scans[i];
            if (scan == null)
                return null;
            int first = Math.Max(0, i - span + 1);
            int last = Math.Min(scans.Count - 1, i + span - 1);
            var present = new bool[last - first + 1];
            var kept = new List<int>();
            for (int p = 0; p < scan.Masses.Length; p++)
            {
                var (lo, hi) = PeakBounds(scan, p, tolerance);
                for (int j = first; j <= last; j++)
                    present[j - first] = j == i || Contains(scans[j], lo, hi);
                if (Persists(present, i - first, required, span))
                    kept.Add(p);
            }

            if (kept.Count > maxPeaks)
            {
                kept = kept.OrderByDescending(p => scan.Intensities[p]).Take(maxPeaks).ToList();
                kept.Sort();
            }

            var filtered = scan.Clone();
            filtered.Masses = kept.Select(p => scan.Masses[p]).ToArray();
            filtered.Intensities = kept.Select(p => scan.Intensities[p]).ToArray();
            if (scan.Charges != null && scan.Charges.Length == scan.Masses.Length)
                filtered.Charges = kept.Select(p => scan.Charges[p]).ToArray();
            if (scan.Mobilities != null && scan.Mobilities.Length == scan.Masses.Length)
                filtered.Mobilities = kept.Select(p => scan.Mobilities[p]).ToArray();
            return filtered;
        }

        /// <summary>True when some <paramref name="span"/>-long stretch holding <paramref name="self"/> has <paramref name="required"/> present.</summary>
        public static bool Persists(bool[] present, int self, int required, int span)
        {
            for (int start = Math.Max(0, self - span + 1); start <= self; start++)
            {
                int end = Math.Min(present.Length - 1, start + span - 1);
                int count = 0;
                for (int j = start; j <= end; j++)
                {
                    if (present[j])
                        count++;
                }
                if (count >= required)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// The window of peak <paramref name="p"/>: an m/z tolerance is Th around the peak's m/z,
        /// so around its decharged mass it is the peak's charge times as wide.
        /// </summary>
        private static (float Lo, float Hi) PeakBounds(ProcessedSpectrum scan, int p, Tolerance tolerance)
        {
            float mass = scan.Masses[p];
            if (tolerance.Unit != ToleranceUnit.mz)
                return tolerance.Bounds(mass);
            int charge = scan.Charges != null && p < scan.Charges.Length ? Math.Max(1, (int)scan.Charges[p]) : 1;
            return Tolerance.Da(tolerance.Lo * charge, tolerance.Hi * charge).Bounds(mass);
        }

        private static bool Contains(ProcessedSpectrum scan, float lo, float hi)
        {
            if (scan == null)
                return false;
            var masses = scan.Masses;
            int index = Array.BinarySearch(masses, lo);
            if (index < 0)
                index = ~index;
            return index < masses.Length && masses[index] <= hi;
        }
    }
}

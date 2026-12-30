/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4.8) <noreply .at. anthropic.com>
 *
 * Based on osprey (https://github.com/MacCossLab/osprey)
 *   by Michael J. MacCoss, MacCoss Lab, Department of Genome Sciences, UW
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

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// Stateless library-fragment m/z utilities: top-6 fragment selection
    /// and the top-N spectrum-match prefilter.
    ///
    /// Relocated verbatim out of <c>AbstractScoringTask</c> (which had
    /// accreted these alongside its I/O and orchestration). The arithmetic
    /// is unchanged from the original so cross-impl parity is unaffected.
    /// The fragment-overlap counter that paired with these lives in
    /// <c>Osprey.Scoring.FragmentOverlap</c> instead, because it
    /// depends on <c>ScoringMath</c> (the Core leaf cannot reference Scoring).
    /// </summary>
    public static class FragmentMath
    {
        /// <summary>
        /// Values <see cref="GetTopNFragmentWindows"/> writes at most: a lower and an upper
        /// bound for each of the top 6 fragments.
        /// </summary>
        public const int TOP_N_WINDOW_VALUES = 2 * TOP_N;

        private const int TOP_N = 6;

        /// <summary>
        /// Indices of the <paramref name="count"/> most intense of <paramref name="fragments"/>,
        /// most intense first. Ties on intensity are broken by the fragments themselves - lower
        /// m/z first, then ion type, ordinal and charge - never by their position in the
        /// library, so the choice does not depend on the order a library lists its peaks in.
        /// Libraries print intensities to a few decimals, so ties are common, and a different
        /// pick cascades through XIC extraction -> peak detection -> rankScore -> bestPeak;
        /// breaking them by library order made the identification count swing by about 2%
        /// with nothing but row order. The one ranking every top-N selection uses; the Rust
        /// reference ranks the same way (<c>osprey_core::fragment_typing::top_fragment_indices</c>).
        /// </summary>
        public static int[] TopIndicesByIntensity(IReadOnlyList<LibraryFragment> fragments, int count)
        {
            return Enumerable.Range(0, fragments.Count)
                .OrderByDescending(i => fragments[i].RelativeIntensity)
                .ThenBy(i => fragments[i].Mz)
                .ThenBy(i => fragments[i].Annotation.IonType)
                .ThenBy(i => fragments[i].Annotation.Ordinal)
                .ThenBy(i => fragments[i].Annotation.Charge)
                .Take(count)
                .ToArray();
        }

        /// <summary>
        /// Check if at least 2 of the top 6 library fragments have matching peaks
        /// in the spectrum.
        /// Port of has_topn_fragment_match in osprey-scoring/src/lib.rs:112.
        /// </summary>
        public static bool HasTopNFragmentMatch(
            LibraryEntry entry, double[] spectrumMzs, FragmentToleranceConfig fragTol)
        {
            return HasTopNFragmentMatch(entry, new Spectrum { Mzs = spectrumMzs }, fragTol);
        }

        /// <summary>
        /// <see cref="HasTopNFragmentMatch(LibraryEntry, double[], FragmentToleranceConfig)"/>
        /// for a spectrum, through its m/z bucket index (<see cref="Spectrum.MzLowerBound"/>):
        /// the binary search's lower bound, found in O(1). Computes the entry's windows on every
        /// call; the scan-major passes, which match one entry against many spectra, compute them
        /// once with <see cref="GetTopNFragmentWindows"/> and call the
        /// <see cref="HasTopNFragmentMatch(ReadOnlySpan{double}, Spectrum)"/> overload, the hot
        /// path and the one implementation.
        /// </summary>
        public static bool HasTopNFragmentMatch(
            LibraryEntry entry, Spectrum spectrum, FragmentToleranceConfig fragTol)
        {
            Span<double> windows = stackalloc double[TOP_N_WINDOW_VALUES];
            int nValues = GetTopNFragmentWindows(entry, fragTol, windows);
            return HasTopNFragmentMatch(windows.Slice(0, nValues), spectrum);
        }

        /// <summary>
        /// Write the m/z windows <see cref="HasTopNFragmentMatch(LibraryEntry, Spectrum, FragmentToleranceConfig)"/>
        /// tests for the entry's top-6 fragments into <paramref name="windows"/>, packed
        /// lower0, upper0, lower1, upper1, ..., and return how many values were written (none
        /// when the entry has no fragments, which matches every spectrum). Lets a caller that
        /// matches one entry against many spectra compute them once.
        /// </summary>
        public static int GetTopNFragmentWindows(
            LibraryEntry entry, FragmentToleranceConfig fragTol, Span<double> windows)
        {
            var frags = entry.Fragments;
            if (frags == null || frags.Count == 0)
                return 0;

            // Per-fragment tolerance: in ppm mode, each fragment's Da window
            // depends on its own m/z. Matches Rust has_topn_fragment_match.
            Span<int> top = stackalloc int[TOP_N];
            int nTop = SelectTopByIntensity(frags, top);
            for (int t = 0; t < nTop; t++)
            {
                double mz = frags[top[t]].Mz;
                double tolDa = fragTol.ToleranceDa(mz);
                windows[2 * t] = mz - tolDa;
                windows[2 * t + 1] = mz + tolDa;
            }
            return 2 * nTop;
        }

        /// <summary>
        /// Write the indices of the most intense of <paramref name="fragments"/> into
        /// <paramref name="top"/>, most intense first, and return how many were written: all
        /// of them in library order when they fit, otherwise the ones
        /// <see cref="TopIndicesByIntensity"/> picks, in its order. Allocates nothing, so the
        /// windows are computed where they are needed rather than kept for every library
        /// entry: a table of them held 0.7 GB at 6 million entries.
        /// </summary>
        private static int SelectTopByIntensity(IReadOnlyList<LibraryFragment> fragments, Span<int> top)
        {
            int count = fragments.Count;
            if (count <= top.Length)
            {
                for (int i = 0; i < count; i++)
                    top[i] = i;
                return count;
            }

            int nTop = 0;
            for (int i = 0; i < count; i++)
            {
                // Insert in rank order. A later fragment never precedes an earlier one it
                // ties with on every key, which is the order a stable sort leaves them in.
                int pos = nTop;
                while (pos > 0 && RanksBefore(fragments[i], fragments[top[pos - 1]]))
                    pos--;
                if (pos >= top.Length)
                    continue;
                int last = Math.Min(nTop, top.Length - 1);
                for (int j = last; j > pos; j--)
                    top[j] = top[j - 1];
                top[pos] = i;
                if (nTop < top.Length)
                    nTop++;
            }
            return nTop;
        }

        /// <summary>
        /// Whether <paramref name="a"/> ranks strictly before <paramref name="b"/> in the
        /// order of <see cref="TopIndicesByIntensity"/>.
        /// </summary>
        private static bool RanksBefore(LibraryFragment a, LibraryFragment b)
        {
            int c = b.RelativeIntensity.CompareTo(a.RelativeIntensity);
            if (c == 0)
                c = a.Mz.CompareTo(b.Mz);
            if (c == 0)
                c = Comparer<IonType>.Default.Compare(a.Annotation.IonType, b.Annotation.IonType);
            if (c == 0)
                c = a.Annotation.Ordinal.CompareTo(b.Annotation.Ordinal);
            if (c == 0)
                c = a.Annotation.Charge.CompareTo(b.Annotation.Charge);
            return c < 0;
        }

        /// <summary>
        /// <see cref="HasTopNFragmentMatch(LibraryEntry, Spectrum, FragmentToleranceConfig)"/>
        /// over windows from <see cref="GetTopNFragmentWindows"/>: at least 2 of them (1 when
        /// there is only one) hold a spectrum peak. True for no windows or an empty spectrum.
        /// </summary>
        public static bool HasTopNFragmentMatch(ReadOnlySpan<double> fragmentWindows, Spectrum spectrum)
        {
            var spectrumMzs = spectrum.Mzs;
            if (fragmentWindows.Length == 0 || spectrumMzs == null || spectrumMzs.Length == 0)
                return true;

            int nTop = fragmentWindows.Length / 2;
            int requiredMatches = nTop <= 1 ? 1 : 2;
            int matchCount = 0;
            for (int t = 0; t < nTop; t++)
            {
                int lo = spectrum.MzLowerBound(fragmentWindows[2 * t]);
                if (lo < spectrumMzs.Length && spectrumMzs[lo] <= fragmentWindows[2 * t + 1])
                {
                    matchCount++;
                    if (matchCount >= requiredMatches)
                        return true;
                }
            }
            return false;
        }
    }
}

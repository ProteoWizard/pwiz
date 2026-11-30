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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using pwiz.Osprey.Chromatography;
using pwiz.Osprey.Core;
using pwiz.Osprey.Scoring;

namespace pwiz.Quasar.Rescoring
{
    /// <summary>
    /// The run's typical peak width as Osprey's boundaries measure it: for each calibration
    /// peptide (the pairs passing the calibration's hyperscore competition), the top 6 predicted
    /// fragments' XICs in the raw scans of its window within <see cref="HALF_RANGE"/> minutes of its
    /// apex, Osprey's consensus CWT peak detector on them, and the width (end - start) of the peak
    /// holding the apex (else the one nearest it). The median over the peptides is the width.
    /// </summary>
    public static class PeakWidth
    {
        /// <summary>Minutes either side of the apex extracted.</summary>
        public const double HALF_RANGE = 0.5;

        /// <summary>
        /// The median peak width (minutes) of the calibration pairs <paramref name="chosen"/> (indices
        /// into <paramref name="pairs"/> and <paramref name="targets"/>), measured on at most
        /// <paramref name="maxPeptides"/> of them; NaN when none could be measured.
        /// <paramref name="measured"/> gives how many were.
        /// </summary>
        public static double Median(IReadOnlyList<RescorePair> pairs, IReadOnlyList<LibraryEntry> targets, IReadOnlyList<int> chosen,
            ResidentSpectra spectra, OspreyConfig config, int maxPeptides, int threads, out int measured)
        {
            var byWindow = new Dictionary<int, List<int>>();
            foreach (int i in chosen.Take(maxPeptides))
            {
                var window = spectra.Windows.FirstOrDefault(w => w.Contains(targets[i].PrecursorMz));
                if (window.Width <= 0)
                    continue;
                int key = ResidentSpectra.WindowKey(window);
                if (!byWindow.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    byWindow.Add(key, list);
                }
                list.Add(i);
            }
            var widths = new ConcurrentBag<double>();
            Parallel.ForEach(byWindow, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, window =>
            {
                var scans = spectra.GetCalibratedWindow(window.Key);
                var rts = scans.Select(s => s.RetentionTime).ToArray();
                foreach (int i in window.Value)
                {
                    double width = Measure(targets[i], pairs[i].Bounds[0].Apex, scans, rts, config);
                    if (!double.IsNaN(width))
                        widths.Add(width);
                }
            });
            measured = widths.Count;
            return QuasarPipeline.Median(widths.ToList());
        }

        /// <summary>The width of the consensus CWT peak at <paramref name="apex"/>, or NaN.</summary>
        public static double Measure(LibraryEntry entry, double apex, List<Spectrum> scans, double[] rts, OspreyConfig config)
        {
            int from = LowerBound(rts, apex - HALF_RANGE);
            int to = LowerBound(rts, apex + HALF_RANGE);
            if (to - from < 5)
                return double.NaN;
            var slice = scans.GetRange(from, to - from);
            var times = new double[to - from];
            Array.Copy(rts, from, times, 0, times.Length);
            var xics = TopFragmentExtractor.ExtractTopNFragmentXics(entry, slice, times, TopFragmentExtractor.CAL_TOP_N_FRAGMENTS, config);
            var peaks = CwtPeakDetector.DetectConsensusPeaks(xics, 0.0);
            if (peaks.Count == 0)
                return double.NaN;
            var peak = peaks.FirstOrDefault(p => p.StartRt <= apex && apex <= p.EndRt) ??
                       peaks.OrderBy(p => Math.Abs(p.ApexRt - apex)).First();
            return peak.EndRt - peak.StartRt;
        }

        private static int LowerBound(double[] values, double x)
        {
            int lo = 0, hi = values.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (values[mid] < x)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo;
        }
    }
}

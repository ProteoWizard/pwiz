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

namespace pwiz.Quasar.Core.Traces
{
    /// <summary>The settings of the elution-peak test that makes a unit-resolution trace an anchor.</summary>
    public sealed class ElutionPeakSettings
    {
        public const double DEFAULT_NEIGHBOR_FRACTION = 0.2;

        /// <summary>Kronik's 2 of 3: the apex and at least one of its two neighboring scans.</summary>
        public const int DEFAULT_MIN_NEIGHBORS = 1;
        public const double DEFAULT_PROMINENCE = 3.0;
        public const double DEFAULT_FLOOR_QUANTILE = 0.01;

        public ElutionPeakSettings(double widthScans)
        {
            if (!(widthScans > 0.0) || double.IsInfinity(widthScans))
                throw new ArgumentOutOfRangeException(nameof(widthScans));
            WidthScans = widthScans;
        }

        /// <summary>The run's peak width at half height, in scans of one window.</summary>
        public double WidthScans { get; }

        /// <summary>A scan beside the apex counts when it is at least this fraction of it.</summary>
        public double NeighborFraction { get; set; } = DEFAULT_NEIGHBOR_FRACTION;

        /// <summary>
        /// How many of the apex's two neighboring scans must count: one is Kronik's 2 of 3 consecutive
        /// scans, which keeps a peak of 1.6 scans' width that missed a scan; none would admit a spike.
        /// </summary>
        public int MinNeighbors { get; set; } = DEFAULT_MIN_NEIGHBORS;

        /// <summary>
        /// The apex must be at least this many times the median of the trace's own flanks (plus the
        /// floor): a peak, not a bump on smooth background.
        /// </summary>
        public double Prominence { get; set; } = DEFAULT_PROMINENCE;

        /// <summary>
        /// The quantile of the window's centroid intensities added to the flanks' median, so a trace
        /// whose flanks are empty still needs more than the weakest intensities to rise above them.
        /// </summary>
        public double FloorQuantile { get; set; } = DEFAULT_FLOOR_QUANTILE;
    }

    /// <summary>
    /// Whether a trace changes over time and forms a chromatographic peak (spec, Unit resolution
    /// data). On unit-resolution vendor centroids every m/z bin holds background as well as signal,
    /// so a centroid is signal only when its trace rises and falls: a local maximum with at least
    /// <see cref="ElutionPeakSettings.MinNeighbors"/> neighboring scans present at no less than
    /// <see cref="ElutionPeakSettings.NeighborFraction"/> of it (Kronik's 2 of 3 by default), and
    /// which stands <see cref="ElutionPeakSettings.Prominence"/> times above the median of the
    /// trace's own values 1.5 to 3 peak widths away. Requiring both neighbors, about 90 of a scan's
    /// 941 centroids pass on Stellar HeLa run 21. A template needs such a peak; its members do not.
    /// </summary>
    public static class ElutionPeaks
    {
        /// <summary>
        /// Whether <paramref name="span"/>, a trace's values over consecutive scans (zero where it has
        /// no point, and zero beyond its ends), holds a signal peak.
        /// </summary>
        public static bool HasSignalPeak(double[] span, ElutionPeakSettings settings, double floor)
        {
            int inner = (int)(1.5 * settings.WidthScans);
            int outer = (int)(3.0 * settings.WidthScans);
            for (int a = 0; a < span.Length; a++)
            {
                double apex = span[a];
                double before = ValueAt(span, a - 1);
                double after = ValueAt(span, a + 1);
                if (apex <= 0.0 || before > apex || after > apex)
                    continue;
                int neighbors = (before >= settings.NeighborFraction * apex ? 1 : 0) +
                                (after >= settings.NeighborFraction * apex ? 1 : 0);
                if (neighbors < settings.MinNeighbors)
                    continue;
                if (apex >= settings.Prominence * (FlankMedian(span, a, inner, outer) + floor))
                    return true;
            }

            return false;
        }

        private static double ValueAt(double[] span, int i)
        {
            return i >= 0 && i < span.Length ? span[i] : 0.0;
        }

        /// <summary>The median of the values <paramref name="inner"/> to <paramref name="outer"/> scans either side of <paramref name="apex"/>.</summary>
        private static double FlankMedian(double[] span, int apex, int inner, int outer)
        {
            var flank = new List<double>();
            for (int d = inner; d <= outer; d++)
            {
                flank.Add(ValueAt(span, apex - d));
                flank.Add(ValueAt(span, apex + d));
            }

            if (flank.Count == 0)
                return 0.0;
            flank.Sort();
            return flank[flank.Count / 2];
        }
    }
}

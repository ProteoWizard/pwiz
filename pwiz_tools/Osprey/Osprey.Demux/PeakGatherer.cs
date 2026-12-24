/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

namespace pwiz.Osprey.Demux
{
    /// <summary>
    /// Every window's signal at one output spectrum's time, within the channel tolerance of the m/z of the peaks being
    /// divided (<see cref="ScanningDemuxParams.PeakCentered"/>). One per block, so not shared across threads.
    /// </summary>
    internal sealed class PeakGatherer
    {
        private const int SAMPLES_PER_SIDE = 4; // makima's slopes reach 3 samples either side

        private readonly InterpolatedUnit _unit;
        private readonly ScanningDemuxParams _parameters;
        private readonly double[][][] _mz;     // each row's acquisitions' peaks, by increasing m/z
        private readonly double[][][] _prefix; // the running sums of their values
        private readonly int[][] _near;        // where each acquisition's last lookup started: the next is close by
        private readonly double[] _times = new double[2 * SAMPLES_PER_SIDE];
        private readonly double[] _values = new double[2 * SAMPLES_PER_SIDE];

        public PeakGatherer(InterpolatedUnit unit, ScanningDemuxParams parameters)
        {
            _unit = unit;
            _parameters = parameters;
            int rows = unit.RowTimes.Length;
            _mz = new double[rows][][];
            _prefix = new double[rows][][];
            _near = new int[rows][];
            var counts = new int[rows][];
            for (int r = 0; r < rows; r++)
                counts[r] = new int[unit.RowTimes[r].Length];
            for (int i = 0; i < unit.Mz.Length; i++)
                counts[unit.Row[i]][unit.Acquisition[i]]++;
            for (int r = 0; r < rows; r++)
            {
                _mz[r] = new double[counts[r].Length][];
                _prefix[r] = new double[counts[r].Length][];
                _near[r] = new int[counts[r].Length];
                for (int q = 0; q < counts[r].Length; q++)
                {
                    _mz[r][q] = new double[counts[r][q]];
                    _prefix[r][q] = new double[counts[r][q] + 1];
                    counts[r][q] = 0;
                }
            }
            for (int i = 0; i < unit.Mz.Length; i++)
            {
                int r = unit.Row[i], q = unit.Acquisition[i], n = counts[r][q]++;
                _mz[r][q][n] = unit.Mz[i];
                _prefix[r][q][n + 1] = unit.Ions[i];
            }
            for (int r = 0; r < rows; r++)
            {
                for (int q = 0; q < _mz[r].Length; q++)
                {
                    SortByMz(_mz[r][q], _prefix[r][q]);
                    for (int n = 1; n < _prefix[r][q].Length; n++)
                        _prefix[r][q][n] += _prefix[r][q][n - 1];
                }
            }
        }

        /// <summary>Fills output <paramref name="s"/>'s column of <paramref name="y"/> (rows x outputs).</summary>
        public void Fill(List<int> peaks, int s, RtInterpolation interpolation, double[] y)
        {
            double sum = 0, weighted = 0;
            foreach (int i in peaks)
            {
                sum += _unit.Ions[i];
                weighted += _unit.Ions[i] * _unit.Mz[i];
            }
            double mz = weighted / sum;
            double tolerance = _parameters.ChannelToleranceTh > 0
                ? _parameters.ChannelToleranceTh
                : mz * _parameters.ChannelTolerancePpm * 1e-6;
            double time = _unit.OutputTime[s];
            int outputs = _unit.OutputTime.Length;
            for (int r = 0; r < _unit.RowTimes.Length; r++)
            {
                var times = _unit.RowTimes[r];
                int next = Array.BinarySearch(times, time);
                if (next < 0)
                    next = ~next;
                int first = Math.Max(0, next - SAMPLES_PER_SIDE);
                int count = Math.Min(times.Length, next + SAMPLES_PER_SIDE) - first;
                bool any = false;
                for (int q = 0; q < count; q++)
                {
                    _times[q] = times[first + q];
                    _values[q] = Sum(_mz[r][first + q], _prefix[r][first + q], ref _near[r][first + q],
                        mz - tolerance, mz + tolerance);
                    any |= _values[q] > 0;
                }
                y[r * outputs + s] = any
                    ? Math.Max(0, RtInterpolator.Interpolate(interpolation, _times, _values, count, time))
                    : 0;
            }
        }

        private static double Sum(double[] mz, double[] prefix, ref int near, double low, double high)
        {
            // Channels are solved by increasing m/z, so a walk from the last place beats a search.
            int start = near;
            while (start > 0 && mz[start - 1] >= low)
                start--;
            while (start < mz.Length && mz[start] < low)
                start++;
            near = start;
            int end = start;
            while (end < mz.Length && mz[end] <= high)
                end++;
            return end > start ? prefix[end] - prefix[start] : 0;
        }

        /// <summary>
        /// Sorts m/z and the values, kept one place further on, together. Spectra arrive sorted, so this is usually one pass.
        /// </summary>
        private static void SortByMz(double[] mz, double[] valueAfter)
        {
            for (int n = 1; n < mz.Length; n++)
            {
                double m = mz[n], v = valueAfter[n + 1];
                int j = n - 1;
                for (; j >= 0 && mz[j] > m; j--)
                {
                    mz[j + 1] = mz[j];
                    valueAfter[j + 2] = valueAfter[j + 1];
                }
                mz[j + 1] = m;
                valueAfter[j + 2] = v;
            }
        }
    }
}

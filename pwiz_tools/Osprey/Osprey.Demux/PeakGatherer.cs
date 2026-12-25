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
using System.Linq;

namespace pwiz.Osprey.Demux
{
    /// <summary>
    /// The windows' signals at one output spectrum's time, within the channel tolerance of the m/z of the peaks being
    /// divided (<see cref="ScanningDemuxParams.PeakCentered"/>), each worked out when it is first asked for. One per
    /// block, so not shared across threads.
    /// </summary>
    internal sealed class PeakGatherer
    {
        private const int SAMPLES_PER_SIDE = 3; // as far as makima's slopes reach
        private const int SAMPLES_PER_SIDE_MERGED = 4; // where samples at one time are merged into one

        private readonly InterpolatedUnit _unit;
        private readonly ScanningDemuxParams _parameters;
        private readonly RtInterpolation _interpolation;
        private readonly double[][][] _mz;     // each row's acquisitions' peaks, by increasing m/z
        private readonly double[][][] _prefix; // the running sums of their values
        private readonly int[][] _near;        // where each acquisition's last lookup started: the next is close by
        private readonly bool[] _increasing;   // each row's: no two of its acquisitions at one time
        private readonly int[] _next;          // for each row and output, the row's first acquisition not before the output's
        private readonly double[] _times = new double[2 * SAMPLES_PER_SIDE_MERGED];
        private readonly double[] _values = new double[2 * SAMPLES_PER_SIDE_MERGED];
        private readonly double[] _signal;     // each row's, where _signalOf says it is of the current peaks
        private readonly long[] _signalOf;
        private long _current;
        private double _low, _high;
        private int _output;

        public PeakGatherer(InterpolatedUnit unit, ScanningDemuxParams parameters, RtInterpolation interpolation)
        {
            _unit = unit;
            _parameters = parameters;
            _interpolation = interpolation;
            int rows = unit.RowTimes.Length;
            _signal = new double[rows];
            _signalOf = new long[rows];
            _increasing = unit.RowTimes.Select(IsIncreasing).ToArray();
            int outputs = unit.OutputTime.Length;
            _next = new int[rows * outputs];
            for (int r = 0; r < rows; r++)
            {
                for (int s = 0; s < outputs; s++)
                {
                    int next = Array.BinarySearch(unit.RowTimes[r], unit.OutputTime[s]);
                    _next[r * outputs + s] = next < 0 ? ~next : next;
                }
            }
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

        /// <summary>Turns to the given peaks, all of output <paramref name="s"/>.</summary>
        public void MoveTo(List<int> peaks, int s)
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
            _low = mz - tolerance;
            _high = mz + tolerance;
            _output = s;
            _current++;
        }

        /// <summary>Row <paramref name="r"/>'s signal at the current peaks' m/z and time.</summary>
        public double Signal(int r)
        {
            if (_signalOf[r] != _current)
            {
                _signal[r] = Gather(r);
                _signalOf[r] = _current;
            }
            return _signal[r];
        }

        private double Gather(int r)
        {
            var times = _unit.RowTimes[r];
            double time = _unit.OutputTime[_output];
            int next = _next[r * _unit.OutputTime.Length + _output];
            // Interpolation is exact at a sample, so the peaks' own spectrum needs no others.
            if (_increasing[r] && next < times.Length && times[next] == time)
                return Sum(_mz[r][next], _prefix[r][next], ref _near[r][next], _low, _high);
            int perSide = _increasing[r] ? SAMPLES_PER_SIDE : SAMPLES_PER_SIDE_MERGED;
            int first = Math.Max(0, next - perSide);
            int count = Math.Min(times.Length, next + perSide) - first;
            bool any = false;
            for (int q = 0; q < count; q++)
            {
                _times[q] = times[first + q];
                _values[q] = Sum(_mz[r][first + q], _prefix[r][first + q], ref _near[r][first + q], _low, _high);
                any |= _values[q] > 0;
            }
            return any ? Math.Max(0, RtInterpolator.Interpolate(_interpolation, _times, _values, count, time)) : 0;
        }

        private static bool IsIncreasing(double[] times)
        {
            for (int q = 1; q < times.Length; q++)
            {
                if (!(times[q] > times[q - 1]))
                    return false;
            }
            return true;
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

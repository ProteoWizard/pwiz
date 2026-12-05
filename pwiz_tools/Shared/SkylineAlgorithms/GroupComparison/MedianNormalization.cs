/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using MathNet.Numerics.Statistics;

namespace pwiz.SkylineAlgorithms.GroupComparison
{
    /// <summary>
    /// Skyline's "Equalize Medians" normalization: every run's areas are scaled so that the median
    /// of its log2 areas becomes the median of those medians across runs
    /// (pwiz.Skyline.Model.GroupComparison.NormalizationData). Areas below 1 count as 1.
    /// </summary>
    public class MedianNormalization
    {
        private readonly double?[] _log2Medians;

        /// <param name="areasByRun">For each run, the areas its medians are taken from. A run with
        /// no areas has no median and cannot be normalized.</param>
        public MedianNormalization(IEnumerable<IEnumerable<double>> areasByRun)
        {
            _log2Medians = areasByRun.Select(GetLog2Median).ToArray();
            var medians = _log2Medians.Where(median => median.HasValue).Select(median => median.Value).ToArray();
            if (medians.Length > 0)
            {
                MedianLog2Median = medians.Median();
            }
        }

        /// <summary>
        /// The median of the runs' log2 medians, which every run is normalized to.
        /// </summary>
        public double MedianLog2Median { get; }

        public int RunCount
        {
            get { return _log2Medians.Length; }
        }

        public double? GetLog2Median(int runIndex)
        {
            return _log2Medians[runIndex];
        }

        /// <summary>
        /// The amount subtracted from the log2 areas of a run, or null if the run had no areas.
        /// </summary>
        public double? GetLog2Adjustment(int runIndex)
        {
            return _log2Medians[runIndex] - MedianLog2Median;
        }

        /// <summary>
        /// The normalized area, or null if the run had no areas.
        /// </summary>
        public double? Normalize(int runIndex, double area)
        {
            var adjustment = GetLog2Adjustment(runIndex);
            if (!adjustment.HasValue)
            {
                return null;
            }
            return area / Math.Pow(2.0, adjustment.Value);
        }

        private static double? GetLog2Median(IEnumerable<double> areas)
        {
            var sortedLog2Areas = areas.Select(area => Math.Log(Math.Max(area, 1), 2.0)).ToArray();
            if (sortedLog2Areas.Length == 0)
            {
                return null;
            }
            Array.Sort(sortedLog2Areas);
            return ValueAtPercentileInSortedList(sortedLog2Areas, 0.5);
        }

        private static double ValueAtPercentileInSortedList(IList<double> sortedValues, double percentile)
        {
            double index = percentile * (sortedValues.Count - 1);
            if (index <= 0)
            {
                return sortedValues[0];
            }
            if (index >= sortedValues.Count - 1)
            {
                return sortedValues[sortedValues.Count - 1];
            }
            int lbound = (int)index;
            return sortedValues[lbound] * (1 - index + lbound) + sortedValues[lbound + 1] * (index - lbound);
        }
    }
}

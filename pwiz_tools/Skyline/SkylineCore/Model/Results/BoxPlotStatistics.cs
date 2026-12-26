/*
 * Original author: Eduardo Armendariz <wardough .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2025 University of Washington - Seattle, WA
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

namespace pwiz.Skyline.Model.Results
{
    public class BoxPlotTag
    {
        public BoxPlotTag(double q1, double median, double q3, double min, double max, double[] outliers)
        {
            Q1 = q1;
            Median = median;
            Q3 = q3;
            Min = min;
            Max = max;
            Outliers = outliers;
        }

        public double Q1 { get; private set; }
        public double Median { get; private set; }
        public double Q3 { get; private set; }
        public double Min { get; private set; }
        public double Max { get; private set; }
        public double[] Outliers { get; private set; }
    }

    public static class BoxPlotStatistics
    {
        /// <summary>
        /// Compute box plot statistics from pre-sorted values.
        /// Quartile lookup is O(1), outlier scan is O(n).
        /// </summary>
        public static BoxPlotTag ComputeBoxPlot(double[] sortedValues)
        {
            if (sortedValues == null || sortedValues.Length == 0)
                return null;

            int count = sortedValues.Length;
            double median = GetMedian(sortedValues, 0, count);
            // A single value has empty halves, which have no quartiles, and fences derived
            // from them would exclude the value itself.
            if (count == 1)
                return new BoxPlotTag(median, median, median, median, median, Array.Empty<double>());

            double q1 = GetMedian(sortedValues, 0, count / 2);
            double q3 = GetMedian(sortedValues, (count + 1) / 2, count);
            double iqr = q3 - q1;

            double lowerFence = q1 - 1.5 * iqr;
            double upperFence = q3 + 1.5 * iqr;

            double lowerWhisker = sortedValues.First(x => x >= lowerFence);
            double upperWhisker = sortedValues.Last(x => x <= upperFence);

            var outliers = sortedValues.Where(x => x < lowerWhisker || x > upperWhisker).ToArray();

            return new BoxPlotTag(q1, median, q3, lowerWhisker, upperWhisker, outliers);
        }

        /// <summary>
        /// The box plot of points whose values are all positive, with the quartiles and fences found on their logs, and
        /// the points beyond its whiskers. Null for no points.
        /// </summary>
        public static BoxPlotTag ComputeLogBoxPlot<TPoint>(IEnumerable<TPoint> points, Func<TPoint, double> getValue,
            out List<TPoint> outliers)
        {
            outliers = null;
            var sorted = points.OrderBy(getValue).ToArray();
            var logTag = ComputeBoxPlot(sorted.Select(point => Math.Log10(getValue(point))).ToArray());
            if (logTag == null)
                return null;

            // Find the raw whisker endpoint values directly from the sorted array
            // instead of round-tripping through log10 -> pow10 (which can shift values).
            double lowerWhisker = getValue(sorted.First(point => Math.Log10(getValue(point)) >= logTag.Min));
            double upperWhisker = getValue(sorted.Last(point => Math.Log10(getValue(point)) <= logTag.Max));

            // Outliers are values strictly beyond the raw whisker endpoints
            outliers = sorted.Where(point => getValue(point) < lowerWhisker || getValue(point) > upperWhisker).ToList();
            return new BoxPlotTag(Math.Pow(10, logTag.Q1), Math.Pow(10, logTag.Median), Math.Pow(10, logTag.Q3),
                lowerWhisker, upperWhisker, outliers.Select(getValue).ToArray());
        }

        private static double GetMedian(double[] sorted, int start, int end)
        {
            int n = end - start;
            if (n <= 0)
                return 0;
            if (n % 2 == 0)
                return (sorted[start + n / 2 - 1] + sorted[start + n / 2]) / 2.0;
            return sorted[start + n / 2];
        }
    }
}

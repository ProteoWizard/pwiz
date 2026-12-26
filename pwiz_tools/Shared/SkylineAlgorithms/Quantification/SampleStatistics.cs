/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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

namespace pwiz.SkylineAlgorithms.Quantification
{
    /// <summary>
    /// The sample standard deviation exactly as pwiz.Skyline.Model.Util.Statistics computes it
    /// (the same summation order and the same correction term), so that moving a calculation
    /// here does not change its result in the last digit.
    /// </summary>
    internal static class SampleStatistics
    {
        public static double StdDev(double[] values)
        {
            return Math.Sqrt(Variance(values));
        }

        private static double Variance(double[] values)
        {
            return VarianceTotal(values) / (values.Length - 1);
        }

        private static double VarianceTotal(double[] values)
        {
            double mean = Mean(values);
            double s = 0;
            double sc = 0;
            foreach (double value in values)
            {
                double diff = value - mean;
                s += diff * diff;
                sc += diff;
            }
            return s - sc * sc / values.Length;
        }

        private static double Mean(double[] values)
        {
            double sum = 0;
            foreach (double d in values)
            {
                sum += d;
            }
            return sum / values.Length;
        }
    }
}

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
using System.Collections.Generic;
using System.Linq;
using MathNet.Numerics.Statistics;

namespace pwiz.SkylineAlgorithms.Quantification
{
    /// <summary>
    /// The ways of calculating a limit of detection, as a concentration.
    /// </summary>
    public static class LimitOfDetection
    {
        /// <summary>
        /// The turning point of a bilinear curve, or the lowest standard concentration
        /// for a linear one.
        /// </summary>
        public static double? FromTurningPoint(CalibrationCurve calibrationCurve, IList<WeightedPoint> standards)
        {
            if (calibrationCurve is CalibrationCurve.Bilinear bilinear)
            {
                return bilinear.TurningPoint;
            }

            if (calibrationCurve is CalibrationCurve.Linear)
            {
                return standards.Min(pt => pt.X);
            }

            return null;
        }

        /// <summary>
        /// The concentration where a bilinear curve fitted to the standards reaches the
        /// baseline plus one standard deviation of the baseline points.
        /// </summary>
        public static double? FromTurningPointWithStdErr(IList<WeightedPoint> standards)
        {
            if (standards.Count == 0)
            {
                return double.MaxValue;
            }
            ScoredBilinearCurve fit = ScoredBilinearCurve.FromPoints(standards);
            if (fit == null || double.IsNaN(fit.StdDevBaseline))
            {
                return double.MaxValue;
            }
            var largestConc = standards.Max(pt => pt.X);
            var lodArea = fit.BaselineHeight + fit.StdDevBaseline;
            var smallestNonzeroConc = standards.Where(pt => pt.X > 0).Select(pt => pt.X).Append(largestConc).Min();
            double lodConc;
            if (fit.Slope == 0)
            {
                lodConc = largestConc;
            }
            else
            {
                lodConc = (lodArea - fit.Intercept) / fit.Slope;
            }

            lodConc = Math.Max(smallestNonzeroConc, Math.Min(lodConc, largestConc));
            return lodConc;
        }

        /// <summary>
        /// The concentration whose response is the mean of the blanks plus the given
        /// multiple of their standard deviation.
        /// </summary>
        public static double? FromBlankPlusSdMultiple(CalibrationCurve calibrationCurve, IList<double> blanks,
            double sdMultiple)
        {
            if (!blanks.Any())
            {
                return null;
            }
            double meanPlusSd = blanks.Mean();
            if (sdMultiple != 0)
            {
                meanPlusSd += blanks.StandardDeviation() * sdMultiple;
            }
            if (double.IsNaN(meanPlusSd) || double.IsInfinity(meanPlusSd))
            {
                return null;
            }
            return calibrationCurve.GetXValueForLimitOfDetection(meanPlusSd);
        }
    }
}

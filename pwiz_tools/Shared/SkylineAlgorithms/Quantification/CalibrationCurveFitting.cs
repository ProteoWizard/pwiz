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
using MathNet.Numerics.LinearRegression;

namespace pwiz.SkylineAlgorithms.Quantification
{
    /// <summary>
    /// Fits calibration curves to weighted points. A fit that cannot be made returns
    /// a <see cref="CalibrationCurve.Error"/> rather than throwing.
    /// </summary>
    public static class CalibrationCurveFitting
    {
        public static CalibrationCurve FitLinear(IList<WeightedPoint> points)
        {
            return FitCatchingErrors(LinearFit, points);
        }

        public static CalibrationCurve FitLinearThroughZero(IList<WeightedPoint> points)
        {
            return FitCatchingErrors(LinearFitThroughZero, points);
        }

        public static CalibrationCurve FitQuadratic(IList<WeightedPoint> points)
        {
            return FitCatchingErrors(QuadraticFit, points);
        }

        public static CalibrationCurve FitLinearInLogSpace(IList<WeightedPoint> points)
        {
            return FitCatchingErrors(LinearInLogSpaceFit, points);
        }

        /// <summary>
        /// Returns null when no candidate curve could be made.
        /// </summary>
        public static CalibrationCurve FitBilinear(IList<WeightedPoint> points)
        {
            return FitCatchingErrors(BilinearFit, points);
        }

        private static CalibrationCurve FitCatchingErrors(Func<IList<WeightedPoint>, CalibrationCurve> fit,
            IList<WeightedPoint> points)
        {
            try
            {
                return fit(points);
            }
            catch (Exception e)
            {
                return new CalibrationCurve.Error(e.Message);
            }
        }

        private static CalibrationCurve LinearFit(IList<WeightedPoint> points)
        {
            double[] values = WeightedRegression.Weighted(points.Select(p => new Tuple<double[], double>(new[] {p.X}, p.Y)),
                points.Select(p => p.Weight).ToArray(), true);
            return new CalibrationCurve.Linear(values[1], values[0]);
        }

        private static CalibrationCurve LinearFitThroughZero(IList<WeightedPoint> points)
        {
            // ReSharper disable RedundantArgumentDefaultValue
            var values = WeightedRegression.Weighted(points.Select(p => new Tuple<double[], double>(new[] { p.X }, p.Y)),
                points.Select(p => p.Weight).ToArray(), false);
            // ReSharper restore RedundantArgumentDefaultValue
            return new CalibrationCurve.Linear(values[0], null);
        }

        private static CalibrationCurve QuadraticFit(IList<WeightedPoint> points)
        {
            double[] result = MathNet.Numerics.Fit.PolynomialWeighted(
                points.Select(p => p.X).ToArray(),
                points.Select(p => p.Y).ToArray(),
                points.Select(p => p.Weight).ToArray(),
                2
            );
            return new CalibrationCurve.Quadratic(result[0], result[1], result[2]);
        }

        private static CalibrationCurve LinearInLogSpaceFit(IList<WeightedPoint> points)
        {
            if (points.Any(pt => pt.Y <= 0 || pt.X <= 0))
            {
                return new CalibrationCurve.Error(CalibrationCurve.ErrorCode.non_positive_point_in_log_space);
            }
            var logPoints = points.Select(CalibrationCurve.LinearInLogSpace.LogOfPoint).ToList();
            var calibrationCurve = (CalibrationCurve.Linear) LinearFit(logPoints);
            return new CalibrationCurve.LinearInLogSpace(calibrationCurve);
        }

        private static CalibrationCurve BilinearFit(IList<WeightedPoint> points)
        {
            var concentrations = points.Select(pt => pt.X).Distinct().OrderBy(x=>x).ToList();
            ScoredBilinearCurve bestCurve = null;
            if (FitLinear(points) is CalibrationCurve.Linear linearCurve)
            {
                bestCurve = ScoredBilinearCurve.FromCalibrationCurve(linearCurve, points);
            }
            foreach (var xOffset in concentrations)
            {
                var candidateCurveFit = ScoredBilinearCurve.WithOffset(xOffset, points);
                if (candidateCurveFit == null)
                {
                    continue;
                }
                if (bestCurve == null || candidateCurveFit.Error < bestCurve.Error)
                {
                    bestCurve = candidateCurveFit;
                }
            }

            return bestCurve?.CalibrationCurve;
        }
    }
}

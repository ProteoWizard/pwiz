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
using System.Runtime.InteropServices;
using pwiz.SkylineAlgorithms.Quantification;

namespace pwiz.SkylineAlgorithmsNative
{
    /// <summary>
    /// A <see cref="CalibrationCurve"/> as the plain struct skyline_calibration_curve in
    /// skyline_algorithms.h. A parameter the curve does not have is NaN.
    /// The field order and the kind and error numbers are the C interface, so they never change.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeCalibrationCurve
    {
        public const int KIND_LINEAR = 1;
        public const int KIND_QUADRATIC = 2;
        public const int KIND_LINEAR_IN_LOG_SPACE = 3;
        public const int KIND_BILINEAR = 4;
        public const int KIND_SIMPLE = 5;
        public const int KIND_ERROR = 6;

        public const int ERROR_MESSAGE = 0;
        public const int ERROR_NON_POSITIVE_POINT_IN_LOG_SPACE = 1;

        public int Kind;
        public int ErrorCode;
        public double Slope;
        public double Intercept;
        public double QuadraticCoefficient;
        public double TurningPoint;
        public double RSquared;

        public static NativeCalibrationCurve FromCurve(CalibrationCurve curve, IList<WeightedPoint> points)
        {
            var result = new NativeCalibrationCurve
            {
                Slope = double.NaN,
                Intercept = double.NaN,
                QuadraticCoefficient = double.NaN,
                TurningPoint = double.NaN,
                RSquared = double.NaN
            };
            switch (curve)
            {
                case CalibrationCurve.Linear linear:
                    result.Kind = KIND_LINEAR;
                    result.Slope = linear.Slope;
                    result.Intercept = linear.Intercept ?? double.NaN;
                    break;
                case CalibrationCurve.Quadratic quadratic:
                    result.Kind = KIND_QUADRATIC;
                    result.Slope = quadratic.Slope;
                    result.Intercept = quadratic.Intercept;
                    result.QuadraticCoefficient = quadratic.QuadraticCoefficient;
                    break;
                case CalibrationCurve.LinearInLogSpace linearInLogSpace:
                    result.Kind = KIND_LINEAR_IN_LOG_SPACE;
                    result.Slope = linearInLogSpace.Slope;
                    result.Intercept = linearInLogSpace.Intercept;
                    break;
                case CalibrationCurve.Bilinear bilinear:
                    result.Kind = KIND_BILINEAR;
                    result.Slope = bilinear.Slope;
                    result.Intercept = bilinear.Intercept;
                    result.TurningPoint = bilinear.TurningPoint;
                    break;
                case CalibrationCurve.Simple simple:
                    result.Kind = KIND_SIMPLE;
                    result.Slope = simple.Slope;
                    break;
                case CalibrationCurve.Error error:
                    result.Kind = KIND_ERROR;
                    result.ErrorCode = ToNativeErrorCode(error.Code);
                    return result;
                default:
                    throw new ArgumentException(@"Unknown calibration curve type " + curve.GetType());
            }
            if (points.Count > 0)
            {
                result.RSquared = curve.CalculateRSquared(points) ?? double.NaN;
            }
            return result;
        }

        /// <summary>
        /// The curve this struct describes, or null if it is an error or not a curve at all.
        /// </summary>
        public CalibrationCurve ToCurve()
        {
            switch (Kind)
            {
                case KIND_LINEAR:
                    return new CalibrationCurve.Linear(Slope, double.IsNaN(Intercept) ? null : Intercept);
                case KIND_QUADRATIC:
                    return new CalibrationCurve.Quadratic(Intercept, Slope, QuadraticCoefficient);
                case KIND_LINEAR_IN_LOG_SPACE:
                    return new CalibrationCurve.LinearInLogSpace(new CalibrationCurve.Linear(Slope, Intercept));
                case KIND_BILINEAR:
                    return new CalibrationCurve.Bilinear(new CalibrationCurve.Linear(Slope, Intercept), TurningPoint);
                case KIND_SIMPLE:
                    return new CalibrationCurve.Simple(Slope);
                default:
                    return null;
            }
        }

        private static int ToNativeErrorCode(CalibrationCurve.ErrorCode code)
        {
            switch (code)
            {
                case CalibrationCurve.ErrorCode.non_positive_point_in_log_space:
                    return ERROR_NON_POSITIVE_POINT_IN_LOG_SPACE;
                default:
                    return ERROR_MESSAGE;
            }
        }
    }
}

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
    /// The C entry points for calibration curves and limits of detection, documented in
    /// skyline_algorithms.h. An exception must never leave an UnmanagedCallersOnly method (it
    /// ends the caller's process), so each one catches everything and returns a status.
    /// </summary>
    public static unsafe class CalibrationExports
    {
        /// <summary>
        /// Raised whenever a change to skyline_algorithms.h would break an existing caller.
        /// </summary>
        public const int ABI_VERSION = 1;

        /// <summary>
        /// The fits by the names Skyline writes in documents (RegressionFit.Name).
        /// </summary>
        public static readonly IReadOnlyDictionary<string, Func<IList<WeightedPoint>, CalibrationCurve>> FITS =
            new Dictionary<string, Func<IList<WeightedPoint>, CalibrationCurve>>
            {
                { @"none", points => CalibrationCurve.NO_EXTERNAL_STANDARDS },
                { @"linear", CalibrationCurveFitting.FitLinear },
                { @"linear_through_zero", CalibrationCurveFitting.FitLinearThroughZero },
                { @"quadratic", CalibrationCurveFitting.FitQuadratic },
                { @"bilinear", CalibrationCurveFitting.FitBilinear },
                { @"linear_in_log_space", CalibrationCurveFitting.FitLinearInLogSpace },
            };

        static CalibrationExports()
        {
            // The same arithmetic as Skyline, which ships no native MKL; this also keeps MathNet
            // from probing for native providers, which cannot work under Native AOT
            MathNet.Numerics.Control.UseManaged();
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_algorithms_abi_version")]
        public static int AbiVersion()
        {
            return ABI_VERSION;
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_get_last_error_message")]
        public static int GetLastErrorMessage(byte* buffer, int bufferSize)
        {
            try
            {
                return LastError.CopyTo(buffer, bufferSize);
            }
            catch (Exception)
            {
                return 0;
            }
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_fit_calibration_curve")]
        public static int FitCalibrationCurve(byte* fitName, double* x, double* y, double* weights, int count,
            NativeCalibrationCurve* curve)
        {
            return Run(() =>
            {
                if (curve == null)
                {
                    return InvalidArgument(@"curve is NULL");
                }
                string name = Marshal.PtrToStringUTF8((IntPtr) fitName);
                if (name == null || !FITS.TryGetValue(name, out var fit))
                {
                    return InvalidArgument(@"Unknown fit name: " + name);
                }
                if (!TryGetPoints(x, y, weights, count, out var points, out int status))
                {
                    return status;
                }
                var calibrationCurve = fit(points);
                if (calibrationCurve == null)
                {
                    *curve = default;
                    return NativeStatus.NO_VALUE;
                }
                *curve = NativeCalibrationCurve.FromCurve(calibrationCurve, points);
                if (calibrationCurve is CalibrationCurve.Error error)
                {
                    return LastError.Set(NativeStatus.FIT_FAILED, error.Message);
                }
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_calibration_curve_get_y")]
        public static int GetY(NativeCalibrationCurve* curve, double x, double* y)
        {
            return Run(() =>
            {
                if (!TryGetCurve(curve, out var calibrationCurve, out int status))
                {
                    return status;
                }
                if (y == null)
                {
                    return InvalidArgument(@"y is NULL");
                }
                *y = calibrationCurve.GetY(x);
                return NativeStatus.OK;
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_calibration_curve_get_x")]
        public static int GetX(NativeCalibrationCurve* curve, double y, double* x)
        {
            return Run(() =>
            {
                if (!TryGetCurve(curve, out var calibrationCurve, out int status))
                {
                    return status;
                }
                if (x == null)
                {
                    return InvalidArgument(@"x is NULL");
                }
                return SetResult(calibrationCurve.GetX(y), x);
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_lod_turning_point")]
        public static int LodTurningPoint(NativeCalibrationCurve* curve, double* standardX, int count, double* lod)
        {
            return Run(() =>
            {
                if (!TryGetCurve(curve, out var calibrationCurve, out int status) ||
                    !TryGetPoints(standardX, standardX, null, count, out var standards, out status))
                {
                    return status;
                }
                if (lod == null)
                {
                    return InvalidArgument(@"lod is NULL");
                }
                return SetResult(LimitOfDetection.FromTurningPoint(calibrationCurve, standards), lod);
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_lod_turning_point_std_err")]
        public static int LodTurningPointStdErr(double* x, double* y, double* weights, int count, double* lod)
        {
            return Run(() =>
            {
                if (!TryGetPoints(x, y, weights, count, out var standards, out int status))
                {
                    return status;
                }
                if (lod == null)
                {
                    return InvalidArgument(@"lod is NULL");
                }
                return SetResult(LimitOfDetection.FromTurningPointWithStdErr(standards), lod);
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "skyline_lod_blank_plus_sd_multiple")]
        public static int LodBlankPlusSdMultiple(NativeCalibrationCurve* curve, double* blanks, int count,
            double sdMultiple, double* lod)
        {
            return Run(() =>
            {
                if (!TryGetCurve(curve, out var calibrationCurve, out int status))
                {
                    return status;
                }
                if (count < 0 || (count > 0 && blanks == null) || lod == null)
                {
                    return InvalidArgument(@"blanks or lod is NULL, or count is negative");
                }
                var blankValues = new ReadOnlySpan<double>(blanks, count).ToArray();
                return SetResult(LimitOfDetection.FromBlankPlusSdMultiple(calibrationCurve, blankValues, sdMultiple),
                    lod);
            });
        }

        private static int Run(Func<int> body)
        {
            LastError.Clear();
            try
            {
                return body();
            }
            catch (Exception e)
            {
                return LastError.Set(NativeStatus.UNEXPECTED_ERROR, e.ToString());
            }
        }

        private static int InvalidArgument(string message)
        {
            return LastError.Set(NativeStatus.INVALID_ARGUMENT, message);
        }

        private static int SetResult(double? value, double* result)
        {
            *result = value ?? double.NaN;
            return value.HasValue ? NativeStatus.OK : NativeStatus.NO_VALUE;
        }

        private static bool TryGetCurve(NativeCalibrationCurve* curve, out CalibrationCurve calibrationCurve,
            out int status)
        {
            calibrationCurve = curve == null ? null : curve->ToCurve();
            if (calibrationCurve == null)
            {
                status = InvalidArgument(@"curve is NULL, or is not a fitted curve");
                return false;
            }
            status = NativeStatus.OK;
            return true;
        }

        /// <summary>
        /// Reads count points; weights may be NULL, which weights every point 1.
        /// </summary>
        private static bool TryGetPoints(double* x, double* y, double* weights, int count,
            out IList<WeightedPoint> points, out int status)
        {
            points = null;
            if (count < 0 || (count > 0 && (x == null || y == null)))
            {
                status = InvalidArgument(@"x or y is NULL, or count is negative");
                return false;
            }
            var list = new WeightedPoint[count];
            for (int i = 0; i < count; i++)
            {
                list[i] = new WeightedPoint(x[i], y[i], weights == null ? 1 : weights[i]);
            }
            points = list;
            status = NativeStatus.OK;
            return true;
        }
    }
}

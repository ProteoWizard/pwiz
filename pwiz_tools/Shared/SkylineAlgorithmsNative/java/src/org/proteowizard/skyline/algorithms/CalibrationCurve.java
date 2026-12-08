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
package org.proteowizard.skyline.algorithms;

import com.sun.jna.ptr.DoubleByReference;
import com.sun.jna.ptr.PointerByReference;

import static org.proteowizard.skyline.algorithms.SkylineAlgorithms.check;
import static org.proteowizard.skyline.algorithms.SkylineAlgorithms.library;

/**
 * A calibration curve as Skyline fits it ({@link RegressionFit#fit}), or as a document stored it. A value the
 * kind of curve does not have is NaN.
 * @param intercept NaN for a curve through zero
 * @param turningPoint the concentration below which a bilinear curve is flat
 * @param rSquared of the points the curve was fitted to
 */
public record CalibrationCurve(Kind kind, double slope, double intercept, double quadraticCoefficient,
                               double turningPoint, double rSquared)
{
    /** skyline_curve_kind */
    public enum Kind
    {
        /** y = slope*x + intercept */
        LINEAR,
        /** y = quadraticCoefficient*x^2 + slope*x + intercept */
        QUADRATIC,
        /** log(y) = slope*log(x) + intercept */
        LINEAR_IN_LOG_SPACE,
        /** linear above turningPoint, flat below it */
        BILINEAR,
        /** y = slope*x, the curve for no external standards */
        SIMPLE
    }

    // skyline_curve_kind values, NONE (0) aside
    private static final Kind[] KINDS = {null, Kind.LINEAR, Kind.QUADRATIC, Kind.LINEAR_IN_LOG_SPACE, Kind.BILINEAR, Kind.SIMPLE};

    static CalibrationCurve fromStruct(CalibrationNative.CurveStruct curve)
    {
        return new CalibrationCurve(KINDS[curve.kind], curve.slope, curve.intercept, curve.quadratic_coefficient,
                curve.turning_point, curve.r_squared);
    }

    private CalibrationNative.CurveStruct toStruct()
    {
        CalibrationNative.CurveStruct curve = new CalibrationNative.CurveStruct();
        curve.kind = java.util.Arrays.asList(KINDS).indexOf(kind);
        curve.slope = slope;
        curve.intercept = intercept;
        curve.quadratic_coefficient = quadraticCoefficient;
        curve.turning_point = turningPoint;
        curve.r_squared = rSquared;
        return curve;
    }

    /** skyline_calibration_curve_get_y: the response for a concentration */
    public double getY(double x) throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        DoubleByReference y = new DoubleByReference();
        PointerByReference error = new PointerByReference();
        check(library().skyline_calibration_curve_get_y(toStruct(), x, y, error), error);
        return y.getValue();
    }

    /** skyline_calibration_curve_get_x: the concentration for a response, or null where the curve has none */
    public Double getX(double y) throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        DoubleByReference x = new DoubleByReference();
        PointerByReference error = new PointerByReference();
        int status = check(library().skyline_calibration_curve_get_x(toStruct(), y, x, error), error);
        return status == SkylineAlgorithms.STATUS_NO_VALUE ? null : x.getValue();
    }

    /**
     * skyline_lod_turning_point, the limit of detection "turning_point": the turning point of a bilinear curve,
     * or the lowest standard concentration of a linear one; null for other curves.
     */
    public Double getLodTurningPoint(double[] standardX) throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        DoubleByReference lod = new DoubleByReference();
        PointerByReference error = new PointerByReference();
        int status = check(library().skyline_lod_turning_point(toStruct(), standardX, standardX.length, lod, error), error);
        return status == SkylineAlgorithms.STATUS_NO_VALUE ? null : lod.getValue();
    }

    /**
     * skyline_lod_blank_plus_sd_multiple, the limits of detection "blank_plus_2_sd" and "blank_plus_3_sd": the
     * concentration whose response is the mean of the blanks' plus sdMultiple standard deviations; null when there
     * are no blanks.
     */
    public Double getLodBlankPlusSdMultiple(double[] blanks, double sdMultiple) throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        DoubleByReference lod = new DoubleByReference();
        PointerByReference error = new PointerByReference();
        int status = check(library().skyline_lod_blank_plus_sd_multiple(toStruct(), blanks, blanks.length, sdMultiple, lod,
                error), error);
        return status == SkylineAlgorithms.STATUS_NO_VALUE ? null : lod.getValue();
    }

    /**
     * skyline_lod_turning_point_std_err, the limit of detection "turning_point_stderr": where a bilinear curve fitted
     * to the standards reaches the baseline plus one standard deviation of the baseline points.
     * {@link Double#MAX_VALUE} when it cannot be calculated, as in Skyline.
     * @param weights null for every point weighing 1
     */
    public static double getLodTurningPointStdErr(double[] x, double[] y, double[] weights)
            throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        DoubleByReference lod = new DoubleByReference();
        PointerByReference error = new PointerByReference();
        check(library().skyline_lod_turning_point_std_err(x, y, weights, x.length, lod, error), error);
        return lod.getValue();
    }
}

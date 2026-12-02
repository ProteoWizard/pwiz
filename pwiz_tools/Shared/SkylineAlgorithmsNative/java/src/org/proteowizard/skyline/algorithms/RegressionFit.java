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

import com.sun.jna.ptr.PointerByReference;

import static org.proteowizard.skyline.algorithms.SkylineAlgorithms.check;
import static org.proteowizard.skyline.algorithms.SkylineAlgorithms.library;

/**
 * The kinds of calibration curve Skyline fits, named as Skyline writes them in documents.
 */
public enum RegressionFit
{
    /** No external standards: the response is the concentration */
    NONE("none"),
    LINEAR("linear"),
    LINEAR_THROUGH_ZERO("linear_through_zero"),
    QUADRATIC("quadratic"),
    BILINEAR("bilinear"),
    LINEAR_IN_LOG_SPACE("linear_in_log_space");

    private final String _name;

    RegressionFit(String name)
    {
        _name = name;
    }

    /** The name in Skyline documents */
    public String getName()
    {
        return _name;
    }

    /** The fit with a name from a Skyline document; null for a name this library does not know */
    public static RegressionFit fromName(String name)
    {
        for (RegressionFit fit : values())
        {
            if (fit._name.equals(name))
            {
                return fit;
            }
        }
        return null;
    }

    /**
     * skyline_fit_calibration_curve: fits a curve to standards, as Skyline does.
     * @param weights each point's weight (see {@link RegressionWeighting#getWeight}); null for every point weighing 1
     * @return null when no curve can be made, such as from no points
     * @throws SkylineAlgorithms.SkylineAlgorithmsException with {@link SkylineAlgorithms#STATUS_FIT_FAILED} when the
     * fit fails; its message says why
     */
    public CalibrationCurve fit(double[] x, double[] y, double[] weights) throws SkylineAlgorithms.SkylineAlgorithmsException
    {
        if (x.length != y.length || (weights != null && weights.length != x.length))
        {
            throw new IllegalArgumentException("x, y and weights must have the same length");
        }
        CalibrationNative.CurveStruct curve = new CalibrationNative.CurveStruct();
        PointerByReference error = new PointerByReference();
        int status = check(library().skyline_fit_calibration_curve(_name, x, y, weights, x.length, curve, error), error);
        return status == SkylineAlgorithms.STATUS_NO_VALUE ? null : CalibrationCurve.fromStruct(curve);
    }
}

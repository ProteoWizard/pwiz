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

import com.sun.jna.Structure;

/**
 * The C structures of skyline_algorithms.h for calibration curves, which only this package sees: callers use
 * {@link CalibrationCurve}.
 */
final class CalibrationNative
{
    private CalibrationNative()
    {
    }

    /** skyline_calibration_curve */
    @Structure.FieldOrder({"kind", "slope", "intercept", "quadratic_coefficient", "turning_point", "r_squared"})
    public static class CurveStruct extends Structure
    {
        public int kind;
        public double slope;
        public double intercept;
        public double quadratic_coefficient;
        public double turning_point;
        public double r_squared;
    }
}

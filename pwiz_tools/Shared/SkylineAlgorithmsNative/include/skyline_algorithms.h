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

/*
 * skyline_algorithms.h - the C interface to Skyline's algorithms (SkylineAlgorithmsNative).
 *
 * The same code Skyline runs, published with .NET Native AOT, so results match Skyline's
 * to the last digit. No .NET installation is needed to call it.
 *
 * Conventions:
 *   - Every function except skyline_algorithms_abi_version and skyline_get_last_error_message
 *     returns a skyline_status. On a status other than SKYLINE_OK,
 *     skyline_get_last_error_message may say more.
 *   - Arrays are a pointer plus a count; the caller owns all memory.
 *   - Strings are NUL-terminated UTF-8.
 *   - A value that does not exist (a curve parameter the curve does not have, a missing
 *     result) is NaN.
 *   - Functions are safe to call from several threads at once; the last error is per thread.
 */
#ifndef SKYLINE_ALGORITHMS_H
#define SKYLINE_ALGORITHMS_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Raised whenever a change here would break an existing caller. */
#define SKYLINE_ALGORITHMS_ABI_VERSION 1

typedef enum skyline_status {
    SKYLINE_OK = 0,
    SKYLINE_NO_VALUE = 1,          /* ran, but there is no answer (no curve, no limit) */
    SKYLINE_FIT_FAILED = 2,        /* the curve's kind is SKYLINE_CURVE_ERROR */
    SKYLINE_INVALID_ARGUMENT = -1,
    SKYLINE_UNEXPECTED_ERROR = -2
} skyline_status;

typedef enum skyline_curve_kind {
    SKYLINE_CURVE_NONE = 0,                /* no curve could be fitted */
    SKYLINE_CURVE_LINEAR = 1,              /* y = slope*x + intercept; intercept NaN when through zero */
    SKYLINE_CURVE_QUADRATIC = 2,           /* y = quadratic_coefficient*x^2 + slope*x + intercept */
    SKYLINE_CURVE_LINEAR_IN_LOG_SPACE = 3, /* log(y) = slope*log(x) + intercept */
    SKYLINE_CURVE_BILINEAR = 4,            /* linear above turning_point, flat below it */
    SKYLINE_CURVE_SIMPLE = 5,              /* y = slope*x (the "none" fit: slope 1) */
    SKYLINE_CURVE_ERROR = 6                /* the fit failed; see error_code */
} skyline_curve_kind;

typedef enum skyline_curve_error {
    SKYLINE_CURVE_ERROR_MESSAGE = 0,       /* described only by skyline_get_last_error_message */
    SKYLINE_CURVE_ERROR_NON_POSITIVE_POINT_IN_LOG_SPACE = 1
} skyline_curve_error;

typedef struct skyline_calibration_curve {
    int32_t kind;                  /* skyline_curve_kind */
    int32_t error_code;            /* skyline_curve_error, when kind is SKYLINE_CURVE_ERROR */
    double slope;
    double intercept;
    double quadratic_coefficient;
    double turning_point;
    double r_squared;              /* of the points it was fitted to */
} skyline_calibration_curve;

/* Returns SKYLINE_ALGORITHMS_ABI_VERSION of the library, to compare with this header's. */
int32_t skyline_algorithms_abi_version(void);

/*
 * Copies this thread's last error message into buffer when buffer_size is large enough.
 * Returns the bytes the message needs including the NUL; call with NULL, 0 to get the size.
 */
int32_t skyline_get_last_error_message(char* buffer, int32_t buffer_size);

/*
 * Fits a calibration curve. fit_name is the name Skyline writes in documents:
 * "none", "linear", "linear_through_zero", "quadratic", "bilinear", "linear_in_log_space".
 * weights may be NULL (every point weighs 1); Skyline's weightings are
 * "none" = 1, "1/x" = 1/x, "1/(x*x)" = 1/(x*x).
 * Returns SKYLINE_FIT_FAILED with curve->kind SKYLINE_CURVE_ERROR when the fit fails, and
 * SKYLINE_NO_VALUE with curve->kind SKYLINE_CURVE_NONE when no curve could be made.
 */
int32_t skyline_fit_calibration_curve(const char* fit_name, const double* x, const double* y,
                                      const double* weights, int32_t count,
                                      skyline_calibration_curve* curve);

/* The response for a concentration. */
int32_t skyline_calibration_curve_get_y(const skyline_calibration_curve* curve, double x, double* y);

/* The concentration for a response; SKYLINE_NO_VALUE where the curve has none. */
int32_t skyline_calibration_curve_get_x(const skyline_calibration_curve* curve, double y, double* x);

/*
 * Limit of detection "turning_point": the turning point of a bilinear curve, or the lowest
 * standard concentration for a linear one; SKYLINE_NO_VALUE for other curves.
 */
int32_t skyline_lod_turning_point(const skyline_calibration_curve* curve,
                                  const double* standard_x, int32_t count, double* lod);

/*
 * Limit of detection "turning_point_stderr": where a bilinear curve fitted to the standards
 * reaches the baseline plus one standard deviation of the baseline points. DBL_MAX when it
 * cannot be calculated, as in Skyline.
 */
int32_t skyline_lod_turning_point_std_err(const double* x, const double* y, const double* weights,
                                          int32_t count, double* lod);

/*
 * Limits of detection "blank_plus_2_sd" and "blank_plus_3_sd" (sd_multiple 2 or 3): the
 * concentration whose response is the mean of the blank responses plus sd_multiple standard
 * deviations. SKYLINE_NO_VALUE when there are no blanks.
 */
int32_t skyline_lod_blank_plus_sd_multiple(const skyline_calibration_curve* curve,
                                           const double* blanks, int32_t count,
                                           double sd_multiple, double* lod);

#ifdef __cplusplus
}
#endif

#endif /* SKYLINE_ALGORITHMS_H */

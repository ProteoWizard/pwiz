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
 *   - Every function except skyline_algorithms_abi_version and skyline_error_free returns a
 *     skyline_status. SKYLINE_OK and SKYLINE_NO_VALUE are success; a negative status, or
 *     SKYLINE_FIT_FAILED, is a failure.
 *   - The last parameter, skyline_error** error, says what failed. On a failure, when error is
 *     not NULL, *error is set to a skyline_error the caller owns and releases with
 *     skyline_error_free. On success *error is set to NULL, so there is nothing to release.
 *     Pass NULL to get only the status. Nothing about a failure is kept in the library, so the
 *     error stays valid whatever thread the caller is on next.
 *   - Arrays are a pointer plus a count; apart from a skyline_error, the caller owns all memory.
 *   - Strings are NUL-terminated UTF-8.
 *   - A value that does not exist (a curve parameter the curve does not have, a missing
 *     result) is NaN.
 *   - Functions are safe to call from several threads at once, except that one skyline_skyd
 *     or skyline_chromatograms handle must be used by one thread at a time.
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
    SKYLINE_FIT_FAILED = 2,        /* the fit failed; the error's code may say why */
    SKYLINE_INVALID_ARGUMENT = -1,
    SKYLINE_UNEXPECTED_ERROR = -2,
    SKYLINE_IO_ERROR = -3,         /* a read callback failed */
    SKYLINE_INVALID_DATA = -4      /* the data is not what its format says it should be */
} skyline_status;

typedef enum skyline_curve_kind {
    SKYLINE_CURVE_NONE = 0,                /* no curve could be fitted */
    SKYLINE_CURVE_LINEAR = 1,              /* y = slope*x + intercept; intercept NaN when through zero */
    SKYLINE_CURVE_QUADRATIC = 2,           /* y = quadratic_coefficient*x^2 + slope*x + intercept */
    SKYLINE_CURVE_LINEAR_IN_LOG_SPACE = 3, /* log(y) = slope*log(x) + intercept */
    SKYLINE_CURVE_BILINEAR = 4,            /* linear above turning_point, flat below it */
    SKYLINE_CURVE_SIMPLE = 5               /* y = slope*x (the "none" fit: slope 1) */
} skyline_curve_kind;

/* What went wrong, for a caller that acts on it rather than showing the message. */
typedef enum skyline_error_code {
    SKYLINE_ERROR_NONE = 0,                /* described only by the message */
    SKYLINE_ERROR_NON_POSITIVE_POINT_IN_LOG_SPACE = 1
} skyline_error_code;

typedef struct skyline_error {
    int32_t status;                /* skyline_status: the value the failing call returned */
    int32_t code;                  /* skyline_error_code */
    const char* message;           /* UTF-8, in English; owned by the error */
} skyline_error;

typedef struct skyline_calibration_curve {
    int32_t kind;                  /* skyline_curve_kind */
    double slope;
    double intercept;
    double quadratic_coefficient;
    double turning_point;
    double r_squared;              /* of the points it was fitted to */
} skyline_calibration_curve;

/* Returns SKYLINE_ALGORITHMS_ABI_VERSION of the library, to compare with this header's. */
int32_t skyline_algorithms_abi_version(void);

/* Releases an error a function returned. NULL is allowed. */
void skyline_error_free(skyline_error* error);

/*
 * Fits a calibration curve. fit_name is the name Skyline writes in documents:
 * "none", "linear", "linear_through_zero", "quadratic", "bilinear", "linear_in_log_space".
 * weights may be NULL (every point weighs 1); Skyline's weightings are
 * "none" = 1, "1/x" = 1/x, "1/(x*x)" = 1/(x*x).
 * Returns SKYLINE_NO_VALUE when no curve could be made (as from no points, other than for
 * "none") and SKYLINE_FIT_FAILED when the fit failed; either way curve->kind is
 * SKYLINE_CURVE_NONE.
 */
int32_t skyline_fit_calibration_curve(const char* fit_name, const double* x, const double* y,
                                      const double* weights, int32_t count,
                                      skyline_calibration_curve* curve, skyline_error** error);

/* The response for a concentration. */
int32_t skyline_calibration_curve_get_y(const skyline_calibration_curve* curve, double x, double* y,
                                        skyline_error** error);

/* The concentration for a response; SKYLINE_NO_VALUE where the curve has none. */
int32_t skyline_calibration_curve_get_x(const skyline_calibration_curve* curve, double y, double* x,
                                        skyline_error** error);

/*
 * Limit of detection "turning_point": the turning point of a bilinear curve, or the lowest
 * standard concentration for a linear one; SKYLINE_NO_VALUE for other curves.
 */
int32_t skyline_lod_turning_point(const skyline_calibration_curve* curve,
                                  const double* standard_x, int32_t count, double* lod,
                                  skyline_error** error);

/*
 * Limit of detection "turning_point_stderr": where a bilinear curve fitted to the standards
 * reaches the baseline plus one standard deviation of the baseline points. DBL_MAX when it
 * cannot be calculated, as in Skyline.
 */
int32_t skyline_lod_turning_point_std_err(const double* x, const double* y, const double* weights,
                                          int32_t count, double* lod, skyline_error** error);

/*
 * Limits of detection "blank_plus_2_sd" and "blank_plus_3_sd" (sd_multiple 2 or 3): the
 * concentration whose response is the mean of the blank responses plus sd_multiple standard
 * deviations. SKYLINE_NO_VALUE when there are no blanks.
 */
int32_t skyline_lod_blank_plus_sd_multiple(const skyline_calibration_curve* curve,
                                           const double* blanks, int32_t count,
                                           double sd_multiple, double* lod, skyline_error** error);

/* ------------------------------------------------------------------------------------------
 * .skyd files: Skyline's chromatogram cache, every format version (2 to 19).
 *
 * The library reads through a callback, so the file can be anywhere: a local file, part of an
 * archive, S3. Structures come back in the current layout whatever the file's version.
 * ------------------------------------------------------------------------------------------ */

/*
 * The newest format version this library reads. A file whose skyline_skyd_info.version_required
 * is newer needs a newer library.
 */
int32_t skyline_skyd_newest_readable_version(void);

/*
 * Reads count bytes at position into buffer. Returns the number of bytes read (count, unless
 * the end of the data comes first), or -1 on failure.
 */
typedef int32_t (*skyline_read_fn)(void* context, int64_t position, uint8_t* buffer, int32_t count);

typedef struct skyline_skyd skyline_skyd;                   /* an open .skyd file */
typedef struct skyline_chromatograms skyline_chromatograms; /* a group's decoded chromatograms */

typedef struct skyline_skyd_info {
    int32_t format_version;
    int32_t version_required;      /* the oldest version that can read the file */
    int32_t file_count;
    int32_t group_count;
    int32_t transition_count;
    int32_t group_id_count;
    int64_t data_length;           /* bytes of chromatogram data at the start of the file */
} skyline_skyd_info;

/* A data file whose chromatograms are in the cache. Strings belong to the skyline_skyd. */
typedef struct skyline_cached_file {
    const char* file_path;         /* in Skyline's MsDataFileUri syntax */
    int64_t modified_time;         /* milliseconds since 1970 UTC */
    int64_t run_start_time;        /* milliseconds since 1970 UTC; 0 when unknown */
    int64_t import_time;           /* milliseconds since 1970 UTC; 0 when unknown */
    int32_t flags;
    float max_retention_time;
    float max_intensity;
    float tic_area;                /* 0 when unknown */
    const char* sample_id;         /* or NULL */
    const char* serial_number;     /* or NULL */
    const char* instrument_info;   /* or NULL */
} skyline_cached_file;

/* skyline_chrom_group_header.flags */
enum {
    SKYLINE_GROUP_HAS_MASS_ERRORS = 0x01,
    SKYLINE_GROUP_EXTRACTED_BASE_PEAK = 0x02,
    SKYLINE_GROUP_HAS_MS1_SCAN_IDS = 0x04,
    SKYLINE_GROUP_HAS_SIM_SCAN_IDS = 0x08,
    SKYLINE_GROUP_HAS_FRAG_SCAN_IDS = 0x10,
    SKYLINE_GROUP_RAW_CHROMATOGRAMS = 0x20,  /* each chromatogram has its own times */
    SKYLINE_GROUP_DDA_ACQUISITION_METHOD = 0x40,
    SKYLINE_GROUP_EXTRACTED_QC_TRACE = 0x80,
    SKYLINE_GROUP_HAS_MAX_PEAK_SCORE = 0x100
};

/* The chromatograms of one precursor, or one QC trace, in one file. */
typedef struct skyline_chrom_group_header {
    double precursor;              /* m/z, negative for negative polarity; 0 for a whole-file trace */
    int64_t location_points;       /* where the compressed data is */
    int32_t uncompressed_size;     /* computed for files that did not store it */
    int32_t start_transition_index;
    int32_t text_id_index;         /* index of the group's skyline_chrom_group_id; -1 for none */
    int32_t start_peak_index;
    int32_t start_score_index;     /* -1 for none */
    int32_t num_points;
    int32_t compressed_size;
    float start_time;              /* -1 when unknown (both -1, or a range) */
    float end_time;                /* -1 when unknown */
    float collisional_cross_section; /* 0 or less when unknown */
    uint16_t num_transitions;
    uint16_t flags;                /* SKYLINE_GROUP_... */
    uint16_t file_index;
    int8_t ion_mobility_units;     /* Skyline's eIonMobilityUnits; -1 for none */
    uint8_t num_peaks;
    uint8_t max_peak_index;        /* 0xFF for none */
    float max_peak_score;          /* with SKYLINE_GROUP_HAS_MAX_PEAK_SCORE */
} skyline_chrom_group_header;

typedef enum skyline_chrom_source {
    SKYLINE_SOURCE_FRAGMENT = 0,
    SKYLINE_SOURCE_SIM = 1,
    SKYLINE_SOURCE_MS1 = 2,
    SKYLINE_SOURCE_UNKNOWN = 3
} skyline_chrom_source;

/* One chromatogram of a group. */
typedef struct skyline_chrom_transition {
    double product;                /* m/z */
    float extraction_width;
    float ion_mobility_value;
    float ion_mobility_extraction_width;
    uint16_t flags;                /* 0x04: missing mass errors */
    int16_t optimization_step;     /* from version 17 */
    int32_t source;                /* skyline_chrom_source */
} skyline_chrom_transition;

/*
 * What a group was extracted for, the same for every version: a target (a peptide, or a small
 * molecule) with the spectrum filter of its precursor, or a QC trace. Strings belong to the
 * skyline_skyd and are NULL when there is no value.
 */
typedef struct skyline_chrom_group_id {
    int32_t has_target;            /* 0 for a QC trace */
    const char* modified_peptide_sequence; /* a peptide target; NULL for a molecule */
    const char* name;              /* a molecule's name */
    const char* formula;           /* may have mass offsets, such as "C12H5[+1.2/1.2]" */
    double mono_mass;              /* a molecule described by masses instead of a formula; else NaN */
    double average_mass;           /* NaN when mono_mass is */
    const char* inchikey;
    const char* cas;
    const char* hmdb;
    const char* inchi;
    const char* smiles;
    const char* kegg;
    const char* qc_trace_name;
    const char* qc_trace_type_with_units; /* such as "pressure (psi)" */
    int32_t spectrum_filter_clause_count; /* 0 for no spectrum filter */
    int32_t spectrum_filter_predicate_count;
} skyline_chrom_group_id;

/*
 * One condition of a spectrum filter, which holds when any of its clauses holds, and a clause
 * when all of its predicates do. operation is named as in Skyline documents ("equals", "<>",
 * "isnullorblank", ">", ...); operand is "" for an operation without one.
 */
typedef struct skyline_spectrum_filter_predicate {
    int32_t clause;                /* 0 to spectrum_filter_clause_count - 1 */
    const char* property_path;
    const char* operation;
    const char* operand;
} skyline_spectrum_filter_predicate;

typedef struct skyline_chromatograms_info {
    int32_t count;                 /* chromatograms, in the order of the group's transitions */
    int32_t has_raw_times;         /* each chromatogram has its own times; else they share them */
    int32_t interpolated_num_points; /* 0 when there are no interpolation parameters */
    int32_t infer_zeroes;
    double interpolated_start_time;
    double interpolated_end_time;
    double interpolated_delta;
    int32_t time_interval_count;   /* -1 when not recorded */
    const float* time_interval_start_times;
    const float* time_interval_end_times;
} skyline_chromatograms_info;

/* Arrays belong to the skyline_chromatograms. */
typedef struct skyline_chromatogram {
    int32_t num_points;
    const float* times;
    const float* intensities;
    const float* mass_errors;      /* ppm, or NULL */
    const int32_t* scan_ids;       /* or NULL */
} skyline_chromatogram;

/*
 * Opens a .skyd file of length bytes read through read(context, ...), reading everything but
 * the chromatogram data. A file with no data files opens as empty (no groups). Release with
 * skyline_skyd_close; the callback must work until then.
 */
int32_t skyline_skyd_open(skyline_read_fn read, void* context, int64_t length,
                          skyline_skyd** skyd, skyline_error** error);

/* Releases an open file and everything it returned. NULL is allowed. */
void skyline_skyd_close(skyline_skyd* skyd);

int32_t skyline_skyd_get_info(const skyline_skyd* skyd, skyline_skyd_info* info, skyline_error** error);

/* Copies count items from start into the caller's array. */
int32_t skyline_skyd_get_files(const skyline_skyd* skyd, int32_t start, int32_t count,
                               skyline_cached_file* files, skyline_error** error);
int32_t skyline_skyd_get_group_headers(const skyline_skyd* skyd, int32_t start, int32_t count,
                                       skyline_chrom_group_header* headers, skyline_error** error);
int32_t skyline_skyd_get_transitions(const skyline_skyd* skyd, int32_t start, int32_t count,
                                     skyline_chrom_transition* transitions, skyline_error** error);

/* group_id_count ids; a group's text_id_index is its index here. */
int32_t skyline_skyd_get_group_ids(const skyline_skyd* skyd, int32_t start, int32_t count,
                                   skyline_chrom_group_id* group_ids, skyline_error** error);

/* The spectrum_filter_predicate_count predicates of a group id's spectrum filter, by clause. */
int32_t skyline_skyd_get_spectrum_filter(const skyline_skyd* skyd, int32_t group_id_index, int32_t start,
                                         int32_t count, skyline_spectrum_filter_predicate* predicates,
                                         skyline_error** error);

/* Reads and decodes a group's chromatograms. Release with skyline_chromatograms_free. */
int32_t skyline_skyd_read_chromatograms(skyline_skyd* skyd, int32_t group_index,
                                        skyline_chromatograms** chromatograms, skyline_error** error);

/*
 * Decodes a group's chromatogram data given its compressed bytes (compressed_size bytes at
 * location_points) and the values of its header. uncompressed_size -1 means unknown: all the
 * data is uncompressed and nothing checks its size (pass the header's value when you have it).
 * sources (skyline_chrom_source per
 * transition, or NULL for unknown) matter only without SKYLINE_GROUP_RAW_CHROMATOGRAMS.
 * Release with skyline_chromatograms_free.
 */
int32_t skyline_decode_chromatograms(const uint8_t* compressed, int32_t length, int32_t uncompressed_size,
                                     int32_t num_points, int32_t num_transitions, int32_t flags,
                                     const int32_t* sources, skyline_chromatograms** chromatograms,
                                     skyline_error** error);

/*
 * The uncompressed size of a group's chromatogram data, from the header values that determine it,
 * for data copied from a file without its size. SKYLINE_NO_VALUE (size -1) with
 * SKYLINE_GROUP_RAW_CHROMATOGRAMS, whose size the header values do not determine.
 */
int32_t skyline_chromatograms_uncompressed_size(int32_t num_points, int32_t num_transitions, int32_t flags,
                                                int32_t* uncompressed_size, skyline_error** error);

int32_t skyline_chromatograms_get_info(const skyline_chromatograms* chromatograms,
                                       skyline_chromatograms_info* info, skyline_error** error);
int32_t skyline_chromatograms_get(const skyline_chromatograms* chromatograms, int32_t index,
                                  skyline_chromatogram* chromatogram, skyline_error** error);

/*
 * The chromatograms on one set of times, as Skyline interpolates chromatograms that have their
 * own times (has_raw_times): onto the evenly spaced times of the group's interpolation
 * parameters, or without them onto the first chromatogram's times. Chromatograms that already
 * share their times come back as they are. Release both with skyline_chromatograms_free.
 */
int32_t skyline_chromatograms_interpolate(const skyline_chromatograms* chromatograms,
                                          skyline_chromatograms** interpolated, skyline_error** error);

/* Releases decoded chromatograms. NULL is allowed. */
void skyline_chromatograms_free(skyline_chromatograms* chromatograms);

#ifdef __cplusplus
}
#endif

#endif /* SKYLINE_ALGORITHMS_H */

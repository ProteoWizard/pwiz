/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4) <noreply .at. anthropic.com>
 * AI assistance: Codex (GPT-6) <noreply .at. openai.com>
 *
 * Based on osprey (https://github.com/MacCossLab/osprey)
 *   by Michael J. MacCoss, MacCoss Lab, Department of Genome Sciences, UW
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
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using pwiz.Common.Pipeline;

namespace pwiz.Osprey.Chromatography
{
    /// <summary>
    /// RT calibration method.
    /// Maps to RTCalibrationMethod in osprey-chromatography/src/calibration/mod.rs.
    /// </summary>
    [JsonConverter(typeof(StringEnumConverter))]
    public enum RTCalibrationMethod
    {
        /// <summary>No calibration performed.</summary>
        None,
        /// <summary>LOESS (locally weighted regression).</summary>
        LOESS,
        /// <summary>Linear regression (fallback).</summary>
        Linear
    }

    /// <summary>
    /// Complete calibration parameters, bundling MS1/MS2 m/z calibration and RT calibration.
    /// Maps to CalibrationParams in osprey-chromatography/src/calibration/mod.rs.
    /// </summary>
    public class CalibrationParams
    {
        /// <summary>
        /// The writing task's <see cref="ArtifactStamp"/>, serialized FIRST so a resume check
        /// reads it alone (<see cref="ArtifactStamp.TryReadJsonHead"/>). Set by
        /// <see cref="CalibrationIO.SaveCalibration"/>.
        /// </summary>
        [JsonProperty(ArtifactStamp.JSON_PROPERTY, Order = -100, NullValueHandling = NullValueHandling.Ignore)]
        public string OspreyValidity { get; set; }

        /// <summary>Metadata about the calibration process.</summary>
        [JsonProperty(@"metadata")]
        public CalibrationMetadata Metadata { get; set; }

        /// <summary>MS1 (precursor) m/z calibration.</summary>
        [JsonProperty(@"ms1_calibration")]
        public MzCalibrationJson Ms1Calibration { get; set; }

        /// <summary>MS2 (fragment) m/z calibration.</summary>
        [JsonProperty(@"ms2_calibration")]
        public MzCalibrationJson Ms2Calibration { get; set; }

        /// <summary>Retention time calibration.</summary>
        [JsonProperty(@"rt_calibration")]
        public RTCalibrationJson RtCalibration { get; set; }

        /// <summary>Second-pass RT calibration (optional).</summary>
        [JsonProperty(@"second_pass_rt", NullValueHandling = NullValueHandling.Ignore)]
        public RTCalibrationJson SecondPassRt { get; set; }

        /// <summary>
        /// This calibration's view in the model diagnostics report, reduced from the calibration
        /// matches while they are still live. Written on every calibrated run, with or without
        /// <c>--model-diagnostics</c>, because nothing after this phase holds the matches it is
        /// binned from, so a report asked for later reads it from here (doc 00, P16). Opaque to
        /// this project: the report's row type lives in a project above it, which writes and
        /// reads the member. Null when the run did not calibrate.
        /// </summary>
        [JsonProperty(@"model_diagnostics", NullValueHandling = NullValueHandling.Ignore)]
        public JObject ModelDiagnostics { get; set; }

        /// <summary>Create default uncalibrated parameters.</summary>
        public static CalibrationParams Uncalibrated()
        {
            return new CalibrationParams
            {
                Metadata = new CalibrationMetadata
                {
                    NumConfidentPeptides = 0,
                    NumSampledPrecursors = 0,
                    CalibrationSuccessful = false,
                    Timestamp = DateTime.UtcNow.ToString(@"o")
                },
                Ms1Calibration = MzCalibrationJson.Uncalibrated(),
                Ms2Calibration = MzCalibrationJson.Uncalibrated(),
                RtCalibration = RTCalibrationJson.Uncalibrated(),
                SecondPassRt = null
            };
        }

        /// <summary>Check if calibration was successful.</summary>
        [JsonIgnore]
        public bool IsCalibrated
        {
            get { return Metadata != null && Metadata.CalibrationSuccessful; }
        }
    }

    /// <summary>
    /// Calibration metadata.
    /// Maps to CalibrationMetadata in osprey-chromatography/src/calibration/mod.rs.
    /// </summary>
    public class CalibrationMetadata
    {
        /// <summary>Number of confident peptides used for calibration.</summary>
        [JsonProperty(@"num_confident_peptides")]
        public int NumConfidentPeptides { get; set; }

        /// <summary>Number of precursors sampled for calibration discovery.</summary>
        [JsonProperty(@"num_sampled_precursors")]
        public int NumSampledPrecursors { get; set; }

        private bool? _calibrationSuccessful;

        /// <summary>Whether calibration was successful.</summary>
        [JsonProperty(@"calibration_successful")]
        public bool CalibrationSuccessful
        {
            get { return _calibrationSuccessful ?? false; }
            set { _calibrationSuccessful = value; }
        }

        /// <summary>A missing outcome is distinct from an explicitly unsuccessful fit.</summary>
        [JsonIgnore]
        public bool HasCalibrationOutcome => _calibrationSuccessful.HasValue;

        /// <summary>Timestamp when calibration was performed.</summary>
        [JsonProperty(@"timestamp")]
        public string Timestamp { get; set; }

        /// <summary>DIA isolation window scheme (optional).</summary>
        [JsonProperty(@"isolation_scheme", NullValueHandling = NullValueHandling.Ignore)]
        public IsolationSchemeJson IsolationScheme { get; set; }

        /// <summary>SHA-256 hash of search parameters (optional).</summary>
        [JsonProperty(@"search_hash", NullValueHandling = NullValueHandling.Ignore)]
        public string SearchHash { get; set; }
    }

    /// <summary>
    /// DIA isolation window scheme.
    /// Maps to IsolationScheme in osprey-chromatography/src/calibration/mod.rs.
    /// </summary>
    public class IsolationSchemeJson
    {
        /// <summary>Number of isolation windows per cycle.</summary>
        [JsonProperty(@"num_windows")]
        public int NumWindows { get; set; }

        /// <summary>Minimum isolation window center m/z.</summary>
        [JsonProperty(@"mz_min")]
        public double MzMin { get; set; }

        /// <summary>Maximum isolation window center m/z.</summary>
        [JsonProperty(@"mz_max")]
        public double MzMax { get; set; }

        /// <summary>Typical isolation window width (Da).</summary>
        [JsonProperty(@"typical_width")]
        public double TypicalWidth { get; set; }

        /// <summary>Whether all windows have the same width.</summary>
        [JsonProperty(@"uniform_width")]
        public bool UniformWidth { get; set; }

        /// <summary>
        /// Individual isolation windows as <c>[center, width]</c> pairs, one per
        /// window in the cycle. Maps to <c>IsolationScheme.windows</c>
        /// (<c>Vec&lt;(f64, f64)&gt;</c>) in
        /// osprey-chromatography/src/calibration/mod.rs, which serializes as JSON
        /// <c>[[center,width],...]</c>. Carries the gap-fill m/z filter's
        /// per-window coverage to a PerFileRescoring worker. Nullable for
        /// legacy JSON written before this field existed.
        /// </summary>
        [JsonProperty(@"windows", NullValueHandling = NullValueHandling.Ignore)]
        public double[][] Windows { get; set; }
    }

    /// <summary>
    /// m/z calibration parameters for JSON serialization.
    /// Maps to MzCalibration in osprey-chromatography/src/calibration/mod.rs.
    /// </summary>
    public class MzCalibrationJson
    {
        /// <summary>Mean error (systematic offset).</summary>
        [JsonProperty(@"mean")]
        public double Mean { get; set; }

        /// <summary>Median error.</summary>
        [JsonProperty(@"median")]
        public double Median { get; set; }

        /// <summary>Standard deviation of errors.</summary>
        [JsonProperty(@"sd")]
        public double SD { get; set; }

        /// <summary>Number of observations.</summary>
        [JsonProperty(@"count")]
        public int Count { get; set; }

        /// <summary>Unit ("ppm" or "Th").</summary>
        [JsonProperty(@"unit")]
        public string Unit { get; set; }

        /// <summary>Adjusted tolerance: |mean| + 3*SD.</summary>
        [JsonProperty(@"adjusted_tolerance", NullValueHandling = NullValueHandling.Ignore)]
        public double? AdjustedTolerance { get; set; }

        /// <summary>Window halfwidth multiplier.</summary>
        [JsonProperty(@"window_halfwidth_multiplier", NullValueHandling = NullValueHandling.Ignore)]
        public double? WindowHalfwidthMultiplier { get; set; }

        /// <summary>Histogram of errors (optional).</summary>
        [JsonProperty(@"histogram", NullValueHandling = NullValueHandling.Ignore)]
        public MzHistogramJson Histogram { get; set; }

        /// <summary>Whether calibration was successfully performed.</summary>
        [JsonProperty(@"calibrated")]
        public bool Calibrated { get; set; }

        /// <summary>
        /// The m/z-dependent offset of a unit-resolution MS2 calibration (<see cref="Ms2OffsetCurve"/>);
        /// absent when the calibration is the single mean, as every file before it was.
        /// </summary>
        [JsonProperty(@"offset_curve", NullValueHandling = NullValueHandling.Ignore)]
        public MzOffsetCurveJson OffsetCurve { get; set; }

        /// <summary>Create uncalibrated parameters.</summary>
        public static MzCalibrationJson Uncalibrated()
        {
            return new MzCalibrationJson
            {
                Mean = 0.0,
                Median = 0.0,
                SD = 0.0,
                Count = 0,
                Unit = @"ppm",
                AdjustedTolerance = null,
                WindowHalfwidthMultiplier = null,
                Histogram = null,
                Calibrated = false
            };
        }

        /// <summary>
        /// Build a JSON DTO from an in-memory MzCalibrationResult.
        /// Returns Uncalibrated() when <paramref name="r"/> is null or
        /// not calibrated.
        /// </summary>
        public static MzCalibrationJson FromResult(MzCalibrationResult r)
        {
            if (r == null || !r.Calibrated)
                return Uncalibrated();
            return new MzCalibrationJson
            {
                Mean = r.Mean,
                Median = r.Median,
                SD = r.SD,
                Count = r.Count,
                Unit = r.Unit,
                AdjustedTolerance = r.AdjustedTolerance,
                WindowHalfwidthMultiplier = 3.0,
                Histogram = null,
                Calibrated = true,
                OffsetCurve = r.HasOffsetCurve
                    ? new MzOffsetCurveJson { Mz = (double[])r.OffsetCurveMz.Clone(), Offset = (double[])r.OffsetCurve.Clone() }
                    : null
            };
        }

        /// <summary>The in-memory calibration these parameters describe; null when not calibrated.</summary>
        public MzCalibrationResult ToResult()
        {
            if (!Calibrated)
                return null;
            bool curve = OffsetCurve?.Mz != null && OffsetCurve.Offset != null &&
                         OffsetCurve.Mz.Length > 0 && OffsetCurve.Mz.Length == OffsetCurve.Offset.Length;
            return new MzCalibrationResult
            {
                Mean = Mean,
                Median = Median,
                SD = SD,
                Count = Count,
                Unit = Unit,
                AdjustedTolerance = AdjustedTolerance,
                Calibrated = true,
                OffsetCurveMz = curve ? (double[])OffsetCurve.Mz.Clone() : null,
                OffsetCurve = curve ? (double[])OffsetCurve.Offset.Clone() : null
            };
        }
    }

    /// <summary>
    /// The m/z-dependent offset of a unit-resolution MS2 calibration: the offset (observed -
    /// theoretical, in Th) at each m/z, interpolated linearly between them.
    /// </summary>
    public class MzOffsetCurveJson
    {
        /// <summary>The m/z values the offset is given at, ascending.</summary>
        [JsonProperty(@"mz")]
        public double[] Mz { get; set; }

        /// <summary>The offset at each of <see cref="Mz"/>.</summary>
        [JsonProperty(@"offset")]
        public double[] Offset { get; set; }
    }

    /// <summary>
    /// Histogram data for m/z error distribution.
    /// Maps to MzHistogram in osprey-chromatography/src/calibration/mod.rs.
    /// </summary>
    public class MzHistogramJson
    {
        /// <summary>Bin edges (N+1 edges for N bins).</summary>
        [JsonProperty(@"bin_edges")]
        public double[] BinEdges { get; set; }

        /// <summary>Counts in each bin.</summary>
        [JsonProperty(@"counts")]
        public int[] Counts { get; set; }

        /// <summary>Bin width.</summary>
        [JsonProperty(@"bin_width")]
        public double BinWidth { get; set; }
    }

    /// <summary>
    /// RT calibration parameters for JSON serialization.
    /// Maps to RTCalibrationParams in osprey-chromatography/src/calibration/mod.rs.
    /// </summary>
    public class RTCalibrationJson
    {
        /// <summary>Calibration method used.</summary>
        [JsonProperty(@"method")]
        public RTCalibrationMethod Method { get; set; }

        /// <summary>Residual standard deviation.</summary>
        [JsonProperty(@"residual_sd")]
        public double ResidualSD { get; set; }

        /// <summary>Number of calibration points.</summary>
        [JsonProperty(@"n_points")]
        public int NPoints { get; set; }

        /// <summary>R-squared (coefficient of determination).</summary>
        [JsonProperty(@"r_squared")]
        public double RSquared { get; set; }

        /// <summary>LOESS model parameters for reconstruction (optional).</summary>
        [JsonProperty(@"model_params", NullValueHandling = NullValueHandling.Ignore)]
        public RTModelParamsJson ModelParams { get; set; }

        /// <summary>20th percentile of absolute residuals.</summary>
        [JsonProperty(@"p20_abs_residual", NullValueHandling = NullValueHandling.Ignore)]
        public double? P20AbsResidual { get; set; }

        /// <summary>Median absolute deviation of residuals.</summary>
        [JsonProperty(@"mad", NullValueHandling = NullValueHandling.Ignore)]
        public double? MAD { get; set; }

        /// <summary>
        /// Final RT search-window half-width (minutes) the main search uses:
        /// <c>3 * MAD * 1.4826</c> clamped to the configured [min, max] RT tolerance.
        /// Persisted so the JSON records the value the console highlights (issue
        /// #4364) -- the "how narrow / how fast" number, previously only recomputed
        /// at scoring time. Optional (absent for uncalibrated / legacy JSON).
        /// </summary>
        [JsonProperty(@"rt_search_window_halfwidth", NullValueHandling = NullValueHandling.Ignore)]
        public double? RtSearchWindowHalfWidth { get; set; }

        /// <summary>Check if RT was calibrated.</summary>
        [JsonIgnore]
        public bool IsCalibrated
        {
            get { return Method != RTCalibrationMethod.None && NPoints > 0; }
        }

        /// <summary>Create uncalibrated parameters.</summary>
        public static RTCalibrationJson Uncalibrated()
        {
            return new RTCalibrationJson
            {
                Method = RTCalibrationMethod.None,
                ResidualSD = 0.0,
                NPoints = 0,
                RSquared = 0.0,
                ModelParams = null,
                P20AbsResidual = null,
                MAD = null
            };
        }

        /// <summary>
        /// Build a JSON DTO from an in-memory RTCalibration.
        /// Returns Uncalibrated() when <paramref name="rt"/> is null.
        /// ModelParams is populated so SaveCalibration+LoadCalibration
        /// round-trips the LOESS fit exactly. When <paramref name="minRtTolerance"/> /
        /// <paramref name="maxRtTolerance"/> are supplied (the search RT-tolerance
        /// clamps), the final RT search-window half-width is persisted too so the
        /// JSON records the value the console highlights (issue #4364).
        /// </summary>
        public static RTCalibrationJson FromRTCalibration(RTCalibration rt,
            double? minRtTolerance = null, double? maxRtTolerance = null,
            int? minCalibrationPoints = null)
        {
            if (rt == null)
                return Uncalibrated();
            var stats = rt.Stats();
            double? windowHalfWidth = null;
            if (minRtTolerance.HasValue && maxRtTolerance.HasValue)
            {
                // Widen the floor for a thin fit so the persisted half-width matches
                // what the search actually uses (issue #4401). No-op without
                // minCalibrationPoints, or at n >= minCalibrationPoints.
                double minTol = minCalibrationPoints.HasValue
                    ? RTCalibration.EffectiveMinRtTolerance(stats.NPoints,
                        minRtTolerance.Value, maxRtTolerance.Value, minCalibrationPoints.Value)
                    : minRtTolerance.Value;
                windowHalfWidth = RTCalibration.SearchWindowHalfWidth(
                    stats.MAD, minTol, maxRtTolerance.Value);
            }
            return new RTCalibrationJson
            {
                Method = rt.Method,
                ResidualSD = stats.ResidualSD,
                NPoints = stats.NPoints,
                RSquared = stats.RSquared,
                P20AbsResidual = stats.P20AbsResidual,
                MAD = stats.MAD,
                RtSearchWindowHalfWidth = windowHalfWidth,
                ModelParams = new RTModelParamsJson
                {
                    LibraryRts = rt.LibraryRts,
                    FittedRts = rt.FittedValues,
                    AbsResiduals = rt.AbsResiduals
                }
            };
        }
    }

    /// <summary>
    /// LOESS model parameters for serialization.
    /// Maps to RTModelParams in osprey-chromatography/src/calibration/mod.rs.
    /// </summary>
    public class RTModelParamsJson
    {
        /// <summary>Library retention times (sorted).</summary>
        [JsonProperty(@"library_rts")]
        public double[] LibraryRts { get; set; }

        /// <summary>Fitted measured retention times.</summary>
        [JsonProperty(@"fitted_rts")]
        public double[] FittedRts { get; set; }

        /// <summary>Absolute residuals at each calibration point.</summary>
        [JsonProperty(@"abs_residuals")]
        public double[] AbsResiduals { get; set; }
    }
}

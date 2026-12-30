/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5) <noreply .at. anthropic.com>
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
using System.Globalization;
using System.Linq;
using pwiz.Common.SystemUtil;

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// Central access point for OSPREY_* environment variables that control
    /// production behavior (throttling, fast-iteration early exits, algorithm
    /// variants). A separate OspreyDiagnostics class covers the diagnostic-dump
    /// env vars. Every variable is an <see cref="EnvVar"/> declared beside its read, with its
    /// group and description, and read only through <see cref="EnvVar.Value"/>; together
    /// they are the catalog <c>--help-env</c> prints (<see cref="EnvVarCatalog"/>).
    ///
    /// <para>Some values are read once at process start into readonly static fields; a value
    /// a command-line test must vary is a property that re-reads the variable on every
    /// access, so <see cref="OverrideVariables"/> can change it for one in-process
    /// <c>Program.RunCommand</c> - the same fix Skyline uses for a resource string captured
    /// in a static. Which is which is this class's business, and either may change. So a
    /// caller must not assume a read is free: read the value once, outside any loop, and pass
    /// the result down as a plain argument rather than reaching back here per row.</para>
    ///
    /// Lives in Osprey.Core so every project below the main pipeline
    /// (FDR, Chromatography, Scoring, ML, IO) can read it without
    /// depending on the main project (which would create a cycle). See
    /// "Osprey project layering" in
    /// <c>ai/docs/osprey-development-guide.md</c>.
    /// </summary>
    public static class OspreyEnvironment
    {
        private static readonly EnvVar ENV_MAX_PARALLEL_FILES = new EnvVar(@"OSPREY_MAX_PARALLEL_FILES", EnvVarGroup.performance,
            @"Legacy cap on the input files processed at once, consulted only when the parallel-files " +
            @"argument is absent. 0 or unset sets no cap here.")
            { ValueExample = @"<N>" };

        /// <summary>
        /// OSPREY_MAX_PARALLEL_FILES: legacy back-compat cap on concurrent file
        /// processing, superseded by the <c>--parallel-files</c> CLI argument
        /// (which wins when both are set). Consulted by
        /// <see cref="FileParallelismResolver"/> only when the argument is absent.
        /// Values:
        ///   0 / unset = no cap from here (the default is now strictly sequential)
        ///   1        = strictly sequential
        ///   N &gt; 1    = at most N files concurrently
        /// Note the default changed: an unset value used to mean "all files at
        /// once"; it now means "one file at a time" -- opt into concurrency with
        /// <c>--parallel-files</c>. Useful historically for memory-bound datasets
        /// (Astral HRAM) where three large working sets exceed a 64 GB budget.
        /// </summary>
        public static readonly int MaxParallelFiles = ParseIntOrZero(ENV_MAX_PARALLEL_FILES);

        private static readonly EnvVar ENV_FDR_FILE_LANES = new EnvVar(@"OSPREY_FDR_FILE_LANES", EnvVarGroup.performance,
            @"Force how many files first-pass FDR works on at once, bypassing its thread and memory " +
            @"limits, for measuring the lane curve. 0 or unset lets Osprey choose.")
            { ValueExample = @"<N>" };

        /// <summary>
        /// OSPREY_FDR_FILE_LANES: forces how many files first-pass FDR works on at once,
        /// bypassing <see cref="FdrLaneResolver"/>'s thread and memory limits (clamped to the
        /// file count only). For measuring the lane curve, and for a test that needs a
        /// one-lane oracle; 0 / unset lets the resolver choose.
        /// </summary>
        public static int FdrFileLanes => ParseIntOrZero(ENV_FDR_FILE_LANES);

        private static readonly EnvVar ENV_BLOCK_READ_MB = new EnvVar(@"OSPREY_BLOCK_READ_MB", EnvVarGroup.performance,
            @"Read score parquets and FDR score files in blocks of this many MB, at least 1; larger than " +
            @"1024 reads 1024. The 0 arm that read directly was retired.")
            { ValueExample = @"<MB>", DefaultValue = @"4", AcceptsValue = IsPositiveInt };

        /// <summary>
        /// OSPREY_BLOCK_READ_MB: score parquets are read in planned spans - the column chunks a
        /// reader touches in each row group, read together - and FDR score sidecars in blocks of
        /// this many MB, serving the reader's smaller reads from memory. Default 4. A cold parquet
        /// walk is otherwise many small column-chunk reads, one seek each on a spinning disk.
        /// Values are clamped to [1, <see cref="MAX_BLOCK_READ_MB"/>]: the <c>0</c> arm that read
        /// directly (the pre-#4765 path, kept for parity testing) was retired, along with
        /// OSPREY_BLOCK_READ_GATE=0, so every read now takes the process-wide disk gate.
        /// </summary>
        public static readonly int BlockReadMb = ClampBlockReadMb(ParseIntOrNull(ENV_BLOCK_READ_MB) ?? 4);

        /// <summary>The largest <see cref="BlockReadMb"/>: a block is one array.</summary>
        public const int MAX_BLOCK_READ_MB = 1024;

        /// <summary>
        /// A <see cref="BlockReadMb"/> setting made safe: at least 1, at most
        /// <see cref="MAX_BLOCK_READ_MB"/>.
        /// </summary>
        public static int ClampBlockReadMb(int blockMb)
        {
            return Math.Max(1, Math.Min(blockMb, MAX_BLOCK_READ_MB));
        }

        private static readonly EnvVar ENV_STUB_IDENTITY = new EnvVar(@"OSPREY_STUB_IDENTITY", EnvVarGroup.performance,
            @"Where first-pass FDR takes each score row's charge, decoy flag and peptide: 1 from the " +
            @"library, 2 from both, stopping at the first row where they differ.")
            { Values = new[] { @"1", @"2" }, DefaultValue = @"1" };

        /// <summary>
        /// OSPREY_STUB_IDENTITY: where the first-pass FDR walks take each score row's charge,
        /// decoy flag and peptide. 1 (the default): from the library entry the row's entry_id
        /// names, which skips decoding three columns (two of them strings) from every row; a row
        /// group with an id the library lacks reads them from the file. <c>2</c> reads both and
        /// stops at the first row where they differ, the proof harness for the flip. The
        /// <c>0</c> arm that always read the file (the pre-#4765 path, kept for parity testing)
        /// was retired.
        /// </summary>
        public static readonly int StubIdentity = ParseIntOrNull(ENV_STUB_IDENTITY) == 2 ? 2 : 1;

        private static readonly EnvVar ENV_KEEP_FAILED_WRITES = new EnvVar(@"OSPREY_KEEP_FAILED_WRITES", EnvVarGroup.diagnostic,
            @"Keep the temporary file of a write abandoned by an exception, to inspect what it got " +
            @"through. The real path is never touched.");

        /// <summary>
        /// OSPREY_KEEP_FAILED_WRITES: forensic opt-in for <see cref="SimpleFileSaver"/>. Every
        /// durable write, diagnostic dumps included, goes through <c>SimpleFileSaver</c>, which
        /// normally deletes its sibling temp file when an exception unwinds before
        /// <c>Commit()</c> - the real path then holds the previous content or nothing,
        /// never a partial write (see <c>SimpleFileSaver</c>'s own doc comment). Set this to
        /// inspect what a write got through before it was abandoned: on an uncommitted
        /// <c>Dispose()</c>, the temp is left in place (same directory as the real path,
        /// its normal <c>~SK</c>-prefixed name) instead of deleted. It never touches the
        /// real path, so presence-proves-completeness still holds for every consumer;
        /// only a developer who knows to look for the temp sees the partial content.
        /// </summary>
        public static bool KeepFailedWrites { get; set; } = IsSetAndNotZero(ENV_KEEP_FAILED_WRITES);

        private static readonly EnvVar ENV_MAX_SCORING_WINDOWS = new EnvVar(@"OSPREY_MAX_SCORING_WINDOWS", EnvVarGroup.harness,
            @"Score only the first N isolation windows in the main search, for profiling and bisection. 0 " +
            @"or unset scores them all.")
            { ValueExample = @"<N>" };

        /// <summary>
        /// OSPREY_MAX_SCORING_WINDOWS: limits main-search isolation windows
        /// scored in Stage 4. Used for fast iteration during dotTrace
        /// profiling and parity bisection. 0 or unset means "score them all".
        /// </summary>
        public static readonly int MaxScoringWindows = ParseIntOrZero(ENV_MAX_SCORING_WINDOWS);

        private static readonly EnvVar ENV_EXIT_AFTER_CALIBRATION = new EnvVar(@"OSPREY_EXIT_AFTER_CALIBRATION", EnvVarGroup.harness,
            @"Exit after calibration, skipping the main search and everything after it.");

        /// <summary>
        /// OSPREY_EXIT_AFTER_CALIBRATION: exit after Stage 3 (calibration
        /// complete), skipping Stage 4 main search and everything downstream.
        /// Used for calibration-only benchmarking and bisection.
        /// </summary>
        public static readonly bool ExitAfterCalibration = IsSetAndNotZero(ENV_EXIT_AFTER_CALIBRATION);

        private static readonly EnvVar ENV_LOG_COASSIGN_ALLOC = new EnvVar(@"OSPREY_LOG_COASSIGN_ALLOC", EnvVarGroup.diagnostic,
            @"Attribute the model diagnostics peak co-assignment allocation by call site and log the " +
            @"totals.");

        /// <summary>
        /// Attribute the model-diagnostics co-assignment fold's allocation by call site and
        /// report the totals when it finishes. Diagnostic only; it changes nothing the run
        /// produces.
        /// </summary>
        public static readonly bool LogCoAssignmentAllocation = IsSetAndNotZero(ENV_LOG_COASSIGN_ALLOC);

        private static readonly EnvVar ENV_MDIAG_COASSIGN_ONLY = new EnvVar(@"OSPREY_MDIAG_COASSIGN_ONLY", EnvVarGroup.harness,
            @"With the ModelDiagnostics task, skip the per-run fold and build only the peak co-assignment " +
            @"panel. The report is left unstamped, so the next real run regenerates it.");

        /// <summary>
        /// OSPREY_MDIAG_COASSIGN_ONLY=1: on <c>--task ModelDiagnostics</c>, skip the per-run fold
        /// and build ONLY the peak co-assignment panel.
        ///
        /// <para>A measurement harness, not a product. On the 446-run CHS cohort the task takes
        /// 63 minutes, of which the per-run fold is 54 and this panel is 8; skipping the fold
        /// turns a one-hour iteration into about ten minutes, which is what makes questions
        /// about the panel's memory answerable in a morning rather than a night.</para>
        ///
        /// <para>The report it leaves has every OTHER section empty, so it is written with no
        /// validity key. An unstamped diagnostics product is refused by the render rather than
        /// trusted, and the next real run regenerates it - which is what keeps a harness run
        /// from being mistaken for, or overwriting, an answer.</para>
        /// </summary>
        public static readonly bool CoAssignmentPanelOnly = IsSetAndNotZero(ENV_MDIAG_COASSIGN_ONLY);

        private static readonly EnvVar ENV_LIBRARY_LOAD_ONLY = new EnvVar(@"OSPREY_LIBRARY_LOAD_ONLY", EnvVarGroup.harness,
            @"Load the spectral library, report what that cost, and exit before decoys, scoring or " +
            @"anything else.");

        /// <summary>
        /// OSPREY_LIBRARY_LOAD_ONLY=1: load the spectral library, report what that cost, and
        /// exit 0 before decoys, scoring or anything else.
        ///
        /// <para>A measurement harness, like <see cref="CoAssignmentPanelOnly"/>. The library
        /// load is the one phase every <c>--task</c> leg performs and each performs
        /// DIFFERENTLY - <c>PerFileScoring</c> reads every fragment, <c>FirstPassFDR</c> reads
        /// none (<c>OmitFragments</c>), <c>SecondPassFDR</c> reads only the retained set
        /// (issue #4650) - so it is the one phase where the three can be compared directly.
        /// Without this the comparison means running the legs themselves, which is hours on a
        /// 446-run cohort and swamps a 10-second difference in noise.</para>
        ///
        /// <para>Exits BEFORE decoy handling deliberately. Decoy generation is its own cost
        /// (~45 s on Astral at one file) and belongs to a different question; including it
        /// would report the load as whatever the decoy arm happens to do on that leg.</para>
        ///
        /// <para>Writes NOTHING, so it cannot be mistaken for a run or overwrite one.</para>
        /// </summary>
        public static readonly bool LibraryLoadOnly = IsSetAndNotZero(ENV_LIBRARY_LOAD_ONLY);

        private static readonly EnvVar ENV_LOG_MEMORY = new EnvVar(@"OSPREY_LOG_MEMORY", EnvVarGroup.diagnostic,
            @"Log post-collection memory probes. Forces garbage collections, so it changes timings.");

        /// <summary>
        /// OSPREY_LOG_MEMORY=1: emit the post-GC <c>[MEM ...]</c> probes. Each one forces a
        /// blocking <c>GC.Collect()/WaitForPendingFinalizers()/GC.Collect()</c> so the number it
        /// reports is a true live set rather than a heap with uncollected garbage in it.
        ///
        /// <para><see cref="IsSetAndNotZero"/>, NOT <see cref="EnvVar.IsSet"/>, and the difference was
        /// not academic. The dataset runners write <c>OSPREY_LOG_MEMORY=0</c> to mean OFF
        /// (<c>OspreyDatasetRun.psm1</c>), and the previous <c>!IsNullOrEmpty</c> test read
        /// <c>"0"</c> as SET - so every run through a runner had the probes on while its banner
        /// said "memprobe : off ... no forced GCs". On the 446-run CHS cohort that is one forced
        /// gen2 collection per file in the diagnostics fold, which flattens the very allocation
        /// curve the fold is measured by: the measurement was changing what it measured, in the
        /// phase whose flatness is the claim. Timings taken through a runner include that cost.</para>
        /// </summary>
        public static readonly bool LogMemory = IsSetAndNotZero(ENV_LOG_MEMORY);

        private static readonly EnvVar ENV_HEAP_REPORT_EXE = new EnvVar(@"OSPREY_HEAP_REPORT_EXE", EnvVarGroup.diagnostic,
            @"Path of HeapReport.exe (pwiz_tools/Skyline/Executables/DevTools/HeapReport). Each memory probe " +
            @"boundary then writes what the managed heap holds, by type and by holding field, as a text file.");

        private static readonly EnvVar ENV_HEAP_REPORT_DIR = new EnvVar(@"OSPREY_HEAP_REPORT_DIR", EnvVarGroup.diagnostic,
            @"Folder for the OSPREY_HEAP_REPORT_EXE reports. Default: the current directory.");

        private static readonly EnvVar ENV_HEAP_REPORT_AT = new EnvVar(@"OSPREY_HEAP_REPORT_AT", EnvVarGroup.diagnostic,
            @"Comma-separated text: only boundaries whose label contains one of them write a heap report.");

        private static readonly EnvVar ENV_HEAP_REPORT_DELAY = new EnvVar(@"OSPREY_HEAP_REPORT_DELAY", EnvVarGroup.diagnostic,
            @"Seconds into a memory phase (OSPREY_LOG_MEMORY) at which to write a heap report of what the " +
            @"phase holds while it works. Unset: phases write none.");

        /// <summary>
        /// DIAGNOSTIC. The path of the HeapReport developer tool. When set, every boundary that would
        /// take a dotMemory snapshot (<c>ProfilerHooks.CaptureRetentionSnapshot</c>) collects and then
        /// runs the tool on this process, which writes the heap by type and by holding field as text:
        /// the held-memory breakdown of a dotMemory workspace without its GUI. Each report walks the
        /// whole heap, so it takes as long as a snapshot does.
        /// </summary>
        public static string HeapReportExe => ENV_HEAP_REPORT_EXE.Value;

        /// <summary>The folder <see cref="HeapReportExe"/>'s reports are written to; null for the current directory.</summary>
        public static string HeapReportDir => ENV_HEAP_REPORT_DIR.Value;

        /// <summary>Limits <see cref="HeapReportExe"/>'s reports to boundaries whose label contains one of these, comma-separated.</summary>
        public static string HeapReportAt => ENV_HEAP_REPORT_AT.Value;

        /// <summary>
        /// Seconds into a memory phase at which <see cref="HeapReportExe"/> reports what the phase
        /// holds while it works, which a report at a boundary cannot show; null for none.
        /// </summary>
        public static int? HeapReportDelay => ParseIntOrNull(ENV_HEAP_REPORT_DELAY);

        private static readonly EnvVar ENV_INSTALL_URL = new EnvVar(@"OSPREY_INSTALL_URL", EnvVarGroup.harness,
            @"The folder newer versions of Osprey are looked for in, instead of the one this copy was " +
            @"released to (a test build looks in the folder of test releases without it).")
            { ValueExample = @"<URL>" };

        /// <summary>
        /// OSPREY_INSTALL_URL: where --check-for-updates, --update and the notice of a newer
        /// version look, instead of the folder this copy was released to (for a test build,
        /// the folder of test releases); null for that folder.
        /// </summary>
        public static string InstallUrl => string.IsNullOrEmpty(ENV_INSTALL_URL.Value) ? null : ENV_INSTALL_URL.Value;

        /// <summary>
        /// The name of <see cref="Diagnostics"/>, for a test that turns it on.
        /// </summary>
        public const string DIAGNOSTICS = @"OSPREY_DIAGNOSTICS";

        private static readonly EnvVar ENV_DIAGNOSTICS = new EnvVar(DIAGNOSTICS, EnvVarGroup.diagnostic,
            @"Turn on the bundle of cross-implementation bisection dumps, each of which its own " +
            @"OSPREY_DUMP_* variable also turns on alone.");

        /// <summary>
        /// OSPREY_DIAGNOSTICS=1: the master switch that turns on the bundle of cross-implementation
        /// bisection dumps (see <c>OspreyDiagnostics.Initialize</c>), each of which can also be
        /// turned on alone with its own OSPREY_DUMP_* variable. It was the <c>-d</c> /
        /// <c>--diagnostics</c> argument, and moved here with the other developer switches so the
        /// command-line help holds only what a user can use. A runtime toggle only: it is not part
        /// of any identity hash. Read on each access, so a test can set it with
        /// <see cref="OverrideVariables"/>.
        /// </summary>
        public static bool Diagnostics => IsSetAndNotZero(ENV_DIAGNOSTICS);

        private static readonly EnvVar ENV_CAL_MEDIANPOLISH = new EnvVar(@"OSPREY_CAL_MEDIANPOLISH", EnvVarGroup.behavior,
            @"Add median-polish cosine as a fifth calibration LDA feature. Experimental.");

        /// <summary>
        /// OSPREY_CAL_MEDIANPOLISH=1: add median-polish cosine (the dominant full-search
        /// Percolator feature) as a 5th calibration-LDA feature, computed over the
        /// peak-cropped calibration XICs. Experimental lever for raising the calibration
        /// peak-selection yield; default OFF keeps the calibration output byte-identical
        /// and perf-neutral (the feature is neither computed nor scored when unset).
        /// </summary>
        public static readonly bool CalMedianPolishFeature = IsSetAndNotZero(ENV_CAL_MEDIANPOLISH);

        private static readonly EnvVar ENV_CAL_SAMPLE_SIZE = new EnvVar(@"OSPREY_CAL_SAMPLE_SIZE", EnvVarGroup.behavior,
            @"Override the calibration library sample size (targets sampled per attempt). 0 or unset uses " +
            @"the configured size.")
            { ValueExample = @"<N>" };

        private static readonly EnvVar ENV_MS2_CAL_MEAN = new EnvVar(@"OSPREY_MS2_CAL_MEAN", EnvVarGroup.behavior,
            @"Calibrate unit-resolution MS2 m/z by one mean offset, as Rust osprey does, instead of the " +
            @"m/z-dependent offset curve. For cross-implementation parity runs.");

        /// <summary>
        /// OSPREY_MS2_CAL_MEAN: calibrate unit-resolution (Th) MS2 m/z as Rust osprey does - the mean
        /// of each top fragment's closest peak within the fragment tolerance, one offset for every
        /// m/z - instead of the default, the m/z-dependent curve of the shift that matches the most
        /// fragments (<c>Ms2OffsetCurve</c>), at any offset. For cross-implementation parity runs:
        /// the mean cannot see an offset as wide as the tolerance, which some Stellar runs' MS2 have.
        /// It also overrides OSPREY_MS2_CAL_CURVE_PPM, so ppm calibration is the mean too. Part of
        /// the validity key (<see cref="Ms2CalValidityKeySuffix"/>).
        /// </summary>
        /// <remarks>
        /// Read on each access, so an in-process test can set it (<see cref="EnvVar.OverrideVariables"/>);
        /// the calibrator reads it once per file.
        /// </remarks>
        public static bool Ms2CalMean => IsSetAndNotZero(ENV_MS2_CAL_MEAN);

        private static readonly EnvVar ENV_MS2_CAL_CURVE_PPM = new EnvVar(@"OSPREY_MS2_CAL_CURVE_PPM", EnvVarGroup.behavior,
            @"Experimental, opt-in: calibrate MS2 m/z searched with a ppm fragment tolerance by an m/z-dependent " +
            @"offset curve, centered on the bulk of the fragment errors, instead of one mean offset. HRAM data " +
            @"(TOF, Orbitrap) only; OSPREY_MS2_CAL_MEAN overrides it. Gave 5.7% more precursors on one " +
            @"demultiplexed ZenoTOF 8600 ZT Scan run. See docs/04-calibration.md.");

        /// <summary>
        /// OSPREY_MS2_CAL_CURVE_PPM: experimental. Calibrate MS2 m/z searched in ppm by the
        /// m/z-dependent offset curve (<c>Ms2OffsetCurve</c> with its ppm widths) in place of the
        /// mean, whatever the offset; off by default, where ppm calibration is the mean as before.
        /// OSPREY_MS2_CAL_MEAN overrides it. Part of the validity key (<see cref="Ms2CalValidityKeySuffix"/>).
        /// </summary>
        public static bool Ms2CalCurvePpm => IsSetAndNotZero(ENV_MS2_CAL_CURVE_PPM);

        /// <summary>
        /// Whether a search may calibrate its MS2 m/z by the m/z offset curve (<c>Ms2OffsetCurve</c>):
        /// unit-resolution data with a Th fragment tolerance, or a ppm tolerance with
        /// <paramref name="ms2CalCurvePpm"/> (experimental), and <paramref name="ms2CalMean"/> not set.
        /// Every other search calibrates by the mean, as before.
        /// </summary>
        public static bool UsesMs2OffsetCurve(ResolutionMode resolution, ToleranceUnit fragmentUnit, bool ms2CalMean,
            bool ms2CalCurvePpm)
        {
            if (ms2CalMean)
                return false;
            if (fragmentUnit == ToleranceUnit.Ppm)
                return ms2CalCurvePpm;
            return resolution == ResolutionMode.UnitResolution;
        }

        /// <summary>
        /// The validity-key term for the MS2 m/z calibration: empty where the calibration did not
        /// change (ppm, and HRAM data with a Th tolerance), and the method for unit-resolution Th
        /// searches, whose default moved from the mean to the curve, so a run never adopts outputs
        /// scored under the other (<see cref="Ms2CalMean"/>).
        /// </summary>
        public static string Ms2CalValidityKeySuffix(ResolutionMode resolution, ToleranceUnit fragmentUnit)
        {
            // Experimental ppm curve: its own term; off, ppm searches key exactly as before.
            if (fragmentUnit == ToleranceUnit.Ppm)
                return Ms2CalCurvePpm && !Ms2CalMean ? @";ms2cal=curveppm" : string.Empty;
            if (resolution != ResolutionMode.UnitResolution)
                return string.Empty;
            return Ms2CalMean ? @";ms2cal=mean" : @";ms2cal=curve";
        }

        /// <summary>
        /// OSPREY_CAL_SAMPLE_SIZE: override the calibration library sample size (targets
        /// sampled per attempt). Default 0 = use the configured CalibrationSampleSize
        /// (100K). Experimental lever for testing whether a larger sample surfaces
        /// proportionally more near-zero-FDR calibration anchors on rich files. Re-read on
        /// each access (once per file), so an in-process test can drive the sampling path on
        /// a library smaller than the default sample.
        /// </summary>
        public static int CalSampleSizeOverride => ParseIntOrZero(ENV_CAL_SAMPLE_SIZE);

        // Note: the OSPREY_EXIT_AFTER_SCORING env var that used to live here
        // was retired in favor of the --task PerFileScoring CLI flag. See the HPC
        // scoring split work in AnalysisPipeline.Run. ExitAfterCalibration
        // (Stage 3) stays because it has no production CLI analog.

        private static readonly EnvVar ENV_CROSS_IMPL_FDR_SIDECAR_OUT = new EnvVar(@"OSPREY_CROSS_IMPL_FDR_SIDECAR_OUT", EnvVarGroup.diagnostic,
            @"Test hook: the FDR score file round-trip unit test also copies its output here, for a byte " +
            @"comparison against Rust osprey.")
            { ValueExample = @"<path>" };

        /// <summary>
        /// OSPREY_CROSS_IMPL_FDR_SIDECAR_OUT: when a unit test is run under
        /// the cross-impl harness, the round-trip test for the v2
        /// .fdr_scores.bin format also copies its output to this path, so a
        /// sibling Rust unit test (with the same hardcoded inputs) can be
        /// byte-compared against ours. Test-only hook; never set in
        /// production. The harness verifies cross-impl byte parity once both
        /// sides have written their copy.
        /// </summary>
        public static readonly string CrossImplFdrSidecarOut = ENV_CROSS_IMPL_FDR_SIDECAR_OUT.Value;

        private static readonly EnvVar ENV_CROSS_IMPL_RECONCILIATION_OUT = new EnvVar(@"OSPREY_CROSS_IMPL_RECONCILIATION_OUT", EnvVarGroup.diagnostic,
            @"Test hook: the reconciliation file round-trip unit test also copies its output here, for a " +
            @"byte comparison against Rust osprey.")
            { ValueExample = @"<path>" };

        /// <summary>
        /// OSPREY_CROSS_IMPL_RECONCILIATION_OUT: same idea as
        /// CrossImplFdrSidecarOut but for the per-file
        /// .reconciliation.json boundary file. Test-only hook; never set
        /// in production.
        /// </summary>
        public static readonly string CrossImplReconciliationOut = ENV_CROSS_IMPL_RECONCILIATION_OUT.Value;

        private static readonly EnvVar ENV_DROP_BETWEEN_TASKS = new EnvVar(@"OSPREY_DROP_BETWEEN_TASKS", EnvVarGroup.performance,
            @"Make each task release everything but the library when it finishes, so the next one reloads " +
            @"what it needs from disk, as an HPC chain does.");

        /// <summary>
        /// DIAGNOSTIC. <c>OSPREY_DROP_BETWEEN_TASKS=1</c> makes each task release every byproduct
        /// but the library when it finishes, so the next task reloads what it needs from disk -
        /// the dataflow an HPC chain gets for free from process boundaries. Default OFF; the
        /// experiment reverts as a unit. See <c>PipelineContext.DropAllButLibrary</c>.
        /// </summary>
        public static bool DropBetweenTasks { get; set; } = IsSetAndNotZero(ENV_DROP_BETWEEN_TASKS);

        private static readonly EnvVar ENV_STOP_AFTER_TASKS = new EnvVar(@"OSPREY_STOP_AFTER_TASKS", EnvVarGroup.harness,
            @"End the run cleanly, with exit code 0, once N tasks have run in it (a task skipped as " +
            @"current does not count). For resume tests. 0 or unset never stops.")
            { ValueExample = @"<N>" };

        /// <summary>
        /// DEVELOPER. <c>OSPREY_STOP_AFTER_TASKS=N</c> ends the run cleanly once N tasks have RUN in
        /// it - a task skipped because its outputs are current does not count - with exit code 0
        /// and a <c>[TASK] stop:</c> line. Run again and again, a run then advances exactly one task
        /// at a time, which is how a resume test shows that a re-run skips every task already done
        /// and recomputes none of it. Read on every access, so a command-line test can vary it;
        /// unset or 0 for no stop.
        /// </summary>
        public static int StopAfterTasks => ParseIntOrNull(ENV_STOP_AFTER_TASKS) ?? 0;

        private static readonly EnvVar ENV_SERIAL_WINDOW_READS = new EnvVar(@"OSPREY_SERIAL_WINDOW_READS", EnvVarGroup.performance,
            @"Read the spectra cache one isolation window block at a time in calibration and the " +
            @"second-pass re-score. 0 reads in parallel, the timing A/B arm.")
            { DefaultValue = @"1" };

        /// <summary>
        /// DIAGNOSTIC. Calibration and the Stage 6 re-score read a run's spectra cache one isolation
        /// window block at a time (<c>SpectraWindowIndex.LoadWindowSerialRead</c>), because both are
        /// often the first read of a cache that is no longer in the file cache. Default ON;
        /// <c>OSPREY_SERIAL_WINDOW_READS=0</c> makes those two read in parallel as they did before,
        /// the A/B arm for timing. Output is the same either way. A training export made later reads
        /// serially regardless.
        /// </summary>
        public static bool SerialWindowReads { get; set; } = IsNotZero(ENV_SERIAL_WINDOW_READS);

        private static readonly EnvVar ENV_SERIAL_READ_SCOPE = new EnvVar(@"OSPREY_SERIAL_READ_SCOPE", EnvVarGroup.performance,
            @"Whether the serial window reads take turns within each file or across every file in the " +
            @"process.")
            { Values = new[] { @"file", @"process" }, DefaultValue = @"file" };

        /// <summary>
        /// DIAGNOSTIC. <c>OSPREY_SERIAL_READ_SCOPE=process</c> makes the serial window reads take
        /// turns across every file in the process instead of within each file. Under
        /// --parallel-files the per-file default lets that many files' reads compete for one disk.
        /// It covers only those block reads, not mzML parsing, cache writes or parallel window reads.
        /// </summary>
        public static bool SerialReadsProcessWide { get; set; } =
            string.Equals(ENV_SERIAL_READ_SCOPE.Value?.Trim(), @"process", StringComparison.OrdinalIgnoreCase);

        private static readonly EnvVar ENV_READ_AHEAD = new EnvVar(@"OSPREY_READ_AHEAD", EnvVarGroup.performance,
            @"How many files' spectra the reader of input files without a .spectra.bin may hold beyond one per " +
            @"file lane, measured in the first file's size. 0 reads each file only when its lane asks for it.")
            { DefaultValue = @"0" };

        /// <summary>
        /// The reader of input files with no <c>.spectra.bin</c> (<c>SpectraPrefetcher</c>) reads them in
        /// order ahead of the lanes that score them, holding back while the resident spectra would exceed
        /// (lanes + this) times the first file's. Scoring frees each window as it scores it. The default
        /// of 0 reads a file only when its lane asks for it, because the per-run first-pass model already
        /// makes scoring the most memory-hungry stage; 1 reads the next file while the current one scores,
        /// a little faster for up to one more file's spectra resident.
        /// </summary>
        public static double ReadAhead { get; set; } = ParseDoubleOrNull(ENV_READ_AHEAD) ?? 0;

        private static readonly EnvVar ENV_READ_DEFER = new EnvVar(@"OSPREY_READ_DEFER", EnvVarGroup.performance,
            @"When the reader of input files without a .spectra.bin starts a file: 0 as soon as there is room " +
            @"for one spectrum, 1 once fewer files hold spectra than it may keep resident, 2 only when no " +
            @"lane is working on a file.")
            { Values = new[] { @"0", @"1", @"2" }, DefaultValue = @"0" };

        /// <summary>
        /// DIAGNOSTIC. When <c>SpectraPrefetcher</c> starts a file. <c>OSPREY_READ_DEFER=1</c> starts it
        /// only once fewer files hold spectra than its budget counts (lanes + <see cref="ReadAhead"/>),
        /// so with one lane the next file's read starts when the current file's scoring ends and runs
        /// while its model trains. <c>2</c> starts it only when no lane is working on a file, which
        /// with one lane is no reading ahead at all: the lane waits for the whole read. The default
        /// of 0 lets the next file fill the budget as scoring frees it, which keeps a whole file's
        /// spectra resident to the end of scoring. The A/B arms for memory and time.
        /// </summary>
        public static int ReadDeferMode { get; set; } = ParseIntOrNull(ENV_READ_DEFER) ?? 0;

        private static readonly EnvVar ENV_RESCORE_READ_AHEAD = new EnvVar(@"OSPREY_RESCORE_READ_AHEAD", EnvVarGroup.performance,
            @"OSPREY_READ_AHEAD for the second-pass re-score, when larger: how many files' spectra its reader of " +
            @"input files without a .spectra.bin may hold beyond one per file lane.")
            { DefaultValue = @"1" };

        /// <summary>
        /// <see cref="ReadAhead"/> for the second-pass re-score, when larger. The re-score takes a file's
        /// windows more than once, so it gives a file's spectra back only when its lane is done with the
        /// file; with one file per lane the next file's decode would not start until then, and the lane
        /// would wait for all of it. The re-score holds far less than scoring does (about 25 GB against
        /// 52 GB at 12 CHS files), so one more file's spectra there does not move a run's peak.
        /// </summary>
        public static double RescoreReadAhead { get; set; } = ParseDoubleOrNull(ENV_RESCORE_READ_AHEAD) ?? 1;

        private static readonly EnvVar ENV_READ_THREADS = new EnvVar(@"OSPREY_READ_THREADS", EnvVarGroup.performance,
            @"How many input files without a .spectra.bin are read at once. Unset, 1: two vendor files read " +
            @"at once from one spinning disk each took about three times as long as one.")
            { DefaultValue = @"1" };

        /// <summary>
        /// How many input files the reader of files with no <c>.spectra.bin</c> reads at once, each on
        /// its own thread; null for the default (<see cref="READ_THREADS_DEFAULT"/>).
        /// </summary>
        public static int? ReadThreads { get; set; } = ParseIntOrNull(ENV_READ_THREADS);

        /// <summary>
        /// Default for <see cref="ReadThreads"/>, for every format. Two Thermo files read at once from
        /// one spinning disk each took about 90 s against about 27 s for one read alone, so the second
        /// thread lost more than it gained (8 SEA-AD files, one lane: 42.5 min with one reader, 45.7
        /// with two). An mzML read has threads of its own (<see cref="MzmlDecodeThreads"/>) and is
        /// likewise bound by the disk: about 18 s for a 3.85 GiB file from a spinning disk.
        /// </summary>
        public const int READ_THREADS_DEFAULT = 1;

        /// <summary><see cref="ReadThreads"/>, or its default when unset.</summary>
        public static int ReadThreadsInEffect
        {
            get { return Math.Max(1, ReadThreads ?? READ_THREADS_DEFAULT); }
        }

        /// <summary>
        /// The log line naming the window-read switches when either is set, so a timing run records
        /// which arm it was; null at the defaults, leaving a default run's log unchanged.
        /// </summary>
        public static string DescribeWindowReads()
        {
            string readAhead = ReadAhead != 0 || RescoreReadAhead != 1 || ReadThreads.HasValue
                ? string.Format(CultureInfo.InvariantCulture,
                    @"; uncached inputs read {0} file(s) ahead of the lanes ({2} in the re-score) on {1} thread(s) " +
                    @"(OSPREY_READ_AHEAD, OSPREY_RESCORE_READ_AHEAD, OSPREY_READ_THREADS)",
                    ReadAhead, ReadThreads.HasValue ? ReadThreads.Value.ToString(CultureInfo.InvariantCulture) : @"default",
                    Math.Max(ReadAhead, RescoreReadAhead))
                : string.Empty;
            if (SerialWindowReads && !SerialReadsProcessWide && readAhead.Length == 0)
                return null;
            return string.Format(@"Window reads (DIAGNOSTIC): calibration and Stage 6 {0}; serial read lock {1}",
                SerialWindowReads ? @"serial" : @"parallel (OSPREY_SERIAL_WINDOW_READS=0)",
                SerialReadsProcessWide ? @"process-wide (OSPREY_SERIAL_READ_SCOPE=process)" : @"per file") + readAhead;
        }

        private static readonly EnvVar ENV_PICK_DUMP_CANDIDATES = new EnvVar(@"OSPREY_PICK_DUMP_CANDIDATES", EnvVarGroup.diagnostic,
            @"Write one row per candidate peak of every precursor scored in the first-pass search to a " +
            @"pick_candidates.tsv per input file, for training a pick model.");

        /// <summary>
        /// OSPREY_PICK_DUMP_CANDIDATES: when set to a non-empty / non-zero value, dump one
        /// row per CWT candidate peak of every precursor (targets AND decoys) scored in the
        /// first-pass main search to a per-input-file TSV
        /// (<c>&lt;work-dir&gt;\&lt;inputStem&gt;.pick_candidates.tsv</c>). The row carries the
        /// exact raw rank terms the picker computes (coelution, ln_intensity, rt_penalty,
        /// median_polish) plus the candidate bounds and whether it was the chosen peak, so a
        /// downstream trainer can learn a linear pick model (see <see cref="PickLdaModelPath"/>)
        /// on precisely those values. Default OFF: no per-candidate median polish is computed and
        /// no file is written, so the hot loop is byte-identical and pays nothing when unset.
        /// </summary>
        public static readonly bool PickDumpCandidates = IsSetAndNotZero(ENV_PICK_DUMP_CANDIDATES);

        private static readonly EnvVar ENV_PICK_LDA_MODEL = new EnvVar(@"OSPREY_PICK_LDA_MODEL", EnvVarGroup.behavior,
            @"Replace the built-in peak-pick model with the linear model in this JSON file.")
            { ValueExample = @"<path>" };

        /// <summary>
        /// OSPREY_PICK_LDA_MODEL: path to a JSON file with a frozen linear pick model. When set
        /// and the file exists, the CWT candidate rank score is REPLACED by
        ///   rank = w0*z(coelution) + w1*z(ln_intensity) + w2*z(rt_penalty) + w3*z(median_polish)
        /// where z(x_i) = (x_i - mean[i]) / scale[i], using the same four raw terms the dump
        /// (<see cref="PickDumpCandidates"/>) captures. The argmax selection and IEEE-754
        /// total-order tie-break are unchanged. Overrides the resolution-keyed default model.
        /// Loaded and cached once by <c>PickLdaModel</c>. JSON schema:
        ///   { "features": ["coelution","ln_intensity","rt_penalty","median_polish"],
        ///     "weights": [w0,w1,w2,w3], "means": [m0,m1,m2,m3], "scales": [s0,s1,s2,s3] }
        /// </summary>
        public static readonly string PickLdaModelPath = ENV_PICK_LDA_MODEL.Value;

        private static readonly EnvVar ENV_PICK_LDA = new EnvVar(@"OSPREY_PICK_LDA", EnvVarGroup.behavior,
            @"Pick peaks with the learned resolution-keyed linear model. 0 restores the legacy " +
            @"product-form pick.")
            { DefaultValue = @"1" };

        /// <summary>
        /// OSPREY_PICK_LDA: use the learned resolution-keyed linear peak-pick model (Stellar
        /// for unit, Astral for HRAM). DEFAULT ON; set OSPREY_PICK_LDA=0 for the legacy pure
        /// product-form pick (coelution * rt_penalty * ln_intensity, no median-polish factor).
        /// Precedence in the picker:
        ///   1. OSPREY_PICK_LDA_MODEL set -> that model (test override);
        ///   2. else OSPREY_PICK_LDA != 0 (default) -> the hardcoded resolution-keyed model;
        ///   3. else (OSPREY_PICK_LDA=0) -> the legacy product pick.
        ///
        /// The default moved to the learned model with the #4484 golden re-baseline. An
        /// additive rank over standardized terms is the same direction Skyline's
        /// LegacyScoringModel took, and it is unlikely that a three-way product of terms whose
        /// combination in log space was never established is the end state. Measured effect on
        /// the discovery set is SMALL and its sign is not stable per cohort (seven A/B cells
        /// spanning -3.5% to +1.8% at matched true FDP), so do NOT expect a sensitivity gain
        /// from this and do NOT read a single validation run as evidence either way - the pick
        /// relocates ~44% of contested peaks and moves discoveries by about 1%. The =0 opt-out
        /// is kept precisely so the two stay comparable.
        /// </summary>
        public static readonly bool PickLda = IsNotZero(ENV_PICK_LDA);

        private static readonly EnvVar ENV_SCAN_MAJOR_PREFILTER = new EnvVar(@"OSPREY_SCAN_MAJOR_PREFILTER", EnvVarGroup.performance,
            @"Evaluate the first-pass signal prefilter for all of a window's candidates scan by scan. 0 " +
            @"restores the candidate-by-candidate loop, the timing A/B arm.")
            { DefaultValue = @"1" };

        /// <summary>
        /// OSPREY_SCAN_MAJOR_PREFILTER: evaluate the first-pass signal prefilter for all of a
        /// window's candidates at once, scan by scan, so each spectrum is visited once while its
        /// arrays are in cache. DEFAULT ON; set OSPREY_SCAN_MAJOR_PREFILTER=0 for the original
        /// candidate-by-candidate loop, the A/B arm for timing. Output is the same either way:
        /// the prefilter verdict is a pure function of the candidate, its scan range and the
        /// spectra.
        /// </summary>
        public static readonly bool ScanMajorPrefilter = IsNotZero(ENV_SCAN_MAJOR_PREFILTER);

        private static readonly EnvVar ENV_SCAN_MAJOR_XIC = new EnvVar(@"OSPREY_SCAN_MAJOR_XIC", EnvVarGroup.performance,
            @"Extract the fragment XICs of prefiltered candidates scan by scan, a block at a time. 0 " +
            @"restores candidate-by-candidate extraction, the timing A/B arm.")
            { DefaultValue = @"1" };

        /// <summary>
        /// OSPREY_SCAN_MAJOR_XIC: extract the fragment XICs of the candidates that pass the
        /// scan-major prefilter scan by scan too, a block of candidates at a time, instead of
        /// one candidate's whole scan range after another. DEFAULT ON (takes effect only with
        /// <see cref="ScanMajorPrefilter"/>); set OSPREY_SCAN_MAJOR_XIC=0 for the
        /// candidate-by-candidate extraction, the A/B arm for timing. Output is the same either
        /// way: each XIC value comes from the same peak lookup in the same spectrum.
        /// </summary>
        public static readonly bool ScanMajorXic = IsNotZero(ENV_SCAN_MAJOR_XIC);

        private static readonly EnvVar ENV_SCAN_MAJOR_CAL_PREFILTER = new EnvVar(@"OSPREY_SCAN_MAJOR_CAL_PREFILTER", EnvVarGroup.performance,
            @"Evaluate the calibration top-6 fragment prefilter for all of a window's entries scan by " +
            @"scan. 0 restores the entry-by-entry loop, the timing A/B arm.")
            { DefaultValue = @"1" };

        /// <summary>
        /// OSPREY_SCAN_MAJOR_CAL_PREFILTER: evaluate the calibration top-6 fragment prefilter
        /// for all of a window's calibration entries at once, scan by scan, so each spectrum is
        /// visited once while its arrays are in cache. DEFAULT ON; set
        /// OSPREY_SCAN_MAJOR_CAL_PREFILTER=0 for the original entry-by-entry loop, the A/B arm
        /// for timing. Output is the same either way: each entry gets the same candidate spectra
        /// in the same order.
        /// </summary>
        public static readonly bool ScanMajorCalPrefilter = IsNotZero(ENV_SCAN_MAJOR_CAL_PREFILTER);

        /// <summary>
        /// The log line naming the OSPREY_SCAN_MAJOR_* switches set to 0, so a timing run records
        /// which arm it was; null at the defaults, leaving a default run's log unchanged.
        /// </summary>
        public static string DescribeScanMajorSwitches()
        {
            var off = new List<string>();
            if (!ScanMajorPrefilter)
                off.Add(@"OSPREY_SCAN_MAJOR_PREFILTER=0");
            if (!ScanMajorXic)
                off.Add(@"OSPREY_SCAN_MAJOR_XIC=0");
            if (!ScanMajorCalPrefilter)
                off.Add(@"OSPREY_SCAN_MAJOR_CAL_PREFILTER=0");
            if (off.Count == 0)
                return null;
            return string.Format(@"Scan-major passes (DIAGNOSTIC): candidate-major for {0}",
                string.Join(@", ", off));
        }

        /// <summary>The <see cref="FdrModel"/> spelling of the linear SVM, the legacy default. Accepted so a
        /// sweep script can name both arms explicitly rather than unsetting the variable for
        /// one of them.</summary>
        public const string FDR_MODEL_SVM = @"svm";

        /// <summary>The <see cref="FdrModel"/> value that selects gradient-boosted trees.</summary>
        public const string FDR_MODEL_GBDT = @"gbdt";

        private static readonly EnvVar ENV_FDR_MODEL = new EnvVar(@"OSPREY_FDR_MODEL", EnvVarGroup.behavior,
            @"The first-pass classifier: the linear SVM, or gradient-boosted trees (C# only).")
            { Values = new[] { @"svm", @"gbdt" }, DefaultValue = @"gbdt" };

        /// <summary>
        /// OSPREY_FDR_MODEL: the classifier first-pass Percolator trains, in place of the
        /// resolution's default (gbdt at both resolutions).
        /// <see cref="FDR_MODEL_SVM"/> selects the linear SVM;
        /// <see cref="FDR_MODEL_GBDT"/> selects gradient-boosted trees. Case-insensitive and
        /// trimmed, like the other OSPREY_* selectors. An unrecognized value is a startup ERROR
        /// (<see cref="FdrModelError"/>), never a fallback: a run that asked for trees and
        /// silently trained the SVM is the #4491 failure over again.
        ///
        /// <para>GBDT is the HRAM default since the #4950 features, some of which a linear SVM
        /// cannot use well: with them it found more precursors on SEA-AD Astral than the SVM. It is
        /// the unit-resolution default too since the regression Stellar entrapment data showed the
        /// same, with protein-best and the default feature set.</para>
        ///
        /// <para>An environment variable rather than a command-line argument because it is a
        /// developer lever, not a product setting: it replaced <c>--fdr-method</c>, which was
        /// removed with no alias (#4543). Read once at process start and carried in-process as
        /// <see cref="OspreyConfig.FdrClassifier"/>, which the command-line parse sets from it; a test
        /// that runs the whole pipeline sets this instead. The
        /// trees and every <c>OSPREY_GBT_*</c> setting key the FirstPassFDR, PerFileRescoring
        /// and SecondPassFDR validity keys (<c>PercolatorEngine.GbdtValidityKeySuffix</c>); the
        /// SVM adds nothing to them.</para>
        ///
        /// <para>Null when unset (or unrecognized, which Program refuses): the resolution's
        /// <see cref="ResolutionDefaults"/> then choose the classifier.</para>
        /// </summary>
        public static FdrClassifier? FdrModel { get; internal set; } =
            string.IsNullOrWhiteSpace(ENV_FDR_MODEL.Value) ? null : ParseFdrModel(ENV_FDR_MODEL.Value);

        /// <summary>The startup error for an unrecognized OSPREY_FDR_MODEL, or null when the
        /// value is usable. Program startup ABORTS on it, like
        /// <see cref="Pass2QValueUnrecognized"/>, and at startup rather than at Stage 5 so a
        /// typo costs seconds instead of Stages 1-4.</summary>
        public static readonly string FdrModelError =
            DescribeUnrecognizedFdrModel(ENV_FDR_MODEL.Value);

        /// <summary>
        /// The classifier an OSPREY_FDR_MODEL value selects, or null when the value is not
        /// recognized. Unset, empty and whitespace parse as the linear SVM, but
        /// <see cref="FdrModel"/> never parses them: unset leaves the classifier to the
        /// resolution's defaults. Public so the parse can be tested; the
        /// environment itself is read once, into <see cref="FdrModel"/>.
        /// </summary>
        public static FdrClassifier? ParseFdrModel(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return FdrClassifier.LinearSvm;
            string v = raw.Trim().ToLowerInvariant();
            if (v == FDR_MODEL_SVM)
                return FdrClassifier.LinearSvm;
            if (v == FDR_MODEL_GBDT)
                return FdrClassifier.Gbdt;
            return null;
        }

        /// <summary>
        /// The operator-actionable error for an OSPREY_FDR_MODEL value
        /// <see cref="ParseFdrModel"/> does not recognize, or null when it does. Names the
        /// value as given, so a shell-quoted or misspelled value is not mistaken for an unset one.
        /// </summary>
        public static string DescribeUnrecognizedFdrModel(string raw)
        {
            if (ParseFdrModel(raw).HasValue)
                return null;
            return string.Format(
                @"OSPREY_FDR_MODEL='{0}' is not a recognized classifier. Recognized: '{1}' (the " +
                @"linear SVM) and '{2}' (gradient-boosted trees, " +
                @"the default). Unset it for the default.",
                raw, FDR_MODEL_SVM, FDR_MODEL_GBDT);
        }

        /// <summary>
        /// The run-log line naming the classifier when it is NOT the default, or null for the
        /// linear SVM, whose log is unchanged. Logged at startup rather than at Stage 5 because
        /// FirstPassFDR does not run on a resume or on <c>--task SecondPassFDR</c>, and those
        /// runs score with the model too.
        /// </summary>
        public static string DescribeFdrModel(FdrClassifier fdrClassifier)
        {
            if (fdrClassifier != FdrClassifier.Gbdt)
                return null;
            return string.Format(
                @"FDR model: {0} - gradient-boosted trees " +
                @"replace the linear SVM in first-pass Percolator", FDR_MODEL_GBDT);
        }

        private static readonly EnvVar ENV_GBT_MAX_ITERATIONS = new EnvVar(@"OSPREY_GBT_MAX_ITERATIONS", EnvVarGroup.behavior,
            @"Semi-supervised training iterations for the gradient-boosted trees. 0 or unset uses the " +
            @"default.")
            { ValueExample = @"<N>", DefaultValue = @"30" };

        /// <summary>
        /// Semi-supervised training iterations for <c>OSPREY_FDR_MODEL=gbdt</c>
        /// (OSPREY_GBT_MAX_ITERATIONS); 0/unset uses <see cref="GBT_MAX_ITERATIONS_DEFAULT"/>.
        /// Tree-only: the linear SVM keeps its own fixed 10 and is untouched by this.
        ///
        /// Exists because the two classifiers converge at very different rates. On Stellar
        /// the SVM plateaus by iteration 4 and early-stops, while the trees were still
        /// improving monotonically (0.7 -> 1.2% of training targets at 1% FDR) when they
        /// hit the shared cap of 10 -- i.e. the cap was binding on the trees, so their
        /// reported discrimination may understate the model rather than measure it. Raising
        /// it costs nothing when it is not binding: the existing
        /// stop-after-N-non-improving-iterations rule (<see cref="GbtPatience"/>, 2 by default)
        /// still ends training on convergence.
        /// </summary>
        public static readonly int GbtMaxIterations = ResolveGbtMaxIterations();

        /// <summary>Default for <see cref="GbtMaxIterations"/>. Well above the SVM's 10 so
        /// convergence (not the cap) ends tree training, while still bounding a pathological
        /// run: each iteration retrains the full ensemble on the &lt;= MaxTrainSize subsample.</summary>
        public const int GBT_MAX_ITERATIONS_DEFAULT = 30;

        private static int ResolveGbtMaxIterations()
        {
            int v = ParseIntOrZero(ENV_GBT_MAX_ITERATIONS);
            return v > 0 ? v : GBT_MAX_ITERATIONS_DEFAULT;
        }

        private static readonly EnvVar ENV_GBT_GAMMA = new EnvVar(@"OSPREY_GBT_GAMMA", EnvVarGroup.behavior,
            @"Gradient-boosted trees: the minimum split gain to keep a split.")
            { ValueExample = @"<x>", DefaultValue = @"0" };
        private static readonly EnvVar ENV_GBT_LAMBDA = new EnvVar(@"OSPREY_GBT_LAMBDA", EnvVarGroup.behavior,
            @"Gradient-boosted trees: the L2 leaf-weight penalty.")
            { ValueExample = @"<x>", DefaultValue = @"1" };
        private static readonly EnvVar ENV_GBT_ALPHA = new EnvVar(@"OSPREY_GBT_ALPHA", EnvVarGroup.behavior,
            @"Gradient-boosted trees: the L1 leaf-weight penalty.")
            { ValueExample = @"<x>", DefaultValue = @"0" };
        private static readonly EnvVar ENV_GBT_MAX_DEPTH = new EnvVar(@"OSPREY_GBT_MAX_DEPTH", EnvVarGroup.behavior,
            @"Gradient-boosted trees: the tree depth.")
            { ValueExample = @"<N>", DefaultValue = @"6" };
        private static readonly EnvVar ENV_GBT_N_TREES = new EnvVar(@"OSPREY_GBT_N_TREES", EnvVarGroup.behavior,
            @"Gradient-boosted trees: boosting rounds per model.")
            { ValueExample = @"<N>", DefaultValue = @"200" };
        private static readonly EnvVar ENV_GBT_MIN_CHILD_WEIGHT = new EnvVar(@"OSPREY_GBT_MIN_CHILD_WEIGHT", EnvVarGroup.behavior,
            @"Gradient-boosted trees: the minimum summed child hessian.")
            { ValueExample = @"<x>", DefaultValue = @"1" };
        private static readonly EnvVar ENV_GBT_LEARNING_RATE = new EnvVar(@"OSPREY_GBT_LEARNING_RATE", EnvVarGroup.behavior,
            @"Gradient-boosted trees: the shrinkage.")
            { ValueExample = @"<x>", DefaultValue = @"0.1" };
        private static readonly EnvVar ENV_GBT_SUBSAMPLE = new EnvVar(@"OSPREY_GBT_SUBSAMPLE", EnvVarGroup.behavior,
            @"Gradient-boosted trees: the row subsample per tree.")
            { ValueExample = @"<x>", DefaultValue = @"0.8" };
        private static readonly EnvVar ENV_GBT_COLSAMPLE = new EnvVar(@"OSPREY_GBT_COLSAMPLE", EnvVarGroup.behavior,
            @"Gradient-boosted trees: the feature subsample per tree.")
            { ValueExample = @"<x>", DefaultValue = @"0.8" };

        /// <summary>Optional overrides for the gradient-boosted-trees hyper-parameters
        /// (<c>OSPREY_FDR_MODEL=gbdt</c>), so a regularization / capacity sweep runs from
        /// env vars without a recompile per setting. Each is null when its var is unset,
        /// leaving the validated <c>GbtParams</c> default in place; applied in
        /// <c>BuildProjectionPercolatorConfig</c>. Tree-only -- the linear SVM ignores them.
        ///   OSPREY_GBT_GAMMA            min split gain to keep a split   (default 0, off)
        ///   OSPREY_GBT_LAMBDA           L2 leaf-weight penalty           (default 1)
        ///   OSPREY_GBT_ALPHA            L1 leaf-weight penalty           (default 0, off)
        ///   OSPREY_GBT_MAX_DEPTH        tree depth                       (default 6)
        ///   OSPREY_GBT_N_TREES          boosting rounds per model        (default 200)
        ///   OSPREY_GBT_MIN_CHILD_WEIGHT min summed child hessian         (default 1)
        ///   OSPREY_GBT_LEARNING_RATE    shrinkage                        (default 0.1)
        ///   OSPREY_GBT_SUBSAMPLE        row subsample per tree           (default 0.8)
        ///   OSPREY_GBT_COLSAMPLE        feature subsample per tree       (default 0.8)
        /// The chosen values are echoed to the run log (the "Gradient-boosted trees: ..."
        /// line) so each sweep point records exactly what it ran with.</summary>
        public static readonly double? GbtGamma = ParseDoubleOrNull(ENV_GBT_GAMMA);
        public static readonly double? GbtRegLambda = ParseDoubleOrNull(ENV_GBT_LAMBDA);
        public static readonly double? GbtRegAlpha = ParseDoubleOrNull(ENV_GBT_ALPHA);
        public static readonly int? GbtMaxDepth = ParseIntOrNull(ENV_GBT_MAX_DEPTH);
        public static readonly int? GbtNTrees = ParseIntOrNull(ENV_GBT_N_TREES);
        public static readonly double? GbtMinChildWeight = ParseDoubleOrNull(ENV_GBT_MIN_CHILD_WEIGHT);
        public static readonly double? GbtLearningRate = ParseDoubleOrNull(ENV_GBT_LEARNING_RATE);
        public static readonly double? GbtSubsample = ParseDoubleOrNull(ENV_GBT_SUBSAMPLE);
        public static readonly double? GbtColSample = ParseDoubleOrNull(ENV_GBT_COLSAMPLE);

        private static readonly EnvVar ENV_MAX_TRAIN_SIZE = new EnvVar(@"OSPREY_MAX_TRAIN_SIZE", EnvVarGroup.behavior,
            @"The cap on first-pass training rows.")
            { ValueExample = @"<N>", DefaultValue = @"300000" };

        /// <summary>Optional override for <c>PercolatorConfig.MaxTrainSize</c> -- the
        /// Percolator-3.0 peptide-grouped training-subsample cap (default 300000). Set via
        /// OSPREY_MAX_TRAIN_SIZE. Raising it feeds the classifier more real rows (the cap is
        /// binding when the deduped population exceeds it) at the cost of memory + training
        /// time. Null when unset -- keeps the 300k default.</summary>
        public static readonly int? MaxTrainSizeOverride = ParseIntOrNull(ENV_MAX_TRAIN_SIZE);

        /// <summary>
        /// The default first-pass SVM C-selection tolerance: the grid search keeps the most
        /// regularized C whose inner-CV passing count is within this fraction of the best
        /// (see <c>PercolatorConfig.CSelectionTolerance</c>).
        /// </summary>
        public const double DEFAULT_SVM_C_SELECTION_TOLERANCE = 0.01;

        private static readonly EnvVar ENV_SVM_C_TOLERANCE = new EnvVar(@"OSPREY_SVM_C_TOLERANCE", EnvVarGroup.behavior,
            @"First-pass SVM C selection: keep the most regularized C within this fraction of the best " +
            @"inner-CV count, a number in [0, 1). 0 is the strict maximum Rust osprey used before 1%.")
            { ValueExample = @"<x>", DefaultValue = @"0.01" };

        /// <summary>OSPREY_SVM_C_TOLERANCE exactly as set, or null when unset: an override for
        /// <see cref="DEFAULT_SVM_C_SELECTION_TOLERANCE"/>, a number in [0, 1). 0 restores the
        /// strict maximum (the pre-#4703 rule), for A/B work. Rust has used the same 1% default
        /// since maccoss/osprey#69, with no opt-out.</summary>
        public static readonly string SvmCSelectionToleranceSetting =
            ENV_SVM_C_TOLERANCE.Value;

        /// <summary>True when OSPREY_SVM_C_TOLERANCE is set to anything but a number in [0, 1)
        /// (<c>0,01</c>, <c>1%</c>, a quoted <c>"0"</c> from cmd.exe's <c>set</c>). Program
        /// startup ABORTS on this rather than falling back: the fallback would train under the
        /// default rule and key its directories as the default, so a parity or A/B arm would
        /// report the default arm's numbers under its own name.</summary>
        public static readonly bool SvmCSelectionToleranceUnrecognized =
            !string.IsNullOrEmpty(SvmCSelectionToleranceSetting) &&
            !ParseSvmCSelectionTolerance(SvmCSelectionToleranceSetting).HasValue;

        /// <summary>The first-pass SVM C-selection tolerance in effect.</summary>
        public static readonly double SvmCSelectionTolerance =
            ParseSvmCSelectionTolerance(SvmCSelectionToleranceSetting) ?? DEFAULT_SVM_C_SELECTION_TOLERANCE;

        private static readonly EnvVar ENV_GBT_OOF = new EnvVar(@"OSPREY_GBT_OOF", EnvVarGroup.behavior,
            @"Experiment, gbdt first pass only: 1 scores each training row with only the fold model that held " +
            @"it out, instead of the mean of every fold model, two of which trained on it. Changes the validity " +
            @"key. A resumed first pass retrains rather than adopt the saved model. " +
            @"Second-pass rescoring still scores training rows with the fold mean. On by default; " +
            @"0 turns it off.")
            { Values = new[] { @"0", @"1" } };

        private static readonly EnvVar ENV_XIC_FRAGMENTS = new EnvVar(@"OSPREY_XIC_FRAGMENTS", EnvVarGroup.behavior,
            @"Experiment: how many of a candidate's most intense library fragments get XICs (CWT " +
            @"peak detection, coelution, peak-shape and median-polish features). Calibration and " +
            @"the 2-of-top-6 prefilter keep 6. A whole number from 2 to 20.")
            { ValueExample = @"<2-20>", DefaultValue = @"12 for HRAM data, 6 at unit resolution" };

        /// <summary>
        /// OSPREY_XIC_FRAGMENTS (<see cref="ScoringSettings.XicFragments"/>): null when unset, for the
        /// resolution's default. A value that is not a whole number from 2 to 20 throws, so an arm can
        /// never run under the default while named for another count.
        /// </summary>
        public static readonly int? XicFragments = ParseXicFragments(
            ENV_XIC_FRAGMENTS.Value);

        /// <summary>The XIC count before it defaulted by resolution, and still the unit-resolution one.</summary>
        public const int DEFAULT_XIC_FRAGMENTS = 6;

        private const int MIN_XIC_FRAGMENTS = 2;
        private const int MAX_XIC_FRAGMENTS = 20;

        /// <summary>
        /// The run-log line naming every setting that defaults by resolution or is chosen by a developer
        /// variable, with the value the search uses, and what set each one that is not its default. The
        /// defaults moved with the resolution and again in 2026-11, so the log is the one record of what
        /// a run searched with; a warm resume, which skips the stages that would show it, logs it too.
        /// </summary>
        public static string DescribeSearchSettings(OspreyConfig config)
        {
            var scoring = config.Scoring;
            var given = new List<string>();
            foreach (var envVar in new[]
                     {
                         ENV_FDR_MODEL, ENV_XIC_FRAGMENTS, ENV_CORR_FRAGMENT_TOLERANCE, ENV_REF_XIC, ENV_LOCAL_RT_TOLERANCE,
                         ENV_TC_HALF_WINDOW, ENV_GBT_OOF, ENV_MIN_RT_TOLERANCE, ENV_LOESS_BANDWIDTH, ENV_PASS2_QVALUE, ENV_RECON_REFIT, ENV_PEP_FORMULA,
                         ENV_PROTEIN_BONUS_WEIGHT, ENV_PROTEIN_BONUS_SET_Q
                     })
            {
                if (envVar.IsSet)
                    given.Add(envVar.Name + @"=" + envVar.Value.Trim());
            }
            if (config.ProteinBoostGiven)
                given.Add(OspreyArgNames.Text(OspreyArgNames.PROTEIN_BOOST));
            if (config.ProteinBonusLevelGiven)
                given.Add(OspreyArgNames.Text(OspreyArgNames.PROTEIN_BONUS));
            var ic = CultureInfo.InvariantCulture;
            return string.Format(ic,
                @"Search settings: classifier {0}, protein boost {1}, XIC fragments {2}, correlation tolerance {3}, " +
                @"reference XIC {4}, local RT tolerance {5}, tc half window {6} min, gbdt out-of-fold {7}, " +
                @"RT tolerance floor {8} min, LOESS bandwidth {9}, reconciliation refit {10}, PEP {11} ({12})",
                config.FdrClassifier == FdrClassifier.Gbdt ? @"gbdt" : @"svm",
                config.ProteinBoost,
                scoring.XicFragments,
                scoring.CorrFragmentTolerancePpm.HasValue ? scoring.CorrFragmentTolerancePpm.Value.ToString(ic) + @" ppm" : @"off",
                scoring.RefXicByCorrelation ? @"corr" : @"intensity",
                scoring.LocalRtToleranceNeighbors.HasValue ? scoring.LocalRtToleranceNeighbors.Value.ToString(ic) + @" neighbors" : @"off",
                (scoring.TcHalfWindowMinutes ?? LEGACY_TC_HALF_WINDOW_MINUTES).ToString(ic),
                OnOff(scoring.GbtOutOfFold),
                config.RtCalibration.MinRtTolerance.ToString(ic),
                config.RtCalibration.LoessBandwidth.ToString(ic),
                OnOff(!ReconciliationRefitOff),
                PepRatioForm ? PEP_FORMULA_RATIO : PEP_FORMULA_MIXTURE,
                given.Count == 0
                    ? string.Format(ic, @"the defaults for {0} data", config.ResolutionMode)
                    : @"defaults, except " + string.Join(@", ", given));
        }

        private static string OnOff(bool on)
        {
            return on ? @"on" : @"off";
        }

        /// <summary>
        /// <paramref name="defaults"/> with each setting a developer variable sets replaced by the
        /// variable's value: OSPREY_XIC_FRAGMENTS, OSPREY_CORR_FRAGMENT_TOLERANCE and
        /// OSPREY_LOCAL_RT_TOLERANCE (off turns either off), OSPREY_REF_XIC, OSPREY_TC_HALF_WINDOW
        /// and OSPREY_GBT_OOF. <see cref="OspreyConfig"/> calls it whenever it takes a resolution's
        /// defaults, so a set variable overrides the default as a command-line option does, and
        /// the search reads the result from <see cref="OspreyConfig.Scoring"/>.
        /// </summary>
        public static ScoringSettings OverrideScoringSettings(ScoringSettings defaults)
        {
            return new ScoringSettings(
                XicFragments ?? defaults.XicFragments,
                IsOffValue(ENV_CORR_FRAGMENT_TOLERANCE.Value) ? null : CorrFragmentToleranceSetting ?? defaults.CorrFragmentTolerancePpm,
                RefXicByCorrelationSetting ?? defaults.RefXicByCorrelation,
                IsOffValue(ENV_LOCAL_RT_TOLERANCE.Value) ? null : LocalRtToleranceSetting ?? defaults.LocalRtToleranceNeighbors,
                TcHalfWindowSetting ?? defaults.TcHalfWindowMinutes,
                GbtOutOfFoldSetting ?? defaults.GbtOutOfFold);
        }

        private static readonly EnvVar ENV_FEATURE_MASK = new EnvVar(@"OSPREY_FEATURE_MASK", EnvVarGroup.behavior,
            @"Research switch: the PIN features hidden from the FDR classifier, as comma-separated " +
            @"feature names, or none to mask nothing. Set, it overrides " +
            OspreyArgNames.Text(OspreyArgNames.FEATURE_SET) + @"; unset, the " +
            @"feature set decides (default unless the command line chose another). An unknown name " +
            @"stops the search at startup.")
            { ValueExample = @"none|<name>,<name>..." };

        /// <summary>
        /// OSPREY_FEATURE_MASK: the PIN features to hide from the FDR classifier (left out of the
        /// vectors the FDR stage loads, so the classifier never sees them), as comma-separated feature
        /// names, or <c>none</c> to mask nothing. A research route: set, it overrides the feature set
        /// (<see cref="OspreyConfig.FeatureSet"/>, <c>--feature-set</c>); null when unset, and the
        /// feature set decides what is masked. Scoring computes the feature families the classifier
        /// uses a feature of and records only the features it uses (and the 21 core features always),
        /// so arms share their per-file scores only when they record the same columns - see
        /// <see cref="RecordAllFeatures"/>. An unknown name stops the search at startup.
        /// </summary>
        public static readonly string[] FeatureMask = ParseFeatureMask(
            ENV_FEATURE_MASK.Value);

        /// <summary>The OSPREY_FEATURE_MASK value that masks nothing.</summary>
        public const string FEATURE_MASK_NONE = @"none";

        private static readonly EnvVar ENV_RECORD_ALL_FEATURES = new EnvVar(@"OSPREY_RECORD_ALL_FEATURES", EnvVarGroup.performance,
            @"Developer and research switch: scoring computes and records every PIN feature in " +
            @"the scores parquet, whatever the mask hides, so masks can be compared on the FDR " +
            @"stage alone. Unset records only what the FDR stage reads. Keyed into the scoring " +
            @"and rescoring validity keys.");

        /// <summary>
        /// OSPREY_RECORD_ALL_FEATURES=1 (developer and research switch, not for release use): Stage 4
        /// computes every PIN feature and records it in the scores parquet, whatever the feature set
        /// or the mask hides from the classifier. Unset, scoring computes only the families of the
        /// features the FDR stage will read and records only those features
        /// (<c>PinFeatureMask.IsRecorded</c>). Recording everything once lets a researcher compare
        /// feature sets and masks on the FDR stage alone. Keyed into the per-file scoring and rescoring validity keys
        /// through the recorded-feature term, so a run that needs a feature its scores lack rescores.
        /// </summary>
        public static readonly bool RecordAllFeatures = ParseIntOrNull(ENV_RECORD_ALL_FEATURES) == 1;

        private static readonly EnvVar ENV_FDR_SEED = new EnvVar(@"OSPREY_FDR_SEED", EnvVarGroup.behavior,
            @"Experiment: the Percolator seed in place of 42 (fold split, training subsample, " +
            @"GBDT row and column sampling), to measure how much a comparison owes to the draw.")
            { ValueExample = @"<N>", DefaultValue = @"42" };

        /// <summary>
        /// OSPREY_FDR_SEED (experiment): the Percolator seed in place of 42 (fold split, training subsample, GBDT
        /// row and column sampling), to measure how much a feature-set comparison owes to the draw. Null when unset.
        /// </summary>
        public static readonly ulong? FdrSeed = ulong.TryParse(ENV_FDR_SEED.Value,
            NumberStyles.None, CultureInfo.InvariantCulture, out ulong seed) ? seed : null;

        private static readonly EnvVar ENV_FDR_TRAIN_FDR = new EnvVar(@"OSPREY_FDR_TRAIN_FDR", EnvVarGroup.behavior,
            @"Experiment: the q-value under which Percolator takes targets as training " +
            @"positives, in place of 0.01; 1 trains on every target. A number in (0, 1]; " +
            @"anything else stops the run. Keyed into the FDR validity keys.")
            { ValueExample = @"<q>", DefaultValue = @"0.01" };

        /// <summary>OSPREY_FDR_TRAIN_FDR exactly as set, or null when unset.</summary>
        public static readonly string FdrTrainFdrSetting = ENV_FDR_TRAIN_FDR.Value;

        /// <summary>True when OSPREY_FDR_TRAIN_FDR is set to anything but a number in (0, 1]. Program startup
        /// aborts on this rather than training under the default and keying the directories as the default.</summary>
        public static readonly bool FdrTrainFdrUnrecognized =
            !string.IsNullOrEmpty(FdrTrainFdrSetting) && !ParseFdrTrainFdr(FdrTrainFdrSetting).HasValue;

        /// <summary>
        /// OSPREY_FDR_TRAIN_FDR (experiment): the q-value under which Percolator takes targets as positives, in
        /// place of 0.01. 1 trains on every target against the decoys, as DIA-NN 1.7.12's neural network does.
        /// Keyed into the FDR validity keys when set. Null when unset or not a number in (0, 1].
        /// </summary>
        public static readonly double? FdrTrainFdr = ParseFdrTrainFdr(FdrTrainFdrSetting);

        private static readonly EnvVar ENV_NO_PREFILTER = new EnvVar(@"OSPREY_NO_PREFILTER", EnvVarGroup.behavior,
            @"Experiment: 1 turns off the coelution signal pre-filter, as the command-line switch " +
            @"does, for runners that cannot pass Osprey arguments. Enters the search identity.");

        /// <summary>
        /// OSPREY_NO_PREFILTER=1 (experiment): turns off the coelution signal pre-filter, as --no-prefilter does, for
        /// runners that cannot pass Osprey arguments. It enters the search identity, so every task keys on it.
        /// </summary>
        public static readonly bool NoPrefilter = ParseIntOrNull(ENV_NO_PREFILTER) == 1;

        private static readonly EnvVar ENV_LOESS_BANDWIDTH = new EnvVar(@"OSPREY_LOESS_BANDWIDTH", EnvVarGroup.behavior,
            @"Experiment: the RT calibration LOESS bandwidth (fraction of points per local fit) " +
            @"in place of the resolution's default. Enters the search identity.")
            { ValueExample = @"<fraction>", DefaultValue = @"0.10 for HRAM data, 0.3 at unit resolution" };

        /// <summary>
        /// OSPREY_LOESS_BANDWIDTH (experiment): the RT calibration LOESS bandwidth (fraction of points per local fit)
        /// in place of the resolution's default (<see cref="ResolutionDefaults.LoessBandwidth"/>), to let the curve follow a library whose RTs bend at the gradient end, as DIA-NN 1.7.12's
        /// 20-segment spline does. It enters the search identity, so every task keys on it. Null when unset.
        /// </summary>
        public static readonly double? LoessBandwidth = double.TryParse(ENV_LOESS_BANDWIDTH.Value,
            NumberStyles.Float, CultureInfo.InvariantCulture, out double loessBandwidth) ? loessBandwidth : null;

        private static readonly EnvVar ENV_MIN_RT_TOLERANCE = new EnvVar(@"OSPREY_MIN_RT_TOLERANCE", EnvVarGroup.behavior,
            @"Experiment: the RT search-window floor in minutes in place of the resolution's default. " +
            @"Enters the search identity.")
            { ValueExample = @"<minutes>", DefaultValue = @"1.0 for HRAM data, 0.5 at unit resolution" };

        /// <summary>
        /// OSPREY_MIN_RT_TOLERANCE (experiment): the RT search-window floor in minutes in place of the
        /// resolution's default (<see cref="ResolutionDefaults.MinRtTolerance"/>). It enters the search
        /// identity, so every task keys on it. Null when unset.
        /// </summary>
        public static readonly double? MinRtTolerance = double.TryParse(ENV_MIN_RT_TOLERANCE.Value,
            NumberStyles.Float, CultureInfo.InvariantCulture, out double minRtTolerance) ? minRtTolerance : null;

        private static readonly EnvVar ENV_TC_HALF_WINDOW = new EnvVar(@"OSPREY_TC_HALF_WINDOW", EnvVarGroup.behavior,
            @"Experiment: half-width in minutes of the window the tc_* time-correlation features " +
            @"correlate over, in place of the resolution's default. Keyed into every task.")
            { ValueExample = @"<minutes>", DefaultValue = @"0.40 for HRAM data, 0.15 at unit resolution", AcceptsValue = IsPositiveNumber };

        private static readonly EnvVar ENV_LOCAL_RT_TOLERANCE = new EnvVar(@"OSPREY_LOCAL_RT_TOLERANCE", EnvVarGroup.behavior,
            @"Experiment: widen the RT search window at each library RT from the residual spread of this " +
            @"many nearest calibration points. Keyed into every task. 15 by default for HRAM data; off turns it off.")
            { ValueExample = @"<N>|off", AcceptsValue = value => IsPositiveInt(value) || IsOffValue(value) };

        /// <summary>OSPREY_LOCAL_RT_TOLERANCE (<see cref="ScoringSettings.LocalRtToleranceNeighbors"/>): null when unset, off or not a positive integer.</summary>
        private static readonly int? LocalRtToleranceSetting = int.TryParse(ENV_LOCAL_RT_TOLERANCE.Value,
            NumberStyles.None, CultureInfo.InvariantCulture, out int localRtNeighbors) && localRtNeighbors > 0 ? localRtNeighbors : null;

        private static readonly EnvVar ENV_CORR_FRAGMENT_TOLERANCE = new EnvVar(@"OSPREY_CORR_FRAGMENT_TOLERANCE", EnvVarGroup.behavior,
            @"Experiment: a tolerance in ppm (at least the calibrated one) the correlation-shape features " +
            @"re-extract their fragment XICs with. Keyed into every task. 7 by default for HRAM data; off turns it off.")
            { ValueExample = @"<ppm>|off", AcceptsValue = value => IsOffValue(value) || IsNonNegativeNumber(value) };

        /// <summary>OSPREY_CORR_FRAGMENT_TOLERANCE (<see cref="ScoringSettings.CorrFragmentTolerancePpm"/>): null when unset or off.</summary>
        private static readonly double? CorrFragmentToleranceSetting = double.TryParse(ENV_CORR_FRAGMENT_TOLERANCE.Value,
            NumberStyles.Float, CultureInfo.InvariantCulture, out double corrFragTol) ? corrFragTol : null;

        private static readonly EnvVar ENV_REF_XIC = new EnvVar(@"OSPREY_REF_XIC", EnvVarGroup.behavior,
            @"Experiment: corr chooses the reference fragment XIC (apex scan, area, SNR, sharpness, MS1 " +
            @"reference) by agreement with the other fragments inside the chosen peak. Keyed into every task. " +
            @"corr by default for HRAM data; intensity keeps the most intense fragment.")
            { Values = new[] { @"corr", REF_XIC_INTENSITY } };

        private const string REF_XIC_INTENSITY = @"intensity";

        /// <summary>OSPREY_REF_XIC (<see cref="ScoringSettings.RefXicByCorrelation"/>): true for corr, false for intensity, null when unset.</summary>
        private static readonly bool? RefXicByCorrelationSetting = ParseRefXic(ENV_REF_XIC.Value);

        private static bool? ParseRefXic(string value)
        {
            if (string.Equals(value, @"corr", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(value, REF_XIC_INTENSITY, StringComparison.OrdinalIgnoreCase))
                return false;
            return null;
        }

        /// <summary>
        /// The tc_* half window when <see cref="ScoringSettings.TcHalfWindowMinutes"/> is null. A setting of exactly this
        /// value computes the legacy features, so it adds no validity-key term and adopts legacy outputs.
        /// </summary>
        public const double LEGACY_TC_HALF_WINDOW_MINUTES = 0.15;

        /// <summary>OSPREY_TC_HALF_WINDOW (<see cref="ScoringSettings.TcHalfWindowMinutes"/>): null when unset.</summary>
        private static readonly double? TcHalfWindowSetting = double.TryParse(ENV_TC_HALF_WINDOW.Value,
            NumberStyles.Float, CultureInfo.InvariantCulture, out double halfWindow) ? halfWindow : null;

        private static readonly EnvVar ENV_RECONCILIATION = new EnvVar(@"OSPREY_RECONCILIATION", EnvVarGroup.behavior,
            @"Experiment: symmetric-decoys builds a decoy's consensus RT only from its picks in " +
            @"the runs where its paired target's peptide qualified. Unset pools every pick.")
            { Values = new[] { RECONCILIATION_SYMMETRIC_DECOYS } };

        /// <summary>
        /// OSPREY_RECONCILIATION (experiment): <c>symmetric-decoys</c> builds a decoy's consensus RT
        /// only from its picks in the runs where its paired target's peptide qualified, as the
        /// target's consensus is built only from its qualifying runs. Unset, the decoy's consensus
        /// pools every pick. Any other value throws. (There is no <c>off</c>: with reconciliation
        /// disabled the first pass writes no reconciliation data and per-file rescoring cannot run.)
        /// </summary>
        public static readonly string ReconciliationMode = ParseReconciliationMode(
            ENV_RECONCILIATION.Value);

        /// <summary>True under OSPREY_RECONCILIATION=symmetric-decoys.</summary>
        public static bool ReconciliationSymmetricDecoys => ReconciliationMode == RECONCILIATION_SYMMETRIC_DECOYS;

        private const string RECONCILIATION_SYMMETRIC_DECOYS = @"symmetric-decoys";

        private static string ParseReconciliationMode(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;
            string mode = value.Trim().ToLowerInvariant();
            if (mode == RECONCILIATION_SYMMETRIC_DECOYS)
                return mode;
            throw new InvalidOperationException(string.Format(
                OspreyCoreResources.OspreyEnvironment_ParseSingleValueSwitch__0__must_be___1___or_unset__not___2___,
                @"OSPREY_RECONCILIATION", RECONCILIATION_SYMMETRIC_DECOYS, value));
        }

        private static readonly EnvVar ENV_RECON_REFIT = new EnvVar(@"OSPREY_RECON_REFIT", EnvVarGroup.behavior,
            @"Experiment: on refits each run's RT calibration on the cross-run consensus before " +
            @"reconciliation and gap-fill plan with it; off, the default, plans with each run's first-pass " +
            @"calibration. Keys the reconciliation and second-pass outputs.")
            { Values = new[] { RECON_REFIT_OFF, RECON_REFIT_ON }, DefaultValue = RECON_REFIT_OFF };

        /// <summary>
        /// OSPREY_RECON_REFIT (experiment): true, the default, skips the Stage 6 consensus refit, so each
        /// run is planned with its own first-pass RT calibration: under the transfer second pass the refit
        /// only re-picks peaks. <c>on</c> refits as builds before 2026-11 did. Any other value throws.
        /// </summary>
        public static bool ReconciliationRefitOff => ParseReconRefit(ENV_RECON_REFIT.Value);

        /// <summary>
        /// The validity-key term of <see cref="ReconciliationRefitOff"/> for the tasks whose output
        /// the refit reaches (PerFileRescoring, SecondPassFDR): <c>;reconrefit=off</c> without the refit,
        /// as runs that set OSPREY_RECON_REFIT=off before it was the default keyed, and empty with it,
        /// as every run before the variable existed keyed.
        /// </summary>
        public static string ReconRefitValidityKeySuffix()
        {
            return ReconRefitValidityKeySuffix(ReconciliationRefitOff);
        }

        /// <summary><see cref="ReconRefitValidityKeySuffix()"/> for an explicitly supplied setting.</summary>
        public static string ReconRefitValidityKeySuffix(bool refitOff)
        {
            return refitOff ? @";reconrefit=" + RECON_REFIT_OFF : string.Empty;
        }

        private const string RECON_REFIT_OFF = @"off";
        private const string RECON_REFIT_ON = @"on";

        private static bool ParseReconRefit(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return true;
            string v = value.Trim().ToLowerInvariant();
            if (v == RECON_REFIT_OFF)
                return true;
            if (v == RECON_REFIT_ON)
                return false;
            throw new InvalidOperationException(string.Format(
                OspreyCoreResources.OspreyEnvironment_ParseSingleValueSwitch__0__must_be___1___or_unset__not___2___,
                @"OSPREY_RECON_REFIT", RECON_REFIT_OFF + @"' or '" + RECON_REFIT_ON, value));
        }

        private static readonly EnvVar ENV_DUMP_RUN_PEP = new EnvVar(@"OSPREY_DUMP_RUN_PEP", EnvVarGroup.diagnostic,
            @"Experiment: a folder. The transfer second pass fits each run's PEP from its " +
            @"first-pass target-vs-paired-decoy winners and writes every survivor's class, " +
            @"score, run q and run PEP to <run>.run_pep.tsv there.")
            { ValueExample = @"<folder>" };

        /// <summary>
        /// OSPREY_DUMP_RUN_PEP (experiment): a folder. When set, the transfer second pass fits each
        /// run's posterior error probability from that run's first-pass target-vs-paired-decoy
        /// winners and writes, per run, every survivor's class (unchanged, moved, gap-fill), score,
        /// run q and run PEP to <c>&lt;run&gt;.run_pep.tsv</c> there. Null when unset: nothing is fitted.
        /// </summary>
        public static readonly string RunPepDumpDir = ParseRunPepDumpDir(
            ENV_DUMP_RUN_PEP.Value);

        private static readonly EnvVar ENV_PEP_FORMULA = new EnvVar(@"OSPREY_PEP_FORMULA", EnvVarGroup.behavior,
            @"Experiment: ratio, the default, estimates PEP as (D/T) fD(s) / fT(s); mixture estimates " +
            @"pi0 fD / (pi0 fD + (1 - pi0) fT), as builds before 2026-11 did, which overstates PEP by " +
            @"about 1 / (1 - pi0).")
            { Values = new[] { PEP_FORMULA_RATIO, PEP_FORMULA_MIXTURE }, DefaultValue = PEP_FORMULA_RATIO };

        /// <summary>
        /// True, the default: <c>PepEstimator</c> estimates PEP as (D/T) fD(s) / fT(s) - with paired
        /// competition the expected false target winners at a score equal the decoy winners there.
        /// OSPREY_PEP_FORMULA=mixture (experiment) estimates pi0 fD / (pi0 fD + (1 - pi0) fT) instead,
        /// which treats the density of ALL target winners (false and true) as the true-match density
        /// and so overstates PEP by about 1 / (1 - pi0); detections are the same. Any other value throws.
        /// </summary>
        public static readonly bool PepRatioForm = ParsePepFormula(ENV_PEP_FORMULA.Value);

        private const string PEP_FORMULA_RATIO = @"ratio";
        private const string PEP_FORMULA_MIXTURE = @"mixture";

        private static bool ParsePepFormula(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return true;
            if (string.Equals(value.Trim(), PEP_FORMULA_RATIO, StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(value.Trim(), PEP_FORMULA_MIXTURE, StringComparison.OrdinalIgnoreCase))
                return false;
            throw new InvalidOperationException(string.Format(
                OspreyCoreResources.OspreyEnvironment_ParseSingleValueSwitch__0__must_be___1___or_unset__not___2___,
                @"OSPREY_PEP_FORMULA", PEP_FORMULA_RATIO + @"' or '" + PEP_FORMULA_MIXTURE, value));
        }

        private static string[] ParseFeatureMask(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;
            if (string.Equals(value.Trim(), FEATURE_MASK_NONE, StringComparison.OrdinalIgnoreCase))
                return Array.Empty<string>();
            return value.Split(',').Select(name => name.Trim()).Where(name => name.Length > 0).ToArray();
        }

        private static string ParseRunPepDumpDir(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static int? ParseXicFragments(string value)
        {
            if (string.IsNullOrEmpty(value))
                return null;
            if (int.TryParse(value.Trim(), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int n) && n >= MIN_XIC_FRAGMENTS && n <= MAX_XIC_FRAGMENTS)
                return n;
            throw new InvalidOperationException(string.Format(
                OspreyCoreResources.OspreyEnvironment_ParseXicFragments__0__must_be_a_whole_number_from__1__to__2___not___3___,
                @"OSPREY_XIC_FRAGMENTS", MIN_XIC_FRAGMENTS, MAX_XIC_FRAGMENTS, value));
        }

        /// <summary>OSPREY_GBT_OOF (<see cref="ScoringSettings.GbtOutOfFold"/>): true for 1, false for 0, null when unset.</summary>
        private static readonly bool? GbtOutOfFoldSetting = ParseIntOrNull(ENV_GBT_OOF) is { } outOfFold ? outOfFold == 1 : null;

        private static readonly EnvVar ENV_GBT_PREFILTER_SIZE = new EnvVar(@"OSPREY_GBT_PREFILTER_SIZE", EnvVarGroup.behavior,
            @"Experiment, first pass, either classifier (the GBT_ prefix is historical): two-round training. Round 1 trains on the usual random " +
            @"subsample; its fold models score every best-per-precursor candidate, and round 2 retrains on " +
            @"the N rows of the best-scoring peptide groups. Changes the validity key. Loads the features of every candidate " +
            @"during training (about double the resident features). Ignored, with a warning, by the " +
            @"projection path. 0 is off. Unset, it is " + PROTEIN_BEST_PREFILTER_SIZE.ToString(CultureInfo.InvariantCulture) + @" with " +
            OspreyArgNames.PREFIX + OspreyArgNames.PROTEIN_BOOST + @" best, whose column needs round 2, and off otherwise.")
            { ValueExample = @"<N>" };

        /// <summary>
        /// OSPREY_GBT_PREFILTER_SIZE=N: two-round first-pass training, as set (0 when unset; the size a
        /// run trains with is <see cref="PrefilterSizeFor"/>, which defaults it for --protein-boost best). Round 1 trains as usual
        /// on the random MaxTrainSize subsample; its fold models then score every best-per-precursor candidate, and
        /// round 2 retrains on the N rows of the peptide groups that score best. Either classifier, the name
        /// notwithstanding; 0 when unset. Keyed through the classifier validity-key term
        /// (PercolatorEngine.GbdtValidityKeySuffix, which appends it for the SVM too), so a run with it never
        /// adopts outputs trained without it.
        /// Memory: the first pass then loads the features of every best-per-precursor candidate, not only the
        /// MaxTrainSize subsample - about candidates x features doubles resident during training. Read only
        /// by the streamed first pass; the projection path ignores it and logs a warning.
        /// </summary>
        public static int GbtPrefilterSize => Math.Max(0, ParseIntOrZero(ENV_GBT_PREFILTER_SIZE));

        private static readonly EnvVar ENV_GBT_PREFILTER_Q = new EnvVar(@"OSPREY_GBT_PREFILTER_Q", EnvVarGroup.behavior,
            @"Experiment, with OSPREY_GBT_PREFILTER_SIZE as a row cap: round 2 keeps every peptide group whose " +
            @"best round-1 score reaches the score where target-decoy competition on the round-1 scores reaches " +
            @"this q, instead of a fixed row count. A number in (0, 1]; anything else stops the run. Changes the validity key.")
            { ValueExample = @"<q>" };

        /// <summary>OSPREY_GBT_PREFILTER_Q exactly as set, or null when unset.</summary>
        public static readonly string GbtPrefilterQSetting = ENV_GBT_PREFILTER_Q.Value;

        /// <summary>
        /// OSPREY_GBT_PREFILTER_Q=q (experiment): round 2 of the two-round training
        /// (<see cref="GbtPrefilterSize"/>, which must also be set and becomes a row cap) keeps every peptide
        /// group whose best round-1 score reaches the score at which paired target-decoy competition on the
        /// round-1 scores reaches q, instead of a fixed row count - a cut that scales with the data. The
        /// selection only chooses training rows: every candidate is still scored and competed afterwards.
        /// Keyed through the gbdt validity-key term. Null when unset or not a number in (0, 1].
        /// </summary>
        public static readonly double? GbtPrefilterQ = ParseFdrTrainFdr(GbtPrefilterQSetting);

        /// <summary>True when OSPREY_GBT_PREFILTER_Q is set to anything but a number in (0, 1]; startup aborts.</summary>
        public static readonly bool GbtPrefilterQUnrecognized =
            !string.IsNullOrEmpty(GbtPrefilterQSetting) && !GbtPrefilterQ.HasValue;

        private static readonly EnvVar ENV_GBT_PREFILTER_LFDR = new EnvVar(@"OSPREY_GBT_PREFILTER_LFDR", EnvVarGroup.behavior,
            @"Experiment, with OSPREY_GBT_PREFILTER_SIZE as a row cap: round 2 keeps every peptide group down to " +
            @"the round-1 score where the local FDR (the windowed ratio of decoy to target competition winners) " +
            @"first exceeds this value. A number in (0, 1], not together with OSPREY_GBT_PREFILTER_Q; anything " +
            @"else stops the run. Changes the validity key.")
            { ValueExample = @"<f>" };

        /// <summary>OSPREY_GBT_PREFILTER_LFDR exactly as set, or null when unset.</summary>
        public static readonly string GbtPrefilterLocalFdrSetting = ENV_GBT_PREFILTER_LFDR.Value;

        /// <summary>
        /// OSPREY_GBT_PREFILTER_LFDR=f (experiment): like <see cref="GbtPrefilterQ"/>, but round 2 keeps every
        /// peptide group down to the round-1 score where the local FDR - the windowed ratio of decoy to target
        /// competition winners - first exceeds f, so the cut lands wherever targets and decoys stop separating.
        /// Keyed through the gbdt validity-key term. Null when unset or not a number in (0, 1].
        /// </summary>
        public static readonly double? GbtPrefilterLocalFdr = ParseFdrTrainFdr(GbtPrefilterLocalFdrSetting);

        /// <summary>True when OSPREY_GBT_PREFILTER_LFDR is set to anything but a number in (0, 1], or is set
        /// together with OSPREY_GBT_PREFILTER_Q; startup aborts.</summary>
        public static readonly bool GbtPrefilterLocalFdrUnrecognized =
            !string.IsNullOrEmpty(GbtPrefilterLocalFdrSetting) && (!GbtPrefilterLocalFdr.HasValue || GbtPrefilterQ.HasValue);

        private static readonly EnvVar ENV_GBT_PREFILTER_SAMPLE = new EnvVar(@"OSPREY_GBT_PREFILTER_SAMPLE", EnvVarGroup.behavior,
            @"Experiment: 1 makes round 2 take a seeded random sample of the eligible peptide groups (those at " +
            @"or above the OSPREY_GBT_PREFILTER_Q or _LFDR cut, or all of them) up to OSPREY_GBT_PREFILTER_SIZE " +
            @"rows, instead of the best-scoring ones. Changes the validity key.")
            { Values = new[] { @"0", @"1" }, DefaultValue = @"0" };

        /// <summary>
        /// OSPREY_GBT_PREFILTER_SAMPLE=1 (experiment): when the peptide groups eligible for round 2 of the
        /// two-round training (everything at or above the OSPREY_GBT_PREFILTER_Q / _LFDR cut, or every group
        /// without one) hold more rows than <see cref="GbtPrefilterSize"/>, round 2 takes a seeded random
        /// sample of those groups up to that cap instead of the best-scoring ones, so the cap bounds the
        /// training cost without dropping the low-confidence end of the eligible set. Keyed through the gbdt
        /// validity-key term.
        /// </summary>
        public static readonly bool GbtPrefilterSample = ParseIntOrNull(ENV_GBT_PREFILTER_SAMPLE) == 1;

        /// <summary>
        /// True when OSPREY_GBT_PREFILTER_Q, _LFDR or _SAMPLE is set while the run trains one round
        /// (<paramref name="size"/>, from <see cref="PrefilterSizeFor"/>, is 0); startup aborts. They only
        /// shape round 2 of the two-round training, so the run would be the one-round baseline under the
        /// baseline's validity key.
        /// </summary>
        public static bool PrefilterSwitchesWithoutSize(string qSetting, string localFdrSetting, bool sample, int size)
        {
            return size <= 0 && (!string.IsNullOrEmpty(qSetting) || !string.IsNullOrEmpty(localFdrSetting) || sample);
        }

        /// <summary>
        /// The round-2 row count of the two-round first-pass training with <c>--protein-boost best</c> and
        /// OSPREY_GBT_PREFILTER_SIZE unset: the column reaches the model only through round 2, and this
        /// is the size every protein-best experiment trained with.
        /// </summary>
        public const int PROTEIN_BEST_PREFILTER_SIZE = 200000;

        /// <summary>The validity-key and log spelling of the column's reduction: the top sibling.</summary>
        private const string PROTEIN_BEST_MAX = @"max";

        /// <summary>
        /// How many top sibling peptides the column reduces. Always the maximum: the mean-of-top-N
        /// arms the experiment also tried remain in <c>ProteinBestFeature.ComputeColumn</c>, but no
        /// setting selects them.
        /// </summary>
        public const int PROTEIN_BEST_TOP_N = 1;

        private static readonly EnvVar ENV_PROTEIN_BEST_SHUFFLE = new EnvVar(@"OSPREY_PROTEIN_BEST_SHUFFLE", EnvVarGroup.behavior,
            @"With " + OspreyArgNames.PREFIX + OspreyArgNames.PROTEIN_BOOST + @" best, the negative control: 1 permutes which " +
            @"peptide has which accessions, seeded, keeping every protein's peptide count. Changes the validity key.")
            { Values = new[] { @"0", @"1" }, DefaultValue = @"0" };

        /// <summary>OSPREY_PROTEIN_BEST_SHUFFLE=1: the negative control, accessions permuted among peptides.</summary>
        public static bool ProteinBestShuffle => ParseIntOrNull(ENV_PROTEIN_BEST_SHUFFLE) == 1;

        /// <summary>The default <see cref="ProteinBonusSetQ"/>: a run's targets at run q 5% are its evidence.</summary>
        public const double PROTEIN_BONUS_DEFAULT_SET_Q = 0.05;

        private static readonly EnvVar ENV_PROTEIN_BONUS_WEIGHT = new EnvVar(@"OSPREY_PROTEIN_BONUS_WEIGHT", EnvVarGroup.behavior,
            @"With " + OspreyArgNames.PREFIX + OspreyArgNames.PROTEIN_BOOST + @" bonus, the bonus per unit of ln(1 + evidence) " +
            @"added to a run's calibrated scores, where the evidence is the number of the protein's other peptides " +
            @"in the run's confident set. A positive number, which overrides the weight " + OspreyArgNames.PREFIX +
            OspreyArgNames.PROTEIN_BONUS + @" maps to (0.005 per step). Changes the validity key.")
            { ValueExample = @"<w>" };

        private static readonly EnvVar ENV_PROTEIN_BONUS_SET_Q = new EnvVar(@"OSPREY_PROTEIN_BONUS_SET_Q", EnvVarGroup.behavior,
            @"With " + OspreyArgNames.PREFIX + OspreyArgNames.PROTEIN_BOOST + @" bonus, the run precursor q at or below which a " +
            @"target is evidence for its protein, and whose lowest score is where the bonus starts to apply. A number in " +
            @"(0, 1). Changes the validity key.")
            { ValueExample = @"<q>", DefaultValue = @"0.05" };

        /// <summary>
        /// The bonus per unit of ln(1 + evidence): OSPREY_PROTEIN_BONUS_WEIGHT when it is set (NaN when it
        /// does not parse), else the configuration's <see cref="OspreyConfig.ProteinBonusLevel"/> times
        /// <see cref="OspreyConfig.PROTEIN_BONUS_WEIGHT_PER_LEVEL"/>.
        /// </summary>
        public static double ProteinBonusWeight(OspreyConfig config)
        {
            if (ENV_PROTEIN_BONUS_WEIGHT.IsSet)
                return ParseDoubleOrNull(ENV_PROTEIN_BONUS_WEIGHT) ?? double.NaN;
            // Rounded to the decimal the level names, so level 6 keys and records as 0.03, not 0.030000000000000002.
            return Math.Round(config.ProteinBonusLevel * OspreyConfig.PROTEIN_BONUS_WEIGHT_PER_LEVEL, 6);
        }

        /// <summary>OSPREY_PROTEIN_BONUS_SET_Q, or <see cref="PROTEIN_BONUS_DEFAULT_SET_Q"/>; NaN when it does not parse.</summary>
        public static double ProteinBonusSetQ => ENV_PROTEIN_BONUS_SET_Q.IsSet
            ? ParseDoubleOrNull(ENV_PROTEIN_BONUS_SET_Q) ?? double.NaN
            : PROTEIN_BONUS_DEFAULT_SET_Q;

        /// <summary>
        /// The FDR validity-key term for the post-classifier protein bonus: EMPTY when off, so no
        /// directory written without it is invalidated. Its scores and q-values differ with the weight
        /// and the set q, so both are keyed.
        /// </summary>
        public static string ProteinBonusValidityKeySuffix(OspreyConfig config)
        {
            if (config == null || !config.ProteinBonus)
                return string.Empty;
            return string.Format(CultureInfo.InvariantCulture, @";proteinbonus={0:R};proteinbonussetq={1:R}",
                ProteinBonusWeight(config), ProteinBonusSetQ);
        }

        /// <summary>
        /// The search output's record of the protein bonus settings (<c>OspreyBlibWriter.KEY_PROTEIN_BONUS</c>),
        /// so a library says how it was boosted without its command line or environment. The level is
        /// absent when OSPREY_PROTEIN_BONUS_WEIGHT gave the weight directly.
        /// </summary>
        public static string ProteinBonusMetadata(OspreyConfig config)
        {
            string level = ENV_PROTEIN_BONUS_WEIGHT.IsSet
                ? string.Empty
                : string.Format(CultureInfo.InvariantCulture, @"level={0};", config.ProteinBonusLevel);
            return level + string.Format(CultureInfo.InvariantCulture,
                @"weight={0:R};set_q={1:R}", ProteinBonusWeight(config), ProteinBonusSetQ);
        }

        /// <summary>The run-log line for the post-classifier protein bonus, when it is on; null otherwise.</summary>
        public static string DescribeProteinBonus(OspreyConfig config)
        {
            if (!config.ProteinBonus)
                return null;
            return string.Format(CultureInfo.InvariantCulture,
                @"Protein bonus ({0}) after each run's protein-blind model: {1:R} x ln(1 + other peptides of the protein at run q {2:R})",
                ENV_PROTEIN_BONUS_WEIGHT.IsSet
                    ? ENV_PROTEIN_BONUS_WEIGHT.Name + @"=" + ENV_PROTEIN_BONUS_WEIGHT.Value.Trim()
                    : @"level " + config.ProteinBonusLevel.ToString(CultureInfo.InvariantCulture),
                ProteinBonusWeight(config), ProteinBonusSetQ);
        }

        /// <summary>
        /// The startup refusal for this run's protein bonus settings, or null when they hold. Off, the
        /// developer switches must be unset: they would do nothing while the run kept the baseline's key.
        /// </summary>
        public static string ValidateProteinBonusSettings(OspreyConfig config)
        {
            string argText = OspreyArgNames.Text(OspreyArgNames.PROTEIN_BOOST, ProteinBoost.bonus.ToString());
            if (!config.ProteinBonus)
            {
                // Given alone, --protein-bonus implies bonus, so this is an explicit --protein-boost best or off.
                if (config.ProteinBonusLevelGiven)
                {
                    return string.Format(@"{0} is valid only with {1}, not {2}.",
                        OspreyArgNames.Text(OspreyArgNames.PROTEIN_BONUS), argText,
                        OspreyArgNames.Text(OspreyArgNames.PROTEIN_BOOST, config.ProteinBoost.ToString()));
                }
                var setVar = ENV_PROTEIN_BONUS_WEIGHT.IsSet ? ENV_PROTEIN_BONUS_WEIGHT
                    : ENV_PROTEIN_BONUS_SET_Q.IsSet ? ENV_PROTEIN_BONUS_SET_Q : null;
                return setVar != null
                    ? string.Format(@"{0} shapes the bonus {1} adds and can be set only with {1}.", setVar.Name, argText)
                    : null;
            }
            if (config.ProteinBonusLevelGiven && ENV_PROTEIN_BONUS_WEIGHT.IsSet)
            {
                return string.Format(@"{0} and OSPREY_PROTEIN_BONUS_WEIGHT both set the bonus weight; give one.",
                    OspreyArgNames.Text(OspreyArgNames.PROTEIN_BONUS));
            }
            double weight = ProteinBonusWeight(config);
            if (!(weight > 0) || double.IsInfinity(weight))
                return string.Format(@"OSPREY_PROTEIN_BONUS_WEIGHT must be a positive number, not '{0}'.", ENV_PROTEIN_BONUS_WEIGHT.Value);
            if (!(ProteinBonusSetQ > 0 && ProteinBonusSetQ < 1))
                return string.Format(@"OSPREY_PROTEIN_BONUS_SET_Q must be a number between 0 and 1, not '{0}'.", ENV_PROTEIN_BONUS_SET_Q.Value);
            return null;
        }

        /// <summary>
        /// The round-2 row count of the two-round first-pass training: OSPREY_GBT_PREFILTER_SIZE when it
        /// is set (0 then trains one round), else <see cref="PROTEIN_BEST_PREFILTER_SIZE"/> with the
        /// protein-best column on, which needs round 2, and 0 - one round, the default before the
        /// column - with it off. Re-read on each access, like the size itself.
        /// </summary>
        public static int PrefilterSizeFor(bool proteinBest)
        {
            if (ENV_GBT_PREFILTER_SIZE.IsSet)
                return GbtPrefilterSize;
            return proteinBest ? PROTEIN_BEST_PREFILTER_SIZE : 0;
        }

        /// <summary>
        /// The FDR validity-key term for the protein-aware column: EMPTY when off, so no directory
        /// written without it is invalidated. The model it trains has another feature and different
        /// scores, so a directory written with one arm must never be adopted by another. The terms
        /// are those the OSPREY_PROTEIN_BEST=max experiment wrote, so its directories stay current.
        /// </summary>
        public static string ProteinBestValidityKeySuffix(OspreyConfig config)
        {
            return ProteinBestValidityKeySuffix(config.ProteinBest ? PROTEIN_BEST_TOP_N : 0,
                ProteinBestShuffle);
        }

        /// <summary><see cref="ProteinBestValidityKeySuffix(OspreyConfig)"/> for explicitly supplied settings.</summary>
        public static string ProteinBestValidityKeySuffix(int topN, bool shuffle)
        {
            if (topN <= 0)
                return string.Empty;
            // ";proteinbestdecoy=paired" names the decoy arm the retired OSPREY_PROTEIN_BEST_DECOY
            // chose between; paired is now the only one, but the term stays so that every
            // directory written with the column on stays current.
            return string.Format(CultureInfo.InvariantCulture, @";proteinbest={0};proteinbestdecoy=paired{1}",
                DescribeProteinBestTopN(topN),
                shuffle ? @";proteinbestshuffle=1" : string.Empty);
        }

        /// <summary>
        /// The run-log line for the protein-best setting, on or off, with the developer switches that
        /// shape it when they are set, and the round-2 size it trains with.
        /// </summary>
        public static string DescribeProteinBest(OspreyConfig config)
        {
            if (!config.ProteinBest)
                return string.Format(@"Protein-best training column: {0}", OspreyArgNames.VALUE_OFF);
            return string.Format(CultureInfo.InvariantCulture,
                @"Protein-best training column: {0} (two-round first pass, round 2 at {1} rows{2})",
                OspreyArgNames.VALUE_ON, PrefilterSizeFor(true),
                ProteinBestShuffle ? @", OSPREY_PROTEIN_BEST_SHUFFLE=1 (negative control)" : string.Empty);
        }

        /// <summary>
        /// The startup refusal for this run's protein-best settings, or null when they hold. Either
        /// classifier can train with the column, through the two-round training. Off, the developer
        /// switch must be unset too: it would do nothing while the run kept the baseline's key.
        /// </summary>
        public static string ValidateProteinBestSettings(OspreyConfig config)
        {
            string argText = OspreyArgNames.Text(OspreyArgNames.PROTEIN_BOOST, ProteinBoost.best.ToString());
            if (!config.ProteinBest)
            {
                return ENV_PROTEIN_BEST_SHUFFLE.IsSet
                    ? string.Format(@"OSPREY_PROTEIN_BEST_SHUFFLE shapes the column {0} adds " +
                                    @"and cannot be set with {1}.", argText, OspreyArgNames.Text(OspreyArgNames.PROTEIN_BOOST, config.ProteinBoost.ToString()))
                    : null;
            }
            if (PrefilterSizeFor(true) <= 0)
            {
                return string.Format(@"{0} reaches the model through round 2 of the two-round training: " +
                                     @"OSPREY_GBT_PREFILTER_SIZE=0 turns that off. Unset it, or use {1}.",
                    argText, OspreyArgNames.Text(OspreyArgNames.PROTEIN_BOOST, ProteinBoost.off.ToString()));
            }
            return null;
        }

        private static string DescribeProteinBestTopN(int topN)
        {
            return topN == 1
                ? PROTEIN_BEST_MAX
                : @"mean-" + topN.ToString(CultureInfo.InvariantCulture);
        }

        private static readonly EnvVar ENV_DETERMINISTIC_MATH = new EnvVar(@"OSPREY_DETERMINISTIC_MATH", EnvVarGroup.behavior,
            @"Exp and Log in gradient-boosted tree training: 1 the managed fdlibm port, bit-identical on " +
            @"every OS; 0 System.Math, which can differ in the last bit between operating systems.")
            { Values = new[] { @"0", @"1" }, DefaultValue = @"1" };

        /// <summary>OSPREY_DETERMINISTIC_MATH exactly as set, or null when unset. Unset (or
        /// <c>1</c>) selects the managed fdlibm Exp and Log in <see cref="DeterministicMath"/>,
        /// which return the same bits on every OS; <c>0</c> selects <see cref="Math.Exp"/> and
        /// <see cref="Math.Log(double)"/>, which come from the OS C library and differ in the
        /// last bit between Windows and Linux. An A/B switch, for measuring what determinism
        /// costs and for reproducing a model trained before it.</summary>
        public static readonly string DeterministicMathSetting =
            ENV_DETERMINISTIC_MATH.Value;

        /// <summary>True when OSPREY_DETERMINISTIC_MATH is set to anything but <c>0</c> or
        /// <c>1</c>. Program startup ABORTS on this, as it does for
        /// <see cref="SvmCSelectionToleranceUnrecognized"/>: falling back to the default would
        /// file the default arm's numbers under the name of the arm the caller asked for.</summary>
        public static readonly bool DeterministicMathUnrecognized =
            !string.IsNullOrEmpty(DeterministicMathSetting) &&
            !ParseDeterministicMath(DeterministicMathSetting).HasValue;

        /// <summary>Whether <see cref="DeterministicMath"/> computes Exp and Log with its
        /// platform-independent fdlibm arm (the default) rather than <see cref="Math"/>. Read
        /// once into a static, so the JIT folds the dispatch to a constant; code that must
        /// exercise both arms in one process passes the arm explicitly instead.</summary>
        public static readonly bool UseDeterministicMath = ParseDeterministicMath(DeterministicMathSetting) ?? true;

        private static readonly EnvVar ENV_TRAIN_PICK_RUN = new EnvVar(@"OSPREY_TRAIN_PICK_RUN", EnvVarGroup.behavior,
            @"Represent each precursor in first-pass training by one uniformly drawn run's best candidate " +
            @"peak. 0 restores the cross-run maximum.")
            { DefaultValue = @"1" };

        /// <summary>OSPREY_TRAIN_PICK_RUN: represent each precursor in the first-pass training
        /// subset by ONE uniformly sampled RUN -- contributing that run's best candidate peak --
        /// instead of by its best observation across all runs. ON by default; setting the variable
        /// to 0 restores the historical cross-run maximum for A/B work.
        ///
        /// The two halves are both load-carrying. Pass 1 is PRE-COMPACTION, so a precursor has
        /// several candidate-peak rows per run; drawing per ROW rather than per RUN would weight a
        /// run by how many candidates it produced AND leave a random candidate as the training row,
        /// which measured -17.4% identifications on 3-file Stellar.
        ///
        /// Why the default moved: the cross-run maximum makes every training row an extreme value
        /// over however many files were batched together, so the training population drifts away
        /// from the per-run population the model is then applied to, and it drifts further as the
        /// batch grows (mean coelution_sum 1.19 at one file vs 5.75 at 82, against 1.18 in the
        /// scored population). Sampling one run trains on ordinary per-run observations at the
        /// same row count and the same memory, and at 82 SEA-AD files it is worth +24.7%
        /// discoveries at matched true FDP -- enough that it removed a library deficit previously
        /// read as a property of the library.
        ///
        /// The escape hatch is INVERTED deliberately. Every script written while this was an
        /// experiment sets the variable to 1, and <see cref="IsNotZero"/> reads that as the
        /// shipped behaviour rather than silently reverting those scripts to the old sampling.
        ///
        /// Honored by EVERY selection path. That is a requirement of being the default rather
        /// than a lever: while it was opt-in the paths that could not honor it aborted, which is
        /// a defensible experiment guard and an indefensible shipped behaviour.</summary>
        public static readonly bool TrainPickRun = IsNotZero(ENV_TRAIN_PICK_RUN);

        private static readonly EnvVar ENV_GBT_INNER_FOLDS = new EnvVar(@"OSPREY_GBT_INNER_FOLDS", EnvVarGroup.behavior,
            @"Gradient-boosted trees: inner folds for held-out iteration selection. 1 or less selects " +
            @"in-sample.")
            { ValueExample = @"<N>", DefaultValue = @"5" };

        /// <summary>Inner-fold count for the GBDT's held-out iteration selection
        /// (OSPREY_GBT_INNER_FOLDS, default 5 -> hold out 20% of each training fold to pick
        /// the boosting iteration honestly). A value &lt;= 1 turns held-out selection OFF and
        /// reverts to IN-SAMPLE selection (fit = validate = all training rows) -- the
        /// pre-held-out, validated behavior. Exposed so a regularization sweep or an
        /// in-sample-vs-held-out A/B runs without a code revert. Tree-only.</summary>
        public static readonly int GbtInnerFolds = ParseIntOrNull(ENV_GBT_INNER_FOLDS) ?? 5;

        private static readonly EnvVar ENV_FIRST_PASS_TRAIN_SIZE = new EnvVar(@"OSPREY_FIRST_PASS_TRAIN_SIZE", EnvVarGroup.behavior,
            @"The rows each run's own first-pass model trains its round 1 on; round 2 " +
            @"takes two thirds of it, at most the global round-2 size, unless OSPREY_FIRST_PASS_ROUND2_SIZE " +
            @"is set. Changes the validity key.")
            { ValueExample = @"<N>", DefaultValue = @"300000" };

        /// <summary>OSPREY_FIRST_PASS_TRAIN_SIZE: each run's own model's round-1 training rows (a
        /// cost lever), or null for the default <c>MaxTrainSize</c>.</summary>
        public static readonly int? FirstPassTrainSize =
            ParseIntOrNull(ENV_FIRST_PASS_TRAIN_SIZE) is { } size && size > 0 ? size : null;

        private static readonly EnvVar ENV_FIRST_PASS_ROUND2_SIZE = new EnvVar(@"OSPREY_FIRST_PASS_ROUND2_SIZE", EnvVarGroup.behavior,
            @"The rows each run's own first-pass model trains its round 2 on, in place " +
            @"of the size OSPREY_FIRST_PASS_TRAIN_SIZE implies. Changes the validity key.")
            { ValueExample = @"<N>", DefaultValue = @"the global round-2 size, or 2/3 of OSPREY_FIRST_PASS_TRAIN_SIZE" };

        /// <summary>OSPREY_FIRST_PASS_ROUND2_SIZE: each run's own model's round-2 training rows, or
        /// null for the size <see cref="FirstPassTrainSize"/> implies.</summary>
        public static readonly int? FirstPassRound2Size =
            ParseIntOrNull(ENV_FIRST_PASS_ROUND2_SIZE) is { } size2 && size2 > 0 ? size2 : null;

        private static readonly EnvVar ENV_GBT_PATIENCE = new EnvVar(@"OSPREY_GBT_PATIENCE", EnvVarGroup.behavior,
            @"Gradient-boosted trees: semi-supervised iterations without a held-out improvement before a fold " +
            @"stops. Changes the validity key.")
            { ValueExample = @"<N>", DefaultValue = @"2" };

        /// <summary>Default for <see cref="GbtPatience"/>: the measured behavior.</summary>
        public const int GBT_PATIENCE_DEFAULT = 2;

        /// <summary>OSPREY_GBT_PATIENCE: how many iterations without a held-out improvement end a tree
        /// fold's semi-supervised loop (default <see cref="GBT_PATIENCE_DEFAULT"/>). Read by the
        /// trainer directly, so the global and per-file models share it.</summary>
        public static readonly int GbtPatience =
            ParseIntOrNull(ENV_GBT_PATIENCE) is { } patience && patience > 0 ? patience : GBT_PATIENCE_DEFAULT;

        private static readonly EnvVar ENV_MZML_DECODE_THREADS = new EnvVar(@"OSPREY_MZML_DECODE_THREADS", EnvVarGroup.performance,
            @"Threads that read and parse an mzML ahead of the read loop. 1 parses on the read thread, the A/B arm.")
            { ValueExample = @"<N>", DefaultValue = @"8" };

        /// <summary>Threads pwiz-sharp uses to read and parse an mzML ahead of the read loop
        /// (OSPREY_MZML_DECODE_THREADS, default 8): each reads a run of spectra and parses
        /// it - XML and binary arrays both - while the next reads the run after. Left alone,
        /// the library chooses a count from the processor count, up to 8; Osprey passes its
        /// own so that it is the same on every machine. Measured on a 3.85 GiB Astral mzML
        /// held in memory, the read alone takes 15 s at 1 thread, 8.4 s at 2, 5.5 s at 4 and
        /// 4.2 s at 8, and no less at 16; from a spinning disk it takes about 18 s at any
        /// count, the disk being the limit. So this does NOT scale off core count or
        /// --threads. Set to 1 to A/B against the one-thread read without a rebuild.</summary>
        public static readonly int MzmlDecodeThreads = ParseIntOrNull(ENV_MZML_DECODE_THREADS) ?? 8;

        /// <summary>The <see cref="OspreyConfig.Pass2QValue"/> confidence-transfer mode: do NOT retrain
        /// or re-estimate a null; score each reconciled peak with the frozen 1st-pass model
        /// and map it to a q via the full pre-compaction 1st-pass score-&gt;q table.</summary>
        public const string PASS2_QVALUE_TRANSFER = @"transfer";

        /// <summary>
        /// OSPREY_PASS2_QVALUE: selects how the SecondPassFDR 2nd pass assigns the reported
        /// precursor/peptide q-values AFTER Stage 6 reconciliation. The 2nd-pass peak
        /// RE-SCORING (better peak choices against the consensus) is kept in ALL modes;
        /// only the q-value step changes. One mode is left:
        ///   <see cref="PASS2_QVALUE_TRANSFER"/>: carry the pass-1 q through and recompute ONLY
        ///     the per-run q of the peaks reconciliation MOVED, scoring each with the FROZEN
        ///     1st-pass model and mapping it through THAT FILE'S OWN on-disk
        ///     <c>.1st-pass.fdr_scores.bin</c> score-&gt;run-q table, one file at a time, in
        ///     PerFileRescoring like the default (#4665). No retrain, no reduced-pool null.
        ///     Restores calibration while keeping the re-scoring ID gain.
        ///     NOTE: the per-run-only redesign (#4438) REPLACED the earlier full pre-compaction
        ///     score-&gt;q table, which is why transfer no longer needs the O(files) resident
        ///     pool. Re-adding a resident pool for it is the #4446 regression.
        /// Null when unset, and <see cref="OspreyConfig.Pass2QValue"/> is then the transfer too.
        /// An unrecognized value is a startup ERROR (see
        /// <see cref="Pass2QValueUnrecognized"/>). Re-read on each access, so a command-line
        /// test can set it (<see cref="OverrideVariables"/>).
        ///
        /// SECOND-PASS RETRAINING IS GONE, and so is every second-pass competition. The former
        /// default <c>percolator</c> - retrain the 2nd-pass Percolator SVM and recompute a
        /// target/decoy null on the reconciled + COMPACTED pool - was REMOVED, not merely
        /// demoted. Compaction strips most decoys from that pool, so the retrained null is thin
        /// and the reported q anti-conservative: 1.57% true FDP at a nominal 1% on Stellar
        /// libdecoy entrapment (vs 0.92% for the 1st-pass q), and ~9% on an 82-file SEA-AD set.
        /// The <c>OSPREY_PROTEIN_COMPACT_RETRAIN</c> A/B toggle that reached it followed. So did
        /// <c>transfer-compete</c>, for a related but distinct reason: its competition ran over a
        /// TARGET-CONDITIONED subset - survivors chosen by target per-run q, decoys admitted only
        /// by base_id pairing - which strips decoys that WON the 1st-pass competition and so
        /// improves pass-2 q with no added evidence. Measured 1.96% true FDP at a nominal 1% on
        /// 82-file SEA-AD against 1.53% for the default, with fewer ids: dominated on both axes.
        /// Last went <c>protein-compact</c>, that default: a competition constrained to the
        /// precursors of proteins the first pass detected, which read 1.29% true FDP at a nominal
        /// 1% on the same cohort once entrapment peptides were filed under target proteins, and
        /// which needs one first-pass model for the analysis where each run now trains its own.
        /// See issues #4484 and #4581, and docs/12-second-pass-fdr.md, "Why a second-pass null is
        /// a problem".
        ///
        /// The consequence worth naming, because it simplifies everything downstream: THERE IS
        /// NO SECOND-PASS MODEL. The linear model the 1st-pass SVM trained is the model for
        /// pass 2, unchanged - only the score DISTRIBUTIONS differ, because pass 2 runs on a
        /// subset. Anything that used to ask a retrained pass-2 model for its weights can read
        /// the frozen ones instead.
        ///
        /// Switching modes within one output directory is now SAFE: the mode participates in
        /// the resume validity key through <see cref="Pass2QValueValidityKeySuffix(OspreyConfig)"/>, so a
        /// re-run under a different mode invalidates the previous mode's outputs instead of
        /// adopting its cached q-values. That retires the standing "use a FRESH --output-dir
        /// per mode" limitation, which became far more than an experimental-mode caveat once
        /// this variable acquired a non-percolator default.
        /// </summary>
        public static string Pass2QValueOverride =>
            // An unrecognized token reads as the transfer only so the other statics are well-formed;
            // the run does not get here, because Program aborts at startup on Pass2QValueUnrecognized.
            string.IsNullOrWhiteSpace(Pass2QValueSetting) ? null : PASS2_QVALUE_TRANSFER;

        private static readonly EnvVar ENV_PASS2_QVALUE = new EnvVar(@"OSPREY_PASS2_QVALUE", EnvVarGroup.behavior,
            @"How the second pass assigns reported q-values: transfer, the only mode, carries the first-pass q through and " +
            @"re-scores only moved peaks.")
            {
                Values = new[] { @"transfer" },
                DefaultValue = @"transfer"
            };

        /// <summary>OSPREY_PASS2_QVALUE exactly as set, for a message that must quote what the
        /// user typed. Null when unset.</summary>
        public static string Pass2QValueSetting => ENV_PASS2_QVALUE.Value;

        /// <summary>True when OSPREY_PASS2_QVALUE was set to a value that is not one of the
        /// recognized modes. Program startup ABORTS on this rather than falling back: silently
        /// substituting the default would report numbers the caller did not ask for, and the
        /// removed <c>percolator</c> and <c>protein-compact</c> tokens are ones that existing
        /// sweep scripts still pass. Checked at startup, not at SecondPassFDR, so the run fails in seconds
        /// instead of after Stage 1-5.</summary>
        public static bool Pass2QValueUnrecognized => IsUnrecognizedPass2QValue(Pass2QValueSetting);

        private static readonly EnvVar ENV_PASS2_VERIFY_WORKER = new EnvVar(@"OSPREY_PASS2_VERIFY_WORKER", EnvVarGroup.diagnostic,
            @"Recompute each run's second-pass answer in SecondPassFDR and assert it against the " +
            @"rescore worker's. A test instrument: it re-reads every run's model, features and " +
            @"first-pass scores, and needs the features a run saves only on request.");

        /// <summary>
        /// OSPREY_PASS2_VERIFY_WORKER: recompute each run's second-pass answer inside Stage 7 and
        /// assert it against the answer the rescore worker wrote (issue #4486). A TEST
        /// INSTRUMENT, off by default.
        ///
        /// <para>It re-scores each run's moved, gap-filled and CWT rows
        /// from <c>&lt;stem&gt;.features-reconciled.parquet</c> with the run's own
        /// <c>&lt;stem&gt;.1st-pass.model.json</c>, checks every other row kept its first-pass
        /// score from the run's stub, re-runs the transfer through the run's first-pass table,
        /// and asserts score and both run q-values bit for bit
        /// (<c>Pass2FdrSidecar.VerifyTransferFile</c>). The features are written only with
        /// <c>--keep-scores-parquet</c>, so the variable without it is refused at startup.</para>
        ///
        /// <para><b>Why it is not always on.</b> The recompute re-reads each run's model,
        /// features and first-pass scores and re-runs the rescore, which is the cost #4486 moved
        /// out of Stage 7, so leaving it on would hide the whole gain behind a check of the code
        /// that produces it.</para>
        ///
        /// <para><b>What it is and is not.</b> Both sides call the SAME transfer
        /// (<c>Pass2FdrSidecar.TransferOneFileByScore</c>), so this verifies that the worker's
        /// inputs and the transmission of its answer agree - it cannot see a defect INSIDE that
        /// function, where both sides would be wrong together.</para>
        ///
        /// <para>Deliberately NOT in any validity key: it changes no output, so including it
        /// would invalidate every cached artifact the moment it was flipped, turning a
        /// diagnostic into a re-run.</para>
        ///
        /// <para>Re-read on each access rather than fixed at class load, so an in-process test
        /// can switch it per command line with <see cref="OverrideVariables"/>.</para>
        /// </summary>
        public static bool Pass2VerifyWorker =>
            IsSetAndNotZero(ENV_PASS2_VERIFY_WORKER);

        private static readonly EnvVar ENV_DIANN_REPORTS = new EnvVar(@"OSPREY_DIANN_REPORTS", EnvVarGroup.diagnostic,
            @"Also write protein_groups.tsv and stats.tsv beside the output, the results in the shape of " +
            @"DIA-NN's reports, for comparing the two tools.");

        /// <summary>
        /// OSPREY_DIANN_REPORTS: also write <c>&lt;output&gt;.protein_groups.tsv</c> and
        /// <c>&lt;output&gt;.stats.tsv</c>, the search's results in the shape of DIA-NN's
        /// <c>pg_matrix</c> and <c>stats.tsv</c>, for comparing the two tools. Off by default:
        /// they hold nothing the output .blib does not, and nothing in Osprey reads them.
        /// Re-read on every access, so a test can switch it per command line with
        /// <see cref="OverrideVariables"/>.
        /// </summary>
        public static bool DiannReports =>
            IsSetAndNotZero(ENV_DIANN_REPORTS);

        /// <summary>
        /// The cache-invalidation suffix for any task whose output depends on the peak-pick
        /// model - which is every task from per-file scoring onward, because the pick decides
        /// WHICH peak each precursor's row describes.
        ///
        /// UNCONDITIONAL, unlike the suffixes that are empty for a default arm whose output never
        /// changed, and that difference is the point: this arm's output DID change. The default moved from the
        /// product-form pick to the learned model (<see cref="PickLda"/>), so "emits nothing"
        /// already describes every output directory written before the flip. Emitting nothing
        /// for the new default too would make a post-flip key EQUAL a pre-flip key, and the
        /// resume driver would adopt product-form parquets as though the learned model had
        /// produced them.
        ///
        /// The one-time cost is real: every output directory written before this shipped is
        /// invalidated, so a warm re-run or a <c>-LinkFrom</c> adoption re-runs Stage 1-4. That
        /// is the correct outcome, not a regression - those artifacts were picked by a
        /// different model, and reusing them reports one model's peaks under the other's name.
        ///
        /// The arm can also be passed explicitly, because the environment is read once into a
        /// static and cannot be flipped at run time - a test would otherwise be able to assert
        /// only whichever arm the test process happens to be running under.
        /// </summary>
        public static string PickValidityKeySuffix(ScoringSettings scoring)
        {
            var tcHalfWindow = scoring.TcHalfWindowMinutes;
            var corrTolerance = scoring.CorrFragmentTolerancePpm;
            var localRt = scoring.LocalRtToleranceNeighbors;
            return PickValidityKeySuffix(PickLda, PickLdaModelPath)
                   + (tcHalfWindow.HasValue && tcHalfWindow.Value != LEGACY_TC_HALF_WINDOW_MINUTES ? @";tcwin=" + tcHalfWindow.Value.ToString(@"R", CultureInfo.InvariantCulture) : string.Empty)
                   + (corrTolerance.HasValue ? @";fcorr=" + corrTolerance.Value.ToString(@"R", CultureInfo.InvariantCulture) : string.Empty)
                   + (scoring.RefXicByCorrelation ? @";refxic=corr" : string.Empty)
                   + (localRt.HasValue ? @";rtlocal=" + localRt.Value.ToString(CultureInfo.InvariantCulture) : string.Empty);
        }

        /// <summary>
        /// <see cref="PickValidityKeySuffix(ScoringSettings)"/> for an explicitly supplied arm. The model PATH
        /// participates as well as the on/off flag: <see cref="PickLdaModelPath"/> overrides the
        /// resolution-keyed default outright, so two runs can differ in nothing else.
        /// </summary>
        public static string PickValidityKeySuffix(bool pickLda, string pickModelPath)
        {
            return @";pick=" + (pickLda ? @"lda" : @"product")
                   + @";pickmodel=" + (string.IsNullOrEmpty(pickModelPath) ? @"none" : pickModelPath);
        }

        /// <summary>
        /// The cache-invalidation suffix for any task whose output depends on the 2nd-pass
        /// q-value mode. UNCONDITIONAL for the same reason as
        /// <see cref="PickValidityKeySuffix(ScoringSettings)"/>: the default moved from the removed
        /// <c>percolator</c> retrain to <c>protein-compact</c> and then to the transfer, so an
        /// empty suffix would let a run adopt a removed mode's cached q-values.
        ///
        /// This is the tagging the <see cref="OspreyConfig.Pass2QValue"/> remarks used to defer, and it
        /// retires the "use a FRESH --output-dir per mode" limitation they carried.
        /// </summary>
        public static string Pass2QValueValidityKeySuffix(OspreyConfig config)
        {
            return Pass2QValueValidityKeySuffix(config.Pass2QValue);
        }

        /// <summary>
        /// <see cref="Pass2QValueValidityKeySuffix(OspreyConfig)"/> for an explicitly supplied mode, in the
        /// normalized form <see cref="OspreyConfig.Pass2QValue"/> holds.
        /// </summary>
        public static string Pass2QValueValidityKeySuffix(string normalizedPass2QValue)
        {
            return @";pass2=" + normalizedPass2QValue;
        }

        /// <summary>
        /// Validity-key suffix for what cross-run reconciliation moves under
        /// <see cref="PASS2_QVALUE_TRANSFER"/>, which carries first-pass q-values forward and
        /// re-competes nothing: only the precursors the blib reports (the Stage 6 consensus
        /// FirstPassFDR writes), and none of their paired decoys (what PerFileRescoring
        /// re-scores). Both differ from the builds that reconciled every precursor passing at any
        /// level in any run, decoys included, so FirstPassFDR, PerFileRescoring and SecondPassFDR
        /// carry it. The reported set is the blib's experiment gate, so the suffix also names
        /// <see cref="OspreyConfig.FdrLevel"/> and <see cref="OspreyConfig.ExperimentFdr"/>, which
        /// no other key term covers.
        /// </summary>
        public static string TransferReconciliationValidityKeySuffix(OspreyConfig config)
        {
            return string.Format(CultureInfo.InvariantCulture,
                @";reconset=output@{0},{1:R};recondecoys=0;pepfloor=reported",
                config.FdrLevel, config.ExperimentFdr);
        }

        /// <summary>
        /// Validity-key suffix for the FDR experiment switches <see cref="ReconciliationMode"/>
        /// and <see cref="PepRatioForm"/>: each changes the first-pass consensus or PEP and so
        /// every FDR output after it. Empty when both are unset, so default outputs keep their key.
        /// The FDR classifier switches follow (<see cref="FdrClassifierValidityKeySuffix(ulong?, double?)"/>).
        /// </summary>
        public static string FdrExperimentValidityKeySuffix()
        {
            return FdrExperimentValidityKeySuffix(ReconciliationMode, PepRatioForm)
                   + FdrClassifierValidityKeySuffix(FdrSeed, FdrTrainFdr);
        }

        /// <summary>
        /// <see cref="FdrExperimentValidityKeySuffix()"/> for explicitly supplied settings, in the
        /// normalized form <see cref="ReconciliationMode"/> holds.
        /// </summary>
        public static string FdrExperimentValidityKeySuffix(string reconciliationMode, bool pepRatioForm)
        {
            string suffix = string.Empty;
            if (reconciliationMode != null)
                suffix += @";recon=" + reconciliationMode;
            if (pepRatioForm)
                suffix += @";pep=ratio";
            return suffix;
        }

        /// <summary>
        /// Validity-key suffix for the FDR classifier switches <see cref="FdrSeed"/> and
        /// <see cref="FdrTrainFdr"/>: each changes the draw or the positives the classifier trains
        /// on, and so every FDR output. A switch emits nothing when unset, so default outputs keep
        /// their key.
        /// </summary>
        public static string FdrClassifierValidityKeySuffix(ulong? seed, double? trainFdr)
        {
            string suffix = string.Empty;
            if (seed.HasValue)
                suffix += @";fdrseed=" + seed.Value.ToString(CultureInfo.InvariantCulture);
            if (trainFdr.HasValue)
                suffix += @";fdrtrain=" + trainFdr.Value.ToString(@"R", CultureInfo.InvariantCulture);
            return suffix;
        }

        /// <summary>
        /// Validity-key suffix for the first-pass TRAINING levers
        /// (<see cref="TrainPickRun"/>, <see cref="MaxTrainSizeOverride"/>,
        /// <see cref="SvmCSelectionTolerance"/>). Each changes the model trained and therefore
        /// every score, q and count downstream, so a directory written under one setting must not
        /// be adopted under another.
        ///
        /// Without this a re-run under a changed setting reports "FirstPassFDR:skipping (outputs
        /// valid)" in seconds and hands back the PREVIOUS setting's numbers - which reads exactly
        /// like a change that had no effect, the most expensive possible failure for an A/B.
        ///
        /// The levers are keyed differently ON PURPOSE, and the difference is the same one
        /// <see cref="PickValidityKeySuffix(ScoringSettings)"/> draws. <see cref="TrainPickRun"/> is a FLIPPED
        /// DEFAULT, so it is emitted for every arm including the new default: "emits nothing"
        /// already describes every directory written before the flip, and an empty new default
        /// would make a post-flip key EQUAL a pre-flip one, letting a resume or a
        /// <c>-LinkFrom</c> adopt maximum-trained scores as though the reservoir had produced
        /// them. <see cref="MaxTrainSizeOverride"/> is a plain knob whose default never moved,
        /// so it stays silent for the default and keys only when set. The C-selection tolerance
        /// is a flipped default too (the grid search used to keep the strict maximum), so it is
        /// emitted for every arm.
        ///
        /// The one-time cost of the unconditional terms is real and is the correct outcome: every
        /// FirstPassFDR-and-later directory written before each of them shipped is invalidated.
        /// PerFileScoring (Stages 1-4) carries no training suffix, so a <c>-LinkFrom</c> still
        /// adopts the expensive extraction artifacts and only the FDR tail re-runs.
        /// </summary>
        public static string TrainSampleValidityKeySuffix()
        {
            return TrainSampleValidityKeySuffix(TrainPickRun, MaxTrainSizeOverride, SvmCSelectionTolerance);
        }

        /// <summary>
        /// <see cref="TrainSampleValidityKeySuffix()"/> for explicitly supplied settings, so the
        /// arms can be compared without mutating process-wide state the environment reads once.
        /// </summary>
        public static string TrainSampleValidityKeySuffix(bool trainPickRun, int? maxTrainSizeOverride, double cSelectionTolerance)
        {
            string suffix = @";trainpick=" + (trainPickRun ? @"run" : @"max");
            if (maxTrainSizeOverride.HasValue)
            {
                suffix += @";maxtrain=" +
                          maxTrainSizeOverride.Value.ToString(CultureInfo.InvariantCulture);
            }
            suffix += @";csel=" + cSelectionTolerance.ToString(@"R", CultureInfo.InvariantCulture);
            return suffix;
        }

        private static bool IsUnrecognizedPass2QValue(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return false;
            string v = raw.Trim().ToLowerInvariant();
            return v != PASS2_QVALUE_TRANSFER;
        }

        private static readonly EnvVar ENV_VERSION_OVERRIDE = new EnvVar(OspreyVersion.ENV_OVERRIDE, EnvVarGroup.allowance,
            @"Run as this build version, so intermediate files written by another day's build are used " +
            @"instead of refused.")
            { ValueExample = @"<version>" };

        /// <summary>
        /// OSPREY_VERSION_OVERRIDE, as <see cref="OspreyVersion.Current"/> reads it: through the
        /// test seam, on each access, so a test can run one in-process command as another build.
        /// </summary>
        internal static string VersionOverride => ENV_VERSION_OVERRIDE.Value;

        /// <summary>
        /// Replace the named variables with <paramref name="values"/> until the returned object
        /// is disposed (<see cref="EnvVar.OverrideVariables"/>).
        /// </summary>
        internal static IDisposable OverrideVariables(IReadOnlyDictionary<string, string> values)
        {
            return EnvVar.OverrideVariables(values);
        }

        private static int ParseIntOrZero(EnvVar envVar)
        {
            string v = envVar.Value;
            if (string.IsNullOrEmpty(v))
                return 0;
            int.TryParse(v, out int result);
            return result;
        }

        /// <summary>Env int override, or null when unset/unparseable -- lets a consumer keep
        /// its own default rather than collapsing an unset var to 0 (as ParseIntOrZero does).</summary>
        private static int? ParseIntOrNull(EnvVar envVar)
        {
            string v = envVar.Value;
            if (string.IsNullOrEmpty(v))
                return null;
            return int.TryParse(v, out int result) ? result : null;
        }

        // The accepted values of a size with no zero arm (OSPREY_BLOCK_READ_MB).
        private static bool IsNonNegativeNumber(string value)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && number >= 0;
        }

        private static bool IsPositiveNumber(string value)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && number > 0;
        }

        // off, which turns off a developer setting whose resolution default is on
        private static bool IsOffValue(string value)
        {
            return string.Equals(value?.Trim(), @"off", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPositiveInt(string value)
        {
            return int.TryParse(value, out int result) && result > 0;
        }

        /// <summary>Env double override (invariant culture, so "0.5" parses regardless of
        /// locale), or null when unset/unparseable.</summary>
        private static double? ParseDoubleOrNull(EnvVar envVar)
        {
            string v = envVar.Value;
            if (string.IsNullOrEmpty(v))
                return null;
            return double.TryParse(v, NumberStyles.Float,
                CultureInfo.InvariantCulture, out double result)
                ? result : null;
        }

        /// <summary>
        /// An OSPREY_SVM_C_TOLERANCE value as a number in [0, 1) (invariant culture), or null when
        /// it is unset, unparseable or out of range - the null that
        /// <see cref="SvmCSelectionToleranceUnrecognized"/> reports for a set variable. Internal so
        /// a test can pin what is accepted.
        /// </summary>
        internal static double? ParseSvmCSelectionTolerance(string raw)
        {
            if (string.IsNullOrEmpty(raw) ||
                !double.TryParse(raw, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double tolerance) ||
                !(tolerance >= 0 && tolerance < 1))
            {
                return null;
            }
            // -0 passes the range check but formats as "-0" in the validity key on .NET Core, so
            // it would key apart from the 0 it selects.
            return tolerance == 0 ? 0 : tolerance;
        }

        /// <summary>
        /// An OSPREY_FDR_TRAIN_FDR value as a number in (0, 1] (invariant culture), or null when it is
        /// unset, unparseable or out of range - the null that <see cref="FdrTrainFdrUnrecognized"/>
        /// reports for a set variable. Internal so a test can pin what is accepted.
        /// </summary>
        internal static double? ParseFdrTrainFdr(string raw)
        {
            if (string.IsNullOrEmpty(raw) ||
                !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double trainFdr) ||
                !(trainFdr > 0 && trainFdr <= 1))
            {
                return null;
            }
            return trainFdr;
        }

        /// <summary>
        /// An OSPREY_DETERMINISTIC_MATH value as the arm it selects: true for <c>1</c>, false
        /// for <c>0</c>, null for anything else including unset - the null that
        /// <see cref="DeterministicMathUnrecognized"/> reports for a set variable. Surrounding
        /// whitespace is ignored. Internal so a test can pin what is accepted.
        /// </summary>
        internal static bool? ParseDeterministicMath(string raw)
        {
            switch (raw?.Trim())
            {
                case @"1":
                    return true;
                case @"0":
                    return false;
                default:
                    return null;
            }
        }

        private static bool IsNotZero(EnvVar envVar)
        {
            return envVar.Value != @"0";
        }

        /// <summary>
        /// Set to anything but <c>0</c>. Internal rather than private so a test can pin the
        /// distinction from <see cref="EnvVar.IsSet"/>: the runners write <c>=0</c> to mean off,
        /// and a flag that reaches for <see cref="EnvVar.IsSet"/> turns ON for it (issue #4673).
        /// Every on/off switch that is off by default reads this way; the four that once read
        /// <see cref="EnvVar.IsSet"/> (OSPREY_EXIT_AFTER_CALIBRATION and the like) moved here when
        /// the catalog documented them as 0|1.
        /// </summary>
        internal static bool IsSetAndNotZero(EnvVar envVar)
        {
            string v = envVar.Value;
            return !string.IsNullOrEmpty(v) && v != @"0";
        }
    }
}

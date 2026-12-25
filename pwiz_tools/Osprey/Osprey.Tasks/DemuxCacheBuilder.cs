/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Core;
using pwiz.Osprey.Demux;
using pwiz.Osprey.IO;

namespace pwiz.Osprey.Tasks
{
    /// <summary>
    /// Turns a run's <c>.spectra.bin</c> into the spectra cache it is searched from: itself
    /// when its isolation windows do not overlap, or a demultiplexed
    /// <c>.demux-spectra.bin</c> derived from it when they do and <c>--demux</c> is on.
    /// </summary>
    /// <remarks>
    /// The <c>.spectra.bin</c> is never altered, so it stays a pure function of the raw file
    /// and shareable across analyses. The demultiplexed cache is derived from it cache to
    /// cache, with no second vendor read, and carries the demux descriptor, so changing a
    /// demux setting rebuilds seconds of demultiplexing instead of minutes of parsing. With
    /// <c>--demux off</c>, an overlapping scheme is refused rather than searched as acquired.
    ///
    /// With <c>OSPREY_DEMUX_ENGINE=pwiz</c>, for comparison, ProteoWizard demultiplexes the run as it
    /// is read instead (<see cref="PwizDemuxCache"/>). Its cache has the same name and its own
    /// descriptor (<see cref="ExpectedDescriptor"/>), so opening, checking and keying it go through here.
    /// </remarks>
    internal static class DemuxCacheBuilder
    {
        /// <summary>The <c>OSPREY_DEMUX_ENGINE</c> value that selects ProteoWizard's demultiplexer.</summary>
        internal const string PWIZ_ENGINE = @"pwiz";

        private const string ENV_ENGINE = @"OSPREY_DEMUX_ENGINE";
        private const string ENV_COUNTS_PER_ION = @"OSPREY_DEMUX_COUNTS_PER_ION";
        private const string CMD_MSCONVERT_DEMULTIPLEX = @"msconvert --filter ""demultiplex""";

        /// <summary>
        /// Whether <c>--demux</c> is on with ProteoWizard's demultiplexer selected
        /// (<c>OSPREY_DEMUX_ENGINE=pwiz</c>) in place of Osprey's.
        /// </summary>
        internal static bool UsesPwizEngine(OspreyConfig config)
        {
            return config.DemuxMode != DemuxMode.off && IsPwizEngine(OspreyEnvironment.DemuxEngine);
        }

        /// <summary>
        /// The descriptor a demultiplexed cache must carry to be searched under the current settings:
        /// Osprey's engine's, or ProteoWizard's with <c>OSPREY_DEMUX_ENGINE=pwiz</c>.
        /// </summary>
        internal static string ExpectedDescriptor(OspreyConfig config)
        {
            return UsesPwizEngine(config)
                ? PwizDemuxCache.Descriptor(PwizDemuxCache.CreateParams(config))
                : CreateParams(config).Descriptor;
        }

        /// <summary>
        /// The demux settings a run uses. Library defaults throughout, but for the fragment-channel
        /// tolerance, which follows the resolution of the spectra (<c>--resolution</c>): ion trap centroids
        /// scatter by far more than the ppm tolerance of a high-resolution analyzer. <c>--demux</c> is
        /// otherwise the only switch, so the demultiplexed cache stays independent of search settings. The
        /// developer overrides in <see cref="OspreyEnvironment.DemuxEngine"/> and
        /// <see cref="OspreyEnvironment.DemuxBlockMode"/> exist to attribute differences from
        /// msconvert.
        /// </summary>
        internal static DemuxParams CreateParams(OspreyConfig config)
        {
            var parameters = new DemuxParams { Threads = Math.Max(1, config.NThreads) };
            if (config.ResolutionMode == ResolutionMode.UnitResolution)
            {
                parameters.ChannelToleranceIsPpm = false;
                parameters.ChannelTolerance = DemuxParams.UNIT_RESOLUTION_CHANNEL_TOLERANCE_TH;
            }
            string engine = OspreyEnvironment.DemuxEngine;
            if (!IsPwizEngine(engine))
                parameters.Engine = ParseOverride(engine, ENV_ENGINE, parameters.Engine);
            parameters.BlockMode = ParseOverride(OspreyEnvironment.DemuxBlockMode,
                @"OSPREY_DEMUX_BLOCK", parameters.BlockMode);
            parameters.Interpolation = ParseOverride(OspreyEnvironment.DemuxInterpolation,
                @"OSPREY_DEMUX_INTERPOLATION", parameters.Interpolation);
            parameters.OutputMode = ParseOverride(OspreyEnvironment.DemuxOutputMode,
                @"OSPREY_DEMUX_OUTPUT", parameters.OutputMode);
            parameters.MinChannelIons = ParseOverride(OspreyEnvironment.DemuxMinChannelIons,
                @"OSPREY_DEMUX_MIN_CHANNEL_IONS", parameters.MinChannelIons);
            parameters.MinChannelCells = (int)ParseOverride(OspreyEnvironment.DemuxMinChannelCells,
                @"OSPREY_DEMUX_MIN_CHANNEL_CELLS", parameters.MinChannelCells);
            parameters.PeakCentered = OspreyEnvironment.DemuxPeakCentered != @"0";
            parameters.WeightingPasses = Math.Max(1, (int)ParseOverride(OspreyEnvironment.DemuxWeightingPasses,
                @"OSPREY_DEMUX_WEIGHTING_PASSES", parameters.WeightingPasses));
            parameters.L1Z = ParseOverride(OspreyEnvironment.DemuxL1Z, @"OSPREY_DEMUX_L1_Z", parameters.L1Z);
            parameters.L1Refit = OspreyEnvironment.DemuxL1Refit == @"1";
            double countsPerIon = ParseOverride(OspreyEnvironment.DemuxCountsPerIon,
                ENV_COUNTS_PER_ION, double.NaN);
            if (!double.IsNaN(countsPerIon))
            {
                parameters.CountsPerIon = countsPerIon;
                parameters.IonsFromFillTime = false;
            }
            return parameters;
        }

        /// <summary>
        /// The task validity-key suffix for demultiplexing: empty when it is off, so every
        /// existing key is unchanged, and otherwise the settings descriptor. The search hash
        /// records only the mode, because <c>Osprey.Core</c> cannot see the descriptor. But a
        /// new algorithm version or a developer override rebuilds the demultiplexed cache with
        /// different spectra, and every score computed from the old spectra must be rebuilt
        /// with it.
        /// </summary>
        internal static string ValidityKeySuffix(OspreyConfig config)
        {
            return config.DemuxMode == DemuxMode.off
                ? ValidityKeySuffix(config.DemuxMode, null)
                : ValidityKeySuffix(config.DemuxMode, ExpectedDescriptor(config));
        }

        /// <summary>
        /// <see cref="ValidityKeySuffix(OspreyConfig)"/> for an explicitly supplied descriptor.
        /// </summary>
        internal static string ValidityKeySuffix(DemuxMode mode, string descriptor)
        {
            return mode == DemuxMode.off ? string.Empty : @";demux=" + descriptor;
        }

        /// <summary>
        /// A valid demultiplexed cache for the input, or null when there is none to use. Tried
        /// before the <c>.spectra.bin</c>, so a run staged with demux can be searched from its
        /// demultiplexed cache alone. <paramref name="loadMs1"/> as for
        /// <see cref="SpectraWindowIndex.BuildFromCache(string,string,bool,out SpectraCacheRejection,string)"/>.
        /// </summary>
        internal static SpectraWindowIndex TryOpenDemuxCache(string inputFile, PipelineContext ctx, bool loadMs1 = true)
        {
            if (ctx.Config.DemuxMode == DemuxMode.off)
                return null;
            string demuxPath = SpectraCache.GetDemuxCachePath(inputFile);
            if (!File.Exists(demuxPath))
                return null;
            try
            {
                var hit = SpectraWindowIndex.BuildFromCache(demuxPath, inputFile, loadMs1, out var reason,
                    ExpectedDescriptor(ctx.Config));
                if (hit != null)
                {
                    ctx.LogInfo(string.Format(OspreyTasksResources.DemuxCacheBuilder_TryOpenDemuxCache_Streaming_demultiplexed_spectra_from_cache___0_, demuxPath));
                    return hit;
                }
                // No promise of a rebuild here: Stage 6 cannot rebuild, and stops instead.
                ctx.LogInfo(string.Format(OspreyTasksResources.DemuxCacheBuilder_TryOpenDemuxCache_Demultiplexed_spectra_cache__0__is_not_usable___1__,
                    demuxPath, SpectraCacheException.Describe(reason)));
            }
            catch (Exception ex)
            {
                ctx.LogWarning(string.Format(
                    OspreyTasksResources.DemuxCacheBuilder_TryOpenDemuxCache_Failed_to_index_demultiplexed_spectra_cache__0____1_, demuxPath, ex.Message));
            }
            return null;
        }

        /// <summary>
        /// Why the run's demultiplexed cache would be refused under the current settings, or
        /// <see cref="SpectraCacheRejection.None"/> when it would be searched. Reads the header
        /// only, for the start-up check of an input whose source is gone. That check comes before
        /// <c>--resolution auto</c> is measured, so a cache of either resolution's settings passes it.
        /// </summary>
        internal static SpectraCacheRejection CheckDemuxCache(string inputFile, OspreyConfig config)
        {
            var rejection = CheckDemuxHeader(inputFile, config);
            if (rejection != SpectraCacheRejection.DemuxSettingsChanged || !config.DetectResolution)
                return rejection;
            return MatchesResolution(inputFile, config, ResolutionMode.HRAM) ||
                   MatchesResolution(inputFile, config, ResolutionMode.UnitResolution)
                ? SpectraCacheRejection.None
                : rejection;
        }

        /// <summary>
        /// The resolution an input's demultiplexed cache was written at, for <c>--resolution auto</c> when the run has
        /// nothing else to measure it from; null when no input's cache tells.
        /// </summary>
        internal static ResolutionDetection RecordedResolution(OspreyConfig config)
        {
            if (config.DemuxMode == DemuxMode.off || config.InputFiles == null)
                return null;
            foreach (string inputFile in config.InputFiles)
            {
                bool hram = MatchesResolution(inputFile, config, ResolutionMode.HRAM);
                // ProteoWizard's demultiplexer takes no tolerance from the resolution, so both match its cache.
                if (hram != MatchesResolution(inputFile, config, ResolutionMode.UnitResolution))
                {
                    return new ResolutionDetection(hram ? ResolutionMode.HRAM : ResolutionMode.UnitResolution, inputFile, null)
                        { ScoresPath = SpectraCache.GetDemuxCachePath(inputFile) };
                }
            }
            return null;
        }

        private static bool MatchesResolution(string inputFile, OspreyConfig config, ResolutionMode mode)
        {
            var candidate = config.ShallowClone();
            candidate.ApplyResolutionMode(mode);
            return CheckDemuxHeader(inputFile, candidate) == SpectraCacheRejection.None;
        }

        private static SpectraCacheRejection CheckDemuxHeader(string inputFile, OspreyConfig config)
        {
            return SpectraCache.CheckHeader(SpectraCache.GetDemuxCachePath(inputFile), inputFile,
                ExpectedDescriptor(config));
        }

        /// <summary>
        /// Given the run's valid <c>.spectra.bin</c> index, returns the index to search.
        /// </summary>
        /// <param name="inputFile">The source data file.</param>
        /// <param name="rawIndex">Index over the <c>.spectra.bin</c>.</param>
        /// <param name="parsed">
        /// The spectra just parsed from the source, when the <c>.spectra.bin</c> was written
        /// in this call; null on a cache hit, in which case they are read back from the cache.
        /// </param>
        /// <param name="parseSeconds">Wall time of that parse, or NaN on a cache hit.</param>
        /// <param name="ctx">Pipeline context for the settings and the log.</param>
        /// <param name="concurrentReads">Files on lanes at once (<c>--task SpectraCache</c>, or scoring with
        /// <c>--parallel-files</c>), which share the search's threads; the output does not depend on it.</param>
        /// <param name="cacheOnly">For <c>--task SpectraCache</c>, which searches nothing: with demux off an overlapping run
        /// is a warning, not refused.</param>
        internal static SpectraWindowIndex Resolve(string inputFile, SpectraWindowIndex rawIndex,
            SpectrumFileResult parsed, double parseSeconds, PipelineContext ctx, int concurrentReads = 1, bool cacheOnly = false)
        {
            var scheme = DetectScheme(rawIndex);
            bool demux = ctx.Config.DemuxMode != DemuxMode.off;
            if (IsMultiplexed(inputFile, rawIndex, parsed, demux) == true)
            {
                string message = string.Format(demux
                        ? OspreyTasksResources.DemuxCacheBuilder_Resolve___0___is_a_multiplexed__MSX__run__which_Osprey_s_demultiplexer_cannot_separate_
                        : OspreyTasksResources.DemuxCacheBuilder_Resolve___0___is_a_multiplexed__MSX__run_searched_as_acquired_,
                    Path.GetFileName(inputFile), ENV_ENGINE + @"=" + PWIZ_ENGINE, OspreyArgNames.Text(OspreyArgNames.DEMUX),
                    CMD_MSCONVERT_DEMULTIPLEX);
                if (demux)
                    throw new UserMessageException(message);
                ctx.LogWarning(message);
            }
            if (!demux)
            {
                if (!cacheOnly)
                {
                    ThrowIfOverlapping(inputFile, scheme);
                }
                else if (scheme.Kind == DemuxSchemeKind.overlapping)
                {
                    ctx.LogWarning(string.Format(
                        OspreyTasksResources.DemuxCacheBuilder_Resolve___0___was_acquired_with_overlapping_isolation_windows_and_is_cached_as_acquired_,
                        Path.GetFileName(inputFile), OspreyArgNames.Text(OspreyArgNames.DEMUX)));
                }
                return rawIndex;
            }
            if (scheme.Kind == DemuxSchemeKind.non_overlapping)
            {
                ctx.LogInfo(string.Format(
                    OspreyTasksResources.DemuxCacheBuilder_Resolve_Isolation_windows_of__0__do_not_overlap__searching_as_acquired_,
                    Path.GetFileName(inputFile)));
                return rawIndex;
            }

            var parameters = CreateParams(ctx.Config);
            parameters.Threads = Math.Max(1, parameters.Threads / Math.Max(1, concurrentReads));
            string descriptor = parameters.Descriptor;
            string demuxPath = SpectraCache.GetDemuxCachePath(inputFile);
            List<Spectrum> ms2;
            List<MS1Spectrum> ms1;
            if (parsed != null)
            {
                ms2 = parsed.Ms2Spectra;
                ms1 = parsed.Ms1Spectra;
            }
            else
            {
                var loaded = SpectraCache.LoadSpectraCache(rawIndex.CachePath, inputFile);
                if (loaded == null)
                {
                    throw new IOException(string.Format(
                        OspreyTasksResources.DemuxCacheBuilder_Resolve_Could_not_read___0___to_demultiplex_it_, rawIndex.CachePath));
                }
                ms2 = loaded.Ms2Spectra;
                ms1 = loaded.Ms1Spectra;
            }

            IReadOnlyList<SpectrumAcquisition> acquisitions = null;
            if (parameters.Engine == DemuxEngine.weighted && parameters.IonsFromFillTime)
                acquisitions = AcquisitionsOf(inputFile, rawIndex, parsed, ms2, ctx);

            var stopwatch = Stopwatch.StartNew();
            var result = Demultiplexer.Demultiplex(ms2, parameters, acquisitions);
            double demuxSeconds = stopwatch.Elapsed.TotalSeconds;
            LogSummary(inputFile, result, parameters, demuxSeconds, parseSeconds, ctx);
            WarnIonScale(inputFile, result.Statistics.IonScale, ctx);

            SpectraCache.SaveSpectraCache(demuxPath, result.Spectra, ms1, inputFile, descriptor);
            var index = SpectraWindowIndex.BuildFromCache(demuxPath, inputFile, out var reason, descriptor);
            if (index == null)
            {
                throw new IOException(string.Format(
                    OspreyTasksResources.DemuxCacheBuilder_Resolve_Could_not_index_the_demultiplexed_spectra_cache___0___just_written___1__,
                    demuxPath, SpectraCacheException.Describe(reason)));
            }
            return index;
        }

        /// <summary>
        /// The larger of the run's <c>.spectra.bin</c> and demultiplexed cache, either of which it
        /// can be searched from, for sizing a run without its source; the <c>.spectra.bin</c>
        /// path when neither exists.
        /// </summary>
        internal static string GetLargestCachePath(string inputFile)
        {
            string plainPath = SpectraCache.GetCachePath(inputFile);
            string demuxPath = SpectraCache.GetDemuxCachePath(inputFile);
            return FileLengthOrZero(demuxPath) > FileLengthOrZero(plainPath) ? demuxPath : plainPath;
        }

        /// <summary>
        /// For a reader that found only the <c>.spectra.bin</c> while <c>--demux</c> is on:
        /// fine when the run does not overlap, an error when it does, because the demultiplexed
        /// cache the earlier stages searched is missing.
        /// </summary>
        internal static void ThrowIfDemuxCacheMissing(string inputFile, SpectraWindowIndex rawIndex,
            PipelineContext ctx)
        {
            if (ctx.Config.DemuxMode == DemuxMode.off)
            {
                ThrowIfOverlapping(inputFile, DetectScheme(rawIndex));
                return;
            }
            bool demultiplexed = UsesPwizEngine(ctx.Config)
                ? PwizDemuxCache.IsDemultiplexedRun(inputFile, rawIndex, ctx.Config)
                : DetectScheme(rawIndex).Kind == DemuxSchemeKind.overlapping;
            if (demultiplexed)
            {
                throw new SpectraCacheException(string.Format(
                    OspreyTasksResources.DemuxCacheBuilder_ThrowIfDemuxCacheMissing___0___is_demultiplexed__but_its_demultiplexed_spectra_cache___1___is_missing_or_stale_,
                    Path.GetFileName(inputFile), SpectraCache.GetDemuxCachePath(inputFile),
                    OspreyArgNames.TaskText(PerFileScoringTask.TASK_NAME), OspreyArgNames.Text(OspreyArgNames.DEMUX)),
                    SpectraCacheRejection.Absent, SpectraCache.GetDemuxCachePath(inputFile));
            }
        }

        /// <summary>
        /// Each MS2 spectrum's fill time and ion response, for counting its ions: from the parse just done, else from
        /// the acquisition sidecar beside the <c>.spectra.bin</c>, else read from the source's metadata (a cache
        /// written before the sidecar existed) and saved beside it. Refused when the source is gone too: ions counted
        /// any other way demultiplex differently, and the cache's descriptor would not say so. The fixed count of
        /// <see cref="OspreyEnvironment.DemuxCountsPerIon"/> is the way on, since the descriptor records it.
        /// </summary>
        private static IReadOnlyList<SpectrumAcquisition> AcquisitionsOf(string inputFile,
            SpectraWindowIndex rawIndex, SpectrumFileResult parsed, List<Spectrum> ms2, PipelineContext ctx)
        {
            var info = parsed?.Acquisition;
            if (info == null)
            {
                string sidecarPath = AcquisitionSidecar.PathFor(rawIndex.CachePath);
                info = AcquisitionSidecar.Load(sidecarPath, inputFile);
                if (info == null)
                {
                    if (!File.Exists(inputFile) && !Directory.Exists(inputFile))
                    {
                        throw new UserMessageException(string.Format(
                            OspreyTasksResources.DemuxCacheBuilder_AcquisitionsOf_Cannot_demultiplex__0___its_fill_times___1___are_missing_and_so_is_its_source_,
                            Path.GetFileName(inputFile), sidecarPath, ENV_COUNTS_PER_ION, DemuxParams.DEFAULT_COUNTS_PER_ION));
                    }
                    ctx.LogInfo(string.Format(OspreyTasksResources.DemuxCacheBuilder_AcquisitionsOf_Reading_the_fill_times_of__0__, Path.GetFileName(inputFile)));
                    info = SpectrumFileReader.ReadAcquisition(inputFile);
                    SaveAcquisition(sidecarPath, info, inputFile, ctx);
                }
            }

            var responses = new Dictionary<string, double>();
            var acquisitions = new SpectrumAcquisition[ms2.Count];
            for (int i = 0; i < acquisitions.Length; i++)
            {
                if (!info.TryGet(ms2[i].ScanNumber, out double fillTimeMs, out string analyzer))
                {
                    acquisitions[i] = new SpectrumAcquisition(double.NaN, double.NaN);
                    continue;
                }
                if (!responses.TryGetValue(analyzer, out double alpha))
                {
                    alpha = IonResponse.Of(IonResponse.KindOf(analyzer));
                    responses.Add(analyzer, alpha);
                }
                acquisitions[i] = new SpectrumAcquisition(fillTimeMs, alpha);
            }
            return acquisitions;
        }

        /// <summary>
        /// Writes the acquisition sidecar beside a <c>.spectra.bin</c>. A failure costs only a metadata re-read on a
        /// later demultiplexing run, so it is a warning.
        /// </summary>
        internal static void SaveAcquisition(string sidecarPath, AcquisitionInfo info, string inputFile,
            PipelineContext ctx)
        {
            try
            {
                AcquisitionSidecar.Save(sidecarPath, info, inputFile);
            }
            catch (Exception ex)
            {
                ctx.LogWarning(string.Format(OspreyTasksResources.DemuxCacheBuilder_SaveAcquisition_Failed_to_save__0____1_, sidecarPath, ex.Message));
            }
        }

        /// <summary>
        /// The run's scheme from every distinct window it recorded, not just the first cycle's: a staggered run's offset set
        /// only appears after the first set has been acquired. Without its full-range MS2 scans, which are no part of a
        /// stagger (<see cref="Demultiplexer.Demultiplex"/> passes them through) and make ordinary DIA look like one.
        /// </summary>
        private static DemuxScheme DetectScheme(SpectraWindowIndex index)
        {
            return DemuxSchemeDetector.Detect(DemuxSchemeDetector.WithoutFullRangeWindows(index.IsolationWindows));
        }

        /// <summary>
        /// Whether a run is MSX, its MS2 spectra isolating several windows each, which the spectra cache does not
        /// record: from the parse just done, else the spectra read ahead, else the acquisition sidecar beside the
        /// <c>.spectra.bin</c>, else, with <paramref name="probeSource"/>, the first spectra of the source. Null when
        /// none of them tells.
        /// </summary>
        private static bool? IsMultiplexed(string inputFile, SpectraWindowIndex rawIndex, SpectrumFileResult parsed,
            bool probeSource)
        {
            var multiplexed = parsed?.Acquisition?.IsMultiplexed ?? RecordedMultiplexed(inputFile, rawIndex);
            return multiplexed == null && probeSource ? SpectrumFileReader.TryDetectMultiplexed(inputFile) : multiplexed;
        }

        /// <summary>Whether a run is MSX as its index or the acquisition sidecar beside its cache records it, or null.</summary>
        internal static bool? RecordedMultiplexed(string inputFile, SpectraWindowIndex rawIndex)
        {
            if (rawIndex.IsMultiplexed != null || rawIndex.CachePath == null)
                return rawIndex.IsMultiplexed;
            return AcquisitionSidecar.Load(AcquisitionSidecar.PathFor(rawIndex.CachePath), inputFile)?.IsMultiplexed;
        }

        private static void ThrowIfOverlapping(string inputFile, DemuxScheme scheme)
        {
            if (scheme.Kind != DemuxSchemeKind.overlapping)
                return;
            throw new UserMessageException(string.Format(
                OspreyTasksResources.DemuxCacheBuilder_ThrowIfOverlapping___0___was_acquired_with_overlapping_isolation_windows___1__fold___2__windows_over__3__bins___Searche,
                Path.GetFileName(inputFile), scheme.OverlapFactor, scheme.Windows.Count, scheme.Bins.Count,
                OspreyArgNames.Text(OspreyArgNames.DEMUX)));
        }

        private static void LogSummary(string inputFile, DemuxResult result, DemuxParams parameters,
            double demuxSeconds, double parseSeconds, PipelineContext ctx)
        {
            var scheme = result.Scheme;
            var stats = result.Statistics;
            double minWidth = scheme.Bins.Min(b => b.Width);
            double maxWidth = scheme.Bins.Max(b => b.Width);
            ctx.LogInfo(string.Format(
                OspreyTasksResources.DemuxCacheBuilder_LogSummary_Demultiplexing__0____1__fold_overlap___2__windows_into__3__bins_of__4_F3___5_F3__Th,
                Path.GetFileName(inputFile), scheme.OverlapFactor, scheme.Windows.Count,
                scheme.Bins.Count, minWidth, maxWidth));
            if (parameters.Engine == DemuxEngine.weighted)
            {
                ctx.LogInfo(string.Format(
                    OspreyTasksResources.DemuxCacheBuilder_LogSummary____0_N0__MS2_spectra_____1_N0____2_N0__fragment_channels___3_N0__solved___4_P2__of__5_E3__ions_passe,
                    stats.SpectraIn, stats.SpectraOut, stats.Channels, stats.ChannelsSolved,
                    stats.IonsPassedThrough / Math.Max(stats.IonsIn, 1e-30), stats.IonsIn));
            }
            else
            {
                double channels = Math.Max(1, stats.Channels);
                ctx.LogInfo(string.Format(
                    OspreyTasksResources.DemuxCacheBuilder_LogSummary____0_N0__MS2_spectra_____1_N0____2_N0__channel_solves___3_P1__zero___4_P1__unconstrained___5_P1__act,
                    stats.SpectraIn, stats.SpectraOut, stats.Channels, stats.ZeroSolves / channels,
                    stats.UnconstrainedSolves / channels, stats.ActiveSetSolves / channels,
                    stats.IterationCapSolves, stats.Geometries));
            }
            if (stats.FullRangeSpectra > 0)
            {
                ctx.LogInfo(string.Format(
                    OspreyTasksResources.DemuxCacheBuilder_LogSummary___Kept__0_N0__full_range_MS2_spectra_as_acquired, stats.FullRangeSpectra));
            }
            // The timing gate: demux against the parse it follows decides whether the solver
            // needs more than scalar code.
            string parse = double.IsNaN(parseSeconds)
                ? @"no parse (cache hit)"
                : string.Format(@"parse {0:F1}s, ratio {1:F2}", parseSeconds, demuxSeconds / Math.Max(parseSeconds, 1e-9));
            ctx.LogInfo(string.Format(OspreyTasksResources.DemuxCacheBuilder_LogSummary___Demultiplexed_in__0_F1_s_with__1__threads___2____3_,
                demuxSeconds, parameters.Threads, parse, parameters.Descriptor));
        }

        /// <summary>
        /// Says when the run's ions could not all be counted from its fill times and its analyzer's response, which the
        /// cache's descriptor, made of the settings alone, does not tell.
        /// </summary>
        private static void WarnIonScale(string inputFile, IonScaleSummary scale, PipelineContext ctx)
        {
            if (scale == null)
                return;
            string fileName = Path.GetFileName(inputFile);
            if (scale.WithoutFillTime > 0 && scale.WithoutFillTime == scale.Spectra)
            {
                ctx.LogWarning(string.Format(
                    OspreyTasksResources.DemuxCacheBuilder_WarnIonScale_No_MS_MS_spectrum_of___0___reports_a_fill_time,
                    fileName, scale.IntensityPerIon, ENV_COUNTS_PER_ION));
            }
            else if (scale.WithoutFillTime > 0)
            {
                ctx.LogWarning(string.Format(
                    OspreyTasksResources.DemuxCacheBuilder_WarnIonScale__0_N0__of__1_N0__MS_MS_spectra_of___2___report_no_fill_time,
                    scale.WithoutFillTime, scale.Spectra, fileName, scale.IntensityPerIon));
            }
            if (scale.IsResponseAssumed)
            {
                ctx.LogWarning(string.Format(
                    OspreyTasksResources.DemuxCacheBuilder_WarnIonScale_The_mass_analyzer_of___0___is_not_one_Osprey_knows,
                    fileName, scale.IntensityPerIon));
            }
        }

        private static bool IsPwizEngine(string engine)
        {
            return string.Equals(engine?.Trim(), PWIZ_ENGINE, StringComparison.OrdinalIgnoreCase);
        }

        private static double ParseOverride(string value, string variable, double defaultValue)
        {
            if (string.IsNullOrWhiteSpace(value))
                return defaultValue;
            if (double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
                parsed > 0 && !double.IsInfinity(parsed))
                return parsed;
            throw new UserMessageException(string.Format(
                OspreyTasksResources.DemuxCacheBuilder_ParseOverride__0___1__is_not_a_positive_number, variable, value));
        }

        private static TEnum ParseOverride<TEnum>(string value, string variable, TEnum defaultValue)
            where TEnum : struct, Enum
        {
            if (string.IsNullOrWhiteSpace(value))
                return defaultValue;
            if (Enum.TryParse(value.Trim(), true, out TEnum parsed) && Enum.IsDefined(typeof(TEnum), parsed))
                return parsed;
            throw new UserMessageException(string.Format(OspreyTasksResources.DemuxCacheBuilder_ParseOverride__0___1__is_not_one_of___2_,
                variable, value, string.Join(@", ", Enum.GetNames(typeof(TEnum)))));
        }

        private static long FileLengthOrZero(string path)
        {
            try
            {
                return File.Exists(path) ? new FileInfo(path).Length : 0;
            }
            catch (IOException)
            {
                return 0;
            }
        }
    }
}

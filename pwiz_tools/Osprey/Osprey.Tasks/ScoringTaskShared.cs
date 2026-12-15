/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Chromatography;
using pwiz.Osprey.Core;
using pwiz.Osprey.FDR;
using pwiz.Osprey.FDR.ModelDiagnostics;
using pwiz.Osprey.IO;
using pwiz.Osprey.Scoring;

namespace pwiz.Osprey.Tasks
{
    /// <summary>
    /// The shared plumbing the scoring tasks (<see cref="PerFileScoringTask"/>,
    /// <see cref="PerFileRescoreTask"/>, <see cref="FirstPassFdrTask"/>) once
    /// inherited from the retired <c>AbstractScoringTask</c> base: the mzML read
    /// gate, the PIN feature width + base-id mask constants, the isolation-window
    /// extractor, and the nearest-MS1 lookup. None of it needs instance state, so
    /// it lives here as <c>internal static</c> rather than in a base class --
    /// removing the inheritance edge that invited feature-envy. The actual scoring
    /// BEHAVIOR lives in <see cref="ScoringPipeline"/> (composition, debt-paydown
    /// PR 7); tasks reach it through <see cref="Pipeline"/> and call its methods
    /// directly.
    /// </summary>
    internal static class ScoringTaskShared
    {
        // Internal so the scoring tasks share the single PIN feature width without
        // redeclaring it. Derives from the single source of truth in
        // Osprey.Scoring so the two cannot drift.
        internal const int NUM_PIN_FEATURES = OspreyFeatureCalculators.FeatureCount;

        // EntryId encodes target/decoy in the high bit; base_id is the lower 31
        // bits, shared by a target and its paired decoy.
        internal const uint BASE_ID_MASK = 0x7FFFFFFFu;

        // Serializes input parsing across concurrent ProcessFile() calls (mzML or
        // vendor raw; the name predates vendor reading). Reading a spectrum file is
        // disk-bound and sequential, so 3 files parsing in parallel means 3
        // sequential scans fighting for the same head/cache. Gating the parse step
        // funnels the disk-bound work into one stream at a time while leaving the
        // subsequent main-search phase free to run in parallel across files.
        internal static readonly SemaphoreSlim s_mzmlReadGate = new SemaphoreSlim(1, 1);

        // One library identity per loaded library, shared by every reader of a stub layout file.
        private static readonly ConditionalWeakTable<List<LibraryEntry>, LibraryIdentity> STUB_IDENTITIES =
            new ConditionalWeakTable<List<LibraryEntry>, LibraryIdentity>();

        /// <summary>
        /// The library identity a reader of a stub layout scores parquet takes each row's peptide,
        /// charge and decoy flag from, under per-run first-pass models,
        /// where a run's scores parquet and its reconciled parquet are both stubs with no peptide
        /// column; null otherwise, so every other run reads its files as it always has. Built once
        /// per loaded library.
        /// </summary>
        internal static LibraryIdentity StubIdentityFor(PipelineContext ctx)
        {
            return StubIdentityFor(ctx.Get<FullLibrary>().Value);
        }

        /// <summary>
        /// The library identity of <paramref name="library"/>, for a reader that runs before the
        /// library is published to the context.
        /// </summary>
        internal static LibraryIdentity StubIdentityFor(List<LibraryEntry> library)
        {
            return STUB_IDENTITIES.GetValue(library, l => new LibraryIdentity(l));
        }

        // One per loaded library, as for the identity it is built on.
        private static readonly ConditionalWeakTable<List<LibraryEntry>, StubRunPeptideQ> STUB_RUN_PEPTIDE_QS =
            new ConditionalWeakTable<List<LibraryEntry>, StubRunPeptideQ>();

        /// <summary>
        /// What a reader of a first-pass stub scores parquet computes each row's run peptide
        /// q-value with, since the stub stores the score and the run precursor q-value only.
        /// </summary>
        internal static StubRunPeptideQ StubRunPeptideQFor(PipelineContext ctx)
        {
            return StubRunPeptideQFor(ctx.Get<FullLibrary>().Value);
        }

        /// <summary>
        /// <see cref="StubRunPeptideQFor(PipelineContext)"/> for a reader that runs before the
        /// library is published to the context.
        /// </summary>
        internal static StubRunPeptideQ StubRunPeptideQFor(List<LibraryEntry> library)
        {
            return STUB_RUN_PEPTIDE_QS.GetValue(library,
                l => new StubRunPeptideQ(StubIdentityFor(l), PercolatorQValues.ComputeRunPeptideQvalues));
        }

        /// <summary>
        /// The metadata of the FDR classifier's features - the unmasked PIN features, in the order
        /// <see cref="ParquetScoreCache.LoadPinFeaturesFromParquet"/> lays out each vector -
        /// so the model, its diagnostics and the feature report name the columns it trained on.
        /// </summary>
        internal static OspreyFeatureInfo[] FdrFeatureInfos(OspreyConfig config)
        {
            return PinFeatureMask.For(config).SelectFdrFeatures(
                OspreyFeatureCalculators.BuildFeatureInfos(ParquetScoreCache.PIN_FEATURE_NAMES));
        }

        /// <summary>
        /// Build the <see cref="ScoringPipeline"/> the tasks score through, wired
        /// to the run's log sink and (optional) diagnostics seam, and computing only
        /// the core features and the families of the PIN features the scores parquet records
        /// (<see cref="PinFeatureSelection.IsComputed"/>); the writer drops the rest of each family.
        /// The rows carry their reference XIC only in a run that writes it
        /// (<see cref="ParquetScoreCache.WritesReferenceXic"/>).
        /// Cheap: the pipeline only carries those references, so constructing one per
        /// scoring call matches the former per-call construction inside the base
        /// class forwarders exactly.
        /// </summary>
        internal static ScoringPipeline Pipeline(PipelineContext ctx)
        {
            var features = PinFeatureMask.For(ctx.Config);
            return new ScoringPipeline(ctx, ctx.Diagnostics as IScoringDiagnostics,
                features.ComputedFeatureFlags(),
                ParquetScoreCache.WritesReferenceXic(ctx.Config), features.VectorSlots());
        }

        /// <summary>
        /// Find the MS1 spectrum with retention time closest to the given RT.
        /// Assumes MS1 spectra are sorted by RT. Thin forwarder to the single
        /// implementation in Core (<see cref="MS1Spectrum.FindNearest"/>) so the
        /// scoring harness and the <c>Calibrator</c> share one binary search /
        /// tie-break and cannot drift.
        /// </summary>
        internal static MS1Spectrum FindNearestMs1(List<MS1Spectrum> ms1Spectra, double rt)
        {
            return MS1Spectrum.FindNearest(ms1Spectra, rt);
        }

        /// <summary>
        /// Unless the run writes spectra caches (<c>--spectra-cache on</c>), starts a reader that reads
        /// those of a per-file stage's <paramref name="inputs"/> that have no spectra cache ahead of
        /// its <paramref name="lanes"/>; a no-op when every input has one. Pair with <see cref="EndPrefetch"/> in a
        /// finally, and release each file with <see cref="ReleasePrefetched"/> when its lane is done
        /// with it. Writing the cache from the read-ahead spectra was measured and not kept: at 82
        /// SEA-AD Astral files on a spinning disk the writes slowed the reads beside them, and scoring
        /// took 9,526 s against 9,739 s for the read-back path below and 8,175 s writing nothing.
        /// <paramref name="readAhead"/> is how many files' spectra beyond one per lane the reader may
        /// hold; null for <see cref="OspreyEnvironment.ReadAhead"/>.
        /// </summary>
        internal static void StartPrefetch(IEnumerable<string> inputs, int lanes, PipelineContext ctx,
            double? readAhead = null)
        {
            // A multiplexed run is read demultiplexed into its own cache by the stage's own read
            // (DemuxCache), so under --demux the reader would only read it a second time.
            if (ctx.Config.SpectraCache || ctx.Config.DemuxMode != DemuxMode.off)
                return;
            // A cache that exists is read where it is needed, and one found stale there is read from
            // its source there. An input with no source here (a node shipped neither) is left to the
            // stage's own read, which reports the missing cache.
            var uncached = inputs.Where(inputFile => (File.Exists(inputFile) || Directory.Exists(inputFile)) &&
                                                     !File.Exists(SpectraCache.GetCachePath(inputFile)) &&
                                                     !File.Exists(SpectraCache.GetDemuxCachePath(inputFile))).ToList();
            if (uncached.Count == 0)
                return;
            ctx.RunPlan.Prefetcher = new SpectraPrefetcher(uncached, lanes, DemuxCache.CreateParams(ctx.Config), ctx,
                readAhead ?? OspreyEnvironment.ReadAhead);
        }

        /// <summary>
        /// The file a stage after scoring reads <paramref name="inputFile"/>'s spectra from: its
        /// <c>.spectra.bin</c> when there is one, else the data file itself. For declaring a task's
        /// inputs and for keying an output on the spectra it was made from.
        /// </summary>
        internal static string SpectraSourcePath(string inputFile)
        {
            string cachePath = SpectraCache.GetCachePath(inputFile);
            return File.Exists(cachePath) || !(File.Exists(inputFile) || Directory.Exists(inputFile)) ? cachePath : inputFile;
        }

        /// <summary>Stops the reader <see cref="StartPrefetch"/> started, if any.</summary>
        internal static void EndPrefetch(PipelineContext ctx)
        {
            var prefetcher = ctx.RunPlan.Prefetcher;
            ctx.RunPlan.Prefetcher = null;
            prefetcher?.Dispose();
        }

        /// <summary>Gives back whatever memory the reader still holds for <paramref name="inputFile"/>.</summary>
        internal static void ReleasePrefetched(string inputFile, PipelineContext ctx)
        {
            ctx.RunPlan.Prefetcher?.Release(inputFile);
        }

        /// <summary>
        /// Gives back the spectra the reader holds for <paramref name="inputFile"/> while its lane
        /// goes on working on the file; <see cref="ReleasePrefetched"/> still ends the lane's hold.
        /// </summary>
        internal static void ReleasePrefetchedSpectra(string inputFile, PipelineContext ctx)
        {
            ctx.RunPlan.Prefetcher?.ReleaseSpectra(inputFile);
        }

        /// <summary>
        /// Ensure a valid <c>.spectra.bin</c> cache exists for the input and return a
        /// streaming <see cref="SpectraWindowIndex"/> over it (per-window MS2 offsets, plus
        /// MS1 and the run's isolation windows) WITHOUT materializing the full MS2
        /// <c>List&lt;Spectrum&gt;</c>. On a cache hit (the common re-run path) the file is only
        /// header-indexed; on a miss the input is parsed once - mzML or vendor raw, whichever
        /// <see cref="SpectrumFileReader"/> selects - (gated across parallel files),
        /// written to the cache, then indexed and the parsed list dropped. Stages 1-4
        /// (calibration + scoring) stream each isolation window from the returned index. The
        /// full resident load survives only in Stage-6 rescore
        /// (<see cref="LoadSpectraForRescore"/>, a separate follow-up).
        ///
        /// Unless the run writes spectra caches (<c>--spectra-cache on</c>) a miss writes nothing and
        /// scores from the spectra read: those
        /// the stage's <see cref="SpectraPrefetcher"/> read ahead, or this method's own read.
        ///
        /// Shared here rather than owned by <see cref="PerFileScoringTask"/> because
        /// <see cref="SpectraCacheTask"/> (<c>--task SpectraCache</c>) builds exactly the
        /// same caches. Two copies would let the staging path and the scoring path drift,
        /// which is precisely what a raw-vs-mzML parity check must be able to rule out.
        /// </summary>
        internal static SpectraWindowIndex EnsureSpectraCache(string inputFile, bool serializeMzmlRead,
            out int unsortedCount, PipelineContext ctx, int concurrentReads = 1, bool alwaysWriteCache = false)
        {
            unsortedCount = 0;
            // With --demux auto, a valid demultiplexed cache is all the search needs, so a run
            // staged demultiplexed can be searched after its source and .spectra.bin are gone.
            // concurrentReads: files read at once on other lanes, which share the solve threads.
            var demultiplex = DemuxCache.CreateParams(ctx.Config, serializeMzmlRead ? 1 : concurrentReads);
            var demuxHit = DemuxCache.TryOpen(inputFile, ctx);
            if (demuxHit != null)
                return demuxHit;

            // The run writes no cache: the spectra the stage's reader read ahead, when it read this
            // file.
            var prefetched = ctx.RunPlan.Prefetcher?.Take(inputFile, true, out unsortedCount);
            if (prefetched != null)
                return prefetched;

            // Shared GetCachePath so the write and the rescore read (PerFileRescoreTask)
            // derive an identical filename + directory (ArtifactPaths redirects the dir).
            string cachePath = SpectraCache.GetCachePath(inputFile);
            if (File.Exists(cachePath))
            {
                try
                {
                    // Cache hit: index the file directly (header pass only) -- never build the
                    // full MS2 list. Returns null when stale/invalid (bad magic/version or the
                    // source fingerprint changed), which falls through to a re-parse below.
                    var hit = SpectraWindowIndex.BuildFromCache(cachePath, inputFile);
                    // With --demux auto, the .spectra.bin of a multiplexed run (written by an
                    // earlier run without it) is not what this search reads: fall through and
                    // read the run demultiplexed.
                    if (hit != null && !DemuxCache.IsDemultiplexedRun(hit, ctx.Config))
                    {
                        ctx.LogInfo(string.Format(OspreyTasksResources.ScoringTaskShared_EnsureSpectraCache_Streaming_spectra_from_cache___0_, cachePath));
                        return hit;
                    }
                    if (hit == null)
                        ctx.LogInfo(OspreyTasksResources.ScoringTaskShared_EnsureSpectraCache_Spectra_cache_stale_or_invalid__re_parsing_the_input_);
                }
                catch (Exception ex)
                {
                    // A present-but-corrupt/truncated cache body (intact header, e.g. an
                    // interrupted write) throws during the index pass; re-parse the input and
                    // rewrite the cache rather than faulting the file. Matches the old
                    // LoadSpectra fallback. Only the miss-path re-index below stays a hard
                    // error, since that indexes a cache we just wrote.
                    ctx.LogWarning(string.Format(
                        OspreyTasksResources.ScoringTaskShared_EnsureSpectraCache_Failed_to_index_spectra_cache___0___Re_parsing_the_input_, ex.Message));
                }
            }

            // Miss/stale/absent: parse the input once (materialized only transiently here),
            // optionally serialized across files, write the cache, then index it and drop the
            // parsed list. The "Processing file N/M: <path>" banner already named the file.
            // SpectrumFileReader reads every format through ProteoWizard and returns the
            // same SpectrumFileResult, so nothing below here knows the source format.
            // Deleting the sources once the caches exist is supported, so reaching a re-parse
            // with no source is a real state, not a bad argument. Say which of the two is
            // wrong - the cache, and why - rather than failing inside the reader on a path
            // that is not there.
            // TODO: name WHY the cache was rejected - a version bump reads very differently
            // from a truncated body. The reader returns a bare bool from every rejection path,
            // so the reason has to be captured by the validity check itself and carried out;
            // re-deriving it here would duplicate that logic and drift from it.
            if (!File.Exists(inputFile) && !Directory.Exists(inputFile))
            {
                throw new InvalidDataException(string.Format(
                    OspreyTasksResources.ScoringTaskShared_EnsureSpectraCache_The_spectra_cache___0___cannot_be_used_and_cannot_be_rebuilt__because_its_source___1___is_,
                    cachePath, inputFile));
            }
            SpectrumFileResult mzmlResult;
            if (serializeMzmlRead)
                s_mzmlReadGate.Wait();
            try
            {
                mzmlResult = SpectrumFileReader.LoadAllSpectra(inputFile, demultiplex);
            }
            finally
            {
                if (serializeMzmlRead)
                    s_mzmlReadGate.Release();
            }
            unsortedCount = mzmlResult.UnsortedSpectrumCount;

            // A multiplexed run is written to its own cache, carrying the settings it was
            // demultiplexed with; any other run to the .spectra.bin as before.
            string demuxDescriptor = null;
            var scheme = mzmlResult.DemultiplexScheme;
            if (scheme != null)
            {
                cachePath = SpectraCache.GetDemuxCachePath(inputFile);
                demuxDescriptor = DemuxCache.Descriptor(demultiplex);
                ctx.LogInfo(string.Format(
                    OspreyTasksResources.ScoringTaskShared_EnsureSpectraCache_Demultiplexed__0____1__isolation_windows_per_cycle_into__2__narrower_windows___3__MS_MS_spectra,
                    Path.GetFileName(inputFile), scheme.SpectraPerCycle * scheme.PrecursorsPerSpectrum,
                    scheme.DemuxWindows, mzmlResult.Ms2Spectra.Count));
            }
            else if (mzmlResult.MultiplexedSchemeNotDemultiplexed != null)
            {
                ctx.LogWarning(string.Format(
                    OspreyTasksResources.ScoringTaskShared_EnsureSpectraCache__0__was_acquired_with_overlapping_isolation_windows_and_is_searched_as_acquired,
                    Path.GetFileName(inputFile), OspreyArgNames.Text(OspreyArgNames.DEMUX)));
            }

            // The run writes no cache: score from the spectra just read - except for
            // --task SpectraCache, whose only output the cache is.
            if (!ctx.Config.SpectraCache && !alwaysWriteCache && scheme == null)
                return SpectraWindowIndex.FromSpectra(mzmlResult.Ms2Spectra, mzmlResult.Ms1Spectra);

            try
            {
                SpectraCache.SaveSpectraCache(cachePath, mzmlResult.Ms2Spectra, mzmlResult.Ms1Spectra, inputFile,
                    demuxDescriptor);
                // Name the file that was just written, the way the library cache does. Without
                // this the only evidence a multi-GB cache was produced is a silent gap in the
                // log, and nothing says WHERE it landed - which matters because --work-dir
                // redirects this path away from the data directory (ArtifactPaths.ResolveCacheDir),
                // so a run can rebuild caches that already exist beside the mzML.
                long cacheBytes = PathEx.GetTargetFileLength(cachePath);
                ctx.LogInfo(string.Format(OspreyTasksResources.ScoringTaskShared_EnsureSpectraCache_Saved_spectra_cache___0__MS2____1__MS1___2__GB__to___3__,
                    mzmlResult.Ms2Spectra.Count, mzmlResult.Ms1Spectra.Count,
                    cacheBytes / 1024.0 / 1024.0 / 1024.0, cachePath));
            }
            catch (Exception ex)
            {
                ctx.LogWarning(string.Format(OspreyTasksResources.ScoringTaskShared_EnsureSpectraCache_Failed_to_save_spectra_cache___0_, ex.Message));
            }

            // Index the just-written cache and stream from it (the parsed MS2 list drops when
            // this method returns). Per-file scoring REQUIRES the cache; if it could not be
            // written/indexed (e.g. a read-only or full output directory, or a failed write),
            // fail clearly -- preserving the underlying error -- rather than silently fall back
            // to a resident load that would OOM a large run.
            SpectraWindowIndex index = null;
            Exception indexError = null;
            try
            {
                index = SpectraWindowIndex.BuildFromCache(cachePath, inputFile, demuxDescriptor);
            }
            catch (Exception ex)
            {
                indexError = ex;
            }
            if (index == null)
            {
                throw new IOException(string.Format(
                    OspreyTasksResources.ScoringTaskShared_EnsureSpectraCache_Could_not_index_the_spectra_cache_for___0____Per_file_scoring_reads_MS_MS_spectra_from___, inputFile, cachePath,
                    ParquetScoreCache.EXT_SCORES, CalibrationIO.EXT), indexError);
            }
            return index;
        }

        /// <summary>
        /// The spectra of a run for a task that starts after Stages 1-4 (the Stage-6 rescore, the
        /// training export). With a <c>.spectra.bin</c>, a streaming
        /// <see cref="SpectraWindowIndex"/> over it, which loads each isolation window's MS2 on
        /// demand instead of materializing the whole ~6 GB resident <c>List&lt;Spectrum&gt;</c>.
        /// With none (the default, <c>--spectra-cache off</c>), the run's data file read again in
        /// full: by the stage's <see cref="SpectraPrefetcher"/> ahead of the lanes, or here. MS1 +
        /// the isolation windows come from the same index, MS1 only when
        /// <paramref name="loadMs1"/>. A worker shipped neither a usable cache nor the data file
        /// cannot be served: throws <see cref="SpectraCacheException"/>, naming
        /// <paramref name="consumer"/> as the stage that needed the spectra.
        /// </summary>
        internal static SpectraWindowIndex LoadSpectraForRescore(string inputFile, string fileName,
            string consumer, bool loadMs1, PipelineContext ctx)
        {
            // A demultiplexed run is rescored from the same demultiplexed cache Stages 1-4
            // searched.
            var demuxIndex = DemuxCache.TryOpen(inputFile, ctx, loadMs1);
            if (demuxIndex != null)
                return demuxIndex;

            // No cache was written for the run: the spectra the stage's reader read ahead.
            var prefetched = ctx.RunPlan.Prefetcher?.Take(inputFile, loadMs1, out _);
            if (prefetched != null)
                return prefetched;
            string cachePath = SpectraCache.GetCachePath(inputFile);
            // With the source here, a run with no usable cache is read from it again in full,
            // whatever --spectra-cache says now: scoring may have run when the setting was off, and it
            // is not re-run to write a cache. With no source here to read (a worker shipped only the
            // cache), the cache is the one way to the spectra, so its absence or rejection is
            // reported below.
            if (File.Exists(inputFile) || Directory.Exists(inputFile))
            {
                // A cache that exists is read here as in scoring; one that cannot be used is passed
                // over for the source.
                SpectraWindowIndex cached = null;
                if (File.Exists(cachePath))
                {
                    try
                    {
                        cached = SpectraWindowIndex.BuildFromCache(cachePath, inputFile, loadMs1, out _);
                    }
                    catch (Exception)
                    {
                        cached = null;
                    }
                }
                // Either way this is the run as acquired: right for a run that is not multiplexed,
                // wrong for one that Stages 1-4 searched demultiplexed, whose own cache is missing.
                if (cached != null)
                {
                    DemuxCache.ThrowIfDemuxCacheMissing(inputFile, cached, ctx);
                    return cached;
                }
                var spectra = SpectrumFileReader.LoadAllSpectra(inputFile);
                if (ctx.Config.DemuxMode != DemuxMode.off && spectra.MultiplexedSchemeNotDemultiplexed != null)
                    throw DemuxCache.DemuxCacheMissing(inputFile);
                return SpectraWindowIndex.FromSpectra(spectra.Ms2Spectra, spectra.Ms1Spectra, loadMs1);
            }

            SpectraWindowIndex index;
            var reason = SpectraCacheRejection.None;
            try
            {
                // Ask for the REASON, not just null. The six rejection rules have different
                // remedies, and a message that lists them all sends the reader to the wrong one:
                // "re-run PerFileScoring" is right for a stale cache and wrong for an absent
                // one, where the cache usually exists and is valid but sits beside the raw data
                // rather than in this worker's directory.
                index = SpectraWindowIndex.BuildFromCache(cachePath, inputFile, loadMs1, out reason);
            }
            catch (Exception ex)
            {
                throw new SpectraCacheException(string.Format(
                    OspreyTasksResources.ScoringTaskShared_LoadSpectraForRescore__0__needs_the_spectra_cache___1___that_PerFileScoring_writes__but_it_could_not_be_read, consumer, cachePath, ex.Message,
                    PerFileScoringTask.TASK_NAME),
                    SpectraCacheRejection.None, cachePath, ex);
            }
            if (index == null)
            {
                // Absence is the one refusal that is usually a LOCATION problem rather than a
                // damaged cache, so it names the flag that fixes it. The others are about the
                // file that is there, and --task SpectraCache is what rebuilds it: PerFileScoring
                // does not declare the cache, so over scoring that is current it only skips.
                string spectraCacheTask = OspreyArgNames.TaskText(SpectraCacheTask.TASK_NAME);
                string remedy = reason == SpectraCacheRejection.Absent
                    ? string.Format(OspreyTasksResources.ScoringTaskShared_LoadSpectraForRescore_The_cache_is_written_beside_its_source_data__so_a___task_worker_whose___output_dir_, fileName, spectraCacheTask,
                        OspreyArgNames.Text(OspreyArgNames.TASK), OspreyArgNames.Text(OspreyArgNames.OUTPUT_DIR),
                        OspreyArgNames.Text(OspreyArgNames.CACHE_DIR), SpectraCache.EXT)
                    : string.Format(OspreyTasksResources.ScoringTaskShared_LoadSpectraForRescore_Run__1__for___0___to_rebuild_it_from_its_source_data_, fileName, spectraCacheTask);
                throw new SpectraCacheException(string.Format(OspreyTasksResources.ScoringTaskShared_LoadSpectraForRescore__0__needs_the_spectra_cache___1___that_PerFileScoring_writes__but__2____3_,
                    consumer, cachePath, SpectraCacheException.Describe(reason), remedy, PerFileScoringTask.TASK_NAME),
                    reason, cachePath);
            }
            // Only the .spectra.bin was found: right for a run that is not multiplexed, wrong
            // for one that Stages 1-4 searched demultiplexed.
            DemuxCache.ThrowIfDemuxCacheMissing(inputFile, index, ctx);
            return index;
        }

        /// <summary>
        /// Load MS2 + MS1 mass calibrations and the original Stage-4 RT
        /// calibration MAD from the sibling .calibration.json that
        /// Stage 2 wrote. Moved unchanged from <c>PerFileRescoreTask</c>, with
        /// <paramref name="consumer"/> naming the stage in the errors. Throws
        /// <see cref="InvalidDataException"/> if the
        /// calibration sidecar is missing or unreadable -- Stage 6
        /// requires the Stage 1-4 calibration to rescore, and silently
        /// falling back to uncalibrated would mask a real configuration
        /// error (the worker's output would diverge from the
        /// straight-through pipeline's output). Mirrors the hard-error
        /// behavior in Rust <c>run_rescore</c> at
        /// <c>osprey/crates/osprey/src/rescore.rs</c>. Individual calibration
        /// sections (Ms1Calibration / Ms2Calibration / RtMad) may still
        /// be absent within the file; those leave the corresponding
        /// out-param at its uncalibrated / null default.
        /// </summary>
        internal static void LoadMassCalibrations(string inputFile, string consumer,
            out MzCalibrationResult ms2Cal, out MzCalibrationResult ms1Cal,
            out double? rtMadFromCalJson)
        {
            ms2Cal = MzCalibrationResult.Uncalibrated();
            ms1Cal = MzCalibrationResult.Uncalibrated();
            rtMadFromCalJson = null;

            // Stage 1-4 wrote the calibration sidecar to the configured output
            // directory (ArtifactPaths), which for a straight-through --output-dir
            // run is NOT the (possibly read-only) input mzML's directory. Resolve
            // it the same way the writer did; fall back to the input's own dir
            // (via GetFullPath so a bare-filename input still yields an absolute
            // dir) when no output dir is configured.
            string parent = !string.IsNullOrEmpty(ArtifactPaths.OutputDir)
                ? ArtifactPaths.OutputDir
                : Path.GetDirectoryName(Path.GetFullPath(inputFile));
            if (string.IsNullOrEmpty(parent))
            {
                throw new InvalidDataException(string.Format(OspreyTasksResources.ScoringTaskShared_LoadMassCalibrations_Cannot_find_the_folder_of_the_calibration_file_for_input___0_____1__needs_the_calibration, inputFile, consumer,
                    PerFileScoringTask.TASK_NAME));
            }
            string calPath = CalibrationIO.CalibrationPathForInput(inputFile, parent);
            if (!File.Exists(calPath))
            {
                throw new InvalidDataException(string.Format(OspreyTasksResources.ScoringTaskShared_LoadMassCalibrations_The_calibration_file__0__for_input__1__was_not_found___2__needs_the_calibration, calPath, inputFile, consumer,
                    PerFileScoringTask.TASK_NAME, OspreyArgNames.TaskText(PerFileScoringTask.TASK_NAME)));
            }

            CalibrationParams calParams;
            try
            {
                calParams = CalibrationIO.LoadCalibration(calPath);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException(string.Format(OspreyTasksResources.ScoringTaskShared_LoadMassCalibrations_Failed_to_read_the_calibration_file__0____1___The_file_exists_but_could_not_be_read__, calPath, ex.Message), ex);
            }

            if (calParams.Ms2Calibration != null && calParams.Ms2Calibration.Calibrated)
                ms2Cal = calParams.Ms2Calibration.ToResult();
            if (calParams.Ms1Calibration != null && calParams.Ms1Calibration.Calibrated)
                ms1Cal = calParams.Ms1Calibration.ToResult();
            // The MAD is what Rust's run_search uses for rt_tolerance
            // derivation; emit it from here (not from the refined cal's
            // abs_residuals) so the C# rescore matches Rust's window
            // size byte-for-byte.
            if (calParams.RtCalibration != null && calParams.RtCalibration.MAD.HasValue)
            {
                rtMadFromCalJson = calParams.RtCalibration.MAD.Value;
            }
        }

        /// <summary>
        /// Resolve a path whose stem matches <paramref name="fileName"/>, used
        /// only as the base for sidecar file naming (the path itself need
        /// not exist). This is the input data file, on every route.
        ///
        /// <para>The parquet-derived fallback below is UNREACHABLE now and is kept
        /// only because removing it is a behaviour change that belongs in its own
        /// commit. It existed for <c>--task FirstPassFDR</c>, which took
        /// <c>--input-scores</c> and so arrived with <c>InputFiles</c> empty; every
        /// task now requires <c>--input</c>, and the <c>fileName</c> keys are
        /// derived from those same inputs, so the loop always matches.</para>
        ///
        /// <para>Lives here rather than on <see cref="FirstPassFdrTask"/> because
        /// <see cref="FirstPassSurvivorLoader"/> needs the same resolution to find a
        /// file's 1st-pass sidecar, and a loader reaching into a task class for it
        /// would be the wrong direction of dependency.</para>
        /// </summary>
        internal static string ResolveSidecarBasePath(
            string fileName,
            IReadOnlyDictionary<string, string> perFileParquetPaths,
            OspreyConfig config)
        {
            // Normal mode: prefer the actual input mzML path so sidecars
            // land next to the source mzML.
            if (config.InputFiles != null)
            {
                foreach (string inputPath in config.InputFiles)
                {
                    if (string.Equals(
                        Path.GetFileNameWithoutExtension(inputPath),
                        fileName,
                        StringComparison.Ordinal))
                    {
                        return inputPath;
                    }
                }
            }
            // KEPT, and the "unreachable since --input-scores retired" note that stood here
            // is not safe to act on. The argument for unreachability is that every task
            // requires --input and the fileName keys are derived from those same inputs, so
            // the loop above always matches. But PerFileRescoreTask documents a SUPPORTED
            // state in which a run's file_name has no input_files stem (WriteUnchangedReconciled
            // returns silently for it), and that is exactly the case this branch answers -
            // deleting it would turn a synthesized sidecar path into null for the one shape
            // that needs it. Establish which of the two is true before removing this; it is a
            // behaviour change either way, and it belongs with the finding that owns that
            // state rather than with the flag retirement that made it look dead.
            if (perFileParquetPaths != null
                && perFileParquetPaths.TryGetValue(fileName, out string parquetPath))
            {
                string parent = Path.GetDirectoryName(parquetPath) ?? @".";
                return Path.Combine(parent, fileName + SpectrumFileReader.EXT_MZML);
            }
            return null;
        }

        /// <summary>
        /// A path from this analysis that resolves to the directory its per-file artifacts go
        /// to, for naming the analysis-wide experiment-scope FDR sidecar
        /// (<see cref="FdrExperimentSidecar.PathFor"/>).
        ///
        /// <para>The FIRST input, on every route. It used to prefer <c>InputScores</c>,
        /// because a distributed <c>--task</c> node was given its inputs as scores parquets
        /// and might have had no data-file list at all; every node is given the same list
        /// now, and both forms resolved to the same directory anyway since the parquets are
        /// written beside the inputs. What matters is only that every phase of one analysis
        /// picks a path that resolves the SAME way - the blib's own directory does not, which
        /// is the bug this exists to avoid.</para>
        /// </summary>
        internal static string ArtifactSiblingPath(OspreyConfig config)
        {
            if (config == null)
                return null;
            if (config.InputFiles != null && config.InputFiles.Count > 0)
                return config.InputFiles[0];
            return null;
        }

        /// <summary>
        /// <c>&lt;blib-stem&gt;&lt;ext&gt;</c> for an analysis-wide artifact: named for the output
        /// blib, in the directory this analysis's per-run artifacts resolve to - the rule doc 00
        /// gives under "Where blib-named experiment-wide artifacts live". Null when there is no
        /// output blib or input to resolve it from.
        /// </summary>
        internal static string AnalysisArtifactPath(OspreyConfig config, string ext)
        {
            string outputBlib = config?.OutputBlib;
            string siblingPath = ArtifactSiblingPath(config);
            if (string.IsNullOrEmpty(outputBlib) || string.IsNullOrEmpty(siblingPath))
                return null;
            string stem = Path.GetFileNameWithoutExtension(outputBlib);
            if (string.IsNullOrEmpty(stem))
                return null;
            string parent = ArtifactPaths.ResolveOutputDir(siblingPath);
            return string.IsNullOrEmpty(parent) ? stem + ext : Path.Combine(parent, stem + ext);
        }

        /// <summary>
        /// The inputs every task of a search declares: the library, and the
        /// <c>--decoy-pairing-manifest</c> when the search names one. Every task loads the library
        /// - <see cref="PerFileScoringTask"/> to score, every later task through that task's
        /// rehydrate, which is how a join node gets the entries its sidecars index into - and the
        /// manifest pairs the library's supplied decoys on that same load. Its identity is also in
        /// the search hash, so a node without it computes another key for every artifact.
        ///
        /// <para>The derived <c>&lt;library-leaf&gt;.blib</c> is NOT declared: it is a cache of the
        /// library (doc 00, "The sidecar file contract"), so a node without one rebuilds it, and a
        /// harness may relay it to save that rebuild.</para>
        /// </summary>
        internal static IEnumerable<string> LibraryInputs(OspreyConfig config)
        {
            if (!string.IsNullOrEmpty(config.LibrarySource?.Path))
                yield return config.LibrarySource.Path;
            if (!string.IsNullOrEmpty(config.DecoyPairingManifestPath))
                yield return config.DecoyPairingManifestPath;
        }

        /// <summary>
        /// Whether this run's Stage-6 rescore hydrates each run from that run's own artifacts.
        /// TRUE means the <c>--input-scores</c> load must NOT build the all-runs bundle: the
        /// rescore loop hydrates per run, and anything the load pre-built would be discarded and
        /// re-read - which is precisely the 8m42s / 17.2 GB an 86-run plate spent before
        /// rescoring its first run.
        ///
        /// <para><b>ONE predicate, read by both sites.</b> The load
        /// (<c>PerFileScoringTask.LoadJoinOnlyScores</c>) and the loop
        /// (<c>PerFileRescoreTask.BuildPerRunHydrate</c>) must agree exactly: if the load skips
        /// the bundle and the loop then takes the join path, the rescore runs against empty
        /// per-file lists and silently produces nothing. Two copies of this test would be a
        /// drift hazard with that as its failure mode, so there is one.</para>
        ///
        /// <para>Two terms exclude a task that reaches this code for a different purpose.
        /// <c>StopAfterStage5</c> is <c>--task FirstPassFDR</c>, which computes rather than
        /// rescores. <c>ExpectReconciledInput</c> is <c>--task SecondPassFDR</c>, whose Stage 7
        /// consumes the whole-run pool. Everything else rescores per run - including the
        /// straight-through pipeline.</para>
        ///
        /// <para>The signal is the SUMMARY'S EXISTENCE rather than how the run was invoked: it is
        /// written when planning ends, so it answers "has the producing phase finished?" the way
        /// an artifact should, and the straight-through pipeline rescores per run like every other
        /// route. An <c>--input-scores</c> term once kept straight-through off this route, because
        /// Stage 7 rebuilt the whole-run pool with cross-run gap-fill; that rebuild is gone, and
        /// the term went with it.</para>
        ///
        /// <para>The summary is probed by header rather than read, so this stays cheap enough to
        /// call from either site. Its ABSENCE returns false rather than failing here: the run is
        /// then already failing for a named reason at <see cref="ReadRetainedBaseIds"/>, and
        /// duplicating that error at a second site would report it twice.</para>
        /// </summary>
        internal static bool CanHydratePerRun(OspreyConfig config)
        {
            // ADMIT, do not exclude. This listed the tasks to keep OUT and so admitted anything
            // unlisted - which is how --task ModelDiagnostics ended up routed down the per-run
            // rescore path and skipped its own regeneration (Astral mode 7: "regeneration
            // changed nothing at all"). It set none of the membership flags of the day,
            // because it is neither a fan-out nor a join; it is a fifth thing, and an
            // exclusion list cannot know about the fifth thing.
            //
            // So the question is asked of the task (ISelectableTask.HydratesPerRun), which
            // fails CLOSED: a task added later answers false until its author decides
            // otherwise, the direction a predicate guarding a memory shape should fail in.
            // The rescore worker and ModelDiagnostics answer true for the same reason: each
            // consumes the per-run survivor loader and nothing else, and admitting them is
            // what stops either falling to the all-runs bundle, which retains every run's
            // survivors and grew 0.10 GB/file on a 446-run cohort - past a 63.7 GB box by file
            // ~310, measured 2026-09-10. The straight-through run (no task) is admitted too;
            // the two joins answer false, which is what used to be a second test on the
            // StopAfterStage5 / ExpectReconciledInput flags here.
            //
            // Safe for ModelDiagnostics for the reason the --model-diagnostics paragraph below
            // gives: the report is FirstPassFDR's DECLARED OUTPUT, folded by
            // FoldDiagnosticsOnly BEFORE Rehydrate is reached, so the per-run arm cannot skip a
            // regeneration the way it did when the report was a side effect of whichever
            // hydrate ran (Astral mode 7).
            if (config.SelectedTask != null && !config.SelectedTask.HydratesPerRun)
                return false;
            // --model-diagnostics is NOT excluded any more, and what changed is where the report
            // comes from rather than anything about this predicate.
            //
            // The exclusion was correct when written: the report was folded from pre-compaction
            // rows DURING the all-runs hydrate, so a per-run hydrate produced no report at all -
            // observed on an 86-run plate as exit 0, 86/86 reconciled parquets, `mdiag=True`, and
            // no HTML. A requested output vanishing while nothing fails is what "never
            // conditionally write an output artifact" forbids, so the mode was held on the old
            // path deliberately, trading memory for correctness.
            //
            // The report is now FirstPassFDR's DECLARED OUTPUT, produced by its own bounded fold
            // (FoldDiagnosticsOnly) rather than as a side effect of whichever hydrate happened to
            // run. A cold analysis folds it in the score pass before this predicate is ever
            // consulted; a resume missing it enters Run and folds it there. Either way the report
            // no longer depends on this answer, so the mode stops paying an O(runs) startup for a
            // coupling that no longer exists.
            //
            // The gate check is mode 3's per-run-hydrate leg, which SKIPPED on all three
            // --model-diagnostics datasets for exactly this reason and must now run and pass.
            return PerRunSurvivorLoaderAvailable(config);
        }

        /// <summary>
        /// Whether the per-run survivor loader can be BUILT at all: the analysis-wide retained
        /// base_id summary is on disk in a shape this build reads. It is what the loader is
        /// assembled from, so its absence means the bounded route does not exist here - no
        /// output blib to name it after, or a summary written by a build with a different
        /// <c>FormatVersion</c>.
        ///
        /// <para>Split out of <see cref="CanHydratePerRun"/> because the two halves of that
        /// predicate answer different questions and one caller needs them apart. The terms above
        /// it are about the ROUTE - which task this is, what it consumes - and a false there
        /// means the run declined a bounded alternative that exists. This term is about DISK
        /// state, and a false here means there was nothing to decline. Only the first is a
        /// defect, which is why FirstPassFDR's rehydrate refuses the two with different errors:
        /// a routing defect for the first, the missing-summary remedy for the second.</para>
        /// </summary>
        internal static bool PerRunSurvivorLoaderAvailable(OspreyConfig config)
        {
            string path = RetainedBaseIdSidecar.PathFor(config.OutputBlib, ArtifactSiblingPath(config));
            return !string.IsNullOrEmpty(path) && RetainedBaseIdSidecar.IsCurrentFormat(path);
        }

        /// <summary>
        /// Whether the stage of type <typeparamref name="T"/> is included in this run - the
        /// one membership rule, <see cref="OspreyConfig.Includes"/>, asked by stage type from
        /// code that has the config and not the instance. True with no selection (the full
        /// pipeline); false when the run's pipeline has no such stage at all, so a standalone
        /// selection (SpectraCache) runs no join.
        /// </summary>
        internal static bool Includes<T>(OspreyConfig config) where T : OspreyTask
        {
            if (config.SelectedTask == null)
                return true;
            return config.Pipeline.OfType<T>().Any(config.Includes);
        }

        /// <summary>
        /// Whether the selected task is a stage of its pipeline that comes AFTER the stage of
        /// type <typeparamref name="T"/>. A position question, answered from the ordered
        /// pipeline the selection was resolved against; false with no selection, for a
        /// selector that is not a stage (it starts the pipeline from its first stage), and
        /// when the pipeline has no such anchor.
        /// </summary>
        internal static bool SelectedStageIsAfter<T>(OspreyConfig config) where T : OspreyTask
        {
            if (config.SelectedTask == null)
                return false;
            var pipeline = config.Pipeline;
            int anchor = -1, selected = -1;
            for (int i = 0; i < pipeline.Count; i++)
            {
                if (anchor < 0 && pipeline[i] is T)
                    anchor = i;
                if (ReferenceEquals(pipeline[i], config.SelectedTask))
                    selected = i;
            }
            return anchor >= 0 && selected > anchor;
        }

        /// <summary>
        /// Every task that starts AFTER Stage 4 - the two joins and the rescore worker. They
        /// are handed a directory of per-run artifacts rather than spectra, so
        /// <see cref="PerFileScoringTask"/> does not run for them; a consumer materializes
        /// its state through <c>ctx.Demand</c>, which routes to its disk load.
        ///
        /// <para>This used to be asked as "were parquets supplied on the command line", which
        /// is the INPUT KIND - the Rust pipeline's way of saying Stage 1-4 was done. The port
        /// says it with <c>--task</c>, and the two seams disagreeing is what let
        /// <c>--task ModelDiagnostics</c> join the pipeline and demand state a diagnostics
        /// fold never publishes. One question, asked of the pipeline: is the selected stage
        /// after per-file scoring in it.</para>
        ///
        /// <para><c>ModelDiagnostics</c> answers false. It is neither a fan-out nor a join but
        /// a render over retained products, and it needs the per-file load to have happened -
        /// which it did by taking <c>-i</c> even while the others took parquets. That
        /// asymmetry was the first symptom of the two seams, and it survives the retirement
        /// as an ordinary position fact rather than as an input-kind accident: a selector
        /// that is not a stage runs the pipeline from its first stage.</para>
        /// </summary>
        internal static bool StartsAfterPerFileScoring(OspreyConfig config)
        {
            return SelectedStageIsAfter<PerFileScoringTask>(config);
        }

        /// <summary>
        /// Which per-run parquet THIS task reads its rows from: the Stage 6
        /// <c>.scores-reconciled.parquet</c> for a stage after the rescore (<c>SecondPassFDR</c>),
        /// the Stage 4 <c>.scores.parquet</c> for the stages that run before Stage 6 has
        /// written one.
        ///
        /// <para>A property of the selection's place in the pipeline, not of what happens to
        /// be on disk. It used to be decided by probing for the reconciled sibling and taking
        /// it where it existed, which gives the right answer only because the pipeline happens
        /// to run the stages in order - the file is absent before Stage 6 and present after.
        /// Re-run <c>--task FirstPassFDR</c> over a directory a previous run completed and the
        /// same probe hands the FIRST pass the survivor SUBSET, roughly 1/52 of its rows, with
        /// nothing to reject it: the version, search and library hashes all match. It then
        /// writes cohort-wide boundary artifacts from that subset and exits 0.</para>
        ///
        /// <para>The two answers are also what an HPC node is SHIPPED. Boundary 3 -&gt; 4 sends
        /// a <c>SecondPassFDR</c> node the reconciled parquets and not the Stage 4 originals -
        /// <c>regression.ps1</c>'s mode-3 chain deletes them from the worker directory before
        /// staging phase 4, so reaching for one fails on a missing file rather than passing
        /// quietly. A <c>FirstPassFDR</c> or <c>PerFileRescoring</c> node gets the originals
        /// and no reconciled sibling exists yet. So on a correct node each task has exactly
        /// one of the two present, and asking the disk cannot distinguish "the artifact for
        /// my pass" from "the only artifact here".</para>
        /// </summary>
        internal static bool ReadsReconciledScores(OspreyConfig config)
        {
            return SelectedStageIsAfter<PerFileRescoreTask>(config);
        }

        /// <summary>
        /// True when THIS process runs Stage 7's join, i.e. when a per-run source published for
        /// that join will actually be folded by something: <see cref="SecondPassFdrTask"/> is
        /// included in this run.
        ///
        /// <para>Asked of the membership rule, so it fails closed: the straight-through
        /// pipeline (no <c>--task</c>, which runs every stage) and the <c>SecondPassFDR</c>
        /// node run it, and so does <c>ModelDiagnostics</c> - not an HPC fan-out node, but a
        /// selector that runs every canonical stage, so it lets <c>SecondPassFDR</c> compute
        /// the pass-2 view, folds the same join and must not be pushed back onto the resident
        /// pool. Every other selection includes only itself, which is the direction a
        /// predicate guarding a memory shape - and, since
        /// <see cref="Stage7StreamAdmittedBeforeRescore"/>, a correctness one - should fail
        /// in.</para>
        ///
        /// <para>The excluded tasks each have a consumer that never arrives.
        /// <c>PerFileScoring</c> and <c>SpectraCache</c> stop before Stage 5.
        /// <c>FirstPassFDR</c> would publish empty per-run lists for a fold that never runs.
        /// A <c>PerFileRescoring</c> worker exits after Stage 6, so a source built there is
        /// never pulled - it only pays for a retained-sidecar read the "entering
        /// PerFileRescoring must cost the same for 1 run as for 446" contract forbids, and
        /// emits a streamed-join marker into a log for a join that did not happen.</para>
        /// </summary>
        internal static bool RunsStage7Join(OspreyConfig config)
        {
            return Includes<SecondPassFdrTask>(config);
        }

        /// <summary>
        /// Each input's scores parquet for THIS task, in input order - see
        /// <see cref="ReadsReconciledScores"/> for which one that is. Reached only by the
        /// three tasks <see cref="StartsAfterPerFileScoring"/> names, so every case has an
        /// answer.
        ///
        /// <para>The derivation <c>--input-scores</c> used to be handed ready-made. Its
        /// directory form globbed a directory and preferred the reconciled sibling per stem;
        /// this is the same list built from the runs the command line names instead of from
        /// whatever a directory happened to hold. The difference matters three times: a
        /// directory with a stray parquet no longer changes the cohort; ORDER is now the
        /// caller's (FirstPassFDR reconciliation is order-sensitive, so a chain must pass a
        /// deterministically sorted list - which is what it already did to get a stable
        /// directory sort); and the per-stem preference is no longer part of it.</para>
        /// </summary>
        internal static List<string> ScoresPathsForInputs(OspreyConfig config)
        {
            var paths = new List<string>(config.InputFiles?.Count ?? 0);
            if (config.InputFiles == null)
                return paths;
            bool reconciled = ReadsReconciledScores(config);
            foreach (string input in config.InputFiles)
            {
                paths.Add(reconciled
                    ? ParquetScoreCache.GetReconciledScoresPath(input)
                    : ParquetScoreCache.GetScoresPath(input));
            }
            return paths;
        }

        /// <summary>
        /// True when the <c>--task SecondPassFDR</c> merge may hand Stage 7 a per-run source
        /// instead of every run's survivors at once.
        ///
        /// <para>This is <see cref="CanHydratePerRun"/>'s answer for the OTHER leg, and the two
        /// are deliberately separate predicates rather than one with a wider admission. They
        /// name different consumers: that one asks whether the RESCORE can hydrate a run at a
        /// time, and excludes <c>ExpectReconciledInput</c> because a Stage 7 node runs no
        /// rescore; this one asks whether the JOIN can fold a run at a time, and admits only
        /// that leg. Widening the first would have told the rescore it may stream on a leg where
        /// it does not run at all.</para>
        ///
        /// <para>Three requirements, and the first is the one that is easy to miss. Every run's
        /// <c>.scores-reconciled.parquet</c> has to be on disk in the survivor-subset shape,
        /// because that parquet IS what a run is rebuilt from and dropped again. It used to be
        /// asked as <c>config.ExpectReconciledInput</c>, a PROXY for it: only
        /// <c>--task SecondPassFDR</c> sets that flag, so the one route the #4486 repro used
        /// became the only route that could stream - while a straight-through run, whose
        /// Stage 6 had just written those same parquets, met the requirement and was refused
        /// anyway (91.1 GB private, measured on a 446-run resume). Asked of the disk it is
        /// route-independent, which is also what lets <c>--input-scores</c> retire without
        /// taking the streamed join with it.</para>
        ///
        /// <para>The analysis-wide retained base_id summary has to be on disk, because it IS the compaction predicate every refill applies; without
        /// it a refilled run would carry the pre-compaction pool and the fold would run over a
        /// set ~52x too large. Its absence returns false here rather than failing, for the
        /// reason its sibling gives.</para>
        ///
        /// <para><b>What the streamed join is worth</b>, kept here because this is where the
        /// choice is made - it used to live on the <c>OSPREY_STAGE7_STREAM</c> switch and would
        /// have been deleted with it. The all-runs survivor pool is what a
        /// <c>--task SecondPassFDR</c> node spends its whole memory budget on before the join
        /// computes anything: at 446 CHS runs it reached 68.0 GB managed / 70.5 GB private and
        /// was killed at run 381 of 446 with 0.34 GB free, still inside the
        /// <c>--input-scores</c> load. It is the <c>O(runs x entries)</c> shape the architecture
        /// forbids a join to hold, and every consumer of it in Stage 7 - the pass-2 competition,
        /// protein FDR, the experiment-q re-clamp and all three blib gates - is a fold to
        /// <c>O(distinct)</c> that never needed the whole pool. The fragment release was on that
        /// list until #4650; it now reads its set from the analysis-wide summary and is not a
        /// consumer of the pool at all.</para>
        /// </summary>
        internal static bool CanStreamStage7Join(OspreyConfig config)
        {
            // LAST, because AllReconciledParquetsCurrent is the only term that opens a file per
            // run. Every cheaper disqualifier returns first, so a run that was never going to
            // stream does not pay 446 footer reads to be told so.
            return Stage7StreamAdmittedBeforeRescore(config) &&
                   AllReconciledParquetsCurrent(config);
        }

        /// <summary>
        /// Why a Stage 7 join over <paramref name="config"/>'s inputs cannot be folded run by run
        /// (<see cref="CanStreamStage7Join"/> is false), in the words Stage 7 would have used:
        /// the retained base_id summary, or the reconciled parquets. For a run that HAS a join -
        /// both callers are past <see cref="RunsStage7Join"/> - every other term is one of these
        /// two, so finding neither means this message and the predicate have drifted apart.
        /// </summary>
        internal static string UnstreamableJoinError(OspreyConfig config)
        {
            if (ReadRetainedBaseIds(config, out string retainedError) == null)
                return retainedError;
            var fileNames = new List<string>();
            var scoresPaths = new Dictionary<string, string>();
            foreach (string input in config.InputFiles ?? new List<string>())
            {
                string fileName = Path.GetFileNameWithoutExtension(input) ?? string.Empty;
                fileNames.Add(fileName);
                scoresPaths[fileName] = ParquetScoreCache.GetScoresPath(input);
            }
            return SecondPassFdrTask.UnusableReconciledParquetsError(fileNames, scoresPaths) ??
                   throw new InvalidOperationException(@"Second-pass FDR cannot fold run by run for no reason it can name");
        }

        /// <summary>
        /// Every <c>CanStreamStage7Join</c> term EXCEPT the reconciled parquets, i.e. the half a
        /// run can answer BEFORE Stage 6 has written them.
        ///
        /// <para>Split out for exactly one caller: the straight-through <c>Run</c> arm of
        /// <c>PerFileRescoreTask</c>, which decides whether to publish a per-run source at the
        /// TOP of Stage 6, hours before the rescore it is about to perform writes the parquets
        /// the full predicate asks about. Asking the full question there answers "no" on every
        /// cold run - not because the run cannot stream, but because it has not got there yet.
        /// It does not need the term either: by the time that arm's source is pulled, Stage 6
        /// has written a reconciled parquet for every run, so the question the full predicate
        /// asks has an answer - and a run still missing one fails there rather than falling
        /// back to its Stage 4 parquet.</para>
        ///
        /// <para>The retained base_id summary IS in this half even though it is an artifact:
        /// FirstPassFDR writes it before any caller of either form runs, so it is answerable on
        /// every route at every point either question is asked.</para>
        /// </summary>
        internal static bool Stage7StreamAdmittedBeforeRescore(OspreyConfig config)
        {
            // FIRST, and it is a correctness term rather than an optimisation. Every other term
            // here describes the SHAPE of a Stage 7 join; none of them asks whether this process
            // runs one. Without this, `--task FirstPassFDR` re-run over a COMPLETED directory
            // satisfies all of them - the reconciled parquets are present because a previous
            // pass wrote them - and PerFileScoringTask's `perRunJoin` branch then publishes one
            // EMPTY list per run for a fold that never comes. FirstPassFDR computes its pass over
            // nothing and rewrites both boundary sidecars and the retained base_id summary as
            // empty, exit 0. The `ExpectReconciledInput` term this predicate replaced made that
            // unreachable for anything but `--task SecondPassFDR`, so the hole opened when the
            // proxy went and nothing took over the question it had been answering incidentally.
            if (!RunsStage7Join(config))
                return false;
            // OSPREY_STAGE7_STREAM=0 was the second term and is GONE (2026-09-10). It let an
            // operator force the resident join as an A/B oracle; that A/B is banked and the
            // switch retired, so the streamed join is the only arm anyone can ask for.
            // OSPREY_FDR_PROJECTION=0 was the third, the one configuration that held a resident
            // first-pass pool for a declared reason, and went with that switch (2026-10-10).
            // --model-diagnostics WAS the fourth requirement, and is no longer one. The pass-2
            // report is now folded run by run through ModelDiagnosticsData.Accumulator - the
            // same accumulator the pass-1 report uses - with the co-assignment panel's two
            // phases driven from the join's own stream passes, so the report no longer needs a
            // list it can index by position. Removing this term is also what lets the gate SEE
            // the streamed arm: --model-diagnostics is set on StellarLibDecoy,
            // StellarGenDecoyEntrap and Astral, so while it stood here mode 3's phase 4 took the
            // resident path on three of the four datasets and a streamed-arm defect needing
            // library decoys, entrapment or hram data passed the suite green.
            // The pass-2 mode is NOT a term, and that is #4665. A mode is admissible here only
            // if its per-run half already ran in the fan-out, because Stage 7 then just folds
            // the written answers; a mode that computed its per-file half in Stage 7, over the
            // whole pool, would have its input taken away by the first streamer and fail hours
            // into the stage ("Value was read after StreamFiles dropped the survivor pool").
            // OSPREY_PASS2_QVALUE=transfer was that mode until its per-file half moved into
            // Pass2PerFileWorker. Every mode has a worker now, and SecondPassFDR computes no
            // per-run answer in any of them - so a term that reappears here means a mode has
            // started doing per-run work in the join again, which is the defect to fix.
            return PerRunSurvivorLoaderAvailable(config);
        }

        /// <summary>
        /// True when EVERY input has a <c>.scores-reconciled.parquet</c> on disk that this build
        /// can read in the survivor-subset shape - the disk-side question
        /// <c>config.ExpectReconciledInput</c> used to stand in for.
        ///
        /// <para>ALL, not any. The fold rebuilds each run from its own reconciled parquet, so
        /// one run without a readable one is a run the fold cannot produce - and admitting the
        /// stage on "some run has one" would fail at that run, hours in. A file with no rescore
        /// work still gets a faithful copy written for it, which is what makes "all present"
        /// reachable on any route.</para>
        ///
        /// <para>Empty or absent inputs return FALSE rather than vacuously true. There is no
        /// pool to bound on a run with no inputs, so the streamed arm buys nothing there, and
        /// vacuous truth would hand the fold an empty file set on a configuration nothing else
        /// in this predicate examines.</para>
        /// </summary>
        internal static bool AllReconciledParquetsCurrent(OspreyConfig config)
        {
            if (config.InputFiles == null || config.InputFiles.Count == 0)
                return false;
            foreach (var input in config.InputFiles)
            {
                // From the INPUT stem, so this reads identically in the in-process pipeline (Stage 6 has just written the
                // parquets) and on a --task SecondPassFDR node (a Stage 6 worker wrote them).
                if (!ParquetScoreCache.IsCurrentReconciledSurvivorSubset(
                        ParquetScoreCache.GetReconciledScoresPath(input)))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// The retained base_id set for the streamed second-pass join, or a hard failure.
        ///
        /// <para>Separate from <see cref="ReadRetainedBaseIds"/>'s null-returning form because
        /// the CALLER cannot degrade here. By the time Stage 7 asks, the <c>--input-scores</c>
        /// load has already published one EMPTY list per run on the strength of
        /// <c>CanStreamStage7Join</c> - which only header-probes the sidecar - so a null
        /// leaves the stage folding over 446 empty runs, logging "No entries pass FDR threshold.
        /// Creating empty blib." and exiting 0. An empty <c>.blib</c> from a successful-looking
        /// run is the worst outcome this pipeline can produce, and the sidecar's own reader
        /// documents its absence as FATAL.</para>
        ///
        /// <para>The Stage 7 library-fragment release reads it through here too (issue #4650),
        /// for the same reason and with the same refusal to degrade: the fallback it replaced
        /// was a fold over every run's final pool, the O(files) pre-pass this artifact exists to
        /// delete. That caller checks <c>LibraryFragmentRelease.SummaryCanExist</c> first, so by
        /// the time it asks, a config that never writes a summary has already been excluded.</para>
        ///
        /// <para>An EMPTY summary is NOT a failure, and was briefly made one here in error.
        /// <see cref="RetainedBaseIdSidecar.Read"/> returns an empty set rather than null for a
        /// zero-count file, and zero is what a genuine analysis with no surviving precursors
        /// writes - <c>GlobalBaseIds</c> over nothing. Osprey handles that state deliberately
        /// and gracefully, hundreds of lines further on, with "No entries pass FDR threshold.
        /// Creating empty blib." Rejecting it here converted that into an abort, and offered a
        /// remedy that would regenerate the identical file. The catastrophic reading of an empty
        /// set - release every spectrum in the library - is real, but it belongs to the one
        /// CALLER for whom empty means "release everything" rather than "retain nothing", and a
        /// guard in a shared reader cannot tell those apart.</para>
        ///
        /// <para>The remedy is carried on <see cref="ReadRetainedBaseIds"/>'s error, so every
        /// caller that logs it says the same thing.</para>
        /// </summary>
        internal static HashSet<uint> ReadRetainedBaseIdsOrFail(OspreyConfig config)
        {
            var retained = ReadRetainedBaseIds(config, out string error);
            if (retained != null)
                return retained;
            // ONE remedy, and it comes from the inner error.
            // Continuing would fold every run as empty and write an empty library.
            throw new InvalidDataException(string.Format(
                OspreyTasksResources.ScoringTaskShared_ReadRetainedBaseIdsOrFail__0__Stopping__because_continuing_would_write_an_empty_library_,
                error ?? OspreyTasksResources.ScoringTaskShared_ReadRetainedBaseIdsOrFail_The_list_of_precursor_candidates_kept_for_cross_run_reconciliation_could_not_be_read_));
        }

        /// <summary>
        /// Read the analysis-wide retained base_id summary FirstPassFDR left behind, or return
        /// null with <paramref name="error"/> set to an operator-facing message naming the
        /// producer.
        ///
        /// <para>Absence is FATAL to the caller and must not fall back to rebuilding the set by
        /// surveying every run. That fallback is precisely the O(files) pre-pass this artifact
        /// exists to delete - it once read 10.7 GB of per-run JSON on a 446-run cohort - so a
        /// quiet degradation to it would restore the behaviour without restoring
        /// any signal that it had happened. A directory written before this artifact existed is
        /// re-runnable, which costs a FirstPassFDR pass; a silent join is not detectable at
        /// all.</para>
        /// </summary>
        internal static HashSet<uint> ReadRetainedBaseIds(OspreyConfig config, out string error)
        {
            error = null;
            string path = RetainedBaseIdSidecar.PathFor(config.OutputBlib, ArtifactSiblingPath(config));
            if (string.IsNullOrEmpty(path))
            {
                error =
                    string.Format(OspreyTasksResources.ScoringTaskShared_ReadRetainedBaseIds_No_output__blib_was_given__so_the_list_of_precursor_candidates_kept_for_cross_run_,
                        LibrarySource.EXT_BLIB);
                return null;
            }
            var retained = RetainedBaseIdSidecar.Read(path);
            if (retained == null)
            {
                // FirstPassFDR writes this when Stage 6 planning ends, and every run's compaction
                // reads it. It is a declared FirstPassFDR output, so deleting the first-pass
                // files the message names makes the next run rebuild it.
                error = string.Format(
                    OspreyTasksResources.ScoringTaskShared_ReadRetainedBaseIds_The_list_of_precursor_candidates_kept_for_cross_run_reconciliation_is_missing_or_,
                    path, FdrScoresSidecar.FIRST_PASS_FILE_PATTERN);
                return null;
            }
            string stampProblem = FirstPassProductStampProblem(config, path);
            if (stampProblem != null)
            {
                error = string.Format(
                    OspreyTasksResources.ScoringTaskShared_ReadRetainedBaseIds_The_list_of_precursor_candidates_kept_for_cross_run_reconciliation_cannot_be_used,
                    path, stampProblem, FdrScoresSidecar.FIRST_PASS_FILE_PATTERN);
                return null;
            }
            return retained;
        }

        /// <summary>
        /// Why the analysis-wide FirstPassFDR product at <paramref name="path"/> - the
        /// retained base_id summary or the Stage 6 consensus - cannot be trusted, or null when it
        /// can as far as a reader is able to tell.
        ///
        /// <para>This is a CONSISTENCY check, not the validity check a resume makes. A full
        /// check rebuilds the writer's key and compares, and a reader on another HPC node
        /// cannot rely on it: a key may fold in a per-leg term recording what the WRITING leg
        /// did, which a PerFileRescoring or SecondPassFDR node would compute for its own leg and
        /// so refuse a valid file. What a reader can check
        /// is that the file was written by FirstPassFDR of this build - which catches an HPC
        /// node shipped a file from an older Osprey - and that the two products FirstPassFDR
        /// writes back to back under one stamp still carry the same one, which catches one of
        /// them left over from an earlier run by a failed overwrite. A matching stale pair
        /// from the same build under other settings passes; only the writer can detect that,
        /// and a straight-through run does, because both are declared FirstPassFDR outputs.</para>
        ///
        /// <para>The first-pass experiment sidecar is compared too: the same run writes it under
        /// the same stamp, and its write failure is counted rather than fatal, so a failed
        /// overwrite can leave an earlier run's beside this run's pair. Each is compared only
        /// where present - a SecondPassFDR node is shipped the retained summary and not the
        /// consensus - and only where its stamp is readable: a sibling with no readable stamp
        /// is refused by its own reader, for its own reason, and blaming it here would name
        /// the wrong cause. The first-pass model file is not compared, because its write is
        /// best-effort and an earlier run's model may legitimately sit beside this run's
        /// products.</para>
        /// </summary>
        internal static string FirstPassProductStampProblem(OspreyConfig config, string path)
        {
            var stamp = ArtifactValidity.ReadStamp(path);
            if (stamp == null)
                return OspreyTasksResources.ScoringTaskShared_FirstPassProductStampProblem_the_file_has_no_validity_stamp;
            if (!string.Equals(stamp.Task, FirstPassFdrTask.TASK_NAME, StringComparison.Ordinal) ||
                !string.Equals(stamp.Version, OspreyVersion.Current, StringComparison.Ordinal))
            {
                return string.Format(
                    OspreyTasksResources.ScoringTaskShared_FirstPassProductStampProblem_the_file_was_written_by__0__of_Osprey__1___not_by__2__of_this_build___3__,
                    stamp.Task, stamp.Version, FirstPassFdrTask.TASK_NAME, OspreyVersion.Current);
            }
            string siblingPath = ArtifactSiblingPath(config);
            var siblings = new[]
            {
                Stage6ConsensusFile.PathFor(config),
                RetainedBaseIdSidecar.PathFor(config.OutputBlib, siblingPath),
                FdrExperimentSidecar.PathFor(config.OutputBlib, siblingPath, FdrScoresSidecar.Pass.FirstPass)
            };
            foreach (string other in siblings)
            {
                if (string.IsNullOrEmpty(other) || PathComparison.IsSamePath(other, path))
                {
                    continue;
                }
                var otherStamp = ArtifactValidity.ReadStamp(other);
                if (otherStamp != null && !string.Equals(stamp.ToString(), otherStamp.ToString(), StringComparison.Ordinal))
                {
                    return string.Format(
                        OspreyTasksResources.ScoringTaskShared_FirstPassProductStampProblem_the_file_does_not_match__0___so_one_of_the_two_is_left_over_from_another__1__run,
                        other, FirstPassFdrTask.TASK_NAME);
                }
            }
            return null;
        }

        /// <summary>
        /// Fold one file's PRE-compaction stubs into the <c>--model-diagnostics</c> report
        /// accumulator, handing it exactly the scalars the batch
        /// <c>ModelDiagnosticsData.Build</c> reads off each <see cref="FdrEntry"/> - identity,
        /// is_decoy, SVM score, and the four first-pass q-values the
        /// <c>.1st-pass.fdr_scores.bin</c> overlay has just written onto these stubs. Rows
        /// arrive here in the same nested (file, row) order the batch build walks (input-file
        /// order, parquet row order within a file), which is what makes the streamed
        /// reductions reproduce the resident ones element for element.
        /// </summary>
        internal static void FeedModelDiagnostics(
            ModelDiagnosticsData.Accumulator accumulator, int fileIdx, List<FdrEntry> stubs)
        {
            foreach (var entry in stubs)
            {
                accumulator.Add(fileIdx, entry.ModifiedSequence, entry.Charge, entry.EntryId,
                    entry.IsDecoy, entry.Score,
                    new FdrQValues(entry.RunPrecursorQvalue, entry.RunPeptideQvalue,
                        entry.ExperimentPrecursorQvalue, entry.ExperimentPeptideQvalue, entry.Pep,
                        entry.ExperimentPeptidePep));
            }
        }

        /// <summary>
        /// <see cref="FeedModelDiagnostics(ModelDiagnosticsData.Accumulator, int, List{FdrEntry})"/>
        /// for one run's joined <see cref="FirstPassFoldRows"/>, in row order. Both PEPs are 1.0 on
        /// every row, as they were on the stubs these rows replace: the first-pass sidecar carries
        /// no PEP column (see <see cref="FdrScoreRecord"/>), so a stub kept its defaults.
        /// </summary>
        internal static void FeedModelDiagnostics(
            ModelDiagnosticsData.Accumulator accumulator, int fileIdx, FirstPassFoldRows rows)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                ref readonly var row = ref rows[i];
                accumulator.Add(fileIdx, row.ModifiedSequence, row.Charge, row.EntryId,
                    row.IsDecoy, row.Score,
                    new FdrQValues(row.RunPrecursorQvalue, row.RunPeptideQvalue,
                        row.ExperimentPrecursorQvalue, row.ExperimentPeptideQvalue, 1.0, 1.0));
            }
        }

        /// <summary>
        /// Report the first-pass compaction: what was kept, for the person watching, and the
        /// admission detail behind <c>--verbose</c>. The base_id count mixes three admission
        /// rules (run-level peptide q, protein q, and proteins with 2 or more detections), so it
        /// does not belong in a one-line summary. <paramref name="droppedActions"/> is null where
        /// the caller has no reconciliation plan to trim.
        /// </summary>
        internal static void LogCompaction(PipelineContext ctx, long before, long after,
            int passingBaseIds, int? droppedActions)
        {
            ctx.LogInfo(string.Format(IsSingleFileSearch(ctx.Config)
                    ? OspreyTasksResources.ScoringTaskShared_LogCompaction_Kept__0__of__1__precursor_candidates_for_re_scoring_and_second_pass_FDR_
                    : OspreyTasksResources.ScoringTaskShared_LogCompaction_Kept__0__of__1__precursor_candidates_for_cross_run_reconciliation_,
                after, before));
            ctx.LogVerbose(droppedActions.HasValue
                ? TextUtil.GetIndentation(1) + string.Format(OspreyTasksResources.ScoringTaskShared_LogCompaction____0__passing_target_decoy_pairs___1__planned_peak_re_picks_and_boundary_imputations_,
                    passingBaseIds, droppedActions.Value)
                : TextUtil.GetIndentation(1) + string.Format(OspreyTasksResources.ScoringTaskShared_LogCompaction____0__passing_target_decoy_pairs, passingBaseIds));
        }

        /// <summary>
        /// A search of one input file that runs the whole pipeline - no <c>--task</c>, or a
        /// selector such as <c>--task TrainingExport</c> that is not a stage of the pipeline it
        /// runs: the only configuration with no other run to reconcile against, so its log never
        /// mentions cross-run reconciliation. A <c>--task PerFileRescoring</c> worker also holds
        /// one input, but it re-scores against the cross-run plan a multi-file FirstPassFDR
        /// wrote, and says so.
        /// </summary>
        internal static bool IsSingleFileSearch(OspreyConfig config)
        {
            return (config.SelectedTask == null || !config.Pipeline.Contains(config.SelectedTask)) &&
                   config.InputFiles != null && config.InputFiles.Count == 1;
        }
    }
}

/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4.8) <noreply .at. anthropic.com>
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
using System.Linq;
using pwiz.Osprey.Chromatography;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.Scoring
{
    /// <summary>
    /// Per-window + per-candidate coelution scoring engine. Relocated verbatim
    /// out of AbstractScoringTask, which carried these as instance members
    /// coupled to the exe-layer PipelineContext for logging and to
    /// OspreyDiagnostics for the per-entry dump sink. Those two ambient
    /// dependencies are now injected: logging via an <see cref="Action{T}"/>
    /// sink, and the dump sink via <see cref="IScoringDiagnostics"/> (nullable;
    /// invoked null-conditionally). The arithmetic, Parallel usage, CWT / peak /
    /// feature logic, and tie-breaks are unchanged, so cross-impl parity is
    /// unaffected.
    ///
    /// Data production (RT window, XICs, peak detection, apex/reference-XIC
    /// resolution) is delegated to <see cref="PeakDataExtractor"/> -- the producer
    /// seam mirroring Skyline's results layer. This class composes the extractor,
    /// then runs the 21-feature calculator pass over the resulting peak-data view
    /// and assembles the FdrEntry; it no longer interleaves data preparation with
    /// calculator dispatch.
    /// </summary>
    public class CoelutionScorer
    {
        // Most candidates whose XICs ScoreWindow extracts scan-major at once, and most bytes of
        // XICs: a block ends at whichever comes first. At ~6 fragments x ~100-300 scans each,
        // 512 candidates' XICs are a few MB, but a wide RT tolerance (a failed calibration's
        // 2 min fallback, or a 3 min maximum) makes each several times longer, so the byte
        // budget is what bounds the XICs alive per concurrently scored window.
        private const int XIC_BLOCK_SIZE = 512;
        private const long XIC_BLOCK_BYTES = 4L * 1024 * 1024;

        // The correlation-shape features that read a byproduct the scorer publishes for them over the
        // wider-tolerance XICs (OSPREY_CORR_FRAGMENT_TOLERANCE): the median-polish fit over those XICs,
        // and the runner-up candidates by their coelution over them. Each is computed only when a
        // feature that reads it is.
        private static readonly string[] CORRELATION_POLISH_READERS =
        {
            @"mp_fragment_r2_rank2", @"mp_fragment_r2_rank3", @"mp_fragment_r2_rank4",
            @"mp_fragment_r2_top3_mean", @"mp_fragment_r2_median", @"mp_n_fragments_good_fit",
            @"top3_ref_n_corr_good", @"top3_mp_min_r2", @"top3_mp_r2_median", @"top3_coelution_min",
        };
        private static readonly string[] CORRELATION_CANDIDATE_READERS =
        {
            @"peak_coelution_margin",
            @"wide_coelution_sum", @"wide_n_coeluting", @"wide_coelution_margin", @"wide_top3_coelution_min",
        };

        /// <summary>
        /// Sort a window's spectra into the order <see cref="ScoreWindow"/> extracts XICs in: by
        /// RT, with ScanNumber as a unique secondary key so the comparator never returns 0 -- an
        /// allocation-free total order that matches Rust's stable slice::sort_by on the
        /// scan-ordered window (tie hazard #4362).
        /// </summary>
        public static void SortWindowSpectra(List<Spectrum> windowSpectra)
        {
            windowSpectra.Sort((a, b) => // Array.Sort OK: (RetentionTime, ScanNumber) is a unique total order (ScanNumber unique per scan), so the comparator never ties
            {
                int byRt = a.RetentionTime.CompareTo(b.RetentionTime);
                return byRt != 0 ? byRt : a.ScanNumber.CompareTo(b.ScanNumber);
            });
        }

        /// <summary>The retention times of a window's spectra, in their order.</summary>
        public static double[] WindowRetentionTimes(List<Spectrum> windowSpectra)
        {
            double[] windowRts = new double[windowSpectra.Count];
            for (int i = 0; i < windowSpectra.Count; i++)
                windowRts[i] = windowSpectra[i].RetentionTime;
            return windowRts;
        }

        private readonly IScoringDiagnostics _diagnostics;  // nullable by contract; invoked null-conditionally
        private readonly PeakDataExtractor _extractor;
        private readonly bool[] _computedFeatures;   // null computes every feature
        private readonly int[] _featureSlots;        // Per PIN feature, its slot in a row's vector or -1; null holds every feature
        private readonly int _vectorLength;          // The length of a row's feature vector
        private readonly bool _correlationPolish;    // A computed feature reads the wider-XIC median polish
        private readonly bool _keepReferenceXic;     // The rows carry the winning peak's reference XIC
        private FeatureRowStore _featureRows;        // Holds the rows' feature vectors in blocks; null gives each row its own array

        /// <summary>
        /// Has the rows scored from here on take their feature vectors from blocks of rows
        /// (<see cref="FeatureRowStore"/>) rather than an array each: for the scoring of a whole
        /// run, whose rows are released together. A block stays until the last row in it goes.
        /// </summary>
        public void HoldFeatureRowsInBlocks()
        {
            _featureRows = new FeatureRowStore(_vectorLength);
        }

        /// <summary>
        /// A scorer that computes every PIN feature, or, when <paramref name="computedFeatures"/> is
        /// given, only the features it flags beyond the first <see cref="OspreyFeatureCalculators.CORE_FEATURE_COUNT"/>,
        /// which are always computed. An unflagged feature is left 0 in the vector. The flags are
        /// whole families (<c>PinFeatureMask.IsComputed</c>); the scores parquet writes only the
        /// recorded columns of them (<c>PinFeatureMask.IsRecorded</c>).
        /// <paramref name="featureSlots"/> gives each PIN feature's slot in a row's feature vector,
        /// -1 for a feature the vector does not hold and so is not calculated
        /// (<c>PinFeatureSelection.VectorSlots</c>); null gives a vector with a slot for every
        /// feature, in PIN order. The core features keep their PIN positions in either.
        /// <paramref name="keepReferenceXic"/> false leaves each row's reference XIC null, for a
        /// run that never writes it (<c>ParquetScoreCache.WritesReferenceXic</c>): two arrays a
        /// row, held for every row of the run until its scores are written.
        /// </summary>
        public CoelutionScorer(IScoringDiagnostics diagnostics, bool[] computedFeatures = null,
            bool keepReferenceXic = true, int[] featureSlots = null)
        {
            _vectorLength = OspreyFeatureCalculators.FeatureCount;
            if (featureSlots != null)
            {
                if (featureSlots.Length != OspreyFeatureCalculators.FeatureCount)
                {
                    // Exception text for internal diagnostics, not displayed to user
                    throw new ArgumentException(string.Format(@"Expected {0} feature slots, not {1}",
                        OspreyFeatureCalculators.FeatureCount, featureSlots.Length), nameof(featureSlots));
                }
                _vectorLength = 0;
                for (int f = 0; f < featureSlots.Length; f++)
                {
                    if (f < OspreyFeatureCalculators.CORE_FEATURE_COUNT && featureSlots[f] != f)
                    {
                        // Exception text for internal diagnostics, not displayed to user
                        throw new ArgumentException(string.Format(@"Core feature {0} must keep slot {0}, not {1}",
                            f, featureSlots[f]), nameof(featureSlots));
                    }
                    _vectorLength = Math.Max(_vectorLength, featureSlots[f] + 1);
                }
            }
            _featureSlots = featureSlots;
            if (computedFeatures != null && computedFeatures.Length != OspreyFeatureCalculators.FeatureCount)
            {
                // Exception text for internal diagnostics, not displayed to user
                throw new ArgumentException(string.Format(@"Expected {0} recorded-feature flags, not {1}",
                    OspreyFeatureCalculators.FeatureCount, computedFeatures.Length), nameof(computedFeatures));
            }
            _diagnostics = diagnostics;
            _computedFeatures = computedFeatures;
            _keepReferenceXic = keepReferenceXic;
            _correlationPolish = AnyComputed(CORRELATION_POLISH_READERS);
            _extractor = new PeakDataExtractor(diagnostics, AnyComputed(CORRELATION_CANDIDATE_READERS));
        }


        /// <summary>
        /// Score all candidate library entries within a single isolation window.
        /// For each candidate:
        /// 1. Extract fragment XICs from spectra in this window
        /// 2. Detect consensus CWT peaks
        /// 3. Score XCorr and LibCosine at the best peak apex
        /// 4. Build feature set and create FdrEntry
        /// </summary>
        public List<FdrEntry> ScoreWindow(
            IsolationWindow window,
            List<LibraryEntry> fullLibrary,
            List<Spectrum> windowSpectra,
            List<MS1Spectrum> ms1Spectra,
            RTCalibration rtCalibration,
            MzCalibrationResult ms1Calibration,
            double globalRtTolerance,
            double rtSigma,
            SpectralScorer scorer,
            ScoringContext context)
        {
            var config = context.Config;
            var entries = new List<FdrEntry>();

            // The caller (RunCoelutionScoring) resolves this window's calibrated
            // spectra from the IWindowSpectraProvider by key; an absent/empty
            // window yields no scored entries, as before.
            if (windowSpectra == null || windowSpectra.Count == 0)
                return entries;

            SortWindowSpectra(windowSpectra);

            // Find candidate library entries whose precursor m/z falls in this window.
            // No minimum fragment count filter - matches Rust which scores all entries.
            var candidates = new List<LibraryEntry>();
            foreach (var entry in fullLibrary)
            {
                if (entry.Fragments == null || entry.Fragments.Count == 0)
                    continue;
                if (window.Contains(entry.PrecursorMz))
                    candidates.Add(entry);
            }

            if (candidates.Count == 0)
                return entries;

            double[] windowRts = WindowRetentionTimes(windowSpectra);

            // Stage 6 targets whose new peak is picked from this window's spectra get their
            // boundaries here, from the spectra already loaded; the window then scores with them
            // like any other override.
            context = WithResolvedBoundaries(context, window, candidates, windowSpectra, windowRts);

            // The window's XCorr cache (see IResolutionStrategy.PreprocessWindowSpectra);
            // released once all candidates for this window are scored.
            var preprocessedXcorr = context.Resolution.PreprocessWindowSpectra(
                windowSpectra, scorer, context.XcorrScratchPool);

            // Reused per-window scoring context + peak-data adapter for the
            // modular feature calculators. The per-candidate loop mutates them in
            // place (ClearByproducts + Set) so scoring allocates no context /
            // peak-data per candidate. Windows are scored on separate threads
            // (Parallel.For above), so these are window-local, never shared task
            // state.
            var ospreyContext = new OspreyScoringContext(config);
            ospreyContext.SetWindow(context.Resolution, preprocessedXcorr, scorer,
                context.XcorrScratchPool);
            var ospreyPeakData = new OspreyPeakData();
            // The correlation-shape features' context and view over the wider-tolerance XICs, when
            // OSPREY_CORR_FRAGMENT_TOLERANCE sets one (ScoringContext.CorrelationConfig).
            var corrScoring = context.CorrelationConfig != null
                ? new CorrelationScoring(context.CorrelationConfig, context, preprocessedXcorr, scorer,
                    _correlationPolish)
                : null;

            try
            {
                // Run the signal prefilter for all candidates at once, scan-major, so each
                // spectrum is matched against every candidate while it is in cache. Null when
                // the prefilter is off (or OSPREY_SCAN_MAJOR_PREFILTER=0), leaving each
                // candidate's own TryExtract to run it as before.
                var prefilter = OspreyEnvironment.ScanMajorPrefilter
                    ? _extractor.ComputePrefilterScanMajor(candidates, windowSpectra, windowRts,
                        rtCalibration, globalRtTolerance, context)
                    : null;
                // The passing candidates' fragment XICs, also extracted scan-major, one block of
                // consecutive candidates at a time to bound the XICs alive at once. Scoring
                // order is unchanged.
                bool scanMajorXics = prefilter != null && OspreyEnvironment.ScanMajorXic;

                // Score each candidate
                int blockEnd;
                for (int blockStart = 0; blockStart < candidates.Count; blockStart = blockEnd)
                {
                    blockEnd = scanMajorXics
                        ? prefilter.NextXicBlockEnd(blockStart, XIC_BLOCK_SIZE, XIC_BLOCK_BYTES, config.Scoring.XicFragments)
                        : candidates.Count;
                    List<XicData>[] blockCorrXics = null;
                    var blockXics = scanMajorXics
                        ? PeakDataExtractor.ExtractXicsScanMajor(candidates, blockStart, blockEnd,
                            prefilter, windowSpectra, windowRts, config, context.CorrelationConfig, out blockCorrXics)
                        : null;
                    for (int c = blockStart; c < blockEnd; c++)
                    {
                        List<XicData> precomputedXics = null;
                        List<XicData> precomputedCorrXics = null;
                        if (blockXics != null)
                        {
                            precomputedXics = blockXics[c - blockStart];
                            blockXics[c - blockStart] = null;    // Released with the candidate's scoring
                        }
                        if (blockCorrXics != null)
                        {
                            precomputedCorrXics = blockCorrXics[c - blockStart];
                            blockCorrXics[c - blockStart] = null;
                        }

                        var fdrEntry = ScoreCandidate(
                            candidates[c], windowSpectra, windowRts,
                            rtCalibration,
                            globalRtTolerance, rtSigma,
                            ms1Spectra, ms1Calibration,
                            context,
                            ospreyContext, ospreyPeakData, corrScoring,
                            prefilter, c, precomputedXics, precomputedCorrXics);

                        if (fdrEntry != null)
                            entries.Add(fdrEntry);
                        ReleaseXics(precomputedXics);
                        ReleaseXics(precomputedCorrXics);
                    }
                }

                return entries;
            }
            finally
            {
                context.Resolution.ReleaseWindowCache(preprocessedXcorr, context.XcorrScratchPool);
                XicArrayPool.Clear();
            }
        }

        /// <summary>
        /// Gives a scored candidate's XIC arrays back for the window's next candidates
        /// (<see cref="XicArrayPool"/>). The row scored from them holds copies of what it keeps.
        /// Not with a diagnostics sink, which may keep what it was shown.
        /// </summary>
        private void ReleaseXics(List<XicData> xics)
        {
            if (xics == null || xics.Count == 0 || _diagnostics != null)
                return;
            XicArrayPool.Return(xics[0].RetentionTimes);
            foreach (var xic in xics)
                XicArrayPool.Return(xic.Intensities);
        }

        /// <summary>
        /// The CWT peak candidates first-pass detection ranks for one precursor - the Stage 6
        /// reconciliation input, which Rust stores in every row of its scores parquet - computed
        /// without scoring the precursor: the same first-pass detection (the scan-major
        /// prefilter and XIC extraction when those are on, as <see cref="ScoreWindow"/> runs
        /// them), then the same top-N capture, in the same order. No PIN feature is computed.
        ///
        /// <para>The caller supplies what the first pass scored the window with:
        /// <paramref name="windowSpectra"/> calibrated and in <see cref="SortWindowSpectra"/>
        /// order, <paramref name="windowRts"/> from <see cref="WindowRetentionTimes"/>, and a
        /// <paramref name="context"/> with no boundary overrides whose search settings
        /// <see cref="ScoringPipeline.ApplySearchSettings"/> resolved for
        /// <paramref name="rtCalibration"/>. Returns null when the first pass would have found no
        /// scorable peak (and so stored no row), with <paramref name="apexScanNumber"/> null;
        /// otherwise <paramref name="apexScanNumber"/> is the scan of the peak it would pick.</para>
        /// </summary>
        public List<CwtCandidate> RecomputeCwtCandidates(
            LibraryEntry candidate,
            List<Spectrum> windowSpectra,
            double[] windowRts,
            RTCalibration rtCalibration,
            double globalRtTolerance,
            double rtSigma,
            List<MS1Spectrum> ms1Spectra,
            MzCalibrationResult ms1Calibration,
            ScoringContext context,
            out uint? apexScanNumber)
        {
            apexScanNumber = null;
            var candidates = new List<LibraryEntry> { candidate };
            var prefilter = OspreyEnvironment.ScanMajorPrefilter
                ? _extractor.ComputePrefilterScanMajor(candidates, windowSpectra, windowRts,
                    rtCalibration, globalRtTolerance, context)
                : null;
            List<XicData> precomputedXics = null;
            List<XicData> precomputedCorrXics = null;
            if (prefilter != null && OspreyEnvironment.ScanMajorXic)
            {
                var blockXics = PeakDataExtractor.ExtractXicsScanMajor(candidates, 0, 1,
                    prefilter, windowSpectra, windowRts, context.Config, context.CorrelationConfig, out var blockCorrXics);
                precomputedXics = blockXics[0];
                precomputedCorrXics = blockCorrXics?[0];
            }

            if (!_extractor.TryExtract(
                    candidate, windowSpectra, windowRts, rtCalibration,
                    globalRtTolerance, rtSigma, ms1Spectra, ms1Calibration,
                    context, new OspreyPeakData(), prefilter, 0, precomputedXics, precomputedCorrXics,
                    out var ext))
            {
                return null;
            }

            apexScanNumber = ext.ApexSpectrum.ScanNumber;
            return CaptureCwtCandidates(ext.CapturedPeaks, ext.Xics, ext.RefXicIdx, ext.RefXicIntensities, context);
        }


        /// <summary>
        /// <paramref name="context"/> as one window scores with it: unchanged when it has no
        /// <see cref="ScoringContext.BoundaryResolver"/> or none of the window's
        /// <paramref name="candidates"/> is resolved per window; otherwise a copy whose overrides
        /// are those of the window's candidates, with the resolved ones added.
        /// </summary>
        private static ScoringContext WithResolvedBoundaries(ScoringContext context, IsolationWindow window,
            List<LibraryEntry> candidates, List<Spectrum> windowSpectra, double[] windowRts)
        {
            var resolver = context.BoundaryResolver;
            if (resolver == null)
                return context;
            Dictionary<uint, (double Apex, double Start, double End)> windowOverrides = null;
            foreach (var candidate in candidates)
            {
                if (!resolver.Resolves(candidate.Id))
                    continue;
                if (windowOverrides == null)
                {
                    windowOverrides = new Dictionary<uint, (double Apex, double Start, double End)>();
                    var shared = context.BoundaryOverrides;
                    if (shared != null)
                    {
                        foreach (var c in candidates)
                        {
                            if (shared.TryGetValue(c.Id, out var bounds))
                                windowOverrides[c.Id] = bounds;
                        }
                    }
                }
                windowOverrides[candidate.Id] = resolver.Resolve(candidate, window, windowSpectra, windowRts);
            }
            return windowOverrides != null ? context.WithBoundaryOverrides(windowOverrides) : context;
        }

        /// <summary>
        /// Score one candidate: ask the <see cref="PeakDataExtractor"/> for the
        /// per-candidate peak-data view (RT window, XICs, winning peak, apex), then
        /// publish the median-polish fit, run the 21 PIN feature calculators over
        /// that view, and assemble the <see cref="FdrEntry"/>. Returns null when
        /// the extractor found no scorable peak. The detection arithmetic and its
        /// diagnostics live in the extractor; only the median-polish publish (which
        /// is harness-owned because its bisection dump is exe-layer) and the
        /// calculator pass remain here.
        /// </summary>
        private FdrEntry ScoreCandidate(
            LibraryEntry candidate,
            List<Spectrum> windowSpectra,
            double[] windowRts,
            RTCalibration rtCalibration,
            double globalRtTolerance,
            double rtSigma,
            List<MS1Spectrum> ms1Spectra,
            MzCalibrationResult ms1Calibration,
            ScoringContext context,
            OspreyScoringContext ospreyContext,
            OspreyPeakData ospreyPeakData,
            CorrelationScoring corrScoring,
            WindowPrefilter prefilter,
            int prefilterIndex,
            List<XicData> precomputedXics,
            List<XicData> precomputedCorrXics)
        {
            if (!_extractor.TryExtract(
                    candidate, windowSpectra, windowRts, rtCalibration,
                    globalRtTolerance, rtSigma, ms1Spectra, ms1Calibration,
                    context, ospreyPeakData, prefilter, prefilterIndex, precomputedXics, precomputedCorrXics,
                    out var ext))
                return null;

            var bestPeak = ext.BestPeak;
            var xics = ext.Xics;
            var apexSpectrum = ext.ApexSpectrum;

            // The extractor has populated ospreyPeakData via Set. Reset the
            // per-candidate byproduct cache (carried over from the previous
            // candidate) BEFORE the median-polish publish below so that byproduct
            // survives to the calculators. Calculator-backed features mirror
            // Skyline's IPeakFeatureCalculator.
            ospreyContext.ClearByproducts();

            // Tukey median-polish inputs + fit (features 15, 16, 19, 20). The crop,
            // WriteMpInputsRow, and Compute stay here because the bisection
            // diagnostics (OspreyDiagnostics) live in the exe layer that
            // Osprey.Scoring cannot reference; the four feature values are
            // computed by the calculators from the published MedianPolishByproduct,
            // and the optional WriteMpDump fires after the feature vector below.
            // Crop XICs to the peak range so the polish operates only on signal,
            // not the wider RT search window. Matches Rust pipeline.rs:5198-5212.
            int peakLen = bestPeak.EndIndex - bestPeak.StartIndex + 1;
            if (peakLen >= 3)
            {
                var peakXics = CropToPeak(xics, bestPeak, peakLen, out var peakRts);

                // Bisection seam: dump (frag_pos, frag_idx, scan_idx, rt,
                // intensity) for every median-polish call. Mirrors the
                // Rust diagnostics::dump_mp_inputs at pipeline.rs:6494.
                // Use the same input buffers passed to the median polish
                // so we capture the exact data the algorithm sees.
                _diagnostics?.WriteMpInputsRow(
                    candidate.Id, apexSpectrum.ScanNumber, peakXics, peakRts);

                var polish = TukeyMedianPolish.Compute(peakXics, peakRts,
                    TukeyMedianPolish.SCORING_MAX_ITERATIONS, TukeyMedianPolish.SCORING_TOLERANCE);
                // Only publish when the fit converged. Every consumer (the four
                // calculators and the WriteMpDump guard) treats a missing byproduct
                // and a byproduct with null Polish identically (family default / no
                // dump), so skipping the publish on a null fit is value-identical and
                // avoids the allocation.
                if (polish != null)
                    ospreyContext.AddInfo(new MedianPolishByproduct(polish, peakXics));
            }

            // The candidate peaks the runner-up features compare the chosen peak with: the ones the
            // pick chose among, or for a peak rescored at override bounds, the ones the first pass
            // would have chosen among.
            if (ext.RunnerUpPeaks != null)
                ospreyContext.AddInfo(new PeakCandidatesByproduct(ext.RunnerUpPeaks, bestPeak));

            // The correlation-shape features score the wider-tolerance XICs, with their own median-polish
            // fit and runner-up coelution; null when there are none, and every feature scores xics.
            bool corrActive = corrScoring != null && ext.CorrelationXics != null;
            if (corrActive)
                corrScoring.Set(ospreyPeakData, ext, peakLen);

            // Build the row's feature vector: a slot for each feature it holds
            FeatureRow features = _featureRows != null ? _featureRows.NewRow() : new double[_vectorLength];
            // The core features, and of the feature families only those that are recorded. Each
            // computes its own byproduct on first use, so skipping one changes no other feature's value.
            for (int f = 0; f < OspreyFeatureCalculators.FeatureCount; f++)
            {
                int slot = _featureSlots == null ? f : _featureSlots[f];
                if (slot < 0 || !IsComputed(f))
                    continue;
                features[slot] = corrActive && OspreyFeatureCalculators.ReadsCorrelationXics(f)
                    ? OspreyFeatureCalculators.Get(f).Calculate(corrScoring.Context, corrScoring.PeakData)
                    : OspreyFeatureCalculators.Get(f).Calculate(ospreyContext, ospreyPeakData);
            }

            // Median-polish bisection dump (after the feature vector so the four
            // values are available). Reads the polish + cropped inputs from the
            // byproduct published above; gated by ShouldDumpMpFor as before. The
            // standard parity gate compares Stage 7 + blib, not the OSPREY_DIAGNOSTICS dumps.
            if (peakLen >= 3
                && ospreyContext.TryGetInfo(out MedianPolishByproduct mpByproduct)
                && mpByproduct.Polish != null
                && (_diagnostics?.ShouldDumpMpFor(apexSpectrum.ScanNumber, candidate.ModifiedSequence) ?? false))
            {
                _diagnostics?.WriteMpDump(
                    candidate, apexSpectrum.ScanNumber,
                    bestPeak, peakLen,
                    features[15], features[16], features[19], features[20],
                    mpByproduct.Polish, mpByproduct.PeakXics);
            }

            // No top-N CWT candidate list: Rust stores one in every row (pipeline.rs:6852-6879)
            // for reconciliation, which consults it for under 1% of rows. Stage 6 recomputes
            // those rows' lists with RecomputeCwtCandidates when it plans them.

            // Build FdrEntry from the winning peak + feature vector (frag
            // blobs, reference-XIC slice, bounds). Extracted to BuildFdrEntry.
            var entry = BuildFdrEntry(
                candidate, bestPeak, features,
                xics, ext.RefXicIdx, _keepReferenceXic ? ext.RefXicIntensities : null, windowRts, ext.StartScan,
                apexSpectrum);

            return entry;
        }


        // True when ScoreCandidate computes the PIN feature at featureIndex: a core feature, or a
        // flagged one.
        private bool IsComputed(int featureIndex)
        {
            return featureIndex < OspreyFeatureCalculators.CORE_FEATURE_COUNT || _computedFeatures == null ||
                   _computedFeatures[featureIndex];
        }

        // True when ScoreCandidate computes any of the named PIN features.
        private bool AnyComputed(string[] featureNames)
        {
            var remaining = new HashSet<string>(featureNames);
            bool any = false;
            for (int f = 0; f < OspreyFeatureCalculators.FeatureCount; f++)
            {
                if (remaining.Remove(OspreyFeatureCalculators.Get(f).Name) && IsComputed(f))
                    any = true;
            }
            if (remaining.Count > 0)
            {
                // Exception text for internal diagnostics, not displayed to user
                throw new InvalidOperationException(string.Format(@"Unknown feature names: {0}",
                    string.Join(@", ", remaining)));
            }
            return any;
        }

        // The fragment XICs cropped to the peak [StartIndex, StartIndex + peakLen), keyed by fragment
        // index, with their retention times: the median-polish input.
        private static List<KeyValuePair<int, double[]>> CropToPeak(List<XicData> xics, XICPeakBounds bestPeak,
            int peakLen, out double[] peakRts)
        {
            var peakXics = new List<KeyValuePair<int, double[]>>(xics.Count);
            peakRts = new double[peakLen];
            for (int s = 0; s < peakLen; s++)
                peakRts[s] = xics[0].RetentionTimes[bestPeak.StartIndex + s];
            for (int xi = 0; xi < xics.Count; xi++)
            {
                var src = xics[xi].Intensities;
                var slice = new double[peakLen];
                for (int s = 0; s < peakLen; s++)
                    slice[s] = src[bestPeak.StartIndex + s];
                peakXics.Add(new KeyValuePair<int, double[]>(xics[xi].FragmentIndex, slice));
            }
            return peakXics;
        }

        /// <summary>
        /// The window-local scoring state of the correlation-shape features under
        /// OSPREY_CORR_FRAGMENT_TOLERANCE: a second <see cref="OspreyScoringContext"/>, configured at
        /// the wider tolerance (so the 0.45 x / 0.2 x re-extractions are fractions of it), and a second
        /// <see cref="OspreyPeakData"/> presenting the candidate with its wider-tolerance XICs. Reused
        /// across a window's candidates like the primary pair; <see cref="Set"/> fills it per candidate
        /// with the byproducts the harness publishes for the primary context - the median-polish fit and
        /// the runner-up candidates - computed over the wider XICs.
        /// </summary>
        private sealed class CorrelationScoring
        {
            private readonly bool _polish;

            public CorrelationScoring(OspreyConfig corrConfig, ScoringContext context,
                WindowXcorrCache preprocessedXcorr, SpectralScorer scorer, bool polish)
            {
                _polish = polish;
                Context = new OspreyScoringContext(corrConfig);
                Context.SetWindow(context.Resolution, preprocessedXcorr, scorer, context.XcorrScratchPool);
                PeakData = new OspreyPeakData();
            }

            public OspreyScoringContext Context { get; }
            public OspreyPeakData PeakData { get; }

            public void Set(OspreyPeakData primary, ExtractedPeak ext, int peakLen)
            {
                PeakData.SetFrom(primary, ext.CorrelationXics);
                Context.ClearByproducts();
                if (_polish && peakLen >= 3)
                {
                    var peakXics = CropToPeak(ext.CorrelationXics, ext.BestPeak, peakLen, out var peakRts);
                    var polish = TukeyMedianPolish.Compute(peakXics, peakRts,
                        TukeyMedianPolish.SCORING_MAX_ITERATIONS, TukeyMedianPolish.SCORING_TOLERANCE);
                    if (polish != null)
                        Context.AddInfo(new MedianPolishByproduct(polish, peakXics));
                }
                if (ext.CorrelationRunnerUpPeaks != null)
                    Context.AddInfo(new PeakCandidatesByproduct(ext.CorrelationRunnerUpPeaks, ext.BestPeak));
            }
        }

        /// <summary>
        /// Capture the top-N CWT peak candidates (Stage 6 reconciliation input),
        /// ranked by penalized rank score, with each kept candidate's apex / area
        /// / SNR recomputed over the reference-XIC slice. Mirrors Rust run_search
        /// at pipeline.rs:6852-6879. The stored coelution_score is the raw mean
        /// (NOT the RT-penalized rank score) -- reconciliation has its own RT
        /// tolerance logic via consensus RT comparison. Returns null when there
        /// is nothing to capture (override path / no captured peaks / TopN == 0).
        /// </summary>
        private static List<CwtCandidate> CaptureCwtCandidates(
            List<(XICPeakBounds peak, double coelutionScore, double rankScore)> capturedPeaks,
            List<XicData> xics,
            int refXicIdx,
            double[] refXicIntensities,
            ScoringContext context)
        {
            int topN = context.Config.Reconciliation != null
                ? context.Config.Reconciliation.TopNPeaks
                : 0;
            if (capturedPeaks == null || capturedPeaks.Count == 0 || topN <= 0)
                return null;

            // Rust scored_candidates.sort_by at pipeline.rs:7329 is
            // STABLE (slice::sort_by is stable) AND uses f64::total_cmp,
            // which distinguishes -0.0 < +0.0. The default
            // Comparer<double> treats them equal, so two peaks whose
            // rank_score = coelution * rt_penalty * intensityWeight
            // collapses to a signed zero (intensityWeight = 0 when
            // ref_xic intensity at apex is 0; sign comes from
            // coelution) compare as tied under standard <, while
            // Rust orders them positive-then-negative. Pair LINQ
            // OrderByDescending (stable per .NET contract) with
            // TotalOrder.Comparer to match Rust byte-for-byte.
            var ordered = capturedPeaks
                .OrderByDescending(p => p.rankScore, TotalOrder.Comparer)
                .ToList();
            int kept = Math.Min(topN, ordered.Count);
            var cwtCandidatesOut = new List<CwtCandidate>(kept);
            double[] refRts = xics[refXicIdx].RetentionTimes;
            for (int k = 0; k < kept; k++)
            {
                var cap = ordered[k];
                var p = cap.peak;
                int safeStart = Math.Max(0, Math.Min(p.StartIndex, refXicIntensities.Length - 1));
                int safeEnd = Math.Max(safeStart, Math.Min(p.EndIndex, refXicIntensities.Length - 1));
                int apexIdx = safeStart;
                double apexVal = refXicIntensities[safeStart];
                for (int s = safeStart; s <= safeEnd; s++)
                {
                    if (refXicIntensities[s] >= apexVal)
                    {
                        apexVal = refXicIntensities[s];
                        apexIdx = s;
                    }
                }
                double area = PeakDetector.TrapezoidalArea(
                    refRts, refXicIntensities, safeStart, safeEnd);
                double snr = PeakDetector.ComputeSnr(
                    refXicIntensities, apexIdx, safeStart, safeEnd);
                cwtCandidatesOut.Add(new CwtCandidate
                {
                    ApexRt = refRts[apexIdx],
                    StartRt = refRts[safeStart],
                    EndRt = refRts[safeEnd],
                    Area = area,
                    Snr = snr,
                    CoelutionScore = cap.coelutionScore,
                });
            }
            return cwtCandidatesOut;
        }


        /// <summary>
        /// Build the <see cref="FdrEntry"/> for a scored candidate's winning peak.
        /// Slices the reference XIC across the winning peak's [start..end] window,
        /// and copies the feature vector + bounds onto the entry. Pure: no logging,
        /// no diagnostics -- the reference XIC and bounds mirror Rust
        /// CoelutionScoredEntry::{reference_xic, peak.area, peak.signal_to_noise}.
        /// Rust also carries the library fragment list (fragment_mzs,
        /// fragment_intensities); C# does not, because it is a verbatim copy of the
        /// library spectrum that nothing reads back (#5023). A null
        /// <paramref name="refXicIntensities"/> leaves the entry without a reference XIC.
        /// </summary>
        private static FdrEntry BuildFdrEntry(
            LibraryEntry candidate,
            XICPeakBounds bestPeak,
            FeatureRow features,
            List<XicData> xics,
            int refXicIdx,
            double[] refXicIntensities,
            double[] windowRts,
            int startScan,
            Spectrum apexSpectrum)
        {
            // ReferenceXic{Rts,Intensities} are sliced from the highest-
            // total-intensity fragment XIC across the winning peak's
            // [si..=ei] window, matching Rust's
            // `ref_xic[peak.start_index..=peak.end_index].to_vec()` at
            // pipeline.rs:6538. Use the SAFE indices (clipped by the
            // post-rank apex recompute) for non-override entries; the
            // override path's bestPeak retains its original boundaries.
            double[] refXicRtsAll = xics[refXicIdx].RetentionTimes;
            double[] refXicRts;
            double[] refXicInts;
            if (refXicIntensities == null)
            {
                refXicRts = null;
                refXicInts = null;
            }
            else if (refXicRtsAll == null ||
                refXicRtsAll.Length == 0 || refXicIntensities.Length == 0)
            {
                refXicRts = new double[0];
                refXicInts = new double[0];
            }
            else
            {
                int refMaxLen = Math.Min(refXicRtsAll.Length, refXicIntensities.Length);
                int refSi = Math.Max(0, Math.Min(bestPeak.StartIndex, refMaxLen - 1));
                int refEi = Math.Max(refSi, Math.Min(bestPeak.EndIndex, refMaxLen - 1));
                int refLen = refEi - refSi + 1;
                refXicRts = new double[refLen];
                refXicInts = new double[refLen];
                for (int i = 0; i < refLen; i++)
                {
                    refXicRts[i] = refXicRtsAll[refSi + i];
                    refXicInts[i] = refXicIntensities[refSi + i];
                }
            }

            return new FdrEntry
            {
                EntryId = candidate.Id,
                IsDecoy = candidate.IsDecoy,
                Charge = candidate.Charge,
                ScanNumber = apexSpectrum.ScanNumber,
                ApexRt = apexSpectrum.RetentionTime,
                StartRt = windowRts[startScan + bestPeak.StartIndex],
                EndRt = windowRts[startScan + bestPeak.EndIndex],
                CoelutionSum = features[0],
                Score = features[0],
                ModifiedSequence = candidate.ModifiedSequence,
                Features = features,
                ReferenceXicRts = refXicRts,
                ReferenceXicIntensities = refXicInts,
                BoundsArea = bestPeak.Area,
                BoundsSnr = bestPeak.SignalToNoise,
            };
        }
    }
}

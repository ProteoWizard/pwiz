/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4) <noreply .at. anthropic.com>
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
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Chromatography;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.FDR.Reconciliation
{
    /// <summary>
    /// Supplies the CWT peak candidates of some of one run's entries: one list per index in
    /// <paramref name="entryIndices"/> (indices into the entries being planned, ascending), in
    /// that order, each in first-pass rank order. The planner asks once per run, and only for
    /// the entries whose current peak is away from the consensus RT - the only ones whose
    /// candidates it reads - so a source can compute them from the run's spectra rather than
    /// store them for every entry.
    /// </summary>
    public delegate IReadOnlyList<IReadOnlyList<CwtCandidate>> CwtCandidateSource(IReadOnlyList<int> entryIndices);

    /// <summary>
    /// One entry the planner moves: its peak is away from the consensus RT, so it is rescored at
    /// a new peak. Which peak - a CWT candidate near <see cref="ExpectedRt"/> or boundaries imputed
    /// around it - is decided by <see cref="Resolve"/> from the entry's CWT candidates, which a
    /// caller can compute when it next holds the run's spectra.
    /// </summary>
    public struct ReconcileMove
    {
        /// <summary>Index of the entry in the list the planner was given.</summary>
        public int EntryIndex { get; set; }

        /// <summary>The consensus RT, mapped into the run's measured RT space.</summary>
        public double ExpectedRt { get; set; }

        /// <summary>Half the consensus median peak width, for imputed boundaries and the width
        /// floor of a re-picked peak.</summary>
        public double HalfWidth { get; set; }

        /// <summary>The run's per-peptide RT tolerance a candidate apex must fall within.</summary>
        public double RtTolerance { get; set; }

        /// <summary>
        /// The action for the entry whose current apex is <paramref name="apexRt"/>, given its
        /// first-pass CWT candidates in rank order (null or empty imputes the boundaries).
        /// </summary>
        public ReconcileAction Resolve(double apexRt, IReadOnlyList<CwtCandidate> cwtCandidates)
        {
            return ReconciliationPlanner.DetermineAction(apexRt, cwtCandidates ?? Array.Empty<CwtCandidate>(),
                ExpectedRt, RtTolerance, HalfWidth);
        }
    }

    /// <summary>
    /// Plans inter-replicate peak reconciliation using consensus RTs and the
    /// CWT candidates of the entries it would move. Ports <c>plan_reconciliation</c> and
    /// <c>determine_reconcile_action</c> from
    /// <c>osprey/crates/osprey/src/reconciliation.rs</c>.
    /// </summary>
    public static class ReconciliationPlanner
    {
        // Minimum RT tolerance floor (minutes) accommodates scan-resolution rounding.
        private const double MIN_RT_TOLERANCE = 0.1;

        // Fallback global within-peptide MAD when fewer than one consensus peptide
        // has >= 3 detections (e.g., 2-replicate experiment).
        private const double FALLBACK_GLOBAL_MAD_LIB = 0.05;

        // MAD-to-sigma conversion factor (for a normal distribution).
        private const double MAD_TO_SIGMA = 1.4826;

        // Sigma multiplier for RT tolerance (3-sigma).
        private const double SIGMA_FACTOR = 3.0;

        // Minimum survivor count for sigma-clipped MAD before falling back to
        // unclipped median.
        private const int SIGMA_CLIP_MIN_SURVIVORS = 20;

        /// <summary>
        /// Peak boundaries narrower than this fraction of the consensus median peak width are
        /// widened around their apex (<see cref="ReconcileAction.WidenPeak"/>). The fraction
        /// only decides WHICH peaks are widened: a widened side always goes out to the full
        /// consensus half-width, whatever the fraction. Re-integrating a 127-run, multi-batch
        /// CSF EV experiment in Skyline with floors of 0.6, 0.8 and 1.0 brought the reference
        /// samples' median peptide CV from 36.8% to 32.7%, 30.2% and 29.6% (DIA-NN
        /// boundaries: 29.9%).
        /// </summary>
        public const double MIN_PEAK_WIDTH_FRACTION = 1.0;

        /// <summary>
        /// Plan inter-replicate peak reconciliation for all entries across all runs, with each
        /// run's CWT candidate lists given in memory, indexed by <see cref="FdrEntry.ParquetIndex"/>
        /// (a run absent from <paramref name="perFileCwtCandidates"/> has none). Production plans
        /// one run at a time through <see cref="FilePlanner"/> and computes the candidates it
        /// asks for; this whole-experiment form is for tests.
        /// </summary>
        /// <returns>
        /// A dictionary keyed by (fileName, entryIndex) for entries that need
        /// re-scoring. Entries absent from the map implicitly retain their
        /// current peak (ReconcileAction.Keep).
        /// </returns>
        public static IReadOnlyDictionary<(string File, int Index), ReconcileAction> Plan(
            IReadOnlyList<PeptideConsensusRT> consensus,
            IReadOnlyList<KeyValuePair<string, IReadOnlyList<FdrEntry>>> perFileEntries,
            IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<CwtCandidate>>> perFileCwtCandidates,
            IReadOnlyDictionary<string, RTCalibration> perFileRefinedCal,
            IReadOnlyDictionary<string, RTCalibration> perFileOriginalCal,
            double experimentFdr)
        {
            if (consensus == null)
                throw new ArgumentNullException(nameof(consensus));
            if (perFileEntries == null)
                throw new ArgumentNullException(nameof(perFileEntries));
            if (perFileCwtCandidates == null)
                throw new ArgumentNullException(nameof(perFileCwtCandidates));
            if (perFileRefinedCal == null)
                throw new ArgumentNullException(nameof(perFileRefinedCal));
            if (perFileOriginalCal == null)
                throw new ArgumentNullException(nameof(perFileOriginalCal));

            var passingBaseIds = new HashSet<(uint, byte)>();
            foreach (var fileKvp in perFileEntries)
                CollectPassingBaseIds(fileKvp.Value, experimentFdr, passingBaseIds);

            var planner = new FilePlanner(consensus, passingBaseIds, perFileRefinedCal, perFileOriginalCal);
            var actions = new Dictionary<(string, int), ReconcileAction>();
            var fileActions = new List<KeyValuePair<int, ReconcileAction>>();

            // Per-file progress: planning reconciliation actions across all files ran
            // ~5 min silent on the 82-file join. Console-only, never affects the plan.
            ProgressReporter.Run(
                CountText.Format(perFileEntries.Count, OspreyFDRResources.ReconciliationPlanner_Plan_Planning_cross_run_reconciliation_for_1_file,
                    OspreyFDRResources.ReconciliationPlanner_Plan_Planning_cross_run_reconciliation_across__0__files),
                perFileEntries.Count, planProgress =>
            {
                int planIdx = 0;
                foreach (var fileKvp in perFileEntries)
                {
                    planProgress.Report(++planIdx);
                    fileActions.Clear();
                    perFileCwtCandidates.TryGetValue(fileKvp.Key, out var fileCwt);
                    planner.PlanFile(fileKvp.Key, fileKvp.Value, ByParquetIndex(fileKvp.Value, fileCwt), fileActions);
                    foreach (var action in fileActions)
                        actions[(fileKvp.Key, action.Key)] = action.Value;
                }
            });

            return actions;
        }

        /// <summary>
        /// Fold ONE file's entries into the cross-file set of passing precursors, keyed on
        /// (base_id, charge) where any of the four q-values passes at
        /// <paramref name="experimentFdr"/>.
        ///
        /// <para>Rationale at reconciliation.rs:560-576 - the blib admits a precursor if ANY
        /// level passes, so reconciliation must include them in every file to keep per-file
        /// boundaries self-consistent. Keyed on base_id (plus charge) rather than modified
        /// sequence so paired decoys are recognised regardless of whether their modified
        /// sequence carries a DECOY_ prefix: a target and its library-supplied decoy (Carafe /
        /// FDRBench manifest) share the same base id by construction. Mirrors Rust
        /// plan_reconciliation and the base-id linkage <see cref="ConsensusRts"/> uses.</para>
        ///
        /// <para>Exposed per file so a streaming caller can build this set while it walks each
        /// file for other reasons, and drop that file's entries afterwards. It is the only
        /// thing the planner reads across files, and it is O(distinct precursors) - so
        /// separating it is what lets the planner run without every file's entries resident.</para>
        /// </summary>
        public static void CollectPassingBaseIds(
            IReadOnlyList<FdrEntry> entries, double experimentFdr, HashSet<(uint, byte)> passingBaseIds)
        {
            if (passingBaseIds == null)
                throw new ArgumentNullException(nameof(passingBaseIds));
            if (entries == null)
                return;
            foreach (var entry in entries)
            {
                if (entry.IsDecoy)
                    continue;
                double bestQ = Math.Min(
                    Math.Min(entry.RunPrecursorQvalue, entry.RunPeptideQvalue),
                    Math.Min(entry.ExperimentPrecursorQvalue, entry.ExperimentPeptideQvalue));
                if (bestQ <= experimentFdr)
                    passingBaseIds.Add((entry.EntryId & 0x7FFFFFFFu, entry.Charge));
            }
        }

        /// <summary>
        /// The planner with its cross-file inputs already resolved, so it can be driven ONE
        /// FILE AT A TIME. Holds the consensus map, the global within-peptide RT MAD and the
        /// passing-precursor set - all O(distinct peptides) or O(distinct precursors), none of
        /// them O(files x entries).
        ///
        /// <para>A class rather than three loose parameters because all three are derived from
        /// the same consensus and must describe the same one; passing them separately invites a
        /// caller that recomputes one of them and silently plans against a mismatch.</para>
        /// </summary>
        public sealed class FilePlanner
        {
            private readonly Dictionary<(string, bool), PeptideConsensusRT> _consensusMap;
            private readonly double _globalWithinPeptideMadLib;
            private readonly HashSet<(uint, byte)> _passingBaseIds;
            private readonly IReadOnlyDictionary<string, RTCalibration> _perFileRefinedCal;
            private readonly IReadOnlyDictionary<string, RTCalibration> _perFileOriginalCal;
            private readonly bool _reconcileDecoys;

            /// <param name="consensus">The cross-run consensus RTs.</param>
            /// <param name="passingBaseIds">The (base id, charge) pairs that passed in any run.</param>
            /// <param name="perFileRefinedCal">Each run's refined calibration, when refit.</param>
            /// <param name="perFileOriginalCal">Each run's first-pass calibration.</param>
            /// <param name="reconcileDecoys">Whether the paired decoys of passing precursors are moved
            /// too. A second pass that re-competes targets against decoys needs them scored at the
            /// same reconciled boundaries; one that carries first-pass q-values forward (transfer)
            /// never reads a decoy past the first pass, so moving them is work with no consumer -
            /// and it was most of the work, since a decoy's apex is rarely at its target's
            /// consensus RT.</param>
            public FilePlanner(
                IReadOnlyList<PeptideConsensusRT> consensus,
                HashSet<(uint, byte)> passingBaseIds,
                IReadOnlyDictionary<string, RTCalibration> perFileRefinedCal,
                IReadOnlyDictionary<string, RTCalibration> perFileOriginalCal,
                bool reconcileDecoys = true)
            {
                _reconcileDecoys = reconcileDecoys;
                if (consensus == null)
                    throw new ArgumentNullException(nameof(consensus));
                _passingBaseIds = passingBaseIds ?? throw new ArgumentNullException(nameof(passingBaseIds));
                _perFileRefinedCal = perFileRefinedCal ?? throw new ArgumentNullException(nameof(perFileRefinedCal));
                _perFileOriginalCal = perFileOriginalCal ?? throw new ArgumentNullException(nameof(perFileOriginalCal));

                // Consensus lookup by (modified_sequence, is_decoy).
                _consensusMap = new Dictionary<(string, bool), PeptideConsensusRT>();
                foreach (var c in consensus)
                    _consensusMap[(c.ModifiedSequence, c.IsDecoy)] = c;

                // Global within-peptide RT MAD (library RT space) - median of
                // per-peptide apex MADs across all target peptides with >= 3
                // detections. See the Rust docstring at reconciliation.rs:469-487
                // for the rationale: after cross-run alignment, within-peptide
                // scatter is roughly peptide-independent (instrument/LC
                // reproducibility), and the cross-peptide median is a far more
                // stable estimator than any single peptide's 3-5-replicate MAD.
                var peptideMads = new List<double>();
                foreach (var c in consensus)
                {
                    if (c.IsDecoy)
                        continue;
                    if (c.ApexLibraryRtMad.HasValue)
                        peptideMads.Add(c.ApexLibraryRtMad.Value);
                }
                if (peptideMads.Count == 0)
                {
                    _globalWithinPeptideMadLib = FALLBACK_GLOBAL_MAD_LIB;
                }
                else
                {
                    peptideMads.Sort(); // Array.Sort OK: median of a single primitive (double) list, no parallel data; tie order is irrelevant
                    int mid = peptideMads.Count / 2;
                    _globalWithinPeptideMadLib = peptideMads.Count % 2 == 0
                        ? 0.5 * (peptideMads[mid - 1] + peptideMads[mid])
                        : peptideMads[mid];
                }
            }

            /// <summary>
            /// Plan one file's reconciliation actions, appending them to
            /// <paramref name="fileActions"/> as (entry index, action) pairs. The caller may
            /// release <paramref name="entries"/> as soon as this returns. Only non-Keep actions
            /// are appended; absence means Keep. <paramref name="candidates"/> is asked once, for
            /// the entries whose peak is away from the consensus RT; null gives every entry no
            /// candidates.
            ///
            /// <para>Appends to a PER-FILE list rather than writing into the join-wide
            /// dictionary, so a caller that needs this file's actions on their own - to write
            /// its reconciliation envelope, say - has them without scanning every other file's.
            /// </para>
            /// </summary>
            public void PlanFile(
                string fileName,
                IReadOnlyList<FdrEntry> entries,
                CwtCandidateSource candidates,
                IList<KeyValuePair<int, ReconcileAction>> fileActions)
            {
                _perFileRefinedCal.TryGetValue(fileName, out RTCalibration refined);
                PlanFile(fileName, refined, entries, candidates, fileActions);
            }

            /// <summary>
            /// <see cref="PlanFile(string,IReadOnlyList{FdrEntry},CwtCandidateSource,IList{KeyValuePair{int,ReconcileAction}})"/>
            /// with the file's refined calibration passed in (null when it was not refit) rather
            /// than looked up. The lookup reads the shared refit map, which a caller planning
            /// several files at once is still filling; passing the file's own refit lets it plan
            /// files concurrently and still record the refits in file order.
            /// </summary>
            public void PlanFile(
                string fileName,
                RTCalibration refinedCalibration,
                IReadOnlyList<FdrEntry> entries,
                CwtCandidateSource candidates,
                IList<KeyValuePair<int, ReconcileAction>> fileActions)
            {
                var moves = SelectMoves(fileName, refinedCalibration, entries, fileActions);
                if (moves.Count == 0)
                    return;

                var movedCandidates = candidates?.Invoke(moves.ConvertAll(m => m.EntryIndex));
                for (int i = 0; i < moves.Count; i++)
                {
                    int entryIdx = moves[i].EntryIndex;
                    var action = moves[i].Resolve(entries[entryIdx].ApexRt, movedCandidates?[i]);
                    fileActions.Add(new KeyValuePair<int, ReconcileAction>(entryIdx, action));
                }
            }

            /// <summary>
            /// The entries of one file whose peak is away from the consensus RT, in entry order:
            /// the ones <see cref="PlanFile(string,RTCalibration,IReadOnlyList{FdrEntry},CwtCandidateSource,IList{KeyValuePair{int,ReconcileAction}})"/>
            /// moves. Choosing them reads no CWT candidate - an entry already at its expected RT
            /// keeps its peak whatever its candidates - so a caller can choose them now and resolve
            /// each one's new peak (<see cref="ReconcileMove.Resolve"/>) once it holds the run's
            /// spectra. <paramref name="refinedCalibration"/> is the file's refit, null when it was
            /// not refit.
            ///
            /// <para>An entry already at its expected RT whose boundaries are narrower than the
            /// consensus peak width keeps its peak but is widened around its apex: appended to
            /// <paramref name="widenings"/> (when not null) as an (entry index,
            /// <see cref="ReconcileAction.WidenPeak"/>) pair. Its new boundaries need no CWT
            /// candidate, so it is decided here rather than moved.</para>
            /// </summary>
            public List<ReconcileMove> SelectMoves(
                string fileName,
                RTCalibration refinedCalibration,
                IReadOnlyList<FdrEntry> entries,
                IList<KeyValuePair<int, ReconcileAction>> widenings = null)
            {
                var moves = new List<ReconcileMove>();
                if (entries == null)
                    return moves;

                // Refined calibration if present, else original.
                RTCalibration cal = refinedCalibration;
                if (cal == null)
                    _perFileOriginalCal.TryGetValue(fileName, out cal);
                if (cal == null)
                    return moves;

                // Per-file RT tolerance ceiling from refined residuals.
                // Sigma-clipped MAD guards against wrong-peak residuals
                // inflating the ceiling; capped by the original first-pass
                // calibration MAD so each pass can only tighten. See the
                // Rust docstring at reconciliation.rs:570-607.
                double fileCalToleranceCeiling;
                {
                    double rawMad = cal.Stats().MAD;
                    double clipThreshold = rawMad * MAD_TO_SIGMA * SIGMA_FACTOR;
                    double clippedMad = SigmaClippedMad(cal.AbsResiduals, clipThreshold);
                    double refinedTolerance = Math.Max(
                        clippedMad * MAD_TO_SIGMA * SIGMA_FACTOR, MIN_RT_TOLERANCE);

                    double cap = refinedTolerance;
                    if (_perFileOriginalCal.TryGetValue(fileName, out var originalCal))
                    {
                        cap = Math.Max(
                            originalCal.Stats().MAD * MAD_TO_SIGMA * SIGMA_FACTOR,
                            MIN_RT_TOLERANCE);
                    }

                    fileCalToleranceCeiling = Math.Min(refinedTolerance, cap);
                }

                // Per-peptide RT tolerance - global within-peptide MAD
                // converted to ~3-sigma, floored at MIN_RT_TOLERANCE and
                // capped by the file's cross-peptide ceiling.
                double peptideTolerance = Math.Min(
                    Math.Max(_globalWithinPeptideMadLib * MAD_TO_SIGMA * SIGMA_FACTOR, MIN_RT_TOLERANCE),
                    fileCalToleranceCeiling);

                for (int entryIdx = 0; entryIdx < entries.Count; entryIdx++)
                {
                    var entry = entries[entryIdx];
                    if (entry.IsDecoy && !_reconcileDecoys)
                        continue;

                    // Only consider entries in the consensus set.
                    var key = (entry.ModifiedSequence, entry.IsDecoy);
                    if (!_consensusMap.TryGetValue(key, out var consensusEntry))
                        continue;

                    // Only reconcile precursors that passed experiment-FDR (or
                    // their paired decoys). Pair by base_id (EntryId & 0x7FFFFFFF)
                    // so a library-supplied decoy whose modified_sequence has no
                    // DECOY_ prefix is still recognised -- see the CollectPassingBaseIds
                    // rationale.
                    if (!_passingBaseIds.Contains((entry.EntryId & 0x7FFFFFFFu, entry.Charge)))
                        continue;

                    double expectedRt = cal.Predict(consensusEntry.ConsensusLibraryRt);
                    double halfWidth = consensusEntry.MedianPeakWidth / 2.0;
                    if (IsAtExpectedRt(entry.ApexRt, expectedRt, peptideTolerance))
                    {
                        // Keep the peak (implicit absence), unless its boundaries are too narrow.
                        if (widenings != null && IsNarrowerThanConsensus(entry.StartRt, entry.EndRt, halfWidth))
                        {
                            widenings.Add(new KeyValuePair<int, ReconcileAction>(entryIdx,
                                new ReconcileAction.WidenPeak(WidenedStart(entry.StartRt, entry.ApexRt, halfWidth),
                                    entry.ApexRt, WidenedEnd(entry.EndRt, entry.ApexRt, halfWidth))));
                        }
                        continue;
                    }
                    moves.Add(new ReconcileMove
                    {
                        EntryIndex = entryIdx,
                        ExpectedRt = expectedRt,
                        HalfWidth = halfWidth,
                        RtTolerance = peptideTolerance,
                    });
                }
                return moves;
            }
        }

        /// <summary>
        /// Determine what reconciliation action to take for an entry given its
        /// consensus RT. Uses apex-proximity (not boundary containment) so
        /// wide-tailed wrong-apex peaks are correctly rejected. Ports
        /// <c>determine_reconcile_action</c> in
        /// <c>osprey/crates/osprey/src/reconciliation.rs</c>, and widens a re-picked
        /// candidate narrower than the consensus peak width around its apex, as
        /// <see cref="FilePlanner.SelectMoves"/> widens a kept peak.
        /// </summary>
        /// <param name="apexRt">Current peak's apex RT (measured space, minutes).</param>
        /// <param name="cwtCandidates">The entry's first-pass CWT candidates, in rank order.</param>
        /// <param name="expectedMeasuredRt">Expected RT from the refined calibration.</param>
        /// <param name="rtTolerance">Allowed RT deviation from expected.</param>
        /// <param name="halfWidth">Half of consensus median peak width (for forced integration
        /// and the width floor).</param>
        public static ReconcileAction DetermineAction(
            double apexRt,
            IReadOnlyList<CwtCandidate> cwtCandidates,
            double expectedMeasuredRt,
            double rtTolerance,
            double halfWidth)
        {
            // Current peak already at expected RT?
            if (IsAtExpectedRt(apexRt, expectedMeasuredRt, rtTolerance))
                return ReconcileAction.Keep;

            // Pick the CWT candidate whose apex is closest to expectedMeasuredRt,
            // provided it lies within tolerance.
            if (cwtCandidates != null)
            {
                int bestIdx = -1;
                double bestDeviation = double.PositiveInfinity;
                for (int i = 0; i < cwtCandidates.Count; i++)
                {
                    double deviation = Math.Abs(cwtCandidates[i].ApexRt - expectedMeasuredRt);
                    if (deviation > rtTolerance)
                        continue;
                    if (deviation < bestDeviation)
                    {
                        bestDeviation = deviation;
                        bestIdx = i;
                    }
                }

                if (bestIdx >= 0)
                {
                    var c = cwtCandidates[bestIdx];
                    bool widen = IsNarrowerThanConsensus(c.StartRt, c.EndRt, halfWidth);
                    return new ReconcileAction.UseCwtPeak(
                        candidateIndex: bestIdx,
                        startRt: widen ? WidenedStart(c.StartRt, c.ApexRt, halfWidth) : c.StartRt,
                        apexRt: c.ApexRt,
                        endRt: widen ? WidenedEnd(c.EndRt, c.ApexRt, halfWidth) : c.EndRt);
                }
            }

            return new ReconcileAction.ForcedIntegration(
                expectedRt: expectedMeasuredRt,
                halfWidth: halfWidth);
        }

        /// <summary>
        /// True when boundaries from <paramref name="startRt"/> to <paramref name="endRt"/> are
        /// narrower than <see cref="MIN_PEAK_WIDTH_FRACTION"/> of the consensus median peak width
        /// (twice <paramref name="halfWidth"/>).
        /// </summary>
        public static bool IsNarrowerThanConsensus(double startRt, double endRt, double halfWidth)
        {
            return halfWidth > 0 && endRt - startRt < MIN_PEAK_WIDTH_FRACTION * 2 * halfWidth;
        }

        /// <summary>
        /// The start of a peak at <paramref name="apexRt"/> widened to at least
        /// <paramref name="halfWidth"/> before its apex. Never moves a start that is already earlier.
        /// </summary>
        public static double WidenedStart(double startRt, double apexRt, double halfWidth)
        {
            return Math.Min(startRt, apexRt - halfWidth);
        }

        /// <summary>
        /// The end of a peak at <paramref name="apexRt"/> widened to at least
        /// <paramref name="halfWidth"/> after its apex. Never moves an end that is already later.
        /// </summary>
        public static double WidenedEnd(double endRt, double apexRt, double halfWidth)
        {
            return Math.Max(endRt, apexRt + halfWidth);
        }

        /// <summary>
        /// True when a peak at <paramref name="apexRt"/> is within <paramref name="rtTolerance"/>
        /// of <paramref name="expectedMeasuredRt"/>: <see cref="DetermineAction"/> keeps it without
        /// reading its CWT candidates.
        /// </summary>
        public static bool IsAtExpectedRt(double apexRt, double expectedMeasuredRt, double rtTolerance)
        {
            return Math.Abs(apexRt - expectedMeasuredRt) <= rtTolerance;
        }

        // A candidate source over lists stored by ParquetIndex: the in-memory form of Plan.
        private static CwtCandidateSource ByParquetIndex(IReadOnlyList<FdrEntry> entries,
            IReadOnlyList<IReadOnlyList<CwtCandidate>> fileCwt)
        {
            if (fileCwt == null)
                return null;
            return indices =>
            {
                var lists = new IReadOnlyList<CwtCandidate>[indices.Count];
                for (int i = 0; i < indices.Count; i++)
                {
                    var parquetIndex = entries[indices[i]].ParquetIndex;
                    lists[i] = parquetIndex < (uint)fileCwt.Count
                        ? fileCwt[(int)parquetIndex.Value]
                        : Array.Empty<CwtCandidate>();
                }
                return lists;
            };
        }

        /// <summary>
        /// Sigma-clipped median: filter absolute residuals at
        /// <paramref name="clipThreshold"/> then return the median of the
        /// survivors. If fewer than <see cref="SIGMA_CLIP_MIN_SURVIVORS"/>
        /// survivors remain, fall back to the raw median of the full input.
        /// </summary>
        internal static double SigmaClippedMad(IReadOnlyList<double> absResiduals, double clipThreshold)
        {
            if (absResiduals == null || absResiduals.Count == 0)
                return 0.0;

            var clipped = new List<double>(absResiduals.Count);
            for (int i = 0; i < absResiduals.Count; i++)
            {
                if (absResiduals[i] <= clipThreshold)
                    clipped.Add(absResiduals[i]);
            }

            if (clipped.Count < SIGMA_CLIP_MIN_SURVIVORS)
            {
                var all = new double[absResiduals.Count];
                for (int i = 0; i < all.Length; i++)
                    all[i] = absResiduals[i];
                Array.Sort(all); // Array.Sort OK: median of single primitive array, no parallel data
                return all[all.Length / 2];
            }

            clipped.Sort(); // Array.Sort OK: median of a single primitive (double) list, no parallel data; tie order is irrelevant
            return clipped[clipped.Count / 2];
        }
    }
}

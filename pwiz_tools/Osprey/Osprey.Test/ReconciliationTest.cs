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

// Tests for Osprey.FDR.Reconciliation module.
// Ports the Rust reconciliation tests in
// osprey/crates/osprey/src/reconciliation.rs.

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Osprey.Chromatography;
using pwiz.Osprey.Core;
using pwiz.Osprey.FDR.Reconciliation;
using pwiz.Osprey.Tasks;

namespace pwiz.Osprey.Test
{
    [TestClass]
    public class ReconciliationTest
    {
        private const double TOLERANCE = 1e-9;

        #region WeightedMedian helper

        [TestMethod]
        public void TestWeightedMedianEmpty()
        {
            Assert.AreEqual(0.0, ConsensusRts.WeightedMedian(Array.Empty<(double, double)>()));
        }

        [TestMethod]
        public void TestWeightedMedianSingle()
        {
            Assert.AreEqual(3.5, ConsensusRts.WeightedMedian(new[] { (3.5, 1.0) }));
        }

        [TestMethod]
        public void TestWeightedMedianEqualWeights()
        {
            // Values 1, 2, 3, 4, 5 each with weight 1.0. Half = 2.5. Cumulative at
            // index 2 (value 3) reaches 3.0 >= 2.5 first, so median = 3.
            var pairs = new[] { (1.0, 1.0), (2.0, 1.0), (3.0, 1.0), (4.0, 1.0), (5.0, 1.0) };
            Assert.AreEqual(3.0, ConsensusRts.WeightedMedian(pairs));
        }

        [TestMethod]
        public void TestWeightedMedianUnequalWeights()
        {
            // One dominant weight pulls the median toward that value.
            // Values 1, 2, 10 with weights 1, 1, 10. Total = 12, half = 6.
            // Cumulative: 1 (<6), 2 (<6), 12 (>=6) → median = 10.
            var pairs = new[] { (1.0, 1.0), (2.0, 1.0), (10.0, 10.0) };
            Assert.AreEqual(10.0, ConsensusRts.WeightedMedian(pairs));
        }

        [TestMethod]
        public void TestWeightedMedianInsensitiveToInputOrder()
        {
            var sorted = new[] { (1.0, 0.5), (2.0, 0.5), (3.0, 5.0), (4.0, 0.5), (5.0, 0.5) };
            var shuffled = new[] { (3.0, 5.0), (5.0, 0.5), (1.0, 0.5), (4.0, 0.5), (2.0, 0.5) };
            Assert.AreEqual(ConsensusRts.WeightedMedian(sorted),
                              ConsensusRts.WeightedMedian(shuffled));
        }

        #endregion

        #region ComputeConsensusRts end-to-end

        [TestMethod]
        public void TestComputeEmptyReturnsEmpty()
        {
            var result = ConsensusRts.Compute(
                new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>(),
                new Dictionary<string, RTCalibration>(),
                consensusFdr: 0.01,
                proteinFdrThreshold: 0.0);

            Assert.AreEqual(0, result.Count);
        }

        [TestMethod]
        public void TestComputeThreeFileTargetWithPairedDecoy()
        {
            // Three files, identity RT calibration on each. One target peptide
            // detected at apex 10.0, 10.1, 9.9 across the three runs — consensus
            // library RT should land at one of those values (sigmoid-weighted,
            // non-interpolated cumulative median).
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration>
            {
                { @"f1", cal }, { @"f2", cal }, { @"f3", cal }
            };

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", PassingTarget(@"PEPTIDE1", apexRt: 10.0, score: 3.0)),
                Pair(@"f2", PassingTarget(@"PEPTIDE1", apexRt: 10.1, score: 3.0)),
                Pair(@"f3", PassingTarget(@"PEPTIDE1", apexRt: 9.9,  score: 3.0)),
            };

            var consensus = ConsensusRts.Compute(perFile, cals, 0.01, 0.0);

            Assert.AreEqual(1, consensus.Count);
            var entry = consensus[0];
            Assert.AreEqual(@"PEPTIDE1", entry.ModifiedSequence);
            Assert.IsFalse(entry.IsDecoy);
            Assert.AreEqual(3, entry.NRunsDetected);
            Assert.IsTrue(entry.ApexLibraryRtMad.HasValue,
                @"MAD should be populated with 3 runs");
            Assert.IsTrue(Math.Abs(entry.ConsensusLibraryRt - 10.0) <= 0.1,
                string.Format(@"consensus should be near 10.0, got {0}",
                              entry.ConsensusLibraryRt));
        }

        [TestMethod]
        public void TestComputePairedDecoyIncludedWhenTargetQualifies()
        {
            // Target qualifies in f1 + f2. A paired decoy (DECOY_PEPTIDE1)
            // appears in f3. The decoy consensus should be emitted even though
            // the decoy itself does not pass qualification.
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration>
            {
                { @"f1", cal }, { @"f2", cal }, { @"f3", cal }
            };

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", PassingTarget(@"PEPTIDE1", apexRt: 10.0, score: 3.0)),
                Pair(@"f2", PassingTarget(@"PEPTIDE1", apexRt: 10.1, score: 3.0)),
                Pair(@"f3", Decoy(@"DECOY_PEPTIDE1", apexRt: 15.0, score: -1.0)),
            };

            var consensus = ConsensusRts.Compute(perFile, cals, 0.01, 0.0);

            Assert.AreEqual(2, consensus.Count);
            Assert.IsFalse(consensus[0].IsDecoy);
            Assert.AreEqual(@"PEPTIDE1", consensus[0].ModifiedSequence);
            Assert.IsTrue(consensus[1].IsDecoy);
            Assert.AreEqual(@"DECOY_PEPTIDE1", consensus[1].ModifiedSequence);
        }

        [TestMethod]
        public void TestComputeLibraryDecoyPairedByBaseId()
        {
            // A library-supplied decoy (Carafe / FDRBench manifest) carries NO
            // "DECOY_" prefix on its modified sequence but shares the target's
            // base_id (entry_id & 0x7FFFFFFF, high bit set). ConsensusRts must
            // pair it by base_id, not by prefix-stripping, so it lands in the
            // consensus set -- otherwise its boundaries never get reconciled and
            // second-pass FDR is biased optimistic (osprey 0abe0ff). Companion to
            // TestComputePairedDecoyIncludedWhenTargetQualifies, which uses a
            // prefixed Osprey-generated decoy; this test fails under prefix-strip.
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration>
            {
                { @"f1", cal }, { @"f2", cal }, { @"f3", cal }
            };

            const uint baseId = 7u;
            var target1 = MakeEntry(@"PEPTIDEK", apexRt: 10.0, score: 3.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0, entryId: baseId);
            var target2 = MakeEntry(@"PEPTIDEK", apexRt: 10.1, score: 3.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0, entryId: baseId);
            // Library decoy: no DECOY_ prefix, high bit set, same base_id as target.
            var libraryDecoy = MakeEntry(@"EDITPEPK", apexRt: 15.0, score: -1.0,
                isDecoy: true, precursorQ: 1.0, peptideQ: 1.0, entryId: baseId | 0x80000000u);

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", new[] { target1 }),
                Pair(@"f2", new[] { target2 }),
                Pair(@"f3", new[] { libraryDecoy }),
            };

            var consensus = ConsensusRts.Compute(perFile, cals, 0.01, 0.0);

            Assert.AreEqual(2, consensus.Count,
                @"target + its no-prefix library decoy (paired by base_id) should both be in consensus");
            Assert.IsFalse(consensus[0].IsDecoy);
            Assert.AreEqual(@"PEPTIDEK", consensus[0].ModifiedSequence);
            Assert.IsTrue(consensus[1].IsDecoy);
            Assert.AreEqual(@"EDITPEPK", consensus[1].ModifiedSequence,
                @"library decoy with no DECOY_ prefix must be paired by base_id and included");
        }

        [TestMethod]
        public void TestComputeRejectsLowPrecursorQvalueDespiteProteinRescue()
        {
            // Mirrors Rust test_consensus_rejects_low_precursor_q_despite_protein_rescue.
            // Hard precursor-q gate must reject a target even when its protein
            // q-value would otherwise rescue it. Consensus is driven by the
            // detection's own apex_rt, so poor precursor-level evidence cannot
            // be rescued by protein-level aggregate evidence.
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration>
            {
                { @"f1", cal }, { @"f2", cal }
            };

            var weakPrecursor = new FdrEntry
            {
                EntryId = 1,
                IsDecoy = false,
                Charge = 2,
                ApexRt = 10.0,
                StartRt = 9.5,
                EndRt = 10.5,
                CoelutionSum = 1.0,
                Score = 3.0,
                RunPrecursorQvalue = 0.20,  // fails hard gate
                RunPeptideQvalue = 0.02,    // fails peptide too
                ExperimentProteinQvalue = 0.001,   // would rescue if allowed
                ModifiedSequence = @"PEPTIDE1",
            };
            var goodTarget = PassingTarget(@"PEPTIDE2", apexRt: 20.0, score: 3.0);

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", new[] { weakPrecursor }),
                Pair(@"f2", goodTarget),
            };

            var consensus = ConsensusRts.Compute(
                perFile, cals,
                consensusFdr: 0.01,
                proteinFdrThreshold: 0.01);

            Assert.AreEqual(1, consensus.Count);
            Assert.AreEqual(@"PEPTIDE2", consensus[0].ModifiedSequence);
        }

        [TestMethod]
        public void TestComputeProteinRescueUpgradesBorderlinePeptideQvalue()
        {
            // Precursor-q passes the hard gate, peptide-q is borderline but
            // fails consensus_fdr, protein-q passes protein threshold →
            // detection should be included.
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };

            var borderline = new FdrEntry
            {
                EntryId = 1,
                IsDecoy = false,
                Charge = 2,
                ApexRt = 10.0,
                StartRt = 9.5,
                EndRt = 10.5,
                CoelutionSum = 1.0,
                Score = 3.0,
                RunPrecursorQvalue = 0.005, // passes hard gate
                RunPeptideQvalue = 0.05,    // fails borderline
                ExperimentProteinQvalue = 0.005,   // rescues
                ModifiedSequence = @"PEPTIDE1",
            };

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", new[] { borderline }),
            };

            var consensus = ConsensusRts.Compute(
                perFile, cals,
                consensusFdr: 0.01,
                proteinFdrThreshold: 0.01);

            Assert.AreEqual(1, consensus.Count);
            Assert.AreEqual(@"PEPTIDE1", consensus[0].ModifiedSequence);

            // Repeat with protein rescue disabled — same detection must be rejected.
            var consensusNoRescue = ConsensusRts.Compute(
                perFile, cals,
                consensusFdr: 0.01,
                proteinFdrThreshold: 0.0);
            Assert.AreEqual(0, consensusNoRescue.Count);
        }

        [TestMethod]
        public void TestComputeSigmoidWeightingDownweightsNegativeScores()
        {
            // Mirrors Rust test_consensus_weighting_downweights_negative_score_detections.
            // Three detections: a strong positive-score detection at 10.0 and
            // two wrong-peak weak negative-score detections at 20.0. Sigmoid
            // weighting (~0.95 vs ~0.02) means the positive detection
            // dominates the weighted median.
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration>
            {
                { @"f1", cal }, { @"f2", cal }, { @"f3", cal }
            };

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", PassingTarget(@"PEPTIDE1", apexRt: 10.0, score: 3.0)),
                Pair(@"f2", PassingTarget(@"PEPTIDE1", apexRt: 20.0, score: -4.0)),
                Pair(@"f3", PassingTarget(@"PEPTIDE1", apexRt: 20.0, score: -4.0)),
            };

            var consensus = ConsensusRts.Compute(perFile, cals, 0.01, 0.0);

            Assert.AreEqual(1, consensus.Count);
            Assert.AreEqual(10.0, consensus[0].ConsensusLibraryRt, TOLERANCE);
        }

        [TestMethod]
        public void TestComputeFiltersNonPositiveCoelutionSum()
        {
            // Two detections: one with coelution_sum = 0 (anti-correlated /
            // forced integration at empty region), one positive. The
            // non-positive coelution entry must be excluded from the weighted
            // median; the remaining detection provides the consensus.
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration>
            {
                { @"f1", cal }, { @"f2", cal }
            };

            var zeroCoelution = new FdrEntry
            {
                EntryId = 1, IsDecoy = false, Charge = 2,
                ApexRt = 30.0, StartRt = 29.0, EndRt = 31.0,
                CoelutionSum = 0.0,
                Score = 3.0,
                RunPrecursorQvalue = 0.0, RunPeptideQvalue = 0.0,
                ModifiedSequence = @"PEPTIDE1",
            };
            var good = PassingTarget(@"PEPTIDE1", apexRt: 10.0, score: 3.0);

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", new[] { zeroCoelution }),
                Pair(@"f2", good),
            };

            var consensus = ConsensusRts.Compute(perFile, cals, 0.01, 0.0);

            Assert.AreEqual(1, consensus.Count);
            Assert.AreEqual(1, consensus[0].NRunsDetected);
            Assert.AreEqual(10.0, consensus[0].ConsensusLibraryRt, TOLERANCE);
        }

        [TestMethod]
        public void TestComputeMadNullBelowThreeDetections()
        {
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration>
            {
                { @"f1", cal }, { @"f2", cal }
            };

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", PassingTarget(@"PEPTIDE1", apexRt: 10.0, score: 3.0)),
                Pair(@"f2", PassingTarget(@"PEPTIDE1", apexRt: 11.0, score: 3.0)),
            };

            var consensus = ConsensusRts.Compute(perFile, cals, 0.01, 0.0);
            Assert.AreEqual(1, consensus.Count);
            Assert.AreEqual(2, consensus[0].NRunsDetected);
            Assert.IsFalse(consensus[0].ApexLibraryRtMad.HasValue);
        }

        [TestMethod]
        public void TestComputeDeterministicSortOrder()
        {
            // Two target peptides + one matching decoy. Output must be:
            // targets first (by modified_sequence ordinal), decoys last.
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", new[]
                {
                    MakeEntry(@"ZETA",  apexRt: 10.0, score: 3.0, isDecoy: false, precursorQ: 0.0, peptideQ: 0.0),
                    MakeEntry(@"ALPHA", apexRt: 10.0, score: 3.0, isDecoy: false, precursorQ: 0.0, peptideQ: 0.0),
                    MakeEntry(@"DECOY_ZETA", apexRt: 15.0, score: -1.0, isDecoy: true,
                              precursorQ: 1.0, peptideQ: 1.0),
                }),
            };

            var consensus = ConsensusRts.Compute(perFile, cals, 0.01, 0.0);

            Assert.AreEqual(3, consensus.Count);
            Assert.AreEqual(@"ALPHA", consensus[0].ModifiedSequence);
            Assert.IsFalse(consensus[0].IsDecoy);
            Assert.AreEqual(@"ZETA", consensus[1].ModifiedSequence);
            Assert.IsFalse(consensus[1].IsDecoy);
            Assert.AreEqual(@"DECOY_ZETA", consensus[2].ModifiedSequence);
            Assert.IsTrue(consensus[2].IsDecoy);
        }

        [TestMethod]
        public void TestComputeTargetWithoutCalibrationSkipped()
        {
            // File with no calibration entry → detection silently skipped
            // (matches Rust behavior: HashMap lookup returns None, detection
            // contributes nothing).
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", PassingTarget(@"PEPTIDE1", apexRt: 10.0, score: 3.0)),
                Pair(@"f_no_cal", PassingTarget(@"PEPTIDE1", apexRt: 99.0, score: 3.0)),
            };

            var consensus = ConsensusRts.Compute(perFile, cals, 0.01, 0.0);
            Assert.AreEqual(1, consensus.Count);
            Assert.AreEqual(1, consensus[0].NRunsDetected);
            Assert.AreEqual(10.0, consensus[0].ConsensusLibraryRt, TOLERANCE);
        }

        #endregion

        #region DetermineAction

        [TestMethod]
        public void TestDetermineActionApexWithinToleranceReturnsKeep()
        {
            var cwt = new[]
            {
                new CwtCandidate { ApexRt = 12.0, StartRt = 11.5, EndRt = 12.5 },
            };
            var action = ReconciliationPlanner.DetermineAction(
                apexRt: 10.05, cwtCandidates: cwt,
                expectedMeasuredRt: 10.0, rtTolerance: 0.1, halfWidth: 0.5);
            Assert.AreSame(ReconcileAction.Keep, action);
        }

        [TestMethod]
        public void TestDetermineActionPicksClosestCwtApex()
        {
            // Current apex is at 15.0, expected is 10.0 (outside tolerance).
            // Three CWT candidates: 12.0 (outside), 9.7 (within, |dev|=0.3),
            // 10.15 (within, |dev|=0.15). Must pick index 2.
            var cwt = new[]
            {
                new CwtCandidate { ApexRt = 12.0, StartRt = 11.5, EndRt = 12.5 },
                new CwtCandidate { ApexRt = 9.7,  StartRt = 9.2,  EndRt = 10.2 },
                new CwtCandidate { ApexRt = 10.15, StartRt = 9.65, EndRt = 10.65 },
            };
            var action = ReconciliationPlanner.DetermineAction(
                apexRt: 15.0, cwtCandidates: cwt,
                expectedMeasuredRt: 10.0, rtTolerance: 0.5, halfWidth: 0.5);

            Assert.IsInstanceOfType(action, typeof(ReconcileAction.UseCwtPeak));
            var use = (ReconcileAction.UseCwtPeak)action;
            Assert.AreEqual(2, use.CandidateIndex);
            Assert.AreEqual(10.15, use.ApexRt, TOLERANCE);
            Assert.AreEqual(9.65, use.StartRt, TOLERANCE);
            Assert.AreEqual(10.65, use.EndRt, TOLERANCE);
        }

        [TestMethod]
        public void TestDetermineActionForcedIntegrationWhenNoCwtInTolerance()
        {
            var cwt = new[]
            {
                new CwtCandidate { ApexRt = 15.0, StartRt = 14.5, EndRt = 15.5 },
                new CwtCandidate { ApexRt = 20.0, StartRt = 19.5, EndRt = 20.5 },
            };
            var action = ReconciliationPlanner.DetermineAction(
                apexRt: 15.0, cwtCandidates: cwt,
                expectedMeasuredRt: 10.0, rtTolerance: 0.5, halfWidth: 0.75);

            Assert.IsInstanceOfType(action, typeof(ReconcileAction.ForcedIntegration));
            var forced = (ReconcileAction.ForcedIntegration)action;
            Assert.AreEqual(10.0, forced.ExpectedRt, TOLERANCE);
            Assert.AreEqual(0.75, forced.HalfWidth, TOLERANCE);
        }

        [TestMethod]
        public void TestDetermineActionEmptyCwtForcesIntegration()
        {
            var action = ReconciliationPlanner.DetermineAction(
                apexRt: 15.0, cwtCandidates: Array.Empty<CwtCandidate>(),
                expectedMeasuredRt: 10.0, rtTolerance: 0.5, halfWidth: 0.4);

            Assert.IsInstanceOfType(action, typeof(ReconcileAction.ForcedIntegration));
            var forced = (ReconcileAction.ForcedIntegration)action;
            Assert.AreEqual(10.0, forced.ExpectedRt, TOLERANCE);
            Assert.AreEqual(0.4, forced.HalfWidth, TOLERANCE);
        }

        [TestMethod]
        public void TestDetermineActionNullCwtForcesIntegration()
        {
            var action = ReconciliationPlanner.DetermineAction(
                apexRt: 15.0, cwtCandidates: null,
                expectedMeasuredRt: 10.0, rtTolerance: 0.5, halfWidth: 0.3);

            Assert.IsInstanceOfType(action, typeof(ReconcileAction.ForcedIntegration));
        }

        /// <summary>
        /// Boundaries narrower than the consensus median peak width are widened around their own
        /// apex, on the short side(s) only: a kept peak becomes a WidenPeak action, and a re-picked
        /// CWT candidate keeps its pick with widened boundaries. Peaks already as wide as the
        /// consensus are left as they are.
        /// </summary>
        [TestMethod]
        public void TestReconciliationWidthFloor()
        {
            // Re-picked candidates, consensus width 0.8 (half width 0.4), expected RT 10.0
            ValidateRePickWidened(start: 9.95, apex: 10.0, end: 10.05, expectedStart: 9.6, expectedEnd: 10.4);
            ValidateRePickWidened(start: 9.5, apex: 10.0, end: 10.05, expectedStart: 9.5, expectedEnd: 10.4);
            ValidateRePickWidened(start: 9.55, apex: 10.0, end: 10.45, expectedStart: 9.55, expectedEnd: 10.45);

            // Kept peaks: apex at the expected RT, MakeEntry gives boundaries apex -/+ 0.5 (width 1.0)
            var narrow = MakeEntry(@"NARROW", apexRt: 10.0, score: 3.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0, entryId: 1);
            narrow.StartRt = 9.9;
            narrow.EndRt = 10.3;
            var wide = MakeEntry(@"WIDE", apexRt: 10.0, score: 3.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0, entryId: 2);
            var cals = new Dictionary<string, RTCalibration> { { @"f1", IdentityCalibration() } };
            var consensus = new[]
            {
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"NARROW", ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.8,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"WIDE", ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.8,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
            };
            var actions = ReconciliationPlanner.Plan(consensus,
                new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>> { Pair(@"f1", new[] { narrow, wide }) },
                new Dictionary<string, IReadOnlyList<IReadOnlyList<CwtCandidate>>>(),
                cals, cals, experimentFdr: 0.01);

            Assert.AreEqual(1, actions.Count);
            Assert.IsTrue(actions.TryGetValue((@"f1", 0), out var action));
            Assert.IsInstanceOfType(action, typeof(ReconcileAction.WidenPeak));
            var widen = (ReconcileAction.WidenPeak)action;
            Assert.AreEqual(9.6, widen.StartRt, TOLERANCE);
            Assert.AreEqual(10.0, widen.ApexRt, TOLERANCE);
            Assert.AreEqual(10.4, widen.EndRt, TOLERANCE);

            // Without a list to collect them, SelectMoves leaves kept peaks alone
            var planner = new ReconciliationPlanner.FilePlanner(consensus,
                new HashSet<(uint, byte)> { (1, 2), (2, 2) }, cals, cals);
            Assert.AreEqual(0, planner.SelectMoves(@"f1", null, new[] { narrow, wide }).Count);

            // A narrow decoy paired with NARROW is widened only when decoys are reconciled. The
            // second pass carries every decoy's first-pass values forward, so production plans
            // targets only and the decoy keeps its first-pass boundaries.
            var narrowDecoy = MakeEntry(@"DECOY_NARROW", apexRt: 10.0, score: 1.0,
                isDecoy: true, precursorQ: 1.0, peptideQ: 1.0, entryId: 1 | 0x80000000u);
            narrowDecoy.StartRt = 9.9;
            narrowDecoy.EndRt = 10.3;
            var consensusWithDecoy = consensus.Append(new PeptideConsensusRT
            {
                ModifiedSequence = @"DECOY_NARROW", IsDecoy = true, ConsensusLibraryRt = 10.0,
                MedianPeakWidth = 0.8, NRunsDetected = 3, ApexLibraryRtMad = 0.02,
            }).ToList();
            var survivors = new List<FdrEntry> { narrow, wide, narrowDecoy };
            var passing = new HashSet<(uint, byte)> { (1, 2), (2, 2) };
            var withDecoys = new List<KeyValuePair<int, ReconcileAction>>();
            new ReconciliationPlanner.FilePlanner(consensusWithDecoy, passing, cals, cals, reconcileDecoys: true)
                .SelectMoves(@"f1", null, survivors, withDecoys);
            Assert.AreEqual(2, withDecoys.Count);
            var targetsOnly = new List<KeyValuePair<int, ReconcileAction>>();
            new ReconciliationPlanner.FilePlanner(consensusWithDecoy, passing, cals, cals, reconcileDecoys: false)
                .SelectMoves(@"f1", null, survivors, targetsOnly);
            Assert.AreEqual(1, targetsOnly.Count);
            Assert.AreEqual(0, targetsOnly[0].Key);

            // The widening reaches the rescore through the run's reconciliation file: planned,
            // written by PartialRun, and hydrated onto the survivor it names
            var plan = new RescorePlan(null, true)
            {
                Widenings = new Dictionary<uint, ReconcileAction> { { narrow.EntryId, targetsOnly[0].Value } },
            };
            var file = RunReconciliationPlanner.PartialRun(plan);
            Assert.AreEqual(1, file.WidenPeakActions.Count);
            var run = new RunRescoreInputs
            {
                FileName = @"f1",
                InputPath = @"f1.mzML",
                Survivors = survivors,
                ReconciliationActions = new Dictionary<(string FileName, int Index), ReconcileAction>(),
            };
            RescoreHydration.ApplyPlan(run, file);
            Assert.AreEqual(1, run.ReconciliationActions.Count);
            Assert.IsTrue(run.ReconciliationActions.TryGetValue((@"f1", 0), out var hydrated));
            var hydratedWiden = (ReconcileAction.WidenPeak)hydrated;
            Assert.AreEqual(9.6, hydratedWiden.StartRt, TOLERANCE);
            Assert.AreEqual(10.0, hydratedWiden.ApexRt, TOLERANCE);
            Assert.AreEqual(10.4, hydratedWiden.EndRt, TOLERANCE);
        }

        private static void ValidateRePickWidened(double start, double apex, double end,
            double expectedStart, double expectedEnd)
        {
            var cwt = new[] { new CwtCandidate { ApexRt = apex, StartRt = start, EndRt = end } };
            var action = ReconciliationPlanner.DetermineAction(
                apexRt: 15.0, cwtCandidates: cwt,
                expectedMeasuredRt: 10.0, rtTolerance: 0.5, halfWidth: 0.4);
            Assert.IsInstanceOfType(action, typeof(ReconcileAction.UseCwtPeak));
            var use = (ReconcileAction.UseCwtPeak)action;
            Assert.AreEqual(0, use.CandidateIndex);
            Assert.AreEqual(apex, use.ApexRt, TOLERANCE);
            Assert.AreEqual(expectedStart, use.StartRt, TOLERANCE);
            Assert.AreEqual(expectedEnd, use.EndRt, TOLERANCE);
        }

        #endregion

        #region SigmaClippedMad

        [TestMethod]
        public void TestSigmaClippedMadEmpty()
        {
            Assert.AreEqual(0.0, ReconciliationPlanner.SigmaClippedMad(
                Array.Empty<double>(), clipThreshold: 1.0));
        }

        [TestMethod]
        public void TestSigmaClippedMadFallbackOnTooFewSurvivors()
        {
            // 19 small residuals + 5 large outliers. A tight clipThreshold
            // keeps 19 survivors (< min 20) so it falls back to the raw
            // (sorted) median of all 24 values.
            var residuals = new List<double>();
            for (int i = 0; i < 19; i++)
                residuals.Add(0.01 * i);
            residuals.AddRange(new[] { 5.0, 5.1, 5.2, 5.3, 5.4 });

            double mad = ReconciliationPlanner.SigmaClippedMad(residuals, clipThreshold: 1.0);

            // Sorted 24 values; median index 12 of sorted = 12 * 0.01 = 0.12.
            var sorted = residuals.ToArray();
            Array.Sort(sorted);
            Assert.AreEqual(sorted[12], mad, TOLERANCE);
        }

        [TestMethod]
        public void TestSigmaClippedMadUsesClippedMedianWhenEnoughSurvive()
        {
            // 40 residuals of 0.1 + 10 large outliers at 10.0. Clip at 1.0
            // survives 40 values; survivor median = 0.1.
            var residuals = new List<double>();
            for (int i = 0; i < 40; i++)
                residuals.Add(0.1);
            for (int i = 0; i < 10; i++)
                residuals.Add(10.0);

            double mad = ReconciliationPlanner.SigmaClippedMad(residuals, clipThreshold: 1.0);
            Assert.AreEqual(0.1, mad, TOLERANCE);
        }

        #endregion

        #region Plan

        [TestMethod]
        public void TestPlanEmptyConsensusReturnsEmpty()
        {
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };
            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", PassingTarget(@"PEPTIDE1", apexRt: 10.0, score: 3.0)),
            };

            var actions = ReconciliationPlanner.Plan(
                Array.Empty<PeptideConsensusRT>(),
                perFile,
                new Dictionary<string, IReadOnlyList<IReadOnlyList<CwtCandidate>>>(),
                cals, cals, experimentFdr: 0.01);

            Assert.AreEqual(0, actions.Count);
        }

        [TestMethod]
        public void TestPlanEntryAlreadyAtExpectedRtOmittedFromMap()
        {
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };

            var consensus = new[]
            {
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"PEPTIDE1", IsDecoy = false,
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.8,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
            };

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", PassingTarget(@"PEPTIDE1", apexRt: 10.0, score: 3.0)),
            };

            var actions = ReconciliationPlanner.Plan(
                consensus, perFile,
                new Dictionary<string, IReadOnlyList<IReadOnlyList<CwtCandidate>>>(),
                cals, cals, experimentFdr: 0.01);

            Assert.AreEqual(0, actions.Count);
        }

        [TestMethod]
        public void TestPlanWrongApexForcesIntegrationWithoutCwt()
        {
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };

            var consensus = new[]
            {
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"PEPTIDE1", IsDecoy = false,
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.8,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
            };

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", PassingTarget(@"PEPTIDE1", apexRt: 20.0, score: 3.0)),
            };

            var actions = ReconciliationPlanner.Plan(
                consensus, perFile,
                new Dictionary<string, IReadOnlyList<IReadOnlyList<CwtCandidate>>>(),
                cals, cals, experimentFdr: 0.01);

            Assert.AreEqual(1, actions.Count);
            var action = actions[(@"f1", 0)];
            Assert.IsInstanceOfType(action, typeof(ReconcileAction.ForcedIntegration));
            var forced = (ReconcileAction.ForcedIntegration)action;
            Assert.AreEqual(10.0, forced.ExpectedRt, 1e-6);
            Assert.AreEqual(0.4, forced.HalfWidth, 1e-6);
        }

        [TestMethod]
        public void TestPlanWrongApexPicksCwtCandidate()
        {
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };

            var consensus = new[]
            {
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"PEPTIDE1", IsDecoy = false,
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.8,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
            };

            // Entry ParquetIndex = 0 → look up CWT at index 0.
            var entry = MakeEntry(@"PEPTIDE1", apexRt: 20.0, score: 3.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
            entry.ParquetIndex = 0;

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", new[] { entry }),
            };

            // Two CWT candidates for entry 0 — index 1 is within tolerance.
            var cwtForFile = new IReadOnlyList<CwtCandidate>[]
            {
                new[]
                {
                    new CwtCandidate { ApexRt = 20.0, StartRt = 19.5, EndRt = 20.5 },
                    new CwtCandidate { ApexRt = 10.1, StartRt = 9.6,  EndRt = 10.6 },
                },
            };
            var cwt = new Dictionary<string, IReadOnlyList<IReadOnlyList<CwtCandidate>>>
            {
                { @"f1", cwtForFile },
            };

            var actions = ReconciliationPlanner.Plan(
                consensus, perFile, cwt, cals, cals, experimentFdr: 0.01);

            Assert.AreEqual(1, actions.Count);
            var action = actions[(@"f1", 0)];
            Assert.IsInstanceOfType(action, typeof(ReconcileAction.UseCwtPeak));
            var use = (ReconcileAction.UseCwtPeak)action;
            Assert.AreEqual(1, use.CandidateIndex);
            Assert.AreEqual(10.1, use.ApexRt, TOLERANCE);
        }

        [TestMethod]
        public void TestPlanNonPassingPrecursorSkipped()
        {
            // Target with high run-level q-values in the only run, and high
            // experiment q-values too. Best q > experimentFdr → not in the
            // passingPrecursors set → skipped even though the peptide is in
            // consensus.
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };

            var consensus = new[]
            {
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"PEPTIDE1", IsDecoy = false,
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.8,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
            };

            var failing = new FdrEntry
            {
                EntryId = 1, IsDecoy = false, Charge = 2,
                ApexRt = 20.0, StartRt = 19.5, EndRt = 20.5,
                CoelutionSum = 1.0, Score = 1.0,
                RunPrecursorQvalue = 0.9, RunPeptideQvalue = 0.9,
                ExperimentPrecursorQvalue = 0.9, ExperimentPeptideQvalue = 0.9,
                ModifiedSequence = @"PEPTIDE1",
            };

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", new[] { failing }),
            };

            var actions = ReconciliationPlanner.Plan(
                consensus, perFile,
                new Dictionary<string, IReadOnlyList<IReadOnlyList<CwtCandidate>>>(),
                cals, cals, experimentFdr: 0.01);

            Assert.AreEqual(0, actions.Count);
        }

        [TestMethod]
        public void TestPlanDecoyReconciledAlongsidePassingTarget()
        {
            // Target passes in f1, decoy appears in f1 at the wrong RT.
            // Decoy should be reconciled (ForcedIntegration here since no CWT).
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };

            var consensus = new[]
            {
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"PEPTIDE1", IsDecoy = false,
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.6,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"DECOY_PEPTIDE1", IsDecoy = true,
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.6,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
            };

            var target = MakeEntry(@"PEPTIDE1", apexRt: 10.0, score: 3.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
            var decoy = MakeEntry(@"DECOY_PEPTIDE1", apexRt: 25.0, score: -1.0,
                isDecoy: true, precursorQ: 1.0, peptideQ: 1.0);

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", new[] { target, decoy }),
            };

            var actions = ReconciliationPlanner.Plan(
                consensus, perFile,
                new Dictionary<string, IReadOnlyList<IReadOnlyList<CwtCandidate>>>(),
                cals, cals, experimentFdr: 0.01);

            // Target at 10.0 is already at consensus → Keep (absent).
            // Decoy at 25.0 is way off consensus 10.0 → needs reconciling.
            Assert.AreEqual(1, actions.Count);
            Assert.IsTrue(actions.ContainsKey((@"f1", 1)));
            Assert.IsInstanceOfType(
                actions[(@"f1", 1)], typeof(ReconcileAction.ForcedIntegration));
        }

        /// <summary>
        /// A planner told not to reconcile decoys (the transfer second pass, which carries every
        /// decoy's first-pass values forward) moves a misplaced target but leaves its misplaced
        /// paired decoy where the first pass put it; the default planner moves both.
        /// </summary>
        [TestMethod]
        public void TestPlanLeavesDecoysWhenNotReconcilingThem()
        {
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };
            var consensus = new[]
            {
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"PEPTIDE1", IsDecoy = false,
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.6,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"DECOY_PEPTIDE1", IsDecoy = true,
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.6,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
            };
            var entries = new[]
            {
                MakeEntry(@"PEPTIDE1", apexRt: 20.0, score: 3.0, isDecoy: false, precursorQ: 0.0, peptideQ: 0.0),
                MakeEntry(@"DECOY_PEPTIDE1", apexRt: 25.0, score: -1.0, isDecoy: true, precursorQ: 1.0, peptideQ: 1.0),
            };
            var passing = new HashSet<(uint, byte)>();
            ReconciliationPlanner.CollectPassingBaseIds(entries, 0.01, passing);

            foreach (bool reconcileDecoys in new[] { true, false })
            {
                var planner = new ReconciliationPlanner.FilePlanner(consensus, passing, cals, cals, reconcileDecoys);
                var fileActions = new List<KeyValuePair<int, ReconcileAction>>();
                planner.PlanFile(@"f1", entries, null, fileActions);
                var moved = fileActions.Select(a => a.Key).ToArray();
                if (reconcileDecoys)
                    CollectionAssert.AreEqual(new[] { 0, 1 }, moved);
                else
                    CollectionAssert.AreEqual(new[] { 0 }, moved);
            }
        }

        /// <summary>
        /// The transfer reconciliation set is the blib's reported precursors from first-pass
        /// experiment q-values: a precursor passing only at run level in some run is left out
        /// (the any-level rule admitted it), a failing charge of a passing peptide is left out
        /// when another charge passes, a peptide with no passing charge keeps its best one,
        /// decoys never enter, and each precursor maps to its base id for decoy pairing.
        /// </summary>
        [TestMethod]
        public void TestExperimentOutputSetIsTheBlibGate()
        {
            FdrEntry Target(string peptide, byte charge, uint entryId, double expPrecursorQ, double expPeptideQ,
                double runQ = 1.0, bool isDecoy = false)
            {
                return new FdrEntry
                {
                    EntryId = isDecoy ? entryId | 0x80000000u : entryId,
                    IsDecoy = isDecoy,
                    Charge = charge,
                    ModifiedSequence = peptide,
                    RunPrecursorQvalue = runQ,
                    RunPeptideQvalue = runQ,
                    ExperimentPrecursorQvalue = expPrecursorQ,
                    ExperimentPeptideQvalue = expPeptideQ,
                };
            }

            var run1 = new[]
            {
                Target(@"PEPA", 2, 1, 0.005, 0.005),
                Target(@"PEPA", 3, 2, 0.02, 0.005),
                Target(@"PEPB", 2, 3, 0.03, 0.008),
                Target(@"PEPC", 2, 5, 0.5, 0.5, runQ: 0.0),
                Target(@"DECOYA", 2, 1, 0.0, 0.0, isDecoy: true),
            };
            var run2 = new[]
            {
                Target(@"PEPB", 3, 4, 0.02, 0.008),
                Target(@"PEPD", 2, 6, 0.004, 0.02),
            };

            var set = new ExperimentOutputSet(FdrLevel.Peptide, 0.01);
            set.AddFile(run1);
            set.AddFile(run2);
            set.Finish(out var precursors, out var baseIds);

            CollectionAssert.AreEquivalent(new[] { (@"PEPA", (byte)2), (@"PEPB", (byte)3) }, precursors.ToArray());
            CollectionAssert.AreEquivalent(new[] { (1u, (byte)2), (4u, (byte)3) }, baseIds.ToArray());

            // The old rule admits the run-level passer PEPC and every passing peptide's charges.
            var anyLevel = new HashSet<(string ModifiedSequence, byte Charge)>();
            GapFillTargetIdentifier.CollectPassingPrecursors(run1, 0.01, anyLevel);
            Assert.IsTrue(anyLevel.Contains((@"PEPC", 2)));
            Assert.IsFalse(precursors.Contains((@"PEPC", 2)));
        }

        [TestMethod]
        public void TestPlanLibraryDecoyReconciledByBaseId()
        {
            // Library-supplied decoy (Carafe / FDRBench manifest): its modified
            // sequence is a raw scrambled sequence with NO "DECOY_" prefix, but
            // it shares the passing target's base_id (EntryId & 0x7FFFFFFF, with
            // the decoy's high bit set). The planner must pair it by base_id, not
            // by stripping a DECOY_ prefix from the modseq -- the pre-fix prefix
            // strip skipped such decoys entirely (0 actions), leaving second-pass
            // FDR trained on asymmetric target/decoy pools. Mirrors Rust
            // test_plan_reconciliation_includes_library_decoy_via_base_id.
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };

            const uint baseId = 7u;

            var consensus = new[]
            {
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"PEPTIDEK", IsDecoy = false,
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.6,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"EDITPEPK", IsDecoy = true, // no DECOY_ prefix
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.6,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
            };

            var target = MakeEntry(@"PEPTIDEK", apexRt: 10.0, score: 3.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0, entryId: baseId);
            var libraryDecoy = MakeEntry(@"EDITPEPK", apexRt: 25.0, score: -1.0,
                isDecoy: true, precursorQ: 1.0, peptideQ: 1.0, entryId: baseId | 0x80000000u);

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", new[] { target, libraryDecoy }),
            };

            var actions = ReconciliationPlanner.Plan(
                consensus, perFile,
                new Dictionary<string, IReadOnlyList<IReadOnlyList<CwtCandidate>>>(),
                cals, cals, experimentFdr: 0.01);

            // Target at 10.0 is already at consensus -> Keep (absent). The library
            // decoy at 25.0 is far off consensus 10.0 and, paired to the passing
            // target by base_id, must be reconciled (ForcedIntegration, no CWT).
            Assert.AreEqual(1, actions.Count);
            Assert.IsTrue(actions.ContainsKey((@"f1", 1)));
            Assert.IsInstanceOfType(
                actions[(@"f1", 1)], typeof(ReconcileAction.ForcedIntegration));
        }

        [TestMethod]
        public void TestPlanLibraryDecoyNotReconciledWhenTargetFails()
        {
            // Negative companion to TestPlanLibraryDecoyReconciledByBaseId: a
            // decoy is reconciled only when its PAIRED TARGET passed experiment
            // FDR. Here the target fails (high q-values), so its base_id is not
            // in the passing set and the library decoy -- though it shares that
            // base_id and sits far off consensus RT -- must NOT be reconciled.
            // Guards the base_id passing-set gate against a naive "reconcile
            // every decoy" change.
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };

            const uint baseId = 9u;
            var consensus = new[]
            {
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"PEPTIDEK", IsDecoy = false,
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.6,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"EDITPEPK", IsDecoy = true,
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.6,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
            };

            // Target FAILS experiment-FDR (high q-values); its library decoy is
            // off consensus RT but must stay unreconciled.
            var failingTarget = MakeEntry(@"PEPTIDEK", apexRt: 20.0, score: 0.5,
                isDecoy: false, precursorQ: 0.9, peptideQ: 0.9, entryId: baseId);
            var libraryDecoy = MakeEntry(@"EDITPEPK", apexRt: 25.0, score: -1.0,
                isDecoy: true, precursorQ: 1.0, peptideQ: 1.0, entryId: baseId | 0x80000000u);

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", new[] { failingTarget, libraryDecoy }),
            };

            var actions = ReconciliationPlanner.Plan(
                consensus, perFile,
                new Dictionary<string, IReadOnlyList<IReadOnlyList<CwtCandidate>>>(),
                cals, cals, experimentFdr: 0.01);

            // Target failed FDR -> passing set is empty -> neither the target nor
            // its paired decoy is reconciled.
            Assert.AreEqual(0, actions.Count);
        }

        [TestMethod]
        public void TestPlanNonConsensusPeptideSkipped()
        {
            var cal = IdentityCalibration();
            var cals = new Dictionary<string, RTCalibration> { { @"f1", cal } };

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", PassingTarget(@"NOT_IN_CONSENSUS", apexRt: 20.0, score: 3.0)),
            };

            var actions = ReconciliationPlanner.Plan(
                Array.Empty<PeptideConsensusRT>(),
                perFile,
                new Dictionary<string, IReadOnlyList<IReadOnlyList<CwtCandidate>>>(),
                cals, cals, experimentFdr: 0.01);

            Assert.AreEqual(0, actions.Count);
        }

        [TestMethod]
        public void TestPlanFallsBackToOriginalCalibrationWhenNoRefined()
        {
            var cal = IdentityCalibration();
            var originalCals = new Dictionary<string, RTCalibration> { { @"f1", cal } };

            var consensus = new[]
            {
                new PeptideConsensusRT
                {
                    ModifiedSequence = @"PEPTIDE1", IsDecoy = false,
                    ConsensusLibraryRt = 10.0, MedianPeakWidth = 0.8,
                    NRunsDetected = 3, ApexLibraryRtMad = 0.02,
                },
            };

            var perFile = new List<KeyValuePair<string, IReadOnlyList<FdrEntry>>>
            {
                Pair(@"f1", PassingTarget(@"PEPTIDE1", apexRt: 20.0, score: 3.0)),
            };

            var actions = ReconciliationPlanner.Plan(
                consensus, perFile,
                new Dictionary<string, IReadOnlyList<IReadOnlyList<CwtCandidate>>>(),
                perFileRefinedCal: new Dictionary<string, RTCalibration>(),
                perFileOriginalCal: originalCals,
                experimentFdr: 0.01);

            // Original cal still produces expectedRt = 10.0 for lib_rt 10.0,
            // so wrong-apex detection at 20.0 needs reconciliation.
            Assert.AreEqual(1, actions.Count);
            Assert.IsInstanceOfType(
                actions[(@"f1", 0)], typeof(ReconcileAction.ForcedIntegration));
        }

        #endregion

        #region CalibrationRefit

        [TestMethod]
        public void TestRefitReturnsNullWhenTooFewConsensusPoints()
        {
            // Three consensus peptides, three entries → 3 pairs, below the
            // 20-point minimum.
            var consensus = MakeConsensus(3);
            var entries = MakeRefitEntries(3, measuredOffset: 0.0);

            var cal = CalibrationRefit.Refit(consensus, entries, consensusFdr: 0.01);
            Assert.IsNull(cal);
        }

        [TestMethod]
        public void TestRefitReturnsNullWhenAllDecoys()
        {
            var consensus = MakeConsensus(30);
            var entries = new List<FdrEntry>();
            for (int i = 0; i < 30; i++)
            {
                entries.Add(MakeEntry(@"DECOY_PEP_" + i, apexRt: i, score: 1.0,
                    isDecoy: true, precursorQ: 0.0, peptideQ: 0.0));
            }

            var cal = CalibrationRefit.Refit(consensus, entries, consensusFdr: 0.01);
            Assert.IsNull(cal);
        }

        [TestMethod]
        public void TestRefitReturnsNullWhenAllFailExperimentFdr()
        {
            var consensus = MakeConsensus(30);
            var entries = new List<FdrEntry>();
            for (int i = 0; i < 30; i++)
            {
                var e = MakeEntry(@"PEP_" + i, apexRt: i, score: 1.0,
                    isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
                e.ExperimentPrecursorQvalue = 0.5;
                e.ExperimentPeptideQvalue = 0.5;
                entries.Add(e);
            }

            var cal = CalibrationRefit.Refit(consensus, entries, consensusFdr: 0.01);
            Assert.IsNull(cal);
        }

        [TestMethod]
        public void TestRefitProducesCalibrationFromValidConsensus()
        {
            // 30 peptides with consensus_library_rt = i. Entries have
            // apex_rt = 2*i + 5 (a linear 2x+5 shift, cleanly LOESS-fit-able).
            // Refit should predict measured ≈ 2x + 5 for library = x.
            var consensus = MakeConsensus(30);
            var entries = MakeRefitEntries(30, measuredOffset: 0.0, scale: 2.0, intercept: 5.0);

            var cal = CalibrationRefit.Refit(consensus, entries, consensusFdr: 0.01);
            Assert.IsNotNull(cal);

            double pred10 = cal.Predict(10.0);
            Assert.IsTrue(Math.Abs(pred10 - 25.0) < 1.0,
                string.Format(@"Predict(10) should be near 25, got {0}", pred10));
        }

        [TestMethod]
        public void TestRefitExcludesDecoysFromFit()
        {
            // 25 target peptides + 5 decoy entries whose ApexRt would wildly
            // distort a fit if not filtered. Refit should ignore decoys and
            // produce a linear calibration that matches the target data.
            var consensus = MakeConsensus(25);
            var entries = MakeRefitEntries(25, measuredOffset: 0.0, scale: 1.0, intercept: 0.0);
            for (int i = 0; i < 5; i++)
            {
                var decoy = MakeEntry(@"DECOY_PEP_" + i, apexRt: 1e6, score: -1.0,
                    isDecoy: true, precursorQ: 1.0, peptideQ: 1.0);
                decoy.ExperimentPrecursorQvalue = 1.0;
                decoy.ExperimentPeptideQvalue = 1.0;
                entries.Add(decoy);
            }

            var cal = CalibrationRefit.Refit(consensus, entries, consensusFdr: 0.01);
            Assert.IsNotNull(cal);
            Assert.IsTrue(Math.Abs(cal.Predict(10.0) - 10.0) < 1.0);
        }

        [TestMethod]
        public void TestRefitFollowsGradientEndAtConfiguredBandwidth()
        {
            // 200 consensus points, measured RT tracking library RT until the last 20, where the
            // gradient end bends to slope 3. The first pass needed a narrow span for such a bend;
            // the refit must use the span it is given, not a fixed 0.3 that smooths the bend away.
            const int n = 200, bend = 180;
            var consensus = MakeConsensus(n);
            var entries = MakeRefitEntries(n, measuredOffset: 0.0);
            for (int i = bend; i < n; i++)
                entries[i].ApexRt = i + 2.0 * (i - bend);
            double truth = (n - 1) + 2.0 * (n - 1 - bend);

            var narrow = CalibrationRefit.Refit(consensus, entries, consensusFdr: 0.01, bandwidth: 0.1);
            var wide = CalibrationRefit.Refit(consensus, entries, consensusFdr: 0.01, bandwidth: 0.3);
            var unspecified = CalibrationRefit.Refit(consensus, entries, consensusFdr: 0.01);
            Assert.IsNotNull(narrow);
            Assert.IsNotNull(wide);
            double errNarrow = Math.Abs(narrow.Predict(n - 1) - truth);
            double errWide = Math.Abs(wide.Predict(n - 1) - truth);
            Assert.IsTrue(errNarrow < 0.5, string.Format(@"span 0.1 misses the gradient end by {0}", errNarrow));
            Assert.IsTrue(errWide > 4 * errNarrow, string.Format(@"span 0.3 error {0} vs span 0.1 error {1}", errWide, errNarrow));
            // Unspecified keeps the historical span, so a run that does not set the bandwidth is unchanged
            for (int i = 0; i < n; i += 7)
                Assert.AreEqual(wide.Predict(i), unspecified.Predict(i));
        }

        #endregion

        #region MultiChargeConsensus

        [TestMethod]
        public void TestMultiChargeSingleEntryGroupProducesNoTargets()
        {
            var entries = new List<FdrEntry>
            {
                MakeEntry(@"PEPTIDE1", apexRt: 10.0, score: 3.0,
                          isDecoy: false, precursorQ: 0.0, peptideQ: 0.0),
            };

            var targets = MultiChargeConsensus.SelectRescoreTargets(entries, fdrThreshold: 0.01);
            Assert.AreEqual(0, targets.Count);
        }

        [TestMethod]
        public void TestMultiChargeNoPassingEntryInGroupSkipped()
        {
            // Two charges of the same peptide, both with q > threshold.
            var e1 = MakeEntry(@"PEPTIDE1", apexRt: 10.0, score: 0.0,
                isDecoy: false, precursorQ: 0.5, peptideQ: 0.5);
            e1.Charge = 2;
            var e2 = MakeEntry(@"PEPTIDE1", apexRt: 20.0, score: 0.0,
                isDecoy: false, precursorQ: 0.5, peptideQ: 0.5);
            e2.Charge = 3;

            var targets = MultiChargeConsensus.SelectRescoreTargets(
                new[] { e1, e2 }, fdrThreshold: 0.01);

            Assert.AreEqual(0, targets.Count);
        }

        [TestMethod]
        public void TestMultiChargeAllChargesAtSameApexNoRescore()
        {
            // Both charges pass FDR and are within tolerance of each other.
            var e1 = MakeEntry(@"PEPTIDE1", apexRt: 10.0, score: 3.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
            e1.Charge = 2;
            var e2 = MakeEntry(@"PEPTIDE1", apexRt: 10.05, score: 2.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
            e2.Charge = 3;

            var targets = MultiChargeConsensus.SelectRescoreTargets(
                new[] { e1, e2 }, fdrThreshold: 0.01);

            Assert.AreEqual(0, targets.Count);
        }

        [TestMethod]
        public void TestMultiChargeWrongApexChargeIsRescoreTarget()
        {
            // z=2 is the leader (highest SVM score). z=3 is at 20.0, way
            // outside tolerance of leader's consensus apex 10.0.
            var leader = MakeEntry(@"PEPTIDE1", apexRt: 10.0, score: 5.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
            leader.Charge = 2;
            var wrong = MakeEntry(@"PEPTIDE1", apexRt: 20.0, score: 2.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
            wrong.Charge = 3;

            var targets = MultiChargeConsensus.SelectRescoreTargets(
                new[] { leader, wrong }, fdrThreshold: 0.01);

            Assert.AreEqual(1, targets.Count);
            Assert.AreEqual(1, targets[0].Index);
            Assert.AreEqual(10.0, targets[0].Apex, TOLERANCE);
            Assert.AreEqual(9.5, targets[0].Start, TOLERANCE);
            Assert.AreEqual(10.5, targets[0].End, TOLERANCE);
        }

        [TestMethod]
        public void TestMultiChargeOnlyDivergentChargeIsRescored()
        {
            // z=2 is leader at apex 10.0. z=3 is at 10.02 (within tolerance).
            // z=4 is at 25.0 (way off). Only z=4 is a rescore target.
            var z2 = MakeEntry(@"PEPTIDE1", apexRt: 10.0, score: 5.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
            z2.Charge = 2;
            var z3 = MakeEntry(@"PEPTIDE1", apexRt: 10.02, score: 3.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
            z3.Charge = 3;
            var z4 = MakeEntry(@"PEPTIDE1", apexRt: 25.0, score: 1.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
            z4.Charge = 4;

            var targets = MultiChargeConsensus.SelectRescoreTargets(
                new[] { z2, z3, z4 }, fdrThreshold: 0.01);

            Assert.AreEqual(1, targets.Count);
            Assert.AreEqual(2, targets[0].Index); // z4 at position 2
        }

        [TestMethod]
        public void TestMultiChargeTieOnScoreLowerQvalueWins()
        {
            // Two passing entries with equal score but different qvalues.
            // Lower q-value should win. Third entry has a wrong apex and
            // should be a rescore target anchored at the winner's RT.
            var tieHighQ = MakeEntry(@"PEPTIDE1", apexRt: 30.0, score: 3.0,
                isDecoy: false, precursorQ: 0.009, peptideQ: 0.009);
            tieHighQ.Charge = 2;
            var tieLowQ = MakeEntry(@"PEPTIDE1", apexRt: 10.0, score: 3.0,
                isDecoy: false, precursorQ: 0.001, peptideQ: 0.001);
            tieLowQ.Charge = 3;
            var wrong = MakeEntry(@"PEPTIDE1", apexRt: 50.0, score: 1.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
            wrong.Charge = 4;

            var targets = MultiChargeConsensus.SelectRescoreTargets(
                new[] { tieHighQ, tieLowQ, wrong }, fdrThreshold: 0.01);

            // Leader should be tieLowQ (apex 10.0). Both the other entries
            // are far from it and should be rescore targets.
            Assert.AreEqual(2, targets.Count);
            foreach (var t in targets)
            {
                Assert.AreEqual(10.0, t.Apex, TOLERANCE,
                    @"targets should anchor on the low-qvalue leader");
            }
        }

        [TestMethod]
        public void TestMultiChargeDecoyAndTargetAreSeparateGroups()
        {
            // Target PEPTIDE1 and decoy DECOY_PEPTIDE1 are treated as
            // separate groups (different modified_sequence keys), so they
            // do not interfere.
            var t2 = MakeEntry(@"PEPTIDE1", apexRt: 10.0, score: 5.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
            t2.Charge = 2;
            var t3 = MakeEntry(@"PEPTIDE1", apexRt: 25.0, score: 1.0,
                isDecoy: false, precursorQ: 0.0, peptideQ: 0.0);
            t3.Charge = 3;
            var d2 = MakeEntry(@"DECOY_PEPTIDE1", apexRt: 40.0, score: 3.0,
                isDecoy: true, precursorQ: 0.0, peptideQ: 0.0);
            d2.Charge = 2;
            var d3 = MakeEntry(@"DECOY_PEPTIDE1", apexRt: 60.0, score: 1.0,
                isDecoy: true, precursorQ: 0.0, peptideQ: 0.0);
            d3.Charge = 3;

            var targets = MultiChargeConsensus.SelectRescoreTargets(
                new[] { t2, t3, d2, d3 }, fdrThreshold: 0.01);

            // t3 anchored at t2 (apex 10.0), d3 anchored at d2 (apex 40.0).
            Assert.AreEqual(2, targets.Count);
            // t3 was at index 1, d3 at index 3.
            foreach (var t in targets)
            {
                if (t.Index == 1)
                    Assert.AreEqual(10.0, t.Apex, TOLERANCE);
                else if (t.Index == 3)
                    Assert.AreEqual(40.0, t.Apex, TOLERANCE);
                else
                    Assert.Fail(@"unexpected index " + t.Index);
            }
        }

        #endregion

        #region Fixture helpers

        /// <summary>
        /// Identity LOESS calibration fit on 30 equally-spaced (x, x) points so
        /// InversePredict(y) = y for y in [0, 29].
        /// </summary>
        private static RTCalibration IdentityCalibration()
        {
            int n = 30;
            var libRts = new double[n];
            var measRts = new double[n];
            for (int i = 0; i < n; i++)
            {
                libRts[i] = i;
                measRts[i] = i;
            }
            var config = new RTCalibratorConfig
            {
                Bandwidth = 0.3,
                Degree = 1,
                MinPoints = 5,
                RobustnessIterations = 0,
                OutlierRetention = 1.0,
            };
            return new RTCalibrator(config).Fit(libRts, measRts);
        }

        private static KeyValuePair<string, IReadOnlyList<FdrEntry>> Pair(
            string fileName, IReadOnlyList<FdrEntry> entries)
        {
            return new KeyValuePair<string, IReadOnlyList<FdrEntry>>(fileName, entries);
        }

        private static IReadOnlyList<FdrEntry> PassingTarget(
            string modifiedSequence, double apexRt, double score)
        {
            return new[]
            {
                MakeEntry(modifiedSequence, apexRt, score,
                          isDecoy: false, precursorQ: 0.0, peptideQ: 0.0),
            };
        }

        private static IReadOnlyList<FdrEntry> Decoy(
            string modifiedSequence, double apexRt, double score)
        {
            return new[]
            {
                MakeEntry(modifiedSequence, apexRt, score,
                          isDecoy: true, precursorQ: 1.0, peptideQ: 1.0),
            };
        }

        private static FdrEntry MakeEntry(
            string modifiedSequence, double apexRt, double score,
            bool isDecoy, double precursorQ, double peptideQ, uint entryId = 1)
        {
            return new FdrEntry
            {
                EntryId = entryId,
                IsDecoy = isDecoy,
                Charge = 2,
                ApexRt = apexRt,
                StartRt = apexRt - 0.5,
                EndRt = apexRt + 0.5,
                CoelutionSum = 1.0,
                Score = score,
                RunPrecursorQvalue = precursorQ,
                RunPeptideQvalue = peptideQ,
                ExperimentProteinQvalue = 1.0,
                ModifiedSequence = modifiedSequence,
            };
        }

        /// <summary>
        /// Build <paramref name="count"/> target-only consensus entries with
        /// modified sequences PEP_0, PEP_1, ... and ConsensusLibraryRt = i.
        /// </summary>
        private static IReadOnlyList<PeptideConsensusRT> MakeConsensus(int count)
        {
            var result = new PeptideConsensusRT[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = new PeptideConsensusRT
                {
                    ModifiedSequence = @"PEP_" + i,
                    IsDecoy = false,
                    ConsensusLibraryRt = i,
                    MedianPeakWidth = 0.6,
                    NRunsDetected = 3,
                    ApexLibraryRtMad = 0.05,
                };
            }
            return result;
        }

        /// <summary>
        /// Build <paramref name="count"/> target entries paired with the
        /// consensus above: ApexRt = scale * i + intercept + measuredOffset.
        /// Experiment q-values default to 0, so entries pass any normal FDR.
        /// </summary>
        private static List<FdrEntry> MakeRefitEntries(
            int count, double measuredOffset,
            double scale = 1.0, double intercept = 0.0)
        {
            var result = new List<FdrEntry>(count);
            for (int i = 0; i < count; i++)
            {
                var e = MakeEntry(@"PEP_" + i,
                    apexRt: scale * i + intercept + measuredOffset,
                    score: 3.0, isDecoy: false,
                    precursorQ: 0.0, peptideQ: 0.0);
                // Experiment q-values default to 1.0 in the FdrEntry constructor,
                // so set them explicitly for the refit gate.
                e.ExperimentPrecursorQvalue = 0.0;
                e.ExperimentPeptideQvalue = 0.0;
                result.Add(e);
            }
            return result;
        }

        #endregion
    }
}

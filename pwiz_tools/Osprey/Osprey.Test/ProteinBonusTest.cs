/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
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
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Osprey.Core;
using pwiz.Osprey.FDR;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// The post-classifier protein bonus (<see cref="ProteinBonus"/>) on hand-built runs, where every
    /// expected value can be read off the fixture.
    /// </summary>
    [TestClass]
    public class ProteinBonusTest
    {
        private const double WEIGHT = 0.04;
        private const double SET_Q = 0.05;

        // Peptide A has two charges (1, 2); B (3) and C (4) share protein P1 with it; C is also on
        // Q1 with D (5); E (6) is alone on R1; F (7) is on no protein.
        private static readonly ProteinBestMembership.Precursor[] PRECURSORS =
        {
            new ProteinBestMembership.Precursor(1, @"AAA", new[] { @"P1" }),
            new ProteinBestMembership.Precursor(2, @"AAA", new[] { @"P1" }),
            new ProteinBestMembership.Precursor(3, @"BBB", new[] { @"P1" }),
            new ProteinBestMembership.Precursor(4, @"CCC", new[] { @"P1", @"Q1" }),
            new ProteinBestMembership.Precursor(5, @"DDD", new[] { @"Q1" }),
            new ProteinBestMembership.Precursor(6, @"EEE", new[] { @"R1" }),
            new ProteinBestMembership.Precursor(7, @"FFF", Array.Empty<string>())
        };

        [TestMethod]
        public void TestProteinBonus()
        {
            AssertEvidenceExcludesTheCandidatesPeptide();
            AssertThresholdGatesTheBonus();
            AssertPairedDecoyReadsItsTarget();
            AssertEmptySetAddsNothing();
            AssertOrderIndependentBits();
            AssertRequestRefusesBadSettings();
            AssertSettingsKeyAndRefusals();
        }

        /// <summary>A run: rows of (entry_id, is decoy, calibrated score, run precursor q).</summary>
        private sealed class Run
        {
            public readonly List<uint> EntryIds = new List<uint>();
            public readonly List<bool> IsDecoys = new List<bool>();
            public readonly List<double> Scores = new List<double>();
            public readonly List<double> RunQs = new List<double>();

            public Run Target(uint baseId, double score, double q)
            {
                return Add(baseId, false, score, q);
            }

            public Run Decoy(uint baseId, double score, double q)
            {
                return Add(baseId | LibraryEntry.DECOY_ID_BIT, true, score, q);
            }

            private Run Add(uint entryId, bool isDecoy, double score, double q)
            {
                EntryIds.Add(entryId);
                IsDecoys.Add(isDecoy);
                Scores.Add(score);
                RunQs.Add(q);
                return this;
            }

            public double[] Apply(out double[] bonusByRow, out double threshold)
            {
                var request = new ProteinBonusRequest(ProteinBestMembership.Build(PRECURSORS), WEIGHT, SET_Q);
                return ProteinBonus.Apply(request, EntryIds, IsDecoys, Scores, RunQs, out bonusByRow, out threshold);
            }
        }

        /// <summary>The set S is A (both charges), B, D, E and F: on P1 two peptides, on Q1 and R1 one each.</summary>
        private static Run Fixture()
        {
            return new Run().Target(1, 2.0, 0.01).Target(2, 1.5, 0.02).Target(3, 1.0, 0.03)
                .Target(4, 0.2, 0.5).Target(5, 1.2, 0.04).Target(6, 3.0, 0.01).Target(7, 2.5, 0.01);
        }

        private static double Bonus(int evidence)
        {
            return WEIGHT * Math.Log(1.0 + evidence);
        }

        private static void AssertEvidenceExcludesTheCandidatesPeptide()
        {
            Fixture().Apply(out var bonus, out _);
            Assert.AreEqual(Bonus(1), bonus[0], 1e-15, @"A on P1 counts B, not itself");
            Assert.AreEqual(Bonus(1), bonus[1], 1e-15, @"A's other charge is the same peptide, not evidence");
            Assert.AreEqual(Bonus(1), bonus[2], 1e-15, @"B on P1 counts A once, for two charges");
            Assert.AreEqual(Bonus(2), bonus[3], 1e-15, @"C, not in S, counts A and B on P1, the larger of P1 and Q1");
            Assert.AreEqual(0, bonus[4], @"D is alone in S on Q1");
            Assert.AreEqual(0, bonus[5], @"E is alone on R1");
            Assert.AreEqual(0, bonus[6], @"F is on no protein");
        }

        private static void AssertThresholdGatesTheBonus()
        {
            var run = Fixture();
            var bonused = run.Apply(out var bonus, out double threshold);
            Assert.AreEqual(1.0, threshold, @"the lowest score in S, B's");
            Assert.AreEqual(1.0 + bonus[2], bonused[2], @"B, at the threshold, gains its bonus");
            Assert.AreEqual(2.0 + bonus[0], bonused[0]);
            Assert.AreEqual(0.2, bonused[3], @"C, below the threshold, keeps its score whatever its evidence");
            for (int r = 0; r < bonused.Length; r++)
            {
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(ProteinBonus.Add(run.Scores[r], bonus[r], threshold)),
                    BitConverter.DoubleToInt64Bits(bonused[r]), @"the second pass's Add gives the first pass's bits");
            }
        }

        private static void AssertPairedDecoyReadsItsTarget()
        {
            // A decoy at a confident run q is neither evidence nor the threshold.
            var run = Fixture().Decoy(4, 1.1, 0.001).Decoy(3, 0.5, 0.001);
            var bonused = run.Apply(out var bonus, out double threshold);
            Assert.AreEqual(1.0, threshold, @"a decoy does not lower the threshold");
            Assert.AreEqual(Bonus(2), bonus[7], 1e-15, @"C's decoy reads C's evidence");
            Assert.AreEqual(1.1 + bonus[7], bonused[7], @"and gains it above the threshold");
            Assert.AreEqual(Bonus(1), bonus[8], 1e-15, @"B's decoy reads B's evidence");
            Assert.AreEqual(0.5, bonused[8], @"and keeps its score below the threshold");
        }

        private static void AssertEmptySetAddsNothing()
        {
            var run = new Run().Target(1, 2.0, 0.2).Target(3, 1.0, 0.3).Decoy(1, 1.5, 0.01);
            var bonused = run.Apply(out var bonus, out double threshold);
            Assert.AreEqual(double.MaxValue, threshold, @"finite, so a model file can hold it");
            Assert.IsTrue(bonus.All(b => b == 0));
            CollectionAssert.AreEqual(run.Scores.ToArray(), bonused);
        }

        private static void AssertOrderIndependentBits()
        {
            var run = Fixture().Decoy(4, 1.1, 0.001);
            var bonused = run.Apply(out _, out double threshold);
            var order = new[] { 7, 3, 0, 6, 2, 5, 1, 4 };
            var reversed = new Run();
            foreach (int r in order)
            {
                if (run.IsDecoys[r])
                    reversed.Decoy(run.EntryIds[r] & ~LibraryEntry.DECOY_ID_BIT, run.Scores[r], run.RunQs[r]);
                else
                    reversed.Target(run.EntryIds[r], run.Scores[r], run.RunQs[r]);
            }
            var reorderedBonused = reversed.Apply(out _, out double reorderedThreshold);
            Assert.AreEqual(threshold, reorderedThreshold);
            for (int k = 0; k < order.Length; k++)
            {
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(bonused[order[k]]),
                    BitConverter.DoubleToInt64Bits(reorderedBonused[k]));
            }
        }

        private static void AssertRequestRefusesBadSettings()
        {
            var membership = ProteinBestMembership.Build(PRECURSORS);
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new ProteinBonusRequest(membership, 0, SET_Q));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new ProteinBonusRequest(membership, WEIGHT, 1));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new ProteinBonusRequest(membership, WEIGHT, 0));
        }

        private const string ENV_WEIGHT = @"OSPREY_PROTEIN_BONUS_WEIGHT";
        private const string ENV_SET_Q = @"OSPREY_PROTEIN_BONUS_SET_Q";

        private static void AssertSettingsKeyAndRefusals()
        {
            var bonus = new OspreyConfig { ProteinBoost = ProteinBoost.bonus };
            var best = new OspreyConfig { ProteinBoost = ProteinBoost.best };
            string savedWeight = Environment.GetEnvironmentVariable(ENV_WEIGHT);
            string savedSetQ = Environment.GetEnvironmentVariable(ENV_SET_Q);
            try
            {
                Environment.SetEnvironmentVariable(ENV_WEIGHT, null);
                Environment.SetEnvironmentVariable(ENV_SET_Q, null);

                // The key: empty unless the bonus is on, so no existing directory moves; both settings otherwise.
                Assert.AreEqual(string.Empty, OspreyEnvironment.ProteinBonusValidityKeySuffix(best));
                Assert.AreEqual(string.Empty, OspreyEnvironment.ProteinBonusValidityKeySuffix(null));
                string defaults = OspreyEnvironment.ProteinBonusValidityKeySuffix(bonus);
                Assert.AreEqual(@";proteinbonus=0.03;proteinbonussetq=0.05", defaults);
                Assert.AreEqual(@"level=6;weight=0.03;set_q=0.05", OspreyEnvironment.ProteinBonusMetadata(bonus));
                Assert.IsNull(OspreyEnvironment.ValidateProteinBonusSettings(bonus));
                Assert.IsNull(OspreyEnvironment.ValidateProteinBonusSettings(best));

                // --protein-bonus maps 1-10 onto the weight, 0.005 per step, so its ends are 0.005 and 0.05.
                var bonusMax = new OspreyConfig { ProteinBoost = ProteinBoost.bonus, ProteinBonusLevel = 10, ProteinBonusLevelGiven = true };
                var bonusMin = new OspreyConfig { ProteinBoost = ProteinBoost.bonus, ProteinBonusLevel = 1, ProteinBonusLevelGiven = true };
                Assert.AreEqual(@";proteinbonus=0.05;proteinbonussetq=0.05", OspreyEnvironment.ProteinBonusValidityKeySuffix(bonusMax));
                Assert.AreEqual(@";proteinbonus=0.005;proteinbonussetq=0.05", OspreyEnvironment.ProteinBonusValidityKeySuffix(bonusMin));
                Assert.AreEqual(@"level=10;weight=0.05;set_q=0.05", OspreyEnvironment.ProteinBonusMetadata(bonusMax));
                Assert.IsNull(OspreyEnvironment.ValidateProteinBonusSettings(bonusMax));
                // Given with an explicit best or off, it would do nothing: refused, like the developer switches.
                var bestWithLevel = new OspreyConfig { ProteinBoost = ProteinBoost.best, ProteinBonusLevelGiven = true };
                StringAssert.Contains(OspreyEnvironment.ValidateProteinBonusSettings(bestWithLevel), OspreyArgNames.Text(OspreyArgNames.PROTEIN_BONUS));

                Environment.SetEnvironmentVariable(ENV_WEIGHT, @"0.02");
                Assert.AreEqual(@";proteinbonus=0.02;proteinbonussetq=0.05", OspreyEnvironment.ProteinBonusValidityKeySuffix(bonus));
                // The developer weight replaces the level, so the output records no level.
                Assert.AreEqual(@"weight=0.02;set_q=0.05", OspreyEnvironment.ProteinBonusMetadata(bonus));
                Assert.IsNull(OspreyEnvironment.ValidateProteinBonusSettings(bonus));
                StringAssert.Contains(OspreyEnvironment.ValidateProteinBonusSettings(best), ENV_WEIGHT);
                // Both at once would leave one of them silently ignored.
                StringAssert.Contains(OspreyEnvironment.ValidateProteinBonusSettings(bonusMax), ENV_WEIGHT);
                Environment.SetEnvironmentVariable(ENV_WEIGHT, null);

                Environment.SetEnvironmentVariable(ENV_SET_Q, @"0.1");
                Assert.AreNotEqual(defaults, OspreyEnvironment.ProteinBonusValidityKeySuffix(bonus), @"the set q is keyed");
                StringAssert.Contains(OspreyEnvironment.ValidateProteinBonusSettings(best), ENV_SET_Q);

                foreach (string bad in new[] { @"0", @"-0.1", @"x" })
                {
                    Environment.SetEnvironmentVariable(ENV_WEIGHT, bad);
                    StringAssert.Contains(OspreyEnvironment.ValidateProteinBonusSettings(bonus), ENV_WEIGHT);
                }
                Environment.SetEnvironmentVariable(ENV_WEIGHT, null);
                foreach (string bad in new[] { @"0", @"1", @"x" })
                {
                    Environment.SetEnvironmentVariable(ENV_SET_Q, bad);
                    StringAssert.Contains(OspreyEnvironment.ValidateProteinBonusSettings(bonus), ENV_SET_Q);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(ENV_WEIGHT, savedWeight);
                Environment.SetEnvironmentVariable(ENV_SET_Q, savedSetQ);
            }
        }
    }
}

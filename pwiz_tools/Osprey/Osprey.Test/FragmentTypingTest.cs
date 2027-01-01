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
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.BiblioSpec.IO;
using pwiz.Osprey.Core;
using pwiz.Osprey.IO;
using pwiz.Osprey.Scoring;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// Osprey's own fragment typing (<see cref="FragmentTyping"/>) and its comparison with the
    /// types a library states (<see cref="FragmentTypeCheck"/>).
    /// </summary>
    [TestClass]
    public class FragmentTypingTest
    {
        private const string SEQUENCE = @"PEPTIDEK";
        private const double PHOSPHO = 79.966331;

        // The first twelve residues repeat the first six, so b6 and b12^2 share one m/z.
        private const string REPEAT = @"AAAAAAAAAAAAAAK";

        [TestMethod]
        public void TestFragmentTypingRules()
        {
            AssertNearestPrimaryIonWithinTolerance();
            AssertChargeLimitAndNoLosses();
            AssertPhosphoLossesTyped();
            AssertTiesAndOnePeakPerIon();
            AssertNearerIonWinsOverLowerCharge();
            AssertStackedModificationsType();
            AssertNonFinitePeakIsUntyped();
            AssertLadderMatchesFragmentMz();
        }

        /// <summary>
        /// The ladder the typing reads its candidates from (<see cref="FragmentLadder.Build"/>,
        /// which sums each ion's residues once per peptide) is bit-identical, slot by slot, to the
        /// ion-at-a-time <see cref="PeptideFragmentMass.CalculateFragmentMz"/>: the same
        /// additions in the same order. Checked on unmodified, modified (stacked at one residue,
        /// and at a position past the end, which the ion sum ignores) and selenocysteine peptides,
        /// one with a residue of no standard mass (every ion spanning it has no m/z), at every
        /// precursor charge the ladder distinguishes.
        /// </summary>
        private static void AssertLadderMatchesFragmentMz()
        {
            var cases = new[]
            {
                (SEQUENCE, new Modification[0]),
                (REPEAT, new Modification[0]),
                (@"MPEPTIDEK", new[]
                {
                    new Modification { Position = 0, MassDelta = 42.010565 },
                    new Modification { Position = 0, MassDelta = 15.994915 },
                    new Modification { Position = 8, MassDelta = 8.014199 },
                    new Modification { Position = 9, MassDelta = 1.0 },
                }),
                (@"GIRSHNETPEK", new[] { new Modification { Position = 4, MassDelta = 79.966331 } }),
                (@"SECUIDEK", new[] { new Modification { Position = 2, MassDelta = 57.021464 } }),
                (@"PEPBTIDEK", new Modification[0]),
                (@"XPEPTIDEK", new Modification[0]),
                (@"PEPTIDEX", new Modification[0]),
                (@"AK", new Modification[0]),
                (@"K", new Modification[0]),
            };
            foreach (var (sequence, mods) in cases)
            {
                var modMasses = PeptideFragmentMass.ModMassesByPosition(mods);
                for (int precursorCharge = 1; precursorCharge <= 3; precursorCharge++)
                {
                    var ladder = FragmentLadder.Build(sequence, mods, precursorCharge);
                    Assert.AreEqual(FragmentLadder.SlotCount(sequence.Length), ladder.Length);
                    for (int slot = 0; slot < ladder.Length; slot++)
                    {
                        int charge = FragmentLadder.ChargeOf(slot);
                        double? expected = charge > Math.Min(precursorCharge, FragmentLadder.MAX_FRAGMENT_CHARGE)
                            ? null
                            : PeptideFragmentMass.CalculateFragmentMz(FragmentLadder.IonTypeOf(slot),
                                FragmentLadder.OrdinalOf(slot, sequence.Length), (byte)charge, sequence, modMasses, null);
                        string where = string.Format(@"{0} z{1} slot {2} ({3}{4}^{5})", sequence, precursorCharge, slot,
                            FragmentLadder.IonTypeOf(slot), FragmentLadder.OrdinalOf(slot, sequence.Length), charge);
                        if (expected == null)
                            Assert.IsTrue(double.IsNaN(ladder[slot]), where);
                        else
                            Assert.AreEqual(BitConverter.DoubleToInt64Bits(expected.Value), BitConverter.DoubleToInt64Bits(ladder[slot]), where);
                    }
                }
            }
        }

        /// <summary>
        /// A peak takes the nearest primary b or y ion within the search tolerance - ppm taken at
        /// the ion's m/z, or Th - and a peak just outside it stays Unknown.
        /// </summary>
        private static void AssertNearestPrimaryIonWithinTolerance()
        {
            double y3 = Mz(IonType.Y, 3, 1, SEQUENCE, null);
            double b4 = Mz(IonType.B, 4, 1, SEQUENCE, null);
            var ppm10 = FragmentToleranceConfig.Hram(10);
            double inside = y3 * 9.9e-6;
            double outside = y3 * 10.1e-6;
            var types = Type(SEQUENCE, 2, ppm10, y3, y3 + inside, y3 - inside, y3 + outside, b4);
            AssertIon(types[0], IonType.Y, 3, 1);
            AssertIon(types[1], IonType.Y, 3, 1);
            AssertIon(types[2], IonType.Y, 3, 1);
            Assert.AreEqual(IonType.Unknown, types[3].IonType, @"just outside 10 ppm");
            AssertIon(types[4], IonType.B, 4, 1);

            // Unit resolution: 0.5 Th. y4 has no other ion within reach; y3 does - b7^2 sits
            // 0.5 Th above it - so a peak between them takes the nearer.
            var th05 = FragmentToleranceConfig.UnitResolution(0.5);
            double y4 = Mz(IonType.Y, 4, 1, SEQUENCE, null);
            double b7Doubly = Mz(IonType.B, 7, 2, SEQUENCE, null);
            types = Type(SEQUENCE, 2, th05, y4 + 0.45, y4 - 0.55, y3 + 0.2, b7Doubly - 0.2);
            AssertIon(types[0], IonType.Y, 4, 1);
            Assert.AreEqual(IonType.Unknown, types[1].IonType, @"just outside 0.5 Th");
            AssertIon(types[2], IonType.Y, 3, 1);
            AssertIon(types[3], IonType.B, 7, 2);
        }

        /// <summary>
        /// Fragment charge runs to min(precursor charge, 2): a doubly charged ion is typed for a
        /// 2+ precursor and not for a 1+ one, and no triply charged ion is typed for a 3+ one. A
        /// neutral-loss peak is not typed as the ion it lost from.
        /// </summary>
        private static void AssertChargeLimitAndNoLosses()
        {
            var ppm10 = FragmentToleranceConfig.Hram(10);
            double y6Doubly = Mz(IonType.Y, 6, 2, SEQUENCE, null);
            double y7Triply = Mz(IonType.Y, 7, 3, SEQUENCE, null);
            double y5Water = Mz(IonType.Y, 5, 1, SEQUENCE, NeutralLoss.H2OMass);
            AssertIon(Type(SEQUENCE, 2, ppm10, y6Doubly)[0], IonType.Y, 6, 2);
            Assert.AreEqual(IonType.Unknown, Type(SEQUENCE, 1, ppm10, y6Doubly)[0].IonType, @"no 2+ ion of a 1+ precursor");
            Assert.AreEqual(IonType.Unknown, Type(SEQUENCE, 3, ppm10, y7Triply)[0].IonType, @"no 3+ ions");
            Assert.AreEqual(IonType.Unknown, Type(SEQUENCE, 2, ppm10, y5Water)[0].IonType, @"no neutral losses");

            Assert.IsTrue(FragmentTyping.IsPrimary(new FragmentAnnotation { IonType = IonType.Y, Ordinal = 3, Charge = 2 }));
            Assert.IsFalse(FragmentTyping.IsPrimary(new FragmentAnnotation { IonType = IonType.Y, Ordinal = 3, Charge = 3 }));
            Assert.IsFalse(FragmentTyping.IsPrimary(new FragmentAnnotation { IonType = IonType.A, Ordinal = 3, Charge = 1 }));
            Assert.IsFalse(FragmentTyping.IsPrimary(new FragmentAnnotation
                { IonType = IonType.Y, Ordinal = 3, Charge = 1, NeutralLoss = NeutralLossCode.H2O }));
        }

        /// <summary>
        /// The H3PO4 loss of an ion spanning a phosphorylated serine or threonine is typed as that
        /// loss, at either fragment charge. Nothing else becomes a loss: not an ion that does not
        /// span the site, not one of a phosphorylated tyrosine or of an unmodified peptide. A loss
        /// and a primary ion both in reach of a peak follow the one rule: the nearer.
        /// </summary>
        private static void AssertPhosphoLossesTyped()
        {
            const string sequence = @"PEPSIDEYK";
            var ppm10 = FragmentToleranceConfig.Hram(10);
            var serine = new[] { new Modification { Position = 3, MassDelta = PHOSPHO } };
            var modMasses = PeptideFragmentMass.ModMassesByPosition(serine);
            double y7Loss = PeptideFragmentMass.CalculateFragmentMz(IonType.Y, 7, 1, sequence, modMasses, NeutralLoss.H3PO4Mass).Value;
            double b5LossDoubly = PeptideFragmentMass.CalculateFragmentMz(IonType.B, 5, 2, sequence, modMasses, NeutralLoss.H3PO4Mass).Value;
            double y7 = PeptideFragmentMass.CalculateFragmentMz(IonType.Y, 7, 1, sequence, modMasses, null).Value;
            double y4Loss = PeptideFragmentMass.CalculateFragmentMz(IonType.Y, 4, 1, sequence, modMasses, NeutralLoss.H3PO4Mass).Value;
            var fragments = Fragments((y7Loss, 1f), (b5LossDoubly, 0.5f), (y7, 0.4f), (y4Loss, 0.3f));
            var stats = new FragmentTypingStats();
            FragmentTyping.TypeFragments(sequence, serine, 2, fragments, ppm10, stats);
            BlibLibraryInputTest.AssertAnnotation(fragments[0].Annotation, IonType.Y, 7, 1, NeutralLossCode.H3PO4);
            BlibLibraryInputTest.AssertAnnotation(fragments[1].Annotation, IonType.B, 5, 2, NeutralLossCode.H3PO4);
            AssertIon(fragments[2].Annotation, IonType.Y, 7, 1);
            Assert.AreEqual(IonType.Unknown, fragments[3].Annotation.IonType, @"y4 does not span the site");
            Assert.AreEqual(3, stats.Typed);
            Assert.AreEqual(1, stats.Untyped);

            var tyrosine = new[] { new Modification { Position = 7, MassDelta = PHOSPHO } };
            double y3TyrosineLoss = PeptideFragmentMass.CalculateFragmentMz(IonType.Y, 3, 1, sequence,
                PeptideFragmentMass.ModMassesByPosition(tyrosine), NeutralLoss.H3PO4Mass).Value;
            fragments = Fragments((y3TyrosineLoss, 1f));
            FragmentTyping.TypeFragments(sequence, tyrosine, 2, fragments, ppm10, null);
            Assert.AreEqual(IonType.Unknown, fragments[0].Annotation.IonType, @"phosphotyrosine loses no H3PO4");
            Assert.AreEqual(IonType.Unknown, Type(sequence, 2, ppm10, Mz(IonType.Y, 7, 1, sequence, NeutralLoss.H3PO4Mass))[0].IonType,
                @"an unmodified peptide loses no H3PO4");
            // Ethylphosphate has the mass of a phosphorylation and a dimethyl: inside a peptide it is neither.
            var ethylPhosphate = new[] { new Modification { Position = 3, MassDelta = 107.997631 } };
            Assert.IsNull(FragmentLadder.PhosphoLossSites(sequence, ethylPhosphate));

            // At unit resolution y8^2-H3PO4 is in reach of y7^2, 0.46 Th above it (a proline less the
            // loss). Each peak takes its own ion, the loss not y7^2 although it is the more intense.
            const string prolineSequence = @"AGDLPSVEFTNR";
            var prolineSite = new[] { new Modification { Position = 5, MassDelta = PHOSPHO } };
            var prolineMasses = PeptideFragmentMass.ModMassesByPosition(prolineSite);
            double y8LossDoubly = PeptideFragmentMass.CalculateFragmentMz(IonType.Y, 8, 2, prolineSequence, prolineMasses, NeutralLoss.H3PO4Mass).Value;
            double y7Doubly = PeptideFragmentMass.CalculateFragmentMz(IonType.Y, 7, 2, prolineSequence, prolineMasses, null).Value;
            var th05 = FragmentToleranceConfig.UnitResolution(0.5);
            Assert.IsTrue(th05.WithinTolerance(y7Doubly, y8LossDoubly));
            fragments = Fragments((y8LossDoubly, 1f), (y7Doubly, 0.5f));
            FragmentTyping.TypeFragments(prolineSequence, prolineSite, 2, fragments, th05, null);
            BlibLibraryInputTest.AssertAnnotation(fragments[0].Annotation, IonType.Y, 8, 2, NeutralLossCode.H3PO4);
            AssertIon(fragments[1].Annotation, IonType.Y, 7, 2);
        }

        /// <summary>
        /// A phosphopeptide library with H3PO4 loss ions loads as the same entries from a DIA-NN
        /// .tsv and from its .blib export, with every loss typed and agreeing with what the .tsv
        /// stated, and its generated decoys get loss ions of their own. Left Unknown, a loss peak
        /// was copied into the decoy at the target's m/z, so a phosphopeptide's decoy was scored on
        /// real fragments of its target. A decoy ion the permutation left without the site loses
        /// H2O, the composition an H3PO4 loss leaves, rather than an H3PO4 it does not carry. One
        /// peptide is acetylated too, which its .blib writes as one mass with the phosphorylation.
        /// </summary>
        [TestMethod]
        public void TestPhosphoLossesLoadAndDecoysDoNotKeepThem()
        {
            var tolerance = FragmentToleranceConfig.Hram(10);
            var peptides = new[] { (@"AGDLPSVEFTNR", 5, false), (@"LVTESDFGPAIK", 2, false), (@"HQSPEDLWNAVR", 2, false), (@"SGDLPVEFANR", 0, true) };
            var invariant = CultureInfo.InvariantCulture;
            var lines = new List<string>
            {
                @"ModifiedPeptide	StrippedPeptide	PrecursorMz	PrecursorCharge	Tr_recalibrated	ProteinID	FragmentMz	RelativeIntensity	FragmentType	FragmentNumber	FragmentCharge	FragmentLossType"
            };
            int lossCount = 0;
            foreach (var (sequence, site, acetylated) in peptides)
            {
                var mods = new List<Modification> { new Modification { Position = site, MassDelta = PHOSPHO } };
                if (acetylated)
                    mods.Add(new Modification { Position = 0, MassDelta = UniMod.Find(1).Mass });
                double[] ladder = FragmentLadder.Build(sequence, mods, 2, true);
                int width = FragmentLadder.TypesPerPosition(ladder.Length, sequence.Length);
                Assert.AreEqual(FragmentLadder.TYPES_PER_POSITION_WITH_LOSS, width);
                string modified = (acetylated ? @"(UniMod:1)" : string.Empty) + sequence.Insert(site + 1, @"(UniMod:21)");
                for (int slot = 0; slot < ladder.Length; slot++)
                {
                    // Singly charged ions of three residues and up, each with its loss.
                    int ordinal = FragmentLadder.OrdinalOf(slot, sequence.Length, width);
                    if (double.IsNaN(ladder[slot]) || FragmentLadder.ChargeOf(slot) != 1 || ordinal < 3)
                        continue;
                    bool loss = FragmentLadder.IsNeutralLoss(slot, width);
                    if (loss)
                        lossCount++;
                    lines.Add(string.Join("\t", @"_" + modified + @"_", sequence, @"700.5", @"2", @"10.5", @"P1",
                        ladder[slot].ToString(@"R", invariant), (1.0 / (1 + slot)).ToString(@"R", invariant),
                        FragmentLadder.IonTypeOf(slot, width) == IonType.B ? @"b" : @"y", ordinal.ToString(invariant), @"1",
                        loss ? @"H3PO4" : @"noloss"));
                }
            }
            Assert.IsTrue(lossCount >= 3 * peptides.Length);

            string blib = Path.GetTempFileName();
            try
            {
                var loader = new DiannTsvLoader(2, tolerance);
                List<LibraryEntry> fromTsv;
                using (var reader = new StringReader(string.Join("\n", lines)))
                {
                    fromTsv = loader.ParseReader(reader);
                }
                Assert.AreEqual(peptides.Length, fromTsv.Count);
                Assert.AreEqual(lines.Count - 1, loader.TypeCheck.Agree);
                Assert.AreEqual(0, loader.TypeCheck.Outside);
                LibraryBlibWriter.Write(blib, fromTsv, @"phospho.tsv");
                var fromBlib = new BlibLoader(tolerance).Load(blib);
                foreach (var (library, method) in new[]
                         {
                             (fromTsv, DecoyMethod.Swap), (fromTsv, DecoyMethod.Reverse),
                             (fromBlib, DecoyMethod.Swap), (fromBlib, DecoyMethod.Reverse),
                         })
                {
                    int withoutSite = 0;
                    Assert.AreEqual(lossCount, library.Sum(e => e.Fragments.Count(f => f.Annotation.NeutralLoss == NeutralLossCode.H3PO4)));
                    foreach (var target in library)
                    {
                        var decoy = new DecoyGenerator(Enzyme.Trypsin, method).Generate(target);
                        Assert.AreEqual(target.Fragments.Count, decoy.Fragments.Count);
                        int site = decoy.Modifications.Single(m => m.MassDelta > PHOSPHO - 0.001).Position;
                        foreach (var loss in target.Fragments.Where(f => f.Annotation.HasNeutralLoss).Select(f => f.Annotation))
                        {
                            var decoyLoss = decoy.Fragments.Single(f => f.Annotation.HasNeutralLoss &&
                                f.Annotation.IonType == loss.IonType && f.Annotation.Ordinal == loss.Ordinal);
                            bool spansSite = loss.IonType == IonType.B ? site < loss.Ordinal : site >= decoy.Sequence.Length - loss.Ordinal;
                            if (!spansSite)
                                withoutSite++;
                            Assert.AreEqual(spansSite ? NeutralLossCode.H3PO4 : NeutralLossCode.H2O, decoyLoss.Annotation.NeutralLoss);
                            double expected = PeptideFragmentMass.CalculateFragmentMz(loss.IonType, loss.Ordinal, 1,
                                decoy.Sequence, PeptideFragmentMass.ModMassesByPosition(decoy.Modifications),
                                spansSite ? NeutralLoss.H3PO4Mass : NeutralLoss.H2OMass).Value;
                            Assert.AreEqual(expected, decoyLoss.Mz, 1e-9);
                        }
                        var targetLosses = target.Fragments.Where(f => f.Annotation.HasNeutralLoss).ToArray();
                        int kept = targetLosses.Count(loss => decoy.Fragments.Any(f => f.Mz == loss.Mz));
                        Assert.IsTrue(kept < targetLosses.Length, target.ModifiedSequence + @": the decoy has every loss ion of its target");
                    }
                    // A swap of two residues can leave every ion its site; a reversal cannot.
                    if (method == DecoyMethod.Reverse)
                        Assert.IsTrue(withoutSite > 0, @"no decoy ion was left without the site");
                }
                CollectionAssert.AreEqual(fromTsv.SelectMany(e => e.Fragments).Select(f => (f.Mz, f.RelativeIntensity, f.Annotation)).ToArray(),
                    fromBlib.SelectMany(e => e.Fragments).Select(f => (f.Mz, f.RelativeIntensity, f.Annotation)).ToArray());
            }
            finally
            {
                BlibLibraryInputTest.TryDeleteFile(blib);
            }
        }

        /// <summary>
        /// Two ions at one m/z - b6 and b12^2 of a peptide whose first twelve residues repeat its
        /// first six - go to the lower charge: the peak is typed b6, never left untyped. Each ion
        /// types one peak, the most intense first, so a second peak at that m/z takes b12^2, and a
        /// third, with both ions claimed, stays Unknown.
        /// </summary>
        private static void AssertTiesAndOnePeakPerIon()
        {
            var ppm10 = FragmentToleranceConfig.Hram(10);
            double b6 = Mz(IonType.B, 6, 1, REPEAT, null);
            Assert.AreEqual(b6, Mz(IonType.B, 12, 2, REPEAT, null), 1e-9);
            AssertIon(Type(REPEAT, 2, ppm10, b6)[0], IonType.B, 6, 1);

            var stats = new FragmentTypingStats();
            var fragments = Fragments((b6, 0.1f), (b6, 1.0f), (b6, 0.05f));
            FragmentTyping.TypeFragments(REPEAT, null, 2, fragments, ppm10, stats);
            AssertIon(fragments[1].Annotation, IonType.B, 6, 1);
            AssertIon(fragments[0].Annotation, IonType.B, 12, 2);
            Assert.AreEqual(IonType.Unknown, fragments[2].Annotation.IonType, @"both ions already claimed");
            Assert.AreEqual(2, stats.Typed);
            Assert.AreEqual(1, stats.Untyped);
        }

        /// <summary>
        /// Only ions equally near within floating-point rounding tie: b5^2 and y2 of GIRSHNETPEK
        /// are distinct compositions 0.7 mTh apart, so a peak at either takes that ion, and the
        /// charge preference does not turn a peak at b5^2 into the singly charged y2.
        /// </summary>
        private static void AssertNearerIonWinsOverLowerCharge()
        {
            const string sequence = @"GIRSHNETPEK";
            var ppm10 = FragmentToleranceConfig.Hram(10);
            double b5Doubly = Mz(IonType.B, 5, 2, sequence, null);
            double y2 = Mz(IonType.Y, 2, 1, sequence, null);
            Assert.IsTrue(ppm10.WithinTolerance(y2, b5Doubly), @"both ions reach both peaks");
            var types = Type(sequence, 2, ppm10, b5Doubly, y2);
            AssertIon(types[0], IonType.B, 5, 2);
            AssertIon(types[1], IonType.Y, 2, 1);
        }

        /// <summary>
        /// An N-terminal acetyl and an oxidized first methionine both sit at position 0, and every
        /// ion spanning it carries both: b3 is typed at their summed mass, and not at either alone.
        /// </summary>
        private static void AssertStackedModificationsType()
        {
            const string sequence = @"MPEPTIDEK";
            var mods = new[]
            {
                new Modification { Position = 0, MassDelta = 42.010565 },
                new Modification { Position = 0, MassDelta = 15.994915 },
            };
            var modMasses = PeptideFragmentMass.ModMassesByPosition(mods);
            double b3 = PeptideFragmentMass.CalculateFragmentMz(IonType.B, 3, 1, sequence, modMasses, null).Value;
            var fragments = Fragments((b3, 1f), (b3 - 42.010565, 0.5f));
            FragmentTyping.TypeFragments(sequence, mods, 2, fragments, FragmentToleranceConfig.Hram(10), null);
            AssertIon(fragments[0].Annotation, IonType.B, 3, 1);
            Assert.AreEqual(IonType.Unknown, fragments[1].Annotation.IonType, @"one modification light is no ion");
        }

        private static void AssertNonFinitePeakIsUntyped()
        {
            foreach (double mz in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
                Assert.AreEqual(IonType.Unknown, Type(SEQUENCE, 2, FragmentToleranceConfig.UnitResolution(0.5), mz)[0].IonType);
        }

        /// <summary>
        /// A DIA-NN TSV keeps its columns as the typing the search uses, and what they state is
        /// compared with Osprey's typing: a y ion stated at a b ion's m/z differs, a stated
        /// neutral loss is outside the model. The check reports one line - a warning when a peak
        /// differs, else information - with the examples under <c>--verbose</c>; a reader given no
        /// tolerance checks nothing.
        /// </summary>
        [TestMethod]
        public void TestStatedTypesAreComparedWithTyping()
        {
            double b3 = Mz(IonType.B, 3, 1, SEQUENCE, null);
            double y3 = Mz(IonType.Y, 3, 1, SEQUENCE, null);
            double y4 = Mz(IonType.Y, 4, 1, SEQUENCE, null);
            double y5Water = Mz(IonType.Y, 5, 1, SEQUENCE, NeutralLoss.H2OMass);
            string tsv = @"ModifiedPeptide	StrippedPeptide	PrecursorMz	PrecursorCharge	Tr_recalibrated	ProteinID	FragmentMz	RelativeIntensity	FragmentType	FragmentNumber	FragmentCharge	FragmentLossType" + "\n" +
                         Line(y3, @"y", 3, @"noloss") +
                         Line(y4, @"y", 4, @"noloss") +
                         Line(b3, @"y", 6, @"noloss") +        // a y6 at b3's m/z: differs
                         Line(y5Water, @"y", 5, @"H2O");       // a loss: outside the model

            var loader = new DiannTsvLoader(2, FragmentToleranceConfig.Hram(10));
            List<LibraryEntry> entries;
            using (var reader = new StringReader(tsv))
            {
                entries = loader.ParseReader(reader);
            }
            // The typing is the type, as it is for a .blib: the stated y6 at b3's m/z becomes the
            // b3, and the loss, which the typing cannot produce, is Unknown as it would be read
            // from a .blib. The fragments are in m/z order, as a .blib holds them, whatever the
            // rows' order.
            var loaded = entries.Single().Fragments;
            CollectionAssert.AreEqual(loaded.Select(f => f.Mz).OrderBy(mz => mz).ToArray(), loaded.Select(f => f.Mz).ToArray());
            BlibLibraryInputTest.AssertAnnotation(loaded.Single(f => f.Mz == b3).Annotation, IonType.B, 3, 1, NeutralLossCode.None);
            Assert.AreEqual(IonType.Unknown, loaded.Single(f => f.Mz == y5Water).Annotation.IonType);
            var check = loader.TypeCheck;
            Assert.AreEqual(2, check.Agree);
            Assert.AreEqual(1, check.Differ);
            Assert.AreEqual(1, check.Outside);
            string example = string.Format(
                OspreyIOResources.FragmentTypeCheck_AddPeak__0___charge__1___peak_m_z__2_F4___the_library_says__3___Osprey_computes__4_,
                SEQUENCE, 2, b3, @"y6", @"b3");
            CollectionAssert.AreEqual(new[] { example }, check.Examples.ToArray());

            var info = new List<string>();
            var warnings = new List<string>();
            check.Report(@"library.tsv", false, info.Add, warnings.Add);
            CollectionAssert.AreEqual(new[] { check.Summary(@"library.tsv") }, warnings);
            Assert.AreEqual(0, info.Count, @"no examples without " + OspreyArgNames.Text(OspreyArgNames.VERBOSE));
            warnings.Clear();
            check.Report(@"library.tsv", true, info.Add, warnings.Add);
            CollectionAssert.AreEqual(new[] { example }, info);

            // A library whose statements all agree reports a line of information, not a warning.
            var agreeing = new DiannTsvLoader(2, FragmentToleranceConfig.Hram(10));
            using (var reader = new StringReader(tsv.Substring(0, tsv.IndexOf(Line(b3, @"y", 6, @"noloss"), StringComparison.Ordinal))))
            {
                agreeing.ParseReader(reader);
            }
            info.Clear();
            warnings.Clear();
            agreeing.TypeCheck.Report(@"library.tsv", true, info.Add, warnings.Add);
            Assert.AreEqual(0, warnings.Count);
            CollectionAssert.AreEqual(new[] { agreeing.TypeCheck.Summary(@"library.tsv") }, info);

            // A stated ion Osprey agrees is possible but would not choose itself - b12^2 of a
            // repeat, where Osprey prefers the b6 at the same m/z - is the library's choice, not
            // a disagreement: counted apart, kept as an example (it is what a .blib of the library
            // types otherwise), and no warning. The fragment takes the b6, as the .blib would.
            double b6 = Mz(IonType.B, 6, 1, REPEAT, null);
            string isobaricTsv = tsv.Substring(0, tsv.IndexOf('\n') + 1) +
                                 Line(Mz(IonType.Y, 3, 1, REPEAT, null), @"y", 3, @"noloss").Replace(@"PEPTIDEK", REPEAT) +
                                 Line(b6, @"b", 12, @"noloss", 2).Replace(@"PEPTIDEK", REPEAT);
            var isobaric = new DiannTsvLoader(2, FragmentToleranceConfig.Hram(10));
            List<LibraryEntry> isobaricEntries;
            using (var reader = new StringReader(isobaricTsv))
            {
                isobaricEntries = isobaric.ParseReader(reader);
            }
            BlibLibraryInputTest.AssertAnnotation(isobaricEntries.Single().Fragments.Single(f => f.Mz == b6).Annotation, IonType.B, 6, 1, NeutralLossCode.None);
            Assert.AreEqual(1, isobaric.TypeCheck.Agree);
            Assert.AreEqual(1, isobaric.TypeCheck.LibraryChoice);
            Assert.AreEqual(0, isobaric.TypeCheck.Differ);
            CollectionAssert.AreEqual(new[]
            {
                string.Format(OspreyIOResources.FragmentTypeCheck_AddPeak__0___charge__1___peak_m_z__2_F4___the_library_says__3___Osprey_computes__4_,
                    REPEAT, 2, b6, @"b12^2", @"b6"),
            }, isobaric.TypeCheck.Examples.ToArray());
            warnings.Clear();
            isobaric.TypeCheck.Report(@"library.tsv", true, info.Add, warnings.Add);
            Assert.AreEqual(0, warnings.Count);

            // Without a tolerance nothing is compared.
            var noTolerance = new DiannTsvLoader(2);
            using (var reader = new StringReader(tsv))
            {
                noTolerance.ParseReader(reader);
            }
            Assert.IsFalse(noTolerance.TypeCheck.AnyStated);
        }

        /// <summary>
        /// A library's peaks are one peak per m/z, scaled to the base peak, whichever file they
        /// come from (<see cref="FragmentPeaks"/>): two rows at one m/z are one peak with the
        /// summed intensity, which the typing then types once; rows at different m/z, however
        /// close, stay separate.
        /// </summary>
        [TestMethod]
        public void TestOnePeakPerMz()
        {
            // Nothing to merge, base peak 1: unchanged.
            var separate = Fragments((100.0, 0.5f), (100.0 + 1e-9, 0.25f), (300.0, 1f));
            CollectionAssert.AreEqual(separate.Select(f => f.Mz).ToArray(),
                FragmentPeaks.MergeEqualMz(separate).Select(f => f.Mz).ToArray());
            CollectionAssert.AreEqual(separate.Select(f => f.RelativeIntensity).ToArray(),
                FragmentPeaks.MergeEqualMz(separate).Select(f => f.RelativeIntensity).ToArray());

            // Two at one m/z: one peak, summed, the spectrum rescaled to its new base peak. The
            // merged peak keeps the first annotation.
            var stacked = Fragments((100.0, 0.5f), (200.0, 0.2f), (200.0, 1f), (300.0, 0.4f));
            stacked[1].Annotation = new FragmentAnnotation { IonType = IonType.B, Ordinal = 2, Charge = 1 };
            var merged = FragmentPeaks.MergeEqualMz(stacked);
            CollectionAssert.AreEqual(new[] { 100.0, 200.0, 300.0 }, merged.Select(f => f.Mz).ToArray());
            CollectionAssert.AreEqual(new[] { 0.5f / 1.2f, 1f, 0.4f / 1.2f }, merged.Select(f => f.RelativeIntensity).ToArray());
            AssertIon(merged[1].Annotation, IonType.B, 2, 1);
            Assert.AreEqual(0.2f, stacked[1].RelativeIntensity, @"the input is not modified");

            // The .tsv route: b6 and b12^2 of the repeat as two rows at one m/z (each 1.0) are one
            // peak at 1.0, typed b6, and the y3 row is scaled to 0.5 beside it.
            double b6 = Mz(IonType.B, 6, 1, REPEAT, null);
            double y3 = Mz(IonType.Y, 3, 1, REPEAT, null);
            string tsv = @"ModifiedPeptide	StrippedPeptide	PrecursorMz	PrecursorCharge	Tr_recalibrated	ProteinID	FragmentMz	RelativeIntensity	FragmentType	FragmentNumber	FragmentCharge	FragmentLossType" + "\n" +
                         Line(y3, @"y", 3, @"noloss").Replace(@"PEPTIDEK", REPEAT) +
                         Line(b6, @"b", 6, @"noloss").Replace(@"PEPTIDEK", REPEAT) +
                         Line(b6, @"b", 12, @"noloss", 2).Replace(@"PEPTIDEK", REPEAT);
            var loader = new DiannTsvLoader(2, FragmentToleranceConfig.Hram(10));
            List<LibraryEntry> entries;
            using (var reader = new StringReader(tsv))
            {
                entries = loader.ParseReader(reader);
            }
            var loaded = entries.Single().Fragments;
            Assert.AreEqual(2, loaded.Count);
            Assert.AreEqual(0.5f, loaded.Single(f => f.Mz == y3).RelativeIntensity);
            Assert.AreEqual(1f, loaded.Single(f => f.Mz == b6).RelativeIntensity);
            AssertIon(loaded.Single(f => f.Mz == b6).Annotation, IonType.B, 6, 1);
            Assert.AreEqual(2, loader.TypeCheck.Agree, @"one statement per peak");

            // The .blib route: the same rule on the decoded peaks, in m/z order, and a peak no
            // ion names carries the annotation the .tsv route leaves on one.
            var fromBlib = BlibLoader.ToFragments(new BlibPeaks(new[] { 200.0, 100.0, 200.0 }, new[] { 1f, 2f, 3f }));
            CollectionAssert.AreEqual(new[] { 100.0, 200.0 }, fromBlib.Select(f => f.Mz).ToArray());
            CollectionAssert.AreEqual(new[] { 0.5f, 1f }, fromBlib.Select(f => f.RelativeIntensity).ToArray());
            Assert.AreEqual(new FragmentAnnotation { IonType = IonType.Unknown }, fromBlib[0].Annotation);
        }

        private static string Line(double mz, string type, int number, string loss, int fragmentCharge = 1)
        {
            var invariant = CultureInfo.InvariantCulture;
            return string.Join("\t", @"_PEPTIDEK_", SEQUENCE, @"466.7", @"2", @"10.5", @"P1", mz.ToString(invariant),
                @"1.0", type, number.ToString(invariant), fragmentCharge.ToString(invariant), loss) + "\n";
        }

        /// <summary>The type each of <paramref name="peaks"/> takes as the only peak of its spectrum.</summary>
        private static FragmentAnnotation[] Type(string sequence, int precursorCharge, FragmentToleranceConfig tolerance,
            params double[] peaks)
        {
            return peaks.Select(mz =>
            {
                var fragments = Fragments((mz, 1f));
                FragmentTyping.TypeFragments(sequence, null, precursorCharge, fragments, tolerance, null);
                return fragments[0].Annotation;
            }).ToArray();
        }

        private static LibraryFragment[] Fragments(params (double Mz, float Intensity)[] peaks)
        {
            return peaks.Select(peak => new LibraryFragment
            {
                Mz = peak.Mz,
                RelativeIntensity = peak.Intensity,
                Annotation = new FragmentAnnotation { IonType = IonType.Unknown, Charge = 1 }
            }).ToArray();
        }

        private static double Mz(IonType ionType, int ordinal, byte charge, string sequence, double? loss)
        {
            double? mz = PeptideFragmentMass.CalculateFragmentMz(ionType, ordinal, charge, sequence,
                new Dictionary<int, double>(), loss);
            Assert.IsNotNull(mz);
            return mz.Value;
        }

        private static void AssertIon(FragmentAnnotation annotation, IonType ionType, int ordinal, int charge)
        {
            BlibLibraryInputTest.AssertAnnotation(annotation, ionType, (byte)ordinal, (byte)charge, NeutralLossCode.None);
        }
    }
}

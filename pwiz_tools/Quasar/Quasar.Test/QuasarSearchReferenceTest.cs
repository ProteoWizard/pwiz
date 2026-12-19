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
using System.Globalization;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Search;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Quasar Search's small building blocks against the values Rust Sage (sage-core, maccoss/sage
    /// f55630c) gives for the same inputs: number text as Rust's Display writes it (what keeps
    /// peptide strings and Sage-format output identical), tolerance windows, residue masses and
    /// compositions, modification specificity parsing and order, and the precursor helpers of a
    /// processed spectrum. The expected values were printed by a small Rust program built against
    /// sage-core (see TestData/QuasarSearch/README.md); the API that has no Rust counterpart
    /// (equality, hashing, debug text, the m/z tolerance) is checked for its own contract.
    /// </summary>
    [TestClass]
    public class QuasarSearchReferenceTest
    {
        [TestMethod]
        public void TestRustNumberFormat()
        {
            // f32: Rust's {} and {:+}.
            AssertFloat(0.0f, @"0", @"+0");
            AssertFloat(-0.0f, @"-0", @"-0");
            AssertFloat(1.0f, @"1", @"+1");
            AssertFloat(-1.0f, @"-1", @"-1");
            AssertFloat(0.1f, @"0.1", @"+0.1");
            AssertFloat(0.3f, @"0.3", @"+0.3");
            AssertFloat(1.0f / 3.0f, @"0.33333334", @"+0.33333334");
            AssertFloat(2.0f / 3.0f, @"0.6666667", @"+0.6666667");
            AssertFloat(15.9949f, @"15.9949", @"+15.9949");
            AssertFloat(-17.026549f, @"-17.026548", @"-17.026548");
            AssertFloat(57.021464f, @"57.021465", @"+57.021465");
            AssertFloat(42.010565f, @"42.010567", @"+42.010567");
            AssertFloat(229.1629f, @"229.1629", @"+229.1629");
            AssertFloat(0.984016f, @"0.984016", @"+0.984016");
            AssertFloat(100.0f, @"100", @"+100");
            AssertFloat(1234567.0f, @"1234567", @"+1234567");
            AssertFloat(9999999.0f, @"9999999", @"+9999999");
            AssertFloat(1e7f, @"10000000", @"+10000000");
            AssertFloat(1.5e7f, @"15000000", @"+15000000");
            AssertFloat(16777216.0f, @"16777216", @"+16777216");
            AssertFloat(16777217.0f, @"16777216", @"+16777216");
            AssertFloat(123456789.0f, @"123456790", @"+123456790");
            AssertFloat(1e20f, @"100000000000000000000", @"+100000000000000000000");
            AssertFloat(float.MaxValue, @"340282350000000000000000000000000000000", @"+340282350000000000000000000000000000000");
            AssertFloat(-float.MaxValue, @"-340282350000000000000000000000000000000", @"-340282350000000000000000000000000000000");
            AssertFloat(1e-3f, @"0.001", @"+0.001");
            AssertFloat(1e-4f, @"0.0001", @"+0.0001");
            AssertFloat(1.5e-4f, @"0.00015", @"+0.00015");
            AssertFloat(1e-5f, @"0.00001", @"+0.00001");
            AssertFloat(1.5e-7f, @"0.00000015", @"+0.00000015");
            AssertFloat(-2.5e-6f, @"-0.0000025", @"-0.0000025");
            AssertFloat(1e-10f, @"0.0000000001", @"+0.0000000001");
            // f32::MIN_POSITIVE, the smallest subnormal and f32::EPSILON.
            AssertFloat(BitConverter.UInt32BitsToSingle(0x00800000), Zeros(37) + @"11754944", @"+" + Zeros(37) + @"11754944");
            AssertFloat(float.Epsilon, Zeros(44) + @"1", @"+" + Zeros(44) + @"1");
            AssertFloat(BitConverter.UInt32BitsToSingle(0x34000000), @"0.00000011920929", @"+0.00000011920929");
            AssertFloat(98.06004f, @"98.06004", @"+98.06004");
            AssertFloat(1932.1074f, @"1932.1074", @"+1932.1074");
            AssertFloat(0.000123f, @"0.000123", @"+0.000123");
            AssertFloat(12345.678f, @"12345.678", @"+12345.678");
            // Rust writes no sign for NaN, even with {:+}.
            AssertFloat(float.NaN, @"NaN", @"NaN");
            AssertFloat(float.PositiveInfinity, @"inf", @"+inf");
            AssertFloat(float.NegativeInfinity, @"-inf", @"-inf");

            // f64: Rust's {}.
            AssertDouble(0.0, @"0");
            AssertDouble(-0.0, @"-0");
            AssertDouble(1.0, @"1");
            AssertDouble(-1.0, @"-1");
            AssertDouble(0.1, @"0.1");
            AssertDouble(0.1 + 0.2, @"0.30000000000000004");
            AssertDouble(1.0 / 3.0, @"0.3333333333333333");
            AssertDouble(38.530890849918734, @"38.530890849918734");
            AssertDouble(-12.759617773957203, @"-12.759617773957203");
            AssertDouble(255.0, @"255");
            AssertDouble(1e15, @"1000000000000000");
            AssertDouble(1e16, @"10000000000000000");
            AssertDouble(123456789012345680000.0, @"123456789012345680000");
            AssertDouble(9007199254740993.0, @"9007199254740992");
            AssertDouble(1e-4, @"0.0001");
            AssertDouble(1e-5, @"0.00001");
            AssertDouble(1.5e-7, @"0.00000015");
            AssertDouble(-2.5e-12, @"-0.0000000000025");
            AssertDouble(1e300, @"1" + new string('0', 300));
            AssertDouble(double.MaxValue, @"17976931348623157" + new string('0', 292));
            AssertDouble(BitConverter.UInt64BitsToDouble(0x0010000000000000), Zeros(307) + @"22250738585072014");
            AssertDouble(double.Epsilon, Zeros(323) + @"5");
            AssertDouble(BitConverter.UInt64BitsToDouble(0x3cb0000000000000), @"0.0000000000000002220446049250313");
            AssertDouble(double.NaN, @"NaN");
            AssertDouble(double.PositiveInfinity, @"inf");
            AssertDouble(double.NegativeInfinity, @"-inf");
            // .NET writes these as 1.2345678901234568E+15: the point lands inside the digits.
            AssertDouble(1234567890123456.7, @"1234567890123456.8");
            AssertDouble(-4503599627370495.5, @"-4503599627370495.5");
        }

        [TestMethod]
        public void TestToleranceWindows()
        {
            // Rust's bounds, contains (at both bounds, one ulp outside each and at the center) and x 3.
            AssertWindow(Tolerance.Ppm(-10.0f, 20.0f), 1000.0f, 999.99f, 1000.02f, true, 999.97f, 1000.06f);
            AssertWindow(Tolerance.Ppm(-10.0f, 10.0f), 487.0f, 486.99512f, 487.00488f, true, 486.98538f, 487.01462f);
            AssertWindow(Tolerance.Ppm(-20.0f, 20.0f), 1932.1074f, 1932.0687f, 1932.1461f, true, 1931.9915f, 1932.2234f);
            AssertWindow(Tolerance.Ppm(5.0f, 15.0f), 800.4f, 800.40405f, 800.41205f, false, 800.41205f, 800.43604f);
            AssertWindow(Tolerance.Ppm(-15.0f, -5.0f), 800.4f, 800.388f, 800.396f, false, 800.364f, 800.388f);
            AssertWindow(Tolerance.Ppm(10.0f, -10.0f), 800.4f, 800.408f, 800.392f, false, 800.424f, 800.37604f);
            AssertWindow(Tolerance.Da(-0.5f, 0.5f), 500.25f, 499.75f, 500.75f, true, 498.75f, 501.75f);
            AssertWindow(Tolerance.Da(-1.6f, 1.6f), 1932.1074f, 1930.5074f, 1933.7074f, true, 1927.3074f, 1936.9075f);
            AssertWindow(Tolerance.Da(0.2f, 0.6f), 1000.0f, 1000.2f, 1000.6f, false, 1000.6f, 1001.8f);
            AssertWindow(Tolerance.Da(-0.6f, -0.2f), 1000.0f, 999.4f, 999.8f, false, 998.2f, 999.4f);
            AssertWindow(Tolerance.Da(-0.02f, 0.05f), 98.06004f, 98.04005f, 98.11005f, true, 98.000046f, 98.210045f);
            AssertWindow(Tolerance.Pct(-1.0f, 1.0f), 1000.0f, 990.0f, 1010.0f, true, 970.0f, 1030.0f);
            AssertWindow(Tolerance.Pct(-0.5f, 2.5f), 750.3f, 746.54846f, 769.0575f, true, 739.0455f, 806.5725f);
            AssertWindow(Tolerance.Pct(-3.0f, -1.0f), 750.3f, 727.791f, 742.797f, false, 682.773f, 727.791f);
            Assert.AreEqual((0.6f, 1.8000001f), Scaled(Tolerance.Da(0.2f, 0.6f) * 3.0f));
            Assert.AreEqual((-1.8000001f, -0.6f), Scaled(Tolerance.Da(-0.6f, -0.2f) * 3.0f));

            Assert.AreEqual(0.01f, Tolerance.PpmToDeltaMass(1000.0f, 10.0f));
            Assert.AreEqual(0.0040045f, Tolerance.PpmToDeltaMass(800.9f, 5.0f));
            Assert.AreEqual(-0.03864215f, Tolerance.PpmToDeltaMass(1932.1074f, -20.0f));
            Assert.AreEqual(0.0f, Tolerance.PpmToDeltaMass(487.0f, 0.0f));

            // Not in Sage: an m/z tolerance is a window in Th around the value it is given, as Da is.
            Assert.AreEqual(Tolerance.Da(-0.5f, 0.75f).Bounds(500.25f), Tolerance.Mz(-0.5f, 0.75f).Bounds(500.25f));
            Assert.IsTrue(Tolerance.Mz(-0.5f, 0.75f).Contains(500.0f, 500.75f));
            Assert.IsFalse(Tolerance.Mz(-0.5f, 0.75f).Contains(500.0f, 499.4f));
            Assert.AreEqual(Tolerance.Mz(-1.0f, 1.5f), Tolerance.Mz(-0.5f, 0.75f) * 2.0f);

            // Equality, hashing and debug text.
            Assert.AreEqual(Tolerance.Ppm(-10.0f, 10.0f), Tolerance.Ppm(-10.0f, 10.0f));
            Assert.AreEqual(Tolerance.Ppm(-10.0f, 10.0f).GetHashCode(), Tolerance.Ppm(-10.0f, 10.0f).GetHashCode());
            Assert.IsTrue(Tolerance.Ppm(-10.0f, 10.0f).Equals((object)Tolerance.Ppm(-10.0f, 10.0f)));
            Assert.IsFalse(Tolerance.Ppm(-10.0f, 10.0f).Equals((object)Tolerance.Da(-10.0f, 10.0f)));
            Assert.AreNotEqual(Tolerance.Ppm(-10.0f, 10.0f), Tolerance.Ppm(-10.0f, 20.0f));
            Assert.AreEqual(@"ppm(-10, 20)", Tolerance.Ppm(-10.0f, 20.0f).ToString());
            Assert.AreEqual(@"pct(-0.5, 2.5)", Tolerance.Pct(-0.5f, 2.5f).ToString());
            Assert.AreEqual(@"da(-1.6, 1.6)", Tolerance.Da(-1.6f, 1.6f).ToString());
            Assert.AreEqual(@"mz(-0.5, 0.5)", Tolerance.Mz(-0.5f, 0.5f).ToString());
        }

        [TestMethod]
        public void TestResidueMassesAndCompositions()
        {
            // Rust's monoisotopic() and composition() for every byte: residues and their carbon and sulfur atoms.
            var expected = new Dictionary<char, (float Mass, int Carbon, int Sulfur)>
            {
                { 'A', (71.03711f, 3, 0) }, { 'C', (103.00919f, 3, 1) }, { 'D', (115.02694f, 4, 0) },
                { 'E', (129.04259f, 5, 0) }, { 'F', (147.0684f, 9, 0) }, { 'G', (57.02146f, 2, 0) },
                { 'H', (137.05891f, 6, 0) }, { 'I', (113.08406f, 6, 0) }, { 'K', (128.09496f, 6, 0) },
                { 'L', (113.08406f, 6, 0) }, { 'M', (131.0405f, 5, 1) }, { 'N', (114.04293f, 4, 0) },
                { 'O', (237.14774f, 12, 0) }, { 'P', (97.05276f, 5, 0) }, { 'Q', (128.05858f, 5, 0) },
                { 'R', (156.1011f, 6, 0) }, { 'S', (87.03203f, 3, 0) }, { 'T', (101.04768f, 4, 0) },
                { 'U', (150.95363f, 3, 0) }, { 'V', (99.06841f, 5, 0) }, { 'W', (186.07932f, 11, 0) },
                { 'Y', (163.06332f, 9, 0) }
            };
            for (int b = 0; b <= byte.MaxValue; b++)
            {
                char aa = (char)b;
                string where = b.ToString(CultureInfo.InvariantCulture);
                var (mass, carbon, sulfur) = expected.TryGetValue(aa, out var value) ? value : (0.0f, 0, 0);
                Assert.AreEqual(mass, Mass.Monoisotopic((byte)b), where);
                var composition = Mass.CompositionOf((byte)b);
                Assert.AreEqual((carbon, sulfur), (composition.Carbon, composition.Sulfur), where);
                // Sage's VALID_AA: the residues with a mass.
                Assert.AreEqual(expected.ContainsKey(aa), Mass.IsValidResidue(aa), where);
            }

            Assert.AreEqual(@"ACDEFGHIKLMNPQRSTVWYUO", Mass.VALID_AA);
            // Sage truncates a char to a byte before looking it up (U+0141 would pass as 'A'); Quasar Search
            // rejects anything outside ASCII.
            Assert.IsFalse(Mass.IsValidResidue('\u0141'));
            // Rust's Sum of the compositions of MCPEPTIDEKWUO.
            var sum = @"MCPEPTIDEKWUO".Aggregate(new Composition(0, 0), (total, aa) => total + Mass.CompositionOf((byte)aa));
            Assert.AreEqual((74, 2), (sum.Carbon, sum.Sulfur));

            Assert.AreEqual(18.010565f, Mass.H2O);
            Assert.AreEqual(1.0072764f, Mass.PROTON);
            Assert.AreEqual(1.00335f, Mass.NEUTRON);
            Assert.AreEqual(17.026548f, Mass.NH3);
        }

        [TestMethod]
        public void TestModificationSpecificities()
        {
            // Accepted by Rust's FromStr, with its Display.
            foreach (var text in new[] { @"^", @"$", @"[", @"]", @"^Q", @"$K", @"[M", @"]K", @"M", @"C", @"U", @"O" })
                Assert.AreEqual(text, ModificationSpecificity.Parse(text).ToString());
            Assert.AreEqual(ModificationSpecificity.PeptideN(), ModificationSpecificity.Parse(@"^"));
            Assert.AreEqual(ModificationSpecificity.PeptideC('K'), ModificationSpecificity.Parse(@"$K"));
            Assert.AreEqual(ModificationSpecificity.ProteinN('M'), ModificationSpecificity.Parse(@"[M"));
            Assert.AreEqual(ModificationSpecificity.ProteinC(), ModificationSpecificity.Parse(@"]"));
            Assert.AreEqual(new ModificationSpecificity(SpecificityKind.residue, (byte)'M'), ModificationSpecificity.Parse(@"M"));

            // Rejected, with Rust's error variant.
            AssertSpecificityRejected(@"", InvalidModificationKind.empty);
            foreach (var (text, residue) in new[]
                     {
                         (@"B", 'B'), (@"X", 'X'), (@"Z", 'Z'), (@"J", 'J'), (@"m", 'm'), (@"^B", 'B'), (@"[m", 'm'),
                         (@"1", '1'), (@" ", ' '), (@"^ ", ' '), (@"]]", ']'), (@"^$", '$'), ("\u00e9", '\u00e9'),
                         ("^\u00e9", '\u00e9')
                     })
            {
                AssertSpecificityRejected(text, InvalidModificationKind.invalid_residue, residue);
            }

            foreach (var text in new[] { @"MM", @"^QQ", @"Cx" })
                AssertSpecificityRejected(text, InvalidModificationKind.too_long);

            // Rust's derived order: peptide N, peptide C, protein N, protein C, residues; no residue first.
            var sorted = new[] { @"M", @"]", @"^Q", @"C", @"[", @"$", @"^", @"]K", @"[M", @"$K", @"A" }
                .Select(ModificationSpecificity.Parse).OrderBy(s => s).Select(s => s.ToString());
            Assert.AreEqual(@"^ ^Q $ $K [ [M ] ]K A C M", string.Join(@" ", sorted));

            var m = ModificationSpecificity.Parse(@"M");
            Assert.IsTrue(m == ModificationSpecificity.OnResidue('M'));
            Assert.IsFalse(m != ModificationSpecificity.OnResidue('M'));
            Assert.IsTrue(m != ModificationSpecificity.PeptideN('M'));
            Assert.IsTrue(m.Equals((object)ModificationSpecificity.OnResidue('M')));
            Assert.AreEqual(ModificationSpecificity.OnResidue('M').GetHashCode(), m.GetHashCode());
            Assert.AreNotEqual(ModificationSpecificity.PeptideN('M').GetHashCode(), m.GetHashCode());
            Assert.IsTrue(m.HasResidue);
            Assert.IsFalse(ModificationSpecificity.PeptideN().HasResidue);
        }

        [TestMethod]
        public void TestModificationRegistry()
        {
            ModNames();
            ModIds();
            Registry();
            ModEntries();
            Sites();
            Resolved();
        }

        [TestMethod]
        public void TestSpectrumTopPeaks()
        {
            // Rust's SpectrumProcessor on MS2 peaks with tied intensities (7 at 200, 300 and 500) and a
            // 13C peak above 700: without deisotoping ties keep the higher mass, with it the lower one.
            AssertTopPeaks(false, 0, new float[0], new float[0]);
            AssertTopPeaks(false, 1, new[] { 498.99274f }, new[] { 7.0f });
            AssertTopPeaks(false, 2, new[] { 298.99274f, 498.99274f }, new[] { 7.0f, 7.0f });
            AssertTopPeaks(false, 3, new[] { 198.99272f, 298.99274f, 498.99274f }, new[] { 7.0f, 7.0f, 7.0f });
            AssertTopPeaks(false, 4, new[] { 198.99272f, 298.99274f, 498.99274f, 698.99274f }, new[] { 7.0f, 7.0f, 7.0f, 6.0f });
            AssertTopPeaks(false, 100,
                new[] { 98.99272f, 198.99272f, 298.99274f, 398.99274f, 498.99274f, 598.99274f, 698.99274f, 699.9961f },
                new[] { 5.0f, 7.0f, 7.0f, 3.0f, 7.0f, 1.0f, 6.0f, 2.0f });
            AssertTopPeaks(true, 0, new float[0], new float[0]);
            AssertTopPeaks(true, 1, new[] { 698.99274f }, new[] { 8.0f });
            AssertTopPeaks(true, 2, new[] { 198.99272f, 698.99274f }, new[] { 7.0f, 8.0f });
            AssertTopPeaks(true, 3, new[] { 198.99272f, 298.99274f, 698.99274f }, new[] { 7.0f, 7.0f, 8.0f });
            AssertTopPeaks(true, 4, new[] { 198.99272f, 298.99274f, 498.99274f, 698.99274f }, new[] { 7.0f, 7.0f, 7.0f, 8.0f });
            AssertTopPeaks(true, 100, new[] { 98.99272f, 198.99272f, 298.99274f, 398.99274f, 498.99274f, 598.99274f, 698.99274f },
                new[] { 5.0f, 7.0f, 7.0f, 3.0f, 7.0f, 1.0f, 8.0f });

            // Sage panics on profile MS2 data; Quasar Search throws with the scan id.
            var profile = TopPeaksSpectrum();
            profile.Representation = Representation.profile;
            var error = Assert.ThrowsException<InvalidOperationException>(() => new SpectrumProcessor(10, false, 0.0f).Process(profile));
            Assert.AreEqual(string.Format(QuasarSearchResources.Spectrum_Profile, profile.Id), error.Message);
        }

        [TestMethod]
        public void TestSpectrumPrecursorHelpers()
        {
            // Rust's extract_ms1_precursor and in_isolation_window for these probes.
            var probes = new[] { 650.0f, 649.8276f, 649.82764f, 651.3276f, 652.8276f, 652.82764f, 652.9f, 999.29f, 999.995f, 1000.7f, 1000.71f };
            var none = new ProcessedSpectrum();
            Assert.IsNull(none.ExtractMs1Precursor());
            Assert.IsTrue(probes.All(p => none.InIsolationWindow(p) == null));
            Assert.AreEqual(0, none.Count);

            var charged = WithPrecursor(new Precursor { Mz = 800.4f, Charge = 2 });
            Assert.AreEqual((1598.7855f, 2), charged.ExtractMs1Precursor());
            Assert.IsTrue(probes.All(p => charged.InIsolationWindow(p) == null));

            var windowed = WithPrecursor(new Precursor { Mz = 652.3349f, IsolationWindow = Tolerance.Da(-1.5f, 1.5f) });
            Assert.IsNull(windowed.ExtractMs1Precursor());
            CollectionAssert.AreEqual(new bool?[] { true, false, true, true, true, true, false, false, false, false, false },
                probes.Select(windowed.InIsolationWindow).ToArray());

            var both = WithPrecursor(new Precursor { Mz = 1001.002f, Charge = 3, IsolationWindow = Tolerance.Da(-0.7f, 0.7f) });
            Assert.AreEqual((2999.9844f, 3), both.ExtractMs1Precursor());
            CollectionAssert.AreEqual(new bool?[] { false, false, false, false, false, false, false, false, true, false, false },
                probes.Select(both.InIsolationWindow).ToArray());

            // Deisotoped peaks: equality over every field, hashing consistent with it, a readable text.
            var peak = new Deisotoped(800.0f, 2.0f, 1, null);
            Assert.AreEqual(new Deisotoped(800.0f, 2.0f, 1, null), peak);
            Assert.AreEqual(new Deisotoped(800.0f, 2.0f, 1, null).GetHashCode(), peak.GetHashCode());
            Assert.IsTrue(peak.Equals((object)new Deisotoped(800.0f, 2.0f, 1, null)));
            Assert.AreNotEqual(new Deisotoped(800.0f, 2.0f, 1, 3), peak);
            Assert.AreNotEqual(new Deisotoped(800.0f, 2.0f, 2, null), peak);
            Assert.AreNotEqual(new Deisotoped(800.0f, 3.0f, 1, null), peak);
            Assert.AreNotEqual(new Deisotoped(801.0f, 2.0f, 1, null), peak);
            Assert.AreEqual(@"Deisotoped[800, 2, 1, ]", peak.ToString());
            Assert.AreEqual(@"Deisotoped[801, 3, 2, 7]", new Deisotoped(801.0f, 3.0f, 2, 7).ToString());
        }

        private static void ModNames()
        {
            Assert.IsTrue(ModName.TryParse(@"UNIMOD:35", out var name));
            Assert.AreEqual(@"UNIMOD:35", name.Value);
            Assert.AreEqual(@"UNIMOD:35", name.ToString());
            Assert.AreEqual(ModName.Parse(@"UNIMOD:35"), name);
            Assert.IsTrue(name.Equals((object)ModName.Parse(@"UNIMOD:35")));
            Assert.IsFalse(name.Equals(null));
            Assert.AreEqual(ModName.Parse(@"UNIMOD:35").GetHashCode(), name.GetHashCode());
            Assert.AreNotEqual(ModName.Parse(@"Oxidation"), name);
            foreach (var invalid in new[] { null, @"", @"Ox[", @"Ox]", @"[Ox]" })
            {
                Assert.IsFalse(ModName.TryParse(invalid, out var rejected));
                Assert.IsNull(rejected);
                var error = Assert.ThrowsException<SageConfigException>(() => ModName.Parse(invalid));
                Assert.AreEqual(string.Format(QuasarSearchResources.ModName_Invalid, invalid), error.Message);
            }
        }

        private static void ModIds()
        {
            Assert.IsTrue(ModId.NONE.IsNone);
            Assert.AreEqual(0, ModId.NONE.Value);
            Assert.AreEqual(@"None", ModId.NONE.ToString());
            var registry = new Modifications();
            var first = registry.Insert(15.9949f, null);
            var second = registry.Insert(57.021464f, null);
            Assert.AreEqual(1, first.Value);
            Assert.AreEqual(@"1", first.ToString());
            Assert.AreEqual(@"2", second.ToString());
            Assert.IsFalse(first.IsNone);
            Assert.IsTrue(first != second);
            Assert.IsFalse(first != registry.Insert(15.9949f, null));
            Assert.IsTrue(first == registry.Insert(15.9949f, null));
            Assert.IsTrue(first.Equals((object)registry.Insert(15.9949f, null)));
            Assert.AreEqual(1, first.GetHashCode());
            Assert.AreEqual(2, second.GetHashCode());
            // None sorts first, as Rust orders Option.
            CollectionAssert.AreEqual(new[] { ModId.NONE, first, second }, new[] { second, ModId.NONE, first }.OrderBy(id => id).ToArray());
        }

        private static void Registry()
        {
            var registry = new Modifications();
            var oxidation = registry.Insert(15.9949f, null);
            var named = registry.Insert(15.9949f, ModName.Parse(@"UNIMOD:35"));
            Assert.AreNotEqual(oxidation, named);
            Assert.AreEqual(named, registry.Insert(15.9949f, ModName.Parse(@"UNIMOD:35")));
            Assert.AreEqual(2, registry.Count);
            CollectionAssert.AreEqual(new[] { @"+15.9949", @"UNIMOD:35" }, registry.Entries.Select(e => e.ToString()).ToArray());
            Assert.AreEqual(15.9949f, registry.Mass(named));
            Assert.AreEqual(0.0f, registry.Mass(ModId.NONE));
            Assert.AreSame(registry.Entries[1], registry.Get(named));

            var same = new Modifications();
            same.Insert(15.9949f, null);
            same.Insert(15.9949f, ModName.Parse(@"UNIMOD:35"));
            Assert.IsTrue(registry.Equals((object)same));
            Assert.AreEqual(same.GetHashCode(), registry.GetHashCode());
            var reordered = new Modifications();
            reordered.Insert(15.9949f, ModName.Parse(@"UNIMOD:35"));
            reordered.Insert(15.9949f, null);
            Assert.IsFalse(registry.Equals(reordered));
            Assert.IsFalse(registry.Equals(null));
        }

        private static void ModEntries()
        {
            // A bare mass and the object form with the same mass are different configuration entries.
            Assert.AreNotEqual(ModEntry.FromMass(15.9949f), ModEntry.Detailed(15.9949f));
            Assert.AreEqual(ModEntry.Detailed(15.9949f, 1, ModName.Parse(@"Ox")), ModEntry.Detailed(15.9949f, 1, ModName.Parse(@"Ox")));
            Assert.AreNotEqual(ModEntry.Detailed(15.9949f, 1), ModEntry.Detailed(15.9949f, 2));
            Assert.AreNotEqual(ModEntry.Detailed(15.9949f, 1, ModName.Parse(@"Ox")), ModEntry.Detailed(15.9949f, 1));
            Assert.AreEqual(ModEntry.FromMass(15.9949f).GetHashCode(), ModEntry.Detailed(15.9949f, 3).GetHashCode());
            Assert.IsTrue(ModEntry.FromMass(15.9949f).Equals((object)ModEntry.FromMass(15.9949f)));
            Assert.IsFalse(ModEntry.FromMass(15.9949f).Equals(null));
            Assert.IsFalse(ModEntry.FromMass(15.9949f).IsDetailed);
            Assert.IsTrue(ModEntry.Detailed(15.9949f).IsDetailed);
        }

        private static void Sites()
        {
            Assert.AreEqual(Site.AtResidue(3), Site.AtResidue(3));
            Assert.IsTrue(Site.AtResidue(3).Equals((object)Site.AtResidue(3)));
            Assert.AreNotEqual(Site.AtResidue(3), Site.AtResidue(4));
            Assert.AreNotEqual(Site.NTERM, Site.CTERM);
            Assert.AreNotEqual(Site.NTERM, Site.AtResidue(0));
            Assert.AreEqual(Site.AtResidue(3).GetHashCode(), Site.AtResidue(3).GetHashCode());
            var hashes = new[] { Site.NTERM, Site.CTERM, Site.AtResidue(0), Site.AtResidue(1) }.Select(s => s.GetHashCode());
            Assert.AreEqual(4, hashes.Distinct().Count());
        }

        private static void Resolved()
        {
            var resolved = ResolvedModifications.Create(
                new Dictionary<ModificationSpecificity, ModEntry> { { ModificationSpecificity.OnResidue('C'), ModEntry.FromMass(57.021464f) } },
                new Dictionary<ModificationSpecificity, List<ModEntry>>
                {
                    { ModificationSpecificity.OnResidue('M'), new List<ModEntry> { ModEntry.Detailed(15.9949f, 1), ModEntry.FromMass(31.9898f) } },
                    { ModificationSpecificity.PeptideN('Q'), new List<ModEntry> { ModEntry.FromMass(-17.026549f) } },
                    { ModificationSpecificity.ProteinN(), new List<ModEntry> { ModEntry.Detailed(42.010565f, null, ModName.Parse(@"Acetyl")) } }
                });
            // Distinct sites with variable modifications: M, ^Q and [.
            Assert.AreEqual(3, resolved.VariableSpecificities());
            CollectionAssert.AreEqual(new[] { @"^Q", @"[", @"M", @"M" }, resolved.VariableMods.Select(v => v.Specificity.ToString()).ToArray());
            // Each entry is given back as configured: a bare mass unless it had a limit or a name.
            Assert.AreEqual(ModEntry.FromMass(57.021464f), resolved.Entry(resolved.StaticMods[0].Id, null));
            Assert.AreEqual(ModEntry.FromMass(-17.026549f), resolved.Entry(resolved.VariableMods[0].Id, resolved.VariableMods[0].MaxCount));
            Assert.AreEqual(ModEntry.Detailed(42.010565f, null, ModName.Parse(@"Acetyl")),
                resolved.Entry(resolved.VariableMods[1].Id, resolved.VariableMods[1].MaxCount));
            Assert.AreEqual(ModEntry.Detailed(15.9949f, 1), resolved.Entry(resolved.VariableMods[2].Id, resolved.VariableMods[2].MaxCount));
            Assert.AreEqual(ModEntry.FromMass(31.9898f), resolved.Entry(resolved.VariableMods[3].Id, resolved.VariableMods[3].MaxCount));
            Assert.AreEqual(0, ResolvedModifications.Create(new Dictionary<ModificationSpecificity, ModEntry>(),
                new Dictionary<ModificationSpecificity, List<ModEntry>>()).VariableSpecificities());
        }

        private static void AssertSpecificityRejected(string text, InvalidModificationKind kind, char residue = '\0')
        {
            Assert.IsFalse(ModificationSpecificity.TryParse(text, out _, out var error), text);
            Assert.AreEqual(kind, error.Kind, text);
            Assert.AreEqual(residue, error.Residue, text);
            string expected;
            switch (kind)
            {
                case InvalidModificationKind.empty:
                    expected = QuasarSearchResources.Modification_Empty;
                    break;
                case InvalidModificationKind.invalid_residue:
                    expected = string.Format(QuasarSearchResources.Modification_InvalidResidue, residue);
                    break;
                default:
                    expected = string.Format(QuasarSearchResources.Modification_TooLong, text);
                    break;
            }

            Assert.AreEqual(expected, error.Message, text);
            var thrown = Assert.ThrowsException<SageConfigException>(() => ModificationSpecificity.Parse(text), text);
            Assert.AreEqual(expected, thrown.Message, text);
        }

        private static void AssertFloat(float value, string display, string signed)
        {
            Assert.AreEqual(display, RustFormat.Float(value));
            Assert.AreEqual(signed, RustFormat.SignedFloat(value));
        }

        private static void AssertDouble(double value, string display)
        {
            Assert.AreEqual(display, RustFormat.Double(value));
        }

        /// <summary>"0." and <paramref name="count"/> zeros: the start of a small number written out.</summary>
        private static string Zeros(int count)
        {
            return @"0." + new string('0', count);
        }

        private static void AssertWindow(Tolerance tolerance, float center, float lo, float hi, bool containsCenter,
            float scaledLo, float scaledHi)
        {
            string where = tolerance + @" at " + RustFormat.Float(center);
            Assert.AreEqual((lo, hi), tolerance.Bounds(center), where);
            // Both bounds are inside unless the window is inverted; one ulp outside is not.
            bool ordered = lo <= hi;
            Assert.AreEqual(ordered, tolerance.Contains(center, lo), where);
            Assert.AreEqual(ordered, tolerance.Contains(center, hi), where);
            Assert.IsFalse(tolerance.Contains(center, MathF.BitDecrement(lo)), where);
            Assert.IsFalse(tolerance.Contains(center, MathF.BitIncrement(hi)), where);
            Assert.AreEqual(containsCenter, tolerance.Contains(center, center), where);
            Assert.AreEqual((scaledLo, scaledHi), (tolerance * 3.0f).Bounds(center), where);
        }

        private static (float Lo, float Hi) Scaled(Tolerance tolerance)
        {
            return (tolerance.Lo, tolerance.Hi);
        }

        private static void AssertTopPeaks(bool deisotope, int topN, float[] masses, float[] intensities)
        {
            string where = deisotope + @" " + topN.ToString(CultureInfo.InvariantCulture);
            var processed = new SpectrumProcessor(topN, deisotope, 0.0f).Process(TopPeaksSpectrum());
            CollectionAssert.AreEqual(masses, processed.Masses, where);
            CollectionAssert.AreEqual(intensities, processed.Intensities, where);
            CollectionAssert.AreEqual(Enumerable.Repeat((byte)1, masses.Length).ToArray(), processed.Charges, where);
            Assert.AreEqual(intensities.Sum(), processed.TotalIonCurrent, where);
        }

        private static RawSpectrum TopPeaksSpectrum()
        {
            return new RawSpectrum
            {
                MsLevel = 2,
                Id = @"top-peaks",
                Representation = Representation.centroid,
                Mz = new[] { 100.0f, 200.0f, 300.0f, 400.0f, 500.0f, 600.0f, 700.0f, 700.0f + Mass.NEUTRON },
                Intensity = new[] { 5.0f, 7.0f, 7.0f, 3.0f, 7.0f, 1.0f, 6.0f, 2.0f }
            };
        }

        private static ProcessedSpectrum WithPrecursor(Precursor precursor)
        {
            return new ProcessedSpectrum { Level = 2, Precursors = new List<Precursor> { precursor } };
        }
    }
}

/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage): the #[test] functions of crates/sage/src
 * (mass.rs, isotopes.rs, heap.rs, enzyme.rs, modification.rs, peptide.rs, ion_series.rs,
 * spectrum.rs, database.rs, scoring.rs) and crates/sage-cli/src/input.rs,
 * Copyright (c) 2022 Michael Lazear, MIT License (see Quasar.Search/THIRD-PARTY-NOTICES.txt).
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
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Search;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Sage's own Rust unit tests, ported to Quasar Search: one test method per Rust source file,
    /// one helper per Rust test (named after it), every assertion and expected value kept.
    /// Rust's quickcheck property tests run here on seeded random inputs.
    /// </summary>
    [TestClass]
    public class QuasarSearchPortTest
    {
        private const string SEQUENCE = @"MADEEKLPPGWEKRMSRSSGRVYYFNHITNASQWERPSGN";
        private const string SEQUENCE_W = @"MADEEKLPPGWEKRMSRSSGRVYYFNHITNASQWERPSGNW";

        [TestMethod]
        public void TestSageMass()
        {
            MassSmoke();
            Tolerances();
        }

        [TestMethod]
        public void TestSageIsotopes()
        {
            SmokeIsotopes();
        }

        [TestMethod]
        public void TestSageHeap()
        {
            HeapSmoke();
            HeapQuickcheck();
        }

        [TestMethod]
        public void TestSageEnzyme()
        {
            HashDigest();
            Trypsin();
            TrypsinMissedCleavage();
            TrypsinMissedCleavage2();
            TrypsinPro();
            AspN();
            ChymotrypsinPro();
            NonspecificDigest5();
            NonspecificDigest5To7();
            NoDigest();
            EnsureUnique();
            MiniSemiTrypsin();
            SemiTrypsinTrypsinMissedCleavage();
            QuickcheckSemiMissedCleavages();
            DeserializeEnzymeBuilder();
        }

        [TestMethod]
        public void TestSageModification()
        {
            ParseModifications();
            VarModEntryBareMass();
            VarModEntryDetailedWithLimit();
            DeserializeVarModEntries();
            RejectUnsupportedVarModShapesAndFields();
            DeserializeModMap();
            DeserializeNamedMods();
            RegistryDedupsAndLabels();
            RejectBadNames();
            RegistryCapacity();
        }

        [TestMethod]
        public void TestSagePeptide()
        {
            PeptideFull();
            VariableMods();
            VariableModsNoEffect();
            VariableModsNterm();
            VariableModsCterm();
            VariableModsMulti();
            PseudoForward();
            ApplyMods();
            PerModLimit();
            MaxCombinations();
            ModificationSites();
            PerModLimitExactlyMet();
            PerModLimitZero();
            MixedLimitedAndUnlimited();
            LimitsArePerModNotPerResidue();
            LimitsSupportMoreThan64ModEntries();
            MaxCombinationsOnlyUnmodified();
            MaxCombinationsPrefersFewerPtms();
            NamedModsDisplay();
        }

        [TestMethod]
        public void TestSageIonSeries()
        {
            AbcXyz();
            CIonMass();
            RadicalZConfig();
            IterateZRadicalIons();
            IterateBIons();
            IterateYIons();
            YIndex();
            IndexFiltering();
            DecoyIons();
            NtermMod();
            CtermMod();
            InternalMod();
        }

        [TestMethod]
        public void TestSageSpectrum()
        {
            Deisotope();
            SelectMostIntensePeakUsesParallelColumns();
            SelectMostIntensePeakAppliesOffset();
            ProcessMs1WithoutMobilityBuildsEmptyMobilityColumn();
            ProcessMs1WithMobilitySortsAllColumnsByMass();
            ProcessMs2WithoutDeisotopingDefaultsChargesToOne();
            ProcessMs2WithDeisotopingTracksReassignedCharge();
        }

        [TestMethod]
        public void TestSageDatabase()
        {
            BinarySearchSliceSmoke();
            BinarySearchSliceRun();
            StructuredVariableModConfigRoundTrips();
            Digestion();
            NamedModifications();
            InvalidModificationConfig();
        }

        [TestMethod]
        public void TestSageScoring()
        {
            LongestSeries();
            MaxFragmentCharge();
            ScoreOrderingIssue236();
        }

        #region mass.rs

        private static void MassSmoke()
        {
            foreach (char ch in Mass.VALID_AA)
                Assert.IsTrue(Mass.Monoisotopic((byte)ch) > 0.0f);
        }

        private static void Tolerances()
        {
            Assert.AreEqual((999.99f, 1000.02f), Tolerance.Ppm(-10.0f, 20.0f).Bounds(1000.0f));
            Assert.AreEqual((486.99513f, 487.00487f), Tolerance.Ppm(-10.0f, 10.0f).Bounds(487.0f));
            Assert.AreEqual((999.95f, 1000.05f), Tolerance.Ppm(-50.0f, 50.0f).Bounds(1000.0f));
        }

        #endregion

        #region isotopes.rs

        private static void SmokeIsotopes()
        {
            var iso = Isotopes.PeptideIsotopes(60, 5);
            var expected = new[] { 0.3972f, 0.2824f, 0.1869f, 0.0846f }.Select(v => v / 0.3972f).ToArray();
            for (int i = 0; i < iso.Length; i++)
                Assert.IsTrue(Math.Abs(iso[i] - expected[i]) <= 0.02f, @"{0} {1}", iso[i], expected[i]);
        }

        #endregion

        #region heap.rs

        private static void CheckHeapSelection(List<int> data, int k)
        {
            k = Math.Min(k, data.Count);
            var array = data.ToArray();
            var cloned = data.OrderByDescending(v => v).ToArray();
            Heap.BoundedMinHeapify(array.AsSpan(), k, Comparer<int>.Default);
            var topK = array.Take(k).ToArray();
            Assert.IsTrue(Heap.CheckHeap(topK, Comparer<int>.Default) || k == cloned.Length);
            CollectionAssert.AreEqual(cloned.Take(k).ToArray(), topK.OrderByDescending(v => v).ToArray());
        }

        private static void HeapSmoke()
        {
            CheckHeapSelection(Enumerable.Range(0, 500).ToList(), 50);
            CheckHeapSelection(Enumerable.Range(0, 500).Reverse().ToList(), 50);
        }

        private static void HeapQuickcheck()
        {
            var random = new Random(236);
            for (int trial = 0; trial < 500; trial++)
            {
                int length = random.Next(0, 200);
                var data = Enumerable.Range(0, length).Select(_ => random.Next(-50, 50)).ToList();
                CheckHeapSelection(data, random.Next(0, 250));
            }
        }

        #endregion

        #region enzyme.rs

        private static EnzymeParameters Params(Enzyme enzyme, int missedCleavages, int minLen, int maxLen)
        {
            return new EnzymeParameters(enzyme, missedCleavages, minLen, maxLen);
        }

        private static List<string> Sequences(EnzymeParameters enzyme, string sequence)
        {
            return enzyme.Digest(sequence, @"").Select(d => d.Sequence).ToList();
        }

        private static void HashDigest()
        {
            var same = new HashSet<Digest>
            {
                new Digest(@"MADEEK", @"", Position.n_term),
                new Digest(@"MADEEK", @"", Position.n_term)
            };
            Assert.AreEqual(1, same.Count);

            var different = new HashSet<Digest>
            {
                new Digest(@"MADEEK", @"", Position.n_term),
                new Digest(@"MADEEK")
            };
            Assert.AreEqual(2, different.Count);
        }

        private static void Trypsin()
        {
            var expected = new[]
            {
                (@"MADEEK", Position.n_term),
                (@"LPPGWEK", Position.@internal),
                (@"MSR", Position.@internal),
                (@"SSGR", Position.@internal),
                (@"VYYFNHITNASQWERPSGN", Position.c_term)
            };
            var tryp = Params(Enzyme.Create(@"KR", @"P", true, false), 0, 2, 50);
            CollectionAssert.AreEqual(expected, tryp.Digest(SEQUENCE, @"").Select(d => (d.Sequence, d.Position)).ToArray());
        }

        private static void TrypsinMissedCleavage()
        {
            var expected = new[]
            {
                @"MADEEK", @"LPPGWEK", @"R", @"MSR", @"SSGR", @"VYYFNHITNASQWERPSGN", @"MADEEKLPPGWEK",
                @"LPPGWEKR", @"RMSR", @"MSRSSGR", @"SSGRVYYFNHITNASQWERPSGN"
            };
            var tryp = Params(Enzyme.Create(@"KR", @"P", true, false), 1, 0, 50);
            CollectionAssert.AreEqual(expected, Sequences(tryp, SEQUENCE));
        }

        private static void TrypsinMissedCleavage2()
        {
            var expected = new[]
            {
                @"MADEEK", @"LPPGWEK", @"R", @"MSR", @"SSGR", @"VYYFNHITNASQWERPSGN", @"MADEEKLPPGWEK",
                @"LPPGWEKR", @"RMSR", @"MSRSSGR", @"SSGRVYYFNHITNASQWERPSGN", @"MADEEKLPPGWEKR", @"LPPGWEKRMSR",
                @"RMSRSSGR", @"MSRSSGRVYYFNHITNASQWERPSGN"
            };
            var tryp = Params(Enzyme.Create(@"KR", @"P", true, false), 2, 0, 50);
            CollectionAssert.AreEqual(expected, Sequences(tryp, SEQUENCE));
        }

        private static void TrypsinPro()
        {
            var expected = new[] { @"MADEEK", @"LPPGWEK", @"MSR", @"SSGR", @"VYYFNHITNASQWER", @"PSGN" };
            var tryp = Params(Enzyme.Create(@"KR", @"", true, false), 0, 2, 50);
            CollectionAssert.AreEqual(expected, Sequences(tryp, SEQUENCE));
        }

        private static void AspN()
        {
            var expected = new[] { @"MA", @"DEEKLPPGWEKRMSRSSGRVYYFNHITNASQWERPSGNW" };
            var aspN = Params(Enzyme.Create(@"D", @"", false, false), 0, 1, 50);
            CollectionAssert.AreEqual(expected, Sequences(aspN, SEQUENCE_W));
        }

        private static void ChymotrypsinPro()
        {
            var expected = new[] { @"MADEEKL", @"PPGW", @"EKRMSRSSGRVY", @"Y", @"F", @"NHITNASQW", @"ERPSGNW" };
            var chymo = Params(Enzyme.Create(@"FYWL", @"", true, false), 0, 1, 50);
            CollectionAssert.AreEqual(expected, Sequences(chymo, SEQUENCE_W));
        }

        private static IEnumerable<string> Windows(string sequence, int width)
        {
            for (int i = 0; i + width <= sequence.Length; i++)
                yield return sequence.Substring(i, width);
        }

        private static void NonspecificDigest5()
        {
            var nonspecific = Params(null, 0, 5, 5);
            CollectionAssert.AreEqual(Windows(SEQUENCE_W, 5).ToList(), Sequences(nonspecific, SEQUENCE_W));
        }

        private static void NonspecificDigest5To7()
        {
            var expected = Enumerable.Range(5, 3).SelectMany(w => Windows(SEQUENCE_W, w)).ToList();
            var nonspecific = Params(Enzyme.Create(@"", @"", true, false), 0, 5, 7);
            CollectionAssert.AreEqual(expected, Sequences(nonspecific, SEQUENCE_W));
        }

        private static void NoDigest()
        {
            var none = Params(Enzyme.Create(@"$", @"", true, false), 0, 0, int.MaxValue);
            CollectionAssert.AreEqual(new[] { SEQUENCE_W }, Sequences(none, SEQUENCE_W));
        }

        private static void EnsureUnique()
        {
            var tryp = Params(Enzyme.Create(@"KR", @"", true, false), 0, 2, int.MaxValue);
            CollectionAssert.AreEqual(new[] { @"VEGAQNQGK" }, Sequences(tryp, @"KVEGAQNQGKKVEGAQNQGK"));
        }

        private static void MiniSemiTrypsin()
        {
            var expected = new[] { @"MADEEK", @"ADEEK", @"MA", @"DEEK", @"MAD", @"EEK", @"MADE", @"EK", @"MADEE" };
            var tryp = Params(Enzyme.Create(@"KR", @"P", true, true), 0, 2, 50);
            CollectionAssert.AreEqual(expected, Sequences(tryp, @"MADEEK"));
        }

        /// <summary>The interior K and R of a peptide (all but its C-terminal residue).</summary>
        private static int InteriorCleavageResidues(string sequence)
        {
            return sequence.Take(sequence.Length - 1).Count(c => c == 'K' || c == 'R');
        }

        private static void SemiTrypsinTrypsinMissedCleavage()
        {
            const string sequence = @"MADEEKLPPGWEK";
            var expected = new[]
            {
                @"MADEEK", @"LPPGWEK", @"MADEEKLPPGWEK", @"ADEEK", @"DEEK", @"MAD", @"EEK", @"MADE", @"MADEE",
                @"PPGWEK", @"PGWEK", @"LPP", @"GWEK", @"LPPG", @"WEK", @"LPPGW", @"LPPGWE", @"ADEEKLPPGWEK",
                @"DEEKLPPGWEK", @"EEKLPPGWEK", @"EKLPPGWEK", @"KLPPGWEK", @"MADEEKL", @"MADEEKLP", @"MADEEKLPP",
                @"MADEEKLPPG", @"MADEEKLPPGW", @"MADEEKLPPGWE"
            };
            var tryp = Params(Enzyme.Create(@"KR", @"P", true, true), 1, 3, 50);
            var digests = tryp.Digest(sequence, @"");
            for (int i = 0; i < Math.Min(digests.Count, expected.Length); i++)
            {
                var digest = digests[i];
                Assert.AreEqual(expected[i], digest.Sequence);
                Assert.AreEqual(InteriorCleavageResidues(digest.Sequence), digest.MissedCleavages, digest.Sequence);
                if (digest.Sequence.StartsWith(@"MAD", StringComparison.Ordinal) && digest.Sequence != sequence)
                    Assert.AreEqual(Position.n_term, digest.Position);
            }
        }

        private static void QuickcheckSemiMissedCleavages()
        {
            var random = new Random(783);
            var tryp = Params(Enzyme.Create(@"KR", @"", true, true), 2, 3, 50);
            for (int trial = 0; trial < 200; trial++)
            {
                var residues = Enumerable.Range(0, random.Next(0, 100))
                    .Select(_ => Mass.VALID_AA[random.Next(Mass.VALID_AA.Length)]).ToArray();
                foreach (var digest in tryp.Digest(new string(residues), @""))
                {
                    Assert.AreEqual(InteriorCleavageResidues(digest.Sequence), digest.MissedCleavages, digest.Sequence);
                    Assert.IsTrue(digest.MissedCleavages <= 2);
                }
            }
        }

        /// <summary>From sage-cli's input.rs: a configured enzyme blocks nothing unless "restrict" says so.</summary>
        private static void DeserializeEnzymeBuilder()
        {
            var a = SageJson.ReadEnzymeBuilder(Json(@"{""cleave_at"": ""KR""}")).ToParameters();
            var b = SageJson.ReadEnzymeBuilder(Json(@"{""cleave_at"": ""KR"", ""restrict"": ""P""}")).ToParameters();
            var c = SageJson.ReadEnzymeBuilder(Json(@"{""cleave_at"": ""KR"", ""restrict"": """"}")).ToParameters();
            CollectionAssert.AreEqual(new bool[26], a.Enzyme.SkipSuffix);
            var expected = new bool[26];
            expected['P' - 'A'] = true;
            CollectionAssert.AreEqual(expected, b.Enzyme.SkipSuffix);
            CollectionAssert.AreEqual(new bool[26], c.Enzyme.SkipSuffix);
        }

        #endregion

        #region modification.rs

        private static void AssertParses(string text, ModificationSpecificity expected)
        {
            Assert.IsTrue(ModificationSpecificity.TryParse(text, out var specificity, out _), text);
            Assert.AreEqual(expected, specificity, text);
        }

        private static void AssertRejected(string text, InvalidModificationKind kind, char residue = '\0')
        {
            Assert.IsFalse(ModificationSpecificity.TryParse(text, out _, out var error), text);
            Assert.AreEqual(kind, error.Kind, text);
            if (kind == InvalidModificationKind.invalid_residue)
                Assert.AreEqual(residue, error.Residue, text);
            if (kind == InvalidModificationKind.too_long)
                Assert.AreEqual(text, error.Text, text);
        }

        private static void ParseModifications()
        {
            AssertParses(@"[", ModificationSpecificity.ProteinN());
            AssertParses(@"[M", ModificationSpecificity.ProteinN('M'));
            AssertParses(@"]M", ModificationSpecificity.ProteinC('M'));
            AssertParses(@"M", ModificationSpecificity.OnResidue('M'));
            AssertRejected(@"Z", InvalidModificationKind.invalid_residue, 'Z');
            AssertParses(@"^", ModificationSpecificity.PeptideN());
            AssertParses(@"$K", ModificationSpecificity.PeptideC('K'));
            AssertRejected(@"", InvalidModificationKind.empty);
            // Residues after a terminal prefix are validated too.
            AssertRejected(@"^Z", InvalidModificationKind.invalid_residue, 'Z');
            AssertRejected(@"MM", InvalidModificationKind.too_long);
            AssertRejected(@"^MM", InvalidModificationKind.too_long);
            AssertRejected("^\u00e9", InvalidModificationKind.invalid_residue, '\u00e9');
        }

        private static void VarModEntryBareMass()
        {
            var entry = ModEntry.FromMass(15.9949f);
            Assert.AreEqual(15.9949f, entry.Mass);
            Assert.IsNull(entry.MaxCount);
        }

        private static void VarModEntryDetailedWithLimit()
        {
            var entry = ModEntry.Detailed(15.9949f, 1);
            Assert.AreEqual(15.9949f, entry.Mass);
            Assert.AreEqual(1, entry.MaxCount);
        }

        private static void DeserializeVarModEntries()
        {
            var entries = SageJson.ReadModEntries(Json(@"[15.9949, {""mass"": 42.0106, ""max_count"": 1}, {""mass"": 14.0157}]"));
            Assert.AreEqual(3, entries.Count);
            Assert.IsTrue(Math.Abs(entries[0].Mass - 15.9949f) < 1e-4f);
            Assert.IsNull(entries[0].MaxCount);
            Assert.IsTrue(Math.Abs(entries[1].Mass - 42.0106f) < 1e-4f);
            Assert.AreEqual(1, entries[1].MaxCount);
            Assert.IsTrue(Math.Abs(entries[2].Mass - 14.0157f) < 1e-4f);
            Assert.IsNull(entries[2].MaxCount);

            var serialized = new JsonArray(entries.Select(SageJson.WriteModEntry).ToArray());
            Assert.IsInstanceOfType(serialized[0], typeof(JsonValue));
            Assert.IsInstanceOfType(serialized[1], typeof(JsonObject));
            Assert.AreEqual(1, (int)Child(Child(serialized, 1), @"max_count"));
            Assert.IsInstanceOfType(serialized[2], typeof(JsonObject));
            Assert.IsFalse(((JsonObject)serialized[2]).ContainsKey(@"max_count"));

            var roundTripped = SageJson.ReadModEntries(Json(serialized.ToJsonString()));
            CollectionAssert.AreEqual(entries, roundTripped);
        }

        private static void RejectUnsupportedVarModShapesAndFields()
        {
            Assert.ThrowsException<SageConfigException>(() => SageJson.ReadModEntries(Json(@"[[42.0106, 1]]")));
            Assert.ThrowsException<SageConfigException>(() =>
                SageJson.ReadModEntries(Json(@"[{""mass"": 42.0106, ""max_count"": 1, ""label"": ""Acetyl""}]")));
            Assert.ThrowsException<SageConfigException>(() =>
                SageJson.ReadModEntries(Json(@"[{""mass"": 42.0106, ""max_counts"": 1}]")));
        }

        private static void DeserializeModMap()
        {
            var mods = SageJson.ReadVariableMods(Json(@"{""M"": [15.9949, {""mass"": 15.9949, ""max_count"": 1}], ""^"": [42.0106]}"));
            Assert.AreEqual(2, mods[ModificationSpecificity.OnResidue('M')].Count);
            Assert.AreEqual(1, mods[ModificationSpecificity.OnResidue('M')][1].MaxCount);
            CollectionAssert.AreEqual(new[] { ModEntry.FromMass(42.0106f) }, mods[ModificationSpecificity.PeptideN()]);

            // Invalid keys are rejected while parsing the configuration, not skipped.
            foreach (var key in new[] { @"Z", @"^Z", @"MM", @"" })
            {
                var json = @"{""" + key + @""": [15.9949], ""M"": [15.9949]}";
                var error = Assert.ThrowsException<SageConfigException>(() => SageJson.ReadVariableMods(Json(json)));
                ModificationSpecificity.TryParse(key, out _, out var expected);
                Assert.AreEqual(expected.Message, error.Message);
            }
        }

        private static void DeserializeNamedMods()
        {
            var variable = SageJson.ReadModEntries(Json(@"[{""mass"": 15.9949, ""name"": ""UNIMOD:35"", ""max_count"": 2}, 15.9949]"));
            Assert.AreEqual(@"UNIMOD:35", variable[0].Name.Value);
            Assert.AreEqual(2, variable[0].MaxCount);
            Assert.IsNull(variable[1].Name);

            var fixedMods = Json(@"{""C"": 57.0215, ""^"": {""mass"": 229.1629, ""name"": ""TMT6plex""}}")
                .EnumerateObject().ToDictionary(p => p.Name, p => SageJson.ReadModEntry(p.Value));
            Assert.AreEqual(ModEntry.FromMass(57.0215f), fixedMods[@"C"]);
            Assert.AreEqual(@"TMT6plex", fixedMods[@"^"].Name.Value);
            Assert.IsTrue(Math.Abs(fixedMods[@"^"].Mass - 229.1629f) < 1e-4f);

            // Bare masses still serialize as numbers.
            Assert.IsInstanceOfType(SageJson.WriteModEntry(fixedMods[@"C"]), typeof(JsonValue));
            Assert.AreEqual(@"TMT6plex", (string)Child(SageJson.WriteModEntry(fixedMods[@"^"]), @"name"));
        }

        private static void RegistryDedupsAndLabels()
        {
            var mods = new Modifications();
            var name = ModName.Parse(@"UNIMOD:35");
            var ox = mods.Insert(15.9949f, name);
            var oxUnnamed = mods.Insert(15.9949f, null);
            var ph = mods.Insert(79.9663f, null);
            Assert.AreEqual(ox, mods.Insert(15.9949f, name));
            Assert.AreNotEqual(ox, oxUnnamed);
            Assert.AreEqual(3, mods.Count);

            Assert.AreEqual(@"UNIMOD:35", mods.Get(ox).ToString());
            Assert.AreEqual(@"+79.9663", mods.Get(ph).ToString());
            Assert.AreEqual(79.9663f, mods.Mass(ph));
            Assert.AreEqual(0.0f, mods.Mass(ModId.NONE));

            Assert.AreEqual(1, Unsafe.SizeOf<ModId>());
        }

        private static void RejectBadNames()
        {
            foreach (var name in new[] { @"", @"UNIMOD:35]", @"[x" })
            {
                Assert.IsFalse(ModName.TryParse(name, out _), name);
                var json = @"{""mass"": 1.0, ""name"": """ + name + @"""}";
                var error = Assert.ThrowsException<SageConfigException>(() => SageJson.ReadModEntry(Json(json)));
                Assert.AreEqual(string.Format(QuasarSearchResources.ModName_Invalid, name), error.Message);
            }
        }

        private static void RegistryCapacity()
        {
            var mods = new Modifications();
            for (int i = 0; i < byte.MaxValue; i++)
                mods.Insert(i, null);
            var error = Assert.ThrowsException<SageConfigException>(() => mods.Insert(1000.0f, null));
            Assert.AreEqual(string.Format(QuasarSearchResources.Modifications_TooMany, byte.MaxValue), error.Message);
            // Existing entries can still be looked up once the registry is full.
            mods.Insert(1.0f, null);
        }

        #endregion

        #region peptide.rs

        private static Peptide PeptideOf(string sequence)
        {
            return Peptide.FromDigest(new Digest(sequence));
        }

        /// <summary>Registers unnamed, mass-only modifications and applies them to <paramref name="peptide"/>.</summary>
        private static List<string> ApplyMasses(Peptide peptide,
            (ModificationSpecificity Specificity, float Mass, int? Limit)[] variableMods,
            (ModificationSpecificity Specificity, float Mass)[] staticMods, int combinations, int? maxCombinations)
        {
            var mods = new Modifications();
            var variable = variableMods.Select(v => new VariableMod(v.Specificity, mods.Insert(v.Mass, null), v.Limit)).ToList();
            var fixedMods = staticMods.Select(s => new StaticMod(s.Specificity, mods.Insert(s.Mass, null))).ToList();
            return peptide.Apply(variable, fixedMods, mods, combinations, maxCombinations)
                .Select(p => p.ToString(mods)).ToList();
        }

        private static List<string> VarModSequence(Peptide peptide,
            (ModificationSpecificity Specificity, float Mass)[] mods, int combinations)
        {
            var withLimits = mods.Select(m => (m.Specificity, m.Mass, (int?)null)).ToArray();
            return ApplyMasses(peptide, withLimits, Array.Empty<(ModificationSpecificity, float)>(), combinations, null);
        }

        private static ModificationSpecificity Residue(char residue)
        {
            return ModificationSpecificity.OnResidue(residue);
        }

        private static void PeptideFull()
        {
            var tryp = Params(Enzyme.Create(@"KR", @"P", true, false), 0, 0, 50);
            var peptides = tryp.Digest(@"MPEPTIDEKMSAGEKEND", @"").Select(Peptide.FromDigest).ToList();
            var none = new Modifications();
            Assert.AreEqual(3, peptides.Count);
            Assert.AreEqual(@"MPEPTIDEK", peptides[0].ToString(none));
            Assert.AreEqual(Position.n_term, peptides[0].Position);
            Assert.AreEqual(@"MSAGEK", peptides[1].ToString(none));
            Assert.AreEqual(Position.@internal, peptides[1].Position);
            Assert.AreEqual(@"END", peptides[2].ToString(none));
            Assert.AreEqual(Position.c_term, peptides[2].Position);

            var mods = new[]
            {
                (ModificationSpecificity.ProteinN(), 42.0f),
                (ModificationSpecificity.ProteinC(), 11.0f),
                (ModificationSpecificity.PeptideN(), 12.0f),
                (ModificationSpecificity.PeptideC(), 19.0f)
            };

            // No duplicates.
            CollectionAssert.AreEqual(new[]
            {
                @"MPEPTIDEK", @"[+42]-MPEPTIDEK", @"[+12]-MPEPTIDEK", @"MPEPTIDEK-[+19]", @"[+42]-MPEPTIDEK-[+19]",
                @"[+12]-MPEPTIDEK-[+19]"
            }, VarModSequence(peptides[0], mods, 2));
            CollectionAssert.AreEqual(new[] { @"MSAGEK", @"[+12]-MSAGEK", @"MSAGEK-[+19]", @"[+12]-MSAGEK-[+19]" },
                VarModSequence(peptides[1], mods, 2));
            CollectionAssert.AreEqual(new[]
            {
                @"END", @"END-[+11]", @"[+12]-END", @"END-[+19]", @"[+12]-END-[+11]", @"[+12]-END-[+19]"
            }, VarModSequence(peptides[2], mods, 2));
        }

        private static void VariableMods()
        {
            var expected = new[]
            {
                @"GCMGCMG", @"GCM[+16]GCMG", @"GCMGCM[+16]G", @"GC[+57]MGCMG", @"GCMGC[+57]MG", @"GCM[+16]GCM[+16]G",
                @"GC[+57]M[+16]GCMG", @"GCM[+16]GC[+57]MG", @"GC[+57]MGCM[+16]G", @"GCMGC[+57]M[+16]G",
                @"GC[+57]MGC[+57]MG"
            };
            var mods = new[] { (Residue('M'), 16.0f), (Residue('C'), 57.0f) };
            CollectionAssert.AreEqual(expected, VarModSequence(PeptideOf(@"GCMGCMG"), mods, 2));
        }

        private static void VariableModsNoEffect()
        {
            var mods = new[] { (Residue('M'), 16.0f), (Residue('C'), 57.0f) };
            CollectionAssert.AreEqual(new[] { @"AAAAAAAA" }, VarModSequence(PeptideOf(@"AAAAAAAA"), mods, 2));
        }

        private static void VariableModsNterm()
        {
            var expected = new[]
            {
                @"GCMGCMG", @"[+42]-GCMGCMG", @"GCM[+16]GCMG", @"GCMGCM[+16]G", @"[+42]-GCM[+16]GCMG",
                @"[+42]-GCMGCM[+16]G", @"GCM[+16]GCM[+16]G", @"[+42]-GCM[+16]GCM[+16]G"
            };
            var mods = new[] { (ModificationSpecificity.PeptideN(), 42.0f), (Residue('M'), 16.0f) };
            CollectionAssert.AreEqual(expected, VarModSequence(PeptideOf(@"GCMGCMG"), mods, 3));
        }

        private static void VariableModsCterm()
        {
            var expected = new[]
            {
                @"GCMGCMG", @"GCMGCMG-[+42]", @"GCM[+16]GCMG", @"GCMGCM[+16]G", @"GCM[+16]GCMG-[+42]",
                @"GCMGCM[+16]G-[+42]", @"GCM[+16]GCM[+16]G", @"GCM[+16]GCM[+16]G-[+42]"
            };
            var mods = new[] { (ModificationSpecificity.PeptideC(), 42.0f), (Residue('M'), 16.0f) };
            CollectionAssert.AreEqual(expected, VarModSequence(PeptideOf(@"GCMGCMG"), mods, 3));
        }

        private static void VariableModsMulti()
        {
            var expected = new[]
            {
                @"GGGSGGGS", @"GGGS[+79]GGGS", @"GGGSGGGS[+79]", @"GGGS[+541]GGGS", @"GGGSGGGS[+541]",
                @"GGGS[+79]GGGS[+79]", @"GGGS[+79]GGGS[+541]", @"GGGS[+541]GGGS[+79]", @"GGGS[+541]GGGS[+541]"
            };
            var mods = new[] { (Residue('S'), 79.0f), (Residue('S'), 541.0f) };
            CollectionAssert.AreEqual(expected, VarModSequence(PeptideOf(@"GGGSGGGS"), mods, 2));
        }

        /// <summary>The picked-peptide approach matches forward and reversed peptides.</summary>
        private static void PseudoForward()
        {
            var trypsin = Params(Enzyme.Create(@"KR", @"P", true, false), 0, 3, 30);
            var mods = new Modifications();
            foreach (var digest in trypsin.Digest(SEQUENCE, @""))
            {
                var fwd = Peptide.FromDigest(digest);
                var rev = Peptide.FromDigest(digest.Reverse());
                Assert.IsFalse(fwd.Decoy);
                Assert.IsTrue(rev.Decoy);
                Assert.IsTrue(fwd.Length < 4 || !fwd.Sequence.SequenceEqual(rev.Sequence),
                    @"{0} {1}", fwd.ToString(mods), rev.ToString(mods));
                Assert.AreEqual(fwd.ToString(mods), rev.Reverse().ToString(mods));
            }
        }

        private static void ApplyMods()
        {
            var expected = new[] { @"AAC[+57]AAC[+57]AA", @"AAC[+30]AAC[+57]AA", @"AAC[+57]AAC[+30]AA", @"AAC[+30]AAC[+30]AA" };
            var peptides = ApplyMasses(PeptideOf(@"AACAACAA"), new[] { (Residue('C'), 30.0f, (int?)null) },
                new[] { (Residue('C'), 57.0f) }, 2, null);
            CollectionAssert.AreEqual(expected, peptides);
        }

        private static void PerModLimit()
        {
            // GCMGCMG has two M residues; oxidation is limited to one per peptide.
            var peptides = ApplyMasses(PeptideOf(@"GCMGCMG"), new[] { (Residue('M'), 16.0f, (int?)1) },
                Array.Empty<(ModificationSpecificity, float)>(), 2, null);
            CollectionAssert.AreEqual(new[] { @"GCMGCMG", @"GCM[+16]GCMG", @"GCMGCM[+16]G" }, peptides);
        }

        private static void MaxCombinations()
        {
            // A cap of 4: the unmodified form and the first 3 single-modification forms.
            var peptides = ApplyMasses(PeptideOf(@"GCMGCMG"),
                new (ModificationSpecificity, float, int?)[] { (Residue('M'), 16.0f, null), (Residue('C'), 57.0f, null) },
                Array.Empty<(ModificationSpecificity, float)>(), 2, 4);
            Assert.AreEqual(4, peptides.Count);
            Assert.AreEqual(@"GCMGCMG", peptides[0]);
        }

        private static void ModificationSites()
        {
            var peptide = PeptideOf(@"AACAACAA");
            var registry = new Modifications();
            var ox = registry.Insert(16.0f, null);

            var sites = new List<ModSite>();
            peptide.PushResidues(sites, Residue('C'), ox, 0);
            AssertSites(new[] { (Site.AtResidue(2), ox, 0), (Site.AtResidue(5), ox, 0) }, sites);
            sites.Clear();

            peptide.PushResidues(sites, ModificationSpecificity.PeptideC(), ox, 0);
            AssertSites(new[] { (Site.CTERM, ox, 0) }, sites);
            sites.Clear();

            peptide.PushResidues(sites, ModificationSpecificity.PeptideN(), ox, 0);
            AssertSites(new[] { (Site.NTERM, ox, 0) }, sites);
            sites.Clear();

            var ids = new[] { 12.0f, 200.0f, 57.0f, 43.0f }.Select(mass => registry.Insert(mass, null)).ToArray();
            var specificities = new[] { @"^", @"$", @"C", @"A" };
            for (int idx = 0; idx < specificities.Length; idx++)
                peptide.PushResidues(sites, ModificationSpecificity.Parse(specificities[idx]), ids[idx], idx);
            var (n, c, cam, a) = (ids[0], ids[1], ids[2], ids[3]);
            AssertSites(new[]
            {
                (Site.NTERM, n, 0), (Site.CTERM, c, 1), (Site.AtResidue(2), cam, 2), (Site.AtResidue(5), cam, 2),
                (Site.AtResidue(0), a, 3), (Site.AtResidue(1), a, 3), (Site.AtResidue(3), a, 3),
                (Site.AtResidue(4), a, 3), (Site.AtResidue(6), a, 3), (Site.AtResidue(7), a, 3)
            }, sites);
        }

        private static void AssertSites((Site Site, ModId Id, int ModIndex)[] expected, List<ModSite> actual)
        {
            CollectionAssert.AreEqual(expected, actual.Select(s => (s.Site, s.Id, s.ModIndex)).ToArray());
        }

        private static void PerModLimitExactlyMet()
        {
            // A limit of 2 on a peptide with exactly 2 M residues allows every combination.
            var peptides = ApplyMasses(PeptideOf(@"GCMGCMG"), new[] { (Residue('M'), 16.0f, (int?)2) },
                Array.Empty<(ModificationSpecificity, float)>(), 2, null);
            CollectionAssert.AreEqual(new[] { @"GCMGCMG", @"GCM[+16]GCMG", @"GCMGCM[+16]G", @"GCM[+16]GCM[+16]G" }, peptides);
        }

        private static void PerModLimitZero()
        {
            // A limit of 0 suppresses the modification entirely.
            var peptides = ApplyMasses(PeptideOf(@"GCMGCMG"), new[] { (Residue('M'), 16.0f, (int?)0) },
                Array.Empty<(ModificationSpecificity, float)>(), 2, null);
            CollectionAssert.AreEqual(new[] { @"GCMGCMG" }, peptides);
        }

        private static void MixedLimitedAndUnlimited()
        {
            // M oxidation limited to 1, C carbamidomethylation unlimited; GCMGCMG has 2 M and 2 C.
            var peptides = ApplyMasses(PeptideOf(@"GCMGCMG"),
                new (ModificationSpecificity, float, int?)[] { (Residue('M'), 16.0f, 1), (Residue('C'), 57.0f, null) },
                Array.Empty<(ModificationSpecificity, float)>(), 2, null);
            foreach (var p in peptides)
                Assert.IsTrue(CountOccurrences(p, @"[+16]") <= 1, p);
            CollectionAssert.Contains(peptides, @"GC[+57]MGC[+57]MG");
            CollectionAssert.DoesNotContain(peptides, @"GCM[+16]GCM[+16]G");
        }

        private static int CountOccurrences(string text, string pattern)
        {
            int count = 0;
            for (int i = text.IndexOf(pattern, StringComparison.Ordinal); i >= 0; i = text.IndexOf(pattern, i + 1, StringComparison.Ordinal))
                count++;
            return count;
        }

        private static void LimitsArePerModNotPerResidue()
        {
            // Both modifications target M, but only oxidation is limited to one.
            var peptides = ApplyMasses(PeptideOf(@"GCMGCMG"),
                new (ModificationSpecificity, float, int?)[] { (Residue('M'), 16.0f, 1), (Residue('M'), 32.0f, null) },
                Array.Empty<(ModificationSpecificity, float)>(), 2, null);
            CollectionAssert.DoesNotContain(peptides, @"GCM[+16]GCM[+16]G");
            CollectionAssert.Contains(peptides, @"GCM[+32]GCM[+32]G");
        }

        private static void LimitsSupportMoreThan64ModEntries()
        {
            var variableMods = Enumerable.Range(1, 65).Select(mass => (Residue('M'), (float)mass, (int?)null)).ToArray();
            variableMods[64].Item3 = 0;
            var peptides = ApplyMasses(PeptideOf(@"GMG"), variableMods, Array.Empty<(ModificationSpecificity, float)>(), 1, null);
            // The unmodified form and the 64 allowed entries.
            Assert.AreEqual(65, peptides.Count);
            Assert.IsFalse(peptides.Any(p => p.Contains(@"[+65]")));
        }

        private static void MaxCombinationsOnlyUnmodified()
        {
            // A cap of 1 returns only the unmodified peptide.
            var peptides = ApplyMasses(PeptideOf(@"GCMGCMG"), new[] { (Residue('M'), 16.0f, (int?)null) },
                Array.Empty<(ModificationSpecificity, float)>(), 2, 1);
            CollectionAssert.AreEqual(new[] { @"GCMGCMG" }, peptides);
        }

        private static void MaxCombinationsPrefersFewerPtms()
        {
            // Oxidation on 2 sites gives 4 forms; a cap of 3 keeps the unmodified and both singles.
            var peptides = ApplyMasses(PeptideOf(@"GCMGCMG"), new[] { (Residue('M'), 16.0f, (int?)null) },
                Array.Empty<(ModificationSpecificity, float)>(), 2, 3);
            CollectionAssert.AreEqual(new[] { @"GCMGCMG", @"GCM[+16]GCMG", @"GCMGCM[+16]G" }, peptides);
            CollectionAssert.DoesNotContain(peptides, @"GCM[+16]GCM[+16]G");
        }

        private static void NamedModsDisplay()
        {
            var peptide = PeptideOf(@"PEMAT");
            var mods = new Modifications();
            var ox = mods.Insert(15.9949f, ModName.Parse(@"UNIMOD:35"));
            var acetyl = mods.Insert(42.0106f, null);
            var peptides = peptide.Apply(new[] { new VariableMod(Residue('M'), ox, null) },
                new[] { new StaticMod(ModificationSpecificity.PeptideN(), acetyl) }, mods, 1, null);
            CollectionAssert.AreEqual(new[] { @"[+42.0106]-PEMAT", @"[+42.0106]-PEM[UNIMOD:35]AT" },
                peptides.Select(p => p.ToString(mods)).ToArray());

            // Names do not change masses.
            Assert.IsTrue(Math.Abs(peptides[1].Monoisotopic - peptides[0].Monoisotopic - 15.9949f) < 1e-3f);
        }

        #endregion

        #region ion_series.rs

        /// <summary>Rust's ions! macro: each ion as m/z at <paramref name="charge"/>.</summary>
        private static float[] Ions(Peptide peptide, Kind kind, float charge, Modifications mods = null)
        {
            return IonSeries.All(peptide, kind, mods ?? new Modifications())
                .Select(ion => (ion.MonoisotopicMass + charge * Mass.PROTON) / charge).ToArray();
        }

        private static void CheckWithin(float[] observed, IList<float> expected)
        {
            Assert.AreEqual(expected.Count, observed.Length);
            for (int i = 0; i < observed.Length; i++)
                Assert.IsTrue(Math.Abs(expected[i] - observed[i]) < 0.005f, @"{0} vs {1}", expected[i], observed[i]);
        }

        /// <summary>A single static modification applied to <paramref name="peptide"/>.</summary>
        private static (Peptide Peptide, Modifications Mods) WithStaticMod(Peptide peptide, ModificationSpecificity target,
            float mass)
        {
            var mods = new Modifications();
            var id = mods.Insert(mass, null);
            var modified = peptide.Apply(Array.Empty<VariableMod>(), new[] { new StaticMod(target, id) }, mods, 1, null)[0];
            return (modified, mods);
        }

        private static readonly float[] B_IONS = { 98.06004f, 227.10263f, 324.1554f, 425.20306f, 538.2872f, 653.3141f };
        private static readonly float[] Y_IONS = { 703.31447f, 574.27188f, 477.21912f, 376.17144f, 263.08737f, 148.06043f };

        private static void AbcXyz()
        {
            var peptide = PeptideOf(@"PEPTIDE");
            CheckWithin(Ions(peptide, Kind.a, 1.0f), new[] { 70.065f, 199.108f, 296.160f, 397.208f, 510.292f, 625.32f });
            CheckWithin(Ions(peptide, Kind.b, 1.0f), new[] { 98.0600f, 227.1026f, 324.155f, 425.2030f, 538.287f, 653.314f });
            CheckWithin(Ions(peptide, Kind.c, 1.0f), new[] { 115.086f, 244.129f, 341.182f, 442.229f, 555.314f, 670.341f });
            CheckWithin(Ions(peptide, Kind.x, 1.0f), new[] { 729.294f, 600.251f, 503.198f, 402.151f, 289.066f, 174.039f });
            CheckWithin(Ions(peptide, Kind.y, 1.0f), new[] { 703.314f, 574.2719f, 477.219f, 376.171f, 263.0874f, 148.0604f });
            CheckWithin(Ions(peptide, Kind.z, 1.0f), new[] { 686.288f, 557.245f, 460.193f, 359.145f, 246.061f, 131.034f });
        }

        private static void CIonMass()
        {
            float observed = Ions(PeptideOf(@"PEPTIDE"), Kind.c, 1.0f)[0];
            // Detects the 0.00055 Da ammonia error.
            Assert.IsTrue(Math.Abs(observed - 115.08659f) < 0.00003f, observed.ToString(@"R"));
        }

        private static void RadicalZConfig()
        {
            const string json = @"[""c"",""z_radical"",""z""]";
            var kinds = Json(json).EnumerateArray().Select(SageJson.ReadKind).ToList();
            CollectionAssert.AreEqual(new[] { Kind.c, Kind.z_radical, Kind.z }, kinds);
            Assert.AreEqual(json, new JsonArray(kinds.Select(k => (JsonNode)k.ToString()).ToArray()).ToJsonString());
        }

        private static void IterateZRadicalIons()
        {
            var peptide = PeptideOf(@"PEPTIDE");
            CheckWithin(Ions(peptide, Kind.z_radical, 1.0f),
                new[] { 687.29575f, 558.25316f, 461.20040f, 360.15272f, 247.06865f, 132.04171f });
            CheckWithin(Ions(peptide, Kind.z_radical, 2.0f),
                new[] { 344.15152f, 279.63022f, 231.10384f, 180.58000f, 124.03797f, 66.52449f });
        }

        private static void IterateBIons()
        {
            CheckWithin(Ions(PeptideOf(@"PEPTIDE"), Kind.b, 1.0f), B_IONS);
        }

        private static void IterateYIons()
        {
            CheckWithin(Ions(PeptideOf(@"PEPTIDE"), Kind.y, 1.0f), Y_IONS);
        }

        private static void YIndex()
        {
            var peptide = PeptideOf(@"PEPTIDE");
            var expected = new[] { (6, 703.31447f), (5, 574.27188f), (4, 477.21912f), (3, 376.17144f), (2, 263.08737f), (1, 148.06043f) };
            var ions = IonSeries.All(peptide, Kind.y, new Modifications());
            Assert.AreEqual(expected.Length, ions.Count);
            for (int idx = 0; idx < ions.Count; idx++)
            {
                Assert.AreEqual(expected[idx].Item1, peptide.Length - 1 - idx);
                Assert.IsTrue(Math.Abs(ions[idx].MonoisotopicMass + Mass.PROTON - expected[idx].Item2) <= 0.01f);
            }
        }

        private static void IndexFiltering()
        {
            var peptide = PeptideOf(@"PEPTIDE");
            var mods = new Modifications();
            var ions = new List<Ion>();
            foreach (var kind in new[] { Kind.b, Kind.y })
            {
                var series = IonSeries.All(peptide, kind, mods);
                for (int ionIdx = 0; ionIdx < series.Count; ionIdx++)
                {
                    // b1, b2, y1, y2 are not stored for preliminary scoring.
                    bool keep = Ion.IsNTerminal(kind) ? ionIdx + 1 > 2 : peptide.Length - 1 - ionIdx > 2;
                    if (keep)
                        ions.Add(new Ion(kind, series[ionIdx].MonoisotopicMass + Mass.PROTON));
                }
            }

            var expected = new[]
            {
                new Ion(Kind.b, 324.155397f), new Ion(Kind.b, 425.203076f), new Ion(Kind.b, 538.287140f),
                new Ion(Kind.b, 653.314083f), new Ion(Kind.y, 703.314477f), new Ion(Kind.y, 574.271884f),
                new Ion(Kind.y, 477.219120f), new Ion(Kind.y, 376.171441f)
            };
            Assert.AreEqual(expected.Length, ions.Count);
            for (int i = 0; i < ions.Count; i++)
            {
                Assert.AreEqual(expected[i].Kind, ions[i].Kind);
                // As in Sage, a one-sided check.
                Assert.IsTrue(ions[i].MonoisotopicMass - expected[i].MonoisotopicMass <= 0.1f);
            }
        }

        private static void DecoyIons()
        {
            CheckWithin(Ions(PeptideOf(@"PEPTIDE"), Kind.y, 2.0f),
                new[] { 352.16087f, 287.6396f, 239.11319f, 188.58935f, 132.04732f, 74.53385f });
            CheckWithin(Ions(PeptideOf(@"EDITPEP"), Kind.y, 2.0f),
                new[] { 336.16596f, 278.6525f, 222.11046f, 171.58662f, 123.060237f, 58.53894f });
        }

        private static void NtermMod()
        {
            var (peptide, mods) = WithStaticMod(PeptideOf(@"PEPTIDE"), ModificationSpecificity.PeptideN(), 229.01f);
            // b ions carry the TMT tag, y ions do not.
            CheckWithin(Ions(peptide, Kind.b, 1.0f, mods), B_IONS.Select(x => x + 229.01f).ToArray());
            CheckWithin(Ions(peptide, Kind.y, 1.0f, mods), Y_IONS);
            CheckWithin(Ions(peptide, Kind.z_radical, 1.0f, mods), Y_IONS.Select(mz => mz - 16.018724f).ToArray());
        }

        private static void CtermMod()
        {
            var (peptide, mods) = WithStaticMod(PeptideOf(@"PEPTIDE"), ModificationSpecificity.PeptideC(), 229.01f);
            Assert.IsTrue(Math.Abs(peptide.Monoisotopic - 1028.37f) < 0.001f);
            // b ions are not tagged, y ions are.
            var taggedY = Y_IONS.Select(x => x + 229.01f).ToArray();
            CheckWithin(Ions(peptide, Kind.b, 1.0f, mods), B_IONS);
            CheckWithin(Ions(peptide, Kind.y, 1.0f, mods), taggedY);
            CheckWithin(Ions(peptide, Kind.z_radical, 1.0f, mods), taggedY.Select(mz => mz - 16.018724f).ToArray());
        }

        private static void InternalMod()
        {
            var (peptide, mods) = WithStaticMod(PeptideOf(@"PEPTIDE"), Residue('I'), 29.0f);
            var expectedB = new[] { B_IONS[0], B_IONS[1], B_IONS[2], B_IONS[3], B_IONS[4] + 29.0f, B_IONS[5] + 29.0f };
            var expectedY = new[] { Y_IONS[0] + 29.0f, Y_IONS[1] + 29.0f, Y_IONS[2] + 29.0f, Y_IONS[3] + 29.0f, Y_IONS[4], Y_IONS[5] };
            CheckWithin(Ions(peptide, Kind.b, 1.0f, mods), expectedB);
            CheckWithin(Ions(peptide, Kind.y, 1.0f, mods), expectedY);
            CheckWithin(Ions(peptide, Kind.z_radical, 1.0f, mods), expectedY.Select(mz => mz - 16.018724f).ToArray());
        }

        #endregion

        #region spectrum.rs

        private static void Deisotope()
        {
            var mz = new[]
            {
                800.9f, 800.9f + Mass.NEUTRON * 1.0f, 800.9f + Mass.NEUTRON * 2.0f, 803.4080f, 804.4108f, 805.4106f, 806.4116f,
                810.0f, 812.0f, 812.0f + Mass.NEUTRON / 2.0f
            };
            var intensity = new[] { 2.0f, 1.5f, 1.0f, 4.0f, 3.0f, 2.0f, 1.0f, 1.0f, 9.0f, 4.5f };
            var peaks = SpectrumProcessor.DeisotopePeaks(mz, intensity, 2, 5.0f, 800.91f);
            CollectionAssert.AreEqual(new[]
            {
                new Deisotoped(mz[0], 2.0f, null, null),
                new Deisotoped(mz[1], 2.5f, 1, null),
                new Deisotoped(mz[2], 1.0f, 1, 1),
                new Deisotoped(mz[3], 10.0f, 1, null),
                new Deisotoped(mz[4], 6.0f, 1, 3),
                new Deisotoped(mz[5], 3.0f, 1, 4),
                new Deisotoped(mz[6], 1.0f, 1, 5),
                new Deisotoped(mz[7], 1.0f, null, null),
                new Deisotoped(mz[8], 13.5f, 2, null),
                new Deisotoped(mz[9], 4.5f, 2, 8)
            }, peaks);

            SpectrumProcessor.PathCompression(peaks);
            CollectionAssert.AreEqual(new[]
            {
                new Deisotoped(mz[0], 2.0f, null, null),
                new Deisotoped(mz[1], 2.5f, 1, null),
                new Deisotoped(mz[2], 0.0f, 1, 1),
                new Deisotoped(mz[3], 10.0f, 1, null),
                new Deisotoped(mz[4], 0.0f, 1, 3),
                new Deisotoped(mz[5], 0.0f, 1, 3),
                new Deisotoped(mz[6], 0.0f, 1, 3),
                new Deisotoped(mz[7], 1.0f, null, null),
                new Deisotoped(mz[8], 13.5f, 2, null),
                new Deisotoped(mz[9], 0.0f, 2, 8)
            }, peaks);
        }

        private static void SelectMostIntensePeakUsesParallelColumns()
        {
            var masses = new[] { 99.0f, 100.0f, 100.01f, 100.02f, 101.0f };
            var intensities = new[] { 10.0f, 20.0f, 50.0f, 30.0f, 100.0f };
            int idx = SpectrumProcessor.SelectMostIntensePeak(masses, intensities, 100.01f, Tolerance.Da(-0.02f, 0.02f));
            Assert.AreEqual(2, idx);
            Assert.AreEqual(100.01f, masses[idx]);
            Assert.AreEqual(50.0f, intensities[idx]);
        }

        private static void SelectMostIntensePeakAppliesOffset()
        {
            float label = 126.127726f;
            var masses = new[] { label - Mass.PROTON - 0.01f, label - Mass.PROTON, label - Mass.PROTON + 0.01f };
            var intensities = new[] { 10.0f, 100.0f, 50.0f };
            int idx = SpectrumProcessor.SelectMostIntensePeak(masses, intensities, label, Tolerance.Da(-0.005f, 0.005f),
                -Mass.PROTON);
            Assert.AreEqual(1, idx);
        }

        private static RawSpectrum Raw(int msLevel, float[] mz, float[] intensity, float[] mobility = null)
        {
            return new RawSpectrum
            {
                FileId = 7,
                MsLevel = msLevel,
                Representation = msLevel == 2 ? Representation.centroid : Representation.profile,
                Mz = mz,
                Intensity = intensity,
                Mobility = mobility
            };
        }

        private static float[] MinusProton(params float[] mz)
        {
            return mz.Select(m => m - Mass.PROTON).ToArray();
        }

        private static void ProcessMs1WithoutMobilityBuildsEmptyMobilityColumn()
        {
            var processor = new SpectrumProcessor(10, false, 0.0f);
            var processed = processor.Process(Raw(1, new[] { 102.0f, 100.0f, 101.0f }, new[] { 30.0f, 10.0f, 20.0f }));
            Assert.AreEqual(7, processed.FileId);
            CollectionAssert.AreEqual(MinusProton(100.0f, 101.0f, 102.0f), processed.Masses);
            CollectionAssert.AreEqual(new[] { 10.0f, 20.0f, 30.0f }, processed.Intensities);
            CollectionAssert.AreEqual(new byte[] { 1, 1, 1 }, processed.Charges);
            Assert.AreEqual(0, processed.Mobilities.Length);
            Assert.AreEqual(60.0f, processed.TotalIonCurrent);
        }

        private static void ProcessMs1WithMobilitySortsAllColumnsByMass()
        {
            var processor = new SpectrumProcessor(10, false, 0.0f);
            var processed = processor.Process(Raw(1, new[] { 102.0f, 100.0f, 101.0f }, new[] { 30.0f, 10.0f, 20.0f },
                new[] { 3.0f, 1.0f, 2.0f }));
            CollectionAssert.AreEqual(MinusProton(100.0f, 101.0f, 102.0f), processed.Masses);
            CollectionAssert.AreEqual(new[] { 10.0f, 20.0f, 30.0f }, processed.Intensities);
            CollectionAssert.AreEqual(new byte[] { 1, 1, 1 }, processed.Charges);
            CollectionAssert.AreEqual(new[] { 1.0f, 2.0f, 3.0f }, processed.Mobilities);
        }

        private static void ProcessMs2WithoutDeisotopingDefaultsChargesToOne()
        {
            var processor = new SpectrumProcessor(10, false, 0.0f);
            var processed = processor.Process(Raw(2, new[] { 102.0f, 100.0f, 101.0f }, new[] { 30.0f, 10.0f, 20.0f }));
            CollectionAssert.AreEqual(MinusProton(100.0f, 101.0f, 102.0f), processed.Masses);
            CollectionAssert.AreEqual(new[] { 10.0f, 20.0f, 30.0f }, processed.Intensities);
            CollectionAssert.AreEqual(new byte[] { 1, 1, 1 }, processed.Charges);
            Assert.AreEqual(101.0f, processed.PeakMz(1));
        }

        private static void ProcessMs2WithDeisotopingTracksReassignedCharge()
        {
            var processor = new SpectrumProcessor(10, true, 0.0f);
            var processed = processor.Process(Raw(2, new[] { 812.0f, 812.0f + Mass.NEUTRON / 2.0f }, new[] { 9.0f, 4.5f }));
            Assert.AreEqual(1, processed.Masses.Length);
            CollectionAssert.AreEqual(new[] { 13.5f }, processed.Intensities);
            CollectionAssert.AreEqual(new byte[] { 2 }, processed.Charges);
            Assert.IsTrue(Math.Abs(processed.Masses[0] - (812.0f - Mass.PROTON) * 2.0f) < 0.001f);
            Assert.IsTrue(Math.Abs(processed.PeakMz(0) - 812.0f) < 0.001f);
        }

        #endregion

        #region database.rs

        private static void BinarySearchSliceSmoke()
        {
            // The query returns the widest range of indices.
            var data = new[] { 1.0, 1.5, 2.0, 2.5, 3.0, 3.5, 4.0 };
            var bounds = BinarySearch.Slice(data, 1.75, 3.5);
            Assert.AreEqual((1, 6), bounds);
            Assert.IsTrue(data[bounds.Left] <= 1.75);
            CollectionAssert.AreEqual(new[] { 1.5, 2.0, 2.5, 3.0, 3.5 }, data[bounds.Left..bounds.Right]);

            Assert.AreEqual((0, data.Length), BinarySearch.Slice(data, 0.0, 5.0));
        }

        private static void BinarySearchSliceRun()
        {
            var data = new[] { 1.0, 1.5, 1.5, 1.5, 1.5, 2.0, 2.5, 3.0, 3.0, 3.5, 4.0 };
            var (left, right) = BinarySearch.Slice(data, 1.5, 3.25);
            Assert.IsTrue(data[left] <= 1.5);
            Assert.IsTrue(data[right] > 3.25);
            CollectionAssert.AreEqual(new[] { 1.0, 1.5, 1.5, 1.5, 1.5, 2.0, 2.5, 3.0, 3.0 }, data[left..right]);
        }

        private static void StructuredVariableModConfigRoundTrips()
        {
            var builder = SageJson.ReadDatabaseBuilder(Json(@"{
                ""fasta"": ""none"",
                ""variable_mods"": {
                    ""M"": [15.9949],
                    ""K"": [{""mass"": 42.0106, ""max_count"": 1}, {""mass"": 14.0157}]
                },
                ""max_variable_mods"": 2,
                ""max_combinations"": 0
            }"));
            var parameters = builder.MakeParameters();
            Assert.AreEqual(2, parameters.MaxVariableMods);
            Assert.AreEqual(1, parameters.MaxCombinations);

            var resolved = parameters.Modifications;
            var mods = resolved.VariableMods;
            Assert.AreEqual(3, mods.Count);
            Assert.AreEqual(Residue('K'), mods[0].Specificity);
            Assert.IsTrue(Math.Abs(resolved.Registry.Mass(mods[0].Id) - 42.0106f) < 1e-4f);
            Assert.AreEqual(1, mods[0].MaxCount);
            Assert.AreEqual(Residue('K'), mods[1].Specificity);
            Assert.IsTrue(Math.Abs(resolved.Registry.Mass(mods[1].Id) - 14.0157f) < 1e-4f);
            Assert.IsNull(mods[1].MaxCount);
            Assert.AreEqual(Residue('M'), mods[2].Specificity);
            Assert.IsTrue(Math.Abs(resolved.Registry.Mass(mods[2].Id) - 15.9949f) < 1e-4f);
            Assert.IsNull(mods[2].MaxCount);

            var serialized = SageJson.WriteDatabaseParameters(parameters);
            var kEntries = Child(Child(serialized, @"variable_mods"), @"K");
            Assert.IsInstanceOfType(kEntries[0], typeof(JsonObject));
            Assert.AreEqual(1, (int)Child(Child(kEntries, 0), @"max_count"));
            // {"mass": 14.0157} carries nothing beyond the mass, so it is written back as a bare mass.
            Assert.AreEqual(14.0157f, (float)Child(kEntries, 1));
            Assert.IsInstanceOfType(Child(Child(Child(serialized, @"variable_mods"), @"M"), 0), typeof(JsonValue));
        }

        private static void Digestion()
        {
            const string fastaText = @"
        >sp|AAAAA
        MEWKLEQSMREQALLKAQLTQLK
        >sp|BBBBB
        RMEWKLEQSMREQALLKAQLTQLK
        ";
            var fasta = Fasta.Parse(fastaText, @"rev_", false);
            // The FASTA parsed.
            Assert.AreEqual(2, fasta.Targets.Count);
            Assert.AreEqual((@"sp|AAAAA", @"MEWKLEQSMREQALLKAQLTQLK"), (fasta.Targets[0].Accession, fasta.Targets[0].Sequence));
            Assert.AreEqual((@"sp|BBBBB", @"RMEWKLEQSMREQALLKAQLTQLK"), (fasta.Targets[1].Accession, fasta.Targets[1].Sequence));

            var variableMods = new Dictionary<ModificationSpecificity, List<ModEntry>>
            {
                { ModificationSpecificity.ProteinN(), new List<ModEntry> { ModEntry.FromMass(42.0f) } }
            };
            var enzyme = EnzymeBuilder.Default();
            enzyme.MissedCleavages = 1;
            enzyme.MinLen = 6;
            enzyme.MaxLen = 10;
            var parameters = new DatabaseParameters
            {
                BucketSize = 128,
                Enzyme = enzyme,
                PeptideMinMass = 150.0f,
                PeptideMaxMass = 5000.0f,
                IonKinds = new List<Kind> { Kind.b, Kind.y },
                MinIonIndex = 2,
                Modifications = ResolvedModifications.Create(new Dictionary<ModificationSpecificity, ModEntry>(), variableMods),
                MaxVariableMods = 2,
                MaxCombinations = null,
                DecoyTag = @"rev_",
                GenerateDecoys = false,
                Fasta = @"none",
                Prefilter = false,
                PrefilterChunkSize = 0,
                PrefilterLowMemory = true
            };

            var peptides = parameters.Digest(fasta);
            var registry = parameters.Modifications.Registry;
            CollectionAssert.AreEqual(new[] { @"EQALLK", @"LEQSMR", @"AQLTQLK", @"MEWKLEQSMR", @"[+42]-MEWKLEQSMR" },
                peptides.Select(p => p.ToString(registry)).ToArray());
            // All peptides are shared except for the protein N-terminal modification.
            foreach (var peptide in peptides.Take(4))
                Assert.AreEqual(2, peptide.Proteins.Length, peptide.ToString(registry));
            // The modified form is unique to the first protein.
            CollectionAssert.AreEqual(new[] { @"sp|AAAAA" }, peptides.Last().Proteins);
        }

        private const string NAMED_MODS_CONFIG = @"{
            ""fasta"": ""none"",
            ""static_mods"": {
                ""C"": {""mass"": 57.0215, ""name"": ""UNIMOD:4""},
                ""^"": 229.1629
            },
            ""variable_mods"": {
                ""M"": [{""mass"": 15.9949, ""name"": ""UNIMOD:35""}],
                ""["": [{""mass"": 42.0106, ""name"": ""Acetyl""}]
            },
            ""generate_decoys"": false,
            ""peptide_min_mass"": 0.0
        }";

        private static void NamedModifications()
        {
            var parameters = SageJson.ReadDatabaseBuilder(Json(NAMED_MODS_CONFIG)).MakeParameters();
            // Registry ids do not depend on dictionary order.
            var resolved = parameters.Modifications;
            Assert.AreEqual(4, resolved.Registry.Count);

            // Serializes back to the configuration it was built from.
            var serialized = SageJson.WriteDatabaseParameters(parameters);
            var staticMods = Child(serialized, @"static_mods").AsObject();
            Assert.AreEqual(2, staticMods.Count);
            Assert.AreEqual(57.0215f, (float)Child(Child(staticMods, @"C"), @"mass"));
            Assert.AreEqual(@"UNIMOD:4", (string)Child(Child(staticMods, @"C"), @"name"));
            Assert.AreEqual(229.1629f, (float)Child(staticMods, @"^"));
            var variableMods = Child(serialized, @"variable_mods").AsObject();
            Assert.AreEqual(2, variableMods.Count);
            Assert.AreEqual(15.9949f, (float)Child(Child(Child(variableMods, @"M"), 0), @"mass"));
            Assert.AreEqual(@"UNIMOD:35", (string)Child(Child(Child(variableMods, @"M"), 0), @"name"));
            Assert.AreEqual(42.0106f, (float)Child(Child(Child(variableMods, @"["), 0), @"mass"));
            Assert.AreEqual(@"Acetyl", (string)Child(Child(Child(variableMods, @"["), 0), @"name"));

            var reparsedJson = new JsonObject
            {
                [@"fasta"] = @"none",
                [@"static_mods"] = staticMods.DeepClone(),
                [@"variable_mods"] = variableMods.DeepClone(),
                [@"generate_decoys"] = false,
                [@"peptide_min_mass"] = 0.0
            };
            var reparsed = SageJson.ReadDatabaseBuilder(Json(reparsedJson.ToJsonString())).MakeParameters().Modifications;
            Assert.AreEqual(resolved.Registry, reparsed.Registry);
            CollectionAssert.AreEqual(resolved.StaticMods, reparsed.StaticMods);
            CollectionAssert.AreEqual(resolved.VariableMods, reparsed.VariableMods);

            var db = parameters.Build(Fasta.Parse(">sp|AAAAA\nMCPEPK", @"rev_", false));
            var sequences = db.Peptides.Select(p => p.ToString(db.Modifications)).ToList();
            sequences.Sort(string.CompareOrdinal);
            CollectionAssert.AreEqual(new[]
            {
                @"[+229.1629]-MC[UNIMOD:4]PEPK", @"[+229.1629]-M[UNIMOD:35]C[UNIMOD:4]PEPK", @"[Acetyl]-MC[UNIMOD:4]PEPK",
                @"[Acetyl]-M[UNIMOD:35]C[UNIMOD:4]PEPK"
            }, sequences);
        }

        private static DatabaseBuilder ParseBuilder(string mods)
        {
            var parsed = JsonNode.Parse(mods);
            Assert.IsNotNull(parsed);
            var config = parsed.AsObject();
            config[@"fasta"] = @"none";
            return SageJson.ReadDatabaseBuilder(Json(config.ToJsonString()));
        }

        private static void InvalidModificationConfig()
        {
            // Rejected while parsing.
            Assert.ThrowsException<SageConfigException>(() =>
                ParseBuilder(@"{""variable_mods"": {""M"": [{""mass"": 15.9949, ""name"": ""Ox]""}]}}"));
            Assert.ThrowsException<SageConfigException>(() => ParseBuilder(@"{""variable_mods"": {""Z"": [15.9949]}}"));
            Assert.ThrowsException<SageConfigException>(() => ParseBuilder(@"{""static_mods"": {""^Z"": 42.0}}"));

            // Rejected when building the parameters.
            var staticWithLimit = ParseBuilder(@"{""static_mods"": {""C"": {""mass"": 57.0215, ""max_count"": 1}}}");
            var error = Assert.ThrowsException<SageConfigException>(() => staticWithLimit.MakeParameters());
            Assert.AreEqual(string.Format(QuasarSearchResources.Modifications_StaticMaxCount, Residue('C')), error.Message);

            var masses = string.Join(@",", Enumerable.Range(0, 256).Select(i => i.ToString(@"F1", System.Globalization.CultureInfo.InvariantCulture)));
            var tooMany = ParseBuilder(@"{""variable_mods"": {""M"": [" + masses + @"]}}");
            error = Assert.ThrowsException<SageConfigException>(() => tooMany.MakeParameters());
            Assert.AreEqual(string.Format(QuasarSearchResources.Modifications_TooMany, byte.MaxValue), error.Message);
        }

        #endregion

        #region scoring.rs

        private static void LongestSeries()
        {
            var run = new Run();
            run.Matched(1);
            run.Matched(2);
            run.Matched(3);
            run.Matched(3);
            run.Matched(3);
            Assert.AreEqual(3, run.Length);
            Assert.AreEqual(3, run.Longest);

            run.Matched(5);
            run.Matched(5);
            Assert.AreEqual(1, run.Length);
            Assert.AreEqual(3, run.Longest);
            run.Matched(6);
            Assert.AreEqual(2, run.Length);
        }

        private static void MaxFragmentCharge()
        {
            Assert.AreEqual(2, Scorer.MaxFragmentChargeBound(null, 1));
            Assert.AreEqual(2, Scorer.MaxFragmentChargeBound(null, 2));
            Assert.AreEqual(3, Scorer.MaxFragmentChargeBound(null, 3));
            Assert.AreEqual(4, Scorer.MaxFragmentChargeBound(null, 4));
            Assert.AreEqual(2, Scorer.MaxFragmentChargeBound(1, 2));
            Assert.AreEqual(2, Scorer.MaxFragmentChargeBound(1, 3));
            Assert.AreEqual(3, Scorer.MaxFragmentChargeBound(2, 4));
            Assert.AreEqual(2, Scorer.MaxFragmentChargeBound(4, 1));
        }

        private static void ScoreOrderingIssue236()
        {
            var scores = new[] { (1u, 100.0), (2u, 50.0), (3u, 1.0) }
                .Select(s => new Scorer.CandidateScore { Peptide = s.Item1, Hyperscore = s.Item2 }).ToArray();
            Heap.BoundedMinHeapify(scores.AsSpan(), 2, Scorer.ScoreComparer.INSTANCE);
            var retained = scores.Take(2).Select(s => s.Hyperscore).OrderBy(h => h).ToArray();
            CollectionAssert.AreEqual(new[] { 50.0, 100.0 }, retained);
        }

        #endregion

        private static JsonElement Json(string json)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }

        private static JsonNode Child(JsonNode node, string key)
        {
            var child = node[key];
            Assert.IsNotNull(child, key);
            return child;
        }

        private static JsonNode Child(JsonNode node, int index)
        {
            var child = node[index];
            Assert.IsNotNull(child);
            return child;
        }
    }
}

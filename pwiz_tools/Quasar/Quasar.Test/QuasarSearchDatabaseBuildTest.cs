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
    /// The low-memory database build against direct implementations of what it replaced: the
    /// in-place parallel sort against Array.Sort, the digest from compact records against the
    /// digest through <see cref="Digest"/> and <see cref="DigestGroup"/> objects, and the
    /// fragments generated straight into mass order against every ion of every peptide sorted.
    /// The golden tests check the same builds end to end against Rust Sage's PSMs.
    /// </summary>
    [TestClass]
    public class QuasarSearchDatabaseBuildTest
    {
        private const string TRYPTIC_CONFIG = @"{""enzyme"": {""missed_cleavages"": 2, ""min_len"": 5, ""max_len"": 50},
            ""static_mods"": {""C"": 57.021464}, ""variable_mods"": {""M"": [15.9949]}, ""max_variable_mods"": 2,
            ""fasta"": ""x"", ""peptide_min_mass"": 100.0, ""generate_decoys"": true}";

        private const string SEMI_CONFIG = @"{""enzyme"": {""missed_cleavages"": 1, ""min_len"": 5, ""max_len"": 30,
                ""cleave_at"": ""KR"", ""restrict"": ""P"", ""semi_enzymatic"": true},
            ""static_mods"": {""C"": 57.021464}, ""variable_mods"": {""M"": [15.9949]}, ""max_variable_mods"": 2,
            ""fasta"": ""x"", ""peptide_min_mass"": 100.0, ""generate_decoys"": true}";

        private const string NONSPECIFIC_CONFIG = @"{""enzyme"": {""min_len"": 6, ""max_len"": 9, ""cleave_at"": """"},
            ""static_mods"": {""C"": 57.021464}, ""fasta"": ""x"", ""peptide_min_mass"": 100.0, ""generate_decoys"": true}";

        /// <summary>Terminal modifications, and decoys from decoy-tagged proteins rather than generated.</summary>
        private const string TERMINAL_CONFIG = @"{""enzyme"": {""missed_cleavages"": 1, ""min_len"": 3, ""max_len"": 30,
                ""cleave_at"": ""KR"", ""restrict"": ""P""},
            ""static_mods"": {""C"": 57.021464, ""]K"": 8.014199},
            ""variable_mods"": {""^Q"": [-17.026549], ""[M"": [42.010565], ""$K"": [14.01565], ""M"": [{""mass"": 15.9949, ""max_count"": 1}]},
            ""max_variable_mods"": 2, ""max_combinations"": 3, ""fasta"": ""x"", ""peptide_min_mass"": 100.0, ""generate_decoys"": false}";

        /// <summary>
        /// Proteins that exercise the grouping: peptides shared at different positions, a repeated
        /// accession, residues Sage cannot weigh, a decoy-tagged protein, and a target whose decoy
        /// (AMLIHGK, from AGHILMK) is itself a target.
        /// </summary>
        private static readonly FastaEntry[] EDGE_PROTEINS =
        {
            new FastaEntry(@"sp|E1", @"MQKCPEPTIDEKQAAXAKBELVISKUOMSTERKPEPTIDEKMR"),
            new FastaEntry(@"sp|E2", @"PEPTIDEKMRAGHILMKAMLIHGKCCMMK"),
            new FastaEntry(@"sp|E1", @"GGGGPEPTIDEKAAAAR"),
            new FastaEntry(@"rev_sp|E3", @"PEPTIDEKLLLLLRMAGHILMK"),
            new FastaEntry(@"sp|E4", @"mixedCASEKAPEPTIDEQK"),
            new FastaEntry(@"sp|E5", @"QPEPTIDEKMR")
        };

        [TestMethod]
        public void TestLowMemoryDatabaseBuild()
        {
            ParallelSortMatchesArraySort();
            KeySortsKeepEveryFragment();

            var slice = Fasta.Read(QuasarSearchTestData.DataPath(@"quasar-slice.fasta"), @"rev_", true).Targets;
            var single = Fasta.Read(QuasarSearchTestData.DataPath(@"Q99536.fasta"), @"rev_", true).Targets;
            // The fragments do not depend on how the peptides were digested; two databases suffice.
            CheckBuild(TRYPTIC_CONFIG, slice.Take(30), true);
            CheckBuild(SEMI_CONFIG, slice.Take(8), false);
            CheckBuild(NONSPECIFIC_CONFIG, single, true);
            CheckBuild(TERMINAL_CONFIG, slice.Take(30), false);

            // No peptides, no fragments.
            var empty = FragmentGenerator.Generate(Array.Empty<Peptide>(), new[] { Kind.b, Kind.y }, new Modifications(), 2, 0);
            Assert.AreEqual(0, empty.Length);
        }

        private static void CheckBuild(string config, IEnumerable<FastaEntry> proteins, bool checkFragments)
        {
            var parameters = SageJson.ReadDatabaseBuilder(QuasarSearchTestData.Json(config)).MakeParameters();
            var fasta = new Fasta(proteins.Concat(EDGE_PROTEINS).ToList(), parameters.DecoyTag, parameters.GenerateDecoys);
            var peptides = DigestMatchesObjectDigest(parameters, fasta);
            ReorderMatchesReference(parameters, fasta);
            UnmodifiedPeptidesShareSites(peptides);
            if (checkFragments)
                FragmentsMatchReference(parameters, peptides);
        }

        /// <summary>
        /// The in-place sort against Array.Sort, on patterns that trouble quicksorts (sorted,
        /// reversed, all equal, organ pipe, few distinct values), with the parallel path forced
        /// down to small parts: a total order gives Array.Sort's result exactly, a partial one a
        /// sorted permutation of the input.
        /// </summary>
        private static void ParallelSortMatchesArraySort()
        {
            var random = new Random(20261127);
            foreach (int n in new[] { 0, 1, 2, 3, 17, 1000, 30000 })
            {
                var patterns = new Dictionary<string, Func<int, int>>
                {
                    { @"random", _ => random.Next() },
                    { @"few values", _ => random.Next(4) },
                    { @"ascending", i => i },
                    { @"descending", i => n - i },
                    { @"equal", _ => 7 },
                    { @"organ pipe", i => Math.Min(i, n - i) }
                };
                foreach (var pattern in patterns)
                {
                    var items = Enumerable.Range(0, n).Select(i => new Item(pattern.Value(i), i)).ToArray();
                    string where = string.Format(CultureInfo.InvariantCulture, @"{0} {1}", pattern.Key, n);
                    var expected = items.ToArray();
                    Array.Sort(expected, new TotalOrder());

                    foreach (int minParallel in new[] { 8, 1 << 16 })
                    {
                        var total = items.ToArray();
                        ParallelSort.Sort(total, new TotalOrder(), minParallel);
                        AssertItems(expected, total, where);

                        var partial = items.ToArray();
                        ParallelSort.Sort(partial, new ValueOrder(), minParallel);
                        for (int i = 1; i < partial.Length; i++)
                            Assert.IsTrue(partial[i - 1].Value <= partial[i].Value, where);
                        Array.Sort(partial, new TotalOrder());
                        AssertItems(expected, partial, where);
                    }
                }
            }
        }

        /// <summary>
        /// The fragment sorts, which sort packed 64-bit keys: by mass in Sage's total order
        /// (negative masses first, -0 before +0) and by peptide, every fragment kept bit for bit.
        /// </summary>
        private static void KeySortsKeepEveryFragment()
        {
            var random = new Random(55);
            var masses = new[] { 1234.5677f, -0.0f, 0.0f, -17.026549f, 15.9949f, float.Epsilon, -float.Epsilon, 4999.99f, 147.11281f };
            var fragments = Enumerable.Range(0, 3000)
                .Select(i => new Theoretical((uint)random.Next(50), i < masses.Length ? masses[i] : (float)(random.NextDouble() * 6000.0 - 1000.0)))
                .ToArray();
            var canonical = Canonical(fragments);

            var byMass = fragments.ToArray();
            FragmentGenerator.SortByMass(byMass);
            for (int i = 1; i < byMass.Length; i++)
                Assert.IsTrue(TotalOrderKey(byMass[i - 1].FragmentMz) <= TotalOrderKey(byMass[i].FragmentMz));
            Assert.IsTrue(BitConverter.SingleToUInt32Bits(byMass.First(f => f.FragmentMz == 0.0f).FragmentMz) != 0);
            AssertFragments(canonical, Canonical(byMass));

            var byPeptide = fragments.ToArray();
            FragmentGenerator.SortByPeptide(byPeptide);
            for (int i = 1; i < byPeptide.Length; i++)
                Assert.IsTrue(byPeptide[i - 1].PeptideIndex <= byPeptide[i].PeptideIndex);
            AssertFragments(canonical, Canonical(byPeptide));
        }

        /// <summary>Rust's f32 total_cmp as an integer: negative floats reversed below positive ones.</summary>
        private static long TotalOrderKey(float value)
        {
            int bits = BitConverter.SingleToInt32Bits(value);
            return bits < 0 ? -(long)(bits & int.MaxValue) - 1 : bits;
        }

        /// <summary>
        /// The digest from compact records equals the digest through Digest and DigestGroup
        /// objects (the build before it), peptide for peptide in every field.
        /// </summary>
        private static Peptide[] DigestMatchesObjectDigest(DatabaseParameters parameters, Fasta fasta)
        {
            var registry = parameters.Modifications.Registry;
            var expected = ReferenceReorder(ObjectForms(parameters, fasta)).Select(p => Describe(p, registry)).ToList();
            var peptides = parameters.Digest(fasta);
            CollectionAssert.AreEqual(expected, peptides.Select(p => Describe(p, registry)).ToList());
            Assert.IsTrue(peptides.Any(p => p.Proteins.Length > 1));
            Assert.IsTrue(peptides.Any(p => p.Decoy));
            return peptides;
        }

        /// <summary>The public reorder (as the prefilter merges chunk databases) equals the sort and merge it replaced.</summary>
        private static void ReorderMatchesReference(DatabaseParameters parameters, Fasta fasta)
        {
            var registry = parameters.Modifications.Registry;
            var expected = ReferenceReorder(ObjectForms(parameters, fasta)).Select(p => Describe(p, registry)).ToList();
            var forms = ObjectForms(parameters, fasta);
            DatabaseParameters.ReorderPeptides(forms);
            CollectionAssert.AreEqual(expected, forms.Select(p => Describe(p, registry)).ToList());
        }

        /// <summary>
        /// Unmodified peptides of a length share one modification array, which stays unmodified
        /// while the modified forms are made from it.
        /// </summary>
        private static void UnmodifiedPeptidesShareSites(Peptide[] peptides)
        {
            foreach (var sameLength in peptides.Where(p => p.Modifications.All(m => m.IsNone)).GroupBy(p => p.Length))
            {
                var shared = sameLength.First().Modifications;
                Assert.IsTrue(sameLength.All(p => ReferenceEquals(p.Modifications, shared)), sameLength.First().SequenceString);
            }

            // A modified peptide's array is its own.
            var modified = peptides.Where(p => p.Modifications.Any(m => !m.IsNone)).ToList();
            Assert.AreEqual(modified.Count, modified.Select(p => p.Modifications).Distinct(ReferenceEqualityComparer.Instance).Count());
        }

        /// <summary>
        /// The fragments generated into mass order, by the radix path and the single-threaded
        /// one, are every indexed ion of every peptide, sorted; and the index cuts them into
        /// buckets in mass order, each sorted by peptide with its lowest mass kept.
        /// </summary>
        private static void FragmentsMatchReference(DatabaseParameters parameters, Peptide[] peptides)
        {
            var kinds = parameters.IonKinds.ToArray();
            var registry = parameters.Modifications.Registry;
            int minIonIndex = parameters.MinIonIndex;
            var expected = new List<Theoretical>();
            for (int idx = 0; idx < peptides.Length; idx++)
            {
                int lastIndex = Math.Max(peptides[idx].Length - 1, 0);
                foreach (var kind in kinds)
                {
                    var ions = IonSeries.All(peptides[idx], kind, registry);
                    for (int ionIdx = 0; ionIdx < ions.Count; ionIdx++)
                    {
                        if (Ion.IsNTerminal(kind) ? ionIdx + 1 > minIonIndex : lastIndex - ionIdx > minIonIndex)
                            expected.Add(new Theoretical((uint)idx, ions[ionIdx].MonoisotopicMass));
                    }
                }
            }

            var canonical = Canonical(expected);
            foreach (int minParallelPeptides in new[] { 0, int.MaxValue })
            {
                var fragments = FragmentGenerator.Generate(peptides, kinds, registry, minIonIndex, minParallelPeptides);
                for (int i = 1; i < fragments.Length; i++)
                    Assert.IsTrue(fragments[i - 1].FragmentMz.CompareTo(fragments[i].FragmentMz) <= 0);
                AssertFragments(canonical, Canonical(fragments));
            }

            parameters.BucketSize = 64;
            var db = parameters.BuildFromPeptides(peptides);
            Assert.AreSame(peptides, db.Peptides);
            AssertFragments(canonical, Canonical(db.Fragments));
            Assert.AreEqual((db.Fragments.Length + 63) / 64, db.MinValues.Length);
            for (int bucket = 0; bucket < db.MinValues.Length; bucket++)
            {
                var slice = db.Fragments.Skip(bucket * 64).Take(64).ToArray();
                Assert.AreEqual(slice.Min(f => f.FragmentMz), db.MinValues[bucket]);
                for (int i = 1; i < slice.Length; i++)
                    Assert.IsTrue(slice[i - 1].PeptideIndex <= slice[i].PeptideIndex);
                if (bucket + 1 < db.MinValues.Length)
                    Assert.IsTrue(slice.Max(f => f.FragmentMz) <= db.MinValues[bucket + 1]);
            }
        }

        /// <summary>
        /// Every target and decoy form before the merge, made as the build made them before the
        /// compact records: Fasta.Digest, DigestGroup.GroupDigests, Peptide.FromDigestGroup.
        /// </summary>
        private static List<Peptide> ObjectForms(DatabaseParameters parameters, Fasta fasta)
        {
            var groups = DigestGroup.GroupDigests(fasta.Digest(parameters.Enzyme.ToParameters()));
            var targets = new HashSet<string>(groups.Where(g => !g.Reference.Decoy).Select(g => g.Reference.Sequence));
            var mods = parameters.Modifications;
            var forms = new List<Peptide>();
            foreach (var group in groups)
            {
                var peptide = Peptide.FromDigestGroup(group);
                if (peptide == null)
                    continue;
                foreach (var form in peptide.Apply(mods.VariableMods, mods.StaticMods, mods.Registry,
                             parameters.MaxVariableMods, parameters.MaxCombinations))
                {
                    if (form.Monoisotopic < parameters.PeptideMinMass || form.Monoisotopic > parameters.PeptideMaxMass)
                        continue;
                    if (parameters.GenerateDecoys)
                        AddUnlessTarget(forms, form.Reverse(), targets);
                    AddUnlessTarget(forms, form, targets);
                }
            }

            return forms;
        }

        private static void AddUnlessTarget(List<Peptide> forms, Peptide peptide, HashSet<string> targets)
        {
            if (!peptide.Decoy || !targets.Contains(peptide.SequenceString))
                forms.Add(peptide);
        }

        /// <summary>
        /// The sort and merge the build used before: a stable sort on mass and Sage's initial sort,
        /// identical forms merged into the first, every distinct protein list sorted at the end.
        /// </summary>
        private static List<Peptide> ReferenceReorder(List<Peptide> forms)
        {
            var indexed = forms.Select((peptide, order) => (Peptide: peptide, Order: order)).ToList();
            indexed.Sort((a, b) =>
            {
                int cmp = a.Peptide.Monoisotopic.CompareTo(b.Peptide.Monoisotopic);
                if (cmp != 0)
                    return cmp;
                cmp = a.Peptide.InitialSortCompare(b.Peptide);
                return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
            });
            var kept = new List<Peptide>();
            foreach (var (peptide, _) in indexed)
            {
                if (kept.Count > 0)
                {
                    var keep = kept[kept.Count - 1];
                    if (peptide.Monoisotopic == keep.Monoisotopic && peptide.SameForm(keep))
                    {
                        keep.Proteins = keep.Proteins.Concat(peptide.Proteins).ToArray();
                        keep.Decoy &= peptide.Decoy;
                        if (peptide.Specificity < keep.Specificity)
                            keep.Specificity = peptide.Specificity;
                        continue;
                    }
                }

                kept.Add(peptide);
            }

            var lists = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (var peptide in kept.Where(p => p.Proteins.Length > 1 && lists.Add(p.Proteins)))
                Array.Sort(peptide.Proteins, string.CompareOrdinal);
            return kept;
        }

        private static string Describe(Peptide peptide, Modifications registry)
        {
            return string.Join(@" | ", peptide.ToString(registry), peptide.Decoy ? @"decoy" : @"target", string.Join(@";", peptide.Proteins),
                BitConverter.SingleToUInt32Bits(peptide.Monoisotopic).ToString(@"x8", CultureInfo.InvariantCulture),
                peptide.MissedCleavages.ToString(CultureInfo.InvariantCulture), peptide.SemiEnzymatic ? @"semi" : @"full",
                peptide.Position.ToString(), peptide.Specificity.ToString());
        }

        /// <summary>Fragments in an order that does not depend on how ties were broken: mass, peptide, then bits (-0 and +0).</summary>
        private static Theoretical[] Canonical(IEnumerable<Theoretical> fragments)
        {
            var sorted = fragments.ToArray();
            Array.Sort(sorted, (a, b) =>
            {
                int cmp = a.FragmentMz.CompareTo(b.FragmentMz);
                if (cmp != 0)
                    return cmp;
                cmp = a.PeptideIndex.CompareTo(b.PeptideIndex);
                return cmp != 0 ? cmp : BitConverter.SingleToUInt32Bits(a.FragmentMz).CompareTo(BitConverter.SingleToUInt32Bits(b.FragmentMz));
            });
            return sorted;
        }

        private static void AssertFragments(Theoretical[] expected, Theoretical[] actual)
        {
            Assert.AreEqual(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.AreEqual(expected[i].PeptideIndex, actual[i].PeptideIndex);
                Assert.AreEqual(BitConverter.SingleToUInt32Bits(expected[i].FragmentMz), BitConverter.SingleToUInt32Bits(actual[i].FragmentMz));
            }
        }

        private static void AssertItems(Item[] expected, Item[] actual, string where)
        {
            Assert.AreEqual(expected.Length, actual.Length, where);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.AreEqual(expected[i].Value, actual[i].Value, where);
                Assert.AreEqual(expected[i].Index, actual[i].Index, where);
            }
        }

        private readonly struct Item
        {
            public Item(int value, int index)
            {
                Value = value;
                Index = index;
            }

            public int Value { get; }
            public int Index { get; }
        }

        private sealed class ValueOrder : IComparer<Item>
        {
            public int Compare(Item a, Item b)
            {
                return a.Value.CompareTo(b.Value);
            }
        }

        private sealed class TotalOrder : IComparer<Item>
        {
            public int Compare(Item a, Item b)
            {
                int cmp = a.Value.CompareTo(b.Value);
                return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
            }
        }
    }
}

/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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

using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// Tests what a loaded library shares between its entries and how it is indexed by id:
    /// <see cref="LibraryIndex"/> against the dictionary it replaces, and the arrays
    /// <see cref="LibraryStringInterner"/> hands to entries with the same protein or
    /// modification list.
    /// </summary>
    [TestClass]
    public class LibraryIndexTest
    {
        private const uint DECOY_BIT = LibraryEntry.DECOY_ID_BIT;

        [TestMethod]
        public void TestLibraryIndex()
        {
            ValidateDenseIdsAreIndexedInLibraryOrder();
            ValidateSparseAndRepeatedIdsFallBackToADictionary();
        }

        [TestMethod]
        public void TestLibraryListsAreShared()
        {
            ValidateEqualProteinListsShareOneArray();
            ValidateEqualModificationListsShareOneArray();
            ValidateAFrozenPoolSharesNothingNew();
        }

        private static void ValidateDenseIdsAreIndexedInLibraryOrder()
        {
            // Targets and decoys interleaved and out of id order, with a decoy that has no target.
            var ids = new[] { 2u, 0u | DECOY_BIT, 0u, 3u | DECOY_BIT, 1u, 2u | DECOY_BIT };
            var library = ids.Select(Entry).ToList();

            var index = LibraryIndex.Create(library);
            Assert.IsInstanceOfType(index, typeof(LibraryIndex));
            var expected = new Dictionary<uint, LibraryEntry>();
            foreach (var entry in library)
                expected[entry.Id] = entry;

            Assert.AreEqual(expected.Count, index.Count);
            CollectionAssert.AreEqual(expected.Keys.ToArray(), index.Keys.ToArray());
            CollectionAssert.AreEqual(expected.Values.ToArray(), index.Values.ToArray());
            CollectionAssert.AreEqual(expected.ToArray(), index.ToArray());
            foreach (var entry in library)
            {
                Assert.IsTrue(index.ContainsKey(entry.Id));
                Assert.IsTrue(index.TryGetValue(entry.Id, out var found));
                Assert.AreSame(entry, found);
                Assert.AreSame(entry, index[entry.Id]);
            }
            // The target of the unpaired decoy, the decoy of an unpaired target, and ids past the end.
            foreach (uint absent in new[] { 3u, 1u | DECOY_BIT, 4u, 4u | DECOY_BIT, uint.MaxValue, 0x7FFFFFFFu })
            {
                Assert.IsFalse(index.ContainsKey(absent));
                Assert.IsFalse(index.TryGetValue(absent, out var found));
                Assert.IsNull(found);
                Assert.ThrowsException<KeyNotFoundException>(() => index[absent]);
            }
        }

        private static void ValidateSparseAndRepeatedIdsFallBackToADictionary()
        {
            var sparse = new[] { 5u, 1000000u, 7u | DECOY_BIT }.Select(Entry).ToList();
            var sparseIndex = LibraryIndex.Create(sparse);
            Assert.IsInstanceOfType(sparseIndex, typeof(Dictionary<uint, LibraryEntry>));
            Assert.AreSame(sparse[1], sparseIndex[1000000u]);

            // A repeated id answers with its last entry, as the dictionary always has.
            var repeated = new[] { 0u, 1u, 1u, 2u }.Select(Entry).ToList();
            var repeatedIndex = LibraryIndex.Create(repeated);
            Assert.IsInstanceOfType(repeatedIndex, typeof(Dictionary<uint, LibraryEntry>));
            Assert.AreEqual(3, repeatedIndex.Count);
            Assert.AreSame(repeated[2], repeatedIndex[1u]);

            Assert.AreEqual(0, LibraryIndex.Create(new List<LibraryEntry>()).Count);
        }

        private static void ValidateEqualProteinListsShareOneArray()
        {
            var interner = new LibraryStringInterner();
            // Equal values in separate string instances, as a file reader produces them.
            var first = interner.InternToArray(new[] { Fresh(@"P1"), Fresh(@"P2") });
            var second = interner.InternToArray(new List<string> { Fresh(@"P1"), Fresh(@"P2") });
            var fromList = interner.InternListToArray(new[] { Fresh(@"P1"), Fresh(@"P2") });
            Assert.AreSame(first, second);
            Assert.AreSame(first, fromList);
            CollectionAssert.AreEqual(new[] { @"P1", @"P2" }, first);

            // Order and length are part of the list.
            Assert.AreNotSame(first, interner.InternToArray(new[] { Fresh(@"P2"), Fresh(@"P1") }));
            Assert.AreNotSame(first, interner.InternToArray(new[] { Fresh(@"P1") }));
            var withNull = interner.InternToArray(new[] { null, Fresh(@"P1") });
            Assert.AreSame(withNull, interner.InternToArray(new[] { null, Fresh(@"P1") }));
            Assert.AreEqual(0, interner.InternToArray(new string[0]).Length);
            Assert.AreEqual(0, interner.InternToArray(null).Length);
        }

        private static void ValidateEqualModificationListsShareOneArray()
        {
            var interner = new LibraryStringInterner();
            var first = interner.InternModifications(new List<Modification> { Carbamidomethyl(2), Oxidation(5) });
            var second = interner.InternModifications(new[] { Carbamidomethyl(2), Oxidation(5) });
            Assert.AreSame(first, second);
            Assert.AreEqual(2, first.Length);
            Assert.AreEqual(2, first[0].Position);
            Assert.AreEqual(@"Oxidation", first[1].Name);

            // Every field of every modification is part of the list.
            Assert.AreNotSame(first, interner.InternModifications(new[] { Carbamidomethyl(3), Oxidation(5) }));
            Assert.AreNotSame(first, interner.InternModifications(new[] { Carbamidomethyl(2) }));
            var otherMass = Oxidation(5);
            otherMass.MassDelta += 1e-9;
            Assert.AreNotSame(first, interner.InternModifications(new[] { Carbamidomethyl(2), otherMass }));
            var otherId = Oxidation(5);
            otherId.UnimodId = null;
            Assert.AreNotSame(first, interner.InternModifications(new[] { Carbamidomethyl(2), otherId }));
            var otherName = Oxidation(5);
            otherName.Name = Fresh(@"Hydroxylation");
            Assert.AreNotSame(first, interner.InternModifications(new[] { Carbamidomethyl(2), otherName }));
            Assert.AreEqual(0, interner.InternModifications(null).Length);
        }

        private static void ValidateAFrozenPoolSharesNothingNew()
        {
            var interner = new LibraryStringInterner();
            var before = interner.InternToArray(new[] { Fresh(@"P1") });
            interner.Freeze();
            var after = interner.InternToArray(new[] { Fresh(@"P1") });
            Assert.AreNotSame(before, after);
            Assert.AreSame(before[0], after[0]);
            Assert.AreNotSame(interner.InternModifications(new[] { Oxidation(1) }),
                interner.InternModifications(new[] { Oxidation(1) }));
        }

        private static LibraryEntry Entry(uint id)
        {
            return new LibraryEntry(id, @"PEPTIDEK", @"PEPTIDEK", 2, 500.0, 10.0);
        }

        private static Modification Carbamidomethyl(int position)
        {
            return new Modification { Position = position, UnimodId = 4, MassDelta = 57.021464, Name = Fresh(@"Carbamidomethyl") };
        }

        private static Modification Oxidation(int position)
        {
            return new Modification { Position = position, UnimodId = 35, MassDelta = 15.994915, Name = Fresh(@"Oxidation") };
        }

        /// <summary>An instance of its own with <paramref name="value"/>'s characters.</summary>
        private static string Fresh(string value)
        {
            return new string(value.ToCharArray());
        }
    }
}

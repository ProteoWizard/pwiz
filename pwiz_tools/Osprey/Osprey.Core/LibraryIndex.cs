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

using System.Collections;
using System.Collections.Generic;

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// The library's entries by <see cref="LibraryEntry.Id"/>, read-only, for the stages that
    /// resolve a scored row back to its entry.
    ///
    /// <para>A loaded library numbers its targets from 0 and gives a decoy its target's number
    /// with <see cref="LibraryEntry.DECOY_ID_BIT"/> set, so the ids are two dense ranges. This
    /// holds one position per id in each range (4 bytes) and reads the entry from the library
    /// list itself, where a <see cref="Dictionary{TKey,TValue}"/> of the same library holds
    /// about 30 bytes per entry (0.19 GB on a 6.2 million entry library).</para>
    ///
    /// <para>It enumerates in the library's order, as a dictionary filled from the library
    /// does, because consumers that walk <see cref="Values"/> write files in that order.</para>
    ///
    /// <para>The library list is held, not copied: it and its entries' ids must not change
    /// once the index is built. Nothing after the load does either.</para>
    /// </summary>
    public sealed class LibraryIndex : IReadOnlyDictionary<uint, LibraryEntry>
    {
        private const uint BASE_ID_MASK = ~LibraryEntry.DECOY_ID_BIT;

        // The most positions per entry the two ranges may cost before a dictionary is the
        // smaller structure (a dictionary entry is about 7 positions' worth).
        private const int MAX_POSITIONS_PER_ENTRY = 4;

        private readonly IReadOnlyList<LibraryEntry> _library;
        // Position in _library plus one, by id without the decoy bit; 0 where there is none.
        private readonly int[] _targetPositions;
        private readonly int[] _decoyPositions;

        private LibraryIndex(IReadOnlyList<LibraryEntry> library, int[] targetPositions, int[] decoyPositions)
        {
            _library = library;
            _targetPositions = targetPositions;
            _decoyPositions = decoyPositions;
        }

        /// <summary>
        /// The entries of <paramref name="library"/> by id. A library whose ids are not dense,
        /// or that repeats an id, gets an ordinary dictionary instead, filled as before (the
        /// last entry with an id is the one it answers with).
        /// </summary>
        public static IReadOnlyDictionary<uint, LibraryEntry> Create(IReadOnlyList<LibraryEntry> library)
        {
            uint maxBaseId = 0;
            for (int i = 0; i < library.Count; i++)
            {
                uint baseId = library[i].Id & BASE_ID_MASK;
                if (baseId > maxBaseId)
                    maxBaseId = baseId;
            }
            if (library.Count == 0 || maxBaseId >= (long)library.Count * MAX_POSITIONS_PER_ENTRY / 2)
                return ToDictionary(library);

            var targetPositions = new int[maxBaseId + 1];
            var decoyPositions = new int[maxBaseId + 1];
            for (int i = 0; i < library.Count; i++)
            {
                uint id = library[i].Id;
                var positions = (id & LibraryEntry.DECOY_ID_BIT) != 0 ? decoyPositions : targetPositions;
                uint baseId = id & BASE_ID_MASK;
                if (positions[baseId] != 0)
                    return ToDictionary(library);
                positions[baseId] = i + 1;
            }
            return new LibraryIndex(library, targetPositions, decoyPositions);
        }

        public int Count
        {
            get { return _library.Count; }
        }

        public LibraryEntry this[uint key]
        {
            get
            {
                if (!TryGetValue(key, out var entry))
                    throw new KeyNotFoundException(string.Format(@"No library entry has the id {0}.", key));
                return entry;
            }
        }

        public IEnumerable<uint> Keys
        {
            get
            {
                for (int i = 0; i < _library.Count; i++)
                    yield return _library[i].Id;
            }
        }

        public IEnumerable<LibraryEntry> Values
        {
            get { return _library; }
        }

        public bool ContainsKey(uint key)
        {
            return PositionOf(key) != 0;
        }

        public bool TryGetValue(uint key, out LibraryEntry value)
        {
            int position = PositionOf(key);
            value = position != 0 ? _library[position - 1] : null;
            return position != 0;
        }

        public IEnumerator<KeyValuePair<uint, LibraryEntry>> GetEnumerator()
        {
            for (int i = 0; i < _library.Count; i++)
                yield return new KeyValuePair<uint, LibraryEntry>(_library[i].Id, _library[i]);
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        private int PositionOf(uint id)
        {
            uint baseId = id & BASE_ID_MASK;
            if (baseId >= (uint)_targetPositions.Length)
                return 0;
            return (id & LibraryEntry.DECOY_ID_BIT) != 0 ? _decoyPositions[baseId] : _targetPositions[baseId];
        }

        private static Dictionary<uint, LibraryEntry> ToDictionary(IReadOnlyList<LibraryEntry> library)
        {
            var byId = new Dictionary<uint, LibraryEntry>(library.Count);
            for (int i = 0; i < library.Count; i++)
                byId[library[i].Id] = library[i];
            return byId;
        }
    }
}

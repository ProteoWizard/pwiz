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
using System.Runtime.CompilerServices;
using System.Threading;

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// Collapses duplicate per-entry strings of a resident spectral library to
    /// a single shared instance. A large library repeats the same protein
    /// accessions, gene names, stripped sequences, and modification names across
    /// millions of entries (one protein maps to many peptides; one stripped
    /// sequence spans many charge/modification states), so the distinct string
    /// count is far smaller than the total. Sharing one instance per distinct
    /// value drops the per-duplicate string object (header + chars) from the
    /// resident set.
    ///
    /// Interning happens DURING entry construction: a loader (or the decoy
    /// generator) creates one pool per load call and routes every string it
    /// emits (Sequence, ModifiedSequence, each Modification.Name, and every
    /// protein / gene accession) through <see cref="Intern"/> as the interned
    /// arrays are filled, so no member is mutated after assignment. The pool is
    /// a plain single-threaded dictionary built and released within one load
    /// call -- unlike the concurrent per-observation interning that was a net
    /// loss on the FDR path, this runs once over the library and only the shared
    /// instances survive. Values are unchanged (only object identity), so output
    /// stays byte-identical.
    ///
    /// Lives in Core (not IO) so both the format loaders in
    /// <c>Osprey.IO</c> and the decoy generator in <c>Osprey.Scoring</c> can
    /// intern as they build entries.
    ///
    /// <para>A SECOND use outlives the load: the per-file score sidecars carry the same
    /// modified sequences the library does, and a parquet reader hands out a fresh string
    /// per row, so the FDR pool would otherwise hold one string object per observation
    /// (issue #4486). Those readers share the pool seeded from the LIBRARY, which is the
    /// whole point - a pool of their own would canonicalize them onto a second set of
    /// instances and duplicate every sequence rather than collapse it. Seeding first is
    /// what makes the library's instance the one that wins.</para>
    /// </summary>
    public sealed class LibraryStringInterner
    {
        /// <summary>
        /// <paramref name="pool"/>'s shared instance for <paramref name="value"/>, or the value
        /// unchanged when no pool was supplied. Empty is returned as-is: it carries no peptide
        /// identity, so pooling it would only add a lookup and skew the pool's collapse summary.
        /// The one rule every row reader that canonicalizes sequences applies, so rows read by
        /// different readers share instances the same way.
        /// </summary>
        public static string Canonicalize(LibraryStringInterner pool, string value)
        {
            if (pool == null || string.IsNullOrEmpty(value))
                return value;
            return pool.Intern(value);
        }

        private readonly Dictionary<string, string> _pool =
            new Dictionary<string, string>(StringComparer.Ordinal);
        // One array per distinct list of pooled strings, for InternToArray; released by Freeze.
        private Dictionary<string[], string[]> _arrays;
        // One array per distinct list of modifications, for InternModifications; released by Freeze.
        private Dictionary<Modification[], Modification[]> _modificationLists;
        private long _totalRefs;
        private long _frozenMisses;
        private bool _frozen;

        /// <summary>
        /// Return the shared instance for <paramref name="s"/>: the first call
        /// with a given value returns that value and remembers it; later calls
        /// with an equal value return the remembered instance. Null passes
        /// through unchanged.
        ///
        /// <para>Once <see cref="Freeze"/> has been called this only LOOKS UP: a value the
        /// pool does not hold is returned unchanged instead of being added, which is what
        /// makes the frozen pool safe to read from many threads at once.</para>
        /// </summary>
        public string Intern(string s)
        {
            if (s == null)
                return null;
            string existing;
            if (_frozen)
            {
                // Lookup only - see Freeze. The miss counter is interlocked rather than ++
                // because frozen readers are concurrent, and it is touched ONLY on a miss,
                // which the seeding is expected to make vanishingly rare. A hit, the whole
                // hot path, stays a bare dictionary read.
                if (_pool.TryGetValue(s, out existing))
                    return existing;
                Interlocked.Increment(ref _frozenMisses);
                return s;
            }
            _totalRefs++;
            if (_pool.TryGetValue(s, out existing))
                return existing;
            _pool[s] = s;
            return s;
        }

        /// <summary>
        /// Stop the pool accepting new values, making it safe for concurrent readers.
        ///
        /// <para>A <see cref="Dictionary{TKey,TValue}"/> supports any number of concurrent
        /// READERS; it is a writer alongside them that corrupts it. The pool shared with the
        /// sidecar readers is seeded from the library and then frozen, so the per-file loads -
        /// which Stage 6 runs under <c>Parallel.For</c> - only ever look up. Freezing rather
        /// than locking is what keeps that free: interning is called once per observation,
        /// over a hundred million times, and a lock on that path was already measured as a
        /// net loss.</para>
        ///
        /// <para>The cost is that a value absent from the library is not pooled. That is the
        /// right trade here because there should be none: every sequence in a score sidecar
        /// was written from the library entry the candidate came from. <see cref="FrozenMisses"/>
        /// counts any that are, so the assumption is measured rather than asserted.</para>
        /// </summary>
        public void Freeze()
        {
            _frozen = true;
            _arrays = null;
            _modificationLists = null;
        }

        /// <summary>Whether <see cref="Freeze"/> has been called.</summary>
        public bool IsFrozen { get { return _frozen; } }

        /// <summary>
        /// Values looked up while frozen that the pool did not hold, and which were therefore
        /// returned un-pooled. Expected to be zero or near it; a large count means the seeding
        /// missed a source of sequences and the interning is not doing its job.
        /// </summary>
        public long FrozenMisses { get { return Interlocked.Read(ref _frozenMisses); } }

        /// <summary>
        /// Intern every element of <paramref name="items"/> and return them as an
        /// array (null / empty -&gt; the shared empty array), preserving
        /// enumeration order. The array-backed form (rather than a <c>List</c>)
        /// drops the per-list growth slack, matching how the loaders and decoy
        /// generator fill <c>LibraryEntry</c> members. Values other than string
        /// identity are unchanged, so output stays byte-identical.
        ///
        /// <para>The array is SHARED: a second call with the same strings in the same order
        /// returns the first call's array, so the many peptides of one protein hold one
        /// accession list between them instead of one each. A caller must therefore never
        /// write to the array it gets back. A frozen pool returns an array of its own.</para>
        /// </summary>
        public string[] InternToArray(ICollection<string> items)
        {
            return items == null ? Array.Empty<string>() : InternToArray(items, items.Count);
        }

        /// <summary><see cref="InternToArray(ICollection{string})"/> for a read-only list.</summary>
        public string[] InternListToArray(IReadOnlyList<string> items)
        {
            return items == null ? Array.Empty<string>() : InternToArray(items, items.Count);
        }

        private string[] InternToArray(IEnumerable<string> items, int count)
        {
            if (count == 0)
                return Array.Empty<string>();
            var result = new string[count];
            int i = 0;
            foreach (var s in items)
                result[i++] = Intern(s);
            if (_frozen)
                return result;
            if (_arrays == null)
                _arrays = new Dictionary<string[], string[]>(PooledArrayComparer.INSTANCE);
            if (_arrays.TryGetValue(result, out var shared))
                return shared;
            _arrays.Add(result, result);
            return result;
        }

        /// <summary>
        /// Intern each modification's <see cref="Modification.Name"/>, in place, and return
        /// the modifications as an array (null / empty -&gt; the shared empty array). Values
        /// other than identity are unchanged.
        ///
        /// <para>The array is SHARED, as <see cref="InternToArray(ICollection{string})"/>'s
        /// is: a second list with the same position, UniMod id, mass and name at every index
        /// gets the first one's array and its <see cref="Modification"/> objects, so the many
        /// peptides carrying, say, one carbamidomethyl cysteine at the third residue hold one
        /// list between them. Neither the array nor its modifications may be written to
        /// afterwards. A frozen pool returns an array of its own.</para>
        /// </summary>
        public Modification[] InternModifications(IReadOnlyList<Modification> modifications)
        {
            if (modifications == null || modifications.Count == 0)
                return Array.Empty<Modification>();
            var result = modifications as Modification[] ?? new Modification[modifications.Count];
            for (int i = 0; i < result.Length; i++)
            {
                var m = modifications[i];
                m.Name = Intern(m.Name);
                result[i] = m;
            }
            if (_frozen)
                return result;
            if (_modificationLists == null)
                _modificationLists = new Dictionary<Modification[], Modification[]>(ModificationListComparer.INSTANCE);
            if (_modificationLists.TryGetValue(result, out var shared))
                return shared;
            _modificationLists.Add(result, result);
            return result;
        }

        /// <summary>Number of distinct values the pool retains.</summary>
        public int DistinctCount { get { return _pool.Count; } }

        /// <summary>Total non-null <see cref="Intern"/> calls seen.</summary>
        public long TotalReferences { get { return _totalRefs; } }

        /// <summary>
        /// Log a one-line distinct/total summary of a pool that interned library
        /// (target) entries. No-op when <paramref name="logInfo"/> is null.
        /// </summary>
        public void LogSummary(Action<string> logInfo)
        {
            LogSummary(logInfo, OspreyCoreResources.LibraryStringInterner_LogSummary_Unique_library_strings___0_____1__total___2___reduced_);
        }

        /// <summary>
        /// Log the same summary for the decoy generator's own pool. Named apart from the
        /// library line because the two print one after the other and read as the same
        /// quantity, and the decoy pool reduces less by construction: a decoy's modified
        /// sequence carries a "DECOY_" prefix, so it never collapses onto its plain sequence
        /// the way an unmodified target's does. No-op when <paramref name="logInfo"/> is null.
        /// </summary>
        public void LogDecoySummary(Action<string> logInfo)
        {
            LogSummary(logInfo, OspreyCoreResources.LibraryStringInterner_LogDecoySummary_Unique_decoy_strings___0_____1__total___2___reduced_);
        }

        /// <summary>
        /// Log the same summary for the protein accessions a decoy pairing manifest assigns.
        /// No-op when <paramref name="logInfo"/> is null.
        /// </summary>
        public void LogPairingManifestSummary(Action<string> logInfo)
        {
            LogSummary(logInfo, OspreyCoreResources.LibraryStringInterner_LogPairingManifestSummary_Unique_pairing_manifest_protein_accessions___0_____1__total___2___reduced_);
        }

        private void LogSummary(Action<string> logInfo, string format)
        {
            if (logInfo == null)
                return;
            long collapsed = _totalRefs - _pool.Count;
            double pct = _totalRefs > 0 ? 100.0 * collapsed / _totalRefs : 0.0;
            logInfo(string.Format(format, _pool.Count, _totalRefs, pct));
        }

        /// <summary>
        /// Modification lists as equal when every index has the same position, UniMod id, mass
        /// (to the bit) and pooled name.
        /// </summary>
        private sealed class ModificationListComparer : IEqualityComparer<Modification[]>
        {
            public static readonly ModificationListComparer INSTANCE = new ModificationListComparer();

            public bool Equals(Modification[] x, Modification[] y)
            {
                if (ReferenceEquals(x, y))
                    return true;
                if (x == null || y == null || x.Length != y.Length)
                    return false;
                for (int i = 0; i < x.Length; i++)
                {
                    var a = x[i];
                    var b = y[i];
                    if (a.Position != b.Position || a.UnimodId != b.UnimodId ||
                        BitConverter.DoubleToInt64Bits(a.MassDelta) != BitConverter.DoubleToInt64Bits(b.MassDelta) ||
                        !ReferenceEquals(a.Name, b.Name))
                    {
                        return false;
                    }
                }
                return true;
            }

            public int GetHashCode(Modification[] list)
            {
                var hash = new HashCode();
                foreach (var m in list)
                {
                    hash.Add(m.Position);
                    hash.Add(m.UnimodId);
                    hash.Add(BitConverter.DoubleToInt64Bits(m.MassDelta));
                }
                return hash.ToHashCode();
            }
        }

        /// <summary>
        /// Arrays of pooled strings as equal when they hold the same instances in the same
        /// order. Pooled strings with equal values are one instance, so this is equality of
        /// the lists by value without comparing a character.
        /// </summary>
        private sealed class PooledArrayComparer : IEqualityComparer<string[]>
        {
            public static readonly PooledArrayComparer INSTANCE = new PooledArrayComparer();

            public bool Equals(string[] x, string[] y)
            {
                if (ReferenceEquals(x, y))
                    return true;
                if (x == null || y == null || x.Length != y.Length)
                    return false;
                for (int i = 0; i < x.Length; i++)
                {
                    if (!ReferenceEquals(x[i], y[i]))
                        return false;
                }
                return true;
            }

            public int GetHashCode(string[] array)
            {
                var hash = new HashCode();
                foreach (var s in array)
                    hash.Add(RuntimeHelpers.GetHashCode(s));
                return hash.ToHashCode();
            }
        }
    }
}

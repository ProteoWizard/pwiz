/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), crates/sage/src/database.rs,
 * Copyright (c) 2022 Michael Lazear, MIT License (see THIRD-PARTY-NOTICES.txt).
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
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace pwiz.Quasar.Search
{
    /// <summary>
    /// Generates the indexed fragments of a database's peptides straight into mass order. A
    /// first pass counts the fragments that fall in each radix bin of their mass (the top 20 bits
    /// of Sage's f32 total order), a second generates them again into their bins, and each bin
    /// is then sorted in place. So the index needs one fragment array, as Sage's in-place sort
    /// does, where generating and then sorting into a copy would need two. Fragments of equal
    /// mass come out in no particular order; a query counts matches per peptide whichever
    /// bucket they land in, so the search does not depend on it.
    /// </summary>
    internal static class FragmentGenerator
    {
        private const int BIN_BITS = 20;
        private const int BINS = 1 << BIN_BITS;

        /// <summary>Fewer peptides than this are generated and sorted in one thread.</summary>
        private const int MIN_PARALLEL_PEPTIDES = 1 << 12;

        /// <summary>Each part keeps a counter per bin (4 MB), so their number is capped.</summary>
        private const int MAX_PARTS = 32;

        /// <summary>The resolution, in runs of peptides, at which parts are balanced.</summary>
        private const int BALANCE_CHUNKS = 1 << 12;

        /// <summary>A fragment array of at least this many bytes is preceded by a full collection.</summary>
        private const long COLLECT_BEFORE_BYTES = 1L << 30;

        /// <summary>
        /// Every fragment of <paramref name="peptides"/> (indexed by position) of the
        /// <paramref name="kinds"/> series, except the first <paramref name="minIonIndex"/> ions
        /// of each series, sorted by mass.
        /// </summary>
        public static Theoretical[] Generate(Peptide[] peptides, Kind[] kinds, Modifications registry, int minIonIndex)
        {
            return Generate(peptides, kinds, registry, minIonIndex, MIN_PARALLEL_PEPTIDES);
        }

        /// <summary>
        /// <see cref="Generate(Peptide[],Kind[],Modifications,int)"/> with the radix path taken
        /// from <paramref name="minParallelPeptides"/> peptides (a parameter so tests can make a
        /// small database take it).
        /// </summary>
        public static Theoretical[] Generate(Peptide[] peptides, Kind[] kinds, Modifications registry, int minIonIndex,
            int minParallelPeptides)
        {
            var series = new FragmentSeries(peptides, kinds, registry, minIonIndex);
            if (peptides.Length < minParallelPeptides)
                return GenerateSequential(series);

            int parts = Math.Clamp(Environment.ProcessorCount, 1, MAX_PARTS);
            var partStarts = BalancedParts(peptides, kinds.Length, minIonIndex, parts);
            var counts = new int[parts][];
            var totals = new long[parts];
            Parallel.For(0, parts, part =>
            {
                var counter = new BinCounter(new int[BINS]);
                series.Generate(partStarts[part], partStarts[part + 1], ref counter);
                counts[part] = counter.Counts;
                totals[part] = counter.Total;
            });

            long total = 0;
            foreach (long count in totals)
                total += count;
            int n = CheckedLength(total);

            // Turn each part's counts into the slots its fragments go to: bin by bin, the parts
            // in order.
            var binStarts = new int[BINS + 1];
            int next = 0;
            for (int bin = 0; bin < BINS; bin++)
            {
                binStarts[bin] = next;
                for (int part = 0; part < parts; part++)
                {
                    int count = counts[part][bin];
                    counts[part][bin] = next;
                    next += count;
                }
            }

            binStarts[BINS] = next;

            // The fragment array is the build's largest allocation, and it comes just after the
            // digest's transients (sort keys, digest records, per-group lists) have become
            // garbage, gigabytes of it for a semi-enzymatic database. A forced collection would
            // free that memory but keep it committed for small objects, which the fragment array,
            // one huge object, cannot use; an aggressive one returns it to the system first, as
            // Sage's frees do.
            if ((long)n * Unsafe.SizeOf<Theoretical>() >= COLLECT_BEFORE_BYTES)
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);

            // Every slot is written below, so the array need not be cleared first.
            var fragments = GC.AllocateUninitializedArray<Theoretical>(n);
            Parallel.For(0, parts, part =>
            {
                var scatter = new BinScatter(fragments, counts[part]);
                series.Generate(partStarts[part], partStarts[part + 1], ref scatter);
            });

            Parallel.For(0, BINS, bin =>
            {
                int length = binStarts[bin + 1] - binStarts[bin];
                if (length > 1)
                    SortByMass(fragments.AsSpan(binStarts[bin], length));
            });
            return fragments;
        }

        /// <summary>
        /// Sorts fragments by mass in Sage's f32 total order (equal masses in no particular order),
        /// as 64-bit keys the framework sorts without a comparer call per comparison.
        /// </summary>
        public static void SortByMass(Span<Theoretical> fragments)
        {
            var keys = MemoryMarshal.Cast<Theoretical, ulong>(fragments);
            for (int i = 0; i < keys.Length; i++)
                keys[i] = ((ulong)MassKey(fragments[i].FragmentMz) << 32) | fragments[i].PeptideIndex;
            keys.Sort();
            for (int i = 0; i < keys.Length; i++)
            {
                ulong key = keys[i];
                fragments[i] = new Theoretical((uint)key, MassFromKey((uint)(key >> 32)));
            }
        }

        /// <summary>Sorts fragments by peptide (equal peptides in no particular order), as <see cref="SortByMass"/> does.</summary>
        public static void SortByPeptide(Span<Theoretical> fragments)
        {
            var keys = MemoryMarshal.Cast<Theoretical, ulong>(fragments);
            for (int i = 0; i < keys.Length; i++)
                keys[i] = ((ulong)fragments[i].PeptideIndex << 32) | BitConverter.SingleToUInt32Bits(fragments[i].FragmentMz);
            keys.Sort();
            for (int i = 0; i < keys.Length; i++)
            {
                ulong key = keys[i];
                fragments[i] = new Theoretical((uint)(key >> 32), BitConverter.UInt32BitsToSingle((uint)key));
            }
        }

        private static Theoretical[] GenerateSequential(FragmentSeries series)
        {
            var counter = new FragmentCounter();
            series.Generate(0, series.PeptideCount, ref counter);
            var fragments = new Theoretical[CheckedLength(counter.Total)];
            var writer = new FragmentWriter(fragments);
            series.Generate(0, series.PeptideCount, ref writer);
            SortByMass(fragments);
            return fragments;
        }

        /// <summary>
        /// The first peptide of each of <paramref name="parts"/> parts with about equal fragment
        /// counts, then the peptide count. Peptides are sorted by mass, so parts of equal peptide
        /// counts would leave the longest peptides, with the most fragments, to the last parts.
        /// </summary>
        private static int[] BalancedParts(Peptide[] peptides, int kindCount, int minIonIndex, int parts)
        {
            // Each series indexes length - 1 - minIonIndex ions of a peptide.
            int chunks = Math.Min(peptides.Length, BALANCE_CHUNKS);
            var chunkFragments = new long[chunks];
            Parallel.For(0, chunks, chunk =>
            {
                var (start, end) = PartRange(peptides.Length, chunks, chunk);
                long sum = 0;
                for (int i = start; i < end; i++)
                    sum += (long)kindCount * Math.Max(0, peptides[i].Length - 1 - minIonIndex);
                chunkFragments[chunk] = sum;
            });

            long total = 0;
            foreach (long count in chunkFragments)
                total += count;
            var starts = new int[parts + 1];
            long cumulative = 0;
            int part = 1;
            for (int chunk = 0; chunk < chunks && part < parts; chunk++)
            {
                cumulative += chunkFragments[chunk];
                while (part < parts && cumulative >= total * part / parts)
                    starts[part++] = PartRange(peptides.Length, chunks, chunk).End;
            }

            while (part <= parts)
                starts[part++] = peptides.Length;
            return starts;
        }

        private static int CheckedLength(long total)
        {
            if (total > Array.MaxLength)
                throw new InvalidOperationException(string.Format(QuasarSearchResources.Database_TooManyFragments, total, Array.MaxLength));
            return (int)total;
        }

        private static (int Start, int End) PartRange(int n, int parts, int part)
        {
            return ((int)((long)n * part / parts), (int)((long)n * (part + 1) / parts));
        }

        /// <summary>The radix bin of a mass: the top bits of its <see cref="MassKey"/>.</summary>
        private static int Bin(float value)
        {
            return (int)(MassKey(value) >> (32 - BIN_BITS));
        }

        /// <summary>A float mapped to an unsigned key that orders as Rust's total_cmp.</summary>
        private static uint MassKey(float value)
        {
            uint bits = BitConverter.SingleToUInt32Bits(value);
            return (bits & 0x80000000u) != 0 ? ~bits : bits | 0x80000000u;
        }

        /// <summary>The float a <see cref="MassKey"/> came from.</summary>
        private static float MassFromKey(uint key)
        {
            return BitConverter.UInt32BitsToSingle((key & 0x80000000u) != 0 ? key & 0x7FFFFFFFu : ~key);
        }

        /// <summary>Receives the generated fragments.</summary>
        private interface IFragmentSink
        {
            void Add(uint peptideIndex, float mass);
        }

        /// <summary>The indexed ions of a range of peptides, in peptide order, for any sink.</summary>
        private readonly struct FragmentSeries
        {
            private readonly Peptide[] _peptides;
            private readonly Kind[] _kinds;
            private readonly Modifications _registry;
            private readonly int _minIonIndex;

            public FragmentSeries(Peptide[] peptides, Kind[] kinds, Modifications registry, int minIonIndex)
            {
                _peptides = peptides;
                _kinds = kinds;
                _registry = registry;
                _minIonIndex = minIonIndex;
            }

            public int PeptideCount => _peptides.Length;

            public void Generate<TSink>(int start, int end, ref TSink sink) where TSink : struct, IFragmentSink
            {
                for (int idx = start; idx < end; idx++)
                {
                    var peptide = _peptides[idx];
                    int lastIndex = Math.Max(peptide.Length - 1, 0);
                    foreach (var kind in _kinds)
                    {
                        var series = new IonSeries(peptide, kind, _registry);
                        bool nTerminal = Ion.IsNTerminal(kind);
                        int ionIdx = 0;
                        while (series.MoveNext(out var ion))
                        {
                            // b1, b2, y1, y2 (for a minimum index of 2) are not used for preliminary scoring.
                            bool keep = nTerminal ? ionIdx + 1 > _minIonIndex : lastIndex - ionIdx > _minIonIndex;
                            if (keep)
                                sink.Add((uint)idx, ion.MonoisotopicMass);
                            ionIdx++;
                        }
                    }
                }
            }
        }

        private struct FragmentCounter : IFragmentSink
        {
            public long Total { get; private set; }

            public void Add(uint peptideIndex, float mass)
            {
                Total++;
            }
        }

        private struct FragmentWriter : IFragmentSink
        {
            private readonly Theoretical[] _fragments;
            private int _next;

            public FragmentWriter(Theoretical[] fragments)
            {
                _fragments = fragments;
                _next = 0;
            }

            public void Add(uint peptideIndex, float mass)
            {
                _fragments[_next++] = new Theoretical(peptideIndex, mass);
            }
        }

        private struct BinCounter : IFragmentSink
        {
            public BinCounter(int[] counts)
            {
                Counts = counts;
                Total = 0;
            }

            public int[] Counts { get; }
            public long Total { get; private set; }

            public void Add(uint peptideIndex, float mass)
            {
                Counts[Bin(mass)]++;
                Total++;
            }
        }

        private readonly struct BinScatter : IFragmentSink
        {
            private readonly Theoretical[] _fragments;
            private readonly int[] _next;

            public BinScatter(Theoretical[] fragments, int[] next)
            {
                _fragments = fragments;
                _next = next;
            }

            public void Add(uint peptideIndex, float mass)
            {
                _fragments[_next[Bin(mass)]++] = new Theoretical(peptideIndex, mass);
            }
        }
    }
}

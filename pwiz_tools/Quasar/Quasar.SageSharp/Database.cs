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
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;

namespace pwiz.Quasar.SageSharp
{
    /// <summary>
    /// The enzyme part of a database configuration. Missing values take Sage's defaults; note
    /// that a configured enzyme without "restrict" blocks nothing, unlike the default trypsin.
    /// </summary>
    public sealed class EnzymeBuilder
    {
        public int? MissedCleavages { get; set; }

        /// <summary>Minimum peptide length (inclusive).</summary>
        public int? MinLen { get; set; }

        /// <summary>Maximum peptide length (inclusive).</summary>
        public int? MaxLen { get; set; }

        public string CleaveAt { get; set; }
        public string Restrict { get; set; }
        public bool? CTerminal { get; set; }
        public bool? SemiEnzymatic { get; set; }

        /// <summary>Sage's default enzyme: trypsin/P, no missed cleavages, 5 to 50 residues.</summary>
        public static EnzymeBuilder Default()
        {
            return new EnzymeBuilder
            {
                MissedCleavages = 0,
                MinLen = 5,
                MaxLen = 50,
                CleaveAt = @"KR",
                Restrict = @"P",
                CTerminal = true,
                SemiEnzymatic = false
            };
        }

        public EnzymeParameters ToParameters()
        {
            return new EnzymeParameters(
                Enzyme.Create(CleaveAt ?? @"KR", Restrict ?? @"", CTerminal ?? true, SemiEnzymatic ?? false),
                MissedCleavages ?? 1, MinLen ?? 5, MaxLen ?? 50);
        }
    }

    /// <summary>
    /// The database settings as configured (Sage's <c>Builder</c>): every field optional, see
    /// <see cref="MakeParameters"/> for the defaults.
    /// </summary>
    public sealed class DatabaseBuilder
    {
        /// <summary>Fragments per bucket of the index, rounded up to a power of two.</summary>
        public int? BucketSize { get; set; }

        public EnzymeBuilder Enzyme { get; set; }
        public float? PeptideMinMass { get; set; }
        public float? PeptideMaxMass { get; set; }
        public List<Kind> IonKinds { get; set; }

        /// <summary>Ions with a lower index are not indexed: 2 leaves out b1, b2, y1 and y2.</summary>
        public int? MinIonIndex { get; set; }

        public Dictionary<ModificationSpecificity, ModEntry> StaticMods { get; set; }
        public Dictionary<ModificationSpecificity, List<ModEntry>> VariableMods { get; set; }

        /// <summary>The most variable modifications on one peptide.</summary>
        public int? MaxVariableMods { get; set; }

        /// <summary>The most forms of one peptide, its unmodified form included (values below 1 mean 1).</summary>
        public int? MaxCombinations { get; set; }

        public string DecoyTag { get; set; }
        public bool? GenerateDecoys { get; set; }
        public string Fasta { get; set; }
        public int? PrefilterChunkSize { get; set; }
        public bool? Prefilter { get; set; }
        public bool? PrefilterLowMemory { get; set; }

        public DatabaseParameters MakeParameters()
        {
            if (Fasta == null)
                throw new SageConfigException(SageSharpResources.Config_FastaRequired);
            return new DatabaseParameters
            {
                BucketSize = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(BucketSize ?? 8192, 1)),
                Modifications = ResolvedModifications.Create(
                    StaticMods ?? new Dictionary<ModificationSpecificity, ModEntry>(),
                    VariableMods ?? new Dictionary<ModificationSpecificity, List<ModEntry>>()),
                PeptideMinMass = PeptideMinMass ?? 500.0f,
                PeptideMaxMass = PeptideMaxMass ?? 5000.0f,
                IonKinds = IonKinds ?? new List<Kind> { Kind.b, Kind.y },
                MinIonIndex = MinIonIndex ?? 2,
                DecoyTag = DecoyTag ?? @"rev_",
                Enzyme = Enzyme ?? EnzymeBuilder.Default(),
                MaxVariableMods = MaxVariableMods.HasValue ? Math.Max(MaxVariableMods.Value, 1) : 2,
                MaxCombinations = MaxCombinations.HasValue ? Math.Max(MaxCombinations.Value, 1) : null,
                GenerateDecoys = GenerateDecoys ?? true,
                Fasta = Fasta,
                PrefilterChunkSize = PrefilterChunkSize ?? 0,
                Prefilter = Prefilter ?? false,
                PrefilterLowMemory = PrefilterLowMemory ?? true
            };
        }
    }

    /// <summary>
    /// The configured modifications, registered as ids. Ids depend only on the configuration
    /// (static modifications by specificity, then variable ones by specificity and listed
    /// order), so every database built from the same settings agrees on them.
    /// </summary>
    public sealed class ResolvedModifications
    {
        private ResolvedModifications(Modifications registry, List<StaticMod> staticMods, List<VariableMod> variableMods)
        {
            Registry = registry;
            StaticMods = staticMods;
            VariableMods = variableMods;
        }

        public static ResolvedModifications Create(IReadOnlyDictionary<ModificationSpecificity, ModEntry> staticMods,
            IReadOnlyDictionary<ModificationSpecificity, List<ModEntry>> variableMods)
        {
            var registry = new Modifications();
            foreach (var staticMod in staticMods.OrderBy(kv => kv.Key))
            {
                if (staticMod.Value.MaxCount.HasValue)
                    throw new SageConfigException(string.Format(SageSharpResources.Modifications_StaticMaxCount, staticMod.Key));
            }

            var resolvedStatic = staticMods.OrderBy(kv => kv.Key)
                .Select(kv => new StaticMod(kv.Key, registry.Insert(kv.Value.Mass, kv.Value.Name)))
                .ToList();

            // A stable order matters when max_combinations truncates the forms: equivalent
            // configurations must keep the same forms.
            var resolvedVariable = new List<VariableMod>();
            foreach (var kv in variableMods.OrderBy(kv => kv.Key))
            {
                foreach (var entry in kv.Value)
                    resolvedVariable.Add(new VariableMod(kv.Key, registry.Insert(entry.Mass, entry.Name), entry.MaxCount));
            }

            return new ResolvedModifications(registry, resolvedStatic, resolvedVariable);
        }

        public Modifications Registry { get; }
        public List<StaticMod> StaticMods { get; }

        /// <summary>(specificity, modification, per-peptide limit), sorted by specificity.</summary>
        public List<VariableMod> VariableMods { get; }

        /// <summary>The number of distinct sites (e.g. "M", "^") with variable modifications.</summary>
        public int VariableSpecificities()
        {
            return VariableMods.Select(v => v.Specificity).Distinct().Count();
        }

        /// <summary>The configuration entry a registered modification came from.</summary>
        public ModEntry Entry(ModId id, int? maxCount)
        {
            var modification = Registry.Get(id);
            if (modification.Name == null && !maxCount.HasValue)
                return ModEntry.FromMass(modification.Mass);
            return ModEntry.Detailed(modification.Mass, maxCount, modification.Name);
        }
    }

    /// <summary>
    /// The resolved database settings (Sage's <c>Parameters</c>): digests a FASTA and builds the
    /// fragment index.
    /// </summary>
    public sealed class DatabaseParameters
    {
        private const int MAX_PEPS_PER_CHUNK = 1 << 23;

        /// <summary>Radix bits of the fragment sort: 2^20 bins of a few hundred fragments each.</summary>
        private const int BIN_BITS = 20;

        public int BucketSize { get; set; }
        public EnzymeBuilder Enzyme { get; set; }
        public float PeptideMinMass { get; set; }
        public float PeptideMaxMass { get; set; }
        public List<Kind> IonKinds { get; set; }
        public int MinIonIndex { get; set; }
        public ResolvedModifications Modifications { get; set; }
        public int MaxVariableMods { get; set; }
        public int? MaxCombinations { get; set; }
        public string DecoyTag { get; set; }
        public bool GenerateDecoys { get; set; }
        public string Fasta { get; set; }
        public int PrefilterChunkSize { get; set; }
        public bool Prefilter { get; set; }
        public bool PrefilterLowMemory { get; set; }

        /// <summary>
        /// Picks a prefilter chunk size (proteins per chunk) that keeps each chunk's peptide
        /// count near 2^23, when none was configured.
        /// </summary>
        public void AutoCalculatePrefilterChunkSize(Fasta fasta)
        {
            if (PrefilterChunkSize != 0)
                return;
            long totalUnmodified = fasta.Digest(Enzyme.ToParameters()).Count;
            long combinationFactor = MaxVariableMods >= 63 ? long.MaxValue : 1L << MaxVariableMods;
            long modCountEstimate = SaturatingMultiply(Modifications.VariableSpecificities() + 1, combinationFactor);
            if (MaxCombinations.HasValue)
                modCountEstimate = Math.Min(modCountEstimate, MaxCombinations.Value);
            long chunkCount = SaturatingMultiply(modCountEstimate, totalUnmodified) / MAX_PEPS_PER_CHUNK;
            PrefilterChunkSize = chunkCount == 0 ? fasta.Targets.Count : (int)(fasta.Targets.Count / chunkCount);
        }

        /// <summary>
        /// Every target and decoy peptide of the database, modified forms included, sorted by
        /// mass and deduplicated.
        /// </summary>
        public List<Peptide> Digest(Fasta fasta)
        {
            var digests = fasta.Digest(Enzyme.ToParameters());
            var groups = DigestGroup.GroupDigests(digests);

            var targets = new HashSet<byte[]>(ByteSequenceComparer.INSTANCE);
            foreach (var group in groups)
            {
                if (!group.Reference.Decoy)
                    targets.Add(Encoding.ASCII.GetBytes(group.Reference.Sequence));
            }

            var mods = Modifications;
            var perGroup = new List<Peptide>[groups.Count];
            Parallel.For(0, groups.Count, i =>
            {
                var result = new List<Peptide>();
                var peptide = Peptide.FromDigestGroup(groups[i]);
                if (peptide != null)
                {
                    foreach (var form in peptide.Apply(mods.VariableMods, mods.StaticMods, mods.Registry,
                                 MaxVariableMods, MaxCombinations))
                    {
                        if (form.Monoisotopic < PeptideMinMass || form.Monoisotopic > PeptideMaxMass)
                            continue;
                        if (GenerateDecoys)
                            AddUnlessTargetSequence(result, form.Reverse(), targets);
                        AddUnlessTargetSequence(result, form, targets);
                    }
                }

                perGroup[i] = result;
            });

            var targetDecoys = new List<Peptide>(perGroup.Sum(p => p.Count));
            foreach (var peptides in perGroup)
                targetDecoys.AddRange(peptides);
            ReorderPeptides(targetDecoys);
            return targetDecoys;
        }

        /// <summary>
        /// Sorts peptides by mass (then residues and modifications) and merges identical forms:
        /// their protein lists are combined, and a form that is a target anywhere is a target.
        /// The first form in input order keeps its other fields; Sage's unstable sort keeps an
        /// arbitrary one of them.
        /// </summary>
        public static void ReorderPeptides(List<Peptide> targetDecoys)
        {
            var indexed = new IndexedPeptide[targetDecoys.Count];
            for (int i = 0; i < indexed.Length; i++)
                indexed[i] = new IndexedPeptide(targetDecoys[i], i);
            ParallelSort.Sort(indexed, new PeptideOrder());

            targetDecoys.Clear();
            foreach (var item in indexed)
            {
                var peptide = item.Peptide;
                if (targetDecoys.Count > 0)
                {
                    var keep = targetDecoys[targetDecoys.Count - 1];
                    if (peptide.Monoisotopic == keep.Monoisotopic && peptide.SameForm(keep))
                    {
                        keep.Proteins = keep.Proteins.Concat(peptide.Proteins).ToArray();
                        // Merging databases, a decoy in one may be a target in another.
                        keep.Decoy &= peptide.Decoy;
                        continue;
                    }
                }

                targetDecoys.Add(peptide);
            }

            // A protein array is shared by a peptide's forms; sort each distinct array once.
            var proteinLists = new HashSet<string[]>(ReferenceEqualityComparer.Instance);
            foreach (var peptide in targetDecoys)
            {
                if (peptide.Proteins.Length > 1)
                    proteinLists.Add(peptide.Proteins);
            }

            Parallel.ForEach(proteinLists, proteins => Array.Sort(proteins, string.CompareOrdinal));
        }

        public IndexedDatabase Build(Fasta fasta)
        {
            return BuildFromPeptides(Digest(fasta));
        }

        /// <summary>
        /// The fragment index over <paramref name="targetDecoys"/> (sorted by mass): every
        /// indexed fragment sorted by mass, cut into buckets of <see cref="BucketSize"/>, each
        /// bucket sorted by peptide (so by precursor mass), with each bucket's lowest fragment
        /// mass kept for the binary search. Fragments are neutral and singly charged: charge
        /// states are handled when spectra are scored.
        /// </summary>
        public IndexedDatabase BuildFromPeptides(List<Peptide> targetDecoys)
        {
            var peptides = targetDecoys.ToArray();
            var registry = Modifications.Registry;
            var kinds = IonKinds.ToArray();

            // Each peptide indexes the same number of ions per series, so its slots are known up front.
            var offsets = new long[peptides.Length + 1];
            for (int i = 0; i < peptides.Length; i++)
                offsets[i + 1] = offsets[i] + (long)kinds.Length * Math.Max(0, peptides[i].Length - 1 - MinIonIndex);
            var fragments = new Theoretical[offsets[peptides.Length]];
            int minIonIndex = MinIonIndex;
            Parallel.For(0, peptides.Length, idx =>
            {
                var peptide = peptides[idx];
                long slot = offsets[idx];
                int lastIndex = Math.Max(peptide.Length - 1, 0);
                foreach (var kind in kinds)
                {
                    var series = new IonSeries(peptide, kind, registry);
                    bool nTerminal = Ion.IsNTerminal(kind);
                    int ionIdx = 0;
                    while (series.MoveNext(out var ion))
                    {
                        // b1, b2, y1, y2 (for a minimum index of 2) are not used for preliminary scoring.
                        bool keep = nTerminal ? ionIdx + 1 > minIonIndex : lastIndex - ionIdx > minIonIndex;
                        if (keep)
                            fragments[slot++] = new Theoretical((uint)idx, ion.MonoisotopicMass);
                        ionIdx++;
                    }
                }
            });

            // The order of fragments of equal mass does not matter: a query finds them in whichever
            // bucket they land, and only counts matches per peptide.
            var sorted = SortByMz(fragments);

            int bucketSize = BucketSize;
            int bucketCount = (int)((sorted.LongLength + bucketSize - 1) / bucketSize);
            var minValues = new float[bucketCount];
            Parallel.For(0, bucketCount, bucket =>
            {
                long start = (long)bucket * bucketSize;
                int length = (int)Math.Min(bucketSize, sorted.LongLength - start);
                var chunk = sorted.AsSpan((int)start, length);
                // The bucket is sorted by fragment mass, so its first fragment is the lowest.
                minValues[bucket] = chunk[0].FragmentMz;
                chunk.Sort(new FragmentPeptideOrder());
            });

            return new IndexedDatabase(peptides, sorted, minValues, IonKinds.ToList(), registry, BucketSize,
                GenerateDecoys, DecoyTag);
        }

        /// <summary>
        /// Sorts fragments by mass: one parallel radix pass on the top 20 bits of the mass
        /// (Sage's f32 total order), then a parallel sort of each of those bins.
        /// </summary>
        private static Theoretical[] SortByMz(Theoretical[] fragments)
        {
            const int bins = 1 << BIN_BITS;
            int n = fragments.Length;
            if (n < 1 << 16)
            {
                fragments.AsSpan().Sort(new FragmentMzOrder());
                return fragments;
            }

            // Each part keeps a histogram of every bin, so their number is capped.
            int parts = Math.Min(Environment.ProcessorCount, 8);
            var counts = new int[parts][];
            Parallel.For(0, parts, part =>
            {
                var count = new int[bins];
                var (start, end) = PartRange(n, parts, part);
                for (int i = start; i < end; i++)
                    count[Bin(fragments[i].FragmentMz)]++;
                counts[part] = count;
            });

            var binStarts = new int[bins + 1];
            var offsets = new int[parts][];
            for (int part = 0; part < parts; part++)
                offsets[part] = new int[bins];
            int total = 0;
            for (int bin = 0; bin < bins; bin++)
            {
                binStarts[bin] = total;
                for (int part = 0; part < parts; part++)
                {
                    offsets[part][bin] = total;
                    total += counts[part][bin];
                }
            }

            binStarts[bins] = total;
            var sorted = new Theoretical[n];
            Parallel.For(0, parts, part =>
            {
                var offset = offsets[part];
                var (start, end) = PartRange(n, parts, part);
                for (int i = start; i < end; i++)
                    sorted[offset[Bin(fragments[i].FragmentMz)]++] = fragments[i];
            });
            Parallel.For(0, bins, bin =>
            {
                int length = binStarts[bin + 1] - binStarts[bin];
                if (length > 1)
                    sorted.AsSpan(binStarts[bin], length).Sort(new FragmentMzOrder());
            });
            return sorted;
        }

        private static (int Start, int End) PartRange(int n, int parts, int part)
        {
            return ((int)((long)n * part / parts), (int)((long)n * (part + 1) / parts));
        }

        /// <summary>The top bits of a float mapped to an unsigned key that orders as Rust's total_cmp.</summary>
        private static int Bin(float value)
        {
            uint bits = BitConverter.SingleToUInt32Bits(value);
            uint key = (bits & 0x80000000u) != 0 ? ~bits : bits | 0x80000000u;
            return (int)(key >> (32 - BIN_BITS));
        }

        private static void AddUnlessTargetSequence(List<Peptide> result, Peptide peptide, HashSet<byte[]> targets)
        {
            if (!peptide.Decoy || !targets.Contains(peptide.Sequence))
                result.Add(peptide);
        }

        private static long SaturatingMultiply(long a, long b)
        {
            if (a != 0 && b > long.MaxValue / a)
                return long.MaxValue;
            return a * b;
        }

        private readonly struct IndexedPeptide
        {
            public IndexedPeptide(Peptide peptide, int order)
            {
                Peptide = peptide;
                Order = order;
            }

            public Peptide Peptide { get; }
            public int Order { get; }
        }

        /// <summary>Mass, then Sage's initial sort, then input order (so the sort is deterministic).</summary>
        private readonly struct PeptideOrder : IComparer<IndexedPeptide>
        {
            public int Compare(IndexedPeptide a, IndexedPeptide b)
            {
                int cmp = a.Peptide.Monoisotopic.CompareTo(b.Peptide.Monoisotopic);
                if (cmp != 0)
                    return cmp;
                cmp = a.Peptide.InitialSortCompare(b.Peptide);
                return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
            }
        }

        private readonly struct FragmentMzOrder : IComparer<Theoretical>
        {
            public int Compare(Theoretical a, Theoretical b)
            {
                return a.FragmentMz.CompareTo(b.FragmentMz);
            }
        }

        private readonly struct FragmentPeptideOrder : IComparer<Theoretical>
        {
            public int Compare(Theoretical a, Theoretical b)
            {
                return a.PeptideIndex.CompareTo(b.PeptideIndex);
            }
        }

        private sealed class ByteSequenceComparer : IEqualityComparer<byte[]>
        {
            public static readonly ByteSequenceComparer INSTANCE = new ByteSequenceComparer();

            public bool Equals(byte[] x, byte[] y)
            {
                return x.AsSpan().SequenceEqual(y);
            }

            public int GetHashCode(byte[] obj)
            {
                var hash = new HashCode();
                hash.AddBytes(obj);
                return hash.ToHashCode();
            }
        }
    }

    /// <summary>One indexed fragment: the peptide it belongs to and its neutral mass.</summary>
    public readonly struct Theoretical
    {
        public Theoretical(uint peptideIndex, float fragmentMz)
        {
            PeptideIndex = peptideIndex;
            FragmentMz = fragmentMz;
        }

        public uint PeptideIndex { get; }
        public float FragmentMz { get; }
    }

    /// <summary>
    /// The searchable database: peptides sorted by mass and the bucketed fragment index.
    /// </summary>
    public sealed class IndexedDatabase
    {
        private readonly float[] _peptideMasses;

        public IndexedDatabase(Peptide[] peptides, Theoretical[] fragments, float[] minValues, List<Kind> ionKinds,
            Modifications modifications, int bucketSize, bool generateDecoys, string decoyTag)
        {
            Peptides = peptides;
            Fragments = fragments;
            MinValues = minValues;
            IonKinds = ionKinds;
            Modifications = modifications;
            BucketSize = bucketSize;
            GenerateDecoys = generateDecoys;
            DecoyTag = decoyTag;
            _peptideMasses = peptides.Select(p => p.Monoisotopic).ToArray();
        }

        public Peptide[] Peptides { get; }
        public Theoretical[] Fragments { get; }

        /// <summary>The lowest fragment mass of each bucket.</summary>
        public float[] MinValues { get; }

        public List<Kind> IonKinds { get; }
        public Modifications Modifications { get; }
        public int BucketSize { get; }
        public bool GenerateDecoys { get; }
        public string DecoyTag { get; }

        public int Size => Fragments.Length;

        public Peptide this[uint index] => Peptides[index];

        /// <summary>
        /// A query for one precursor mass: every fragment it returns belongs to a peptide within
        /// <paramref name="precursorTol"/> and lies within <paramref name="fragmentTol"/>.
        /// </summary>
        public IndexedQuery Query(float precursorMass, Tolerance precursorTol, Tolerance fragmentTol)
        {
            var (precursorLo, precursorHi) = precursorTol.Bounds(precursorMass);
            var (preIdxLo, preIdxHi) = BinarySearch.Slice(_peptideMasses, precursorLo, precursorHi);
            return new IndexedQuery(this, precursorMass, precursorTol, fragmentTol, preIdxLo, preIdxHi);
        }

        internal float PeptideMass(uint index)
        {
            return _peptideMasses[index];
        }
    }

    /// <summary>Receives the fragments a page search finds.</summary>
    public interface IFragmentVisitor
    {
        void Visit(in Theoretical fragment);
    }

    /// <summary>A fragment index query for one precursor mass. See <see cref="IndexedDatabase.Query"/>.</summary>
    public readonly struct IndexedQuery
    {
        private readonly IndexedDatabase _db;
        private readonly float _precursorMass;
        private readonly Tolerance _precursorTol;
        private readonly Tolerance _fragmentTol;

        public IndexedQuery(IndexedDatabase db, float precursorMass, Tolerance precursorTol, Tolerance fragmentTol,
            int preIdxLo, int preIdxHi)
        {
            _db = db;
            _precursorMass = precursorMass;
            _precursorTol = precursorTol;
            _fragmentTol = fragmentTol;
            PreIdxLo = preIdxLo;
            PreIdxHi = preIdxHi;
        }

        /// <summary>The first candidate peptide index, possibly just outside the precursor tolerance.</summary>
        public int PreIdxLo { get; }

        /// <summary>The last candidate peptide index, possibly just outside the precursor tolerance.</summary>
        public int PreIdxHi { get; }

        /// <summary>
        /// Passes every fragment within the fragment tolerance of <paramref name="mass"/> whose
        /// peptide is within the precursor tolerance to <paramref name="visitor"/>.
        /// </summary>
        public void PageSearch<TVisitor>(float mass, ref TVisitor visitor) where TVisitor : struct, IFragmentVisitor
        {
            var (fragmentLo, fragmentHi) = _fragmentTol.Bounds(mass);
            var (precursorLo, precursorHi) = _precursorTol.Bounds(_precursorMass);
            var (leftPage, rightPage) = BinarySearch.Slice(_db.MinValues, fragmentLo, fragmentHi);
            var fragments = _db.Fragments;
            uint lo = (uint)PreIdxLo;
            uint hi = (uint)PreIdxHi;
            int bucketSize = _db.BucketSize;

            // Pages must not be crossed: peptide indices are sorted only within a page.
            for (int page = leftPage; page < rightPage; page++)
            {
                int left = page * bucketSize;
                int right = Math.Min((page + 1) * bucketSize, fragments.Length);
                var slice = new ReadOnlySpan<Theoretical>(fragments, left, right - left);
                var (innerLeft, innerRight) = PeptideRange(slice, lo, hi);
                for (int i = innerLeft; i < innerRight; i++)
                {
                    ref readonly var frag = ref slice[i];
                    // Fragments strictly inside the peptide range are within the precursor
                    // tolerance; only the two edge peptides need their mass checked.
                    uint pi = frag.PeptideIndex;
                    if ((pi > lo || (pi == lo && _db.PeptideMass(pi) >= precursorLo)) &&
                        (pi < hi || (pi == hi && _db.PeptideMass(pi) <= precursorHi)) &&
                        frag.FragmentMz >= fragmentLo && frag.FragmentMz <= fragmentHi)
                    {
                        visitor.Visit(frag);
                    }
                }
            }
        }

        /// <summary>The same query with another fragment tolerance (the precursor range is kept).</summary>
        public IndexedQuery WithFragmentTolerance(Tolerance fragmentTol)
        {
            return new IndexedQuery(_db, _precursorMass, _precursorTol, fragmentTol, PreIdxLo, PreIdxHi);
        }

        /// <summary>Every fragment <see cref="PageSearch{TVisitor}"/> finds, for tests and diagnostics.</summary>
        public List<Theoretical> PageSearch(float mass)
        {
            var collector = new FragmentCollector(new List<Theoretical>());
            PageSearch(mass, ref collector);
            return collector.Fragments;
        }

        /// <summary><see cref="BinarySearch.Slice{T}"/> over a page's peptide indices.</summary>
        private static (int Left, int Right) PeptideRange(ReadOnlySpan<Theoretical> slice, uint low, uint high)
        {
            int lo = 0, hi = slice.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (slice[mid].PeptideIndex < low)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            int left = Math.Max(lo - 1, 0);
            lo = left;
            hi = slice.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (slice[mid].PeptideIndex <= high)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            return (left, lo);
        }

        private readonly struct FragmentCollector : IFragmentVisitor
        {
            public FragmentCollector(List<Theoretical> fragments)
            {
                Fragments = fragments;
            }

            public List<Theoretical> Fragments { get; }

            public void Visit(in Theoretical fragment)
            {
                Fragments.Add(fragment);
            }
        }
    }
}

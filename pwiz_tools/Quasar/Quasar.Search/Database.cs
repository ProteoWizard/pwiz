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
using System.Threading.Tasks;

namespace pwiz.Quasar.Search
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

        /// <summary>
        /// The ion series the fragment index holds, when they differ from <see cref="IonKinds"/>
        /// (which full scoring always uses): y only, for example, on raw DIA scans.
        /// </summary>
        public List<Kind> IndexIonKinds { get; set; }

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
                throw new SageConfigException(QuasarSearchResources.Config_FastaRequired);
            return new DatabaseParameters
            {
                BucketSize = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(BucketSize ?? 8192, 1)),
                Modifications = ResolvedModifications.Create(
                    StaticMods ?? new Dictionary<ModificationSpecificity, ModEntry>(),
                    VariableMods ?? new Dictionary<ModificationSpecificity, List<ModEntry>>()),
                PeptideMinMass = PeptideMinMass ?? 500.0f,
                PeptideMaxMass = PeptideMaxMass ?? 5000.0f,
                IonKinds = IonKinds ?? new List<Kind> { Kind.b, Kind.y },
                IndexIonKinds = IndexIonKinds ?? IonKinds ?? new List<Kind> { Kind.b, Kind.y },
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
                    throw new SageConfigException(string.Format(QuasarSearchResources.Modifications_StaticMaxCount, staticMod.Key));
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

        /// <summary>Digest groups per parallel work item when the peptides are made.</summary>
        private const int GROUPS_PER_CHUNK = 1 << 12;

        public int BucketSize { get; set; }
        public EnzymeBuilder Enzyme { get; set; }
        public float PeptideMinMass { get; set; }
        public float PeptideMaxMass { get; set; }
        public List<Kind> IonKinds { get; set; }

        /// <summary>The ion series indexed (<see cref="IonKinds"/> unless the configuration's index_ion_kinds says otherwise).</summary>
        public List<Kind> IndexIonKinds { get; set; }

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
            long totalUnmodified = fasta.DigestRecords(Enzyme.ToParameters()).Length;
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
        public Peptide[] Digest(Fasta fasta)
        {
            // The forms are made in a method of their own, so that what it holds while making
            // them is garbage before they are sorted.
            return Reorder(TargetDecoyForms(fasta));
        }

        /// <summary>
        /// Sorts peptides by mass (then residues and modifications) and merges identical forms:
        /// their protein lists are combined, and a form that is a target anywhere is a target.
        /// The first form in input order keeps its other fields; Sage's unstable sort keeps an
        /// arbitrary one of them.
        /// </summary>
        public static void ReorderPeptides(List<Peptide> targetDecoys)
        {
            var reordered = Reorder(targetDecoys.ToArray());
            targetDecoys.Clear();
            targetDecoys.AddRange(reordered);

            // A protein array is shared by a peptide's forms; sort each distinct array once.
            // (Reorder sorts the lists it merges; this sorts lists that came in unsorted.)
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
        /// states are handled when spectra are scored. An array of peptides becomes the
        /// database's own, not a copy.
        /// </summary>
        public IndexedDatabase BuildFromPeptides(IReadOnlyList<Peptide> targetDecoys)
        {
            var peptides = targetDecoys as Peptide[] ?? targetDecoys.ToArray();
            var registry = Modifications.Registry;
            var fragments = FragmentGenerator.Generate(peptides, (IndexIonKinds ?? IonKinds).ToArray(), registry, MinIonIndex);

            int bucketSize = BucketSize;
            int bucketCount = (int)((fragments.LongLength + bucketSize - 1) / bucketSize);
            var minValues = new float[bucketCount];
            Parallel.For(0, bucketCount, bucket =>
            {
                long start = (long)bucket * bucketSize;
                int length = (int)Math.Min(bucketSize, fragments.LongLength - start);
                var chunk = fragments.AsSpan((int)start, length);
                // The bucket is sorted by fragment mass, so its first fragment is the lowest.
                minValues[bucket] = chunk[0].FragmentMz;
                FragmentGenerator.SortByPeptide(chunk);
            });

            return new IndexedDatabase(peptides, fragments, minValues, IonKinds.ToList(), registry, BucketSize,
                GenerateDecoys, DecoyTag);
        }

        /// <summary>
        /// <see cref="ReorderPeptides"/> into a new array, sorting the protein lists it merges.
        /// The sort moves 8-byte keys (mass and input position) and looks at the peptides only
        /// for keys of equal mass.
        /// </summary>
        internal static Peptide[] Reorder(Peptide[] targetDecoys)
        {
            var keys = new PeptideKey[targetDecoys.Length];
            Parallel.For(0, keys.Length, i => keys[i] = new PeptideKey(targetDecoys[i].Monoisotopic, i));
            ParallelSort.Sort(keys, new PeptideKeyOrder(targetDecoys));

            // The kept peptides' keys are moved to the front, so the result is allocated at its size.
            int count = 0;
            bool merged = false;
            for (int k = 0; k < keys.Length; k++)
            {
                var peptide = targetDecoys[keys[k].Order];
                if (count > 0)
                {
                    var keep = targetDecoys[keys[count - 1].Order];
                    if (peptide.Monoisotopic == keep.Monoisotopic && peptide.SameForm(keep))
                    {
                        keep.Proteins = keep.Proteins.Concat(peptide.Proteins).ToArray();
                        // Merging databases, a decoy in one may be a target in another.
                        keep.Decoy &= peptide.Decoy;
                        // The same residues in another place (position) of a protein: the most specific counts.
                        if (peptide.Specificity < keep.Specificity)
                            keep.Specificity = peptide.Specificity;
                        merged = true;
                        continue;
                    }

                    if (merged)
                        SortProteins(keep);
                }

                keys[count++] = keys[k];
                merged = false;
            }

            if (merged)
                SortProteins(targetDecoys[keys[count - 1].Order]);
            var kept = new Peptide[count];
            Parallel.For(0, count, i => kept[i] = targetDecoys[keys[i].Order]);
            return kept;
        }

        /// <summary>
        /// Every target and decoy form of the database's peptides, in digest group order, before
        /// identical forms are merged. The digests are grouped as
        /// <see cref="DigestGroup.GroupDigests"/> groups them and each group made into a peptide as
        /// <see cref="Peptide.FromDigestGroup"/> makes it, but from compact records rather than
        /// objects, which a semi-enzymatic database has tens of millions of.
        /// </summary>
        private Peptide[] TargetDecoyForms(Fasta fasta)
        {
            var proteins = fasta.Targets;
            var sequences = proteins.Select(p => p.Sequence).ToArray();
            var records = fasta.DigestRecords(Enzyme.ToParameters());
            ParallelSort.Sort(records, new RecordGroupOrder(sequences));
            var groupStarts = GroupStarts(records, sequences);
            int groupCount = groupStarts.Length - 1;

            // The residues of each group's peptide (null when Sage cannot weigh one) are made with its
            // forms, so the forms lie next to the residues they share, as the search reads them.
            var residues = new byte[groupCount][];
            var mods = Modifications;
            int chunkCount = (groupCount + GROUPS_PER_CHUNK - 1) / GROUPS_PER_CHUNK;
            var perChunk = new List<Peptide>[chunkCount];
            Parallel.For(0, chunkCount, chunk =>
            {
                var result = new List<Peptide>();
                int end = Math.Min((chunk + 1) * GROUPS_PER_CHUNK, groupCount);
                for (int g = chunk * GROUPS_PER_CHUNK; g < end; g++)
                {
                    residues[g] = Peptide.Residues(Residues(records[groupStarts[g]], sequences));
                    if (residues[g] == null)
                        continue;
                    var peptide = GroupPeptide(records, groupStarts[g], groupStarts[g + 1], residues[g], proteins);
                    foreach (var form in peptide.Apply(mods.VariableMods, mods.StaticMods, mods.Registry,
                                 MaxVariableMods, MaxCombinations))
                    {
                        if (form.Monoisotopic < PeptideMinMass || form.Monoisotopic > PeptideMaxMass)
                            continue;
                        if (GenerateDecoys)
                            result.Add(form.Reverse());
                        result.Add(form);
                    }
                }

                perChunk[chunk] = result;
            });

            // A decoy may not have a target's sequence; every target group's is known only now.
            var targets = new HashSet<byte[]>(groupCount, ByteSequenceComparer.INSTANCE);
            for (int g = 0; g < groupCount; g++)
            {
                if (residues[g] != null && !records[groupStarts[g]].Decoy)
                    targets.Add(residues[g]);
            }

            Parallel.ForEach(perChunk, peptides => peptides.RemoveAll(p => p.Decoy && targets.Contains(p.Sequence)));

            var targetDecoys = new Peptide[perChunk.Sum(p => (long)p.Count)];
            int next = 0;
            foreach (var peptides in perChunk)
            {
                peptides.CopyTo(targetDecoys, next);
                next += peptides.Count;
            }

            return targetDecoys;
        }

        /// <summary>The first index of each run of records with equal position, decoy status and residues, then the record count.</summary>
        private static int[] GroupStarts(DigestRecord[] records, string[] sequences)
        {
            // Counted first, so the array is allocated once at its size.
            int count = 0;
            for (int i = 0; i < records.Length; i++)
                count += IsGroupStart(records, i, sequences) ? 1 : 0;

            var starts = new int[count + 1];
            int next = 0;
            for (int i = 0; i < records.Length; i++)
            {
                if (IsGroupStart(records, i, sequences))
                    starts[next++] = i;
            }

            starts[count] = records.Length;
            return starts;
        }

        /// <summary>True if record <paramref name="i"/> differs from the one before in position, decoy status or residues.</summary>
        private static bool IsGroupStart(DigestRecord[] records, int i, string[] sequences)
        {
            if (i == 0)
                return true;
            var a = records[i - 1];
            var b = records[i];
            return a.Position != b.Position || a.Decoy != b.Decoy ||
                   !Residues(a, sequences).SequenceEqual(Residues(b, sequences));
        }

        private static ReadOnlySpan<char> Residues(DigestRecord record, string[] sequences)
        {
            return sequences[record.Protein].AsSpan(record.Start, record.Length);
        }

        /// <summary>
        /// The unmodified peptide of the group of records [<paramref name="start"/>,
        /// <paramref name="end"/>): the first record's fields and every record's protein, sorted.
        /// </summary>
        private static Peptide GroupPeptide(DigestRecord[] records, int start, int end, byte[] residues,
            IReadOnlyList<FastaEntry> proteins)
        {
            var reference = records[start];
            var accessions = new string[end - start];
            for (int i = start; i < end; i++)
                accessions[i - start] = proteins[records[i].Protein].Accession;
            if (accessions.Length > 1)
                Array.Sort(accessions, string.CompareOrdinal);
            var peptide = Peptide.Unmodified(residues);
            peptide.Decoy = reference.Decoy;
            peptide.Position = reference.Position;
            peptide.MissedCleavages = reference.MissedCleavages;
            peptide.SemiEnzymatic = reference.SemiEnzymatic;
            var specificity = reference.Specificity;
            for (int i = start + 1; i < end; i++)
            {
                if (records[i].Specificity < specificity)
                    specificity = records[i].Specificity;
            }
            peptide.Specificity = specificity;
            peptide.Proteins = accessions;
            return peptide;
        }

        private static void SortProteins(Peptide peptide)
        {
            Array.Sort(peptide.Proteins, string.CompareOrdinal);
        }

        private static long SaturatingMultiply(long a, long b)
        {
            if (a != 0 && b > long.MaxValue / a)
                return long.MaxValue;
            return a * b;
        }

        /// <summary>
        /// Position, decoy, residues, then protein: <see cref="DigestGroup.GroupDigests"/>'s
        /// order. A protein yields each sequence once, so the protein is its input order.
        /// </summary>
        private readonly struct RecordGroupOrder : IComparer<DigestRecord>
        {
            private readonly string[] _sequences;

            public RecordGroupOrder(string[] sequences)
            {
                _sequences = sequences;
            }

            public int Compare(DigestRecord a, DigestRecord b)
            {
                int cmp = ((int)a.Position).CompareTo((int)b.Position);
                if (cmp != 0)
                    return cmp;
                cmp = a.Decoy.CompareTo(b.Decoy);
                if (cmp != 0)
                    return cmp;
                cmp = Residues(a, _sequences).SequenceCompareTo(Residues(b, _sequences));
                return cmp != 0 ? cmp : a.Protein.CompareTo(b.Protein);
            }
        }

        /// <summary>A peptide's mass and its position in the input.</summary>
        private readonly struct PeptideKey
        {
            public PeptideKey(float mass, int order)
            {
                Mass = mass;
                Order = order;
            }

            public float Mass { get; }
            public int Order { get; }
        }

        /// <summary>Mass, then Sage's initial sort, then input order (so the sort is deterministic).</summary>
        private readonly struct PeptideKeyOrder : IComparer<PeptideKey>
        {
            private readonly Peptide[] _peptides;

            public PeptideKeyOrder(Peptide[] peptides)
            {
                _peptides = peptides;
            }

            public int Compare(PeptideKey a, PeptideKey b)
            {
                int cmp = a.Mass.CompareTo(b.Mass);
                if (cmp != 0)
                    return cmp;
                cmp = _peptides[a.Order].InitialSortCompare(_peptides[b.Order]);
                return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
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
            var masses = new float[peptides.Length];
            Parallel.For(0, masses.Length, i => masses[i] = peptides[i].Monoisotopic);
            _peptideMasses = masses;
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

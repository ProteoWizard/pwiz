/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), crates/sage/src/enzyme.rs,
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
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;

namespace pwiz.Quasar.Search
{
    /// <summary>Where a peptide sits in its protein. The order is Sage's (it sorts on it).</summary>
    public enum Position
    {
        n_term,
        c_term,
        full,
        @internal
    }

    /// <summary>
    /// Which of a peptide's termini the enzyme explains (not in Sage). A terminus is specific when
    /// the enzyme cuts there or it is the protein's own terminus; an N-terminus right after the
    /// protein's initial Met is specific too. A peptide in several proteins (or places) takes its
    /// most specific occurrence, and a decoy its target's. The order is from most to least
    /// specific; a non-specific digest (no enzyme) makes every peptide <see cref="nonspecific"/>.
    /// </summary>
    public enum Specificity : byte
    {
        /// <summary>Both termini specific: a fully enzymatic peptide.</summary>
        full,

        /// <summary>The C-terminus specific, the N-terminus not (a semi-specific peptide).</summary>
        c_term_only,

        /// <summary>The N-terminus specific, the C-terminus not (a semi-specific peptide).</summary>
        n_term_only,

        /// <summary>Neither terminus specific.</summary>
        nonspecific
    }

    /// <summary>
    /// One enzymatic peptide of one protein. Two digests are equal when their sequences and
    /// positions are, whatever their decoy status, as in Sage.
    /// </summary>
    public sealed class Digest : IEquatable<Digest>
    {
        public Digest(string sequence, string protein = @"", Position position = Position.@internal,
            int missedCleavages = 0, bool semiEnzymatic = false, bool decoy = false, Specificity specificity = Specificity.full)
        {
            Sequence = sequence;
            Protein = protein;
            Position = position;
            MissedCleavages = missedCleavages;
            SemiEnzymatic = semiEnzymatic;
            Decoy = decoy;
            Specificity = specificity;
        }

        public bool Decoy { get; set; }
        public bool SemiEnzymatic { get; }
        public Specificity Specificity { get; }
        public string Sequence { get; }
        public string Protein { get; }
        public int MissedCleavages { get; }
        public Position Position { get; }

        /// <summary>
        /// An internal decoy: the sequence reversed, then its first and last residues swapped back,
        /// so the termini (and the cleavage residue) stay where they were. A decoy is returned as is.
        /// </summary>
        public Digest Reverse()
        {
            if (Decoy)
                return this;
            var sequence = Sequence.ToCharArray();
            Array.Reverse(sequence);
            int n = Math.Max(sequence.Length - 1, 0);
            (sequence[0], sequence[n]) = (sequence[n], sequence[0]);
            return new Digest(new string(sequence), Protein, Position, MissedCleavages, SemiEnzymatic, true, Specificity);
        }

        public bool Equals(Digest other)
        {
            return other != null && Sequence == other.Sequence && Position == other.Position;
        }

        public override bool Equals(object obj)
        {
            return obj is Digest other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Sequence, Position);
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, @"{0} ({1}, {2})", Sequence, Protein, Position);
        }
    }

    /// <summary>Equal digests from several proteins: one reference digest and every protein it occurs in.</summary>
    public sealed class DigestGroup
    {
        public DigestGroup(Digest reference, List<string> proteins)
        {
            Reference = reference;
            Proteins = proteins;
            Specificity = reference.Specificity;
        }

        public Digest Reference { get; }
        public List<string> Proteins { get; }

        /// <summary>The most specific of the group's digests (not only the reference's).</summary>
        public Specificity Specificity { get; private set; }

        /// <summary>
        /// Groups digests by (position, decoy, sequence). Sage sorts with an unstable sort, so its
        /// choice of reference among a group's digests is arbitrary when they differ in missed
        /// cleavages or semi-enzymatic status (possible only in semi-enzymatic digests); this port
        /// sorts stably and takes the first in input order.
        /// </summary>
        public static List<DigestGroup> GroupDigests(List<Digest> digests)
        {
            var groups = new List<DigestGroup>();
            if (digests.Count == 0)
                return groups;
            var sorted = new IndexedDigest[digests.Count];
            for (int i = 0; i < sorted.Length; i++)
                sorted[i] = new IndexedDigest(digests[i], i);
            ParallelSort.Sort(sorted, new GroupOrder());
            var current = new DigestGroup(sorted[0].Digest, new List<string>());
            foreach (var item in sorted)
            {
                var digest = item.Digest;
                if (digest.Decoy == current.Reference.Decoy && digest.Position == current.Reference.Position &&
                    digest.Sequence == current.Reference.Sequence)
                {
                    current.Proteins.Add(digest.Protein);
                    if (digest.Specificity < current.Specificity)
                        current.Specificity = digest.Specificity;
                }
                else
                {
                    current.Proteins.Sort(string.CompareOrdinal);
                    groups.Add(current);
                    current = new DigestGroup(digest, new List<string> { digest.Protein });
                }
            }

            current.Proteins.Sort(string.CompareOrdinal);
            groups.Add(current);
            return groups;
        }

        private readonly struct IndexedDigest
        {
            public IndexedDigest(Digest digest, int order)
            {
                Digest = digest;
                Order = order;
            }

            public Digest Digest { get; }
            public int Order { get; }
        }

        /// <summary>Position, decoy, sequence, then input order: a stable sort on Sage's key.</summary>
        private readonly struct GroupOrder : IComparer<IndexedDigest>
        {
            public int Compare(IndexedDigest a, IndexedDigest b)
            {
                // Compared as integers: Enum.CompareTo boxes both values.
                int cmp = ((int)a.Digest.Position).CompareTo((int)b.Digest.Position);
                if (cmp != 0)
                    return cmp;
                cmp = a.Digest.Decoy.CompareTo(b.Digest.Decoy);
                if (cmp != 0)
                    return cmp;
                cmp = string.CompareOrdinal(a.Digest.Sequence, b.Digest.Sequence);
                return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
            }
        }
    }

    /// <summary>A cleavage rule: residues to cut at, residues that block a cut, and on which side.</summary>
    public sealed class Enzyme
    {
        private readonly bool[] _cleave;
        private readonly bool _endOnly;

        private Enzyme(bool[] cleave, bool endOnly, bool[] skipSuffix, bool cTerminal, bool semiEnzymatic)
        {
            _cleave = cleave;
            _endOnly = endOnly;
            SkipSuffix = skipSuffix;
            CTerminal = cTerminal;
            SemiEnzymatic = semiEnzymatic;
        }

        /// <summary>
        /// The enzyme cutting at <paramref name="cleave"/> (residues, or "$" for no cleavage at all)
        /// unless the next residue is one of <paramref name="skipSuffix"/>; null for an empty
        /// <paramref name="cleave"/>, which means a non-specific digest.
        /// </summary>
        public static Enzyme Create(string cleave, string skipSuffix, bool cTerminal, bool semiEnzymatic)
        {
            if (!(cleave.All(Mass.IsValidResidue) || cleave == @"$"))
                throw new ArgumentException(string.Format(QuasarSearchResources.Enzyme_InvalidCleave, cleave), nameof(cleave));
            if (!skipSuffix.All(Mass.IsValidResidue))
                throw new ArgumentException(string.Format(QuasarSearchResources.Enzyme_InvalidRestrict, skipSuffix), nameof(skipSuffix));

            if (cleave.Length == 0)
                return null;
            if (cleave == @"$")
            {
                // Cleaving only at the end must cut C-terminally and never semi-enzymatically.
                return new Enzyme(new bool[26], true, new bool[26], true, false);
            }

            var cleaveAt = new bool[26];
            foreach (char aa in cleave)
                cleaveAt[aa - 'A'] = true;
            var skip = new bool[26];
            foreach (char aa in skipSuffix)
                skip[aa - 'A'] = true;
            return new Enzyme(cleaveAt, false, skip, cTerminal, semiEnzymatic);
        }

        /// <summary>Residues that block a cleavage when they follow the cleavage site.</summary>
        public bool[] SkipSuffix { get; }

        public bool CTerminal { get; }
        public bool SemiEnzymatic { get; }

        /// <summary>The fully cleaved pieces of <paramref name="sequence"/>, as ranges, in order.</summary>
        public List<DigestSite> CleavageSites(string sequence)
        {
            var sites = new List<DigestSite>();
            int left = 0;
            if (_endOnly)
            {
                // Sage's "$" pattern matches once, at the end of the sequence.
                sites.Add(new DigestSite(0, sequence.Length, 0, false));
                left = sequence.Length;
            }
            else
            {
                for (int i = 0; i < sequence.Length; i++)
                {
                    if (!IsCleaveResidue(sequence[i]))
                        continue;
                    int right = CTerminal ? i + 1 : i;
                    if (right < sequence.Length && IsSkipResidue(sequence[right]))
                        continue;
                    sites.Add(new DigestSite(left, right, 0, false));
                    left = right;
                }
            }

            sites.Add(new DigestSite(left, sequence.Length, 0, false));
            return sites;
        }

        /// <summary>
        /// True when the enzyme cuts <paramref name="sequence"/> between residues
        /// <paramref name="boundary"/> - 1 and <paramref name="boundary"/>, as
        /// <see cref="CleavageSites"/> cuts; never at either end of the sequence.
        /// </summary>
        public bool CutsAt(string sequence, int boundary)
        {
            if (_endOnly || boundary <= 0 || boundary >= sequence.Length)
                return false;
            int residue = CTerminal ? boundary - 1 : boundary;
            return IsCleaveResidue(sequence[residue]) && !IsSkipResidue(sequence[boundary]);
        }

        private bool IsCleaveResidue(char aa)
        {
            return aa >= 'A' && aa <= 'Z' && _cleave[aa - 'A'];
        }

        private bool IsSkipResidue(char aa)
        {
            return aa >= 'A' && aa <= 'Z' && SkipSuffix[aa - 'A'];
        }
    }

    /// <summary>A range of a protein sequence that may become a peptide.</summary>
    public readonly struct DigestSite
    {
        public DigestSite(int start, int end, int missedCleavages, bool semiEnzymatic)
        {
            Start = start;
            End = end;
            MissedCleavages = missedCleavages;
            SemiEnzymatic = semiEnzymatic;
        }

        /// <summary>Inclusive start of the range.</summary>
        public int Start { get; }

        /// <summary>Exclusive end of the range.</summary>
        public int End { get; }

        public int MissedCleavages { get; }
        public bool SemiEnzymatic { get; }
    }

    /// <summary>A digestion: the enzyme (null for non-specific), missed cleavages and length limits.</summary>
    public sealed class EnzymeParameters
    {
        public EnzymeParameters(Enzyme enzyme, int missedCleavages, int minLen, int maxLen)
        {
            Enzyme = enzyme;
            MissedCleavages = missedCleavages;
            MinLen = minLen;
            MaxLen = maxLen;
        }

        /// <summary>The enzyme, or null for a non-specific digest.</summary>
        public Enzyme Enzyme { get; }

        public int MissedCleavages { get; }

        /// <summary>Inclusive.</summary>
        public int MinLen { get; }

        /// <summary>Inclusive.</summary>
        public int MaxLen { get; }

        public List<DigestSite> CleavageSites(string sequence)
        {
            if (Enzyme != null)
                return Enzyme.CleavageSites(sequence);

            // A non-specific digest: every substring of an allowed length. Lengths past the end of
            // the sequence produce one out-of-range site each in Sage, which the digest then skips.
            var sites = new List<DigestSite>();
            for (int len = MinLen; len <= MaxLen; len++)
            {
                for (int i = 0; i <= Math.Max(sequence.Length - len, 0); i++)
                    sites.Add(new DigestSite(i, i + len, 0, false));
                if (len >= sequence.Length)
                    break;
            }

            return sites;
        }

        /// <summary>
        /// Digests one protein. Each peptide sequence is reported once per protein, from the first
        /// site that yields it: fully cleaved sites, then those with 1, 2, ... missed cleavages,
        /// then the semi-enzymatic pieces of each.
        /// </summary>
        public List<Digest> Digest(string sequence, string protein)
        {
            var digests = new List<Digest>();
            foreach (var site in PeptideSites(sequence))
            {
                digests.Add(new Digest(sequence.Substring(site.Start, site.End - site.Start), protein,
                    PositionOf(site, sequence.Length), site.MissedCleavages, site.SemiEnzymatic, false,
                    SpecificityOf(sequence, site)));
            }

            return digests;
        }

        /// <summary>
        /// The sites of <paramref name="sequence"/> that <see cref="Digest"/> makes peptides of, in
        /// the same order, without cutting the peptides out.
        /// </summary>
        internal List<DigestSite> PeptideSites(string sequence)
        {
            int n = sequence.Length;
            var sites = CleavageSites(sequence);
            // Missed cleavages with a non-specific digest make no sense.
            int missedCleavages = Enzyme == null ? 0 : MissedCleavages;
            if (missedCleavages > 0)
                AddMissedCleavageSites(sites, missedCleavages);
            if (Enzyme != null && Enzyme.SemiEnzymatic)
                AddSemiEnzymaticSites(sites);

            // Peptides already digested from this sequence: a peptide can occur more than once.
            var peptides = new List<DigestSite>();
            var seen = new HashSet<DigestSite>(new SiteResiduesComparer(sequence));
            foreach (var site in sites)
            {
                int start = site.Start;
                int end = site.End;
                if (end > n || start > end)
                    continue;
                int len = end - start;
                if (len < MinLen || len > MaxLen || len == 0)
                    continue;
                if (seen.Add(site))
                    peptides.Add(site);
            }

            return peptides;
        }

        /// <summary>Which termini of <paramref name="site"/> the enzyme explains (<see cref="Specificity"/>).</summary>
        public Specificity SpecificityOf(string sequence, DigestSite site)
        {
            if (Enzyme == null)
                return Specificity.nonspecific;
            bool nTerm = site.Start == 0 || (site.Start == 1 && sequence[0] == 'M') || Enzyme.CutsAt(sequence, site.Start);
            bool cTerm = site.End == sequence.Length || Enzyme.CutsAt(sequence, site.End);
            if (nTerm)
                return cTerm ? Specificity.full : Specificity.n_term_only;
            return cTerm ? Specificity.c_term_only : Specificity.nonspecific;
        }

        /// <summary>Where a site of a sequence of <paramref name="length"/> residues sits in it.</summary>
        internal static Position PositionOf(DigestSite site, int length)
        {
            return site.Start == 0
                ? (site.End == length ? Position.full : Position.n_term)
                : (site.End == length ? Position.c_term : Position.@internal);
        }

        private static void AddMissedCleavageSites(List<DigestSite> sites, int missedCleavages)
        {
            var added = new List<DigestSite>();
            int count = sites.Count;
            for (int cleavage = 1; cleavage <= 1 + missedCleavages; cleavage++)
            {
                for (int i = 0; i + cleavage <= count; i++)
                    added.Add(new DigestSite(sites[i].Start, sites[i + cleavage - 1].End, cleavage - 1, false));
            }

            sites.AddRange(added);
        }

        private static void AddSemiEnzymaticSites(List<DigestSite> sites)
        {
            // Missed cleavages should be split across the pieces, but Sage relies on generating
            // missed cleavages in ascending order and on dropping peptides already seen.
            var added = new List<DigestSite>();
            foreach (var site in sites)
            {
                for (int cut = site.Start; cut < site.End; cut++)
                {
                    added.Add(new DigestSite(site.Start, cut, site.MissedCleavages, true));
                    added.Add(new DigestSite(cut, site.End, site.MissedCleavages, true));
                }
            }

            sites.AddRange(added);
        }

        /// <summary>Sites are equal when their residues are, wherever they are in the sequence.</summary>
        private sealed class SiteResiduesComparer : IEqualityComparer<DigestSite>
        {
            private readonly string _sequence;

            public SiteResiduesComparer(string sequence)
            {
                _sequence = sequence;
            }

            public bool Equals(DigestSite x, DigestSite y)
            {
                return Residues(x).SequenceEqual(Residues(y));
            }

            public int GetHashCode(DigestSite site)
            {
                return string.GetHashCode(Residues(site));
            }

            private ReadOnlySpan<char> Residues(DigestSite site)
            {
                return _sequence.AsSpan(site.Start, site.End - site.Start);
            }
        }
    }

    /// <summary>
    /// One enzymatic peptide of one protein as a range of the protein's sequence: the compact
    /// form of a <see cref="Digest"/> that the database build sorts and groups, with no string
    /// per peptide. Laid out by the runtime, which packs it into 20 bytes.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly struct DigestRecord
    {
        private readonly byte _position;

        public DigestRecord(int protein, DigestSite site, Position position, bool decoy, Specificity specificity)
        {
            Protein = protein;
            Start = site.Start;
            Length = site.End - site.Start;
            MissedCleavages = site.MissedCleavages;
            _position = (byte)position;
            SemiEnzymatic = site.SemiEnzymatic;
            Decoy = decoy;
            Specificity = specificity;
        }

        /// <summary>The protein's index in the FASTA.</summary>
        public int Protein { get; }

        /// <summary>The first residue, in the protein's sequence.</summary>
        public int Start { get; }

        public int Length { get; }
        public int MissedCleavages { get; }
        public Position Position => (Position)_position;
        public bool SemiEnzymatic { get; }
        public bool Decoy { get; }
        public Specificity Specificity { get; }
    }
}

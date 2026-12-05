/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), crates/sage/src/peptide.rs,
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
using System.Text;

namespace pwiz.Quasar.Search
{
    /// <summary>A variable modification to enumerate: where, which, and how many per peptide (null for no limit).</summary>
    public readonly struct VariableMod
    {
        public VariableMod(ModificationSpecificity specificity, ModId id, int? maxCount)
        {
            Specificity = specificity;
            Id = id;
            MaxCount = maxCount;
        }

        public ModificationSpecificity Specificity { get; }
        public ModId Id { get; }
        public int? MaxCount { get; }
    }

    /// <summary>A static modification: every matching site carries it.</summary>
    public readonly struct StaticMod
    {
        public StaticMod(ModificationSpecificity specificity, ModId id)
        {
            Specificity = specificity;
            Id = id;
        }

        public ModificationSpecificity Specificity { get; }
        public ModId Id { get; }
    }

    /// <summary>
    /// A (possibly modified) peptide of the search space. The residue array is shared between a
    /// peptide's modified forms, and an unmodified peptide's modification array between every
    /// unmodified peptide of its length, so neither may be changed; the protein list is
    /// replaced, not changed, when peptides are merged.
    /// </summary>
    public sealed class Peptide
    {
        /// <summary>Peptides up to this long share the modification array of their length when unmodified.</summary>
        private const int MAX_SHARED_LENGTH = 127;

        /// <summary>
        /// The modification arrays of unmodified peptides, by length: nearly half of a tryptic
        /// database's peptides carry no modification at all.
        /// </summary>
        private static readonly ModId[][] UNMODIFIED_SITES = Enumerable.Range(0, MAX_SHARED_LENGTH + 1)
            .Select(length => new ModId[length]).ToArray();

        public Peptide(byte[] sequence, ModId[] modifications, float monoisotopic)
        {
            Sequence = sequence;
            Modifications = modifications;
            Monoisotopic = monoisotopic;
            Position = Position.@internal;
            Proteins = Array.Empty<string>();
        }

        /// <summary>
        /// The unmodified peptide of a digest, or null if the sequence has a residue Sage cannot
        /// weigh (B, J, X, Z, lower case or non-ASCII).
        /// </summary>
        public static Peptide FromDigest(Digest digest)
        {
            var sequence = Residues(digest.Sequence);
            if (sequence == null)
                return null;
            var peptide = Unmodified(sequence);
            peptide.Decoy = digest.Decoy;
            peptide.Position = digest.Position;
            peptide.MissedCleavages = digest.MissedCleavages;
            peptide.SemiEnzymatic = digest.SemiEnzymatic;
            peptide.Specificity = digest.Specificity;
            peptide.Proteins = new[] { digest.Protein };
            return peptide;
        }

        /// <summary>
        /// The residues of <paramref name="sequence"/> as ASCII bytes, or null if it has a residue
        /// Sage cannot weigh (B, J, X, Z, lower case or non-ASCII).
        /// </summary>
        internal static byte[] Residues(ReadOnlySpan<char> sequence)
        {
            var residues = new byte[sequence.Length];
            for (int i = 0; i < residues.Length; i++)
            {
                char c = sequence[i];
                if (c >= 128 || Mass.Monoisotopic((byte)c) == 0.0f)
                    return null;
                residues[i] = (byte)c;
            }

            return residues;
        }

        /// <summary>The unmodified internal peptide of valid <paramref name="residues"/>, which it keeps.</summary>
        internal static Peptide Unmodified(byte[] residues)
        {
            float mass = Mass.H2O;
            foreach (byte residue in residues)
                mass += Mass.Monoisotopic(residue);
            return new Peptide(residues, UnmodifiedSites(residues.Length), mass);
        }

        /// <summary>The peptide of a digest group, carrying every protein of the group.</summary>
        public static Peptide FromDigestGroup(DigestGroup group)
        {
            var peptide = FromDigest(group.Reference);
            if (peptide != null)
            {
                peptide.Proteins = group.Proteins.ToArray();
                peptide.Specificity = group.Specificity;
            }
            return peptide;
        }

        public bool Decoy { get; set; }

        /// <summary>The residues, as ASCII bytes.</summary>
        public byte[] Sequence { get; private set; }

        /// <summary>The modification at each residue.</summary>
        public ModId[] Modifications { get; private set; }

        /// <summary>The modification on the peptide N-terminus.</summary>
        public ModId NTerm { get; set; }

        /// <summary>The modification on the peptide C-terminus.</summary>
        public ModId CTerm { get; set; }

        /// <summary>Monoisotopic neutral mass, terminal modifications included.</summary>
        public float Monoisotopic { get; set; }

        public int MissedCleavages { get; set; }
        public bool SemiEnzymatic { get; set; }

        /// <summary>
        /// Which termini the enzyme explains, from the peptide's most specific occurrence (not in
        /// Sage); a decoy carries its target's.
        /// </summary>
        public Specificity Specificity { get; set; }
        public Position Position { get; set; }
        public string[] Proteins { get; set; }

        public int Length => Sequence.Length;

        /// <summary>1 for a target, -1 for a decoy.</summary>
        public int Label => Decoy ? -1 : 1;

        /// <summary>The residues as a string.</summary>
        public string SequenceString => Encoding.ASCII.GetString(Sequence);

        /// <summary>
        /// The proteins, ';'-separated; for a generated decoy each with the decoy tag in front.
        /// </summary>
        public string ProteinsString(string decoyTag, bool generateDecoys)
        {
            if (Decoy && generateDecoys)
                return string.Join(@";", Proteins.Select(p => decoyTag + p));
            return string.Join(@";", Proteins);
        }

        /// <summary>A copy that can be modified without changing this peptide.</summary>
        public Peptide Clone()
        {
            var copy = (Peptide)MemberwiseClone();
            copy.Modifications = (ModId[])Modifications.Clone();
            return copy;
        }

        /// <summary>
        /// The peptide with variable modifications (each combination of up to
        /// <paramref name="combinations"/> of them, fewer first) and then static modifications
        /// applied. <paramref name="maxCombinations"/> caps the number of forms, the unmodified one
        /// included. <paramref name="mods"/> is the registry the ids come from.
        /// </summary>
        public List<Peptide> Apply(IReadOnlyList<VariableMod> variableMods, IReadOnlyList<StaticMod> staticMods,
            Modifications mods, int combinations, int? maxCombinations)
        {
            var modified = new List<Peptide>();
            if (variableMods.Count == 0)
            {
                var peptide = Clone();
                peptide.ApplyStaticModsAndMass(staticMods, mods);
                peptide.ShareUnmodifiedSites();
                modified.Add(peptide);
                return modified;
            }

            var sites = new List<ModSite>();
            for (int modIdx = 0; modIdx < variableMods.Count; modIdx++)
                PushResidues(sites, variableMods[modIdx].Specificity, variableMods[modIdx].Id, modIdx);

            modified.Add(Clone());
            var modCounts = new int[variableMods.Count];
            var touchedMods = new List<int>();
            bool capped = false;
            for (int n = 1; n <= combinations && !capped; n++)
            {
                foreach (var combination in Combinations(sites.Count, n))
                {
                    if (!NoDuplicateTermini(sites, combination) || HasDuplicateSite(sites, combination))
                        continue;

                    // Enforce per-mod count limits.
                    foreach (int index in combination)
                    {
                        int modIdx = sites[index].ModIndex;
                        if (modCounts[modIdx] == 0)
                            touchedMods.Add(modIdx);
                        modCounts[modIdx]++;
                    }

                    bool exceedsLimit = touchedMods.Any(modIdx =>
                        variableMods[modIdx].MaxCount.HasValue && modCounts[modIdx] > variableMods[modIdx].MaxCount.Value);
                    foreach (int modIdx in touchedMods)
                        modCounts[modIdx] = 0;
                    touchedMods.Clear();
                    if (exceedsLimit)
                        continue;

                    if (maxCombinations.HasValue && modified.Count >= maxCombinations.Value)
                    {
                        capped = true;
                        break;
                    }

                    var peptide = Clone();
                    foreach (int index in combination)
                        peptide.ApplySite(sites[index].Site, sites[index].Id);
                    modified.Add(peptide);
                }
            }

            foreach (var peptide in modified)
            {
                peptide.ApplyStaticModsAndMass(staticMods, mods);
                peptide.ShareUnmodifiedSites();
            }

            return modified;
        }

        /// <summary>
        /// The pseudo-reversed peptide (first and last residues kept) with the decoy flag toggled.
        /// </summary>
        public Peptide Reverse()
        {
            bool unmodified = IsUnmodified();
            var peptide = (Peptide)MemberwiseClone();
            peptide.Decoy = !Decoy;
            peptide.Modifications = unmodified ? UnmodifiedSites(Modifications.Length) : (ModId[])Modifications.Clone();
            int n = Math.Max(Sequence.Length - 1, 0);
            if (n > 1)
            {
                var sequence = (byte[])Sequence.Clone();
                Array.Reverse(sequence, 1, n - 1);
                peptide.Sequence = sequence;
                if (!unmodified)
                    Array.Reverse(peptide.Modifications, 1, n - 1);
            }

            return peptide;
        }

        /// <summary>
        /// Sage's ordering of peptides of equal mass: residues, then modifications, then the
        /// N- and C-terminal modifications.
        /// </summary>
        public int InitialSortCompare(Peptide other)
        {
            int cmp = Sequence.AsSpan().SequenceCompareTo(other.Sequence);
            if (cmp != 0)
                return cmp;
            cmp = Modifications.AsSpan().SequenceCompareTo(other.Modifications);
            if (cmp != 0)
                return cmp;
            cmp = NTerm.CompareTo(other.NTerm);
            return cmp != 0 ? cmp : CTerm.CompareTo(other.CTerm);
        }

        /// <summary>True if both have the same residues and modifications (Sage's dedup test, after mass).</summary>
        public bool SameForm(Peptide other)
        {
            return Sequence.AsSpan().SequenceEqual(other.Sequence) &&
                   Modifications.AsSpan().SequenceEqual(other.Modifications) &&
                   NTerm == other.NTerm && CTerm == other.CTerm;
        }

        /// <summary>The ProForma text, e.g. <c>[+42.0106]-PEM[UNIMOD:35]AT</c>.</summary>
        public string ToString(Modifications mods)
        {
            var text = new StringBuilder();
            if (!NTerm.IsNone)
                text.Append('[').Append(mods.Get(NTerm)).Append(@"]-");
            for (int i = 0; i < Sequence.Length; i++)
            {
                text.Append((char)Sequence[i]);
                if (!Modifications[i].IsNone)
                    text.Append('[').Append(mods.Get(Modifications[i])).Append(']');
            }

            if (!CTerm.IsNone)
                text.Append(@"-[").Append(mods.Get(CTerm)).Append(']');
            return text.ToString();
        }

        public override string ToString()
        {
            return SequenceString;
        }

        /// <summary>A modification array of <paramref name="length"/> unmodified sites, shared when short enough.</summary>
        private static ModId[] UnmodifiedSites(int length)
        {
            return length <= MAX_SHARED_LENGTH ? UNMODIFIED_SITES[length] : new ModId[length];
        }

        /// <summary>True if no residue carries a modification (the termini are not considered).</summary>
        private bool IsUnmodified()
        {
            foreach (var id in Modifications)
            {
                if (!id.IsNone)
                    return false;
            }

            return true;
        }

        /// <summary>Swaps an all-unmodified modification array for the shared one of its length.</summary>
        private void ShareUnmodifiedSites()
        {
            if (IsUnmodified())
                Modifications = UnmodifiedSites(Modifications.Length);
        }

        /// <summary>The total modification mass, summed in Sage's order (f32).</summary>
        private float ModificationMass(Modifications mods)
        {
            float sum = 0.0f;
            foreach (var id in Modifications)
                sum += mods.Mass(id);
            return sum + mods.Mass(NTerm) + mods.Mass(CTerm);
        }

        private void ApplyStaticModsAndMass(IReadOnlyList<StaticMod> staticMods, Modifications mods)
        {
            foreach (var staticMod in staticMods)
                ApplyStaticMod(staticMod.Specificity, staticMod.Id);
            Monoisotopic += ModificationMass(mods);
        }

        /// <summary>Modifies a site unless it is already modified.</summary>
        private void ApplySite(Site site, ModId id)
        {
            switch (site.Kind)
            {
                case SiteKind.n_term:
                    if (NTerm.IsNone)
                        NTerm = id;
                    break;
                case SiteKind.c_term:
                    if (CTerm.IsNone)
                        CTerm = id;
                    break;
                default:
                    if (Modifications[site.Index].IsNone)
                        Modifications[site.Index] = id;
                    break;
            }
        }

        /// <summary>The site a terminal specificity resolves to on this peptide, or null if it does not apply.</summary>
        private Site? TerminalSite(ModificationSpecificity target)
        {
            byte first = Sequence.Length > 0 ? Sequence[0] : (byte)0;
            byte last = Sequence.Length > 0 ? Sequence[Sequence.Length - 1] : (byte)0;
            int lastIndex = Math.Max(Sequence.Length - 1, 0);
            bool proteinN = Position == Position.n_term || Position == Position.full;
            bool proteinC = Position == Position.c_term || Position == Position.full;
            switch (target.Kind)
            {
                case SpecificityKind.peptide_n:
                    if (!target.HasResidue)
                        return Site.NTERM;
                    return target.Residue == first ? Site.AtResidue(0) : null;
                case SpecificityKind.peptide_c:
                    if (!target.HasResidue)
                        return Site.CTERM;
                    return target.Residue == last ? Site.AtResidue(lastIndex) : null;
                case SpecificityKind.protein_n:
                    if (!proteinN)
                        return null;
                    if (!target.HasResidue)
                        return Site.NTERM;
                    return target.Residue == first ? Site.AtResidue(0) : null;
                case SpecificityKind.protein_c:
                    if (!proteinC)
                        return null;
                    if (!target.HasResidue)
                        return Site.CTERM;
                    return target.Residue == last ? Site.AtResidue(lastIndex) : null;
                default:
                    return null;
            }
        }

        /// <summary>Every site a variable modification can go on, in Sage's order.</summary>
        internal void PushResidues(List<ModSite> sites, ModificationSpecificity target, ModId id, int modIdx)
        {
            if (target.Kind == SpecificityKind.residue)
            {
                for (int i = 0; i < Sequence.Length; i++)
                {
                    if (Sequence[i] == target.Residue)
                        sites.Add(new ModSite(Site.AtResidue(i), id, modIdx));
                }

                return;
            }

            var site = TerminalSite(target);
            if (site.HasValue)
                sites.Add(new ModSite(site.Value, id, modIdx));
        }

        private void ApplyStaticMod(ModificationSpecificity target, ModId id)
        {
            if (target.Kind == SpecificityKind.residue)
            {
                for (int i = 0; i < Sequence.Length; i++)
                {
                    if (Sequence[i] == target.Residue && Modifications[i].IsNone)
                        Modifications[i] = id;
                }

                return;
            }

            var site = TerminalSite(target);
            if (site.HasValue)
                ApplySite(site.Value, id);
        }

        /// <summary>At most one N-terminal and one C-terminal site per combination.</summary>
        private static bool NoDuplicateTermini(List<ModSite> sites, int[] combination)
        {
            int n = 0, c = 0;
            foreach (int index in combination)
            {
                if (sites[index].Site.Kind == SiteKind.n_term)
                    n++;
                else if (sites[index].Site.Kind == SiteKind.c_term)
                    c++;
            }

            return n <= 1 && c <= 1;
        }

        private static bool HasDuplicateSite(List<ModSite> sites, int[] combination)
        {
            for (int i = 1; i < combination.Length; i++)
            {
                for (int j = 0; j < i; j++)
                {
                    if (sites[combination[i]].Site.Equals(sites[combination[j]].Site))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The k-combinations of 0..n-1 in lexicographic order, as itertools' combinations. The
        /// array is reused between iterations.
        /// </summary>
        private static IEnumerable<int[]> Combinations(int n, int k)
        {
            if (k > n || k <= 0)
                yield break;
            var indices = Enumerable.Range(0, k).ToArray();
            while (true)
            {
                yield return indices;
                int i = k - 1;
                while (i >= 0 && indices[i] == i + n - k)
                    i--;
                if (i < 0)
                    yield break;
                indices[i]++;
                for (int j = i + 1; j < k; j++)
                    indices[j] = indices[j - 1] + 1;
            }
        }
    }

    internal enum SiteKind
    {
        n_term,
        c_term,
        residue
    }

    /// <summary>A place on a peptide for a modification: a terminus or a residue index.</summary>
    internal readonly struct Site : IEquatable<Site>
    {
        public static readonly Site NTERM = new Site(SiteKind.n_term, 0);
        public static readonly Site CTERM = new Site(SiteKind.c_term, 0);

        private Site(SiteKind kind, int index)
        {
            Kind = kind;
            Index = index;
        }

        public static Site AtResidue(int index)
        {
            return new Site(SiteKind.residue, index);
        }

        public SiteKind Kind { get; }
        public int Index { get; }

        public bool Equals(Site other)
        {
            return Kind == other.Kind && Index == other.Index;
        }

        public override bool Equals(object obj)
        {
            return obj is Site other && Equals(other);
        }

        public override int GetHashCode()
        {
            return ((int)Kind << 24) ^ Index;
        }
    }

    /// <summary>A candidate placement of variable modification <see cref="ModIndex"/>.</summary>
    internal readonly struct ModSite
    {
        public ModSite(Site site, ModId id, int modIndex)
        {
            Site = site;
            Id = id;
            ModIndex = modIndex;
        }

        public Site Site { get; }
        public ModId Id { get; }
        public int ModIndex { get; }
    }
}

/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using System.Text;

namespace pwiz.SkylineAlgorithms.Formats.Sky
{
    /// <summary>
    /// The element of a .sky document that holds peptides: a &lt;protein&gt;, a
    /// &lt;peptide_list&gt; (peptides not from a FASTA file) or a &lt;protein_group&gt;.
    /// </summary>
    public sealed class SkyPeptideGroup
    {
        public const string PROTEIN = @"protein";
        public const string PEPTIDE_LIST = @"peptide_list";
        public const string PROTEIN_GROUP = @"protein_group";

        /// <summary><see cref="PROTEIN"/>, <see cref="PEPTIDE_LIST"/> or <see cref="PROTEIN_GROUP"/>.</summary>
        public string ElementName { get; internal set; }

        /// <summary>The name from the FASTA file, such as "sp|P02768|ALBU_HUMAN".</summary>
        public string Name { get; internal set; }

        /// <summary>The name the user gave it, if different from <see cref="Name"/>.</summary>
        public string LabelName { get; internal set; }

        public string Description { get; internal set; }
        public string Accession { get; internal set; }
        public string Gene { get; internal set; }

        /// <summary>The amino acid sequence, or null for a peptide list.</summary>
        public string Sequence { get; internal set; }

        public bool IsDecoy { get; internal set; }

        /// <summary>The proteins of a protein group; empty otherwise.</summary>
        public IReadOnlyList<SkyPeptideGroup> Members { get; internal set; } = Array.Empty<SkyPeptideGroup>();

        /// <summary>
        /// The name Skyline shows and reports in its Protein column: the label name, or the name;
        /// for a protein group, its members' names joined with " / ".
        /// </summary>
        public string DisplayName
        {
            get
            {
                if (ElementName == PROTEIN_GROUP && Members.Any(member => !string.IsNullOrEmpty(member.DisplayName)))
                    return string.Join(@" / ", Members.Select(member => member.DisplayName ?? string.Empty));
                if (ElementName == PEPTIDE_LIST)
                    return LabelName ?? string.Empty;
                return LabelName ?? Name;
            }
        }

        /// <summary>The accession; for a protein group, its members' joined with " / ".</summary>
        public string DisplayAccession
        {
            get { return ElementName == PROTEIN_GROUP ? JoinMembers(Members.Select(member => member.Accession)) : Accession; }
        }

        /// <summary>The gene; for a protein group, its members' joined with " / ".</summary>
        public string DisplayGene
        {
            get { return ElementName == PROTEIN_GROUP ? JoinMembers(Members.Select(member => member.Gene)) : Gene; }
        }

        /// <summary>Skyline's ProteinGroupMetadata: "Unknown" for a member without a value.</summary>
        private static string JoinMembers(IEnumerable<string> values)
        {
            var list = values.ToList();
            if (list.All(string.IsNullOrEmpty))
                return null;
            return string.Join(@" / ", list.Select(value => string.IsNullOrEmpty(value) ? @"Unknown" : value));
        }
    }

    /// <summary>
    /// A &lt;peptide&gt; and everything in it.
    /// </summary>
    public sealed class SkyPeptide
    {
        public SkyPeptideGroup Group { get; internal set; }

        /// <summary>The unmodified amino acids.</summary>
        public string Sequence { get; internal set; }

        /// <summary>The sequence with modification masses, as the document has it, such as
        /// "C[+57.021464]PEPTIDEK".</summary>
        public string ModifiedSequence { get; internal set; }

        /// <summary>Where the peptide starts in its protein, 0-based, if the document says.</summary>
        public int? Start { get; internal set; }

        /// <summary>Where the peptide ends in its protein: the 0-based index after its last amino acid.</summary>
        public int? End { get; internal set; }

        public bool IsDecoy { get; internal set; }

        /// <summary>The modifications named on the peptide itself, rather than implied by the settings.</summary>
        public IReadOnlyList<SkyExplicitModification> ExplicitModifications { get; internal set; } = Array.Empty<SkyExplicitModification>();

        /// <summary>
        /// Whether the peptide has an &lt;explicit_static_modifications&gt; element, which
        /// replaces the static modifications the settings would give it (variable modifications
        /// add to them).
        /// </summary>
        public bool HasExplicitStaticModifications { get; internal set; }

        public IReadOnlyList<SkyPrecursor> Precursors { get; internal set; } = Array.Empty<SkyPrecursor>();

        /// <summary>
        /// The light form of the peptide with UniMod ids, as Skyline's ModifiedSequence.UnimodIds
        /// gives it, such as "C(unimod:4)PEPTIDEK"; a modification without an id is its name in
        /// brackets.
        /// </summary>
        public string GetUnimodIdSequence(SkyDocumentSettings settings)
        {
            var modifications = new List<KeyValuePair<int, SkyStaticModification>>();
            foreach (var explicitModification in ExplicitModifications)
            {
                modifications.Add(new KeyValuePair<int, SkyStaticModification>(explicitModification.IndexAa,
                    settings.FindStaticModification(explicitModification.Name) ?? SkyStaticModification.Unknown(explicitModification.Name)));
            }
            if (!HasExplicitStaticModifications)
                AddImplicitModifications(settings, modifications);
            if (modifications.Count == 0)
                return Sequence;
            var result = new StringBuilder();
            int done = 0;
            // OrderBy is stable: explicit modifications come before implicit ones on the same residue, as in Skyline
            foreach (var residue in modifications.Where(m => !m.Value.IsZeroMass).OrderBy(m => m.Key).GroupBy(m => m.Key))
            {
                if (residue.Key >= Sequence.Length)
                    continue;
                result.Append(Sequence, done, residue.Key + 1 - done);
                done = residue.Key + 1;
                foreach (var modification in residue)
                {
                    result.Append(modification.Value.UnimodId.HasValue
                        ? @"(unimod:" + modification.Value.UnimodId.Value.ToString(CultureInfo.InvariantCulture) + @")"
                        : Bracket(modification.Value.Name));
                }
            }
            result.Append(Sequence, done, Sequence.Length - done);
            return result.ToString();
        }

        private void AddImplicitModifications(SkyDocumentSettings settings, List<KeyValuePair<int, SkyStaticModification>> modifications)
        {
            for (int i = 0; i < Sequence.Length; i++)
            {
                foreach (var modification in settings.StaticModifications)
                {
                    if (modification.IsExplicit || modification.IsVariable || modification.IsCrosslinker)
                        continue;
                    if (modification.Terminus == 'N' && i != 0 || modification.Terminus == 'C' && i != Sequence.Length - 1)
                        continue;
                    if (!string.IsNullOrEmpty(modification.AminoAcids) && modification.AminoAcids.IndexOf(Sequence[i]) < 0)
                        continue;
                    modifications.Add(new KeyValuePair<int, SkyStaticModification>(i, modification));
                }
            }
        }

        /// <summary>Skyline's ModifiedSequence.Bracket: the first kind of bracket not in the name.</summary>
        private static string Bracket(string name)
        {
            if (name.IndexOf(']') < 0)
                return @"[" + name + @"]";
            if (name.IndexOf(')') < 0)
                return @"(" + name + @")";
            if (name.IndexOf('}') < 0)
                return @"{" + name + @"}";
            return @"[" + name.Replace(']', '_') + @"]";
        }
    }

    /// <summary>A modification a peptide names: the 0-based residue and the modification's name.</summary>
    public readonly struct SkyExplicitModification
    {
        public SkyExplicitModification(int indexAa, string name)
        {
            IndexAa = indexAa;
            Name = name;
        }

        public int IndexAa { get; }
        public string Name { get; }
    }

    /// <summary>
    /// A &lt;precursor&gt;: one charge state and isotope label of a peptide.
    /// </summary>
    public sealed class SkyPrecursor
    {
        public SkyPeptide Peptide { get; internal set; }
        public int Charge { get; internal set; }

        /// <summary>The isotope label, such as "heavy", or null for the light (unlabeled) precursor.</summary>
        public string IsotopeLabel { get; internal set; }

        public double? PrecursorMz { get; internal set; }

        /// <summary>One for each replicate, file and optimization step with results, in document order.</summary>
        public IReadOnlyList<SkyPrecursorPeak> Peaks { get; internal set; } = Array.Empty<SkyPrecursorPeak>();

        public IReadOnlyList<SkyTransition> Transitions { get; internal set; } = Array.Empty<SkyTransition>();

        public bool IsLight
        {
            get { return IsotopeLabel == null || IsotopeLabel == @"light"; }
        }
    }

    /// <summary>
    /// A precursor's result in one replicate, file and optimization step (a &lt;precursor_peak&gt;).
    /// Peak values are null when no peak was found.
    /// </summary>
    public sealed class SkyPrecursorPeak
    {
        public SkyResultKey Key { get; internal set; }

        /// <summary>The sum of the areas of the precursor's transitions, as Skyline's Total Area.</summary>
        public double? Area { get; internal set; }

        public double? Background { get; internal set; }
        public double? Height { get; internal set; }
        public double? RetentionTime { get; internal set; }
        public double? StartTime { get; internal set; }
        public double? EndTime { get; internal set; }
        public double? IsotopeDotProduct { get; internal set; }

        /// <summary>The detection q-value from mProphet or another peak scoring model.</summary>
        public double? QValue { get; internal set; }
    }

    /// <summary>
    /// A transition: a fragment ion, or a precursor isotope, of a precursor.
    /// </summary>
    public sealed class SkyTransition
    {
        public SkyPrecursor Precursor { get; internal set; }

        /// <summary>"a", "b", "c", "x", "y", "z", "zh", "zhh", "precursor" or "custom".</summary>
        public string FragmentType { get; internal set; }

        public int Ordinal { get; internal set; }

        /// <summary>For a precursor transition, which isotope: 0 for M, 1 for M+1 and so on.</summary>
        public int MassIndex { get; internal set; }

        public int ProductCharge { get; internal set; }

        /// <summary>The total mass of its neutral losses, or null if it has none.</summary>
        public double? LostMass { get; internal set; }

        /// <summary>The name of a custom or measured ion.</summary>
        public string CustomIonName { get; internal set; }

        public double? ProductMz { get; internal set; }

        /// <summary>One for each replicate, file and optimization step with results, in document order.</summary>
        public IReadOnlyList<SkyTransitionPeak> Peaks { get; internal set; } = Array.Empty<SkyTransitionPeak>();

        /// <summary>
        /// The name Skyline's Fragment Ion column gives it: "y7", "precursor", "y7 -98" (the loss
        /// rounded to 0.1) or "precursor [M+1]".
        /// </summary>
        public string FragmentIon
        {
            get
            {
                string ion;
                switch (FragmentType)
                {
                    case @"precursor":
                        ion = @"precursor";
                        break;
                    case @"custom":
                        ion = CustomIonName ?? @"custom";
                        break;
                    default:
                        ion = FragmentType + Ordinal.ToString(CultureInfo.InvariantCulture);
                        break;
                }
                if (LostMass.HasValue)
                    ion += @" -" + Math.Round(LostMass.Value, 1).ToString(CultureInfo.InvariantCulture);
                if (FragmentType == @"precursor" && MassIndex != 0)
                    ion += @" [M" + (MassIndex > 0 ? @"+" : string.Empty) + MassIndex.ToString(CultureInfo.InvariantCulture) + @"]";
                return ion;
            }
        }
    }

    /// <summary>
    /// A transition's result in one replicate, file and optimization step. Peak values are null
    /// when no peak was found (Skyline treats a peak with no end time as empty).
    /// </summary>
    public sealed class SkyTransitionPeak
    {
        public SkyResultKey Key { get; internal set; }

        /// <summary>Never negative: Skyline reports a negative area as 0.</summary>
        public double? Area { get; internal set; }

        public double? Background { get; internal set; }
        public double? Height { get; internal set; }
        public double? RetentionTime { get; internal set; }
        public double? StartTime { get; internal set; }
        public double? EndTime { get; internal set; }

        /// <summary>The full width at half maximum, 0 where the document has NaN.</summary>
        public double? Fwhm { get; internal set; }

        public double? ShapeCorrelation { get; internal set; }
        public bool? Truncated { get; internal set; }
    }
}

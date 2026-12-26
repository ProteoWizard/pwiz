/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2019 University of Washington - Seattle, WA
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
using System.Drawing;
using System.Linq;
using System.Text;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Crosslinking;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model
{
    /// <summary>How a run of a peptide's text is shown to tell the modified amino acids from the rest.</summary>
    public enum PeptideTextStyle
    {
        /// <summary>No modification: the regular style.</summary>
        plain,
        /// <summary>Isotope modifications only: bold.</summary>
        heavy,
        /// <summary>A structural modification, with or without an isotope modification, or a crosslink: bold and underlined.</summary>
        light
    }

    /// <summary>
    /// A run of a peptide's text shown in one style and color, for any user interface to draw in its own fonts.
    /// </summary>
    public class PeptideTextRun
    {
        public PeptideTextRun(string text, PeptideTextStyle style, Color color, bool isPlainText = false)
        {
            Text = text;
            Style = style;
            Color = color;
            IsPlainText = isPlainText;
        }

        public string Text { get; }
        public PeptideTextStyle Style { get; }
        public Color Color { get; }

        /// <summary>True for text which is not part of a sequence with modifications.</summary>
        public bool IsPlainText { get; }

        /// <summary>The runs with neighbors that look the same joined into one.</summary>
        public static IEnumerable<PeptideTextRun> Coalesce(IEnumerable<PeptideTextRun> runs)
        {
            PeptideTextRun first = null;
            var text = new StringBuilder();
            foreach (var run in runs)
            {
                if (first != null && (!Equals(first.Color, run.Color) || first.Style != run.Style))
                {
                    yield return new PeptideTextRun(text.ToString(), first.Style, first.Color, first.IsPlainText);
                    text.Clear();
                    first = null;
                }
                first = first ?? run;
                text.Append(run.Text);
            }
            if (first != null)
                yield return new PeptideTextRun(text.ToString(), first.Style, first.Color, first.IsPlainText);
        }
    }

    /// <summary>
    /// The text of a peptide with its modified amino acids told from the rest by style and color, as the Targets tree
    /// and the Spectral Library Explorer show it.
    /// </summary>
    public class PeptideFormatter : Immutable
    {
        public static readonly Color COLOR_CROSSLINK = Color.Green;
        private SequenceInfo _lightSequenceInfo;

        private List<Tuple<IsotopeLabelType, SequenceInfo>> _heavySequenceInfos =
            new List<Tuple<IsotopeLabelType, SequenceInfo>>();

        private HashSet<int> _crosslinkedAaIndexes;

        public PeptideFormatter(SrmSettings srmSettings, ModifiedSequence lightModifiedSequence, IEnumerable<KeyValuePair<IsotopeLabelType, ModifiedSequence>> heavyModifiedSequences)
        {
            SrmSettings = srmSettings;
            _lightSequenceInfo = new SequenceInfo(lightModifiedSequence);
            if (heavyModifiedSequences != null)
            {
                _heavySequenceInfos.AddRange(heavyModifiedSequences.Select(entry=>Tuple.Create(entry.Key, new SequenceInfo(entry.Value))));
            }
            LightModifiedSequence = lightModifiedSequence;
            LinkedPeptides = ImmutableList<PeptideFormatter>.EMPTY;
        }

        public static PeptideFormatter MakePeptideFormatter(SrmSettings srmSettings, PeptideDocNode peptideDocNode)
        {
            var heavyLabelTypes = srmSettings.PeptideSettings.Modifications.GetHeavyModificationTypes()
                .Where(peptideDocNode.HasChildType).ToHashSet();
            return MakePeptideFormatter(srmSettings, peptideDocNode.Peptide, peptideDocNode.ExplicitMods,
                heavyLabelTypes);
        }

        public static PeptideFormatter MakePeptideFormatter(SrmSettings srmSettings, Peptide peptide,
            ExplicitMods explicitMods, ICollection<IsotopeLabelType> heavyLabelTypes)
        {
            var lightModifiedSequence =
                ModifiedSequence.GetModifiedSequence(srmSettings, peptide.Sequence, explicitMods, IsotopeLabelType.light);
            var heavyModifiedSequences = new List<KeyValuePair<IsotopeLabelType, ModifiedSequence>>();
            foreach (var labelType in srmSettings.PeptideSettings.Modifications.GetHeavyModificationTypes())
            {
                if (!heavyLabelTypes.Contains(labelType))
                {
                    continue;
                }

                heavyModifiedSequences.Add(new KeyValuePair<IsotopeLabelType, ModifiedSequence>(labelType,
                    ModifiedSequence.GetModifiedSequence(srmSettings, peptide.Sequence, explicitMods, labelType)));
            }

            var peptideFormatter = new PeptideFormatter(srmSettings, lightModifiedSequence, heavyModifiedSequences);
            if (explicitMods != null && explicitMods.HasCrosslinks)
            {
                var peptideStructure = new PeptideStructure(peptide, explicitMods);
                peptideFormatter._crosslinkedAaIndexes = GetAaIndexes(peptideStructure, 0);
                var linkedPeptides = new List<PeptideFormatter>();
                for (int iPeptide = 1; iPeptide < peptideStructure.Peptides.Count; iPeptide++)
                {
                    var linkedPeptideFormatter = MakePeptideFormatter(srmSettings, peptideStructure.Peptides[iPeptide],
                        peptideStructure.ExplicitModList[iPeptide], heavyLabelTypes);
                    linkedPeptideFormatter._crosslinkedAaIndexes = GetAaIndexes(peptideStructure, iPeptide);
                    linkedPeptides.Add(linkedPeptideFormatter);
                }
                peptideFormatter.LinkedPeptides = ImmutableList.ValueOf(linkedPeptides);
            }

            return peptideFormatter;
        }

        private static HashSet<int> GetAaIndexes(PeptideStructure peptideStructure, int peptideIndex)
        {
            return peptideStructure.Crosslinks.SelectMany(link => link.Sites)
                .Where(site => site.PeptideIndex == peptideIndex).Select(site => site.AaIndex).ToHashSet();
        }

        public bool IsAaIndexCrosslinked(int aaIndex)
        {
            return _crosslinkedAaIndexes != null && _crosslinkedAaIndexes.Contains(aaIndex);
        }

        public ImmutableList<PeptideFormatter> LinkedPeptides { get; private set; }

        public ModifiedSequence LightModifiedSequence { get; private set; }

        public string UnmodifiedSequence
        {
            get { return LightModifiedSequence.GetUnmodifiedSequence(); }
        }

        public ImmutableList<KeyValuePair<IsotopeLabelType, ModifiedSequence>> HeavyModifiedSequences
        {
            get;
            private set;
        }

        public IEnumerable<Tuple<IsotopeLabelType, ImmutableList<ModifiedSequence.Modification>>>
            GetModificationsAtResidue(DisplayModificationOption displayModificationOption, int residue)
        {
            var mods = ImmutableList.ValueOf(_lightSequenceInfo.ModificationsByResidue[residue]);
            if (displayModificationOption.IgnoreZeroMassMods)
            {
                mods = ImmutableList.ValueOf(mods.Where(mod=>mod.MonoisotopicMass != 0 || mod.AverageMass != 0));
            }
            if (mods.Any())
            {
                yield return Tuple.Create(IsotopeLabelType.light, mods);
            }

            foreach (var entry in _heavySequenceInfos)
            {
                mods = ImmutableList.ValueOf(entry.Item2.ModificationsByResidue[residue]);
                if (mods.Any())
                {
                    yield return Tuple.Create(entry.Item1, mods);
                }
            }
        }

        public PeptideTextRun GetTextRunAtAaIndex(DisplayModificationOption displayModificationOption, int residue)
        {
            var style = PeptideTextStyle.plain;
            Color color = Color.Black;
            string strAminoAcid = UnmodifiedSequence.Substring(residue, 1);

            var modsAtResidue = GetModificationsAtResidue(displayModificationOption, residue).ToArray();
            if (IsAaIndexCrosslinked(residue))
            {
                return new PeptideTextRun(strAminoAcid, PeptideTextStyle.light, COLOR_CROSSLINK);
            }
            if (modsAtResidue.Length == 0)
            {
                return new PeptideTextRun(strAminoAcid, style, color);
            }

            var firstEntry = modsAtResidue[0];
            color = GetModColor(firstEntry.Item1);
            var firstMismatch = modsAtResidue.Skip(1).FirstOrDefault(entry => !entry.Item2.Equals(firstEntry.Item2));
            if (firstMismatch == null)
            {
                style = GetModStyle(firstEntry.Item1);
                return new PeptideTextRun(strAminoAcid + displayModificationOption.GetModificationText(SrmSettings, firstEntry.Item2), style, color);
            }

            if (IsotopeLabelType.light.Equals(firstEntry.Item1))
            {
                style = PeptideTextStyle.light;
                color = GetModColor(firstMismatch.Item1);
            }
            else
            {
                style = PeptideTextStyle.light;
            }
            string modText;
            if (displayModificationOption == DisplayModificationOption.NOT_SHOWN)
            {
                modText = strAminoAcid;
            }
            else
            {
                modText = strAminoAcid + @"[*]";
            }

            return new PeptideTextRun(modText, style, color);
        }

        private const string STR_WIDE_DASH = "\u2014";

        public IEnumerable<PeptideTextRun> GetTextRunsForLinkedPeptides(DisplayModificationOption displayModificationOption)
        {
            var result = new List<PeptideTextRun>();
            foreach (var linkedPeptide in LinkedPeptides)
            {
                result.Add(new PeptideTextRun(STR_WIDE_DASH, PeptideTextStyle.plain, Color.Black));

                Assume.AreEqual(0, linkedPeptide.LinkedPeptides.Count);
                result.AddRange(linkedPeptide.GetTextRunsForSelfAndChildren(displayModificationOption));
            }
            return result;
        }

        private IEnumerable<PeptideTextRun> GetTextRunsForSelfAndChildren(
            DisplayModificationOption displayModificationOption)
        {
            return Enumerable.Range(0, UnmodifiedSequence.Length)
                .Select(i => GetTextRunAtAaIndex(displayModificationOption, i))
                .Concat(GetTextRunsForLinkedPeptides(displayModificationOption));
        }


        public SrmSettings SrmSettings { get; private set; }

        public static IList<Color> GetModColors()
        {
            // CONSIDER: Maybe make this customizable with its own color scheme some day
            return ColorSchemeList.DEFAULT.PrecursorColors;
        }

        /// <summary>The color of text modified for a label type: black for light, else the color of its precursors.</summary>
        public static Color GetModColor(IsotopeLabelType labelType)
        {
            if (labelType.IsLight)
                return Color.Black;

            var colors = GetModColors();
            int indexColor = labelType.SortOrder % colors.Count;
            return colors[indexColor];
        }

        private static PeptideTextStyle GetModStyle(IsotopeLabelType labelType)
        {
            return labelType.IsLight ? PeptideTextStyle.light : PeptideTextStyle.heavy;
        }

        /// <summary>
        /// The runs of <paramref name="label"/>, a text which contains the sequence of <paramref name="nodePep"/>, with
        /// the modifications of the label types measured in the peptide shown as
        /// <paramref name="displayModificationOption"/> says.
        /// </summary>
        public static IList<PeptideTextRun> GetTextRuns(PeptideDocNode nodePep, SrmSettings settings, string label,
            DisplayModificationOption displayModificationOption)
        {
            var plainText = new[] { new PeptideTextRun(label, PeptideTextStyle.plain, Color.Black, true) };
            if (nodePep.Peptide.IsCustomMolecule)
                return plainText;
            // Only color for the label types actually measured in this peptide
            bool heavyMods = settings.PeptideSettings.Modifications.GetHeavyModificationTypes().Any(labelType =>
                nodePep.HasChildType(labelType) && settings.TryGetPrecursorCalc(labelType, nodePep.ExplicitMods) != null);
            // If no modifications, use a single plain text run
            if (!heavyMods && !HasLightModifications(nodePep, settings) && !nodePep.CrosslinkStructure.HasCrosslinks)
                return plainText;

            var peptideFormatter = MakePeptideFormatter(settings, nodePep);
            string pepSequence = peptideFormatter.UnmodifiedSequence;
            int startPep = label.IndexOf(pepSequence, StringComparison.Ordinal);
            int endPep = startPep + pepSequence.Length;

            var runs = new List<PeptideTextRun>();
            // Add prefix plain-text if necessary
            if (startPep > 0)
                runs.Add(new PeptideTextRun(label.Substring(0, startPep), PeptideTextStyle.plain, Color.Black, true));
            runs.AddRange(peptideFormatter.GetTextRunsForSelfAndChildren(displayModificationOption));
            if (endPep < label.Length)
                runs.Add(new PeptideTextRun(label.Substring(endPep), PeptideTextStyle.plain, Color.Black, true));
            return PeptideTextRun.Coalesce(runs).ToList();
        }

        private static bool HasLightModifications(PeptideDocNode nodePep, SrmSettings settings)
        {
            return settings.TryGetPrecursorCalc(IsotopeLabelType.light, nodePep.ExplicitMods)
                .GetModifiedSequence(nodePep.Peptide.Target, SequenceModFormatType.mass_diff_narrow, false).Sequence.Contains(@"[");
        }

        private class SequenceInfo
        {
            public SequenceInfo(ModifiedSequence modifiedSequence)
            {
                ModifiedSequence = modifiedSequence;
                ModificationsByResidue = modifiedSequence.GetModifications().ToLookup(mod => mod.IndexAA);
                LooplinkSites = ImmutableList.ValueOf(modifiedSequence.GetModifications()
                    .Where(mod => mod.ExplicitMod.LinkedPeptide != null && mod.ExplicitMod.LinkedPeptide.Peptide == null)
                    .Select(mod => mod.ExplicitMod.LinkedPeptide.IndexAa));
            }

            public ModifiedSequence ModifiedSequence { get; private set; }
            public ILookup<int, ModifiedSequence.Modification> ModificationsByResidue { get; private set; }
            public ICollection<int> LooplinkSites { get; private set; }
        }
    }
}

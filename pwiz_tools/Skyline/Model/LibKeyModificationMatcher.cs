/*
 * Original author: Alana Killeen <killea .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2011 University of Washington - Seattle, WA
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
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Util;
using System.Linq;
using pwiz.Common.Collections;

namespace pwiz.Skyline.Model
{
    public class LibKeyModificationMatcher : AbstractModificationMatcher
    {
        private IEnumerator<LibKey> _libKeys;
        private Dictionary<AATermKey, List<string>> _dictAAMassPairs;
        private readonly bool?[] _aasConflictingMods = new bool?[128];

        public PeptideModifications MatcherPepMods { get; set; }

        /// <summary>
        /// The Unimod ids of the library being matched, from
        /// <see cref="Library.ModificationUnimodIds"/>. A library that names which modification
        /// it means removes the guesswork from an ambiguous mass; empty leaves matching entirely
        /// to the mass, as it was before libraries recorded ids.
        /// </summary>
        public IList<int> LibraryUnimodIds { get; set; }

        /// <summary>A label modification has no formula, only its labelled atoms, so its mass
        /// is of the residue it is on. UniMod indexes its own table with the same calculator.</summary>
        private static readonly SequenceMassCalc MOD_MASS_CALC = new SequenceMassCalc(MassType.Monoisotopic);

        /// <summary>
        /// The Unimod modification of <paramref name="aa"/> that the library named and whose mass
        /// is <paramref name="massModification"/>, or null. An id does not say which site of the
        /// modification is meant, id 4 reaching Carbamidomethyl (C) and Carbamidomethyl (N-term)
        /// alike, so the sites it reaches are ranked the way
        /// <see cref="UniMod.MatchModificationMass"/> ranks them by mass: a site UniMod does not
        /// hide before one it hides, and a site of one residue before one of a terminus before
        /// one of every residue. The first separates Acetyl (N-term) from Acetyl (T), of which
        /// UniMod hides only the second; the second separates Carbamidomethyl (C) from
        /// Carbamidomethyl (N-term), of which it hides neither. Null when no id of the library
        /// fits, or when two of one rank do, leaving the uncertain case to match by mass exactly
        /// as it did before libraries named anything.
        /// </summary>
        /// <param name="specific">False when every residue of the sequence is modified, where
        /// matching prefers the modification of every residue instead, and the single label
        /// covering the whole sequence is unambiguous by mass anyway</param>
        private StaticMod LibraryNamedMod(char aa, ModTerminus? terminus,
                                          MassModification massModification, bool specific)
        {
            if (!specific || LibraryUnimodIds == null || LibraryUnimodIds.Count == 0)
                return null;
            // The key shapes of UniMod.DictUniModIds, grouped as AAMassLookup groups its lists.
            var residue = new[] { (false, (ModTerminus?) null) };
            var terminal = terminus.HasValue
                ? new[] { (false, terminus), (true, terminus) }
                : Array.Empty<(bool, ModTerminus?)>();
            var everyResidue = new[] { (true, (ModTerminus?) null) };
            var ranks = new[]
            {
                (Sites: residue, Hidden: false), (Sites: terminal, Hidden: false),
                (Sites: residue, Hidden: true), (Sites: terminal, Hidden: true),
                (Sites: everyResidue, Hidden: false), (Sites: everyResidue, Hidden: true),
            };
            foreach (var rank in ranks)
            {
                if (!NamedModOfLibrary(aa, rank.Sites, rank.Hidden, massModification, out var found))
                    return null;    // two of one rank: no lower rank can settle it
                if (found != null)
                    return found;
            }
            return null;
        }

        /// <summary>
        /// Sets <paramref name="found"/> to the one modification of <paramref name="aa"/> that the
        /// library named at one of <paramref name="sites"/>, hidden or not as
        /// <paramref name="hidden"/> asks, and whose mass fits, or to null when none does.
        /// Returns false instead when two of different name do: the ids have been spent and no
        /// rank below this one is better informed, so the caller gives up rather than letting a
        /// lesser site answer a question the better sites could not.
        /// </summary>
        private bool NamedModOfLibrary(char aa, IList<(bool AllAas, ModTerminus? Terminus)> sites,
                                       bool hidden, MassModification massModification,
                                       out StaticMod found)
        {
            found = null;
            foreach (int id in LibraryUnimodIds)
            {
                foreach (var site in sites)
                {
                    var key = new UniMod.UniModIdKey
                        { Id = id, Aa = aa, AllAas = site.AllAas, Terminus = site.Terminus };
                    if (!UniMod.DictUniModIds.TryGetValue(key, out var mod))
                        continue;
                    if (UniMod.IsHiddenModification(mod.Name) != hidden)
                        continue;
                    if (!massModification.Matches(MassModification.FromMass(MOD_MASS_CALC.GetModMass(aa, mod))))
                        continue;
                    if (found != null && !Equals(found.Name, mod.Name))
                    {
                        found = null;
                        return false;   // ambiguous even with the ids
                    }
                    found = mod;
                }
            }
            return true;
        }

        /// <summary>
        /// The modification the document or the user's lists already define as
        /// <paramref name="mod"/>, or <paramref name="mod"/> itself, or null for null. Matching by
        /// mass prefers a definition already in hand over UniMod's own - see the order
        /// AbstractModificationMatcher.SearchPartialModMatches searches - and naming a
        /// modification by its id must not lose that: a label the user defined under their own
        /// name is the one to reuse, not a second copy of it under UniMod's name. An exact
        /// definition is taken first; failing that, one of the right mass that applies here, which
        /// is the test the mass path used (AAModKey.IsMassMatch) and is looser than
        /// <see cref="StaticMod.Equivalent"/>, since that wants the residue lists to be equal and
        /// a document's Phospho (STY) is not UniMod's Phospho (ST). Two of one mass here are the
        /// ambiguity the ids exist to settle, so neither is preferred.
        /// </summary>
        private StaticMod DefinedEquivalent(StaticMod mod, char aa, ModTerminus? terminus,
                                            MassModification massModification)
        {
            if (mod == null)
                return null;
            var defined = UserDefinedTypedMods.Keys;
            var exact = defined.FirstOrDefault(other => other.Equivalent(mod));
            if (exact != null)
                return exact;
            var byMass = defined.Where(other => AppliesAt(other, aa, terminus) &&
                                                massModification.Matches(MassModification.FromMass(
                                                    MOD_MASS_CALC.GetModMass(aa, other))))
                                .Take(2).ToArray();
            return byMass.Length == 1 ? byMass[0] : mod;
        }

        /// <summary>Whether <paramref name="mod"/> is defined for this residue and position.</summary>
        private static bool AppliesAt(StaticMod mod, char aa, ModTerminus? terminus)
        {
            return (string.IsNullOrEmpty(mod.AAs) ||
                    mod.AminoAcids.ContainsAA(aa.ToString(CultureInfo.InvariantCulture)))
                   && (mod.Terminus == null || Equals(mod.Terminus, terminus));
        }

        public void CreateMatches(SrmSettings settings, IEnumerable<LibKey> libKeys,
            MappedList<string, StaticMod> defSetStatic, MappedList<string, StaticMod> defSetHeavy,
            string libraryName)
        {
            _dictAAMassPairs = new Dictionary<AATermKey, List<string>>();
            _libKeys = libKeys.GetEnumerator();
            LibraryName = libraryName;
            InitMatcherSettings(settings, defSetStatic, defSetHeavy, libraryName);
            MatcherPepMods = CreateMatcherPeptideSettings(settings);
        }

        /// <summary>
        ///  Create PeptideModifications matching the modifications indicated in the library.
        /// </summary>
        /// <param name="settings">The settings for the document for which the matches will be made</param>
        public PeptideModifications CreateMatcherPeptideSettings(SrmSettings settings)
        {
            var lightMods = new List<StaticMod>();
            var heavyMods = new Dictionary<IsotopeLabelType, List<StaticMod>>();

            if (HasMatches)
            {
                foreach (var matchPair in Matches)
                {
                    var structuralMod = matchPair.Value.StructuralMod;
                    StaticMod mod1 = structuralMod;
                    if (structuralMod != null && !lightMods.Contains(mod => mod.Equivalent(mod1)))
                    {
                        // Make all found structural mods variable, unless they are preexisting modifications.
                        if (!UserDefinedTypedMods.ContainsKey(structuralMod) || structuralMod.IsUserSet)
                        {
                            if (structuralMod.IsVariablePossible)
                                structuralMod = structuralMod.ChangeVariable(true);
                        }
                        // Set modification to be implicit if it appears to be implicit in the library.
                        if (!UserDefinedTypedMods.ContainsKey(structuralMod) && !IsVariableMod(structuralMod))
                            structuralMod = structuralMod.ChangeExplicit(false);
                        lightMods.Add(structuralMod);
                    }
                    var heavyMod = matchPair.Value.HeavyMod;
                    if (heavyMod == null)
                        continue;
                    IsotopeLabelType labelType;
                    if (!UserDefinedTypedMods.TryGetValue(heavyMod, out labelType))
                    {
                        labelType = DocDefHeavyLabelType;
                    }
                    heavyMod = heavyMod.ChangeExplicit(false);
                    if (!heavyMods.ContainsKey(labelType))
                        heavyMods.Add(labelType, new List<StaticMod> { heavyMod });
                    else if (!heavyMods[labelType].Contains(mod => mod.Equivalent(heavyMod)))
                        heavyMods[labelType].Add(heavyMod);
                }
            }
            var typedModifications = new List<TypedModifications>();
            foreach (var labelType in heavyMods.Keys)
            {
                typedModifications.Add(new TypedModifications(labelType, heavyMods[labelType]));
            }
            var mods = settings.PeptideSettings.Modifications;
            return new PeptideModifications(lightMods, mods.MaxVariableMods, mods.MaxNeutralLosses,
                typedModifications, new[] { IsotopeLabelType.heavy });
        }


        public override bool MoveNextSequence()
        {
            return _libKeys.MoveNext();
        }

        public override IEnumerable<AAModInfo> GetCurrentSequenceInfos()
        {
            if (_libKeys.Current.IsSmallMoleculeKey)
                return Array.Empty<AAModInfo>();
            if (_libKeys.Current.LibraryKey is PeptideLibraryKey peptideLibraryKey)
            {
                return EnumerateSequenceInfos(peptideLibraryKey, false);
            }
            else if (_libKeys.Current.LibraryKey is CrosslinkLibraryKey crosslinkLibraryKey)
            {
                if (!crosslinkLibraryKey.IsSupportedBySkyline())
                {
                    return Array.Empty<AAModInfo>();
                }
                return crosslinkLibraryKey.PeptideLibraryKeys.SelectMany(
                        libKey => EnumerateSequenceInfos(libKey, false))
                    .Concat(crosslinkLibraryKey.Crosslinks.Select(crosslink =>
                        MakeCrosslinkAaModInfo(crosslinkLibraryKey, crosslink)));
            }
            return Array.Empty<AAModInfo>();
        }

        private IEnumerable<AAModInfo> EnumerateSequenceInfos(PeptideLibraryKey peptideLibraryKey, bool allowDuplicates)
        {
            if (peptideLibraryKey == null)
            {
                yield break;
            }
            string sequence = peptideLibraryKey.ModifiedSequence;
            bool isSpecificHeavy = !AllAminoAcidsModified(sequence);
            char? prevAA = null;
            int indexAA = -1;
            for (int index = 0; index < sequence.Length; index++)
            {
                char b = sequence[index];
                if (b != '[') // L10N
                {
                    if (isSpecificHeavy)
                    {
                        if (index > 0 && prevAA.HasValue)
                            AddConflictKey(prevAA, null, true);
                        if (index == 1)
                            AddConflictKey(prevAA, ModTerminus.N, true);
                    }
                    prevAA = b;
                    indexAA++;
                }
                else
                {
                    ModTerminus? terminus = null;
                    int startIndex = index + 1;
                    int endIndex = sequence.IndexOf(']', startIndex);
                    if (endIndex == -1)
                        endIndex = sequence.Length;
                    if (index == 1)
                        terminus = ModTerminus.N;
                    if (endIndex == sequence.Length - 1)
                        terminus = ModTerminus.C;
                    // Only if prevAA is an amino acid character should AAModInfo be created
                    // Some libraries, for instance, have been created with the sequence starting
                    // with a modification before any amino acid, as an attempt at a n-terminal modification
                    if (prevAA.HasValue && AminoAcid.IsExAA(prevAA.Value))
                    {
                        List<string> listMasses;
                        if (!_dictAAMassPairs.TryGetValue(new AATermKey(prevAA, terminus), out listMasses))
                        {
                            listMasses = new List<string>();
                            _dictAAMassPairs.Add(new AATermKey(prevAA, terminus), listMasses);
                        }
                        var modArr = sequence.Substring(startIndex, endIndex - startIndex);
                        if (allowDuplicates || !listMasses.Contains(modArr))
                        {
                            if (!allowDuplicates)
                                listMasses.Add(modArr);
                            string massString = modArr;
                            var massModification = MassModification.Parse(massString);
                            if (massModification != null) 
                            {
                                // When the library named the modification, match by that name:
                                // the mass alone cannot tell Label:13C(6)15N(2) from mTRAQ.
                                var namedMod = LibraryNamedMod(prevAA.Value, terminus, massModification,
                                    isSpecificHeavy);
                                yield return new AAModInfo
                                    {
                                        IndexAA = indexAA,
                                        ModKey = new AAModKey
                                            {
                                                Name = DefinedEquivalent(namedMod, prevAA.Value,
                                                    terminus, massModification)?.Name,
                                                UniModId = namedMod?.UnimodId,
                                                AA = prevAA.Value,
                                                Terminus = terminus,
                                                AppearsToBeSpecificMod = isSpecificHeavy,
                                                Mass = massModification.Mass,
                                                RoundedTo = massModification.Precision
                                            }
                                    };
                            }
                            // NistLibraryBase writes [?] for any modification it does not understand
                            else if (!Equals(@"?", massString))
                            {
                                // Get more information on a failure that was posted to the exception web page
                                throw new FormatException(string.Format(ModelResources.LibKeyModificationMatcher_EnumerateSequenceInfos_The_number___0___is_not_in_the_correct_format_, massString));
                            }
                        }
                    }
                    prevAA = null;
                    index = endIndex;
                }
            }
            // If the last AA was not modified, we need to update the conflictingMods array.
            if (prevAA.HasValue)
            {
                AddConflictKey(prevAA, null, true);
                AddConflictKey(null, ModTerminus.C, true);
            }
        }

        /// <summary>
        /// Returns true if all amino acids in a sequence are followed by a modification mass in brackets.
        /// This needs to be as fast as possible to avoid being a profiler identified bottleneck.
        /// </summary>
        private static bool AllAminoAcidsModified(string sequence)
        {
            for (int i = 0; i < sequence.Length; i++)
            {
                // Check each amino acid character to make sure it is followed by an opening bracket
                // The vast majority of sequences will fail this test on the second character
                char b = sequence[i];
                if (('A' <= b || b <= 'Z') // L10N
                        && (i == sequence.Length - 1 || sequence[i] != '[')) // L10N
                    return false;
            }
            return true;
        }

        protected override AAModMatch? GetMatch(AAModKey key)
        {
            var match = base.GetMatch(key);
            if (match == null || match.Value.StructuralMod == null 
                || UserDefinedTypedMods.Keys.Contains(mod => 
                    mod.Equivalent(match.Value.StructuralMod)))
                return match;
            // If the match has a structural modification that should be variable,
            // return a match that indicates that.
            return new AAModMatch
               {
                   // CONSIDER: Should we make all matches variable initially, instead of attempting to guess each time?
                   StructuralMod = match.Value.StructuralMod.ChangeVariable(IsVariableMod(match.Value.StructuralMod)), 
                   HeavyMod = match.Value.HeavyMod
               };
        }

        /// <summary>
        /// Look up the modification in the conflicting mod array.
        /// </summary>
        private bool IsVariableMod(StaticMod mod)
        {
            if (string.IsNullOrEmpty(mod.AAs))
            {
                bool? conflict = IsAAConflict(null, mod.Terminus);
                if (conflict.HasValue)
                    return conflict.Value;
            }
            else
            {
                foreach (char aa in mod.AminoAcids)
                {
                    bool? conflict = IsAAConflict(aa, mod.Terminus);
                    if (conflict.HasValue)
                        return conflict.Value;
                }
            }
            return true;
        }

        public override void UpdateMatcher(AAModInfo info, AAModMatch? match)
        {
            // Update unmatched sequences.
            if (match == null && !UnmatchedSequences.Contains(info.ModKey.ToString()))
                UnmatchedSequences.Add(info.ModKey.ToString());
            if (match == null || match.Value.StructuralMod == null)
                return;

            // Update the conflicting mod array.
            if (!string.IsNullOrEmpty(match.Value.StructuralMod.AAs))
            {
                AddConflictKey(info.AA, info.Terminus, false);
            }
            if (info.Terminus != null)
            {
                AddConflictKey(null, info.Terminus, false);
            }
        }

        private void AddConflictKey(char? aa, ModTerminus? terminus, bool startingValue)
        {
            int i = GetAAConflictIndex(aa, terminus);
            _aasConflictingMods[i] = startingValue || _aasConflictingMods[i].HasValue;
        }

        private bool? IsAAConflict(char? aa, ModTerminus? terminus)
        {
            return _aasConflictingMods[GetAAConflictIndex(aa, terminus)];
        }

        private static int GetAAConflictIndex(char? aa, ModTerminus? terminus)
        {
            int i = 0;
            if (terminus.HasValue)
                i = ((int)terminus + 1)*30;
            return aa.HasValue
                       ? aa.Value - i
                       : i;
        }

        public PeptideDocNode GetModifiedNode(LibKey key, SrmSettings settings, SrmSettingsDiff diff)
        {
            var smallMoleculeKey = key.LibraryKey as MoleculeLibraryKey;
            var peptideKey = key.LibraryKey as PeptideLibraryKey;
            Peptide peptide;
            if (smallMoleculeKey != null)
            {
                peptide = new Peptide(CustomMolecule.FromSmallMoleculeLibraryAttributes(smallMoleculeKey.SmallMoleculeLibraryAttributes));
            }
            else if (peptideKey != null)
            {
                peptide = new Peptide(null, peptideKey.UnmodifiedSequence, null, null,
                    settings.PeptideSettings.Enzyme.CountCleavagePoints(peptideKey.UnmodifiedSequence));
            }
            else if (key.LibraryKey is CrosslinkLibraryKey crosslinkKey)
            {
                string unmodifiedSequence = crosslinkKey.PeptideLibraryKeys.First().UnmodifiedSequence;
                peptide = new Peptide(null, unmodifiedSequence, null, null, settings.PeptideSettings.Enzyme.CountCleavagePoints(unmodifiedSequence));
            }
            else
            {
                return null;
            }
            // First try and create the match from the settings created to match the library explorer.
            Settings = HasMatches && !key.IsSmallMoleculeKey // Modifications don't matter to non-peptide nodes
                ? settings.ChangePeptideModifications(mods => MatcherPepMods)
                : settings;
            TransitionGroupDocNode nodeGroup;
            var nodePep = CreateDocNodeFromSettings(key, peptide, diff, out nodeGroup);
            if (nodePep != null)
            {
                if (diff == null)
                {
                    nodePep = (PeptideDocNode)nodePep.ChangeAutoManageChildren(false);
                }
                else
                {
                    // Keep only the matching transition group, so that modifications
                    // will be highlighted differently for light and heavy forms.
                    // Only performed when getting peptides for display in the explorer.
                    nodePep = (PeptideDocNode)nodePep.ChangeChildrenChecked(
                        new DocNode[] { nodeGroup });
                }
                return nodePep;
            }
            else if (Matches == null)
                return null;
            bool hasHeavy;
            // Create explicit mods from the found matches.
            nodePep = CreateDocNodeFromMatches(new PeptideDocNode(peptide),
                                            EnumerateSequenceInfos(key.LibraryKey as PeptideLibraryKey, true), false, out hasHeavy);

            if (nodePep == null)
                return null;

            // Call change settings with the matched modification settings to enumerate the children.
            nodePep = nodePep.ChangeSettings(settings.ChangePeptideModifications(mods =>
                !HasMatches ? settings.PeptideSettings.Modifications : MatcherPepMods), diff ?? SrmSettingsDiff.ALL);
            if (nodePep.Children.Count == 0)
                return null;
            // Select the correct child, only for use with the library explorer.
            if (diff != null && nodePep.Children.Count > 1)
            {
                nodePep =
                    (PeptideDocNode)
                    nodePep.ChangeChildrenChecked(new List<DocNode> { nodePep.Children[hasHeavy ? 1 : 0] });
            }
            if (diff == null)
            {
                nodePep = (PeptideDocNode)nodePep.ChangeAutoManageChildren(false);
            }
            return nodePep;
        }

        public override PeptideDocNode GetModifiedNode(string sequence)
        {
            return GetModifiedNode(new LibKey(new PeptideLibraryKey(sequence, 1)), Settings, SrmSettingsDiff.ALL);
        }

        protected override bool IsMatch(Target seqMod, PeptideDocNode nodePepMod, out TransitionGroupDocNode nodeGroup)
        {
            foreach(TransitionGroupDocNode nodeGroupChild in nodePepMod.Children)
            {
                nodeGroup = nodeGroupChild;
                var calc = Settings.TryGetPrecursorCalc(nodeGroupChild.TransitionGroup.LabelType, nodePepMod.ExplicitMods);
                if (calc == null)
                    return false;
                var modSequence = calc.GetModifiedSequence(nodePepMod.Peptide.Target, false);
                // If this sequence matches the sequence of the library peptide, a match has been found.
                if (LibKeyIndex.KeysMatch(seqMod.GetLibKey(Adduct.EMPTY), modSequence.GetLibKey(Adduct.EMPTY)))
                    return true;
            }
            nodeGroup = null;
            return false;
        }

        /// <summary>
        /// Merge the modifications found by the matcher with the modifications in the document, 
        /// checking for conflicts with peptides already in the document.
        /// </summary>
        public PeptideModifications SafeMergeImplicitMods(SrmDocument document)
        {
            var newMods = MatcherPepMods;
            var docModifications = document.Settings.PeptideSettings.Modifications;
            var docPeptides = document.Molecules.ToArray();
            List<StaticMod> lightMods = new List<StaticMod>(docModifications.StaticModifications);
            List<StaticMod> heavyMods = new List<StaticMod>(docModifications.AllHeavyModifications);
            // Merge light mods.
            foreach (var mod in newMods.StaticModifications)
            {
                StaticMod mod1 = mod;
                if (!lightMods.Contains(docMod => docMod.Equivalent(mod1))
                        && (!docPeptides.Any() || !ModAppliesToDoc(mod, true, true, docPeptides)))
                    lightMods.Add(mod1);
            }
            // Merge heavy mods.
            foreach (var mod in newMods.GetModifications(DocDefHeavyLabelType))
            {
                var mod1 = mod;
                if (!heavyMods.Contains(docMod => docMod.Equivalent(mod1))
                        && (!docPeptides.Any() || !ModAppliesToDoc(mod, false, true, docPeptides)))
                    heavyMods.Add(mod1);
            }
            return document.Settings.PeptideSettings.Modifications.ChangeStaticModifications(lightMods).
                ChangeModifications(DocDefHeavyLabelType, heavyMods);
        }

        public override PeptideModifications GetDocModifications(SrmDocument document)
        {
            var modsNew = base.GetDocModifications(document);
            var docPeptides = document.Molecules.ToArray();
            // Remove any new implicit mods that are not used.
            var listLightModsNew = new List<StaticMod>(modsNew.StaticModifications);
            foreach (var mod in modsNew.StaticModifications)
            {
                StaticMod mod1 = mod;
                if (UserDefinedTypedMods.Keys.Contains(userDefMod => userDefMod.Equivalent(mod1)))
                    continue;
                if (!mod.IsUserSet && !ModAppliesToDoc(mod, true, false, docPeptides))
                    listLightModsNew.Remove(mod);
            }
            if (!listLightModsNew.SequenceEqual(modsNew.StaticModifications))
                modsNew = modsNew.ChangeStaticModifications(listLightModsNew);
            var prevHeavyMods = Settings.PeptideSettings.Modifications.GetModifications(DocDefHeavyLabelType);
            var listHeavyModsNew = new List<StaticMod>(modsNew.GetModifications(DocDefHeavyLabelType));
            if (!Equals(prevHeavyMods, modsNew.GetModifications(DocDefHeavyLabelType)))
            {
                foreach (var mod in modsNew.GetModifications(DocDefHeavyLabelType))
                {
                    StaticMod mod1 = mod;
                    if (UserDefinedTypedMods.Keys.Contains(userDefMod => userDefMod.Equivalent(mod1)))
                        continue;
                    if (!mod.IsExplicit && !ModAppliesToDoc(mod, false, false, docPeptides))
                        listHeavyModsNew.Remove(mod);
                }
                modsNew = modsNew.ChangeModifications(DocDefHeavyLabelType, listHeavyModsNew);
            }
            return modsNew;
        }

        /// <summary>
        /// Checks if the given modification would impact the given peptides.
        /// </summary>
        /// <param name="mod">The modification to test</param>
        /// <param name="structural">True if this is a structural modification</param>
        /// <param name="includeUnmodVariable">True if variable modification should be counted</param>
        /// <param name="nodePeps">The list of peptides to test</param>
        /// <returns>True if the presence of this modification would change any of the peptides</returns>
        public static bool ModAppliesToDoc(StaticMod mod, bool structural, bool includeUnmodVariable,
            IEnumerable<PeptideDocNode> nodePeps)
        {
            // Enumerate all peptides where the modification matches the raw sequence.  Obviously,
            // it won't impact a peptide where the modification does not apply to the sequence.
            foreach (var nodePep in nodePeps.Where(nodePep => mod.IsMod(nodePep.Peptide.Sequence)))
            {
                // If the peptide has no explicit modifications
                if (!nodePep.HasExplicitMods)
                {
                    // And the modification is not variable, or variable modifications
                    // are being included, then the modification affects this peptide.
                    if (!mod.IsVariable || includeUnmodVariable)
                        return true;
                }
                else
                {
                    var expMods = nodePep.ExplicitMods;
                    // Otherwise, if this is a structural modification
                    if (structural)
                    {
                        // And there are no explicit structural modifications, or
                        // the structural modifications are variable and the test modification is not
                        // variable or the variable modifications contain this modification.
                        if (expMods.StaticModifications == null
                                || (expMods.IsVariableStaticMods
                                    && (!mod.IsVariable
                                        || expMods.StaticModifications.Contains(expMod => Equals(expMod.Modification, mod)))))
                        {
                            return true;
                        }
                    }
                    // Not structural and no explicit heavy modifications are present
                    else if (!nodePep.ExplicitMods.HasHeavyModifications
                            || nodePep.ExplicitMods.GetHeavyModifications().First() != null)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public void UpdateMatches(PeptideModifications prevPepMods, PeptideModifications newPepMods)
        {
            var labelTypes = newPepMods.GetModificationTypes().ToList();
            labelTypes.AddRange(prevPepMods.GetModificationTypes());
            foreach (var labelType in labelTypes)
            {
                var newMods = newPepMods.GetModifications(labelType);
                var prevMods = prevPepMods.GetModifications(labelType);
                // Add new modifications.
                foreach (var mod in newMods.Where(newMod => !prevMods.Contains(prevMod => prevMod.Equivalent(newMod))))
                {
                    AddModification(mod, labelType);
                }
                // Remove old modifications
                foreach (var mod in prevMods.Where(prevMod => !newMods.Contains(newMod => newMod.Equivalent(prevMod))))
                {
                    RemoveModification(mod, labelType);
                }
            }
        }

        private bool _matchesUpdated;

        public bool MatchesUpdated
        {
            get
            {
                bool result = _matchesUpdated;
                _matchesUpdated = false;
                return result;
            }
            private set { _matchesUpdated = value; }
        }

        public void AddModification(StaticMod mod, IsotopeLabelType labelType)
        {
            if (MatcherPepMods.GetModificationTypes().Contains(labelType))
            {
                var newMods = MatcherPepMods.GetModifications(labelType)
                    .Where(existingMod => !existingMod.Equivalent(mod)).ToList();
                newMods.Add(mod);
                MatcherPepMods = MatcherPepMods.ChangeModifications(labelType, newMods);
            }
            else if (labelType.IsLight)
            {
                MatcherPepMods =
                    new PeptideModifications(new List<StaticMod> { mod }, MatcherPepMods.GetHeavyModifications().ToArray());
            }
            else
            {
                var typedHeavyMods = 
                    new List<TypedModifications>(MatcherPepMods.GetHeavyModifications())
                        { new TypedModifications(labelType, new List<StaticMod> { mod }) };
                MatcherPepMods = new PeptideModifications(MatcherPepMods.StaticModifications, typedHeavyMods);
            }
            MatchesUpdated = true;
        }

        public void RemoveModification(StaticMod mod, IsotopeLabelType labelType)
        {
            if (MatcherPepMods.GetModificationTypes().Contains(labelType))
            {
                var newMods = MatcherPepMods.GetModifications(labelType)
                    .Where(existingMod => !existingMod.Equivalent(mod)).ToArray();
                MatcherPepMods = MatcherPepMods.ChangeModifications(labelType, newMods);
            }
            MatchesUpdated = true;
        }

        /// <summary>
        /// Make all heavy modifications explicit.  The document insert code will force them
        /// back to implicit later, if the match the implicit modifications.
        /// </summary>
        public void ConvertAllHeavyModsExplicit()
        {
            foreach (var typedModifications in MatcherPepMods.GetHeavyModifications())
            {
                MatcherPepMods = MatcherPepMods.ChangeModifications(typedModifications.LabelType,
                    typedModifications.Modifications.Select(mod =>
                    {
                        if (UserDefinedTypedMods.Keys.Any(userMod => userMod.Equivalent(mod)))
                        {
                            return mod;
                        }
                        return mod.ChangeExplicit(true);
                    }).ToArray());
            }

            foreach (var key in Matches.Keys.ToArray())
            {
                var match = Matches[key];
                if (match.HeavyMod != null && !UserDefinedTypedMods.Keys.Contains(match.HeavyMod))
                {
                    Matches[key] = new AAModMatch
                       {
                           StructuralMod = match.StructuralMod,
                           HeavyMod = match.HeavyMod.ChangeExplicit(true)
                       };
                }
            }
        }

        private struct AATermKey : IEquatable<AATermKey>
        {
            public AATermKey(char? aa, ModTerminus? terminus)
            {
                _aa = aa;
                _terminus = terminus;
            }

            private char? _aa;
            private ModTerminus? _terminus;

            #region object overrides

            public bool Equals(AATermKey other)
            {
                return other._aa.Equals(_aa) && other._terminus.Equals(_terminus);
            }

            public override bool Equals(object obj)
            {
                if (ReferenceEquals(null, obj)) return false;
                if (obj.GetType() != typeof (AATermKey)) return false;
                return Equals((AATermKey) obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return ((_aa.HasValue ? _aa.Value.GetHashCode() : 0)*397) ^
                        (_terminus.HasValue ? _terminus.Value.GetHashCode() : 0);
                }
            }

            #endregion
        }
    }
}

/*
 * Original author: Alana Killeen <killea .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2010 University of Washington - Seattle, WA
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
using System.IO;
using System.Linq;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Model.DocSettings
{
    public static class UniMod
    {
        public const int UNIMOD_PRECISION = 6;
        public static Dictionary<string, StaticMod> DictStructuralModNames { get; private set; }
        public static Dictionary<string, StaticMod> DictHiddenStructuralModNames { get; private set; }
        public static Dictionary<string, StaticMod> DictIsotopeModNames { get; private set; }
        public static Dictionary<string, StaticMod> DictHiddenIsotopeModNames { get; private set; }
        public static Dictionary<UniModIdKey, StaticMod> DictUniModIds { get; private set; }
        public static HashSet<int> SetUniModIds { get; private set; }
        public static Dictionary<string, int> DictShortNamesToUniMod { get; private set; } 
        private static ModMassLookup MassLookup { get; }
        private static ModMassLookup MassLookupHidden { get; }

        public static readonly char[] AMINO_ACIDS = 
            {
                'A', 'C', 'D', 'E', 'F', 'G', 'H', 'I', 'K', 'L', 'M', 'N', 
                'O', 'P', 'Q', 'R', 'S', 'T', 'U', 'V', 'W', 'Y'
            };
        private static readonly bool INITIALIZING;

        static UniMod()
        {
            DictStructuralModNames = new Dictionary<string, StaticMod>();
            DictHiddenStructuralModNames = new Dictionary<string, StaticMod>();
            DictIsotopeModNames = new Dictionary<string, StaticMod>();
            DictHiddenIsotopeModNames = new Dictionary<string, StaticMod>();
            DictUniModIds = new Dictionary<UniModIdKey, StaticMod>();
            SetUniModIds = new HashSet<int>();
            DictShortNamesToUniMod = new Dictionary<string, int>();
            MassLookup = new ModMassLookup();
            MassLookupHidden = new ModMassLookup();

            INITIALIZING = true;
            
            foreach(var data in UniModData.UNI_MOD_DATA)
            {
                AddMod(data);
            }

            MassLookup.Complete();
            MassLookupHidden.Complete();

            INITIALIZING = false;
        }
        
        /// <summary>
        /// Finds a modification with a particular mass that could apply to a particular amino acid
        /// at a particular terminus.
        /// </summary>
        /// <param name="mass">Mass of the modification</param>
        /// <param name="aa">Amino acid residue that the modification must apply to</param>
        /// <param name="roundTo">Number of digits of precision that were present in peptide modified sequence</param>
        /// <param name="structural">false if an isotope modification</param>
        /// <param name="terminus"></param>
        /// <param name="specific">If true, then try to return a modification which only applies <paramref name="aa"/>.
        /// If false, then first try to find a modification which applies to all amino acids because the modified peptide sequence had 
        /// a modification on every residue.</param>
        /// <returns>Modification that was found or null</returns>
        public static StaticMod MatchModificationMass(double mass, char aa, int roundTo, bool structural,
            ModTerminus? terminus, bool specific)
        {
            var mod = MassLookup.MatchModificationMass(mass, aa, roundTo, structural, terminus, specific);
            if (mod != null)
            {
                // If we found a match in the set of common modifications, return it now
                // unless the modification we found is very unspecific (e.g. 15N on all amino acids)
                // and "specific" was true
                if (!specific || !string.IsNullOrEmpty(mod.AAs) || mod.Terminus.HasValue)
                {
                    return mod;
                }
            }
            var modHidden = MassLookupHidden.MatchModificationMass(mass, aa, roundTo, structural, terminus, specific);
            if (modHidden != null)
            {
                if (specific && string.IsNullOrEmpty(mod?.AAs) && null == mod?.Terminus)
                {
                    if (!string.IsNullOrEmpty(modHidden.AAs) || modHidden.Terminus.HasValue)
                    {
                        return modHidden;
                    }
                }
            }

            return mod ?? modHidden;
        }

        private static void AddMod(UniModModificationData data)
        {
            bool isVariable = data.Structural; // Most structural modifications are variable by default
            if (isVariable)
            {
                int[] alkylationIds = 
                {
                    4,  // Carbamidomethyl
                    6,  // Carboxymethyl
                    24, // Propionamide
                    893,    // CarbamidomethylDTT
                    894,    // CarboxymethylDTT
                    1290,   // Dicarbamidomethyl
                };
                // Except Cysteine alkylation modifications
                if (data.ID.HasValue && alkylationIds.Contains(data.ID.Value) && Equals(data.AAs, @"C"))
                    isVariable = false;
                // And loss-only modifications like Ammonia and Water Loss
                if (data.Losses != null && data.Losses.Length > 0 && data.Formula == null)
                    isVariable = false;
                // And isobaric tagging modifications like TMT, iTRAQ, mTRAQ, ICAT (unclear this is the right default)
                // Jimmy says many people search with the mods on variable to assess labeling efficiency
                // But Philip thinks they are better treated as fixed modifications by default
                // NOTE: TMT has variants like "shTMT" (super heavy), while the others have names that start with their monikers
                if (data.Name.Contains(@"TMT") || data.Name.StartsWith(@"iTRAQ") ||
                    data.Name.StartsWith(@"mTRAQ") || data.Name.StartsWith(@"ICAT"))
                    isVariable = false;
                // Asked Mascot Team. They said they have no default and require users to choose
            }

            var newMod = new StaticMod(data.Name, data.AAs, data.Terminus, isVariable, data.Formula, data.LabelAtoms,
                                       RelativeRT.Matching, null, null, data.Losses, data.ID,
                                       data.ShortName);
            if (data.ID.HasValue && data.ShortName != null)
            {
                int id;
                string shortName = data.ShortName.ToLower();
                if (!DictShortNamesToUniMod.TryGetValue(shortName, out id))
                {
                    DictShortNamesToUniMod.Add(shortName, data.ID.Value);    
                }
                // Short mods and unimod ID's need to match up
                // This error should never be seen by users
                else if (id != data.ID.Value)
                {
                    throw new InvalidDataException(@"Short mod names and unimod ID's must be consistent");
                }
            }
            AddMod(newMod, data.ID, data.Structural, data.Hidden);
        }

        private static void AddMod(StaticMod mod, int? id, bool structural, bool hidden)
        {
            // Add to dictionary by name.
            Dictionary<string, StaticMod> dictNames;
            if (structural)
                dictNames = hidden ? DictHiddenStructuralModNames : DictStructuralModNames;
            else
                dictNames = hidden ? DictHiddenIsotopeModNames : DictIsotopeModNames;
            dictNames.Add(mod.Name, mod);
            
            bool allAas = mod.AAs == null;
            IEnumerable<char> aas = allAas ? AMINO_ACIDS : mod.AminoAcids;
            foreach(char aa in aas)
            {
                // Add to mass lookup.
                if (hidden)
                {
                    MassLookupHidden.Add(aa, mod, structural, true);
                }
                else
                {
                    MassLookup.Add(aa, mod, structural, true);
                }

                // Add to dictionary by ID.
                if (id == null)
                    continue;
                SetUniModIds.Add(id.Value);
                var idKey = new UniModIdKey
                {
                    Id = (int) id,
                    Aa = aa,
                    AllAas = allAas,
                    Terminus = mod.Terminus
                };
                if (!DictUniModIds.ContainsKey(idKey))
                    DictUniModIds.Add(idKey, mod);
            }
        }

        /// <summary>
        /// Searches for A UniMod modification by name.
        /// </summary>
        public static StaticMod GetModification(string modName, out bool structural)
        {
            structural = true;
            var mod = GetModification(modName, true);
            if(mod != null)
                return mod;
            structural = false;
            return GetModification(modName, false);
        }

        public static StaticMod GetModification(string modName, bool structural)
        {
            if (Equals(modName, StaticModList.LEGACY_DEFAULT_NAME))
                modName = StaticModList.DEFAULT_NAME;
            StaticMod mod;
            var dict = structural ? DictStructuralModNames : DictIsotopeModNames;
            var hiddenDict = structural ? DictHiddenStructuralModNames : DictHiddenIsotopeModNames;
            dict.TryGetValue(modName, out mod);
            if (mod == null)
                hiddenDict.TryGetValue(modName, out mod);
            return mod;
        }

        public static bool IsStructuralModification(string modName)
        {
            return DictStructuralModNames.ContainsKey(modName) || DictHiddenStructuralModNames.ContainsKey(modName);
        }

        /// <summary>
        /// True for a modification in the hidden half of the UniMod table, the uncommon sites of
        /// a modification: Acetyl (T) is hidden where Acetyl (N-term) is not. Matching a mass
        /// prefers a site that is not hidden, see <see cref="MatchModificationMass"/>.
        /// </summary>
        public static bool IsHiddenModification(string modName)
        {
            return DictHiddenStructuralModNames.ContainsKey(modName) ||
                   DictHiddenIsotopeModNames.ContainsKey(modName);
        }

        public static bool IsValidUnimodId(int id)
        {
            return SetUniModIds.Contains(id);
        }

        /// <summary>
        /// Searches for a UniMod modification by modification definition. With
        /// <paramref name="ignoreLosses"/>, a definition no modification matches exactly is matched
        /// again with neither side's neutral losses, for a caller to which only the modification's
        /// formula, amino acids and terminus matter.
        /// </summary>
        public static StaticMod FindMatchingStaticMod(StaticMod modToMatch, bool structural, bool ignoreLosses = false)
        {
            var dict = structural ? DictStructuralModNames : DictIsotopeModNames;
            var hiddenDict = structural ? DictHiddenStructuralModNames : DictHiddenIsotopeModNames;
            var mods = dict.Values.Concat(hiddenDict.Values).ToArray();
            var match = mods.FirstOrDefault(mod => mod.Equivalent(modToMatch));
            // A loss-only modification (Water Loss (D, E, S, T)) has nothing left to match without its losses
            if (match != null || !ignoreLosses || !modToMatch.HasMod)
                return match;
            modToMatch = WithoutLosses(modToMatch);
            return mods.Where(mod => mod.HasMod).FirstOrDefault(mod => WithoutLosses(mod).Equivalent(modToMatch));
        }

        private static StaticMod WithoutLosses(StaticMod mod)
        {
            return mod.HasLoss ? mod.ChangeLosses(null) : mod;
        }

        public static bool ValidateID(StaticMod mod)
        {
            if (INITIALIZING || !mod.UnimodId.HasValue)
                return true;
            var idKey = new UniModIdKey
            {
                Aa = mod.AAs == null ? 'A' : mod.AminoAcids.First(),
                AllAas = mod.AAs == null,
                Id = mod.UnimodId.Value,
                Terminus = mod.Terminus
            };
            StaticMod unimod;
            return DictUniModIds.TryGetValue(idKey, out unimod) 
                && Equals(mod.Name, unimod.Name) 
                && mod.Equivalent(unimod);
        }

        public struct UniModIdKey : IEquatable<UniModIdKey>
        {
            public int Id { get; set; }
            public char Aa { get; set; }
            public bool AllAas { get; set; }
            public ModTerminus? Terminus { get; set; }

            public bool Equals(UniModIdKey other)
            {
                return Id == other.Id && Aa == other.Aa && AllAas == other.AllAas && Terminus == other.Terminus;
            }

            public override bool Equals(object obj)
            {
                return obj is UniModIdKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    var hashCode = Id;
                    hashCode = (hashCode * 397) ^ Aa.GetHashCode();
                    hashCode = (hashCode * 397) ^ AllAas.GetHashCode();
                    hashCode = (hashCode * 397) ^ Terminus.GetHashCode();
                    return hashCode;
                }
            }
        }
    }

    public struct UniModModificationData
    {
        public string Name { get; set; }
        public string AAs { get; set; }
        public ModTerminus? Terminus { get; set; }
        public LabelAtoms LabelAtoms { get; set; }
        public string Formula { get; set; }
        public FragmentLoss[] Losses { get; set; }
        public int? ID { get; set; }
        public bool Structural { get; set; }
        public bool Hidden { get; set; }
        public string ShortName { get; set; }
    }

    public class ModMassLookup
    {
        private static readonly SequenceMassCalc CALC = new SequenceMassCalc(MassType.Monoisotopic);
        private readonly AAMassLookup[] _aaMassLookups;
        private bool _completed;

        private int ToStructuralIndex(char aa)
        {
            char c = char.ToLowerInvariant(aa);
            // Check range, because we used to use Char.ToLower(), which had problems with Turkish I
            if ('a' > c || c > 'z')
                throw new ArgumentOutOfRangeException(string.Format(@"Error converting {0} to {1}.", aa, c));
            return c;
        }

        private int ToIsotopeIndex(char aa)
        {
            char c = char.ToUpperInvariant(aa);
            // Check range, because we used to use Char.ToLower(), which had problems with Turkish i
            if ('A' > c || c > 'Z')
                throw new ArgumentOutOfRangeException(string.Format(@"Error converting {0} to {1}.", aa, c));
            return c;
        }

        public ModMassLookup()
        {
            _aaMassLookups = new AAMassLookup[128];
            foreach (char aa in UniMod.AMINO_ACIDS)
            {
                _aaMassLookups[aa] = new AAMassLookup();
                _aaMassLookups[Char.ToLowerInvariant(aa)] = new AAMassLookup();
            }
        }

        public void Add(char aa, StaticMod mod, bool structural, bool allowDuplicates)
        {
            if (_completed)
                throw new InvalidOperationException(DocSettingsResources.ModMassLookup_Add_Invalid_attempt_to_add_data_to_completed_MassLookup);
            // If structural, store in lowercase AA.
            _aaMassLookups[structural ? ToStructuralIndex(aa) : ToIsotopeIndex(aa)]
                .Add(CALC.GetModMass(aa, mod), mod, allowDuplicates);
        }

        public StaticMod MatchModificationMass(double mass, char aa, int roundTo, bool structural,
            ModTerminus? terminus, bool specific)
        {
            if (!_completed)
                throw new InvalidOperationException(DocSettingsResources.ModMassLookup_MatchModificationMass_Invalid_attempt_to_access_incomplete_MassLookup);
            var massLookup = _aaMassLookups[structural ? ToStructuralIndex(aa) : ToIsotopeIndex(aa)];
            return massLookup != null ? massLookup.ClosestMatch(new MassModification(mass, roundTo), terminus, specific) : null;
        }

        public void Complete()
        {
            foreach (char aa in UniMod.AMINO_ACIDS)
            {
                _aaMassLookups[ToStructuralIndex(aa)].Sort();
                _aaMassLookups[ToIsotopeIndex(aa)].Sort();
            }
            _completed = true;
        }
    }

    public class AAMassLookup
    {
        private readonly List<KeyValuePair<double, StaticMod>> _listMasses =
            new List<KeyValuePair<double, StaticMod>>();
        private readonly List<KeyValuePair<double, StaticMod>> _listCTerminalMasses =
            new List<KeyValuePair<double, StaticMod>>();
        private readonly List<KeyValuePair<double, StaticMod>> _listNTerminalMasses =
            new List<KeyValuePair<double, StaticMod>>();
        private readonly List<KeyValuePair<double, StaticMod>> _listAllAAsMasses =
            new List<KeyValuePair<double, StaticMod>>();

        private static readonly IComparer<KeyValuePair<double, StaticMod>> MASS_COMPARER = new MassComparer();

        public void Add(double mass, StaticMod mod, bool allowDuplicates)
        {
            var list = _listMasses;
            switch (mod.Terminus)
            {
                case null:
                    if (string.IsNullOrEmpty(mod.AAs))
                        list = _listAllAAsMasses;
                    break;
                case ModTerminus.C:
                    list = _listCTerminalMasses;
                    break;
                case ModTerminus.N:
                    list = _listNTerminalMasses;
                    break;
            }
            if (allowDuplicates || !list.Contains(pair => pair.Key == mass))
                list.Add(new KeyValuePair<double, StaticMod>(mass, mod));

        }

        public void Sort()
        {
            _listMasses.Sort(MASS_COMPARER);
            _listCTerminalMasses.Sort(MASS_COMPARER);
            _listNTerminalMasses.Sort(MASS_COMPARER);
            _listAllAAsMasses.Sort(MASS_COMPARER);
        }

        public StaticMod ClosestMatch(MassModification massModification, ModTerminus? terminus, bool specific)
        {
            return specific
               ? ClosestMatchSpecific(massModification, terminus)
               : ClosestMatchGeneral(massModification, terminus);
        }

        public StaticMod ClosestMatchSpecific(MassModification massModification, ModTerminus? terminus)
        {
            // Order of preference: matches that specific amino acids
            StaticMod match = ClosestMatch(_listMasses, massModification);
            // Terminal matches
            if (match == null && terminus != null)
            {
                match = ClosestMatch(terminus == ModTerminus.C ? _listCTerminalMasses : _listNTerminalMasses, massModification);
            }
            // Matches that apply to all amino acids
            return match ?? ClosestMatch(_listAllAAsMasses, massModification);
        }

        public StaticMod ClosestMatchGeneral(MassModification massModification, ModTerminus? terminus)
        {
            StaticMod match = ClosestMatch(_listAllAAsMasses, massModification);
            if (match == null && terminus != null)
            {
                match = ClosestMatch(terminus == ModTerminus.C ? _listCTerminalMasses : _listNTerminalMasses, massModification);
            }
            return match ?? ClosestMatch(_listMasses, massModification);
        }

        private static StaticMod ClosestMatch(List<KeyValuePair<double, StaticMod>> listSearch, MassModification massModification)
        {
            if (listSearch.Count == 0)
                return null;
            int i = listSearch.BinarySearch(new KeyValuePair<double, StaticMod>(massModification.Mass, null), MASS_COMPARER);
            i = i < 0 ? ~i : i;
            var match = listSearch[i == listSearch.Count ? i - 1 : i];
            if (massModification.Matches(new MassModification(match.Key, UniMod.UNIMOD_PRECISION)))
                return match.Value;
            if (i > 0)
            {
                match = listSearch[i - 1];
                if (massModification.Matches(new MassModification(match.Key, UniMod.UNIMOD_PRECISION)))
                    return match.Value;
            }
            return null;
        }

        internal class MassComparer : IComparer<KeyValuePair<double, StaticMod>>
        {
            public int Compare(KeyValuePair<double, StaticMod> s1, KeyValuePair<double, StaticMod> s2)
            {
                return Comparer<double>.Default.Compare(s1.Key, s2.Key);
            }
        }
    }
}
//Impossible Modification: Label:13C(8)15N(2) (R)
//Unable to match: Acetyl (Protein N-term)
//Unable to match: Amidated (Protein C-term)
//Unable to match: Formyl (Protein N-term)
//Unable to match: ICPL (Protein N-term)
//Unable to match: ICPL:13C(6) (Protein N-term)
//Unable to match: ICPL:13C(6)2H(4) (Protein N-term)
//Unable to match: ICPL:2H(4) (Protein N-term)
//Unable to match: AEBS (Protein N-term)
//Unable to match: BDMAPP (Protein N-term)
//Unable to match: Biotin-PEO-Amine (Protein C-term)
//Unable to match: CAMthiopropanoyl (Protein N-term)
//Unable to match: Cholesterol (Protein C-term)
//Unable to match: Delta:H(2)C(2) (Protein N-term)
//Unable to match: Delta:H(4)C(3) (Protein N-term)
//Unable to match: Dimethyl:2H(4) (Protein N-term)
//Unable to match: DTBP (Protein N-term)
//Unable to match: Ethyl (Protein N-term)
//Unable to match: FormylMet (Protein N-term)
//Unable to match: Glu (Protein C-term)
//Unable to match: Glucuronyl (Protein N-term)
//Unable to match: GluGlu (Protein C-term)
//Unable to match: GluGluGlu (Protein C-term)
//Unable to match: GluGluGluGlu (Protein C-term)
//Unable to match: GPIanchor (Protein C-term)
//Unable to match: LG-Hlactam-K (Protein N-term)
//Unable to match: LG-lactam-K (Protein N-term)
//Unable to match: Methyl (Protein N-term)
//Unable to match: Microcin (Protein C-term)
//Unable to match: MicrocinC7 (Protein C-term)
//Unable to match: Palmitoyl (Protein N-term)
//Unable to match: Succinyl (Protein N-term)
//Unable to match: Xlink:DMP (Protein N-term)
//Unable to match: Xlink:DMP-s (Protein N-term)

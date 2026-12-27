/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using System.Linq;
using pwiz.Common.Collections;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Crosslinking
{
    /// <summary>
    /// Turns the peptides linked to a peptide, and the crosslinks between them, as a user enters them, into the
    /// peptide's modifications.
    /// </summary>
    public class LinkedPeptidesEditor
    {
        private readonly SrmSettings _settings;
        private readonly PeptideStructure _originalStructure;

        public enum Column { crosslinker, peptide1, amino_acid1, peptide2, amino_acid2 }

        public enum ProblemType
        {
            invalid_crosslinker, invalid_peptide, blank_position, invalid_position, cannot_attach, same_ends, position_used
        }

        /// <summary>What is wrong with one value of a <see cref="CrosslinkRow"/>.</summary>
        public class Problem
        {
            public Problem(Column column, ProblemType type)
            {
                Column = column;
                Type = type;
            }

            public Column Column { get; }
            public ProblemType Type { get; }
        }

        public LinkedPeptidesEditor(SrmSettings settings, PeptideStructure peptideStructure)
        {
            _settings = settings;
            _originalStructure = peptideStructure;
            Crosslinkers = GetAvailableCrosslinkers(settings, peptideStructure).ToDictionary(mod => mod.Name);
        }

        /// <summary>The crosslinkers which can be used, by name.</summary>
        public IDictionary<string, StaticMod> Crosslinkers { get; }

        private static IEnumerable<StaticMod> GetAvailableCrosslinkers(SrmSettings settings, PeptideStructure peptideStructure)
        {
            var names = new HashSet<string>();
            var crosslinkers = settings.PeptideSettings.Modifications.StaticModifications
                .Concat(Settings.Default.StaticModList)
                .Where(mod => mod.IsCrosslinker);
            // Also, include any non-crosslinker modifications which are currently being used as a crosslinker in this peptide
            crosslinkers = crosslinkers.Concat(peptideStructure.Crosslinks.Select(link => link.Crosslinker));
            foreach (var mod in crosslinkers)
            {
                if (!names.Add(mod.Name))
                {
                    continue;
                }

                yield return mod;
            }
        }

        /// <summary>
        /// The text for a position in a peptide, empty for none, with the position itself.
        /// </summary>
        public static KeyValuePair<string, int> MakeAaIndexOption(string peptideSequence, int aaIndex)
        {
            string displayText;
            if (aaIndex == -1)
            {
                displayText = "";
            }
            else if (peptideSequence == null || peptideSequence.Length <= aaIndex)
            {
                displayText = @"<" + (aaIndex + 1) + @">";
            }
            else
            {
                displayText = (aaIndex + 1) + @":" + peptideSequence[aaIndex];
            }
            return new KeyValuePair<string, int>(displayText, aaIndex);
        }

        /// <summary>
        /// Makes a crosslink, or returns null when the row has no crosslinker or something wrong with it, which is
        /// added to <paramref name="problems"/>.
        /// </summary>
        /// <param name="peptideSequences">The main peptide and those linked to it</param>
        /// <param name="allSites">The positions other crosslinks use, to which those of this one are added</param>
        /// <param name="row">The crosslink</param>
        /// <param name="problems">Gets what is wrong with the row</param>
        public Crosslink MakeCrosslink(IList<string> peptideSequences, HashSet<CrosslinkSite> allSites, CrosslinkRow row, IList<Problem> problems)
        {
            if (string.IsNullOrEmpty(row.Crosslinker))
                return null;
            if (!Crosslinkers.TryGetValue(row.Crosslinker, out var crosslinker))
                problems.Add(new Problem(Column.crosslinker, ProblemType.invalid_crosslinker));

            var siteTuples = new[]
            {
                Tuple.Create(row.PeptideIndex1, row.AaIndex1, Column.peptide1, Column.amino_acid1),
                Tuple.Create(row.PeptideIndex2, row.AaIndex2, Column.peptide2, Column.amino_acid2)
            };
            bool singlePeptide = peptideSequences.Count == 1;
            var sites = new List<CrosslinkSite>();
            foreach (var siteTuple in siteTuples)
            {
                int peptideIndex = singlePeptide ? 0 : siteTuple.Item1;
                if (peptideIndex < 0 || peptideIndex >= peptideSequences.Count)
                {
                    problems.Add(new Problem(siteTuple.Item3, ProblemType.invalid_peptide));
                    continue;
                }

                var peptideSequence = peptideSequences[peptideIndex];
                int aaIndex = siteTuple.Item2;
                if (aaIndex < 0)
                {
                    problems.Add(new Problem(siteTuple.Item4, ProblemType.blank_position));
                    continue;
                }
                if (aaIndex >= peptideSequence.Length)
                {
                    problems.Add(new Problem(siteTuple.Item4, ProblemType.invalid_position));
                    continue;
                }

                if (crosslinker != null && !crosslinker.IsApplicableCrosslink(peptideSequence, aaIndex))
                    problems.Add(new Problem(siteTuple.Item4, ProblemType.cannot_attach));

                if (problems.Count == 0)
                {
                    var site = new CrosslinkSite(peptideIndex, aaIndex);
                    if (sites.Contains(site))
                        problems.Add(new Problem(siteTuple.Item4, ProblemType.same_ends));
                    sites.Add(site);
                    if (!allSites.Add(site))
                        problems.Add(new Problem(siteTuple.Item4, ProblemType.position_used));
                }
            }

            return problems.Count == 0 && sites.Count == 2 ? new Crosslink(crosslinker, sites) : null;
        }

        /// <summary>
        /// The modifications of the main peptide with these peptides linked to it, or null when the crosslinks do not
        /// connect all of them.
        /// </summary>
        /// <param name="linkedPeptides">The peptides linked to the main one</param>
        /// <param name="linkedExplicitMods">The modifications of each, null for those the document gives it</param>
        /// <param name="crosslinks">The crosslinks between all of the peptides</param>
        public ExplicitMods MakeExplicitMods(IList<Peptide> linkedPeptides, IEnumerable<ExplicitMods> linkedExplicitMods, IList<Crosslink> crosslinks)
        {
            var aaIndexesByPeptideIndex = crosslinks.SelectMany(link => link.Sites).Distinct()
                .ToLookup(site => site.PeptideIndex, site => site.AaIndex);
            var linkedMods = linkedExplicitMods.Select((explicitMods, i) =>
                explicitMods ?? GetDefaultExplicitMods(linkedPeptides[i], aaIndexesByPeptideIndex[i + 1].ToHashSet())).ToList();
            var crosslinkStructure = new CrosslinkStructure(linkedPeptides, linkedMods, crosslinks);
            if (!crosslinkStructure.IsConnected())
                return null;

            var mainExplicitMods = _originalStructure.ExplicitModList[0] ??
                                   GetDefaultExplicitMods(_originalStructure.Peptides[0], aaIndexesByPeptideIndex[0].ToHashSet());
            return RemoveModificationsOnCrosslinks(mainExplicitMods.ChangeCrosslinkStructure(crosslinkStructure));
        }

        /// <summary>
        /// A linked peptide by itself, for its other modifications to be edited, with a crosslink with one end at each
        /// position used by one.
        /// </summary>
        /// <param name="peptide">The linked peptide</param>
        /// <param name="peptideIndex">Its index, that of the main peptide being zero</param>
        /// <param name="explicitMods">Its modifications, or null for those the document gives it</param>
        /// <param name="crosslinkRows">The crosslinks between all of the peptides</param>
        public PeptideDocNode MakeLinkedPeptideNode(Peptide peptide, int peptideIndex, ExplicitMods explicitMods, IEnumerable<CrosslinkRow> crosslinkRows)
        {
            var crosslinkedSites = new Dictionary<int, StaticMod>();
            foreach (var row in crosslinkRows)
            {
                if (string.IsNullOrEmpty(row.Crosslinker) || !Crosslinkers.TryGetValue(row.Crosslinker, out var crosslinker))
                    continue;
                foreach (var site in row.ListSites().Where(site => site.Key == peptideIndex))
                {
                    int aaIndex = site.Value;
                    if (!crosslinkedSites.ContainsKey(aaIndex) && crosslinker.IsApplicableCrosslink(peptide.Sequence, aaIndex))
                        crosslinkedSites.Add(aaIndex, crosslinker);
                }
            }

            explicitMods = explicitMods ?? GetDefaultExplicitMods(peptide, crosslinkedSites.Keys);
            explicitMods = explicitMods.ChangeStaticModifications((explicitMods.StaticModifications ?? new ExplicitMod[0])
                .Where(mod => !crosslinkedSites.ContainsKey(mod.IndexAA)).ToList());
            explicitMods = explicitMods.ChangeCrosslinkStructure(new CrosslinkStructure(new Peptide[0],
                crosslinkedSites.Select(kvp => new Crosslink(kvp.Value, ImmutableList.Singleton(new CrosslinkSite(0, kvp.Key))))));
            return new PeptideDocNode(peptide, explicitMods);
        }

        private ExplicitMods RemoveModificationsOnCrosslinks(ExplicitMods explicitMods)
        {
            var originalCrosslinkSites =
                _originalStructure.Crosslinks.SelectMany(link => link.Sites).ToHashSet();
            var newCrosslinkSites = explicitMods.CrosslinkStructure.Crosslinks.SelectMany(link => link.Sites)
                .Except(originalCrosslinkSites).ToHashSet();
            explicitMods = RemoveStaticModsFromSites(explicitMods, 0, newCrosslinkSites);
            var peptideStructure = explicitMods.GetPeptideStructure();
            var newLinkedExplicitMods = new List<ExplicitMods>();
            for (int peptideIndex = 1; peptideIndex < peptideStructure.Peptides.Count; peptideIndex++)
            {
                newLinkedExplicitMods.Add(RemoveStaticModsFromSites(peptideStructure.ExplicitModList[peptideIndex], peptideIndex, newCrosslinkSites));
            }

            if (!ArrayUtil.ReferencesEqual(explicitMods.CrosslinkStructure.LinkedExplicitMods, newLinkedExplicitMods))
            {
                explicitMods = explicitMods.ChangeCrosslinkStructure(new CrosslinkStructure(explicitMods.CrosslinkStructure.LinkedPeptides,
                    newLinkedExplicitMods, explicitMods.CrosslinkStructure.Crosslinks));
            }

            return explicitMods;
        }

        private static ExplicitMods RemoveStaticModsFromSites(ExplicitMods explicitMods, int peptideIndex,
            HashSet<CrosslinkSite> sites)
        {
            if (explicitMods?.StaticModifications == null)
            {
                return explicitMods;
            }

            var newStaticMods = explicitMods.StaticModifications.Where(mod => !sites.Contains(new CrosslinkSite(peptideIndex, mod.IndexAA))).ToList();
            if (newStaticMods.Count == explicitMods.StaticModifications.Count)
            {
                return explicitMods;
            }

            return explicitMods.ChangeStaticModifications(newStaticMods);
        }

        private ExplicitMods GetDefaultExplicitMods(Peptide peptide, ICollection<int> crosslinkedAaIndexes)
        {
            var modifiedSequence = ModifiedSequence.GetModifiedSequence(_settings, peptide.Sequence, null, IsotopeLabelType.light);
            var staticMods = modifiedSequence.ExplicitMods.Where(mod => !crosslinkedAaIndexes.Contains(mod.IndexAA))
                .Select(mod=>mod.ExplicitMod)
                .ToList();
            return new ExplicitMods(peptide, staticMods, null);
        }
    }

    /// <summary>
    /// A crosslink as a user enters it: the name of its crosslinker, and the peptide and position of each end, -1
    /// until chosen.
    /// </summary>
    public class CrosslinkRow
    {
        public CrosslinkRow()
        {
            PeptideIndex1 = -1;
            PeptideIndex2 = -1;
            AaIndex1 = -1;
            AaIndex2 = -1;
        }
        public string Crosslinker { get; set; }
        public int PeptideIndex1 { get; set; }
        public int AaIndex1 { get; set; }
        public int PeptideIndex2 { get; set; }
        public int AaIndex2 { get; set; }

        public IReadOnlyList<KeyValuePair<int, int>> ListSites()
        {
            return ImmutableList.ValueOf(new[]
            {
                new KeyValuePair<int, int>(PeptideIndex1, AaIndex1),
                new KeyValuePair<int, int>(PeptideIndex2, AaIndex2)
            });
        }
    }
}

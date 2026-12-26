/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using pwiz.Common.SystemUtil;
using pwiz.ProteomeDatabase.API;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Proteome
{
    /// <summary>
    /// One of the proteins or peptides of the background proteome offered to complete what the user is typing.
    /// </summary>
    public class StatementCompletionItem
    {
        // Don't let the name take more than half the space for item display
        private const int MAX_NAME_LENGTH = 40;

        public ProteinMetadata ProteinInfo { get; private set; }
        public string Peptide { get; private set; }
        public string SearchText { get; private set; }

        /// <summary>The name shown for the item, where <see cref="SearchText"/> is highlighted.</summary>
        public string Text { get; private set; }
        /// <summary>What is shown after the name.</summary>
        public string Description { get; private set; }
        /// <summary>The part of the description to highlight, or null.</summary>
        public string DescriptionHighlight { get; private set; }
        public string ToolTipText { get; private set; }

        /// <summary>The text that chooses the item, which <see cref="NewTargetText"/> understands.</summary>
        public override string ToString()
        {
            if (Peptide == null)
            {
                return ProteinInfo.Name;
            }
            return Peptide + FastaSequence.PEPTIDE_SEQUENCE_SEPARATOR + ProteinInfo.Name;
        }

        /// <summary>
        /// Create the ordered list of dropdown items, with a rational sort order:
        ///   First present any sequence matches, sorted by sequence
        ///   Then present any name, accession, gene, preferredname, or species metadata matches, sorted by the matched metadata field
        ///   Then present any matches against the description field, sorted by the description text starting at the match location
        /// </summary>
        public static IList<StatementCompletionItem> CreateItems(ICollection<ProteinMatch> matches, string searchText,
            ProteinMatchTypes matchTypes, PeptideSettings peptideSettings, int maxCount)
        {
            var items = new SortedList<string, StatementCompletionItem>();
            var setUsedMatches = new HashSet<string>();
            if (matchTypes.Contains(ProteinMatchType.sequence))
            {
                foreach (var match in matches)
                    AddPeptides(items, setUsedMatches, match, searchText, matchTypes, peptideSettings);
            }
            if (items.Count >= maxCount)
                return items.Values.ToList();

            // Decide which field not to display on righthand side, based on what's already showing on the left due to View|Targets|By* menu
            string displayMode = Settings.Default.ShowPeptidesDisplayMode;
            var displayMatchTypes = ProteinMatchTypes.ALL;
            switch (ProteinMetadataManager.ProteinsDisplayMode(displayMode))
            {
                case ProteinMetadataManager.ProteinDisplayMode.ByName:
                    displayMatchTypes = displayMatchTypes.Except(ProteinMatchType.name);
                    break;
                case ProteinMetadataManager.ProteinDisplayMode.ByAccession:
                    displayMatchTypes = displayMatchTypes.Except(ProteinMatchType.accession);
                    break;
                case ProteinMetadataManager.ProteinDisplayMode.ByGene:
                    displayMatchTypes = displayMatchTypes.Except(ProteinMatchType.gene);
                    break;
                case ProteinMetadataManager.ProteinDisplayMode.ByPreferredName:
                    displayMatchTypes = displayMatchTypes.Except(ProteinMatchType.preferredName);
                    break;
            }

            var secondPassMatchTypes = matchTypes.Except(
                ProteinMatchType.sequence, // We already did sequence 
                ProteinMatchType.description); // And aren't ready for description
            foreach (var match in matches.Where(match => !setUsedMatches.Contains(match.Protein.Name)))
            {
                // Try matching on name, accession etc - cycle through name, accession, preferredName, gene
                foreach (ProteinMatchType tryType in secondPassMatchTypes)
                {
                    if (!match.MatchTypes.Contains(tryType))
                        continue;
                    // Show description, and any other fields we were searching on
                    var proteinInfo = match.AlternativeName ?? match.Protein.ProteinMetadata;
                    var item = new StatementCompletionItem
                    {
                        ProteinInfo = proteinInfo,
                        SearchText = searchText,
                        Text = ProteinMetadataManager.ProteinModalDisplayText(proteinInfo, displayMode),
                        Description = proteinInfo.TextForMatchTypes(match.AlternativeName != null
                            ? displayMatchTypes.Except(ProteinMatchType.name)
                            : displayMatchTypes),
                        DescriptionHighlight = searchText,
                        ToolTipText = GetDescriptionsText(match, displayMatchTypes)
                    };
                    setUsedMatches.Add(match.Protein.Name);
                    // We want the sort to be on the particular bit of metadata that we matched
                    AddItem(items, match.Protein.ProteinMetadata.TextForMatchTypes(ProteinMatchTypes.Singleton(tryType)), item);
                    break;
                }
            }
            if (items.Count >= maxCount)
                return items.Values.ToList();

            foreach (var match in matches)
            {
                if (!setUsedMatches.Contains(match.Protein.Name) && match.MatchTypes.Contains(ProteinMatchType.description))
                    AddDescriptionMatch(items, match, searchText, displayMatchTypes, displayMode);
            }
            return items.Values.ToList();
        }

        private static void AddPeptides(IDictionary<string, StatementCompletionItem> items, ISet<string> setUsedMatches, ProteinMatch match,
            string searchText, ProteinMatchTypes matchTypes, PeptideSettings peptideSettings)
        {
            FastaSequence fastaSequence;
            try
            {
                fastaSequence = new FastaSequence(@"name", @"description", Array.Empty<ProteinMetadata>(), match.Protein.Sequence);
            }
            catch (InvalidDataException)
            {
                // It's possible that the peptide sequence in the fasta file was bogus, in which case we just don't digest it.
                return;
            }
            var addedPeptideSequences = new HashSet<string>();
            foreach (var peptide in peptideSettings.Enzyme.Digest(fastaSequence, peptideSettings.DigestSettings))
            {
                if (!peptide.Sequence.StartsWith(searchText) || !addedPeptideSequences.Add(peptide.Sequence))
                    continue;
                setUsedMatches.Add(match.Protein.Name);
                // Note the leading space in this sort key - we'd like to list sequence matches first
                AddItem(items, @" ", new StatementCompletionItem
                {
                    Peptide = peptide.Sequence,
                    ProteinInfo = match.Protein.ProteinMetadata,
                    SearchText = searchText,
                    Text = peptide.Sequence,
                    Description = match.Protein.ProteinMetadata.TextForMatchTypes(matchTypes),
                    ToolTipText = GetDescriptionsText(match, matchTypes)
                });
            }
        }

        private static void AddDescriptionMatch(IDictionary<string, StatementCompletionItem> items, ProteinMatch match, string searchText,
            ProteinMatchTypes displayMatchTypes, string displayMode)
        {
            string matchName = match.Protein.Name;
            var proteinInfo = match.Protein.ProteinMetadata;
            if (matchName != null && matchName.Length > MAX_NAME_LENGTH)
                proteinInfo = proteinInfo.ChangeName(matchName.Substring(0, MAX_NAME_LENGTH) + @"...");
            var mainName = match.AlternativeDescription ?? proteinInfo;
            var item = new StatementCompletionItem
            {
                ProteinInfo = proteinInfo,
                SearchText = searchText,
                Text = ProteinMetadataManager.ProteinModalDisplayText(mainName, displayMode),
                Description = mainName.TextForMatchTypes(displayMatchTypes),
                DescriptionHighlight = searchText
            };
            if (match.Protein.AlternativeNames.Count > 0)
            {
                var alternativeNames = match.Protein.AlternativeNames.AsEnumerable();
                if (match.AlternativeDescription != null)
                    alternativeNames = alternativeNames.Prepend(proteinInfo);
                item.ToolTipText = StripTabs(TextUtil.LineSeparate(alternativeNames
                    .Where(name => name.Name != mainName.Name)
                    .Select(name => name.TextForMatchTypes(displayMatchTypes.Union(ProteinMatchType.name)))
                    .Prepend(ProteomeResources.StatementCompletionItem_Alternative_Names)));
            }
            // We want the sort to be on what we matched in the description, and what follows.
            var remains = match.Protein.ProteinMetadata.Description ?? string.Empty;
            int pos = remains.ToLower().IndexOf(searchText.ToLower(), StringComparison.Ordinal);
            if (pos > 0)
                remains = remains.Substring(pos);
            AddItem(items, remains, item);
        }

        private static void AddItem(IDictionary<string, StatementCompletionItem> items, string sortText, StatementCompletionItem item)
        {
            var key = TextUtil.SpaceSeparate(sortText, item.Text, item.ToolTipText);
            if (!items.ContainsKey(key))
                items.Add(key, item);
        }

        private static string GetDescriptionsText(ProteinMatch match, ProteinMatchTypes matchTypes)
        {
            return StripTabs(TextUtil.LineSeparate(match.Protein.AlternativeNames.Prepend(match.Protein.ProteinMetadata)
                .Select(name => name.TextForMatchTypes(matchTypes))
                .Prepend(ProteomeResources.StatementCompletionItem_Descriptions)));
        }

        private static string StripTabs(string str)
        {
            return str.Replace(TextUtil.SEPARATOR_TSV, TextUtil.SEPARATOR_SPACE);
        }
    }
}

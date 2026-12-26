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
using System.Collections.Generic;
using pwiz.ProteomeDatabase.API;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Proteome
{
    /// <summary>
    /// A helper class for associating peptides to proteins in the background proteome. Used across multiple forms.
    /// </summary>
    public class AssociateProteinsHelper
    {
        private SrmDocument _docCurrent;
        public List<string> proteinNames { get; private set;}
        public List<Protein> proteins { get; private set; }
        public int numUnmatched { get; private set;}
        public int numMultipleMatches { get; private set; }
        public int numFiltered{ get; private set; }

        public AssociateProteinsHelper(SrmDocument document)
        {
            proteinNames = new List<string>();
            _docCurrent = document;
            numUnmatched = 0;
            numFiltered = 0;
            numMultipleMatches = 0;
        }

        /// <summary>
        /// What to do with a peptide that matches more than one protein, as the user last chose it.
        /// </summary>
        public static BackgroundProteome.DuplicateProteinsFilter FilterMultipleProteinMatches
        {
            get
            {
                return Helpers.ParseEnum(Settings.Default.LibraryPeptidesAddDuplicatesEnum,
                                         BackgroundProteome.DuplicateProteinsFilter.AddToAll);
            }
        }

        /// <summary>
        /// Determine the correct action to associate a peptide and update our count of filtered peptides,
        /// unmatched peptides, and peptides with multiple matches
        /// </summary>
        /// <param name="proteinName">The protein name listed in the data</param>
        /// <param name="pepModSequence">Modified sequence of the peptide to be associated</param>
        /// <param name="seenPepSeq">Peptide sequences we have already seen in the data</param>
        /// <param name="keepAllPeptides">Keep peptides that have multiple matches or no matches</param>
        /// <param name="dictSequenceProteins">Optional prefetched mapping of stripped peptides to proteins</param>
        /// <returns></returns>
        public AssociateAction DetermineAssociateAction(string proteinName, string pepModSequence, HashSet<string> seenPepSeq,
            bool keepAllPeptides, IDictionary<string, List<Protein>> dictSequenceProteins = null)
        {

            // Only enumerate the proteins if the user has not specified a protein.
            if (!string.IsNullOrEmpty(proteinName))
                return AssociateAction.do_not_associate;

            // If there is no peptide sequence and no protein, remove this entry.
            if (string.IsNullOrEmpty(pepModSequence))
            {
                return AssociateAction.remove;
            }

            string peptideSequence = FastaSequence.StripModifications(pepModSequence);

            // Check to see if this is a new sequence because we don't want to count peptides more than once for
            // the FilterMatchedPeptidesDlg.
            bool newSequence = !seenPepSeq.Contains(peptideSequence);
            if (newSequence)
            {
                // If we are not keeping filtered peptides, and this peptide does not match current filter
                // settings, remove this peptide.
                if (!FastaSequence.IsExSequence(peptideSequence))
                {
                    return AssociateAction.throw_exception;
                }
                seenPepSeq.Add(peptideSequence);
            }

            if (dictSequenceProteins != null && dictSequenceProteins.TryGetValue(peptideSequence, out var proteinList))
            {
                proteinNames = proteinList.ConvertAll(p => p.Name);
            }
            else
            {
                proteinNames = GetProteinNamesForPeptideSequence(peptideSequence, _docCurrent, out proteinList);
            }
            proteins = proteinList;

            bool isUnmatched = proteinNames == null || proteinNames.Count == 0;
            bool hasMultipleMatches = proteinNames != null && proteinNames.Count > 1;
            bool isFiltered = !_docCurrent.Settings.Accept(peptideSequence);

            if (newSequence)
            {
                numUnmatched += isUnmatched ? 1 : 0;
                numMultipleMatches += hasMultipleMatches ? 1 : 0;
                numFiltered += isFiltered ? 1 : 0;
            }

            // No protein matches found, so we do not need to enumerate this peptide.
            if (isUnmatched)
            {
                // If we are not keeping unmatched peptides, then remove this peptide.
                if (!keepAllPeptides && !Settings.Default.LibraryPeptidesAddUnmatched)
                    return AssociateAction.remove;
                // Even if we are keeping this peptide, it has no matches so we don't enumerate it.
                return AssociateAction.do_not_associate;
            }

            // If there are multiple protein matches, and we are filtering such peptides, remove this peptide.
            if (!keepAllPeptides &&
                (hasMultipleMatches && FilterMultipleProteinMatches == BackgroundProteome.DuplicateProteinsFilter.NoDuplicates)
                || (isFiltered && !Settings.Default.LibraryPeptidesKeepFiltered))
            {
                return AssociateAction.remove;
            }

            // Only using the first occurrence.
            if (!keepAllPeptides && FilterMultipleProteinMatches == BackgroundProteome.DuplicateProteinsFilter.FirstOccurence)
                return AssociateAction.first_occurrence;
            // Finally, enumerate all proteins for this peptide.
            return AssociateAction.all_occurrences;
        }

        public static List<string> GetProteinNamesForPeptideSequence(string peptideSequence, SrmDocument document, out List<Protein> proteinList)
        {
            proteinList = new List<Protein>();
            var backgroundProteome = document.Settings.PeptideSettings.BackgroundProteome;
            if (backgroundProteome.IsNone)
            {
                return null;
            }
            using (var proteomeDb = backgroundProteome.OpenProteomeDb())
            {
                var digestion = backgroundProteome.GetDigestion(proteomeDb, document.Settings.PeptideSettings);
                if (digestion == null)
                {
                    return null;
                }
                proteinList = digestion.GetProteinsWithSequence(peptideSequence);
                return proteinList.ConvertAll(protein => protein.Name);
            }
        }

        public enum AssociateAction
        {
            remove,
            do_not_associate,
            first_occurrence,
            all_occurrences,
            throw_exception
        }
    }
}

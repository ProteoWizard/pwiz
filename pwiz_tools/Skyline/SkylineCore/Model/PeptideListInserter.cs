/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using pwiz.ProteomeDatabase.API;
using pwiz.Skyline.Model.Crosslinking;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// Adds a list of peptides to a document. Each row of the list has a peptide sequence, which may have
    /// modifications, and the name of a protein, which may be empty. A peptide goes into the protein or the
    /// peptide list of that name, which is added to the document if it lacks it. With no name it goes into the
    /// selected peptide list, or the last one of the document, or a new one. The modifications the sequences
    /// have are matched to those of the document, of the user's settings, and of Unimod. A row with
    /// neither a sequence nor a name is ignored. When a row cannot be added, <see cref="Error"/> says why and
    /// <see cref="ErrorRow"/> which row.
    /// </summary>
    public class PeptideListInserter
    {
        public enum ErrorType
        {
            none,
            blank_sequence,
            invalid_characters,
            unsupported_crosslink,
            unmatched_modifications,
            not_in_protein,
            uninterpretable_modifications
        }

        private readonly IList<KeyValuePair<string, string>> _rows;

        /// <summary>
        /// Takes the rows to add, each a peptide sequence and a protein name.
        /// </summary>
        public PeptideListInserter(IEnumerable<KeyValuePair<string, string>> rows)
        {
            _rows = rows.Select(row => new KeyValuePair<string, string>(row.Key ?? string.Empty, row.Value ?? string.Empty)).ToArray();
            ErrorRow = -1;
        }

        public ErrorType Error { get; private set; }

        /// <summary>
        /// The index of the row the error is in, or -1 when it is in no one row.
        /// </summary>
        public int ErrorRow { get; private set; }

        /// <summary>
        /// The text of the error for <see cref="ErrorType.unmatched_modifications"/>, which lists the
        /// modifications that could not be matched.
        /// </summary>
        public string ErrorMessage { get; private set; }

        /// <summary>
        /// The modifications matched to Unimod definitions that neither the document nor the user's settings
        /// have, as text to show, or empty. Set by <see cref="AddPeptides"/>.
        /// </summary>
        public string FoundMatches { get; private set; }

        /// <summary>
        /// The sequences of the rows that have one, first row first.
        /// </summary>
        public IEnumerable<string> Sequences
        {
            get { return _rows.Select(row => row.Key).Where(sequence => !string.IsNullOrEmpty(sequence)); }
        }

        /// <summary>
        /// Returns the document with the peptides added, or null after setting <see cref="Error"/>. When
        /// peptides were added and <paramref name="validating"/> is false, the modifications they use become
        /// modifications of the document and of the user's settings. The selected path becomes that of the
        /// last protein or peptide list added to the document.
        /// </summary>
        public SrmDocument AddPeptides(SrmDocument document, bool validating, ref IdentityPath selectedPath)
        {
            Error = ErrorType.none;
            ErrorRow = -1;
            ErrorMessage = null;
            FoundMatches = null;

            var matcher = new ModificationMatcher();
            var listPeptideSequences = ListPeptideSequences();
            if (listPeptideSequences == null)
                return null;
            try
            {
                matcher.CreateMatches(document.Settings, listPeptideSequences, Settings.Default.StaticModList,
                    Settings.Default.HeavyModList);
            }
            catch (FormatException e)
            {
                Error = ErrorType.unmatched_modifications;
                ErrorMessage = e.Message;
                return null;
            }
            FoundMatches = matcher.FoundMatches;

            var backgroundProteome = document.Settings.PeptideSettings.BackgroundProteome;
            // Insert last to first so that proteins get inserted on top of each other
            // in the order they are added. Peptide insertion into peptide lists needs
            // to be carefully tracked to insert them in the order they are listed.
            int lastGroupGlobalIndex = 0, lastPeptideIndex = -1;
            for (int i = _rows.Count - 1; i >= 0; i--)
            {
                PeptideGroupDocNode peptideGroupDocNode;
                var pepModSequence = FastaSequence.NormalizeNTerminalMod(_rows[i].Key);
                var proteinName = _rows[i].Value;
                if (string.IsNullOrEmpty(pepModSequence) && string.IsNullOrEmpty(proteinName))
                    continue;
                if (string.IsNullOrEmpty(proteinName))
                {
                    peptideGroupDocNode = GetSelectedPeptideGroupDocNode(document, selectedPath);
                    if (peptideGroupDocNode != null && !peptideGroupDocNode.IsPeptideList)
                        peptideGroupDocNode = null;
                }
                else
                {
                    peptideGroupDocNode = document.MoleculeGroups.FirstOrDefault(n => Equals(proteinName, n.Name));
                }
                if (peptideGroupDocNode == null)
                {
                    if (string.IsNullOrEmpty(proteinName))
                    {
                        peptideGroupDocNode = new PeptideGroupDocNode(new PeptideGroup(),
                            document.GetPeptideGroupId(true), null, new PeptideDocNode[0]);
                    }
                    else
                    {
                        ProteinMetadata metadata = null;
                        PeptideGroup peptideGroup = backgroundProteome.IsNone
                            ? new PeptideGroup()
                            : (backgroundProteome.GetFastaSequence(proteinName, out metadata) ?? new PeptideGroup());
                        if (metadata != null)
                        {
                            peptideGroupDocNode = new PeptideGroupDocNode(peptideGroup, metadata, new PeptideDocNode[0]);
                        }
                        else
                        {
                            peptideGroupDocNode = new PeptideGroupDocNode(peptideGroup, proteinName,
                                peptideGroup.Description, new PeptideDocNode[0]);
                        }
                    }
                    // Add to the end, if no insert node
                    if (selectedPath == null || selectedPath.Depth < (int)SrmDocument.Level.MoleculeGroups)
                    {
                        document = (SrmDocument)document.Add(peptideGroupDocNode);
                    }
                    else
                    {
                        Identity toId = selectedPath.GetIdentity((int)SrmDocument.Level.MoleculeGroups);
                        document = (SrmDocument)document.Insert(toId, peptideGroupDocNode);
                    }
                    selectedPath = new IdentityPath(peptideGroupDocNode.Id);
                }
                var peptides = peptideGroupDocNode.Children.Cast<PeptideDocNode>().ToList();

                var fastaSequence = peptideGroupDocNode.PeptideGroup as FastaSequence;
                PeptideDocNode nodePepNew;
                if (fastaSequence != null)
                {
                    // Attempt to create node for error checking.
                    nodePepNew = fastaSequence.CreateFullPeptideDocNode(document.Settings,
                        new Target(FastaSequence.StripModifications(pepModSequence)));
                    if (nodePepNew == null)
                    {
                        SetError(ErrorType.not_in_protein, i);
                        return null;
                    }
                }
                // Create node using ModificationMatcher.
                nodePepNew = matcher.GetModifiedNode(pepModSequence, fastaSequence);
                if (nodePepNew == null)
                {
                    SetError(ErrorType.uninterpretable_modifications, i);
                    return null;
                }
                nodePepNew = nodePepNew.ChangeSettings(document.Settings, SrmSettingsDiff.ALL);
                // Avoid adding an existing peptide a second time.
                if (peptides.Any(nodePep => Equals(nodePep.Key, nodePepNew.Key)))
                    continue;

                if (nodePepNew.Peptide.FastaSequence != null)
                {
                    peptides.Add(nodePepNew);
                    peptides.Sort(FastaSequence.ComparePeptides);
                }
                else
                {
                    int groupGlobalIndex = peptideGroupDocNode.PeptideGroup.GlobalIndex;
                    if (groupGlobalIndex == lastGroupGlobalIndex && lastPeptideIndex != -1)
                    {
                        peptides.Insert(lastPeptideIndex, nodePepNew);
                    }
                    else
                    {
                        lastPeptideIndex = peptides.Count;
                        peptides.Add(nodePepNew);
                    }
                    lastGroupGlobalIndex = groupGlobalIndex;
                }
                var newPeptideGroupDocNode = new PeptideGroupDocNode(peptideGroupDocNode.PeptideGroup,
                    peptideGroupDocNode.Annotations, peptideGroupDocNode.Name, peptideGroupDocNode.Description,
                    peptides.ToArray(), false);
                document = (SrmDocument)document.ReplaceChild(newPeptideGroupDocNode);
            }
            if (!validating && listPeptideSequences.Count > 0)
            {
                var pepModsNew = matcher.GetDocModifications(document);
                document = document.ChangeSettings(document.Settings.ChangePeptideModifications(mods => pepModsNew));
                document.Settings.UpdateDefaultModifications(false);
            }
            return document;
        }

        private void SetError(ErrorType error, int row)
        {
            Error = error;
            ErrorRow = row;
        }

        /// <summary>
        /// Returns the sequences of the rows, last row first, or null after setting <see cref="Error"/>.
        /// </summary>
        private List<string> ListPeptideSequences()
        {
            var listSequences = new List<string>();
            for (int i = _rows.Count - 1; i >= 0; i--)
            {
                var peptideSequence = _rows[i].Key;
                var proteinName = _rows[i].Value;
                if (string.IsNullOrEmpty(peptideSequence) && string.IsNullOrEmpty(proteinName))
                    continue;
                if (string.IsNullOrEmpty(peptideSequence))
                {
                    SetError(ErrorType.blank_sequence, i);
                    return null;
                }

                CrosslinkLibraryKey crosslinkLibraryKey =
                    CrosslinkSequenceParser.TryParseCrosslinkLibraryKey(peptideSequence, 0);
                if (crosslinkLibraryKey == null)
                {
                    if (!FastaSequence.IsExSequence(peptideSequence))
                    {
                        SetError(ErrorType.invalid_characters, i);
                        return null;
                    }
                    peptideSequence = FastaSequence.NormalizeNTerminalMod(peptideSequence);
                }
                else if (!crosslinkLibraryKey.IsSupportedBySkyline())
                {
                    SetError(ErrorType.unsupported_crosslink, i);
                    return null;
                }

                listSequences.Add(peptideSequence);
            }
            return listSequences;
        }

        private static PeptideGroupDocNode GetSelectedPeptideGroupDocNode(SrmDocument document, IdentityPath selectedPath)
        {
            if (selectedPath != null && selectedPath.Depth >= (int)SrmDocument.Level.MoleculeGroups)
                return (PeptideGroupDocNode)document.FindNode(selectedPath.GetIdentity((int)SrmDocument.Level.MoleculeGroups));

            return document.MoleculeGroups.LastOrDefault();
        }
    }
}

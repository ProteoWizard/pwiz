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
using System.Linq;
using pwiz.ProteomeDatabase.API;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// Adds a list of proteins to a document. Each row of the list has the name of a protein, its description,
    /// its sequence and its accession, preferred name, gene and species, any of which but the name may be
    /// empty. A protein the background proteome has is filled in from it where the row leaves gaps; any other
    /// must have a sequence. A row with no name is ignored. When a row cannot be added, <see cref="Error"/>
    /// says why and <see cref="ErrorRow"/> which row.
    /// </summary>
    public class ProteinListInserter
    {
        public enum ErrorType
        {
            none,
            missing_sequence,
            not_in_background_proteome,
            invalid_sequence
        }

        /// <summary>The columns of a row, in order.</summary>
        public enum Column { name, description, sequence, accession, preferred_name, gene, species }

        private readonly IList<string[]> _rows;

        /// <summary>
        /// Takes the rows to add, each with the columns of <see cref="Column"/> in order. A row may have fewer
        /// columns, the rest taken to be empty.
        /// </summary>
        public ProteinListInserter(IEnumerable<IReadOnlyList<string>> rows)
        {
            int columnCount = Enum.GetValues(typeof(Column)).Length;
            _rows = rows.Select(row => Enumerable.Range(0, columnCount)
                .Select(i => i < row.Count ? (row[i] ?? string.Empty).Trim() : string.Empty).ToArray()).ToArray();
            ErrorRow = -1;
        }

        public ErrorType Error { get; private set; }

        /// <summary>The index of the row the error is in, or -1 when there is none.</summary>
        public int ErrorRow { get; private set; }

        /// <summary>The text of the error for <see cref="ErrorType.invalid_sequence"/>.</summary>
        public string ErrorMessage { get; private set; }

        /// <summary>The names of the rows that have one, first row first.</summary>
        public IEnumerable<string> Names
        {
            get { return _rows.Select(row => row[(int)Column.name]).Where(name => !string.IsNullOrEmpty(name)); }
        }

        /// <summary>
        /// Returns the document with the proteins added, or null after setting <see cref="Error"/>. The
        /// proteins go in front of the protein the selected path is in, in the order of the rows, or after
        /// all the others when the path is in none. The selected path becomes that of the first protein added.
        /// </summary>
        public SrmDocument AddProteins(SrmDocument document, ref IdentityPath selectedPath)
        {
            Error = ErrorType.none;
            ErrorRow = -1;
            ErrorMessage = null;

            var backgroundProteome = document.Settings.PeptideSettings.BackgroundProteome;
            // Inserted last to first, so that each goes in front of the one after it
            for (int i = _rows.Count - 1; i >= 0; i--)
            {
                var row = _rows[i];
                var proteinName = row[(int)Column.name];
                if (string.IsNullOrEmpty(proteinName))
                    continue;
                var pastedMetadata = new ProteinMetadata(proteinName, row[(int)Column.description],
                    NullForEmpty(row[(int)Column.preferred_name]), NullForEmpty(row[(int)Column.accession]),
                    NullForEmpty(row[(int)Column.gene]), NullForEmpty(row[(int)Column.species]));
                FastaSequence fastaSequence = null;
                if (!backgroundProteome.IsNone)
                {
                    fastaSequence = backgroundProteome.GetFastaSequence(proteinName, out var protdbMetadata);
                    // Fill in any gaps in pasted metadata with that in protdb
                    pastedMetadata = pastedMetadata.Merge(protdbMetadata);
                }
                // Strip any whitespace (tab, newline etc) in case it was copied out of a FASTA file
                var fastaSequenceString = new string(row[(int)Column.sequence].Where(c => !char.IsWhiteSpace(c)).ToArray());
                if (!string.IsNullOrEmpty(fastaSequenceString))
                {
                    try
                    {
                        if (fastaSequence == null) // Didn't match anything in protdb
                        {
                            fastaSequence = new FastaSequence(pastedMetadata.Name, pastedMetadata.Description,
                                Array.Empty<ProteinMetadata>(), fastaSequenceString);
                        }
                        else if (fastaSequence.Sequence != fastaSequenceString)
                        {
                            fastaSequence = new FastaSequence(pastedMetadata.Name, pastedMetadata.Description,
                                fastaSequence.Alternatives, fastaSequenceString);
                        }
                    }
                    catch (Exception exception)
                    {
                        Error = ErrorType.invalid_sequence;
                        ErrorRow = i;
                        ErrorMessage = exception.Message;
                        return null;
                    }
                }
                if (fastaSequence == null)
                {
                    Error = backgroundProteome.IsNone ? ErrorType.missing_sequence : ErrorType.not_in_background_proteome;
                    ErrorRow = i;
                    return null;
                }
                var description = pastedMetadata.Description;
                if (!string.IsNullOrEmpty(description) && description != fastaSequence.Description)
                    fastaSequence = new FastaSequence(fastaSequence.Name, description, fastaSequence.Alternatives, fastaSequence.Sequence);
                // Make sure these agree
                pastedMetadata = pastedMetadata.ChangeName(fastaSequence.Name).ChangeDescription(fastaSequence.Description);
                var nodeGroupPep = new PeptideGroupDocNode(fastaSequence, pastedMetadata, Array.Empty<PeptideDocNode>());
                nodeGroupPep = nodeGroupPep.ChangeSettings(document.Settings, SrmSettingsDiff.ALL);
                if (selectedPath == null || selectedPath.Depth < (int)SrmDocument.Level.MoleculeGroups)
                {
                    document = (SrmDocument)document.Add(nodeGroupPep);
                }
                else
                {
                    var toId = selectedPath.GetIdentity((int)SrmDocument.Level.MoleculeGroups);
                    document = (SrmDocument)document.Insert(toId, nodeGroupPep);
                }
                selectedPath = new IdentityPath(nodeGroupPep.Id);
            }
            return document;
        }

        private static string NullForEmpty(string text)
        {
            return string.IsNullOrEmpty(text) ? null : text;
        }
    }
}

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
using System.IO;
using System.Linq;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// A list of peptides, one per line with optional charge indicators, to keep in a document: the lines that are
    /// not peptide sequences, those the document lacks, and the library keys of those it has.
    /// </summary>
    public class AcceptedPeptideList
    {
        /// <summary>
        /// Reads <paramref name="text"/>, matching the peptides of <paramref name="document"/> by modified sequence
        /// when <paramref name="matchModified"/>, else by unmodified sequence.
        /// </summary>
        public static AcceptedPeptideList Read(SrmDocument document, string text, bool matchModified)
        {
            var result = new AcceptedPeptideList();
            var peptideSequences = new TargetMap<PeptideDocNode>(document.Peptides.Select(pep =>
                new KeyValuePair<Target, PeptideDocNode>(matchModified ? pep.ModifiedTarget : pep.Target, pep)));
            var reader = new StringReader(text);
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                line = line.Trim();
                if (string.IsNullOrEmpty(line))
                    continue;
                var charge = Transition.GetChargeFromIndicator(line,
                    TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE, out int foundAt);
                if (!charge.IsEmpty)
                    line = line.Substring(0, foundAt);
                Target target;
                try
                {
                    // CONSIDER(bspratt) small molecule equivalent?
                    if (!FastaSequence.IsExSequence(line))
                    {
                        result.InvalidLines.Add(line);
                        continue;
                    }
                    line = SequenceMassCalc.NormalizeModifiedSequence(line);
                    target = new Target(line);
                }
                catch (Exception)
                {
                    result.InvalidLines.Add(line);
                    continue;
                }

                if (!peptideSequences.ContainsKey(target))
                    result.NotFoundLines.Add(line);
                else
                    result.Accepted.Add(new LibKey(target, charge).LibraryKey);
            }
            return result;
        }

        public IList<string> InvalidLines { get; } = new List<string>();
        public IList<string> NotFoundLines { get; } = new List<string>();
        public IList<LibraryKey> Accepted { get; } = new List<LibraryKey>();

        /// <summary>
        /// Why the list cannot be used: lines that are not peptides, or no peptide of the document. Null when it can.
        /// </summary>
        public string GetErrorMessage()
        {
            if (InvalidLines.Count == 1)
                return string.Format(Resources.RefineListDlg_OkDialog_The_sequence__0__is_not_a_valid_peptide, InvalidLines[0]);
            if (InvalidLines.Count > 1)
                return TextUtil.LineSeparate(Resources.RefineListDlg_OkDialog_The_following_sequences_are_not_valid_peptides, string.Empty, TextUtil.LineSeparate(InvalidLines));
            if (Accepted.Count == 0)
                return Resources.RefineListDlg_OkDialog_None_of_the_specified_peptides_are_in_the_document;
            return null;
        }

        /// <summary>
        /// The question whether to continue without the peptides the document lacks, or null when it has them all.
        /// </summary>
        public string GetNotFoundQuestion()
        {
            if (NotFoundLines.Count == 0)
                return null;
            if (NotFoundLines.Count == 1)
                return string.Format(Resources.RefineListDlg_OkDialog_The_peptide__0__is_not_in_the_document_Do_you_want_to_continue, NotFoundLines[0]);
            if (NotFoundLines.Count < 15)
            {
                return TextUtil.LineSeparate(Resources.RefineListDlg_OkDialog_The_following_peptides_are_not_in_the_document, string.Empty,
                    TextUtil.LineSeparate(NotFoundLines), string.Empty,
                    Resources.RefineListDlg_OkDialog_Do_you_want_to_continue);
            }
            return string.Format(Resources.RefineListDlg_OkDialog_Of_the_specified__0__peptides__1__are_not_in_the_document_Do_you_want_to_continue,
                NotFoundLines.Count + Accepted.Count, NotFoundLines.Count);
        }
    }

    /// <summary>
    /// A list of proteins, one per line, to keep in a document: those the document lacks, and those it has.
    /// </summary>
    public class AcceptedProteinList
    {
        /// <summary>
        /// Reads <paramref name="text"/>, matching the proteins of <paramref name="document"/> by name, accession or
        /// preferred name as <paramref name="specType"/> says.
        /// </summary>
        public static AcceptedProteinList Read(SrmDocument document, string text, RefinementSettings.ProteinSpecType specType)
        {
            var result = new AcceptedProteinList();
            var setProteinNames = new HashSet<string>(document.PeptideGroups.Select(nodePepGroup =>
                specType == RefinementSettings.ProteinSpecType.accession ? nodePepGroup.ProteinMetadata.Accession
                : specType == RefinementSettings.ProteinSpecType.preferred ? nodePepGroup.ProteinMetadata.PreferredName
                : nodePepGroup.Name));
            var reader = new StringReader(text);
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                line = line.Trim();
                if (string.IsNullOrEmpty(line))
                    continue;
                if (!setProteinNames.Contains(line))
                    result.NotFoundLines.Add(line);
                else
                    result.Accepted.Add(line);
            }
            return result;
        }

        public IList<string> NotFoundLines { get; } = new List<string>();
        public HashSet<string> Accepted { get; } = new HashSet<string>();

        /// <summary>
        /// Why the list cannot be used, no protein of the document, or null when it can.
        /// </summary>
        public string GetErrorMessage()
        {
            return Accepted.Count == 0 ? Resources.RefineListDlgProtein_OkDialog_None_of_the_specified_proteins_are_in_the_document_ : null;
        }

        /// <summary>
        /// The question whether to continue without the proteins the document lacks, or null when it has them all.
        /// </summary>
        public string GetNotFoundQuestion()
        {
            if (NotFoundLines.Count == 0)
                return null;
            if (NotFoundLines.Count == 1)
                return string.Format(Resources.RefineListDlgProtein_OkDialog_The_protein___0___is_not_in_the_document__Do_you_want_to_continue_, NotFoundLines[0]);
            if (NotFoundLines.Count < 15)
            {
                return TextUtil.LineSeparate(Resources.RefineListDlgProtein_OkDialog_The_following_proteins_are_not_in_the_document_, string.Empty,
                    TextUtil.LineSeparate(NotFoundLines), string.Empty,
                    Resources.RefineListDlgProtein_OkDialog_Do_you_want_to_continue);
            }
            return string.Format(Resources.RefineListDlgProtein_OkDialog_Of_the_specified__0__proteins__1__are_not_in_the_document__Do_you_want_to_continue_,
                NotFoundLines.Count + Accepted.Count, NotFoundLines.Count);
        }
    }
}

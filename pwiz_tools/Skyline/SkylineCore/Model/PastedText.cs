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
using System.Text;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// What text pasted into the targets is.
    /// </summary>
    public enum PastedTextType
    {
        /// <summary>FASTA proteins, imported as they are.</summary>
        fasta,
        /// <summary>Peptide lists in FASTA form with "&gt;&gt;" names, imported as they are.</summary>
        peptide_list_fasta,
        /// <summary>Columns with numbers, imported as a transition list from <see cref="PastedText.MassListInputs"/>.</summary>
        transition_list,
        /// <summary>Columns ending in protein sequences, imported as the FASTA in <see cref="PastedText.Text"/>.</summary>
        protein_columns,
        /// <summary>Bare amino acid sequences, peptides or a protein as <see cref="PastedText.IsPeptideList"/> says.</summary>
        sequences,
    }

    /// <summary>
    /// Text pasted into the targets, read as FASTA, a transition list, columns of proteins or amino acid sequences.
    /// </summary>
    public class PastedText
    {
        /// <summary>
        /// Reads <paramref name="text"/>. FASTA with a sequence that is empty or holds other than amino acids, and
        /// columns that are neither a transition list nor proteins, throw an <see cref="InvalidDataException"/>
        /// saying where; sequences with other than amino acids come back with <see cref="ErrorMessage"/>.
        /// </summary>
        public static PastedText Read(string text, SrmSettings settings, SrmDocument.DOCUMENT_TYPE modeUI)
        {
            if (text.StartsWith(PeptideGroupBuilder.PEPTIDE_LIST_PREFIX))
                return new PastedText(PastedTextType.peptide_list_fasta, text);
            if (text.StartsWith(PeptideGroupBuilder.PROTEIN_SPEC_PREFIX))
            {
                CheckFastaSequences(text);
                return new PastedText(PastedTextType.fasta, text);
            }

            var inputType = SmallMoleculeTransitionListCSVReader.IsPlausibleSmallMoleculeTransitionList(text, settings, modeUI)
                ? SrmDocument.DOCUMENT_TYPE.small_molecules
                : SrmDocument.DOCUMENT_TYPE.proteomic;
            // Perhaps it is a small molecule list with headers
            if (inputType == SrmDocument.DOCUMENT_TYPE.small_molecules &&
                MassListImporter.IsColumnar(text, out var formatProvider, out var separator, out _))
            {
                return TransitionList(text, formatProvider, separator, inputType);
            }
            // Text with numbers is definitely not a sequence, while sequences allow internal white space
            // including tabs
            if (MassListImporter.IsColumnar(Transition.StripChargeIndicators(text, TransitionGroup.MIN_PRECURSOR_CHARGE,
                    TransitionGroup.MAX_PRECURSOR_CHARGE), out formatProvider, out separator, out var columnTypes))
            {
                // If no numeric type is found, try the second line. The first may be a header row.
                if (!MassListImporter.HasNumericColumn(columnTypes))
                {
                    int endLine = text.IndexOf('\n');
                    if (endLine != -1)
                        MassListImporter.IsColumnar(text.Substring(endLine + 1), out formatProvider, out separator, out columnTypes);
                }

                if (MassListImporter.HasNumericColumn(columnTypes))
                    return TransitionList(text, formatProvider, separator, inputType);
                // Columnar and containing numbers, but with the first line missing
                if (columnTypes.Length == 0)
                {
                    throw new InvalidDataException(Resources
                        .CopyPasteTest_DoTest_Could_not_read_the_pasted_transition_list___Transition_list_must_be_in_separated_columns_and_cannot_contain_blank_lines_);
                }
                // Name, Description, Sequence
                if (columnTypes.Length <= 3 && columnTypes[columnTypes.Length - 1] != typeof(FastaSequence))
                {
                    throw new InvalidDataException(TextUtil.LineSeparate(ModelResources.PastedText_Read_Protein_sequence_not_found,
                        ModelResources.PastedText_Read_The_protein_sequence_must_be_the_last_value_in_each_line));
                }
                try
                {
                    return new PastedText(PastedTextType.protein_columns, FastaImporter.ToFasta(text, separator));
                }
                catch (LineColNumberedIoException x)
                {
                    throw new InvalidDataException(x.Message, x);
                }
            }
            return Sequences(text, settings.PeptideSettings.Filter);
        }

        private static PastedText TransitionList(string text, IFormatProvider formatProvider, char separator,
            SrmDocument.DOCUMENT_TYPE inputType)
        {
            return new PastedText(PastedTextType.transition_list, text)
            {
                MassListInputs = new MassListInputs(text, formatProvider, separator),
                InputType = inputType
            };
        }

        /// <summary>
        /// Every protein of FASTA text must have amino acids, and nothing else but white space and '*'.
        /// </summary>
        private static void CheckFastaSequences(string text)
        {
            string[] lines = text.Split('\n');
            int aa = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.StartsWith(PeptideGroupBuilder.PROTEIN_SPEC_PREFIX))
                {
                    if (i > 0 && aa == 0)
                        throw new InvalidDataException(string.Format(ModelResources.PastedText_CheckFastaSequences_Empty_sequence_found_at_line__0__, i + 1));
                    aa = 0;
                    continue;
                }

                foreach (char c in line)
                {
                    if (AminoAcid.IsExAA(c))
                        aa++;
                    else if (!char.IsWhiteSpace(c) && c != '*')
                        throw new InvalidDataException(UnexpectedCharacterMessage(c, i + 1));
                }
            }
        }

        /// <summary>
        /// Bare sequences are a peptide list when their lines are no longer than the peptide filter allows, a protein
        /// when their lines average 40 or more, and otherwise for the user to choose.
        /// </summary>
        private static PastedText Sequences(string text, PeptideFilter filter)
        {
            var lineLengths = new List<double>();
            int lineLen = 0;
            var textNoMods = FastaSequence.StripModifications(Transition.StripChargeIndicators(text,
                TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE, true));
            foreach (char c in textNoMods)
            {
                if (!AminoAcid.IsExAA(c) && !char.IsWhiteSpace(c) && c != '*' && c != '.')
                {
                    return new PastedText(PastedTextType.sequences, text)
                    {
                        ErrorMessage = UnexpectedCharacterMessage(c, lineLengths.Count + 1)
                    };
                }
                if (c == '\n')
                {
                    lineLengths.Add(lineLen);
                    lineLen = 0;
                }
                else if (!char.IsWhiteSpace(c))
                {
                    lineLen++;
                }
            }
            lineLengths.Add(lineLen);

            bool? peptideList = null;
            if (lineLengths.Count == 1 && lineLen < filter.MaxPeptideLength)
            {
                peptideList = true;
            }
            else
            {
                var stats = new Statistics(lineLengths);
                // All lines no longer than the peptide filter allows, or 3 out of 4
                if (stats.Max() <= filter.MaxPeptideLength ||
                    (lineLengths.Count > 3 && stats.Percentile(0.75) <= filter.MaxPeptideLength))
                {
                    peptideList = true;
                }
                // Probably a protein sequence, but the user chooses when lines average less than 40
                else if (stats.Mean() >= 40)
                {
                    peptideList = false;
                }
            }
            return new PastedText(PastedTextType.sequences, text) { IsPeptideList = peptideList };
        }

        /// <summary>
        /// Bare sequences as FASTA under an unused name, with "&gt;&gt;" for a custom name, or null after setting
        /// <paramref name="errorMessage"/> when protein sequences hold a period.
        /// </summary>
        public static string SequencesToFasta(SrmDocument document, string text, bool peptideList, out string errorMessage)
        {
            errorMessage = null;
            if (!peptideList && text.Contains(@"."))
            {
                errorMessage = ModelResources.PastedText_SequencesToFasta_Unexpected_character_period_found;
                return null;
            }
            string seqId = document.GetPeptideGroupId(peptideList);
            return PeptideGroupBuilder.PEPTIDE_LIST_PREFIX + TextUtil.LineSeparate(seqId, text);
        }

        /// <summary>
        /// The pasted peptides, one per line, cleaned of white space and flanking residues and keeping their charge
        /// indicators, divided by whether the settings accept them. Null after setting
        /// <paramref name="errorMessage"/> when a peptide holds a period.
        /// </summary>
        public static PastedPeptides FilterPeptideList(string text, SrmSettings settings, out string errorMessage)
        {
            errorMessage = null;
            string[] pepSequences = text.Split('\n');
            var listAllPeptides = new List<string>();
            var listAcceptPeptides = new List<string>();
            var listFilterPeptides = new List<string>();
            for (int i = 0; i < pepSequences.Length; i++)
            {
                var charge = Transition.GetChargeFromIndicator(pepSequences[i].Trim(), TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE);
                string pepSeqMod = CleanPeptideSequence(Transition.StripChargeIndicators(pepSequences[i], TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE, true));
                string pepSeqClean = FastaSequence.StripModifications(pepSeqMod);
                if (!charge.IsEmpty)
                    pepSeqMod += Transition.GetChargeIndicator(charge);
                if (string.IsNullOrEmpty(pepSeqMod))
                    continue;
                if (pepSeqClean.Contains(@"."))
                {
                    errorMessage = UnexpectedCharacterMessage('.', i + 1);
                    return null;
                }

                // Duplicates are kept: with explicit modifications, several modified forms may be wanted
                listAllPeptides.Add(pepSeqMod);
                if (settings.Accept(pepSeqClean))
                    listAcceptPeptides.Add(pepSeqMod);
                else
                    listFilterPeptides.Add(pepSeqMod);
            }
            return new PastedPeptides(listAllPeptides, listAcceptPeptides, listFilterPeptides);
        }

        /// <summary>
        /// The lines of a peptide list to import: its header, its other "&gt;&gt;" lines, and each peptide with its
        /// N-terminal modification normalized.
        /// <paramref name="sequences"/> are the peptides without charge indicators, for matching their modifications.
        /// </summary>
        public static List<string> ReadPeptideList(TextReader reader, out List<string> sequences)
        {
            sequences = new List<string>();
            var lines = new List<string> { reader.ReadLine() }; // The header
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.StartsWith(PeptideGroupBuilder.PEPTIDE_LIST_PREFIX))
                {
                    lines.Add(line);
                    continue;
                }
                string sequence = FastaSequence.NormalizeNTerminalMod(line.Trim());
                lines.Add(sequence);
                sequences.Add(Transition.StripChargeIndicators(sequence, TransitionGroup.MIN_PRECURSOR_CHARGE,
                    TransitionGroup.MAX_PRECURSOR_CHARGE, true));
            }
            return lines;
        }

        /// <summary>
        /// The sequence without white space outside modification brackets, and without the flanking residues of the
        /// form K.PEPTIDER.C.
        /// </summary>
        public static string CleanPeptideSequence(string s)
        {
            s = s.Trim();
            if (s.IndexOfAny(new[] { '\n', '\r', '\t', ' ', '.' }) == -1)
                return s;
            var sb = new StringBuilder();
            bool inParen = false;
            foreach (char c in s)
            {
                if (c == '[' || c == '{')
                    inParen = true;
                if (c == ']' || c == '}')
                    inParen = false;
                // Preserve spaces inside brackets - modification names can have spaces.
                if (inParen || !char.IsWhiteSpace(c))
                    sb.Append(c);
            }
            if (sb.Length > 4 && sb[1] == '.' && sb[sb.Length - 2] == '.')
            {
                sb.Remove(0, 2);
                sb.Remove(sb.Length - 2, 2);
            }
            return sb.ToString();
        }

        private static string UnexpectedCharacterMessage(char c, int line)
        {
            return string.Format(ModelResources.PastedText_Unexpected_character__0__found_on_line__1__, c, line);
        }

        private PastedText(PastedTextType type, string text)
        {
            Type = type;
            Text = text;
        }

        public PastedTextType Type { get; }

        /// <summary>
        /// The text to import: as pasted, or for <see cref="PastedTextType.protein_columns"/> the FASTA made from it.
        /// </summary>
        public string Text { get; }

        /// <summary>The transition list to import, for <see cref="PastedTextType.transition_list"/>.</summary>
        public MassListInputs MassListInputs { get; private set; }

        /// <summary>The kind of transition list, for <see cref="PastedTextType.transition_list"/>.</summary>
        public SrmDocument.DOCUMENT_TYPE InputType { get; private set; }

        /// <summary>
        /// For <see cref="PastedTextType.sequences"/>, whether they are peptides rather than a protein, or null for
        /// the user to choose.
        /// </summary>
        public bool? IsPeptideList { get; private set; }

        /// <summary>For <see cref="PastedTextType.sequences"/>, what keeps them from being read, or null.</summary>
        public string ErrorMessage { get; private set; }
    }

    /// <summary>
    /// Pasted peptides, all of them and divided by whether the settings accept them.
    /// </summary>
    public class PastedPeptides
    {
        public PastedPeptides(IList<string> all, IList<string> accepted, IList<string> filtered)
        {
            All = all;
            Accepted = accepted;
            Filtered = filtered;
        }

        public IList<string> All { get; }
        public IList<string> Accepted { get; }
        public IList<string> Filtered { get; }
    }
}

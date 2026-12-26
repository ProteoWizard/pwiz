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
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// What a user adds to the end of the document by typing its text after the last target: a protein of the background
    /// proteome, by its name, or one of its peptides, as a <see cref="StatementCompletionItem"/> writes it; a peptide, by
    /// its sequence, added to the peptide list at the end; or else a new list with that name.
    /// </summary>
    public class NewTargetText
    {
        private readonly string _text;
        private FastaSequence _fastaSequence;
        private Target _peptideSequence;
        private ModificationMatcher _matcher;
        private PeptideGroup _peptideGroup;
        private string _peptideGroupName;
        // The protein or list already in the document that the peptide is added to
        private PeptideGroupDocNode _oldPeptideGroupDocNode;
        private readonly List<PeptideDocNode> _peptideDocNodes = new List<PeptideDocNode>();

        private NewTargetText(string text)
        {
            _text = text;
        }

        /// <summary>
        /// Returns what the text adds to the document, or null when it adds nothing: the peptide is already there, or the
        /// user does not agree to modifications the settings do not have.
        /// </summary>
        /// <param name="document">The document to add to</param>
        /// <param name="text">What the user typed</param>
        /// <param name="isProteomic">False when the user interface shows small molecules only</param>
        /// <param name="confirm">Asks the user the question it is given, and returns whether to go on</param>
        public static NewTargetText Parse(SrmDocument document, string text, bool isProteomic, Func<string, bool> confirm)
        {
            var newTarget = new NewTargetText(text);
            // FUTURE(bspratt) be smarter for small mol re predictive typing etc
            if (isProteomic && newTarget.FindInBackgroundProteome(document.Settings.PeptideSettings.BackgroundProteome))
                return newTarget.AddFromProtein(document) ? newTarget : null;
            if (isProteomic && IsPeptideSequence(document.Settings, text))
            {
                try
                {
                    return newTarget.AddPeptide(document, confirm) ? newTarget : null;
                }
                catch (FormatException)
                {
                    newTarget = new NewTargetText(text);
                }
            }
            newTarget._peptideGroupName = text;
            newTarget._peptideGroup = new PeptideGroup();
            return newTarget;
        }

        private static bool IsPeptideSequence(SrmSettings settings, string text)
        {
            return FastaSequence.IsExSequence(text) &&
                   FastaSequence.StripModifications(text).Length >= settings.PeptideSettings.Filter.MinPeptideLength;
        }

        private bool FindInBackgroundProteome(BackgroundProteome backgroundProteome)
        {
            if (backgroundProteome.IsNone)
                return false;
            string proteinName = _text;
            int ichPeptideSeparator = _text.IndexOf(FastaSequence.PEPTIDE_SEQUENCE_SEPARATOR, StringComparison.Ordinal);
            if (ichPeptideSeparator >= 0)
            {
                // TODO(nicksh): If they've selected a single peptide, then see if the protein has already
                // been added, and, if so, just add the single peptide to the existing protein.
                _peptideSequence = new Target(_text.Substring(0, ichPeptideSeparator));
                proteinName = _text.Substring(ichPeptideSeparator + FastaSequence.PEPTIDE_SEQUENCE_SEPARATOR.Length);
            }
            _fastaSequence = backgroundProteome.GetFastaSequence(proteinName);
            return _fastaSequence != null;
        }

        // The protein with all of its peptides, or the one peptide chosen
        private bool AddFromProtein(SrmDocument document)
        {
            var settings = document.Settings;
            if (_peptideSequence == null)
            {
                _peptideDocNodes.AddRange(_fastaSequence.CreateFullPeptideDocNodes(settings, true, null));
            }
            else
            {
                _oldPeptideGroupDocNode = document.FindPeptideGroup(_fastaSequence);
                if (_oldPeptideGroupDocNode != null)
                {
                    // CONSIDER: Should statement completion not show already added peptides?
                    if (_oldPeptideGroupDocNode.Molecules.Any(peptide => Equals(peptide.Peptide.Target, _peptideSequence)))
                        return false;
                    // Use the FastaSequence already in the document.
                    _fastaSequence = (FastaSequence)_oldPeptideGroupDocNode.Id;
                    _peptideDocNodes.AddRange(_oldPeptideGroupDocNode.Molecules);
                }
                _peptideDocNodes.Add(_fastaSequence.CreateFullPeptideDocNode(settings, _peptideSequence));
            }
            _peptideGroupName = _fastaSequence.Name;
            _peptideGroup = _fastaSequence;
            _peptideDocNodes.Sort(FastaSequence.ComparePeptides);
            return true;
        }

        private bool AddPeptide(SrmDocument document, Func<string, bool> confirm)
        {
            var settings = document.Settings;
            // Only add peptides to peptide lists, not to proteins or small molecule lists
            var lastGroup = document.MoleculeGroups.LastOrDefault();
            if (lastGroup != null && !lastGroup.IsNonProteomic && lastGroup.IsPeptideList)
            {
                _oldPeptideGroupDocNode = lastGroup;
                _peptideGroupName = lastGroup.Name;
                _peptideGroup = lastGroup.PeptideGroup;
                _peptideDocNodes.AddRange(lastGroup.Molecules);
            }
            else
            {
                _peptideGroupName = document.GetPeptideGroupId(true);
                _peptideGroup = new PeptideGroup();
            }
            _matcher = new ModificationMatcher();
            _matcher.CreateMatches(settings, new List<string> { _text }, Settings.Default.StaticModList, Settings.Default.HeavyModList);
            string foundMatches = _matcher.FoundMatches;
            if (!string.IsNullOrEmpty(foundMatches) && !confirm(TextUtil.LineSeparate(
                    SkylineResources.SkylineWindow_sequenceTree_AfterLabelEdit_Would_you_like_to_use_the_Unimod_definitions_for_the_following_modifications,
                    string.Empty, foundMatches)))
            {
                return false;
            }
            var peptideGroupDocNode = new PeptideGroupDocNode(_peptideGroup, Annotations.EMPTY, _peptideGroupName, null,
                new[] { _matcher.GetModifiedNode(_text) }, true);
            _peptideDocNodes.AddRange(peptideGroupDocNode.ChangeSettings(settings, SrmSettingsDiff.ALL).Molecules);
            return true;
        }

        /// <summary>The text of the undo record for adding the target.</summary>
        public string Description
        {
            get
            {
                object added = _text;
                if (_fastaSequence != null)
                    added = _peptideSequence == null ? _fastaSequence.DisplayName : (object)_peptideSequence;
                return string.Format(SkylineResources.SkylineWindow_sequenceTree_AfterNodeEdit_Add__0__, added);
            }
        }

        public SrmDocument AddTo(SrmDocument document)
        {
            SrmDocument docNew;
            if (_oldPeptideGroupDocNode == null)
            {
                var newPeptideGroupDocNode = new PeptideGroupDocNode(_peptideGroup, Annotations.EMPTY, _peptideGroupName, null,
                    _peptideDocNodes.ToArray(), _peptideSequence == null);
                docNew = (SrmDocument)document.Add(newPeptideGroupDocNode.ChangeSettings(document.Settings, SrmSettingsDiff.ALL));
            }
            else
            {
                docNew = (SrmDocument)document.ReplaceChild(new PeptideGroupDocNode(_oldPeptideGroupDocNode.PeptideGroup,
                    _oldPeptideGroupDocNode.Annotations, _oldPeptideGroupDocNode.ProteinMetadata, _peptideDocNodes.ToArray(), false));
            }
            if (_matcher != null)
            {
                var pepModsNew = _matcher.GetDocModifications(docNew);
                docNew = docNew.ChangeSettings(docNew.Settings.ChangePeptideModifications(mods => pepModsNew));
                docNew.Settings.UpdateDefaultModifications(false);
            }
            return docNew;
        }

        public AuditLogEntry CreateAuditLogEntry(SrmDocumentPair docPair)
        {
            MessageType type;
            if (_oldPeptideGroupDocNode == null)
            {
                type = _fastaSequence != null
                    ? MessageType.added_new_peptide_group_from_background_proteome
                    : MessageType.added_new_peptide_group;
            }
            else
            {
                type = _fastaSequence != null
                    ? MessageType.added_peptides_to_peptide_group_from_background_proteome
                    : MessageType.added_peptides_to_peptide_group;
            }
            return AuditLogEntry.CreateSingleMessageEntry(new MessageInfo(type, docPair.NewDocumentType, _peptideGroupName), _text)
                .Merge(AuditLogEntry.DiffDocNodes(MessageType.none, docPair, true));
        }
    }
}

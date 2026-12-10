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

using System.Linq;
using pwiz.Skyline.Model.AuditLog;

namespace pwiz.Skyline.Model.DocSettings.AbsoluteQuantification
{
    /// <summary>
    /// Leaving one replicate of a standard out of a peptide's calibration curve, or putting it back, for any
    /// user interface: the text of the menu item that does it, the change to the document, and the audit
    /// log entry of the change. A peptide that takes its calibration curve from a surrogate standard changes
    /// that standard.
    /// </summary>
    public class CalibrationExclusion
    {
        private readonly IdentityPath _peptidePath;
        private readonly PeptideDocNode _peptideDocNode;
        private readonly string _replicateName;

        private CalibrationExclusion(IdentityPath peptidePath, PeptideDocNode peptideDocNode, int replicateIndex, string replicateName)
        {
            _peptidePath = peptidePath;
            _peptideDocNode = peptideDocNode;
            _replicateName = replicateName;
            ReplicateIndex = replicateIndex;
            IsExcluded = peptideDocNode.IsExcludeFromCalibration(replicateIndex);
        }

        /// <summary>
        /// The exclusion of the replicate at <paramref name="replicateIndex"/> for the peptide at, or above,
        /// <paramref name="selectedPath"/>. Null when the document has no such replicate, when its sample
        /// type is one that cannot be left out, or when the path is not in a peptide.
        /// </summary>
        public static CalibrationExclusion Create(SrmDocument document, IdentityPath selectedPath, int replicateIndex)
        {
            if (!document.Settings.HasResults)
            {
                return null;
            }
            var chromatograms = document.Settings.MeasuredResults.Chromatograms;
            if (replicateIndex < 0 || replicateIndex >= chromatograms.Count)
            {
                return null;
            }
            var chromatogramSet = chromatograms[replicateIndex];
            if (!chromatogramSet.SampleType.AllowExclude)
            {
                return null;
            }
            var idPeptideDocNode = FindPeptide(document, selectedPath);
            if (idPeptideDocNode == null)
            {
                return null;
            }
            if (idPeptideDocNode.PeptideDocNode.SurrogateCalibrationCurve != null)
            {
                idPeptideDocNode =
                    document.Settings.GetSurrogateStandards(idPeptideDocNode.PeptideDocNode.SurrogateCalibrationCurve)
                        .FirstOrDefault() ?? idPeptideDocNode;
            }
            return new CalibrationExclusion(idPeptideDocNode.IdentityPath, idPeptideDocNode.PeptideDocNode,
                replicateIndex, chromatogramSet.Name);
        }

        public int ReplicateIndex { get; private set; }

        /// <summary>True when the replicate is left out of the calibration curve now, so the change puts it back.</summary>
        public bool IsExcluded { get; private set; }

        public string MenuItemText
        {
            get
            {
                return IsExcluded
                    ? QuantificationStrings.CalibrationForm_MakeExcludeStandardMenuItem_Include_Standard
                    : QuantificationStrings.CalibrationForm_MakeExcludeStandardMenuItem_Exclude_Standard;
            }
        }

        /// <summary>
        /// The document with the replicate left out, or put back. A document that no longer has the
        /// peptide or the replicate is returned as it is.
        /// </summary>
        public SrmDocument ChangeDocument(SrmDocument document)
        {
            if (!document.Settings.HasResults)
            {
                return document;
            }
            var peptideDocNode = document.FindNode(_peptidePath) as PeptideDocNode;
            if (peptideDocNode == null)
            {
                return document;
            }
            if (ReplicateIndex >= document.Settings.MeasuredResults.Chromatograms.Count)
            {
                return document;
            }
            return (SrmDocument)document.ReplaceChild(_peptidePath.Parent,
                peptideDocNode.ChangeExcludeFromCalibration(ReplicateIndex, !IsExcluded));
        }

        public AuditLogEntry CreateEntry(SrmDocumentPair docPair)
        {
            var messageType = IsExcluded ? MessageType.set_included_standard : MessageType.set_excluded_standard;
            return AuditLogEntry.CreateSingleMessageEntry(new MessageInfo(messageType, docPair.NewDocumentType,
                PeptideDocNode.GetLabel(_peptideDocNode, string.Empty), _replicateName));
        }

        private static IdPeptideDocNode FindPeptide(SrmDocument document, IdentityPath selectedPath)
        {
            int peptideLevel = (int)SrmDocument.Level.Molecules;
            if (selectedPath == null || selectedPath.Length <= peptideLevel)
            {
                return null;
            }
            var peptidePath = selectedPath.GetPathTo(peptideLevel);
            var peptideDocNode = document.FindNode(peptidePath) as PeptideDocNode;
            var peptideGroup = peptidePath.GetIdentity((int)SrmDocument.Level.MoleculeGroups) as PeptideGroup;
            if (peptideDocNode == null || peptideGroup == null)
            {
                return null;
            }
            return new IdPeptideDocNode(peptideGroup, peptideDocNode);
        }
    }
}

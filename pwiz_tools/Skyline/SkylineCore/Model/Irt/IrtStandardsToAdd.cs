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
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;

namespace pwiz.Skyline.Model.Irt
{
    /// <summary>
    /// The standard peptides of an iRT calculator which a document does not have, and could be given.
    /// </summary>
    public class IrtStandardsToAdd
    {
        private readonly TargetMap<bool> _missingPeptides;
        // The document with the standard peptides, or null when they are those of _standard
        private readonly string _documentXml;
        private readonly IrtStandard _standard;

        private IrtStandardsToAdd(TargetMap<bool> missingPeptides, string documentXml, IrtStandard standard)
        {
            _missingPeptides = missingPeptides;
            _documentXml = documentXml;
            _standard = standard;
        }

        /// <summary>
        /// Returns the standard peptides which the document is missing, or null if the standard peptides have not changed,
        /// the document has them all, or there is nothing that says what their precursors and transitions are.
        /// </summary>
        public static IrtStandardsToAdd Find(SrmDocument document, ICollection<Target> oldStandard, RCalcIrt initializedCalculator)
        {
            var newStandard = initializedCalculator.GetStandardPeptides().ToArray();
            if (newStandard.Length == 0 || newStandard.Length == oldStandard.Count && newStandard.All(oldStandard.Contains))
                return null;

            var documentPeps = new TargetMap<bool>(document.Molecules.Select(pep => new KeyValuePair<Target, bool>(pep.ModifiedTarget, true)));
            var missingPeptides = new TargetMap<bool>(newStandard.Where(pep => !documentPeps.ContainsKey(pep)).Select(target => new KeyValuePair<Target, bool>(target, true)));
            if (missingPeptides.Count == 0)
                return null;

            if (!string.IsNullOrEmpty(initializedCalculator.DocumentXml))
                return new IrtStandardsToAdd(missingPeptides, initializedCalculator.DocumentXml, null);
            var matchingStandard = IrtStandard.WhichStandard(newStandard);
            if (matchingStandard == null || !matchingStandard.HasDocument)
                return null;
            return new IrtStandardsToAdd(missingPeptides, null, matchingStandard);
        }

        /// <summary>
        /// Adds the missing peptides at the start of a document, each precursor with no more than the given number of its
        /// highest ranked transitions. Returns null if there was nothing to add.
        /// </summary>
        public SrmDocument AddToDocument(SrmDocument document, int numTransitions, PeptideLibraries.FindLibrary findLibrary)
        {
            SrmDocument newDoc;
            IdentityPath firstAdded;
            if (_documentXml != null)
            {
                using var reader = new StringReader(_documentXml);
                newDoc = document.ImportDocumentXml(reader,
                    string.Empty,
                    MeasuredResults.MergeAction.remove,
                    false,
                    findLibrary,
                    document.Children.Any() ? new IdentityPath(document.Children.First().Id) : null,
                    out firstAdded,
                    out _,
                    false);
            }
            else
            {
                newDoc = _standard.ImportTo(document, findLibrary, out firstAdded);
            }

            var standardPepGroup = firstAdded != null ? (PeptideGroupDocNode)newDoc?.FindNode(firstAdded) : null;
            if (standardPepGroup == null)
                return null;

            var pepList = new List<DocNode>();
            foreach (var nodePep in standardPepGroup.Peptides.Where(pep => _missingPeptides.ContainsKey(pep.ModifiedTarget)))
            {
                var tranGroupList = new List<DocNode>();
                foreach (TransitionGroupDocNode nodeTranGroup in nodePep.Children)
                {
                    var transitions = nodeTranGroup.Transitions.OrderBy(nodeTran => nodeTran.LibInfo?.Rank).Take(numTransitions).ToArray();
                    Array.Sort(transitions, TransitionGroup.CompareTransitions);
                    tranGroupList.Add(nodeTranGroup.ChangeChildren(transitions.Cast<DocNode>().ToList()));
                }

                pepList.Add(nodePep.ChangeChildren(tranGroupList));
            }

            return (SrmDocument) newDoc.ReplaceChild(standardPepGroup.ChangeChildren(pepList));
        }
    }

    public class AddIrtStandardsToDocumentSettings : AuditLogOperationSettings<AddIrtStandardsToDocumentSettings>
    {
        private readonly SrmDocument.DOCUMENT_TYPE _docType;
        public override MessageInfo MessageInfo
        {
            get { return new MessageInfo(MessageType.added_irt_standard_peptides, _docType); }
        }

        public AddIrtStandardsToDocumentSettings(int numTransitions, SrmDocument.DOCUMENT_TYPE docType)
        {
            NumTransitions = numTransitions;
            _docType = docType;
        }

        [Track]
        public int NumTransitions { get; private set; }
    }
}

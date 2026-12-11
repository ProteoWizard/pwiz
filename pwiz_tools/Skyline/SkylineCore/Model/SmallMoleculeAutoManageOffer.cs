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

using System.Linq;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// The offer Skyline makes after a small molecule transition list is imported: the new molecules are added
    /// with their precursors and transitions chosen by hand, and the document's settings would choose others.
    /// When the settings would change the transitions, and would leave some, the offer is made, and
    /// <see cref="ManagedDocument"/> is the document with the settings choosing them.
    /// </summary>
    public class SmallMoleculeAutoManageOffer
    {
        /// <param name="importer">The importer that read the transition list</param>
        /// <param name="documentBefore">The document before the import</param>
        /// <param name="documentImported">The document with the transition list imported</param>
        public SmallMoleculeAutoManageOffer(MassListImporter importer, SrmDocument documentBefore, SrmDocument documentImported)
        {
            if (importer.InputType != SrmDocument.DOCUMENT_TYPE.small_molecules)
                return;
            var refine = new RefinementSettings
            {
                AutoPickChildrenAll = PickLevel.precursors | PickLevel.transitions,
                AutoPickChildrenOff = false
            };
            var managed = refine.Refine(documentImported);
            // Managing that would leave no transitions is not offered, nor one that changes nothing
            if (managed.MoleculeTransitionCount == 0 || managed.MoleculeTransitionCount == documentImported.MoleculeTransitionCount)
                return;
            ManagedDocument = managed;
            Prompt = string.Format(Resources.SkylineWindow_ImportMassList_Do_you_want_to_use_the_document_settings_to_automanage_these_new_transitions,
                PrecursorCount(managed) - PrecursorCount(documentBefore),
                FragmentCount(managed) - FragmentCount(documentBefore),
                PrecursorCount(documentImported) - PrecursorCount(documentBefore),
                FragmentCount(documentImported) - FragmentCount(documentBefore));
        }

        /// <summary>Whether the offer is made.</summary>
        public bool IsOffered => ManagedDocument != null;

        /// <summary>The imported document with the settings choosing the transitions, or null when not offered.</summary>
        public SrmDocument ManagedDocument { get; }

        /// <summary>The question the offer asks, with the counts of the transitions each choice adds.</summary>
        public string Prompt { get; }

        private static int PrecursorCount(SrmDocument document)
        {
            return document.MoleculeTransitions.Count(transition => transition.IsMs1);
        }

        private static int FragmentCount(SrmDocument document)
        {
            return document.MoleculeTransitions.Count(transition => !transition.IsMs1);
        }
    }
}

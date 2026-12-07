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

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// What a graph of a selected node shows, as Skyline's graphs read the selection: a transition
    /// shows its precursor with it picked out, a precursor shows itself, and a peptide shows its
    /// precursor, or all its precursors when it has more than one.
    /// </summary>
    public class GraphSelection
    {
        /// <summary>
        /// The selection's graph, or null when the selection is not a peptide or below it, such as
        /// a protein, or is no longer in the document.
        /// </summary>
        public static GraphSelection Create(SrmDocument document, IdentityPath selectedPath)
        {
            if (selectedPath == null || selectedPath.Length <= (int)SrmDocument.Level.Molecules || document.FindNode(selectedPath) == null)
                return null;
            return new GraphSelection(document, selectedPath);
        }

        private GraphSelection(SrmDocument document, IdentityPath selectedPath)
        {
            PeptidePath = selectedPath.GetPathTo((int)SrmDocument.Level.Molecules);
            Peptide = (PeptideDocNode)document.FindNode(PeptidePath);
            if (selectedPath.Length > (int)SrmDocument.Level.TransitionGroups)
            {
                Precursor = (TransitionGroupDocNode)document.FindNode(selectedPath.GetPathTo((int)SrmDocument.Level.TransitionGroups));
                if (selectedPath.Length > (int)SrmDocument.Level.Transitions)
                    SelectedTransition = (TransitionDocNode)document.FindNode(selectedPath);
            }
            else if (Peptide.TransitionGroupCount == 1)
            {
                Precursor = Peptide.TransitionGroups.First();
            }
        }

        public IdentityPath PeptidePath { get; }
        public PeptideDocNode Peptide { get; }

        /// <summary>
        /// The one precursor whose transitions the graph shows, or null when it shows each of the
        /// peptide's precursors.
        /// </summary>
        public TransitionGroupDocNode Precursor { get; }

        /// <summary>The transition picked out, or null.</summary>
        public TransitionDocNode SelectedTransition { get; }

        public IdentityPath GetPrecursorPath(TransitionGroupDocNode precursor)
        {
            return new IdentityPath(PeptidePath, precursor.Id);
        }
    }
}

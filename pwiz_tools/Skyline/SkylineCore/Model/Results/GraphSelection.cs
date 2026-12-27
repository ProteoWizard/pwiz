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

using System.Collections.Generic;
using System.Linq;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// What a graph of a selected node shows, as Skyline's graphs read the selection: a transition
    /// shows its precursor with it picked out, a precursor shows itself, and a peptide shows its
    /// precursor, or all its precursors when it has more than one.
    /// </summary>
    public class GraphSelection
    {
        /// <summary>The most peptides a graph of several shows, as Skyline's.</summary>
        public const int MAX_PEPTIDES_DISPLAYED = 100;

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

        /// <summary>
        /// The peptides a graph of several shows, as PeptidesAndTransitionGroups.Get finds them: all of a selected protein's,
        /// and the peptide of any other node selected. Null when only one peptide and no protein is selected.
        /// </summary>
        public static IList<IdentityPath> GetPeptidePaths(SrmDocument document, IEnumerable<IdentityPath> selection)
        {
            if (!Settings.Default.AllowMultiplePeptideSelection)
                return null;
            bool proteinSelected = false;
            var peptidePaths = new List<IdentityPath>();
            var seen = new HashSet<IdentityPath>();
            foreach (var path in selection.Where(path => path != null && !path.IsRoot))
            {
                if (path.Length == 1)
                {
                    if (!(document.FindNode(path) is PeptideGroupDocNode protein))
                        continue;
                    proteinSelected = true;
                    foreach (var peptide in protein.Molecules)
                    {
                        var peptidePath = new IdentityPath(path, peptide.Id);
                        if (seen.Add(peptidePath))
                            peptidePaths.Add(peptidePath);
                    }
                }
                else
                {
                    var peptidePath = path.GetPathTo((int) SrmDocument.Level.Molecules);
                    if (seen.Add(peptidePath))
                        peptidePaths.Add(peptidePath);
                }
            }
            return proteinSelected || peptidePaths.Count > 1 ? peptidePaths : null;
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

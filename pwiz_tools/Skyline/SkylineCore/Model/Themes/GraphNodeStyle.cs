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
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.Themes
{
    /// <summary>
    /// How Skyline's graphs name and color the document's nodes, the same in every user interface.
    /// </summary>
    public static class GraphNodeStyle
    {
        public static string GetTitle(TransitionDocNode nodeTran)
        {
            var tran = nodeTran.Transition;
            return string.Format(@"{0}{1} - {2:F04}{3}", nodeTran.FragmentIonName,
                                 Transition.GetMassIndexText(tran.MassIndex),
                                 nodeTran.Mz,
                                 Transition.GetChargeIndicator(tran.Adduct));
        }

        public static string GetTitle(TransitionGroupDocNode nodeGroup)
        {
            if (nodeGroup == null)
                return string.Empty;

            var seq = nodeGroup.TransitionGroup.Peptide.Target.Sequence; // Not using Peptide.RawTextId, see comment below
            if (nodeGroup.TransitionGroup.IsCustomIon)
            {
                // Showing precursor m/z, so avoid showing ion masses as in DisplayName
                var customIon = nodeGroup.CustomMolecule;
                seq = customIon.Name ?? customIon.Formula;
            }
            string prefix = string.Empty;
            if (seq != null)
                prefix = seq + @" - ";

            string title = string.Format(@"{0}{1:F04}{2}{3}", prefix, nodeGroup.PrecursorMz,
                Transition.GetChargeIndicator(nodeGroup.TransitionGroup.PrecursorAdduct),
                nodeGroup.TransitionGroup.LabelTypeText);
            if (!nodeGroup.SpectrumClassFilter.IsEmpty)
            {
                title = TextUtil.SpaceSeparate(title, nodeGroup.SpectrumClassFilter.GetAbbreviatedText());
            }
            return title;
        }

        public static string GetTitle(PeptideDocNode nodePep)
        {
            if (nodePep == null)
            {
                return string.Empty;
            }
            return nodePep.ModifiedSequenceDisplay;
        }

        /// <summary>
        /// The index in the color scheme's precursor colors of a precursor of a peptide: by its charge,
        /// its spectrum filter and its label type, so a precursor keeps its color as others come and go.
        /// </summary>
        public static int GetColorIndex(PeptideDocNode peptideDocNode, TransitionGroupDocNode nodeGroup, int countLabelTypes)
        {
            var adducts = peptideDocNode.TransitionGroups.Select(tg => tg.PrecursorAdduct).Distinct()
                .ToList();
            var spectrumFilters = peptideDocNode.TransitionGroups.Select(tg => tg.SpectrumClassFilter).Distinct()
                .ToList();
            int iCharge = adducts.IndexOf(nodeGroup.TransitionGroup.PrecursorAdduct);
            int iSpectrumFilter = spectrumFilters.IndexOf(nodeGroup.SpectrumClassFilter);
            return iCharge * countLabelTypes * spectrumFilters.Count  + iSpectrumFilter * countLabelTypes + nodeGroup.TransitionGroup.LabelType.SortOrder;
        }
    }
}

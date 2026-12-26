/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model.Lib
{
    /// <summary>Finds which of the chromatograms stored in a library are those of a precursor's transitions.</summary>
    public static class LibraryChromatograms
    {
        /// <summary>
        /// The chromatograms to show for a precursor: one for each transition, in order, null where the library has none,
        /// and after them the rest of the library's, in order of m/z.
        /// </summary>
        public static IList<LibraryChromGroup.ChromData> MatchTransitions(LibraryChromGroup chromGroup, IList<TransitionDocNode> transitions,
            bool includePrecursors, bool includeProducts)
        {
            var unmatched = chromGroup.ChromDatas.Where(chromData =>
                chromData.IonType == IonType.precursor ? includePrecursors : includeProducts).ToList();
            var chromDatas = new List<LibraryChromGroup.ChromData>();
            foreach (var nodeTran in transitions)
            {
                int indexMatch = unmatched.FindIndex(chromData => IonMatches(nodeTran.Transition, chromData));
                chromDatas.Add(indexMatch < 0 ? null : unmatched[indexMatch]);
                if (indexMatch >= 0)
                    unmatched.RemoveAt(indexMatch);
            }
            chromDatas.AddRange(unmatched.OrderBy(chromData => chromData.Mz));
            return chromDatas;
        }

        public static bool IonMatches(Transition transition, LibraryChromGroup.ChromData chromData)
        {
            if (!transition.IonType.Equals(chromData.IonType) || !Equals(transition.Adduct, chromData.Charge))
                return false;
            if (transition.IsPrecursor())
                return transition.MassIndex == chromData.MassIndex;
            return transition.IonType == IonType.custom
                ? Equals(transition.FragmentIonName, chromData.FragmentName)
                : transition.Ordinal == chromData.Ordinal;
        }
    }
}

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
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// Which of a precursor's transitions a replicate graph shows, as the Transitions choice that
    /// Skyline's chromatogram and replicate graphs share: all of them, the precursor (MS1) or the
    /// product ones alone, their total, or the selected transition alone, with a curve for each step of
    /// a replicate that optimized a parameter. A graph with no transition selected shows all for single.
    /// </summary>
    public enum TransitionDisplay
    {
        All,
        Precursors,
        Products,
        Total,
        Single
    }

    public static class TransitionDisplayExtensions
    {
        // The persisted names of the WinForms DisplayTypeChrom values these stand for
        private const string PRECURSORS = @"precursors";
        private const string PRODUCTS = @"products";
        private const string TOTAL = @"total";
        private const string ALL = @"all";
        private const string SINGLE = @"single";

        /// <summary>
        /// The choice a persisted DisplayTypeChrom names. Those a replicate graph does not draw, such as
        /// base peak, show all.
        /// </summary>
        public static TransitionDisplay FromPersistedString(string persisted)
        {
            switch (persisted)
            {
                case PRECURSORS:
                    return TransitionDisplay.Precursors;
                case PRODUCTS:
                    return TransitionDisplay.Products;
                case TOTAL:
                    return TransitionDisplay.Total;
                case SINGLE:
                    return TransitionDisplay.Single;
                default:
                    return TransitionDisplay.All;
            }
        }

        public static string ToPersistedString(this TransitionDisplay display)
        {
            switch (display)
            {
                case TransitionDisplay.Precursors:
                    return PRECURSORS;
                case TransitionDisplay.Products:
                    return PRODUCTS;
                case TransitionDisplay.Total:
                    return TOTAL;
                case TransitionDisplay.Single:
                    return SINGLE;
                default:
                    return ALL;
            }
        }

        /// <summary>
        /// The transitions of a precursor shown: the MS1 or the product ones only where it has both
        /// kinds to tell apart, as Skyline shows them, and otherwise all of them.
        /// </summary>
        public static IList<TransitionDocNode> GetTransitions(this TransitionDisplay display, SrmSettings settings,
                                                               TransitionGroupDocNode precursor)
        {
            if (IsMultipleIonSources(settings.TransitionSettings.FullScan, precursor))
            {
                if (display == TransitionDisplay.Precursors)
                    return precursor.GetMsTransitions(true).ToList();
                if (display == TransitionDisplay.Products)
                    return precursor.GetMsMsTransitions(true).ToList();
            }
            return precursor.Transitions.ToList();
        }

        /// <summary>True when the document measures both MS1 and product ions, which the Transitions choice can tell apart.</summary>
        public static bool IsMultipleIonSources(TransitionFullScan fullScan, TransitionGroupDocNode precursor)
        {
            return fullScan.IsEnabledMs &&
                   (fullScan.IsEnabledMsMs || precursor != null && precursor.Transitions.Any(transition => !transition.IsMs1));
        }
    }
}

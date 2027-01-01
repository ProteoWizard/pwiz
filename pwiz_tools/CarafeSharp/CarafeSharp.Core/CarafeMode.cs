/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Based on Carafe (https://github.com/maccoss/carafe) main.java.input.CParameter (-mode)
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

namespace pwiz.CarafeSharp.Core
{
    /// <summary>
    /// Carafe's <c>-mode</c>: which fragment types a run predicts and trains. CarafeSharp
    /// supports these two of Carafe's; the rest (ubiquitination, HLA) are refused by name.
    /// </summary>
    public enum CarafeMode
    {
        /// <summary>
        /// b and y ions at charges 1 and 2 (peptdeep's <c>mask_modloss=True</c>): Carafe's
        /// default, and a library of it carries no neutral-loss fragment.
        /// </summary>
        general,

        /// <summary>
        /// Those and their H3PO4 neutral-loss counterparts (<c>mask_modloss=False</c>), so a
        /// phosphopeptide's loss ions are predicted, written to the library, and fine-tuned.
        /// </summary>
        phosphorylation,
    }
}

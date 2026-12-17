/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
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

namespace pwiz.Algorithms
{
    /// <summary>
    /// The level of the quantification hierarchy that the rows of an <see cref="AbundanceMatrix"/>
    /// represent. Targeted quantification rolls transitions (fragment or precursor ion signals) up
    /// to peptides or small molecules, and those up to proteins or molecule lists; a normalization
    /// algorithm declares which level it wants to see.
    /// </summary>
    public enum AbundanceLevel
    {
        transition,
        peptide,
        protein,
    }
}

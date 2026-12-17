/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Mythos 5.2) <noreply .at. anthropic.com>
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
    /// How the data behind a set of chromatograms was acquired. An algorithm may use it to choose
    /// defaults (for example, fragment chromatograms from data-dependent acquisition are sparse).
    /// </summary>
    public enum AcquisitionType
    {
        unknown,
        /// <summary>
        /// Selected or multiple reaction monitoring on a triple quadrupole.
        /// </summary>
        srm,
        /// <summary>
        /// Parallel reaction monitoring and other targeted full-scan MS/MS.
        /// </summary>
        prm,
        /// <summary>
        /// Data-independent acquisition.
        /// </summary>
        dia,
        /// <summary>
        /// Data-dependent acquisition.
        /// </summary>
        dda,
    }
}

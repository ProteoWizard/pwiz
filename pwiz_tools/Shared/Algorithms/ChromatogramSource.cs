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
    /// The kind of scan a <see cref="Chromatogram"/> was extracted from.
    /// </summary>
    public enum ChromatogramSource
    {
        unknown,
        /// <summary>
        /// MS/MS scans (fragment ions), including SRM transitions.
        /// </summary>
        fragment,
        /// <summary>
        /// Selected ion monitoring scans.
        /// </summary>
        sim,
        /// <summary>
        /// Full MS1 scans (precursor ions).
        /// </summary>
        ms1,
    }
}

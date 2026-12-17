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
using System.Collections.Generic;

namespace pwiz.Algorithms
{
    /// <summary>
    /// The entry point a host looks for in an algorithm assembly. Exactly one type in the
    /// assembly implements it, named by an <see cref="AlgorithmLibraryAttribute"/> on the
    /// assembly; it must have a public parameterless constructor. The host constructs it once per
    /// load and asks it for the algorithms it provides.
    /// </summary>
    public interface IAlgorithmLibrary
    {
        /// <summary>
        /// Stable identifier for the library, e.g. "skyline-prism". Combined with
        /// <see cref="IAlgorithm.Name"/> it identifies an algorithm in saved settings, so it must
        /// not change between versions. Letters, digits, '_' and '-' only.
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Text shown to users for the library as a whole.
        /// </summary>
        string DisplayName { get; }

        /// <summary>
        /// The library's own version, shown to users and written to the host's audit trail so a
        /// result can be traced to the code that produced it.
        /// </summary>
        string Version { get; }

        /// <summary>
        /// The <see cref="AlgorithmContract.MAJOR"/> the library was compiled against. Return the
        /// constant; a host refuses to load a library whose value differs from its own.
        /// </summary>
        int ContractMajorVersion { get; }

        /// <summary>
        /// Every algorithm the library provides. The host sorts them into peak detection,
        /// background, integration, scoring, normalization and rollup by the interfaces each
        /// instance implements.
        /// </summary>
        IEnumerable<IAlgorithm> GetAlgorithms();
    }
}

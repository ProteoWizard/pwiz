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
    /// Common surface of every pluggable algorithm. A host identifies an algorithm in its saved
    /// settings by <see cref="IAlgorithmLibrary.Name"/> plus <see cref="Name"/>, so both must be
    /// stable across versions of the implementation. Implementations must be stateless between
    /// calls and safe to call from several threads at once; the host creates one instance per
    /// loaded library and reuses it.
    /// </summary>
    public interface IAlgorithm
    {
        /// <summary>
        /// Stable identifier, unique within the library. Letters, digits, '_' and '-' only; the
        /// host stores it in saved files and audit trails. Not shown to users.
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Text shown in the host's menus and settings. May be localized by the implementation.
        /// </summary>
        string DisplayName { get; }

        /// <summary>
        /// One or two sentences for tooltips and documentation. May be null.
        /// </summary>
        string Description { get; }

        /// <summary>
        /// The parameters the algorithm accepts, in the order the host should present them.
        /// Empty when the algorithm takes none.
        /// </summary>
        IReadOnlyList<AlgorithmParameter> Parameters { get; }
    }
}

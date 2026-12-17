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
using System;

namespace pwiz.Algorithms
{
    /// <summary>
    /// Marks an assembly as an algorithm library and names its <see cref="IAlgorithmLibrary"/>
    /// implementation, so that a host can find the entry point without scanning every type:
    /// <code>[assembly: AlgorithmLibrary(typeof(MyLibrary))]</code>
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
    public sealed class AlgorithmLibraryAttribute : Attribute
    {
        public AlgorithmLibraryAttribute(Type libraryType)
        {
            LibraryType = libraryType ?? throw new ArgumentNullException(nameof(libraryType));
        }

        /// <summary>
        /// A public type implementing <see cref="IAlgorithmLibrary"/> with a parameterless constructor.
        /// </summary>
        public Type LibraryType { get; }
    }
}

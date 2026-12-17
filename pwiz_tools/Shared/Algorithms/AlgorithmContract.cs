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
    /// Version of the contract defined by this assembly.
    /// <para>
    /// A host compares <see cref="MAJOR"/> against the value an implementation was compiled
    /// with (see <see cref="IAlgorithmLibrary.ContractMajorVersion"/>) and refuses to load a
    /// library built against a different major version. Any change that would break an
    /// existing implementation - removing or renaming a member, changing the meaning of a
    /// value, adding an abstract member to an interface - must bump <see cref="MAJOR"/>.
    /// Purely additive changes bump <see cref="MINOR"/>.
    /// </para>
    /// </summary>
    public static class AlgorithmContract
    {
        public const int MAJOR = 0;
        public const int MINOR = 2;
    }
}

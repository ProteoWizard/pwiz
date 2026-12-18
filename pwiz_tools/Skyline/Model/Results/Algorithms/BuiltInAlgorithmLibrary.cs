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
using System.Collections.Generic;
using pwiz.Algorithms;

namespace pwiz.Skyline.Model.Results.Algorithms
{
    /// <summary>
    /// The algorithms that are part of Skyline itself, presented the same way as the algorithms of
    /// a plug-in so that settings can name either kind.
    /// </summary>
    public sealed class BuiltInAlgorithmLibrary : IAlgorithmLibrary
    {
        public const string NAME = "Skyline";
        public static readonly BuiltInAlgorithmLibrary INSTANCE = new BuiltInAlgorithmLibrary();

        private BuiltInAlgorithmLibrary()
        {
        }

        public string Name
        {
            get { return NAME; }
        }

        public string DisplayName
        {
            get { return Program.Name; }
        }

        public string Version
        {
            get { return typeof(BuiltInAlgorithmLibrary).Assembly.GetName().Version?.ToString() ?? string.Empty; }
        }

        public int ContractMajorVersion
        {
            get { return AlgorithmContract.MAJOR; }
        }

        public IEnumerable<IAlgorithm> GetAlgorithms()
        {
            yield return DefaultPeakIntegrationAlgorithm.INSTANCE;
            yield return BaselinePeakIntegrationAlgorithm.INSTANCE;
        }
    }
}

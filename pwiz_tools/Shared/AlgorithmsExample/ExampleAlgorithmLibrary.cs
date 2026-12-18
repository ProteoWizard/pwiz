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
using pwiz.Algorithms.Example;

// Tells the host which type is the entry point of this assembly
[assembly: AlgorithmLibrary(typeof(ExampleAlgorithmLibrary))]

namespace pwiz.Algorithms.Example
{
    /// <summary>
    /// The entry point of the example library. The host makes one of these when it loads the
    /// assembly, and asks it for the algorithms.
    /// </summary>
    public sealed class ExampleAlgorithmLibrary : IAlgorithmLibrary
    {
        public const string NAME = "example";

        public string Name
        {
            get { return NAME; }
        }

        public string DisplayName
        {
            get { return "Example algorithms"; }
        }

        public string Version
        {
            get { return typeof(ExampleAlgorithmLibrary).Assembly.GetName().Version.ToString(); }
        }

        public int ContractMajorVersion
        {
            get { return AlgorithmContract.MAJOR; }
        }

        public IEnumerable<IAlgorithm> GetAlgorithms()
        {
            yield return new HighestPointPeakDetectionAlgorithm();
            yield return new LinearBackgroundAlgorithm();
            yield return new MedianCenteringNormalizationAlgorithm();
        }
    }
}

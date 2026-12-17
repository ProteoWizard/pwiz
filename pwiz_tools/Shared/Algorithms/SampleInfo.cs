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
    /// One column of an <see cref="AbundanceMatrix"/>: a sample - a replicate, or one file within a
    /// multi-file replicate - of the host's data set. Plain data; an algorithm must not assume
    /// anything about the order or the naming beyond what is declared here.
    /// </summary>
    /// <param name="Id">Opaque identifier the host uses to map results back to its own data.
    /// Unique within one matrix. Do not parse it.</param>
    /// <param name="Name">The sample name as the host shows it. For messages and diagnostics.</param>
    /// <param name="SampleType">The host's classification of the sample, or null when it has none.
    /// Skyline supplies its sample type names ("Unknown", "Standard", "Quality Control", "Solvent",
    /// "Blank", "Double Blank"); reference-anchored methods use this to find anchor samples.</param>
    /// <param name="BatchId">The batch the sample belongs to, or null when no batch parameter is set
    /// or the sample has no value for it. Which sample annotation supplies the batch is chosen
    /// through an <see cref="AlgorithmParameterType.sample_annotation"/> parameter; the host fills
    /// this in before calling the algorithm.</param>
    /// <param name="Annotations">All annotations the host has for the sample, by annotation name,
    /// in the text form the host stores. Missing annotations are absent. Null means none.</param>
    public sealed record SampleInfo(
        string Id,
        string Name,
        string SampleType = null,
        string BatchId = null,
        IReadOnlyDictionary<string, string> Annotations = null)
    {
        public override string ToString()
        {
            return Name ?? Id;
        }
    }
}

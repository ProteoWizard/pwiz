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
    /// A rollup (summarization): aggregates the rows of one group - the transitions of a peptide,
    /// or the peptides of a protein - into a single log2 abundance per sample. Sum, median polish
    /// and regression-based summarization all have this shape. The host calls it once per group;
    /// the group is given as a matrix whose <see cref="AbundanceMatrix.Level"/> is the level being
    /// rolled up from.
    /// </summary>
    public interface IRollupAlgorithm : IAlgorithm
    {
        /// <summary>
        /// Which rollups the algorithm supports. A method that only makes sense for transitions
        /// (for example one that needs precursor grouping) reports only <see cref="AbundanceLevel.transition"/>.
        /// </summary>
        IReadOnlyList<AbundanceLevel> SupportedFromLevels { get; }

        /// <summary>
        /// Aggregates one group.
        /// </summary>
        /// <param name="group">The rows to aggregate, all sharing one parent. Log2, NaN for missing.</param>
        /// <param name="parameters">Values for <see cref="IAlgorithm.Parameters"/> by name, with
        /// defaults already filled in by the host.</param>
        /// <param name="context">Cancellation, progress and warnings.</param>
        /// <returns>One log2 value per sample (NaN when the group has no usable data for that
        /// sample) and, optionally, per-cell residuals.</returns>
        RollupResult Aggregate(AbundanceMatrix group, IReadOnlyDictionary<string, string> parameters,
            IAlgorithmContext context);
    }
}

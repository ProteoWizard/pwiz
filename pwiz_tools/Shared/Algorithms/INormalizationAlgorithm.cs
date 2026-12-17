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
    /// A between-sample normalization: given a whole data set's abundances at one level, return
    /// the adjusted abundances. Covers equalize-medians, TIC-like, retention-time dependent (LOESS),
    /// batch correction (ComBat) and marker-protein normalization alike - anything that maps a
    /// features x samples matrix to a matrix of the same shape.
    /// <para>
    /// The host calls <see cref="Normalize"/> once per state of its data, caches the result, and
    /// derives per-cell adjustments (result minus input) from it for display of normalization
    /// factors and for applying the same correction to values it computes later.
    /// </para>
    /// </summary>
    public interface INormalizationAlgorithm : IAlgorithm
    {
        /// <summary>
        /// The level at which the algorithm wants to see the data. The host builds the matrix at
        /// that level (rolling up with its configured rollup where needed) and applies the
        /// resulting adjustment to that level and everything above it.
        /// </summary>
        AbundanceLevel Level { get; }

        /// <summary>
        /// Computes the normalized matrix.
        /// </summary>
        /// <param name="matrix">Log2 abundances at <see cref="Level"/>; NaN for missing.</param>
        /// <param name="parameters">Values for <see cref="IAlgorithm.Parameters"/> by name, with
        /// defaults already filled in by the host.</param>
        /// <param name="context">Cancellation, progress and warnings.</param>
        /// <returns>The normalized values, same shape as the input. A cell that was NaN on input
        /// stays NaN; a cell may become NaN when the algorithm cannot normalize it, and the host
        /// then treats it as missing.</returns>
        NormalizationResult Normalize(AbundanceMatrix matrix, IReadOnlyDictionary<string, string> parameters,
            IAlgorithmContext context);
    }
}

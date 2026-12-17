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
    /// Output of <see cref="IRollupAlgorithm.Aggregate"/> for one group.
    /// </summary>
    /// <param name="Log2Values">One aggregated log2 abundance per sample, in the group's column
    /// order; NaN where the group has no usable value for the sample.</param>
    /// <param name="Residuals">Optional [FeatureCount, SampleCount] residuals (observed minus
    /// fitted, log2) in the group's row and column order. Median polish produces these; a
    /// consistently large residual flags interference or a modification. Null when the method
    /// has none.</param>
    public sealed record RollupResult(
        double[] Log2Values,
        double[,] Residuals = null);
}

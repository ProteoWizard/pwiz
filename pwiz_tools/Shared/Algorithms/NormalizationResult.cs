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
    /// Output of <see cref="INormalizationAlgorithm.Normalize"/>: the normalized log2 matrix and
    /// optional per-sample diagnostics (for example the scale factor or the outlier flag each
    /// sample received), which the host can expose as per-sample report columns.
    /// </summary>
    /// <param name="NormalizedLog2Values">[FeatureCount, SampleCount] array in the same row and
    /// column order as the input matrix. The host takes ownership; the algorithm must not modify
    /// it after returning.</param>
    /// <param name="SampleDiagnostics">Named per-sample values, each array of length SampleCount in
    /// input column order. Keys are stable identifiers chosen by the algorithm (e.g. "scale_factor",
    /// "pc1_score"). Null means none.</param>
    public sealed record NormalizationResult(
        double[,] NormalizedLog2Values,
        IReadOnlyDictionary<string, double[]> SampleDiagnostics = null);
}

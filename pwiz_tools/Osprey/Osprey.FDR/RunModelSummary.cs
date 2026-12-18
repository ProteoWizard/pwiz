/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using pwiz.Osprey.Core;

namespace pwiz.Osprey.FDR
{
    /// <summary>
    /// What one run's first-pass model looked like on that run's own rows, saved beside the model
    /// (<c>&lt;stem&gt;.1st-pass.model.json</c>) with or without <c>--model-diagnostics</c>. The
    /// run's feature vectors exist only while PerFileScoring holds them, so a report written by a
    /// later process can describe the model only from what is saved here (doc 00, P16).
    /// </summary>
    public sealed class RunModelSummary
    {
        /// <param name="featureSums">The class counts, per-feature sums and per-feature class
        /// histograms of the run's rows, each standardized by the run's own model.</param>
        /// <param name="passingFdr">The run precursor q the two counts below were taken at.</param>
        /// <param name="modelPassing">Targets the model's out-of-fold scores pass.</param>
        /// <param name="featurePassing">For each FDR feature, the targets it passes as the only
        /// score, by the same competition.</param>
        public RunModelSummary(FeatureSums featureSums, double passingFdr, int modelPassing, int[] featurePassing)
        {
            FeatureSums = featureSums ?? throw new ArgumentNullException(nameof(featureSums));
            FeaturePassing = featurePassing ?? throw new ArgumentNullException(nameof(featurePassing));
            PassingFdr = passingFdr;
            ModelPassing = modelPassing;
        }

        /// <summary>
        /// The run's share of the feature report over every feature the model scores, the
        /// protein-best column included when the model was trained with it.
        /// </summary>
        public FeatureSums FeatureSums { get; }

        /// <summary>The run precursor q of <see cref="ModelPassing"/> and <see cref="FeaturePassing"/>.</summary>
        public double PassingFdr { get; }

        /// <summary>Targets passing <see cref="PassingFdr"/> under the model's out-of-fold scores.</summary>
        public int ModelPassing { get; }

        /// <summary>
        /// Targets passing <see cref="PassingFdr"/> with one feature as the score, a count for each
        /// FDR feature in vector order. The protein-best column has none: it is not a feature of
        /// the run's rows.
        /// </summary>
        public int[] FeaturePassing { get; }
    }
}

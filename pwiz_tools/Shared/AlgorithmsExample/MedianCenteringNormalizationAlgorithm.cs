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
using System;
using System.Collections.Generic;
using System.Linq;

namespace pwiz.Algorithms.Example
{
    /// <summary>
    /// Normalization which moves every sample by the amount that makes the median of its
    /// abundances the same as in every other sample. It shows the shape of a normalization
    /// algorithm: a matrix of log2 abundances in, a matrix of the same shape out.
    /// </summary>
    public sealed class MedianCenteringNormalizationAlgorithm : INormalizationAlgorithm
    {
        public const string NAME = "median_center";
        public const string DIAGNOSTIC_SHIFT = "shift";

        public string Name
        {
            get { return NAME; }
        }

        public string DisplayName
        {
            get { return "Median centering"; }
        }

        public string Description
        {
            get { return "Moves each sample so that the median abundance is the same in every sample."; }
        }

        public IReadOnlyList<AlgorithmParameter> Parameters
        {
            get { return Array.Empty<AlgorithmParameter>(); }
        }

        public AbundanceLevel Level
        {
            get { return AbundanceLevel.peptide; }
        }

        public NormalizationResult Normalize(AbundanceMatrix matrix, IReadOnlyDictionary<string, string> parameters,
            IAlgorithmContext context)
        {
            // The median of each sample, not counting what is missing
            var medians = new double[matrix.SampleCount];
            for (int sampleIndex = 0; sampleIndex < matrix.SampleCount; sampleIndex++)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var values = matrix.GetSampleValues(sampleIndex).Where(value => !double.IsNaN(value))
                    .OrderBy(value => value).ToList();
                if (values.Count == 0)
                {
                    medians[sampleIndex] = double.NaN;
                    context.Warn("Nothing was measured in " + matrix.Samples[sampleIndex].Name);
                }
                else if (values.Count % 2 == 1)
                {
                    medians[sampleIndex] = values[values.Count / 2];
                }
                else
                {
                    medians[sampleIndex] = (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;
                }
            }
            var knownMedians = medians.Where(median => !double.IsNaN(median)).ToList();
            double target = knownMedians.Count == 0 ? 0 : knownMedians.Average();

            var normalized = matrix.CopyLog2Values();
            var shifts = new double[matrix.SampleCount];
            for (int sampleIndex = 0; sampleIndex < matrix.SampleCount; sampleIndex++)
            {
                shifts[sampleIndex] = target - medians[sampleIndex];
                for (int featureIndex = 0; featureIndex < matrix.FeatureCount; featureIndex++)
                {
                    // A missing value stays missing: NaN plus anything is NaN
                    normalized[featureIndex, sampleIndex] += shifts[sampleIndex];
                }
            }
            return new NormalizationResult(normalized,
                new Dictionary<string, double[]> { { DIAGNOSTIC_SHIFT, shifts } });
        }
    }
}

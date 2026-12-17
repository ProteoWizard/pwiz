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
using System;
using System.Collections.Generic;

namespace pwiz.Algorithms
{
    /// <summary>
    /// A features x samples matrix of log2 abundances - the unit of exchange between the host and
    /// a normalization or rollup algorithm.
    /// <para>
    /// Values are always log2 of the area (or of whatever quantity the host is normalizing), with
    /// <see cref="double.NaN"/> for missing. The host treats a zero or negative area as missing
    /// before building the matrix, so an algorithm never sees -Infinity. Algorithms must ignore
    /// NaN cells rather than propagate them.
    /// </para>
    /// <para>
    /// The instance is immutable from the algorithm's point of view; results go back in a new
    /// array (see <see cref="NormalizationResult"/> and <see cref="RollupResult"/>). This is a
    /// class rather than a record because its identity is the data array, not its fields.
    /// </para>
    /// </summary>
    public sealed class AbundanceMatrix
    {
        private readonly double[,] _log2Values;

        public AbundanceMatrix(AbundanceLevel level, IReadOnlyList<FeatureInfo> features,
            IReadOnlyList<SampleInfo> samples, double[,] log2Values)
        {
            Level = level;
            Features = features ?? throw new ArgumentNullException(nameof(features));
            Samples = samples ?? throw new ArgumentNullException(nameof(samples));
            _log2Values = log2Values ?? throw new ArgumentNullException(nameof(log2Values));
            if (_log2Values.GetLength(0) != features.Count || _log2Values.GetLength(1) != samples.Count)
            {
                throw new ArgumentException(
                    $@"Matrix is {_log2Values.GetLength(0)}x{_log2Values.GetLength(1)} but there are {features.Count} features and {samples.Count} samples");
            }
        }

        /// <summary>
        /// What the rows are: transitions, peptides or proteins.
        /// </summary>
        public AbundanceLevel Level { get; }

        /// <summary>
        /// Row descriptors, in row order.
        /// </summary>
        public IReadOnlyList<FeatureInfo> Features { get; }

        /// <summary>
        /// Column descriptors, in column order.
        /// </summary>
        public IReadOnlyList<SampleInfo> Samples { get; }

        public int FeatureCount
        {
            get { return Features.Count; }
        }

        public int SampleCount
        {
            get { return Samples.Count; }
        }

        /// <summary>
        /// The log2 abundance of a feature in a sample, or <see cref="double.NaN"/> when missing.
        /// </summary>
        public double this[int featureIndex, int sampleIndex]
        {
            get { return _log2Values[featureIndex, sampleIndex]; }
        }

        public bool IsMissing(int featureIndex, int sampleIndex)
        {
            return double.IsNaN(_log2Values[featureIndex, sampleIndex]);
        }

        /// <summary>
        /// A copy of the values as a fresh [FeatureCount, SampleCount] array. Convenient starting
        /// point for an algorithm that wants to work in place on its own copy.
        /// </summary>
        public double[,] CopyLog2Values()
        {
            return (double[,]) _log2Values.Clone();
        }

        /// <summary>
        /// One feature's values across all samples.
        /// </summary>
        public double[] GetFeatureValues(int featureIndex)
        {
            var row = new double[SampleCount];
            for (int j = 0; j < row.Length; j++)
            {
                row[j] = _log2Values[featureIndex, j];
            }
            return row;
        }

        /// <summary>
        /// One sample's values across all features.
        /// </summary>
        public double[] GetSampleValues(int sampleIndex)
        {
            var column = new double[FeatureCount];
            for (int i = 0; i < column.Length; i++)
            {
                column[i] = _log2Values[i, sampleIndex];
            }
            return column;
        }

        public override string ToString()
        {
            return $@"{Level} matrix {FeatureCount}x{SampleCount}";
        }
    }
}

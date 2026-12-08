/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2014 University of Washington - Seattle, WA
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
using System.Globalization;

namespace pwiz.SkylineAlgorithms.GroupComparison
{
    /// <summary>
    /// One contrast of a fitted <see cref="LinearModel"/>: for a group comparison, the log2 fold
    /// change and its t-test.
    /// </summary>
    public sealed class LinearFitResult
    {
        public LinearFitResult(double estimatedValue, double standardError, double tValue, int degreesOfFreedom, double pValue)
        {
            EstimatedValue = estimatedValue;
            StandardError = standardError;
            TValue = tValue;
            DegreesOfFreedom = degreesOfFreedom;
            PValue = pValue;
        }

        public double EstimatedValue { get; }
        public double StandardError { get; }
        public double TValue { get; }
        public int DegreesOfFreedom { get; }
        public double PValue { get; }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, @"{0} SE {1}",
                EstimatedValue.ToString(@"0.####", CultureInfo.InvariantCulture),
                StandardError.ToString(@"0.####", CultureInfo.InvariantCulture));
        }
    }
}

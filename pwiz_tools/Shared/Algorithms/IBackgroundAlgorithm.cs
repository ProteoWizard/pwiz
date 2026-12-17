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

namespace pwiz.Algorithms
{
    /// <summary>
    /// A background estimation method: given one chromatogram and the boundaries of a peak in it,
    /// says how much of the signal under the peak is background. The method returns the baseline
    /// and leaves the subtraction to the integrator, so that the host can report the background
    /// area and draw the baseline.
    /// </summary>
    public interface IBackgroundAlgorithm : IAlgorithm
    {
        /// <summary>
        /// How the estimator wants the time axis of the chromatograms it is given.
        /// </summary>
        ChromatogramSampling Sampling { get; }

        /// <summary>
        /// Creates an estimator for one set of parameter values.
        /// </summary>
        /// <param name="parameters">Values for <see cref="IAlgorithm.Parameters"/> by name, with
        /// defaults already filled in by the host.</param>
        /// <returns>An estimator that is immutable and safe to call from several threads at once.</returns>
        IBackgroundEstimator CreateEstimator(IReadOnlyDictionary<string, string> parameters);
    }

    /// <summary>
    /// A configured background estimator. See <see cref="IBackgroundAlgorithm"/>.
    /// </summary>
    public interface IBackgroundEstimator
    {
        /// <summary>
        /// Estimates the baseline under one peak.
        /// </summary>
        /// <param name="chromatogram">The chromatogram the peak is in.</param>
        /// <param name="bounds">The boundaries of the peak.</param>
        /// <returns>The background intensity at each of <see cref="Chromatogram.Times"/> (same
        /// length), or null for no background at all. Between two points the baseline is the
        /// straight line joining them. Values at points outside the peak are not used.</returns>
        float[] EstimateBaseline(Chromatogram chromatogram, TimeRange bounds);
    }
}

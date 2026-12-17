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

namespace pwiz.Algorithms
{
    /// <summary>
    /// Qualities of a measured peak that the host records with it.
    /// </summary>
    [Flags]
    public enum PeakFlags
    {
        none = 0,
        /// <summary>
        /// The signal never falls to half the peak height inside the boundaries on at least one
        /// side, so <see cref="PeakMeasurement.Fwhm"/> is the width between the boundaries.
        /// </summary>
        fwhm_degenerate = 1,
        /// <summary>
        /// The peak is cut off by a boundary: the signal at a boundary is still well above the
        /// baseline.
        /// </summary>
        truncated = 2,
        /// <summary>
        /// The integrator could not measure the peak (too few points, a fit that did not
        /// converge). The host treats the area as missing.
        /// </summary>
        not_quantifiable = 4,
    }

    /// <summary>
    /// What a peak integrator measured for one transition.
    /// </summary>
    /// <param name="Area">The area of the peak with the background removed, in intensity x
    /// minutes. The host converts to its own units.</param>
    /// <param name="BackgroundArea">The area of the background under the peak, in intensity x minutes.</param>
    /// <param name="Height">The height of the peak above the baseline.</param>
    /// <param name="ApexTime">The retention time in minutes of the top of the peak.</param>
    /// <param name="Fwhm">The full width of the peak at half its height, in minutes.</param>
    /// <param name="Flags">Qualities of the measurement.</param>
    /// <param name="Values">Further results, one per <see cref="IPeakIntegrationAlgorithm.Values"/>
    /// in the same order (NaN for one that could not be determined), or null when the algorithm
    /// declares none.</param>
    public sealed record PeakMeasurement(
        double Area,
        double BackgroundArea,
        double Height,
        double ApexTime,
        double Fwhm,
        PeakFlags Flags = PeakFlags.none,
        IReadOnlyList<double> Values = null)
    {
        /// <summary>
        /// The measurement of a peak that could not be measured.
        /// </summary>
        public static readonly PeakMeasurement NOT_QUANTIFIABLE = new PeakMeasurement(double.NaN, double.NaN,
            double.NaN, double.NaN, double.NaN, PeakFlags.not_quantifiable);

        public bool IsQuantifiable
        {
            get { return (Flags & PeakFlags.not_quantifiable) == 0; }
        }
    }
}

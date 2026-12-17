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
    /// A peak integration method: given the chromatograms of a precursor and the boundaries of a
    /// peak, measures the area and shape of the peak for each transition. The boundaries may come
    /// from a peak detector, from the user, or from the host's own imputation, so the method must
    /// not assume anything about how they were chosen.
    /// </summary>
    public interface IPeakIntegrationAlgorithm : IAlgorithm
    {
        /// <summary>
        /// How the integrator wants the time axis of the chromatograms it is given.
        /// </summary>
        ChromatogramSampling Sampling { get; }

        /// <summary>
        /// True when the method deals with background itself. The host then does not offer a
        /// choice of background method and passes no baselines.
        /// </summary>
        bool HandlesBackground { get; }

        /// <summary>
        /// Results the method reports for each peak beyond the fields of <see cref="PeakMeasurement"/>
        /// (a fitted shape parameter, an uncertainty). The host stores them with the chosen peak and
        /// offers them in its reports. Empty when there are none.
        /// </summary>
        IReadOnlyList<PeakValueInfo> Values { get; }

        /// <summary>
        /// Creates an integrator for one set of parameter values.
        /// </summary>
        /// <param name="parameters">Values for <see cref="IAlgorithm.Parameters"/> by name, with
        /// defaults already filled in by the host.</param>
        /// <returns>An integrator that is immutable and safe to call from several threads at once.</returns>
        IPeakIntegrator CreateIntegrator(IReadOnlyDictionary<string, string> parameters);
    }

    /// <summary>
    /// Describes one extra result of a peak integration method.
    /// </summary>
    /// <param name="Name">Stable identifier, unique within the algorithm. The host stores it in
    /// saved files. Letters, digits, '_' and '-' only.</param>
    /// <param name="DisplayName">Column caption shown to users.</param>
    /// <param name="Description">One or two sentences for a tooltip; may be null.</param>
    public sealed record PeakValueInfo(string Name, string DisplayName, string Description = null)
    {
        public override string ToString()
        {
            return Name;
        }
    }

    /// <summary>
    /// A configured peak integrator. See <see cref="IPeakIntegrationAlgorithm"/>.
    /// </summary>
    public interface IPeakIntegrator
    {
        /// <summary>
        /// Measures one precursor's peak in every one of its transitions.
        /// </summary>
        /// <returns>One measurement per transition, in the order of
        /// <see cref="PrecursorChromatograms.Chromatograms"/>. A transition that cannot be measured
        /// gets <see cref="PeakMeasurement.NOT_QUANTIFIABLE"/>, not an exception. Must give the same
        /// result every time it is called with the same input.</returns>
        IReadOnlyList<PeakMeasurement> Integrate(PeakIntegrationInput input);
    }

    /// <summary>
    /// The input to <see cref="IPeakIntegrator.Integrate"/>.
    /// </summary>
    /// <param name="Peptide">Every chromatogram of the peptide, for a method that uses the other
    /// precursors as well.</param>
    /// <param name="PrecursorIndex">Which of <see cref="PeptideChromatograms.Precursors"/> to measure.</param>
    /// <param name="Peak">The boundaries to integrate between.</param>
    /// <param name="Baselines">The background under the peak for each transition, from the host's
    /// background method (see <see cref="IBackgroundEstimator.EstimateBaseline"/>): one array per
    /// transition, a null array meaning no background. Null when
    /// <see cref="IPeakIntegrationAlgorithm.HandlesBackground"/> is true.</param>
    public sealed record PeakIntegrationInput(
        PeptideChromatograms Peptide,
        int PrecursorIndex,
        PrecursorPeak Peak,
        IReadOnlyList<float[]> Baselines = null)
    {
        public PrecursorChromatograms Precursor
        {
            get { return Peptide.Precursors[PrecursorIndex]; }
        }
    }
}

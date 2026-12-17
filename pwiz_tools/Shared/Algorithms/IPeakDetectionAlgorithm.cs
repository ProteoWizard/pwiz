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
    /// A peak detection method: finds the places where a peptide may have eluted, given all of its
    /// chromatograms in one run. The method decides for itself how the transitions of a precursor
    /// and the precursors of a peptide (for example a light and heavy pair) relate.
    /// <para>
    /// Detection is called once per peptide per run, from several threads at once. So that
    /// parameter values are parsed only once, the host asks for a configured
    /// <see cref="IPeakDetector"/> and reuses it for every peptide.
    /// </para>
    /// </summary>
    public interface IPeakDetectionAlgorithm : IAlgorithm
    {
        /// <summary>
        /// How the detector wants the time axis of the chromatograms it is given.
        /// </summary>
        ChromatogramSampling Sampling { get; }

        /// <summary>
        /// Creates a detector for one set of parameter values.
        /// </summary>
        /// <param name="parameters">Values for <see cref="IAlgorithm.Parameters"/> by name, with
        /// defaults already filled in by the host.</param>
        /// <returns>A detector that is immutable and safe to call from several threads at once.
        /// It may also implement <see cref="IRunPeakDetector"/>.</returns>
        IPeakDetector CreateDetector(IReadOnlyDictionary<string, string> parameters);
    }

    /// <summary>
    /// A configured peak detector. See <see cref="IPeakDetectionAlgorithm"/>.
    /// </summary>
    public interface IPeakDetector
    {
        /// <summary>
        /// Proposes candidate peaks for one peptide in one run.
        /// </summary>
        /// <param name="peptide">Every chromatogram of the peptide.</param>
        /// <param name="maxCandidates">The most candidates the host will keep. Returning more is
        /// allowed but wasteful.</param>
        /// <returns>The candidates, in any order; the order carries no meaning. Empty when no peak
        /// was found. Must give the same result every time it is called with the same input.</returns>
        IReadOnlyList<PeakCandidate> DetectPeaks(PeptideChromatograms peptide, int maxCandidates);
    }

    /// <summary>
    /// Optional second interface of an <see cref="IPeakDetector"/> that needs to see many peptides
    /// together to get the right answer - for example to settle which of two peptides a peak
    /// belongs to, or to learn a retention time shift from the whole run. A host that supports it
    /// calls this in place of <see cref="IPeakDetector.DetectPeaks"/>; a host that does not calls
    /// <see cref="IPeakDetector.DetectPeaks"/> one peptide at a time, which must still work.
    /// </summary>
    public interface IRunPeakDetector : IPeakDetector
    {
        /// <summary>
        /// Proposes candidate peaks for every peptide of one run.
        /// </summary>
        /// <param name="peptides">The peptides of the run.</param>
        /// <param name="maxCandidatesPerPeptide">The most candidates the host will keep per peptide.</param>
        /// <param name="context">Cancellation, progress and warnings.</param>
        /// <returns>One list of candidates per peptide, in the order of <paramref name="peptides"/>.</returns>
        IReadOnlyList<IReadOnlyList<PeakCandidate>> DetectPeaks(IReadOnlyList<PeptideChromatograms> peptides,
            int maxCandidatesPerPeptide, IAlgorithmContext context);
    }
}

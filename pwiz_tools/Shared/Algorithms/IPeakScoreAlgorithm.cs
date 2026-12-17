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
    /// A peak score: one number that says something about how good a candidate peak is. A host
    /// uses scores to choose the best candidate for a peptide, either one score alone or several
    /// combined by a model it trains.
    /// <para>
    /// A score sees only chromatograms, boundaries and measurements. It is never told which peak
    /// detector proposed the candidate, so any score can be used with any detector. The host
    /// identifies the score in its saved files by <see cref="IAlgorithmLibrary.Name"/> plus
    /// <see cref="IAlgorithm.Name"/>.
    /// </para>
    /// </summary>
    public interface IPeakScoreAlgorithm : IAlgorithm
    {
        /// <summary>
        /// How the scorer wants the time axis of the chromatograms it is given.
        /// </summary>
        ChromatogramSampling Sampling { get; }

        /// <summary>
        /// True when a larger value means a better peak, false when a smaller value does.
        /// </summary>
        bool IsHigherBetter { get; }

        /// <summary>
        /// True when the score compares analyte precursors with standard precursors
        /// (<see cref="PrecursorChromatograms.IsStandard"/>) and cannot be computed without both.
        /// </summary>
        bool UsesStandards { get; }

        /// <summary>
        /// True when the score is computed from MS1 chromatograms
        /// (<see cref="ChromatogramSource.ms1"/>) and cannot be computed without them.
        /// </summary>
        bool UsesMs1 { get; }

        /// <summary>
        /// Creates a scorer for one set of parameter values.
        /// </summary>
        /// <param name="parameters">Values for <see cref="IAlgorithm.Parameters"/> by name, with
        /// defaults already filled in by the host.</param>
        /// <returns>A scorer that is immutable and safe to call from several threads at once.</returns>
        IPeakScorer CreateScorer(IReadOnlyDictionary<string, string> parameters);
    }

    /// <summary>
    /// A configured peak scorer. See <see cref="IPeakScoreAlgorithm"/>.
    /// </summary>
    public interface IPeakScorer
    {
        /// <summary>
        /// Scores one candidate peak of one peptide.
        /// </summary>
        /// <returns>The score, or NaN when it cannot be computed for this candidate. Must give the
        /// same result every time it is called with the same input.</returns>
        float Score(PeakScoringInput input);
    }

    /// <summary>
    /// The input to <see cref="IPeakScorer.Score"/>.
    /// </summary>
    /// <param name="Peptide">Every chromatogram of the peptide.</param>
    /// <param name="Candidate">The candidate peak to score.</param>
    /// <param name="Measurements">What the host's peak integration method measured for the
    /// candidate: one list per precursor in the order of <see cref="PeptideChromatograms.Precursors"/>
    /// (null where the candidate has no peak for the precursor), each with one measurement per
    /// transition.</param>
    public sealed record PeakScoringInput(
        PeptideChromatograms Peptide,
        PeakCandidate Candidate,
        IReadOnlyList<IReadOnlyList<PeakMeasurement>> Measurements);
}

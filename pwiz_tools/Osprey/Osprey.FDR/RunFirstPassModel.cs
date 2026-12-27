/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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

namespace pwiz.Osprey.FDR
{
    /// <summary>
    /// What one run's own first-pass model (<see cref="PerFileFirstPassModel"/>) leaves for its
    /// second pass: the final round's model, the calibration map its scores went through, and
    /// the run's protein-best column with its floor. The second pass scores a moved row with
    /// <see cref="Model"/>, appending the row's protein-best value (the floor for an entry the
    /// run had no row for), and puts the score through <see cref="Calibrate"/>, so the row lands
    /// on the scale of the run's first-pass scores.
    ///
    /// <para>A run whose model passed fewer targets than its best single feature was scored with
    /// that feature instead (<see cref="FallbackFeature"/>), and its second pass scores a moved row
    /// with the same feature.</para>
    /// </summary>
    public sealed class RunFirstPassModel
    {
        /// <summary>The <see cref="FallbackFeature"/> of a run scored by its model.</summary>
        public const int NO_FALLBACK = -1;

        /// <param name="model">The final round's model: fold weights or trees, and the standardizer.</param>
        /// <param name="calibrationThreshold">The raw score the calibration maps to 0.</param>
        /// <param name="calibrationDenominator">The raw score distance the calibration maps to 1.</param>
        /// <param name="proteinBestColumn">The run's protein-best value per row, in row order, or
        /// null when the model was trained without the column.</param>
        /// <param name="proteinBestFloor">The value of an entry the run had no row for.</param>
        /// <param name="fallbackFeature">The index, in the FDR feature vector, of the single feature
        /// the run was scored with in place of its model, or <see cref="NO_FALLBACK"/>.</param>
        public RunFirstPassModel(PercolatorResults model, double calibrationThreshold, double calibrationDenominator,
            double[] proteinBestColumn, double proteinBestFloor, int fallbackFeature = NO_FALLBACK)
        {
            if (!(calibrationDenominator > 0))
                throw new ArgumentOutOfRangeException(nameof(calibrationDenominator), @"The calibration denominator must be positive.");
            if (fallbackFeature < NO_FALLBACK)
                throw new ArgumentOutOfRangeException(nameof(fallbackFeature), @"The fallback feature must be an index or NO_FALLBACK.");
            Model = model;
            CalibrationThreshold = calibrationThreshold;
            CalibrationDenominator = calibrationDenominator;
            ProteinBestColumn = proteinBestColumn;
            ProteinBestFloor = proteinBestFloor;
            FallbackFeature = fallbackFeature;
        }

        /// <summary>The final round's model.</summary>
        public PercolatorResults Model { get; }

        /// <summary>
        /// The index, in the FDR feature vector (the model's input order, before any protein-best
        /// column), of the single feature that scores the run in place of <see cref="Model"/>, or
        /// <see cref="NO_FALLBACK"/> when the model scores it. Set when the model's out-of-fold
        /// scores passed fewer targets at the run's precursor q than the run's best single feature
        /// did, as Percolator falls back to its best initial direction.
        /// </summary>
        public int FallbackFeature { get; }

        /// <summary>Whether <see cref="FallbackFeature"/> scores the run in place of its model.</summary>
        public bool UsesFallbackFeature => FallbackFeature != NO_FALLBACK;

        /// <summary>The raw score the calibration maps to 0: the lowest target passing the run's
        /// precursor q, or the run's best decoy when no target passes; far above every raw score
        /// when the run was excluded from the experiment competition.</summary>
        public double CalibrationThreshold { get; }

        /// <summary>The threshold less the median best decoy per entry; the run's score range
        /// when the run was excluded.</summary>
        public double CalibrationDenominator { get; }

        /// <summary>The run's protein-best value per row, in row order, or null.</summary>
        public double[] ProteinBestColumn { get; }

        /// <summary>The value of an entry the run had no first-pass row for.</summary>
        public double ProteinBestFloor { get; }

        /// <summary>
        /// How the model looked on the run's own rows, for the diagnostics report, or null on a
        /// model that carries none (a file written before the summary was saved).
        /// </summary>
        public RunModelSummary Summary { get; private set; }

        /// <summary>This model with <paramref name="summary"/> as its <see cref="Summary"/>.</summary>
        public RunFirstPassModel WithSummary(RunModelSummary summary)
        {
            var copy = ScoresProteinBonus
                ? WithProteinBonus(ProteinBonusColumn, ProteinBonusThreshold)
                : new RunFirstPassModel(Model, CalibrationThreshold, CalibrationDenominator, ProteinBestColumn,
                    ProteinBestFloor, FallbackFeature);
            copy.Summary = summary;
            return copy;
        }

        /// <summary>
        /// Under <c>--protein-boost bonus</c>, the run's protein bonus per row, in row order, before the
        /// threshold gate (<see cref="ProteinBonus"/>), on the model its first pass trained; null otherwise,
        /// and null on a model loaded from its file, whose bonuses are the stub parquet's protein column.
        /// The model never saw it: it is added to the calibrated score.
        /// </summary>
        public double[] ProteinBonusColumn { get; private set; }

        /// <summary>The calibrated score at or above which a row gains its bonus.</summary>
        public double ProteinBonusThreshold { get; private set; } = double.MaxValue;

        /// <summary>Whether the run's scores carry the post-classifier protein bonus.</summary>
        public bool ScoresProteinBonus { get; private set; }

        /// <summary>
        /// This model with the run's protein bonus, which its first pass added to the calibrated scores:
        /// <paramref name="bonusColumn"/> the bonus per row where the first pass computed it, or null for a
        /// model loaded from its file.
        /// </summary>
        public RunFirstPassModel WithProteinBonus(double[] bonusColumn, double threshold)
        {
            var copy = new RunFirstPassModel(Model, CalibrationThreshold, CalibrationDenominator, ProteinBestColumn,
                ProteinBestFloor, FallbackFeature)
            {
                ProteinBonusColumn = bonusColumn,
                ProteinBonusThreshold = threshold,
                ScoresProteinBonus = true,
                Summary = Summary
            };
            return copy;
        }

        /// <summary>
        /// The score a rescored row takes from its calibrated score and its entry's bonus: with the
        /// bonus when the score reaches the threshold, exactly as the first pass added it.
        /// </summary>
        public double AddProteinBonus(double calibratedScore, double bonus)
        {
            return ScoresProteinBonus ? ProteinBonus.Add(calibratedScore, bonus, ProteinBonusThreshold) : calibratedScore;
        }

        /// <summary>Whether the model was trained with the protein-best column.</summary>
        public bool ScoresProteinBest => ProteinBestFeature.IsAppendedTo(Model?.FeatureNames);

        /// <summary>The calibrated score of a raw model score, the map the run's first-pass scores went through.</summary>
        public double Calibrate(double rawScore)
        {
            return (rawScore - CalibrationThreshold) / CalibrationDenominator;
        }
    }
}

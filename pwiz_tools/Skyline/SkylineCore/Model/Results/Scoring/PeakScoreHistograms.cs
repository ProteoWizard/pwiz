/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Results.Scoring
{
    /// <summary>
    /// How many targets, decoys and second best peaks have each score: the composite score of a model, with the
    /// p values and q values it gives them, or the score of one of the model's calculators.
    /// </summary>
    public class PeakScoreHistograms
    {
        public const int BAR_COUNT = 20;
        public const int TARGETS = 0;
        public const int DECOYS = 1;
        public const int SECOND_BEST = 2;

        /// <param name="scoringModel">The model that scores the peaks</param>
        /// <param name="targetDecoyGenerator">The peaks to score</param>
        /// <param name="calculatorIndex">Which of the model's calculators, or null for the model's composite score</param>
        public PeakScoreHistograms(IPeakScoringModel scoringModel, TargetDecoyGenerator targetDecoyGenerator, int? calculatorIndex)
        {
            var targetScores = new List<double>(targetDecoyGenerator.TargetCount);
            var decoyScores = new List<double>(targetDecoyGenerator.DecoyCount);
            var secondBestScores = new List<double>(targetDecoyGenerator.TargetCount);
            // Evaluate each score on the best peak according to that score (either individual calculator or composite)
            if (calculatorIndex.HasValue)
            {
                targetDecoyGenerator.GetScoresForCalculator(calculatorIndex.Value, targetScores, decoyScores, secondBestScores);
            }
            else
            {
                var modelParameters = scoringModel.IsTrained
                    ? scoringModel.Parameters
                    : new LinearModelParams(scoringModel.PeakFeatureCalculators.Count);
                targetDecoyGenerator.GetScores(modelParameters, targetScores, decoyScores, secondBestScores);
            }

            var scoreGroups = new List<List<double>> {targetScores, decoyScores, secondBestScores};
            Scores = new ScoreHistogramGroup(scoreGroups);
            if (calculatorIndex.HasValue)
                return;

            var pValueGroups = scoreGroups.Select(group =>
                group.Select(score => 1 - Statistics.PNorm(score)).ToList()).ToList();
            // Compute q values for targets only
            var pStats = new Statistics(pValueGroups[TARGETS]);
            var qValueGroup = pStats.Qvalues(MProphetPeakScoringModel.DEFAULT_R_LAMBDA, MProphetPeakScoringModel.PI_ZERO_MIN).ToList();
            PValues = new ScoreHistogramGroup(pValueGroups);
            QValues = new ScoreHistogramGroup(new[] {qValueGroup});

            // Proportion of expected nulls, with its enforced minimum
            double piZero = Math.Max(pStats.PiZero(MProphetPeakScoringModel.DEFAULT_R_LAMBDA), MProphetPeakScoringModel.PI_ZERO_MIN);
            ExpectedNulls = piZero * targetScores.Count / BAR_COUNT;
        }

        public ScoreHistogramGroup Scores { get; }

        /// <summary>The p values of a composite score, or null for a calculator's</summary>
        public ScoreHistogramGroup PValues { get; }

        /// <summary>The q values of the targets for a composite score, or null for a calculator's</summary>
        public ScoreHistogramGroup QValues { get; }

        /// <summary>How many targets each bin of the p values would have by chance</summary>
        public double ExpectedNulls { get; }

        /// <summary>
        /// The normal distribution the composite scores of the null peaks should follow, as high as the histogram of
        /// the decoys or second best peaks the model was trained with. Empty when no peak has a score.
        /// </summary>
        public IList<ScoreHistogramBin> GetNormalCurve(IPeakScoringModel scoringModel)
        {
            var curve = new List<ScoreHistogramBin>();
            if (scoringModel.Parameters == null || Scores.AllUnknownScores)
                return curve;

            // Calculate scale value for normal curve by calculating area of decoy histogram.
            double yScaleDecoy = GetTrapezoidalArea(Scores.BinGroups[DECOYS]);
            double yScaleSecondBest = GetTrapezoidalArea(Scores.BinGroups[SECOND_BEST]);
            double yScale = 0;
            if (scoringModel.UsesDecoys && scoringModel.UsesSecondBest)
                yScale = (yScaleDecoy + yScaleSecondBest) / 2.0;
            else if (scoringModel.UsesSecondBest)
                yScale = yScaleSecondBest;
            else if (scoringModel.UsesDecoys)
                yScale = yScaleDecoy;
            if (yScale == 0)
            {
                // If no decoys, use target points to scale the normal curve
                // as if there were an equal number of targets and decoys
                yScale = GetTrapezoidalArea(Scores.BinGroups[TARGETS]);
            }
            double binWidth = (Scores.Max - Scores.Min) / BAR_COUNT;
            if (binWidth <= 0)
                return curve;
            yScale *= binWidth;

            // Expand graph range to accomodate the norm curve.
            double max = Math.Max(Scores.Max, 4);
            for (double x = Math.Min(Scores.Min, -4); x < max; x += binWidth / 8)
                curve.Add(new ScoreHistogramBin(x, Statistics.DNorm(x) * yScale));
            return curve;
        }

        private static double GetTrapezoidalArea(IEnumerable<ScoreHistogramBin> bins)
        {
            double area = 0;
            double previousHeight = 0;
            foreach (var bin in bins)
            {
                // Add trapezoidal area.
                area += Math.Max(previousHeight, bin.Count) - Math.Abs(previousHeight - bin.Count) / 2;
                previousHeight = bin.Count;
            }
            return area;
        }
    }

    /// <summary>The middle of a histogram's bin, and how many values it has.</summary>
    public struct ScoreHistogramBin
    {
        public ScoreHistogramBin(double center, double count) : this()
        {
            Center = center;
            Count = count;
        }

        public double Center { get; }
        public double Count { get; }
    }

    /// <summary>
    /// Histograms of groups of scores with the same bins. When some of the scores are unknown, they are counted in one
    /// more bin, apart from the others at the right.
    /// </summary>
    public class ScoreHistogramGroup
    {
        public double Min { get; private set; }
        public double Max { get; private set; }
        public bool AllUnknownScores { get; private set; }
        public bool HasUnknownScores { get; private set; }
        public IList<List<ScoreHistogramBin>> BinGroups { get; private set; }

        public ScoreHistogramGroup(ICollection<List<double>> scoreGroups)
        {
            var histogramList = scoreGroups.Select(scoreGroup => new HistogramData(scoreGroup)).ToList();

            double binWidth = InitBinGroups(histogramList);

            HasUnknownScores = histogramList.Sum(histogram => histogram.CountUnknowns) > 0;
            if (HasUnknownScores)
            {
                Max += (Max - Min) * 0.2;
                for (int i = 0; i < scoreGroups.Count; ++i)
                {
                    BinGroups[i].Add(new ScoreHistogramBin(Max, histogramList[i].CountUnknowns));
                }

                Max += binWidth;
            }
        }

        private double InitBinGroups(IList<HistogramData> histogramList, double? min = null)
        {
            Min = min ?? histogramList.Select(histogram => histogram.Min).Min();
            Max = histogramList.Select(histogram => histogram.Max).Max();
            BinGroups = histogramList.Select(group => new List<ScoreHistogramBin>()).ToList();
            double binWidth = (Max - Min) / PeakScoreHistograms.BAR_COUNT;
            AllUnknownScores = histogramList.All(histogram => histogram.Scores.Count == histogram.CountUnknowns);
            if (AllUnknownScores)
            {
                Min = -1;
                Max = 1;
                binWidth = 2.0 / PeakScoreHistograms.BAR_COUNT;
            }
            else
            {
                double minTemp = Min;
                BinGroups = histogramList.Select(histogram => histogram.ComputeHistogram(minTemp, binWidth)).ToList();

                int minVisibleBinIndex = GetMinVisibleBinIndex();
                if (minVisibleBinIndex > 0)
                    return InitBinGroups(histogramList, Min + binWidth * minVisibleBinIndex);
            }

            return binWidth;
        }

        private int GetMinVisibleBinIndex()
        {
            const double minPercentOfMax = 0.0001;
            double maxBar = BinGroups.SelectMany(g => g).Max(bin => bin.Count);
            return BinGroups.Select(g => g.IndexOf(bin => bin.Count / maxBar >= minPercentOfMax)).Min();
        }

        protected bool Equals(ScoreHistogramGroup other)
        {
            return Min.Equals(other.Min) &&
                Max.Equals(other.Max) &&
                AllUnknownScores.Equals(other.AllUnknownScores) &&
                HasUnknownScores.Equals(other.HasUnknownScores) &&
                BinGroups.Count == other.BinGroups.Count &&
                BinGroups.Zip(other.BinGroups, (bins, binsOther) => bins.SequenceEqual(binsOther)).All(equal => equal);
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((ScoreHistogramGroup) obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hashCode = Min.GetHashCode();
                hashCode = (hashCode*397) ^ Max.GetHashCode();
                hashCode = (hashCode*397) ^ AllUnknownScores.GetHashCode();
                hashCode = (hashCode*397) ^ HasUnknownScores.GetHashCode();
                return hashCode;
            }
        }

        private class HistogramData
        {
            public double Min { get; }
            public double Max { get; }
            public int CountUnknowns { get; }
            public IList<double> Scores { get; }

            public HistogramData(IList<double> scores)
            {
                Scores = scores;
                Min = float.MaxValue;
                Max = float.MinValue;
                foreach (var score in scores)
                {
                    if (TargetDecoyGenerator.IsUnknown(score))
                    {
                        CountUnknowns++;
                    }
                    else
                    {
                        Min = Math.Min(Min, score);
                        Max = Math.Max(Max, score);
                    }
                }
            }

            public List<ScoreHistogramBin> ComputeHistogram(double min, double binWidth)
            {
                // Scores all alike have a single bin
                int binCount = binWidth.Equals(0) ? 1 : PeakScoreHistograms.BAR_COUNT;
                double divisor = binWidth.Equals(0) ? 1 : binWidth;
                var counts = new int[binCount];
                foreach (var score in Scores)
                {
                    if (!TargetDecoyGenerator.IsUnknown(score))
                        counts[Math.Max(0, Math.Min(binCount - 1, (int) ((score - min) / divisor)))]++;
                }
                return counts.Select((count, i) => new ScoreHistogramBin(min + i * binWidth + binWidth / 2, count)).ToList();
            }
        }
    }
}

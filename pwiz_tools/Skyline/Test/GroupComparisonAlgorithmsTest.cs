/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.DataAnalysis.Matrices;
using pwiz.SkylineAlgorithms.GroupComparison;
using pwiz.SkylineTestUtil;
using CommonAnalysis = pwiz.Common.DataAnalysis;
using CommonFoldChange = pwiz.Common.DataAnalysis.FoldChange;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// The group comparison algorithms in SkylineAlgorithms give the same numbers, to the last
    /// digit, as the copies in pwiz.Common that Skyline's group comparisons use.
    /// </summary>
    [TestClass]
    public class GroupComparisonAlgorithmsTest : AbstractUnitTest
    {
        private const int RUN_COUNT = 12;
        private const int FEATURE_COUNT = 4;

        [TestMethod]
        public void TestGroupComparisonDesignMatrixParity()
        {
            var random = new Random(1);
            for (int iTrial = 0; iTrial < 10; iTrial++)
            {
                var rows = RandomRows(random, iTrial % 2 == 0);
                var dataSet = MakeDataSet(rows);
                var commonDataSet = MakeCommonDataSet(rows);
                foreach (bool includeInteraction in new[] { false, true })
                {
                    AssertSameResults(
                        CommonFoldChange.DesignMatrix.GetDesignMatrix(commonDataSet, includeInteraction).PerformLinearFit(new QrFactorizationCache()),
                        DesignMatrix.GetDesignMatrix(dataSet, includeInteraction).PerformLinearFit());
                }
                AssertSameResults(
                    CommonFoldChange.DesignMatrix.GetRunQuantificationDesignMatrix(commonDataSet).PerformLinearFit(new QrFactorizationCache()),
                    DesignMatrix.GetRunQuantificationDesignMatrix(dataSet).PerformLinearFit());
            }
        }

        [TestMethod]
        public void TestMedianPolishParity()
        {
            var random = new Random(2);
            var matrix = new double?[RUN_COUNT, FEATURE_COUNT];
            for (int iRow = 0; iRow < RUN_COUNT; iRow++)
            {
                for (int iCol = 0; iCol < FEATURE_COUNT; iCol++)
                {
                    if (random.NextDouble() > 0.15)
                    {
                        matrix[iRow, iCol] = 10 + iCol + 3 * random.NextDouble();
                    }
                }
            }
            var expected = CommonAnalysis.MedianPolish.GetMedianPolish(matrix);
            var actual = MedianPolish.GetMedianPolish(matrix);
            Assert.AreEqual(expected.OverallConstant, actual.OverallConstant);
            CollectionAssert.AreEqual(expected.RowEffects, actual.RowEffects.ToArray());
            CollectionAssert.AreEqual(expected.ColumnEffects, actual.ColumnEffects.ToArray());
        }

        [TestMethod]
        public void TestAdjustPValuesParity()
        {
            var random = new Random(3);
            var pValues = Enumerable.Range(0, 200).Select(i => Math.Pow(random.NextDouble(), 3)).ToArray();
            CollectionAssert.AreEqual(CommonAnalysis.PValues.AdjustPValues(pValues), PValues.AdjustPValues(pValues));
        }

        /// <summary>
        /// With one feature and every run its own subject, the fold change is the difference of the
        /// group means and its p-value is that of Student's two-sample t-test.
        /// </summary>
        [TestMethod]
        public void TestGroupComparerIsStudentTTest()
        {
            var random = new Random(4);
            var areas = Enumerable.Range(0, RUN_COUNT).Select(run => Math.Pow(2, 15 + (run % 2) + random.NextDouble())).ToArray();
            var rows = areas.Select((area, run) => new FeatureAbundance { Run = run, Intensity = area, Control = run % 2 == 0 }).ToArray();
            var result = new GroupComparer().CalculateFoldChange(rows).LinearFitResult;

            var control = areas.Where((area, run) => run % 2 == 0).Select(area => Math.Log(area, 2)).ToArray();
            var treated = areas.Where((area, run) => run % 2 != 0).Select(area => Math.Log(area, 2)).ToArray();
            double pooledVariance = (SumOfSquares(control) + SumOfSquares(treated)) / (RUN_COUNT - 2);
            double standardError = Math.Sqrt(pooledVariance * (1.0 / control.Length + 1.0 / treated.Length));
            Assert.AreEqual(treated.Average() - control.Average(), result.EstimatedValue, 1e-12);
            Assert.AreEqual(standardError, result.StandardError, 1e-12);
            Assert.AreEqual(RUN_COUNT - 2, result.DegreesOfFreedom);
        }

        [TestMethod]
        public void TestMedianNormalization()
        {
            var areasByRun = new[]
            {
                new[] { 4.0, 16, 64 },
                new[] { 8.0, 32, 128, 512 },
                new[] { 0.5, 2, 8 },
                Array.Empty<double>(),
            };
            var normalization = new MedianNormalization(areasByRun);
            // The log2 medians are 4, 6 (between 5 and 7) and 1 (areas below 1 count as 1)
            Assert.AreEqual(4, normalization.MedianLog2Median, 1e-12);
            Assert.AreEqual(2, normalization.GetLog2Adjustment(1).Value, 1e-12);
            Assert.AreEqual(8, normalization.Normalize(1, 32).Value, 1e-12);
            Assert.IsNull(normalization.Normalize(3, 32));
        }

        private static double SumOfSquares(double[] values)
        {
            double mean = values.Average();
            return values.Sum(value => (value - mean) * (value - mean));
        }

        private static void AssertSameResults(IList<CommonAnalysis.LinearFitResult> expected, IList<LinearFitResult> actual)
        {
            Assert.AreEqual(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.AreEqual(expected[i].EstimatedValue, actual[i].EstimatedValue);
                Assert.AreEqual(expected[i].StandardError, actual[i].StandardError);
                Assert.AreEqual(expected[i].TValue, actual[i].TValue);
                Assert.AreEqual(expected[i].DegreesOfFreedom, actual[i].DegreesOfFreedom);
                Assert.AreEqual(expected[i].PValue, actual[i].PValue);
            }
        }

        /// <summary>
        /// Every feature in every run, except a few missing values. With bio replicates, pairs of
        /// runs measure the same subject.
        /// </summary>
        private static IList<FeatureAbundance> RandomRows(Random random, bool bioReplicates)
        {
            var rows = new List<FeatureAbundance>();
            for (int run = 0; run < RUN_COUNT; run++)
            {
                bool control = run < RUN_COUNT / 2;
                for (int feature = 0; feature < FEATURE_COUNT; feature++)
                {
                    if (random.NextDouble() < 0.1)
                    {
                        continue;
                    }
                    rows.Add(new FeatureAbundance
                    {
                        Run = run,
                        Feature = feature,
                        Control = control,
                        BioReplicate = bioReplicates ? (run / 2).ToString() : run.ToString(),
                        Intensity = Math.Pow(2, 12 + feature + (control ? 0 : 1) + random.NextDouble()),
                    });
                }
            }
            return rows;
        }

        private static FoldChangeDataSet MakeDataSet(IList<FeatureAbundance> rows)
        {
            var subjects = rows.Select(row => row.BioReplicate).Distinct().ToList();
            return new FoldChangeDataSet(rows.Select(row => row.GetLog2Abundance()).ToArray(),
                rows.Select(row => row.Feature).ToArray(),
                rows.Select(row => row.Run).ToArray(),
                rows.Select(row => subjects.IndexOf(row.BioReplicate)).ToArray(),
                subjects.Select(subject => rows.First(row => row.BioReplicate == subject).Control).ToArray());
        }

        private static CommonFoldChange.FoldChangeDataSet MakeCommonDataSet(IList<FeatureAbundance> rows)
        {
            var dataSet = MakeDataSet(rows);
            return new CommonFoldChange.FoldChangeDataSet(dataSet.Abundances.ToArray(), dataSet.Features.ToArray(),
                dataSet.Runs.ToArray(), dataSet.Subjects.ToArray(), dataSet.SubjectControls.ToArray());
        }
    }
}

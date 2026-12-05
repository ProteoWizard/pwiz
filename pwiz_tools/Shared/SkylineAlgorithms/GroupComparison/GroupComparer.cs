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

namespace pwiz.SkylineAlgorithms.GroupComparison
{
    /// <summary>
    /// How the features (transitions or peptides) of a protein or peptide become one abundance
    /// per run before the groups are compared, the choices in Skyline's Edit Group Comparison form.
    /// </summary>
    public enum SummarizationMethod
    {
        /// <summary>Sum the features' areas in each run; runs missing a feature are left out.</summary>
        average,
        /// <summary>Tukey's median polish of the log2 areas, as MSstats does.</summary>
        median_polish,
        /// <summary>A linear model with a coefficient per feature and per run.</summary>
        regression,
    }

    /// <summary>
    /// The area of one feature in one run, with the group the run belongs to.
    /// </summary>
    public class FeatureAbundance
    {
        /// <summary>Which transition or peptide this is, numbered from 0.</summary>
        public int Feature { get; set; }
        /// <summary>Which run (replicate) this is, numbered from 0.</summary>
        public int Run { get; set; }
        /// <summary>The (normalized) area.</summary>
        public double Intensity { get; set; }
        /// <summary>What the area is divided by, such as the area of a labeled standard.</summary>
        public double Denominator { get; set; } = 1;
        /// <summary>Whether the run is in the control group.</summary>
        public bool Control { get; set; }
        /// <summary>The biological replicate (subject) the run measured, or null if every run is
        /// its own subject.</summary>
        public string BioReplicate { get; set; }

        public double GetLog2Abundance()
        {
            return GroupComparer.CalcLog2Abundance(Intensity, Denominator);
        }
    }

    /// <summary>
    /// The abundance of a protein or peptide in one run after summarization.
    /// </summary>
    public class RunAbundance
    {
        public int Run { get; set; }
        public bool Control { get; set; }
        public string BioReplicate { get; set; }
        public double Log2Abundance { get; set; }
    }

    public class GroupComparisonResult
    {
        public GroupComparisonResult(LinearFitResult linearFitResult, int replicateCount, IList<RunAbundance> runAbundances)
        {
            LinearFitResult = linearFitResult;
            ReplicateCount = replicateCount;
            RunAbundances = runAbundances;
        }

        /// <summary>The log2 fold change of the compared group over the control, and its t-test.</summary>
        public LinearFitResult LinearFitResult { get; }
        public int ReplicateCount { get; }
        public IList<RunAbundance> RunAbundances { get; }
    }

    /// <summary>
    /// The fold change of one protein or peptide between a group of runs and a control group, as
    /// Skyline's group comparisons calculate it (pwiz.Skyline.Model.GroupComparison.GroupComparer),
    /// from areas the caller has already normalized.
    /// </summary>
    public class GroupComparer
    {
        public SummarizationMethod SummarizationMethod { get; set; } = SummarizationMethod.average;

        /// <summary>
        /// The base 2 log of an area over its denominator; areas below 1 count as 1. NaN if the
        /// denominator is not positive.
        /// </summary>
        public static double CalcLog2Abundance(double numerator, double denominator)
        {
            if (denominator <= 0)
            {
                return double.NaN;
            }
            return Math.Log(Math.Max(numerator, 1) / denominator, 2);
        }

        /// <returns>The comparison, or null if there is no data or the runs are not in two
        /// groups.</returns>
        public GroupComparisonResult CalculateFoldChange(IList<FeatureAbundance> dataRows)
        {
            if (dataRows.Count == 0)
            {
                return null;
            }
            switch (SummarizationMethod)
            {
                case SummarizationMethod.regression:
                    return CalculateFoldChangeUsingRegression(dataRows);
                case SummarizationMethod.median_polish:
                    return CalculateFoldChangeWithSummarization(SummarizeDataRowsWithMedianPolish(dataRows));
                default:
                    return CalculateFoldChangeWithSummarization(SummarizeDataRowsByAveraging(dataRows));
            }
        }

        private GroupComparisonResult CalculateFoldChangeUsingRegression(IList<FeatureAbundance> dataRows)
        {
            var finiteRows = dataRows.Where(row => !double.IsNaN(row.GetLog2Abundance()) && !double.IsInfinity(row.GetLog2Abundance())).ToArray();
            var features = UniqueIndexes(finiteRows.Select(row => row.Feature));
            var runs = UniqueIndexes(finiteRows.Select(row => row.Run));
            var subjectEntries = finiteRows.Select(row => Tuple.Create(row.BioReplicate, row.Control)).ToArray();
            var subjectIndexes = UniqueIndexes(subjectEntries);
            var subjectControls = subjectIndexes.OrderBy(kvp => kvp.Value).Select(kvp => kvp.Key.Item2).ToArray();
            var runQuantificationDataSet = new FoldChangeDataSet(
                finiteRows.Select(row => row.GetLog2Abundance()).ToArray(),
                finiteRows.Select(row => features[row.Feature]).ToArray(),
                finiteRows.Select(row => runs[row.Run]).ToArray(),
                subjectEntries.Select(entry => subjectIndexes[entry]).ToArray(),
                subjectControls);
            var runNumberToRun = runs.OrderBy(kvp => kvp.Value).Select(kvp => kvp.Key).ToArray();
            var quantifiedRuns = DesignMatrix.GetRunQuantificationDesignMatrix(runQuantificationDataSet).PerformLinearFit();
            var subjects = new List<int>();
            var runAbundances = new List<RunAbundance>();
            for (int run = 0; run < quantifiedRuns.Count; run++)
            {
                int iRow = runQuantificationDataSet.Runs.IndexOf(run);
                subjects.Add(runQuantificationDataSet.Subjects[iRow]);
                var firstRow = finiteRows[iRow];
                runAbundances.Add(new RunAbundance
                {
                    Run = runNumberToRun[run],
                    Control = firstRow.Control,
                    BioReplicate = firstRow.BioReplicate,
                    Log2Abundance = quantifiedRuns[run].EstimatedValue
                });
            }
            var quantifiedDataSet = new FoldChangeDataSet(
                quantifiedRuns.Select(result => result.EstimatedValue).ToArray(),
                Enumerable.Repeat(0, quantifiedRuns.Count).ToArray(),
                Enumerable.Range(0, quantifiedRuns.Count).ToArray(),
                subjects,
                runQuantificationDataSet.SubjectControls);
            if (quantifiedDataSet.SubjectControls.Distinct().Count() < 2)
            {
                return null;
            }
            var foldChangeResult = DesignMatrix.GetDesignMatrix(quantifiedDataSet, false).PerformLinearFit().First();
            return new GroupComparisonResult(foldChangeResult, quantifiedRuns.Count, runAbundances);
        }

        private GroupComparisonResult CalculateFoldChangeWithSummarization(IList<RunAbundance> replicateRows)
        {
            if (replicateRows.Count == 0)
            {
                return null;
            }
            var summarizedRows = replicateRows;
            if (replicateRows.Any(row => null != row.BioReplicate))
            {
                summarizedRows = replicateRows.ToLookup(row => Tuple.Create(row.BioReplicate, row.Control))
                    .Select(grouping => new RunAbundance
                    {
                        BioReplicate = grouping.Key.Item1,
                        Control = grouping.Key.Item2,
                        Run = -1,
                        Log2Abundance = grouping.Average(row => row.Log2Abundance),
                    }).ToList();
            }

            var quantifiedDataSet = new FoldChangeDataSet(
                summarizedRows.Select(row => row.Log2Abundance).ToArray(),
                Enumerable.Repeat(0, summarizedRows.Count).ToArray(),
                Enumerable.Range(0, summarizedRows.Count).ToArray(),
                Enumerable.Range(0, summarizedRows.Count).ToArray(),
                summarizedRows.Select(row => row.Control).ToArray());
            if (quantifiedDataSet.SubjectControls.Distinct().Count() < 2)
            {
                return null;
            }
            var foldChangeResult = DesignMatrix.GetDesignMatrix(quantifiedDataSet, false).PerformLinearFit().First();
            return new GroupComparisonResult(foldChangeResult, replicateRows.Count, replicateRows);
        }

        private static IList<RunAbundance> SummarizeDataRowsByAveraging(IList<FeatureAbundance> dataRows)
        {
            var allFeatures = dataRows.Select(row => row.Feature).ToHashSet();
            // A run that is missing one of the features would bias the sum
            return dataRows.ToLookup(row => row.Run)
                .Where(grouping => allFeatures.SetEquals(grouping.Select(row => row.Feature)))
                .Select(grouping => new RunAbundance
                {
                    Run = grouping.Key,
                    Control = grouping.First().Control,
                    BioReplicate = grouping.First().BioReplicate,
                    Log2Abundance = CalcLog2Abundance(grouping.Sum(row => row.Intensity), grouping.Sum(row => row.Denominator)),
                }).ToList();
        }

        private static IList<RunAbundance> SummarizeDataRowsWithMedianPolish(IList<FeatureAbundance> dataRows)
        {
            // As MSstats does, a feature needs at least two values greater than 1
            var dataRowsByFeature = dataRows.ToLookup(row => row.Feature)
                .Where(grouping => grouping.Count(row => row.Intensity > 1) > 1)
                .ToArray();
            int featureCount = dataRowsByFeature.Length;
            if (featureCount == 0)
            {
                return Array.Empty<RunAbundance>();
            }
            var rows = new List<double?[]>();
            var runRowIndexes = new Dictionary<int, int>();
            var runDetails = new Dictionary<int, FeatureAbundance>();
            for (int iFeature = 0; iFeature < featureCount; iFeature++)
            {
                foreach (var dataRow in dataRowsByFeature[iFeature])
                {
                    if (!runRowIndexes.TryGetValue(dataRow.Run, out int rowIndex))
                    {
                        rowIndex = rows.Count;
                        rows.Add(new double?[featureCount]);
                        runRowIndexes.Add(dataRow.Run, rowIndex);
                        runDetails.Add(dataRow.Run, dataRow);
                    }
                    rows[rowIndex][iFeature] = dataRow.GetLog2Abundance();
                }
            }
            var matrix = new double?[rows.Count, featureCount];
            for (int iRow = 0; iRow < rows.Count; iRow++)
            {
                for (int iCol = 0; iCol < featureCount; iCol++)
                {
                    matrix[iRow, iCol] = rows[iRow][iCol];
                }
            }
            var medianPolish = MedianPolish.GetMedianPolish(matrix);
            return runRowIndexes.OrderBy(kvp => kvp.Key).Select(kvp => new RunAbundance
            {
                Run = kvp.Key,
                Control = runDetails[kvp.Key].Control,
                BioReplicate = runDetails[kvp.Key].BioReplicate,
                Log2Abundance = medianPolish.OverallConstant + medianPolish.RowEffects[kvp.Value],
            }).ToList();
        }

        /// <summary>
        /// Numbers the distinct values in the order they first appear.
        /// </summary>
        private static Dictionary<T, int> UniqueIndexes<T>(IEnumerable<T> values)
        {
            var result = new Dictionary<T, int>();
            foreach (var value in values)
            {
                result.TryAdd(value, result.Count);
            }
            return result;
        }
    }
}

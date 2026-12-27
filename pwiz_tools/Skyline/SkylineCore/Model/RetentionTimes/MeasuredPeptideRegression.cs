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
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.RetentionTimes
{
    /// <summary>
    /// The regression of the measured retention times of peptides against the scores a calculator gives them.
    /// </summary>
    public class MeasuredPeptideRegression
    {
        private MeasuredPeptideRegression(RetentionScoreCalculatorSpec calculator, RetentionTimeRegression regression,
            RetentionTimeStatistics statistics, int peptideCount)
        {
            Calculator = calculator;
            Regression = regression;
            Statistics = statistics;
            PeptideCount = peptideCount;
        }

        public RetentionScoreCalculatorSpec Calculator { get; }

        /// <summary>
        /// The regression, or null when there is none between the times and the calculator's scores.
        /// </summary>
        public RetentionTimeRegression Regression { get; }

        /// <summary>
        /// How well the regression fits, or null when there is no regression.
        /// </summary>
        public RetentionTimeStatistics Statistics { get; }

        /// <summary>
        /// The number of peptides the calculator chooses for a regression.
        /// </summary>
        public int PeptideCount { get; }

        /// <summary>
        /// The regression with the calculator which fits the times best, or null when none of several calculators
        /// has one. Throws a <see cref="CalculatorException"/> for a calculator some of whose standards were not measured.
        /// </summary>
        public static MeasuredPeptideRegression Calculate(IList<RetentionScoreCalculatorSpec> calculators, IList<MeasuredRetentionTime> peptides)
        {
            var best = RetentionTimeRegression.CalcBestRegressionLongOperationRunner(XmlNamedElement.NAME_INTERNAL, calculators, peptides,
                null, false, RegressionMethodRT.linear, CancellationToken.None).Best;
            if (best.Regression == null && calculators.Count > 1)
            {
                return null;
            }

            var calculator = best.Regression == null ? calculators.First() : best.Regression.Calculator;
            int peptideCount = calculator.ChooseRegressionPeptides(peptides.Select(peptide => peptide.PeptideSequence), out _).Count();
            return new MeasuredPeptideRegression(calculator, best.Regression, best.Regression == null ? null : best.Statistics, peptideCount);
        }

        /// <summary>
        /// The regression with the calculator which fits the times best, passing over the calculators some of whose
        /// standards were not measured. Null when no calculator has a regression.
        /// </summary>
        public static MeasuredPeptideRegression CalculateBest(IEnumerable<RetentionScoreCalculatorSpec> calculators, IList<MeasuredRetentionTime> peptides)
        {
            var tryCalculators = calculators.ToList();
            while (tryCalculators.Count > 0)
            {
                try
                {
                    return Calculate(tryCalculators, peptides);
                }
                catch (IncompleteStandardException e)
                {
                    tryCalculators.Remove(e.Calculator);
                }
            }
            return null;
        }

        /// <summary>
        /// The peptides the calculator chooses for a regression.
        /// </summary>
        public static IList<MeasuredRetentionTime> ChoosePeptides(RetentionScoreCalculatorSpec calculator, IList<MeasuredRetentionTime> peptides)
        {
            var chosen = new HashSet<Target>(calculator.ChooseRegressionPeptides(peptides.Select(peptide => peptide.PeptideSequence), out _));
            return peptides.Where(peptide => chosen.Contains(peptide.PeptideSequence)).ToList();
        }

        /// <summary>
        /// The peptides a document has results for, each once, with the times they were measured at. A peptide with
        /// peaks in fewer than half of the replicates is left out.
        /// </summary>
        public static IEnumerable<MeasuredRetentionTime> GetDocumentPeptides(SrmDocument document)
        {
            if (!document.Settings.HasResults || !document.Settings.MeasuredResults.IsLoaded)
            {
                yield break;
            }

            var targets = new HashSet<Target>();
            foreach (var nodePep in document.Molecules)
            {
                var target = document.Settings.GetModifiedSequence(nodePep);
                if (!targets.Add(target) || nodePep.AveragePeakCountRatio < 0.5)
                {
                    continue;
                }

                double? retentionTime = nodePep.SchedulingTime;
                if (retentionTime.HasValue)
                {
                    yield return new MeasuredRetentionTime(target, retentionTime.Value);
                }
            }
        }
    }
}

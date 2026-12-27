/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.DocSettings
{
    /// <summary>
    /// The best value of an optimized parameter for each precursor of a document's optimization replicates, and the
    /// regression line through them against precursor m/z, from which a new regression of that parameter is made.
    /// </summary>
    public abstract class RegressionData<TReg>
        where TReg : OptimizableRegression
    {
        private readonly Dictionary<TransitionGroupDocNode, Dictionary<TReg, Dictionary<int, double>>> _dictGroupToOptTotals =
            new Dictionary<TransitionGroupDocNode, Dictionary<TReg, Dictionary<int, double>>>();

        protected RegressionData(RegressionLine regressionLineSetting)
        {
            RegressionLineSetting = regressionLineSetting;
        }

        public RegressionLine RegressionLineSetting { get; private set; }
        public RegressionLine RegressionLine
        {
            get
            {
                if (_dictGroupToOptTotals.Count < OptimizableRegression.MIN_RECALC_REGRESSION_VALUES)
                    return null;
                Statistics statCE = new Statistics(BestValues);
                Statistics statMz = new Statistics(PrecursorMzValues);
                return new RegressionLine(statCE.Slope(statMz), statCE.Intercept(statMz));
            }
        }

        public double[] PrecursorMzValues
        {
            get
            {
                return (from nodeGroup in _dictGroupToOptTotals.Keys
                        orderby nodeGroup.PrecursorMz.Value
                        select nodeGroup.PrecursorMz.Value).ToArray();  // CONSIDER(bspratt) - this ignores polarity, is that proper?
            }
        }

        public double[] BestValues
        {
            get
            {
                return (from dictOptTotalsPair in _dictGroupToOptTotals
                        orderby dictOptTotalsPair.Key.PrecursorMz
                        select GetBestValue(dictOptTotalsPair)).ToArray();
            }
        }

        protected abstract double GetValue(TReg regression, TransitionGroupDocNode nodeGroup, int step);

        /// <summary>
        /// Each <see cref="TransitionGroupDocNode"/> gets only one optimal value,
        /// which is taken by summing the areas for each different regression, for each step,
        /// and then choosing the step that produces the maximum area.
        /// </summary>
        private double GetBestValue(KeyValuePair<TransitionGroupDocNode, Dictionary<TReg, Dictionary<int, double>>> dictOptTotalsPair)
        {
            double maxArea = 0;
            double bestValue = 0;

            foreach (var optTotalsPair in dictOptTotalsPair.Value)
            {
                foreach (var optTotalPair in optTotalsPair.Value)
                {
                    if (maxArea < optTotalPair.Value)
                    {
                        maxArea = optTotalPair.Value;
                        bestValue = GetValue(optTotalsPair.Key, dictOptTotalsPair.Key, optTotalPair.Key);
                    }
                }
            }
            return bestValue;
        }

        public void Add(TReg regression, TransitionGroupDocNode nodeGroup, int iResult)
        {
            var result = nodeGroup.Results[iResult];
            if (result.IsEmpty)
                return;

            Dictionary<TReg, Dictionary<int, double>> dictOptTotals;
            if (!_dictGroupToOptTotals.TryGetValue(nodeGroup, out dictOptTotals))
            {
                _dictGroupToOptTotals.Add(nodeGroup,
                    dictOptTotals = new Dictionary<TReg, Dictionary<int, double>>());
            }
            Dictionary<int, double> optTotals;
            if (!dictOptTotals.TryGetValue(regression, out optTotals))
            {
                dictOptTotals.Add(regression, optTotals = new Dictionary<int, double>());
            }

            foreach (var chromInfo in result)
            {
                if (chromInfo.PeakCountRatio != 1.0 || !chromInfo.Area.HasValue)
                    continue;

                int step = chromInfo.OptimizationStep;
                if (optTotals.ContainsKey(chromInfo.OptimizationStep))
                    optTotals[step] += chromInfo.Area.Value;
                else
                    optTotals.Add(step, chromInfo.Area.Value);
            }
        }
    }

    /// <summary>
    /// The best collision energy of each precursor of one charge in a document's collision energy optimization
    /// replicates, as the collision energy editor's Use Current Data and Show Graph use them.
    /// </summary>
    public sealed class CERegressionData : RegressionData<CollisionEnergyRegression>
    {
        public CERegressionData(RegressionLine regressionLineSetting)
            : base(regressionLineSetting)
        {
        }

        protected override double GetValue(CollisionEnergyRegression regression,
            TransitionGroupDocNode nodeGroup, int step)
        {
            return regression.GetCollisionEnergy(nodeGroup.TransitionGroup.PrecursorAdduct,
                                                  nodeGroup.PrecursorMz, step);
        }

        /// <summary>
        /// The data of each precursor charge from the replicates of <paramref name="document"/> that optimized
        /// collision energy, with the line <paramref name="regressionCurrent"/> gives each charge to compare.
        /// The document's results must be loaded.
        /// </summary>
        public static AdductMap<CERegressionData> FromDocument(SrmDocument document, CollisionEnergyRegression regressionCurrent)
        {
            var arrayData = new AdductMap<CERegressionData>();
            var chromatograms = document.Settings.MeasuredResults.Chromatograms;
            for (int i = 0; i < chromatograms.Count; i++)
            {
                var chromSet = chromatograms[i];
                var regression = chromSet.OptimizationFunction as CollisionEnergyRegression;
                if (regression == null)
                    continue;

                foreach (var nodeGroup in document.MoleculeTransitionGroups)
                {
                    var charge = nodeGroup.TransitionGroup.PrecursorAdduct;
                    if (arrayData[charge] == null)
                    {
                        var chargeRegression = (regressionCurrent != null ?
                            regressionCurrent.GetRegressionLine(charge) : null);
                        arrayData[charge] = new CERegressionData(chargeRegression != null ?
                            chargeRegression.RegressionLine : null);
                    }
                    arrayData[charge].Add(regression, nodeGroup, i);
                }
            }
            return arrayData;
        }
    }

    /// <summary>
    /// The best declustering potential of each precursor in a document's declustering potential optimization replicates.
    /// </summary>
    public sealed class DPRegressionData : RegressionData<DeclusteringPotentialRegression>
    {
        private DPRegressionData(RegressionLine regressionLineSetting)
            : base(regressionLineSetting)
        {
        }

        protected override double GetValue(DeclusteringPotentialRegression regression,
            TransitionGroupDocNode nodeGroup, int step)
        {
            return regression.GetDeclustringPotential(nodeGroup.PrecursorMz, step);
        }

        /// <summary>
        /// The data from the replicates of <paramref name="document"/> that optimized declustering potential, with the line
        /// of <paramref name="regressionCurrent"/> to compare. The document's results must be loaded.
        /// </summary>
        public static DPRegressionData FromDocument(SrmDocument document, DeclusteringPotentialRegression regressionCurrent)
        {
            var regressionData = new DPRegressionData(regressionCurrent?.RegressionLine);
            var chromatograms = document.Settings.MeasuredResults.Chromatograms;
            for (int i = 0; i < chromatograms.Count; i++)
            {
                if (!(chromatograms[i].OptimizationFunction is DeclusteringPotentialRegression regression))
                    continue;

                foreach (var nodeGroup in document.MoleculeTransitionGroups)
                    regressionData.Add(regression, nodeGroup, i);
            }
            return regressionData;
        }
    }
}

/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using pwiz.Osprey.Core;
using pwiz.Osprey.ML;

namespace pwiz.Osprey.FDR.ModelDiagnostics
{
    public sealed partial class ModelDiagnosticsData
    {
        /// <summary>
        /// Each run's own first-pass model as the Model tab shows it, in run order, or null when
        /// the analysis has no per-run view (a model file without a <see cref="RunModelSummary"/>).
        /// The tab's run selector lists these, and its summary is taken over them.
        /// </summary>
        public List<RunModelRow> ModelRuns { get; set; }

        /// <summary>
        /// Json.NET's conditional-serialization hook: omits <see cref="ModelRuns"/> when there
        /// are none, so a report without them reads as it did before the property existed.
        /// </summary>
        public bool ShouldSerializeModelRuns()
        {
            return ModelRuns != null;
        }

        /// <summary>
        /// One run's model. The arrays hold a value for each feature the model scores, in the
        /// model's feature order, which is <see cref="FeatureRow.Index"/> of the tab's pooled rows.
        /// </summary>
        public sealed class RunModelRow
        {
            public string Name { get; set; }
            public bool IsTreeEnsemble { get; set; }
            /// <summary>The run precursor q the two passing counts were taken at.</summary>
            public double PassingFdr { get; set; }
            /// <summary>Targets the model's out-of-fold scores pass at <see cref="PassingFdr"/>.</summary>
            public int ModelPassing { get; set; }
            /// <summary>The label of the single feature that scored the run in place of its model
            /// (the safeguard), or null when the model scored it.</summary>
            public string FallbackFeature { get; set; }
            /// <summary>
            /// How much of the model each feature is, as a fraction. Trees: the share of the fold
            /// ensembles' splits made on the feature. Linear: the feature's share of the
            /// composite target-decoy separation, negative when it works against it.
            /// </summary>
            public double[] Importance { get; set; }
            /// <summary>The fold-averaged standardized weights of a linear model; null for trees.</summary>
            public double[] Coefficient { get; set; }
            /// <summary>Each feature's standardized target-decoy mean gap over the run's rows.</summary>
            public double[] DeltaMu { get; set; }
            /// <summary>Targets each feature passes at <see cref="PassingFdr"/> as the only score,
            /// or <see cref="NOT_COUNTED"/> for a feature that has no such count.</summary>
            public int[] PassingAlone { get; set; }
            /// <summary>Each feature's target histogram over the run's rows, on the report's
            /// shared bin edges, or null when the analysis has more than
            /// <see cref="MAX_RUNS_WITH_HISTOGRAMS"/> runs.</summary>
            public int[][] TargetHist { get; set; }
            /// <summary>Each feature's decoy histogram; null with <see cref="TargetHist"/>.</summary>
            public int[][] DecoyHist { get; set; }

            public bool ShouldSerializeTargetHist()
            {
                return TargetHist != null;
            }

            public bool ShouldSerializeDecoyHist()
            {
                return DecoyHist != null;
            }
        }

        /// <summary>
        /// The most runs whose own per-feature histograms the report carries. A run's are about
        /// 34 KB of JSON at 71 features, so a cohort of hundreds would be a page of tens of
        /// megabytes; past this the page shows the pooled distribution for every run.
        /// </summary>
        public const int MAX_RUNS_WITH_HISTOGRAMS = 100;

        /// <summary>A <see cref="RunModelRow.PassingAlone"/> value for a feature that was not
        /// counted: the protein-best column, which is not a feature of the run's rows.</summary>
        public const int NOT_COUNTED = -1;

        public sealed partial class ModelView
        {
            /// <summary>Each run's model, for <see cref="ModelDiagnosticsData.ModelRuns"/>.</summary>
            public List<RunModelRow> ModelRuns { get; set; }

            /// <summary>
            /// The Model tab of an analysis whose runs each trained their own model: the pooled
            /// feature rows and distributions over every run's <see cref="RunModelSummary"/>, and
            /// one <see cref="RunModelRow"/> per run. Null when there is no run, a run's model or
            /// summary is missing, or the runs' models do not share a feature layout and a
            /// classifier: a tab over some of the runs would describe another population with
            /// nothing on the page to say so.
            /// </summary>
            /// <param name="runs">Each run's name and model, in run order. Enumerated once, and no
            /// model is held past its own turn: a tree model is megabytes and a cohort has hundreds.</param>
            /// <param name="featureInfos">The FDR features' metadata, in vector order. A model
            /// feature beyond these (the protein-best column) is labeled by the model's own name.</param>
            public static ModelView FromRunModels(IEnumerable<KeyValuePair<string, RunFirstPassModel>> runs,
                OspreyFeatureInfo[] featureInfos)
            {
                if (runs == null)
                    return null;
                int nFeatures = 0;
                bool trees = false;
                OspreyFeatureInfo[] infos = null;
                FeatureContributions.Accumulator pooled = null;
                var allFoldWeights = new List<double[]>();
                var rows = new List<RunModelRow>();
                foreach (var run in runs)
                {
                    var runModel = run.Value;
                    var summary = runModel?.Summary;
                    var model = runModel?.Model;
                    if (summary == null || model == null)
                        return null;
                    if (pooled == null)
                    {
                        nFeatures = summary.FeatureSums.FeatureCount;
                        trees = model.IsGradientBoostedTrees;
                        infos = ModelFeatureInfos(featureInfos, model.FeatureNames, nFeatures);
                        pooled = new FeatureContributions.Accumulator(nFeatures, true);
                    }
                    if (summary.FeatureSums.FeatureCount != nFeatures || model.IsGradientBoostedTrees != trees ||
                        (!trees && !HasFoldWeights(model, nFeatures)))
                    {
                        return null;
                    }
                    var own = new FeatureContributions.Accumulator(nFeatures, true);
                    own.Add(summary.FeatureSums);
                    var contributions = trees
                        ? own.BuildForTreeEnsemble(infos)
                        : own.Build(model.FoldWeights, infos);
                    rows.Add(BuildRunModelRow(run.Key, runModel, contributions, infos));
                    pooled.Add(summary.FeatureSums);
                    if (!trees)
                        allFoldWeights.AddRange(model.FoldWeights);
                }
                if (pooled == null)
                    return null;
                // The pooled rows: every run's rows, each standardized by its own run's model. For
                // linear models the coefficient is the mean over every run's folds.
                var view = From(trees ? pooled.BuildForTreeEnsemble(infos) : pooled.Build(allFoldWeights, infos));
                if (rows.Count > MAX_RUNS_WITH_HISTOGRAMS)
                {
                    foreach (var row in rows)
                        row.TargetHist = row.DecoyHist = null;
                }
                view.ModelRuns = rows;
                return view;
            }

            private static bool HasFoldWeights(PercolatorResults model, int nFeatures)
            {
                if (model.FoldWeights == null || model.FoldWeights.Count == 0)
                    return false;
                foreach (var weights in model.FoldWeights)
                {
                    if (weights == null || weights.Length != nFeatures)
                        return false;
                }
                return true;
            }

            private static RunModelRow BuildRunModelRow(string name, RunFirstPassModel runModel,
                FeatureContributions contributions, OspreyFeatureInfo[] infos)
            {
                var summary = runModel.Summary;
                int nFeatures = contributions.Features.Count;
                bool trees = contributions.IsTreeEnsemble;
                var row = new RunModelRow
                {
                    Name = name,
                    IsTreeEnsemble = trees,
                    PassingFdr = summary.PassingFdr,
                    ModelPassing = summary.ModelPassing,
                    FallbackFeature = runModel.UsesFallbackFeature && runModel.FallbackFeature < infos.Length
                        ? infos[runModel.FallbackFeature].ReportLabel ?? infos[runModel.FallbackFeature].Name
                        : null,
                    Importance = trees ? SplitShares(runModel.Model.FoldGbtModels, nFeatures) : new double[nFeatures],
                    Coefficient = trees ? null : new double[nFeatures],
                    DeltaMu = new double[nFeatures],
                    PassingAlone = new int[nFeatures],
                    TargetHist = summary.FeatureSums.TargetHistograms,
                    DecoyHist = summary.FeatureSums.DecoyHistograms
                };
                for (int j = 0; j < nFeatures; j++)
                {
                    var feature = contributions.Features[j];
                    row.DeltaMu[j] = feature.TargetDecoyMeanGap;
                    row.PassingAlone[j] = j < summary.FeaturePassing.Length ? summary.FeaturePassing[j] : NOT_COUNTED;
                    if (!trees)
                    {
                        row.Coefficient[j] = feature.Coefficient;
                        row.Importance[j] = feature.Percent / 100.0;
                    }
                }
                return row;
            }

            /// <summary>
            /// For each feature, the fraction of the fold ensembles' splits that test it: how
            /// often the trees chose the feature, the one measure of a feature's weight a saved
            /// ensemble carries (it stores no split gains). Zeros when the ensembles never split.
            /// </summary>
            internal static double[] SplitShares(IReadOnlyList<GradientBoostedTrees> foldModels, int nFeatures)
            {
                var shares = new double[nFeatures];
                long splits = 0;
                foreach (var fold in foldModels)
                {
                    // A leaf's feature is negative.
                    foreach (int feature in fold.ToModelData().Feature)
                    {
                        if (feature < 0 || feature >= nFeatures)
                            continue;
                        shares[feature]++;
                        splits++;
                    }
                }
                if (splits > 0)
                {
                    for (int j = 0; j < nFeatures; j++)
                        shares[j] /= splits;
                }
                return shares;
            }

            /// <summary>
            /// <paramref name="featureInfos"/> extended to <paramref name="nFeatures"/> with the
            /// model's own names, so a column the model appended (protein-best) has a label.
            /// </summary>
            private static OspreyFeatureInfo[] ModelFeatureInfos(OspreyFeatureInfo[] featureInfos,
                string[] modelFeatureNames, int nFeatures)
            {
                var infos = new OspreyFeatureInfo[nFeatures];
                for (int j = 0; j < nFeatures; j++)
                {
                    if (featureInfos != null && j < featureInfos.Length)
                        infos[j] = featureInfos[j];
                    else if (modelFeatureNames != null && j < modelFeatureNames.Length)
                        infos[j] = new OspreyFeatureInfo(modelFeatureNames[j], null, false);
                    else
                        infos[j] = new OspreyFeatureInfo(string.Format(@"feature_{0}", j), null, false);
                }
                return infos;
            }
        }
    }
}

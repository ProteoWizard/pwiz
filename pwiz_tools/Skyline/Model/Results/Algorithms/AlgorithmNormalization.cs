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
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using pwiz.Algorithms;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.GroupComparison;

namespace pwiz.Skyline.Model.Results.Algorithms
{
    /// <summary>
    /// The result of running a normalization algorithm on the abundances of a whole document:
    /// how much the abundance of each peptide changed in each result file. The normalized value
    /// of anything measured for a peptide in a file is its value multiplied by the same factor.
    /// </summary>
    public class AlgorithmNormalization
    {
        private readonly Dictionary<Tuple<int, int, int>, double> _log2Adjustments;

        private AlgorithmNormalization(AlgorithmReference reference, AbundanceMatrix matrix, NormalizationResult result,
            Dictionary<Tuple<int, int, int>, double> log2Adjustments, IList<string> warnings, string errorMessage)
        {
            Reference = reference;
            Matrix = matrix;
            Result = result;
            _log2Adjustments = log2Adjustments;
            Warnings = warnings;
            ErrorMessage = errorMessage;
        }

        public AlgorithmReference Reference { get; }

        /// <summary>
        /// The abundances which the algorithm was given, or null if it could not be run.
        /// </summary>
        public AbundanceMatrix Matrix { get; }

        /// <summary>
        /// What the algorithm returned, or null if it could not be run.
        /// </summary>
        public NormalizationResult Result { get; }

        /// <summary>
        /// The things the algorithm reported which did not stop it.
        /// </summary>
        public IList<string> Warnings { get; }

        /// <summary>
        /// Why there are no normalized values, or null if the algorithm ran.
        /// </summary>
        public string ErrorMessage { get; }

        /// <summary>
        /// Returns the number which the log2 of an abundance of a peptide in a result file goes
        /// up by, or null if the algorithm gave no normalized value for the peptide in that file.
        /// </summary>
        public double? GetLog2Adjustment(PeptideDocNode peptideDocNode, int replicateIndex, ChromFileInfoId fileId)
        {
            if (peptideDocNode == null || fileId == null)
                return null;
            if (_log2Adjustments.TryGetValue(Tuple.Create(peptideDocNode.Id.GlobalIndex, replicateIndex, fileId.GlobalIndex),
                    out double adjustment))
            {
                return adjustment;
            }
            return null;
        }

        /// <summary>
        /// Runs the normalization algorithm which a reference names on the abundances in a
        /// document. When the algorithm is not available, or works on a kind of abundance which is
        /// not supported, the result has no normalized values and an <see cref="ErrorMessage"/>.
        /// </summary>
        public static AlgorithmNormalization Calculate(SrmDocument document, AlgorithmReference reference,
            bool treatMissingValuesAsZero, double? qValueCutoff, CancellationToken cancellationToken)
        {
            var log2Adjustments = new Dictionary<Tuple<int, int, int>, double>();
            var warnings = new List<string>();
            INormalizationAlgorithm algorithm;
            try
            {
                algorithm = AlgorithmRegistry.GetAlgorithm<INormalizationAlgorithm>(reference);
            }
            catch (InvalidDataException exception)
            {
                return new AlgorithmNormalization(reference, null, null, log2Adjustments, warnings, exception.Message);
            }
            if (algorithm.Level != AbundanceLevel.peptide && algorithm.Level != AbundanceLevel.protein)
            {
                return new AlgorithmNormalization(reference, null, null, log2Adjustments, warnings, string.Format(
                    ResultsResources.AlgorithmNormalization_Calculate_The_normalization_algorithm___0___works_on_transition_abundances__which_is_not_supported_,
                    reference.Algorithm));
            }

            var parameters = AlgorithmRegistry.GetParameterValues(algorithm, reference);
            var samples = new List<SampleInfo>();
            var sampleKeys = new List<Tuple<int, int>>();
            var sampleIndexes = new Dictionary<Tuple<int, int>, int>();
            string batchAnnotation = (algorithm.Parameters ?? Array.Empty<AlgorithmParameter>())
                .Where(parameter => parameter.Type == AlgorithmParameterType.sample_annotation)
                .Select(parameter => parameters.TryGetValue(parameter.Name, out string value) ? value : null)
                .FirstOrDefault(value => !string.IsNullOrEmpty(value));
            var chromatogramSets = document.Settings.MeasuredResults?.Chromatograms;
            for (int replicateIndex = 0; replicateIndex < (chromatogramSets?.Count ?? 0); replicateIndex++)
            {
                var chromatogramSet = chromatogramSets[replicateIndex];
                var annotations = chromatogramSet.Annotations.ListAnnotations()
                    .ToDictionary(annotation => annotation.Key, annotation => annotation.Value);
                string batchId = chromatogramSet.BatchName;
                if (batchAnnotation != null)
                    annotations.TryGetValue(batchAnnotation, out batchId);
                foreach (var fileInfo in chromatogramSet.MSDataFileInfos)
                {
                    var sampleKey = Tuple.Create(replicateIndex, fileInfo.FileId.GlobalIndex);
                    string sampleName = chromatogramSet.FileCount == 1
                        ? chromatogramSet.Name
                        : chromatogramSet.Name + '/' + fileInfo.FilePath.GetFileName();
                    sampleIndexes.Add(sampleKey, samples.Count);
                    sampleKeys.Add(sampleKey);
                    samples.Add(new SampleInfo(replicateIndex + @"/" + fileInfo.FileId.GlobalIndex, sampleName,
                        chromatogramSet.SampleType?.Name, string.IsNullOrEmpty(batchId) ? null : batchId, annotations));
                }
            }

            // One row for each peptide, or for each protein, with the peptides whose values the row changes
            var features = new List<FeatureInfo>();
            var featureAreas = new List<double[]>();
            var featurePeptides = new List<IList<PeptideDocNode>>();
            var settings = document.Settings;
            var internalStandardTypes = settings.PeptideSettings.Modifications.InternalStandardTypes.ToHashSet();
            foreach (var peptideGroupDocNode in document.MoleculeGroups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string proteinId = peptideGroupDocNode.Id.GlobalIndex.ToString();
                var proteinAreas = new double[samples.Count];
                var proteinPeptides = new List<PeptideDocNode>();
                foreach (var peptideDocNode in peptideGroupDocNode.Molecules)
                {
                    if (peptideDocNode.IsDecoy)
                        continue;
                    var areas = new double[samples.Count];
                    double retentionTimeTotal = 0;
                    int retentionTimeCount = 0;
                    // The abundance of a peptide is that of its forms which are not internal
                    // standards, unless it has no others
                    var transitionGroups = peptideDocNode.TransitionGroups
                        .Where(transitionGroup => !internalStandardTypes.Contains(transitionGroup.LabelType)).ToList();
                    if (transitionGroups.Count == 0)
                        transitionGroups = peptideDocNode.TransitionGroups.ToList();
                    foreach (var transitionGroup in transitionGroups)
                    {
                        foreach (var transition in transitionGroup.Transitions)
                        {
                            if (transition.Results == null || !transition.IsQuantitative(settings))
                                continue;
                            for (int replicateIndex = 0; replicateIndex < transition.Results.Count; replicateIndex++)
                            {
                                foreach (var chromInfo in transition.Results[replicateIndex])
                                {
                                    if (chromInfo.OptimizationStep != 0 || !sampleIndexes.TryGetValue(
                                            Tuple.Create(replicateIndex, chromInfo.FileId.GlobalIndex), out int sampleIndex))
                                    {
                                        continue;
                                    }
                                    double? area = PeptideQuantifier.GetArea(treatMissingValuesAsZero, qValueCutoff, false,
                                        transitionGroup, transition, replicateIndex, chromInfo);
                                    if (area.HasValue)
                                        areas[sampleIndex] += area.Value;
                                }
                            }
                        }
                        if (transitionGroup.Results == null)
                            continue;
                        foreach (var chromInfo in transitionGroup.Results.SelectMany(chromInfos => chromInfos))
                        {
                            if (chromInfo.OptimizationStep == 0 && chromInfo.RetentionTime.HasValue)
                            {
                                retentionTimeTotal += chromInfo.RetentionTime.Value;
                                retentionTimeCount++;
                            }
                        }
                    }
                    proteinPeptides.Add(peptideDocNode);
                    for (int i = 0; i < areas.Length; i++)
                    {
                        proteinAreas[i] += areas[i];
                    }
                    if (algorithm.Level == AbundanceLevel.peptide)
                    {
                        string peptideId = peptideDocNode.Id.GlobalIndex.ToString();
                        features.Add(new FeatureInfo(peptideId, peptideDocNode.ModifiedSequenceDisplay, proteinId, peptideId,
                            null, retentionTimeCount == 0 ? (double?)null : retentionTimeTotal / retentionTimeCount,
                            Equals(peptideDocNode.GlobalStandardType, StandardType.GLOBAL_STANDARD)));
                        featureAreas.Add(areas);
                        featurePeptides.Add(new[] { peptideDocNode });
                    }
                }
                if (algorithm.Level == AbundanceLevel.protein && proteinPeptides.Count > 0)
                {
                    features.Add(new FeatureInfo(proteinId, peptideGroupDocNode.Name));
                    featureAreas.Add(proteinAreas);
                    featurePeptides.Add(proteinPeptides);
                }
            }

            var log2Values = new double[features.Count, samples.Count];
            for (int featureIndex = 0; featureIndex < features.Count; featureIndex++)
            {
                for (int sampleIndex = 0; sampleIndex < samples.Count; sampleIndex++)
                {
                    double area = featureAreas[featureIndex][sampleIndex];
                    // Nothing measured is a missing value, which has no logarithm
                    log2Values[featureIndex, sampleIndex] = area > 0 ? Math.Log(area, 2) : double.NaN;
                }
            }
            var matrix = new AbundanceMatrix(algorithm.Level, features, samples, log2Values);
            var result = algorithm.Normalize(matrix, parameters, new Context(cancellationToken, warnings));
            var normalized = result?.NormalizedLog2Values;
            if (normalized == null || normalized.GetLength(0) != features.Count || normalized.GetLength(1) != samples.Count)
            {
                return new AlgorithmNormalization(reference, matrix, null, log2Adjustments, warnings, string.Format(
                    ResultsResources.AlgorithmNormalization_Calculate_The_normalization_algorithm___0___returned__1__by__2__values_for__3__by__4__abundances_,
                    reference.Algorithm, normalized?.GetLength(0) ?? 0, normalized?.GetLength(1) ?? 0, features.Count,
                    samples.Count));
            }
            for (int featureIndex = 0; featureIndex < features.Count; featureIndex++)
            {
                for (int sampleIndex = 0; sampleIndex < samples.Count; sampleIndex++)
                {
                    double adjustment = normalized[featureIndex, sampleIndex] - log2Values[featureIndex, sampleIndex];
                    if (double.IsNaN(adjustment) || double.IsInfinity(adjustment))
                        continue;
                    foreach (var peptideDocNode in featurePeptides[featureIndex])
                    {
                        log2Adjustments[Tuple.Create(peptideDocNode.Id.GlobalIndex, sampleKeys[sampleIndex].Item1,
                            sampleKeys[sampleIndex].Item2)] = adjustment;
                    }
                }
            }
            return new AlgorithmNormalization(reference, matrix, result, log2Adjustments, warnings, null);
        }

        private class Context : IAlgorithmContext
        {
            private readonly IList<string> _warnings;

            public Context(CancellationToken cancellationToken, IList<string> warnings)
            {
                CancellationToken = cancellationToken;
                _warnings = warnings;
            }

            public CancellationToken CancellationToken { get; }

            public void ReportProgress(int percentComplete, string message)
            {
            }

            public void Warn(string message)
            {
                lock (_warnings)
                {
                    _warnings.Add(message);
                }
            }
        }
    }
}

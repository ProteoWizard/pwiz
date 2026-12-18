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
using System.IO;
using System.Linq;
using pwiz.Algorithms;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model.Results.Algorithms
{
    /// <summary>
    /// Finds the candidate peaks of one peptide in one run with the peak detection algorithm that
    /// the document settings name, in place of Skyline's own peak finding.
    /// </summary>
    public class AlgorithmPeakDetection
    {
        private readonly IPeakDetectionAlgorithm _algorithm;
        private readonly IPeakDetector _detector;
        private readonly SrmSettings _settings;

        public AlgorithmPeakDetection(IPeakDetectionAlgorithm algorithm, IPeakDetector detector, SrmSettings settings)
        {
            _algorithm = algorithm;
            _detector = detector;
            _settings = settings;
        }

        /// <summary>
        /// Returns the peak detection to use, or null when the document uses Skyline's own peak
        /// finding.
        /// </summary>
        public static AlgorithmPeakDetection Create(SrmSettings settings)
        {
            var reference = settings.TransitionSettings.Integration.PeakDetector;
            if (reference == null)
                return null;
            var detector = AlgorithmRegistry.GetPeakDetector(reference, out var algorithm);
            return new AlgorithmPeakDetection(algorithm, detector, settings);
        }

        /// <summary>
        /// Finds candidate peaks for a peptide.
        /// </summary>
        /// <param name="nodePep">The peptide, or null if it is not known</param>
        /// <param name="dataSets">The chromatograms of each precursor of the peptide</param>
        /// <param name="context">What is known about where the peak should be</param>
        /// <param name="maxCandidates">The most candidates that are of use</param>
        /// <returns>The candidates. Each one has an element for each of the data sets, in the same
        /// order, which is null where the candidate has no peak for that precursor.</returns>
        internal IList<PeakCandidate> DetectPeaks(PeptideDocNode nodePep, IList<ChromDataSet> dataSets,
            PeakContext context, int maxCandidates)
        {
            string peptideId = nodePep?.ModifiedSequenceDisplay ?? string.Empty;
            var precursors = dataSets.Select(MakePrecursorChromatograms).ToList();
            var peptide = new PeptideChromatograms(peptideId, peptideId, precursors, context);
            var candidates = _detector.DetectPeaks(peptide, maxCandidates) ?? new PeakCandidate[0];
            var badCandidate = candidates.FirstOrDefault(candidate =>
                candidate?.PrecursorPeaks == null || candidate.PrecursorPeaks.Count != dataSets.Count);
            if (candidates.Contains(null) || badCandidate != null)
            {
                throw new InvalidDataException(string.Format(
                    ResultsResources.AlgorithmPeakDetection_DetectPeaks_The_peak_detection_algorithm___0___returned_a_peak_for__1__precursors_of_a_peptide_with__2__precursors_,
                    _algorithm.Name, badCandidate?.PrecursorPeaks?.Count ?? 0, dataSets.Count));
            }
            return candidates.Take(maxCandidates).ToList();
        }

        /// <summary>
        /// Returns the chromatograms in which peaks are to be found for a precursor. If any of the
        /// chromatograms belongs to a transition in the document, then only those that do are
        /// used, as in Skyline's own peak finding.
        /// </summary>
        internal static IList<ChromData> GetDetectionChromatograms(ChromDataSet dataSet)
        {
            var chromDatas = dataSet.Chromatograms.Where(chromData => chromData.OptimizationStep == 0).ToList();
            if (chromDatas.Any(chromData => chromData.DocNode != null))
            {
                chromDatas = chromDatas.Where(chromData => chromData.DocNode != null).ToList();
            }
            return chromDatas;
        }

        private PrecursorChromatograms MakePrecursorChromatograms(ChromDataSet dataSet)
        {
            bool asAcquired = _algorithm.Sampling == ChromatogramSampling.as_acquired;
            var chromatograms = GetDetectionChromatograms(dataSet).Select(chromData => AlgorithmAdapters.ToChromatogram(
                asAcquired ? chromData.RawTimeIntensities ?? chromData.TimeIntensities : chromData.TimeIntensities,
                chromData.Key.Source, chromData.Key.Product, chromData.DocNode?.FragmentIonName, null,
                chromData.DocNode?.IsQuantitative(_settings) ?? true)).ToList();
            var nodeGroup = dataSet.NodeGroup;
            if (nodeGroup == null)
            {
                return new PrecursorChromatograms(string.Empty, dataSet.PrecursorMz, 0, string.Empty,
                    dataSet.IsStandard, chromatograms);
            }
            return new PrecursorChromatograms(nodeGroup.TransitionGroup.ToString(), nodeGroup.PrecursorMz,
                nodeGroup.PrecursorCharge, nodeGroup.LabelType.Name, dataSet.IsStandard, chromatograms);
        }
    }
}

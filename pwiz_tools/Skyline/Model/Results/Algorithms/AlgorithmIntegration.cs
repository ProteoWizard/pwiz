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
    /// Measures the peaks of one precursor with the peak integration algorithm that the document
    /// settings name, in place of Skyline's own integration.
    /// </summary>
    public class AlgorithmIntegration
    {
        private readonly IPeakIntegrationAlgorithm _algorithm;
        private readonly IPeakIntegrator _integrator;
        private readonly string _peptideId;
        private readonly string _precursorId;
        private readonly double _precursorMz;
        private readonly int _precursorCharge;
        private readonly string _labelType;
        private readonly bool _isStandard;
        private readonly AcquisitionType _acquisitionType;

        public AlgorithmIntegration(IPeakIntegrationAlgorithm algorithm, IPeakIntegrator integrator,
            SrmSettings settings, PeptideDocNode nodePep, TransitionGroupDocNode nodeGroup)
        {
            _algorithm = algorithm;
            _integrator = integrator;
            _peptideId = nodePep?.ModifiedSequenceDisplay ?? string.Empty;
            _acquisitionType = AlgorithmAdapters.ToAcquisitionType(settings.TransitionSettings.FullScan.AcquisitionMethod);
            if (nodeGroup == null)
            {
                _precursorId = _labelType = string.Empty;
            }
            else
            {
                _precursorId = nodeGroup.TransitionGroup.ToString();
                _precursorMz = nodeGroup.PrecursorMz;
                _precursorCharge = nodeGroup.PrecursorCharge;
                _labelType = nodeGroup.LabelType.Name;
                _isStandard = settings.PeptideSettings.Modifications.InternalStandardTypes.Contains(nodeGroup.LabelType);
            }
        }

        /// <summary>
        /// Returns the integration to use for a precursor, or null when the document uses Skyline's
        /// own integration.
        /// </summary>
        public static AlgorithmIntegration Create(SrmSettings settings, PeptideDocNode nodePep,
            TransitionGroupDocNode nodeGroup)
        {
            var reference = settings.TransitionSettings.Integration.PeakIntegrator;
            if (reference == null)
                return null;
            var integrator = AlgorithmRegistry.GetPeakIntegrator(reference, out var algorithm);
            return new AlgorithmIntegration(algorithm, integrator, settings, nodePep, nodeGroup);
        }

        /// <summary>
        /// Returns the points which the algorithm is given for a transition: either the points
        /// that were acquired, or the points interpolated onto the time grid shared by the
        /// transitions of the peptide.
        /// </summary>
        public TimeIntensities GetTimeIntensities(PeakIntegrator peakIntegrator)
        {
            if (_algorithm.Sampling == ChromatogramSampling.as_acquired)
                return peakIntegrator.RawTimeIntensities ?? peakIntegrator.InterpolatedTimeIntensities;
            return peakIntegrator.InterpolatedTimeIntensities;
        }

        /// <summary>
        /// Measures the peak between two times in each of the transitions.
        /// </summary>
        /// <returns>A measurement for each transition, in the same order.</returns>
        public IReadOnlyList<PeakMeasurement> Integrate(IReadOnlyList<PeakIntegrator> peakIntegrators,
            float startTime, float endTime)
        {
            var chromatograms = peakIntegrators.Select(peakIntegrator => AlgorithmAdapters.ToChromatogram(
                GetTimeIntensities(peakIntegrator), peakIntegrator.ChromSource, peakIntegrator.ProductMz)).ToList();
            var precursor = new PrecursorChromatograms(_precursorId, _precursorMz, _precursorCharge, _labelType,
                _isStandard, chromatograms);
            var peptide = new PeptideChromatograms(_peptideId, _peptideId, new[] { precursor },
                new PeakContext(_acquisitionType));
            var precursorPeak = new PrecursorPeak(new TimeRange(startTime, endTime), (startTime + endTime) / 2.0);
            var measurements = _integrator.Integrate(new PeakIntegrationInput(peptide, 0, precursorPeak));
            if (measurements == null || measurements.Count != peakIntegrators.Count)
            {
                throw new InvalidDataException(string.Format(
                    ResultsResources.AlgorithmIntegration_Integrate_The_peak_integration_algorithm___0___returned__1__results_for__2__transitions_,
                    _algorithm.Name, measurements?.Count ?? 0, peakIntegrators.Count));
            }
            return measurements;
        }
    }
}

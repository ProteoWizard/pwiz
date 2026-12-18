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
        private readonly IBackgroundAlgorithm _backgroundAlgorithm;
        private readonly IBackgroundEstimator _backgroundEstimator;
        private readonly string _peptideId;
        private readonly string _precursorId;
        private readonly double _precursorMz;
        private readonly int _precursorCharge;
        private readonly string _labelType;
        private readonly bool _isStandard;
        private readonly AcquisitionType _acquisitionType;

        public AlgorithmIntegration(IPeakIntegrationAlgorithm algorithm, IPeakIntegrator integrator,
            IBackgroundAlgorithm backgroundAlgorithm, IBackgroundEstimator backgroundEstimator,
            SrmSettings settings, PeptideDocNode nodePep, TransitionGroupDocNode nodeGroup)
        {
            _algorithm = algorithm;
            _integrator = integrator;
            _backgroundAlgorithm = backgroundAlgorithm;
            _backgroundEstimator = backgroundEstimator;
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
            var integration = settings.TransitionSettings.Integration;
            if (integration.PeakIntegrator == null && integration.BackgroundEstimator == null)
                return null;
            // A background method on its own goes with the integration that takes away the
            // baseline it is given
            var integratorReference = integration.PeakIntegrator ?? new AlgorithmReference(
                BuiltInAlgorithmLibrary.NAME, BaselinePeakIntegrationAlgorithm.NAME);
            var integrator = AlgorithmRegistry.GetPeakIntegrator(integratorReference, out var algorithm);
            IBackgroundAlgorithm backgroundAlgorithm = null;
            IBackgroundEstimator backgroundEstimator = null;
            // An integration method that deals with background itself is given no baselines, so
            // the background method has no effect on it
            if (integration.BackgroundEstimator != null && !algorithm.HandlesBackground)
            {
                backgroundEstimator = AlgorithmRegistry.GetBackgroundEstimator(integration.BackgroundEstimator,
                    out backgroundAlgorithm);
            }
            return new AlgorithmIntegration(algorithm, integrator, backgroundAlgorithm, backgroundEstimator, settings,
                nodePep, nodeGroup);
        }

        /// <summary>
        /// Returns the points which the algorithm is given for a transition: either the points
        /// that were acquired, or the points interpolated onto the time grid shared by the
        /// transitions of the peptide.
        /// </summary>
        public TimeIntensities GetTimeIntensities(PeakIntegrator peakIntegrator)
        {
            return GetTimeIntensities(peakIntegrator, _algorithm.Sampling);
        }

        private static TimeIntensities GetTimeIntensities(PeakIntegrator peakIntegrator, ChromatogramSampling sampling)
        {
            if (sampling == ChromatogramSampling.as_acquired)
                return peakIntegrator.RawTimeIntensities ?? peakIntegrator.InterpolatedTimeIntensities;
            return peakIntegrator.InterpolatedTimeIntensities;
        }

        /// <summary>
        /// Returns the background under a peak in one transition, at each of the points of the
        /// chromatogram which the integration method is given, or null for no background.
        /// </summary>
        private float[] EstimateBaseline(PeakIntegrator peakIntegrator, Chromatogram chromatogram, TimeRange bounds)
        {
            if (_backgroundEstimator == null)
                return null;
            var backgroundChromatogram = chromatogram;
            if (_backgroundAlgorithm.Sampling != _algorithm.Sampling)
            {
                var timeIntensities = GetTimeIntensities(peakIntegrator, _backgroundAlgorithm.Sampling);
                if (!ReferenceEquals(timeIntensities, GetTimeIntensities(peakIntegrator)))
                {
                    backgroundChromatogram = AlgorithmAdapters.ToChromatogram(timeIntensities,
                        peakIntegrator.ChromSource, peakIntegrator.ProductMz);
                }
            }
            var baseline = _backgroundEstimator.EstimateBaseline(backgroundChromatogram, bounds);
            if (baseline == null)
                return null;
            if (baseline.Length != backgroundChromatogram.Times.Count)
            {
                throw new InvalidDataException(string.Format(
                    ResultsResources.AlgorithmIntegration_EstimateBaseline_The_background_algorithm___0___returned__1__values_for_a_chromatogram_with__2__points_,
                    _backgroundAlgorithm.Name, baseline.Length, backgroundChromatogram.Times.Count));
            }
            if (ReferenceEquals(backgroundChromatogram, chromatogram))
                return baseline;
            return ResampleBaseline(backgroundChromatogram.Times, baseline, chromatogram.Times);
        }

        /// <summary>
        /// Returns the values of a baseline at a different set of times. Between two points the
        /// baseline is the straight line joining them, and beyond either end it is level.
        /// </summary>
        public static float[] ResampleBaseline(IReadOnlyList<float> times, IReadOnlyList<float> baseline,
            IReadOnlyList<float> newTimes)
        {
            var result = new float[newTimes.Count];
            if (times.Count == 0)
                return result;
            int index = 0;
            for (int i = 0; i < newTimes.Count; i++)
            {
                float time = newTimes[i];
                while (index < times.Count && times[index] < time)
                    index++;
                if (index == 0)
                    result[i] = baseline[0];
                else if (index == times.Count)
                    result[i] = baseline[times.Count - 1];
                else
                {
                    double fraction = (time - times[index - 1]) / (double)(times[index] - times[index - 1]);
                    result[i] = (float)(baseline[index - 1] + (baseline[index] - baseline[index - 1]) * fraction);
                }
            }
            return result;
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
            IReadOnlyList<float[]> baselines = null;
            if (!_algorithm.HandlesBackground)
            {
                baselines = peakIntegrators.Select((peakIntegrator, i) =>
                    EstimateBaseline(peakIntegrator, chromatograms[i], precursorPeak.Bounds)).ToList();
            }
            var measurements = _integrator.Integrate(new PeakIntegrationInput(peptide, 0, precursorPeak, baselines));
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

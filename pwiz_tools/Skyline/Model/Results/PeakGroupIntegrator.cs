/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2022 University of Washington - Seattle, WA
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
using pwiz.Algorithms;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results.Algorithms;
using PeakBounds = pwiz.Common.PeakFinding.PeakBounds;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// Information which is shared between PeakIntegrators. When calculating the "Area" of
    /// a peak in a DDA chromatogram, the time point is used which has the greatest total MS2
    /// intensity across all of the other DDA chromatograms.
    /// </summary>
    public class PeakGroupIntegrator
    {
        private List<PeakIntegrator> _peakIntegrators;
        private Dictionary<PeakBounds, MedianPeakShape> _medianChromatograms = new Dictionary<PeakBounds, MedianPeakShape>();
        private Dictionary<PeakBounds, IReadOnlyList<PeakMeasurement>> _measurements;
        public PeakGroupIntegrator(FullScanAcquisitionMethod acquisitionMethod, TimeIntervals timeIntervals,
            AlgorithmIntegration algorithm = null)
        {
            FullScanAcquisitionMethod = acquisitionMethod;
            TimeIntervals = timeIntervals;
            Algorithm = algorithm;
            _peakIntegrators = new List<PeakIntegrator>();
        }

        /// <summary>
        /// The peak integration algorithm that the document settings name, or null when Skyline's
        /// own integration is used.
        /// </summary>
        public AlgorithmIntegration Algorithm { get; }

        public FullScanAcquisitionMethod FullScanAcquisitionMethod { get; }

        public TimeIntervals TimeIntervals { get; }

        public IEnumerable<PeakIntegrator> PeakIntegrators
        {
            get { return _peakIntegrators.AsEnumerable(); }
        }

        public void AddPeakIntegrator(PeakIntegrator peakIntegrator)
        {
            _peakIntegrators.Add(peakIntegrator);
        }
        
        /// <summary>
        /// Returns what <see cref="Algorithm"/> measures between two times for the transition of
        /// one of the peak integrators. The algorithm measures all of the transitions of the
        /// group together, so its results are kept for the other transitions to use.
        /// </summary>
        public PeakMeasurement GetMeasurement(PeakIntegrator peakIntegrator, float startTime, float endTime)
        {
            int index = _peakIntegrators.IndexOf(peakIntegrator);
            if (index < 0)
            {
                // A chromatogram that is not one of the group, such as one for an optimization step
                return Algorithm.Integrate(new[] { peakIntegrator }, startTime, endTime)[0];
            }
            var key = new PeakBounds(startTime, endTime);
            _measurements ??= new Dictionary<PeakBounds, IReadOnlyList<PeakMeasurement>>();
            if (!_measurements.TryGetValue(key, out var measurements) || measurements.Count != _peakIntegrators.Count)
            {
                measurements = Algorithm.Integrate(_peakIntegrators, startTime, endTime);
                _measurements[key] = measurements;
            }
            return measurements[index];
        }

        public MedianPeakShape GetMedianChromatogram(float startTime, float endTime)
        {
            var key = new PeakBounds(startTime, endTime);
            MedianPeakShape medianChromatogram;
            if (_medianChromatograms.TryGetValue(key, out medianChromatogram))
            {
                return medianChromatogram;
            }
            medianChromatogram = MedianPeakShape.GetMedianPeakShape(startTime, endTime, PeakIntegrators.Select(p => p.RawTimeIntensities ?? p.InterpolatedTimeIntensities)
                .ToList());
            _medianChromatograms[key] = medianChromatogram;
            return medianChromatogram;
        }
    }
}

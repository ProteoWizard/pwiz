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
using pwiz.Algorithms;
using pwiz.Common.PeakFinding;

namespace pwiz.Skyline.Model.Results.Algorithms
{
    /// <summary>
    /// Skyline's own peak integration, expressed as an algorithm of the pluggable contract so that
    /// it can be combined with a peak detector from a plug-in. It measures a peak the way
    /// <see cref="PeakIntegrator.IntegratePeak"/> does when background subtraction applies: the
    /// boundaries snap to the nearest points and the background is the area under the lower of
    /// the two boundary intensities.
    /// </summary>
    public sealed class DefaultPeakIntegrationAlgorithm : IPeakIntegrationAlgorithm
    {
        public const string NAME = "default";
        public static readonly DefaultPeakIntegrationAlgorithm INSTANCE = new DefaultPeakIntegrationAlgorithm();

        private static readonly IPeakIntegrator INTEGRATOR = new Integrator();

        private DefaultPeakIntegrationAlgorithm()
        {
        }

        public string Name
        {
            get { return NAME; }
        }

        public string DisplayName
        {
            get { return ResultsResources.DefaultPeakIntegrationAlgorithm_DisplayName_Skyline_default; }
        }

        public string Description
        {
            get { return ResultsResources.DefaultPeakIntegrationAlgorithm_Description; }
        }

        public IReadOnlyList<AlgorithmParameter> Parameters
        {
            get { return Array.Empty<AlgorithmParameter>(); }
        }

        public ChromatogramSampling Sampling
        {
            get { return ChromatogramSampling.shared_uniform_grid; }
        }

        public bool HandlesBackground
        {
            get { return true; }
        }

        public IReadOnlyList<PeakValueInfo> Values
        {
            get { return Array.Empty<PeakValueInfo>(); }
        }

        public IPeakIntegrator CreateIntegrator(IReadOnlyDictionary<string, string> parameters)
        {
            return INTEGRATOR;
        }

        private class Integrator : IPeakIntegrator
        {
            public IReadOnlyList<PeakMeasurement> Integrate(PeakIntegrationInput input)
            {
                var chromatograms = input.Precursor.Chromatograms;
                var measurements = new PeakMeasurement[chromatograms.Count];
                for (int i = 0; i < chromatograms.Count; i++)
                {
                    measurements[i] = IntegrateChromatogram(chromatograms[i], input.Peak.GetTransitionBounds(i));
                }
                return measurements;
            }

            private static PeakMeasurement IntegrateChromatogram(Chromatogram chromatogram, TimeRange bounds)
            {
                var times = chromatogram.Times;
                var intensities = chromatogram.Intensities;
                if (times.Count == 0)
                    return PeakMeasurement.NOT_QUANTIFIABLE;
                int startIndex = AlgorithmAdapters.IndexOfNearestTime(times, bounds.StartTime);
                int endIndex = AlgorithmAdapters.IndexOfNearestTime(times, bounds.EndTime);
                if (startIndex >= endIndex)
                    return PeakMeasurement.NOT_QUANTIFIABLE;

                using var peakFinder = PeakFinders.NewDefaultPeakFinder();
                peakFinder.SetChromatogram(AlgorithmAdapters.AsList(times), AlgorithmAdapters.AsList(intensities));
                using var peak = peakFinder.GetPeak(startIndex, endIndex);

                // The peak finder works in units of points. Convert using the time between points
                // in single precision, as ChromPeak does.
                double interval = (times[peak.EndIndex] - times[peak.StartIndex]) / (peak.EndIndex - peak.StartIndex);
                double fwhm = peak.Fwhm * interval;
                if (double.IsNaN(fwhm))
                    fwhm = 0;
                var flags = PeakFlags.none;
                if (peak.FwhmDegenerate)
                    flags |= PeakFlags.fwhm_degenerate;
                if (IsTruncated(intensities, peak))
                    flags |= PeakFlags.truncated;
                return new PeakMeasurement(peak.Area * interval, peak.BackgroundArea * interval, peak.Height,
                    times[peak.TimeIndex], fwhm, flags);
            }

            /// <summary>
            /// A peak is truncated when it extends to either end of the chromatogram and the
            /// intensity there is higher than at the other boundary by more than a quarter of the
            /// peak height.
            /// </summary>
            private static bool IsTruncated(IReadOnlyList<float> intensities, IFoundPeak peak)
            {
                const double truncationTolerance = 0.25;
                double deltaIntensityExtents = (intensities[peak.EndIndex] - intensities[peak.StartIndex]) / peak.Height;
                return (peak.StartIndex == 0 && deltaIntensityExtents < -truncationTolerance) ||
                       (peak.EndIndex == intensities.Count - 1 && deltaIntensityExtents > truncationTolerance);
            }
        }
    }
}

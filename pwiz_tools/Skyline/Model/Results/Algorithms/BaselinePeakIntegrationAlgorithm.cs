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

namespace pwiz.Skyline.Model.Results.Algorithms
{
    /// <summary>
    /// Peak integration which leaves the background to a separate background method: the area is
    /// the area under the points between the boundaries, by the trapezoid rule, less the area
    /// under the baseline it is given. This is what measures peaks when the document names a
    /// background method and no peak integration method.
    /// <para>The boundaries are used exactly as given. Where a boundary is between two points,
    /// the intensity there is on the straight line joining them.</para>
    /// </summary>
    public sealed class BaselinePeakIntegrationAlgorithm : IPeakIntegrationAlgorithm
    {
        public const string NAME = "trapezoid";
        public static readonly BaselinePeakIntegrationAlgorithm INSTANCE = new BaselinePeakIntegrationAlgorithm();

        private static readonly IPeakIntegrator INTEGRATOR = new Integrator();

        private BaselinePeakIntegrationAlgorithm()
        {
        }

        public string Name
        {
            get { return NAME; }
        }

        public string DisplayName
        {
            get { return ResultsResources.BaselinePeakIntegrationAlgorithm_DisplayName_Trapezoid_sum; }
        }

        public string Description
        {
            get { return ResultsResources.BaselinePeakIntegrationAlgorithm_Description; }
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
            get { return false; }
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
                    measurements[i] = IntegrateChromatogram(chromatograms[i], input.Peak.GetTransitionBounds(i),
                        input.Baselines?[i]);
                }
                return measurements;
            }

            private static PeakMeasurement IntegrateChromatogram(Chromatogram chromatogram, TimeRange bounds,
                float[] baseline)
            {
                var times = chromatogram.Times;
                var intensities = chromatogram.Intensities;
                int pointCount = times.Count;
                if (pointCount < 2)
                    return PeakMeasurement.NOT_QUANTIFIABLE;
                double startTime = Math.Max(bounds.StartTime, times[0]);
                double endTime = Math.Min(bounds.EndTime, times[pointCount - 1]);
                if (!(startTime < endTime))
                    return PeakMeasurement.NOT_QUANTIFIABLE;

                // The points of the peak: one at each boundary, and the points of the
                // chromatogram that are between them
                var peakTimes = new List<double>();
                var peakIntensities = new List<double>();
                var peakBackgrounds = new List<double>();

                void AddPoint(double time, double intensity, double background)
                {
                    intensity = Math.Max(0, intensity);
                    peakTimes.Add(time);
                    peakIntensities.Add(intensity);
                    // The background cannot be more than the signal
                    peakBackgrounds.Add(Math.Max(0, Math.Min(background, intensity)));
                }

                void AddBoundary(double time)
                {
                    // The first point which is not before the boundary
                    int index = 1;
                    while (index < pointCount - 1 && times[index] < time)
                        index++;
                    double fraction = (time - times[index - 1]) / (times[index] - times[index - 1]);
                    if (double.IsNaN(fraction) || double.IsInfinity(fraction))
                        fraction = 0;
                    AddPoint(time, Interpolate(intensities[index - 1], intensities[index], fraction),
                        baseline == null ? 0 : Interpolate(baseline[index - 1], baseline[index], fraction));
                }

                AddBoundary(startTime);
                for (int i = 0; i < pointCount; i++)
                {
                    if (times[i] > startTime && times[i] < endTime)
                        AddPoint(times[i], intensities[i], baseline == null ? 0 : baseline[i]);
                }
                AddBoundary(endTime);

                double totalArea = 0;
                double backgroundArea = 0;
                double height = 0;
                int apexIndex = 0;
                for (int i = 0; i < peakTimes.Count; i++)
                {
                    double net = peakIntensities[i] - peakBackgrounds[i];
                    if (net > height)
                    {
                        height = net;
                        apexIndex = i;
                    }
                    if (i == 0)
                        continue;
                    double width = peakTimes[i] - peakTimes[i - 1];
                    totalArea += (peakIntensities[i] + peakIntensities[i - 1]) / 2 * width;
                    backgroundArea += (peakBackgrounds[i] + peakBackgrounds[i - 1]) / 2 * width;
                }
                if (height <= 0)
                {
                    // Nothing above the background
                    return new PeakMeasurement(0, backgroundArea, 0, (startTime + endTime) / 2, 0, PeakFlags.fwhm_degenerate);
                }

                var flags = PeakFlags.none;
                // The width at half of the height, from the places on either side of the apex
                // where the signal first falls to half of the height
                double halfHeight = height / 2;
                double halfStart = startTime;
                double halfEnd = endTime;
                bool foundStart = false;
                bool foundEnd = false;
                for (int i = apexIndex; i > 0; i--)
                {
                    double net = peakIntensities[i - 1] - peakBackgrounds[i - 1];
                    if (net <= halfHeight)
                    {
                        double netNext = peakIntensities[i] - peakBackgrounds[i];
                        halfStart = Interpolate(peakTimes[i - 1], peakTimes[i], (halfHeight - net) / (netNext - net));
                        foundStart = true;
                        break;
                    }
                }
                for (int i = apexIndex; i < peakTimes.Count - 1; i++)
                {
                    double net = peakIntensities[i + 1] - peakBackgrounds[i + 1];
                    if (net <= halfHeight)
                    {
                        double netPrevious = peakIntensities[i] - peakBackgrounds[i];
                        halfEnd = Interpolate(peakTimes[i + 1], peakTimes[i], (halfHeight - net) / (netPrevious - net));
                        foundEnd = true;
                        break;
                    }
                }
                if (!foundStart || !foundEnd)
                    flags |= PeakFlags.fwhm_degenerate;

                // A peak is truncated when it extends to either end of the chromatogram and the
                // intensity there is higher than at the other boundary by more than a quarter
                // of the peak height
                const double truncationTolerance = 0.25;
                double deltaIntensityExtents = (peakIntensities[peakIntensities.Count - 1] - peakIntensities[0]) / height;
                if ((bounds.StartTime <= times[0] && deltaIntensityExtents < -truncationTolerance) ||
                    (bounds.EndTime >= times[pointCount - 1] && deltaIntensityExtents > truncationTolerance))
                {
                    flags |= PeakFlags.truncated;
                }
                return new PeakMeasurement(totalArea - backgroundArea, backgroundArea, height, peakTimes[apexIndex],
                    halfEnd - halfStart, flags);
            }

            private static double Interpolate(double first, double second, double fraction)
            {
                return first + (second - first) * fraction;
            }
        }
    }
}

/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2020 University of Washington - Seattle, WA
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
using System.Linq;
using pwiz.Algorithms;
using pwiz.Common.Collections;
using pwiz.Common.PeakFinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results.Algorithms;

namespace pwiz.Skyline.Model.Results
{

    public class PeakIntegrator
    {
        public PeakIntegrator(TimeIntensities interpolatedTimeIntensities)
            : this(new PeakGroupIntegrator(FullScanAcquisitionMethod.None, null), ChromSource.unknown, null, interpolatedTimeIntensities, null)
        {
        }

        public PeakIntegrator(PeakGroupIntegrator peakGroupIntegrator, ChromSource chromSource, TimeIntensities rawTimeIntensities, TimeIntensities interpolatedTimeIntensities, IPeakFinder peakFinder)
        {
            PeakGroupIntegrator = peakGroupIntegrator;
            ChromSource = chromSource;
            RawTimeIntensities = rawTimeIntensities;
            InterpolatedTimeIntensities = interpolatedTimeIntensities;
            PeakFinder = peakFinder;
        }

        public PeakGroupIntegrator PeakGroupIntegrator { get; }
        public FullScanAcquisitionMethod FullScanAcquisitionMethod
        {
            get { return PeakGroupIntegrator.FullScanAcquisitionMethod; }
        }
        public ChromSource ChromSource { get; }

        /// <summary>
        /// The m/z of the ion whose chromatogram this is, or zero if it is not known.
        /// </summary>
        public double ProductMz { get; set; }

        public IPeakFinder PeakFinder { get; private set; }
        public TimeIntensities InterpolatedTimeIntensities { get; }
        public TimeIntensities RawTimeIntensities { get; }
        public TimeIntervals TimeIntervals
        {
            get { return PeakGroupIntegrator.TimeIntervals; }
        }

        /// <summary>
        /// Return the ChromPeak with the specified start and end times chosen by a user.
        /// </summary>
        public ChromPeak IntegratePeak(float startTime, float endTime, ChromPeak.FlagValues flags)
        {
            if (!BackgroundSubtraction)
            {
                // For a triggered acquisition, we just use the start and end time supplied by the
                // user and Crawdad is not involved with the peak integration.
                return IntegratePeakWithoutBackground(startTime, endTime, flags);
            }
            if (PeakGroupIntegrator.Algorithm != null)
            {
                return IntegratePeakWithAlgorithm(startTime, endTime, flags);
            }
            if (PeakFinder == null)
            {
                PeakFinder = CreatePeakFinder(InterpolatedTimeIntensities);
            }

            int startIndex = InterpolatedTimeIntensities.IndexOfNearestTime(startTime);
            int endIndex = InterpolatedTimeIntensities.IndexOfNearestTime(endTime);
            if (startIndex == endIndex)
            {
                return ChromPeak.EMPTY;
            }
            var foundPeak = PeakFinder.GetPeak(startIndex, endIndex);
            var chromPeak = new ChromPeak(PeakFinder, foundPeak, flags, InterpolatedTimeIntensities, RawTimeIntensities?.Times, PeakGroupIntegrator.GetMedianChromatogram(startTime, endTime));
            return chromPeak;
        }

        /// <summary>
        /// Returns a ChromPeak and IFoundPeak that match the start and end times a particular other IFoundPeak
        /// that was found by Crawdad.
        /// </summary>
        public Tuple<ChromPeak, IFoundPeak> IntegrateFoundPeak(IFoundPeak peakMax, ChromPeak.FlagValues flags)
        {
            Assume.IsNotNull(PeakFinder);
            var interpolatedPeak = PeakFinder.GetPeak(peakMax.StartIndex, peakMax.EndIndex);
            if ((flags & ChromPeak.FlagValues.forced_integration) != 0 && ChromData.AreCoeluting(peakMax, interpolatedPeak))
                flags &= ~ChromPeak.FlagValues.forced_integration;

            var startTime = InterpolatedTimeIntensities.Times[peakMax.StartIndex];
            var endTime = InterpolatedTimeIntensities.Times[peakMax.EndIndex];
            ChromPeak chromPeak;
            if (!BackgroundSubtraction)
            {
                chromPeak = IntegratePeakWithoutBackground(startTime, endTime, flags);
            }
            else if (PeakGroupIntegrator.Algorithm != null)
            {
                chromPeak = IntegratePeakWithAlgorithm(startTime, endTime, flags);
            }
            else
            {
                chromPeak = new ChromPeak(PeakFinder, interpolatedPeak, flags, InterpolatedTimeIntensities, RawTimeIntensities?.Times, PeakGroupIntegrator.GetMedianChromatogram(startTime, endTime));
            }

            return Tuple.Create(chromPeak, interpolatedPeak);
        }

        /// <summary>
        /// Returns a ChromPeak with the specified start and end times, measured by the peak
        /// integration algorithm that the document settings name. The algorithm supplies the
        /// area, background, height, apex and width. The mass error, the number of points across
        /// the peak and the peak shape values do not depend on the algorithm.
        /// </summary>
        private ChromPeak IntegratePeakWithAlgorithm(float startTime, float endTime, ChromPeak.FlagValues flags)
        {
            var measurement = PeakGroupIntegrator.GetMeasurement(this, startTime, endTime);
            if (measurement == null || !measurement.IsQuantifiable)
            {
                return ChromPeak.EMPTY;
            }

            // Areas from an algorithm are always in units of time
            flags |= ChromPeak.FlagValues.time_normalized | ChromPeak.FlagValues.peak_truncation_known;
            if ((measurement.Flags & PeakFlags.fwhm_degenerate) != 0)
                flags |= ChromPeak.FlagValues.degenerate_fwhm;
            if ((measurement.Flags & PeakFlags.truncated) != 0)
                flags |= ChromPeak.FlagValues.peak_truncated;

            var timeIntensities = PeakGroupIntegrator.Algorithm.GetTimeIntensities(this);
            int startIndex = timeIntensities.IndexOfNearestTime(startTime);
            int endIndex = timeIntensities.IndexOfNearestTime(endTime);
            int pointsAcross = RawTimeIntensities != null
                ? ChromPeak.CountPointsAcross(RawTimeIntensities.Times.AsSpan(), startTime, endTime)
                : endIndex - startIndex + 1;
            PeakShapeValues? peakShapeValues = null;
            var peakShapeStatistics =
                PeakShapeStatistics.CalculateFromTimeIntensities(timeIntensities, startIndex, endIndex, 0);
            if (peakShapeStatistics != null)
            {
                var medianPeakShape = PeakGroupIntegrator.GetMedianChromatogram(startTime, endTime);
                peakShapeValues = new PeakShapeValues((float)peakShapeStatistics.StdDevTime,
                    (float)peakShapeStatistics.Skewness, (float)peakShapeStatistics.Kurtosis,
                    (float?)medianPeakShape?.GetCorrelation(timeIntensities) ?? 1f);
            }
            double fwhm = double.IsNaN(measurement.Fwhm) ? 0 : measurement.Fwhm;
            return new ChromPeak((float)measurement.ApexTime, startTime, endTime,
                AlgorithmAdapters.ToChromPeakArea(measurement.Area),
                AlgorithmAdapters.ToChromPeakArea(measurement.BackgroundArea), (float)measurement.Height, (float)fwhm,
                flags, GetMassError(timeIntensities, startIndex, endIndex), pointsAcross >= 0 ? pointsAcross : (int?)null,
                peakShapeValues);
        }

        /// <summary>
        /// Returns the mean of the mass errors of the points of a peak, weighted by intensity, or
        /// null if there are no mass errors.
        /// </summary>
        private static double? GetMassError(TimeIntensities timeIntensities, int startIndex, int endIndex)
        {
            if (timeIntensities.MassErrors == null)
                return null;
            double totalIntensity = 0;
            double totalMassError = 0;
            for (int i = startIndex; i <= endIndex; i++)
            {
                double intensity = timeIntensities.Intensities[i];
                if (intensity <= 0)
                    continue;
                totalIntensity += intensity;
                totalMassError += intensity * timeIntensities.MassErrors[i];
            }
            return totalIntensity > 0 ? totalMassError / totalIntensity : (double?)null;
        }

        /// <summary>
        /// Returns a ChromPeak with the specified start and end times and no background subtraction.
        /// </summary>
        private ChromPeak IntegratePeakWithoutBackground(float startTime, float endTime, ChromPeak.FlagValues flags)
        {
            if (TimeIntervals != null)
            {
                var intervalIndex = TimeIntervals.IndexOfIntervalEndingAfter(startTime);
                if (intervalIndex >= 0 && intervalIndex < TimeIntervals.Count)
                {
                    startTime = Math.Max(startTime, TimeIntervals.Starts[intervalIndex]);
                    endTime = Math.Max(startTime, Math.Min(endTime, TimeIntervals.Ends[intervalIndex]));
                }
            }
            return ChromPeak.IntegrateWithoutBackground(RawTimeIntensities ?? InterpolatedTimeIntensities, startTime,
                endTime, flags, PeakGroupIntegrator.GetMedianChromatogram(startTime, endTime));
        }

        public bool BackgroundSubtraction
        {
            get
            {
                return HasBackgroundSubtraction(FullScanAcquisitionMethod, TimeIntervals, ChromSource);
            }
        }

        public static bool HasBackgroundSubtraction(FullScanAcquisitionMethod acquisitionMethod,
            TimeIntervals timeIntervals, ChromSource chromSource)
        {
            if (timeIntervals != null)
            {
                return false;
            }

            if (FullScanAcquisitionMethod.DDA.Equals(acquisitionMethod) && chromSource == ChromSource.fragment)
            {
                return false;
            }

            return true;
        }

        public static IPeakFinder CreatePeakFinder(TimeIntensities interpolatedTimeIntensities)
        {
            var peakFinder = PeakFinders.NewDefaultPeakFinder();
            peakFinder.SetChromatogram(interpolatedTimeIntensities.Times, interpolatedTimeIntensities.Intensities);
            return peakFinder;
        }

        public TimeIntensities GetChromatogramNormalizedToOne(float startTime, float endTime)
        {
            var timeIntensities = RawTimeIntensities ?? InterpolatedTimeIntensities;
            var times = new List<float>();
            var intensities = new List<float>();
            int index = CollectionUtil.BinarySearch(timeIntensities.Times, startTime);
            if (index < 0)
            {
                times.Add(startTime);
                intensities.Add(timeIntensities.GetInterpolatedIntensity(startTime));
                index = ~index;
            }

            for (; index < timeIntensities.NumPoints; index++)
            {
                var time = timeIntensities.Times[index];
                if (time > endTime)
                {
                    break;
                }
                times.Add(time);
                intensities.Add(timeIntensities.Intensities[index]);
            }

            if (times[times.Count - 1] < endTime)
            {
                times.Add(endTime);
                intensities.Add(timeIntensities.GetInterpolatedIntensity(endTime));
            }

            var max = intensities.Max();
            if (max == 0)
            {
                return new TimeIntensities(times, intensities);
            }

            return new TimeIntensities(times, intensities.Select(i => i / max));
        }
    }
}

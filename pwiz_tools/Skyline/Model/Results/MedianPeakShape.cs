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
using System;
using System.Collections.Generic;
using pwiz.Common.Collections;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Model.Results
{
    public class MedianPeakShape
    {
        public MedianPeakShape(IEnumerable<float> times, IEnumerable<float> intensities)
        {
            Times = ArrayBackedImmutableList<float>.ValueOf(times);
            Intensities = ArrayBackedImmutableList<float>.ValueOf(intensities);
        }

        /// <summary>
        /// Takes ownership of the arrays passed in, which must not be changed afterward
        /// </summary>
        private MedianPeakShape(float[] times, float[] intensities)
        {
            Times = ArrayBackedImmutableList<float>.TakeOwnership(times);
            Intensities = ArrayBackedImmutableList<float>.TakeOwnership(intensities);
        }

        public ArrayBackedImmutableList<float> Times { get; }
        public ArrayBackedImmutableList<float> Intensities { get; }

        public static MedianPeakShape GetMedianPeakShape(float startTime, float endTime,
            IEnumerable<TimeIntensities> chromatograms)
        {
            const int numPoints = 100;
            var validChromatograms = new List<TimeIntensities>();
            var normalizationFactors = new List<float>();
            foreach (var chromatogram in chromatograms)
            {
                float normalizationFactor = chromatogram.MaxIntensityInRange(startTime, endTime);
                if (normalizationFactor > 0)
                {
                    validChromatograms.Add(chromatogram);
                    normalizationFactors.Add(normalizationFactor);
                }
            }
            var times = new float[numPoints];
            for (int i = 0; i < numPoints; i++)
                times[i] = startTime + (endTime - startTime) * i / (numPoints - 1);
            var intensities = new float[numPoints];
            if (validChromatograms.Count == 0)
            {
                return new MedianPeakShape(times, intensities);
            }

            // The normalized intensities of every chromatogram at each time, stored by time, so that
            // the values at one time are a contiguous slice for the median
            int chromatogramCount = validChromatograms.Count;
            var normalizedIntensities = new float[numPoints * chromatogramCount];
            for (int iChromatogram = 0; iChromatogram < chromatogramCount; iChromatogram++)
            {
                var chromatogram = validChromatograms[iChromatogram];
                var normalizationFactor = normalizationFactors[iChromatogram];
                var interpolatedIntensities = chromatogram.GetInterpolatedIntensityArray(times);
                for (int iTime = 0; iTime < interpolatedIntensities.Length; iTime++)
                {
                    normalizedIntensities[iTime * chromatogramCount + iChromatogram] = interpolatedIntensities[iTime] / normalizationFactor;
                }
            }

            for (int iTime = 0; iTime < numPoints; iTime++)
            {
                intensities[iTime] = MedianOfSpan(normalizedIntensities.AsSpan(iTime * chromatogramCount, chromatogramCount));
            }
            return new MedianPeakShape(times, intensities);
        }

        private static float MedianOfSpan(Span<float> values)
        {
            float upperMedian = ArrayUtil.QNthItemOfSpan(values, values.Length / 2);
            if (1 == (values.Length & 1))
            {
                return upperMedian;
            }
            float lowerMedian = ArrayUtil.QNthItemOfSpan(values, values.Length / 2 - 1);
            return (float) (((double) upperMedian + lowerMedian) / 2);
        }

        public double GetCorrelation(TimeIntensities chromatogram)
        {
            var interpolatedIntensities = chromatogram.GetInterpolatedIntensityArray(Times.AsSpan());
            return PearsonCorrelation(Intensities.AsSpan(), interpolatedIntensities);
        }

        /// <summary>
        /// Pearson correlation of two equal-length float series, computed in double precision by
        /// the same single-pass update as MathNet.Numerics.Statistics.Correlation.Pearson, so the
        /// result is identical to it, without copying the values into double arrays.
        /// </summary>
        public static double PearsonCorrelation(ReadOnlySpan<float> dataA, ReadOnlySpan<float> dataB)
        {
            if (dataA.Length != dataB.Length)
                throw new ArgumentOutOfRangeException(nameof(dataB));
            int n = 0;
            double r = 0.0;
            double meanA = 0;
            double meanB = 0;
            double varA = 0;
            double varB = 0;
            for (int i = 0; i < dataA.Length; i++)
            {
                double currentA = dataA[i];
                double currentB = dataB[i];

                double deltaA = currentA - meanA;
                double scaleDeltaA = deltaA / ++n;

                double deltaB = currentB - meanB;
                double scaleDeltaB = deltaB / n;

                meanA += scaleDeltaA;
                meanB += scaleDeltaB;

                // Differences from the running means rather than sums of products, for
                // numerical robustness with a large mean and low variance
                varA += scaleDeltaA * deltaA * (n - 1);
                varB += scaleDeltaB * deltaB * (n - 1);
                r += (deltaA * deltaB * (n - 1)) / n;
            }
            return r / Math.Sqrt(varA * varB);
        }
    }
}

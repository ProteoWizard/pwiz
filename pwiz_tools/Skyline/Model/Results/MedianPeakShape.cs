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
using System.Linq;
using pwiz.Common.Collections;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Model.Results
{
    public class MedianPeakShape
    {
        public MedianPeakShape(IEnumerable<float> times, IEnumerable<float> intensities)
        {
            Times = ImmutableList.ValueOf(times);
            Intensities = ImmutableList.ValueOf(intensities);
        }
        public ImmutableList<float> Times { get; }
        public ImmutableList<float> Intensities { get; }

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
            var times = Enumerable.Range(0, numPoints)
                .Select(i => startTime + (endTime - startTime) * i / (numPoints - 1)).ToList();
            if (validChromatograms.Count == 0)
            {
                return new MedianPeakShape(times, Enumerable.Repeat(0f, times.Count));
            }

            List<float[]> normalizedIntensityArrays = Enumerable.Range(0, numPoints)
                .Select(i => new float[validChromatograms.Count]).ToList();
            for (int iChromatogram = 0; iChromatogram < validChromatograms.Count; iChromatogram++)
            {
                var chromatogram = validChromatograms[iChromatogram];
                var normalizationFactor = normalizationFactors[iChromatogram];
                var interpolatedIntensities = chromatogram.GetInterpolatedIntensityArray(times);
                for (int iTime = 0; iTime < interpolatedIntensities.Length; iTime++)
                {
                    normalizedIntensityArrays[iTime][iChromatogram] = interpolatedIntensities[iTime] / normalizationFactor;
                }
            }

            var intensities = normalizedIntensityArrays.Select(MedianOfArray);
            return new MedianPeakShape(times, intensities);
        }

        private static float MedianOfArray(float[] values)
        {
            float upperMedian = ArrayUtil.QNthItemOfSpan<float>(values, values.Length / 2);
            if (1 == (values.Length & 1))
            {
                return upperMedian;
            }
            float lowerMedian = ArrayUtil.QNthItemOfSpan<float>(values, values.Length / 2 - 1);
            return (float) (((double) upperMedian + lowerMedian) / 2);
        }

        public double GetCorrelation(TimeIntensities chromatogram)
        {
            var interpolatedIntensities = chromatogram.GetInterpolatedIntensityArray(Times);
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

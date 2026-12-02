/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
using System.Linq;

namespace pwiz.SkylineAlgorithms.Chromatograms
{
    /// <summary>
    /// The ratio of a sample's chromatogram to its reference's (such as a peptide and its
    /// isotope-labeled standard) found by <see cref="IonCurrentRatioCalculator"/>.
    /// </summary>
    public class IonCurrentRatio
    {
        public IonCurrentRatio(double[] sample, double[] reference, int peakStart, int peakEnd, int shift,
            ChromatogramCorrelation correlation, double? ratio, double sampleSignalToNoise, double referenceSignalToNoise)
        {
            Sample = sample;
            Reference = reference;
            PeakStart = peakStart;
            PeakEnd = peakEnd;
            Shift = shift;
            Correlation = correlation;
            Ratio = ratio;
            SampleSignalToNoise = sampleSignalToNoise;
            ReferenceSignalToNoise = referenceSignalToNoise;
        }

        /// <summary>The sample's intensities as correlated: smoothed, if the calculator smooths</summary>
        public double[] Sample { get; }
        public double[] Reference { get; }
        /// <summary>The first point of the peak; -1 when no peak was found</summary>
        public int PeakStart { get; }
        /// <summary>The last point of the peak (inclusive); -1 when no peak was found</summary>
        public int PeakEnd { get; }
        public bool HasPeak => PeakStart >= 0;
        /// <summary>
        /// How many points later the reference was taken than the sample: sample point i was
        /// paired with reference point i + Shift. Negative when the reference elutes earlier.
        /// </summary>
        public int Shift { get; }
        /// <summary>The fit of the sample against the reference over the peak; null without one</summary>
        public ChromatogramCorrelation Correlation { get; }
        /// <summary>
        /// The slope of <see cref="Correlation"/>, or null when there was no peak, the shapes
        /// correlated less than <see cref="IonCurrentRatioCalculator.MinimumCorrelation"/>, or the
        /// slope is not positive.
        /// </summary>
        public double? Ratio { get; }
        /// <summary>The height of the sample's peak above its background, in units of its noise</summary>
        public double SampleSignalToNoise { get; }
        public double ReferenceSignalToNoise { get; }
    }

    /// <summary>
    /// The ratio of two chromatograms of the same analyte as RelEx (MacCoss et al., Anal. Chem.
    /// 2003, 75, 6912) found it: smooths both with a 7-point quadratic Savitzky-Golay filter, finds
    /// the peak in the more intense one, and fits the sample against the reference over that peak
    /// (<see cref="ChromatogramCorrelation"/>), optionally shifting one against the other for the
    /// best correlation (deuterium-labeled peptides elute a little earlier).
    /// </summary>
    public class IonCurrentRatioCalculator
    {
        /// <summary>Whether to smooth the chromatograms first (default true)</summary>
        public bool Smooth { get; set; } = true;
        /// <summary>
        /// How far above its background, in units of its noise, a peak must rise to be found
        /// (default 3). The background is the median intensity and the noise the scaled median
        /// absolute deviation from it.
        /// </summary>
        public double MinimumSignalToNoise { get; set; } = 3;
        /// <summary>The most points to shift the reference by either way (default 0)</summary>
        public int MaxShift { get; set; }
        /// <summary>The lowest correlation coefficient that gives a ratio (default 0.5)</summary>
        public double MinimumCorrelation { get; set; } = 0.5;

        /// <summary>
        /// Finds the peak and its ratio. With nearIndex, takes the peak whose apex is nearest that
        /// point (such as the scan of the MS/MS spectrum that identified the peptide); without it,
        /// the most intense peak.
        /// </summary>
        public IonCurrentRatio Calculate(IList<double> sample, IList<double> reference, int? nearIndex = null)
        {
            var sampleValues = Prepare(sample, reference);
            var referenceValues = Prepare(reference, sample);
            var detected = Max(sampleValues) >= Max(referenceValues) ? sampleValues : referenceValues;
            var peak = FindPeak(detected, nearIndex);
            if (peak == null)
            {
                return new IonCurrentRatio(sampleValues, referenceValues, -1, -1, 0, null, null, 0, 0);
            }
            return Correlate(sampleValues, referenceValues, peak.Value.Start, peak.Value.End);
        }

        /// <summary>
        /// The ratio over a peak chosen by the caller, from start to end inclusive.
        /// </summary>
        public IonCurrentRatio CalculateInRange(IList<double> sample, IList<double> reference, int start, int end)
        {
            var sampleValues = Prepare(sample, reference);
            if (start < 0 || end >= sampleValues.Length || start > end)
            {
                throw new ArgumentOutOfRangeException(nameof(start));
            }
            return Correlate(sampleValues, Prepare(reference, sample), start, end);
        }

        /// <summary>
        /// The 7-point quadratic Savitzky-Golay filter: coefficients -2, 3, 6, 7, 6, 3, -2 over 21.
        /// The three points at each end are kept as they are.
        /// </summary>
        public static double[] SmoothSavitzkyGolay(IList<double> values)
        {
            var result = values.ToArray();
            for (int i = 3; i < values.Count - 3; i++)
            {
                result[i] = (-2 * (values[i - 3] + values[i + 3]) + 3 * (values[i - 2] + values[i + 2]) +
                             6 * (values[i - 1] + values[i + 1]) + 7 * values[i]) / 21;
            }
            return result;
        }

        private double[] Prepare(IList<double> values, IList<double> other)
        {
            if (values.Count != other.Count)
            {
                throw new ArgumentException(@"The chromatograms must have the same number of points");
            }
            return Smooth ? SmoothSavitzkyGolay(values) : values.ToArray();
        }

        private IonCurrentRatio Correlate(double[] sample, double[] reference, int start, int end)
        {
            ChromatogramCorrelation best = null;
            int bestShift = 0;
            for (int shift = -MaxShift; shift <= MaxShift; shift++)
            {
                var x = new List<double>();
                var y = new List<double>();
                for (int i = start; i <= end; i++)
                {
                    int j = i + shift;
                    if (j >= 0 && j < reference.Length)
                    {
                        x.Add(reference[j]);
                        y.Add(sample[i]);
                    }
                }
                var fit = ChromatogramCorrelation.Fit(x, y);
                // On a tie, the smaller shift
                if (fit != null && (best == null || fit.CorrelationCoefficient > best.CorrelationCoefficient ||
                                    fit.CorrelationCoefficient == best.CorrelationCoefficient && Math.Abs(shift) < Math.Abs(bestShift)))
                {
                    best = fit;
                    bestShift = shift;
                }
            }
            double? ratio = null;
            if (best != null && best.CorrelationCoefficient >= MinimumCorrelation && best.Slope > 0)
            {
                ratio = best.Slope;
            }
            int referenceStart = Math.Clamp(start + bestShift, 0, reference.Length - 1);
            int referenceEnd = Math.Clamp(end + bestShift, 0, reference.Length - 1);
            return new IonCurrentRatio(sample, reference, start, end, bestShift, best, ratio,
                SignalToNoise(sample, start, end), SignalToNoise(reference, referenceStart, referenceEnd));
        }

        private (int Start, int End)? FindPeak(double[] values, int? nearIndex)
        {
            var (background, noise) = GetBackgroundAndNoise(values);
            if (noise <= 0)
            {
                return null;
            }
            double threshold = background + MinimumSignalToNoise * noise;
            (int Start, int End)? best = null;
            int bestApex = -1;
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] <= threshold)
                {
                    continue;
                }
                int runStart = i;
                int apex = i;
                while (i + 1 < values.Length && values[i + 1] > threshold)
                {
                    i++;
                    if (values[i] > values[apex])
                    {
                        apex = i;
                    }
                }
                bool better = bestApex < 0 || (nearIndex.HasValue
                    ? Math.Abs(apex - nearIndex.Value) < Math.Abs(bestApex - nearIndex.Value)
                    : values[apex] > values[bestApex]);
                if (better)
                {
                    best = (runStart, i);
                    bestApex = apex;
                }
            }
            if (best == null)
            {
                return null;
            }
            // Out from the threshold crossings down to the background, so that the fit sees the
            // background either side of the peak
            int start = best.Value.Start;
            while (start > 0 && values[start - 1] < values[start] && values[start - 1] > background)
            {
                start--;
            }
            int end = best.Value.End;
            while (end < values.Length - 1 && values[end + 1] < values[end] && values[end + 1] > background)
            {
                end++;
            }
            return (start, end);
        }

        private static double SignalToNoise(double[] values, int start, int end)
        {
            var (background, noise) = GetBackgroundAndNoise(values);
            if (noise <= 0)
            {
                return 0;
            }
            double max = double.MinValue;
            for (int i = start; i <= end; i++)
            {
                max = Math.Max(max, values[i]);
            }
            return (max - background) / noise;
        }

        private static (double Background, double Noise) GetBackgroundAndNoise(double[] values)
        {
            if (values.Length == 0)
            {
                return (0, 0);
            }
            double median = Median(values);
            // 1.4826 makes the median absolute deviation the standard deviation of normal noise
            double noise = 1.4826 * Median(values.Select(value => Math.Abs(value - median)).ToArray());
            if (noise <= 0)
            {
                // Mostly the same value (often zero, between scans that saw nothing): call the
                // noise a hundredth of the tallest point's height
                noise = (values.Max() - median) / 100;
            }
            return (median, noise);
        }

        private static double Median(double[] values)
        {
            var sorted = values.OrderBy(value => value).ToArray();
            int middle = sorted.Length / 2;
            return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        }

        private static double Max(double[] values)
        {
            return values.Length == 0 ? 0 : values.Max();
        }
    }
}

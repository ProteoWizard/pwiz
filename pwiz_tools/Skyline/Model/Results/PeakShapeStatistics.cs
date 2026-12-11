using System;
using System.Collections.Generic;
using System.Linq;
using pwiz.Common.SystemUtil;

namespace pwiz.Skyline.Model.Results
{
    public class PeakShapeStatistics
    {
        public static PeakShapeStatistics Calculate(IList<double> times, IList<double> intensities)
        {
            Assume.AreEqual(times.Count, intensities.Count);
            return CalculateFromSpans(times as double[] ?? times.ToArray(),
                intensities as double[] ?? intensities.ToArray());
        }

        public static PeakShapeStatistics CalculateFromTimeIntensities(TimeIntensities timeIntensities, int startIndex,
            int endIndex, float backgroundLevel)
        {
            if (endIndex < startIndex)
            {
                return null;
            }

            int count = endIndex - startIndex + 1;
            // Peaks are usually a few dozen points wide, so their values fit on the stack
            const int maxStackCount = 256;
            Span<double> times = count <= maxStackCount ? stackalloc double[count] : new double[count];
            Span<double> intensities = count <= maxStackCount ? stackalloc double[count] : new double[count];
            var allTimes = timeIntensities.Times.AsSpan().Slice(startIndex, count);
            var allIntensities = timeIntensities.Intensities.AsSpan().Slice(startIndex, count);
            for (int i = 0; i < count; i++)
            {
                times[i] = allTimes[i];
                intensities[i] = Math.Max(0, allIntensities[i] - backgroundLevel);
            }

            return CalculateFromSpans(times, intensities);
        }

        private static PeakShapeStatistics CalculateFromSpans(ReadOnlySpan<double> times, ReadOnlySpan<double> intensities)
        {
            int count = times.Length;
            Assume.AreEqual(count, intensities.Length);
            if (count == 0)
            {
                return null;
            }

            if (count == 1)
            {
                return new PeakShapeStatistics()
                {
                    MeanTime = times[0],
                    MedianTime = times[0],
                    StdDevTime = double.NaN
                };
            }
            double totalArea = 0;
            double totalTimeTimesArea = 0;
            for (int i = 0; i < count - 1; i++)
            {
                var time1 = times[i];
                var time2 = times[i + 1];
                var width = time2 - time1;
                var intensity1 = intensities[i];
                var intensity2 = intensities[i + 1];
                var area = (intensity1 + intensity2) * width / 2;
                if (area <= 0)
                {
                    continue;
                }
                var slope = (intensity2 - intensity1) / width;
                var meanTimeThisSlice = time1 + (intensity1 / 2 + slope * width / 3) * width * width / area; 
                totalTimeTimesArea += meanTimeThisSlice * area;
                totalArea += area;
            }

            var meanTime = totalTimeTimesArea / totalArea;
            double medianTime = FindTimeWithAccumulatedArea(times, intensities, totalArea / 2);
            CalculateMomentTotals(times, intensities, meanTime,
                out double totalVariance, out double totalSkewness, out double totalKurtosis);
            double stdDev = Math.Sqrt(totalVariance / totalArea);
            double skewness = totalSkewness / Math.Pow(stdDev, 3) / totalArea;
            double kurtosis = totalKurtosis / Math.Pow(stdDev, 4) / totalArea - 3;
            return new PeakShapeStatistics
            {
                Area = totalArea,
                MeanTime = meanTime,
                MedianTime = medianTime,
                StdDevTime = stdDev,
                Skewness = skewness,
                Kurtosis = kurtosis
            };
        }

        private PeakShapeStatistics()
        {

        }

        public double Area { get; private set; }
        public double MeanTime { get; private set; }
        public double MedianTime { get; private set; }
        public double StdDevTime { get; private set; }

        public double Skewness
        {
            get; private set;
        }

        public double Kurtosis { get; private set; }

        private static double FindTimeWithAccumulatedArea(ReadOnlySpan<double> times, ReadOnlySpan<double> intensities, double targetArea)
        {
            int count = times.Length;
            Assume.AreEqual(count, intensities.Length);
            if (targetArea <= 0)
            {
                return times[0];
            }
            double accumulatedArea = 0;
            for (int i = 0; i < count - 1; i++)
            {
                var time1 = times[i];
                var time2 = times[i + 1];
                var intensity1 = intensities[i];
                var intensity2 = intensities[i + 1];
                var width = time2 - time1;
                var area = (intensity1 + intensity2) * width / 2;
                if (accumulatedArea + area >= targetArea)
                {
                    var midArea = targetArea - accumulatedArea;
                    double slope = (intensity2 - intensity1) / width;
                    if (slope == 0)
                    {
                        var fraction = midArea / area;
                        return time1 * (1- fraction) + time2 * fraction;
                    }
                    // midArea = x * intensity1 + slope * x * x / 2
                    var x = (-intensity1 + Math.Sqrt(intensity1 * intensity1 + 2 * slope * midArea)) / slope;
                    return time1 + x;
                }

                accumulatedArea += area;
            }

            return double.NaN;
        }

        /// <summary>
        /// Calculates in one pass the intermediate values that determine the variance, skewness and kurtosis:
        /// the integrals of (x - mean)^2, (x - mean)^3 and (x - mean)^4 over the piecewise linear peak.
        /// To turn the totals into the statistics, divide the variance total by the area, the skewness total
        /// by (area * stdDev^3), and the kurtosis total by (area * stdDev^4) and then subtract 3.
        /// The upper end of each segment is the lower end of the next, so each point's powers of its
        /// distance from the mean are computed once and carried to the next segment.
        /// </summary>
        private static void CalculateMomentTotals(ReadOnlySpan<double> times, ReadOnlySpan<double> intensities,
            double mean, out double totalVariance, out double totalSkewness, out double totalKurtosis)
        {
            totalVariance = 0;
            totalSkewness = 0;
            totalKurtosis = 0;
            if (times.Length < 2)
            {
                return;
            }

            double lowerPow3 = Math.Pow(times[0] - mean, 3);
            double lowerPow4 = Math.Pow(times[0] - mean, 4);
            double lowerPow5 = Math.Pow(times[0] - mean, 5);
            for (int i = 0; i < times.Length - 1; i++)
            {
                var time1 = times[i];
                var time2 = times[i + 1];
                var intensity1 = intensities[i];
                var intensity2 = intensities[i + 1];
                var width = time2 - time1;
                var slope = (intensity2 - intensity1) / width;
                double upperPow3 = Math.Pow(time2 - mean, 3);
                double upperPow4 = Math.Pow(time2 - mean, 4);
                double upperPow5 = Math.Pow(time2 - mean, 5);

                // The integral from time1 to time2 of:
                // (x - mean) ^ 2 * (intensity1 + slope * (x - time1)) dx
                var lowerIntegral = lowerPow3 *
                    (slope * (3 * time1 + mean - 4 * time1) + 4 * intensity1) / 12;
                var upperIntegral = upperPow3 *
                    (slope * (3 * time2 + mean - 4 * time1) + 4 * intensity1) / 12;
                totalVariance += upperIntegral - lowerIntegral;

                // (x - mean) ^ 3 * (intensity1 + slope * (x - time1)) dx
                lowerIntegral = lowerPow4 *
                    (slope * (4 * time1 + mean - 5 * time1) + 5 * intensity1) / 20;
                upperIntegral = upperPow4 *
                    (slope * (4 * time2 + mean - 5 * time1) + 5 * intensity1) / 20;
                totalSkewness += upperIntegral - lowerIntegral;

                // (x - mean) ^ 4 * (intensity1 + slope * (x - time1)) dx
                lowerIntegral = lowerPow5 *
                    (slope * (5 * time1 + mean - 6 * time1) + 6 * intensity1) / 30;
                upperIntegral = upperPow5 *
                    (slope * (5 * time2 + mean - 6 * time1) + 6 * intensity1) / 30;
                totalKurtosis += upperIntegral - lowerIntegral;

                lowerPow3 = upperPow3;
                lowerPow4 = upperPow4;
                lowerPow5 = upperPow5;
            }
        }
    }
}

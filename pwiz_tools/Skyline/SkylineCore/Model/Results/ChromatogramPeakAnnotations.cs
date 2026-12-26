/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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
using System.Globalization;
using System.Linq;
using pwiz.Common.Chemistry;
using pwiz.Common.Collections;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// Which peaks of a precursor's transitions the chromatogram graph labels: on the transition with the tallest
    /// integrated peak, that peak, and every other peak found in the group, on the transition that is tallest there.
    /// Each carries its dot-product with the isotope distribution or the library spectrum, when that can be
    /// calculated and, for a peak which was not chosen, is better than the chosen peak's.
    /// </summary>
    public class ChromatogramPeakAnnotations
    {
        private readonly int[] _maxPeakTransitions;
        private readonly float[] _maxPeakHeights;

        /// <param name="settings">The settings of the document</param>
        /// <param name="precursor">The precursor the transitions belong to</param>
        /// <param name="replicateIndex">The replicate of the chromatograms</param>
        /// <param name="fileId">The file of the replicate they were extracted from</param>
        /// <param name="peakCount">The number of peaks found in the group of chromatograms</param>
        /// <param name="transitions">The transition of each curve, the same one for every step of an optimized parameter</param>
        /// <param name="stepCount">The number of steps on each side of the middle one, or 0 when no parameter was optimized</param>
        /// <param name="chromatograms">The chromatogram of each curve, null where there is none</param>
        public ChromatogramPeakAnnotations(SrmSettings settings, TransitionGroupDocNode precursor, int replicateIndex,
            ChromFileInfoId fileId, int peakCount, IList<TransitionDocNode> transitions, int stepCount,
            IList<ChromatogramInfo> chromatograms)
        {
            _maxPeakTransitions = new int[peakCount];
            _maxPeakHeights = Enumerable.Repeat(float.MinValue, peakCount).ToArray();
            BestPeakIndex = -1;
            IsIsotopeDotProduct = settings.TransitionSettings.FullScan.IsEnabledMs && transitions.Any(transition => transition.IsMs1);

            // Find the transition with the maximum peak height for the best peak
            var quantitative = transitions.Select(transition => transition.IsQuantitative(settings)).ToArray();
            bool anyQuantitative = quantitative.Contains(true);
            float maxPeakHeight = float.MinValue;
            for (int i = 0; i < transitions.Count; i++)
            {
                int step = stepCount > 0 ? i - stepCount : 0;
                var chromInfo = transitions[i].GetSafeChromInfo(replicateIndex)
                    .FirstOrDefault(info => ReferenceEquals(info.FileId, fileId) && info.OptimizationStep == step);
                if (chromInfo == null)
                    continue;
                if ((quantitative[i] || !anyQuantitative) && maxPeakHeight < chromInfo.Height)
                {
                    maxPeakHeight = chromInfo.Height;
                    BestPeakIndex = i;
                    BestPeak = chromInfo;
                }
                var peakTimes = RetentionTimeValues.FromTransitionChromInfo(chromInfo);
                if (quantitative[i])
                    QuantitativePeak = RetentionTimeValues.Merge(QuantitativePeak, peakTimes);
                else
                    NonQuantitativePeak = RetentionTimeValues.Merge(NonQuantitativePeak, peakTimes);
            }

            double[][] peakAreas = null;
            if (IsIsotopeDotProduct
                    ? precursor.HasIsotopeDist && transitions.All(transition => transition.IsMs1)
                    : precursor.HasLibInfo)
            {
                peakAreas = Enumerable.Range(0, peakCount).Select(i => new double[transitions.Count]).ToArray();
            }
            for (int i = 0; i < transitions.Count; i++)
            {
                if (chromatograms[i] == null || !quantitative[i])
                    continue;
                for (int j = 0; j < peakCount; j++)
                {
                    var peak = chromatograms[i].GetPeak(j);
                    if (IntersectPeaks(peak, BestPeak))
                        continue;
                    if (peakAreas != null)
                        peakAreas[j][i] = peak.Area;
                    // Keep track of which transition has the max height for each peak
                    if (_maxPeakHeights[j] < peak.Height)
                    {
                        _maxPeakHeights[j] = peak.Height;
                        _maxPeakTransitions[j] = i;
                    }
                }
            }
            if (peakAreas != null)
                CalculateDotProducts(precursor, replicateIndex, fileId, transitions, quantitative, peakAreas);
        }

        private void CalculateDotProducts(TransitionGroupDocNode precursor, int replicateIndex, ChromFileInfoId fileId,
            IList<TransitionDocNode> transitions, bool[] quantitative, double[][] peakAreas)
        {
            int minTransitions = IsIsotopeDotProduct
                ? TransitionGroupDocNode.MIN_DOT_PRODUCT_MS1_TRANSITIONS
                : TransitionGroupDocNode.MIN_DOT_PRODUCT_TRANSITIONS;
            if (transitions.Count < minTransitions)
                return;
            var chromInfo = precursor.GetSafeChromInfo(replicateIndex).FirstOrDefault(info => ReferenceEquals(info.FileId, fileId));
            var bestDotProduct = IsIsotopeDotProduct ? chromInfo?.IsotopeDotProduct : chromInfo?.LibraryDotProduct;
            if (!bestDotProduct.HasValue)
                return;
            BestDotProduct = bestDotProduct.Value;
            var expectedIntensities = new Statistics(transitions.Select((transition, i) =>
                quantitative[i] ? GetExpectedIntensity(transition) : 0));
            for (int i = 0; i < peakAreas.Length; i++)
            {
                double dotProduct = new Statistics(peakAreas[i]).NormalizedContrastAngleSqrt(expectedIntensities);
                // Only show products that are greater than the best peak product,
                // and by enough to be a significant improvement.  Also the library product
                // on the group node is stored as a float, which means the version
                // here calculated as a double can be larger, but really represent
                // the same number.
                if (dotProduct > BestDotProduct && dotProduct > 0.5 && dotProduct - BestDotProduct > 0.05)
                {
                    DotProducts ??= new double[peakAreas.Length];
                    DotProducts[i] = dotProduct;
                }
            }
        }

        private double GetExpectedIntensity(TransitionDocNode transition)
        {
            if (IsIsotopeDotProduct)
                return transition.HasDistInfo ? transition.IsotopeDistInfo.Proportion : 0;
            return transition.HasLibInfo ? transition.LibInfo.Intensity : 0;
        }

        /// <summary>The curve with the tallest integrated peak, or -1 when none was integrated.</summary>
        public int BestPeakIndex { get; }

        /// <summary>The integrated peak of the curve at <see cref="BestPeakIndex"/>.</summary>
        public TransitionChromInfo BestPeak { get; }

        /// <summary>The integrated peak over the quantitative transitions, or null.</summary>
        public RetentionTimeValues QuantitativePeak { get; }

        /// <summary>The integrated peak over the transitions which are not quantitative, or null.</summary>
        public RetentionTimeValues NonQuantitativePeak { get; }

        /// <summary>Whether the dot-products are with the isotope distribution rather than the library spectrum.</summary>
        public bool IsIsotopeDotProduct { get; }

        /// <summary>The dot-product of the integrated peak, or 0 when there is none.</summary>
        public double BestDotProduct { get; private set; }

        /// <summary>The dot-product of each peak whose is better than the integrated peak's, else 0; null when there are none.</summary>
        public double[] DotProducts { get; private set; }

        /// <summary>Whether each of the group's peaks is labeled on the curve.</summary>
        public bool[] GetAnnotationFlags(int curveIndex) => GetAnnotationFlags(curveIndex, _maxPeakTransitions, _maxPeakHeights);

        public static bool[] GetAnnotationFlags(int curveIndex, int[] maxPeakTransitions, float[] maxPeakHeights)
        {
            return maxPeakTransitions.Select((transition, i) => transition == curveIndex && maxPeakHeights[i] > 0).ToArray();
        }

        /// <summary>Whether a peak overlaps the integrated one, by more than the same time for the end of one and the start of the other.</summary>
        public static bool IntersectPeaks(ChromPeak peak, TransitionChromInfo chromInfo)
        {
            if (chromInfo == null)
                return false;
            return Math.Min(chromInfo.EndRetentionTime, peak.EndTime) -
                   Math.Max(chromInfo.StartRetentionTime, peak.StartTime) > 0;
        }

        /// <summary>
        /// The most intense point from the start time up to the end time, where the label of a peak goes, or -1 when
        /// no point there has any intensity.
        /// </summary>
        public static int FindMaxIndex(IList<float> times, IList<float> intensities, double startTime, double endTime)
        {
            int maxIndex = -1;
            double maxIntensity = 0;
            for (int i = 0; i < times.Count && times[i] < endTime; i++)
            {
                if (times[i] >= startTime && intensities[i] > maxIntensity)
                {
                    maxIntensity = intensities[i];
                    maxIndex = i;
                }
            }
            return maxIndex;
        }

        /// <summary>
        /// The label of a peak: its time, then, each on its own line, its mass error, its dot-product when not 0, and
        /// its ion mobility and collision cross section when the user chose to see those.
        /// </summary>
        public static string FormatPeakLabel(double time, float? massError, double dotProduct, bool isIsotopeDotProduct,
            IonMobilityFilter ionMobilityFilter)
        {
            var settings = Settings.Default;
            var lines = new List<string>
            {
                time.ToString(@"F0" + settings.ChromatogramDisplayRTDigits, CultureInfo.CurrentCulture)
            };
            if (massError.HasValue)
                lines.Add(string.Format(@"{0}{1} ppm", massError.Value > 0 ? @"+" : string.Empty, massError.Value));
            if (dotProduct != 0)
                lines.Add(string.Format(@"({0} {1:F02})", isIsotopeDotProduct ? @"idotp" : @"dotp", dotProduct));
            if (ionMobilityFilter.IonMobility.HasValue &&
                ionMobilityFilter.IonMobilityUnits != eIonMobilityUnits.waters_sonar) // SONAR data isn't really ion mobility, it just uses some of the same filter mechanisms
            {
                if (settings.ShowCollisionCrossSection &&
                    ionMobilityFilter.IonMobilityUnits != eIonMobilityUnits.compensation_V) // CCS isn't measurable with FAIMS
                {
                    lines.Add(FormatCollisionCrossSection(ionMobilityFilter));
                }
                if (settings.ShowIonMobility)
                    lines.Add(string.Format(@"IM {0}", FormatIonMobility(ionMobilityFilter)));
            }
            // Separated by \n rather than \r\n, as the graphs expect of a label of several lines
            return string.Join("\n", lines);
        }

        public static string FormatIonMobility(IonMobilityFilter ionMobilityFilter)
        {
            return ionMobilityFilter.IonMobility.HasValue
                ? string.Format(@"{0:F02} {1}",
                    ionMobilityFilter.IonMobility.Mobility,
                    IonMobilityValue.GetUnitsString(ionMobilityFilter.IonMobilityUnits).Replace(@"^2", @"²")) // Make "Vs/cm^2" into "Vs/cm²" to agree with CCS "Å²"
                : @"IM unknown"; // Should never happen
        }

        public static string FormatCollisionCrossSection(IonMobilityFilter ionMobilityFilter)
        {
            return ionMobilityFilter.CollisionalCrossSectionSqA.HasValue
                ? string.Format(@"CCS {0:F02} Å²", ionMobilityFilter.CollisionalCrossSectionSqA.Value)
                : @"CCS unknown"; // Should never happen, except for very old data
        }

        /// <summary>
        /// The part of the chromatogram within a peak, with points at its very start and end, to shade the peak's
        /// area with, or null when there is nothing to shade, as under a derivative.
        /// </summary>
        public static TimeIntensities GetShadedPoints(ChromatogramInfo chromatogram, TransitionChromInfo peak)
        {
            if (chromatogram == null || peak == null || peak.IsEmpty || chromatogram.TransformChrom.IsDerivative())
                return null;
            var points = chromatogram.TimeIntensities.InterpolateTime(peak.StartRetentionTime)
                .InterpolateTime(peak.EndRetentionTime).Truncate(peak.StartRetentionTime, peak.EndRetentionTime);
            return points.NumPoints == 0 ? null : points;
        }

        /// <summary>The level of the background subtracted from the area of a peak, or null when none is.</summary>
        public static float? GetBackgroundLevel(SrmSettings settings, ChromatogramInfo chromatogram, TransitionChromInfo peak)
        {
            return PeakIntegrator.HasBackgroundSubtraction(settings.TransitionSettings.FullScan.AcquisitionMethod,
                chromatogram.TimeIntervals, chromatogram.Source)
                ? chromatogram.GetBackgroundLevel(peak.StartRetentionTime, peak.EndRetentionTime)
                : null;
        }
    }
}

/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

using pwiz.Common.Collections;
using System;
using System.Collections.Generic;
using System.Linq;
using pwiz.Common.Graph;
using pwiz.Common.SystemUtil;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// What a full-scan graph shows of the spectra that <see cref="MsDataFileScanHelper"/> loaded: their peaks
    /// summed across ion mobility, the ranges of their axes, the points of the ion mobility heat map, and the
    /// intensity along ion mobility of each transition extracted from them.
    /// </summary>
    public class FullScanSpectra
    {
        // The m/z range shown around a transition when zoomed to it
        private const double ZOOM_MZ_BELOW = 1.5;
        private const double ZOOM_MZ_ABOVE = 3.5;

        private readonly MsDataFileScanHelper _scanHelper;

        public FullScanSpectra(MsDataFileScanHelper scanHelper)
        {
            _scanHelper = scanHelper;
        }

        /// <summary>
        /// True when the scan was measured at more than one ion mobility.
        /// </summary>
        public bool HasIonMobility
        {
            get
            {
                var spectra = _scanHelper.MsDataSpectra;
                return spectra.Length > 1 || spectra.Length == 1 && spectra[0].IonMobilities != null;
            }
        }

        /// <summary>
        /// True if the transition belongs to the scan currently being displayed: same chromatogram
        /// source and same polarity. The displayed transition list can include co-displayed precursors
        /// of the opposite polarity (e.g. a molecule with both [M+H]+ and [M-H]- precursors), and those
        /// must be ignored everywhere transitions are enumerated for a single scan (issue #4240).
        /// All spectra of the displayed scan share one polarity (ion-mobility filtering only selects an
        /// IM-range subset, never changes polarity), so the scan polarity is simply the first spectrum's.
        /// </summary>
        public bool AppliesToScan(TransitionFullScanInfo transition)
        {
            if (transition.Source != _scanHelper.Source)
            {
                return false;
            }
            var spectra = _scanHelper.MsDataSpectra;
            var negativeScan = spectra?.Length > 0 && spectra[0].NegativeCharge;
            return transition.PrecursorMz.IsNegative == negativeScan;
        }

        /// <summary>
        /// The scan's peaks in m/z order, those at each m/z summed across the ion mobilities shown.
        /// </summary>
        public void GetPeaks(out IList<double> mzs, out IList<double> intensities)
        {
            var spectra = _scanHelper.MsDataSpectra;
            if (spectra.Length == 1 && spectra[0].IonMobilities == null)
            {
                mzs = spectra[0].Mzs;
                intensities = spectra[0].Intensities;
                return;
            }
            SumIonMobilities(out mzs, out intensities);
        }

        private void SumIonMobilities(out IList<double> mzs, out IList<double> intensities)
        {
            mzs = new List<double>();
            intensities = new List<double>();
            var fullScans = _scanHelper.GetFilteredScans(out var ionMobilityFilterMin, out var ionMobilityFilterMax);
            double minMz;
            var indices = new int[fullScans.Length];
            while ((minMz = FindMinMz(fullScans, indices)) < double.MaxValue)
            {
                mzs.Add(minMz);
                intensities.Add(SumIntensities(fullScans, minMz, indices, ionMobilityFilterMin, ionMobilityFilterMax));
            }
        }

        private static double FindMinMz(MsDataSpectrum[] spectra, int[] indices)
        {
            double minMz = double.MaxValue;
            for (int i = 0; i < indices.Length; i++)
            {
                var scan = spectra[i];
                int indexMz = indices[i];
                if (indexMz < scan.Mzs.Length)
                    minMz = Math.Min(minMz, spectra[i].Mzs[indexMz]);
            }
            return minMz;
        }

        private static double SumIntensities(MsDataSpectrum[] spectra, double mz, int[] indices, double ionMobilityFilterMin, double ionMobilityFilterMax)
        {
            double intensity = 0;
            for (int i = 0; i < indices.Length; i++)
            {
                var scan = spectra[i];
                int indexMz;
                // Sometimes spectra have multiple intensities for a given m/z.  Sum all intensities for that m/z
                for (indexMz = indices[i]; indexMz < scan.Mzs.Length && scan.Mzs[indexMz] == mz; indexMz++)
                {
                    if (scan.IonMobilities != null)
                    {
                        if (scan.IonMobilities[indexMz] < ionMobilityFilterMin || scan.IonMobilities[indexMz] > ionMobilityFilterMax)
                        {
                            continue;
                        }
                    }
                    intensity += scan.Intensities[indexMz];
                }
                indices[i] = indexMz;
            }
            return intensity;
        }

        /// <summary>
        /// The highest m/z with a peak and the most intense peak, summed across the ion mobilities shown.
        /// </summary>
        public void GetMaxMzIntensity(out double maxMz, out double maxIntensity)
        {
            SumIonMobilities(out var mzs, out var intensities);
            maxMz = mzs.Count > 0 ? Math.Max(0, mzs[mzs.Count - 1]) : 0;
            maxIntensity = intensities.Count > 0 ? Math.Max(0, intensities.Max()) : 0;
            if (maxMz <= 0)
            {
                // None of the scans have any peaks in them because they measured no ions. Show the
                // m/z range that the instrument was scanning so that the axes still get drawn.
                maxMz = GetMaxScanWindow(_scanHelper.GetFilteredScans(out _, out _));
            }
        }

        /// <summary>
        /// The highest scan window upper limit declared by any of the spectra, or zero if none of
        /// them says what m/z range it was measuring.
        /// </summary>
        private static double GetMaxScanWindow(IEnumerable<MsDataSpectrum> spectra)
        {
            double maxScanWindow = 0;
            foreach (var spectrum in spectra)
            {
                var upperLimit = spectrum.Metadata?.ScanWindowUpperLimit;
                if (upperLimit.HasValue)
                    maxScanWindow = Math.Max(maxScanWindow, upperLimit.Value);
            }
            return maxScanWindow;
        }

        public void GetIonMobilityRange(out double minIonMobility, out double maxIonMobility)
        {
            minIonMobility = double.MaxValue;
            maxIonMobility = 0;
            foreach (var spectrum in _scanHelper.MsDataSpectra)
            {
                var spectrumMinMobility = Math.Abs(spectrum.MinIonMobility ?? spectrum.IonMobility.Mobility ?? 0);
                var spectrumMaxMobility = Math.Abs(spectrum.MaxIonMobility ?? spectrum.IonMobility.Mobility ?? 0);
                if (_scanHelper.IsWatersSonarData)
                {
                    // For Waters SONAR data we transform the fictitious drift dimension (reported as bin number) into what it really is, precursor m/z
                    var bin = (int)spectrumMaxMobility;
                    var sonarBinToPrecursorMz = _scanHelper.ScanProvider.SonarBinToPrecursorMz(bin);
                    Assume.IsTrue(sonarBinToPrecursorMz.HasValue, @"error determining m/z value for SONAR bin #" + bin);
                    spectrumMaxMobility = sonarBinToPrecursorMz.Value;
                    bin = (int)spectrumMinMobility;
                    sonarBinToPrecursorMz = _scanHelper.ScanProvider.SonarBinToPrecursorMz(bin);
                    Assume.IsTrue(sonarBinToPrecursorMz.HasValue, @"error determining m/z value for SONAR bin #" + bin);
                    spectrumMinMobility = sonarBinToPrecursorMz.Value;
                }
                minIonMobility = Math.Min(minIonMobility, spectrumMinMobility);
                maxIonMobility = Math.Max(maxIonMobility, spectrumMaxMobility);
            }
        }

        /// <summary>
        /// The m/z range to show when zoomed to the selected transition.
        /// </summary>
        public void GetTransitionMzRange(out double minMz, out double maxMz)
        {
            var transition = _scanHelper.CurrentTransition;
            double mz = _scanHelper.Source == ChromSource.ms1 ? transition.PrecursorMz : transition.ProductMz;
            minMz = mz - ZOOM_MZ_BELOW;
            maxMz = mz + ZOOM_MZ_ABOVE;
        }

        /// <summary>
        /// The ion mobility range to mark as the one the chromatograms were extracted from. Returns false
        /// when they were not filtered by ion mobility, or not in this type of scan.
        /// </summary>
        public bool TryGetFilterBand(out double minIonMobility, out double maxIonMobility)
        {
            return _scanHelper.GetIonMobilityFilterDisplayRange(out minIonMobility, out maxIonMobility, _scanHelper.Source) &&
                   !double.IsNaN(minIonMobility) && !double.IsNaN(maxIonMobility) &&
                   !double.IsInfinity(minIonMobility) && !double.IsInfinity(maxIonMobility) &&
                   minIonMobility > double.MinValue && maxIonMobility < double.MaxValue &&
                   minIonMobility < maxIonMobility;
        }

        /// <summary>
        /// The ion mobility at the center of the selected transition's filter, or null if it has none. For
        /// SONAR data, whose ion mobility axis is really precursor m/z, it is the precursor's m/z.
        /// </summary>
        public double? FilterCenter
        {
            get
            {
                var transition = _scanHelper.CurrentTransition;
                if (transition == null)
                    return null;
                if (_scanHelper.IsWatersSonarData)
                    return transition.PrecursorMz;
                var filter = transition.IonMobilityInfo;
                return filter != null && filter.HasIonMobilityValue ? filter.IonMobility.Mobility : null;
            }
        }

        /// <summary>
        /// The ion mobility range of the heat map: everything measured, unless it shows only what passes the
        /// filter or is zoomed to the selected transition, and then the filter's range with a margin around it.
        /// </summary>
        public void GetIonMobilityAxisRange(bool filtered, bool zoomed, out double min, out double max)
        {
            GetIonMobilityRange(out var minIonMobility, out var maxIonMobility);
            if (!filtered && !zoomed)
            {
                var margin = 0.1 * (maxIonMobility - minIonMobility);
                min = minIonMobility - margin;
                max = maxIonMobility + margin;
            }
            else if (TryGetFilterBand(out var minFilter, out var maxFilter))
            {
                double range = filtered
                    ? (maxFilter - minFilter) / 2
                    : (maxFilter - minFilter) * 2;
                min = minFilter - range;
                max = maxFilter + range;
            }
            else
            {
                min = 0;
                max = maxIonMobility * 1.1;
            }
        }

        /// <summary>
        /// The intensity at each m/z and ion mobility.
        /// </summary>
        public HeatMapData CreateHeatMapData(string intensityName)
        {
            var isWatersSonarData = _scanHelper.IsWatersSonarData;
            var points = new List<Point3D>(5000);
            foreach (var scan in _scanHelper.MsDataSpectra)
            {
                if (!scan.IonMobility.HasValue && scan.IonMobilities == null)
                    continue;
                for (int j = 0; j < scan.Mzs.Length; j++)
                {
                    double mobilityValue = scan.IonMobilities != null
                        ? scan.IonMobilities[j]
                        : scan.IonMobility.Mobility.Value;
                    if (isWatersSonarData)
                    {
                        // "mobility" value is actually a bin number, convert to scanning quad m/z filter value
                        mobilityValue = _scanHelper.ScanProvider.SonarBinToPrecursorMz((int)mobilityValue) ?? 0;
                        Assume.AreNotEqual(mobilityValue,0, @"unexpected bin number in SONAR data");
                    }
                    points.Add(new Point3D(scan.Mzs[j],  mobilityValue, scan.Intensities[j]));
                }
            }
            return new HeatMapData(points, intensityName);
        }

        /// <summary>
        /// The intensity along ion mobility within the extraction width of each transition that has any.
        /// </summary>
        public List<MobilogramCurve> GetMobilogramCurves(HeatMapData heatMapData)
        {
            // Compute per-transition Y projections for colored curves
            var transitionCurves = new List<MobilogramCurve>();
            var transitions = _scanHelper.ScanProvider.Transitions;
            if (transitions.Length > 0)
            {
                // Build a dictionary of IM -> summed intensity for each transition
                var perTransition = new Dictionary<int, Dictionary<float, double>>();
                // Precompute (low, high, transitionIndex) intervals for matching transitions,
                // sorted by low edge, so we can binary-search instead of scanning every
                // transition for every heatmap point.
                var intervals = new List<(double low, double high, int idx)>();
                for (int t = 0; t < transitions.Length; t++)
                {
                    var tr = transitions[t];
                    if (!AppliesToScan(tr) || !tr.ExtractionWidth.HasValue)
                        continue;
                    double halfWidth = tr.ExtractionWidth.Value / 2;
                    intervals.Add((tr.ProductMz.Value - halfWidth, tr.ProductMz.Value + halfWidth, t));
                    perTransition[t] = new Dictionary<float, double>();
                }

                if (perTransition.Count > 0)
                {
                    intervals.Sort((a, b) => a.low.CompareTo(b.low));
                    var lows = intervals.Select(v => v.low).ToArray();
                    // Any candidate interval has low in (mz - maxWidth, mz]. Binary search
                    // for that small window, then filter by `mz < high`. Typically O(1) per
                    // point after the binary search.
                    double maxWidth = intervals.Max(v => v.high - v.low);

                    foreach (var pt in heatMapData.GetAllPoints())
                    {
                        double mz = pt.Point.X;
                        var im = pt.Point.Y;
                        double intensity = pt.Point.Z;
                        // First index with low > mz - maxWidth (all earlier intervals can't reach mz)
                        int start = Array.BinarySearch(lows, mz - maxWidth);
                        if (start < 0) start = ~start;
                        // Walk while low <= mz, adding matches
                        for (int i = start; i < intervals.Count && intervals[i].low <= mz; i++)
                        {
                            if (mz < intervals[i].high)
                            {
                                var dict = perTransition[intervals[i].idx];
                                if (dict.ContainsKey(im))
                                    dict[im] += intensity;
                                else
                                    dict[im] = intensity;
                            }
                        }
                    }

                    // Build sorted IM grid from summed curve for gap detection
                    var imGrid = heatMapData.PlotY2D.Select(p => p.Key).ToList(); // already sorted

                    foreach (var kvp in perTransition)
                    {
                        if (kvp.Value.Count > 0)
                        {
                            // Build curve with zero-bookends at gaps
                            var sorted = kvp.Value.OrderBy(p => p.Key).ToList();
                            var curve = new List<KeyValuePair<float, double>>();
                            for (int j = 0; j < sorted.Count; j++)
                            {
                                float im = sorted[j].Key;
                                int gridIdx = imGrid.BinarySearch(im);
                                if (gridIdx < 0) gridIdx = ~gridIdx;

                                bool isGap = j == 0 || (gridIdx > 0 &&
                                    !kvp.Value.ContainsKey(imGrid[gridIdx - 1]));
                                if (isGap && gridIdx > 0)
                                    curve.Add(new KeyValuePair<float, double>(imGrid[gridIdx - 1], 0));

                                curve.Add(new KeyValuePair<float, double>(im, sorted[j].Value));

                                bool isEndGap = j == sorted.Count - 1 || (gridIdx < imGrid.Count - 1 &&
                                    !kvp.Value.ContainsKey(imGrid[gridIdx + 1]));
                                if (isEndGap && gridIdx < imGrid.Count - 1)
                                    curve.Add(new KeyValuePair<float, double>(imGrid[gridIdx + 1], 0));
                            }
                            transitionCurves.Add(new MobilogramCurve(transitions[kvp.Key], curve));
                        }
                    }
                }
            }
            return transitionCurves;
        }

        /// <summary>
        /// The mean m/z of the peaks extracted for each of the scan provider's transitions, weighted by intensity.
        /// </summary>
        public double[] GetMeanMzs(IList<double> mzs, IList<double> intensities)
        {
            var transitions = _scanHelper.ScanProvider.Transitions;
            var meanMzs = new double[transitions.Length];
            var accumulators = transitions.ToDictionary(t => ReferenceValue.Of(t.Id),
                t => new IntensityAccumulator(true, ChromExtractor.summed, t.ProductMz));
            var transitionsInScan = transitions.Where(AppliesToScan).ToList();
            for (int i = 0; i < mzs.Count; i++)
            {
                foreach (var transition in transitionsInScan.Where(t => t.MatchMz(mzs[i])))
                    accumulators[transition.Id].AddPoint(mzs[i], intensities[i]);
            }
            for (int i = 0; i < transitions.Length; i++)
                meanMzs[i] = accumulators[transitions[i].Id].MeanMassError;
            return meanMzs;
        }
    }

    /// <summary>
    /// The intensity of a transition at each ion mobility in a scan, in order of ion mobility.
    /// </summary>
    public class MobilogramCurve
    {
        public MobilogramCurve(TransitionFullScanInfo transition, List<KeyValuePair<float, double>> data)
        {
            Transition = transition;
            Data = data;
        }

        public TransitionFullScanInfo Transition { get; }
        public List<KeyValuePair<float, double>> Data { get; }
    }
}

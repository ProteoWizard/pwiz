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
using System.Collections.Generic;
using System.Linq;
using pwiz.Algorithms;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model.Results.Algorithms
{
    /// <summary>
    /// Conversions between Skyline's own chromatogram and peak types and the types of the
    /// pluggable algorithm contract (<see cref="pwiz.Algorithms"/>).
    /// </summary>
    public static class AlgorithmAdapters
    {
        /// <summary>
        /// The number of seconds in a minute: Skyline stores peak areas as intensity x seconds,
        /// the contract reports them as intensity x minutes.
        /// </summary>
        public const double AREA_UNITS_PER_MINUTE = 60;

        /// <summary>
        /// Wraps the points of a <see cref="TimeIntensities"/> as a contract chromatogram without
        /// copying them.
        /// </summary>
        public static Chromatogram ToChromatogram(TimeIntensities timeIntensities, ChromSource chromSource,
            double productMz, string name = null, double? libraryIntensity = null, bool isQuantitative = true)
        {
            return new Chromatogram(timeIntensities.Times, timeIntensities.Intensities,
                ToChromatogramSource(chromSource), productMz, name, timeIntensities.MassErrors, libraryIntensity,
                isQuantitative);
        }

        public static ChromatogramSource ToChromatogramSource(ChromSource chromSource)
        {
            switch (chromSource)
            {
                case ChromSource.fragment:
                    return ChromatogramSource.fragment;
                case ChromSource.sim:
                    return ChromatogramSource.sim;
                case ChromSource.ms1:
                    return ChromatogramSource.ms1;
                default:
                    return ChromatogramSource.unknown;
            }
        }

        public static AcquisitionType ToAcquisitionType(FullScanAcquisitionMethod acquisitionMethod)
        {
            if (Equals(acquisitionMethod, FullScanAcquisitionMethod.DIA))
                return AcquisitionType.dia;
            if (Equals(acquisitionMethod, FullScanAcquisitionMethod.DDA))
                return AcquisitionType.dda;
            if (Equals(acquisitionMethod, FullScanAcquisitionMethod.PRM) ||
                Equals(acquisitionMethod, FullScanAcquisitionMethod.Targeted) ||
                Equals(acquisitionMethod, FullScanAcquisitionMethod.SureQuant))
            {
                return AcquisitionType.prm;
            }
            return AcquisitionType.unknown;
        }

        /// <summary>
        /// Converts an area from the contract (intensity x minutes) to the units of
        /// <see cref="ChromPeak.Area"/> (intensity x seconds).
        /// </summary>
        public static float ToChromPeakArea(double area)
        {
            return (float)(area * AREA_UNITS_PER_MINUTE);
        }

        /// <summary>
        /// Returns the index of the time closest to the given time, as
        /// <see cref="TimeIntensities.IndexOfNearestTime"/> does.
        /// </summary>
        public static int IndexOfNearestTime(IReadOnlyList<float> times, double time)
        {
            float floatTime = (float)time;
            int lo = 0;
            int hi = times.Count;
            // Find the first time that is not less than the given time
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (times[mid] < floatTime)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            if (lo == times.Count || (lo > 0 && times[lo] - floatTime > floatTime - times[lo - 1]))
                lo--;
            return lo;
        }

        /// <summary>
        /// Returns the list as an <see cref="IList{T}"/>, copying only if it is not one already.
        /// </summary>
        public static IList<float> AsList(IReadOnlyList<float> values)
        {
            return values as IList<float> ?? values.ToArray();
        }
    }
}

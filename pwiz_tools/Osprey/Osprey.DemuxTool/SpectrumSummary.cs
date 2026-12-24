/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData.Spectra;

namespace pwiz.Osprey.DemuxTool
{
    /// <summary>
    /// The terms of a spectrum that describe its peaks and its precursor, kept true to a spectrum this program
    /// rewrote: an acquired spectrum's total ion current, base peak and observed m/z range are not those of one of
    /// its demultiplexed parts or of its centroids, and its selected ion is not inside a narrower window.
    /// </summary>
    internal static class SpectrumSummary
    {
        private const double SECONDS_PER_MINUTE = 60;

        /// <summary>
        /// A scan's start time in minutes, whatever unit the file gives it in; one without a unit is taken as minutes,
        /// and a scan without a start time as 0.
        /// </summary>
        public static double StartTimeMinutes(Scan scan)
        {
            var time = scan.CvParam(CVID.MS_scan_start_time);
            if (time.Cvid == CVID.CVID_Unknown || time.Units == CVID.UO_minute || time.Units == CVID.CVID_Unknown)
                return scan.CvParamValueOrDefault(CVID.MS_scan_start_time, 0.0);
            return time.TimeInSeconds() / SECONDS_PER_MINUTE;
        }

        /// <summary>Replaces the spectrum's peaks and the terms that summarize them.</summary>
        public static void SetPeaks(Spectrum spectrum, IReadOnlyList<double> mz, IReadOnlyList<double> intensity, CVID intensityUnits)
        {
            spectrum.SetMZIntensityArrays(mz, intensity, intensityUnits);
            Update(spectrum);
        }

        /// <summary>
        /// Rewrites the total ion current, base peak and observed m/z range from the spectrum's own peaks; a spectrum
        /// without peaks keeps a total ion current of zero and no others, and one without its arrays loses them all.
        /// </summary>
        public static void Update(Spectrum spectrum)
        {
            spectrum.Params.CVParams.RemoveAll(p => p.Cvid == CVID.MS_total_ion_current || p.Cvid == CVID.MS_base_peak_m_z ||
                p.Cvid == CVID.MS_base_peak_intensity || p.Cvid == CVID.MS_lowest_observed_m_z ||
                p.Cvid == CVID.MS_highest_observed_m_z);
            var mzArray = spectrum.GetMZArray();
            var intensityArray = spectrum.GetIntensityArray();
            if (mzArray == null || intensityArray == null)
                return;
            var mz = mzArray.Data;
            var intensity = intensityArray.Data;
            double total = 0, lowest = double.MaxValue, highest = double.MinValue;
            int basePeak = -1;
            for (int i = 0; i < mz.Count; i++)
            {
                total += intensity[i];
                lowest = lowest < mz[i] ? lowest : mz[i];
                highest = highest > mz[i] ? highest : mz[i];
                if (basePeak < 0 || intensity[i] > intensity[basePeak])
                    basePeak = i;
            }
            spectrum.Params.Set(CVID.MS_total_ion_current, total);
            if (basePeak < 0)
                return;
            spectrum.Params.Set(CVID.MS_base_peak_m_z, mz[basePeak], CVID.MS_m_z);
            spectrum.Params.Set(CVID.MS_base_peak_intensity, intensity[basePeak], intensityArray.CvParam(CVID.MS_intensity_array).Units);
            spectrum.Params.Set(CVID.MS_lowest_observed_m_z, lowest, CVID.MS_m_z);
            spectrum.Params.Set(CVID.MS_highest_observed_m_z, highest, CVID.MS_m_z);
        }

        /// <summary>
        /// Sets the spectrum's isolation window, and its selected ion to the window's center, as msconvert's
        /// demultiplexer writes a bin's: the acquired window's center lies outside a bin at its edge. The selected
        /// ion's intensity described the acquired window and is dropped.
        /// </summary>
        public static void SetWindow(Spectrum spectrum, double center, double halfWidth)
        {
            var precursor = spectrum.Precursors[0];
            precursor.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, center, CVID.MS_m_z);
            precursor.IsolationWindow.Set(CVID.MS_isolation_window_lower_offset, halfWidth, CVID.MS_m_z);
            precursor.IsolationWindow.Set(CVID.MS_isolation_window_upper_offset, halfWidth, CVID.MS_m_z);
            foreach (var selected in precursor.SelectedIons)
            {
                selected.Set(CVID.MS_selected_ion_m_z, center, CVID.MS_m_z);
                selected.CVParams.RemoveAll(p => p.Cvid == CVID.MS_peak_intensity);
            }
        }
    }
}

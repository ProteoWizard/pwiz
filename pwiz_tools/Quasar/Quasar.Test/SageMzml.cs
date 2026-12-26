/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Mirrors how Sage (https://github.com/lazear/sage) reads mzML in
 * crates/sage-cloudpath/src/mzml.rs, Copyright (c) 2022 Michael Lazear, MIT License
 * (see Quasar.Search/THIRD-PARTY-NOTICES.txt).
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
using System.Globalization;
using System.Linq;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.Common.Params;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Spectra;
using pwiz.Quasar.Search;
using MsPrecursor = Pwiz.Data.MsData.Spectra.Precursor;
using Precursor = pwiz.Quasar.Search.Precursor;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Reads mzML through pwiz-sharp into Quasar Search's <see cref="RawSpectrum"/>, the way Sage's
    /// own mzML parser fills it: values parsed from the cvParam text as f32, the precursor m/z
    /// from the isolation target overridden by the last non-zero selected ion m/z, the last
    /// charge state given, isolation offsets carried over from earlier spectra when a spectrum
    /// has none, and a spectrum whose total ion current is 0 skipped. pwiz-sharp's MSData is
    /// used rather than ProteowizardWrapper's MsDataFileImpl, which does not report precursor
    /// charge states. Shared with the Quasar Search command-line harness (linked source).
    /// </summary>
    public static class SageMzml
    {
        /// <summary>The selected ion's userParam with Quasar's precursor tier.</summary>
        public const string TIER_PARAM = @"quasar precursor tier";

        public static List<RawSpectrum> Read(string path, int fileId = 0)
        {
            var spectra = new List<RawSpectrum>();
            using var msData = new MSData();
            ReaderList.Default.Read(path, msData);
            var list = msData.Run.SpectrumList;
            if (list == null)
                return spectra;

            // Sage never resets these between spectra.
            float? isoWindowLo = null, isoWindowHi = null;
            for (int i = 0; i < list.Count; i++)
            {
                var spectrum = list.GetSpectrum(i, true);
                var tic = spectrum.CvParam(CVID.MS_total_ion_current);
                if (!tic.IsEmpty && ParseFloat(tic) == 0.0f)
                    continue;

                var raw = new RawSpectrum
                {
                    FileId = fileId,
                    Id = spectrum.Id,
                    MsLevel = spectrum.HasCVParam(CVID.MS_ms_level) ? int.Parse(spectrum.CvParam(CVID.MS_ms_level).Value, CultureInfo.InvariantCulture) : 0,
                    Representation = spectrum.HasCVParam(CVID.MS_centroid_spectrum) ? Representation.centroid : Representation.profile
                };
                ReadScans(spectrum, raw);
                foreach (var precursor in spectrum.Precursors)
                {
                    var sagePrecursor = ReadPrecursor(precursor, ref isoWindowLo, ref isoWindowHi);
                    if (sagePrecursor != null)
                        raw.Precursors.Add(sagePrecursor);
                }

                var mz = spectrum.GetMZArray();
                var intensity = spectrum.GetIntensityArray();
                if (mz != null && intensity != null)
                {
                    raw.Mz = mz.Data.Select(v => (float)v).ToArray();
                    raw.Intensity = intensity.Data.Select(v => (float)v).ToArray();
                }

                spectra.Add(raw);
            }

            return spectra;
        }

        private static void ReadScans(Spectrum spectrum, RawSpectrum raw)
        {
            foreach (var scan in spectrum.ScanList.Scans)
            {
                var startTime = scan.CvParam(CVID.MS_scan_start_time);
                if (!startTime.IsEmpty)
                {
                    float time = ParseFloat(startTime);
                    raw.ScanStartTime = startTime.Units == CVID.UO_second ? time / 60.0f : time;
                }

                var injectionTime = scan.CvParam(CVID.MS_ion_injection_time);
                if (!injectionTime.IsEmpty)
                    raw.IonInjectionTime = ParseFloat(injectionTime);
            }
        }

        private static Precursor ReadPrecursor(MsPrecursor precursor, ref float? isoWindowLo,
            ref float? isoWindowHi)
        {
            var result = new Precursor();
            var window = precursor.IsolationWindow;
            var target = window.CvParam(CVID.MS_isolation_window_target_m_z);
            if (!target.IsEmpty)
                result.Mz = ParseFloat(target);
            var lower = window.CvParam(CVID.MS_isolation_window_lower_offset);
            if (!lower.IsEmpty)
                isoWindowLo = ParseFloat(lower);
            var upper = window.CvParam(CVID.MS_isolation_window_upper_offset);
            if (!upper.IsEmpty)
                isoWindowHi = ParseFloat(upper);

            foreach (var ion in precursor.SelectedIons)
            {
                var charge = ion.CvParam(CVID.MS_charge_state);
                if (!charge.IsEmpty)
                    result.Charge = int.Parse(charge.Value, CultureInfo.InvariantCulture);
                var selectedMz = ion.CvParam(CVID.MS_selected_ion_m_z);
                if (!selectedMz.IsEmpty && ParseFloat(selectedMz) != 0.0f)
                    result.Mz = ParseFloat(selectedMz);
                var intensity = ion.CvParam(CVID.MS_peak_intensity);
                if (!intensity.IsEmpty)
                    result.Intensity = ParseFloat(intensity);
                var mobility = ion.CvParam(CVID.MS_inverse_reduced_ion_mobility);
                if (!mobility.IsEmpty)
                    result.InverseIonMobility = ParseFloat(mobility);
                // Not in Sage: the tier Quasar gives each precursor candidate.
                string tier = ion.UserParam(TIER_PARAM).Value;
                if (!string.IsNullOrEmpty(tier))
                    result.Tier = int.Parse(tier, CultureInfo.InvariantCulture);
            }

            if (result.Mz == 0.0f)
                return null;
            if (isoWindowLo.HasValue && isoWindowHi.HasValue)
                result.IsolationWindow = Tolerance.Da(-isoWindowLo.Value, isoWindowHi.Value);
            return result;
        }

        /// <summary>The cvParam text as f32, as Rust's str::parse::&lt;f32&gt; reads it (correctly rounded).</summary>
        private static float ParseFloat(CVParam param)
        {
            return float.Parse(param.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}

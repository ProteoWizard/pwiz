/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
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
using System.Linq;
using pwiz.Osprey.Chromatography;
using pwiz.Osprey.Core;
using pwiz.Osprey.Scoring;
using pwiz.Quasar.IO;

namespace pwiz.Quasar.Rescoring
{
    /// <summary>
    /// The run's raw spectra as Osprey's scoring takes them, from the spectra Quasar already holds
    /// (<see cref="RunReader"/> reads a run as Osprey does: vendor centroiding, SIM scans as
    /// spectra), so the raw file is not read again. One isolation window's MS2 spectra are handed
    /// out at a time, m/z-calibrated into fresh arrays, keyed as Osprey keys windows
    /// (<c>round(center * 10)</c>).
    /// </summary>
    public sealed class ResidentSpectra : IWindowSpectraProvider
    {
        private readonly Dictionary<int, List<Spectrum>> _byWindow = new Dictionary<int, List<Spectrum>>();
        private readonly double[] _ms2Rts;

        public ResidentSpectra(RunData run)
        {
            var rts = new List<double>();
            var windows = new List<IsolationWindow>();
            foreach (var window in run.Windows)
            {
                var isolation = new IsolationWindow(window.Target, window.LowerOffset, window.UpperOffset);
                int key = WindowKey(isolation);
                if (!_byWindow.TryGetValue(key, out var list))
                {
                    list = new List<Spectrum>(window.Scans.Count);
                    _byWindow.Add(key, list);
                    windows.Add(isolation);
                }
                foreach (var scan in window.Scans)
                {
                    list.Add(new Spectrum
                    {
                        ScanNumber = (uint)(scan.Header.Index + 1),
                        RetentionTime = scan.Header.RetentionTime,
                        PrecursorMz = window.Target,
                        IsolationWindow = isolation,
                        Mzs = scan.Mz,
                        Intensities = ToFloat(scan.Intensity)
                    });
                    rts.Add(scan.Header.RetentionTime);
                }
            }
            Windows = windows.OrderBy(w => w.Center).ToList();
            _ms2Rts = rts.ToArray();
            Ms1 = run.Ms1.Select(s => new MS1Spectrum
            {
                ScanNumber = (uint)(s.Header.Index + 1),
                RetentionTime = s.Header.RetentionTime,
                Mzs = s.Mz,
                Intensities = ToFloat(s.Intensity)
            }).OrderBy(s => s.RetentionTime).ToList();
        }

        /// <summary>The isolation windows, by center.</summary>
        public List<IsolationWindow> Windows { get; }

        /// <summary>The MS1 spectra, by retention time.</summary>
        public List<MS1Spectrum> Ms1 { get; }

        /// <summary>The MS2 calibration applied to the windows handed out; uncalibrated until set.</summary>
        public MzCalibrationResult Ms2Calibration { get; set; } = MzCalibrationResult.Uncalibrated();

        public IReadOnlyList<double> Ms2RetentionTimes => _ms2Rts;

        public int Ms2Count => _ms2Rts.Length;

        public static int WindowKey(IsolationWindow window)
        {
            return (int)Math.Round(window.Center * 10.0);
        }

        /// <summary>The window's spectra, uncalibrated, as held (not to be changed).</summary>
        public List<Spectrum> RawWindow(int windowKey)
        {
            return _byWindow.TryGetValue(windowKey, out var list) ? list : new List<Spectrum>();
        }

        public List<Spectrum> GetCalibratedWindow(int windowKey)
        {
            var result = new List<Spectrum>();
            if (!_byWindow.TryGetValue(windowKey, out var list))
                return result;
            bool calibrated = Ms2Calibration.Calibrated;
            foreach (var spectrum in list)
            {
                var mzs = spectrum.Mzs;
                if (calibrated)
                {
                    mzs = new double[mzs.Length];
                    for (int i = 0; i < mzs.Length; i++)
                        mzs[i] = MzCalibration.ApplyCalibration(spectrum.Mzs[i], Ms2Calibration);
                }
                result.Add(new Spectrum
                {
                    ScanNumber = spectrum.ScanNumber,
                    RetentionTime = spectrum.RetentionTime,
                    PrecursorMz = spectrum.PrecursorMz,
                    IsolationWindow = spectrum.IsolationWindow,
                    Mzs = mzs,
                    Intensities = spectrum.Intensities
                });
            }
            return result;
        }

        private static float[] ToFloat(double[] values)
        {
            var result = new float[values.Length];
            for (int i = 0; i < values.Length; i++)
                result[i] = (float)values[i];
            return result;
        }
    }
}

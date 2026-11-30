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

namespace pwiz.Quasar.Rescoring
{
    /// <summary>
    /// The RT and m/z calibration Osprey's coelution scoring needs, built from Quasar's own data
    /// because Osprey's <c>Calibrator</c> is internal to Osprey.Tasks. The calibration peptides are
    /// the pairs that win a target-decoy competition on their best index-step hyperscore at 1% q
    /// (label-symmetric, as the selection is; it gates only the calibration, never the library):
    /// each gives its predicted RT against the apex of its best pseudo-spectrum for the LOESS
    /// (<see cref="RTCalibrator"/> with Osprey's bandwidth), and at that apex its top 6 predicted
    /// fragments' ppm errors in the nearest raw MS2 scan and its precursor's M+0 error in the
    /// nearest MS1 scan, as Osprey's calibrator collects them, for
    /// <see cref="MzCalibration.CalculateMzCalibration"/>.
    /// </summary>
    public sealed class RescoreCalibration
    {
        /// <summary>The competition q a calibration peptide passes.</summary>
        public const double CALIBRATION_Q = 0.01;

        /// <summary>At most this many calibration peptides (best hyperscore first) enter the fits.</summary>
        public const int MAX_POINTS = 20000;

        /// <summary>Fewer points than this fit a line rather than the LOESS.</summary>
        public const int MIN_LOESS_POINTS = 200;

        /// <summary>Fewer points than this give no RT calibration.</summary>
        public const int MIN_POINTS = 5;

        private const double TOLERANCE_PPM = 20.0;

        public RTCalibration RtCalibration { get; private set; }
        public MzCalibrationResult Ms2Calibration { get; private set; } = MzCalibrationResult.Uncalibrated();
        public MzCalibrationResult Ms1Calibration { get; private set; } = MzCalibrationResult.Uncalibrated();

        /// <summary>The first-pass RT MAD, when the calibration came from an Osprey calibration file.</summary>
        public double? OriginalRtMad { get; private set; }

        public int Points { get; private set; }

        /// <summary>The pairs (indices) the calibration was fit on, best hyperscore first; empty for a calibration file.</summary>
        public IReadOnlyList<int> CalibrationPairs { get; private set; } = Array.Empty<int>();
        public string Source { get; private set; }

        /// <summary>
        /// The calibration from <paramref name="pairs"/> (with each pair's target library entry in
        /// <paramref name="targets"/>, by pair index) and the raw spectra.
        /// </summary>
        public static RescoreCalibration FromCandidates(IReadOnlyList<RescorePair> pairs, IReadOnlyList<LibraryEntry> targets,
            ResidentSpectra spectra, OspreyConfig config)
        {
            var result = new RescoreCalibration { Source = @"quasar" };
            var order = Enumerable.Range(0, pairs.Count).Where(i => targets[i] != null && pairs[i].Bounds.Count > 0)
                .OrderByDescending(i => pairs[i].BestHyperscore).ThenBy(i => i).ToList();
            // Target-decoy competition by the pair's best hit; q is the running decoys over targets, made monotone.
            var q = new double[order.Count];
            int targetWins = 0, decoyWins = 0;
            for (int k = 0; k < order.Count; k++)
            {
                if (pairs[order[k]].Hits[0].Decoy)
                    decoyWins++;
                else
                    targetWins++;
                q[k] = targetWins > 0 ? (double)decoyWins / targetWins : 1.0;
            }
            for (int k = order.Count - 2; k >= 0; k--)
                q[k] = Math.Min(q[k], q[k + 1]);
            var chosen = new List<int>();
            for (int k = 0; k < order.Count && chosen.Count < MAX_POINTS; k++)
            {
                if (q[k] <= CALIBRATION_Q && !pairs[order[k]].Hits[0].Decoy)
                    chosen.Add(order[k]);
            }
            result.Points = chosen.Count;
            result.CalibrationPairs = chosen;
            if (chosen.Count >= MIN_POINTS)
            {
                var libraryRts = chosen.Select(i => targets[i].RetentionTime).ToArray();
                var measuredRts = chosen.Select(i => pairs[i].Bounds[0].Apex).ToArray();
                bool linear = chosen.Count < MIN_LOESS_POINTS;
                var calibrator = new RTCalibrator(new RTCalibratorConfig
                {
                    Bandwidth = config.RtCalibration.LoessBandwidth,
                    Degree = 1,
                    MinPoints = Math.Min(20, chosen.Count),
                    RobustnessIterations = 2,
                    OutlierRetention = 0.8,
                    LinearFit = linear
                });
                result.RtCalibration = calibrator.Fit(libraryRts, measuredRts);
            }

            var qc = new MzQCData(ToleranceUnit.Ppm);
            var tolerance = new FragmentToleranceConfig { Tolerance = TOLERANCE_PPM, Unit = ToleranceUnit.Ppm };
            foreach (int i in chosen)
            {
                var entry = targets[i];
                double apex = pairs[i].Bounds[0].Apex;
                var scan = NearestMs2(spectra, entry.PrecursorMz, apex);
                if (scan != null)
                {
                    foreach (int f in TopFragmentExtractor.SelectTopFragmentIndices(entry.Fragments, TopFragmentExtractor.CAL_TOP_N_FRAGMENTS))
                    {
                        double mz = entry.Fragments[f].Mz;
                        double tolDa = tolerance.ToleranceDa(mz);
                        int peak = TopFragmentExtractor.FindClosestPeakInWindow(scan, mz, mz - tolDa, mz + tolDa);
                        if (peak >= 0)
                            qc.AddMs2Error(tolerance.MassError(mz, scan.Mzs[peak]));
                    }
                }
                var ms1 = MS1Spectrum.FindNearest(spectra.Ms1, apex);
                if (ms1 != null)
                {
                    var envelope = IsotopeEnvelope.Extract(ms1, entry.PrecursorMz, Math.Max(1, (int)entry.Charge), 10.0);
                    if (envelope.HasM0)
                        qc.AddMs1Error(tolerance.MassError(entry.PrecursorMz, envelope.M0ObservedMz.Value));
                }
            }
            MzCalibration.CalculateMzCalibration(qc, out var ms1Calibration, out var ms2Calibration);
            result.Ms1Calibration = ms1Calibration;
            result.Ms2Calibration = ms2Calibration;
            return result;
        }

        /// <summary>No calibration: library RT as it is, m/z uncorrected at the configured tolerance.</summary>
        public static RescoreCalibration Uncalibrated()
        {
            return new RescoreCalibration { Source = @"none" };
        }

        /// <summary>The calibration of an Osprey calibration file (<c>.calibration.json</c>), to check against Osprey's own.</summary>
        public static RescoreCalibration FromOspreyFile(string path)
        {
            var parameters = CalibrationIO.LoadCalibration(path);
            var result = new RescoreCalibration { Source = path };
            var rt = parameters.RtCalibration;
            if (rt?.ModelParams != null)
            {
                result.RtCalibration = RTCalibration.FromModelParams(rt.ModelParams.LibraryRts, rt.ModelParams.FittedRts,
                    rt.ModelParams.AbsResiduals, rt.ResidualSD);
                result.OriginalRtMad = rt.MAD;
                result.Points = rt.NPoints;
            }
            if (parameters.Ms2Calibration != null)
                result.Ms2Calibration = parameters.Ms2Calibration.ToResult();
            if (parameters.Ms1Calibration != null)
                result.Ms1Calibration = parameters.Ms1Calibration.ToResult();
            return result;
        }

        /// <summary>The MS2 scan nearest <paramref name="rt"/> in the window holding <paramref name="precursorMz"/>.</summary>
        private static Spectrum NearestMs2(ResidentSpectra spectra, double precursorMz, double rt)
        {
            foreach (var window in spectra.Windows)
            {
                if (!window.Contains(precursorMz))
                    continue;
                Spectrum best = null;
                foreach (var spectrum in spectra.RawWindow(ResidentSpectra.WindowKey(window)))
                {
                    if (best == null || Math.Abs(spectrum.RetentionTime - rt) < Math.Abs(best.RetentionTime - rt))
                        best = spectrum;
                }
                return best;
            }
            return null;
        }
    }
}

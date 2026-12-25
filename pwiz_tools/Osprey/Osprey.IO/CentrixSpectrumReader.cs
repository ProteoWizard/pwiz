/*
 * Original author: Mike MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
 *
 * Based on osprey (https://github.com/MacCossLab/osprey)
 *   by Michael J. MacCoss, MacCoss Lab, Department of Genome Sciences, UW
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
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Centroid;
using pwiz.ProteowizardWrapper;

namespace pwiz.Osprey.IO
{
    /// <summary>
    /// The reads of one spectrum file for <c>--centroid centrix</c>: which spectra Centrix centroids and which keep the
    /// vendor's centroids, decided for each spectrum from the analyzer that acquired it, as a tribrid can acquire MS2 in
    /// its Orbitrap and its ion trap in one run.
    /// <list type="bullet">
    /// <item>The file is opened for profile or for the vendor's centroids an MS level at a time
    /// (<see cref="IsVendorCentroided"/>, from spectra sampled across the run).</item>
    /// <item>A spectrum that needs the other is read from the file opened a second time (<see cref="Read"/>).</item>
    /// <item>The peak sigma and point spacing of each level come only from spectra Centrix centroids
    /// (<see cref="Calibrate"/>).</item>
    /// </list>
    /// </summary>
    internal sealed class CentrixSpectrumReader : IDisposable
    {
        // Spectra whose analyzers are read to choose how the file is opened: this many blocks across the run, each long
        // enough to hold a cycle.
        private const int PROBE_BLOCKS = 10;
        private const int PROBE_BLOCK_SPECTRA = 200;
        private const string ANALYZER_ION_TRAP = @"ion trap";
        private const string UNKNOWN_ANALYZER = @"?";

        // Analyzers an ion trap may feed: the spectrum is theirs.
        private static readonly string[] OTHER_ANALYZERS = { @"orbitrap", @"asymmetric track", @"time-of-flight", @"cyclotron" };

        private readonly string _path;
        private readonly CentroidingOptions _centroiding;
        private readonly bool _isVendorFormat;
        private readonly bool[] _vendorCentroided = new bool[3];     // by MS level, how the caller opens the file
        private readonly int[] _centrixSpectra = new int[3];         // by MS level, the spectra read
        private readonly int[] _vendorSpectra = new int[3];
        private readonly double[] _sigma = { double.NaN, double.NaN, double.NaN };
        private CentrixCentroider[] _centroiders;
        private MsDataFileImpl _other;                               // opened when needed, each level the other way

        public CentrixSpectrumReader(string path, CentroidingOptions centroiding)
        {
            _path = path;
            _centroiding = centroiding;
            _isVendorFormat = SpectrumFileReader.IsVendorFormat(path);
            var isFitted = new bool[3];
            var isNotFitted = new bool[3];
            using (var msData = new MsDataFileImpl(path, simAsSpectra: true, combineIonMobilitySpectra: false))
            {
                int count = msData.SpectrumCount;
                for (int block = 0; block < PROBE_BLOCKS; block++)
                {
                    int start = (int)((long)count * block / PROBE_BLOCKS), next = (int)((long)count * (block + 1) / PROBE_BLOCKS);
                    for (int i = start; i < Math.Min(next, start + PROBE_BLOCK_SPECTRA); i++)
                    {
                        var metadata = msData.GetSpectrumMetadata(i);
                        if (metadata == null || metadata.MsLevel < 1 || metadata.MsLevel > 2)
                            continue;
                        (Fits(metadata.Analyzer) ? isFitted : isNotFitted)[metadata.MsLevel] = true;
                    }
                }
            }
            for (int level = 1; level <= 2; level++)
                _vendorCentroided[level] = isNotFitted[level] && !isFitted[level];
        }

        /// <summary>The threads to centroid with.</summary>
        public int Threads
        {
            get { return _centroiding.Threads; }
        }

        /// <summary>
        /// Whether the vendor's centroids are read for an MS level: none of the spectra sampled is Centrix's to centroid.
        /// </summary>
        public bool IsVendorCentroided(int msLevel)
        {
            return _vendorCentroided[msLevel];
        }

        /// <summary>The spectra read, by MS level, that keep the vendor's centroids; no entry for a level that has none.</summary>
        public IReadOnlyDictionary<int, int> VendorCentroidedSpectra
        {
            get { return new[] { 1, 2 }.Where(level => _vendorSpectra[level] > 0).ToDictionary(level => level, level => _vendorSpectra[level]); }
        }

        /// <summary>The peak sigma, Th, a level was centroided with; NaN when Centrix centroided none of it.</summary>
        public double SigmaOf(int msLevel)
        {
            return _vendorSpectra[msLevel] > 0 && _centrixSpectra[msLevel] == 0 ? double.NaN : _sigma[msLevel];
        }

        /// <summary>
        /// Whether Centrix fits the profile of an analyzer, given its PSI-MS term names: only an ion trap's, whose peaks
        /// have one width on points of one spacing. An Orbitrap's or FT-ICR's widen with m/z, and a time-of-flight's or
        /// Astral's points are not uniform in it. False for an analyzer the file does not name.
        /// </summary>
        public static bool Fits(string analyzerNames)
        {
            return analyzerNames != null &&
                   analyzerNames.IndexOf(ANALYZER_ION_TRAP, StringComparison.OrdinalIgnoreCase) >= 0 &&
                   OTHER_ANALYZERS.All(other => analyzerNames.IndexOf(other, StringComparison.OrdinalIgnoreCase) < 0);
        }

        /// <summary>
        /// Makes the centroider of each MS level: a linear ion trap scans MS1 and MS2 at their own rates, so each has its
        /// own peak sigma and point spacing, taken from profile spectra sampled evenly across the run, up to
        /// <see cref="CentrixSigmaCalibrator.SAMPLE_SPECTRA"/> of them (<see cref="CentrixSigmaCalibrator"/>,
        /// <see cref="CentrixCalibration"/>). A sigma given is used as it is.
        /// </summary>
        public void Calibrate(MsDataFileImpl msData)
        {
            var calibrator = new CentrixSigmaCalibrator();
            calibrator.Sample(msData.SpectrumCount, !_vendorCentroided[1], !_vendorCentroided[2], i =>
            {
                var spectrum = msData.GetSpectrum(i);
                if (spectrum != null && !spectrum.Centroided && spectrum.Level >= 1 && spectrum.Mzs != null &&
                    spectrum.Intensities != null && IsFitted(spectrum))
                {
                    calibrator.Add(spectrum.Level, spectrum.Mzs, spectrum.Intensities);
                }
            });
            _centroiders = new CentrixCentroider[3];
            for (int level = 1; level <= 2; level++)
            {
                var parameters = (level == 1 ? _centroiding.Ms1 : _centroiding.Ms2).Copy();
                if (!(parameters.SigmaTh > 0))
                    parameters.SigmaTh = calibrator.Sigma(level);
                parameters.RunSpacingTh = calibrator.Spacing(level);
                _sigma[level] = parameters.SigmaTh;
                _centroiders[level] = new CentrixCentroider(parameters);
            }
        }

        /// <summary>
        /// A spectrum as Centrix or the search takes it: the profile of one Centrix fits, the vendor's centroids of any
        /// other. An mzML file has no vendor to ask, so there the profile of any other is refused. Not thread-safe.
        /// </summary>
        public MsDataSpectrum Read(MsDataFileImpl msData, int index)
        {
            var spectrum = msData.GetSpectrum(index);
            if (spectrum == null || spectrum.Level < 1 || spectrum.Level > 2)
                return spectrum;
            bool isFitted = IsFitted(spectrum);
            (isFitted ? _centrixSpectra : _vendorSpectra)[spectrum.Level]++;
            if (_isVendorFormat && isFitted == _vendorCentroided[spectrum.Level])
            {
                _other ??= new MsDataFileImpl(_path, simAsSpectra: true, requireVendorCentroidedMS1: !_vendorCentroided[1],
                    requireVendorCentroidedMS2: !_vendorCentroided[2], combineIonMobilitySpectra: false);
                return _other.GetSpectrum(index);
            }
            if (!isFitted && !spectrum.Centroided && spectrum.Mzs?.Length > 0)
            {
                throw new UserMessageException(string.Format(
                    OspreyIOResources.SpectrumFileReader_LoadAllSpectra_Cannot_centroid_the_MS_0__profile_spectra_of___1___with_Centrix_,
                    spectrum.Level, _path, SpectrumFileReader.CMD_MSCONVERT_PEAK_PICKING,
                    string.IsNullOrEmpty(spectrum.Metadata?.Analyzer) ? UNKNOWN_ANALYZER : spectrum.Metadata.Analyzer));
            }
            return spectrum;
        }

        /// <summary>
        /// A profile spectrum's peaks replaced by its Centrix centroids, and the spectrum marked centroided; any other
        /// spectrum unchanged. The centroids' intensities are their peaks' summed intensities, about 3.4 times the
        /// height a Stellar vendor centroid reports, so absolute intensities differ between the two modes. Thread-safe.
        /// </summary>
        public void Centroid(MsDataSpectrum spectrum)
        {
            // A spectrum with a non-finite m/z is left as read, for SpectrumBuilder to refuse (EnsureSorted).
            if (spectrum == null || spectrum.Centroided || spectrum.Level < 1 || spectrum.Mzs == null ||
                spectrum.Intensities == null || spectrum.Intensities.Length != spectrum.Mzs.Length ||
                !Array.TrueForAll(spectrum.Mzs, double.IsFinite))
            {
                return;
            }
            var centroids = _centroiders[Math.Min(spectrum.Level, 2)].Centroid(spectrum.Mzs, spectrum.Intensities);
            spectrum.SetArrays(centroids.Select(c => c.Mz).ToArray(), centroids.Select(c => c.Intensity).ToArray());
            spectrum.Centroided = true;
        }

        public void Dispose()
        {
            _other?.Dispose();
        }

        /// <summary>Whether Centrix fits a spectrum; one without metadata (no start time) as the most of its MS level.</summary>
        private bool IsFitted(MsDataSpectrum spectrum)
        {
            return spectrum.Metadata != null ? Fits(spectrum.Metadata.Analyzer) : !_vendorCentroided[Math.Min(spectrum.Level, 2)];
        }
    }
}

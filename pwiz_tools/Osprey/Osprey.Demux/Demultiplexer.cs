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
using pwiz.Osprey.Core;

namespace pwiz.Osprey.Demux
{
    /// <summary>
    /// Entry point: demultiplexes a run's MS2 spectra to the narrowest bins its isolation
    /// scheme supports.
    /// </summary>
    public static class Demultiplexer
    {
        /// <summary>
        /// Demultiplexes MS2 spectra given in acquisition order. A non-overlapping scheme is
        /// returned unchanged, as the same spectrum objects. <paramref name="acquisitions"/>,
        /// one per spectrum, give the weighted engine each spectrum's fill time and ion response
        /// (<see cref="DemuxParams.IonsFromFillTime"/>); null when they are not known. Full-range MS2 scans acquired beside
        /// the staggered windows are no part of the stagger: they are returned unchanged, in their place, and are not
        /// among the spectra the result's scheme indexes.
        /// </summary>
        public static DemuxResult Demultiplex(IReadOnlyList<Spectrum> ms2Spectra, DemuxParams parameters,
            IReadOnlyList<SpectrumAcquisition> acquisitions = null)
        {
            if (ms2Spectra == null)
                throw new ArgumentNullException(nameof(ms2Spectra));
            if (parameters == null)
                throw new ArgumentNullException(nameof(parameters));

            var fullRange = DemuxSchemeDetector.FindFullRangeWindows(ms2Spectra.Select(s => s.IsolationWindow).ToArray());
            if (fullRange.Any(isFullRange => isFullRange))
                return DemultiplexBesideFullRange(ms2Spectra, fullRange, parameters, acquisitions);

            var scheme = DetectScheme(ms2Spectra, parameters.MinimumBinWidth);
            if (scheme.Kind == DemuxSchemeKind.non_overlapping)
            {
                var statistics = new DemuxStatistics
                {
                    SpectraIn = ms2Spectra.Count,
                    SpectraOut = ms2Spectra.Count,
                };
                return new DemuxResult(scheme, ms2Spectra, statistics);
            }
            return parameters.Engine == DemuxEngine.msconvert
                ? new OverlapDemultiplexer(scheme, ms2Spectra, parameters).Run()
                : WeightedDemultiplexer.Run(ms2Spectra, parameters, acquisitions);
        }

        /// <summary>
        /// Detects the isolation scheme of MS2 spectra given in acquisition order.
        /// </summary>
        public static DemuxScheme DetectScheme(IReadOnlyList<Spectrum> ms2Spectra,
            double minimumBinWidth = DemuxSchemeDetector.DEFAULT_MINIMUM_BIN_WIDTH)
        {
            var windows = new IsolationWindow[ms2Spectra.Count];
            for (int i = 0; i < windows.Length; i++)
                windows[i] = ms2Spectra[i].IsolationWindow;
            return DemuxSchemeDetector.Detect(windows, minimumBinWidth);
        }

        /// <summary>
        /// Demultiplexes the spectra that are not full-range scans, and puts the full-range scans back in their place.
        /// </summary>
        private static DemuxResult DemultiplexBesideFullRange(IReadOnlyList<Spectrum> ms2Spectra, bool[] fullRange,
            DemuxParams parameters, IReadOnlyList<SpectrumAcquisition> acquisitions)
        {
            var partial = ms2Spectra.Where((s, i) => !fullRange[i]).ToList();
            var result = Demultiplex(partial, parameters, acquisitions?.Where((a, i) => !fullRange[i]).ToList());
            // Each acquired spectrum's parts are together, in acquisition order.
            var spectra = new List<Spectrum>(result.Spectra.Count + ms2Spectra.Count - partial.Count);
            int next = 0;
            for (int i = 0; i < ms2Spectra.Count; i++)
            {
                if (fullRange[i])
                {
                    spectra.Add(ms2Spectra[i]);
                    continue;
                }
                while (next < result.Spectra.Count && result.Spectra[next].ScanNumber == ms2Spectra[i].ScanNumber)
                    spectra.Add(result.Spectra[next++]);
            }
            result.Statistics.SpectraIn = ms2Spectra.Count;
            result.Statistics.SpectraOut = spectra.Count;
            result.Statistics.FullRangeSpectra = ms2Spectra.Count - partial.Count;
            return new DemuxResult(result.Scheme, spectra, result.Statistics);
        }
    }
}

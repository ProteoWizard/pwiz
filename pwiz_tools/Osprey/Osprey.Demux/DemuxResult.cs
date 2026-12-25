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

using System.Collections.Generic;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.Demux
{
    /// <summary>
    /// Counts describing one demultiplexing run. None depends on thread count or scheduling: the
    /// counts are exact integer sums, and the ion totals are summed in a fixed order.
    /// </summary>
    public sealed class DemuxStatistics
    {
        public long SpectraIn { get; set; }
        public long SpectraOut { get; set; }

        /// <summary>Full-range MS2 scans beside the staggered windows, returned as acquired.</summary>
        public long FullRangeSpectra { get; set; }

        /// <summary>How the weighted engine counted the run's ions; null for the other engine.</summary>
        public IonScaleSummary IonScale { get; set; }

        /// <summary>Distinct local block geometries, i.e. factorizations built.</summary>
        public int Geometries { get; set; }

        /// <summary>
        /// Fragment channels: one NNLS each for <see cref="DemuxEngine.msconvert"/>; for
        /// <see cref="DemuxEngine.weighted"/> every channel found, of which
        /// <see cref="ChannelsSolved"/> were strong enough to solve.
        /// </summary>
        public long Channels { get; set; }

        /// <summary>Channels the weighted engine solved; the rest were passed through.</summary>
        public long ChannelsSolved { get; set; }

        /// <summary>Ions the weighted engine read, and of them those passed through unsolved.</summary>
        public double IonsIn { get; set; }

        public double IonsPassedThrough { get; set; }

        public long ZeroSolves { get; set; }
        public long UnconstrainedSolves { get; set; }
        public long ActiveSetSolves { get; set; }
        public long IterationCapSolves { get; set; }

        internal void Add(DemuxStatistics other)
        {
            Channels += other.Channels;
            ZeroSolves += other.ZeroSolves;
            UnconstrainedSolves += other.UnconstrainedSolves;
            ActiveSetSolves += other.ActiveSetSolves;
            IterationCapSolves += other.IterationCapSolves;
        }

        internal void Count(NnlsPath path)
        {
            Channels++;
            switch (path)
            {
                case NnlsPath.zero:
                    ZeroSolves++;
                    break;
                case NnlsPath.unconstrained:
                    UnconstrainedSolves++;
                    break;
                case NnlsPath.active_set:
                    ActiveSetSolves++;
                    break;
                default:
                    IterationCapSolves++;
                    break;
            }
        }
    }

    /// <summary>
    /// How a staggered run's ions were counted from its intensities, and what of it had to be assumed.
    /// </summary>
    public sealed class IonScaleSummary
    {
        public IonScaleSummary(double intensityPerIon, int spectra, int withoutFillTime, bool isResponseAssumed)
        {
            IntensityPerIon = intensityPerIon;
            Spectra = spectra;
            WithoutFillTime = withoutFillTime;
            IsResponseAssumed = isResponseAssumed;
        }

        /// <summary>The intensity units of one ion, the median over the run's MS2 spectra.</summary>
        public double IntensityPerIon { get; }

        /// <summary>The run's staggered MS2 spectra.</summary>
        public int Spectra { get; }

        /// <summary>
        /// Those whose ions could not be counted from a fill time of their own, though asked to be: counted at the median
        /// scale of the others, or when there are none, at the constant <see cref="ScanningDemuxOptions.CountsPerIon"/>.
        /// </summary>
        public int WithoutFillTime { get; }

        /// <summary>Whether no spectrum's analyzer has a known ion response, so a default was taken for all of them.</summary>
        public bool IsResponseAssumed { get; }
    }

    /// <summary>
    /// The demultiplexed MS2 spectra of a run, with the scheme that produced them.
    /// </summary>
    public sealed class DemuxResult
    {
        public DemuxResult(DemuxScheme scheme, IReadOnlyList<Spectrum> spectra, DemuxStatistics statistics)
        {
            Scheme = scheme;
            Spectra = spectra;
            Statistics = statistics;
        }

        public DemuxScheme Scheme { get; }

        /// <summary>
        /// Output spectra in acquisition order of their parents, and within one parent in
        /// ascending bin order. Each keeps its parent's scan number and retention time.
        /// </summary>
        public IReadOnlyList<Spectrum> Spectra { get; }

        public DemuxStatistics Statistics { get; }
    }
}

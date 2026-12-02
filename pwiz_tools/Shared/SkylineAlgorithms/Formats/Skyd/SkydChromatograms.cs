/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
using System.Numerics;
using System.Runtime.InteropServices;
using pwiz.SkylineAlgorithms.Chromatograms;
using pwiz.SkylineAlgorithms.Formats.Skyd.ProtoBuf;

namespace pwiz.SkylineAlgorithms.Formats.Skyd
{
    /// <summary>
    /// One decoded chromatogram: its points, and the mass error and scan id of each point
    /// where the file has them.
    /// </summary>
    public class SkydChromatogram
    {
        public SkydChromatogram(float[] times, float[] intensities, float[] massErrors, int[] scanIds)
        {
            Times = times;
            Intensities = intensities;
            MassErrors = massErrors;
            ScanIds = scanIds;
        }

        public float[] Times { get; }
        public float[] Intensities { get; }
        /// <summary>In ppm, or null</summary>
        public float[] MassErrors { get; }
        /// <summary>Indexes into the file's scan ids, or null</summary>
        public int[] ScanIds { get; }
    }

    /// <summary>
    /// The decoded chromatograms of a group, in the order of its transitions. With
    /// <see cref="HasRawTimes"/>, each chromatogram has the times of its own scans and
    /// <see cref="InterpolatedNumPoints"/> and the rest say how Skyline interpolates them;
    /// otherwise every chromatogram shares the same, already interpolated, times.
    /// </summary>
    public class SkydChromatogramGroup
    {
        public IReadOnlyList<SkydChromatogram> Chromatograms { get; private set; }
        public bool HasRawTimes { get; private set; }

        /// <summary>0 when the group has no interpolation parameters</summary>
        public int InterpolatedNumPoints { get; private set; }
        public double InterpolatedStartTime { get; private set; }
        public double InterpolatedEndTime { get; private set; }
        public double InterpolatedDelta { get; private set; }
        public bool InferZeroes { get; private set; }

        /// <summary>The intervals in which there were scans, or null when not recorded</summary>
        public float[] TimeIntervalStartTimes { get; private set; }
        public float[] TimeIntervalEndTimes { get; private set; }

        /// <summary>
        /// Decodes a group's chromatogram data as stored in the file: the compressed bytes at
        /// <see cref="ChromGroupHeader.LocationPoints"/>. Needs the group's transitions only for
        /// data without raw times, to give each chromatogram the scan ids of its source.
        /// </summary>
        public static SkydChromatogramGroup Decode(byte[] compressedBytes, ChromGroupHeader header,
            IReadOnlyList<ChromTransition> transitions)
        {
            return Decode(compressedBytes, header.UncompressedSize, header.NumPoints, header.NumTransitions,
                header.Flags, transitions.Select(transition => transition.Source).ToArray());
        }

        /// <summary>
        /// Decodes compressed chromatogram data given the values of its group header, and the
        /// source of each transition (used only for data without raw times).
        /// </summary>
        /// <param name="uncompressedSize">-1 before version 11, where it follows from the rest</param>
        public static SkydChromatogramGroup Decode(byte[] compressedBytes, int uncompressedSize, int numPoints,
            int numTransitions, ChromGroupHeader.FlagValues flags, IReadOnlyList<ChromSource> sources)
        {
            if (uncompressedSize < 0)
            {
                uncompressedSize = GetArraysByteCount(numPoints, numTransitions, flags);
            }
            return FromUncompressed(SkydIo.Uncompress(compressedBytes, uncompressedSize), numPoints, numTransitions,
                flags, sources);
        }

        /// <summary>
        /// Decodes compressed chromatogram data whose uncompressed size is not known, as in
        /// copies made without it. Nothing checks the data has the size it should.
        /// </summary>
        public static SkydChromatogramGroup DecodeWithoutSize(byte[] compressedBytes, int numPoints,
            int numTransitions, ChromGroupHeader.FlagValues flags, IReadOnlyList<ChromSource> sources)
        {
            return FromUncompressed(SkydIo.Uncompress(compressedBytes, -1), numPoints, numTransitions, flags,
                sources);
        }

        /// <summary>
        /// Decodes chromatogram data already uncompressed. Skyline's chromatogram libraries store
        /// data in the same two layouts.
        /// </summary>
        public static SkydChromatogramGroup FromUncompressed(byte[] bytes, int numPoints, int numTransitions,
            ChromGroupHeader.FlagValues flags, IReadOnlyList<ChromSource> sources)
        {
            if ((flags & ChromGroupHeader.FlagValues.raw_chromatograms) != 0)
            {
                return FromProto(ChromatogramGroupData.Parser.ParseFrom(bytes));
            }
            return FromArrays(bytes, numPoints, numTransitions, flags, sources);
        }

        /// <summary>
        /// The bytes of the arrays layout: shared times, then the intensities of each
        /// chromatogram, then mass errors (shorts, ppm times 10), then scan ids for fragment,
        /// SIM and MS1 scans.
        /// </summary>
        public static int GetArraysByteCount(int numPoints, int numTransitions, ChromGroupHeader.FlagValues flags)
        {
            int size = sizeof(float) * numPoints * (numTransitions + 1);
            if ((flags & ChromGroupHeader.FlagValues.has_mass_errors) != 0)
            {
                size += sizeof(short) * numPoints * numTransitions;
            }
            const ChromGroupHeader.FlagValues scanIdFlags = ChromGroupHeader.FlagValues.has_ms1_scan_ids |
                                                            ChromGroupHeader.FlagValues.has_frag_scan_ids |
                                                            ChromGroupHeader.FlagValues.has_sim_scan_ids;
            int scanIdLists = BitOperations.PopCount((uint) (flags & scanIdFlags));
            return size + sizeof(int) * numPoints * scanIdLists;
        }

        private static SkydChromatogramGroup FromArrays(byte[] bytes, int numPoints, int numTransitions,
            ChromGroupHeader.FlagValues flags, IReadOnlyList<ChromSource> sources)
        {
            if (sources.Count != numTransitions)
            {
                throw new ArgumentException(@"The group has " + numTransitions + @" transitions, not " +
                                            sources.Count);
            }
            bool Has(ChromGroupHeader.FlagValues flag) => (flags & flag) != 0;
            int offset = 0;
            T[] Read<T>() where T : struct
            {
                var values = new T[numPoints];
                var span = MemoryMarshal.AsBytes(values.AsSpan());
                bytes.AsSpan(offset, span.Length).CopyTo(span);
                offset += span.Length;
                return values;
            }
            // The arrays are copied as they are: little-endian, like every platform .NET runs on
            if (!BitConverter.IsLittleEndian)
            {
                throw new PlatformNotSupportedException();
            }
            var times = Read<float>();
            var intensities = new float[numTransitions][];
            for (int i = 0; i < numTransitions; i++)
            {
                intensities[i] = Read<float>();
            }
            var massErrors = new float[numTransitions][];
            if (Has(ChromGroupHeader.FlagValues.has_mass_errors))
            {
                for (int i = 0; i < numTransitions; i++)
                {
                    massErrors[i] = Read<short>().Select(value => value / 10f).ToArray();
                }
            }
            var scanIds = new Dictionary<ChromSource, int[]>();
            if (Has(ChromGroupHeader.FlagValues.has_frag_scan_ids))
            {
                scanIds.Add(ChromSource.fragment, Read<int>());
            }
            if (Has(ChromGroupHeader.FlagValues.has_sim_scan_ids))
            {
                scanIds.Add(ChromSource.sim, Read<int>());
            }
            if (Has(ChromGroupHeader.FlagValues.has_ms1_scan_ids))
            {
                scanIds.Add(ChromSource.ms1, Read<int>());
            }
            var chromatograms = new SkydChromatogram[numTransitions];
            for (int i = 0; i < numTransitions; i++)
            {
                scanIds.TryGetValue(sources[i], out var transitionScanIds);
                chromatograms[i] = new SkydChromatogram(times, intensities[i], massErrors[i], transitionScanIds);
            }
            return new SkydChromatogramGroup { Chromatograms = chromatograms };
        }

        /// <summary>
        /// The chromatograms on one set of times, as Skyline interpolates chromatograms with their own
        /// times: onto the evenly spaced times of the group's interpolation parameters, or without them
        /// onto the times of the first chromatogram. A group without raw times is returned as it is.
        /// </summary>
        public SkydChromatogramGroup Interpolate()
        {
            if (!HasRawTimes || Chromatograms.Count == 0)
            {
                return this;
            }
            float[] times = InterpolatedNumPoints == 0
                ? Chromatograms[0].Times
                : ChromatogramInterpolation.GetEvenlySpacedTimes(InterpolatedStartTime, InterpolatedEndTime,
                    InterpolatedNumPoints, InterpolatedDelta).Select(time => (float) time).ToArray();
            var chromatograms = Chromatograms.Select(chromatogram =>
            {
                var points = ChromatogramInterpolation.Interpolate(chromatogram.Times, chromatogram.Intensities,
                    chromatogram.MassErrors, chromatogram.ScanIds, times, InferZeroes);
                return new SkydChromatogram(times, points.Intensities, points.MassErrors, points.ScanIds);
            }).ToArray();
            return new SkydChromatogramGroup { Chromatograms = chromatograms };
        }

        private static SkydChromatogramGroup FromProto(ChromatogramGroupData data)
        {
            var timeLists = data.TimeLists.Select(timeList => timeList.Times.ToArray()).ToArray();
            var scanIdLists = data.ScanIdLists.Select(scanIdList => scanIdList.ScanIds.ToArray()).ToArray();
            var chromatograms = new List<SkydChromatogram>();
            foreach (var chromatogram in data.Chromatograms)
            {
                float[] massErrors = null;
                if (chromatogram.MassErrors100X.Count > 0)
                {
                    massErrors = chromatogram.MassErrors100X.Select(error => error / 100.0f).ToArray();
                }
                else if (chromatogram.MassErrorsDeprecated.Count > 0)
                {
                    massErrors = chromatogram.MassErrorsDeprecated.ToArray();
                }
                chromatograms.Add(new SkydChromatogram(timeLists[chromatogram.TimeListIndex - 1],
                    chromatogram.Intensities.ToArray(), massErrors,
                    chromatogram.ScanIdListIndex == 0 ? null : scanIdLists[chromatogram.ScanIdListIndex - 1]));
            }
            var group = new SkydChromatogramGroup
            {
                Chromatograms = chromatograms,
                HasRawTimes = true,
                InterpolatedNumPoints = data.InterpolatedNumPoints,
                InterpolatedStartTime = data.InterpolatedStartTime,
                InterpolatedEndTime = data.InterpolatedEndTime,
                InterpolatedDelta = data.InterpolatedDelta,
                InferZeroes = data.InferZeroes,
            };
            if (data.TimeIntervals != null)
            {
                group.TimeIntervalStartTimes = data.TimeIntervals.StartTimes.ToArray();
                group.TimeIntervalEndTimes = data.TimeIntervals.EndTimes.ToArray();
            }
            return group;
        }
    }
}

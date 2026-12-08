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
using static System.Buffers.Binary.BinaryPrimitives;

namespace pwiz.SkylineAlgorithms.Formats.Skyd
{
    /// <summary>
    /// One chromatogram group: the chromatograms of one precursor (or one QC trace) in one file
    /// (Skyline's ChromGroupHeaderInfo). Files of every version read into this, the layout of
    /// <see cref="CacheFormatVersion.Nineteen"/>; the values are as stored, so -1 means unknown
    /// where the comments say so.
    /// </summary>
    public struct ChromGroupHeader
    {
        [Flags]
        public enum FlagValues : ushort
        {
            has_mass_errors = 0x01,
            extracted_base_peak = 0x02,
            has_ms1_scan_ids = 0x04,
            has_sim_scan_ids = 0x08,
            has_frag_scan_ids = 0x10,
            /// <summary>The data is a protocol buffer of each chromatogram's own times</summary>
            raw_chromatograms = 0x20,
            dda_acquisition_method = 0x40,
            extracted_qc_trace = 0x80,
            has_max_peak_score = 0x100
        }

        public const int SIZE = 72;
        public const byte NO_MAX_PEAK = 0xFF;

        /// <summary>Precursor m/z, negative for negative polarity; 0 for a trace of the whole file</summary>
        public double Precursor { get; init; }
        /// <summary>Where the compressed chromatogram data starts in the file</summary>
        public long LocationPoints { get; init; }
        /// <summary>-1 before version 11, where the size follows from the counts and flags</summary>
        public int UncompressedSize { get; init; }
        public int StartTransitionIndex { get; init; }
        /// <summary>Index into the group ids; -1 for none</summary>
        public int TextIdIndex { get; init; }
        public int StartPeakIndex { get; init; }
        /// <summary>Index of the first score value; -1 for none</summary>
        public int StartScoreIndex { get; init; }
        public int NumPoints { get; init; }
        public int CompressedSize { get; init; }
        /// <summary>-1 when unknown</summary>
        public float StartTime { get; init; }
        /// <summary>-1 when unknown</summary>
        public float EndTime { get; init; }
        /// <summary>0 or less when unknown</summary>
        public float CollisionalCrossSection { get; init; }
        public ushort NumTransitions { get; init; }
        public FlagValues Flags { get; init; }
        public ushort FileIndex { get; init; }
        /// <summary>Skyline's eIonMobilityUnits; -1 for none</summary>
        public sbyte IonMobilityUnits { get; init; }
        public byte NumPeaks { get; init; }
        /// <summary><see cref="NO_MAX_PEAK"/> for none</summary>
        public byte MaxPeakIndex { get; init; }
        /// <summary>Meaningful only with <see cref="FlagValues.has_max_peak_score"/></summary>
        public float MaxPeakScore { get; init; }

        public static int GetSizeOnDisk(CacheFormatVersion formatVersion)
        {
            if (formatVersion <= CacheFormatVersion.Four)
            {
                return 48;
            }
            if (formatVersion < CacheFormatVersion.Eleven)
            {
                return 56;
            }
            if (formatVersion < CacheFormatVersion.Seventeen)
            {
                return 72;
            }
            if (formatVersion < CacheFormatVersion.Nineteen)
            {
                return 68;
            }
            return SIZE;
        }

        /// <summary>
        /// The layout from version 17 (at least <see cref="SIZE"/> bytes).
        /// </summary>
        public static ChromGroupHeader Read(ReadOnlySpan<byte> b, CacheFormatVersion formatVersion)
        {
            var flags = (FlagValues) ReadUInt16LittleEndian(b.Slice(58));
            if (formatVersion < CacheFormatVersion.Nineteen)
            {
                flags &= ~FlagValues.has_max_peak_score;
            }
            return new ChromGroupHeader
            {
                Precursor = ReadDoubleLittleEndian(b.Slice(0)),
                LocationPoints = ReadInt64LittleEndian(b.Slice(8)),
                UncompressedSize = ReadInt32LittleEndian(b.Slice(16)),
                StartTransitionIndex = ReadInt32LittleEndian(b.Slice(20)),
                TextIdIndex = ReadInt32LittleEndian(b.Slice(24)),
                StartPeakIndex = ReadInt32LittleEndian(b.Slice(28)),
                StartScoreIndex = ReadInt32LittleEndian(b.Slice(32)),
                NumPoints = ReadInt32LittleEndian(b.Slice(36)),
                CompressedSize = ReadInt32LittleEndian(b.Slice(40)),
                StartTime = ReadSingleLittleEndian(b.Slice(44)),
                EndTime = ReadSingleLittleEndian(b.Slice(48)),
                CollisionalCrossSection = ReadSingleLittleEndian(b.Slice(52)),
                NumTransitions = ReadUInt16LittleEndian(b.Slice(56)),
                Flags = flags,
                FileIndex = ReadUInt16LittleEndian(b.Slice(60)),
                IonMobilityUnits = (sbyte) b[62],
                NumPeaks = b[63],
                MaxPeakIndex = b[64],
                MaxPeakScore = ReadSingleLittleEndian(b.Slice(68)),
            };
        }

        public bool HasMassErrors => (Flags & FlagValues.has_mass_errors) != 0;
        public bool HasMs1ScanIds => (Flags & FlagValues.has_ms1_scan_ids) != 0;
        public bool HasSimScanIds => (Flags & FlagValues.has_sim_scan_ids) != 0;
        public bool HasFragmentScanIds => (Flags & FlagValues.has_frag_scan_ids) != 0;
        public bool HasRawChromatograms => (Flags & FlagValues.raw_chromatograms) != 0;
    }

    /// <summary>
    /// The group header of versions 5 through 16 (Skyline's ChromGroupHeaderInfo16), and of
    /// versions 2 through 4 converted to it. Its text id is a byte range in the file's text id
    /// bytes, and its flag bits differ from <see cref="ChromGroupHeader"/>'s.
    /// </summary>
    internal struct ChromGroupHeader16
    {
        [Flags]
        public enum FlagValues : ushort
        {
            has_mass_errors = 0x01,
            has_calculated_mzs = 0x02,
            extracted_base_peak = 0x04,
            has_ms1_scan_ids = 0x08,
            has_sim_scan_ids = 0x10,
            has_frag_scan_ids = 0x20,
            polarity_negative = 0x40,
            raw_chromatograms = 0x80,
            ion_mobility_type_bitmask = 0x700,
            dda_acquisition_method = 0x800,
            extracted_qc_trace = 0x1000
        }

        public const int SIZE = 72;
        private const int SIZE_BEFORE_ELEVEN = 56;

        public int TextIdIndex;
        public int StartTransitionIndex;
        public int StartPeakIndex;
        public int StartScoreIndex;
        public int NumPoints;
        public int CompressedSize;
        public FlagValues Flags;
        public ushort FileIndex;
        public ushort TextIdLen;
        public ushort NumTransitions;
        public byte NumPeaks;
        public byte MaxPeakIndex;
        public double Precursor;
        public long LocationPoints;
        public int UncompressedSize;
        public float StartTime;
        public float EndTime;
        public float CollisionalCrossSection;

        /// <summary>
        /// Versions 5 to 16 (at least <see cref="SIZE"/> bytes, zero where the file had fewer).
        /// </summary>
        public static ChromGroupHeader16 Read(ReadOnlySpan<byte> b, int sizeOnDisk)
        {
            return new ChromGroupHeader16
            {
                TextIdIndex = ReadInt32LittleEndian(b.Slice(0)),
                StartTransitionIndex = ReadInt32LittleEndian(b.Slice(4)),
                StartPeakIndex = ReadInt32LittleEndian(b.Slice(8)),
                StartScoreIndex = ReadInt32LittleEndian(b.Slice(12)),
                NumPoints = ReadInt32LittleEndian(b.Slice(16)),
                CompressedSize = ReadInt32LittleEndian(b.Slice(20)),
                Flags = (FlagValues) ReadUInt16LittleEndian(b.Slice(24)),
                FileIndex = ReadUInt16LittleEndian(b.Slice(26)),
                TextIdLen = ReadUInt16LittleEndian(b.Slice(28)),
                NumTransitions = ReadUInt16LittleEndian(b.Slice(30)),
                NumPeaks = b[32],
                MaxPeakIndex = b[33],
                // 34: is processed scans, 35: alignment, 36: status id, 38: status rank (all unused)
                Precursor = ReadDoubleLittleEndian(b.Slice(40)),
                LocationPoints = ReadInt64LittleEndian(b.Slice(48)),
                // Before version 11 the size is not stored
                UncompressedSize = sizeOnDisk < SIZE ? -1 : ReadInt32LittleEndian(b.Slice(56)),
                StartTime = ReadSingleLittleEndian(b.Slice(60)),
                EndTime = ReadSingleLittleEndian(b.Slice(64)),
                CollisionalCrossSection = ReadSingleLittleEndian(b.Slice(68)),
            };
        }

        /// <summary>
        /// Versions 2 to 4 (Skyline's ChromGroupHeaderInfo4, 48 bytes).
        /// </summary>
        public static ChromGroupHeader16 ReadVersion4(ReadOnlySpan<byte> b)
        {
            int maxPeakIndex = ReadInt32LittleEndian(b.Slice(24));
            return new ChromGroupHeader16
            {
                Precursor = ReadSingleLittleEndian(b.Slice(0)),
                FileIndex = checked((ushort) ReadInt32LittleEndian(b.Slice(4))),
                NumTransitions = checked((ushort) ReadInt32LittleEndian(b.Slice(8))),
                StartTransitionIndex = ReadInt32LittleEndian(b.Slice(12)),
                NumPeaks = checked((byte) ReadInt32LittleEndian(b.Slice(16))),
                StartPeakIndex = ReadInt32LittleEndian(b.Slice(20)),
                MaxPeakIndex = maxPeakIndex == -1 ? ChromGroupHeader.NO_MAX_PEAK : checked((byte) maxPeakIndex),
                NumPoints = ReadInt32LittleEndian(b.Slice(28)),
                CompressedSize = ReadInt32LittleEndian(b.Slice(32)),
                // 36: alignment
                LocationPoints = ReadInt64LittleEndian(b.Slice(40)),
                StartScoreIndex = -1,
                UncompressedSize = -1,
                TextIdIndex = -1,
                StartTime = -1,
                EndTime = -1,
            };
        }

        public bool IsQcTrace => (Flags & FlagValues.extracted_qc_trace) != 0;

        /// <summary>
        /// The header in the current layout, with textIdIndex in place of the byte range.
        /// </summary>
        public ChromGroupHeader ToCurrent(int textIdIndex)
        {
            ChromGroupHeader.FlagValues flags = 0;
            var oldFlags = Flags;
            void Copy(FlagValues from, ChromGroupHeader.FlagValues to)
            {
                if ((oldFlags & from) != 0)
                {
                    flags |= to;
                }
            }
            Copy(FlagValues.has_mass_errors, ChromGroupHeader.FlagValues.has_mass_errors);
            Copy(FlagValues.has_ms1_scan_ids, ChromGroupHeader.FlagValues.has_ms1_scan_ids);
            Copy(FlagValues.has_sim_scan_ids, ChromGroupHeader.FlagValues.has_sim_scan_ids);
            Copy(FlagValues.has_frag_scan_ids, ChromGroupHeader.FlagValues.has_frag_scan_ids);
            Copy(FlagValues.raw_chromatograms, ChromGroupHeader.FlagValues.raw_chromatograms);
            Copy(FlagValues.dda_acquisition_method, ChromGroupHeader.FlagValues.dda_acquisition_method);
            Copy(FlagValues.extracted_base_peak, ChromGroupHeader.FlagValues.extracted_base_peak);
            Copy(FlagValues.extracted_qc_trace, ChromGroupHeader.FlagValues.extracted_qc_trace);

            var ionMobilityBits = Flags & FlagValues.ion_mobility_type_bitmask;
            sbyte ionMobilityUnits = ionMobilityBits == FlagValues.ion_mobility_type_bitmask
                ? (sbyte) -1
                : (sbyte) ((int) ionMobilityBits >> 8);

            // As SignedMz(mz, isNegative): the flag says the polarity, whatever the stored sign
            bool negative = (Flags & FlagValues.polarity_negative) != 0;
            double precursor = negative != Precursor < 0 ? -Precursor : Precursor;

            return new ChromGroupHeader
            {
                Precursor = precursor,
                LocationPoints = LocationPoints,
                UncompressedSize = UncompressedSize,
                StartTransitionIndex = StartTransitionIndex,
                TextIdIndex = textIdIndex,
                StartPeakIndex = StartPeakIndex,
                StartScoreIndex = StartScoreIndex,
                NumPoints = NumPoints,
                CompressedSize = CompressedSize,
                StartTime = StartTime,
                EndTime = EndTime,
                CollisionalCrossSection = CollisionalCrossSection,
                NumTransitions = NumTransitions,
                Flags = flags,
                FileIndex = FileIndex,
                IonMobilityUnits = ionMobilityUnits,
                NumPeaks = NumPeaks,
                MaxPeakIndex = MaxPeakIndex,
            };
        }
    }
}

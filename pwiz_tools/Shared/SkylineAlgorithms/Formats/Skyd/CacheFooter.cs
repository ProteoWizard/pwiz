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
using System.IO;
using static System.Buffers.Binary.BinaryPrimitives;

namespace pwiz.SkylineAlgorithms.Formats.Skyd
{
    /// <summary>
    /// The structure at the very end of a .skyd file, which says where everything else is
    /// (Skyline's CacheHeaderStruct). Newer versions add fields at the front, so an older file
    /// holds only the last bytes of the full structure.
    /// </summary>
    public class CacheFooter
    {
        public const CacheFormatVersion WITH_STRUCT_SIZES = CacheFormatVersion.Twelve;

        /// <summary>The full structure, as written from version 12</summary>
        public const int SIZE = 108;
        private const int OFFSET_SCAN_IDS = 20;      // version 9 fields start here
        private const int OFFSET_SCORE_TYPES = 28;   // version 5
        private const int OFFSET_FORMAT_VERSION = 56; // version 2

        public int ChromPeakSize { get; private set; }
        public int ChromTransitionSize { get; private set; }
        public int ChromGroupHeaderSize { get; private set; }
        public int CachedFileSize { get; private set; }
        public CacheFormatVersion VersionRequired { get; private set; }
        public long LocationScanIds { get; private set; }
        public int NumScoreTypes { get; private set; }
        public int NumScores { get; private set; }
        public long LocationScores { get; private set; }
        public int NumTextIdBytes { get; private set; }
        public long LocationTextIdBytes { get; private set; }
        public CacheFormatVersion FormatVersion { get; private set; }
        public int NumPeaks { get; private set; }
        public long LocationPeaks { get; private set; }
        public int NumTransitions { get; private set; }
        public long LocationTransitions { get; private set; }
        public int NumChromatograms { get; private set; }
        public long LocationHeaders { get; private set; }
        public int NumFiles { get; private set; }
        public long LocationFiles { get; private set; }

        public static int GetSizeOnDisk(CacheFormatVersion formatVersion)
        {
            if (formatVersion >= WITH_STRUCT_SIZES)
            {
                return SIZE;
            }
            if (formatVersion >= CacheFormatVersion.Nine)
            {
                return SIZE - OFFSET_SCAN_IDS;
            }
            if (formatVersion >= CacheFormatVersion.Five)
            {
                return SIZE - OFFSET_SCORE_TYPES;
            }
            return SIZE - OFFSET_FORMAT_VERSION;
        }

        /// <summary>
        /// Reads the footer from the end of the stream: first the part every version has, which
        /// holds the version, then the whole footer of that version.
        /// </summary>
        public static CacheFooter Read(Stream stream)
        {
            int minimumSize = GetSizeOnDisk(CacheFormatVersion.Two);
            if (stream.Length < minimumSize)
            {
                throw new InvalidDataException(SkydResources.SkydFile_Data_truncation_in_cache_header_File_may_be_corrupted);
            }
            var minimum = FromBytes(ReadEnd(stream, minimumSize));
            int size = GetSizeOnDisk(minimum.FormatVersion);
            if (size == minimumSize)
            {
                return minimum;
            }
            if (stream.Length < size)
            {
                throw new InvalidDataException(SkydResources.SkydFile_Data_truncation_in_cache_header_File_may_be_corrupted);
            }
            return FromBytes(ReadEnd(stream, size));
        }

        private static byte[] ReadEnd(Stream stream, int size)
        {
            stream.Seek(-size, SeekOrigin.End);
            return SkydIo.ReadBytes(stream, size);
        }

        /// <summary>
        /// The footer from its bytes on disk, which are the end of the full structure.
        /// </summary>
        public static CacheFooter FromBytes(ReadOnlySpan<byte> bytesOnDisk)
        {
            ReadOnlySpan<byte> b = SkydIo.PadToSize(bytesOnDisk, SIZE, true);
            return new CacheFooter
            {
                ChromPeakSize = ReadInt32LittleEndian(b.Slice(0)),
                ChromTransitionSize = ReadInt32LittleEndian(b.Slice(4)),
                ChromGroupHeaderSize = ReadInt32LittleEndian(b.Slice(8)),
                CachedFileSize = ReadInt32LittleEndian(b.Slice(12)),
                VersionRequired = (CacheFormatVersion) ReadInt32LittleEndian(b.Slice(16)),
                LocationScanIds = ReadInt64LittleEndian(b.Slice(20)),
                NumScoreTypes = ReadInt32LittleEndian(b.Slice(28)),
                NumScores = ReadInt32LittleEndian(b.Slice(32)),
                LocationScores = ReadInt64LittleEndian(b.Slice(36)),
                NumTextIdBytes = ReadInt32LittleEndian(b.Slice(44)),
                LocationTextIdBytes = ReadInt64LittleEndian(b.Slice(48)),
                FormatVersion = (CacheFormatVersion) ReadInt32LittleEndian(b.Slice(56)),
                NumPeaks = ReadInt32LittleEndian(b.Slice(60)),
                LocationPeaks = ReadInt64LittleEndian(b.Slice(64)),
                NumTransitions = ReadInt32LittleEndian(b.Slice(72)),
                LocationTransitions = ReadInt64LittleEndian(b.Slice(76)),
                NumChromatograms = ReadInt32LittleEndian(b.Slice(84)),
                LocationHeaders = ReadInt64LittleEndian(b.Slice(88)),
                NumFiles = ReadInt32LittleEndian(b.Slice(96)),
                LocationFiles = ReadInt64LittleEndian(b.Slice(100)),
            };
        }

        /// <summary>
        /// True if a count is negative or a section starts outside a file of this length.
        /// </summary>
        public bool IsCorrupted(long fileLength)
        {
            if (NumFiles < 0 || NumChromatograms < 0 || NumTransitions < 0 || NumPeaks < 0)
            {
                return true;
            }
            foreach (var location in new[] { LocationFiles, LocationHeaders, LocationTransitions, LocationPeaks })
            {
                if (location < 0 || location > fileLength)
                {
                    return true;
                }
            }
            return false;
        }
    }
}

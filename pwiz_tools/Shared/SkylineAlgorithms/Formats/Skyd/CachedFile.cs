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
using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;

namespace pwiz.SkylineAlgorithms.Formats.Skyd
{
    /// <summary>
    /// A data file whose chromatograms are in the cache (Skyline's CachedFileHeaderStruct with
    /// the text that follows it). Values are as stored: Skyline turns them into its own types.
    /// </summary>
    public class CachedFile
    {
        [Flags]
        public enum FlagValues
        {
            single_match_mz_known = 0x01,
            single_match_mz = 0x02,
            has_midas_spectra = 0x04,
            has_combined_ion_mobility = 0x08,
            ion_mobility_type_bitmask = 0x70,
            is_srm = 0x80,
            used_ms1_centroids = 0x100,
            used_ms2_centroids = 0x200,
            /// <summary>The scan id data is a ResultFileMetaDataProto</summary>
            result_file_data = 0x400,
            pass_entire_dia_pasef_frame = 0x800,
        }

        public const int SIZE = 68;

        /// <summary>The data file's path, in Skyline's MsDataFileUri syntax</summary>
        public string FilePath { get; private set; }
        /// <summary>The data file's modified time, as DateTime.ToBinary</summary>
        public long ModifiedTime { get; private set; }
        /// <summary>The run's start time, as DateTime.ToBinary; 0 when unknown</summary>
        public long RunStartTime { get; private set; }
        /// <summary>When the file was imported, as DateTime.ToBinary; 0 when unknown</summary>
        public long ImportTime { get; private set; }
        public FlagValues Flags { get; private set; }
        public float MaxRetentionTime { get; private set; }
        public float MaxIntensity { get; private set; }
        /// <summary>Size of the scan id data</summary>
        public int SizeScanIds { get; private set; }
        /// <summary>Where the scan id data is, relative to <see cref="CacheFooter.LocationScanIds"/></summary>
        public long LocationScanIds { get; private set; }
        /// <summary>0 when unknown</summary>
        public float TicArea { get; private set; }
        public string SampleId { get; private set; }
        public string SerialNumber { get; private set; }
        /// <summary>Instrument information as Skyline writes it, or null before version 4</summary>
        public string InstrumentInfo { get; private set; }

        public bool HasResultFileData => (Flags & FlagValues.result_file_data) != 0;

        public static int GetSizeOnDisk(CacheFormatVersion formatVersion)
        {
            if (formatVersion >= CacheFormatVersion.Fifteen)
            {
                return SIZE;
            }
            if (formatVersion >= CacheFormatVersion.Fourteen)
            {
                return 60;
            }
            if (formatVersion >= CacheFormatVersion.Thirteen)
            {
                return 52;
            }
            if (formatVersion > CacheFormatVersion.Eight)
            {
                return 48;
            }
            if (formatVersion > CacheFormatVersion.Five)
            {
                return 36;
            }
            if (formatVersion > CacheFormatVersion.Four)
            {
                return 28;
            }
            if (formatVersion > CacheFormatVersion.Three)
            {
                return 24;
            }
            if (formatVersion > CacheFormatVersion.Two)
            {
                return 20;
            }
            return 12;
        }

        /// <summary>
        /// Reads one file header and its text from the stream's position.
        /// </summary>
        public static CachedFile Read(Stream stream, CacheFormat format)
        {
            var formatVersion = format.FormatVersion;
            ReadOnlySpan<byte> b = SkydIo.PadToSize(SkydIo.ReadBytes(stream, format.CachedFileSize), SIZE);
            int lenPath = ReadInt32LittleEndian(b.Slice(8));
            int lenInstrumentInfo = ReadInt32LittleEndian(b.Slice(20));
            int lenSampleId = ReadInt32LittleEndian(b.Slice(52));
            int lenSerialNumber = ReadInt32LittleEndian(b.Slice(56));
            var file = new CachedFile
            {
                ModifiedTime = ReadInt64LittleEndian(b.Slice(0)),
                RunStartTime = ReadInt64LittleEndian(b.Slice(12)),
                Flags = (FlagValues) ReadInt32LittleEndian(b.Slice(24)),
                MaxRetentionTime = ReadSingleLittleEndian(b.Slice(28)),
                MaxIntensity = ReadSingleLittleEndian(b.Slice(32)),
                SizeScanIds = ReadInt32LittleEndian(b.Slice(36)),
                LocationScanIds = ReadInt64LittleEndian(b.Slice(40)),
                TicArea = ReadSingleLittleEndian(b.Slice(48)),
                ImportTime = ReadInt64LittleEndian(b.Slice(60)),
            };
            // Before version 7 the path was in the system code page, which on .NET is UTF-8
            file.FilePath = ReadText(stream, lenPath);
            if (formatVersion > CacheFormatVersion.Thirteen)
            {
                file.SampleId = lenSampleId > 0 ? ReadText(stream, lenSampleId) : null;
                file.SerialNumber = lenSerialNumber > 0 ? ReadText(stream, lenSerialNumber) : null;
            }
            if (formatVersion > CacheFormatVersion.Three)
            {
                file.InstrumentInfo = ReadText(stream, lenInstrumentInfo);
            }
            return file;
        }

        private static string ReadText(Stream stream, int length)
        {
            return Encoding.UTF8.GetString(SkydIo.ReadBytes(stream, length));
        }
    }
}

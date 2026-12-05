/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace pwiz.SkylineAlgorithms.Formats.Zip
{
    /// <summary>
    /// A file in a zip, as its directory describes it: where its bytes are and how they are
    /// compressed. Reads nothing itself; the caller fetches the ranges it names, however it
    /// reads the zip (from disk, or with HTTP Range requests).
    /// </summary>
    public sealed class ZipEntry
    {
        public const int COMPRESSION_STORED = 0;
        public const int COMPRESSION_DEFLATED = 8;

        /// <summary>
        /// The local header is 30 bytes and the name, then an extra field whose length the
        /// directory does not give: this much room covers the extra fields zip writers use.
        /// </summary>
        public const int LOCAL_EXTRA_ALLOWANCE = 1024;

        private const uint LOCAL_HEADER_SIGNATURE = 0x04034b50;
        private const int LOCAL_HEADER_LENGTH = 30;

        public ZipEntry(string name, int compressionMethod, long compressedSize, long uncompressedSize, long localHeaderOffset)
        {
            Name = name;
            CompressionMethod = compressionMethod;
            CompressedSize = compressedSize;
            UncompressedSize = uncompressedSize;
            LocalHeaderOffset = localHeaderOffset;
        }

        /// <summary>The path in the zip, such as "MyDocument.sky".</summary>
        public string Name { get; }

        /// <summary><see cref="COMPRESSION_STORED"/> or <see cref="COMPRESSION_DEFLATED"/>; others
        /// cannot be decompressed.</summary>
        public int CompressionMethod { get; }

        public long CompressedSize { get; }
        public long UncompressedSize { get; }
        public long LocalHeaderOffset { get; }

        /// <summary>
        /// The range to read for <see cref="GetDataRange"/>: the local header, and as much of the
        /// data after it as <paramref name="maxDataLength"/> allows. Reading the data in the same
        /// request saves one for a small entry.
        /// </summary>
        public ByteRange GetLocalHeaderRange(long maxDataLength)
        {
            long headerLength = LOCAL_HEADER_LENGTH + Encoding.UTF8.GetByteCount(Name) + LOCAL_EXTRA_ALLOWANCE;
            return new ByteRange(LocalHeaderOffset, headerLength + Math.Max(0, Math.Min(maxDataLength, CompressedSize)));
        }

        /// <summary>
        /// The range of the compressed data, from the local header that starts
        /// <paramref name="localHeader"/> (at least its first 30 bytes).
        /// </summary>
        public ByteRange GetDataRange(ReadOnlySpan<byte> localHeader)
        {
            if (localHeader.Length < LOCAL_HEADER_LENGTH || BinaryPrimitives.ReadUInt32LittleEndian(localHeader) != LOCAL_HEADER_SIGNATURE)
                throw new InvalidDataException(ZipResources.ZipDirectoryReader_The_zip_file_is_damaged);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.Slice(26));
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.Slice(28));
            return new ByteRange(LocalHeaderOffset + LOCAL_HEADER_LENGTH + nameLength + extraLength, CompressedSize);
        }

        /// <summary>
        /// A stream of the entry's contents, decompressing <paramref name="compressedData"/> (the
        /// bytes of <see cref="GetDataRange"/>) as it is read. Disposing it disposes
        /// <paramref name="compressedData"/>.
        /// </summary>
        public Stream OpenDecompressed(Stream compressedData)
        {
            switch (CompressionMethod)
            {
                case COMPRESSION_STORED:
                    return compressedData;
                case COMPRESSION_DEFLATED:
                    return new DeflateStream(compressedData, CompressionMode.Decompress);
                default:
                    throw new NotSupportedException(string.Format(CultureInfo.CurrentCulture,
                        ZipResources.ZipEntry_Zip_compression_method__0__is_not_supported, CompressionMethod));
            }
        }

        public override string ToString()
        {
            return Name;
        }
    }
}

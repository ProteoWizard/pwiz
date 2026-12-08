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
using System.IO.Compression;

namespace pwiz.SkylineAlgorithms.Formats.Skyd
{
    /// <summary>
    /// Reading helpers for the .skyd format: every number in it is little-endian.
    /// </summary>
    internal static class SkydIo
    {
        public static byte[] ReadBytes(Stream stream, int count)
        {
            var bytes = new byte[count];
            stream.ReadExactly(bytes, 0, count);
            return bytes;
        }

        public static byte[] ReadBytesAt(Stream stream, long position, int count)
        {
            stream.Seek(position, SeekOrigin.Begin);
            return ReadBytes(stream, count);
        }

        /// <summary>
        /// A structure's bytes as written by a version whose structure is a different size:
        /// fields a version did not write are zero, and fields a newer version added are dropped.
        /// Only the footer grows at the front (<paramref name="padFromStart"/>).
        /// </summary>
        public static byte[] PadToSize(ReadOnlySpan<byte> bytesOnDisk, int size, bool padFromStart = false)
        {
            var result = new byte[size];
            int count = Math.Min(size, bytesOnDisk.Length);
            if (padFromStart)
            {
                bytesOnDisk.Slice(bytesOnDisk.Length - count).CopyTo(result.AsSpan(size - count));
            }
            else
            {
                bytesOnDisk.Slice(0, count).CopyTo(result);
            }
            return result;
        }

        public delegate T StructReader<out T>(ReadOnlySpan<byte> bytes);

        /// <summary>
        /// Reads count structures of sizeOnDisk bytes each, giving each to read as at least the
        /// bytes of its full size.
        /// </summary>
        public static T[] ReadArray<T>(Stream stream, long position, int count, int sizeOnDisk, int size,
            StructReader<T> read)
        {
            var result = new T[count];
            if (count == 0)
            {
                return result;
            }
            stream.Seek(position, SeekOrigin.Begin);
            // Read in blocks of about a megabyte, so a large cache never needs one huge buffer
            int perBlock = Math.Max(1, (1 << 20) / Math.Max(1, sizeOnDisk));
            var block = new byte[Math.Min(count, perBlock) * sizeOnDisk];
            // Written by an older version: the fields it did not have read as zero
            var padded = sizeOnDisk < size ? new byte[size] : null;
            for (int start = 0; start < count; start += perBlock)
            {
                int n = Math.Min(perBlock, count - start);
                stream.ReadExactly(block, 0, n * sizeOnDisk);
                for (int i = 0; i < n; i++)
                {
                    var bytes = new ReadOnlySpan<byte>(block, i * sizeOnDisk, sizeOnDisk);
                    if (padded != null)
                    {
                        bytes.CopyTo(padded);
                        bytes = padded;
                    }
                    result[start + i] = read(bytes);
                }
            }
            return result;
        }

        /// <summary>
        /// Uncompresses zlib data. Skyline stores data uncompressed when compressing would not
        /// make it smaller, so bytes already the uncompressed size are returned as they are.
        /// An uncompressedSize of -1 means unknown: all the data is uncompressed, unchecked.
        /// </summary>
        public static byte[] Uncompress(byte[] compressed, int uncompressedSize)
        {
            if (compressed.Length == uncompressedSize)
            {
                return compressed;
            }
            byte[] uncompressed;
            try
            {
                using var zlibStream = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress);
                var memoryStream = new MemoryStream(Math.Max(uncompressedSize, 0));
                zlibStream.CopyTo(memoryStream);
                uncompressed = memoryStream.ToArray();
            }
            catch (Exception x)
            {
                throw new InvalidDataException(SkydResources.SkydFile_Failure_uncompressing_data, x);
            }
            if (uncompressedSize >= 0 && uncompressed.Length != uncompressedSize)
            {
                throw new InvalidDataException(SkydResources.SkydFile_Failure_uncompressing_data);
            }
            return uncompressed;
        }
    }
}

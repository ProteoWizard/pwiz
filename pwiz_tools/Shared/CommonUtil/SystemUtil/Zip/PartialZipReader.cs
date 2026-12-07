/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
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
using System.IO;

namespace pwiz.Common.SystemUtil.Zip
{
    /// <summary>
    /// Reads the directory and chosen entries of a zip that is not all on hand, such as one on a
    /// web server read with HTTP Range requests (<see cref="HttpRangeReader"/>), fetching only the
    /// parts of the file it needs: usually the end of the file for the directory, and then one
    /// range per entry read.
    /// </summary>
    public class PartialZipReader
    {
        private readonly Func<ByteRange, byte[]> _readRange;
        private ZipDirectoryReader _directory;

        /// <param name="fileLength">The length of the whole zip file</param>
        /// <param name="readRange">Returns the bytes of a range of the zip file</param>
        public PartialZipReader(long fileLength, Func<ByteRange, byte[]> readRange)
        {
            FileLength = fileLength;
            _readRange = readRange;
        }

        /// <summary>
        /// A reader over a seekable stream, such as a zip file on disk.
        /// </summary>
        public static PartialZipReader FromStream(Stream stream)
        {
            return new PartialZipReader(stream.Length, range =>
            {
                stream.Seek(range.Offset, SeekOrigin.Begin);
                var bytes = new byte[range.Length];
                stream.ReadExactly(bytes);
                return bytes;
            });
        }

        public long FileLength { get; }

        /// <summary>
        /// Whether the file is a zip at all. Reads the directory the first time it is asked for.
        /// </summary>
        public bool IsZip
        {
            get { return GetDirectory().IsZip; }
        }

        /// <summary>
        /// The files in the zip. Reads the directory the first time it is asked for.
        /// </summary>
        public IReadOnlyList<ZipEntry> Entries
        {
            get { return GetDirectory().Entries; }
        }

        /// <summary>The entry named <paramref name="name"/>, or null.</summary>
        public ZipEntry FindEntry(string name)
        {
            return GetDirectory().FindEntry(name);
        }

        /// <summary>
        /// The decompressed contents of an entry. Fetches the entry's header and data in one range,
        /// so it is meant for entries small enough to hold in memory.
        /// </summary>
        public byte[] ReadEntry(ZipEntry entry)
        {
            var headerRange = entry.GetLocalHeaderRange(entry.CompressedSize);
            // The allowance for the header's extra field can run past the end of a small zip
            headerRange = new ByteRange(headerRange.Offset, Math.Min(headerRange.Length, FileLength - headerRange.Offset));
            var headerBytes = _readRange(headerRange);
            var dataRange = entry.GetDataRange(headerBytes);
            if (dataRange.End > FileLength)
                throw new InvalidDataException(ZipResources.ZipDirectoryReader_The_zip_file_is_damaged);
            byte[] compressedData;
            if (headerRange.Contains(dataRange))
            {
                compressedData = new byte[dataRange.Length];
                Array.Copy(headerBytes, dataRange.Offset - headerRange.Offset, compressedData, 0, dataRange.Length);
            }
            else
            {
                compressedData = _readRange(dataRange);
            }

            using var decompressed = entry.OpenDecompressed(new MemoryStream(compressedData));
            using var result = new MemoryStream();
            decompressed.CopyTo(result);
            return result.ToArray();
        }

        private ZipDirectoryReader GetDirectory()
        {
            if (_directory == null)
            {
                var directory = new ZipDirectoryReader(FileLength);
                while (directory.NextRange.HasValue)
                {
                    var range = directory.NextRange.Value;
                    directory.Supply(range.Offset, _readRange(range));
                }
                _directory = directory;
            }
            return _directory;
        }
    }
}

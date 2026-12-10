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
using System.Globalization;
using System.IO;

namespace pwiz.Common.SystemUtil.Zip
{
    /// <summary>
    /// Reads the directory and chosen entries of a zip that is not all on hand, such as one on a
    /// web server read with HTTP Range requests (<see cref="HttpZipReader"/>), fetching only the
    /// parts of the file it needs: usually the end of the file for the directory, and then one
    /// range per entry read.
    /// </summary>
    public abstract class PartialZipReader
    {
        private ZipDirectoryReader _directory;

        /// <summary>The length of the whole zip file.</summary>
        public abstract long FileLength { get; }

        /// <summary>The bytes of a range of the zip file.</summary>
        protected abstract byte[] ReadRange(LongRange range);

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
        /// so it is meant for entries small enough to hold in memory: one longer than
        /// <paramref name="maxLength"/>, compressed or not, throws <see cref="InvalidDataException"/>.
        /// </summary>
        public byte[] ReadEntry(ZipEntry entry, int maxLength)
        {
            if (entry.CompressedSize > maxLength || entry.UncompressedSize > maxLength)
                throw NewEntryTooLargeException(entry, maxLength);
            var headerRange = entry.GetLocalHeaderRange(entry.CompressedSize);
            // The allowance for the header's extra field can run past the end of a small zip
            headerRange = new LongRange(headerRange.Start, Math.Min(headerRange.Length, FileLength - headerRange.Start));
            var headerBytes = ReadRange(headerRange);
            var dataRange = entry.GetDataRange(headerBytes);
            if (dataRange.End > FileLength)
                throw new InvalidDataException(ZipResources.ZipDirectoryReader_The_zip_file_is_damaged);
            byte[] compressedData;
            if (headerRange.Contains(dataRange))
            {
                compressedData = new byte[dataRange.Length];
                Array.Copy(headerBytes, dataRange.Start - headerRange.Start, compressedData, 0, dataRange.Length);
            }
            else
            {
                compressedData = ReadRange(dataRange);
            }

            using var decompressed = entry.OpenDecompressed(new MemoryStream(compressedData));
            using var result = new MemoryStream();
            var buffer = new byte[8192];
            int bytesRead;
            while ((bytesRead = decompressed.Read(buffer, 0, buffer.Length)) > 0)
            {
                // The size in the directory is only what the zip says of itself
                if (result.Length + bytesRead > maxLength)
                    throw NewEntryTooLargeException(entry, maxLength);
                result.Write(buffer, 0, bytesRead);
            }
            return result.ToArray();
        }

        private static InvalidDataException NewEntryTooLargeException(ZipEntry entry, int maxLength)
        {
            return new InvalidDataException(string.Format(CultureInfo.CurrentCulture,
                ZipResources.PartialZipReader_ReadEntry_The_file__0__in_the_zip_is_larger_than_the__1__bytes_allowed_,
                entry.Name, maxLength));
        }

        private ZipDirectoryReader GetDirectory()
        {
            if (_directory == null)
            {
                var directory = new ZipDirectoryReader(FileLength);
                while (directory.NextRange.HasValue)
                {
                    var range = directory.NextRange.Value;
                    directory.Supply(range.Start, ReadRange(range));
                }
                _directory = directory;
            }
            return _directory;
        }
    }
}

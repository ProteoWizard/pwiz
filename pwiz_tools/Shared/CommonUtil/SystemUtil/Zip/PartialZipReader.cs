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
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace pwiz.Common.SystemUtil.Zip
{
    /// <summary>
    /// Reads the directory and chosen entries of a zip that is not all on hand, such as one on a
    /// web server read with HTTP Range requests (<see cref="HttpZipReader"/>), fetching only the
    /// parts of the file it needs: usually the end of the file for the directory, and then one
    /// range per entry read. Handles ZIP64, which zips over 4 GB use.
    /// </summary>
    public abstract class PartialZipReader
    {
        /// <summary>
        /// The end of the file read first: the 22-byte end of central directory record and the
        /// longest comment that can follow it. This usually holds the whole directory.
        /// </summary>
        protected const int TAIL_LENGTH = END_OF_CENTRAL_DIRECTORY_LENGTH + ushort.MaxValue;

        private const uint END_OF_CENTRAL_DIRECTORY_SIGNATURE = 0x06054b50;
        private const uint ZIP64_END_OF_CENTRAL_DIRECTORY_SIGNATURE = 0x06064b50;
        private const uint ZIP64_LOCATOR_SIGNATURE = 0x07064b50;
        private const uint CENTRAL_DIRECTORY_ENTRY_SIGNATURE = 0x02014b50;
        private const int END_OF_CENTRAL_DIRECTORY_LENGTH = 22;
        private const int ZIP64_LOCATOR_LENGTH = 20;
        private const int ZIP64_END_OF_CENTRAL_DIRECTORY_LENGTH = 56;
        private const int CENTRAL_DIRECTORY_ENTRY_LENGTH = 46;

        private bool _directoryRead;
        private bool _isZip;
        private IReadOnlyList<ZipEntry> _entries;

        /// <summary>The length of the whole zip file.</summary>
        public abstract long FileLength { get; }

        /// <summary>
        /// The longest central directory read, or null for no limit. The zip gives the length of
        /// its directory itself, so a zip from elsewhere could otherwise have the whole file read
        /// into memory for it. A longer one throws <see cref="InvalidDataException"/>.
        /// </summary>
        public long? MaxDirectoryLength { get; set; }

        /// <summary>The bytes of a range of the zip file, which lies within the file.</summary>
        protected abstract byte[] ReadRange(LongRange range);

        /// <summary>
        /// Whether the file is a zip at all. A file that is not (a .sky on its own) has no end of
        /// central directory record. Reads the directory the first time it is asked for.
        /// </summary>
        public bool IsZip
        {
            get
            {
                EnsureDirectory();
                return _isZip;
            }
        }

        /// <summary>
        /// The files in the zip. Reads the directory the first time it is asked for.
        /// </summary>
        public IReadOnlyList<ZipEntry> Entries
        {
            get
            {
                EnsureDirectory();
                return _entries;
            }
        }

        /// <summary>The entry named <paramref name="name"/>, or null.</summary>
        public ZipEntry FindEntry(string name)
        {
            return Entries.FirstOrDefault(entry => entry.Name == name);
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
                throw Damaged();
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

        private void EnsureDirectory()
        {
            if (_directoryRead)
                return;
            var entries = ReadDirectory();
            _isZip = entries != null;
            _entries = entries ?? Array.Empty<ZipEntry>();
            _directoryRead = true;
        }

        /// <summary>
        /// Reads the directory of the zip, or returns null if the file is not a zip. The end of
        /// the file is read first, and then whatever the records in it point to.
        /// </summary>
        private IReadOnlyList<ZipEntry> ReadDirectory()
        {
            long fileLength = FileLength;
            long tailLength = Math.Min(fileLength, TAIL_LENGTH);
            var tailRange = new LongRange(fileLength - tailLength, tailLength);
            var tail = ReadRange(tailRange);
            int recordPosition = FindEndOfCentralDirectory(tail);
            if (recordPosition < 0)
                return null;

            var record = tail.AsSpan(recordPosition);
            long entryCount = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(10));
            var centralDirectory = new LongRange(BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(16)),
                BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(12)));
            if (entryCount == ushort.MaxValue || centralDirectory.Length == uint.MaxValue ||
                centralDirectory.Start == uint.MaxValue)
            {
                // ZIP64: a locator just before the record gives the offset of a record with 64-bit fields
                long locatorOffset = tailRange.Start + recordPosition - ZIP64_LOCATOR_LENGTH;
                var locator = ReadDirectoryRange(new LongRange(locatorOffset, ZIP64_LOCATOR_LENGTH), fileLength);
                if (BinaryPrimitives.ReadUInt32LittleEndian(locator) != ZIP64_LOCATOR_SIGNATURE)
                    throw Damaged();
                long zip64RecordOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(locator.AsSpan(8));
                var zip64Record = ReadDirectoryRange(
                    new LongRange(zip64RecordOffset, ZIP64_END_OF_CENTRAL_DIRECTORY_LENGTH), fileLength);
                if (BinaryPrimitives.ReadUInt32LittleEndian(zip64Record) != ZIP64_END_OF_CENTRAL_DIRECTORY_SIGNATURE)
                    throw Damaged();
                entryCount = (long)BinaryPrimitives.ReadUInt64LittleEndian(zip64Record.AsSpan(32));
                centralDirectory = new LongRange((long)BinaryPrimitives.ReadUInt64LittleEndian(zip64Record.AsSpan(48)),
                    (long)BinaryPrimitives.ReadUInt64LittleEndian(zip64Record.AsSpan(40)));
            }

            if (centralDirectory.Length > MaxDirectoryLength)
            {
                throw new InvalidDataException(string.Format(CultureInfo.CurrentCulture,
                    ZipResources.PartialZipReader_ReadDirectory_The_directory_of_the_zip_is_larger_than_the__0__bytes_allowed_,
                    MaxDirectoryLength));
            }
            return ParseCentralDirectory(ReadDirectoryRange(centralDirectory, fileLength), entryCount, fileLength);
        }

        /// <summary>
        /// Reads a range that the zip's own records gave, which in a damaged zip may be negative
        /// or run past the end of the file. An end past long.MaxValue reads as negative.
        /// </summary>
        private byte[] ReadDirectoryRange(LongRange range, long fileLength)
        {
            if (range.Start < 0 || range.Length < 0 || range.End < 0 || range.End > fileLength)
                throw Damaged();
            return ReadRange(range);
        }

        /// <summary>
        /// The position in the end of the file of the end of central directory record, or -1 if
        /// there is none, which is to say that the file is not a zip.
        /// </summary>
        private static int FindEndOfCentralDirectory(byte[] tail)
        {
            for (int i = tail.Length - END_OF_CENTRAL_DIRECTORY_LENGTH; i >= 0; i--)
            {
                var record = tail.AsSpan(i);
                if (BinaryPrimitives.ReadUInt32LittleEndian(record) != END_OF_CENTRAL_DIRECTORY_SIGNATURE)
                    continue;
                // The signature bytes inside the zip comment, not a record, when its comment would run past the end
                int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(20));
                if (i + END_OF_CENTRAL_DIRECTORY_LENGTH + commentLength <= tail.Length)
                    return i;
            }
            return -1;
        }

        private static IReadOnlyList<ZipEntry> ParseCentralDirectory(byte[] directory, long entryCount, long fileLength)
        {
            var entries = new List<ZipEntry>();
            int position = 0;
            for (long i = 0; i < entryCount; i++)
            {
                if (position + CENTRAL_DIRECTORY_ENTRY_LENGTH > directory.Length)
                    throw Damaged();
                var header = directory.AsSpan(position);
                if (BinaryPrimitives.ReadUInt32LittleEndian(header) != CENTRAL_DIRECTORY_ENTRY_SIGNATURE)
                    throw Damaged();
                int method = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(10));
                long compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(20));
                long uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(24));
                int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(28));
                int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(30));
                int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(32));
                long localHeaderOffset = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(42));
                int entryLength = CENTRAL_DIRECTORY_ENTRY_LENGTH + nameLength + extraLength + commentLength;
                if (position + entryLength > directory.Length)
                    throw Damaged();
                // Names are UTF-8 when general purpose flag bit 11 is set, and otherwise in code page
                // 437, which for the ASCII names Skyline writes is the same.
                string name = Encoding.UTF8.GetString(header.Slice(CENTRAL_DIRECTORY_ENTRY_LENGTH, nameLength));
                ReadZip64Extra(header.Slice(CENTRAL_DIRECTORY_ENTRY_LENGTH + nameLength, extraLength),
                    ref uncompressedSize, ref compressedSize, ref localHeaderOffset);
                // A ZIP64 value past long.MaxValue reads as negative
                if (compressedSize < 0 || uncompressedSize < 0 || localHeaderOffset < 0 ||
                    compressedSize > fileLength - localHeaderOffset)
                {
                    throw Damaged();
                }
                entries.Add(new ZipEntry(name, method, compressedSize, uncompressedSize, localHeaderOffset));
                position += entryLength;
            }
            return entries;
        }

        /// <summary>
        /// The ZIP64 extended information extra field holds, in this order, each of the sizes and
        /// the offset whose 32-bit field in the directory entry is all ones.
        /// </summary>
        private static void ReadZip64Extra(ReadOnlySpan<byte> extra, ref long uncompressedSize, ref long compressedSize,
            ref long localHeaderOffset)
        {
            while (extra.Length >= 4)
            {
                int id = BinaryPrimitives.ReadUInt16LittleEndian(extra);
                int length = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(2)), extra.Length - 4);
                var data = extra.Slice(4, length);
                if (id == 1)
                {
                    int position = 0;
                    if (uncompressedSize == uint.MaxValue)
                        uncompressedSize = ReadZip64Value(data, ref position);
                    if (compressedSize == uint.MaxValue)
                        compressedSize = ReadZip64Value(data, ref position);
                    if (localHeaderOffset == uint.MaxValue)
                        localHeaderOffset = ReadZip64Value(data, ref position);
                    return;
                }
                extra = extra.Slice(4 + length);
            }
        }

        private static long ReadZip64Value(ReadOnlySpan<byte> data, ref int position)
        {
            if (position + 8 > data.Length)
                throw Damaged();
            long value = (long)BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(position));
            position += 8;
            return value;
        }

        private static InvalidDataException Damaged()
        {
            return new InvalidDataException(ZipResources.ZipDirectoryReader_The_zip_file_is_damaged);
        }
    }
}

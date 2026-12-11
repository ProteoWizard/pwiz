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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace pwiz.Common.SystemUtil.Zip
{
    /// <summary>
    /// Reads the directory of a zip file from the parts of the file it asks for, so that a caller
    /// can list a zip, and then read only the entries it wants, without reading the rest: a
    /// .sky.zip on a web server, read with HTTP Range requests, need not download the .skyd.
    /// Reads nothing itself; the caller reads each <see cref="NextRange"/>, however it reads the
    /// file, and hands the bytes to <see cref="Supply"/>:
    /// <code>
    /// var reader = new ZipDirectoryReader(fileLength);
    /// while (reader.NextRange.HasValue)
    ///     reader.Supply(reader.NextRange.Value.Offset, Read(reader.NextRange.Value));
    /// </code>
    /// The first range is the end of the file, which usually holds the whole directory, so this
    /// is usually one read. Handles ZIP64, which zips over 4 GB use.
    /// </summary>
    public sealed class ZipDirectoryReader
    {
        /// <summary>
        /// The end of the file read first: the 22-byte end of central directory record and the
        /// longest comment that can follow it.
        /// </summary>
        public const int TAIL_LENGTH = END_OF_CENTRAL_DIRECTORY_LENGTH + ushort.MaxValue;

        private const uint END_OF_CENTRAL_DIRECTORY_SIGNATURE = 0x06054b50;
        private const uint ZIP64_END_OF_CENTRAL_DIRECTORY_SIGNATURE = 0x06064b50;
        private const uint ZIP64_LOCATOR_SIGNATURE = 0x07064b50;
        private const uint CENTRAL_DIRECTORY_ENTRY_SIGNATURE = 0x02014b50;
        private const int END_OF_CENTRAL_DIRECTORY_LENGTH = 22;
        private const int ZIP64_LOCATOR_LENGTH = 20;
        private const int ZIP64_END_OF_CENTRAL_DIRECTORY_LENGTH = 56;
        private const int CENTRAL_DIRECTORY_ENTRY_LENGTH = 46;

        private readonly List<KeyValuePair<long, byte[]>> _supplied = new List<KeyValuePair<long, byte[]>>();
        private Step _step;
        private long _endOfCentralDirectory;
        private long _zip64EndOfCentralDirectory;
        private long _entryCount;
        private LongRange _centralDirectory;

        public ZipDirectoryReader(long fileLength)
        {
            if (fileLength < 0)
                throw new ArgumentOutOfRangeException(nameof(fileLength));
            FileLength = fileLength;
            long tailLength = Math.Min(fileLength, TAIL_LENGTH);
            NextRange = new LongRange(fileLength - tailLength, tailLength);
        }

        public long FileLength { get; }

        /// <summary>The part of the file to read next, or null when the directory is read.</summary>
        public LongRange? NextRange { get; private set; }

        /// <summary>
        /// Once <see cref="NextRange"/> is null, whether the file was a zip. A file that is not
        /// (a .sky on its own) has no end of central directory record.
        /// </summary>
        public bool IsZip { get; private set; }

        /// <summary>Once <see cref="NextRange"/> is null, the files in the zip.</summary>
        public IReadOnlyList<ZipEntry> Entries { get; private set; } = Array.Empty<ZipEntry>();

        /// <summary>
        /// Gives the reader the bytes of the file at <paramref name="offset"/>, which must hold
        /// <see cref="NextRange"/>. More than that may be given; the reader keeps every part it is
        /// given, in case a later step needs it.
        /// </summary>
        public void Supply(long offset, byte[] bytes)
        {
            if (!NextRange.HasValue)
                throw new InvalidOperationException(@"The directory has already been read");
            if (!new LongRange(offset, bytes.Length).Contains(NextRange.Value))
                throw new ArgumentException($@"The bytes at {offset} do not hold {NextRange.Value}", nameof(bytes));
            _supplied.Add(new KeyValuePair<long, byte[]>(offset, bytes));
            NextRange = null;
            while (!NextRange.HasValue && _step != Step.done)
                Advance();
        }

        /// <summary>The entry named <paramref name="name"/>, or null.</summary>
        public ZipEntry FindEntry(string name)
        {
            return Entries.FirstOrDefault(entry => entry.Name == name);
        }

        private enum Step
        {
            end_of_central_directory,
            zip64_locator,
            zip64_end_of_central_directory,
            central_directory,
            done,
        }

        /// <summary>
        /// Takes the next step with the bytes supplied so far, or sets <see cref="NextRange"/> to
        /// the bytes the step needs.
        /// </summary>
        private void Advance()
        {
            switch (_step)
            {
                case Step.end_of_central_directory:
                    ReadEndOfCentralDirectory();
                    break;
                case Step.zip64_locator:
                    ReadZip64Locator();
                    break;
                case Step.zip64_end_of_central_directory:
                    ReadZip64EndOfCentralDirectory();
                    break;
                case Step.central_directory:
                    ReadCentralDirectory();
                    break;
            }
        }

        private void ReadEndOfCentralDirectory()
        {
            var tail = _supplied[0];
            var bytes = tail.Value;
            for (int i = bytes.Length - END_OF_CENTRAL_DIRECTORY_LENGTH; i >= 0; i--)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i)) != END_OF_CENTRAL_DIRECTORY_SIGNATURE)
                    continue;
                var record = bytes.AsSpan(i);
                // The signature bytes inside the zip comment, not a record, when its comment would run past the end
                int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(20));
                if (i + END_OF_CENTRAL_DIRECTORY_LENGTH + commentLength > bytes.Length)
                    continue;
                _endOfCentralDirectory = tail.Key + i;
                _entryCount = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(10));
                long length = BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(12));
                long offset = BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(16));
                IsZip = true;
                if (_entryCount == ushort.MaxValue || length == uint.MaxValue || offset == uint.MaxValue)
                {
                    _step = Step.zip64_locator;
                }
                else
                {
                    _centralDirectory = new LongRange(offset, length);
                    _step = Step.central_directory;
                }
                return;
            }
            _step = Step.done;
        }

        private void ReadZip64Locator()
        {
            var range = new LongRange(_endOfCentralDirectory - ZIP64_LOCATOR_LENGTH, ZIP64_LOCATOR_LENGTH);
            var locator = GetSupplied(range);
            if (locator == null)
                return;
            if (BinaryPrimitives.ReadUInt32LittleEndian(locator) != ZIP64_LOCATOR_SIGNATURE)
                throw Damaged();
            _zip64EndOfCentralDirectory = (long)BinaryPrimitives.ReadUInt64LittleEndian(locator.AsSpan(8));
            _step = Step.zip64_end_of_central_directory;
        }

        private void ReadZip64EndOfCentralDirectory()
        {
            var record = GetSupplied(new LongRange(_zip64EndOfCentralDirectory, ZIP64_END_OF_CENTRAL_DIRECTORY_LENGTH));
            if (record == null)
                return;
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != ZIP64_END_OF_CENTRAL_DIRECTORY_SIGNATURE)
                throw Damaged();
            _entryCount = (long)BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(32));
            _centralDirectory = new LongRange((long)BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(48)),
                (long)BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(40)));
            _step = Step.central_directory;
        }

        private void ReadCentralDirectory()
        {
            if (_centralDirectory.End > FileLength)
                throw Damaged();
            var directory = GetSupplied(_centralDirectory);
            if (directory == null)
                return;
            var entries = new List<ZipEntry>();
            int position = 0;
            for (long i = 0; i < _entryCount; i++)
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
                    compressedSize > FileLength - localHeaderOffset)
                {
                    throw Damaged();
                }
                entries.Add(new ZipEntry(name, method, compressedSize, uncompressedSize, localHeaderOffset));
                position += entryLength;
            }
            Entries = entries;
            _step = Step.done;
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

        /// <summary>
        /// The bytes of <paramref name="range"/> from a part already supplied, or null after
        /// asking for them with <see cref="NextRange"/>.
        /// </summary>
        private byte[] GetSupplied(LongRange range)
        {
            ValidateRange(range);
            if (range.End > FileLength)
                throw Damaged();
            foreach (var part in _supplied)
            {
                if (new LongRange(part.Key, part.Value.Length).Contains(range))
                    return part.Value.AsSpan((int)(range.Start - part.Key), (int)range.Length).ToArray();
            }
            NextRange = range;
            return null;
        }

        /// <summary>
        /// Throws if a range read from the zip's own records is negative, as it may be in a
        /// damaged zip. An end past long.MaxValue reads as negative.
        /// </summary>
        private static void ValidateRange(LongRange range)
        {
            if (range.Start < 0 || range.Length < 0 || range.End < 0)
                throw Damaged();
        }

        private static InvalidDataException Damaged()
        {
            return new InvalidDataException(ZipResources.ZipDirectoryReader_The_zip_file_is_damaged);
        }
    }
}

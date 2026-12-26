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
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using pwiz.Skyline.RemoteReports.Zip;

namespace pwiz.Skyline.RemoteReports
{
    /// <summary>
    /// A .sky.zip, or a .sky on its own, whose document can be read without reading the rest of the
    /// file. The stream must be seekable: a <see cref="FileStream"/>, or an
    /// <see cref="HttpRangeStream"/> for a file on a web server.
    /// <para>
    /// The caller disposes the stream, after everything opened from the archive. Streams opened
    /// from the archive share its stream, so only one may be in use at a time.
    /// </para>
    /// </summary>
    public sealed class SkyArchive
    {
        public const string EXT_SKY = @".sky";

        private readonly Stream _stream;

        /// <summary>Reads the zip's directory.</summary>
        /// <param name="stream">The whole file.</param>
        /// <param name="name">What to call the file in an error message.</param>
        public SkyArchive(Stream stream, string name)
        {
            _stream = stream;
            Name = name;
            var directory = new ZipDirectoryReader(stream.Length);
            while (directory.NextRange.HasValue)
            {
                var range = directory.NextRange.Value;
                directory.Supply(range.Offset, ReadRange(range));
            }
            IsZip = directory.IsZip;
            Entries = directory.Entries;
        }

        public string Name { get; }

        /// <summary>False for a .sky on its own. Told from the file's contents, not its name.</summary>
        public bool IsZip { get; }

        /// <summary>The files in the zip; empty if it is not one.</summary>
        public IReadOnlyList<ZipEntry> Entries { get; }

        /// <summary>
        /// The document in the zip, or null if there is none. If there are several, the one in the
        /// fewest folders.
        /// </summary>
        public ZipEntry FindSkyEntry()
        {
            return Entries.Where(entry => entry.Name.EndsWith(EXT_SKY, StringComparison.OrdinalIgnoreCase))
                .OrderBy(entry => entry.Name.Count(c => c == '/')).FirstOrDefault();
        }

        /// <summary>
        /// The document's XML, for a <see cref="Sky.SkyDocumentReader"/>: <see cref="FindSkyEntry"/>
        /// in a zip, or else the whole file. Reads ahead on another thread.
        /// </summary>
        public Stream OpenSky()
        {
            if (!IsZip)
                return new ReadAheadStream(new RangeStream(_stream, new ByteRange(0, _stream.Length)));
            var entry = FindSkyEntry();
            if (entry == null)
            {
                throw new InvalidDataException(string.Format(CultureInfo.CurrentCulture,
                    RemoteReportsResources.SkyArchive__0__does_not_contain_a_Skyline_document, Name));
            }
            return new ReadAheadStream(OpenEntry(entry));
        }

        /// <summary>The decompressed contents of one of <see cref="Entries"/>.</summary>
        public Stream OpenEntry(ZipEntry entry)
        {
            var dataRange = entry.GetDataRange(ReadRange(entry.GetLocalHeaderRange(0)));
            return entry.OpenDecompressed(new RangeStream(_stream, dataRange));
        }

        /// <summary>The bytes of a range, which may extend past the end of the file.</summary>
        private byte[] ReadRange(ByteRange range)
        {
            var bytes = new byte[Math.Min(range.Length, _stream.Length - range.Offset)];
            _stream.Position = range.Offset;
            _stream.ReadExactly(bytes);
            return bytes;
        }

        /// <summary>A part of another stream, which it does not dispose.</summary>
        private sealed class RangeStream : Stream
        {
            private readonly Stream _source;
            private readonly ByteRange _range;
            private long _position;

            public RangeStream(Stream source, ByteRange range)
            {
                _source = source;
                _range = range;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                return Read(buffer.AsSpan(offset, count));
            }

            public override int Read(Span<byte> buffer)
            {
                int count = (int) Math.Min(buffer.Length, _range.Length - _position);
                if (count == 0)
                    return 0;
                _source.Position = _range.Offset + _position;
                int read = _source.Read(buffer.Slice(0, count));
                _position += read;
                return read;
            }

            public override bool CanRead
            {
                get { return true; }
            }

            public override bool CanSeek
            {
                get { return false; }
            }

            public override bool CanWrite
            {
                get { return false; }
            }

            public override long Length
            {
                get { throw new NotSupportedException(); }
            }

            public override long Position
            {
                get { throw new NotSupportedException(); }
                set { throw new NotSupportedException(); }
            }

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                throw new NotSupportedException();
            }

            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
            }
        }
    }
}

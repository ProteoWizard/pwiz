/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using System.IO;

namespace pwiz.Common.SystemUtil.Zip
{
    /// <summary>
    /// Reads a zip from a seekable stream, such as a zip file on disk. The stream stays the
    /// caller's to dispose.
    /// </summary>
    public class StreamZipReader : PartialZipReader
    {
        private readonly Stream _stream;

        public StreamZipReader(Stream stream)
        {
            _stream = stream;
        }

        public override long FileLength
        {
            get { return _stream.Length; }
        }

        protected override byte[] ReadRange(LongRange range)
        {
            _stream.Seek(range.Start, SeekOrigin.Begin);
            var bytes = new byte[range.Length];
            _stream.ReadExactly(bytes);
            return bytes;
        }
    }
}

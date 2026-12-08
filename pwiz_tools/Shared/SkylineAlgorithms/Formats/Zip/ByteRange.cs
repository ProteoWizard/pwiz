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

namespace pwiz.SkylineAlgorithms.Formats.Zip
{
    /// <summary>
    /// A part of a file to read: <see cref="Length"/> bytes starting at <see cref="Offset"/>.
    /// </summary>
    public readonly struct ByteRange : IEquatable<ByteRange>
    {
        public ByteRange(long offset, long length)
        {
            if (offset < 0)
                throw new ArgumentOutOfRangeException(nameof(offset));
            if (length < 0)
                throw new ArgumentOutOfRangeException(nameof(length));
            Offset = offset;
            Length = length;
        }

        public long Offset { get; }
        public long Length { get; }

        /// <summary>The offset of the first byte after the range.</summary>
        public long End
        {
            get { return Offset + Length; }
        }

        /// <summary>Whether this range holds all of <paramref name="other"/>.</summary>
        public bool Contains(ByteRange other)
        {
            return Offset <= other.Offset && other.End <= End;
        }

        public bool Equals(ByteRange other)
        {
            return Offset == other.Offset && Length == other.Length;
        }

        public override bool Equals(object obj)
        {
            return obj is ByteRange other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Offset, Length);
        }

        public override string ToString()
        {
            return $@"[{Offset}, {End})";
        }
    }
}

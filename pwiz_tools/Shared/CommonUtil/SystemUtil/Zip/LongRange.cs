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
namespace pwiz.Common.SystemUtil.Zip
{
    /// <summary>
    /// <see cref="Length"/> positions starting at <see cref="Start"/>, such as the part of a file
    /// to read. Nothing is checked: either may be negative, and <see cref="End"/> may overflow.
    /// </summary>
    public readonly record struct LongRange(long Start, long Length)
    {
        /// <summary>The first position after the range.</summary>
        public long End
        {
            get { return Start + Length; }
        }

        /// <summary>Whether this range holds all of <paramref name="other"/>.</summary>
        public bool Contains(LongRange other)
        {
            return Start <= other.Start && other.End <= End;
        }

        public override string ToString()
        {
            return $@"[{Start}, {End})";
        }
    }
}

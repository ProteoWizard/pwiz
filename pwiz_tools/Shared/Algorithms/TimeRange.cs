/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Mythos 5.2) <noreply .at. anthropic.com>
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
namespace pwiz.Algorithms
{
    /// <summary>
    /// A span of retention time in minutes: the start and end of a chromatographic peak, or an
    /// interval during which data was acquired. Times are continuous values; they need not
    /// coincide with a measured point of any chromatogram.
    /// </summary>
    public readonly record struct TimeRange(double StartTime, double EndTime)
    {
        public double Width
        {
            get { return EndTime - StartTime; }
        }

        public bool Contains(double time)
        {
            return StartTime <= time && time <= EndTime;
        }

        public override string ToString()
        {
            return $@"[{StartTime:F3}, {EndTime:F3}]";
        }
    }
}

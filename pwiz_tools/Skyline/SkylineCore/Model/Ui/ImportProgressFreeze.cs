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

namespace pwiz.Skyline.Model.Ui
{
    /// <summary>
    /// What the window that shows the progress of importing results shows while it is held still for a
    /// screenshot, so the screenshot is the same each time whatever the timing of the import.
    /// </summary>
    public sealed class ImportProgressFreeze
    {
        public ImportProgressFreeze(int totalProgress, string elapsedTime, float? graphIntensityMax,
            IDictionary<string, int> fileProgress)
        {
            TotalProgress = totalProgress;
            ElapsedTime = elapsedTime;
            GraphIntensityMax = graphIntensityMax;
            FileProgress = fileProgress ?? new Dictionary<string, int>();
        }

        /// <summary>The percent of the whole import the overall progress bar shows.</summary>
        public int TotalProgress { get; }

        /// <summary>The time the import has taken, as the window shows it, as "00:00:06".</summary>
        public string ElapsedTime { get; }

        /// <summary>The top of the graph's intensity axis, or null to fit the graph's peaks.</summary>
        public float? GraphIntensityMax { get; }

        /// <summary>
        /// The percent each file's progress bar shows, by a name the file's name contains. Files not named here
        /// show no progress.
        /// </summary>
        public IDictionary<string, int> FileProgress { get; }

        /// <summary>The time shown for a file's error, or null for when it failed.</summary>
        public DateTime? ErrorTime { get; set; }

        /// <summary>A folder left out of the paths in a file's error, or null to show them whole.</summary>
        public string ErrorFolder { get; set; }
    }
}

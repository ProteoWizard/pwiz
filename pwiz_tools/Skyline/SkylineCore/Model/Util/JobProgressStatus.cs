/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5) <noreply .at. anthropic.com>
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
using pwiz.Common.SystemUtil;

namespace pwiz.Skyline.Model.Util
{
    /// <summary>
    /// The progress status of one of the <see cref="BackgroundJobs"/>. The main window's progress list also has the status
    /// of other work, such as importing results, which is not a job and cannot be listed or cancelled as one.
    /// </summary>
    public class JobProgressStatus : ProgressStatus
    {
        public JobProgressStatus(string description) : base(description)
        {
            JobId = Guid.NewGuid();
            Description = description;
        }

        /// <summary>
        /// Identifies the job. It is the same in every copy which the work makes to report its progress.
        /// </summary>
        public Guid JobId { get; }

        /// <summary>
        /// What the job is ("Exporting report 'Peak Areas'"). Unlike the Message, it does not change as the work advances.
        /// </summary>
        public string Description { get; }
    }
}
